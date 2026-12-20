using Saldo360.Application.Dashboard.Overview;
using Saldo360.Application.Dashboard.PlanActual;
using Saldo360.Domain.Common;
using Saldo360.Domain.Planning;

namespace Saldo360.Application.MonthlyPlan;

/// <summary>
/// Fórmulas do planejamento mensal (T10.2). Tudo é puro (sem banco, rede ou relógio) e é o único lugar onde o planejado é somado:
/// o Dashboard (T10.1), a visão mensal e a de seis meses usam estas mesmas funções, então não há dois totais para o mesmo mês.
/// </summary>
public static class MonthlyPlanCalculator
{
    public static class Sources
    {
        public const string MonthlyPlan = "MonthlyPlan";
        public const string PlannedTransactions = "PlannedTransactions";
        public const string Budget = "Budget";
        public const string AggregateTarget = "AggregateTarget";
    }

    public static class RiskReasons
    {
        /// <summary>O saldo fica negativo, mas cabe no limite do cheque especial.</summary>
        public const string UsesOverdraft = "UsesOverdraft";
        public const string BeyondOverdraftLimit = "BeyondOverdraftLimit";
        /// <summary>O saldo fica negativo e a conta não tem limite cadastrado: não dá para dizer se cabe nele.</summary>
        public const string OverdraftLimitNotInformed = "OverdraftLimitNotInformed";
        public const string CategoryLimitExceeded = "CategoryLimitExceeded";
        public const string ProjectedExpenseAbovePlan = "ProjectedExpenseAbovePlan";
        public const string ResultBelowPlan = "ResultBelowPlan";
        public const string BalanceUnavailable = "BalanceUnavailable";
        public const string IncompleteCoverage = "IncompleteCoverage";
    }

    /// <summary>Fontes ausentes da projeção. Sem elas o fechamento é parcial: ausência de cartões ou de receita futura nunca é ausência de despesa ou de receita.</summary>
    public static class CoverageReasons
    {
        public const string NoCardsRegistered = "NoCardsRegistered";
        public const string IncomeForecastNotConfigured = "IncomeForecastNotConfigured";
        public const string IncomeForecastDismissed = "IncomeForecastDismissed";
        /// <summary>Sem configuração, a receita vem da mediana do faturamento profissional recente: estimativa inferida, nunca garantida.</summary>
        public const string IncomeForecastInferred = "IncomeForecastInferred";
        public const string TaxReserveNotConfigured = "TaxReserveNotConfigured";
        /// <summary>O repasse PJ → PF projetado depende de receita inferida.</summary>
        public const string TransferDependsOnInferredIncome = "TransferDependsOnInferredIncome";
        /// <summary>Há valor a receber com data vencida: continua identificado, mas não entra no caixa de hoje.</summary>
        public const string IncomeReceiptOverdue = "IncomeReceiptOverdue";
        /// <summary>Entrada bancária no mês do recebimento sem pagador reconhecido: não liquida a previsão e pode duplicá-la.</summary>
        public const string IncomeReceiptUnidentified = "IncomeReceiptUnidentified";
        /// <summary>Recebimento vinculado acima do esperado: o valor efetivo é preservado e divergente.</summary>
        public const string IncomeReceiptExceedsForecast = "IncomeReceiptExceedsForecast";
        /// <summary>Mais de uma competência disputa o mesmo recebimento vinculado: a associação não é certa e a projeção é parcial.</summary>
        public const string IncomeReceiptAmbiguous = "IncomeReceiptAmbiguous";

        /// <summary>Há motivo que deixa a projeção parcial. Receber acima do esperado é só informação: o valor efetivo é conhecido e nada fica de fora.</summary>
        public static bool IsComplete(IEnumerable<string> reasons) => reasons.All(r => r == IncomeReceiptExceedsForecast);
    }

    public static class Pendencies
    {
        public const string MovementsInReview = "MovementsInReview";
        public const string ItemizedAboveLimit = "ItemizedAboveLimit";
        public const string HourlyIncomeAboveCalendar = "HourlyIncomeAboveCalendar";
        public const string NoPlan = "NoPlan";
        public const string LineOnInactiveAccount = "LineOnInactiveAccount";
    }

