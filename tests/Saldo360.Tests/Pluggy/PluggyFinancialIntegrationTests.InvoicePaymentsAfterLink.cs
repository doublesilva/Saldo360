using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Saldo360.Domain.Pluggy;

namespace Saldo360.Tests.Pluggy;

/// <summary>
/// FAT-01: o pagamento bancário já importado (como saída comum) é reconhecido como pagamento da fatura quando a fatura do banco chega depois, sem nova saída e sem segundo consumo.
/// Reproduz a ordem vista em produção: conta bancária sincronizada primeiro, cartão vinculado depois e a fatura do banco só na sincronização seguinte.
/// </summary>
public sealed partial class PluggyFinancialIntegrationTests
{
    private async Task<(int Transactions, int Payments, string RealizedExpense)> PaymentStateAsync(Ctx c)
    {
        await using var db = Db();
        var calendar = await JsonGetAsync(c, $"/api/financial-workspaces/{c.Workspace}/financial-calendar?from={D(40)}&through={D(0)}");
        return ((await CoreAsync(c.Workspace)).Count, await db.FinancialCreditCardInvoicePayments.CountAsync(), calendar.GetProperty("summary").GetProperty("realizedExpense").GetString()!);
    }

    [Fact]
    public async Task ABankPaymentImportedBeforeTheCardAndItsBillIsRecognizedLaterWithoutANewOutflowOrASecondConsumption()
    {
        var c = await ArrangeAsync("fat01-order", seed: false);
        Pluggy.TransactionsByAccount[BankA] = [Tx("pay-bank", BankA, 10, -230m, operation: "PIX", description: "DEBITO AUTOMATICO FATURA", category: null), Tx("other", BankA, 4, -12m)];
        var bankLink = await LinkBankAsync(c);
        await SyncAsync(c);
        var beforeCard = await PaymentStateAsync(c);
        Assert.Equal((2, 0), (beforeCard.Transactions, beforeCard.Payments)); // o débito é, por enquanto, uma saída comum

        // O cartão é vinculado depois e o banco ainda não devolveu nenhuma fatura (como em produção, logo após o vínculo).
        SeedCard(Tx("pay-card", CardA, 10, 230m, operation: "PAGAMENTO_FATURA", description: "PAGAMENTO FATURA", type: "CREDIT", category: null));
        Pluggy.BillsByAccount[CardA] = [];
        var cardLink = await LinkCardAsync(c, Today.AddDays(-15).Day, Today.AddDays(-8).Day, payer: bankLink.GetProperty("link").GetProperty("financialAccountId").GetGuid());
        await SyncAsync(c);
        var withoutBills = await PaymentStateAsync(c);
        Assert.Equal(0, withoutBills.Payments); // sem fatura do banco, nada é quitado nem inventado
        Assert.Equal(beforeCard.RealizedExpense, withoutBills.RealizedExpense);
        await using (var db = Db()) Assert.Contains(await db.PluggyPostings.AsNoTracking().Where(p => p.State == PluggyPostingState.NeedsReview).Select(p => p.Reason).ToListAsync(), reason => reason is "NoInvoiceForPayment" or "CreditWithoutBillReference");

        // A fatura do banco chega na próxima sincronização.
        SeedBill(230m);
        await SyncAsync(c);
        var recognized = await PaymentStateAsync(c);

        Assert.Equal(1, recognized.Payments);
        Assert.Equal((beforeCard.Transactions, beforeCard.RealizedExpense), (recognized.Transactions, recognized.RealizedExpense)); // a saída já registrada foi preservada, sem outra
        var cardId = cardLink.GetProperty("link").GetProperty("creditCardId").GetGuid();
        var invoices = await JsonGetAsync(c, $"/api/financial-workspaces/{c.Workspace}/credit-cards/{cardId}/invoices?from={Today.AddMonths(-3):yyyy-MM}&through={Today.AddMonths(3):yyyy-MM}");
        var invoice = invoices.EnumerateArray().Single(i => i.GetProperty("id").ValueKind != JsonValueKind.Null);
        Assert.Equal(("230.00", "230.00", "0.00", "Paid"), (invoice.GetProperty("totalAmount").GetString(), invoice.GetProperty("paidAmount").GetString(), invoice.GetProperty("remainingAmount").GetString(), invoice.GetProperty("paymentStatus").GetString()));

        await SyncAsync(c); // repetir não duplica
        Assert.Equal(recognized, await PaymentStateAsync(c));
    }

