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
        Assert.Null(group.Items);
    }

    [Fact]
    public void MarketplacePurchasesAreGroupedByStoreOfTheSameAccountWithEveryItemAndNeverTeach()
    {
        var card = Guid.NewGuid();
        static PluggyCategorizationCandidate Purchase(Guid link, string description, decimal amount, string hint, bool income = false) => new()
        {
            PostingId = Guid.NewGuid(), AccountLinkId = link, Kind = PluggyPostingKind.CardPurchase, Description = description, Amount = amount, IsIncome = income,
            Reason = "Categoria de origem sem correspondente local ativa: " + hint, OperationType = "PAGAMENTO",
        };

        var groups = ClassificationReviewService.GroupCategoryReview([
            Purchase(card, "AMAZON BR 01/02", 10.10m, "Livros e papelaria"),
            Purchase(card, "AMAZON MARKETPLACE", 20.20m, "Compras"),
            Purchase(card, "Mercadolivre*Loja", 5m, "Vestuário"),
            Purchase(card, "Mercado*Mercadolivre 1/4", 6m, "Compras"),
            Purchase(card, "SHOPEE *Unica", 9m, "Compras"),
            Purchase(Guid.NewGuid(), "AMAZON BR", 500m, "Compras"),
            Purchase(card, "AMAZON BR", 700m, "Compras", income: true),
            Purchase(card, "LOJA DA ESQUINA", 1m, "Compras"),
            Purchase(card, "LOJA DA ESQUINA", 2m, "Compras"),
        ]);

        Assert.Equal(["LOJA DA ESQUINA", "Amazon", "Mercado Livre"], groups.Select(g => g.Description));   // a loja que ensina vem antes
        var amazon = groups[1];
        Assert.Equal((card, 2, "30.30", false, (string?)null), (amazon.AccountLinkId, amazon.Count, amazon.Amount, amazon.CanLearnMerchant, amazon.Reason));
        Assert.Equal(amazon.PostingIds!.Order(), amazon.Items!.Select(i => i.PostingId).Order());
        Assert.Equal(["Compras", "Livros e papelaria"], amazon.Items!.Select(i => i.BankHint).Order());
        Assert.Null(groups[0].Items);
    }
}
