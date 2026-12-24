using System.Globalization;
using Saldo360.Application.Accounts;
using Saldo360.Application.Budgets;
using Saldo360.Application.Dashboard.PlanActual;
using Saldo360.Domain.Accounts;
using Saldo360.Domain.Common;

namespace Saldo360.Application.Dashboard.Overview;

/// <summary>
/// FINUX-17: itens que formam os indicadores de decisão da Visão Geral. O valor oficial vem do MESMO cálculo que a tela mostra; os itens vêm das fontes que ele soma, com o sinal
/// com que entram. Uma diferença entre os dois aparece como <c>UnexplainedDifference</c>, nunca é ajustada. Somente leitura.
/// </summary>
public sealed partial class DashboardOverviewService
{
    private static class Indicators
    {
        /// <summary>Menor saldo previsto: o saldo de hoje mais tudo o que entra e sai até o dia do menor saldo, na conta que decide o veredito.</summary>
        public const string MinimumBalance = "MinimumBalance";
        /// <summary>Saldo bancário projetado (ou de fechamento): saldo de partida mais as entradas e saídas até o fim do mês.</summary>
        public const string ProjectedClosing = "ProjectedClosing";
        /// <summary>Resultado de caixa: as entradas menos as saídas do mês, realizadas e previstas.</summary>
        public const string CashResult = "CashResult";
        public const string OverdraftCost = "OverdraftCost";
        /// <summary>Disponível para gastar à vista: o caminho até o menor saldo sem receitas estimadas e, quando houver, o que reduz esse valor.</summary>
        public const string OwnFunds = "OwnFunds";
        /// <summary>Compromissos considerados na Agenda, de hoje (com os vencidos) ao fim do mês.</summary>
        public const string Obligations = "Obligations";
        /// <summary>Consumo realizado do mês, na competência do orçamento (cartão pela fatura).</summary>
        public const string Consumption = "Consumption";
        /// <summary>Consumo previsto do mês inteiro: o realizado mais as previsões e o que os cartões ainda devem lançar.</summary>
        public const string ProjectedConsumption = "ProjectedConsumption";
        /// <summary>Despesas essenciais dos três últimos meses fechados: a soma que, dividida por três, dá a média mensal.</summary>
        public const string EssentialSpending = "EssentialSpending";
        public const string IncomeCommitment = "IncomeCommitment";

        public static readonly string[] All = [MinimumBalance, ProjectedClosing, CashResult, OverdraftCost, OwnFunds, Obligations, Consumption, ProjectedConsumption, EssentialSpending, IncomeCommitment];
    }

    private const string StartingBalanceKind = "StartingBalance", AdjustmentKind = "Adjustment";

    private sealed record IndicatorItems(IReadOnlyList<CompositionItemDto> Items, string? Official)
    {
        public static readonly IndicatorItems None = new([], null);
    }

    private async Task<CompositionItemsDto> BuildIndicatorItemsAsync(Guid workspaceId, Guid userId, string code, Resolution resolved, CancellationToken ct)
    {
        using var sharedAccountReads = accountLists.Begin();
        using var sharedIncomeForecasts = incomeForecasts.Begin();
        using var sharedCalendarSnapshots = calendarSnapshots?.Begin();
        using var sharedCardFacts = cardFacts.Begin();
        using var sharedRepeatedReads = repeatedReads.Begin();
        var month = resolved.Month!;
        var scope = await IndicatorScopeAsync(workspaceId, userId, resolved, ct);
        var (items, official) = code switch
        {
            Indicators.MinimumBalance => await MinimumBalanceItemsAsync(scope, ct),
            Indicators.ProjectedClosing => await ProjectedClosingItemsAsync(scope, ct),
            Indicators.CashResult => await CashResultItemsAsync(scope, ct),
            Indicators.OverdraftCost => await OverdraftCostItemsAsync(scope, ct),
            Indicators.OwnFunds => await OwnFundsItemsAsync(scope, ct),
            Indicators.Obligations => await ObligationItemsAsync(scope, ct),
            Indicators.Consumption => await ConsumptionItemsAsync(scope, projected: false, ct),
            Indicators.ProjectedConsumption => await ConsumptionItemsAsync(scope, projected: true, ct),
            Indicators.IncomeCommitment => await IncomeCommitmentItemsAsync(scope, ct),
            _ => await EssentialSpendingItemsAsync(scope, ct),
        };
        // O saldo de partida abre a lista e o ajuste a fecha; entre eles, a ordem em que o dinheiro se move.
        var ordered = items.OrderBy(i => i.Kind switch { StartingBalanceKind => 0, AdjustmentKind => 2, _ => 1 }).ThenBy(i => i.Date).ThenByDescending(i => Math.Abs(Dec(i.Amount)))
            .ThenBy(i => i.Description, StringComparer.CurrentCultureIgnoreCase).ToList();
        return Compose(month, code, ordered, official);
    }

