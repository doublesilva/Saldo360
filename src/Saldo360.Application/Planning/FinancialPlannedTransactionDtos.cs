using Saldo360.Application.Transactions;
using Saldo360.Domain.Categories;

namespace Saldo360.Application.Planning;

/// <summary>
/// Situação da previsão, sempre derivada (nunca gravada): <see cref="Cancelled"/> se IsCancelled; senão
/// <see cref="Realized"/> se existe lançamento vinculado NÃO cancelado; senão <see cref="Pending"/>.
/// </summary>
public enum PlannedTransactionStatus
{
    Pending,
    Realized,
    Cancelled,
}

/// <summary>
/// Situação da previsão como o usuário a vê, com a mesma regra da Agenda (FINUX-44): a data sozinha não diz que uma conta está vencida. Derivada, nunca gravada.
/// </summary>
public enum PlannedTransactionSituation
{
    /// <summary>Ainda por acontecer.</summary>
    Pending,
    /// <summary>A data passou e nada indica o pagamento ou o recebimento.</summary>
    Overdue,
    /// <summary>A data passou, mas o débito já está no banco (agendado ou em processamento): não está atrasada.</summary>
    BankScheduled,
    /// <summary>Competência antiga sem evidência de pagamento: a revisar, nem dívida confirmada nem paga.</summary>
    NeedsReview,
    /// <summary>A fatura do cartão já traz esta despesa: não conta nem vence por si.</summary>
    ReplacedByInvoice,
    /// <summary>A parcela de uma dívida já traz esta despesa: não conta nem vence por si.</summary>
    ReplacedByDebt,
    Realized,
    Cancelled,
}

/// <summary>
/// Lançamento que realiza a previsão: valor e data efetivos, separados dos previstos. <see cref="BankSettlement"/> = é uma movimentação
/// importada do banco vinculada à previsão (quitação), não um lançamento criado ao realizar.
/// </summary>
public sealed record PlannedRealizationDto(Guid TransactionId, decimal Amount, DateOnly TransactionDate, bool BankSettlement = false);

/// <summary>Movimentação importada do banco, ainda sem vínculo, que pode ser o pagamento de uma previsão pendente (mesma conta e tipo, perto do vencimento e do valor).</summary>
public sealed record PlannedSettlementCandidateDto(Guid TransactionId, DateOnly TransactionDate, string Description, decimal Amount);

/// <summary>
/// Regra das candidatas a quitar uma previsão: mesma janela de vencimento do conciliador e valor a até <see cref="AmountTolerance"/> do previsto.
/// É um aviso para o usuário decidir; o vínculo automático continua exigindo evidência forte.
/// </summary>
public static class PlannedSettlementCandidateRule
{
    public const decimal AmountTolerance = 0.10m;
    public const int DaysBefore = Saldo360.Application.Recurrences.FixedObligationMatcher.DaysBefore;
    public const int DaysAfter = Saldo360.Application.Recurrences.FixedObligationMatcher.DaysAfter;
}

/// <summary>
/// Previsão como exibida aos integrantes da família. Amount e DueDate são sempre os PREVISTOS; <see cref="CurrentAmount"/> é o valor que vale hoje
/// (o confirmado para a competência, se houver), o mesmo da Agenda e do saldo projetado. A realização, quando houver, vem em <see cref="Realization"/>.
/// </summary>
public sealed record FinancialPlannedTransactionDto(
    Guid Id,
    CategoryType Type,
    decimal Amount,
    DateOnly DueDate,
    string Description,
    TransactionReferenceDto Account,
    TransactionReferenceDto Category,
    PlannedTransactionStatus Status,
    PlannedRealizationDto? Realization,
    bool IsCancelled,
    string Currency,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt,
    DateTimeOffset? CancelledAt,
    ExpenseNature Nature,
    decimal CurrentAmount,
    PlannedTransactionSituation Situation)
{
    /// <summary>Data do débito no banco quando a situação é <see cref="PlannedTransactionSituation.BankScheduled"/>.</summary>
    public DateOnly? BankScheduledDate { get; init; }
}

/// <summary>Dados enviados pelo cliente (brutos, validados pelo serviço).</summary>
public sealed record PlannedTransactionInput(
    Guid? AccountId,
    Guid? CategoryId,
    string? Type,
    string? Description,
    decimal? Amount,
    DateOnly? DueDate,
    string? ExpenseNature = null);

