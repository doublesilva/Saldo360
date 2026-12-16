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
    [InlineData("stale", true)]
    [InlineData("still-processing", false)]
    [InlineData("other-amount", false)]
    [InlineData("no-history", false)]
    public void AStaleDebitOfABillAlreadyPaidByAnotherMovementIsRecognized(string scenario, bool expected)
    {
        var debit = Debit(NuBoleto, scenario == "other-amount" ? 100m : 1421.57m, daysFromDue: 1);
        var today = debit.Date.AddDays(scenario == "still-processing" ? CardBillScheduleMatcher.DaysFromDue : CardBillScheduleMatcher.DaysFromDue + 1);
        var history = scenario == "no-history" ? [] : new List<CardBillPaymentHistory> { new(Nubank, Pf, NuBoleto) };

        Assert.Equal(expected, CardBillScheduleMatcher.AlreadyPaid([debit], [new PaidCardBill(Nubank, Due, 1421.57m)], history, today).Contains(debit.Id));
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
    public void TheMainBankDescriptionDecidesEvenWhenTheRawDescriptionCameCutOff()
    {
        // Produção, dez/2026: o débito de novembro veio com a descrição bruta cortada ("...Mult Bla"); o agendamento de dezembro, em maiúsculas e completo.
        var debit = new PendingBankDebit(Guid.NewGuid(), Pf, 7389.30m, Due, "Débito automático FATURA PERSON MULT BLACK Débito automático FATURA PERSON MULT BLACK",
            "Débito automático FATURA PERSON MULT BLACK");
        var invoice = new CardBillInvoice(0, Credicard, Pf, Due, 7389.30m, BankTotal: true);

        Assert.Single(CardBillScheduleMatcher.Match([debit], [invoice], [new(Credicard, Pf, "Débito automático Fatura Person Mult Black")]));
    }

    [Theory]
    [InlineData("7389.30", true)]
    [InlineData("7389.29", false)]
    [InlineData("738.93", false)]
    public void AnInvoiceWithTheBankTotalOnlyTakesTheScheduleOfTheExactAmountDue(string scheduled, bool matches)
    {
        var debit = Debit(NuBoleto, decimal.Parse(scheduled, System.Globalization.CultureInfo.InvariantCulture));
        var invoice = new CardBillInvoice(0, Nubank, Pf, Due, 7389.30m, BankTotal: true);

        Assert.Equal(matches, CardBillScheduleMatcher.Match([debit], [invoice], [new(Nubank, Pf, NuBoleto)]).Count == 1);
    }

    [Fact]
    public void TwoScheduledBoletosForOneInvoiceDecideNothing()
    {
        var invoice = new CardBillInvoice(0, Nubank, Pf, Due, 1738.71m);

        Assert.Empty(CardBillScheduleMatcher.Match([Debit(NuBoleto, 700m), Debit(NuBoleto, 721.57m, 1)], [invoice], [new(Nubank, Pf, NuBoleto)]));
    }
}
