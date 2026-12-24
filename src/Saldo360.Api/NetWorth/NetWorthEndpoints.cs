using System.Text.Json.Serialization;
using Saldo360.Api.Authentication;
using Saldo360.Application.NetWorth;

namespace Saldo360.Api.NetWorth;

/// <summary>FINUX-66: patrimônio líquido, bens e suas avaliações. A foto do mês é gravada só pelo serviço de segundo plano, nunca por uma leitura.</summary>
public static class NetWorthEndpoints
{
    public static IEndpointRouteBuilder MapNetWorthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/financial-workspaces/{workspaceId:guid}/net-worth").RequireAuthorization();
        group.MapGet("/", Get);
        group.MapGet("/summary", Summary);
        group.MapGet("/independence", Independence);
        group.MapPost("/assets", Create).AddEndpointFilter<ValidateCsrfTokenFilter>();
        group.MapPut("/assets/{assetId:guid}", Update).AddEndpointFilter<ValidateCsrfTokenFilter>();
        group.MapDelete("/assets/{assetId:guid}", Archive).AddEndpointFilter<ValidateCsrfTokenFilter>();
        group.MapPost("/assets/{assetId:guid}/valuations", Value).AddEndpointFilter<ValidateCsrfTokenFilter>();
        group.MapDelete("/assets/{assetId:guid}/valuations/{valuationId:guid}", RemoveValuation).AddEndpointFilter<ValidateCsrfTokenFilter>();
        return app;
    }

    private static async Task<IResult> Get(Guid workspaceId, CurrentUser user, NetWorthService service, CancellationToken ct) =>
        await user.GetUserIdAsync(ct) is not { } userId ? Results.Unauthorized() : await service.GetAsync(workspaceId, userId, ct) is { } value ? Results.Ok(value) : Results.NotFound();

    private static async Task<IResult> Summary(Guid workspaceId, CurrentUser user, NetWorthService service, CancellationToken ct) =>
        await user.GetUserIdAsync(ct) is not { } userId ? Results.Unauthorized() : await service.SummaryAsync(workspaceId, userId, ct) is { } value ? Results.Ok(value) : Results.NotFound();

    private static async Task<IResult> Independence(Guid workspaceId, CurrentUser user, IndependenceService service, CancellationToken ct) =>
        await user.GetUserIdAsync(ct) is not { } userId ? Results.Unauthorized() : await service.GetAsync(workspaceId, userId, ct) is { } value ? Results.Ok(value) : Results.NotFound();

    private static async Task<IResult> Create(Guid workspaceId, AssetRequest? request, CurrentUser user, NetWorthService service, CancellationToken ct) =>
        await user.GetUserIdAsync(ct) is not { } userId ? Results.Unauthorized()
            : Respond(await service.CreateAssetAsync(workspaceId, userId, (request ?? new(null, null, null)).ToInput(), ct), id => Results.Created($"/api/financial-workspaces/{workspaceId}/net-worth", new { id }));

    private static async Task<IResult> Update(Guid workspaceId, Guid assetId, AssetRequest? request, CurrentUser user, NetWorthService service, CancellationToken ct) =>
        await user.GetUserIdAsync(ct) is not { } userId ? Results.Unauthorized() : Respond(await service.UpdateAssetAsync(workspaceId, userId, assetId, (request ?? new(null, null, null)).ToInput(), ct));

    private static async Task<IResult> Archive(Guid workspaceId, Guid assetId, CurrentUser user, NetWorthService service, CancellationToken ct) =>
        await user.GetUserIdAsync(ct) is not { } userId ? Results.Unauthorized() : Respond(await service.ArchiveAssetAsync(workspaceId, userId, assetId, ct));

    private static async Task<IResult> Value(Guid workspaceId, Guid assetId, ValuationRequest? request, CurrentUser user, NetWorthService service, CancellationToken ct) =>
        await user.GetUserIdAsync(ct) is not { } userId ? Results.Unauthorized() : Respond(await service.ValueAssetAsync(workspaceId, userId, assetId, new(request?.Amount, request?.ReferenceDate), ct));

    private static async Task<IResult> RemoveValuation(Guid workspaceId, Guid assetId, Guid valuationId, CurrentUser user, NetWorthService service, CancellationToken ct) =>
        await user.GetUserIdAsync(ct) is not { } userId ? Results.Unauthorized() : Respond(await service.RemoveValuationAsync(workspaceId, userId, assetId, valuationId, ct));

    private static IResult Respond(NetWorthResult result, Func<Guid, IResult>? ok = null) => result.Access switch
    {
        NetWorthAccess.NotFound => Results.NotFound(),
        NetWorthAccess.Invalid => Results.ValidationProblem(result.Errors!),
        NetWorthAccess.Conflict => Results.Conflict(new { title = result.Message }),
        _ => ok is null ? Results.Ok(new { id = result.AssetId }) : ok(result.AssetId!.Value),
    };
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AssetRequest(string? Name, string? Type, bool? IsPaidOff, string? Amount = null, DateOnly? ReferenceDate = null)
{
    public AssetInput ToInput() => new(Name, Type, IsPaidOff, Amount, ReferenceDate);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ValuationRequest(string? Amount, DateOnly? ReferenceDate);