    public static string Cents(decimal value) => PlanActualCalculator.Cents(value);
    public static string? CentsOrNull(decimal? value) => value is { } v ? PlanActualCalculator.Cents(v) : null;

    // ---- Planejado ---------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Totais planejados do mês no escopo. Regras:
    /// <list type="bullet">
    /// <item>Receita = soma das linhas de receita (na conta escolhida: as da conta; em todas as contas: todas, inclusive as sem conta).</item>
    /// <item>Despesa (base de consumo) em todas as contas: por categoria vale o LIMITE quando existir (as linhas da categoria o detalham e não somam de novo);
    /// categorias sem limite e linhas sem categoria somam pelas linhas. Na conta escolhida: só as linhas da conta, pois um limite por categoria é
    /// consolidado (compras de cartão não têm atribuição inequívoca a uma conta) e aparece à parte, com as metas do Orçamento.</item>
    /// <item>Reservas e provisões nunca entram na base de consumo (não são saída bancária): ficam em <c>Reserve</c>.</item>
    /// <item>Transferências planejadas nunca entram em receita nem despesa consolidada.</item>
    /// </list>
    /// Nulo significa "não definido", nunca zero.
    /// </summary>
    public static PlanTotals Planned(PlanFacts facts, Guid? accountId)
    {
        bool InScope(PlanLineFact l) => accountId is null || l.AccountId == accountId;
        var lines = facts.Lines;
        var incomeLines = lines.Where(l => l.Kind == PlanLineKind.Income && InScope(l)).ToList();
        var reserveLines = lines.Where(l => l.Kind == PlanLineKind.Expense && l.Nature == PlanLineNature.Reserve && InScope(l)).ToList();
        var expenseLines = lines.Where(l => l.Kind == PlanLineKind.Expense && l.Nature != PlanLineNature.Reserve && InScope(l)).ToList();
        var transfers = lines.Where(l => l.Kind == PlanLineKind.Transfer && (accountId is null || l.AccountId == accountId || l.DestinationAccountId == accountId)).ToList();

        decimal? expense;
        if (accountId is null)
        {
            var limited = facts.Limits.Select(l => l.CategoryId).ToHashSet();
            var outside = expenseLines.Where(l => l.CategoryId is not { } c || !limited.Contains(c)).Sum(l => l.Amount);
            expense = facts.Limits.Count == 0 && expenseLines.Count == 0 ? null : facts.Limits.Sum(l => l.Amount) + outside;
        }
        else expense = expenseLines.Count == 0 ? null : expenseLines.Sum(l => l.Amount);
        return new(incomeLines.Count == 0 ? null : incomeLines.Sum(l => l.Amount), incomeLines.Count, expense, expenseLines.Count, reserveLines.Sum(l => l.Amount), reserveLines.Count,
            facts.Limits.Count, transfers.Count,
            transfers.Where(t => accountId is null || t.AccountId == accountId).Sum(t => t.Amount), transfers.Where(t => accountId is null || t.DestinationAccountId == accountId).Sum(t => t.Amount));
    }

    /// <summary>
    /// Receita planejada do indicador: o plano mensal, quando definido; senão as previsões do período. As previsões são só os lançamentos já cadastrados,
    /// não o planejamento inteiro do mês: servem de informação e não sustentam percentual, diferença nem resultado planejado.
    /// </summary>
    public static PlannedBase PlannedIncome(PlanTotals plan, PlannedFacts planned) =>
        plan.Income is { } income ? new(income, Sources.MonthlyPlan, true) : PlannedFromTransactions(planned.Income, planned.IncomeCount);

    /// <summary>Previsões cadastradas como planejado: informação parcial, pelo mesmo motivo de <see cref="PlannedIncome"/>.</summary>
    public static PlannedBase PlannedFromTransactions(decimal amount, int count) => count > 0 ? new(amount, Sources.PlannedTransactions, false) : PlannedBase.Undefined;

