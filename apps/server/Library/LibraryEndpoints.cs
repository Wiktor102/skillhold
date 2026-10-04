using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.SignalR;
using Skillhold.Contracts.Events;
using Skillhold.Contracts.Transport;
using Skillhold.Server.Auth;
using Skillhold.Server.Devices;
using Skillhold.Server.Realtime;

namespace Skillhold.Server.Library;

public static class LibraryEndpointRouteBuilderExtensions
{
    public static IEndpointRouteBuilder MapLibraryEndpoints(
        this IEndpointRouteBuilder endpoints,
        string ownerPolicyName)
    {
        var owner = endpoints.MapGroup("/api/library")
            .RequireAuthorization(ownerPolicyName);

        owner.MapGet("/skills", ListAsync)
            .WithName("ListLibrarySkills")
            .Produces<LibraryListResponse>();
        owner.MapGet("/skills/{skillId:guid}", GetAsync)
            .WithName("GetLibrarySkill")
            .Produces<LibrarySkillDetail>();
        owner.MapGet("/skills/{skillId:guid}/snapshot", DownloadDeviceSnapshotAsync)
            .WithName("DownloadOwnerLibrarySnapshot")
            .Produces<DeviceLibrarySnapshotResponse>();
        owner.MapGet("/skills/{skillId:guid}/files/{**relativePath}", GetFileAsync)
            .WithName("GetLibrarySkillFile")
            .Produces(StatusCodes.Status200OK, contentType: "application/octet-stream");
        owner.MapGet("/skills/{skillId:guid}/export", ExportAsync)
            .WithName("ExportLibrarySkill")
            .Produces(StatusCodes.Status200OK, contentType: "application/zip");
        owner.MapGet("/skills/{skillId:guid}/history", HistoryAsync)
            .WithName("GetLibrarySkillHistory")
            .Produces<LibraryHistoryResponse>();
        owner.MapGet("/conflicts", ConflictsAsync)
            .WithName("ListLibraryConflicts")
            .Produces<LibraryConflictListResponse>();
        owner.MapGet("/changes", ChangesAsync)
            .WithName("ListOwnerLibraryChanges")
            .Produces<LibraryChangeListResponse>();
        owner.MapGet("/watcher", static (CanonicalWatcherStatusStore status) => Results.Ok(status.Get()))
            .WithName("GetLibraryWatcherStatus")
            .Produces<LibraryWatcherStatusResponse>();

        owner.MapPost("/skills", CreateAsync)
            .WithMetadata(new RequiresBrowserCsrfMetadataAttribute())
            .WithName("CreateLibrarySkill")
            .Accepts<CreateSkillRequest>("application/json")
            .Produces<LibraryMutationResponse>();
        owner.MapPost("/skills/{skillId:guid}/revisions", PublishAsync)
            .WithMetadata(new RequiresBrowserCsrfMetadataAttribute())
            .WithName("PublishLibrarySkillRevision")
            .Accepts<PublishSkillRevisionRequest>("application/json")
            .Produces<LibraryMutationResponse>();
        owner.MapPost("/skills/{skillId:guid}/rename", RenameAsync)
            .WithMetadata(new RequiresBrowserCsrfMetadataAttribute())
            .WithName("RenameLibrarySkill")
            .Accepts<RenameSkillRequest>("application/json")
            .Produces<LibraryMutationResponse>();
        owner.MapPost("/skills/{skillId:guid}/delete", DeleteAsync)
            .WithMetadata(new RequiresBrowserCsrfMetadataAttribute())
            .WithName("DeleteLibrarySkill")
            .Accepts<DeleteSkillRequest>("application/json")
            .Produces<LibraryMutationResponse>();
        owner.MapPost("/skills/{skillId:guid}/restore", RestoreAsync)
            .WithMetadata(new RequiresBrowserCsrfMetadataAttribute())
            .WithName("RestoreLibrarySkillRevision")
            .Accepts<RestoreSkillRequest>("application/json")
            .Produces<LibraryMutationResponse>();
        owner.MapPost("/imports/archive", ImportArchiveAsync)
            .WithMetadata(new RequiresBrowserCsrfMetadataAttribute())
            .WithName("ImportLibraryArchive")
            .Accepts<ImportSkillArchiveRequest>("application/json")
            .Produces<LibraryMutationResponse>();
        owner.MapPost("/imports/path", ImportPathAsync)
            .WithMetadata(new RequiresBrowserCsrfMetadataAttribute())
            .WithName("ImportLibraryApprovedPath")
            .Accepts<ImportSkillPathRequest>("application/json")
            .Produces<LibraryMutationResponse>();
        owner.MapPost("/conflicts/{conflictId:guid}/resolve", ResolveAsync)
            .WithMetadata(new RequiresBrowserCsrfMetadataAttribute())
            .WithName("ResolveLibraryConflict")
            .Accepts<ResolveLibraryConflictRequest>("application/json")
            .Produces<LibraryMutationResponse>();

        var deviceAuthorization = new AuthorizeAttribute
        {
            AuthenticationSchemes = DeviceAuthorityAuthenticationDefaults.DeviceScheme,
        };
        endpoints.MapGet("/api/devices/me/library/changes", ChangesAsync)
            .RequireAuthorization(deviceAuthorization)
            .AddEndpointFilter<DeviceProtocolEndpointFilter>()
            .WithName("ListDeviceLibraryChanges")
            .Produces<LibraryChangeListResponse>();
        var device = endpoints.MapGroup("/api/devices/me/library")
            .RequireAuthorization(deviceAuthorization)
            .AddEndpointFilter<DeviceProtocolEndpointFilter>();
        device.MapGet("/skills/{skillId:guid}", DownloadDeviceSnapshotAsync)
            .WithName("DownloadDeviceLibrarySnapshot")
            .Produces<DeviceLibrarySnapshotResponse>();
        device.MapPost("/skills", CreateFromDeviceAsync)
            .WithName("CreateDeviceLibrarySkill")
            .Accepts<DeviceCreateSkillRequest>("application/json")
            .Produces<LibraryMutationResponse>();
        device.MapPost("/skills/{skillId:guid}/revisions", PublishFromDeviceAsync)
            .WithName("PublishDeviceLibrarySkillRevision")
            .Accepts<PublishSkillRevisionRequest>("application/json")
            .Produces<LibraryMutationResponse>();
        device.MapPost("/skills/{skillId:guid}/rename", RenameFromDeviceAsync)
            .WithName("RenameDeviceLibrarySkill")
            .Accepts<RenameSkillRequest>("application/json")
            .Produces<LibraryMutationResponse>();
        device.MapPost("/skills/{skillId:guid}/delete", DeleteFromDeviceAsync)
            .WithName("DeleteDeviceLibrarySkill")
            .Accepts<DeleteSkillRequest>("application/json")
            .Produces<LibraryMutationResponse>();
        device.MapPost("/acknowledgements", AcknowledgeFromDeviceAsync)
            .WithName("AcknowledgeDeviceLibraryState")
            .Accepts<DeviceLibraryAcknowledgementRequest>("application/json")
            .Produces(StatusCodes.Status204NoContent);
        device.MapGet("/observations", ListDeviceObservationsAsync)
            .WithName("ListDeviceLibraryObservations")
            .Produces<DeviceLibraryObservationListResponse>();
        return endpoints;
    }

