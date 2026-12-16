using Saldo360.Application.Classification;
using Saldo360.Application.Pluggy;
using Saldo360.Domain.Categories;
using Saldo360.Tests.Support;

namespace Saldo360.Tests.Classification;

/// <summary>
/// T09.3.1: serviço único de classificação financeira. Puro e sem rede: o fallback de IA é um substituto que registra o que seria enviado.
/// </summary>
[Trait("Category", "CORE")]
[Trait("Area", "Pluggy")]
public sealed class FinancialClassificationTests
{
    private static readonly DateOnly Day = new(2026, 10, 5);
    private static readonly MappableCategory Food = new(Guid.NewGuid(), "Alimentação", CategoryType.Expense, true);
    private static readonly MappableCategory Leisure = new(Guid.NewGuid(), "Lazer", CategoryType.Expense, true);
    private static readonly MappableCategory Salary = new(Guid.NewGuid(), "Salário", CategoryType.Income, true);
    private static readonly MappableCategory OtherIncome = new(Guid.NewGuid(), "Outras receitas", CategoryType.Income, true);

    private static FinancialClassificationInput Input(string key, string description = "MERCADO CENTRAL", FinancialMovementKind kind = FinancialMovementKind.Expense,
        string? external = null, string? operation = "CARTAO", Guid? manual = null, bool card = false) =>
        new(key, description, 10m, Day, kind, external, operation, "Pluggy", manual, card);

    private static (FinancialClassificationService Service, FakeFinancialClassificationModel Model) Create(Action<FinancialClassificationOptions>? configure = null, bool available = true)
    {
        var model = new FakeFinancialClassificationModel { Available = available };
        var options = new FinancialClassificationOptions { AiEnabled = true, RetryDelayMilliseconds = 0 };
        configure?.Invoke(options);
        return (new FinancialClassificationService(model, options), model);
    }

    // ---- 1. Manual e regras ----------------------------------------------------------------------------------------------

    [Fact]
    public void BankFeesAndYieldUseStructuredOperationsWithoutTreatingRedemptionAsIncome()
    {
        var (service, model) = Create();
        var fees = new MappableCategory(Guid.NewGuid(), "Tarifas e juros", CategoryType.Expense, true);
        var yield = new MappableCategory(Guid.NewGuid(), "Rendimentos", CategoryType.Income, true);
        var outcomes = service.ClassifyLocal([
            Input("fee", operation: "TARIFA_SERVIÇOS_AVULSOS"),
            Input("interest", operation: "ENCARGOS_JUROS_CHEQUE_ESPECIAL"),
            Input("yield", kind: FinancialMovementKind.Income, operation: "RENDIMENTO_APLIC_FINANCEIRA"),
            Input("redemption", kind: FinancialMovementKind.Income, operation: "RESGATE_APLIC_FINANCEIRA"),
            Input("wrong-direction", kind: FinancialMovementKind.Income, operation: "TARIFA_SERVICOS_AVULSOS"),
        ], [fees, yield]);
        Assert.Equal(new Guid?[] { fees.Id, fees.Id, yield.Id, null, null }, outcomes.Select(o => o.CategoryId));
        Assert.Equal(0, model.Calls);
    }

    private static IReadOnlyList<MappableCategory> StandardCategories() => Saldo360.Application.Categories.StandardDefaultCategoryCatalog.Instance.Categories
        .SelectMany(c =>
        {
            var parent = new MappableCategory(Guid.NewGuid(), c.Name, c.Type, true);
            return c.Subcategories.Select(s => new MappableCategory(Guid.NewGuid(), s, c.Type, true, parent.Id, parent.Name)).Prepend(parent);
        }).ToList();

