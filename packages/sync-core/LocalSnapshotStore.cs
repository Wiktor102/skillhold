using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Skillhold.Contracts;

namespace Skillhold.SyncCore;

/// <summary>Interruption points used by filesystem recovery tests.</summary>
public enum LocalSnapshotCrashPoint
{
    AfterJournalWritten,
    AfterSnapshotStaged,
    AfterStagePrepared,
    AfterPublicationMove,
    AfterPublishedJournal,
}

/// <summary>
/// Optional process-stop seam.  The production store leaves this unset and never
/// logs snapshot content.
/// </summary>
public interface ILocalSnapshotCrashInjector
{
    void Check(LocalSnapshotCrashPoint point);
}

/// <summary>Deterministic interruption injector for local snapshot tests.</summary>
public sealed class LocalSnapshotCrashInjector(LocalSnapshotCrashPoint point, int hitCount = 1)
    : ILocalSnapshotCrashInjector
{
    private int remainingHits = hitCount > 0
        ? hitCount
        : throw new ArgumentOutOfRangeException(nameof(hitCount));

    public LocalSnapshotCrashPoint Point { get; } = point;

    public void Check(LocalSnapshotCrashPoint point)
    {
        if (point == Point && Interlocked.Decrement(ref remainingHits) == 0)
        {
            throw new LocalSnapshotCrashException(point);
        }
    }
}

public sealed class LocalSnapshotCrashException(LocalSnapshotCrashPoint point)
    : IOException($"Injected local snapshot interruption at {point}.")
{
    public LocalSnapshotCrashPoint Point { get; } = point;
}

public sealed record LocalSnapshotReference(
    SkillId SkillId,
    RevisionId RevisionId,
    string DirectoryPath,
    string SnapshotSha256);

public sealed record LocalSnapshotRecoveryReport(
    int RecoveredPublicationCount,
    int DiscardedPublicationCount,
    int RemainingJournalCount);

/// <summary>
/// Publishes complete immutable snapshots beneath a local cache.  A journal is
/// written before staging and remains until the destination has been validated.
/// Recovery can therefore finish a move after a process stop at any filesystem
/// interruption point.
/// </summary>
public sealed class LocalSnapshotStore
{
    private const string SnapshotFileName = "snapshot.json";
    private const string JournalPrefix = ".skillhold-snapshot-";
    private const string JournalSuffix = ".json";
    private const string StagingDirectoryName = ".skillhold-staging";
    private const string JournalDirectoryName = ".skillhold-journals";

    private static readonly UnixFileMode OwnerDirectoryMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private static readonly UnixFileMode OwnerFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private readonly string root;
    private readonly string stagingRoot;
    private readonly string journalRoot;
    private readonly PortableLibraryLimits limits;
    private readonly ILocalSnapshotCrashInjector? crashInjector;

    public LocalSnapshotStore(
        string root,
        PortableLibraryLimits? limits = null,
        ILocalSnapshotCrashInjector? crashInjector = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        this.root = Path.GetFullPath(root);
        stagingRoot = Path.Combine(this.root, StagingDirectoryName);
        journalRoot = Path.Combine(this.root, JournalDirectoryName);
        this.limits = limits ?? PortableLibraryLimits.Default;
        this.limits.Validate();
        this.crashInjector = crashInjector;
    }

    public string RootPath => root;

