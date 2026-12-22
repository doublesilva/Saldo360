using Microsoft.EntityFrameworkCore;
using Saldo360.Application.Classification;
using Saldo360.Domain.Categories;
using Saldo360.Domain.CreditCards;
using Saldo360.Infrastructure.Persistence;

namespace Saldo360.Infrastructure.Budgets;

internal sealed class ExpenseNatureBatchRepository(Saldo360DbContext db) : IExpenseNatureBatchRepository
{
    public async Task<bool> ApplyAsync(Guid workspaceId, Guid userId, IReadOnlyCollection<Guid> transactionIds, IReadOnlyCollection<Guid> purchaseIds, ExpenseNature nature, DateTimeOffset now, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var changed = await db.FinancialTransactions
            .Where(t => t.WorkspaceId == workspaceId && transactionIds.Contains(t.Id) && t.Type == CategoryType.Expense && !t.IsCancelled && t.Nature == ExpenseNature.Undefined)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.Nature, nature).SetProperty(t => t.UpdatedAt, now).SetProperty(t => t.UpdatedByUserId, userId), ct);
        changed += await db.FinancialCreditCardPurchases
            .Where(p => p.WorkspaceId == workspaceId && purchaseIds.Contains(p.Id) && p.Status == CreditCardPurchaseStatus.Active && p.Nature == ExpenseNature.Undefined)
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.Nature, nature).SetProperty(p => p.UpdatedAt, now).SetProperty(p => p.UpdatedByUserId, userId), ct);
        if (changed != transactionIds.Count + purchaseIds.Count) return false; // sem confirmar a transação, nada é gravado
        await transaction.CommitAsync(ct);
        return true;
    }
}
