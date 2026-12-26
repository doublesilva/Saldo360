using Microsoft.Extensions.Logging.Abstractions;
using Saldo360.Application.Integrations;
using Saldo360.Application.Notifications;
using Saldo360.Infrastructure.Integrations;
using Saldo360.Infrastructure.Notifications;
using Saldo360.Tests.Support;

namespace Saldo360.Tests.Infrastructure;

[Trait("Category", "CORE")]
[Trait("Area", "Security")]
[Trait("Profile", "FAST")]
public sealed class IntegrationCipherTests : IDisposable
{
    private readonly IntegrationTestVault _vault = new();
    private static readonly Dictionary<string, string> Values = new() { ["token"] = "segredo" };
    public void Dispose() => _vault.Dispose();

    [Fact]
    public void OnlyTheSameKeyAndProviderOpenAValue_AndTamperingIsNoticed()
    {
        var cipher = new IntegrationCipher(new() { MasterKeyFile = _vault.KeyFile });
        var (text, keyId) = cipher.Protect("telegram", Values)!.Value;
        Assert.Equal("segredo", cipher.Unprotect("telegram", text, keyId)!["token"]);
        Assert.NotEqual(text, cipher.Protect("telegram", Values)!.Value.Text); // o mesmo valor nunca se repete no banco
        Assert.Null(cipher.Unprotect("outra", text, keyId));
        var raw = Convert.FromBase64String(text[3..]);
        raw[^1] ^= 1;
        Assert.Null(cipher.Unprotect("telegram", "v1." + Convert.ToBase64String(raw), keyId));
        foreach (var broken in new[] { "", "v1.", "v1.%%", "v2." + text[3..] }) Assert.Null(cipher.Unprotect("telegram", broken, keyId));
        _vault.Rotate();
        Assert.Null(cipher.Unprotect("telegram", text, keyId));
        Assert.NotEqual(keyId, cipher.CurrentKeyId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("não é base64")]
    [InlineData("Y3VydGE=")]
    public void AnInvalidKeyFile_KeepsTheVaultClosed(string content)
    {
        File.WriteAllText(_vault.KeyFile, content);
        var cipher = new IntegrationCipher(new() { MasterKeyFile = _vault.KeyFile });
        Assert.Null(cipher.CurrentKeyId);
        Assert.Null(cipher.Protect("telegram", Values));
    }

    /// <summary>Sem reiniciar: o serviço espera a credencial, recomeça a posição ao trocar de bot e para quando ela é removida.</summary>
    [Fact]
    public async Task TheReceivingLoop_FollowsTheCredentialWithoutARestart()
    {
        var credentials = new Credentials();
        var bot = new Bot();
        var options = new TelegramOptions { Enabled = true };
        var connection = new TelegramConnection(credentials, options);
        var service = new TelegramUpdatesHostedService(bot, connection, new TelegramChatHandler(null!, bot, null!, TimeProvider.System), options, new Instant(), NullLogger<TelegramUpdatesHostedService>.Instance);
        await service.StartAsync(default);
        try
        {
            await Task.Delay(50);
            Assert.Empty(bot.Asked);
            credentials.Current = Account("1", "1:a");
            await bot.WaitAsync(("1:a", 8));
            credentials.Current = Account("1", "1:b"); // mesma conta, credencial nova: a posição continua
            await bot.WaitAsync(("1:b", 8));
            credentials.Current = Account("2", "2:a");
            await bot.WaitAsync(("2:a", 0));
            credentials.Current = null;
            await Task.Delay(50);
            var asked = bot.Asked.Count;
            await Task.Delay(50);
            Assert.Equal(asked, bot.Asked.Count);
            Assert.DoesNotContain(("1:b", 0L), bot.Asked);
        }
        finally { await service.StopAsync(default); }
    }

    private static IntegrationAccount Account(string id, string token) => new(id, "bot_teste", new Dictionary<string, string> { [TelegramIntegration.TokenField] = token });

    private sealed class Credentials : IIntegrationCredentials
    {
        public volatile IntegrationAccount? Current;
        public Task<IntegrationAccount?> GetAsync(string provider, CancellationToken ct) => Task.FromResult(Current);
    }

    private sealed class Bot : ITelegramBotClient
    {
        public System.Collections.Concurrent.ConcurrentQueue<(string Token, long Offset)> Asked { get; } = new();
        public async Task WaitAsync((string, long) expected)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!Asked.Contains(expected)) await Task.Delay(5, limit.Token);
        }
        public Task<TelegramIdentity> IdentifyAsync(string token, CancellationToken ct) => throw new NotSupportedException();
        public Task<TelegramSendResult> SendMessageAsync(long chatId, string text, IReadOnlyList<TelegramButton> buttons, CancellationToken ct) => throw new NotSupportedException();
        public async Task<IReadOnlyList<TelegramUpdate>> GetUpdatesAsync(TelegramBot bot, long offset, CancellationToken ct)
        {
            Asked.Enqueue((bot.Token, offset));
            await Task.Delay(2, ct);
            return offset == 0 ? [new(7, 1, false, null)] : [];
        }
    }

    /// <summary>Encurta as esperas do serviço.</summary>
    private sealed class Instant : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            System.CreateTimer(callback, state, dueTime > TimeSpan.Zero ? TimeSpan.FromMilliseconds(2) : dueTime, period);
    }
}
