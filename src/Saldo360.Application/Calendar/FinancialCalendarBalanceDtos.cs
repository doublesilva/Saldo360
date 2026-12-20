using Saldo360.Application.Accounts;

namespace Saldo360.Application.Calendar;

public enum FinancialCalendarBalanceKind
{
    Realized,
    Projected,
}

public sealed record FinancialCalendarBalanceAccount(
    Guid Id,
    decimal? OpeningBalance,
    DateOnly? OpeningBalanceDate,
    OverdraftChargeTerms? OverdraftCharges = null);

public sealed record FinancialCalendarDailyTotals(
    DateOnly Date,
    decimal Income,
    decimal Expense,
    decimal TransferIn,
    decimal TransferOut);

public sealed record FinancialCalendarBalanceSnapshot(
    IReadOnlyList<FinancialCalendarBalanceAccount> Accounts,
    IReadOnlyList<FinancialCalendarDailyTotals> Realized,
    IReadOnlyList<FinancialCalendarDailyTotals> Pending,
    IReadOnlyList<FinancialCalendarDailyTotals>? PeriodRealized = null,
    IReadOnlyList<FinancialCalendarDailyTotals>? CreditCardObligations = null,
    bool HasUnallocatedCreditCardObligations = false,
    IReadOnlyList<FinancialCalendarDailyTotals>? DebtObligations = null,
    bool HasUnallocatedDebtObligations = false,
    IReadOnlyList<FinancialCalendarDailyTotals>? CardPayments = null,
    IReadOnlyList<Saldo360.Application.Budgets.FinancialBudgetExecutionSource>? Budgets = null,
    IReadOnlyList<PendingBankClassification>? PendingBank = null,
    IReadOnlyList<FinancialCalendarDailyTotals>? InferredPending = null,
    bool HasCardObligationsWithoutPayer = false,
    bool HasDebtObligationsWithoutResponsible = false)
{
    /// <summary>
    /// Conta PF sozinha: o repasse PJ → PF (realizado no período, previsto e projetado) que já está somado como receita em <c>PeriodRealized</c>/<c>Pending</c>.
    /// Informativo, para telas que mostram o repasse à parte da receita própria da PF.
    /// </summary>
    public IReadOnlyList<FinancialCalendarDailyTotals>? PjRepasse { get; init; }

    /// <summary>DAS projetado (PROJ-06) já somado como despesa em <c>Pending</c>: o imposto do mês (percentual × recebimento PJ do mês anterior) no dia do vencimento.</summary>
    public IReadOnlyList<FinancialCalendarDailyTotals>? ProjectedTax { get; init; }

    /// <summary>
    /// Cada fatura que compõe <c>CreditCardObligations</c>, com a mesma data e o mesmo valor somados ali (FINUX-17): a fatura com pagamento agendado no banco sai pelo valor e
    /// na data do agendamento (<c>Scheduled</c>). Informativo, para detalhar as faturas devidas sem recalcular a regra.
    /// </summary>
    public IReadOnlyList<CardObligationDetail>? CardObligationDetails { get; init; }

    /// <summary>Juros e IOF estimados do cheque especial, já somados como despesa em <c>Pending</c>. Só de contas com a taxa cadastrada; informativo, para as telas dizerem que é estimativa.</summary>
    public IReadOnlyList<ProjectedOverdraftCharge>? ProjectedOverdraftCharges { get; init; }

    /// <summary>
    /// Juros e IOF do cheque especial que já existem nos dados (debitados, previstos ou agendados), só de contas com a taxa cadastrada (FINUX-37). O saldo já os conta por outro caminho:
    /// nunca somar aqui. Informativo, para o custo do mês juntar o que já foi cobrado ao que ainda é estimativa.
    /// </summary>
    public IReadOnlyList<RegisteredOverdraftCharge>? RegisteredOverdraftCharges { get; init; }

    /// <summary>O mesmo snapshot com os encargos estimados do cheque especial entre as despesas previstas.</summary>
    public FinancialCalendarBalanceSnapshot WithOverdraftCharges(IReadOnlyList<ProjectedOverdraftCharge> charges, IReadOnlyList<RegisteredOverdraftCharge>? registered = null) => this with
    {
        Pending = charges.Count == 0 ? Pending : Pending.Concat(charges.Select(charge => new FinancialCalendarDailyTotals(charge.Date, 0m, charge.Amount, 0m, 0m))).ToList(),
        ProjectedOverdraftCharges = charges.Count == 0 ? ProjectedOverdraftCharges : charges,
        RegisteredOverdraftCharges = registered ?? RegisteredOverdraftCharges,
    };

    /// <summary>
    /// O mesmo snapshot sem as previsões INFERIDAS (receita PJ estimada por horas e repasse PJ → PF projetado a partir dela), que já estão somadas em <c>Pending</c>.
    /// Serve à análise conservadora (T11.1): entrada inferida nunca é entrada garantida. Não altera nenhum dado lido.
    /// </summary>
    public FinancialCalendarBalanceSnapshot WithoutInferred() => InferredPending is not { Count: > 0 } inferred ? this : this with
    {
        Pending = (Pending ?? []).Concat(inferred.Select(row => new FinancialCalendarDailyTotals(row.Date, -row.Income, -row.Expense, -row.TransferIn, -row.TransferOut))).ToList(),
        InferredPending = [],
    };
}

