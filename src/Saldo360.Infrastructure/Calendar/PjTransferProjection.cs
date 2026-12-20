using Microsoft.EntityFrameworkCore;
using Saldo360.Application.Accounts;
using Saldo360.Application.Calendar;
using Saldo360.Application.MonthlyPlan;
using Saldo360.Domain.Accounts;
using Saldo360.Infrastructure.MonthlyPlan;
using Saldo360.Infrastructure.Persistence;

namespace Saldo360.Infrastructure.Calendar;

internal sealed record AutoTransferPlan(Guid PjAccountId, Guid PfAccountId, IReadOnlyList<ProjectedPjTransfer> Transfers, IncomeForecastView Forecast);

/// <summary>
/// PROJ-06: fonte ÚNICA do repasse PJ → PF projetado. Agenda (saldo diário e mensal), planejamento de seis meses e recuperação do limite leem o mesmo plano. O horizonte é FIXO
/// (mês atual + 5), independente do período consultado, para que a mesma data tenha o mesmo repasse em qualquer tela. Somente leitura: nenhuma transferência, lançamento ou
/// previsão é gravado, e nenhuma transferência bancária é executada.
/// </summary>
internal static class PjTransferProjection
{
    public const int HorizonMonths = 6;

    public static DateOnly Horizon(DateOnly today) => new DateOnly(today.Year, today.Month, 1).AddMonths(HorizonMonths).AddDays(-1);

    /// <summary>Dados lidos além do horizonte (um mês), para que a janela de proteção do último repasse seja a mesma em qualquer horizonte e o resultado de uma data não dependa dele.</summary>
    private static DateOnly DataThrough(DateOnly horizon) => new DateOnly(horizon.Year, horizon.Month, 1).AddMonths(2).AddDays(-1);

    public static async Task<AutoTransferPlan?> PlanAsync(Saldo360DbContext db, Guid workspaceId, DateOnly today, CancellationToken ct) =>
        await PlanAsync(db, workspaceId, today, Horizon(today), ct);

    public static async Task<AutoTransferPlan?> PlanAsync(Saldo360DbContext db, Guid workspaceId, DateOnly today, DateOnly horizon, CancellationToken ct)
    {
        horizon = horizon > Horizon(today) ? horizon : Horizon(today); // nunca abaixo do horizonte padrão; o resultado de uma data não depende dele
        var dataThrough = DataThrough(horizon);
        var forecast = await IncomeForecastLoader.LoadAsync(db, workspaceId, new DateOnly(today.Year, today.Month, 1), dataThrough, today, ct);
        if (!forecast.Effective) return null;
        var pjId = forecast.Settings!.AccountId;
        // Conta da receita PJ desativada (ex.: encerrada no banco): sem ela não há recebimento nem repasse a projetar para a PF.
        if (!await db.FinancialAccounts.AsNoTracking().AnyAsync(a => a.WorkspaceId == workspaceId && a.Id == pjId && a.IsActive, ct)) return null;
        var pfId = DefaultPfAccount.Choose(await db.FinancialAccounts.AsNoTracking().Where(a => a.WorkspaceId == workspaceId && a.IsActive && a.Scope == FinancialScope.PF)
            .Select(a => new DefaultPfAccount.Candidate(a.Id, a.Name, a.IsPrimary)).ToListAsync(ct));
        if (pfId is null || pfId == pjId) return null;

        // Saldo diário da PJ SEM o repasse projetado (já líquido de despesas pendentes, recebimentos previstos e repasses previstos).
        var snapshot = await new FinancialCalendarBalanceRepository(db).ReadWithoutAutoTransfersAsync(workspaceId, pjId, dataThrough, today, ct);
        if (snapshot is null) return null;
        var balances = FinancialCalendarBalanceService.CalculateBalances(new(today, dataThrough, pjId), today, snapshot);
        if (balances.UnavailableReason is not null) return new(pjId, pfId.Value, [], forecast);
        var closing = balances.Days.Where(d => d.ClosingBalance is not null).ToDictionary(d => d.Date, d => d.ClosingBalance!.Value);
        // Despesas da PJ por mês (realizadas e pendentes, sem transferências): entram na fórmula do repasse (recebimento − imposto − despesas do mês).
        // Tributos não entram aqui: nem o restante projetado nem os pagos/cadastrados (DAS, INSS…). O imposto é um termo próprio da fórmula, a reserva do mês (ou o pago,
        // se passou dela), então nunca é descontado duas vezes.
        var allExpensesByMonth = (snapshot.Realized ?? []).Concat(snapshot.Pending ?? [])
            .Concat((snapshot.ProjectedTax ?? []).Select(row => row with { Expense = -row.Expense })).Where(row => row.Expense != 0m)
            .GroupBy(row => new DateOnly(row.Date.Year, row.Date.Month, 1)).ToDictionary(g => g.Key, g => g.Sum(row => row.Expense));
        var expensesByMonth = allExpensesByMonth.ToDictionary(m => m.Key, m => Math.Max(0m, m.Value - forecast.TaxPaidFor(m.Key)));
        var taxByMonth = (forecast.TaxReservesByMonth?.Keys ?? []).Concat(forecast.TaxPaidByMonth?.Keys ?? []).Distinct()
            .ToDictionary(month => month, forecast.TaxChargedFor);
        // Meses cujo imposto já está na curva de saldo (pago, cadastrado ou restante projetado): a reserva não é protegida de novo.
        var currentMonth = new DateOnly(today.Year, today.Month, 1);
        var taxInBalance = taxByMonth.Keys.Where(month => month >= currentMonth).ToDictionary(month => month, IncomeForecastView.TaxDueDate);
        // Repasses PJ → PF já feitos ou cadastrados (pendentes): o automático do mesmo ciclo desconta esses valores.
        var realizedRepasse = await db.FinancialTransfers.AsNoTracking()
            .Where(t => t.WorkspaceId == workspaceId && !t.IsCancelled && t.SourceAccountId == pjId && t.DestinationAccountId == pfId && t.TransferDate >= today)
            .Select(t => new { Date = t.TransferDate, t.Amount }).ToListAsync(ct);
        var plannedRepasse = await db.FinancialPlannedTransfers.AsNoTracking()
            .Where(t => t.WorkspaceId == workspaceId && !t.IsCancelled && t.RealizedTransferId == null && t.SourceAccountId == pjId && t.DestinationAccountId == pfId
                && t.DueDate >= today && t.DueDate <= dataThrough)
            .Select(t => new { Date = t.DueDate, t.Amount }).ToListAsync(ct);
        var manualRepasse = realizedRepasse.Concat(plannedRepasse).GroupBy(t => t.Date).ToDictionary(g => g.Key, g => g.Sum(t => t.Amount));
        var transfers = PjTransferPlanner.Plan(today, horizon, closing, forecast.Occurrences, forecast.Settings.OperationalReserve, taxByMonth, forecast.Inferred,
            expensesByMonth, manualRepasse, taxInBalance);
        return new(pjId, pfId.Value, transfers, forecast);
    }
}
