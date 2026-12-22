using System.Globalization;
using Saldo360.Application.Accounts;
using Saldo360.Application.Calendar;
using Saldo360.Application.Dashboard.PlanActual;
using Saldo360.Application.Transfers;
using Saldo360.Domain.Accounts;
using Saldo360.Domain.Categories;
using Saldo360.Domain.Common;

namespace Saldo360.Application.Dashboard.Overview;

/// <summary>
/// Um item de uma parte da composição do fluxo de caixa. <c>Amount</c> tem o sinal com que entra na parte (uma devolução reduz as despesas pagas, então é negativa).
/// <c>Kind</c> realizado: Revenue, PjRepasse, Expense, Refund, HistoricalInvoicePayment, CardInvoicePayment ou Transfer. Previsto: Planned, Recurrence, DebtInstallment,
/// BankScheduled, OverdraftCharge, ProjectedTax, IncomeForecast, ProjectedRepasse, PlannedRepasse, PlannedTransfer, CardInvoice ou CardInvoiceScheduled.
/// Indicadores (FINUX-17): StartingBalance, NonRevenue, OverdraftDebited, OverdraftRegistered, CardPurchase, CardAdjustment, InvoiceDifference, CardPending, DebtPayment e Adjustment; neles, uma saída é negativa.
/// <c>Estimated</c>: o valor é uma estimativa (juros do cheque especial, DAS, receita por horas, repasse projetado, fatura sem total do banco), não um valor conhecido.
/// </summary>
public sealed record CompositionItemDto(string Key, DateOnly Date, string Description, string? Category, string? Account, string Amount, string Kind, bool Estimated = false);

/// <summary>
/// Itens de uma parte da composição (FINUX-17). <c>Total</c> é a soma dos itens e <c>Official</c> o valor da parte na Visão Geral (mesmo escopo e competência).
/// Se diferirem, <c>State</c> é Partial com <c>UnexplainedDifference</c>: a diferença aparece, nunca é escondida.
/// </summary>
public sealed record CompositionItemsDto(string State, string Competence, string Code, string Total, string? Official, IReadOnlyList<CompositionItemDto> Items, IReadOnlyList<string> Reasons);

public sealed partial class DashboardOverviewService
{
    private static readonly string[] RealizedCompositionCodes = ["IncomeRealized", "BankExpenses", "CardInvoicePayments", "TransfersReceived", "TransfersSent"];
    private static readonly string[] PendingCompositionCodes = ["IncomePending", "PendingPlanned", "PendingBank", "PendingCardInvoices", "PendingTransfersReceived", "PendingTransfersSent"];

    /// <summary>Partes da composição que podem ser detalhadas: as realizadas e as previstas.</summary>
    public static readonly IReadOnlyList<string> DetailedCompositionCodes = [.. RealizedCompositionCodes, .. PendingCompositionCodes];

