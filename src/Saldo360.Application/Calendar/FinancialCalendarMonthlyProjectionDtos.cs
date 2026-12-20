using Saldo360.Application.Accounts;

namespace Saldo360.Application.Calendar;

public sealed record FinancialCalendarMonthlyProjectionMonth(
    DateOnly Month,
    decimal RealizedIncome,
    decimal RealizedExpense,
    decimal PendingIncome,
    decimal PendingExpense,
    decimal OverdueIncome,
    decimal OverdueExpense,
    decimal? OpeningBalance,
    decimal? ClosingBalance,
    decimal? MinimumProjectedBalance,
    DateOnly? FirstNegativeProjectedDate,
    BalanceUnavailableReason? UnavailableReason,
    bool CreditCardProjectionComplete = true,
    decimal? CreditCardOutstanding = null,
    decimal CardPayments = 0m,
    decimal? BudgetTarget = null,
    decimal? BudgetConsumption = null,
    string BudgetStatus = "NotDefined",
    string PeriodKind = "Future",
    bool DebtProjectionComplete = true,
    decimal PendingBankUncovered = 0m,
    decimal PendingBankAmbiguous = 0m,
    decimal TotalTransferIn = 0m,
    decimal TotalTransferOut = 0m,
    decimal PendingDebtExpense = 0m,
    decimal PendingOrdinaryExpense = 0m,
    IReadOnlyList<PendingBankClassification>? PendingBankDiagnostics = null,
    decimal PendingTransferIn = 0m,
    decimal PendingTransferOut = 0m)
{
    /// <summary>O mês (ou o que falta dele) já começa negativo: ver <see cref="FinancialCalendarBalanceRisk.AlreadyNegative"/>.</summary>
    public bool AlreadyNegative { get; init; }

    /// <summary>Conta PF sozinha: parte de <see cref="TotalIncome"/> que é repasse recebido de contas PJ (realizado + previsto + projetado).</summary>
    public decimal PjRepasseIncome { get; init; }

    /// <summary>Juros e IOF estimados do cheque especial no mês, já somados em <see cref="PendingExpense"/>.</summary>
    public decimal ProjectedOverdraftCharges { get; init; }

    /// <summary>FINUX-37: os encargos estimados do primeiro mês consultado até este, inclusive. No mês da saída do cheque especial é quanto ele ainda custa até lá.</summary>
    public decimal AccumulatedOverdraftCharges { get; init; }

    public decimal TotalIncome => RealizedIncome + PendingIncome;
    public decimal TotalExpense => RealizedExpense + PendingExpense;
    public decimal? FixedExpenses => null; // Recurrence is not a reliable fixed-expense classification.
    public string Status => ClosingBalance is null ? "Unavailable" : FirstNegativeProjectedDate is not null || ClosingBalance < 0m
        ? "NegativeProjectedBalance" : BudgetStatus == "Exceeded" ? "AboveTarget" : "WithinKnownCommitments";
}

/// <summary>O dia a dia por trás dos meses, com os encargos estimados já no saldo. <c>OverdraftTerms</c> nulo: consolidado ou conta sem a taxa cadastrada.</summary>
public sealed record FinancialCalendarDailyPath(IReadOnlyList<FinancialCalendarBalanceDay> Days, OverdraftChargeTerms? OverdraftTerms, IReadOnlyList<KnownOverdraftCharge> KnownOverdraftCharges);

public sealed record FinancialCalendarMonthlyProjection(
    DateOnly From,
    IReadOnlyList<FinancialCalendarMonthlyProjectionMonth> Months,
    FinancialCalendarDailyPath Daily)
{
    public DateOnly Through => Months[^1].Month;
    public decimal TotalIncome => Months.Sum(x => x.TotalIncome);
    public decimal TotalExpense => Months.Sum(x => x.TotalExpense);
    public decimal? LowestClosingBalance => Months.All(x => x.ClosingBalance is not null) ? Months.Min(x => x.ClosingBalance) : null;
    public DateOnly? LowestBalanceMonth => LowestClosingBalance is { } value ? Months.First(x => x.ClosingBalance == value).Month : null;
    public int MonthsOverBudget => Months.Count(x => x.BudgetStatus == "Exceeded");
    public int MonthsWithNegativeBalance => Months.Count(x => x.FirstNegativeProjectedDate is not null || x.ClosingBalance < 0m);
}

public sealed record FinancialCalendarMonthlyProjectionQuery(
    DateOnly From,
    int Months,
    Guid? AccountId);

public sealed record FinancialCalendarMonthlyProjectionResult(
    FinancialCalendarMonthlyProjection? Projection,
    IDictionary<string, string[]>? Errors,
    bool NotFound)
{
    public static FinancialCalendarMonthlyProjectionResult NotFoundResult { get; } = new(null, null, true);
}
