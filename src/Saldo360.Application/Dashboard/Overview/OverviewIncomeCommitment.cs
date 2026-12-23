using System.Globalization;
using Saldo360.Application.Budgets;
using Saldo360.Application.CreditCards.Projection;
using Saldo360.Application.Dashboard.PlanActual;
using Saldo360.Application.MonthlyPlan;
using Saldo360.Application.Pluggy;
using Saldo360.Application.Transfers;
using Saldo360.Domain.Accounts;
using Saldo360.Domain.Categories;

namespace Saldo360.Application.Dashboard.Overview;

/// <summary>Uma origem da renda recorrente: PjIncome (recebimentos das contas PJ), Repasse (PJ → PF, só com uma conta PF no recorte) ou Payer (mesmo pagador nos três meses).</summary>
public sealed record IncomeSourceDto(string Kind, string? Description, string MonthlyAmount);

/// <summary>
/// FINUX-40: parte da renda recorrente comprometida, na competência e no recorte, com dívidas, financiamentos e parcelas de cartão. <c>Percent</c> com uma casa, pode passar de 100.
/// <c>MonthlyIncome</c> = soma das medianas mensais das origens que se repetiram em cada um dos três últimos meses fechados. <c>State</c>: Complete, Partial (há ressalva em <c>Reasons</c>) ou
/// Unavailable (sem renda recorrente confiável: percentual e renda nulos, nunca zero; o comprometido continua informado).
/// </summary>
public sealed record OverviewIncomeCommitmentDto(string State, string? Percent, string? Committed, string? Debts, string? Financing, string? CardInstallments, string? MonthlyIncome,
    string? IncomeFrom, string? IncomeThrough, IReadOnlyList<IncomeSourceDto> Sources, IReadOnlyList<string> Reasons);

/// <summary>Um recebimento da janela da renda, já sem devoluções, entradas que não são receita e transferências entre contas próprias.</summary>
public sealed record IncomeEvidence(DateOnly Date, decimal Amount, string Kind, string Description);

public enum CommitmentGroup { Debt, Financing, CardInstallment }

public sealed record CommittedItem(CommitmentGroup Group, string Id, DateOnly Date, string Description, Guid? CategoryId, string? Account, decimal Amount, bool Estimated);

public sealed record CommittedItems(IReadOnlyList<CommittedItem> Items, bool Unassigned);

public static class IncomeCommitmentCalculator
{
    public const int WindowMonths = 3;

    public static class Kinds
    {
        public const string PjIncome = "PjIncome";
        public const string Repasse = "Repasse";
        public const string Payer = "Payer";
    }

    public static class Reasons
    {
        public const string InsufficientHistory = "InsufficientHistory";
        public const string NoRecurringIncome = "NoRecurringIncome";
        /// <summary>O menor mês da renda recorrente é menos da metade do maior.</summary>
        public const string VariableIncome = "VariableIncome";
        /// <summary>Com uma conta no recorte, há parcela de dívida ou de cartão sem conta de pagamento: não dá para saber se é desta conta.</summary>
        public const string UnassignedCommitments = "UnassignedCommitments";
        public const string CardInstallmentsIncomplete = "CardInstallmentsIncomplete";
        public const string ReadFailed = "ReadFailed";
    }

    private static readonly string[] FinancingWords = ["financiamento", "emprestimo", "consorcio", "crediario", "divida"];

    public static bool IsFinancingCategory(string name)
    {
        var text = PluggyFinancialMapper.Normalize(name);
        return FinancingWords.Any(word => text.Contains(word, StringComparison.Ordinal));
    }

    /// <summary>A janela da renda: os três meses fechados antes da competência ou, no mês corrente e nos futuros, antes de hoje.</summary>
    public static DateOnly WindowStart(DateOnly month, DateOnly today)
    {
        var current = new DateOnly(today.Year, today.Month, 1);
        return (month < current ? month : current).AddMonths(-WindowMonths);
    }

