using System.Text;
using System.Text.Json;
using Skillhold.Contracts;
using Skillhold.SyncCore;

namespace Skillhold.Agent;

internal sealed class WorkingTreeMaterializer(string stateRoot, string? sharedRoot = null) {
	internal sealed record PendingApply(string JournalPath, SkillId SkillId, RevisionId? RevisionId,
		RevisionId? PreviousRevisionId, RevisionId? ExpectedRetainedRevisionId,
		string DestinationPath, string RetainedPath, bool IsTombstone, bool? PreviousWasTombstone);
	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
	private readonly string workingRoot = Path.GetFullPath(sharedRoot ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(stateRoot))!, "shared"));
	private readonly string stagingRoot = Path.Combine(Path.GetFullPath(stateRoot), "apply-staging");
	private readonly string journalRoot = Path.Combine(Path.GetFullPath(stateRoot), "apply-journals");
	private readonly string retainedRoot = Path.Combine(Path.GetFullPath(stateRoot), "retained-working-trees");

	public async Task<IReadOnlyList<PendingApply>> RecoverAsync(CancellationToken cancellationToken) {
		EnsureRoots();
		var recovered = new List<PendingApply>();
		foreach (var journalPath in Directory.EnumerateFiles(journalRoot, "*.json").Order(StringComparer.Ordinal)) {
			cancellationToken.ThrowIfCancellationRequested();
			EnsureNoLinks(journalPath);
			var journal = ParseJournal(await File.ReadAllTextAsync(journalPath, cancellationToken));

			if (journal is null || !IsOwnedJournal(journalPath, journal)) {
				continue;
			}

			await ValidateTreesAsync(journal, cancellationToken);

			if (journal.Kind == "tombstone") {
				if (Directory.Exists(journal.DestinationPath) && !Directory.Exists(journal.RetainedPath)) {
					Directory.Move(journal.DestinationPath, journal.RetainedPath);
				}

				recovered.Add(new PendingApply(journalPath, new SkillId(journal.SkillId),
					journal.RevisionId is { } deleted ? new RevisionId(deleted) : null,
					journal.PreviousRevisionId is { } previous ? new RevisionId(previous) : null,
					journal.ExpectedRetainedRevisionId is { } expected ? new RevisionId(expected) : null,
					journal.DestinationPath, journal.RetainedPath, true, journal.PreviousWasTombstone));
				continue;
			}

			if (Directory.Exists(journal.StagePath) && Directory.Exists(journal.DestinationPath) &&
				!Directory.Exists(journal.RetainedPath)) {
				Directory.Move(journal.DestinationPath, journal.RetainedPath);
			}
			if (!Directory.Exists(journal.DestinationPath) && Directory.Exists(journal.StagePath)) {
				Directory.CreateDirectory(Path.GetDirectoryName(journal.DestinationPath)!);
				Directory.Move(journal.StagePath, journal.DestinationPath);
			}

			if (Directory.Exists(journal.DestinationPath)) {
				await WriteIdentityAsync(journal.DestinationPath, journal.SkillId, cancellationToken);
				if (Directory.Exists(journal.StagePath)) {
					Directory.Delete(journal.StagePath, recursive: true);
				}

				recovered.Add(new PendingApply(journalPath, new SkillId(journal.SkillId),
					journal.RevisionId is { } revision ? new RevisionId(revision) : null,
					journal.PreviousRevisionId is { } previous ? new RevisionId(previous) : null,
					journal.ExpectedRetainedRevisionId is { } expected ? new RevisionId(expected) : null,
					journal.DestinationPath, journal.RetainedPath, false, journal.PreviousWasTombstone));
			}
		}

		return recovered;
	}

	public async Task<string?> ApplyAsync(
		PortableSkillSnapshot snapshot,
		string destinationPath,
		CancellationToken cancellationToken,
		RevisionId? previousRevisionId = null,
		RevisionId? expectedRetainedRevisionId = null,
		bool previousWasTombstone = false) {
		ArgumentNullException.ThrowIfNull(snapshot);
		ValidateDestination(destinationPath);
		await ValidateIdentityAsync(destinationPath, snapshot.SkillId.Value, cancellationToken);
		EnsureRoots();
		var operationId = Guid.NewGuid();
		var stagePath = Path.Combine(stagingRoot, operationId.ToString("N"));
		var retainedPath = Path.Combine(retainedRoot, $"{snapshot.SkillId}-{operationId:N}");
		var journalPath = Path.Combine(journalRoot, $"{operationId:N}.json");
		Directory.CreateDirectory(stagePath);
		foreach (var file in snapshot.Files) {
			var path = Path.Combine(stagePath, file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			await File.WriteAllBytesAsync(path, file.GetContentCopy(), cancellationToken);
			if (!OperatingSystem.IsWindows() && file.IsExecutable) {
				var mode = File.GetUnixFileMode(path);
				File.SetUnixFileMode(path, mode | UnixFileMode.UserExecute);
			}
		}

		await WriteIdentityAsync(stagePath, snapshot.SkillId.Value, cancellationToken);
		var journal = new ApplyJournal(
			"apply",
			snapshot.SkillId.Value,
			snapshot.RevisionId.Value,
			stagePath,
			destinationPath,
			retainedPath,
			previousRevisionId?.Value,
			expectedRetainedRevisionId?.Value,
			previousWasTombstone);
		await WriteJournalAsync(journalPath, journal, cancellationToken);

		string? displacedPath = null;
		if (Directory.Exists(destinationPath)) {
			Directory.CreateDirectory(retainedRoot);
			Directory.Move(destinationPath, retainedPath);
			displacedPath = retainedPath;
		}

		Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
		Directory.Move(stagePath, destinationPath);
		return displacedPath;
	}

	public async Task<string?> ApplyTombstoneAsync(
		SkillId skillId,
		RevisionId revisionId,
		string destinationPath,
		CancellationToken cancellationToken,
		RevisionId? previousRevisionId = null,
		RevisionId? expectedRetainedRevisionId = null) {
		cancellationToken.ThrowIfCancellationRequested();
		ValidateDestination(destinationPath);
		await ValidateIdentityAsync(destinationPath, skillId.Value, cancellationToken);
		EnsureRoots();
		var operationId = Guid.NewGuid();
		var retainedPath = Path.Combine(retainedRoot, $"{skillId}-deleted-{operationId:N}");
		var journalPath = Path.Combine(journalRoot, $"{operationId:N}.json");
		await WriteJournalAsync(
			journalPath,
			new ApplyJournal("tombstone", skillId.Value, revisionId.Value, string.Empty, destinationPath, retainedPath,
				previousRevisionId?.Value, expectedRetainedRevisionId?.Value),
			cancellationToken);
		if (Directory.Exists(destinationPath)) {
			Directory.Move(destinationPath, retainedPath);
			return retainedPath;
		}
		return null;
	}

	public void Complete(SkillId skillId, RevisionId revisionId) {
		EnsureNoLinks(journalRoot);
		foreach (var path in Directory.EnumerateFiles(journalRoot, "*.json")) {
			EnsureNoLinks(path);
			var journal = ParseJournal(File.ReadAllText(path));
			if (journal is not null && IsOwnedJournal(path, journal) &&
				journal.SkillId == skillId.Value && journal.RevisionId == revisionId.Value) {
				File.Delete(path);
			}
		}
	}

	public async Task RestoreRetainedAsync(
		string destinationPath,
		string retainedPath,
		CancellationToken cancellationToken) {
		cancellationToken.ThrowIfCancellationRequested();
		ValidateDestination(destinationPath);
		EnsureNoLinks(retainedRoot);
		if (!SamePath(Path.GetDirectoryName(retainedPath), retainedRoot)) {
			throw new IOException("The retained working tree is outside the owned root.");
		}
		EnsureTreeHasNoLinks(retainedPath);
		var identity = await ReadIdentityAsync(retainedPath, cancellationToken);
		var name = Path.GetFileName(retainedPath);
		var suffix = name.Length >= 32 ? name[^32..] : string.Empty;
		if (identity is null || !Guid.TryParseExact(suffix, "N", out _) ||
			(name != $"{identity}-{suffix}" && name != $"{identity}-deleted-{suffix}")) {
			throw new IOException("The retained working tree identity does not match its operation.");
		}
		await ValidateIdentityAsync(destinationPath, identity.Value.Value, cancellationToken);
		if (!Directory.Exists(retainedPath)) {
			throw new DirectoryNotFoundException("The retained working tree is missing.");
		}

		if (Directory.Exists(destinationPath)) {
			var remotePath = Path.Combine(retainedRoot, $"remote-displaced-{Guid.NewGuid():N}");
			Directory.Move(destinationPath, remotePath);
		}

		Directory.Move(retainedPath, destinationPath);
	}

	public static async Task<SkillId?> ReadIdentityAsync(
		string workingDirectory,
		CancellationToken cancellationToken) {
		var path = Path.Combine(workingDirectory, ".skillhold", "identity");
		if (!File.Exists(path)) {
			return null;
		}

		var text = (await File.ReadAllTextAsync(path, cancellationToken)).Trim();
		return Guid.TryParse(text, out var value) && value != Guid.Empty ? new SkillId(value) : null;
	}

	public static async Task WriteIdentityAsync(
		string workingDirectory,
		Guid skillId,
		CancellationToken cancellationToken) {
		var directory = Path.Combine(workingDirectory, ".skillhold");
		EnsureNoLinks(Path.Combine(directory, "identity"));
		Directory.CreateDirectory(directory);
		var path = Path.Combine(directory, "identity");
		await File.WriteAllTextAsync(path, skillId.ToString("D"), cancellationToken);
		if (!OperatingSystem.IsWindows()) {
			File.SetUnixFileMode(
				directory,
				UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
			File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
		}
	}

	private static async Task WriteJournalAsync(
		string path,
		ApplyJournal journal,
		CancellationToken cancellationToken) {
		var temporary = $"{path}.tmp-{Guid.NewGuid():N}";
		try {
			await using (var stream = new FileStream(
				temporary,
				FileMode.CreateNew,
				FileAccess.Write,
				FileShare.None,
				64 * 1024,
				FileOptions.SequentialScan | FileOptions.WriteThrough)) {
				var content = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(journal, JsonOptions));
				await stream.WriteAsync(content, cancellationToken);
				await stream.FlushAsync(cancellationToken);
				stream.Flush(flushToDisk: true);
			}

			if (!OperatingSystem.IsWindows()) {
				File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
			}

			File.Move(temporary, path, overwrite: true);
		} finally {
			if (File.Exists(temporary)) {
				File.Delete(temporary);
			}
		}
	}

	private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
		? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

	private static ApplyJournal? ParseJournal(string contents) {
		try {
			return JsonSerializer.Deserialize<ApplyJournal>(contents, JsonOptions);
		} catch (JsonException) {
			return null;
		}
	}

	private static bool SamePath(string? actual, string expected) =>
		string.Equals(actual, expected, PathComparison);

	private bool IsOwnedJournal(string journalPath, ApplyJournal journal) {
		var operation = Path.GetFileNameWithoutExtension(journalPath);
		if (!Guid.TryParseExact(operation, "N", out _) || journal.SkillId == Guid.Empty ||
			journal.RevisionId is null || journal.RevisionId == Guid.Empty ||
			journal.PreviousRevisionId == Guid.Empty || journal.ExpectedRetainedRevisionId == Guid.Empty ||
			journal.Kind is not ("apply" or "tombstone")) {
			return false;
		}
		var retainedName = journal.Kind == "apply"
			? $"{journal.SkillId:D}-{operation}" : $"{journal.SkillId:D}-deleted-{operation}";
		if (!SamePath(journalPath, Path.Combine(journalRoot, $"{operation}.json")) ||
			!SamePath(journal.RetainedPath, Path.Combine(retainedRoot, retainedName)) ||
			!SamePath(journal.StagePath, journal.Kind == "apply" ? Path.Combine(stagingRoot, operation) : string.Empty)) {
			return false;
		}
		try {
			ValidateDestination(journal.DestinationPath);
			return true;
		} catch (Exception exception) when (exception is IOException or ArgumentException or NotSupportedException) {
			return false;
		}
	}

	private void ValidateDestination(string destination) {
		if (string.IsNullOrWhiteSpace(destination) || !Path.IsPathFullyQualified(destination) ||
			!SamePath(destination, Path.GetFullPath(destination)) ||
			!SamePath(Path.GetDirectoryName(destination), workingRoot)) {
			throw new IOException("The working tree destination is outside the approved shared root.");
		}
		EnsureNoLinks(destination);
	}

	private static async Task ValidateTreesAsync(ApplyJournal journal, CancellationToken cancellationToken) {
		if (journal.Kind == "apply") {
			await ValidateIdentityAsync(journal.StagePath, journal.SkillId, cancellationToken);
		}
		await ValidateIdentityAsync(journal.DestinationPath, journal.SkillId, cancellationToken);
		await ValidateIdentityAsync(journal.RetainedPath, journal.SkillId, cancellationToken);
	}

	private static async Task ValidateIdentityAsync(string path, Guid skillId, CancellationToken cancellationToken) {
		EnsureTreeHasNoLinks(path);
		if (Directory.Exists(path) && (await ReadIdentityAsync(path, cancellationToken))?.Value != skillId) {
			throw new IOException("The working tree identity does not match its operation.");
		}
	}

	private static void EnsureTreeHasNoLinks(string path) {
		EnsureNoLinks(path);
		if (!Directory.Exists(path)) return;
		foreach (var entry in Directory.EnumerateFileSystemEntries(path)) {
			EnsureNoLinks(entry);
			if (Directory.Exists(entry)) EnsureTreeHasNoLinks(entry);
		}
	}

	private static void EnsureNoLinks(string path) {
		for (var current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current)) {
			if (new FileInfo(current).LinkTarget is not null || new DirectoryInfo(current).LinkTarget is not null ||
				((File.Exists(current) || Directory.Exists(current)) &&
				(File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)) {
				throw new IOException("Working tree operations cannot follow symbolic links or reparse points.");
			}
		}
	}

	private void EnsureRoots() {
		EnsureNoLinks(stagingRoot);
		EnsureNoLinks(journalRoot);
		EnsureNoLinks(retainedRoot);
		EnsureNoLinks(workingRoot);
		Directory.CreateDirectory(stagingRoot);
		Directory.CreateDirectory(journalRoot);
		Directory.CreateDirectory(retainedRoot);
		if (!OperatingSystem.IsWindows()) {
			var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
			File.SetUnixFileMode(stagingRoot, mode);
			File.SetUnixFileMode(journalRoot, mode);
			File.SetUnixFileMode(retainedRoot, mode);
		}
	}

	private sealed record ApplyJournal(
		string Kind,
		Guid SkillId,
		Guid? RevisionId,
		string StagePath,
		string DestinationPath,
		string RetainedPath,
		Guid? PreviousRevisionId,
		Guid? ExpectedRetainedRevisionId = null,
		bool? PreviousWasTombstone = null);
}