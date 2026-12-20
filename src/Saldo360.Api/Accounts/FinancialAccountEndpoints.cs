using System.Text.Json.Serialization;
using Saldo360.Api.Authentication;
using Saldo360.Application.Accounts;
using Saldo360.Domain.Accounts;
using Saldo360.Domain.Common;

namespace Saldo360.Api.Accounts;

public static class FinancialAccountEndpoints
{
    public static IEndpointRouteBuilder MapFinancialAccountEndpoints(this IEndpointRouteBuilder app)
    {
        var accounts = app.MapGroup("/api/financial-workspaces/{workspaceId:guid}/accounts").RequireAuthorization();
        accounts.MapPost("/", Create).AddEndpointFilter<ValidateCsrfTokenFilter>();
        accounts.MapGet("/", List);
        accounts.MapGet("/flows", Flows);
        accounts.MapGet("/{accountId:guid}", Get);
        accounts.MapPut("/{accountId:guid}", Update).AddEndpointFilter<ValidateCsrfTokenFilter>();
        accounts.MapPut("/{accountId:guid}/primary", SetPrimary).AddEndpointFilter<ValidateCsrfTokenFilter>();
        accounts.MapDelete("/{accountId:guid}/primary", ClearPrimary).AddEndpointFilter<ValidateCsrfTokenFilter>();
        accounts.MapGet("/{accountId:guid}/balance", GetBalance);
        accounts.MapGet("/{accountId:guid}/projection", GetProjection);
        return app;
    }

    /// <summary>Define a conta como a principal do orçamento, substituindo a anterior de forma atômica (só conta bancária ativa).</summary>
    private static async Task<IResult> SetPrimary(
        Guid workspaceId, Guid accountId, CurrentUser currentUser, FinancialAccountService accounts, CancellationToken cancellationToken)
    {
        if (await currentUser.GetUserIdAsync(cancellationToken) is not { } userId)
        {
            return Results.Unauthorized();
        }

        var result = await accounts.SetPrimaryAsync(workspaceId, accountId, userId, cancellationToken);
        return result.Access switch
        {
            AccountAccess.NotFound => Results.NotFound(),
            AccountAccess.Invalid => Results.ValidationProblem(result.Errors!),
            _ => Results.Ok(AccountResponse.From(result.Account!)),
        };
    }

    /// <summary>Remove explicitamente a condição de conta principal. O orçamento fica sem conta principal; nada mais é alterado.</summary>
    private static async Task<IResult> ClearPrimary(
        Guid workspaceId, Guid accountId, CurrentUser currentUser, FinancialAccountService accounts, CancellationToken cancellationToken)
    {
        if (await currentUser.GetUserIdAsync(cancellationToken) is not { } userId)
        {
            return Results.Unauthorized();
        }

        var result = await accounts.ClearPrimaryAsync(workspaceId, accountId, userId, cancellationToken);
        return result.Access switch
        {
            AccountAccess.NotFound => Results.NotFound(),
            AccountAccess.Invalid => Results.ValidationProblem(result.Errors!),
            _ => Results.Ok(AccountResponse.From(result.Account!)),
        };
    }