    public async Task<PlanActualResult<CompositionItemsDto>> GetCompositionItemsAsync(Guid workspaceId, Guid userId, string? competence, string? scope, Guid? accountId, string? code,
        CancellationToken ct)
    {
        var part = DetailedCompositionCodes.Concat(Indicators.All).FirstOrDefault(c => string.Equals(c, code?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (part is null)
            return new(PlanActualAccess.Invalid, null, new Dictionary<string, string[]> { ["code"] = [$"Use {string.Join(", ", DetailedCompositionCodes.Concat(Indicators.All))}."] });
        var resolved = await ResolveAsync(workspaceId, userId, competence, scope, accountId, ct);
        if (resolved.Error is { } error) return new(error.Access, null, error.Errors);
        var (month, requested, selected, today) = (resolved.Month!, resolved.Requested!, resolved.Selected, resolved.Today);
        _primaryAccountId = resolved.All.FirstOrDefault(a => a.IsPrimary)?.Id;
        if (Indicators.All.Contains(part)) return new(PlanActualAccess.Allowed, await BuildIndicatorItemsAsync(workspaceId, userId, part, resolved, ct), null);
        var first = new DateOnly(int.Parse(month[..4], CultureInfo.InvariantCulture), int.Parse(month[5..], CultureInfo.InvariantCulture), 1);
        var last = first.AddMonths(1).AddDays(-1);

        // Mesmo recorte do Plano × Realizado e das transferências da Visão Geral: a conta escolhida ou todas as contas do orçamento (inclusive inativas).
        var workspaceAccounts = (await accountService.ListAsync(workspaceId, userId, includeInactive: true, ct)) ?? [];
        var inScope = selected is null ? workspaceAccounts.Select(a => a.Id).ToHashSet() : [selected.Id];
        // Repasse PJ → PF: na conta PF sozinha é receita (TransferPerspective.IsPfIncome), não transferência recebida.
        var repasseSources = selected?.FinancialScope == FinancialScope.PF
            ? workspaceAccounts.Where(a => a.FinancialScope == FinancialScope.PJ).Select(a => a.Id).ToHashSet() : [];

        var items = RealizedCompositionCodes.Contains(part)
            ? await RealizedItemsAsync(workspaceId, part, first, last, selected, inScope, repasseSources, ct)
            : await PendingItemsAsync(workspaceId, userId, part, first, last, today, selected, inScope, repasseSources, workspaceAccounts, ct);

        var ordered = items.OrderBy(i => i.Date).ThenByDescending(i => Dec(i.Amount)).ThenBy(i => i.Description, StringComparer.CurrentCultureIgnoreCase).ToList();
        var official = await OfficialCompositionAmountAsync(workspaceId, userId, month, requested, selected?.Id, part, ct);
        return new(PlanActualAccess.Allowed, Compose(month, part, ordered, official), null);
    }

    private async Task<List<CompositionItemDto>> RealizedItemsAsync(Guid workspaceId, string part, DateOnly first, DateOnly last, FinancialAccountDto? selected,
        IReadOnlySet<Guid> inScope, IReadOnlySet<Guid> repasseSources, CancellationToken ct)
    {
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
        foreach (var t in await LoadTransfersAsync(workspaceId, first, last, ct))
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
        return items;
    }

    /// <summary>
    /// Itens previstos do mês, das mesmas fontes que somam as partes no saldo projetado: pendências da Agenda (previsões, recorrências, parcelas de dívida), débitos pendentes
    /// do banco sem previsão que os cubra, juros e IOF estimados do cheque especial, DAS projetado, receita PJ estimada e repasse projetado, faturas devidas e transferências previstas.
    /// </summary>
    private async Task<List<CompositionItemDto>> PendingItemsAsync(Guid workspaceId, Guid userId, string part, DateOnly first, DateOnly last, DateOnly today, FinancialAccountDto? selected,
        IReadOnlySet<Guid> inScope, IReadOnlySet<Guid> repasseSources, IReadOnlyList<FinancialAccountDto> workspaceAccounts, CancellationToken ct)
    {
        var items = new List<CompositionItemDto>();
        bool InMonth(DateOnly date) => date >= first && date <= last;
        string? NameOf(Guid id) => workspaceAccounts.FirstOrDefault(a => a.Id == id)?.Name;
        var pfSelected = selected?.FinancialScope == FinancialScope.PF;

        if (part is "IncomePending" or "PendingPlanned")
        {
            var type = part == "IncomePending" ? CategoryType.Income : CategoryType.Expense;
            var agenda = await CalendarOnceAsync(workspaceId, userId, new(first, last, selected?.Id, null), ct);
            var pending = (agenda.Calendar?.Items ?? []).AsEnumerable();
            // Vencida antes deste mês com débito já no banco: o saldo a desconta no mês em que o dinheiro sai, então ela é item deste mês.
            var overdueFrom = today.AddDays(-OverdueLookbackDays);
            var overdueThrough = first <= today ? first.AddDays(-1) : today.AddDays(-1);
            if (type == CategoryType.Expense && last >= today && overdueThrough >= overdueFrom)
            {
                var overdue = await CalendarOnceAsync(workspaceId, userId, new(overdueFrom, overdueThrough, selected?.Id, null), ct);
                pending = pending.Concat((overdue.Calendar?.Items ?? []).Where(i => i.BankScheduledDate is not null));
            }
            foreach (var item in pending)
            {
                if (item.Type != type || item.Status is not (FinancialCalendarStatus.Pending or FinancialCalendarStatus.Overdue)) continue;
                var kind = item.Source switch
                {
                    FinancialCalendarSource.PlannedTransaction => "Planned",
                    FinancialCalendarSource.RecurrenceOccurrence => "Recurrence",
                    FinancialCalendarSource.DebtInstallment => "DebtInstallment",
                    _ => null,
                };
                if (kind is null) continue;
                var date = item.CashDate(today); // com débito já no banco, o dia em que o saldo projetado a desconta
                if (!InMonth(date)) continue;
                items.Add(new($"{item.Source}:{item.Id}:{item.OccurrenceNumber}", date, item.Description, item.Category?.Name, item.Account?.Name, Money.Format(item.Amount), kind));
            }
        }

        var snapshot = (await calendarBalances.ReadSnapshotAsync(workspaceId, selected?.Id, last, today, ct))?.Snapshot;
        if (snapshot is not null)
        {
            switch (part)
            {
                case "PendingBank":
                    foreach (var c in (snapshot.PendingBank ?? []).Where(c => c.State == PendingBankCoverageState.Uncovered && InMonth(c.Debit.Date)))
                        items.Add(new($"PendingBank:{c.Debit.Id}", c.Debit.Date, c.Debit.BankDescription ?? c.Debit.Description, null, NameOf(c.Debit.AccountId),
                            Money.Format(c.Debit.Amount), "BankScheduled"));
                    break;
                case "PendingPlanned":
                    foreach (var charge in (snapshot.ProjectedOverdraftCharges ?? []).Where(c => InMonth(c.Date)))
                        items.Add(new($"OverdraftCharge:{charge.AccountId}:{charge.Kind}:{charge.UsageFrom:yyyy-MM-dd}", charge.Date, charge.Description, null, NameOf(charge.AccountId),
                            Money.Format(charge.Amount), "OverdraftCharge", true));
                    foreach (var tax in (snapshot.ProjectedTax ?? []).Where(t => InMonth(t.Date) && t.Expense != 0m))
                        items.Add(new($"ProjectedTax:{tax.Date:yyyy-MM-dd}", tax.Date, "DAS projetado do Simples Nacional", null, null, Money.Format(tax.Expense), "ProjectedTax", true));
                    break;
                case "PendingCardInvoices":
                    var cards = (await cardRepository.ListAsync(workspaceId, true, ct)).ToDictionary(c => c.Id, c => c.Name);
                    foreach (var invoice in (snapshot.CardObligationDetails ?? []).Where(d => InMonth(d.Date)))
                    {
                        var name = cards.GetValueOrDefault(invoice.CardId) ?? "Cartão";
                        var description = invoice.Competence is { } competence ? $"Fatura {name} · {competence}" : $"Compromisso do cartão {name}";
                        var estimated = !invoice.Scheduled && invoice.Basis != Saldo360.Application.CreditCards.Projection.ObligationBasis.BankTotal;
                        items.Add(new($"CardInvoice:{invoice.CardId}:{invoice.InvoiceId}:{invoice.Date:yyyy-MM-dd}", invoice.Date, description, null, null, Money.Format(invoice.Amount),
                            invoice.Scheduled ? "CardInvoiceScheduled" : "CardInvoice", estimated));
                    }
                    break;
            }
            // Previsões inferidas (receita PJ por horas e repasse PJ → PF projetado): estimativas já somadas nas previstas. Na conta PF sozinha, a entrada é o repasse.
            foreach (var row in (snapshot.InferredPending ?? []).Where(r => InMonth(r.Date)))
            {
                var (amount, kind, description) = part switch
                {
                    "IncomePending" => (row.Income, pfSelected ? "ProjectedRepasse" : "IncomeForecast", pfSelected ? "Repasse projetado da PJ" : "Receita PJ estimada pelas horas"),
                    "PendingTransfersReceived" => (row.TransferIn, "ProjectedRepasse", "Repasse projetado recebido"),
                    "PendingTransfersSent" => (row.TransferOut, "ProjectedRepasse", "Repasse projetado para a PF"),
                    _ => (0m, "", ""),
                };
                if (amount != 0m) items.Add(new($"Inferred:{kind}:{row.Date:yyyy-MM-dd}", row.Date, description, null, null, Money.Format(amount), kind, true));
            }
        }

        if (part is "IncomePending" or "PendingTransfersReceived" or "PendingTransfersSent")
        {
            foreach (var p in (await PlannedTransfers.ListAsync(workspaceId, first, last, false, today, ct))
                         .Where(p => p.Status is PlannedTransferStatus.Planned or PlannedTransferStatus.Overdue && InMonth(p.DueDate)))
            {
                var relation = TransferPerspective.Classify(p.SourceAccount.Id, p.DestinationAccount.Id, inScope);
                var repasse = relation == TransferRelation.Inbound && repasseSources.Contains(p.SourceAccount.Id);
                var include = part switch
                {
                    "IncomePending" => repasse,
                    "PendingTransfersReceived" => relation == TransferRelation.Inbound && !repasse,
                    "PendingTransfersSent" => relation == TransferRelation.Outbound,
                    _ => false,
                };
                if (!include) continue;
                var counterpart = relation == TransferRelation.Inbound ? p.SourceAccount.Name : p.DestinationAccount.Name;
                items.Add(new($"PlannedTransfer:{p.Id}", p.DueDate, string.IsNullOrWhiteSpace(p.Description) ? counterpart : p.Description.Trim(), null, counterpart,
                    Money.Format(p.Amount), repasse ? "PlannedRepasse" : "PlannedTransfer"));
            }
        }
        return items;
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
            return part switch
            {
                "IncomeRealized" => plan.Income.Realized,
                "IncomePending" => plan.Income.Pending,
                "PendingTransfersReceived" => Money.Format(plan.Situation.PendingTransferIn),
                "PendingTransfersSent" => Money.Format(plan.Situation.PendingTransferOut),
                _ => plan.Expenses.CashFlow.Components.FirstOrDefault(c => c.Code == part)?.Amount,
            };
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }
}
