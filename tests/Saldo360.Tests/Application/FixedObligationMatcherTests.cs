using Saldo360.Application.Recurrences;
using Saldo360.Domain.Categories;

namespace Saldo360.Tests.Application;

/// <summary>Regras puras de vínculo e consolidação de despesas fixas (sem banco, datas fixas).</summary>
[Trait("Area", "Recurrences")]
[Trait("Category", "CORE")]
public sealed class FixedObligationMatcherTests
{
    private static readonly Guid Account = Guid.NewGuid();
    private static readonly DateOnly Due = new(2026, 11, 10);

    private static FixedObligation Obligation(string description = "Aluguel", decimal planned = 200m, bool estimated = false, ObligationSituation situation = ObligationSituation.Planned,
        decimal? actual = null, Guid? account = null, DateOnly? due = null) =>
        new(Guid.NewGuid(), Guid.NewGuid(), 1, new DateOnly(2026, 11, 1), null, account ?? Account, Guid.NewGuid(), CategoryType.Expense, ExpenseNature.Fixed, description,
            planned, estimated, due ?? Due, situation, true, actual, actual is null ? null : Due, actual is null ? null : Guid.NewGuid());

    private static SettlementCandidate Tx(string description = "PIX ALUGUEL JOAO", decimal amount = 200m, DateOnly? date = null, Guid? account = null, CategoryType type = CategoryType.Expense) =>
        new(Guid.NewGuid(), account ?? Account, type, description, amount, date ?? Due);

    [Theory]
    [InlineData("Débito automático DA VIVO-RS 11186219", 7, true)]
    [InlineData("DA VIVO-RS 11186219", -15, true)]
    [InlineData("DA VIVO-RS 11186219", 16, false)]
    [InlineData("DA VIVO-RS 11186219", -16, false)]
    [InlineData("Débito automático DA VIVO-RS 11186220", 7, false)]
    [InlineData("PIX ENVIADO VIVO 11186219", 7, false)]
    public void VariableVivoDebit_RequiresObservedSignatureAndDateWindow(string description, int days, bool expected)
    {
        var bill = Obligation("Vivo", planned: 380m);
        var payment = Tx(description, 361m, Due.AddDays(days));

        Assert.Equal(expected, FixedObligationMatcher.UniquePairs([bill], [payment], automaticDebits: new()).Count == 1);
    }

    [Fact]
    public void VariableAutomaticDebit_UsesSharedIdentifierAndRequiresUniquePair()
    {
        var bill = Obligation("DMAE 12345678", planned: 200m);
        var payment = Tx("Débito automático DMAE 12345678", 160m, Due.AddDays(15));
        var options = new AutomaticDebitSettlementOptions();

        Assert.Single(FixedObligationMatcher.UniquePairs([bill], [payment], automaticDebits: options));
        Assert.Empty(FixedObligationMatcher.UniquePairs([bill], [payment with { Amount = 159.99m }], automaticDebits: options));
        Assert.Empty(FixedObligationMatcher.UniquePairs([bill], [payment with { AccountId = Guid.NewGuid() }], automaticDebits: options));
        Assert.Empty(FixedObligationMatcher.UniquePairs([bill], [payment, payment with { Id = Guid.NewGuid() }], automaticDebits: options));
        Assert.Empty(FixedObligationMatcher.UniquePairs([bill, bill with { RecurrenceId = Guid.NewGuid() }], [payment], automaticDebits: options));
        Assert.Empty(FixedObligationMatcher.UniquePairs([bill with { AmountSource = ObligationAmountSource.Confirmed }], [payment], automaticDebits: options));
        options.DateToleranceDays = 14;
        Assert.Empty(FixedObligationMatcher.UniquePairs([bill], [payment], automaticDebits: options));
        options.DateToleranceDays = 15;
        options.AmountTolerancePercent = 19m;
        Assert.Empty(FixedObligationMatcher.UniquePairs([bill], [payment], automaticDebits: options));
    }

    [Fact]
    public void PlannedWithoutPayment_ConsolidatesThePlannedAmount()
    {
        var o = Obligation(planned: 200m);
        Assert.Equal(200m, o.Consolidated);
        Assert.Equal(200m, FixedObligationIndicators.FixasPrevistasPendentes([o]));
        Assert.Equal(0m, FixedObligationIndicators.FixasRealizadas([o]));
    }

