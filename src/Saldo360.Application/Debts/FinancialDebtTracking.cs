using Saldo360.Application.Dashboard.Overview;
using Saldo360.Domain.Categories;
using Saldo360.Domain.Common;
using Saldo360.Domain.Debts;
using Saldo360.Domain.Recurrences;

namespace Saldo360.Application.Debts;

/// <summary>Andamento de uma dívida que acompanha uma recorrência: a contagem parte do que a pessoa informou em <c>CountDate</c> e soma uma parcela por competência paga depois.</summary>
public sealed record DebtTrackingDto(Guid RecurrenceId, string RecurrenceDescription, RecurrenceStatus RecurrenceStatus, DateOnly CountDate, int PaidSince, int RemainingInstallments);

public sealed record TrackableRecurrenceDto(Guid RecurrenceId, string Description, Guid AccountId, string AccountName, string CategoryPath, decimal Amount, bool IsEstimated, int? OccurrenceCount);

public sealed record TrackDebtInput(Guid? RecurrenceId, DebtInput Debt);

public static class DebtTracking
{
    public const string NoInstallments = "Esta dívida acompanha uma recorrência: as parcelas são as da recorrência e a baixa vem do banco.";
    public const string AlreadyTracked = "Esta recorrência já é acompanhada por uma dívida.";

    /// <summary>Motivo para não acompanhar a recorrência, ou nulo. Só despesa mensal ativa de conta: cada competência paga equivale a uma parcela.</summary>
    public static string? Blocker(FinancialRecurrence r) =>
        r.Type != CategoryType.Expense ? "Só uma despesa pode ser acompanhada como dívida."
        : r.FinancialAccountId is null ? "Recorrência de cartão não pode ser acompanhada como dívida."
        : r.Status != RecurrenceStatus.Active ? "A recorrência precisa estar ativa."
        : r.Frequency != RecurrenceFrequency.Monthly || r.Interval != 1 ? "Só uma recorrência mensal pode ser acompanhada como dívida."
        : null;
}

public sealed partial class FinancialDebtService
{
    /// <summary>Sugestão, nunca conversão automática: a categoria indica financiamento, empréstimo, consórcio ou crediário, mas pode também reunir outras despesas.</summary>
    public async Task<IReadOnlyList<TrackableRecurrenceDto>?> SuggestTrackingAsync(Guid workspaceId, Guid userId, CancellationToken ct) =>
        !await Member(workspaceId, userId, ct) ? null
            : (await repository.ListTrackableAsync(workspaceId, ct)).Where(r => IncomeCommitmentCalculator.IsFinancingCategory(r.CategoryPath)).ToList();

    /// <summary>Cria só o contrato: a recorrência, as previsões e os lançamentos não mudam, então nenhum total muda.</summary>
    public async Task<DebtResult> TrackAsync(Guid workspaceId, Guid userId, TrackDebtInput input, CancellationToken ct)
    {
        if (!await Member(workspaceId, userId, ct)) return new(DebtAccess.NotFound, null, null);
        if (input.RecurrenceId is not { } recurrenceId || await repository.FindRecurrenceAsync(workspaceId, recurrenceId, ct) is not { } recurrence)
            return new(DebtAccess.Invalid, null, new Dictionary<string, string[]> { ["recurrenceId"] = ["Recorrência não encontrada."] });
        if (DebtTracking.Blocker(recurrence) is { } blocker) return new(DebtAccess.Conflict, null, null, blocker);
        var (details, errors) = await Validate(workspaceId, input.Debt with { ResponsibleAccountId = recurrence.FinancialAccountId, InstallmentAmount = null }, ct);
        RequireCounts(input.Debt, errors);
        if (details is null || errors.Count > 0) return new(DebtAccess.Invalid, null, errors);
        var now = time.GetUtcNow();
        var debt = FinancialDebt.CreateTracked(workspaceId, recurrenceId, details, BusinessCalendar.Today(now), now);
        return await repository.TryAddTrackedAsync(debt, ct)
            ? new(DebtAccess.Allowed, await repository.GetAsync(workspaceId, debt.Id, ct), null)
            : new(DebtAccess.Conflict, null, null, DebtTracking.AlreadyTracked);
    }

    private async Task<Dictionary<string, string[]>?> UpdateTrackedAsync(FinancialDebt debt, DebtDetails details, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (details.InstallmentCount is null) errors["installmentCount"] = ["Informe o total de parcelas."];
        if (details.PaidInstallmentCount is null) errors["paidInstallmentCount"] = ["Informe quantas parcelas já foram pagas."];
        if (errors.Count > 0) return errors;
        var now = time.GetUtcNow();
        var current = (await repository.GetAsync(debt.WorkspaceId, debt.Id, ct))?.PaidInstallmentCount ?? 0;
        // Conta e valor são os da recorrência: guardar uma cópia aqui só poderia divergir dela.
        debt.UpdateTracked(details with { InstallmentAmount = null, ResponsibleAccountId = debt.ResponsibleAccountId }, current, BusinessCalendar.Today(now), now);
        return null;
    }

    private static void RequireCounts(DebtInput input, IDictionary<string, string[]> errors)
    {
        if (input.InstallmentCount is null) errors["installmentCount"] = ["Informe o total de parcelas."];
        if (input.PaidInstallmentCount is null) errors["paidInstallmentCount"] = ["Informe quantas parcelas já foram pagas."];
    }
}
