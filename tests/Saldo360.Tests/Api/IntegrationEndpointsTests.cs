using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saldo360.Application.Integrations;
using Saldo360.Application.Notifications;
using Saldo360.Domain.Notifications;
using Saldo360.Infrastructure.Notifications;
using Saldo360.Tests.Support;

namespace Saldo360.Tests.Api;

/// <summary>Credenciais de terceiros: só o administrador vê e troca, o segredo nunca volta nem fica em claro, e uma credencial errada não substitui a que funciona.</summary>
[Collection(PostgresSecondaryCollection.Name)]
[Trait("Category", "CORE")]
[Trait("Area", "Security")]
[Trait("Dependency", "PostgreSQL")]
public sealed class IntegrationEndpointsTests(PostgresFixture postgres) : PostgresApiTestBase(postgres, new DateOnly(2026, 12, 26)), IDisposable
{
    private const string TokenA = "111111:segredo-do-primeiro-bot", TokenB = "222222:segredo-do-segundo-bot", TokenA2 = "111111:segredo-novo-do-primeiro-bot";
    private const string Credential = "/api/integrations/telegram/credential";
    private readonly IntegrationTestVault _vault = new();
    private readonly FakeTelegram _telegram = new() { Bots = { [TokenA] = "primeiro_bot", [TokenB] = "segundo_bot", [TokenA2] = "primeiro_bot" } };

    public void Dispose() { _vault.Dispose(); _telegram.Dispose(); }

    private T Get<T>() where T : notnull => Factory.Services.GetRequiredService<T>();

    private async Task<(string Session, Guid Workspace, Guid User)> AdministratorAsync(string subject)
    {
        var session = await SignInAsync(subject);
        var workspace = await CreateWorkspaceAsync(session);
        (Get<IntegrationOptions>().MasterKeyFile, Get<IntegrationOptions>().Administrators) = (_vault.KeyFile, $"nao-e-guid, {workspace.OwnerUserId}");
        (Get<TelegramOptions>().Enabled, Get<TelegramOptions>().BaseUrl) = (true, _telegram.Url);
        return (session, workspace.Id, workspace.OwnerUserId);
    }

    private Task<HttpResponseMessage> SaveAsync(string session, string token) => SendWithCsrfAsync(HttpMethod.Put, Credential, session, new { values = new { botToken = token } });
    private async Task<JsonElement> ItemAsync(string session) =>
        Assert.Single((await ReadAsync<JsonElement>(await SendAsync(HttpMethod.Get, "/api/integrations", session))).GetProperty("items").EnumerateArray());
    private static async Task<string?> CodeAsync(HttpResponseMessage response) => (await ReadAsync<JsonElement>(response)).GetProperty("code").GetString();

