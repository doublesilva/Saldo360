using System.Net;
using Microsoft.EntityFrameworkCore;
using Saldo360.Domain.Pluggy;

namespace Saldo360.Tests.Pluggy;

// Início da importação no cartão: o que decide é a fatura em que o banco cobrou o item. Uma parcela antiga cobrada numa fatura cujo ciclo inteiro é posterior ao início faz parte dela;
// a fatura que já estava em andamento no início continua sendo histórico.
public sealed partial class PluggyFinancialIntegrationTests
{
    [Fact]
    public async Task AnOldCardItemBilledInAnInvoiceFullyInsideTheImportWindowCompletesThatInvoice()
    {
        var c = await ArrangeAsync("card-import-window", seed: false);
        var (current, spanning) = (LatestClosing, LatestClosing.AddMonths(-1));
        var importFrom = spanning.AddDays(-5); // dentro do ciclo da fatura anterior
        Pluggy.BillsByAccount[CardA] = [TotalBill("bill-0", current, 259.96m), TotalBill("bill-1", spanning, 180m)];
        Pluggy.TransactionsByAccount[CardA] =
        [
            CardTx("loja", "LOJA", 150m, current.AddDays(-9), "bill-0"),
            CardTx("late-1", "SERIE ANTIGA 01/02", 110m, importFrom.AddDays(-20), "bill-0", 1, 2),
            CardTx("late-credit", "AMAZON", -0.04m, importFrom.AddDays(-8), "bill-0") with { Type = "CREDIT", OperationType = "OUTROS", Category = "Online shopping" },
            CardTx("history", "COMPRA HISTORICA", 100m, importFrom.AddDays(-3), "bill-1"), CardTx("recent", "COMPRA RECENTE", 80m, importFrom.AddDays(1), "bill-1"),
            CardTx("no-bill", "SEM FATURA", 70m, importFrom.AddDays(-2), ""),
        ];
        var response = await PostAsync(c, $"{Integration(c.Workspace)}/links", new
        {
            connectionId = c.Connection, pluggyAccountId = CardA, mode = "CreateNew", name = "Cartão", closingDay = ClosingDay, dueDay = DueDay, paymentAccountId = await PayerAsync(c),
            importFrom = importFrom.ToString("yyyy-MM-dd"),
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        for (var pass = 0; pass < 2; pass++) // a segunda sincronização não duplica nem desfaz nada
        {
            await SyncAsync(c);

            Assert.Equal((PluggyPostingState.Applied, PluggyPostingKind.CardPurchase), ((await PostingOfAsync("late-1")).State, (await PostingOfAsync("late-1")).Kind));
            Assert.Equal((PluggyPostingState.Applied, PluggyPostingKind.CardCredit), ((await PostingOfAsync("late-credit")).State, (await PostingOfAsync("late-credit")).Kind));
            await using var db = Db();
            Assert.Equal([80m, 110m, 150m], await db.FinancialCreditCardPurchases.OrderBy(p => p.TotalAmount).Select(p => p.TotalAmount).ToListAsync()); // sem a histórica nem a sem fatura
            var bills = await db.PluggyCardBills.AsNoTracking().ToDictionaryAsync(b => b.PluggyBillId);
            Assert.Equal((PluggyBillReconciliation.Reconciled, 259.96m), (bills["bill-0"].Reconciliation, bills["bill-0"].ComponentsTotal));
            Assert.Equal((PluggyBillReconciliation.Incomplete, "MissingHistory"), (bills["bill-1"].Reconciliation, bills["bill-1"].ReconciliationReason));
        }

        Assert.Equal("259.96", Money(InvoiceOf(await OverviewAsync(c, Competence(current)), Competence(current)), "obligation")); // o total do banco não muda
    }
}
