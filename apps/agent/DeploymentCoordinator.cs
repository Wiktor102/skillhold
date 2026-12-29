using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Skillhold.AgentAdapters;
using Skillhold.Contracts;
using Skillhold.Contracts.Transport;
using Skillhold.Notifications;
using Skillhold.SyncCore;

namespace Skillhold.Agent;

/// <summary>Runs under the same instance lock and sequential loop as shared synchronization.</summary>
public sealed partial class DeploymentCoordinator {
	private readonly BackgroundServiceApiClient api;
	private readonly BackgroundServiceReconciler sync;
	private readonly OwnedDeploymentEngine engine;
	private readonly LocalSkillInventory local;
	private readonly LocalSnapshotStore snapshots;
	private readonly TargetDiscoveryOptions options;
	private readonly string sequencePath;
	private IReadOnlyList<TargetDiscoveryResult> targets = [];
	/// <summary>The one editable location of every shared skill on this computer.</summary>
	public string SharedSkillsRoot => TargetDiscovery.Discover(options).Single(t => t.TargetId.Value == "agents").DeploymentRoot;
	internal IReadOnlyList<DeploymentObservation> LastObservations { get; private set; } = [];


	public DeploymentCoordinator(BackgroundServicePaths paths, BackgroundServiceApiClient api,
		BackgroundServiceReconciler sync, TargetDiscoveryOptions? options = null) {
		this.api = api;
		sequencePath = Path.Combine(paths.StateRoot, "deployment-observation-sequence");
		this.sync = sync;
		this.options = options ?? LoadOptions(paths.ConfigRoot);
		engine = new OwnedDeploymentEngine(Path.Combine(paths.StateRoot, "deployments"));
		local = new LocalSkillInventory(Path.Combine(paths.DataRoot, "local-only"));
		snapshots = new LocalSnapshotStore(Path.Combine(paths.StateRoot, "snapshots"));
	}