    [Fact]
    public async Task OnlyTheAdministrator_ReachesTheCredentials_AndTheRestLooksMissing()
    {
        var (admin, _, _) = await AdministratorAsync("int-admin");
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(admin, TokenA)).StatusCode);
        var other = await SignInAsync("int-outra");
        await CreateWorkspaceAsync(other); // dono de um orçamento não é administrador da instalação
        async Task<bool> AccessAsync(string session) => (await ReadAsync<JsonElement>(await SendAsync(HttpMethod.Get, "/api/integrations/access", session))).GetProperty("administrator").GetBoolean();
        Assert.True(await AccessAsync(admin));
        Assert.False(await AccessAsync(other));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client.GetAsync("/api/integrations/access")).StatusCode);
        var calls = _telegram.Calls;
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, "/api/integrations", other)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SaveAsync(other, TokenB)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithCsrfAsync(HttpMethod.Post, "/api/integrations/telegram/test", other)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithCsrfAsync(HttpMethod.Delete, Credential, other)).StatusCode);
        Assert.Equal(calls, _telegram.Calls);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client.GetAsync("/api/integrations")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendJsonAsync(HttpMethod.Put, Credential, admin, null, new { values = new { botToken = TokenB } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendJsonAsync(HttpMethod.Post, "/api/integrations/telegram/test", admin, null, null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendJsonAsync(HttpMethod.Delete, Credential, admin, null, null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithCsrfAsync(HttpMethod.Put, "/api/integrations/desconhecida/credential", admin, new { values = new { } })).StatusCode);
        Assert.Equal("primeiro_bot", (await ItemAsync(admin)).GetProperty("accountLabel").GetString());

        Get<IntegrationOptions>().Administrators = ""; // sem administrador indicado, ninguém entra
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, "/api/integrations", admin)).StatusCode);
        Assert.False(await AccessAsync(admin));
    }

    [Fact]
    public async Task TheSecret_IsNeverReturnedLoggedOrStoredInTheClear()
    {
        var (admin, _, _) = await AdministratorAsync("int-segredo");
        Assert.Equal("NotConfigured", (await ItemAsync(admin)).GetProperty("state").GetString());
        var saved = await SaveAsync(admin, $"  {TokenA}\n");
        var list = await SendAsync(HttpMethod.Get, "/api/integrations", admin);
        Assert.True(list.Headers.CacheControl!.NoStore);
        Assert.Equal("Configured", (await ItemAsync(admin)).GetProperty("state").GetString());
        var refused = await SaveAsync(admin, "333333:segredo-que-ninguem-conhece");
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(HttpMethod.Post, "/api/integrations/telegram/test", admin)).StatusCode);
        foreach (var body in new[] { await saved.Content.ReadAsStringAsync(), await list.Content.ReadAsStringAsync(), await refused.Content.ReadAsStringAsync() })
            Assert.DoesNotContain("segredo", body);

        await using var db = Db();
        var stored = await db.IntegrationCredentials.AsNoTracking().SingleAsync();
        Assert.DoesNotContain("segredo", stored.ProtectedValues);
        Assert.Equal(TokenA, (await Get<TelegramConnection>().GetAsync(default))!.Token);
        Assert.DoesNotContain("segredo", (await Get<TelegramConnection>().GetAsync(default))!.ToString());
        Assert.DoesNotContain(Factory.Logs.Entries, entry => entry.Contains("segredo", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ACredentialThatWasNotConfirmed_NeverReplacesTheOneInUse()
    {
        var (admin, _, _) = await AdministratorAsync("int-recusa");
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(admin, TokenA)).StatusCode);
        foreach (var wrong in new[] { "", "sem-formato", "333333:desconhecida", "111111:com/barra", new string('1', 600) })
        {
            var response = await SaveAsync(admin, wrong);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.True((await ReadAsync<JsonElement>(response)).GetProperty("errors").TryGetProperty("botToken", out _));
        }
        _telegram.Status = 502;
        var offline = await SaveAsync(admin, TokenB);
        Assert.Equal((HttpStatusCode.Conflict, "INTEGRATION_UNREACHABLE"), (offline.StatusCode, await CodeAsync(offline)));
        _telegram.Status = 200;
        Assert.Equal(TokenA, (await Get<TelegramConnection>().GetAsync(default))!.Token);

        _telegram.Bots.Remove(TokenA); // credencial anulada no próprio Telegram
        Assert.Equal("INTEGRATION_REFUSED", await CodeAsync(await SendWithCsrfAsync(HttpMethod.Post, "/api/integrations/telegram/test", admin)));
    }

    [Fact]
    public async Task WithoutTheMasterKey_NothingIsStored_AndAnotherKeyAsksForTheCredentialAgain()
    {
        var (admin, _, _) = await AdministratorAsync("int-chave");
        Get<IntegrationOptions>().MasterKeyFile = _vault.KeyFile + ".ausente";
        Assert.False((await ReadAsync<JsonElement>(await SendAsync(HttpMethod.Get, "/api/integrations", admin))).GetProperty("vaultReady").GetBoolean());
        Assert.Equal("INTEGRATION_VAULT_NOT_READY", await CodeAsync(await SaveAsync(admin, TokenA)));
        Assert.Equal(0, _telegram.Calls); // a credencial nem sai do servidor
        Get<IntegrationOptions>().MasterKeyFile = _vault.KeyFile;
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(admin, TokenA)).StatusCode);

        _vault.Rotate();
        Assert.Equal("Unreadable", (await ItemAsync(admin)).GetProperty("state").GetString());
        Assert.Null(await Get<TelegramConnection>().GetAsync(default));
        Assert.Equal("INTEGRATION_NOT_CONFIGURED", await CodeAsync(await SendWithCsrfAsync(HttpMethod.Post, "/api/integrations/telegram/test", admin)));
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(admin, TokenA)).StatusCode);
        Assert.Equal("Configured", (await ItemAsync(admin)).GetProperty("state").GetString());
    }

    [Fact]
    public async Task ReplacingOrRemoving_TakesEffectAtOnce_AndAnotherBotCancelsTheLinks()
    {
        var (admin, w, _) = await AdministratorAsync("int-troca");
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(admin, TokenA)).StatusCode);
        var summary = $"/api/financial-workspaces/{w}/telegram-summary";
        async Task<JsonElement> StateAsync() => await ReadAsync<JsonElement>(await SendAsync(HttpMethod.Get, summary, admin));
        async Task<string> LinkAsync()
        {
            var link = await SendWithCsrfAsync(HttpMethod.Post, $"{summary}/link", admin, new { frequency = "Daily", time = "08:00" });
            Assert.Equal(HttpStatusCode.OK, link.StatusCode);
            return (await ReadAsync<JsonElement>(link)).GetProperty("url").GetString()!;
        }
        Assert.StartsWith("https://t.me/primeiro_bot?start=", await LinkAsync());

        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(admin, TokenA2)).StatusCode); // outra credencial do mesmo bot: o vínculo continua
        Assert.Equal("AwaitingChat", (await StateAsync()).GetProperty("status").GetString());

        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(HttpMethod.Delete, Credential, admin)).StatusCode);
        Assert.False((await StateAsync()).GetProperty("available").GetBoolean());
        await using (var db = Db()) Assert.Null((await db.IntegrationCredentials.AsNoTracking().SingleAsync()).ProtectedValues);
        Assert.Equal(new(TelegramSendStatus.Transient, "NotConfigured"), await Get<ITelegramBotClient>().SendMessageAsync(1, "x", [], default));

        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(admin, TokenB)).StatusCode); // outro bot, mesmo depois de remover
        var changed = await StateAsync();
        Assert.Equal(("Revoked", nameof(TelegramRevocationReason.BotChanged)), (changed.GetProperty("status").GetString(), changed.GetProperty("revokedReason").GetString()));
        Assert.StartsWith("https://t.me/segundo_bot?start=", await LinkAsync());
    }

    /// <summary>Responde só ao getMe, como o Telegram: 401 para uma credencial desconhecida.</summary>
    private sealed class FakeTelegram : IDisposable
    {
        private readonly HttpListener _server = new();
        public Dictionary<string, string> Bots { get; } = [];
        public int Status { get; set; } = 200;
        public int Calls { get; private set; }
        public string Url { get; }

        public FakeTelegram()
        {
            using var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            Url = $"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}";
            probe.Stop();
            _server.Prefixes.Add(Url + "/");
            _server.Start();
            _ = ServeAsync();
        }

        private async Task ServeAsync()
        {
            while (_server.IsListening)
            {
                HttpListenerContext context;
                try { context = await _server.GetContextAsync(); }
                catch (Exception error) when (error is HttpListenerException or ObjectDisposedException) { return; }
                Calls++;
                var path = Uri.UnescapeDataString(context.Request.Url!.AbsolutePath);
                var token = path.EndsWith("/getMe", StringComparison.Ordinal) ? path["/bot".Length..^"/getMe".Length] : "";
                var username = Bots.GetValueOrDefault(token);
                context.Response.StatusCode = Status != 200 ? Status : username is null ? 401 : 200;
                await using var writer = new StreamWriter(context.Response.OutputStream);
                await writer.WriteAsync(username is null ? "{\"ok\":false}" : JsonSerializer.Serialize(new { ok = true, result = new { id = long.Parse(token.Split(':')[0]), is_bot = true, username } }));
            }
        }

        public void Dispose() => _server.Close();
    }
}
