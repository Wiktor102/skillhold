using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Skillhold.Contracts;

namespace Skillhold.Server.Library;

/// <summary>
/// Durable immutable storage for complete library revisions.
///
/// The store is intentionally independent of the library database. A coordinator
/// stages and publishes bytes, commits its metadata transaction, calls
/// <see cref="MarkDatabaseReadyAsync"/>, and finally acknowledges the operation.
/// JSON journals retain enough information to finish or reject every interrupted
/// filesystem transition after a restart.
/// </summary>
public sealed class RevisionFileStore : IAsyncDisposable
{
    private const int CurrentFormatVersion = 1;
    private const string ManifestFileName = ".skillhold-manifest.json";
    private const string LegacyManifestFileName = ".skillsync-manifest.json";
    private const string JournalDirectoryName = "journal";
    private const string StagingDirectoryName = "staging";
    private const string RevisionDirectoryName = "revisions";
    private const string StateFileName = "state.json";
    private const string TemporaryFilePrefix = ".skillhold-tmp-";
    private const string LegacyTemporaryFilePrefix = ".skillsync-tmp-";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly UnixFileMode OwnerDirectoryMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private static readonly UnixFileMode OwnerFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private readonly string rootDirectory;
    private readonly string journalDirectory;
    private readonly string stagingDirectory;
    private readonly string revisionDirectory;
    private readonly string statePath;
    private readonly RevisionFileStoreOptions options;
    private readonly IRevisionStoreCrashInjector? crashInjector;
    private readonly TimeProvider timeProvider;
    private readonly SemaphoreSlim gate = new(1, 1);
    private bool recovered;
    private bool disposed;

