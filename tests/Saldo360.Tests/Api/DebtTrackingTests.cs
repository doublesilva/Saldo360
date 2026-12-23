using System.Net;
using Microsoft.EntityFrameworkCore;
using Saldo360.Domain.Categories;
using Saldo360.Domain.Debts;
using Saldo360.Domain.Recurrences;
using Saldo360.Domain.Transactions;
using Saldo360.Infrastructure.Recurrences;
using Saldo360.Tests.Support;

namespace Saldo360.Tests.Api;

/// <summary>
/// FINUX-57, parte 2: a dívida que acompanha uma recorrência guarda só o contrato. A recorrência continua sendo o compromisso e recebendo a baixa do banco,
/// então nenhuma leitura de dinheiro muda ao criar, ao pagar ou ao desfazer. Hoje = 15/12/2026.
/// </summary>
[Collection(PostgresSecondaryCollection.Name)]
[Trait("Category", "CORE")]
[Trait("Area", "Debts")]
[Trait("Dependency", "PostgreSQL")]
public sealed class DebtTrackingTests(PostgresFixture postgres) : PostgresApiTestBase(postgres, new DateOnly(2026, 12, 15))
{
    private static readonly DateOnly Today = new(2026, 12, 15);
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-10-01T12:00:00Z");
    private string _owner = null!;
    private WorkspaceDto _family = null!;
    private Guid _account, _financing, _other;

    private string Base => $"/api/financial-workspaces/{_family.Id}";

    private async Task ArrangeAsync()
    {
        _owner = await SignInAsync("divida-dona");
        _family = await CreateWorkspaceAsync(_owner);
        _account = await CreateIdAsync("/accounts", new { name = "Conta sintética", type = "Checking", financialScope = "PF", openingBalance = "5000.00", openingBalanceDate = "2026-01-01" });
        _financing = await CreateIdAsync("/categories", new { name = "Financiamento", type = "Expense" });
        _other = await CreateIdAsync("/categories", new { name = "Serviços", type = "Expense" });
    }

    [Fact]
    public async Task Suggests_OnlyActiveMonthlyAccountExpensesWithAFinancingCategory()
    {
        await ArrangeAsync();
        var car = Recurrence("Carro sintético", count: 48);
        var paused = Recurrence("Pausada"); paused.Pause(Now);
        await AddAsync(car, paused, Recurrence("Internet", category: _other), Recurrence("Anual", frequency: RecurrenceFrequency.Yearly), Recurrence("Bimestral", interval: 2));

        var suggestion = Assert.Single(await SuggestionsAsync());

        Assert.Equal((car.Id, "Carro sintético", _account, "Conta sintética", "Financiamento", "400.00", 48),
            (suggestion.RecurrenceId, suggestion.Description, suggestion.AccountId, suggestion.AccountName, suggestion.CategoryPath, suggestion.Amount, suggestion.OccurrenceCount));
        await CreatedAsync(await TrackAsync(car.Id));
        Assert.Empty(await SuggestionsAsync());
    }

    [Fact]
    public async Task TrackAndUndo_LeaveEveryMoneyReadingAndTheRecurrenceUntouched()
    {
        await ArrangeAsync();
        var car = Recurrence("Carro sintético");
        await AddAsync(car);
        var before = await ReadingsAsync(); var row = await RecurrenceRowAsync(car.Id);
        Assert.Contains("400.00", string.Concat(before.Values));

        var debt = await CreatedAsync(await TrackAsync(car.Id, paid: 10));

        Assert.Equal(("400.00", _account, 10, 48, "Active"), (debt.InstallmentAmount, debt.ResponsibleAccountId, debt.PaidInstallmentCount, debt.InstallmentCount, debt.Status));
        Assert.Equal(new TrackingDto(car.Id, "Carro sintético", "Active", Today, 0, 38), debt.Tracking);
        AssertSame(before, await ReadingsAsync());
        Assert.Equal(row, await RecurrenceRowAsync(car.Id));

        var undone = await ReadAsync<DebtDto>(await SendWithCsrfAsync(HttpMethod.Delete, $"{Base}/debts/{debt.Id}", _owner));

        Assert.Equal(("Archived", (TrackingDto?)null), (undone.Status, undone.Tracking));
        AssertSame(before, await ReadingsAsync());
        Assert.Equal(row, await RecurrenceRowAsync(car.Id));
        // Desfeita, a recorrência volta a ser sugerida e pode ser acompanhada de novo.
        Assert.Single(await SuggestionsAsync());
        await CreatedAsync(await TrackAsync(car.Id));
    }

