using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Skillhold.Contracts;
using Skillhold.SyncCore;

namespace Skillhold.AgentAdapters;

public enum LocalSkillOrigin {
	PersonalUnmanaged,
	PluginManaged,
	System,
	Managed,
}

public enum LocalSkillInventoryStatus {
	Available,
	Missing,
	Invalid,
}

public sealed record LocalSkillDiscovery(string Directory, TargetId Target, LocalSkillOrigin Origin);

public sealed record LocalSkillInventoryItem(
	SkillId SkillId,
	string Name,
	LocalSkillOrigin Origin,
	LocalSkillInventoryStatus Status,
	RevisionId? RevisionId,
	IReadOnlyList<TargetId> Targets,
	string? Error = null,
	SkillId? SourceDiscoveryId = null,
	string? Directory = null);

public sealed record LocalSkillProvenance(SkillId LocalSkillId, SkillId SharedSkillId);

public sealed record LocalSkillPromotion(PortableSkillSnapshot Snapshot, SkillId LocalSkillId, RevisionId LocalRevisionId);

public sealed class LocalSkillRevisionConflictException(RevisionId? currentRevision)
	: InvalidOperationException("The local skill changed. Read its current revision before editing or importing.") {
	public RevisionId? CurrentRevision { get; } = currentRevision;
}

/// <summary>
/// Device-owned local-only inventory. The caller supplies personal discovery entries and a
/// dedicated local root outside the shared synchronization cache. Only metadata is indexed;
/// personal bytes stay at their owning location. Explicit saves retain recoverable local revisions.
/// Contents never enter LocalSnapshotStore or LocalSyncDatabase.
/// An owning process must serialize access to this root (normally with its agent state lock).
/// </summary>
public sealed class LocalSkillInventory {
	private const int IndexVersion = 1;
	private static readonly ConcurrentDictionary<string, object> Gates = new(
		OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
	private readonly string root;
	private readonly string contentRoot;
	private readonly string promotionRoot;
	private readonly string indexPath;
	private readonly LocalSkillScanner scanner;
	private readonly PortableLibraryLimits limits;
	private readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web);
	private readonly object gate;
	private InventoryIndex index;

	public LocalSkillInventory(string localRoot, PortableLibraryLimits? limits = null) {
		ArgumentException.ThrowIfNullOrWhiteSpace(localRoot);
		root = Path.GetFullPath(localRoot);
		gate = Gates.GetOrAdd(root, static _ => new object());
		RejectLinkedAncestors(root);
		contentRoot = Path.Combine(root, "content");
		promotionRoot = Path.Combine(root, "promotions");
		indexPath = Path.Combine(root, "inventory.json");
		this.limits = limits ?? PortableLibraryLimits.Default;
		this.limits.Validate();
		scanner = new LocalSkillScanner(new LocalSkillScannerOptions { Limits = this.limits, ExcludeSkillholdMetadata = false });
		Directory.CreateDirectory(contentRoot);
		Directory.CreateDirectory(promotionRoot);
		RejectLinkedAncestors(contentRoot);
		RejectLinkedAncestors(promotionRoot);
		RestrictDirectory(root);
		RestrictDirectory(contentRoot);
		RestrictDirectory(promotionRoot);
		lock (gate) {
			index = LoadIndex();
			RecoverPending();
		}
	}

	/// <summary>Refreshes caller-discovered personal entries and managed source metadata.</summary>
	public IReadOnlyList<LocalSkillInventoryItem> List(IEnumerable<LocalSkillDiscovery> discoveries) =>
		UnderLock(() => ListCore(discoveries));

	private LocalSkillInventoryItem[] ListCore(IEnumerable<LocalSkillDiscovery> discoveries) {
		ArgumentNullException.ThrowIfNull(discoveries);
		var seen = new HashSet<string>(StringComparer.Ordinal);
		foreach (var entry in index.Entries.Values.Where(entry => entry.Origin != LocalSkillOrigin.Managed)) {
			entry.Targets.Clear();
		}

		foreach (var discovery in discoveries) {
			ArgumentNullException.ThrowIfNull(discovery);
			if (discovery.Origin == LocalSkillOrigin.Managed) {
				throw new ArgumentException("Managed entries come from the local inventory.", nameof(discoveries));
			}

			ArgumentException.ThrowIfNullOrWhiteSpace(discovery.Directory);
			var path = Path.GetFullPath(discovery.Directory);
			if (IsWithin(root, path)) {
				throw new ArgumentException("A discovery directory cannot be inside the local inventory.", nameof(discoveries));
			}

			var key = DiscoveryKey(path);
			var firstForPath = seen.Add(key);
			if (!index.Entries.TryGetValue(key, out var entry)) {
				entry = new InventoryEntry {
					SkillId = SkillId.New().ToString(),
					Directory = path,
					Name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
					Origin = discovery.Origin,
				};
				index.Entries.Add(key, entry);
			}

			// A directly discovered directory remains writable even when another target finds an alias first.
			if (firstForPath || entry.Status != LocalSkillInventoryStatus.Available ||
				key == DiscoveryPathKey(Path.TrimEndingDirectorySeparator(path))) {
				entry.Directory = path;
			}
			if (firstForPath) {
				entry.Origin = discovery.Origin;
			}
			// One physical directory may serve multiple targets. Preserve the most
			// restrictive provenance regardless of discovery enumeration order.
			if (discovery.Origin > entry.Origin) {
				entry.Origin = discovery.Origin;
			}
			if (!entry.Targets.Contains(discovery.Target.Value, StringComparer.Ordinal)) {
				entry.Targets.Add(discovery.Target.Value);
			}

			RefreshEntry(entry);
		}

		foreach (var (key, entry) in index.Entries) {
			if (entry.Origin == LocalSkillOrigin.Managed) {
				RefreshEntry(entry);
			} else if (!seen.Contains(key)) {
				entry.Status = LocalSkillInventoryStatus.Missing;
			}
		}

		Save();
		return index.Entries.Values.Select(ToItem).OrderBy(item => item.Name, StringComparer.Ordinal).ToArray();
	}

