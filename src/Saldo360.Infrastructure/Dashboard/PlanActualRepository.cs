using Microsoft.EntityFrameworkCore;
using Saldo360.Application.Budgets;
using Saldo360.Application.Dashboard.PlanActual;
using Saldo360.Domain.Budgets;
using Saldo360.Domain.Categories;
using Saldo360.Domain.Pluggy;
using Saldo360.Infrastructure.Persistence;

namespace Saldo360.Infrastructure.Dashboard;

/// <summary>
/// Fatos próprios do Dashboard Planejado × Projetado × Realizado (T10.1): previsões do período, movimentações PENDING da Pluggy, metas de cartões,
/// contagem de revisões e conexões por escopo. Somente leitura, restrito ao orçamento. Saldos, obrigações de cartão e conciliação vêm dos serviços existentes.
/// </summary>
internal sealed class PlanActualRepository(Saldo360DbContext db) : IPlanActualRepository
{
    public async Task<IReadOnlyList<Saldo360.Application.Recurrences.FixedObligation>> LoadFixedObligationsAsync(Guid workspaceId, DateOnly from, DateOnly through, DateOnly today, CancellationToken ct) =>
        await Saldo360.Infrastructure.Recurrences.FixedObligationReader.LoadAsync(db, workspaceId, from, through, today, ct);

    /// <summary>
    /// A base de planejado/projetado de uma competência: previsões do período, movimentações PENDING da Pluggy e metas agregadas. É a mesma para o painel e para a
    /// visão de seis meses (T10.2), de modo que ambos usem as mesmas regras.
    /// </summary>
    public async Task<PlanBasisFacts> LoadBasisAsync(Guid workspaceId, DateOnly month, IReadOnlyList<Guid>? scopeAccountIds, CancellationToken ct)
    {
        var start = month; var end = month.AddMonths(1).AddDays(-1);
        var scope = scopeAccountIds?.ToList();

        // Planejado original: as previsões do período, ao valor previsto (a realização não altera o valor previsto). As que foram substituídas por uma fatura
        // oficial ou por uma parcela de dívida saem: a obrigação oficial já está nos cartões e nas dívidas.
        var planned = db.FinancialPlannedTransactions.AsNoTracking()
            .Where(p => p.WorkspaceId == workspaceId && !p.IsCancelled && p.DueDate >= start && p.DueDate <= end && (scope == null || scope.Contains(p.AccountId))
                && !db.FinancialPlannedInvoiceReconciliations.Any(r => r.WorkspaceId == p.WorkspaceId && r.PlannedTransactionId == p.Id && r.RemovedAt == null)
                && !db.FinancialDebtInstallmentReconciliations.Any(r => r.WorkspaceId == p.WorkspaceId && r.PlannedTransactionId == p.Id && r.RemovedAt == null));
        var plannedRows = await planned.GroupBy(p => p.Type).Select(g => new { Type = g.Key, Total = g.Sum(p => p.Amount), Count = g.Count() }).ToListAsync(ct);
        // Ocorrências virtuais de recorrência entram no planejado ao valor previsto (a exceção de competência já substituiu a recorrência; pagas ou não, o previsto é o original).
        var virtualPlan = (await Saldo360.Infrastructure.Recurrences.FixedObligationReader.LoadAsync(db, workspaceId, start, end, start, ct))
            .Where(o => o.IsVirtual && (scope == null || scope.Contains(o.AccountId))).ToList();
        plannedRows = plannedRows.Concat(virtualPlan.GroupBy(o => o.Type).Select(g => new { Type = g.Key, Total = g.Sum(o => o.PlannedAmount), Count = g.Count() })).GroupBy(r => r.Type)
            .Select(g => new { Type = g.Key, Total = g.Sum(r => r.Total), Count = g.Sum(r => r.Count) }).ToList();
        var income = plannedRows.FirstOrDefault(r => r.Type == CategoryType.Income); var expense = plannedRows.FirstOrDefault(r => r.Type == CategoryType.Expense);

        // T12.1: as metas efetivas do mês (meta de todos os cartões e total de despesas) vêm do resolvedor ÚNICO — exceção da competência, padrão vigente ou registro mensal histórico —, o mesmo
        // que alimenta a página Orçamento, a Visão Geral e a projeção. Nada é gravado por esta leitura.
        var effective = EffectiveBudgetResolver.Resolve(workspaceId, await Saldo360.Infrastructure.Budgets.BudgetLayerReader.ReadAsync(db, workspaceId, start, start.AddMonths(1), ct), start);
        var cardTarget = effective.CardTarget; var totalExpenses = effective.TotalExpenses;
        return new(new(income?.Total ?? 0m, income?.Count ?? 0, expense?.Total ?? 0m, expense?.Count ?? 0), cardTarget, totalExpenses);
    }

