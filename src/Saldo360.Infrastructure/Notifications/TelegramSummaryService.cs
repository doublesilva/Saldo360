using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Saldo360.Application.Notifications;
using Saldo360.Application.Workspaces;
using Saldo360.Domain.Notifications;
using Saldo360.Infrastructure.Persistence;

namespace Saldo360.Infrastructure.Notifications;

/// <summary>Cifra do identificador da conversa e resumos dos desafios: o banco nunca guarda a conversa, o link ou o código em claro.</summary>
internal sealed class TelegramSecrets(IDataProtectionProvider protection)
{
    private readonly IDataProtector protector = protection.CreateProtector("Saldo360.TelegramChat.v1");
    public string Protect(long chatId) => protector.Protect(chatId.ToString(CultureInfo.InvariantCulture));

    public long? Unprotect(string? value)
    {
        if (value is null) return null;
        try { return long.Parse(protector.Unprotect(value), CultureInfo.InvariantCulture); }
        catch (CryptographicException) { return null; }
    }

    public static string NewChallenge() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
    public static string NewCode() => RandomNumberGenerator.GetInt32(1_000_000).ToString("000000", CultureInfo.InvariantCulture);
    public static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    public static string HashCode(Guid subscriptionId, string code) => Hash($"{subscriptionId:N}:{code}");
}

internal sealed class TelegramSummaryService(Saldo360DbContext db, IFinancialWorkspaceRepository workspaces, TelegramOptions options, TimeProvider clock) : ITelegramSummaryService
{
    public static readonly TimeSpan ChallengeLifetime = TimeSpan.FromMinutes(10);

    public async Task<TelegramSummaryResult<TelegramSummaryDto>> GetAsync(Guid workspaceId, Guid userId, CancellationToken ct) =>
        await OwnsAsync(workspaceId, userId, ct) ? new(TelegramSummaryOutcome.Ok, await DescribeAsync(workspaceId, ct)) : new(TelegramSummaryOutcome.NotFound);

    public async Task<TelegramSummaryResult<TelegramLinkDto>> StartLinkAsync(Guid workspaceId, Guid userId, TelegramSummarySchedule? schedule, CancellationToken ct)
    {
        if (!await OwnsAsync(workspaceId, userId, ct)) return new(TelegramSummaryOutcome.NotFound);
        if (!options.IsReady) return new(TelegramSummaryOutcome.Unavailable);
        if (schedule is not { IsValid: true }) return new(TelegramSummaryOutcome.InvalidSchedule);
        var subscription = await FindAsync(workspaceId, ct);
        if (subscription?.Status == TelegramSummaryStatus.Active) return new(TelegramSummaryOutcome.AlreadyActive);
        var now = clock.GetUtcNow();
        var (challenge, expiresAt) = (TelegramSecrets.NewChallenge(), now + ChallengeLifetime);
        if (subscription is null) db.TelegramSummarySubscriptions.Add(TelegramSummarySubscription.Create(workspaceId, userId, schedule, TelegramSecrets.Hash(challenge), expiresAt, now));
        else subscription.StartLink(userId, schedule, TelegramSecrets.Hash(challenge), expiresAt, now);
        await db.SaveChangesAsync(ct);
        return new(TelegramSummaryOutcome.Ok, new($"https://t.me/{options.BotUsername}?start={challenge}", expiresAt));
    }

    public async Task<TelegramSummaryResult<TelegramSummaryDto>> ApproveAsync(Guid workspaceId, Guid userId, string? code, int? consentVersion, CancellationToken ct)
    {
        if (!await OwnsAsync(workspaceId, userId, ct)) return new(TelegramSummaryOutcome.NotFound);
        if (!options.IsReady) return new(TelegramSummaryOutcome.Unavailable);
        if (consentVersion != TelegramSummaryContent.Version) return new(TelegramSummaryOutcome.ConsentRequired);
        var now = clock.GetUtcNow();
        var subscription = await FindAsync(workspaceId, ct);
        if (subscription is not { Status: TelegramSummaryStatus.AwaitingApproval } || !subscription.ChallengeIsLive(now)) return new(TelegramSummaryOutcome.NotAwaitingApproval);
        var approved = subscription.Approve(TelegramSecrets.HashCode(subscription.Id, code?.Trim() ?? ""), consentVersion.Value, now);
        await db.SaveChangesAsync(ct);
        if (approved) return new(TelegramSummaryOutcome.Ok, await DescribeAsync(workspaceId, ct));
        return new(subscription.Status == TelegramSummaryStatus.Revoked ? TelegramSummaryOutcome.TooManyAttempts : TelegramSummaryOutcome.WrongCode);
    }

