using System.Globalization;
using System.Net;
using System.Text.Json;
using Saldo360.Domain.Common;
using Saldo360.Tests.Support;

namespace Saldo360.Tests.Api;

/// <summary>
/// FINUX-17: cada indicador de decisão da Visão Geral abre os itens que o formam. O valor oficial é o MESMO que a tela mostra, e a soma dos itens, com sinal, chega a ele ao centavo
/// em conta única e no consolidado, no mês atual, no futuro e no fechado.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "CORE")]
[Trait("Area", "Dashboard")]
[Trait("Dependency", "PostgreSQL")]
public sealed class OverviewIndicatorItemsTests(PostgresFixture postgres) : PostgresApiTestBase(postgres)
{
    private static DateOnly Today => BusinessCalendar.Today(DateTimeOffset.UtcNow);
    private static DateOnly ThisMonth => new(Today.Year, Today.Month, 1);
    private static string Month(DateOnly date) => date.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    private string _session = "", _root = "";
    private Guid _pf, _pj, _income, _expense;

    private async Task<JsonElement> JsonAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private async Task<Guid> PostAsync(string path, object body) =>
        (await JsonAsync(await SendWithCsrfAsync(HttpMethod.Post, $"{_root}/{path}", _session, body), HttpStatusCode.Created)).GetProperty("id").GetGuid();

    private async Task<JsonElement> GetAsync(string path) => await JsonAsync(await SendAsync(HttpMethod.Get, $"{_root}/{path}", _session), HttpStatusCode.OK);

    private Task<Guid> PlannedAsync(string type, string amount, DateOnly due, string description, Guid? account = null) =>
        PostAsync("planned-transactions", new { accountId = account ?? _pf, categoryId = type == "Income" ? _income : _expense, type, amount, dueDate = due, description });

    private Task<Guid> TransactionAsync(string type, string amount, DateOnly date, string description, Guid? account = null) =>
        PostAsync("transactions", new { accountId = account ?? _pf, categoryId = type == "Income" ? _income : _expense, type, amount, transactionDate = date, description });

    private async Task ArrangeAsync(string user)
    {
        _session = await SignInAsync(user);
        _root = $"/api/financial-workspaces/{(await CreateWorkspaceAsync(_session)).Id}";
        var opening = ThisMonth.AddMonths(-2);
        _pf = await PostAsync("accounts", new { name = "Conta PF", type = "Checking", financialScope = "PF", isPrimary = true, openingBalance = "1000.00", openingBalanceDate = opening });
        _pj = await PostAsync("accounts", new { name = "Conta PJ", type = "Checking", financialScope = "PJ", openingBalance = "500.00", openingBalanceDate = opening });
        _income = await PostAsync("categories", new { name = "Receitas", type = "Income" });
        _expense = await PostAsync("categories", new { name = "Despesas", type = "Expense" });

        var previous = ThisMonth.AddMonths(-1);
        await TransactionAsync("Income", "2000.00", previous.AddDays(4), "Salário anterior");
        await TransactionAsync("Expense", "700.10", previous.AddDays(9), "Aluguel anterior");
        await TransactionAsync("Expense", "120.05", ThisMonth, "Mercado");
        await PlannedAsync("Expense", "80.00", previous.AddDays(14), "Conta vencida");
        await PlannedAsync("Expense", "300.00", Today, "Boleto de hoje");
        await PlannedAsync("Income", "900.00", ThisMonth.AddMonths(1).AddDays(4), "Salário seguinte");
        await PlannedAsync("Expense", "2500.00", ThisMonth.AddMonths(1).AddDays(2), "Reforma");
        await PlannedAsync("Expense", "40.00", ThisMonth.AddMonths(1).AddDays(6), "Assinatura PJ", _pj);
        await PostAsync("planned-transfers", new { sourceAccountId = _pf, destinationAccountId = _pj, amount = 150m, dueDate = ThisMonth.AddMonths(1).AddDays(1), description = "Reserva PJ" });
        var card = await PostAsync("credit-cards", new { name = "Cartão PF", issuer = "Banco", creditLimit = "20000.00", closingDay = 5, dueDay = 15, defaultPaymentAccountId = _pf });
        await PostAsync($"credit-cards/{card}/purchases", new { description = "Notebook", purchaseDate = Today, totalAmount = "600.00", installmentCount = 2, categoryId = _expense });
    }

