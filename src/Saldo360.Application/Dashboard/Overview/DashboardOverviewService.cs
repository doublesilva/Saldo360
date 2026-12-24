using Saldo360.Application.Accounts;
using Saldo360.Application.Budgets;
using Saldo360.Application.Calendar;
using Saldo360.Application.Dashboard.PlanActual;
using Saldo360.Application.Goals;
using Saldo360.Application.Pluggy;
using Saldo360.Application.Transactions;
using Saldo360.Application.Transfers;
using Saldo360.Application.Workspaces;
using Saldo360.Domain.Accounts;
using Saldo360.Domain.Categories;
using Saldo360.Domain.Common;
using Saldo360.Domain.Goals;

namespace Saldo360.Application.Dashboard.Overview;

// R01: blocos da Visão Geral que dependem de composição no servidor. Os quatro indicadores principais, a evolução e o orçamento continuam vindo de
// plan-actual, monthly-plan/six-months e budgets; aqui ficam as contas (saldo por conta), os compromissos da Agenda e as metas. Cada bloco tem o seu
// próprio estado: a falha de um não derruba os demais, e "indisponível" nunca vira zero. Valores monetários são texto decimal exato.

/// <summary><c>Balance</c> = saldo calculado pelos lançamentos até hoje; <c>BankBalance</c>/<c>BankObservedAt</c> = saldo informado pelo banco (Pluggy), quando existe.</summary>
public sealed record OverviewAccountDto(
    Guid AccountId, string Name, string Scope, string Type, bool IsPrimary, bool InScope, bool BalanceAvailable, string? Balance, string? UnavailableReason,
    string? BankBalance = null, DateTimeOffset? BankObservedAt = null);

public sealed record OverviewAccountsDto(string State, DateOnly AsOf, IReadOnlyList<OverviewAccountDto> Items);

public sealed record OverviewCommitmentDto(Guid Id, string Source, string Description, DateOnly Date, string Amount, string? AccountName, int DaysFromToday);

public sealed record OverviewCommitmentGroupDto(int Count, string Total, IReadOnlyList<OverviewCommitmentDto> Items);

/// <summary>Despesas pendentes da Agenda. <c>Overdue</c> = vencidas até ontem; <c>Upcoming</c> = de hoje até o fim do horizonte.</summary>
/// <summary>
/// Próximo pagamento de uma fatura: obrigação de CAIXA pelo vencimento (o que ainda falta pagar), não as compras da fatura. <c>Status</c>: Confirmed (total do banco),
/// Provisional (projeção sem fatura fechada) ou AwaitingBankBill (fatura do banco ainda não chegou).
/// </summary>
public sealed record OverviewCardPaymentDto(Guid CardId, string CardName, string? CardScope, string Competence, DateOnly Due, int DaysFromToday, string Obligation, string Paid, string Remaining, string Status, string PaymentState);

/// <summary><c>Total</c> soma só o que falta pagar das próximas faturas listadas; <c>OverdueRemaining</c> é o que falta de faturas já vencidas (por cartão não listado a data).</summary>
public sealed record OverviewCardPaymentsDto(string State, string Total, string OverdueRemaining, int OverdueCards, IReadOnlyList<OverviewCardPaymentDto> Items);

public sealed record OverviewCommitmentsDto(string State, DateOnly AsOf, DateOnly HorizonThrough, int HorizonDays, OverviewCommitmentGroupDto Overdue, OverviewCommitmentGroupDto Upcoming, OverviewCardPaymentsDto? CardPayments = null);

public sealed record OverviewGoalDto(Guid GoalId, string Name, string Priority, string Target, string Allocated, string Remaining, string ProgressPercent, DateOnly? TargetDate, bool Funded);

public sealed record OverviewGoalsDto(string State, int ActiveCount, int CompletedCount, IReadOnlyList<OverviewGoalDto> Items, OverviewEmergencyFundDto? EmergencyFund = null);

public sealed record OverviewEmergencyFundDto(Guid GoalId, string Name, string Allocated, string Target, int? TargetMonths = null, string? TargetBasis = null);

/// <summary>
/// Uma meta do mês e o que ela consumiu (R03). <c>Group</c> = Category, FixedExpenses ou AllCards. Cada meta é lida separadamente: as perspectivas
/// contam os mesmos gastos e nunca são somadas num total global. <c>Reasons</c> explica dados incompletos (EstimatedCompetence, UndefinedNature, NoCards).
/// </summary>
public sealed record OverviewBudgetTargetDto(Guid TargetId, string Group, Guid? CategoryId, string Name, string Planned, string Consumed, string Pending, string Projected, string Available,
    string AvailableProjected, string Exceeded, string? Percent, string Status, string ProjectedStatus, string State, IReadOnlyList<string> Reasons);

/// <summary>Resumo das metas de categoria (que não se sobrepõem, então a soma é válida); fixas e cartões ficam à parte.</summary>
public sealed record OverviewBudgetCategoriesDto(int Count, string? Planned, string? Consumed, int ExceededCount, int ApproachingCount, IReadOnlyList<OverviewBudgetTargetDto> Targets);

public sealed record OverviewBudgetDto(string State, bool HasBudget, Guid? BudgetId, string Competence, OverviewBudgetTargetDto? Fixed, OverviewBudgetTargetDto? Cards, OverviewBudgetCategoriesDto Categories);

/// <summary>Últimos lançamentos efetivos do mês selecionado (até hoje), sem pagamentos de fatura: as compras do cartão não são contadas duas vezes.</summary>
public sealed record OverviewRecentItemDto(Guid Id, string Type, string Amount, DateOnly Date, string Description, string? CategoryName, string AccountName, bool AwaitingClassification);

public sealed record OverviewRecentDto(string State, DateOnly From, DateOnly Through, int TotalCount, IReadOnlyList<OverviewRecentItemDto> Items);

/// <summary>Lançamentos do banco ainda sem categoria definida. Não tem relação com a sincronização: é uma fila de classificação.</summary>
public sealed record OverviewClassificationDto(string State, int NeedsReview, int NotEvaluated);

