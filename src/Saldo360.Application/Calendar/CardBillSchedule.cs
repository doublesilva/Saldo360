using System.Text.RegularExpressions;

namespace Saldo360.Application.Calendar;

/// <summary>Fatura de cartão com saldo a pagar pela conta pagadora. <c>Index</c> identifica a obrigação na leitura; <c>BankTotal</c> = o total veio do banco (não é estimativa).</summary>
public sealed record CardBillInvoice(int Index, Guid CardId, Guid PayerAccountId, DateOnly Due, decimal Remaining, bool BankTotal = false);

/// <summary>Movimento bancário que já foi reconhecido como pagamento de fatura do cartão, saindo da conta (descrição principal, como o banco envia).</summary>
public sealed record CardBillPaymentHistory(Guid CardId, Guid AccountId, string Description);

public sealed record CardBillSchedule(PendingBankDebit Debit, CardBillInvoice Invoice);

/// <summary>
/// Débito agendado no banco que paga uma fatura do cartão. Evidência exigida: a conta pagadora já pagou fatura DESTE cartão com um movimento de mesma descrição
/// (ex.: "Pagamento de boleto NU PAGAMENTOS SA", "Débito automático Fatura Person Mult Black"), e o agendamento cai a até <see cref="DaysFromDue"/> dias do vencimento.
/// Fatura estimada: o valor agendado substitui a estimativa (o valor e a data do banco são a melhor evidência do que vai sair). Fatura com total do banco: só o
/// agendamento do valor exato a pagar (um valor diferente pode ser pagamento parcial ou mínimo e não é presumido). Só pares únicos nos dois sentidos: a mesma
/// descrição usada para dois cartões com vencimentos próximos não decide nada. Casado, conta uma vez só.
/// </summary>
public static partial class CardBillScheduleMatcher
{
    public const int DaysFromDue = 3;

    public static IReadOnlyList<CardBillSchedule> Match(
        IReadOnlyList<PendingBankDebit> debits, IReadOnlyList<CardBillInvoice> invoices, IReadOnlyList<CardBillPaymentHistory> history)
    {
        if (debits.Count == 0 || invoices.Count == 0 || history.Count == 0) return [];
        var known = history.Select(h => (h.CardId, h.AccountId, Key(h.Description))).ToHashSet();
        var single = debits.Where(d => d.Amount > 0m)
            .Select(d => (Debit: d, Invoices: invoices.Where(i => i.PayerAccountId == d.AccountId && i.Remaining > 0m && (!i.BankTotal || i.Remaining == d.Amount)
                && Math.Abs(i.Due.DayNumber - d.Date.DayNumber) <= DaysFromDue && known.Contains((i.CardId, d.AccountId, Key(d.BankDescription ?? d.Description)))).ToList()))
            .Where(x => x.Invoices.Count == 1).ToList();
        return single.GroupBy(x => x.Invoices[0].Index).Where(g => g.Count() == 1)
            .Select(g => new CardBillSchedule(g.Single().Debit, g.Single().Invoices[0])).ToList();
    }

    public static string Key(string description) => Spaces().Replace(description.Trim(), " ").ToUpperInvariant();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
