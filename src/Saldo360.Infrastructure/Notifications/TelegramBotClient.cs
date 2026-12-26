using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Saldo360.Application.Notifications;

namespace Saldo360.Infrastructure.Notifications;

/// <summary>
/// Cliente do bot. A credencial faz parte do endereço da chamada: por isso o cliente HTTP não tem registros próprios e nenhuma exceção dele sai daqui, só códigos.
/// </summary>
internal sealed class TelegramBotClient(IHttpClientFactory clients, TelegramConnection connection, TelegramOptions options) : ITelegramBotClient
{
    public const string ClientName = "telegram";
    public const int LongPollSeconds = 25;

    private Uri Endpoint(string token, string method) => new($"{options.BaseUrl.TrimEnd('/')}/bot{token}/{method}");

    public async Task<TelegramIdentity> IdentifyAsync(string token, CancellationToken ct)
    {
        if (!TelegramBot.TokenFormat().IsMatch(token)) return new(TelegramIdentityStatus.Refused);
        // Quem administra está esperando na tela: bem menos que a espera longa usada para receber mensagens.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            using var response = await clients.CreateClient(ClientName).GetAsync(Endpoint(token, "getMe"), limit.Token);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.NotFound) return new(TelegramIdentityStatus.Refused);
            if (!response.IsSuccessStatusCode) return new(TelegramIdentityStatus.Unreachable);
            using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(limit.Token), cancellationToken: limit.Token);
            var bot = body.RootElement.GetProperty("result");
            var (id, username) = (bot.GetProperty("id").GetInt64(), bot.GetProperty("username").GetString());
            return username is not null && TelegramBot.UsernameFormat().IsMatch(username) ? new(TelegramIdentityStatus.Known, id.ToString(CultureInfo.InvariantCulture), username) : new(TelegramIdentityStatus.Unreachable);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return new(TelegramIdentityStatus.Unreachable);
        }
    }

    public async Task<TelegramSendResult> SendMessageAsync(long chatId, string text, IReadOnlyList<TelegramButton> buttons, CancellationToken ct)
    {
        // Credencial removida depois de a entrega ser reservada: é certo que nada saiu.
        if (await connection.GetAsync(ct) is not { } bot) return new(TelegramSendStatus.Transient, "NotConfigured");
        try
        {
            var body = new Dictionary<string, object> { ["chat_id"] = chatId, ["text"] = text, ["link_preview_options"] = new { is_disabled = true } };
            if (buttons.Count > 0) body["reply_markup"] = new { inline_keyboard = new[] { buttons.Select(b => new { text = b.Label, url = b.Url }) } };
            using var response = await clients.CreateClient(ClientName).PostAsJsonAsync(Endpoint(bot.Token, "sendMessage"), body, ct);
            if (response.IsSuccessStatusCode) return new(TelegramSendStatus.Sent);
            var code = $"Http{(int)response.StatusCode}";
            return response.StatusCode switch
            {
                HttpStatusCode.TooManyRequests => new(TelegramSendStatus.Transient, code, await RetryAfterAsync(response, ct)),
                HttpStatusCode.Forbidden => new(TelegramSendStatus.Blocked, code),
                >= HttpStatusCode.InternalServerError => new(TelegramSendStatus.Uncertain, code),
                _ => new(TelegramSendStatus.Rejected, code),
            };
        }
        catch (HttpRequestException error) when (error.HttpRequestError is HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError)
        {
            return new(TelegramSendStatus.Transient, "ConnectionFailed");
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException)
        {
            return new(TelegramSendStatus.Uncertain, error is OperationCanceledException ? "Timeout" : "ConnectionLost");
        }
    }

    public async Task<IReadOnlyList<TelegramUpdate>> GetUpdatesAsync(TelegramBot bot, long offset, CancellationToken ct)
    {
        try
        {
            using var response = await clients.CreateClient(ClientName).PostAsJsonAsync(Endpoint(bot.Token, "getUpdates"),
                new { offset, timeout = LongPollSeconds, allowed_updates = new[] { "message" } }, ct);
            if (!response.IsSuccessStatusCode) throw new TelegramUnavailableException($"Http{(int)response.StatusCode}");
            using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            return [.. body.RootElement.GetProperty("result").EnumerateArray().Select(Read)];
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new TelegramUnavailableException(error is OperationCanceledException ? "Timeout" : error.GetType().Name);
        }
    }

    private static TelegramUpdate Read(JsonElement update)
    {
        var id = update.GetProperty("update_id").GetInt64();
        if (!update.TryGetProperty("message", out var message) || !message.TryGetProperty("chat", out var chat)) return new(id, 0, false, null);
        var isPrivate = chat.TryGetProperty("type", out var type) && type.GetString() == "private";
        return new(id, chat.GetProperty("id").GetInt64(), isPrivate, message.TryGetProperty("text", out var text) ? text.GetString() : null);
    }

    private static async Task<TimeSpan?> RetryAfterAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            return body.RootElement.TryGetProperty("parameters", out var parameters) && parameters.TryGetProperty("retry_after", out var seconds)
                ? TimeSpan.FromSeconds(Math.Clamp(seconds.GetInt32(), 1, 3600)) : null;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException) { return null; }
    }
}
