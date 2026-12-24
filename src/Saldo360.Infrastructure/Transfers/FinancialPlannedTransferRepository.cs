using Microsoft.EntityFrameworkCore;
using Saldo360.Application.Transfers;
using Saldo360.Domain.Transfers;
using Saldo360.Infrastructure.Persistence;

namespace Saldo360.Infrastructure.Transfers;

/// <summary>
/// Associação automática entre previsão e transferência realizada, SÓ quando é inequívoca: mesma origem, mesmo destino, mesmo valor e até <see cref="ToleranceDays"/> dias de distância, com
/// exatamente uma transferência candidata para a previsão E exatamente uma previsão candidata para a transferência. Qualquer ambiguidade fica para o usuário (candidatas na listagem).
/// Antes disso, completa as ocorrências das regras mensais (<see cref="PlannedTransferRecurrences"/>). Também libera a associação cuja transferência foi cancelada (a previsão volta a projetar). Idempotente; não cria nem apaga transferências.
/// </summary>
internal static class PlannedTransferReconciler
{
    public const int ToleranceDays = 3;

    public static async Task<int> ReconcileAsync(Saldo360DbContext db, Guid workspaceId, DateTimeOffset now, CancellationToken ct)
    {
        await PlannedTransferRecurrences.ExtendAsync(db, workspaceId, Saldo360.Domain.Common.BusinessCalendar.Today(now), now, ct);
        var changed = 0;
        var planned = await db.FinancialPlannedTransfers.Where(p => p.WorkspaceId == workspaceId && !p.IsCancelled).ToListAsync(ct);
        var transfers = await db.FinancialTransfers.AsNoTracking().Where(t => t.WorkspaceId == workspaceId)
            .Select(t => new { t.Id, t.SourceAccountId, t.DestinationAccountId, t.Amount, t.TransferDate, t.IsCancelled }).ToListAsync(ct);
        var byId = transfers.ToDictionary(t => t.Id);
        foreach (var item in planned.Where(p => p.RealizedTransferId is { } id && byId.TryGetValue(id, out var t) && t.IsCancelled))
            if (item.Release()) changed++;
        var linked = planned.Where(p => p.RealizedTransferId is not null).Select(p => p.RealizedTransferId!.Value).ToHashSet();
        var openPlans = planned.Where(p => p.RealizedTransferId is null).ToList();
        var freeTransfers = transfers.Where(t => !t.IsCancelled && !linked.Contains(t.Id)).ToList();
        bool Matches(FinancialPlannedTransfer p, dynamic t) =>
            p.SourceAccountId == t.SourceAccountId && p.DestinationAccountId == t.DestinationAccountId && p.Amount == t.Amount && Math.Abs(p.DueDate.DayNumber - t.TransferDate.DayNumber) <= ToleranceDays;
        foreach (var plan in openPlans)
        {
            var candidates = freeTransfers.Where(t => Matches(plan, t)).ToList();
            if (candidates.Count != 1) continue;
            var transfer = candidates[0];
            if (openPlans.Count(other => Matches(other, transfer)) != 1) continue;
            plan.Link(transfer.Id, PlannedTransferLinkOrigin.Inferred, now);
            freeTransfers.Remove(transfer);
            changed++;
        }
        if (changed > 0) await db.SaveChangesAsync(ct);
        return changed;
    }
}

