using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Saldo360.Application.Pluggy;
using Saldo360.Domain.Pluggy;
using Saldo360.Tests.Support;

namespace Saldo360.Tests.Api;

/// <summary>
/// FINUX-48: o mesmo fato (saldo, fatura, limite, meta, consumo, compromisso) tem de chegar com o mesmo valor a todas as telas. Um mês sintético completo, com o dia fixo, é lido
/// pelos contratos que alimentam cada uma e comparado fato a fato. Tela nova que mostre um destes fatos entra na lista dele.
/// As diferenças de escopo legítimas não ficam de fora: estão declaradas em <see cref="LegitimateScopeDifferencesAreExactlyTheDeclaredOnes"/>, com a conta que as explica.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "CORE")]
[Trait("Area", "Dashboard")]
[Trait("Area", "Planning")]
[Trait("Area", "Budgets")]
[Trait("Dependency", "PostgreSQL")]
public sealed class CrossScreenConsistencyTests(PostgresFixture postgres) : PostgresApiTestBase(postgres, new DateOnly(2026, 12, 17))
{
    private const string Month = "2026-12";
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 15, 0, 0, TimeSpan.Zero);

    private sealed record IdDto(Guid Id);
    private sealed record Scenario(string Session, WorkspaceDto Workspace, Guid Pf, Guid Pj, Guid Card, Guid Food, Guid Home, Guid Scheduled, Guid Late, Guid Next)
    {
        public string Root => $"/api/financial-workspaces/{Workspace.Id}";
    }

    private async Task<Scenario> ArrangeAsync(string user)
    {
        var session = await SignInAsync(user);
        var workspace = await CreateWorkspaceAsync(session);
        var root = $"/api/financial-workspaces/{workspace.Id}";
        async Task<Guid> Create(string path, object body)
        {
            var response = await SendWithCsrfAsync(HttpMethod.Post, $"{root}/{path}", session, body);
            Assert.True(response.StatusCode == HttpStatusCode.Created, $"{path}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
            return (await ReadAsync<IdDto>(response)).Id;
        }
        async Task GoalAsync(string target, string amount, Guid? category = null)
        {
            var response = await SendWithCsrfAsync(HttpMethod.Post, $"{root}/budgets/effective/changes", session,
                new { competence = Month, target, categoryId = category, mode = "ThisMonth", action = "Set", amount });
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        }

        var opening = new DateOnly(2026, 11, 1);
        var pf = await Create("accounts", new { name = "Conta PF", type = "Checking", financialScope = "PF", isPrimary = true, openingBalance = "1000.00", openingBalanceDate = opening, overdraftLimit = "2000.00" });
        var pj = await Create("accounts", new { name = "Conta PJ", type = "Checking", financialScope = "PJ", openingBalance = "3000.00", openingBalanceDate = opening });
        var salary = await Create("categories", new { name = "Salário", type = "Income" });
        var food = await Create("categories", new { name = "Alimentação", type = "Expense" });
        var home = await Create("categories", new { name = "Moradia", type = "Expense" });
        Task<Guid> Move(Guid account, Guid category, string type, string amount, string date, string? nature = null) =>
            Create("transactions", new { accountId = account, categoryId = category, type, amount, transactionDate = date, description = "Sintético", expenseNature = nature });
        Task<Guid> Plan(Guid account, Guid category, string type, string description, string amount, string due, string? nature = null) =>
            Create("planned-transactions", new { accountId = account, categoryId = category, type, description, amount, dueDate = due, expenseNature = nature });

        await Move(pf, salary, "Income", "2500.00", "2026-12-05");
        await Move(pf, food, "Expense", "410.35", "2026-12-08", "Variable");
        await Move(pf, home, "Expense", "900.00", "2026-12-10", "Fixed");
        await Move(pj, food, "Expense", "120.00", "2026-12-09", "Variable");
        var scheduled = await Plan(pf, home, "Expense", "Seguro do carro", "320.00", "2026-12-15", "Fixed");
        var late = await Plan(pf, home, "Expense", "Condomínio", "450.00", "2026-12-12", "Fixed");
        var next = await Plan(pf, food, "Expense", "Feira do mês", "150.00", "2026-12-28", "Variable");
        await Plan(pf, salary, "Income", "Reembolso", "200.00", "2026-12-22");

        var card = await Create("credit-cards", new { name = "Cartão", issuer = "Banco", creditLimit = "10000.00", closingDay = 12, dueDay = 20, defaultPaymentAccountId = pf });
        await Create($"credit-cards/{card}/purchases", new { description = "Mercado", purchaseDate = "2026-12-03", totalAmount = "640.20", installmentCount = 1, categoryId = food, expenseNature = "Variable" });
        await Create($"credit-cards/{card}/purchases", new { description = "Sofá", purchaseDate = "2026-11-20", totalAmount = "1200.00", installmentCount = 4, categoryId = home, expenseNature = "Fixed" });

        await GoalAsync("TotalExpenses", "4000.00");
        await GoalAsync("AllCards", "1000.00");
        await GoalAsync("FixedExpenses", "1500.00");
        await GoalAsync("Category", "1100.00", food);

        // O condomínio venceu e foi confirmado por outro valor; o seguro também venceu, mas o banco já agendou o débito.
        await using var db = Db();
        (await db.FinancialPlannedTransactions.SingleAsync(p => p.Id == late)).ConfirmCompetenceAmount(462.30m, workspace.OwnerUserId, Now);
        var item = PluggyItemLink.Create(workspace.Id, workspace.OwnerUserId, Guid.NewGuid().ToString("D"), "Sintético", Now);
        var run = PluggySyncRun.Start(workspace.Id, item.Id, workspace.OwnerUserId, Now);
        var link = PluggyAccountLink.Create(workspace.Id, item.Id, "acc-1", PluggyLinkedAccountKind.Bank, pf, null, "Conta PF", null, "BANK", "CHECKING_ACCOUNT", null, workspace.OwnerUserId, Now);
        var debit = PluggyImportedTransaction.Create(workspace.Id, item.Id, new PluggyTransactionSnapshot("seguro", "acc-1", "BANK", "Conta PF", new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero), -320.00m, "BRL",
            "SEGURO DO CARRO", "SEGURO DO CARRO", "DEBIT", PluggyTransactionStatus.Pending, "PIX", null, null, null, null, null, null, null), run.Id, Now);
        db.AddRange(item, run, link, debit, PluggyPosting.Create(workspace.Id, debit.Id, link.Id, Now));
        await db.SaveChangesAsync();
        return new(session, workspace, pf, pj, card, food, home, scheduled, late, next);
    }

    private async Task<JsonElement> GetAsync(Scenario s, string path)
    {
        var response = await SendAsync(HttpMethod.Get, $"{s.Root}/{path}", s.Session);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    /// <summary>Um fato e o valor que cada contrato informa para ele.</summary>
    private sealed record Fact(string Name, params (string Contract, string? Value)[] Readings);

    /// <summary>Os fatos em que algum contrato discorda do primeiro (ou não informa nada), prontos para ler na falha.</summary>
    private static List<string> Divergences(IEnumerable<Fact> facts) => facts
        .Where(fact => fact.Readings[0].Value is null || fact.Readings.Any(r => r.Value != fact.Readings[0].Value))
        .Select(fact => $"{fact.Name}: {string.Join(" | ", fact.Readings.Select(r => $"{r.Contract} = {r.Value ?? "nulo"}"))}").ToList();

    private static void AssertConsistent(params Fact[] facts)
    {
        var divergences = Divergences(facts);
        Assert.True(divergences.Count == 0, "O mesmo fato tem valores diferentes entre telas:" + Environment.NewLine + string.Join(Environment.NewLine, divergences));
    }

    private static JsonElement At(JsonElement element, string path) =>
        path.Split('.', StringSplitOptions.RemoveEmptyEntries).Aggregate(element, (current, part) => int.TryParse(part, out var index) ? current[index] : current.GetProperty(part));
    private static string? Text(JsonElement element, string path) => At(element, path) is { ValueKind: not JsonValueKind.Null } value ? value.ToString() : null;
    private static JsonElement One(JsonElement element, string path, string property, string value) =>
        At(element, path).EnumerateArray().Single(item => item.GetProperty(property).ToString() == value);
    private static decimal Number(JsonElement element, string path) => decimal.Parse(Text(element, path)!, CultureInfo.InvariantCulture);
    private static string Money(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    [Fact]
    public void ADivergenceBetweenTwoContractsIsReported()
    {
        // Sem isto, um comparador que nunca acusa deixaria os outros testes verdes à toa.
        Assert.Empty(Divergences([new("saldo", ("Contas", "10.00"), ("Agenda", "10.00"))]));
        Assert.Equal(["saldo: Contas = 10.00 | Agenda = 10.01"], Divergences([new("saldo", ("Contas", "10.00"), ("Agenda", "10.01"))]));
        Assert.Equal(["meta: Orçamento = nulo | Plano mensal = nulo"], Divergences([new("meta", ("Orçamento", null), ("Plano mensal", null))])); // os dois vazios também não provam nada
    }

    [Fact]
    public async Task BalanceInvoiceAndLimitsAreTheSameOnEveryScreen()
    {
        var s = await ArrangeAsync("consistencia-saldo");
        var accounts = await GetAsync(s, "accounts");
        var balance = await GetAsync(s, $"accounts/{s.Pf}/balance");
        var projection = await GetAsync(s, $"accounts/{s.Pf}/projection?through=2026-12-31");
        var overview = await GetAsync(s, $"financial-dashboard/overview?competence={Month}&scope=primary");
        var planActual = await GetAsync(s, $"financial-dashboard/plan-actual?competence={Month}&scope=primary");
        var agenda = await GetAsync(s, $"financial-calendar/balances?from=2026-12-01&through=2026-12-31&accountId={s.Pf}");
        var planning = (await GetAsync(s, $"financial-planning/six-months?from={Month}&accountId={s.Pf}")).GetProperty("months")[0];
        var sixMonths = await GetAsync(s, $"monthly-plan/six-months?from={Month}&scope=primary");
        var six = sixMonths.GetProperty("months")[0];
        var integrated = sixMonths.GetProperty("integrated").GetProperty("months")[0];
        var invoices = await GetAsync(s, $"credit-cards/invoice-overview?competence={Month}");
        var obligations = await GetAsync(s, $"credit-cards/obligation-projection?from={Month}&months=1");
        var cardLimit = await GetAsync(s, $"credit-cards/{s.Card}/limit");
        var invoiceItems = await GetAsync(s, $"financial-dashboard/composition-items?competence={Month}&scope=primary&code=PendingCardInvoices");

        AssertConsistent(
            new("Saldo de hoje da conta PF",
                ("Contas", Text(balance, "balance")),
                ("Projeção da conta", Text(projection, "realizedBalance")),
                ("Visão Geral, contas", Text(One(overview, "accounts.items", "accountId", s.Pf.ToString()), "balance")),
                ("Visão Geral, disponível", Text(overview, "transfers.available")),
                ("Visão Geral, fluxo de caixa", Text(overview, "cashFlow.closing")),
                ("Planejado × Realizado", Text(planActual, "situation.realizedBalance"))),
            new("Saldo previsto para o fim do mês",
                ("Projeção da conta", Text(projection, "projectedBalance")),
                ("Agenda, último dia", At(agenda, "days").EnumerateArray().Last().GetProperty("closingBalance").GetString()),
                ("Agenda, indicador", Text(agenda, "risk.endingProjectedBalance")),
                ("Agenda, planejamento mensal", Text(planning, "closingBalance")),
                ("Seis meses", Text(six, "closingBalance")),
                ("Seis meses, PF", Text(integrated, "pf.closing")),
                ("Planejado × Realizado", Text(planActual, "situation.projectedClosing")),
                ("Visão Geral, decisão", Text(overview, "decision.coverage.projectedClosing"))),
            new("Menor saldo previsto no mês",
                ("Agenda", Text(agenda, "risk.minimumProjectedBalance")),
                ("Agenda, planejamento mensal", Text(planning, "minimumProjectedBalance")),
                ("Seis meses", Text(six, "minimumProjectedBalance")),
                ("Planejado × Realizado", Text(planActual, "situation.minimumProjected")),
                ("Visão Geral, decisão", Text(overview, "decision.coverage.minimumBalance")),
                ("Visão Geral, veredito", Text(overview, "decision.verdict.minimumBalance"))),
            new("Cobertura do mês",
                ("Seis meses", Text(six, "coverage.obligationsCoverage")),
                ("Visão Geral, decisão", Text(overview, "decision.coverage.state")),
                ("Visão Geral, veredito", Text(overview, "decision.verdict.state"))),
            new("Falta pagar da fatura do mês",
                ("Cartões", Text(invoices, "remaining")),
                ("Cartões, projeção", Text(obligations, "items.0.remaining")),
                ("Projeção da conta", Text(projection, "creditCardOutstanding")),
                ("Agenda", Text(agenda, "creditCardOutstanding")),
                ("Agenda, planejamento mensal", Text(planning, "creditCardOutstanding")),
                ("Seis meses, PF", Text(integrated, "pf.cardsOutstanding")),
                ("Planejado × Realizado", Text(One(planActual, "expenses.cashFlow.components", "code", "PendingCardInvoices"), "amount")),
                ("Planejado × Realizado, itens", Text(invoiceItems, "total")),
                ("Visão Geral, compromissos", Text(overview, "commitments.cardPayments.total")),
                ("Visão Geral, decisão", Text(One(overview, "decision.commitments.byNature", "nature", "CardInvoices"), "total"))),
            new("Limite do cheque especial",
                ("Contas, cadastro", Text(One(accounts, "", "id", s.Pf.ToString()), "overdraftLimit")),
                ("Contas, saldo", Text(balance, "overdraftLimit")),
                ("Planejado × Realizado", Text(planActual, "overdraft.contractedLimit")),
                ("Seis meses", Text(integrated, "overdraft.limit")),
                ("Visão Geral, decisão", Text(One(overview, "decision.coverage.accounts", "accountId", s.Pf.ToString()), "limit"))),
            new("Limite disponível do cartão",
                ("Cartões, limite", Text(cardLimit, "availableLimit")),
                ("Cartões, lista", Text(invoices, "cards.0.availableLimit"))));
    }

    [Fact]
    public async Task GoalsAndConsumptionAreTheSameOnEveryScreen()
    {
        var s = await ArrangeAsync("consistencia-metas");
        var effective = await GetAsync(s, $"budgets/effective?competence={Month}");
        var execution = await GetAsync(s, $"budgets/effective/execution?competence={Month}");
        var summary = await GetAsync(s, $"financial-dashboard/budget-summary?competence={Month}");
        var categories = await GetAsync(s, $"financial-dashboard/budget-categories?competence={Month}");
        var distribution = await GetAsync(s, $"financial-dashboard/expense-distribution?competence={Month}&scope=primary");
        var overview = await GetAsync(s, $"financial-dashboard/overview?competence={Month}&scope=primary");
        var planActual = await GetAsync(s, $"financial-dashboard/plan-actual?competence={Month}&scope=primary");
        var plan = await GetAsync(s, $"monthly-plan?competence={Month}&scope=all");
        var six = (await GetAsync(s, $"monthly-plan/six-months?from={Month}&scope=all")).GetProperty("months")[0];

        var facts = new List<Fact>
        {
            new("Meta total de gastos",
                ("Orçamento", Text(One(effective, "targets", "target", "TotalExpenses"), "amount")),
                ("Orçamento, acompanhamento", Text(summary, "total.target")),
                ("Orçamento, categorias", Text(categories, "target")),
                ("Visão Geral", Text(overview, "pfBudgetControl.total.target")),
                ("Plano mensal", Text(plan, "planned.expense")),
                ("Plano mensal, execução", Text(plan, "execution.consumption.planned")),
                ("Seis meses", Text(six, "plannedExpense"))),
            new("Gasto PF realizado no mês",
                ("Orçamento, acompanhamento", Text(summary, "total.realized")),
                ("Orçamento, categorias", Text(categories, "realized")),
                ("Visão Geral, orçamento", Text(overview, "pfBudgetControl.total.realized")),
                ("Visão Geral, categorias", Text(overview, "expenseDistribution.total")),
                ("Visão Geral, resultado do mês", Text(overview, "cashFlow.byCompetence.expenses")),
                ("Distribuição de gastos", Text(distribution, "total")),
                ("Planejado × Realizado", Text(planActual, "expenses.consumption.realized"))),
            new("Gasto PF projetado no mês",
                ("Orçamento, acompanhamento", Text(summary, "total.projected")),
                ("Orçamento, categorias", Text(categories, "projected")),
                ("Visão Geral", Text(overview, "pfBudgetControl.total.projected"))),
            new("Gasto no cartão na competência",
                ("Orçamento", Text(One(execution, "targets", "groupingType", "AllCards"), "consumed")),
                ("Visão Geral", Text(overview, "pfBudgetControl.cards.realized")),
                ("Planejado × Realizado", Text(planActual, "cards.confirmed")),
                ("Plano mensal", Text(plan, "execution.cards.confirmed"))),
        };
        foreach (var (group, name) in new[] { ("AllCards", "Todos os cartões"), ("FixedExpenses", "Despesas fixas"), ("Category", "Alimentação") })
        {
            var goal = One(effective, "targets", "target", group);
            var budget = One(execution, "targets", "groupingType", group);
            var inPlan = group == "Category" ? At(plan, "categoryLimits.0") : One(plan, "budgetGoals", "target", group);
            var inOverview = At(overview, group switch { "AllCards" => "budget.cards", "FixedExpenses" => "budget.fixed", _ => "budget.categories.targets.0" });
            void Add(string what, string inBudget, string inPlanField, string overviewField) => facts.Add(new($"{name}: {what}",
                ("Orçamento", Text(budget, inBudget)), ("Plano mensal", Text(inPlan, inPlanField)), ("Visão Geral", Text(inOverview, overviewField))));
            facts.Add(new($"{name}: meta", ("Orçamento, cadastro", Text(goal, "amount")), ("Orçamento", Text(budget, "planned")), ("Plano mensal", Text(inPlan, "amount")), ("Visão Geral", Text(inOverview, "planned"))));
            Add("consumido", "consumed", "execution.consumed", "consumed");
            Add("previsto adicional", "committed", "execution.committed", "pending");
            Add("projetado", "projectedConsumption", "execution.projected", "projected");
            Add("disponível projetado", "availableProjected", "execution.available", "availableProjected");
            Add("situação do consumido", "status", "execution.consumedStatus", "status");
            Add("situação do projetado", "projectedStatus", "execution.status", "projectedStatus");
            // FINUX-45: as colunas do Plano mensal somam o projetado que ele mostra.
            facts.Add(new($"{name}: as colunas somam o projetado", ("Projetado", Text(inPlan, "execution.projected")),
                ("Conta + cartão + previsto", Money(Number(inPlan, "execution.realized") + Number(inPlan, "execution.cardCommitted") + Number(inPlan, "execution.committed")))));
        }
        AssertConsistent([.. facts]);
    }

    [Fact]
    public async Task CommitmentsHaveTheSameAmountAndSituationOnEveryScreen()
    {
        var s = await ArrangeAsync("consistencia-compromissos");
        var forecasts = await GetAsync(s, "planned-transactions");
        var agenda = await GetAsync(s, "financial-calendar?from=2026-12-01&through=2026-12-31");
        var planning = (await GetAsync(s, $"financial-planning/six-months?from={Month}&accountId={s.Pf}")).GetProperty("months")[0];
        var overview = await GetAsync(s, $"financial-dashboard/overview?competence={Month}&scope=primary");
        var outside = await GetAsync(s, $"financial-dashboard/budget-outside?competence={Month}");

        var facts = new List<Fact>
        {
            new("Total vencido",
                ("Previsões", Money(At(forecasts, "items").EnumerateArray().Where(i => Text(i, "situation") == "Overdue").Sum(i => Number(i, "currentAmount")))),
                ("Agenda", Text(agenda, "summary.overdueExpense")),
                ("Agenda, planejamento mensal", Text(planning, "overdueExpense")),
                ("Visão Geral, compromissos", Text(overview, "commitments.overdue.total")),
                ("Visão Geral, decisão", Text(overview, "decision.commitments.overdue"))),
        };
        foreach (var (id, name, amount, situation) in new[]
        {
            (s.Scheduled, "Seguro com débito no banco", "320.00", "BankScheduled"), (s.Late, "Condomínio vencido", "462.30", "Overdue"), (s.Next, "Feira a vencer", "150.00", "Pending"),
        })
        {
            var forecast = One(forecasts, "items", "id", id.ToString());
            var inAgenda = One(agenda, "items", "id", id.ToString());
            var inBudget = At(outside, "items").EnumerateArray().Single(i => Text(i, "key")!.StartsWith($"PlannedTransaction:{id}", StringComparison.Ordinal));
            // A Agenda e as listas do Orçamento dizem "agendada no banco" cada uma no seu formato; aqui viram o mesmo nome.
            var agendaSituation = Text(inAgenda, "bankScheduledDate") is not null ? "BankScheduled" : Text(inAgenda, "status");
            facts.Add(new($"{name}: valor", ("Esperado", amount), ("Previsões", Text(forecast, "currentAmount")), ("Agenda", Text(inAgenda, "amount")), ("Fora do cartão", Text(inBudget, "amount"))));
            facts.Add(new($"{name}: situação", ("Esperada", situation), ("Previsões", Text(forecast, "situation")), ("Agenda", agendaSituation), ("Fora do cartão", Text(inBudget, "state"))));
        }
        AssertConsistent([.. facts]);
        Assert.Equal(Text(One(forecasts, "items", "id", s.Scheduled.ToString()), "bankScheduledDate"), Text(One(agenda, "items", "id", s.Scheduled.ToString()), "bankScheduledDate"));
    }

    /// <summary>Números parecidos que NÃO são o mesmo fato. Cada um diz o que o separa do outro, e a conta tem de fechar no centavo.</summary>
    [Fact]
    public async Task LegitimateScopeDifferencesAreExactlyTheDeclaredOnes()
    {
        var s = await ArrangeAsync("consistencia-escopos");
        var summary = await GetAsync(s, $"financial-dashboard/budget-summary?competence={Month}");
        var execution = await GetAsync(s, $"budgets/effective/execution?competence={Month}");
        var categories = await GetAsync(s, $"financial-dashboard/budget-categories?competence={Month}");
        var planActual = await GetAsync(s, $"financial-dashboard/plan-actual?competence={Month}&scope=primary");
        var plan = await GetAsync(s, $"monthly-plan?competence={Month}&scope=all");
        var agenda = await GetAsync(s, "financial-calendar?from=2026-12-01&through=2026-12-31");
        var planning = (await GetAsync(s, $"financial-planning/six-months?from={Month}&accountId={s.Pf}")).GetProperty("months")[0];
        const decimal pjExpense = 120m;

        // 1. "Todas as contas" soma as despesas PJ; a meta total é só das PF. Por isso o Plano mensal mostra a meta sem percentual (PlannedBaseIncomplete).
        Assert.Equal(Number(plan, "execution.consumption.realized"), Number(summary, "total.realized") + pjExpense);
        Assert.Null(Text(plan, "execution.consumption.executionPercent"));

        // 2. Meta de categoria acompanha a categoria em todas as contas, PF e PJ; a lista de categorias do Orçamento é só PF.
        Assert.Equal(Number(One(execution, "targets", "groupingType", "Category"), "consumed"), Number(One(categories, "categories", "name", "Alimentação"), "realized") + pjExpense);

        // 3. O projetado do Orçamento inclui o consumo ainda estimado do mês (provisão de alimentação e cartões); Planejado × Realizado conta só o que está registrado.
        Assert.Equal(Number(summary, "total.projected"), Number(planActual, "expenses.consumption.projected") + Number(summary, "total.estimated"));

        // 4. O "a pagar" da Agenda não traz faturas, que ela lista à parte; o do planejamento mensal traz.
        Assert.Equal(Number(planning, "pendingExpense"), Number(agenda, "summary.pendingExpense") + Number(planning, "creditCardOutstanding"));

        // 5. Consumo × caixa: a compra no cartão é gasto do mês em que entra na fatura e só vira saída de caixa quando a fatura é paga.
        Assert.Equal(Number(planActual, "expenses.consumption.realized"), Number(planActual, "expenses.cashFlow.realized") + Number(planActual, "cards.confirmed"));
    }
}
