using Saldo360.Application.Workspaces;
using Saldo360.Domain.Common;
using Saldo360.Domain.Transfers;

namespace Saldo360.Application.Transfers;

/// <summary>Situação de uma previsão: Planned (prevista), Overdue (prevista com data anterior a hoje), Realized (associada a uma transferência), Cancelled ou Missed (ocorrência mensal que não aconteceu e foi substituída pela seguinte: não projeta mais).</summary>
public static class PlannedTransferStatus
{
    public const string Planned = "Planned", Overdue = "Overdue", Realized = "Realized", Cancelled = "Cancelled", Missed = "Missed";

    public static string Of(bool cancelled, Guid? realizedTransferId, DateOnly dueDate, DateOnly today, bool superseded = false) =>
        cancelled ? Cancelled : realizedTransferId is not null ? Realized : superseded ? Missed : dueDate < today ? Overdue : Planned;
}

/// <summary>Transferência realizada que poderia cumprir a previsão (mesmas contas, não cancelada, ainda sem previsão associada, até 7 dias de distância): a associação é decisão do usuário.</summary>
public sealed record PlannedTransferCandidateDto(Guid TransferId, DateOnly TransferDate, decimal Amount, string Description);

public sealed record PlannedTransferDto(
    Guid Id, TransferAccountDto SourceAccount, TransferAccountDto DestinationAccount, decimal Amount, DateOnly DueDate, string Description, string Status,
    Guid? RealizedTransferId, string? LinkOrigin, DateTimeOffset CreatedAt, DateTimeOffset? CancelledAt, IReadOnlyList<PlannedTransferCandidateDto> Candidates,
    Guid? RecurrenceId = null, Guid? PlanLineId = null);

/// <summary>Regra mensal em vigor. <c>NextDate</c>: a próxima ocorrência ainda prevista.</summary>
public sealed record PlannedTransferRecurrenceDto(Guid Id, TransferAccountDto SourceAccount, TransferAccountDto DestinationAccount, decimal Amount, DateOnly FirstDate, string Description, DateOnly? NextDate);

public sealed record PlannedTransferInput(Guid? SourceAccountId, Guid? DestinationAccountId, decimal? Amount, DateOnly? DueDate, string? Description, bool RepeatsMonthly = false);

public interface IFinancialPlannedTransferRepository
{
    /// <summary>Falso quando um pedido igual e simultâneo já gravou.</summary>
    Task<bool> AddAsync(FinancialPlannedTransfer planned, CancellationToken ct);
    /// <summary>Grava a regra e as ocorrências dela até o horizonte; falso quando um pedido igual e simultâneo já gravou.</summary>
    Task<bool> AddAsync(FinancialPlannedTransferRecurrence recurrence, CancellationToken ct);
    /// <summary>Já há regra em vigor igual (contas, valor e dia do mês)?</summary>
    Task<bool> HasSameRecurrenceAsync(Guid workspaceId, TransferDetails details, CancellationToken ct);
    /// <summary>Já há previsão ou transferência realizada igual (contas e valor) no mês da data?</summary>
    Task<bool> HasSameInMonthAsync(Guid workspaceId, TransferDetails details, CancellationToken ct);
    /// <summary>Encerra a regra e cancela as ocorrências pendentes de hoje em diante; falso se ela não existir.</summary>
    Task<bool> EndRecurrenceAsync(Guid workspaceId, Guid id, Guid userId, DateOnly today, DateTimeOffset now, CancellationToken ct);
    Task<IReadOnlyList<PlannedTransferRecurrenceDto>> ListRecurrencesAsync(Guid workspaceId, DateOnly today, CancellationToken ct);
    /// <summary>A linha de transferência do plano mensal, não arquivada.</summary>
    Task<Saldo360.Domain.Planning.FinancialPlanLine?> FindPlanLineAsync(Guid workspaceId, Guid lineId, CancellationToken ct);
    Task<FinancialPlannedTransfer?> FindAsync(Guid workspaceId, Guid id, CancellationToken ct);
    Task SaveChangesAsync(CancellationToken ct);
    Task<IReadOnlyList<PlannedTransferDto>> ListAsync(Guid workspaceId, DateOnly from, DateOnly to, bool includeCancelled, DateOnly today, CancellationToken ct);
    Task<PlannedTransferDto?> GetAsync(Guid workspaceId, Guid id, DateOnly today, CancellationToken ct);
    /// <summary>A transferência realizada (não cancelada) da família, com origem e destino, para validar uma associação manual.</summary>
    Task<(Guid Source, Guid Destination, bool IsCancelled)?> FindTransferAsync(Guid workspaceId, Guid transferId, CancellationToken ct);
    /// <summary>Já existe previsão associada a esta transferência?</summary>
    Task<bool> IsTransferLinkedAsync(Guid workspaceId, Guid transferId, CancellationToken ct);
}

public enum PlannedTransferOutcome { Ok, NotFound, Invalid, Conflict }

