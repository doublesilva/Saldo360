using Microsoft.EntityFrameworkCore;
using Npgsql;
using Saldo360.Application.Debts;
using Saldo360.Domain.Debts;
using Saldo360.Domain.Recurrences;

namespace Saldo360.Infrastructure.Debts;

internal sealed partial class FinancialDebtRepository
{
    public const string TrackedRecurrenceIndex = "ix_financial_debts_tracked_recurrence";

    public Task<FinancialRecurrence?> FindRecurrenceAsync(Guid workspaceId, Guid recurrenceId, CancellationToken ct) =>
        db.FinancialRecurrences.AsNoTracking().SingleOrDefaultAsync(r => r.WorkspaceId == workspaceId && r.Id == recurrenceId, ct);

    public async Task<IReadOnlyList<TrackableRecurrenceDto>> ListTrackableAsync(Guid workspaceId, CancellationToken ct)
    {
        var rows = await (from r in db.FinancialRecurrences.AsNoTracking()
                          join a in db.FinancialAccounts.AsNoTracking() on r.FinancialAccountId equals (Guid?)a.Id
                          join c in db.FinancialCategories.AsNoTracking() on r.FinancialCategoryId equals c.Id
                          where r.WorkspaceId == workspaceId && a.WorkspaceId == workspaceId && a.IsActive
                              && !db.FinancialDebts.Any(d => d.WorkspaceId == workspaceId && d.TrackedRecurrenceId == r.Id)
                          orderby r.Description, r.Id
                          select new { Recurrence = r, AccountName = a.Name, Category = c.Name,
                              Parent = db.FinancialCategories.Where(p => p.Id == c.ParentCategoryId).Select(p => p.Name).FirstOrDefault() }).ToListAsync(ct);
        return rows.Where(x => DebtTracking.Blocker(x.Recurrence) is null)
            .Select(x => new TrackableRecurrenceDto(x.Recurrence.Id, x.Recurrence.Description, x.Recurrence.FinancialAccountId!.Value, x.AccountName,
                x.Parent is null ? x.Category : $"{x.Parent} / {x.Category}", x.Recurrence.Amount, x.Recurrence.IsEstimated, x.Recurrence.OccurrenceCount)).ToList();
    }