    private static CompositionItemsDto Compose(string month, string code, IReadOnlyList<CompositionItemDto> ordered, string? official)
    {
        var total = ordered.Sum(i => Dec(i.Amount));
        var reasons = new List<string>();
        if (official is null) reasons.Add("OfficialTotalUnavailable");
        else if (Dec(official) != total) reasons.Add("UnexplainedDifference");
        return new(reasons.Count == 0 ? "Complete" : "Partial", month, code, Money.Format(total), official, ordered, reasons);
    }

    private sealed record IndicatorScope(Guid WorkspaceId, Guid UserId, Resolution Resolved, DateOnly First, DateOnly Last, IReadOnlyList<FinancialAccountDto> Accounts)
    {
        public DateOnly Today => Resolved.Today;
        public FinancialAccountDto? Selected => Resolved.Selected;
        public string Month => Resolved.Month!;
        public IReadOnlySet<Guid> InScope(FinancialAccountDto? account) => account is null ? Accounts.Select(a => a.Id).ToHashSet() : new HashSet<Guid> { account.Id };
        /// <summary>Repasse PJ → PF: na conta PF sozinha é receita, não transferência recebida.</summary>
        public IReadOnlySet<Guid> RepasseSources(FinancialAccountDto? account) => account?.FinancialScope == FinancialScope.PF
            ? Accounts.Where(a => a.FinancialScope == FinancialScope.PJ).Select(a => a.Id).ToHashSet() : new HashSet<Guid>();
    }

    private async Task<IndicatorScope> IndicatorScopeAsync(Guid workspaceId, Guid userId, Resolution resolved, CancellationToken ct)
    {
        var month = resolved.Month!;
        var first = new DateOnly(int.Parse(month[..4], CultureInfo.InvariantCulture), int.Parse(month[5..], CultureInfo.InvariantCulture), 1);
        return new(workspaceId, userId, resolved, first, first.AddMonths(1).AddDays(-1), (await accountService.ListAsync(workspaceId, userId, includeInactive: true, ct)) ?? []);
    }

    private static CompositionItemDto Signed(string code, CompositionItemDto item) =>
        code is "IncomeRealized" or "TransfersReceived" or "IncomePending" or "PendingTransfersReceived" ? item : item with { Amount = Money.Format(-Dec(item.Amount)) };

    private async Task<List<CompositionItemDto>> SignedPendingAsync(IndicatorScope s, FinancialAccountDto? account, DateOnly from, DateOnly through, CancellationToken ct)
    {
        var items = new List<CompositionItemDto>();
        foreach (var code in PendingCompositionCodes)
            items.AddRange((await PendingItemsAsync(s.WorkspaceId, s.UserId, code, from, through, s.Today, account, s.InScope(account), s.RepasseSources(account), s.Accounts, ct)).Select(i => Signed(code, i)));
        return items;
    }

    /// <summary>Pendências que o saldo projetado soma de hoje a <paramref name="through"/>, inclusive as vencidas (que ele desconta hoje).</summary>
    private Task<List<CompositionItemDto>> PathItemsAsync(IndicatorScope s, FinancialAccountDto? account, DateOnly through, CancellationToken ct) =>
        SignedPendingAsync(s, account, s.Today.AddDays(-OverdueLookbackDays), through, ct);

    /// <summary>O saldo de hoje pelos lançamentos, de onde a projeção parte; nulo sem saldo inicial em alguma conta do recorte.</summary>
    private async Task<CompositionItemDto?> TodayBalanceAsync(IndicatorScope s, FinancialAccountDto? account, CancellationToken ct)
    {
        var snapshot = (await calendarBalances.ReadSnapshotAsync(s.WorkspaceId, account?.Id, s.Last, s.Today, ct))?.Snapshot;
        if (snapshot is null || snapshot.Accounts.Count == 0 || snapshot.Accounts.Any(a => a.OpeningBalance is null)) return null;
        var balance = snapshot.Accounts.Sum(a => a.OpeningBalance!.Value)
            + snapshot.Realized.Where(r => r.Date <= s.Today).Sum(r => r.Income - r.Expense + r.TransferIn - r.TransferOut);
        return new("Balance:today", s.Today, "Saldo de hoje pelos lançamentos", null, account?.Name, Money.Format(balance), StartingBalanceKind);
    }

