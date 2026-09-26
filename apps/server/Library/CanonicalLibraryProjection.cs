using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Skillhold.Contracts;
using Skillhold.SyncCore;

namespace Skillhold.Server.Library;

internal sealed class CanonicalLibraryProjection(
    LibraryOptions options,
    LibraryDatabase database,
    IServiceProvider services) : IDisposable
{
    private const UnixFileMode DirectoryMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode FileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode ExecutableFileMode = FileMode | UnixFileMode.UserExecute;
    private const int MaximumDeleteReconciliationAttempts = 8;
    private readonly SemaphoreSlim projectionGate = new(1, 1);

    public async Task ApplyAsync(
        PortableSkillSnapshot snapshot,
        Guid operationId,
        CancellationToken cancellationToken)
    {
        var watcher = services.GetRequiredService<ICanonicalLibraryWatcher>();
        await projectionGate.WaitAsync(cancellationToken);
        var expectedWriteRegistered = false;
        var projectionApplied = false;
        try
        {
            if (!await IsCurrentCanonicalRevisionAsync(snapshot, cancellationToken))
            {
                return;
            }

            var previous = await ReadIdentityAsync(snapshot.SkillId.Value, cancellationToken);
            var directoryName = previous?.DirectoryName ?? DirectoryName(snapshot.Name, snapshot.SkillId.Value);
            var expected = ToWatcherSnapshot(directoryName, snapshot);
            watcher.RegisterExpectedWrite(CanonicalLibraryExpectedWrite.ForSnapshot(
                operationId,
                expected,
                snapshot.RevisionId.Value));
            expectedWriteRegistered = true;

            RejectReparseAncestors(options.CanonicalRoot);
            Directory.CreateDirectory(options.CanonicalRoot);
            RestrictDirectory(options.CanonicalRoot);
            var stagingRoot = Path.Combine(
                Path.GetDirectoryName(options.CanonicalRoot)!,
                $".{Path.GetFileName(options.CanonicalRoot)}-staging");
            Directory.CreateDirectory(stagingRoot);
            RestrictDirectory(stagingRoot);
            var stagePath = Path.Combine(stagingRoot, operationId.ToString("N"));
            if (Directory.Exists(stagePath))
            {
                Directory.Delete(stagePath, recursive: true);
            }

            Directory.CreateDirectory(stagePath);
            RestrictDirectory(stagePath);
            foreach (var file in snapshot.Files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var destination = Path.Combine(stagePath, file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                var parent = Path.GetDirectoryName(destination)!;
                Directory.CreateDirectory(parent);
                RestrictDirectory(parent);
                await File.WriteAllBytesAsync(destination, file.Content.ToArray(), cancellationToken);
                RestrictFile(destination, file.IsExecutable);
            }

            // Recheck after staging. A newer owner mutation may have committed
            // while these files were being prepared; its projection will run
            // after this gate, and this stale snapshot must leave the folder
            // untouched.
            var identityBeforeSwap = await ReadIdentityAsync(snapshot.SkillId.Value, cancellationToken);
            if (!await IsCurrentCanonicalRevisionAsync(snapshot, cancellationToken) ||
                previous != identityBeforeSwap)
            {
                Directory.Delete(stagePath, recursive: true);
                return;
            }

            var finalPath = Path.Combine(options.CanonicalRoot, directoryName);
            string? oldPath = null;
            if (Directory.Exists(finalPath))
            {
                if (previous is null)
                {
                    Directory.Delete(stagePath, recursive: true);
                    return;
                }

                oldPath = MoveToProjectionQuarantine(finalPath, operationId, "previous");
                if (!SnapshotMatches(oldPath, directoryName, previous!.ManifestHash))
                {
                    Directory.Move(oldPath, finalPath);
                    Directory.Delete(stagePath, recursive: true);
                    return;
                }
            }

            try
            {
                Directory.Move(stagePath, finalPath);
            }
            catch
            {
                if (oldPath is not null && Directory.Exists(oldPath) && !Directory.Exists(finalPath))
                {
                    Directory.Move(oldPath, finalPath);
                }

                throw;
            }

            if (oldPath is not null && Directory.Exists(oldPath))
            {
                if (!SnapshotMatches(oldPath, directoryName, previous!.ManifestHash))
                {
                    var rejectedPath = MoveToProjectionQuarantine(
                        finalPath,
                        operationId,
                        "rejected-projection");
                    try
                    {
                        Directory.Move(oldPath, finalPath);
                    }
                    catch
                    {
                        if (!Directory.Exists(finalPath) && Directory.Exists(rejectedPath))
                        {
                            Directory.Move(rejectedPath, finalPath);
                        }

                        throw;
                    }

                    return;
                }
            }

            try
            {
                await UpsertIdentityAsync(
                    snapshot.SkillId.Value,
                    directoryName,
                    expected.ContentHash,
                    cancellationToken);
            }
            catch (Exception identityException)
            {
                try
                {
                    RestoreProjectionAfterIdentityFailure(
                        finalPath,
                        oldPath,
                        directoryName,
                        expected.ContentHash,
                        operationId);
                }
                catch (Exception restoreException)
                {
                    throw new AggregateException(
                        "The projected folder could not be restored after its identity update failed.",
                        identityException,
                        restoreException);
                }

                throw;
            }

            projectionApplied = true;
            // Keep moved directories in the owner-only sibling quarantine. A
            // writer may still hold an open handle and modify their files
            // after any content-hash check; recovery must not prune these
            // backups until a safe retention policy exists.
        }
        finally
        {
            try
            {
                if (expectedWriteRegistered)
                {
                    watcher.CompleteExpectedWrite(operationId, projectionApplied);
                }
            }
            finally
            {
                projectionGate.Release();
            }
        }
    }

    private async Task<bool> IsCurrentCanonicalRevisionAsync(
        PortableSkillSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        var state = await ReadDeletionStateAsync(snapshot.SkillId.Value, cancellationToken);
        return state is { IsDeleted: false } && state.RevisionId == snapshot.RevisionId.Value;
    }

    public void Dispose() => projectionGate.Dispose();

    private void RestoreProjectionAfterIdentityFailure(
        string finalPath,
        string? oldPath,
        string directoryName,
        string expectedContentHash,
        Guid operationId)
    {
        if (!SnapshotMatches(finalPath, directoryName, expectedContentHash))
        {
            // Keep a folder that changed after the projection was installed.
            // The watcher can ingest it; any pre-projection backup remains
            // in the owner-only quarantine for recovery.
            return;
        }

        var rejectedPath = MoveToProjectionQuarantine(finalPath, operationId, "rollback-rejected");

        if (!SnapshotMatches(rejectedPath, directoryName, expectedContentHash))
        {
            if (!Directory.Exists(finalPath))
            {
                try
                {
                    Directory.Move(rejectedPath, finalPath);
                    return;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    if (!Directory.Exists(finalPath))
                    {
                        throw new IOException(
                            "The canonical folder changed during rollback. Its bytes were retained in owner-only " +
                            $"quarantine at '{rejectedPath}' because restoring it failed.",
                            exception);
                    }
                }
            }

            throw new IOException(
                "The canonical folder changed during rollback. Its bytes were retained in owner-only quarantine " +
                $"at '{rejectedPath}' because the canonical path was recreated.");
        }

        try
        {
            if (oldPath is not null && Directory.Exists(oldPath))
            {
                Directory.Move(oldPath, finalPath);
            }
        }
        catch
        {
            if (!Directory.Exists(finalPath) && Directory.Exists(rejectedPath))
            {
                Directory.Move(rejectedPath, finalPath);
            }

            throw;
        }

        // The moved projection can still receive writes through an open handle
        // after SnapshotMatches. Retain it in quarantine even after rollback.
    }

    public async Task DeleteAsync(Guid skillId, Guid operationId, CancellationToken cancellationToken)
    {
        await projectionGate.WaitAsync(cancellationToken);
        ICanonicalLibraryWatcher? watcher = null;
        var expectedWriteRegistered = false;
        try
        {
            var identity = await ReadIdentityAsync(skillId, cancellationToken);
            if (identity is null)
            {
                return;
            }

            var deletion = await ReadDeletionStateAsync(skillId, cancellationToken);
            if (deletion is null || !deletion.IsDeleted)
            {
                // A concurrent restore or publication won. Leave the projection
                // alone so a stale delete repair cannot remove its current bytes.
                return;
            }

            watcher = services.GetRequiredService<ICanonicalLibraryWatcher>();
            watcher.RegisterExpectedWrite(CanonicalLibraryExpectedWrite.ForDeletion(
                operationId,
                identity.DirectoryName,
                []));
            expectedWriteRegistered = true;

            var path = Path.Combine(options.CanonicalRoot, identity.DirectoryName);
            var quarantineRoot = QuarantineRoot();
            RejectReparseAncestors(quarantineRoot);
            Directory.CreateDirectory(quarantineRoot);
            RestrictDirectory(quarantineRoot);

            var quarantinePrefix = QuarantinePrefix(skillId, deletion.RevisionId);
            var processedFolders = new HashSet<string>(StringComparer.Ordinal);
            var quarantineSequence = 0;
            var directoryCycles = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++directoryCycles > MaximumDeleteReconciliationAttempts)
                {
                    if (!await IsCurrentDeletionAsync(skillId, deletion.RevisionId, cancellationToken))
                    {
                        return;
                    }

                    MoveCompetingFolderToQuarantine(
                        path,
                        quarantineRoot,
                        quarantinePrefix,
                        operationId,
                        ref quarantineSequence);
                    throw DeleteReconciliationPending();
                }

                if (Directory.Exists(path))
                {
                    if (!await IsCurrentDeletionAsync(skillId, deletion.RevisionId, cancellationToken))
                    {
                        return;
                    }

                    MoveCompetingFolderToQuarantine(
                        path,
                        quarantineRoot,
                        quarantinePrefix,
                        operationId,
                        ref quarantineSequence);
                }

                var quarantinedFolders = Directory
                    .GetDirectories(quarantineRoot, $"{quarantinePrefix}*")
                    .Where(candidate => !processedFolders.Contains(candidate))
                    .OrderBy(static candidate => candidate, StringComparer.Ordinal)
                    .ToArray();
                foreach (var candidate in quarantinedFolders)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var captured = false;
                    for (var attempt = 0; attempt < MaximumDeleteReconciliationAttempts; attempt++)
                    {
                        if (!TryIngestQuarantinedFolder(
                                candidate,
                                deletion.Name,
                                skillId,
                                out var localSnapshot))
                        {
                            if (!Directory.Exists(path))
                            {
                                if (!await IsCurrentDeletionAsync(
                                        skillId,
                                        deletion.RevisionId,
                                        cancellationToken))
                                {
                                    return;
                                }

                                RestoreQuarantineWhenPossible(candidate, path);
                                throw DeleteReconciliationPending();
                            }

                            // Keep an unrepresentable prior edit outside the
                            // watched root, then reconcile any newer directory
                            // the editor recreated at the original path.
                            processedFolders.Add(candidate);
                            captured = true;
                            break;
                        }

                        var localProjection = ToWatcherSnapshot(identity.DirectoryName, localSnapshot);
                        if (!SnapshotMatches(candidate, identity.DirectoryName, localProjection.ContentHash))
                        {
                            // The folder changed while its complete snapshot was read.
                            // Retry from the durable quarantine until one complete
                            // version can be represented by the conflict record.
                            await Task.Yield();
                            continue;
                        }

                        if (string.Equals(
                                localProjection.ContentHash,
                                identity.ManifestHash,
                                StringComparison.Ordinal))
                        {
                            // The atomic move detached the projection from the watched
                            // root. Its bytes still match the last published revision,
                            // so this is the owner's requested deletion.
                            if (!SnapshotMatches(candidate, identity.DirectoryName, identity.ManifestHash))
                            {
                                await Task.Yield();
                                continue;
                            }

                            // Retain even a matching snapshot in quarantine. A
                            // writer can still hold an open file handle after
                            // the atomic directory move, so recursive removal
                            // could discard bytes written after this scan.
                            processedFolders.Add(candidate);
                            captured = true;
                            break;
                        }

                        if (deletion.ParentRevisionId is not { } expectedBaseRevisionId)
                        {
                            // This cannot occur for a revisioned delete. Retain
                            // the bytes outside the watcher root if the database
                            // cannot identify the revision the local edit raced.
                            throw DeleteReconciliationPending();
                        }

                        await PublishDeleteConflictAsync(
                            skillId,
                            deletion.RevisionId,
                            expectedBaseRevisionId,
                            localSnapshot,
                            localProjection.ContentHash,
                            cancellationToken);
                        if (!await IsCurrentDeletionAsync(skillId, deletion.RevisionId, cancellationToken))
                        {
                            return;
                        }

                        if (SnapshotMatches(candidate, identity.DirectoryName, localProjection.ContentHash))
                        {
                            // Keep the raw folder beside its immutable incoming
                            // revision. The quarantine is outside the watched root.
                            processedFolders.Add(candidate);
                            captured = true;
                            break;
                        }

                        await Task.Yield();
                    }

                    if (!captured)
                    {
                        throw DeleteReconciliationPending();
                    }
                }

                if (!Directory.Exists(path) && !Directory
                        .GetDirectories(quarantineRoot, $"{quarantinePrefix}*")
                        .Any(candidate => !processedFolders.Contains(candidate)))
                {
                    var retainedQuarantines = Directory.GetDirectories(
                        quarantineRoot,
                        $"{quarantinePrefix}*");
                    if (retainedQuarantines.Length > 0)
                    {
                        break;
                    }

                    if (!await IsCurrentDeletionAsync(skillId, deletion.RevisionId, cancellationToken))
                    {
                        return;
                    }

                    await RemoveIdentityAsync(skillId, deletion.RevisionId, cancellationToken);
                    if (!await IsCurrentDeletionAsync(skillId, deletion.RevisionId, cancellationToken))
                    {
                        return;
                    }

                    if (!Directory.Exists(path))
                    {
                        break;
                    }

                    // Cover an editor recreating the folder between the last
                    // scan and identity removal. Re-register it so the next
                    // captured snapshot remains tied to this tombstone.
                    if (!await IsCurrentDeletionAsync(skillId, deletion.RevisionId, cancellationToken))
                    {
                        return;
                    }

                    await UpsertIdentityAsync(skillId, identity.DirectoryName, identity.ManifestHash, cancellationToken);
                }
            }
        }
        finally
        {
            try
            {
                if (expectedWriteRegistered)
                {
                    watcher!.CompleteExpectedWrite(operationId);
                }
            }
            finally
            {
                projectionGate.Release();
            }
        }
    }

    private async Task<bool> IsCurrentDeletionAsync(
        Guid skillId,
        Guid tombstoneRevisionId,
        CancellationToken cancellationToken)
    {
        var state = await ReadDeletionStateAsync(skillId, cancellationToken);
        return state is { IsDeleted: true } && state.RevisionId == tombstoneRevisionId;
    }

    private async Task<CanonicalIdentity?> ReadIdentityAsync(Guid skillId, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT directory_name, last_manifest_hash
              FROM canonical_identities
             WHERE skill_id = $skillId;
            """;
        command.Parameters.AddWithValue("$skillId", skillId.ToString("D"));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new(skillId, reader.GetString(0), reader.GetString(1))
            : null;
    }

    private async Task UpsertIdentityAsync(
        Guid skillId,
        string directoryName,
        string hash,
        CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO canonical_identities (
                skill_id, directory_name, last_manifest_hash, last_seen_at)
            VALUES ($skillId, $directoryName, $hash, $seenAt)
            ON CONFLICT(skill_id) DO UPDATE SET
                directory_name = excluded.directory_name,
                last_manifest_hash = excluded.last_manifest_hash,
                last_seen_at = excluded.last_seen_at;
            """;
        command.Parameters.AddWithValue("$skillId", skillId.ToString("D"));
        command.Parameters.AddWithValue("$directoryName", directoryName);
        command.Parameters.AddWithValue("$hash", hash);
        command.Parameters.AddWithValue("$seenAt", DateTimeOffset.UtcNow.ToString("O"));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task RemoveIdentityAsync(
        Guid skillId,
        Guid tombstoneRevisionId,
        CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            DELETE FROM canonical_identities
             WHERE skill_id = $skillId
               AND EXISTS (
                   SELECT 1
                     FROM skills
                    WHERE skill_id = $skillId
                      AND canonical_revision_id = $revisionId
                      AND is_deleted = 1);
            """;
        command.Parameters.AddWithValue("$skillId", skillId.ToString("D"));
        command.Parameters.AddWithValue("$revisionId", tombstoneRevisionId.ToString("D"));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task<ProjectionDeleteState?> ReadDeletionStateAsync(
        Guid skillId,
        CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT s.canonical_revision_id, s.is_deleted, r.parent_revision_id,
                   COALESCE(parent.name, r.name)
              FROM skills s
              JOIN skill_revisions r
                ON r.skill_id = s.skill_id
               AND r.revision_id = s.canonical_revision_id
              LEFT JOIN skill_revisions parent
                ON parent.skill_id = s.skill_id
               AND parent.revision_id = r.parent_revision_id
             WHERE s.skill_id = $skillId;
            """;
        command.Parameters.AddWithValue("$skillId", skillId.ToString("D"));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new(
                LibraryRepository.ReadGuid(reader, 0),
                reader.GetInt64(1) != 0,
                reader.IsDBNull(2) ? null : LibraryRepository.ReadGuid(reader, 2),
                reader.GetString(3))
            : null;
    }

    private bool TryIngestQuarantinedFolder(
        string path,
        string directoryName,
        Guid skillId,
        out PortableSkillSnapshot snapshot)
    {
        try
        {
            var loaded = PortableLibraryIngestor.IngestDirectory(
                path,
                directoryName,
                new SkillId(skillId),
                new RevisionId(Guid.NewGuid()),
                limits: PortableLimits());
            snapshot = loaded;
            return true;
        }
        catch (IOException)
        {
            snapshot = null!;
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            snapshot = null!;
            return false;
        }
        catch (PortableLibraryValidationException)
        {
            snapshot = null!;
            return false;
        }
    }

    private async Task PublishDeleteConflictAsync(
        Guid skillId,
        Guid tombstoneRevisionId,
        Guid expectedBaseRevisionId,
        PortableSkillSnapshot localSnapshot,
        string localContentHash,
        CancellationToken cancellationToken)
    {
        var operationId = DerivedGuid(
            "canonical-delete-local-edit",
            skillId.ToString("N"),
            tombstoneRevisionId.ToString("N"),
            localContentHash);
        var revisionId = DerivedGuid("revision", operationId.ToString("N"));
        var snapshot = PortableSkillSnapshot.Create(
            new SkillId(skillId),
            new RevisionId(revisionId),
            localSnapshot.Name,
            localSnapshot.Files,
            SkillScope.Shared,
            PortableLimits());
        var requestHash = LibraryContent.RequestHash(
            "canonical-delete-local-edit",
            new
            {
                skillId,
                tombstoneRevisionId,
                expectedBaseRevisionId,
                snapshot.ManifestJson,
            });
        var mutations = services.GetRequiredService<LibraryMutationStore>();
        var storage = services.GetRequiredService<ILibraryRevisionStorage>();
        var replay = await mutations.ReplayAsync(operationId, requestHash, cancellationToken);
        if (replay is null)
        {
            var storageKey = await storage.PrepareAsync(snapshot, operationId, cancellationToken);
            var prepared = new PreparedLibraryRevision(
                skillId,
                revisionId,
                operationId,
                snapshot.Name,
                snapshot.ManifestJson,
                storageKey,
                false,
                snapshot.Frontmatter?.Description,
                null,
                "canonical-delete-reconciliation",
                DateTimeOffset.UtcNow);
            replay = await mutations.PublishAsync(
                prepared,
                expectedBaseRevisionId,
                requestHash,
                "canonical-delete-reconciliation",
                cancellationToken);
        }

        await storage.MarkDatabaseCommittedAsync(operationId, cancellationToken);
        await storage.AcknowledgeAsync(operationId, cancellationToken);
        await mutations.AcknowledgeJournalAsync(operationId, cancellationToken);
    }

    private PortableLibraryLimits PortableLimits() => new()
    {
        MaxFileCount = options.MaximumFileCount,
        MaxFileBytes = options.MaximumFileBytes,
        MaxTotalBytes = options.MaximumTotalBytes,
    };

    private string MoveToProjectionQuarantine(string path, Guid operationId, string purpose)
    {
        RejectReparseAncestors(path);
        var quarantineRoot = Path.Combine(
            Path.GetDirectoryName(options.CanonicalRoot)!,
            $".{Path.GetFileName(options.CanonicalRoot)}-projection-quarantine");
        RejectReparseAncestors(quarantineRoot);
        Directory.CreateDirectory(quarantineRoot);
        RestrictDirectory(quarantineRoot);

        while (true)
        {
            var retainedPath = Path.Combine(
                quarantineRoot,
                $"{operationId:N}-{purpose}-{Guid.NewGuid():N}");
            if (Directory.Exists(retainedPath) || File.Exists(retainedPath))
            {
                continue;
            }

            try
            {
                Directory.Move(path, retainedPath);
            }
            catch (IOException) when (Directory.Exists(retainedPath) || File.Exists(retainedPath))
            {
                // A concurrent process selected the same random destination.
                // Keep the source and retry with a fresh unique name.
                continue;
            }

            RestrictDirectory(retainedPath);
            return retainedPath;
        }
    }

    private string QuarantineRoot() => Path.Combine(
        Path.GetDirectoryName(options.CanonicalRoot)!,
        $".{Path.GetFileName(options.CanonicalRoot)}-delete-quarantine");

    private static string QuarantinePrefix(Guid skillId, Guid tombstoneRevisionId) =>
        $"{skillId:N}-{tombstoneRevisionId:N}";

    private static void MoveCompetingFolderToQuarantine(
        string path,
        string quarantineRoot,
        string quarantinePrefix,
        Guid operationId,
        ref int sequence)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        var quarantineName = quarantinePrefix;
        var quarantinePath = Path.Combine(quarantineRoot, quarantineName);
        while (Directory.Exists(quarantinePath))
        {
            quarantineName = $"{quarantinePrefix}-{operationId:N}-{sequence++}";
            quarantinePath = Path.Combine(quarantineRoot, quarantineName);
        }

        Directory.Move(path, quarantinePath);
        RestrictDirectory(quarantinePath);
    }

    private static LibraryException DeleteReconciliationPending() => new(
        409,
        "canonical_delete_reconciliation_pending",
        "The folder changed while deletion was being reconciled. Its bytes were preserved in the server quarantine; retry after the local editor finishes.");

    private static Guid DerivedGuid(params string[] components)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0', components)));
        var result = new Guid(bytes.AsSpan(0, 16));
        return result == Guid.Empty ? new Guid(bytes.AsSpan(16, 16)) : result;
    }

    private static void RestoreQuarantineWhenPossible(string quarantinePath, string canonicalPath)
    {
        if (!Directory.Exists(quarantinePath) || Directory.Exists(canonicalPath))
        {
            return;
        }

        Directory.Move(quarantinePath, canonicalPath);
    }

    private static CanonicalLibraryFolderSnapshot ToWatcherSnapshot(
        string directoryName,
        PortableSkillSnapshot snapshot) =>
        CanonicalLibraryFolderSnapshot.Create(
            directoryName,
            snapshot.Files.Select(file => new CanonicalLibraryFileSnapshot(
                $"{directoryName}/{file.RelativePath}",
                file.Sha256,
                file.SizeBytes,
                file.IsExecutable && !OperatingSystem.IsWindows(),
                file.GetContentCopy())));

    private bool SnapshotMatches(string path, string directoryName, string expectedHash)
    {
        try
        {
            var snapshot = PortableLibraryIngestor.IngestDirectory(
                path,
                directoryName,
                limits: new PortableLibraryLimits
                {
                    MaxFileCount = options.MaximumFileCount,
                    MaxFileBytes = options.MaximumFileBytes,
                    MaxTotalBytes = options.MaximumTotalBytes,
                });
            return string.Equals(
                ToWatcherSnapshot(directoryName, snapshot).ContentHash,
                expectedHash,
                StringComparison.Ordinal);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (PortableLibraryValidationException)
        {
            return false;
        }
    }

    private static void RejectReparseAncestors(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var root = Path.GetPathRoot(fullPath) ??
            throw new InvalidOperationException("The canonical library root is invalid.");
        var current = root;
        var relative = Path.GetRelativePath(root, fullPath);
        foreach (var segment in relative.Split(
                     [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (Directory.Exists(current) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidOperationException(
                    "The canonical library root cannot cross a symlink or reparse point.");
            }
        }
    }

    private static string DirectoryName(string name, Guid skillId)
    {
        var slug = new string(name
            .Normalize(NormalizationForm.FormC)
            .Select(character => char.IsLetterOrDigit(character) || character is '-' or '_'
                ? character
                : '-')
            .Take(80)
            .ToArray())
            .Trim('-', '_', '.', ' ');
        return $"{(slug.Length == 0 ? "skill" : slug)}--{skillId:N}";
    }

    private static void RestrictDirectory(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, DirectoryMode);
        }
    }

    private static void RestrictFile(string path, bool executable)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, executable ? ExecutableFileMode : FileMode);
        }
    }

    private sealed record ProjectionDeleteState(
        Guid RevisionId,
        bool IsDeleted,
        Guid? ParentRevisionId,
        string Name);
}
