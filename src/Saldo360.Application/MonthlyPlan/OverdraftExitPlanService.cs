using System.Globalization;
using Saldo360.Application.Accounts;
using Saldo360.Application.Dashboard;
using Saldo360.Application.Workspaces;
using Saldo360.Domain.Accounts;
using Saldo360.Domain.Common;

namespace Saldo360.Application.MonthlyPlan;

/// <summary><c>Fit</c>: FreeSpending, Commitments ou Unfeasible (<see cref="ExitPlanFit"/>).</summary>
public sealed record OverdraftExitOptionDto(string ExitMonth, int CutMonths, string MonthlyReduction, string? InterestSaved, string Fit, bool KeepAfterExit);

/// <summary><c>State</c>: Done (dentro do combinado), Behind (usou mais que o combinado), InProgress (mês corrente, com o uso de hoje) ou Upcoming. <c>Difference</c>: quanto usou a mais ou a menos.</summary>
public sealed record OverdraftExitMonthDto(string Competence, string PlannedUsed, string? ActualUsed, string? Difference, string State);
public sealed record SavedOverdraftExitPlanDto(DateOnly SavedOn, string StartMonth, string ExitMonth, string MonthlyReduction, string? InterestSaved, string Basis, IReadOnlyList<OverdraftExitMonthDto> Months);

/// <summary>
/// <c>State</c>: Ready; NoUse (a conta não usa o limite no horizonte); LeavingSoon (sai sozinha antes de a primeira redução fazer efeito) ou Unavailable (falta saldo projetado).
/// <c>Basis</c>: Targets (reduz do ritmo até as metas) ou Known (reduz do que já é conhecido). <c>NaturalExit</c>: saída sem reduzir nada; nulo = fora do horizonte.
/// </summary>
public sealed record OverdraftExitPlanDto(Guid AccountId, string AccountName, string State, string Basis, string StartMonth, string? NaturalExit, int HorizonMonths, bool ChargesIncluded,
    IReadOnlyList<string> MonthsWithoutTargets, IReadOnlyList<OverdraftExitOptionDto> Options, SavedOverdraftExitPlanDto? Saved);

public sealed record OverdraftExitPlanInput(Guid AccountId, string? ExitMonth, string? MonthlyReduction);

public interface IOverdraftExitPlanRepository
{
    Task<OverdraftExitPlan?> ActiveAsync(Guid workspaceId, Guid accountId, CancellationToken ct);
    /// <summary>Encerra o plano ativo da conta, se houver, e grava o novo, numa só transação.</summary>
    Task ReplaceAsync(OverdraftExitPlan plan, CancellationToken ct);
    Task<int> EndAsync(Guid workspaceId, Guid accountId, DateTimeOffset now, CancellationToken ct);
}

public sealed class OverdraftExitPlanService(IFinancialWorkspaceRepository workspaces, FinancialAccountService accounts, MonthlyPlanService plans, IOverdraftExitPlanRepository repository, TimeProvider time)
{
    private sealed record Calculation(string State, DateOnly Start, DateOnly? NaturalExit, OverdraftSpendingPath Path, OverdraftExitPlanner? Planner, IReadOnlyList<ExitPlanOption> Options);

    /// <param name="requestedAccountId">Nula = a conta PF principal, a das metas.</param>
    public async Task<MonthlyPlanResult<OverdraftExitPlanDto>> GetAsync(Guid workspaceId, Guid userId, Guid? requestedAccountId, CancellationToken ct)
    {
        if ((requestedAccountId ?? await plans.DefaultPfAccountIdAsync(workspaceId, ct)) is not { } accountId) return MonthlyPlanResult<OverdraftExitPlanDto>.NotFound;
        if (await accounts.GetAsync(workspaceId, accountId, userId, ct) is not { } account || await CalculateAsync(workspaceId, userId, accountId, ct) is not { } calculation)
            return MonthlyPlanResult<OverdraftExitPlanDto>.NotFound;
        var saved = await repository.ActiveAsync(workspaceId, accountId, ct);
        var options = calculation.Options.Select(o => new OverdraftExitOptionDto(OverdraftOutlook.Key(o.ExitMonth), o.CutMonths, Money.Format(o.MonthlyReduction),
            o.InterestSaved is { } interest ? Money.Format(interest) : null, o.Fit.ToString(), o.KeepAfterExit)).ToList();
        return MonthlyPlanResult<OverdraftExitPlanDto>.Ok(new(accountId, account.Name, calculation.State, calculation.Path.Basis, OverdraftOutlook.Key(calculation.Start),
            calculation.NaturalExit is { } exit ? OverdraftOutlook.Key(exit) : null, OverdraftOutlook.HorizonMonths, calculation.Path.Terms is not null,
            calculation.Path.MonthsWithoutTargets, options, saved is null ? null : await FollowAsync(workspaceId, userId, saved, ct)));
    }

