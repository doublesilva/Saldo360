using Microsoft.EntityFrameworkCore;
using Saldo360.Domain.CreditCards;
using Saldo360.Domain.Pluggy;
using Saldo360.Infrastructure.Persistence;

namespace Saldo360.Infrastructure.CreditCards;

internal static class FinancialCreditCardInvoiceTotals
{
    public static async Task<decimal> TotalAsync(
        Saldo360DbContext db, Guid workspaceId, Guid invoiceId, CancellationToken cancellationToken)
    {
        var installments = await db.FinancialCreditCardInstallments.AsNoTracking()
            .Where(item => item.WorkspaceId == workspaceId && item.InvoiceId == invoiceId && item.Status == CreditCardInstallmentStatus.Active)
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
        var historical = await db.FinancialCreditCardImportedInstallments.AsNoTracking()
            .Where(item => item.WorkspaceId == workspaceId && item.InvoiceId == invoiceId && item.IsHistorical && item.Status == FinancialCreditCardImportedInstallmentStatus.Active)
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
        var adjustments = await db.FinancialCreditCardInvoiceAdjustments.AsNoTracking()
            .Where(item => item.WorkspaceId == workspaceId && item.InvoiceId == invoiceId && item.Status == FinancialCreditCardInvoiceAdjustmentStatus.Active)
            .SumAsync(item => (decimal?)(item.Nature == FinancialCreditCardInvoiceAdjustmentNature.Debit ? item.Amount : -item.Amount), cancellationToken) ?? 0m;
        return installments + historical + adjustments;
    }

    public static async Task<decimal> PaidAsync(
        Saldo360DbContext db, Guid workspaceId, Guid invoiceId, CancellationToken cancellationToken) =>
        await db.FinancialCreditCardInvoicePayments.AsNoTracking()
            .Where(item => item.WorkspaceId == workspaceId && item.InvoiceId == invoiceId && item.Status == FinancialCreditCardInvoicePaymentStatus.Active)
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;

    public static async Task<Dictionary<Guid, decimal>> ReportedPaymentsAsync(
        Saldo360DbContext db, Guid workspaceId, IReadOnlyCollection<Guid> billIds, DateOnly today, CancellationToken ct) =>
        billIds.Count == 0 ? [] : await (from payment in db.PluggyCardBillPayments.AsNoTracking()
                                       join bill in db.PluggyCardBills.AsNoTracking() on payment.BillId equals bill.Id
                                       where payment.WorkspaceId == workspaceId && bill.WorkspaceId == workspaceId
                                           && billIds.Contains(bill.Id) && bill.Currency != null && bill.Currency.ToUpper() == "BRL"
                                           && payment.PaymentDate <= today && payment.Amount > 0m
                                       group payment by bill.Id into payments
                                       select new { Id = payments.Key, Total = payments.Sum(p => p.Amount) })
        .ToDictionaryAsync(row => row.Id, row => row.Total, ct);

    public static async Task<decimal> ReportedPaymentForInvoiceAsync(
        Saldo360DbContext db, Guid workspaceId, Guid cardId, DateOnly closing, DateOnly today, CancellationToken ct)
    {
        var bills = await (from link in db.PluggyAccountLinks.AsNoTracking()
                           join bill in db.PluggyCardBills.AsNoTracking() on link.Id equals bill.AccountLinkId
                           where link.WorkspaceId == workspaceId && bill.WorkspaceId == workspaceId && link.Kind == PluggyLinkedAccountKind.Card
                               && link.CreditCardId == cardId && bill.ClosingDate == closing
                               && (link.ImportFrom == null || closing >= link.ImportFrom)
                           select bill.Id).Take(2).ToListAsync(ct);
        return bills.Count == 1 ? (await ReportedPaymentsAsync(db, workspaceId, bills, today, ct)).GetValueOrDefault(bills[0]) : 0m;
    }
}
