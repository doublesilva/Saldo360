using Saldo360.Application.Budgets;
using Saldo360.Application.CreditCards.Projection;
using Saldo360.Application.Dashboard.Overview;
using Saldo360.Domain.Categories;
using static Saldo360.Application.Dashboard.Overview.IncomeCommitmentCalculator;

namespace Saldo360.Tests.Application;

/// <summary>FINUX-40: parte da renda recorrente comprometida com dívidas, financiamentos e parcelas de cartão, sem contar a mesma parcela duas vezes.</summary>
[Trait("Category", "CORE")]
[Trait("Area", "Dashboard")]
public sealed class IncomeCommitmentCalculatorTests
{
    private static readonly DateOnly Window = new(2026, 7, 1);
    private static readonly Guid Loan = Guid.CreateVersion7(), Food = Guid.CreateVersion7(), Pf = Guid.CreateVersion7(), Pj = Guid.CreateVersion7(), Card = Guid.CreateVersion7(), LooseCard = Guid.CreateVersion7();
    private static readonly Dictionary<Guid, Guid> Payers = new() { [Card] = Pf };

    private static BudgetFact Fact(BudgetFactOrigin origin, decimal amount, Guid? category = null, Guid? account = null, Guid? card = null, int? installments = null, bool invoiceFinancing = false, decimal alreadySpent = 0m) =>
        new(origin, Guid.CreateVersion7(), new DateOnly(2026, 10, 10), amount, BudgetFactState.Realized, category, ExpenseNature.Undefined, "Item", card, card is null ? null : "Cartão", account,
            InvoiceFinancing: invoiceFinancing, AlreadySpent: alreadySpent, InstallmentTotal: installments);

    private static (CardInfo, CardOccurrence) Upcoming(decimal amount, int? number, int? total, Guid? payer = null, string quality = "Known") =>
        (new CardInfo(Card, "Cartão", "Banco", null, "PF", "Manual", 5, 15, 1000m, null, "Bank", payer, null, "PF", false, "None", null),
            new CardOccurrence(Card, "KnownInstallment", $"serie:{number}", "LOJA", amount, new(2026, 10, 15), new(2026, 10, 5), new(2026, 10, 15), "2026-10", number, total, quality));

    private static CommittedItems Commit(IReadOnlyList<BudgetFact> facts, IReadOnlyList<(CardInfo, CardOccurrence)>? upcoming = null, Guid? account = null) =>
        Commitments(facts, upcoming ?? [], new HashSet<Guid> { Loan }, Payers, account);

    private static List<IncomeEvidence> Monthly(string kind, string description, params decimal[] amounts) =>
        amounts.Select((amount, i) => new IncomeEvidence(Window.AddMonths(i).AddDays(4), amount, kind, description)).Where(r => r.Amount != 0m).ToList();

    private static readonly CommittedItems Nothing = new([], false);

    [Fact]
    public void EachObligationEntersOneGroupEvenWhenItMeetsMoreThanOneCriterion()
    {
        var result = Commit([
            Fact(BudgetFactOrigin.DebtPayment, 100m, Loan, Pf), Fact(BudgetFactOrigin.DebtInstallment, 50m, Loan),
            Fact(BudgetFactOrigin.Transaction, 700m, Loan, Pf), Fact(BudgetFactOrigin.PlannedTransaction, 300m, Loan, Pf),
            Fact(BudgetFactOrigin.CardInstallment, 80m, Loan, card: Card, installments: 6, invoiceFinancing: true), Fact(BudgetFactOrigin.CardKnownInstallment, 20m, card: Card, installments: 3),
            Fact(BudgetFactOrigin.Transaction, 999m, Food, Pf), Fact(BudgetFactOrigin.CardInstallment, 999m, Food, card: Card, installments: 1),
        ], [Upcoming(40m, 2, 4), Upcoming(10m, 3, 4, quality: "Estimated"), Upcoming(999m, null, null)]);

        var dto = Build(Window, Monthly(Kinds.Payer, "SALARIO", 4000m, 4000m, 4000m), result, false);
        Assert.Equal(("Complete", "32.5", "1300.00"), (dto.State, dto.Percent, dto.Committed));
        Assert.Equal(("150.00", "1000.00", "150.00"), (dto.Debts, dto.Financing, dto.CardInstallments));
        Assert.Equal(result.Items.Count, result.Items.Select(i => i.Id).Distinct().Count());
        Assert.Single(result.Items, i => i.Estimated);
    }

    [Fact]
    public void ACardInstallmentPaidWithPixCountsInFullAndARefundReducesTheFinancing()
    {
        var result = Commit([Fact(BudgetFactOrigin.CardInstallment, 5m, Food, card: Card, installments: 3, alreadySpent: 95m), Fact(BudgetFactOrigin.Transaction, 200m, Loan, Pf), Fact(BudgetFactOrigin.BankRefund, -50m, Loan, Pf)]);
        Assert.Equal([100m, 200m, -50m], result.Items.Select(i => i.Amount));
    }