    /// <summary>
    /// Saldo projetado até <c>through</c> (obrigatório, yyyy-MM-dd, hoje ou futuro): saldo realizado de hoje + previsões
    /// pendentes vencidas e até a data-alvo. Valores como texto decimal exato; indisponível → todos nulos com o motivo.
    /// </summary>
    private static async Task<IResult> GetProjection(
        Guid workspaceId, Guid accountId, string? through, CurrentUser currentUser, FinancialAccountService accounts,
        CancellationToken cancellationToken)
    {
        if (await currentUser.GetUserIdAsync(cancellationToken) is not { } userId)
        {
            return Results.Unauthorized();
        }

        var errors = new Dictionary<string, string[]>();
        var date = IsoDateQuery.Parse(through, "through", errors);
        if (date is null && errors.Count == 0)
        {
            errors["through"] = ["Informe a data-alvo da projeção (yyyy-MM-dd)."];
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var result = await accounts.GetProjectionAsync(workspaceId, accountId, userId, date!.Value, cancellationToken);
        return result.Access switch
        {
            BalanceAccess.NotFound => Results.NotFound(),
            BalanceAccess.Invalid => Results.ValidationProblem(result.Errors!),
            _ => Results.Ok(AccountProjectionResponse.From(result.Projection!)),
        };
    }

    /// <summary>
    /// Saldo realizado no fechamento de <c>asOf</c> (yyyy-MM-dd; padrão: hoje em America/Sao_Paulo). Valores
    /// como texto decimal exato. Indisponível (sem saldo inicial ou antes da referência): totais e saldo nulos.
    /// </summary>
    private static async Task<IResult> GetBalance(
        Guid workspaceId, Guid accountId, string? asOf, CurrentUser currentUser, FinancialAccountService accounts,
        CancellationToken cancellationToken)
    {
        if (await currentUser.GetUserIdAsync(cancellationToken) is not { } userId)
        {
            return Results.Unauthorized();
        }

        var errors = new Dictionary<string, string[]>();
        var date = IsoDateQuery.Parse(asOf, "asOf", errors);
        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var result = await accounts.GetBalanceAsync(workspaceId, accountId, userId, date, cancellationToken);
        return result.Access switch
        {
            BalanceAccess.NotFound => Results.NotFound(),
            BalanceAccess.Invalid => Results.ValidationProblem(result.Errors!),
            _ => Results.Ok(AccountBalanceResponse.From(result.Balance!)),
        };
    }

    private static async Task<IResult> Create(
        Guid workspaceId, CreateAccountRequest? request, CurrentUser currentUser, FinancialAccountService accounts,
        CancellationToken cancellationToken)
    {
        if (await currentUser.GetUserIdAsync(cancellationToken) is not { } userId)
        {
            return Results.Unauthorized();
        }

        var result = await accounts.CreateAsync(workspaceId, userId, ToInput(request), cancellationToken);
        return result.Access switch
        {
            AccountAccess.NotFound => Results.NotFound(),
            AccountAccess.Invalid => Results.ValidationProblem(result.Errors!),
            _ => Results.Created($"/api/financial-workspaces/{workspaceId}/accounts/{result.Account!.Id}", AccountResponse.From(result.Account)),
        };
    }

    /// <summary>Entradas e saídas do mês por conta (receitas/despesas e transferências separadas, mais os totais) e o conjunto de todas as contas. <c>competence</c> = yyyy-MM (padrão: mês atual).</summary>
    private static async Task<IResult> Flows(Guid workspaceId, string? competence, CurrentUser currentUser, FinancialAccountService accounts, TimeProvider time, CancellationToken cancellationToken)
    {
        if (await currentUser.GetUserIdAsync(cancellationToken) is not { } userId) return Results.Unauthorized();
        var month = BusinessCalendar.Today(time.GetUtcNow());
        if (!string.IsNullOrWhiteSpace(competence) && !DateOnly.TryParseExact(competence + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out month))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["competence"] = ["Use uma competência no formato yyyy-MM."] });
        return await accounts.GetFlowsAsync(workspaceId, userId, month, cancellationToken) is { } flows ? Results.Ok(AccountFlowsResponse.Create(flows)) : Results.NotFound();
    }

    /// <summary>Contas ativas; com <c>includeInactive=true</c>, também as desativadas.</summary>
    private static async Task<IResult> List(
        Guid workspaceId, bool? includeInactive, CurrentUser currentUser, FinancialAccountService accounts,
        CancellationToken cancellationToken)
    {
        if (await currentUser.GetUserIdAsync(cancellationToken) is not { } userId)
        {
            return Results.Unauthorized();
        }

        return await accounts.ListAsync(workspaceId, userId, includeInactive ?? false, cancellationToken) is { } list
            ? Results.Ok(list.Select(AccountResponse.From).ToList())
            : Results.NotFound();
    }

    private static async Task<IResult> Get(
        Guid workspaceId, Guid accountId, CurrentUser currentUser, FinancialAccountService accounts,
        CancellationToken cancellationToken)
    {
        if (await currentUser.GetUserIdAsync(cancellationToken) is not { } userId)
        {
            return Results.Unauthorized();
        }

        return await accounts.GetAsync(workspaceId, accountId, userId, cancellationToken) is { } account
            ? Results.Ok(AccountResponse.From(account))
            : Results.NotFound();
    }

    /// <summary>Substitui os campos cadastrais e a situação (isActive obrigatório).</summary>
    private static async Task<IResult> Update(
        Guid workspaceId, Guid accountId, UpdateAccountRequest? request, CurrentUser currentUser,
        FinancialAccountService accounts, CancellationToken cancellationToken)
    {
        if (await currentUser.GetUserIdAsync(cancellationToken) is not { } userId)
        {
            return Results.Unauthorized();
        }

        var input = new AccountInput(
            request?.Name, request?.Institution, request?.Type, request?.FinancialScope, request?.ResponsibleUserId,
            request?.OpeningBalance, request?.OpeningBalanceDate, request?.OverdraftLimit, request?.IsPrimary, request?.ReplacementPrimaryAccountId,
            request?.OverdraftMonthlyRate, request?.OverdraftInterestDay);
        var result = await accounts.UpdateAsync(workspaceId, accountId, userId, input, request?.IsActive, cancellationToken);
        return result.Access switch
        {
            AccountAccess.NotFound => Results.NotFound(),
            AccountAccess.Invalid => Results.ValidationProblem(result.Errors!),
            _ => Results.Ok(AccountResponse.From(result.Account!)),
        };
    }

    private static AccountInput ToInput(CreateAccountRequest? request) =>
        new(request?.Name, request?.Institution, request?.Type, request?.FinancialScope, request?.ResponsibleUserId,
            request?.OpeningBalance, request?.OpeningBalanceDate, request?.OverdraftLimit, request?.IsPrimary,
            OverdraftMonthlyRate: request?.OverdraftMonthlyRate, OverdraftInterestDay: request?.OverdraftInterestDay);
}

