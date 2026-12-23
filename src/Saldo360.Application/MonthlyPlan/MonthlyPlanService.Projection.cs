using Saldo360.Application.Accounts;
using Saldo360.Application.Calendar;

namespace Saldo360.Application.MonthlyPlan;

public sealed partial class MonthlyPlanService
{
    public const int MaxProjectionMonths = 36;

    /// <summary>
    /// Projeção consolidada de 1 a 36 meses (Entrega 2) a partir da mesma base da Agenda: saldo de referência do Pluggy, receita PJ e repasse da Entrega 1, cartões e cheque especial.
    /// Uma data de referência é capturada por consulta. Os dois cenários usam os mesmos fatos; o Tetos só acrescenta o complemento de consumo até os tetos. Nada é gravado.
    /// </summary>
    public async Task<MonthlyPlanResult<FinancialProjectionDto>> ProjectionAsync(Guid workspaceId, Guid userId, string? from, int? months, CancellationToken ct)
    {
        if (!await IsParticipantAsync(workspaceId, userId, ct)) return MonthlyPlanResult<FinancialProjectionDto>.NotFound;
        var today = Today;
        var first = new DateOnly(today.Year, today.Month, 1);
        if (!string.IsNullOrWhiteSpace(from) && !TryMonth(from, out first)) return MonthlyPlanResult<FinancialProjectionDto>.Invalid("from", "Use uma competência válida no formato yyyy-MM.");
        var count = months ?? 6;
        if (count is < 1 or > MaxProjectionMonths) return MonthlyPlanResult<FinancialProjectionDto>.Invalid("months", $"A quantidade de meses deve estar entre 1 e {MaxProjectionMonths}.");

        var currentMonth = new DateOnly(today.Year, today.Month, 1);
        // Começando num mês futuro, o cálculo parte do mês corrente e só mostra a janela pedida: o mesmo mês tem os mesmos valores em qualquer início ou horizonte.
        var start = first > currentMonth ? currentMonth : first;
        var skip = (first.Year - start.Year) * 12 + first.Month - start.Month;
        if (skip >= MaxProjectionMonths) return MonthlyPlanResult<FinancialProjectionDto>.Invalid("from", $"A projeção alcança {MaxProjectionMonths} meses a partir do mês corrente.");
        count = Math.Min(count, MaxProjectionMonths - skip);
        var last = first.AddMonths(count - 1);

        var all = await accounts.ListAsync(workspaceId, true, ct);
        var allCards = await cardProjection.ComputeWithBillsAsync(workspaceId, today, ct);
        var facts = new List<ScenarioMonthFacts>();
        if (PlanPfAccount(all) is not { } pf
            || (await monthlyProjection.GetAsync(workspaceId, userId, new(start, skip + count, pf.Id), ct, today)).Projection is not { } pfProjection) return MonthlyPlanResult<FinancialProjectionDto>.NotFound;
        var integrated = await IntegratedAsync(workspaceId, userId, start, last, today, all, allCards, ct, facts, new Dictionary<Guid, FinancialCalendarMonthlyProjection> { [pf.Id] = pfProjection });
        if (integrated is not { PfAccountId: { } pfId, PjAccountId: { } pjId }) return MonthlyPlanResult<FinancialProjectionDto>.NotFound;
        var food = await repository.FoodProvisionAsync(workspaceId, start, last, ct);
        // A reserva alimentar é submeta da meta dos cartões: só entra a parte que cabe no espaço da meta (nunca além do teto) e nunca em competência encerrada.
        // Com a provisão de consumo já nas faturas dos cartões (mesma configuração), a reserva alimentar não é somada de novo.
        var cardsCarryProvision = allCards.Any(c => c.Projection.HasConsumptionProvision);
        facts = WithFoodReserve(facts, cardsCarryProvision ? null : food, currentMonth);
        var ceilings = ProjectionScenarios.Ceilings(facts, currentMonth);
        // Gastar até as metas usa mais do limite: os juros e o IOF desse uso a mais entram no saldo, como na Visão Geral.
        if (pfProjection.Daily.OverdraftTerms is not null)
            ceilings = ProjectionScenarios.WithExtraCharges(ceilings, SpendUpToTargets(pfProjection, facts, ceilings, allCards, today).Path);

        var current = new List<ProjectionMonthDto>(); var ceiling = new List<ProjectionMonthDto>();
        for (var i = skip; i < integrated.Months.Count; i++)
        {
            var m = integrated.Months[i]; var f = facts[i]; var c = ceilings[i];
            current.Add(Build(m, f, c, pf, ceilings[skip].CurrentOpening, c.CurrentOpening, c.CurrentClosing, ceilingScenario: false));
            ceiling.Add(Build(m, f, c, pf, ceilings[skip].Opening, c.Opening ?? f.Opening, c.Closing, ceilingScenario: true));
        }
        var notes = new List<string>();
        if (cardsCarryProvision) notes.Add("ConsumptionProvisionInCards");
        else if (!food.Applicable) notes.Add("FoodProvisionCategoriesNotConfigured");
        else { if (food.CategoriesInferred) notes.Add("FoodCategoriesInferred"); if (!food.AmountConfigured) notes.Add("FoodProvisionDefaultAmount"); notes.Add("FoodKnownFromCategorizedPurchasesOnly"); }
        if (!cardsCarryProvision && food.Applicable && facts.Skip(skip).Any(f => f.Month >= currentMonth && f.CardTarget is null)) notes.Add("FoodProvisionNeedsCardTarget");
        if (ceilings.Skip(skip).Any(x => x.CurrentClosing is { } v && v < 0m)) notes.Add(pf.OverdraftMonthlyRate is null ? "OverdraftChargesNotEstimated" : "OverdraftChargesEstimated");
        return MonthlyPlanResult<FinancialProjectionDto>.Ok(new(Key(first), count, today, pjId, pfId, [new("Current", current), new("Ceilings", ceiling)], notes));
    }