    private static async Task<IResult> ListAsync(
        string? search,
        bool? includeDeleted,
        LibraryService service,
        CancellationToken cancellationToken) =>
        await InvokeAsync(() => service.ListAsync(search, includeDeleted ?? false, cancellationToken));

    private static async Task<IResult> GetAsync(
        Guid skillId,
        LibraryService service,
        CancellationToken cancellationToken) =>
        await InvokeAsync(() => service.GetAsync(skillId, cancellationToken));

    private static async Task<IResult> GetFileAsync(
        Guid skillId,
        string relativePath,
        Guid? revisionId,
        LibraryService service,
        CancellationToken cancellationToken)
    {
        try
        {
            var file = await service.ReadFileAsync(skillId, revisionId, relativePath, cancellationToken);
            return Results.File(file.Content, file.ContentType, enableRangeProcessing: false);
        }
        catch (LibraryException exception)
        {
            return Problem(exception);
        }
    }

    private static async Task<IResult> ExportAsync(
        Guid skillId,
        Guid? revisionId,
        LibraryService service,
        CancellationToken cancellationToken)
    {
        try
        {
            var archive = await service.ExportAsync(skillId, revisionId, cancellationToken);
            return Results.File(archive.Content, "application/zip", archive.FileName);
        }
        catch (LibraryException exception)
        {
            return Problem(exception);
        }
    }

    private static async Task<IResult> HistoryAsync(
        Guid skillId,
        LibraryService service,
        CancellationToken cancellationToken) =>
        await InvokeAsync(() => service.HistoryAsync(skillId, cancellationToken));