    private static string Query(DateOnly month, string scope, Guid? account) => $"competence={Month(month)}&scope={scope}" + (account is null ? "" : $"&accountId={account}");
    private async Task<JsonElement> ItemsAsync(string code, DateOnly month, string scope, Guid? account = null) =>
        await GetAsync($"financial-dashboard/composition-items?{Query(month, scope, account)}&code={code}");

    private static JsonElement At(JsonElement element, params string[] path) { foreach (var part in path) element = element.GetProperty(part); return element; }
    private static string? Text(JsonElement element, params string[] path) => At(element, path).GetString();
    private static List<(string Description, string Amount, string Kind)> Rows(JsonElement part) => part.GetProperty("items").EnumerateArray()
        .Select(i => (Text(i, "description")!, Text(i, "amount")!, Text(i, "kind")!)).ToList();

    private static void AssertExplains(JsonElement part, string? shown, string label)
    {
        Assert.True(Text(part, "state") == "Complete" && Text(part, "official") == shown && Text(part, "total") == shown, $"{label}: a tela mostra {shown}; {part}");
        var sum = part.GetProperty("items").EnumerateArray().Sum(i => decimal.Parse(Text(i, "amount")!, CultureInfo.InvariantCulture));
        Assert.True(sum == decimal.Parse(shown!, CultureInfo.InvariantCulture), label);
    }

    [Theory]
    [InlineData("primary")]
    [InlineData("pj")]
    [InlineData("all")]
    public async Task EveryDecisionIndicatorIsTheSumOfItsItemsInEveryPeriod(string scope)
    {
        await ArrangeAsync($"indicadores-{scope}");
        var (kind, account) = scope == "pj" ? ("account", (Guid?)_pj) : (scope, null);
        foreach (var offset in new[] { -1, 0, 1 })
        {
            var month = ThisMonth.AddMonths(offset);
            var overview = await GetAsync($"financial-dashboard/overview?{Query(month, kind, account)}");
            async Task Check(string code, string? shown) => AssertExplains(await ItemsAsync(code, month, kind, account), shown, $"{code} {scope} {offset}");

            await Check("ProjectedClosing", Text(overview, "planActual", "situation", "projectedClosing"));
            await Check("CashResult", Text(overview, "monthlyResult", "result", offset < 0 ? "realized" : "projected"));
            await Check("Consumption", Text(overview, "monthlyResult", "budget", "consumption"));
            await Check("ProjectedConsumption", Text(overview, "monthlyResult", "budget", "projectedConsumption"));
            if (offset < 0) continue;
            await Check("MinimumBalance", Text(overview, "decision", "verdict", "minimumBalance"));
            await Check("Obligations", Text(overview, "decision", "coverage", "obligationsConsidered"));
        }
    }

    [Fact]
    public async Task TheMinimumBalanceStartsFromTodayAndListsWhatMovesItUntilItsDate()
    {
        await ArrangeAsync("indicadores-minimo");
        var next = ThisMonth.AddMonths(1);
        var part = await ItemsAsync("MinimumBalance", next, "primary");
        var rows = Rows(part);
        // Parte do saldo de hoje; a vencida continua descontada e o salário que só chega depois do menor saldo não aparece.
        Assert.Equal(("Saldo de hoje pelos lançamentos", "2179.85", "StartingBalance"), rows[0]);
        Assert.Contains(("Conta vencida", "-80.00", "Planned"), rows);
        Assert.Contains(("Reserva PJ", "-150.00", "PlannedTransfer"), rows);
        Assert.Contains(("Reforma", "-2500.00", "Planned"), rows);
        Assert.All(part.GetProperty("items").EnumerateArray(), i => Assert.False(string.IsNullOrEmpty(Text(i, "date"))));

        // No consolidado, transferência entre contas do orçamento não é compromisso.
        Assert.DoesNotContain(Rows(await ItemsAsync("Obligations", next, "all")), r => r.Kind == "PlannedTransfer");
    }

