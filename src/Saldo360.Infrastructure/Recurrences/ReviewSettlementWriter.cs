using Microsoft.EntityFrameworkCore;
using Npgsql;
using Saldo360.Application.Recurrences;
using Saldo360.Domain.Categories;
using Saldo360.Domain.Recurrences;
using Saldo360.Domain.Transactions;
using Saldo360.Infrastructure.Persistence;

namespace Saldo360.Infrastructure.Recurrences;

/// <summary>Quitação manual de competência fechada "a revisar" (<see cref="ReviewSettlementRule"/>): grava ou remove só a linha de vínculo, sob a trava da recorrência.</summary>
internal static class ReviewSettlementWriter
{
    private sealed record Eligible(Guid AccountId, DateOnly Competence, DateOnly Due);

    public static async Task<IReadOnlyList<ReviewSettlementCandidate>> CandidatesAsync(Saldo360DbContext db, FinancialRecurrence recurrence, DateOnly competence, DateOnly today, CancellationToken ct)
    {
        var (eligible, _) = await EligibleAsync(db, recurrence, competence, today, ct);
        if (eligible is null || await SettledAsync(db, recurrence, eligible.Competence, ct)) return [];
        return await CandidatesAsync(db, recurrence, eligible, ct);
    }

    public static async Task<ReviewSettlementOutcome> SettleAsync(Saldo360DbContext db, FinancialRecurrence recurrence, DateOnly competence, Guid transactionId, DateOnly today, DateTimeOffset now, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await LockAsync(db, recurrence, ct);
            var (eligible, error) = await EligibleAsync(db, recurrence, competence, today, ct);
            if (eligible is null) return await RollbackAsync(db, transaction, error!);
            if (await SettledAsync(db, recurrence, eligible.Competence, ct)) return await RollbackAsync(db, transaction, ReviewSettlementOutcome.Conflict(ReviewSettlementRule.AlreadySettled));
            if ((await CandidatesAsync(db, recurrence, eligible, ct)).All(c => c.TransactionId != transactionId))
                return await RollbackAsync(db, transaction, ReviewSettlementOutcome.Invalid(ReviewSettlementRule.NotCandidate));
            db.FinancialObligationSettlements.Add(FinancialObligationSettlement.Create(recurrence.WorkspaceId, recurrence.Id, eligible.Competence, null, transactionId, SettlementOrigin.Manual, now));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return ReviewSettlementOutcome.Done;
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Corrida com o conciliador ou outra quitação: a competência ou a movimentação acabou de ser vinculada.
            return await RollbackAsync(db, transaction, ReviewSettlementOutcome.Conflict(ReviewSettlementRule.AlreadySettled));
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            throw;
        }
    }

    /// <summary>Desfaz a quitação de uma competência fechada (automática ou manual). O par removido nunca volta sozinho: o conciliador respeita vínculos desfeitos.</summary>
    public static async Task<ReviewSettlementOutcome> UnsettleAsync(Saldo360DbContext db, FinancialRecurrence recurrence, DateOnly competence, DateOnly today, DateTimeOffset now, CancellationToken ct)
    {
        var first = new DateOnly(competence.Year, competence.Month, 1);
        if (first >= new DateOnly(today.Year, today.Month, 1)) return ReviewSettlementOutcome.Invalid(ReviewSettlementRule.OpenCompetence);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await LockAsync(db, recurrence, ct);
            var active = await db.FinancialObligationSettlements
                .Where(s => s.WorkspaceId == recurrence.WorkspaceId && s.RecurrenceId == recurrence.Id && s.Competence == first && s.PlannedTransactionId == null && s.RemovedAt == null).ToListAsync(ct);
            if (active.Count == 0) return await RollbackAsync(db, transaction, ReviewSettlementOutcome.Conflict(ReviewSettlementRule.NotSettled));
            foreach (var settlement in active) settlement.Remove(now);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return ReviewSettlementOutcome.Done;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            throw;
        }
    }

    private static async Task LockAsync(Saldo360DbContext db, FinancialRecurrence recurrence, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM financial_recurrences WHERE id = {recurrence.Id} AND workspace_id = {recurrence.WorkspaceId} FOR UPDATE", ct);
        await db.Entry(recurrence).ReloadAsync(ct);
    }

    private static async Task<ReviewSettlementOutcome> RollbackAsync(Saldo360DbContext db, Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction, ReviewSettlementOutcome outcome)
    {
        await transaction.RollbackAsync(CancellationToken.None);
        db.ChangeTracker.Clear();
        return outcome;
    }

    /// <summary>Despesa fixa de conta, competência fechada, uma única ocorrência e nenhuma previsão própria (materializada ou exceção): é exatamente o caso "a revisar" virtual.</summary>
    private static async Task<(Eligible? Value, ReviewSettlementOutcome? Error)> EligibleAsync(Saldo360DbContext db, FinancialRecurrence recurrence, DateOnly competence, DateOnly today, CancellationToken ct)
    {
        var first = new DateOnly(competence.Year, competence.Month, 1);
        if (recurrence.Type != CategoryType.Expense || recurrence.FinancialAccountId is not { } accountId || recurrence.FinancialCreditCardId is not null)
            return (null, ReviewSettlementOutcome.Conflict(ReviewSettlementRule.NotEligible));
        if (first >= new DateOnly(today.Year, today.Month, 1)) return (null, ReviewSettlementOutcome.Invalid(ReviewSettlementRule.OpenCompetence));
        var occurrences = FinancialRecurrenceCalendar.CalculateOccurrences(recurrence, first, first.AddMonths(1).AddDays(-1));
        if (occurrences.Count != 1) return (null, ReviewSettlementOutcome.Invalid(ReviewSettlementRule.NoSingleOccurrence));
        var sequence = occurrences[0].Sequence;
        var hasPlanned = await db.FinancialRecurrenceMaterializations.AnyAsync(m => m.WorkspaceId == recurrence.WorkspaceId && m.RecurrenceId == recurrence.Id && m.OccurrenceNumber == sequence, ct)
            || await db.FinancialPlannedTransactions.AnyAsync(p => p.WorkspaceId == recurrence.WorkspaceId && p.ExceptionRecurrenceId == recurrence.Id && p.ExceptionCompetence == first, ct);
        if (hasPlanned) return (null, ReviewSettlementOutcome.Conflict(ReviewSettlementRule.HasPlanned));
        return (new(accountId, first, occurrences[0].Date), null);
    }

    private static Task<bool> SettledAsync(Saldo360DbContext db, FinancialRecurrence recurrence, DateOnly competence, CancellationToken ct) =>
        db.FinancialObligationSettlements.AnyAsync(s => s.WorkspaceId == recurrence.WorkspaceId && s.RecurrenceId == recurrence.Id && s.Competence == competence && s.RemovedAt == null, ct);

    /// <summary>
    /// Débitos importados do banco na janela de vencimento do conciliador, a até 10% do valor e ainda sem vínculo com obrigação ou previsão. Qualquer conta do
    /// orçamento: a recorrência guarda só a conta atual, e um mês fechado pode ter sido pago pela conta anterior (ex.: PRONAMPE movido da Itaú PJ encerrada
    /// para o Nubank PJ). Os da conta da despesa vêm primeiro; a escolha é sempre do usuário.
    /// </summary>
    private static async Task<IReadOnlyList<ReviewSettlementCandidate>> CandidatesAsync(Saldo360DbContext db, FinancialRecurrence recurrence, Eligible eligible, CancellationToken ct)
    {
        var from = eligible.Due.AddDays(-FixedObligationMatcher.DaysBefore); var through = eligible.Due.AddDays(FixedObligationMatcher.DaysAfter);
        var linked = db.FinancialObligationSettlements.Where(s => s.WorkspaceId == recurrence.WorkspaceId && s.RemovedAt == null).Select(s => s.FinancialTransactionId);
        var rows = await db.FinancialTransactions.AsNoTracking()
            .Where(t => t.WorkspaceId == recurrence.WorkspaceId && t.Type == CategoryType.Expense && !t.IsCancelled
                && t.Origin == FinancialTransactionOrigin.PluggyImport && t.PlannedTransactionId == null && t.TransactionDate >= from && t.TransactionDate <= through && !linked.Contains(t.Id))
            .Join(db.FinancialAccounts, t => t.AccountId, a => a.Id, (t, a) => new ReviewSettlementCandidate(t.Id, t.TransactionDate, t.Amount, t.Description, a.Id, a.Name)).ToListAsync(ct);
        var tolerance = recurrence.Amount * ReviewSettlementRule.AmountTolerance;
        return rows.Where(c => Math.Abs(c.Amount - recurrence.Amount) <= tolerance)
            .OrderBy(c => c.AccountId != eligible.AccountId).ThenBy(c => Math.Abs(c.Date.DayNumber - eligible.Due.DayNumber)).ThenBy(c => Math.Abs(c.Amount - recurrence.Amount)).ToList();
    }
}