    public async Task<LocalSnapshotReference> PublishAsync(
        PortableSkillSnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        _ = LocalSnapshot.FromPortable(snapshot).ToPortable(limits);
        await EnsureDirectoriesAsync(cancellationToken);

        var destination = GetDestination(snapshot.SkillId, snapshot.RevisionId);
        if (Directory.Exists(destination))
        {
            var existing = await ReadAsync(snapshot.SkillId, snapshot.RevisionId, cancellationToken);
            if (!string.Equals(existing.ManifestSha256, snapshot.ManifestSha256, StringComparison.Ordinal))
            {
                throw new IOException(
                    $"The immutable local snapshot {snapshot.SkillId}/{snapshot.RevisionId} already has different bytes.");
            }

            return new LocalSnapshotReference(
                snapshot.SkillId,
                snapshot.RevisionId,
                destination,
                existing.ManifestSha256);
        }

        var publicationId = Guid.NewGuid().ToString("N");
        var stage = Path.Combine(stagingRoot, publicationId);
        var journalPath = Path.Combine(journalRoot, JournalPrefix + publicationId + JournalSuffix);
        var snapshotJson = LocalSnapshot.FromPortable(snapshot).ToJson();
        var snapshotHash = Hash(snapshotJson);
        var journal = new SnapshotJournal(
            publicationId,
            snapshot.SkillId.Value,
            snapshot.RevisionId.Value,
            stage,
            destination,
            snapshotHash,
            SnapshotJournalState.Staging,
            DateTimeOffset.UtcNow);

        await WriteJournalAsync(journalPath, journal, cancellationToken);
        crashInjector?.Check(LocalSnapshotCrashPoint.AfterJournalWritten);

        Directory.CreateDirectory(stage);
        RestrictDirectory(stage);
        var snapshotPath = Path.Combine(stage, SnapshotFileName);
        await WriteFileDurablyAsync(snapshotPath, snapshotJson, cancellationToken);
        crashInjector?.Check(LocalSnapshotCrashPoint.AfterSnapshotStaged);

        journal = journal with { State = SnapshotJournalState.Ready };
        await WriteJournalAsync(journalPath, journal, cancellationToken);
        crashInjector?.Check(LocalSnapshotCrashPoint.AfterStagePrepared);

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            RestrictDirectory(Path.GetDirectoryName(destination)!);
            Directory.Move(stage, destination);
        }
        catch (IOException) when (Directory.Exists(destination))
        {
            // Another process may have published the same revision.  The winner's
            // immutable bytes are authoritative, but must still validate.
            DeleteDirectoryIfPresent(stage);
            var existing = await ReadAsync(snapshot.SkillId, snapshot.RevisionId, cancellationToken);
            if (!string.Equals(existing.ManifestSha256, snapshot.ManifestSha256, StringComparison.Ordinal))
            {
                throw new IOException(
                    $"The immutable local snapshot {snapshot.SkillId}/{snapshot.RevisionId} already has different bytes.");
            }
        }

        RestrictDirectory(destination);
        RestrictFile(Path.Combine(destination, SnapshotFileName));
        crashInjector?.Check(LocalSnapshotCrashPoint.AfterPublicationMove);

        journal = journal with { State = SnapshotJournalState.Published };
        await WriteJournalAsync(journalPath, journal, cancellationToken);
        crashInjector?.Check(LocalSnapshotCrashPoint.AfterPublishedJournal);
        DeleteFileIfPresent(journalPath);

