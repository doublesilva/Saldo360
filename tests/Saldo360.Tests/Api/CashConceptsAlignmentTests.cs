using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Saldo360.Domain.Categories;
using Saldo360.Domain.Common;
using Saldo360.Domain.Transactions;
using Saldo360.Tests.Support;

namespace Saldo360.Tests.Api;

/// <summary>
/// Caixa × receita × consumo entre Contas (<c>accounts/flows</c>), Agenda (<c>financial-calendar</c>), Visão Geral (<c>overview</c>) e Plano × Realizado, no mesmo recorte e com os mesmos fatos:
/// receita, despesa, devolução confirmada, transferência PF→PJ, compra no cartão e pagamento da fatura.
/// </summary>
[Collection(PostgresSecondaryCollection.Name)]
[Trait("Category", "CORE")]
[Trait("Area", "Dashboard")]
[Trait("Dependency", "PostgreSQL")]
public sealed class CashConceptsAlignmentTests(PostgresFixture postgres) : PostgresApiTestBase(postgres)
{
    private static DateOnly Today => BusinessCalendar.Today(DateTimeOffset.UtcNow);
    private static DateOnly ThisMonth => new(Today.Year, Today.Month, 1);
    private static string Month => ThisMonth.ToString("yyyy-MM");

    private string _session = null!;
    private WorkspaceDto _workspace = null!;
    private Guid _pf, _pj;
    private string Root => $"/api/financial-workspaces/{_workspace.Id}";
    private sealed record IdDto(Guid Id);