    public async Task<PlanActualFacts> LoadAsync(Guid workspaceId, DateOnly month, IReadOnlyList<Guid>? scopeAccountIds, CancellationToken ct)
    {
        var start = month; var end = month.AddMonths(1).AddDays(-1);
        var startUtc = new DateTimeOffset(start.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero); var endUtc = startUtc.AddMonths(1);
        var basis = await LoadBasisAsync(workspaceId, month, scopeAccountIds, ct);

        // Revisões: o mesmo critério da conciliação de saldo (T09.5) — pendente de decisão, ou ignorada sem outro registro ativo do mesmo valor.
        var reviewRows = await (from p in db.PluggyPostings.AsNoTracking()
                            join t in db.PluggyImportedTransactions.AsNoTracking() on p.ImportedTransactionId equals t.Id
                            join l in db.PluggyAccountLinks.AsNoTracking() on p.AccountLinkId equals l.Id
                            where p.WorkspaceId == workspaceId && t.Status == PluggyTransactionStatus.Posted
                               && (p.State == PluggyPostingState.NeedsReview || (p.State == PluggyPostingState.Ignored && p.Reason != "BeforeImportFrom"))
                            select new { t.Id, l.Kind, l.FinancialAccountId, l.CreditCardId, t.Date, Ignored = p.State == PluggyPostingState.Ignored }).ToListAsync(ct);
        var replaced = reviewRows.Any(r => r.Ignored) ? await Accounts.ReplacedIgnoredMovementReader.LoadAsync(db, workspaceId, ct) : new HashSet<Guid>();
        var review = reviewRows.Where(r => !replaced.Contains(r.Id)).ToList();
        var cardPayers = await db.FinancialCreditCards.AsNoTracking().Where(c => c.WorkspaceId == workspaceId && c.DefaultPaymentAccountId != null)
            .ToDictionaryAsync(c => c.Id, c => c.DefaultPaymentAccountId!.Value, ct);
        bool InMonth(DateTimeOffset? date) => date is { } d && d >= startUtc && d < endUtc;
        var bankReview = review.Where(r => r.Kind == PluggyLinkedAccountKind.Bank && r.FinancialAccountId != null).ToList();
        var bankByAccount = bankReview.Where(r => InMonth(r.Date)).GroupBy(r => r.FinancialAccountId!.Value).ToList();
        var cardsByPayer = review.Where(r => r.Kind == PluggyLinkedAccountKind.Card && r.CreditCardId != null && cardPayers.ContainsKey(r.CreditCardId.Value))
            .GroupBy(r => cardPayers[r.CreditCardId!.Value]).ToList();
        var reviewFacts = new ReviewFacts(
            bankByAccount.ToDictionary(g => g.Key, g => g.Count()), cardsByPayer.ToDictionary(g => g.Key, g => g.Count()),
            bankByAccount.ToDictionary(g => g.Key, g => g.Count(r => r.Ignored)), cardsByPayer.ToDictionary(g => g.Key, g => g.Count(r => r.Ignored)));

        var links = await db.PluggyAccountLinks.AsNoTracking().Where(l => l.WorkspaceId == workspaceId).Select(l => new { l.ConnectionId, l.FinancialAccountId, l.CreditCardId }).ToListAsync(ct);
        var connections = links.Select(l => new ConnectionLink(l.ConnectionId, l.FinancialAccountId, l.CreditCardId is { } card && cardPayers.TryGetValue(card, out var payer) ? payer : null)).ToList();

        // Contas inativas só aparecem para escolha quando têm movimentação na competência (histórico aplicável).
        var activeIds = await db.FinancialTransactions.AsNoTracking().Where(t => t.WorkspaceId == workspaceId && !t.IsCancelled && t.TransactionDate >= start && t.TransactionDate <= end)
            .Select(t => t.AccountId).Distinct().ToListAsync(ct);
        var transferIds = await db.FinancialTransfers.AsNoTracking().Where(t => t.WorkspaceId == workspaceId && !t.IsCancelled && t.TransferDate >= start && t.TransferDate <= end)
            .Select(t => t.SourceAccountId).Concat(db.FinancialTransfers.AsNoTracking().Where(t => t.WorkspaceId == workspaceId && !t.IsCancelled && t.TransferDate >= start && t.TransferDate <= end).Select(t => t.DestinationAccountId))
            .Distinct().ToListAsync(ct);

        return new(basis.Planned, basis.CardBudgetTarget, basis.AggregateTotalExpenses,
            reviewFacts, connections, activeIds.Concat(transferIds).ToHashSet());
    }

