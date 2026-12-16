using Saldo360.Application.CreditCards.Projection;
using Saldo360.Domain.Pluggy;

namespace Saldo360.Application.Pluggy;

/// <summary>Um Pix cobrado no cartão (à vista, ou a primeira parcela de uma série) e a saída da conta que ele pagou. <c>Principal</c> é o valor do Pix na conta.</summary>
public sealed record CardPixMatch(Guid BankTransactionId, decimal Principal, int Number, int Total)
{
    /// <summary>Parte desta cobrança que já é despesa na conta: o principal dividido pelas parcelas (centavos restantes nas primeiras), nunca mais que o valor cobrado.</summary>
    public decimal AlreadySpent(decimal charged) => CardPixFunding.Share(Principal, Total, Number, charged);
}

/// <summary>
/// Pix pago com o cartão (issue #10). O banco registra o mesmo gasto duas vezes: na conta, um crédito "Crédito liberado para Pix" e uma saída "Pix enviado com cartão" de mesmo valor; na fatura, a cobrança
/// "PIX ..." à vista ou em parcelas. A saída da conta já é a despesa; a cobrança continua sendo obrigação da fatura, e só o que passa do principal (juros) é gasto novo.
/// A evidência é o conjunto das duas pontas da conta com a cobrança: mesma conexão bancária, cobrança até <see cref="MaxDaysToBank"/> dias antes da saída, e valor igual (à vista) ou total das parcelas entre o
/// principal e o principal mais <see cref="MaxCostPerInstallment"/> por parcela. Cada saída paga uma cobrança. Com mais de um par possível decide o nome do favorecido; sem decisão, nada é ligado.
/// </summary>
public static class CardPixFunding
{
    public const int MaxDaysToBank = 3;
    public const decimal MaxCostPerInstallment = 0.10m;
    /// <summary>Diferença de arredondamento aceita entre parcelas da mesma série.</summary>
    private const decimal InstallmentTolerance = 0.05m;
    private const int MinimumPayeeLength = 5;
    private const string CardPrefix = "pix ", BankPrefix = "pix enviado com cartao", CreditPrefix = "credito liberado para pix";

    private sealed record Charge(Guid Id, Guid Connection, string Account, DateOnly Date, decimal Amount, int Number, int Total, string Key)
    {
        public string Payee => Key.Length > CardPrefix.Length ? Key[CardPrefix.Length..].Trim() : string.Empty;
    }
    private sealed record Payment(Guid Id, Guid Connection, string Account, DateOnly Date, decimal Amount, string Payee);

    public static decimal Share(decimal principal, int total, int number, decimal charged)
    {
        if (principal <= 0m || total < 1 || number < 1 || number > total) return 0m;
        var cents = decimal.ToInt64(principal * 100m);
        var share = (cents / total + (number <= cents % total ? 1 : 0)) / 100m;
        return Math.Clamp(share, 0m, Math.Max(0m, charged));
    }

    /// <summary>Cobranças de cartão ligadas, por identificador da transação importada (inclusive as parcelas seguintes de uma série cuja primeira parcela foi ligada).</summary>
    public static IReadOnlyDictionary<Guid, CardPixMatch> Match(IEnumerable<(PluggyImportedTransaction Transaction, PluggyLinkedAccountKind Kind)> imported)
    {
        var rows = imported.ToList();
        var charges = rows.Where(r => r.Kind == PluggyLinkedAccountKind.Card).Select(r => ChargeOf(r.Transaction)).OfType<Charge>().ToList();
        if (charges.Count == 0) return new Dictionary<Guid, CardPixMatch>();
        var payments = PaymentsOf(rows.Where(r => r.Kind == PluggyLinkedAccountKind.Bank).Select(r => r.Transaction));
        var pairs = Pair(charges.Where(c => c.Number == 1).OrderBy(c => c.Date).ThenBy(c => c.Id).ToList(), payments);

        var result = new Dictionary<Guid, CardPixMatch>();
        foreach (var charge in charges)
        {
            if (pairs.TryGetValue(charge.Id, out var own)) { result[charge.Id] = new(own.Id, own.Amount, charge.Number, charge.Total); continue; }
            if (charge.Number == 1) continue;
            // Parcela seguinte: a mesma série (cartão, descrição sem o número, total e valor). Duas séries iguais só servem se tiverem o mesmo principal.
            var origins = charges.Where(c => c.Number == 1 && c.Account == charge.Account && c.Connection == charge.Connection && c.Key == charge.Key && c.Total == charge.Total
                && c.Date <= charge.Date && Math.Abs(c.Amount - charge.Amount) <= InstallmentTolerance).ToList();
            if (origins.Count == 0 || origins.Any(o => !pairs.ContainsKey(o.Id)) || origins.Select(o => pairs[o.Id].Amount).Distinct().Count() != 1) continue;
            result[charge.Id] = new(pairs[origins[^1].Id].Id, pairs[origins[^1].Id].Amount, charge.Number, charge.Total);
        }
        return result;
    }

