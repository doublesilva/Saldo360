using Saldo360.Application.Classification;
using Saldo360.Application.Pluggy;
using Saldo360.Domain.Pluggy;

namespace Saldo360.Tests.Application;

/// <summary>Issue #13: aprender a categoria pela descrição quando o banco não informa o estabelecimento, sem inferir a finalidade de marketplace, Pix, boleto ou crédito.</summary>
[Trait("Category", "CORE")]
[Trait("Area", "Pluggy")]
public sealed class CategoryLearningTests
{
    private static readonly Guid Account = Guid.NewGuid();
    private static readonly Guid Market = Guid.NewGuid();
    private static readonly Guid Other = Guid.NewGuid();

    private static PluggyCategorizationCandidate Entry(string description = "Compra débito LOJA AZUL", string operation = "CARTAO", Guid? chosen = null, string? method = null, Guid? account = null,
        bool card = false, bool income = false, string? external = "Shopping", bool fallback = false, Guid? learned = null, int? installments = null) =>
        new()
        {
            PostingId = Guid.NewGuid(), AccountLinkId = account ?? Account, Kind = card ? PluggyPostingKind.CardPurchase : PluggyPostingKind.BankMovement, IsIncome = income, Description = description,
            Amount = 10m, Date = new DateOnly(2026, 5, 1), ExternalCategory = external, OperationType = operation, CardId = card ? Account : null, TotalInstallments = installments,
            Source = chosen is null ? PluggyCategorySource.None : PluggyCategorySource.User, PostingCategoryId = chosen, CurrentCategoryId = chosen, CurrentIsFallback = fallback, MethodVersion = method,
            LearnedMerchantCategoryId = learned, NeedsReview = chosen is null,
        };

    private static IEnumerable<PluggyCategorizationCandidate> Choices(int count, Guid category, string? method = null) => Enumerable.Range(0, count).Select(_ => Entry(chosen: category, method: method));

    [Theory]
    [InlineData("Compra débito LOJA AZUL", "CARTAO", false)]
    [InlineData("Débito automático DA AGUAS 0819", "CONVENIO_ARRECADACAO", false)]
    [InlineData("LOJA AZUL 02/03", "PAGAMENTO", true)]
    public void StorePurchasesAndAgreementDebitsCanTeach(string description, string operation, bool card) =>
        Assert.NotNull(CategoryLearning.KeyOf(Entry(description, operation, card: card)));

    [Theory]
    [InlineData("AMAZON MARKETPLACE 04/12", "PAGAMENTO", true, "Shopping")]
    [InlineData("MERCADOLIVRE*VENDEDOR", "PAGAMENTO", true, "Shopping")]
    [InlineData("Pix enviado MARIA SOUZA", "PIX", false, "Transfer - PIX")]
    [InlineData("Pix enviado com cartão LOJA AZUL", "OUTROS", true, "Shopping")]
    [InlineData("Pagamento de boleto BANCO X", "BOLETO", false, "Shopping")]
    [InlineData("PARCELA GIRO 04/48", "OPERACAO_CREDITO", false, "Loans and financing")]
    [InlineData("TED JOAO", "TED", false, "Transfer - TED")]
    [InlineData("PGCONTA BANCO X", "OUTROS", false, null)]
    [InlineData("PGCONTA BANCO X 03/03", "OUTROS", true, null)]
    [InlineData("FATURA PAGA", "PAGAMENTO", true, "Credit card payment")]
    [InlineData("Compra no cartão", "PAGAMENTO", true, "Shopping")]
    [InlineData("Compra débito", "CARTAO", false, "Shopping")]
    [InlineData("Compra débito AB 01/07", "CARTAO", false, "Shopping")]
    public void MovementsWhoseTextDoesNotProveThePurposeNeverTeach(string description, string operation, bool card, string? external) =>
        Assert.Null(CategoryLearning.KeyOf(Entry(description, operation, card: card, external: external)));

    [Fact]
    public void AMarketplaceKnownOnlyByTheMerchantNameNeverTeaches() =>
        Assert.Null(CategoryLearning.KeyOf(new() { AccountLinkId = Account, Kind = PluggyPostingKind.CardPurchase, Description = "COMPRA ONLINE SP", OperationType = "PAGAMENTO", MerchantName = "Shopee" }));

    [Fact]
    public void TheIdentityIgnoresInstallmentsAccentsAndCaseButNotAccountDirectionOrOperation()
    {
        var key = CategoryLearning.KeyOf(Entry("Compra débito Loja Açaí 01/07"));
        Assert.Equal(key, CategoryLearning.KeyOf(Entry("COMPRA DEBITO LOJA  ACAI 19/06")));
        Assert.NotEqual(key, CategoryLearning.KeyOf(Entry("Compra débito Loja Açaí", account: Guid.NewGuid())));
        Assert.NotEqual(key, CategoryLearning.KeyOf(Entry("Compra débito Loja Açaí", "CONVENIO_ARRECADACAO")));
        Assert.NotEqual(key, CategoryLearning.KeyOf(Entry("Compra débito Loja Açaí 2")));
        Assert.Null(CategoryLearning.KeyOf(Entry("Compra débito Loja Açaí", income: true)));
    }

