using System.Text.RegularExpressions;
using Saldo360.Application.MonthlyPlan;
using Saldo360.Domain.Accounts;
using Saldo360.Domain.Common;

namespace Saldo360.Application.Calendar;

public enum OverdraftChargeKind { Interest, Iof }

/// <summary>Taxa (% ao mês) e dia do débito dos juros, cadastrados na conta.</summary>
public sealed record OverdraftChargeTerms(decimal MonthlyRate, int InterestDay);

/// <summary>Encargo do cheque especial já conhecido: debitado pelo banco, agendado ou previsto pelo usuário. Substitui a estimativa do mesmo ciclo.</summary>
public sealed record KnownOverdraftCharge(OverdraftChargeKind Kind, DateOnly Date);

/// <summary>
/// Encargo do cheque especial que já existe nos dados da conta, com o valor: <c>Debited</c> = lançado na conta; senão, ainda por debitar (previsto pelo usuário ou agendado no banco)
/// e já somado em <c>Pending</c>. Informativo: é a mesma leitura que tira a estimativa do ciclo.
/// </summary>
public sealed record RegisteredOverdraftCharge(Guid AccountId, OverdraftChargeKind Kind, DateOnly Date, decimal Amount, bool Debited);

/// <summary>Encargo ESTIMADO do cheque especial. Já está somado como despesa em <c>Pending</c>; nunca vira lançamento.</summary>
public sealed record ProjectedOverdraftCharge(Guid AccountId, OverdraftChargeKind Kind, DateOnly Date, DateOnly UsageFrom, DateOnly UsageThrough, decimal Amount)
{
    public string Description => Kind == OverdraftChargeKind.Interest ? "Juros do cheque especial (estimativa)" : "IOF do cheque especial (estimativa)";
}

/// <summary>
/// Estimativa dos encargos do cheque especial de UMA conta, dia a dia sobre o saldo dela. Juros: taxa mensal ÷ 30 por dia sobre o limite usado, do dia do débito de um mês à véspera
/// do mesmo dia no mês seguinte. IOF: alíquota diária sobre o limite usado mais a adicional sobre cada aumento do uso, do mês civil, debitado no 2º dia útil do mês seguinte.
/// O encargo estimado reduz o saldo dos dias seguintes e, com ele, aumenta os encargos posteriores, como no banco.
/// </summary>
public static partial class OverdraftChargeProjection
{
    /// <summary>IOF de crédito a pessoa física: 0,0082% ao dia mais 0,38% sobre o valor contratado (Decreto 6.306/2007 e alterações).</summary>
    public const decimal IofDailyRate = 0.000082m;
    public const decimal IofAdditionalRate = 0.0038m;

    /// <summary>
    /// Espera pelo débito real depois do vencimento: até lá a estimativa vale para hoje (sincronização ou banco atrasado). Passado o prazo ela sai, para um débito que não foi
    /// reconhecido pela descrição não ficar contado duas vezes.
    /// </summary>
    public const int GraceDays = 7;

    /// <summary>Dias de saldo necessários antes de hoje para o ciclo mais antigo ainda em aberto.</summary>
    public static DateOnly UsageStart(DateOnly today) => new DateOnly(today.Year, today.Month, 1).AddMonths(-2);

    /// <summary>Encargo do cheque especial pela descrição do banco ("JUROS LIMITE DA CONTA", "Pagamento de imposto Iof"). Juros de mora e multa são de boletos, não da conta.</summary>
    public static OverdraftChargeKind? KindOf(string? description)
    {
        if (string.IsNullOrWhiteSpace(description)) return null;
        if (IofWord().IsMatch(description)) return OverdraftChargeKind.Iof;
        return InterestWord().IsMatch(description) && !LateFeeWord().IsMatch(description) ? OverdraftChargeKind.Interest : null;
    }

    /// <param name="days">Evolução diária da conta SEM os encargos estimados, de <see cref="UsageStart"/> (ou do saldo inicial) até o horizonte.</param>
    public static IReadOnlyList<ProjectedOverdraftCharge> Project(Guid accountId, OverdraftChargeTerms terms, IReadOnlyList<FinancialCalendarBalanceDay> days,
        IReadOnlyCollection<KnownOverdraftCharge> known, DateOnly today)
    {
        if (days.Count == 0 || days.Any(day => day.ClosingBalance is null)) return [];
        var open = OpenCycles(terms.InterestDay, today, days[^1].Date).Where(cycle => !known.Any(cycle.IsSettledBy)).Select(cycle => new Accrual(cycle)).ToList();
        var dailyRate = terms.MonthlyRate / 100m / 30m;
        var charges = new List<ProjectedOverdraftCharge>();
        decimal charged = 0m; decimal? previousUsed = null;
        foreach (var day in days)
        {
            foreach (var accrual in open.Where(item => item.Cycle.PaymentDate == day.Date))
            {
                var amount = decimal.Round(accrual.Amount, Money.MaxScale, MidpointRounding.AwayFromZero);
                if (amount <= 0m) continue;
                charged += amount;
                charges.Add(new(accountId, accrual.Cycle.Kind, day.Date, accrual.Cycle.From, accrual.Cycle.Through, amount));
            }

            var used = Math.Max(0m, charged - day.ClosingBalance!.Value);
            var increase = previousUsed is { } before ? Math.Max(0m, used - before) : 0m;
            foreach (var accrual in open.Where(item => item.Cycle.From <= day.Date && day.Date <= item.Cycle.Through))
            {
                accrual.Amount += accrual.Cycle.Kind == OverdraftChargeKind.Interest ? used * dailyRate : used * IofDailyRate + increase * IofAdditionalRate;
            }

            previousUsed = used;
        }

        return charges;
    }

