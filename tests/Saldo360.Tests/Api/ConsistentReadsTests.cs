using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Saldo360.Application;
using Saldo360.Application.MonthlyPlan;
using Saldo360.Domain.Common;
using Saldo360.Infrastructure.Persistence;
using Saldo360.Tests.Support;

namespace Saldo360.Tests.Api;

/// <summary>
/// Leitura única dos seis meses (<see cref="IConsistentReads"/>): os mesmos números do caminho original, menos idas ao banco, e nunca uma mistura de antes e depois de um pagamento.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "CORE")]
[Trait("Area", "Planning")]
[Trait("Dependency", "PostgreSQL")]
public sealed class ConsistentReadsTests(PostgresFixture postgres) : PostgresApiTestBase(postgres)
{
    private static DateOnly Today => BusinessCalendar.Today(DateTimeOffset.UtcNow);
    private static DateOnly Month => new(Today.Year, Today.Month, 1);
    private sealed record IdDto(Guid Id);
    private sealed record Setup(string Session, WorkspaceDto Workspace, Guid Pf, Guid Pj, Guid Expense)
    {
        public string Root => $"/api/financial-workspaces/{Workspace.Id}";
    }

    private async Task<Guid> CreateAsync(string session, string root, string path, object body)
    {
        var response = await SendWithCsrfAsync(HttpMethod.Post, $"{root}/{path}", session, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await ReadAsync<IdDto>(response)).Id;
    }

    /// <summary>PF no cheque especial (com juros), PJ com previsão de receita por hora, cartão pago pela PF e obrigação fixa: tudo o que os blocos dos seis meses repetem.</summary>
    private async Task<Setup> ArrangeAsync(string name)
    {
        var session = await SignInAsync(name);
        var workspace = await CreateWorkspaceAsync(session);
        var root = $"/api/financial-workspaces/{workspace.Id}";
        var pf = await CreateAsync(session, root, "accounts", new { name = "PF", type = "Checking", financialScope = "PF", isPrimary = true, openingBalance = "-500.00", openingBalanceDate = Month.AddMonths(-1) });
        var pj = await CreateAsync(session, root, "accounts", new { name = "PJ", type = "Checking", financialScope = "PJ", openingBalance = "9000.00", openingBalanceDate = Month.AddMonths(-1) });
        var expense = await CreateAsync(session, root, "categories", new { name = "Moradia", type = "Expense" });
        await CreateAsync(session, root, "recurrences", new
        {
            accountId = pf, categoryId = expense, type = "Expense", description = "Aluguel", amount = "1200.00", isEstimated = false, frequency = "Monthly", interval = 1, startDate = Month, dayOfMonth = 28,
        });
        var card = await CreateAsync(session, root, "credit-cards", new { name = "Cartão", issuer = "Banco", creditLimit = "5000.00", closingDay = 20, dueDay = 28, defaultPaymentAccountId = pf });
        await CreateAsync(session, root, $"credit-cards/{card}/purchases", new
        {
            categoryId = expense, description = "Geladeira", totalAmount = "900.00", purchaseDate = Month, installmentCount = 3, amountMode = "Total", previouslyPaidInstallments = 0,
            firstPendingCompetence = Month, expenseNature = (string?)null,
        });
        var forecast = await SendWithCsrfAsync(HttpMethod.Put, $"{root}/monthly-plan/income-forecast", session, new
        {
            accountId = pj, hourlyRate = "100.00", hoursPerDay = "8", paymentDay = 28, paymentOffsetMonths = 1, taxReservePercent = "11.00", operationalReserve = "0.00", isActive = true,
        });
        Assert.True(forecast.IsSuccessStatusCode, await forecast.Content.ReadAsStringAsync());
        await using (var db = Db())
            await db.FinancialAccounts.Where(a => a.Id == pf).ExecuteUpdateAsync(a => a.SetProperty(x => x.OverdraftLimit, 5000m).SetProperty(x => x.OverdraftMonthlyRate, 8m).SetProperty(x => x.OverdraftInterestDay, 1));
        return new(session, workspace, pf, pj, expense);
    }

    private Task<Guid> PayAsync(Setup setup, string amount) => CreateAsync(setup.Session, setup.Root, "transactions", new
    {
        accountId = setup.Pf, categoryId = setup.Expense, type = "Expense", amount, transactionDate = Today, description = "Pagamento",
    });

