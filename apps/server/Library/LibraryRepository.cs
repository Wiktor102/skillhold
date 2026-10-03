using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Skillhold.Contracts;
using Skillhold.Contracts.Transport;

namespace Skillhold.Server.Library;

internal sealed class LibraryRepository(LibraryDatabase database)
{
    public async Task<LibraryListResponse> ListAsync(
        string? search,
        bool includeDeleted,
        CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT s.skill_id, s.name, s.canonical_revision_id, s.is_deleted,
                   s.updated_at, r.description, s.validation_status
              FROM skills s
              JOIN skill_revisions r ON r.revision_id = s.canonical_revision_id
             WHERE ($includeDeleted = 1 OR s.is_deleted = 0)
               AND ($search IS NULL OR instr(lower(s.name), lower($search)) > 0)
             ORDER BY lower(s.name), s.skill_id;
            """;
        command.Parameters.AddWithValue("$includeDeleted", includeDeleted ? 1 : 0);
        command.Parameters.AddWithValue(
            "$search",
            string.IsNullOrWhiteSpace(search) ? DBNull.Value : search.Trim());
        var skills = new List<LibrarySkillSummary>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            skills.Add(ReadSummary(reader));
        }

        return new(skills);
    }

    public async Task<LibrarySkillDetail> GetAsync(Guid skillId, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT s.skill_id, s.name, s.canonical_revision_id, s.is_deleted,
                   s.updated_at, r.description, s.validation_status,
                   r.manifest_json, r.provenance
              FROM skills s
              JOIN skill_revisions r ON r.revision_id = s.canonical_revision_id
             WHERE s.skill_id = $skillId;
            """;
        command.Parameters.AddWithValue("$skillId", skillId.ToString("D"));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw NotFound("skill_not_found", "The skill was not found.");
        }

