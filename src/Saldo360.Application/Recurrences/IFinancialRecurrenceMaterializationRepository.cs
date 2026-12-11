using Saldo360.Domain.Recurrences;

namespace Saldo360.Application.Recurrences;

public interface IFinancialRecurrenceMaterializationRepository
{
    Task<bool> HasAnyAsync(Guid workspaceId, Guid recurrenceId, CancellationToken ct);
    Task<MaterializationResultDto> MaterializeAsync(FinancialRecurrence recurrence, IReadOnlyList<RecurrenceOccurrenceDto> occurrences, Guid userId, DateTimeOffset now, CancellationToken ct);
    Task<CompetenceAmountOutcome> ConfirmCompetenceAmountAsync(FinancialRecurrence recurrence, DateOnly competence, decimal amount, Guid userId, DateTimeOffset now, CancellationToken ct);
    Task<CompetenceAmountOutcome> LinkBankTransactionAsync(FinancialRecurrence recurrence, DateOnly competence, Guid pluggyTransactionId, Guid userId, DateTimeOffset now, CancellationToken ct);
    Task<IReadOnlyList<BankTransactionCandidate>> BankCandidatesAsync(FinancialRecurrence recurrence, DateOnly competence, CancellationToken ct);
    /// <summary>Quitação manual de competência fechada "a revisar" (<see cref="ReviewSettlementRule"/>).</summary>
    Task<IReadOnlyList<ReviewSettlementCandidate>> ReviewSettlementCandidatesAsync(FinancialRecurrence recurrence, DateOnly competence, DateOnly today, CancellationToken ct);
    Task<ReviewSettlementOutcome> SettleReviewAsync(FinancialRecurrence recurrence, DateOnly competence, Guid transactionId, DateOnly today, DateTimeOffset now, CancellationToken ct);
    Task<ReviewSettlementOutcome> UnsettleReviewAsync(FinancialRecurrence recurrence, DateOnly competence, DateOnly today, DateTimeOffset now, CancellationToken ct);
    Task<IReadOnlyList<MaterializationQueryItem>> ListAsync(Guid workspaceId, Guid recurrenceId, DateOnly from, DateOnly through, CancellationToken ct);
}