    /// <summary>Conta os comandos do contexto da leitura e, no comando escolhido, executa uma ação de outra requisição antes de ele rodar.</summary>
    private sealed class CommandWatch(DbContext context, int interruptAt, Action? interrupt) : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private readonly List<IDisposable> _subscriptions = [];
        public int Count { get; private set; }
        public void OnNext(DiagnosticListener listener) { if (listener.Name == DbLoggerCategory.Name) _subscriptions.Add(listener.Subscribe(this)); }
        public void OnNext(KeyValuePair<string, object?> entry)
        {
            if (entry.Key != RelationalEventId.CommandExecuting.Name || entry.Value is not CommandEventData data || !ReferenceEquals(data.Context, context)) return;
            if (++Count == interruptAt) interrupt?.Invoke();
        }
        public void OnCompleted() { }
        public void OnError(Exception error) { }
        public void Dispose() => _subscriptions.ForEach(s => s.Dispose());
    }

    private async Task<(string Plan, int Commands)> SixMonthsAsync(Setup setup, bool consistent, string scope = "primary", Guid? account = null, int interruptAt = 0, Action? interrupt = null)
    {
        using var services = Factory.Services.CreateScope();
        services.ServiceProvider.GetRequiredService<IConsistentReads>().Enabled = consistent;
        using var watch = new CommandWatch(services.ServiceProvider.GetRequiredService<Saldo360DbContext>(), interruptAt, interrupt);
        using var subscription = DiagnosticListener.AllListeners.Subscribe(watch);
        var result = await services.ServiceProvider.GetRequiredService<MonthlyPlanService>()
            .SixMonthsAsync(setup.Workspace.Id, setup.Workspace.OwnerUserId, Month.ToString("yyyy-MM"), scope, account, default);
        Assert.NotNull(result.Value!.Integrated); // PJ + PF: o caminho completo
        return (JsonSerializer.Serialize(result.Value), watch.Count);
    }

    [Fact]
    public async Task TheSixMonthsAreIdenticalToTheOriginalPathInEveryScope_AlsoRightAfterAPayment()
    {
        var setup = await ArrangeAsync("leitura-unica-iguais");
        var first = "";
        foreach (var paid in new[] { false, true })
        {
            if (paid) await PayAsync(setup, "1200.00");
            foreach (var (scope, account) in new[] { ("primary", (Guid?)null), ("all", null), ("account", setup.Pj) })
            {
                var original = await SixMonthsAsync(setup, false, scope, account);
                var single = await SixMonthsAsync(setup, true, scope, account);
                Assert.Equal(original.Plan, single.Plan);
                Assert.True(single.Commands * 2 < original.Commands, $"{scope}: {original.Commands} -> {single.Commands} comandos");
            }
            var primary = (await SixMonthsAsync(setup, true)).Plan;
            Assert.NotEqual(first, primary); // o pagamento mudou a tela
            first = primary;
        }
    }

    [Fact]
    public async Task APaymentRecordedWhileTheMonthsAreBeingReadNeverAppearsInOnlyPartOfThem()
    {
        var setup = await ArrangeAsync("leitura-unica-meio");
        var commands = (await SixMonthsAsync(setup, true)).Commands;
        // Começo, meio e fim da montagem: nos três, a resposta é inteira a de antes do pagamento, e a leitura seguinte já o mostra.
        foreach (var interruptAt in new[] { commands / 5, commands / 2, commands * 4 / 5 })
        {
            var before = (await SixMonthsAsync(setup, true)).Plan;
            var paid = false;
            var during = (await SixMonthsAsync(setup, true, interruptAt: interruptAt, interrupt: () =>
            {
                Task.Run(() => PayAsync(setup, "100.00")).GetAwaiter().GetResult();
                paid = true;
            })).Plan;

            Assert.True(paid);
            Assert.Equal(before, during);
            Assert.NotEqual(before, (await SixMonthsAsync(setup, true)).Plan);
        }
    }

    [Fact]
    public async Task AWindowAlreadyOpenAroundItDoesNotBringDataFromBeforeThePayment()
    {
        var setup = await ArrangeAsync("leitura-unica-janela");
        using var services = Factory.Services.CreateScope();
        using var outer = services.ServiceProvider.GetRequiredService<Saldo360.Application.Calendar.ICalendarSnapshotSharing>().Begin();
        var reads = services.ServiceProvider.GetRequiredService<IConsistentReads>();
        var plans = services.ServiceProvider.GetRequiredService<MonthlyPlanService>();
        async Task<string> LoadAsync() => JsonSerializer.Serialize((await plans.SixMonthsAsync(setup.Workspace.Id, setup.Workspace.OwnerUserId, Month.ToString("yyyy-MM"), "primary", null, default)).Value);

        reads.Enabled = false;
        await LoadAsync(); // a janela de fora guarda os saldos de antes
        await PayAsync(setup, "100.00");
        reads.Enabled = true;

        Assert.Equal((await SixMonthsAsync(setup, false)).Plan, await LoadAsync());
    }

    [Fact]
    public async Task NothingCanBeWrittenInsideTheSingleReadAndTheRequestKeepsWorkingAfterAFailure()
    {
        var setup = await ArrangeAsync("leitura-unica-gravar");
        using var services = Factory.Services.CreateScope();
        var reads = services.ServiceProvider.GetRequiredService<IConsistentReads>();
        var db = services.ServiceProvider.GetRequiredService<Saldo360DbContext>();

        var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => reads.RunAsync(
            () => db.FinancialAccounts.Where(a => a.Id == setup.Pf).ExecuteUpdateAsync(a => a.SetProperty(x => x.Name, "Outro nome")), default));

        Assert.Equal("25006", error.SqlState); // read_only_sql_transaction
        Assert.Null(db.Database.CurrentTransaction);
        Assert.Equal("PF", await reads.RunAsync(() => db.FinancialAccounts.Where(a => a.Id == setup.Pf).Select(a => a.Name).SingleAsync(), default));
        Assert.Null(db.Database.CurrentTransaction);
    }
}