    [Theory]
    [InlineData("Electricity", "BOLETO", "Pagamento de boleto DISTRIBUIDORA", false, "Contas da casa")]
    [InlineData("Water", "CONVENIO_ARRECADACAO", "Débito automático AGUAS 123", false, "Contas da casa")]
    [InlineData("Telecommunications", "CONVENIO_ARRECADACAO", "Débito automático TELEFONIA 123", false, "Internet e telefonia")]
    [InlineData("Bank fees", "PACOTE_TARIFA_SERVICOS", "TAR PLANO 07/26", false, "IOF e tarifas")]
    [InlineData(null, "TARIFA_SERVICOS_AVULSOS", "TAR CARTAO", false, "IOF e tarifas")]
    [InlineData("Bank fees", "OUTROS", "ENCARGOS PIX", true, "IOF e tarifas")]
    [InlineData("Interests charged", "OUTROS", "JUROS LIMITE DA CONTA", false, "Juros e multas")]
    [InlineData("Late payment and overdraft costs", "OUTROS", "JUROS DE MORA", true, "Juros e multas")]
    [InlineData(null, "ENCARGOS_JUROS_CHEQUE_ESPECIAL", "ENCARGOS", false, "Juros e multas")]
    [InlineData("Cinema, theater and concerts", "OUTROS", "Pix enviado com cartão CINEMA CENTRAL", false, "Passeios e viagens")]
    [InlineData("Leisure", "PAGAMENTO", "PARQUE DE JOGOS", true, "Passeios e viagens")]
    [InlineData("Accomodation", "CARTAO", "Compra débito HOTEL CENTRAL", false, "Passeios e viagens")]
    [InlineData("Clothing", "PAGAMENTO", "SAPATARIA CENTRAL 02/03", true, "Roupas e compras pessoais")]
    [InlineData("Clothing", "CARTAO", "Compra débito LOJA DE ROUPAS", false, "Roupas e compras pessoais")]
    public void EachExpenseFamilyGoesToItsStandardCategory(string? external, string operation, string description, bool card, string expected)
    {
        var categories = StandardCategories();
        var outcome = Assert.Single(Create().Service.ClassifyLocal([Input("x", description, external: external, operation: operation, card: card)], categories));
        Assert.Equal(expected, categories.SingleOrDefault(c => c.Id == outcome.CategoryId)?.Name);
        Assert.False(outcome.NeedsReview);
    }

    [Theory]
    [InlineData("Telecommunications", "PIX", "Pix enviado ASSOCIACAO", false)] // mensalidade que o banco chama de telefonia
    [InlineData("Telecommunications", "BOLETO", "Pagamento de boleto ASSOCIACAO", false)]
    [InlineData("Clothing", "PAGAMENTO", "MERCADOLIVRE*MERCADOL 02/03", true)]
    [InlineData("Clothing", "PAGAMENTO", "MERCADO*MERCADOLIVRE 01/02", true)]
    [InlineData("Clothing", "PAGAMENTO", "SHOPEE *LOJA", true)]
    [InlineData("Clothing", "PIX", "Pix enviado CONFECCAO", false)]
    [InlineData("Clothing", "OUTROS", "Pix enviado com cartão CONFECCAO", false)]
    [InlineData("Leisure", "PIX", "Pix enviado PESSOA", false)]
    [InlineData("Shopping", "CARTAO", "Compra débito LOJA CENTRAL", false)]
    [InlineData("Shopping", "OPERACAO_CREDITO", "PARCELA GIRO 1", false)] // empréstimo não é compra: a categoria é decisão do usuário
    [InlineData("Transfer - PIX", "PIX", "Pix enviado PESSOA", false)]
    [InlineData("Transfer - TED", "TED", "TED PESSOA", false)]
    [InlineData("Transfer - Bank Slip", "BOLETO", "Pagamento de boleto BANCO", false)]
    public void MovementsWithoutSecondEvidenceStayInReview(string external, string operation, string description, bool card)
    {
        // Como no orçamento: a categorização transforma a proposta de categoria nova em revisão e nunca cria nada.
        var outcome = Assert.Single(Create().Service.ClassifyLocal([Input("x", description, external: external, operation: operation, card: card)], StandardCategories()));
        Assert.Null(outcome.CategoryId);
        Assert.True(outcome.NeedsReview || outcome.ProposedName is not null);
    }

    [Fact]
    public void StandardCategoryRulesRespectDirectionInactiveCategoriesAndOlderNames()
    {
        var service = Create().Service;
        var standard = StandardCategories();
        FinancialClassificationInput Phone(FinancialMovementKind kind = FinancialMovementKind.Expense) =>
            Input("phone", "Débito automático TELEFONIA", kind, "Telecommunications", "CONVENIO_ARRECADACAO");
        Assert.Null(service.ClassifyLocal([Phone(FinancialMovementKind.Income)], standard)[0].CategoryId);

        var inactive = standard.Select(c => c.Name == "Internet e telefonia" ? c with { IsActive = false } : c).ToList();
        Assert.Null(service.ClassifyLocal([Phone()], inactive)[0].CategoryId);

        // Quem já tem a categoria específica continua usando a sua.
        var own = new MappableCategory(Guid.NewGuid(), "Energia elétrica", CategoryType.Expense, true);
        Assert.Equal(own.Id, service.ClassifyLocal([Input("e", "BOLETO LUZ", external: "Electricity", operation: "BOLETO")], [.. standard, own])[0].CategoryId);
    }