	/// <summary>Copies an inventoried unmanaged entry. The source path and bytes are left intact.</summary>
	public LocalSkillInventoryItem Import(SkillId discoveredId, RevisionId expectedRevision, OperationId operationId) =>
		UnderLock(() => ImportCore(discoveredId, expectedRevision, operationId));

	private LocalSkillInventoryItem ImportCore(SkillId discoveredId, RevisionId expectedRevision, OperationId operationId) {
		ValidateOperation(operationId);
		var signature = $"import:{discoveredId}:{expectedRevision}";
		var source = GetEntry(discoveredId);
		if (source.Origin is LocalSkillOrigin.System or LocalSkillOrigin.PluginManaged)
			throw new InvalidOperationException("System and plugin skills cannot be imported.");
		if (TryReplay(operationId, signature, out var replay)) {
			return ReplayItem(replay);
		}
		if (source.Origin == LocalSkillOrigin.Managed) {
			throw new InvalidOperationException("This skill is already managed.");
		}

		RefreshEntry(source);
		Save();
		RequireRevision(source, expectedRevision);
		var sourceSnapshot = ScanCurrent(source);
		var newId = DeriveSkillId(operationId, "local-import");
		var newRevision = DeriveRevisionId(operationId, "local-import-revision");
		var snapshot = CopyAs(sourceSnapshot, newId, newRevision, SkillScope.LocalOnly);
		var directory = WriteContent(snapshot);
		var managed = new InventoryEntry {
			SkillId = newId.ToString(),
			Directory = directory,
			Name = snapshot.Name,
			Origin = LocalSkillOrigin.Managed,
			Status = LocalSkillInventoryStatus.Available,
			RevisionId = newRevision.ToString(),
			Fingerprint = Fingerprint(snapshot),
			Targets = source.Targets.ToList(),
			SourceDiscoveryId = discoveredId.ToString(),
		};
		index.Entries.Add(ManagedKey(newId), managed);
		index.Operations.Add(operationId.ToString(), new InventoryOperation(
			signature, newId.ToString(), newRevision.ToString(), snapshot.Name));
		Save();
		return ToItem(managed);
	}

	/// <summary>Explicit content read on the owning device, bounded by portable library limits.</summary>
	public PortableSkillSnapshot Read(SkillId skillId) => UnderLock(() => ReadCore(skillId));

	private PortableSkillSnapshot ReadCore(SkillId skillId) {
		var entry = GetEntry(skillId);
		RefreshEntry(entry);
		Save();
		return ScanCurrent(entry);
	}

	/// <summary>Checks the current source, including external edits, and returns metadata only.</summary>
	public LocalSkillInventoryItem Refresh(SkillId skillId) => UnderLock(() => RefreshCore(skillId));

	private LocalSkillInventoryItem RefreshCore(SkillId skillId) {
		var entry = GetEntry(skillId);
		RefreshEntry(entry);
		Save();
		return ToItem(entry);
	}

	/// <summary>
	/// Applies a complete local-only snapshot at its owning personal location or managed source.
	/// Complete previous and proposed revisions remain retained for recovery.
	/// </summary>
	public LocalSkillInventoryItem Edit(
		SkillId skillId,
		RevisionId expectedRevision,
		OperationId operationId,
		PortableSkillSnapshot proposed) =>
		UnderLock(() => EditCore(skillId, expectedRevision, operationId, proposed));