    public async Task<TelegramSummaryResult<TelegramSummaryDto>> RescheduleAsync(Guid workspaceId, Guid userId, TelegramSummarySchedule? schedule, CancellationToken ct)
    {
        if (!await OwnsAsync(workspaceId, userId, ct)) return new(TelegramSummaryOutcome.NotFound);
        if (schedule is not { IsValid: true }) return new(TelegramSummaryOutcome.InvalidSchedule);
        var subscription = await FindAsync(workspaceId, ct);
        if (subscription?.Status != TelegramSummaryStatus.Active) return new(TelegramSummaryOutcome.NotActive);
        subscription.Reschedule(schedule, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return new(TelegramSummaryOutcome.Ok, await DescribeAsync(workspaceId, ct));
    }

    /// <summary>Funciona mesmo com o bot desligado no servidor: cancelar nunca depende do Telegram.</summary>
    public async Task<TelegramSummaryResult<TelegramSummaryDto>> RevokeAsync(Guid workspaceId, Guid userId, CancellationToken ct)
    {
        if (!await OwnsAsync(workspaceId, userId, ct)) return new(TelegramSummaryOutcome.NotFound);
        if (await FindAsync(workspaceId, ct) is { } subscription) await RevokeAsync(db, subscription, TelegramRevocationReason.User, clock.GetUtcNow(), ct);
        return new(TelegramSummaryOutcome.Ok, await DescribeAsync(workspaceId, ct));
    }

    internal static async Task RevokeAsync(Saldo360DbContext db, TelegramSummarySubscription subscription, TelegramRevocationReason reason, DateTimeOffset now, CancellationToken ct)
    {
        subscription.Revoke(reason, now);
        foreach (var pending in await db.TelegramSummaryDeliveries.Where(d => d.SubscriptionId == subscription.Id && d.Status == TelegramDeliveryStatus.Pending).ToListAsync(ct))
            pending.Finish(TelegramDeliveryStatus.Cancelled, "Revoked", now);
        await db.SaveChangesAsync(ct);
    }

    private async Task<bool> OwnsAsync(Guid workspaceId, Guid userId, CancellationToken ct) => await workspaces.GetOwnerRoleAsync(workspaceId, userId, ct) is not null;

    private Task<TelegramSummarySubscription?> FindAsync(Guid workspaceId, CancellationToken ct) => db.TelegramSummarySubscriptions.SingleOrDefaultAsync(s => s.WorkspaceId == workspaceId, ct);

    private async Task<TelegramSummaryDto> DescribeAsync(Guid workspaceId, CancellationToken ct)
    {
        var preview = TelegramSummaryContent.Notice(options.SafeAppUrl);
        var s = await db.TelegramSummarySubscriptions.AsNoTracking().SingleOrDefaultAsync(x => x.WorkspaceId == workspaceId, ct);
        if (s is null) return new(options.IsReady, null, null, null, null, null, null, null, TelegramSummaryContent.Version, preview);
        var last = await db.TelegramSummaryDeliveries.AsNoTracking().Where(d => d.SubscriptionId == s.Id).OrderByDescending(d => d.DueAt)
            .Select(d => new TelegramLastDeliveryDto(d.DueAt, d.Status, d.Diagnostic)).FirstOrDefaultAsync(ct);
        var expired = s.Status is TelegramSummaryStatus.AwaitingChat or TelegramSummaryStatus.AwaitingApproval && !s.ChallengeIsLive(clock.GetUtcNow());
        var time = $"{s.MinuteOfDay / 60:00}:{s.MinuteOfDay % 60:00}";
        return new(options.IsReady, expired ? "Expired" : s.Status.ToString(), new(s.Frequency, s.Weekday, s.DayOfMonth, time), s.ChallengeExpiresAt, s.ConsentedAt, s.NextRunAt,
            s.RevokedReason?.ToString(), last, TelegramSummaryContent.Version, preview);
    }
}
