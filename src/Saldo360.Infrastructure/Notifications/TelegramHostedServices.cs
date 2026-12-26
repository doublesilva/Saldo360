using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Saldo360.Application.Notifications;

namespace Saldo360.Infrastructure.Notifications;

/// <summary>Envio periódico. Só registra contagens: nunca conversa, conteúdo, orçamento ou credencial.</summary>
internal sealed class TelegramDeliveryHostedService(
    TelegramSummaryRunner runner, TelegramConnection connection, TelegramOptions options, TelegramDeliverySignal signal, ILogger<TelegramDeliveryHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await signal.WaitAsync(TimeSpan.FromSeconds(Math.Clamp(options.DeliveryPollSeconds, 5, 3600)), stoppingToken);
                if (await connection.GetAsync(stoppingToken) is null) continue;
                var summary = await runner.RunDueAsync(stoppingToken);
                if (summary != new TelegramDeliverySummary(0, 0, 0, 0, 0))
                    logger.LogInformation("Telegram summary: {Queued} queued, {Sent} sent, {Retried} to retry, {NotSent} not sent, {Uncertain} uncertain.",
                        summary.Queued, summary.Sent, summary.Retried, summary.NotSent, summary.Uncertain);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception) { logger.LogWarning("Telegram summary pass failed ({ErrorType}).", exception.GetType().Name); }
        }
    }
}

/// <summary>
/// Recebimento por consulta longa: o servidor chama o Telegram, então nenhum endereço do Saldo360 fica exposto. A posição só avança depois de a mensagem ser tratada,
/// para um /parar recebido durante uma falha do banco não se perder. A credencial é relida a cada volta: trocar ou remover vale sem reiniciar.
/// </summary>
internal sealed class TelegramUpdatesHostedService(
    ITelegramBotClient client, TelegramConnection connection, TelegramChatHandler handler, TelegramOptions options, TimeProvider clock, ILogger<TelegramUpdatesHostedService> logger) : BackgroundService
{
    public static readonly TimeSpan CredentialCheckInterval = TimeSpan.FromSeconds(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled) return;
        TelegramBot? bot = null;
        long offset = 0;
        var failures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var current = await connection.GetAsync(stoppingToken);
                // A posição é de cada bot: a de um esconderia as mensagens do outro.
                if (current?.Id != bot?.Id) offset = 0;
                if (current?.Token != bot?.Token) failures = 0;
                bot = current;
                if (bot is null) { await Task.Delay(CredentialCheckInterval, clock, stoppingToken); continue; }
                foreach (var update in await client.GetUpdatesAsync(bot, offset, stoppingToken))
                {
                    await handler.HandleAsync(update, stoppingToken);
                    offset = update.UpdateId + 1;
                }
                failures = 0;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception)
            {
                if (failures++ == 0) logger.LogWarning("Telegram updates failed ({Reason}).", exception is TelegramUnavailableException known ? known.Code : exception.GetType().Name);
                try { await WaitAsync(TimeSpan.FromSeconds(Math.Min(300, 5 * Math.Pow(2, Math.Min(failures, 6)))), bot, stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    /// <summary>Espera depois de uma falha, interrompida quando o administrador troca ou remove a credencial.</summary>
    private async Task WaitAsync(TimeSpan total, TelegramBot? failed, CancellationToken ct)
    {
        for (var left = total; left > TimeSpan.Zero; left -= CredentialCheckInterval)
        {
            await Task.Delay(left < CredentialCheckInterval ? left : CredentialCheckInterval, clock, ct);
            try { if ((await connection.GetAsync(ct))?.Token != failed?.Token) return; }
            catch (Exception) when (!ct.IsCancellationRequested) { } // banco fora do ar: segue esperando
        }
    }
}