	[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, GenerationMode = JsonSourceGenerationMode.Metadata)]
	[JsonSerializable(typeof(PolicyState))]
	[JsonSerializable(typeof(IReadOnlyList<DeploymentRecord>))]
	[JsonSerializable(typeof(TargetDiscoveryOptions))]
	private sealed partial class StateJson : JsonSerializerContext;

	private sealed record Association(Guid LocalSkillId, string Relationship);
	private sealed class PolicyState {
		public Dictionary<Guid, Association> Associations { get; set; } = [];
		public Dictionary<Guid, Guid> Completed { get; set; } = [];
		public Dictionary<Guid, string> LocalExceptionPaths { get; set; } = [];
		public List<DeploymentSelection> Desired { get; set; } = [];

		// Older receipts can predate the exception path or even the first installed copy.
		public bool IsComplete(DeploymentSelection selection) =>
			Completed.GetValueOrDefault(selection.SkillId) == selection.OperationId &&
			(selection.Action != "keep-local" || (LocalExceptionPaths.ContainsKey(selection.SkillId) && Associations.ContainsKey(selection.SkillId)));
	}
	private PolicyState policy = new();
	private string? savedPolicy;
	// Skills whose installation has no open notification, so a healthy pass need not write to the journal.
	private readonly HashSet<Guid> withoutNotification = [];
	private string PolicyPath => sequencePath + ".policies.json";

	private void LoadPolicy() {
		savedPolicy = File.Exists(PolicyPath) ? File.ReadAllText(PolicyPath) : null;
		if (savedPolicy is not null) policy = JsonSerializer.Deserialize(savedPolicy, StateJson.Default.PolicyState)
			?? throw new InvalidDataException("The computer's skill policy is invalid.");
	}
	private void SavePolicy() {
		var content = JsonSerializer.Serialize(policy, StateJson.Default.PolicyState);
		if (content == savedPolicy) return;
		var temporary = PolicyPath + ".tmp";
		using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None)) {
			stream.Write(Encoding.UTF8.GetBytes(content)); stream.Flush(true);
		}
		if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
		File.Move(temporary, PolicyPath, true);
		savedPolicy = content;
	}

	public Task CaptureAsync(CancellationToken ct) => CaptureAsync(refreshPolicy: true, ct);

	/// <summary>Queues installed edits under the last saved policy, without contacting the server.</summary>
	public Task CaptureOfflineAsync(CancellationToken ct) => CaptureAsync(refreshPolicy: false, ct);

	private async Task CaptureAsync(bool refreshPolicy, CancellationToken ct) {
		LoadPolicy();
		await engine.RecoverAsync(ct);
		targets = TargetDiscovery.Discover(options);
		Exception? policyFailure = null;
		if (refreshPolicy) {
			try {
				policy.Desired = (await api.GetDeploymentsAsync(ct)).Desired.Where(d => d.TargetId == "agents").ToList();
				SavePolicy();
			} catch (HttpRequestException ex) { policyFailure = ex; } catch (BackgroundServiceApiException ex) when ((int)ex.StatusCode >= 500) { policyFailure = ex; } catch (OperationCanceledException ex) when (!ct.IsCancellationRequested) { policyFailure = ex; }
		}
		sync.SetDeliveryPolicies(policy.Desired);
		foreach (var released in policy.Desired.Where(selection => selection.Action == "reshared-local"))
			await ReleaseResharedExceptionAsync(released, ct);
		// Scope changes take effect before collecting or uploading another external edit.
		foreach (var selection in policy.Desired.Where(d => d.Action is "keep-local" or "stop-retain")) {
			var id = new SkillId(selection.SkillId);
			if (policy.IsComplete(selection)) {
				await sync.RetainEditsLocallyAsync(id, ct);
				continue;
			}
			var owned = await engine.ListAsync(ct);
			var existing = owned.FirstOrDefault(d => d.TargetId.Value == "agents" && d.SkillId == id);
			string? retainedPath = existing?.Path;
			if (selection.Action == "keep-local" && retainedPath is null) {
				var retainedId = selection.LocalSkillId ?? policy.Associations.GetValueOrDefault(selection.SkillId)?.LocalSkillId;
				if (retainedId is { } chosen) retainedPath = local.Refresh(new SkillId(chosen)).Directory;
				else if ((await sync.ListSkillStatesAsync(ct)).FirstOrDefault(s => s.SkillId == id) is { } state)
					retainedPath = Path.Combine(targets.Single(t => t.TargetId.Value == "agents").DeploymentRoot, EntryName(id, state.Name, null));
			}
			if (retainedPath is null) continue;
			await RetainAsync(selection, retainedPath, owned, ct, capturing: true);
		}
		var scan = await engine.ScanDetailedAsync(ct);
		foreach (var edit in scan.Edits) {
			if (policy.LocalExceptionPaths.Values.Any(path => SameDeploymentEntry(path, edit.Deployment.Path))) {
				await sync.RetainEditsLocallyAsync(edit.Deployment.SkillId, ct);
				continue;
			}
			var selected = policy.Desired.FirstOrDefault(d => d.SkillId == edit.Snapshot.SkillId.Value);
			if (selected?.Action is "keep-local" or "stop-retain" or "stop-remove" or "delete" or "discard-local" or "reshared-local") continue;
			if (edit.Snapshot.Scope != SkillScope.Shared) continue;
			var snapshot = await WithInstalledExecutableBitsAsync(edit, ct);
			// A pending "use local everywhere" choice queues its own publication of this skill.
			if (IsPublishingLocalVersion(selected))
				await sync.QueueEditAsync(EditOperation(edit), edit.Deployment.AppliedRevision, snapshot, ct);
			else await sync.ReplaceUnsentEditAsync(edit.Deployment.SkillId, EditOperation(edit), edit.Deployment.AppliedRevision, snapshot, ct);
		}
		// A folder edited back to its installed revision no longer has anything to send.
		var unsent = (await sync.ListPendingAsync(ct)).Where(e => e.Kind == LocalOperationKind.Publish).Select(e => e.SkillId).ToHashSet();
		foreach (var clean in (await engine.ListAsync(ct)).Where(d => d.TargetId.Value == "agents" && unsent.Contains(d.SkillId) &&
			!scan.Edits.Any(e => e.Deployment == d) && !scan.Issues.Any(i => i.Deployment == d))) {
			if (!IsPublishingLocalVersion(policy.Desired.FirstOrDefault(d => d.SkillId == clean.SkillId.Value)))
				await sync.ReplaceUnsentEditAsync(clean.SkillId, null, null, null, ct);
		}
		// Preserve offline edits, but never publish against a stale scope policy.
		if (policyFailure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(policyFailure).Throw();
	}

	private async Task<IReadOnlyList<Skillhold.AgentAdapters.LocalSkillInventoryItem>> ReportInventoryAsync(
		DeploymentScanResult scan, CancellationToken ct) {
		var owned = (await engine.ListAsync(ct)).Where(d => !scan.Issues.Any(i => i.Deployment == d) && !scan.Edits.Any(e => e.Deployment == d)).ToArray();
		var items = local.List(DiscoverLocalEntries(owned, await SharedSkillFoldersAsync(ct)));
		// Discovery omits clean owned folders. Retained inventory metadata for
		// those paths is provenance, not a second missing personal copy.
		var personalItems = items.Where(item => !owned.Any(deployment => item.Directory is not null &&
			SamePath(item.Directory, deployment.Path)));
		var inventory = new DeploymentInventoryRequest(targets.Where(t => t.TargetId.Value == "agents").Select(ToTransport).ToArray(),
			personalItems.Select(item => {
				var dirtyDeployment = scan.Edits.FirstOrDefault(e => SamePath(e.Deployment.Path, item.Directory!));
				var association = policy.Associations.FirstOrDefault(p => p.Value.LocalSkillId == item.SkillId.Value);
				if (dirtyDeployment is not null && association.Value is null)
					association = new(dirtyDeployment.Deployment.SkillId.Value, new(item.SkillId.Value, "following"));
				var relation = association.Value?.Relationship;
				return new Skillhold.Contracts.Transport.LocalSkillInventoryItem(item.SkillId.Value, item.Name, item.RevisionId?.Value,
					item.Origin == LocalSkillOrigin.System ? "system" : "personal",
					item.Status.ToString().ToLowerInvariant(), item.Targets.Count > 0 ? item.Targets[0].Value : null,
					item.Targets.Select(t => t.Value).ToArray(), item.Directory,
					relation is null or "stopped" ? null : association.Key,
					relation is "stopped" ? null : relation, ReportedDescription(item));
			}).ToArray());
		// The server refuses reports over 2 MiB. Listing the skills matters more than describing them.
		if (JsonSerializer.SerializeToUtf8Bytes(inventory, AgentJson.Default.DeploymentInventoryRequest).Length > 2 * 1024 * 1024)
			inventory = inventory with { LocalSkills = inventory.LocalSkills.Select(skill => skill with { Description = null }).ToArray() };
		await api.ReportInventoryAsync(inventory, ct);
		return items;
	}

	private static string? ReportedDescription(Skillhold.AgentAdapters.LocalSkillInventoryItem item) {
		const int maximum = Skillhold.Contracts.Transport.LocalSkillInventoryItem.MaxDescriptionLength;
		// The Library labels built-in skills itself.
		if (item.Origin is LocalSkillOrigin.System) return null;
		var text = item.Description?.Trim();
		if (string.IsNullOrEmpty(text)) return null;
		if (text.Length <= maximum) return text;
		var end = maximum - 1;
		if (char.IsHighSurrogate(text[end - 1])) end--;
		return text[..end].TrimEnd() + "…";
	}

	public async Task ReconcileAsync(CancellationToken ct) {
		targets = TargetDiscovery.Discover(options);
		// One scan serves the whole pass. The engine re-reads each copy before changing it,
		// so an edit made after this scan is refused there and captured next cycle.
		var scan = await engine.ScanDetailedAsync(ct);
		var edits = scan.Edits.Where(e => e.Deployment.TargetId.Value == "agents").ToDictionary(e => e.Deployment.SkillId);
		var items = await ReportInventoryAsync(scan, ct);
		var desired = await api.GetDeploymentsAsync(ct);
		policy.Desired = desired.Desired.Where(d => d.TargetId == "agents").ToList(); SavePolicy();
		var before = await LocalStateFingerprintAsync(ct);
		var states = (await sync.ListSkillStatesAsync(ct)).ToDictionary(s => s.SkillId);
		var reports = new List<DeploymentObservation>();
		var target = targets.Single(t => t.TargetId.Value == "agents");
		foreach (var selection in policy.Desired) {
			var id = new SkillId(selection.SkillId);
			var existing = (await engine.ListAsync(ct)).FirstOrDefault(d => d.TargetId.Value == "agents" && d.SkillId == id);
			Guid? localId = null; Guid? localRevision = null;
			try {
				states.TryGetValue(id, out var state);
				var completed = policy.IsComplete(selection);
				if (selection.Action == "reshared-local") {
					await ReleaseResharedExceptionAsync(selection, ct);
					reports.Add(new("agents", selection.SkillId, selection.OperationId, null, null, "disabled"));
					continue;
				}
				var action = completed && selection.Action is "use-shared" or "use-local-everywhere" ? "follow" : selection.Action;
				if (action == "reshare") {
					// Accepted explicit sharing releases this identity's exception. Equal-folder
					// adoption still refuses edits made after the promoted snapshot was read.
					policy.LocalExceptionPaths.Remove(selection.SkillId);
					policy.Associations.Remove(selection.SkillId);
					SavePolicy();
					action = "follow";
				}
				var destination = state?.Name is { } sharedName ? Path.Combine(target.DeploymentRoot, EntryName(id, sharedName, existing)) : existing?.Path;
				if (action != "keep-local" && policy.LocalExceptionPaths.Any(exception =>
					((destination is not null && SameDeploymentEntry(exception.Value, destination)) ||
					(existing is not null && SameDeploymentEntry(exception.Value, existing.Path))) &&
					!(exception.Key == selection.SkillId && action is "use-shared" or "use-local-everywhere" or "discard-local")))
					throw new DeploymentOwnershipException("This folder is kept locally on this computer.");
				if (action is "stop-retain" or "keep-local") {
					if (!completed) {
						if (existing is null && (action == "keep-local" || selection.ExpectedSharedRevisionId is not null)) {
							if (action == "stop-retain" && selection.ExpectedSharedRevisionId is { } retained)
								state = await sync.EnsureRetentionSourceAsync(id, new RevisionId(retained), ct);
							if (state?.AppliedRevisionId is not { } applied) throw new DeploymentUnavailableException("revision_pending");
							var snapshot = await snapshots.ReadAsync(id, applied, ct);
							var entryName = EntryName(id, snapshot.Name, null);
							var path = Path.Combine(target.DeploymentRoot, entryName);
							string? expectedRetained = null;
							if (action == "stop-retain") {
								var retentionCandidate = selection.LocalSkillId is { } selected ? items.FirstOrDefault(i => i.SkillId.Value == selected)
									: items.FirstOrDefault(i => IsDestination(i.Directory!, target.DeploymentRoot, entryName));
								if (retentionCandidate is not null) {
									if (retentionCandidate.Origin is LocalSkillOrigin.System)
										throw new DeploymentOwnershipException("Built-in and plugin-owned skills cannot change scope.");
									localId = retentionCandidate.SkillId.Value; localRevision = retentionCandidate.RevisionId?.Value;
									if (selection.ExpectedLocalRevisionId is { } expectedLocal) {
										var current = local.Read(retentionCandidate.SkillId);
										if (retentionCandidate.SkillId.Value != selection.LocalSkillId || current.RevisionId.Value != expectedLocal)
											throw new DeploymentDirtyException("The local version changed before retention.");
										expectedRetained = PortableSkillSnapshot.Create(id, snapshot.RevisionId, snapshot.Name, current.Files, SkillScope.Shared).ManifestSha256;
									}
								}
							}
							if (action == "stop-retain" || !EntryExists(path)) {
								await engine.ApplyAsync(new(target.TargetId, id, StableOperation($"materialize:{selection.OperationId}"),
									target.DeploymentRoot, entryName, true, snapshot, ExpectedExistingManifestSha256: expectedRetained), ct);
								existing = (await engine.ListAsync(ct)).First(d => d.SkillId == id && d.TargetId.Value == "agents");
							}
						}
						var pathToKeep = existing?.Path ?? (selection.LocalSkillId is { } keptId ? local.Refresh(new SkillId(keptId)).Directory : destination);
						items = await RetainAsync(selection, pathToKeep, await engine.ListAsync(ct), ct);
					} else {
						// Repair completion receipts written by an interrupted older run.
						await sync.RetainEditsLocallyAsync(id, ct);
					}
					var copy = policy.Associations.TryGetValue(selection.SkillId, out var association)
						? local.Refresh(new SkillId(association.LocalSkillId)) : null;
					localId = copy?.SkillId.Value;
					localRevision = copy?.RevisionId?.Value;
					if (action == "keep-local" && copy?.Status != LocalSkillInventoryStatus.Available)
						throw new DeploymentDirtyException("The computer-specific copy is unavailable.");
					reports.Add(new("agents", selection.SkillId, selection.OperationId, localRevision, null,
						action == "keep-local" ? "local" : localId is null ? "not-present" : "retained", LocalSkillId: localId));
					continue;
				}
				if (action == "discard-local") {
					if (state?.TombstoneRevisionId?.Value != selection.ExpectedSharedRevisionId)
						throw new DeploymentDirtyException("The shared deletion changed.");
					if (!completed) {
						if (selection.LocalSkillId is not { } discarded || selection.ExpectedLocalRevisionId is not { } expected)
							throw new DeploymentDirtyException("Read the computer's current version first.");
						var discardedItem = local.Refresh(new SkillId(discarded));
						if (discardedItem.Origin is LocalSkillOrigin.System ||
							!(existing is not null ? SameDeploymentEntry(discardedItem.Directory!, existing.Path) :
								IsDestination(discardedItem.Directory!, target.DeploymentRoot, state?.Name)))
							throw new DeploymentOwnershipException("The selected local version does not belong to this shared installation.");
						local.Delete(discardedItem.SkillId, new RevisionId(expected), new OperationId(selection.OperationId));
						if (existing is not null) await engine.RelinquishAsync(existing.TargetId, id, ct);
						await CompleteResolutionAsync(selection, ct);
					} else await sync.RetainEditsLocallyAsync(id, ct);
					reports.Add(new("agents", selection.SkillId, selection.OperationId, null, null, "disabled")); continue;
				}
				if (action is "stop-remove" or "delete") {
					if (existing is not null) {
						if (edits.ContainsKey(id) || (await sync.ListPendingAsync(ct)).Any(e => e.SkillId == id)) throw new DeploymentDirtyException("This computer has unsent edits. Keep a local version before removing it.");
						await engine.ApplyAsync(new(target.TargetId, id, new OperationId(selection.OperationId), target.DeploymentRoot, existing.Name, false), ct);
					}
					reports.Add(new("agents", selection.SkillId, selection.OperationId, null, null, "disabled")); continue;
				}
				if (state?.AppliedRevisionId is not { } revision) throw new DeploymentUnavailableException("revision_pending");
				Skillhold.AgentAdapters.LocalSkillInventoryItem? FindCandidate(string entryName) {
					var associatedId = selection.LocalSkillId ?? (policy.Associations.TryGetValue(selection.SkillId, out var previousAssociation)
						&& previousAssociation.Relationship == "exception" ? previousAssociation.LocalSkillId : (Guid?)null);
					return (associatedId is { } chosen ? items.FirstOrDefault(i => i.SkillId.Value == chosen) : null)
						?? items.FirstOrDefault(i => IsDestination(i.Directory!, target.DeploymentRoot, entryName));
				}
				void Follow(Skillhold.AgentAdapters.LocalSkillInventoryItem? copy) {
					if (copy is null) return;
					policy.Associations[selection.SkillId] = new(copy.SkillId.Value, "following");
					SavePolicy();
				}
				var installation = StableOperation($"automatic:{selection.OperationId}:{revision}");
				if (action == "follow" && existing is not null && engine.IsUpToDate(existing, installation, revision, target.DeploymentRoot)) {
					Follow(FindCandidate(existing.Name));
					reports.Add(new("agents", selection.SkillId, selection.OperationId, revision.Value, revision.Value, "applied"));
					continue;
				}
				var shared = await snapshots.ReadAsync(id, revision, ct);
				var name = EntryName(id, shared.Name, existing);
				var candidate = FindCandidate(name);
				if (candidate is not null) { localId = candidate.SkillId.Value; localRevision = candidate.RevisionId?.Value; }
				string? expectedExisting = null;
				string? resolvedOwned = null;
				SkillId? retireLocal = null;
				RevisionId? retireRevision = null;
				if (action is "use-shared" or "use-local-everywhere") {
					if (candidate?.Origin is LocalSkillOrigin.System)
						throw new DeploymentOwnershipException("Built-in and plugin-owned skills cannot change scope.");
					var published = action == "use-local-everywhere" && await sync.IsEditReplaceableAsync(new OperationId(selection.OperationId), ct);
					if (!published && revision.Value != selection.ExpectedSharedRevisionId) throw new DeploymentDirtyException("The shared revision changed.");
					if (candidate is not null && !published) {
						if (candidate.SkillId.Value != selection.LocalSkillId || candidate.RevisionId?.Value != selection.ExpectedLocalRevisionId)
							throw new DeploymentDirtyException("The local revision changed.");
						var localSnapshot = local.Read(candidate.SkillId);
						if (localSnapshot.RevisionId.Value != selection.ExpectedLocalRevisionId)
							throw new DeploymentDirtyException("The local version changed while reading.");
						if (action == "use-local-everywhere") {
							var update = PortableSkillSnapshot.Create(id, localSnapshot.RevisionId, shared.Name, localSnapshot.Files, SkillScope.Shared);
							await sync.QueueEditAsync(new OperationId(selection.OperationId), new RevisionId(selection.ExpectedSharedRevisionId!.Value), update, ct);
							throw new DeploymentUnavailableException("publishing_local_version");
						}
						if (!IsDestination(candidate.Directory!, target.DeploymentRoot, name)) {
							retireLocal = candidate.SkillId; retireRevision = localSnapshot.RevisionId;
						} else {
							expectedExisting = PortableSkillSnapshot.Create(id, shared.RevisionId, shared.Name, localSnapshot.Files, SkillScope.Shared).ManifestSha256;
							if (existing is not null) resolvedOwned = PortableSkillSnapshot.Create(id, existing.AppliedRevision,
								existing.Name, localSnapshot.Files, SkillScope.Shared).ManifestSha256;
						}
					} else if (candidate is null && action == "use-local-everywhere" && !published)
						throw new DeploymentDirtyException("The local version is unavailable.");
				}
				if (action == "use-local-everywhere" && candidate is not null &&
					!IsDestination(candidate.Directory!, target.DeploymentRoot, name) && Directory.Exists(candidate.Directory)) {
					if (candidate.RevisionId?.Value != selection.ExpectedLocalRevisionId)
						throw new DeploymentDirtyException("The retained local version changed after publication.");
					retireLocal = candidate.SkillId; retireRevision = new RevisionId(selection.ExpectedLocalRevisionId!.Value);
				}
				var dirtyEdit = edits.GetValueOrDefault(id);
				var replaceable = dirtyEdit is not null && await sync.IsEditReplaceableAsync(EditOperation(dirtyEdit), ct)
					? dirtyEdit.Snapshot.ManifestSha256 : null;
				var result = await engine.ApplyAsync(new(target.TargetId, id, installation, target.DeploymentRoot, name, true, shared,
					resolvedOwned ?? replaceable, expectedExisting), ct);
				if (retireLocal is { } retired && retireRevision is { } retainedRevision)
					local.Delete(retired, retainedRevision, StableOperation($"rejoin-retain:{selection.OperationId}"));
				if (action is "use-shared" or "use-local-everywhere") {
					await CompleteResolutionAsync(selection, ct);
				} else Follow(candidate);
				reports.Add(new("agents", selection.SkillId, selection.OperationId, shared.RevisionId.Value, result.Deployment?.AppliedRevision.Value, "applied"));
			} catch (DeploymentUnavailableException ex) {
				reports.Add(new("agents", selection.SkillId, selection.OperationId, localRevision, existing?.AppliedRevision.Value, "pending", ex.Code, localId));
			} catch (Exception ex) when (ex is DeploymentDirtyException or DeploymentOwnershipException or LocalSkillRevisionConflictException) {
				reports.Add(new("agents", selection.SkillId, selection.OperationId, localRevision, existing?.AppliedRevision.Value, "conflict", "versions_differ", localId));
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or PortableLibraryValidationException or KeyNotFoundException) {
				reports.Add(new("agents", selection.SkillId, selection.OperationId, localRevision, existing?.AppliedRevision.Value, "failed", "delivery_unavailable", localId));
			}
		}
		foreach (var report in reports) await RecordNotificationAsync(report, states.GetValueOrDefault(new SkillId(report.SkillId))?.Name, ct);
		await api.ReportDeploymentsAsync(new(reports, NextObservationSequence(desired.ObservationSequence)), ct);
		LastObservations = reports.ToArray();
		// Report again only when this pass changed what the dashboard shows.
		if (await LocalStateFingerprintAsync(ct) != before)
			await ReportInventoryAsync(await engine.ScanDetailedAsync(ct), ct);
	}

	private async Task<string> LocalStateFingerprintAsync(CancellationToken ct) =>
		JsonSerializer.Serialize(await engine.ListAsync(ct), StateJson.Default.IReadOnlyListDeploymentRecord) +
		JsonSerializer.Serialize(policy, StateJson.Default.PolicyState);

	// Capture must detach before uploading edits. Reconciliation can also arrive here
	// after materializing a missing copy or receiving a newer selection.
	private async Task<IReadOnlyList<Skillhold.AgentAdapters.LocalSkillInventoryItem>> RetainAsync(
		DeploymentSelection selection, string? path, IReadOnlyList<DeploymentRecord> owned, CancellationToken ct, bool capturing = false) {
		var keep = selection.Action == "keep-local";
		if (keep && path is not null) {
			policy.LocalExceptionPaths[selection.SkillId] = path;
			SavePolicy();
		}
		var claims = owned.Where(d => path is not null && SameDeploymentEntry(d.Path, path)).ToArray();
		var existing = claims.FirstOrDefault(d => d.SkillId.Value == selection.SkillId) ?? (keep ? claims.FirstOrDefault() : null);
		if (existing is not null) {
			try { await engine.RelinquishAsync(existing.TargetId, existing.SkillId, ct); } catch (IOException) when (capturing) { return []; }
			foreach (var claim in claims.Where(c => c.SkillId.Value != selection.SkillId))
				await sync.RetainEditsLocallyAsync(claim.SkillId, ct);
		}
		var items = local.List(DiscoverLocalEntries(await engine.ListAsync(ct), await SharedSkillFoldersAsync(ct)));
		var item = !capturing && selection.LocalSkillId is { } selected ? items.FirstOrDefault(i => i.SkillId.Value == selected)
			: items.FirstOrDefault(i => path is not null && SameDeploymentEntry(i.Directory!, path));
		// A cached revision may have been downloaded before the first installation. A chosen
		// keeper whose folder went missing is rebuilt by reconciliation before it completes.
		if (item is null && (keep || selection.ExpectedSharedRevisionId is not null)) {
			if (capturing) return items;
			throw new DeploymentDirtyException("The computer-specific copy is unavailable.");
		}
		if (item is not null) {
			if (item.Origin is LocalSkillOrigin.System) {
				if (capturing) return items; // Reconciliation reports the conflict for this skill.
				throw new DeploymentOwnershipException("Built-in and plugin-owned skills cannot change scope.");
			}
			policy.Associations[selection.SkillId] = new(item.SkillId.Value, keep ? "exception" : "stopped");
		}
		await sync.RetainEditsLocallyAsync(new SkillId(selection.SkillId), ct);
		policy.Completed[selection.SkillId] = selection.OperationId;
		SavePolicy();
		return items;
	}

	private async Task ReleaseResharedExceptionAsync(DeploymentSelection selection, CancellationToken ct) {
		var id = new SkillId(selection.SkillId);
		var existing = (await engine.ListAsync(ct)).FirstOrDefault(item => item.TargetId.Value == "agents" && item.SkillId == id);
		if (existing is not null) await engine.RelinquishAsync(existing.TargetId, id, ct);
		await CompleteResolutionAsync(selection, ct);
	}

	private async Task CompleteResolutionAsync(DeploymentSelection selection, CancellationToken ct) {
		await sync.RetainEditsLocallyAsync(new SkillId(selection.SkillId), ct);
		policy.LocalExceptionPaths.Remove(selection.SkillId);
		policy.Associations.Remove(selection.SkillId);
		policy.Completed[selection.SkillId] = selection.OperationId;
		SavePolicy();
	}

	private static bool IsDestination(string path, string root, string? name) => name is not null &&
		SamePath(Path.GetDirectoryName(path)!, root) && PortablePath.GetCollisionKey(Path.GetFileName(path)) == PortablePath.GetCollisionKey(name);

	private async Task RecordNotificationAsync(DeploymentObservation report, string? skillName, CancellationToken ct) {
		var entity = StableOperation($"notification-deployment:{report.TargetId}:{report.SkillId:D}").Value;
		if (report.Status is "applied" or "disabled" or "local" or "retained" or "not-present") {
			if (withoutNotification.Contains(report.SkillId)) return;
			await sync.NotificationJournal.ResolveEntityAsync(entity, ct);
			withoutNotification.Add(report.SkillId);
			return;
		}
		if (report.Status == "pending" && report.ErrorCode is "revision_pending" or "publishing_local_version") return;
		if (report.Status is not ("failed" or "conflict" or "pending")) return;
		withoutNotification.Remove(report.SkillId);
		var kind = report.Status == "conflict" ? NotificationKind.Conflict : NotificationKind.Failure;
		await sync.NotificationJournal.AppendEpisodeAsync(new NotificationEvent(
			$"deployment:{report.TargetId}:{report.SkillId:D}:{report.OperationId:D}:{report.Status}:{report.ErrorCode}",
			kind,
			NotificationOrigin.BackgroundService,
			SourceDeviceId: sync.NotificationDeviceId,
			SourceDeviceName: sync.NotificationDeviceName,
			SkillId: report.SkillId,
			SkillName: skillName,
			RevisionId: report.LocalRevisionId,
			EntityId: entity,
			Code: report.ErrorCode), ct);
	}

	public async Task PollCommandsAsync(CancellationToken ct) => await RunCommandsAsync(await api.PollLocalCommandsAsync(ct), ct);

	internal async Task RunCommandsAsync(LocalSkillCommandListResponse received, CancellationToken ct) {
		foreach (var command in received.Commands) {
			LocalSkillCommandResponse response;
			try {
				var request = command.Request;
				var skillId = new SkillId(request.SkillId);
				var operation = new OperationId(request.OperationId);
				var expected = new RevisionId(request.ExpectedRevisionId ?? Guid.Empty);
				switch (request.Action) {
					case "read":
						var read = local.Read(skillId);
						if (read.Files.Sum(f => ((f.SizeBytes + 2) / 3) * 4) > 6 * 1024 * 1024) {
							response = new("failed", ErrorCode: "local_transfer_limit");
							break;
						}
						response = new("ok", read.SkillId.Value, read.RevisionId.Value, read.Name,
							read.Files.Select(f => new LibraryFileInput(f.RelativePath, Convert.ToBase64String(f.Content.Span), f.IsExecutable)).ToArray());
						break;
					case "delete":
						var deleted = local.Delete(skillId, expected, operation);
						response = new("ok", deleted.SkillId.Value, deleted.RevisionId?.Value, deleted.Name);
						break;
					case "edit":
						var proposed = PortableSkillSnapshot.Create(skillId, RevisionId.New(), request.Name ?? local.Read(skillId).Name,
							(request.Files ?? []).Select(f => new PortableSkillFile(f.RelativePath, Convert.FromBase64String(f.ContentBase64), f.IsExecutable)), SkillScope.LocalOnly);
						var edited = local.Edit(skillId, expected, operation, proposed);
						response = new("ok", edited.SkillId.Value, edited.RevisionId?.Value, edited.Name);
						break;
					case "promote":
						var promotion = local.Promote(skillId, expected, operation);
						await sync.QueuePromotionAsync(operation, promotion.Snapshot, ct);
						policy.Associations[promotion.Snapshot.SkillId.Value] = new(skillId.Value, "source"); SavePolicy();
						response = new("ok", promotion.Snapshot.SkillId.Value, promotion.Snapshot.RevisionId.Value, promotion.Snapshot.Name);
						break;
					default: throw new InvalidOperationException("Unsupported local command.");
				}
			} catch (LocalSkillRevisionConflictException ex) {
				response = new("conflict", RevisionId: ex.CurrentRevision?.Value, ErrorCode: "local_revision_changed");
			} catch (PortableLibraryLimitException) {
				response = new("failed", ErrorCode: "local_skill_too_large");
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or FormatException or PortableLibraryValidationException or KeyNotFoundException or InvalidDataException) {
				response = new("failed", ErrorCode: "local_command_failed");
			}
			await api.CompleteLocalCommandAsync(command.RequestId, response, ct);
		}
	}

	// Folders that hold a shared skill, or sit where one belongs. They stay listed without a
	// SKILL.md so the owner can still resolve a conflict or see an edit that removed the file.
	private async Task<Func<string, bool>> SharedSkillFoldersAsync(CancellationToken ct) {
		var root = targets.Single(t => t.TargetId.Value == "agents").DeploymentRoot;
		var paths = (await engine.ListAsync(ct)).Select(d => d.Path).Concat(policy.LocalExceptionPaths.Values).ToArray();
		var names = (await sync.ListSkillStatesAsync(ct)).Where(s => s.TombstoneRevisionId is null).Select(s => s.Name).ToArray();
		return directory => paths.Any(path => SameDeploymentEntry(path, directory)) || names.Any(name => IsDestination(directory, root, name));
	}

	private static bool HasSkillFile(string directory) {
		try {
			return Directory.EnumerateFiles(directory).Any(file =>
				string.Equals(Path.GetFileName(file), "SKILL.md", StringComparison.OrdinalIgnoreCase));
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			return true; // The inventory reports why it cannot read the folder.
		}
	}

	private IEnumerable<LocalSkillDiscovery> DiscoverLocalEntries(IReadOnlyList<DeploymentRecord> owned, Func<string, bool> isShared) {
		foreach (var target in targets)
			foreach (var root in target.ConsumedPersonalRoots) {
				if (!Directory.Exists(root.Path) || HasReparseAncestor(root.Path)) continue;
				foreach (var directory in Directory.EnumerateDirectories(root.Path)) {
					if (Path.GetFileName(directory).StartsWith('.') ||
						owned.Any(d => SamePath(d.Path, directory))) continue;
					// Agents also keep caches and leftover folders here.
					if (!HasSkillFile(directory) && !isShared(directory)) continue;
					yield return new(directory, target.TargetId, root.Kind == SkillRootKind.BuiltIn ? LocalSkillOrigin.System : LocalSkillOrigin.PersonalUnmanaged);
				}

			}
	}

	private long NextObservationSequence(long serverSequence) {
		var localSequence = File.Exists(sequencePath)
			? long.Parse(File.ReadAllText(sequencePath), System.Globalization.CultureInfo.InvariantCulture) : 0;
		var next = checked(Math.Max(localSequence, serverSequence) + 1);
		var temporary = sequencePath + ".tmp";
		using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None)) {
			stream.Write(Encoding.UTF8.GetBytes(next.ToString(System.Globalization.CultureInfo.InvariantCulture)));
			stream.Flush(flushToDisk: true);
		}
		File.Move(temporary, sequencePath, overwrite: true);
		return next;
	}

	private static bool HasReparseAncestor(string path) {
		for (DirectoryInfo? current = new(path); current is not null; current = current.Parent)
			if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0) return true;
		return false;
	}

	private static bool SameDeploymentEntry(string a, string b) =>
		SamePath(Path.GetDirectoryName(Path.GetFullPath(a))!, Path.GetDirectoryName(Path.GetFullPath(b))!) &&
		PortablePath.GetCollisionKey(Path.GetFileName(a)) == PortablePath.GetCollisionKey(Path.GetFileName(b));

	private static bool SamePath(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b),
		OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
	private static string EntryName(SkillId id, string? name, DeploymentRecord? existing) {
		return name is not null && !PortablePath.NormalizeAndValidate(name).Contains('/') ? name : existing?.Name ?? $"skillhold-{id.Value:N}";
	}

	private static bool EntryExists(string path) {
		try { _ = File.GetAttributes(path); return true; } catch (FileNotFoundException) { return false; } catch (DirectoryNotFoundException) { return false; }
	}

	// Windows cannot record executable bits, so files keep the flags of the installed revision.
	private async Task<PortableSkillSnapshot> WithInstalledExecutableBitsAsync(DeploymentEdit edit, CancellationToken ct) {
		if (!OperatingSystem.IsWindows()) return edit.Snapshot;
		var executable = (await snapshots.ReadAsync(edit.Deployment.SkillId, edit.Deployment.AppliedRevision, ct)).Files
			.Where(file => file.IsExecutable).Select(file => file.RelativePath).ToHashSet(StringComparer.Ordinal);
		return executable.Count == 0 ? edit.Snapshot : PortableSkillSnapshot.Create(edit.Snapshot.SkillId, edit.Snapshot.RevisionId,
			edit.Snapshot.Name, edit.Snapshot.Files.Select(file => new PortableSkillFile(file.RelativePath, file.Content.ToArray(),
				executable.Contains(file.RelativePath))), edit.Snapshot.Scope);
	}

	private bool IsPublishingLocalVersion(DeploymentSelection? selection) =>
		selection is { Action: "use-local-everywhere" } && !policy.IsComplete(selection);

	// The installation's own operation separates an edit from the same bytes in an earlier installation.
	private static OperationId EditOperation(DeploymentEdit edit) => StableOperation(
		$"copy:{edit.Deployment.TargetId}:{edit.Snapshot.SkillId}:{edit.Deployment.OperationId}:{edit.Deployment.AppliedRevision}:{edit.Snapshot.ManifestSha256}");
	private static OperationId StableOperation(string text) => new(new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0, 16)));
	private static TargetInventoryItem ToTransport(TargetDiscoveryResult target) => new(target.TargetId.Value,
		target.IsInstalledOrConfigured || target.HasExplicitRootOverride ? "available" : "unavailable", target.DeploymentRoot,
		target.ConsumedPersonalRoots.Select(r => r.Path).ToArray(), [], null);

	private static TargetDiscoveryOptions LoadOptions(string configRoot) {
		var path = Path.Combine(configRoot, "targets.json");
		if (File.Exists(path))
			return JsonSerializer.Deserialize(File.ReadAllText(path), StateJson.Default.TargetDiscoveryOptions)
				?? throw new InvalidDataException("Target configuration is empty.");
		var home = Environment.GetEnvironmentVariable("SKILLHOLD_TARGET_HOME");
		return string.IsNullOrWhiteSpace(home) ? TargetDiscoveryOptions.ForCurrentUser() : new TargetDiscoveryOptions(home);
	}

	private sealed class DeploymentUnavailableException(string code) : Exception {
		public string Code { get; } = code;
	}
}