	private LocalSkillInventoryItem EditCore(
		SkillId skillId,
		RevisionId expectedRevision,
		OperationId operationId,
		PortableSkillSnapshot proposed) {
		ArgumentNullException.ThrowIfNull(proposed);
		ValidateOperation(operationId);
		if (proposed.SkillId != skillId || proposed.Scope != SkillScope.LocalOnly) {
			throw new ArgumentException("An edit requires a complete LocalOnly snapshot for this skill.", nameof(proposed));
		}

		var signature = $"edit:{skillId}:{expectedRevision}:{Fingerprint(proposed)}";
		if (TryReplay(operationId, signature, out var replay)) {
			return ReplayItem(replay);
		}

		var entry = GetEditable(skillId);
		if (entry.PendingDeletion is not null)
			throw new InvalidOperationException("Recover the interrupted delete before editing this skill.");
		if (entry.PendingEdit is null) {
			RefreshEntry(entry);
			Save();
			RequireRevision(entry, expectedRevision);
		} else if (entry.PendingEdit.OperationId != operationId.ToString() || entry.PendingEdit.Signature != signature) {
			throw new InvalidOperationException("Retry the interrupted save before starting another edit.");
		}
		if (entry.Origin == LocalSkillOrigin.PersonalUnmanaged) RejectLinkedAncestors(entry.Directory);
		var revision = DeriveRevisionId(operationId, "local-edit-revision");
		var snapshot = PortableSkillSnapshot.Create(skillId, revision, proposed.Name,
			proposed.Files, SkillScope.LocalOnly, limits);
		var directory = WriteContent(snapshot);
		if (entry.Origin == LocalSkillOrigin.PersonalUnmanaged) {
			PublishPersonal(entry, snapshot, operationId, signature);
		} else {
			entry.Directory = directory;
		}
		entry.Name = snapshot.Name;
		entry.RevisionId = revision.ToString();
		entry.Fingerprint = Fingerprint(snapshot);
		entry.Status = LocalSkillInventoryStatus.Available;
		entry.Error = null;
		entry.PendingEdit = null;
		index.Operations.Add(operationId.ToString(), new InventoryOperation(
			signature, skillId.ToString(), revision.ToString(), snapshot.Name));
		Save();
		return ToItem(entry);
	}

	/// <summary>
	/// Prepares the same identity for explicit sharing. The caller submits this
	/// snapshot through the Stage 03 shared mutation queue; this class never submits it.
	/// </summary>
	public LocalSkillPromotion Promote(SkillId skillId, RevisionId expectedRevision, OperationId operationId) =>
		UnderLock(() => PromoteCore(skillId, expectedRevision, operationId));

	private LocalSkillPromotion PromoteCore(SkillId skillId, RevisionId expectedRevision, OperationId operationId) {
		ValidateOperation(operationId);
		var signature = $"promote:{skillId}:{expectedRevision}";
		if (TryReplay(operationId, signature, out var replay)) {
			var frozenPath = PromotionPath(operationId);
			RejectLinkedAncestors(frozenPath);
			var source = CopyAs(scanner.Scan(frozenPath, skillId, replay.ResultName,
				expectedRevision), skillId, expectedRevision, SkillScope.LocalOnly);
			if (!string.Equals(Fingerprint(source), replay.ResultFingerprint, StringComparison.Ordinal)) {
				throw new InvalidDataException("The retained promotion differs from its recorded snapshot.");
			}
			var shared = CopyAs(source, new SkillId(Guid.Parse(replay.ResultSkillId)),
				new RevisionId(Guid.Parse(replay.ResultRevisionId)), SkillScope.Shared);
			return new LocalSkillPromotion(shared, skillId, expectedRevision);
		}

		var entry = GetEditable(skillId);
		RefreshEntry(entry);
		Save();
		RequireRevision(entry, expectedRevision);
		var local = ScanCurrent(entry);
		var sharedId = skillId;
		var sharedRevision = DeriveRevisionId(operationId, "local-promotion-revision");
		// A promotion copy is never a mutable deployment source. Retries use these exact bytes.
		WriteContentAt(local, PromotionPath(operationId));
		index.Operations.Add(operationId.ToString(), new InventoryOperation(signature,
			sharedId.ToString(), sharedRevision.ToString(), local.Name, Fingerprint(local)));
		Save();
		return new LocalSkillPromotion(CopyAs(local, sharedId, sharedRevision, SkillScope.Shared), skillId, expectedRevision);
	}

	/// <summary>Returns only recorded pre-redesign promotion relationships, without reading skill contents.</summary>
	public IReadOnlyList<LocalSkillProvenance> ListLegacyPromotions() => UnderLock(() =>
		index.Operations.Values.Select(operation => {
			var parts = operation.Signature.Split(':');
			if (parts.Length != 3 || parts[0] != "promote" ||
				!Guid.TryParseExact(parts[1], "D", out var localId) || localId == Guid.Empty ||
				!Guid.TryParseExact(parts[2], "D", out var revision) || revision == Guid.Empty ||
				!Guid.TryParseExact(operation.ResultSkillId, "D", out var sharedId) || sharedId == Guid.Empty ||
				localId == sharedId)
				return null;
			return new LocalSkillProvenance(new SkillId(localId), new SkillId(sharedId));
		}).OfType<LocalSkillProvenance>().Distinct().ToArray(), recoverPending: false);

	/// <summary>Returns import provenance even when the unmanaged original is no longer present.</summary>
	public string? GetImportedOriginalDirectory(SkillId skillId) => UnderLock(() => {
		var entry = GetEntry(skillId);
		return entry.SourceDiscoveryId is { } sourceId
			? GetEntry(new SkillId(Guid.Parse(sourceId))).Directory : null;
	});

