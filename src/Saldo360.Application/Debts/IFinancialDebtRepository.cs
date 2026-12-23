using Saldo360.Domain.Debts;
using Saldo360.Domain.Recurrences;
namespace Saldo360.Application.Debts;
public interface IFinancialDebtRepository { Task AddAsync(FinancialDebt debt, CancellationToken ct); Task<FinancialDebt?> FindAsync(Guid workspaceId, Guid id, CancellationToken ct); Task<DebtDto?> GetAsync(Guid workspaceId, Guid id, CancellationToken ct); Task<IReadOnlyList<DebtDto>> ListAsync(Guid workspaceId, bool includeArchived, CancellationToken ct); Task SaveAsync(CancellationToken ct);
    Task<FinancialRecurrence?> FindRecurrenceAsync(Guid workspaceId, Guid recurrenceId, CancellationToken ct);
    /// <summary>Recorrências que podem ser acompanhadas (ver <see cref="DebtTracking.Blocker"/>) e ainda não têm dívida ligada.</summary>
    Task<IReadOnlyList<TrackableRecurrenceDto>> ListTrackableAsync(Guid workspaceId, CancellationToken ct);
    /// <summary>Falso quando a recorrência já tem dívida ligada (inclusive por uma confirmação concorrente).</summary>
    Task<bool> TryAddTrackedAsync(FinancialDebt debt, CancellationToken ct);
}
