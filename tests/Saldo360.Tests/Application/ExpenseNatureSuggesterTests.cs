using Saldo360.Application.Budgets;
using Saldo360.Application.Classification;
using Saldo360.Domain.Categories;

namespace Saldo360.Tests.Application;

/// <summary>FINUX-62: quando o histórico sustenta (ou não) a sugestão de tipo da despesa.</summary>
[Trait("Category", "CORE")]
[Trait("Area", "Budgets")]
public sealed class ExpenseNatureSuggesterTests
{
    private static readonly Guid Account = Guid.NewGuid();
    private static readonly Guid Card = Guid.NewGuid();
    private static readonly DateOnly From = new(2026, 9, 1);
    private static readonly DateOnly To = new(2026, 9, 30);

    private static BudgetFact Bank(string description, int month, decimal amount = 100m, ExpenseNature nature = ExpenseNature.Undefined, int day = 10, Guid? account = null) =>
        new(BudgetFactOrigin.Transaction, Guid.NewGuid(), new(2026, month, day), amount, BudgetFactState.Realized, null, nature, description, AccountId: account ?? Account);

    private static BudgetFact Charge(string description, int month, decimal amount = 50m) =>
        new(BudgetFactOrigin.CardInstallment, Guid.NewGuid(), new(2026, month, 10), amount, BudgetFactState.CardLaunched, null, ExpenseNature.Undefined, description, CardId: Card, PurchaseId: Guid.NewGuid());

    private static IReadOnlyList<NatureSuggestion> Suggest(params BudgetFact[] facts) => ExpenseNatureSuggester.Suggest(facts, From, To);

    [Fact]
    public void ABillChargedOnceAMonthWithASimilarAmountIsSuggestedAsFixedWithItsEvidence()
    {
        var suggestion = Assert.Single(Suggest(Bank("Conta de energia 0712", 7, 90m), Bank("CONTA DE ENERGIA 0811", 8, 150m), Bank("Conta de Energia 0910", 9, 120m)));
        Assert.Equal((ExpenseNature.Fixed, NatureSuggestionBasis.MonthlyRepetition, 3, 3, 90m, 150m),
            (suggestion.Nature, suggestion.Basis, suggestion.Occurrences, suggestion.Months, suggestion.MinAmount, suggestion.MaxAmount));
        Assert.Equal(3, suggestion.Pending.Count);
        Assert.Single(Suggest(Charge("Assinatura Exemplo", 7), Charge("Assinatura Exemplo", 8), Charge("Assinatura Exemplo", 9)));
    }

    [Fact]
    public void WithoutEnoughEvidenceThereIsNoSuggestion()
    {
        Assert.Empty(Suggest(Bank("Conta de energia", 8), Bank("Conta de energia", 9))); // só dois meses
        Assert.Empty(Suggest(Bank("Boleto loja", 7, 10m), Bank("Boleto loja", 8, 300m), Bank("Boleto loja", 9, 40m))); // valores sem relação
        Assert.Empty(Suggest(Bank("Conta de energia", 5), Bank("Conta de energia", 6), Bank("Conta de energia", 7))); // deixou de ser cobrada e nada no período está sem tipo
        Assert.Empty(Suggest(Bank("Conta de energia", 7), Bank("Conta de energia", 8, account: Guid.NewGuid()), Bank("Conta de energia", 9))); // contas diferentes
        Assert.Empty(Suggest(Bank("Loja", 7), Bank("Loja", 7, day: 20), Bank("Loja", 8), Bank("Loja", 9))); // nem mensal nem frequente
    }

    [Theory]
    [InlineData("Juros limite da conta")]
    [InlineData("Pagamento de imposto IOF")]
    [InlineData("Pix QR-CODE")]
    [InlineData("Amazon BR")]
    public void ChargesMarketplacesAndAnonymousPixAreNeverSuggested(string description) =>
        Assert.Empty(Suggest(Bank(description, 7), Bank(description, 8), Bank(description, 9)));

    [Fact]
    public void InstallmentsAreNeverSuggestedBecauseTheyEnd() =>
        Assert.Empty(Suggest(Charge("Loja de móveis (1/10)", 7), Charge("Loja de móveis (2/10)", 8), Charge("Loja de móveis (3/10)", 9)));

    [Fact]
    public void SeveralPurchasesEveryMonthAreSuggestedAsVariable()
    {
        var facts = new[] { 7, 8, 9 }.SelectMany(month => new[] { 3, 12, 21 }.Select(day => Bank("Mercado Exemplo", month, day * 2m, day: day))).ToArray();
        var suggestion = Assert.Single(Suggest(facts));
        Assert.Equal((ExpenseNature.Variable, NatureSuggestionBasis.FrequentPurchases, 9, 3), (suggestion.Nature, suggestion.Basis, suggestion.Occurrences, suggestion.Months));
    }

    [Fact]
    public void ThePersonsOwnChoicesWinOverRepetitionAndDivergentChoicesSuggestNothing()
    {
        var suggestion = Assert.Single(Suggest(Bank("Academia", 7, nature: ExpenseNature.Variable), Bank("Academia", 8), Bank("Academia", 9)));
        Assert.Equal((ExpenseNature.Variable, NatureSuggestionBasis.ConfirmedHistory, 1, 2), (suggestion.Nature, suggestion.Basis, suggestion.Occurrences, suggestion.Pending.Count));
        Assert.Empty(Suggest(Bank("Academia", 7, nature: ExpenseNature.Variable), Bank("Academia", 8, nature: ExpenseNature.Fixed), Bank("Academia", 9)));
    }
}
