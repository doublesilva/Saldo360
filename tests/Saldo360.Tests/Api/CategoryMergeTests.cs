using System.Net;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Saldo360.Domain.Budgets;
using Saldo360.Infrastructure.Persistence;
using Saldo360.Tests.Support;

namespace Saldo360.Tests.Api;

/// <summary>
/// FINUX-59: juntar uma categoria em outra, sobre PostgreSQL real. A prévia diz o que muda, só a categoria muda (inclusive em fatura oficial fechada), os totais por mês ficam
/// iguais e desfazer devolve tudo, menos o que a pessoa reclassificou depois.
/// </summary>
[Collection(PostgresSecondaryCollection.Name)]
[Trait("Category", "CORE")]
[Trait("Area", "Categories")]
[Trait("Dependency", "PostgreSQL")]
public sealed class CategoryMergeTests(PostgresFixture postgres) : PostgresApiTestBase(postgres)
{
    private string _owner = null!;
    private WorkspaceDto _family = null!;

    private string Base => $"/api/financial-workspaces/{_family.Id}";

    private async Task ArrangeAsync()
    {
        _owner = await SignInAsync("fusao-dona");
        _family = await CreateWorkspaceAsync(_owner);
    }

    [Fact]
    public async Task Merge_ChangesOnlyTheCategory_InEveryOrigin_EvenInAnOfficialInvoice_AndUndoRestoresEveryRow()
    {
        await ArrangeAsync();
        Guid source;
        await using (var seed = Db())
        {
            source = (await FinancialResetFixture.SeedAsync(seed, _family.Id, _family.OwnerUserId)).Category;
            await using var tx = await seed.Database.BeginTransactionAsync();
            await seed.Database.ExecuteSqlRawAsync("SELECT set_config('saldo360.category_merge', {0}, true)", _family.Id.ToString());
            await seed.Database.ExecuteSqlRawAsync("UPDATE financial_credit_card_installments SET official_category_id = {0}", source);
            await seed.Database.ExecuteSqlRawAsync("UPDATE pluggy_postings SET learned_merchant_category_id = {0}", source);
            await tx.CommitAsync();
        }
        await AddGoalAsync(source, 300m);
        var target = await CreateAsync("Destino", "Expense");
        // A fixture traz uma provisão de alimentação com a origem: as duas precisam estar nela.
        await using (var db = Db()) await db.Database.ExecuteSqlRawAsync("UPDATE financial_food_provisions SET category_ids = array_append(category_ids, {0}) WHERE competence IS NULL", target);
        var before = await RowsAsync();
        var beforeWithoutCategory = await RowsAsync(withoutCategory: true);

        var preview = await PreviewAsync(source, target);

        Assert.Null(preview.Blocker);
        Assert.Equal(new Dictionary<string, int>
        {
            ["transactions"] = 1, ["cardPurchases"] = 1, ["cardImportedInstallments"] = 1, ["cardInvoiceAdjustments"] = 1, ["plannedTransactions"] = 4, ["recurrences"] = 1,
            ["debtInstallments"] = 1, ["planLines"] = 1, ["budgetTargets"] = 1, ["budgetRules"] = 1, ["learnedRules"] = 2,
        }, preview.Changes.ToDictionary(c => c.Source, c => c.Count));
        Assert.Equal((15, 3, false), (preview.TotalRecords, preview.OfficialInvoiceRecords, preview.GoalsChoiceRequired));
        Assert.Equal(before, await RowsAsync());

        var merge = await ReadAsync<MergeDto>(await MergeAsync(source, target, preview.TotalRecords));

        Assert.Equal((15, "Expense", "Destino"), (merge.RecordCount, merge.Source, merge.Target));
        Assert.Equal(beforeWithoutCategory, await RowsAsync(withoutCategory: true));
        Assert.Empty((await PreviewAsync(source, target)).Changes);
        await using (var db = Db())
        {
            Assert.Equal(target, (await db.FinancialCreditCardInstallments.SingleAsync()).OfficialCategoryId);
            Assert.False((await db.FinancialCategories.SingleAsync(c => c.Id == source)).IsActive);
        }

        var undo = await UndoAsync(merge.Id);

        Assert.Equal(HttpStatusCode.OK, undo.StatusCode);
        Assert.Equal(new UndoDto(15, 0), await ReadAsync<UndoDto>(undo));
        Assert.Equal(before, await RowsAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await UndoAsync(merge.Id)).StatusCode);
    }

    [Theory]
    [InlineData("financial_credit_card_purchases", "description = 'Outra', category_id = category_id")]
    [InlineData("financial_credit_card_installments", "amount = amount + 1")]
    [InlineData("financial_credit_card_imported_installments", "description = 'Outra'")]
    [InlineData("financial_credit_card_invoice_adjustments", "amount = amount + 1")]
    public async Task OfficialInvoice_StillRefusesAnyOtherChange_EvenDuringAMerge(string table, string change)
    {
        await ArrangeAsync();
        await using var db = Db();
        var category = (await FinancialResetFixture.SeedAsync(db, _family.Id, _family.OwnerUserId)).Category;

        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            await db.Database.ExecuteSqlRawAsync("SELECT set_config('saldo360.category_merge', {0}, true)", _family.Id.ToString());
#pragma warning disable EF1002
            var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync($"UPDATE {table} SET {change}"));
            Assert.Equal("OFFICIAL_INVOICE_IMMUTABLE", error.MessageText);
        }

        // Fora da fusão, nem a categoria: a permissão termina com a transação.
        var column = table.EndsWith("card_installments", StringComparison.Ordinal) ? "official_category_id" : "category_id";
        var outside = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync($"UPDATE {table} SET {column} = {{0}}", category));
