using Saldo360.Application.Budgets;
using Saldo360.Application.Calendar;
using Saldo360.Application.Dashboard.PlanActual;
using Saldo360.Domain.Common;

namespace Saldo360.Application.MonthlyPlan;

public sealed partial class MonthlyPlanService
{
    /// <summary>
    /// FINUX-43: saída do cheque especial de uma conta nos dois cenários, do mês corrente em diante. Mesma base da Agenda e do cenário Tetos de Previsões. As metas são do orçamento PF, então o
    /// cenário das metas só existe para a conta PF principal. Nada é gravado.
    /// </summary>
    public Task<MonthlyPlanResult<OverdraftOutlookDto>> OverdraftOutlookAsync(Guid workspaceId, Guid userId, Guid accountId, CancellationToken ct) =>
        consistentReads.RunAsync(() => LoadOverdraftOutlookAsync(workspaceId, userId, accountId, ct), ct);

    private async Task<MonthlyPlanResult<OverdraftOutlookDto>> LoadOverdraftOutlookAsync(Guid workspaceId, Guid userId, Guid accountId, CancellationToken ct)
    {
        if (!await IsParticipantAsync(workspaceId, userId, ct)) return MonthlyPlanResult<OverdraftOutlookDto>.NotFound;
        const int horizon = OverdraftOutlook.HorizonMonths;
        var today = Today; var first = new DateOnly(today.Year, today.Month, 1);
        if ((await monthlyProjection.GetAsync(workspaceId, userId, new(first, horizon, accountId), ct, today)).Projection is not { } projection) return MonthlyPlanResult<OverdraftOutlookDto>.NotFound;
        var months = projection.Months;
        var minimums = months.Select(m => new OverdraftOutlookMonth(m.Month, m.UnavailableReason is null ? m.MinimumProjectedBalance : null)).ToList();
        var known = OverdraftOutlook.Scenario(minimums);
        var chargesIncluded = months.Any(m => m.ProjectedOverdraftCharges > 0m);
        OverdraftOutlookDto Result(string state, OverdraftScenarioDto? targets = null, IReadOnlyList<string>? withoutTargets = null)
        {
            var charges = known is null ? 0m : (months.FirstOrDefault(m => Key(m.Month) == known.ExitMonth) ?? months[^1]).AccumulatedOverdraftCharges;
            return new(accountId, horizon, known, targets, state, withoutTargets ?? [], charges > 0m ? Money.Format(charges) : null, chargesIncluded);
        }

        var pf = PlanPfAccount(await accounts.ListAsync(workspaceId, true, ct));
        if (pf?.Id != accountId) return MonthlyPlanResult<OverdraftOutlookDto>.Ok(Result(OverdraftOutlook.OtherAccount));
        var budgets = await effectiveBudgets.ResolvePeriodAsync(workspaceId, first, horizon, ct);
        if (budgets.All(b => b.CardTarget is null)) return MonthlyPlanResult<OverdraftOutlookDto>.Ok(Result(OverdraftOutlook.NotDefined));
        if (known is null) return MonthlyPlanResult<OverdraftOutlookDto>.Ok(Result(OverdraftOutlook.Applied));

        var (path, _, untargeted) = await PathUpToTargetsAsync(workspaceId, projection, budgets, today, ct);
        var targets = OverdraftOutlook.Scenario(OverdraftOutlook.Minimums(path, today));
        var withoutTargets = untargeted.Where(m => targets?.ExitMonth is not { } exit || string.CompareOrdinal(m, exit) <= 0).ToList();
        return MonthlyPlanResult<OverdraftOutlookDto>.Ok(Result(OverdraftOutlook.Applied, targets, withoutTargets));
    }

    /// <summary>
    /// FINUX-61: o dia a dia da conta no ritmo de gasto de referência do plano de saída. Com metas na conta PF principal, gastando até elas; senão, só o já conhecido. Nada é gravado.
    /// </summary>
    public Task<MonthlyPlanResult<OverdraftSpendingPath>> OverdraftSpendingPathAsync(Guid workspaceId, Guid userId, Guid accountId, CancellationToken ct) =>
        consistentReads.RunAsync(() => LoadSpendingPathAsync(workspaceId, userId, accountId, ct), ct);

