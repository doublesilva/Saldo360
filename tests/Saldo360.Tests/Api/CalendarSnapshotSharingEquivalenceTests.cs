using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Saldo360.Application.Calendar;
using Saldo360.Application.Dashboard.Overview;
using Saldo360.Domain.Common;
using Saldo360.Domain.Planning;
using Saldo360.Tests.Support;

namespace Saldo360.Tests.Api;

/// <summary>
/// A Visão Geral lê o mesmo retrato de saldos da Agenda em vários blocos (Plano × Realizado, decisão, resultado do mês). Com a janela de compartilhamento,
/// cada recorte vai ao banco uma vez; o resultado tem de ser idêntico ao do caminho original, e uma nova tentativa de consistência volta ao banco.
/// </summary>
[Collection(PostgresSecondaryCollection.Name)]
[Trait("Category", "CORE")]
[Trait("Area", "Dashboard")]
[Trait("Dependency", "PostgreSQL")]
public sealed class CalendarSnapshotSharingEquivalenceTests(PostgresFixture postgres) : PostgresApiTestBase(postgres)
{
    private static DateOnly Today => BusinessCalendar.Today(DateTimeOffset.UtcNow);
    private static DateOnly Month => new(Today.Year, Today.Month, 1);
    private static DateOnly MonthEnd => Month.AddMonths(1).AddDays(-1);
    private sealed record IdDto(Guid Id);
    private sealed record Setup(WorkspaceDto Workspace, Guid Pf, Guid Pj);

    private async Task<Setup> ArrangeAsync(string name)
    {
        var session = await SignInAsync(name);
        var workspace = await CreateWorkspaceAsync(session);
        var root = $"/api/financial-workspaces/{workspace.Id}";
        async Task<Guid> Create(string path, object body)
        {
            var response = await SendWithCsrfAsync(HttpMethod.Post, $"{root}/{path}", session, body);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            return (await ReadAsync<IdDto>(response)).Id;
        }
        var opening = Month.AddMonths(-8);
        var pf = await Create("accounts", new { name = "PF", type = "Checking", financialScope = "PF", isPrimary = true, openingBalance = "-500.00", openingBalanceDate = opening });
        var pj = await Create("accounts", new { name = "PJ", type = "Checking", financialScope = "PJ", openingBalance = "3000.00", openingBalanceDate = opening });
        await using var db = Db();
        // Receita PJ prevista: o retrato da PF passa a depender do repasse PJ projetado, a leitura mais cara do retrato.
        db.FinancialIncomeForecasts.Add(FinancialIncomeForecast.Create(workspace.Id, pj, 100m, 8m, Math.Min(28, Today.Day + 1), 0, 10m, 0m, true, workspace.OwnerUserId, DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();
        return new(workspace, pf, pj);
    }

    [Theory]
    [InlineData("primary")]
    [InlineData("all")]
    public async Task TheOverviewIsIdenticalWithAndWithoutSharingAndEachSnapshotIsReadOnce(string scope)
    {
        var setup = await ArrangeAsync("snapshot-sharing-" + scope);

        async Task<(string Overview, (int Database, int Reused) Reads)> ReadAsync(bool enabled)
        {
            using var scopeServices = Factory.Services.CreateScope();
            var sharing = scopeServices.ServiceProvider.GetRequiredService<ICalendarSnapshotSharing>();
            sharing.Enabled = enabled;
            var service = scopeServices.ServiceProvider.GetRequiredService<DashboardOverviewService>();
            var overview = await service.GetAsync(setup.Workspace.Id, setup.Workspace.OwnerUserId, Month.ToString("yyyy-MM"), scope, null, default);
            Assert.NotNull(overview.Value);
            Assert.NotNull(overview.Value.Quality);
            // As duas leituras ocorrem em instantes distintos: compara tudo menos o carimbo de cálculo.
            var comparable = overview with { Value = overview.Value with { Quality = overview.Value.Quality with { CalculatedAt = default } } };
            return (JsonSerializer.Serialize(comparable), sharing.Reads);
        }

        await ReadAsync(false); // a primeira montagem grava a meta de recuperação do cheque especial do mês; as comparadas só a leem
        var original = await ReadAsync(false);
        var shared = await ReadAsync(true);

        Assert.Equal(original.Overview, shared.Overview);
        Assert.Equal((0, 0), original.Reads);
        Assert.True(shared.Reads.Reused > 0, $"nenhum retrato reaproveitado: {shared.Reads}");
    }

    [Fact]
    public async Task OutsideTheWindowOrAfterInvalidateTheSnapshotGoesBackToTheDatabase()
    {
        var setup = await ArrangeAsync("snapshot-sharing-window");
        using var scope = Factory.Services.CreateScope();
        var sharing = scope.ServiceProvider.GetRequiredService<ICalendarSnapshotSharing>();
        var repository = scope.ServiceProvider.GetRequiredService<IFinancialCalendarBalanceRepository>();

        await repository.ReadAsync(setup.Workspace.Id, setup.Pf, MonthEnd, Today, default); // fora da janela: não compartilha
        using (sharing.Begin())
        {
            await repository.ReadAsync(setup.Workspace.Id, setup.Pf, MonthEnd, Today, default);
            await repository.ReadAsync(setup.Workspace.Id, setup.Pf, MonthEnd, Today, default);            // mesmo recorte: reaproveitado
            await repository.ReadAsync(setup.Workspace.Id, setup.Pf, MonthEnd.AddDays(-1), Today, default); // outra data final: outro recorte
            await repository.ReadAsync(setup.Workspace.Id, setup.Pj, MonthEnd, Today, default);            // outra conta: outro recorte
            sharing.Invalidate();                                                                          // nova tentativa de consistência
            await repository.ReadAsync(setup.Workspace.Id, setup.Pf, MonthEnd, Today, default);
        }
        Assert.Equal((4, 1), sharing.Reads);
    }
}
