using Saldo360.Application.CreditCards;
using Saldo360.Application.CreditCards.Projection;

namespace Saldo360.Tests.CreditCards.Projection;

/// <summary>FINUX-41: limite utilizado e disponível numa só regra. O utilizado nunca é negativo e o disponível só passa do limite com crédito informado pelo banco.</summary>
[Trait("Category", "CORE")]
[Trait("Area", "Cards")]
public sealed class CardLimitTests
{
    private static readonly DateOnly Closing = new(2026, 10, 8);

    private static CardInfo Compute(CardInfo card, IReadOnlyList<CardInvoiceFact>? invoices = null, decimal unbilled = 0m, decimal known = 0m) =>
        CardProjectionEngine.Compute(new(card, CardProjectionEngineTests.StableBills(), invoices ?? [], [], [], known == 0m ? [] : [new(Guid.NewGuid(), known, null)])
            { UnbilledInstallments = unbilled }, CardProjectionEngineTests.Today).Card;

    private static CardInfo Card(string source, decimal? available = null, decimal limit = 10000m) =>
        CardProjectionEngineTests.Card() with { LimitSource = source, AvailableLimit = available, CreditLimit = limit };

    private static CardInvoiceFact Open(decimal composition, decimal paid = 0m) =>
        CardProjectionEngineTests.Closed(Closing.AddMonths(1), 0m, composition, paid) with { ClosedByBank = false, ConfirmedTotal = null };

    [Theory]
    [InlineData(800, 9200, "0.00")]
    [InlineData(10150, 0, "0.00")]     // crédito informado pelo banco: o disponível dele é preservado, o utilizado não fica negativo
    [InlineData(-50, 10050, "50.00")]  // acima do limite
    public void TheBankFigurePrevailsOverTheImportedInvoices(decimal available, decimal used, string over)
    {
        var card = Compute(Card(CardInfo.BankLimit, available), [CardProjectionEngineTests.Closed(Closing, 300m, 300m)]);

        Assert.Equal((available, used), (card.AvailableLimit, card.UsedLimit));
        Assert.Equal(over, FinancialCreditCardLimitDto.From(card).OverLimitAmount);
    }

    [Fact]
    public void WithoutTheBankFigureTheUnpaidInvoicesAndFutureInstallmentsAreCommitted()
    {
        var card = Compute(Card(CardInfo.CalculatedLimit), [CardProjectionEngineTests.Closed(Closing, 300m, 300m, 100m), Open(50m)], unbilled: 400m, known: 25m);

        Assert.Equal((675m, 9325m), (card.UsedLimit, card.AvailableLimit));
    }

    [Theory]
    [InlineData(1000, 600, 1000)] // o banco cobrou mais do que os itens importados e tudo foi pago
    [InlineData(300, 300, 450)]   // pagamento acima do total
    public void APaymentLargerThanTheImportedItemsNeverIncreasesTheAvailableLimit(decimal bankTotal, decimal composition, decimal paid)
    {
        var card = Compute(Card(CardInfo.CalculatedLimit), [CardProjectionEngineTests.Closed(Closing, bankTotal, composition, paid), Open(80m)]);

        Assert.Equal((80m, 9920m), (card.UsedLimit, card.AvailableLimit));
    }

    [Fact]
    public void MissingBaseIsUnavailableInsteadOfZero()
    {
        var never = Compute(Card(CardInfo.UnavailableLimit));
        var withoutLimit = Compute(Card(CardInfo.CalculatedLimit, limit: 0m), [Open(80m)]);

        Assert.Equal(((decimal?)null, (decimal?)null), (never.UsedLimit, never.AvailableLimit));
        Assert.Equal((80m, (decimal?)null), (withoutLimit.UsedLimit, withoutLimit.AvailableLimit));
    }
}
