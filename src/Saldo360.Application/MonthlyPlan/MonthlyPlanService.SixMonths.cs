using Saldo360.Application.Dashboard.PlanActual;
using Saldo360.Application.Accounts;
using Saldo360.Application.Calendar;
using Saldo360.Application.CreditCards.Projection;
using Saldo360.Domain.Accounts;
using Saldo360.Domain.Planning;

namespace Saldo360.Application.MonthlyPlan;

public sealed partial class MonthlyPlanService
{
    // ---- Seis meses ------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// O mês selecionado e os seguintes (seis no total, ou <paramref name="count"/>, até 36 meses desde o mês corrente): planejado (plano mensal), projetado e realizado, na MESMA base de cada mês do Dashboard. Receitas e despesas
    /// realizadas e pendentes vêm da projeção mensal da Agenda (T07.5); o consumo dos cartões, da projeção T09.4. Nada é gravado e nenhuma receita ou despesa é
    /// inventada para meses vazios: mês futuro sem compromissos conhecidos mostra projetado zero.
    /// Todos os blocos leem o mesmo instante do banco: as projeções da conta, da PJ e da PF repetem saldos, cartões e receita prevista.
    /// </summary>
    public Task<MonthlyPlanResult<SixMonthPlanDto>> SixMonthsAsync(Guid workspaceId, Guid userId, string? from, string? scope, Guid? accountId, CancellationToken ct, int? count = null) =>
        consistentReads.RunAsync(() => LoadSixMonthsAsync(workspaceId, userId, from, scope, accountId, count, ct), ct);