    [Fact]
    public void RedemptionsAndCardCreditForPixGoToTheCategoryMarkedAsNotRevenueOnlyWhenTheChoiceIsUnambiguous()
    {
        var (service, model) = Create();
        var principalId = Guid.NewGuid();
        var principal = new MappableCategory(principalId, "Entradas que não são receita", CategoryType.Income, true, ExcludedFromRevenue: true);
        var resgate = new MappableCategory(Guid.NewGuid(), "Resgate de aplicação", CategoryType.Income, true, principalId, principal.Name, ExcludedFromRevenue: true);
        var pix = new MappableCategory(Guid.NewGuid(), "Crédito do cartão para Pix", CategoryType.Income, true, principalId, principal.Name, ExcludedFromRevenue: true);
        FinancialClassificationInput In(string key, string description, string? operation = "OUTROS", FinancialMovementKind kind = FinancialMovementKind.Income) =>
            Input(key, description, kind, operation: operation);
        var inputs = new[]
        {
            In("cdb", "Resgate RESGATE CDB Cofrinhos", "RESGATE_APLIC_FINANCEIRA"),
            In("pix", "Crédito liberado para Pix PERSON MULTI 3987"),
            In("salary", "Pix recebido EMPRESA LTDA"),
            In("expense", "Crédito liberado para Pix", kind: FinancialMovementKind.Expense),
        };

        var withSubs = service.ClassifyLocal(inputs, [Salary, principal, resgate, pix]);
        Assert.Equal(new Guid?[] { resgate.Id, pix.Id, null, null }, withSubs.Select(o => o.CategoryId));
        Assert.All(withSubs.Take(2), o => Assert.Equal(FinancialExternalCategoryCatalog.NonRevenueMethod, o.Method));

        // Só a principal marcada: as duas vão para ela. Nenhuma marcada: nada é adivinhado (o resgate continua sem categoria).
        Assert.Equal(new Guid?[] { principal.Id, principal.Id }, service.ClassifyLocal(inputs[..2], [Salary, principal]).Select(o => o.CategoryId));
        Assert.Equal(new Guid?[] { null, null }, service.ClassifyLocal(inputs[..2], [Salary, principal with { ExcludedFromRevenue = false }]).Select(o => o.CategoryId));
        // Duas principais marcadas sem subcategoria que combine: ambíguo, sem categoria.
        var other = new MappableCategory(Guid.NewGuid(), "Empréstimos recebidos", CategoryType.Income, true, ExcludedFromRevenue: true);
        Assert.Equal(new Guid?[] { null, null }, service.ClassifyLocal(inputs[..2], [principal, other]).Select(o => o.CategoryId));
        Assert.Equal(0, model.Calls);
    }

    [Fact]
    public void RestaurantMccIsAConservativeFallbackForCardPurchasesBeforeAi()
    {
        var (service, model) = Create();
        var restaurant = new MappableCategory(Guid.NewGuid(), "Restaurantes", CategoryType.Expense, true);
        var input = Input("card", description: "Compra", card: true) with { MerchantCategoryCode = "5812" };
        var outcomes = service.ClassifyLocal([input, input with { Key = "bank", IsCardPurchase = false },
            input with { Key = "unknown", MerchantCategoryCode = "9999" },
            input with { Key = "provider", ExternalCategory = "Groceries" }], [restaurant, Food]);
        Assert.Equal((restaurant.Id, FinancialExternalCategoryCatalog.CardMccMethod), (outcomes[0].CategoryId, outcomes[0].Method));
        Assert.All(outcomes.Skip(1).Take(2), outcome => Assert.True(outcome.NeedsReview && outcome.CategoryId is null));
        Assert.Equal(Food.Id, outcomes[3].CategoryId);
        Assert.Equal(0, model.Calls);
    }

    [Fact]
    public void ManualCategoryIsPreservedAndNeverReachesTheModelOrTheCatalog()
    {
        var (service, model) = Create();
        var manual = Guid.NewGuid();

        var outcome = service.ClassifyLocal([Input("a", external: "Groceries", manual: manual)], [Food]).Single();

        Assert.Equal((manual, FinancialClassificationSource.Manual), (outcome.CategoryId, outcome.Source));
        Assert.Equal(0, model.Calls);
    }

