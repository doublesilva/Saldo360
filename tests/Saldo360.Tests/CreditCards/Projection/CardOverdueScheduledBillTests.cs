using Saldo360.Application.CreditCards.Projection;
using Saldo360.Application.Workspaces;
using Saldo360.Domain.Workspaces;

namespace Saldo360.Tests.CreditCards.Projection;

/// <summary>
/// Fatura vencida cujo pagamento o banco já agendou não está em atraso: o dinheiro sai na data do banco, a mesma regra das despesas da Agenda.
/// Produção, dez/2026: a fatura do Nubank PJ venceu dia 12 com o boleto agendado para o dia 14, e a Visão Geral dizia "Faturas vencidas: falta pagar R$ 1.738,71".
/// </summary>
[Trait("Category", "CORE")]
[Trait("Area", "Cards")]
public sealed class CardOverdueScheduledBillTests
{
    private static readonly DateOnly Today = CardProjectionEngineTests.Today;

    private sealed class Owner : IFinancialWorkspaceRepository
    {
        public Task<FinancialWorkspaceRole?> GetOwnerRoleAsync(Guid workspaceId, Guid userId, CancellationToken ct) => Task.FromResult<FinancialWorkspaceRole?>(FinancialWorkspaceRole.Owner);
        public Task<FinancialWorkspace?> FindPersonalAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<FinancialWorkspace> EnsurePersonalAsync(Guid userId, DateTimeOffset now, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class Facts(CardFacts facts, IReadOnlySet<(Guid CardId, DateOnly Due)> scheduled) : ICardProjectionRepository
    {
        public Task<IReadOnlyList<CardFacts>> LoadAsync(Guid workspaceId, DateOnly today, Guid? cardId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<CardFacts>>([facts]);
        public Task<IReadOnlySet<(Guid CardId, DateOnly Due)>> ScheduledBillsAsync(Guid workspaceId, DateOnly today, CancellationToken cancellationToken) => Task.FromResult(scheduled);
    }

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(Today.ToDateTime(new TimeOnly(15, 0)), TimeSpan.Zero);
    }

    private static async Task<string> OverdueAsync(bool scheduledInTheBank)
    {
        // Fatura de outubro fechada em 1.000,00, vencida em 15/10 e sem pagamento; "hoje" = 29/10.
        var facts = new CardFacts(CardProjectionEngineTests.Card(), CardProjectionEngineTests.StableBills(), [CardProjectionEngineTests.Closed(new DateOnly(2026, 10, 8), 1000m, 1000m)], [], [], []);
        var due = CardProjectionEngine.Compute(facts, Today).Invoices.Single(i => i.Competence == "2026-10").Due;
        Assert.True(due < Today);
        var scheduled = scheduledInTheBank ? new HashSet<(Guid CardId, DateOnly Due)> { (facts.Card.Id, due) } : [];
        var result = await new CardProjectionService(new Owner(), new Facts(facts, scheduled), new Clock()).InvoiceOverviewAsync(Guid.NewGuid(), Guid.NewGuid(), null, default);
        return Assert.Single(result.Value!.Cards).OverdueRemaining;
    }

    [Fact]
    public async Task AnOverdueInvoiceWithoutAScheduledPaymentIsOverdue() => Assert.Equal("1000.00", await OverdueAsync(scheduledInTheBank: false));

    [Fact]
    public async Task AnOverdueInvoiceWhosePaymentIsScheduledInTheBankIsNotOverdue() => Assert.Equal("0.00", await OverdueAsync(scheduledInTheBank: true));
}