    [Fact]
    public async Task BankPayment_CountsOneInstallment_AndTheExpenseEntersOnce_WithOrWithoutTheDebt()
    {
        await ArrangeAsync();
        var car = Recurrence("Carro sintético");
        await AddAsync(car);
        // Novembro já estava pago quando a pessoa informou as parcelas: faz parte das 10.
        await PayAsync("FINANC CARRO SINTETICO", new(2026, 11, 20));
        var debt = await CreatedAsync(await TrackAsync(car.Id, paid: 10));
        Assert.Equal((10, 0), (debt.PaidInstallmentCount, debt.Tracking!.PaidSince));

        await PayAsync("FINANC CARRO SINTETICO", new(2026, 12, 20));

        debt = await DebtAsync(debt.Id);
        Assert.Equal((11, 1, 37), (debt.PaidInstallmentCount, debt.Tracking!.PaidSince, debt.Tracking.RemainingInstallments));
        var withDebt = await ReadingsAsync();
        await SendWithCsrfAsync(HttpMethod.Delete, $"{Base}/debts/{debt.Id}", _owner);
        AssertSame(withDebt, await ReadingsAsync());
        await using var db = Db();
        Assert.Equal(2, await db.FinancialTransactions.CountAsync());
        Assert.Equal(0, await db.FinancialDebtInstallments.CountAsync() + await db.FinancialDebtPayments.CountAsync());
    }