    [Theory]
    [InlineData("Credit card payment", "Pagamento de fatura")]
    [InlineData("Same person transfer", "Transferência entre contas do titular")]
    [InlineData("Transfer - Internal", "Transferência entre contas do titular")]
    public void NonConsumptionMovementsAreDecidedByRulesAndNeverCategorized(string external, string reasonStart)
    {
        var (service, _) = Create();

        var outcome = service.ClassifyLocal([Input("a", external: external)], [Food, Leisure]).Single();

        Assert.Equal(FinancialClassificationSource.Rule, outcome.Source);
        Assert.Null(outcome.CategoryId);
        Assert.Null(outcome.ProposedName);
        Assert.False(outcome.NeedsReview);
        Assert.StartsWith(reasonStart, outcome.Reason);
    }

    [Fact]
    public void ThirdPartyTransfersRefundsAndMislabeledCardPurchasesGoToManualReviewWithoutCategory()
    {
        var (service, _) = Create();

        var outcomes = service.ClassifyLocal([
            Input("pix", external: "Transfer - PIX", operation: "PIX"),
            Input("refund", external: "Shopping", operation: "ESTORNO"),
            Input("card-payment-as-purchase", external: "Credit card payment", card: true),
        ], [Food]);

        Assert.All(outcomes, o => { Assert.Equal(FinancialClassificationSource.Rule, o.Source); Assert.Null(o.CategoryId); Assert.True(o.NeedsReview); });
    }

    // ---- 2. Catálogo Pluggy ------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Groceries", "Alimentacao ")]
    [InlineData("groceries", "ALIMENTAÇÃO")]
    [InlineData("Supermarkets", "  alimentação  ")]
    public void PluggyCategoryReusesAnExistingCategoryDespiteCaseAccentsAndSpacing(string external, string existingName)
    {
        var (service, _) = Create();
        var existing = new MappableCategory(Guid.NewGuid(), existingName, CategoryType.Expense, true);

        var outcome = service.ClassifyLocal([Input("a", external: external)], [existing]).Single();

        Assert.Equal((existing.Id, FinancialClassificationSource.Pluggy, (string?)null), (outcome.CategoryId, outcome.Source, outcome.ProposedName));
    }

    [Fact]
    public void MissingCategoriesAreProposedOnlyForUnambiguousMappingsAndNeverDuplicatedByAccentOrInactivity()
    {
        var (service, _) = Create();
        var inactive = new MappableCategory(Guid.NewGuid(), "Alimentacao", CategoryType.Expense, false);

        var proposed = service.ClassifyLocal([Input("a", external: "Pharmacy"), Input("b", external: "Algo Totalmente Desconhecido")], [Food]);
        var withInactive = service.ClassifyLocal([Input("c", external: "Groceries")], [inactive]).Single();

        Assert.Equal(("Farmácia", CategoryType.Expense), (proposed[0].ProposedName, proposed[0].ProposedType));
        Assert.Null(proposed[1].ProposedName); // desconhecida: nada é inventado
        Assert.True(proposed[1].NeedsAi);
        Assert.Null(withInactive.ProposedName); // existe equivalente (inativa): não cria duplicada
        Assert.Null(withInactive.CategoryId); // e também não usa a inativa
    }

    [Fact]
    public void CategoryTypeIsRespected()
    {
        var (service, _) = Create();

        var income = service.ClassifyLocal([Input("a", kind: FinancialMovementKind.Income, external: "Proceeds interests and dividends"),
            Input("b", kind: FinancialMovementKind.Income, external: "Groceries")], [Food, Salary]);

        Assert.Equal(("Rendimentos", CategoryType.Income), (income[0].ProposedName, income[0].ProposedType));
        Assert.True(income[1].NeedsAi); // "Groceries" não existe como receita e a categoria de despesa nunca é usada
        Assert.Null(income[1].CategoryId);
    }

