using Saldo360.Application.Calendar;

namespace Saldo360.Tests.Application;

[Trait("Category", "CORE")]
[Trait("Area", "Planning")]
public sealed class CardBillScheduleMatcherTests
{
    private static readonly Guid Pf = Guid.NewGuid(), Pj = Guid.NewGuid(), Nubank = Guid.NewGuid(), Credicard = Guid.NewGuid(), Iti = Guid.NewGuid();
    private static readonly DateOnly Due = new(2026, 12, 12);
    private const string NuBoleto = "Pagamento de boleto NU PAGAMENTOS SA Pagamento de boleto NU PAGAMENTOS SA";

    private static PendingBankDebit Debit(string description, decimal amount = 1421.57m, int daysFromDue = 2, Guid? account = null) =>
        new(Guid.NewGuid(), account ?? Pf, amount, Due.AddDays(daysFromDue), description);

    [Fact]
    public void TheIssuersBoletoNearTheDueDatePaysTheEstimatedInvoiceOfTheCardItPaidBefore()
    {
        var debit = Debit(NuBoleto);
        var invoice = new CardBillInvoice(0, Nubank, Pf, Due, 1738.71m);

        var match = Assert.Single(CardBillScheduleMatcher.Match([debit], [invoice], [new(Nubank, Pf, "  pagamento de boleto NU  PAGAMENTOS SA Pagamento de boleto NU PAGAMENTOS SA")]));

        Assert.Equal((debit, invoice), (match.Debit, match.Invoice));
    }

    [Theory]
    [InlineData("no-history")]
    [InlineData("other-account")]
    [InlineData("too-far")]
    [InlineData("other-description")]
    public void WithoutAllTheEvidenceNothingIsPresumed(string scenario)
    {
        var history = scenario == "no-history" ? [] : new List<CardBillPaymentHistory> { new(Nubank, scenario == "other-account" ? Pj : Pf, NuBoleto) };
        var debit = Debit(scenario == "other-description" ? "Pagamento de boleto CONDOMINIO" : NuBoleto, daysFromDue: scenario == "too-far" ? CardBillScheduleMatcher.DaysFromDue + 1 : 2);

        Assert.Empty(CardBillScheduleMatcher.Match([debit], [new CardBillInvoice(0, Nubank, Pf, Due, 1738.71m)], history));
    }

    [Fact]
    public void TheSameBoletoUsedForTwoCardsWithNearbyDueDatesDecidesNothing()
    {
        const string itau = "Pagamento de boleto ITAU UNIBANCO HOLDING S.A";
        var invoices = new[] { new CardBillInvoice(0, Credicard, Pf, Due, 60.32m), new CardBillInvoice(1, Iti, Pf, Due.AddDays(1), 95m) };

        Assert.Empty(CardBillScheduleMatcher.Match([Debit(itau, 60m)], invoices, [new(Credicard, Pf, itau), new(Iti, Pf, itau)]));
    }

    [Fact]
    public void TwoScheduledBoletosForOneInvoiceDecideNothing()
    {
        var invoice = new CardBillInvoice(0, Nubank, Pf, Due, 1738.71m);

        Assert.Empty(CardBillScheduleMatcher.Match([Debit(NuBoleto, 700m), Debit(NuBoleto, 721.57m, 1)], [invoice], [new(Nubank, Pf, NuBoleto)]));
    }
}
