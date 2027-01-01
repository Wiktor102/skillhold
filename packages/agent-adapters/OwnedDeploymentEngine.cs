using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Security.Cryptography;
using System.Text;
using Skillhold.Contracts;
using Skillhold.SyncCore;

namespace Skillhold.AgentAdapters;

public sealed record DeploymentRequest(
	TargetId TargetId,
	SkillId SkillId,
	OperationId OperationId,
	string TargetRoot,
	string EntryName,
	bool Enabled,
	PortableSkillSnapshot? Snapshot = null,
	string? ResolvedDirtyManifestSha256 = null,
	string? ExpectedExistingManifestSha256 = null);

public sealed record DeploymentRecord(
	TargetId TargetId,
	SkillId SkillId,
	RevisionId AppliedRevision,
	OperationId OperationId,
	SkillScope Scope,
	string Path,
	string Name,
	string ManifestSha256);

public sealed record DeploymentEdit(
	DeploymentRecord Deployment,
	PortableSkillSnapshot Snapshot) {
	public PortableSkillSnapshot ForSharing { get; init; } = Snapshot;
}

public sealed record DeploymentScanIssue(DeploymentRecord Deployment, string Code);
public sealed record DeploymentScanResult(
	IReadOnlyList<DeploymentEdit> Edits,
	IReadOnlyList<DeploymentScanIssue> Issues);

public sealed record DeploymentResult(
	bool Enabled,
	DeploymentRecord? Deployment,
	string? RetainedPath = null);

public sealed class DeploymentOwnershipException(string message) : IOException(message);
public sealed class DeploymentDirtyException(string message) : IOException(message);
public enum DeploymentCrashPoint { AfterJournal, AfterDisplacement, AfterInstallation, AfterRegistrySave }
public sealed class DeploymentCrashException(DeploymentCrashPoint point) : IOException($"Interrupted deployment at {point}.") {
	public DeploymentCrashPoint Point { get; } = point;
}

/// <summary>
/// Installs complete immutable snapshots as plain copies at exact personal-skill discovery entries
/// and owns only the entries it recorded. The caller serializes access to this state root with the
/// agent instance lock and scans edits before synchronizing or deploying.
/// </summary>
public sealed partial class OwnedDeploymentEngine {
	private static readonly LocalSkillScanner Scanner = new(new LocalSkillScannerOptions {
		AllowLinkedRoot = false,
	});
	private readonly string stateRoot;
	private readonly string registryPath;
	private readonly string journalPath;
	private readonly DeploymentCrashPoint? crashPoint;
	// Copies whose last complete read matched the installed files, as a mark that any change invalidates.
	private readonly Dictionary<string, string> unedited = new(StringComparer.Ordinal);
	private (string Stamp, List<StoredDeployment> Entries)? knownRegistry;

	public OwnedDeploymentEngine(string stateRoot, DeploymentCrashPoint? crashPoint = null) {
		ArgumentException.ThrowIfNullOrWhiteSpace(stateRoot);
		this.stateRoot = Path.GetFullPath(stateRoot);
		AssertNoReparseAncestors(this.stateRoot);
		Directory.CreateDirectory(this.stateRoot);
		if (!OperatingSystem.IsWindows())
			File.SetUnixFileMode(this.stateRoot, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		registryPath = Path.Combine(this.stateRoot, "deployments.json");
		journalPath = Path.Combine(this.stateRoot, "deployment-journal.json");
		this.crashPoint = crashPoint;
	}

	public Task<IReadOnlyList<DeploymentRecord>> ListAsync(CancellationToken cancellationToken = default) {
		cancellationToken.ThrowIfCancellationRequested();
		return Task.FromResult<IReadOnlyList<DeploymentRecord>>(ReadRegistry().Select(ToPublic).ToArray());
	}

	public async Task<IReadOnlyList<DeploymentEdit>> ScanEditsAsync(CancellationToken cancellationToken = default) =>
		(await ScanDetailedAsync(cancellationToken)).Edits;

	public Task<DeploymentScanResult> ScanDetailedAsync(CancellationToken cancellationToken = default) {
		cancellationToken.ThrowIfCancellationRequested();
		var edits = new List<DeploymentEdit>();
		var issues = new List<DeploymentScanIssue>();
		var entries = ReadRegistry();
		foreach (var entry in entries) {
			cancellationToken.ThrowIfCancellationRequested();
			try {
				AssertExclusivePath(entries, entry.Path, entry.Key);
				VerifyOwned(entry);
				var mark = UneditedMark(entry);
				if (IsKnownUnedited(entry, mark)) continue;
				unedited.Remove(entry.Key);
				var current = Scan(entry.Path, entry);
				if (!string.Equals(FilesFingerprint(current), entry.FilesSha256, StringComparison.Ordinal))
					edits.Add(new DeploymentEdit(ToPublic(entry), current) {
						ForSharing = ApplyLocalExecutables(current, entry.LocalExecutables, executable: false)
					});
				else if (mark is not null) unedited[entry.Key] = mark;
			} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or PortableLibraryValidationException) { issues.Add(new DeploymentScanIssue(ToPublic(entry), "deployment_unavailable")); }
		}
		return Task.FromResult(new DeploymentScanResult(edits, issues));
	}

