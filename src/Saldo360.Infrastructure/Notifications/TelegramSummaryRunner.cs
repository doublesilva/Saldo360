using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saldo360.Application.Notifications;
using Saldo360.Application.Workspaces;
using Saldo360.Domain.Notifications;
using Saldo360.Infrastructure.Persistence;

namespace Saldo360.Infrastructure.Notifications;

public sealed record TelegramDeliverySummary(int Queued, int Sent, int Retried, int NotSent, int Uncertain);

/// <summary>
/// Fila persistente do aviso: enfileira as janelas vencidas e envia. O consentimento é lido ao enfileirar e de novo ao reservar cada entrega. A reserva é gravada antes
/// da chamada: se o processo cair no meio, a entrega fica incerta em vez de repetir a mensagem.
/// </summary>
internal sealed class TelegramSummaryRunner(IServiceScopeFactory scopes, ITelegramBotClient bot, TelegramSecrets secrets, TelegramOptions options, TimeProvider clock)
{
    public static readonly TimeSpan LateTolerance = TimeSpan.FromHours(12);
    public static readonly TimeSpan SendingTimeout = TimeSpan.FromMinutes(5);
    public const int MaxAttempts = 5;

    public async Task<TelegramDeliverySummary> RunDueAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var staleBefore = now - SendingTimeout;
        int queued = 0, sent = 0, retried = 0, notSent = 0, uncertain = 0;

        foreach (var (id, workspace) in await ListAsync(db => db.TelegramSummaryDeliveries.Where(d => d.Status == TelegramDeliveryStatus.Sending && d.StartedAt < staleBefore).Select(d => new Target(d.Id, d.WorkspaceId)), ct))
            if (await ChangeAsync(id, workspace, (_, delivery) => { if (delivery.Status == TelegramDeliveryStatus.Sending) delivery.Finish(TelegramDeliveryStatus.Uncertain, "Interrupted", now); }, ct)) uncertain++;

        foreach (var (id, workspace) in await ListAsync(db => db.TelegramSummarySubscriptions.Where(s => s.Status == TelegramSummaryStatus.Active && s.NextRunAt <= now).Select(s => new Target(s.Id, s.WorkspaceId)), ct))
            if (await InScopeAsync(workspace, db => QueueAsync(db, id, now, ct))) queued++;

