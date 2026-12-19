using Microsoft.EntityFrameworkCore;
using Saldo360.Application.Pluggy;
using Saldo360.Domain.Categories;
using Saldo360.Domain.Pluggy;
using Saldo360.Infrastructure.Persistence;

namespace Saldo360.Infrastructure.CreditCards;

/// <summary>Pix no cartão cuja despesa já conta na conta: por transação importada e por compra lançada. Só leitura: nada é gravado, então cancelar a despesa da conta devolve a cobrança inteira ao orçamento.</summary>
internal sealed record CardPixSpending(IReadOnlyDictionary<Guid, CardPixMatch> ByTransaction, IReadOnlyDictionary<Guid, CardPixMatch> ByPurchase)
{
    public decimal OfPurchase(Guid purchaseId, decimal charged) => ByPurchase.TryGetValue(purchaseId, out var match) ? match.AlreadySpent(charged) : 0m;
}

internal static class CardPixFundingReader
{
    private static readonly CardPixSpending None = new(new Dictionary<Guid, CardPixMatch>(), new Dictionary<Guid, CardPixMatch>());

    public static Task<CardPixSpending> LoadAsync(Saldo360DbContext db, Guid workspaceId, CancellationToken ct) =>
        RequestReadSharing.ReadAsync(db, (nameof(CardPixFundingReader), workspaceId), () => ReadAsync(db, workspaceId, ct), ct);

    private static async Task<CardPixSpending> ReadAsync(Saldo360DbContext db, Guid workspaceId, CancellationToken ct)
    {
        // Filtro amplo na consulta (qualquer descrição com "pix"); a regra é do CardPixFunding.
        var rows = await (from t in db.PluggyImportedTransactions.AsNoTracking()
                          join l in db.PluggyAccountLinks.AsNoTracking() on new { t.WorkspaceId, t.ConnectionId, t.PluggyAccountId } equals new { l.WorkspaceId, l.ConnectionId, l.PluggyAccountId }
                          where t.WorkspaceId == workspaceId && (EF.Functions.ILike(t.Description ?? t.DescriptionRaw ?? "", "pix %") || l.Kind == PluggyLinkedAccountKind.Bank && EF.Functions.ILike(t.Description ?? t.DescriptionRaw ?? "", "%liberado para pix%"))
                          select new { Transaction = t, l.Kind }).ToListAsync(ct);
        var matches = CardPixFunding.Match(rows.Select(r => (r.Transaction, r.Kind)));
        if (matches.Count == 0) return None;

        var bankIds = matches.Values.Select(m => m.BankTransactionId).Distinct().ToList();
        var counted = (await (from p in db.PluggyPostings.AsNoTracking()
                              join f in db.FinancialTransactions.AsNoTracking() on p.FinancialTransactionId equals (Guid?)f.Id
                              where p.WorkspaceId == workspaceId && bankIds.Contains(p.ImportedTransactionId) && p.State == PluggyPostingState.Applied
                                 && f.WorkspaceId == workspaceId && f.Type == CategoryType.Expense && !f.IsCancelled
                              select p.ImportedTransactionId).ToListAsync(ct)).ToHashSet();
        var byTransaction = matches.Where(m => counted.Contains(m.Value.BankTransactionId)).ToDictionary(m => m.Key, m => m.Value);
        if (byTransaction.Count == 0) return None;

        var cardIds = byTransaction.Keys.ToList();
        var purchases = await db.PluggyPostings.AsNoTracking()
            .Where(p => p.WorkspaceId == workspaceId && p.State == PluggyPostingState.Applied && p.CreditCardPurchaseId != null && cardIds.Contains(p.ImportedTransactionId))
            .Select(p => new { p.ImportedTransactionId, PurchaseId = p.CreditCardPurchaseId!.Value }).ToListAsync(ct);
        return new(byTransaction, purchases.ToDictionary(p => p.PurchaseId, p => byTransaction[p.ImportedTransactionId]));
    }
}