    // ---- 3. Sanitização ---------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("COMPRA 123.456.789-00 LOJA XYZ", "123.456.789-00")]
    [InlineData("LOJA 12.345.678/0001-90 CENTRO", "12.345.678/0001-90")]
    [InlineData("PAGAMENTO fulano@exemplo.com MERCADO", "fulano@exemplo.com")]
    [InlineData("MERCADO CENTRAL ****1234 SAO PAULO", "1234")]
    [InlineData("FARMACIA 11999998888 CENTRO", "11999998888")]
    [InlineData("LOJA 8f4b7c2e-1a3d-4e5f-9a6b-0c1d2e3f4a5b MATRIZ", "8f4b7c2e")]
    public void SensitiveIdentifiersAreRemovedFromTheTextSentToTheModel(string description, string forbidden)
    {
        var ok = FinancialDescriptionSanitizer.TrySanitize(description, "CARTAO", "Shopping", isCardPurchase: true, out var sanitized);

        Assert.True(ok);
        Assert.DoesNotContain(forbidden, sanitized);
        Assert.False(sanitized.Any(char.IsDigit) && sanitized.Contains("123456"));
    }

    [Theory]
    [InlineData("PIX ENVIADO JOAO DA SILVA", "PIX", "Transfer - PIX")]
    [InlineData("TED MARIA SOUZA", "TED", "Transfer - TED")]
    [InlineData("JOAO CARLOS PEREIRA", "OUTROS", null)]
    [InlineData("12345678", "OUTROS", null)]
    public void DescriptionsThatCannotBeAnonymizedAreNeverSent(string description, string operation, string? external)
    {
        Assert.False(FinancialDescriptionSanitizer.TrySanitize(description, operation, external, isCardPurchase: false, out var sanitized));
        Assert.Empty(sanitized);
    }

    // ---- 4. Fallback OpenAI ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OnlyUnresolvedItemsAreSentAndTheRequestCarriesNoIdsAmountsDatesOrPersonalData()
    {
        var (service, model) = Create();
        model.Responder = FakeFinancialClassificationModel.Always("Lazer");
        var input = Input("secret-internal-key", description: "CINEMA CENTER 123.456.789-00 contato@x.com", card: true);

        var result = await service.ClassifyWithAiAsync([input], [Food, Leisure], default);

        var request = Assert.Single(model.Requests);
        var text = string.Join('|', request.Items.Select(i => i.Text)) + string.Join('|', request.Categories.Select(c => c.Name));
        Assert.DoesNotContain("123.456.789-00", text);
        Assert.DoesNotContain("contato@x.com", text);
        Assert.DoesNotContain("secret-internal-key", text);
        Assert.All(request.Items, i => Assert.Equal(0, i.Index)); // índice temporário, não identificador interno
        Assert.Equal((Leisure.Id, FinancialClassificationSource.AI), (result.Outcomes.Single().CategoryId, result.Outcomes.Single().Source));
        Assert.Equal((1, 1, 100, 10), (result.Usage.Calls, result.Usage.Items, result.Usage.InputTokens, result.Usage.OutputTokens));
        Assert.True(result.Usage.EstimatedCostUsd > 0m);
    }

    [Fact]
    public async Task InvalidModelAnswersAreRejectedAndLeftForReview()
    {
        var (service, model) = Create();
        var inactive = new MappableCategory(Guid.NewGuid(), "Antiga", CategoryType.Expense, false);
        model.Responder = request => new FinancialModelResponse([
            new(0, 999, 0.99, false, "código inexistente"),
            new(1, request.Categories.First(c => c.Type == CategoryType.Income).Code, 0.99, false, "tipo errado"),
            new(2, request.Categories.First(c => c.Name == "Lazer").Code, 0.40, false, "pouca confiança"),
            new(3, request.Categories.First(c => c.Name == "Lazer").Code, 0.99, true, "ambígua"),
            new(4, null, 0.99, false, "sem categoria"),
            // índice 5 sem resposta
        ], 10, 5);
        var inputs = Enumerable.Range(0, 6).Select(i => Input($"k{i}", description: $"LOJA QUALQUER {(char)('A' + i)}")).ToList();

        var result = await service.ClassifyWithAiAsync(inputs, [Leisure, Salary, inactive], default);

        Assert.All(result.Outcomes, o => { Assert.Null(o.CategoryId); Assert.True(o.NeedsReview); Assert.Null(o.Source); });
        Assert.Equal(6, result.Outcomes.Count);
    }

    [Fact]
    public async Task AModelCannotCreateCategoriesOrUseInactiveOnes()
    {
        var (service, model) = Create();
        var inactive = new MappableCategory(Guid.NewGuid(), "Antiga", CategoryType.Expense, false);
        model.Responder = FakeFinancialClassificationModel.Always("Antiga");

        var result = await service.ClassifyWithAiAsync([Input("a")], [Leisure, inactive], default);

        Assert.DoesNotContain(model.Requests.Single().Categories, c => c.Name == "Antiga"); // inativa nem entra no menu
        Assert.Null(result.Outcomes.Single().CategoryId);
    }

