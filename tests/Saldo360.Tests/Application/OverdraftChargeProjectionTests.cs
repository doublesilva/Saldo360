using Saldo360.Application.Calendar;

namespace Saldo360.Tests.Application;

/// <summary>Estimativa de juros e IOF do cheque especial. Valores esperados calculados à mão: juros = uso × taxa ÷ 30 por dia; IOF = uso × 0,0082% por dia + 0,38% de cada aumento do uso.</summary>
[Trait("Category", "CORE")]
[Trait("Area", "Planning")]
[Trait("Profile", "FAST")]
public sealed class OverdraftChargeProjectionTests
{
    private static readonly Guid Account = Guid.NewGuid();
    private static readonly DateOnly Today = new(2026, 12, 14);
    private static readonly OverdraftChargeTerms Terms = new(8m, 15);

    private static IReadOnlyList<FinancialCalendarBalanceDay> Days(Func<DateOnly, decimal> balance, DateOnly through, DateOnly? from = null)
    {
        var first = from ?? OverdraftChargeProjection.UsageStart(Today);
        var snapshotRows = new List<FinancialCalendarDailyTotals>();
        var previous = balance(first);
        for (var date = first.AddDays(1); date <= through; date = date.AddDays(1))
        {
            var change = balance(date) - previous;
            if (change != 0m) snapshotRows.Add(new(date, Math.Max(0m, change), Math.Max(0m, -change), 0m, 0m));
            previous = balance(date);
        }
        var snapshot = new FinancialCalendarBalanceSnapshot([new(Account, balance(first), first)], snapshotRows.Where(r => r.Date <= Today).ToList(), snapshotRows.Where(r => r.Date > Today).ToList());
        return FinancialCalendarBalanceService.CalculateBalances(new(first, through, Account), Today, snapshot).Days;
    }

    private static IReadOnlyList<ProjectedOverdraftCharge> Project(Func<DateOnly, decimal> balance, DateOnly through, DateOnly? today = null, params KnownOverdraftCharge[] known) =>
        OverdraftChargeProjection.Project(Account, Terms, Days(balance, through), known, today ?? Today);

    [Fact]
    public void ConstantUse_ChargesInterestAndIofOnTheirDates_AndTheChargeItselfIncreasesTheNextOnes()
    {
        var charges = Project(_ => -9000m, new(2027, 1, 31));

        Assert.Collection(charges,
            // 30 dias (15/11 a 14/12) × 9.000 × 8% ÷ 30.
            c => Assert.Equal((OverdraftChargeKind.Interest, new DateOnly(2026, 12, 15), 720.00m), (c.Kind, c.Date, c.Amount)),
            // 14 dias sobre 9.000 + 17 sobre 9.720 + 0,38% do aumento de 720; 2º dia útil de janeiro (01/01 é feriado).
            c => Assert.Equal((OverdraftChargeKind.Iof, new DateOnly(2027, 1, 5), 26.62m), (c.Kind, c.Date, c.Amount)),
            // 21 dias sobre 9.720,00 + 10 sobre 9.746,62.
            c => Assert.Equal((OverdraftChargeKind.Interest, new DateOnly(2027, 1, 15), 804.23m), (c.Kind, c.Date, c.Amount)));
        Assert.Equal((new DateOnly(2026, 11, 15), new DateOnly(2026, 12, 14)), (charges[0].UsageFrom, charges[0].UsageThrough));
        Assert.All(charges, c => Assert.Contains("estimativa", c.Description));
    }

    [Fact]
    public void PositiveBalance_HasNoCharge()
    {
        Assert.Empty(Project(_ => 100m, new(2027, 2, 28)));
        Assert.Empty(Project(_ => 0m, new(2027, 2, 28)));
    }

    [Fact]
    public void OnlyNegativeDaysAreCharged()
    {
        // Negativa só de 01 a 10/12: 10 dias × 3.000 × 8% ÷ 30; IOF 10 × 3.000 × 0,0082% + 0,38% de 3.000.
        var charges = Project(d => d >= new DateOnly(2026, 12, 1) && d <= new DateOnly(2026, 12, 10) ? -3000m : 5000m, new(2027, 1, 31));
        Assert.Equal([(OverdraftChargeKind.Interest, 80.00m), (OverdraftChargeKind.Iof, 13.86m)], charges.Select(c => (c.Kind, c.Amount)));
    }

    [Fact]
    public void DebitOnANonBusinessDay_MovesToTheNextBusinessDay()
    {
        // 15/05/2027 é sábado: o débito vai para segunda, 17/05.
        var charge = Project(_ => -1000m, new(2027, 5, 31)).Last(c => c.Kind == OverdraftChargeKind.Interest);
        Assert.Equal(new DateOnly(2027, 5, 17), charge.Date);
        Assert.Equal(new DateOnly(2027, 5, 14), charge.UsageThrough);
    }

    [Fact]
    public void ARealDebitReplacesOnlyTheEstimateOfItsOwnCycle()
    {
        var through = new DateOnly(2027, 1, 31);
        var withDebit = Project(_ => -9000m, through, null, new KnownOverdraftCharge(OverdraftChargeKind.Interest, new(2026, 12, 15)));
        Assert.DoesNotContain(withDebit, c => c.Date == new DateOnly(2026, 12, 15));
        Assert.Contains(withDebit, c => c.Kind == OverdraftChargeKind.Interest && c.Date == new DateOnly(2027, 1, 15));

        // O débito do ciclo ANTERIOR (16/11) não encobre o de dezembro.
        var previous = Project(_ => -9000m, through, null, new KnownOverdraftCharge(OverdraftChargeKind.Interest, new(2026, 11, 16)));
        Assert.Contains(previous, c => c.Date == new DateOnly(2026, 12, 15));
    }

    [Fact]
    public void AnOverdueEstimateWaitsForTheRealDebitForAWeek_ThenLeavesTheProjection()
    {
        var waiting = OverdraftChargeProjection.Project(Account, Terms, Days(_ => -9000m, new(2026, 12, 31)), [], new(2026, 12, 22));
        Assert.Equal((new DateOnly(2026, 12, 22), 720.00m), waiting.Where(c => c.Kind == OverdraftChargeKind.Interest).Select(c => (c.Date, c.Amount)).Single());

        var expired = OverdraftChargeProjection.Project(Account, Terms, Days(_ => -9000m, new(2026, 12, 31)), [], new(2026, 12, 23));
        Assert.DoesNotContain(expired, c => c.Kind == OverdraftChargeKind.Interest);
    }

    [Fact]
    public void UnknownBalance_IsNeverEstimatedAsZero()
    {
        var days = FinancialCalendarBalanceService.CalculateBalances(new(Today, new(2027, 1, 31), Account), Today, new([new(Account, null, null)], [], [])).Days;
        Assert.Empty(OverdraftChargeProjection.Project(Account, Terms, days, [], Today));
    }

    [Theory]
    [InlineData("Saída JUROS LIMITE DA CONTA", OverdraftChargeKind.Interest)]
    [InlineData("Pagamento de imposto Iof", OverdraftChargeKind.Iof)]
    [InlineData("IOF SOBRE JUROS", OverdraftChargeKind.Iof)]
    [InlineData("JUROS DE MORA BOLETO", null)]
    [InlineData("Multa e juros por atraso", null)]
    [InlineData("BIOFARMA", null)]
    [InlineData("Mercado", null)]
    [InlineData(null, null)]
    public void DescriptionIdentifiesTheCharge(string? description, OverdraftChargeKind? expected) => Assert.Equal(expected, OverdraftChargeProjection.KindOf(description));
}