    [Fact]
    public void PaymentEqualToPlanned_ConsolidatesOnce()
    {
        var o = Obligation(planned: 200m, situation: ObligationSituation.Realized, actual: 200m);
        Assert.Equal(200m, FixedObligationIndicators.FixasConsolidadas([o]));
        Assert.Equal(200m, FixedObligationIndicators.FixasRealizadas([o]));
        Assert.Equal(0m, FixedObligationIndicators.FixasPrevistasPendentes([o]));
    }

    [Fact]
    public void PaymentBelowEstimate_IsFavorableDeviation_WithoutResidualBalance()
    {
        var o = Obligation(planned: 200m, estimated: true, situation: ObligationSituation.Realized, actual: 184.50m);
        Assert.Equal(184.50m, o.Consolidated);
        Assert.Equal(184.50m, FixedObligationIndicators.FixasConsolidadas([o]));
        Assert.Equal(0m, FixedObligationIndicators.FixasPrevistasPendentes([o])); // nenhum saldo devedor de 15,50
    }

    [Fact]
    public void NeedsReview_IsNeitherConsolidatedNorPendingCashFlow()
    {
        var o = Obligation(situation: ObligationSituation.NeedsReview);
        Assert.Equal(0m, FixedObligationIndicators.FixasConsolidadas([o]));
        Assert.Equal(0m, FixedObligationIndicators.FixasPrevistasPendentes([o]));
        Assert.Equal(1, FixedObligationIndicators.RevisaoPendente([o]));
    }

    [Fact]
    public void UniqueMatch_IsLinked_ButAmountAloneNeverConfirms()
    {
        var o = Obligation();
        Assert.Single(FixedObligationMatcher.UniquePairs([o], [Tx()]));
        Assert.Empty(FixedObligationMatcher.UniquePairs([o], [Tx(description: "SUPERMERCADO CENTRAL", amount: 200m)]));
    }

    [Fact]
    public void EstimatedObligation_AcceptsApproximateValue_FixedOneRejectsPartial()
    {
        Assert.Single(FixedObligationMatcher.UniquePairs([Obligation(estimated: true)], [Tx(amount: 184.50m)]));
        Assert.Empty(FixedObligationMatcher.UniquePairs([Obligation(estimated: false)], [Tx(amount: 100m)]));
    }

    [Fact]
    public void CasaSalsoPropertyTax_MatchesKnownBankReferenceAndEstimatedAmount()
    {
        var due = new DateOnly(2026, 11, 8);
        var obligation = Obligation("IPTU Casa Salso - parcela 2/3 (estimada)", 319.35m, estimated: true, due: due);
        var debit = Tx("Débito automático DA PM P ALEGR 02584", 319.30m, due.AddDays(2));

        Assert.Single(FixedObligationMatcher.UniquePairs([obligation], [debit]));
        Assert.Empty(FixedObligationMatcher.UniquePairs([obligation], [debit with { Description = "Débito automático DA PM P ALEGR 02585" }]));
        Assert.Empty(FixedObligationMatcher.UniquePairs([obligation], [debit with { Amount = 300m }]));
        Assert.Empty(FixedObligationMatcher.UniquePairs([obligation], [debit with { Date = due.AddDays(21) }]));
        Assert.Empty(FixedObligationMatcher.UniquePairs([obligation], [debit with { AccountId = Guid.NewGuid() }]));
        Assert.Empty(FixedObligationMatcher.UniquePairs([obligation], [debit, debit with { Id = Guid.NewGuid() }]));

        var next = Obligation("IPTU Casa Salso - parcela 3/3 (estimada)", 319.35m, estimated: true, due: due.AddMonths(1));
        Assert.Single(FixedObligationMatcher.UniquePairs([next], [debit with { Date = debit.Date.AddMonths(1) }]));
    }

    [Theory]
    [InlineData("IPTU Casa Salso — parcela 2/3 (estimada)", "IPTU CASA SALSO")]
    [InlineData("IPTU Casa Salso — parcela 1/3", "IPTU CASA SALSO")]
    [InlineData("Seguro auto - parcela 3 de 10", "SEGURO AUTO")]
    [InlineData("DMAE — outubro/2026", "DMAE")]
    public void SeriesKey_IgnoresInstallmentAndEstimateMarkers(string description, string expected) =>
        Assert.Equal(expected, FixedObligationMatcher.SeriesKey(description));

