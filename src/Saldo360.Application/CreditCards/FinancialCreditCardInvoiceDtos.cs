using Saldo360.Application.CreditCards.Projection;
using Saldo360.Domain.Common;
using Saldo360.Domain.CreditCards;

namespace Saldo360.Application.CreditCards;

public sealed record FinancialCreditCardInvoiceInstallmentDto(Guid InstallmentId, Guid PurchaseId, string PurchaseDescription, int? InstallmentNumber, int? InstallmentCount, string Amount);
public enum InvoicePaymentStatus { Unpaid, PartiallyPaid, Paid }
public sealed record FinancialCreditCardInvoiceDto(Guid Id, Guid CreditCardId, string Competence, DateOnly CycleStartDate, DateOnly ClosingDate, DateOnly DueDate, FinancialCreditCardInvoiceStatus Status, string TotalAmount, string PaidAmount, string RemainingAmount, InvoicePaymentStatus PaymentStatus, IReadOnlyList<FinancialCreditCardInvoiceInstallmentDto> Installments, int InstallmentCount = 0)
{
    /// <summary>Soma dos itens listados. Difere de <c>TotalAmount</c> quando o banco informou outro total ou a fatura aberta ainda tem estimativas.</summary>
    public string RegisteredAmount { get; init; } = "0.00";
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
        if (projection?.Invoices.FirstOrDefault(i => i.InvoiceId == Id) is not { } invoice) return this;
        return this with
        {
            TotalAmount = Money.Format(invoice.Obligation), PaidAmount = Money.Format(invoice.Paid), RemainingAmount = Money.Format(invoice.Remaining),
            CreditedAmount = Money.Format(invoice.Credited), Provisional = invoice.Provisional,
            PaymentStatus = invoice.PaymentState switch
            {
                InvoicePaymentState.Paid or InvoicePaymentState.Overpaid => InvoicePaymentStatus.Paid,
                InvoicePaymentState.Partial => InvoicePaymentStatus.PartiallyPaid,
                _ => InvoicePaymentStatus.Unpaid,
            },
        };
    }
}
/// <summary>Limite do cartão. Nulo = sem base para informar (a tela mostra "Indisponível", nunca zero). <c>Source</c>: Bank, Saldo360 ou Unavailable.</summary>
public sealed record FinancialCreditCardLimitDto(string CreditLimit, string? UsedLimit, string? AvailableLimit, string OverLimitAmount, string Source)
{
    public static FinancialCreditCardLimitDto From(CardInfo card) => new(Money.Format(card.CreditLimit), Optional(card.UsedLimit), Optional(card.AvailableLimit),
        Money.Format(card.CreditLimit > 0m ? Math.Max(0m, (card.UsedLimit ?? 0m) - card.CreditLimit) : 0m), card.LimitSource);

    private static string? Optional(decimal? value) => value is { } amount ? Money.Format(amount) : null;
}
