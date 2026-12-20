using System.Globalization;
using Saldo360.Domain.Accounts;
using Saldo360.Domain.Common;

namespace Saldo360.Application.MonthlyPlan;

public sealed record FinancialSimulationInput(string? Kind, string? Amount, int Months, string? CurrentInstallment, int? CurrentMonths, string? Upfront);
public sealed record FinancialSimulationMonth(string Competence, string CashDelta, string? BudgetDelta, string? BaseConsumption, string? SimulatedConsumption, string? BudgetTarget, string? BaseClosing, string? SimulatedClosing,
    string? BaseOverdraftUsed, string? SimulatedOverdraftUsed, bool Complete);
public sealed record FinancialSimulationDto(string Kind, string From, DateOnly AsOf, string ScopeKind, string? AccountName, string? NewTotal, string? CurrentTotal, int TermMonths, int DisplayedMonths,
    IReadOnlyList<FinancialSimulationMonth> Months);

public static class FinancialSimulation
{
    public static bool IsValid(FinancialSimulationInput input) => input.Kind is "purchase" or "saving" or "debt"
        && input.Months is >= 1 and <= 36 && Parse(input.Amount) is > 0m and var amount
        && (input.Kind != "purchase" || amount * 100m >= input.Months)
        && (input.Kind != "debt" || (input.CurrentMonths is >= 1 and <= 36 && Parse(input.CurrentInstallment) is > 0m && Parse(input.Upfront) is >= 0m));

    public static FinancialSimulationDto Compare(SixMonthPlanDto plan, FinancialSimulationInput input)
    {
        if (!IsValid(input)) throw new ArgumentException("Simulação inválida.", nameof(input));
        var amount = Parse(input.Amount)!.Value;
        var debt = input.Kind == "debt";
        var current = debt ? Parse(input.CurrentInstallment)!.Value : 0m;
        var upfront = debt ? Parse(input.Upfront)!.Value : 0m;
        var term = debt ? Math.Max(input.Months, input.CurrentMonths!.Value) : input.Months;
        var cumulative = 0m;
        var completePath = true;
        var rows = new List<FinancialSimulationMonth>();
        foreach (var (month, index) in plan.Months.Select((month, i) => (month, i)))
        {
            var removed = debt ? index < input.CurrentMonths ? current : 0m : input.Kind == "saving" && index < input.Months ? amount : 0m;
            var added = index >= input.Months ? 0m : input.Kind switch
            {
                "purchase" => Installment(amount, input.Months, index),
                "debt" => amount + (index == 0 ? upfront : 0m),
                _ => 0m,
            };
            var delta = removed - added;
            cumulative += delta;
            var closing = Parse(month.ClosingBalance);
            // Ajustes que retiram despesas só podem usar a mesma natureza da hipótese na Agenda.
            var removable = Parse(debt ? month.PendingDebtExpense : month.PendingOrdinaryExpense);
            completePath &= month.PeriodKind != "Past" && month.Coverage.DataComplete && closing is not null
                && (removed == 0m || removable is { } obligations && removed <= obligations);
            var simulated = completePath ? closing + cumulative : null;
            var single = plan.Scope.Kind != "all" && plan.Scope.AccountId is not null;
            var baseConsumption = debt ? null : Parse(month.ProjectedExpense);
            var scenarioConsumption = completePath && baseConsumption - delta is >= 0m ? baseConsumption - delta : null;
            rows.Add(new(month.Competence, Money.Format(delta), debt ? null : Money.Format(-delta), Format(baseConsumption), Format(scenarioConsumption),
                debt ? null : month.PlannedExpense, Format(closing), Format(simulated),
                single && closing.HasValue ? Money.Format(OverdraftUse.Used(closing.Value)) : null,
                single && simulated.HasValue ? Money.Format(OverdraftUse.Used(simulated.Value)) : null, completePath));
        }
        var total = input.Kind == "purchase" ? amount : (decimal?)null;
        if (debt) total = amount * input.Months + upfront;
        return new(input.Kind!, plan.From, plan.AsOf, plan.Scope.Kind, plan.Scope.AccountName, Format(total), debt ? Money.Format(current * input.CurrentMonths!.Value) : null, term, rows.Count, rows);
    }

    private static decimal Installment(decimal total, int count, int index)
    {
        var cents = total * 100m;
        var portion = decimal.Floor(cents / count);
        return (portion + (index < cents % count ? 1m : 0m)) / 100m;
    }

    private static decimal? Parse(string? value) => decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount)
        && Money.Validate(amount, "O valor") is null ? amount : null;
    private static string? Format(decimal? value) => value is { } amount ? Money.Format(amount) : null;
}