/// <summary>
/// Cadastro de conta. Família vem da rota e criador da sessão; campos como workspaceId, createdByUserId,
/// isActive ou currency são recusados (400). Agência, número e credenciais bancárias não existem aqui.
/// Saldo inicial opcional: <c>openingBalance</c> (número JSON, até duas casas) e <c>openingBalanceDate</c>
/// (<c>yyyy-MM-dd</c>, sem horário), juntos ou ambos ausentes/nulos.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateAccountRequest(
    string? Name,
    string? Institution,
    string? Type,
    string? FinancialScope,
    Guid? ResponsibleUserId,
    decimal? OpeningBalance,
    DateOnly? OpeningBalanceDate,
    decimal? OverdraftLimit,
    bool? IsPrimary = null,
    decimal? OverdraftMonthlyRate = null,
    int? OverdraftInterestDay = null);

/// <summary>
/// Edição (substituição completa): os mesmos campos cadastrais mais a situação. Saldo inicial ausente ou nulo
/// remove a configuração. workspaceId e createdByUserId são recusados.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record UpdateAccountRequest(
    string? Name,
    string? Institution,
    string? Type,
    string? FinancialScope,
    Guid? ResponsibleUserId,
    decimal? OpeningBalance,
    DateOnly? OpeningBalanceDate,
    decimal? OverdraftLimit,
    bool? IsActive,
    bool? IsPrimary = null,
    Guid? ReplacementPrimaryAccountId = null,
    decimal? OverdraftMonthlyRate = null,
    int? OverdraftInterestDay = null);

/// <summary>
/// Saldo realizado. Valores monetários como texto decimal exato com duas casas ("1300.00"), nunca number JSON,
/// para não passarem por ponto flutuante no cliente. unavailableReason preenchido ⇔ totais e saldo nulos.
/// </summary>
public sealed record AccountBalanceResponse(
    Guid AccountId,
    DateOnly AsOf,
    string? OpeningBalance,
    DateOnly? OpeningBalanceDate,
    string? TotalIncome,
    string? TotalExpense,
    string? TotalTransferIn,
    string? TotalTransferOut,
    string? Balance,
    BalanceUnavailableReason? UnavailableReason,
    string? OpeningSource = null,
    string? OverdraftLimit = null,
    string? OverdraftUsed = null,
    string? OverdraftAvailable = null,
    string? OverdraftExcess = null,
    string? OverdraftLimitSource = null)
{
    public static AccountBalanceResponse From(AccountBalanceDto dto) => new(
        dto.AccountId,
        dto.AsOf,
        Format(dto.OpeningBalance),
        dto.OpeningBalanceDate,
        Format(dto.TotalIncome),
        Format(dto.TotalExpense),
        Format(dto.TotalTransferIn),
        Format(dto.TotalTransferOut),
        Format(dto.Balance),
        dto.UnavailableReason,
        dto.OpeningSource,
        Format(dto.OverdraftLimit),
        Format(dto.OverdraftUsed),
        Format(dto.OverdraftAvailable),
        Format(dto.OverdraftExcess),
        dto.OverdraftLimitSource);

    private static string? Format(decimal? amount) => amount is { } value ? Money.Format(value) : null;
}

