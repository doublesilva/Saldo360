using Saldo360.Domain.Common;

namespace Saldo360.Domain.Notifications;

public enum TelegramSummaryStatus { AwaitingChat, AwaitingApproval, Active, Revoked }
public enum TelegramSummaryFrequency { Daily, Weekly, Monthly }
public enum TelegramRevocationReason { User, Chat, ChatBlocked, TooManyAttempts, BotChanged }
public enum TelegramDeliveryStatus { Pending, Sending, Sent, Failed, Uncertain, Cancelled }

/// <summary>Seções do resumo que a pessoa pode autorizar. A ordem é a da mensagem. Gravadas pelo nome.</summary>
public enum TelegramIndicator { FinancialHealth, Budget, MonthClosing, OverdraftExit, Attention }

/// <summary>Quando enviar, no horário de Brasília. O dia do mês vai até 28 para existir em todos os meses.</summary>
public sealed record TelegramSummarySchedule(TelegramSummaryFrequency Frequency, int? Weekday, int? DayOfMonth, int MinuteOfDay)
{
    public const int MaxDayOfMonth = 28;
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById(BusinessCalendar.TimeZoneId);

    public bool IsValid => MinuteOfDay is >= 0 and < 24 * 60 && Frequency switch
    {
        TelegramSummaryFrequency.Daily => Weekday is null && DayOfMonth is null,
        TelegramSummaryFrequency.Weekly => Weekday is >= 0 and <= 6 && DayOfMonth is null,
        TelegramSummaryFrequency.Monthly => Weekday is null && DayOfMonth is >= 1 and <= MaxDayOfMonth,
        _ => false,
    };

    /// <summary>Primeiro envio estritamente depois do instante informado, em UTC.</summary>
    public DateTimeOffset NextAfter(DateTimeOffset instant)
    {
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, Zone).DateTime);
        for (; ; day = day.AddDays(1))
        {
            if (Frequency == TelegramSummaryFrequency.Weekly && (int)day.DayOfWeek != Weekday) continue;
            if (Frequency == TelegramSummaryFrequency.Monthly && day.Day != DayOfMonth) continue;
            var local = day.ToDateTime(TimeOnly.MinValue).AddMinutes(MinuteOfDay);
            var due = new DateTimeOffset(local, Zone.GetUtcOffset(local)).ToUniversalTime();
            if (due > instant) return due;
        }
    }
}

/// <summary>
/// Inscrição do orçamento no aviso pelo Telegram (FINUX-23), uma por orçamento. Só passa a valer com os dois lados confirmados: a conversa privada abre o link de uso
/// único e recebe um código; a pessoa digita esse código na área autenticada e consente. Cancelar apaga o identificador da conversa.
/// </summary>
public sealed class TelegramSummarySubscription : Entity
{
    public const int MaxCodeAttempts = 5;

    private TelegramSummarySubscription() { }
    public Guid WorkspaceId { get; private init; }
    public Guid UserId { get; private set; }
    public TelegramSummaryStatus Status { get; private set; }
    public string? ChallengeHash { get; private set; }
    public string? CodeHash { get; private set; }
    public DateTimeOffset? ChallengeExpiresAt { get; private set; }
    public int CodeAttempts { get; private set; }
    /// <summary>Identificador da conversa, cifrado. Nunca sai pela API nem vai para os registros.</summary>
    public string? ProtectedChatId { get; private set; }
    public TelegramSummaryFrequency Frequency { get; private set; }
    public int? Weekday { get; private set; }
    public int? DayOfMonth { get; private set; }
    public int MinuteOfDay { get; private set; }
    public DateTimeOffset? ConsentedAt { get; private set; }
    public int? ConsentVersion { get; private set; }
    /// <summary>Consentimento separado para valores: quais indicadores, de qual conta e com qual versão do conteúdo. Nulos = mensagem sem valores.</summary>
    public string? ValuesIndicators { get; private set; }
    public Guid? ValuesAccountId { get; private set; }
    public DateTimeOffset? ValuesConsentedAt { get; private set; }
    public int? ValuesConsentVersion { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }
    public TelegramRevocationReason? RevokedReason { get; private set; }
    public DateTimeOffset? NextRunAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private init; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public uint Version { get; private set; }

