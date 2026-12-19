using Saldo360.Domain.Common;

namespace Saldo360.Application.MonthlyPlan;

// FINUX-43: quando a conta sai do cheque especial, em faixa. Regras puras: nenhum acesso a banco, rede ou relógio.

/// <summary>
/// <c>ExitMonth</c>: primeiro mês positivo do início ao fim, sem volta ao negativo no horizonte; nulo = sem saída no horizonte. <c>DeepestUsed</c>: maior uso do limite, no mês <c>DeepestMonth</c>.
/// </summary>
public sealed record OverdraftScenarioDto(string? ExitMonth, string DeepestMonth, string DeepestUsed);

/// <summary>
/// <c>Known</c>: só compromissos e receitas já conhecidos; nulo quando a conta não usa o cheque especial no horizonte ou falta saldo projetado. <c>Targets</c>: gastando até as metas do
/// orçamento; nulo quando não se aplica. <c>TargetsState</c>: Applied, NotDefined (nenhum mês tem a meta de cartões, sem a qual não há gasto extra a somar) ou OtherAccount (as metas são da conta PF principal).
/// <c>MonthsWithoutTargets</c>: meses até a saída sem as metas total e de cartões, em que o cenário fica sem todo o gasto extra.
/// <c>Charges</c>: juros e IOF estimados até a saída de <c>Known</c> (ou no horizonte); os do gasto extra não entram. <c>ChargesIncluded</c> falso = falta a taxa da conta.
/// </summary>
public sealed record OverdraftOutlookDto(Guid AccountId, int HorizonMonths, OverdraftScenarioDto? Known, OverdraftScenarioDto? Targets, string TargetsState,
    IReadOnlyList<string> MonthsWithoutTargets, string? Charges, bool ChargesIncluded);

public sealed record OverdraftOutlookMonth(DateOnly Month, decimal? Minimum);

public static class OverdraftOutlook
{
    public const int HorizonMonths = 12;
    public const string Applied = "Applied", NotDefined = "NotDefined", OtherAccount = "OtherAccount";

    public static OverdraftScenarioDto? Scenario(IReadOnlyList<OverdraftOutlookMonth> months)
    {
        if (months.Count == 0 || months.Any(m => m.Minimum is null)) return null; // saldo desconhecido nunca vira zero
        var negative = months.Where(m => m.Minimum < 0m).ToList();
        if (negative.Count == 0) return null;
        var deepest = negative.MinBy(m => m.Minimum)!;
        var exit = months.FirstOrDefault(m => m.Month > negative[^1].Month);
        return new(exit is null ? null : Key(exit.Month), Key(deepest.Month), Money.Format(-deepest.Minimum!.Value));
    }

    /// <summary>
    /// Menor saldo de cada mês gastando até as metas: o já conhecido menos o gasto extra acumulado até o próprio mês (o do cenário Tetos). Como o dia do gasto extra não é conhecido, ele pesa
    /// desde o começo do mês: é o lado mais tardio da faixa.
    /// </summary>
    public static IReadOnlyList<OverdraftOutlookMonth> UpToTargets(IReadOnlyList<OverdraftOutlookMonth> known, IReadOnlyList<ScenarioMonthFacts> facts, IReadOnlyList<CeilingMonth> ceilings) =>
        known.Select((m, i) => new OverdraftOutlookMonth(m.Month, m.Minimum - (facts[i].Closing - ceilings[i].Closing))).ToList();

    public static string Key(DateOnly month) => month.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
}
