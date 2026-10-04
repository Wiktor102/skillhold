using System.Security.Cryptography;
using System.Text.Json;
using Skillhold.Contracts;

namespace Skillhold.SyncCore;

/// <summary>
/// The operation a background service keeps in its durable outbound queue.
/// </summary>
public enum LocalOperationKind
{
    Create,
    Publish,
    Rename,
    Delete,
    Restore,
    ResolveConflict,
    DeploymentPublish,
}

/// <summary>
/// Durable state for one outbound operation.  In-flight work is returned to the
/// queue on startup, so a process stop cannot strand an operation.
/// </summary>
public enum LocalOutboxState
{
    Pending,
    InFlight,
    Failed,
    Succeeded,
    Conflict,
    Rejected,
}

/// <summary>
/// A complete immutable local snapshot.  It is deliberately separate from a
/// working directory.  A caller may edit the working tree after creating this
/// value without changing the bytes that a retry will send.
/// </summary>
public sealed class LocalSnapshot
{
    private readonly IReadOnlyList<LocalSnapshotFile> files;

    private LocalSnapshot(
        SkillId skillId,
        RevisionId revisionId,
        string name,
        SkillScope scope,
        IReadOnlyList<LocalSnapshotFile> files)
    {
        SkillId = skillId;
        RevisionId = revisionId;
        Name = name;
        Scope = scope;
        this.files = Array.AsReadOnly(files.ToArray());
    }

    public SkillId SkillId { get; }

    public RevisionId RevisionId { get; }

    public string Name { get; }

    public SkillScope Scope { get; }

    public IReadOnlyList<LocalSnapshotFile> Files => files;

    public static LocalSnapshot FromPortable(PortableSkillSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Scope != SkillScope.Shared)
        {
            throw new NotSupportedException(
                "Local-only skill content is not part of the shared synchronization cache.");
        }

        return new LocalSnapshot(
            snapshot.SkillId,
            snapshot.RevisionId,
            snapshot.Name,
            snapshot.Scope,
            snapshot.Files.Select(LocalSnapshotFile.FromPortable).ToArray());
    }

    public PortableSkillSnapshot ToPortable(PortableLibraryLimits? limits = null)
    {
        limits ??= PortableLibraryLimits.Default;
        limits.Validate();
        return PortableSkillSnapshot.Create(
            SkillId,
            RevisionId,
            Name,
            files.Select(file => file.ToPortable(limits)),
            Scope,
            limits);
    }

    public string ToJson()
    {
        var document = new LocalSnapshotDocument(
            SkillId.Value,
            RevisionId.Value,
            Name,
            Scope,
            files.Select(file => file.ToDocument()).ToArray());
        return JsonSerializer.Serialize(document, LocalSyncJson.Options);
    }

    public static LocalSnapshot FromJson(
        string json,
        PortableLibraryLimits? limits = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        limits ??= PortableLibraryLimits.Default;
        limits.Validate();

        LocalSnapshotDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<LocalSnapshotDocument>(json, LocalSyncJson.Options);
        }
        catch (JsonException exception)
        {
            throw new PortableLibraryValidationException(
                PortableLibraryErrorCode.InvalidArchive,
                "The durable local snapshot is not valid JSON.",
                innerException: exception);
        }

        if (document is null || document.SkillId == Guid.Empty || document.RevisionId == Guid.Empty ||
            string.IsNullOrWhiteSpace(document.Name) || document.Files is null)
        {
            throw new PortableLibraryValidationException(
                PortableLibraryErrorCode.InvalidArchive,
                "The durable local snapshot is incomplete.");
        }

        if (document.Scope != SkillScope.Shared)
        {
            throw new NotSupportedException(
                "Local-only skill content is not part of the shared synchronization cache.");
        }

        var files = document.Files
            .Select(file => LocalSnapshotFile.FromDocument(file, limits))
            .ToArray();
        var snapshot = new LocalSnapshot(
            new SkillId(document.SkillId),
            new RevisionId(document.RevisionId),
            document.Name,
            document.Scope,
            files);

        // Re-run all portable validation, including aggregate limits and path
        // collisions, before a snapshot can leave the database.
        _ = snapshot.ToPortable(limits);
        return snapshot;
    }

}

/// <summary>One copied file in a <see cref="LocalSnapshot"/>.</summary>
public sealed class LocalSnapshotFile
{
    private readonly byte[] content;

