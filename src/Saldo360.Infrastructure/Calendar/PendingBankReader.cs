using Microsoft.EntityFrameworkCore;
using Saldo360.Application.Calendar;
using Saldo360.Domain.Pluggy;
using Saldo360.Infrastructure.Persistence;
using Saldo360.Infrastructure.Recurrences;

namespace Saldo360.Infrastructure.Calendar;

/// <summary>
/// Débitos bancários PENDENTES da Pluggy (ainda não efetivados, logo fora do realizado e da agenda), por conta bancária integrada. Mesma seleção usada pelo Plano × Realizado
/// desde a T10.1: só BRL, só o que a última sincronização ainda enxerga e só a partir da data inicial de importação do vínculo. Efetivados deixam de ser pendentes e passam a
/// existir como lançamento (nunca aparecem aqui e lá ao mesmo tempo); os registros importados nunca são alterados.
/// </summary>
internal static class PendingBankReader
{
    /// <param name="through">Última data lida; nulo = todos os agendamentos. Quem decide QUANDO uma obrigação sai precisa de todos: cortar no fim do período consultado faz o
    /// saldo de um mesmo dia mudar com a data final (a obrigação agendada para depois dela volta a parecer vencida).</param>
    /// <remarks>Fica fora o débito vencido de uma fatura de cartão que outro movimento já pagou (<see cref="CardBillScheduleMatcher.AlreadyPaid"/>).</remarks>
    public static async Task<List<PendingBankDebit>> LoadDebitsAsync(Saldo360DbContext db, Guid workspaceId, IReadOnlyCollection<Guid>? accountIds, DateOnly? through, DateOnly today, CancellationToken ct)
    {
        DateTimeOffset? endUtc = through is { } last ? new DateTimeOffset(last.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) : null;
        var rows = await (from t in db.PluggyImportedTransactions.AsNoTracking()
                          join l in db.PluggyAccountLinks.AsNoTracking() on new { t.ConnectionId, t.PluggyAccountId } equals new { l.ConnectionId, l.PluggyAccountId }
                          where t.WorkspaceId == workspaceId && l.WorkspaceId == workspaceId && l.Kind == PluggyLinkedAccountKind.Bank && l.FinancialAccountId != null
                             && (accountIds == null || accountIds.Contains(l.FinancialAccountId.Value))
                             && t.Status == PluggyTransactionStatus.Pending && t.MissingSyncCount == 0 && t.Date != null && (endUtc == null || t.Date < endUtc)
                             && (t.Currency == null || t.Currency == "BRL") && t.Amount != null
                             && !db.PluggyPostings.Any(p => p.WorkspaceId == workspaceId && p.ImportedTransactionId == t.Id
                                 && p.State == PluggyPostingState.Ignored && (p.Reason == "UserCancelled" || p.Reason == "UserIgnored" || p.Reason == "UserDiscardedSchedule"))
                          select new { t.Id, t.Type, t.Amount, t.Date, t.Description, t.DescriptionRaw, AccountId = l.FinancialAccountId!.Value, l.ImportFrom }).ToListAsync(ct);
        var debits = rows.Where(r => string.Equals(r.Type, "DEBIT", StringComparison.OrdinalIgnoreCase))
            .Select(r => new { r.Id, r.Amount, Description = $"{r.Description} {r.DescriptionRaw}".Trim(), BankDescription = r.Description ?? r.DescriptionRaw, r.AccountId, r.ImportFrom, Date = Saldo360.Application.Pluggy.PluggyFinancialMapper.BusinessDate(r.Date!.Value) })
            .Where(r => r.ImportFrom is not { } from || r.Date >= from)
            .Select(r => new PendingBankDebit(r.Id, r.AccountId, Math.Abs(r.Amount!.Value), r.Date, r.Description, r.BankDescription)).ToList();
        var alreadyPaid = await AlreadyPaidAsync(db, workspaceId, debits, today, ct);
        return alreadyPaid.Count == 0 ? debits : debits.Where(d => !alreadyPaid.Contains(d.Id)).ToList();
    }

