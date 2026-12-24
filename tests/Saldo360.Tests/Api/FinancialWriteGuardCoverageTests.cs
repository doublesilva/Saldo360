using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Saldo360.Infrastructure.Persistence;
using Saldo360.Application.Workspaces;
using Saldo360.Infrastructure.Workspaces;
using Saldo360.Tests.Support;

namespace Saldo360.Tests.Api;

/// <summary>
/// Toda tabela do orçamento precisa do gatilho saldo360_financial_write_guard: sem ele, uma gravação iniciada antes de "zerar orçamento"
/// termina depois e deixa sobras. O gatilho não é herdado: cada migration que cria uma tabela com workspace_id o instala nela.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "CORE")]
[Trait("Area", "Workspaces")]
[Trait("Dependency", "PostgreSQL")]
public sealed class FinancialWriteGuardCoverageTests(PostgresFixture postgres) : PostgresApiTestBase(postgres)
{
    /// <summary>Registros do próprio zerar: gravados por ele e preservados depois dele, por isso sem o gatilho.</summary>
    private static readonly string[] Exceptions = ["financial_workspace_reset_audit", "financial_workspace_reset_file_cleanup"];

    private static readonly string[] LaterFinancial =
    [
        "financial_account_balance_anchors", "financial_amount_confirmation_events", "financial_bank_refunds", "financial_budget_rule_changes",
        "financial_food_provisions", "financial_income_forecast_months", "financial_income_forecasts", "financial_non_working_days",
        "financial_obligation_settlements", "financial_plan_history", "financial_plan_lines", "financial_planned_transfers",
    ];

    private static readonly string[] PluggyAndRecovery =
    [
        "overdraft_recovery_snapshots", "pluggy_account_links", "pluggy_automation_settings", "pluggy_card_bill_payments", "pluggy_card_bills",
        "pluggy_categorization_runs", "pluggy_imported_transactions", "pluggy_item_links", "pluggy_postings", "pluggy_recovery_checkpoints",
        "pluggy_sync_runs", "pluggy_sync_states", "pluggy_transaction_changes", "pluggy_transfer_rejections",
    ];

    private static readonly string[] CreatedAfterTheGuard = [.. LaterFinancial, .. PluggyAndRecovery];

    /// <summary>Nascem com o gatilho na própria migration: voltar atrás remove as tabelas, não só o gatilho.</summary>
    private static readonly string[] CreatedWithTheGuard = ["financial_asset_valuations", "financial_assets", "financial_category_merge_items", "financial_category_merges", "financial_net_worth_snapshots", "financial_planned_transfer_recurrences", "overdraft_exit_plans", "telegram_summary_deliveries", "telegram_summary_subscriptions"];

    private static async Task<IEnumerable<string>> UnguardedAsync(Saldo360DbContext db)
    {
        // tgtype 31 = BEFORE, FOR EACH ROW, INSERT + UPDATE + DELETE; tgenabled 'O' = ativo.
        var unguarded = await db.Database.SqlQueryRaw<string>("""
            SELECT c.relname::text AS "Value" FROM pg_class c
            JOIN pg_attribute a ON a.attrelid = c.oid AND a.attname = 'workspace_id' AND NOT a.attisdropped
            WHERE c.relnamespace = 'public'::regnamespace AND c.relkind IN ('r', 'p')
              AND NOT EXISTS (SELECT 1 FROM pg_trigger t WHERE t.tgrelid = c.oid AND t.tgfoid = 'saldo360_financial_write_guard'::regproc
                  AND t.tgtype = 31 AND t.tgenabled = 'O' AND t.tgqual IS NULL)
            """).ToListAsync();
        return unguarded.Order(StringComparer.Ordinal);
    }

    [Fact]
    public async Task EveryTableWithWorkspace_HasTheWriteGuard_ExceptTheExplicitList()
    {
        await using var db = Db();
        Assert.Equal(Exceptions, await UnguardedAsync(db));
    }

    [Fact]
    public async Task WriterStartedBeforeReset_IsRejectedInEveryTableCreatedAfterTheGuard()
    {
        var session = await SignInAsync("reset-owner");
        var w = await CreateWorkspaceAsync(session);
        await using (var seed = Db()) await FinancialResetFixture.SeedAsync(seed, w.Id, w.OwnerUserId);

        // A primeira leitura do escritor captura a versão do orçamento anterior ao zerar, como numa requisição demorada.
        using var operation = FinancialWriteScope.Enter(w.Id);
        await using var writer = Db();
        var rows = new Dictionary<string, string>();
        string[] guarded = [.. CreatedAfterTheGuard, .. CreatedWithTheGuard];
        foreach (var table in guarded)
        {
            var select = $"SELECT to_jsonb(t)::text AS \"Value\" FROM \"{table}\" t WHERE workspace_id = {{0}} LIMIT 1";
            rows[table] = (await writer.Database.SqlQueryRaw<string>(select, w.Id).ToListAsync()).Single();
        }

        using (FinancialWriteScope.Enter(w.Id))
        {
            await using var resetDb = Db();
            await new FinancialWorkspaceResetService(resetDb).ResetAsync(w.Id, w.OwnerUserId, "APAGAR ORÇAMENTO", "synthetic", default);
        }

        var outcomes = new Dictionary<string, string>();
        foreach (var (table, row) in rows)
        {
            var insert = $"INSERT INTO \"{table}\" SELECT * FROM jsonb_populate_record(NULL::\"{table}\", {{0}}::jsonb)";
            try
            {
                await writer.Database.ExecuteSqlRawAsync(insert, row);
                outcomes[table] = "sobra gravada";
            }
            catch (PostgresException error) { outcomes[table] = error.MessageText; }
        }

        Assert.Equal(guarded.ToDictionary(t => t, _ => "FINANCIAL_WORKSPACE_RESET_CONFLICT"), outcomes);
        await using var db = Db();
        var preview = await new FinancialWorkspaceResetService(db).PreviewAsync(w.Id, w.OwnerUserId, default);
        Assert.All(preview.Counts, item => Assert.Equal(0, item.Value));
    }

    [Fact]
    public async Task Down_RemovesOnlyTheLaterGuards_KeepsTheRows_AndReapplies()
    {
        var session = await SignInAsync("reset-owner");
        var w = await CreateWorkspaceAsync(session);
        await using (var seed = Db()) await FinancialResetFixture.SeedAsync(seed, w.Id, w.OwnerUserId);

        async Task<Dictionary<string, int>> Rows(Saldo360DbContext db)
        {
            var counts = new Dictionary<string, int>();
            foreach (var table in CreatedAfterTheGuard)
            {
                var count = $"SELECT count(*)::int AS \"Value\" FROM \"{table}\"";
                counts[table] = await db.Database.SqlQueryRaw<int>(count).SingleAsync();
            }
            return counts;
        }

        await using var db = Db();
        var before = await Rows(db);
        Assert.All(before, item => Assert.True(item.Value > 0, item.Key));

        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261218222833_InstallWriteGuardOnLaterFinancialTables");
        Assert.Equal(PluggyAndRecovery.Concat(Exceptions).Order(StringComparer.Ordinal), await UnguardedAsync(db));
        Assert.Equal(before, await Rows(db));

        await migrator.MigrateAsync("20261215170051_AddOverdraftCharges");
        Assert.Equal(CreatedAfterTheGuard.Concat(Exceptions).Order(StringComparer.Ordinal), await UnguardedAsync(db));
        Assert.Equal(before, await Rows(db));

        await db.Database.MigrateAsync();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Equal(Exceptions, await UnguardedAsync(db));
        Assert.Equal(before, await Rows(db));
    }
}