    public LocalSnapshotFile(
        string relativePath,
        ReadOnlyMemory<byte> content,
        bool isExecutable,
        string? sha256 = null)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        this.content = content.ToArray();
        RelativePath = PortablePath.NormalizeAndValidate(relativePath);
        IsExecutable = isExecutable;
        SizeBytes = this.content.LongLength;
        Sha256 = sha256 ?? Hash(this.content);
        if (!string.Equals(Sha256, Hash(this.content), StringComparison.OrdinalIgnoreCase))
        {
            throw new PortableLibraryValidationException(
                PortableLibraryErrorCode.InvalidArchive,
                $"The durable local snapshot has an invalid hash for '{RelativePath}'.",
                RelativePath);
        }
    }

    public string RelativePath { get; }

    public ReadOnlyMemory<byte> Content => content;

    public bool IsExecutable { get; }

    public long SizeBytes { get; }

    public string Sha256 { get; }

    public byte[] GetContentCopy() => content.ToArray();

    public static LocalSnapshotFile FromPortable(PortableSkillFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return new LocalSnapshotFile(file.RelativePath, file.Content, file.IsExecutable, file.Sha256);
    }

    internal PortableSkillFile ToPortable(PortableLibraryLimits limits) =>
        new(RelativePath, content, IsExecutable, limits);

    internal LocalSnapshotFileDocument ToDocument() =>
        new(RelativePath, Convert.ToBase64String(content), IsExecutable, Sha256, SizeBytes);

    internal static LocalSnapshotFile FromDocument(
        LocalSnapshotFileDocument document,
        PortableLibraryLimits limits)
    {
        if (document is null || string.IsNullOrWhiteSpace(document.RelativePath) ||
            document.ContentBase64 is null ||
            (document.ContentBase64.Length > 0 && string.IsNullOrWhiteSpace(document.ContentBase64)) ||
            document.SizeBytes < 0)
        {
            throw new PortableLibraryValidationException(
                PortableLibraryErrorCode.InvalidArchive,
                "The durable local snapshot contains an incomplete file entry.");
        }

        var maximumEncodedLength = ((limits.MaxFileBytes + 2) / 3) * 4;
        if (document.ContentBase64.Length > maximumEncodedLength)
        {
            throw new PortableLibraryLimitException(
                $"The durable local snapshot file '{document.RelativePath}' exceeds the configured byte limit.",
                document.RelativePath);
        }

        byte[] content;
        try
        {
            content = Convert.FromBase64String(document.ContentBase64);
        }
        catch (FormatException exception)
        {
            throw new PortableLibraryValidationException(
                PortableLibraryErrorCode.InvalidArchive,
                $"The durable local snapshot contains invalid content for '{document.RelativePath}'.",
                document.RelativePath,
                exception);
        }

        if (content.LongLength != document.SizeBytes || content.LongLength > limits.MaxFileBytes)
        {
            throw new PortableLibraryLimitException(
                $"The durable local snapshot file '{document.RelativePath}' has an invalid size.",
                document.RelativePath);
        }

        return new LocalSnapshotFile(
            document.RelativePath,
            content,
            document.IsExecutable,
            document.Sha256);
    }

    private static string Hash(ReadOnlySpan<byte> content) =>
        Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();

}

/// <summary>Request persisted in the outbound queue.</summary>
public sealed record LocalOutboxRequest(
    OperationId OperationId,
    SkillId SkillId,
    RevisionId? ExpectedBaseRevisionId,
    LocalOperationKind Kind,
    PortableSkillSnapshot Snapshot,
    DateTimeOffset? Now = null);

/// <summary>A durable outbound queue row and its immutable complete snapshot.</summary>
public sealed record LocalOutboxEntry(
    OperationId OperationId,
    SkillId SkillId,
    RevisionId? ExpectedBaseRevisionId,
    LocalOperationKind Kind,
    PortableSkillSnapshot Snapshot,
    LocalOutboxState State,
    int AttemptCount,
    DateTimeOffset? NextAttemptAt,
    string? LastErrorCode,
    string? LastErrorMessage,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>Per-skill local synchronization metadata.</summary>
public sealed record LocalSkillState(
    SkillId SkillId,
    RevisionId? LocalRevisionId,
    RevisionId? AppliedRevisionId,
    RevisionId? BaseRevisionId,
    string? ConflictId,
    RevisionId? TombstoneRevisionId,
    string? Name,
    string? WorkingDirectory,
    bool IsDirty,
    DateTimeOffset UpdatedAt);

/// <summary>One idempotently recorded server operation result.</summary>
public sealed record LocalOperationResult(
    OperationId OperationId,
    string Outcome,
    string? ResponseJson,
    DateTimeOffset RecordedAt);

/// <summary>Result of recording an event and advancing the durable server cursor.</summary>
public sealed record LocalEventRecordResult(
    bool IsNew,
    long Cursor,
    long CurrentCursor);

/// <summary>
/// The local SQLite file and immutable snapshot cache locations.  A data root is
/// useful for foreground tests and lets the background service avoid ambient paths.
/// </summary>
public sealed record LocalSyncPaths
{
    public LocalSyncPaths(string dataRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        DataRoot = Path.GetFullPath(dataRoot);
    }

    public string DataRoot { get; }

    public string DatabasePath => Path.Combine(DataRoot, "state.sqlite3");

    public string SnapshotRoot => Path.Combine(DataRoot, "snapshots");

    public string JournalsRoot => Path.Combine(DataRoot, "journals");
}

public sealed record LocalSnapshotFileDocument(
    string RelativePath,
    string ContentBase64,
    bool IsExecutable,
    string Sha256,
    long SizeBytes);

public sealed record LocalSnapshotDocument(
    Guid SkillId,
    Guid RevisionId,
    string Name,
    SkillScope Scope,
    IReadOnlyList<LocalSnapshotFileDocument> Files);

internal static class LocalSyncJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.General)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };
}
