using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saldo360.Application.Integrations;
using Saldo360.Application.Notifications;
using Saldo360.Application.Workspaces;
using Saldo360.Domain.Notifications;
using Saldo360.Infrastructure.Persistence;

namespace Saldo360.Infrastructure.Notifications;

/// <summary>Bot em uso, lido do cofre. Nulo com a chave geral desligada, sem credencial ou com uma credencial que não abre.</summary>
internal sealed class TelegramConnection(IIntegrationCredentials credentials, TelegramOptions options)
{
    public async Task<TelegramBot?> GetAsync(CancellationToken ct) =>
        options.Enabled && await credentials.GetAsync(TelegramIntegration.Key, ct) is { } account && account.Values.TryGetValue(TelegramIntegration.TokenField, out var token)
            ? new(account.AccountId, account.AccountLabel, token) : null;
}

/// <summary>Telegram como integração: um bot para toda a instalação. Cada pessoa ainda vincula a própria conversa e consente.</summary>
internal sealed class TelegramIntegration(ITelegramBotClient client, IServiceScopeFactory scopes, TimeProvider clock) : IIntegrationProvider
{
    public const string Key = "telegram";
    public const string TokenField = "botToken";

    public IntegrationDescriptor Descriptor { get; } = new(Key, "Telegram", "Um bot envia o aviso do resumo a quem vincular a própria conversa.",
        [new(TokenField, "Credencial do bot", "Crie um bot com o @BotFather, só para o Saldo360, e cole aqui a credencial que ele mostrar.", Secret: true)]);

    public async Task<IntegrationCheck> CheckAsync(IReadOnlyDictionary<string, string> values, CancellationToken ct)
    {
        var identity = await client.IdentifyAsync(values.GetValueOrDefault(TokenField) ?? "", ct);
        return identity.Status switch
        {
            TelegramIdentityStatus.Known => new(IntegrationCheckStatus.Valid, identity.Id, identity.Username),
            TelegramIdentityStatus.Refused => new(IntegrationCheckStatus.Refused, Field: TokenField, Message: "O Telegram não reconheceu essa credencial. Copie-a de novo no @BotFather."),
            _ => new(IntegrationCheckStatus.Unreachable),
        };
    }

    /// <summary>Uma conversa aberta com o bot anterior não autoriza o novo: cada vínculo é cancelado e a pessoa precisa vincular de novo.</summary>
    public async Task AccountChangedAsync(CancellationToken ct)
    {
        List<Guid> workspaces;
        await using (var scope = scopes.CreateAsyncScope())
            workspaces = await scope.ServiceProvider.GetRequiredService<Saldo360DbContext>().TelegramSummarySubscriptions.AsNoTracking()
                .Where(s => s.Status != TelegramSummaryStatus.Revoked).Select(s => s.WorkspaceId).ToListAsync(ct);
        foreach (var workspace in workspaces)
        {
            using var write = FinancialWriteScope.Enter(workspace);
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<Saldo360DbContext>();
            if (await db.TelegramSummarySubscriptions.SingleOrDefaultAsync(s => s.WorkspaceId == workspace, ct) is { } subscription)
                await TelegramSummaryService.RevokeAsync(db, subscription, TelegramRevocationReason.BotChanged, clock.GetUtcNow(), ct);
        }
    }
}
