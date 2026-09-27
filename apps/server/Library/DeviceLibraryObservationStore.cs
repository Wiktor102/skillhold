using Microsoft.Data.Sqlite;
using Skillhold.Contracts.Transport;

namespace Skillhold.Server.Library;

internal sealed class DeviceLibraryObservationStore(
    LibraryDatabase database,
    TimeProvider timeProvider)
{
    private static readonly HashSet<string> AllowedStatuses =
        new(StringComparer.Ordinal) { "pending", "syncing", "applied", "conflict", "failed" };

    public async Task RecordAsync(
        Guid deviceId,
        DeviceLibraryAcknowledgementRequest request,
        CancellationToken cancellationToken)
    {
        if (request.OperationId == Guid.Empty || request.SkillId == Guid.Empty)
        {
            throw new LibraryException(400, "invalid_acknowledgement", "Operation and skill IDs are required.");
        }

        if (!AllowedStatuses.Contains(request.Status))
        {
            throw new LibraryException(400, "invalid_sync_status", "The sync status is not supported.");
        }

        if (request.ErrorCode?.Length > 128 || request.ErrorMessage?.Length > 2_000)
        {
            throw new LibraryException(400, "invalid_acknowledgement", "The sync error detail is too long.");
        }

        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        Guid? existingOperationId = null;
        string? existingStatus = null;
        await using (var existing = connection.CreateCommand())
        {
            existing.Transaction = (SqliteTransaction)transaction;
            existing.CommandText = """
                SELECT acknowledged_operation_id, status
                  FROM device_skill_observations
                 WHERE device_id = $deviceId AND skill_id = $skillId;
                """;
            existing.Parameters.AddWithValue("$deviceId", deviceId.ToString("D"));
            existing.Parameters.AddWithValue("$skillId", request.SkillId.ToString("D"));
            await using var reader = await existing.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                existingOperationId = reader.IsDBNull(0) ? null : Guid.Parse(reader.GetString(0));
                existingStatus = reader.GetString(1);
            }
        }

        if (existingOperationId is { } priorOperationId)
        {
            var incomingCursor = await ReadOperationCursorAsync(
                connection,
                (SqliteTransaction)transaction,
                request.OperationId,
                cancellationToken);
            if (incomingCursor == 0 && request.LocalStoredRevisionId is { } localRevisionId)
            {
                incomingCursor = await ReadRevisionCursorAsync(
                    connection,
                    (SqliteTransaction)transaction,
                    localRevisionId,
                    cancellationToken);
            }

            var existingCursor = await ReadOperationCursorAsync(
                connection,
                (SqliteTransaction)transaction,
                priorOperationId,
                cancellationToken);
            if (incomingCursor < existingCursor ||
                (request.OperationId == priorOperationId &&
                 StatusRank(request.Status) < StatusRank(existingStatus!)))
            {
                await transaction.RollbackAsync(cancellationToken);
                return;
            }
        }

        await using var command = connection.CreateCommand();
        command.Transaction = (SqliteTransaction)transaction;
        command.CommandText = """
            INSERT INTO device_skill_observations (
                device_id, skill_id, local_stored_revision_id, acknowledged_operation_id,
                status, error_code, error_message, observed_at)
            VALUES (
                $deviceId, $skillId, $revisionId, $operationId,
                $status, $errorCode, $errorMessage, $observedAt)
            ON CONFLICT(device_id, skill_id) DO UPDATE SET
                local_stored_revision_id = excluded.local_stored_revision_id,
                acknowledged_operation_id = excluded.acknowledged_operation_id,
                status = excluded.status,
                error_code = excluded.error_code,
                error_message = excluded.error_message,
                observed_at = excluded.observed_at;
            """;
        command.Parameters.AddWithValue("$deviceId", deviceId.ToString("D"));
        command.Parameters.AddWithValue("$skillId", request.SkillId.ToString("D"));
        command.Parameters.AddWithValue(
            "$revisionId",
            request.LocalStoredRevisionId is { } revisionId ? revisionId.ToString("D") : DBNull.Value);
        command.Parameters.AddWithValue("$operationId", request.OperationId.ToString("D"));
        command.Parameters.AddWithValue("$status", request.Status);
        command.Parameters.AddWithValue("$errorCode", (object?)request.ErrorCode ?? DBNull.Value);
        command.Parameters.AddWithValue("$errorMessage", (object?)request.ErrorMessage ?? DBNull.Value);
        command.Parameters.AddWithValue("$observedAt", timeProvider.GetUtcNow().ToString("O"));
        try
        {
            await command.ExecuteNonQueryAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
        {
            throw new LibraryException(404, "skill_not_found", "The acknowledged skill was not found.", exception);
        }
    }

    private static async Task<long> ReadOperationCursorAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid operationId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "SELECT COALESCE(MAX(cursor), 0) FROM library_change_log WHERE operation_id = $operationId;";
        command.Parameters.AddWithValue("$operationId", operationId.ToString("D"));
        return Convert.ToInt64(
            await command.ExecuteScalarAsync(cancellationToken),
            System.Globalization.CultureInfo.InvariantCulture);
    }

    private static int StatusRank(string status) => status switch
    {
        "pending" => 0,
        "syncing" => 1,
        "failed" => 2,
        "conflict" => 3,
        "applied" => 4,
        _ => -1,
    };

    private static async Task<long> ReadRevisionCursorAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid revisionId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT COALESCE(MAX(c.cursor), 0)
              FROM skill_revisions r
              LEFT JOIN library_change_log c ON c.operation_id = r.operation_id
             WHERE r.revision_id = $revisionId;
            """;
        command.Parameters.AddWithValue("$revisionId", revisionId.ToString("D"));
        return Convert.ToInt64(
            await command.ExecuteScalarAsync(cancellationToken),
            System.Globalization.CultureInfo.InvariantCulture);
    }

    public async Task<DeviceLibraryObservationListResponse> ListAsync(
        Guid deviceId,
        CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT skill_id, local_stored_revision_id, acknowledged_operation_id,
                   status, error_code, error_message, observed_at
              FROM device_skill_observations
             WHERE device_id = $deviceId
             ORDER BY observed_at DESC, skill_id;
            """;
        command.Parameters.AddWithValue("$deviceId", deviceId.ToString("D"));
        var observations = new List<DeviceLibraryObservationResponse>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            observations.Add(new(
                Guid.Parse(reader.GetString(0)),
                reader.IsDBNull(1) ? null : Guid.Parse(reader.GetString(1)),
                reader.IsDBNull(2) ? null : Guid.Parse(reader.GetString(2)),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                DateTimeOffset.Parse(reader.GetString(6), System.Globalization.CultureInfo.InvariantCulture)));
        }

        return new(observations);
    }
}
