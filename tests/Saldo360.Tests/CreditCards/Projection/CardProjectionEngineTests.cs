using Saldo360.Application.CreditCards.Projection;
using Saldo360.Application.Pluggy;

namespace Saldo360.Tests.CreditCards.Projection;

/// <summary>T09.4: regras de obrigação do cartão, sem banco. Hoje = 29/10/2026; ciclo estável: fecha dia 8, vence dia 15.</summary>
[Trait("Category", "CORE")]
[Trait("Area", "Cards")]
public sealed class CardProjectionEngineTests
{
    internal static readonly DateOnly Today = new(2026, 10, 29);
    private static readonly Guid CardId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid PayerId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    internal static CardInfo Card(Guid? payer = null, string origin = "Pluggy", string status = "Active") =>
        new(CardId, "Cartão", "Banco", "1234", "PF", origin, 8, 15, 10000m, 9000m, "Bank", payer ?? PayerId, "Itaú PF", "PF", true, status, null);

    internal static IReadOnlyList<PluggyBillFact> StableBills() =>
        Enumerable.Range(0, 6).Select(i => new DateOnly(2026, 10, 8).AddMonths(-i))
            .Select(closing => new PluggyBillFact($"b{closing:yyyyMM}", closing, closing.AddDays(7), 100m, "BRL")).ToList();

    internal static CardInvoiceFact Closed(DateOnly closing, decimal bankTotal, decimal composition, decimal paid = 0m, string reconciliation = "Reconciled") =>
        new(Guid.NewGuid(), closing.AddMonths(-1).AddDays(1), closing, closing.AddDays(7), closing.AddDays(7).ToString("yyyy-MM"), true, bankTotal, "Pluggy", composition, paid,
            reconciliation, null, null);

    private static CardFacts Facts(IReadOnlyList<CardInvoiceFact>? invoices = null, IReadOnlyList<PendingPurchaseFact>? pending = null,
        IReadOnlyList<InstallmentObservation>? installments = null, IReadOnlyList<PluggyBillFact>? bills = null, CardInfo? card = null,
        IReadOnlyList<KnownImportedFact>? known = null, IReadOnlyList<RecurringChargeFact>? recurring = null) =>
        new(card ?? Card(), bills ?? StableBills(), invoices ?? [], pending ?? [], installments ?? [], known ?? [], recurring ?? []);

    private static CardInvoiceProjection ByCompetence(CardProjection projection, string competence) => projection.Invoices.Single(i => i.Competence == competence);

    // ---- 1, 4, 5: fatura fechada pelo banco ------------------------------------------------------------------------------

    [Fact]
    public void AClosedInvoiceUsesTheBankTotalAndNeverAddsItsComponentsAgain()
    {
        var october = new DateOnly(2026, 10, 8);
        // Composição local (200) + um item pendente datado dentro do ciclo já fechado: o total do banco (230) já os absorveu.
        var facts = Facts([Closed(october, 230m, 200m)], [new PendingPurchaseFact("p", "Loja", 35m, new DateOnly(2026, 10, 5))]);

        var invoice = ByCompetence(CardProjectionEngine.Compute(facts, Today), "2026-10");

        Assert.Equal((InvoicePhase.Closed, ObligationBasis.BankTotal, false), (invoice.Phase, invoice.Basis, invoice.Provisional));
        Assert.Equal((230m, 230m, 230m), (invoice.BankTotal, invoice.Obligation, invoice.Remaining));
        Assert.Equal(1, invoice.AbsorbedItems);
        Assert.Equal(30m, invoice.Difference); // diferença de conciliação: aparece, nunca é compensada
    }

    [Fact]
    public void ADivergentClosedInvoiceKeepsTheBankTotalAsTheConfirmedObligation()
    {
        var facts = Facts([Closed(new DateOnly(2026, 10, 8), 1000m, 600m, reconciliation: "Divergent")]);

        var invoice = ByCompetence(CardProjectionEngine.Compute(facts, Today), "2026-10");

        Assert.Equal((1000m, "Divergent", 400m), (invoice.Obligation, invoice.Reconciliation, invoice.Difference));
        Assert.Equal(InvoicePhase.Closed, invoice.Phase);
    }