        foreach (var (id, workspace) in await ListAsync(db => db.TelegramSummaryDeliveries.Where(d => d.Status == TelegramDeliveryStatus.Pending && d.NextAttemptAt <= now).Select(d => new Target(d.Id, d.WorkspaceId)), ct))
        {
            ct.ThrowIfCancellationRequested();
            long? chat = null;
            if (!await InScopeAsync(workspace, async db => { chat = await ReserveAsync(db, id, now, ct); return true; })) continue; // outra instância reservou primeiro
            if (chat is null) { notSent++; continue; }
            var result = await bot.SendMessageAsync(chat.Value, TelegramSummaryContent.Notice(options.SafeAppUrl), ct);
            var status = TelegramDeliveryStatus.Pending;
            // O resultado é gravado mesmo se o servidor estiver encerrando: a mensagem já saiu.
            await ChangeAsync(id, workspace, (_, delivery) => { Record(delivery, result, clock.GetUtcNow()); status = delivery.Status; }, CancellationToken.None);
            if (result.Status == TelegramSendStatus.Blocked) await InScopeAsync(workspace, db => RevokeBlockedAsync(db, id, now));
            if (status == TelegramDeliveryStatus.Sent) sent++; else if (status == TelegramDeliveryStatus.Pending) retried++; else if (status == TelegramDeliveryStatus.Uncertain) uncertain++; else notSent++;
        }
        return new(queued, sent, retried, notSent, uncertain);
    }

    private static async Task<bool> QueueAsync(Saldo360DbContext db, Guid id, DateTimeOffset now, CancellationToken ct)
    {
        var subscription = await db.TelegramSummarySubscriptions.SingleOrDefaultAsync(s => s.Id == id, ct);
        if (subscription is not { Status: TelegramSummaryStatus.Active, NextRunAt: { } due } || due > now) return false;
        var delivery = TelegramSummaryDelivery.Queue(subscription, due, TelegramSummaryContent.Version, now);
        // Servidor parado por muito tempo: um aviso atrasado confunde mais do que ajuda.
        if (now - due > LateTolerance) delivery.Finish(TelegramDeliveryStatus.Cancelled, "WindowMissed", now);
        db.TelegramSummaryDeliveries.Add(delivery);
        subscription.Advance(now);
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Reserva a entrega e devolve a conversa; nulo quando não pode mais ser enviada (cancelada ou sem consentimento para esta versão).</summary>
    private async Task<long?> ReserveAsync(Saldo360DbContext db, Guid id, DateTimeOffset now, CancellationToken ct)
    {
        var delivery = await db.TelegramSummaryDeliveries.SingleOrDefaultAsync(d => d.Id == id, ct);
        if (delivery is not { Status: TelegramDeliveryStatus.Pending }) return null;
        var subscription = await db.TelegramSummarySubscriptions.SingleAsync(s => s.Id == delivery.SubscriptionId, ct);
        var consented = subscription.Status == TelegramSummaryStatus.Active && subscription.ConsentVersion == delivery.ContentVersion && delivery.ContentVersion == TelegramSummaryContent.Version;
        var chat = consented ? secrets.Unprotect(subscription.ProtectedChatId) : null;
        if (chat is null) delivery.Finish(TelegramDeliveryStatus.Cancelled, consented ? "ChatUnreadable" : "NoConsent", now);
        else delivery.Start(now);
        await db.SaveChangesAsync(ct);
        return chat;
    }

    private static void Record(TelegramSummaryDelivery delivery, TelegramSendResult result, DateTimeOffset now)
    {
        if (result.Status == TelegramSendStatus.Transient && delivery.Attempts < MaxAttempts)
        {
            delivery.Retry(now + (result.RetryAfter ?? TimeSpan.FromMinutes(Math.Pow(2, delivery.Attempts))), result.Code ?? "Transient");
            return;
        }
        delivery.Finish(result.Status switch
        {
            TelegramSendStatus.Sent => TelegramDeliveryStatus.Sent,
            TelegramSendStatus.Uncertain => TelegramDeliveryStatus.Uncertain,
            _ => TelegramDeliveryStatus.Failed,
        }, result.Code, now);
    }

    /// <summary>A pessoa bloqueou o bot: é um cancelamento.</summary>
    private static async Task<bool> RevokeBlockedAsync(Saldo360DbContext db, Guid deliveryId, DateTimeOffset now)
    {
        var subscription = await db.TelegramSummarySubscriptions.SingleOrDefaultAsync(s => db.TelegramSummaryDeliveries.Any(d => d.Id == deliveryId && d.SubscriptionId == s.Id));
        if (subscription is null) return false;
        await TelegramSummaryService.RevokeAsync(db, subscription, TelegramRevocationReason.ChatBlocked, now, CancellationToken.None);
        return true;
    }

    private Task<bool> ChangeAsync(Guid id, Guid workspace, Action<Saldo360DbContext, TelegramSummaryDelivery> change, CancellationToken ct) => InScopeAsync(workspace, async db =>
    {
        if (await db.TelegramSummaryDeliveries.SingleOrDefaultAsync(d => d.Id == id, ct) is not { } delivery) return false;
        change(db, delivery);
        await db.SaveChangesAsync(ct);
        return true;
    });

    internal sealed record Target(Guid Id, Guid WorkspaceId);

    private async Task<List<Target>> ListAsync(Func<Saldo360DbContext, IQueryable<Target>> query, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<Saldo360DbContext>()).Take(100).ToListAsync(ct);
    }

    /// <summary>Uma transação por item, com a trava do orçamento. Perder a disputa com outra gravação (cancelamento, reset, outra instância) devolve falso.</summary>
    private async Task<bool> InScopeAsync(Guid workspace, Func<Saldo360DbContext, Task<bool>> action)
    {
        using var write = FinancialWriteScope.Enter(workspace);
        await using var scope = scopes.CreateAsyncScope();
        try { return await action(scope.ServiceProvider.GetRequiredService<Saldo360DbContext>()); }
        catch (DbUpdateException) { return false; }
    }
}
