using Microsoft.EntityFrameworkCore;
using Npgsql;
using Saldo360.Application.NetWorth;
using Saldo360.Domain.Accounts;
using Saldo360.Domain.Categories;
using Saldo360.Domain.NetWorth;
using Saldo360.Domain.Transactions;
using Saldo360.Infrastructure.Persistence;
using Saldo360.Infrastructure.Transactions;

namespace Saldo360.Infrastructure.NetWorth;

internal sealed class NetWorthRepository(Saldo360DbContext db) : INetWorthRepository
{
    public async Task<IReadOnlyList<AssetFact>> ListAssetsAsync(Guid workspaceId, CancellationToken ct)
    {
        var assets = await db.FinancialAssets.AsNoTracking().Where(a => a.WorkspaceId == workspaceId && a.ArchivedAt == null).OrderBy(a => a.Name).ThenBy(a => a.Id).ToListAsync(ct);
        if (assets.Count == 0) return [];
        var valuations = (await db.FinancialAssetValuations.AsNoTracking().Where(v => v.WorkspaceId == workspaceId).OrderByDescending(v => v.ReferenceDate).ToListAsync(ct)).ToLookup(v => v.AssetId);
        return assets.Select(a => new AssetFact(a.Id, a.Name, a.Type, a.IsPaidOff, valuations[a.Id].Select(v => new AssetValuationFact(v.Id, v.ReferenceDate, v.Amount)).ToList())).ToList();
    }

    public Task<FinancialAsset?> FindAssetAsync(Guid workspaceId, Guid assetId, CancellationToken ct) =>
        db.FinancialAssets.SingleOrDefaultAsync(a => a.WorkspaceId == workspaceId && a.Id == assetId, ct);

    public async Task<IReadOnlyList<FinancialAssetValuation>> FindValuationsAsync(Guid workspaceId, Guid assetId, CancellationToken ct) =>
        await db.FinancialAssetValuations.Where(v => v.WorkspaceId == workspaceId && v.AssetId == assetId).ToListAsync(ct);

    public async Task<(IReadOnlyList<IncomeFact> Income, IReadOnlySet<DateOnly> HistoryMonths)> ReadPersonalIncomeAsync(Guid workspaceId, DateOnly from, DateOnly until, CancellationToken ct)
    {
        var personal = db.FinancialAccounts.Where(a => a.WorkspaceId == workspaceId && a.Scope == FinancialScope.PF).Select(a => a.Id);
        var nonRevenue = FinancialTransactionKpi.NonRevenueCategoryIds(db.FinancialCategories);
        var rows = await db.FinancialTransactions.AsNoTracking()
            .Where(t => t.WorkspaceId == workspaceId && !t.IsCancelled && t.TransactionDate >= from && t.TransactionDate < until && personal.Contains(t.AccountId))
            .GroupBy(t => new { t.CategoryId, t.TransactionDate.Year, t.TransactionDate.Month })
            .Select(g => new { g.Key.CategoryId, g.Key.Year, g.Key.Month,
                Income = g.Sum(t => t.Type == CategoryType.Income && t.Origin != FinancialTransactionOrigin.PluggyRefund && (t.CategoryId == null || !nonRevenue.Contains(t.CategoryId)) ? t.Amount : 0m) })
            .ToListAsync(ct);
        return (rows.Where(r => r.Income > 0m).Select(r => new IncomeFact(r.CategoryId, new(r.Year, r.Month, 1), r.Income)).ToList(), rows.Select(r => new DateOnly(r.Year, r.Month, 1)).ToHashSet());
    }

    public void Add(FinancialAsset asset) => db.FinancialAssets.Add(asset);
    public void Add(FinancialAssetValuation valuation) => db.FinancialAssetValuations.Add(valuation);
    public void Remove(FinancialAssetValuation valuation) => db.FinancialAssetValuations.Remove(valuation);
    public void Add(FinancialNetWorthSnapshot snapshot) => db.FinancialNetWorthSnapshots.Add(snapshot);

    public async Task<IReadOnlyList<FinancialNetWorthSnapshot>> ListSnapshotsAsync(Guid workspaceId, DateOnly before, int limit, CancellationToken ct) =>
        await db.FinancialNetWorthSnapshots.AsNoTracking().Where(s => s.WorkspaceId == workspaceId && s.Competence < before).OrderByDescending(s => s.Competence).Take(limit).ToListAsync(ct);

    public Task<FinancialNetWorthSnapshot?> FindSnapshotAsync(Guid workspaceId, DateOnly competence, CancellationToken ct) =>
        db.FinancialNetWorthSnapshots.SingleOrDefaultAsync(s => s.WorkspaceId == workspaceId && s.Competence == competence, ct);

    public async Task<bool> SaveAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); return true; }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation }) { db.ChangeTracker.Clear(); return false; }
    }
}