    /// <summary>
    /// O que compromete a renda na competência. Cada fato do orçamento já representa uma obrigação por uma única origem e entra em UM grupo só, mesmo atendendo a mais de um critério;
    /// <paramref name="occurrences"/> traz as parcelas de cartão que ainda não estão em nenhuma fatura (o motor de cartões já retira as faturadas).
    /// </summary>
    public static CommittedItems Commitments(IReadOnlyList<BudgetFact> facts, IReadOnlyList<(CardInfo Card, CardOccurrence Occurrence)> occurrences, IReadOnlySet<Guid> financingCategories,
        IReadOnlyDictionary<Guid, Guid> cardPayers, Guid? accountId)
    {
        var items = new List<CommittedItem>();
        var unassigned = false;
        bool InScope(Guid? account)
        {
            if (accountId is null) return true;
            if (account is null) unassigned = true;
            return account == accountId;
        }
        bool Financing(Guid? category) => category is { } id && financingCategories.Contains(id);

        foreach (var fact in facts)
        {
            CommitmentGroup? group = fact.Origin is BudgetFactOrigin.DebtPayment or BudgetFactOrigin.DebtInstallment ? CommitmentGroup.Debt
                : fact.IsCard && (fact.InvoiceFinancing || fact.InstallmentTotal > 1) ? CommitmentGroup.CardInstallment
                : Financing(fact.CategoryId) ? CommitmentGroup.Financing : null;
            if (group is not { } found || !InScope(fact.CardId is { } card ? cardPayers.TryGetValue(card, out var payer) ? payer : null : fact.AccountId)) continue;
            // Pix pago com o cartão: o orçamento desconta o que já é despesa na conta, mas a parcela da fatura é devida por inteiro.
            var amount = found == CommitmentGroup.CardInstallment ? fact.Amount + fact.AlreadySpent : fact.Amount;
            if (amount != 0m) items.Add(new(found, $"{fact.Origin}:{fact.RecordId}", fact.Date, fact.Description, fact.CategoryId, fact.CardName ?? fact.AccountName, amount, false));
        }
        foreach (var (card, occurrence) in occurrences)
        {
            var installment = occurrence.Total > 1;
            if (!installment && !Financing(occurrence.CategoryId) || !InScope(card.PayerAccountId)) continue;
            items.Add(new(installment ? CommitmentGroup.CardInstallment : CommitmentGroup.Financing, $"CardOccurrence:{occurrence.CardId}:{occurrence.Key}", occurrence.Due,
                installment ? InstallmentLabel.Build(occurrence.Description, occurrence.Number, occurrence.Total).Title + $" ({occurrence.Number}/{occurrence.Total})" : occurrence.Description,
                occurrence.CategoryId, card.Name, occurrence.Amount, occurrence.Quality != "Known"));
        }
        return new(items, unassigned);
    }

    public static OverviewIncomeCommitmentDto Build(DateOnly windowStart, IReadOnlyList<IncomeEvidence> receipts, CommittedItems commitments, bool cardInstallmentsIncomplete)
    {
        decimal Of(CommitmentGroup group) => commitments.Items.Where(i => i.Group == group).Sum(i => i.Amount);
        var committed = commitments.Items.Sum(i => i.Amount);
        OverviewIncomeCommitmentDto Result(string state, string? percent, string? income, IReadOnlyList<IncomeSourceDto> sources, IReadOnlyList<string> reasons) =>
            new(state, percent, PlanActualCalculator.Cents(committed), PlanActualCalculator.Cents(Of(CommitmentGroup.Debt)), PlanActualCalculator.Cents(Of(CommitmentGroup.Financing)),
                PlanActualCalculator.Cents(Of(CommitmentGroup.CardInstallment)), income, Key(windowStart), Key(windowStart.AddMonths(WindowMonths - 1)), sources, reasons);

        var months = Enumerable.Range(0, WindowMonths).Select(windowStart.AddMonths).ToList();
        var valid = receipts.Where(r => r.Amount > 0m && r.Date >= windowStart && r.Date < windowStart.AddMonths(WindowMonths) && (r.Kind == Kinds.Repasse || IncomeInference.IsOperational(r.Description))).ToList();
        if (months.Any(month => !valid.Any(r => InMonth(r.Date, month)))) return Result("Unavailable", null, null, [], [Reasons.InsufficientHistory]);

        // Só é recorrente o que chegou em cada um dos três meses. O pagador da PJ pode mudar de descrição ao trocar de banco, então ali a origem é o conjunto das contas PJ.
        var recurring = valid.GroupBy(r => (r.Kind, Payer: r.Kind == Kinds.Payer ? CardInstallmentProjector.BaseKey(r.Description) : ""))
            .Select(g => (g.Key.Kind, g.OrderByDescending(r => r.Date).First().Description, ByMonth: months.Select(month => g.Where(r => InMonth(r.Date, month)).Sum(r => r.Amount)).ToList()))
            .Where(s => s.ByMonth.All(amount => amount > 0m)).ToList();
        if (recurring.Count == 0) return Result("Unavailable", null, null, [], [Reasons.NoRecurringIncome]);

        var sources = recurring.Select(s => (s.Kind, s.Description, Typical: s.ByMonth.Order().ElementAt(WindowMonths / 2))).OrderByDescending(s => s.Typical).ToList();
        var income = sources.Sum(s => s.Typical);
        var totals = Enumerable.Range(0, WindowMonths).Select(i => recurring.Sum(s => s.ByMonth[i])).ToList();
        var reasons = new List<string>();
        if (totals.Min() * 2m < totals.Max()) reasons.Add(Reasons.VariableIncome);
        if (commitments.Unassigned) reasons.Add(Reasons.UnassignedCommitments);
        if (cardInstallmentsIncomplete) reasons.Add(Reasons.CardInstallmentsIncomplete);
        var percent = decimal.Round(committed * 100m / income, 1, MidpointRounding.AwayFromZero).ToString("0.0", CultureInfo.InvariantCulture);
        return Result(reasons.Count == 0 ? "Complete" : "Partial", percent, PlanActualCalculator.Cents(income),
            sources.Select(s => new IncomeSourceDto(s.Kind, s.Kind == Kinds.Payer ? s.Description : null, PlanActualCalculator.Cents(s.Typical)!)).ToList(), reasons);
    }

