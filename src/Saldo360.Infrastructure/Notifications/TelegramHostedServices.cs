using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Saldo360.Application.Notifications;

namespace Saldo360.Infrastructure.Notifications;

/// <summary>Envio periódico. Só registra contagens: nunca conversa, conteúdo, orçamento ou credencial.</summary>
internal sealed class TelegramDeliveryHostedService(TelegramSummaryRunner runner, TelegramOptions options, TimeProvider clock, ILogger<TelegramDeliveryHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.IsReady)
        {
            if (options.Enabled) logger.LogWarning("Telegram summary is enabled but the bot is not configured; nothing will be sent.");
            return;
        }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(options.DeliveryPollSeconds, 5, 3600)), clock, stoppingToken);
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
/// para um /parar recebido durante uma falha do banco não se perder.
/// </summary>
internal sealed class TelegramUpdatesHostedService(ITelegramBotClient bot, TelegramChatHandler handler, TelegramOptions options, TimeProvider clock, ILogger<TelegramUpdatesHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.IsReady) return;
        long offset = 0;
        var failures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                foreach (var update in await bot.GetUpdatesAsync(offset, stoppingToken))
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
                try { await Task.Delay(TimeSpan.FromSeconds(Math.Min(300, 5 * Math.Pow(2, Math.Min(failures, 6)))), clock, stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }
    }
}
