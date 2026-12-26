using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Saldo360.Application.Integrations;
using Saldo360.Domain.Integrations;
using Saldo360.Infrastructure.Integrations;
using Saldo360.Infrastructure.Notifications;
using Saldo360.Infrastructure.Persistence;

namespace Saldo360.Tests.Support;

/// <summary>Chave-mestra sintética em arquivo temporário.</summary>
internal sealed class IntegrationTestVault : IDisposable
{
    public string KeyFile { get; } = Path.Combine(Path.GetTempPath(), $"saldo360-{Guid.NewGuid():N}.key");

    public IntegrationTestVault() => Rotate();

    public void Rotate() => File.WriteAllText(KeyFile, Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) + "\n");

    /// <summary>Guarda uma credencial de bot como o serviço faria, sem consultar o Telegram.</summary>
    public async Task ConnectTelegramAsync(IServiceProvider services, Saldo360DbContext db, Guid userId, string token, string username)
    {
        services.GetRequiredService<IntegrationOptions>().MasterKeyFile = KeyFile;
        if (await db.IntegrationCredentials.FindAsync(TelegramIntegration.Key) is not { } stored) db.IntegrationCredentials.Add(stored = IntegrationCredential.Create(TelegramIntegration.Key));
        var (text, keyId) = services.GetRequiredService<IntegrationCipher>().Protect(TelegramIntegration.Key, new Dictionary<string, string> { [TelegramIntegration.TokenField] = token })!.Value;
        stored.Store(text, keyId, token.Split(':')[0], username, userId, DateTimeOffset.UnixEpoch);
        await db.SaveChangesAsync();
    }

    public void Dispose() => File.Delete(KeyFile);
}
