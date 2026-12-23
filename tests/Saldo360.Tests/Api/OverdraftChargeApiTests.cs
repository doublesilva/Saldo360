using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Saldo360.Domain.Common;
using Saldo360.Tests.Support;

namespace Saldo360.Tests.Api;

/// <summary>Juros e IOF estimados do cheque especial, ponta a ponta: cadastro da taxa, projeção do saldo, Visão Geral e substituição pelo débito real. Nenhuma leitura cria lançamento.</summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "CORE")]
[Trait("Area", "Planning")]
[Trait("Dependency", "PostgreSQL")]
public sealed class OverdraftChargeApiTests(PostgresFixture postgres) : PostgresApiTestBase(postgres, Today)
{
    private static readonly DateOnly Today = new(2026, 12, 15);
    private sealed record IdDto(Guid Id);
    private sealed record Setup(string Session, string Root, Guid Pf, Guid Expense);

    private static decimal Num(JsonElement element, string name) => decimal.Parse(element.GetProperty(name).GetString()!, CultureInfo.InvariantCulture);

    private static object AccountBody(string? rate, int? day, string type = "Checking") => new
    {
        name = "Itaú PF", type, financialScope = "PF", isPrimary = true, openingBalance = "-9000.00", openingBalanceDate = "2026-10-01", overdraftLimit = "16100.00",
        overdraftMonthlyRate = rate, overdraftInterestDay = day,
    };

