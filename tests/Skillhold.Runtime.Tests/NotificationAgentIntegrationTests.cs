using Skillhold.Agent;
using Skillhold.Contracts.Transport;
using Skillhold.Notifications;

namespace Skillhold.Runtime.Tests;

public sealed class NotificationAgentIntegrationTests {
	[Theory]
	[InlineData(null, "Newly shared", false)]
	[InlineData("Old name", "New name", false)]
	[InlineData("Old name", "New name", true)]
	public async Task ReceivingAgentNotifiesWithTheIncomingRevisionName(
		string? previousName, string incomingName, bool failFirstDownload) {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var source = await fixture.EnrollAsync("Source device");
		var receiver = await fixture.EnrollAsync("Receiving device");
		var paths = BackgroundServicePaths.Resolve(Path.Combine(fixture.Root, "config"), Path.Combine(fixture.Root, "data"));
		using var sourceApi = fixture.CreateApi(source.Credential);
		var snapshotHandler = new SnapshotFailureHandler();
		using var receiverApi = fixture.CreateApi(receiver.Credential, snapshotHandler);
		await using var reconciler = new BackgroundServiceReconciler(paths, receiverApi, receiver.DeviceId);
		var journal = reconciler.NotificationJournal;
		Assert.Empty((await journal.GetDeliveryAsync(receiver.DeviceId)).Items);

		var created = await sourceApi.CreateAsync(new DeviceCreateSkillRequest(
			Guid.NewGuid(), Guid.NewGuid(), previousName ?? incomingName,
			[new("SKILL.md", Convert.ToBase64String("fixture\n"u8.ToArray()))]), CancellationToken.None);
		var incoming = created;
		if (previousName is not null) {
			await reconciler.ReconcileAsync(CancellationToken.None);
			var initialDelivery = await journal.GetDeliveryAsync(receiver.DeviceId);
			await journal.AcknowledgeAsync(receiver.DeviceId, initialDelivery.AcknowledgeThrough);
			incoming = await fixture.SendDeviceAsync<RenameSkillRequest, LibraryMutationResponse>(
				source.Credential, HttpMethod.Post, $"/api/devices/me/library/skills/{created.SkillId:D}/rename",
				new(Guid.NewGuid(), created.RevisionId!.Value, incomingName));
		}

		if (failFirstDownload) {
			snapshotHandler.FailDownloads = true;
			await Assert.ThrowsAsync<HttpRequestException>(() => reconciler.ReconcileAsync(CancellationToken.None));
			Assert.Equal(1, (await journal.GetStatusAsync(receiver.DeviceId)).UnresolvedCount);
			snapshotHandler.FailDownloads = false;
		}

		var result = await reconciler.ReconcileAsync(CancellationToken.None);
		Assert.Equal(1, result.AppliedChanges);
		var state = Assert.Single(await reconciler.ListSkillStatesAsync(CancellationToken.None));
		Assert.Equal(incoming.RevisionId, state.AppliedRevisionId?.Value);
		Assert.Equal(incomingName, state.Name);

		var delivery = await journal.GetDeliveryAsync(receiver.DeviceId);
		var notification = Assert.Single(delivery.Items, item => item.Kind == NotificationKind.SharedChange);
		Assert.Equal(1, notification.Count);
		Assert.Equal(0, (await journal.GetStatusAsync(receiver.DeviceId)).UnresolvedCount);
		var details = Assert.Single(notification.Sources);
		Assert.Equal(source.DeviceId, details.SourceDeviceId);
		Assert.Equal(incoming.SkillId, details.SkillId);
		Assert.Equal(incoming.RevisionId, details.RevisionId);
		Assert.Equal(incomingName, details.SkillName);
	}

