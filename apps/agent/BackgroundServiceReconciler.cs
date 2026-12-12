using System.Net;
using System.Text.Json;
using Skillhold.Contracts;
using Skillhold.Contracts.Transport;
using Skillhold.Notifications;
using Skillhold.SyncCore;

namespace Skillhold.Agent;

public sealed record ReconciliationResult(
	int UploadedOperations,
	int AppliedChanges,
	int Conflicts,
	int PendingOperations,
	int FailedOperations,
	long Cursor);

/// <summary>
/// Exchanges immutable snapshots with the server. Uploads come only from the durable outbox and
/// downloads only fill the local snapshot store; the deployment coordinator owns installed folders.
/// </summary>
public sealed class BackgroundServiceReconciler : IAsyncDisposable {
	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
	private readonly BackgroundServiceApiClient api;
	private readonly LocalSyncDatabase database;
	private readonly LocalSnapshotStore snapshots;
	private readonly PortableLibraryLimits limits = PortableLibraryLimits.Default;
	private readonly NotificationJournal notifications;
	private readonly Guid? deviceId;
	private readonly string? deviceName;
	private readonly SemaphoreSlim gate = new(1, 1);
	private HashSet<Guid> stoppedSkills = [];
	private HashSet<Guid> heldSkills = [];
	public void SetDeliveryPolicies(IEnumerable<DeploymentSelection> selections) {
		stoppedSkills = selections.Where(s => s.Action is "stop-retain" or "stop-remove" or "reshared-local").Select(s => s.SkillId).ToHashSet();
		// Edits queued before a deletion or scope change wait for the owner's choice on this computer.
		heldSkills = selections.Where(s => s.Action is "delete" or "discard-local" or "keep-local" or "stop-retain" or "stop-remove"
			or "reshared-local").Select(s => s.SkillId).ToHashSet();
	}

	public BackgroundServiceReconciler(
		BackgroundServicePaths paths,
		BackgroundServiceApiClient api,
		Guid? deviceId = null,
		string? deviceName = null) {
		this.api = api;
		this.deviceId = deviceId;
		this.deviceName = deviceName;
		database = new LocalSyncDatabase(paths.StateDatabasePath);
		snapshots = new LocalSnapshotStore(Path.Combine(paths.StateRoot, "snapshots"));
		notifications = new NotificationJournal(Path.Combine(paths.StateRoot, "notifications.sqlite3"));
	}

	public NotificationJournal NotificationJournal => notifications;
	internal Guid? NotificationDeviceId => deviceId;
	internal string? NotificationDeviceName => deviceName;

	public async Task InitializeAsync(CancellationToken cancellationToken) {
		await notifications.InitializeAsync(cancellationToken);
		await database.InitializeAsync(cancellationToken);
		await snapshots.RecoverAsync(cancellationToken);
	}

	public async Task<ReconciliationResult> ReconcileAsync(CancellationToken cancellationToken) {
		await gate.WaitAsync(cancellationToken);
		try {
			await InitializeAsync(cancellationToken);
			var uploaded = await UploadPendingAsync(cancellationToken);
			var applied = await PullChangesAsync(cancellationToken);
			var outstanding = await database.ListOutstandingOutboxAsync(cancellationToken);
			return new(
				uploaded,
				applied,
				outstanding.Count(entry => entry.State == LocalOutboxState.Conflict),
				outstanding.Count(entry => entry.State is LocalOutboxState.Pending or LocalOutboxState.InFlight or LocalOutboxState.Failed),
				outstanding.Count(entry => entry.State == LocalOutboxState.Rejected),
				await database.GetServerCursorAsync(cancellationToken));
		} finally {
			gate.Release();
		}
	}

	public Task<IReadOnlyList<LocalSkillState>> ListSkillStatesAsync(CancellationToken cancellationToken) =>
		database.ListSkillStatesAsync(cancellationToken);

	public Task<IReadOnlyList<LocalOutboxEntry>> ListPendingAsync(CancellationToken cancellationToken) =>
		database.ListOutstandingOutboxAsync(cancellationToken);

