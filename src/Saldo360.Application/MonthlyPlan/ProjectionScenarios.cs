using Saldo360.Domain.Common;
using Saldo360.Domain.Accounts;

namespace Saldo360.Application.MonthlyPlan;

// Entrega 2: regras puras dos cenários da projeção consolidada. Nenhum acesso a banco, rede ou relógio; nada é gravado.

/// <summary>Fatos de um mês da conta PF, já calculados pela Agenda (cenário Atual), que alimentam o cenário Tetos.</summary>
public sealed record ScenarioMonthFacts(
    DateOnly Month, decimal? Opening, decimal? Closing, decimal CardProjected, decimal OutsideKnown, decimal? CardTarget, decimal? TotalTarget, DateOnly? CardPaymentMonth,
    decimal FoodComplement = 0m);

/// <summary>Resultado do cenário Tetos de um mês: complementos, excessos e o saldo acumulado após o efeito de caixa dos complementos.</summary>
public sealed record CeilingMonth(
    DateOnly Month, decimal? Opening, decimal? Closing, decimal? OutsideTarget, decimal OutsideComplement, decimal OutsideExcess, decimal CardComplement, decimal CardExcess,
    decimal CashComplementInMonth, bool TargetsDefined, decimal? CurrentOpening = null, decimal? CurrentClosing = null,
    decimal ExtraCharges = 0m);

/// <summary>Uso do limite de cheque especial (T10.4): <c>usado = max(0, −saldo)</c>. Recuperação é a redução do uso e pode ser negativa; o saldo positivo é mostrado à parte.</summary>
public sealed record OverdraftView(decimal UsedStart, decimal UsedEnd, decimal? Available, decimal MonthlyRecovery, decimal CumulativeRecovery, decimal PositiveBalance);

public static class ProjectionScenarios
{
    /// <summary><c>complemento = max(0, teto − consumo)</c>; consumo acima do teto é preservado e vira excesso (nunca reduzido).</summary>
    public static (decimal Complement, decimal Excess) Complement(decimal target, decimal projected) =>
        (Math.Max(0m, target - projected), Math.Max(0m, projected - target));

    /// <summary>
    /// Previsão alimentar adicional que cabe DENTRO da meta dos cartões. A reserva alimentar é uma submeta da meta dos cartões, não uma despesa a mais: só a parte ainda não coberta pelos gastos
    /// conhecidos (<c>foodTarget − knownFood</c>) e só até o espaço que resta na meta (<c>cardTarget − cardBase</c>). Gastos reais ou conhecidos acima da meta nunca são reduzidos, e a reserva
    /// nunca os aumenta. Sem meta de cartões, a reserva não é aplicada como despesa.
    /// </summary>
    public static decimal FoodForecastWithinCardTarget(decimal foodTarget, decimal knownFood, decimal cardBase, decimal? cardTarget)
    {
        if (cardTarget is null || cardTarget <= 0m) return 0m;
        var foodGap = Math.Max(0m, foodTarget - knownFood);
        var availableHeadroom = Math.Max(0m, cardTarget.Value - cardBase);
        return Math.Min(foodGap, availableHeadroom);
    }