#pragma warning restore EF1002
        Assert.Equal("OFFICIAL_INVOICE_IMMUTABLE", outside.MessageText);
    }

    [Fact]
    public async Task Undo_KeepsWhatWasReclassifiedOrCreatedAfterTheMerge()
    {
        await ArrangeAsync();
        var (source, target, other) = (await CreateAsync("Farmácia", "Expense"), await CreateAsync("Saúde", "Expense"), await CreateAsync("Pets", "Expense"));
        var account = await CreateAccountAsync();
        var (kept, moved) = (await CreateTransactionAsync(account, source), await CreateTransactionAsync(account, source));
        var merge = await ReadAsync<MergeDto>(await MergeAsync(source, target, 2));
        var created = await CreateTransactionAsync(account, target);
        await using (var db = Db()) await db.Database.ExecuteSqlRawAsync("UPDATE financial_transactions SET category_id = {0} WHERE id = {1}", other, moved);

        Assert.Equal(new UndoDto(1, 1), await ReadAsync<UndoDto>(await UndoAsync(merge.Id)));

        await using var verify = Db();
        var categories = await verify.FinancialTransactions.ToDictionaryAsync(t => t.Id, t => t.CategoryId);
        Assert.Equal((source, other, target), (categories[kept], categories[moved], categories[created]));
        Assert.True((await verify.FinancialCategories.SingleAsync(c => c.Id == source)).IsActive);
    }

    [Theory]
    [InlineData("Target", 500)]
    [InlineData("Source", 300)]
    public async Task GoalsInBoth_AskWhichOneStays_AndUndoRestoresTheOther(string keep, int expected)
    {
        await ArrangeAsync();
        var (source, target) = (await CreateAsync("Farmácia", "Expense"), await CreateAsync("Saúde", "Expense"));
        await AddGoalAsync(source, 300m);
        await AddGoalAsync(target, 500m);
        var before = await RowsAsync();
        var preview = await PreviewAsync(source, target);
        Assert.Equal((true, true), (preview.GoalsChoiceRequired, preview.CanKeepSourceGoals));

        var refused = await MergeAsync(source, target, preview.TotalRecords);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("CATEGORY_MERGE_REFUSED", (await ReadAsync<ProblemDto>(refused)).Code);
        Assert.Equal(before, await RowsAsync());

        var merge = await ReadAsync<MergeDto>(await MergeAsync(source, target, preview.TotalRecords, keep));

        await using (var db = Db())
        {
            var rule = Assert.Single(await db.FinancialBudgetRuleChanges.ToListAsync());
            Assert.Equal((target, (decimal?)expected), (rule.CategoryId, rule.Amount));
        }
        Assert.Equal(HttpStatusCode.OK, (await UndoAsync(merge.Id)).StatusCode);
        Assert.Equal(before, await RowsAsync());
    }

    [Fact]
    public async Task GoalInTheMainOfTheTarget_CannotBeDoubledByTheSourceGoal()
    {
        await ArrangeAsync();
        var (source, main) = (await CreateAsync("Farmácia", "Expense"), await CreateAsync("Saúde", "Expense"));
        var target = await CreateAsync("Remédios", "Expense", main);
        await AddGoalAsync(source, 300m);
        await AddGoalAsync(main, 500m);

        var preview = await PreviewAsync(source, target);

        Assert.Equal((true, false), (preview.GoalsChoiceRequired, preview.CanKeepSourceGoals));
        Assert.Equal(HttpStatusCode.Conflict, (await MergeAsync(source, target, preview.TotalRecords, "Source")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await MergeAsync(source, target, preview.TotalRecords, "Target")).StatusCode);
        await using var db = Db();
        Assert.Equal(main, Assert.Single(await db.FinancialBudgetRuleChanges.ToListAsync()).CategoryId);
    }

    [Fact]
    public async Task ChangedAfterThePreview_IsRefusedWithoutTouchingAnything()
    {
        await ArrangeAsync();
        var (source, target) = (await CreateAsync("Farmácia", "Expense"), await CreateAsync("Saúde", "Expense"));
        await CreateTransactionAsync(await CreateAccountAsync(), source);
        var before = await RowsAsync();

        var response = await MergeAsync(source, target, 0);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("CATEGORY_MERGE_PREVIEW_CHANGED", (await ReadAsync<ProblemDto>(response)).Code);
        Assert.Equal(before, await RowsAsync());
    }

    [Fact]
    public async Task RevenueRuleChangedAfterTheMerge_MakesUndoCancelItself()
    {
        await ArrangeAsync();
        var (source, target) = (await CreateAsync("Bônus", "Income"), await CreateAsync("Salário", "Income"));
        await CreateTransactionAsync(await CreateAccountAsync(), source, "Income");
        var merge = await ReadAsync<MergeDto>(await MergeAsync(source, target, 1));
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(HttpMethod.Put, $"{Base}/categories/{target}", _owner, new { name = "Salário", isActive = true, excludedFromRevenue = true })).StatusCode);
        var before = await RowsAsync();

        var undo = await UndoAsync(merge.Id);

        Assert.Equal(HttpStatusCode.Conflict, undo.StatusCode);
        Assert.Equal("CATEGORY_MERGE_TOTALS_CHANGED", (await ReadAsync<ProblemDto>(undo)).Code);
        Assert.Equal(before, await RowsAsync());
    }

    [Fact]
    public async Task ChainedMerges_AreUndoneFromTheLatest_AndAMergedCategoryCannotBeEditedOrDeleted()
    {
        await ArrangeAsync();
        var (a, b, c) = (await CreateAsync("Farmácia", "Expense"), await CreateAsync("Saúde", "Expense"), await CreateAsync("Bem-estar", "Expense"));
        var first = await ReadAsync<MergeDto>(await MergeAsync(a, b, 0));
        var second = await ReadAsync<MergeDto>(await MergeAsync(b, c, 0));

        var edit = await SendWithCsrfAsync(HttpMethod.Put, $"{Base}/categories/{a}", _owner, new { name = "Farmácia", isActive = true });
        Assert.Equal((HttpStatusCode.Conflict, "CATEGORY_MERGED"), (edit.StatusCode, (await ReadAsync<ProblemDto>(edit)).Code));
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(HttpMethod.Delete, $"{Base}/categories/{a}", _owner)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await UndoAsync(first.Id)).StatusCode);
        var listed = await ReadAsync<List<MergeDto>>(await SendAsync(HttpMethod.Get, $"{Base}/categories/merges", _owner));
        Assert.Equal([second.Id, first.Id], listed.Select(m => m.Id));
        Assert.Equal([true, false], listed.Select(m => m.UndoBlocker is null));

        Assert.Equal(HttpStatusCode.OK, (await UndoAsync(second.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await UndoAsync(first.Id)).StatusCode);
        // Fusão desfeita é só histórico: a categoria sem uso volta a poder ser excluída.
        Assert.Equal(HttpStatusCode.NoContent, (await SendWithCsrfAsync(HttpMethod.Delete, $"{Base}/categories/{a}", _owner)).StatusCode);
    }

    [Fact]
    public async Task Merging_IsPerBudget_AndRequiresCsrf()
    {
        await ArrangeAsync();
        var (source, target) = (await CreateAsync("Farmácia", "Expense"), await CreateAsync("Saúde", "Expense"));
        var outsider = await SignInAsync("fusao-estranho");
        var otherFamily = await CreateWorkspaceAsync(outsider);
        var body = new { targetCategoryId = target, expectedRecords = 0 };

        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"{Base}/categories/{source}/merge-preview?targetId={target}", outsider)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithCsrfAsync(HttpMethod.Post, $"{Base}/categories/{source}/merge", outsider, body)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithCsrfAsync(HttpMethod.Post, $"/api/financial-workspaces/{otherFamily.Id}/categories/{source}/merge", outsider, body)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendJsonAsync(HttpMethod.Post, $"{Base}/categories/{source}/merge", _owner, csrf: null, body)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync(HttpMethod.Post, $"{Base}/categories/{source}/merge", _owner, new { targetCategoryId = target })).StatusCode);
        await using var db = Db();
        Assert.False(await db.FinancialCategoryMerges.AnyAsync());
    }

    private async Task<PreviewDto> PreviewAsync(Guid source, Guid target) =>
        await ReadAsync<PreviewDto>(await SendAsync(HttpMethod.Get, $"{Base}/categories/{source}/merge-preview?targetId={target}", _owner));

    private Task<HttpResponseMessage> MergeAsync(Guid source, Guid target, int expectedRecords, string? keepGoals = null) =>
        SendWithCsrfAsync(HttpMethod.Post, $"{Base}/categories/{source}/merge", _owner, new { targetCategoryId = target, keepGoals, expectedRecords });

    private Task<HttpResponseMessage> UndoAsync(Guid merge) => SendWithCsrfAsync(HttpMethod.Post, $"{Base}/categories/merges/{merge}/undo", _owner);

    private async Task<Guid> CreateAsync(string name, string type, Guid? parent = null)
    {
        var response = await SendWithCsrfAsync(HttpMethod.Post, $"{Base}/categories", _owner, parent is null ? new { name, type } : (object)new { name, parentCategoryId = parent });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await ReadAsync<IdDto>(response)).Id;
    }

    private async Task<Guid> CreateAccountAsync()
    {
        var response = await SendWithCsrfAsync(HttpMethod.Post, $"{Base}/accounts", _owner, new { name = "Conta", type = "Checking", financialScope = "PF" });
        return (await ReadAsync<IdDto>(response)).Id;
    }

    private async Task<Guid> CreateTransactionAsync(Guid accountId, Guid categoryId, string type = "Expense")
    {
        var response = await SendWithCsrfAsync(HttpMethod.Post, $"{Base}/transactions", _owner,
            new { accountId, categoryId, type, description = "Teste", amount = "10.00", transactionDate = "2026-10-06" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await ReadAsync<IdDto>(response)).Id;
    }

    private async Task AddGoalAsync(Guid categoryId, decimal amount)
    {
        await using var db = Db();
        db.FinancialBudgetRuleChanges.Add(FinancialBudgetRuleChange.Create(_family.Id, BudgetRuleScope.FromCompetence, BudgetRuleTarget.Category, categoryId, new(2026, 10, 1), 1,
            BudgetRuleAction.Set, amount, null, _family.OwnerUserId, DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();
    }

    /// <summary>Todas as linhas do orçamento, exceto o registro das próprias fusões. Sem a categoria (e a situação dela), tudo precisa ficar idêntico depois da fusão.</summary>
    private async Task<string> RowsAsync(bool withoutCategory = false)
    {
        await using Saldo360DbContext db = Db();
        var tables = db.Model.GetEntityTypes().Where(e => e.FindProperty("WorkspaceId") is not null).Select(e => e.GetTableName()!)
            .Where(t => !t.StartsWith("financial_category_merge", StringComparison.Ordinal)).Distinct().Order(StringComparer.Ordinal);
        var ignored = withoutCategory ? " - 'category_id' - 'official_category_id' - 'financial_category_id' - 'learned_merchant_category_id' - 'is_active'" : "";
        var rows = new List<string>();
        foreach (var table in tables)
        {
            var sql = $"SELECT coalesce(string_agg((to_jsonb(t){ignored})::text, E'\\n' ORDER BY to_jsonb(t)->>'id', (to_jsonb(t){ignored})::text), '') AS \"Value\" FROM \"{table}\" t WHERE workspace_id = {{0}}";
            rows.Add($"{table}: {await db.Database.SqlQueryRaw<string>(sql, _family.Id).SingleAsync()}");
        }
        return string.Join("\n", rows);
    }

    private sealed record IdDto(Guid Id);
    private sealed record ReferenceDto(string Source, string Label, int Count);
    private sealed record PreviewDto(List<ReferenceDto> Changes, int OfficialInvoiceRecords, bool GoalsChoiceRequired, bool CanKeepSourceGoals, string? Blocker, int TotalRecords);
    private sealed record MergeDto(Guid Id, string Source, string Target, int RecordCount, string? UndoBlocker);
    private sealed record UndoDto(int Restored, int Kept);
    private sealed record ProblemDto(string Code, string Title);
}
