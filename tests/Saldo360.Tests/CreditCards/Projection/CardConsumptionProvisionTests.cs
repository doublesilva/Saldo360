using Saldo360.Application.CreditCards.Projection;
using Saldo360.Application.Dashboard.PlanActual;
using Saldo360.Application.Pluggy;

namespace Saldo360.Tests.CreditCards.Projection;

/// <summary>
/// Provisão de consumo no motor de faturas: entra como estimativa da fatura aberta ou futura (nunca em ciclo encerrado), soma-se ao total corrente informado pelo banco (que ainda não tem o
/// consumo futuro do ciclo) sem virar "confirmado", e some quando as compras novas já a consumiram. Hoje = 29/10/2026; fechamento dia 8, vencimento dia 15 (fatura aberta = competência 2026-11).
/// </summary>
[Trait("Category", "CORE")]
[Trait("Area", "Cards")]
public sealed class CardConsumptionProvisionTests
{
    private static readonly DateOnly Today = CardProjectionEngineTests.Today;

    private static CardFacts Facts(IReadOnlyList<ConsumptionProvisionFact>? provisions, IReadOnlyList<PluggyBillFact>? extraBills = null, IReadOnlyList<PendingPurchaseFact>? pending = null) =>
        new(CardProjectionEngineTests.Card(), [.. CardProjectionEngineTests.StableBills(), .. extraBills ?? []], [], pending ?? [], [], [], [], Provisions: provisions);

    [Fact]
    public void TheProvisionNetOfNewPurchasesIsAnEstimatedComponentOfOpenAndFutureInvoicesOnly()
    {
        var projection = CardProjectionEngine.Compute(Facts([new("2026-10", 2500m, 0m), new("2026-11", 2500m, 600m), new("2026-12", 2500m, 0m)],
            pending: [new PendingPurchaseFact("p1", "Mercado", 100m, new DateOnly(2026, 10, 25))]), Today);

        var november = projection.Invoices.Single(i => i.Competence == "2026-11");
        var december = projection.Invoices.Single(i => i.Competence == "2026-12");
        Assert.Equal((1900m, 1900m, 2000m), (november.Provision, november.Estimated, november.Obligation));   // 100 pendente + 1.900 de provisão
        Assert.Equal((2500m, 2500m, InvoicePhase.Future), (december.Provision, december.Obligation, december.Phase));
        Assert.DoesNotContain(projection.Invoices, i => i.Competence == "2026-10" && i.Provision > 0m); // ciclo que fechou em 08/10 não recebe provisão
        Assert.True(projection.HasConsumptionProvision);
        Assert.Equal(2, projection.Occurrences!.Count(o => o.Kind == "ConsumptionProvision"));
        Assert.Equal(2500m, projection.Items.Single(i => i.Competence == "2026-12").Remaining); // a agenda e o saldo projetado pagam a provisão no vencimento
    }

    [Fact]
    public void AProvisionAlreadyConsumedByNewPurchasesAddsNothing()
    {
        var projection = CardProjectionEngine.Compute(Facts([new("2026-11", 2500m, 2700m)]), Today);

        Assert.Equal(0m, projection.Invoices.Single(i => i.Competence == "2026-11").Provision);
        Assert.DoesNotContain(projection.Occurrences!, o => o.Kind == "ConsumptionProvision");
    }

    [Fact]
    public void ACardWithoutProvisionFactsIsUnchanged()
    {
        var projection = CardProjectionEngine.Compute(Facts(null), Today);

        Assert.False(projection.HasConsumptionProvision);
        Assert.All(projection.Invoices, i => Assert.Equal(0m, i.Provision));
    }

    [Fact]
    public void WithAnOpenBankTotalTheProvisionIsAddedToIt_AndStaysEstimatedInTheConsumption()
    {
        var openBill = new PluggyBillFact("open-1", new DateOnly(2026, 11, 8), new DateOnly(2026, 11, 15), 350m, "BRL") { ObservedAt = new DateTimeOffset(2026, 10, 29, 12, 0, 0, TimeSpan.Zero) };
        var facts = Facts([new("2026-11", 2500m, 350m)], [openBill], [new PendingPurchaseFact("p1", "Loja", 350m, new DateOnly(2026, 10, 25))]);
        var projection = CardProjectionEngine.Compute(facts, Today);

        var november = projection.Invoices.Single(i => i.Competence == "2026-11");
        Assert.Equal(("BankOpen", 2500m, 0m), (november.Source, november.Obligation, november.Undistributed)); // 350 do banco + 2.150 de provisão; nada fica "não individualizado"
        var slice = PlanActualCalculator.Slice(projection, facts.Bills, "2026-11");
        Assert.Equal((350m, 2150m), (slice.Confirmed, slice.Estimated));
    }
}
