using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using Skillhold.Contracts;
using Skillhold.SyncCore;

namespace Skillhold.AgentAdapters;

public enum DeploymentMode { Link, Copy }

public sealed record DeploymentRequest(
	TargetId TargetId,
	SkillId SkillId,
	OperationId OperationId,
	string TargetRoot,
	string EntryName,
	bool Enabled,
	string? SourceDirectory = null,
	PortableSkillSnapshot? Snapshot = null,
	bool PreferLink = false,
	string? ResolvedDirtyManifestSha256 = null,
	string? ExpectedExistingManifestSha256 = null);

public sealed record DeploymentRecord(
	TargetId TargetId,
	SkillId SkillId,
	RevisionId AppliedRevision,
	OperationId OperationId,
	SkillScope Scope,
	string Path,
	string SourceDirectory,
	string Name,
	DeploymentMode Mode,
	string ManifestSha256);

public sealed record DeploymentEdit(
	DeploymentRecord Deployment,
	PortableSkillSnapshot Snapshot);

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
/// Owns exact personal-skill discovery entries. The caller serializes access to this state root
/// with the foreground agent lock and scans edits before synchronizing or deploying.
/// </summary>
public sealed class OwnedDeploymentEngine {
	private const string MarkerDirectory = ".skillhold";
	private const string MarkerFile = "deployment.json";
	private readonly string stateRoot;
	private readonly string registryPath;
	private readonly string journalPath;
	private readonly LocalSkillScanner scanner;
	private readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web) { WriteIndented = false };
	private readonly DeploymentCrashPoint? crashPoint;

	public OwnedDeploymentEngine(string stateRoot, LocalSkillScanner? scanner = null,
		DeploymentCrashPoint? crashPoint = null) {
		ArgumentException.ThrowIfNullOrWhiteSpace(stateRoot);
		this.stateRoot = Path.GetFullPath(stateRoot);
		AssertNoReparseAncestors(this.stateRoot);
		Directory.CreateDirectory(this.stateRoot);
		if (!OperatingSystem.IsWindows())
			File.SetUnixFileMode(this.stateRoot, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		registryPath = Path.Combine(this.stateRoot, "deployments.json");
		journalPath = Path.Combine(this.stateRoot, "deployment-journal.json");
		this.scanner = scanner ?? new LocalSkillScanner(new LocalSkillScannerOptions { AllowLinkedRoot = false });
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
				var current = Scan(entry);
				if (!string.Equals(FilesFingerprint(current), entry.FilesSha256, StringComparison.Ordinal))
					edits.Add(new DeploymentEdit(ToPublic(entry), current));
			} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or PortableLibraryValidationException) { issues.Add(new DeploymentScanIssue(ToPublic(entry), "deployment_unavailable")); }
		}
		return Task.FromResult(new DeploymentScanResult(edits, issues));
	}

	public async Task<DeploymentResult> ApplyAsync(DeploymentRequest request, CancellationToken cancellationToken = default) {
		ArgumentNullException.ThrowIfNull(request);
		cancellationToken.ThrowIfCancellationRequested();
		await RecoverAsync(cancellationToken);
		ValidateRequest(request);
		var entries = ReadRegistry();
		var key = Key(request.TargetId, request.SkillId);
		var previous = entries.SingleOrDefault(entry => entry.Key == key);
		if (previous is not null && IsSafelyAbsent(previous.Path)) {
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
			var disabledRetained = previous.Mode == DeploymentMode.Copy ? RetainedPath(previous.Path) : null;
			var journal = new DeploymentJournal(previous, null, previous.Path, null, disabledRetained, "disable");
			WriteJournal(journal);
			CrashAt(DeploymentCrashPoint.AfterJournal);
			if (previous.Mode == DeploymentMode.Copy) {
				Directory.Move(previous.Path, disabledRetained!);
			} else {
				DeleteOwnedLink(previous.Path);
			}
			CrashAt(DeploymentCrashPoint.AfterDisplacement);
			entries.Remove(previous);
			WriteRegistry(entries);
			CrashAt(DeploymentCrashPoint.AfterRegistrySave);
			File.Delete(journalPath);
			return new DeploymentResult(false, null, disabledRetained);
		}

		var snapshot = request.Snapshot!;
		var source = Path.GetFullPath(request.SourceDirectory!);
		var targetRoot = Path.GetFullPath(request.TargetRoot);
		if (SamePath(targetRoot, Path.GetPathRoot(targetRoot)!))
			throw new DeploymentOwnershipException("A filesystem root cannot be a personal-skill discovery directory.");
		AssertNoReparseAncestors(source);
		AssertNoReparseAncestors(targetRoot);
		Directory.CreateDirectory(targetRoot);
		if (!Directory.Exists(source)) {
			throw new DirectoryNotFoundException(source);
		}
		VerifySource(source, snapshot);
		var destination = Path.Combine(targetRoot, request.EntryName);
		var collisions = Directory.EnumerateFileSystemEntries(targetRoot).Where(path =>
			PortablePath.GetCollisionKey(Path.GetFileName(path)) == PortablePath.GetCollisionKey(request.EntryName)).ToArray();
		if (collisions.Length > 1) throw new DeploymentOwnershipException("Multiple entries collide under portable path rules.");
		// A case/normalization-equivalent folder keeps its original spelling when
		// it joins. Recognition never needs an otherwise unnecessary rename.
		if (collisions.Length == 1 && (previous is null || SamePath(collisions[0], previous.Path))) destination = collisions[0];

		if (IsWithin(source, destination) || IsWithin(destination, source))
			throw new DeploymentOwnershipException("The source and discovery entry cannot contain one another.");
		AssertExclusivePath(entries, destination, key);
		if (previous is not null) AssertExclusivePath(entries, previous.Path, key);
		var samePath = previous is not null && SamePath(previous.Path, destination);
		string? currentFilesFingerprint = null;
		if (previous is not null) {
			VerifyOwned(previous);
			var current = Scan(previous);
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
			var existing = ScanComplete(destination, snapshot);
			var adopted = new StoredDeployment(key, Guid.NewGuid().ToString("N"), request.TargetId.Value,
				request.SkillId.Value, snapshot.RevisionId.Value, request.OperationId.Value, snapshot.Scope,
				destination, source, request.EntryName, snapshot.Name, DeploymentMode.Copy,
				existing.ManifestSha256, FilesFingerprint(existing), true);
			PreflightDestination(destination, adopted);
			if (FilesFingerprint(existing) == FilesFingerprint(snapshot)) {
				entries.Add(adopted with { ManifestSha256 = snapshot.ManifestSha256 });
				WriteRegistry(entries);
				return new DeploymentResult(true, ToPublic(entries[^1]));
			}
			if (request.ExpectedExistingManifestSha256 != existing.ManifestSha256)
				throw new DeploymentOwnershipException("The existing folder differs from the shared skill; explicit resolution of its current manifest is required.");
			displacedUnowned = adopted with { OperationId = Guid.Empty };
			previous = displacedUnowned;
			samePath = true;
		}
		PreflightDestination(destination, samePath ? previous : null);
		if (previous is not null && previous.OperationId == request.OperationId.Value) {
			if (samePath && previous.AppliedRevision == snapshot.RevisionId.Value &&
				previous.ManifestSha256 == snapshot.ManifestSha256 && SamePath(previous.SourceDirectory, source) &&
				(request.PreferLink || previous.Mode == DeploymentMode.Copy))
				return new DeploymentResult(true, ToPublic(previous));
			throw new DeploymentOwnershipException("The deployment operation ID was reused with different inputs.");
		}

		if (previous is not null && samePath && SamePath(previous.SourceDirectory, source) &&
			currentFilesFingerprint == FilesFingerprint(snapshot) &&
			(request.PreferLink || previous.Mode == DeploymentMode.Copy)) {
			var updated = previous with {
				AppliedRevision = snapshot.RevisionId.Value,
				OperationId = request.OperationId.Value,
				Scope = snapshot.Scope,
				SnapshotName = snapshot.Name,
				ManifestSha256 = snapshot.ManifestSha256,
				FilesSha256 = FilesFingerprint(snapshot),
			};
			entries[entries.IndexOf(previous)] = updated;
			WriteRegistry(entries);
			return new DeploymentResult(true, ToPublic(updated));
		}

		// A replacement must not be mistaken for the old copy during journal recovery.
		var token = Guid.NewGuid().ToString("N");
		var stage = StagePath(targetRoot);
		if (PathExists(stage))
			throw new DeploymentOwnershipException("The deployment stage path is already occupied.");
		var mode = DeploymentMode.Copy;
		if (request.PreferLink) {
			var linkCreated = false;
			try {
				Directory.CreateSymbolicLink(stage, source);
				linkCreated = true;
				if (!LinkPointsTo(stage, source)) throw new DeploymentOwnershipException("The new link target changed during deployment.");
				mode = DeploymentMode.Link;
			} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or PlatformNotSupportedException) {
				if (linkCreated && LinkPointsTo(stage, source)) DeleteOwnedLink(stage);
				else if (PathExists(stage))
					throw new DeploymentOwnershipException("The deployment stage path changed ownership.");
			}
		}
		if (mode == DeploymentMode.Copy) {
			MaterializeCopy(stage, snapshot, token, request.TargetId.Value, markerless: true);
		}
		var next = new StoredDeployment(key, token, request.TargetId.Value, request.SkillId.Value,
			snapshot.RevisionId.Value, request.OperationId.Value, snapshot.Scope, destination, source,
			request.EntryName, snapshot.Name, mode, snapshot.ManifestSha256, FilesFingerprint(snapshot), mode == DeploymentMode.Copy);
		var retained = previous is null ? null : RetainedPath(previous.Path);
		var pending = new DeploymentJournal(previous, next, destination, stage, retained, "enable");
		WriteJournal(pending);
		CrashAt(DeploymentCrashPoint.AfterJournal);
		if (previous is not null) {
			if (previous.Mode == DeploymentMode.Link) DeleteOwnedLink(previous.Path);
			else Directory.Move(previous.Path, retained!);
		}
		CrashAt(DeploymentCrashPoint.AfterDisplacement);
		string? displacedManifestSha256 = null;
		if (previous?.Mode == DeploymentMode.Copy) {
			var displaced = Scan(previous with { Path = retained! });
			displacedManifestSha256 = displaced.ManifestSha256;
			var displacedFiles = FilesFingerprint(displaced);
			if ((displacedUnowned is not null && displaced.ManifestSha256 != request.ExpectedExistingManifestSha256) ||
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
		if (previous?.Mode == DeploymentMode.Copy &&
			Scan(previous with { Path = retained! }).ManifestSha256 != displacedManifestSha256) {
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

	/// <summary>Changes the target registry key while preserving the installation and its applied baseline.</summary>
	public async Task<DeploymentRecord?> ReassignTargetAsync(TargetId oldTarget, TargetId newTarget, SkillId skillId,
		CancellationToken cancellationToken = default) {
		ArgumentException.ThrowIfNullOrWhiteSpace(oldTarget.Value);
		ArgumentException.ThrowIfNullOrWhiteSpace(newTarget.Value);
		if (skillId.Value == Guid.Empty) throw new ArgumentException("A skill ID is required.", nameof(skillId));
		await RecoverAsync(cancellationToken);
		var entries = ReadRegistry();
		var previous = entries.SingleOrDefault(entry => entry.Key == Key(oldTarget, skillId));
		var existing = entries.SingleOrDefault(entry => entry.Key == Key(newTarget, skillId));
		if (previous is null) {
			if (existing is null) return null;
			AssertExclusivePath(entries, existing.Path, existing.Key);
			VerifyOwned(existing);
			return ToPublic(existing);
		}
		if (IsSafelyAbsent(previous.Path)) {
			entries.Remove(previous);
			WriteRegistry(entries);
			return null;
		}
		AssertNoReparseAncestors(Path.GetDirectoryName(previous.Path)!);
		VerifyOwned(previous);
		if (oldTarget == newTarget) return ToPublic(previous);
		if (existing is not null && (!SamePath(existing.Path, previous.Path) || existing.Token != previous.Token ||
			existing.AppliedRevision != previous.AppliedRevision || existing.FilesSha256 != previous.FilesSha256 ||
			existing.Mode != previous.Mode))
			throw new DeploymentOwnershipException("The new target already owns a different installation or baseline.");
		if (entries.Any(entry => entry.SkillId != previous.SkillId && SamePath(entry.Path, previous.Path)))
			throw new DeploymentOwnershipException("The deployment path is claimed by another shared skill.");
		var reassigned = previous with {
			Key = Key(newTarget, skillId),
			TargetId = newTarget.Value,
			MarkerTargetId = previous.MarkerTargetId ?? previous.TargetId
		};
		entries.Remove(previous);
		if (existing is not null) entries.Remove(existing);
		entries.Add(reassigned);
		WriteRegistry(entries);
		return ToPublic(reassigned);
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
		if (IsSafelyAbsent(previous.Path)) {
			entries.RemoveAll(entry => SamePath(entry.Path, previous.Path));
			WriteRegistry(entries);
			return new DeploymentResult(false, null);
		}
		VerifyOwned(previous);
		if (previous.Mode == DeploymentMode.Copy && previous.Markerless) {
			Scan(previous);
			entries.RemoveAll(entry => SamePath(entry.Path, previous.Path));
			WriteRegistry(entries);
			return new DeploymentResult(false, null, previous.Path);
		}
		var snapshot = Scan(previous);
		var stage = StagePath(Path.GetDirectoryName(previous.Path)!);
		var next = previous with {
			Token = Guid.NewGuid().ToString("N"),
			Mode = DeploymentMode.Copy,
			Markerless = true,
			FilesSha256 = FilesFingerprint(snapshot),
			ManifestSha256 = snapshot.ManifestSha256
		};
		MaterializeCopy(stage, snapshot, next.Token, previous.TargetId, markerless: true);
		var retained = previous.Mode == DeploymentMode.Copy ? RetainedPath(previous.Path) : null;
		WriteJournal(new DeploymentJournal(previous, next, previous.Path, stage, retained, "relinquish"));
		CrashAt(DeploymentCrashPoint.AfterJournal);
		if (previous.Mode == DeploymentMode.Link) DeleteOwnedLink(previous.Path);
		else Directory.Move(previous.Path, retained!);
		CrashAt(DeploymentCrashPoint.AfterDisplacement);
		// A writer may still hold the displaced copy or source open. Never discard those bytes.
		var current = previous.Mode == DeploymentMode.Copy ? Scan(previous with { Path = retained! }) : Scan(previous);
		if (FilesFingerprint(current) != FilesFingerprint(snapshot)) {
			await RecoverAsync(cancellationToken);
			throw new DeploymentDirtyException("The skill changed while detaching; retry with its current bytes.");
		}
		Directory.Move(stage, previous.Path);
		CrashAt(DeploymentCrashPoint.AfterInstallation);
		var finalSource = previous.Mode == DeploymentMode.Copy ? Scan(previous with { Path = retained! }) : Scan(previous);
		if (FilesFingerprint(finalSource) != FilesFingerprint(snapshot)) {
			await RecoverAsync(cancellationToken);
			throw new DeploymentDirtyException("The skill changed during detachment; its edits were kept.");
		}
		entries.RemoveAll(entry => SamePath(entry.Path, previous.Path));
		WriteRegistry(entries);
		CrashAt(DeploymentCrashPoint.AfterRegistrySave);
		File.Delete(journalPath);
		return new DeploymentResult(false, null, previous.Path);
	}

	public Task RecoverAsync(CancellationToken cancellationToken = default) {
		cancellationToken.ThrowIfCancellationRequested();
		if (!File.Exists(journalPath)) return Task.CompletedTask;
		var journal = JsonSerializer.Deserialize<DeploymentJournal>(File.ReadAllText(journalPath), json)
			?? throw new IOException("The deployment recovery journal is invalid.");
		var entries = ReadRegistry();
		var committed = journal.Action == "relinquish"
			? entries.All(entry => entry.Key != journal.Previous!.Key)
			: journal.Next is null
			? journal.Previous is not null && entries.All(entry => entry.Key != journal.Previous.Key)
			: entries.Any(entry => entry.Key == journal.Next.Key && entry.OperationId == journal.Next.OperationId);
		if (committed) {
			if (journal.Stage is not null && PathExists(journal.Stage)) DeleteOwnedStage(journal.Stage, journal.Next);
			File.Delete(journalPath);
			return Task.CompletedTask;
		}
		// Roll back an interrupted operation. Every displaced copy remains on disk.
		if (journal.Next is not null && PathExists(journal.Destination)) {
			if ((journal.Stage is null || !PathExists(journal.Stage)) && IsOwned(journal.Next)) {
				if (journal.Next.Mode == DeploymentMode.Copy)
					Directory.Move(journal.Destination, RetainedPath(journal.Destination));
				else DeleteOwnedLink(journal.Destination);
			} else if (journal.Previous is null || !SamePath(journal.Previous.Path, journal.Destination) ||
					   !IsOwned(journal.Previous))
				throw new DeploymentOwnershipException("An unrelated path appeared during deployment recovery.");
		}
		if (journal.Previous is not null && journal.Retained is not null && PathExists(journal.Retained)) {
			if (PathExists(journal.Previous.Path))
				throw new DeploymentOwnershipException("The original deployment path is occupied during recovery.");
			Directory.Move(journal.Retained, journal.Previous.Path);
		} else if (journal.Previous is not null && journal.Previous.Mode == DeploymentMode.Link &&
			  !PathExists(journal.Previous.Path)) {
			Directory.CreateSymbolicLink(journal.Previous.Path, journal.Previous.SourceDirectory);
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
			ArgumentException.ThrowIfNullOrWhiteSpace(request.SourceDirectory);
			if (request.Snapshot is null || request.Snapshot.SkillId != request.SkillId ||
				request.Snapshot.RevisionId.Value == Guid.Empty)
				throw new ArgumentException("An enabled deployment requires the matching complete snapshot.");
			if (request.Snapshot.Files.Any(file => file.RelativePath.Split('/').Any(segment =>
				segment.Equals(MarkerDirectory, StringComparison.OrdinalIgnoreCase))))
				throw new ArgumentException("The deployment marker directory is reserved.");
		}
	}

	private void VerifySource(string source, PortableSkillSnapshot snapshot) {
		var scanned = scanner.Scan(source, snapshot.SkillId, snapshot.Name, snapshot.RevisionId);
		if (FilesFingerprint(scanned) != FilesFingerprint(snapshot))
			throw new DeploymentDirtyException("The source directory no longer matches the requested revision.");
	}

	private PortableSkillSnapshot Scan(StoredDeployment entry) {
		if (entry.Markerless) {
			var current = new LocalSkillScanner(new LocalSkillScannerOptions { ExcludeSkillholdMetadata = false, AllowLinkedRoot = false })
				.Scan(entry.Path, new SkillId(entry.SkillId), entry.SnapshotName, new RevisionId(entry.AppliedRevision));
			return PortableSkillSnapshot.Create(current.SkillId, current.RevisionId, current.Name, current.Files, entry.Scope);
		}
		var scanned = scanner.Scan(entry.Mode == DeploymentMode.Link ? entry.SourceDirectory : entry.Path,
			new SkillId(entry.SkillId), entry.SnapshotName,
			new RevisionId(entry.AppliedRevision));
		return PortableSkillSnapshot.Create(scanned.SkillId, scanned.RevisionId, scanned.Name,
			scanned.Files, entry.Scope);
	}

	private static PortableSkillSnapshot ScanComplete(string path, PortableSkillSnapshot basis) {
		AssertNoReparseAncestors(path);
		var scanned = new LocalSkillScanner(new LocalSkillScannerOptions { ExcludeSkillholdMetadata = false, AllowLinkedRoot = false })
			.Scan(path, basis.SkillId, basis.Name, basis.RevisionId);
		return PortableSkillSnapshot.Create(basis.SkillId, basis.RevisionId, basis.Name, scanned.Files, basis.Scope);
	}

	private void PreflightDestination(string destination, StoredDeployment? owned) {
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

	private void VerifyOwned(StoredDeployment entry) {
		if (!IsOwned(entry)) throw new DeploymentOwnershipException($"The deployment path '{entry.Path}' is no longer owned by Skillhold.");
	}

	private bool IsOwned(StoredDeployment entry) {
		if (!PathExists(entry.Path)) return false;
		if (entry.Mode == DeploymentMode.Link) return LinkPointsTo(entry.Path, entry.SourceDirectory);
		if (!entry.Markerless) return HasCopyMarker(entry.Path, entry);
		try {
			AssertNoReparseAncestors(entry.Path);
			return Directory.Exists(entry.Path);
		} catch (DeploymentOwnershipException) { return false; }
	}

	private static bool LinkPointsTo(string path, string source) {
		if (!PathExists(path)) return false;
		var info = new DirectoryInfo(path);
		if ((info.Attributes & FileAttributes.ReparsePoint) == 0) return false;
		var target = info.LinkTarget;
		return target is not null && SamePath(Path.GetFullPath(target, Path.GetDirectoryName(path)!), source);
	}

	private void MaterializeCopy(string path, PortableSkillSnapshot snapshot, string token, string targetId, bool markerless = false) {
		Directory.CreateDirectory(path);
		foreach (var file in snapshot.Files) {
			var destination = Path.Combine(path, file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
			Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
			File.WriteAllBytes(destination, file.GetContentCopy());
			if (!OperatingSystem.IsWindows() && file.IsExecutable)
				File.SetUnixFileMode(destination, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}
		if (markerless) return;
		var markerDirectory = Path.Combine(path, MarkerDirectory);
		Directory.CreateDirectory(markerDirectory);
		// Written after all content so an incomplete stage can never pass ownership checks.
		File.WriteAllText(Path.Combine(markerDirectory, MarkerFile), JsonSerializer.Serialize(
			new CopyMarker(token, snapshot.SkillId.Value, targetId), json));
	}

	private void DeleteOwnedStage(string path, StoredDeployment? next) {
		if (next is null || !Path.GetFileName(path).StartsWith(".skillhold-stage-", StringComparison.Ordinal))
			throw new DeploymentOwnershipException("The recovery stage is not recognized.");
		if (next.Mode == DeploymentMode.Link && LinkPointsTo(path, next.SourceDirectory)) DeleteOwnedLink(path);
		else if (next.Mode == DeploymentMode.Copy && IsOwned(next with { Path = path })) {
			if (FilesFingerprint(Scan(next with { Path = path })) == next.FilesSha256)
				Directory.Delete(path, recursive: true);
			else
				Directory.Move(path, RetainedPath(next.Path));
		} else throw new DeploymentOwnershipException("The recovery stage changed ownership.");
	}

	private bool HasCopyMarker(string path, StoredDeployment entry) {
		if (!Directory.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
		var markerDirectory = Path.Combine(path, MarkerDirectory);
		if (!Directory.Exists(markerDirectory) ||
			(File.GetAttributes(markerDirectory) & FileAttributes.ReparsePoint) != 0) return false;
		var markerPath = Path.Combine(path, MarkerDirectory, MarkerFile);
		if (!File.Exists(markerPath) || (File.GetAttributes(markerPath) & FileAttributes.ReparsePoint) != 0) return false;
		try {
			var marker = JsonSerializer.Deserialize<CopyMarker>(File.ReadAllText(markerPath), json);
			return marker?.Token == entry.Token && marker.SkillId == entry.SkillId && marker.TargetId == (entry.MarkerTargetId ?? entry.TargetId);
		} catch (JsonException) { return false; }
	}

	private List<StoredDeployment> ReadRegistry() => File.Exists(registryPath)
		? JsonSerializer.Deserialize<List<StoredDeployment>>(File.ReadAllText(registryPath), json)
		  ?? throw new IOException("The deployment registry is invalid.")
		: [];

	private void WriteRegistry(List<StoredDeployment> entries) => WriteAtomically(registryPath, entries);
	private void WriteJournal(DeploymentJournal journal) => WriteAtomically(journalPath, journal);

	private void WriteAtomically<T>(string path, T data) {
		var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
		using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
			JsonSerializer.Serialize(stream, data, json);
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
		new OperationId(entry.OperationId), entry.Scope, entry.Path, entry.SourceDirectory, entry.Name,
		entry.Mode, entry.ManifestSha256);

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
	private static bool IsWithin(string ancestor, string path) {
		var relative = Path.GetRelativePath(ancestor, path);
		return relative == "." || (relative != ".." &&
			!relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
			!Path.IsPathRooted(relative));
	}
	private static bool IsSafelyAbsent(string path) {
		AssertNoReparseAncestors(Path.GetDirectoryName(Path.GetFullPath(path))!);
		if (new DirectoryInfo(path).LinkTarget is not null) return false;
		try { _ = File.GetAttributes(path); return false; } catch (FileNotFoundException) { return true; } catch (DirectoryNotFoundException) { return true; }
	}

	private static bool PathExists(string path) => File.Exists(path) || Directory.Exists(path) ||
		new DirectoryInfo(path).LinkTarget is not null;
	private static void DeleteOwnedLink(string path) {
		// Unix treats a dangling directory symlink as a file system entry, not a directory.
		if (OperatingSystem.IsWindows()) Directory.Delete(path);
		else File.Delete(path);
	}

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

	private sealed record CopyMarker(string Token, Guid SkillId, string TargetId);
	private sealed record StoredDeployment(string Key, string Token, string TargetId, Guid SkillId,
		Guid AppliedRevision, Guid OperationId, SkillScope Scope, string Path, string SourceDirectory,
		string Name, string SnapshotName, DeploymentMode Mode, string ManifestSha256, string FilesSha256, bool Markerless = false, string? MarkerTargetId = null);
	private sealed record DeploymentJournal(StoredDeployment? Previous, StoredDeployment? Next,
		string Destination, string? Stage, string? Retained, string Action);
}