    public TelegramSummarySchedule Schedule => new(Frequency, Weekday, DayOfMonth, MinuteOfDay);

    /// <summary>Um nome de uma versão anterior do conteúdo é ignorado: ela já está suspensa até novo consentimento.</summary>
    public IReadOnlyList<TelegramIndicator> Indicators => ValuesIndicators is null ? []
        : ValuesIndicators.Split(',').Where(name => Enum.IsDefined(typeof(TelegramIndicator), name)).Select(Enum.Parse<TelegramIndicator>).ToList();

    public static TelegramSummarySubscription Create(Guid workspaceId, Guid userId, TelegramSummarySchedule schedule, string challengeHash, DateTimeOffset expiresAt, DateTimeOffset now)
    {
        var subscription = new TelegramSummarySubscription { WorkspaceId = workspaceId, CreatedAt = now };
        subscription.StartLink(userId, schedule, challengeHash, expiresAt, now);
        return subscription;
    }

    public void StartLink(Guid userId, TelegramSummarySchedule schedule, string challengeHash, DateTimeOffset expiresAt, DateTimeOffset now)
    {
        if (Status == TelegramSummaryStatus.Active) throw new InvalidOperationException("Cancele o vínculo atual antes de criar outro.");
        Clear();
        UserId = userId;
        Apply(schedule);
        (Status, ChallengeHash, ChallengeExpiresAt) = (TelegramSummaryStatus.AwaitingChat, challengeHash, expiresAt);
        (RevokedAt, RevokedReason, UpdatedAt) = (null, null, now);
    }

    public bool ChallengeIsLive(DateTimeOffset now) => ChallengeExpiresAt > now && Status is TelegramSummaryStatus.AwaitingChat or TelegramSummaryStatus.AwaitingApproval;

    /// <summary>A conversa abriu o link: ele deixa de valer e a aprovação passa a depender do código enviado a ela.</summary>
    public void AttachChat(string protectedChatId, string codeHash, DateTimeOffset expiresAt, DateTimeOffset now)
    {
        if (Status != TelegramSummaryStatus.AwaitingChat || !ChallengeIsLive(now)) throw new InvalidOperationException("O link não está mais válido.");
        (Status, ProtectedChatId, CodeHash, ChallengeHash) = (TelegramSummaryStatus.AwaitingApproval, protectedChatId, codeHash, null);
        (ChallengeExpiresAt, CodeAttempts, UpdatedAt) = (expiresAt, 0, now);
    }

    public bool Approve(string codeHash, int consentVersion, DateTimeOffset now)
    {
        if (Status != TelegramSummaryStatus.AwaitingApproval || !ChallengeIsLive(now)) throw new InvalidOperationException("O código não está mais válido.");
        UpdatedAt = now;
        if (!string.Equals(CodeHash, codeHash, StringComparison.Ordinal))
        {
            if (++CodeAttempts >= MaxCodeAttempts) Revoke(TelegramRevocationReason.TooManyAttempts, now);
            return false;
        }
        (Status, CodeHash, ChallengeExpiresAt, CodeAttempts) = (TelegramSummaryStatus.Active, null, null, 0);
        (ConsentedAt, ConsentVersion, NextRunAt) = (now, consentVersion, Schedule.NextAfter(now));
        return true;
    }

    public void Reschedule(TelegramSummarySchedule schedule, DateTimeOffset now)
    {
        if (Status != TelegramSummaryStatus.Active) throw new InvalidOperationException("Só um vínculo ativo tem agenda.");
        Apply(schedule);
        (NextRunAt, UpdatedAt) = (Schedule.NextAfter(now), now);
    }

    public void AllowValues(IReadOnlyCollection<TelegramIndicator> indicators, Guid accountId, int consentVersion, DateTimeOffset now)
    {
        if (Status != TelegramSummaryStatus.Active) throw new InvalidOperationException("Só um vínculo ativo pode levar valores.");
        if (indicators.Count == 0 || indicators.Any(i => !Enum.IsDefined(i))) throw new ArgumentException("Escolha os indicadores.", nameof(indicators));
        (ValuesIndicators, ValuesAccountId) = (string.Join(',', indicators.Distinct().Order()), accountId);
        (ValuesConsentedAt, ValuesConsentVersion, UpdatedAt) = (now, consentVersion, now);
    }

