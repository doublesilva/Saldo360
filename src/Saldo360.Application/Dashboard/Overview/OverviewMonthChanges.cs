using System.Globalization;
using System.Text.RegularExpressions;
using Saldo360.Application.Accounts;
using Saldo360.Application.Budgets;
using Saldo360.Application.Categories;
using Saldo360.Application.Dashboard.PlanActual;
using Saldo360.Application.Recurrences;
using Saldo360.Domain.Accounts;
using Saldo360.Domain.Common;

namespace Saldo360.Application.Dashboard.Overview;

// FINUX-65: o que mudou desde o mês passado. Compara a MESMA lista de fatos do orçamento (por categoria principal, líquida de devoluções) e as mesmas receitas realizadas da composição
// entre dois períodos equivalentes. Nenhum outro motor de despesas ou receitas. Somente leitura.

/// <summary>
/// Causa tirada dos registros. <c>Code</c>: FixedAmount (a mesma conta fixa mudou de valor), NewEntry (só neste mês), MissingEntry (só no mês anterior), EntryAmount (o mesmo lançamento, com outro valor),
/// EntryCount (mais ou menos lançamentos) ou Spread (nenhum registro explica sozinho). Valores e contagens acompanham só os códigos que os usam.
/// </summary>
public sealed record MonthChangeCauseDto(string Code, string? Description = null, string? Previous = null, string? Current = null, int? PreviousCount = null, int? CurrentCount = null);

/// <summary>Uma variação. <c>Kind</c>: Expense, Uncategorized ou Income. <c>Difference</c> = atual − anterior.</summary>
public sealed record MonthChangeDto(string Kind, Guid? CategoryId, string Name, string Previous, string Current, string Difference, MonthChangeCauseDto Cause);

/// <summary>
/// Conta fixa que só mudou de data: fica fora das variações. <c>Side</c> = o período em que ela aparece (Previous ou Current). <c>OtherDate</c> = quando a do outro mês foi paga, fora do período comparado;
/// nulo = a deste mês ainda não foi paga.
/// </summary>
public sealed record MonthDateShiftDto(string Type, string Description, string Amount, string Side, DateOnly? OtherDate);

/// <summary><c>State</c>: Complete, Partial (<c>Reasons</c>) ou Unavailable (mês futuro ou mês anterior sem registros). <c>WholeMonths</c> = os dois meses inteiros; senão, os mesmos dias.</summary>
public sealed record MonthChangesDto(string State, string Competence, string PreviousCompetence, DateOnly From, DateOnly Through, DateOnly PreviousFrom, DateOnly PreviousThrough, bool WholeMonths,
    IReadOnlyList<MonthChangeDto> Changes, IReadOnlyList<MonthDateShiftDto> DateShifts, IReadOnlyList<string> Reasons);

/// <summary>Um registro comparável: despesa (com a categoria principal) ou receita. <c>TransactionId</c> liga à baixa da conta fixa.</summary>
public sealed record MonthEntry(bool Income, Guid? CategoryId, string Name, string Description, decimal Amount, Guid? TransactionId = null);

public static partial class MonthChangesCalculator
{
    public const int Top = 3;
    /// <summary>Variação menor que isto não aparece: em reais e em relação ao valor anterior (decisão do usuário em 23/12/2026).</summary>
    public const decimal MinimumAmount = 50m, MinimumRatio = 0.10m;
    /// <summary>Um registro só é apresentado como causa se explicar pelo menos metade da diferença.</summary>
    private const decimal DominantShare = 0.5m;
    public const string IncomeName = "Receitas";
    /// <summary>O texto do banco ("Pix enviado…") não diz que é o repasse e muda de um mês para o outro.</summary>
    public const string RepasseName = "Repasse da PJ";

    public static class Reasons
    {
        public const string FutureMonth = "FutureMonth";
        public const string NoPreviousData = "NoPreviousData";
        public const string PreviousHistoryIncomplete = "PreviousHistoryIncomplete";
        public const string EstimatedCompetence = "EstimatedCompetence";
        public const string Uncategorized = "Uncategorized";
        public const string SyncBehind = "SyncBehind";
    }

    /// <summary>
    /// Os dois períodos. Mês em andamento: os mesmos dias do anterior (no último dia do mês, os dois meses inteiros). Mês encerrado: os dois meses inteiros.
    /// </summary>
    public static (DateOnly From, DateOnly Through, DateOnly PreviousFrom, DateOnly PreviousThrough, bool WholeMonths) Periods(DateOnly month, DateOnly today)
    {
        var last = month.AddMonths(1).AddDays(-1); var previous = month.AddMonths(-1); var previousLast = month.AddDays(-1);
        if (today >= last) return (month, last, previous, previousLast, true);
        var sameDay = previous.AddDays(today.Day - 1);
        return (month, today, previous, sameDay < previousLast ? sameDay : previousLast, false);
    }