    /// <summary>
    /// Cenário Tetos. Parte do saldo do cenário Atual e subtrai, de forma acumulada, o efeito de caixa dos complementos: fora dos cartões no próprio mês; cartões na competência do
    /// pagamento da fatura (compra no cartão reduz o orçamento na competência da fatura, mas o saldo só cai no pagamento). Meta fora dos cartões = total − cartões. Sem metas definidas,
    /// nada é complementado e o mês é sinalizado (<c>TargetsDefined</c> falso), nunca tratado como meta zero.
    /// </summary>
    /// <param name="currentMonth">Mês corrente: os anteriores já encerraram e não são completados até a meta. Nulo = nenhum mês encerrado.</param>
    public static IReadOnlyList<CeilingMonth> Ceilings(IReadOnlyList<ScenarioMonthFacts> months, DateOnly? currentMonth = null)
    {
        var cash = months.ToDictionary(m => m.Month, _ => 0m); var foodCash = months.ToDictionary(m => m.Month, _ => 0m);
        var computed = new List<(ScenarioMonthFacts Facts, decimal? OutsideTarget, decimal OutsideComplement, decimal OutsideExcess, decimal CardComplement, decimal CardExcess, bool Defined)>();
        foreach (var m in months)
        {
            var defined = m.CardTarget is not null && m.TotalTarget is not null;
            decimal? outsideTarget = defined ? Math.Max(0m, m.TotalTarget!.Value - m.CardTarget!.Value) : null;
            var (outsideComplement, outsideExcess) = outsideTarget is { } ot ? Complement(ot, m.OutsideKnown) : (0m, 0m);
            var (cardComplement, cardExcess) = m.CardTarget is { } ct ? Complement(ct, m.CardProjected + m.FoodComplement) : (0m, 0m); // a provisão de alimentação já está dentro do teto dos cartões
            if (m.Month < currentMonth) { outsideComplement = 0m; cardComplement = 0m; }
            computed.Add((m, outsideTarget, outsideComplement, outsideExcess, cardComplement, cardExcess, defined));
            if (cash.ContainsKey(m.Month)) cash[m.Month] += outsideComplement;
            var payment = m.CardPaymentMonth ?? m.Month.AddMonths(1);
            if (foodCash.ContainsKey(payment)) foodCash[payment] += m.FoodComplement;
            if (cash.ContainsKey(payment)) cash[payment] += cardComplement; // pagamento fora da janela: o efeito de caixa está além do horizonte
        }

        var result = new List<CeilingMonth>(); var cumulative = 0m; var cumulativeFood = 0m; decimal? previousClosing = null; decimal? previousCurrent = null; var chainBroken = false;
        foreach (var c in computed)
        {
            cumulativeFood += foodCash[c.Facts.Month]; cumulative += cash[c.Facts.Month] + foodCash[c.Facts.Month];
            // O saldo acumulado do Tetos é o do Atual menos o caixa acumulado dos complementos; saldo desconhecido continua desconhecido (nunca zero).
            decimal? closing = c.Facts.Closing is { } atual && !chainBroken ? atual - cumulative : null;
            if (c.Facts.Closing is null) chainBroken = true;
            decimal? opening = previousClosing ?? c.Facts.Opening;
            decimal? current = c.Facts.Closing is { } baseline && !(chainBroken && previousCurrent is null) ? baseline - cumulativeFood : null;
            var currentOpening = previousCurrent ?? c.Facts.Opening;
            result.Add(new(c.Facts.Month, opening, closing, c.OutsideTarget, c.OutsideComplement, c.OutsideExcess, c.CardComplement, c.CardExcess, cash[c.Facts.Month], c.Defined, currentOpening, current));
            previousClosing = closing; previousCurrent = current;
        }
        return result;
    }

    /// <summary>
    /// O cenário Tetos com os juros e o IOF do uso a mais do limite: o fechamento de cada mês passa a ser o do dia a dia (<see cref="OverdraftOutlook.PathUpToTargets"/>). Os encargos ocupam
    /// primeiro o que resta da meta fora dos cartões; <c>ExtraCharges</c> é só o que passou dela no mês, e conta como excesso.
    /// </summary>
    public static IReadOnlyList<CeilingMonth> WithExtraCharges(IReadOnlyList<CeilingMonth> months, IReadOnlyList<BalancePathDay> path)
    {
        var closings = path.GroupBy(d => new DateOnly(d.Date.Year, d.Date.Month, 1)).ToDictionary(g => g.Key, g => g.Last().Balance);
        var result = new List<CeilingMonth>(months.Count); var accumulated = 0m;
        foreach (var month in months)
        {
            var before = accumulated;
            if (month.Closing is { } closing && closings.GetValueOrDefault(month.Month) is { } withCharges) accumulated = closing - withCharges;
            var extra = accumulated - before;
            result.Add(month with { Opening = month.Opening - before, Closing = month.Closing - accumulated, OutsideExcess = month.OutsideExcess + (month.OutsideTarget is null ? 0m : extra), ExtraCharges = extra });
        }
        return result;
    }

    /// <summary>Uso e recuperação do limite. <paramref name="referenceOpening"/> é a abertura do primeiro mês consultado (posição de referência). Sem saldo, nada é calculado.
    /// De −3.000 para +2.000 recupera 3.000 e deixa 2.000 positivos (não 5.000 de recuperação).</summary>
    public static OverdraftView? Overdraft(decimal? opening, decimal? closing, decimal? referenceOpening, decimal? limit)
    {
        if (opening is not { } start || closing is not { } end || referenceOpening is not { } reference) return null;
        var usedStart = OverdraftUse.Used(start); var usedEnd = OverdraftUse.Used(end);
        return new(usedStart, usedEnd, OverdraftUse.Available(limit, usedEnd), usedStart - usedEnd, OverdraftUse.Used(reference) - usedEnd, Math.Max(0m, end));
    }
}
