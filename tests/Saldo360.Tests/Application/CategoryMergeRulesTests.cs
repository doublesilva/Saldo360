using Saldo360.Application.Categories;
using Saldo360.Application.Classification;
using Saldo360.Application.Pluggy;
using Saldo360.Domain.Categories;

namespace Saldo360.Tests.Application;

/// <summary>FINUX-59: quando duas categorias podem ser juntadas e para onde vai quem procura a antiga pelo nome.</summary>
[Trait("Category", "CORE")]
[Trait("Area", "Categories")]
public sealed class CategoryMergeRulesTests
{
    private static CategoryMergeSide Side(string label) => new(Guid.NewGuid(), label, CategoryType.Expense, true, 0, false, false, false, false, false, false, false);

    [Fact]
    public void Blocker_AllowsEquivalentCategories_EvenWhenTheSourceIsInactive()
    {
        Assert.Null(CategoryMergeRules.Blocker(Side("Farmácia"), Side("Saúde")));
        Assert.Null(CategoryMergeRules.Blocker(Side("Farmácia") with { IsAvailable = false }, Side("Saúde")));
    }

    [Fact]
    public void Blocker_ExplainsEachImpediment()
    {
        var (source, target) = (Side("Farmácia"), Side("Saúde"));
        (string Expected, string? Actual)[] cases =
        [
            ("diferente", CategoryMergeRules.Blocker(source, source)),
            ("mesmo tipo", CategoryMergeRules.Blocker(source, target with { Type = CategoryType.Income })),
            ("já foi juntada", CategoryMergeRules.Blocker(source with { AlreadyMerged = true }, target)),
            ("inativa", CategoryMergeRules.Blocker(source, target with { IsAvailable = false })),
            ("subcategorias", CategoryMergeRules.Blocker(source with { SubcategoryCount = 1 }, target)),
            ("Outros", CategoryMergeRules.Blocker(source with { IsUnclassifiedMarker = true }, target)),
            ("Outros", CategoryMergeRules.Blocker(source, target with { IsUnclassifiedMarker = true })),
            ("total de receitas", CategoryMergeRules.Blocker(source, target with { ExcludedFromRevenue = true })),
            ("provisão de alimentação", CategoryMergeRules.Blocker(source with { InFoodProvision = true }, target)),
        ];
        Assert.All(cases, c => Assert.Contains(c.Expected, c.Actual, StringComparison.Ordinal));
    }

    [Fact]
    public void Find_FollowsTheMerge_AlsoInAChain_AndAnAvailableCategoryWithTheNameWins()
    {
        var wellbeing = new MappableCategory(Guid.NewGuid(), "Bem-estar", CategoryType.Expense, true);
        var health = new MappableCategory(Guid.NewGuid(), "Saúde", CategoryType.Expense, false, MergedIntoId: wellbeing.Id);
        var pharmacy = new MappableCategory(Guid.NewGuid(), "Farmácia", CategoryType.Expense, false, MergedIntoId: health.Id);
        MappableCategory[] all = [pharmacy, health, wellbeing];

        Assert.Same(wellbeing, FinancialCategoryMatching.Find(all, "saude", CategoryType.Expense));
        Assert.Same(wellbeing, FinancialCategoryMatching.Find(all, "Farmácia", CategoryType.Expense));
        Assert.Null(FinancialCategoryMatching.Find(all, "Saúde", CategoryType.Income));
        Assert.Null(FinancialCategoryMatching.Find([health, wellbeing with { IsActive = false }], "Saúde", CategoryType.Expense));
        Assert.Null(FinancialCategoryMatching.Find([health with { MergedIntoId = null }, wellbeing], "Saúde", CategoryType.Expense));

        var other = new MappableCategory(Guid.NewGuid(), "Saúde", CategoryType.Expense, true, wellbeing.Id, "Bem-estar");
        Assert.Same(other, FinancialCategoryMatching.Find([.. all, other], "Saúde", CategoryType.Expense));
    }
}
