using Saldo360.Application.Dashboard.PlanActual;
using Saldo360.Application.MonthlyPlan;

namespace Saldo360.Tests.Application;

[Trait("Category", "CORE")]
[Trait("Area", "Planning")]
[Trait("Profile", "FAST")]
public sealed class FinancialSimulationTests
{
    private static PlanMonthDto Month(string competence, bool complete = true) => new(
        competence, "Future", null, null, "1000.00", "0.00", "500.00", "Plan", "500.00", "0.00", null,
        null, "500.00", "0.00", "500.00", "100.00", "100.00", null, "Positive", "Low", [], new(complete, "Covered", []), "100.00", "400.00");

    private static SixMonthPlanDto Plan(params PlanMonthDto[] months) => new("2026-12", "2027-05", new(2026, 11, 28),
        new PlanActualScopeDto("account", "account", Guid.NewGuid(), "Conta", "PF", null, null, false, []), months,
        new([], 0, 0, null, "0.00"));

    [Fact]
    public void PurchaseDistributesEveryCentAndCarriesCashImpactForward()
    {
        var result = FinancialSimulation.Compare(Plan(Month("2026-12"), Month("2027-01"), Month("2027-02")), new("purchase", "100.00", 3, null, null, null));
        Assert.Equal(["-33.34", "-33.33", "-33.33"], result.Months.Select(row => row.CashDelta));
        Assert.Equal(["66.66", "33.33", "0.00"], result.Months.Select(row => row.SimulatedClosing));
        Assert.Equal("533.34", result.Months[0].SimulatedConsumption);
        Assert.Equal("100.00", result.NewTotal);
    }

    [Fact]
    public void ReductionLargerThanKnownObligationsLeavesThePathUnavailable()
    {
        var result = FinancialSimulation.Compare(Plan(Month("2026-12"), Month("2027-01")), new("saving", "401.00", 1, null, null, null));
        Assert.All(result.Months, row => { Assert.False(row.Complete); Assert.Null(row.SimulatedClosing); });
    }

    [Fact]
    public void DebtReplacesTheOriginalInstallmentsOnceAndIncludesUpfrontFees()
    {
        var result = FinancialSimulation.Compare(Plan(Month("2026-12"), Month("2027-01"), Month("2027-02")), new("debt", "60.00", 3, "100.00", 2, "25.00"));
        Assert.Equal(["15.00", "40.00", "-60.00"], result.Months.Select(row => row.CashDelta));
        Assert.Equal("205.00", result.NewTotal);
        Assert.Equal("200.00", result.CurrentTotal);
        Assert.Null(result.Months[0].SimulatedConsumption);
    }
}
