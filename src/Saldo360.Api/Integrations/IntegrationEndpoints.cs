using Saldo360.Api.Authentication;
using Saldo360.Api.Errors;
using Saldo360.Application.Integrations;

namespace Saldo360.Api.Integrations;

/// <summary>Credenciais de integrações de terceiros, só para administradores da instalação. Nenhuma resposta devolve o que foi salvo.</summary>
public static class IntegrationEndpoints
{
    public sealed record AccessResponse(bool Administrator);
    public sealed record CredentialRequest(Dictionary<string, string>? Values);

    public static IEndpointRouteBuilder MapIntegrationEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/integrations").RequireAuthorization();
        group.AddEndpointFilter(async (context, next) => { context.HttpContext.Response.Headers.CacheControl = "no-store"; return await next(context); });
        group.MapGet("/", (CurrentUser user, IIntegrationService service, CancellationToken ct) => Run(user, ct, id => service.ListAsync(id, ct)));
        // Só diz à tela se a aba aparece; cada chamada abaixo confere a permissão de novo.
        group.MapGet("/access", async (CurrentUser user, IntegrationOptions options, CancellationToken ct) =>
            await user.GetUserIdAsync(ct) is { } id ? Results.Ok(new AccessResponse(options.IsAdministrator(id))) : ApiProblems.Unauthorized());
        group.MapPut("/{provider}/credential", (string provider, CredentialRequest body, CurrentUser user, IIntegrationService service, CancellationToken ct) =>
            Run(user, ct, id => service.SaveAsync(id, provider, body.Values, ct))).AddEndpointFilter<ValidateCsrfTokenFilter>();
        group.MapPost("/{provider}/test", (string provider, CurrentUser user, IIntegrationService service, CancellationToken ct) =>
            Run(user, ct, id => service.TestAsync(id, provider, ct))).AddEndpointFilter<ValidateCsrfTokenFilter>();
        group.MapDelete("/{provider}/credential", (string provider, CurrentUser user, IIntegrationService service, CancellationToken ct) =>
            Run(user, ct, id => service.RemoveAsync(id, provider, ct))).AddEndpointFilter<ValidateCsrfTokenFilter>();
        return app;
    }

    private static async Task<IResult> Run<T>(CurrentUser user, CancellationToken ct, Func<Guid, Task<IntegrationResult<T>>> call)
    {
        if (await user.GetUserIdAsync(ct) is not { } userId) return ApiProblems.Unauthorized();
        var result = await call(userId);
        return result.Outcome switch
        {
            IntegrationOutcome.Ok => Results.Ok(result.Value),
            IntegrationOutcome.NotFound => ApiProblems.NotFound(),
            IntegrationOutcome.Invalid => ApiProblems.Validation(new Dictionary<string, string[]> { [result.Field ?? "values"] = [result.Message ?? "Confira a credencial."] }),
            IntegrationOutcome.VaultNotReady => ApiProblems.Conflict("Falta a chave de proteção no servidor. Sem ela, nenhuma credencial pode ser guardada.", "INTEGRATION_VAULT_NOT_READY"),
            IntegrationOutcome.Refused => ApiProblems.Conflict(result.Message, "INTEGRATION_REFUSED"),
            IntegrationOutcome.Unreachable => ApiProblems.Conflict("Não foi possível conferir a credencial agora. Nada foi alterado; tente de novo em instantes.", "INTEGRATION_UNREACHABLE"),
            IntegrationOutcome.NotConfigured => ApiProblems.Conflict("Não há credencial que possa ser testada. Informe-a novamente.", "INTEGRATION_NOT_CONFIGURED"),
            _ => ApiProblems.Conflict("Outra pessoa alterou esta integração ao mesmo tempo. Atualize e confira.", "INTEGRATION_CHANGED"),
        };
    }
}