    public async Task<DataFingerprint> FingerprintAsync(Guid workspaceId, CancellationToken ct)
    {
        var transactions = db.FinancialTransactions.AsNoTracking().Where(t => t.WorkspaceId == workspaceId && !t.IsCancelled);
        var plannedItems = db.FinancialPlannedTransactions.AsNoTracking().Where(p => p.WorkspaceId == workspaceId && !p.IsCancelled);
        return new(await transactions.LongCountAsync(ct), await transactions.SumAsync(t => (decimal?)t.Amount, ct) ?? 0m,
            await plannedItems.LongCountAsync(ct), await plannedItems.SumAsync(p => (decimal?)p.Amount, ct) ?? 0m,
            await db.PluggyImportedTransactions.AsNoTracking().LongCountAsync(t => t.WorkspaceId == workspaceId, ct),
            await db.FinancialCreditCardPurchases.AsNoTracking().LongCountAsync(p => p.WorkspaceId == workspaceId, ct),
            await db.FinancialAccountBalanceAnchors.AsNoTracking().LongCountAsync(a => a.WorkspaceId == workspaceId, ct),
            await db.PluggySyncRuns.AsNoTracking().Where(r => r.WorkspaceId == workspaceId).MaxAsync(r => (DateTimeOffset?)r.FinishedAt, ct),
            await db.FinancialPlanLines.AsNoTracking().LongCountAsync(l => l.WorkspaceId == workspaceId, ct),
            await db.FinancialPlanLines.AsNoTracking().Where(l => l.WorkspaceId == workspaceId && !l.IsArchived).SumAsync(l => (decimal?)l.Amount, ct) ?? 0m,
            await db.FinancialPlanLines.AsNoTracking().Where(l => l.WorkspaceId == workspaceId).MaxAsync(l => (DateTimeOffset?)l.UpdatedAt, ct));
    }

    /// <summary>
    /// Os mesmos lançamentos e a mesma regra do realizado da Agenda (<see cref="Saldo360.Infrastructure.Transactions.FinancialTransactionKpi"/> sobre os lançamentos efetivos do
    /// período), um por linha. O pagamento de fatura histórica (FAT-01) é lido como no saldo: a parte paga a uma fatura anterior ao corte de importação conta como despesa da conta.
    /// </summary>
    public async Task<IReadOnlyList<RealizedMovementFact>> LoadRealizedMovementsAsync(Guid workspaceId, DateOnly from, DateOnly through, IReadOnlyList<Guid>? scopeAccountIds, CancellationToken ct)
    {
        var scope = scopeAccountIds?.ToList();
        var transactions = db.FinancialTransactions.AsNoTracking()
            .Where(t => t.WorkspaceId == workspaceId && !t.IsCancelled && t.TransactionDate >= from && t.TransactionDate <= through && (scope == null || scope.Contains(t.AccountId)));
        var rows = await Saldo360.Infrastructure.Transactions.FinancialTransactionKpi.Project(transactions, db.FinancialCategories.AsNoTracking()).ToListAsync(ct);
        var details = await transactions.Select(t => new { t.Id, t.Description, t.AccountId, t.CategoryId }).ToDictionaryAsync(t => t.Id, ct);
        var accounts = await db.FinancialAccounts.AsNoTracking().Where(a => a.WorkspaceId == workspaceId).ToDictionaryAsync(a => a.Id, a => a.Name, ct);
        var categories = await db.FinancialCategories.AsNoTracking().Where(c => transactions.Any(t => t.CategoryId == c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var historical = await (
                from payment in Saldo360.Infrastructure.CreditCards.CardHistoricalInvoices.Payments(db, workspaceId).AsNoTracking()
                join t in transactions on payment.TransactionId equals t.Id
                where t.Origin == Saldo360.Domain.Transactions.FinancialTransactionOrigin.CreditCardInvoicePayment
                group payment.Amount by payment.TransactionId into g
                select new { TransactionId = g.Key, Amount = g.Sum() })
            .ToDictionaryAsync(x => x.TransactionId, x => x.Amount, ct);
        return rows.Select(row =>
        {
            var detail = details[row.TransactionId];
            return new RealizedMovementFact(row.TransactionId, row.Date, detail.Description, accounts.GetValueOrDefault(detail.AccountId),
                detail.CategoryId is { } category ? categories.GetValueOrDefault(category) : null, row.Revenue, row.NetExpense, row.Refund, row.CardPayment,
                historical.GetValueOrDefault(row.TransactionId), row.NonRevenue, detail.AccountId);
        }).ToList();
    }

}