	/// <summary>
	/// True when the last scan found this exact installation unedited and it has not changed since, so
	/// applying it again would do nothing. Otherwise <see cref="ApplyAsync"/> decides, and explains any refusal.
	/// </summary>
	public bool IsUpToDate(DeploymentRecord deployment, OperationId operationId, RevisionId revisionId, string targetRoot) {
		var key = Key(deployment.TargetId, deployment.SkillId);
		// Without a clean mark from a scan, which only Linux can give, the answer is no before anything is read.
		if (!unedited.ContainsKey(key) || deployment.OperationId != operationId || deployment.AppliedRevision != revisionId ||
			File.Exists(journalPath)) return false;
		try {
			var entries = ReadRegistry();
			var entry = entries.SingleOrDefault(entry => entry.Key == key);
			if (entry is null || ToPublic(entry) != deployment || !SamePath(Path.GetDirectoryName(entry.Path)!, targetRoot)) return false;
			AssertExclusivePath(entries, entry.Path, entry.Key);
			PreflightDestination(entry.Path, entry);
			return IsKnownUnedited(entry, UneditedMark(entry));
		} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return false; }
	}

	private bool IsKnownUnedited(StoredDeployment entry, string? mark) => mark is not null && unedited.GetValueOrDefault(entry.Key) == mark;

	private static string? UneditedMark(StoredDeployment entry) =>
		ChangeStamp.Read(entry.Path, PortableLibraryLimits.Default.MaxFileCount) is { } stamp ? entry.FilesSha256 + stamp : null;

	public async Task<DeploymentResult> ApplyAsync(DeploymentRequest request, CancellationToken cancellationToken = default) {
		ArgumentNullException.ThrowIfNull(request);
		cancellationToken.ThrowIfCancellationRequested();
		await RecoverAsync(cancellationToken);
		ValidateRequest(request);
		var entries = ReadRegistry();
		var key = Key(request.TargetId, request.SkillId);
		var previous = entries.SingleOrDefault(entry => entry.Key == key);
		// A folder moved away and replaced by another directory is no longer this deployment; the
		// newcomer is treated like any unowned folder at the destination.
		if (previous is not null && (IsSafelyAbsent(previous.Path) || IsReplaced(previous))) {
			entries.Remove(previous);
			WriteRegistry(entries);
			previous = null;
		}

		if (!request.Enabled) {
			if (previous is null) {
				return new DeploymentResult(false, null);
			}
			AssertExclusivePath(entries, previous.Path, previous.Key);
			VerifyOwned(previous);
			Scan(previous.Path, previous);
			var disabledRetained = RetainedPath(previous.Path);
			WriteJournal(new DeploymentJournal(previous, null, previous.Path, null, disabledRetained));
			CrashAt(DeploymentCrashPoint.AfterJournal);
			Directory.Move(previous.Path, disabledRetained);
			CrashAt(DeploymentCrashPoint.AfterDisplacement);
			// Checking the moved copy leaves no gap in which an edit could be retired with it.
			if (FilesFingerprint(Scan(disabledRetained, previous)) != previous.FilesSha256) {
				Directory.Move(disabledRetained, previous.Path);
				File.Delete(journalPath);
				throw new DeploymentDirtyException($"The deployed copy of '{previous.Name}' has edits that must be synchronized first.");
			}
			entries.Remove(previous);
			WriteRegistry(entries);
			CrashAt(DeploymentCrashPoint.AfterRegistrySave);
			File.Delete(journalPath);
			return new DeploymentResult(false, null, disabledRetained);
		}

		var snapshot = request.Snapshot!;
		var sharedManifest = snapshot.ManifestSha256;
		var expectedExisting = request.ExpectedExistingManifestSha256;
		Dictionary<string, string>? localExecutables = null;
		// A pre-existing executable stays runnable only on this device and only for those exact bytes.
		void KeepLocalExecutables(PortableSkillSnapshot current, Dictionary<string, string>? prior) {
			foreach (var file in current.Files) {
				if (file.IsExecutable && (prior is null || prior.GetValueOrDefault(file.RelativePath) == file.Sha256) &&
					snapshot.TryGetFile(file.RelativePath, out var incoming) && !incoming!.IsExecutable && incoming.Sha256 == file.Sha256)
					(localExecutables ??= [])[file.RelativePath] = file.Sha256;
			}
			snapshot = ApplyLocalExecutables(snapshot, localExecutables, executable: true);
		}
		var targetRoot = Path.GetFullPath(request.TargetRoot);
		if (SamePath(targetRoot, Path.GetPathRoot(targetRoot)!))
			throw new DeploymentOwnershipException("A filesystem root cannot be a personal-skill discovery directory.");
		AssertNoReparseAncestors(targetRoot);
		Directory.CreateDirectory(targetRoot);
		var destination = Path.Combine(targetRoot, request.EntryName);
		var collisions = Directory.EnumerateFileSystemEntries(targetRoot).Where(path =>
			PortablePath.GetCollisionKey(Path.GetFileName(path)) == PortablePath.GetCollisionKey(request.EntryName)).ToArray();
		if (collisions.Length > 1) throw new DeploymentOwnershipException("Multiple entries collide under portable path rules.");
		// A case/normalization-equivalent folder keeps its original spelling when
		// it joins. Recognition never needs an otherwise unnecessary rename.
		if (collisions.Length == 1 && (previous is null || SamePath(collisions[0], previous.Path))) destination = collisions[0];

		AssertExclusivePath(entries, destination, key);
		if (previous is not null) AssertExclusivePath(entries, previous.Path, key);
		var samePath = previous is not null && SamePath(previous.Path, destination);
		string? currentFilesFingerprint = null;
		if (previous is not null) {
			VerifyOwned(previous);
			var current = Scan(previous.Path, previous);
			if (previous.LocalExecutables is not null && expectedExisting is null)
				KeepLocalExecutables(current, previous.LocalExecutables);
			currentFilesFingerprint = FilesFingerprint(current);
			if (currentFilesFingerprint != previous.FilesSha256 &&
				currentFilesFingerprint != FilesFingerprint(snapshot) &&
				current.ManifestSha256 != request.ResolvedDirtyManifestSha256) {
				throw new DeploymentDirtyException($"The deployed copy of '{previous.Name}' has edits that must be synchronized first.");
			}
		}
		StoredDeployment? displacedUnowned = null;
		if (previous is null && PathExists(destination)) {
			AssertNoReparseAncestors(destination);
			var existing = Scan(destination, snapshot.SkillId, snapshot.Name, snapshot.RevisionId, snapshot.Scope);
			var adopted = new StoredDeployment(key, request.TargetId.Value, request.SkillId.Value,
				snapshot.RevisionId.Value, request.OperationId.Value, snapshot.Scope, destination,
				request.EntryName, snapshot.Name, existing.ManifestSha256, FilesFingerprint(existing), DirectoryIdentity.Read(destination));
			PreflightDestination(destination, adopted);
			if (expectedExisting is null && existing.HasSameFileContents(snapshot)) {
				KeepLocalExecutables(existing, null);
				// Use the checked replacement path if the shared copy enables a script.
				expectedExisting = existing.ManifestSha256;
			}
			if (adopted.FilesSha256 == FilesFingerprint(snapshot)) {
				entries.Add(adopted with { ManifestSha256 = sharedManifest, LocalExecutables = localExecutables });
				WriteRegistry(entries);
				return new DeploymentResult(true, ToPublic(entries[^1]));
			}
			if (expectedExisting != existing.ManifestSha256)
				throw new DeploymentOwnershipException("The existing folder differs from the shared skill; explicit resolution of its current manifest is required.");
			displacedUnowned = adopted with { OperationId = Guid.Empty };
			previous = displacedUnowned;
			samePath = true;
		}
		PreflightDestination(destination, samePath ? previous : null);
		if (previous is not null && previous.OperationId == request.OperationId.Value) {
			if (samePath && previous.AppliedRevision == snapshot.RevisionId.Value &&
				previous.ManifestSha256 == sharedManifest)
				return new DeploymentResult(true, ToPublic(previous));
			throw new DeploymentOwnershipException("The deployment operation ID was reused with different inputs.");
		}

		if (previous is not null && samePath && currentFilesFingerprint == FilesFingerprint(snapshot)) {
			var updated = previous with {
				AppliedRevision = snapshot.RevisionId.Value,
				OperationId = request.OperationId.Value,
				Scope = snapshot.Scope,
				SnapshotName = snapshot.Name,
				ManifestSha256 = sharedManifest,
				LocalExecutables = localExecutables,
				FilesSha256 = FilesFingerprint(snapshot),
			};
			entries[entries.IndexOf(previous)] = updated;
			WriteRegistry(entries);
			return new DeploymentResult(true, ToPublic(updated));
		}

		var stage = StagePath(targetRoot);
		if (PathExists(stage))
			throw new DeploymentOwnershipException("The deployment stage path is already occupied.");
		MaterializeCopy(stage, snapshot);
		var next = new StoredDeployment(key, request.TargetId.Value, request.SkillId.Value,
			snapshot.RevisionId.Value, request.OperationId.Value, snapshot.Scope, destination,
			request.EntryName, snapshot.Name, sharedManifest, FilesFingerprint(snapshot), DirectoryIdentity.Read(stage), localExecutables);
		var retained = previous is null ? null : RetainedPath(previous.Path);
		WriteJournal(new DeploymentJournal(previous, next, destination, stage, retained));
		CrashAt(DeploymentCrashPoint.AfterJournal);
		if (previous is not null) Directory.Move(previous.Path, retained!);
		CrashAt(DeploymentCrashPoint.AfterDisplacement);
		string? displacedManifestSha256 = null;
		if (previous is not null) {
			var displaced = Scan(retained!, previous);
			displacedManifestSha256 = displaced.ManifestSha256;
			var displacedFiles = FilesFingerprint(displaced);
			if ((displacedUnowned is not null && displaced.ManifestSha256 != expectedExisting) ||
				(displacedUnowned is null && displacedFiles != previous.FilesSha256 && displacedFiles != FilesFingerprint(snapshot) &&
				displaced.ManifestSha256 != request.ResolvedDirtyManifestSha256)) {
				Directory.Move(retained!, previous.Path);
				DeleteOwnedStage(stage, next);
				File.Delete(journalPath);
				throw new DeploymentDirtyException("The deployed copy changed during replacement; its edits were kept.");
			}
		}
		Directory.Move(stage, destination);
		CrashAt(DeploymentCrashPoint.AfterInstallation);
		if (previous is not null && Scan(retained!, previous).ManifestSha256 != displacedManifestSha256) {
			await RecoverAsync(cancellationToken);
			throw new DeploymentDirtyException("The deployed copy changed during installation; its edits were kept.");
		}
		if (previous is not null) entries.Remove(previous);
		entries.Add(next);
		WriteRegistry(entries);
		CrashAt(DeploymentCrashPoint.AfterRegistrySave);
		File.Delete(journalPath);
		return new DeploymentResult(true, ToPublic(next), retained);
	}

	/// <summary>
	/// Stops owning an installation while preserving independent files at its current discovery path.
	/// The returned RetainedPath is that unchanged path, rather than an archive outside discovery.
	/// </summary>
	public async Task<DeploymentResult> RelinquishAsync(TargetId targetId, SkillId skillId,
		CancellationToken cancellationToken = default) {
		await RecoverAsync(cancellationToken);
		var entries = ReadRegistry();
		var previous = entries.FirstOrDefault(entry => entry.Key == Key(targetId, skillId));
		if (previous is null) return new DeploymentResult(false, null);
		AssertNoReparseAncestors(Path.GetDirectoryName(previous.Path)!);
		var present = !IsSafelyAbsent(previous.Path);
		if (present && !IsReplaced(previous)) {
			VerifyOwned(previous);
			Scan(previous.Path, previous);
		}
		// Every claim on this exact path ends together, so no stale claim can later publish it.
		entries.RemoveAll(entry => SamePath(entry.Path, previous.Path));
		WriteRegistry(entries);
		return new DeploymentResult(false, null, present ? previous.Path : null);
	}

	public Task RecoverAsync(CancellationToken cancellationToken = default) {
		cancellationToken.ThrowIfCancellationRequested();
		if (!File.Exists(journalPath)) return Task.CompletedTask;
		var journal = JsonSerializer.Deserialize(File.ReadAllText(journalPath), StateJson.Default.DeploymentJournal)
			?? throw new IOException("The deployment recovery journal is invalid.");
		var entries = ReadRegistry();
		var committed = journal.Next is null
			? journal.Previous is not null && entries.All(entry => entry.Key != journal.Previous.Key)
			: entries.Any(entry => entry.Key == journal.Next.Key && entry.OperationId == journal.Next.OperationId);
		if (committed) {
			if (journal.Stage is not null && PathExists(journal.Stage)) DeleteOwnedStage(journal.Stage, journal.Next);
			File.Delete(journalPath);
			return Task.CompletedTask;
		}
		// Roll back an interrupted operation. Every displaced copy remains on disk.
		if (journal.Next is not null && PathExists(journal.Destination)) {
			if ((journal.Stage is null || !PathExists(journal.Stage)) && IsOwned(journal.Next))
				Directory.Move(journal.Destination, RetainedPath(journal.Destination));
			else if (!IsPlainDirectory(journal.Destination))
				throw new DeploymentOwnershipException("An unrelated path appeared during deployment recovery.");
		}
		if (journal.Previous is not null && journal.Retained is not null && PathExists(journal.Retained)) {
			if (!PathExists(journal.Previous.Path))
				Directory.Move(journal.Retained, journal.Previous.Path);
			else if (!IsReplaced(journal.Previous))
				throw new DeploymentOwnershipException("The original deployment path is occupied during recovery.");
		}
		if (journal.Stage is not null && PathExists(journal.Stage)) DeleteOwnedStage(journal.Stage, journal.Next);
		File.Delete(journalPath);
		return Task.CompletedTask;
	}

	private static void ValidateRequest(DeploymentRequest request) {
		if (string.IsNullOrWhiteSpace(request.TargetId.Value) || request.SkillId.Value == Guid.Empty ||
			request.OperationId.Value == Guid.Empty) throw new ArgumentException("A target, skill and operation ID are required.");
		ArgumentException.ThrowIfNullOrWhiteSpace(request.TargetRoot);
		var name = PortablePath.NormalizeAndValidate(request.EntryName);
		if (name.Contains('/')) throw new ArgumentException("A deployment entry name must be one path segment.");
		if (request.Enabled) {
			if (request.Snapshot is null || request.Snapshot.SkillId != request.SkillId ||
				request.Snapshot.RevisionId.Value == Guid.Empty)
				throw new ArgumentException("An enabled deployment requires the matching complete snapshot.");
		}
	}

	private static PortableSkillSnapshot Scan(string path, StoredDeployment entry) =>
		Scan(path, new SkillId(entry.SkillId), entry.SnapshotName, new RevisionId(entry.AppliedRevision), entry.Scope);

	private static PortableSkillSnapshot Scan(string path, SkillId skillId, string name, RevisionId revisionId, SkillScope scope) {
		var scanned = Scanner.Scan(path, skillId, name, revisionId);
		return PortableSkillSnapshot.Create(skillId, revisionId, name, scanned.Files, scope);
	}

	private static void PreflightDestination(string destination, StoredDeployment? owned) {
		var parent = Path.GetDirectoryName(destination)!;
		foreach (var path in Directory.EnumerateFileSystemEntries(parent)) {
			var name = Path.GetFileName(path);
			if (PortablePath.GetCollisionKey(name) != PortablePath.GetCollisionKey(Path.GetFileName(destination))) continue;
			if (owned is null || !SamePath(path, owned.Path) || !IsOwned(owned))
				throw new DeploymentOwnershipException($"The target entry '{name}' is already present.");
		}
	}

	private static void AssertExclusivePath(IReadOnlyList<StoredDeployment> entries, string path, string key) {
		if (entries.Count(entry => SamePath(entry.Path, path)) > 1 ||
			entries.Any(entry => entry.Key != key && SamePath(entry.Path, path)))
			throw new DeploymentOwnershipException("The deployment path is already claimed by another deployment.");
	}

	private static void VerifyOwned(StoredDeployment entry) {
		if (!IsOwned(entry)) throw new DeploymentOwnershipException($"The deployment path '{entry.Path}' is no longer owned by Skillhold.");
	}

	/// <summary>An owned copy is the recorded plain directory, never a link or a path through one.</summary>
	private static bool IsOwned(StoredDeployment entry) => IsPlainDirectory(entry.Path) && !IsReplaced(entry);

	// Only another plain directory can replace an installation; files and links stay unsafe.
	private static bool IsReplaced(StoredDeployment entry) => entry.DirectoryId is { } recorded && IsPlainDirectory(entry.Path) &&
		DirectoryIdentity.Read(entry.Path) is { } current && current != recorded;

	private static bool IsPlainDirectory(string path) {
		if (!Directory.Exists(path)) return false;
		try {
			AssertNoReparseAncestors(path);
			return true;
		} catch (DeploymentOwnershipException) { return false; }
	}

	private static void MaterializeCopy(string path, PortableSkillSnapshot snapshot) {
		Directory.CreateDirectory(path);
		foreach (var file in snapshot.Files) {
			var destination = Path.Combine(path, file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
			Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
			File.WriteAllBytes(destination, file.GetContentCopy());
			if (!OperatingSystem.IsWindows() && file.IsExecutable)
				File.SetUnixFileMode(destination, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}
	}

	private static void DeleteOwnedStage(string path, StoredDeployment? next) {
		if (next is null || !Path.GetFileName(path).StartsWith(".skillhold-stage-", StringComparison.Ordinal))
			throw new DeploymentOwnershipException("The recovery stage is not recognized.");
		if (!IsPlainDirectory(path)) throw new DeploymentOwnershipException("The recovery stage changed ownership.");
		if (FilesFingerprint(Scan(path, next)) == next.FilesSha256)
			Directory.Delete(path, recursive: true);
		else
			Directory.Move(path, RetainedPath(next.Path));
	}

	private List<StoredDeployment> ReadRegistry() {
		if (!File.Exists(registryPath)) return [];
		var stamp = ChangeStamp.Read(registryPath, 1);
		if (stamp is not null && knownRegistry?.Stamp == stamp) return [.. knownRegistry.Value.Entries];
		var entries = JsonSerializer.Deserialize(File.ReadAllText(registryPath), StateJson.Default.ListStoredDeployment)
			?? throw new IOException("The deployment registry is invalid.");
		knownRegistry = stamp is null ? null : (stamp, [.. entries]);
		return entries;
	}

	private void WriteRegistry(List<StoredDeployment> entries) => WriteAtomically(registryPath, entries, StateJson.Default.ListStoredDeployment);
	private void WriteJournal(DeploymentJournal journal) => WriteAtomically(journalPath, journal, StateJson.Default.DeploymentJournal);

	private static void WriteAtomically<T>(string path, T data, JsonTypeInfo<T> type) {
		var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
		using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
			JsonSerializer.Serialize(stream, data, type);
			stream.Flush(flushToDisk: true);
		}
		if (!OperatingSystem.IsWindows())
			File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
		File.Move(temporary, path, overwrite: true);
	}

	private void CrashAt(DeploymentCrashPoint point) {
		if (crashPoint == point) throw new DeploymentCrashException(point);
	}

	private static DeploymentRecord ToPublic(StoredDeployment entry) => new(
		new TargetId(entry.TargetId), new SkillId(entry.SkillId), new RevisionId(entry.AppliedRevision),
		new OperationId(entry.OperationId), entry.Scope, entry.Path, entry.Name, entry.ManifestSha256);

	private static PortableSkillSnapshot ApplyLocalExecutables(PortableSkillSnapshot snapshot, Dictionary<string, string>? paths, bool executable) =>
		paths is null ? snapshot : PortableSkillSnapshot.Create(snapshot.SkillId, snapshot.RevisionId, snapshot.Name,
			snapshot.Files.Select(file => paths.GetValueOrDefault(file.RelativePath) == file.Sha256
				? file.WithExecutable(executable) : file), snapshot.Scope);

	private static string FilesFingerprint(PortableSkillSnapshot snapshot) {
		var files = OperatingSystem.IsWindows()
			? snapshot.Manifest.Files.Select(file => file with { IsExecutable = false }).ToArray()
			: snapshot.Manifest.Files;
		var bytes = Encoding.UTF8.GetBytes(PortableManifestSerializer.SerializeFiles(files));
		return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
	}

	private static string Key(TargetId targetId, SkillId skillId) => targetId.Value + ":" + skillId;
	private static bool SamePath(string left, string right) => string.Equals(Path.GetFullPath(left), Path.GetFullPath(right),
		OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
	private static bool IsSafelyAbsent(string path) {
		AssertNoReparseAncestors(Path.GetDirectoryName(Path.GetFullPath(path))!);
		if (new DirectoryInfo(path).LinkTarget is not null) return false;
		try { _ = File.GetAttributes(path); return false; } catch (FileNotFoundException) { return true; } catch (DirectoryNotFoundException) { return true; }
	}

	private static bool PathExists(string path) => File.Exists(path) || Directory.Exists(path) ||
		new DirectoryInfo(path).LinkTarget is not null;

	private static string StagePath(string discoveryRoot) {
		var parent = Path.GetDirectoryName(discoveryRoot)
			?? throw new DeploymentOwnershipException("A discovery directory needs a parent for staging.");
		return Path.Combine(parent, ".skillhold-stage-" + Guid.NewGuid().ToString("N"));
	}

	private static string RetainedPath(string path) {
		var discoveryRoot = Path.GetDirectoryName(path)!;
		var parent = Path.GetDirectoryName(discoveryRoot)
			?? throw new DeploymentOwnershipException("A discovery directory needs a parent for retained copies.");
		var rootHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(discoveryRoot))).ToLowerInvariant()[..16];
		var retentionRoot = Path.Combine(parent, ".skillhold-retained-" + rootHash);
		AssertNoReparseAncestors(retentionRoot);
		Directory.CreateDirectory(retentionRoot);
		if (!OperatingSystem.IsWindows())
			File.SetUnixFileMode(retentionRoot, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		return Path.Combine(retentionRoot, Guid.NewGuid().ToString("N"));
	}

	private static void AssertNoReparseAncestors(string path) {
		for (var current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current)) {
			if (PathExists(current) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
				throw new DeploymentOwnershipException($"A configured path traverses a symbolic link or reparse point: '{current}'.");
		}
	}

	[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, GenerationMode = JsonSourceGenerationMode.Metadata)]
	[JsonSerializable(typeof(List<StoredDeployment>))]
	[JsonSerializable(typeof(DeploymentJournal))]
	private sealed partial class StateJson : JsonSerializerContext;

	private sealed record StoredDeployment(string Key, string TargetId, Guid SkillId,
		Guid AppliedRevision, Guid OperationId, SkillScope Scope, string Path,
		string Name, string SnapshotName, string ManifestSha256, string FilesSha256, string? DirectoryId,
		Dictionary<string, string>? LocalExecutables = null);
	private sealed record DeploymentJournal(StoredDeployment? Previous, StoredDeployment? Next,
		string Destination, string? Stage, string? Retained);
}