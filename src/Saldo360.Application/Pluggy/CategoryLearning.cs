using System.Text.RegularExpressions;
using Saldo360.Application.Classification;
using Saldo360.Application.CreditCards.Projection;
using Saldo360.Domain.Pluggy;

namespace Saldo360.Application.Pluggy;

/// <summary>Identidade usada para reaproveitar uma categoria: sempre na mesma conta; pelo estabelecimento, quando o banco o informa, ou pela descrição.</summary>
public readonly record struct CategoryLearningKey(Guid AccountLinkId, string Merchant, string Context, string Description);

/// <summary>
/// Categoria aprendida. <c>Taught</c> = o usuário mandou reaproveitar; senão, veio do hábito (<c>Matching</c> de <c>Total</c> escolhas iguais). Só a regra <c>Active</c> é aplicada:
/// ensinamentos divergentes para a mesma identidade ficam listados, mas não decidem nada.
/// </summary>
public sealed record LearnedCategoryRule(CategoryLearningKey Key, PluggyCategorizationCandidate Sample, Guid CategoryId, bool Taught, bool Active, int Matching, int Total, IReadOnlyList<Guid> EvidenceIds)
{
    public string Method => Taught ? CategoryLearning.TaughtMethod : CategoryLearning.HabitMethod;
    public string Reason => !Taught ? $"Você escolheu esta categoria em {Matching} de {Total} movimentos iguais nesta conta"
        : Key.Merchant.Length > 0 ? "Categoria ensinada nesta conta para o mesmo estabelecimento" : "Categoria ensinada nesta conta para a mesma descrição";
}

/// <summary>
/// O que dá para aprender das categorias escolhidas pelo usuário. Só compra em loja e débito de convênio: marketplace, Pix, transferência, boleto e crédito não provam a finalidade.
/// O que a própria regra categorizou nunca conta como escolha.
/// </summary>
public static partial class CategoryLearning
{
    public const string TaughtMethod = "rule:learned-merchant:v1";
    public const string HabitMethod = "rule:learned-habit:v1";
    public const int MinHabitChoices = 3;
    /// <summary>Parcela mínima de escolhas iguais, em percentual.</summary>
    public const int MinHabitSharePercent = 90;
    private const int MinNameLength = 4;

    /// <summary>Texto que o banco repete em qualquer compra; o que sobra depois dele é o nome.</summary>
    [GeneratedRegex(@"^(compra( (no|com|de|em))?( (cartao|debito|credito))*|debito automatico( da)?|pagamento|saida)\b\s*", RegexOptions.CultureInvariant)]
    private static partial Regex OperationPrefix();

    public static CategoryLearningKey? KeyOf(PluggyCategorizationCandidate c)
    {
        if (c.IsIncome || c.AccountLinkId == Guid.Empty) return null;
        var description = PluggyFinancialMapper.Normalize(c.Description);
        if (c.IsCardPurchase && PluggyFinancialMapper.Normalize(c.MerchantName) is { Length: >= MinNameLength } merchant
            && PluggyFinancialMapper.Normalize(c.MerchantCategory) is { Length: > 0 } merchantCategory)
            return merchantCategory.Contains("marketplace", StringComparison.Ordinal) || description.Length < MinNameLength ? null
                : new(c.AccountLinkId, merchant, merchantCategory, description);

        var operation = PluggyOperationCodes.Normalize(c.OperationType);
        // No cartão, "OUTROS" é conta, boleto ou encargo pago pela fatura, não compra em loja.
        var eligible = c.IsCardPurchase ? operation is "" or "PAGAMENTO" or "CARTAO" : operation is "CARTAO" or "CONVENIO_ARRECADACAO";
        if (!eligible || FinancialExternalCategoryCatalog.IsTransfer(operation, description) || FinancialExternalCategoryCatalog.IsMarketplace(description)
            || FinancialExternalCategoryCatalog.IsMarketplace(PluggyFinancialMapper.Normalize(c.MerchantName))
            || FinancialClassificationRules.Evaluate(PluggyCategorizationService.ToInput(c)) is not null) return null;
        // Sem o sufixo de parcela ou data: "LOJA 01/03" e "LOJA 02/03" são a mesma loja.
        var text = CardInstallmentProjector.BaseKey(c.Description);
        var name = OperationPrefix().Replace(text, string.Empty);
        return name.Count(char.IsLetter) < MinNameLength ? null : new(c.AccountLinkId, string.Empty, operation, text);
    }