    /// <summary>
    /// Contas fixas que aparecem em um só dos períodos porque a do outro mês foi paga (ou será) fora dele. Só quando a competência correspondente existe: conta nova, encerrada ou de outra frequência
    /// continua sendo uma variação de verdade, e mês fechado sem evidência de pagamento não é tratado como mudança de data.
    /// </summary>
    public static List<(FixedObligation Paid, string Side, DateOnly? OtherDate)> DateShifts(IReadOnlyList<FixedObligation> obligations, IReadOnlySet<Guid> previousIds, IReadOnlySet<Guid> currentIds)
    {
        var known = obligations.Where(o => o.RecurrenceId is not null).ToList();
        var byCompetence = known.GroupBy(o => (o.RecurrenceId!.Value, o.Competence)).ToDictionary(g => g.Key, g => g.First());
        HashSet<Guid> In(IReadOnlySet<Guid> ids) => known.Where(o => o.TransactionId is { } id && ids.Contains(id)).Select(o => o.RecurrenceId!.Value).ToHashSet();
        var inPrevious = In(previousIds); var inCurrent = In(currentIds);
        var shifts = new List<(FixedObligation, string, DateOnly?)>();
        foreach (var paid in known.Where(o => o.TransactionId is not null))
        {
            var id = paid.RecurrenceId!.Value;
            var side = previousIds.Contains(paid.TransactionId!.Value) && !inCurrent.Contains(id) ? "Previous" : currentIds.Contains(paid.TransactionId!.Value) && !inPrevious.Contains(id) ? "Current" : null;
            if (side is null || !byCompetence.TryGetValue((id, paid.Competence.AddMonths(side == "Previous" ? 1 : -1)), out var other)) continue;
            if (other.TransactionId is not null) shifts.Add((paid, side, other.ActualDate));
            else if (side == "Previous" && other.Situation == ObligationSituation.Planned) shifts.Add((paid, side, null));
        }
        return shifts;
    }

    public static (IReadOnlyList<MonthChangeDto> Changes, IReadOnlyList<MonthDateShiftDto> Shifts) Compare(IReadOnlyList<MonthEntry> previous, IReadOnlyList<MonthEntry> current,
        IReadOnlyList<FixedObligation> obligations)
    {
        static HashSet<Guid> Ids(IReadOnlyList<MonthEntry> entries) => entries.Where(e => e.TransactionId is not null).Select(e => e.TransactionId!.Value).ToHashSet();
        var shifts = DateShifts(obligations, Ids(previous), Ids(current));
        var shifted = shifts.Select(s => s.Paid.TransactionId!.Value).ToHashSet();
        var fixedByTransaction = obligations.Where(o => o.TransactionId is not null && o.RecurrenceId is not null).GroupBy(o => o.TransactionId!.Value).ToDictionary(g => g.Key, g => g.First());
        List<MonthEntry> Keep(IReadOnlyList<MonthEntry> entries) => entries.Where(e => e.TransactionId is not { } id || !shifted.Contains(id)).ToList();
        var (before, after) = (Keep(previous), Keep(current));

        var changes = before.Concat(after).Select(e => (e.Income, e.CategoryId, e.Name)).Distinct().Select(key =>
            {
                bool Same(MonthEntry e) => (e.Income, e.CategoryId, e.Name) == key;
                var old = before.Where(Same).ToList(); var now = after.Where(Same).ToList();
                return (Key: key, Old: old, Now: now, Previous: old.Sum(e => e.Amount), Current: now.Sum(e => e.Amount));
            })
            .Where(g => Math.Abs(g.Current - g.Previous) >= MinimumAmount && (g.Previous <= 0m || Math.Abs(g.Current - g.Previous) >= g.Previous * MinimumRatio))
            .OrderByDescending(g => Math.Abs(g.Current - g.Previous)).ThenBy(g => g.Key.Name, StringComparer.OrdinalIgnoreCase).ThenBy(g => g.Key.CategoryId).Take(Top)
            .Select(g => new MonthChangeDto(g.Key.Income ? "Income" : g.Key.CategoryId is null ? "Uncategorized" : "Expense", g.Key.CategoryId, g.Key.Name, Money.Format(g.Previous), Money.Format(g.Current),
                Money.Format(g.Current - g.Previous), CauseOf(g.Old, g.Now, g.Current - g.Previous, fixedByTransaction)))
            .ToList();
        var notes = shifts.OrderByDescending(s => s.Paid.ActualAmount ?? 0m).ThenBy(s => s.Paid.Description, StringComparer.OrdinalIgnoreCase)
            .Select(s => new MonthDateShiftDto(s.Paid.Type.ToString(), s.Paid.Description, Money.Format(s.Paid.ActualAmount ?? s.Paid.PlannedAmount), s.Side, s.OtherDate)).ToList();
        return (changes, notes);
    }

