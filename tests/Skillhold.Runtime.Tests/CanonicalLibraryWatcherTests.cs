using System.Security.Cryptography;
using Skillhold.Server.Library;

namespace Skillhold.Runtime.Tests;

public sealed class CanonicalLibraryWatcherTests : IDisposable {
	private readonly string temporaryRoot = Path.Combine(
		Path.GetTempPath(),
		$"skillhold-canonical-watcher-{Guid.NewGuid():N}");

	[Fact]
	public async Task UnexpectedExitRetainsFaultStatusAndDiagnosticAfterStop() {
		Directory.CreateDirectory(temporaryRoot);
		var blockedRoot = Path.Combine(temporaryRoot, "blocked");
		await File.WriteAllTextAsync(blockedRoot, "synthetic file blocking the directory");
		var statuses = new System.Collections.Concurrent.ConcurrentQueue<CanonicalLibraryWatcherStatus>();
		using var watcher = new CanonicalLibraryWatcher(
			new CanonicalLibraryWatcherOptions { RootPath = blockedRoot, StatusChanged = statuses.Enqueue },
			new RecordingPublisher());

		await watcher.StartAsync(CancellationToken.None);
		await watcher.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5));
		await watcher.StopAsync(CancellationToken.None);

		var status = statuses.Last();
		Assert.Equal(CanonicalLibraryWatcherState.Faulted, status.State);
		Assert.Equal("watcher_failed", Assert.Single(status.Issues).Code);
		Assert.DoesNotContain(statuses, item => item.State == CanonicalLibraryWatcherState.Stopped);
	}

	[Fact]
	public async Task NormalCancellationReportsStoppedWithoutFailure() {
		var statuses = new System.Collections.Concurrent.ConcurrentQueue<CanonicalLibraryWatcherStatus>();
		var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		using var watcher = CreateWatcher(new RecordingPublisher(), statusChanged: status => {
			statuses.Enqueue(status);
			if (status.State == CanonicalLibraryWatcherState.Starting) started.TrySetResult();
		});
		await watcher.StartAsync(CancellationToken.None);
		await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
		await watcher.StopAsync(CancellationToken.None);
		Assert.Equal(CanonicalLibraryWatcherState.Stopped, statuses.Last().State);
		Assert.Empty(statuses.Last().Issues);
	}

	[Fact]
	public async Task PeriodicReconciliationFindsAChangeWhenTheFileSystemHintWasMissed() {
		var publisher = new RecordingPublisher();
		using var watcher = CreateWatcher(publisher);

		var startup = await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Startup);
		Assert.True(startup.IsValid);
		Assert.Empty(publisher.Changes);

		WriteSkill("alpha", "SKILL.md", "first");

		var periodic = await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Periodic);

		Assert.Equal(1, periodic.PublishedChangeCount);
		var change = Assert.Single(publisher.Changes);
		Assert.Equal(CanonicalLibraryChangeKind.Added, change.Kind);
		Assert.Equal("alpha", change.RelativePath);
		Assert.Equal("first", ReadPublishedText(change, "alpha/SKILL.md"));
	}

	[Fact]
	public async Task StartupAndPeriodicScansConfirmASeededMissingFolderBeforePublishingDeletion() {
		var publisher = new RecordingPublisher();
		using var watcher = CreateWatcher(publisher);
		watcher.SeedPublishedIdentities(
			[new CanonicalLibraryPublishedFolderIdentity("alpha", "known-hash")]);

		var startup = await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Startup);
		Assert.Equal(0, startup.PublishedChangeCount);

		var periodic = await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Periodic);

		Assert.Equal(1, periodic.PublishedChangeCount);
		var deletion = Assert.Single(publisher.Changes);
		Assert.Equal(CanonicalLibraryChangeKind.Deleted, deletion.Kind);
		Assert.Equal("alpha", deletion.RelativePath);
	}

	[Fact]
	public async Task RenameAndRewriteIsOneLogicalRenameAndDoesNotPublishAPrematureDeletion() {
		var publisher = new RecordingPublisher();
		using var watcher = CreateWatcher(publisher);
		WriteSkill("before", "SKILL.md", "before");
		await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Startup);

		Directory.Move(
			Path.Combine(temporaryRoot, "before"),
			Path.Combine(temporaryRoot, "after"));
		await File.WriteAllTextAsync(Path.Combine(temporaryRoot, "after", "SKILL.md"), "after");

		var reconciliation = await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.FileSystemHint);

		Assert.Equal(1, reconciliation.PublishedChangeCount);
		Assert.Equal(2, publisher.Changes.Count);
		var rename = publisher.Changes[^1];
		Assert.Equal(CanonicalLibraryChangeKind.Renamed, rename.Kind);
		Assert.Equal("before", rename.PreviousRelativePath);
		Assert.Equal("after", rename.RelativePath);
		Assert.Equal("after", ReadPublishedText(rename, "after/SKILL.md"));
		Assert.DoesNotContain(
			publisher.Changes,
			change => change.Kind == CanonicalLibraryChangeKind.Deleted);
	}

	[Fact]
	public async Task InvalidScanReportsAnActionableIssueAndRetainsTheLastPublishedSnapshot() {
		var statuses = new List<CanonicalLibraryWatcherStatus>();
		var publisher = new RecordingPublisher();
		using var watcher = CreateWatcher(
			publisher,
			maximumFileBytes: 4,
			statusChanged: statuses.Add);
		WriteSkill("alpha", "SKILL.md", "ok");
		await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Startup);
		var publishedBeforeInvalidEdit = publisher.Changes.Count;

		await File.WriteAllTextAsync(Path.Combine(temporaryRoot, "alpha", "SKILL.md"), "too-long");
		var invalid = await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Periodic);

		Assert.False(invalid.IsValid);
		Assert.Equal(publishedBeforeInvalidEdit, publisher.Changes.Count);
		var invalidStatus = statuses.Last(status => status.State == CanonicalLibraryWatcherState.Invalid);
		Assert.Contains(invalidStatus.Issues, issue => issue.Code == "file_size_limit");
		Assert.Contains("file", invalidStatus.Issues[0].Message, StringComparison.OrdinalIgnoreCase);

		await File.WriteAllTextAsync(Path.Combine(temporaryRoot, "alpha", "SKILL.md"), "ok2");
		var repaired = await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Periodic);

		Assert.True(repaired.IsValid);
		Assert.Equal(publishedBeforeInvalidEdit + 1, publisher.Changes.Count);
		Assert.Equal(CanonicalLibraryChangeKind.Changed, publisher.Changes[^1].Kind);
	}

	[Fact]
	public async Task ExpectedHashesSuppressSelfWritesButACompetingEditIsPublished() {
		var publisher = new RecordingPublisher();
		using var watcher = CreateWatcher(publisher);
		WriteSkill("alpha", "SKILL.md", "before");
		await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Startup);
		var publishedBeforeSelfWrite = publisher.Changes.Count;

		var finalContent = System.Text.Encoding.UTF8.GetBytes("after");
		var expected = CreateSnapshot("alpha", "SKILL.md", finalContent);
		var operationId = Guid.NewGuid();
		watcher.RegisterExpectedWrite(
			new CanonicalLibraryExpectedWrite(
				operationId,
				"alpha",
				expected,
				new HashSet<string>(StringComparer.Ordinal) { "alpha/SKILL.md" }));

		await File.WriteAllTextAsync(Path.Combine(temporaryRoot, "alpha", "SKILL.md"), "intermediate");
		var intermediate = await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.FileSystemHint);
		Assert.Equal(0, intermediate.PublishedChangeCount);
		Assert.Equal(publishedBeforeSelfWrite, publisher.Changes.Count);

		await File.WriteAllBytesAsync(Path.Combine(temporaryRoot, "alpha", "SKILL.md"), finalContent);
		var final = await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.FileSystemHint);
		Assert.Equal(0, final.PublishedChangeCount);
		Assert.Equal(publishedBeforeSelfWrite, publisher.Changes.Count);
		Assert.False(watcher.CompleteExpectedWrite(operationId));

		await File.WriteAllTextAsync(Path.Combine(temporaryRoot, "alpha", "SKILL.md"), "external");
		var external = await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Periodic);
		Assert.Equal(1, external.PublishedChangeCount);
		Assert.Equal(CanonicalLibraryChangeKind.Changed, publisher.Changes[^1].Kind);
		Assert.Equal("external", ReadPublishedText(publisher.Changes[^1], "alpha/SKILL.md"));
	}

	[Fact]
	public async Task FailedPublicationDoesNotAdvanceTheBaselineAndIsRetried() {
		var publisher = new FailOncePublisher();
		using var watcher = CreateWatcher(publisher);
		await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Startup);
		WriteSkill("alpha", "SKILL.md", "retry-me");

		var failed = await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Periodic);

		Assert.Equal(0, failed.PublishedChangeCount);
		Assert.Empty(publisher.Changes);

		var retried = await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Periodic);

		Assert.Equal(1, retried.PublishedChangeCount);
		var change = Assert.Single(publisher.Changes);
		Assert.Equal(CanonicalLibraryChangeKind.Added, change.Kind);
		Assert.Equal("retry-me", ReadPublishedText(change, "alpha/SKILL.md"));
	}

	public void Dispose() {
		if (Directory.Exists(temporaryRoot)) {
			Directory.Delete(temporaryRoot, recursive: true);
		}

		GC.SuppressFinalize(this);
	}

	private CanonicalLibraryWatcher CreateWatcher(
		ICanonicalLibraryChangePublisher publisher,
		long maximumFileBytes = 64 * 1024,
		Action<CanonicalLibraryWatcherStatus>? statusChanged = null) {
		Directory.CreateDirectory(temporaryRoot);
		return new CanonicalLibraryWatcher(
			new CanonicalLibraryWatcherOptions {
				RootPath = temporaryRoot,
				DebounceDelay = TimeSpan.Zero,
				StableScanDelay = TimeSpan.Zero,
				ReconciliationInterval = TimeSpan.FromHours(1),
				StableScanCount = 1,
				MaximumStableScanAttempts = 1,
				MissingFolderConfirmationScans = 2,
				MaximumFileBytes = maximumFileBytes,
				MaximumTotalBytes = maximumFileBytes * 4,
				StatusChanged = statusChanged,
			},
			publisher);
	}

	private void WriteSkill(string folder, string file, string content) {
		var directory = Path.Combine(temporaryRoot, folder);
		Directory.CreateDirectory(directory);
		File.WriteAllText(Path.Combine(directory, file), content);
	}

	private static CanonicalLibraryFolderSnapshot CreateSnapshot(
		string folder,
		string relativePath,
		byte[] content) {
		var hash = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
		return CanonicalLibraryFolderSnapshot.Create(
			folder,
			[new($"{folder}/{relativePath}", hash, content.LongLength, false, content)]);
	}

	private static string ReadPublishedText(
		CanonicalLibraryExternalChange change,
		string relativePath) {
		var file = Assert.Single(change.Snapshot!.Files, item => item.RelativePath == relativePath);
		return System.Text.Encoding.UTF8.GetString(file.Content);
	}

	private sealed class RecordingPublisher : ICanonicalLibraryChangePublisher {
		public List<CanonicalLibraryExternalChange> Changes { get; } = [];

		public ValueTask PublishAsync(
			CanonicalLibraryExternalChange change,
			CancellationToken cancellationToken) {
			Changes.Add(change);
			return ValueTask.CompletedTask;
		}
	}

	private sealed class FailOncePublisher : ICanonicalLibraryChangePublisher {
		private bool failNext = true;

		public List<CanonicalLibraryExternalChange> Changes { get; } = [];

		public ValueTask PublishAsync(
			CanonicalLibraryExternalChange change,
			CancellationToken cancellationToken) {
			if (failNext) {
				failNext = false;
				throw new InvalidOperationException("Synthetic publication failure.");
			}

			Changes.Add(change);
			return ValueTask.CompletedTask;
		}
	}
}