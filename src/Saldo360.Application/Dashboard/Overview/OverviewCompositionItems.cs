using System.Globalization;
using Saldo360.Application.Dashboard.PlanActual;
using Saldo360.Application.Transfers;
using Saldo360.Domain.Accounts;
using Saldo360.Domain.Common;

namespace Saldo360.Application.Dashboard.Overview;

/// <summary>
/// Um item de uma parte da composição do fluxo de caixa. <c>Amount</c> tem o sinal com que entra na parte (uma devolução reduz as despesas pagas, então é negativa).
/// <c>Kind</c>: Revenue, PjRepasse, Expense, Refund, HistoricalInvoicePayment, CardInvoicePayment ou Transfer.
/// </summary>
public sealed record CompositionItemDto(string Key, DateOnly Date, string Description, string? Category, string? Account, string Amount, string Kind);

/// <summary>
/// Itens de uma parte REALIZADA da composição (FINUX-17). <c>Total</c> é a soma dos itens e <c>Official</c> o valor da parte na Visão Geral (mesmo escopo e competência).
/// Se diferirem, <c>State</c> é Partial com <c>UnexplainedDifference</c>: a diferença aparece, nunca é escondida.
/// </summary>
public sealed record CompositionItemsDto(string State, string Competence, string Code, string Total, string? Official, IReadOnlyList<CompositionItemDto> Items, IReadOnlyList<string> Reasons);

public sealed partial class DashboardOverviewService
{
    /// <summary>Partes realizadas que podem ser detalhadas. As previstas (Agenda, débitos pendentes do banco, faturas devidas) ficam para uma etapa seguinte.</summary>
    public static readonly IReadOnlyList<string> DetailedCompositionCodes = ["IncomeRealized", "BankExpenses", "CardInvoicePayments", "TransfersReceived", "TransfersSent"];

