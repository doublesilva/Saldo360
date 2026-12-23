using Saldo360.Application.Calendar;
using Saldo360.Application.MonthlyPlan;

namespace Saldo360.Tests.Application;

/// <summary>Entrega 2: complementação até os tetos, alimentação e recuperação do cheque especial (puros, sem banco).</summary>
[Trait("Category", "CORE")]
[Trait("Area", "Planning")]
public sealed class ProjectionScenariosTests
{
    private static DateOnly M(int month) => new(2026, month, 1);

    private static ScenarioMonthFacts Facts(int month, decimal? opening, decimal? closing, decimal cards, decimal outside, decimal? cardTarget = 5000m, decimal? total = 12500m, int? payMonth = null) =>
        new(M(month), opening, closing, cards, outside, cardTarget, total, payMonth is { } p ? M(p) : null);

    [Fact]
    public void TheCeilingsScenarioComplementsOnlyTheDifference_AndNeverReducesWhatExceedsTheCeiling()
    {
        Assert.Equal((1800m, 0m), ProjectionScenarios.Complement(5000m, 3200m));
        Assert.Equal((0m, 800m), ProjectionScenarios.Complement(5000m, 5800m)); // R$ 5.800 conhecidos: preserva e sinaliza excesso de R$ 800

        var months = ProjectionScenarios.Ceilings([Facts(11, -1000m, -1000m, 3200m, 9000m, payMonth: 12), Facts(12, -1000m, -1000m, 0m, 0m)]);

        Assert.Equal((7500m, 0m, 1500m, 1800m, 0m), (months[0].OutsideTarget, months[0].OutsideComplement, months[0].OutsideExcess, months[0].CardComplement, months[0].CardExcess));
    }

    [Fact]
    public void TheCardComplementReducesTheBalanceOnlyWhenTheInvoiceIsPaid_AndEveryLaterBalanceCarriesIt()
    {
        // Novembro: fora dos cartões 6.000 (complemento 1.500 em novembro); cartões 3.200 (complemento 1.800, fatura paga em dezembro).
        var months = ProjectionScenarios.Ceilings([Facts(11, 10000m, 9000m, 3200m, 6000m, payMonth: 12), Facts(12, 9000m, 8000m, 5000m, 7500m, payMonth: 1), Facts(1, 8000m, 7000m, 5000m, 7500m)]);

        Assert.Equal(9000m - 1500m, months[0].Closing);                 // só o fora-dos-cartões cai em novembro
        Assert.Equal(8000m - 1500m - 1800m, months[1].Closing);          // o cartão cai no pagamento da fatura, em dezembro
        Assert.Equal(7000m - 3300m, months[2].Closing);  // o acumulado dos complementos segue em todos os saldos posteriores
        Assert.Equal(months[0].Closing, months[1].Opening);              // o fechamento alimenta a abertura seguinte
    }

    [Fact]
    public void WithoutDefinedTargetsNothingIsComplemented_AndAnUnknownBalanceStaysUnknown()
    {
        var months = ProjectionScenarios.Ceilings([Facts(11, 100m, null, 3000m, 1000m, cardTarget: null, total: null), Facts(12, null, 50m, 0m, 0m)]);

        Assert.False(months[0].TargetsDefined);
        Assert.Equal((0m, 0m), (months[0].OutsideComplement, months[0].CardComplement)); // sem meta não é "meta zero"
        Assert.Null(months[0].Closing);
        Assert.Null(months[1].Closing); // desconhecido não vira zero nos meses seguintes
    }

    // ---- FINUX-43: saída do cheque especial em faixa --------------------------------------------------------------------------------------------------

    private static OverdraftOutlookMonth Minimum(int month, decimal? minimum) => new(M(month), minimum);

    [Fact]
    public void TheExitIsTheFirstMonthPositiveFromStartToEnd_AfterTheLastNegativeOne()
    {
        // Março volta a ficar positivo, mas abril cai de novo: a saída é maio.
        Assert.Equal(new OverdraftScenarioDto("2026-05", "2026-02", "300.00"),
            OverdraftOutlook.Scenario([Minimum(1, -100m), Minimum(2, -300m), Minimum(3, 50m), Minimum(4, -20m), Minimum(5, 10m), Minimum(6, 90m)]));
        Assert.Null(OverdraftOutlook.Scenario([Minimum(1, -100m), Minimum(2, -50m)])!.ExitMonth); // sem saída no horizonte
        Assert.Null(OverdraftOutlook.Scenario([Minimum(1, 100m), Minimum(2, 0m)]));              // nunca usa o limite
        Assert.Null(OverdraftOutlook.Scenario([Minimum(1, -100m), Minimum(2, null)]));           // saldo desconhecido não vira zero
    }

