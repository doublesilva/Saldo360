using System.Globalization;
using Saldo360.Application.Dashboard.Overview;
using Saldo360.Domain.Common;

namespace Saldo360.Application.NetWorth;

/// <summary>Entradas de uma categoria num mês, nas contas pessoais. <c>CategoryId</c> nulo = entrada ainda sem categoria.</summary>
public sealed record IncomeFact(Guid? CategoryId, DateOnly Month, decimal Amount);

/// <summary>Por que um indicador não tem valor ou pode estar menor do que o real. Os motivos da média essencial chegam com o código dela.</summary>
public static class IndependenceReason
{
    public const string NoIndependentCategories = "NoIndependentCategories", InsufficientHistory = "InsufficientHistory", UncategorizedIncome = "UncategorizedIncome",
        NoPersonalAccount = "NoPersonalAccount", AccountWithoutBalance = "AccountWithoutBalance";
}

/// <summary>Tudo o que os indicadores leem. <c>MarkedCategories</c>: caminho das categorias que contam como renda independente; <c>HistoryMonths</c>: meses com algum lançamento nas contas pessoais.</summary>
public sealed record IndependenceFacts(OverviewEssentialsDto Essentials, IReadOnlyDictionary<Guid, string> MarkedCategories, IReadOnlyList<IncomeFact> Income, IReadOnlySet<DateOnly> HistoryMonths,
    IReadOnlyList<decimal?> PersonalBalances);

public sealed record IndependentMonthDto(string Competence, string Total);
public sealed record IndependentSourceDto(string Name, string Total);

/// <summary>
/// <c>CoveragePercent</c> = renda independente média ÷ média essencial, arredondado para baixo; <c>MonthlyGap</c> = quanto falta por mês (zero quando cobre). <c>Sources</c> traz o total de cada
/// categoria nos três meses. Sem base o valor é nulo, com o motivo em <c>Reasons</c>, nunca zero.
/// </summary>
public sealed record IndependentIncomeDto(string State, string? MonthlyAverage, string? CoveragePercent, string? MonthlyGap, IReadOnlyList<IndependentMonthDto> Months, IReadOnlyList<IndependentSourceDto> Sources,
    IReadOnlyList<string> Reasons);

/// <summary>Quantos meses de despesa essencial o saldo somado das contas pessoais paga, sem limite de cheque especial, conta PJ nem bens.</summary>
public sealed record RunwayDto(string State, string? Available, string? Months, IReadOnlyList<string> Reasons);

public sealed record IndependenceDto(DateOnly AsOf, string From, string Through, string? EssentialAverage, IndependentIncomeDto Income, RunwayDto Runway);

/// <summary>FINUX-66: liberdade financeira. Puro. A despesa essencial é a mesma média da Saúde financeira, e a renda usa os mesmos três últimos meses fechados.</summary>
public static class IndependenceCalculator
{
    public static IndependenceDto Calculate(IndependenceFacts facts, DateOnly today)
    {
        var first = FirstMonth(today);
        var months = Enumerable.Range(0, EssentialCoverageCalculator.WindowMonths).Select(first.AddMonths).ToList();
        var essential = facts.Essentials.MonthlyAverage is { } text ? decimal.Parse(text, CultureInfo.InvariantCulture) : (decimal?)null;
        return new(today, Competence(first), Competence(months[^1]), facts.Essentials.MonthlyAverage, Income(facts, months, essential), Runway(facts, essential));
    }

    public static DateOnly FirstMonth(DateOnly today) => new DateOnly(today.Year, today.Month, 1).AddMonths(-EssentialCoverageCalculator.WindowMonths);

    private static IndependentIncomeDto Income(IndependenceFacts facts, IReadOnlyList<DateOnly> months, decimal? essential)
    {
        if (facts.MarkedCategories.Count == 0) return Unavailable(IndependenceReason.NoIndependentCategories);
        // Mês sem nenhum lançamento é falta de histórico, não um mês sem renda: entraria na média para baixo.
        if (!months.All(facts.HistoryMonths.Contains)) return Unavailable(IndependenceReason.InsufficientHistory);

        var marked = facts.Income.Where(i => i.CategoryId is { } id && facts.MarkedCategories.ContainsKey(id)).ToList();
        var average = decimal.Round(marked.Sum(i => i.Amount) / months.Count, 2, MidpointRounding.AwayFromZero);
        var reasons = new List<string>();
        if (facts.Income.Any(i => i.CategoryId is null && i.Amount > 0m)) reasons.Add(IndependenceReason.UncategorizedIncome);
        reasons.AddRange(facts.Essentials.Reasons);
        return new(essential is null ? "Unavailable" : reasons.Count > 0 ? "Partial" : "Complete", Money.Format(average),
            essential is { } cost ? Tenths(average * 100m / cost) : null, essential is { } monthly ? Money.Format(Math.Max(0m, monthly - average)) : null,
            months.Select(month => new IndependentMonthDto(Competence(month), Money.Format(marked.Where(i => i.Month == month).Sum(i => i.Amount)))).ToList(),
            marked.GroupBy(i => i.CategoryId!.Value).Select(g => (Name: facts.MarkedCategories[g.Key], Total: g.Sum(i => i.Amount))).OrderByDescending(s => s.Total).ThenBy(s => s.Name, StringComparer.Ordinal)
                .Select(s => new IndependentSourceDto(s.Name, Money.Format(s.Total))).ToList(), reasons);
    }

    private static RunwayDto Runway(IndependenceFacts facts, decimal? essential)
    {
        if (facts.PersonalBalances.Count == 0) return new("Unavailable", null, null, [IndependenceReason.NoPersonalAccount]);
        if (facts.PersonalBalances.All(b => b is null)) return new("Unavailable", null, null, [IndependenceReason.AccountWithoutBalance]);
        // O saldo negativo de uma conta consome o positivo da outra: usar o limite do banco não é ter dinheiro.
        var available = facts.PersonalBalances.Sum(b => b ?? 0m);
        var reasons = new List<string>();
        if (facts.PersonalBalances.Any(b => b is null)) reasons.Add(IndependenceReason.AccountWithoutBalance);
        reasons.AddRange(facts.Essentials.Reasons);
        return new(essential is null ? "Unavailable" : reasons.Count > 0 ? "Partial" : "Complete", Money.Format(available), essential is { } cost ? Tenths(Math.Max(0m, available) / cost) : null, reasons);
    }

    private static IndependentIncomeDto Unavailable(string reason) => new("Unavailable", null, null, null, [], [], [reason]);
    private static string Tenths(decimal value) => (decimal.Floor(value * 10m) / 10m).ToString("0.0", CultureInfo.InvariantCulture);
    private static string Competence(DateOnly month) => month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
}
