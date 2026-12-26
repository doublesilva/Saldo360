using System.Globalization;
using Saldo360.Application.Dashboard.Overview;
using Saldo360.Application.Dashboard.PlanActual;
using Saldo360.Application.MonthlyPlan;
using Saldo360.Domain.Common;
using Saldo360.Domain.Notifications;

namespace Saldo360.Application.Notifications;

/// <summary>Resumo já montado. <c>Omitted</c>: seções fora da mensagem por dado incompleto ou desatualizado; a que não se aplica (ex.: saída do cheque especial sem uso dele) não aparece em nenhuma.</summary>
public sealed record TelegramValuesMessage(Guid AccountId, string Text, IReadOnlyList<TelegramIndicator> Included, IReadOnlyList<TelegramIndicator> Omitted, IReadOnlyList<TelegramButton> Buttons);

/// <summary>
/// FINUX-23: leva à mensagem os MESMOS campos que a Visão Geral mostra para a conta principal no mês corrente; aqui só há texto, nenhum cálculo. Uma seção só entra com a
/// cobertura completa e a sincronização em dia; senão, a mensagem diz que ela ficou de fora. Nomes de conta, cartão ou lançamento nunca seguem; o primeiro nome da pessoa, sim.
/// </summary>
public sealed class TelegramValuesComposer(DashboardOverviewService overview, MonthlyPlanService plans, TelegramOptions options, TimeProvider clock)
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById(BusinessCalendar.TimeZoneId);
    private static readonly CultureInfo Portuguese = CultureInfo.GetCultureInfo("pt-BR");

    /// <summary>Uma sincronização recente ainda pode trazer um saldo antigo do banco: a posição informada também precisa ser recente.</summary>
    public static readonly TimeSpan MaxBankPositionAge = TimeSpan.FromHours(48);

    /// <summary>Nulo quando não há conta principal ou a Visão Geral não pôde ser lida.</summary>
    public async Task<TelegramValuesMessage?> ComposeAsync(Guid workspaceId, Guid userId, string? displayName, IReadOnlyList<TelegramIndicator> indicators, CancellationToken ct)
    {
        var result = await overview.GetAsync(workspaceId, userId, null, PlanActualScopes.Primary, null, ct);
        if (result is not { Access: PlanActualAccess.Allowed, Value: { ScopeAccountId: { } account } data }) return null;
        var outlook = indicators.Contains(TelegramIndicator.OverdraftExit) ? (await plans.OverdraftOutlookAsync(workspaceId, userId, account, ct)).Value : null;
        return Compose(data, outlook, indicators, displayName, options.SafeAppUrl, clock.GetUtcNow());
    }

    public static TelegramValuesMessage? Compose(DashboardOverviewDto data, OverdraftOutlookDto? outlook, IReadOnlyList<TelegramIndicator> indicators, string? displayName, string? appUrl, DateTimeOffset now)
    {
        if (data.ScopeKind != PlanActualScopes.Primary || data.ScopeAccountId is not { } account) return null;
        var text = new List<string> { Greeting(displayName, TimeZoneInfo.ConvertTime(now, Zone)) };
        var (included, omitted) = (new List<TelegramIndicator>(), new List<TelegramIndicator>());
        foreach (var indicator in indicators.Distinct().Order())
        {
            if (Section(data, outlook, indicator) is not { } lines) omitted.Add(indicator);
            else if (lines.Count > 0) { text.Add(string.Join("\n", lines)); included.Add(indicator); }
        }
        if (omitted.Count > 0) text.Add($"Fora desta mensagem, por dados incompletos ou desatualizados: {string.Join(", ", omitted.Select(Label))}.");

        var buttons = new List<TelegramButton>();
        if (appUrl is not null)
        {
            if (included.Contains(TelegramIndicator.Attention) && HasOverdue(data)) buttons.Add(new("Ver pendências", $"{appUrl}/agenda"));
            buttons.Add(new("Abrir Saldo360", appUrl));
        }
        return new(account, string.Join("\n\n", text), included, omitted, buttons);
    }

    private static string Greeting(string? displayName, DateTimeOffset local)
    {
        var (icon, greeting) = local.Hour switch { >= 5 and < 12 => ("☀️", "Bom dia"), >= 12 and < 18 => ("🌤️", "Boa tarde"), _ => ("🌙", "Boa noite") };
        // Só um primeiro nome simples: o campo vem do provedor de identidade e pode trazer um e-mail ou outro texto.
        var first = displayName?.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        var name = first is { Length: <= 40 } && first.All(c => char.IsLetter(c) || c is '-' or '\'') ? $", {first}" : "";
        var date = local.ToString("dddd, d 'de' MMMM", Portuguese);
        return $"{icon} {greeting}{name}!\n📅 {char.ToUpper(date[0], Portuguese)}{date[1..]}";
    }

    private static string Label(TelegramIndicator indicator) => indicator switch
    {
        TelegramIndicator.FinancialHealth => "saúde financeira",
        TelegramIndicator.Budget => "orçamento mensal",
        TelegramIndicator.MonthClosing => "fechamento projetado",
        TelegramIndicator.OverdraftExit => "saída do cheque especial",
        _ => "atenção para hoje",
    };

    /// <summary>Nulo = falta dado confiável; vazio = a seção não se aplica.</summary>
    private static List<string>? Section(DashboardOverviewDto data, OverdraftOutlookDto? outlook, TelegramIndicator indicator)
    {
        // Sem sincronização em dia e posição recente do banco, nada descreve a situação de hoje.
        if (data is not { Decision: { Context.BankObservedAt: { } observedAt, Verdict: { } verdict } decision, PlanActual: { Sync: { Stale: false } } plan, Quality: { } quality }) return null;
        if (quality.CalculatedAt - observedAt > MaxBankPositionAge) return null;
        if (!decision.SnapshotConsistent || !plan.SnapshotConsistent) return null;
        if (indicator == TelegramIndicator.Budget) return Budget(data.PfBudgetControl);
        if (indicator == TelegramIndicator.Attention) return Attention(data, decision);
        // Receita estimada não é dado faltando: a projeção entra, e a mensagem diz que depende dela.
        var estimated = verdict is { Quality: "Preliminary", QualityReasons.Count: 0, WithoutInferredState: not null } && decision.Coverage.Reliability == "Complete";
        if (!plan.Coverage.Complete || verdict.Quality != "Confirmed" && !estimated) return null;
        return indicator switch
        {
            TelegramIndicator.FinancialHealth => Health(verdict, estimated),
            TelegramIndicator.MonthClosing => Closing(plan, decision.Recovery, estimated),
            _ => Exit(plan, outlook),
        };
    }

    private static List<string>? Health(DecisionVerdictDto verdict, bool estimated)
    {
        var (level, reason) = verdict.State switch
        {
            "Insufficient" => ("🔴 Saúde financeira — Crítica", verdict.HasOverdraftLimit ? "O saldo previsto passa do limite do cheque especial." : "O saldo previsto não cobre os pagamentos."),
            "CoveredWithCredit" => ("🔴 Saúde financeira — Crítica", "Ainda existe dependência do cheque especial."),
            "Covered" when estimated => ("🟠 Saúde financeira — Atenção", "Os compromissos do mês estão cobertos."),
            "Covered" => ("🟢 Saúde financeira — Estável", "Os compromissos do mês estão cobertos."),
            _ => (null, ""),
        };
        if (level is null) return null;
        return estimated ? [level, reason, "A previsão depende de receitas estimadas."] : [level, reason];
    }

    private static List<string>? Budget(BudgetControlDto? control)
    {
        if (control is not { State: "Complete" or "Partial" }) return null;
        var lines = new List<string> { "📊 Orçamento mensal" };
        void Add(string label, string status, string? percent) => lines.Add(status == "NoTarget" ? $"• ⚪ {label} — sem meta definida"
            : $"• {(status == "Exceeded" ? "🔴" : "🟢")} {label} — {(percent is null ? "meta zero" : percent.Replace('.', ',') + "%")}");
        Add("Geral", control.Total.Status, control.Total.ProjectedPercent);
        if (control.Cards.State != "NoCards") Add("Cartões", control.Cards.Status, control.Cards.ProjectedPercent);
        Add("Fora dos cartões", control.OutsideCards.Status, control.OutsideCards.ProjectedPercent);
        if (control.State == "Partial") lines.Add("• Dado parcial: os percentuais podem mudar.");
        return lines;
    }

    private static List<string>? Closing(PlanActualDashboardDto plan, DecisionRecoveryDto recovery, bool estimated)
    {
        var lines = new List<string> { "📈 Fechamento projetado" };
        if (plan.Overdraft is { ProjectedRecovery: { } recovered, ProjectedRecoveryFromNow: { } fromNow })
        {
            lines.Add($"• {Sign(recovered)} Recuperação no mês — {Signed(recovered)}");
            lines.Add($"• {Sign(fromNow)} Até o fechamento — {Signed(fromNow)} em relação ao saldo atual");
            if (recovery is { State: "Fixed" or "Provisional", Target: not null })
            {
                if (recovery.Band is "Met" or "Exceeded") lines.Add("• 🟢 Recuperação dentro da meta");
                else if (recovery.Band is "Attention" or "Critical") lines.Add("• 🟠 Recuperação abaixo da meta");
            }
        }
        else if (plan.Situation.ProjectedClosing is { } closing) lines.Add($"• {Sign(closing)} Saldo no fim do mês — {(Amount(closing) < 0m ? "−" : "")}{Reais(closing)}");
        else return null;
        if (estimated) lines.Add("• Inclui receitas estimadas.");
        return lines;
    }

    private static List<string>? Exit(PlanActualDashboardDto plan, OverdraftOutlookDto? outlook)
    {
        if (outlook is null) return null;
        // Sem cenário: a conta não usa o cheque especial no horizonte, ou falta saldo para saber.
        if (outlook.Known is not { } known) return plan.Overdraft.UsedLatest is { } used && Amount(used) > 0m ? null : [];
        var lines = new List<string> { "🎯 Saída do cheque especial", $"• Previsão — {Month(known.ExitMonth, outlook.HorizonMonths)}" };
        // A previsão conta só o que já é conhecido. Se gastar até as metas muda o resultado, omitir isso daria uma data otimista.
        if (outlook.Targets is { } targets && targets.ExitMonth != known.ExitMonth) lines.Add($"• Gastando até as metas — {Month(targets.ExitMonth, outlook.HorizonMonths)}");
        return lines;
    }

    private static List<string>? Attention(DashboardOverviewDto data, FinancialDecisionDto decision)
    {
        if (decision.Commitments.Reliability != "Complete" || data.Commitments is not { State: "Complete", CardPayments: { State: "Complete" } cards } commitments) return null;
        var lines = new List<string> { "📅 Atenção para hoje" };
        if (HasOverdue(data)) lines.Add("• 🔴 Existem pagamentos vencidos.");
        var next = commitments.Upcoming.Items.Select(i => i.Date).Concat(cards.Items.Where(c => c.Due >= data.AsOf && Amount(c.Remaining) > 0m).Select(c => c.Due)).Order().Cast<DateOnly?>().FirstOrDefault();
        lines.Add(next is not { } day ? $"• Nenhum compromisso nos próximos {commitments.HorizonDays} dias."
            : day == data.AsOf ? "• 🟠 Há compromisso que vence hoje." : $"• Próximo compromisso em {day.ToString("dd/MM", CultureInfo.InvariantCulture)}.");
        return lines;
    }

    private static bool HasOverdue(DashboardOverviewDto data) => data.Decision is { } decision && Amount(decision.Commitments.Overdue) > 0m;

    private static decimal Amount(string value) => decimal.Parse(value, NumberStyles.Number, CultureInfo.InvariantCulture);
    private static string Sign(string value) => Amount(value) < 0m ? "🔴" : "🟢";
    private static string Reais(string value) => "R$\u00A0" + Math.Abs(Amount(value)).ToString("N2", Portuguese);
    private static string Signed(string value) => (Amount(value) switch { < 0m => "−", > 0m => "+", _ => "" }) + Reais(value);

    private static string Month(string? key, int horizon)
    {
        if (key is null) return $"sem saída nos próximos {horizon} meses";
        var name = DateOnly.ParseExact(key + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture).ToString("MMMM/yyyy", Portuguese);
        return char.ToUpper(name[0], Portuguese) + name[1..];
    }
}