	public string GetSourceDirectory(SkillId skillId) => UnderLock(() => GetSourceDirectoryCore(skillId));

	private string GetSourceDirectoryCore(SkillId skillId) {
		var entry = GetEntry(skillId);
		RefreshEntry(entry);
		Save();
		if (entry.Status != LocalSkillInventoryStatus.Available) {
			throw new InvalidOperationException("The local skill source is unavailable.");
		}

		return entry.Directory;
	}

	/// <summary>Retains a complete local copy and removes only the owning personal or managed source.</summary>
	public LocalSkillInventoryItem Delete(SkillId skillId, RevisionId expectedRevision, OperationId operationId) =>
		UnderLock(() => DeleteCore(skillId, expectedRevision, operationId));

	private LocalSkillInventoryItem DeleteCore(SkillId skillId, RevisionId expectedRevision, OperationId operationId) {
		ValidateOperation(operationId);
		var signature = $"delete:{skillId}:{expectedRevision}";
		if (TryReplay(operationId, signature, out var replay))
			return ToItem(GetEntry(skillId)) with {
				Status = LocalSkillInventoryStatus.Missing,
				RevisionId = new RevisionId(Guid.Parse(replay.ResultRevisionId)),
				Error = null
			};
		var entry = GetEditable(skillId);
		if (entry.PendingEdit is not null)
			throw new InvalidOperationException("Recover the interrupted save before deleting this skill.");
		var retained = Path.Combine(root, "deletions", operationId.ToString());
		if (entry.PendingDeletion is null) {
			RefreshEntry(entry);
			Save();
			RequireRevision(entry, expectedRevision);
			RejectLinkedAncestors(entry.Directory);
			RejectLinkedAncestors(retained);
			var snapshot = ScanCurrent(entry);
			WriteContent(snapshot);
			entry.PendingDeletion = new PendingPersonalDeletion(operationId.ToString(), signature);
			entry.Status = LocalSkillInventoryStatus.Invalid;
			entry.Error = "A local delete was interrupted. Retry the same operation to recover it.";
			Save();
		} else if (entry.PendingDeletion.OperationId != operationId.ToString() || entry.PendingDeletion.Signature != signature) {
			throw new InvalidOperationException("Retry the interrupted delete operation first.");
		}
		RejectLinkedAncestors(retained);
		RejectLinkedAncestors(entry.Directory);
		if (Directory.Exists(entry.Directory)) {
			var current = scanner.Scan(entry.Directory, skillId, entry.Name, expectedRevision);
			if (Fingerprint(current) != entry.Fingerprint)
				throw new LocalSkillRevisionConflictException(expectedRevision);
			try {
				Directory.CreateDirectory(Path.GetDirectoryName(retained)!);
				RestrictDirectory(Path.GetDirectoryName(retained)!);
				Directory.Move(entry.Directory, retained);
			} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
				// A failed rename, including EXDEV, must not strand an untouched source.
				// Keep recovery pending if either tree is uncertain or has changed.
				CancelUnmovedDeletion(entry, retained, skillId, expectedRevision);
				throw;
			}
		} else if (!Directory.Exists(retained)) {
			throw new InvalidOperationException("The deleted source and its recovery directory are unavailable.");
		}
		var preserved = scanner.Scan(retained, skillId, entry.Name, expectedRevision);
		if (Fingerprint(preserved) != entry.Fingerprint)
			throw new InvalidDataException("The retained deletion differs from its recorded revision.");
		var revision = DeriveRevisionId(operationId, "local-delete-revision");
		entry.PendingDeletion = null;
		entry.Status = LocalSkillInventoryStatus.Missing;
		entry.RevisionId = revision.ToString();
		entry.Error = null;
		index.Operations.Add(operationId.ToString(), new InventoryOperation(signature,
			skillId.ToString(), revision.ToString(), entry.Name));
		Save();
		return ToItem(entry);
	}

	private void CancelUnmovedDeletion(InventoryEntry entry, string retained, SkillId skillId, RevisionId revision) {
		try {
			RejectLinkedAncestors(retained);
			RejectLinkedAncestors(entry.Directory);
			if (Path.Exists(retained) || !Directory.Exists(entry.Directory)) return;
			var current = scanner.Scan(entry.Directory, skillId, entry.Name, revision);
			if (Fingerprint(current) != entry.Fingerprint) return;
		} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or PortableLibraryValidationException) {
			return;
		}
		entry.PendingDeletion = null;
		entry.Status = LocalSkillInventoryStatus.Available;
		entry.Error = null;
		Save();
	}

	public LocalSkillInventoryItem Save(SkillId skillId, RevisionId expectedRevision,
		OperationId operationId, PortableSkillSnapshot proposed) => Edit(skillId, expectedRevision, operationId, proposed);

	public LocalSkillPromotion PreparePromotion(SkillId skillId, RevisionId expectedRevision,
		OperationId operationId) => Promote(skillId, expectedRevision, operationId);

	private InventoryEntry GetEditable(SkillId id) {
		var entry = GetEntry(id);
		if (entry.Origin is LocalSkillOrigin.System or LocalSkillOrigin.PluginManaged)
			throw new InvalidOperationException("System and plugin skills are read-only.");
		return entry;
	}

	private void PublishPersonal(InventoryEntry entry, PortableSkillSnapshot snapshot, OperationId operation, string signature) {
		PortableSkillSnapshot previous;
		if (entry.PendingEdit is null) {
			previous = ScanCurrent(entry);
			WriteContent(previous);
			entry.PendingEdit = new PendingPersonalEdit(operation.ToString(), signature, previous.RevisionId.ToString(),
				snapshot.RevisionId.ToString(), snapshot.Name);
			entry.Status = LocalSkillInventoryStatus.Invalid;
			entry.Error = "A local save was interrupted. Retry the same save operation to recover it.";
			Save();
		} else {
			var revision = new RevisionId(Guid.Parse(entry.PendingEdit.PreviousRevision));
			var previousPath = ContentPath(snapshot.SkillId, revision);
			RejectLinkedAncestors(previousPath);
			previous = CopyAs(scanner.Scan(previousPath, snapshot.SkillId,
				entry.Name, revision), snapshot.SkillId, revision, SkillScope.LocalOnly);
		}
		if (Fingerprint(previous) != entry.Fingerprint)
			throw new InvalidDataException("The retained previous revision differs from its recorded snapshot.");
		var staged = WriteContent(snapshot);
		RejectLinkedAncestors(entry.Directory);
		var before = previous.Files.ToDictionary(file => file.RelativePath, StringComparer.Ordinal);
		var after = snapshot.Files.ToDictionary(file => file.RelativePath, StringComparer.Ordinal);
		var temporaryNames = snapshot.Files.Select((file, position) => (file.RelativePath, Name: ".skillhold-" + operation + "-" + position))
			.ToDictionary(file => file.RelativePath, file => file.Name, StringComparer.Ordinal);
		string Destination(string path) => Path.Combine(entry.Directory, path.Replace('/', Path.DirectorySeparatorChar));
		string Temporary(string path) => Path.Combine(Path.GetDirectoryName(Destination(path))!,
			temporaryNames[path]);
		foreach (var file in snapshot.Files) {
			// Also recover temporary files left by the previous naming scheme.
			foreach (var temporary in new[] { Temporary(file.RelativePath), Destination(file.RelativePath) + ".skillhold-" + operation }) {
				if (!File.Exists(temporary)) continue;
				RejectLinkedAncestors(temporary);
				if (!File.ReadAllBytes(temporary).AsSpan().SequenceEqual(file.Content.Span))
					throw new LocalSkillRevisionConflictException(previous.RevisionId);
				File.Delete(temporary);
			}
		}
		// Check the whole tree before resuming, including unexpected external additions.
		var current = scanner.Scan(entry.Directory, snapshot.SkillId, entry.Name, previous.RevisionId);
		foreach (var path in before.Keys.Union(after.Keys).Union(current.Files.Select(file => file.RelativePath))) {
			var actual = current.Files.FirstOrDefault(file => file.RelativePath == path);
			before.TryGetValue(path, out var oldFile);
			after.TryGetValue(path, out var newFile);
			if (!SameFile(actual, oldFile) && !SameFile(actual, newFile))
				throw new LocalSkillRevisionConflictException(entry.RevisionId is null ? null : new RevisionId(Guid.Parse(entry.RevisionId)));
		}
		void CheckDestination(string path) {
			var destination = Destination(path);
			before.TryGetValue(path, out var oldFile);
			after.TryGetValue(path, out var newFile);
			if (!File.Exists(destination)) {
				if (oldFile is not null && newFile is not null)
					throw new LocalSkillRevisionConflictException(previous.RevisionId);
				return;
			}
			var bytes = File.ReadAllBytes(destination);
			if ((oldFile is null || !bytes.AsSpan().SequenceEqual(oldFile.Content.Span)) &&
				(newFile is null || !bytes.AsSpan().SequenceEqual(newFile.Content.Span)))
				throw new LocalSkillRevisionConflictException(previous.RevisionId);
		}
		// Remove obsolete files first so a file can become a directory or the reverse.
		foreach (var path in before.Keys.Except(after.Keys)) {
			var destination = Destination(path);
			RejectLinkedAncestors(destination);
			CheckDestination(path);
			if (File.Exists(destination)) File.Delete(destination);
		}
		var previousDirectories = before.Keys.SelectMany(path => {
			var parents = new List<string>();
			for (var parent = Path.GetDirectoryName(Destination(path)); parent != entry.Directory; parent = Path.GetDirectoryName(parent!))
				parents.Add(parent!);
			return parents;
		}).ToHashSet(StringComparer.Ordinal);
		foreach (var file in snapshot.Files) {
			var destination = Destination(file.RelativePath);
			RejectLinkedAncestors(destination);
			CheckDestination(file.RelativePath);
			if (Directory.Exists(destination) && previousDirectories.Contains(destination)) {
				// Delete only known, empty directories. Unexpected additions must survive.
				foreach (var directory in previousDirectories.Where(path => path.StartsWith(destination + Path.DirectorySeparatorChar, StringComparison.Ordinal))
					.OrderByDescending(path => path.Length))
					if (Directory.Exists(directory)) Directory.Delete(directory);
				Directory.Delete(destination);
			}
			Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
			var temporary = Temporary(file.RelativePath);
			RejectLinkedAncestors(temporary);
			File.Copy(Path.Combine(staged, file.RelativePath.Replace('/', Path.DirectorySeparatorChar)), temporary, overwrite: true);
			File.Move(temporary, destination, overwrite: true);
		}
	}

	private static bool SameFile(PortableSkillFile? left, PortableSkillFile? right) =>
		left is null ? right is null : right is not null && left.IsExecutable == right.IsExecutable && left.Content.Span.SequenceEqual(right.Content.Span);

	private void RecoverPending() {
		foreach (var entry in index.Entries.Values.Where(entry => entry.PendingEdit is not null || entry.PendingDeletion is not null).ToArray()) {
			try {
				var id = new SkillId(Guid.Parse(entry.SkillId));
				if (entry.PendingEdit is { } pending) {
					if (pending.ProposedRevision is null || pending.ProposedName is null)
						throw new InvalidDataException("This interrupted save needs its original request to recover.");
					var revision = new RevisionId(Guid.Parse(pending.ProposedRevision));
					var proposedPath = ContentPath(id, revision);
					RejectLinkedAncestors(proposedPath);
					var snapshot = CopyAs(scanner.Scan(proposedPath, id, pending.ProposedName, revision),
						id, revision, SkillScope.LocalOnly);
					var expected = new RevisionId(Guid.Parse(pending.PreviousRevision));
					var signature = $"edit:{id}:{expected}:{Fingerprint(snapshot)}";
					if (signature != pending.Signature)
						throw new InvalidDataException("The retained proposed revision differs from the interrupted save.");
					EditCore(id, expected, new OperationId(Guid.Parse(pending.OperationId)), snapshot);
				} else if (entry.PendingDeletion is { } deletion) {
					DeleteCore(id, new RevisionId(Guid.Parse(entry.RevisionId!)), new OperationId(Guid.Parse(deletion.OperationId)));
				}
			} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or PortableLibraryValidationException) {
				if (entry.PendingEdit is null && entry.PendingDeletion is null) continue;
				entry.Status = LocalSkillInventoryStatus.Invalid;
				entry.Error = exception is LocalSkillRevisionConflictException
					? "Recovery found external changes. Both local revisions are retained; resolve the local files before retrying."
					: "The interrupted local operation could not recover. Its local revisions remain retained.";
				Save();
			}
		}
	}

	private T UnderLock<T>(Func<T> action, bool recoverPending = true) {
		lock (gate) {
			index = LoadIndex();
			if (recoverPending) RecoverPending();
			return action();
		}
	}

	private InventoryIndex LoadIndex() {
		RejectLinkedAncestors(indexPath);
		var loaded = File.Exists(indexPath)
			? JsonSerializer.Deserialize<InventoryIndex>(File.ReadAllBytes(indexPath), json)
				?? throw new InvalidDataException("The local inventory index is empty.")
			: new InventoryIndex();
		if (loaded.Version != IndexVersion || loaded.Entries is null || loaded.Operations is null) {
			throw new InvalidDataException("The local inventory index version is unsupported.");
		}

		foreach (var entry in loaded.Entries.Values) {
			if (entry is null || !Guid.TryParse(entry.SkillId, out var parsedId) ||
				entry.Directory is null || entry.Name is null || entry.Targets is null ||
				(entry.RevisionId is not null && !Guid.TryParse(entry.RevisionId, out _)) ||
				(entry.SourceDiscoveryId is not null && !Guid.TryParse(entry.SourceDiscoveryId, out _))) {
				throw new InvalidDataException("The local inventory index contains an invalid entry.");
			}

			if (entry.Origin == LocalSkillOrigin.Managed) {
				var expectedParent = Path.Combine(contentRoot, parsedId.ToString("D"));
				var actualParent = Path.GetDirectoryName(Path.GetFullPath(entry.Directory));
				if (actualParent is null || !SamePath(actualParent, expectedParent)) {
					throw new InvalidDataException("A managed local source is outside its content directory.");
				}
			}
		}

		return loaded;
	}

	private PortableSkillSnapshot Scan(InventoryEntry entry) {
		if (entry.Status != LocalSkillInventoryStatus.Available || entry.RevisionId is null) {
			throw new InvalidOperationException("The local skill source is unavailable or invalid.");
		}

		var id = new SkillId(Guid.Parse(entry.SkillId));
		var revision = new RevisionId(Guid.Parse(entry.RevisionId));
		RejectLinkedSourceAncestors(entry);
		return CopyAs(scanner.Scan(entry.Directory, id, entry.Name, revision), id, revision, SkillScope.LocalOnly);
	}

	private PortableSkillSnapshot ScanCurrent(InventoryEntry entry) {
		var snapshot = Scan(entry);
		if (string.Equals(Fingerprint(snapshot), entry.Fingerprint, StringComparison.Ordinal)) {
			return snapshot;
		}

		RefreshEntry(entry);
		Save();
		throw new LocalSkillRevisionConflictException(new RevisionId(Guid.Parse(entry.RevisionId!)));
	}

	private void RefreshEntry(InventoryEntry entry) {
		if (entry.PendingEdit is not null || entry.PendingDeletion is not null) return;
		if (!Directory.Exists(entry.Directory)) {
			entry.Status = LocalSkillInventoryStatus.Missing;
			entry.Error = null;
			return;
		}

		try {
			RejectLinkedSourceAncestors(entry);
			var id = new SkillId(Guid.Parse(entry.SkillId));
			var revision = entry.RevisionId is null ? RevisionId.New() : new RevisionId(Guid.Parse(entry.RevisionId));
			var scanned = scanner.Scan(entry.Directory, id, entry.Name, revision);
			var fingerprint = Fingerprint(scanned);
			if (!string.Equals(fingerprint, entry.Fingerprint, StringComparison.Ordinal)) {
				entry.RevisionId = RevisionId.New().ToString();
				entry.Fingerprint = fingerprint;
			}

			entry.Status = LocalSkillInventoryStatus.Available;
			entry.Error = null;
		} catch (PortableLibraryValidationException) {
			entry.Status = LocalSkillInventoryStatus.Invalid;
			entry.Error = "The source contains unsupported files or paths.";
		} catch (IOException) {
			entry.Status = LocalSkillInventoryStatus.Invalid;
			entry.Error = "The source could not be read consistently.";
		} catch (UnauthorizedAccessException) {
			entry.Status = LocalSkillInventoryStatus.Invalid;
			entry.Error = "The source is inaccessible.";
		}
	}

	private string WriteContent(PortableSkillSnapshot snapshot) {
		var directory = ContentPath(snapshot.SkillId, snapshot.RevisionId);
		return WriteContentAt(snapshot, directory);
	}

	private string WriteContentAt(PortableSkillSnapshot snapshot, string directory) {
		RejectLinkedAncestors(directory);
		if (Directory.Exists(directory)) {
			var existing = scanner.Scan(directory, snapshot.SkillId, snapshot.Name, snapshot.RevisionId);
			if (Fingerprint(existing) != Fingerprint(snapshot)) {
				throw new InvalidDataException("The retained local revision differs from the requested content.");
			}

			return directory;
		}

		var parent = Path.GetDirectoryName(directory)!;
		Directory.CreateDirectory(parent);
		RejectLinkedAncestors(parent);
		RestrictDirectory(parent);
		var staging = directory + ".staging-" + Guid.NewGuid().ToString("N");
		Directory.CreateDirectory(staging);
		RestrictDirectory(staging);
		try {
			foreach (var file in snapshot.Files) {
				var relative = file.RelativePath.Replace('/', Path.DirectorySeparatorChar);
				var path = Path.Combine(staging, relative);
				Directory.CreateDirectory(Path.GetDirectoryName(path)!);
				using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
					stream.Write(file.Content.Span);
					stream.Flush(flushToDisk: true);
				}

				RestrictFile(path);
				if (!OperatingSystem.IsWindows() && file.IsExecutable) {
					File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
				}
			}

			var verified = scanner.Scan(staging, snapshot.SkillId, snapshot.Name, snapshot.RevisionId);
			if (Fingerprint(verified) != Fingerprint(snapshot)) {
				throw new InvalidDataException("The staged local content did not verify.");
			}

			Directory.Move(staging, directory);
			return directory;
		} catch {
			// Staging is retained for inspection after a failed or interrupted write.
			throw;
		}
	}

	private void Save() {
		RejectLinkedAncestors(root);
		var temporary = indexPath + ".tmp-" + Guid.NewGuid().ToString("N");
		using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
			JsonSerializer.Serialize(stream, index, json);
			stream.Flush(flushToDisk: true);
		}

		RestrictFile(temporary);
		File.Move(temporary, indexPath, overwrite: true);
	}

	private LocalSkillInventoryItem ReplayItem(InventoryOperation operation) =>
		ToItem(GetEntry(new SkillId(Guid.Parse(operation.ResultSkillId)))) with {
			RevisionId = new RevisionId(Guid.Parse(operation.ResultRevisionId)),
			Name = operation.ResultName,
			Status = LocalSkillInventoryStatus.Available,
			Error = null,
		};

	private InventoryEntry GetEntry(SkillId id) => index.Entries.Values.FirstOrDefault(entry =>
		string.Equals(entry.SkillId, id.ToString(), StringComparison.Ordinal))
		?? throw new KeyNotFoundException("The local skill is not inventoried.");

	private bool TryReplay(OperationId operationId, string signature, out InventoryOperation receipt) {
		if (index.Operations.TryGetValue(operationId.ToString(), out receipt!)) {
			if (!string.Equals(receipt.Signature, signature, StringComparison.Ordinal)) {
				throw new InvalidOperationException("The operation ID was already used for a different local mutation.");
			}

			return true;
		}

		return false;
	}

	private static void RequireRevision(InventoryEntry entry, RevisionId expected) {
		var current = entry.RevisionId is null ? (RevisionId?)null : new RevisionId(Guid.Parse(entry.RevisionId));
		if (entry.Status != LocalSkillInventoryStatus.Available || current != expected) {
			throw new LocalSkillRevisionConflictException(current);
		}
	}

	private static LocalSkillInventoryItem ToItem(InventoryEntry entry) => new(
		new SkillId(Guid.Parse(entry.SkillId)),
		entry.Name,
		entry.Origin,
		entry.Status,
		entry.RevisionId is null ? null : new RevisionId(Guid.Parse(entry.RevisionId)),
		entry.Targets.Select(value => new TargetId(value)).ToArray(),
		entry.Error,
		entry.SourceDiscoveryId is null ? null : new SkillId(Guid.Parse(entry.SourceDiscoveryId)),
		entry.Directory);

	private static PortableSkillSnapshot CopyAs(PortableSkillSnapshot source, SkillId id, RevisionId revision,
		SkillScope scope) => PortableSkillSnapshot.Create(id, revision, source.Name, source.Files, scope);

	private static string Fingerprint(PortableSkillSnapshot snapshot) =>
		Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot.Name + "\n" + snapshot.ManifestFilesJson)));


	private static SkillId DeriveSkillId(OperationId operation, string label) =>
		new(new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(label + operation))[..16]));

	private static RevisionId DeriveRevisionId(OperationId operation, string label) =>
		new(new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(label + operation))[..16]));

	private static string DiscoveryKey(string path) => DiscoveryPathKey(TargetDiscovery.ComparablePath(path));
	private static string DiscoveryPathKey(string path) => "discovery:" + NormalizeDiscoveryPath(path);
	private static string ManagedKey(SkillId id) => "managed:" + id;
	private string ContentPath(SkillId id, RevisionId revision) =>
		Path.Combine(contentRoot, id.ToString(), revision.ToString());
	private string PromotionPath(OperationId operation) => Path.Combine(promotionRoot, operation.ToString());

	private static string NormalizeDiscoveryPath(string path) =>
		OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path;

	private static bool IsWithin(string root, string path) =>
		path.Equals(root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ||
		path.StartsWith(root + Path.DirectorySeparatorChar,
			OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

	private static bool SamePath(string left, string right) =>
		string.Equals(Path.GetFullPath(left), Path.GetFullPath(right),
			OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

	private static void RejectLinkedSourceAncestors(InventoryEntry entry) =>
		RejectLinkedAncestors(entry.Directory, includeLeaf: entry.Origin == LocalSkillOrigin.Managed);

	private static void RejectLinkedAncestors(string path, bool includeLeaf = true) {
		var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
		var current = includeLeaf ? fullPath : Path.GetDirectoryName(fullPath);
		while (current is not null) {
			if (File.Exists(current) || Directory.Exists(current)) {
				if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) {
					throw new PortableLibraryValidationException(
						PortableLibraryErrorCode.Symlink,
						"A local inventory or discovery path has a linked parent directory.");
				}
			}

			var parent = Path.GetDirectoryName(current);
			current = parent == current ? null : parent;
		}
	}

	private static void ValidateOperation(OperationId operation) {
		if (operation.Value == Guid.Empty) {
			throw new ArgumentException("An operation ID is required.", nameof(operation));
		}
	}

	private static void RestrictDirectory(string path) {
		if (!OperatingSystem.IsWindows()) {
			File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}
	}

	private static void RestrictFile(string path) {
		if (!OperatingSystem.IsWindows()) {
			File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
		}
	}

	private sealed class InventoryIndex {
		public int Version { get; set; } = IndexVersion;
		public Dictionary<string, InventoryEntry> Entries { get; set; } = new(StringComparer.Ordinal);
		public Dictionary<string, InventoryOperation> Operations { get; set; } = new(StringComparer.Ordinal);
	}

	private sealed record PendingPersonalDeletion(string OperationId, string Signature);

	private sealed record PendingPersonalEdit(string OperationId, string Signature, string PreviousRevision,
		string? ProposedRevision = null, string? ProposedName = null);

	private sealed class InventoryEntry {
		public PendingPersonalEdit? PendingEdit { get; set; }
		public PendingPersonalDeletion? PendingDeletion { get; set; }
		public string SkillId { get; set; } = "";
		public string Directory { get; set; } = "";
		public string Name { get; set; } = "";
		public LocalSkillOrigin Origin { get; set; }
		public LocalSkillInventoryStatus Status { get; set; }
		public string? RevisionId { get; set; }
		public string? Fingerprint { get; set; }
		public List<string> Targets { get; set; } = [];
		public string? Error { get; set; }
		public string? SourceDiscoveryId { get; set; }
	}

	private sealed record InventoryOperation(
		string Signature, string ResultSkillId, string ResultRevisionId, string ResultName = "",
		string? ResultFingerprint = null);
}