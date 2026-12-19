using Saldo360.Api.Authentication;
using Saldo360.Application.Workspaces;
using Saldo360.Domain.Workspaces;

namespace Saldo360.Api.Workspaces;

public static class FinancialWorkspaceEndpoints
{
    public static IEndpointRouteBuilder MapFinancialWorkspaceEndpoints(this IEndpointRouteBuilder app)
    {
        // Abertura da tela: o index.html pede esta leitura junto com a página, antes de existir token CSRF. Não cria nada;
        // 204 = primeiro acesso, e aí a tela usa o POST abaixo, que continua exigindo o token.
        app.MapGet("/api/me/financial-workspace", async (CurrentUser user, IFinancialWorkspaceRepository repository, HttpContext context, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (await user.GetUserIdAsync(ct) is not { } id) return Results.Unauthorized();
            return await repository.FindPersonalAsync(id, ct) is { } workspace ? Respond(workspace) : Results.NoContent();
        }).RequireAuthorization();

        app.MapPost("/api/me/financial-workspace", async (CurrentUser user, IFinancialWorkspaceRepository repository, TimeProvider time, HttpContext context, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (await user.GetUserIdAsync(ct) is not { } id) return Results.Unauthorized();
            if (context.Request.ContentLength is > 0)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["request"] = ["O provisionamento Personal não recebe parâmetros. Shared não está habilitado."] });
            return Respond(await repository.EnsurePersonalAsync(id, time.GetUtcNow(), ct));
        }).RequireAuthorization().AddEndpointFilter<ValidateCsrfTokenFilter>();
        return app;
    }

    private static IResult Respond(FinancialWorkspace workspace) => workspace.IsActive
        ? Results.Ok(new { workspace.Id, workspace.OwnerUserId, workspace.Name, workspace.Type, workspace.IsActive, workspace.CreatedAt, workspace.UpdatedAt })
        : Results.Conflict(new { code = "WORKSPACE_INACTIVE" });
}
