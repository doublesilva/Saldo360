using Microsoft.EntityFrameworkCore;
using Saldo360.Application.MonthlyPlan;
using Saldo360.Domain.Categories;
using Saldo360.Infrastructure.Persistence;
using Saldo360.Infrastructure.Recurrences;

namespace Saldo360.Infrastructure.MonthlyPlan;

/// <summary>
/// PROJ-01: fonte ÚNICA da previsão de receita PJ. A projeção diária da Agenda e a visão integrada de seis meses leem daqui, então não há dois valores para o mesmo recebimento.
/// Somente leitura: calcula na hora, não grava nem cria lançamento. Só o recebimento com evidência (<see cref="IncomeForecastCalculator.Classify"/>) liquida a competência,
/// total ou parcialmente; o restante fica como residual ou como entrada não identificada.
/// </summary>
internal static class IncomeForecastLoader
{
    // "MINISTERIO DA FAZENDA" / "RECEITA FEDERAL": o DAS pago por Pix chega do banco só com o favorecido (ex.: "Transferência enviada pelo Pix|MINISTERIO DA FAZENDA").
    private static readonly string[] TaxWords = ["DAS", "SIMPLES NACIONAL", "IMPOSTO", "TRIBUT", "DARF", "ISS ", "IRPJ", "CSLL", "MINISTERIO DA FAZENDA", "RECEITA FEDERAL"];

    public static async Task<IncomeForecastView> LoadAsync(Saldo360DbContext db, Guid workspaceId, DateOnly from, DateOnly through, DateOnly today, CancellationToken ct)
    {
        var sharing = IncomeForecastSharing.For(db);
        return sharing is null
            ? await LoadCoreAsync(db, workspaceId, from, through, today, ct)
            : await sharing.ReadAsync(workspaceId, from, through, today, () => LoadCoreAsync(db, workspaceId, from, through, today, ct));
    }

