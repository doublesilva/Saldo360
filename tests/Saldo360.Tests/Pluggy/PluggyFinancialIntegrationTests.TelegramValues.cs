using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Saldo360.Application.Dashboard.Overview;
using Saldo360.Application.Dashboard.PlanActual;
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
        var actual = (await scope.ServiceProvider.GetRequiredService<TelegramValuesComposer>().ComposeAsync(p.C.Workspace, owner, indicators, default))!;
        Assert.Equal(p.PersonalAccount, actual.AccountId);
        Assert.Empty(actual.Included); // aqui a sincronização não é conhecida e a posição simulada do banco é antiga
        Assert.Equal("1500.75", data.Decision!.Context.BankBalance);

        // Cobertura completa: os quatro valores saem iguais aos campos da Visão Geral.
        var decision = data.Decision with
        {
            SnapshotConsistent = true,
            Context = data.Decision.Context with { BankObservedAt = data.Quality!.CalculatedAt.AddHours(-47) },
            Verdict = data.Decision.Verdict! with { Quality = "Confirmed", MinimumBalance = "-1234.56", MinimumDate = new DateOnly(2026, 12, 28) },
            SafeMargin = data.Decision.SafeMargin with { State = "Calculated", OwnFundsAmount = "0.00" },
        };
        var plan = data.PlanActual! with
        {
            SnapshotConsistent = true, Coverage = data.PlanActual.Coverage with { Complete = true }, Situation = data.PlanActual.Situation with { ProjectedClosing = "1234567.80" },
            Sync = new(true, 12, null, null, true, false, "Completed", null, []),
        };
        var complete = data with { Decision = decision, PlanActual = plan };
        var full = TelegramValuesComposer.Compose(complete, indicators, "https://app.example.test")!;
        Assert.Empty(full.Omitted);
        Assert.StartsWith("Resumo do Saldo360: conta principal\nCalculado em ", full.Text);
        Assert.Contains("\n\nSaldo no banco: R$ 1.500,75 (em ", full.Text);
        Assert.DoesNotContain("Sigilosa", full.Text);
        Assert.Contains("Menor saldo previsto no mês: -R$ 1.234,56, em 28/12/2026\nSaldo projetado no fim do mês: R$ 1.234.567,80\nDisponível para gastar à vista: R$ 0,00\n\nAbra o aplicativo para ver: https://app.example.test\n\nPara cancelar, envie /parar.", full.Text);

        // Projeção preliminar ou cobertura parcial: só o saldo observado no banco segue.
        foreach (var partial in new[]
        {
            complete with { Decision = decision with { Verdict = decision.Verdict! with { Quality = "Preliminary" } } },
            complete with { PlanActual = plan with { Coverage = plan.Coverage with { Complete = false } } },
        })
        {
            var message = TelegramValuesComposer.Compose(partial, indicators, null)!;
            Assert.Equal([TelegramIndicator.BankBalance], message.Included);
            Assert.Contains("Fora desta mensagem, por dados incompletos ou desatualizados: menor saldo previsto, saldo projetado no fim do mês, disponível para gastar à vista.", message.Text);
            Assert.DoesNotContain("1.234", message.Text);
        }

        // Sincronização atrasada ou desconhecida, ou saldo antigo trazido por uma sincronização recente: nenhum valor.
        foreach (var stale in new[]
        {
            complete with { PlanActual = plan with { Sync = plan.Sync! with { Stale = true } } },
            complete with { PlanActual = plan with { Sync = null } },
            complete with { Decision = decision with { Context = decision.Context with { BankObservedAt = data.Quality.CalculatedAt.AddHours(-49) } } },
        })
        {
            var message = TelegramValuesComposer.Compose(stale, indicators, null)!;
            Assert.Empty(message.Included);
            Assert.DoesNotContain("R$", message.Text);
            Assert.StartsWith("Seu resumo do Saldo360 está disponível.", message.Text);
        }
    }
}