public sealed record PlannedTransferResult(PlannedTransferOutcome Outcome, PlannedTransferDto? Value = null, IDictionary<string, string[]>? Errors = null, string? Message = null);

/// <summary>
/// Transferências previstas (compromissos futuros entre contas próprias). Não geram lançamento nem transferência e nunca alteram o saldo realizado: só a projeção. A associação com a
/// transferência realizada é automática apenas quando é inequívoca (ver o reconciliador da infraestrutura) e, na dúvida, fica para o usuário confirmar.
/// </summary>
public sealed class FinancialPlannedTransferService(
    IFinancialWorkspaceRepository workspaces, IFinancialPlannedTransferRepository planned, IFinancialTransferRepository transfers, TimeProvider time)
{
    /// <summary>Cria a previsão da linha de transferência do plano mensal. A linha não muda, e a mesma linha não gera duas previsões ativas.</summary>
    public async Task<PlannedTransferResult> CreateFromPlanLineAsync(Guid workspaceId, Guid userId, Guid lineId, CancellationToken ct)
    {
        if (await workspaces.GetOwnerRoleAsync(workspaceId, userId, ct) is null || await planned.FindPlanLineAsync(workspaceId, lineId, ct) is not { } line) return new(PlannedTransferOutcome.NotFound);
        if (line.ExpectedDate is not { } date) return new(PlannedTransferOutcome.Conflict, Message: "Informe a data esperada da linha antes de criar a previsão.");
        if (date < BusinessCalendar.Today(time.GetUtcNow())) return new(PlannedTransferOutcome.Conflict, Message: "A data esperada da linha já passou. Revise a data antes de criar a previsão.");
        return await CreateAsync(workspaceId, userId, new(line.AccountId, line.DestinationAccountId, line.Amount, date, line.Description), ct, lineId);
    }

    public async Task<IReadOnlyList<PlannedTransferRecurrenceDto>?> ListRecurrencesAsync(Guid workspaceId, Guid userId, CancellationToken ct) =>
        await workspaces.GetOwnerRoleAsync(workspaceId, userId, ct) is null ? null : await planned.ListRecurrencesAsync(workspaceId, BusinessCalendar.Today(time.GetUtcNow()), ct);

    /// <summary>Encerra a regra mensal. O que já aconteceu e o que está atrasado ficam como estão. Idempotente.</summary>
    public async Task<bool> EndRecurrenceAsync(Guid workspaceId, Guid userId, Guid id, CancellationToken ct) =>
        await workspaces.GetOwnerRoleAsync(workspaceId, userId, ct) is not null && await planned.EndRecurrenceAsync(workspaceId, id, userId, BusinessCalendar.Today(time.GetUtcNow()), time.GetUtcNow(), ct);

    public async Task<PlannedTransferResult> CreateAsync(Guid workspaceId, Guid userId, PlannedTransferInput input, CancellationToken ct, Guid? planLineId = null)
    {
        if (await workspaces.GetOwnerRoleAsync(workspaceId, userId, ct) is null) return new(PlannedTransferOutcome.NotFound);
        var today = BusinessCalendar.Today(time.GetUtcNow());
        // A data prevista pode ser hoje, futura ou já passada (atrasada): a regra de "não futura" é só da transferência realizada.
        var details = TransferDetails.TryCreate(input.SourceAccountId, input.DestinationAccountId, input.Amount, input.DueDate, input.Description, today, out var errors, allowFutureDate: true);
        if (errors.Remove("transferDate")) errors["dueDate"] = ["Informe a data prevista."];
        foreach (var (field, id, label) in new[] { ("sourceAccountId", input.SourceAccountId, "origem"), ("destinationAccountId", input.DestinationAccountId, "destino") })
        {
            if (id is not { } accountId || accountId == Guid.Empty) continue;
            var active = await transfers.IsAccountActiveAsync(workspaceId, accountId, ct);
            if (active is null) errors[field] = [$"Conta de {label} não encontrada."];
            else if (active == false) errors[field] = [$"A conta de {label} está inativa."];
        }
        // Uma regra que começa no passado criaria vários meses atrasados de uma vez.
        if (input.RepeatsMonthly && input.DueDate < new DateOnly(today.Year, today.Month, 1)) errors["dueDate"] = ["A repetição começa neste mês ou depois."];
        if (details is null || errors.Count > 0) return new(PlannedTransferOutcome.Invalid, Errors: errors);
        if (input.RepeatsMonthly)
        {
            var rule = FinancialPlannedTransferRecurrence.Create(workspaceId, details, userId, time.GetUtcNow());
            if (await planned.HasSameRecurrenceAsync(workspaceId, details, ct) || !await planned.AddAsync(rule, ct))
                return new(PlannedTransferOutcome.Conflict, Message: "Já existe uma transferência mensal com as mesmas contas, o mesmo valor e o mesmo dia.");
            return new(PlannedTransferOutcome.Ok, (await planned.ListAsync(workspaceId, details.TransferDate, details.TransferDate, true, today, ct)).Single(p => p.RecurrenceId == rule.Id));
        }
        if (planLineId is not null && await planned.HasSameInMonthAsync(workspaceId, details, ct))
            return new(PlannedTransferOutcome.Conflict, Message: "Este mês já tem uma transferência prevista ou realizada com as mesmas contas e o mesmo valor.");
        var entity = FinancialPlannedTransfer.Create(workspaceId, details, userId, time.GetUtcNow(), planLineId);
        if (!await planned.AddAsync(entity, ct)) return new(PlannedTransferOutcome.Conflict, Message: "Esta linha do plano já tem uma previsão.");
        return new(PlannedTransferOutcome.Ok, await planned.GetAsync(workspaceId, entity.Id, today, ct));
    }

    public async Task<IReadOnlyList<PlannedTransferDto>?> ListAsync(Guid workspaceId, Guid userId, DateOnly from, DateOnly to, bool includeCancelled, CancellationToken ct) =>
        await workspaces.GetOwnerRoleAsync(workspaceId, userId, ct) is null ? null : await planned.ListAsync(workspaceId, from, to, includeCancelled, BusinessCalendar.Today(time.GetUtcNow()), ct);

    public async Task<PlannedTransferResult> CancelAsync(Guid workspaceId, Guid userId, Guid id, CancellationToken ct)
    {
        if (await workspaces.GetOwnerRoleAsync(workspaceId, userId, ct) is null || await planned.FindAsync(workspaceId, id, ct) is not { } entity) return new(PlannedTransferOutcome.NotFound);
        if (entity.RealizedTransferId is not null)
            return new(PlannedTransferOutcome.Conflict, Message: "Esta previsão já foi realizada. Para desfazer, cancele a transferência realizada ou desfaça a associação.");
        if (entity.Cancel(userId, time.GetUtcNow())) await planned.SaveChangesAsync(ct);
        return new(PlannedTransferOutcome.Ok, await planned.GetAsync(workspaceId, id, BusinessCalendar.Today(time.GetUtcNow()), ct));
    }

    /// <summary>Associação manual escolhida pelo usuário: mesmas contas, transferência não cancelada e ainda sem previsão. O valor pode diferir (decisão do usuário).</summary>
    public async Task<PlannedTransferResult> LinkAsync(Guid workspaceId, Guid userId, Guid id, Guid? transferId, CancellationToken ct)
    {
        if (await workspaces.GetOwnerRoleAsync(workspaceId, userId, ct) is null || await planned.FindAsync(workspaceId, id, ct) is not { } entity) return new(PlannedTransferOutcome.NotFound);
        if (transferId is null || transferId == Guid.Empty) return new(PlannedTransferOutcome.Invalid, Errors: new Dictionary<string, string[]> { ["transferId"] = ["Informe a transferência realizada."] });
        if (await planned.FindTransferAsync(workspaceId, transferId.Value, ct) is not { } transfer) return new(PlannedTransferOutcome.NotFound);
        if (entity.IsCancelled) return new(PlannedTransferOutcome.Conflict, Message: "Previsão cancelada não pode ser associada.");
        if (transfer.IsCancelled || transfer.Source != entity.SourceAccountId || transfer.Destination != entity.DestinationAccountId)
            return new(PlannedTransferOutcome.Invalid, Errors: new Dictionary<string, string[]> { ["transferId"] = ["A transferência precisa estar ativa e ter a mesma origem e o mesmo destino da previsão."] });
        if (entity.RealizedTransferId == transferId) return new(PlannedTransferOutcome.Ok, await planned.GetAsync(workspaceId, id, BusinessCalendar.Today(time.GetUtcNow()), ct));
        if (entity.RealizedTransferId is not null || await planned.IsTransferLinkedAsync(workspaceId, transferId.Value, ct))
            return new(PlannedTransferOutcome.Conflict, Message: "A previsão ou a transferência já está associada.");
        entity.Link(transferId.Value, PlannedTransferLinkOrigin.UserConfirmed, time.GetUtcNow());
        await planned.SaveChangesAsync(ct);
        return new(PlannedTransferOutcome.Ok, await planned.GetAsync(workspaceId, id, BusinessCalendar.Today(time.GetUtcNow()), ct));
    }

    /// <summary>Desfaz a associação: a previsão volta a ser prevista e a projetar; a transferência realizada não muda.</summary>
    public async Task<PlannedTransferResult> UnlinkAsync(Guid workspaceId, Guid userId, Guid id, CancellationToken ct)
    {
        if (await workspaces.GetOwnerRoleAsync(workspaceId, userId, ct) is null || await planned.FindAsync(workspaceId, id, ct) is not { } entity) return new(PlannedTransferOutcome.NotFound);
        if (entity.Release()) await planned.SaveChangesAsync(ct);
        return new(PlannedTransferOutcome.Ok, await planned.GetAsync(workspaceId, id, BusinessCalendar.Today(time.GetUtcNow()), ct));
    }
}