    private static List<FinancialCalendarBalanceDay> Path(DateOnly from, DateOnly through, Func<DateOnly, decimal?> balance, DateOnly today) =>
        Enumerable.Range(0, through.DayNumber - from.DayNumber + 1).Select(from.AddDays).Select(date => new FinancialCalendarBalanceDay(date,
            date < today ? FinancialCalendarBalanceKind.Realized : FinancialCalendarBalanceKind.Projected, 0m, 0m, 0m, 0m, balance(date), false, balance(date) < 0m, null, null)).ToList();

    [Fact]
    public void SpendingUpToTheTargets_IsSpreadOverTheDaysThatRemain_AndTheCardsWeighOnTheirDueDate()
    {
        // Hoje é 16/04: 1.500 fora dos cartões em 15 dias = 100 por dia. O saldo sobe 2.000 no dia 21: o menor saldo é o do dia 20, com 5 dias de gasto, e não o mês inteiro.
        DateOnly today = new(2026, 4, 16);
        var days = Path(M(4), new(2026, 5, 31), date => date < new DateOnly(2026, 4, 21) ? 0m : 2000m, today);
        SpendingUpToTarget[] spending = [new(M(4), 1500m, 0m, today), new(M(5), 0m, 700m, new(2026, 5, 12))];

        Assert.Equal([new(M(4), -500m), new(M(5), -200m)], OverdraftOutlook.UpToTargets(days, spending, null, today)); // maio: 2.000 − 1.500 − 700 a partir do dia 12
        Assert.Null(OverdraftOutlook.UpToTargets(Path(M(4), new(2026, 4, 30), _ => null, today), spending, null, today)[0].Minimum); // saldo desconhecido não vira zero
    }

    [Fact]
    public void TheChargesOnTheExtraUse_AreTheSameAsProjectingTheWholeBalance()
    {
        DateOnly today = new(2026, 4, 1), last = new(2026, 8, 31); var terms = new OverdraftChargeTerms(8m, 15);
        decimal Raw(DateOnly date) => date < new DateOnly(2026, 7, 20) ? -1000m : 1500m; // sai do negativo no meio do caminho
        decimal Charged(IReadOnlyList<ProjectedOverdraftCharge> charges, DateOnly date) => charges.Where(x => x.Date <= date).Sum(x => x.Amount);
        IReadOnlyList<ProjectedOverdraftCharge> Project(Func<DateOnly, decimal?> balance) => OverdraftChargeProjection.Project(Guid.Empty, terms, Path(new(2026, 3, 31), last, balance, today), [], today);

        var baseline = Project(date => Raw(date));
        DateOnly due = new(2026, 4, 10);
        var whole = Project(date => Raw(date) - (date >= due ? 3000m : 0m)); // a mesma conta, com o gasto extra já no saldo
        var expected = Path(M(4), last, date => Raw(date) - 3000m * (date >= due ? 1 : 0) - Charged(whole, date), today).GroupBy(d => d.Date.Month).Select(g => g.Min(d => d.ClosingBalance!.Value)).ToList();
        SpendingUpToTarget[] spending = [.. Enumerable.Range(4, 5).Select(m => new SpendingUpToTarget(M(m), 0m, m == 4 ? 3000m : 0m, m == 4 ? due : M(m)))];
        var actual = OverdraftOutlook.UpToTargets(Path(M(4), last, date => Raw(date) - Charged(baseline, date), today), spending, new(terms, [], today, last), today);

        Assert.True(expected[^1] < -1500m, "o exemplo precisa acumular encargos sobre o gasto extra");
        Assert.All(expected.Zip(actual), pair => Assert.InRange(pair.Second.Minimum!.Value - pair.First, -0.05m, 0.05m)); // só os centavos do arredondamento de cada débito
    }

