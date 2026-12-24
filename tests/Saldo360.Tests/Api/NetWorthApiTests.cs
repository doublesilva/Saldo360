using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saldo360.Domain.Common;
using Saldo360.Domain.NetWorth;
using Saldo360.Infrastructure.NetWorth;
using Saldo360.Tests.Support;

namespace Saldo360.Tests.Api;

/// <summary>FINUX-66: patrimônio com data e origem em cada linha, avaliações preservadas e histórico mensal que não muda depois da virada.</summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "CORE")]
[Trait("Area", "Goals")]
[Trait("Dependency", "PostgreSQL")]
public sealed class NetWorthApiTests(PostgresFixture postgres) : PostgresApiTestBase(postgres)
{
    private static DateOnly Today => BusinessCalendar.Today(DateTimeOffset.UtcNow);
    private static DateOnly Month => new(Today.Year, Today.Month, 1);

    private sealed record IdDto(Guid Id);
    private sealed record Setup(string Session, Guid Workspace)
    {
        public string Root => $"/api/financial-workspaces/{Workspace}";
        public string NetWorth => $"{Root}/net-worth";
    }

    private async Task<Setup> ArrangeAsync(string user)
    {
        var session = await SignInAsync(user);
        return new(session, (await CreateWorkspaceAsync(session)).Id);
    }

    private async Task<Guid> PostAsync(Setup s, string path, object body)
    {
        var response = await SendWithCsrfAsync(HttpMethod.Post, $"{s.Root}/{path}", s.Session, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await ReadAsync<IdDto>(response)).Id;
    }

    private Task<Guid> AccountAsync(Setup s, string balance, string scope = "PF") => PostAsync(s, "accounts",
        new { name = $"Conta {scope}", type = "Checking", financialScope = scope, isPrimary = scope == "PF", openingBalance = balance, openingBalanceDate = Month.AddMonths(-3) });

    private static object Vehicle(string amount, DateOnly date, bool isPaidOff = true) => new { name = "Carro", type = "Vehicle", isPaidOff, amount, referenceDate = date };

