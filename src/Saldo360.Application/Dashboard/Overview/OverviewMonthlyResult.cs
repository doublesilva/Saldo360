using System.Globalization;
using Saldo360.Application.Calendar;
using Saldo360.Application.Dashboard.PlanActual;
using Saldo360.Domain.Common;

namespace Saldo360.Application.Dashboard.Overview;

// T14.3: resultado mensal da Visão Geral. Só compõe leituras que já existem (plan-actual, transferências do mês e decisão financeira): nenhuma regra de orçamento, cartão, transferência
// ou recuperação é recalculada aqui. Duas perspectivas separadas: CAIXA (entradas − saídas de dinheiro; o pagamento da fatura é saída, as compras que a compõem não) e ORÇAMENTÁRIA
// (receitas − consumo da competência; o pagamento da fatura não é novo consumo). Valores nulos significam indisponível, nunca zero.

/// <summary><c>Realized</c> nulo em mês futuro (nada foi realizado ainda). <c>Projected</c> = realizado + pendente.</summary>
public sealed record MonthlyAmountsDto(string? Realized, string? Pending, string? Projected);

/// <summary>Parte de um total. <c>Side</c>: Inflow/Outflow. <c>Status</c>: Realized/Pending. <c>Target</c>: onde conferir a origem (Calendar, Entries, Cards).</summary>
public sealed record MonthlyComponentDto(string Code, string Side, string Status, string Amount, string Target);

/// <summary>Resultado pela perspectiva orçamentária: receitas − consumo da competência. Não é resultado de caixa.</summary>
public sealed record MonthlyBudgetResultDto(string? Income, string? Consumption, string? Realized, string? Projected, string? ProjectedIncome = null, string? ProjectedConsumption = null);

/// <summary>
/// Ponte do saldo observado ao fechamento projetado. <c>Unreconciled</c> é a diferença que os dados existentes não explicam: é exibida como está, nunca absorvida por um ajuste.
/// <c>State</c>: Complete (a ponte fecha), Partial (não fecha ou falta dado) ou Unavailable.
/// </summary>
public sealed record MonthlyBridgeDto(string State, string? ObservedBalance, DateOnly? ObservedDate, string? InflowsAfter, string? OutflowsAfter, string? ProjectedClosing, string? Unreconciled, IReadOnlyList<string> Reasons,
    IReadOnlyList<MonthlyBridgeEntryDto>? Entries = null, string? BankDifferenceAtCutoff = null);

public sealed record MonthlyBridgeEntryDto(DateOnly Date, string Status, string Income, string Expense, string TransferIn, string TransferOut,
    string? AutomaticTransferIn = null, string? AutomaticTransferOut = null);

/// <summary>
/// Limite do cheque especial no escopo: contratado, utilizado, disponível (nunca negativo) e utilização percentual (uma casa; nulo sem limite). Limite disponível não é saldo próprio.
/// <c>ProjectedUsed</c>/<c>ProjectedAvailable</c> = no fechamento da competência; nulos quando a projeção não é confiável. Só existe quando a conta tem limite contratado.
/// <c>EstimatedCharges</c> = juros e IOF estimados com débito ainda por vir na competência, já somados nas saídas previstas; nulo sem taxa cadastrada ou sem encargo estimado.
/// </summary>
public sealed record MonthlyOverdraftDto(string ContractedLimit, string Used, string Available, string? UtilizationPercent, bool ExceedsLimit, string? ProjectedUsed, string? ProjectedAvailable, string? ProjectedPercent,
    string? EstimatedCharges = null);

/// <summary>
/// <c>Highlight</c>: Realized (mês passado) ou Projected (mês corrente e futuro). <c>Status</c> do resultado destacado: Positive, Negative, Neutral ou Unavailable.
/// <c>TransfersReceived</c>/<c>TransfersSent</c> só existem com uma conta no escopo; no consolidado as transferências internas são neutras.
/// </summary>
public sealed record OverviewMonthlyResultDto(string State, string PeriodKind, string Highlight, string Status, MonthlyAmountsDto Inflows, MonthlyAmountsDto Outflows, MonthlyAmountsDto Result,
    string? TransfersReceived, string? TransfersSent, IReadOnlyList<MonthlyComponentDto> Components, MonthlyBudgetResultDto Budget, MonthlyBridgeDto Bridge, IReadOnlyList<string> Reasons, MonthlyOverdraftDto? Overdraft = null,
    ExpenseBasisBridgeDto? ExpenseBasis = null);