    private static async Task<IncomeForecastView> LoadCoreAsync(Saldo360DbContext db, Guid workspaceId, DateOnly from, DateOnly through, DateOnly today, CancellationToken ct)
    {
        var row = await db.FinancialIncomeForecasts.AsNoTracking().SingleOrDefaultAsync(f => f.WorkspaceId == workspaceId, ct);
        InferredIncome? inferred = null; IncomeForecastSettings settings;
        if (row is null)
        {
            var inference = await InferAsync(db, workspaceId, from, ct);
            if (inference is null) return IncomeForecastView.None;
            (settings, inferred) = inference.Value;
        }
        else settings = new IncomeForecastSettings(row.AccountId, row.HourlyRate, row.HoursPerDay, row.PaymentDay, row.PaymentOffsetMonths, row.TaxReservePercent, row.OperationalReserve, row.IsActive);

        var taxBasisFrom = new DateOnly(from.Year, from.Month, 1).AddMonths(-1);
        var workedFrom = taxBasisFrom.AddMonths(-settings.PaymentOffsetMonths - 2); var workedThrough = through.AddMonths(2);
        var overrides = (await db.FinancialIncomeForecastMonths.AsNoTracking().Where(m => m.WorkspaceId == workspaceId && m.Competence >= workedFrom && m.Competence <= workedThrough).ToListAsync(ct))
            .ToDictionary(m => m.Competence, m => new IncomeForecastMonthOverride(m.Competence, m.BillableDays, m.ExpectedAmount, m.PaymentDate, m.IsDismissed));
        if (inferred is not null)
            foreach (var worked in IncomeForecastCalculator.WorkedMonthsFor(settings, from, through))
                overrides[worked] = overrides.TryGetValue(worked, out var user) ? user with { ExpectedAmount = user.ExpectedAmount ?? inferred.MonthlyAmount } : new(worked, null, inferred.MonthlyAmount, null, false);
        var userNonWorking = await db.FinancialNonWorkingDays.AsNoTracking().Where(d => d.WorkspaceId == workspaceId && d.Date >= workedFrom && d.Date <= workedThrough.AddMonths(1)).Select(d => d.Date).ToListAsync(ct);

        // Entradas da conta (a mesma regra dos indicadores: devolução bancária não é receita; transferência não é lançamento), com descrição para a conciliação por evidência.
        // O histórico anterior (seis meses antes da janela) identifica o pagador; entrada sem pagador reconhecido nunca liquida a competência.
        var historyFrom = new DateOnly(from.Year, from.Month, 1).AddMonths(-1 - IncomeInference.WindowMonths);
        var nonRevenue = Saldo360.Infrastructure.Transactions.FinancialTransactionKpi.NonRevenueCategoryIds(db.FinancialCategories.AsNoTracking());
        var receiptRows = await db.FinancialTransactions.AsNoTracking()
            .Where(t => t.WorkspaceId == workspaceId && !t.IsCancelled && t.AccountId == settings.AccountId && t.Type == CategoryType.Income
                && (t.CategoryId == null || !nonRevenue.Contains(t.CategoryId))
                && t.Origin != Saldo360.Domain.Transactions.FinancialTransactionOrigin.PluggyRefund && t.TransactionDate >= historyFrom && t.TransactionDate <= through && t.TransactionDate <= today)
            .Select(t => new IncomeReceipt(t.TransactionDate, t.Amount, t.Description)).ToListAsync(ct);

        // Cada recebimento vinculado é consumido uma única vez: competências com o mesmo mês de pagamento dividem o que entrou, da mais antiga para a mais nova. O histórico do pagador
        // diz QUEM pagou, não QUAL competência: se há mais de uma competência disputando o mesmo dinheiro (mesmo mês ou valor atrasado anterior), o vínculo é sinalizado como ambíguo.
        // O valor atrasado que tem o próprio pagamento provável no mês dele (primeiro recebimento numa conta nova), ou que foi pago numa conta PJ já encerrada, não disputa.
        var pools = new Dictionary<DateOnly, IncomeReceiptEvidence>();
        var candidates = new List<(DateOnly Worked, DateOnly Payment, IncomeForecastMonthOverride? Adjust)>();
        foreach (var worked in IncomeForecastCalculator.WorkedMonthsFor(settings, taxBasisFrom, through))
        {
            overrides.TryGetValue(worked, out var adjust);
            var payment = adjust?.PaymentDate ?? IncomeForecastCalculator.PaymentDateFor(settings, worked);
            if (payment >= taxBasisFrom && payment <= through) candidates.Add((worked, payment, adjust));
        }
        var paidInClosedAccount = candidates.Any(c => c.Payment < today)
            ? await ClosedPjReceiptMonthsAsync(db, workspaceId, settings.AccountId, candidates.Min(c => c.Payment), today, ct) : [];
        bool Disputes(IncomeForecastOccurrence o) => o.Overdue && !o.ProbablyReceived
            && !(o.RealizedAmount == 0m && paidInClosedAccount.Contains(new DateOnly(o.PaymentDate.Year, o.PaymentDate.Month, 1)));
        var occurrences = new List<IncomeForecastOccurrence>();
        foreach (var (worked, payment, adjust) in candidates.OrderBy(c => c.Payment).ThenBy(c => c.Worked))
        {
            var paymentMonth = new DateOnly(payment.Year, payment.Month, 1);
            if (!pools.TryGetValue(paymentMonth, out var pool))
                pool = IncomeForecastCalculator.Classify(
                    receiptRows.Where(r => r.Date.Year == payment.Year && r.Date.Month == payment.Month),
                    receiptRows.Where(r => r.Date < paymentMonth && r.Date >= paymentMonth.AddMonths(-IncomeInference.WindowMonths)));
            var occurrence = IncomeForecastCalculator.Occurrence(settings, worked, IncomeForecastCalculator.BusinessDays(worked, userNonWorking), adjust, pool, today);
            var competing = candidates.Count(c => new DateOnly(c.Payment.Year, c.Payment.Month, 1) == paymentMonth) > 1 || occurrences.Any(Disputes);
            occurrences.Add(competing && pool.Linked > 0m ? occurrence with { Ambiguous = true } : occurrence);
            pools[paymentMonth] = new(Math.Max(0m, pool.Linked - occurrence.GrossAmount), 0m);
        }
        // Tributos pagos ou cadastrados (DAS, INSS etc.) saem da reserva de 11% do mês: a reserva fica inteira e o pagamento a consome (nunca reserva e pagamento juntos).
        var (taxPaid, taxSettled) = await TaxPaidByMonthAsync(db, workspaceId, settings.AccountId, new DateOnly(from.Year, from.Month, 1), through, today, ct);
        var noObligation = new HashSet<DateOnly>();
        var actualTaxReserves = settings.IsActive && settings.TaxReservePercent > 0m
            ? IncomeForecastCalculator.TaxReservesByReceiptMonth(receiptRows, settings.TaxReservePercent, today, noObligation)
            : null;
        var taxReserves = actualTaxReserves is null ? null
            : IncomeForecastCalculator.TaxReservesByReceiptMonth(receiptRows, settings.TaxReservePercent, today, noObligation, occurrences);
        return new(settings, occurrences.Where(o => o.PaymentDate >= from).ToList(), taxPaid.Keys.ToHashSet(), inferred is not null, inferred?.MonthsUsed ?? 0, taxReserves, actualTaxReserves)
            { TaxPaidByMonth = taxPaid, TaxSettledByMonth = taxSettled };
    }