	/// <summary>Freezes an installed folder's edit against the revision it was installed from.</summary>
	public async Task QueueEditAsync(OperationId operationId, RevisionId expectedRevision,
		PortableSkillSnapshot snapshot, CancellationToken ct) {
		await database.EnqueueAsync(new LocalOutboxRequest(operationId, snapshot.SkillId,
			expectedRevision, LocalOperationKind.Publish, snapshot), ct);
	}

	/// <summary>
	/// Makes a folder's current edit its only unsent one, or drops its unsent edits when
	/// <paramref name="snapshot"/> is null because the folder matches its installed revision again.
	/// </summary>
	public async Task ReplaceUnsentEditAsync(SkillId skillId, OperationId? operationId, RevisionId? expectedRevision,
		PortableSkillSnapshot? snapshot, CancellationToken ct) {
		await database.DeleteUnsentPublicationsAsync(skillId, operationId, ct);
		if (operationId is { } operation && expectedRevision is { } expected && snapshot is not null)
			await QueueEditAsync(operation, expected, snapshot, ct);
	}

	/// <summary>True once the server holds the edit or resolved its conflict, so the installed bytes may be replaced.</summary>
	public async Task<bool> IsEditReplaceableAsync(OperationId operationId, CancellationToken ct) =>
		(await database.GetOperationResultAsync(operationId, ct))?.Outcome is "resolved" or "published";

	public async Task RetainEditsLocallyAsync(SkillId skillId, CancellationToken ct) {
		foreach (var entry in await database.ListOutstandingOutboxAsync(ct)) {
			if (entry.SkillId == skillId && entry.Kind == LocalOperationKind.Publish)
				await database.CompleteOutboxAsync(entry.OperationId, "kept-local", cancellationToken: ct);
		}
	}

	public async Task QueuePromotionAsync(OperationId operationId, PortableSkillSnapshot snapshot, CancellationToken ct) {
		await database.EnqueueAsync(new LocalOutboxRequest(operationId, snapshot.SkillId,
			null, LocalOperationKind.Create, snapshot), ct);
	}

	/// <summary>Stores a retained revision that this computer may never have downloaded.</summary>
	internal async Task<LocalSkillState> EnsureRetentionSourceAsync(SkillId skillId, RevisionId revisionId, CancellationToken ct) {
		var state = await database.GetSkillStateAsync(skillId, ct);
		if (state?.AppliedRevisionId == revisionId) return state;
		var downloaded = await api.DownloadSnapshotAsync(skillId.Value, revisionId.Value, ct);
		if (downloaded.SkillId != skillId.Value || downloaded.RevisionId != revisionId.Value || downloaded.IsTombstone)
			throw new InvalidDataException("The retained snapshot does not match the requested revision.");
		await snapshots.PublishAsync(DecodeSnapshot(downloaded, skillId, revisionId), ct);
		state = new(skillId, revisionId, null, downloaded.Name, DateTimeOffset.UtcNow);
		await database.UpsertSkillStateAsync(state, ct);
		return state;
	}

