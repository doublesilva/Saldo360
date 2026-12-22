using Saldo360.Application.Budgets;
using Saldo360.Application.Dashboard.Overview;
using Saldo360.Domain.Categories;
using static Saldo360.Application.Dashboard.Overview.EssentialCoverageCalculator;

namespace Saldo360.Tests.Application;

/// <summary>FINUX-13/39: média das despesas essenciais nos três últimos meses fechados e quantos meses a reserva cobre.</summary>
[Trait("Category", "CORE")]
[Trait("Area", "Dashboard")]
public sealed class EssentialCoverageCalculatorTests
{
    private static readonly DateOnly First = new(2026, 7, 1);
    private static readonly Guid Home = Guid.CreateVersion7(), Leisure = Guid.CreateVersion7(), Pf = Guid.CreateVersion7(), Pj = Guid.CreateVersion7(), Card = Guid.CreateVersion7(), PjCard = Guid.CreateVersion7();
    private static readonly Dictionary<Guid, Guid> Payers = new() { [Card] = Pf, [PjCard] = Pj };

    private static BudgetFact Spent(int month, decimal amount, Guid? category, Guid? account = null, BudgetFactState state = BudgetFactState.Realized) =>
        new(state == BudgetFactState.Pending ? BudgetFactOrigin.PlannedTransaction : BudgetFactOrigin.Transaction, Guid.CreateVersion7(), new DateOnly(2026, month, 10), amount, state, category,
            ExpenseNature.Undefined, "Gasto", AccountId: account ?? Pf);

    private static BudgetFact OnCard(int month, decimal amount, Guid card) =>
        new(BudgetFactOrigin.CardInstallment, Guid.CreateVersion7(), new DateOnly(2026, month, 5), amount, BudgetFactState.CardLaunched, Home, ExpenseNature.Undefined, "Compra", card, "Cartão");

    private static OverviewEssentialsDto Calculate(IReadOnlyList<BudgetFact> facts, decimal? reserve = 3000m, Guid[]? essential = null) =>
        Build(First, facts, (essential ?? [Home]).ToHashSet(), Payers, new HashSet<Guid> { Pf }, reserve);

    private static List<BudgetFact> ThreeMonths(decimal each = 1000m) => [Spent(7, each, Home), Spent(8, each, Home), Spent(9, each, Home)];

    [Fact]
    public void AverageAndCoverage_UseOnlyRealizedPfSpendingOfTheMarkedCategories()
    {
        var result = Calculate([Spent(7, 900m, Home), Spent(8, 1000m, Home), Spent(9, 800m, Home), OnCard(9, 300m, Card),
            Spent(9, 500m, Leisure), Spent(9, 700m, Home, Pj), OnCard(9, 400m, PjCard), Spent(9, 250m, Home, state: BudgetFactState.Pending)]);

        Assert.Equal(("Complete", "1000.00", "3.0"), (result.State, result.MonthlyAverage, result.CoverageMonths));
        Assert.Equal([("2026-07", "900.00"), ("2026-08", "1000.00"), ("2026-09", "1100.00")], result.Months.Select(m => (m.Competence, m.Total)));
        Assert.Empty(result.Reasons);
    }

    [Fact]
    public void ARefundReducesTheMonthAndTheCoverageIsNeverRoundedUp()
    {
        var refund = new BudgetFact(BudgetFactOrigin.BankRefund, Guid.CreateVersion7(), new DateOnly(2026, 9, 20), -100m, BudgetFactState.Realized, Home, ExpenseNature.Undefined, "Devolução", AccountId: Pf);
        var result = Calculate([.. ThreeMonths(), refund], reserve: 1930m);

        Assert.Equal(("966.67", "1.9"), (result.MonthlyAverage, result.CoverageMonths)); // 1,996… vira 1,9
    }

    [Fact]
    public void WithoutABase_ThereIsAReasonAndNeverZero()
    {
        AssertUnavailable(Calculate(ThreeMonths(), essential: []), Reasons.NoEssentialCategories);
        AssertUnavailable(Calculate([Spent(8, 1000m, Home), Spent(9, 1000m, Home)]), Reasons.InsufficientHistory);
        AssertUnavailable(Calculate([Spent(7, 10m, Leisure), Spent(8, 10m, Leisure), Spent(9, 10m, Leisure)]), Reasons.NoEssentialSpending);

        static void AssertUnavailable(OverviewEssentialsDto result, string reason)
        {
            Assert.Equal(("Unavailable", null, null), (result.State, result.MonthlyAverage, result.CoverageMonths));
            Assert.Equal([reason], result.Reasons);
        }
    }

    [Fact]
    public void WithoutAnEmergencyFund_TheAverageIsKnownAndTheCoverageIsNot()
    {
        var none = Calculate(ThreeMonths(), reserve: null);
        Assert.Equal(("Complete", "1000.00", null), (none.State, none.MonthlyAverage, none.CoverageMonths));
        Assert.Equal([Reasons.NoEmergencyFund], none.Reasons);
        Assert.Equal("0.0", Calculate(ThreeMonths(), reserve: 0m).CoverageMonths); // a reserva existe e está vazia
    }

    [Fact]
    public void SpendingWithoutCategory_MakesTheAverageAnEstimateFromBelow()
    {
        var result = Calculate([.. ThreeMonths(), Spent(8, 50m, null)]);
        Assert.Equal(("Partial", "1000.00"), (result.State, result.MonthlyAverage));
        Assert.Equal([Reasons.UncategorizedExpenses], result.Reasons);
    }
}
