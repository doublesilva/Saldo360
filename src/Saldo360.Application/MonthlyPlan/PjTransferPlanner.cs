using Saldo360.Domain.Common;

namespace Saldo360.Application.MonthlyPlan;

// PROJ-06: receita PJ inferida do histórico e repasse PJ → PF projetado. Puro (sem banco, rede ou relógio). Nada aqui cria lançamento, previsão ou transferência real:
// são projeções de planejamento, recalculadas a cada leitura.

public sealed record OperationalReceipt(DateOnly Date, decimal Amount, string Description);

/// <summary>Faturamento mensal típico (mediana) e dia típico de recebimento, inferidos de meses com recebimento operacional.</summary>
public sealed record InferredIncome(decimal MonthlyAmount, int PaymentDay, int MonthsUsed);

public static class IncomeInference
{
    public const int WindowMonths = 6;
    public const int MinimumMonths = 3;

    // Rendimentos de aplicação, resgates, estornos, devoluções, juros e cashback não são faturamento profissional. Transferências próprias são excluídas pelo chamador
    // (evidência de saída espelhada em outra conta do próprio orçamento).
    private static readonly string[] NonOperational = ["REND", "APLIC", "RESGATE", "ESTORNO", "EST DEBITO", "EST CREDITO", "DEVOL", "JUROS", "CASHBACK", "REEMBOLSO", "IOF"];

    public static bool IsOperational(string description)
    {
        var text = description.ToUpperInvariant();
        return !NonOperational.Any(word => text.Contains(word, StringComparison.Ordinal));
    }

    /// <summary>
    /// Mediana, nos últimos <see cref="WindowMonths"/> meses COMPLETOS anteriores a <paramref name="currentMonth"/>, do faturamento operacional mensal, exigindo ao menos
    /// <see cref="MinimumMonths"/> meses válidos (sem isso, dado insuficiente: nada é inferido). O dia de recebimento é a mediana do dia do maior recebimento de cada mês.
    /// </summary>
    public static InferredIncome? Infer(IEnumerable<OperationalReceipt> receipts, DateOnly currentMonth)
    {
        var start = currentMonth.AddMonths(-WindowMonths); var end = currentMonth.AddDays(-1);
        var months = receipts.Where(r => r.Amount > 0m && r.Date >= start && r.Date <= end && IsOperational(r.Description))
            .GroupBy(r => new DateOnly(r.Date.Year, r.Date.Month, 1)).ToList();
        if (months.Count < MinimumMonths) return null;
        var amount = Median(months.Select(g => g.Sum(r => r.Amount)).ToList());
        var day = (int)Median(months.Select(g => (decimal)g.OrderByDescending(r => r.Amount).ThenBy(r => r.Date).First().Date.Day).ToList());
        return new(decimal.Round(amount, Money.MaxScale, MidpointRounding.ToZero), Math.Clamp(day, 1, 31), months.Count);
    }

    private static decimal Median(IReadOnlyList<decimal> values)
    {
        var ordered = values.OrderBy(v => v).ToList();
        var middle = ordered.Count / 2;
        return ordered.Count % 2 == 1 ? ordered[middle] : (ordered[middle - 1] + ordered[middle]) / 2m;
    }
}

/// <summary>Repasse projetado: data, valor e se depende de receita inferida (nunca apresentada como garantida).</summary>
public sealed record PjTransferCalculation(DateOnly WindowEnd, DateOnly MinimumBalanceDate, decimal MinimumBalance, decimal TaxReserve, decimal OperationalReserve);

public sealed record ProjectedPjTransfer(DateOnly Date, decimal Amount, bool DependsOnInferredIncome, PjTransferCalculation? Calculation = null);

/// <summary>Contas do repasse PJ → PF projetado (PROJ-06): a projeção da conta PF de destino depende dos dados da conta PJ de origem.</summary>
public sealed record ProjectedPjTransferRoute(Guid PjAccountId, Guid PfAccountId);