    [Fact]
    public void CreditsAndChargesInsideAClosedInvoiceAreNotDeductedOrAddedAgain()
    {
        // Composição já inclui encargos (+30) e estorno (-40): 230 + 30 - 40 = 220. O banco informa 220 e é isso que se deve.
        var facts = Facts([Closed(new DateOnly(2026, 10, 8), 220m, 220m)]);

        var invoice = ByCompetence(CardProjectionEngine.Compute(facts, Today), "2026-10");

        Assert.Equal((220m, 220m, 0m), (invoice.Obligation, invoice.Composition, invoice.Difference));
    }

    // ---- 6, 7, 8: pagamentos -------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0, InvoicePaymentState.Unpaid, 230)]
    [InlineData(100, InvoicePaymentState.Partial, 130)]
    [InlineData(230, InvoicePaymentState.Paid, 0)]
    [InlineData(260, InvoicePaymentState.Overpaid, 0)]
    public void PaymentsReduceTheRemainingAmountOnceAndTheStateNamesTheOutcome(int paid, InvoicePaymentState state, int remaining)
    {
        var facts = Facts([Closed(new DateOnly(2026, 10, 8), 230m, 230m, paid)]);

        var invoice = ByCompetence(CardProjectionEngine.Compute(facts, Today), "2026-10");

        Assert.Equal((state, (decimal)remaining), (invoice.PaymentState, invoice.Remaining));
        Assert.Equal(230m, invoice.Obligation); // o pagamento nunca altera a obrigação (nem vira consumo)
    }

    // ---- 2: fatura aberta ----------------------------------------------------------------------------------------------------

    [Fact]
    public void TheOpenInvoiceIsProjectedFromWhatIsKnownAndFlaggedAsProvisional()
    {
        var facts = Facts([Closed(new DateOnly(2026, 10, 8), 230m, 230m)],
            [new PendingPurchaseFact("a", "Mercado", 40.10m, new DateOnly(2026, 10, 20)), new PendingPurchaseFact("b", "Padaria", 0.20m, new DateOnly(2026, 10, 25))]);

        var open = ByCompetence(CardProjectionEngine.Compute(facts, Today), "2026-11");

        Assert.Equal((InvoicePhase.Open, ObligationBasis.ProjectedOpen, true), (open.Phase, open.Basis, open.Provisional));
        Assert.Equal(40.30m, open.Obligation); // decimal exato: 40.10 + 0.20
        Assert.Null(open.BankTotal);
        Assert.Equal(new DateOnly(2026, 11, 15), open.Due);
    }

    [Fact]
    public void ACardWithNothingPendingStillHasACurrentEmptyInvoice()
    {
        var projection = CardProjectionEngine.Compute(Facts([Closed(new DateOnly(2026, 10, 8), 100m, 100m)]), Today);

        var open = ByCompetence(projection, "2026-11");

        Assert.Equal((InvoicePhase.Open, 0m), (open.Phase, open.Obligation));
        Assert.DoesNotContain(projection.Items, item => item.Competence == "2026-11"); // sem valor nem pagamento não vira obrigação
    }

    // ---- 3: fatura futura ----------------------------------------------------------------------------------------------------

    [Fact]
    public void AFutureInvoiceCarriesOnlyKnownAndEstimatedInstallments()
    {
        var facts = Facts([Closed(new DateOnly(2026, 10, 8), 230m, 230m)], installments:
        [
            Obs("a", "Geladeira 05/10", 100m, 5, 10, new DateOnly(2026, 10, 5), inInvoice: true, bill: new DateOnly(2026, 10, 8)),
            Obs("b", "Geladeira 06/10", 100m, 6, 10, new DateOnly(2026, 11, 5), inInvoice: false),
            Obs("c", "Geladeira 07/10", 100m, 7, 10, new DateOnly(2026, 12, 5), inInvoice: false),
        ]);

        var projection = CardProjectionEngine.Compute(facts, Today);

        Assert.Equal((InvoicePhase.Open, 100m, 100m), (ByCompetence(projection, "2026-11").Phase, ByCompetence(projection, "2026-11").KnownInstallments, ByCompetence(projection, "2026-11").Obligation));
        var december = ByCompetence(projection, "2026-12");
        Assert.Equal((InvoicePhase.Future, ObligationBasis.ProjectedFuture, 100m), (december.Phase, december.Basis, december.KnownInstallments));
        // 08..10 faltam: estimadas só porque há duas parcelas com periodicidade mensal provada
        Assert.Equal(3, projection.Chains.Single().Estimated);
        Assert.Equal(100m, ByCompetence(projection, "2027-01").Estimated);
    }

