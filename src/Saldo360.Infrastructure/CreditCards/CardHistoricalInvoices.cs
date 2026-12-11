using Saldo360.Domain.CreditCards;
using Saldo360.Domain.Pluggy;
using Saldo360.Infrastructure.Persistence;

namespace Saldo360.Infrastructure.CreditCards;

/// <summary>
/// FAT-01: a fatura de cartão vinculado que fechou antes da data inicial de importação (<see cref="PluggyAccountLink.ImportFrom"/>) é histórico. A composição dela
/// não foi importada e a projeção do cartão a ignora (<c>CardProjectionRepository</c>), então o consumo do cartão naquela competência é zero.
/// O pagamento dessa fatura é a única evidência do que foi gasto e por isso conta como consumo, não como "pagamento de fatura" a descontar.
/// </summary>
internal static class CardHistoricalInvoices
{
    /// <summary>Pagamentos ativos de faturas históricas (fora do corte), com o lançamento bancário que os registrou.</summary>
    public static IQueryable<FinancialCreditCardInvoicePayment> Payments(Saldo360DbContext db, Guid workspaceId) =>
        from payment in db.FinancialCreditCardInvoicePayments
        join invoice in db.FinancialCreditCardInvoices on payment.InvoiceId equals invoice.Id
        where payment.WorkspaceId == workspaceId && invoice.WorkspaceId == workspaceId && payment.Status == FinancialCreditCardInvoicePaymentStatus.Active
            && db.PluggyAccountLinks.Any(l => l.WorkspaceId == workspaceId && l.Kind == PluggyLinkedAccountKind.Card && l.CreditCardId == invoice.CreditCardId
                && l.ImportFrom != null && invoice.ClosingDate < l.ImportFrom)
        select payment;
}