    private async Task<MonthlyPlanResult<OverdraftSpendingPath>> LoadSpendingPathAsync(Guid workspaceId, Guid userId, Guid accountId, CancellationToken ct)
    {
        if (!await IsParticipantAsync(workspaceId, userId, ct)) return MonthlyPlanResult<OverdraftSpendingPath>.NotFound;
        const int horizon = OverdraftOutlook.HorizonMonths;
        var today = Today; var first = new DateOnly(today.Year, today.Month, 1);
        if ((await monthlyProjection.GetAsync(workspaceId, userId, new(first, horizon, accountId), ct, today)).Projection is not { } projection) return MonthlyPlanResult<OverdraftSpendingPath>.NotFound;
        var daily = projection.Daily;
        OverdraftSpendingPath Result(string basis, IReadOnlyList<BalancePathDay> path, IReadOnlyList<SpendingUpToTarget>? spending = null, IReadOnlyList<string>? withoutTargets = null) =>
            new(basis, path, daily.OverdraftTerms, daily.KnownOverdraftCharges, projection.Months.Select((m, i) =>
            {
                if (spending is null) return new ExitPlanSpending(m.Month, 0m, m.TotalExpense - m.ProjectedOverdraftCharges);
                // Reduzir no cartão num mês alivia a fatura paga no seguinte: o gasto livre dos cartões é o que essa fatura ainda pode crescer.
                var free = spending[i].OutsideCards + (i + 1 < spending.Count ? spending[i + 1].Cards : 0m);
                return new ExitPlanSpending(m.Month, free, m.TotalExpense - m.ProjectedOverdraftCharges + spending[i].OutsideCards + spending[i].Cards);
            }).ToList(), withoutTargets ?? []);

        var budgets = PlanPfAccount(await accounts.ListAsync(workspaceId, true, ct))?.Id == accountId ? await effectiveBudgets.ResolvePeriodAsync(workspaceId, first, horizon, ct) : [];
        if (budgets.All(b => b.CardTarget is null))
            return MonthlyPlanResult<OverdraftSpendingPath>.Ok(Result("Known", daily.Days.Select(d => new BalancePathDay(d.Date, d.ClosingBalance)).ToList()));
        var (path, upToTargets, untargeted) = await PathUpToTargetsAsync(workspaceId, projection, budgets, today, ct);
        return MonthlyPlanResult<OverdraftSpendingPath>.Ok(Result("Targets", path, upToTargets, untargeted));
    }

    internal async Task<Guid?> DefaultPfAccountIdAsync(Guid workspaceId, CancellationToken ct) => PlanPfAccount(await accounts.ListAsync(workspaceId, true, ct))?.Id;

    /// <summary>O saldo de cada dia gastando até as metas, o que falta gastar em cada mês e os meses sem as metas total e de cartões.</summary>
    private async Task<(IReadOnlyList<BalancePathDay> Path, IReadOnlyList<SpendingUpToTarget> Spending, IReadOnlyList<string> MonthsWithoutTargets)> PathUpToTargetsAsync(
        Guid workspaceId, FinancialCalendarMonthlyProjection projection, IReadOnlyList<EffectiveBudgetMonth> budgets, DateOnly today, CancellationToken ct)
    {
        var months = projection.Months; var first = months[0].Month; var horizon = months.Count;
        var allCards = await cardProjection.ComputeWithBillsAsync(workspaceId, today, ct);
        var food = allCards.Any(c => c.Projection.HasConsumptionProvision) ? null : await repository.FoodProvisionAsync(workspaceId, first, first.AddMonths(horizon - 1), ct);
        var facts = WithFoodReserve(months.Select((m, i) => ScenarioFactsFor(m, allCards, allCards.Select(c => PlanActualCalculator.Slice(c.Projection, c.Bills, Key(m.Month))).ToList(),
            budgets[i].CardTarget, budgets[i].TotalExpenses)).ToList(), food, first);
        var ceilings = ProjectionScenarios.Ceilings(facts);
        var (path, spending) = SpendUpToTargets(projection, facts, ceilings, allCards, today);
        return (path, spending, ceilings.Where(c => !c.TargetsDefined).Select(c => Key(c.Month)).ToList());
    }

    /// <summary>O dia a dia do cenário até as metas, com os juros e o IOF do uso a mais do limite: a mesma conta na Visão Geral, no plano de saída e na Projeção.</summary>
    private static (IReadOnlyList<BalancePathDay> Path, IReadOnlyList<SpendingUpToTarget> Spending) SpendUpToTargets(FinancialCalendarMonthlyProjection projection,
        IReadOnlyList<ScenarioMonthFacts> facts, IReadOnlyList<CeilingMonth> ceilings,
        IReadOnlyList<(Saldo360.Application.CreditCards.Projection.CardProjection Projection, IReadOnlyList<Saldo360.Application.Pluggy.PluggyBillFact> Bills)> allCards, DateOnly today)
    {
        var dues = allCards.SelectMany(c => c.Projection.Invoices).Select(i => i.Due).ToList();
        var accumulated = facts.Select((f, i) => f.Closing - ceilings[i].Closing ?? 0m).ToList();
        var spending = ceilings.Select((c, i) => new SpendingUpToTarget(c.Month, c.OutsideComplement, accumulated[i] - (i == 0 ? 0m : accumulated[i - 1]) - c.OutsideComplement,
            // A primeira fatura que vence no mês; sem fatura, o dia 1º. Vencimento que já passou pesa hoje.
            Later(today, dues.Where(due => due.Year == c.Month.Year && due.Month == c.Month.Month).DefaultIfEmpty(c.Month).Min()))).ToList();
        var daily = projection.Daily;
        var charges = daily.OverdraftTerms is { } terms ? new OverdraftChargeProjection.ExtraUse(terms, daily.KnownOverdraftCharges, today, daily.Days[^1].Date) : null;
        return (OverdraftOutlook.PathUpToTargets(daily.Days, spending, charges, today), spending);
    }

    private static DateOnly Later(DateOnly a, DateOnly b) => a > b ? a : b;
}