    public async Task<bool> TryAddTrackedAsync(FinancialDebt debt, CancellationToken ct)
    {
        db.FinancialDebts.Add(debt);
        try { await db.SaveChangesAsync(ct); return true; }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: TrackedRecurrenceIndex })
        {
            db.Entry(debt).State = EntityState.Detached;
            return false;
        }
    }

    private async Task<DebtDto?> GetWithTrackingAsync(IQueryable<DebtDto> query, Guid workspaceId, CancellationToken ct) =>
        await query.SingleOrDefaultAsync(ct) is { } debt ? (await WithTrackingAsync([debt], workspaceId, ct))[0] : null;

    /// <summary>Conta, valor e parcelas pagas de uma dívida ligada são sempre os da recorrência.</summary>
    private async Task<IReadOnlyList<DebtDto>> WithTrackingAsync(List<DebtDto> debts, Guid workspaceId, CancellationToken ct)
    {
        var ids = debts.Select(d => d.Id).ToList();
        var linked = await (from d in db.FinancialDebts.AsNoTracking()
                            join r in db.FinancialRecurrences.AsNoTracking() on d.TrackedRecurrenceId equals (Guid?)r.Id
                            where d.WorkspaceId == workspaceId && r.WorkspaceId == workspaceId && ids.Contains(d.Id)
                            select new { DebtId = d.Id, CountDate = d.PaidCountDate!.Value, r.Id, r.Description, r.Status, r.Amount, r.FinancialAccountId }).ToListAsync(ct);
        if (linked.Count == 0) return debts;
        var paid = await PaidCompetencesAsync(workspaceId, linked.Select(l => l.Id).ToList(), ct);
        var byDebt = linked.ToDictionary(l => l.DebtId);
        return debts.Select(d =>
        {
            if (!byDebt.TryGetValue(d.Id, out var link)) return d;
            var since = paid.Where(p => p.RecurrenceId == link.Id && p.Date > link.CountDate).Select(p => p.Competence).Distinct().Count();
            var total = d.InstallmentCount ?? 0;
            var count = Math.Min(total, (d.PaidInstallmentCount ?? 0) + since);
            return d with { PaidInstallmentCount = count, InstallmentAmount = link.Amount, ResponsibleAccountId = link.FinancialAccountId,
                Tracking = new(link.Id, link.Description, link.Status, link.CountDate, since, total - count) };
        }).ToList();
    }

    private sealed record PaidCompetence(Guid RecurrenceId, DateOnly Competence, DateOnly Date);

    /// <summary>
    /// Competências pagas das recorrências: vínculo com a movimentação do banco (da recorrência ou da previsão dela) ou previsão da série realizada à mão.
    /// Lido dos vínculos, e não do calendário da recorrência, para o histórico continuar contando depois que ela é pausada ou encerrada.
    /// </summary>
    private async Task<List<PaidCompetence>> PaidCompetencesAsync(Guid workspaceId, List<Guid> recurrenceIds, CancellationToken ct)
    {
        var materialized = await (from m in db.FinancialRecurrenceMaterializations.AsNoTracking()
                                  where m.WorkspaceId == workspaceId && recurrenceIds.Contains(m.RecurrenceId) && m.PlannedTransactionId != null
                                  select new { PlannedId = m.PlannedTransactionId!.Value, m.RecurrenceId, Date = m.ScheduledDate }).ToListAsync(ct);
        var exceptions = await (from p in db.FinancialPlannedTransactions.AsNoTracking()
                                where p.WorkspaceId == workspaceId && p.ExceptionRecurrenceId != null && recurrenceIds.Contains(p.ExceptionRecurrenceId.Value)
                                select new { PlannedId = p.Id, RecurrenceId = p.ExceptionRecurrenceId!.Value, Date = p.ExceptionCompetence!.Value }).ToListAsync(ct);
        // A exceção de competência prevalece, como na leitura das obrigações fixas.
        var series = materialized.Concat(exceptions).GroupBy(x => x.PlannedId).ToDictionary(g => g.Key, g => g.Last());
        var plannedIds = series.Keys.ToList();
        var settled = await (from s in db.FinancialObligationSettlements.AsNoTracking()
                             join t in db.FinancialTransactions.AsNoTracking() on s.FinancialTransactionId equals t.Id
                             where s.WorkspaceId == workspaceId && s.RemovedAt == null && t.WorkspaceId == workspaceId && !t.IsCancelled
                                 && (s.RecurrenceId != null && recurrenceIds.Contains(s.RecurrenceId.Value) || s.PlannedTransactionId != null && plannedIds.Contains(s.PlannedTransactionId.Value))
                             select new { s.RecurrenceId, s.PlannedTransactionId, s.Competence, t.TransactionDate }).ToListAsync(ct);
        var realized = await db.FinancialTransactions.AsNoTracking()
            .Where(t => t.WorkspaceId == workspaceId && !t.IsCancelled && t.PlannedTransactionId != null && plannedIds.Contains(t.PlannedTransactionId.Value))
            .Select(t => new { PlannedId = t.PlannedTransactionId!.Value, t.TransactionDate }).ToListAsync(ct);
        var result = new List<PaidCompetence>();
        foreach (var s in settled)
        {
            var planned = s.PlannedTransactionId is { } id ? series.GetValueOrDefault(id) : null;
            if ((planned?.RecurrenceId ?? s.RecurrenceId) is { } recurrence) result.Add(new(recurrence, Month(planned?.Date ?? s.Competence), s.TransactionDate));
        }
        result.AddRange(realized.Select(t => new PaidCompetence(series[t.PlannedId].RecurrenceId, Month(series[t.PlannedId].Date), t.TransactionDate)));
        return result;
    }

    private static DateOnly Month(DateOnly date) => new(date.Year, date.Month, 1);
}
