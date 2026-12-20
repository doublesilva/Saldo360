using System.Data;
using Microsoft.EntityFrameworkCore;
using Saldo360.Application.Accounts;
using Saldo360.Domain.Accounts;
using Saldo360.Domain.Categories;
using Saldo360.Infrastructure.Recurrences;
using Saldo360.Infrastructure.Persistence;

namespace Saldo360.Infrastructure.Accounts;

internal sealed class FinancialAccountRepository(Saldo360DbContext db, AccountListSharing? sharing = null) : IFinancialAccountRepository
{
    private const string UnnamedMember = "Membro";

    public async Task AddAsync(FinancialAccount account, CancellationToken cancellationToken)
    {
        db.FinancialAccounts.Add(account);
        await db.SaveChangesAsync(cancellationToken);
    }

    public Task<FinancialAccount?> FindAsync(Guid workspaceId, Guid accountId, CancellationToken cancellationToken) =>
        db.FinancialAccounts.SingleOrDefaultAsync(a => a.Id == accountId && a.WorkspaceId == workspaceId, cancellationToken);

    public Task SaveChangesAsync(CancellationToken cancellationToken) => db.SaveChangesAsync(cancellationToken);

    public Task<FinancialAccount?> FindPrimaryAsync(Guid workspaceId, CancellationToken cancellationToken) =>
        db.FinancialAccounts.SingleOrDefaultAsync(a => a.WorkspaceId == workspaceId && a.IsPrimary, cancellationToken);

    // Mesmo padrão do motor de lançamentos: transação própria (ou a corrente) com o workspace bloqueado.
    public async Task<T> RunExclusiveAsync<T>(Guid workspaceId, Func<Task<T>> work, CancellationToken cancellationToken)
    {
        var ownsTransaction = db.Database.CurrentTransaction is null;
        var transaction = ownsTransaction ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM financial_workspaces WHERE id = {workspaceId} FOR UPDATE", cancellationToken);
            var result = await work();
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }

