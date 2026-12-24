using Saldo360.Application.Dashboard.Overview;
using Saldo360.Domain.Common;
using Saldo360.Domain.Goals;

namespace Saldo360.Application.Goals;

/// <summary>De onde vem o valor da meta em meses. <c>Basis</c>: Current (meses × média essencial de hoje) ou Saved (a média está indisponível: vale o último valor salvo, com o motivo em <c>Reason</c>).</summary>
public sealed record ReserveTarget(decimal Amount, string? Basis = null, string? Reason = null);

/// <summary>
/// FINUX-64: a reserva de emergência em meses de despesa essencial. Enquanto o objetivo está aberto, o valor acompanha a média dos três últimos meses fechados, a mesma da Saúde financeira;
/// ler nunca grava nada. Objetivo concluído ou arquivado fica com o valor do encerramento.
/// </summary>
public sealed class ReserveTargetService(EssentialSpendingService essentials, TimeProvider time)
{
    public Task<OverviewEssentialsDto> BaseAsync(Guid workspaceId, Guid userId, CancellationToken ct) =>
        essentials.MonthlyBaseAsync(workspaceId, userId, BusinessCalendar.Today(time.GetUtcNow()), ct);

    public async Task<ReserveTarget> ResolveAsync(Guid workspaceId, Guid userId, int? months, decimal saved, FinancialGoalStatus status, CancellationToken ct)
    {
        if (months is not { } count || status is not (FinancialGoalStatus.Active or FinancialGoalStatus.Paused)) return new(saved);
        var basis = await BaseAsync(workspaceId, userId, ct);
        return Amount(basis, count) is { } amount ? new(amount, "Current") : new(saved, "Saved", basis.Reasons.FirstOrDefault());
    }

    /// <summary>Meses × média mensal; nulo sem a média.</summary>
    public static decimal? Amount(OverviewEssentialsDto basis, int months) =>
        basis.MonthlyAverage is { } average ? decimal.Parse(average, System.Globalization.CultureInfo.InvariantCulture) * months : null;
}