    [Fact]
    public async Task Counting_FollowsMaterializedPayments_StopsWhenUnlinked_AndSurvivesTheEndOfTheRecurrence()
    {
        await ArrangeAsync();
        var car = Recurrence("Carro sintético");
        await AddAsync(car);
        var debt = await CreatedAsync(await TrackAsync(car.Id, paid: 10));
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(HttpMethod.Post, $"{Base}/recurrences/{car.Id}/materialize", _owner, new { from = "2026-12-01", through = "2027-01-31" })).StatusCode);
        await PayAsync("FINANC CARRO SINTETICO", new(2026, 12, 20));
        await PayAsync("FINANC CARRO SINTETICO", new(2027, 1, 20));
        Assert.Equal(12, (await DebtAsync(debt.Id)).PaidInstallmentCount);

        await using (var db = Db())
        {
            var last = await db.FinancialObligationSettlements.OrderByDescending(s => s.Competence).FirstAsync();
            last.Remove(Now);
            (await db.FinancialRecurrences.SingleAsync()).End(Now);
            await db.SaveChangesAsync();
        }

        debt = await DebtAsync(debt.Id);
        Assert.Equal((11, "Ended"), (debt.PaidInstallmentCount, debt.Tracking!.RecurrenceStatus));
    }

    [Fact]
    public async Task Edit_KeepsTheCountWhenUnchanged_AndRestartsItWhenCorrected()
    {
        await ArrangeAsync();
        var car = Recurrence("Carro sintético");
        await AddAsync(car);
        var debt = await CreatedAsync(await TrackAsync(car.Id, paid: 10));
        await PayAsync("FINANC CARRO SINTETICO", new(2026, 12, 20));

        var same = await ReadAsync<DebtDto>(await EditAsync(debt.Id, paid: 11));
        var corrected = await ReadAsync<DebtDto>(await EditAsync(debt.Id, paid: 9));

        Assert.Equal((11, 1), (same.PaidInstallmentCount, same.Tracking!.PaidSince));
        // A parcela de 20/12 é posterior ao dia da correção (15/12) e continua contando.
        Assert.Equal((10, 1, car.Id), (corrected.PaidInstallmentCount, corrected.Tracking!.PaidSince, corrected.Tracking.RecurrenceId));
        Assert.Equal(HttpStatusCode.BadRequest, (await EditAsync(debt.Id, paid: null)).StatusCode);
    }

    [Fact]
    public async Task TwoConfirmations_CreateOneDebt_AndALinkedDebtHasNoInstallmentsOfItsOwn()
    {
        await ArrangeAsync();
        var car = Recurrence("Carro sintético");
        await AddAsync(car);

        var responses = await Task.WhenAll(TrackAsync(car.Id), TrackAsync(car.Id));

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode).Order());
        Assert.Equal(HttpStatusCode.Conflict, (await TrackAsync(car.Id)).StatusCode);
        await using var db = Db();
        var debt = await db.FinancialDebts.SingleAsync();
        var installment = await SendWithCsrfAsync(HttpMethod.Post, $"{Base}/debts/{debt.Id}/installments", _owner, new { installmentNumber = 1, dueDate = "2026-12-20", scheduledAmount = "400.00" });
        Assert.Equal(HttpStatusCode.Conflict, installment.StatusCode);
        Assert.Equal(0, await db.FinancialDebtInstallments.CountAsync());
    }

    [Fact]
    public async Task Refuses_IneligibleForeignOrIncompleteRequests()
    {
        await ArrangeAsync();
        var paused = Recurrence("Pausada"); paused.Pause(Now);
        var yearly = Recurrence("Anual", frequency: RecurrenceFrequency.Yearly);
        var car = Recurrence("Carro sintético");
        await AddAsync(paused, yearly, car);

        Assert.Equal(HttpStatusCode.Conflict, (await TrackAsync(paused.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await TrackAsync(yearly.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await TrackAsync(Guid.NewGuid())).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await TrackAsync(car.Id, paid: null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await TrackAsync(car.Id, paid: 49)).StatusCode);
        var stranger = await SignInAsync("divida-estranha");
        var strangerWorkspace = await CreateWorkspaceAsync(stranger);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"{Base}/debts/tracking-suggestions", stranger)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync(HttpMethod.Post, $"/api/financial-workspaces/{strangerWorkspace.Id}/debts/track", stranger, Body(car.Id, 0))).StatusCode);
        await using var db = Db();
        Assert.Equal(0, await db.FinancialDebts.CountAsync());
    }

    [Fact]
    public async Task ArchivedDebt_LeavesTheBudget_AsItAlreadyLeavesTheAgenda()
    {
        await ArrangeAsync();
        var before = await ReadingsAsync();
        var debt = await CreateIdAsync("/debts", new { name = "Contrato avulso", debtType = "Other", originalPrincipal = "900.00", contractDate = "2026-01-01", responsibleAccountId = _account });
        await using (var db = Db())
        {
            db.FinancialDebtInstallments.Add(FinancialDebtInstallment.Create(_family.Id, debt, new(1, new(2026, 12, 22), 900m, null, null, null, null, _financing), Now));
            await db.SaveChangesAsync();
        }
        Assert.NotEqual(before["orçamento"], (await ReadingsAsync())["orçamento"]);

        await SendWithCsrfAsync(HttpMethod.Delete, $"{Base}/debts/{debt}", _owner);

        AssertSame(before, await ReadingsAsync());
    }

    private FinancialRecurrence Recurrence(string name, Guid? category = null, int? count = null, RecurrenceFrequency frequency = RecurrenceFrequency.Monthly, int interval = 1) =>
        FinancialRecurrence.Create(_family.Id, new(_account, category ?? _financing, CategoryType.Expense, name, 400m, false, frequency, interval, new(2026, 11, 20), null, count, 20), Now);

    private async Task AddAsync(params FinancialRecurrence[] items) { await using var db = Db(); db.FinancialRecurrences.AddRange(items); await db.SaveChangesAsync(); }

    /// <summary>O débito chega do banco e a conciliação automática de sempre dá a baixa na recorrência.</summary>
    private async Task PayAsync(string description, DateOnly date)
    {
        await using var db = Db();
        db.FinancialTransactions.Add(FinancialTransaction.CreateFromPluggy(_family.Id, _account, _financing, CategoryType.Expense, description, 400m, date, _family.OwnerUserId, Now));
        await db.SaveChangesAsync();
        Assert.Equal(1, await FixedObligationReconciler.ReconcileAsync(db, _family.Id, date, Now, default));
    }

    private async Task<string> RecurrenceRowAsync(Guid id)
    {
        await using var db = Db();
        return await db.Database.SqlQuery<string>($"SELECT to_jsonb(r)::text AS \"Value\" FROM financial_recurrences r WHERE id = {id}").SingleAsync();
    }

    /// <summary>As leituras de dinheiro que contam compromissos, como a tela as recebe.</summary>
    private async Task<Dictionary<string, string>> ReadingsAsync()
    {
        var result = new Dictionary<string, string>();
        foreach (var (name, path) in new[]
        {
            ("agenda", "/financial-calendar?from=2026-11-01&through=2027-02-28"), ("saldos", "/financial-calendar/balances?from=2026-12-01&through=2027-02-28"),
            ("orçamento", "/financial-dashboard/budget-categories?competence=2026-12"), ("visão geral", "/financial-dashboard/overview?competence=2026-12"),
            ("projeção", "/financial-calendar/monthly-projection?from=2026-12&months=3"), ("seis meses", "/financial-planning/six-months?from=2026-12"),
        })
        {
            var response = await SendAsync(HttpMethod.Get, Base + path, _owner);
            var body = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{name}: {(int)response.StatusCode} {body}");
            result[name] = System.Text.RegularExpressions.Regex.Replace(body, "\"[A-Za-z]*(At|AtUtc|Utc)\":\"[^\"]*\"", "");
        }
        return result;
    }

    private static void AssertSame(Dictionary<string, string> expected, Dictionary<string, string> actual) { foreach (var (name, body) in expected) Assert.True(body == actual[name], $"{name} mudou:\n{body}\n{actual[name]}"); }

    private static object Body(Guid recurrence, int? paid) => new { recurrenceId = recurrence, name = "Contrato sintético", debtType = "VehicleFinancing", lenderName = "Credora", originalPrincipal = "15000.00",
        contractDate = "2026-01-20", installmentCount = 48, paidInstallmentCount = paid };

    private Task<HttpResponseMessage> TrackAsync(Guid recurrence, int? paid = 0) => SendWithCsrfAsync(HttpMethod.Post, $"{Base}/debts/track", _owner, Body(recurrence, paid));

    private Task<HttpResponseMessage> EditAsync(Guid debt, int? paid) => SendWithCsrfAsync(HttpMethod.Put, $"{Base}/debts/{debt}", _owner,
        new { name = "Contrato sintético", debtType = "VehicleFinancing", originalPrincipal = "15000.00", contractDate = "2026-01-20", installmentCount = 48, paidInstallmentCount = paid });

    private async Task<DebtDto> CreatedAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return await ReadAsync<DebtDto>(response);
    }

    private async Task<DebtDto> DebtAsync(Guid id) => await ReadAsync<DebtDto>(await SendAsync(HttpMethod.Get, $"{Base}/debts/{id}", _owner));
    private async Task<List<SuggestionDto>> SuggestionsAsync() => await ReadAsync<List<SuggestionDto>>(await SendAsync(HttpMethod.Get, $"{Base}/debts/tracking-suggestions", _owner));
    private async Task<Guid> CreateIdAsync(string path, object body) => (await ReadAsync<IdDto>(await SendWithCsrfAsync(HttpMethod.Post, Base + path, _owner, body))).Id;

    private sealed record IdDto(Guid Id);
    private sealed record TrackingDto(Guid RecurrenceId, string RecurrenceDescription, string RecurrenceStatus, DateOnly CountDate, int PaidSince, int RemainingInstallments);
    private sealed record DebtDto(Guid Id, string Status, Guid? ResponsibleAccountId, string? InstallmentAmount, int? InstallmentCount, int? PaidInstallmentCount, TrackingDto? Tracking);
    private sealed record SuggestionDto(Guid RecurrenceId, string Description, Guid AccountId, string AccountName, string CategoryPath, string Amount, bool IsEstimated, int? OccurrenceCount);
}