    private async Task<IndicatorItems> MinimumBalanceItemsAsync(IndicatorScope s, CancellationToken ct)
    {
        var decision = await BuildDecisionAsync(s.WorkspaceId, s.Month, s.Selected, s.Resolved.All, s.Resolved.Kind!, s.Today, null, ct);
        if (decision?.Verdict is not { MinimumBalance: { } official, MinimumDate: { } date, AccountId: { } accountId }) return IndicatorItems.None;
        var account = s.Accounts.First(a => a.Id == accountId); // no consolidado, a conta mais apertada: saldos não se compensam
        if (await TodayBalanceAsync(s, account, ct) is not { } start) return IndicatorItems.None;
        return new([start, .. (await PathItemsAsync(s, account, s.Last, ct)).Where(i => i.Date <= date)], official);
    }

    private async Task<IndicatorItems> ProjectedClosingItemsAsync(IndicatorScope s, CancellationToken ct)
    {
        var plan = (await PlanOnceAsync(s.WorkspaceId, s.UserId, s.Month, s.Resolved.Requested, s.Selected?.Id, ct)).Value;
        if (plan?.Situation is not { ProjectedClosing: { } official, ProjectedOpening: { } opening }) return IndicatorItems.None;
        if (s.First <= s.Today && s.Last >= s.Today)
            return await TodayBalanceAsync(s, s.Selected, ct) is { } start ? new([start, .. await PathItemsAsync(s, s.Selected, s.Last, ct)], official) : IndicatorItems.None;

        var from = new CompositionItemDto("Balance:opening", s.First, "Saldo no início do mês", null, s.Selected?.Name, opening, StartingBalanceKind);
        if (s.First > s.Today) return new([from, .. await SignedPendingAsync(s, s.Selected, s.First, s.Last, ct)], official);
        var realized = await SignedRealizedAsync(s, ct);
        // Resgate ou crédito que não é receita fica fora do resultado, mas entrou na conta.
        var otherInflows = (await planBasis.LoadRealizedMovementsAsync(s.WorkspaceId, s.First, s.Last, s.Selected is null ? null : [s.Selected.Id], ct)).Where(m => m.NonRevenue != 0m)
            .Select(m => new CompositionItemDto($"NonRevenue:{m.TransactionId}", m.Date, m.Description, m.Category, m.Account, Money.Format(m.NonRevenue), "NonRevenue"));
        return new([from, .. realized, .. otherInflows], official);
    }

    private async Task<List<CompositionItemDto>> SignedRealizedAsync(IndicatorScope s, CancellationToken ct)
    {
        var items = new List<CompositionItemDto>();
        foreach (var code in RealizedCompositionCodes)
            items.AddRange((await RealizedItemsAsync(s.WorkspaceId, code, s.First, s.Last, s.Selected, s.InScope(s.Selected), s.RepasseSources(s.Selected), ct)).Select(i => Signed(code, i)));
        return items;
    }

    private async Task<IndicatorItems> CashResultItemsAsync(IndicatorScope s, CancellationToken ct)
    {
        var past = s.Last < s.Today; var future = s.First > s.Today;
        var transfers = await BuildTransferFlowsAsync(s.WorkspaceId, s.Month, s.InScope(s.Selected).ToHashSet(), ct, s.RepasseSources(s.Selected).ToHashSet());
        var (result, _) = await BuildMonthlyResultAsync(s.WorkspaceId, s.UserId, s.Month, s.Resolved.Requested!, s.Selected?.Id, transfers, null, null, ct);
        var official = past ? result?.Result.Realized : result?.Result.Projected;
        var items = future ? [] : await SignedRealizedAsync(s, ct);
        if (!past) items.AddRange(await SignedPendingAsync(s, s.Selected, s.First, s.Last, ct));
        return new(items, official);
    }