    [Fact]
    public void ADetectedRecurringChargeProjectsAsEstimatedAndNeverChangesAClosedInvoice()
    {
        var recurrence = Guid.NewGuid();
        var facts = Facts([Closed(new DateOnly(2026, 10, 8), 230m, 230m)], recurring:
        [
            new RecurringChargeFact(recurrence, "Streaming", 49.90m, new DateOnly(2026, 10, 2), false),
            new RecurringChargeFact(recurrence, "Streaming", 49.90m, new DateOnly(2026, 11, 2), false)
        ]);

        var projection = CardProjectionEngine.Compute(facts, Today);

        Assert.Equal(230m, ByCompetence(projection, "2026-10").Obligation);
        var november = ByCompetence(projection, "2026-11");
        Assert.Equal((49.90m, 49.90m), (november.Estimated, november.Obligation));
    }

    // ---- T13.2: ocorrências individuais (leitura) -------------------------------------------------------------------------------

    [Fact]
    public void EachProjectedComponentIsExposedOnceAndTheOccurrencesAddUpToTheInvoiceComponents()
    {
        var recurrence = Guid.NewGuid();
        var facts = Facts([Closed(new DateOnly(2026, 10, 8), 230m, 230m)], installments:
        [
            Obs("a", "Geladeira 05/10", 100m, 5, 10, new DateOnly(2026, 10, 5), inInvoice: true, bill: new DateOnly(2026, 10, 8)),
            Obs("b", "Geladeira 06/10", 100m, 6, 10, new DateOnly(2026, 11, 5), inInvoice: false),
            Obs("c", "Geladeira 07/10", 100m, 7, 10, new DateOnly(2026, 12, 5), inInvoice: false),
        ], recurring: [new RecurringChargeFact(recurrence, "Streaming", 49.90m, new DateOnly(2026, 11, 2), false)]);

        var projection = CardProjectionEngine.Compute(facts, Today);
        var occurrences = projection.Occurrences!;

        // Nada da fatura de outubro (fechada pelo banco) nem a parcela já faturada vira ocorrência; as chaves são únicas.
        Assert.DoesNotContain(occurrences, o => o.Competence == "2026-10");
        Assert.Equal(occurrences.Count, occurrences.Select(o => o.Key).Distinct().Count());
        Assert.Equal(["KnownInstallment", "KnownInstallment", "Recurring"], occurrences.Where(o => o.Competence is "2026-11" or "2026-12").Select(o => o.Kind).Order(StringComparer.Ordinal));
        // Para cada fatura, as ocorrências somam exatamente os componentes que o motor já agregava.
        foreach (var invoice in projection.Invoices)
            Assert.Equal(invoice.PendingKnown + invoice.KnownInstallments + invoice.Estimated, occurrences.Where(o => o.Competence == invoice.Competence).Sum(o => o.Amount));
        var estimated = occurrences.Where(o => o.Kind == "EstimatedInstallment").ToList();
        Assert.Equal([8, 9, 10], estimated.Select(o => o.Number!.Value).Order());
        Assert.All(estimated, o => Assert.Equal((10, "Estimated"), (o.Total!.Value, o.Quality)));
    }

    // ---- 14: idempotência e 21: precisão ------------------------------------------------------------------------------------

    [Fact]
    public void ComputingTwiceFromTheSameFactsGivesTheSameResult()
    {
        var facts = Facts([Closed(new DateOnly(2026, 10, 8), 230m, 230m, 30m)], [new PendingPurchaseFact("a", "x", 10m, new DateOnly(2026, 10, 20))], installments:
        [
            Obs("a", "Sofa 02/04", 50m, 2, 4, new DateOnly(2026, 11, 5), inInvoice: false),
            Obs("b", "Sofa 01/04", 50m, 1, 4, new DateOnly(2026, 10, 5), inInvoice: true, bill: new DateOnly(2026, 10, 8)),
        ]);

        var first = CardProjectionEngine.Compute(facts, Today);
        var second = CardProjectionEngine.Compute(facts, Today);

        Assert.Equal(first.Invoices.Select(i => (i.Competence, i.Obligation, i.Remaining, i.Estimated)), second.Invoices.Select(i => (i.Competence, i.Obligation, i.Remaining, i.Estimated)));
        Assert.Equal(first.Items.Select(i => (i.DueDate, i.Remaining)), second.Items.Select(i => (i.DueDate, i.Remaining)));
    }