    [Fact]
    public async Task TheIncomeCommitmentCountsEachInstallmentOnceAndItsItemsExplainIt()
    {
        await ArrangeAsync("indicadores-renda");
        var loan = await PostAsync("categories", new { name = "Financiamento", type = "Expense" });
        for (var back = 1; back <= 3; back++)
        {
            await TransactionAsync("Income", "4000.00", ThisMonth.AddMonths(-back).AddDays(1), "Cliente mensal", _pj);
            var sent = await SendWithCsrfAsync(HttpMethod.Post, $"{_root}/transfers", _session,
                new { sourceAccountId = _pj, destinationAccountId = _pf, amount = 1000m, transferDate = ThisMonth.AddMonths(-back).AddDays(2), description = "Repasse" });
            Assert.True(sent.IsSuccessStatusCode, await sent.Content.ReadAsStringAsync());
        }
        await PostAsync("transactions", new { accountId = _pf, categoryId = loan, type = "Expense", amount = "400.00", transactionDate = ThisMonth, description = "Parcela do carro" });
        await PostAsync("planned-transactions", new { accountId = _pj, categoryId = loan, type = "Expense", amount = "200.00", dueDate = ThisMonth.AddMonths(1).AddDays(3), description = "Capital de giro" });

        // As duas parcelas do notebook caem em meses seguidos: no conjunto dos meses, cada uma aparece uma única vez.
        var notebook = new List<string>();
        foreach (var offset in new[] { 0, 1, 2, 3 })
        {
            var month = ThisMonth.AddMonths(offset);
            foreach (var (scope, income, account) in new[] { ("all", "4000.00", (Guid?)null), ("primary", "1000.00", null), ("account", "4000.00", _pj) })
            {
                var commitment = At(await GetAsync($"financial-dashboard/overview?{Query(month, scope, account)}"), "incomeCommitment");
                Assert.Equal(income, Text(commitment, "monthlyIncome"));
                var part = await ItemsAsync("IncomeCommitment", month, scope, account);
                AssertExplains(part, Text(commitment, "committed"), $"{scope} {offset}");
                var expected = decimal.Round(decimal.Parse(Text(commitment, "committed")!, CultureInfo.InvariantCulture) * 100m / decimal.Parse(income, CultureInfo.InvariantCulture), 1, MidpointRounding.AwayFromZero);
                Assert.Equal(expected.ToString("0.0", CultureInfo.InvariantCulture), Text(commitment, "percent"));
                if (scope == "all") notebook.AddRange(Rows(part).Where(r => r.Kind == "CardInstallment").Select(r => r.Description));
                Assert.Equal(offset == 0 && scope != "account", Rows(part).Contains(("Parcela do carro", "400.00", "Financing")));
                Assert.Equal(offset == 1 && scope != "primary", Rows(part).Contains(("Capital de giro", "200.00", "Financing")));
            }
        }
        Assert.Equal(["Notebook (1/2)", "Notebook (2/2)"], notebook);
    }

    [Fact]
    public async Task WithoutTheIndicatorTheItemsSaySoInsteadOfShowingZero()
    {
        await ArrangeAsync("indicadores-ausentes");
        foreach (var code in new[] { "OverdraftCost", "EssentialSpending", "OwnFunds" })
        {
            var part = await ItemsAsync(code, ThisMonth, "primary");
            Assert.Equal(("Partial", 0), (Text(part, "state"), part.GetProperty("items").GetArrayLength()));
            Assert.Equal(["OfficialTotalUnavailable"], part.GetProperty("reasons").EnumerateArray().Select(r => r.GetString()));
        }
    }
}