/// <summary>Uma fatura (ou obrigação conhecida sem fatura) somada em <see cref="FinancialCalendarBalanceSnapshot.CreditCardObligations"/>.</summary>
public sealed record CardObligationDetail(Guid CardId, Guid? InvoiceId, string? Competence, DateOnly Date, decimal Amount, bool Scheduled,
    Saldo360.Application.CreditCards.Projection.ObligationBasis? Basis);

public sealed record FinancialCalendarBalanceDay(
    DateOnly Date,
    FinancialCalendarBalanceKind Kind,
    decimal? Income,
    decimal? Expense,
    decimal? TransferIn,
    decimal? TransferOut,
    decimal? ClosingBalance,
    bool HasOverduePending,
    bool IsNegative,
    int? ChartPosition,
    BalanceUnavailableReason? UnavailableReason);

public sealed record FinancialCalendarBalanceRisk(
    decimal? MinimumProjectedBalance,
    DateOnly? FirstNegativeProjectedDate,
    decimal? EndingProjectedBalance)
{
    /// <summary>
    /// O saldo já era negativo antes do primeiro dia projetado (o realizado de hoje ou, num período futuro, o saldo com que ele começa) e continua assim nele:
    /// <see cref="FirstNegativeProjectedDate"/> não é a data em que a conta ficará negativa.
    /// </summary>
    public bool AlreadyNegative { get; init; }
}

public sealed record FinancialCalendarBalances(
    DateOnly From,
    DateOnly Through,
    Guid? AccountId,
    decimal? OpeningBalance,
    BalanceUnavailableReason? UnavailableReason,
    IReadOnlyList<FinancialCalendarBalanceDay> Days,
    FinancialCalendarBalanceRisk Risk,
    bool CreditCardProjectionComplete = true,
    decimal? CreditCardOutstanding = null,
    bool DebtProjectionComplete = true,
    decimal? DebtInstallmentOutstanding = null,
    IReadOnlyList<PendingBankDebit>? PendingBankDebits = null)
{
    /// <summary>Encargos estimados do cheque especial com débito no período.</summary>
    public IReadOnlyList<ProjectedOverdraftCharge> ProjectedOverdraftCharges { get; init; } = [];
}

public sealed record FinancialCalendarBalanceQuery(
    DateOnly From,
    DateOnly Through,
    Guid? AccountId);

public sealed record FinancialCalendarBalanceResult(
    FinancialCalendarBalances? Balances,
    IDictionary<string, string[]>? Errors,
    bool NotFound)
{
    public static FinancialCalendarBalanceResult NotFoundResult { get; } = new(null, null, true);
}