    public static IReadOnlyList<LearnedCategoryRule> Rules(IReadOnlyList<PluggyCategorizationCandidate> candidates)
    {
        var rules = new List<LearnedCategoryRule>();
        foreach (var (key, choices) in ChoicesByKey(candidates))
        {
            var taught = choices.Where(c => c.MethodVersion == PluggyPosting.MerchantLearningMethod).ToList();
            if (taught.Count > 0)
            {
                var valid = taught.Where(IsCurrent).Select(c => c.EffectiveLearnedCategoryId!.Value).Distinct().ToList();
                foreach (var group in taught.GroupBy(c => c.EffectiveLearnedCategoryId!.Value))
                    rules.Add(new(key, group.MinBy(c => c.PostingId)!, group.Key, true, valid.Count == 1 && valid[0] == group.Key, group.Count(), taught.Count, group.Select(c => c.PostingId).ToList()));
            }
            else if (Majority(choices) is { } habit && habit.Total >= MinHabitChoices && habit.Matching.Count * 100 >= habit.Total * MinHabitSharePercent)
                rules.Add(new(key, habit.Matching.MinBy(c => c.PostingId)!, habit.CategoryId, false, true, habit.Matching.Count, habit.Total, habit.Matching.Select(c => c.PostingId).ToList()));
        }
        return rules;
    }

    /// <summary>Categoria para preencher na revisão, à espera de confirmação: a da regra ativa ou, com menos escolhas que o mínimo do hábito, a única já escolhida.</summary>
    public static IReadOnlyDictionary<CategoryLearningKey, Guid> Suggestions(IReadOnlyList<PluggyCategorizationCandidate> candidates)
    {
        var suggestions = Rules(candidates).Where(r => r.Active).ToDictionary(r => r.Key, r => r.CategoryId);
        foreach (var (key, choices) in ChoicesByKey(candidates))
            if (choices.All(c => c.MethodVersion != PluggyPosting.MerchantLearningMethod) && Majority(choices) is { } few && few.Total < MinHabitChoices && few.Matching.Count == few.Total)
                suggestions.TryAdd(key, few.CategoryId);
        return suggestions;
    }

    private static Dictionary<CategoryLearningKey, List<PluggyCategorizationCandidate>> ChoicesByKey(IReadOnlyList<PluggyCategorizationCandidate> candidates) =>
        candidates.Where(c => c.Source == PluggyCategorySource.User && c.PostingCategoryId is not null).Select(c => (Key: KeyOf(c), Candidate: c)).Where(x => x.Key is not null)
            .GroupBy(x => x.Key!.Value, x => x.Candidate).ToDictionary(g => g.Key, g => g.ToList());

    /// <summary>
    /// Categoria mais escolhida. Nula quando o usuário desativou o aprendizado desta identidade ou quando a mais escolhida é "Outros", que não diz nada sobre a compra.
    /// As parcelas de uma mesma compra valem uma escolha.
    /// </summary>
    private static (Guid CategoryId, List<PluggyCategorizationCandidate> Matching, int Total)? Majority(List<PluggyCategorizationCandidate> choices)
    {
        if (choices.Any(c => c.MethodVersion == PluggyPosting.LearningDisabledMethod)) return null;
        var distinct = choices.Where(IsCurrent).DistinctBy(c => (c.SeriesKey ?? c.PostingId.ToString("N"), c.PostingCategoryId)).ToList();
        if (distinct.Count == 0) return null;
        var top = distinct.GroupBy(c => c.PostingCategoryId!.Value).MaxBy(g => g.Count())!.ToList();
        return top[0].CurrentIsFallback ? null : (top[0].PostingCategoryId!.Value, top, distinct.Count);
    }

    /// <summary>A categoria do lançamento ainda é a que o usuário escolheu na revisão.</summary>
    private static bool IsCurrent(PluggyCategorizationCandidate c) => c.CurrentCategoryId == c.PostingCategoryId;
}
