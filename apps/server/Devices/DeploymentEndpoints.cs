using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Skillhold.Contracts.Events;
using Skillhold.Server.Realtime;
using Skillhold.Contracts.Transport;
using Skillhold.Server.Auth;
using Skillhold.Server.Library;

namespace Skillhold.Server.Devices;

public static class DeploymentEndpoints {
	public static void MapDeploymentEndpoints(this IEndpointRouteBuilder endpoints, string ownerPolicy) {
		endpoints.MapGet("/api/activity/local", static (int? limit, LocalActivityStore store, CancellationToken ct) =>
			InvokeAsync(async () => Results.Ok(await store.ReadAsync(limit ?? 200, ct))))
			.RequireAuthorization(ownerPolicy).WithName("GetLocalActivity").Produces<LocalActivityListResponse>();
		var owner = endpoints.MapGroup("/api/devices/{deviceId:guid}/deployment").RequireAuthorization(ownerPolicy);
		owner.MapGet("/", static (Guid deviceId, DeploymentStore store, CancellationToken ct) =>
			InvokeAsync(async () => Results.Ok(await store.ReadAsync(deviceId, ct))))
			.WithName("GetDeviceDeployments").Produces<DeploymentStateResponse>();
		owner.MapPost("/skills/{skillId:guid}/action", static (Guid deviceId, Guid skillId, DeviceSkillActionRequest request,
			DeploymentStore store, DeviceAuthorityService authority, IHubContext<DeviceAuthorityHub, IDeviceAuthorityClient> hub, CancellationToken ct) => InvokeAsync(async () => {
				await RequireActiveAsync(authority, deviceId, ct);
				var result = await store.SetSkillActionAsync(deviceId, skillId, request, ct);
				await hub.Clients.Group(DeviceAuthorityHub.GetDeviceGroup(deviceId)).DeploymentChanged(new(Guid.NewGuid(), 1, deviceId, DateTimeOffset.UtcNow));
				await hub.Clients.Group(DeviceAuthorityHub.OwnerGroup).DeploymentChanged(new(Guid.NewGuid(), 1, deviceId, DateTimeOffset.UtcNow));
				return Results.Ok(result);
			})).WithMetadata(new RequiresBrowserCsrfMetadataAttribute()).WithName("ChangeDeviceSkillScope").Produces<DeploymentSelection>();
		endpoints.MapGet("/api/library/skills/{skillId:guid}/sharing", static (Guid skillId, DeploymentStore store, CancellationToken ct) =>
			InvokeAsync(async () => Results.Ok(await store.ReadSharingAsync(skillId, ct))))
			.RequireAuthorization(ownerPolicy).WithName("GetSkillSharing").Produces<SkillSharingState>();
		endpoints.MapPost("/api/library/skills/{skillId:guid}/stop-sharing", static (Guid skillId, StopSharingRequest request,
			DeploymentStore store, IHubContext<DeviceAuthorityHub, IDeviceAuthorityClient> hub, CancellationToken ct) => InvokeAsync(async () => {
				var result = await store.StopSharingAsync(skillId, request, ct);
				await hub.Clients.All.DeploymentChanged(new(Guid.NewGuid(), 1, Guid.Empty, DateTimeOffset.UtcNow));
				return Results.Ok(result);
			})).RequireAuthorization(ownerPolicy).WithMetadata(new RequiresBrowserCsrfMetadataAttribute()).WithName("StopSharingSkill").Produces<SkillSharingState>();
		owner.MapPost("/local-commands", static (Guid deviceId, LocalSkillCommandRequest request,
			LocalSkillRelay relay, DeviceAuthorityService authority, CancellationToken ct) => InvokeAsync(async () => {
				await RequireActiveAsync(authority, deviceId, ct);
				var result = await relay.RequestAsync(deviceId, request, ct);
				await RequireActiveAsync(authority, deviceId, ct);
				return Results.Ok(result);
			}))
			.WithMetadata(new RequiresBrowserCsrfMetadataAttribute())
			.WithName("ExecuteLocalSkillCommand").Produces<LocalSkillCommandResponse>()
			.WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(LocalSkillRelay.MaximumEncodedBytes + 1024 * 1024));

