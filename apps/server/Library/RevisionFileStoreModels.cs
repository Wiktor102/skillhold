using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using SkillSync.Contracts;

namespace SkillSync.Server.Library;

/// <summary>
/// Bounds applied before a revision is staged.  The defaults are deliberately
/// conservative; a deployment may raise them when its storage policy allows it.
/// </summary>
public sealed class RevisionFileStoreOptions
{
    public long MaxTotalBytes { get; init; } = 256L * 1024 * 1024;

    public long MaxFileBytes { get; init; } = 64L * 1024 * 1024;

    public int MaxFileCount { get; init; } = 4_096;

    public int MaxPathLength { get; init; } = 512;

    public int MaxPathSegmentLength { get; init; } = 255;

    public int MaxSkillNameLength { get; init; } = 256;

    internal void Validate()
    {
        if (MaxTotalBytes <= 0 || MaxFileBytes <= 0 || MaxFileBytes > MaxTotalBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxTotalBytes), "Revision size limits are invalid.");
        }

        if (MaxFileCount <= 0 || MaxPathLength <= 0 || MaxPathSegmentLength <= 0 || MaxSkillNameLength <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxFileCount), "Revision count and path limits are invalid.");
        }
    }
}

/// <summary>Raw caller-provided content for one portable revision path.</summary>
public sealed record RevisionFileContent(
    string RelativePath,
    ReadOnlyMemory<byte> Content,
    bool IsExecutable = false,
    string? ExpectedSha256 = null);

/// <summary>
/// Complete immutable revision input.  The caller supplies every file; the store
/// does not discover, read, or execute anything outside this value.
/// </summary>
public sealed record RevisionFileStoreRequest(
    SkillId SkillId,
    RevisionId RevisionId,
    OperationId OperationId,
    string Name,
    SkillScope Scope,
    IReadOnlyList<RevisionFileContent> Files,
    IReadOnlyList<SkillFileManifestEntry>? ExpectedManifest = null,
    RevisionId? TombstoneRevisionId = null);

public enum RevisionStoreOperationState
{
    Staging,
    Staged,
    Publishing,
    Published,
    DatabaseReady,
    Acknowledged,
    Aborted,
    Corrupt,
}

public enum RevisionStoreCrashPoint
{
    AfterStagingJournal,
    AfterFileWrite,
    AfterStagePrepared,
    AfterPublicationJournal,
    AfterPublicationMove,
    AfterPublishedJournal,
    AfterDatabaseReady,
    AfterAcknowledgement,
}

/// <summary>
/// A test-only process-stop seam. Production callers should leave this null.
/// Implementations must not inspect or log file contents.
/// </summary>
public interface IRevisionStoreCrashInjector
{
    void Check(RevisionStoreCrashPoint point);
}

/// <summary>Convenient deterministic crash injector for filesystem recovery tests.</summary>
public sealed class RevisionStoreCrashInjector : IRevisionStoreCrashInjector
{
    private int remainingHits;

    public RevisionStoreCrashInjector(RevisionStoreCrashPoint point, int hitCount = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(hitCount, 0);

        Point = point;
        remainingHits = hitCount;
    }

    public RevisionStoreCrashPoint Point { get; }

    public void Check(RevisionStoreCrashPoint point)
    {
        if (point == Point && Interlocked.Decrement(ref remainingHits) == 0)
        {
            throw new RevisionStoreCrashException(point);
        }
    }
}

public sealed class RevisionStoreCrashException(RevisionStoreCrashPoint point)
    : IOException($"Injected revision-store crash at {point}.")
{
    public RevisionStoreCrashPoint Point { get; } = point;
}

public sealed class RevisionFileStoreValidationException(string message)
    : Exception(message);

public sealed class RevisionFileStoreCorruptionException(string message, Exception? innerException = null)
    : IOException(message, innerException);

public sealed class RevisionFileStoreOperationException(string message)
    : InvalidOperationException(message);

public sealed record RevisionStoreStageResult(
    OperationId OperationId,
    SkillManifest Manifest,
    RevisionStoreOperationState State,
    bool AlreadyStaged);

public sealed record RevisionStorePublicationResult(
    OperationId OperationId,
    SkillManifest Manifest,
    RevisionStoreOperationState State,
    bool AlreadyPublished);

public sealed record RevisionStoreOperation(
    OperationId OperationId,
    SkillId SkillId,
    RevisionId RevisionId,
    SkillManifest Manifest,
    RevisionStoreOperationState State,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record RevisionStoreRecoveryReport(
    IReadOnlyList<RevisionStoreOperation> Operations,
    int RecoveredOperationCount,
    int DiscardedOperationCount);

public sealed record RevisionStoreFile(
    SkillFileManifestEntry Manifest,
    byte[] Content);

public sealed record RevisionStoreRevision(
    SkillManifest Manifest,
    IReadOnlyList<RevisionStoreFile> Files);
