using System.Text.Json;
using Saldo360.Application.Bootstrap;

namespace Saldo360.Infrastructure.Bootstrap;

/// <summary>Minimal read-only export. Keeps the private workbook local; never pretends to inspect existing entity contents.</summary>
public sealed record ReadOnlyBudgetDestinationSnapshot(int SchemaVersion, Guid WorkspaceId, Guid? OwnerUserId,
    string? WorkspaceType, bool? IsActive, bool OwnerExists, DateTimeOffset ReadAtUtc, bool DatabaseReadOnly,
    string[] AppliedMigrations, Dictionary<string, long> Counts)
{
    // Baseline workspace inventory (T08.3/T08.1); T09.1 adds the two explicit tables below.
    private const string Baseline = "financial_accounts financial_budget_targets financial_budgets financial_categories financial_credit_card_import_batches financial_credit_card_import_items financial_credit_card_imported_installments financial_credit_card_installments financial_credit_card_invoice_adjustments financial_credit_card_invoice_payments financial_credit_card_invoices financial_credit_card_purchases financial_credit_cards financial_debt_installment_reconciliations financial_debt_installments financial_debt_payments financial_debts financial_document_inbox_items financial_email_collector_checkpoints financial_goal_allocations financial_goals financial_planned_invoice_reconciliations financial_planned_transactions financial_planning_monthly_parameters financial_planning_scenarios financial_recurrence_materializations financial_recurrences financial_transactions financial_transfers financial_workspace_reset_audit financial_workspace_reset_file_cleanup service_account_bindings";
    private sealed record TableCount(string Table, long Count);
    public static ReadOnlyBudgetDestinationSnapshot Parse(string json)
    {
        var lines = json.Trim().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length > 1 && lines[0].TrimEnd().EndsWith('}'))
        {
            // The shipped psql reader emits bounded NDJSON, not a private database dump.
            var counts = lines.Skip(1).Select(l => JsonSerializer.Deserialize<TableCount>(l, SpreadsheetSnapshot.Json)
                ?? throw new InvalidOperationException("InvalidTableCount")).ToDictionary(x => x.Table, x => x.Count, StringComparer.Ordinal);
            var header = lines[0].TrimEnd();
            json = header[..^1] + ",\"counts\":" + JsonSerializer.Serialize(counts) + "}";
        }
        var result = JsonSerializer.Deserialize<ReadOnlyBudgetDestinationSnapshot>(json, SpreadsheetSnapshot.Json) ?? throw new InvalidOperationException("InvalidDestinationSnapshot");
        if (result.Counts is null || result.AppliedMigrations is null) throw new InvalidOperationException("IncompleteDestinationSnapshot");
        return result;
    }
    public string ContentHash => SpreadsheetSnapshot.Hash(new { SchemaVersion, WorkspaceId, OwnerUserId, WorkspaceType, IsActive, OwnerExists,
        ReadAtUtc, DatabaseReadOnly, AppliedMigrations, Counts = Counts.OrderBy(p => p.Key, StringComparer.Ordinal) });

    public SpreadsheetDryRunResult DryRun(Guid w, SpreadsheetSnapshot source)
    {
        var plan = new BudgetSpreadsheetMapper().Map(w, source); var items = plan.Items.ToList();
        void Invalid(string code, BootstrapDisposition disposition = BootstrapDisposition.Invalid) => items.Add(new("PREFLIGHT:" + code, SpreadsheetEntity.Validation,
            new("Destino"), "ReadOnlyDestinationSnapshot", Status: disposition, Reason: code));
        if (SchemaVersion != 1 || w != WorkspaceId || ReadAtUtc == default || !DatabaseReadOnly) Invalid("InvalidReadOnlyDestinationSnapshot");
        if (OwnerUserId is null || OwnerUserId == Guid.Empty || !OwnerExists || WorkspaceType != "Personal" || IsActive != true) Invalid("ActivePersonalAndPersistedOwnerRequired");
        var schemaReady = AppliedMigrations.Contains(BudgetSpreadsheetImporter.RequiredMigration, StringComparer.Ordinal);
        if (!schemaReady) Invalid("T09.1MigrationNotApplied:DoNotApplyAutomatically");
        var expected = Baseline.Split(' ').Concat(new[] { "financial_bootstrap_provenance", "financial_monthly_aggregate_targets" }).ToHashSet(StringComparer.Ordinal);
        // Recognize the new financial journal only when its schema migration is explicitly present.
        // Unknown tables, a missing expected journal or a nonempty journal still require direct preflight.
        if (AppliedMigrations.Contains("20261024004947_AddOfficialInvoiceConsolidation", StringComparer.Ordinal)) expected.Add("financial_credit_card_invoice_consolidations");
        // Item links of the Pluggy laboratory (T09.1 POC) are workspace-scoped and must be empty like every other table.
        if (AppliedMigrations.Contains("20261028121402_AddPluggyItemLinks", StringComparer.Ordinal)) expected.Add("pluggy_item_links");
        if (AppliedMigrations.Contains("20261222222245_AddTelegramSummary", StringComparer.Ordinal))
            foreach (var table in new[] { "telegram_summary_subscriptions", "telegram_summary_deliveries" }) expected.Add(table);
        if (AppliedMigrations.Contains("20261028135409_AddPluggyTransactionImport", StringComparer.Ordinal))
            foreach (var table in new[] { "pluggy_sync_runs", "pluggy_imported_transactions", "pluggy_transaction_changes" }) expected.Add(table);
        if (AppliedMigrations.Contains("20261028172653_AddPluggyFinancialIntegration", StringComparer.Ordinal))
            foreach (var table in new[] { "pluggy_account_links", "pluggy_postings" }) expected.Add(table);
        if (AppliedMigrations.Contains("20261028181549_AddPluggyCardBills", StringComparer.Ordinal)) expected.Add("pluggy_card_bills");
        if (AppliedMigrations.Contains("20261029000121_AddPluggyInvoiceClosureCreditsAndBalanceAnchors", StringComparer.Ordinal))
            foreach (var table in new[] { "pluggy_card_bill_payments", "financial_account_balance_anchors" }) expected.Add(table);
        if (AppliedMigrations.Contains("20261029153002_AddPluggySyncStateAndRunTrigger", StringComparer.Ordinal)) expected.Add("pluggy_sync_states");
        // A meta de cartões da T10.1 (por conta pagadora) foi substituída pela meta "Todos os cartões" do orçamento (R03): a tabela deixa de existir.
        if (AppliedMigrations.Contains("20261029165819_AddCardSpendingTargets", StringComparer.Ordinal) && !AppliedMigrations.Contains("20261030172644_AddSimplifiedBudgetTargets", StringComparer.Ordinal))
            expected.Add("financial_card_spending_targets");
        if (AppliedMigrations.Contains("20261030184418_AddPluggyAutomationCenter", StringComparer.Ordinal))
            foreach (var table in new[] { "pluggy_automation_settings", "pluggy_categorization_runs" }) expected.Add(table);
        if (AppliedMigrations.Contains("20261203125121_AddPluggyRecoveryCheckpoints", StringComparer.Ordinal))
            expected.Add("pluggy_recovery_checkpoints");
        if (AppliedMigrations.Contains("20261031114044_AddPluggyTransferLinkAudit", StringComparer.Ordinal)) expected.Add("pluggy_transfer_rejections");
        if (AppliedMigrations.Contains("20261031125016_AddBankRefunds", StringComparer.Ordinal)) expected.Add("financial_bank_refunds");
        if (AppliedMigrations.Contains("20261031165952_AddOverdraftRecovery", StringComparer.Ordinal)) expected.Add("overdraft_recovery_snapshots");
        if (AppliedMigrations.Contains("20261223015045_AddOverdraftExitPlans", StringComparer.Ordinal)) expected.Add("overdraft_exit_plans");
        if (AppliedMigrations.Contains("20261223171445_AddCategoryMerges", StringComparer.Ordinal))
            foreach (var table in new[] { "financial_category_merges", "financial_category_merge_items" }) expected.Add(table);
        if (AppliedMigrations.Contains("20261224145720_AddNetWorth", StringComparer.Ordinal))
            foreach (var table in new[] { "financial_assets", "financial_asset_valuations", "financial_net_worth_snapshots" }) expected.Add(table);
        if (AppliedMigrations.Contains("20261031213935_AddPlannedTransfers", StringComparer.Ordinal)) expected.Add("financial_planned_transfers");
        if (AppliedMigrations.Contains("20261224230848_AddPlannedTransferRecurrences", StringComparer.Ordinal)) expected.Add("financial_planned_transfer_recurrences");
        if (AppliedMigrations.Contains("20261101200304_AddFixedObligationConsolidation", StringComparer.Ordinal)) expected.Add("financial_obligation_settlements");
        if (AppliedMigrations.Contains("20261102171709_AddIncomeForecast", StringComparer.Ordinal))
            foreach (var table in new[] { "financial_income_forecasts", "financial_income_forecast_months", "financial_food_provisions" }) expected.Add(table);
        if (AppliedMigrations.Contains("20261104124341_AddPluggyAmountConfirmation", StringComparer.Ordinal)) expected.Add("financial_amount_confirmation_events");
        // T12.1: histórico das regras do orçamento recorrente (padrão com vigência e exceções mensais); workspace-scoped e vazio como as demais.
        if (AppliedMigrations.Contains("20261105224130_AddBudgetRuleChanges", StringComparer.Ordinal)) expected.Add("financial_budget_rule_changes");
        if (AppliedMigrations.Contains("20261029214648_AddMonthlyPlanning", StringComparer.Ordinal))
            foreach (var table in new[] { "financial_plan_lines", "financial_plan_history", "financial_non_working_days" }) expected.Add(table);
        if (Baseline.Split(' ').Any(t => !Counts.ContainsKey(t)) || Counts.Keys.Any(t => !expected.Contains(t)) || Counts.Values.Any(n => n < 0)) Invalid("IncompleteDestinationInventoryRequiresDirectPreflight");
        if (schemaReady && expected.Any(t => !Counts.ContainsKey(t))) Invalid("MissingT09.1TablesRequiresDirectPreflight");
        foreach (var p in Counts.Where(p => p.Value != 0 && p.Key != "financial_workspace_reset_audit"))
            Invalid("NonEmptyDestinationRequiresDirectProvenancePreflight:" + p.Key, BootstrapDisposition.Conflict);
        // No claiming AlreadyImported from names/counts. Nonempty targets use the database-backed inspector.
        var graph = SpreadsheetDomainGraph.Build(plan with { Items = items }, OwnerUserId ?? Guid.Empty, ReadAtUtc);
        var counts = new Dictionary<string, long>(Counts) { ["__migrations"] = AppliedMigrations.Length };
        foreach (var table in expected) counts.TryAdd(table, -1); // absent != known empty
        return new(w, OwnerUserId, plan.SourceHash, plan.PlanHash, source.ReadAtUtc, ReadAtUtc, DatabaseReadOnly,
            graph.Items, counts, "ReadOnlyDestinationSnapshot", ContentHash);
    }
}
