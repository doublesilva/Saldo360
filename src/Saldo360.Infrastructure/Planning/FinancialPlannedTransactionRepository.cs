using Microsoft.EntityFrameworkCore;
using Npgsql;
using Saldo360.Application.Planning;
using Saldo360.Application.Transactions;
using Saldo360.Domain.Categories;
using Saldo360.Domain.Planning;
using Saldo360.Domain.Recurrences;
using Saldo360.Domain.Transactions;
using Saldo360.Infrastructure.Calendar;
using Saldo360.Infrastructure.Persistence;
using Saldo360.Infrastructure.Persistence.Configurations;

namespace Saldo360.Infrastructure.Planning;

internal sealed class FinancialPlannedTransactionRepository(Saldo360DbContext db) : IFinancialPlannedTransactionRepository
{
    private readonly Saldo360DbContext db = db;

    public async Task AddAsync(FinancialPlannedTransaction planned, CancellationToken cancellationToken)
    {
        db.FinancialPlannedTransactions.Add(planned);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<FinancialPlannedTransactionDto?> GetAsync(Guid workspaceId, Guid plannedId, DateOnly today, CancellationToken cancellationToken)
    {
        var items = await Project(db.FinancialPlannedTransactions.Where(p => p.WorkspaceId == workspaceId && p.Id == plannedId), today).ToListAsync(cancellationToken);
        return (await WithBankScheduleAsync(workspaceId, items, today, cancellationToken)).SingleOrDefault();
    }

    public async Task<PlannedTransactionPage> ListAsync(Guid workspaceId, PlannedTransactionFilter filter, DateOnly today, CancellationToken cancellationToken)
    {
        var query = db.FinancialPlannedTransactions.Where(p => p.WorkspaceId == workspaceId);

        // Situação derivada: pendentes sempre; realizadas (lançamento ativo vinculado ou débito bancário vinculado) e canceladas só se pedidas.
        var includeRealized = filter.IncludeRealized;
        var includeCancelled = filter.IncludeCancelled;
        query = query.Where(p => p.IsCancelled
            ? includeCancelled
            : includeRealized || (!db.FinancialTransactions.Any(t =>
                    t.WorkspaceId == p.WorkspaceId && t.PlannedTransactionId == p.Id && !t.IsCancelled)
                && !db.FinancialObligationSettlements.Any(s => s.WorkspaceId == p.WorkspaceId && s.PlannedTransactionId == p.Id && s.RemovedAt == null)));

        if (filter.From is { } from)
        {
            query = query.Where(p => p.DueDate >= from);
        }

        if (filter.To is { } to)
        {
            query = query.Where(p => p.DueDate <= to);
        }

        if (filter.AccountId is { } accountId)
        {
            query = query.Where(p => p.AccountId == accountId);
        }

        if (filter.CategoryId is { } categoryId)
        {
            // Categoria principal inclui as subcategorias; subcategoria traz só as dela.
            query = query.Where(p => p.CategoryId == categoryId
                || db.FinancialCategories.Any(c => c.WorkspaceId == workspaceId && c.Id == p.CategoryId && c.ParentCategoryId == categoryId));
        }

        if (filter.Nature is { } nature)
        {
            query = query.Where(p => p.Nature == nature);
        }

        if (filter.Type is { } type)
        {
            query = query.Where(p => p.Type == type);
        }

        var total = await query.CountAsync(cancellationToken);
        var items = await Project(query, today)
            .Skip((filter.Page - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .ToListAsync(cancellationToken);
        return new PlannedTransactionPage(await WithBankScheduleAsync(workspaceId, items, today, cancellationToken), filter.Page, filter.PageSize, total);
    }

    /// <summary>Despesa vencida com débito já no banco deixa de ser vencida, pelo mesmo leitor da Agenda. Só consulta o banco quando há vencida na página.</summary>
    private async Task<List<FinancialPlannedTransactionDto>> WithBankScheduleAsync(Guid workspaceId, List<FinancialPlannedTransactionDto> items, DateOnly today, CancellationToken cancellationToken)
    {
        if (!items.Any(i => i.Situation == PlannedTransactionSituation.Overdue && i.Type == CategoryType.Expense)) return items;
        var scheduled = await PendingBankReader.ScheduledOverdueAsync(db, workspaceId, null, today, today, cancellationToken);
        return items.Select(i => i.Situation == PlannedTransactionSituation.Overdue && i.Type == CategoryType.Expense && scheduled.TryGetValue(i.Id, out var debit)
            ? i with { Situation = PlannedTransactionSituation.BankScheduled, BankScheduledDate = debit.Date } : i).ToList();
    }

    public async Task<T> RunLockedAsync<T>(
        Guid workspaceId, Guid plannedId, Func<IPlannedTransactionLock?, Task<T>> work, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            // Bloqueia a linha da previsão até o fim da transação. Realizar, editar e cancelar a previsão e cancelar
            // o lançamento vinculado passam todos por aqui, então ficam em fila. Em READ COMMITTED, as leituras
            // seguintes (feitas depois de obter o bloqueio) já enxergam o que a operação anterior gravou.
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM financial_planned_transactions WHERE id = {plannedId} AND workspace_id = {workspaceId} FOR UPDATE",
                cancellationToken);

            var planned = await db.FinancialPlannedTransactions
                .SingleOrDefaultAsync(p => p.Id == plannedId && p.WorkspaceId == workspaceId, cancellationToken);
            Lock? locked = null;
            if (planned is not null)
            {
                var active = await db.FinancialTransactions.SingleOrDefaultAsync(
                    t => t.WorkspaceId == workspaceId && t.PlannedTransactionId == plannedId && !t.IsCancelled, cancellationToken);
                var settlement = await SettledBy(workspaceId, plannedId).FirstOrDefaultAsync(cancellationToken);
                locked = new Lock(this, planned, active, settlement);
            }

            var result = await work(locked);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: FinancialTransactionConfiguration.ActiveRealizationIndex,
        })
        {
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            throw new RealizationConflictException(exception);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: "ux_obligation_settlement_transaction" or "ux_obligation_settlement_planned",
        })
        {
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            throw new BankSettlementConflictException(exception);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            throw;
        }
    }

    public Task<AccountState?> GetAccountStateAsync(Guid workspaceId, Guid accountId, CancellationToken cancellationToken) =>
        db.FinancialAccounts
            .Where(a => a.WorkspaceId == workspaceId && a.Id == accountId)
            .Select(a => new AccountState(a.IsActive))
            .SingleOrDefaultAsync(cancellationToken);

    public Task<CategoryState?> GetCategoryStateAsync(Guid workspaceId, Guid categoryId, CancellationToken cancellationToken) =>
        db.FinancialCategories
            .Where(c => c.WorkspaceId == workspaceId && c.Id == categoryId)
            .Select(c => new CategoryState(c.Type, c.IsActive && (c.ParentCategoryId == null
                || db.FinancialCategories.Any(p => p.Id == c.ParentCategoryId && p.IsActive))))
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<PlannedSettlementCandidateDto>> ListSettlementCandidatesAsync(Guid workspaceId, Guid plannedId, CancellationToken cancellationToken)
    {
        var planned = await db.FinancialPlannedTransactions.AsNoTracking().SingleOrDefaultAsync(p => p.WorkspaceId == workspaceId && p.Id == plannedId, cancellationToken);
        if (planned is null) return [];
        var expected = planned.EffectiveAmount;
        var rows = await Candidates(planned).ToListAsync(cancellationToken);
        return rows.OrderBy(c => Math.Abs(c.Amount - expected)).ThenBy(c => Math.Abs(c.TransactionDate.DayNumber - planned.DueDate.DayNumber)).ToList();
    }

    /// <summary>Movimentação importada do banco que quita a previsão por vínculo ativo (automático ou manual), ainda não cancelada.</summary>
    private IQueryable<PlannedRealizationDto> SettledBy(Guid workspaceId, Guid plannedId) =>
        from s in db.FinancialObligationSettlements.AsNoTracking()
        join t in db.FinancialTransactions.AsNoTracking() on new { s.WorkspaceId, Id = s.FinancialTransactionId } equals new { t.WorkspaceId, t.Id }
        where s.WorkspaceId == workspaceId && s.PlannedTransactionId == plannedId && s.RemovedAt == null && !t.IsCancelled
        orderby s.CreatedAt
        select new PlannedRealizationDto(t.Id, t.Amount, t.TransactionDate, true);

    /// <summary>
    /// Candidatas a quitar a previsão: importadas do banco, ativas, sem previsão nem vínculo, mesma conta e tipo, na janela do vencimento e com valor
    /// a até <see cref="PlannedSettlementCandidateRule.AmountTolerance"/> do previsto (confirmado, se houver).
    /// </summary>
    private IQueryable<PlannedSettlementCandidateDto> Candidates(FinancialPlannedTransaction planned, Guid? onlyTransactionId = null)
    {
        var expected = planned.EffectiveAmount;
        var tolerance = expected * PlannedSettlementCandidateRule.AmountTolerance;
        var (from, through) = (planned.DueDate.AddDays(-PlannedSettlementCandidateRule.DaysBefore), planned.DueDate.AddDays(PlannedSettlementCandidateRule.DaysAfter));
        var linked = db.FinancialObligationSettlements.Where(s => s.WorkspaceId == planned.WorkspaceId && s.RemovedAt == null).Select(s => s.FinancialTransactionId);
        return db.FinancialTransactions.AsNoTracking()
            .Where(t => (onlyTransactionId == null || t.Id == onlyTransactionId) && t.WorkspaceId == planned.WorkspaceId && t.AccountId == planned.AccountId && t.Type == planned.Type && !t.IsCancelled
                && t.Origin == FinancialTransactionOrigin.PluggyImport && t.PlannedTransactionId == null && !linked.Contains(t.Id)
                && t.TransactionDate >= from && t.TransactionDate <= through && t.Amount >= expected - tolerance && t.Amount <= expected + tolerance)
            .Select(t => new PlannedSettlementCandidateDto(t.Id, t.TransactionDate, t.Description, t.Amount));
    }

    // Conta e categoria pela mesma família (as FKs garantem que existem) e o lançamento efetivo ATIVO, se houver
    // (o índice único garante no máximo um, então a junção não duplica linhas). Ordena antes de projetar: data
    // prevista crescente e Id crescente, estável entre páginas.
    private IQueryable<FinancialPlannedTransactionDto> Project(IQueryable<FinancialPlannedTransaction> planned, DateOnly today) =>
        from p in planned.AsNoTracking()
        join a in db.FinancialAccounts on new { p.WorkspaceId, Id = p.AccountId } equals new { a.WorkspaceId, a.Id }
        join c in db.FinancialCategories on new { p.WorkspaceId, Id = p.CategoryId } equals new { c.WorkspaceId, c.Id }
        join r in db.FinancialTransactions.Where(t => !t.IsCancelled)
            on new { p.WorkspaceId, Id = (Guid?)p.Id } equals new { r.WorkspaceId, Id = r.PlannedTransactionId } into realizations
        from r in realizations.DefaultIfEmpty()
        // Quitação por débito bancário vinculado (conciliação de obrigação): a previsão está paga sem lançamento próprio.
        let settled = (from s in db.FinancialObligationSettlements
                       join t in db.FinancialTransactions on new { s.WorkspaceId, Id = s.FinancialTransactionId } equals new { t.WorkspaceId, t.Id }
                       where s.WorkspaceId == p.WorkspaceId && s.PlannedTransactionId == p.Id && s.RemovedAt == null && !t.IsCancelled
                       orderby s.CreatedAt
                       select new { t.Id, t.Amount, t.TransactionDate }).FirstOrDefault()
        orderby p.DueDate, p.Id
        select new FinancialPlannedTransactionDto(
            p.Id,
            p.Type,
            p.Amount,
            p.DueDate,
            p.Description,
            new TransactionReferenceDto(a.Id, a.Name, a.IsActive),
            new TransactionReferenceDto(c.Id, c.Name, c.IsActive, db.FinancialCategories.Where(p => p.Id == c.ParentCategoryId).Select(p => p.Name).FirstOrDefault()),
            p.IsCancelled
                ? PlannedTransactionStatus.Cancelled
                : r != null || settled != null ? PlannedTransactionStatus.Realized : PlannedTransactionStatus.Pending,
            r != null ? new PlannedRealizationDto(r.Id, r.Amount, r.TransactionDate, false)
                : settled != null ? new PlannedRealizationDto(settled.Id, settled.Amount, settled.TransactionDate, true) : null,
            p.IsCancelled,
            p.Currency,
            p.CreatedAt,
            p.UpdatedAt,
            p.CancelledAt,
            p.Nature,
            p.ConfirmedAmount ?? p.Amount,
            // Mesmos motivos que tiram uma previsão das pendentes na Agenda e no saldo projetado (PendingPlanned).
            p.IsCancelled ? PlannedTransactionSituation.Cancelled
                : r != null || settled != null ? PlannedTransactionSituation.Realized
                : db.FinancialPlannedInvoiceReconciliations.Any(x => x.WorkspaceId == p.WorkspaceId && x.PlannedTransactionId == p.Id && x.RemovedAt == null) ? PlannedTransactionSituation.ReplacedByInvoice
                : db.FinancialDebtInstallmentReconciliations.Any(x => x.WorkspaceId == p.WorkspaceId && x.PlannedTransactionId == p.Id && x.RemovedAt == null) ? PlannedTransactionSituation.ReplacedByDebt
                : p.NeedsHistoricalReview ? PlannedTransactionSituation.NeedsReview
                : p.DueDate < today ? PlannedTransactionSituation.Overdue : PlannedTransactionSituation.Pending);

    private sealed class Lock(FinancialPlannedTransactionRepository repository, FinancialPlannedTransaction planned, FinancialTransaction? active,
        PlannedRealizationDto? settlement) : IPlannedTransactionLock
    {
        public FinancialPlannedTransaction Planned => planned;

        public FinancialTransaction? ActiveRealization => active;

        public PlannedRealizationDto? BankSettlement => settlement;

        public void AddRealization(FinancialTransaction transaction) => repository.db.FinancialTransactions.Add(transaction);

        public Task<PlannedSettlementCandidateDto?> FindSettlementCandidateAsync(Guid transactionId, CancellationToken cancellationToken) =>
            repository.Candidates(planned, transactionId).FirstOrDefaultAsync(cancellationToken);

        public void AddBankSettlement(Guid transactionId, DateTimeOffset now) =>
            repository.db.FinancialObligationSettlements.Add(FinancialObligationSettlement.Create(planned.WorkspaceId, null,
                new DateOnly(planned.DueDate.Year, planned.DueDate.Month, 1), planned.Id, transactionId, SettlementOrigin.Manual, now));

        public async Task RemoveBankSettlementAsync(DateTimeOffset now, CancellationToken cancellationToken)
        {
            var active = await repository.db.FinancialObligationSettlements
                .Where(s => s.WorkspaceId == planned.WorkspaceId && s.PlannedTransactionId == planned.Id && s.RemovedAt == null)
                .ToListAsync(cancellationToken);
            foreach (var settlement in active) settlement.Remove(now);
        }
    }
}
