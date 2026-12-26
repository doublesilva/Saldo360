using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saldo360.Application.Notifications;
using Saldo360.Domain.Notifications;
using Saldo360.Infrastructure.Notifications;
using Saldo360.Tests.Support;

namespace Saldo360.Tests.Api;

/// <summary>
/// Aviso pelo Telegram (FINUX-23, parte 1) com um Telegram simulado: nada sai sem os dois lados confirmados, cancelar vale na hora, nenhuma mensagem se repete e nenhum
/// segredo aparece nos registros, nas respostas ou em claro no banco.
/// </summary>
[Collection(PostgresSecondaryCollection.Name)]
[Trait("Category", "CORE")]
[Trait("Area", "Platform")]
[Trait("Dependency", "PostgreSQL")]
public sealed class TelegramSummaryTests(PostgresFixture postgres) : PostgresApiTestBase(postgres, new DateOnly(2026, 12, 22)), IDisposable
{
    private const string Token = "123456:segredo-do-bot-de-teste";
    private const long Chat = 987654321012;
    private static readonly DateTimeOffset Start = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset FirstRun = new(2026, 12, 23, 11, 0, 0, TimeSpan.Zero);
    private static readonly object Daily = new { frequency = "Daily", time = "08:00" };

    private readonly IntegrationTestVault _vault = new();
    public void Dispose() => _vault.Dispose();

    private readonly FakeBot _bot = new();
    private readonly MutableClock _clock = new(Start);

    private static string Path(Guid w, string suffix = "") => $"/api/financial-workspaces/{w}/telegram-summary{suffix}";

    /// <summary>A API sobe com o bot desligado, então os serviços em segundo plano não rodam: cada teste conduz a fila e as mensagens recebidas.</summary>
    private void TurnOn()
    {
        var options = Factory.Services.GetRequiredService<TelegramOptions>();
        (options.Enabled, options.AppUrl) = (true, "https://app.example.test/x?y=1");
    }

    private TelegramSummaryRunner Runner() => new(Factory.Services.GetRequiredService<IServiceScopeFactory>(), _bot, Factory.Services.GetRequiredService<TelegramSecrets>(),
        Factory.Services.GetRequiredService<TelegramOptions>(), _clock);

    private Task ReceiveAsync(string text, long chat = Chat, bool isPrivate = true) =>
        new TelegramChatHandler(Factory.Services.GetRequiredService<IServiceScopeFactory>(), _bot, Factory.Services.GetRequiredService<TelegramSecrets>(), _clock)
            .HandleAsync(new(1, chat, isPrivate, text), default);

    private async Task<(string Session, Guid Workspace)> OwnerAsync(string subject)
    {
        TurnOn();
        var session = await SignInAsync(subject);
        var workspace = await CreateWorkspaceAsync(session);
        await using var db = Db();
        await _vault.ConnectTelegramAsync(Factory.Services, db, workspace.OwnerUserId, Token, "saldo_teste_bot");
        return (session, workspace.Id);
    }

    private async Task<string> ChallengeAsync(string session, Guid w)
    {
        var response = await SendWithCsrfAsync(HttpMethod.Post, Path(w, "/link"), session, Daily);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var url = (await ReadAsync<JsonElement>(response)).GetProperty("url").GetString()!;
        Assert.StartsWith("https://t.me/saldo_teste_bot?start=", url);
        return url[(url.IndexOf('=') + 1)..];
    }

    private Task<HttpResponseMessage> ApproveAsync(string session, Guid w, string code, int? version = TelegramSummaryContent.Version) =>
        SendWithCsrfAsync(HttpMethod.Post, Path(w, "/approve"), session, new { code, consentVersion = version });

    private string LastCode() => Regex.Match(_bot.Sent[^1].Text, "[0-9]{6}").Value;

