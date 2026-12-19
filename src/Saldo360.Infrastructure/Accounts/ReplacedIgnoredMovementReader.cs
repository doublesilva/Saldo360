using Microsoft.EntityFrameworkCore;
using Saldo360.Application.Accounts.Reconciliation;
using Saldo360.Application.Pluggy;
using Saldo360.Domain.Categories;
using Saldo360.Domain.Pluggy;
using Saldo360.Infrastructure.Persistence;

namespace Saldo360.Infrastructure.Accounts;

/// <summary>
/// Movimentos efetivados que o usuário ignorou ou cancelou, mas cujo valor já está contabilizado por outro registro ativo (ex.: receita cancelada e registrada como
/// transferência). Fonte única do critério para a conciliação, a cobertura do mês e a referência de saldo. Somente leitura.
/// </summary>
internal static class ReplacedIgnoredMovementReader
{
    public static Task<IReadOnlySet<Guid>> LoadAsync(Saldo360DbContext db, Guid workspaceId, CancellationToken ct) =>
        RequestReadSharing.ReadAsync(db, (nameof(ReplacedIgnoredMovementReader), workspaceId), () => ReadAsync(db, workspaceId, ct), ct);

    private static async Task<IReadOnlySet<Guid>> ReadAsync(Saldo360DbContext db, Guid workspaceId, CancellationToken ct)
    {
        var rows = await (from p in db.PluggyPostings.AsNoTracking()
                          join t in db.PluggyImportedTransactions.AsNoTracking() on p.ImportedTransactionId equals t.Id
                          join l in db.PluggyAccountLinks.AsNoTracking() on p.AccountLinkId equals l.Id
                          where p.WorkspaceId == workspaceId && p.State == PluggyPostingState.Ignored && p.Reason != "BeforeImportFrom"
                             && t.Status == PluggyTransactionStatus.Posted && t.Date != null && l.Kind == PluggyLinkedAccountKind.Bank && l.FinancialAccountId != null
                          select new { t.Id, AccountId = l.FinancialAccountId!.Value, Date = t.Date!.Value, t.Amount, t.Currency, t.Type }).ToListAsync(ct);
        var ignored = rows.Select(r => new IgnoredMovementFact(r.Id, r.AccountId, PluggyFinancialMapper.BusinessDate(r.Date), SignedAmount(r.Amount, r.Currency, r.Type)))
            .Where(m => m.SignedAmount is not null).ToList();
        if (ignored.Count == 0) return new HashSet<Guid>();

        var accounts = ignored.Select(m => m.AccountId).Distinct().ToList();
        var dates = ignored.Select(m => m.Date).Distinct().ToList();
        var transactions = await db.FinancialTransactions.AsNoTracking()
            .Where(t => t.WorkspaceId == workspaceId && !t.IsCancelled && accounts.Contains(t.AccountId) && dates.Contains(t.TransactionDate))
            .Select(t => new { t.Id, t.AccountId, t.TransactionDate, t.Type, t.Amount }).ToListAsync(ct);
        var transfers = await db.FinancialTransfers.AsNoTracking()
            .Where(t => t.WorkspaceId == workspaceId && !t.IsCancelled && dates.Contains(t.TransferDate) && (accounts.Contains(t.SourceAccountId) || accounts.Contains(t.DestinationAccountId)))
            .Select(t => new { t.Id, t.SourceAccountId, t.DestinationAccountId, t.TransferDate, t.Amount }).ToListAsync(ct);
        if (transactions.Count == 0 && transfers.Count == 0) return new HashSet<Guid>();

        // Registro que já corresponde a OUTRO movimento aplicado da mesma conta não substitui ninguém: dois débitos iguais no mesmo dia são dois débitos.
        var applied = await (from p in db.PluggyPostings.AsNoTracking()
                             join l in db.PluggyAccountLinks.AsNoTracking() on p.AccountLinkId equals l.Id
                             where p.WorkspaceId == workspaceId && p.State == PluggyPostingState.Applied && l.FinancialAccountId != null && accounts.Contains(l.FinancialAccountId.Value)
                             select new { AccountId = l.FinancialAccountId!.Value, p.FinancialTransactionId, p.FinancialTransferId, p.CreditCardInvoicePaymentId }).ToListAsync(ct);
        var paymentIds = applied.Where(p => p.CreditCardInvoicePaymentId != null).Select(p => p.CreditCardInvoicePaymentId!.Value).ToList();
        var paymentTransactions = paymentIds.Count == 0 ? [] : await db.FinancialCreditCardInvoicePayments.AsNoTracking().Where(p => p.WorkspaceId == workspaceId && paymentIds.Contains(p.Id))
            .Select(p => p.TransactionId).ToListAsync(ct);
        var usedTransactions = applied.Where(p => p.FinancialTransactionId != null).Select(p => p.FinancialTransactionId!.Value).Concat(paymentTransactions).ToHashSet();
        var usedTransfers = applied.Where(p => p.FinancialTransferId != null).Select(p => (p.AccountId, p.FinancialTransferId!.Value)).ToHashSet();

        var free = transactions.Where(t => !usedTransactions.Contains(t.Id))
            .Select(t => new LedgerEffectFact(t.AccountId, t.TransactionDate, t.Type == CategoryType.Income ? t.Amount : -t.Amount))
            .Concat(transfers.Where(t => !usedTransfers.Contains((t.SourceAccountId, t.Id))).Select(t => new LedgerEffectFact(t.SourceAccountId, t.TransferDate, -t.Amount)))
            .Concat(transfers.Where(t => !usedTransfers.Contains((t.DestinationAccountId, t.Id))).Select(t => new LedgerEffectFact(t.DestinationAccountId, t.TransferDate, t.Amount)));
        return BalanceReconciliation.ReplacedIgnored(ignored, free);
    }

    /// <summary>Crédito soma, débito subtrai (valor absoluto). Sem tipo, valor ou em outra moeda não há como assinar com segurança.</summary>
    public static decimal? SignedAmount(decimal? value, string? currency, string? type)
    {
        if (value is not { } amount) return null;
        if (currency is { Length: > 0 } && !string.Equals(currency, "BRL", StringComparison.OrdinalIgnoreCase)) return null;
        if (string.Equals(type, "DEBIT", StringComparison.OrdinalIgnoreCase)) return -Math.Abs(amount);
        if (string.Equals(type, "CREDIT", StringComparison.OrdinalIgnoreCase)) return Math.Abs(amount);
        return null;
    }
}