/// <summary>
/// Transferências entre contas do orçamento no mês (R: manter separados Receitas, Entradas por transferência, Saídas por transferência e Devoluções). Nunca entram em receitas
/// nem em despesas. Com uma conta no escopo: <c>Received</c>/<c>Sent</c> daquela conta, linhas por conta de origem/destino (<c>Direction</c> Received ou Sent). No consolidado:
/// <c>Received</c> = <c>Sent</c> = total movimentado entre contas, <c>Net</c> = 0, linhas por par (<c>Direction</c> Between).
/// </summary>
public sealed record OverviewTransferLineDto(string Direction, string Counterpart, string? Counterpart2, string Amount, int Count);

/// <summary>
/// <c>ExternalIncome</c>/<c>ExternalExpenses</c> = Receitas e Despesas do mês (o mesmo realizado dos indicadores, sem transferências). <c>TotalInflows</c> = ExternalIncome + Received e
/// <c>TotalOutflows</c> = ExternalExpenses + Sent, mostrados sempre separados dos componentes. <c>Available</c> = soma dos saldos conhecidos das contas do escopo (nulo se nenhum é conhecido).
/// No consolidado Received = Sent, então as transferências internas não alteram o fluxo líquido (TotalInflows - TotalOutflows = ExternalIncome - ExternalExpenses).
/// </summary>
public sealed record OverviewTransfersDto(string State, string Received, string Sent, string Net, int Count, IReadOnlyList<OverviewTransferLineDto> Items,
    string? ExternalIncome = null, string? ExternalExpenses = null, string? TotalInflows = null, string? TotalOutflows = null, string? Available = null, string? InternalMoved = null,
    string? Refunds = null, string? CashExpenses = null,
    /// <summary>Com uma conta PF no escopo: quanto da receita (<c>ExternalIncome</c>) é repasse recebido de contas PJ, já fora de <c>Received</c>. Nulo no consolidado.</summary>
    string? ReceivedFromPj = null,
    /// <summary>Entradas do mês classificadas numa categoria que não é receita (resgate, crédito do cartão para Pix): no caixa, fora de <c>ExternalIncome</c>.</summary>
    string? NonRevenue = null);

public sealed record OverviewQualityBlockDto(string State, IReadOnlyList<string> Reasons);

public sealed record OverviewQualityDto(string Competence, string ScopeKind, Guid? ScopeAccountId, DateOnly AsOf, DateTimeOffset CalculatedAt,
    IReadOnlyDictionary<string, OverviewQualityBlockDto> Blocks);

public sealed record DashboardOverviewDto(string Competence, DateOnly AsOf, string ScopeKind, Guid? ScopeAccountId, OverviewAccountsDto Accounts, OverviewCommitmentsDto Commitments, OverviewGoalsDto Goals,
    OverviewBudgetDto Budget, OverviewRecentDto Recent, OverviewClassificationDto Classification, OverviewTransfersDto? Transfers = null, OverviewCashFlowDto? CashFlow = null,
    FinancialDecisionDto? Decision = null, BudgetControlDto? BudgetControl = null, ExpenseDistributionDto? ExpenseDistribution = null, BudgetControlDto? PfBudgetControl = null, OverviewMonthlyResultDto? MonthlyResult = null,
    OverviewQualityDto? Quality = null, PlanActualDashboardDto? PlanActual = null, OverviewEssentialsDto? Essentials = null, OverviewIncomeCommitmentDto? IncomeCommitment = null);

