using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace SkillSync.Server.Library;

/// <summary>
/// Receives one callback for each stable, externally observed folder change.
/// The callback owns revision creation and must make its operation idempotent.
/// </summary>
public interface ICanonicalLibraryChangePublisher
{
    ValueTask PublishAsync(
        CanonicalLibraryExternalChange change,
        CancellationToken cancellationToken);
}

/// <summary>
/// A publisher that reports the canonical revision represented by the change.
/// </summary>
public interface ICanonicalLibraryRevisionAwareChangePublisher : ICanonicalLibraryChangePublisher
{
    ValueTask<Guid?> PublishWithRevisionAsync(
        CanonicalLibraryExternalChange change,
        CancellationToken cancellationToken);
}

/// <summary>
/// Reasons a full reconciliation was requested. File-system events are hints;
/// every reason performs a complete scan of the canonical root.
/// </summary>
public enum CanonicalLibraryReconciliationReason
{
    Startup,
    FileSystemHint,
    Periodic,
    Explicit,
    Overflow,
}

public enum CanonicalLibraryChangeKind
{
    Added,
    Changed,
    Renamed,
    Deleted,
}

public enum CanonicalLibraryWatcherState
{
    Starting,
    Healthy,
    Invalid,
    Faulted,
    Stopped,
}

public sealed record CanonicalLibraryFileSnapshot
{
    public CanonicalLibraryFileSnapshot(
        string relativePath,
        string sha256,
        long sizeBytes,
        bool isExecutable,
        byte[] content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(sha256);
        ArgumentNullException.ThrowIfNull(content);
        RelativePath = relativePath;
        Sha256 = sha256;
        SizeBytes = sizeBytes;
        IsExecutable = isExecutable;
        Content = content.ToArray();
    }

    public string RelativePath { get; }

    public string Sha256 { get; }

    public long SizeBytes { get; }

    public bool IsExecutable { get; }

    public byte[] Content { get; }
}

/// <summary>
/// A complete folder snapshot. File entries are sorted by normalized relative
/// path and the content hash covers paths, hashes, sizes and executable bits.
/// </summary>
public sealed class CanonicalLibraryFolderSnapshot
{
    private readonly CanonicalLibraryFileSnapshot[] files;

    public CanonicalLibraryFolderSnapshot(
        string relativePath,
        IReadOnlyList<CanonicalLibraryFileSnapshot> files,
        string contentHash,
        bool hasCompleteFiles = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentHash);

        RelativePath = CanonicalLibraryPath.Normalize(relativePath);
        this.files = files
            .OrderBy(static file => file.RelativePath, StringComparer.Ordinal)
            .ToArray();
        ContentHash = contentHash;
        HasCompleteFiles = hasCompleteFiles;
    }

    public string RelativePath { get; }

    public IReadOnlyList<CanonicalLibraryFileSnapshot> Files => files;

    public string ContentHash { get; }

    /// <summary>
    /// False means this is an identity-only seed used to detect a missing
    /// folder without retaining its bytes in watcher state.
    /// </summary>
    public bool HasCompleteFiles { get; }

    public bool EquivalentTo(CanonicalLibraryFolderSnapshot? other)
    {
        if (other is null || !string.Equals(ContentHash, other.ContentHash, StringComparison.Ordinal))
        {
            return false;
        }

        if (!HasCompleteFiles || !other.HasCompleteFiles)
        {
            return true;
        }

        if (files.Length != other.files.Length)
        {
            return false;
        }

        for (var index = 0; index < files.Length; index++)
        {
            var left = files[index];
            var right = other.files[index];
            if (!string.Equals(left.RelativePath, right.RelativePath, StringComparison.Ordinal) ||
                !string.Equals(left.Sha256, right.Sha256, StringComparison.Ordinal) ||
                left.SizeBytes != right.SizeBytes ||
                left.IsExecutable != right.IsExecutable)
            {
                return false;
            }
        }

        return true;
    }

    public IReadOnlyDictionary<string, CanonicalLibraryFileSnapshot> FilesByPath() =>
        files.ToDictionary(static file => file.RelativePath, StringComparer.Ordinal);

    public static CanonicalLibraryFolderSnapshot Create(
        string relativePath,
        IEnumerable<CanonicalLibraryFileSnapshot> files)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        ArgumentNullException.ThrowIfNull(files);

        var ordered = files
            .OrderBy(static file => file.RelativePath, StringComparer.Ordinal)
            .ToArray();
        var contentHash = CanonicalLibraryFingerprint.ForFolder(relativePath, ordered);
        return new CanonicalLibraryFolderSnapshot(relativePath, ordered, contentHash);
    }

    public static CanonicalLibraryFolderSnapshot ForIdentity(
        string relativePath,
        string contentHash) =>
        new(relativePath, [], contentHash, hasCompleteFiles: false);
}

public sealed record CanonicalLibraryPublishedFolderIdentity(
    string RelativePath,
    string ContentHash,
    Guid? RevisionId = null);

public sealed record CanonicalLibraryExternalChange
{
    public CanonicalLibraryExternalChange(
        Guid changeId,
        CanonicalLibraryChangeKind kind,
        string relativePath,
        string? previousRelativePath,
        CanonicalLibraryFolderSnapshot? snapshot,
        CanonicalLibraryReconciliationReason reason,
        DateTimeOffset observedAt,
        string scanFingerprint,
        Guid? expectedBaseRevisionId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        if (previousRelativePath is not null)
        {
            previousRelativePath = CanonicalLibraryPath.Normalize(previousRelativePath);
        }

        if (kind == CanonicalLibraryChangeKind.Deleted && snapshot is not null)
        {
            throw new ArgumentException("A deleted folder cannot carry a current snapshot.", nameof(snapshot));
        }

        if (kind != CanonicalLibraryChangeKind.Deleted && snapshot is null)
        {
            throw new ArgumentException("A non-deleted folder change requires a snapshot.", nameof(snapshot));
        }

        ChangeId = changeId;
        Kind = kind;
        RelativePath = CanonicalLibraryPath.Normalize(relativePath);
        PreviousRelativePath = previousRelativePath;
        Snapshot = snapshot;
        Reason = reason;
        ObservedAt = observedAt;
        ScanFingerprint = scanFingerprint;
        ExpectedBaseRevisionId = expectedBaseRevisionId;
    }

    public Guid ChangeId { get; }

    public CanonicalLibraryChangeKind Kind { get; }

    public string RelativePath { get; }

    public string? PreviousRelativePath { get; }