    private static MonthChangeCauseDto CauseOf(List<MonthEntry> old, List<MonthEntry> now, decimal difference, Dictionary<Guid, FixedObligation> fixedByTransaction)
    {
        FixedObligation? FixedOf(MonthEntry e) => e.TransactionId is { } id && fixedByTransaction.TryGetValue(id, out var o) ? o : null;
        string KeyOf(MonthEntry e) => FixedOf(e) is { } o ? $"r:{o.RecurrenceId}" : "d:" + Normalize(e.Description);
        var driver = old.Concat(now).GroupBy(KeyOf).Select(g =>
            {
                var (before, after) = (old.Where(e => KeyOf(e) == g.Key).ToList(), now.Where(e => KeyOf(e) == g.Key).ToList());
                return (Key: g.Key, Label: FixedOf(g.First())?.Description ?? (after.Count > 0 ? after : before).OrderByDescending(e => Math.Abs(e.Amount)).First().Description,
                    Before: before, After: after, Previous: before.Sum(e => e.Amount), Current: after.Sum(e => e.Amount));
            })
            .Where(d => Math.Sign(d.Current - d.Previous) == Math.Sign(difference))
            .OrderByDescending(d => Math.Abs(d.Current - d.Previous)).ThenBy(d => d.Key, StringComparer.Ordinal).First();
        if (Math.Abs(driver.Current - driver.Previous) >= Math.Abs(difference) * DominantShare)
        {
            var code = driver.Before.Count == 0 ? "NewEntry" : driver.After.Count == 0 ? "MissingEntry" : driver.Key[0] == 'r' ? "FixedAmount" : "EntryAmount";
            return new(code, driver.Label, Money.Format(driver.Previous), Money.Format(driver.Current), driver.Before.Count, driver.After.Count);
        }
        // Devolução não é uma compra a mais: conta só o que foi gasto ou recebido.
        var (oldCount, newCount) = (old.Count(e => e.Amount > 0m), now.Count(e => e.Amount > 0m));
        return Math.Sign(newCount - oldCount) == Math.Sign(difference) ? new("EntryCount", PreviousCount: oldCount, CurrentCount: newCount) : new("Spread");
    }

    /// <summary>O mesmo estabelecimento em meses diferentes: sem números (parcela, documento, data) nem diferença de espaço ou caixa.</summary>
    private static string Normalize(string description)
    {
        var text = Spaces().Replace(NotLetters().Replace(description, " "), " ").Trim().ToLowerInvariant();
        return text.Length > 0 ? text : description.Trim().ToLowerInvariant();
    }

    [GeneratedRegex(@"[^\p{L}]+")] private static partial Regex NotLetters();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
}