    private static bool InMonth(DateOnly date, DateOnly month) => date.Year == month.Year && date.Month == month.Month;
    private static string Key(DateOnly month) => month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
}

public sealed partial class DashboardOverviewService
{
    private async Task<(OverviewIncomeCommitmentDto Commitment, IReadOnlyList<CommittedItem> Items, IReadOnlyDictionary<Guid, string> Categories)> ReadIncomeCommitmentAsync(IndicatorScope s, CancellationToken ct)
    {
        var categories = (await categoryRepository.ListAsync(s.WorkspaceId, includeInactive: true, ct)).ToDictionary(c => c.Id);
        var paths = categories.Values.ToDictionary(c => c.Id, c => c.ParentCategoryId is { } parent && categories.TryGetValue(parent, out var main) ? $"{main.Name} / {c.Name}" : c.Name);
        var financing = categories.Values.Where(c => c.Type == CategoryType.Expense && IncomeCommitmentCalculator.IsFinancingCategory(paths[c.Id])).Select(c => c.Id).ToHashSet();

        var (facts, _) = await budgetFacts.ReadFactsAsync(s.WorkspaceId, s.First, s.First.AddMonths(1), ct);
        var projections = (await cardProjection.ComputeWithBillsAsync(s.WorkspaceId, s.Today, ct)).Select(p => p.Projection).ToList();
        var occurrences = projections.SelectMany(p => (p.Occurrences ?? []).Where(o => o.Competence == s.Month).Select(o => (p.Card, o))).ToList();
        var incomplete = projections.Where(p => s.Selected is null || p.Card.PayerAccountId == s.Selected.Id)
            .Any(p => p.CoverageIn(s.Month, s.Today).Reasons.Any(r => r is CardCoverageReasons.UnprojectedInstallments or CardCoverageReasons.AmbiguousInstallments));
        var commitments = IncomeCommitmentCalculator.Commitments(facts, occurrences, financing, await CardPayersAsync(s.WorkspaceId, ct), s.Selected?.Id);

        var from = IncomeCommitmentCalculator.WindowStart(s.First, s.Today);
        return (IncomeCommitmentCalculator.Build(from, await ReadIncomeEvidenceAsync(s, from, ct), commitments, incomplete), commitments.Items, paths);
    }

    /// <summary>Receitas da janela pela mesma regra da receita realizada da Visão Geral, inclusive o repasse da PJ quando o recorte é uma conta PF.</summary>
    private async Task<List<IncomeEvidence>> ReadIncomeEvidenceAsync(IndicatorScope s, DateOnly from, CancellationToken ct)
    {
        var through = from.AddMonths(IncomeCommitmentCalculator.WindowMonths).AddDays(-1);
        var pj = s.Accounts.Where(a => a.FinancialScope == FinancialScope.PJ).Select(a => a.Id).ToHashSet();
        var receipts = (await planBasis.LoadRealizedMovementsAsync(s.WorkspaceId, from, through, s.Selected is null ? null : [s.Selected.Id], ct)).Where(m => m.Revenue > 0m)
            .Select(m => new IncomeEvidence(m.Date, m.Revenue, pj.Contains(m.AccountId) ? IncomeCommitmentCalculator.Kinds.PjIncome : IncomeCommitmentCalculator.Kinds.Payer, m.Description)).ToList();
        var (inScope, repasseSources) = (s.InScope(s.Selected), s.RepasseSources(s.Selected));
        if (repasseSources.Count > 0)
            receipts.AddRange((await LoadTransfersAsync(s.WorkspaceId, from, through, ct))
                .Where(t => repasseSources.Contains(t.SourceAccount.Id) && TransferPerspective.Classify(t.SourceAccount.Id, t.DestinationAccount.Id, inScope) == TransferRelation.Inbound)
                .Select(t => new IncomeEvidence(t.TransferDate, t.Amount, IncomeCommitmentCalculator.Kinds.Repasse, "")));
        return receipts;
    }

    private async Task<OverviewIncomeCommitmentDto> BuildIncomeCommitmentAsync(IndicatorScope scope, CancellationToken ct)
    {
        try
        {
            return (await ReadIncomeCommitmentAsync(scope, ct)).Commitment;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return new("Unavailable", null, null, null, null, null, null, null, null, [], [IncomeCommitmentCalculator.Reasons.ReadFailed]);
        }
    }

    private async Task<IndicatorItems> IncomeCommitmentItemsAsync(IndicatorScope s, CancellationToken ct)
    {
        var (commitment, items, categories) = await ReadIncomeCommitmentAsync(s, ct);
        return new(items.Select(i => new CompositionItemDto(i.Id, i.Date, i.Description, i.CategoryId is { } id ? categories.GetValueOrDefault(id) : null, i.Account, Saldo360.Domain.Common.Money.Format(i.Amount),
            i.Group switch { CommitmentGroup.Debt => "DebtInstallment", CommitmentGroup.Financing => "Financing", _ => "CardInstallment" }, i.Estimated)).ToList(), commitment.Committed);
    }
}