    public RevisionFileStore(
        string rootDirectory,
        RevisionFileStoreOptions? options = null,
        IRevisionStoreCrashInjector? crashInjector = null,
        TimeProvider? timeProvider = null)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory))
        {
            throw new ArgumentException("An explicit revision-store root is required.", nameof(rootDirectory));
        }

        if (!Path.IsPathRooted(rootDirectory))
        {
            throw new ArgumentException("The revision-store root must be an absolute path.", nameof(rootDirectory));
        }

        this.options = options ?? new RevisionFileStoreOptions();
        this.options.Validate();
        this.crashInjector = crashInjector;
        this.timeProvider = timeProvider ?? TimeProvider.System;

        this.rootDirectory = NormalizeRoot(rootDirectory);
        CreateOwnedDirectory(this.rootDirectory);
        if (IsReparsePoint(this.rootDirectory))
        {
            throw new ArgumentException("The revision-store root cannot be a symlink or reparse point.", nameof(rootDirectory));
        }

        journalDirectory = Path.Combine(this.rootDirectory, JournalDirectoryName);
        stagingDirectory = Path.Combine(this.rootDirectory, StagingDirectoryName);
        revisionDirectory = Path.Combine(this.rootDirectory, RevisionDirectoryName);
        statePath = Path.Combine(this.rootDirectory, StateFileName);

        CreateOwnedDirectory(journalDirectory);
        CreateOwnedDirectory(stagingDirectory);
        CreateOwnedDirectory(revisionDirectory);
    }

    public string RootDirectory => rootDirectory;

    public async Task<RevisionStoreStageResult> StageAsync(
        RevisionFileStoreRequest request,
        CancellationToken cancellationToken = default)
    {
        var prepared = PrepareRequest(request);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await EnsureRecoveredLockedAsync(cancellationToken).ConfigureAwait(false);

            var journal = await ReadJournalIfPresentAsync(prepared.OperationId, cancellationToken)
                .ConfigureAwait(false);
            if (journal is not null)
            {
                EnsureSameOperation(journal, prepared);
                if (journal.State is RevisionStoreOperationState.Published
                    or RevisionStoreOperationState.DatabaseReady
                    or RevisionStoreOperationState.Acknowledged)
                {
                    return new RevisionStoreStageResult(
                        prepared.OperationId,
                        ToManifest(journal),
                        journal.State,
                        AlreadyStaged: true);
                }

                if (journal.State == RevisionStoreOperationState.Corrupt)
                {
                    throw new RevisionFileStoreCorruptionException(
                        $"Operation {prepared.OperationId} is marked corrupt and cannot be reused.");
                }

                if (journal.State == RevisionStoreOperationState.Aborted)
                {
                    journal.State = RevisionStoreOperationState.Staging;
                    journal.UpdatedAt = timeProvider.GetUtcNow();
                    await WriteJournalAsync(journal, cancellationToken).ConfigureAwait(false);
                }

                if (journal.State is RevisionStoreOperationState.Staged
                    or RevisionStoreOperationState.Publishing)
                {
                    var stagePath = GetStagePath(journal.OperationId);
                    if (Directory.Exists(stagePath))
                    {
                        ValidateSnapshotDirectory(stagePath, journal, "staging");
                        if (journal.State == RevisionStoreOperationState.Staged)
                        {
                            return new RevisionStoreStageResult(
                                prepared.OperationId,
                                ToManifest(journal),
                                journal.State,
                                AlreadyStaged: true);
                        }
                    }
                }
            }

            if (journal is null)
            {
                journal = CreateJournal(prepared);
                await WriteJournalAsync(journal, cancellationToken).ConfigureAwait(false);
                crashInjector?.Check(RevisionStoreCrashPoint.AfterStagingJournal);
            }

            if (journal.State is RevisionStoreOperationState.Staging
                or RevisionStoreOperationState.Aborted)
            {
                await MaterializeStageAsync(journal, prepared, cancellationToken).ConfigureAwait(false);
                journal.State = RevisionStoreOperationState.Staged;
                journal.UpdatedAt = timeProvider.GetUtcNow();
                await WriteJournalAsync(journal, cancellationToken).ConfigureAwait(false);
                await WriteStateAsync(cancellationToken).ConfigureAwait(false);
                crashInjector?.Check(RevisionStoreCrashPoint.AfterStagePrepared);
            }

            return new RevisionStoreStageResult(
                prepared.OperationId,
                ToManifest(journal),
                journal.State,
                AlreadyStaged: journal.State != RevisionStoreOperationState.Staged);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<RevisionStorePublicationResult> PublishAsync(
        OperationId operationId,
        CancellationToken cancellationToken = default)
    {
        ValidateOperationId(operationId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await EnsureRecoveredLockedAsync(cancellationToken).ConfigureAwait(false);
            var journal = await ReadRequiredJournalAsync(operationId, cancellationToken).ConfigureAwait(false);
            if (journal.State is RevisionStoreOperationState.Acknowledged
                or RevisionStoreOperationState.DatabaseReady
                or RevisionStoreOperationState.Published)
            {
                ValidatePublishedRevision(journal);
                return new RevisionStorePublicationResult(
                    operationId,
                    ToManifest(journal),
                    journal.State,
                    AlreadyPublished: true);
            }

            if (journal.State is RevisionStoreOperationState.Aborted or RevisionStoreOperationState.Corrupt)
            {
                throw new RevisionFileStoreOperationException(
                    $"Operation {operationId} cannot be published from {journal.State}.");
            }

            var stagePath = GetStagePath(operationId);
            var finalPath = GetRevisionPath(journal.SkillId, journal.RevisionId);
            if (journal.State == RevisionStoreOperationState.Staged)
            {
                ValidateSnapshotDirectory(stagePath, journal, "staging");
                journal.State = RevisionStoreOperationState.Publishing;
                journal.UpdatedAt = timeProvider.GetUtcNow();
                await WriteJournalAsync(journal, cancellationToken).ConfigureAwait(false);
                await WriteStateAsync(cancellationToken).ConfigureAwait(false);
                crashInjector?.Check(RevisionStoreCrashPoint.AfterPublicationJournal);
            }

            CompletePublication(journal, stagePath, finalPath);
            crashInjector?.Check(RevisionStoreCrashPoint.AfterPublicationMove);

            journal.State = RevisionStoreOperationState.Published;
            journal.UpdatedAt = timeProvider.GetUtcNow();
            await WriteJournalAsync(journal, cancellationToken).ConfigureAwait(false);
            crashInjector?.Check(RevisionStoreCrashPoint.AfterPublishedJournal);
            await WriteStateAsync(cancellationToken).ConfigureAwait(false);

            return new RevisionStorePublicationResult(
                operationId,
                ToManifest(journal),
                journal.State,
                AlreadyPublished: false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<RevisionStoreOperation> MarkDatabaseReadyAsync(
        OperationId operationId,
        CancellationToken cancellationToken = default)
    {
        ValidateOperationId(operationId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await EnsureRecoveredLockedAsync(cancellationToken).ConfigureAwait(false);
            var journal = await ReadRequiredJournalAsync(operationId, cancellationToken).ConfigureAwait(false);
            if (journal.State is RevisionStoreOperationState.DatabaseReady
                or RevisionStoreOperationState.Acknowledged)
            {
                ValidatePublishedRevision(journal);
                return ToOperation(journal);
            }

            if (journal.State != RevisionStoreOperationState.Published)
            {
                throw new RevisionFileStoreOperationException(
                    $"Operation {operationId} must be published before the database-ready boundary; current state is {journal.State}.");
            }

            ValidatePublishedRevision(journal);
            journal.State = RevisionStoreOperationState.DatabaseReady;
            journal.UpdatedAt = timeProvider.GetUtcNow();
            await WriteJournalAsync(journal, cancellationToken).ConfigureAwait(false);
            crashInjector?.Check(RevisionStoreCrashPoint.AfterDatabaseReady);
            await WriteStateAsync(cancellationToken).ConfigureAwait(false);
            return ToOperation(journal);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<RevisionStoreOperation> AcknowledgeAsync(
        OperationId operationId,
        CancellationToken cancellationToken = default)
    {
        ValidateOperationId(operationId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await EnsureRecoveredLockedAsync(cancellationToken).ConfigureAwait(false);
            var journal = await ReadRequiredJournalAsync(operationId, cancellationToken).ConfigureAwait(false);
            if (journal.State == RevisionStoreOperationState.Acknowledged)
            {
                ValidatePublishedRevision(journal);
                DeleteStageIfOwned(journal.OperationId);
                return ToOperation(journal);
            }

            if (journal.State != RevisionStoreOperationState.DatabaseReady)
            {
                throw new RevisionFileStoreOperationException(
                    $"Operation {operationId} must cross the database-ready boundary before acknowledgement; current state is {journal.State}.");
            }

            ValidatePublishedRevision(journal);
            journal.State = RevisionStoreOperationState.Acknowledged;
            journal.UpdatedAt = timeProvider.GetUtcNow();
            await WriteJournalAsync(journal, cancellationToken).ConfigureAwait(false);
            crashInjector?.Check(RevisionStoreCrashPoint.AfterAcknowledgement);
            DeleteStageIfOwned(journal.OperationId);
            await WriteStateAsync(cancellationToken).ConfigureAwait(false);
            return ToOperation(journal);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<RevisionStoreRecoveryReport> RecoverAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            var report = await RecoverLockedAsync(cancellationToken).ConfigureAwait(false);
            recovered = true;
            return report;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<RevisionStoreOperation?> GetOperationAsync(
        OperationId operationId,
        CancellationToken cancellationToken = default)
    {
        ValidateOperationId(operationId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await EnsureRecoveredLockedAsync(cancellationToken).ConfigureAwait(false);
            var journal = await ReadJournalIfPresentAsync(operationId, cancellationToken).ConfigureAwait(false);
            return journal is null ? null : ToOperation(journal);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<IReadOnlyList<RevisionStoreOperation>> ListOperationsAsync(
        CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await EnsureRecoveredLockedAsync(cancellationToken).ConfigureAwait(false);
            var journals = await ReadAllJournalsAsync(cancellationToken).ConfigureAwait(false);
            return journals
                .OrderByDescending(static journal => journal.UpdatedAt)
                .Select(ToOperation)
                .ToArray();
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<RevisionStoreRevision?> GetRevisionAsync(
        SkillId skillId,
        RevisionId revisionId,
        CancellationToken cancellationToken = default)
    {
        ValidateSkillId(skillId);
        ValidateRevisionId(revisionId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await EnsureRecoveredLockedAsync(cancellationToken).ConfigureAwait(false);
            var path = GetRevisionPath(skillId, revisionId);
            if (!Directory.Exists(path))
            {
                return null;
            }

            var document = ReadSnapshotDocument(path, expectedJournal: null, "published");
            var files = ReadRevisionFiles(path, document, cancellationToken);
            return new RevisionStoreRevision(ToManifest(document), files);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<byte[]?> ReadFileAsync(
        SkillId skillId,
        RevisionId revisionId,
        string relativePath,
        CancellationToken cancellationToken = default)
    {
        var normalizedPath = NormalizeRelativePath(relativePath, options);
        var revision = await GetRevisionAsync(skillId, revisionId, cancellationToken).ConfigureAwait(false);
        if (revision is null)
        {
            return null;
        }

        var file = revision.Files.FirstOrDefault(item =>
            string.Equals(item.Manifest.RelativePath, normalizedPath, StringComparison.Ordinal));
        return file?.Content;
    }

    public ValueTask DisposeAsync()
    {
        if (!disposed)
        {
            disposed = true;
            gate.Dispose();
        }

        return ValueTask.CompletedTask;
    }

    private async Task EnsureRecoveredLockedAsync(CancellationToken cancellationToken)
    {
        if (recovered)
        {
            return;
        }

        await RecoverLockedAsync(cancellationToken).ConfigureAwait(false);
        recovered = true;
    }

    private async Task<RevisionStoreRecoveryReport> RecoverLockedAsync(CancellationToken cancellationToken)
    {
        await ValidateStateIfPresentAsync(cancellationToken).ConfigureAwait(false);
        var journals = await ReadAllJournalsAsync(cancellationToken).ConfigureAwait(false);
        var recoveredCount = 0;
        var discardedCount = 0;
        foreach (var journal in journals)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var before = journal.State;
            await RecoverJournalAsync(journal, cancellationToken).ConfigureAwait(false);
            if (journal.State != before)
            {
                if (journal.State == RevisionStoreOperationState.Aborted)
                {
                    discardedCount++;
                }
                else
                {
                    recoveredCount++;
                }

                journal.UpdatedAt = timeProvider.GetUtcNow();
                await WriteJournalAsync(journal, cancellationToken).ConfigureAwait(false);
            }
        }

        await WriteStateAsync(cancellationToken).ConfigureAwait(false);
        var resulting = await ReadAllJournalsAsync(cancellationToken).ConfigureAwait(false);
        return new RevisionStoreRecoveryReport(
            resulting.OrderByDescending(static journal => journal.UpdatedAt).Select(ToOperation).ToArray(),
            recoveredCount,
            discardedCount);
    }

    private async Task RecoverJournalAsync(JournalDocument journal, CancellationToken cancellationToken)
    {
        var stagePath = GetStagePath(journal.OperationId);
        var finalPath = GetRevisionPath(journal.SkillId, journal.RevisionId);

        switch (journal.State)
        {
            case RevisionStoreOperationState.Staging:
                if (!Directory.Exists(stagePath))
                {
                    journal.State = RevisionStoreOperationState.Aborted;
                    return;
                }

                // A crash while a caller's bytes were being written can leave a
                // stage with no atomically-written manifest. It is safe to discard
                // that private stage and let the same operation retry. Once the
                // manifest exists, every mismatch is treated as corruption rather
                // than guessed around.
                if (!HasSnapshotManifest(stagePath))
                {
                    DeleteStageIfOwned(journal.OperationId);
                    journal.State = RevisionStoreOperationState.Aborted;
                    return;
                }

                ValidateSnapshotDirectory(stagePath, journal, "staging");
                journal.State = RevisionStoreOperationState.Staged;
                return;

            case RevisionStoreOperationState.Staged:
                if (!Directory.Exists(stagePath))
                {
                    throw new RevisionFileStoreCorruptionException(
                        $"Prepared operation {journal.OperationId} has no staging directory.");
                }

                ValidateSnapshotDirectory(stagePath, journal, "staging");
                return;

            case RevisionStoreOperationState.Publishing:
                if (Directory.Exists(finalPath))
                {
                    ValidateSnapshotDirectory(finalPath, journal, "published");
                    DeleteStageIfOwned(journal.OperationId);
                    journal.State = RevisionStoreOperationState.Published;
                    return;
                }

                if (!Directory.Exists(stagePath))
                {
                    throw new RevisionFileStoreCorruptionException(
                        $"Publishing operation {journal.OperationId} has neither a valid stage nor a published snapshot.");
                }

                ValidateSnapshotDirectory(stagePath, journal, "staging");
                MoveDirectoryAtomically(stagePath, finalPath);
                ValidateSnapshotDirectory(finalPath, journal, "published");
                journal.State = RevisionStoreOperationState.Published;
                return;

            case RevisionStoreOperationState.Published:
            case RevisionStoreOperationState.DatabaseReady:
            case RevisionStoreOperationState.Acknowledged:
                ValidatePublishedRevision(journal);
                DeleteStageIfOwned(journal.OperationId);
                return;

            case RevisionStoreOperationState.Aborted:
                DeleteStageIfOwned(journal.OperationId);
                return;

            case RevisionStoreOperationState.Corrupt:
                throw new RevisionFileStoreCorruptionException(
                    $"Operation {journal.OperationId} is marked corrupt.");

            default:
                throw new RevisionFileStoreCorruptionException(
                    $"Operation {journal.OperationId} has an unknown journal state.");
        }
    }

    private async Task MaterializeStageAsync(
        JournalDocument journal,
        PreparedRequest request,
        CancellationToken cancellationToken)
    {
        var stagePath = GetStagePath(journal.OperationId);
        DeleteStageIfOwned(journal.OperationId);
        CreateOwnedDirectory(stagePath);

        foreach (var file in request.Files)
        {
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
                options: FileOptions.SequentialScan | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(file.Content, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            SetOwnerFilePermissions(destination, file.IsExecutable);
            crashInjector?.Check(RevisionStoreCrashPoint.AfterFileWrite);
        }

        var manifestPath = Path.Combine(stagePath, ManifestFileName);
        await WriteJsonFileAsync(manifestPath, ToSnapshotDocument(journal), cancellationToken).ConfigureAwait(false);
        ValidateSnapshotDirectory(stagePath, journal, "staging");
        FlushDirectoryBestEffort(stagePath);
    }

    private static void CompletePublication(JournalDocument journal, string stagePath, string finalPath)
    {
        if (Directory.Exists(finalPath))
        {
            ValidateSnapshotDirectory(finalPath, journal, "published");
            DeleteStageIfOwnedStatic(stagePath);
            return;
        }

        if (!Directory.Exists(stagePath))
        {
            throw new RevisionFileStoreCorruptionException(
                $"Operation {journal.OperationId} has no stage to publish.");
        }

        ValidateSnapshotDirectory(stagePath, journal, "staging");
        MoveDirectoryAtomically(stagePath, finalPath);
        ValidateSnapshotDirectory(finalPath, journal, "published");
    }

    private static void MoveDirectoryAtomically(string source, string destination)
    {
        var parent = Path.GetDirectoryName(destination)!;
        CreateOwnedDirectory(parent);
        if (Directory.Exists(destination))
        {
            throw new RevisionFileStoreCorruptionException(
                $"Cannot publish because the destination already exists: {destination}.");
        }

        try
        {
            Directory.Move(source, destination);
        }
        catch (IOException exception) when (Directory.Exists(destination))
        {
            throw new RevisionFileStoreCorruptionException(
                "The publication destination appeared concurrently.",
                exception);
        }
    }

    private async Task<JournalDocument?> ReadJournalIfPresentAsync(
        OperationId operationId,
        CancellationToken cancellationToken)
    {
        var path = GetJournalPath(operationId);
        if (!File.Exists(path))
        {
            return null;
        }

        return await ReadJsonFileAsync<JournalDocument>(path, "journal", cancellationToken).ConfigureAwait(false)
            ?? throw new RevisionFileStoreCorruptionException($"Journal {operationId} is empty.");
    }

    private async Task<JournalDocument> ReadRequiredJournalAsync(
        OperationId operationId,
        CancellationToken cancellationToken)
    {
        return await ReadJournalIfPresentAsync(operationId, cancellationToken).ConfigureAwait(false)
            ?? throw new RevisionFileStoreOperationException($"Operation {operationId} is not known to the revision store.");
    }

    private async Task<IReadOnlyList<JournalDocument>> ReadAllJournalsAsync(CancellationToken cancellationToken)
    {
        var journals = new List<JournalDocument>();
        foreach (var path in Directory.EnumerateFiles(journalDirectory, "*.json", SearchOption.TopDirectoryOnly)
                     .Where(static path => !IsTemporaryFileName(Path.GetFileName(path)))
                     .OrderBy(static path => path, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var journal = await ReadJsonFileAsync<JournalDocument>(path, "journal", cancellationToken)
                .ConfigureAwait(false)
                ?? throw new RevisionFileStoreCorruptionException($"Journal {path} is empty.");
            ValidateJournal(journal, path);
            journals.Add(journal);
        }

        return journals;
    }

    private async Task ValidateStateIfPresentAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(statePath))
        {
            return;
        }

        var state = await ReadJsonFileAsync<StateDocument>(statePath, "state", cancellationToken)
            .ConfigureAwait(false)
            ?? throw new RevisionFileStoreCorruptionException("The state file is empty.");
        if (state.FormatVersion != CurrentFormatVersion || state.Operations is null)
        {
            throw new RevisionFileStoreCorruptionException("The state file has an unsupported format.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var operation in state.Operations)
        {
            if (operation is null
                || !Guid.TryParse(operation.OperationId, out var operationId)
                || operationId == Guid.Empty
                || !Guid.TryParse(operation.SkillId, out var skillId)
                || skillId == Guid.Empty
                || !Guid.TryParse(operation.RevisionId, out var revisionId)
                || revisionId == Guid.Empty
                || !Enum.IsDefined(operation.State)
                || !seen.Add(operation.OperationId))
            {
                throw new RevisionFileStoreCorruptionException("The state file contains invalid operation metadata.");
            }
        }
    }

    private async Task WriteJournalAsync(JournalDocument journal, CancellationToken cancellationToken)
    {
        ValidateJournal(journal, "journal");
        await WriteJsonFileAsync(GetJournalPath(new OperationId(Guid.Parse(journal.OperationId))), journal, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task WriteStateAsync(CancellationToken cancellationToken)
    {
        var journals = await ReadAllJournalsAsync(cancellationToken).ConfigureAwait(false);
        var state = new StateDocument
        {
            FormatVersion = CurrentFormatVersion,
            Operations = journals
                .OrderBy(static journal => journal.OperationId, StringComparer.Ordinal)
                .Select(static journal => new StateOperationDocument
                {
                    OperationId = journal.OperationId,
                    SkillId = journal.SkillId,
                    RevisionId = journal.RevisionId,
                    State = journal.State,
                    UpdatedAt = journal.UpdatedAt,
                })
                .ToList(),
        };
        await WriteJsonFileAsync(statePath, state, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<T?> ReadJsonFileAsync<T>(
        string path,
        string description,
        CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            if (IsReparsePoint(path))
            {
                throw new RevisionFileStoreCorruptionException(
                    $"The {description} at {path} is a symlink or reparse point.");
            }

            await using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 16 * 1024,
                options: FileOptions.SequentialScan);
            return await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException exception)
        {
            throw new RevisionFileStoreCorruptionException($"The {description} at {path} is not valid JSON.", exception);
        }
        catch (IOException exception)
        {
            throw new RevisionFileStoreCorruptionException($"The {description} at {path} could not be read.", exception);
        }
    }

    private static async Task WriteJsonFileAsync<T>(
        string path,
        T value,
        CancellationToken cancellationToken)
    {
        var parent = Path.GetDirectoryName(path)!;
        CreateOwnedDirectory(parent);
        if (File.Exists(path) && IsReparsePoint(path))
        {
            throw new RevisionFileStoreCorruptionException(
                $"The JSON destination at {path} is a symlink or reparse point.");
        }

        var temporaryPath = Path.Combine(parent, $"{TemporaryFilePrefix}{Guid.NewGuid():N}.json");
        try
        {
            await using (var stream = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 16 * 1024,
                options: FileOptions.SequentialScan | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, value, JsonOptions, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            SetOwnerFilePermissions(temporaryPath, executable: false);
            ReplaceFileAtomically(temporaryPath, path);
            FlushDirectoryBestEffort(parent);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static void ReplaceFileAtomically(string source, string destination)
    {
        if (!File.Exists(destination))
        {
            File.Move(source, destination);
            return;
        }

        try
        {
            File.Replace(source, destination, destinationBackupFileName: null, ignoreMetadataErrors: true);
        }
        catch (PlatformNotSupportedException)
        {
            File.Move(source, destination, overwrite: true);
        }
        catch (IOException) when (OperatingSystem.IsWindows())
        {
            File.Move(source, destination, overwrite: true);
        }
    }

    private PreparedRequest PrepareRequest(RevisionFileStoreRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateSkillId(request.SkillId);
        ValidateRevisionId(request.RevisionId);
        ValidateOperationId(request.OperationId);
        if (!Enum.IsDefined(request.Scope))
        {
            throw new RevisionFileStoreValidationException("The skill scope is invalid.");
        }

        if (string.IsNullOrWhiteSpace(request.Name)
            || request.Name.Length > options.MaxSkillNameLength
            || request.Name.Any(static character => char.IsControl(character)))
        {
            throw new RevisionFileStoreValidationException(
                "The skill name is empty, too long, or contains control characters.");
        }

        if (request.Files is null)
        {
            throw new RevisionFileStoreValidationException("A complete file list is required.");
        }

        if (request.Files.Count > options.MaxFileCount)
        {
            throw new RevisionFileStoreValidationException("The revision contains too many files.");
        }

        var files = new List<PreparedFile>(request.Files.Count);
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long totalBytes = 0;
        foreach (var input in request.Files)
        {
            if (input is null)
            {
                throw new RevisionFileStoreValidationException("The complete file list contains a null entry.");
            }

            var relativePath = NormalizeRelativePath(input.RelativePath, options);
            if (IsReservedStorePath(relativePath))
            {
                throw new RevisionFileStoreValidationException(
                    $"File path {relativePath} is reserved for revision-store metadata.");
            }

            var collisionKey = NormalizeCollisionKey(relativePath);
            if (!seenPaths.Add(collisionKey))
            {
                throw new RevisionFileStoreValidationException(
                    $"The revision contains colliding file paths: {relativePath}.");
            }

            var size = input.Content.Length;
            if (size > options.MaxFileBytes)
            {
                throw new RevisionFileStoreValidationException(
                    $"File {relativePath} exceeds the per-file size limit.");
            }

            totalBytes = checked(totalBytes + size);
            if (totalBytes > options.MaxTotalBytes)
            {
                throw new RevisionFileStoreValidationException("The revision exceeds the total size limit.");
            }

            var bytes = input.Content.ToArray();
            var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            if (input.ExpectedSha256 is not null)
            {
                ValidateHash(input.ExpectedSha256, relativePath);
                if (!string.Equals(hash, input.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                {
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

        if (request.ExpectedManifest is not null)
        {
            VerifyExpectedManifest(request.ExpectedManifest, manifest);
        }

        var digest = ComputeRequestDigest(
            request.SkillId,
            request.RevisionId,
            request.OperationId,
            request.Name,
            request.Scope,
            request.TombstoneRevisionId,
            manifest);
        return new PreparedRequest(
            request.SkillId,
            request.RevisionId,
            request.OperationId,
            request.Name,
            request.Scope,
            request.TombstoneRevisionId,
            files,
            manifest,
            digest,
            timeProvider.GetUtcNow());
    }

    private static JournalDocument CreateJournal(PreparedRequest request)
    {
        return new JournalDocument
        {
            FormatVersion = CurrentFormatVersion,
            OperationId = request.OperationId.ToString(),
            SkillId = request.SkillId.ToString(),
            RevisionId = request.RevisionId.ToString(),
            Name = request.Name,
            Scope = request.Scope,
            TombstoneRevisionId = request.TombstoneRevisionId?.ToString(),
            Manifest = request.Manifest.Select(ToManifestDocument).ToList(),
            RequestDigest = request.RequestDigest,
            State = RevisionStoreOperationState.Staging,
            CreatedAt = request.CreatedAt,
            UpdatedAt = request.CreatedAt,
        };
    }

    private static void EnsureSameOperation(JournalDocument journal, PreparedRequest request)
    {
        if (!string.Equals(journal.RequestDigest, request.RequestDigest, StringComparison.Ordinal))
        {
            throw new RevisionFileStoreOperationException(
                $"Operation {request.OperationId} was already used for a different revision request.");
        }
    }

    private static void VerifyExpectedManifest(
        IReadOnlyList<SkillFileManifestEntry> expected,
        SkillFileManifestEntry[] actual)
    {
        if (expected.Count != actual.Length)
        {
            throw new RevisionFileStoreValidationException(
                "The supplied manifest does not contain exactly the supplied files.");
        }

        var expectedByPath = new Dictionary<string, SkillFileManifestEntry>(StringComparer.Ordinal);
        foreach (var entry in expected)
        {
            var path = NormalizeRelativePath(entry.RelativePath, new RevisionFileStoreOptions());
            if (!expectedByPath.TryAdd(path, entry with { RelativePath = path }))
            {
                throw new RevisionFileStoreValidationException("The supplied manifest contains duplicate paths.");
            }
        }

        foreach (var entry in actual)
        {
            if (!expectedByPath.TryGetValue(entry.RelativePath, out var expectedEntry)
                || !string.Equals(expectedEntry.Sha256, entry.Sha256, StringComparison.OrdinalIgnoreCase)
                || expectedEntry.SizeBytes != entry.SizeBytes
                || expectedEntry.IsExecutable != entry.IsExecutable)
            {
                throw new RevisionFileStoreValidationException(
                    $"The supplied manifest does not match file {entry.RelativePath}.");
            }
        }
    }

    private static string ComputeRequestDigest(
        SkillId skillId,
        RevisionId revisionId,
        OperationId operationId,
        string name,
        SkillScope scope,
        RevisionId? tombstoneRevisionId,
        IReadOnlyList<SkillFileManifestEntry> manifest)
    {
        var identity = new RequestIdentityDocument
        {
            SkillId = skillId.ToString(),
            RevisionId = revisionId.ToString(),
            OperationId = operationId.ToString(),
            Name = name,
            Scope = scope,
            TombstoneRevisionId = tombstoneRevisionId?.ToString(),
            Manifest = manifest.Select(ToManifestDocument).ToList(),
        };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(identity, JsonOptions)))
            .ToLowerInvariant();
    }

    private void ValidatePublishedRevision(JournalDocument journal)
    {
        var finalPath = GetRevisionPath(
            new SkillId(Guid.Parse(journal.SkillId)),
            new RevisionId(Guid.Parse(journal.RevisionId)));
        if (!Directory.Exists(finalPath))
        {
            throw new RevisionFileStoreCorruptionException(
                $"Operation {journal.OperationId} is {journal.State}, but its published snapshot is missing.");
        }

        ValidateSnapshotDirectory(finalPath, journal, "published");
    }

    private static void ValidateSnapshotDirectory(
        string directory,
        JournalDocument? expectedJournal,
        string description)
    {
        EnsureDirectoryTreeIsSafe(directory);
        var document = ReadSnapshotDocument(directory, expectedJournal, description);
        var expectedFiles = document.Manifest
            .Select(ToManifestEntry)
            .ToDictionary(static entry => entry.RelativePath, StringComparer.Ordinal);
        var discovered = new HashSet<string>(StringComparer.Ordinal);

        foreach (var path in EnumerateFilesSafely(directory))
        {
            var relative = Path.GetRelativePath(directory, path).Replace('\\', '/');
            if (IsManifestFileName(relative))
            {
                continue;
            }

            var normalized = NormalizeRelativePath(relative, new RevisionFileStoreOptions());
            if (!expectedFiles.TryGetValue(normalized, out var entry) || !discovered.Add(normalized))
            {
                throw new RevisionFileStoreCorruptionException(
                    $"The {description} snapshot contains an unexpected or duplicate file: {relative}.");
            }

            var fileInfo = new FileInfo(path);
            if (fileInfo.Length != entry.SizeBytes)
            {
                throw new RevisionFileStoreCorruptionException(
                    $"The {description} snapshot size does not match its manifest for {normalized}.");
            }

            var hash = ComputeFileHash(path);
            if (!string.Equals(hash, entry.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new RevisionFileStoreCorruptionException(
                    $"The {description} snapshot hash does not match its manifest for {normalized}.");
            }

            if (!OperatingSystem.IsWindows())
            {
                var mode = File.GetUnixFileMode(path);
                var executable = (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
                if (executable != entry.IsExecutable)
                {
                    throw new RevisionFileStoreCorruptionException(
                        $"The {description} snapshot executable-bit metadata does not match its manifest for {normalized}.");
                }
            }
        }

        if (discovered.Count != expectedFiles.Count)
        {
            throw new RevisionFileStoreCorruptionException(
                $"The {description} snapshot is missing one or more manifest files.");
        }
    }

    private static SnapshotDocument ReadSnapshotDocument(
        string directory,
        JournalDocument? expectedJournal,
        string description)
    {
        var manifestPath = ResolveManifestPath(directory, description);

        if (IsReparsePoint(manifestPath))
        {
            throw new RevisionFileStoreCorruptionException(
                $"The {description} manifest is a symlink or reparse point.");
        }

        SnapshotDocument document;
        try
        {
            document = JsonSerializer.Deserialize<SnapshotDocument>(File.ReadAllBytes(manifestPath), JsonOptions)
                ?? throw new RevisionFileStoreCorruptionException($"The {description} manifest is empty.");
        }
        catch (JsonException exception)
        {
            throw new RevisionFileStoreCorruptionException(
                $"The {description} manifest is not valid JSON.",
                exception);
        }

        ValidateSnapshotDocument(document, description);
        if (expectedJournal is not null
            && (!string.Equals(document.OperationId, expectedJournal.OperationId, StringComparison.Ordinal)
                || !string.Equals(document.RequestDigest, expectedJournal.RequestDigest, StringComparison.Ordinal)))
        {
            throw new RevisionFileStoreCorruptionException(
                $"The {description} manifest does not match its journal.");
        }

        return document;
    }

    private static bool HasSnapshotManifest(string directory) =>
        File.Exists(Path.Combine(directory, ManifestFileName))
        || File.Exists(Path.Combine(directory, LegacyManifestFileName));

    private static string ResolveManifestPath(string directory, string description)
    {
        var manifestPath = Path.Combine(directory, ManifestFileName);
        var legacyManifestPath = Path.Combine(directory, LegacyManifestFileName);
        var hasManifest = File.Exists(manifestPath);
        var hasLegacyManifest = File.Exists(legacyManifestPath);
        if (hasManifest && hasLegacyManifest)
        {
            throw new RevisionFileStoreCorruptionException(
                $"The {description} snapshot has both current and legacy manifests.");
        }

        if (hasManifest)
        {
            return manifestPath;
        }

        if (hasLegacyManifest)
        {
            return legacyManifestPath;
        }

        throw new RevisionFileStoreCorruptionException(
            $"The {description} snapshot has no manifest.");
    }

    private static bool IsManifestFileName(string relativePath) =>
        string.Equals(relativePath, ManifestFileName, StringComparison.Ordinal)
        || string.Equals(relativePath, LegacyManifestFileName, StringComparison.Ordinal);

    private static bool IsTemporaryFileName(string fileName) =>
        fileName.StartsWith(TemporaryFilePrefix, StringComparison.Ordinal)
        || fileName.StartsWith(LegacyTemporaryFilePrefix, StringComparison.Ordinal);

    private static bool IsReservedStorePath(string relativePath) =>
        relativePath.StartsWith(".skillhold-", StringComparison.Ordinal)
        || relativePath.StartsWith(".skillsync-", StringComparison.Ordinal);

    private static List<RevisionStoreFile> ReadRevisionFiles(
        string directory,
        SnapshotDocument document,
        CancellationToken cancellationToken)
    {
        var files = new List<RevisionStoreFile>(document.Manifest.Count);
        foreach (var entry in document.Manifest.Select(ToManifestEntry))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = GetContainedPath(directory, entry.RelativePath);
            files.Add(new RevisionStoreFile(entry, File.ReadAllBytes(path)));
        }

        return files;
    }

    private static void ValidateSnapshotDocument(SnapshotDocument document, string description)
    {
        if (document.FormatVersion != CurrentFormatVersion
            || !Guid.TryParse(document.SkillId, out var skillId)
            || skillId == Guid.Empty
            || !Guid.TryParse(document.RevisionId, out var revisionId)
            || revisionId == Guid.Empty
            || !Guid.TryParse(document.OperationId, out var operationId)
            || operationId == Guid.Empty
            || string.IsNullOrWhiteSpace(document.Name)
            || !Enum.IsDefined(document.Scope)
            || document.Manifest is null
            || document.RequestDigest is null)
        {
            throw new RevisionFileStoreCorruptionException($"The {description} manifest has invalid metadata.");
        }

        ValidateHash(document.RequestDigest, $"{description} request digest");
        if (document.TombstoneRevisionId is not null
            && (!Guid.TryParse(document.TombstoneRevisionId, out var tombstoneRevisionId)
                || tombstoneRevisionId == Guid.Empty))
        {
            throw new RevisionFileStoreCorruptionException(
                $"The {description} manifest has an invalid tombstone revision ID.");
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in document.Manifest)
        {
            var manifestEntry = ToManifestEntry(entry);
            if (!seen.Add(NormalizeCollisionKey(manifestEntry.RelativePath)))
            {
                throw new RevisionFileStoreCorruptionException(
                    $"The {description} manifest contains colliding paths.");
            }

            ValidateHash(manifestEntry.Sha256, manifestEntry.RelativePath);
            if (manifestEntry.SizeBytes < 0)
            {
                throw new RevisionFileStoreCorruptionException(
                    $"The {description} manifest contains a negative file size.");
            }
        }
    }

    private static void ValidateJournal(JournalDocument journal, string source)
    {
        if (journal.FormatVersion != CurrentFormatVersion
            || !Guid.TryParse(journal.OperationId, out var operationId)
            || operationId == Guid.Empty
            || !Guid.TryParse(journal.SkillId, out var skillId)
            || skillId == Guid.Empty
            || !Guid.TryParse(journal.RevisionId, out var revisionId)
            || revisionId == Guid.Empty
            || string.IsNullOrWhiteSpace(journal.Name)
            || !Enum.IsDefined(journal.Scope)
            || !Enum.IsDefined(journal.State)
            || journal.Manifest is null
            || string.IsNullOrWhiteSpace(journal.RequestDigest)
            || journal.RequestDigest.Length != 64)
        {
            throw new RevisionFileStoreCorruptionException($"Journal {source} has invalid metadata.");
        }

        ValidateHash(journal.RequestDigest, "journal request digest");
        if (journal.TombstoneRevisionId is not null
            && (!Guid.TryParse(journal.TombstoneRevisionId, out var tombstoneRevisionId)
                || tombstoneRevisionId == Guid.Empty))
        {
            throw new RevisionFileStoreCorruptionException($"Journal {source} has an invalid tombstone revision ID.");
        }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in journal.Manifest)
        {
            var manifestEntry = ToManifestEntry(entry);
            if (!seen.Add(NormalizeCollisionKey(manifestEntry.RelativePath)))
            {
                throw new RevisionFileStoreCorruptionException($"Journal {source} contains colliding paths.");
            }

            ValidateHash(manifestEntry.Sha256, manifestEntry.RelativePath);
            if (manifestEntry.SizeBytes < 0)
            {
                throw new RevisionFileStoreCorruptionException($"Journal {source} contains a negative file size.");
            }
        }
    }

    private static void DeleteStageIfOwnedStatic(string stagePath)
    {
        if (!Directory.Exists(stagePath))
        {
            return;
        }

        EnsureDirectoryTreeIsSafe(stagePath);
        Directory.Delete(stagePath, recursive: true);
    }

    private void DeleteStageIfOwned(OperationId operationId)
    {
        DeleteStageIfOwnedStatic(GetStagePath(operationId));
    }

    private void DeleteStageIfOwned(string operationId)
    {
        DeleteStageIfOwnedStatic(GetStagePath(operationId));
    }

    private string GetJournalPath(OperationId operationId)
    {
        ValidateOperationId(operationId);
        return Path.Combine(journalDirectory, $"{operationId}.json");
    }

    private string GetJournalPath(string operationId)
    {
        return GetJournalPath(new OperationId(Guid.Parse(operationId)));
    }

    private string GetStagePath(OperationId operationId)
    {
        ValidateOperationId(operationId);
        return Path.Combine(stagingDirectory, operationId.ToString());
    }

    private string GetStagePath(string operationId)
    {
        return GetStagePath(new OperationId(Guid.Parse(operationId)));
    }

    private string GetRevisionPath(SkillId skillId, RevisionId revisionId)
    {
        ValidateSkillId(skillId);
        ValidateRevisionId(revisionId);
        return Path.Combine(revisionDirectory, skillId.ToString(), revisionId.ToString());
    }

    private string GetRevisionPath(string skillId, string revisionId)
    {
        return GetRevisionPath(new SkillId(Guid.Parse(skillId)), new RevisionId(Guid.Parse(revisionId)));
    }

    private static string GetContainedPath(string directory, string relativePath)
    {
        var fullDirectory = Path.GetFullPath(directory);
        var fullPath = Path.GetFullPath(Path.Combine(fullDirectory, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        var prefix = fullDirectory.EndsWith(Path.DirectorySeparatorChar)
            ? fullDirectory
            : fullDirectory + Path.DirectorySeparatorChar;
        if (!string.Equals(fullPath, fullDirectory, StringComparison.Ordinal)
            && !fullPath.StartsWith(prefix, StringComparison.Ordinal))
        {
            throw new RevisionFileStoreValidationException("A file path escapes the revision root.");
        }

        return fullPath;
    }

    private static string NormalizeRoot(string root)
    {
        var full = Path.GetFullPath(root);
        var volumeRoot = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(volumeRoot)
            || string.Equals(
                full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                volumeRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "The revision-store root must be a dedicated directory, not a filesystem root.",
                nameof(root));
        }

        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static string NormalizeRelativePath(string path, RevisionFileStoreOptions options)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new RevisionFileStoreValidationException("A file path is required.");
        }

        if (path.Length > options.MaxPathLength
            || path.Contains('\0')
            || path.Any(static character => char.IsControl(character)))
        {
            throw new RevisionFileStoreValidationException(
                $"File path {path} is too long or contains a control character.");
        }

        var normalized = path.Replace('\\', '/');
        if (Path.IsPathRooted(path)
            || normalized.StartsWith('/')
            || normalized.Contains(':')
            || normalized.Contains("//", StringComparison.Ordinal))
        {
            throw new RevisionFileStoreValidationException(
                $"File path {path} must be a portable relative path.");
        }

        var segments = normalized.Split('/', StringSplitOptions.None);
        if (segments.Length == 0)
        {
            throw new RevisionFileStoreValidationException($"File path {path} is invalid.");
        }

        foreach (var segment in segments)
        {
            if (segment.Length == 0 || segment is "." or "..")
            {
                throw new RevisionFileStoreValidationException(
                    $"File path {path} contains an unsafe segment.");
            }

            if (segment.Length > options.MaxPathSegmentLength
                || segment.EndsWith('.')
                || segment.EndsWith(' ')
                || segment.Any(static character => character is '<' or '>' or '"' or '|' or '?' or '*'))
            {
                throw new RevisionFileStoreValidationException(
                    $"File path {path} contains a non-portable segment.");
            }

            var stem = segment.Split('.', 2)[0];
            if (IsReservedWindowsName(stem))
            {
                throw new RevisionFileStoreValidationException(
                    $"File path {path} uses a reserved Windows name.");
            }
        }

        return normalized;
    }

    private static string NormalizeCollisionKey(string path)
    {
        return path.Normalize(NormalizationForm.FormKC).ToUpperInvariant();
    }

    private static bool IsReservedWindowsName(string segment)
    {
        if (segment is "CON" or "PRN" or "AUX" or "NUL")
        {
            return true;
        }

        return segment.Length == 4
            && (segment.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
                || segment.StartsWith("LPT", StringComparison.OrdinalIgnoreCase))
            && segment[3] is >= '1' and <= '9';
    }

    private static void ValidateHash(string hash, string description)
    {
        if (hash.Length != 64 || hash.Any(static character => !Uri.IsHexDigit(character)))
        {
            throw new RevisionFileStoreCorruptionException($"The hash for {description} is invalid.");
        }
    }

    private static void ValidateSkillId(SkillId skillId)
    {
        if (skillId.Value == Guid.Empty)
        {
            throw new RevisionFileStoreValidationException("A non-empty skill ID is required.");
        }
    }

    private static void ValidateRevisionId(RevisionId revisionId)
    {
        if (revisionId.Value == Guid.Empty)
        {
            throw new RevisionFileStoreValidationException("A non-empty revision ID is required.");
        }
    }

    private static void ValidateOperationId(OperationId operationId)
    {
        if (operationId.Value == Guid.Empty)
        {
            throw new RevisionFileStoreValidationException("A non-empty operation ID is required.");
        }
    }

    private static void EnsureDirectoryTreeIsSafe(string directory)
    {
        if (!Directory.Exists(directory))
        {
            throw new RevisionFileStoreCorruptionException($"Directory {directory} does not exist.");
        }

        var current = new DirectoryInfo(directory);
        while (current is not null)
        {
            if ((current.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new RevisionFileStoreCorruptionException(
                    $"Directory {directory} contains a symlink or reparse point.");
            }

            if (string.Equals(
                current.FullName,
                Path.GetPathRoot(current.FullName),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                break;
            }

            current = current.Parent;
        }

        foreach (var childDirectory in Directory.EnumerateDirectories(directory, "*", SearchOption.AllDirectories))
        {
            if (IsReparsePoint(childDirectory))
            {
                throw new RevisionFileStoreCorruptionException(
                    $"Directory {directory} contains a symlink or reparse point.");
            }
        }
    }

    private static IEnumerable<string> EnumerateFilesSafely(string directory)
    {
        EnsureDirectoryTreeIsSafe(directory);
        foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            if (IsReparsePoint(path))
            {
                throw new RevisionFileStoreCorruptionException(
                    $"Snapshot contains a symlink or reparse-point file: {path}.");
            }

            yield return path;
        }
    }

    private static bool IsReparsePoint(string path)
    {
        return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    }

    private static void CreateOwnedDirectory(string path)
    {
        Directory.CreateDirectory(path);
        if (IsReparsePoint(path))
        {
            throw new RevisionFileStoreValidationException(
                $"Directory {path} cannot be a symlink or reparse point.");
        }

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, OwnerDirectoryMode);
        }
    }

    private static void CreateOwnedDirectoryTree(string path, string root)
    {
        var fullRoot = Path.GetFullPath(root);
        var fullPath = Path.GetFullPath(path);
        var prefix = fullRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullRoot
            : fullRoot + Path.DirectorySeparatorChar;
        if (!string.Equals(fullPath, fullRoot, StringComparison.Ordinal)
            && !fullPath.StartsWith(prefix, StringComparison.Ordinal))
        {
            throw new RevisionFileStoreValidationException(
                "A directory path escapes the staging root.");
        }

        var relative = Path.GetRelativePath(fullRoot, fullPath);
        var current = fullRoot;
        foreach (var segment in relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            if (string.IsNullOrEmpty(segment))
            {
                continue;
            }

            current = Path.Combine(current, segment);
            CreateOwnedDirectory(current);
        }
    }

    private static void SetOwnerFilePermissions(string path, bool executable)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, executable
                ? OwnerFileMode | UnixFileMode.UserExecute
                : OwnerFileMode);
        }
    }

    private static void FlushDirectoryBestEffort(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            using var directory = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            directory.Flush(flushToDisk: true);
        }
        catch (IOException)
        {
            // Directory fsync is unavailable on some supported filesystems. File
            // contents and JSON transitions have already received Flush(true).
        }
        catch (UnauthorizedAccessException)
        {
            // Keep the portable implementation usable on filesystems that deny
            // opening directories even when their metadata is durable enough.
        }
    }

    private static string ComputeFileHash(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static SkillManifest ToManifest(JournalDocument journal)
    {
        return new SkillManifest(
            new SkillId(Guid.Parse(journal.SkillId)),
            new RevisionId(Guid.Parse(journal.RevisionId)),
            journal.Name,
            journal.Scope,
            journal.Manifest.Select(ToManifestEntry).ToArray(),
            journal.TombstoneRevisionId is null
                ? null
                : new RevisionId(Guid.Parse(journal.TombstoneRevisionId)));
    }

    private static SkillManifest ToManifest(SnapshotDocument document)
    {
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

    private static RevisionStoreOperation ToOperation(JournalDocument journal)
    {
        return new RevisionStoreOperation(
            new OperationId(Guid.Parse(journal.OperationId)),
            new SkillId(Guid.Parse(journal.SkillId)),
            new RevisionId(Guid.Parse(journal.RevisionId)),
            ToManifest(journal),
            journal.State,
            journal.CreatedAt,
            journal.UpdatedAt);
    }

    private static SnapshotDocument ToSnapshotDocument(JournalDocument journal)
    {
        return new SnapshotDocument
        {
            FormatVersion = CurrentFormatVersion,
            SkillId = journal.SkillId,
            RevisionId = journal.RevisionId,
            OperationId = journal.OperationId,
            Name = journal.Name,
            Scope = journal.Scope,
            TombstoneRevisionId = journal.TombstoneRevisionId,
            RequestDigest = journal.RequestDigest,
            Manifest = journal.Manifest.ToList(),
        };
    }

    private static ManifestEntryDocument ToManifestDocument(SkillFileManifestEntry entry)
    {
        return new ManifestEntryDocument
        {
            RelativePath = entry.RelativePath,
            Sha256 = entry.Sha256,
            SizeBytes = entry.SizeBytes,
            IsExecutable = entry.IsExecutable,
        };
    }

    private static SkillFileManifestEntry ToManifestEntry(ManifestEntryDocument entry)
    {
        if (entry is null || entry.RelativePath is null || entry.Sha256 is null)
        {
            throw new RevisionFileStoreCorruptionException("A manifest contains a null file entry.");
        }

        var path = NormalizeRelativePath(entry.RelativePath, new RevisionFileStoreOptions());
        return new SkillFileManifestEntry(path, entry.Sha256.ToLowerInvariant(), entry.SizeBytes, entry.IsExecutable);
    }

    private void ThrowIfDisposed()
    {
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
        IReadOnlyList<SkillFileManifestEntry> Manifest,
        string RequestDigest,
        DateTimeOffset CreatedAt);

    private sealed record PreparedFile(
        string RelativePath,
        byte[] Content,
        string Sha256,
        bool IsExecutable);

    private sealed class JournalDocument
    {
        public int FormatVersion { get; set; }
        public string OperationId { get; set; } = string.Empty;
        public string SkillId { get; set; } = string.Empty;
        public string RevisionId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public SkillScope Scope { get; set; }
        public string? TombstoneRevisionId { get; set; }
        public List<ManifestEntryDocument> Manifest { get; set; } = [];
        public string RequestDigest { get; set; } = string.Empty;
        public RevisionStoreOperationState State { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
    }

    private sealed class SnapshotDocument
    {
        public int FormatVersion { get; set; }
        public string SkillId { get; set; } = string.Empty;
        public string RevisionId { get; set; } = string.Empty;
        public string OperationId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public SkillScope Scope { get; set; }
        public string? TombstoneRevisionId { get; set; }
        public string RequestDigest { get; set; } = string.Empty;
        public List<ManifestEntryDocument> Manifest { get; set; } = [];
    }

    private sealed class ManifestEntryDocument
    {
        public string? RelativePath { get; set; }
        public string? Sha256 { get; set; }
        public long SizeBytes { get; set; }
        public bool IsExecutable { get; set; }
    }

    private sealed class RequestIdentityDocument
    {
        public string SkillId { get; set; } = string.Empty;
        public string RevisionId { get; set; } = string.Empty;
        public string OperationId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public SkillScope Scope { get; set; }
        public string? TombstoneRevisionId { get; set; }
        public List<ManifestEntryDocument> Manifest { get; set; } = [];
    }

    private sealed class StateDocument
    {
        public int FormatVersion { get; set; }
        public List<StateOperationDocument> Operations { get; set; } = [];
    }

    private sealed class StateOperationDocument
    {
        public string OperationId { get; set; } = string.Empty;
        public string SkillId { get; set; } = string.Empty;
        public string RevisionId { get; set; } = string.Empty;
        public RevisionStoreOperationState State { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
    }
}
