using System.Globalization;
using Saldo360.Api.Authentication;
using Saldo360.Application.Accounts;
using Saldo360.Application.Calendar;
using Saldo360.Application.Transactions;
using Saldo360.Domain.Categories;
using Saldo360.Domain.Common;
using Saldo360.Domain.Transactions;

namespace Saldo360.Api.Calendar;

public static class FinancialCalendarEndpoints
{
    public static IEndpointRouteBuilder MapFinancialCalendarEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/financial-workspaces/{workspaceId:guid}/financial-calendar", List).RequireAuthorization();
        app.MapGet("/api/financial-workspaces/{workspaceId:guid}/financial-calendar/balances", ListBalances).RequireAuthorization();
        app.MapGet("/api/financial-workspaces/{workspaceId:guid}/financial-calendar/monthly-projection", ListMonthlyProjection)
            .RequireAuthorization();
        app.MapGet("/api/financial-workspaces/{workspaceId:guid}/financial-planning/six-months", ListSixMonths).RequireAuthorization();
        return app;
    }

    private static async Task<IResult> ListSixMonths(Guid workspaceId, string? from, Guid? accountId,
        CurrentUser currentUser, FinancialCalendarMonthlyProjectionService projections, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (await currentUser.GetUserIdAsync(cancellationToken) is not { } userId) return Results.Unauthorized();
        var today = BusinessCalendar.Today(clock.GetUtcNow());
        var first = new DateOnly(today.Year, today.Month, 1);
        if (from is not null && (from.Length != 7 || !DateOnly.TryParseExact($"{from}-01", "yyyy-MM-dd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out first)))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["from"] = ["Use uma competência válida no formato yyyy-MM."] });
        var result = await projections.GetAsync(workspaceId, userId, new(first, 6, accountId), cancellationToken, today);
        return result switch
        {
            { NotFound: true } => Results.NotFound(),
            { Errors: { } errors } => Results.ValidationProblem(errors),
            _ => Results.Ok(FinancialCalendarMonthlyProjectionResponse.Create(result.Projection!)),
        };
    }

    private static async Task<IResult> ListMonthlyProjection(
        Guid workspaceId,
        string? from,
        int? months,
        Guid? accountId,
        CurrentUser currentUser,
        FinancialCalendarMonthlyProjectionService projections,
        CancellationToken cancellationToken)
    {
        if (await currentUser.GetUserIdAsync(cancellationToken) is not { } userId)
        {
            return Results.Unauthorized();
        }

        var errors = new Dictionary<string, string[]>();
        DateOnly? firstMonth = null;
        if (string.IsNullOrEmpty(from))
        {
            errors["from"] = ["Informe a competência inicial."];
        }
        else if (from.Length != 7 || !DateOnly.TryParseExact(
            $"{from}-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            errors["from"] = ["Use uma competência válida no formato yyyy-MM."];
        }
        else
        {
            firstMonth = parsed;
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var result = await projections.GetAsync(
            workspaceId,
            userId,
            new FinancialCalendarMonthlyProjectionQuery(firstMonth!.Value, months ?? 6, accountId),
            cancellationToken);
        return result switch
        {
            { NotFound: true } => Results.NotFound(),
            { Errors: { } validationErrors } => Results.ValidationProblem(validationErrors),
            _ => Results.Ok(FinancialCalendarMonthlyProjectionResponse.Create(result.Projection!)),
        };
    }

    /// <summary>
    /// Evolução diária do saldo. Histórico usa somente realizados; hoje e futuro usam a projeção da T06.3.
    /// Sem accountId, consolida todas as contas e elimina transferências internas.
    /// </summary>
    private static async Task<IResult> ListBalances(
        Guid workspaceId,
        string? from,
        string? through,
        Guid? accountId,
        CurrentUser currentUser,
        FinancialCalendarBalanceService balances,
        CancellationToken cancellationToken)
    {
        if (await currentUser.GetUserIdAsync(cancellationToken) is not { } userId)
        {
            return Results.Unauthorized();
        }

        var errors = new Dictionary<string, string[]>();
        var fromDate = ParseRequired(from, "from", "Informe a data inicial.", errors);
        var throughDate = ParseRequired(through, "through", "Informe a data final.", errors);
        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var result = await balances.GetAsync(
            workspaceId,
            userId,
            new FinancialCalendarBalanceQuery(fromDate!.Value, throughDate!.Value, accountId),
            cancellationToken);
        return result switch
        {
            { NotFound: true } => Results.NotFound(),
            { Errors: { } validationErrors } => Results.ValidationProblem(validationErrors),
            _ => Results.Ok(FinancialCalendarBalancesResponse.Create(result.Balances!)),
        };
    }

    /// <summary>
    /// Agenda cronológica inclusiva. from/through são obrigatórios em yyyy-MM-dd; accountId e type
    /// (Income/Expense) são opcionais. Realizações aparecem somente pelo lançamento efetivo.
    /// </summary>
    private static async Task<IResult> List(
        Guid workspaceId,
        string? from,
        string? through,
        Guid? accountId,
        string? type,
        bool? includeTransfers,
        CurrentUser currentUser,
        FinancialCalendarService calendar,
        CancellationToken cancellationToken)
    {
        if (await currentUser.GetUserIdAsync(cancellationToken) is not { } userId)
        {
            return Results.Unauthorized();
        }

        var errors = new Dictionary<string, string[]>();
        var fromDate = ParseRequired(from, "from", "Informe a data inicial.", errors);
        var throughDate = ParseRequired(through, "through", "Informe a data final.", errors);
        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var result = await calendar.ListAsync(
            workspaceId,
            userId,
            new FinancialCalendarQuery(fromDate!.Value, throughDate!.Value, accountId, type, includeTransfers ?? false),
            cancellationToken);
        return result switch
        {
            { NotFound: true } => Results.NotFound(),
            { Errors: { } validationErrors } => Results.ValidationProblem(validationErrors),
            _ => Results.Ok(FinancialCalendarResponse.Create(result.Calendar!)),
        };
    }

    private static DateOnly? ParseRequired(
        string? value,
        string field,
        string requiredMessage,
        Dictionary<string, string[]> errors)
    {
        if (string.IsNullOrEmpty(value))
        {
            errors[field] = [requiredMessage];
            return null;
        }

        return IsoDateQuery.Parse(value, field, errors);
    }
}

public sealed record FinancialCalendarResponse(
    DateOnly From,
    DateOnly Through,
    IReadOnlyList<FinancialCalendarItemResponse> Items,
    FinancialCalendarSummaryResponse Summary)
{
    public static FinancialCalendarResponse Create(FinancialCalendar calendar) =>
        new(
            calendar.From,
            calendar.Through,
            calendar.Items.Select(FinancialCalendarItemResponse.From).ToList(),
            FinancialCalendarSummaryResponse.From(calendar.Summary));
}

public sealed record FinancialCalendarSummaryResponse(
    string RealizedIncome,
    string RealizedExpense,
    string PendingIncome,
    string PendingExpense,
    string OverdueIncome,
    string OverdueExpense)
{
    /// <summary>Devoluções bancárias do período, já abatidas de <c>RealizedExpense</c> e fora de <c>RealizedIncome</c>.</summary>
    public string RealizedRefunds { get; init; } = "0.00";
    /// <summary>Entradas do período que não são receita (categoria marcada): no caixa e em <c>TotalInflows</c>, fora de <c>RealizedIncome</c>.</summary>
    public string RealizedNonRevenue { get; init; } = "0.00";
    /// <summary>Conta PF filtrada: parte de <c>RealizedIncome</c> que é repasse recebido de contas PJ (fora de <c>TransfersReceived</c>).</summary>
    public string RealizedPjRepasse { get; init; } = "0.00";
    /// <summary>Transferências do período, sempre separadas de receitas/despesas (recebidas/enviadas da conta; internas ao conjunto quando não há conta).</summary>
    public string TransfersReceived { get; init; } = "0.00";
    public string TransfersSent { get; init; } = "0.00";
    public string TransfersInternal { get; init; } = "0.00";
    /// <summary>Transferências previstas pendentes da conta no período (aditivo).</summary>
    public string PlannedTransfersReceived { get; init; } = "0.00";
    public string PlannedTransfersSent { get; init; } = "0.00";
    /// <summary>Total de entradas/saídas de caixa realizadas (componentes acima somados no servidor; sem previstos).</summary>
    public string TotalInflows { get; init; } = "0.00";
    public string TotalOutflows { get; init; } = "0.00";

    public static FinancialCalendarSummaryResponse From(FinancialCalendarSummaryDto summary) => new(
        Money.Format(summary.RealizedIncome),
        Money.Format(summary.RealizedExpense),
        Money.Format(summary.PendingIncome),
        Money.Format(summary.PendingExpense),
        Money.Format(summary.OverdueIncome),
        Money.Format(summary.OverdueExpense))
    { RealizedRefunds = Money.Format(summary.RealizedRefunds), RealizedNonRevenue = Money.Format(summary.RealizedNonRevenue), RealizedPjRepasse = Money.Format(summary.RealizedPjRepasse), TransfersReceived = Money.Format(summary.TransfersReceived), TransfersSent = Money.Format(summary.TransfersSent), TransfersInternal = Money.Format(summary.TransfersInternal), PlannedTransfersReceived = Money.Format(summary.PlannedTransfersReceived), PlannedTransfersSent = Money.Format(summary.PlannedTransfersSent), TotalInflows = Money.Format(summary.TotalInflows), TotalOutflows = Money.Format(summary.TotalOutflows) };
}

public sealed record FinancialCalendarBalancesResponse(
    DateOnly From,
    DateOnly Through,
    Guid? AccountId,
    string? OpeningBalance,
    BalanceUnavailableReason? UnavailableReason,
    IReadOnlyList<FinancialCalendarBalanceDayResponse> Days,
    FinancialCalendarBalanceRiskResponse Risk,
    bool CreditCardProjectionComplete = true,
    string? CreditCardOutstanding = null,
    bool DebtProjectionComplete = true,
    string? DebtInstallmentOutstanding = null,
    IReadOnlyList<PendingBankDebitResponse>? PendingBankDebits = null)
{
    public static FinancialCalendarBalancesResponse Create(FinancialCalendarBalances balances) => new(
        balances.From,
        balances.Through,
        balances.AccountId,
        Format(balances.OpeningBalance),
        balances.UnavailableReason,
        balances.Days.Select(FinancialCalendarBalanceDayResponse.From).ToList(),
        FinancialCalendarBalanceRiskResponse.From(balances.Risk),
        balances.CreditCardProjectionComplete,
        Format(balances.CreditCardOutstanding),
        balances.DebtProjectionComplete,
        Format(balances.DebtInstallmentOutstanding),
        (balances.PendingBankDebits ?? []).Select(debit => new PendingBankDebitResponse(
            debit.Id, debit.AccountId, debit.Date, Money.Format(debit.Amount), debit.Description)).ToList())
    {
        ProjectedOverdraftCharges = balances.ProjectedOverdraftCharges.Select(charge => new ProjectedOverdraftChargeResponse(
            charge.AccountId, charge.Kind, charge.Date, Money.Format(charge.Amount), charge.Description, charge.UsageFrom, charge.UsageThrough)).ToList(),
    };

    /// <summary>Juros e IOF estimados do cheque especial com débito no período, já incluídos nas saídas previstas (aditivo).</summary>
    public IReadOnlyList<ProjectedOverdraftChargeResponse> ProjectedOverdraftCharges { get; init; } = [];

    internal static string? Format(decimal? amount) => amount is { } value ? Money.Format(value) : null;
}

public sealed record PendingBankDebitResponse(Guid Id, Guid AccountId, DateOnly Date, string Amount, string Description);

public sealed record ProjectedOverdraftChargeResponse(Guid AccountId, OverdraftChargeKind Kind, DateOnly Date, string Amount, string Description, DateOnly UsageFrom, DateOnly UsageThrough);

public sealed record FinancialCalendarBalanceDayResponse(
    DateOnly Date,
    FinancialCalendarBalanceKind Kind,
    string? Income,
    string? Expense,
    string? TransferIn,
    string? TransferOut,
    string? ClosingBalance,
    bool HasOverduePending,
    bool IsNegative,
    int? ChartPosition,
    BalanceUnavailableReason? UnavailableReason)
{
    public static FinancialCalendarBalanceDayResponse From(FinancialCalendarBalanceDay day) => new(
        day.Date,
        day.Kind,
        FinancialCalendarBalancesResponse.Format(day.Income),
        FinancialCalendarBalancesResponse.Format(day.Expense),
        FinancialCalendarBalancesResponse.Format(day.TransferIn),
        FinancialCalendarBalancesResponse.Format(day.TransferOut),
        FinancialCalendarBalancesResponse.Format(day.ClosingBalance),
        day.HasOverduePending,
        day.IsNegative,
        day.ChartPosition,
        day.UnavailableReason);
}

public sealed record FinancialCalendarBalanceRiskResponse(
    string? MinimumProjectedBalance,
    DateOnly? FirstNegativeProjectedDate,
    string? EndingProjectedBalance,
    /// <summary>O saldo já era negativo antes do primeiro dia projetado (aditivo, FINUX-44).</summary>
    bool AlreadyNegative = false)
{
    public static FinancialCalendarBalanceRiskResponse From(FinancialCalendarBalanceRisk risk) => new(
        FinancialCalendarBalancesResponse.Format(risk.MinimumProjectedBalance),
        risk.FirstNegativeProjectedDate,
        FinancialCalendarBalancesResponse.Format(risk.EndingProjectedBalance),
        risk.AlreadyNegative);
}

public sealed record FinancialCalendarMonthlyProjectionResponse(
    string From,
    IReadOnlyList<FinancialCalendarMonthlyProjectionMonthResponse> Months,
    string Through,
    FinancialPlanningSummary Summary)
{
    public static FinancialCalendarMonthlyProjectionResponse Create(FinancialCalendarMonthlyProjection projection) =>
        new(projection.From.ToString("yyyy-MM", CultureInfo.InvariantCulture),
            projection.Months.Select(FinancialCalendarMonthlyProjectionMonthResponse.From).ToList(),
            projection.Through.ToString("yyyy-MM", CultureInfo.InvariantCulture),
            new(Money.Format(projection.TotalIncome), Money.Format(projection.TotalExpense),
                FinancialCalendarBalancesResponse.Format(projection.LowestClosingBalance),
                projection.LowestBalanceMonth?.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                projection.MonthsOverBudget, projection.MonthsWithNegativeBalance));
}

public sealed record FinancialPlanningSummary(string TotalIncome, string TotalExpense, string? LowestClosingBalance,
    string? LowestBalanceMonth, int MonthsOverBudget, int MonthsWithNegativeBalance);

public sealed record FinancialCalendarMonthlyProjectionMonthResponse(
    string Month,
    string RealizedIncome,
    string RealizedExpense,
    string PendingIncome,
    string PendingExpense,
    string OverdueIncome,
    string OverdueExpense,
    string? OpeningBalance,
    string? ClosingBalance,
    string? MinimumProjectedBalance,
    DateOnly? FirstNegativeProjectedDate,
    BalanceUnavailableReason? UnavailableReason,
    bool CreditCardProjectionComplete = true,
    string? CreditCardOutstanding = null,
    string CardPayments = "0.00",
    string TotalIncome = "0.00",
    string TotalExpense = "0.00",
    string? BudgetTarget = null,
    string? BudgetConsumption = null,
    string BudgetStatus = "NotDefined",
    string PeriodKind = "Future",
    string Status = "WithinKnownCommitments",
    string? FixedExpenses = null,
    bool DebtProjectionComplete = true)
{
    /// <summary>O mês (ou o que falta dele) já começa negativo (aditivo, FINUX-44).</summary>
    public bool AlreadyNegative { get; init; }

    /// <summary>Juros e IOF estimados do cheque especial, já incluídos em <c>PendingExpense</c> (aditivo).</summary>
    public string ProjectedOverdraftCharges { get; init; } = "0.00";

    /// <summary>Os mesmos encargos somados do primeiro mês consultado até este, inclusive (aditivo, FINUX-37).</summary>
    public string AccumulatedOverdraftCharges { get; init; } = "0.00";

    public static FinancialCalendarMonthlyProjectionMonthResponse From(
        FinancialCalendarMonthlyProjectionMonth month) => new(
            month.Month.ToString("yyyy-MM", CultureInfo.InvariantCulture),
            Money.Format(month.RealizedIncome),
            Money.Format(month.RealizedExpense),
            Money.Format(month.PendingIncome),
            Money.Format(month.PendingExpense),
            Money.Format(month.OverdueIncome),
            Money.Format(month.OverdueExpense),
            FinancialCalendarBalancesResponse.Format(month.OpeningBalance),
            FinancialCalendarBalancesResponse.Format(month.ClosingBalance),
            FinancialCalendarBalancesResponse.Format(month.MinimumProjectedBalance),
            month.FirstNegativeProjectedDate,
            month.UnavailableReason,
            month.CreditCardProjectionComplete,
            FinancialCalendarBalancesResponse.Format(month.CreditCardOutstanding), Money.Format(month.CardPayments),
            Money.Format(month.TotalIncome), Money.Format(month.TotalExpense),
            FinancialCalendarBalancesResponse.Format(month.BudgetTarget), FinancialCalendarBalancesResponse.Format(month.BudgetConsumption),
            month.BudgetStatus, month.PeriodKind, month.Status, null, month.DebtProjectionComplete)
        { AlreadyNegative = month.AlreadyNegative, ProjectedOverdraftCharges = Money.Format(month.ProjectedOverdraftCharges), AccumulatedOverdraftCharges = Money.Format(month.AccumulatedOverdraftCharges) };
}

public sealed record FinancialCalendarItemResponse(
    Guid Id,
    FinancialCalendarSource Source,
    FinancialCalendarStatus Status,
    CategoryType Type,
    string Amount,
    DateOnly Date,
    string Description,
    TransactionReferenceDto? Account,
    TransactionReferenceDto? Category,
    string Currency,
    Guid? PlannedTransactionId,
    FinancialTransactionOrigin Origin,
    Guid? RecurrenceId,
    int? OccurrenceNumber,
    DateOnly? ScheduledDate,
    IReadOnlyList<string> AllowedActions)
{
    /// <summary>Transferência prevista que originou o item (Source Transfer, Pendente/Vencido). Nulo nos demais.</summary>
    public Guid? PlannedTransferId { get; init; }

    /// <summary>Despesa fixa: Planned, Reconciled ou NeedsReview. Nulo nos demais itens.</summary>
    public string? ReconciliationStatus { get; init; }
    public string? ActualAmount { get; init; }
    public DateOnly? ActualDate { get; init; }
    public Guid? TransactionId { get; init; }

    /// <summary>Despesa fixa: valor-base da recorrência e origem do valor vigente (Base, Adjustment ou Confirmed). Confirmar não é pagar. Nulos nos demais itens.</summary>
    public string? BaseAmount { get; init; }
    public string? AmountSource { get; init; }
    /// <summary>Origem do valor confirmado: Manual, PluggyAuto (correspondência segura automática) ou ManualLink (vínculo manual). Nulo sem valor confirmado.</summary>
    public string? ConfirmationSource { get; init; }
    /// <summary>Lançamento que quita a competência de uma recorrência sem previsão própria: a recorrência e a competência (yyyy-MM). Nulos nos demais.</summary>
    public Guid? SettledRecurrenceId { get; init; }
    public string? SettledCompetence { get; init; }
    /// <summary>Despesa vencida cujo débito o banco já lista como pendente: a data do débito (futura = agendado; passada = em processamento). Não conta como vencida (status Pending).</summary>
    public DateOnly? BankScheduledDate { get; init; }

    public static FinancialCalendarItemResponse From(FinancialCalendarItemDto item) => new(
        item.Id,
        item.Source,
        item.Status,
        item.Type,
        Money.Format(item.Amount),
        item.Date,
        item.Description,
        item.Account,
        item.Category,
        item.Currency,
        item.PlannedTransactionId,
        item.Origin,
        item.RecurrenceId,
        item.OccurrenceNumber,
        item.ScheduledDate,
        item.AllowedActions) { PlannedTransferId = item.PlannedTransferId, ReconciliationStatus = item.ReconciliationStatus, ActualAmount = item.ActualAmount is { } a ? Money.Format(a) : null, ActualDate = item.ActualDate, TransactionId = item.TransactionId, BaseAmount = item.BaseAmount is { } b ? Money.Format(b) : null, AmountSource = item.AmountSource, SettledRecurrenceId = item.SettledRecurrenceId, SettledCompetence = item.SettledCompetence?.ToString("yyyy-MM"), BankScheduledDate = item.BankScheduledDate, ConfirmationSource = item.ConfirmationSource };
}