    [Fact]
    public void WithOneAccountOnlyItsCommitmentsCountAndTheUnassignedOnesAreFlagged()
    {
        BudgetFact[] own = [Fact(BudgetFactOrigin.Transaction, 100m, Loan, Pf), Fact(BudgetFactOrigin.Transaction, 900m, Loan, Pj), Fact(BudgetFactOrigin.CardInstallment, 30m, card: Card, installments: 2)];
        var clean = Commit(own, [Upcoming(20m, 1, 2, Pf), Upcoming(500m, 1, 2, Pj)], Pf);
        Assert.Equal((150m, false), (clean.Items.Sum(i => i.Amount), clean.Unassigned));

        var loose = Commit([.. own, Fact(BudgetFactOrigin.DebtInstallment, 70m), Fact(BudgetFactOrigin.CardInstallment, 60m, card: LooseCard, installments: 2)], account: Pf);
        Assert.Equal((130m, true), (loose.Items.Sum(i => i.Amount), loose.Unassigned));
        var dto = Build(Window, Monthly(Kinds.Payer, "SALARIO", 1000m, 1000m, 1000m), loose, true);
        Assert.Equal("Partial", dto.State);
        Assert.Equal([Reasons.UnassignedCommitments, Reasons.CardInstallmentsIncomplete], dto.Reasons);
    }

    [Fact]
    public void RecurringIncomeIsWhatArrivedInEveryMonthOfTheWindow()
    {
        var dto = Build(Window, [
            // A PJ trocou de banco: o pagador muda de nome, a origem é a mesma.
            .. Monthly(Kinds.PjIncome, "TED CLIENTE", 9000m, 10000m), new(new(2026, 9, 8), 12000m, Kinds.PjIncome, "Transferência recebida"),
            .. Monthly(Kinds.Payer, "ALUGUEL IMOVEL", 500m, 700m, 600m),
            .. Monthly(Kinds.Payer, "VENDA AVULSA", 0m, 3000m), .. Monthly(Kinds.Payer, "RENDIMENTO APLIC", 90m, 90m, 90m), .. Monthly(Kinds.Payer, "PIX DEVOLVIDO LOJA", 40m, 40m, 40m),
            new(new(2026, 10, 2), 5000m, Kinds.Payer, "ALUGUEL IMOVEL"),
        ], Nothing, false);

        Assert.Equal(("Complete", "0.0", "10600.00", "2026-07", "2026-09"), (dto.State, dto.Percent, dto.MonthlyIncome, dto.IncomeFrom, dto.IncomeThrough));
        Assert.Equal([(Kinds.PjIncome, null, "10000.00"), (Kinds.Payer, "ALUGUEL IMOVEL", "600.00")], dto.Sources.Select(s => (s.Kind, s.Description, s.MonthlyAmount)));
    }

    [Fact]
    public void WithoutReliableRecurringIncomeThereIsAReasonAndNeverZero()
    {
        var committed = Commit([Fact(BudgetFactOrigin.Transaction, 100m, Loan, Pf)]);
        AssertUnavailable(Build(Window, Monthly(Kinds.Payer, "SALARIO", 0m, 1000m, 1000m), committed, false), Reasons.InsufficientHistory);
        AssertUnavailable(Build(Window, [.. Monthly(Kinds.Payer, "UM", 100m), .. Monthly(Kinds.Payer, "DOIS", 0m, 100m), .. Monthly(Kinds.Payer, "TRES", 0m, 0m, 100m)], committed, false), Reasons.NoRecurringIncome);

        static void AssertUnavailable(OverviewIncomeCommitmentDto dto, string reason)
        {
            Assert.Equal(("Unavailable", null, null, "100.00"), (dto.State, dto.Percent, dto.MonthlyIncome, dto.Committed));
            Assert.Equal([reason], dto.Reasons);
        }
    }

    [Fact]
    public void AnUnstableIncomeIsFlaggedAndThePercentMayPassOneHundred()
    {
        var committed = Commit([Fact(BudgetFactOrigin.Transaction, 1500m, Loan, Pf)]);
        var dto = Build(Window, Monthly(Kinds.Repasse, "", 400m, 1000m, 1000m), committed, false);
        Assert.Equal(("Partial", "150.0"), (dto.State, dto.Percent));
        Assert.Equal([Reasons.VariableIncome], dto.Reasons);
    }

    [Theory]
    [InlineData("2026-12-01", "2026-07-01")] // futuro: os três meses fechados antes de hoje
    [InlineData("2026-10-01", "2026-07-01")]
    [InlineData("2026-08-01", "2026-05-01")] // passado: os três meses antes da competência
    public void TheWindowNeverIncludesTheCurrentMonth(string month, string expected) =>
        Assert.Equal(DateOnly.Parse(expected), WindowStart(DateOnly.Parse(month), new(2026, 10, 20)));

    [Theory]
    [InlineData("Transporte / Financiamento do veículo", true)]
    [InlineData("Empréstimos", true)]
    [InlineData("Dívidas", true)]
    [InlineData("Encargos financeiros / Juros e multas", false)]
    [InlineData("Alimentação", false)]
    public void FinancingCategoriesAreRecognizedByName(string name, bool expected) => Assert.Equal(expected, IsFinancingCategory(name));
}
