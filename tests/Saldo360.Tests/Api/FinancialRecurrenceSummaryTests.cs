using System.Net;
using Saldo360.Domain.Categories;
using Saldo360.Domain.Recurrences;
using Saldo360.Tests.Support;

namespace Saldo360.Tests.Api;

/// <summary>
/// Resumo da tela de Recorrências (F4): soma do mês, vencimentos nos próximos 7 dias e próxima ocorrência de cada recorrência ativa,
/// pelo mesmo calendário das ocorrências. Hoje = 15/12/2026 (America/Sao_Paulo).
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "CORE")]
[Trait("Area", "Recurrences")]
[Trait("Dependency", "PostgreSQL")]
public sealed class FinancialRecurrenceSummaryTests(PostgresFixture postgres) : PostgresApiTestBase(postgres, new DateOnly(2026, 12, 15))
{
    [Fact]
    public async Task SumsTheMonthCountsTheWeekAndGivesEachActiveRecurrenceItsNextDate()
    {
        var owner = await SignInAsync("recurrence-summary-owner");
        var workspace = await CreateWorkspaceAsync(owner, "Recurrence summary");
        var account = (await ReadAsync<IdDto>(await SendWithCsrfAsync(HttpMethod.Post, $"/api/financial-workspaces/{workspace.Id}/accounts", owner,
            new { name = "Conta sintética", type = "Checking", financialScope = "PF" }))).Id;
        var expense = (await ReadAsync<IdDto>(await SendWithCsrfAsync(HttpMethod.Post, $"/api/financial-workspaces/{workspace.Id}/categories", owner,
            new { name = "Despesa sintética", type = "Expense" }))).Id;
        var income = (await ReadAsync<IdDto>(await SendWithCsrfAsync(HttpMethod.Post, $"/api/financial-workspaces/{workspace.Id}/categories", owner,
            new { name = "Receita sintética", type = "Income" }))).Id;
        var created = DateTimeOffset.Parse("2026-10-01T12:00:00Z");
        FinancialRecurrence Recurrence(string name, CategoryType type, decimal amount, RecurrenceFrequency frequency, DateOnly start) =>
            FinancialRecurrence.Create(workspace.Id, new(account, type == CategoryType.Income ? income : expense, type, name, amount, false, frequency, 1, start, null, null, start.Day), created);

        var paidEarlier = Recurrence("Paga no dia 10", CategoryType.Expense, 100m, RecurrenceFrequency.Monthly, new(2026, 10, 10));
        var dueThisWeek = Recurrence("Vence no dia 18", CategoryType.Expense, 50.25m, RecurrenceFrequency.Monthly, new(2026, 11, 18));
        var weekly = Recurrence("Semanal", CategoryType.Expense, 10m, RecurrenceFrequency.Weekly, new(2026, 12, 1)); // 01, 08, 15, 22 e 29/12
        var salary = Recurrence("Receita", CategoryType.Income, 1000m, RecurrenceFrequency.Monthly, new(2026, 10, 5));
        var paused = Recurrence("Pausada", CategoryType.Expense, 999m, RecurrenceFrequency.Monthly, new(2026, 10, 20));
        paused.Pause(created);
        var ended = Recurrence("Encerrada", CategoryType.Expense, 888m, RecurrenceFrequency.Monthly, new(2026, 10, 16));
        ended.End(created);
        var archived = Recurrence("Arquivada", CategoryType.Expense, 777m, RecurrenceFrequency.Monthly, new(2026, 10, 17));
        archived.Archive(created);
        await using (var db = Db())
        {
            db.FinancialRecurrences.AddRange(paidEarlier, dueThisWeek, weekly, salary, paused, ended, archived);
            await db.SaveChangesAsync();
        }

        var response = await SendAsync(HttpMethod.Get, $"/api/financial-workspaces/{workspace.Id}/recurrences/summary", owner);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var summary = await ReadAsync<SummaryDto>(response);

        Assert.Equal(new DateOnly(2026, 12, 15), summary.Today);
        Assert.Equal("2026-12", summary.Competence);
        Assert.Equal(4, summary.ActiveCount);
        Assert.Equal(1, summary.PausedCount);
        Assert.Equal("200.25", summary.ExpenseInMonth); // 100,00 + 50,25 + 5 × 10,00; pausada, encerrada e arquivada não entram
        Assert.Equal("1000.00", summary.IncomeInMonth);
        Assert.Equal(2, summary.DueInNextSevenDays); // semanal hoje (15/12) e a do dia 18; a do dia 10 só volta em janeiro
        var next = summary.Next.ToDictionary(n => n.RecurrenceId);
        Assert.Equal(new[] { paidEarlier.Id, dueThisWeek.Id, weekly.Id, salary.Id }.Order(), next.Keys.Order());
        Assert.Equal(new DateOnly(2027, 1, 10), next[paidEarlier.Id].Date);
        Assert.Equal(new DateOnly(2026, 12, 18), next[dueThisWeek.Id].Date);
        Assert.Equal("50.25", next[dueThisWeek.Id].Amount);
        Assert.Equal(new DateOnly(2026, 12, 15), next[weekly.Id].Date);
        Assert.Equal(new DateOnly(2027, 1, 5), next[salary.Id].Date);
    }

    [Fact]
    public async Task OtherUsersDoNotSeeTheSummary()
    {
        var owner = await SignInAsync("recurrence-summary-private-owner");
        var workspace = await CreateWorkspaceAsync(owner, "Private recurrence summary");
        var stranger = await SignInAsync("recurrence-summary-stranger");
        var response = await SendAsync(HttpMethod.Get, $"/api/financial-workspaces/{workspace.Id}/recurrences/summary", stranger);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private sealed record IdDto(Guid Id);
    private sealed record NextDto(Guid RecurrenceId, DateOnly Date, string Amount);
    private sealed record SummaryDto(DateOnly Today, string Competence, int ActiveCount, int PausedCount, string ExpenseInMonth, string IncomeInMonth, int DueInNextSevenDays, IReadOnlyList<NextDto> Next);
}
