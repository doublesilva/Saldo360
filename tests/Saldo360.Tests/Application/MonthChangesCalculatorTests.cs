using Saldo360.Application.Dashboard.Overview;
using Saldo360.Application.Recurrences;
using Saldo360.Domain.Budgets;
using Saldo360.Domain.Categories;

namespace Saldo360.Tests.Application;

/// <summary>FINUX-65: períodos equivalentes, corte de relevância, causa e conta fixa que só mudou de data (cálculo puro).</summary>
[Trait("Category", "CORE")]
[Trait("Area", "Dashboard")]
[Trait("Profile", "FAST")]
public sealed class MonthChangesCalculatorTests
{
    private static readonly Guid Food = Guid.NewGuid(), Housing = Guid.NewGuid(), Leisure = Guid.NewGuid(), Health = Guid.NewGuid(), Rent = Guid.NewGuid();
    private static readonly DateOnly November = new(2026, 11, 1), December = new(2026, 12, 1);

    private static MonthEntry Spent(string description, decimal amount, Guid? category = null, string name = "Alimentação", Guid? tx = null) => new(false, category ?? Food, name, description, amount, tx);
    private static FixedObligation Fixed(DateOnly competence, Guid? tx, DateOnly? paidOn, decimal amount = 1000m, ObligationSituation? situation = null) =>
        new(Guid.Empty, Rent, 1, competence, null, Guid.Empty, Housing, CategoryType.Expense, ExpenseNature.Fixed, "Aluguel", amount, false, competence.AddDays(19),
            situation ?? (tx is null ? ObligationSituation.Planned : ObligationSituation.Realized), true, tx is null ? null : amount, paidOn, tx);

    [Theory]
    [InlineData("2026-12-01", "2026-12-23", "2026-12-23", "2026-11-23", false)] // mês em andamento: mesmos dias
    [InlineData("2026-12-01", "2026-12-31", "2026-12-31", "2026-11-30", true)]  // último dia: meses inteiros
    [InlineData("2026-11-01", "2026-12-23", "2026-11-30", "2026-10-31", true)]  // mês encerrado
    [InlineData("2027-03-01", "2027-03-30", "2027-03-30", "2027-02-28", false)] // fevereiro não tem dia 30
    [InlineData("2027-02-01", "2027-02-28", "2027-02-28", "2027-01-31", true)]
    [InlineData("2027-01-01", "2027-01-01", "2027-01-01", "2026-12-01", false)] // virada do ano
    public void Periods_AreEquivalent(string month, string today, string through, string previousThrough, bool whole)
    {
        var p = MonthChangesCalculator.Periods(DateOnly.Parse(month), DateOnly.Parse(today));
        Assert.Equal((DateOnly.Parse(month), DateOnly.Parse(through), DateOnly.Parse(month).AddMonths(-1), DateOnly.Parse(previousThrough), whole), p);
    }

    [Fact]
    public void ShowsTheThreeLargest_AboveBothMinimums()
    {
        MonthEntry[] before = [Spent("A", 100m), Spent("B", 1000m, Housing, "Moradia"), Spent("C", 300m, Leisure, "Lazer"), Spent("D", 60m, Health, "Saúde"), new(true, null, "Receitas", "Cliente", 5000m)];
        MonthEntry[] after = [Spent("A", 149.99m), Spent("B", 1099.99m, Housing, "Moradia"), Spent("C", 100m, Leisure, "Lazer"), Spent("D", 110m, Health, "Saúde"), new(true, null, "Receitas", "Cliente", 6000m)];

        var (changes, _) = MonthChangesCalculator.Compare(before, after, []);

        // Alimentação: 49,99 (abaixo de R$ 50). Moradia: 99,99 (abaixo de 10%). Saúde: exatamente R$ 50 e acima de 10%.
        Assert.Equal([("Income", "Receitas", "1000.00"), ("Expense", "Lazer", "-200.00"), ("Expense", "Saúde", "50.00")], changes.Select(c => (c.Kind, c.Name, c.Difference)));
        Assert.Equal(3, MonthChangesCalculator.Compare([], [Spent("A", 90m), Spent("B", 80m, Housing, "Moradia"), Spent("C", 70m, Leisure, "Lazer"), Spent("D", 60m, Health, "Saúde")], []).Changes.Count);
    }