public sealed record ExpenseBasisBridgeDto(string CashExpenses, string Consumption, string CardCash, string CardConsumption, string Difference,
    string RemainingDifference, string AmbiguousBankDebits, bool Partial);

public static class MonthlyResultCalculator
{
    private static decimal Num(string value) => decimal.Parse(value, CultureInfo.InvariantCulture);
    private static string Fmt(decimal value) => Money.Format(decimal.Round(value, Money.MaxScale, MidpointRounding.AwayFromZero));

    public static OverviewMonthlyResultDto Build(PlanActualDashboardDto plan, OverviewTransfersDto? transfers, FinancialDecisionDto? decision, FinancialCalendarBalanceSnapshot? snapshot = null,
        OverviewReconciliationDto? reconciliation = null, bool mixedDates = false)
    {
        var future = plan.PeriodKind == "Future";
        var past = plan.PeriodKind == "Past";
        var reasons = new List<string>();
        if (plan.Income.State != PlanActualStates.Complete || plan.Expenses.CashFlow.State != PlanActualStates.Complete) reasons.Add("PlanPartial");

        // Transferências só alteram o caixa de uma conta. No consolidado elas se anulam (o servidor já classifica pela perspectiva do conjunto selecionado).
        var single = plan.Scope.Kind != PlanActualScopes.All;
        decimal received = 0m, sent = 0m;
        string? receivedText = null, sentText = null;
        if (single && !future)
        {
            if (transfers is { State: "Complete" }) { received = Num(transfers.Received); sent = Num(transfers.Sent); receivedText = transfers.Received; sentText = transfers.Sent; }
            else reasons.Add("TransfersUnavailable");
        }

        var income = plan.Income; var cash = plan.Expenses.CashFlow;
        var pendingIn = past ? 0m : plan.Situation.PendingTransferIn;
        var pendingOut = past ? 0m : plan.Situation.PendingTransferOut;
        var inflows = new MonthlyAmountsDto(future ? null : Fmt(Num(income.Realized) + received), Fmt(Num(income.Pending) + pendingIn), Fmt(Num(income.Projected) + received + pendingIn));
        var outflows = new MonthlyAmountsDto(future ? null : Fmt(Num(cash.Realized) + sent), Fmt(Num(cash.Pending) + pendingOut), Fmt(Num(cash.Projected) + sent + pendingOut));
        var result = new MonthlyAmountsDto(future ? null : Fmt(Num(inflows.Realized!) - Num(outflows.Realized!)), Fmt(Num(inflows.Pending!) - Num(outflows.Pending!)), Fmt(Num(inflows.Projected!) - Num(outflows.Projected!)));

        var components = new List<MonthlyComponentDto>
        {
            new("IncomeRealized", "Inflow", "Realized", income.Realized, "Entries"),
            new("IncomePending", "Inflow", "Pending", income.Pending, "Calendar"),
        };
        if (received != 0m) components.Add(new("TransfersReceived", "Inflow", "Realized", Fmt(received), "Entries"));
        if (pendingIn != 0m) components.Add(new("PendingTransfersReceived", "Inflow", "Pending", Fmt(pendingIn), "Calendar"));
        foreach (var component in cash.Components)
        {
            // PendingBankAmbiguous fica de fora: pode já estar na agenda e não entra no total, então não pode virar parcela.
            var (status, target) = component.Code switch
            {
                "BankExpenses" or "CardInvoicePayments" => ("Realized", "Entries"),
                "PendingPlanned" or "PendingBank" => ("Pending", "Calendar"),
                "PendingCardInvoices" => ("Pending", "Cards"),
                _ => ((string?)null, (string?)null),
            };
            if (status is null || target is null) continue;
            components.Add(new(component.Code, "Outflow", status, component.Amount, target));
        }
        if (sent != 0m) components.Add(new("TransfersSent", "Outflow", "Realized", Fmt(sent), "Entries"));
        if (pendingOut != 0m) components.Add(new("PendingTransfersSent", "Outflow", "Pending", Fmt(pendingOut), "Calendar"));

        var consumption = plan.Expenses.Consumption;
        var budget = new MonthlyBudgetResultDto(income.Realized, consumption.Realized, future ? null : Fmt(Num(income.Realized) - Num(consumption.Realized)),
            Fmt(Num(income.Projected) - Num(consumption.Projected)), income.Projected, consumption.Projected);

        var highlighted = past ? result.Realized : result.Projected;
        var status2 = highlighted is null ? "Unavailable" : Num(highlighted) > 0m ? "Positive" : Num(highlighted) < 0m ? "Negative" : "Neutral";
        return new(reasons.Count == 0 ? "Complete" : "Partial", plan.PeriodKind, past ? "Realized" : "Projected", status2, inflows, outflows, result, receivedText, sentText, components, budget,
            Bridge(plan, decision, past, snapshot, reconciliation, mixedDates), reasons, Overdraft(plan, snapshot), CompareExpenseBasis(cash, consumption));
    }