    private async Task<JsonElement> GetAsync(Setup s, string suffix = "")
    {
        var response = await SendAsync(HttpMethod.Get, s.NetWorth + suffix, s.Session);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static (string? Assets, string? Liabilities, string? Net) Totals(JsonElement month) =>
        (month.GetProperty("assets").GetString(), month.GetProperty("liabilities").GetString(), month.GetProperty("net").GetString());

    private Task<int> CaptureAsync() =>
        ActivatorUtilities.CreateInstance<NetWorthSnapshotHostedService>(Factory.Services, new NetWorthSnapshotOptions()).CaptureAllAsync(CancellationToken.None);

    [Fact]
    public async Task WithoutBaseItIsUnavailableAndNoSnapshotIsKept()
    {
        var s = await ArrangeAsync("networth-empty");

        var value = await GetAsync(s);
        Assert.Equal(("Unavailable", JsonValueKind.Null, 0), (value.GetProperty("state").GetString(), value.GetProperty("current").ValueKind, value.GetProperty("history").GetArrayLength()));
        var summary = await GetAsync(s, "/summary");
        Assert.Equal(("Unavailable", JsonValueKind.Null), (summary.GetProperty("state").GetString(), summary.GetProperty("net").ValueKind));
        Assert.Equal(0, await CaptureAsync());
        await using var db = Db();
        Assert.Equal(0, await db.FinancialNetWorthSnapshots.CountAsync());
    }

    [Fact]
    public async Task EveryLineHasDateAndOriginAndTheSummaryMatches()
    {
        var s = await ArrangeAsync("networth-lines");
        await AccountAsync(s, "1000.00");
        await AccountAsync(s, "500.00", "PJ");
        await PostAsync(s, "net-worth/assets", Vehicle("30000.00", Today.AddDays(-5)));
        await PostAsync(s, "debts", new { name = "Empréstimo", debtType = "Other", originalPrincipal = "9000.00", outstandingBalance = "4000.00", balanceReferenceDate = Today.AddDays(-9), contractDate = "2026-01-01" });

        var value = await GetAsync(s);
        var current = value.GetProperty("current");
        Assert.Equal(("31500.00", "4000.00", "27500.00"), Totals(current));
        Assert.Equal(("Complete", true), (current.GetProperty("state").GetString(), current.GetProperty("isCurrent").GetBoolean()));
        var lines = current.GetProperty("assetLines").EnumerateArray().Concat(current.GetProperty("liabilityLines").EnumerateArray())
            .Select(l => (l.GetProperty("kind").GetString(), l.GetProperty("origin").GetString(), l.GetProperty("referenceDate").GetString())).Order();
        string Iso(int days) => Today.AddDays(days).ToString("yyyy-MM-dd");
        Assert.Equal([("Account", "Entries", Iso(0)), ("Account", "Entries", Iso(0)), ("Debt", "Informed", Iso(-9)), ("Vehicle", "Informed", Iso(-5))], lines);
        Assert.Equal("27500.00", (await GetAsync(s, "/summary")).GetProperty("net").GetString());
    }

    [Fact]
    public async Task ANewValuationKeepsTheEarlierOnesAndTheSameDateIsACorrection()
    {
        var s = await ArrangeAsync("networth-valuations");
        var id = await PostAsync(s, "net-worth/assets", Vehicle("30000.00", Today.AddDays(-40)));
        async Task<HttpStatusCode> ValueAsync(string? amount, DateOnly? date) =>
            (await SendWithCsrfAsync(HttpMethod.Post, $"{s.NetWorth}/assets/{id}/valuations", s.Session, new { amount, referenceDate = date })).StatusCode;

        Assert.Equal(HttpStatusCode.OK, await ValueAsync("28000.00", Today));
        Assert.Equal(HttpStatusCode.OK, await ValueAsync("27500.00", Today));
        // Uma avaliação antiga informada depois não passa à frente da mais recente.
        Assert.Equal(HttpStatusCode.OK, await ValueAsync("29000.00", Today.AddDays(-20)));
        foreach (var (amount, date) in new (string?, DateOnly?)[] { ("-1.00", Today), ("1.234", Today), (null, Today), ("10.00", null), ("10.00", Today.AddDays(2)) })
            Assert.Equal(HttpStatusCode.BadRequest, await ValueAsync(amount, date));

        var value = await GetAsync(s);
        Assert.Equal("27500.00", value.GetProperty("current").GetProperty("net").GetString());
        var valuations = value.GetProperty("assets")[0].GetProperty("valuations").EnumerateArray().ToList();
        Assert.Equal(["27500.00", "29000.00", "30000.00"], valuations.Select(v => v.GetProperty("amount").GetString()));

        async Task<HttpStatusCode> RemoveAsync(JsonElement v) => (await SendWithCsrfAsync(HttpMethod.Delete, $"{s.NetWorth}/assets/{id}/valuations/{v.GetProperty("id").GetString()}", s.Session)).StatusCode;
        Assert.Equal(HttpStatusCode.OK, await RemoveAsync(valuations[0]));
        Assert.Equal("29000.00", (await GetAsync(s)).GetProperty("current").GetProperty("net").GetString());
        Assert.Equal(HttpStatusCode.OK, await RemoveAsync(valuations[1]));
        Assert.Equal(HttpStatusCode.Conflict, await RemoveAsync(valuations[2])); // a única não some: o bem ficaria sem valor
    }

    [Fact]
    public async Task TheCurrentMonthIsRewrittenAndAClosedMonthNeverChanges()
    {
        var s = await ArrangeAsync("networth-history");
        await AccountAsync(s, "1000.00");
        var id = await PostAsync(s, "net-worth/assets", Vehicle("30000.00", Today));
        await using (var db = Db())
        {
            var closed = FinancialNetWorthSnapshot.Create(s.Workspace, Month.AddMonths(-1));
            closed.Record(Month.AddDays(-1), 800m, 50m, """
                {"Assets":[{"Kind":"Account","Name":"Conta PF","Amount":800,"ReferenceDate":null,"Origin":"Entries","Scope":"PF","IsOld":false}],"Liabilities":[{"Kind":"Debt","Name":"Empréstimo","Amount":50,"ReferenceDate":null,"Origin":"Informed","Scope":null,"IsOld":false}]}
                """, """[{"Reason":"DebtWithoutBalance","Name":"Outra"}]""", DateTimeOffset.UtcNow);
            db.Add(closed);
            await db.SaveChangesAsync();
        }

        Assert.Equal(1, await CaptureAsync());
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(HttpMethod.Delete, $"{s.NetWorth}/assets/{id}", s.Session)).StatusCode);
        Assert.Equal(1, await CaptureAsync());

