using Saldo360.Application.CreditCards.Projection;
using Saldo360.Application.Pluggy;

namespace Saldo360.Tests.CreditCards.Projection;

/// <summary>
/// Fatura fechada que o banco já encerrou (produção, dez/2026, cartão Nubank PJ): (1) o que sobrou depois do pagamento é exatamente a soma dos estornos lançados entre o fechamento e o
/// vencimento, logo nada está vencido; (2) compras e parcelas com a data do fechamento que o banco deixou para a fatura seguinte não podem sumir: a fatura conciliada prova que não são dela.
/// Hoje = 29/10/2026; a última fatura fechou em 08/10 e vence em 15/10.
/// </summary>
[Trait("Category", "CORE")]
[Trait("Area", "Cards")]
public sealed class CardInvoiceSettlementEvidenceTests
{
    private static readonly DateOnly Closing = new(2026, 10, 8);

    private static CardFacts Facts(CardInvoiceFact invoice, IReadOnlyList<CardCreditFact>? credits = null, IReadOnlyList<PendingPurchaseFact>? pending = null, IReadOnlyList<InstallmentObservation>? installments = null) =>
        new(CardProjectionEngineTests.Card(), CardProjectionEngineTests.StableBills(), [invoice], pending ?? [], installments ?? [], []) { Credits = credits ?? [] };

    private static CardInvoiceProjection Invoice(CardFacts facts, string competence) => CardProjectionEngine.Compute(facts, CardProjectionEngineTests.Today).Invoices.Single(i => i.Competence == competence);

    private static CardCreditFact Credit(decimal amount, int day) => new(amount, new DateOnly(2026, 10, day));

    // ---- Estornos depois do fechamento ------------------------------------------------------------------------------------------

    [Fact]
    public void RefundsAfterTheClosingThatExplainTheWholeGapSettleTheInvoice()
    {
        // 1.686,65 pagos com 1.421,57: os 265,08 são quatro dos seis créditos do período, ao centavo.
        IReadOnlyList<CardCreditFact> credits = [Credit(54.36m, 10), Credit(56.04m, 10), Credit(54.36m, 10), Credit(56.56m, 10), Credit(3.64m, 10), Credit(99.80m, 10)];

        var invoice = Invoice(Facts(CardProjectionEngineTests.Closed(Closing, 1686.65m, 1686.65m, 1421.57m), credits), "2026-10");

        Assert.Equal((1686.65m, 1421.57m, 265.08m, 0m, InvoicePaymentState.Paid), (invoice.Obligation, invoice.Paid, invoice.Credited, invoice.Remaining, invoice.PaymentState));
    }

    [Fact]
    public void TheSettledInvoiceLeavesNothingToPayInTheSharedObligations()
    {
        var projection = CardProjectionEngine.Compute(Facts(CardProjectionEngineTests.Closed(Closing, 300m, 300m, 250m), [Credit(50m, 12)]), CardProjectionEngineTests.Today);

        var item = projection.Items.Single(i => i.Competence == "2026-10");
        Assert.Equal((300m, 250m, 0m), (item.Obligation, item.Paid, item.Remaining));
    }

    [Theory]
    [InlineData(250, 40, 12, 50)]  // não explica a diferença inteira: nada é abatido
    [InlineData(250, 60, 12, 50)]  // passa da diferença
    [InlineData(250, 50, 8, 50)]   // do próprio ciclo: já está no total do banco
    [InlineData(250, 50, 20, 50)]  // depois do vencimento: não reduziu o que era devido
    [InlineData(0, 300, 12, 300)]  // sem nenhum pagamento não há evidência de que o banco encerrou a fatura
    public void AGapWithoutExactEvidenceStaysOwed(int paid, int credit, int day, int remaining)
    {
        var invoice = Invoice(Facts(CardProjectionEngineTests.Closed(Closing, 300m, 300m, paid), [Credit(credit, day)]), "2026-10");

        Assert.Equal((0m, (decimal)remaining), (invoice.Credited, invoice.Remaining));
    }

    [Fact]
    public void ManyCreditsAreNotCombinedInSearchOfACoincidence()
    {
        var credits = Enumerable.Range(1, CardProjectionEngine.MaxCombinedCredits + 1).Select(i => Credit(i, 12)).ToList();

        Assert.Equal(6m, Invoice(Facts(CardProjectionEngineTests.Closed(Closing, 300m, 300m, 294m), credits), "2026-10").Remaining);
    }

    // ---- Itens que a fatura fechada comprovadamente não cobrou --------------------------------------------------------------------

    [Fact]
    public void AnItemLeftOutOfAReconciledInvoiceIsOwedInTheNextOne()
    {
        var facts = Facts(CardProjectionEngineTests.Closed(Closing, 230m, 230m, 230m), pending: [new PendingPurchaseFact("p", "Loja", 26.90m, Closing)],
            installments: [Installment(1, 4, new DateOnly(2026, 9, 20), true), Installment(2, 4, Closing, false)]);

        Assert.Equal(0, Invoice(facts, "2026-10").AbsorbedItems);
        var next = Invoice(facts, "2026-11");
        Assert.Equal((26.90m, 100m), (next.PendingKnown, next.KnownInstallments));
        Assert.Equal(100m, Invoice(facts, "2026-12").Estimated); // a parcela 3 segue a 2, um mês depois
    }

    [Theory]
    [InlineData("Incomplete", 230)] // o banco ainda não devolveu tudo o que compõe a fatura
    [InlineData("Reconciled", 200)] // a composição local não fecha com o total
    public void WithoutAFullyReconciledInvoiceTheItemStaysAbsorbed(string reconciliation, int composition)
    {
        var facts = Facts(CardProjectionEngineTests.Closed(Closing, 230m, composition, 230m, reconciliation), pending: [new PendingPurchaseFact("p", "Loja", 26.90m, Closing)]);

        Assert.Equal((1, 0m), (Invoice(facts, "2026-10").AbsorbedItems, Invoice(facts, "2026-11").PendingKnown));
    }

    [Fact]
    public void AnItemOlderThanTheLastInvoiceIsNotCarriedForwardForever()
    {
        var facts = Facts(CardProjectionEngineTests.Closed(Closing, 230m, 230m, 230m), pending: [new PendingPurchaseFact("p", "Loja", 26.90m, new DateOnly(2026, 9, 8))]);

        Assert.Equal(0m, Invoice(facts, "2026-11").PendingKnown);
    }

    private static InstallmentObservation Installment(int number, int total, DateOnly date, bool billed) =>
        new($"s{number}", $"SOFA {number:00}/{total:00}", 100m, number, total, date, billed, billed ? Closing : null, billed ? Closing.AddDays(7) : null);
}