    [Theory]
    [InlineData("ProviderAuthenticationFailed", false, 1)]
    [InlineData("ProviderRateLimited", true, 3)]
    [InlineData("ProviderTimeout", true, 3)]
    public async Task ProviderFailuresAreControlledAndRetriesAreBounded(string code, bool retryable, int expectedCalls)
    {
        var (service, model) = Create(o => o.MaxRetries = 2);
        model.Failure = new FinancialClassificationModelException(code, retryable);

        var result = await service.ClassifyWithAiAsync([Input("a"), Input("b", description: "OUTRA LOJA")], [Leisure], default);

        Assert.Equal(expectedCalls, model.Calls);
        Assert.All(result.Outcomes, o => { Assert.Equal(FinancialClassificationService.SkippedMethod, o.Method); Assert.Null(o.CategoryId); }); // não tentado: elegível depois
        Assert.Equal((code, "ProviderFailure"), (result.Usage.FailureCode, result.Usage.StoppedBecause));
    }

    [Fact]
    public async Task ARateLimitThatClearsOnRetryStillClassifies()
    {
        var (service, model) = Create(o => o.MaxRetries = 2);
        var attempts = 0;
        var inner = FakeFinancialClassificationModel.Always("Lazer");
        model.Responder = request => ++attempts < 2 ? throw new FinancialClassificationModelException("ProviderRateLimited", true) : inner(request);

        var result = await service.ClassifyWithAiAsync([Input("a")], [Leisure], default);

        Assert.Equal(2, model.Calls);
        Assert.Equal(Leisure.Id, result.Outcomes.Single().CategoryId);
    }

    [Fact]
    public async Task MissingCredentialOrDisabledAiMeansLocalOnlyWithoutAnyCall()
    {
        var (service, model) = Create(available: false);

        var result = await service.ClassifyWithAiAsync([Input("a")], [Leisure], default);

        Assert.Equal(0, model.Calls);
        Assert.Equal("AiUnavailable", result.Usage.StoppedBecause);
        Assert.Equal(FinancialClassificationService.SkippedMethod, result.Outcomes.Single().Method);
    }

    [Fact]
    public async Task RunLimitsOnItemsAndCostStopTheModelAndLeaveTheRestEligible()
    {
        var (service, model) = Create(o => { o.MaxItemsPerRun = 3; o.BatchSize = 2; });
        model.Responder = FakeFinancialClassificationModel.Always("Lazer");
        var inputs = Enumerable.Range(0, 5).Select(i => Input($"k{i}", description: $"CINEMA {(char)('A' + i)}", card: true)).ToList();

        var byItems = await service.ClassifyWithAiAsync(inputs, [Leisure], default);

        Assert.Equal(3, byItems.Outcomes.Count(o => o.CategoryId == Leisure.Id));
        Assert.Equal(2, byItems.Outcomes.Count(o => o.Method == FinancialClassificationService.SkippedMethod));
        Assert.Equal("MaxItemsPerRun", byItems.Usage.StoppedBecause);

        var (cheap, cheapModel) = Create(o => o.MaxEstimatedCostUsdPerRun = 0.0000001m);
        cheapModel.Responder = FakeFinancialClassificationModel.Always("Lazer");
        var byCost = await cheap.ClassifyWithAiAsync(inputs, [Leisure], default);
        Assert.Equal(0, cheapModel.Calls);
        Assert.Equal("MaxCostPerRun", byCost.Usage.StoppedBecause);
    }

    [Fact]
    public async Task EntriesWithoutAnyEligibleCategoryOfTheirTypeNeverReachTheModel()
    {
        var (service, model) = Create();

        var result = await service.ClassifyWithAiAsync([Input("a", kind: FinancialMovementKind.Income, description: "RECEBIMENTO LOJA X")], [Leisure], default);

        Assert.Equal(0, model.Calls);
        Assert.True(result.Outcomes.Single().NeedsReview);
    }

    // ---- 5. Sugestão de categoria nova (consultor financeiro): informativa, nunca cadastra ---------------------------------

