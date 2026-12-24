using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Saldo360.Application.Categories;
using Saldo360.Application.Classification;
using Saldo360.Domain.Budgets;
using Saldo360.Domain.Categories;
using Saldo360.Domain.Common;
using Saldo360.Infrastructure.Budgets;

namespace Saldo360.Infrastructure.Categories;

/// <summary>FINUX-59: juntar uma categoria em outra, com prévia, conferência dos totais por mês e desfazer.</summary>
internal sealed partial class FinancialCategoryRepository
{
    private const string BudgetTargetsSlot = "budgetTargets", BudgetRulesSlot = "budgetRules";

    /// <summary>Toda coluna que guarda a categoria de um registro. <c>Label</c> nulo = reflexo de um registro já contado em outra linha (não aparece na prévia).</summary>
    private sealed record MergeSlot(string Key, string? Label, string Table, string Column = "category_id");

    private static readonly MergeSlot[] MergeSlots =
    [
        new("transactions", "Lançamentos", "financial_transactions"),
        new("cardPurchases", "Compras no cartão", "financial_credit_card_purchases"),
        new("cardInstallments", null, "financial_credit_card_installments", "official_category_id"),
        new("cardImportedInstallments", "Parcelas importadas do cartão", "financial_credit_card_imported_installments"),
        new("cardInvoiceAdjustments", "Ajustes de fatura", "financial_credit_card_invoice_adjustments"),
        new("plannedTransactions", "Previsões", "financial_planned_transactions"),
        new("recurrences", "Recorrências", "financial_recurrences", "financial_category_id"),
        new("debtInstallments", "Parcelas de dívidas", "financial_debt_installments"),
        new("planLines", "Linhas do planejamento mensal", "financial_plan_lines"),
        new(BudgetTargetsSlot, "Metas de um mês", "financial_budget_targets"),
        new(BudgetRulesSlot, "Alterações de metas", "financial_budget_rule_changes"),
        new("pluggyPostings", null, "pluggy_postings"),
        new("learnedRules", "Regras ensinadas na classificação", "pluggy_postings", "learned_merchant_category_id"),
    ];

    private static readonly MergeSlot[] GoalSlots = MergeSlots.Where(s => s.Key is BudgetTargetsSlot or BudgetRulesSlot).ToArray();

    public async Task<CategoryMergePreviewDto?> PreviewMergeAsync(Guid workspaceId, Guid sourceId, Guid targetId, CancellationToken cancellationToken)
    {
        if (await MergeSideAsync(workspaceId, sourceId, cancellationToken) is not { } source || await MergeSideAsync(workspaceId, targetId, cancellationToken) is not { } target)
        {
            return null;
        }

        var changes = new List<CategoryReferenceDto>();
        foreach (var slot in MergeSlots.Where(s => s.Label is not null))
        {
            var count = await ScalarAsync($"SELECT count(*)::int AS \"Value\" FROM {slot.Table} WHERE workspace_id = {{0}} AND {slot.Column} = {{1}}", cancellationToken, workspaceId, sourceId);
            if (count > 0) changes.Add(new(slot.Key, slot.Label!, count));
        }

        var relativesHaveGoals = await RelativesHaveGoalsAsync(workspaceId, sourceId, targetId, cancellationToken);
        return new(source, target, changes, await OfficialInvoiceRecordsAsync(workspaceId, sourceId, cancellationToken),
            source.HasGoals && (target.HasGoals || relativesHaveGoals), !relativesHaveGoals, CategoryMergeRules.Blocker(source, target));
    }