/// <summary>
/// Repasse PJ → PF projetado. Gatilho financeiro: cada recebimento previsto que ainda projeta caixa (nunca "hoje" só porque a consulta o inclui). No dia do recebimento, transfere o que a
/// PJ pode ceder: o menor saldo projetado já líquido da reserva tributária aplicável a cada dia da janela, menos a reserva operacional.
/// O saldo já reflete recebimentos, despesas pendentes, repasses previstos e repasses projetados anteriores, então nada é subtraído duas vezes.
///
/// Janela de proteção (determinística, independente do horizonte consultado): do recebimento até a véspera do próximo recebimento esperado (o seguinte cobre as obrigações dali em
/// diante); sem próximo recebimento conhecido, até o fim do mês seguinte ao recebimento. Quem chama garante saldo diário até <c>dataThrough</c>, ao menos o fim do mês seguinte
/// ao último gatilho. Nunca consome reserva, nunca deixa a PJ negativa (a PJ não tem limite), nunca é negativo e usa centavos inteiros (truncados). Sem saldo conhecido num dia da janela, não projeta.
/// </summary>
public static class PjTransferPlanner
{
    public static IReadOnlyList<ProjectedPjTransfer> Plan(DateOnly today, DateOnly through, IReadOnlyDictionary<DateOnly, decimal> pjClosingByDate,
        IReadOnlyList<IncomeForecastOccurrence> occurrences, decimal operationalReserve, IReadOnlyDictionary<DateOnly, decimal>? taxReservesByMonth, bool incomeInferred)
    {
        var triggers = occurrences.Where(o => o.ProjectsCash && o.PaymentDate >= today && o.PaymentDate <= through).Select(o => o.PaymentDate).Distinct().Order().ToList();
        var expected = occurrences.Where(o => o.Status != IncomeForecastStatus.Dismissed && o.GrossAmount > 0m).Select(o => o.PaymentDate).Distinct().Order().ToList();

        var result = new List<ProjectedPjTransfer>();
        var cumulative = 0m;
        foreach (var date in triggers)
        {
            var windowEnd = WindowEnd(date, expected);
            decimal? minimum = null;
            var minimumDate = date;
            var bindingBalance = 0m;
            var taxReserve = 0m;
            for (var day = date; day <= windowEnd; day = day.AddDays(1))
            {
                if (!pjClosingByDate.TryGetValue(day, out var closing)) { minimum = null; break; }
                var afterPriorTransfers = closing - cumulative;
                var dailyTaxReserve = taxReservesByMonth?.GetValueOrDefault(new DateOnly(day.Year, day.Month, 1)) ?? 0m;
                var protectedBalance = afterPriorTransfers - dailyTaxReserve;
                if (minimum is null || protectedBalance < minimum)
                {
                    minimum = protectedBalance;
                    minimumDate = day;
                    bindingBalance = afterPriorTransfers;
                    taxReserve = dailyTaxReserve;
                }
            }
            if (minimum is not { } floor) continue;
            var transferable = decimal.Round(floor - operationalReserve, Money.MaxScale, MidpointRounding.ToZero);
            if (transferable <= 0m) continue;
            result.Add(new(date, transferable, incomeInferred, new(windowEnd, minimumDate, bindingBalance, taxReserve, operationalReserve)));
            cumulative += transferable;
        }
        return result;
    }

    /// <summary>Véspera do próximo recebimento esperado ou, sem ele, o último dia do mês seguinte. Se o próximo recebimento é no mesmo dia, o dia do repasse é o único protegido.</summary>
    public static DateOnly WindowEnd(DateOnly date, IReadOnlyList<DateOnly> expectedPayments)
    {
        var next = expectedPayments.Where(p => p > date).Select(p => (DateOnly?)p).FirstOrDefault();
        return next is { } n ? n.AddDays(-1) : new DateOnly(date.Year, date.Month, 1).AddMonths(2).AddDays(-1);
    }
}