    /// <summary>
    /// Juros e IOF sobre um uso ALÉM do já projetado (FINUX-43): a mesma regra de <see cref="Project"/>, só sobre a diferença entre os dois saldos, que já trazem os seus próprios encargos.
    /// Para cada dia, em ordem: <see cref="DueOn"/> e depois <see cref="Accrue"/>.
    /// </summary>
    public sealed class ExtraUse(OverdraftChargeTerms terms, IReadOnlyCollection<KnownOverdraftCharge> known, DateOnly today, DateOnly through)
    {
        private readonly List<Accrual> open = OpenCycles(terms.InterestDay, today, through).Where(cycle => !known.Any(cycle.IsSettledBy)).Select(cycle => new Accrual(cycle)).ToList();
        private readonly decimal dailyRate = terms.MonthlyRate / 100m / 30m;
        private (decimal Projected, decimal Extra)? previous;

        public decimal DueOn(DateOnly date) => Due(date).Sum(amount => Math.Max(0m, amount));

        /// <summary>Igual a <see cref="DueOn"/>, mas negativo quando o uso é MENOR que o projetado: os encargos que deixam de ser cobrados (FINUX-61).</summary>
        public decimal NetDueOn(DateOnly date) => Due(date).Sum();

        private IEnumerable<decimal> Due(DateOnly date) =>
            open.Where(item => item.Cycle.PaymentDate == date).Select(item => decimal.Round(item.Amount, Money.MaxScale, MidpointRounding.AwayFromZero));

        public void Accrue(DateOnly date, decimal projectedBalance, decimal balanceWithExtra)
        {
            var projected = OverdraftUse.Used(projectedBalance);
            var extra = OverdraftUse.Used(balanceWithExtra);
            var before = previous ?? (projected, projected); // antes do primeiro dia os dois saldos são o mesmo
            var increase = Math.Max(0m, extra - before.Extra) - Math.Max(0m, projected - before.Projected);
            foreach (var accrual in open.Where(item => item.Cycle.From <= date && date <= item.Cycle.Through))
                accrual.Amount += accrual.Cycle.Kind == OverdraftChargeKind.Interest ? (extra - projected) * dailyRate : (extra - projected) * IofDailyRate + increase * IofAdditionalRate;
            previous = (projected, extra);
        }
    }

    /// <summary>Ciclos ainda não vencidos, ou vencidos há no máximo <see cref="GraceDays"/> dias (projetados para hoje), até o horizonte.</summary>
    private static IEnumerable<Cycle> OpenCycles(int interestDay, DateOnly today, DateOnly through)
    {
        for (var month = new DateOnly(today.Year, today.Month, 1).AddMonths(-1); month <= through; month = month.AddMonths(1))
        {
            var nominal = new DateOnly(month.Year, month.Month, interestDay);
            Cycle[] cycles =
            [
                new(OverdraftChargeKind.Interest, nominal.AddMonths(-1), nominal.AddDays(-1), nominal, BusinessDay(nominal, 1), today),
                new(OverdraftChargeKind.Iof, month.AddMonths(-1), month.AddDays(-1), month, BusinessDay(month, 2), today),
            ];
            foreach (var cycle in cycles)
                if (cycle.DueDate.AddDays(GraceDays) >= today && cycle.PaymentDate <= through) yield return cycle;
        }
    }

    /// <summary>O n-ésimo dia útil a partir de <paramref name="from"/>, inclusive.</summary>
    private static DateOnly BusinessDay(DateOnly from, int ordinal)
    {
        var holidays = SaoPauloHolidays.Dates(from, from.AddDays(20));
        for (var date = from; ; date = date.AddDays(1))
        {
            if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday || holidays.Contains(date)) continue;
            if (--ordinal == 0) return date;
        }
    }

    private sealed record Cycle(OverdraftChargeKind Kind, DateOnly From, DateOnly Through, DateOnly EarliestDebit, DateOnly DueDate, DateOnly Today)
    {
        public DateOnly PaymentDate => DueDate < Today ? Today : DueDate;
        public bool IsSettledBy(KnownOverdraftCharge charge) => charge.Kind == Kind && charge.Date >= EarliestDebit && charge.Date <= DueDate.AddDays(GraceDays);
    }

    private sealed class Accrual(Cycle cycle)
    {
        public Cycle Cycle { get; } = cycle;
        public decimal Amount { get; set; }
    }

    [GeneratedRegex(@"\bIOF\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex IofWord();

    [GeneratedRegex(@"\bJUROS\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InterestWord();

    [GeneratedRegex(@"\b(MORA|MULTA|ATRASO)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LateFeeWord();
}