    private async Task<MonthlyPlanResult<SixMonthPlanDto>> LoadSixMonthsAsync(Guid workspaceId, Guid userId, string? from, string? scope, Guid? accountId, int? count, CancellationToken ct)
    {
        if (!await IsParticipantAsync(workspaceId, userId, ct)) return MonthlyPlanResult<SixMonthPlanDto>.NotFound;
        var today = Today;
        var first = new DateOnly(today.Year, today.Month, 1);
        if (!string.IsNullOrWhiteSpace(from) && !TryMonth(from, out first)) return MonthlyPlanResult<SixMonthPlanDto>.Invalid("from", "Use uma competência válida no formato yyyy-MM.");
        var monthCount = 6;
        if (count is { } asked)
        {
            if (asked is < 1 or > MaxProjectionMonths) return MonthlyPlanResult<SixMonthPlanDto>.Invalid("months", $"A quantidade de meses deve estar entre 1 e {MaxProjectionMonths}.");
            var ahead = Math.Max(0, (first.Year - today.Year) * 12 + first.Month - today.Month);
            if (ahead >= MaxProjectionMonths) return MonthlyPlanResult<SixMonthPlanDto>.Invalid("from", $"A projeção alcança {MaxProjectionMonths} meses a partir do mês corrente.");
            monthCount = Math.Min(asked, MaxProjectionMonths - ahead);
        }
        var requested = string.IsNullOrWhiteSpace(scope) ? PlanActualScopes.Primary : scope.Trim().ToLowerInvariant();
        if (requested is not (PlanActualScopes.Primary or PlanActualScopes.All or PlanActualScopes.Account)) return MonthlyPlanResult<SixMonthPlanDto>.Invalid("scope", "Use primary, all ou account.");

        var all = await accounts.ListAsync(workspaceId, true, ct);
        var primary = all.FirstOrDefault(a => a.IsPrimary);
        FinancialAccountDto? selected = null;
        if (requested == PlanActualScopes.Account)
        {
            if (accountId is null) return MonthlyPlanResult<SixMonthPlanDto>.Invalid("accountId", "Informe a conta.");
            selected = all.FirstOrDefault(a => a.Id == accountId);
            if (selected is null) return MonthlyPlanResult<SixMonthPlanDto>.NotFound;
        }
        else if (requested == PlanActualScopes.Primary) selected = primary;
        var kind = selected is null ? PlanActualScopes.All : requested == PlanActualScopes.Primary ? PlanActualScopes.Primary : PlanActualScopes.Account;
        IReadOnlyList<Guid>? scopeIds = selected is null ? null : [selected.Id];

        var last = first.AddMonths(monthCount - 1);
        var projection = await monthlyProjection.GetAsync(workspaceId, userId, new(first, monthCount, selected?.Id), ct, today);
        if (projection.NotFound || projection.Projection is null) return projection.Errors is { } errors ? MonthlyPlanResult<SixMonthPlanDto>.Invalid(errors) : MonthlyPlanResult<SixMonthPlanDto>.NotFound;
        var allCards = await cardProjection.ComputeWithBillsAsync(workspaceId, today, ct);
        var cards = allCards.Where(c => selected is null || c.Projection.Card.PayerAccountId == selected.Id).ToList();
        var forecast = await repository.LoadIncomeForecastAsync(workspaceId, first, last.AddMonths(1).AddDays(-1), today, ct);
        var planFacts = await repository.LoadAsync(workspaceId, first, last, ct);
        var planAccounts = await repository.AccountsWithPlanAsync(workspaceId, first, last, ct);

        var onlyPf = all.All(a => a.FinancialScope == Saldo360.Domain.Accounts.FinancialScope.PF);
        // Todas as contas: o risco olha cada conta, como o veredito da Visão Geral. O saldo somado esconderia a conta que passa do limite.
        var byAccount = new Dictionary<Guid, FinancialCalendarMonthlyProjection>();
        if (selected is not null) byAccount[selected.Id] = projection.Projection;
        else foreach (var account in all.Where(a => a.IsActive))
            if ((await monthlyProjection.GetAsync(workspaceId, userId, new(first, monthCount, account.Id), ct, today)).Projection is { } own) byAccount[account.Id] = own;
        var judged = (selected is not null ? [selected] : all.Where(a => byAccount.ContainsKey(a.Id))).ToList();

        var months = new List<PlanMonthDto>(); var minimums = new Dictionary<string, decimal?>();
        decimal? plannedResultSum = 0m; var projectedResultSum = 0m;
        foreach (var m in projection.Projection.Months)
        {
            var key = Key(m.Month);
            var basisFacts = await planActualRepository.LoadBasisAsync(workspaceId, m.Month, scopeIds, ct);
            var slices = cards.Select(c => PlanActualCalculator.Slice(c.Projection, c.Bills, key)).ToList();
            var consumption = PlanActualCalculator.Consumption(m.RealizedExpense, m.CardPayments, m.PendingExpense, m.CreditCardOutstanding, slices, m.PendingBankUncovered);
            var monthFacts = new PlanFacts(planFacts.Lines.Where(l => l.Competence == m.Month).ToList(), planFacts.Limits.Where(l => l.Competence == m.Month).ToList());
            var totals = MonthlyPlanCalculator.Planned(monthFacts, selected?.Id);
            var incomeBase = MonthlyPlanCalculator.PlannedIncome(totals, basisFacts.Planned);
            var expenseBase = MonthlyPlanCalculator.PlannedConsumption(totals, m.BudgetTarget, basisFacts.AggregateTotalExpenses, selected is null, onlyPf);

            var projectedIncome = m.RealizedIncome + m.PendingIncome;
            var projectedExpense = consumption.Realized + consumption.Pending;
            var plannedResult = MonthlyPlanCalculator.PlannedResult(incomeBase, expenseBase);
            var projectedResult = projectedIncome - projectedExpense;
            var realizedResult = m.RealizedIncome - consumption.Realized;
            plannedResultSum = plannedResultSum is { } sum && plannedResult is { } pr ? sum + pr : null;
            projectedResultSum += projectedResult;

            var reasons = new List<string>();
            if (cards.Any(c => c.Projection.CoverageIn(key, today, includeEarlierOpen: true).Reasons.Any(r => r != CardCoverageReasons.MissingPayerAccount))) reasons.Add(PlanActualCalculator.Reasons.CardCoverageIncomplete);
            if (!m.CreditCardProjectionComplete) reasons.Add(PlanActualCalculator.Reasons.CardObligationUnallocated);
            if (!m.DebtProjectionComplete) reasons.Add(PlanActualCalculator.Reasons.DebtCoverageIncomplete);
            if (m.PendingBankAmbiguous > 0m) reasons.Add(PlanActualCalculator.Reasons.PendingBankAmbiguous);
            if (m.UnavailableReason is { } unavailable) reasons.Add(PlanActualCalculator.Reasons.ProjectionUnavailable + ":" + unavailable);
            // Fontes ausentes (PROJ-01): sem cartões cadastrados ou sem previsão de receita aprovada, o fechamento é parcial, nunca "completo".
            if (allCards.Count == 0) reasons.Add(MonthlyPlanCalculator.CoverageReasons.NoCardsRegistered);
            if (!forecast.Effective) reasons.Add(MonthlyPlanCalculator.CoverageReasons.IncomeForecastNotConfigured);
            var complete = reasons.Count == 0;
            var coverage = MonthlyPlanCalculator.Worst(judged.Select(a =>
            {
                var own = byAccount[a.Id].Months[months.Count];
                return MonthlyPlanCalculator.ObligationsCoverage(own.ClosingBalance, own.MinimumProjectedBalance, a.EffectiveOverdraftLimit) with { AccountName = a.Name };
            }).ToList());
            var (risk, riskReasons) = MonthlyPlanCalculator.Risk(coverage, m.BudgetStatus == "Exceeded", m.PeriodKind, expenseBase.Complete ? expenseBase.Amount : null, projectedExpense, plannedResult, projectedResult, complete);
            minimums[key] = m.MinimumProjectedBalance;

            months.Add(new(key, PlanPeriodKind(m.PeriodKind), MonthlyPlanCalculator.CentsOrNull(incomeBase.Amount), incomeBase.Source, MonthlyPlanCalculator.Cents(projectedIncome), MonthlyPlanCalculator.Cents(m.RealizedIncome),
                MonthlyPlanCalculator.CentsOrNull(expenseBase.Amount), expenseBase.Source, MonthlyPlanCalculator.Cents(projectedExpense), MonthlyPlanCalculator.Cents(consumption.Realized),
                totals.ReserveLines > 0 ? MonthlyPlanCalculator.Cents(totals.Reserve) : null, MonthlyPlanCalculator.CentsOrNull(plannedResult), MonthlyPlanCalculator.Cents(projectedResult),
                MonthlyPlanCalculator.Cents(realizedResult), MonthlyPlanCalculator.Cents(m.PendingExpense), MonthlyPlanCalculator.CentsOrNull(m.ClosingBalance), MonthlyPlanCalculator.CentsOrNull(m.MinimumProjectedBalance),
                m.FirstNegativeProjectedDate, m.Status, risk, riskReasons,
                new(complete, coverage.State, reasons, MonthlyPlanCalculator.Cents(m.PendingBankAmbiguous),
                    selected is null && coverage.Reason is not null ? coverage.AccountName : null),
                MonthlyPlanCalculator.Cents(m.PendingDebtExpense), MonthlyPlanCalculator.Cents(m.PendingOrdinaryExpense),
                m.ClosingBalance is { } closing && m.OpeningBalance is { } opening ? MonthlyPlanCalculator.Cents(closing - opening) : null,
                selected is not null && m.ClosingBalance is { } end ? MonthlyPlanCalculator.Cents(OverdraftUse.Used(end)) : null));
        }

        // Só o pior nível presente: um mês que cabe no limite não aparece ao lado do que passa dele.
        var worstRank = months.Max(x => MonthlyPlanCalculator.RiskRank(x.Risk));
        var ranked = months.Where(x => worstRank >= 2 && MonthlyPlanCalculator.RiskRank(x.Risk) == worstRank)
            .OrderBy(x => minimums[x.Competence] ?? decimal.MaxValue).ThenBy(x => x.Competence, StringComparer.Ordinal)
            .Take(3).Select(x => x.Competence).ToList();
        var summary = new SixMonthSummaryDto(ranked, months.Count(x => x.PlannedIncome is null && x.PlannedExpense is null), months.Count(x => MonthlyPlanCalculator.RiskRank(x.Risk) >= 2),
            MonthlyPlanCalculator.CentsOrNull(plannedResultSum), MonthlyPlanCalculator.Cents(projectedResultSum));
        var scopeDto = new PlanActualScopeDto(requested, kind, selected?.Id, selected?.Name, selected?.FinancialScope.ToString(), primary?.Id, primary?.Name,
            requested == PlanActualScopes.Primary && primary is null, PlanActualService.ScopeOptions(all, planAccounts, selected));
        var integrated = await IntegratedAsync(workspaceId, userId, first, last, today, all, allCards, ct, known: byAccount);
        return MonthlyPlanResult<SixMonthPlanDto>.Ok(new(Key(first), Key(last), today, scopeDto, months, summary, integrated));
    }
    /// <summary>A projeção da Agenda chama o mês passado de "Historical"; o contrato do plano (e o cliente) usa Past, Current e Future, como o resto do módulo.</summary>
    private static string PlanPeriodKind(string kind) => kind == "Historical" ? "Past" : kind;
}