/// <summary>
/// Conta como resposta da API: os mesmos campos do DTO, com <c>openingBalance</c> como texto decimal exato com duas
/// casas ("-1234.56") ou null (não informado, nunca zero). Padrão Money do saldo, lançamentos e transferências.
/// </summary>
public sealed record AccountResponse(
    Guid Id,
    string Name,
    string? Institution,
    AccountType Type,
    FinancialScope FinancialScope,
    AccountResponsibleDto? Responsible,
    string? OpeningBalance,
    DateOnly? OpeningBalanceDate,
    string? OverdraftLimit,
    bool IsActive,
    string Currency,
    DateTimeOffset CreatedAt,
    string Origin = AccountOrigins.Manual,
    AccountIntegrationResponse? Integration = null,
    bool IsPrimary = false,
    string? OverdraftMonthlyRate = null,
    int? OverdraftInterestDay = null)
{
    public static AccountResponse From(FinancialAccountDto dto) => new(
        dto.Id,
        dto.Name,
        dto.Institution,
        dto.Type,
        dto.FinancialScope,
        dto.Responsible,
        dto.OpeningBalance is { } amount ? Money.Format(amount) : null,
        dto.OpeningBalanceDate,
        dto.OverdraftLimit is { } limit ? Money.Format(limit) : null,
        dto.IsActive,
        dto.Currency,
        dto.CreatedAt,
        dto.Origin,
        dto.Integration is { } integration ? AccountIntegrationResponse.From(integration) : null,
        dto.IsPrimary,
        dto.OverdraftMonthlyRate?.ToString("0.00##", System.Globalization.CultureInfo.InvariantCulture),
        dto.OverdraftInterestDay);
}

/// <summary>Integração da conta. <c>observedBalance</c> é o saldo informado pelo banco (texto decimal com duas casas), separado do saldo calculado.</summary>
public sealed record AccountIntegrationResponse(
    Guid LinkId,
    Guid ConnectionId,
    string DisplayName,
    string? InstitutionName,
    string Status,
    DateTimeOffset? LastSyncedAt,
    DateOnly? ImportFrom,
    string? ObservedBalance,
    DateTimeOffset? ObservedAt)
{
    public static AccountIntegrationResponse From(AccountIntegrationDto dto) => new(
        dto.LinkId, dto.ConnectionId, dto.DisplayName, dto.InstitutionName, dto.Status, dto.LastSyncedAt, dto.ImportFrom,
        dto.ObservedBalance is { } balance ? decimal.Round(balance, 2, MidpointRounding.AwayFromZero).ToString("F2", System.Globalization.CultureInfo.InvariantCulture) : null,
        dto.ObservedAt);
}

/// <summary>
/// Saldo projetado. Valores como texto decimal exato com duas casas. projectedBalance = realizedBalance
/// + overdueIncome − overdueExpense + plannedIncome − plannedExpense. unavailableReason preenchido ⇔ todos nulos.
/// </summary>
public sealed record AccountProjectionResponse(
    Guid AccountId,
    DateOnly BaseDate,
    DateOnly Through,
    string? RealizedBalance,
    string? OverdueIncome,
    string? OverdueExpense,
    string? PlannedIncome,
    string? PlannedExpense,
    string? ProjectedBalance,
    BalanceUnavailableReason? UnavailableReason,
    string? CreditCardOutstanding = null,
    bool CreditCardProjectionComplete = true)
{
    public static AccountProjectionResponse From(AccountProjectionDto dto) => new(
        dto.AccountId,
        dto.BaseDate,
        dto.Through,
        Format(dto.RealizedBalance),
        Format(dto.OverdueIncome),
        Format(dto.OverdueExpense),
        Format(dto.PlannedIncome),
        Format(dto.PlannedExpense),
        Format(dto.ProjectedBalance),
        dto.UnavailableReason,
        Format(dto.CreditCardOutstanding),
        dto.CreditCardProjectionComplete);

    private static string? Format(decimal? amount) => amount is { } value ? Money.Format(value) : null;
}

public sealed record AccountFlowResponse(Guid AccountId, string Name, bool IsActive, string Income, string Expense, string TransfersReceived, string TransfersSent, string TotalInflows, string TotalOutflows, string Revenue, string Refunds,
    string NonRevenue, string PjRepasse)
{
    public static AccountFlowResponse From(AccountFlowDto f) => new(f.AccountId, f.Name, f.IsActive, Money.Format(f.Income), Money.Format(f.Expense), Money.Format(f.TransfersReceived),
        Money.Format(f.TransfersSent), Money.Format(f.TotalInflows), Money.Format(f.TotalOutflows), Money.Format(f.Revenue), Money.Format(f.Refunds), Money.Format(f.NonRevenue), Money.Format(f.PjRepasse));
}

public sealed record AccountFlowsResponse(DateOnly From, DateOnly Through, IReadOnlyList<AccountFlowResponse> Accounts, string ConsolidatedIncome, string ConsolidatedExpense, string InternalTransfers, string ConsolidatedRefunds)
{
    public static AccountFlowsResponse Create(AccountFlowsDto f) => new(f.From, f.Through, f.Accounts.Select(AccountFlowResponse.From).ToList(), Money.Format(f.ConsolidatedIncome), Money.Format(f.ConsolidatedExpense), Money.Format(f.InternalTransfers), Money.Format(f.ConsolidatedRefunds));
}
