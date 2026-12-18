using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Saldo360.Application.Classification;
using Saldo360.Application.Pluggy;
using Saldo360.Application.Workspaces;
using Saldo360.Domain.Accounts;
using Saldo360.Domain.Pluggy;
using Saldo360.Infrastructure.Dashboard;
using Saldo360.Infrastructure.Pluggy;
using Saldo360.Infrastructure.Workspaces;
using Saldo360.Tests.Support;

namespace Saldo360.Tests.Pluggy;

/// <summary>
/// "Zerar orçamento" que termina no meio de uma operação da Pluggy: nada iniciado antes pode deixar sobra no orçamento zerado, e os outros orçamentos seguem normais.
/// API real sobre PostgreSQL, cliente Pluggy e IA simulados; o zerar roda no ponto exato em que a operação consulta a Pluggy ou a IA.
/// </summary>
[Collection(PostgresSecondaryCollection.Name)]
[Trait("Category", "CORE")]
[Trait("Area", "Pluggy")]
[Trait("Dependency", "PostgreSQL")]
public sealed class PluggyResetRaceTests(PostgresFixture postgres) : PluggyApiTestBase(postgres)
{
    private const string Conflict = "FINANCIAL_WORKSPACE_RESET_CONFLICT";

    /// <summary>O cliente simulado com um ponto de parada na consulta ao Item.</summary>
    private sealed class GatedClient(IPluggyClient inner) : IPluggyClient
    {
        public Func<Task>? BeforeItem { get; set; }
        public async Task<PluggyItem> GetItemAsync(string itemId, CancellationToken ct) { if (BeforeItem is { } gate) await gate(); return await inner.GetItemAsync(itemId, ct); }
        public Task<IReadOnlyList<PluggyAccount>> ListAccountsAsync(string itemId, CancellationToken ct) => inner.ListAccountsAsync(itemId, ct);
        public Task<PluggyAccount> GetAccountAsync(string accountId, CancellationToken ct) => inner.GetAccountAsync(accountId, ct);
        public Task<PluggyCursorPage<PluggyTransaction>> ListTransactionsAsync(string accountId, DateOnly? from, DateOnly? to, string? after, CancellationToken ct) => inner.ListTransactionsAsync(accountId, from, to, after, ct);
        public Task<PluggyCursorPage<PluggyTransaction>> ListTransactionsByIdsAsync(string accountId, IReadOnlyList<string> ids, CancellationToken ct) => inner.ListTransactionsByIdsAsync(accountId, ids, ct);
        public Task<PluggyPage<PluggyBill>> ListBillsAsync(string accountId, int page, int pageSize, CancellationToken ct) => inner.ListBillsAsync(accountId, page, pageSize, ct);
        public Task<IReadOnlyList<PluggyLoan>> ListLoansAsync(string itemId, CancellationToken ct) => inner.ListLoansAsync(itemId, ct);
        public Task<IReadOnlyList<PluggyInvestment>> ListInvestmentsAsync(string itemId, CancellationToken ct) => inner.ListInvestmentsAsync(itemId, ct);
    }

    /// <summary>A IA simulada com um ponto de parada entre ler a preferência de categorizar e abrir a execução.</summary>
    private sealed class GatedModel(FakeFinancialClassificationModel inner) : IFinancialClassificationModel
    {
        public Func<Task>? OnAvailable { get; set; }
        public bool IsAvailable { get { OnAvailable?.Invoke().GetAwaiter().GetResult(); return inner.IsAvailable; } }
        public string ModelName => inner.ModelName;
        public Task<FinancialModelResponse> ClassifyAsync(FinancialModelRequest request, CancellationToken ct) => inner.ClassifyAsync(request, ct);
    }

    private sealed record Ctx(string Session, Guid Workspace, Guid Owner, Guid Connection, Guid Account);

    private GatedClient gatedClient = null!;
    private GatedModel gatedModel = null!;
    private WebApplicationFactory<Program>? host;
    private HttpClient api = null!;