    private async Task<IndicatorItems> OverdraftCostItemsAsync(IndicatorScope s, CancellationToken ct)
    {
        var decision = await BuildDecisionAsync(s.WorkspaceId, s.Month, s.Selected, s.Resolved.All, s.Resolved.Kind!, s.Today, null, ct);
        if (decision?.OverdraftCost?.Total is not { } official) return IndicatorItems.None;
        var items = new List<CompositionItemDto>();
        foreach (var account in s.Selected is { } one ? [one] : s.Resolved.All)
        {
            if ((await calendarBalances.ReadSnapshotAsync(s.WorkspaceId, account.Id, s.Last, s.Today, ct))?.Snapshot is not { } snapshot) continue;
            foreach (var row in FinancialDecisionCalculator.OverdraftCostRows(account.Id, snapshot, s.First, s.Last, s.Today))
                items.Add(new($"OverdraftCost:{account.Id}:{items.Count}", row.Date, row.Kind == Saldo360.Application.Calendar.OverdraftChargeKind.Interest ? "Juros do cheque especial" : "IOF do cheque especial",
                    null, account.Name, Money.Format(row.Amount), row.Source switch { "Debited" => "OverdraftDebited", "Registered" => "OverdraftRegistered", _ => "OverdraftCharge" }, row.Source == "Estimated"));
        }
        return new(items, official);
    }

    private async Task<IndicatorItems> OwnFundsItemsAsync(IndicatorScope s, CancellationToken ct)
    {
        if (s.Selected is not { } account) return IndicatorItems.None;
        var byCompetence = await BuildCompetenceAsync(s.WorkspaceId, s.UserId, s.Month, s.Resolved.Requested!, account.Id, ct);
        var cashFlow = await BuildCashFlowAsync(s.WorkspaceId, s.UserId, s.Month, account.Id, s.Today, byCompetence, ct);
        var decision = await BuildDecisionAsync(s.WorkspaceId, s.Month, account, s.Resolved.All, s.Resolved.Kind!, s.Today, cashFlow, ct);
        if (decision?.SafeMargin is not { OwnFundsAmount: { } official } margin) return IndicatorItems.None;
        if ((await calendarBalances.ReadSnapshotAsync(s.WorkspaceId, account.Id, s.Last, s.Today, ct))?.Snapshot is not { } snapshot
            || await TodayBalanceAsync(s, account, ct) is not { } start) return IndicatorItems.None;
        var path = FinancialDecisionCalculator.Evaluate(snapshot.WithoutInferred(), s.Today, s.Last, account.EffectiveOverdraftLimit);
        if (path is not { Minimum: { } minimum, MinimumDate: { } date }) return IndicatorItems.None;
        // A disponibilidade não conta com receita nem repasse estimados.
        var items = new List<CompositionItemDto> { start };
        items.AddRange((await PathItemsAsync(s, account, s.Last, ct)).Where(i => i.Date <= date && i.Kind is not ("IncomeForecast" or "ProjectedRepasse")));
        // A redução sai do cálculo oficial (disponível − menor saldo), não da soma dos itens: um item que falte continua aparecendo como diferença.
        var reduction = Dec(official) - minimum;
        if (reduction != 0m)
        {
            var description = minimum < 0m ? "O saldo ficaria negativo: nada livre para gastar"
                : margin.BindingConstraint == "RecoveryTarget" && margin.Amount == official ? "Reservado para a meta de recuperação" : "Limitado ao saldo do banco hoje";
            items.Add(new("Adjustment:ownFunds", date, description, null, null, Money.Format(reduction), AdjustmentKind));
        }
        return new(items, official);
    }

    private async Task<IndicatorItems> ObligationItemsAsync(IndicatorScope s, CancellationToken ct)
    {
        if (s.Last < s.Today) return IndicatorItems.None;
        var decision = await BuildDecisionAsync(s.WorkspaceId, s.Month, s.Selected, s.Resolved.All, s.Resolved.Kind!, s.Today, null, ct);
        var items = (await PathItemsAsync(s, s.Selected, s.Last, ct)).Where(i => Dec(i.Amount) < 0m && i.Kind != "ProjectedRepasse").Select(i => i with { Amount = Money.Format(-Dec(i.Amount)) }).ToList();
        return new(items, decision?.Coverage.ObligationsConsidered);
    }

