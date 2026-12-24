using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Saldo360.Domain.Common;
using Saldo360.Tests.Support;

namespace Saldo360.Tests.Api;

/// <summary>FINUX-64: reserva de emergência em meses de despesa essencial. O valor acompanha a média dos três meses fechados; sem a média, vale o último valor salvo.</summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "CORE")]
[Trait("Area", "Goals")]
[Trait("Dependency", "PostgreSQL")]
public sealed class ReserveTargetTests(PostgresFixture postgres) : PostgresApiTestBase(postgres)
{
    private static DateOnly Today => BusinessCalendar.Today(DateTimeOffset.UtcNow);
    private static DateOnly Month => new(Today.Year, Today.Month, 1);

    private sealed record IdDto(Guid Id);
    private sealed record Setup(string Session, Guid Workspace, Guid Account, Guid Essential)
    {
        public string Root => $"/api/financial-workspaces/{Workspace}";
        public string Goals => $"{Root}/financial-goals";
    }

    private async Task<Setup> ArrangeAsync(string user, bool history = true)
    {
        var session = await SignInAsync(user);
        var workspace = (await CreateWorkspaceAsync(session)).Id;
        var s = new Setup(session, workspace, Guid.Empty, Guid.Empty);
        s = s with
        {
            Account = await PostAsync(s, "accounts", new { name = "Conta PF", type = "Checking", financialScope = "PF", isPrimary = true, openingBalance = "9000.00", openingBalanceDate = Month.AddMonths(-4) }),
            Essential = await PostAsync(s, "categories", new { name = "Mercado", type = "Expense" }),
        };
        if (!history) return s;
        await MarkAsync(s, true);
        foreach (var back in new[] { 1, 2, 3 }) await SpendAsync(s, "100.00", back);
        return s;
    }

    private async Task<Guid> PostAsync(Setup s, string path, object body)
    {
        var response = await SendWithCsrfAsync(HttpMethod.Post, $"{s.Root}/{path}", s.Session, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await ReadAsync<IdDto>(response)).Id;
    }

    private Task<Guid> SpendAsync(Setup s, string amount, int monthsBack) => PostAsync(s, "transactions",
        new { accountId = s.Account, categoryId = s.Essential, type = "Expense", amount, transactionDate = Month.AddMonths(-monthsBack).AddDays(9), description = "Mercado" });