    public void RemoveValues(DateTimeOffset now)
    {
        ClearValues();
        UpdatedAt = now;
    }

    public void Advance(DateTimeOffset now) => (NextRunAt, UpdatedAt) = (Schedule.NextAfter(now), now);

    public void Revoke(TelegramRevocationReason reason, DateTimeOffset now)
    {
        if (Status == TelegramSummaryStatus.Revoked) return;
        Clear();
        (Status, RevokedAt, RevokedReason, UpdatedAt) = (TelegramSummaryStatus.Revoked, now, reason, now);
    }

    private void Apply(TelegramSummarySchedule schedule)
    {
        if (!schedule.IsValid) throw new ArgumentException("Agenda inválida.", nameof(schedule));
        (Frequency, Weekday, DayOfMonth, MinuteOfDay) = (schedule.Frequency, schedule.Weekday, schedule.DayOfMonth, schedule.MinuteOfDay);
    }

    private void Clear()
    {
        (ChallengeHash, CodeHash, ChallengeExpiresAt, CodeAttempts, ProtectedChatId) = (null, null, null, 0, null);
        (ConsentedAt, ConsentVersion, NextRunAt) = (null, null, null);
        ClearValues();
    }

    private void ClearValues() => (ValuesIndicators, ValuesAccountId, ValuesConsentedAt, ValuesConsentVersion) = (null, null, null, null);
}

/// <summary>
/// Uma entrega na fila: única por inscrição, janela e versão do conteúdo. Não guarda o texto nem a conversa. <c>Uncertain</c> = o Telegram pode ter recebido; por isso
/// não se repete sozinha.
/// </summary>
public sealed class TelegramSummaryDelivery : Entity
{
    public const int DiagnosticMaxLength = 40;

    private TelegramSummaryDelivery() { }
    public Guid WorkspaceId { get; private init; }
    public Guid SubscriptionId { get; private init; }
    public DateTimeOffset DueAt { get; private init; }
    public int ContentVersion { get; private init; }
    /// <summary>Versão do conteúdo com valores usada na última tentativa; nulo = a mensagem saiu sem valores.</summary>
    public int? ValuesVersion { get; private set; }
    public TelegramDeliveryStatus Status { get; private set; }
    public int Attempts { get; private set; }
    public DateTimeOffset? NextAttemptAt { get; private set; }
    public DateTimeOffset? StartedAt { get; private set; }
    public DateTimeOffset? FinishedAt { get; private set; }
    public string? Diagnostic { get; private set; }
    public DateTimeOffset CreatedAt { get; private init; }
    public uint Version { get; private set; }

    public static TelegramSummaryDelivery Queue(TelegramSummarySubscription subscription, DateTimeOffset dueAt, int contentVersion, DateTimeOffset now) => new()
    {
        WorkspaceId = subscription.WorkspaceId, SubscriptionId = subscription.Id, DueAt = dueAt, ContentVersion = contentVersion,
        Status = TelegramDeliveryStatus.Pending, NextAttemptAt = now, CreatedAt = now,
    };

    public void Start(int? valuesVersion, DateTimeOffset now)
    {
        if (Status != TelegramDeliveryStatus.Pending) throw new InvalidOperationException("A entrega não está pendente.");
        (Status, StartedAt, NextAttemptAt, Attempts, ValuesVersion) = (TelegramDeliveryStatus.Sending, now, null, Attempts + 1, valuesVersion);
    }

    public void Retry(DateTimeOffset nextAttemptAt, string diagnostic) => (Status, NextAttemptAt, Diagnostic) = (TelegramDeliveryStatus.Pending, nextAttemptAt, diagnostic);

    public void Finish(TelegramDeliveryStatus status, string? diagnostic, DateTimeOffset now) =>
        (Status, Diagnostic, FinishedAt, NextAttemptAt) = (status, diagnostic, now, null);
}