    public CanonicalLibraryFolderSnapshot? Snapshot { get; }

    public CanonicalLibraryReconciliationReason Reason { get; }

    public DateTimeOffset ObservedAt { get; }

    public string ScanFingerprint { get; }

    public Guid? ExpectedBaseRevisionId { get; }
}

public sealed record CanonicalLibraryExpectedWrite
{
    public CanonicalLibraryExpectedWrite(
        Guid operationId,
        string relativePath,
        CanonicalLibraryFolderSnapshot? expectedSnapshot,
        IReadOnlySet<string> touchedFilePaths,
        Guid? expectedRevisionId = null)
    {
        if (operationId == Guid.Empty)
        {
            throw new ArgumentException("An expected write requires a non-empty operation id.", nameof(operationId));
        }

        if (expectedRevisionId == Guid.Empty)
        {
            throw new ArgumentException("An expected revision id cannot be empty.", nameof(expectedRevisionId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        relativePath = CanonicalLibraryPath.Normalize(relativePath);
        ArgumentNullException.ThrowIfNull(touchedFilePaths);
        touchedFilePaths = touchedFilePaths
            .Select(CanonicalLibraryPath.Normalize)
            .ToHashSet(StringComparer.Ordinal);

        if (expectedSnapshot is not null &&
            !string.Equals(relativePath, expectedSnapshot.RelativePath, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "The expected snapshot path must match the expected write path.",
                nameof(expectedSnapshot));
        }

        OperationId = operationId;
        RelativePath = relativePath;
        ExpectedSnapshot = expectedSnapshot;
        TouchedFilePaths = touchedFilePaths;
        ExpectedRevisionId = expectedRevisionId;
    }

    public Guid OperationId { get; }

    public string RelativePath { get; }

    public CanonicalLibraryFolderSnapshot? ExpectedSnapshot { get; }

    public IReadOnlySet<string> TouchedFilePaths { get; }

    /// <summary>
    /// The canonical revision whose contents are being projected. This lets
    /// the next external filesystem change use the correct expected base.
    /// </summary>
    public Guid? ExpectedRevisionId { get; }

    public static CanonicalLibraryExpectedWrite ForSnapshot(
        Guid operationId,
        CanonicalLibraryFolderSnapshot snapshot,
        Guid? expectedRevisionId = null) =>
        new(
            operationId,
            snapshot.RelativePath,
            snapshot,
            snapshot.Files.Select(static file => file.RelativePath).ToHashSet(StringComparer.Ordinal),
            expectedRevisionId);

    public static CanonicalLibraryExpectedWrite ForDeletion(
        Guid operationId,
        string relativePath,
        IEnumerable<string> touchedFilePaths) =>
        new(operationId, relativePath, null, touchedFilePaths.ToHashSet(StringComparer.Ordinal));
}

public sealed record CanonicalLibraryScanIssue
{
    public CanonicalLibraryScanIssue(
        string code,
        string? relativePath,
        string message,
        bool IsTransient = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        if (relativePath is not null)
        {
            relativePath = CanonicalLibraryPath.Normalize(relativePath);
        }

        Code = code;
        RelativePath = relativePath;
        Message = message;
        this.IsTransient = IsTransient;
    }

    public string Code { get; }

    public string? RelativePath { get; }

    public string Message { get; }

    public bool IsTransient { get; }
}

public sealed record CanonicalLibraryWatcherStatus(
    CanonicalLibraryWatcherState State,
    DateTimeOffset At,
    DateTimeOffset? LastStableScanAt,
    DateTimeOffset? LastValidScanAt,
    DateTimeOffset? LastPublishedChangeAt,
    int PendingExpectedWriteCount,
    IReadOnlyList<CanonicalLibraryScanIssue> Issues,
    string? Message);

public sealed record CanonicalLibraryReconciliationResult(
    CanonicalLibraryReconciliationReason Reason,
    bool IsStable,
    bool IsValid,
    int PublishedChangeCount,
    int SuppressedChangeCount,
    IReadOnlyList<CanonicalLibraryScanIssue> Issues,
    DateTimeOffset ObservedAt,
    string ScanFingerprint);

public sealed class CanonicalLibraryWatcherOptions
{
    public required string RootPath { get; init; }

    public TimeSpan DebounceDelay { get; init; } = TimeSpan.FromMilliseconds(250);

    public TimeSpan StableScanDelay { get; init; } = TimeSpan.FromMilliseconds(75);

    public TimeSpan ReconciliationInterval { get; init; } = TimeSpan.FromMinutes(5);

    public int StableScanCount { get; init; } = 2;

    public int MaximumStableScanAttempts { get; init; } = 8;

    public int MissingFolderConfirmationScans { get; init; } = 2;

    public long MaximumFileBytes { get; init; } = 64L * 1024 * 1024;

    public long MaximumTotalBytes { get; init; } = 256L * 1024 * 1024;

    public int MaximumFileCount { get; init; } = 10_000;

    public bool CreateRootIfMissing { get; init; } = true;

    public Action<CanonicalLibraryWatcherStatus>? StatusChanged { get; init; }

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(RootPath) || !Path.IsPathFullyQualified(RootPath))
        {
            throw new ArgumentException("The canonical root path must be an absolute path.", nameof(RootPath));
        }

        if (DebounceDelay < TimeSpan.Zero ||
            StableScanDelay < TimeSpan.Zero ||
            ReconciliationInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(DebounceDelay), "Watcher delays are invalid.");
        }

        if (StableScanCount < 1 ||
            MaximumStableScanAttempts < StableScanCount ||
            MissingFolderConfirmationScans < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(StableScanCount), "Watcher scan counts are invalid.");
        }

        if (MaximumFileBytes < 1 || MaximumTotalBytes < MaximumFileBytes || MaximumFileCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MaximumFileBytes), "Watcher scan limits are invalid.");
        }
    }
}

/// <summary>
/// Watches a canonical root, but treats FileSystemWatcher notifications only
/// as debounce hints. Full stable scans establish all published state.
/// </summary>
public sealed class CanonicalLibraryWatcher : BackgroundService, ICanonicalLibraryWatcher
{
    private static readonly Action<ILogger, Exception?> LogWatcherFailed =
        LoggerMessage.Define(
            LogLevel.Error,
            new EventId(100, "CanonicalLibraryWatcherFailed"),
            "Canonical library watcher stopped after an unexpected error.");

    private static readonly Action<ILogger, string, Exception?> LogPublishFailed =
        LoggerMessage.Define<string>(
            LogLevel.Error,
            new EventId(101, "CanonicalLibraryPublishFailed"),
            "Canonical library publish failed for folder {RelativePath}.");

