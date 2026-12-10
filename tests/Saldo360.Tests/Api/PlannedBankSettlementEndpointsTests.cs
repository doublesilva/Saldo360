using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Saldo360.Domain.Categories;
using Saldo360.Domain.Recurrences;
using Saldo360.Domain.Transactions;
using Saldo360.Tests.Support;

namespace Saldo360.Tests.Api;

/// <summary>
/// Previsão já paga por um débito importado do banco: a API lista o débito como candidato antes de realizar, vincula-o como quitação sem criar
/// outra despesa e passa a recusar realizar, editar ou cancelar a previsão quitada. PostgreSQL real.
/// </summary>
[Collection(PostgresSecondaryCollection.Name)]
[Trait("Category", "CORE")]
[Trait("Area", "Planning")]
[Trait("Dependency", "PostgreSQL")]
public sealed class PlannedBankSettlementEndpointsTests(PostgresFixture postgres) : PostgresApiTestBase(postgres)
{
    private const string BankDebit = "Débito automático DA PM P ALEGR 02584";
    private static readonly DateOnly Reference = new(2026, 9, 1);
    private static readonly DateOnly Due = new(2026, 11, 8);

    private string _owner = null!;
    private string _outsider = null!;
    private WorkspaceDto _family = null!;
    private Guid _itau;
    private Guid _otherAccount;
    private Guid _tributos;

    private string PlannedUrl => $"/api/financial-workspaces/{_family.Id}/planned-transactions";

    private async Task ArrangeAsync()
    {
        _owner = await SignInAsync("dona");
        _outsider = await SignInAsync("estranho");
        _family = await CreateWorkspaceAsync(_owner, "Família Silva");
        await CreateWorkspaceAsync(_outsider, "Família Estranha");
        _itau = await CreateAccountAsync("Itaú PF");
        _otherAccount = await CreateAccountAsync("Nubank");
        _tributos = await CreateCategoryAsync("Tributos");
    }

    [Fact]
    public async Task ImportedDebit_IsOfferedBeforeRealizing_AndSettlingItCreatesNoSecondExpense()
    {
        await ArrangeAsync();
        var planned = await CreatePlannedAsync("319.35", "IPTU Casa Salso — parcela 2/3 (estimada)");
        var debit = await ImportAsync(_itau, BankDebit, 319.30m, Due.AddDays(2));
        await ImportAsync(_itau, "Compra mercado", 500m, Due.AddDays(1));               // valor distante
        await ImportAsync(_otherAccount, BankDebit, 319.30m, Due.AddDays(2));           // outra conta
        await ImportAsync(_itau, BankDebit, 319.30m, Due.AddDays(25));                  // fora da janela

        var candidates = await CandidatesAsync(planned);
        var candidate = Assert.Single(candidates);
        Assert.Equal((debit, Due.AddDays(2), BankDebit, "319.30"), (candidate.TransactionId, candidate.TransactionDate, candidate.Description, candidate.Amount));

        var settled = await SendWithCsrfAsync(HttpMethod.Post, $"{PlannedUrl}/{planned}/settle", _owner, new { transactionId = debit });
        Assert.Equal(HttpStatusCode.OK, settled.StatusCode);
        var dto = await ReadAsync<PlannedDto>(settled);
        Assert.Equal(("Realized", debit, "319.30", true), (dto.Status, dto.Realization!.TransactionId, dto.Realization.Amount, dto.Realization.BankSettlement));
        Assert.Equal("319.35", dto.Amount); // o previsto é preservado

        await using (var db = Db())
        {
            Assert.Equal(4, await db.FinancialTransactions.CountAsync()); // nenhuma despesa criada
            var settlement = await db.FinancialObligationSettlements.SingleAsync();
            Assert.Equal((planned, debit, (Guid?)null, new DateOnly(2026, 11, 1), SettlementOrigin.Manual),
                (settlement.PlannedTransactionId!.Value, settlement.FinancialTransactionId, settlement.RecurrenceId, settlement.Competence, settlement.Origin));
        }

        var realize = await SendWithCsrfAsync(HttpMethod.Post, $"{PlannedUrl}/{planned}/realize", _owner, new { amount = "319.35", transactionDate = Due.AddDays(19) });
        Assert.Equal(HttpStatusCode.Conflict, realize.StatusCode);
        Assert.Contains("segunda despesa", await realize.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(HttpMethod.Post, $"{PlannedUrl}/{planned}/cancel", _owner, new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(HttpMethod.Put, $"{PlannedUrl}/{planned}", _owner, PlannedBody("320.00", "IPTU"))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(HttpMethod.Post, $"{PlannedUrl}/{planned}/settle", _owner, new { transactionId = debit })).StatusCode);

        Assert.Empty(await CandidatesAsync(planned));
        Assert.DoesNotContain(await ListAsync(""), p => p.Id == planned);                   // fora das pendentes
        Assert.Equal("Realized", (await ListAsync("includeRealized=true")).Single(p => p.Id == planned).Status);
    }