    /// <summary>
    /// Despesa planejada na base de consumo (FINUX-45). A meta total do Orçamento é a única base que cobre TODO o consumo, então vale primeiro e só ela sustenta
    /// percentual e diferença. Sem ela, as linhas do plano (ou a soma das metas por categoria) cobrem só parte das despesas: o valor aparece como informação.
    /// Meta total, linhas e categorias nunca se somam. Numa conta específica só valem as linhas dela: as metas são do conjunto das contas.
    /// <paramref name="onlyPf"/>: a meta total é das despesas PF; com contas PJ no escopo o consumo medido é maior do que ela cobre, e o percentual sairia inflado.
    /// </summary>
    public static PlannedBase PlannedConsumption(PlanTotals plan, decimal? budgetTarget, decimal? aggregateTarget, bool allAccounts, bool onlyPf)
    {
        if (allAccounts && aggregateTarget is { } aggregate) return new(aggregate, Sources.AggregateTarget, onlyPf);
        if (plan.ExpenseLines > 0 && plan.Expense is { } expense) return new(expense, Sources.MonthlyPlan, false);
        return allAccounts && budgetTarget is > 0m ? new(budgetTarget, Sources.Budget, false) : PlannedBase.Undefined;
    }

    /// <summary>Resultado planejado: só existe quando a receita foi planejada; previsões soltas menos a meta de gastos dariam um prejuízo que ninguém planejou.</summary>
    public static decimal? PlannedResult(PlannedBase income, PlannedBase expense) => income.Complete && income.Amount is { } i && expense.Amount is { } e ? i - e : null;

    /// <summary>Soma das linhas detalhadas de uma categoria com limite (em todas as contas), sem reservas.</summary>
    public static decimal Itemized(PlanFacts facts, Guid categoryId) =>
        facts.Lines.Where(l => l.Kind == PlanLineKind.Expense && l.Nature != PlanLineNature.Reserve && l.CategoryId == categoryId).Sum(l => l.Amount);

    // ---- Dias úteis e receita por hora ------------------------------------------------------------------------------------------------------

    /// <summary>Dias do mês: corridos, de segunda a sexta, os de segunda a sexta cadastrados como feriado/não trabalhado e os dias úteis restantes.</summary>
    public static (int CalendarDays, int Weekdays, int NonWorkingWeekdays, int BusinessDays) CountDays(DateOnly month, IReadOnlySet<DateOnly> nonWorking)
    {
        var days = DateTime.DaysInMonth(month.Year, month.Month);
        int weekdays = 0, excluded = 0;
        for (var day = 1; day <= days; day++)
        {
            var date = new DateOnly(month.Year, month.Month, day);
            if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            weekdays++;
            if (nonWorking.Contains(date)) excluded++;
        }
        return (days, weekdays, excluded, weekdays - excluded);
    }

    /// <summary>Valor esperado = valor/hora × horas por dia × dias faturáveis, em centavos exatos. Nem todo dia útil é faturável: os dias são informados.</summary>
    public static decimal HourlyAmount(decimal hourlyRate, decimal hoursPerDay, int billableDays) =>
        decimal.Round(hourlyRate * hoursPerDay * billableDays, Money.MaxScale, MidpointRounding.AwayFromZero);

    /// <summary><c>workableDays</c>: dias de segunda a sexta que a pessoa não marcou. Feriado do sistema não limita: pode ter sido trabalhado.</summary>
    public static Dictionary<string, string[]> ValidateHourly(decimal? hourlyRate, decimal? hoursPerDay, int? billableDays, int workableDays)
    {
        var errors = new Dictionary<string, string[]>();
        if (hourlyRate is not { } rate || rate <= 0m) errors["hourlyRate"] = ["Informe o valor por hora, maior que zero."];
        else if (Money.Validate(rate, "O valor por hora") is { } rateError) errors["hourlyRate"] = [rateError];
        if (hoursPerDay is not { } hours || hours <= 0m || hours > 24m) errors["hoursPerDay"] = ["Informe as horas por dia, maiores que zero e até 24."];
        else if (decimal.Round(hours, 2) != hours) errors["hoursPerDay"] = ["As horas por dia devem ter no máximo duas casas decimais."];
        if (billableDays is not { } days || days <= 0) errors["billableDays"] = ["Informe a quantidade prevista de dias faturáveis, maior que zero."];
        else if (days > workableDays) errors["billableDays"] = [$"O mês tem {workableDays} dia(s) de segunda a sexta, sem os dias que você cadastrou; os dias faturáveis não podem exceder esse total."];
        return errors;
    }

