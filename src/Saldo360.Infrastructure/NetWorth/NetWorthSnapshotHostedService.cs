using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Saldo360.Application.NetWorth;
using Saldo360.Application.Workspaces;
using Saldo360.Domain.Workspaces;
using Saldo360.Infrastructure.Persistence;

namespace Saldo360.Infrastructure.NetWorth;

/// <summary>Foto mensal do patrimônio. Desligada por padrão (testes e desenvolvimento); a produção liga pelo compose.</summary>
public sealed class NetWorthSnapshotOptions
{
    public const string SectionName = "NetWorthSnapshot";
    public bool Enabled { get; set; }
    public int IntervalMinutes { get; set; } = 60;
}

/// <summary>
/// FINUX-66: a cada passada regrava a foto do mês corrente de cada orçamento ativo; na virada, a última do mês encerrado fica. O histórico não depende de alguém abrir a tela.
/// Só grava a própria tabela de fotos. O registro de execução leva contagens, nunca valores nem nomes.
/// </summary>
internal sealed class NetWorthSnapshotHostedService(IServiceScopeFactory scopes, NetWorthSnapshotOptions options, TimeProvider clock, ILogger<NetWorthSnapshotHostedService> logger) : BackgroundService
{
    /// <summary>Folga depois de subir: a primeira passada não disputa com o aquecimento da Visão Geral.</summary>
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled) return;
        try
        {
            await Task.Delay(StartupDelay, clock, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try { await CaptureAllAsync(stoppingToken); }
                catch (Exception exception) when (exception is not OperationCanceledException) { logger.LogWarning("Net worth snapshot pass failed ({ErrorType}).", exception.GetType().Name); }
                await Task.Delay(TimeSpan.FromMinutes(Math.Clamp(options.IntervalMinutes, 5, 24 * 60)), clock, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    internal async Task<int> CaptureAllAsync(CancellationToken ct)
    {
        List<(Guid Id, Guid Owner)> workspaces;
        await using (var scope = scopes.CreateAsyncScope())
            workspaces = (await scope.ServiceProvider.GetRequiredService<Saldo360DbContext>().FinancialWorkspaces.AsNoTracking().Where(w => w.IsActive && w.Type == FinancialWorkspaceType.Personal)
                .Select(w => new { w.Id, w.OwnerUserId }).ToListAsync(ct)).Select(w => (w.Id, w.OwnerUserId)).ToList();
        var saved = 0;
        foreach (var (id, owner) in workspaces)
        {
            // Um orçamento com problema não impede a foto dos outros.
            // A marca vem antes da leitura: se o orçamento for zerado no meio, a foto calculada antes é recusada pelo banco.
            using var write = FinancialWriteScope.Enter(id);
            await using var scope = scopes.CreateAsyncScope();
            try { if (await scope.ServiceProvider.GetRequiredService<NetWorthService>().CaptureAsync(id, owner, ct)) saved++; }
            catch (Exception exception) when (exception is not OperationCanceledException) { logger.LogWarning("Net worth snapshot failed for one workspace ({ErrorType}).", exception.GetType().Name); }
        }
        return saved;
    }
}
