using Microsoft.EntityFrameworkCore;
using Saldo360.Domain.Transfers;
using Saldo360.Infrastructure.Persistence;

namespace Saldo360.Infrastructure.Transfers;

internal static class PlannedTransferRecurrences
{
    /// <summary>
    /// Previsões que ainda projetam: não canceladas, não realizadas e não substituídas. Numa regra mensal, a ocorrência que não aconteceu deixa de contar quando chega a data da seguinte;
    /// sem isso, dois meses atrasados sairiam da conta de uma vez.
    /// </summary>
    public static IQueryable<FinancialPlannedTransfer> Projecting(Saldo360DbContext db, Guid workspaceId, DateOnly today) =>
        db.FinancialPlannedTransfers.AsNoTracking().Where(p => p.WorkspaceId == workspaceId && !p.IsCancelled && p.RealizedTransferId == null
            && (p.RecurrenceId == null || !db.FinancialPlannedTransfers.Any(next => next.RecurrenceId == p.RecurrenceId && next.DueDate > p.DueDate && next.DueDate <= today)));

    /// <summary>
    /// Completa as ocorrências das regras em vigor até o fim do horizonte. Pode rodar quantas vezes for: a data que já existe, inclusive cancelada, não é criada de novo. A trava na regra
    /// impede que uma passada simultânea recrie o que o encerramento acabou de cancelar. Conta desativada não recebe ocorrências novas.
    /// </summary>
    public static async Task ExtendAsync(Saldo360DbContext db, Guid workspaceId, DateOnly today, DateTimeOffset now, CancellationToken ct)
    {
        var active = db.FinancialAccounts.Where(a => a.WorkspaceId == workspaceId && a.IsActive).Select(a => a.Id);
        var rules = await db.FinancialPlannedTransferRecurrences.AsNoTracking()
            .Where(r => r.WorkspaceId == workspaceId && r.EndedAt == null && active.Contains(r.SourceAccountId) && active.Contains(r.DestinationAccountId)).ToListAsync(ct);
        if (rules.Count == 0) return;
        var ids = rules.Select(r => r.Id).ToList();
        var existing = (await db.FinancialPlannedTransfers.AsNoTracking().Where(p => p.RecurrenceId != null && ids.Contains(p.RecurrenceId.Value))
            .Select(p => new { p.RecurrenceId, p.DueDate }).ToListAsync(ct)).Select(p => (p.RecurrenceId!.Value, p.DueDate)).ToHashSet();
        foreach (var rule in rules)
            foreach (var date in rule.Dates(today).Where(date => !existing.Contains((rule.Id, date))))
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO financial_planned_transfers (id, workspace_id, source_account_id, destination_account_id, amount, due_date, description, currency, created_at, created_by_user_id, is_cancelled, recurrence_id)
                    SELECT {Guid.CreateVersion7()}, r.workspace_id, r.source_account_id, r.destination_account_id, r.amount, {date}, r.description, {FinancialPlannedTransfer.DefaultCurrency}, {now}, r.created_by_user_id, FALSE, r.id
                    FROM financial_planned_transfer_recurrences r WHERE r.id = {rule.Id} AND r.ended_at IS NULL FOR SHARE
                    ON CONFLICT DO NOTHING
                    """, ct);
    }
}