    public async Task<PlanActualResult<CompositionItemsDto>> GetCompositionItemsAsync(Guid workspaceId, Guid userId, string? competence, string? scope, Guid? accountId, string? code,
        CancellationToken ct)
    {
        var part = DetailedCompositionCodes.FirstOrDefault(c => string.Equals(c, code?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (part is null)
            return new(PlanActualAccess.Invalid, null, new Dictionary<string, string[]> { ["code"] = [$"Use {string.Join(", ", DetailedCompositionCodes)}."] });
        var resolved = await ResolveAsync(workspaceId, userId, competence, scope, accountId, ct);
        if (resolved.Error is { } error) return new(error.Access, null, error.Errors);
        var (month, requested, selected) = (resolved.Month!, resolved.Requested!, resolved.Selected);
        _primaryAccountId = resolved.All.FirstOrDefault(a => a.IsPrimary)?.Id;
        var first = new DateOnly(int.Parse(month[..4], CultureInfo.InvariantCulture), int.Parse(month[5..], CultureInfo.InvariantCulture), 1);
        var last = first.AddMonths(1).AddDays(-1);

        // Mesmo recorte do Plano × Realizado e das transferências da Visão Geral: a conta escolhida ou todas as contas do orçamento (inclusive inativas).
        var workspaceAccounts = (await accountService.ListAsync(workspaceId, userId, includeInactive: true, ct)) ?? [];
        var inScope = selected is null ? workspaceAccounts.Select(a => a.Id).ToHashSet() : [selected.Id];
        // Repasse PJ → PF: na conta PF sozinha é receita (TransferPerspective.IsPfIncome), não transferência recebida.
        var repasseSources = selected?.FinancialScope == FinancialScope.PF
            ? workspaceAccounts.Where(a => a.FinancialScope == FinancialScope.PJ).Select(a => a.Id).ToHashSet() : [];

        var items = new List<CompositionItemDto>();
        if (part is "IncomeRealized" or "BankExpenses" or "CardInvoicePayments")
        {
            var movements = await planBasis.LoadRealizedMovementsAsync(workspaceId, first, last, selected is null ? null : [selected.Id], ct);
            foreach (var m in movements)
            {
                // Mesma conta do realizado da Agenda: o pagamento de fatura é a parte "faturas pagas", exceto o que quitou fatura histórica, que é despesa da conta.
                var cardPart = Math.Max(0m, m.CardPayment - m.HistoricalInvoicePayment);
                var (amount, kind) = part switch
                {
                    "IncomeRealized" => (m.Revenue, "Revenue"),
                    "CardInvoicePayments" => (cardPart, "CardInvoicePayment"),
                    _ => (m.NetExpense - cardPart, m.Refund != 0m ? "Refund" : m.HistoricalInvoicePayment != 0m ? "HistoricalInvoicePayment" : "Expense"),
                };
                if (amount != 0m) items.Add(new($"Transaction:{m.TransactionId}", m.Date, m.Description, m.Category, m.Account, Money.Format(amount), kind));
            }
        }
        var transfers = await LoadTransfersAsync(workspaceId, first, last, ct);
        foreach (var t in transfers)
        {
            var relation = TransferPerspective.Classify(t.SourceAccount.Id, t.DestinationAccount.Id, inScope);
            var repasse = relation == TransferRelation.Inbound && repasseSources.Contains(t.SourceAccount.Id);
            var include = part switch
            {
                "IncomeRealized" => repasse,
                "TransfersReceived" => relation == TransferRelation.Inbound && !repasse,
                "TransfersSent" => relation == TransferRelation.Outbound,
                _ => false,
            };
            if (!include) continue;
            var counterpart = relation == TransferRelation.Inbound ? t.SourceAccount.Name : t.DestinationAccount.Name;
            items.Add(new($"Transfer:{t.Id}", t.TransferDate, string.IsNullOrWhiteSpace(t.Description) ? counterpart : t.Description.Trim(), null, counterpart,
                Money.Format(t.Amount), repasse ? "PjRepasse" : "Transfer"));
        }

        var ordered = items.OrderBy(i => i.Date).ThenByDescending(i => Dec(i.Amount)).ThenBy(i => i.Description, StringComparer.CurrentCultureIgnoreCase).ToList();
        var total = ordered.Sum(i => Dec(i.Amount));
        var official = await OfficialCompositionAmountAsync(workspaceId, userId, month, requested, selected?.Id, part, ct);
        var reasons = new List<string>();
        if (official is null) reasons.Add("OfficialTotalUnavailable");
        else if (Dec(official) != total) reasons.Add("UnexplainedDifference");
        return new(PlanActualAccess.Allowed, new(reasons.Count == 0 ? "Complete" : "Partial", month, part, Money.Format(total), official, ordered, reasons), null);
    }

    /// <summary>O valor da parte como a composição da Visão Geral o mostra (mesmo cálculo de <see cref="MonthlyResultCalculator"/>); nulo se não puder ser lido.</summary>
    private async Task<string?> OfficialCompositionAmountAsync(Guid workspaceId, Guid userId, string month, string requested, Guid? accountId, string part, CancellationToken ct)
    {
        try
        {
            if (part is "TransfersReceived" or "TransfersSent")
            {
                var workspaceAccounts = (await accountService.ListAsync(workspaceId, userId, includeInactive: true, ct)) ?? [];
                var selected = accountId is null ? workspaceAccounts.Select(a => a.Id).ToHashSet() : new HashSet<Guid> { accountId.Value };
                var pfSingle = accountId is { } single && workspaceAccounts.FirstOrDefault(a => a.Id == single)?.FinancialScope == FinancialScope.PF;
                var sources = pfSingle ? workspaceAccounts.Where(a => a.FinancialScope == FinancialScope.PJ).Select(a => a.Id).ToHashSet() : [];
                var flows = await BuildTransferFlowsAsync(workspaceId, month, selected, ct, sources);
                return flows.State != "Complete" ? null : part == "TransfersReceived" ? flows.Received : flows.Sent;
            }
            var plan = (await PlanOnceAsync(workspaceId, userId, month, requested, accountId, ct)).Value;
            if (plan is null) return null;
            return part == "IncomeRealized" ? plan.Income.Realized : plan.Expenses.CashFlow.Components.FirstOrDefault(c => c.Code == part)?.Amount;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }
}