    /// <summary>Meses em que outra conta PJ, já encerrada (inativa), teve recebimento operacional: evidência de que a competência foi paga antes da troca de conta.</summary>
    private static async Task<HashSet<DateOnly>> ClosedPjReceiptMonthsAsync(Saldo360DbContext db, Guid workspaceId, Guid accountId, DateOnly firstPayment, DateOnly today, CancellationToken ct)
    {
        var from = new DateOnly(firstPayment.Year, firstPayment.Month, 1);
        var nonRevenue = Saldo360.Infrastructure.Transactions.FinancialTransactionKpi.NonRevenueCategoryIds(db.FinancialCategories.AsNoTracking());
        var closed = db.FinancialAccounts.AsNoTracking().Where(a => a.WorkspaceId == workspaceId && a.Id != accountId && !a.IsActive && a.Scope == Saldo360.Domain.Accounts.FinancialScope.PJ).Select(a => a.Id);
        var receipts = await db.FinancialTransactions.AsNoTracking()
            .Where(t => t.WorkspaceId == workspaceId && !t.IsCancelled && closed.Contains(t.AccountId) && t.Type == CategoryType.Income && (t.CategoryId == null || !nonRevenue.Contains(t.CategoryId))
                && t.Origin != Saldo360.Domain.Transactions.FinancialTransactionOrigin.PluggyRefund && t.TransactionDate >= from && t.TransactionDate <= today)
            .Select(t => new { t.TransactionDate, t.Description }).ToListAsync(ct);
        return receipts.Where(r => IncomeInference.IsOperational(r.Description)).Select(r => new DateOnly(r.TransactionDate.Year, r.TransactionDate.Month, 1)).ToHashSet();
    }

    /// <summary>
    /// Sem configuração (PROJ-06): usa o faturamento profissional recente da conta PJ com mais recebimentos operacionais. Exclui rendimentos, estornos e devoluções (por descrição e
    /// origem) e entradas que espelham uma saída de mesmo valor em outra conta do próprio orçamento (transferência interna). Sem meses suficientes, não infere. Tributos não são
    /// inferidos (reserva 0%): ficam sinalizados como não configurados.
    /// </summary>
    private static async Task<(IncomeForecastSettings Settings, InferredIncome Inferred)?> InferAsync(Saldo360DbContext db, Guid workspaceId, DateOnly from, CancellationToken ct)
    {
        var currentMonth = new DateOnly(from.Year, from.Month, 1);
        var start = currentMonth.AddMonths(-IncomeInference.WindowMonths); var end = currentMonth.AddDays(-1);
        var pjAccounts = await db.FinancialAccounts.AsNoTracking().Where(a => a.WorkspaceId == workspaceId && a.IsActive && a.Scope == Saldo360.Domain.Accounts.FinancialScope.PJ).Select(a => a.Id).ToListAsync(ct);
        if (pjAccounts.Count == 0) return null;
        var nonRevenue = Saldo360.Infrastructure.Transactions.FinancialTransactionKpi.NonRevenueCategoryIds(db.FinancialCategories.AsNoTracking());
        var incomes = await db.FinancialTransactions.AsNoTracking()
            .Where(t => t.WorkspaceId == workspaceId && !t.IsCancelled && t.Type == CategoryType.Income && t.Origin != Saldo360.Domain.Transactions.FinancialTransactionOrigin.PluggyRefund
                && (t.CategoryId == null || !nonRevenue.Contains(t.CategoryId))
                && pjAccounts.Contains(t.AccountId) && t.TransactionDate >= start && t.TransactionDate <= end)
            .Select(t => new { t.AccountId, t.TransactionDate, t.Amount, t.Description }).ToListAsync(ct);
        if (incomes.Count == 0) return null;
        var outgoing = await db.FinancialTransactions.AsNoTracking()
            .Where(t => t.WorkspaceId == workspaceId && !t.IsCancelled && t.Type == CategoryType.Expense && t.TransactionDate >= start.AddDays(-3) && t.TransactionDate <= end.AddDays(3))
            .Select(t => new { t.AccountId, t.TransactionDate, t.Amount }).ToListAsync(ct);
        var operational = incomes.Where(i => !outgoing.Any(o => o.AccountId != i.AccountId && o.Amount == i.Amount && Math.Abs(o.TransactionDate.DayNumber - i.TransactionDate.DayNumber) <= 3)).ToList();
        var account = operational.Where(i => IncomeInference.IsOperational(i.Description)).GroupBy(i => i.AccountId).OrderByDescending(g => g.Sum(i => i.Amount)).Select(g => g.Key).Cast<Guid?>().FirstOrDefault();
        if (account is null) return null;
        var inferred = IncomeInference.Infer(operational.Where(i => i.AccountId == account).Select(i => new OperationalReceipt(i.TransactionDate, i.Amount, i.Description)), currentMonth);
        return inferred is null ? null : (new IncomeForecastSettings(account.Value, 0m, 0m, inferred.PaymentDay, 0, 0m, 0m, true), inferred);
    }

