using Microsoft.Data.Sqlite;
using SkillSync.Contracts.Transport;

namespace SkillSync.Server.Library;

internal sealed class CanonicalLibraryPublisher(
    LibraryService library,
    LibraryMutationStore mutations,
    LibraryDatabase database) : ICanonicalLibraryChangePublisher
{
    public async ValueTask PublishAsync(
        CanonicalLibraryExternalChange change,
        CancellationToken cancellationToken)
    {
        var identity = await FindIdentityAsync(
            change.PreviousRelativePath ?? change.RelativePath,
            cancellationToken);
        if (change.Kind == CanonicalLibraryChangeKind.Deleted)
        {
            if (identity is null)
            {
                return;
            }

            var current = await mutations.GetCurrentAsync(identity.SkillId, cancellationToken);
            if (current is null || current.Value.IsDeleted)
            {
                return;
            }

            var result = await library.DeleteAsync(
                identity.SkillId,
                new DeleteSkillRequest(change.ChangeId, current.Value.RevisionId),
                cancellationToken);
            if (result.Outcome == "published")
            {
                await RemoveIdentityAsync(identity.SkillId, cancellationToken);
                return;
            }

            throw new CanonicalLibraryPublishConflictException(identity.SkillId, result.ConflictId);
        }

        var snapshot = change.Snapshot ?? throw new InvalidOperationException("A folder change requires a snapshot.");
        if (identity is not null &&
            string.Equals(identity.DirectoryName, change.RelativePath, StringComparison.Ordinal) &&
            string.Equals(identity.ManifestHash, snapshot.ContentHash, StringComparison.Ordinal))
        {
            return;
        }

        var files = ToInputs(snapshot);
        LibraryMutationResponse response;
        Guid skillId;
        if (identity is null)
        {
            response = await library.CreateAsync(
                new CreateSkillRequest(change.ChangeId, FolderName(change.RelativePath), files, "canonical-directory"),
                "external-directory",
                cancellationToken);
            skillId = response.SkillId;
        }
        else
        {
            skillId = identity.SkillId;
            var current = await mutations.GetCurrentAsync(skillId, cancellationToken) ??
                throw new InvalidDataException("A canonical identity refers to a missing skill.");
            response = await library.PublishAsync(
                skillId,
                new PublishSkillRevisionRequest(
                    change.ChangeId,
                    current.RevisionId,
                    FolderName(change.RelativePath),
                    files,
                    "canonical-directory"),
                "external-directory",
                cancellationToken);
        }

        if (response.Outcome == "published")
        {
            await UpsertIdentityAsync(
                skillId,
                change.RelativePath,
                snapshot.ContentHash,
                change.ObservedAt,
                cancellationToken);
            return;
        }

        throw new CanonicalLibraryPublishConflictException(skillId, response.ConflictId);
    }

    private static LibraryFileInput[] ToInputs(CanonicalLibraryFolderSnapshot snapshot)
    {
        var prefix = snapshot.RelativePath + "/";
        return snapshot.Files.Select(file =>
        {
            var relative = file.RelativePath.StartsWith(prefix, StringComparison.Ordinal)
                ? file.RelativePath[prefix.Length..]
                : file.RelativePath;
            return new LibraryFileInput(relative, Convert.ToBase64String(file.Content), file.IsExecutable);
        }).ToArray();
    }

    private async Task<CanonicalIdentity?> FindIdentityAsync(
        string directoryName,
        CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT skill_id, directory_name, last_manifest_hash
              FROM canonical_identities
             WHERE directory_name = $directoryName;
            """;
        command.Parameters.AddWithValue("$directoryName", directoryName);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new(
                LibraryRepository.ReadGuid(reader, 0),
                reader.GetString(1),
                reader.GetString(2))
            : null;
    }

    private async Task UpsertIdentityAsync(
        Guid skillId,
        string directoryName,
        string hash,
        DateTimeOffset observedAt,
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
        command.Parameters.AddWithValue("$seenAt", observedAt.ToUniversalTime().ToString("O"));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task RemoveIdentityAsync(Guid skillId, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM canonical_identities WHERE skill_id = $skillId;";
        command.Parameters.AddWithValue("$skillId", skillId.ToString("D"));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static string FolderName(string relativePath) =>
        relativePath.Replace('/', Path.DirectorySeparatorChar).Split(Path.DirectorySeparatorChar)[^1];
}

internal sealed record CanonicalIdentity(Guid SkillId, string DirectoryName, string ManifestHash);

internal sealed class CanonicalLibraryPublishConflictException(Guid skillId, Guid? conflictId)
    : InvalidOperationException("The external canonical-folder change was retained as a library conflict.")
{
    public Guid SkillId { get; } = skillId;

    public Guid? ConflictId { get; } = conflictId;
}
