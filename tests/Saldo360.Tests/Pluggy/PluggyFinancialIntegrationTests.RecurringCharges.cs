using Microsoft.EntityFrameworkCore;
using Saldo360.Domain.Recurrences;
using Saldo360.Infrastructure.CreditCards;

namespace Saldo360.Tests.Pluggy;

public sealed partial class PluggyFinancialIntegrationTests
{
    [Fact]
    public async Task ThreeConfirmedMonthlyCardChargesCreateOneRecurrenceAndUserDeactivationIsPreserved()
    {
        var c = await ArrangeAsync("card02-recurring", seed: false);
        var closings = Enumerable.Range(0, 3).Select(i => LatestClosing.AddMonths(-i)).Order().ToList();
        Pluggy.BillsByAccount[CardA] = closings.Select((closing, index) => TotalBill($"rec-bill-{index}", closing, 49.90m)).ToList();
        var charges = closings.Select((closing, index) =>
            CardTx($"rec-{index}", "STREAMING PLUS", 49.90m, closing.AddDays(-3), $"rec-bill-{index}")).ToList();
        Pluggy.TransactionsByAccount[CardA] = charges.Skip(1).ToList();

        await LinkCardAsync(c, ClosingDay, DueDay);
        await SyncAsync(c);
        await using (var candidateDb = Db())
        {
            var candidate = await candidateDb.FinancialRecurrences.SingleAsync(x => x.WorkspaceId == c.Workspace);
            Assert.Equal((RecurrenceStatus.Paused, 2, "Candidate"), (candidate.Status, candidate.EvidenceCount, candidate.DetectionConfidence));
        }
        Pluggy.TransactionsByAccount[CardA] = charges;
        await SyncAsync(c);

        Guid recurrenceId;
        await using (var db = Db())
        {
            var recurrence = await db.FinancialRecurrences.SingleAsync(x => x.WorkspaceId == c.Workspace);
            recurrenceId = recurrence.Id;
            Assert.Equal((RecurrenceOrigin.PluggyDetected, 3, "High", false),
                (recurrence.Origin, recurrence.EvidenceCount, recurrence.DetectionConfidence, recurrence.IsEstimated));
            recurrence.Archive(DateTimeOffset.UtcNow);
            await db.SaveChangesAsync();
        }

        await SyncAsync(c);

        await using var verification = Db();
        var preserved = await verification.FinancialRecurrences.SingleAsync(x => x.WorkspaceId == c.Workspace);
        Assert.Equal((recurrenceId, RecurrenceStatus.Archived, true), (preserved.Id, preserved.Status, preserved.IsUserAdjusted));
    }

    /// <summary>A compra efetiva importada é a evidência de que a assinatura já foi cobrada: sem ela, a mesma cobrança entraria na fatura e na projeção.</summary>
    [Fact]
    public async Task ASubscriptionAlreadyChargedByTheBankIsNotProjectedAgainInTheSameCycle()
    {
        var c = await ArrangeAsync("card-assinatura-cobrada", seed: false);
        Pluggy.TransactionsByAccount[CardA] = [CardTx("assinatura-1", "STREAMING PLUS", 49.90m, Today, "")];
        await LinkCardAsync(c, ClosingDay, DueDay);
        var category = await CreateCategoryAsync(c, "Assinaturas", "Expense");
        await SyncAsync(c);
        await using var db = Db();
        var card = (await db.FinancialCreditCards.AsNoTracking().SingleAsync(x => x.WorkspaceId == c.Workspace)).Id;
        foreach (var description in new[] { "STREAMING PLUS", "ACADEMIA" })
        {
            var created = await PostAsync(c, $"/api/financial-workspaces/{c.Workspace}/recurrences", new
            {
                creditCardId = card, categoryId = category, type = "Expense", description, amount = "49.90", isEstimated = false, frequency = "Monthly", interval = 1, startDate = Today, dayOfMonth = Today.Day,
            });
            Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        }

        var facts = Assert.Single(await CardProjectionRepository.Create(db).LoadAsync(c.Workspace, Today, null, default));

        List<DateOnly> DatesOf(string description) => facts.Recurring!.Where(r => r.Description == description).Select(r => r.ChargeDate).Order().ToList();
        var notCharged = DatesOf("ACADEMIA");
        Assert.Equal(Today, notCharged[0]); // sem cobrança no banco, a deste ciclo é projetada
        Assert.Equal(notCharged.Skip(1), DatesOf("STREAMING PLUS")); // já cobrada: só os próximos ciclos
    }
}