        return new LocalSnapshotReference(snapshot.SkillId, snapshot.RevisionId, destination, snapshotHash);
    }

    public Task<LocalSnapshotReference> PublishAsync(
        LocalSnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return PublishAsync(snapshot.ToPortable(limits), cancellationToken);
    }

    public async Task<PortableSkillSnapshot> ReadAsync(
        SkillId skillId,
        RevisionId revisionId,
        CancellationToken cancellationToken = default)
    {
        var destination = GetDestination(skillId, revisionId);
        var snapshotPath = Path.Combine(destination, SnapshotFileName);
        if (!File.Exists(snapshotPath))
        {
            throw new FileNotFoundException("The local immutable snapshot does not exist.", snapshotPath);
        }

        var json = await File.ReadAllTextAsync(snapshotPath, Encoding.UTF8, cancellationToken);
        var snapshot = LocalSnapshot.FromJson(json, limits).ToPortable(limits);
        if (snapshot.SkillId != skillId || snapshot.RevisionId != revisionId)
        {
            throw new IOException("The local immutable snapshot identity does not match its directory.");
        }

        return snapshot;
    }

    public bool Exists(SkillId skillId, RevisionId revisionId) =>
        File.Exists(Path.Combine(GetDestination(skillId, revisionId), SnapshotFileName));

    public async Task<LocalSnapshotRecoveryReport> RecoverAsync(
        CancellationToken cancellationToken = default)
    {
        await EnsureDirectoriesAsync(cancellationToken);
        var recovered = 0;
        var discarded = 0;
        var journals = Directory.EnumerateFiles(journalRoot, JournalPrefix + "*" + JournalSuffix)
            .Order(StringComparer.Ordinal)
            .ToArray();

        foreach (var journalPath in journals)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SnapshotJournal? journal;
            try
            {
                var json = await File.ReadAllTextAsync(journalPath, Encoding.UTF8, cancellationToken);
                journal = JsonSerializer.Deserialize<SnapshotJournal>(json, LocalSyncJson.Options);
            }
            catch (JsonException)
            {
                journal = null;
            }

            if (journal is null || journal.PublicationId.Length == 0 ||
                journal.StagePath.Length == 0 || journal.DestinationPath.Length == 0)
            {
                DeleteFileIfPresent(journalPath);
                discarded++;
                continue;
            }

            try
            {
                if (Directory.Exists(journal.DestinationPath))
                {
                    try
                    {
                        _ = await ReadAsync(
                            new SkillId(journal.SkillId),
                            new RevisionId(journal.RevisionId),
                            cancellationToken);
                        var existingJson = await File.ReadAllTextAsync(
                            Path.Combine(journal.DestinationPath, SnapshotFileName),
                            Encoding.UTF8,
                            cancellationToken);
                        if (!string.Equals(Hash(existingJson), journal.SnapshotSha256, StringComparison.Ordinal))
                        {
                            throw new IOException("A local snapshot journal points to different immutable bytes.");
                        }

                        DeleteDirectoryIfPresent(journal.StagePath);
                        DeleteFileIfPresent(journalPath);
                        recovered++;
                        continue;
                    }
                    catch (FileNotFoundException)
                    {
                        // A stop may have left the destination directory in
                        // place before its complete snapshot file was flushed.
                        // The journal identifies this directory as store-owned.
                        DeleteDirectoryIfPresent(journal.DestinationPath);
                    }
                }

                var stagedSnapshotPath = Path.Combine(journal.StagePath, SnapshotFileName);
                if (!File.Exists(stagedSnapshotPath))
                {
                    DeleteDirectoryIfPresent(journal.StagePath);
                    DeleteFileIfPresent(journalPath);
                    discarded++;
                    continue;
                }

                var stagedJson = await File.ReadAllTextAsync(
                    stagedSnapshotPath,
                    Encoding.UTF8,
                    cancellationToken);
                var staged = LocalSnapshot.FromJson(stagedJson, limits).ToPortable(limits);
                if (staged.SkillId.Value != journal.SkillId || staged.RevisionId.Value != journal.RevisionId ||
                    !string.Equals(Hash(stagedJson), journal.SnapshotSha256, StringComparison.Ordinal))
                {
                    throw new IOException("A local snapshot journal failed identity or hash validation.");
                }

                Directory.CreateDirectory(Path.GetDirectoryName(journal.DestinationPath)!);
                RestrictDirectory(Path.GetDirectoryName(journal.DestinationPath)!);
                Directory.Move(journal.StagePath, journal.DestinationPath);
                RestrictDirectory(journal.DestinationPath);
                RestrictFile(Path.Combine(journal.DestinationPath, SnapshotFileName));
                DeleteFileIfPresent(journalPath);
                recovered++;
            }
            catch (Exception exception) when (IsRecoverableSnapshotFailure(exception))
            {
                // The journal is local state created by this store.  An invalid
                // staged value cannot be safely retried, so discard only that
                // staged publication and leave other revisions untouched.
                DeleteDirectoryIfPresent(journal.StagePath);
                DeleteFileIfPresent(journalPath);
                discarded++;
            }
        }

        return new LocalSnapshotRecoveryReport(
            recovered,
            discarded,
            Directory.EnumerateFiles(journalRoot, JournalPrefix + "*" + JournalSuffix).Count());
    }

    private async Task EnsureDirectoriesAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(stagingRoot);
        Directory.CreateDirectory(journalRoot);
        RestrictDirectory(root);
        RestrictDirectory(stagingRoot);
        RestrictDirectory(journalRoot);
        await Task.CompletedTask;
    }

    private string GetDestination(SkillId skillId, RevisionId revisionId) =>
        Path.Combine(root, skillId.ToString(), revisionId.ToString());

    private static async Task WriteJournalAsync(
        string path,
        SnapshotJournal journal,
        CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(journal, LocalSyncJson.Options);
        await WriteTextAtomicallyAsync(path, json, cancellationToken);
        RestrictFile(path);
    }

    private static async Task WriteFileDurablyAsync(
        string path,
        string content,
        CancellationToken cancellationToken)
    {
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

    private static async Task WriteTextAtomicallyAsync(
        string path,
        string content,
        CancellationToken cancellationToken)
    {
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            await WriteFileDurablyAsync(temporary, content, cancellationToken);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            DeleteFileIfPresent(temporary);
        }
    }

    private static string Hash(string content) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))).ToLowerInvariant();

    private static void DeleteFileIfPresent(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private static void DeleteDirectoryIfPresent(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    private static bool IsRecoverableSnapshotFailure(Exception exception) =>
        exception is JsonException or
            FormatException or
            InvalidDataException or
            PortableLibraryValidationException;

    private static void RestrictDirectory(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, OwnerDirectoryMode);
        }
    }

    private static void RestrictFile(string path)
    {
        if (!OperatingSystem.IsWindows() && File.Exists(path))
        {
            File.SetUnixFileMode(path, OwnerFileMode);
        }
    }

    private sealed record SnapshotJournal(
        string PublicationId,
        Guid SkillId,
        Guid RevisionId,
        string StagePath,
        string DestinationPath,
        string SnapshotSha256,
        SnapshotJournalState State,
        DateTimeOffset CreatedAt);

    private enum SnapshotJournalState
    {
        Staging,
        Ready,
        Published,
    }
}
