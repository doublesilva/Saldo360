using Saldo360.Application.CreditCards.Projection;
using Saldo360.Application.Debts;
using Saldo360.Application.MonthlyPlan;
using Saldo360.Domain.Debts;
using Saldo360.Domain.NetWorth;

namespace Saldo360.Application.NetWorth;

public sealed record AccountPosition(string Name, string Scope, decimal? Balance);

public sealed record NetWorthFacts(IReadOnlyList<AccountPosition> Accounts, IReadOnlyList<AssetFact> Assets, IReadOnlyList<CardProjection> Cards, IReadOnlyList<DebtDto> Debts,
    int FinancingsWithoutDebt, decimal TaxOwed);

/// <summary>
/// FINUX-66: o que se tem menos o que se deve, numa data. Puro. Cada real entra uma vez: o saldo negativo é dívida (cheque especial), nunca bem negativo; fatura e parcela vêm do motor
/// de cartões; financiamento e empréstimo vêm só do cadastro de Dívidas.
/// </summary>
public static class NetWorthCalculator
{
    /// <summary>Avaliação de bem ou saldo devedor informado há mais tempo que isto ganha aviso.</summary>
    public const int OldAfterMonths = 12;

    /// <summary>Motivos do motor de cartões que podem deixar de fora algo já comprado.</summary>
    private static readonly string[] CardGaps =
        [CardCoverageReasons.UnprojectedInstallments, CardCoverageReasons.AmbiguousInstallments, CardCoverageReasons.NoBankHistory, CardCoverageReasons.SyncAttention];

    public static NetWorthPosition Calculate(NetWorthFacts facts, DateOnly today)
    {
        List<NetWorthLine> assets = [], liabilities = [];
        var gaps = new List<NetWorthGap>();
        bool IsOld(DateOnly date) => date < today.AddMonths(-OldAfterMonths);

        foreach (var account in facts.Accounts)
        {
            if (account.Balance is not { } balance) gaps.Add(new(NetWorthReason.AccountWithoutBalance, account.Name));
            else if (balance < 0m) liabilities.Add(new(NetWorthKind.Overdraft, account.Name, -balance, today, NetWorthOrigin.Entries, account.Scope));
            else assets.Add(new(NetWorthKind.Account, account.Name, balance, today, NetWorthOrigin.Entries, account.Scope));
        }

        foreach (var asset in facts.Assets)
        {
            // Uma avaliação futura não existe: a regra de cadastro a recusa.
            if (asset.Valuations.MaxBy(v => v.ReferenceDate) is not { } latest) { gaps.Add(new(NetWorthReason.AssetWithoutValuation, asset.Name)); continue; }
            assets.Add(new(asset.Type.ToString(), asset.Name, latest.Amount, latest.ReferenceDate, NetWorthOrigin.Informed, IsOld: IsOld(latest.ReferenceDate), AssetId: asset.Id));
        }

        foreach (var card in facts.Cards)
        {
            if (AlreadyOwed(card) is > 0m and var owed) liabilities.Add(new(NetWorthKind.Card, card.Card.Name, owed, today, NetWorthOrigin.Invoices, card.Card.Scope));
            if (card.Coverage.Reasons.Any(CardGaps.Contains)) gaps.Add(new(NetWorthReason.CardIncomplete, card.Card.Name));
        }

        var debts = facts.Debts.Where(d => d.Status is DebtStatus.Active or DebtStatus.Suspended).ToList();
        foreach (var debt in debts)
        {
            if ((debt.OutstandingBalance ?? debt.OutstandingPrincipal) is not { } owed) { gaps.Add(new(NetWorthReason.DebtWithoutBalance, debt.Name)); continue; }
            liabilities.Add(new(NetWorthKind.Debt, debt.Name, owed, debt.BalanceReferenceDate, NetWorthOrigin.Informed, IsOld: debt.BalanceReferenceDate is { } date && IsOld(date)));
        }

        if (facts.TaxOwed > 0m) liabilities.Add(new(NetWorthKind.Tax, "Imposto sobre a receita já recebida", facts.TaxOwed, today, NetWorthOrigin.Reserve, "PJ"));

        if (facts.FinancingsWithoutDebt > 0) gaps.Add(new(NetWorthReason.FinancingWithoutDebt, null));
        // Com a evidência acima já não é preciso perguntar por bem: o aviso seria o mesmo duas vezes.
        else foreach (var asset in facts.Assets.Where(a => !a.IsPaidOff && MatchingDebt(a.Type) is { } type && debts.All(d => d.DebtType != type)))
            gaps.Add(new(NetWorthReason.AssetWithoutDebt, asset.Name));

        return new(today, assets, liabilities, gaps, assets.Count > 0 || liabilities.Any(l => l.Kind == NetWorthKind.Overdraft));
    }

    private static DebtType? MatchingDebt(AssetType type) => type switch { AssetType.RealEstate => DebtType.Mortgage, AssetType.Vehicle => DebtType.VehicleFinancing, _ => null };

    /// <summary>
    /// O que já foi comprado e ainda não foi pago: faturas fechadas e abertas e as parcelas que faltam. Assinaturas dos próximos ciclos e a provisão de consumo são gasto futuro, não dívida.
    /// O total que o banco informa para a fatura aberta não inclui assinaturas previstas, então nele só a provisão é retirada.
    /// </summary>
    public static decimal AlreadyOwed(CardProjection card)
    {
        var upcoming = (card.Occurrences ?? []).Where(o => o.Kind is "Recurring" or "ManualRecurring").GroupBy(o => o.Competence).ToDictionary(g => g.Key, g => g.Sum(o => o.Amount));
        var invoices = card.Invoices.Sum(invoice => invoice.Phase == InvoicePhase.Closed ? invoice.Remaining
            : Math.Max(0m, invoice.Obligation - invoice.Provision - (invoice.Source == "BankOpen" ? 0m : upcoming.GetValueOrDefault(invoice.Competence)) - invoice.Paid));
        return invoices + card.Items.Where(item => item.Kind == ObligationKind.KnownImported).Sum(item => item.Remaining);
    }

    /// <summary>
    /// Imposto devido pela receita que já entrou: o do mês (sobre o mês passado) e o do próximo (sobre o que entrou neste), menos o que já foi pago. O imposto só cadastrado continua devido.
    /// A reserva é uma estimativa: passado o vencimento do mês com imposto pago, vale o valor real, e a sobra da reserva não é dívida (resta só o que estiver cadastrado a pagar).
    /// </summary>
    public static decimal TaxOwed(IncomeForecastView forecast, DateOnly today)
    {
        if (!forecast.Effective) return 0m;
        var month = new DateOnly(today.Year, today.Month, 1);
        return new[] { month, month.AddMonths(1) }.Sum(m =>
        {
            var settled = forecast.TaxSettledByMonth?.GetValueOrDefault(m) ?? 0m;
            var closed = settled > 0m && today > IncomeForecastView.TaxDueDate(m);
            var charged = closed ? forecast.TaxPaidFor(m) : forecast.ActualTaxReservesByMonth?.GetValueOrDefault(m) ?? 0m;
            return Math.Max(0m, charged - settled);
        });
    }
}
