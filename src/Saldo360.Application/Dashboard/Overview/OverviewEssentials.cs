using System.Globalization;
using Saldo360.Application.Budgets;
using Saldo360.Application.Categories;
using Saldo360.Application.Dashboard.PlanActual;
using Saldo360.Domain.Accounts;
using Saldo360.Domain.Categories;

namespace Saldo360.Application.Dashboard.Overview;

/// <summary>Despesa essencial de um mês fechado (líquida de devoluções e estornos).</summary>
public sealed record EssentialMonthDto(string Competence, string Total);

/// <summary>
/// FINUX-13/39: cobertura das despesas essenciais pela reserva de emergência. <c>MonthlyAverage</c> = média mensal, nos três últimos meses fechados, do consumo PF das categorias que a pessoa
/// marcou como essenciais (mesmos fatos do orçamento). <c>CoverageMonths</c> = reserva ÷ média, com uma casa e arredondada para baixo. <c>State</c>: Complete, Partial (há despesa sem categoria na
/// janela, então a média pode estar baixa) ou Unavailable. O que não tem base vem nulo com o motivo em <c>Reasons</c>, nunca zero.
/// </summary>
public sealed record OverviewEssentialsDto(string State, string? MonthlyAverage, string? CoverageMonths, IReadOnlyList<EssentialMonthDto> Months, IReadOnlyList<string> Reasons);

public static class EssentialCoverageCalculator
{
    public const int WindowMonths = 3;

    public static class Reasons
    {
        public const string NoEssentialCategories = "NoEssentialCategories";
        public const string InsufficientHistory = "InsufficientHistory";
        public const string NoEssentialSpending = "NoEssentialSpending";
        public const string NoEmergencyFund = "NoEmergencyFund";
        public const string UncategorizedExpenses = "UncategorizedExpenses";
        public const string ReadFailed = "ReadFailed";
    }

    public static OverviewEssentialsDto Unavailable(string reason, IReadOnlyList<EssentialMonthDto>? months = null) => new("Unavailable", null, null, months ?? [], [reason]);

    /// <summary><paramref name="facts"/>: fatos do orçamento da janela [<paramref name="first"/>, + 3 meses). <paramref name="reserve"/> nulo = não há objetivo de reserva de emergência.</summary>
    public static OverviewEssentialsDto Build(DateOnly first, IReadOnlyList<BudgetFact> facts, IReadOnlySet<Guid> essentialCategories, IReadOnlyDictionary<Guid, Guid> cardPayers,
        IReadOnlySet<Guid> pfAccounts, decimal? reserve)
    {
        if (essentialCategories.Count == 0) return Unavailable(Reasons.NoEssentialCategories);
        var consumed = facts.Where(f => f.State is BudgetFactState.Realized or BudgetFactState.CardLaunched)
            .Where(f => f.CardId is { } card ? cardPayers.TryGetValue(card, out var payer) && pfAccounts.Contains(payer) : f.AccountId is { } account && pfAccounts.Contains(account)).ToList();
        var months = Enumerable.Range(0, WindowMonths).Select(first.AddMonths).ToList();
        // Mês sem nenhum gasto registrado é falta de histórico, não um mês de despesa zero: entraria na média para baixo.
        if (months.Any(month => !consumed.Any(f => InMonth(f, month)))) return Unavailable(Reasons.InsufficientHistory);

        var essential = consumed.Where(f => f.CategoryId is { } id && essentialCategories.Contains(id)).ToList();
        var totals = months.Select(month => (Month: month, Total: essential.Where(f => InMonth(f, month)).Sum(f => f.Amount))).ToList();
        var lines = totals.Select(m => new EssentialMonthDto($"{m.Month.Year:0000}-{m.Month.Month:00}", PlanActualCalculator.Cents(m.Total))).ToList();
        var average = decimal.Round(totals.Sum(m => m.Total) / WindowMonths, 2, MidpointRounding.AwayFromZero);
        if (average <= 0m) return Unavailable(Reasons.NoEssentialSpending, lines);

        var reasons = new List<string>();
        if (reserve is null) reasons.Add(Reasons.NoEmergencyFund);
        var uncategorized = consumed.Any(f => f.CategoryId is null && f.Amount > 0m);
        if (uncategorized) reasons.Add(Reasons.UncategorizedExpenses);
        var coverage = reserve is { } amount ? (decimal.Floor(amount * 10m / average) / 10m).ToString("0.0", CultureInfo.InvariantCulture) : null;
        return new(uncategorized ? "Partial" : "Complete", PlanActualCalculator.Cents(average), coverage, lines, reasons);
    }

    private static bool InMonth(BudgetFact fact, DateOnly month) => fact.Date.Year == month.Year && fact.Date.Month == month.Month;
}

public sealed partial class DashboardOverviewService
{
    /// <summary>Vale para todas as contas PF e parte de hoje, não da competência nem da conta escolhidas. Sem categoria marcada, nenhum lançamento é lido.</summary>
    private async Task<OverviewEssentialsDto> BuildEssentialsAsync(Guid workspaceId, Guid userId, DateOnly today, OverviewGoalsDto goals, CancellationToken ct)
    {
        try
        {
            var essential = (await categoryRepository.ListAsync(workspaceId, includeInactive: true, ct)).Where(c => c.Type == CategoryType.Expense && c.IsEssential).Select(c => c.Id).ToHashSet();
            if (essential.Count == 0) return EssentialCoverageCalculator.Unavailable(EssentialCoverageCalculator.Reasons.NoEssentialCategories);
            var current = new DateOnly(today.Year, today.Month, 1);
            var first = current.AddMonths(-EssentialCoverageCalculator.WindowMonths);
            var (facts, _) = await budgetFacts.ReadFactsAsync(workspaceId, first, current, ct);
            var payers = (await cardRepository.ListAsync(workspaceId, includeArchived: true, ct)).Where(c => c.DefaultPaymentAccountId is not null).ToDictionary(c => c.Id, c => c.DefaultPaymentAccountId!.Value);
            var pf = (await accountService.ListAsync(workspaceId, userId, includeInactive: true, ct) ?? []).Where(a => a.FinancialScope == FinancialScope.PF).Select(a => a.Id).ToHashSet();
            decimal? reserve = goals.EmergencyFund is { } fund ? decimal.Parse(fund.Allocated, CultureInfo.InvariantCulture) : null;
            return EssentialCoverageCalculator.Build(first, facts, essential, payers, pf, reserve);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return EssentialCoverageCalculator.Unavailable(EssentialCoverageCalculator.Reasons.ReadFailed);
        }
    }
}
