using Saldo360.Application.Pluggy;
using Saldo360.Domain.Pluggy;

namespace Saldo360.Tests.Pluggy;

/// <summary>Issue #10: qual saída da conta cada Pix cobrado no cartão pagou. Favorecidos fictícios; os formatos e as coincidências de valor e data seguem casos reais.</summary>
[Trait("Category", "CORE")]
[Trait("Area", "Pluggy")]
public sealed class CardPixFundingTests
{
    private static readonly Guid Workspace = Guid.NewGuid(), Connection = Guid.NewGuid(), Run = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private const string Credit = "Crédito liberado para Pix PERSON 3987";
    private readonly List<(PluggyImportedTransaction, PluggyLinkedAccountKind)> _rows = [];

    private Guid Add(PluggyLinkedAccountKind kind, string description, decimal amount, DateOnly date, string type, int? number, int? total, Guid? connection, PluggyTransactionStatus status)
    {
        var card = kind == PluggyLinkedAccountKind.Card;
        var t = PluggyImportedTransaction.Create(Workspace, connection ?? Connection, new(Guid.NewGuid().ToString(), card ? "card" : "bank", card ? "CREDIT" : "BANK", null,
            new DateTimeOffset(date.ToDateTime(new TimeOnly(15, 0)), TimeSpan.Zero), amount, "BRL", description, description, type, status, "OUTROS", "Transfer - PIX", number, total, null, null, null), Run, Now);
        _rows.Add((t, kind));
        return t.Id;
    }

    private Guid Charge(string description, decimal amount, DateOnly date, int? number = null, int? total = null, PluggyTransactionStatus status = PluggyTransactionStatus.Posted) =>
        Add(PluggyLinkedAccountKind.Card, description, amount, date, "DEBIT", number, total, null, status);

    private Guid Paid(string payee, decimal amount, DateOnly date, bool withCredit = true, Guid? connection = null)
    {
        if (withCredit) Add(PluggyLinkedAccountKind.Bank, Credit, amount, date, "CREDIT", null, null, connection, PluggyTransactionStatus.Posted);
        return Add(PluggyLinkedAccountKind.Bank, $"Pix enviado com cartão {payee}", -amount, date, "DEBIT", null, null, connection, PluggyTransactionStatus.Posted);
    }

    private IReadOnlyDictionary<Guid, CardPixMatch> Match() => CardPixFunding.Match(_rows);
    private static DateOnly May(int day) => new(2026, 5, day);

    [Fact]
    public void ASinglePixIsLinkedByTheExactAmountAndIsEntirelyAlreadySpent()
    {
        var charge = Charge("PIX PAULO PEREIRA", 200m, May(10)); var paid = Paid("Paulo Pereira", 200m, May(11));

        var match = Match()[charge];
        Assert.Equal((paid, 200m, 200m), (match.BankTransactionId, match.Principal, match.AlreadySpent(200m)));
    }

    [Fact]
    public void EveryInstallmentOfTheSeriesDiscountsItsPartOfThePrincipalAndOnlyTheInterestIsLeft()
    {
        var first = Charge("PIX MINISTERIO DA 01/05", 309.93m, May(18), 1, 5); var last = Charge("PIX MINISTERIO DA 05/05", 309.93m, new DateOnly(2026, 9, 8), 5, 5);
        Paid("RECEITA FEDERAL", 1293.74m, May(19));

        var matches = Match();
        Assert.Equal((258.75m, 258.74m), (matches[first].AlreadySpent(309.93m), matches[last].AlreadySpent(309.93m)));
        Assert.Equal(1293.74m, Enumerable.Range(1, 5).Sum(n => CardPixFunding.Share(1293.74m, 5, n, 309.93m))); // a soma das partes é o Pix, ao centavo
    }

    [Fact]
    public void CloseOperationsWithMoreThanOneCandidateAreResolvedByExactAmountAndPayee()
    {
        // À vista de 250 e uma série de 3x 92,65 (230) para o mesmo favorecido; duas séries de 3x a favorecidos diferentes, com dias e valores próximos.
        var single = Charge("PIX NX OFICINA GESTAO D", 250m, May(11)); var service = Charge("PIX NX OFICINA GES01/03", 92.65m, May(12), 1, 3);
        var joana = Charge("PIX JOANA BATIST01/03", 173.68m, May(19), 1, 3); var tomas = Charge("PIX TOMAS HENRIQUE 01/03", 192m, May(21), 1, 3);
        var (paidSingle, paidService) = (Paid("NX OFICINA GESTAO DE SERVICOS", 250m, May(12)), Paid("NX OFICINA GESTAO DE SERVICOS", 230m, May(13)));
        var (paidJoana, paidTomas) = (Paid("JOANA BATISTA DA SILVA", 450m, May(20)), Paid("52.955.830 TOMAS HENRIQUE TEIXEIRA", 500m, May(22)));

        var matches = Match();
        Assert.Equal([paidSingle, paidService, paidJoana, paidTomas], new[] { single, service, joana, tomas }.Select(id => matches[id].BankTransactionId));
    }

    [Fact]
    public void AnAmbiguousSeriesIsNotLinked()
    {
        var charge = Charge("PIX MINISTERIO DA 01/03", 110m, May(10), 1, 3);
        Paid("RECEITA A", 300m, May(11)); Paid("RECEITA B", 305m, May(11));

        Assert.False(Match().ContainsKey(charge));
    }

    [Fact]
    public void OnePaymentNeverCoversTwoCharges()
    {
        Charge("PIX PAULO PEREIRA", 200m, May(10)); Charge("PIX PAULO PEREIRA", 200m, May(10));
        Paid("Paulo Pereira", 200m, May(10));

        Assert.Single(Match());
    }

    [Theory]
    [InlineData("PIX SEM CREDITO", 10, null, 10, 0, false, false)]         // falta o crédito liberado
    [InlineData("PIX OUTRO BANCO", 20, null, 20, 0, true, true)]           // conta de outra conexão
    [InlineData("PIX LONGE DEMAIS", 30, null, 30, 4, true, false)]         // mais de três dias
    [InlineData("PIX ANTES", 40, null, 40, -1, true, false)]               // a saída é anterior à cobrança
    [InlineData("PIX VALOR DIFERENTE", 50, null, 49, 0, true, false)]      // à vista só com o valor exato
    [InlineData("PIX MENOR 01/03", 50, "1/3", 160, 0, true, false)]        // parcelas somam menos que o Pix
    [InlineData("PIX CARO 01/03", 100, "1/3", 200, 0, true, false)]        // custo acima do limite
    [InlineData("PIX SEM ORIGEM 02/02", 70, "2/2", 130, 0, true, false)]   // a primeira parcela não foi importada
    [InlineData("ENCARGOS PIX", 60, null, 60, 0, true, false)]             // encargo não é o Pix
    public void WithoutCompleteEvidenceNothingIsLinked(string description, int amount, string? installment, int paid, int daysLater, bool withCredit, bool otherConnection)
    {
        var parts = installment?.Split('/').Select(int.Parse).ToArray();
        Charge(description, amount, May(10), parts?[0], parts?[1]);
        Paid("FAVORECIDO", paid, May(10).AddDays(daysLater), withCredit, otherConnection ? Guid.NewGuid() : null);

        Assert.Empty(Match());
    }
}