    [Fact]
    public void TheChargesFitInsideTheTarget_AndOnlyTheExcessIsAdded()
    {
        DateOnly today = new(2026, 4, 1), last = new(2026, 5, 31); var terms = new OverdraftChargeTerms(8m, 15);
        decimal Last(decimal outsideInMay)
        {
            var days = Path(M(4), last, _ => -100m, today);
            SpendingUpToTarget[] spending = [new(M(4), 0m, 3000m, M(4)), new(M(5), outsideInMay, 0m, M(5))];
            return OverdraftOutlook.UpToTargets(days, spending, new(terms, [], today, last), today)[1].Minimum!.Value;
        }

        var april = OverdraftOutlook.UpToTargets(Path(M(4), new(2026, 4, 30), _ => -100m, today), [new(M(4), 0m, 3000m, M(4))], new(terms, [], today, new(2026, 4, 30)), today)[0].Minimum!.Value;
        Assert.True(april < -3100m);                 // sem espaço na meta, o encargo de abril aumenta o gasto
        Assert.Equal(april - 2000m, Last(2000m));    // em maio os encargos cabem nos 2.000 da meta: o mês gasta exatamente a meta
        Assert.True(Last(0m) < april);               // sem espaço em maio, somam
    }

    [Fact]
    public void AClosedMonthIsNotCompletedUpToTheTargets_SoTheCurrentMonthDoesNotDependOnTheStart()
    {
        var closed = Facts(11, 10000m, 9000m, 3200m, 6000m, payMonth: 12); var current = Facts(12, 9000m, 8000m, 5000m, 6500m);
        var months = ProjectionScenarios.Ceilings([closed, current], new DateOnly(current.Month.Year, 12, 1));

        Assert.Equal((0m, 0m, 9000m), (months[0].OutsideComplement, months[0].CardComplement, months[0].Closing));
        Assert.Equal(ProjectionScenarios.Ceilings([current], current.Month)[0].Closing, months[1].Closing);
        Assert.True(months[1].Closing < 8000m); // o corrente continua sendo completado
    }

    // ---- FINUX-61: plano de saída do cheque especial --------------------------------------------------------------------------------------------------

    private static List<BalancePathDay> Balances(DateOnly from, DateOnly through, Func<DateOnly, decimal> balance) =>
        Enumerable.Range(0, through.DayNumber - from.DayNumber + 1).Select(from.AddDays).Select(date => new BalancePathDay(date, balance(date))).ToList();

    private static List<ExitPlanSpending> Spending(decimal free, decimal whole) => Enumerable.Range(1, 6).Select(m => new ExitPlanSpending(M(m), free, whole)).ToList();

    [Fact]
    public void TheReductionIsTheSmallestThatLeavesTheOverdraft_AndEachMonthOnlyCountsInTheNext()
    {
        // Hoje é 20/01, a redução começa em fevereiro e o saldo fica em −3.000 o tempo todo: para sair em março há só um mês de redução; em maio, três.
        var planner = new OverdraftExitPlanner(Balances(M(1), new(2026, 6, 30), _ => -3000m), null, [], new(2026, 1, 20), M(2));
        var options = planner.Options(null, Spending(1000m, 2000m));

        Assert.Equal([(M(3), 1, 3000m), (M(4), 2, 1500m), (M(5), 3, 1000m), (M(6), 4, 750m)], options.Select(o => (o.ExitMonth, o.CutMonths, o.MonthlyReduction)));
        Assert.Equal([ExitPlanFit.Unfeasible, ExitPlanFit.Commitments, ExitPlanFit.FreeSpending, ExitPlanFit.FreeSpending], options.Select(o => o.Fit));
        Assert.All(options, o => Assert.Null(o.InterestSaved));      // sem a taxa, a economia não é inventada
        Assert.All(options, o => Assert.False(o.KeepAfterExit));     // o saldo não piora depois: pode parar de reduzir
        Assert.Equal([-3000m, -2000m, -1000m, 0m], planner.Closings(M(5), 1000m));
        Assert.Equal([M(3)], planner.Options(M(4), Spending(1000m, 2000m)).Select(o => o.ExitMonth)); // só antes da saída natural
    }

    [Fact]
    public void WhenTheMonthKeepsLosingMoney_TheReductionHasToContinueAfterTheExit()
    {
        // Perde 100 por mês: −1.000 em janeiro, −1.500 em junho.
        var planner = new OverdraftExitPlanner(Balances(M(1), new(2026, 6, 30), d => -900m - 100m * d.Month), null, [], new(2026, 1, 20), M(2));
        Assert.True(planner.Options(null, Spending(5000m, 5000m)).Single(o => o.ExitMonth == M(4)).KeepAfterExit);
    }