        var files = ReadManifest(reader.GetString(7));
        return new(
            ReadSummary(reader),
            files.Select(static file => new LibraryFileEntry(
                file.RelativePath,
                file.Sha256,
                file.SizeBytes,
                file.IsExecutable)).ToArray(),
            reader.IsDBNull(8) ? null : reader.GetString(8));
    }

    public async Task<LibraryHistoryResponse> HistoryAsync(
        Guid skillId,
        CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using (var exists = connection.CreateCommand())
        {
            exists.CommandText = "SELECT 1 FROM skills WHERE skill_id = $skillId;";
            exists.Parameters.AddWithValue("$skillId", skillId.ToString("D"));
            if (await exists.ExecuteScalarAsync(cancellationToken) is null)
            {
                throw NotFound("skill_not_found", "The skill was not found.");
            }
        }

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT revision_id, parent_revision_id, name, is_tombstone,
                   created_at, operation_id, source
              FROM skill_revisions
             WHERE skill_id = $skillId
             ORDER BY created_at DESC, revision_id DESC;
            """;
        command.Parameters.AddWithValue("$skillId", skillId.ToString("D"));
        var revisions = new List<LibraryRevisionSummary>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            revisions.Add(new(
                ReadGuid(reader, 0),
                reader.IsDBNull(1) ? null : ReadGuid(reader, 1),
                reader.GetString(2),
                reader.GetInt64(3) != 0,
                ReadTimestamp(reader, 4),
                ReadGuid(reader, 5),
                reader.GetString(6)));
        }

        return new(skillId, revisions);
    }

    public async Task<LibraryConflictListResponse> ListConflictsAsync(
        bool includeResolved,
        CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT conflict_id, skill_id, canonical_revision_id, incoming_revision_id,
                   expected_base_revision_id, created_at, status
              FROM library_conflicts
             WHERE ($includeResolved = 1 OR status = 'open')
             ORDER BY created_at DESC;
            """;
        command.Parameters.AddWithValue("$includeResolved", includeResolved ? 1 : 0);
        var conflicts = new List<LibraryConflictResponse>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            conflicts.Add(new(
                ReadGuid(reader, 0),
                ReadGuid(reader, 1),
                ReadGuid(reader, 2),
                ReadGuid(reader, 3),
                ReadGuid(reader, 4),
                ReadTimestamp(reader, 5),
                reader.GetString(6)));
        }

        return new(conflicts);
    }

    public async Task<LibraryChangeListResponse> ListChangesAsync(
        long after,
        int limit,
        CancellationToken cancellationToken,
        bool recent = false)
    {
        if (after < 0 || limit is < 1 or > 500)
        {
            throw new LibraryException(400, "invalid_cursor", "The cursor must be non-negative and the limit must be between 1 and 500.");
        }

        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $$"""
            SELECT c.cursor, c.event_id, c.kind, c.skill_id, c.revision_id, c.operation_id,
                   c.committed_at, c.conflict_id, r.source
              FROM library_change_log c
              LEFT JOIN skill_revisions r ON r.revision_id = c.revision_id
             WHERE c.cursor > $after
             ORDER BY c.cursor {{(recent ? "DESC" : "ASC")}}
             LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$after", after);
        command.Parameters.AddWithValue("$limit", limit);
        var changes = new List<LibraryChange>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            changes.Add(new(
                reader.GetInt64(0),
                ReadGuid(reader, 1),
                reader.GetString(2),
                ReadGuid(reader, 3),
                ReadGuid(reader, 4),
                ReadGuid(reader, 5),
                ReadTimestamp(reader, 6),
                reader.IsDBNull(7) ? null : ReadGuid(reader, 7),
                reader.IsDBNull(8) ? null : reader.GetString(8)));
        }

        if (recent) changes.Reverse();
        return new(changes.Count == 0 ? after : changes[^1].Cursor, changes);
    }

    public async Task<StoredRevision> GetRevisionAsync(
        Guid skillId,
        Guid? revisionId,
        bool allowTombstone,
        CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT r.revision_id, r.skill_id, r.parent_revision_id, r.operation_id,
                   r.name, r.manifest_json, r.storage_key, r.is_tombstone,
                   r.description, r.provenance, r.source, r.created_at
              FROM skill_revisions r
              JOIN skills s ON s.skill_id = r.skill_id
             WHERE r.skill_id = $skillId
               AND r.revision_id = COALESCE($revisionId, s.canonical_revision_id);
            """;
        command.Parameters.AddWithValue("$skillId", skillId.ToString("D"));
        command.Parameters.AddWithValue(
            "$revisionId",
            revisionId is null ? DBNull.Value : revisionId.Value.ToString("D"));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw NotFound("revision_not_found", "The requested skill revision was not found.");
        }

        var revision = new StoredRevision(
            ReadGuid(reader, 0),
            ReadGuid(reader, 1),
            reader.IsDBNull(2) ? null : ReadGuid(reader, 2),
            ReadGuid(reader, 3),
            reader.GetString(4),
            ReadManifest(reader.GetString(5)),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.GetInt64(7) != 0,
            reader.IsDBNull(8) ? null : reader.GetString(8),
            reader.IsDBNull(9) ? null : reader.GetString(9),
            reader.GetString(10),
            ReadTimestamp(reader, 11));
        if (revision.IsTombstone && !allowTombstone)
        {
            throw new LibraryException(410, "skill_deleted", "The requested skill revision is a tombstone.");
        }

        return revision;
    }

    private static LibrarySkillSummary ReadSummary(SqliteDataReader reader) => new(
        ReadGuid(reader, 0),
        reader.GetString(1),
        ReadGuid(reader, 2),
        reader.GetInt64(3) != 0,
        ReadTimestamp(reader, 4),
        reader.IsDBNull(5) ? null : reader.GetString(5),
        reader.GetString(6));

    internal static IReadOnlyList<SkillFileManifestEntry> ReadManifest(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("files", out var files) ||
            files.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("A stored revision manifest has no file list.");
        }

        var result = new List<SkillFileManifestEntry>();
        foreach (var file in files.EnumerateArray())
        {
            result.Add(new(
                file.GetProperty("relativePath").GetString() ??
                    throw new InvalidDataException("A stored manifest path is invalid."),
                file.GetProperty("sha256").GetString() ??
                    throw new InvalidDataException("A stored manifest hash is invalid."),
                file.GetProperty("sizeBytes").GetInt64(),
                file.GetProperty("isExecutable").GetBoolean()));
        }

        return result;
    }

    internal static Guid ReadGuid(SqliteDataReader reader, int ordinal) =>
        Guid.ParseExact(reader.GetString(ordinal), "D");

    internal static DateTimeOffset ReadTimestamp(SqliteDataReader reader, int ordinal) =>
        DateTimeOffset.Parse(
            reader.GetString(ordinal),
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind);

    private static LibraryException NotFound(string code, string message) => new(404, code, message);
}

internal sealed record StoredRevision(
    Guid RevisionId,
    Guid SkillId,
    Guid? ParentRevisionId,
    Guid OperationId,
    string Name,
    IReadOnlyList<SkillFileManifestEntry> Manifest,
    string? StorageKey,
    bool IsTombstone,
    string? Description,
    string? Provenance,
    string Source,
    DateTimeOffset CreatedAt);
