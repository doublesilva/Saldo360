using Saldo360.Application.CreditCards.Projection;
using Saldo360.Domain.Common;
using Saldo360.Domain.CreditCards;

namespace Saldo360.Application.CreditCards;

public sealed record FinancialCreditCardInvoiceInstallmentDto(Guid InstallmentId, Guid PurchaseId, string PurchaseDescription, int? InstallmentNumber, int? InstallmentCount, string Amount);
public enum InvoicePaymentStatus { Unpaid, PartiallyPaid, Paid }
/// <summary>Fatura do cartão. <c>Id</c> nulo = ainda não registrada: existe só na projeção (a mesma da Agenda), não tem itens nem aceita pagamento.</summary>
public sealed record FinancialCreditCardInvoiceDto(Guid? Id, Guid CreditCardId, string Competence, DateOnly CycleStartDate, DateOnly ClosingDate, DateOnly DueDate, FinancialCreditCardInvoiceStatus Status, string TotalAmount, string PaidAmount, string RemainingAmount, InvoicePaymentStatus PaymentStatus, IReadOnlyList<FinancialCreditCardInvoiceInstallmentDto> Installments, int InstallmentCount = 0)
{
    /// <summary>Soma dos itens listados. Difere de <c>TotalAmount</c> quando o banco informou outro total ou a fatura aberta ainda tem estimativas.</summary>
    public string RegisteredAmount { get; init; } = "0.00";
    /// <summary>O que já se conhece da fatura: total do banco quando fechada; senão itens registrados, pendentes no banco e parcelas informadas, sem estimativas.</summary>
    public string KnownAmount { get; init; } = "0.00";
    /// <summary>Parte do total abatida por estornos, com evidência exata. Já descontada de <c>RemainingAmount</c>.</summary>
    public string CreditedAmount { get; init; } = "0.00";
    /// <summary>Fatura ainda não fechada pelo banco: total e restante são estimativa.</summary>
    public bool Provisional { get; init; }
    /// <summary>Fatura fechada antes do início da importação: histórico, sem valor a pagar.</summary>
    public bool BeforeImport { get; init; }

    /// <summary>
    /// Aplica a liquidação calculada pelo motor de obrigações (a mesma da Agenda e da Visão Geral). Sem projeção correspondente, vale a soma dos itens registrados.
    /// </summary>
    public FinancialCreditCardInvoiceDto Settle(CardProjection? projection, bool beforeImport)
    {
        if (beforeImport) return this with { BeforeImport = true, RemainingAmount = "0.00" };
        return Id is { } id && projection?.Invoices.FirstOrDefault(i => i.InvoiceId == id) is { } invoice ? With(invoice) : this;
    }

    /// <summary>Faturas com valor que só existem na projeção: ainda sem registro, sempre estimadas.</summary>
    public static IEnumerable<FinancialCreditCardInvoiceDto> Projected(CardProjection projection) =>
        projection.Invoices.Where(i => i.InvoiceId is null && i.Obligation != 0m).Select(i =>
            new FinancialCreditCardInvoiceDto(null, i.CardId, i.Competence, i.CycleStart, i.Closing, i.Due, FinancialCreditCardInvoiceStatus.Open, "0.00", "0.00", "0.00", InvoicePaymentStatus.Unpaid, []).With(i));

    private FinancialCreditCardInvoiceDto With(CardInvoiceProjection invoice) => this with
    {
        TotalAmount = Money.Format(invoice.Obligation), PaidAmount = Money.Format(invoice.Paid), RemainingAmount = Money.Format(invoice.Remaining),
        KnownAmount = Money.Format(invoice.Provisional ? invoice.Composition + invoice.PendingKnown + invoice.KnownInstallments : invoice.Obligation),
        CreditedAmount = Money.Format(invoice.Credited), Provisional = invoice.Provisional,
        PaymentStatus = invoice.PaymentState switch
        {
            InvoicePaymentState.Paid or InvoicePaymentState.Overpaid => InvoicePaymentStatus.Paid,
            InvoicePaymentState.Partial => InvoicePaymentStatus.PartiallyPaid,
            _ => InvoicePaymentStatus.Unpaid,
        },
    };
}
/// <summary>Limite do cartão. Nulo = sem base para informar (a tela mostra "Indisponível", nunca zero). <c>Source</c>: Bank, Saldo360 ou Unavailable.</summary>
public sealed record FinancialCreditCardLimitDto(string CreditLimit, string? UsedLimit, string? AvailableLimit, string OverLimitAmount, string Source)
{
    public static FinancialCreditCardLimitDto From(CardInfo card) => new(Money.Format(card.CreditLimit), Optional(card.UsedLimit), Optional(card.AvailableLimit),
        Money.Format(card.CreditLimit > 0m ? Math.Max(0m, (card.UsedLimit ?? 0m) - card.CreditLimit) : 0m), card.LimitSource);

    private static string? Optional(decimal? value) => value is { } amount ? Money.Format(amount) : null;
}
