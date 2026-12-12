using System.Globalization;
using System.Net;
using System.Text.Json;
using Saldo360.Tests.Support;

namespace Saldo360.Tests.Api;

/// <summary>
/// Provisão de consumo dos cartões PF: o valor configurado entra UMA vez por competência, no cartão PF de maior gasto recente, como estimativa da fatura ainda aberta ou futura, menos as compras
/// novas (à vista e 1ª parcela) já lançadas nas faturas da competência de todos os cartões PF. Parcelas antigas não abatem; fatura de ciclo encerrado não recebe provisão; o saldo projetado
/// (agenda/fluxo de caixa) e a projeção por cartão usam o mesmo valor. Hoje = 20/10/2026; fechamento dia 5, vencimento dia 10 (fatura aberta = competência 2026-11).
/// </summary>
[Collection(PostgresSecondaryCollection.Name)]
[Trait("Category", "CORE")]
[Trait("Area", "Cards")]
[Trait("Area", "Planning")]
[Trait("Dependency", "PostgreSQL")]
public sealed class CardConsumptionProvisionApiTests(PostgresFixture postgres) : PostgresApiTestBase(postgres, Today)
{
    private static readonly DateOnly Today = new(2026, 10, 20);
    private static decimal Num(string? value) => decimal.Parse(value!, CultureInfo.InvariantCulture);

    [Fact]
    public async Task TheProvisionIsTheConfiguredAmountMinusNewPurchasesOfAllPfCards_OnlyInOpenOrFutureInvoices_AndEntersTheProjectedBalanceOnce()
    {
        var s = await SignInAsync("card-provision"); var w = await CreateWorkspaceAsync(s);
        var root = $"/api/financial-workspaces/{w.Id}";
        async Task<Guid> Create(string path, object input) { var r = await SendWithCsrfAsync(HttpMethod.Post, root + path, s, input); Assert.Equal(HttpStatusCode.Created, r.StatusCode); return (await ReadAsync<JsonElement>(r)).GetProperty("id").GetGuid(); }
        var pf = await Create("/accounts", new { name = "Conta PF", type = "Checking", financialScope = "PF", openingBalance = "100000.00", openingBalanceDate = "2026-01-01" });
        var food = await Create("/categories", new { name = "Alimentação", type = "Expense" });
        var main = await Create("/credit-cards", new { name = "Principal", issuer = "Banco", creditLimit = "20000.00", closingDay = 5, dueDay = 10, defaultPaymentAccountId = pf });
        var other = await Create("/credit-cards", new { name = "Secundário", issuer = "Banco", creditLimit = "20000.00", closingDay = 5, dueDay = 10, defaultPaymentAccountId = pf });
        // Parcelada antiga (6x de 100 desde agosto): é o maior gasto recente do Principal e suas parcelas futuras NÃO abatem a provisão.
        await Create($"/credit-cards/{main}/purchases", new { description = "Parcelada antiga", purchaseDate = "2026-08-01", totalAmount = "600.00", installmentCount = 6, categoryId = food });
        // Compras novas da competência 2026-11 nos dois cartões: 300 + 200 à vista e a 1ª parcela (100) de uma nova 3x; as parcelas 2 e 3 não abatem dezembro e janeiro.
        await Create($"/credit-cards/{main}/purchases", new { description = "Mercado", purchaseDate = "2026-10-12", totalAmount = "300.00", installmentCount = 1, categoryId = food });
        await Create($"/credit-cards/{other}/purchases", new { description = "Padaria", purchaseDate = "2026-10-15", totalAmount = "200.00", installmentCount = 1, categoryId = food });
        await Create($"/credit-cards/{main}/purchases", new { description = "Nova parcelada", purchaseDate = "2026-10-14", totalAmount = "300.00", installmentCount = 3, categoryId = food });

        async Task<decimal> Outstanding() => Num((await ReadAsync<JsonElement>(await SendAsync(HttpMethod.Get, $"{root}/accounts/{pf}/projection?through=2027-01-31", s))).GetProperty("creditCardOutstanding").GetString());
        async Task<JsonElement> Months() => (await ReadAsync<JsonElement>(await SendAsync(HttpMethod.Get, $"{root}/credit-cards/obligation-projection?from=2026-10&months=4", s))).GetProperty("items");
        decimal Estimated(JsonElement months, string month, Guid card) =>
            Num(months.EnumerateArray().Single(m => m.GetProperty("month").GetString() == month).GetProperty("byCard").EnumerateArray().Single(c => c.GetProperty("cardId").GetGuid() == card).GetProperty("estimated").GetString());

        var before = await Outstanding();
        var beforeMonths = await Months();
        Assert.Equal(0m, Estimated(beforeMonths, "2026-11", main)); // sem provisão configurada, nada é provisionado

        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(HttpMethod.Put, $"{root}/monthly-plan/food-provision", s, new { monthlyAmount = "2500.00", categoryIds = new[] { food } })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(HttpMethod.Put, $"{root}/monthly-plan/food-provision/months/2027-01", s, new { monthlyAmount = "1000.00" })).StatusCode);

        var months = await Months();
        Assert.Equal(1900m, Estimated(months, "2026-11", main));   // 2.500 − (300 + 200 + 100) das compras novas dos dois cartões PF
        Assert.Equal(2500m, Estimated(months, "2026-12", main));   // parcela 2 da nova 3x e parcela antiga não abatem
        Assert.Equal(1000m, Estimated(months, "2027-01", main));   // ajuste da competência
        Assert.Equal(0m, Estimated(months, "2026-11", other));     // a provisão cai num cartão só, nunca nos dois
        Assert.Equal(0m, Estimated(months, "2026-10", main));      // ciclo encerrado (fechou em 05/10): sem provisão

        // O saldo projetado (fluxo de caixa) recebe exatamente a provisão, uma vez: 1.900 + 2.500 + 1.000 até janeiro.
        Assert.Equal(before + 5400m, await Outstanding());

        // Com a provisão nas faturas, o detalhamento dos cartões não soma nem mostra uma reserva alimentar à parte.
        var cards = await ReadAsync<JsonElement>(await SendAsync(HttpMethod.Get, $"{root}/financial-dashboard/budget-cards?competence=2026-11", s));
        Assert.Equal(("0.00", JsonValueKind.Null), (cards.GetProperty("foodApplied").GetString(), cards.GetProperty("foodReserve").ValueKind));
    }
}
