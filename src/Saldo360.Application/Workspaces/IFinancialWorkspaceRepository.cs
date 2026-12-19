using Saldo360.Domain.Workspaces;

namespace Saldo360.Application.Workspaces;

public interface IFinancialWorkspaceRepository
{
    Task<FinancialWorkspaceRole?> GetOwnerRoleAsync(Guid workspaceId, Guid userId, CancellationToken ct);
    /// <summary>Orçamento pessoal do usuário, ativo ou não; null quando ainda não existe. Só lê: quem cria é <see cref="EnsurePersonalAsync"/>.</summary>
    Task<FinancialWorkspace?> FindPersonalAsync(Guid userId, CancellationToken ct);
    Task<FinancialWorkspace> EnsurePersonalAsync(Guid userId, DateTimeOffset now, CancellationToken ct);
}
