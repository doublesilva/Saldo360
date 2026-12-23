using Microsoft.EntityFrameworkCore;
using Saldo360.Application.MonthlyPlan;
using Saldo360.Domain.Accounts;
using Saldo360.Infrastructure.Persistence;

namespace Saldo360.Infrastructure.Dashboard;

internal sealed class OverdraftExitPlanRepository(Saldo360DbContext db) : IOverdraftExitPlanRepository
{
    private IQueryable<OverdraftExitPlan> Active(Guid workspaceId, Guid accountId) =>
        db.OverdraftExitPlans.Where(x => x.WorkspaceId == workspaceId && x.AccountId == accountId && x.EndedAt == null);

    public Task<OverdraftExitPlan?> ActiveAsync(Guid workspaceId, Guid accountId, CancellationToken ct) => Active(workspaceId, accountId).AsNoTracking().SingleOrDefaultAsync(ct);

    public async Task ReplaceAsync(OverdraftExitPlan plan, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM financial_workspaces WHERE id = {plan.WorkspaceId} FOR UPDATE", ct); // duas gravações ao mesmo tempo: a última vale
        await EndAsync(plan.WorkspaceId, plan.AccountId, plan.CreatedAt, ct);
        db.Add(plan);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public Task<int> EndAsync(Guid workspaceId, Guid accountId, DateTimeOffset now, CancellationToken ct) =>
        Active(workspaceId, accountId).ExecuteUpdateAsync(set => set.SetProperty(x => x.EndedAt, now), ct);
}
