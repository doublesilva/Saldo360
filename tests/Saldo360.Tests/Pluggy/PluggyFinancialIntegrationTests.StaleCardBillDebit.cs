using Microsoft.EntityFrameworkCore;

namespace Saldo360.Tests.Pluggy;

/// <summary>
/// Débito de fatura que ficou pendente no banco depois que a fatura foi paga por outra conta (produção, dez/2026: "BUSINESS", R$ 195,00 de 16/11 na conta PJ antiga, com a fatura
/// quitada em 13/11 pelo Nubank). A instituição parou de atualizar a conta, então o pendente nunca é efetivado nem some: sem esta regra ele desconta do saldo projetado para sempre.
/// </summary>
public sealed partial class PluggyFinancialIntegrationTests
{
    private const string AutomaticBillDebit = "BUSINESS 0503-3314";

    /// <summary>Saída projetada da conta antiga entre ontem (realizado) e amanhã (projetado): só o débito pendente pode estar nesse intervalo.</summary>
    private async Task<decimal> StaleDebitOutflowAsync(string user, string pendingDescription = AutomaticBillDebit, decimal pendingAmount = 195m, decimal paidByTheOtherAccount = 195m)
    {
        var c = await ArrangeAsync(user, seed: false);
        DateOnly closing = LatestClosing.AddMonths(-1), previousClosing = LatestClosing.AddMonths(-2);
        DateOnly due = closing.AddDays(DueDay - ClosingDay), previousDue = previousClosing.AddDays(DueDay - ClosingDay);
        Pluggy.BillsByAccount[CardA] =
        [
            TotalBill("bill-previous", previousClosing, 195m, [(195m, previousDue)]),
            TotalBill("bill-paid", closing, 195m, [(paidByTheOtherAccount, due.AddDays(-2))]),
        ];
        Pluggy.TransactionsByAccount[CardA] =
        [
            CardTx("buy-previous", "CONTABILIDADE", 195m, previousClosing.AddDays(-3), "bill-previous"),
            CardTx("buy-paid", "CONTABILIDADE", 195m, closing.AddDays(-3), "bill-paid"),
        ];
        Pluggy.TransactionsByAccount[BankA] =
        [
            Tx("pay-previous", BankA, DaysAgo(previousDue.AddDays(1)), -195m, operation: "OUTROS", description: AutomaticBillDebit, category: "Credit card payment"),
            Tx("stale", BankA, DaysAgo(due.AddDays(1)), -pendingAmount, "PENDING", "OUTROS", pendingDescription, category: "Credit card payment"),
        ];
        Pluggy.TransactionsByAccount[BankB] =
            [Tx("pay-other", BankB, DaysAgo(due.AddDays(-2)), -paidByTheOtherAccount, operation: "BOLETO", description: "PAGAMENTO EFETUADO ITAU UNIBANCO HOLDING", category: "Credit card payment")];
        Pluggy.AccountsByItem[ItemA] = [BankAccount(BankA, ItemA, 1000m), BankAccount(BankB, ItemA, 1000m), FakePluggyClient.Account(CardA, ItemA, "CREDIT", "5555444433332222")];
        var account = (await LinkBankAsync(c, extra: new { financialScope = "PJ" })).GetProperty("link").GetProperty("financialAccountId").GetGuid();
        await LinkBankAsync(c, BankB, "Conta nova", new { financialScope = "PJ" });
        await LinkCardAsync(c, ClosingDay, DueDay, payer: account);
        await SyncAsync(c);
        await using (var db = Db())
            Assert.Equal(2, await db.FinancialCreditCardInvoicePayments.CountAsync(p => p.WorkspaceId == c.Workspace)); // a evidência: cada fatura foi paga por uma conta

        var days = (await JsonGetAsync(c, $"/api/financial-workspaces/{c.Workspace}/financial-calendar/balances?from={Today.AddDays(-1):yyyy-MM-dd}&through={Today.AddDays(1):yyyy-MM-dd}&accountId={account}"))
            .GetProperty("days").EnumerateArray().Select(d => decimal.Parse(d.GetProperty("closingBalance").GetString()!, System.Globalization.CultureInfo.InvariantCulture)).ToList();
        await AssertAccountProjectionMatchesTheAgendaAsync(c, account, Today.AddDays(1));
        return days[0] - days[^1];
    }

    [Fact]
    public async Task AStalePendingDebitOfABillThatAnotherAccountAlreadyPaidDoesNotLeaveTheProjectedBalance() =>
        Assert.Equal(0m, await StaleDebitOutflowAsync("stale-bill-debit"));

    [Theory]
    [InlineData("stale-bill-other-debit", "CONDOMINIO", 195)]
    [InlineData("stale-bill-other-amount", AutomaticBillDebit, 120)]
    public async Task AStalePendingDebitWithoutTheEvidenceOfThePaidBillStillCounts(string user, string description, int amount) =>
        Assert.Equal(amount, await StaleDebitOutflowAsync(user, description, amount));
}
