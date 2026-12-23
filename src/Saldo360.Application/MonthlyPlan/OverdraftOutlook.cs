using Saldo360.Application.Calendar;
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
/// <c>Charges</c>: juros e IOF estimados até a saída de <c>Known</c> (ou no horizonte); os do gasto até as metas só entram no saldo de <c>Targets</c>. <c>ChargesIncluded</c> falso = falta a taxa da conta.
/// </summary>
public sealed record OverdraftOutlookDto(Guid AccountId, int HorizonMonths, OverdraftScenarioDto? Known, OverdraftScenarioDto? Targets, string TargetsState,
    IReadOnlyList<string> MonthsWithoutTargets, string? Charges, bool ChargesIncluded);

public sealed record OverdraftOutlookMonth(DateOnly Month, decimal? Minimum);

/// <summary>O que falta gastar num mês para chegar às metas. <c>Cards</c>: o que os cartões acrescentam às faturas pagas no mês, no dia <c>CardsDue</c>.</summary>
public sealed record SpendingUpToTarget(DateOnly Month, decimal OutsideCards, decimal Cards, DateOnly CardsDue);

/// <summary>
/// Saldo de cada dia no ritmo de gasto de referência do plano de saída (FINUX-61). <c>Basis</c>: Targets (até as metas) ou Known (só o já conhecido). <c>Terms</c> nulo: conta sem a taxa.
/// </summary>
public sealed record OverdraftSpendingPath(string Basis, IReadOnlyList<BalancePathDay> Days, OverdraftChargeTerms? Terms, IReadOnlyList<KnownOverdraftCharge> KnownCharges,
    IReadOnlyList<ExitPlanSpending> Spending, IReadOnlyList<string> MonthsWithoutTargets);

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
    /// Menor saldo de cada mês gastando até as metas, dia a dia sobre o saldo já projetado. Fora dos cartões, o que falta para a meta é distribuído igualmente pelos dias que restam do mês; nos
    /// cartões, pesa no vencimento da fatura. Os juros e o IOF sobre esse uso a mais contam dentro da meta fora dos cartões, como no orçamento: ocupam o que resta dela, e só o que passa
    /// aumenta o gasto do mês. <paramref name="charges"/> nulo: conta sem a taxa cadastrada.
    /// </summary>
    public static IReadOnlyList<OverdraftOutlookMonth> UpToTargets(IReadOnlyList<FinancialCalendarBalanceDay> days, IReadOnlyList<SpendingUpToTarget> spending,
        OverdraftChargeProjection.ExtraUse? charges, DateOnly today) => Minimums(PathUpToTargets(days, spending, charges, today), today);

    /// <summary>Menor saldo de cada mês, de hoje em diante. Um dia sem saldo deixa o mês desconhecido.</summary>
    public static IReadOnlyList<OverdraftOutlookMonth> Minimums(IReadOnlyList<BalancePathDay> path, DateOnly today) => path.GroupBy(d => new DateOnly(d.Date.Year, d.Date.Month, 1))
        .Select(month => new OverdraftOutlookMonth(month.Key, month.Any(d => d.Balance is null) ? null : month.Where(d => d.Date >= today).Min(d => d.Balance))).ToList();

    /// <summary>O dia a dia de <see cref="UpToTargets"/>.</summary>
    public static IReadOnlyList<BalancePathDay> PathUpToTargets(IReadOnlyList<FinancialCalendarBalanceDay> days, IReadOnlyList<SpendingUpToTarget> spending,
        OverdraftChargeProjection.ExtraUse? charges, DateOnly today)
    {
        var byMonth = spending.ToDictionary(s => s.Month);
        var extra = 0m;
        var result = new List<BalancePathDay>(days.Count);
        foreach (var month in days.GroupBy(d => new DateOnly(d.Date.Year, d.Date.Month, 1)))
        {
            if (month.Any(d => d.ClosingBalance is null)) { result.AddRange(month.Select(d => new BalancePathDay(d.Date, null))); continue; }
            var toSpend = byMonth[month.Key];
            var remaining = toSpend.OutsideCards; var last = month.Key.AddMonths(1).AddDays(-1);
            foreach (var day in month)
            {
                if (day.Date >= today)
                {
                    var charge = charges?.DueOn(day.Date) ?? 0m;
                    remaining = Math.Max(0m, remaining - charge);
                    var share = decimal.Round(remaining / (last.DayNumber - day.Date.DayNumber + 1), Money.MaxScale, MidpointRounding.AwayFromZero);
                    remaining -= share;
                    extra += charge + share + (day.Date == toSpend.CardsDue ? toSpend.Cards : 0m);
                }
                var projected = day.ClosingBalance!.Value;
                charges?.Accrue(day.Date, projected, projected - extra);
                result.Add(new(day.Date, projected - extra));
            }
        }
        return result;
    }

    public static string Key(DateOnly month) => month.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
}