    /// <summary>Recalcula antes de gravar: o plano salvo é sempre o da projeção atual, nunca um valor vindo da tela.</summary>
    public async Task<MonthlyPlanResult<OverdraftExitPlanDto>> SaveAsync(Guid workspaceId, Guid userId, OverdraftExitPlanInput input, CancellationToken ct)
    {
        if (await CalculateAsync(workspaceId, userId, input.AccountId, ct) is not { } calculation) return MonthlyPlanResult<OverdraftExitPlanDto>.NotFound;
        if (calculation.Options.FirstOrDefault(o => OverdraftOutlook.Key(o.ExitMonth) == input.ExitMonth) is not { } option)
            return MonthlyPlanResult<OverdraftExitPlanDto>.Invalid("exitMonth", "Escolha um dos meses de saída calculados.");
        if (option.Fit == ExitPlanFit.Unfeasible) return MonthlyPlanResult<OverdraftExitPlanDto>.Invalid("exitMonth", "Este prazo é inviável: a redução passa de todo o gasto previsto do mês.");
        if (Money.Format(option.MonthlyReduction) != input.MonthlyReduction)
            return MonthlyPlanResult<OverdraftExitPlanDto>.Conflict("A projeção mudou desde que a tela foi aberta. Confira o novo valor antes de salvar.");
        await repository.ReplaceAsync(OverdraftExitPlan.Create(workspaceId, input.AccountId, calculation.Start, option.ExitMonth, option.MonthlyReduction, option.InterestSaved, calculation.Path.Basis,
            calculation.Planner!.Closings(option.ExitMonth, option.MonthlyReduction), time.GetUtcNow()), ct);
        return await GetAsync(workspaceId, userId, input.AccountId, ct);
    }

    public async Task<MonthlyPlanResult<OverdraftExitPlanDto>> EndAsync(Guid workspaceId, Guid userId, Guid accountId, CancellationToken ct)
    {
        if (await workspaces.GetOwnerRoleAsync(workspaceId, userId, ct) is null) return MonthlyPlanResult<OverdraftExitPlanDto>.NotFound;
        await repository.EndAsync(workspaceId, accountId, time.GetUtcNow(), ct);
        return await GetAsync(workspaceId, userId, accountId, ct);
    }

    private async Task<Calculation?> CalculateAsync(Guid workspaceId, Guid userId, Guid accountId, CancellationToken ct)
    {
        if ((await plans.OverdraftSpendingPathAsync(workspaceId, userId, accountId, ct)).Value is not { } path) return null;
        var today = BusinessCalendar.Today(time.GetUtcNow());
        var start = new DateOnly(today.Year, today.Month, 1).AddMonths(1); // o mês corrente já está em parte gasto
        if (path.Days.Any(d => d.Balance is null)) return new("Unavailable", start, null, path, null, []);
        if (OverdraftOutlook.Scenario(OverdraftOutlook.Minimums(path.Days, today)) is not { } scenario) return new("NoUse", start, null, path, null, []);
        DateOnly? natural = scenario.ExitMonth is { } key ? DateOnly.ParseExact(key + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
        var planner = new OverdraftExitPlanner(path.Days, path.Terms, path.KnownCharges, today, start);
        var options = planner.Options(natural, path.Spending);
        return new(options.Count == 0 ? "LeavingSoon" : "Ready", start, natural, path, planner, options);
    }

    private async Task<SavedOverdraftExitPlanDto> FollowAsync(Guid workspaceId, Guid userId, OverdraftExitPlan plan, CancellationToken ct)
    {
        var today = BusinessCalendar.Today(time.GetUtcNow());
        var months = new List<OverdraftExitMonthDto>();
        for (var i = 0; i < plan.PlannedClosings.Length; i++)
        {
            var month = plan.StartMonth.AddMonths(i); var last = month.AddMonths(1).AddDays(-1);
            var planned = OverdraftUse.Used(plan.PlannedClosings[i]);
            decimal? actual = month > today ? null
                : (await accounts.GetBalanceAsync(workspaceId, plan.AccountId, userId, last < today ? last : today, ct)).Balance?.Balance is { } balance ? OverdraftUse.Used(balance) : null;
            // Só o mês encerrado é cobrado: durante o mês o saldo ainda vai mudar.
            var state = month > today ? "Upcoming" : last >= today ? "InProgress" : actual is null ? "Unavailable" : actual <= planned ? "Done" : "Behind";
            months.Add(new(OverdraftOutlook.Key(month), Money.Format(planned), actual is { } used ? Money.Format(used) : null,
                state is "Done" or "Behind" ? Money.Format(Math.Abs(actual!.Value - planned)) : null, state));
        }
        return new(BusinessCalendar.Today(plan.CreatedAt), OverdraftOutlook.Key(plan.StartMonth), OverdraftOutlook.Key(plan.ExitMonth), Money.Format(plan.MonthlyReduction),
            plan.InterestSaved is { } interest ? Money.Format(interest) : null, plan.Basis, months);
    }
}