    [Fact]
    public void PlainPlanned_MatchesOnlyWithReconciledSeriesEvidence()
    {
        var due = new DateOnly(2026, 11, 8);
        var installment = Plain("IPTU Casa Salso — parcela 2/3 (estimada)", 319.35m, due);
        var debit = Tx("Débito automático DA PM P ALEGR 02584", 319.30m, due.AddDays(2));
        IReadOnlyCollection<ReconciledSeriesEvidence> evidence = [new(Account, CategoryType.Expense, "IPTU CASA SALSO", FixedObligationMatcher.BankSignature("Débito automático DA PM P ALEGR 02584"))];

        Assert.Single(FixedObligationMatcher.UniquePlainPairs([installment], [debit], evidence));
        Assert.Empty(FixedObligationMatcher.UniquePlainPairs([installment], [debit], [])); // sem série conciliada: descrição e valor parecidos não bastam
        Assert.Empty(FixedObligationMatcher.UniquePlainPairs([installment], [debit], [evidence.Single() with { AccountId = Guid.NewGuid() }]));
        Assert.Empty(FixedObligationMatcher.UniquePlainPairs([installment], [debit with { Description = "Débito automático DA PM P ALEGR 99999" }], evidence));
        Assert.Empty(FixedObligationMatcher.UniquePlainPairs([installment], [debit with { Amount = 330m }], evidence)); // acima de 1%
        Assert.Empty(FixedObligationMatcher.UniquePlainPairs([installment], [debit with { Date = due.AddDays(21) }], evidence));
        Assert.Empty(FixedObligationMatcher.UniquePlainPairs([installment], [debit, debit with { Id = Guid.NewGuid(), Date = due.AddDays(3) }], evidence)); // ambíguo
        Assert.Empty(FixedObligationMatcher.UniquePlainPairs([Obligation("IPTU Casa Salso", 319.35m, due: due)], [debit], evidence)); // obrigação de recorrência segue a regra própria
    }

    [Fact]
    public void PlainPlanned_AcceptsSharedStableIdentifierWithoutSeries()
    {
        var contract = Plain("Condomínio contrato 4455667", 850m, Due);
        Assert.Single(FixedObligationMatcher.UniquePlainPairs([contract], [Tx("PAGAMENTO BOLETO COND 4455667", 851m)], []));
        Assert.Empty(FixedObligationMatcher.UniquePlainPairs([contract], [Tx("PAGAMENTO BOLETO COND 4455668", 851m)], []));
    }

    private static FixedObligation Plain(string description, decimal planned, DateOnly due) =>
        new(Guid.NewGuid(), null, null, new DateOnly(due.Year, due.Month, 1), Guid.NewGuid(), Account, Guid.NewGuid(), CategoryType.Expense, ExpenseNature.Undefined, description,
            planned, false, due, ObligationSituation.Planned, false);

    [Fact]
    public void Ambiguity_InEitherDirection_StaysForManualReview()
    {
        var o = Obligation();
        Assert.Empty(FixedObligationMatcher.UniquePairs([o], [Tx(), Tx(date: Due.AddDays(1))])); // duas movimentações para uma obrigação
        var t = Tx();
        Assert.Empty(FixedObligationMatcher.UniquePairs([Obligation(), Obligation()], [t])); // uma movimentação para duas obrigações
    }

    [Theory]
    [InlineData("DMAE — outubro/2026", "PAGTO DMAE PORTO ALEGRE")]
    [InlineData("CEEE — outubro/2026", "DEBITO CEEE EQUATORIAL")]
    [InlineData("ASTTI", "PIX ASTTI ASSOCIACAO")]
    [InlineData("DMAE - 10/2026", "DMAE")]
    public void CompetenceSuffix_IsIgnoredWhenComparingWithBankDescription(string obligation, string bank)
    {
        var o = Obligation(obligation, estimated: true, planned: 200m);
        Assert.Single(FixedObligationMatcher.UniquePairs([o], [Tx(bank, 180m)]));
    }

    [Fact]
    public void CompetenceSuffix_DoesNotCreateMatchWithoutPayeeIdentification()
    {
        var o = Obligation("DMAE — outubro/2026", estimated: true);
        Assert.False(FixedObligationMatcher.Matches(o, Tx("PIX OUTUBRO ROSA 2026", 200m)));
        Assert.False(FixedObligationMatcher.Matches(o, Tx("PAGTO CEEE EQUATORIAL", 200m)));
        Assert.False(FixedObligationMatcher.Matches(Obligation("outubro/2026"), Tx("PIX OUTUBRO", 200m)));
    }