	[Fact]
	public async Task AgentRecordsExternalChangesForTheSourceAndOtherDeviceButSuppressesOwnerSuccess() {
		var sourceDevice = Guid.NewGuid();
		var otherDevice = Guid.NewGuid();
		await using var first = await Fixture.CreateAsync(sourceDevice, "Source device");
		await using var second = await Fixture.CreateAsync(otherDevice, "Other device");
		var skillId = Guid.NewGuid();
		var revisionId = Guid.NewGuid();
		var external = new LibraryChange(
			1,
			Guid.NewGuid(),
			"revision-published",
			skillId,
			revisionId,
			Guid.NewGuid(),
			DateTimeOffset.UtcNow,
			Source: $"device:{sourceDevice:D}");
		var ownerSave = external with {
			Cursor = 2,
			EventId = Guid.NewGuid(),
			Source = "owner",
		};

		await first.Reconciler.RecordLibraryNotificationAsync(external, conflict: false, CancellationToken.None);
		await second.Reconciler.RecordLibraryNotificationAsync(external, conflict: false, CancellationToken.None);
		await first.Reconciler.RecordLibraryNotificationAsync(ownerSave, conflict: false, CancellationToken.None);
		await second.Reconciler.RecordLibraryNotificationAsync(ownerSave, conflict: false, CancellationToken.None);

		var sourceDelivery = await first.Reconciler.NotificationJournal.GetDeliveryAsync(sourceDevice);
		var otherDelivery = await second.Reconciler.NotificationJournal.GetDeliveryAsync(otherDevice);
		Assert.Single(sourceDelivery.Items);
		Assert.Single(otherDelivery.Items);
		Assert.Equal(NotificationKind.SharedChange, sourceDelivery.Items[0].Kind);
		Assert.Equal(1, sourceDelivery.Items[0].Count);
		Assert.Equal("Source device", Assert.Single(sourceDelivery.Items[0].Sources).SourceDeviceName);
		Assert.Null(Assert.Single(otherDelivery.Items[0].Sources).SourceDeviceName);
		Assert.Equal(0, (await first.Reconciler.NotificationJournal.GetStatusAsync(sourceDevice)).UnresolvedCount);
	}

	[Fact]
	public async Task AgentConflictNotificationIsDurableAndDeduplicatesByConflictIdentity() {
		var device = Guid.NewGuid();
		await using var fixture = await Fixture.CreateAsync(device, "Conflict device");
		var conflictId = Guid.NewGuid();
		var change = new LibraryChange(
			1,
			Guid.NewGuid(),
			"conflict-detected",
			Guid.NewGuid(),
			Guid.NewGuid(),
			Guid.NewGuid(),
			DateTimeOffset.UtcNow,
			conflictId,
			"owner");
		var replay = change with { Cursor = 2, EventId = Guid.NewGuid() };
		await fixture.Reconciler.RecordLibraryNotificationAsync(change, conflict: true, CancellationToken.None);
		await fixture.Reconciler.RecordLibraryNotificationAsync(replay, conflict: true, CancellationToken.None);

		var delivery = await fixture.Reconciler.NotificationJournal.GetDeliveryAsync(device);
		Assert.Single(delivery.Items);
		Assert.Equal(NotificationKind.Conflict, delivery.Items[0].Kind);
		Assert.Equal(1, delivery.Items[0].Count);
	}

	private sealed class Fixture : IAsyncDisposable {
		private Fixture(string root, BackgroundServiceApiClient api, BackgroundServiceReconciler reconciler) {
			Root = root;
			Api = api;
			Reconciler = reconciler;
		}

		private string Root { get; }
		private BackgroundServiceApiClient Api { get; }
		public BackgroundServiceReconciler Reconciler { get; }

		public static async Task<Fixture> CreateAsync(Guid deviceId, string name) {
			var root = Path.Combine(Path.GetTempPath(), $"skillhold-agent-notifications-{Guid.NewGuid():N}");
			var paths = BackgroundServicePaths.Resolve(Path.Combine(root, "config"), Path.Combine(root, "data"));
			var api = new BackgroundServiceApiClient(new Uri("http://localhost/"), "synthetic", new NoCallHandler());
			var reconciler = new BackgroundServiceReconciler(paths, api, deviceId, name);
			await reconciler.InitializeAsync(CancellationToken.None);
			return new(root, api, reconciler);
		}

		public async ValueTask DisposeAsync() {
			await Reconciler.DisposeAsync();
			Api.Dispose();
			if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
		}
	}

	private sealed class SnapshotFailureHandler : DelegatingHandler {
		public bool FailDownloads { get; set; }

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
			if (FailDownloads && request.RequestUri!.AbsolutePath.StartsWith("/api/devices/me/library/skills/", StringComparison.Ordinal)) {
				throw new HttpRequestException("Synthetic interrupted snapshot download.");
			}
			return base.SendAsync(request, cancellationToken);
		}
	}

	private sealed class NoCallHandler : HttpMessageHandler {
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
			Task.FromException<HttpResponseMessage>(new HttpRequestException("The integration test did not expect an HTTP call."));
	}
}