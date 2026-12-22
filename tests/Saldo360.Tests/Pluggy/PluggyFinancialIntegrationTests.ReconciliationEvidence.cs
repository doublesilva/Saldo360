using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Saldo360.Application.Pluggy;
using Saldo360.Domain.Accounts;

namespace Saldo360.Tests.Pluggy;

/// <summary>
/// FINUX-06: a conciliação reconhece a evidência que já existe (registro substituto, débito pendente já descontado, data de corte de cada conta) sem ajustar nada.
/// Cliente Pluggy simulado; valores sintéticos.
/// </summary>
public sealed partial class PluggyFinancialIntegrationTests
{
    private async Task CancelImportedAsync(Ctx c, string pluggyTransactionId)
    {
        await using var db = Db();
        var transaction = await (from p in db.PluggyPostings.AsNoTracking()
                                 join t in db.PluggyImportedTransactions.AsNoTracking() on p.ImportedTransactionId equals t.Id
                                 where p.WorkspaceId == c.Workspace && t.PluggyTransactionId == pluggyTransactionId
                                 select p.FinancialTransactionId).SingleAsync();
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(c, $"/api/financial-workspaces/{c.Workspace}/transactions/{transaction}/cancel")).StatusCode);
    }

    [Fact]
    public async Task TheOverdraftChargesAreOnlyNotEstimableWhileTheAccountInUseHasNoRate()
    {
        var (c, account) = await ArrangeCleanHistoryAsync("finux37-aviso", observed: -300m);
        async Task<bool> WarnsAsync() => (await MonthOverviewAsync(c, "account", account)).GetProperty("budgetControl").GetProperty("pressures").EnumerateArray()
            .Any(p => p.GetProperty("kind").GetString() == "OverdraftChargesNotEstimable");
        Assert.True(await WarnsAsync());

        await using (var db = Db())
            await db.FinancialAccounts.Where(a => a.Id == account).ExecuteUpdateAsync(u => u.SetProperty(a => a.OverdraftMonthlyRate, 8m).SetProperty(a => a.OverdraftInterestDay, 15));
        Assert.False(await WarnsAsync());
    }

    /// <summary>FINUX-17: o disponível à vista só existe com o saldo conferido no banco; os itens vão do saldo de hoje ao menor saldo, e o que o reduz aparece como ajuste.</summary>
    [Fact]
    public async Task TheAmountFreeToSpendOpensThePathToTheLowestBalanceAndSaysWhatReducesIt()
    {
        var (c, account) = await ArrangeCleanHistoryAsync("finux17-disponivel");
        var root = $"/api/financial-workspaces/{c.Workspace}";
        var category = (await JsonOf(await PostAsync(c, $"{root}/categories", new { name = "Despesas sintéticas", type = "Expense" }))).GetProperty("id").GetGuid();
        async Task<(string? Shown, JsonElement Part)> ReadAsync()
        {
            var shown = (await MonthOverviewAsync(c, "account", account)).GetProperty("decision").GetProperty("safeMargin").GetProperty("ownFundsAmount").GetString();
            return (shown, await JsonGetAsync(c, $"{root}/financial-dashboard/composition-items?competence={MonthStart:yyyy-MM}&scope=account&accountId={account}&code=OwnFunds"));
        }
        async Task PlanAsync(decimal amount) => Assert.Equal(HttpStatusCode.Created, (await PostAsync(c, $"{root}/planned-transactions",
            new { accountId = account, categoryId = category, type = "Expense", amount, dueDate = $"{Today:yyyy-MM-dd}", description = "Boleto" })).StatusCode);

        await PlanAsync(1200m);
        var (free, part) = await ReadAsync();
        Assert.Equal(("3800.00", "Complete", "3800.00"), (free, Text(part, "state"), Text(part, "total")));
        Assert.Equal([("StartingBalance", "5000.00"), ("Planned", "-1200.00")], part.GetProperty("items").EnumerateArray().Select(i => (Text(i, "kind"), Text(i, "amount"))));

        await PlanAsync(4000m); // o saldo ficaria em -200: nada livre, e o ajuste diz por quê
        (free, part) = await ReadAsync();
        Assert.Equal(("0.00", "Complete", "0.00"), (free, Text(part, "state"), Text(part, "total")));
        var adjustment = part.GetProperty("items").EnumerateArray().Last();
        Assert.Equal(("Adjustment", "200.00", "O saldo ficaria negativo: nada livre para gastar"), (Text(adjustment, "kind"), Text(adjustment, "amount"), Text(adjustment, "description")));
    }

    private async Task<JsonElement> MonthOverviewAsync(Ctx c, string scope, Guid? account = null) =>
        await JsonGetAsync(c, $"/api/financial-workspaces/{c.Workspace}/financial-dashboard/overview?competence={MonthStart:yyyy-MM}&scope={scope}" + (account is null ? "" : $"&accountId={account}"));

    [Fact]
    public async Task ACancelledMovementReplacedByAnEqualTransferNoLongerLimitsHistoryNorBlocksTheReconciliation()
    {
        var (c, account) = await ArrangeCleanHistoryAsync("fx06-replaced");
        var calculableFrom = Text(AccountOf(await ReconciliationAsync(c), account), "calculated", "calculableFrom");
        var other = (await JsonOf(await Send(c.Client, HttpMethod.Post, $"/api/financial-workspaces/{c.Workspace}/accounts", c.Session, new { name = "Conta sem integração", type = "Checking", financialScope = "PJ" }))).GetProperty("id").GetGuid();

        // Receita cancelada e ainda sem substituto: continua fora do saldo, visível como ignorada e limitando o histórico.
        await CancelImportedAsync(c, "cur");
        await SyncAsync(c);
        var cancelled = AccountOf(await ReconciliationAsync(c), account);
        Assert.Equal(("MovementsInReview", "Provisional"), (Text(cancelled, "status"), Text(cancelled, "bank", "reliability")));
        Assert.Equal((1, 1), (cancelled.GetProperty("review").GetProperty("count").GetInt32(), cancelled.GetProperty("review").GetProperty("ignoredByUser").GetInt32()));
        Assert.Equal("NotVerifiable", Text(await MonthOverviewAsync(c, "account", account), "cashFlow", "reconciliation", "status"));

        // O mesmo valor, na mesma data e direção, passa a existir como transferência: a conciliação volta antes mesmo da próxima sincronização.
        var created = await PostAsync(c, $"/api/financial-workspaces/{c.Workspace}/transfers",
            new { sourceAccountId = other, destinationAccountId = account, amount = 100m, transferDate = $"{MonthStart:yyyy-MM-dd}", description = "Entre contas próprias" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var transfer = (await JsonOf(created)).GetProperty("id").GetGuid();
        var replaced = AccountOf(await ReconciliationAsync(c), account);
        Assert.Equal(("NoDivergence", "0.00", 0), (Text(replaced, "status"), Text(replaced, "difference"), replaced.GetProperty("review").GetProperty("count").GetInt32()));
        Assert.Equal("Verified", Text(await MonthOverviewAsync(c, "account", account), "cashFlow", "reconciliation", "status"));

        // A sincronização seguinte devolve todo o histórico, sem mudar o saldo atual nem recriar a receita.
        await SyncAsync(c);
        var restored = AccountOf(await ReconciliationAsync(c), account);
        Assert.Equal(("Reliable", calculableFrom, "5000.00", "0.00"), (Text(restored, "bank", "reliability"), Text(restored, "calculated", "calculableFrom"), Text(restored, "calculated", "amount"), Text(restored, "difference")));
        Assert.DoesNotContain(await CoreAsync(c.Workspace), t => t.Amount == 100m);

        // Desfeito o substituto, a ignorada volta a aparecer: nada fica escondido.
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(c, $"/api/financial-workspaces/{c.Workspace}/transfers/{transfer}/cancel")).StatusCode);
        var undone = AccountOf(await ReconciliationAsync(c), account);
        Assert.Equal(("MovementsInReview", "DifferenceExplainedByReview", "100.00"), (Text(undone, "status"), Text(undone, "statusReason"), Text(undone, "difference")));
    }

    [Fact]
    public async Task AnotherEqualMovementOfTheSameDayIsNotASubstituteForTheCancelledOne()
    {
        var c = await ArrangeAsync("fx06-twins", seed: false);
        Pluggy.TransactionsByAccount[BankA] = [BankTx("seed", PreviousMonthStart.AddDays(2), 1000m, "SALARIO"), BankTx("twin-a", Today.AddDays(-3), -30m, "CAFE A"), BankTx("twin-b", Today.AddDays(-3), -30m, "CAFE B")];
        Pluggy.AccountsByItem[ItemA] = [BankAccount(BankA, ItemA, 940m)];
        var account = (await LinkBankAsync(c)).GetProperty("link").GetProperty("financialAccountId").GetGuid();
        await SyncAsync(c);

        await CancelImportedAsync(c, "twin-a");
        await SyncAsync(c);

        var result = AccountOf(await ReconciliationAsync(c), account);
        Assert.Equal(("MovementsInReview", "Provisional", 1), (Text(result, "status"), Text(result, "bank", "reliability"), result.GetProperty("review").GetProperty("count").GetInt32()));
    }

    /// <summary>Saldo inicial manual correto (4.150 + 850 = 5.000) e pendentes que o banco já descontou do saldo observado.</summary>
    private async Task<(Ctx C, Guid Account)> ArrangePendingDebitsAsync(string user, decimal observed, params decimal[] pending)
    {
        var (c, account) = await ArrangeCleanHistoryAsync(user);
        await SetOpeningAsync(c, account, "Conta", "PF", 4150m);
        Pluggy.TransactionsByAccount[BankA] = [.. Pluggy.TransactionsByAccount[BankA], .. pending.Select((amount, i) => Tx($"pending-{i}", BankA, 1, amount, "PENDING", description: $"JUROS LIMITE {i}", category: null))];
        Pluggy.AccountsByItem[ItemA] = [BankAccount(BankA, ItemA, observed) with { UpdatedAt = DateTimeOffset.UtcNow.AddMinutes(1) }];
        await SyncAsync(c);
        return (c, account);
    }

    [Fact]
    public async Task ADifferenceEqualToAPendingDebitIsExplainedButStaysOpenAndNothingIsAdjusted()
    {
        var (c, account) = await ArrangePendingDebitsAsync("fx06-pending", 4920m, -80m);
        await using var db = Db();
        var transactions = await db.FinancialTransactions.CountAsync();

        var result = AccountOf(await ReconciliationAsync(c), account);
        Assert.Equal(("DivergenceFound", "DifferenceExplainedByPending", "-80.00"), (Text(result, "status"), Text(result, "statusReason"), Text(result, "difference")));
        Assert.Equal(("JUROS LIMITE 0", "80.00", D(1)), (Text(result, "explainedByPending", "description"), Text(result, "explainedByPending", "amount"), Text(result, "explainedByPending", "date")));

        var overview = await MonthOverviewAsync(c, "all");
        var reconciliation = overview.GetProperty("cashFlow").GetProperty("reconciliation");
        Assert.Equal(("Divergent", "-80.00"), (Text(reconciliation, "status"), Text(reconciliation, "difference")));
        Assert.Equal("BankDifferenceExplainedByPending", Assert.Single(reconciliation.GetProperty("reasons").EnumerateArray()).GetString());
        Assert.Equal("JUROS LIMITE 0", Text(Assert.Single(reconciliation.GetProperty("byAccount").EnumerateArray()), "explainedByPending", "description"));
        var bridge = overview.GetProperty("monthlyResult").GetProperty("bridge");
        Assert.Equal(("80.00", JsonValueKind.Null), (Text(bridge, "bankDifferenceAtCutoff"), bridge.GetProperty("unreconciled").ValueKind));
        Assert.Equal("BankDifferenceExplainedByPending", Assert.Single(bridge.GetProperty("reasons").EnumerateArray()).GetString());
        Assert.Equal(transactions, await db.FinancialTransactions.CountAsync());
    }

    [Fact]
    public async Task TwoPendingDebitsOfTheSameValueAreAmbiguousAndExplainNothing()
    {
        var (c, account) = await ArrangePendingDebitsAsync("fx06-ambiguous", 4920m, -80m, -80m);

        var result = AccountOf(await ReconciliationAsync(c), account);

        Assert.Equal(("DivergenceFound", "UnexplainedDifference", JsonValueKind.Null), (Text(result, "status"), Text(result, "statusReason"), result.GetProperty("explainedByPending").ValueKind));
    }

    [Fact]
    public async Task EachAccountIsComparedOnItsOwnCutoffDateAndOppositeDifferencesNeverCancelOut()
    {
        var p = await ArrangeCashPairAsync("fx06-cutoffs", 200m);
        await SetOpeningAsync(p.C, p.PersonalAccount, "Itaú PF", "PF", 1000m); // 1000 + 200 − 40 = 1160
        await SetOpeningAsync(p.C, p.BusinessAccount, "Itaú PJ", "PJ", 5000m); // 5000 − 200 + 100 = 4900
        async Task<JsonElement> ObserveAsync(decimal personal, decimal business, int minutes)
        {
            Pluggy.AccountsByItem[ItemA] = [BankAccount(BankA, ItemA, personal) with { UpdatedAt = DateTimeOffset.UtcNow.AddMinutes(minutes) }];
            Pluggy.AccountsByItem[ItemB] = [BankAccount(BankB, ItemB, business) with { UpdatedAt = DateTimeOffset.UtcNow.AddDays(-2).AddMinutes(minutes) }];
            await SyncBothAsync(p);
            return await MonthOverviewAsync(p.C, "all");
        }

        var verified = (await ObserveAsync(1160m, 4900m, 0)).GetProperty("cashFlow").GetProperty("reconciliation");
        Assert.Equal(("Verified", "0.00", JsonValueKind.Null), (Text(verified, "status"), Text(verified, "difference"), verified.GetProperty("cutoffDate").ValueKind));
        Assert.Equal(2, verified.GetProperty("byAccount").EnumerateArray().Select(a => Text(a, "cutoffDate")).Distinct().Count());

        var opposite = (await ObserveAsync(1170m, 4890m, 1)).GetProperty("cashFlow").GetProperty("reconciliation");
        Assert.Equal(("Divergent", "0.00"), (Text(opposite, "status"), Text(opposite, "difference")));
        Assert.Equal(["-10.00", "10.00"], opposite.GetProperty("byAccount").EnumerateArray().Select(a => Text(a, "difference")).Order(StringComparer.Ordinal));

        // Só a PF diverge: a ressalva da decisão é dela, a PJ conferida não a herda.
        var onlyPersonal = await ObserveAsync(1170m, 4900m, 2);
        var caveats = onlyPersonal.GetProperty("decision").GetProperty("coverage").GetProperty("accounts").EnumerateArray()
            .ToDictionary(a => a.GetProperty("accountId").GetGuid(), a => a.GetProperty("caveats").EnumerateArray().Select(x => x.GetString()).ToList());
        Assert.Contains("BalanceDivergentFromBank", caveats[p.PersonalAccount]);
        Assert.DoesNotContain("BalanceDivergentFromBank", caveats[p.BusinessAccount]);
    }

    [Fact]
    public async Task TheMonthCoverageSeparatesWhatAwaitsADecisionFromWhatTheUserIgnored()
    {
        var (c, account) = await ArrangeReviewAsync("fx06-coverage");
        var loan = (await ReviewAsync(c)).GetProperty("items").EnumerateArray().Single(i => Text(i, "amount") == "5000.00").GetProperty("postingId").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(c, $"{Integration(c.Workspace)}/review/{loan}/resolve", new { resolution = "Ignore" })).StatusCode);

        var coverage = (await PlanActualAsync(c, $"?scope=account&accountId={account}")).GetProperty("coverage");

        Assert.Equal((2, 1, 1, 1), (coverage.GetProperty("reviewCount").GetInt32(), coverage.GetProperty("pendingDecisionCount").GetInt32(), coverage.GetProperty("ignoredByUserCount").GetInt32(), coverage.GetProperty("pendingDecisionInMonth").GetInt32()));
        var reasons = coverage.GetProperty("reasons").EnumerateArray().Select(r => r.GetString()).ToList();
        Assert.Contains("MovementsInReview", reasons); Assert.Contains("MovementsIgnoredByUser", reasons);
    }
}