    private static List<ScenarioMonthFacts> WithFoodReserve(IReadOnlyList<ScenarioMonthFacts> facts, FoodProvisionFacts? food, DateOnly currentMonth) =>
        facts.Select(f => food is { Applicable: true } && f.Month >= currentMonth
            ? f with { FoodComplement = ProjectionScenarios.FoodForecastWithinCardTarget(food.AmountFor(f.Month), food.Known.GetValueOrDefault(f.Month), f.CardProjected, f.CardTarget) } : f).ToList();

    private static ProjectionMonthDto Build(IntegratedMonthDto m, ScenarioMonthFacts f, CeilingMonth c, FinancialAccountDto pf, decimal? referenceOpening, decimal? opening, decimal? closing, bool ceilingScenario)
    {
        var quality = m.Quality.ToList();
        if (ceilingScenario && !c.TargetsDefined) quality.Add("CeilingTargetsNotDefined");
        if (ceilingScenario && c.OutsideExcess > 0m) quality.Add("OutsideCardsCeilingExceeded");
        if (f.FoodComplement > 0m) quality.Add("FoodProvisionEstimated");
        if (pf.OverdraftMonthlyRate is null && (opening is < 0m || closing is < 0m)) quality.Add("OverdraftChargesNotEstimated");
        if (ceilingScenario && c.CardExcess > 0m) quality.Add("CardsCeilingExceeded");
        var cardComplement = ceilingScenario ? c.CardComplement : 0m; var outsideComplement = ceilingScenario ? c.OutsideComplement : 0m;
        var cardProjected = f.CardProjected + f.FoodComplement + cardComplement; var extraCharges = ceilingScenario ? c.ExtraCharges : 0m;
        var outsideProjected = f.OutsideKnown + outsideComplement + extraCharges;

        var pfDto = new ProjectionPfDto(MonthlyPlanCalculator.CentsOrNull(opening), m.Pf.Entries, MonthlyPlanCalculator.Cents(f.OutsideKnown), MonthlyPlanCalculator.Cents(outsideComplement),
            MonthlyPlanCalculator.Cents(f.CardProjected), MonthlyPlanCalculator.Cents(f.FoodComplement + cardComplement), m.Pf.CardsOutstanding, m.Pf.TransfersIn,
            opening is { } o && closing is { } cl ? MonthlyPlanCalculator.Cents(cl - o) : null, MonthlyPlanCalculator.CentsOrNull(closing), MonthlyPlanCalculator.Cents(extraCharges));
        var budget = new ProjectionBudgetDto(
            MonthlyPlanCalculator.CentsOrNull(f.CardTarget), MonthlyPlanCalculator.Cents(cardProjected),
            f.CardTarget is { } cardTarget ? MonthlyPlanCalculator.Cents(Math.Max(0m, cardTarget - cardProjected)) : null,
            f.CardTarget is { } cardCeiling ? MonthlyPlanCalculator.Cents(Math.Max(0m, cardProjected - cardCeiling)) : null,
            MonthlyPlanCalculator.CentsOrNull(c.OutsideTarget), MonthlyPlanCalculator.Cents(outsideProjected),
            c.OutsideTarget is { } outsideTarget ? MonthlyPlanCalculator.Cents(Math.Max(0m, outsideTarget - outsideProjected)) : null,
            c.OutsideTarget is { } outsideCeiling ? MonthlyPlanCalculator.Cents(Math.Max(0m, outsideProjected - outsideCeiling)) : null);
        var overdraft = ProjectionScenarios.Overdraft(opening, closing, referenceOpening, pf.EffectiveOverdraftLimit);
        var overdraftDto = overdraft is null ? null : new ProjectionOverdraftDto(MonthlyPlanCalculator.CentsOrNull(pf.EffectiveOverdraftLimit), MonthlyPlanCalculator.Cents(overdraft.UsedStart),
            MonthlyPlanCalculator.Cents(overdraft.UsedEnd), MonthlyPlanCalculator.CentsOrNull(overdraft.Available), MonthlyPlanCalculator.Cents(overdraft.MonthlyRecovery),
            MonthlyPlanCalculator.Cents(overdraft.CumulativeRecovery), MonthlyPlanCalculator.Cents(overdraft.PositiveBalance));
        return new(m.Competence, m.PeriodKind, m.Income, m.Pj, m.Transfers, pfDto, budget, overdraftDto, MonthlyPlanCalculator.CoverageReasons.IsComplete(quality), quality);
    }
}