    private static async Task<IReadOnlySet<Guid>> AlreadyPaidAsync(Saldo360DbContext db, Guid workspaceId, IReadOnlyList<PendingBankDebit> debits, DateOnly today, CancellationToken ct)
    {
        var stale = CardBillScheduleMatcher.Stale(debits, today);
        if (stale.Count == 0) return new HashSet<Guid>();
        DateOnly firstDue = stale.Min(d => d.Date).AddDays(-CardBillScheduleMatcher.DaysFromDue), lastDue = stale.Max(d => d.Date).AddDays(CardBillScheduleMatcher.DaysFromDue);
        var paid = await (from invoice in db.FinancialCreditCardInvoices.AsNoTracking()
                          where invoice.WorkspaceId == workspaceId && invoice.DueDate >= firstDue && invoice.DueDate <= lastDue && invoice.InstitutionTotal > 0m
                              && db.FinancialCreditCardInvoicePayments.Where(p => p.WorkspaceId == workspaceId && p.InvoiceId == invoice.Id && p.CancelledAt == null).Sum(p => p.Amount) >= invoice.InstitutionTotal
                          select new PaidCardBill(invoice.CreditCardId, invoice.DueDate, invoice.InstitutionTotal!.Value)).ToListAsync(ct);
        if (paid.Count == 0) return new HashSet<Guid>();
        var history = await LoadBillPaymentHistoryAsync(db, workspaceId, paid.Select(p => p.CardId).Distinct().ToList(), stale.Select(d => d.AccountId).Distinct().ToList(), ct);
        return CardBillScheduleMatcher.AlreadyPaid(stale, paid, history, today);
    }

    /// <summary>
    /// Obrigações de despesa da agenda que um débito pendente pode cobrir: recorrências/previsões fixas (leitor único) + previsões avulsas pendentes das contas escolhidas (mesma regra de
    /// pendência da agenda), no intervalo em que um par é possível com qualquer dos débitos, mesmo depois de <paramref name="through"/>. Cada uma conta uma vez.
    /// </summary>
    public static async Task<List<Saldo360.Application.Recurrences.FixedObligation>> LoadCoverageObligationsAsync(
        Saldo360DbContext db, Guid workspaceId, IReadOnlyCollection<Guid>? accountIds, IReadOnlyList<PendingBankDebit> debits, DateOnly through, DateOnly today, CancellationToken ct)
    {
        if (debits.Count == 0) return [];
        var lower = debits.Min(d => d.Date).AddDays(-Saldo360.Application.Recurrences.FixedObligationMatcher.DaysAfter - 1);
        var lastDebit = debits.Max(d => d.Date);
        var upper = (lastDebit > through ? lastDebit : through).AddDays(Saldo360.Application.Recurrences.FixedObligationMatcher.DaysBefore);
        var plainPlanned = await db.PendingPlanned(workspaceId).Where(p => p.Type == Saldo360.Domain.Categories.CategoryType.Expense && p.DueDate >= lower && p.DueDate <= upper
            && (accountIds == null || accountIds.Contains(p.AccountId))).ToListAsync(ct);
        return (await Saldo360.Infrastructure.Recurrences.FixedObligationReader.LoadAsync(db, workspaceId, lower, upper, today, ct))
            .Concat(plainPlanned.Select(p => new Saldo360.Application.Recurrences.FixedObligation(workspaceId, null, null, new(p.DueDate.Year, p.DueDate.Month, 1), p.Id, p.AccountId, p.CategoryId, p.Type, p.Nature,
                p.Description, p.ConfirmedAmount ?? p.Amount, false, p.DueDate, Saldo360.Application.Recurrences.ObligationSituation.Planned, false)))
            .GroupBy(o => o.StableId).Select(g => g.First()).ToList();
    }