    private WebApplicationFactory<Program> Host()
    {
        if (host is not null) return host;
        gatedClient = new(Pluggy);
        gatedModel = new(Ai);
        host = Factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Pluggy:Enabled", "true");
            builder.UseSetting("Pluggy:ImportEnabled", "true");
            builder.UseSetting("Pluggy:ClientId", "client-sintetico");
            builder.UseSetting("Pluggy:ClientSecret", "segredo-sintetico");
            builder.UseSetting("Pluggy:SyncPageDelayMilliseconds", "0");
            builder.UseSetting("Pluggy:AutoSync:Enabled", "true");
            builder.UseSetting("Pluggy:AutoSync:StartupDelaySeconds", "3600"); // o serviço em segundo plano fica ocioso: os testes acionam o runner
            builder.UseSetting("Pluggy:AutoSync:ConnectionDelaySeconds", "0");
            builder.UseSetting("AiAgent:Enabled", "true");
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<IPluggyClient>(gatedClient);
                services.AddSingleton<IFinancialClassificationModel>(gatedModel);
                services.AddSingleton(new FinancialClassificationOptions { AiEnabled = true, RetryDelayMilliseconds = 0 });
            });
        });
        api = host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new("https://localhost"), HandleCookies = false, AllowAutoRedirect = false });
        return host;
    }

    private static string Integration(Guid workspace) => $"/api/financial-workspaces/{workspace}/pluggy-integration";

    private async Task<Ctx> ArrangeAsync(string user = "race-owner", string item = ItemA, string bank = BankA)
    {
        Host();
        var session = await SignInAsync(user);
        var workspace = await CreateWorkspaceAsync(session);
        var connection = await LinkAsync(api, session, workspace.Id, item, "Conexão");
        Pluggy.TransactionsByAccount[bank] = [FakePluggyClient.Transaction("t-" + user, bank, DateTime.UtcNow.AddDays(-3).ToString("yyyy-MM-dd"), -10m)];
        var linked = await Send(api, HttpMethod.Post, $"{Integration(workspace.Id)}/links", session,
            new { connectionId = connection, pluggyAccountId = bank, mode = "CreateNew", name = "Conta", financialScope = "PF" });
        Assert.Equal(HttpStatusCode.Created, linked.StatusCode);
        await using var db = Db();
        var account = await db.PluggyAccountLinks.Where(l => l.WorkspaceId == workspace.Id).Select(l => l.FinancialAccountId!.Value).SingleAsync();
        return new(session, workspace.Id, workspace.OwnerUserId, connection, account);
    }

    private async Task ResetAsync(Ctx c)
    {
        using var independent = FinancialWriteScope.Enter(c.Workspace); // requisição própria, não o contexto da operação suspensa
        await using var db = Db();
        await new FinancialWorkspaceResetService(db).ResetAsync(c.Workspace, c.Owner, "APAGAR ORÇAMENTO", "synthetic", default);
    }

    private (Func<Task> Gate, Func<bool> Reached) ResetOnce(Ctx c)
    {
        var done = false;
        return (async () => { if (done) return; done = true; await ResetAsync(c); }, () => done);
    }

    private async Task AssertEmptyAsync(Ctx c)
    {
        await using var db = Db();
        var preview = await new FinancialWorkspaceResetService(db).PreviewAsync(c.Workspace, c.Owner, default);
        Assert.DoesNotContain(preview.Counts, x => x.Value != 0);
    }

    private async Task<PluggyAutoSyncSummary> PassAsync()
    {
        using var scope = Host().Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<PluggyAutoSyncRunner>().RunDueAsync(default);
    }

    // ---- Operações por requisição ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AConnectionAddedDuringAReset_IsRefused()
    {
        var c = await ArrangeAsync();
        var (gate, reached) = ResetOnce(c);
        gatedClient.BeforeItem = gate;

        var response = await Send(api, HttpMethod.Post, $"{Root(c.Workspace)}/connections", c.Session, new { itemId = ItemB, label = "Nova" });

        Assert.True(reached());
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("FINANCIAL_WORKSPACE_CHANGED", (await JsonOf(response)).GetProperty("code").GetString());
        await AssertEmptyAsync(c);
    }

    [Fact]
    public async Task AManualSyncOvertakenByAReset_AnswersConflictAndLeavesNothing()
    {
        var c = await ArrangeAsync();
        var (gate, reached) = ResetOnce(c);
        Pluggy.BeforeTransactions = _ => gate();

        var response = await Send(api, HttpMethod.Post, $"{Root(c.Workspace)}/connections/{c.Connection}/sync", c.Session);

        Assert.True(reached());
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        await AssertEmptyAsync(c);
    }

    [Fact]
    public async Task SettingsRecoveryJobAndOverdraftSnapshotStartedBeforeAReset_AreRefused()
    {
        var c = await ArrangeAsync();
        using var request = FinancialWriteScope.Enter(c.Workspace);
        await using var settingsDb = Db(); await using var snapshotDb = Db();
        _ = await settingsDb.FinancialWorkspaces.AsNoTracking().CountAsync(); // a primeira leitura captura a versão anterior ao zerar
        await ResetAsync(c);
        var now = DateTimeOffset.UtcNow;
        var month = new DateOnly(2026, 10, 1);
        using var services = Host().Services.CreateScope();

        async Task RefusedAsync(Func<Task> write) =>
            Assert.Equal(Conflict, Assert.IsType<PostgresException>((await Assert.ThrowsAsync<DbUpdateException>(write)).InnerException).MessageText);
        await RefusedAsync(() => new PluggyAutomationRepository(settingsDb).SaveSettingsAsync(c.Workspace, c.Owner, s => s.SetSyncPaused(true, c.Owner, now), now, default));
        await RefusedAsync(() => services.ServiceProvider.GetRequiredService<IPluggyPostingEngine>().ExecuteRecoveryJobAsync(c.Workspace, c.Owner, Guid.NewGuid(), default));
        await RefusedAsync(() => new OverdraftRecoveryRepository(snapshotDb).AddIfAbsentAsync(
            OverdraftRecoverySnapshot.Create(c.Workspace, c.Account, month, -100m, month, 0m, 0m, -50m, "Complete", string.Empty, now), default));
        await AssertEmptyAsync(c);
    }

    // ---- Sincronização automática (sem requisição: o escopo é o da conexão) ----------------------------------------------------------

    [Fact]
    public async Task AScheduledSyncOvertakenByAReset_LeavesNothingAndTheOtherBudgetStillSyncs()
    {
        var c = await ArrangeAsync();
        var other = await ArrangeAsync("race-other", ItemB, BankB);
        var (gate, reached) = ResetOnce(c);
        Pluggy.BeforeTransactions = account => account == BankA ? gate() : Task.CompletedTask;

        var summary = await PassAsync();

        Assert.True(reached());
        Assert.Equal((2, 1, 1), (summary.Considered, summary.Synced, summary.Failed));
        await AssertEmptyAsync(c);
        await using var db = Db();
        Assert.Equal(PluggySyncStatus.Completed, (await db.PluggySyncRuns.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(other.Workspace, (await db.PluggyImportedTransactions.AsNoTracking().SingleAsync()).WorkspaceId);
    }

    [Fact]
    public async Task ACategorizationAfterTheScheduledSyncOvertakenByAReset_LeavesNothingAndTheOtherBudgetStillSyncs()
    {
        var c = await ArrangeAsync();
        var other = await ArrangeAsync("race-other", ItemB, BankB);
        Ai.Available = true;
        var saved = await Send(api, HttpMethod.Put, $"{Integration(c.Workspace)}/automation", c.Session, new { categorizeAfterSync = true, confirmExternal = true });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var (gate, reached) = ResetOnce(c);
        gatedModel.OnAvailable = gate;

        var summary = await PassAsync();

        Assert.True(reached());
        Assert.Equal((2, 1, 1), (summary.Considered, summary.Synced, summary.Failed));
        await AssertEmptyAsync(c);
        await using var db = Db();
        Assert.Equal(other.Workspace, (await db.PluggySyncRuns.AsNoTracking().SingleAsync()).WorkspaceId);
    }

    [Fact]
    public async Task AnOrdinaryFailureIsStillRecordedInTheRunAndInTheConnectionState()
    {
        var c = await ArrangeAsync();
        Pluggy.Failures[$"accounts:{ItemA}"] = new PluggyException(PluggyFailureKind.Unavailable, 503);

        var summary = await PassAsync();

        Assert.Equal((1, 1), (summary.Considered, summary.Failed));
        await using var db = Db();
        var run = await db.PluggySyncRuns.AsNoTracking().SingleAsync(r => r.ConnectionId == c.Connection);
        var state = await db.PluggySyncStates.AsNoTracking().SingleAsync(s => s.ConnectionId == c.Connection);
        Assert.Equal((PluggySyncStatus.Failed, "Unavailable"), (run.Status, run.ErrorSummary));
        Assert.Equal((PluggySyncOutcome.Failed, 1), (state.LastOutcome, state.ConsecutiveFailures));
    }

    [Fact]
    public async Task TheClaimWaitsForAResetInProgressWithoutDeadlock()
    {
        var c = await ArrangeAsync();
        await PassAsync();
        await using var resetDb = Db(); await using var claimDb = Db(); await using var observer = Db();
        await resetDb.Database.ExecuteSqlAsync($"UPDATE pluggy_sync_states SET next_attempt_at = now() - interval '1 minute', claimed_until = NULL");
        var now = DateTimeOffset.UtcNow;
        // Mesma ordem do zerar: trava o orçamento e só depois apaga as linhas.
        await using var reset = await resetDb.Database.BeginTransactionAsync();
        await resetDb.Database.ExecuteSqlAsync($"SELECT id FROM financial_workspaces WHERE id = {c.Workspace} FOR UPDATE");

        var claim = Task.Run(() => new PluggySyncStateRepository(claimDb).TryClaimAsync(c.Workspace, c.Connection, now, now.AddMinutes(20), default));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (await observer.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'").SingleAsync(timeout.Token) == 0)
            await Task.Delay(25, timeout.Token);

        Assert.Equal(1, await resetDb.Database.ExecuteSqlAsync($"DELETE FROM pluggy_sync_states WHERE workspace_id = {c.Workspace}"));
        await reset.CommitAsync();
        Assert.False(await claim); // a linha não existe mais: nada a reservar
    }
}