    private static async Task<IResult> ConflictsAsync(
        bool? includeResolved,
        LibraryService service,
        CancellationToken cancellationToken) =>
        await InvokeAsync(() => service.ListConflictsAsync(includeResolved ?? false, cancellationToken));

    private static async Task<IResult> ChangesAsync(
        long? after,
        int? limit,
        bool? recent,
        LibraryService service,
        CancellationToken cancellationToken) =>
        await InvokeAsync(() => recent == true
            ? service.ListRecentChangesAsync(limit ?? 100, cancellationToken)
            : service.ListChangesAsync(after ?? 0, limit ?? 100, cancellationToken));

    private static async Task<IResult> CreateAsync(
        CreateSkillRequest request,
        LibraryService service,
        IHubContext<DeviceAuthorityHub, IDeviceAuthorityClient> hub,
        TimeProvider timeProvider,
        CancellationToken cancellationToken) =>
        await InvokeMutationAsync(
            () => service.CreateAsync(request, "owner", cancellationToken),
            "revision-published",
            hub,
            timeProvider);

    private static async Task<IResult> PublishAsync(
        Guid skillId,
        PublishSkillRevisionRequest request,
        LibraryService service,
        IHubContext<DeviceAuthorityHub, IDeviceAuthorityClient> hub,
        TimeProvider timeProvider,
        CancellationToken cancellationToken) =>
        await InvokeMutationAsync(
            () => service.PublishAsync(skillId, request, "owner", cancellationToken),
            "revision-published",
            hub,
            timeProvider);

    private static async Task<IResult> RenameAsync(
        Guid skillId,
        RenameSkillRequest request,
        LibraryService service,
        IHubContext<DeviceAuthorityHub, IDeviceAuthorityClient> hub,
        TimeProvider timeProvider,
        CancellationToken cancellationToken) =>
        await InvokeMutationAsync(
            () => service.RenameAsync(skillId, request, "owner", cancellationToken),
            "revision-published",
            hub,
            timeProvider);

    private static async Task<IResult> DeleteAsync(
        Guid skillId,
        DeleteSkillRequest request,
        LibraryService service,
        IHubContext<DeviceAuthorityHub, IDeviceAuthorityClient> hub,
        TimeProvider timeProvider,
        CancellationToken cancellationToken) =>
        await InvokeMutationAsync(
            () => service.DeleteAsync(skillId, request, "owner", cancellationToken),
            "skill-deleted",
            hub,
            timeProvider);

    private static async Task<IResult> RestoreAsync(
        Guid skillId,
        RestoreSkillRequest request,
        LibraryService service,
        IHubContext<DeviceAuthorityHub, IDeviceAuthorityClient> hub,
        TimeProvider timeProvider,
        CancellationToken cancellationToken) =>
        await InvokeMutationAsync(
            () => service.RestoreAsync(skillId, request, cancellationToken),
            "revision-published",
            hub,
            timeProvider);

    private static async Task<IResult> ImportArchiveAsync(
        ImportSkillArchiveRequest request,
        LibraryService service,
        IHubContext<DeviceAuthorityHub, IDeviceAuthorityClient> hub,
        TimeProvider timeProvider,
        CancellationToken cancellationToken) =>
        await InvokeMutationAsync(
            () => service.ImportArchiveAsync(request, cancellationToken),
            "revision-published",
            hub,
            timeProvider);

    private static async Task<IResult> ImportPathAsync(
        ImportSkillPathRequest request,
        LibraryService service,
        IHubContext<DeviceAuthorityHub, IDeviceAuthorityClient> hub,
        TimeProvider timeProvider,
        CancellationToken cancellationToken) =>
        await InvokeMutationAsync(
            () => service.ImportPathAsync(request, cancellationToken),
            "revision-published",
            hub,
            timeProvider);

    private static async Task<IResult> ResolveAsync(
        Guid conflictId,
        ResolveLibraryConflictRequest request,
        LibraryService service,
        IHubContext<DeviceAuthorityHub, IDeviceAuthorityClient> hub,
        TimeProvider timeProvider,
        CancellationToken cancellationToken) =>
        await InvokeMutationAsync(
            () => service.ResolveConflictAsync(conflictId, request, cancellationToken),
            "revision-published",
            hub,
            timeProvider);

    private static async Task<IResult> DownloadDeviceSnapshotAsync(
        Guid skillId,
        Guid? revisionId,
        LibraryService service,
        CancellationToken cancellationToken) =>
        await InvokeAsync(() => service.DownloadSnapshotAsync(skillId, revisionId, cancellationToken));