    [Fact]
    public async Task WhenNoExistingCategoryFitsTheSuggestionIsOnlyReportedInTheReviewAndNothingIsProposedForCreation()
    {
        var (service, model) = Create();
        model.Responder = FakeFinancialClassificationModel.Suggest("Entretenimento");
        var inputs = new[] { Input("a", description: "CINEMA CENTRAL", card: true), Input("b", description: "TEATRO MUNICIPAL", card: true) };

        var result = await service.ClassifyWithAiAsync(inputs, [Food], default);

        Assert.All(result.Outcomes, o =>
        {
            Assert.Null(o.ProposedName);
            Assert.Null(o.ProposedType);
            Assert.Null(o.CategoryId);
            Assert.True(o.NeedsReview);
            Assert.Contains("Entretenimento", o.Reason);
            Assert.Contains("não cadastrada", o.Reason);
        });
        Assert.Contains("consultor financeiro", OpenAiFinancialClassificationModel.SystemPrompt);
    }

    [Fact]
    public async Task ASuggestionEquivalentToAnAvailableCategoryReusesItAndOneEquivalentToAnInactiveOneIsNeverSuggested()
    {
        var (service, model) = Create();
        var existing = new MappableCategory(Guid.NewGuid(), "Entretenimento", CategoryType.Expense, true);
        model.Responder = FakeFinancialClassificationModel.Suggest("  entretenimento ");

        var reused = await service.ClassifyWithAiAsync([Input("a", card: true)], [existing], default);
        var inactive = new MappableCategory(Guid.NewGuid(), "Entretenimento", CategoryType.Expense, false);
        var blocked = await service.ClassifyWithAiAsync([Input("b", card: true)], [inactive, Leisure], default);

        Assert.Equal((existing.Id, (string?)null), (reused.Outcomes.Single().CategoryId, reused.Outcomes.Single().ProposedName));
        Assert.Null(blocked.Outcomes.Single().ProposedName);
        Assert.Null(blocked.Outcomes.Single().CategoryId);
        Assert.True(blocked.Outcomes.Single().NeedsReview);
        Assert.DoesNotContain("não cadastrada", blocked.Outcomes.Single().Reason);
    }

    [Theory]
    [InlineData("Outros")]
    [InlineData("Diversos")]
    [InlineData("Loja 123")]
    [InlineData("joao@exemplo.com")]
    [InlineData("Categoria muito longa que nao deveria ser aceita como nome")]
    [InlineData("A")]
    [InlineData("")]
    public async Task UnsafeOrGenericSuggestedNamesAreRejected(string suggestion)
    {
        var (service, model) = Create();
        model.Responder = FakeFinancialClassificationModel.Suggest(suggestion);

        var result = await service.ClassifyWithAiAsync([Input("a", card: true)], [Leisure], default);

        Assert.Null(result.Outcomes.Single().ProposedName);
        Assert.True(result.Outcomes.Single().NeedsReview);
        Assert.DoesNotContain("não cadastrada", result.Outcomes.Single().Reason);
    }

    [Fact]
    public async Task SuggestionsRespectTheConfidenceTheModelReviewFlagAndTheOptionAndNeverCreateAnything()
    {
        var (service, model) = Create();
        model.Responder = request => new FinancialModelResponse([
            new(0, null, 0.95, false, "ok", "Viagens"),
            new(1, null, 0.40, false, "baixa confiança", "Esportes"),
            new(2, null, 0.95, true, "incerto", "Esportes"),
        ], 10, 5);
        var inputs = Enumerable.Range(0, 3).Select(i => Input($"k{i}", description: $"LOJA QUALQUER {(char)('A' + i)}")).ToList();

        var result = await service.ClassifyWithAiAsync(inputs, [Leisure], default);

        var byKey = result.Outcomes.ToDictionary(o => o.Key);
        Assert.All(result.Outcomes, o => { Assert.Null(o.ProposedName); Assert.Null(o.CategoryId); Assert.True(o.NeedsReview); });
        Assert.Contains("Viagens", byKey["k0"].Reason);
        Assert.DoesNotContain("Esportes", byKey["k1"].Reason); // confiança baixa
        Assert.DoesNotContain("Esportes", byKey["k2"].Reason); // o próprio modelo pediu revisão

        var (disabled, disabledModel) = Create(o => o.AllowCategorySuggestions = false);
        disabledModel.Responder = FakeFinancialClassificationModel.Suggest("Viagens");
        var off = (await disabled.ClassifyWithAiAsync([Input("a", card: true)], [Leisure], default)).Outcomes.Single();
        Assert.DoesNotContain("Viagens", off.Reason);
    }