	private async Task<int> UploadPendingAsync(CancellationToken cancellationToken) {
		var uploaded = 0;
		foreach (var entry in await database.ClaimPendingOutboxAsync(
			eligible: entry => entry.Kind != LocalOperationKind.Publish || !heldSkills.Contains(entry.SkillId.Value),
			cancellationToken: cancellationToken)) {
			try {
				var files = entry.Snapshot.Files
					.Select(file => new LibraryFileInput(
						file.RelativePath,
						Convert.ToBase64String(file.Content.Span),
						file.IsExecutable))
					.ToArray();
				LibraryMutationResponse response = entry.Kind switch {
					LocalOperationKind.Create => await api.CreateAsync(
						new DeviceCreateSkillRequest(
							entry.OperationId.Value,
							entry.SkillId.Value,
							entry.Snapshot.Name,
							files,
							"background-service"),
						cancellationToken),
					LocalOperationKind.Publish => await api.PublishAsync(
						entry.SkillId.Value,
						new PublishSkillRevisionRequest(
							entry.OperationId.Value,
							entry.ExpectedBaseRevisionId?.Value ?? Guid.Empty,
							entry.Snapshot.Name,
							files,
							"background-service"),
						cancellationToken),
					_ => throw new NotSupportedException($"Local operation {entry.Kind} is not supported by protocol 1."),
				};
				if (response.Outcome == "conflict") {
					var conflictId = response.ConflictId ??
						throw new InvalidDataException("A conflict response requires a conflict ID.");
					// The resolution can precede replay of a publication whose response was lost.
					if (await database.HasConflictResolutionAsync(entry.SkillId, conflictId, cancellationToken)) {
						await database.CompleteOutboxAsync(entry.OperationId, "resolved", cancellationToken: cancellationToken);
						continue;
					}
					await database.MarkOutboxConflictAsync(entry.OperationId, "revision_conflict",
						conflictId.ToString("D"), cancellationToken);
					var state = await database.GetSkillStateAsync(entry.SkillId, cancellationToken);
					await notifications.AppendAsync(new NotificationEvent(
						$"conflict:{conflictId:D}",
						NotificationKind.Conflict,
						NotificationOrigin.BackgroundService,
						deviceId,
						deviceName,
						entry.SkillId.Value,
						state?.Name ?? entry.Snapshot.Name,
						response.RevisionId,
						conflictId,
						"revision_conflict"), cancellationToken);
					await api.AcknowledgeAsync(new(
						entry.OperationId.Value,
						entry.SkillId.Value,
						state?.AppliedRevisionId?.Value,
						"conflict",
						"revision_conflict",
						"The local edit was preserved as a server conflict."), cancellationToken);
					continue;
				}

				if (response.RevisionId is not null) {
					await notifications.ResolveEntityAsync(entry.OperationId.Value, cancellationToken);
					if (entry.Kind == LocalOperationKind.Create) stoppedSkills.Remove(entry.SkillId.Value);
				}

				// A receipt proves publication, not local delivery. Pull stores the revision
				// and acknowledges it; the coordinator then advances the installed baseline.
				await database.CompleteOutboxAsync(
					entry.OperationId,
					response.Outcome,
					JsonSerializer.Serialize(response, JsonOptions),
					cancellationToken);
				uploaded++;
			} catch (BackgroundServiceApiException exception) when (IsRetryable(exception.StatusCode)) {
				await database.MarkOutboxRetryAsync(
					entry.OperationId,
					DateTimeOffset.UtcNow + RetryDelay(entry.AttemptCount),
					exception.Code,
					exception.Message,
					cancellationToken);
			} catch (BackgroundServiceApiException exception) when (
				  exception.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)) {
				await database.MarkOutboxRejectedAsync(
					entry.OperationId,
					exception.Code,
					exception.Message,
					cancellationToken);
				await notifications.AppendAsync(new NotificationEvent(
					$"operation:{entry.OperationId.Value:D}:failure",
					NotificationKind.Failure,
					NotificationOrigin.BackgroundService,
					deviceId,
					deviceName,
					entry.SkillId.Value,
					(await database.GetSkillStateAsync(entry.SkillId, cancellationToken))?.Name ?? entry.Snapshot.Name,
					EntityId: entry.OperationId.Value,
					Code: exception.Code), cancellationToken);
				if (entry.ExpectedBaseRevisionId is { } failedBase) {
					await api.AcknowledgeAsync(new(
						entry.OperationId.Value,
						entry.SkillId.Value,
						failedBase.Value,
						"failed",
						exception.Code,
						exception.Message), cancellationToken);
				}
			} catch (HttpRequestException exception) {
				await database.MarkOutboxRetryAsync(
					entry.OperationId,
					DateTimeOffset.UtcNow + RetryDelay(entry.AttemptCount),
					"offline",
					exception.Message,
					cancellationToken);
			} catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested) {
				await database.MarkOutboxRetryAsync(
					entry.OperationId,
					DateTimeOffset.UtcNow + RetryDelay(entry.AttemptCount),
					"timeout",
					exception.Message,
					cancellationToken);
			}
		}

		return uploaded;
	}

	private async Task<int> PullChangesAsync(CancellationToken cancellationToken) {
		var applied = 0;
		var cursor = await database.GetServerCursorAsync(cancellationToken);
		const int PageSize = 100;
		while (true) {
			var start = cursor;
			var page = await api.ListChangesAsync(cursor, PageSize, cancellationToken);
			foreach (var change in page.Changes.OrderBy(change => change.Cursor)) {
				if (change.Cursor <= cursor) {
					continue;
				}

				if (stoppedSkills.Contains(change.SkillId)) {
					await database.RecordProcessedEventAsync(change.EventId, change.Cursor, cancellationToken: cancellationToken);
					cursor = change.Cursor; continue;
				}
				if (change.Kind == "conflict-detected") {
					await RecordLibraryNotificationAsync(change, conflict: true, cancellationToken);
					await database.RecordProcessedEventAsync(change.EventId, change.Cursor, cancellationToken: cancellationToken);
					cursor = change.Cursor;
					continue;
				}

				await RecordLibraryNotificationAsync(change, conflict: false, cancellationToken);
				try {
					await StoreRemoteRevisionAsync(change, cancellationToken);
				} catch (BackgroundServiceApiException exception) when (
					  exception.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)) {
					await RecordPullFailureAsync(change, exception.Code, cancellationToken);
					throw;
				} catch (HttpRequestException) {
					await RecordPullFailureAsync(change, "offline", cancellationToken);
					throw;
				}
				await notifications.ResolveAsync($"event:{change.EventId:D}:failure", cancellationToken);
				if (change.Kind == "conflict-resolved" && change.ConflictId is { } resolvedId) {
					await notifications.ResolveEntityAsync(resolvedId, cancellationToken);
					// Persist the exact identity before advancing the event cursor, including
					// when the delayed publication has not yet revealed its conflict ID.
					await database.RecordConflictResolutionAsync(new SkillId(change.SkillId), resolvedId, cancellationToken);
					foreach (var resolved in (await database.ListOutstandingOutboxAsync(cancellationToken)).Where(e =>
						e.State == LocalOutboxState.Conflict && e.SkillId.Value == change.SkillId &&
						e.LastErrorMessage == resolvedId.ToString("D")))
						await database.CompleteOutboxAsync(resolved.OperationId, "resolved", cancellationToken: cancellationToken);
				}
				applied++;
				await database.RecordProcessedEventAsync(change.EventId, change.Cursor, cancellationToken: cancellationToken);
				cursor = change.Cursor;
			}

			// The page's next cursor is its last event, so only a short page ends the backlog.
			if (page.Changes.Count < PageSize || page.NextCursor <= start) {
				await database.AdvanceServerCursorAsync(page.NextCursor, cancellationToken);
				break;
			}
		}

		return applied;
	}

	private async Task RecordPullFailureAsync(LibraryChange change, string code, CancellationToken cancellationToken) =>
		_ = await notifications.AppendAsync(new NotificationEvent(
			$"event:{change.EventId:D}:failure",
			NotificationKind.Failure,
			NotificationOrigin.BackgroundService,
			deviceId,
			deviceName,
			change.SkillId,
			null,
			change.RevisionId,
			change.SkillId,
			code,
			change.CommittedAt), cancellationToken);

	internal async Task RecordLibraryNotificationAsync(
		LibraryChange change,
		bool conflict,
		CancellationToken cancellationToken) {
		var sourceDeviceId = ParseSourceDeviceId(change.Source);
		var isWebEditor = string.Equals(change.Source, "owner", StringComparison.OrdinalIgnoreCase) ||
			string.Equals(change.Source, "path-import", StringComparison.OrdinalIgnoreCase) ||
			string.Equals(change.Source, "archive-import", StringComparison.OrdinalIgnoreCase) ||
			string.Equals(change.Source, "conflict-resolution", StringComparison.OrdinalIgnoreCase);
		var origin = sourceDeviceId is not null
			? NotificationOrigin.ExternalDevice
			: isWebEditor ? NotificationOrigin.WebEditor : NotificationOrigin.Unknown;
		await notifications.AppendAsync(new NotificationEvent(
			conflict && change.ConflictId is { } conflictId
				? $"conflict:{conflictId:D}"
				: change.EventId.ToString("D"),
			conflict ? NotificationKind.Conflict : NotificationKind.SharedChange,
			origin,
			sourceDeviceId,
			sourceDeviceId.HasValue && sourceDeviceId == deviceId ? deviceName : null,
			change.SkillId,
			change.SkillName,
			change.RevisionId,
			conflict ? change.ConflictId ?? change.SkillId : change.SkillId,
			conflict ? "revision_conflict" : null,
			change.CommittedAt,
			NormalSuccess: !conflict && isWebEditor),
			cancellationToken);
	}

	private static Guid? ParseSourceDeviceId(string? source) {
		const string prefix = "device:";
		return source is not null && source.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
			Guid.TryParse(source[prefix.Length..], out var deviceId)
			? deviceId
			: null;
	}

	/// <summary>
	/// Stores the downloaded revision durably, then acknowledges that this computer holds it.
	/// Installed folders change only through the deployment coordinator's ownership checks.
	/// </summary>
	private async Task StoreRemoteRevisionAsync(LibraryChange change, CancellationToken cancellationToken) {
		var skillId = new SkillId(change.SkillId);
		var revisionId = new RevisionId(change.RevisionId);
		var downloaded = await api.DownloadSnapshotAsync(change.SkillId, change.RevisionId, cancellationToken);
		if (downloaded.SkillId != change.SkillId || downloaded.RevisionId != change.RevisionId) {
			throw new InvalidDataException("The downloaded snapshot identity does not match the requested change.");
		}

		if (downloaded.IsTombstone) {
			if (downloaded.Files is null || downloaded.Files.Count != 0) {
				throw new InvalidDataException("A tombstone response must not contain files.");
			}

			try {
				_ = PortableSkillSnapshot.Create(skillId, revisionId, downloaded.Name, [], SkillScope.Shared, limits);
			} catch (PortableLibraryValidationException exception) {
				throw new InvalidDataException("The downloaded tombstone failed portable validation.", exception);
			}
		} else {
			await snapshots.PublishAsync(DecodeSnapshot(downloaded, skillId, revisionId), cancellationToken);
		}

		await database.UpsertSkillStateAsync(new LocalSkillState(
			skillId,
			revisionId,
			downloaded.IsTombstone ? revisionId : null,
			downloaded.Name,
			DateTimeOffset.UtcNow), cancellationToken);
		await api.AcknowledgeAsync(new(
			change.OperationId,
			change.SkillId,
			change.RevisionId,
			"applied"), cancellationToken);
	}

	private PortableSkillSnapshot DecodeSnapshot(
		DeviceLibrarySnapshotResponse downloaded,
		SkillId skillId,
		RevisionId revisionId) {
		try {
			if (downloaded.Files is null || downloaded.Files.Count > limits.MaxFileCount) {
				throw new InvalidDataException("The downloaded snapshot has an invalid file count.");
			}

			var files = new List<PortableSkillFile>(downloaded.Files.Count);
			long encodedTotal = 0;
			foreach (var file in downloaded.Files) {
				if (file is null || file.ContentBase64 is null) {
					throw new InvalidDataException("The downloaded snapshot has an incomplete file entry.");
				}

				encodedTotal = checked(encodedTotal + file.ContentBase64.Length);
				var maximumEncodedFile = checked((limits.MaxFileBytes * 4 / 3) + 4);
				var maximumEncodedTotal = checked((limits.MaxTotalBytes * 4 / 3) + (limits.MaxFileCount * 4L));
				if (file.ContentBase64.Length > maximumEncodedFile || encodedTotal > maximumEncodedTotal) {
					throw new InvalidDataException("The downloaded snapshot exceeds the content limit.");
				}

				byte[] content;
				try {
					content = Convert.FromBase64String(file.ContentBase64);
				} catch (FormatException exception) {
					throw new InvalidDataException(
						$"The downloaded file '{file.RelativePath}' is not valid base64 content.",
						exception);
				}

				files.Add(new PortableSkillFile(file.RelativePath, content, file.IsExecutable, limits));
			}

			return PortableSkillSnapshot.Create(
				skillId,
				revisionId,
				downloaded.Name,
				files,
				SkillScope.Shared,
				limits);
		} catch (PortableLibraryValidationException exception) {
			throw new InvalidDataException("The downloaded snapshot failed portable validation.", exception);
		}
	}

	private static bool IsRetryable(HttpStatusCode statusCode) =>
		statusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int)statusCode >= 500;

	private static TimeSpan RetryDelay(int attemptCount) {
		var exponent = Math.Min(Math.Max(attemptCount, 0), 8);
		return TimeSpan.FromSeconds(Math.Min(300, Math.Pow(2, exponent)));
	}

	public async ValueTask DisposeAsync() {
		gate.Dispose();
		await database.DisposeAsync();
	}
}