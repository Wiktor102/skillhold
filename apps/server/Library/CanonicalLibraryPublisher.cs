using Microsoft.Data.Sqlite;
using Skillhold.Contracts.Transport;

namespace Skillhold.Server.Library;

internal sealed class CanonicalLibraryPublisher(
    LibraryService library,
    LibraryMutationStore mutations,
    LibraryDatabase database,
    ILibraryRevisionStorage storage) : ICanonicalLibraryRevisionAwareChangePublisher
{
    public async ValueTask PublishAsync(
        CanonicalLibraryExternalChange change,
        CancellationToken cancellationToken)
    {
        _ = await PublishWithRevisionAsync(change, cancellationToken);
    }

    public async ValueTask<Guid?> PublishWithRevisionAsync(
        CanonicalLibraryExternalChange change,
        CancellationToken cancellationToken)
    {
        var identity = await FindIdentityAsync(
            change.PreviousRelativePath ?? change.RelativePath,
            cancellationToken);
        if (change.Kind == CanonicalLibraryChangeKind.Deleted)
        {
            var skillId = identity?.SkillId;
            if (skillId is null && change.ExpectedBaseRevisionId is { } deletedBaseRevisionId)
            {
                skillId = await FindSkillIdForRevisionAsync(deletedBaseRevisionId, cancellationToken);
                if (skillId is null)
                {
                    throw new InvalidDataException("The expected base revision for an external deletion was not found.");
                }
            }

            if (skillId is null)
            {
                return null;
            }

            var expectedBaseRevisionId = RequireExpectedBaseRevision(change);
            var current = await mutations.GetCurrentAsync(skillId.Value, cancellationToken);
            if (current is null)
            {
                throw new InvalidDataException("A canonical identity refers to a missing skill.");
            }

            var operationId = OperationIdFor(change, expectedBaseRevisionId);
            var result = await library.DeleteAsync(
                skillId.Value,
                new DeleteSkillRequest(operationId, expectedBaseRevisionId),
                "external-directory",
                cancellationToken);
            if (result.Outcome == "published")
            {
                await RemoveIdentityAsync(skillId.Value, cancellationToken);
                return result.RevisionId;
            }

            throw new CanonicalLibraryPublishConflictException(skillId.Value, result.ConflictId);
        }

        var snapshot = change.Snapshot ?? throw new InvalidOperationException("A folder change requires a snapshot.");
        var files = ToInputs(snapshot);
        if (identity is null)
        {
            if (change.ExpectedBaseRevisionId is { } expectedBaseRevisionId)
            {
                var skillId = await FindSkillIdForRevisionAsync(expectedBaseRevisionId, cancellationToken) ??
                    throw new InvalidDataException("The expected base revision for an external change was not found.");
                var current = await mutations.GetCurrentAsync(skillId, cancellationToken) ??
                    throw new InvalidDataException("An expected base revision refers to a missing skill.");

                if (current.IsDeleted && current.RevisionId == expectedBaseRevisionId)
                {
                    return await CreateOrReplayAsync(
                        change,
                        files,
                        cancellationToken,
                        current.RevisionId);
                }

                return await PublishExistingAsync(skillId, current, change, files, cancellationToken);
            }

            return await CreateOrReplayAsync(change, files, cancellationToken);
        }

        var currentSkill = await mutations.GetCurrentAsync(identity.SkillId, cancellationToken);
        if (currentSkill is null)
        {
            throw new InvalidDataException("A canonical identity refers to a missing skill.");
        }

        if (currentSkill.Value.IsDeleted)
        {
            var expectedBaseRevisionId = RequireExpectedBaseRevision(change);
            if (currentSkill.Value.RevisionId == expectedBaseRevisionId)
            {
                await RemoveIdentityAsync(identity.SkillId, cancellationToken);
                return await CreateOrReplayAsync(
                    change,
                    files,
                    cancellationToken,
                    currentSkill.Value.RevisionId);
            }
        }

        return await PublishExistingAsync(identity.SkillId, currentSkill.Value, change, files, cancellationToken);
    }

    private async Task<Guid?> PublishExistingAsync(
        Guid skillId,
        CurrentSkill currentSkill,
        CanonicalLibraryExternalChange change,
        LibraryFileInput[] files,
        CancellationToken cancellationToken)
    {
        var snapshot = change.Snapshot ?? throw new InvalidOperationException("A folder change requires a snapshot.");
        if (!currentSkill.IsDeleted &&
            (change.ExpectedBaseRevisionId is null ||
             currentSkill.RevisionId == change.ExpectedBaseRevisionId.Value) &&
            await IsAlreadyAppliedAsync(
                skillId,
                currentSkill,
                change.RelativePath,
                snapshot,
                cancellationToken))
        {
            await UpsertIdentityAsync(
                skillId,
                change.RelativePath,
                snapshot.ContentHash,
                change.ObservedAt,
                cancellationToken);
            return currentSkill.RevisionId;
        }

        var expectedBaseRevisionId = RequireExpectedBaseRevision(change);
        var operationIdForRevision = OperationIdFor(change, expectedBaseRevisionId);
        var response = await library.PublishAsync(
            skillId,
            new PublishSkillRevisionRequest(
                operationIdForRevision,
                expectedBaseRevisionId,
                FolderName(change.RelativePath),
                files,
                "canonical-directory"),
            "external-directory",
            cancellationToken);

        if (response.Outcome == "published")
        {
            await UpsertIdentityAsync(
                skillId,
                change.RelativePath,
                snapshot.ContentHash,
                change.ObservedAt,
                cancellationToken);
            return response.RevisionId;
        }

        throw new CanonicalLibraryPublishConflictException(skillId, response.ConflictId);
    }

    private async Task<Guid?> CreateOrReplayAsync(
        CanonicalLibraryExternalChange change,
        LibraryFileInput[] files,
        CancellationToken cancellationToken,
        Guid? tombstoneRevisionId = null)
    {
        var snapshot = change.Snapshot ?? throw new InvalidOperationException("A folder change requires a snapshot.");
        var operationId = tombstoneRevisionId is { } revisionId
            ? OperationIdFor(change, revisionId)
            : change.ChangeId;
        var seenOperationIds = new HashSet<Guid>();
        while (seenOperationIds.Add(operationId))
        {
            var response = await library.CreateAsync(
                new CreateSkillRequest(
                    operationId,
                    FolderName(change.RelativePath),
                    files,
                    "canonical-directory"),
                "external-directory",
                cancellationToken);
            if (response.Outcome != "published")
            {
                throw new CanonicalLibraryPublishConflictException(response.SkillId, response.ConflictId);
            }

            var current = await mutations.GetCurrentAsync(response.SkillId, cancellationToken) ??
                throw new InvalidDataException("A create operation refers to a missing skill.");
            if (!current.IsDeleted && await IsAlreadyAppliedAsync(
                    response.SkillId,
                    current,
                    change.RelativePath,
                    snapshot,
                    cancellationToken))
            {
                await UpsertIdentityAsync(
                    response.SkillId,
                    change.RelativePath,
                    snapshot.ContentHash,
                    change.ObservedAt,
                    cancellationToken);
                return current.RevisionId;
            }

            // The original create was accepted for a skill that has since
            // been renamed, edited or deleted. Deriving the next operation
            // from its current revision keeps retries stable while allowing a
            // reused path to create a distinct skill.
            operationId = OperationIdFor(change, current.RevisionId);
        }

        throw new InvalidOperationException("A stable create operation id resolved to a repeated current revision.");
    }

    private static Guid RequireExpectedBaseRevision(CanonicalLibraryExternalChange change) =>
        change.ExpectedBaseRevisionId ??
        throw new InvalidDataException("An external change to an existing canonical folder has no expected base revision.");

    private async Task<Guid?> FindSkillIdForRevisionAsync(
        Guid revisionId,
        CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT skill_id FROM skill_revisions WHERE revision_id = $revisionId;";
        command.Parameters.AddWithValue("$revisionId", revisionId.ToString("D"));
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is string skillId ? Guid.Parse(skillId) : null;
    }

    private async Task<bool> IsAlreadyAppliedAsync(
        Guid skillId,
        CurrentSkill currentSkill,
        string relativePath,
        CanonicalLibraryFolderSnapshot expectedSnapshot,
        CancellationToken cancellationToken)
    {
        if (currentSkill.IsDeleted ||
            !string.Equals(currentSkill.Name, FolderName(relativePath), StringComparison.Ordinal))
        {
            return false;
        }

        var stored = await storage.ReadAsync(skillId, currentSkill.RevisionId, cancellationToken);
        var storedSnapshot = CanonicalLibraryFolderSnapshot.Create(
            relativePath,
            stored.Files.Select(file => new CanonicalLibraryFileSnapshot(
                $"{relativePath}/{file.RelativePath}",
                file.Sha256,
                file.SizeBytes,
                file.IsExecutable && !OperatingSystem.IsWindows(),
                file.GetContentCopy())));
        return string.Equals(storedSnapshot.ContentHash, expectedSnapshot.ContentHash, StringComparison.Ordinal);
    }

    private static Guid OperationIdFor(
        CanonicalLibraryExternalChange change,
        Guid expectedBaseRevisionId) =>
        CanonicalLibraryFingerprint.ForExternalChange(
            expectedBaseRevisionId,
            change.Kind,
            change.PreviousRelativePath,
            change.RelativePath,
            change.Snapshot?.ContentHash);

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
