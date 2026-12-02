using Saldo360.Application.Classification;
using Saldo360.Application.Pluggy;
using Saldo360.Domain.Pluggy;

namespace Saldo360.Tests.Application;

[Trait("Category", "CORE")]
[Trait("Area", "Pluggy")]
public sealed class ClassificationReviewGroupingTests
{
    [Fact]
    public void GroupsOnlyEquivalentEntriesFromTheSameAccountDirectionAndReason()
    {
        var account = Guid.NewGuid();
        static PluggyCategorizationCandidate Entry(Guid link, string description, decimal amount, bool income = false, string reason = "Sem evidência", string operation = "PIX") =>
            new()
            {
                AccountLinkId = link, Kind = PluggyPostingKind.BankMovement, Description = description, Amount = amount,
                IsIncome = income, Reason = reason, OperationType = operation,
            };

        var group = Assert.Single(ClassificationReviewService.GroupCategoryReview([
            Entry(account, "Café Central", 8.50m),
            Entry(account, " CAFE  CENTRAL ", 2.50m),
            Entry(Guid.NewGuid(), "Café Central", 500m),
            Entry(account, "Café Central", 800m, income: true),
            Entry(account, "Café Central", 900m, reason: "Evidência divergente"),
            Entry(account, "Café Central", 1000m, operation: "TED"),
        ]));
        Assert.Equal((account, 2, "11.00"), (group.AccountLinkId, group.Count, group.Amount));
    }
}
