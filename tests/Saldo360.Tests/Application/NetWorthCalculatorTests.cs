using Saldo360.Application.CreditCards.Projection;
using Saldo360.Application.Debts;
using Saldo360.Application.MonthlyPlan;
using Saldo360.Application.NetWorth;
using Saldo360.Application.Pluggy;
using Saldo360.Domain.Debts;
using Saldo360.Domain.NetWorth;
using Saldo360.Tests.CreditCards.Projection;

namespace Saldo360.Tests.Application;

/// <summary>FINUX-66: cada real entra uma vez no patrimônio, e o que falta nunca vira zero em silêncio. Hoje = 29/10/2026.</summary>
[Trait("Category", "CORE")]
[Trait("Area", "Goals")]
public sealed class NetWorthCalculatorTests
{
    private static readonly DateOnly Today = CardProjectionEngineTests.Today;

    private static NetWorthPosition Calculate(IReadOnlyList<AccountPosition>? accounts = null, IReadOnlyList<AssetFact>? assets = null, IReadOnlyList<CardProjection>? cards = null,
        IReadOnlyList<DebtDto>? debts = null, int financings = 0, decimal tax = 0m) =>
        NetWorthCalculator.Calculate(new(accounts ?? [], assets ?? [], cards ?? [], debts ?? [], financings, tax), Today);

    private static AssetFact Asset(string name, AssetType type, bool paidOff, params (DateOnly Date, decimal Amount)[] valuations) =>
        new(Guid.NewGuid(), name, type, paidOff, valuations.Select(v => new AssetValuationFact(Guid.NewGuid(), v.Date, v.Amount)).ToList());

    private static DebtDto Debt(string name, decimal? balance, DebtType type = DebtType.Other, DebtStatus status = DebtStatus.Active, DateOnly? date = null) =>
        new(Guid.NewGuid(), Guid.Empty, name, null, type, null, null, 9000m, null, balance, date, new(2026, 1, 1), null, null, null, null, null, null, null, status, "BRL", default, default, null);

    [Fact]
    public void ANegativeBalanceIsADebtAndThePjAccountAndItsTaxAreIdentified()
    {
        var position = Calculate([new("Conta PF", "PF", -300m), new("Conta PJ", "PJ", 1000m)], tax: 110m);

        Assert.Equal((1000m, 410m, "Complete"), (position.AssetTotal, position.LiabilityTotal, position.State));
        Assert.Equal((NetWorthKind.Account, "PJ", (DateOnly?)Today), (position.Assets.Single().Kind, position.Assets.Single().Scope, position.Assets.Single().ReferenceDate));
        Assert.Equal([(NetWorthKind.Overdraft, 300m, "PF"), (NetWorthKind.Tax, 110m, "PJ")], position.Liabilities.Select(l => (l.Kind, l.Amount, l.Scope)));
    }

    [Fact]
    public void WithoutAnyAccountBalanceOrAssetThePositionIsUnavailable()
    {
        Assert.Equal("Unavailable", Calculate().State);
        Assert.Equal("Unavailable", Calculate([new("Conta", "PF", null)], debts: [Debt("Empréstimo", 500m)]).State);
        Assert.Equal("Complete", Calculate([new("Conta", "PF", 0m)]).State);
    }

    [Fact]
    public void WhatIsMissingIsNamedInsteadOfCountedAsZero()
    {
        var position = Calculate([new("Conta A", "PF", 100m), new("Conta B", "PF", null)], [Asset("Terreno", AssetType.Other, false)],
            debts: [Debt("Sem saldo", null), Debt("Quitada", null, status: DebtStatus.Settled), Debt("Suspensa", 50m, status: DebtStatus.Suspended)]);

        Assert.Equal(("Partial", 100m, 50m), (position.State, position.AssetTotal, position.LiabilityTotal));
        Assert.Equal([(NetWorthReason.AccountWithoutBalance, "Conta B"), (NetWorthReason.AssetWithoutValuation, "Terreno"), (NetWorthReason.DebtWithoutBalance, "Sem saldo")], position.Gaps.Select(g => (g.Reason, g.Name!)));
    }

    [Fact]
    public void TheLatestValuationCountsAndTurnsOldAfterTwelveMonths()
    {
        var position = Calculate(assets: [Asset("Fundo", AssetType.Investment, false, (new(2026, 1, 10), 900m), (new(2025, 10, 29), 700m)), Asset("Joia", AssetType.Other, false, (new(2025, 10, 28), 40m))]);

        Assert.Equal([("Fundo", 900m, false), ("Joia", 40m, true)], position.Assets.Select(a => (a.Name, a.Amount, a.IsOld)));
        Assert.False(Calculate(assets: [Asset("Fundo", AssetType.Investment, false, (new(2025, 10, 29), 1m))]).Assets.Single().IsOld);
    }

