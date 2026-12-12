using System.Text.Json;
using Skillhold.Agent;
using Skillhold.Contracts;
using Skillhold.Contracts.Transport;
using Skillhold.SyncCore;

namespace Skillhold.Runtime.Tests;

public sealed class BackgroundServiceStatusTests {
	private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
	[Fact]
	public async Task RunningAgentReportsCompletedDeliveryFromAnActualReconciliation() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var enrolled = await fixture.EnrollAsync("Display status fixture");
		var (paths, options, home) = ImportDeploymentTestSupport.IsolatedAgent(fixture.Root);
		Directory.CreateDirectory(paths.ConfigRoot);
		await File.WriteAllTextAsync(Path.Combine(paths.ConfigRoot, "targets.json"), JsonSerializer.Serialize(options, Json));
		await fixture.SendOwnerMutationAsync<CreateSkillRequest, LibraryMutationResponse>("/api/library/skills",
			new(Guid.NewGuid(), "display-fixture", [new("SKILL.md", Convert.ToBase64String("synthetic status fixture"u8.ToArray()))], null));
		using var api = fixture.CreateApi(enrolled.Credential);
		await using var runner = new BackgroundServiceRunner(paths,
			new(fixture.Client.BaseAddress!, enrolled.DeviceId, "Display status fixture", enrolled.Credential,
				enrolled.CredentialExpiresAt, enrolled.NegotiatedProtocol, true), api);
		using var stopping = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var running = runner.RunAsync(once: false, stopping.Token);
		try {
			BackgroundServiceStatus? report;
			do {
				await Task.Delay(20, stopping.Token);
				report = BackgroundServiceStatusStore.Read(paths, enrolled.DeviceId, DateTimeOffset.UtcNow);
			} while (report?.State != "applied");
			Assert.Equal(0, report.Pending);
			Assert.Equal("synthetic status fixture", await File.ReadAllTextAsync(Path.Combine(home, ".agents", "skills", "display-fixture", "SKILL.md")));
		} finally {
			await stopping.CancelAsync();
			try { await running; } catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
		}
	}
	[Fact]
	public void RunningAgentPublishesBoundedContentFreeProgressAndReplacesIt() {
		using var fixture = new Fixture();
		var store = new BackgroundServiceStatusStore(fixture.Paths, fixture.Device);
		store.Publish("syncing");
		Assert.Equal("syncing", fixture.Read()!.State);
		store.Publish("completed", new SyncTotals(3, 0, 0));
		var pending = fixture.Read()!;
		Assert.Equal("pending", pending.State);
		Assert.Equal(3, pending.Pending);
		store.Publish("offline");
		Assert.Equal("offline", fixture.Read()!.State);
		store.Publish("completed", new SyncTotals(0, 0, 0));
		Assert.Equal("applied", fixture.Read()!.State);
		var contents = File.ReadAllText(fixture.Path);
		Assert.True(contents.Length < 4096);
		Assert.DoesNotContain("credential", contents, StringComparison.OrdinalIgnoreCase);
		Assert.DoesNotContain("skill", contents, StringComparison.OrdinalIgnoreCase);
		Assert.Empty(Directory.GetFiles(fixture.Paths.StateRoot, "*.tmp-*"));
	}

	[Theory]
	[InlineData("stale")]
	[InlineData("future")]
	[InlineData("device")]
	[InlineData("process")]
	[InlineData("recycled-process")]
	[InlineData("negative")]
	[InlineData("state")]
	[InlineData("malformed")]
	[InlineData("oversized")]
	public void InvalidOrPreviousOwnerProgressCannotLookApplied(string fault) {
		using var fixture = new Fixture();
		new BackgroundServiceStatusStore(fixture.Paths, fixture.Device).Publish("completed", new SyncTotals(0, 0, 0));
		var status = fixture.Read()!;
		status = fault switch {
			"stale" => status with { UpdatedAt = DateTimeOffset.UtcNow.AddMinutes(-3) },
			"future" => status with { UpdatedAt = DateTimeOffset.UtcNow.AddMinutes(1) },
			"device" => status with { DeviceId = Guid.NewGuid() },
			"process" => status with { ProcessId = int.MaxValue },
			"recycled-process" => status with { ProcessStartedAt = status.ProcessStartedAt.AddDays(-1) },
			"negative" => status with { Pending = -1 },
			"state" => status with { State = "unrecognized" },
			_ => status
		};
		File.WriteAllText(fixture.Path, fault switch {
			"malformed" => "{",
			"oversized" => new string(' ', 4097),
			_ => JsonSerializer.Serialize(status, Json)
		});
		Assert.Null(fixture.Read());
	}

	[Fact]
	public void StatusWriteFailureDoesNotStopSynchronization() {
		using var fixture = new Fixture();
		Directory.CreateDirectory(fixture.Path);
		new BackgroundServiceStatusStore(fixture.Paths, fixture.Device).Publish("syncing");
		Assert.Null(fixture.Read());
	}

	[Fact]
	public void DeliveryConflictsAndFailuresCountOncePerSkill() {
		using var fixture = new Fixture();
		var conflicted = SkillId.New();
		var snapshot = PortableSkillSnapshot.Create(conflicted, RevisionId.New(), "fixture", [new PortableSkillFile("SKILL.md", "x"u8.ToArray())]);
		LocalOutboxEntry Row(LocalOutboxState state) => new(OperationId.New(), conflicted, null, LocalOperationKind.Publish, snapshot,
			state, 1, null, null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
		var failedSkill = Guid.NewGuid();
		var totals = SyncTotals.From([Row(LocalOutboxState.Conflict), Row(LocalOutboxState.Pending)], [
			new("agents", conflicted.Value, Guid.NewGuid(), null, null, "conflict"),
			new("agents", failedSkill, Guid.NewGuid(), null, null, "failed"),
			new("agents", failedSkill, Guid.NewGuid(), null, null, "pending"),
			new("agents", Guid.NewGuid(), Guid.NewGuid(), null, null, "applied"),
		]);
		Assert.Equal(new SyncTotals(0, 1, 1), totals);
		new BackgroundServiceStatusStore(fixture.Paths, fixture.Device).Publish("completed", totals);
		var status = fixture.Read()!;
		Assert.Equal("conflict", status.State);
		Assert.Equal(1, status.Conflicts);
		Assert.Equal(1, status.Failed);
	}

	private sealed class Fixture : IDisposable {
		private readonly string root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "skillhold-status-" + Guid.NewGuid().ToString("N"));
		public Guid Device { get; } = Guid.NewGuid();
		public BackgroundServicePaths Paths { get; }
		public string Path => System.IO.Path.Combine(Paths.StateRoot, "display-status.json");
		public Fixture() {
			Paths = BackgroundServicePaths.Resolve(System.IO.Path.Combine(root, "config"), System.IO.Path.Combine(root, "data"));
			Directory.CreateDirectory(Paths.StateRoot);
		}
		public BackgroundServiceStatus? Read() => BackgroundServiceStatusStore.Read(Paths, Device, DateTimeOffset.UtcNow);
		public void Dispose() => Directory.Delete(root, recursive: true);
	}
}