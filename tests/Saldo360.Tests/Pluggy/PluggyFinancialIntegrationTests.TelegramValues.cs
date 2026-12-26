using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Saldo360.Application.Dashboard.Overview;
using Saldo360.Application.Dashboard.PlanActual;
using Saldo360.Application.MonthlyPlan;
using Saldo360.Application.Notifications;
using Saldo360.Domain.Notifications;

namespace Saldo360.Tests.Pluggy;

/// <summary>FINUX-23, parte 2: a mensagem leva os mesmos valores da Visão Geral e deixa de fora o que não tem cobertura completa.</summary>
public sealed partial class PluggyFinancialIntegrationTests
{
    [Fact]
    public async Task TelegramValues_AreTheOnesInTheOverview_AndIncompleteOnesStayOut()
    {
        var p = await ArrangeCashPairAsync("t-telegram-valores", 200m);
        await SetOpeningAsync(p.C, p.PersonalAccount, "Conta Sigilosa", "PF", 1000m);
        Assert.Equal(HttpStatusCode.OK, (await Send(p.C.Client, HttpMethod.Put, $"/api/financial-workspaces/{p.C.Workspace}/accounts/{p.PersonalAccount}/primary", p.C.Session, null)).StatusCode);

        using var scope = Factory.Services.CreateScope();
        Guid owner;
        await using (var db = Db()) owner = (await db.FinancialWorkspaces.FindAsync(p.C.Workspace))!.OwnerUserId;
        var data = (await scope.ServiceProvider.GetRequiredService<DashboardOverviewService>().GetAsync(p.C.Workspace, owner, null, PlanActualScopes.Primary, null, default)).Value!;
        var indicators = Enum.GetValues<TelegramIndicator>();
        var actual = (await scope.ServiceProvider.GetRequiredService<TelegramValuesComposer>().ComposeAsync(p.C.Workspace, owner, "Teste Silva", indicators, default))!;
        Assert.Equal(p.PersonalAccount, actual.AccountId);
        Assert.Empty(actual.Included); // aqui a sincronização não é conhecida e a posição simulada do banco é antiga
        Assert.Equal(indicators, actual.Omitted);

        // Cobertura completa: cada linha repete um campo da Visão Geral.
        var today = data.AsOf;
        var group = new BudgetGroupDto("Cards", "Complete", "100.00", "0.00", "0.00", "0.00", "150.50", null, "50.50", null, "0.0", "150.5", "Exceeded", []);
        var decision = data.Decision! with
        {
            SnapshotConsistent = true,
            Context = data.Decision.Context with { BankObservedAt = data.Quality!.CalculatedAt.AddHours(-47) },
            Verdict = data.Decision.Verdict! with { State = "CoveredWithCredit", Quality = "Confirmed", QualityReasons = [], WithoutInferredState = null, HasOverdraftLimit = true },
            Commitments = data.Decision.Commitments with { Reliability = "Complete", Overdue = "10.00" },
            Recovery = data.Decision.Recovery with { State = "Fixed", Target = "1000.00", Band = "Attention" },
        };
        var plan = data.PlanActual! with
        {
            SnapshotConsistent = true, Coverage = data.PlanActual.Coverage with { Complete = true },
            Overdraft = data.PlanActual.Overdraft with { UsedLatest = "300.00", ProjectedRecovery = "1234.50", ProjectedRecoveryFromNow = "-20.00" },
            Sync = new(true, 12, null, null, true, false, "Completed", null, []),
        };
        var complete = data with
        {
            Decision = decision, PlanActual = plan,
            PfBudgetControl = data.PfBudgetControl! with
            {
                State = "Complete", Total = data.PfBudgetControl.Total with { Status = "Exceeded", ProjectedPercent = "120.4" },
                Cards = group, OutsideCards = group with { Key = "OutsideCards", Status = "WithinBudget", ProjectedPercent = "98.5" },
            },
            Commitments = data.Commitments with
            {
                State = "Complete", Upcoming = new(1, "5.00", [new(Guid.NewGuid(), "PlannedTransaction", "Despesa Sigilosa", today.AddDays(9), "5.00", "Conta Sigilosa", 9)]),
                CardPayments = new("Complete", "7.00", "0.00", 0, [new(Guid.NewGuid(), "Cartão Sigiloso", "PF", "2027-01", today.AddDays(4), 4, "7.00", "0.00", "7.00", "Confirmed", "Unpaid")]),
            },
        };
        var outlook = new OverdraftOutlookDto(p.PersonalAccount, 12, new("2027-09", "2027-04", "900.00"), new(null, "2027-04", "950.00"), "Applied", [], "0.00", true);
        var morning = new DateTimeOffset(2026, 12, 26, 11, 0, 0, TimeSpan.Zero);
        TelegramValuesMessage Build(DashboardOverviewDto from, OverdraftOutlookDto? exit, string? name = "Teste Silva", DateTimeOffset? now = null, string? url = "https://app.example.test") =>
            TelegramValuesComposer.Compose(from, exit, indicators, name, url, now ?? morning)!;

        var full = Build(complete, outlook);
        Assert.Equal($"""
            ☀️ Bom dia, Teste!
            📅 Sábado, 26 de dezembro

            🔴 Saúde financeira — Crítica
            Ainda existe dependência do cheque especial.

            📊 Orçamento mensal
            • 🔴 Geral — 120,4%
            • 🔴 Cartões — 150,5%
            • 🟢 Fora dos cartões — 98,5%

            📈 Fechamento projetado
            • 🟢 Recuperação no mês — +R$ 1.234,50
            • 🔴 Até o fechamento — −R$ 20,00 em relação ao saldo atual
            • 🟠 Recuperação abaixo da meta

            🎯 Saída do cheque especial
            • Previsão — Setembro/2027
            • Gastando até as metas — sem saída nos próximos 12 meses

            📅 Atenção para hoje
            • 🔴 Existem pagamentos vencidos.
            • Próximo compromisso em {today.AddDays(4):dd'/'MM}.
            """.ReplaceLineEndings("\n"), full.Text.Replace('\u00A0', ' '));
        Assert.Empty(full.Omitted);
        Assert.Equal([new TelegramButton("Ver pendências", "https://app.example.test/agenda"), new TelegramButton("Abrir Saldo360", "https://app.example.test")], full.Buttons);

        // Saudação pelo horário de Brasília; um e-mail no lugar do nome não segue; sem endereço, sem botões.
        Assert.StartsWith("🌤️ Boa tarde!\n", Build(complete, outlook, "pessoa@example.test", morning.AddHours(6)).Text);
        Assert.StartsWith("🌙 Boa noite!\n📅 Sábado, 26 de dezembro", Build(complete, outlook, null, morning.AddHours(15)).Text);
        Assert.Empty(Build(complete, outlook, url: null).Buttons);

        // Sem uso do cheque especial, a saída não se aplica; usando sem cenário, falta dado.
        var none = outlook with { Known = null, Targets = null };
        var free = Build(complete with { PlanActual = plan with { Overdraft = plan.Overdraft with { UsedLatest = "0.00" } } }, none);
        Assert.DoesNotContain("cheque especial\n• Previsão", free.Text);
        Assert.Empty(free.Omitted);
        Assert.Equal([TelegramIndicator.OverdraftExit], Build(complete, none).Omitted);

        // Só receita estimada: a projeção segue, com o aviso.
        var estimated = Build(complete with { Decision = decision with
        {
            Verdict = decision.Verdict! with { State = "Covered", Quality = "Preliminary", WithoutInferredState = "CoveredWithCredit" }, Coverage = decision.Coverage with { Reliability = "Complete" },
        } }, outlook);
        Assert.Contains("🟠 Saúde financeira — Atenção\nOs compromissos do mês estão cobertos.\nA previsão depende de receitas estimadas.", estimated.Text);
        Assert.Contains("• Inclui receitas estimadas.", estimated.Text);

        // Projeção com ressalvas ou cobertura parcial: ficam só as seções que não dependem dela.
        foreach (var partial in new[]
        {
            complete with { Decision = decision with { Verdict = decision.Verdict! with { Quality = "Preliminary", QualityReasons = ["PositionsInconsistent"] } } },
            complete with { PlanActual = plan with { Coverage = plan.Coverage with { Complete = false } } },
        })
        {
            var message = Build(partial, outlook);
            Assert.Equal([TelegramIndicator.Budget, TelegramIndicator.Attention], message.Included);
            Assert.EndsWith("Fora desta mensagem, por dados incompletos ou desatualizados: saúde financeira, fechamento projetado, saída do cheque especial.", message.Text);
            Assert.DoesNotContain("R$", message.Text);
        }

        // Sincronização atrasada ou desconhecida, ou saldo antigo trazido por uma sincronização recente: nenhuma seção.
        foreach (var stale in new[]
        {
            complete with { PlanActual = plan with { Sync = plan.Sync! with { Stale = true } } },
            complete with { PlanActual = plan with { Sync = null } },
            complete with { Decision = decision with { Context = decision.Context with { BankObservedAt = data.Quality.CalculatedAt.AddHours(-49) } } },
        })
        {
            var message = Build(stale, outlook);
            Assert.Empty(message.Included);
            Assert.Equal(["Abrir Saldo360"], message.Buttons.Select(b => b.Label));
        }
    }
}