    [Fact]
    public void CompetenceSuffix_AmbiguousPayeeStillRejected()
    {
        var o = Obligation("DMAE — outubro/2026", estimated: true);
        Assert.Empty(FixedObligationMatcher.UniquePairs([o], [Tx("PAGTO DMAE", 200m), Tx("DEBITO DMAE", 190m, Due.AddDays(2))]));
        Assert.Empty(FixedObligationMatcher.UniquePairs([o, Obligation("DMAE — novembro/2026", estimated: true)], [Tx("PAGTO DMAE", 200m)]));
    }

    [Fact]
    public void DifferentAccountTypeOrDateOutsideWindow_DoesNotMatch()
    {
        var o = Obligation();
        Assert.False(FixedObligationMatcher.Matches(o, Tx(account: Guid.NewGuid())));
        Assert.False(FixedObligationMatcher.Matches(o, Tx(type: CategoryType.Income)));
        Assert.False(FixedObligationMatcher.Matches(o, Tx(date: Due.AddDays(40))));
    }

    [Fact]
    public void StableId_IsDeterministicPerRecurrenceAndCompetence()
    {
        var recurrence = Guid.NewGuid();
        Assert.Equal(FixedObligation.DeterministicId(recurrence, new DateOnly(2026, 11, 1)), FixedObligation.DeterministicId(recurrence, new DateOnly(2026, 11, 1)));
        Assert.NotEqual(FixedObligation.DeterministicId(recurrence, new DateOnly(2026, 11, 1)), FixedObligation.DeterministicId(recurrence, new DateOnly(2026, 12, 1)));
    }

    // ---- T13.3: evidência histórica da própria série (caso real: obrigação 750,00 "Crediário Solar" × débito sempre de 748,31 "Saída Crediário…") ----

    private static IReadOnlyList<SettlementCandidate> Series(int months = 4, decimal amount = 748.31m, string description = "Saída CREDIARIO 0123", Guid? account = null) =>
        Enumerable.Range(1, months).Select(m => Tx(description, amount, Due.AddMonths(-m).AddDays(-3), account)).ToList();

    [Fact]
    public void ARoundedFixedObligationIsSettledByTheBankMovementWhenTheSeriesRepeatsTheSameAmountAndDescription()
    {
        var o = Obligation("Crediário Solar", planned: 750m);
        var current = Tx("Saída CREDIARIO 0123", 748.31m, Due);

        Assert.False(FixedObligationMatcher.Matches(o, current));   // sem histórico: valor fixo diferente nunca quita
        Assert.Single(FixedObligationMatcher.UniquePairs([o], [current], Series().Append(current).ToList()));
    }

    [Theory]
    [InlineData(2, 748.31, "Saída CREDIARIO 0123")]    // série curta demais
    [InlineData(4, 700.00, "Saída CREDIARIO 0123")]    // série de outro valor: o movimento atual não repete o histórico
    [InlineData(4, 748.31, "Saída OUTRA COISA 0123")]  // outra descrição
    public void WithoutAStableSeriesTheMovementIsNotSettled(int months, decimal historyAmount, string historyDescription)
    {
        var o = Obligation("Crediário Solar", planned: 750m);
        var current = Tx("Saída CREDIARIO 0123", 748.31m, Due);

        Assert.Empty(FixedObligationMatcher.UniquePairs([o], [current], Series(months, historyAmount, historyDescription).Append(current).ToList()));
    }

    [Fact]
    public void TheSeriesNeverOverridesTheAmountToleranceNorTheDescriptionOrAmbiguity()
    {
        var o = Obligation("Crediário Solar", planned: 750m);
        var far = Tx("Saída CREDIARIO 0123", 600m, Due);                       // 20% abaixo: parcial, nunca quita
        var generic = Tx("PIX ENVIADO", 748.31m, Due);                         // sem palavra em comum com a obrigação
        var a = Tx("Saída CREDIARIO 0123", 748.31m, Due); var b = Tx("Saída CREDIARIO 0123", 748.31m, Due.AddDays(1));   // dois candidatos

        Assert.Empty(FixedObligationMatcher.UniquePairs([o], [far], Series(4, 600m).Append(far).ToList()));
        Assert.Empty(FixedObligationMatcher.UniquePairs([o], [generic], Series(4, 748.31m, "PIX ENVIADO").Append(generic).ToList()));
        Assert.Empty(FixedObligationMatcher.UniquePairs([o], [a, b], Series().Append(a).Append(b).ToList()));
    }
}