    [Fact]
    public void Cause_ComesFromTheRecords()
    {
        static MonthChangeCauseDto Cause(MonthEntry[] before, MonthEntry[] after, params FixedObligation[] fixedOnes) => Assert.Single(MonthChangesCalculator.Compare(before, after, fixedOnes).Changes).Cause;

        Assert.Equal(new("NewEntry", "Mercado Novo", "0.00", "280.00", 0, 1), Cause([Spent("Feira", 100m)], [Spent("Feira", 140m), Spent("Mercado Novo", 280m)]));
        Assert.Equal(new("MissingEntry", "Curso", "500.00", "0.00", 1, 0), Cause([Spent("Curso", 500m)], [Spent("Feira", 10m)]));
        // Parcela e número do documento não separam o mesmo estabelecimento.
        Assert.Equal(new("EntryAmount", "LOJA 4567 (4/10)", "100.00", "300.00", 1, 1), Cause([Spent("Loja 1234 (3/10)", 100m)], [Spent("LOJA 4567 (4/10)", 300m)]));
        Assert.Equal(new("EntryCount", null, null, null, 1, 4), Cause([Spent("A", 50m)], [Spent("B", 50m), Spent("C", 50m), Spent("D", 50m), Spent("E", 50m)]));
        // Mais caro com menos compras: a contagem não explica, então nada é inventado.
        Assert.Equal(new MonthChangeCauseDto("Spread"), Cause([Spent("A", 10m), Spent("B", 10m), Spent("C", 10m), Spent("X", 10m)], [Spent("A", 50m), Spent("B", 50m), Spent("C", 50m)]));
        // A mesma conta fixa é reconhecida pela recorrência, mesmo com outra descrição do banco.
        var (t1, t2) = (Guid.NewGuid(), Guid.NewGuid());
        Assert.Equal(new("FixedAmount", "Aluguel", "1000.00", "1200.00", 1, 1), Cause([Spent("PIX IMOBILIARIA", 1000m, tx: t1)], [Spent("DEB AUTOMATICO", 1200m, tx: t2)],
            Fixed(November, t1, new(2026, 11, 20)), Fixed(December, t2, new(2026, 12, 20), 1200m)));
    }

    [Fact]
    public void FixedBillWithAnotherDate_IsANote_NotAChange()
    {
        var tx = Guid.NewGuid(); var other = Guid.NewGuid();
        MonthEntry[] paid = [Spent("Aluguel", 1000m, Housing, "Moradia", tx)];

        var pending = MonthChangesCalculator.Compare(paid, [], [Fixed(November, tx, new(2026, 11, 20)), Fixed(December, null, null)]);
        Assert.Empty(pending.Changes);
        Assert.Equal(new MonthDateShiftDto("Expense", "Aluguel", "1000.00", "Previous", null), Assert.Single(pending.Shifts));

        // Pago dia 20 em dezembro e dia 28 em novembro: novembro ficou fora do período comparado.
        var earlier = MonthChangesCalculator.Compare([], paid, [Fixed(December, tx, new(2026, 12, 20)), Fixed(November, other, new(2026, 11, 28))]);
        Assert.Empty(earlier.Changes);
        Assert.Equal(("Current", new DateOnly(2026, 11, 28)), (Assert.Single(earlier.Shifts).Side, earlier.Shifts[0].OtherDate));
    }

    [Fact]
    public void FixedBillThatStartedEndedOrHasNoEvidence_IsARealChange()
    {
        var tx = Guid.NewGuid();
        MonthEntry[] paid = [Spent("Aluguel", 1000m, Housing, "Moradia", tx)];
        // Encerrada (não existe dezembro), nova (não existe novembro) e mês fechado sem evidência de pagamento.
        Assert.Equal("-1000.00", Assert.Single(MonthChangesCalculator.Compare(paid, [], [Fixed(November, tx, new(2026, 11, 20))]).Changes).Difference);
        Assert.Equal("1000.00", Assert.Single(MonthChangesCalculator.Compare([], paid, [Fixed(December, tx, new(2026, 12, 20))]).Changes).Difference);
        var review = MonthChangesCalculator.Compare(paid, [], [Fixed(November, tx, new(2026, 11, 20)), Fixed(December, null, null, situation: ObligationSituation.NeedsReview)]);
        Assert.Single(review.Changes); Assert.Empty(review.Shifts);
    }
}
