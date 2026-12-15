using Saldo360.Application.Goals;

namespace Saldo360.Tests.Application;

/// <summary>Ritmo mensal do objetivo (F5): restante ÷ meses do mês de hoje ao mês do prazo, inclusive, arredondado para cima no centavo.</summary>
[Trait("Category", "CORE")]
[Trait("Area", "Goals")]
[Trait("Profile", "FAST")]
public sealed class GoalMonthlyPaceTests
{
    private static GoalProgressDto Progress(decimal remaining, bool funded = false) => new(Guid.NewGuid(), 1000m, 1000m - remaining, remaining, 0m, funded);
    private static readonly DateOnly Today = new(2026, 12, 15);

    [Fact]
    public void CountsTheCurrentAndTheDeadlineMonthAndRoundsUpToTheCent()
    {
        var pace = FinancialGoalAllocationService.WithMonthlyPace(Progress(1000m), new DateOnly(2027, 2, 10), Today); // dez, jan e fev
        Assert.Equal(3, pace.MonthsLeft);
        Assert.Equal(333.34m, pace.MonthlyToTarget); // 3 × 333,34 alcança o alvo; 333,33 não
    }

    [Fact]
    public void DeadlineThisMonthAsksForTheWholeRemainder()
    {
        var pace = FinancialGoalAllocationService.WithMonthlyPace(Progress(250.50m), new DateOnly(2026, 12, 31), Today);
        Assert.Equal(1, pace.MonthsLeft);
        Assert.Equal(250.50m, pace.MonthlyToTarget);
    }

    [Fact]
    public void OverdueHasNoPaceAndNoDeadlineOrFundedKeepsTheProgressAsIs()
    {
        var overdue = FinancialGoalAllocationService.WithMonthlyPace(Progress(100m), new DateOnly(2026, 12, 14), Today);
        Assert.Equal(0, overdue.MonthsLeft); Assert.Null(overdue.MonthlyToTarget);
        var noDeadline = FinancialGoalAllocationService.WithMonthlyPace(Progress(100m), null, Today);
        Assert.Null(noDeadline.MonthsLeft); Assert.Null(noDeadline.MonthlyToTarget);
        var funded = FinancialGoalAllocationService.WithMonthlyPace(Progress(0m, funded: true), new DateOnly(2027, 6, 1), Today);
        Assert.Null(funded.MonthsLeft); Assert.Null(funded.MonthlyToTarget);
    }
}
