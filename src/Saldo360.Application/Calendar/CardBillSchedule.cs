using System.Text.RegularExpressions;

namespace Saldo360.Application.Calendar;

/// <summary>Fatura de cartão com saldo a pagar pela conta pagadora. <c>Index</c> identifica a obrigação na leitura; <c>BankTotal</c> = o total veio do banco (não é estimativa).</summary>
public sealed record CardBillInvoice(int Index, Guid CardId, Guid PayerAccountId, DateOnly Due, decimal Remaining, bool BankTotal = false);

/// <summary>Movimento bancário que já foi reconhecido como pagamento de fatura do cartão, saindo da conta (descrição principal, como o banco envia).</summary>
public sealed record CardBillPaymentHistory(Guid CardId, Guid AccountId, string Description);

public sealed record CardBillSchedule(PendingBankDebit Debit, CardBillInvoice Invoice);

/// <summary>Fatura com total informado pelo banco e já paga por inteiro, por qualquer conta.</summary>
public sealed record PaidCardBill(Guid CardId, DateOnly Due, decimal Total);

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

    /// <summary>
    /// Débitos pendentes de faturas que já foram pagas por outro movimento: o banco nunca os efetivou (ex.: a conta deixou de ser atualizada) e contá-los tiraria o mesmo dinheiro
    /// duas vezes. Exige a evidência de <see cref="Match"/> com o valor exato da fatura, e que a data do débito tenha passado há mais de <see cref="DaysFromDue"/> dias: antes disso
    /// o pagamento ainda pode estar em processamento. Se o banco o efetivar depois, ele entra como movimento realizado.
    /// </summary>
    public static IReadOnlySet<Guid> AlreadyPaid(
        IReadOnlyList<PendingBankDebit> debits, IReadOnlyList<PaidCardBill> paid, IReadOnlyList<CardBillPaymentHistory> history, DateOnly today)
    {
        var accountsByCard = history.Select(h => (h.CardId, h.AccountId)).Distinct().ToLookup(h => h.CardId, h => h.AccountId);
        var invoices = paid.SelectMany(bill => accountsByCard[bill.CardId].Select(account => (bill, account)))
            .Select((x, index) => new CardBillInvoice(index, x.bill.CardId, x.account, x.bill.Due, x.bill.Total, BankTotal: true)).ToList();
        return Match(Stale(debits, today), invoices, history).Select(s => s.Debit.Id).ToHashSet();
    }

    /// <summary>Pendentes cuja data passou há mais tempo do que um pagamento leva para ser processado.</summary>
    public static IReadOnlyList<PendingBankDebit> Stale(IReadOnlyList<PendingBankDebit> debits, DateOnly today) => debits.Where(d => d.Date.AddDays(DaysFromDue) < today).ToList();

    public static string Key(string description) => Spaces().Replace(description.Trim(), " ").ToUpperInvariant();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
