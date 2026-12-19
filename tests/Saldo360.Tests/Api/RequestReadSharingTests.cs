using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saldo360.Application;
using Saldo360.Application.Accounts.Reconciliation;
using Saldo360.Application.Budgets;
using Saldo360.Application.Dashboard.Overview;
using Saldo360.Domain.Common;
using Saldo360.Infrastructure.Persistence;
using Saldo360.Infrastructure.Recurrences;
using Saldo360.Tests.Support;

namespace Saldo360.Tests.Api;

/// <summary>
/// Janela de leituras repetidas (<see cref="IRequestReadSharing"/>): reaproveita dentro da requisição, nunca devolve dado anterior a uma gravação e não muda nenhum número da Visão Geral.
/// </summary>
[Collection(PostgresSecondaryCollection.Name)]
[Trait("Category", "CORE")]
[Trait("Area", "Dashboard")]
[Trait("Dependency", "PostgreSQL")]
public sealed class RequestReadSharingTests(PostgresFixture postgres) : PostgresApiTestBase(postgres)
{
    private static DateOnly Today => BusinessCalendar.Today(DateTimeOffset.UtcNow);
    private static DateOnly Month => new(Today.Year, Today.Month, 1);
    private static DateOnly MonthEnd => Month.AddMonths(1).AddDays(-1);
    private sealed record IdDto(Guid Id);
    private sealed record Setup(string Session, WorkspaceDto Workspace, Guid Account, Guid Expense)
    {
        public string Root => $"/api/financial-workspaces/{Workspace.Id}";
    }

    private async Task<Guid> CreateAsync(Setup setup, string path, object body) => await CreateAsync(setup.Session, setup.Root, path, body);

    private async Task<Guid> CreateAsync(string session, string root, string path, object body)
    {
        var response = await SendWithCsrfAsync(HttpMethod.Post, $"{root}/{path}", session, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await ReadAsync<IdDto>(response)).Id;
    }

    private async Task<Setup> ArrangeAsync(string name)
    {
        var session = await SignInAsync(name);
        var workspace = await CreateWorkspaceAsync(session);
        var root = $"/api/financial-workspaces/{workspace.Id}";
        var account = await CreateAsync(session, root, "accounts", new { name = "PF", type = "Checking", financialScope = "PF", isPrimary = true, openingBalance = "3000.00", openingBalanceDate = Month.AddMonths(-1) });
        var expense = await CreateAsync(session, root, "categories", new { name = "Moradia", type = "Expense" });
        var setup = new Setup(session, workspace, account, expense);
        await RecurrenceAsync(setup, "Aluguel", "1200.00");
        return setup;
    }

    private Task<Guid> RecurrenceAsync(Setup setup, string description, string amount) => CreateAsync(setup, "recurrences", new
    {
        accountId = setup.Account, categoryId = setup.Expense, type = "Expense", description, amount, isEstimated = false, frequency = "Monthly", interval = 1, startDate = Month, dayOfMonth = MonthEnd.Day,
    });

    private static Task<List<Saldo360.Application.Recurrences.FixedObligation>> ObligationsAsync(Saldo360DbContext db, Guid workspace) =>
        FixedObligationReader.LoadAsync(db, workspace, Month, MonthEnd, Today, default);