public sealed partial class DashboardOverviewService(
    IFinancialWorkspaceRepository workspaces,
    FinancialAccountService accountService,
    FinancialCalendarService calendar,
    FinancialGoalService goalService,
    FinancialGoalAllocationService allocationService,
    FinancialBudgetExecutionService budgetExecution,
    EffectiveBudgetService effectiveBudgets,
    Saldo360.Application.CreditCards.Projection.CardProjectionService cardProjection,
    FinancialTransactionService transactionService,
    Saldo360.Application.Dashboard.PlanActual.PlanActualService planActual,
    IPluggyCategorizationService categorization,
    IFinancialTransferRepository transferRepository,
    Saldo360.Application.Accounts.Reconciliation.AccountBalanceReconciliationService reconciliation,
    IOverdraftRecoveryRepository recoveryRepository,
    FinancialCalendarBalanceService calendarBalances,
    IPlanActualRepository planBasis,
    Saldo360.Application.MonthlyPlan.IMonthlyPlanRepository monthlyPlan,
    IFinancialBudgetExecutionRepository budgetFacts,
    Saldo360.Application.Categories.IFinancialCategoryRepository categoryRepository,
    Saldo360.Application.CreditCards.IFinancialCreditCardRepository cardRepository,
    Saldo360.Application.CreditCards.Projection.ICardFactsSharing cardFacts,
    IAccountListSharing accountLists,
    Saldo360.Application.MonthlyPlan.IIncomeForecastSharing incomeForecasts,
    IRequestReadSharing repeatedReads,
    EssentialSpendingService essentialSpending,
    TimeProvider time,
    RequestTimings? requestTimings = null,
    ICalendarSnapshotSharing? calendarSnapshots = null,
    IFinancialPlannedTransferRepository? plannedTransferRepository = null)
{
    private IFinancialPlannedTransferRepository PlannedTransfers => plannedTransferRepository
        ?? throw new InvalidOperationException("Transferências previstas indisponíveis neste serviço.");

    public const int HorizonDays = 30;
    public const int MaxItems = 5;
    public const int MaxGoals = 4;
    public const int MaxRecent = 6;
    private const int OverdueLookbackDays = 366;

    // Plano × Realizado já calculado nesta chamada: o mesmo (competência, escopo, conta) alimenta resultado mensal, transferências, competência, controle de orçamento e distribuição.
    // O serviço é por requisição e somente leitura; a memória é zerada no início de cada leitura pública, então nunca atravessa duas leituras.
    private Dictionary<(Guid Workspace, Guid User, string Month, string Scope, Guid? Account), Task<PlanActualResult<PlanActualDashboardDto>>> _planMemo = [];

    private Task<PlanActualResult<PlanActualDashboardDto>> PlanOnceAsync(Guid workspaceId, Guid userId, string month, string? scope, Guid? accountId, CancellationToken ct)
    {
        var normalized = string.IsNullOrWhiteSpace(scope) ? PlanActualScopes.Primary : scope.Trim().ToLowerInvariant();
        var key = (workspaceId, userId, month, normalized, normalized == PlanActualScopes.Account ? accountId : null);
        if (_planMemo.TryGetValue(key, out var task)) return task;
        // A conta principal pedida como "conta" tem os mesmos números do escopo "principal" já calculado (só o rótulo do escopo muda): quem pede por conta
        // (recuperação do cheque especial, soma do orçamento PF) lê só os números, então reaproveita o cálculo em vez de refazer o Plano × Realizado.
        if (normalized == PlanActualScopes.Account && accountId is not null && accountId == _primaryAccountId
            && _planMemo.TryGetValue((workspaceId, userId, month, PlanActualScopes.Primary, null), out var primary)) return primary;
        return _planMemo[key] = planActual.GetAsync(workspaceId, userId, month, scope, accountId, ct);
    }

    /// <summary>Conta principal desta requisição (a mesma que o Plano × Realizado resolve para o escopo "principal").</summary>
    private Guid? _primaryAccountId;

    /// <summary>Competência, escopo e conta validados (ou o erro a devolver). Mesma regra para o <c>overview</c> e para a distribuição completa das despesas.</summary>
    private sealed record Resolution(string? Month, string? Requested, FinancialAccountDto? Selected, string? Kind, IReadOnlyList<FinancialAccountDto> All, DateOnly Today,
        (PlanActualAccess Access, IDictionary<string, string[]>? Errors)? Error = null);

    private async Task<Resolution> ResolveAsync(Guid workspaceId, Guid userId, string? competence, string? scope, Guid? accountId, CancellationToken ct)
    {
        _planMemo = []; // toda leitura pública começa por aqui: a memória de cálculos nunca atravessa duas leituras
        var today = BusinessCalendar.Today(time.GetUtcNow());
        Resolution Fail(PlanActualAccess access, IDictionary<string, string[]>? errors = null) => new(null, null, null, null, [], today, (access, errors));
        Resolution Bad(string field, string message) => Fail(PlanActualAccess.Invalid, new Dictionary<string, string[]> { [field] = [message] });
        if (await workspaces.GetOwnerRoleAsync(workspaceId, userId, ct) is null) return Fail(PlanActualAccess.NotFound);
        var month = $"{today.Year:0000}-{today.Month:00}";
        if (!string.IsNullOrWhiteSpace(competence))
        {
            if (competence.Length != 7 || competence[4] != '-' || !int.TryParse(competence[..4], out var y) || !int.TryParse(competence[5..], out var m) || y is < 2000 or > 2100 || m is < 1 or > 12)
                return Bad("competence", "Use uma competência válida no formato yyyy-MM.");
            month = competence;
        }

        var requested = string.IsNullOrWhiteSpace(scope) ? PlanActualScopes.Primary : scope.Trim().ToLowerInvariant();
        if (requested is not (PlanActualScopes.Primary or PlanActualScopes.All or PlanActualScopes.Account)) return Bad("scope", "Use primary, all ou account.");

        var all = await accountService.ListAsync(workspaceId, userId, includeInactive: false, ct);
        if (all is null) return Fail(PlanActualAccess.NotFound);
        FinancialAccountDto? selected = null;
        if (requested == PlanActualScopes.Account)
        {
            if (accountId is null) return Bad("accountId", "Informe a conta.");
            // A conta pode estar inativa: ainda é uma escolha válida de escopo (o plano e o realizado dela continuam consultáveis).
            selected = all.FirstOrDefault(a => a.Id == accountId) ?? (await accountService.ListAsync(workspaceId, userId, includeInactive: true, ct))?.FirstOrDefault(a => a.Id == accountId);
            if (selected is null) return Fail(PlanActualAccess.NotFound);
        }
        else if (requested == PlanActualScopes.Primary) selected = all.FirstOrDefault(a => a.IsPrimary);
        var kind = selected is null ? PlanActualScopes.All : requested == PlanActualScopes.Primary ? PlanActualScopes.Primary : PlanActualScopes.Account;
        return new(month, requested, selected, kind, all, today);
    }

    public async Task<PlanActualResult<DashboardOverviewDto>> GetAsync(Guid workspaceId, Guid userId, string? competence, string? scope, Guid? accountId, CancellationToken ct)
    {
        using var sharedAccountReads = accountLists.Begin();
        using var sharedIncomeForecasts = incomeForecasts.Begin();
        // Os blocos leem o mesmo retrato de saldos (mesma conta, período e data) várias vezes: cada recorte vai ao banco uma vez nesta requisição.
        using var sharedCalendarSnapshots = calendarSnapshots?.Begin();
        // Faturas, Plano × Realizado, vencido agendado e orçamento PF leem os fatos de todos os cartões: uma leitura por requisição.
        using var sharedCardFacts = cardFacts.Begin();
        // Obrigações fixas, camadas do orçamento e conciliação se repetem entre os blocos: voltam ao banco só se algo foi gravado durante a montagem.
        using var sharedRepeatedReads = repeatedReads.Begin();
        var resolved = await ResolveAsync(workspaceId, userId, competence, scope, accountId, ct);
        if (resolved.Error is { } error) return new(error.Access, null, error.Errors);
        var (month, requested, selected, kind, all, today) = (resolved.Month!, resolved.Requested!, resolved.Selected, resolved.Kind!, resolved.All, resolved.Today);
        _primaryAccountId = all.FirstOrDefault(a => a.IsPrimary)?.Id;

        var accounts = await TimedAsync("accounts", () => BuildAccountsAsync(workspaceId, userId, all, selected, today, ct));
        var commitments = await TimedAsync("commitments", () => BuildCommitmentsAsync(workspaceId, userId, selected?.Id, today, ct));
        commitments = commitments with { CardPayments = await TimedAsync("cardPayments", () => BuildCardPaymentsAsync(workspaceId, userId, selected?.Id, today, ct)) };
        var goals = await TimedAsync("goals", () => BuildGoalsAsync(workspaceId, userId, ct));
        var essentials = await TimedAsync("essentials", () => BuildEssentialsAsync(workspaceId, userId, today, goals, ct));
        var budget = await TimedAsync("budget", () => BuildBudgetAsync(workspaceId, userId, month, ct));
        var recent = await TimedAsync("recent", () => BuildRecentAsync(workspaceId, userId, month, selected?.Id, today, ct));
        var classification = await TimedAsync("classification", () => BuildClassificationAsync(workspaceId, ct));
        var transfers = await TimedAsync("transfers", () => BuildTransfersAsync(workspaceId, userId, month, requested, selected?.Id, accounts, ct));
        var byCompetence = await TimedAsync("competence", () => BuildCompetenceAsync(workspaceId, userId, month, requested, selected?.Id, ct));
        var cashFlow = await TimedAsync("cashFlow", () => BuildCashFlowAsync(workspaceId, userId, month, selected?.Id, today, byCompetence, ct));
        var decision = await TimedAsync("decision", () => BuildDecisionAsync(workspaceId, month, selected, all, kind, today, cashFlow, ct));
        var budgetControl = await TimedAsync("budgetControl", () => BuildBudgetControlAsync(workspaceId, userId, month, requested, selected, kind, today, budget, classification, decision, ct));
        // Orçamento PF: independe da conta bancária escolhida (todas as contas PF pelo FinancialScope, inclusive as inativas que têm histórico), nunca o consolidado, que também tem PJ.
        var pfBudgetControl = await TimedAsync("pfBudgetControl", async () => await BuildBudgetControlAsync(workspaceId, userId, month, PlanActualScopes.All, null, "pf", today, budget, classification, null, ct, (await accountService.ListAsync(workspaceId, userId, includeInactive: true, ct) ?? all).Where(a => a.FinancialScope == Saldo360.Domain.Accounts.FinancialScope.PF).ToList()));
        var distribution = await TimedAsync("distribution", () => BuildExpenseDistributionAsync(workspaceId, userId, month, requested, selected?.Id, ExpenseDistributionCalculator.OverviewTop, ct));
        var (monthlyResult, sharedPlan) = await TimedAsync("monthlyResult", () => BuildMonthlyResultAsync(workspaceId, userId, month, requested, selected?.Id, transfers, decision, cashFlow, ct));
        var incomeCommitment = await TimedAsync("incomeCommitment", async () => await BuildIncomeCommitmentAsync(await IndicatorScopeAsync(workspaceId, userId, resolved, ct), ct));
        var quality = new OverviewQualityDto(month, kind, selected?.Id, today, time.GetUtcNow(), new Dictionary<string, OverviewQualityBlockDto>
        {
            ["accounts"] = DescribeQuality(accounts.State, "AccountBalanceCoverage"),
            ["commitments"] = DescribeQuality(commitments.State, "AgendaCoverage"),
            ["cardPayments"] = DescribeQuality(commitments.CardPayments?.State, "CardPaymentCoverage"),
            ["goals"] = DescribeQuality(goals.State, "GoalCoverage"),
            ["budget"] = DescribeQuality(budget.State, "BudgetCoverage"),
            ["recent"] = DescribeQuality(recent.State, "TransactionCoverage"),
            ["classification"] = DescribeQuality(classification.State, "ClassificationCoverage"),
            ["transfers"] = DescribeQuality(transfers.State, "TransferCoverage"),
            ["cashFlow"] = DescribeQuality(cashFlow?.State, "CashFlowCoverage", CashFlowQualityReasons(cashFlow)),
            ["reconciliation"] = DescribeQuality(cashFlow?.Reconciliation.Status switch
            {
                "Verified" => "Complete",
                null or "NotVerifiable" => "Unavailable",
                _ => "Partial",
            }, "ReconciliationCoverage", cashFlow?.Reconciliation.Reasons),
            ["monthlyResult"] = DescribeQuality(monthlyResult?.State, "MonthlyResultCoverage", monthlyResult?.Reasons),
            ["balanceBridge"] = DescribeQuality(monthlyResult?.Bridge.State, "BalanceBridgeCoverage", monthlyResult?.Bridge.Reasons),
        });
        return PlanActualResult<DashboardOverviewDto>.Ok(new(month, today, kind, selected?.Id, accounts, commitments, goals, budget, recent, classification, transfers, cashFlow, decision, budgetControl, distribution, pfBudgetControl, monthlyResult, quality, sharedPlan, essentials, incomeCommitment));
    }

    private readonly RequestTimings timings = requestTimings ?? new();

    /// <summary>Tempo de cada bloco da Visão Geral e das leituras feitas por eles nesta requisição (cabeçalho Server-Timing): mostra onde o tempo vai sem expor dado financeiro.</summary>
    public IReadOnlyList<(string Name, double Milliseconds)> Timings => timings.Entries;

    private Task<T> TimedAsync<T>(string block, Func<Task<T>> build) => timings.MeasureAsync(block, build);

    private static OverviewQualityBlockDto DescribeQuality(string? state, string reason, IReadOnlyList<string>? reasons = null) => state switch
    {
        "Complete" => new("Complete", []),
        "Partial" => new("Partial", reasons is { Count: > 0 } ? reasons : [reason]),
        _ => new("Unavailable", reasons is { Count: > 0 } ? reasons : [reason]),
    };

    private static IReadOnlyList<string> CashFlowQualityReasons(OverviewCashFlowDto? cashFlow)
    {
        if (cashFlow is null) return [];
        var reasons = new List<string>();
        if (cashFlow.AccountCount == 0) reasons.Add("NoAccountsInScope");
        if (cashFlow.OpeningMissing.Count > 0) reasons.Add("OpeningBalanceUnavailable");
        if (cashFlow.IdentityHolds == false) reasons.Add("CashFlowIdentityMismatch");
        if (!cashFlow.SnapshotConsistent) reasons.Add("TransferSnapshotMismatch");
        return reasons;
    }

    /// <summary>Resultado mensal (caixa × orçamento) a partir do plan-actual do mesmo escopo; indisponível (nulo) se a leitura falhar, nunca zerado.</summary>
    private async Task<(OverviewMonthlyResultDto? Result, PlanActualDashboardDto? Plan)> BuildMonthlyResultAsync(Guid workspaceId, Guid userId, string month, string requestedScope, Guid? accountId, OverviewTransfersDto transfers, FinancialDecisionDto? decision, OverviewCashFlowDto? cashFlow, CancellationToken ct)
    {
        PlanActualDashboardDto? dashboard = null;
        try
        {
            var plan = await PlanOnceAsync(workspaceId, userId, month, requestedScope, accountId, ct);
            dashboard = plan.Value;
            if (dashboard is null) return (null, null);
            FinancialCalendarBalanceSnapshot? snapshot = null;
            var mixedDates = cashFlow?.BankPosition.Accounts.Select(a => a.AsOfDate).Distinct().Skip(1).Any() == true;
            if (!mixedDates && dashboard.PeriodKind != "Past" && decision?.Context.BankPositionDate is not null)
            {
                var last = DateOnly.ParseExact(month + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture).AddMonths(1).AddDays(-1);
                snapshot = (await calendarBalances.ReadSnapshotAsync(workspaceId, accountId, last, dashboard.AsOf, ct))?.Snapshot;
            }
            return (MonthlyResultCalculator.Build(dashboard, transfers, decision, snapshot, cashFlow?.Reconciliation, mixedDates), dashboard);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return (null, dashboard);
        }
    }

    private async Task<OverviewTransfersDto> BuildTransfersAsync(Guid workspaceId, Guid userId, string month, string requestedScope, Guid? accountId, OverviewAccountsDto accounts, CancellationToken ct)
    {
        // Conjunto selecionado: a conta escolhida ou, no consolidado, TODAS as contas do orçamento (inclusive inativas com movimentação), para que uma transferência
        // entre contas do mesmo orçamento seja sempre interna e neutralizada.
        var workspaceAccounts = (await accountService.ListAsync(workspaceId, userId, includeInactive: true, ct)) ?? [];
        var selected = accountId is null ? workspaceAccounts.Select(a => a.Id).ToHashSet() : new HashSet<Guid> { accountId.Value };
        // Repasse PJ → PF (TransferPerspective.IsPfIncome): na conta PF sozinha, o recebido de contas PJ do orçamento (inclusive inativas) é receita da PF, já somado
        // pelo plano em ExternalIncome; sai de Received para não contar duas vezes. ReceivedFromPj informa quanto da receita é repasse.
        var pfSingle = accountId is { } single && workspaceAccounts.FirstOrDefault(a => a.Id == single)?.FinancialScope == FinancialScope.PF;
        var repasseSources = pfSingle ? workspaceAccounts.Where(a => a.FinancialScope == FinancialScope.PJ).Select(a => a.Id).ToHashSet() : [];
        var flows = await BuildTransferFlowsAsync(workspaceId, month, selected, ct, repasseSources);
        if (flows.State != "Complete") return flows;
        string? external = null, expenses = null, inflows = null, outflows = null, available = null, refunds = null, cashExpenses = null, nonRevenue = null;
        var inScope = accounts.Items.Where(a => a.InScope && a.BalanceAvailable && a.Balance is not null).ToList();
        if (inScope.Count > 0) available = Money.Format(inScope.Sum(a => decimal.Parse(a.Balance!, System.Globalization.CultureInfo.InvariantCulture)));
        try
        {
            var plan = await TimedAsync("planActual", () => PlanOnceAsync(workspaceId, userId, month, requestedScope, accountId, ct));
            if (plan.Value is { } dashboard)
            {
                var parse = (string v) => decimal.Parse(v, System.Globalization.CultureInfo.InvariantCulture);
                external = Money.Format(parse(dashboard.Income.Realized)); expenses = Money.Format(parse(dashboard.Expenses.Consumption.Realized));
            }
            // Totais de CAIXA, com a mesma definição da tela Contas e do saldo: todos os créditos e todos os débitos efetivos da conta (devoluções e estornos entram como
            // crédito/débito de caixa, mas aparecem à parte e NUNCA como receita econômica), mais as transferências que cruzam o conjunto.
            var first = new DateOnly(int.Parse(month[..4]), int.Parse(month[5..]), 1);
            var cash = await TimedAsync("transfers.accountFlows", () => accountService.GetFlowsAsync(workspaceId, userId, first, ct));
            if (cash is not null)
            {
                var chosen = cash.Accounts.Where(a => selected.Contains(a.AccountId)).ToList();
                // No consolidado o repasse (receita só na conta PF sozinha) é transferência interna e sai dos créditos.
                var credits = chosen.Sum(a => a.Income - (pfSingle ? 0m : a.PjRepasse)); var debits = chosen.Sum(a => a.Expense);
                inflows = Money.Format(credits + decimal.Parse(flows.Received, System.Globalization.CultureInfo.InvariantCulture));
                outflows = Money.Format(debits + decimal.Parse(flows.Sent, System.Globalization.CultureInfo.InvariantCulture));
                cashExpenses = Money.Format(debits);
            }
            var agenda = await CalendarOnceAsync(workspaceId, userId, new(first, first.AddMonths(1).AddDays(-1), accountId, null), ct);
            if (agenda.Calendar is { } calendarData)
            {
                refunds = Money.Format(calendarData.Summary.RealizedRefunds);
                nonRevenue = Money.Format(calendarData.Summary.RealizedNonRevenue);
            }
        }
        catch (Exception) when (!ct.IsCancellationRequested) { /* os totais ficam nulos; as transferências continuam exibidas */ }
        return flows with { ExternalIncome = external, ExternalExpenses = expenses, TotalInflows = inflows, TotalOutflows = outflows, Available = available, Refunds = refunds, CashExpenses = cashExpenses, NonRevenue = nonRevenue };
    }

    /// <summary>
    /// Transferências do mês pela perspectiva do conjunto de contas selecionado (<see cref="TransferPerspective"/>): as que entram no conjunto são ENTRADAS, as que saem são SAÍDAS e as que
    /// ficam dentro dele são neutralizadas (só informativas em <c>InternalMoved</c>). Receitas e despesas externas nunca incluem transferências.
    /// </summary>
    private async Task<OverviewTransfersDto> BuildTransferFlowsAsync(Guid workspaceId, string month, IReadOnlySet<Guid> selected, CancellationToken ct, IReadOnlySet<Guid>? repasseSources = null)
    {
        var zero = Money.Format(0m);
        try
        {
            var first = new DateOnly(int.Parse(month[..4]), int.Parse(month[5..]), 1);
            var items = await LoadTransfersAsync(workspaceId, first, first.AddMonths(1).AddDays(-1), ct);
            var classified = items.Select(t => (Transfer: t, Relation: TransferPerspective.Classify(t.SourceAccount.Id, t.DestinationAccount.Id, selected)))
                .Where(x => x.Relation != TransferRelation.Outside).ToList();
            var repasse = classified.Where(x => x.Relation == TransferRelation.Inbound && repasseSources is not null && repasseSources.Contains(x.Transfer.SourceAccount.Id))
                .Select(x => x.Transfer).ToList();
            classified = classified.Where(x => !repasse.Contains(x.Transfer)).ToList();
            var inbound = classified.Where(x => x.Relation == TransferRelation.Inbound).Select(x => x.Transfer).ToList();
            var outbound = classified.Where(x => x.Relation == TransferRelation.Outbound).Select(x => x.Transfer).ToList();
            var internalMoves = classified.Where(x => x.Relation == TransferRelation.Internal).Select(x => x.Transfer).ToList();
            var lines = inbound.GroupBy(t => t.SourceAccount.Name).Select(g => new OverviewTransferLineDto("Received", g.Key, null, Money.Format(g.Sum(t => t.Amount)), g.Count()))
                .Concat(outbound.GroupBy(t => t.DestinationAccount.Name).Select(g => new OverviewTransferLineDto("Sent", g.Key, null, Money.Format(g.Sum(t => t.Amount)), g.Count())))
                .Concat(internalMoves.GroupBy(t => (From: t.SourceAccount.Name, To: t.DestinationAccount.Name))
                    .Select(g => new OverviewTransferLineDto("Between", g.Key.From, g.Key.To, Money.Format(g.Sum(t => t.Amount)), g.Count())))
                .OrderBy(l => l.Direction, StringComparer.Ordinal).ThenBy(l => l.Counterpart, StringComparer.CurrentCultureIgnoreCase).ThenBy(l => l.Counterpart2, StringComparer.CurrentCultureIgnoreCase).ToList();
            var received = inbound.Sum(t => t.Amount); var sent = outbound.Sum(t => t.Amount);
            return new("Complete", Money.Format(received), Money.Format(sent), Money.Format(received - sent), classified.Count, lines, InternalMoved: Money.Format(internalMoves.Sum(t => t.Amount)),
                ReceivedFromPj: repasseSources is { Count: > 0 } ? Money.Format(repasse.Sum(t => t.Amount)) : null);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return new("Unavailable", zero, zero, zero, 0, []);
        }
    }

    private readonly Dictionary<(Guid Workspace, DateOnly First, DateOnly Last), Task<List<FinancialTransferDto>>> _transfersMemo = [];
    private readonly Dictionary<(Guid Workspace, Guid User, FinancialCalendarQuery Query), Task<FinancialCalendarResult>> _calendarMemo = [];

    /// <summary>Transferências do período lidas uma vez por requisição: o bloco de transferências e o fluxo de caixa usam o mesmo retrato.</summary>
    private Task<List<FinancialTransferDto>> LoadTransfersAsync(Guid workspaceId, DateOnly first, DateOnly last, CancellationToken ct)
    {
        var key = (workspaceId, first, last);
        if (!_transfersMemo.TryGetValue(key, out var task)) _transfersMemo[key] = task = TimedAsync("transfers.read", () => ReadTransfersAsync(workspaceId, first, last, ct));
        return task;
    }

    /// <summary>Agenda do mês lida uma vez por requisição (devoluções e entradas que não são receita vêm do mesmo resumo).</summary>
    private Task<FinancialCalendarResult> CalendarOnceAsync(Guid workspaceId, Guid userId, FinancialCalendarQuery query, CancellationToken ct)
    {
        var key = (workspaceId, userId, query);
        if (!_calendarMemo.TryGetValue(key, out var task)) _calendarMemo[key] = task = TimedAsync("agenda.month", () => calendar.ListAsync(workspaceId, userId, query, ct));
        return task;
    }

    private async Task<List<FinancialTransferDto>> ReadTransfersAsync(Guid workspaceId, DateOnly first, DateOnly last, CancellationToken ct)
    {
        var items = new List<FinancialTransferDto>();
        for (var page = 1; page <= 20; page++)
        {
            var result = await transferRepository.ListAsync(workspaceId, new(first, last, null, false, page, 100), ct);
            items.AddRange(result.Items);
            if (items.Count >= result.TotalCount || result.Items.Count == 0) break;
        }
        return items;
    }

    /// <summary>Orçamento por competência (receitas classificadas × despesas por competência, cartão no mês da fatura): bloco independente do caixa.</summary>
    private async Task<OverviewCompetenceDto> BuildCompetenceAsync(Guid workspaceId, Guid userId, string month, string requestedScope, Guid? accountId, CancellationToken ct)
    {
        try
        {
            var plan = await PlanOnceAsync(workspaceId, userId, month, requestedScope, accountId, ct);
            if (plan.Value is not { } dashboard) return new(null, null, null);
            var income = Num(dashboard.Income.Realized); var expenses = Num(dashboard.Expenses.Consumption.Realized);
            return new(Money.Format(income), Money.Format(expenses), Money.Format(income - expenses));
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return new(null, null, null);
        }
    }

    private async Task<OverviewAccountsDto> BuildAccountsAsync(Guid workspaceId, Guid userId, IReadOnlyList<FinancialAccountDto> all, FinancialAccountDto? selected, DateOnly today, CancellationToken ct)
    {
        var items = new List<OverviewAccountDto>();
        var failed = false;
        IReadOnlyDictionary<Guid, Saldo360.Application.Accounts.Reconciliation.BankReferenceDto> bank;
        try
        {
            bank = (await ReconciliationOverviewAsync(workspaceId, ct)).Accounts.Where(a => a.Bank is not null).ToDictionary(a => a.AccountId, a => a.Bank!);
        }
        catch (Exception) when (!ct.IsCancellationRequested) { bank = new Dictionary<Guid, Saldo360.Application.Accounts.Reconciliation.BankReferenceDto>(); }
        foreach (var account in all.OrderByDescending(a => a.IsPrimary).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            string? balance = null, reason = null;
            try
            {
                var result = await accountService.GetBalanceAsync(workspaceId, account.Id, userId, null, ct);
                if (result.Access == BalanceAccess.Allowed && result.Balance is { } dto)
                {
                    if (dto.Balance is { } value) balance = Money.Format(value);
                    else reason = dto.UnavailableReason?.ToString() ?? "Unavailable";
                }
                else reason = "Unavailable";
            }
            catch (Exception) when (!ct.IsCancellationRequested) { reason = "Unavailable"; failed = true; }
            var observed = bank.GetValueOrDefault(account.Id);
            items.Add(new(account.Id, account.Name, account.FinancialScope.ToString(), account.Type.ToString(), account.IsPrimary, selected is null || selected.Id == account.Id, balance is not null, balance, reason,
                observed?.Amount, observed?.ObservedAt));
        }
        return new(failed ? "Partial" : "Complete", today, items);
    }

    // A posição do banco é lida uma vez por requisição: as contas e o fluxo de caixa da Visão Geral mostram a mesma observação.
    private (Guid WorkspaceId, Task<Saldo360.Application.Accounts.Reconciliation.ReconciliationOverviewDto> Read)? reconciliationOverview;

    private Task<Saldo360.Application.Accounts.Reconciliation.ReconciliationOverviewDto> ReconciliationOverviewAsync(Guid workspaceId, CancellationToken ct)
    {
        if (reconciliationOverview is { } cached && cached.WorkspaceId == workspaceId) return cached.Read;
        var read = reconciliation.BuildOverviewAsync(workspaceId, ct);
        reconciliationOverview = (workspaceId, read);
        return read;
    }

    private async Task<OverviewCommitmentsDto> BuildCommitmentsAsync(Guid workspaceId, Guid userId, Guid? accountId, DateOnly today, CancellationToken ct)
    {
        var through = today.AddDays(HorizonDays);
        var empty = new OverviewCommitmentGroupDto(0, Money.Format(0m), []);
        try
        {
            var result = await calendar.ListAsync(workspaceId, userId, new(today.AddDays(-OverdueLookbackDays), through, accountId, "Expense"), ct);
            if (result.Calendar is null) return new("Unavailable", today, through, HorizonDays, empty, empty);
            var pending = result.Calendar.Items.Where(i => i.Type == CategoryType.Expense && i.Status is FinancialCalendarStatus.Pending or FinancialCalendarStatus.Overdue).ToList();
            // Vencida com débito já no banco: entra entre os próximos, na data agendada (ou hoje, se o pagamento está em processamento). Não está atrasada.
            DateOnly When(FinancialCalendarItemDto i) => i.CashDate(today);
            OverviewCommitmentGroupDto Group(IEnumerable<FinancialCalendarItemDto> source)
            {
                var list = source.OrderBy(When).ThenBy(i => i.Description, StringComparer.CurrentCultureIgnoreCase).ThenBy(i => i.Id).ToList();
                return new(list.Count, Money.Format(list.Sum(i => i.Amount)),
                    list.Take(MaxItems).Select(i => new OverviewCommitmentDto(i.Id, i.Source.ToString(), i.Description, When(i), Money.Format(i.Amount), i.Account?.Name, When(i).DayNumber - today.DayNumber)).ToList());
            }
            return new("Complete", today, through, HorizonDays, Group(pending.Where(i => When(i) < today)), Group(pending.Where(i => When(i) >= today)));
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return new("Unavailable", today, through, HorizonDays, empty, empty);
        }
    }

    /// <summary>
    /// Próxima fatura a pagar de cada cartão ativo, pela mesma projeção de Cartões e da Agenda (nada é recalculado aqui). Com uma conta escolhida, só os cartões que ela
    /// paga. A obrigação é a fatura pelo vencimento; as compras individuais continuam sendo consumo do orçamento e não entram como saídas bancárias.
    /// </summary>
    private async Task<OverviewCardPaymentsDto> BuildCardPaymentsAsync(Guid workspaceId, Guid userId, Guid? accountId, DateOnly today, CancellationToken ct)
    {
        var empty = new OverviewCardPaymentsDto("Unavailable", Money.Format(0m), Money.Format(0m), 0, []);
        try
        {
            var result = await cardProjection.InvoiceOverviewAsync(workspaceId, userId, null, ct);
            if (result.Value is null) return empty;
            var cards = result.Value.Cards.Where(card => accountId is null || card.Payer?.AccountId == accountId).ToList();
            var items = cards.Where(card => card.NextDue is not null).Select(card =>
            {
                var invoice = card.NextDue!;
                var status = invoice.AwaitingBankBill ? "AwaitingBankBill" : invoice.Provisional ? "Provisional" : "Confirmed";
                return new OverviewCardPaymentDto(card.CardId, card.Name, card.Scope, invoice.Competence, invoice.Due, invoice.Due.DayNumber - today.DayNumber, invoice.Obligation, invoice.Paid, invoice.Remaining, status, invoice.PaymentState);
            }).OrderBy(item => item.Due).ThenBy(item => item.CardName, StringComparer.CurrentCultureIgnoreCase).ToList();
            var parse = (string value) => decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
            var overdue = cards.Select(card => parse(card.OverdueRemaining)).ToList();
            return new("Complete", Money.Format(items.Sum(item => parse(item.Remaining))), Money.Format(overdue.Sum()), overdue.Count(value => value > 0m), items);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return empty;
        }
    }

    private async Task<OverviewGoalsDto> BuildGoalsAsync(Guid workspaceId, Guid userId, CancellationToken ct)
    {
        try
        {
            var (items, notFound) = await goalService.ListAsync(workspaceId, userId, includeArchived: false, ct);
            if (notFound || items is null) return new("Unavailable", 0, 0, []);
            var active = items.Where(g => g.Status == FinancialGoalStatus.Active).ToList();
            var ordered = active.OrderByDescending(g => g.Priority).ThenBy(g => g.TargetDate ?? DateOnly.MaxValue).ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            var emergencyGoal = ordered.FirstOrDefault(g => g.GoalType == FinancialGoalType.EmergencyFund);
            OverviewEmergencyFundDto? emergency = null;
            var visible = new List<OverviewGoalDto>();
            foreach (var goal in ordered.Take(MaxGoals))
            {
                var progress = await allocationService.ProgressAsync(workspaceId, goal.Id, userId, ct);
                if (progress is null) continue;
                if (goal.Id == emergencyGoal?.Id) emergency = new(goal.Id, goal.Name, Money.Format(progress.AllocatedAmount), Money.Format(progress.TargetAmount), goal.TargetMonths, goal.TargetBasis);
                visible.Add(new(goal.Id, goal.Name, goal.Priority.ToString(), Money.Format(progress.TargetAmount), Money.Format(progress.AllocatedAmount), Money.Format(progress.RemainingToTarget),
                    progress.ProgressPercentage.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture), goal.TargetDate, progress.IsFunded));
            }
            if (emergencyGoal is not null && !ordered.Take(MaxGoals).Any(g => g.Id == emergencyGoal.Id)
                && await allocationService.ProgressAsync(workspaceId, emergencyGoal.Id, userId, ct) is { } emergencyProgress)
                emergency = new(emergencyGoal.Id, emergencyGoal.Name, Money.Format(emergencyProgress.AllocatedAmount), Money.Format(emergencyProgress.TargetAmount), emergencyGoal.TargetMonths, emergencyGoal.TargetBasis);
            return new("Complete", active.Count, items.Count(g => g.Status == FinancialGoalStatus.Completed), visible, emergency);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return new("Unavailable", 0, 0, []);
        }
    }

    private static OverviewBudgetCategoriesDto NoCategories() => new(0, null, null, 0, 0, []);

    /// <summary>
    /// T12.1: o orçamento do mês vem das metas EFETIVAS (exceção da competência, padrão vigente ou registro mensal histórico) e da execução calculada sobre elas: os mesmos limites da página
    /// Orçamento e da projeção. Ler nunca cria um orçamento mensal.
    /// </summary>
    private async Task<OverviewBudgetDto> BuildBudgetAsync(Guid workspaceId, Guid userId, string month, CancellationToken ct)
    {
        try
        {
            var first = new DateOnly(int.Parse(month[..4]), int.Parse(month[5..]), 1);
            var effective = await effectiveBudgets.BuildAsync(workspaceId, first, ct);
            var defined = effective.Targets.Where(t => t.Amount is not null && t.Target != nameof(Saldo360.Domain.Budgets.BudgetRuleTarget.TotalExpenses)).ToList();
            if (defined.Count == 0) return new("Complete", false, effective.BudgetId, month, null, null, NoCategories());
            var execution = await budgetExecution.GetByCompetenceAsync(workspaceId, first, userId, ct);
            if (execution is null) return new("Unavailable", true, effective.BudgetId, month, null, null, NoCategories());
            var byId = defined.ToDictionary(t => t.Id);
            var targets = execution.Targets.Where(t => byId.ContainsKey(t.TargetId)).Select(t => ToOverviewTarget(byId[t.TargetId], t)).ToList();
            var categories = targets.Where(t => t.Group == nameof(Saldo360.Domain.Budgets.BudgetTargetGroupingType.Category))
                .OrderByDescending(t => SeverityRank(t.Status)).ThenByDescending(t => t.Percent is not null && decimal.TryParse(t.Percent, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : -1m)
                .ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            var summary = execution.Categories;
            return new("Complete", true, effective.BudgetId, month,
                targets.FirstOrDefault(t => t.Group == nameof(Saldo360.Domain.Budgets.BudgetTargetGroupingType.FixedExpenses)),
                targets.FirstOrDefault(t => t.Group == nameof(Saldo360.Domain.Budgets.BudgetTargetGroupingType.AllCards)),
                new(categories.Count, categories.Count == 0 ? null : Money.Format(summary.Planned), categories.Count == 0 ? null : Money.Format(summary.Consumed),
                    summary.ExceededCount, summary.ApproachingCount + summary.ReachedCount, categories));
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return new("Unavailable", false, null, month, null, null, NoCategories());
        }
    }

    private static OverviewBudgetTargetDto ToOverviewTarget(EffectiveTargetDto target, FinancialBudgetTargetExecutionDto run)
    {
        var amounts = run.Amounts;
        var reasons = new List<string>();
        if (run.Coverage is { } coverage)
        {
            if (coverage.EstimatedCompetenceCount > 0) reasons.Add("EstimatedCompetence");
            if (coverage.UndefinedNatureCount > 0) reasons.Add("UndefinedNature");
            if (coverage.NoCards) reasons.Add("NoCards");
        }
        var state = reasons.Contains("NoCards") ? "Unavailable" : reasons.Count > 0 ? "Partial" : "Complete";
        var invariant = System.Globalization.CultureInfo.InvariantCulture;
        return new(target.Id, run.GroupingType.ToString(), target.CategoryId, target.Name, Money.Format(amounts.Planned), Money.Format(amounts.Consumed),
            Money.Format(amounts.Committed), Money.Format(amounts.ProjectedConsumption), Money.Format(amounts.Available), Money.Format(amounts.AvailableProjected),
            Money.Format(amounts.ExceededAmount), amounts.ConsumptionPercentage is { } p ? p.ToString("0.0", invariant) : null, run.Status.ToString(), run.ProjectedStatus.ToString(), state, reasons);
    }

    private static int SeverityRank(string status) => status switch { "Exceeded" => 3, "LimitReached" => 2, "ApproachingLimit" => 1, _ => 0 };

    private async Task<OverviewRecentDto> BuildRecentAsync(Guid workspaceId, Guid userId, string month, Guid? accountId, DateOnly today, CancellationToken ct)
    {
        var first = new DateOnly(int.Parse(month[..4]), int.Parse(month[5..]), 1);
        var through = first.AddMonths(1).AddDays(-1);
        if (through > today) through = today;
        if (first > through) return new("Complete", first, first, 0, []); // mês futuro: ainda não há lançamentos efetivos
        try
        {
            var result = await transactionService.ListAsync(workspaceId, userId, new(first, through, accountId, null, null, false, 1, MaxRecent, ExcludeInvoicePayments: true), ct);
            if (result.Page is null) return new("Unavailable", first, through, 0, []);
            var items = result.Page.Items.Select(t => new OverviewRecentItemDto(t.Id, t.Type.ToString(), Money.Format(t.Amount), t.TransactionDate, t.Description, t.Category?.Path, t.Account.Name,
                t.Category is null || t.CategoryNeedsReview)).ToList();
            return new("Complete", first, through, result.Page.TotalCount, items);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return new("Unavailable", first, through, 0, []);
        }
    }

    private async Task<OverviewClassificationDto> BuildClassificationAsync(Guid workspaceId, CancellationToken ct)
    {
        try
        {
            var counts = (await categorization.GetOverviewAsync(workspaceId, ct)).Counts;
            return new("Complete", counts.NeedsReview, counts.NotEvaluated);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return new("Unavailable", 0, 0);
        }
    }
}