    private static Charge? ChargeOf(PluggyImportedTransaction t)
    {
        if (!string.Equals(t.Type, "DEBIT", StringComparison.OrdinalIgnoreCase) || t.Date is not { } date || t.Amount is not { } amount || amount == 0m
            || t.Status is not (PluggyTransactionStatus.Posted or PluggyTransactionStatus.Pending) || t.Status == PluggyTransactionStatus.Pending && t.MissingSyncCount > 0) return null;
        var key = CardInstallmentProjector.BaseKey(TextOf(t));
        if (!key.StartsWith(CardPrefix, StringComparison.Ordinal)) return null;
        var (number, total) = t.TotalInstallments is > 1 and var count ? (t.InstallmentNumber ?? 0, count) : (1, 1);
        return number < 1 || number > total ? null : new(t.Id, t.ConnectionId, t.PluggyAccountId, PluggyFinancialMapper.BusinessDate(date), Math.Abs(amount), number, total, key);
    }

    /// <summary>Saídas "Pix enviado com cartão" com o crédito correspondente na mesma conta (mesmo valor, até um dia de distância): as duas juntas provam que o dinheiro veio do cartão.</summary>
    private static List<Payment> PaymentsOf(IEnumerable<PluggyImportedTransaction> bank)
    {
        var posted = bank.Where(t => t.Status == PluggyTransactionStatus.Posted && t.Date is not null && t.Amount is not null)
            .Select(t => (T: t, Text: PluggyFinancialMapper.Normalize(TextOf(t)), Date: PluggyFinancialMapper.BusinessDate(t.Date!.Value), Amount: Math.Abs(t.Amount!.Value))).ToList();
        var credits = posted.Where(x => IsType(x.T, "CREDIT") && x.Text.StartsWith(CreditPrefix, StringComparison.Ordinal)).OrderBy(x => x.Date).ThenBy(x => x.T.Id).ToList();
        var result = new List<Payment>();
        foreach (var debit in posted.Where(x => IsType(x.T, "DEBIT") && x.Text.StartsWith(BankPrefix, StringComparison.Ordinal)).OrderBy(x => x.Date).ThenBy(x => x.T.Id))
        {
            var index = credits.FindIndex(c => c.T.ConnectionId == debit.T.ConnectionId && c.T.PluggyAccountId == debit.T.PluggyAccountId && c.Amount == debit.Amount
                && Math.Abs(c.Date.DayNumber - debit.Date.DayNumber) <= 1);
            if (index < 0) continue;
            credits.RemoveAt(index); // um crédito libera um Pix só
            result.Add(new(debit.T.Id, debit.T.ConnectionId, debit.T.PluggyAccountId, debit.Date, debit.Amount, debit.Text[BankPrefix.Length..].Trim()));
        }
        return result;
    }

    private static Dictionary<Guid, Payment> Pair(List<Charge> charges, List<Payment> payments)
    {
        var pairs = new Dictionary<Guid, Payment>(); var free = payments.ToList();
        void Link(Charge charge, Payment payment) { pairs[charge.Id] = payment; free.Remove(payment); }
        IEnumerable<Charge> Open() => charges.Where(c => !pairs.ContainsKey(c.Id));

        // 1) À vista com o valor exato: a saída mais próxima. Cobranças iguais no mesmo período têm o mesmo principal, então a ordem não muda nenhum valor.
        foreach (var charge in Open().Where(c => c.Total == 1).ToList())
            if (free.Where(p => Fits(charge, p)).OrderBy(p => p.Date).ThenBy(p => p.Id).FirstOrDefault() is { } exact) Link(charge, exact);
        // 2) Pelo favorecido, quando a descrição dos dois lados o traz; 3) pelo que sobrou. Sempre correspondência única nos dois sentidos.
        LinkUnique((charge, payment) => Fits(charge, payment) && SamePayee(charge, payment));
        LinkUnique(Fits);
        return pairs;

        void LinkUnique(Func<Charge, Payment, bool> fits)
        {
            bool progress;
            do
            {
                progress = false;
                foreach (var charge in Open().ToList())
                {
                    var candidates = free.Where(p => fits(charge, p)).Take(2).ToList();
                    if (candidates.Count != 1 || Open().Count(c => fits(c, candidates[0])) != 1) continue;
                    Link(charge, candidates[0]); progress = true;
                }
            } while (progress);
        }
    }

    private static bool Fits(Charge charge, Payment payment)
    {
        if (charge.Connection != payment.Connection || payment.Date.DayNumber - charge.Date.DayNumber is < 0 or > MaxDaysToBank) return false;
        if (charge.Total == 1) return charge.Amount == payment.Amount;
        var financed = charge.Amount * charge.Total;
        return financed >= payment.Amount && financed <= payment.Amount * (1m + MaxCostPerInstallment * charge.Total);
    }

    /// <summary>O cartão corta o nome do favorecido: vale quando o que sobrou dele aparece no nome completo da conta.</summary>
    private static bool SamePayee(Charge charge, Payment payment) => charge.Payee.Length >= MinimumPayeeLength && payment.Payee.Contains(charge.Payee, StringComparison.Ordinal);

    private static bool IsType(PluggyImportedTransaction t, string type) => string.Equals(t.Type, type, StringComparison.OrdinalIgnoreCase);
    private static string? TextOf(PluggyImportedTransaction t) => string.IsNullOrWhiteSpace(t.Description) ? t.DescriptionRaw : t.Description;
}