    [Fact]
    public void ThreeEqualChoicesBecomeAHabitAndFewerOnlySuggest()
    {
        var two = Choices(2, Market).ToList();
        Assert.Empty(CategoryLearning.Rules(two));
        Assert.Equal(Market, Assert.Single(CategoryLearning.Suggestions(two)).Value);

        var rule = Assert.Single(CategoryLearning.Rules(Choices(3, Market).ToList()));
        Assert.Equal((Market, false, true, 3, 3), (rule.CategoryId, rule.Taught, rule.Active, rule.Matching, rule.Total));
        Assert.Equal("Você escolheu esta categoria em 3 de 3 movimentos iguais nesta conta", rule.Reason);
    }

    [Theory]
    [InlineData(9, 1, true)]
    [InlineData(8, 1, false)] // 88,9%: abaixo do mínimo
    [InlineData(3, 1, false)]
    public void AHabitNeedsNinetyPercentOfEqualChoicesAndDividedOnesSuggestNothing(int same, int different, bool learns)
    {
        var choices = Choices(same, Market).Concat(Choices(different, Other)).ToList();
        Assert.Equal(learns, CategoryLearning.Rules(choices).Count == 1);
        Assert.Equal(learns, CategoryLearning.Suggestions(choices).Count == 1);
    }

    [Fact]
    public void TwoDivergentChoicesSuggestNothing() =>
        Assert.Empty(CategoryLearning.Suggestions([.. Choices(1, Market), .. Choices(1, Other)]));

    [Fact]
    public void TheFallbackCategoryAndAutomaticResultsNeverTeach()
    {
        var fallback = Enumerable.Range(0, 5).Select(_ => Entry(chosen: Other, fallback: true)).ToList();
        Assert.Empty(CategoryLearning.Rules(fallback));
        Assert.Empty(CategoryLearning.Suggestions(fallback));

        var automatic = Enumerable.Range(0, 5).Select(_ => new PluggyCategorizationCandidate
        {
            PostingId = Guid.NewGuid(), AccountLinkId = Account, Kind = PluggyPostingKind.BankMovement, Description = "Compra débito LOJA AZUL", OperationType = "CARTAO",
            Source = PluggyCategorySource.Rule, PostingCategoryId = Market, CurrentCategoryId = Market,
        }).ToList();
        Assert.Empty(CategoryLearning.Rules(automatic));
        Assert.Empty(CategoryLearning.Suggestions(automatic));
    }

    [Fact]
    public void InstallmentsOfOnePurchaseCountAsOneChoice()
    {
        var series = Enumerable.Range(1, 3).Select(n => Entry($"LOJA AZUL {n:00}/03", "PAGAMENTO", Market, card: true, installments: 3)).ToList();
        Assert.Empty(CategoryLearning.Rules(series));
        Assert.Equal(Market, Assert.Single(CategoryLearning.Suggestions(series)).Value);
    }

    [Fact]
    public void AnExplicitTeachingPrevailsOverTheHabitAndDisablingStopsBoth()
    {
        var taught = Choices(5, Market).Append(Entry(chosen: Other, method: PluggyPosting.MerchantLearningMethod)).ToList();
        var rule = Assert.Single(CategoryLearning.Rules(taught));
        Assert.Equal((Other, true, true), (rule.CategoryId, rule.Taught, rule.Active));

        var disabled = Choices(5, Market).Append(Entry(chosen: Market, method: PluggyPosting.LearningDisabledMethod)).ToList();
        Assert.Empty(CategoryLearning.Rules(disabled));
        Assert.Empty(CategoryLearning.Suggestions(disabled));
    }

    [Fact]
    public void ConflictingTeachingsStayListedButDecideNothing()
    {
        var rules = CategoryLearning.Rules([.. Choices(1, Market, PluggyPosting.MerchantLearningMethod), .. Choices(1, Other, PluggyPosting.MerchantLearningMethod)]);
        Assert.Equal(2, rules.Count);
        Assert.All(rules, rule => Assert.False(rule.Active));
    }

    [Fact]
    public void ReviewGroupsJoinTheSameStoreOfferTeachingFirstAndCarryTheSuggestion()
    {
        var previous = Entry(chosen: Market);
        var pending = new[]
        {
            Entry("Pix enviado MARIA", "PIX", external: "Transfer - PIX"), Entry("Pix enviado MARIA", "PIX", external: "Transfer - PIX"), Entry("Pix enviado MARIA", "PIX", external: "Transfer - PIX"),
            Entry("Compra débito LOJA AZUL 01/07"), Entry("Compra débito LOJA AZUL 19/06"),
        };
        var groups = ClassificationReviewService.GroupCategoryReview(pending, CategoryLearning.Suggestions([previous, .. pending]));
        Assert.Equal([(2, true, Market), (3, false, (Guid?)null)], groups.Select(g => (g.Count, g.CanLearnMerchant, g.SuggestedCategoryId)));
    }
}
