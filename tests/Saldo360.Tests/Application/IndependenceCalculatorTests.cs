using Saldo360.Application.Dashboard.Overview;
using Saldo360.Application.NetWorth;

namespace Saldo360.Tests.Application;

/// <summary>FINUX-66: cobertura das essenciais pela renda independente e meses que o dinheiro das contas pessoais pagaria. Sem base, nunca zero.</summary>
[Trait("Category", "CORE")]
[Trait("Area", "Goals")]
public sealed class IndependenceCalculatorTests
{
    private static readonly DateOnly Today = new(2026, 12, 24);
    private static readonly Guid Rent = Guid.NewGuid(), Salary = Guid.NewGuid();
    private static DateOnly M(int month) => new(2026, month, 1);

    private static IndependenceFacts Facts(string? essential = "2000.00", decimal?[]? balances = null, IncomeFact[]? income = null, bool marked = true, int[]? history = null, params string[] reasons) =>
        new(new(essential is null ? "Unavailable" : "Complete", essential, null, [], reasons), marked ? new Dictionary<Guid, string> { [Rent] = "Aluguel" } : [],
            income ?? [new(Rent, M(9), 900m), new(Rent, M(11), 900m), new(Salary, M(10), 8000m)], (history ?? [9, 10, 11]).Select(M).ToHashSet(), balances ?? [5000m]);

    [Fact]
    public void TheAverageCountsTheMonthWithoutIncomeAndOnlyMarkedCategories()
    {
        var value = IndependenceCalculator.Calculate(Facts(), Today);
        Assert.Equal(("2026-09", "2026-11"), (value.From, value.Through));
        Assert.Equal(("Complete", "600.00", "30.0", "1400.00"), (value.Income.State, value.Income.MonthlyAverage, value.Income.CoveragePercent, value.Income.MonthlyGap));
        Assert.Equal(["900.00", "0.00", "900.00"], value.Income.Months.Select(m => m.Total));
        Assert.Equal([new IndependentSourceDto("Aluguel", "1800.00")], value.Income.Sources);
        Assert.Equal(("Complete", "5000.00", "2.5"), (value.Runway.State, value.Runway.Available, value.Runway.Months));
    }

    [Fact]
    public void CoverageRoundsDownAndTheGapNeverGoesBelowZero()
    {
        var almost = IndependenceCalculator.Calculate(Facts(income: [new(Rent, M(9), 5999.97m)]), Today).Income;
        Assert.Equal(("99.9", "0.01"), (almost.CoveragePercent, almost.MonthlyGap));
        var over = IndependenceCalculator.Calculate(Facts(income: [new(Rent, M(9), 9000m)]), Today).Income;
        Assert.Equal(("150.0", "0.00"), (over.CoveragePercent, over.MonthlyGap));
    }

    [Fact]
    public void ANegativeAccountConsumesTheOtherAndNoOwnMoneyMeansZeroMonths()
    {
        var mixed = IndependenceCalculator.Calculate(Facts(balances: [3000m, -1000m]), Today).Runway;
        Assert.Equal(("2000.00", "1.0"), (mixed.Available, mixed.Months));
        var overdrawn = IndependenceCalculator.Calculate(Facts(balances: [100m, -1000m]), Today).Runway;
        Assert.Equal(("Complete", "-900.00", "0.0"), (overdrawn.State, overdrawn.Available, overdrawn.Months));
    }

    [Fact]
    public void WithoutBaseTheValueIsMissingWithTheReason()
    {
        Assert.Equal(("Unavailable", null, "NoIndependentCategories"), Income(Facts(marked: false)));
        Assert.Equal(("Unavailable", null, "InsufficientHistory"), Income(Facts(history: [10, 11])));
        Assert.Equal(("Unavailable", null, "NoEssentialCategories"), Income(Facts(essential: null, reasons: "NoEssentialCategories")));
        Assert.Equal(("Unavailable", null, "NoPersonalAccount"), Runway(Facts(balances: [])));
        Assert.Equal(("Unavailable", null, "AccountWithoutBalance"), Runway(Facts(balances: [null])));
        Assert.Equal(("Unavailable", null, "NoEssentialCategories"), Runway(Facts(essential: null, reasons: "NoEssentialCategories")));

        static (string, string?, string) Income(IndependenceFacts facts) { var v = IndependenceCalculator.Calculate(facts, Today).Income; return (v.State, v.CoveragePercent, v.Reasons.Single()); }
        static (string, string?, string) Runway(IndependenceFacts facts) { var v = IndependenceCalculator.Calculate(facts, Today).Runway; return (v.State, v.Months, v.Reasons.Single()); }
    }

    [Fact]
    public void WhatIsMissingMakesItPartial()
    {
        var value = IndependenceCalculator.Calculate(Facts(balances: [1000m, null], income: [new(Rent, M(9), 900m), new(null, M(9), 50m)], reasons: "UncategorizedExpenses"), Today);
        Assert.Equal("Partial", value.Income.State);
        Assert.Equal(["UncategorizedIncome", "UncategorizedExpenses"], value.Income.Reasons);
        Assert.Equal(("Partial", "0.5"), (value.Runway.State, value.Runway.Months));
        Assert.Equal(["AccountWithoutBalance", "UncategorizedExpenses"], value.Runway.Reasons);
    }
}