    [Fact]
    public void AmountsAreAddedAsExactDecimalsWithNoFloatingPointDrift()
    {
        var pending = Enumerable.Range(0, 10).Select(i => new PendingPurchaseFact($"p{i}", "Item", 0.1m, new DateOnly(2026, 10, 20))).ToList();

        var open = ByCompetence(CardProjectionEngine.Compute(Facts(pending: pending), Today), "2026-11");

        Assert.Equal(1.0m, open.Obligation);
    }

    // ---- 15, 16: pagadora; 22: cobertura incompleta ------------------------------------------------------------------------

    [Fact]
    public void EveryObligationIsAttributedToTheConfiguredPayerAndNeverCreatesATransfer()
    {
        var pj = Guid.NewGuid();
        var facts = Facts([Closed(new DateOnly(2026, 10, 8), 500m, 500m)], card: Card(pj) with { Scope = "PJ", PayerScope = "PF" });

        var projection = CardProjectionEngine.Compute(facts, Today);

        Assert.All(projection.Items, item => Assert.Equal(pj, item.PayerAccountId));
        Assert.Equal("PJ", projection.Card.Scope); // o cartão continua PJ mesmo com pagadora PF
        Assert.DoesNotContain(CardCoverageReasons.MissingPayerAccount, projection.Coverage.Reasons);
    }

    [Fact]
    public void ACardWithoutPayerOrBankHistoryReportsIncompleteCoverageInsteadOfHidingTheData()
    {
        var card = Card() with { PayerAccountId = null };
        var facts = Facts(bills: [], card: card, pending: [new PendingPurchaseFact("a", "x", 10m, new DateOnly(2026, 10, 20))]);

        var projection = CardProjectionEngine.Compute(facts, Today);

        Assert.False(projection.Coverage.Complete);
        Assert.Contains(CardCoverageReasons.MissingPayerAccount, projection.Coverage.Reasons);
        Assert.Contains(CardCoverageReasons.NoBankHistory, projection.Coverage.Reasons);
        Assert.Equal(CardCycleSchedule.Configured, projection.Schedule.Source);
        Assert.Equal(10m, ByCompetence(projection, "2026-11").Obligation); // o valor conhecido continua visível
        Assert.Contains(CardCoverageReasons.WeakSchedule, ByCompetence(projection, "2026-11").Flags);
    }

    /// <summary>FINUX-07: o que está incerto na fatura aberta não torna parcial o mês que o banco já fechou.</summary>
    [Fact]
    public void AClosedMonthIsCompleteEvenWhenTheNextInvoiceIsStillUncertain()
    {
        var bills = StableBills().Take(1).ToList(); // um só fechamento: ciclo deduzido, sem histórico consistente
        var facts = Facts([Closed(new DateOnly(2026, 10, 8), 230m, 230m, paid: 230m)], [new PendingPurchaseFact("a", "x", 10m, new DateOnly(2026, 10, 20))], bills: bills, card: Card(status: "Attention"));

        var projection = CardProjectionEngine.Compute(facts, Today);

        Assert.Equal([CardCoverageReasons.SyncAttention, CardCoverageReasons.WeakSchedule], projection.Coverage.Reasons.Order(StringComparer.Ordinal)); // o cartão inteiro
        Assert.True(projection.CoverageIn("2026-10", Today).Complete);
        Assert.Equal([CardCoverageReasons.SyncAttention, CardCoverageReasons.WeakSchedule], projection.CoverageIn("2026-11", Today).Reasons);
    }

    [Fact]
    public void AnEarlierInvoiceStillOwedOnlyAffectsTheCashOfTheFollowingMonth()
    {
        // Outubro fechou e o banco não informou a fatura: ela segue devida e pesa no caixa de novembro, mas não no consumo de novembro.
        var facts = Facts(pending: [new PendingPurchaseFact("a", "x", 70m, new DateOnly(2026, 10, 3))], bills: StableBills().Skip(1).ToList());

        var projection = CardProjectionEngine.Compute(facts, Today);

        Assert.Equal([CardCoverageReasons.AwaitingBankBill], projection.CoverageIn("2026-10", Today).Reasons);
        Assert.True(projection.CoverageIn("2026-11", Today).Complete);
        Assert.Equal([CardCoverageReasons.AwaitingBankBill], projection.CoverageIn("2026-11", Today, includeEarlierOpen: true).Reasons);
    }