    [Fact]
    public async Task Unsettle_ReturnsThePlannedToPending_KeepsTheHistory_AndOffersTheDebitAgain()
    {
        await ArrangeAsync();
        var planned = await CreatePlannedAsync("319.35", "IPTU Casa Salso — parcela 2/3 (estimada)");
        var debit = await ImportAsync(_itau, BankDebit, 319.30m, Due.AddDays(2));
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(HttpMethod.Post, $"{PlannedUrl}/{planned}/unsettle", _owner, new { })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(HttpMethod.Post, $"{PlannedUrl}/{planned}/settle", _owner, new { transactionId = debit })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithCsrfAsync(HttpMethod.Post, $"{PlannedUrl}/{planned}/unsettle", _outsider, new { })).StatusCode);

        var undone = await SendWithCsrfAsync(HttpMethod.Post, $"{PlannedUrl}/{planned}/unsettle", _owner, new { });

        Assert.Equal(HttpStatusCode.OK, undone.StatusCode);
        var dto = await ReadAsync<PlannedDto>(undone);
        Assert.Equal(("Pending", (RealizationDto?)null), (dto.Status, dto.Realization));
        Assert.Equal(debit, Assert.Single(await CandidatesAsync(planned)).TransactionId);
        Assert.Contains(await ListAsync(""), p => p.Id == planned);
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(HttpMethod.Post, $"{PlannedUrl}/{planned}/unsettle", _owner, new { })).StatusCode);
        await using (var db = Db())
        {
            var removed = await db.FinancialObligationSettlements.SingleAsync();
            Assert.NotNull(removed.RemovedAt); // histórico preservado
            Assert.Equal(1, await db.FinancialTransactions.CountAsync(t => t.Id == debit && !t.IsCancelled)); // o débito não muda
        }

        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(HttpMethod.Post, $"{PlannedUrl}/{planned}/settle", _owner, new { transactionId = debit })).StatusCode);
    }

    [Fact]
    public async Task Settle_AcceptsOnlyCurrentCandidates_AndKeepsTheRealizationRules()
    {
        await ArrangeAsync();
        var planned = await CreatePlannedAsync("319.35", "IPTU Casa Salso — parcela 3/3 (estimada)");
        var manual = await ImportAsync(_itau, BankDebit, 319.30m, Due, origin: FinancialTransactionOrigin.Manual);
        var foreign = await ImportAsync(_otherAccount, BankDebit, 319.30m, Due);

        await AssertValidationErrorAsync(await SendWithCsrfAsync(HttpMethod.Post, $"{PlannedUrl}/{planned}/settle", _owner, new { transactionId = manual }), "transactionId");
        await AssertValidationErrorAsync(await SendWithCsrfAsync(HttpMethod.Post, $"{PlannedUrl}/{planned}/settle", _owner, new { transactionId = foreign }), "transactionId");
        await AssertValidationErrorAsync(await SendWithCsrfAsync(HttpMethod.Post, $"{PlannedUrl}/{planned}/settle", _owner, new { }), "transactionId");
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithCsrfAsync(HttpMethod.Post, $"{PlannedUrl}/{planned}/settle", _outsider, new { transactionId = manual })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"{PlannedUrl}/{planned}/settlement-candidates", _outsider)).StatusCode);

        var debit = await ImportAsync(_itau, BankDebit, 319.39m, Due);
        Assert.Equal(HttpStatusCode.Created, (await SendWithCsrfAsync(HttpMethod.Post, $"{PlannedUrl}/{planned}/realize", _owner,
            new { amount = "319.39", transactionDate = Due })).StatusCode);
        Assert.Empty(await CandidatesAsync(planned)); // realizada: nada a vincular
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(HttpMethod.Post, $"{PlannedUrl}/{planned}/settle", _owner, new { transactionId = debit })).StatusCode);

        await using var db = Db();
        Assert.Equal(0, await db.FinancialObligationSettlements.CountAsync());
    }

    private object PlannedBody(string amount, string description) =>
        new { accountId = _itau, categoryId = _tributos, type = "Expense", description, amount, dueDate = Due };

    private async Task<Guid> CreatePlannedAsync(string amount, string description)
    {
        var response = await SendWithCsrfAsync(HttpMethod.Post, PlannedUrl, _owner, PlannedBody(amount, description));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await ReadAsync<IdDto>(response)).Id;
    }

    private async Task<Guid> ImportAsync(Guid account, string description, decimal amount, DateOnly date, FinancialTransactionOrigin origin = FinancialTransactionOrigin.PluggyImport)
    {
        await using var db = Db();
        var user = await db.Users.Where(u => u.Subject == "dona").Select(u => u.Id).SingleAsync();
        var tx = origin == FinancialTransactionOrigin.PluggyImport
            ? FinancialTransaction.CreateFromPluggy(_family.Id, account, null, CategoryType.Expense, description, amount, date, user, DateTimeOffset.UtcNow)
            : FinancialTransaction.Create(_family.Id, TransactionDetails.TryCreate(account, _tributos, "Expense", description, amount, date, date, out _)!, user, DateTimeOffset.UtcNow);
        db.FinancialTransactions.Add(tx);
        await db.SaveChangesAsync();
        return tx.Id;
    }

    private async Task<List<CandidateDto>> CandidatesAsync(Guid planned)
    {
        var response = await SendAsync(HttpMethod.Get, $"{PlannedUrl}/{planned}/settlement-candidates", _owner);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await ReadAsync<CandidatesDto>(response)).Items;
    }

    private async Task<List<PlannedDto>> ListAsync(string query)
    {
        var response = await SendAsync(HttpMethod.Get, query.Length > 0 ? $"{PlannedUrl}?{query}" : PlannedUrl, _owner);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await ReadAsync<PageDto>(response)).Items;
    }

    private async Task<Guid> CreateAccountAsync(string name)
    {
        var response = await SendWithCsrfAsync(HttpMethod.Post, $"/api/financial-workspaces/{_family.Id}/accounts", _owner,
            new { name, type = "Checking", financialScope = "PF", openingBalance = "1000.00", openingBalanceDate = Reference });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await ReadAsync<IdDto>(response)).Id;
    }

    private async Task<Guid> CreateCategoryAsync(string name)
    {
        var response = await SendWithCsrfAsync(HttpMethod.Post, $"/api/financial-workspaces/{_family.Id}/categories", _owner, new { name, type = "Expense" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await ReadAsync<IdDto>(response)).Id;
    }

    private static async Task AssertValidationErrorAsync(HttpResponseMessage response, string field)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty(field, out _), $"esperado erro em '{field}'");
    }

    private sealed record IdDto(Guid Id);

    private sealed record CandidateDto(Guid TransactionId, DateOnly TransactionDate, string Description, string Amount);

    private sealed record CandidatesDto(List<CandidateDto> Items);

    private sealed record RealizationDto(Guid TransactionId, string Amount, DateOnly TransactionDate, bool BankSettlement);

    private sealed record PlannedDto(Guid Id, string Amount, DateOnly DueDate, string Description, string Status, RealizationDto? Realization, bool IsCancelled);

    private sealed record PageDto(List<PlannedDto> Items, int Page, int PageSize, int TotalCount);
}