public sealed partial class DashboardOverviewService
{
    /// <summary>
    /// "O que mudou": até três variações entre períodos equivalentes, com a causa. Mesma validação e escopo do <c>overview</c>. O cartão continua no mês da fatura; o corte do período usa a data da compra,
    /// para uma fatura ainda aberta não ser comparada com uma completa.
    /// </summary>
    public async Task<PlanActualResult<MonthChangesDto>> GetMonthChangesAsync(Guid workspaceId, Guid userId, string? competence, string? scope, Guid? accountId, CancellationToken ct)
    {
        var resolved = await ResolveAsync(workspaceId, userId, competence, scope, accountId, ct);
        if (resolved.Error is { } error) return new(error.Access, null, error.Errors);
        var (month, selected, today) = (resolved.Month!, resolved.Selected, resolved.Today);
        var first = new DateOnly(int.Parse(month[..4], CultureInfo.InvariantCulture), int.Parse(month[5..], CultureInfo.InvariantCulture), 1);
        var period = MonthChangesCalculator.Periods(first, today);
        MonthChangesDto Result(string state, IReadOnlyList<MonthChangeDto> changes, IReadOnlyList<MonthDateShiftDto> shifts, params IReadOnlyList<string> reasons) =>
            new(state, month, $"{period.PreviousFrom:yyyy-MM}", period.From, period.Through, period.PreviousFrom, period.PreviousThrough, period.WholeMonths, changes, shifts, reasons);
        if (first > today) return PlanActualResult<MonthChangesDto>.Ok(Result("Unavailable", [], [], MonthChangesCalculator.Reasons.FutureMonth));

        var (facts, _) = await budgetFacts.ReadFactsAsync(workspaceId, period.PreviousFrom, first.AddMonths(1), ct);
        var payers = selected is null ? new Dictionary<Guid, Guid>()
            : (await cardRepository.ListAsync(workspaceId, includeArchived: true, ct)).Where(c => c.DefaultPaymentAccountId is not null).ToDictionary(c => c.Id, c => c.DefaultPaymentAccountId!.Value);
        var categories = (await categoryRepository.ListAsync(workspaceId, includeInactive: true, ct)).ToDictionary(c => c.Id);
        var realized = ExpenseDistributionCalculator.Realized(facts, payers, selected?.Id);
        List<BudgetFact> Within(DateOnly from, DateOnly monthEnd, DateOnly through) => realized.Where(f => f.Date >= from && f.Date <= monthEnd && (f.OccurredOn ?? f.Date) <= through).ToList();
        var before = Within(period.PreviousFrom, first.AddDays(-1), period.PreviousThrough);
        var after = Within(first, first.AddMonths(1).AddDays(-1), period.Through);

        var workspaceAccounts = (await accountService.ListAsync(workspaceId, userId, includeInactive: true, ct)) ?? [];
        var inScope = selected is null ? workspaceAccounts.Select(a => a.Id).ToHashSet() : [selected.Id];
        var repasseSources = selected?.FinancialScope == FinancialScope.PF
            ? workspaceAccounts.Where(a => a.FinancialScope == FinancialScope.PJ).Select(a => a.Id).ToHashSet() : [];
        async Task<List<MonthEntry>> EntriesAsync(List<BudgetFact> expenses, DateOnly from, DateOnly through)
        {
            var entries = expenses.Select(f =>
            {
                var (id, name) = ExpenseDistributionCalculator.MainOf(f.CategoryId, categories);
                return new MonthEntry(false, id, name, f.Description, f.Amount, f.Origin == BudgetFactOrigin.Transaction ? f.RecordId : null);
            }).ToList();
            foreach (var item in await RealizedItemsAsync(workspaceId, "IncomeRealized", from, through, selected, inScope, repasseSources, ct))
                entries.Add(new(true, null, MonthChangesCalculator.IncomeName, item.Kind == "PjRepasse" ? MonthChangesCalculator.RepasseName : item.Description, Num(item.Amount),
                    item.Key.StartsWith("Transaction:", StringComparison.Ordinal) ? Guid.Parse(item.Key["Transaction:".Length..]) : null));
            return entries;
        }
        var previous = await EntriesAsync(before, period.PreviousFrom, period.PreviousThrough);
        var current = await EntriesAsync(after, period.From, period.Through);
        if (previous.Count == 0) return PlanActualResult<MonthChangesDto>.Ok(Result("Unavailable", [], [], MonthChangesCalculator.Reasons.NoPreviousData));

        // A competência vizinha de uma conta fixa pode vencer fora dos dois meses (paga adiantada ou atrasada).
        var obligations = await planBasis.LoadFixedObligationsAsync(workspaceId, period.PreviousFrom.AddMonths(-1), first.AddMonths(2).AddDays(-1), today, ct);
        var (changes, shifts) = MonthChangesCalculator.Compare(previous, current, obligations);

        var reasons = new List<string>();
        var integrated = workspaceAccounts.Where(a => inScope.Contains(a.Id) && (a.IsActive || selected is not null) && a.Integration is not null).Select(a => a.Integration!).ToList();
        if (integrated.Any(i => i.ImportFrom > period.PreviousFrom)) reasons.Add(MonthChangesCalculator.Reasons.PreviousHistoryIncomplete);
        // Um dia de tolerância: a sincronização é diária e a de hoje pode ainda não ter rodado.
        if (integrated.Any(i => i.LastSyncedAt is { } synced && BusinessCalendar.Today(synced) < period.Through.AddDays(-1))) reasons.Add(MonthChangesCalculator.Reasons.SyncBehind);
        if (before.Concat(after).Any(f => !f.CompetenceReliable)) reasons.Add(MonthChangesCalculator.Reasons.EstimatedCompetence);
        if (before.Concat(after).Any(f => f.CategoryId is null && f.Amount > 0m)) reasons.Add(MonthChangesCalculator.Reasons.Uncategorized);
        return PlanActualResult<MonthChangesDto>.Ok(Result(reasons.Count > 0 ? "Partial" : "Complete", changes, shifts, reasons));
    }
}