    public async Task<CategoryMergeResult> MergeAsync(
        Guid workspaceId, Guid sourceId, Guid targetId, CategoryMergeGoals? keepGoals, int expectedRecords, Guid userId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            await LockWorkspaceAsync(workspaceId, cancellationToken);
            if (await PreviewMergeAsync(workspaceId, sourceId, targetId, cancellationToken) is not { } preview) return CategoryMergeResult.NotFound;
            if (preview.Blocker is { } blocker) return CategoryMergeResult.Refused(blocker);
            if (preview.TotalRecords != expectedRecords) return CategoryMergeResult.PreviewChanged;
            if (preview.GoalsChoiceRequired && keepGoals is null) return CategoryMergeResult.Refused("As duas categorias têm meta. Escolha qual continua valendo.");
            if (preview.GoalsChoiceRequired && keepGoals == CategoryMergeGoals.Source && !preview.CanKeepSourceGoals)
                return CategoryMergeResult.Refused("A categoria principal ou uma subcategoria do destino já tem meta: manter a meta da origem contaria o mesmo gasto duas vezes.");

            var before = await MonthTotalsAsync(workspaceId, now, cancellationToken);
            var source = await db.FinancialCategories.SingleAsync(c => c.WorkspaceId == workspaceId && c.Id == sourceId, cancellationToken);
            var target = await db.FinancialCategories.SingleAsync(c => c.WorkspaceId == workspaceId && c.Id == targetId, cancellationToken);
            var merge = FinancialCategoryMerge.Create(source, target, preview.TotalRecords, userId, now);
            db.FinancialCategoryMerges.Add(merge);
            source.Update(source.Name, isActive: false);
            await db.SaveChangesAsync(cancellationToken);

            if (preview.GoalsChoiceRequired) await SetGoalsAsideAsync(merge, keepGoals == CategoryMergeGoals.Source ? targetId : sourceId, cancellationToken);
            await AllowCategoryChangeAsync(workspaceId, cancellationToken);
            foreach (var slot in MergeSlots)
            {
                await ExecuteAsync($$"""
                    WITH moved AS (UPDATE {{slot.Table}} SET {{slot.Column}} = {2} WHERE workspace_id = {0} AND {{slot.Column}} = {1} RETURNING id)
                    INSERT INTO financial_category_merge_items (id, workspace_id, merge_id, slot, record_id) SELECT gen_random_uuid(), {0}, {3}, {4}, id FROM moved
                    """, cancellationToken, workspaceId, sourceId, targetId, merge.Id, slot.Key);
            }

            if (!SameTotals(before, await MonthTotalsAsync(workspaceId, now, cancellationToken))) return CategoryMergeResult.TotalsChanged;
            await transaction.CommitAsync(cancellationToken);
            return new(CategoryMergeOutcome.Done, new(merge.Id, sourceId, preview.Source.Label, targetId, preview.Target.Label, merge.RecordCount, merge.CreatedAt, null));
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    public async Task<CategoryMergeResult> UndoMergeAsync(Guid workspaceId, Guid mergeId, Guid userId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            await LockWorkspaceAsync(workspaceId, cancellationToken);
            var merge = await db.FinancialCategoryMerges.SingleOrDefaultAsync(m => m.WorkspaceId == workspaceId && m.Id == mergeId && m.UndoneAt == null, cancellationToken);
            if (merge is null) return CategoryMergeResult.NotFound;
            if (await UndoBlockerAsync(workspaceId, merge.TargetCategoryId, cancellationToken) is { } blocker) return CategoryMergeResult.Refused(blocker);

            var before = await MonthTotalsAsync(workspaceId, now, cancellationToken);
            await AllowCategoryChangeAsync(workspaceId, cancellationToken);
            var (restored, recorded) = (0, 0);
            foreach (var slot in MergeSlots)
            {
                // Só volta o que ainda está no destino: o que a pessoa reclassificou depois continua como ela deixou.
                var moved = await ExecuteAsync($$"""
                    UPDATE {{slot.Table}} t SET {{slot.Column}} = {1} FROM financial_category_merge_items i
                    WHERE i.merge_id = {3} AND i.slot = {4} AND i.removed_row IS NULL AND t.id = i.record_id AND t.workspace_id = {0} AND t.{{slot.Column}} = {2}
                    """, cancellationToken, workspaceId, merge.SourceCategoryId, merge.TargetCategoryId, merge.Id, slot.Key);
                if (slot.Label is null) continue;
                restored += moved;
                recorded += await db.FinancialCategoryMergeItems.CountAsync(i => i.MergeId == merge.Id && i.Slot == slot.Key && i.RemovedRow == null, cancellationToken);
            }

            await RestoreGoalsAsync(merge.Id, cancellationToken);
            merge.Undo(userId, now);
            var source = await db.FinancialCategories.SingleAsync(c => c.Id == merge.SourceCategoryId, cancellationToken);
            source.Update(source.Name, merge.SourceWasActive);
            await db.SaveChangesAsync(cancellationToken);

            if (!SameTotals(before, await MonthTotalsAsync(workspaceId, now, cancellationToken))) return CategoryMergeResult.TotalsChanged;
            await transaction.CommitAsync(cancellationToken);
            return new(CategoryMergeOutcome.Done, Undo: new(restored, recorded - restored));
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    public async Task<IReadOnlyList<CategoryMergeDto>> ListMergesAsync(Guid workspaceId, CancellationToken cancellationToken)
    {
        var merges = await db.FinancialCategoryMerges.AsNoTracking().Where(m => m.WorkspaceId == workspaceId && m.UndoneAt == null).OrderByDescending(m => m.CreatedAt).ToListAsync(cancellationToken);
        if (merges.Count == 0) return [];
        var labels = (await ListAsync(workspaceId, includeInactive: true, cancellationToken)).ToDictionary(c => c.Id, c => c.Path);
        var mergedAway = merges.Select(m => m.SourceCategoryId).ToHashSet();
        return merges.Select(m => new CategoryMergeDto(m.Id, m.SourceCategoryId, labels[m.SourceCategoryId], m.TargetCategoryId, labels[m.TargetCategoryId], m.RecordCount, m.CreatedAt,
            mergedAway.Contains(m.TargetCategoryId) ? UndoLaterFirst : null)).ToList();
    }

    private const string UndoLaterFirst = "A categoria de destino foi juntada a outra depois. Desfaça primeiro a fusão mais recente.";

    private async Task<string?> UndoBlockerAsync(Guid workspaceId, Guid targetId, CancellationToken ct) =>
        await db.FinancialCategoryMerges.AnyAsync(m => m.WorkspaceId == workspaceId && m.SourceCategoryId == targetId && m.UndoneAt == null, ct) ? UndoLaterFirst : null;

    private async Task<CategoryMergeSide?> MergeSideAsync(Guid workspaceId, Guid categoryId, CancellationToken ct)
    {
        if (await GetAsync(workspaceId, categoryId, ct) is not { } category) return null;
        return new(category.Id, category.Path, category.Type, category.IsAvailable,
            await db.FinancialCategories.CountAsync(c => c.WorkspaceId == workspaceId && c.ParentCategoryId == categoryId, ct),
            category.ExcludedFromRevenue, category.IsEssential, category.IsIndependentIncome, category.MergedIntoCategoryId is not null, await InFoodProvisionAsync(workspaceId, category, ct),
            FinancialCategoryMatching.Key(category.Name) == "outros", await HaveGoalsAsync(workspaceId, [categoryId], ct));
    }

    /// <summary>A mesma regra da leitura da provisão (<c>MonthlyPlanRepository.FoodProvisionAsync</c>): as categorias configuradas ou, sem elas, as de despesa com "aliment" no nome.</summary>
    private async Task<bool> InFoodProvisionAsync(Guid workspaceId, FinancialCategoryDto category, CancellationToken ct)
    {
        var configured = await db.FinancialFoodProvisions.AsNoTracking().Where(p => p.WorkspaceId == workspaceId && p.Competence == null).Select(p => p.CategoryIds).FirstOrDefaultAsync(ct);
        return configured is { Length: > 0 } ? configured.Contains(category.Id)
            : category.Type == CategoryType.Expense && category.Name.Contains("aliment", StringComparison.OrdinalIgnoreCase);
    }

    private async Task<bool> HaveGoalsAsync(Guid workspaceId, IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
        await db.FinancialBudgetTargets.AnyAsync(t => t.WorkspaceId == workspaceId && t.CategoryId != null && ids.Contains(t.CategoryId.Value), ct)
        || await db.FinancialBudgetRuleChanges.AnyAsync(r => r.WorkspaceId == workspaceId && r.CategoryId != null && ids.Contains(r.CategoryId.Value), ct);

    /// <summary>Meta na principal ou numa subcategoria do destino: somada à meta trazida da origem, contaria o mesmo gasto duas vezes.</summary>
    private async Task<bool> RelativesHaveGoalsAsync(Guid workspaceId, Guid sourceId, Guid targetId, CancellationToken ct)
    {
        var relatives = await db.FinancialCategories.Where(c => c.WorkspaceId == workspaceId && c.Id != sourceId
                && (c.ParentCategoryId == targetId || db.FinancialCategories.Any(t => t.Id == targetId && t.ParentCategoryId == c.Id)))
            .Select(c => c.Id).ToListAsync(ct);
        return relatives.Count > 0 && await HaveGoalsAsync(workspaceId, relatives, ct);
    }

    /// <summary>Registros da origem que estão em fatura oficial fechada: neles a fusão troca só a categoria.</summary>
    private async Task<int> OfficialInvoiceRecordsAsync(Guid w, Guid sourceId, CancellationToken ct)
    {
        var official = db.FinancialCreditCardInvoices.Where(i => i.WorkspaceId == w && i.OfficialVersion > 0).Select(i => (Guid?)i.Id);
        return await db.FinancialCreditCardPurchases.CountAsync(p => p.WorkspaceId == w && p.CategoryId == sourceId
                && db.FinancialCreditCardInstallments.Any(i => i.WorkspaceId == w && i.PurchaseId == p.Id && official.Contains(i.InvoiceId)), ct)
            + await db.FinancialCreditCardImportedInstallments.CountAsync(i => i.WorkspaceId == w && i.CategoryId == sourceId && official.Contains(i.InvoiceId), ct)
            + await db.FinancialCreditCardInvoiceAdjustments.CountAsync(a => a.WorkspaceId == w && a.CategoryId == sourceId && official.Contains(a.InvoiceId), ct);
    }

    /// <summary>Vale só nesta transação: a trava da fatura oficial aceita a troca da categoria e nada mais (veja <c>OfficialInvoiceCategoryException</c>).</summary>
    private Task AllowCategoryChangeAsync(Guid workspaceId, CancellationToken ct) =>
        ExecuteAsync("SELECT set_config('saldo360.category_merge', {0}, true)", ct, workspaceId.ToString());

    /// <summary>A meta que deixa de valer sai por inteiro, com a linha guardada para o desfazer.</summary>
    private async Task SetGoalsAsideAsync(FinancialCategoryMerge merge, Guid categoryId, CancellationToken ct)
    {
        foreach (var slot in GoalSlots)
        {
            await ExecuteAsync($$"""
                WITH removed AS (DELETE FROM {{slot.Table}} t WHERE t.workspace_id = {0} AND t.category_id = {1} RETURNING t.id, to_jsonb(t) AS body)
                INSERT INTO financial_category_merge_items (id, workspace_id, merge_id, slot, record_id, removed_row) SELECT gen_random_uuid(), {0}, {2}, {3}, id, body FROM removed
                """, ct, merge.WorkspaceId, categoryId, merge.Id, slot.Key);
        }
    }

    /// <summary>Uma meta definida depois da fusão para o mesmo mês vence a guardada.</summary>
    private async Task RestoreGoalsAsync(Guid mergeId, CancellationToken ct)
    {
        await ExecuteAsync("""
            INSERT INTO financial_budget_targets SELECT r.* FROM financial_category_merge_items i, LATERAL jsonb_populate_record(NULL::financial_budget_targets, i.removed_row) r
            WHERE i.merge_id = {0} AND i.slot = {1} AND i.removed_row IS NOT NULL AND EXISTS (SELECT 1 FROM financial_budgets b WHERE b.id = r.budget_id)
              AND NOT EXISTS (SELECT 1 FROM financial_budget_targets x WHERE x.budget_id = r.budget_id AND x.category_id = r.category_id)
            """, ct, mergeId, BudgetTargetsSlot);
        await ExecuteAsync("""
            INSERT INTO financial_budget_rule_changes SELECT r.* FROM financial_category_merge_items i, LATERAL jsonb_populate_record(NULL::financial_budget_rule_changes, i.removed_row) r
            WHERE i.merge_id = {0} AND i.slot = {1} AND i.removed_row IS NOT NULL
              AND NOT EXISTS (SELECT 1 FROM financial_budget_rule_changes x WHERE x.workspace_id = r.workspace_id AND x.category_id = r.category_id AND x.scope = r.scope AND x.competence = r.competence)
            """, ct, mergeId, BudgetRulesSlot);
    }

    /// <summary>
    /// Totais por mês que a fusão não pode mudar: o consumo do orçamento (<see cref="BudgetFactReader"/>, a mesma leitura do Orçamento e da Visão Geral) por origem e situação, e as
    /// entradas, separando o que não é receita.
    /// </summary>
    private async Task<Dictionary<string, decimal>> MonthTotalsAsync(Guid w, DateTimeOffset now, CancellationToken ct)
    {
        var today = BusinessCalendar.Today(now);
        var starts = new DateOnly?[]
        {
            await db.FinancialTransactions.Where(t => t.WorkspaceId == w).MinAsync(t => (DateOnly?)t.TransactionDate, ct),
            await db.FinancialPlannedTransactions.Where(p => p.WorkspaceId == w).MinAsync(p => (DateOnly?)p.DueDate, ct),
            await db.FinancialCreditCardInvoices.Where(i => i.WorkspaceId == w).MinAsync(i => (DateOnly?)i.DueDate, ct),
            await db.FinancialDebtInstallments.Where(d => d.WorkspaceId == w).MinAsync(d => (DateOnly?)d.DueDate, ct),
        };
        var first = starts.Min() is { } earliest && earliest < today ? earliest : today;
        var through = today.AddMonths(25);
        var totals = new Dictionary<string, decimal>();
        void Add(string kind, DateOnly date, decimal amount)
        {
            var key = $"{date.ToString("yyyy-MM", CultureInfo.InvariantCulture)}|{kind}";
            totals[key] = totals.GetValueOrDefault(key) + amount;
        }

        foreach (var fact in await BudgetFactReader.ReadAsync(db, w, first, through, ct, today)) Add($"{fact.Origin}|{fact.State}", fact.Date, fact.Amount);

        var notRevenue = (await db.FinancialCategories.AsNoTracking()
            .Where(c => c.WorkspaceId == w && (c.ExcludedFromRevenue || db.FinancialCategories.Any(p => p.Id == c.ParentCategoryId && p.ExcludedFromRevenue)))
            .Select(c => c.Id).ToListAsync(ct)).ToHashSet();
        foreach (var t in await db.FinancialTransactions.AsNoTracking().Where(t => t.WorkspaceId == w && !t.IsCancelled && t.Type == CategoryType.Income)
                     .Select(t => new { t.TransactionDate, t.Amount, t.CategoryId }).ToListAsync(ct))
            Add($"income|{t.CategoryId is { } id && notRevenue.Contains(id)}", t.TransactionDate, t.Amount);
        foreach (var p in await db.FinancialPlannedTransactions.AsNoTracking().Where(p => p.WorkspaceId == w && !p.IsCancelled && p.Type == CategoryType.Income)
                     .Select(p => new { p.DueDate, p.Amount, p.CategoryId }).ToListAsync(ct))
            Add($"plannedIncome|{notRevenue.Contains(p.CategoryId)}", p.DueDate, p.Amount);
        return totals;
    }

    private static bool SameTotals(Dictionary<string, decimal> before, Dictionary<string, decimal> after) =>
        before.Count == after.Count && before.All(x => after.TryGetValue(x.Key, out var amount) && amount == x.Value);

    // Tabela e coluna vêm só da lista fixa acima; todo valor vai como parâmetro.
#pragma warning disable EF1002, EF1003
    private Task<int> ExecuteAsync(string sql, CancellationToken ct, params object[] parameters) => db.Database.ExecuteSqlRawAsync(sql, parameters, ct);

    private async Task<int> ScalarAsync(string sql, CancellationToken ct, params object[] parameters) => (await db.Database.SqlQueryRaw<int>(sql, parameters).ToListAsync(ct))[0];
#pragma warning restore EF1002, EF1003
}
