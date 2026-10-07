using Microsoft.AspNetCore.Authorization;
using Skillhold.Contracts.Transport;
using Skillhold.Server.Auth;
using Skillhold.Server.Devices;
using Skillhold.Server.Library;

namespace Skillhold.Server.Updates;

public static class UpdateEndpoints
{
    public static void MapUpdateEndpoints(this IEndpointRouteBuilder endpoints, string ownerPolicy)
    {
        endpoints.MapGet("/api/releases", (UpdateCatalog catalog) => Results.Ok(catalog.Read())).RequireAuthorization(ownerPolicy).WithName("GetReleases").Produces<ReleaseCatalogResponse>();
        var owner = endpoints.MapGroup("/api/updates").RequireAuthorization(ownerPolicy);
        owner.MapGet("", (UpdateStore store, CancellationToken ct) => Invoke(async () => Results.Ok(await store.ListAsync(null, ct)))).WithName("GetUpdates").Produces<UpdateJobListResponse>();
        owner.MapPost("", (CreateUpdateJobsRequest request, UpdateStore store, CancellationToken ct) => Invoke(async () => Results.Ok(await store.CreateAsync(request, ct))))
            .WithMetadata(new RequiresBrowserCsrfMetadataAttribute()).WithName("CreateUpdates").Produces<UpdateJobListResponse>();
        owner.MapPost("/{jobId:guid}/cancel", (Guid jobId, UpdateStore store, CancellationToken ct) => Invoke(async () => Results.Ok(await store.CancelAsync(jobId, ct))))
            .WithMetadata(new RequiresBrowserCsrfMetadataAttribute()).WithName("CancelUpdate").Produces<UpdateJobResponse>();
        var device = endpoints.MapGroup("/api/devices/me/updates").RequireAuthorization(new AuthorizeAttribute { AuthenticationSchemes = DeviceAuthorityAuthenticationDefaults.DeviceScheme }).AddEndpointFilter<DeviceProtocolEndpointFilter>();
        device.MapGet("", (HttpContext context, UpdateStore store, CancellationToken ct) => Invoke(async () => Results.Ok(await store.ListAsync(DeviceId(context), ct)))).WithName("GetOwnUpdates").Produces<UpdateJobListResponse>();
        device.MapPost("/{jobId:guid}/claim", (HttpContext context, Guid jobId, UpdateStore store, CancellationToken ct) => Invoke(async () => Results.Ok(await store.ClaimAsync(DeviceId(context), jobId, ct)))).WithName("ClaimUpdate").Produces<UpdateCommandResponse>();
        device.MapPost("/{jobId:guid}/checkpoint", (HttpContext context, Guid jobId, ReportUpdateCheckpointRequest request, UpdateStore store, CancellationToken ct) => Invoke(async () => Results.Ok(await store.CheckpointAsync(DeviceId(context), jobId, request, ct)))).WithName("ReportUpdateCheckpoint").Produces<UpdateJobResponse>();
    }
    private static Guid DeviceId(HttpContext context) => DeviceAuthorityClaims.TryReadDevice(context.User, out var id, out _, out _) ? id : throw new InvalidOperationException();
    private static async Task<IResult> Invoke(Func<Task<IResult>> action)
    {
        try { return await action(); }
        catch (LibraryException exception) { return Results.Problem(statusCode: exception.StatusCode, title: exception.Code, detail: exception.Message, extensions: new Dictionary<string, object?> { ["code"] = exception.Code }); }
    }
}
