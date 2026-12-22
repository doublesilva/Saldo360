using System.Text.RegularExpressions;
using Saldo360.Domain.Notifications;

namespace Saldo360.Application.Notifications;

/// <summary>Aviso pelo Telegram (FINUX-23). Desligado por padrão; a credencial do bot vem só da configuração protegida do servidor.</summary>
public sealed partial class TelegramOptions
{
    public const string SectionName = "Telegram";
    public bool Enabled { get; set; }
    public string BotToken { get; set; } = "";
    /// <summary>Nome público do bot, sem @: usado no link de vínculo.</summary>
    public string BotUsername { get; set; } = "";
    /// <summary>Endereço do aplicativo enviado na mensagem. Vazio = mensagem sem link.</summary>
    public string AppUrl { get; set; } = "";
    public string BaseUrl { get; set; } = "https://api.telegram.org";
    public int DeliveryPollSeconds { get; set; } = 60;

    public bool IsReady => Enabled && TokenFormat().IsMatch(BotToken) && UsernameFormat().IsMatch(BotUsername);

    /// <summary>Só a origem de um endereço https: caminho e parâmetros nunca seguem na mensagem.</summary>
    public string? SafeAppUrl => Uri.TryCreate(AppUrl, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? uri.GetLeftPart(UriPartial.Authority) : null;

    [GeneratedRegex("^[0-9]+:[A-Za-z0-9_-]+$")] private static partial Regex TokenFormat();
    [GeneratedRegex("^[A-Za-z0-9_]{5,32}$")] private static partial Regex UsernameFormat();
}

/// <summary>Textos enviados. O aviso não leva valores, contas nem nomes. Mudar o conteúdo exige nova versão e, com ela, novo consentimento.</summary>
public static class TelegramSummaryContent
{
    public const int Version = 1;
    /// <summary>Versão da mensagem com valores, com consentimento próprio (<see cref="TelegramValuesComposer"/>).</summary>
    public const int ValuesVersion = 1;
    public const string HowToCancel = "Para cancelar, envie /parar.";

    public static string OpenApp(string? appUrl) => appUrl is null ? "Abra o aplicativo para ver." : $"Abra o aplicativo para ver: {appUrl}";
    public static string Notice(string? appUrl) => $"Seu resumo do Saldo360 está disponível.\n{OpenApp(appUrl)}\n\n{HowToCancel}";

    public static string Code(string code) => $"Código de confirmação do Saldo360: {code}\n\nDigite-o em Configurações para ativar o aviso. Ele vale por 10 minutos. Se não foi você, ignore esta mensagem.";
    public const string InvalidLink = "Este link não é válido ou já venceu. Gere outro em Configurações, no Saldo360.";
    public const string Stopped = "Aviso cancelado. Você não receberá novas mensagens do Saldo360.";
}

public sealed record TelegramScheduleDto(TelegramSummaryFrequency Frequency, int? Weekday, int? DayOfMonth, string Time);
public sealed record TelegramLastDeliveryDto(DateTimeOffset DueAt, TelegramDeliveryStatus Status, string? Diagnostic, bool WithValues);

/// <summary>Valores autorizados. <c>Paused</c> = a conta principal mudou ou o conteúdo tem outra versão: as mensagens saem sem valores até novo consentimento.</summary>
public sealed record TelegramValuesDto(IReadOnlyList<TelegramIndicator> Indicators, DateTimeOffset ConsentedAt, bool Paused);

/// <summary>Prévia com os valores de agora. O consentimento devolve <c>AccountId</c> e <c>Version</c>, para valer só para o que foi mostrado.</summary>
public sealed record TelegramValuesPreviewDto(string Text, Guid AccountId, int Version, IReadOnlyList<TelegramIndicator> Omitted);

/// <summary><c>Available</c> = o servidor tem o bot configurado. <c>Status</c> nulo = nunca vinculado; um pedido vencido aparece como <c>Expired</c>.</summary>
public sealed record TelegramSummaryDto(bool Available, string? Status, TelegramScheduleDto? Schedule, DateTimeOffset? ExpiresAt, DateTimeOffset? ConsentedAt, DateTimeOffset? NextRunAt,
    string? RevokedReason, TelegramLastDeliveryDto? LastDelivery, int ContentVersion, string Preview, TelegramValuesDto? Values = null);

public sealed record TelegramLinkDto(string Url, DateTimeOffset ExpiresAt);

public enum TelegramSummaryOutcome { Ok, NotFound, Unavailable, InvalidSchedule, ConsentRequired, AlreadyActive, NotAwaitingApproval, WrongCode, TooManyAttempts, NotActive, InvalidIndicators, ValuesUnavailable }
public sealed record TelegramSummaryResult<T>(TelegramSummaryOutcome Outcome, T? Value = default);

public interface ITelegramSummaryService
{
    Task<TelegramSummaryResult<TelegramSummaryDto>> GetAsync(Guid workspaceId, Guid userId, CancellationToken ct);
    Task<TelegramSummaryResult<TelegramLinkDto>> StartLinkAsync(Guid workspaceId, Guid userId, TelegramSummarySchedule? schedule, CancellationToken ct);
    Task<TelegramSummaryResult<TelegramSummaryDto>> ApproveAsync(Guid workspaceId, Guid userId, string? code, int? consentVersion, CancellationToken ct);
    Task<TelegramSummaryResult<TelegramSummaryDto>> RescheduleAsync(Guid workspaceId, Guid userId, TelegramSummarySchedule? schedule, CancellationToken ct);
    Task<TelegramSummaryResult<TelegramValuesPreviewDto>> PreviewValuesAsync(Guid workspaceId, Guid userId, IReadOnlyList<TelegramIndicator>? indicators, CancellationToken ct);
    Task<TelegramSummaryResult<TelegramSummaryDto>> AllowValuesAsync(Guid workspaceId, Guid userId, IReadOnlyList<TelegramIndicator>? indicators, Guid? accountId, int? consentVersion, CancellationToken ct);
    Task<TelegramSummaryResult<TelegramSummaryDto>> RemoveValuesAsync(Guid workspaceId, Guid userId, CancellationToken ct);
    Task<TelegramSummaryResult<TelegramSummaryDto>> RevokeAsync(Guid workspaceId, Guid userId, CancellationToken ct);
}

public sealed record TelegramUpdate(long UpdateId, long ChatId, bool IsPrivate, string? Text);

public enum TelegramSendStatus { Sent, Transient, Blocked, Rejected, Uncertain }

/// <summary><c>Transient</c> só quando é certo que o Telegram não entregou (limite de envio ou conexão que nem se abriu). <c>Code</c> nunca traz endereço, credencial ou conversa.</summary>
public sealed record TelegramSendResult(TelegramSendStatus Status, string? Code = null, TimeSpan? RetryAfter = null);

public sealed class TelegramUnavailableException(string code) : Exception(code) { public string Code { get; } = code; }

public interface ITelegramBotClient
{
    /// <summary>Não lança por falha do provedor: toda falha vira um resultado.</summary>
    Task<TelegramSendResult> SendMessageAsync(long chatId, string text, CancellationToken ct);
    Task<IReadOnlyList<TelegramUpdate>> GetUpdatesAsync(long offset, CancellationToken ct);
}
