using System.Globalization;
using Saldo360.Application.Accounts;
using Saldo360.Application.Budgets;
using Saldo360.Application.Categories;
using Saldo360.Application.CreditCards;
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
        var consumed = Consumed(facts, cardPayers, pfAccounts);
        var months = Enumerable.Range(0, WindowMonths).Select(first.AddMonths).ToList();
        // Mês sem nenhum gasto registrado é falta de histórico, não um mês de despesa zero: entraria na média para baixo.
        if (months.Any(month => !consumed.Any(f => InMonth(f, month)))) return Unavailable(Reasons.InsufficientHistory);

        var essential = EssentialFacts(facts, essentialCategories, cardPayers, pfAccounts);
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

    private static List<BudgetFact> Consumed(IReadOnlyList<BudgetFact> facts, IReadOnlyDictionary<Guid, Guid> cardPayers, IReadOnlySet<Guid> pfAccounts) =>
        facts.Where(f => f.State is BudgetFactState.Realized or BudgetFactState.CardLaunched)
            .Where(f => f.CardId is { } card ? cardPayers.TryGetValue(card, out var payer) && pfAccounts.Contains(payer) : f.AccountId is { } account && pfAccounts.Contains(account)).ToList();

    /// <summary>Os gastos que formam a média essencial.</summary>
    public static List<BudgetFact> EssentialFacts(IReadOnlyList<BudgetFact> facts, IReadOnlySet<Guid> essentialCategories, IReadOnlyDictionary<Guid, Guid> cardPayers, IReadOnlySet<Guid> pfAccounts) =>
        Consumed(facts, cardPayers, pfAccounts).Where(f => f.CategoryId is { } id && essentialCategories.Contains(id)).ToList();

    private static bool InMonth(BudgetFact fact, DateOnly month) => fact.Date.Year == month.Year && fact.Date.Month == month.Month;
}

/// <summary>O que a média essencial lê: os gastos dos três últimos meses fechados e o que diz quais contam.</summary>
public sealed record EssentialBase(DateOnly First, IReadOnlyList<BudgetFact> Facts, IReadOnlyDictionary<Guid, string> CategoryPaths, IReadOnlySet<Guid> Essential,
    IReadOnlyDictionary<Guid, Guid> Payers, IReadOnlySet<Guid> PfAccounts);

/// <summary>Leitura única da média essencial, usada pela Saúde financeira e pela meta da reserva em meses (FINUX-64): as duas telas partem da mesma base.</summary>
public sealed class EssentialSpendingService(IFinancialCategoryRepository categories, IFinancialBudgetExecutionRepository budgetFacts, FinancialAccountService accounts,
    IFinancialCreditCardRepository cards)
{
    private (Guid Workspace, DateOnly Today, EssentialBase? Base)? _read;

    /// <summary>Nulo sem categoria essencial marcada (e então nenhum lançamento é lido). Uma leitura por requisição: cada objetivo e a Saúde financeira pedem a mesma base.</summary>
    public async Task<EssentialBase?> ReadAsync(Guid workspaceId, Guid userId, DateOnly today, CancellationToken ct)
    {
        if (_read is { } done && done.Workspace == workspaceId && done.Today == today) return done.Base;
        var read = await LoadAsync(workspaceId, userId, today, ct);
        _read = (workspaceId, today, read);
        return read;
    }

    /// <summary>A média sem a cobertura: não supõe que exista reserva. Falha de leitura vira indisponível com o motivo.</summary>
    public async Task<OverviewEssentialsDto> MonthlyBaseAsync(Guid workspaceId, Guid userId, DateOnly today, CancellationToken ct)
    {
        var result = await BuildAsync(workspaceId, userId, today, null, ct);
        return result with { Reasons = result.Reasons.Where(r => r != EssentialCoverageCalculator.Reasons.NoEmergencyFund).ToList() };
    }

    public async Task<OverviewEssentialsDto> BuildAsync(Guid workspaceId, Guid userId, DateOnly today, decimal? reserve, CancellationToken ct)
    {
        try
        {
            return await ReadAsync(workspaceId, userId, today, ct) is { } read
                ? EssentialCoverageCalculator.Build(read.First, read.Facts, read.Essential, read.Payers, read.PfAccounts, reserve)
                : EssentialCoverageCalculator.Unavailable(EssentialCoverageCalculator.Reasons.NoEssentialCategories);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return EssentialCoverageCalculator.Unavailable(EssentialCoverageCalculator.Reasons.ReadFailed);
        }
    }

    private async Task<EssentialBase?> LoadAsync(Guid workspaceId, Guid userId, DateOnly today, CancellationToken ct)
    {
        var essential = (await categories.ListAsync(workspaceId, includeInactive: true, ct)).Where(c => c.Type == CategoryType.Expense && c.IsEssential).Select(c => c.Id).ToHashSet();
        if (essential.Count == 0) return null;
        var current = new DateOnly(today.Year, today.Month, 1);
        var first = current.AddMonths(-EssentialCoverageCalculator.WindowMonths);
        var (facts, paths) = await budgetFacts.ReadFactsAsync(workspaceId, first, current, ct);
        var pf = (await accounts.ListAsync(workspaceId, userId, includeInactive: true, ct) ?? []).Where(a => a.FinancialScope == FinancialScope.PF).Select(a => a.Id).ToHashSet();
        var payers = (await cards.ListAsync(workspaceId, includeArchived: true, ct)).Where(c => c.DefaultPaymentAccountId is not null).ToDictionary(c => c.Id, c => c.DefaultPaymentAccountId!.Value);
        return new(first, facts, paths, essential, payers, pf);
    }
}

public sealed partial class DashboardOverviewService
{
    /// <summary>Vale para todas as contas PF e parte de hoje, não da competência nem da conta escolhidas.</summary>
    private Task<OverviewEssentialsDto> BuildEssentialsAsync(Guid workspaceId, Guid userId, DateOnly today, OverviewGoalsDto goals, CancellationToken ct) =>
        essentialSpending.BuildAsync(workspaceId, userId, today, goals.EmergencyFund is { } fund ? decimal.Parse(fund.Allocated, CultureInfo.InvariantCulture) : null, ct);
}
