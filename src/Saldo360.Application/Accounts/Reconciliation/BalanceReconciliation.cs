namespace Saldo360.Application.Accounts.Reconciliation;

/// <summary>
/// Regras puras da reconciliação de saldo (T09.5). O saldo CALCULADO continua sendo o do núcleo financeiro (saldo inicial + movimentos do Saldo360);
/// aqui só se acrescenta uma reconstrução INDEPENDENTE do lado do banco, feita exclusivamente com as movimentações POSTED importadas, para explicar
/// a diferença sem ajustá-la:
/// <code>saldo do banco no início do dia D = saldo observado − soma das movimentações POSTED de D até a data da observação</code>
/// Só vale onde o histórico importado cobre o intervalo: antes disso é indisponível, nunca zero. Pendentes e futuras não entram; compras de cartão não são
/// movimentos da conta; o pagamento de fatura vale na data da saída bancária; transferências entram em cada conta pela sua ponta (nunca duas vezes).
/// </summary>
public static class BalanceReconciliation
{
    public const decimal Tolerance = 0.005m;

    /// <summary>
    /// Primeiro dia cujo saldo de abertura o histórico importado permite reconstruir: depois do primeiro dia com movimentação (a fronteira da coleta é
    /// incerta) e depois do último movimento que não se consegue assinar. Sem movimentação importada, não há histórico (null).
    /// </summary>
    public static DateOnly? BankSideFrom(IReadOnlyList<BankMovementFact> posted)
    {
        if (posted.Count == 0) return null;
        var boundary = posted.Min(m => m.Date);
        var unsignable = posted.Where(m => m.SignedAmount is null).Select(m => (DateOnly?)m.Date).Max();
        if (unsignable is { } last && last > boundary) boundary = last;
        return boundary.AddDays(1);
    }

    /// <summary>Saldo do banco no INÍCIO do dia (antes das movimentações dele), a partir da observação e dos movimentos POSTED até a data dela.</summary>
    public static (decimal? Amount, string? Reason) BankStartOfDay(AnchorFact anchor, IReadOnlyList<BankMovementFact> posted, DateOnly day)
    {
        if (BankSideFrom(posted) is not { } from) return (null, "NoImportedHistory");
        if (day < from) return (null, "BeforeBankHistory");
        if (day > anchor.AsOfDate.AddDays(1)) return (null, "AfterBankReference");
        var sum = posted.Where(m => m.Date >= day && m.Date <= anchor.AsOfDate).Sum(m => m.SignedAmount ?? 0m);
        return (anchor.Amount - sum, null);
    }

    public static bool SameCents(decimal a, decimal b) => Math.Abs(a - b) < Tolerance;

    /// <summary>
    /// Ignoradas que já têm substituto: um efeito ativo da mesma conta, data, valor e direção que não corresponde a outra movimentação bancária. Cada efeito
    /// substitui no máximo uma movimentação. Sem igualdade exata não há substituto: a movimentação continua fora do saldo e visível como ignorada.
    /// </summary>
    public static IReadOnlySet<Guid> ReplacedIgnored(IEnumerable<IgnoredMovementFact> ignored, IEnumerable<LedgerEffectFact> freeEffects)
    {
        var free = freeEffects.GroupBy(e => e).ToDictionary(g => g.Key, g => g.Count());
        var replaced = new HashSet<Guid>();
        foreach (var movement in ignored.OrderBy(m => m.Id))
        {
            if (movement.SignedAmount is not { } amount) continue;
            var key = new LedgerEffectFact(movement.AccountId, movement.Date, amount);
            if (free.GetValueOrDefault(key) == 0) continue;
            free[key]--; replaced.Add(movement.Id);
        }
        return replaced;
    }

    /// <summary>
    /// Débito pendente, datado até a observação, que sozinho tem o valor exato da diferença (banco − calculado). Mais de um candidato é ambíguo e não explica nada.
    /// </summary>
    public static PendingMovementFact? ExplainingPending(decimal? difference, IReadOnlyList<PendingMovementFact> pending, DateOnly asOf)
    {
        if (difference is not < 0m || SameCents(difference.Value, 0m)) return null;
        var candidates = pending.Where(p => p.Date <= asOf && p.SignedAmount is { } amount && SameCents(amount, difference.Value)).Take(2).ToList();
        return candidates.Count == 1 ? candidates[0] : null;
    }

    /// <summary>
    /// Uma classificação por conta, na ordem: (1) sem referência bancária utilizável; (2) diferença: explicada exatamente pelas movimentações em revisão do
    /// intervalo calculado → em revisão, senão divergência identificada; (3) sem diferença: histórico calculável limitado por revisão → em revisão; limitado pelos
    /// dados do banco → histórico incompleto; senão sem divergência. Um débito pendente de mesmo valor só muda o motivo: a divergência continua aberta.
    /// </summary>
    public static (ReconciliationStatus Status, string? Reason) Classify(
        bool hasReference, string? referenceReason, decimal? difference, decimal reviewNetInRange, bool reviewLimitsHistory, string coverageQuality, bool explainedByPending = false)
    {
        if (!hasReference) return (ReconciliationStatus.InsufficientBankReference, referenceReason ?? "NoBankObservation");
        if (difference is null) return (ReconciliationStatus.IncompleteHistory, "CalculatedBalanceUnavailable");
        if (!SameCents(difference.Value, 0m))
            return reviewNetInRange != 0m && SameCents(difference.Value, reviewNetInRange)
                ? (ReconciliationStatus.MovementsInReview, "DifferenceExplainedByReview")
                : (ReconciliationStatus.DivergenceFound, explainedByPending ? "DifferenceExplainedByPending" : reviewNetInRange != 0m ? "PartiallyExplainedByReview" : "UnexplainedDifference");
        if (reviewLimitsHistory) return (ReconciliationStatus.MovementsInReview, "ReviewLimitsCalculableHistory");
        if (coverageQuality is "LimitedByBankData" or "None") return (ReconciliationStatus.IncompleteHistory, coverageQuality);
        return (ReconciliationStatus.NoDivergence, null);
    }
}