    [Fact]
    public void TheInterestSaved_IsTheDifferenceBetweenProjectingTheTwoBalances()
    {
        DateOnly today = new(2026, 1, 1), last = new(2026, 6, 30); var terms = new OverdraftChargeTerms(8m, 15);
        decimal Total(Func<DateOnly, decimal> raw) => OverdraftChargeProjection.Project(Guid.Empty, terms, Path(new(2025, 12, 31), last, d => raw(d), today), [], today).Sum(c => c.Amount);
        var baseline = OverdraftChargeProjection.Project(Guid.Empty, terms, Path(new(2025, 12, 31), last, _ => -3000m, today), [], today);
        var path = Balances(M(1), last, d => -3000m - baseline.Where(c => c.Date <= d).Sum(c => c.Amount));

        var option = new OverdraftExitPlanner(path, terms, [], today, M(2)).Options(null, Spending(9000m, 9000m)).Single(o => o.ExitMonth == M(5));
        var expected = Total(_ => -3000m) - Total(d => -3000m + option.MonthlyReduction * (d < today ? 0 : Math.Max(0, d.Month - 2)));

        Assert.True(option.MonthlyReduction > 1000m);     // sem juros bastariam 1.000 por mês
        Assert.True(expected > 100m);
        Assert.InRange(option.InterestSaved!.Value - expected, -0.05m, 0.05m);
    }

    [Theory]
    [InlineData(2500, 500, 1500, 4000)]   // cabe: 2.000 − 500 = 1.500 de reserva ainda não coberta, e o espaço é 2.500
    [InlineData(4500, 500, 500, 5000)]    // o espaço (500) limita a reserva
    [InlineData(5000, 0, 0, 5000)]        // meta já consumida: a reserva não aumenta o consumo
    [InlineData(6855.41, 0, 0, 6855.41)]  // acima da meta: o gasto real é preservado, sem reserva por cima
    public void TheFoodReserveIsASubTargetOfTheCardTarget_NeverPushingConsumptionAboveIt(double cardBase, double knownFood, double expectedFood, double expectedTotal)
    {
        var food = ProjectionScenarios.FoodForecastWithinCardTarget(2000m, (decimal)knownFood, (decimal)cardBase, 5000m);
        Assert.Equal((decimal)expectedFood, food);
        Assert.Equal((decimal)expectedTotal, (decimal)cardBase + food);
    }

    [Fact]
    public void WithoutACardTargetOrWithAFullyConsumedReserveNothingIsApplied()
    {
        Assert.Equal(0m, ProjectionScenarios.FoodForecastWithinCardTarget(2000m, 100m, 1000m, null));
        Assert.Equal(0m, ProjectionScenarios.FoodForecastWithinCardTarget(2000m, 100m, 1000m, 0m));
        Assert.Equal(0m, ProjectionScenarios.FoodForecastWithinCardTarget(2000m, 2300m, 1000m, 5000m)); // alimentação já consumida por inteiro
    }

    [Theory]
    [InlineData(-3000, 2000, 3000, 2000)]   // de −3.000 para +2.000: recupera 3.000 e sobram 2.000 positivos (não 5.000)
    [InlineData(-3000, 0, 3000, 0)]
    [InlineData(-3000, -1000, 2000, 0)]
    [InlineData(-3000, -5000, -2000, 0)]    // piora: recuperação negativa
    [InlineData(500, 800, 0, 800)]          // saldo positivo não usa limite
    public void OverdraftRecovery_IsTheReductionOfUsage_AndMayBeNegative(int opening, int closing, int recovery, int positive)
    {
        var view = ProjectionScenarios.Overdraft(opening, closing, opening, 16100m)!;

        Assert.Equal((recovery, positive), (view.MonthlyRecovery, view.PositiveBalance));
        Assert.Equal(Math.Max(0m, 16100m - Math.Max(0m, -closing)), view.Available);
    }