    private static bool IsTax(string description)
    {
        var text = " " + description.ToUpperInvariant() + " ";
        return TaxWords.Any(word => text.Contains(word.StartsWith("DAS") ? " DAS " : word, StringComparison.Ordinal));
    }

    /// <summary>
    /// Tributos da conta PJ por mês: pagos (lançamentos realizados no mês todo) mais os ainda a pagar já cadastrados (previstos e recorrências de hoje em diante, para não
    /// somar de novo um previsto vencido que já virou pagamento). O DAS pago por Pix chega só com o favorecido ("MINISTERIO DA FAZENDA"), por isso ele conta como tributo.
    /// </summary>
    private static async Task<(IReadOnlyDictionary<DateOnly, decimal> Paid, IReadOnlyDictionary<DateOnly, decimal> Settled)> TaxPaidByMonthAsync(Saldo360DbContext db, Guid workspaceId, Guid accountId, DateOnly from, DateOnly through, DateOnly today,
        CancellationToken ct)
    {
        var items = new List<(DateOnly Date, decimal Amount)>();
        // A pagar: a MESMA regra de pendência do saldo projetado (previsão sem pagamento vinculado, valor confirmado quando há, e recorrência só no mês sem previsão própria).
        var pendingFrom = from > today ? from : today;
        var upcoming = await FixedObligationReader.LoadVirtualPendingAsync(db, workspaceId, pendingFrom, through, today, ct);
        items.AddRange(upcoming.Where(o => o.AccountId == accountId && o.Type == CategoryType.Expense && IsTax(o.Description)).Select(o => (o.DueDate, o.PlannedAmount)));
        var planned = await db.PendingPlanned(workspaceId).Where(p => p.AccountId == accountId && p.Type == CategoryType.Expense && p.DueDate >= pendingFrom && p.DueDate <= through)
            .Select(p => new { p.Description, p.DueDate, Amount = p.ConfirmedAmount ?? p.Amount }).ToListAsync(ct);
        items.AddRange(planned.Where(p => IsTax(p.Description)).Select(p => (p.DueDate, p.Amount)));
        var paid = await db.FinancialTransactions.AsNoTracking().Where(t => t.WorkspaceId == workspaceId && t.AccountId == accountId && t.Type == CategoryType.Expense && !t.IsCancelled
            && t.TransactionDate >= from && t.TransactionDate <= through).Select(t => new { t.Description, t.TransactionDate, t.Amount }).ToListAsync(ct);
        var settled = paid.Where(t => IsTax(t.Description)).Select(t => (Date: t.TransactionDate, t.Amount)).ToList();
        static Dictionary<DateOnly, decimal> ByMonth(IEnumerable<(DateOnly Date, decimal Amount)> rows) =>
            rows.Where(i => i.Amount > 0m).GroupBy(i => new DateOnly(i.Date.Year, i.Date.Month, 1)).ToDictionary(g => g.Key, g => g.Sum(i => i.Amount));
        return (ByMonth(items.Concat(settled)), ByMonth(settled));
    }
}