            return result;
        }
        catch
        {
            if (transaction is not null)
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }

            db.ChangeTracker.Clear();
            throw;
        }
        finally
        {
            if (transaction is not null)
            {
                await transaction.DisposeAsync();
            }
        }
    }

    public async Task<IReadOnlyList<FinancialAccountDto>> ListAsync(
        Guid workspaceId, bool includeInactive, CancellationToken cancellationToken)
    {
        var shared = sharing is null ? null : await sharing.ReadAsync(workspaceId, () => LoadAsync(workspaceId, true, cancellationToken));
        if (shared is not null) return includeInactive ? shared : shared.Where(a => a.IsActive).ToList();
        return await LoadAsync(workspaceId, includeInactive, cancellationToken);
    }

    private async Task<IReadOnlyList<FinancialAccountDto>> LoadAsync(
        Guid workspaceId, bool includeInactive, CancellationToken cancellationToken)
    {
        var rows = await Project(db.FinancialAccounts.Where(a => a.WorkspaceId == workspaceId && (includeInactive || a.IsActive))).ToListAsync(cancellationToken);

        // Poucas contas por família: ordena em memória (ativas primeiro, depois por nome).
        return rows
            .OrderByDescending(row => row.IsActive)
            .ThenBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(ToDto)
            .ToList();
    }

    public async Task<FinancialAccountDto?> GetAsync(Guid workspaceId, Guid accountId, CancellationToken cancellationToken)
    {
        var row = await Project(db.FinancialAccounts.Where(a => a.WorkspaceId == workspaceId && a.Id == accountId))
            .SingleOrDefaultAsync(cancellationToken);
        return row is null ? null : ToDto(row);
    }

    public Task<bool> IsWorkspaceOwnerAsync(Guid workspaceId, Guid memberId, CancellationToken cancellationToken) =>
        db.FinancialWorkspaces.AnyAsync(w => w.OwnerUserId == memberId && w.Id == workspaceId && w.IsActive && w.Type == Saldo360.Domain.Workspaces.FinancialWorkspaceType.Personal, cancellationToken);

    public async Task<AccountOpeningBalance?> GetOpeningBalanceAsync(Guid workspaceId, Guid accountId, CancellationToken cancellationToken)
    {
        var account = await db.FinancialAccounts.AsNoTracking().Where(a => a.WorkspaceId == workspaceId && a.Id == accountId)
            .Select(a => new { a.OpeningBalance, a.OpeningBalanceDate }).SingleOrDefaultAsync(cancellationToken);
        if (account is null) return null;
        if (account.OpeningBalance is not null && account.OpeningBalanceDate is not null) return new AccountOpeningBalance(account.OpeningBalance, account.OpeningBalanceDate, "Manual");
        var anchor = await db.FinancialAccountBalanceAnchors.AsNoTracking()
            .Where(a => a.WorkspaceId == workspaceId && a.AccountId == accountId && a.IsCurrent && a.Reliability != Saldo360.Domain.Accounts.BalanceAnchorReliability.Unreliable
                && a.DerivedOpeningAmount != null && a.DerivedOpeningDate != null)
            .Select(a => new { a.DerivedOpeningAmount, a.DerivedOpeningDate }).SingleOrDefaultAsync(cancellationToken);
        return anchor is null ? new AccountOpeningBalance(account.OpeningBalance, account.OpeningBalanceDate) : new AccountOpeningBalance(anchor.DerivedOpeningAmount, anchor.DerivedOpeningDate, "BalanceAnchor");
    }

    public async Task<IReadOnlyDictionary<Guid, AccountOpeningBalance>> GetAnchoredOpeningsAsync(Guid workspaceId, CancellationToken cancellationToken)
    {
        var rows = await (from anchor in db.FinancialAccountBalanceAnchors.AsNoTracking()
                          join account in db.FinancialAccounts.AsNoTracking() on anchor.AccountId equals account.Id
                          where anchor.WorkspaceId == workspaceId && account.WorkspaceId == workspaceId && anchor.IsCurrent
                              && anchor.Reliability != Saldo360.Domain.Accounts.BalanceAnchorReliability.Unreliable && anchor.DerivedOpeningAmount != null && anchor.DerivedOpeningDate != null
                              && (account.OpeningBalance == null || account.OpeningBalanceDate == null)
                          select new { anchor.AccountId, anchor.DerivedOpeningAmount, anchor.DerivedOpeningDate }).ToListAsync(cancellationToken);
        return rows.ToDictionary(r => r.AccountId, r => new AccountOpeningBalance(r.DerivedOpeningAmount, r.DerivedOpeningDate, "BalanceAnchor"));
    }

    // Duas consultas agregadas no PostgreSQL (numeric, sem perda), uma por tabela: SUM condicional por tipo
    // nos lançamentos e por papel da conta (destino/origem) nas transferências. O período é o desta conta, então
    // uma transferência pode entrar aqui e já estar no saldo inicial da outra ponta. Nada no período → zero.
    public async Task<AccountTotals> SumMovementsAsync(
        Guid workspaceId, Guid accountId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        // Regra única dos indicadores (FinancialTransactionKpi): Income aqui é o crédito de caixa inteiro; devolução e entrada que não é receita são as partes informadas.
        var transactions = await Saldo360.Infrastructure.Transactions.FinancialTransactionKpi.Project(
                db.FinancialTransactions.Where(t => t.WorkspaceId == workspaceId && t.AccountId == accountId && !t.IsCancelled
                    && t.TransactionDate >= from && t.TransactionDate <= to), db.FinancialCategories.AsNoTracking())
            .GroupBy(t => t.AccountId)
            .Select(g => new
            {
                Income = g.Sum(t => t.Revenue + t.Refund + t.NonRevenue),
                Expense = g.Sum(t => t.NetExpense + t.Refund),
                Refunds = g.Sum(t => t.Refund),
                NonRevenue = g.Sum(t => t.NonRevenue),
            })
            .SingleOrDefaultAsync(cancellationToken);

        // Repasse PJ → PF (TransferPerspective.IsPfIncome): numa conta PF, o recebido de contas PJ é receita (Income), não transferência recebida. O saldo não muda.
        // Uma única consulta agregada: as pontas trazem só o escopo das contas.
        var transfers = await (
                from t in db.FinancialTransfers
                where t.WorkspaceId == workspaceId && (t.SourceAccountId == accountId || t.DestinationAccountId == accountId)
                    && !t.IsCancelled && t.TransferDate >= @from && t.TransferDate <= to
                join source in db.FinancialAccounts on t.SourceAccountId equals source.Id
                join destination in db.FinancialAccounts on t.DestinationAccountId equals destination.Id
                let repasse = t.DestinationAccountId == accountId && source.Scope == Saldo360.Domain.Accounts.FinancialScope.PJ
                    && destination.Scope == Saldo360.Domain.Accounts.FinancialScope.PF
                group new { t.Amount, t.SourceAccountId, t.DestinationAccountId, Repasse = repasse } by t.WorkspaceId into g
                select new
                {
                    In = g.Sum(x => x.DestinationAccountId == accountId && !x.Repasse ? x.Amount : 0m),
                    Out = g.Sum(x => x.SourceAccountId == accountId ? x.Amount : 0m),
                    Repasse = g.Sum(x => x.Repasse ? x.Amount : 0m),
                })
            .SingleOrDefaultAsync(cancellationToken);

        return new AccountTotals(
            (transactions?.Income ?? 0m) + (transfers?.Repasse ?? 0m), transactions?.Expense ?? 0m, transfers?.In ?? 0m, transfers?.Out ?? 0m, transactions?.Refunds ?? 0m, transactions?.NonRevenue ?? 0m,
            transfers?.Repasse ?? 0m);
    }

    // Uma consulta: SUM condicional por tipo e por vencimento (antes da data-base = vencida) sobre as previsões
    // pendentes. Pendente = não cancelada e sem lançamento ativo vinculado (NOT EXISTS, a mesma regra que deriva
    // "Realized"). Sem filtro por data do saldo inicial nem por situação de conta/categoria.
    public async Task<PlannedTotals> SumPendingPlannedAsync(
        Guid workspaceId, Guid accountId, DateOnly baseDate, DateOnly through, CancellationToken cancellationToken)
    {
        // Regra única de pendência (PlannedObligationQueries) + ocorrências virtuais de recorrência (mês corrente em diante; competências fechadas ficam "a revisar").
        var totals = await db.PendingPlanned(workspaceId)
            .Where(p => p.AccountId == accountId && p.DueDate <= through)
            .GroupBy(p => p.AccountId)
            .Select(g => new PlannedTotals(
                g.Sum(p => p.DueDate < baseDate && p.Type == CategoryType.Income ? (p.ConfirmedAmount ?? p.Amount) : 0m),
                g.Sum(p => p.DueDate < baseDate && p.Type == CategoryType.Expense ? (p.ConfirmedAmount ?? p.Amount) : 0m),
                g.Sum(p => p.DueDate >= baseDate && p.Type == CategoryType.Income ? (p.ConfirmedAmount ?? p.Amount) : 0m),
                g.Sum(p => p.DueDate >= baseDate && p.Type == CategoryType.Expense ? (p.ConfirmedAmount ?? p.Amount) : 0m)))
            .SingleOrDefaultAsync(cancellationToken) ?? new PlannedTotals(0m, 0m, 0m, 0m);
        var virtualPending = (await Saldo360.Infrastructure.Recurrences.FixedObligationReader.LoadVirtualPendingAsync(db, workspaceId,
            new DateOnly(baseDate.Year, baseDate.Month, 1), through, baseDate, cancellationToken)).Where(o => o.AccountId == accountId).ToList();
        decimal Sum(Func<Saldo360.Application.Recurrences.FixedObligation, bool> predicate) => virtualPending.Where(predicate).Sum(o => o.PlannedAmount);
        return new PlannedTotals(
            totals.OverdueIncome + Sum(o => o.DueDate < baseDate && o.Type == CategoryType.Income),
            totals.OverdueExpense + Sum(o => o.DueDate < baseDate && o.Type == CategoryType.Expense),
            totals.PlannedIncome + Sum(o => o.DueDate >= baseDate && o.Type == CategoryType.Income),
            totals.PlannedExpense + Sum(o => o.DueDate >= baseDate && o.Type == CategoryType.Expense));
    }

    public async Task<CreditCardProjectionTotals> SumCreditCardObligationsAsync(Guid workspaceId, Guid accountId, DateOnly through, DateOnly today, CancellationToken cancellationToken)
    {
        var familyAccounts = await db.FinancialAccounts.AsNoTracking().Where(account => account.WorkspaceId == workspaceId).Select(account => account.Id).ToListAsync(cancellationToken);
        var outstanding = 0m;
        var unallocated = false;
        foreach (var item in await Saldo360.Infrastructure.CreditCards.CardProjectionRepository.ReadItemsAsync(db, workspaceId, today, cancellationToken))
        {
            if (item.DueDate is { } due && due > through) continue;
            var known = item.Kind == Saldo360.Application.CreditCards.Projection.ObligationKind.KnownImported;
            if (item.PayerAccountId is null || !familyAccounts.Contains(item.PayerAccountId.Value) || (known && item.DueDate is null)) unallocated = true;
            if (item.PayerAccountId == accountId && item.DueDate is not null) outstanding += item.Remaining;
        }

        return new CreditCardProjectionTotals(outstanding, unallocated);
    }

    // REPEATABLE READ no PostgreSQL = um snapshot para a transação inteira (tirado na primeira consulta). Somente
    // leitura: nada é gravado, e não há conflito de serialização possível.
    public async Task<T> ReadConsistentAsync<T>(Func<Task<T>> read, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is not null)
        {
            return await read();
        }

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY", cancellationToken);
        var result = await read();
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    // Responsável: junção com o vínculo da mesma família e o nome de exibição do usuário.
    private IQueryable<AccountRow> Project(IQueryable<FinancialAccount> accounts) =>
        from account in accounts.AsNoTracking()
        join user in db.Users on account.ResponsibleUserId equals (Guid?)user.Id into users
        from user in users.DefaultIfEmpty()
        join link in db.PluggyAccountLinks on account.Id equals link.FinancialAccountId into links
        from link in links.DefaultIfEmpty()
        select new AccountRow(
            account.Id,
            account.Name,
            account.Institution,
            account.Type,
            account.Scope,
            account.ResponsibleUserId,
            user.DisplayName,
            account.OpeningBalance,
            account.OpeningBalanceDate,
            account.OverdraftLimit,
            account.IsActive,
            account.Currency,
            account.CreatedAt,
            account.IsPrimary,
            account.OverdraftMonthlyRate,
            account.OverdraftInterestDay,
            link == null ? null : new AccountIntegrationDto(link.Id, link.ConnectionId, link.DisplayName, link.InstitutionName, link.Status.ToString(), link.LastSyncedAt,
                link.ImportFrom, link.ObservedBalance, link.ObservedAt, link.OverdraftContractedLimit));

    private static FinancialAccountDto ToDto(AccountRow row) => new(
        row.Id,
        row.Name,
        row.Institution,
        row.Type,
        row.Scope,
        row.ResponsibleUserId is { } memberId ? new AccountResponsibleDto(memberId, row.ResponsibleName ?? UnnamedMember) : null,
        row.OpeningBalance,
        row.OpeningBalanceDate,
        row.OverdraftLimit,
        row.IsActive,
        row.Currency,
        row.CreatedAt,
        row.Integration is null ? AccountOrigins.Manual : AccountOrigins.Pluggy,
        row.Integration,
        row.IsPrimary,
        row.OverdraftMonthlyRate,
        row.OverdraftInterestDay);

    private sealed record AccountRow(
        Guid Id,
        string Name,
        string? Institution,
        AccountType Type,
        FinancialScope Scope,
        Guid? ResponsibleUserId,
        string? ResponsibleName,
        decimal? OpeningBalance,
        DateOnly? OpeningBalanceDate,
        decimal? OverdraftLimit,
        bool IsActive,
        string Currency,
        DateTimeOffset CreatedAt,
        bool IsPrimary,
        decimal? OverdraftMonthlyRate,
        int? OverdraftInterestDay,
        AccountIntegrationDto? Integration);
}