    private async Task<Setup> ArrangeAsync(string user, string? rate = "8.00", int? day = 15)
    {
        var session = await SignInAsync(user);
        var root = $"/api/financial-workspaces/{(await CreateWorkspaceAsync(session)).Id}";
        async Task<Guid> Create(string path, object body) => (await JsonAsync(await SendWithCsrfAsync(HttpMethod.Post, $"{root}/{path}", session, body), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        return new(session, root, await Create("accounts", AccountBody(rate, day)), await Create("categories", new { name = "Despesas", type = "Expense" }));
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private async Task<JsonElement> GetAsync(Setup s, string path) => await JsonAsync(await SendAsync(HttpMethod.Get, $"{s.Root}/{path}", s.Session));

    private Task<JsonElement> BalancesAsync(Setup s, bool consolidated = false) =>
        GetAsync(s, "financial-calendar/balances?from=2026-12-15&through=2027-01-31" + (consolidated ? "" : $"&accountId={s.Pf}"));

    private static List<(string Kind, string Date, string Amount)> Charges(JsonElement balances) => balances.GetProperty("projectedOverdraftCharges").EnumerateArray()
        .Select(c => (c.GetProperty("kind").GetString()!, c.GetProperty("date").GetString()!, c.GetProperty("amount").GetString()!)).ToList();

    private static string? Closing(JsonElement balances, string date) =>
        balances.GetProperty("days").EnumerateArray().Single(d => d.GetProperty("date").GetString() == date).GetProperty("closingBalance").GetString();

    [Fact]
    public async Task RateOnTheAccount_PutsTheEstimatedChargesInTheProjectedBalance_OnceInEachView()
    {
        var s = await ArrangeAsync("od01");
        List<(string, string, string)> expected = [("Interest", "2026-12-15", "720.00"), ("Iof", "2027-01-05", "26.62"), ("Interest", "2027-01-15", "804.23")];

        var account = await BalancesAsync(s);
        Assert.Equal(expected, Charges(account));
        Assert.Equal("-9720.00", Closing(account, "2026-12-15"));
        Assert.Equal("-10550.85", Closing(account, "2027-01-31"));

        // No consolidado os encargos vêm da conta e contam uma vez só.
        var consolidated = await BalancesAsync(s, consolidated: true);
        Assert.Equal(expected, Charges(consolidated));
        Assert.Equal("-10550.85", Closing(consolidated, "2027-01-31"));

        var months = (await GetAsync(s, $"financial-calendar/monthly-projection?from=2026-12&months=2&accountId={s.Pf}")).GetProperty("months").EnumerateArray().ToList();
        Assert.Equal([720.00m, 830.85m], months.Select(m => Num(m, "projectedOverdraftCharges")));
        Assert.Equal([720.00m, 830.85m], months.Select(m => Num(m, "pendingExpense")));
        Assert.Equal([720.00m, 1550.85m], months.Select(m => Num(m, "accumulatedOverdraftCharges")));

        await using var db = Db();
        Assert.Empty(await db.FinancialTransactions.ToListAsync());
        Assert.Empty(await db.FinancialPlannedTransactions.ToListAsync());
    }

    [Fact]
    public async Task WithoutTheRate_NothingIsEstimated()
    {
        var balances = await BalancesAsync(await ArrangeAsync("od02", null, null));
        Assert.Empty(Charges(balances));
        Assert.Equal("-9000.00", Closing(balances, "2027-01-31"));
    }

    [Theory]
    [InlineData("od03", true)]
    [InlineData("od04", false)]
    public async Task ARegisteredChargeReplacesTheEstimate_InsteadOfAddingToIt(string user, bool realized)
    {
        var s = await ArrangeAsync(user);
        object body = realized
            ? new { accountId = s.Pf, categoryId = s.Expense, type = "Expense", amount = "715.30", transactionDate = "2026-12-15", description = "Saída JUROS LIMITE DA CONTA" }
            : new { accountId = s.Pf, categoryId = s.Expense, type = "Expense", amount = "715.30", dueDate = "2026-12-15", description = "Juros do limite" };
        await JsonAsync(await SendWithCsrfAsync(HttpMethod.Post, $"{s.Root}/{(realized ? "transactions" : "planned-transactions")}", s.Session, body), HttpStatusCode.Created);

        var balances = await BalancesAsync(s);
        Assert.DoesNotContain(Charges(balances), c => c.Date == "2026-12-15");
        Assert.Equal("-9715.30", Closing(balances, "2026-12-15"));
        Assert.Contains(Charges(balances), c => c.Date == "2027-01-15");
    }

    // ---- FINUX-43: saída em faixa ---------------------------------------------------------------------------------------------------------------------

    private static (string?, string?, string?)? Scenario(JsonElement outlook, string name) => outlook.GetProperty(name) is { ValueKind: JsonValueKind.Object } s
        ? (s.GetProperty("exitMonth").GetString(), s.GetProperty("deepestMonth").GetString(), s.GetProperty("deepestUsed").GetString()) : null;

    [Fact]
    public async Task TheExitIsARange_FromTheKnownCommitmentsToTheBudgetTargets_AndReadingWritesNothing()
    {
        var s = await ArrangeAsync("od-faixa", null, null);
        var income = (await JsonAsync(await SendWithCsrfAsync(HttpMethod.Post, $"{s.Root}/categories", s.Session, new { name = "Receitas", type = "Income" }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        for (var month = 1; month <= 11; month++)
            await JsonAsync(await SendWithCsrfAsync(HttpMethod.Post, $"{s.Root}/planned-transactions", s.Session,
                new { accountId = s.Pf, categoryId = income, type = "Income", amount = "4000.00", dueDate = $"2027-{month:00}-10", description = "Receita prevista" }), HttpStatusCode.Created);
        Task<JsonElement> Outlook(Guid account) => GetAsync(s, $"monthly-plan/overdraft-outlook?accountId={account}");

        // Sem metas: uma data só, com o motivo. −9.000 + 4.000 por mês: abril é o primeiro mês positivo do início ao fim.
        var alone = await Outlook(s.Pf);
        Assert.Equal(("2027-04", "2026-12", "9000.00"), Scenario(alone, "known"));
        Assert.Equal(("NotDefined", (object?)null, 12, false), (alone.GetProperty("targetsState").GetString(), Scenario(alone, "targets"), alone.GetProperty("horizonMonths").GetInt32(), alone.GetProperty("chargesIncluded").GetBoolean()));

        // Metas de 1.500 por mês (500 nos cartões): o gasto extra acumulado leva a saída para junho.
        foreach (var (target, amount) in new[] { ("AllCards", 500m), ("TotalExpenses", 1500m) })
            await JsonAsync(await SendWithCsrfAsync(HttpMethod.Post, $"{s.Root}/budgets/effective/changes", s.Session, new { competence = "2026-12", target, mode = "ThisAndNext", action = "Set", amount }));
        await using var db = Db();
        var before = (await db.FinancialTransactions.CountAsync(), await db.FinancialPlannedTransactions.CountAsync(), await db.FinancialBudgets.CountAsync(), await db.FinancialBudgetRuleChanges.CountAsync());
        var range = await Outlook(s.Pf);
        Assert.Equal(Scenario(alone, "known"), Scenario(range, "known"));
        Assert.Equal(("2027-06", "2027-01", "10790.34"), Scenario(range, "targets")); // 9.000 + 1.000 de dezembro + 500 de cartão + 9 dias de 32,26, antes da receita do dia 10
        Assert.Equal(("Applied", 0), (range.GetProperty("targetsState").GetString(), range.GetProperty("monthsWithoutTargets").GetArrayLength()));
        Assert.Equal(before, (await db.FinancialTransactions.CountAsync(), await db.FinancialPlannedTransactions.CountAsync(), await db.FinancialBudgets.CountAsync(), await db.FinancialBudgetRuleChanges.CountAsync()));

        // As metas são da conta PF principal: outra conta tem só o cenário conhecido. Orçamento de outra pessoa não é encontrado.
        var other = (await JsonAsync(await SendWithCsrfAsync(HttpMethod.Post, $"{s.Root}/accounts", s.Session, new { name = "Conta B", type = "Checking", financialScope = "PF", openingBalance = "-50.00", openingBalanceDate = "2026-10-01" }),
            HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var second = await Outlook(other);
        Assert.Equal(("OtherAccount", (object?)null), (second.GetProperty("targetsState").GetString(), Scenario(second, "targets")));
        Assert.Equal((null, "2026-12", "50.00"), Scenario(second, "known")); // sem saída nos 12 meses
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"{s.Root}/monthly-plan/overdraft-outlook?accountId={s.Pf}", await SignInAsync("od-faixa-outro"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"{s.Root}/monthly-plan/overdraft-outlook?accountId={Guid.NewGuid()}", s.Session)).StatusCode);
    }

    [Fact]
    public async Task TheEstimatedChargesFollowTheKnownScenario()
    {
        var s = await ArrangeAsync("od-faixa-juros");
        var outlook = await GetAsync(s, $"monthly-plan/overdraft-outlook?accountId={s.Pf}");
        var last = (await GetAsync(s, $"financial-calendar/monthly-projection?from=2026-12&months=12&accountId={s.Pf}")).GetProperty("months").EnumerateArray().Last();
        Assert.True(outlook.GetProperty("chargesIncluded").GetBoolean());
        Assert.Equal(last.GetProperty("accumulatedOverdraftCharges").GetString(), outlook.GetProperty("charges").GetString()); // sem saída: o horizonte todo
    }

    /// <summary>FINUX-58: até as metas, a Projeção soma os juros do uso a mais do limite como a Visão Geral, em qualquer início ou horizonte; o mês avaliado por conta tem o mesmo saldo.</summary>
    [Fact]
    public async Task TheProjectionUpToTheTargets_IncludesTheExtraCharges_LikeTheOverview_WhateverTheHorizon()
    {
        var s = await ArrangeAsync("od-projecao");
        await JsonAsync(await SendWithCsrfAsync(HttpMethod.Post, $"{s.Root}/accounts", s.Session, new { name = "Itaú PJ", type = "Checking", financialScope = "PJ", openingBalance = "0.00", openingBalanceDate = "2026-10-01" }), HttpStatusCode.Created);
        foreach (var (target, amount) in new[] { ("AllCards", 500m), ("TotalExpenses", 600m) }) // 100 fora dos cartões: menos que os juros
            await JsonAsync(await SendWithCsrfAsync(HttpMethod.Post, $"{s.Root}/budgets/effective/changes", s.Session, new { competence = "2026-12", target, mode = "ThisAndNext", action = "Set", amount }));
        async Task<List<JsonElement>> Projection(string from, int months, string scenario) => (await GetAsync(s, $"monthly-plan/projection?from={from}&months={months}")).GetProperty("scenarios").EnumerateArray()
            .Single(x => x.GetProperty("name").GetString() == scenario).GetProperty("months").EnumerateArray().ToList();

        var year = await Projection("2026-12", 12, "Ceilings");
        var outlook = await GetAsync(s, $"monthly-plan/overdraft-outlook?accountId={s.Pf}");
        // Sem receitas o saldo só cai: o ponto mais fundo da Visão Geral é o último dia do horizonte.
        Assert.Equal((null, "2027-11", year[11].GetProperty("overdraft").GetProperty("usedEnd").GetString()), Scenario(outlook, "targets"));
        Assert.Contains(year, m => Num(m.GetProperty("pf"), "extraOverdraftCharges") > 0m);
        for (var i = 0; i < 12; i++)
        {
            var pf = year[i].GetProperty("pf");
            Assert.Equal(Num(pf, "closing") - Num(pf, "opening"), Num(pf, "result"));
            if (i > 0) Assert.Equal(year[i - 1].GetProperty("pf").GetProperty("closing").GetString(), pf.GetProperty("opening").GetString());
        }
        foreach (var (from, skip) in new[] { ("2026-12", 0), ("2027-03", 3) })
        {
            var shorter = await Projection(from, 6, "Ceilings");
            for (var i = 0; i < 6; i++) Assert.Equal(year[skip + i].GetProperty("pf").GetRawText(), shorter[i].GetProperty("pf").GetRawText());
        }

        // Avaliação da mesma conta no mesmo horizonte: saldo, variação e limite usado iguais aos do cenário já conhecido. O padrão continua em seis meses.
        var known = await Projection("2027-03", 12, "Current");
        var rated = (await GetAsync(s, $"monthly-plan/six-months?from=2027-03&months=12&scope=account&accountId={s.Pf}")).GetProperty("months").EnumerateArray().ToList();
        Assert.Equal(known.Select(m => (m.GetProperty("pf").GetProperty("closing").GetString(), m.GetProperty("pf").GetProperty("result").GetString(), m.GetProperty("overdraft").GetProperty("usedEnd").GetString())),
            rated.Select(m => (m.GetProperty("closingBalance").GetString(), m.GetProperty("balanceChange").GetString(), m.GetProperty("overdraftUsed").GetString())));
        Assert.Equal(6, (await GetAsync(s, "monthly-plan/six-months?from=2027-03")).GetProperty("months").GetArrayLength());
        Assert.Equal(33, (await GetAsync(s, "monthly-plan/six-months?from=2027-03&months=36")).GetProperty("months").GetArrayLength()); // 36 meses desde o corrente
        foreach (var invalid in new[] { "months=0", "months=37", "months=1&from=2029-12" })
            Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Get, $"{s.Root}/monthly-plan/six-months?{invalid}", s.Session)).StatusCode);
    }

    // ---- FINUX-61: plano de saída ---------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheExitPlan_IsSavedAsCalculated_FollowedMonthByMonth_AndReplacedOrEndedWithoutTouchingTheMoney()
    {
        var s = await ArrangeAsync("od-plano");
        var income = (await JsonAsync(await SendWithCsrfAsync(HttpMethod.Post, $"{s.Root}/categories", s.Session, new { name = "Receitas", type = "Income" }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        for (var month = 1; month <= 11; month++)
            await JsonAsync(await SendWithCsrfAsync(HttpMethod.Post, $"{s.Root}/planned-transactions", s.Session,
                new { accountId = s.Pf, categoryId = income, type = "Income", amount = "4000.00", dueDate = $"2027-{month:00}-10", description = "Receita prevista" }), HttpStatusCode.Created);
        foreach (var (target, amount) in new[] { ("AllCards", 500m), ("TotalExpenses", 1500m) })
            await JsonAsync(await SendWithCsrfAsync(HttpMethod.Post, $"{s.Root}/budgets/effective/changes", s.Session, new { competence = "2026-12", target, mode = "ThisAndNext", action = "Set", amount }));
        var url = $"{s.Root}/monthly-plan/overdraft-exit-plan"; var query = $"?accountId={s.Pf}";
        Task<HttpResponseMessage> Save(string exit, string? reduction, string? session = null) =>
            SendWithCsrfAsync(HttpMethod.Post, url, session ?? s.Session, new { accountId = s.Pf, exitMonth = exit, monthlyReduction = reduction });

        var plan = await JsonAsync(await SendAsync(HttpMethod.Get, url, s.Session)); // sem conta: a PF principal
        Assert.Equal(s.Pf, plan.GetProperty("accountId").GetGuid());
        var outlook = await GetAsync(s, $"monthly-plan/overdraft-outlook{query}");
        Assert.Equal(("Ready", "Targets", "2027-01", true), (plan.GetProperty("state").GetString(), plan.GetProperty("basis").GetString(), plan.GetProperty("startMonth").GetString(), plan.GetProperty("chargesIncluded").GetBoolean()));
        Assert.Equal(Scenario(outlook, "targets")!.Value.Item1, plan.GetProperty("naturalExit").GetString()); // mesma saída da Visão Geral
        Assert.Equal(JsonValueKind.Null, plan.GetProperty("saved").ValueKind);
        var options = plan.GetProperty("options").EnumerateArray().ToList();
        Assert.Equal("2027-02", options[0].GetProperty("exitMonth").GetString());
        Assert.Equal("Unfeasible", options[0].GetProperty("fit").GetString());
        var reductions = options.Select(o => Num(o, "monthlyReduction")).ToList();
        Assert.Equal(reductions.OrderDescending(), reductions);          // quanto mais prazo, menor a redução
        var chosen = options[^1];
        Assert.NotEqual("Unfeasible", chosen.GetProperty("fit").GetString());
        Assert.True(Num(chosen, "interestSaved") > 0m);
        var (exit, reduction) = (chosen.GetProperty("exitMonth").GetString()!, chosen.GetProperty("monthlyReduction").GetString()!);

        // Inviável, fora das opções ou com valor diferente do calculado: nada é gravado. Outra pessoa não encontra a conta.
        Assert.Equal(HttpStatusCode.BadRequest, (await Save("2027-02", options[0].GetProperty("monthlyReduction").GetString())).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Save("2030-01", "1.00")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Save(exit, "1.00")).StatusCode);
        var stranger = await SignInAsync("od-plano-outro");
        Assert.Equal(HttpStatusCode.NotFound, (await Save(exit, reduction, stranger)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, url + query, stranger)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithCsrfAsync(HttpMethod.Delete, url + query, stranger)).StatusCode);
        await using var db = Db();
        Assert.Equal(0, await db.OverdraftExitPlans.CountAsync());
        var before = (await db.FinancialTransactions.CountAsync(), await db.FinancialPlannedTransactions.CountAsync(), await db.FinancialBudgetRuleChanges.CountAsync());

        var saved = (await JsonAsync(await Save(exit, reduction))).GetProperty("saved");
        Assert.Equal((exit, reduction, "2026-12-15"), (saved.GetProperty("exitMonth").GetString(), saved.GetProperty("monthlyReduction").GetString(), saved.GetProperty("savedOn").GetString()));
        var months = saved.GetProperty("months").EnumerateArray().ToList();
        Assert.Equal("2027-01", months[0].GetProperty("competence").GetString());
        Assert.Equal((exit, "0.00"), (months[^1].GetProperty("competence").GetString(), months[^1].GetProperty("plannedUsed").GetString()));
        Assert.All(months, m => Assert.Equal(("Upcoming", (string?)null), (m.GetProperty("state").GetString(), m.GetProperty("actualUsed").GetString())));

        // Salvar de novo encerra o anterior; encerrar não apaga nada. Nenhum lançamento, previsão ou meta muda.
        await JsonAsync(await Save(exit, reduction));
        Assert.Equal((2, 1), (await db.OverdraftExitPlans.CountAsync(), await db.OverdraftExitPlans.CountAsync(p => p.EndedAt == null)));
        var ended = await JsonAsync(await SendWithCsrfAsync(HttpMethod.Delete, url + query, s.Session));
        Assert.Equal(JsonValueKind.Null, ended.GetProperty("saved").ValueKind);
        Assert.Equal((2, 0), (await db.OverdraftExitPlans.CountAsync(), await db.OverdraftExitPlans.CountAsync(p => p.EndedAt == null)));
        Assert.Equal(before, (await db.FinancialTransactions.CountAsync(), await db.FinancialPlannedTransactions.CountAsync(), await db.FinancialBudgetRuleChanges.CountAsync()));
    }

    [Fact]
    public async Task TheSavedPlan_ComparesEachClosedMonthWithTheRealBalance_AndOnlyFollowsTheCurrentOne()
    {
        var s = await ArrangeAsync("od-plano-real", null, null);
        // Combinado em setembro: 8.500 em outubro, 9.000 em novembro, 7.000 em dezembro e a saída em janeiro. A conta está em −9.000 desde outubro.
        await using (var db = Db())
        {
            db.OverdraftExitPlans.Add(Saldo360.Domain.Accounts.OverdraftExitPlan.Create(Guid.Parse(s.Root.Split('/')[^1]), s.Pf, new(2026, 10, 1), new(2027, 1, 1), 2000m, null, "Known",
                [-8500m, -9000m, -7000m, 0m], new DateTimeOffset(2026, 9, 20, 12, 0, 0, TimeSpan.Zero)));
            await db.SaveChangesAsync();
        }
        var plan = await GetAsync(s, $"monthly-plan/overdraft-exit-plan?accountId={s.Pf}");
        Assert.Equal([("8500.00", "9000.00", "500.00", "Behind"), ("9000.00", "9000.00", "0.00", "Done"), ("7000.00", "9000.00", null, "InProgress"), ("0.00", null, null, "Upcoming")],
            plan.GetProperty("saved").GetProperty("months").EnumerateArray().Select(m => (m.GetProperty("plannedUsed").GetString(), m.GetProperty("actualUsed").GetString(), m.GetProperty("difference").GetString(), m.GetProperty("state").GetString())));
        // Sem metas e sem receita: reduz do já conhecido, que é nada. Todo prazo é inviável, e a tela diz isso.
        Assert.Equal(("Known", (string?)null), (plan.GetProperty("basis").GetString(), plan.GetProperty("naturalExit").GetString()));
        Assert.All(plan.GetProperty("options").EnumerateArray(), o => Assert.Equal("Unfeasible", o.GetProperty("fit").GetString()));
    }

    private static JsonElement Cost(JsonElement overview) => overview.GetProperty("decision").GetProperty("overdraftCost");

    private static (string?, string?, string?, string?, string?) Parts(JsonElement cost) => (cost.GetProperty("state").GetString(), cost.GetProperty("total").GetString(),
        cost.GetProperty("debited").GetString(), cost.GetProperty("registered").GetString(), cost.GetProperty("estimated").GetString());

    [Fact]
    public async Task TheMonthCost_KeepsTheInterestAfterTheRealDebit_AndMatchesTheProjection()
    {
        var s = await ArrangeAsync("od-custo");
        Task<JsonElement> Overview(string month, string scope = "") => GetAsync(s, $"financial-dashboard/overview?competence={month}&{(scope.Length > 0 ? scope : $"scope=account&accountId={s.Pf}")}");
        Assert.Equal(("Calculated", "720.00", "0.00", "0.00", "720.00"), Parts(Cost(await Overview("2026-12"))));
        // Janeiro: IOF 26,62 e juros 804,23, os mesmos da projeção mensal.
        var january = Cost(await Overview("2027-01"));
        Assert.Equal(("Calculated", "830.85", "0.00", "0.00", "830.85"), Parts(january));
        Assert.Equal(("804.23", "26.62", "2027-01-05"), (january.GetProperty("interest").GetString(), january.GetProperty("iof").GetString(), january.GetProperty("nextDebitDate").GetString()));

        // Previsto pelo usuário: valor conhecido, ainda por debitar. Conta uma vez, sem a estimativa do ciclo.
        var planned = new { accountId = s.Pf, categoryId = s.Expense, type = "Expense", amount = "715.30", dueDate = "2026-12-15", description = "Juros do limite" };
        var id = (await JsonAsync(await SendWithCsrfAsync(HttpMethod.Post, $"{s.Root}/planned-transactions", s.Session, planned), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        Assert.Equal(("Calculated", "715.30", "0.00", "715.30", "0.00"), Parts(Cost(await Overview("2026-12"))));
        await using (var db = Db()) await db.FinancialPlannedTransactions.Where(p => p.Id == id).ExecuteDeleteAsync();

        // Debitado pelo banco: continua sendo custo do mês, em conta única e no consolidado.
        await JsonAsync(await SendWithCsrfAsync(HttpMethod.Post, $"{s.Root}/transactions", s.Session, new
        {
            accountId = s.Pf, categoryId = s.Expense, type = "Expense", amount = "715.30", transactionDate = "2026-12-15", description = "Saída JUROS LIMITE DA CONTA",
        }), HttpStatusCode.Created);
        foreach (var scope in new[] { "", "scope=all" })
        {
            var cost = Cost(await Overview("2026-12", scope));
            Assert.Equal(("Calculated", "715.30", "715.30", "0.00", "0.00"), Parts(cost));
            Assert.Equal(JsonValueKind.Null, cost.GetProperty("nextDebitDate").ValueKind);
        }

        // FINUX-17: o custo abre os encargos que o formam, com data e a marca do que ainda é estimativa.
        async Task<JsonElement> Items(string month) => await GetAsync(s, $"financial-dashboard/composition-items?competence={month}&scope=account&accountId={s.Pf}&code=OverdraftCost");
        var debited = await Items("2026-12");
        Assert.Equal(("Complete", "715.30", "715.30"), (debited.GetProperty("state").GetString(), debited.GetProperty("total").GetString(), debited.GetProperty("official").GetString()));
        Assert.Equal(("OverdraftDebited", "2026-12-15", false), (debited.GetProperty("items")[0].GetProperty("kind").GetString(), debited.GetProperty("items")[0].GetProperty("date").GetString(),
            debited.GetProperty("items")[0].GetProperty("estimated").GetBoolean()));
        var estimated = await Items("2027-01");
        Assert.Equal("Complete", estimated.GetProperty("state").GetString());
        Assert.Equal(["IOF do cheque especial", "Juros do cheque especial"], estimated.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("description").GetString()));
        Assert.All(estimated.GetProperty("items").EnumerateArray(), i => Assert.True(i.GetProperty("estimated").GetBoolean()));
    }

    [Fact]
    public async Task TheMonthCost_UsesTheConfirmedAmountOfAPlannedCharge_LikeTheBalance()
    {
        var s = await ArrangeAsync("od-custo-confirmado");
        var recurrence = (await JsonAsync(await SendWithCsrfAsync(HttpMethod.Post, $"{s.Root}/recurrences", s.Session, new
        {
            accountId = s.Pf, categoryId = s.Expense, type = "Expense", description = "Juros do limite", amount = 700m, isEstimated = true, frequency = "Monthly", interval = 1, startDate = "2026-12-15", dayOfMonth = 15,
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await JsonAsync(await SendWithCsrfAsync(HttpMethod.Put, $"{s.Root}/recurrences/{recurrence}/competences/2026-12/confirmed-amount", s.Session, new { amount = 715.30m }));

        Assert.Equal("-9715.30", Closing(await BalancesAsync(s), "2026-12-15"));
        var cost = Cost(await GetAsync(s, $"financial-dashboard/overview?competence=2026-12&scope=account&accountId={s.Pf}"));
        Assert.Equal(("Calculated", "715.30", "0.00", "715.30", "0.00"), Parts(cost));
    }

    [Fact]
    public async Task WithoutTheRate_TheMonthCostSaysItIsMissing()
    {
        var s = await ArrangeAsync("od-custo-sem-taxa", null, null);
        var cost = Cost(await GetAsync(s, $"financial-dashboard/overview?competence=2026-12&scope=account&accountId={s.Pf}"));
        Assert.Equal(("RateNotInformed", (string?)null), (cost.GetProperty("state").GetString(), cost.GetProperty("total").GetString()));
        Assert.Equal(["Itaú PF"], cost.GetProperty("accountsWithoutRate").EnumerateArray().Select(a => a.GetString()!));
    }

    [Fact]
    public async Task Budget_ExplainsTheEstimate_AsAnEstimateAndAnOutsideCardItem()
    {
        var s = await ArrangeAsync("od05");
        var categories = await GetAsync(s, "financial-dashboard/budget-categories?month=2026-12");
        Assert.Equal("0.00", categories.GetProperty("unallocatedCommitted").GetString());
        Assert.Equal("720.00", categories.GetProperty("unallocatedEstimated").GetString());

        var outside = await GetAsync(s, "financial-dashboard/budget-outside?month=2026-12");
        Assert.Contains("Juros do cheque especial (estimativa)", outside.GetRawText());
        Assert.DoesNotContain("UnexplainedDifference", outside.GetRawText());
    }

    [Fact]
    public async Task AccountForm_RoundTripsTheRate_AndRejectsHalfFilledOrInvalidValues()
    {
        var s = await ArrangeAsync("od06");
        var account = (await GetAsync(s, $"accounts/{s.Pf}"));
        Assert.Equal("8.00", account.GetProperty("overdraftMonthlyRate").GetString());
        Assert.Equal(15, account.GetProperty("overdraftInterestDay").GetInt32());

        async Task<JsonElement> Rejected(string? rate, int? day, string type = "Checking") =>
            (await JsonAsync(await SendWithCsrfAsync(HttpMethod.Post, $"{s.Root}/accounts", s.Session, AccountBody(rate, day, type)), HttpStatusCode.BadRequest)).GetProperty("errors");
        Assert.True((await Rejected("8.00", null)).TryGetProperty("overdraftInterestDay", out _));
        Assert.True((await Rejected(null, 15)).TryGetProperty("overdraftMonthlyRate", out _));
        Assert.True((await Rejected("0", 15)).TryGetProperty("overdraftMonthlyRate", out _));
        Assert.True((await Rejected("100.01", 15)).TryGetProperty("overdraftMonthlyRate", out _));
        Assert.True((await Rejected("8.00", 29)).TryGetProperty("overdraftInterestDay", out _));
        Assert.True((await Rejected("8.00", 15, "Cash")).TryGetProperty("overdraftMonthlyRate", out _));
    }

    [Fact]
    public async Task TheEstimatedChargesAreItemsOfThePendingExpensesMarkedAsEstimates_AndAddUpToThePart()
    {
        var s = await ArrangeAsync("od-composicao");
        var part = await GetAsync(s, $"financial-dashboard/composition-items?competence=2027-01&scope=account&accountId={s.Pf}&code=PendingPlanned");

        // FINUX-17: os encargos de janeiro (IOF 26,62 e juros 804,23) aparecem um a um, como estimativas, e somam a parte "despesas pendentes".
        var items = part.GetProperty("items").EnumerateArray().Select(i => (i.GetProperty("date").GetString(), i.GetProperty("amount").GetString(), i.GetProperty("kind").GetString(), i.GetProperty("estimated").GetBoolean())).ToList();
        Assert.Equal([("2027-01-05", "26.62", "OverdraftCharge", true), ("2027-01-15", "804.23", "OverdraftCharge", true)], items);
        Assert.Equal(("Complete", "830.85", "830.85"), (part.GetProperty("state").GetString(), part.GetProperty("total").GetString(), part.GetProperty("official").GetString()));
    }
}
