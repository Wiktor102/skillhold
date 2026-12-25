using System.Text;
using System.Text.Json;
using Skillhold.Contracts;

namespace Skillhold.SyncCore;

/// <summary>Publishes complete immutable snapshots beneath a local cache.</summary>
public sealed class LocalSnapshotStore {
	private const string SnapshotFileName = "snapshot.json";
	private const string JournalPrefix = ".skillhold-snapshot-";
	private const string StagingDirectoryName = ".skillhold-staging";
	private const string JournalDirectoryName = ".skillhold-journals";

	private static readonly UnixFileMode OwnerDirectoryMode =
		UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
	private static readonly UnixFileMode OwnerFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

	private readonly string root;
	private readonly string stagingRoot;
	private readonly string journalRoot;
	private readonly PortableLibraryLimits limits;

	public LocalSnapshotStore(
		string root,
		PortableLibraryLimits? limits = null) {
		ArgumentException.ThrowIfNullOrWhiteSpace(root);
		this.root = Path.GetFullPath(root);
		stagingRoot = Path.Combine(this.root, StagingDirectoryName);
		journalRoot = Path.Combine(this.root, JournalDirectoryName);
		this.limits = limits ?? PortableLibraryLimits.Default;
		this.limits.Validate();
	}

	public async Task PublishAsync(
		PortableSkillSnapshot snapshot,
		CancellationToken cancellationToken = default) {
		ArgumentNullException.ThrowIfNull(snapshot);
		_ = LocalSnapshot.FromPortable(snapshot).ToPortable(limits);
		await EnsureDirectoriesAsync(cancellationToken);

		var destination = GetDestination(snapshot.SkillId, snapshot.RevisionId);
		PortableSkillSnapshot? existing = null;
		if (File.Exists(Path.Combine(destination, SnapshotFileName))) {
			try {
				existing = await ReadAsync(snapshot.SkillId, snapshot.RevisionId, cancellationToken);
			} catch (Exception exception) when (exception is JsonException or FormatException or
				InvalidDataException or PortableLibraryValidationException) {
				// An interrupted older publisher can leave an incomplete snapshot.
			}
		}
		if (existing is not null) {
			if (!string.Equals(existing.ManifestSha256, snapshot.ManifestSha256, StringComparison.Ordinal)) {
				throw new IOException(
					$"The immutable local snapshot {snapshot.SkillId}/{snapshot.RevisionId} already has different bytes.");
			}

			return;
		}

		DeleteDirectoryIfPresent(destination);

		var publicationId = Guid.NewGuid().ToString("N");
		var stage = Path.Combine(stagingRoot, publicationId);
		var snapshotJson = LocalSnapshot.FromPortable(snapshot).ToJson();

		Directory.CreateDirectory(stage);
		RestrictDirectory(stage);
		var snapshotPath = Path.Combine(stage, SnapshotFileName);
		await WriteFileDurablyAsync(snapshotPath, snapshotJson, cancellationToken);
		try {
			Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
			RestrictDirectory(Path.GetDirectoryName(destination)!);
			Directory.Move(stage, destination);
		} catch (IOException) when (Directory.Exists(destination)) {
			// Another process may have published the same revision.  The winner's
			// immutable bytes are authoritative, but must still validate.
			DeleteDirectoryIfPresent(stage);
			existing = await ReadAsync(snapshot.SkillId, snapshot.RevisionId, cancellationToken);
			if (!string.Equals(existing.ManifestSha256, snapshot.ManifestSha256, StringComparison.Ordinal)) {
				throw new IOException(
					$"The immutable local snapshot {snapshot.SkillId}/{snapshot.RevisionId} already has different bytes.");
			}
		}

		RestrictDirectory(destination);
		RestrictFile(Path.Combine(destination, SnapshotFileName));
	}

	public async Task<PortableSkillSnapshot> ReadAsync(
		SkillId skillId,
		RevisionId revisionId,
		CancellationToken cancellationToken = default) {
		var destination = GetDestination(skillId, revisionId);
		var snapshotPath = Path.Combine(destination, SnapshotFileName);
		if (!File.Exists(snapshotPath)) {
			throw new FileNotFoundException("The local immutable snapshot does not exist.", snapshotPath);
		}

		var json = await File.ReadAllTextAsync(snapshotPath, Encoding.UTF8, cancellationToken);
		var snapshot = LocalSnapshot.FromJson(json, limits).ToPortable(limits);
		if (snapshot.SkillId != skillId || snapshot.RevisionId != revisionId) {
			throw new IOException("The local immutable snapshot identity does not match its directory.");
		}

		return snapshot;
	}

	public bool Exists(SkillId skillId, RevisionId revisionId) =>
		File.Exists(Path.Combine(GetDestination(skillId, revisionId), SnapshotFileName));

	public async Task RecoverAsync(CancellationToken cancellationToken = default) {
		await EnsureDirectoriesAsync(cancellationToken);
		foreach (var stage in Directory.EnumerateDirectories(stagingRoot)) {
			cancellationToken.ThrowIfCancellationRequested();
			Directory.Delete(stage, recursive: true);
		}

		// Earlier versions wrote journals, including temporary files. Ignore their
		// contents: incomplete destinations are replaced by the next download.
		if (Directory.Exists(journalRoot)) {
			foreach (var journal in Directory.EnumerateFiles(journalRoot, JournalPrefix + "*")) {
				cancellationToken.ThrowIfCancellationRequested();
				File.Delete(journal);
			}
		}
	}

	private async Task EnsureDirectoriesAsync(CancellationToken cancellationToken) {
		cancellationToken.ThrowIfCancellationRequested();
		Directory.CreateDirectory(root);
		Directory.CreateDirectory(stagingRoot);
		RestrictDirectory(root);
		RestrictDirectory(stagingRoot);
		await Task.CompletedTask;
	}

	private string GetDestination(SkillId skillId, RevisionId revisionId) =>
		Path.Combine(root, skillId.ToString(), revisionId.ToString());

	private static async Task WriteFileDurablyAsync(
		string path,
		string content,
		CancellationToken cancellationToken) {
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		await using var stream = new FileStream(
			path,
			FileMode.CreateNew,
			FileAccess.Write,
			FileShare.None,
			64 * 1024,
			FileOptions.SequentialScan | FileOptions.WriteThrough);
		var bytes = Encoding.UTF8.GetBytes(content);
		await stream.WriteAsync(bytes.AsMemory(), cancellationToken);
		await stream.FlushAsync(cancellationToken);
		stream.Flush(flushToDisk: true);
		RestrictFile(path);
	}

	private static void DeleteDirectoryIfPresent(string path) {
		if (Directory.Exists(path)) {
			Directory.Delete(path, recursive: true);
		}
	}

	private static void RestrictDirectory(string path) {
		if (!OperatingSystem.IsWindows()) {
			File.SetUnixFileMode(path, OwnerDirectoryMode);
		}
	}

	private static void RestrictFile(string path) {
		if (!OperatingSystem.IsWindows() && File.Exists(path)) {
			File.SetUnixFileMode(path, OwnerFileMode);
		}
	}
}
