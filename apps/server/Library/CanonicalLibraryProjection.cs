using System.Text;
using Microsoft.Extensions.DependencyInjection;
using SkillSync.SyncCore;

namespace SkillSync.Server.Library;

internal sealed class CanonicalLibraryProjection(
    LibraryOptions options,
    LibraryDatabase database,
    IServiceProvider services)
{
    private const UnixFileMode DirectoryMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode FileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode ExecutableFileMode = FileMode | UnixFileMode.UserExecute;

    public async Task ApplyAsync(
        PortableSkillSnapshot snapshot,
        Guid operationId,
        CancellationToken cancellationToken)
    {
        var watcher = services.GetRequiredService<ICanonicalLibraryWatcher>();
        var previous = await ReadIdentityAsync(snapshot.SkillId.Value, cancellationToken);
        var directoryName = previous?.DirectoryName ?? DirectoryName(snapshot.Name, snapshot.SkillId.Value);
        var expected = ToWatcherSnapshot(directoryName, snapshot);
        watcher.RegisterExpectedWrite(CanonicalLibraryExpectedWrite.ForSnapshot(operationId, expected));

        try
        {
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

            var finalPath = Path.Combine(options.CanonicalRoot, directoryName);
            string? oldPath = null;
            if (Directory.Exists(finalPath))
            {
                if (previous is null)
                {
                    Directory.Delete(stagePath, recursive: true);
                    return;
                }

                oldPath = Path.Combine(stagingRoot, $"old-{operationId:N}");
                if (Directory.Exists(oldPath))
                {
                    Directory.Delete(oldPath, recursive: true);
                }

                Directory.Move(finalPath, oldPath);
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
                    var rejectedPath = Path.Combine(stagingRoot, $"rejected-{operationId:N}");
                    Directory.Move(finalPath, rejectedPath);
                    Directory.Move(oldPath, finalPath);
                    Directory.Delete(rejectedPath, recursive: true);
                    return;
                }
            }

            await UpsertIdentityAsync(
                snapshot.SkillId.Value,
                directoryName,
                expected.ContentHash,
                cancellationToken);
            if (oldPath is not null && Directory.Exists(oldPath))
            {
                try
                {
                    Directory.Delete(oldPath, recursive: true);
                }
                catch (IOException)
                {
                    // Recovery can prune an owner-only backup after open file handles close.
                }
                catch (UnauthorizedAccessException)
                {
                    // Keep the applied projection authoritative and retain the backup for recovery.
                }
            }
        }
        finally
        {
            watcher.CompleteExpectedWrite(operationId);
        }
    }

    public async Task DeleteAsync(Guid skillId, Guid operationId, CancellationToken cancellationToken)
    {
        var identity = await ReadIdentityAsync(skillId, cancellationToken);
        if (identity is null)
        {
            return;
        }

        var watcher = services.GetRequiredService<ICanonicalLibraryWatcher>();
        watcher.RegisterExpectedWrite(CanonicalLibraryExpectedWrite.ForDeletion(
            operationId,
            identity.DirectoryName,
            []));
        try
        {
            var path = Path.Combine(options.CanonicalRoot, identity.DirectoryName);
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }

            await using var connection = await database.OpenConnectionAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM canonical_identities WHERE skill_id = $skillId;";
            command.Parameters.AddWithValue("$skillId", skillId.ToString("D"));
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            watcher.CompleteExpectedWrite(operationId);
        }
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

    private static CanonicalLibraryFolderSnapshot ToWatcherSnapshot(
        string directoryName,
        PortableSkillSnapshot snapshot) =>
        CanonicalLibraryFolderSnapshot.Create(
            directoryName,
            snapshot.Files.Select(file => new CanonicalLibraryFileSnapshot(
                $"{directoryName}/{file.RelativePath}",
                file.Sha256,
                file.SizeBytes,
                file.IsExecutable,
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
}
