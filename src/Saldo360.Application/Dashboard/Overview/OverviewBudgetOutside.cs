using Saldo360.Application.Calendar;
using Saldo360.Application.Dashboard.PlanActual;
using Saldo360.Domain.Categories;
using Saldo360.Domain.Transactions;

namespace Saldo360.Application.Dashboard.Overview;

// Detalhamento da linha "Despesas fora dos cartões" do orçamento PF, sob demanda. A base é a mesma de pfBudgetControl.outsideCards: o efetivado são as despesas lançadas nas contas PF menos os
// pagamentos de fatura (que não são consumo novo); o comprometido são as previsões pendentes da agenda (previstos, recorrências e parcelas de dívida) mais o débito agendado no banco que nenhuma
// previsão cobre. Transferências entre contas próprias não entram. Somente leitura: nada é somado no navegador.

/// <summary>Uma despesa fora dos cartões. <c>State</c>: Realized (paga), Pending (prevista, ainda no prazo), Overdue (prevista e vencida) ou BankScheduled (débito já no banco, com ou sem previsão; a data é a do banco).</summary>
public sealed record BudgetOutsideItemDto(string Key, DateOnly Date, string Description, string? Category, string? Account, string Amount, string State);

/// <summary>
/// <c>Realized</c> + <c>Committed</c> = <c>Total</c> (soma dos itens); <c>Official</c> = <c>pfBudgetControl.outsideCards.projected</c>. Se diferirem, <c>State</c> é Partial com <c>UnexplainedDifference</c>
/// e o total oficial é preservado.
/// </summary>
public sealed record BudgetOutsideDto(string State, string Competence, string Total, string Realized, string Committed, string? Official, IReadOnlyList<BudgetOutsideItemDto> Items, IReadOnlyList<string> Reasons);

public sealed partial class DashboardOverviewService
{
    public async Task<PlanActualResult<BudgetOutsideDto>> GetBudgetOutsideAsync(Guid workspaceId, Guid userId, string? competence, CancellationToken ct)
    {
        var resolved = await ResolveAsync(workspaceId, userId, competence, null, null, ct);
        if (resolved.Error is { } error) return new(error.Access, null, error.Errors);
        var (month, today) = (resolved.Month!, resolved.Today);
        var first = new DateOnly(int.Parse(month[..4]), int.Parse(month[5..]), 1);
        var last = first.AddMonths(1).AddDays(-1);
        var pfAccounts = (await accountService.ListAsync(workspaceId, userId, includeInactive: true, ct) ?? resolved.All).Where(a => a.FinancialScope == Saldo360.Domain.Accounts.FinancialScope.PF).ToList();

        var items = new List<BudgetOutsideItemDto>();
        foreach (var account in pfAccounts)
        {
            var listed = await calendar.ListAsync(workspaceId, userId, new(first, last, account.Id, null), ct);
            foreach (var item in listed.Calendar?.Items ?? [])
            {
                if (item.Type != CategoryType.Expense || item.Source == FinancialCalendarSource.Transfer || item.Origin == FinancialTransactionOrigin.CreditCardInvoicePayment) continue;
                // Vencida com o débito já no banco: a mesma situação e data de Previsões e da Agenda (FINUX-44).
                var state = item.BankScheduledDate is not null ? "BankScheduled" : item.Status switch { FinancialCalendarStatus.Realized => "Realized", FinancialCalendarStatus.Overdue => "Overdue", _ => "Pending" };
                items.Add(new($"{item.Source}:{item.Id}:{item.OccurrenceNumber}", item.BankScheduledDate ?? item.Date, item.Description, item.Category?.Name, item.Account?.Name ?? account.Name, PlanActualCalculator.Cents(item.Amount), state));
            }
            // Débito agendado no banco que nenhuma previsão cobre: entra uma vez, como comprometido (o coberto já está na previsão que o cobre).
            // Juros e IOF estimados do cheque especial também entram como previstos: já estão no total oficial.
            if (last >= today && await calendarBalances.ReadSnapshotAsync(workspaceId, account.Id, last, today, ct) is { } read)
            {
                foreach (var pending in (read.Snapshot.PendingBank ?? []).Where(c => c.State == PendingBankCoverageState.Uncovered && c.Debit.Date >= first && c.Debit.Date <= last))
                    items.Add(new($"PendingBank:{pending.Debit.Id}", pending.Debit.Date, pending.Debit.BankDescription ?? pending.Debit.Description, null, account.Name, PlanActualCalculator.Cents(pending.Debit.Amount), "BankScheduled"));
                foreach (var charge in (read.Snapshot.ProjectedOverdraftCharges ?? []).Where(c => c.Date >= first && c.Date <= last))
                    items.Add(new($"OverdraftCharge:{account.Id}:{charge.Kind}:{charge.UsageFrom:yyyy-MM-dd}", charge.Date, charge.Description, null, account.Name, PlanActualCalculator.Cents(charge.Amount), "Pending"));
            }
        }
        var ordered = items.OrderBy(i => i.Date).ThenByDescending(i => decimal.Parse(i.Amount, System.Globalization.CultureInfo.InvariantCulture)).ThenBy(i => i.Description, StringComparer.CurrentCultureIgnoreCase).ToList();
        var realized = ordered.Where(i => i.State == "Realized").Sum(i => Dec(i.Amount));
        var committed = ordered.Where(i => i.State != "Realized").Sum(i => Dec(i.Amount));

        var reasons = new List<string>();
        var official = (await BuildBudgetControlAsync(workspaceId, userId, month, PlanActualScopes.All, null, "pf", today, new("Complete", false, null, month, null, null, NoCategories()),
            new("Unavailable", 0, 0), null, ct, pfAccounts))?.OutsideCards.Projected;
        if (official is null) reasons.Add("OfficialTotalUnavailable");
        else if (Dec(official) != realized + committed) reasons.Add("UnexplainedDifference");
        return PlanActualResult<BudgetOutsideDto>.Ok(new(reasons.Count > 0 ? "Partial" : "Complete", month, PlanActualCalculator.Cents(realized + committed), PlanActualCalculator.Cents(realized),
            PlanActualCalculator.Cents(committed), official, ordered, reasons));
    }
}