        await using (var db = Db())
        {
            var rows = await db.FinancialNetWorthSnapshots.AsNoTracking().OrderBy(x => x.Competence).ToListAsync();
            Assert.Equal([(Month.AddMonths(-1), 800m, 50m), (Month, 1000m, 0m)], rows.Select(r => (r.Competence, r.Assets, r.Liabilities)));
        }
        var value = await GetAsync(s);
        Assert.Equal(("1000.00", "0.00", "1000.00"), Totals(value.GetProperty("current")));
        var history = value.GetProperty("history").EnumerateArray().Single(); // o mês corrente aparece uma vez só, calculado na leitura
        Assert.Equal(("800.00", "50.00", "750.00"), Totals(history));
        Assert.Equal((Month.AddMonths(-1).ToString("yyyy-MM"), false, "Partial"), (history.GetProperty("competence").GetString(), history.GetProperty("isCurrent").GetBoolean(), history.GetProperty("state").GetString()));
        Assert.Equal("Empréstimo", history.GetProperty("liabilityLines")[0].GetProperty("name").GetString());
    }

    [Fact]
    public async Task TheTaxOnReceivedPjIncomeIsADebtAndACardPurchaseCountsOnce()
    {
        var s = await ArrangeAsync("networth-obligations");
        var pf = await AccountAsync(s, "1000.00");
        var pj = await AccountAsync(s, "0.00", "PJ");
        var income = await PostAsync(s, "categories", new { name = "Receita PJ", type = "Income" });
        var expense = await PostAsync(s, "categories", new { name = "Loja", type = "Expense" });
        await PostAsync(s, "transactions", new { accountId = pj, categoryId = income, type = "Income", amount = "2000.00", transactionDate = Today, description = "Cliente Exemplo" });
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(HttpMethod.Put, $"{s.Root}/monthly-plan/income-forecast", s.Session,
            new { accountId = pj, hourlyRate = "10.00", hoursPerDay = "8", paymentDay = 10, paymentOffsetMonths = 1, taxReservePercent = "10", operationalReserve = "0.00", isActive = true })).StatusCode);
        var card = await PostAsync(s, "credit-cards", new { name = "Cartão", issuer = "Banco", creditLimit = "5000.00", closingDay = 27, dueDay = 28, defaultPaymentAccountId = pf });
        await PostAsync(s, $"credit-cards/{card}/purchases", new { description = "Notebook", purchaseDate = Today, totalAmount = "300.00", installmentCount = 3, categoryId = expense });

        var current = (await GetAsync(s)).GetProperty("current");

        Assert.Equal([("Card", "300.00", "Invoices"), ("Tax", "200.00", "Reserve")], current.GetProperty("liabilityLines").EnumerateArray()
            .Select(l => (l.GetProperty("kind").GetString()!, l.GetProperty("amount").GetString()!, l.GetProperty("origin").GetString()!)));
        Assert.Equal(("3000.00", "500.00", "2500.00"), Totals(current));
    }

    [Fact]
    public async Task SomeoneOutsideTheWorkspaceNeitherReadsNorWrites()
    {
        var s = await ArrangeAsync("networth-owner");
        var id = await PostAsync(s, "net-worth/assets", Vehicle("30000.00", Today, isPaidOff: false));
        var outsider = await SignInAsync("networth-outsider");

        foreach (var suffix in new[] { "", "/summary" }) Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, s.NetWorth + suffix, outsider)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithCsrfAsync(HttpMethod.Post, $"{s.NetWorth}/assets", outsider, Vehicle("1.00", Today))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithCsrfAsync(HttpMethod.Delete, $"{s.NetWorth}/assets/{id}", outsider)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithCsrfAsync(HttpMethod.Post, $"{s.NetWorth}/assets/{id}/valuations", outsider, new { amount = "1.00", referenceDate = Today })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(HttpMethod.Put, $"{s.NetWorth}/assets/{id}", s.Session, new { name = "Moto", type = "Vehicle", isPaidOff = true })).StatusCode);
        var asset = (await GetAsync(s)).GetProperty("assets")[0];
        Assert.Equal(("Moto", true), (asset.GetProperty("name").GetString(), asset.GetProperty("isPaidOff").GetBoolean()));
    }

    [Fact]
    public void TheSnapshotIsOffUnlessConfigured() => Assert.False(Factory.Services.GetRequiredService<NetWorthSnapshotOptions>().Enabled);

    [Fact]
    public async Task IndependenceReadsOnlyMarkedPersonalIncomeAndTheEssentialAverage()
    {
        var s = await ArrangeAsync("networth-independence");
        Assert.Equal(["NoIndependentCategories"], Reasons(await GetAsync(s, "/independence"), "income"));

        var personal = await AccountAsync(s, "1000.00");
        var company = await AccountAsync(s, "7000.00", "PJ");
        var market = await PostAsync(s, "categories", new { name = "Mercado", type = "Expense" });
        var passive = await PostAsync(s, "categories", new { name = "Renda passiva", type = "Income" });
        var rent = await PostAsync(s, "categories", new { name = "Aluguel", parentCategoryId = passive });
        var salary = await PostAsync(s, "categories", new { name = "Salário extra", type = "Income" });
        Task<Guid> MoveAsync(Guid account, Guid category, string type, string amount, int back) => PostAsync(s, "transactions",
            new { accountId = account, categoryId = category, type, amount, transactionDate = Month.AddMonths(-back).AddDays(9), description = "Movimento" });
        foreach (var back in new[] { 1, 2, 3 }) await MoveAsync(personal, market, "Expense", "200.00", back);
        await MoveAsync(personal, rent, "Income", "300.00", 2);
        await MoveAsync(personal, salary, "Income", "600.00", 2);
        await MoveAsync(company, rent, "Income", "900.00", 2);
        async Task MarkAsync(Guid id, string name, string flag) => Assert.Equal(HttpStatusCode.OK,
            (await SendWithCsrfAsync(HttpMethod.Put, $"{s.Root}/categories/{id}", s.Session, new Dictionary<string, object> { ["name"] = name, ["isActive"] = true, [flag] = true })).StatusCode);
        await MarkAsync(market, "Mercado", "isEssential");
        await MarkAsync(passive, "Renda passiva", "isIndependentIncome");

        var value = await GetAsync(s, "/independence");
        var income = value.GetProperty("income");
        Assert.Equal(("200.00", "100.00", "50.0", "100.00"), (value.GetProperty("essentialAverage").GetString(), income.GetProperty("monthlyAverage").GetString(),
            income.GetProperty("coveragePercent").GetString(), income.GetProperty("monthlyGap").GetString()));
        Assert.Equal("Renda passiva / Aluguel", income.GetProperty("sources")[0].GetProperty("name").GetString());
        // 1.000 de saldo inicial − 600 de mercado + 900 de receitas; a conta PJ não entra.
        Assert.Equal(("1300.00", "6.5"), (value.GetProperty("runway").GetProperty("available").GetString(), value.GetProperty("runway").GetProperty("months").GetString()));

        // Deixar de contar como receita tira a categoria da renda independente, mesmo marcada.
        await MarkAsync(passive, "Renda passiva", "excludedFromRevenue");
        Assert.Equal(["NoIndependentCategories"], Reasons(await GetAsync(s, "/independence"), "income"));

        static IEnumerable<string?> Reasons(JsonElement value, string part) => value.GetProperty(part).GetProperty("reasons").EnumerateArray().Select(r => r.GetString());
    }

    [Fact]
    public async Task IndependenceIsHiddenFromSomeoneOutsideTheWorkspace()
    {
        var s = await ArrangeAsync("networth-independence-owner");
        var outsider = await SignInAsync("networth-independence-outsider");
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"{s.NetWorth}/independence", outsider)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client.GetAsync($"{s.NetWorth}/independence")).StatusCode);
    }
}