/// <summary>
/// Filtros brutos (datas já no formato ISO, validadas na API). O período se aplica a DueDate. Por padrão só
/// pendentes; IncludeRealized e IncludeCancelled acrescentam as realizadas e as canceladas.
/// </summary>
public sealed record PlannedTransactionQuery(
    DateOnly? From, DateOnly? To, Guid? AccountId, Guid? CategoryId, string? Type,
    bool IncludeRealized, bool IncludeCancelled, int? Page, int? PageSize, string? ExpenseNature = null);

public sealed record PlannedTransactionFilter(
    DateOnly? From, DateOnly? To, Guid? AccountId, Guid? CategoryId, CategoryType? Type,
    bool IncludeRealized, bool IncludeCancelled, int Page, int PageSize, ExpenseNature? Nature = null);

/// <summary>Uma página, ordenada por data prevista crescente e Id crescente.</summary>
public sealed record PlannedTransactionPage(IReadOnlyList<FinancialPlannedTransactionDto> Items, int Page, int PageSize, int TotalCount);

public enum PlannedTransactionAccess
{
    Allowed,

    /// <summary>Família ou previsão inexistente, ou usuário sem participação (404).</summary>
    NotFound,

    /// <summary>Dados inválidos (400).</summary>
    Invalid,

    /// <summary>Estado não permite a operação, com mensagem (409): cancelada ou realizada.</summary>
    Conflict,
}

public sealed record PlannedTransactionResult(
    PlannedTransactionAccess Access, FinancialPlannedTransactionDto? Planned, IDictionary<string, string[]>? Errors, string? Message = null)
{
    public const string CancelledMessage = "Previsão cancelada não pode ser editada.";

    public const string RealizedMessage =
        "Previsão realizada não pode ser editada nem cancelada. Para corrigir, cancele o lançamento efetivo: a previsão volta a ficar pendente.";

    public const string SettledMessage =
        "Esta previsão já está quitada por um débito importado do banco e não pode ser alterada.";

    public const string NotCandidateMessage =
        "Escolha um débito importado do banco, ainda sem vínculo, da mesma conta e próximo do vencimento e do valor previstos.";

    public const string NotSettledMessage =
        "Esta previsão não está vinculada a um débito importado do banco.";

    public const string SettlementRaceMessage =
        "O débito acabou de ser vinculado a outra obrigação. Atualize a tela e confira as opções.";


    public static PlannedTransactionResult NotFound { get; } = new(PlannedTransactionAccess.NotFound, null, null);

    public static PlannedTransactionResult Ok(FinancialPlannedTransactionDto planned) => new(PlannedTransactionAccess.Allowed, planned, null);

    public static PlannedTransactionResult Invalid(IDictionary<string, string[]> errors) => new(PlannedTransactionAccess.Invalid, null, errors);

    public static PlannedTransactionResult Conflict(string message) => new(PlannedTransactionAccess.Conflict, null, null, message);
}

public sealed record PlannedTransactionListResult(PlannedTransactionPage? Page, IDictionary<string, string[]>? Errors, bool NotFound)
{
    public static PlannedTransactionListResult NotFoundResult { get; } = new(null, null, true);
}

public enum RealizeAccess
{
    /// <summary>Lançamento efetivo criado agora (201).</summary>
    Created,

    /// <summary>Repetição com o mesmo valor e data: devolve o lançamento já existente, sem alterar nada (200).</summary>
    Existing,

    /// <summary>Família ou previsão inexistente, ou usuário sem participação (404).</summary>
    NotFound,

    /// <summary>Valor ou data inválidos, ou conta/categoria da previsão inativas (400).</summary>
    Invalid,

    /// <summary>Previsão cancelada, ou já realizada com outro valor ou data (409).</summary>
    Conflict,
}

public sealed record RealizeResult(
    RealizeAccess Access, FinancialTransactionDto? Transaction, IDictionary<string, string[]>? Errors, string? Message)
{
    public const string CancelledMessage = "Previsão cancelada não pode ser realizada.";

    public const string AlreadyRealizedMessage =
        "A previsão já foi realizada com outro valor ou data. Para corrigir, cancele o lançamento efetivo e realize de novo.";

    public const string AlreadySettledMessage =
        "Esta previsão já está quitada por um débito importado do banco. Realizar criaria uma segunda despesa.";

}
