using System.Data;
using Microsoft.EntityFrameworkCore;
using Saldo360.Application.Calendar;
using Saldo360.Domain.Categories;
using Saldo360.Infrastructure.Recurrences;
using Saldo360.Infrastructure.Persistence;

namespace Saldo360.Infrastructure.Calendar;

internal sealed class FinancialCalendarBalanceRepository(Saldo360DbContext db)
    : IFinancialCalendarBalanceRepository
{
    public Task<FinancialCalendarBalanceSnapshot?> ReadAsync(
        Guid workspaceId,
        Guid? accountId,
        DateOnly through,
        DateOnly today,
        CancellationToken cancellationToken) =>
        ReadSnapshotAsync(workspaceId, accountId, null, through, today, includeAutoPlan: true, cancellationToken);

    public Task<FinancialCalendarBalanceSnapshot?> ReadMonthlyAsync(
        Guid workspaceId,
        Guid? accountId,
        DateOnly from,
        DateOnly through,
        DateOnly today,
        CancellationToken cancellationToken) =>
        ReadSnapshotAsync(workspaceId, accountId, from, through, today, includeAutoPlan: true, cancellationToken);

    /// <summary>Leitura da PJ para o planejamento do repasse: o mesmo saldo, SEM o repasse projetado (evita recursão e dupla contagem).</summary>
    public Task<FinancialCalendarBalanceSnapshot?> ReadWithoutAutoTransfersAsync(Guid workspaceId, Guid? accountId, DateOnly through, DateOnly today, CancellationToken cancellationToken) =>
        ReadSnapshotAsync(workspaceId, accountId, null, through, today, includeAutoPlan: false, cancellationToken);

    private async Task<FinancialCalendarBalanceSnapshot?> ReadSnapshotAsync(
        Guid workspaceId, Guid? accountId, DateOnly? periodFrom, DateOnly through, DateOnly today, bool includeAutoPlan, CancellationToken cancellationToken)
    {
        // A leitura do plano de repasse e o snapshot precisam pertencer à mesma visão. A chamada recursiva que calcula
        // o saldo da PJ sem o próprio repasse encontra a transação corrente e não abre nem encerra outra.
        var ownsTransaction = db.Database.CurrentTransaction is null;
        var transaction = ownsTransaction ? await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken) : null;
        using var forecastBoundary = ownsTransaction ? Saldo360.Infrastructure.MonthlyPlan.IncomeForecastSharing.For(db)?.BeginConsistencyBoundary() : null;
        try
        {
            if (ownsTransaction) await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY", cancellationToken);
            var autoPlan = includeAutoPlan ? await PjTransferProjection.PlanAsync(db, workspaceId, today, through, cancellationToken) : null;
            var snapshot = await ReadCoreAsync(workspaceId, accountId, periodFrom, through, today, autoPlan, cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return snapshot;
        }
        catch
        {
            if (transaction is not null) await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
        finally
        {
            if (transaction is not null) await transaction.DisposeAsync();
        }
    }

    private async Task<FinancialCalendarBalanceSnapshot?> ReadCoreAsync(
        Guid workspaceId,
        Guid? accountId,
        DateOnly? periodFrom,
        DateOnly through,
        DateOnly today,
        AutoTransferPlan? autoPlan,
        CancellationToken cancellationToken)
    {
        // Saldo inicial efetivo: o manual (quando informado) ou, sem ele, o derivado da referência bancária confiável (âncora). Nada é gravado na conta.
        var selectedAccounts =
            from account in db.FinancialAccounts.AsNoTracking()
            where account.WorkspaceId == workspaceId && (accountId == null || account.Id == accountId)
            join anchor in db.FinancialAccountBalanceAnchors.AsNoTracking().Where(a => a.IsCurrent && a.Reliability != Saldo360.Domain.Accounts.BalanceAnchorReliability.Unreliable
                && a.DerivedOpeningAmount != null && a.DerivedOpeningDate != null) on account.Id equals anchor.AccountId into anchors
            from anchor in anchors.DefaultIfEmpty()
            let manual = account.OpeningBalance != null && account.OpeningBalanceDate != null
            select new
            {
                account.WorkspaceId,
                account.Id,
                OpeningBalance = manual ? account.OpeningBalance : anchor.DerivedOpeningAmount,
                OpeningBalanceDate = manual ? account.OpeningBalanceDate : anchor.DerivedOpeningDate,
            };
        var accounts = await selectedAccounts
            .Select(account => new FinancialCalendarBalanceAccount(
                account.Id, account.OpeningBalance, account.OpeningBalanceDate))
            .ToListAsync(cancellationToken);
        if (accountId is not null && accounts.Count == 0)
        {
            return null;
        }
        // Os mesmos IDs das contas já materializadas nesta transação: sem reler as selecionadas para transferências previstas, repasses, dívidas, cartões e pendências.
        var selectedAccountIds = accounts.Select(account => account.Id).ToList();
        // Repasse PJ → PF (TransferPerspective.IsPfIncome): com UMA conta PF selecionada, o que ela recebe de contas PJ é receita da PF, não transferência recebida.
        // O saldo não muda (receita e transferência recebida somam igual); no consolidado as duas pontas estão no conjunto e o repasse segue neutro.
        var pfSelected = accountId is { } onlyAccount && await db.FinancialAccounts.AsNoTracking()
            .AnyAsync(a => a.WorkspaceId == workspaceId && a.Id == onlyAccount && a.Scope == Saldo360.Domain.Accounts.FinancialScope.PF, cancellationToken);
        var repasseSources = pfSelected
            ? await db.FinancialAccounts.AsNoTracking().Where(a => a.WorkspaceId == workspaceId && a.Scope == Saldo360.Domain.Accounts.FinancialScope.PJ).Select(a => a.Id).ToListAsync(cancellationToken)
            : [];

        var lastRealizedDate = through < today ? through : today;
        // Receita e despesa pela regra única dos indicadores (devolução bancária: entrada de caixa que reduz a despesa, nunca receita). O saldo não muda:
        // Receita − Despesa líquida = Entradas − Saídas.
        var transactionRows = await (
                from movement in Saldo360.Infrastructure.Transactions.FinancialTransactionKpi.Project(
                    from t in db.FinancialTransactions.AsNoTracking()
                    join account in selectedAccounts on new { t.WorkspaceId, Id = t.AccountId } equals new { account.WorkspaceId, account.Id }
                    where !t.IsCancelled && account.OpeningBalanceDate != null && t.TransactionDate >= account.OpeningBalanceDate.Value && t.TransactionDate <= lastRealizedDate
                    select t, db.FinancialCategories.AsNoTracking())
                group movement by movement.Date into daily
                select new
                {
                    Date = daily.Key,
                    Income = daily.Sum(item => item.Revenue),
                    Expense = daily.Sum(item => item.NetExpense),
                    NonRevenue = daily.Sum(item => item.NonRevenue),
                })
            .ToListAsync(cancellationToken);
        // Entrada que não é receita (resgate, crédito do cartão para Pix): soma no saldo como uma transferência recebida.
        var transactionTotals = transactionRows
            .Select(row => new FinancialCalendarDailyTotals(row.Date, row.Income, row.Expense, row.NonRevenue, 0m))
            .ToList();

        // Respect each account's own reference date, as T06.3 does. With different opening dates,
        // one side of an older transfer can already be included in its account's opening balance.
        var transfers = db.FinancialTransfers.AsNoTracking().Where(item => item.WorkspaceId == workspaceId
            && !item.IsCancelled && item.TransferDate <= lastRealizedDate);
        var incoming = from item in transfers
                       join account in selectedAccounts on new { item.WorkspaceId, Id = item.DestinationAccountId } equals new { account.WorkspaceId, account.Id }
                       where account.OpeningBalanceDate != null && item.TransferDate >= account.OpeningBalanceDate.Value
                       let repasse = repasseSources.Contains(item.SourceAccountId)
                       select new { Date = item.TransferDate, In = repasse ? 0m : item.Amount, Out = 0m, Repasse = repasse ? item.Amount : 0m };
        var outgoing = from item in transfers
                       join account in selectedAccounts on new { item.WorkspaceId, Id = item.SourceAccountId } equals new { account.WorkspaceId, account.Id }
                       where account.OpeningBalanceDate != null && item.TransferDate >= account.OpeningBalanceDate.Value
                       select new { Date = item.TransferDate, In = 0m, Out = item.Amount, Repasse = 0m };
        var transferRows = await incoming.Concat(outgoing).GroupBy(row => row.Date)
            .Select(daily => new { Date = daily.Key, In = daily.Sum(row => row.In), Out = daily.Sum(row => row.Out), Repasse = daily.Sum(row => row.Repasse) })
            .ToListAsync(cancellationToken);
        var transferTotals = transferRows.Select(row => new FinancialCalendarDailyTotals(row.Date, row.Repasse, 0m,
            accountId is null ? Math.Max(0m, row.In - row.Out) : row.In,
            accountId is null ? Math.Max(0m, row.Out - row.In) : row.Out)).ToList();

        var realized = transactionTotals
            .Concat(transferTotals)
            .GroupBy(row => row.Date)
            .Select(group => new FinancialCalendarDailyTotals(
                group.Key,
                group.Sum(row => row.Income),
                group.Sum(row => row.Expense),
                group.Sum(row => row.TransferIn),
                group.Sum(row => row.TransferOut)))
            .OrderBy(row => row.Date)
            .ToList();

        // Regra única de pendência (PlannedObligationQueries) + ocorrências virtuais de recorrência do mês corrente em diante.
        var pendingQuery = db.PendingPlanned(workspaceId).Where(item => item.DueDate <= through);
        if (accountId is { } pendingAccountId)
        {
            pendingQuery = pendingQuery.Where(item => item.AccountId == pendingAccountId);
        }

        var pendingRows = await pendingQuery
            .GroupBy(item => item.DueDate)
            .Select(daily => new
            {
                Date = daily.Key,
                Income = daily.Sum(item => item.Type == CategoryType.Income ? (item.ConfirmedAmount ?? item.Amount) : 0m),
                Expense = daily.Sum(item => item.Type == CategoryType.Expense ? (item.ConfirmedAmount ?? item.Amount) : 0m),
            })
            .OrderBy(row => row.Date)
            .ToListAsync(cancellationToken);
        var pending = pendingRows
            .Select(row => new FinancialCalendarDailyTotals(row.Date, row.Income, row.Expense, 0m, 0m))
            .ToList();
        var virtualPending = (await Saldo360.Infrastructure.Recurrences.FixedObligationReader.LoadVirtualPendingAsync(db, workspaceId,
                new DateOnly(today.Year, today.Month, 1), through, today, cancellationToken))
            .Where(o => accountId == null || o.AccountId == accountId).ToList();
        pending = pending.Concat(virtualPending.GroupBy(o => o.DueDate).Select(g => new FinancialCalendarDailyTotals(g.Key,
            g.Where(o => o.Type == CategoryType.Income).Sum(o => o.PlannedAmount), g.Where(o => o.Type == CategoryType.Expense).Sum(o => o.PlannedAmount), 0m, 0m))).ToList();

        // Receita PJ por horas (PROJ-01): estimativa parametrizada, só quando a configuração foi ATIVADA pelo usuário. Entra como entrada pendente na data do recebimento, na conta
        // de recebimento; a receita realizada da conta no mês a substitui (nunca as duas) e a reserva de tributos não é débito aqui.
        var forecast = await Saldo360.Infrastructure.MonthlyPlan.IncomeForecastLoader.LoadAsync(db, workspaceId, new DateOnly(today.Year, today.Month, 1), through, today, cancellationToken);
        var inferred = new List<FinancialCalendarDailyTotals>();
        if (forecast.Effective && (accountId == null || accountId == forecast.Settings!.AccountId))
        {
            var forecastRows = forecast.Occurrences.Where(o => o.ProjectsCash).GroupBy(o => o.PaymentDate)
                .Select(g => new FinancialCalendarDailyTotals(g.Key, g.Sum(o => o.CashAmount), 0m, 0m, 0m)).ToList();
            pending = pending.Concat(forecastRows).ToList();
            inferred.AddRange(forecastRows);
        }

        // DAS projetado (PROJ-06): o imposto do mês (percentual configurado × recebimento PJ do mês anterior) sai da conta PJ no vencimento do Simples Nacional.
        // Tributos pagos ou cadastrados no mês (DAS, INSS…) consomem a reserva; só o restante é projetado, no vencimento (ou hoje, se ele passou). Mês passado não projeta.
        var projectedTax = new List<FinancialCalendarDailyTotals>();
        if (forecast.Effective && forecast.TaxReservesByMonth is { } taxes && (accountId == null || accountId == forecast.Settings!.AccountId))
        {
            // Só o restante da reserva: tributos pagos ou cadastrados no mês já estão no saldo e saem da reserva (nunca o mesmo imposto duas vezes).
            projectedTax.AddRange(taxes.Keys.Where(month => forecast.TaxIsProjectedAsExpense(month, today))
                .Select(month => new FinancialCalendarDailyTotals(Saldo360.Application.MonthlyPlan.IncomeForecastView.ProjectedTaxDate(month, today), 0m, forecast.TaxRemainingFor(month), 0m, 0m))
                .Where(row => row.Date <= through));
            pending = pending.Concat(projectedTax).ToList();
        }

        // Transferências PREVISTAS (pendentes: não canceladas e ainda sem transferência realizada associada): saída na origem e entrada no destino. Numa conta, só a ponta dela; no
        // consolidado, o líquido por dia (as duas pontas dentro do conjunto se anulam). Associada, a previsão deixa de projetar: o realizado já conta a transferência uma única vez.
        var plannedTransfers = await (from item in db.FinancialPlannedTransfers.AsNoTracking()
                                      where item.WorkspaceId == workspaceId && !item.IsCancelled && item.RealizedTransferId == null && item.DueDate <= through
                                      select new { item.DueDate, item.SourceAccountId, item.DestinationAccountId, item.Amount }).ToListAsync(cancellationToken);
        var plannedTransferRows = plannedTransfers
            .Select(item => new
            {
                item.DueDate,
                In = selectedAccountIds.Contains(item.DestinationAccountId) && !repasseSources.Contains(item.SourceAccountId) ? item.Amount : 0m,
                Out = selectedAccountIds.Contains(item.SourceAccountId) ? item.Amount : 0m,
                Repasse = selectedAccountIds.Contains(item.DestinationAccountId) && repasseSources.Contains(item.SourceAccountId) ? item.Amount : 0m,
            })
            .GroupBy(item => item.DueDate)
            .Select(daily => new { Date = daily.Key, In = daily.Sum(item => item.In), Out = daily.Sum(item => item.Out), Repasse = daily.Sum(item => item.Repasse) })
            .Where(row => row.In != 0m || row.Out != 0m || row.Repasse != 0m)
            .Select(row => new FinancialCalendarDailyTotals(row.Date, row.Repasse, 0m, accountId is null ? Math.Max(0m, row.In - row.Out) : row.In, accountId is null ? Math.Max(0m, row.Out - row.In) : row.Out))
            .ToList();
        pending = pending.Concat(plannedTransferRows).ToList();
        var pjRepasse = plannedTransferRows.Where(row => row.Income != 0m).Select(row => new FinancialCalendarDailyTotals(row.Date, row.Income, 0m, 0m, 0m)).ToList();

        // Repasse PJ → PF PROJETADO (PROJ-06): saída na PJ e entrada na PF, só planejamento (nenhuma transferência real). Mesma regra das transferências previstas: numa conta, só a
        // ponta dela; no consolidado as duas pontas se anulam (neutro). Na conta PF sozinha é receita prevista; nunca é despesa.
        if (autoPlan is { Transfers.Count: > 0 })
        {
            // Na conta PF sozinha, o repasse projetado é receita prevista da PF (mesma regra do realizado).
            var autoIsIncome = pfSelected && repasseSources.Contains(autoPlan.PjAccountId);
            var autoRows = autoPlan.Transfers.GroupBy(item => item.Date)
                .Select(daily => new { Date = daily.Key, Amount = daily.Sum(item => item.Amount) })
                .Select(daily => new { daily.Date, In = selectedAccountIds.Contains(autoPlan.PfAccountId) ? daily.Amount : 0m, Out = selectedAccountIds.Contains(autoPlan.PjAccountId) ? daily.Amount : 0m })
                .Where(row => row.In != 0m || row.Out != 0m)
                .Select(row => autoIsIncome ? new FinancialCalendarDailyTotals(row.Date, row.In, 0m, 0m, row.Out) : new FinancialCalendarDailyTotals(row.Date, 0m, 0m, accountId is null ? Math.Max(0m, row.In - row.Out) : row.In, accountId is null ? Math.Max(0m, row.Out - row.In) : row.Out)).ToList();
            pending = pending.Concat(autoRows).ToList();
            inferred.AddRange(autoRows);
            if (autoIsIncome) pjRepasse.AddRange(autoRows.Select(row => new FinancialCalendarDailyTotals(row.Date, row.Income, 0m, 0m, 0m)));
        }

        var debtRows = await (from installment in db.FinancialDebtInstallments.AsNoTracking()
                              join debt in db.FinancialDebts.AsNoTracking() on new { installment.WorkspaceId, DebtId = installment.DebtId } equals new { debt.WorkspaceId, DebtId = debt.Id }
                              where installment.WorkspaceId == workspaceId && debt.Status != Saldo360.Domain.Debts.DebtStatus.Archived
                                  && installment.CancelledAt == null && installment.DueDate <= through
                                  && (accountId == null || debt.ResponsibleAccountId == accountId)
                              let paid = db.FinancialDebtPayments.Where(payment => payment.WorkspaceId == workspaceId && payment.InstallmentId == installment.Id && payment.CancelledAt == null).Sum(payment => (decimal?)payment.Amount) ?? 0m
                              let remaining = installment.ScheduledAmount - paid
                              where remaining > 0m
                              select new { installment.Id, installment.DueDate, debt.ResponsibleAccountId, remaining }).ToListAsync(cancellationToken);
        var debtPending = debtRows.GroupBy(row => row.DueDate).Select(group => new FinancialCalendarDailyTotals(group.Key, 0m, group.Sum(row => row.remaining), 0m, 0m)).ToList();
        var hasUnallocatedDebt = debtRows.Any(row => row.ResponsibleAccountId == null || !selectedAccountIds.Contains(row.ResponsibleAccountId.Value));
        // Parcela sem conta responsável não aparece no filtro por conta: é lida à parte para a cobertura ser sinalizada como incompleta, nunca atribuída a uma conta.
        var debtWithoutResponsible = await (from installment in db.FinancialDebtInstallments.AsNoTracking()
                                            join debt in db.FinancialDebts.AsNoTracking() on new { installment.WorkspaceId, DebtId = installment.DebtId } equals new { debt.WorkspaceId, DebtId = debt.Id }
                                            where installment.WorkspaceId == workspaceId && debt.Status != Saldo360.Domain.Debts.DebtStatus.Archived
                                                && installment.CancelledAt == null && installment.DueDate <= through && debt.ResponsibleAccountId == null
                                            let paid = db.FinancialDebtPayments.Where(payment => payment.WorkspaceId == workspaceId && payment.InstallmentId == installment.Id && payment.CancelledAt == null).Sum(payment => (decimal?)payment.Amount) ?? 0m
                                            where installment.ScheduledAmount - paid > 0m
                                            select installment.Id).AnyAsync(cancellationToken);

        // Obrigações dos cartões (T09.4): a mesma fonte do módulo de cartões. Fatura fechada pelo banco vale o total bancário; aberta e futura usam a
        // projeção (compras pendentes, parcelas devolvidas e estimadas); pagamentos reduzem uma única vez. Cada obrigação vai para a conta pagadora.
        var cardPending = new List<FinancialCalendarDailyTotals>();
        var cardCandidates = new List<PendingBankCandidate>();
        var allCardObligations = false;
        var cardWithoutPayer = false;
        var cardItems = await Saldo360.Infrastructure.CreditCards.CardProjectionRepository.ReadItemsAsync(db, workspaceId, today, cancellationToken);
        // PendingBank (PROJ-03): débito bancário pendente da Pluggy. Lido antes dos cartões porque um agendamento de pagamento de fatura substitui a estimativa dela.
        var pendingDebits = await PendingBankReader.LoadDebitsAsync(db, workspaceId, selectedAccountIds, through, cancellationToken);
        var scheduledBills = await ScheduledCardBillsAsync(workspaceId, cardItems, pendingDebits, cancellationToken);
        if (scheduledBills.Count > 0)
        {
            var scheduledDebits = scheduledBills.Values.Select(s => s.Debit.Id).ToHashSet();
            pendingDebits = pendingDebits.Where(d => !scheduledDebits.Contains(d.Id)).ToList();
        }
        for (var index = 0; index < cardItems.Count; index++)
        {
            var item = cardItems[index];
            if (scheduledBills.TryGetValue(index, out var scheduled))
            {
                // Fatura com pagamento agendado no banco (estimada, ou com total do banco e valor exato): sai o valor agendado, na data do banco, uma vez só (nem a estimativa nem o débito avulso).
                if (scheduled.Debit.Date <= through && item.PayerAccountId is { } schedulePayer && selectedAccountIds.Contains(schedulePayer))
                    cardPending.Add(new FinancialCalendarDailyTotals(scheduled.Debit.Date, 0m, scheduled.Debit.Amount, 0m, 0m));
                continue;
            }
            if (item.PayerAccountId is null && item.Remaining > 0m && (item.DueDate is null || item.DueDate <= through)) cardWithoutPayer = true;
            if (item.DueDate is { } candidateDue && item.PayerAccountId is { } candidatePayer && item.Remaining > 0m) cardCandidates.Add(new(Guid.Empty, candidatePayer, item.Remaining, candidateDue, "CardInvoice"));
            if (item.DueDate is { } itemDue && itemDue > through) continue;
            var allocated = item.PayerAccountId is { } payer && selectedAccountIds.Contains(payer);
            if (!allocated || (item.Kind == Saldo360.Application.CreditCards.Projection.ObligationKind.KnownImported && item.DueDate is null)) allCardObligations = true;
            if (allocated && item.DueDate is { } due && item.Remaining > 0m) cardPending.Add(new FinancialCalendarDailyTotals(due, 0m, item.Remaining, 0m, 0m));
        }

        // Coberto pela agenda = nada a somar; sem candidata = entra uma única vez; ambíguo = fica fora do saldo e é sinalizado.
        IReadOnlyList<PendingBankClassification> pendingBank = [];
        if (pendingDebits.Count > 0)
        {
            // Obrigações da agenda: recorrências/previsões fixas (leitor único) + previsões avulsas pendentes (mesma regra de pendência da agenda). Cada uma conta uma vez.
            var fixedObligations = await PendingBankReader.LoadCoverageObligationsAsync(db, workspaceId, selectedAccountIds, pendingDebits, through, today, cancellationToken);
            var otherCandidates = debtRows.Where(r => r.ResponsibleAccountId != null).Select(r => new PendingBankCandidate(r.Id, r.ResponsibleAccountId!.Value, r.remaining, r.DueDate, "DebtInstallment"))
                .Concat(plannedTransfers.Select(t => new PendingBankCandidate(Guid.Empty, t.SourceAccountId, t.Amount, t.DueDate, "PlannedTransfer")))
                .Concat(cardCandidates).ToList();
            pendingBank = PendingBankCoverage.Classify(pendingDebits, fixedObligations, otherCandidates);
            // Vencida com débito já no banco: não está atrasada; sai na data agendada, ou hoje se o pagamento está em processamento (valor da obrigação, contado uma vez).
            var obligationsById = fixedObligations.ToDictionary(o => o.StableId);
            var shifted = pending.ToList();
            foreach (var (obligationId, debit) in PendingBankCoverage.ScheduledOverdue(pendingBank, fixedObligations, today))
            {
                var obligation = obligationsById[obligationId];
                if (!selectedAccountIds.Contains(obligation.AccountId)) continue;
                var row = shifted.FindIndex(r => r.Date == obligation.DueDate && r.Expense >= obligation.PlannedAmount);
                if (row < 0) continue;
                shifted[row] = shifted[row] with { Expense = shifted[row].Expense - obligation.PlannedAmount };
                shifted.Add(new FinancialCalendarDailyTotals(debit.Date < today ? today : debit.Date, 0m, obligation.PlannedAmount, 0m, 0m));
            }
            pending = shifted;
            pending = pending.Concat(pendingBank.Where(c => c.State == PendingBankCoverageState.Uncovered).GroupBy(c => c.Debit.Date)
                .Select(g => new FinancialCalendarDailyTotals(g.Key, 0m, g.Sum(c => c.Debit.Amount), 0m, 0m))).ToList();
        }

        IReadOnlyList<FinancialCalendarDailyTotals> periodRealized = [];
        IReadOnlyList<FinancialCalendarDailyTotals> cardPayments = [];
        IReadOnlyList<Saldo360.Application.Budgets.FinancialBudgetExecutionSource> budgets = [];
        if (periodFrom is { } firstPeriodDate)
        {
            var periodRows = await (
                    from movement in Saldo360.Infrastructure.Transactions.FinancialTransactionKpi.Project(
                        from t in db.FinancialTransactions.AsNoTracking()
                        join account in selectedAccounts on new { t.WorkspaceId, Id = t.AccountId } equals new { account.WorkspaceId, account.Id }
                        where !t.IsCancelled && t.TransactionDate >= firstPeriodDate && t.TransactionDate <= through
                        select t, db.FinancialCategories.AsNoTracking())
                    group movement by movement.Date into daily
                    select new
                    {
                        Date = daily.Key,
                        Income = daily.Sum(item => item.Revenue),
                        Expense = daily.Sum(item => item.NetExpense),
                        CardPayments = daily.Sum(item => item.CardPayment),
                        NonRevenue = daily.Sum(item => item.NonRevenue),
                    })
                .OrderBy(row => row.Date)
                .ToListAsync(cancellationToken);
            periodRealized = periodRows
                .Select(row => new FinancialCalendarDailyTotals(row.Date, row.Income, row.Expense, row.NonRevenue, 0m))
                .ToList();
            if (repasseSources.Count > 0)
            {
                // Repasse PJ → PF realizado no período: receita da conta PF sozinha (mesma regra do saldo diário).
                var repasseRows = await db.FinancialTransfers.AsNoTracking()
                    .Where(t => t.WorkspaceId == workspaceId && !t.IsCancelled && t.DestinationAccountId == accountId && repasseSources.Contains(t.SourceAccountId)
                        && t.TransferDate >= firstPeriodDate && t.TransferDate <= through)
                    .GroupBy(t => t.TransferDate).Select(g => new { Date = g.Key, Amount = g.Sum(t => t.Amount) }).ToListAsync(cancellationToken);
                var realizedRepasse = repasseRows.Select(r => new FinancialCalendarDailyTotals(r.Date, r.Amount, 0m, 0m, 0m)).ToList();
                periodRealized = periodRealized.Concat(realizedRepasse).OrderBy(r => r.Date).ToList();
                pjRepasse.AddRange(realizedRepasse);
            }
            // Pagamento de fatura histórica (FAT-01, fora do corte de importação) é consumo: a fatura não entra no consumo do cartão, então não é descontado aqui.
            var historicalPayments = (await (
                    from payment in Saldo360.Infrastructure.CreditCards.CardHistoricalInvoices.Payments(db, workspaceId).AsNoTracking()
                    join t in db.FinancialTransactions.AsNoTracking() on payment.TransactionId equals t.Id
                    join account in selectedAccounts on new { t.WorkspaceId, Id = t.AccountId } equals new { account.WorkspaceId, account.Id }
                    where !t.IsCancelled && t.Origin == Saldo360.Domain.Transactions.FinancialTransactionOrigin.CreditCardInvoicePayment
                        && t.TransactionDate >= firstPeriodDate && t.TransactionDate <= through
                    group payment.Amount by t.TransactionDate into g
                    select new { Date = g.Key, Amount = g.Sum() })
                .ToListAsync(cancellationToken)).ToDictionary(x => x.Date, x => x.Amount);
            cardPayments = periodRows.Select(row => new FinancialCalendarDailyTotals(row.Date, 0m,
                Math.Max(0m, row.CardPayments - historicalPayments.GetValueOrDefault(row.Date)), 0m, 0m)).ToList();
            budgets = await Saldo360.Infrastructure.Budgets.FinancialBudgetExecutionRepository.ReadRangeAsync(
                db, workspaceId, firstPeriodDate, through.AddDays(1), null, cancellationToken, today);
        }

        return new FinancialCalendarBalanceSnapshot(accounts, realized, pending, periodRealized, cardPending, allCardObligations, debtPending, hasUnallocatedDebt, cardPayments, budgets, pendingBank, inferred, cardWithoutPayer, debtWithoutResponsible)
        { PjRepasse = pjRepasse, ProjectedTax = projectedTax };
    }

    /// <summary>Faturas cujo pagamento já está agendado no banco, pela evidência de <see cref="CardBillScheduleMatcher"/>. Chave = posição do item.</summary>
    private async Task<IReadOnlyDictionary<int, CardBillSchedule>> ScheduledCardBillsAsync(
        Guid workspaceId, IReadOnlyList<Saldo360.Application.CreditCards.Projection.CardObligationItem> items, IReadOnlyList<PendingBankDebit> debits, CancellationToken cancellationToken)
    {
        var invoices = items.Select((item, index) => (item, index))
            .Where(x => x.item.Kind == Saldo360.Application.CreditCards.Projection.ObligationKind.Invoice
                && x.item.Basis is not null
                && x.item.PayerAccountId is not null && x.item.DueDate is not null && x.item.Remaining > 0m)
            .Select(x => new CardBillInvoice(x.index, x.item.CardId, x.item.PayerAccountId!.Value, x.item.DueDate!.Value, x.item.Remaining,
                x.item.Basis == Saldo360.Application.CreditCards.Projection.ObligationBasis.BankTotal)).ToList();
        if (debits.Count == 0 || invoices.Count == 0) return new Dictionary<int, CardBillSchedule>();
        var cardIds = invoices.Select(i => i.CardId).Distinct().ToList();
        var accountIds = invoices.Select(i => i.PayerAccountId).Distinct().ToList();
        var history = (await (from posting in db.PluggyPostings.AsNoTracking()
                              join payment in db.FinancialCreditCardInvoicePayments.AsNoTracking() on posting.CreditCardInvoicePaymentId equals payment.Id
                              join invoice in db.FinancialCreditCardInvoices.AsNoTracking() on payment.InvoiceId equals invoice.Id
                              join imported in db.PluggyImportedTransactions.AsNoTracking() on posting.ImportedTransactionId equals imported.Id
                              where posting.WorkspaceId == workspaceId && payment.WorkspaceId == workspaceId && invoice.WorkspaceId == workspaceId && imported.WorkspaceId == workspaceId
                                  && payment.CancelledAt == null && cardIds.Contains(invoice.CreditCardId) && accountIds.Contains(payment.FinancialAccountId)
                              select new { invoice.CreditCardId, payment.FinancialAccountId, Description = imported.Description ?? imported.DescriptionRaw })
                          .Distinct().ToListAsync(cancellationToken))
            .Where(h => !string.IsNullOrWhiteSpace(h.Description)).Select(h => new CardBillPaymentHistory(h.CreditCardId, h.FinancialAccountId, h.Description!)).ToList();
        return CardBillScheduleMatcher.Match(debits, invoices, history).ToDictionary(s => s.Invoice.Index);
    }
}
