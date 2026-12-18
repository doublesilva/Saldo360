using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Saldo360.Application.Dashboard.Overview;
using Saldo360.Application.Dashboard.PlanActual;
using Saldo360.Application.MonthlyPlan;
using Saldo360.Domain.Common;
using Saldo360.Domain.Workspaces;
using Saldo360.Infrastructure.Persistence;

namespace Saldo360.Infrastructure.Dashboard;

/// <summary>Aquecimento da Visão Geral na inicialização. Desligado por padrão (testes e desenvolvimento); a produção liga pelo compose.</summary>
public sealed class OverviewWarmupOptions
{
    public const string SectionName = "OverviewWarmup";
    public bool Enabled { get; set; }
}

/// <summary>
/// FINUX-38: num processo novo, a primeira Visão Geral paga a compilação do código e a montagem de todas as consultas. Aqui o próprio servidor faz essas leituras uma
/// vez, depois de já estar no ar: não atrasa a publicação nem o <c>/health/ready</c>, só lê e descarta o resultado. Um orçamento basta, porque o que se aproveita é o
/// preparo, não os dados; usa o de mais lançamentos porque um orçamento vazio não passa por boa parte dos cálculos. Uma falha vira só um aviso, sem dados financeiros.
/// </summary>
internal sealed class OverviewWarmupHostedService(
    IServiceScopeFactory scopes, OverviewWarmupOptions options, IHostApplicationLifetime lifetime, TimeProvider clock, ILogger<OverviewWarmupHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled) return;
        try
        {
            await ApplicationStartedAsync(stoppingToken);
            var watch = Stopwatch.StartNew();
            if (await FindWorkspaceAsync(stoppingToken) is not { } target)
            {
                logger.LogInformation("Overview warm-up skipped: there is no active workspace.");
                return;
            }

            var today = BusinessCalendar.Today(clock.GetUtcNow());
            var month = $"{today.Year:0000}-{today.Month:00}";
            // Um escopo por leitura, como em duas requisições da tela.
            var overview = await ReadAsync<DashboardOverviewService, PlanActualAccess>(async service =>
                (await service.GetAsync(target.Id, target.OwnerUserId, month, PlanActualScopes.Primary, null, stoppingToken)).Access);
            var sixMonths = await ReadAsync<MonthlyPlanService, MonthlyPlanAccess>(async service =>
                (await service.SixMonthsAsync(target.Id, target.OwnerUserId, month, PlanActualScopes.Primary, null, stoppingToken)).Access);
            logger.LogInformation("Overview warm-up finished in {ElapsedMs} ms (overview: {Overview}, six months: {SixMonths}).", watch.ElapsedMilliseconds, overview, sixMonths);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception exception) { logger.LogWarning("Overview warm-up failed ({ErrorType}); the first opening will be slower.", exception.GetType().Name); }
    }

    private async Task ApplicationStartedAsync(CancellationToken ct)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var registration = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        await started.Task.WaitAsync(ct);
    }

    internal sealed record Target(Guid Id, Guid OwnerUserId);

    internal async Task<Target?> FindWorkspaceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<Saldo360DbContext>();
        return await db.Set<FinancialWorkspace>().AsNoTracking()
            .Where(w => w.IsActive && w.Type == FinancialWorkspaceType.Personal)
            .OrderByDescending(w => db.FinancialTransactions.Count(t => t.WorkspaceId == w.Id)).ThenBy(w => w.Id)
            .Select(w => new Target(w.Id, w.OwnerUserId))
            .FirstOrDefaultAsync(ct);
    }

    private async Task<TResult> ReadAsync<TService, TResult>(Func<TService, Task<TResult>> read) where TService : notnull
    {
        await using var scope = scopes.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<TService>());
    }
}