    // ---- 6. Hierarquia (R02): principal + subcategoria ------------------------------------------------------------------------

    private static readonly MappableCategory Housing = new(Guid.NewGuid(), "Moradia", CategoryType.Expense, true);
    private static readonly MappableCategory Energy = new(Guid.NewGuid(), "Energia", CategoryType.Expense, true, Housing.Id, "Moradia", true);
    private static readonly MappableCategory Water = new(Guid.NewGuid(), "Água", CategoryType.Expense, true, Housing.Id, "Moradia", true);

    [Fact]
    public void TheLabelShowsTheMainAndTheSubcategoryAndAvailabilityNeedsBothActive()
    {
        var inactiveParent = Energy with { ParentIsActive = false };
        var inactiveSub = Energy with { IsActive = false };

        Assert.Equal("Moradia / Energia", Energy.Label);
        Assert.Equal("Moradia", Housing.Label);
        Assert.True(Energy.IsAvailable);
        Assert.False(inactiveParent.IsAvailable); // principal inativa: subcategoria indisponível para classificar algo novo
        Assert.False(inactiveSub.IsAvailable);
    }

    [Fact]
    public async Task TheAiMenuListsSubcategoriesAsMainSlashSubAndLeavesOutTheOnesWhoseMainIsInactive()
    {
        var (service, model) = Create();
        var hiddenSub = new MappableCategory(Guid.NewGuid(), "Escola", CategoryType.Expense, true, Guid.NewGuid(), "Educação", false);
        model.Responder = FakeFinancialClassificationModel.Always("Energia");

        var result = await service.ClassifyWithAiAsync([Input("a", description: "CIA DE ENERGIA", card: true)], [Housing, Energy, Water, hiddenSub, Salary], default);

        var menu = model.Requests.Single().Categories.Select(c => c.Name).ToList();
        Assert.Contains("Moradia / Energia", menu);
        Assert.Contains("Moradia / Água", menu);
        Assert.Contains("Moradia", menu);
        Assert.DoesNotContain("Educação / Escola", menu);
        Assert.Equal((Energy.Id, FinancialClassificationSource.AI), (result.Outcomes.Single().CategoryId, result.Outcomes.Single().Source));
    }

    [Fact]
    public async Task AnAiCodeOutsideTheMenuOrOfAnotherTypeIsRejectedAndNothingIsClassified()
    {
        var (service, model) = Create();
        model.Responder = request => new FinancialModelResponse(request.Items.Select(i => new FinancialModelDecision(i.Index, 99, 0.95, false, "Teste")).ToList(), 10, 5);
        var wrongType = await service.ClassifyWithAiAsync([Input("a", card: true)], [Housing, Energy], default);

        model.Responder = request => new FinancialModelResponse(request.Items.Select(i => new FinancialModelDecision(
            i.Index, request.Categories.First(c => c.Type == CategoryType.Income).Code, 0.95, false, "Teste")).ToList(), 10, 5);
        var incomeCode = await service.ClassifyWithAiAsync([Input("b", card: true)], [Housing, Energy, Salary], default);

        Assert.All(wrongType.Outcomes.Concat(incomeCode.Outcomes), o => { Assert.Null(o.CategoryId); Assert.True(o.NeedsReview); });
    }

    [Fact]
    public void ThePluggyCatalogFindsTheMainFirstAndRefusesToGuessBetweenHomonymousSubcategories()
    {
        var otherMain = new MappableCategory(Guid.NewGuid(), "Casa", CategoryType.Expense, true);
        var housingWater = Water;
        var houseWater = new MappableCategory(Guid.NewGuid(), "Água", CategoryType.Expense, true, otherMain.Id, "Casa", true);
        var mainWater = new MappableCategory(Guid.NewGuid(), "Água", CategoryType.Expense, true);

        Assert.Null(FinancialCategoryMatching.Find([Housing, otherMain, housingWater, houseWater], "agua", CategoryType.Expense)); // ambígua
        Assert.Equal(housingWater.Id, FinancialCategoryMatching.Find([Housing, housingWater], "Água", CategoryType.Expense)?.Id);
        Assert.Equal(mainWater.Id, FinancialCategoryMatching.Find([housingWater, mainWater, houseWater], "agua", CategoryType.Expense)?.Id); // a principal vence
        Assert.Null(FinancialCategoryMatching.Find([Housing, Energy with { ParentIsActive = false }], "Energia", CategoryType.Expense)); // principal inativa
    }
}