    [Fact]
    public async Task RepeatedReadsAreSharedOnlyInsideTheWindow()
    {
        var setup = await ArrangeAsync("leituras-janela");
        using var scope = Factory.Services.CreateScope();
        var sharing = scope.ServiceProvider.GetRequiredService<IRequestReadSharing>();
        var db = scope.ServiceProvider.GetRequiredService<Saldo360DbContext>();
        var layers = scope.ServiceProvider.GetRequiredService<IBudgetLayerReader>();
        var balances = scope.ServiceProvider.GetRequiredService<IAccountBalanceReconciliationRepository>();

        var original = JsonSerializer.Serialize(await ObligationsAsync(db, setup.Workspace.Id));
        await ObligationsAsync(db, setup.Workspace.Id);
        Assert.Equal((0, 0), sharing.Reads); // fora da janela: sempre o banco

        using (sharing.Begin())
        {
            Assert.Equal(original, JsonSerializer.Serialize(await ObligationsAsync(db, setup.Workspace.Id)));
            Assert.Equal(original, JsonSerializer.Serialize(await ObligationsAsync(db, setup.Workspace.Id)));
            Assert.Equal((1, 1), sharing.Reads);

            // Período é parte da chave: outro intervalo é outra leitura.
            await layers.ReadAsync(setup.Workspace.Id, Month, Month.AddMonths(1), default);
            await layers.ReadAsync(setup.Workspace.Id, Month, Month.AddMonths(2), default);
            await layers.ReadAsync(setup.Workspace.Id, Month, Month.AddMonths(1), default);
            Assert.Equal((3, 2), sharing.Reads);

            // Conta é parte da chave: a conciliação de uma conta não atende a de todas.
            await balances.LoadAsync(setup.Workspace.Id, null, default);
            await balances.LoadAsync(setup.Workspace.Id, setup.Account, default);
            Assert.Equal((5, 2), sharing.Reads);

            sharing.Enabled = false;
            await ObligationsAsync(db, setup.Workspace.Id);
            Assert.Equal((5, 2), sharing.Reads);
            sharing.Enabled = true;
        }

        using (sharing.Begin()) await ObligationsAsync(db, setup.Workspace.Id);
        Assert.Equal((6, 2), sharing.Reads); // a janela anterior não deixa nada para a seguinte
    }

    [Fact]
    public async Task EachWorkspaceHasItsOwnReads()
    {
        var first = await ArrangeAsync("leituras-a");
        var second = await ArrangeAsync("leituras-b");
        await RecurrenceAsync(second, "Condomínio", "450.00");
        using var scope = Factory.Services.CreateScope();
        var sharing = scope.ServiceProvider.GetRequiredService<IRequestReadSharing>();
        var db = scope.ServiceProvider.GetRequiredService<Saldo360DbContext>();
        using var window = sharing.Begin();

        Assert.Single(await ObligationsAsync(db, first.Workspace.Id));
        Assert.Equal(2, (await ObligationsAsync(db, second.Workspace.Id)).Count);
        Assert.Equal((2, 0), sharing.Reads);
    }

    [Fact]
    public async Task AWriteByAnotherRequestIsSeenByTheNextReadOfTheSameWindow()
    {
        var setup = await ArrangeAsync("leituras-gravacao");
        using var scope = Factory.Services.CreateScope();
        var sharing = scope.ServiceProvider.GetRequiredService<IRequestReadSharing>();
        var db = scope.ServiceProvider.GetRequiredService<Saldo360DbContext>();
        using var window = sharing.Begin();

        Assert.Single(await ObligationsAsync(db, setup.Workspace.Id));
        await RecurrenceAsync(setup, "Condomínio", "450.00"); // outra requisição grava no meio da montagem da tela
        var after = await ObligationsAsync(db, setup.Workspace.Id);

        Assert.Equal(["Aluguel", "Condomínio"], after.Select(o => o.Description));
        Assert.Equal(0, sharing.Reads.Reused);
    }