internal sealed class FinancialPlannedTransferRepository(Saldo360DbContext db) : IFinancialPlannedTransferRepository
{
    private async Task<bool> TryInsertAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); return true; }
        catch (DbUpdateException exception) when (exception.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation }) { db.ChangeTracker.Clear(); return false; }
    }

    public async Task<bool> AddAsync(FinancialPlannedTransfer planned, CancellationToken ct)
    {
        db.FinancialPlannedTransfers.Add(planned);
        if (!await TryInsertAsync(ct)) return false;
        // Uma transferência já realizada pode cumprir a previsão recém-criada.
        await PlannedTransferReconciler.ReconcileAsync(db, planned.WorkspaceId, DateTimeOffset.UtcNow, ct);
        return true;
    }

    public async Task<bool> AddAsync(FinancialPlannedTransferRecurrence recurrence, CancellationToken ct)
    {
        db.FinancialPlannedTransferRecurrences.Add(recurrence);
        if (!await TryInsertAsync(ct)) return false;
        await PlannedTransferReconciler.ReconcileAsync(db, recurrence.WorkspaceId, recurrence.CreatedAt, ct);
        return true;
    }

    public Task<bool> HasSameRecurrenceAsync(Guid workspaceId, TransferDetails details, CancellationToken ct) =>
        db.FinancialPlannedTransferRecurrences.AnyAsync(r => r.WorkspaceId == workspaceId && r.EndedAt == null && r.SourceAccountId == details.SourceAccountId
            && r.DestinationAccountId == details.DestinationAccountId && r.Amount == details.Amount && r.FirstDate.Day == details.TransferDate.Day, ct);

    public async Task<bool> HasSameInMonthAsync(Guid workspaceId, TransferDetails details, CancellationToken ct)
    {
        var first = new DateOnly(details.TransferDate.Year, details.TransferDate.Month, 1);
        var next = first.AddMonths(1);
        return await db.FinancialPlannedTransfers.AnyAsync(p => p.WorkspaceId == workspaceId && !p.IsCancelled && p.SourceAccountId == details.SourceAccountId && p.DestinationAccountId == details.DestinationAccountId
                && p.Amount == details.Amount && p.DueDate >= first && p.DueDate < next, ct)
            || await db.FinancialTransfers.AnyAsync(t => t.WorkspaceId == workspaceId && !t.IsCancelled && t.SourceAccountId == details.SourceAccountId && t.DestinationAccountId == details.DestinationAccountId
                && t.Amount == details.Amount && t.TransferDate >= first && t.TransferDate < next, ct);
    }

    public async Task<bool> EndRecurrenceAsync(Guid workspaceId, Guid id, Guid userId, DateOnly today, DateTimeOffset now, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await db.FinancialPlannedTransferRecurrences.SingleOrDefaultAsync(r => r.WorkspaceId == workspaceId && r.Id == id, ct) is not { } rule) return false;
        if (rule.End(userId, now))
        {
            // Primeiro a regra: a partir daqui nenhuma passada simultânea cria ocorrência nova.
            await db.SaveChangesAsync(ct);
            foreach (var item in await db.FinancialPlannedTransfers.Where(p => p.RecurrenceId == id && !p.IsCancelled && p.RealizedTransferId == null && p.DueDate >= today).ToListAsync(ct)) item.Cancel(userId, now);
            await db.SaveChangesAsync(ct);
        }
        await transaction.CommitAsync(ct);
        return true;
    }

    public async Task<IReadOnlyList<PlannedTransferRecurrenceDto>> ListRecurrencesAsync(Guid workspaceId, DateOnly today, CancellationToken ct) =>
        await (from r in db.FinancialPlannedTransferRecurrences.AsNoTracking()
               where r.WorkspaceId == workspaceId && r.EndedAt == null
               join s in db.FinancialAccounts on r.SourceAccountId equals s.Id
               join d in db.FinancialAccounts on r.DestinationAccountId equals d.Id
               orderby r.CreatedAt, r.Id
               select new PlannedTransferRecurrenceDto(r.Id, new(s.Id, s.Name, s.Scope, s.IsActive), new(d.Id, d.Name, d.Scope, d.IsActive), r.Amount, r.FirstDate, r.Description,
                   db.FinancialPlannedTransfers.Where(p => p.RecurrenceId == r.Id && !p.IsCancelled && p.RealizedTransferId == null && p.DueDate >= today).Min(p => (DateOnly?)p.DueDate))).ToListAsync(ct);

    public Task<Saldo360.Domain.Planning.FinancialPlanLine?> FindPlanLineAsync(Guid workspaceId, Guid lineId, CancellationToken ct) =>
        db.FinancialPlanLines.AsNoTracking().SingleOrDefaultAsync(l => l.WorkspaceId == workspaceId && l.Id == lineId && !l.IsArchived && l.Kind == Saldo360.Domain.Planning.PlanLineKind.Transfer, ct);

    public Task<FinancialPlannedTransfer?> FindAsync(Guid workspaceId, Guid id, CancellationToken ct) =>
        db.FinancialPlannedTransfers.SingleOrDefaultAsync(p => p.WorkspaceId == workspaceId && p.Id == id, ct);

    public Task SaveChangesAsync(CancellationToken ct) => db.SaveChangesAsync(ct);

    public async Task<IReadOnlyList<PlannedTransferDto>> ListAsync(Guid workspaceId, DateOnly from, DateOnly to, bool includeCancelled, DateOnly today, CancellationToken ct)
    {
        var query = db.FinancialPlannedTransfers.AsNoTracking().Where(p => p.WorkspaceId == workspaceId && p.DueDate >= from && p.DueDate <= to);
        if (!includeCancelled) query = query.Where(p => !p.IsCancelled);
        return await Project(query, today, ct);
    }

    public async Task<PlannedTransferDto?> GetAsync(Guid workspaceId, Guid id, DateOnly today, CancellationToken ct) =>
        (await Project(db.FinancialPlannedTransfers.AsNoTracking().Where(p => p.WorkspaceId == workspaceId && p.Id == id), today, ct)).SingleOrDefault();

    public async Task<(Guid Source, Guid Destination, bool IsCancelled)?> FindTransferAsync(Guid workspaceId, Guid transferId, CancellationToken ct)
    {
        var row = await db.FinancialTransfers.AsNoTracking().Where(t => t.WorkspaceId == workspaceId && t.Id == transferId)
            .Select(t => new { t.SourceAccountId, t.DestinationAccountId, t.IsCancelled }).SingleOrDefaultAsync(ct);
        return row is null ? null : (row.SourceAccountId, row.DestinationAccountId, row.IsCancelled);
    }

    public Task<bool> IsTransferLinkedAsync(Guid workspaceId, Guid transferId, CancellationToken ct) =>
        db.FinancialPlannedTransfers.AnyAsync(p => p.WorkspaceId == workspaceId && p.RealizedTransferId == transferId, ct);

    private async Task<IReadOnlyList<PlannedTransferDto>> Project(IQueryable<FinancialPlannedTransfer> query, DateOnly today, CancellationToken ct)
    {
        var rows = await (from p in query.OrderBy(p => p.DueDate).ThenBy(p => p.Id)
                          join s in db.FinancialAccounts on new { p.WorkspaceId, Id = p.SourceAccountId } equals new { s.WorkspaceId, s.Id }
                          join d in db.FinancialAccounts on new { p.WorkspaceId, Id = p.DestinationAccountId } equals new { d.WorkspaceId, d.Id }
                          select new { p, Source = s, Destination = d,
                              Superseded = p.RecurrenceId != null && db.FinancialPlannedTransfers.Any(next => next.RecurrenceId == p.RecurrenceId && next.DueDate > p.DueDate && next.DueDate <= today) }).ToListAsync(ct);
        var open = rows.Where(r => r.p.IsPending).ToList();
        var candidatesByPlan = new Dictionary<Guid, IReadOnlyList<PlannedTransferCandidateDto>>();
        if (open.Count > 0)
        {
            var workspaceId = open[0].p.WorkspaceId;
            var linked = db.FinancialPlannedTransfers.Where(p => p.WorkspaceId == workspaceId && p.RealizedTransferId != null).Select(p => p.RealizedTransferId!.Value);
            var free = await db.FinancialTransfers.AsNoTracking().Where(t => t.WorkspaceId == workspaceId && !t.IsCancelled && !linked.Contains(t.Id))
                .Select(t => new { t.Id, t.SourceAccountId, t.DestinationAccountId, t.Amount, t.TransferDate, t.Description }).ToListAsync(ct);
            foreach (var r in open)
                candidatesByPlan[r.p.Id] = free.Where(t => t.SourceAccountId == r.p.SourceAccountId && t.DestinationAccountId == r.p.DestinationAccountId && Math.Abs(t.TransferDate.DayNumber - r.p.DueDate.DayNumber) <= 7)
                    .OrderBy(t => Math.Abs(t.TransferDate.DayNumber - r.p.DueDate.DayNumber)).Select(t => new PlannedTransferCandidateDto(t.Id, t.TransferDate, t.Amount, t.Description)).ToList();
        }
        return rows.Select(r => new PlannedTransferDto(r.p.Id, new(r.Source.Id, r.Source.Name, r.Source.Scope, r.Source.IsActive), new(r.Destination.Id, r.Destination.Name, r.Destination.Scope, r.Destination.IsActive),
            r.p.Amount, r.p.DueDate, r.p.Description, PlannedTransferStatus.Of(r.p.IsCancelled, r.p.RealizedTransferId, r.p.DueDate, today, r.Superseded), r.p.RealizedTransferId, r.p.LinkOrigin?.ToString(),
            r.p.CreatedAt, r.p.CancelledAt, candidatesByPlan.GetValueOrDefault(r.p.Id) ?? [], r.p.RecurrenceId, r.p.PlanLineId)).ToList();
    }
}
