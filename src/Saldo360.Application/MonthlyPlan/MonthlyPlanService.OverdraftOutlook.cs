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

        var pf = DefaultPfAccount(await accounts.ListAsync(workspaceId, true, ct));
        if (pf?.Id != accountId) return MonthlyPlanResult<OverdraftOutlookDto>.Ok(Result(OverdraftOutlook.OtherAccount));
        var budgets = await effectiveBudgets.ResolvePeriodAsync(workspaceId, first, horizon, ct);
        if (budgets.All(b => b.CardTarget is null)) return MonthlyPlanResult<OverdraftOutlookDto>.Ok(Result(OverdraftOutlook.NotDefined));
        if (known is null) return MonthlyPlanResult<OverdraftOutlookDto>.Ok(Result(OverdraftOutlook.Applied));

        var allCards = await cardProjection.ComputeWithBillsAsync(workspaceId, today, ct);
        var food = allCards.Any(c => c.Projection.HasConsumptionProvision) ? null : await repository.FoodProvisionAsync(workspaceId, first, first.AddMonths(horizon - 1), ct);
        var facts = WithFoodReserve(months.Select((m, i) => ScenarioFactsFor(m, allCards, allCards.Select(c => PlanActualCalculator.Slice(c.Projection, c.Bills, Key(m.Month))).ToList(),
            budgets[i].CardTarget, budgets[i].TotalExpenses)).ToList(), food, first);
        var ceilings = ProjectionScenarios.Ceilings(facts);
        var dues = allCards.SelectMany(c => c.Projection.Invoices).Select(i => i.Due).ToList();
        var accumulated = facts.Select((f, i) => f.Closing - ceilings[i].Closing ?? 0m).ToList();
        var spending = ceilings.Select((c, i) => new SpendingUpToTarget(c.Month, c.OutsideComplement, accumulated[i] - (i == 0 ? 0m : accumulated[i - 1]) - c.OutsideComplement,
            // A primeira fatura que vence no mês; sem fatura, o dia 1º. Vencimento que já passou pesa hoje.
            Later(today, dues.Where(due => due.Year == c.Month.Year && due.Month == c.Month.Month).DefaultIfEmpty(c.Month).Min()))).ToList();
        var daily = projection.Daily;
        var charges = daily.OverdraftTerms is { } terms ? new OverdraftChargeProjection.ExtraUse(terms, daily.KnownOverdraftCharges, today, daily.Days[^1].Date) : null;
        var targets = OverdraftOutlook.Scenario(OverdraftOutlook.UpToTargets(daily.Days, spending, charges, today));
        var withoutTargets = ceilings.Where(c => !c.TargetsDefined).Select(c => Key(c.Month)).Where(m => targets?.ExitMonth is not { } exit || string.CompareOrdinal(m, exit) <= 0).ToList();
        return MonthlyPlanResult<OverdraftOutlookDto>.Ok(Result(OverdraftOutlook.Applied, targets, withoutTargets));
    }

    private static DateOnly Later(DateOnly a, DateOnly b) => a > b ? a : b;
}