    /// <summary>
    /// Agenda: obrigações vencidas cujo débito já está agendado no banco (<see cref="PendingBankCoverage.ScheduledOverdue"/>), com a mesma leitura e regra de cobertura do saldo
    /// projetado. Os débitos pendentes já reconhecidos como pagamento de fatura de cartão não são lidos aqui; eles só casam com obrigação de descrição compatível.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, PendingBankDebit>> ScheduledOverdueAsync(
        Saldo360DbContext db, Guid workspaceId, Guid? accountId, DateOnly through, DateOnly today, CancellationToken ct)
    {
        IReadOnlyCollection<Guid>? accounts = accountId is { } single ? [single] : null;
        var debits = await LoadDebitsAsync(db, workspaceId, accounts, null, today, ct);
        if (debits.Count == 0) return new Dictionary<Guid, PendingBankDebit>();
        var obligations = await LoadCoverageObligationsAsync(db, workspaceId, accounts, debits, through, today, ct);
        return PendingBankCoverage.ScheduledOverdue(PendingBankCoverage.Classify(debits, obligations, []), obligations, today);
    }

    /// <summary>Faturas cujo pagamento já está agendado no banco, pela evidência de <see cref="CardBillScheduleMatcher"/>. Chave = posição do item.</summary>
    public static async Task<IReadOnlyDictionary<int, CardBillSchedule>> ScheduledCardBillsAsync(
        Saldo360DbContext db, Guid workspaceId, IReadOnlyList<Saldo360.Application.CreditCards.Projection.CardObligationItem> items, IReadOnlyList<PendingBankDebit> debits, CancellationToken cancellationToken)
    {
        var invoices = items.Select((item, index) => (item, index))
            .Where(x => x.item.Kind == Saldo360.Application.CreditCards.Projection.ObligationKind.Invoice
                && x.item.Basis is not null
                && x.item.PayerAccountId is not null && x.item.DueDate is not null && x.item.Remaining > 0m)
            .Select(x => new CardBillInvoice(x.index, x.item.CardId, x.item.PayerAccountId!.Value, x.item.DueDate!.Value, x.item.Remaining,
                x.item.Basis == Saldo360.Application.CreditCards.Projection.ObligationBasis.BankTotal)).ToList();
        if (debits.Count == 0 || invoices.Count == 0) return new Dictionary<int, CardBillSchedule>();
        var cardIds = invoices.Select(i => i.CardId).Distinct().ToList();
        var accountIds = invoices.Select(i => i.PayerAccountId).Distinct().ToList();
        var history = await LoadBillPaymentHistoryAsync(db, workspaceId, cardIds, accountIds, cancellationToken);
        return CardBillScheduleMatcher.Match(debits, invoices, history).ToDictionary(s => s.Invoice.Index);
    }

    /// <summary>Como o banco descreveu os pagamentos de fatura já reconhecidos, por cartão e conta pagadora.</summary>
    private static async Task<List<CardBillPaymentHistory>> LoadBillPaymentHistoryAsync(
        Saldo360DbContext db, Guid workspaceId, IReadOnlyCollection<Guid> cardIds, IReadOnlyCollection<Guid> accountIds, CancellationToken ct) =>
        (await (from posting in db.PluggyPostings.AsNoTracking()
                              join payment in db.FinancialCreditCardInvoicePayments.AsNoTracking() on posting.CreditCardInvoicePaymentId equals payment.Id
                              join invoice in db.FinancialCreditCardInvoices.AsNoTracking() on payment.InvoiceId equals invoice.Id
                              join imported in db.PluggyImportedTransactions.AsNoTracking() on posting.ImportedTransactionId equals imported.Id
                              where posting.WorkspaceId == workspaceId && payment.WorkspaceId == workspaceId && invoice.WorkspaceId == workspaceId && imported.WorkspaceId == workspaceId
                                  && payment.CancelledAt == null && cardIds.Contains(invoice.CreditCardId) && accountIds.Contains(payment.FinancialAccountId)
                              select new { invoice.CreditCardId, payment.FinancialAccountId, Description = imported.Description ?? imported.DescriptionRaw })
                          .Distinct().ToListAsync(ct))
            .Where(h => !string.IsNullOrWhiteSpace(h.Description)).Select(h => new CardBillPaymentHistory(h.CreditCardId, h.FinancialAccountId, h.Description!)).ToList();
}