    // ---- Seis meses ----------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Risco do mês, a partir do que o motor financeiro já decidiu. Alto: o saldo passa do limite do cheque especial. Médio: depende do cheque especial dentro do limite, meta por
    /// categoria excedida, despesa projetada acima da planejada ou (no mês corrente) resultado projetado abaixo do planejado. Desconhecido: saldo ou limite não informado, ou cobertura
    /// incompleta, sem outro sinal (nunca "baixo" sem dados). Baixo: nenhum sinal e cobertura completa. Meses futuros não comparam resultado: a receita ainda não realizada não é inventada,
    /// então o resultado projetado só tem os compromissos conhecidos.
    /// </summary>
    public static (string Level, IReadOnlyList<string> Reasons) Risk(
        MonthBalanceCoverage coverage, bool categoryLimitExceeded, string periodKind, decimal? plannedExpense, decimal projectedExpense, decimal? plannedResult, decimal projectedResult, bool dataComplete)
    {
        var reasons = new List<string>();
        if (coverage.Reason is { } reason) reasons.Add(reason);
        var level = coverage.State switch { FinancialDecisionCalculator.Insufficient => "High", FinancialDecisionCalculator.CoveredWithCredit => "Medium", _ => "Low" };
        void Signal(string signal) { if (level == "Low") level = "Medium"; reasons.Add(signal); }
        if (categoryLimitExceeded) Signal(RiskReasons.CategoryLimitExceeded);
        if (plannedExpense is { } planned && projectedExpense > planned) Signal(RiskReasons.ProjectedExpenseAbovePlan);
        if (periodKind == "Current" && plannedResult is { } result && projectedResult < result) Signal(RiskReasons.ResultBelowPlan);
        if (!dataComplete) reasons.Add(RiskReasons.IncompleteCoverage);
        if (level == "Low" && (coverage.State == FinancialDecisionCalculator.Unavailable || !dataComplete)) level = "Unknown";
        return (level, reasons);
    }

    public static int RiskRank(string level) => level switch { "High" => 3, "Medium" => 2, "Unknown" => 1, _ => 0 };

    /// <summary>
    /// Cobertura das obrigações conhecidas de uma conta no mês, com os mesmos estados e fronteiras do veredito da Visão Geral. O menor saldo é o de qualquer dia que falta, não só o do
    /// fechamento. Saldo negativo sem limite cadastrado não é julgado: faltam dados.
    /// </summary>
    public static MonthBalanceCoverage ObligationsCoverage(decimal? closing, decimal? minimumProjected, decimal? overdraftLimit)
    {
        if (closing is not { } balance) return new(FinancialDecisionCalculator.Unavailable, RiskReasons.BalanceUnavailable);
        var minimum = Math.Min(balance, minimumProjected ?? balance);
        if (minimum < 0m && overdraftLimit is null) return new(FinancialDecisionCalculator.Unavailable, RiskReasons.OverdraftLimitNotInformed);
        var state = FinancialDecisionCalculator.CoverageState(minimum, overdraftLimit);
        return new(state, state switch { FinancialDecisionCalculator.Insufficient => RiskReasons.BeyondOverdraftLimit, FinancialDecisionCalculator.CoveredWithCredit => RiskReasons.UsesOverdraft, _ => null });
    }

    /// <summary>Várias contas: vale a pior, porque o saldo ou o limite de uma não cobre a outra.</summary>
    public static MonthBalanceCoverage Worst(IReadOnlyCollection<MonthBalanceCoverage> accounts) =>
        accounts.Count == 0 ? new(FinancialDecisionCalculator.Unavailable, RiskReasons.BalanceUnavailable) : accounts.MaxBy(a => FinancialDecisionCalculator.Severity(a.State))!;
}
