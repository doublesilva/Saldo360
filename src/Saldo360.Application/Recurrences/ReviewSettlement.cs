namespace Saldo360.Application.Recurrences;

/// <summary>Movimentação já lançada na conta da despesa fixa que pode quitar uma competência "a revisar" de mês fechado.</summary>
public sealed record ReviewSettlementCandidate(Guid TransactionId, DateOnly Date, decimal Amount, string Description, Guid AccountId, string AccountName);

public enum ReviewSettlementStatus { Ok, Invalid, Conflict }

public sealed record ReviewSettlementOutcome(ReviewSettlementStatus Status, string? Message = null)
{
    public static readonly ReviewSettlementOutcome Done = new(ReviewSettlementStatus.Ok);
    public static ReviewSettlementOutcome Invalid(string message) => new(ReviewSettlementStatus.Invalid, message);
    public static ReviewSettlementOutcome Conflict(string message) => new(ReviewSettlementStatus.Conflict, message);
}

/// <summary>
/// Quitação manual de uma competência FECHADA de despesa fixa que ficou "a revisar" (o conciliador não achou par seguro: descrição diferente, valor com juros, pago com atraso).
/// O usuário escolhe a movimentação que a pagou; nada é criado nem alterado além da linha de vínculo (a movimentação e o valor-base continuam como estão), e o vínculo pode ser
/// desfeito. Competência aberta segue o fluxo normal (confirmar valor ou vínculo bancário); competência com previsão usa a quitação da previsão.
/// </summary>
public static class ReviewSettlementRule
{
    /// <summary>Diferença máxima entre o valor da movimentação e o da despesa fixa (juros e multa de atraso cabem; outra despesa não).</summary>
    public const decimal AmountTolerance = 0.10m;

    public const string OpenCompetence = "Só competências de meses já fechados podem ser quitadas por aqui; no mês corrente, use o vínculo bancário.";
    public const string NotEligible = "Somente despesas fixas de conta podem ser quitadas por uma movimentação.";
    public const string NoSingleOccurrence = "A recorrência não tem uma única ocorrência nesta competência.";
    public const string HasPlanned = "Esta competência tem previsão própria: quite pela previsão.";
    public const string AlreadySettled = "Esta competência já está quitada.";
    public const string NotCandidate = "A movimentação não é um débito compatível com esta competência (conta, data ou valor) ou já quita outra obrigação.";
    public const string NotSettled = "Esta competência não está quitada por uma movimentação.";
}
