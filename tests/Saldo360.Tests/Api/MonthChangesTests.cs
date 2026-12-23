using System.Net;
using Saldo360.Domain.Categories;
using Saldo360.Domain.Common;
using Saldo360.Domain.Recurrences;
using Saldo360.Domain.Transactions;
using Saldo360.Infrastructure.Recurrences;
using Saldo360.Tests.Support;

namespace Saldo360.Tests.Api;

/// <summary>FINUX-65 pela API real: "O que mudou" entre 1–23/12 e 1–23/11/2026, com banco, cartão, devolução, conta fixa, escopo e dado parcial. Dados sintéticos.</summary>
[Collection(PostgresSecondaryCollection.Name)]
[Trait("Category", "CORE")]
[Trait("Area", "Dashboard")]
[Trait("Dependency", "PostgreSQL")]
public sealed class MonthChangesTests(PostgresFixture postgres) : PostgresApiTestBase(postgres, new DateOnly(2026, 12, 23))
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-10-01T12:00:00Z");
    private string _owner = null!;
    private WorkspaceDto _workspace = null!;
    private Guid _pf, _pj, _housing, _food, _market, _salary;
    private string Root => $"/api/financial-workspaces/{_workspace.Id}";

    private async Task ArrangeAsync()
    {
        _owner = await SignInAsync("mudou-dona");
        _workspace = await CreateWorkspaceAsync(_owner);
        _pf = await PostAsync("accounts", new { name = "Conta PF", type = "Checking", financialScope = "PF", isPrimary = true, openingBalance = "5000.00", openingBalanceDate = "2026-01-01" });
        _pj = await PostAsync("accounts", new { name = "Conta PJ", type = "Checking", financialScope = "PJ", openingBalance = "5000.00", openingBalanceDate = "2026-01-01" });
        _housing = await PostAsync("categories", new { name = "Moradia", type = "Expense" });
        _food = await PostAsync("categories", new { name = "Alimentação", type = "Expense" });
        _market = await PostAsync("categories", new { name = "Mercado", parentCategoryId = _food });
        _salary = await PostAsync("categories", new { name = "Clientes", type = "Income" });
    }

    [Fact]
    public async Task CurrentMonth_ComparesTheSameDays_WithCauseAndMainCategory()
    {
        await ArrangeAsync();
        await SpendAsync(_pf, _market, "Mercado Exemplo", "300.00", "2026-11-10");
        await SpendAsync(_pf, _market, "Mercado Exemplo", "900.00", "2026-11-24"); // depois do dia 23: fora da comparação
        await SpendAsync(_pf, _market, "Mercado Exemplo", "620.00", "2026-12-10");
        await SpendAsync(_pj, _food, "Almoço da empresa", "500.00", "2026-12-10"); // outra conta

        var result = await ChangesAsync();

        Assert.Equal(("Complete", "2026-12", "2026-11", false), (result.State, result.Competence, result.PreviousCompetence, result.WholeMonths));
        Assert.Equal((new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 23), new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 23)), (result.From, result.Through, result.PreviousFrom, result.PreviousThrough));
        var change = Assert.Single(result.Changes);
        Assert.Equal(("Expense", _food, "Alimentação", "300.00", "620.00", "320.00", "EntryAmount"), (change.Kind, change.CategoryId!.Value, change.Name, change.Previous, change.Current, change.Difference, change.Cause.Code));
        Assert.Equal("820.00", Assert.Single((await ChangesAsync("&scope=all")).Changes).Difference);
        // Mês encerrado: meses inteiros, e o consumo confere com a distribuição das despesas.
        await SpendAsync(_pf, _housing, "Reforma", "200.00", "2026-10-05");
        var november = await ChangesAsync("&competence=2026-11");
        Assert.True(november.WholeMonths);
        var distribution = await ReadAsync<DistributionDto>(await SendAsync(HttpMethod.Get, $"{Root}/financial-dashboard/expense-distribution?competence=2026-11", _owner));
        Assert.Equal((distribution.Total, "1200.00"), (november.Changes.Single(c => c.Name == "Alimentação").Current, distribution.Total));
    }

    [Fact]
    public async Task Card_UsesTheInvoiceMonth_CutByThePurchaseDate()
    {
        await ArrangeAsync();
        var card = await PostAsync("credit-cards", new { name = "Cartão", issuer = "Banco", creditLimit = "10000.00", closingDay = 25, dueDay = 28, defaultPaymentAccountId = _pf });
        await BuyAsync(card, "Padaria", "100.00", "2026-11-10", "2026-11-01");
        await BuyAsync(card, "Padaria", "700.00", "2026-11-24", "2026-11-01"); // fatura de novembro, comprada depois do dia 23
        await BuyAsync(card, "Padaria", "250.00", "2026-12-10", "2026-12-01");

        var change = Assert.Single((await ChangesAsync()).Changes);

        Assert.Equal(("Alimentação", "100.00", "250.00", "150.00"), (change.Name, change.Previous, change.Current, change.Difference));
        Assert.Equal("Unavailable", (await ChangesAsync($"&scope=account&accountId={_pj}")).State);
    }

    [Fact]
    public async Task FixedBillNotPaidYet_IsANote_AndRefundsReduceTheMonth()
    {
        await ArrangeAsync();
        await using (var db = Db())
        {
            db.FinancialRecurrences.Add(FinancialRecurrence.Create(_workspace.Id, new(_pf, _housing, CategoryType.Expense, "Aluguel sintético", 1000m, false, RecurrenceFrequency.Monthly, 1, new(2026, 11, 20), null, null, 20), Now));
            db.FinancialTransactions.Add(FinancialTransaction.CreateFromPluggy(_workspace.Id, _pf, _housing, CategoryType.Expense, "ALUGUEL SINTETICO", 1000m, new(2026, 11, 20), _workspace.OwnerUserId, Now));
            await db.SaveChangesAsync();
            Assert.Equal(1, await FixedObligationReconciler.ReconcileAsync(db, _workspace.Id, new(2026, 11, 20), Now, default));
        }
        await SpendAsync(_pf, _food, "Feira", "400.00", "2026-11-05");
        var bought = await SpendAsync(_pf, _food, "Feira", "400.00", "2026-12-05");
        await using (var db = Db())
        {
            var refund = FinancialTransaction.CreateBankRefund(_workspace.Id, _pf, "Devolução da feira", 150m, new(2026, 12, 8), _workspace.OwnerUserId, Now);
            db.FinancialTransactions.Add(refund);
            db.FinancialBankRefunds.Add(FinancialBankRefund.Create(_workspace.Id, refund.Id, bought, 150m, _workspace.OwnerUserId, Now));
            await db.SaveChangesAsync();
        }

        var result = await ChangesAsync();

        Assert.Equal(("Alimentação", "-150.00"), (Assert.Single(result.Changes).Name, result.Changes[0].Difference));
        Assert.Equal(new ShiftDto("Expense", "Aluguel sintético", "1000.00", "Previous", null), Assert.Single(result.DateShifts));
    }

    [Fact]
    public async Task Income_CountsTheTransferFromPj_AndUncategorizedMakesItPartial()
    {
        await ArrangeAsync();
        await PostAsync("transfers", new { sourceAccountId = _pj, destinationAccountId = _pf, amount = 2000m, transferDate = "2026-11-10", description = "Pix enviado A" });
        await PostAsync("transfers", new { sourceAccountId = _pj, destinationAccountId = _pf, amount = 2600m, transferDate = "2026-12-10", description = "Transferência B" });
        await using (var db = Db())
        {
            db.FinancialTransactions.Add(FinancialTransaction.CreateFromPluggy(_workspace.Id, _pf, null, CategoryType.Expense, "Débito sem categoria", 80m, new(2026, 12, 9), _workspace.OwnerUserId, Now));
            await db.SaveChangesAsync();
        }

        var result = await ChangesAsync();

        Assert.Equal(("Partial", "Uncategorized"), (result.State, Assert.Single(result.Reasons)));
        Assert.Equal([("Income", "Receitas", "600.00"), ("Uncategorized", "Sem categoria", "80.00")], result.Changes.Select(c => (c.Kind, c.Name, c.Difference)));
        // Os textos do banco são diferentes, mas é o mesmo repasse, com outro valor.
        Assert.Equal(new CauseDto("EntryAmount", "Repasse da PJ"), result.Changes[0].Cause);
        // No consolidado o repasse é interno: não é receita nem variação.
        Assert.DoesNotContain((await ChangesAsync("&scope=all")).Changes, c => c.Kind == "Income");
    }

    [Fact]
    public async Task WithoutAPreviousMonth_OrInAFutureMonth_NothingIsCompared()
    {
        await ArrangeAsync();
        await SpendAsync(_pf, _food, "Feira", "400.00", "2026-12-05");

        var noHistory = await ChangesAsync();
        var future = await ChangesAsync("&competence=2027-01");

        Assert.Equal(("Unavailable", "NoPreviousData", 0), (noHistory.State, Assert.Single(noHistory.Reasons), noHistory.Changes.Count));
        Assert.Equal(("Unavailable", "FutureMonth", 0), (future.State, Assert.Single(future.Reasons), future.Changes.Count));
        var stranger = await SignInAsync("mudou-estranha");
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"{Root}/financial-dashboard/month-changes", stranger)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Get, $"{Root}/financial-dashboard/month-changes?competence=2026-13", _owner)).StatusCode);
    }

    private async Task<ChangesDto> ChangesAsync(string query = "")
    {
        var response = await SendAsync(HttpMethod.Get, $"{Root}/financial-dashboard/month-changes?{query.TrimStart('&')}", _owner);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await ReadAsync<ChangesDto>(response);
    }

    private async Task<Guid> PostAsync(string path, object body)
    {
        var response = await SendWithCsrfAsync(HttpMethod.Post, $"{Root}/{path}", _owner, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{path}: {await response.Content.ReadAsStringAsync()}");
        return (await ReadAsync<IdDto>(response)).Id;
    }

    private Task<Guid> SpendAsync(Guid account, Guid category, string description, string amount, string date) =>
        PostAsync("transactions", new { accountId = account, categoryId = category, type = "Expense", description, amount, transactionDate = date });

    private Task<Guid> BuyAsync(Guid card, string description, string amount, string date, string competence) => PostAsync($"credit-cards/{card}/purchases", new
    {
        description, purchaseDate = date, totalAmount = amount, installmentCount = 1, categoryId = _food, amountMode = "Total", previouslyPaidInstallments = 0, firstPendingCompetence = competence, expenseNature = (string?)null,
    });

    private sealed record IdDto(Guid Id);
    private sealed record DistributionDto(string Total);
    private sealed record CauseDto(string Code, string? Description);
    private sealed record ChangeDto(string Kind, Guid? CategoryId, string Name, string Previous, string Current, string Difference, CauseDto Cause);
    private sealed record ShiftDto(string Type, string Description, string Amount, string Side, DateOnly? OtherDate);
    private sealed record ChangesDto(string State, string Competence, string PreviousCompetence, DateOnly From, DateOnly Through, DateOnly PreviousFrom, DateOnly PreviousThrough, bool WholeMonths,
        List<ChangeDto> Changes, List<ShiftDto> DateShifts, List<string> Reasons);
}
