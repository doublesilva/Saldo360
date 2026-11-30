namespace Saldo360.Application.Recurrences;

public sealed class AutomaticDebitSettlementOptions
{
    public const string SectionName = "Pluggy:AutomaticDebitSettlement";

    public int DateToleranceDays { get; set; } = 15;
    public decimal AmountTolerancePercent { get; set; } = 20m;

    internal int EffectiveDateToleranceDays => Math.Clamp(DateToleranceDays, 0, 31);
    internal decimal EffectiveAmountTolerance => Math.Clamp(AmountTolerancePercent, 0m, 100m) / 100m;

    public int CandidateDaysBefore => Math.Max(FixedObligationMatcher.DaysBefore, EffectiveDateToleranceDays);
    public int CandidateDaysAfter => Math.Max(FixedObligationMatcher.DaysAfter, EffectiveDateToleranceDays);
}
