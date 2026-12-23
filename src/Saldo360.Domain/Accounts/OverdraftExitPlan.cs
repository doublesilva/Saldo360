using Saldo360.Domain.Common;

namespace Saldo360.Domain.Accounts;

/// <summary>
/// FINUX-61: plano de saída do cheque especial de uma conta, como foi combinado no dia em que foi salvo. É meta: não gera lançamento nem altera saldo, orçamento ou projeção.
/// Trocar de plano encerra o anterior, que fica guardado. Só um plano ativo por conta.
/// </summary>
public sealed class OverdraftExitPlan : Entity
{
    public const int BasisMaxLength = 12;

    private OverdraftExitPlan() { Basis = string.Empty; PlannedClosings = []; }

    public Guid WorkspaceId { get; private init; }
    public Guid AccountId { get; private init; }
    /// <summary>Primeiro mês com redução.</summary>
    public DateOnly StartMonth { get; private init; }
    public DateOnly ExitMonth { get; private init; }
    public decimal MonthlyReduction { get; private init; }
    /// <summary>Nulo quando a conta não tinha a taxa cadastrada.</summary>
    public decimal? InterestSaved { get; private init; }
    /// <summary>Ritmo de gasto de que se reduz: Targets (até as metas) ou Known (só o já conhecido).</summary>
    public string Basis { get; private init; }
    /// <summary>Saldo combinado no fim de cada mês, de <see cref="StartMonth"/> a <see cref="ExitMonth"/>.</summary>
    public decimal[] PlannedClosings { get; private init; }
    public DateTimeOffset CreatedAt { get; private init; }
    public DateTimeOffset? EndedAt { get; private init; }

    public static OverdraftExitPlan Create(Guid workspaceId, Guid accountId, DateOnly startMonth, DateOnly exitMonth, decimal monthlyReduction, decimal? interestSaved, string basis,
        IReadOnlyList<decimal> plannedClosings, DateTimeOffset now)
    {
        var months = (exitMonth.Year - startMonth.Year) * 12 + exitMonth.Month - startMonth.Month + 1;
        if (months < 2 || plannedClosings.Count != months || monthlyReduction <= 0m) throw new ArgumentException("Plano de saída inválido.");
        return new()
        {
            WorkspaceId = workspaceId, AccountId = accountId, StartMonth = startMonth, ExitMonth = exitMonth, MonthlyReduction = monthlyReduction, InterestSaved = interestSaved, Basis = basis,
            PlannedClosings = [.. plannedClosings], CreatedAt = now,
        };
    }
}