    [Fact]
    public void TheCumulativeRecoveryIsMeasuredFromTheReferencePosition_AndAnUnknownBalanceIsNotCalculated()
    {
        var view = ProjectionScenarios.Overdraft(-2000m, -500m, -9000m, 16100m)!;

        Assert.Equal((1500m, 8500m), (view.MonthlyRecovery, view.CumulativeRecovery));
        Assert.Null(ProjectionScenarios.Overdraft(null, -500m, -9000m, 16100m));
        Assert.Null(ProjectionScenarios.Overdraft(-2000m, -500m, null, 16100m));
        Assert.Null(ProjectionScenarios.Overdraft(-2000m, -500m, -9000m, null)!.Available);
    }

    [Fact]
    public void TheFoodProvisionStaysInsideTheCardCeiling_NeverAddedOnTopOfIt()
    {
        // Cartões conhecidos 3.200; alimentação: provisão 2.000, reconhecido 800 → estimativa de 1.200 (já dentro do teto de 5.000).
        var food = ProjectionScenarios.FoodForecastWithinCardTarget(2000m, 800m, 3200m, 5000m);
        var months = ProjectionScenarios.Ceilings([Facts(11, 10000m, 10000m, 3200m, 7500m, payMonth: 12) with { FoodComplement = food }, Facts(12, 10000m, 10000m, 5000m, 7500m, payMonth: 1)]);

        Assert.Equal(600m, months[0].CardComplement);                       // 5.000 − (3.200 + 1.200): só o que falta além da alimentação
        Assert.Equal(10000m, months[0].CurrentClosing);                     // a fatura de novembro só é paga em dezembro
        Assert.Equal(10000m - 1200m, months[1].CurrentClosing);             // Atual: só a estimativa de alimentação reduz o caixa
        Assert.Equal(10000m - 1200m - 600m, months[1].Closing);             // Tetos: alimentação + complemento = 1.800 (teto − conhecido), nunca 1.200 + 1.800
        Assert.Equal(months[0].CurrentClosing, months[1].CurrentOpening);
    }

    [Fact]
    public void KnownCardSpendingAboveTheCeilingIsKeptAndFlagged_WithoutAnyFoodOnTop()
    {
        var food = ProjectionScenarios.FoodForecastWithinCardTarget(2000m, 0m, 5700m, 5000m);
        var months = ProjectionScenarios.Ceilings([Facts(11, 0m, 0m, 5700m, 7500m, payMonth: 12) with { FoodComplement = food }]);

        Assert.Equal(0m, food);
        Assert.Equal((0m, 700m), (months[0].CardComplement, months[0].CardExcess)); // 5.700 conhecidos: preserva e sinaliza 700, sem reserva por cima
    }

    [Fact]
    public void TheCurrentAndCeilingScenariosCountTheFoodReserveOnlyOnce()
    {
        var food = ProjectionScenarios.FoodForecastWithinCardTarget(2000m, 500m, 2500m, 5000m); // 1.500, cabe
        var months = ProjectionScenarios.Ceilings([Facts(11, 10000m, 10000m, 2500m, 7500m, payMonth: 12) with { FoodComplement = food }, Facts(12, 10000m, 10000m, 0m, 7500m, payMonth: 1)]);

        Assert.Equal(1000m, months[0].CardComplement);                // 5.000 − (2.500 + 1.500)
        Assert.Equal(10000m - 1500m, months[1].CurrentClosing);       // Atual: só a previsão alimentar adicional, no mês do pagamento da fatura
        Assert.Equal(10000m - 1500m - 1000m, months[1].Closing);      // Tetos: soma até a meta (2.500 conhecidos + 2.500), a reserva não entra de novo
    }

    [Fact]
    public void ASubscriptionAlreadyInTheCardBaseShrinksTheFoodComplementWithoutCappingKnownSpendingOrCountingItTwice()
    {
        var withoutSubscription = ProjectionScenarios.FoodForecastWithinCardTarget(2000m, 500m, 2500m, 5000m);     // 1.500 de complemento
        var withSubscription = ProjectionScenarios.FoodForecastWithinCardTarget(2000m, 500m, 2500m + 39.90m, 5000m);  // a assinatura entra na base antes do complemento

        Assert.Equal(1500m, withoutSubscription);
        Assert.Equal(1500m, withSubscription);                                    // ainda cabe: o gasto conhecido não limita o complemento
        Assert.Equal(460.10m, ProjectionScenarios.FoodForecastWithinCardTarget(2000m, 0m, 4500m + 39.90m, 5000m));  // sem folga suficiente só o que falta até a meta, nunca soma por cima
    }
}
