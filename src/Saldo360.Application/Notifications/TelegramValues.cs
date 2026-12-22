using System.Globalization;
using Saldo360.Application.Dashboard.Overview;
using Saldo360.Application.Dashboard.PlanActual;
using Saldo360.Domain.Common;
using Saldo360.Domain.Notifications;

namespace Saldo360.Application.Notifications;

/// <summary>Resumo com valores já montado. <c>Included</c>/<c>Omitted</c> dizem o que entrou e o que ficou de fora por dado incompleto ou desatualizado.</summary>
public sealed record TelegramValuesMessage(Guid AccountId, string Text, IReadOnlyList<TelegramIndicator> Included, IReadOnlyList<TelegramIndicator> Omitted);

/// <summary>
/// FINUX-23, parte 2: leva à mensagem os MESMOS campos que a Visão Geral mostra para a conta principal no mês corrente. Nada é recalculado aqui. Um indicador só entra
/// com a cobertura completa e a sincronização em dia; senão, a mensagem diz que ele ficou de fora. O nome da conta nunca segue.
/// </summary>
public sealed class TelegramValuesComposer(DashboardOverviewService overview, TelegramOptions options)
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById(BusinessCalendar.TimeZoneId);

    /// <summary>Uma sincronização recente ainda pode trazer um saldo antigo do banco: a posição informada também precisa ser recente.</summary>
    public static readonly TimeSpan MaxBankPositionAge = TimeSpan.FromHours(48);

    /// <summary>Nulo quando não há conta principal ou a Visão Geral não pôde ser lida.</summary>
    public async Task<TelegramValuesMessage?> ComposeAsync(Guid workspaceId, Guid userId, IReadOnlyList<TelegramIndicator> indicators, CancellationToken ct)
    {
        var result = await overview.GetAsync(workspaceId, userId, null, PlanActualScopes.Primary, null, ct);
        return result is { Access: PlanActualAccess.Allowed, Value: { } data } ? Compose(data, indicators, options.SafeAppUrl) : null;
    }

    public static TelegramValuesMessage? Compose(DashboardOverviewDto data, IReadOnlyList<TelegramIndicator> indicators, string? appUrl)
    {
        if (data.ScopeKind != PlanActualScopes.Primary || data.ScopeAccountId is not { } account) return null;
        var lines = new List<string>();
        var (included, omitted) = (new List<TelegramIndicator>(), new List<TelegramIndicator>());
        foreach (var indicator in indicators.Distinct().Order())
        {
            if (Line(data, indicator) is { } line) { lines.Add(line); included.Add(indicator); }
            else omitted.Add(indicator);
        }

        var text = new List<string>();
        if (included.Count == 0) text.Add("Seu resumo do Saldo360 está disponível.");
        else
        {
            text.Add("Resumo do Saldo360: conta principal" + (data.Quality is { } quality ? $"\nCalculado em {When(quality.CalculatedAt)}." : ""));
            text.Add(string.Join("\n", lines));
        }
        if (omitted.Count > 0) text.Add($"Fora desta mensagem, por dados incompletos ou desatualizados: {string.Join(", ", omitted.Select(Label))}.");
        text.Add(TelegramSummaryContent.OpenApp(appUrl));
        text.Add(TelegramSummaryContent.HowToCancel);
        return new(account, string.Join("\n\n", text), included, omitted);
    }

    private static string Label(TelegramIndicator indicator) => indicator switch
    {
        TelegramIndicator.BankBalance => "saldo no banco",
        TelegramIndicator.MinimumBalance => "menor saldo previsto",
        TelegramIndicator.ProjectedClosing => "saldo projetado no fim do mês",
        _ => "disponível para gastar à vista",
    };

    private static string? Line(DashboardOverviewDto data, TelegramIndicator indicator)
    {
        // Sem sincronização em dia e posição recente do banco, nenhum valor descreve a situação de hoje.
        if (data is not { Decision: { Context.BankObservedAt: { } observedAt } decision, PlanActual: { Sync: { Stale: false } } plan, Quality: { } quality }) return null;
        if (quality.CalculatedAt - observedAt > MaxBankPositionAge) return null;
        var context = decision.Context;
        var projection = decision is { SnapshotConsistent: true, Verdict.Quality: "Confirmed" } && plan is { SnapshotConsistent: true, Coverage.Complete: true };
        return indicator switch
        {
            TelegramIndicator.BankBalance when context.BankBalance is { } bank => $"Saldo no banco: {Money(bank)} (em {When(observedAt)})",
            TelegramIndicator.MinimumBalance when projection && decision.Verdict is { MinimumBalance: { } minimum, MinimumDate: { } day } => $"Menor saldo previsto no mês: {Money(minimum)}, em {Day(day)}",
            TelegramIndicator.ProjectedClosing when projection && plan.Situation is { ProjectedClosing: { } closing } => $"Saldo projetado no fim do mês: {Money(closing)}",
            TelegramIndicator.OwnFunds when projection && decision.SafeMargin is { State: "Calculated", OwnFundsAmount: { } own } => $"Disponível para gastar à vista: {Money(own)}",
            _ => null,
        };
    }

    private static string Money(string value)
    {
        var amount = decimal.Parse(value, NumberStyles.Number, CultureInfo.InvariantCulture);
        return (amount < 0m ? "-R$ " : "R$ ") + Math.Abs(amount).ToString("N2", CultureInfo.GetCultureInfo("pt-BR"));
    }

    private static string Day(DateOnly day) => day.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
    private static string When(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, Zone).ToString("dd/MM/yyyy 'às' HH:mm", CultureInfo.InvariantCulture);
}