    private static async Task<IResult> CreateFromDeviceAsync(
        DeviceCreateSkillRequest request,
        HttpContext context,
        LibraryService service,
        IHubContext<DeviceAuthorityHub, IDeviceAuthorityClient> hub,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var deviceId = RequireDeviceId(context);
        return await InvokeMutationAsync(
            () => service.CreateFromDeviceAsync(request, $"device:{deviceId:D}", cancellationToken),
            "revision-published",
            hub,
            timeProvider);
    }

    private static async Task<IResult> PublishFromDeviceAsync(
        Guid skillId,
        PublishSkillRevisionRequest request,
        HttpContext context,
        LibraryService service,
        IHubContext<DeviceAuthorityHub, IDeviceAuthorityClient> hub,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var deviceId = RequireDeviceId(context);
        return await InvokeMutationAsync(
            () => service.PublishAsync(skillId, request, $"device:{deviceId:D}", cancellationToken),
            "revision-published",
            hub,
            timeProvider);
    }

    private static async Task<IResult> RenameFromDeviceAsync(
        Guid skillId,
        RenameSkillRequest request,
        HttpContext context,
        LibraryService service,
        IHubContext<DeviceAuthorityHub, IDeviceAuthorityClient> hub,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var deviceId = RequireDeviceId(context);
        return await InvokeMutationAsync(
            () => service.RenameAsync(skillId, request, $"device:{deviceId:D}", cancellationToken),
            "revision-published",
            hub,
            timeProvider);
    }

    private static async Task<IResult> DeleteFromDeviceAsync(
        Guid skillId,
        DeleteSkillRequest request,
        HttpContext context,
        LibraryService service,
        IHubContext<DeviceAuthorityHub, IDeviceAuthorityClient> hub,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var deviceId = RequireDeviceId(context);
        return await InvokeMutationAsync(
            () => service.DeleteAsync(skillId, request, $"device:{deviceId:D}", cancellationToken),
            "skill-deleted",
            hub,
            timeProvider);
    }

    private static async Task<IResult> AcknowledgeFromDeviceAsync(
        DeviceLibraryAcknowledgementRequest request,
        HttpContext context,
        DeviceLibraryObservationStore observations,
        CancellationToken cancellationToken)
    {
        try
        {
            await observations.RecordAsync(RequireDeviceId(context), request, cancellationToken);
            return Results.NoContent();
        }
        catch (LibraryException exception)
        {
            return Problem(exception);
        }
    }

    private static async Task<IResult> ListDeviceObservationsAsync(
        HttpContext context,
        DeviceLibraryObservationStore observations,
        CancellationToken cancellationToken) =>
        Results.Ok(await observations.ListAsync(RequireDeviceId(context), cancellationToken));

    private static Guid RequireDeviceId(HttpContext context)
    {
        if (DeviceAuthorityClaims.TryReadDevice(context.User, out var deviceId, out _, out _))
        {
            return deviceId;
        }

        throw new InvalidOperationException("The authenticated device ID is unavailable.");
    }

    private static async Task<IResult> InvokeAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return Results.Ok(await action());
        }
        catch (LibraryException exception)
        {
            return Problem(exception);
        }
    }

    private static async Task<IResult> InvokeMutationAsync(
        Func<Task<LibraryMutationResponse>> action,
        string kind,
        IHubContext<DeviceAuthorityHub, IDeviceAuthorityClient> hub,
        TimeProvider timeProvider)
    {
        try
        {
            var response = await action();
            if (response.RevisionId is { } revisionId)
            {
                await hub.Clients.All.LibraryChanged(new LibrarySyncPrompt(
                    Guid.NewGuid(),
                    1,
                    response.Outcome == "conflict" ? "conflict-detected" : kind,
                    response.SkillId,
                    revisionId,
                    response.OperationId,
                    timeProvider.GetUtcNow()));
            }

            return Results.Ok(response);
        }
        catch (LibraryException exception)
        {
            return Problem(exception);
        }
    }

    private static IResult Problem(LibraryException exception) => Results.Problem(
        statusCode: exception.StatusCode,
        title: exception.Code,
        detail: exception.Message,
        extensions: new Dictionary<string, object?> { ["code"] = exception.Code });
}

public sealed record LibraryFileDownload(byte[] Content, string ContentType);

public sealed record LibraryArchiveDownload(byte[] Content, string FileName);