    private async Task<IndicatorItems> ConsumptionItemsAsync(IndicatorScope s, bool projected, CancellationToken ct)
    {
        var plan = (await PlanOnceAsync(s.WorkspaceId, s.UserId, s.Month, s.Resolved.Requested, s.Selected?.Id, ct)).Value;
        var (facts, paths) = await budgetFacts.ReadFactsAsync(s.WorkspaceId, s.First, s.First.AddMonths(1), ct);
        var realized = ExpenseDistributionCalculator.Realized(facts, await CardPayersAsync(s.WorkspaceId, ct), s.Selected?.Id);
        var items = realized.Where(f => f.Amount != 0m).Select(f => FactItem(f, paths)).ToList();
        foreach (var (projection, bills) in await cardProjection.ComputeWithBillsAsync(s.WorkspaceId, s.Today, ct))
        {
            if (s.Selected is { } account && projection.Card.PayerAccountId != account.Id) continue;
            var slice = PlanActualCalculator.Slice(projection, bills, s.Month);
            var due = projection.Invoices.FirstOrDefault(i => i.Competence == s.Month)?.Due ?? s.Last;
            // O total informado pelo banco é a referência da fatura; o que ele tem a mais ou a menos que as compras conhecidas aparece à parte, por cartão.
            var untracked = slice.Confirmed - realized.Where(f => f.CardId == slice.CardId).Sum(f => f.Amount);
            if (untracked != 0m) items.Add(new($"InvoiceDifference:{slice.CardId}", due, "Diferença entre a fatura do banco e as compras conhecidas", null, slice.Name, Money.Format(untracked), "InvoiceDifference"));
            if (projected && slice.PendingKnown != 0m) items.Add(new($"CardPending:{slice.CardId}", due, "Parcelas e compras a lançar", null, slice.Name, Money.Format(slice.PendingKnown), "CardPending"));
            if (projected && slice.Estimated != 0m) items.Add(new($"CardEstimated:{slice.CardId}", due, "Parcelas e gastos estimados", null, slice.Name, Money.Format(slice.Estimated), "CardPending", true));
        }
        if (!projected) return new(items, plan?.Expenses.Consumption.Realized);
        foreach (var code in new[] { "PendingPlanned", "PendingBank" })
            items.AddRange(await PendingItemsAsync(s.WorkspaceId, s.UserId, code, s.First, s.Last, s.Today, s.Selected, s.InScope(s.Selected), s.RepasseSources(s.Selected), s.Accounts, ct));
        return new(items, plan?.Expenses.Consumption.Projected);
    }

    private async Task<IndicatorItems> EssentialSpendingItemsAsync(IndicatorScope s, CancellationToken ct)
    {
        if (await essentialSpending.ReadAsync(s.WorkspaceId, s.UserId, s.Today, ct) is not { } read) return IndicatorItems.None;
        var months = EssentialCoverageCalculator.Build(read.First, read.Facts, read.Essential, read.Payers, read.PfAccounts, null).Months;
        if (months.Count == 0) return IndicatorItems.None;
        var items = EssentialCoverageCalculator.EssentialFacts(read.Facts, read.Essential, read.Payers, read.PfAccounts).Where(f => f.Amount != 0m).Select(f => FactItem(f, read.CategoryPaths)).ToList();
        return new(items, Money.Format(months.Sum(m => Dec(m.Total))));
    }

    private async Task<Dictionary<Guid, Guid>> CardPayersAsync(Guid workspaceId, CancellationToken ct) =>
        (await cardRepository.ListAsync(workspaceId, includeArchived: true, ct)).Where(c => c.DefaultPaymentAccountId is not null).ToDictionary(c => c.Id, c => c.DefaultPaymentAccountId!.Value);

    /// <summary>Um gasto do orçamento como item: o do cartão tem a data do vencimento da fatura, que é o mês em que ele conta.</summary>
    private static CompositionItemDto FactItem(BudgetFact f, IReadOnlyDictionary<Guid, string> categoryPaths) =>
        new($"{f.Origin}:{f.RecordId}", f.Date, f.Description, f.CategoryId is { } id ? categoryPaths.GetValueOrDefault(id) : null, f.CardName ?? f.AccountName, Money.Format(f.Amount), f.Origin switch
        {
            BudgetFactOrigin.CardInstallment or BudgetFactOrigin.CardKnownInstallment => "CardPurchase",
            BudgetFactOrigin.CardAdjustment => "CardAdjustment",
            BudgetFactOrigin.BankRefund => "Refund",
            BudgetFactOrigin.DebtPayment => "DebtPayment",
            _ => "Expense",
        });
}