    private static ExpenseBasisBridgeDto CompareExpenseBasis(IndicatorDto cash, IndicatorDto consumption)
    {
        static decimal Components(IndicatorDto indicator, params string[] codes) => indicator.Components.Where(c => codes.Contains(c.Code)).Sum(c => Num(c.Amount));
        var cardCash = Components(cash, "CardInvoicePayments", "PendingCardInvoices");
        var cardConsumption = Components(consumption, "CardPurchases", "PendingCardPurchases", "EstimatedCardInstallments");
        var difference = Num(consumption.Projected) - Num(cash.Projected);
        return new(cash.Projected, consumption.Projected, Fmt(cardCash), Fmt(cardConsumption), Fmt(difference),
            Fmt(difference - (cardConsumption - cardCash)), Fmt(Components(cash, "PendingBankAmbiguous")),
            cash.State != PlanActualStates.Complete || consumption.State != PlanActualStates.Complete);
    }

    private static MonthlyOverdraftDto? Overdraft(PlanActualDashboardDto plan, FinancialCalendarBalanceSnapshot? snapshot)
    {
        var overdraft = plan.Overdraft;
        if (!overdraft.Eligible || overdraft.ContractedLimit is null || overdraft.UsedLatest is null) return null;
        var limit = Num(overdraft.ContractedLimit);
        if (limit <= 0m) return null;
        var used = Num(overdraft.UsedLatest);
        string? Percent(decimal value) => Fmt1(value / limit * 100m);
        var projected = overdraft.ProjectedUsedAtEnd is null ? (decimal?)null : Num(overdraft.ProjectedUsedAtEnd);
        var charges = (snapshot?.ProjectedOverdraftCharges ?? []).Where(c => c.Date.ToString("yyyy-MM", CultureInfo.InvariantCulture) == plan.Competence).Sum(c => c.Amount);
        return new(overdraft.ContractedLimit, Fmt(used), Fmt(Math.Max(limit - used, 0m)), Percent(used), used > limit,
            projected is null ? null : Fmt(projected.Value), projected is null ? null : Fmt(Math.Max(limit - projected.Value, 0m)), projected is null ? null : Percent(projected.Value),
            charges == 0m ? null : Fmt(charges));
    }

    private static string Fmt1(decimal value) => decimal.Round(value, 1, MidpointRounding.AwayFromZero).ToString("0.0", CultureInfo.InvariantCulture);

