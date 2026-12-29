using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Skillhold.Contracts;
using Skillhold.SyncCore;

namespace Skillhold.Server.Library;

/// <summary>
/// Durable immutable revision files. Publish a private stage before committing SQLite;
/// a retry validates and reuses the same final directory. SQLite owns acceptance.
/// </summary>
public sealed partial class RevisionFileStore : IAsyncDisposable {
	private const int CurrentFormatVersion = 1;
	private const string ManifestFileName = ".skillhold-manifest.json";
	private const string StagingDirectoryName = "staging";
	private const string RevisionDirectoryName = "revisions";

	private static readonly JsonSerializerOptions JsonOptions = new() {
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		PropertyNameCaseInsensitive = false,
		WriteIndented = false,
		Converters = { new JsonStringEnumConverter() },
	};

	private static readonly UnixFileMode OwnerDirectoryMode =
		UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

	private static readonly UnixFileMode OwnerFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

	private readonly string stagingDirectory;
	private readonly string revisionDirectory;
	private readonly RevisionFileStoreOptions options;
	private readonly IRevisionStoreCrashInjector? crashInjector;
	private readonly SemaphoreSlim gate = new(1, 1);
	private bool recovered;
	private bool disposed;

	public RevisionFileStore(
		string rootDirectory,
		RevisionFileStoreOptions? options = null,
		IRevisionStoreCrashInjector? crashInjector = null) {
		if (string.IsNullOrWhiteSpace(rootDirectory)) {
			throw new ArgumentException("An explicit revision-store root is required.", nameof(rootDirectory));
		}

		if (!Path.IsPathRooted(rootDirectory)) {
			throw new ArgumentException("The revision-store root must be an absolute path.", nameof(rootDirectory));
		}

		this.options = options ?? new RevisionFileStoreOptions();
		this.options.Validate();
		this.crashInjector = crashInjector;

		rootDirectory = NormalizeRoot(rootDirectory);
		CreateOwnedDirectory(rootDirectory);

		stagingDirectory = Path.Combine(rootDirectory, StagingDirectoryName);
		revisionDirectory = Path.Combine(rootDirectory, RevisionDirectoryName);

		CreateOwnedDirectory(stagingDirectory);
		CreateOwnedDirectory(revisionDirectory);
	}

	/// <summary>Publish complete durable files before the caller commits SQLite metadata.</summary>
	public async Task SaveAsync(RevisionFileStoreRequest request, CancellationToken cancellationToken = default) {
		var prepared = PrepareRequest(request);
		await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
		try {
			ThrowIfDisposed();
			CleanupStagingLocked(cancellationToken);
			var finalPath = GetRevisionPath(prepared.SkillId, prepared.RevisionId);
			if (Directory.Exists(finalPath)) {
				var existing = ToManifest(ValidateSnapshotDirectory(finalPath, "published"));
				if (existing.SkillId != prepared.SkillId || existing.RevisionId != prepared.RevisionId
					|| existing.Name != prepared.Name || existing.Scope != prepared.Scope
					|| existing.TombstoneRevisionId != prepared.TombstoneRevisionId
					|| !existing.Files.OrderBy(file => file.RelativePath, StringComparer.Ordinal).SequenceEqual(prepared.Manifest)) {
					throw new RevisionFileStoreOperationException("The revision already exists with different content or metadata.");
				}
				return;
			}

			var stagePath = GetStagePath(prepared.OperationId);
			await MaterializeStageAsync(stagePath, prepared, cancellationToken).ConfigureAwait(false);
			crashInjector?.Check(RevisionStoreCrashPoint.AfterStagePrepared);
			MoveDirectoryAtomically(stagePath, finalPath);
			FlushDirectory(Path.GetDirectoryName(finalPath)!);
			FlushDirectory(revisionDirectory);
			crashInjector?.Check(RevisionStoreCrashPoint.AfterPublicationMove);
		} finally {
			gate.Release();
		}
	}

	/// <summary>Discard private, uncommitted stages. Historical revisions and legacy journals are untouched.</summary>
	public async Task RecoverAsync(CancellationToken cancellationToken = default) {
		await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
		try {
			ThrowIfDisposed();
			CleanupStagingLocked(cancellationToken);
		} finally {
			gate.Release();
		}
	}

