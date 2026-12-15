using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Saldo360.Tests.Pluggy;

/// <summary>
/// Pagamento de fatura agendado no banco: a conta pagadora já pagou fatura deste cartão com um boleto de mesma descrição, a próxima fatura ainda é estimada e o banco
/// já agendou o boleto perto do vencimento. O saldo projetado conta o valor agendado uma vez só (nem a estimativa somada ao agendamento, nem a estimativa no lugar dele).
/// </summary>
public sealed partial class PluggyFinancialIntegrationTests
{
    private const string NuBoleto = "PAGAMENTO DE BOLETO NU PAGAMENTOS SA";

    private async Task<(Ctx C, Guid Account, DateOnly Due)> ArrangeScheduledCardBillAsync(string user, string scheduledDescription)
    {
        var c = await ArrangeAsync(user, seed: false);
        var nextDue = NextClosing.AddDays(DueDay - ClosingDay);
        Pluggy.BillsByAccount[CardA] = [TotalBill("bill-prev", LatestClosing, 230m, [(230m, Today)])];
        Pluggy.TransactionsByAccount[CardA] =
        [
            CardTx("buy-prev", "LOJA", 230m, LatestClosing.AddDays(-3), "bill-prev"),
            CardTx("pay-card", "PAGAMENTO FATURA", 230m, Today, "") with { Type = "CREDIT", OperationType = "PAGAMENTO_FATURA", Category = null },
            CardTx("buy-open", "MERCADO", 400m, Today, "", status: "PENDING"),
        ];
        Pluggy.TransactionsByAccount[BankA] =
        [
            Tx("pay-bank", BankA, 0, -230m, operation: "BOLETO", description: NuBoleto, category: null),
            Tx("scheduled", BankA, DaysAgo(nextDue.AddDays(1)), -280m, "PENDING", "BOLETO", scheduledDescription, category: null),
        ];
        Pluggy.AccountsByItem[ItemA] = [BankAccount(BankA, ItemA, 2000m), FakePluggyClient.Account(CardA, ItemA, "CREDIT", "5555444433332222")];
        var account = (await LinkBankAsync(c, extra: new { financialScope = "PF" })).GetProperty("link").GetProperty("financialAccountId").GetGuid();
        await LinkCardAsync(c, ClosingDay, DueDay, payer: account);
        await SyncAsync(c);
        return (c, account, nextDue);
    }

    /// <summary>Saída projetada entre a véspera do vencimento e cinco dias depois (o vencimento da fatura estimada e o agendamento do banco caem nesse intervalo).</summary>
    private async Task<decimal> OutflowAroundDueAsync(Ctx c, Guid account, DateOnly due)
    {
        var days = (await JsonGetAsync(c, $"/api/financial-workspaces/{c.Workspace}/financial-calendar/balances?from={Today:yyyy-MM-dd}&through={due.AddDays(5):yyyy-MM-dd}&accountId={account}"))
            .GetProperty("days").EnumerateArray().ToDictionary(d => DateOnly.Parse(d.GetProperty("date").GetString()!), d => decimal.Parse(d.GetProperty("closingBalance").GetString()!, System.Globalization.CultureInfo.InvariantCulture));
        var before = due.AddDays(-1) < Today ? days[Today] : days[due.AddDays(-1)];
        return before - days[due.AddDays(5)];
    }

    /// <summary>Contas e Agenda projetam pelo mesmo motor: o saldo projetado da conta numa data é o fechamento desse dia na Agenda (produção, dez/2026: −10.311,84 × −10.315,41).</summary>
    private async Task AssertAccountProjectionMatchesTheAgendaAsync(Ctx c, Guid account, DateOnly through)
    {
        var agenda = (await JsonGetAsync(c, $"/api/financial-workspaces/{c.Workspace}/financial-calendar/balances?from={Today:yyyy-MM-dd}&through={through:yyyy-MM-dd}&accountId={account}"))
            .GetProperty("days").EnumerateArray().Last().GetProperty("closingBalance").GetString();
        var projection = await JsonGetAsync(c, $"/api/financial-workspaces/{c.Workspace}/accounts/{account}/projection?through={through:yyyy-MM-dd}");
        Assert.Equal(agenda, projection.GetProperty("projectedBalance").GetString());
    }

    [Fact]
    public async Task ABoletoScheduledToTheSameIssuerThatPaidTheLastBillReplacesTheEstimatedInvoiceAndCountsOnce()
    {
        var (c, account, due) = await ArrangeScheduledCardBillAsync("card-bill-scheduled", NuBoleto);
        await using (var db = Db()) Assert.True(await db.PluggyPostings.AnyAsync(p => p.CreditCardInvoicePaymentId != null)); // a evidência: o boleto anterior pagou a fatura deste cartão

        Assert.Equal(280m, await OutflowAroundDueAsync(c, account, due)); // o agendado (280), não a estimativa (400) e nunca 680
        await AssertAccountProjectionMatchesTheAgendaAsync(c, account, due.AddDays(5));
    }

    [Fact]
    public async Task ABillScheduledForTheDayAfterThePeriodDoesNotLeaveTheAccountInsideIt()
    {
        var (c, account, due) = await ArrangeScheduledCardBillAsync("card-bill-after-period", NuBoleto);
        async Task<Dictionary<string, string>> ClosingsAsync(DateOnly through) =>
            (await JsonGetAsync(c, $"/api/financial-workspaces/{c.Workspace}/financial-calendar/balances?from={Today:yyyy-MM-dd}&through={through:yyyy-MM-dd}&accountId={account}"))
                .GetProperty("days").EnumerateArray().ToDictionary(d => d.GetProperty("date").GetString()!, d => d.GetProperty("closingBalance").GetString()!);

        var complete = await ClosingsAsync(due.AddDays(5));
        var untilDue = await ClosingsAsync(due); // vence em due; o banco agendou para o dia seguinte

        Assert.NotEmpty(untilDue);
        Assert.All(untilDue, day => Assert.Equal(complete[day.Key], day.Value));
        await AssertAccountProjectionMatchesTheAgendaAsync(c, account, due);
        var projection = await JsonGetAsync(c, $"/api/financial-workspaces/{c.Workspace}/accounts/{account}/projection?through={due:yyyy-MM-dd}");
        Assert.Equal("0.00", projection.GetProperty("creditCardOutstanding").GetString());
    }

    [Fact]
    public async Task AScheduledDebitWithoutPaymentHistoryForTheCardKeepsTheEstimateAndTheDebitSeparate()
    {
        var (c, account, due) = await ArrangeScheduledCardBillAsync("card-bill-unrelated", "PAGAMENTO DE BOLETO CONDOMINIO");

        Assert.Equal(680m, await OutflowAroundDueAsync(c, account, due)); // sem evidência, nada é presumido: a fatura estimada e o débito agendado seguem separados
        await AssertAccountProjectionMatchesTheAgendaAsync(c, account, due.AddDays(5));
    }
}
