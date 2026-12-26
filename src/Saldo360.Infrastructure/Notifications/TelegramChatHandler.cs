using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saldo360.Application.Notifications;
using Saldo360.Application.Workspaces;
using Saldo360.Domain.Notifications;
using Saldo360.Infrastructure.Persistence;

namespace Saldo360.Infrastructure.Notifications;

/// <summary>Mensagens recebidas pelo bot: abrir o link de vínculo e cancelar com /parar. Grupos, canais e qualquer outro texto são ignorados, sem resposta.</summary>
internal sealed class TelegramChatHandler(IServiceScopeFactory scopes, ITelegramBotClient bot, TelegramSecrets secrets, TimeProvider clock)
{
    public async Task HandleAsync(TelegramUpdate update, CancellationToken ct)
    {
        if (!update.IsPrivate || update.Text?.Trim() is not { Length: > 0 } text) return;
        var parts = text.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        switch (parts[0].ToLowerInvariant())
        {
            case "/start" when parts.Length == 2: await LinkAsync(update.ChatId, parts[1], ct); break;
            case "/parar" or "/stop": await StopAsync(update.ChatId, ct); break;
        }
    }

    private async Task LinkAsync(long chatId, string challenge, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var hash = TelegramSecrets.Hash(challenge);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<Saldo360DbContext>();
        var workspace = await db.TelegramSummarySubscriptions.Where(s => s.ChallengeHash == hash).Select(s => (Guid?)s.WorkspaceId).SingleOrDefaultAsync(ct);
        var code = TelegramSecrets.NewCode();
        var linked = false;
        if (workspace is { } id)
        {
            using var write = FinancialWriteScope.Enter(id);
            var subscription = await db.TelegramSummarySubscriptions.SingleOrDefaultAsync(s => s.WorkspaceId == id && s.ChallengeHash == hash, ct);
            if (subscription?.ChallengeIsLive(now) == true)
            {
                subscription.AttachChat(secrets.Protect(chatId), TelegramSecrets.HashCode(subscription.Id, code), now + TelegramSummaryService.ChallengeLifetime, now);
                await db.SaveChangesAsync(ct);
                linked = true;
            }
        }
        await bot.SendMessageAsync(chatId, linked ? TelegramSummaryContent.Code(code) : TelegramSummaryContent.InvalidLink, [], ct);
    }

    private async Task StopAsync(long chatId, CancellationToken ct)
    {
        List<TelegramSummaryRunner.Target> targets;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var linked = await scope.ServiceProvider.GetRequiredService<Saldo360DbContext>().TelegramSummarySubscriptions.AsNoTracking().Where(s => s.ProtectedChatId != null)
                .Select(s => new { s.Id, s.WorkspaceId, s.ProtectedChatId }).ToListAsync(ct);
            targets = [.. linked.Where(s => secrets.Unprotect(s.ProtectedChatId) == chatId).Select(s => new TelegramSummaryRunner.Target(s.Id, s.WorkspaceId))];
        }
        foreach (var target in targets)
        {
            using var write = FinancialWriteScope.Enter(target.WorkspaceId);
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<Saldo360DbContext>();
            if (await db.TelegramSummarySubscriptions.SingleOrDefaultAsync(s => s.Id == target.Id, ct) is { } subscription)
                await TelegramSummaryService.RevokeAsync(db, subscription, TelegramRevocationReason.Chat, clock.GetUtcNow(), ct);
        }
        if (targets.Count > 0) await bot.SendMessageAsync(chatId, TelegramSummaryContent.Stopped, [], ct);
    }
}