	private void CleanupStagingLocked(CancellationToken cancellationToken) {
		if (recovered) {
			return;
		}
		EnsureDirectoryTreeIsSafe(stagingDirectory);
		foreach (var stage in Directory.EnumerateDirectories(stagingDirectory)) {
			cancellationToken.ThrowIfCancellationRequested();
			DeleteStage(stage);
		}
		recovered = true;
	}

	public async Task<RevisionStoreRevision?> GetRevisionAsync(
		SkillId skillId,
		RevisionId revisionId,
		CancellationToken cancellationToken = default) {
		ValidateSkillId(skillId);
		ValidateRevisionId(revisionId);
		await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
		try {
			ThrowIfDisposed();
			CleanupStagingLocked(cancellationToken);
			var path = GetRevisionPath(skillId, revisionId);
			if (!Directory.Exists(path)) {
				return null;
			}

			var document = ValidateSnapshotDirectory(path, "published");
			if (document.SkillId != skillId.ToString() || document.RevisionId != revisionId.ToString()) {
				throw new RevisionFileStoreCorruptionException("The stored manifest identifies a different revision.");
			}
			var files = ReadRevisionFiles(path, document, cancellationToken);
			return new RevisionStoreRevision(ToManifest(document), files);
		} finally {
			gate.Release();
		}
	}

	public async Task<byte[]?> ReadFileAsync(
		SkillId skillId,
		RevisionId revisionId,
		string relativePath,
		CancellationToken cancellationToken = default) {
		var normalizedPath = NormalizeRelativePath(relativePath, options);
		var revision = await GetRevisionAsync(skillId, revisionId, cancellationToken).ConfigureAwait(false);
		if (revision is null) {
			return null;
		}

		var file = revision.Files.FirstOrDefault(item =>
			string.Equals(item.Manifest.RelativePath, normalizedPath, StringComparison.Ordinal));
		return file?.Content;
	}

	public ValueTask DisposeAsync() {
		if (!disposed) {
			disposed = true;
			gate.Dispose();
		}

		return ValueTask.CompletedTask;
	}

	private async Task MaterializeStageAsync(
		string stagePath,
		PreparedRequest request,
		CancellationToken cancellationToken) {
		DeleteStage(stagePath);
		CreateOwnedDirectory(stagePath);

		foreach (var file in request.Files) {
			cancellationToken.ThrowIfCancellationRequested();
			var destination = GetContainedPath(stagePath, file.RelativePath);
			var parent = Path.GetDirectoryName(destination)!;
			CreateOwnedDirectoryTree(parent, stagePath);
			await using (var stream = new FileStream(
				destination,
				FileMode.CreateNew,
				FileAccess.Write,
				FileShare.Read,
				bufferSize: 64 * 1024,
				options: FileOptions.SequentialScan | FileOptions.WriteThrough)) {
				await stream.WriteAsync(file.Content, cancellationToken).ConfigureAwait(false);
				await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
				stream.Flush(flushToDisk: true);
			}

			SetOwnerFilePermissions(destination, file.IsExecutable);
			crashInjector?.Check(RevisionStoreCrashPoint.AfterFileWrite);
		}

		var manifestPath = Path.Combine(stagePath, ManifestFileName);
		await WriteJsonFileAsync(manifestPath, ToSnapshotDocument(request), cancellationToken).ConfigureAwait(false);
		ValidateSnapshotDirectory(stagePath, "staging");
		foreach (var directory in Directory.EnumerateDirectories(stagePath, "*", SearchOption.AllDirectories)) {
			FlushDirectory(directory);
		}
		FlushDirectory(stagePath);
	}

	private static void MoveDirectoryAtomically(string source, string destination) {
		var parent = Path.GetDirectoryName(destination)!;
		CreateOwnedDirectory(parent);
		if (Directory.Exists(destination)) {
			throw new RevisionFileStoreCorruptionException(
				$"Cannot publish because the destination already exists: {destination}.");
		}

		try {
			Directory.Move(source, destination);
		} catch (IOException exception) when (Directory.Exists(destination)) {
			throw new RevisionFileStoreCorruptionException(
				"The publication destination appeared concurrently.",
				exception);
		}
	}