    private async Task MarkAsync(Setup s, bool isEssential) =>
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(HttpMethod.Put, $"{s.Root}/categories/{s.Essential}", s.Session, new { name = "Mercado", isActive = true, isEssential })).StatusCode);

    private static object Reserve(int? months, string? amount = null, string name = "Reserva", string type = "EmergencyFund") =>
        new { name, goalType = type, targetAmount = amount, targetMonths = months, priority = "High" };

    private async Task<JsonElement> GetAsync(Setup s, string url)
    {
        var response = await SendAsync(HttpMethod.Get, url, s.Session);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static (int? Months, string? Amount, string? Basis, string? Reason) Target(JsonElement goal) =>
        (goal.GetProperty("targetMonths").ValueKind == JsonValueKind.Null ? null : goal.GetProperty("targetMonths").GetInt32(), goal.GetProperty("targetAmount").GetString(),
            goal.GetProperty("targetBasis").GetString(), goal.GetProperty("targetBasisReason").GetString());

    [Fact]
    public async Task TheTargetInMonthsFollowsTheEssentialAverageInTheListTheProgressAndTheOverview()
    {
        var s = await ArrangeAsync("reserve-follows");
        var id = await PostAsync(s, "financial-goals", Reserve(6));
        await PostAsync(s, $"financial-goals/{id}/contributions", new { operationId = Guid.NewGuid(), financialAccountId = s.Account, amount = "300.00", effectiveDate = Today });
        Assert.Equal((6, "600.00", "Current", null), Target(await GetAsync(s, $"{s.Goals}/{id}")));

        // A média sobe de 100 para 150: seis meses passam a valer 900 sem ninguém editar o objetivo.
        await SpendAsync(s, "150.00", 1);
        Assert.Equal((6, "900.00", "Current", null), Target((await GetAsync(s, s.Goals)).EnumerateArray().Single()));
        var progress = await GetAsync(s, $"{s.Goals}/{id}/progress");
        Assert.Equal(("900.00", "300.00", "600.00"), (progress.GetProperty("targetAmount").GetString(), progress.GetProperty("allocatedAmount").GetString(), progress.GetProperty("remainingToTarget").GetString()));
        // 300 de 900 não é um percentual exato.
        Assert.Equal("33.33", progress.GetProperty("progressPercentage").GetString());
        var overview = await GetAsync(s, $"{s.Root}/financial-dashboard/overview");
        var fund = overview.GetProperty("goals").GetProperty("emergencyFund");
        Assert.Equal((6, "900.00", "Current"), (fund.GetProperty("targetMonths").GetInt32(), fund.GetProperty("target").GetString(), fund.GetProperty("targetBasis").GetString()));
        // A base publicada é a mesma da Saúde financeira.
        var basis = await GetAsync(s, $"{s.Goals}/reserve-base");
        Assert.Equal("150.00", basis.GetProperty("monthlyAverage").GetString());
        Assert.Equal(overview.GetProperty("essentials").GetProperty("monthlyAverage").GetString(), basis.GetProperty("monthlyAverage").GetString());
        Assert.Equal(3, basis.GetProperty("months").GetArrayLength());
        // Ler não grava: o valor salvo continua o da criação.
        await using var db = Db();
        Assert.Equal(600.00m, (await db.FinancialGoals.AsNoTracking().SingleAsync()).TargetAmount);
    }

    [Fact]
    public async Task WithoutTheAverageTheLastSavedAmountStaysWithTheReasonAndOnlyTheSameMonthsCanBeKept()
    {
        var s = await ArrangeAsync("reserve-saved");
        var id = await PostAsync(s, "financial-goals", Reserve(6));
        await MarkAsync(s, false);

        Assert.Equal((6, "600.00", "Saved", "NoEssentialCategories"), Target(await GetAsync(s, $"{s.Goals}/{id}")));
        var renamed = await SendWithCsrfAsync(HttpMethod.Put, $"{s.Goals}/{id}", s.Session, Reserve(6, name: "Colchão"));
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        Assert.Equal((6, "600.00", "Saved", "NoEssentialCategories"), Target(await GetAsync(s, $"{s.Goals}/{id}")));
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync(HttpMethod.Put, $"{s.Goals}/{id}", s.Session, Reserve(12))).StatusCode);

        // Voltar ao valor fixo é sempre possível.
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(HttpMethod.Put, $"{s.Goals}/{id}", s.Session, Reserve(null, "5000.00"))).StatusCode);
        Assert.Equal((null, "5000.00", null, null), Target(await GetAsync(s, $"{s.Goals}/{id}")));
    }

    [Fact]
    public async Task ACompletedGoalKeepsTheAmountOfTheDayItWasCompleted()
    {
        var s = await ArrangeAsync("reserve-completed");
        var id = await PostAsync(s, "financial-goals", Reserve(3));
        await SpendAsync(s, "150.00", 1);
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(HttpMethod.Post, $"{s.Goals}/{id}/complete", s.Session)).StatusCode);

        await SpendAsync(s, "300.00", 2);

        Assert.Equal((3, "450.00", null, null), Target(await GetAsync(s, $"{s.Goals}/{id}")));
    }

    [Fact]
    public async Task AnInvalidTargetInMonthsIsRejectedAndNothingIsCreated()
    {
        var s = await ArrangeAsync("reserve-invalid");
        async Task Rejected(object body, string field)
        {
            var response = await SendWithCsrfAsync(HttpMethod.Post, s.Goals, s.Session, body);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.True(JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("errors").TryGetProperty(field, out _), field);
        }
        await Rejected(Reserve(0), "targetMonths");
        await Rejected(Reserve(37), "targetMonths");
        await Rejected(Reserve(6, "1000.00"), "targetAmount");
        await Rejected(Reserve(6, type: "Travel"), "targetMonths");
        await Rejected(Reserve(null), "targetAmount");
        await MarkAsync(s, false);
        await Rejected(Reserve(6), "targetMonths");

        await using var db = Db();
        Assert.Equal(0, await db.FinancialGoals.CountAsync());
    }

    [Fact]
    public async Task TheBaseIsHiddenFromSomeoneOutsideTheWorkspace()
    {
        var s = await ArrangeAsync("reserve-owner", history: false);
        var outsider = await SignInAsync("reserve-outsider");
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"{s.Goals}/reserve-base", outsider)).StatusCode);
        Assert.Equal("NoEssentialCategories", (await GetAsync(s, $"{s.Goals}/reserve-base")).GetProperty("reasons")[0].GetString());
    }
}
