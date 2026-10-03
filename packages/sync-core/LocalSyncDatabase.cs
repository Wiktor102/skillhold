using System.Globalization;
using Microsoft.Data.Sqlite;
using Skillhold.Contracts;

namespace Skillhold.SyncCore;

/// <summary>
/// SQLite-backed local synchronization state.  Each public operation opens a
/// short-lived connection, which keeps the store safe across process restarts and
/// avoids exposing a connection to a reconciler that may outlive a request.
/// </summary>
public sealed class LocalSyncDatabase : IAsyncDisposable
{
    private const string MigrationTable = "local_schema_migrations";
    private static readonly UnixFileMode OwnerDirectoryMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private static readonly UnixFileMode OwnerFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private readonly string databasePath;
    private readonly PortableLibraryLimits limits;
    private readonly SemaphoreSlim initializeGate = new(1, 1);
    private bool initialized;

    public LocalSyncDatabase(string databasePath, PortableLibraryLimits? limits = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        this.databasePath = Path.GetFullPath(databasePath);
        this.limits = limits ?? PortableLibraryLimits.Default;
        this.limits.Validate();
    }

    public string DatabasePath => databasePath;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (initialized)
        {
            return;
        }

        await initializeGate.WaitAsync(cancellationToken);
        try
        {
            if (initialized)
            {
                return;
            }

            var directory = Path.GetDirectoryName(databasePath)
                ?? throw new InvalidOperationException("The local SQLite path has no parent directory.");
            Directory.CreateDirectory(directory);
            RestrictDirectory(directory);

            await using var connection = await OpenConnectionCoreAsync(cancellationToken);
            await EnsureMigrationTableAsync(connection, cancellationToken);
            var applied = await ReadMigrationsAsync(connection, cancellationToken);
            foreach (var migration in Migrations.Where(migration => !applied.Contains(migration.Version)))
            {
                await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
                await using (var command = connection.CreateCommand())
                {
                    command.Transaction = (SqliteTransaction)transaction;
                    command.CommandText = migration.Sql;
                    await command.ExecuteNonQueryAsync(cancellationToken);
                }

                await using (var command = connection.CreateCommand())
                {
                    command.Transaction = (SqliteTransaction)transaction;
                    command.CommandText =
                        $"INSERT OR IGNORE INTO {MigrationTable} (version, applied_at) VALUES ($version, $appliedAt);";
                    command.Parameters.AddWithValue("$version", migration.Version);
                    command.Parameters.AddWithValue("$appliedAt", DateTimeOffset.UtcNow.ToString("O"));
                    await command.ExecuteNonQueryAsync(cancellationToken);
                }

                await transaction.CommitAsync(cancellationToken);
            }

            // A process may have stopped after claiming work.  In-flight is a
            // transient lease, not a durable terminal state.
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    UPDATE local_outbox
                    SET state = 'Pending', updated_at = $updatedAt
                    WHERE state = 'InFlight';
                    """;
                command.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToString("O"));
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            RestrictDatabaseFiles();
            initialized = true;
        }
        finally
        {
            initializeGate.Release();
        }
    }

    public async Task RecordConflictResolutionAsync(
        SkillId skillId, Guid conflictId, CancellationToken cancellationToken = default)
    {
        await InitializeAsync(cancellationToken);
        await using var connection = await OpenConnectionCoreAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT OR IGNORE INTO local_conflict_resolutions (skill_id, conflict_id)
            VALUES ($skillId, $conflictId);
            """;
        command.Parameters.AddWithValue("$skillId", skillId.Value.ToString("D"));
        command.Parameters.AddWithValue("$conflictId", conflictId.ToString("D"));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<bool> HasConflictResolutionAsync(
        SkillId skillId, Guid conflictId, CancellationToken cancellationToken = default)
    {
        await InitializeAsync(cancellationToken);
        await using var connection = await OpenConnectionCoreAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT 1 FROM local_conflict_resolutions
            WHERE skill_id = $skillId AND conflict_id = $conflictId;
            """;
        command.Parameters.AddWithValue("$skillId", skillId.Value.ToString("D"));
        command.Parameters.AddWithValue("$conflictId", conflictId.ToString("D"));
        return await command.ExecuteScalarAsync(cancellationToken) is not null;
    }

    public async Task<LocalOutboxEntry> EnqueueAsync(
        LocalOutboxRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Snapshot);
        if (request.OperationId.Value == Guid.Empty)
        {
            throw new ArgumentException("An operation ID is required.", nameof(request));
        }

        if (request.SkillId.Value == Guid.Empty)
        {
            throw new ArgumentException("A stable skill ID is required.", nameof(request));
        }

        if (request.Snapshot.SkillId != request.SkillId)
        {
            throw new ArgumentException("The outbox snapshot must use the request skill ID.", nameof(request));
        }

        ValidateSharedSnapshot(request.Snapshot);
        await InitializeAsync(cancellationToken);

        var now = request.Now ?? DateTimeOffset.UtcNow;
        var snapshotJson = LocalSnapshot.FromPortable(request.Snapshot).ToJson();
        await using var connection = await OpenConnectionCoreAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var sqliteTransaction = (SqliteTransaction)transaction;

        var existing = await ReadOutboxByOperationAsync(
            connection,
            sqliteTransaction,
            request.OperationId,
            cancellationToken);
        if (existing is not null)
        {
            if (existing.SkillId != request.SkillId || existing.Kind != request.Kind ||
                existing.ExpectedBaseRevisionId != request.ExpectedBaseRevisionId ||
                !string.Equals(existing.Snapshot.ManifestSha256, request.Snapshot.ManifestSha256, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Operation {request.OperationId} was already used for different local bytes.");
            }

            await transaction.CommitAsync(cancellationToken);
            return existing;
        }

        await using (var command = connection.CreateCommand())
        {
            command.Transaction = sqliteTransaction;
            command.CommandText = """
                INSERT INTO local_outbox (
                    operation_id, skill_id, expected_base_revision_id, operation_kind,
                    snapshot_json, state, attempt_count, next_attempt_at,
                    last_error_code, last_error_message, created_at, updated_at)
                VALUES (
                    $operationId, $skillId, $expectedBaseRevisionId, $operationKind,
                    $snapshotJson, 'Pending', 0, NULL, NULL, NULL, $createdAt, $updatedAt);
                """;
            AddText(command, "$operationId", request.OperationId.ToString());
            AddText(command, "$skillId", request.SkillId.ToString());
            AddNullableText(command, "$expectedBaseRevisionId", request.ExpectedBaseRevisionId?.ToString());
            AddText(command, "$operationKind", request.Kind.ToString());
            AddText(command, "$snapshotJson", snapshotJson);
            AddText(command, "$createdAt", now.ToString("O"));
            AddText(command, "$updatedAt", now.ToString("O"));
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return new LocalOutboxEntry(
            request.OperationId,
            request.SkillId,
            request.ExpectedBaseRevisionId,
            request.Kind,
            request.Snapshot,
            LocalOutboxState.Pending,
            0,
            null,
            null,
            null,
            now,
            now);
    }

    public async Task<LocalOutboxEntry?> GetOutboxAsync(
        OperationId operationId,
        CancellationToken cancellationToken = default)
    {
        await InitializeAsync(cancellationToken);
        await using var connection = await OpenConnectionCoreAsync(cancellationToken);
        return await ReadOutboxByOperationAsync(connection, null, operationId, cancellationToken);
    }

    public async Task<IReadOnlyList<LocalOutboxEntry>> GetPendingOutboxAsync(
        int maximum = 64,
        DateTimeOffset? now = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maximum, 0);
        await InitializeAsync(cancellationToken);
        var current = now ?? DateTimeOffset.UtcNow;
        await using var connection = await OpenConnectionCoreAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT operation_id, skill_id, expected_base_revision_id, operation_kind,
                   snapshot_json, state, attempt_count, next_attempt_at,
                   last_error_code, last_error_message, created_at, updated_at
            FROM local_outbox
            WHERE state IN ('Pending', 'Failed')
              AND (next_attempt_at IS NULL OR next_attempt_at <= $now)
            ORDER BY created_at, operation_id
            LIMIT $maximum;
            """;
        AddText(command, "$now", current.ToString("O"));
        command.Parameters.AddWithValue("$maximum", maximum);
        return await ReadOutboxRowsAsync(command, cancellationToken);
    }

    public async Task<IReadOnlyList<LocalOutboxEntry>> ListOutstandingOutboxAsync(
        CancellationToken cancellationToken = default)
    {
        await InitializeAsync(cancellationToken);
        await using var connection = await OpenConnectionCoreAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT operation_id, skill_id, expected_base_revision_id, operation_kind,
                   snapshot_json, state, attempt_count, next_attempt_at,
                   last_error_code, last_error_message, created_at, updated_at
            FROM local_outbox
            WHERE state <> 'Succeeded'
            ORDER BY created_at, operation_id;
            """;
        return await ReadOutboxRowsAsync(command, cancellationToken);
    }

    public async Task<IReadOnlyList<LocalOutboxEntry>> ClaimPendingOutboxAsync(
        int maximum = 64,
        DateTimeOffset? now = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maximum, 0);
        await InitializeAsync(cancellationToken);
        var current = now ?? DateTimeOffset.UtcNow;
        await using var connection = await OpenConnectionCoreAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var sqliteTransaction = (SqliteTransaction)transaction;
        var entries = new List<LocalOutboxEntry>();

        await using (var command = connection.CreateCommand())
        {
            command.Transaction = sqliteTransaction;
            command.CommandText = """
                SELECT operation_id, skill_id, expected_base_revision_id, operation_kind,
                       snapshot_json, state, attempt_count, next_attempt_at,
                       last_error_code, last_error_message, created_at, updated_at
                FROM local_outbox
                WHERE state IN ('Pending', 'Failed')
                  AND (next_attempt_at IS NULL OR next_attempt_at <= $now)
                ORDER BY created_at, operation_id
                LIMIT $maximum;
                """;
            AddText(command, "$now", current.ToString("O"));
            command.Parameters.AddWithValue("$maximum", maximum);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                entries.Add(ReadOutbox(reader));
            }
        }

        foreach (var entry in entries)
        {
            await using var command = connection.CreateCommand();
            command.Transaction = sqliteTransaction;
            command.CommandText = """
                UPDATE local_outbox
                SET state = 'InFlight', attempt_count = attempt_count + 1,
                    updated_at = $updatedAt
                WHERE operation_id = $operationId AND state IN ('Pending', 'Failed');
                """;
            AddText(command, "$operationId", entry.OperationId.ToString());
            AddText(command, "$updatedAt", current.ToString("O"));
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return entries
            .Select(entry => entry with
            {
                State = LocalOutboxState.InFlight,
                AttemptCount = entry.AttemptCount + 1,
                UpdatedAt = current,
            })
            .ToArray();
    }

    public Task MarkOutboxInFlightAsync(
        OperationId operationId,
        CancellationToken cancellationToken = default) =>
        UpdateOutboxStateAsync(operationId, LocalOutboxState.InFlight, null, null, null, cancellationToken);

    public Task MarkOutboxRetryAsync(
        OperationId operationId,
        DateTimeOffset nextAttemptAt,
        string? errorCode = null,
        string? errorMessage = null,
        CancellationToken cancellationToken = default) =>
        UpdateOutboxStateAsync(
            operationId,
            LocalOutboxState.Failed,
            nextAttemptAt,
            errorCode,
            errorMessage,
            cancellationToken);

    public Task MarkOutboxConflictAsync(
        OperationId operationId,
        string? errorCode = null,
        string? errorMessage = null,
        CancellationToken cancellationToken = default) =>
        UpdateOutboxStateAsync(
            operationId,
            LocalOutboxState.Conflict,
            null,
            errorCode,
            errorMessage,
            cancellationToken);

    public async Task RecordOutboxConflictAsync(
        OperationId operationId,
        string conflictId,
        string errorCode,
        string errorMessage,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(conflictId);
        await InitializeAsync(cancellationToken);
        await using var connection = await OpenConnectionCoreAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow.ToString("O");
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = (SqliteTransaction)transaction;
            command.CommandText = """
                UPDATE local_skill_state
                SET conflict_id = $conflictId, is_dirty = 1, updated_at = $updatedAt
                WHERE skill_id = (SELECT skill_id FROM local_outbox WHERE operation_id = $operationId);
                """;
            AddText(command, "$conflictId", conflictId);
            AddText(command, "$operationId", operationId.ToString());
            AddText(command, "$updatedAt", now);
            if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            {
                throw new InvalidOperationException("A conflicted outbox operation requires local skill state.");
            }
        }

        await using (var command = connection.CreateCommand())
        {
            command.Transaction = (SqliteTransaction)transaction;
            command.CommandText = """
                UPDATE local_outbox
                SET state = 'Conflict', next_attempt_at = NULL,
                    last_error_code = $errorCode, last_error_message = $errorMessage,
                    updated_at = $updatedAt
                WHERE operation_id = $operationId;
                """;
            AddText(command, "$operationId", operationId.ToString());
            AddText(command, "$errorCode", errorCode);
            AddText(command, "$errorMessage", errorMessage);
            AddText(command, "$updatedAt", now);
            if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            {
                throw new KeyNotFoundException($"Outbox operation {operationId} does not exist.");
            }
        }

        await transaction.CommitAsync(cancellationToken);
    }

    public Task MarkOutboxRejectedAsync(
        OperationId operationId,
        string errorCode,
        string errorMessage,
        CancellationToken cancellationToken = default) =>
        UpdateOutboxStateAsync(
            operationId,
            LocalOutboxState.Rejected,
            null,
            errorCode,
            errorMessage,
            cancellationToken);

    public async Task<LocalOperationResult> CompleteOutboxAsync(
        OperationId operationId,
        string outcome,
        string? responseJson = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outcome);
        await InitializeAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        await using var connection = await OpenConnectionCoreAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var sqliteTransaction = (SqliteTransaction)transaction;
        var result = await InsertOperationResultAsync(
            connection,
            sqliteTransaction,
            new LocalOperationResult(operationId, outcome, responseJson, now),
            cancellationToken);

        await using (var command = connection.CreateCommand())
        {
            command.Transaction = sqliteTransaction;
            command.CommandText = """
                UPDATE local_outbox
                SET state = 'Succeeded', next_attempt_at = NULL,
                    last_error_code = NULL, last_error_message = NULL,
                    updated_at = $updatedAt
                WHERE operation_id = $operationId;
                """;
            AddText(command, "$operationId", operationId.ToString());
            AddText(command, "$updatedAt", now.ToString("O"));
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public async Task<LocalOperationResult> RecordOperationResultAsync(
        LocalOperationResult result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentException.ThrowIfNullOrWhiteSpace(result.Outcome);
        await InitializeAsync(cancellationToken);
        await using var connection = await OpenConnectionCoreAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var saved = await InsertOperationResultAsync(
            connection,
            (SqliteTransaction)transaction,
            result,
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return saved;
    }

    public async Task<LocalOperationResult?> GetOperationResultAsync(
        OperationId operationId,
        CancellationToken cancellationToken = default)
    {
        await InitializeAsync(cancellationToken);
        await using var connection = await OpenConnectionCoreAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT operation_id, outcome, response_json, recorded_at
            FROM local_operation_results
            WHERE operation_id = $operationId;
            """;
        AddText(command, "$operationId", operationId.ToString());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadOperationResult(reader) : null;
    }

    public async Task UpsertSkillStateAsync(
        LocalSkillState state,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        await InitializeAsync(cancellationToken);
        await using var connection = await OpenConnectionCoreAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO local_skill_state (
                skill_id, local_revision_id, applied_revision_id, base_revision_id,
                conflict_id, tombstone_revision_id, name, working_directory,
                is_dirty, updated_at)
            VALUES (
                $skillId, $localRevisionId, $appliedRevisionId, $baseRevisionId,
                $conflictId, $tombstoneRevisionId, $name, $workingDirectory,
                $isDirty, $updatedAt)
            ON CONFLICT(skill_id) DO UPDATE SET
                local_revision_id = excluded.local_revision_id,
                applied_revision_id = excluded.applied_revision_id,
                base_revision_id = excluded.base_revision_id,
                conflict_id = excluded.conflict_id,
                tombstone_revision_id = excluded.tombstone_revision_id,
                name = excluded.name,
                working_directory = excluded.working_directory,
                is_dirty = excluded.is_dirty,
                updated_at = excluded.updated_at;
            """;
        AddText(command, "$skillId", state.SkillId.ToString());
        AddNullableText(command, "$localRevisionId", state.LocalRevisionId?.ToString());
        AddNullableText(command, "$appliedRevisionId", state.AppliedRevisionId?.ToString());
        AddNullableText(command, "$baseRevisionId", state.BaseRevisionId?.ToString());
        AddNullableText(command, "$conflictId", state.ConflictId);
        AddNullableText(command, "$tombstoneRevisionId", state.TombstoneRevisionId?.ToString());
        AddNullableText(command, "$name", state.Name);
        AddNullableText(command, "$workingDirectory", state.WorkingDirectory);
        command.Parameters.AddWithValue("$isDirty", state.IsDirty ? 1 : 0);
        AddText(command, "$updatedAt", state.UpdatedAt.ToString("O"));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<LocalSkillState?> GetSkillStateAsync(
        SkillId skillId,
        CancellationToken cancellationToken = default)
    {
        await InitializeAsync(cancellationToken);
        await using var connection = await OpenConnectionCoreAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM local_skill_state WHERE skill_id = $skillId;";
        AddText(command, "$skillId", skillId.ToString());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadSkillState(reader) : null;
    }

    public async Task<IReadOnlyList<LocalSkillState>> ListSkillStatesAsync(
        CancellationToken cancellationToken = default)
    {
        await InitializeAsync(cancellationToken);
        await using var connection = await OpenConnectionCoreAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM local_skill_state ORDER BY skill_id;";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var states = new List<LocalSkillState>();
        while (await reader.ReadAsync(cancellationToken))
        {
            states.Add(ReadSkillState(reader));
        }

        return states;
    }

    public async Task<long> GetServerCursorAsync(CancellationToken cancellationToken = default)
    {
        await InitializeAsync(cancellationToken);
        await using var connection = await OpenConnectionCoreAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT cursor FROM local_server_cursor WHERE singleton = 1;";
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    public async Task<LocalEventRecordResult> RecordProcessedEventAsync(
        Guid eventId,
        long cursor,
        DateTimeOffset? processedAt = null,
        CancellationToken cancellationToken = default)
    {
        if (eventId == Guid.Empty)
        {
            throw new ArgumentException("An event ID is required.", nameof(eventId));
        }

        ArgumentOutOfRangeException.ThrowIfNegative(cursor);
        await InitializeAsync(cancellationToken);
        var now = processedAt ?? DateTimeOffset.UtcNow;
        await using var connection = await OpenConnectionCoreAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var sqliteTransaction = (SqliteTransaction)transaction;
        var currentCursor = await ReadCursorAsync(connection, sqliteTransaction, cancellationToken);
        var isNew = false;

        await using (var insert = connection.CreateCommand())
        {
            insert.Transaction = sqliteTransaction;
            insert.CommandText = """
                INSERT OR IGNORE INTO local_processed_events (event_id, cursor, processed_at)
                VALUES ($eventId, $cursor, $processedAt);
                """;
            AddText(insert, "$eventId", eventId.ToString("D"));
            insert.Parameters.AddWithValue("$cursor", cursor);
            AddText(insert, "$processedAt", now.ToString("O"));
            isNew = await insert.ExecuteNonQueryAsync(cancellationToken) == 1;
        }

        if (isNew && cursor > currentCursor)
        {
            await using var update = connection.CreateCommand();
            update.Transaction = sqliteTransaction;
            update.CommandText =
                "UPDATE local_server_cursor SET cursor = $cursor WHERE singleton = 1 AND cursor < $cursor;";
            update.Parameters.AddWithValue("$cursor", cursor);
            await update.ExecuteNonQueryAsync(cancellationToken);
            currentCursor = cursor;
        }

        await transaction.CommitAsync(cancellationToken);
        return new LocalEventRecordResult(isNew, cursor, currentCursor);
    }

    public async Task<long> AdvanceServerCursorAsync(
        long cursor,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(cursor);
        await InitializeAsync(cancellationToken);
        await using var connection = await OpenConnectionCoreAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "UPDATE local_server_cursor SET cursor = CASE WHEN cursor < $cursor THEN $cursor ELSE cursor END WHERE singleton = 1;";
        command.Parameters.AddWithValue("$cursor", cursor);
        await command.ExecuteNonQueryAsync(cancellationToken);
        return await GetServerCursorFromConnectionAsync(connection, cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        initializeGate.Dispose();
        await ValueTask.CompletedTask;
    }

    private async Task UpdateOutboxStateAsync(
        OperationId operationId,
        LocalOutboxState state,
        DateTimeOffset? nextAttemptAt,
        string? errorCode,
        string? errorMessage,
        CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        await using var connection = await OpenConnectionCoreAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE local_outbox
            SET state = $state, next_attempt_at = $nextAttemptAt,
                last_error_code = $errorCode, last_error_message = $errorMessage,
                updated_at = $updatedAt
            WHERE operation_id = $operationId;
            """;
        AddText(command, "$operationId", operationId.ToString());
        AddText(command, "$state", state.ToString());
        AddNullableText(command, "$nextAttemptAt", nextAttemptAt?.ToString("O"));
        AddNullableText(command, "$errorCode", errorCode);
        AddNullableText(command, "$errorMessage", errorMessage);
        AddText(command, "$updatedAt", now.ToString("O"));
        if (await command.ExecuteNonQueryAsync(cancellationToken) == 0)
        {
            throw new KeyNotFoundException($"Outbox operation {operationId} does not exist.");
        }
    }

    private static async Task<LocalOperationResult> InsertOperationResultAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        LocalOperationResult result,
        CancellationToken cancellationToken)
    {
        var existing = await ReadOperationResultAsync(connection, transaction, result.OperationId, cancellationToken);
        if (existing is not null)
        {
            if (!string.Equals(existing.Outcome, result.Outcome, StringComparison.Ordinal) ||
                !string.Equals(existing.ResponseJson, result.ResponseJson, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Operation result {result.OperationId} was already recorded with different data.");
            }

            return existing;
        }

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO local_operation_results (operation_id, outcome, response_json, recorded_at)
            VALUES ($operationId, $outcome, $responseJson, $recordedAt);
            """;
        AddText(command, "$operationId", result.OperationId.ToString());
        AddText(command, "$outcome", result.Outcome);
        AddNullableText(command, "$responseJson", result.ResponseJson);
        AddText(command, "$recordedAt", result.RecordedAt.ToString("O"));
        await command.ExecuteNonQueryAsync(cancellationToken);
        return result;
    }

    private async Task<LocalOutboxEntry?> ReadOutboxByOperationAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        OperationId operationId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT operation_id, skill_id, expected_base_revision_id, operation_kind,
                   snapshot_json, state, attempt_count, next_attempt_at,
                   last_error_code, last_error_message, created_at, updated_at
            FROM local_outbox
            WHERE operation_id = $operationId;
            """;
        AddText(command, "$operationId", operationId.ToString());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadOutbox(reader) : null;
    }

    private async Task<IReadOnlyList<LocalOutboxEntry>> ReadOutboxRowsAsync(
        SqliteCommand command,
        CancellationToken cancellationToken)
    {
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var entries = new List<LocalOutboxEntry>();
        while (await reader.ReadAsync(cancellationToken))
        {
            entries.Add(ReadOutbox(reader));
        }

        return entries;
    }

    private LocalOutboxEntry ReadOutbox(SqliteDataReader reader)
    {
        var operationId = new OperationId(ParseGuid(reader.GetString(0), "operation_id"));
        var skillId = new SkillId(ParseGuid(reader.GetString(1), "skill_id"));
        RevisionId? expectedBase = reader.IsDBNull(2)
            ? null
            : new RevisionId(ParseGuid(reader.GetString(2), "expected_base_revision_id"));
        if (!Enum.TryParse<LocalOperationKind>(reader.GetString(3), out var kind) ||
            !Enum.IsDefined(kind))
        {
            throw new InvalidDataException("The local outbox contains an unknown operation kind.");
        }

        var snapshot = LocalSnapshot.FromJson(reader.GetString(4), limits).ToPortable(limits);
        ValidateSharedSnapshot(snapshot);
        if (snapshot.SkillId != skillId)
        {
            throw new InvalidDataException("The local outbox snapshot has a different skill ID.");
        }

        if (!Enum.TryParse<LocalOutboxState>(reader.GetString(5), out var state) || !Enum.IsDefined(state))
        {
            throw new InvalidDataException("The local outbox contains an unknown state.");
        }

        return new LocalOutboxEntry(
            operationId,
            skillId,
            expectedBase,
            kind,
            snapshot,
            state,
            reader.GetInt32(6),
            reader.IsDBNull(7) ? null : ParseDate(reader.GetString(7), "next_attempt_at"),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            reader.IsDBNull(9) ? null : reader.GetString(9),
            ParseDate(reader.GetString(10), "created_at"),
            ParseDate(reader.GetString(11), "updated_at"));
    }

    private static LocalOperationResult ReadOperationResult(SqliteDataReader reader) =>
        new(
            new OperationId(ParseGuid(reader.GetString(0), "operation_id")),
            reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            ParseDate(reader.GetString(3), "recorded_at"));

    private static LocalSkillState ReadSkillState(SqliteDataReader reader) =>
        new(
            new SkillId(ParseGuid(reader.GetString(0), "skill_id")),
            ReadNullableRevision(reader, 1),
            ReadNullableRevision(reader, 2),
            ReadNullableRevision(reader, 3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            ReadNullableRevision(reader, 5),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.GetInt64(8) != 0,
            ParseDate(reader.GetString(9), "updated_at"));

    private static RevisionId? ReadNullableRevision(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : new RevisionId(ParseGuid(reader.GetString(ordinal), reader.GetName(ordinal)));

    private static async Task<LocalOperationResult?> ReadOperationResultAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        OperationId operationId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT operation_id, outcome, response_json, recorded_at
            FROM local_operation_results
            WHERE operation_id = $operationId;
            """;
        AddText(command, "$operationId", operationId.ToString());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadOperationResult(reader) : null;
    }

    private static async Task<long> ReadCursorAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT cursor FROM local_server_cursor WHERE singleton = 1;";
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
    }

    private static async Task<long> GetServerCursorFromConnectionAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT cursor FROM local_server_cursor WHERE singleton = 1;";
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
    }

    private static async Task EnsureMigrationTableAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            CREATE TABLE IF NOT EXISTS {MigrationTable} (
                version INTEGER PRIMARY KEY,
                applied_at TEXT NOT NULL
            );
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<HashSet<int>> ReadMigrationsAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT version FROM {MigrationTable};";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var versions = new HashSet<int>();
        while (await reader.ReadAsync(cancellationToken))
        {
            versions.Add(reader.GetInt32(0));
        }

        return versions;
    }

    private async Task<SqliteConnection> OpenConnectionCoreAsync(CancellationToken cancellationToken)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
        };
        var connection = new SqliteConnection(builder.ToString());
        try
        {
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA foreign_keys = ON; PRAGMA journal_mode = WAL; PRAGMA busy_timeout = 5000;";
            await command.ExecuteNonQueryAsync(cancellationToken);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private static void ValidateSharedSnapshot(PortableSkillSnapshot snapshot)
    {
        if (snapshot.Scope != SkillScope.Shared)
        {
            throw new NotSupportedException("Local-only skill content is not part of the shared synchronization cache.");
        }
    }

    private void RestrictDatabaseFiles()
    {
        RestrictFile(databasePath);
        RestrictFile(databasePath + "-wal");
        RestrictFile(databasePath + "-shm");
    }

    private static Guid ParseGuid(string value, string field)
    {
        if (Guid.TryParse(value, out var result) && result != Guid.Empty)
        {
            return result;
        }

        throw new InvalidDataException($"The local database contains an invalid {field}.");
    }

    private static DateTimeOffset ParseDate(string value, string field)
    {
        if (DateTimeOffset.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var result))
        {
            return result;
        }

        throw new InvalidDataException($"The local database contains an invalid {field} timestamp.");
    }

    private static void AddText(SqliteCommand command, string name, string value) =>
        command.Parameters.Add(name, SqliteType.Text).Value = value;

    private static void AddNullableText(SqliteCommand command, string name, string? value) =>
        command.Parameters.Add(name, SqliteType.Text).Value = value is null ? DBNull.Value : value;

    private static void RestrictDirectory(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, OwnerDirectoryMode);
        }
    }

    private static void RestrictFile(string path)
    {
        if (!OperatingSystem.IsWindows() && File.Exists(path))
        {
            File.SetUnixFileMode(path, OwnerFileMode);
        }
    }

    private sealed record Migration(int Version, string Sql);

    private static readonly IReadOnlyList<Migration> Migrations =
    [
        new(
            1,
            """
            CREATE TABLE IF NOT EXISTS local_skill_state (
                skill_id TEXT PRIMARY KEY,
                local_revision_id TEXT NULL,
                applied_revision_id TEXT NULL,
                base_revision_id TEXT NULL,
                conflict_id TEXT NULL,
                tombstone_revision_id TEXT NULL,
                name TEXT NULL,
                working_directory TEXT NULL,
                is_dirty INTEGER NOT NULL DEFAULT 0,
                updated_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS local_outbox (
                operation_id TEXT PRIMARY KEY,
                skill_id TEXT NOT NULL,
                expected_base_revision_id TEXT NULL,
                operation_kind TEXT NOT NULL,
                snapshot_json TEXT NOT NULL,
                state TEXT NOT NULL,
                attempt_count INTEGER NOT NULL DEFAULT 0,
                next_attempt_at TEXT NULL,
                last_error_code TEXT NULL,
                last_error_message TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS local_operation_results (
                operation_id TEXT PRIMARY KEY,
                outcome TEXT NOT NULL,
                response_json TEXT NULL,
                recorded_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS local_processed_events (
                event_id TEXT PRIMARY KEY,
                cursor INTEGER NOT NULL,
                processed_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS local_server_cursor (
                singleton INTEGER PRIMARY KEY CHECK (singleton = 1),
                cursor INTEGER NOT NULL
            );

            INSERT OR IGNORE INTO local_server_cursor (singleton, cursor) VALUES (1, 0);
            """),
        new(
            2,
            """
            CREATE INDEX IF NOT EXISTS ix_local_outbox_ready
                ON local_outbox (state, next_attempt_at, created_at);
            CREATE INDEX IF NOT EXISTS ix_local_outbox_skill
                ON local_outbox (skill_id, created_at);
            CREATE INDEX IF NOT EXISTS ix_local_events_cursor
                ON local_processed_events (cursor);
            """),
        new(
            3,
            """
            CREATE TABLE local_conflict_resolutions (
                skill_id TEXT NOT NULL,
                conflict_id TEXT NOT NULL,
                PRIMARY KEY (skill_id, conflict_id)
            );
            """),
    ];
}