	private static async Task WriteJsonFileAsync<T>(string path, T value, CancellationToken cancellationToken) {
		await using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
			bufferSize: 16 * 1024, options: FileOptions.SequentialScan | FileOptions.WriteThrough)) {
			await JsonSerializer.SerializeAsync(stream, value, JsonOptions, cancellationToken).ConfigureAwait(false);
			await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
			stream.Flush(flushToDisk: true);
		}
		SetOwnerFilePermissions(path, executable: false);
	}

	private PreparedRequest PrepareRequest(RevisionFileStoreRequest request) {
		ArgumentNullException.ThrowIfNull(request);
		ValidateSkillId(request.SkillId);
		ValidateRevisionId(request.RevisionId);
		ValidateOperationId(request.OperationId);
		if (!Enum.IsDefined(request.Scope)) {
			throw new RevisionFileStoreValidationException("The skill scope is invalid.");
		}

		if (string.IsNullOrWhiteSpace(request.Name)
			|| request.Name.Length > options.MaxSkillNameLength
			|| request.Name.Any(static character => char.IsControl(character))) {
			throw new RevisionFileStoreValidationException(
				"The skill name is empty, too long, or contains control characters.");
		}

		if (request.Files is null) {
			throw new RevisionFileStoreValidationException("A complete file list is required.");
		}

		if (request.Files.Count > options.MaxFileCount) {
			throw new RevisionFileStoreValidationException("The revision contains too many files.");
		}

		var files = new List<PreparedFile>(request.Files.Count);
		var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		long totalBytes = 0;
		foreach (var input in request.Files) {
			if (input is null) {
				throw new RevisionFileStoreValidationException("The complete file list contains a null entry.");
			}

			var relativePath = NormalizeRelativePath(input.RelativePath, options);
			if (IsReservedStorePath(relativePath)) {
				throw new RevisionFileStoreValidationException(
					$"File path {relativePath} is reserved for revision-store metadata.");
			}

			var collisionKey = PortablePath.GetCollisionKey(relativePath);
			if (!seenPaths.Add(collisionKey)) {
				throw new RevisionFileStoreValidationException(
					$"The revision contains colliding file paths: {relativePath}.");
			}

			var size = input.Content.Length;
			if (size > options.MaxFileBytes) {
				throw new RevisionFileStoreValidationException(
					$"File {relativePath} exceeds the per-file size limit.");
			}

			totalBytes = checked(totalBytes + size);
			if (totalBytes > options.MaxTotalBytes) {
				throw new RevisionFileStoreValidationException("The revision exceeds the total size limit.");
			}

			var bytes = input.Content.ToArray();
			var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
			if (input.ExpectedSha256 is not null) {
				ValidateHash(input.ExpectedSha256, relativePath);
				if (!string.Equals(hash, input.ExpectedSha256, StringComparison.OrdinalIgnoreCase)) {
					throw new RevisionFileStoreValidationException(
						$"The supplied hash for {relativePath} does not match its bytes.");
				}
			}

			files.Add(new PreparedFile(relativePath, bytes, hash, input.IsExecutable));
		}

		files.Sort(static (left, right) => string.CompareOrdinal(left.RelativePath, right.RelativePath));
		var manifest = files
			.Select(static file => new SkillFileManifestEntry(
				file.RelativePath,
				file.Sha256,
				file.Content.LongLength,
				file.IsExecutable))
			.ToArray();

		if (request.ExpectedManifest is not null) {
			VerifyExpectedManifest(request.ExpectedManifest, manifest);
		}

		return new PreparedRequest(
			request.SkillId,
			request.RevisionId,
			request.OperationId,
			request.Name,
			request.Scope,
			request.TombstoneRevisionId,
			files,
			manifest);
	}

	private static void VerifyExpectedManifest(
		IReadOnlyList<SkillFileManifestEntry> expected,
		SkillFileManifestEntry[] actual) {
		if (expected.Count != actual.Length) {
			throw new RevisionFileStoreValidationException(
				"The supplied manifest does not contain exactly the supplied files.");
		}

		var expectedByPath = new Dictionary<string, SkillFileManifestEntry>(StringComparer.Ordinal);
		foreach (var entry in expected) {
			var path = NormalizeRelativePath(entry.RelativePath, new RevisionFileStoreOptions());
			if (!expectedByPath.TryAdd(path, entry with { RelativePath = path })) {
				throw new RevisionFileStoreValidationException("The supplied manifest contains duplicate paths.");
			}
		}

		foreach (var entry in actual) {
			if (!expectedByPath.TryGetValue(entry.RelativePath, out var expectedEntry)
				|| !string.Equals(expectedEntry.Sha256, entry.Sha256, StringComparison.OrdinalIgnoreCase)
				|| expectedEntry.SizeBytes != entry.SizeBytes
				|| expectedEntry.IsExecutable != entry.IsExecutable) {
				throw new RevisionFileStoreValidationException(
					$"The supplied manifest does not match file {entry.RelativePath}.");
			}
		}
	}

	private static SnapshotDocument ValidateSnapshotDirectory(
		string directory,
		string description) {
		EnsureDirectoryTreeIsSafe(directory);
		var document = ReadSnapshotDocument(directory, description);
		var expectedFiles = document.Manifest
			.Select(ToManifestEntry)
			.ToDictionary(static entry => entry.RelativePath, StringComparer.Ordinal);
		var discovered = new HashSet<string>(StringComparer.Ordinal);

		foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)) {
			if (IsReparsePoint(path)) {
				throw new RevisionFileStoreCorruptionException("A snapshot file cannot be a symlink or reparse point.");
			}
			var relative = Path.GetRelativePath(directory, path).Replace('\\', '/');
			if (string.Equals(relative, ManifestFileName, StringComparison.Ordinal)) {
				continue;
			}

			var normalized = NormalizeRelativePath(relative, new RevisionFileStoreOptions());
			if (relative != normalized || !expectedFiles.TryGetValue(normalized, out var entry) || !discovered.Add(normalized)) {
				throw new RevisionFileStoreCorruptionException(
					$"The {description} snapshot contains an unexpected or duplicate file: {relative}.");
			}

			var fileInfo = new FileInfo(path);
			if (fileInfo.Length != entry.SizeBytes) {
				throw new RevisionFileStoreCorruptionException(
					$"The {description} snapshot size does not match its manifest for {normalized}.");
			}

			var hash = ComputeFileHash(path);
			if (!string.Equals(hash, entry.Sha256, StringComparison.OrdinalIgnoreCase)) {
				throw new RevisionFileStoreCorruptionException(
					$"The {description} snapshot hash does not match its manifest for {normalized}.");
			}

			if (!OperatingSystem.IsWindows()) {
				var mode = File.GetUnixFileMode(path);
				var executable = (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
				if (executable != entry.IsExecutable) {
					throw new RevisionFileStoreCorruptionException(
						$"The {description} snapshot executable-bit metadata does not match its manifest for {normalized}.");
				}
			}
		}

		if (discovered.Count != expectedFiles.Count) {
			throw new RevisionFileStoreCorruptionException(
				$"The {description} snapshot is missing one or more manifest files.");
		}
		return document;
	}

	private static SnapshotDocument ReadSnapshotDocument(
		string directory,
		string description) {
		var manifestPath = Path.Combine(directory, ManifestFileName);
		if (!File.Exists(manifestPath)) {
			throw new RevisionFileStoreCorruptionException($"The {description} snapshot has no manifest.");
		}

		if (IsReparsePoint(manifestPath)) {
			throw new RevisionFileStoreCorruptionException(
				$"The {description} manifest is a symlink or reparse point.");
		}

		SnapshotDocument document;
		try {
			document = JsonSerializer.Deserialize<SnapshotDocument>(File.ReadAllBytes(manifestPath), JsonOptions)
				?? throw new RevisionFileStoreCorruptionException($"The {description} manifest is empty.");
		} catch (JsonException exception) {
			throw new RevisionFileStoreCorruptionException(
				$"The {description} manifest is not valid JSON.",
				exception);
		}

		ValidateSnapshotDocument(document, description);

		return document;
	}

	private static bool IsReservedStorePath(string relativePath) =>
		relativePath.StartsWith(".skillhold-", StringComparison.Ordinal)
		|| relativePath.StartsWith(".skillsync-", StringComparison.Ordinal);

	private static List<RevisionStoreFile> ReadRevisionFiles(
		string directory,
		SnapshotDocument document,
		CancellationToken cancellationToken) {
		var files = new List<RevisionStoreFile>(document.Manifest.Count);
		foreach (var entry in document.Manifest.Select(ToManifestEntry)) {
			cancellationToken.ThrowIfCancellationRequested();
			var path = GetContainedPath(directory, entry.RelativePath);
			files.Add(new RevisionStoreFile(entry, File.ReadAllBytes(path)));
		}

		return files;
	}

	private static void ValidateSnapshotDocument(SnapshotDocument document, string description) {
		if (document.FormatVersion != CurrentFormatVersion
			|| !Guid.TryParse(document.SkillId, out var skillId)
			|| skillId == Guid.Empty
			|| !Guid.TryParse(document.RevisionId, out var revisionId)
			|| revisionId == Guid.Empty
			|| string.IsNullOrWhiteSpace(document.Name)
			|| !Enum.IsDefined(document.Scope)
			|| document.Manifest is null) {
			throw new RevisionFileStoreCorruptionException($"The {description} manifest has invalid metadata.");
		}

		if (document.TombstoneRevisionId is not null
			&& (!Guid.TryParse(document.TombstoneRevisionId, out var tombstoneRevisionId)
				|| tombstoneRevisionId == Guid.Empty)) {
			throw new RevisionFileStoreCorruptionException(
				$"The {description} manifest has an invalid tombstone revision ID.");
		}

		var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var entry in document.Manifest) {
			var manifestEntry = ToManifestEntry(entry);
			if (!seen.Add(PortablePath.GetCollisionKey(manifestEntry.RelativePath))) {
				throw new RevisionFileStoreCorruptionException(
					$"The {description} manifest contains colliding paths.");
			}

			ValidateHash(manifestEntry.Sha256, manifestEntry.RelativePath);
			if (manifestEntry.SizeBytes < 0) {
				throw new RevisionFileStoreCorruptionException(
					$"The {description} manifest contains a negative file size.");
			}
		}
	}

	private static void DeleteStage(string stagePath) {
		if (!Directory.Exists(stagePath)) {
			return;
		}

		EnsureDirectoryTreeIsSafe(stagePath);
		Directory.Delete(stagePath, recursive: true);
	}

	private string GetStagePath(OperationId operationId) {
		ValidateOperationId(operationId);
		return Path.Combine(stagingDirectory, operationId.ToString());
	}

	private string GetRevisionPath(SkillId skillId, RevisionId revisionId) {
		ValidateSkillId(skillId);
		ValidateRevisionId(revisionId);
		return Path.Combine(revisionDirectory, skillId.ToString(), revisionId.ToString());
	}

	private static string GetContainedPath(string directory, string relativePath) {
		var fullDirectory = Path.GetFullPath(directory);
		var fullPath = Path.GetFullPath(Path.Combine(fullDirectory, relativePath.Replace('/', Path.DirectorySeparatorChar)));
		var prefix = fullDirectory.EndsWith(Path.DirectorySeparatorChar)
			? fullDirectory
			: fullDirectory + Path.DirectorySeparatorChar;
		if (!string.Equals(fullPath, fullDirectory, StringComparison.Ordinal)
			&& !fullPath.StartsWith(prefix, StringComparison.Ordinal)) {
			throw new RevisionFileStoreValidationException("A file path escapes the revision root.");
		}

		return fullPath;
	}

	private static string NormalizeRoot(string root) {
		var full = Path.GetFullPath(root);
		var volumeRoot = Path.GetPathRoot(full);
		if (string.IsNullOrEmpty(volumeRoot)
			|| string.Equals(
				full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
				volumeRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
				OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) {
			throw new ArgumentException(
				"The revision-store root must be a dedicated directory, not a filesystem root.",
				nameof(root));
		}

		return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
	}

	// New revisions share the ingestion policy. Store metadata names remain a separate restriction.
	private static string NormalizeRelativePath(string path, RevisionFileStoreOptions options) {
		if (path is null) {
			throw new RevisionFileStoreValidationException("A file path is required.");
		}

		try {
			return PortablePath.NormalizeAndValidate(path, new PortableLibraryLimits {
				MaxPathBytes = Math.Min(options.MaxPathLength, PortableLibraryLimits.Default.MaxPathBytes),
				MaxSegmentBytes = Math.Min(options.MaxPathSegmentLength, PortableLibraryLimits.Default.MaxSegmentBytes),
			});
		} catch (PortablePathException exception) {
			throw new RevisionFileStoreValidationException(exception.Message);
		}
	}

	private static void ValidateHash(string hash, string description) {
		if (hash.Length != 64 || hash.Any(static character => !Uri.IsHexDigit(character))) {
			throw new RevisionFileStoreCorruptionException($"The hash for {description} is invalid.");
		}
	}

	private static void ValidateSkillId(SkillId skillId) {
		if (skillId.Value == Guid.Empty) {
			throw new RevisionFileStoreValidationException("A non-empty skill ID is required.");
		}
	}

	private static void ValidateRevisionId(RevisionId revisionId) {
		if (revisionId.Value == Guid.Empty) {
			throw new RevisionFileStoreValidationException("A non-empty revision ID is required.");
		}
	}

	private static void ValidateOperationId(OperationId operationId) {
		if (operationId.Value == Guid.Empty) {
			throw new RevisionFileStoreValidationException("A non-empty operation ID is required.");
		}
	}

	private static void EnsureDirectoryTreeIsSafe(string directory) {
		if (!Directory.Exists(directory)) {
			throw new RevisionFileStoreCorruptionException($"Directory {directory} does not exist.");
		}

		var current = new DirectoryInfo(directory);
		while (current is not null) {
			if ((current.Attributes & FileAttributes.ReparsePoint) != 0) {
				throw new RevisionFileStoreCorruptionException(
					$"Directory {directory} contains a symlink or reparse point.");
			}

			if (string.Equals(
				current.FullName,
				Path.GetPathRoot(current.FullName),
				OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) {
				break;
			}

			current = current.Parent;
		}

		foreach (var childDirectory in Directory.EnumerateDirectories(directory)) {
			EnsureDirectoryTreeIsSafe(childDirectory);
		}
	}

	private static bool IsReparsePoint(string path) {
		return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
	}

	private static void CreateOwnedDirectory(string path) {
		for (var ancestor = new DirectoryInfo(path); ancestor is not null; ancestor = ancestor.Parent) {
			if (ancestor.Exists && (ancestor.Attributes & FileAttributes.ReparsePoint) != 0) {
				throw new RevisionFileStoreValidationException("A store directory cannot contain a symlink or reparse point.");
			}
		}
		Directory.CreateDirectory(path);
		if (IsReparsePoint(path)) {
			throw new RevisionFileStoreValidationException(
				$"Directory {path} cannot be a symlink or reparse point.");
		}

		if (!OperatingSystem.IsWindows()) {
			File.SetUnixFileMode(path, OwnerDirectoryMode);
		}
	}

	private static void CreateOwnedDirectoryTree(string path, string root) {
		var fullRoot = Path.GetFullPath(root);
		var fullPath = Path.GetFullPath(path);
		var prefix = fullRoot.EndsWith(Path.DirectorySeparatorChar)
			? fullRoot
			: fullRoot + Path.DirectorySeparatorChar;
		if (!string.Equals(fullPath, fullRoot, StringComparison.Ordinal)
			&& !fullPath.StartsWith(prefix, StringComparison.Ordinal)) {
			throw new RevisionFileStoreValidationException(
				"A directory path escapes the staging root.");
		}

		var relative = Path.GetRelativePath(fullRoot, fullPath);
		var current = fullRoot;
		foreach (var segment in relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) {
			if (string.IsNullOrEmpty(segment)) {
				continue;
			}

			current = Path.Combine(current, segment);
			CreateOwnedDirectory(current);
		}
	}

	private static void SetOwnerFilePermissions(string path, bool executable) {
		if (!OperatingSystem.IsWindows()) {
			File.SetUnixFileMode(path, executable
				? OwnerFileMode | UnixFileMode.UserExecute
				: OwnerFileMode);
		}
	}

	/// <summary>
	/// Makes created and renamed entries survive a power loss. FileStream refuses to open a
	/// directory, so this calls fsync directly. Windows has no equivalent call.
	/// </summary>
	private static void FlushDirectory(string path) {
		if (OperatingSystem.IsWindows()) {
			return;
		}

		var descriptor = OpenDescriptor(path, ReadOnlyFlag);
		if (descriptor < 0) {
			throw new IOException($"The store directory could not be opened for flushing (error {Marshal.GetLastPInvokeError()}).");
		}

		try {
			// Some filesystems do not support flushing directories and report an invalid argument.
			if (SyncDescriptor(descriptor) != 0 && Marshal.GetLastPInvokeError() is var error && error != InvalidArgumentError) {
				throw new IOException($"The store directory could not be flushed (error {error}).");
			}
		} finally {
			_ = CloseDescriptor(descriptor);
		}
	}

	private const int ReadOnlyFlag = 0;
	private const int InvalidArgumentError = 22;

	[LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
	private static partial int OpenDescriptor(string path, int flags);

	[LibraryImport("libc", EntryPoint = "fsync", SetLastError = true)]
	private static partial int SyncDescriptor(int descriptor);

	[LibraryImport("libc", EntryPoint = "close")]
	private static partial int CloseDescriptor(int descriptor);

	private static string ComputeFileHash(string path) {
		using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
		return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
	}

	private static SkillManifest ToManifest(SnapshotDocument document) {
		return new SkillManifest(
			new SkillId(Guid.Parse(document.SkillId)),
			new RevisionId(Guid.Parse(document.RevisionId)),
			document.Name,
			document.Scope,
			document.Manifest.Select(ToManifestEntry).ToArray(),
			document.TombstoneRevisionId is null
				? null
				: new RevisionId(Guid.Parse(document.TombstoneRevisionId)));
	}

	private static SnapshotDocument ToSnapshotDocument(PreparedRequest request) {
		return new SnapshotDocument {
			FormatVersion = CurrentFormatVersion,
			SkillId = request.SkillId.ToString(),
			RevisionId = request.RevisionId.ToString(),
			Name = request.Name,
			Scope = request.Scope,
			TombstoneRevisionId = request.TombstoneRevisionId?.ToString(),
			Manifest = request.Manifest.Select(ToManifestDocument).ToList(),
		};
	}

	private static ManifestEntryDocument ToManifestDocument(SkillFileManifestEntry entry) {
		return new ManifestEntryDocument {
			RelativePath = entry.RelativePath,
			Sha256 = entry.Sha256,
			SizeBytes = entry.SizeBytes,
			IsExecutable = entry.IsExecutable,
		};
	}

	private static SkillFileManifestEntry ToManifestEntry(ManifestEntryDocument entry) {
		if (entry is null || entry.RelativePath is null || entry.Sha256 is null) {
			throw new RevisionFileStoreCorruptionException("A manifest contains a null file entry.");
		}

		var path = NormalizeRelativePath(entry.RelativePath, new RevisionFileStoreOptions());
		return new SkillFileManifestEntry(path, entry.Sha256.ToLowerInvariant(), entry.SizeBytes, entry.IsExecutable);
	}

	private void ThrowIfDisposed() {
		ObjectDisposedException.ThrowIf(disposed, this);
	}

	private sealed record PreparedRequest(
		SkillId SkillId,
		RevisionId RevisionId,
		OperationId OperationId,
		string Name,
		SkillScope Scope,
		RevisionId? TombstoneRevisionId,
		IReadOnlyList<PreparedFile> Files,
		IReadOnlyList<SkillFileManifestEntry> Manifest);

	private sealed record PreparedFile(
		string RelativePath,
		byte[] Content,
		string Sha256,
		bool IsExecutable);

	private sealed class SnapshotDocument {
		public int FormatVersion { get; set; }
		public string SkillId { get; set; } = string.Empty;
		public string RevisionId { get; set; } = string.Empty;
		public string Name { get; set; } = string.Empty;
		public SkillScope Scope { get; set; }
		public string? TombstoneRevisionId { get; set; }
		public List<ManifestEntryDocument> Manifest { get; set; } = [];
	}

	private sealed class ManifestEntryDocument {
		public string? RelativePath { get; set; }
		public string? Sha256 { get; set; }
		public long SizeBytes { get; set; }
		public bool IsExecutable { get; set; }
	}
}