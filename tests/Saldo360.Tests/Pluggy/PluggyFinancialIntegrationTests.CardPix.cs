using Microsoft.EntityFrameworkCore;
using Saldo360.Application.Pluggy;
using Saldo360.Domain.Pluggy;
using Saldo360.Domain.Transactions;

namespace Saldo360.Tests.Pluggy;

// Issue #10: Pix pago com o cartão. O banco mostra o mesmo gasto duas vezes: na conta ("Crédito liberado para Pix" + "Pix enviado com cartão") e na fatura (à vista ou em parcelas). A despesa já conta na
// conta: a fatura continua inteira como obrigação, mas no orçamento só entra o que passa do valor original (juros e encargos).
public sealed partial class PluggyFinancialIntegrationTests
{
    private static PluggyTransaction BankPix(string id, decimal amount, DateOnly date, string description, string time) =>
        Tx(id, BankA, 0, amount, operation: "OUTROS", description: description, category: "Transfer - PIX") with { Date = DateTimeOffset.Parse($"{date:yyyy-MM-dd}T{time}Z") };

    private static PluggyTransaction CardPix(string id, string description, decimal amount, DateOnly date, string billId, string category, int? number = null, int? total = null, string status = "POSTED") =>
        CardTx(id, description, amount, date, billId, number, total, status) with { OperationType = "OUTROS", Category = category };

    /// <summary>Fatura fechada de 460,00: loja 150,00 + Pix à vista de 200,00 + parcela 1/3 de 110,00 de um Pix de 300,00. A parcela 2/3 já foi devolvida pelo banco e a 3/3 é projetada.</summary>
    private async Task<Ctx> ArrangeCardPixAsync(string user, bool bankSide = true)
    {
        var c = await ArrangeAsync(user, seed: false);
        var closings = Enumerable.Range(0, 4).Select(i => LatestClosing.AddMonths(-i)).ToList();
        Pluggy.BillsByAccount[CardA] = closings.Select((closing, i) => TotalBill($"bill-{i}", closing, i == 0 ? 460m : 100m)).ToList();
        var (single, series) = (LatestClosing.AddDays(-4), LatestClosing.AddDays(-12));
        Pluggy.TransactionsByAccount[CardA] =
        [
            CardTx("loja", "LOJA", 150m, LatestClosing.AddDays(-9), "bill-0"), CardTx("old", "ANTIGA", 100m, closings[1].AddDays(-3), "bill-1"),
            CardPix("pix-1", "PIX PAULO PEREIRA", 200m, single, "bill-0", "Transfer - PIX"),
            CardPix("pix-3a", "PIX SECRETARIA DA 01/03", 110m, series, "bill-0", "Shopping", 1, 3),
            CardPix("pix-3b", "PIX SECRETARIA DA 02/03", 110m, NextClosing.AddDays(-3), "", "Shopping", 2, 3, "PENDING"),
        ];
        Pluggy.TransactionsByAccount[BankA] = bankSide
            ? [
                BankPix("cred-1", 200m, single, "Crédito liberado para Pix PERSON 3987", "22:25:07"), BankPix("deb-1", -200m, single, "Pix enviado com cartão Paulo Pereira", "22:25:08"),
                BankPix("cred-3", 300m, series.AddDays(1), "Crédito liberado para Pix PERSON 3987", "15:18:03"), BankPix("deb-3", -300m, series.AddDays(1), "Pix enviado com cartão SEFAZ", "15:18:03"),
            ]
            : [];
        var bank = await LinkBankAsync(c);
        var card = await LinkCardAsync(c, ClosingDay, DueDay);
        await SetPayerAsync(c, card.GetProperty("link").GetProperty("creditCardId").GetGuid(), bank.GetProperty("link").GetProperty("financialAccountId").GetGuid());
        await SyncAsync(c);
        return c;
    }