    private static MonthlyBridgeDto Bridge(PlanActualDashboardDto plan, FinancialDecisionDto? decision, bool past, FinancialCalendarBalanceSnapshot? snapshot,
        OverviewReconciliationDto? reconciliation, bool mixedDates)
    {
        if (past) return new("Unavailable", null, null, null, null, null, null, ["ClosedMonth"]);
        var bank = decision?.Context.BankBalance;
        var situation = plan.Situation;
        if (bank is null) return new("Unavailable", null, null, null, null, situation.ProjectedClosing, null, ["NoBankBalance"]);
        var date = decision!.Context.BankPositionDate;
        if (situation.ProjectedClosing is null) return new("Partial", bank, date, null, null, null, null, ["ProjectionUnavailable"]);
        if (mixedDates) return new("Partial", bank, null, null, null, situation.ProjectedClosing, null, ["CutoffMismatch"]);
        if (snapshot is not null && date is { } observed && observed <= plan.AsOf)
        {
            var closingDate = DateOnly.ParseExact(plan.Competence + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture).AddMonths(1).AddDays(-1);
            var realized = snapshot.Realized.Where(r => r.Date > observed && r.Date <= plan.AsOf);
            var pending = snapshot.Pending.Concat(snapshot.CreditCardObligations ?? []).Concat(snapshot.DebtObligations ?? [])
                .Where(r => r.Date <= closingDate);
            var automatic = (snapshot.InferredPending ?? []).Where(r => r.TransferIn != 0m || r.TransferOut != 0m)
                .GroupBy(r => r.Date).ToDictionary(g => g.Key, g => (In: g.Sum(r => r.TransferIn), Out: g.Sum(r => r.TransferOut)));
            var rows = realized.Select(r => (Row: r, Status: "Realized")).Concat(pending.Select(r => (Row: r, Status: "Pending"))).ToList();
            var entries = rows.GroupBy(r => (r.Row.Date, r.Status)).OrderBy(g => g.Key.Date).ThenBy(g => g.Key.Status)
                .Select(g =>
                {
                    var repass = g.Key.Status == "Pending" ? automatic.GetValueOrDefault(g.Key.Date) : default;
                    return new MonthlyBridgeEntryDto(g.Key.Date, g.Key.Status, Fmt(g.Sum(x => x.Row.Income)), Fmt(g.Sum(x => x.Row.Expense)),
                        Fmt(g.Sum(x => x.Row.TransferIn)), Fmt(g.Sum(x => x.Row.TransferOut)),
                        repass.In == 0m ? null : Fmt(repass.In), repass.Out == 0m ? null : Fmt(repass.Out));
                }).ToList();
            var totalIn = rows.Sum(r => r.Row.Income + r.Row.TransferIn);
            var totalOut = rows.Sum(r => r.Row.Expense + r.Row.TransferOut);
            // A diferença auditada no corte ajusta apenas a base da ponte, do saldo observado ao saldo contábil.
            // Não altera o fechamento nem comprova a origem da divergência bancária.
            var basisAdjustment = reconciliation is { Status: "Divergent", Calculated: { } calculated, Bank: { } observedBank }
                && reconciliation.CutoffDate == observed && Num(observedBank) == Num(bank) ? Num(calculated) - Num(bank) : 0m;
            var residual = Num(situation.ProjectedClosing) - (Num(bank) + basisAdjustment + totalIn - totalOut);
            var reasons = new List<string>();
            if (basisAdjustment != 0m)
                reasons.Add(reconciliation!.Reasons.Contains(OverviewReconciliationDto.ExplainedByPendingReason) ? OverviewReconciliationDto.ExplainedByPendingReason : "BankBalanceDivergence");
            if (residual != 0m) reasons.Add("BridgeNotReconciled");
            return new(reasons.Count == 0 ? "Complete" : "Partial", bank, date, Fmt(totalIn), Fmt(totalOut), situation.ProjectedClosing,
                residual == 0m ? null : Fmt(residual), reasons, entries, basisAdjustment == 0m ? null : Fmt(basisAdjustment));
        }
        return new("Partial", bank, date, null, null, situation.ProjectedClosing, null, ["BridgeMovementsUnavailable"]);
    }
}