		var device = endpoints.MapGroup("/api/devices/me/deployment")
			.RequireAuthorization(new AuthorizeAttribute { AuthenticationSchemes = DeviceAuthorityAuthenticationDefaults.DeviceScheme })
			.AddEndpointFilter<DeviceProtocolEndpointFilter>();
		device.MapGet("/", static (HttpContext context, DeploymentStore store, CancellationToken ct) =>
			InvokeAsync(async () => Results.Ok(await store.ReadAsync(DeviceId(context), ct))))
			.WithName("GetOwnDeployments").Produces<DeploymentStateResponse>();
		device.MapPost("/inventory", static (HttpContext context, DeploymentInventoryRequest request,
			DeploymentStore store, IHubContext<DeviceAuthorityHub, IDeviceAuthorityClient> hub, CancellationToken ct) => InvokeAsync(async () => {
				await store.ReportInventoryAsync(DeviceId(context), request, ct);
				await hub.Clients.Group(DeviceAuthorityHub.OwnerGroup).DeploymentChanged(
					new DeploymentSyncPrompt(Guid.NewGuid(), 1, DeviceId(context), DateTimeOffset.UtcNow));
				return Results.NoContent();
			})).WithName("ReportDeploymentInventory");
		device.MapPost("/observations", static (HttpContext context, DeploymentObservationsRequest request,
			DeploymentStore store, IHubContext<DeviceAuthorityHub, IDeviceAuthorityClient> hub, CancellationToken ct) => InvokeAsync(async () => {
				await store.ObserveAsync(DeviceId(context), request, ct);
				await hub.Clients.Group(DeviceAuthorityHub.OwnerGroup).DeploymentChanged(
					new DeploymentSyncPrompt(Guid.NewGuid(), 1, DeviceId(context), DateTimeOffset.UtcNow));
				return Results.NoContent();
			})).WithName("ReportDeploymentObservations");
		device.MapGet("/local-commands", static async (HttpContext context, LocalSkillRelay relay, IHostApplicationLifetime server, int? waitSeconds) => {
			using var ending = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, server.ApplicationStopping);
			try {
				return Results.Ok(await relay.PollAsync(DeviceId(context), TimeSpan.FromSeconds(waitSeconds ?? 0), ending.Token));
			} catch (OperationCanceledException) when (ending.IsCancellationRequested) {
				// A held request must not delay the server's shutdown.
				return Results.Ok(new LocalSkillCommandListResponse([]));
			}
		})
			.WithName("PollLocalSkillCommands").Produces<LocalSkillCommandListResponse>();
		device.MapPost("/local-commands/{requestId:guid}", static (HttpContext context, Guid requestId,
			LocalSkillCommandResponse response, LocalSkillRelay relay,
			IHubContext<DeviceAuthorityHub, IDeviceAuthorityClient> hub) => InvokeAsync(async () => {
				if (!await relay.CompleteAsync(DeviceId(context), requestId, response)) return Results.NotFound();
				await hub.Clients.Group(DeviceAuthorityHub.OwnerGroup).DeploymentChanged(
					new DeploymentSyncPrompt(Guid.NewGuid(), 1, DeviceId(context), DateTimeOffset.UtcNow));
				return Results.NoContent();
			}))
			.WithName("CompleteLocalSkillCommand")
			.WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(LocalSkillRelay.MaximumEncodedBytes + 1024 * 1024));
	}

	private static Guid DeviceId(HttpContext context) =>
		DeviceAuthorityClaims.TryReadDevice(context.User, out var id, out _, out _) ? id : throw new InvalidOperationException();

	private static async Task RequireActiveAsync(DeviceAuthorityService authority, Guid id, CancellationToken ct) {
		var device = await authority.GetDeviceAsync(id, ct);
		if (device.RevokedAt is not null) throw new LibraryException(409, "device_revoked", "The device has been revoked.");
	}

	private static async Task<IResult> InvokeAsync(Func<Task<IResult>> action) {
		try { return await action(); } catch (LibraryException exception) {
			return Results.Problem(statusCode: exception.StatusCode, title: exception.Code, detail: exception.Message,
				extensions: new Dictionary<string, object?> { ["code"] = exception.Code });
		} catch (DeviceAuthorityException exception) {
			return Results.Problem(statusCode: exception.StatusCode, title: exception.Code, detail: exception.Message);
		}
	}
}