    [Fact]
    public async Task APixPaidWithTheCardStaysInTheInvoiceButOnlyWhatExceedsTheBankExpenseConsumesTheBudget()
    {
        var c = await ArrangeCardPixAsync("card-pix");
        var current = Competence(LatestClosing); var next = Competence(NextClosing);

        // O Pix à vista deixa de pedir decisão: as duas pontas do banco comprovam o que ele é.
        Assert.Equal((PluggyPostingState.Applied, PluggyPostingKind.CardPurchase), ((await PostingOfAsync("pix-1")).State, (await PostingOfAsync("pix-1")).Kind));
        Assert.Null((await PostingOfAsync("pix-1")).Resolution); // reconhecido pela evidência, nunca gravado como decisão do usuário

        // Fatura (obrigação e caixa): inteira, sem mudança.
        Assert.Equal("460.00", Money(InvoiceOf(await OverviewAsync(c, current), current), "obligation"));
        Assert.Equal("110.00", Money(InvoiceOf(await OverviewAsync(c, next), next), "obligation"));

        // Orçamento: 150 da loja + 10 de juros da parcela 1/3 (110 − 300/3). O principal já é despesa da conta.
        Assert.Equal("160.00", Money((await PfBudgetAsync(c, current)).GetProperty("cards"), "realized"));
        Assert.Equal("10.00", Money((await PfBudgetAsync(c, next)).GetProperty("cards"), "committed"));
        Assert.Equal("10.00", Money((await PfBudgetAsync(c, Competence(NextClosing.AddMonths(1)))).GetProperty("cards"), "estimated"));

        // Lançamentos: a linha mostra o valor cobrado na fatura; o impacto no orçamento é só a diferença.
        var ledger = await LedgerAsync(c, current);
        var single = ledger.Single(e => e.GetProperty("card").ValueKind != System.Text.Json.JsonValueKind.Null && e.GetProperty("description").GetString()!.StartsWith("PIX PAULO", StringComparison.Ordinal));
        Assert.Equal(("200.00", "None", "200.00"), (Money(single, "amount"), Money(single, "budgetImpact"), Money(single, "alreadySpent")));
        var part = ledger.Single(e => e.GetProperty("description").GetString()!.Contains("PIX SECRETARIA", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(("110.00", "Consumes", "100.00"), (Money(part, "amount"), Money(part, "budgetImpact"), Money(part, "alreadySpent")));

        // O cabeçalho da fatura usa no orçamento o mesmo valor e diz quanto ficou de fora.
        var page = await JsonGetAsync(c, $"/api/financial-workspaces/{c.Workspace}/financial-entries?competence={current}&groupBy=card&pageSize=100");
        var invoice = page.GetProperty("groups").EnumerateArray().Select(g => g.GetProperty("invoice")).Single(i => i.ValueKind == System.Text.Json.JsonValueKind.Object);
        Assert.Equal(("160.00", "300.00"), (Money(invoice, "budgetTotal"), Money(invoice, "alreadySpent")));

        // Nova sincronização não muda nada.
        await SyncAsync(c);
        Assert.Equal("160.00", Money((await PfBudgetAsync(c, current)).GetProperty("cards"), "realized"));
    }

    [Fact]
    public async Task IfTheBankExpenseIsCancelledTheCardPixCountsInFull()
    {
        var c = await ArrangeCardPixAsync("card-pix-cancelled");
        await using (var db = Db())
        {
            var expense = await db.FinancialTransactions.SingleAsync(t => t.Description.StartsWith("Pix enviado com cartão Paulo"));
            expense.Cancel(expense.CreatedByUserId, DateTimeOffset.UtcNow);
            await db.SaveChangesAsync();
        }

        Assert.Equal("360.00", Money((await PfBudgetAsync(c, Competence(LatestClosing))).GetProperty("cards"), "realized")); // 150 + 200 + 10: o gasto nunca desaparece dos dois lados
    }

    [Fact]
    public async Task WithoutTheTwoBankMovementsACardPixIsNeitherRecognizedNorDiscounted()
    {
        var c = await ArrangeCardPixAsync("card-pix-alone", bankSide: false);

        Assert.Equal((PluggyPostingState.NeedsReview, "Card:UnclassifiedCardOperation"), ((await PostingOfAsync("pix-1")).State, (await PostingOfAsync("pix-1")).Reason));
        Assert.Equal("460.00", Money((await PfBudgetAsync(c, Competence(LatestClosing))).GetProperty("cards"), "realized"));
    }
}