    [Fact]
    public async Task AConsistentTransactionNeverMixesReadsFromBeforeOrAfterItsOwnSnapshot()
    {
        var setup = await ArrangeAsync("leituras-transacao");
        using var scope = Factory.Services.CreateScope();
        var sharing = scope.ServiceProvider.GetRequiredService<IRequestReadSharing>();
        var db = scope.ServiceProvider.GetRequiredService<Saldo360DbContext>();
        using var window = sharing.Begin();

        Assert.Single(await ObligationsAsync(db, setup.Workspace.Id)); // guardada antes da transação
        await RecurrenceAsync(setup, "Condomínio", "450.00");
        await using (await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead))
        {
            Assert.Equal(2, (await ObligationsAsync(db, setup.Workspace.Id)).Count); // não herda a leitura antiga
            await RecurrenceAsync(setup, "Internet", "100.00");
            Assert.Equal(2, (await ObligationsAsync(db, setup.Workspace.Id)).Count); // e continua no próprio retrato
        }
        Assert.Equal(3, (await ObligationsAsync(db, setup.Workspace.Id)).Count); // depois dela, o dado atual
    }

    [Theory]
    [InlineData("primary")]
    [InlineData("all")]
    public async Task TheWholeOverviewIsIdenticalWithAndWithoutSharing_AlsoRightAfterAPayment(string view)
    {
        var setup = await ArrangeAsync("leituras-visao-" + view);
        await RecurrenceAsync(setup, "Condomínio", "450.00");
        await CreateAsync(setup, "transactions", new { accountId = setup.Account, categoryId = setup.Expense, type = "Expense", amount = "80.00", transactionDate = Today, description = "Mercado" });

        async Task<(string Overview, string Summary, (int Database, int Reused) Reads)> LoadAsync(bool shared)
        {
            using var scope = Factory.Services.CreateScope();
            var sharing = scope.ServiceProvider.GetRequiredService<IRequestReadSharing>();
            sharing.Enabled = shared;
            var service = scope.ServiceProvider.GetRequiredService<DashboardOverviewService>();
            var month = Month.ToString("yyyy-MM");
            var overview = (await service.GetAsync(setup.Workspace.Id, setup.Workspace.OwnerUserId, month, view, null, default)).Value!;
            var summary = (await service.GetBudgetSummaryAsync(setup.Workspace.Id, setup.Workspace.OwnerUserId, month, default)).Value!;
            return (JsonSerializer.Serialize(overview with { Quality = overview.Quality! with { CalculatedAt = default } }), JsonSerializer.Serialize(summary), sharing.Reads);
        }

        await LoadAsync(false); // a primeira montagem pode gravar a meta de recuperação do mês; as comparadas só a leem
        var before = await LoadAsync(false);
        var beforeShared = await LoadAsync(true);
        await CreateAsync(setup, "transactions", new { accountId = setup.Account, categoryId = setup.Expense, type = "Expense", amount = "1200.00", transactionDate = Today, description = "Aluguel" });
        var after = await LoadAsync(false);
        var afterShared = await LoadAsync(true);

        Assert.Equal((0, 0), before.Reads);
        Assert.Equal((before.Overview, before.Summary), (beforeShared.Overview, beforeShared.Summary));
        Assert.Equal((after.Overview, after.Summary), (afterShared.Overview, afterShared.Summary));
        Assert.NotEqual(before.Overview, after.Overview); // o pagamento mudou a tela nos dois caminhos
        Assert.True(beforeShared.Reads.Reused > beforeShared.Reads.Database, $"leituras: {beforeShared.Reads}");
    }

    [Fact]
    public async Task SomeoneWithoutAccessStaysOutAlsoInsideTheWindow()
    {
        var setup = await ArrangeAsync("leituras-dono");
        var stranger = await ArrangeAsync("leituras-estranho");
        using var scope = Factory.Services.CreateScope();
        var workspaces = scope.ServiceProvider.GetRequiredService<Saldo360.Application.Workspaces.IFinancialWorkspaceRepository>();
        using var window = scope.ServiceProvider.GetRequiredService<IRequestReadSharing>().Begin();

        Assert.NotNull(await workspaces.GetOwnerRoleAsync(setup.Workspace.Id, setup.Workspace.OwnerUserId, default));
        Assert.Null(await workspaces.GetOwnerRoleAsync(setup.Workspace.Id, stranger.Workspace.OwnerUserId, default));
    }
}