    private async Task<(string Session, Guid Workspace)> ActiveAsync(string subject, long chat = Chat)
    {
        var (session, w) = await OwnerAsync(subject);
        await ReceiveAsync($"/start {await ChallengeAsync(session, w)}", chat);
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(session, w, LastCode())).StatusCode);
        _bot.Sent.Clear();
        return (session, w);
    }

    private async Task<JsonElement> StateAsync(string session, Guid w) => await ReadAsync<JsonElement>(await SendAsync(HttpMethod.Get, Path(w), session));

    private async Task<TelegramSummaryDelivery> DeliveryAsync()
    {
        await using var db = Db();
        return await db.TelegramSummaryDeliveries.AsNoTracking().SingleAsync();
    }

    [Fact]
    public async Task BothSidesConfirm_ThenEachWindowIsSentOnce_WithoutValuesOrSecrets()
    {
        var (session, w) = await OwnerAsync("tg-fluxo");
        Assert.Equal(JsonValueKind.Null, (await StateAsync(session, w)).GetProperty("status").ValueKind);
        var challenge = await ChallengeAsync(session, w);
        Assert.Equal(HttpStatusCode.Conflict, (await ApproveAsync(session, w, "000000")).StatusCode); // a conversa ainda não abriu o link

        await ReceiveAsync($"/start {challenge}", isPrivate: false);
        Assert.Empty(_bot.Sent); // grupo: ignorado
        await ReceiveAsync($"/start {challenge}");
        var code = LastCode();
        await ReceiveAsync($"/start {challenge}", chat: 555);
        Assert.Equal((555, TelegramSummaryContent.InvalidLink), _bot.Sent[^1]); // uso único

        _clock.Now = FirstRun.AddDays(3);
        await Runner().RunDueAsync(default);
        Assert.Equal(2, _bot.Sent.Count); // sem aprovação nada é enviado
        _clock.Now = Start;

        Assert.Equal(HttpStatusCode.BadRequest, (await ApproveAsync(session, w, code, version: null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ApproveAsync(session, w, code == "111111" ? "222222" : "111111")).StatusCode);
        var approved = await ApproveAsync(session, w, code);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        var raw = await approved.Content.ReadAsStringAsync();
        Assert.Contains("\"status\":\"Active\"", raw);
        Assert.DoesNotContain(Chat.ToString(), raw);
        Assert.Equal(FirstRun, JsonDocument.Parse(raw).RootElement.GetProperty("nextRunAt").GetDateTimeOffset());
        _bot.Sent.Clear();

        await Runner().RunDueAsync(default);
        Assert.Empty(_bot.Sent);
        _clock.Now = FirstRun.AddMinutes(1);
        Assert.Equal(new TelegramDeliverySummary(1, 1, 0, 0, 0), await Runner().RunDueAsync(default));
        Assert.Equal(new TelegramDeliverySummary(0, 0, 0, 0, 0), await Runner().RunDueAsync(default));
        var (chat, text) = Assert.Single(_bot.Sent);
        Assert.Equal((Chat, "Seu resumo do Saldo360 está disponível.\nAbra o aplicativo para ver: https://app.example.test\n\nPara cancelar, envie /parar."), (chat, text));

        await using var db = Db();
        var rows = string.Join("|", await db.Database.SqlQueryRaw<string>("SELECT to_jsonb(s)::text || (SELECT jsonb_agg(d)::text FROM telegram_summary_deliveries d) AS \"Value\" FROM telegram_summary_subscriptions s").ToListAsync());
        Assert.Contains("\"Sent\"", rows);
        foreach (var secret in new[] { Chat.ToString(), code, challenge, Token })
        {
            Assert.DoesNotContain(secret, rows);
            Assert.DoesNotContain(Factory.Logs.Entries, entry => entry.Contains(secret, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task ExpiredLinkOrCode_AndTooManyWrongCodes_NeverActivate()
    {
        var (session, w) = await OwnerAsync("tg-vencido");
        var challenge = await ChallengeAsync(session, w);
        _clock.Now = Start.AddMinutes(11);
        await ReceiveAsync($"/start {challenge}");
        Assert.Equal(TelegramSummaryContent.InvalidLink, _bot.Sent[^1].Text);

        _clock.Now = Start.AddMinutes(-11); // o código nasce vencido para a API, que está em Start
        await ReceiveAsync($"/start {await ChallengeAsync(session, w)}");
        Assert.Equal(HttpStatusCode.Conflict, (await ApproveAsync(session, w, LastCode())).StatusCode);
        Assert.Equal("Expired", (await StateAsync(session, w)).GetProperty("status").GetString());

        _clock.Now = Start;
        await ReceiveAsync($"/start {await ChallengeAsync(session, w)}");
        var wrong = LastCode() == "111111" ? "222222" : "111111";
        for (var i = 0; i < TelegramSummarySubscription.MaxCodeAttempts; i++) Assert.Equal(HttpStatusCode.BadRequest, (await ApproveAsync(session, w, wrong)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await ApproveAsync(session, w, LastCode())).StatusCode); // nem o código certo vale mais
        Assert.Equal("TooManyAttempts", (await StateAsync(session, w)).GetProperty("revokedReason").GetString());
    }

    [Fact]
    public async Task CancelInTheApp_StopsThePendingDelivery_AndForgetsTheChat()
    {
        var (session, w) = await ActiveAsync("tg-cancela");
        _clock.Now = FirstRun;
        _bot.Results.Enqueue(new(TelegramSendStatus.Transient, "Http429", TimeSpan.FromMinutes(3)));
        await Runner().RunDueAsync(default);
        Assert.Equal((TelegramDeliveryStatus.Pending, FirstRun.AddMinutes(3)), ((await DeliveryAsync()).Status, (await DeliveryAsync()).NextAttemptAt));
        _bot.Sent.Clear();

        Factory.Services.GetRequiredService<TelegramOptions>().Enabled = false; // cancelar não depende do bot
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(HttpMethod.Delete, Path(w), session)).StatusCode);
        TurnOn();
        _clock.Now = FirstRun.AddDays(2);
        await Runner().RunDueAsync(default);

        Assert.Empty(_bot.Sent);
        Assert.Equal((TelegramDeliveryStatus.Cancelled, "Revoked"), ((await DeliveryAsync()).Status, (await DeliveryAsync()).Diagnostic));
        await using var db = Db();
        var stored = await db.TelegramSummarySubscriptions.AsNoTracking().SingleAsync();
        Assert.Null(stored.ProtectedChatId);
        Assert.Null(stored.ConsentedAt);
        await ChallengeAsync(session, w); // pode recomeçar
    }

    [Fact]
    public async Task SendNow_GoesOutOnce_AndKeepsTheSchedule()
    {
        var (session, w) = await OwnerAsync("tg-agora");
        Task<HttpResponseMessage> SendNowAsync(string who) => SendWithCsrfAsync(HttpMethod.Post, Path(w, "/send"), who);
        Assert.Equal(HttpStatusCode.Conflict, (await SendNowAsync(session)).StatusCode); // sem vínculo ativo
        await ReceiveAsync($"/start {await ChallengeAsync(session, w)}");
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(session, w, LastCode())).StatusCode);
        _bot.Sent.Clear();
        Assert.Equal(HttpStatusCode.NotFound, (await SendNowAsync(await SignInAsync("tg-agora-outra"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendJsonAsync(HttpMethod.Post, Path(w, "/send"), session, null, null)).StatusCode); // sem CSRF

        var state = await ReadAsync<JsonElement>(await SendNowAsync(session));
        Assert.Equal("Pending", state.GetProperty("lastDelivery").GetProperty("status").GetString());
        Assert.Equal(FirstRun, state.GetProperty("nextRunAt").GetDateTimeOffset());
        Assert.Equal(HttpStatusCode.Conflict, (await SendNowAsync(session)).StatusCode); // na fila
        _clock.Now = Start.AddMinutes(1);
        Assert.Equal(new TelegramDeliverySummary(0, 1, 0, 0, 0), await Runner().RunDueAsync(default));
        Assert.Equal((Chat, TelegramSummaryContent.Notice("https://app.example.test")), Assert.Single(_bot.Sent));
        Assert.Equal(HttpStatusCode.Conflict, (await SendNowAsync(session)).StatusCode); // acabou de sair

        _clock.Now = FirstRun;
        Assert.Equal(new TelegramDeliverySummary(1, 1, 0, 0, 0), await Runner().RunDueAsync(default)); // o programado segue
    }

    [Fact]
    public async Task SendNowSignal_WakesTheQueue_OnceForSeveralRequests()
    {
        using var signal = new TelegramDeliverySignal();
        signal.Wake();
        signal.Wake();
        await signal.WaitAsync(TimeSpan.FromMinutes(5), default).WaitAsync(TimeSpan.FromSeconds(5));
        var idle = signal.WaitAsync(TimeSpan.FromMinutes(5), default);
        Assert.False(idle.IsCompleted);
        signal.Wake();
        await idle.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task ARetryThatWaitedTooLong_IsNotSent()
    {
        await ActiveAsync("tg-atrasada");
        _clock.Now = FirstRun;
        _bot.Results.Enqueue(new(TelegramSendStatus.Transient, "NotConfigured", TimeSpan.FromMinutes(3)));
        await Runner().RunDueAsync(default);
        _bot.Sent.Clear();
        _clock.Now = FirstRun.AddHours(13); // o bot só voltou depois do limite de atraso
        await Runner().RunDueAsync(default);
        Assert.Empty(_bot.Sent);
        Assert.Equal((TelegramDeliveryStatus.Cancelled, "WindowMissed"), ((await DeliveryAsync()).Status, (await DeliveryAsync()).Diagnostic));
    }

    [Fact]
    public async Task StopInTheChat_RevokesOnlyThatChat()
    {
        var (a, wa) = await ActiveAsync("tg-parar-a");
        var (b, wb) = await ActiveAsync("tg-parar-b", chat: 777);

        await ReceiveAsync("oi");
        Assert.Empty(_bot.Sent);
        await ReceiveAsync("/parar");

        Assert.Equal((Chat, TelegramSummaryContent.Stopped), Assert.Single(_bot.Sent));
        Assert.Equal("Revoked", (await StateAsync(a, wa)).GetProperty("status").GetString());
        Assert.Equal("Active", (await StateAsync(b, wb)).GetProperty("status").GetString());
        _bot.Sent.Clear();
        _clock.Now = FirstRun;
        await Runner().RunDueAsync(default);
        Assert.Equal(777, Assert.Single(_bot.Sent).Chat);
    }

    [Theory]
    [InlineData(TelegramSendStatus.Uncertain, TelegramDeliveryStatus.Uncertain, "Active")]
    [InlineData(TelegramSendStatus.Rejected, TelegramDeliveryStatus.Failed, "Active")]
    [InlineData(TelegramSendStatus.Blocked, TelegramDeliveryStatus.Failed, "Revoked")]
    public async Task DefinitiveOrUncertainFailure_IsRecordedAndNotRepeated(TelegramSendStatus result, TelegramDeliveryStatus expected, string subscription)
    {
        var (session, w) = await ActiveAsync($"tg-falha-{result}");
        _clock.Now = FirstRun;
        _bot.Results.Enqueue(new(result, "Codigo"));
        await Runner().RunDueAsync(default);
        _clock.Now = FirstRun.AddHours(1);
        await Runner().RunDueAsync(default);

        Assert.Single(_bot.Sent);
        Assert.Equal((expected, "Codigo", 1), ((await DeliveryAsync()).Status, (await DeliveryAsync()).Diagnostic, (await DeliveryAsync()).Attempts));
        Assert.Equal(subscription, (await StateAsync(session, w)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task TransientFailure_RetriesUpToTheLimit()
    {
        await ActiveAsync("tg-tenta");
        _clock.Now = FirstRun;
        for (var i = 0; i < TelegramSummaryRunner.MaxAttempts; i++) _bot.Results.Enqueue(new(TelegramSendStatus.Transient, "ConnectionFailed"));
        for (var i = 0; i < 10; i++) { await Runner().RunDueAsync(default); _clock.Now += TimeSpan.FromHours(1); }
        Assert.Equal(TelegramSummaryRunner.MaxAttempts, _bot.Sent.Count);
        Assert.Equal((TelegramDeliveryStatus.Failed, "ConnectionFailed"), ((await DeliveryAsync()).Status, (await DeliveryAsync()).Diagnostic));
    }

    [Fact]
    public async Task ProcessThatDiesWhileSending_LeavesTheDeliveryUncertain()
    {
        await ActiveAsync("tg-queda");
        _clock.Now = FirstRun;
        _bot.Crash = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Runner().RunDueAsync(default));
        _bot.Crash = false;
        _bot.Sent.Clear();
        _clock.Now = FirstRun.AddMinutes(6);
        Assert.Equal(1, (await Runner().RunDueAsync(default)).Uncertain);
        Assert.Empty(_bot.Sent);
        Assert.Equal("Interrupted", (await DeliveryAsync()).Diagnostic);
    }

    [Fact]
    public async Task WindowMissedForTooLong_IsNotSentLate()
    {
        await ActiveAsync("tg-atraso");
        _clock.Now = FirstRun.AddHours(13);
        await Runner().RunDueAsync(default);
        Assert.Empty(_bot.Sent);
        Assert.Equal((TelegramDeliveryStatus.Cancelled, "WindowMissed"), ((await DeliveryAsync()).Status, (await DeliveryAsync()).Diagnostic));
    }

    [Fact]
    public async Task OtherPeople_MissingCsrf_InvalidSchedule_AndUnconfiguredBot_AreRefused()
    {
        var (owner, w) = await ActiveAsync("tg-dono");
        var other = await SignInAsync("tg-outra-pessoa");
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, Path(w), other)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithCsrfAsync(HttpMethod.Delete, Path(w), other)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithCsrfAsync(HttpMethod.Post, Path(w, "/link"), other, Daily)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendJsonAsync(HttpMethod.Delete, Path(w), owner, null, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(HttpMethod.Post, Path(w, "/link"), owner, Daily)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync(HttpMethod.Put, Path(w, "/schedule"), owner, new { frequency = "Monthly", dayOfMonth = 31, time = "08:00" })).StatusCode);
        var changed = await SendWithCsrfAsync(HttpMethod.Put, Path(w, "/schedule"), owner, new { frequency = "Weekly", weekday = 1, time = "09:30" });
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 12, 30, 0, TimeSpan.Zero), (await ReadAsync<JsonElement>(changed)).GetProperty("nextRunAt").GetDateTimeOffset());

        _vault.Rotate(); // a credencial guardada não abre mais
        var w2 = (await CreateWorkspaceAsync(other)).Id;
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(HttpMethod.Post, Path(w2, "/link"), other, Daily)).StatusCode);
        Assert.False((await StateAsync(other, w2)).GetProperty("available").GetBoolean());
    }

    private async Task<Guid> PrimaryAccountAsync(string session, Guid w, string name)
    {
        var root = $"/api/financial-workspaces/{w}/accounts";
        var id = (await ReadAsync<JsonElement>(await SendWithCsrfAsync(HttpMethod.Post, root, session, new { name, type = "Checking", financialScope = "PF" }))).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(HttpMethod.Put, $"{root}/{id}/primary", session)).StatusCode);
        return id;
    }

    private Task<HttpResponseMessage> AllowValuesAsync(string session, Guid w, Guid? account, int? version = TelegramSummaryContent.ValuesVersion, params string[] indicators) =>
        SendWithCsrfAsync(HttpMethod.Put, Path(w, "/values"), session, new { indicators = indicators.Length == 0 ? ["Attention", "FinancialHealth"] : indicators, accountId = account, consentVersion = version });

    [Fact]
    public async Task Values_NeedTheirOwnConsent_ForTheAccountAndVersionShown()
    {
        var (session, w) = await ActiveAsync("tg-valores");
        const string preview = "/values/preview?indicators=FinancialHealth&indicators=Attention";
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(HttpMethod.Get, Path(w, preview), session)).StatusCode); // sem conta principal
        var account = await PrimaryAccountAsync(session, w, "Conta Sigilosa");

        var shown = await SendAsync(HttpMethod.Get, Path(w, preview), session);
        var body = await ReadAsync<JsonElement>(shown);
        Assert.Equal((account, TelegramSummaryContent.ValuesVersion), (body.GetProperty("accountId").GetGuid(), body.GetProperty("version").GetInt32()));
        Assert.DoesNotContain("Sigilosa", body.GetProperty("text").GetString());
        Assert.Equal(["Abrir Saldo360"], body.GetProperty("buttons").EnumerateArray().Select(b => b.GetString()!));
        Assert.True(shown.Headers.CacheControl!.NoStore);
        Assert.Equal(JsonValueKind.Null, (await StateAsync(session, w)).GetProperty("values").ValueKind); // ver a prévia não autoriza nada

        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Get, Path(w, "/values/preview"), session)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AllowValuesAsync(session, w, account, version: null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AllowValuesAsync(session, w, Guid.NewGuid())).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AllowValuesAsync(session, w, account, TelegramSummaryContent.ValuesVersion, "BankBalance")).StatusCode);
        var other = await SignInAsync("tg-valores-outra");
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, Path(w, preview), other)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await AllowValuesAsync(other, w, account)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithCsrfAsync(HttpMethod.Delete, Path(w, "/values"), other)).StatusCode);

        var allowed = (await ReadAsync<JsonElement>(await AllowValuesAsync(session, w, account))).GetProperty("values");
        Assert.Equal(["FinancialHealth", "Attention"], allowed.GetProperty("indicators").EnumerateArray().Select(i => i.GetString()!));
        Assert.False(allowed.GetProperty("paused").GetBoolean());

        await PrimaryAccountAsync(session, w, "Outra conta");
        Assert.True((await StateAsync(session, w)).GetProperty("values").GetProperty("paused").GetBoolean());
        _clock.Now = FirstRun;
        await Runner().RunDueAsync(default);
        Assert.Equal(TelegramSummaryContent.Notice("https://app.example.test"), Assert.Single(_bot.Sent).Text); // outra conta principal: sem valores

        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(HttpMethod.Delete, Path(w), session)).StatusCode);
        await using var db = Db();
        Assert.Null((await db.TelegramSummarySubscriptions.AsNoTracking().SingleAsync()).ValuesIndicators); // cancelar o aviso leva junto
        Assert.Equal(HttpStatusCode.Conflict, (await AllowValuesAsync(session, w, (await PrimaryAccountAsync(session, w, "Terceira")))).StatusCode);
    }

    [Fact]
    public async Task ValuesWithdrawnWhileTheMessageIsBuilt_AreNotSent()
    {
        var (session, w) = await ActiveAsync("tg-valores-retira");
        var account = await PrimaryAccountAsync(session, w, "Conta");
        Assert.Equal(HttpStatusCode.OK, (await AllowValuesAsync(session, w, account)).StatusCode);
        _clock.Now = FirstRun;
        await Runner().RunDueAsync(default);
        Assert.Contains("Fora desta mensagem", Assert.Single(_bot.Sent).Text); // autorizado, mas sem dado do banco
        Assert.Equal([new TelegramButton("Abrir Saldo360", "https://app.example.test")], _bot.LastButtons);
        Assert.Null((await DeliveryAsync()).ValuesVersion);
        _bot.Sent.Clear();

        _clock.Now = FirstRun.AddDays(1);
        var scopes = new HookedScopes(Factory.Services.GetRequiredService<IServiceScopeFactory>(), typeof(TelegramValuesComposer),
            () => SendWithCsrfAsync(HttpMethod.Delete, Path(w, "/values"), session).GetAwaiter().GetResult().EnsureSuccessStatusCode());
        await new TelegramSummaryRunner(scopes, _bot, Factory.Services.GetRequiredService<TelegramSecrets>(), Factory.Services.GetRequiredService<TelegramOptions>(), _clock).RunDueAsync(default);
        Assert.True(scopes.Ran);
        Assert.Equal(TelegramSummaryContent.Notice("https://app.example.test"), Assert.Single(_bot.Sent).Text);
    }

    /// <summary>Executa uma ação quando o escopo que montou a mensagem termina, antes da reserva.</summary>
    private sealed class HookedScopes(IServiceScopeFactory inner, Type watched, Action afterwards) : IServiceScopeFactory
    {
        public bool Ran { get; private set; }
        public IServiceScope CreateScope() => new Scope(this, inner.CreateScope());

        private sealed class Scope(HookedScopes owner, IServiceScope scope) : IServiceScope, IServiceProvider, IAsyncDisposable
        {
            private bool _used;
            public IServiceProvider ServiceProvider => this;
            public object? GetService(Type type) { _used |= type == owner.WatchedType; return scope.ServiceProvider.GetService(type); }
            public void Dispose() => scope.Dispose();
            public async ValueTask DisposeAsync()
            {
                await ((IAsyncDisposable)scope).DisposeAsync();
                if (_used) { owner.Ran = true; owner.Afterwards(); }
            }
        }
        private Type WatchedType => watched;
        private Action Afterwards => afterwards;
    }

    [Fact]
    public async Task RealClient_MapsEachAnswer_AndNeverLogsTheCredential()
    {
        await OwnerAsync("tg-cliente");
        var bot = (await Factory.Services.GetRequiredService<TelegramConnection>().GetAsync(default))!;
        using var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        var options = Factory.Services.GetRequiredService<TelegramOptions>();
        options.BaseUrl = $"http://127.0.0.1:{port}";
        var client = Factory.Services.GetRequiredService<ITelegramBotClient>();
        Assert.Equal(new(TelegramSendStatus.Transient, "ConnectionFailed"), await client.SendMessageAsync(Chat, "x", [], default));

        using var server = new HttpListener();
        server.Prefixes.Add($"http://127.0.0.1:{port}/");
        server.Start();
        async Task<string> AnswerAsync(int status, string body)
        {
            var context = await server.GetContextAsync();
            context.Response.StatusCode = status;
            await using (var writer = new StreamWriter(context.Response.OutputStream)) await writer.WriteAsync(body);
            return context.Request.RawUrl!;
        }
        foreach (var (status, body, expected) in new[]
        {
            (200, "{\"ok\":true}", new TelegramSendResult(TelegramSendStatus.Sent)),
            (429, "{\"ok\":false,\"parameters\":{\"retry_after\":7}}", new(TelegramSendStatus.Transient, "Http429", TimeSpan.FromSeconds(7))),
            (403, "{}", new(TelegramSendStatus.Blocked, "Http403")),
            (400, "{}", new(TelegramSendStatus.Rejected, "Http400")),
            (502, "<html>", new(TelegramSendStatus.Uncertain, "Http502")),
        })
        {
            var answer = AnswerAsync(status, body);
            Assert.Equal(expected, await client.SendMessageAsync(Chat, "x", [], default));
            Assert.Equal($"/bot{Token}/sendMessage", await answer);
        }

        async Task<string> BodyAsync()
        {
            var context = await server.GetContextAsync();
            using var reader = new StreamReader(context.Request.InputStream);
            var received = await reader.ReadToEndAsync();
            await using (var writer = new StreamWriter(context.Response.OutputStream)) await writer.WriteAsync("{\"ok\":true}");
            return received;
        }
        var plain = BodyAsync();
        await client.SendMessageAsync(Chat, "x", [], default);
        Assert.DoesNotContain("reply_markup", await plain);
        var withButtons = BodyAsync();
        await client.SendMessageAsync(Chat, "x", [new("Abrir", "https://app.example.test")], default);
        var button = JsonDocument.Parse(await withButtons).RootElement.GetProperty("reply_markup").GetProperty("inline_keyboard")[0][0];
        Assert.Equal(("Abrir", "https://app.example.test"), (button.GetProperty("text").GetString(), button.GetProperty("url").GetString()));

        var updates = AnswerAsync(200, """{"ok":true,"result":[{"update_id":5,"message":{"chat":{"id":9,"type":"private"},"text":"/parar"}},{"update_id":6,"message":{"chat":{"id":-1,"type":"group"}}},{"update_id":7}]}""");
        Assert.Equal([new(5, 9, true, "/parar"), new(6, -1, false, null), new(7, 0, false, null)], await client.GetUpdatesAsync(bot, 0, default));
        await updates;
        var broken = AnswerAsync(401, "{}");
        Assert.Equal("Http401", (await Assert.ThrowsAsync<TelegramUnavailableException>(() => client.GetUpdatesAsync(bot, 0, default))).Code);
        await broken;
        Assert.DoesNotContain(Factory.Logs.Entries, entry => entry.Contains(Token, StringComparison.Ordinal) || entry.Contains(Chat.ToString(), StringComparison.Ordinal));
    }

    private sealed class FakeBot : ITelegramBotClient
    {
        public List<(long Chat, string Text)> Sent { get; } = [];
        public IReadOnlyList<TelegramButton> LastButtons { get; private set; } = [];
        public Queue<TelegramSendResult> Results { get; } = new();
        public bool Crash { get; set; }

        public Task<TelegramSendResult> SendMessageAsync(long chatId, string text, IReadOnlyList<TelegramButton> buttons, CancellationToken ct)
        {
            LastButtons = buttons;
            Sent.Add((chatId, text));
            if (Crash) throw new InvalidOperationException("queda simulada");
            return Task.FromResult(Results.TryDequeue(out var result) ? result : new(TelegramSendStatus.Sent));
        }

        public Task<TelegramIdentity> IdentifyAsync(string token, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<TelegramUpdate>> GetUpdatesAsync(TelegramBot bot, long offset, CancellationToken ct) => Task.FromResult<IReadOnlyList<TelegramUpdate>>([]);
    }

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
