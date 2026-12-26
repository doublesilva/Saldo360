using System.Globalization;
using Saldo360.Api.Authentication;
using Saldo360.Api.Errors;
using Saldo360.Application.Notifications;
using Saldo360.Domain.Notifications;

namespace Saldo360.Api.Notifications;

/// <summary>Aviso pelo Telegram (FINUX-23): consentimento, vínculo, agenda e cancelamento. A conversa e a credencial nunca aparecem nas respostas.</summary>
public static class TelegramSummaryEndpoints
{
    public sealed record ScheduleRequest(string? Frequency, int? Weekday, int? DayOfMonth, string? Time);
    public sealed record ApproveRequest(string? Code, int? ConsentVersion);

    public sealed record ValuesRequest(IReadOnlyList<string>? Indicators, Guid? AccountId, int? ConsentVersion);

    public static IEndpointRouteBuilder MapTelegramSummaryEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/financial-workspaces/{workspaceId:guid}/telegram-summary").RequireAuthorization();
        group.AddEndpointFilter(async (context, next) => { context.HttpContext.Response.Headers.CacheControl = "no-store"; return await next(context); });
        group.MapGet("/", (Guid workspaceId, CurrentUser user, ITelegramSummaryService service, CancellationToken ct) => Run(user, ct, id => service.GetAsync(workspaceId, id, ct)));
        group.MapPost("/link", (Guid workspaceId, ScheduleRequest body, CurrentUser user, ITelegramSummaryService service, CancellationToken ct) =>
            Run(user, ct, id => service.StartLinkAsync(workspaceId, id, Schedule(body), ct))).AddEndpointFilter<ValidateCsrfTokenFilter>();
        group.MapPost("/approve", (Guid workspaceId, ApproveRequest body, CurrentUser user, ITelegramSummaryService service, CancellationToken ct) =>
            Run(user, ct, id => service.ApproveAsync(workspaceId, id, body.Code, body.ConsentVersion, ct))).AddEndpointFilter<ValidateCsrfTokenFilter>();
        group.MapPut("/schedule", (Guid workspaceId, ScheduleRequest body, CurrentUser user, ITelegramSummaryService service, CancellationToken ct) =>
            Run(user, ct, id => service.RescheduleAsync(workspaceId, id, Schedule(body), ct))).AddEndpointFilter<ValidateCsrfTokenFilter>();
        group.MapPost("/send", (Guid workspaceId, CurrentUser user, ITelegramSummaryService service, CancellationToken ct) =>
            Run(user, ct, id => service.SendNowAsync(workspaceId, id, ct))).AddEndpointFilter<ValidateCsrfTokenFilter>();
        group.MapGet("/values/preview", (Guid workspaceId, string[]? indicators, CurrentUser user, ITelegramSummaryService service, CancellationToken ct) =>
            Run(user, ct, id => service.PreviewValuesAsync(workspaceId, id, Indicators(indicators), ct)));
        group.MapPut("/values", (Guid workspaceId, ValuesRequest body, CurrentUser user, ITelegramSummaryService service, CancellationToken ct) =>
            Run(user, ct, id => service.AllowValuesAsync(workspaceId, id, Indicators(body.Indicators), body.AccountId, body.ConsentVersion, ct))).AddEndpointFilter<ValidateCsrfTokenFilter>();
        group.MapDelete("/values", (Guid workspaceId, CurrentUser user, ITelegramSummaryService service, CancellationToken ct) =>
            Run(user, ct, id => service.RemoveValuesAsync(workspaceId, id, ct))).AddEndpointFilter<ValidateCsrfTokenFilter>();
        group.MapDelete("/", (Guid workspaceId, CurrentUser user, ITelegramSummaryService service, CancellationToken ct) =>
            Run(user, ct, id => service.RevokeAsync(workspaceId, id, ct))).AddEndpointFilter<ValidateCsrfTokenFilter>();
        return app;
    }

    private static TelegramSummarySchedule? Schedule(ScheduleRequest body)
    {
        if (!Enum.TryParse<TelegramSummaryFrequency>(body.Frequency, out var frequency) || !Enum.IsDefined(frequency)) return null;
        if (!TimeOnly.TryParseExact(body.Time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)) return null;
        return new(frequency, body.Weekday, body.DayOfMonth, time.Hour * 60 + time.Minute);
    }

    /// <summary>Um nome desconhecido invalida o pedido inteiro: ninguém autoriza algo que o servidor não reconhece.</summary>
    private static IReadOnlyList<TelegramIndicator>? Indicators(IReadOnlyList<string>? names)
    {
        var known = Enum.GetNames<TelegramIndicator>();
        return names is { Count: > 0 } && names.All(known.Contains) ? names.Select(Enum.Parse<TelegramIndicator>).Distinct().Order().ToList() : null;
    }

    private static async Task<IResult> Run<T>(CurrentUser user, CancellationToken ct, Func<Guid, Task<TelegramSummaryResult<T>>> call)
    {
        if (await user.GetUserIdAsync(ct) is not { } userId) return ApiProblems.Unauthorized();
        var result = await call(userId);
        return result.Outcome switch
        {
            TelegramSummaryOutcome.Ok => Results.Ok(result.Value),
            TelegramSummaryOutcome.NotFound => ApiProblems.NotFound(),
            TelegramSummaryOutcome.InvalidSchedule => Invalid("schedule", "Escolha a frequência, o dia e o horário do aviso."),
            TelegramSummaryOutcome.ConsentRequired => Invalid("consentVersion", "Confirme que deseja receber o aviso com o conteúdo mostrado."),
            TelegramSummaryOutcome.InvalidIndicators => Invalid("indicators", "Escolha ao menos um valor para incluir."),
            TelegramSummaryOutcome.ValuesUnavailable => ApiProblems.Conflict("Defina uma conta principal para incluir valores no aviso.", "TELEGRAM_VALUES_UNAVAILABLE"),
            TelegramSummaryOutcome.WrongCode => Invalid("code", "Código incorreto. Confira a mensagem que o bot enviou."),
            TelegramSummaryOutcome.TooManyAttempts => Invalid("code", "Muitas tentativas incorretas. Gere um novo link para recomeçar."),
            TelegramSummaryOutcome.Unavailable => ApiProblems.Conflict("O aviso pelo Telegram não está configurado neste servidor.", "TELEGRAM_UNAVAILABLE"),
            TelegramSummaryOutcome.SentRecently => ApiProblems.Conflict("Um aviso acabou de sair ou ainda está na fila. Aguarde um minuto para enviar outro.", "TELEGRAM_SENT_RECENTLY"),
            TelegramSummaryOutcome.AlreadyActive => ApiProblems.Conflict("O aviso já está ativo. Cancele-o antes de vincular outra conversa.", "TELEGRAM_ALREADY_ACTIVE"),
            TelegramSummaryOutcome.NotAwaitingApproval => ApiProblems.Conflict("O pedido venceu ou ainda não foi aberto no Telegram.", "TELEGRAM_NOT_AWAITING"),
            _ => ApiProblems.Conflict("O aviso não está ativo.", "TELEGRAM_NOT_ACTIVE"),
        };
    }

    private static IResult Invalid(string field, string message) => ApiProblems.Validation(new Dictionary<string, string[]> { [field] = [message] });
}
