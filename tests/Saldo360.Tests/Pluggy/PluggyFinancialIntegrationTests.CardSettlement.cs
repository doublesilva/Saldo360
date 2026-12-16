using System.Text.Json;
using Saldo360.Application.Pluggy;

namespace Saldo360.Tests.Pluggy;

/// <summary>
/// Caso de produção (dez/2026, cartão Nubank PJ), com datas relativas: a fatura de 300,00 foi paga com 250,00 porque o banco abateu 50,00 de estornos lançados depois do fechamento, e uma
/// compra do próprio dia do fechamento ficou para a fatura seguinte. Antes, os 50,00 ficavam vencidos e a compra sumia das duas faturas.
/// </summary>
public sealed partial class PluggyFinancialIntegrationTests
{
    private static PluggyTransaction PendingRefund(string id, decimal amount, DateOnly date, string operation) =>
        CardTx(id, "ESTORNO DE LOJA", -amount, date, "", status: "PENDING") with { OperationType = operation, Type = "CREDIT", Category = "Cashback" };

    /// <summary>Última fatura devolvida pelo banco e a seguinte. A fechada é a de um ciclo atrás, para que pagamento e estornos nunca caiam no futuro, qualquer que seja o dia do teste.</summary>
    private async Task<(JsonElement Closed, JsonElement Next)> PartlyRefundedInvoiceAsync(string user, decimal firstRefund)
    {
        var c = await ArrangeAsync(user, seed: false);
        var closing = LatestClosing.AddMonths(-1);
        var payDate = closing.AddDays(5);
        Pluggy.BillsByAccount[CardA] = Enumerable.Range(0, 4)
            .Select(i => TotalBill($"bill-{i}", closing.AddMonths(-i), i == 0 ? 300m : 100m, i == 0 ? [(250m, payDate)] : null)).ToList();
        Pluggy.TransactionsByAccount[CardA] =
        [
            CardTx("buy", "LOJA", 300m, closing.AddDays(-9), "bill-0"),
            CardTx("old", "ANTIGA", 100m, closing.AddMonths(-1).AddDays(-3), "bill-1"),
            CardTx("closing-day", "MERCADO", 26.90m, closing, "", status: "PENDING"),
            PendingRefund("refund-1", firstRefund, closing.AddDays(3), "OPERACOES_CREDITO_CONTRATADAS_CARTAO"),
            PendingRefund("refund-2", 20m, closing.AddDays(3), "ESTORNO"),
        ];
        Pluggy.TransactionsByAccount[BankA] = [Tx("pay", BankA, DaysAgo(payDate), -250m, operation: "BOLETO", description: "PAGAMENTO", category: "Credit card payment")];
        var bank = await LinkBankAsync(c);
        await LinkCardAsync(c, ClosingDay, DueDay, payer: bank.GetProperty("link").GetProperty("financialAccountId").GetGuid());
        await SyncAsync(c);
        string closed = Competence(closing), next = Competence(LatestClosing);
        return (InvoiceOf(await OverviewAsync(c, closed), closed), InvoiceOf(await OverviewAsync(c, next), next));
    }

    [Fact]
    public async Task RefundsAfterTheClosingSettleTheInvoiceAndAPurchaseLeftOutGoesToTheNextOne()
    {
        var (closed, next) = await PartlyRefundedInvoiceAsync("card-refund-settles", 30m);

        Assert.Equal(("300.00", "250.00", "50.00", "0.00", "Paid"), (Money(closed, "obligation"), Money(closed, "paid"), Money(closed, "credited"), Money(closed, "remaining"), Money(closed, "paymentState")));
        Assert.Equal(("Reconciled", 0), (Money(closed, "reconciliation"), closed.GetProperty("absorbedItems").GetInt32()));
        Assert.Equal("26.90", Money(next.GetProperty("components"), "pendingKnown"));
    }

    [Fact]
    public async Task RefundsThatDoNotExplainTheGapKeepItOwed()
    {
        var (closed, _) = await PartlyRefundedInvoiceAsync("card-refund-gap", 35m);

        Assert.Equal(("0.00", "50.00", "Partial"), (Money(closed, "credited"), Money(closed, "remaining"), Money(closed, "paymentState")));
    }
}