    [Fact]
    public void AnObligationWithoutDueDateAffectsOnlyTheMonthsThatCanStillChange()
    {
        var projection = CardProjectionEngine.Compute(Facts(known: [new KnownImportedFact(Guid.NewGuid(), 10m, null)]), Today);

        Assert.True(projection.CoverageIn("2026-09", Today).Complete);
        Assert.Equal([CardCoverageReasons.KnownWithoutDueDate], projection.CoverageIn("2026-11", Today).Reasons);
    }

    [Fact]
    public void AnOpenCycleWhoseClosingPassedWithoutABankBillAwaitsTheBankInsteadOfBeingTreatedAsClosed()
    {
        // Passou do fechamento de 08/10 e o banco não informou a fatura: segue aberta, sinalizada, nunca "fechada" por data.
        var facts = Facts(pending: [new PendingPurchaseFact("a", "x", 70m, new DateOnly(2026, 10, 3))], bills: StableBills().Skip(1).ToList());

        var invoice = ByCompetence(CardProjectionEngine.Compute(facts, Today), "2026-10");

        Assert.Equal((InvoicePhase.Open, true, 70m), (invoice.Phase, invoice.AwaitingBankBill, invoice.Obligation));
        Assert.Contains(CardCoverageReasons.AwaitingBankBill, invoice.Flags);
    }

    [Fact]
    public void KnownImportedObligationsWithoutInvoiceAreKeptAsObligationsWithTheirOwnDueDate()
    {
        var facts = Facts(known: [new KnownImportedFact(Guid.NewGuid(), 75m, new DateOnly(2026, 12, 20)), new KnownImportedFact(Guid.NewGuid(), 10m, null)]);

        var projection = CardProjectionEngine.Compute(facts, Today);

        Assert.Equal(2, projection.Items.Count(i => i.Kind == ObligationKind.KnownImported));
        Assert.Contains(CardCoverageReasons.KnownWithoutDueDate, projection.Coverage.Reasons);
    }

    [Fact]
    public void ProjectedInstallmentsInheritTheSeriesCategoryWithoutPersistingAnythingPerOccurrence()
    {
        var category = Guid.NewGuid();
        var facts = Facts(installments:
        [
            Obs("b", "Geladeira 06/10", 100m, 6, 10, new DateOnly(2026, 11, 5), inInvoice: false),
            Obs("c", "Geladeira 07/10", 100m, 7, 10, new DateOnly(2026, 12, 5), inInvoice: false),
        ]) with { SeriesCategories = new Dictionary<string, Guid> { ["geladeira|10"] = category } };

        var occurrences = CardProjectionEngine.Compute(facts, Today).Occurrences!;

        Assert.NotEmpty(occurrences);
        Assert.All(occurrences.Where(o => o.Kind is "KnownInstallment" or "EstimatedInstallment"), o => Assert.Equal(category, o.CategoryId));   // conhecidas e estimadas da mesma compra
    }

    [Fact]
    public void ParallelPurchasesOfTheSameSeriesAndNumberKeepDistinctOccurrenceIdentities()
    {
        // Duas compras diferentes com a mesma descrição, total e número de parcela (valores diferentes) caem na mesma cadeia: cada uma precisa da sua identidade, ou o Razão colapsaria uma delas.
        var facts = Facts(installments:
        [
            Obs("p1", "Mercadolivre 02/04", 36.80m, 2, 4, new DateOnly(2026, 11, 9), inInvoice: false),
            Obs("p2", "Mercadolivre 02/04", 157.13m, 2, 4, new DateOnly(2026, 11, 9), inInvoice: false),
        ]);

        var occurrences = CardProjectionEngine.Compute(facts, Today).Occurrences!.Where(o => o.Kind == "KnownInstallment").ToList();

        Assert.Equal(2, occurrences.Count);
        Assert.Equal(2, occurrences.Select(o => o.Key).Distinct().Count());
        Assert.Equal(194m - 0.07m, occurrences.Sum(o => o.Amount));   // 36,80 + 157,13: nenhuma some do total
    }

    internal static InstallmentObservation Obs(string id, string description, decimal amount, int number, int total, DateOnly date, bool inInvoice, DateOnly? bill = null) =>
        new(id, description, amount, number, total, date, inInvoice, bill, bill?.AddDays(7));
}
