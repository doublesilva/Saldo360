using Saldo360.Application.Calendar;
using Saldo360.Domain.Accounts;
using Saldo360.Domain.Common;

namespace Saldo360.Application.MonthlyPlan;

// FINUX-61: quanto reduzir por mês para a conta sair do cheque especial no mês escolhido. Regras puras: nenhum acesso a banco, rede ou relógio.

/// <summary>Saldo da conta no fim de um dia, no ritmo de gasto de referência. Nulo = desconhecido.</summary>
public readonly record struct BalancePathDay(DateOnly Date, decimal? Balance);

/// <summary><c>Free</c>: o que ainda não está comprometido até as metas. <c>Whole</c>: todo o gasto do mês nesse ritmo, sem os juros e o IOF estimados.</summary>
public sealed record ExitPlanSpending(DateOnly Month, decimal Free, decimal Whole);

/// <summary>Onde a redução cabe: no gasto ainda livre; só mexendo também no que já está comprometido; ou nem cortando todo o gasto do mês mais apertado.</summary>
public enum ExitPlanFit { FreeSpending, Commitments, Unfeasible }

/// <summary><c>InterestSaved</c>: juros e IOF a menos até o fim do horizonte; nulo sem a taxa da conta. <c>KeepAfterExit</c>: parar de reduzir na saída faz a conta voltar ao limite.</summary>
public sealed record ExitPlanOption(DateOnly ExitMonth, int CutMonths, decimal MonthlyReduction, decimal? InterestSaved, ExitPlanFit Fit, bool KeepAfterExit);

public sealed class OverdraftExitPlanner(IReadOnlyList<BalancePathDay> path, OverdraftChargeTerms? terms, IReadOnlyList<KnownOverdraftCharge> known, DateOnly today, DateOnly start)
{
    private sealed record Run(IReadOnlyList<BalancePathDay> Days, decimal ChargesAvoided);

    /// <summary>
    /// Uma opção por mês de saída antes da saída natural (ou até o fim do horizonte). A redução de cada mês, de <c>start</c> em diante, só alivia a conta no 1º dia do mês seguinte: no cartão o
    /// alívio chega na fatura. A saída é o primeiro mês sem usar o limite em nenhum dia, sem voltar a usá-lo no horizonte.
    /// </summary>
    public IReadOnlyList<ExitPlanOption> Options(DateOnly? naturalExit, IReadOnlyList<ExitPlanSpending> spending)
    {
        var horizonEnd = path[^1].Date;
        var options = new List<ExitPlanOption>();
        for (var exit = start.AddMonths(1); exit <= horizonEnd && (naturalExit is null || exit < naturalExit); exit = exit.AddMonths(1))
        {
            var reduction = Reduction(exit);
            var months = spending.Where(s => s.Month >= start && s.Month < exit).ToList();
            var fit = reduction <= months.Min(s => s.Free) ? ExitPlanFit.FreeSpending : reduction <= months.Min(s => s.Whole) ? ExitPlanFit.Commitments : ExitPlanFit.Unfeasible;
            options.Add(new(exit, months.Count, reduction, terms is null ? null : Simulate(reduction).ChargesAvoided, fit, !StaysOut(Simulate(reduction, exit), exit)));
        }
        return options;
    }

    /// <summary>Saldo no fim de cada mês do plano, de <c>start</c> até o mês da saída.</summary>
    public IReadOnlyList<decimal> Closings(DateOnly exit, decimal reduction) =>
        Simulate(reduction).Days.Where(d => d.Date >= start && d.Date < exit.AddMonths(1)).GroupBy(d => (d.Date.Year, d.Date.Month)).Select(m => m.Last().Balance!.Value).ToList();

    /// <summary>Menor redução mensal, em reais inteiros, que mantém a conta fora do limite a partir de <paramref name="exit"/>. O maior uso cortado de uma vez sempre basta.</summary>
    private decimal Reduction(DateOnly exit)
    {
        long low = 0, high = (long)decimal.Ceiling(path.Where(d => d.Date >= exit).Max(d => OverdraftUse.Used(d.Balance!.Value)));
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (StaysOut(Simulate(middle), exit)) high = middle; else low = middle + 1;
        }
        return low;
    }

    private static bool StaysOut(Run run, DateOnly exit) => run.Days.All(d => d.Date < exit || d.Balance >= 0m);

    /// <param name="until">Primeiro mês já sem redução; nulo = reduz até o fim do horizonte.</param>
    private Run Simulate(decimal reduction, DateOnly? until = null)
    {
        var charges = terms is null ? null : new OverdraftChargeProjection.ExtraUse(terms, known, today, path[^1].Date);
        decimal relief = 0m, avoided = 0m;
        var days = new List<BalancePathDay>(path.Count);
        foreach (var day in path)
        {
            if (day.Date.Day == 1 && day.Date > start && (until is null || day.Date <= until)) relief += reduction;
            var saved = -(charges?.NetDueOn(day.Date) ?? 0m);
            relief += saved; avoided += saved;
            charges?.Accrue(day.Date, day.Balance!.Value, day.Balance.Value + relief);
            days.Add(day with { Balance = day.Balance + relief });
        }
        return new(days, avoided);
    }
}
