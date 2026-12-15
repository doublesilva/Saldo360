using Saldo360.Domain.Recurrences;

namespace Saldo360.Application.Recurrences;

public interface IFinancialRecurrenceRepository
{
    Task AddAsync(FinancialRecurrence recurrence, CancellationToken ct);
    Task<RecurrenceDto?> GetAsync(Guid workspaceId, Guid id, CancellationToken ct);
    Task<IReadOnlyList<RecurrenceDto>> ListAsync(Guid workspaceId, bool includeArchived, CancellationToken ct);
    Task<FinancialRecurrence?> FindEntityAsync(Guid workspaceId, Guid id, CancellationToken ct);
    /// <summary>Recorrências ativas do workspace, somente leitura, para calcular as ocorrências do resumo.</summary>
    Task<IReadOnlyList<FinancialRecurrence>> ListActiveEntitiesAsync(Guid workspaceId, CancellationToken ct);
    Task SaveAsync(CancellationToken ct);
    Task<bool> HasMaterializationsAsync(Guid workspaceId, Guid recurrenceId, CancellationToken ct);
}
