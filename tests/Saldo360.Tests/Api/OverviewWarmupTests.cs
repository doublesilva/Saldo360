using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Saldo360.Domain.Common;
using Saldo360.Infrastructure.Dashboard;
using Saldo360.Tests.Support;

namespace Saldo360.Tests.Api;

/// <summary>
/// FINUX-38: ao iniciar, a API lê uma vez a Visão Geral e os seis meses para a primeira abertura depois do deploy não ser lenta. Só lê, não impede a API de responder
/// e uma falha vira apenas um aviso.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "CORE")]
[Trait("Area", "Dashboard")]
[Trait("Dependency", "PostgreSQL")]
public sealed class OverviewWarmupTests(PostgresFixture postgres) : PostgresApiTestBase(postgres)
{
    private static readonly Dictionary<string, string?> Enabled = new() { ["OverviewWarmup:Enabled"] = "true" };

    private sealed record IdDto(Guid Id);

    private async Task<WorkspaceDto> ArrangeAsync(string user, bool withTransaction)
    {
        var session = await SignInAsync(user);
        var workspace = await CreateWorkspaceAsync(session);
        if (!withTransaction) return workspace;
        var root = $"/api/financial-workspaces/{workspace.Id}";
        var today = BusinessCalendar.Today(DateTimeOffset.UtcNow);
        async Task<Guid> Create(string path, object body)
        {
            var response = await SendWithCsrfAsync(HttpMethod.Post, $"{root}/{path}", session, body);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            return (await ReadAsync<IdDto>(response)).Id;
        }
        var account = await Create("accounts", new { name = "Conta", type = "Checking", financialScope = "PF", isPrimary = true, openingBalance = "1000.00", openingBalanceDate = today.AddMonths(-1) });
        var category = await Create("categories", new { name = "Despesas", type = "Expense" });
        await Create("budgets", new { competence = $"{today:yyyy-MM}" });
        await Create("transactions", new { accountId = account, categoryId = category, type = "Expense", amount = "35.00", transactionDate = today, description = "Gasto sintético" });
        return workspace;
    }

    /// <summary>Espera o desfecho do aquecimento (terminou, pulou ou falhou) no log da API.</summary>
    private static async Task<CapturedLogEntry> OutcomeAsync(Saldo360ApiFactory factory)
    {
        for (var attempt = 0; attempt < 600; attempt++)
        {
            if (factory.Logs.StructuredEntries.FirstOrDefault(e => e.Category.EndsWith(nameof(OverviewWarmupHostedService), StringComparison.Ordinal)) is { } entry) return entry;
            await Task.Delay(100);
        }
        throw new Xunit.Sdk.XunitException("O aquecimento não registrou nenhum desfecho em 60 s.");
    }

    private static HttpClient Start(Saldo360ApiFactory factory) => factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });

    [Fact]
    public async Task ReadsTheOverviewAndTheSixMonthsWithoutWritingAnything()
    {
        await ArrangeAsync("warmup", withTransaction: true);
        // Banco em modo somente leitura: qualquer gravação durante o aquecimento falharia e apareceria como aviso.
        var readOnly = new NpgsqlConnectionStringBuilder(ConnectionString) { Options = "-c default_transaction_read_only=on" }.ConnectionString;
        await using var factory = new Saldo360ApiFactory(readOnly, Enabled);
        using var client = Start(factory);

        var outcome = await OutcomeAsync(factory);

        Assert.Equal((LogLevel.Information, "Allowed", "Allowed"), (outcome.Level, $"{outcome.Properties["Overview"]}", $"{outcome.Properties["SixMonths"]}"));
        Assert.DoesNotContain("35", outcome.Message.Replace($"{outcome.Properties["ElapsedMs"]}", ""), StringComparison.Ordinal); // nenhum valor financeiro no log
    }

    [Fact]
    public async Task UsesTheWorkspaceWithMostTransactionsBecauseAnEmptyOneSkipsMostOfTheWork()
    {
        await ArrangeAsync("warmup-vazio", withTransaction: false);
        var busy = await ArrangeAsync("warmup-cheio", withTransaction: true);
        await ArrangeAsync("warmup-vazio-2", withTransaction: false);

        var target = await ActivatorUtilities.CreateInstance<OverviewWarmupHostedService>(Factory.Services).FindWorkspaceAsync(CancellationToken.None);

        Assert.Equal((busy.Id, busy.OwnerUserId), (target!.Id, target.OwnerUserId));
    }

    [Fact]
    public async Task AnInstallationWithoutWorkspacesSkipsTheWarmup()
    {
        await using var factory = new Saldo360ApiFactory(ConnectionString, Enabled);
        using var client = Start(factory);
        var outcome = await OutcomeAsync(factory);
        Assert.Equal(LogLevel.Information, outcome.Level);
        Assert.Contains("skipped", outcome.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFailureIsOnlyAWarningAndTheApiKeepsAnswering()
    {
        var missing = new NpgsqlConnectionStringBuilder(ConnectionString) { Database = "banco_que_nao_existe" }.ConnectionString;
        await using var factory = new Saldo360ApiFactory(missing, Enabled);
        using var client = Start(factory);

        var outcome = await OutcomeAsync(factory);

        Assert.Equal(LogLevel.Warning, outcome.Level);
        Assert.Null(outcome.Exception);
        Assert.DoesNotContain("banco_que_nao_existe", outcome.Message, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
    }

    [Fact]
    public void IsOffUnlessConfigured() => Assert.False(Factory.Services.GetRequiredService<OverviewWarmupOptions>().Enabled);
}