    private async Task<Guid> PostAsync(string path, object body)
    {
        var response = await SendWithCsrfAsync(HttpMethod.Post, $"{Root}/{path}", _session, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{path}: {await response.Content.ReadAsStringAsync()}");
        return (await ReadAsync<IdDto>(response)).Id;
    }

    private async Task<JsonElement> GetAsync(string path)
    {
        var response = await SendAsync(HttpMethod.Get, $"{Root}/{path}", _session);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    /// <summary>PF: receita 3000, despesa 1000, devolução 100 dessa despesa, compra no cartão 300 paga pela PF (fatura paga 300) e transferência 50 para a PJ.</summary>
    private async Task ArrangeAsync(string user)
    {
        _session = await SignInAsync(user);
        _workspace = await CreateWorkspaceAsync(_session);
        var opening = ThisMonth.AddMonths(-1);
        _pf = await PostAsync("accounts", new { name = "Conta PF", type = "Checking", financialScope = "PF", isPrimary = true, openingBalance = "5000.00", openingBalanceDate = opening });
        _pj = await PostAsync("accounts", new { name = "Conta PJ", type = "Checking", financialScope = "PJ", openingBalance = "5000.00", openingBalanceDate = opening });
        var salary = await PostAsync("categories", new { name = "Salário", type = "Income" });
        var rent = await PostAsync("categories", new { name = "Aluguel", type = "Expense" });
        await PostAsync("transactions", new { accountId = _pf, categoryId = salary, type = "Income", description = "Salário", amount = "3000.00", transactionDate = Today });
        var rentPaid = await PostAsync("transactions", new { accountId = _pf, categoryId = rent, type = "Expense", description = "Aluguel", amount = "1000.00", transactionDate = Today });
        var card = await PostAsync("credit-cards", new { name = "Nubank", issuer = "Banco", creditLimit = "10000.00", closingDay = 5, dueDay = 10, defaultPaymentAccountId = _pf });
        await PostAsync($"credit-cards/{card}/purchases", new
        {
            description = "Mercado", purchaseDate = ThisMonth, totalAmount = "300.00", installmentCount = 1, categoryId = rent, amountMode = "Total",
            previouslyPaidInstallments = 0, firstPendingCompetence = ThisMonth, expenseNature = (string?)null,
        });
        await PostAsync("transfers", new { sourceAccountId = _pf, destinationAccountId = _pj, amount = 50m, transferDate = Today, description = "Entre contas" });
        await using var db = Db();
        var owner = _workspace.OwnerUserId; var now = DateTimeOffset.UtcNow;
        db.FinancialTransactions.Add(FinancialTransaction.CreateInvoicePayment(_workspace.Id, _pf, "Pagamento da fatura", 300m, Today, owner, now));
        var refund = FinancialTransaction.CreateBankRefund(_workspace.Id, _pf, "Devolução do aluguel", 100m, Today, owner, now);
        db.FinancialTransactions.Add(refund);
        db.FinancialBankRefunds.Add(FinancialBankRefund.Create(_workspace.Id, refund.Id, rentPaid, 100m, owner, now));
        await db.SaveChangesAsync();
    }

    private static string S(JsonElement e, string name) => e.GetProperty(name).GetString()!;

    private async Task<JsonElement> FlowsOfAsync(Guid account) =>
        (await GetAsync($"accounts/flows?competence={Month}")).GetProperty("accounts").EnumerateArray().Single(a => a.GetProperty("accountId").GetGuid() == account);

    private async Task<JsonElement> AgendaAsync(Guid? account)
    {
        var from = ThisMonth.ToString("yyyy-MM-dd"); var through = ThisMonth.AddMonths(1).AddDays(-1).ToString("yyyy-MM-dd");
        return (await GetAsync($"financial-calendar?from={from}&through={through}" + (account is null ? "" : $"&accountId={account}"))).GetProperty("summary");
    }

    private async Task<JsonElement> OverviewAsync(string scope, Guid? account = null) =>
        await GetAsync($"financial-dashboard/overview?competence={Month}&scope={scope}" + (account is null ? "" : $"&accountId={account}"));

    [Fact]
    public async Task ARefundIsCashOnceSeparateFromRevenueAndReducesTheConsumptionInEveryScreen()
    {
        await ArrangeAsync("conceitos-devolucao");
        var contas = await FlowsOfAsync(_pf); var agenda = await AgendaAsync(_pf);
        var overview = await OverviewAsync("account", _pf); var transfers = overview.GetProperty("transfers");

        // Caixa: o crédito da devolução entra uma única vez (3000 de receita + 100 de devolução), igual nas três telas.
        Assert.Equal(["3100.00", "1350.00"], [S(contas, "totalInflows"), S(contas, "totalOutflows")]);
        Assert.Equal(["3100.00", "1350.00"], [S(agenda, "totalInflows"), S(agenda, "totalOutflows")]);
        Assert.Equal(["3100.00", "1350.00"], [S(transfers, "totalInflows"), S(transfers, "totalOutflows")]);
        // Contrato preservado (income continua incluindo a devolução) e campos aditivos com a composição.
        Assert.Equal("3100.00", S(contas, "income"));
        Assert.Equal(["3000.00", "100.00"], [S(contas, "revenue"), S(contas, "refunds")]);
        // Receita: a devolução fica fora dela em Contas (revenue), Agenda, Visão Geral e Plano × Realizado.
        var plan = await GetAsync($"financial-dashboard/plan-actual?competence={Month}&scope=account&accountId={_pf}");
        Assert.Equal(["3000.00", "3000.00", "3000.00", "3000.00"], [S(contas, "revenue"), S(agenda, "realizedIncome"), S(transfers, "externalIncome"), S(plan.GetProperty("income"), "realized")]);
        Assert.Equal(["100.00", "100.00"], [S(agenda, "realizedRefunds"), S(transfers, "refunds")]);
        // Consumo: 1000 de aluguel − 100 devolvidos + 300 da compra no cartão; o pagamento da fatura (300) é saída de caixa e não gera novo consumo.
        var consumption = S(plan.GetProperty("expenses").GetProperty("consumption"), "realized");
        Assert.Equal(["1200.00", "1200.00", "1200.00"], [consumption, S(agenda, "realizedExpense"), S(transfers, "externalExpenses")]);
        Assert.Equal("1300.00", S(contas, "expense")); // débitos de caixa: 1000 + 300 da fatura
        Assert.Equal("1300.00", S(transfers, "cashExpenses"));
        // Saldo: 5000 + 3100 − 1300 − 50, contado uma vez.
        Assert.Equal("6750.00", S(transfers, "available"));
    }

    [Fact]
    public async Task AnInflowInACategoryMarkedAsNotRevenueStaysInTheBalanceButOutOfRevenueInEveryScreen()
    {
        await ArrangeAsync("conceitos-nao-receita");
        var day = Today.ToString("yyyy-MM-dd");
        var before = (await GetAsync($"financial-calendar/balances?from={day}&through={day}&accountId={_pf}")).GetProperty("days").EnumerateArray().Single();
        // Principal marcada como "não é receita"; a subcategoria segue a principal.
        var principal = await PostAsync("categories", new { name = "Entradas que não são receita", type = "Income", excludedFromRevenue = true });
        var resgate = await PostAsync("categories", new { name = "Resgate de aplicação", parentCategoryId = principal });
        await PostAsync("transactions", new { accountId = _pf, categoryId = resgate, type = "Income", description = "Resgate CDB", amount = "500.00", transactionDate = Today });

        var contas = await FlowsOfAsync(_pf); var agenda = await AgendaAsync(_pf);
        var overview = await OverviewAsync("account", _pf); var transfers = overview.GetProperty("transfers");
        var plan = await GetAsync($"financial-dashboard/plan-actual?competence={Month}&scope=account&accountId={_pf}");
        // Caixa: o resgate entra (3000 + 100 de devolução + 500) nas três telas.
        Assert.Equal(["3600.00", "3600.00", "3600.00", "3600.00"], [S(contas, "totalInflows"), S(contas, "income"), S(agenda, "totalInflows"), S(transfers, "totalInflows")]);
        // Receita: fora dela em Contas, Agenda, Visão Geral e Plano × Realizado; a parte "não é receita" aparece à parte.
        Assert.Equal(["3000.00", "3000.00", "3000.00", "3000.00"], [S(contas, "revenue"), S(agenda, "realizedIncome"), S(transfers, "externalIncome"), S(plan.GetProperty("income"), "realized")]);
        Assert.Equal(["500.00", "500.00", "500.00"], [S(contas, "nonRevenue"), S(agenda, "realizedNonRevenue"), S(transfers, "nonRevenue")]);
        // Nem receita nem abatimento de despesa: o consumo não muda.
        Assert.Equal(["1200.00", "1200.00"], [S(agenda, "realizedExpense"), S(transfers, "externalExpenses")]);
        // Saldo: + 500 no disponível e no saldo diário, que leva o resgate como entrada separada (não como receita do dia).
        Assert.Equal("7250.00", S(transfers, "available"));
        var after = (await GetAsync($"financial-calendar/balances?from={day}&through={day}&accountId={_pf}")).GetProperty("days").EnumerateArray().Single();
        Assert.Equal(S(before, "income"), S(after, "income"));
        Assert.Equal(decimal.Parse(S(before, "closingBalance"), System.Globalization.CultureInfo.InvariantCulture) + 500m,
            decimal.Parse(S(after, "closingBalance"), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(decimal.Parse(S(before, "transferIn"), System.Globalization.CultureInfo.InvariantCulture) + 500m,
            decimal.Parse(S(after, "transferIn"), System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task OnlyAMainIncomeCategoryCanBeMarkedAsNotRevenueAndUnmarkingCountsItAgain()
    {
        await ArrangeAsync("conceitos-nao-receita-regras");
        var expense = await SendWithCsrfAsync(HttpMethod.Post, $"{Root}/categories", _session, new { name = "Saque", type = "Expense", excludedFromRevenue = true });
        Assert.Equal(HttpStatusCode.BadRequest, expense.StatusCode);
        var principal = await PostAsync("categories", new { name = "Empréstimo recebido", type = "Income" });
        var sub = await PostAsync("categories", new { name = "Família", parentCategoryId = principal });
        var subMarked = await SendWithCsrfAsync(HttpMethod.Put, $"{Root}/categories/{sub}", _session, new { name = "Família", isActive = true, excludedFromRevenue = true });
        Assert.Equal(HttpStatusCode.BadRequest, subMarked.StatusCode);
        await PostAsync("transactions", new { accountId = _pf, categoryId = sub, type = "Income", description = "Pix do irmão", amount = "400.00", transactionDate = Today });
        Assert.Equal("3400.00", S(await AgendaAsync(_pf), "realizedIncome"));

        var marked = await SendWithCsrfAsync(HttpMethod.Put, $"{Root}/categories/{principal}", _session, new { name = "Empréstimo recebido", isActive = true, excludedFromRevenue = true });
        Assert.Equal(HttpStatusCode.OK, marked.StatusCode);
        var subDto = await GetAsync($"categories/{sub}");
        Assert.True(subDto.GetProperty("excludedFromRevenue").GetBoolean());
        Assert.Equal(["3000.00", "400.00"], [S(await AgendaAsync(_pf), "realizedIncome"), S(await AgendaAsync(_pf), "realizedNonRevenue")]);
        // Renomear sem enviar a opção (cliente antigo) não a desliga.
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(HttpMethod.Put, $"{Root}/categories/{principal}", _session, new { name = "Empréstimos recebidos", isActive = true })).StatusCode);
        Assert.Equal("3000.00", S(await AgendaAsync(_pf), "realizedIncome"));

        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(HttpMethod.Put, $"{Root}/categories/{principal}", _session, new { name = "Empréstimos recebidos", isActive = true, excludedFromRevenue = false })).StatusCode);
        Assert.Equal(["3400.00", "0.00"], [S(await AgendaAsync(_pf), "realizedIncome"), S(await AgendaAsync(_pf), "realizedNonRevenue")]);
    }

    [Fact]
    public async Task TransfersAppearOnBothAccountsAndNetToZeroInTheConsolidatedForEveryScopeCombination()
    {
        _session = await SignInAsync("conceitos-transferencias");
        _workspace = await CreateWorkspaceAsync(_session);
        var opening = ThisMonth.AddMonths(-1);
        async Task<Guid> Account(string name, string scope, bool primary = false) => await PostAsync("accounts", new { name, type = "Checking", financialScope = scope, isPrimary = primary, openingBalance = "1000.00", openingBalanceDate = opening });
        var (pf1, pf2, pj1, pj2) = (await Account("PF 1", "PF", true), await Account("PF 2", "PF"), await Account("PJ 1", "PJ"), await Account("PJ 2", "PJ"));
        async Task Move(Guid from, Guid to, decimal amount) => await PostAsync("transfers", new { sourceAccountId = from, destinationAccountId = to, amount, transferDate = Today, description = "Entre contas" });
        await Move(pf1, pf2, 10m); await Move(pj1, pj2, 20m); await Move(pf1, pj1, 30m); // PF↔PF, PJ↔PJ e PF↔PJ

        (decimal In, decimal Out) Pair(JsonElement f) => (decimal.Parse(S(f, "transfersReceived"), System.Globalization.CultureInfo.InvariantCulture), decimal.Parse(S(f, "transfersSent"), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal((0m, 40m), Pair(await FlowsOfAsync(pf1))); Assert.Equal((10m, 0m), Pair(await FlowsOfAsync(pf2)));
        Assert.Equal((30m, 20m), Pair(await FlowsOfAsync(pj1))); Assert.Equal((20m, 0m), Pair(await FlowsOfAsync(pj2)));
        foreach (var (account, received, sent) in new[] { (pf1, "0.00", "40.00"), (pf2, "10.00", "0.00"), (pj1, "30.00", "20.00"), (pj2, "20.00", "0.00") })
        {
            var agenda = await AgendaAsync(account);
            Assert.Equal([received, sent], [S(agenda, "transfersReceived"), S(agenda, "transfersSent")]);
            var transfers = (await OverviewAsync("account", account)).GetProperty("transfers");
            Assert.Equal([received, sent], [S(transfers, "received"), S(transfers, "sent")]);
        }
        // Consolidado com as quatro contas: as três transferências são internas, o efeito líquido é zero e nada vira receita ou consumo.
        var all = await AgendaAsync(null);
        Assert.Equal(["0.00", "0.00", "60.00"], [S(all, "totalInflows"), S(all, "totalOutflows"), S(all, "transfersInternal")]);
        var consolidated = (await OverviewAsync("all")).GetProperty("transfers");
        Assert.Equal(["0.00", "0.00", "0.00", "0.00"], [S(consolidated, "totalInflows"), S(consolidated, "totalOutflows"), S(consolidated, "externalIncome"), S(consolidated, "externalExpenses")]);
        Assert.Equal("0.00", S(consolidated, "net"));
    }

    [Fact]
    public async Task TheRepasseFromPjIsIncomeOfThePfAccountButStaysAnInternalTransferInTheConsolidated()
    {
        _session = await SignInAsync("conceitos-repasse-pj");
        _workspace = await CreateWorkspaceAsync(_session);
        var opening = ThisMonth.AddMonths(-1);
        async Task<Guid> Account(string name, string scope, bool primary = false) => await PostAsync("accounts", new { name, type = "Checking", financialScope = scope, isPrimary = primary, openingBalance = "1000.00", openingBalanceDate = opening });
        var (pf1, pf2, pj) = (await Account("PF 1", "PF", true), await Account("PF 2", "PF"), await Account("PJ", "PJ"));
        async Task Move(Guid from, Guid to, decimal amount) => await PostAsync("transfers", new { sourceAccountId = from, destinationAccountId = to, amount, transferDate = Today, description = "Entre contas" });
        await Move(pj, pf1, 300m); await Move(pf2, pf1, 40m); await Move(pf1, pj, 25m); // repasse PJ → PF, PF → PF e PF → PJ
        await PostAsync("planned-transfers", new { sourceAccountId = pj, destinationAccountId = pf1, amount = 200m, dueDate = Today, description = "Repasse previsto" });

        // Conta PF: o repasse (300) é receita, fora de "transferências recebidas" (só os 40 da outra PF); o previsto (200) é receita prevista.
        var primary = await OverviewAsync("primary"); var transfers = primary.GetProperty("transfers");
        Assert.Equal(["40.00", "300.00", "300.00"], [S(transfers, "received"), S(transfers, "receivedFromPj"), S(transfers, "externalIncome")]);
        var agenda = await AgendaAsync(pf1);
        Assert.Equal(["300.00", "300.00", "40.00", "200.00", "0.00"],
            [S(agenda, "realizedIncome"), S(agenda, "realizedPjRepasse"), S(agenda, "transfersReceived"), S(agenda, "pendingIncome"), S(agenda, "plannedTransfersReceived")]);
        var contas = await FlowsOfAsync(pf1);
        Assert.Equal(["300.00", "300.00", "300.00", "40.00"], [S(contas, "income"), S(contas, "revenue"), S(contas, "pjRepasse"), S(contas, "transfersReceived")]);
        var plan = await GetAsync($"financial-dashboard/plan-actual?competence={Month}&scope=account&accountId={pf1}");
        Assert.Equal(["300.00", "200.00"], [S(plan.GetProperty("income"), "realized"), S(plan.GetProperty("income"), "pending")]);
        // Caixa: o mesmo dinheiro, contado uma vez (300 + 40 entram; 25 saem) nas três telas e no saldo.
        Assert.Equal(["340.00", "340.00", "340.00"], [S(contas, "totalInflows"), S(agenda, "totalInflows"), S(transfers, "totalInflows")]);
        Assert.Equal("340.00", S(primary.GetProperty("monthlyResult").GetProperty("inflows"), "realized"));
        Assert.Equal("1315.00", S(transfers, "available"));

        // A outra conta PF não recebeu repasse; a PJ continua com transferência enviada e sem receita.
        Assert.Equal("0.00", S((await OverviewAsync("account", pf2)).GetProperty("transfers"), "receivedFromPj"));
        var pjAgenda = await AgendaAsync(pj);
        Assert.Equal(["0.00", "300.00", "25.00"], [S(pjAgenda, "realizedIncome"), S(pjAgenda, "transfersSent"), S(pjAgenda, "transfersReceived")]);
        static bool Empty(JsonElement t) => !t.TryGetProperty("receivedFromPj", out var v) || v.ValueKind == JsonValueKind.Null;
        Assert.True(Empty((await OverviewAsync("account", pj)).GetProperty("transfers")));

        // Consolidado: o repasse é interno (a receita seria a que entrou na PJ); nada vira receita e o efeito líquido é zero.
        var all = (await OverviewAsync("all")).GetProperty("transfers");
        Assert.True(Empty(all));
        Assert.Equal(["0.00", "0.00", "0.00"], [S(all, "externalIncome"), S(all, "totalInflows"), S(all, "totalOutflows")]);
        var allAgenda = await AgendaAsync(null);
        Assert.Equal(["0.00", "0.00", "365.00"], [S(allAgenda, "realizedIncome"), S(allAgenda, "totalInflows"), S(allAgenda, "transfersInternal")]);
        var flows = await GetAsync($"accounts/flows?competence={Month}");
        Assert.Equal(["0.00", "365.00"], [S(flows, "consolidatedIncome"), S(flows, "internalTransfers")]);
    }

    [Fact]
    public async Task TheBudgetControlOnlyReportsASourceTimeWhenThereIsAnIntegrationNeverInventingOne()
    {
        await ArrangeAsync("conceitos-origem");
        var overview = await OverviewAsync("all");
        // Sem integração bancária nas contas, o horário da origem é nulo (o front mostra "Atualização da origem indisponível").
        Assert.Equal(JsonValueKind.Null, overview.GetProperty("pfBudgetControl").GetProperty("dataUpdatedAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, overview.GetProperty("decision").GetProperty("context").GetProperty("lastSyncedAt").ValueKind);
        // Contas manuais confirmadas: duas contas no consolidado, uma PF no orçamento PF, nenhuma integrada.
        var decision = overview.GetProperty("decision").GetProperty("context").GetProperty("source");
        Assert.Equal([2, 0, 0], [decision.GetProperty("accounts").GetInt32(), decision.GetProperty("integrated").GetInt32(), decision.GetProperty("synced").GetInt32()]);
        var pf = overview.GetProperty("pfBudgetControl").GetProperty("source");
        Assert.Equal([1, 0, 0], [pf.GetProperty("accounts").GetInt32(), pf.GetProperty("integrated").GetInt32(), pf.GetProperty("synced").GetInt32()]);
        Assert.Equal(JsonValueKind.Null, pf.GetProperty("oldestSyncAt").ValueKind);
    }

    private async Task<JsonElement> PartAsync(string code, string scope, Guid? account = null) =>
        await GetAsync($"financial-dashboard/composition-items?competence={Month}&scope={scope}&code={code}" + (account is null ? "" : $"&accountId={account}"));

    private static string? ComponentOf(JsonElement overview, string code) =>
        overview.GetProperty("monthlyResult").GetProperty("components").EnumerateArray().Where(c => S(c, "code") == code).Select(c => S(c, "amount")).SingleOrDefault();

    private static IEnumerable<(string Description, string Amount, string Kind)> ItemsOf(JsonElement part) =>
        part.GetProperty("items").EnumerateArray().Select(i => (S(i, "description"), S(i, "amount"), S(i, "kind")));

    [Fact]
    public async Task EachRealizedPartOfTheCashCompositionListsItsItemsAndTheirSumIsThePartShownOnTheOverview()
    {
        await ArrangeAsync("composicao-itens");
        var overview = await OverviewAsync("account", _pf);

        var income = await PartAsync("IncomeRealized", "account", _pf);
        Assert.Equal([("Salário", "3000.00", "Revenue")], ItemsOf(income)); // a devolução não é receita
        var bank = await PartAsync("BankExpenses", "account", _pf);
        Assert.Equal([("Aluguel", "1000.00", "Expense"), ("Devolução do aluguel", "-100.00", "Refund")], ItemsOf(bank).OrderBy(i => i.Kind));
        var invoices = await PartAsync("CardInvoicePayments", "account", _pf);
        Assert.Equal([("Pagamento da fatura", "300.00", "CardInvoicePayment")], ItemsOf(invoices)); // a compra no cartão não é saída de caixa
        var sent = await PartAsync("TransfersSent", "account", _pf);
        Assert.Equal([("Entre contas", "50.00", "Transfer")], ItemsOf(sent));
        Assert.Equal("Conta PJ", S(sent.GetProperty("items")[0], "account"));

        // A soma dos itens é o valor da parte na Visão Geral, conferido pelo servidor.
        foreach (var (part, code) in new[] { (income, "IncomeRealized"), (bank, "BankExpenses"), (invoices, "CardInvoicePayments"), (sent, "TransfersSent") })
        {
            Assert.Equal(("Complete", ComponentOf(overview, code)), (S(part, "state"), S(part, "total")));
            Assert.Equal(S(part, "total"), S(part, "official"));
            Assert.Empty(part.GetProperty("reasons").EnumerateArray());
        }
        Assert.Equal(["900.00", "300.00"], [S(bank, "total"), S(invoices, "total")]);
        var received = await PartAsync("TransfersReceived", "account", _pf);
        Assert.Equal(("Complete", "0.00", 0), (S(received, "state"), S(received, "total"), received.GetProperty("items").GetArrayLength()));
    }

    [Fact]
    public async Task TheRepasseIsAnIncomeItemOfThePfAccountAndTheConsolidatedListsNoInternalTransfer()
    {
        await ArrangeAsync("composicao-repasse");
        await PostAsync("transfers", new { sourceAccountId = _pj, destinationAccountId = _pf, amount = 200m, transferDate = Today, description = "Repasse" });

        // Conta PF sozinha: o repasse da PJ é receita da PF (não transferência recebida), como no Plano × Realizado.
        var pfIncome = await PartAsync("IncomeRealized", "account", _pf);
        Assert.Equal([("Repasse", "200.00", "PjRepasse"), ("Salário", "3000.00", "Revenue")], ItemsOf(pfIncome).OrderBy(i => i.Description));
        Assert.Equal(("Complete", "3200.00"), (S(pfIncome, "state"), S(pfIncome, "official")));
        Assert.Equal(0, (await PartAsync("TransfersReceived", "account", _pf)).GetProperty("items").GetArrayLength());

        // Consolidado: as transferências entre contas do orçamento são internas e o repasse não é receita.
        var all = await PartAsync("IncomeRealized", "all");
        Assert.Equal([("Salário", "3000.00", "Revenue")], ItemsOf(all));
        Assert.Equal(S(all, "total"), S(all, "official"));
        Assert.Equal(0, (await PartAsync("TransfersSent", "all")).GetProperty("items").GetArrayLength());

        // Débito bancário ambíguo não entra em nenhuma parte da composição: não tem detalhamento.
        var invalid = await SendAsync(HttpMethod.Get, $"{Root}/financial-dashboard/composition-items?competence={Month}&scope=all&code=PendingBankAmbiguous", _session);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }
}
