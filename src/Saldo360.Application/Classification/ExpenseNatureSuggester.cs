using System.Text.RegularExpressions;
using Saldo360.Application.Budgets;
using Saldo360.Application.CreditCards.Projection;
using Saldo360.Application.Pluggy;
using Saldo360.Domain.Categories;

namespace Saldo360.Application.Classification;

/// <summary>O que sustenta a sugestão de tipo.</summary>
public enum NatureSuggestionBasis
{
    /// <summary>A pessoa já classificou despesas iguais, sempre com o mesmo tipo.</summary>
    ConfirmedHistory,
    /// <summary>Uma cobrança por mês, com valor parecido.</summary>
    MonthlyRepetition,
    /// <summary>Várias compras por mês no mesmo lugar.</summary>
    FrequentPurchases,
}

/// <summary>
/// Sugestão de tipo para despesas iguais da mesma conta ou cartão. <c>Pending</c>: as que ainda estão sem tipo, a que a confirmação se aplica.
/// <c>Occurrences</c>, <c>Months</c> e os valores descrevem a evidência; em <see cref="NatureSuggestionBasis.ConfirmedHistory"/>, só as já classificadas pela pessoa.
/// </summary>
public sealed record NatureSuggestion(ExpenseNature Nature, NatureSuggestionBasis Basis, int Occurrences, int Months, decimal MinAmount, decimal MaxAmount, IReadOnlyList<BudgetFact> Pending);

/// <summary>
/// Sugere fixa ou variável a partir do histórico (FINUX-62). É só uma proposta: nada é gravado sem confirmação, e na dúvida não há sugestão. Ficam de fora parcelas de
/// compra (acabam sozinhas), juros e encargos (não são um compromisso), marketplace e QR Code sem favorecido (cada compra é uma coisa diferente).
/// </summary>
public static partial class ExpenseNatureSuggester
{
    public const int HistoryMonths = 6;
    public const int MinMonths = 3;
    /// <summary>O maior valor pode ser até este múltiplo do menor: água e luz variam, mas continuam sendo a mesma conta.</summary>
    public const decimal MaxAmountRatio = 2m;
    public const int MinPurchasesPerMonth = 3;
    private const int MinNameLength = 4;

    [GeneratedRegex(@"\d{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex LongNumber();

    [GeneratedRegex(@"\b(juros|iof|multa|mora|encargos?|qr ?-?code)\b", RegexOptions.CultureInvariant)]
    private static partial Regex NotACommitment();

    /// <param name="facts">Registros da janela de análise, inclusive os já classificados.</param>
    /// <param name="from">Início do período em revisão: só há sugestão se alguma despesa dele estiver sem tipo.</param>
    /// <param name="to">Fim do período em revisão, que também encerra a janela.</param>
    public static IReadOnlyList<NatureSuggestion> Suggest(IEnumerable<BudgetFact> facts, DateOnly from, DateOnly to) =>
        facts.Select(fact => (Fact: fact, Key: KeyOf(fact))).Where(x => x.Key is not null)
            .GroupBy(x => x.Key!.Value, x => x.Fact)
            .Select(group => Evaluate(group.OrderBy(fact => fact.Date).ThenBy(fact => fact.RecordId).ToList(), to))
            .OfType<NatureSuggestion>()
            .Where(suggestion => suggestion.Pending.Any(fact => fact.Date >= from))
            .OrderByDescending(suggestion => suggestion.Pending.Sum(fact => fact.Amount)).ThenBy(suggestion => suggestion.Pending[0].RecordId)
            .ToList();

    private static NatureSuggestion? Evaluate(List<BudgetFact> group, DateOnly to)
    {
        var pending = group.Where(fact => fact.Nature == ExpenseNature.Undefined).ToList();
        if (pending.Count == 0) return null;

        var chosen = group.Where(fact => fact.Nature != ExpenseNature.Undefined).ToList();
        if (chosen.Count > 0) // a escolha da pessoa vence a repetição; escolhas divergentes não sustentam sugestão
            return chosen.Select(fact => fact.Nature).Distinct().ToList() is [var nature] ? Of(nature, NatureSuggestionBasis.ConfirmedHistory, chosen, pending) : null;

        var months = MonthsOf(group);
        if (months < MinMonths || group[^1].Date < new DateOnly(to.Year, to.Month, 1).AddMonths(-1)) return null;
        if (group.Count == months && group.Max(fact => fact.Amount) <= group.Min(fact => fact.Amount) * MaxAmountRatio)
            return Of(ExpenseNature.Fixed, NatureSuggestionBasis.MonthlyRepetition, group, pending);
        return group.Count >= months * MinPurchasesPerMonth ? Of(ExpenseNature.Variable, NatureSuggestionBasis.FrequentPurchases, group, pending) : null;
    }

    private static NatureSuggestion Of(ExpenseNature nature, NatureSuggestionBasis basis, List<BudgetFact> evidence, List<BudgetFact> pending) =>
        new(nature, basis, evidence.Count, MonthsOf(evidence), evidence.Min(fact => fact.Amount), evidence.Max(fact => fact.Amount), pending);

    private static int MonthsOf(List<BudgetFact> facts) => facts.Select(fact => (fact.Date.Year, fact.Date.Month)).Distinct().Count();

    private static (Guid Source, string Text)? KeyOf(BudgetFact fact)
    {
        if (fact.Amount <= 0m || fact.InvoiceFinancing || fact.Origin is not (BudgetFactOrigin.Transaction or BudgetFactOrigin.CardInstallment)) return null;
        if ((fact.CardId ?? fact.AccountId) is not { } source) return null;
        var text = CardInstallmentProjector.BaseKey(fact.Description);
        // No cartão, o sufixo "2/10" é parcela; no extrato da conta costuma ser a data.
        if (fact.IsCard && text != PluggyFinancialMapper.Normalize(fact.Description)) return null;
        if (NotACommitment().IsMatch(text) || FinancialExternalCategoryCatalog.IsMarketplace(text)) return null;
        var name = string.Join(' ', LongNumber().Replace(text, " ").Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return name.Count(char.IsLetter) < MinNameLength ? null : (source, name);
    }
}