    private static readonly Action<ILogger, Exception?> LogWatcherOverflow =
        LoggerMessage.Define(
            LogLevel.Warning,
            new EventId(102, "CanonicalLibraryWatcherOverflow"),
            "Canonical library file-system watcher overflowed; forcing a full scan.");

    private static readonly Action<ILogger, Exception?> LogStatusCallbackFailed =
        LoggerMessage.Define(
            LogLevel.Warning,
            new EventId(103, "CanonicalLibraryStatusCallbackFailed"),
            "Canonical library watcher status callback failed.");

    private readonly CanonicalLibraryWatcherOptions options;
    private readonly ICanonicalLibraryChangePublisher publisher;
    private readonly TimeProvider timeProvider;
    private readonly ILogger<CanonicalLibraryWatcher> logger;
    private readonly CanonicalLibraryFolderScanner scanner;
    private readonly Channel<WatcherSignal> signals = Channel.CreateUnbounded<WatcherSignal>(
        new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
        });
    private readonly SemaphoreSlim scanGate = new(1, 1);
    private readonly object stateGate = new();
    private readonly Dictionary<string, PendingMissingFolder> pendingMissing =
        new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, ExpectedWriteState> expectedWrites = [];

    private Dictionary<string, CanonicalLibraryFolderSnapshot> publishedFolders =
        new(StringComparer.Ordinal);
    private Dictionary<string, Guid> publishedRevisionIds = new(StringComparer.Ordinal);
    private long projectionAppliedSequence;
    private FileSystemWatcher? fileSystemWatcher;
    private DateTimeOffset? lastStableScanAt;
    private DateTimeOffset? lastValidScanAt;
    private DateTimeOffset? lastPublishedChangeAt;
    private CanonicalLibraryWatcherState state = CanonicalLibraryWatcherState.Starting;
    private bool disposed;

    public CanonicalLibraryWatcher(
        CanonicalLibraryWatcherOptions options,
        ICanonicalLibraryChangePublisher publisher,
        TimeProvider? timeProvider = null,
        ILogger<CanonicalLibraryWatcher>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(publisher);
        options.Validate();

        this.options = options;
        this.publisher = publisher;
        this.timeProvider = timeProvider ?? TimeProvider.System;
        this.logger = logger ?? NullLogger<CanonicalLibraryWatcher>.Instance;
        scanner = new CanonicalLibraryFolderScanner(
            Path.GetFullPath(options.RootPath),
            options);
    }

    public void RegisterExpectedWrite(CanonicalLibraryExpectedWrite expectedWrite)
    {
        ArgumentNullException.ThrowIfNull(expectedWrite);
        ThrowIfDisposed();

        lock (stateGate)
        {
            expectedWrites[expectedWrite.OperationId] = new(expectedWrite);
        }
    }

    /// <summary>
    /// Marks an operation complete and records whether its projection and
    /// identity update succeeded. The watcher still suppresses a scan only
    /// when its exact expected snapshot is observed; a competing edit is not
    /// hidden by a timeout or a blanket ignore window.
    /// </summary>
    public bool CompleteExpectedWrite(Guid operationId, bool projectionApplied = false)
    {
        if (operationId == Guid.Empty)
        {
            return false;
        }

        lock (stateGate)
        {
            if (!expectedWrites.TryGetValue(operationId, out var operation))
            {
                return false;
            }

            operation.IsComplete = true;
            if (projectionApplied && !operation.ProjectionApplied)
            {
                operation.ProjectionApplied = true;
                operation.ProjectionAppliedSequence = ++projectionAppliedSequence;
            }
        }

        signals.Writer.TryWrite(new(WatcherSignalKind.ExpectedWriteCompleted, null, null));
        return true;
    }

    /// <summary>
    /// Seeds the watcher with the last server-published state. If this is not
    /// called, the first valid scan treats existing folders as external adds,
    /// which is useful for an explicitly approved initial import.
    /// </summary>
    public void SeedPublishedState(IEnumerable<CanonicalLibraryFolderSnapshot> snapshots)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        var next = new Dictionary<string, CanonicalLibraryFolderSnapshot>(StringComparer.Ordinal);
        foreach (var snapshot in snapshots)
        {
            ArgumentNullException.ThrowIfNull(snapshot);
            if (!next.TryAdd(snapshot.RelativePath, snapshot))
            {
                throw new ArgumentException(
                    $"Duplicate published folder '{snapshot.RelativePath}'.",
                    nameof(snapshots));
            }
        }

        lock (stateGate)
        {
            publishedFolders = next;
            publishedRevisionIds.Clear();
            pendingMissing.Clear();
        }
    }

    /// <summary>
    /// Seeds only the durable identity/hash state. This is useful on restart
    /// when the library database knows a folder existed but its bytes are not
    /// loaded merely to initialize a watcher. A missing seeded path produces a
    /// deletion candidate; an unchanged hash is treated as already published.
    /// </summary>
    public void SeedPublishedIdentities(IEnumerable<CanonicalLibraryPublishedFolderIdentity> identities)
    {
        ArgumentNullException.ThrowIfNull(identities);
        var next = new Dictionary<string, CanonicalLibraryFolderSnapshot>(StringComparer.Ordinal);
        var revisionIds = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var identity in identities)
        {
            ArgumentNullException.ThrowIfNull(identity);
            if (identity.RevisionId == Guid.Empty)
            {
                throw new ArgumentException(
                    $"Published folder '{identity.RelativePath}' has an empty revision id.",
                    nameof(identities));
            }

            var snapshot = CanonicalLibraryFolderSnapshot.ForIdentity(
                identity.RelativePath,
                identity.ContentHash);
            if (!next.TryAdd(snapshot.RelativePath, snapshot))
            {
                throw new ArgumentException(
                    $"Duplicate published folder '{snapshot.RelativePath}'.",
                    nameof(identities));
            }

            if (identity.RevisionId is { } revisionId)
            {
                revisionIds.Add(snapshot.RelativePath, revisionId);
            }
        }

        lock (stateGate)
        {
            publishedFolders = next;
            publishedRevisionIds = revisionIds;
            pendingMissing.Clear();
        }
    }

    public Task<CanonicalLibraryReconciliationResult> ReconcileNowAsync(
        CanonicalLibraryReconciliationReason reason = CanonicalLibraryReconciliationReason.Explicit,
        CancellationToken cancellationToken = default) =>
        ReconcileAsync(reason, [], cancellationToken);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        PublishStatus(CanonicalLibraryWatcherState.Starting, [], "Starting canonical library reconciliation.");

        try
        {
            EnsureRoot();
            AttachFileSystemWatcher();
            await ReconcileAsync(
                    CanonicalLibraryReconciliationReason.Startup,
                    [],
                    stoppingToken)
                .ConfigureAwait(false);

            using var timer = new PeriodicTimer(options.ReconciliationInterval, timeProvider);
            var signalTask = signals.Reader.WaitToReadAsync(stoppingToken).AsTask();
            var tickTask = timer.WaitForNextTickAsync(stoppingToken).AsTask();

            while (!stoppingToken.IsCancellationRequested)
            {
                var completed = await Task.WhenAny(signalTask, tickTask).ConfigureAwait(false);
                if (completed == signalTask)
                {
                    if (!await signalTask.ConfigureAwait(false))
                    {
                        break;
                    }

                    var hints = DrainSignals();
                    if (options.DebounceDelay > TimeSpan.Zero)
                    {
                        await Task.Delay(options.DebounceDelay, timeProvider, stoppingToken)
                            .ConfigureAwait(false);
                        hints.AddRange(DrainSignals());
                    }

                    var reason = hints.Any(static hint => hint.Kind == WatcherSignalKind.Overflow)
                        ? CanonicalLibraryReconciliationReason.Overflow
                        : CanonicalLibraryReconciliationReason.FileSystemHint;
                    await ReconcileAsync(reason, hints, stoppingToken).ConfigureAwait(false);
                    signalTask = signals.Reader.WaitToReadAsync(stoppingToken).AsTask();
                }
                else
                {
                    if (!await tickTask.ConfigureAwait(false))
                    {
                        break;
                    }

                    await ReconcileAsync(
                            CanonicalLibraryReconciliationReason.Periodic,
                            [],
                            stoppingToken)
                        .ConfigureAwait(false);
                    tickTask = timer.WaitForNextTickAsync(stoppingToken).AsTask();
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            LogWatcherFailed(logger, exception);
            PublishStatus(
                CanonicalLibraryWatcherState.Faulted,
                [new("watcher_failed", null, "The canonical library watcher stopped unexpectedly.")],
                "Restart the server after correcting the canonical root or filesystem error.");
        }
        finally
        {
            PublishStatus(CanonicalLibraryWatcherState.Stopped, [], "Canonical library watcher stopped.");
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        signals.Writer.TryComplete();
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    public override void Dispose()
    {
        if (!disposed)
        {
            disposed = true;
            fileSystemWatcher?.Dispose();
            signals.Writer.TryComplete();
            scanGate.Dispose();
        }

        base.Dispose();
    }

    private async Task<CanonicalLibraryReconciliationResult> ReconcileAsync(
        CanonicalLibraryReconciliationReason reason,
        IReadOnlyList<WatcherSignal> hints,
        CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        await scanGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var stable = await ScanUntilStableAsync(cancellationToken).ConfigureAwait(false);
            var observedAt = timeProvider.GetUtcNow();
            lock (stateGate)
            {
                lastStableScanAt = observedAt;
            }

            if (!stable.IsStable)
            {
                var issue = new CanonicalLibraryScanIssue(
                    "scan_not_stable",
                    null,
                    "The canonical directory changed while it was being scanned; no revision was published.",
                    IsTransient: true);
                var issues = stable.Issues.Append(issue).ToArray();
                PublishStatus(
                    CanonicalLibraryWatcherState.Invalid,
                    issues,
                    "Wait for the editor or copy operation to finish, then reconciliation will retry.");
                return new(reason, false, false, 0, 0, issues, observedAt, stable.Fingerprint);
            }

            if (stable.Issues.Count > 0)
            {
                PublishStatus(
                    CanonicalLibraryWatcherState.Invalid,
                    stable.Issues,
                    "Fix the listed canonical folder entries; the last published revisions were left unchanged.");
            }
            else
            {
                lock (stateGate)
                {
                    lastValidScanAt = observedAt;
                }

                PublishStatus(CanonicalLibraryWatcherState.Healthy, [], null);
            }

            if (stable.Issues.Count > 0)
            {
                // A scan with any invalid entry is not a complete manifest.
                // Do not let a missing/partial folder become a tombstone or
                // publish unrelated changes from the same incomplete view.
                return new(
                    reason,
                    true,
                    false,
                    0,
                    0,
                    stable.Issues,
                    observedAt,
                    stable.Fingerprint);
            }

            var plan = PlanChanges(stable, reason, observedAt, hints);
            var publishedCount = 0;
            var suppressedCount = plan.SuppressedCount;

            foreach (var change in plan.Changes)
            {
                try
                {
                    Guid? publishedRevisionId;
                    if (publisher is ICanonicalLibraryRevisionAwareChangePublisher revisionAwarePublisher)
                    {
                        publishedRevisionId = await revisionAwarePublisher
                            .PublishWithRevisionAsync(change, cancellationToken)
                            .ConfigureAwait(false);
                    }
                    else
                    {
                        await publisher.PublishAsync(change, cancellationToken).ConfigureAwait(false);
                        publishedRevisionId = null;
                    }

                    CommitPublishedChange(change, publishedRevisionId);
                    publishedCount++;
                    lock (stateGate)
                    {
                        lastPublishedChangeAt = observedAt;
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    LogPublishFailed(logger, change.RelativePath, exception);
                    PublishStatus(
                        CanonicalLibraryWatcherState.Faulted,
                        [new(
                            "publish_failed",
                            change.RelativePath,
                            "The external folder change could not be published; it will be retried.")],
                        "Inspect the library service error and retry reconciliation.");
                }
            }

            return new(
                reason,
                true,
                stable.Issues.Count == 0,
                publishedCount,
                suppressedCount,
                stable.Issues,
                observedAt,
                stable.Fingerprint);
        }
        finally
        {
            scanGate.Release();
        }
    }

    private async Task<StableScan> ScanUntilStableAsync(CancellationToken cancellationToken)
    {
        var previous = await scanner.ScanAsync(cancellationToken).ConfigureAwait(false);
        var equalCount = 1;

        if (equalCount >= options.StableScanCount)
        {
            return new(true, previous.Folders, previous.BlockedFolderPaths, previous.Issues, previous.Fingerprint);
        }

        for (var attempt = 1; attempt < options.MaximumStableScanAttempts; attempt++)
        {
            if (equalCount >= options.StableScanCount)
            {
                return new(true, previous.Folders, previous.BlockedFolderPaths, previous.Issues, previous.Fingerprint);
            }

            if (options.StableScanDelay > TimeSpan.Zero)
            {
                await Task.Delay(options.StableScanDelay, timeProvider, cancellationToken)
                    .ConfigureAwait(false);
            }

            var current = await scanner.ScanAsync(cancellationToken).ConfigureAwait(false);
            if (string.Equals(previous.Fingerprint, current.Fingerprint, StringComparison.Ordinal))
            {
                equalCount++;
            }
            else
            {
                equalCount = 1;
            }

            previous = current;
        }

        return new(false, previous.Folders, previous.BlockedFolderPaths, previous.Issues, previous.Fingerprint);
    }

    private ReconciliationPlan PlanChanges(
        StableScan stable,
        CanonicalLibraryReconciliationReason reason,
        DateTimeOffset observedAt,
        IReadOnlyList<WatcherSignal> hints)
    {
        var changes = new List<CanonicalLibraryExternalChange>();
        var suppressed = 0;
        var currentFolders = stable.Folders;
        var renameHints = hints
            .Where(static hint => hint.Kind == WatcherSignalKind.Renamed)
            .Select(hint => ToFolderRenameHint(hint, scanner.RootPath))
            .Where(static hint => hint is not null)
            .Select(static hint => hint!)
            .ToArray();

        lock (stateGate)
        {
            // Expected final snapshots are consumed only when the exact hash
            // state is present. Intermediate states remain un-published while
            // the operation is incomplete, but a competing path is never
            // hidden after CompleteExpectedWrite is called.
            foreach (var operation in expectedWrites.Values.ToArray())
            {
                if (!expectedWrites.ContainsKey(operation.ExpectedWrite.OperationId))
                {
                    continue;
                }

                if (stable.BlockedFolderPaths.Contains(operation.ExpectedWrite.RelativePath))
                {
                    continue;
                }

                currentFolders.TryGetValue(operation.ExpectedWrite.RelativePath, out var current);
                if (EquivalentExpected(current, operation.ExpectedWrite.ExpectedSnapshot) &&
                    (operation.ExpectedWrite.ExpectedRevisionId is null ||
                     operation.ProjectionApplied && IsLatestAppliedProjection(operation)))
                {
                    ApplyExpectedSnapshot(
                        operation.ExpectedWrite.RelativePath,
                        current,
                        operation.ExpectedWrite.ExpectedRevisionId);
                    if (operation.ExpectedWrite.ExpectedRevisionId is null)
                    {
                        expectedWrites.Remove(operation.ExpectedWrite.OperationId);
                    }
                    else
                    {
                        RemoveCompletedExpectedWrites(operation.ExpectedWrite.RelativePath);
                    }

                    pendingMissing.Remove(operation.ExpectedWrite.RelativePath);
                    suppressed++;
                    continue;
                }

                if (EquivalentExpected(current, operation.ExpectedWrite.ExpectedSnapshot) &&
                    operation.ProjectionApplied)
                {
                    // A matching older projection must not hide a folder that
                    // has since been projected at a newer canonical revision.
                    expectedWrites.Remove(operation.ExpectedWrite.OperationId);
                }

                if (!operation.IsComplete &&
                    IsOnlyTouchedByExpectedWrite(
                        operation.ExpectedWrite,
                        publishedFolders.GetValueOrDefault(operation.ExpectedWrite.RelativePath),
                        current))
                {
                    suppressed++;
                }
                else if (!operation.IsComplete)
                {
                    // A path outside the operation's declared write set
                    // changed. Keep the competing state visible to the
                    // mutation service and stop treating this operation as an
                    // in-flight self-write.
                    operation.IsComplete = true;
                }
            }

            var blocked = stable.BlockedFolderPaths;
            var rootScanBlocked = stable.Issues.Any(static issue => issue.RelativePath is null);
            var baselinePaths = publishedFolders.Keys.ToArray();
            var missing = baselinePaths
                .Where(path =>
                    !currentFolders.ContainsKey(path) &&
                    !rootScanBlocked &&
                    !blocked.Contains(path))
                .OrderBy(static path => path, StringComparer.Ordinal)
                .ToArray();
            var added = currentFolders.Keys
                .Where(path => !publishedFolders.ContainsKey(path) && !rootScanBlocked)
                .OrderBy(static path => path, StringComparer.Ordinal)
                .ToArray();

            var pendingCandidates = new Dictionary<string, PendingMissingFolder>(StringComparer.Ordinal);
            foreach (var path in missing)
            {
                if (pendingMissing.TryGetValue(path, out var existing))
                {
                    existing.ObservedMissingScans++;
                    pendingCandidates[path] = existing;
                }
                else
                {
                    var candidate = new PendingMissingFolder(publishedFolders[path]);
                    pendingCandidates[path] = candidate;
                }
            }

            foreach (var path in publishedFolders.Keys.Except(missing, StringComparer.Ordinal).ToArray())
            {
                pendingMissing.Remove(path);
            }

            pendingMissing.Clear();
            foreach (var pair in pendingCandidates)
            {
                pendingMissing[pair.Key] = pair.Value;
            }

            var pairedOldPaths = new HashSet<string>(StringComparer.Ordinal);
            var pairedNewPaths = new HashSet<string>(StringComparer.Ordinal);
            foreach (var addedPath in added)
            {
                var oldPath = FindRenameSource(
                    addedPath,
                    currentFolders[addedPath],
                    pendingCandidates,
                    renameHints,
                    pairedOldPaths);
                if (oldPath is null)
                {
                    continue;
                }

                pairedOldPaths.Add(oldPath);
                pairedNewPaths.Add(addedPath);
                changes.Add(CreateChange(
                    CanonicalLibraryChangeKind.Renamed,
                    addedPath,
                    oldPath,
                    currentFolders[addedPath],
                    reason,
                    observedAt,
                    stable.Fingerprint,
                    PublishedRevisionId(oldPath)));
            }

            foreach (var path in added.Where(path => !pairedNewPaths.Contains(path)))
            {
                if (IsHeldByExpectedWrite(path, currentFolders[path]))
                {
                    suppressed++;
                    continue;
                }

                changes.Add(CreateChange(
                    CanonicalLibraryChangeKind.Added,
                    path,
                    null,
                    currentFolders[path],
                    reason,
                    observedAt,
                    stable.Fingerprint,
                    ExpectedBaseRevisionForCompetingProjection(path)));
            }

            foreach (var path in publishedFolders.Keys.Intersect(currentFolders.Keys, StringComparer.Ordinal))
            {
                var projectionRevisionId = ExpectedBaseRevisionForCompetingProjection(path);
                var hasUnobservedProjection = projectionRevisionId is { } projectedRevisionId &&
                    (!publishedRevisionIds.TryGetValue(path, out var publishedRevisionId) ||
                     publishedRevisionId != projectedRevisionId);
                if (publishedFolders[path].EquivalentTo(currentFolders[path]) && !hasUnobservedProjection)
                {
                    continue;
                }

                if (stable.BlockedFolderPaths.Contains(path) || IsHeldByExpectedWrite(path, currentFolders[path]))
                {
                    suppressed++;
                    continue;
                }

                changes.Add(CreateChange(
                    CanonicalLibraryChangeKind.Changed,
                    path,
                    null,
                    currentFolders[path],
                    reason,
                    observedAt,
                    stable.Fingerprint,
                    projectionRevisionId ?? PublishedRevisionId(path)));
            }

            foreach (var path in missing.Where(path => !pairedOldPaths.Contains(path)))
            {
                var candidate = pendingCandidates[path];
                if (candidate.ObservedMissingScans < options.MissingFolderConfirmationScans)
                {
                    suppressed++;
                    continue;
                }

                if (IsHeldByExpectedWrite(path, null))
                {
                    suppressed++;
                    continue;
                }

                changes.Add(CreateChange(
                    CanonicalLibraryChangeKind.Deleted,
                    path,
                    null,
                    null,
                    reason,
                    observedAt,
                    stable.Fingerprint,
                    PublishedRevisionId(path)));
            }
        }

        return new(changes, suppressed);
    }

    private void CommitPublishedChange(
        CanonicalLibraryExternalChange change,
        Guid? publishedRevisionId)
    {
        lock (stateGate)
        {
            if (change.Kind == CanonicalLibraryChangeKind.Deleted)
            {
                publishedFolders.Remove(change.RelativePath);
                publishedRevisionIds.Remove(change.RelativePath);
                pendingMissing.Remove(change.RelativePath);
                RemoveCompletedExpectedWrites(change.RelativePath);
                return;
            }

            if (change.Snapshot is null)
            {
                return;
            }

            if (change.PreviousRelativePath is not null &&
                !string.Equals(change.PreviousRelativePath, change.RelativePath, StringComparison.Ordinal))
            {
                publishedFolders.Remove(change.PreviousRelativePath);
                publishedRevisionIds.Remove(change.PreviousRelativePath);
                pendingMissing.Remove(change.PreviousRelativePath);
                RemoveCompletedExpectedWrites(change.PreviousRelativePath);
            }

            publishedFolders[change.RelativePath] = change.Snapshot;
            if (publishedRevisionId is { } revisionId)
            {
                publishedRevisionIds[change.RelativePath] = revisionId;
            }
            else
            {
                publishedRevisionIds.Remove(change.RelativePath);
            }

            pendingMissing.Remove(change.RelativePath);
            RemoveCompletedExpectedWrites(change.RelativePath);
        }
    }

    private void RemoveCompletedExpectedWrites(string relativePath)
    {
        foreach (var operation in expectedWrites.Values
                     .Where(operation => operation.IsComplete &&
                                         string.Equals(
                                             operation.ExpectedWrite.RelativePath,
                                             relativePath,
                                             StringComparison.Ordinal))
                     .ToArray())
        {
            expectedWrites.Remove(operation.ExpectedWrite.OperationId);
        }
    }

    private void ApplyExpectedSnapshot(
        string relativePath,
        CanonicalLibraryFolderSnapshot? snapshot,
        Guid? expectedRevisionId)
    {
        if (snapshot is null)
        {
            publishedFolders.Remove(relativePath);
            publishedRevisionIds.Remove(relativePath);
        }
        else
        {
            publishedFolders[relativePath] = snapshot;
            if (expectedRevisionId is { } revisionId)
            {
                publishedRevisionIds[relativePath] = revisionId;
            }
            else
            {
                publishedRevisionIds.Remove(relativePath);
            }
        }
    }

    private bool IsHeldByExpectedWrite(string relativePath, CanonicalLibraryFolderSnapshot? current)
    {
        foreach (var operation in expectedWrites.Values)
        {
            if (!string.Equals(operation.ExpectedWrite.RelativePath, relativePath, StringComparison.Ordinal) ||
                operation.IsComplete ||
                EquivalentExpected(current, operation.ExpectedWrite.ExpectedSnapshot))
            {
                continue;
            }

            if (IsOnlyTouchedByExpectedWrite(
                    operation.ExpectedWrite,
                    publishedFolders.GetValueOrDefault(relativePath),
                    current))
            {
                return true;
            }
        }

        return false;
    }

    private static bool EquivalentExpected(
        CanonicalLibraryFolderSnapshot? actual,
        CanonicalLibraryFolderSnapshot? expected) =>
        actual is null
            ? expected is null
            : expected is not null && actual.EquivalentTo(expected);

    private static bool IsOnlyTouchedByExpectedWrite(
        CanonicalLibraryExpectedWrite expected,
        CanonicalLibraryFolderSnapshot? baseline,
        CanonicalLibraryFolderSnapshot? current)
    {
        var baselineFiles = baseline?.FilesByPath() ?? new Dictionary<string, CanonicalLibraryFileSnapshot>(StringComparer.Ordinal);
        var currentFiles = current?.FilesByPath() ?? new Dictionary<string, CanonicalLibraryFileSnapshot>(StringComparer.Ordinal);
        var changedPaths = baselineFiles.Keys
            .Union(currentFiles.Keys, StringComparer.Ordinal)
            .Where(path =>
            {
                if (!baselineFiles.TryGetValue(path, out var before) ||
                    !currentFiles.TryGetValue(path, out var after))
                {
                    return true;
                }

                return !FileEquivalent(before, after);
            });

        return changedPaths.All(expected.TouchedFilePaths.Contains) &&
            (current is not null || expected.TouchedFilePaths.Count > 0);
    }

    private static bool FileEquivalent(
        CanonicalLibraryFileSnapshot left,
        CanonicalLibraryFileSnapshot right) =>
        string.Equals(left.RelativePath, right.RelativePath, StringComparison.Ordinal) &&
        string.Equals(left.Sha256, right.Sha256, StringComparison.Ordinal) &&
        left.SizeBytes == right.SizeBytes &&
        left.IsExecutable == right.IsExecutable;

    private static CanonicalLibraryExternalChange CreateChange(
        CanonicalLibraryChangeKind kind,
        string relativePath,
        string? previousRelativePath,
        CanonicalLibraryFolderSnapshot? snapshot,
        CanonicalLibraryReconciliationReason reason,
        DateTimeOffset observedAt,
        string scanFingerprint,
        Guid? expectedBaseRevisionId)
    {
        return new(
            CanonicalLibraryFingerprint.ForExternalChange(
                expectedBaseRevisionId,
                kind,
                previousRelativePath,
                relativePath,
                snapshot?.ContentHash),
            kind,
            relativePath,
            previousRelativePath,
            snapshot,
            reason,
            observedAt,
            scanFingerprint,
            expectedBaseRevisionId);
    }

    private Guid? PublishedRevisionId(string relativePath) =>
        publishedRevisionIds.TryGetValue(relativePath, out var revisionId)
            ? revisionId
            : null;

    private Guid? ExpectedBaseRevisionForCompetingProjection(string relativePath)
    {
        var completedProjections = expectedWrites.Values
            .Where(operation => operation.IsComplete &&
                                operation.ProjectionApplied &&
                                operation.ExpectedWrite.ExpectedSnapshot is not null &&
                                operation.ExpectedWrite.ExpectedRevisionId is not null &&
                                string.Equals(
                                    operation.ExpectedWrite.RelativePath,
                                    relativePath,
                                    StringComparison.Ordinal))
            .ToArray();
        if (completedProjections.Length == 0)
        {
            return null;
        }

        var latestSequence = completedProjections.Max(static operation => operation.ProjectionAppliedSequence);
        var latestProjections = completedProjections
            .Where(operation => operation.ProjectionAppliedSequence == latestSequence)
            .Select(static operation => operation.ExpectedWrite.ExpectedRevisionId)
            .Distinct()
            .ToArray();
        return latestProjections.Length == 1 ? latestProjections[0] : null;
    }

    private bool IsLatestAppliedProjection(ExpectedWriteState candidate)
    {
        var completedProjections = expectedWrites.Values
            .Where(operation => operation.IsComplete &&
                                operation.ProjectionApplied &&
                                operation.ExpectedWrite.ExpectedSnapshot is not null &&
                                operation.ExpectedWrite.ExpectedRevisionId is not null &&
                                string.Equals(
                                    operation.ExpectedWrite.RelativePath,
                                    candidate.ExpectedWrite.RelativePath,
                                    StringComparison.Ordinal))
            .ToArray();
        if (completedProjections.Length == 0)
        {
            return false;
        }

        var latestSequence = completedProjections.Max(static operation => operation.ProjectionAppliedSequence);
        var latestProjections = completedProjections
            .Where(operation => operation.ProjectionAppliedSequence == latestSequence)
            .ToArray();
        return latestProjections.Length == 1 &&
            latestProjections[0].ExpectedWrite.OperationId == candidate.ExpectedWrite.OperationId;
    }

    private static string? FindRenameSource(
        string addedPath,
        CanonicalLibraryFolderSnapshot addedSnapshot,
        IReadOnlyDictionary<string, PendingMissingFolder> candidates,
        IReadOnlyList<FolderRenameHint> hints,
        HashSet<string> alreadyPaired)
    {
        var hinted = hints.FirstOrDefault(hint =>
            string.Equals(hint.NewPath, addedPath, StringComparison.Ordinal) &&
            candidates.ContainsKey(hint.OldPath) &&
            !alreadyPaired.Contains(hint.OldPath));
        if (hinted is not null)
        {
            return hinted.OldPath;
        }

        var sameContent = candidates
            .Where(pair =>
                !alreadyPaired.Contains(pair.Key) &&
                pair.Value.Snapshot.EquivalentTo(addedSnapshot))
            .Select(static pair => pair.Key)
            .OrderBy(static path => path, StringComparer.Ordinal)
            .FirstOrDefault();
        if (sameContent is not null)
        {
            return sameContent;
        }

        // If exactly one folder disappeared and exactly one appeared during
        // the same debounce/reconciliation window, preserve identity even
        // when the editor also rewrote a file during its rename cycle. The
        // deletion grace above prevents this from becoming a permanent
        // tombstone before the destination can be observed.
        return candidates.Count == 1 && addedPath.Length > 0
            ? candidates.Keys.FirstOrDefault(path => !alreadyPaired.Contains(path))
            : null;
    }

    private static FolderRenameHint? ToFolderRenameHint(WatcherSignal signal, string rootPath)
    {
        if (signal.Path is null || signal.OldPath is null)
        {
            return null;
        }

        var newPath = CanonicalLibraryPath.TopLevelFromAbsolute(rootPath, signal.Path);
        var oldPath = CanonicalLibraryPath.TopLevelFromAbsolute(rootPath, signal.OldPath);
        return string.IsNullOrWhiteSpace(newPath) || string.IsNullOrWhiteSpace(oldPath)
            ? null
            : new(oldPath, newPath);
    }

    private void EnsureRoot()
    {
        var root = scanner.RootPath;
        if (Directory.Exists(root))
        {
            return;
        }

        if (!options.CreateRootIfMissing)
        {
            throw new DirectoryNotFoundException($"Canonical library root '{root}' does not exist.");
        }

        Directory.CreateDirectory(root);
    }

    private void AttachFileSystemWatcher()
    {
        fileSystemWatcher = new FileSystemWatcher(scanner.RootPath)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName |
                           NotifyFilters.DirectoryName |
                           NotifyFilters.LastWrite |
                           NotifyFilters.Size |
                           NotifyFilters.CreationTime,
            Filter = "*",
            InternalBufferSize = 64 * 1024,
            EnableRaisingEvents = false,
        };
        fileSystemWatcher.Created += OnCreated;
        fileSystemWatcher.Changed += OnChanged;
        fileSystemWatcher.Deleted += OnDeleted;
        fileSystemWatcher.Renamed += OnRenamed;
        fileSystemWatcher.Error += OnError;
        fileSystemWatcher.EnableRaisingEvents = true;
    }

    private void OnCreated(object sender, FileSystemEventArgs eventArgs) =>
        QueueSignal(new(WatcherSignalKind.Changed, eventArgs.FullPath, null));

    private void OnChanged(object sender, FileSystemEventArgs eventArgs) =>
        QueueSignal(new(WatcherSignalKind.Changed, eventArgs.FullPath, null));

    private void OnDeleted(object sender, FileSystemEventArgs eventArgs) =>
        QueueSignal(new(WatcherSignalKind.Changed, eventArgs.FullPath, null));

    private void OnRenamed(object sender, RenamedEventArgs eventArgs) =>
        QueueSignal(new(WatcherSignalKind.Renamed, eventArgs.FullPath, eventArgs.OldFullPath));

    private void OnError(object sender, ErrorEventArgs eventArgs)
    {
        LogWatcherOverflow(logger, eventArgs.GetException());
        QueueSignal(new(WatcherSignalKind.Overflow, null, null));
    }

    private void QueueSignal(WatcherSignal signal) => signals.Writer.TryWrite(signal);

    private List<WatcherSignal> DrainSignals()
    {
        var drained = new List<WatcherSignal>();
        while (signals.Reader.TryRead(out var signal))
        {
            drained.Add(signal);
        }

        return drained;
    }

    private void PublishStatus(
        CanonicalLibraryWatcherState nextState,
        IReadOnlyList<CanonicalLibraryScanIssue> issues,
        string? message)
    {
        CanonicalLibraryWatcherStatus status;
        lock (stateGate)
        {
            state = nextState;
            status = new(
                state,
                timeProvider.GetUtcNow(),
                lastStableScanAt,
                lastValidScanAt,
                lastPublishedChangeAt,
                expectedWrites.Count,
                issues.ToArray(),
                message);
        }

        try
        {
            options.StatusChanged?.Invoke(status);
        }
        catch (Exception exception)
        {
            LogStatusCallbackFailed(logger, exception);
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
    }

    private sealed class ExpectedWriteState(CanonicalLibraryExpectedWrite expectedWrite)
    {
        public CanonicalLibraryExpectedWrite ExpectedWrite { get; } = expectedWrite;

        public bool IsComplete { get; set; }

        public bool ProjectionApplied { get; set; }

        public long ProjectionAppliedSequence { get; set; }
    }

    private sealed class PendingMissingFolder(CanonicalLibraryFolderSnapshot snapshot)
    {
        public CanonicalLibraryFolderSnapshot Snapshot { get; } = snapshot;

        public int ObservedMissingScans { get; set; } = 1;
    }

    private sealed record StableScan(
        bool IsStable,
        IReadOnlyDictionary<string, CanonicalLibraryFolderSnapshot> Folders,
        IReadOnlySet<string> BlockedFolderPaths,
        IReadOnlyList<CanonicalLibraryScanIssue> Issues,
        string Fingerprint);

    private sealed record ReconciliationPlan(
        IReadOnlyList<CanonicalLibraryExternalChange> Changes,
        int SuppressedCount);

    private sealed record FolderRenameHint(string OldPath, string NewPath);

    private sealed record WatcherSignal(WatcherSignalKind Kind, string? Path, string? OldPath);

    private enum WatcherSignalKind
    {
        Changed,
        Renamed,
        Overflow,
        ExpectedWriteCompleted,
    }
}

public interface ICanonicalLibraryWatcher
{
    void RegisterExpectedWrite(CanonicalLibraryExpectedWrite expectedWrite);

    bool CompleteExpectedWrite(Guid operationId, bool projectionApplied = false);

    void SeedPublishedState(IEnumerable<CanonicalLibraryFolderSnapshot> snapshots);

    void SeedPublishedIdentities(IEnumerable<CanonicalLibraryPublishedFolderIdentity> identities);

    Task<CanonicalLibraryReconciliationResult> ReconcileNowAsync(
        CanonicalLibraryReconciliationReason reason = CanonicalLibraryReconciliationReason.Explicit,
        CancellationToken cancellationToken = default);
}

internal static class CanonicalLibraryFingerprint
{
    public static Guid ForExternalChange(
        Guid? expectedBaseRevisionId,
        CanonicalLibraryChangeKind kind,
        string? previousRelativePath,
        string relativePath,
        string? contentHash)
    {
        var idMaterial = string.Join(
            "|",
            expectedBaseRevisionId?.ToString("D") ?? "<none>",
            kind,
            previousRelativePath ?? string.Empty,
            relativePath,
            contentHash ?? "<deleted>");
        return ForId(idMaterial);
    }

    public static string ForFolder(
        string relativePath,
        IEnumerable<CanonicalLibraryFileSnapshot> files)
    {
        var builder = new StringBuilder();
        builder.Append(CanonicalLibraryPath.Normalize(relativePath)).Append('\n');
        foreach (var file in files.OrderBy(static file => file.RelativePath, StringComparer.Ordinal))
        {
            builder.Append(file.RelativePath).Append('\0')
                .Append(file.Sha256).Append('\0')
                .Append(file.SizeBytes).Append('\0')
                .Append(file.IsExecutable ? '1' : '0').Append('\n');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()))).ToLowerInvariant();
    }

    public static string ForScan(
        IEnumerable<CanonicalLibraryFolderSnapshot> folders,
        IEnumerable<CanonicalLibraryScanIssue> issues)
    {
        var builder = new StringBuilder();
        foreach (var folder in folders.OrderBy(static folder => folder.RelativePath, StringComparer.Ordinal))
        {
            builder.Append("folder\0").Append(folder.RelativePath).Append('\0').Append(folder.ContentHash).Append('\n');
        }

        foreach (var issue in issues
                     .OrderBy(static issue => issue.RelativePath, StringComparer.Ordinal)
                     .ThenBy(static issue => issue.Code, StringComparer.Ordinal))
        {
            builder.Append("issue\0").Append(issue.Code).Append('\0')
                .Append(issue.RelativePath).Append('\n');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()))).ToLowerInvariant();
    }

    public static Guid ForId(string value)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes[..16]);
    }
}

internal static class CanonicalLibraryPath
{
    public static string Normalize(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var normalized = path.Replace('\\', '/');
        if (normalized.Length == 0 ||
            normalized[0] == '/' ||
            normalized[^1] == '/' ||
            Path.IsPathRooted(normalized) ||
            (normalized.Length >= 2 && normalized[1] == ':'))
        {
            throw new ArgumentException("A canonical relative path is required.", nameof(path));
        }

        return normalized;
    }

    public static string TopLevel(string path)
    {
        var normalized = path.Replace('\\', '/').Trim('/');
        var separator = normalized.IndexOf('/');
        return separator < 0 ? normalized : normalized[..separator];
    }

    public static string TopLevelFromAbsolute(string rootPath, string absolutePath)
    {
        try
        {
            var relative = Path.GetRelativePath(rootPath, absolutePath);
            if (relative is "." || relative.StartsWith("..", StringComparison.Ordinal))
            {
                return string.Empty;
            }

            return TopLevel(relative);
        }
        catch (ArgumentException)
        {
            return string.Empty;
        }
    }
}