    [Fact]
    public async Task InvoicesClosedBeforeTheImportStartDateAreHistoryAndNeverBecomeOverdueObligations()
    {
        var c = await ArrangeAsync("fat01-cutoff", seed: false);
        SeedCycle(190m); // bill-0 fechou há 46 dias (10,00) e bill-1 há 15 dias (190,00); nenhum pagamento
        var payer = (await JsonOf(await PostAsync(c, $"/api/financial-workspaces/{c.Workspace}/accounts", new { name = "Pagadora", type = "Checking", financialScope = "PF" }))).GetProperty("id").GetGuid();
        var link = await PostAsync(c, $"{Integration(c.Workspace)}/links", new
        {
            connectionId = c.Connection, pluggyAccountId = CardA, mode = "CreateNew", name = "Cartão", closingDay = Today.AddDays(-15).Day, dueDay = Today.AddDays(-8).Day, paymentAccountId = payer, importFrom = D(30),
        });
        Assert.Equal(System.Net.HttpStatusCode.Created, link.StatusCode);
        await SyncAsync(c);

        await using var db = Db();
        Assert.Equal(2, await db.FinancialCreditCardInvoices.CountAsync()); // o banco devolveu as duas faturas: ambas ficam registradas para rastreio
        // O transbordo é o que venceu ANTES do primeiro mês consultado. A fatura de 190 venceu há 8 dias: consultar o mês corrente a partir do dia 9 a colocaria DENTRO do período
        // (e não no transbordo), então o período é o mês seguinte ao vencimento, o que vale em qualquer dia do mês.
        var firstMonth = Today.AddDays(-8).AddMonths(1);
        var projection = await JsonGetAsync(c, $"/api/financial-workspaces/{c.Workspace}/credit-cards/obligation-projection?from={firstMonth:yyyy-MM}&months=1");

        // Só a fatura que fechou depois do corte (190) é obrigação em atraso; a de antes do corte (10) é histórico e não soma.
        Assert.Equal("190.00", projection.GetProperty("carryover").GetString());
    }
    [Fact]
    public async Task ThePaymentOfAnInvoiceClosedBeforeTheImportStartDateIsConsumptionWhileTheTrackedInvoicePaymentIsNot()
    {
        var c = await ArrangeAsync("fat01-history-consumption", seed: false);
        SeedCycle(190m); // bill-0 (10,00) fechou há 46 dias, antes do corte; bill-1 (190,00) fechou há 15 dias, depois do corte
        var payer = (await JsonOf(await PostAsync(c, $"/api/financial-workspaces/{c.Workspace}/accounts", new { name = "Pagadora", type = "Checking", financialScope = "PF" }))).GetProperty("id").GetGuid();
        var link = await JsonOf(await PostAsync(c, $"{Integration(c.Workspace)}/links", new
        {
            connectionId = c.Connection, pluggyAccountId = CardA, mode = "CreateNew", name = "Cartão", closingDay = Today.AddDays(-15).Day, dueDay = Today.AddDays(-8).Day, paymentAccountId = payer, importFrom = D(30),
        }));
        await SyncAsync(c);
        var card = link.GetProperty("link").GetProperty("creditCardId").GetGuid();
        Guid InvoiceClosing(int daysAgo) { using var db = Db(); return db.FinancialCreditCardInvoices.AsNoTracking().Single(i => i.ClosingDate == Today.AddDays(-daysAgo)).Id; }
        async Task Pay(Guid invoice, string amount) => Assert.Equal(System.Net.HttpStatusCode.Created, (await PostAsync(c, $"/api/financial-workspaces/{c.Workspace}/credit-cards/{card}/invoices/{invoice}/payments",
            new { operationId = Guid.NewGuid(), financialAccountId = payer, paymentDate = Today, amount })).StatusCode);
        await Pay(InvoiceClosing(46), "10.00");
        await Pay(InvoiceClosing(15), "190.00");

        // A fatura histórica não entra no consumo do cartão (FAT-01): o pagamento dela é a evidência do gasto e conta como consumo (despesa bancária).
        // A fatura acompanhada entra pelo total do banco; o pagamento dela continua sendo só pagamento de fatura, sem consumo em dobro.
        var plan = await JsonGetAsync(c, $"/api/financial-workspaces/{c.Workspace}/financial-dashboard/plan-actual?competence={Today:yyyy-MM}&scope=account&accountId={payer}");
        static string Component(JsonElement indicator, string code) => indicator.GetProperty("components").EnumerateArray().Single(x => x.GetProperty("code").GetString() == code).GetProperty("amount").GetString()!;
        var cash = plan.GetProperty("expenses").GetProperty("cashFlow");
        Assert.Equal(("200.00", "10.00", "190.00"), (cash.GetProperty("realized").GetString(), Component(cash, "BankExpenses"), Component(cash, "CardInvoicePayments")));
        Assert.Equal("10.00", Component(plan.GetProperty("expenses").GetProperty("consumption"), "BankExpenses"));
    }
}