    [Fact]
    public void AVehicleOrPropertyWithoutADebtIsQuestionedUntilTheDebtExistsOrThePersonSaysItIsPaidOff()
    {
        (DateOnly, decimal) value = (Today, 100m);
        string[] Questioned(NetWorthPosition p) => [.. p.Gaps.Where(g => g.Reason == NetWorthReason.AssetWithoutDebt).Select(g => g.Name!)];

        Assert.Equal(["Carro", "Casa"], Questioned(Calculate(assets: [Asset("Carro", AssetType.Vehicle, false, value), Asset("Casa", AssetType.RealEstate, false, value), Asset("Fundo", AssetType.Investment, false, value)])));
        Assert.Equal(["Casa"], Questioned(Calculate(assets: [Asset("Carro", AssetType.Vehicle, false, value), Asset("Casa", AssetType.RealEstate, false, value)], debts: [Debt("Carro", 10m, DebtType.VehicleFinancing)])));
        Assert.Empty(Questioned(Calculate(assets: [Asset("Carro", AssetType.Vehicle, true, value)])));
        // A recorrência de financiamento sem dívida já é o mesmo aviso, com evidência: não aparece duas vezes.
        Assert.Equal([NetWorthReason.FinancingWithoutDebt], Calculate(assets: [Asset("Carro", AssetType.Vehicle, false, value)], financings: 1).Gaps.Select(g => g.Reason));
    }

    [Fact]
    public void TheCardOwesWhatWasBoughtButNotFutureSubscriptionsNorTheConsumptionProvision()
    {
        var closed = CardProjectionEngineTests.Closed(new DateOnly(2026, 10, 8), 230m, 230m, paid: 30m);
        CardProjection Compute(params PluggyBillFact[] open) => CardProjectionEngine.Compute(new(CardProjectionEngineTests.Card(), [.. CardProjectionEngineTests.StableBills(), .. open], [closed],
            [new PendingPurchaseFact("p1", "Loja", 100m, new DateOnly(2026, 10, 25))], [], [new KnownImportedFact(Guid.NewGuid(), 40m, null)],
            [new RecurringChargeFact(Guid.NewGuid(), "Assinatura", 60m, new DateOnly(2026, 11, 5), false, true, 1), new RecurringChargeFact(Guid.NewGuid(), "Streaming", 20m, new DateOnly(2026, 12, 5), true)],
            Provisions: [new("2026-11", 500m, 0m), new("2026-12", 500m, 0m)]), Today);

        // 200 da fatura fechada + 100 da compra + 40 já conhecidos.
        Assert.Equal(340m, NetWorthCalculator.AlreadyOwed(Compute()));
        // O total informado pelo banco (130) substitui a compra listada; a assinatura futura não está nele e não é descontada.
        var bank = new PluggyBillFact("open", new DateOnly(2026, 11, 8), new DateOnly(2026, 11, 15), 130m, "BRL") { ObservedAt = new DateTimeOffset(2026, 10, 29, 12, 0, 0, TimeSpan.Zero) };
        Assert.Equal(370m, NetWorthCalculator.AlreadyOwed(Compute(bank)));
    }

    [Fact]
    public void TheTaxIsOwedOnReceivedIncomeUntilItLeavesTheAccount()
    {
        DateOnly october = new(2026, 10, 1), november = new(2026, 11, 1), december = new(2026, 12, 1);
        var forecast = new IncomeForecastView(new(Guid.NewGuid(), 0m, 0m, 10, 1, 11m, 0m, true), [], new HashSet<DateOnly>(),
            ActualTaxReservesByMonth: new Dictionary<DateOnly, decimal> { [october] = 110m, [november] = 220m, [december] = 999m })
            { TaxSettledByMonth = new Dictionary<DateOnly, decimal> { [october] = 150m, [november] = 20m }, TaxPaidByMonth = new Dictionary<DateOnly, decimal> { [october] = 150m, [november] = 220m } };

        // Outubro foi pago a mais e não abate novembro; o tributo de novembro só cadastrado (não pago) continua devido.
        Assert.Equal(200m, NetWorthCalculator.TaxOwed(forecast, Today));
        Assert.Equal(0m, NetWorthCalculator.TaxOwed(IncomeForecastView.None, Today));
    }

    [Theory]
    [InlineData(20, 80, 80, 30)]   // até o vencimento ainda pode faltar uma guia: a reserva continua valendo
    [InlineData(21, 80, 80, 0)]    // vencido e pago: a sobra da reserva não é dívida
    [InlineData(21, 80, 95, 15)]   // vencido e pago, com outra guia cadastrada a pagar
    [InlineData(21, 0, 0, 110)]    // vencido sem nenhum pagamento: a reserva continua devida
    public void AfterTheDueDateThePaidTaxReplacesTheReserve(int day, int settled, int registered, int expected)
    {
        var month = new DateOnly(2026, 11, 1);
        var forecast = new IncomeForecastView(new(Guid.NewGuid(), 0m, 0m, 10, 1, 11m, 0m, true), [], new HashSet<DateOnly>(), ActualTaxReservesByMonth: new Dictionary<DateOnly, decimal> { [month] = 110m })
            { TaxSettledByMonth = new Dictionary<DateOnly, decimal> { [month] = settled }, TaxPaidByMonth = new Dictionary<DateOnly, decimal> { [month] = registered } };

        Assert.Equal(expected, NetWorthCalculator.TaxOwed(forecast, new(2026, 11, day)));
    }
}
