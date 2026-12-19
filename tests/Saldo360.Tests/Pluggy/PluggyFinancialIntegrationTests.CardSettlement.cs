using System.Text.Json;
using Microsoft.EntityFrameworkCore;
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
    private async Task<(Ctx Context, JsonElement Link, JsonElement Closed, JsonElement Next)> PartlyRefundedInvoiceAsync(string user, decimal firstRefund, decimal payment = 250m)
    {
        var c = await ArrangeAsync(user, seed: false);
        var closing = LatestClosing.AddMonths(-1);
        var payDate = closing.AddDays(5);
        Pluggy.BillsByAccount[CardA] = Enumerable.Range(0, 4)
            .Select(i => TotalBill($"bill-{i}", closing.AddMonths(-i), i == 0 ? 300m : 100m, i == 0 ? [(payment, payDate)] : null)).ToList();
        Pluggy.TransactionsByAccount[CardA] =
        [
            CardTx("buy", "LOJA", 300m, closing.AddDays(-9), "bill-0"),
            CardTx("old", "ANTIGA", 100m, closing.AddMonths(-1).AddDays(-3), "bill-1"),
            CardTx("closing-day", "MERCADO", 26.90m, closing, "", status: "PENDING"),
            PendingRefund("refund-1", firstRefund, closing.AddDays(3), "OPERACOES_CREDITO_CONTRATADAS_CARTAO"),
            PendingRefund("refund-2", 20m, closing.AddDays(3), "ESTORNO"),
        ];
        Pluggy.TransactionsByAccount[BankA] = [Tx("pay", BankA, DaysAgo(payDate), -payment, operation: "BOLETO", description: "PAGAMENTO", category: "Credit card payment")];
        var bank = await LinkBankAsync(c);
        var card = await LinkCardAsync(c, ClosingDay, DueDay, payer: bank.GetProperty("link").GetProperty("financialAccountId").GetGuid());
        await SyncAsync(c);
        string closed = Competence(closing), next = Competence(LatestClosing);
        return (c, card.GetProperty("link"), InvoiceOf(await OverviewAsync(c, closed), closed), InvoiceOf(await OverviewAsync(c, next), next));
    }

    [Fact]
    public async Task RefundsAfterTheClosingSettleTheInvoiceAndAPurchaseLeftOutGoesToTheNextOne()
    {
        var (_, _, closed, next) = await PartlyRefundedInvoiceAsync("card-refund-settles", 30m);

        Assert.Equal(("300.00", "250.00", "50.00", "0.00", "Paid"), (Money(closed, "obligation"), Money(closed, "paid"), Money(closed, "credited"), Money(closed, "remaining"), Money(closed, "paymentState")));
        Assert.Equal(("Reconciled", 0), (Money(closed, "reconciliation"), closed.GetProperty("absorbedItems").GetInt32()));
        Assert.Equal("26.90", Money(next.GetProperty("components"), "pendingKnown"));
    }

    [Fact]
    public async Task RefundsThatDoNotExplainTheGapKeepItOwed()
    {
        var (_, _, closed, _) = await PartlyRefundedInvoiceAsync("card-refund-gap", 35m);

        Assert.Equal(("0.00", "50.00", "Partial"), (Money(closed, "credited"), Money(closed, "remaining"), Money(closed, "paymentState")));
    }

    /// <summary>A mesma fatura em todas as leituras: visão dos cartões (Agenda), detalhe e resumo de Cartões, obrigações do mês (Visão Geral) e Contas.</summary>
    [Theory]
    [InlineData("same-refund-settles", 30, 250, "50.00", "0.00", "Paid", "Paid")]        // os estornos quitam a diferença
    [InlineData("same-refund-partial", 35, 250, "0.00", "50.00", "Partial", "PartiallyPaid")] // há estorno, mas ele não explica a diferença
    [InlineData("same-payment-partial", 30, 100, "0.00", "200.00", "Partial", "PartiallyPaid")] // pagamento parcial sem estorno que o complete
    public async Task TheSameInvoiceHasTheSameSettlementInEveryScreen(string user, decimal firstRefund, decimal payment, string credited, string remaining, string state, string legacyState)
    {
        var (c, link, agenda, next) = await PartlyRefundedInvoiceAsync(user, firstRefund, payment);
        var cardId = link.GetProperty("creditCardId").GetGuid();
        var competence = Money(agenda, "competence");
        var root = $"/api/financial-workspaces/{c.Workspace}/credit-cards";
        var expected = ("300.00", $"{payment:0}.00", credited, remaining);
        (string?, string?, string?, string?) Card(JsonElement i) => (Money(i, "totalAmount"), Money(i, "paidAmount"), Money(i, "creditedAmount"), Money(i, "remainingAmount"));

        Assert.Equal((expected, state), ((Money(agenda, "obligation"), Money(agenda, "paid"), Money(agenda, "credited"), Money(agenda, "remaining")), Money(agenda, "paymentState")));
        var listed = Assert.Single((await JsonGetAsync(c, $"{root}/{cardId}/invoices?from={competence}&through={competence}")).EnumerateArray().ToList());
        Assert.Equal((expected, legacyState), (Card(listed), Money(listed, "paymentStatus")));
        var detail = await JsonGetAsync(c, $"{root}/{cardId}/invoices/{listed.GetProperty("id").GetGuid()}");
        Assert.Equal((expected, legacyState), (Card(detail), Money(detail, "paymentStatus")));
        var summary = await JsonGetAsync(c, $"{root}/summary?competence={competence}");
        Assert.Equal((remaining, $"{payment:0}.00"), (Money(summary, "periodOutstandingTotal"), Money(summary, "periodPaidTotal")));
        var inSummary = Assert.Single(summary.GetProperty("cards").EnumerateArray().Single().GetProperty("invoices").EnumerateArray().ToList());
        Assert.Equal((expected, legacyState), (Card(inSummary), Money(inSummary, "paymentStatus")));
        var month = (await JsonGetAsync(c, $"{root}/obligation-projection?from={competence}&months=1")).GetProperty("items").EnumerateArray().Single();
        Assert.Equal(remaining, Money(month, "remaining"));
        var account = await JsonGetAsync(c, $"{Integration(c.Workspace)}/links/{link.GetProperty("id").GetGuid()}");
        var bill = account.GetProperty("reconciliation").GetProperty("card").GetProperty("bills").EnumerateArray().Single(b => b.GetProperty("closingDate").GetString() == agenda.GetProperty("closing").GetString());
        Assert.Equal(legacyState, Money(bill, "payment"));

        // A fatura seguinte só existe na projeção: Cartões mostra o mesmo valor da Agenda, estimado e sem registro, em vez de "sem fatura".
        var later = Money(next, "competence");
        var projected = Assert.Single((await JsonGetAsync(c, $"{root}/{cardId}/invoices?from={later}&through={later}")).EnumerateArray().ToList());
        Assert.Equal((JsonValueKind.Null, true, "Unpaid"), (projected.GetProperty("id").ValueKind, projected.GetProperty("provisional").GetBoolean(), Money(projected, "paymentStatus")));
        Assert.Equal((Money(next, "obligation"), Money(next, "remaining"), "26.90"), (Money(projected, "totalAmount"), Money(projected, "remainingAmount"), Money(projected, "knownAmount")));
        var laterSummary = await JsonGetAsync(c, $"{root}/summary?competence={later}");
        var laterOverview = await OverviewAsync(c, later);
        Assert.Equal((Money(laterOverview, "obligation"), Money(laterOverview, "remaining")), (Money(laterSummary, "periodInvoiceTotal"), Money(laterSummary, "periodOutstandingTotal")));
        await using var db = Db();
        Assert.False(await db.FinancialCreditCardInvoices.AnyAsync(i => i.WorkspaceId == c.Workspace && i.Competence == later)); // consultar não grava a fatura
    }

    [Fact]
    public async Task APaymentOfAnInvoiceClosedBeforeTheImportDoesNotBecomeAvailableLimit()
    {
        var c = await ArrangeAsync("limit-before-import", seed: false);
        var (current, old) = (LatestClosing, LatestClosing.AddMonths(-1));
        Pluggy.BillsByAccount[CardA] = [TotalBill("bill-0", current, 150m), TotalBill("bill-1", old, 900m, [(900m, old.AddDays(5))])];
        Pluggy.TransactionsByAccount[CardA] = [CardTx("buy", "LOJA", 150m, current.AddDays(-9), "bill-0"), CardTx("history", "ANTIGA", 900m, old.AddDays(-9), "bill-1")];
        Pluggy.TransactionsByAccount[BankA] = [Tx("pay", BankA, DaysAgo(old.AddDays(5)), -900m, operation: "BOLETO", description: "PAGAMENTO DE FATURA", category: "Credit card payment")];
        var payer = (await LinkBankAsync(c)).GetProperty("link").GetProperty("financialAccountId").GetGuid();
        var created = await PostAsync(c, $"{Integration(c.Workspace)}/links", new
        {
            connectionId = c.Connection, pluggyAccountId = CardA, mode = "CreateNew", name = "Cartão", closingDay = ClosingDay, dueDay = DueDay, paymentAccountId = payer,
            importFrom = old.AddDays(1).ToString("yyyy-MM-dd"),
        });
        Assert.Equal(System.Net.HttpStatusCode.Created, created.StatusCode);
        var link = (await JsonOf(created)).GetProperty("link");
        await SyncAsync(c);
        var cardId = link.GetProperty("creditCardId").GetGuid();
        var root = $"/api/financial-workspaces/{c.Workspace}/credit-cards";
        await using (var db = Db())
        {
            // O pagamento da fatura antiga está registrado; as compras dela não foram importadas.
            Assert.Equal(900m, await db.FinancialCreditCardInvoicePayments.Where(p => p.WorkspaceId == c.Workspace).SumAsync(p => p.Amount));
            await db.PluggyAccountLinks.Where(l => l.CreditCardId == cardId).ExecuteUpdateAsync(s => s.SetProperty(l => l.AvailableCreditLimit, (decimal?)null));
        }

        var limit = await JsonGetAsync(c, $"{root}/{cardId}/limit");
        Assert.Equal(("5000.00", "150.00", "4850.00", "Saldo360"), (Money(limit, "creditLimit"), Money(limit, "usedLimit"), Money(limit, "availableLimit"), Money(limit, "source")));
        var account = (await JsonGetAsync(c, $"{Integration(c.Workspace)}/links/{link.GetProperty("id").GetGuid()}")).GetProperty("reconciliation").GetProperty("card");
        Assert.Equal(("150.00", "4850.00"), (Money(account, "usedLimit"), Money(account, "availableLimit")));
        var overview = (await OverviewAsync(c, Competence(current))).GetProperty("cards").EnumerateArray().Single();
        Assert.Equal("4850.00", Money(overview, "availableLimit"));
        var history = (await JsonGetAsync(c, $"{root}/{cardId}/invoices?from={Competence(old)}&through={Competence(old)}")).EnumerateArray().Single();
        Assert.Equal((true, "0.00"), (history.GetProperty("beforeImport").GetBoolean(), Money(history, "remainingAmount")));

        // Sem nenhuma sincronização e sem limite do banco não há base: indisponível, nunca zero.
        await using (var db = Db()) await db.PluggyAccountLinks.Where(l => l.CreditCardId == cardId).ExecuteUpdateAsync(s => s.SetProperty(l => l.LastSyncedAt, (DateTimeOffset?)null));
        var unavailable = await JsonGetAsync(c, $"{root}/{cardId}/limit");
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null, "Unavailable"), (unavailable.GetProperty("usedLimit").ValueKind, unavailable.GetProperty("availableLimit").ValueKind, Money(unavailable, "source")));
        Assert.Equal(JsonValueKind.Null, (await JsonGetAsync(c, $"{root}/summary?competence={Competence(current)}")).GetProperty("availableLimit").ValueKind);
    }
}
