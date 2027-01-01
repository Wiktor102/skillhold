using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Skillhold.Contracts;

namespace Skillhold.SyncCore;

/// <summary>
/// SQLite-backed local synchronization state.  Each public operation opens a
/// short-lived connection, which keeps the store safe across process restarts and
/// avoids exposing a connection to a reconciler that may outlive a request.
/// </summary>
public sealed class LocalSyncDatabase : IAsyncDisposable {
	private const string MigrationTable = "local_schema_migrations";
	private static readonly UnixFileMode OwnerDirectoryMode =
		UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
	private static readonly UnixFileMode OwnerFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

	private readonly string databasePath;
	private readonly PortableLibraryLimits limits;
	private readonly SemaphoreSlim initializeGate = new(1, 1);
	private bool initialized;

	public LocalSyncDatabase(string databasePath, PortableLibraryLimits? limits = null) {
		ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
		this.databasePath = Path.GetFullPath(databasePath);
		this.limits = limits ?? PortableLibraryLimits.Default;
		this.limits.Validate();
	}

	public string DatabasePath => databasePath;

	public async Task InitializeAsync(CancellationToken cancellationToken = default) {
		if (initialized) {
			return;
		}

		await initializeGate.WaitAsync(cancellationToken);
		try {
			if (initialized) {
				return;
			}

			var directory = Path.GetDirectoryName(databasePath)
				?? throw new InvalidOperationException("The local SQLite path has no parent directory.");
			Directory.CreateDirectory(directory);
			RestrictDirectory(directory);

			await using var connection = await OpenConnectionCoreAsync(cancellationToken);
			await EnsureMigrationTableAsync(connection, cancellationToken);
			var applied = await ReadMigrationsAsync(connection, cancellationToken);
			foreach (var migration in Migrations.Where(migration => !applied.Contains(migration.Version))) {
				await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
				await SqliteCommands.ExecuteAsync(connection, (SqliteTransaction)transaction,
					migration.Sql, cancellationToken);

				await SqliteCommands.ExecuteAsync(connection, (SqliteTransaction)transaction,
					$"INSERT OR IGNORE INTO {MigrationTable} (version, applied_at) VALUES ($version, $appliedAt);", cancellationToken,
					("$version", migration.Version),
					("$appliedAt", DateTimeOffset.UtcNow.ToString("O")));

				await transaction.CommitAsync(cancellationToken);
			}

			// A process may have stopped after claiming work.  In-flight is a
			// transient lease, not a durable terminal state.
			await SqliteCommands.ExecuteAsync(connection, null,
				"""
                    UPDATE local_outbox
                    SET state = 'Pending', updated_at = $updatedAt
                    WHERE state = 'InFlight';
                    """, cancellationToken,
				("$updatedAt", DateTimeOffset.UtcNow.ToString("O")));

			RestrictDatabaseFiles();
			initialized = true;
		} finally {
			initializeGate.Release();
		}
	}

	public async Task RecordConflictResolutionAsync(
		SkillId skillId, Guid conflictId, CancellationToken cancellationToken = default) {
		await InitializeAsync(cancellationToken);
		await using var connection = await OpenConnectionCoreAsync(cancellationToken);
		await SqliteCommands.ExecuteAsync(connection, null,
			"""
            INSERT OR IGNORE INTO local_conflict_resolutions (skill_id, conflict_id)
            VALUES ($skillId, $conflictId);
            """, cancellationToken,
			("$skillId", skillId.Value.ToString("D")),
			("$conflictId", conflictId.ToString("D")));
	}

	public async Task<bool> HasConflictResolutionAsync(
		SkillId skillId, Guid conflictId, CancellationToken cancellationToken = default) {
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
		CancellationToken cancellationToken = default) {
		ArgumentNullException.ThrowIfNull(request);
		ArgumentNullException.ThrowIfNull(request.Snapshot);
		if (request.OperationId.Value == Guid.Empty) {
			throw new ArgumentException("An operation ID is required.", nameof(request));
		}

		if (request.SkillId.Value == Guid.Empty) {
			throw new ArgumentException("A stable skill ID is required.", nameof(request));
		}

		if (request.Snapshot.SkillId != request.SkillId) {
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
		if (existing is not null) {
			// A Windows upgrade can infer different permissions for the same edit. Retry the frozen upload.
			var sameWindowsEdit = OperatingSystem.IsWindows() && request.Kind == LocalOperationKind.Publish &&
				existing.Snapshot.RevisionId == request.Snapshot.RevisionId && existing.Snapshot.Name == request.Snapshot.Name &&
				existing.Snapshot.HasSameFileContents(request.Snapshot);
			if (existing.SkillId != request.SkillId || existing.Kind != request.Kind ||
				existing.ExpectedBaseRevisionId != request.ExpectedBaseRevisionId ||
				(existing.Snapshot.ManifestSha256 != request.Snapshot.ManifestSha256 && !sameWindowsEdit)) {
				throw new InvalidOperationException(
					$"Operation {request.OperationId} was already used for different local bytes.");
			}

			await transaction.CommitAsync(cancellationToken);
			return existing;
		}

		await SqliteCommands.ExecuteAsync(connection, sqliteTransaction,
			"""
                INSERT INTO local_outbox (
                    operation_id, skill_id, expected_base_revision_id, operation_kind,
                    snapshot_json, state, attempt_count, next_attempt_at,
                    last_error_code, last_error_message, created_at, updated_at)
                VALUES (
                    $operationId, $skillId, $expectedBaseRevisionId, $operationKind,
                    $snapshotJson, 'Pending', 0, NULL, NULL, NULL, $createdAt, $updatedAt);
                """, cancellationToken,
			("$operationId", request.OperationId.ToString()),
			("$skillId", request.SkillId.ToString()),
			("$expectedBaseRevisionId", request.ExpectedBaseRevisionId?.ToString()),
			("$operationKind", request.Kind.ToString()),
			("$snapshotJson", snapshotJson),
			("$createdAt", now.ToString("O")),
			("$updatedAt", now.ToString("O")));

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

	public async Task<IReadOnlyList<LocalOutboxEntry>> ListOutstandingOutboxAsync(
		CancellationToken cancellationToken = default) {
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

	/// <summary>Claims due entries for upload. Entries <paramref name="eligible"/> rejects stay pending.</summary>
	public async Task<IReadOnlyList<LocalOutboxEntry>> ClaimPendingOutboxAsync(
		int maximum = 64,
		DateTimeOffset? now = null,
		Func<LocalOutboxEntry, bool>? eligible = null,
		CancellationToken cancellationToken = default) {
		ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maximum, 0);
		await InitializeAsync(cancellationToken);
		var current = now ?? DateTimeOffset.UtcNow;
		await using var connection = await OpenConnectionCoreAsync(cancellationToken);
		await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
		var sqliteTransaction = (SqliteTransaction)transaction;
		var entries = new List<LocalOutboxEntry>();

		await using (var command = connection.CreateCommand()) {
			command.Transaction = sqliteTransaction;
			command.CommandText = """
                SELECT operation_id, skill_id, expected_base_revision_id, operation_kind,
                       snapshot_json, state, attempt_count, next_attempt_at,
                       last_error_code, last_error_message, created_at, updated_at
                FROM local_outbox
                WHERE state IN ('Pending', 'Failed')
                  AND (next_attempt_at IS NULL OR next_attempt_at <= $now)
                ORDER BY created_at, operation_id;
                """;
			AddText(command, "$now", current.ToString("O"));
			await using var reader = await command.ExecuteReaderAsync(cancellationToken);
			while (entries.Count < maximum && await reader.ReadAsync(cancellationToken)) {
				var entry = ReadOutbox(reader);
				if (eligible?.Invoke(entry) != false) entries.Add(entry);
			}
		}

		foreach (var entry in entries) {
			await SqliteCommands.ExecuteAsync(connection, sqliteTransaction,
				"""
                UPDATE local_outbox
                SET state = 'InFlight', attempt_count = attempt_count + 1,
                    updated_at = $updatedAt
                WHERE operation_id = $operationId AND state IN ('Pending', 'Failed');
                """, cancellationToken,
				("$operationId", entry.OperationId.ToString()),
				("$updatedAt", current.ToString("O")));
		}

		await transaction.CommitAsync(cancellationToken);
		return entries
			.Select(entry => entry with {
				State = LocalOutboxState.InFlight,
				AttemptCount = entry.AttemptCount + 1,
				UpdatedAt = current,
			})
			.ToArray();
	}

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

	/// <summary>
	/// Removes publications of <paramref name="skillIds"/> that never reached the server: they were
	/// never attempted, or every attempt failed to connect. Other operations stay for replay.
	/// </summary>
	public async Task<int> DeleteUnsentPublicationsAsync(
		IReadOnlyCollection<SkillId> skillIds,
		OperationId? except,
		CancellationToken cancellationToken = default) {
		ArgumentNullException.ThrowIfNull(skillIds);
		if (skillIds.Count == 0) return 0;
		await InitializeAsync(cancellationToken);
		await using var connection = await OpenConnectionCoreAsync(cancellationToken);
		// Each row holds a whole snapshot ahead of its other columns. Name the state index: searching by
		// skill would walk the snapshots of everything ever sent just to read their state.
		return await SqliteCommands.ExecuteAsync(connection, null,
			"""
            DELETE FROM local_outbox INDEXED BY ix_local_outbox_ready
            WHERE state IN ('Pending', 'Failed') AND (state = 'Pending' OR last_error_code = 'offline')
              AND skill_id IN (SELECT value FROM json_each($skillIds))
              AND operation_kind = 'Publish' AND operation_id <> $except;
            """, cancellationToken,
			("$skillIds", JsonSerializer.Serialize(skillIds.Select(id => id.ToString()).ToArray(), LocalSyncJson.Default.StringArray)),
			("$except", except?.ToString() ?? ""));
	}

	public async Task<LocalOperationResult> CompleteOutboxAsync(
		OperationId operationId,
		string outcome,
		string? responseJson = null,
		CancellationToken cancellationToken = default) {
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

		await SqliteCommands.ExecuteAsync(connection, sqliteTransaction,
			"""
                UPDATE local_outbox
                SET state = 'Succeeded', next_attempt_at = NULL,
                    last_error_code = NULL, last_error_message = NULL,
                    updated_at = $updatedAt
                WHERE operation_id = $operationId;
                """, cancellationToken,
			("$operationId", operationId.ToString()),
			("$updatedAt", now.ToString("O")));

		await transaction.CommitAsync(cancellationToken);
		return result;
	}

	public async Task<LocalOperationResult?> GetOperationResultAsync(
		OperationId operationId,
		CancellationToken cancellationToken = default) {
		await InitializeAsync(cancellationToken);
		await using var connection = await OpenConnectionCoreAsync(cancellationToken);
		return await ReadOperationResultAsync(connection, null, operationId, cancellationToken);
	}

	public async Task UpsertSkillStateAsync(
		LocalSkillState state,
		CancellationToken cancellationToken = default) {
		ArgumentNullException.ThrowIfNull(state);
		await InitializeAsync(cancellationToken);
		await using var connection = await OpenConnectionCoreAsync(cancellationToken);
		await SqliteCommands.ExecuteAsync(connection, null,
			"""
            INSERT INTO local_skill_state (
                skill_id, applied_revision_id, tombstone_revision_id, name, updated_at)
            VALUES (
                $skillId, $appliedRevisionId, $tombstoneRevisionId, $name, $updatedAt)
            ON CONFLICT(skill_id) DO UPDATE SET
                applied_revision_id = excluded.applied_revision_id,
                tombstone_revision_id = excluded.tombstone_revision_id,
                name = excluded.name,
                updated_at = excluded.updated_at;
            """, cancellationToken,
			("$skillId", state.SkillId.ToString()),
			("$appliedRevisionId", state.AppliedRevisionId?.ToString()),
			("$tombstoneRevisionId", state.TombstoneRevisionId?.ToString()),
			("$name", state.Name),
			("$updatedAt", state.UpdatedAt.ToString("O")));
	}

	public async Task<LocalSkillState?> GetSkillStateAsync(
		SkillId skillId,
		CancellationToken cancellationToken = default) {
		await InitializeAsync(cancellationToken);
		await using var connection = await OpenConnectionCoreAsync(cancellationToken);
		await using var command = connection.CreateCommand();
		command.CommandText = "SELECT * FROM local_skill_state WHERE skill_id = $skillId;";
		AddText(command, "$skillId", skillId.ToString());
		await using var reader = await command.ExecuteReaderAsync(cancellationToken);
		return await reader.ReadAsync(cancellationToken) ? ReadSkillState(reader) : null;
	}

	public async Task<IReadOnlyList<LocalSkillState>> ListSkillStatesAsync(
		CancellationToken cancellationToken = default) {
		await InitializeAsync(cancellationToken);
		await using var connection = await OpenConnectionCoreAsync(cancellationToken);
		await using var command = connection.CreateCommand();
		command.CommandText = "SELECT * FROM local_skill_state ORDER BY skill_id;";
		await using var reader = await command.ExecuteReaderAsync(cancellationToken);
		var states = new List<LocalSkillState>();
		while (await reader.ReadAsync(cancellationToken)) {
			states.Add(ReadSkillState(reader));
		}

		return states;
	}

	public async Task<long> GetServerCursorAsync(CancellationToken cancellationToken = default) {
		await InitializeAsync(cancellationToken);
		await using var connection = await OpenConnectionCoreAsync(cancellationToken);
		return await ReadCursorAsync(connection, null, cancellationToken);
	}

	public async Task<LocalEventRecordResult> RecordProcessedEventAsync(
		Guid eventId,
		long cursor,
		DateTimeOffset? processedAt = null,
		CancellationToken cancellationToken = default) {
		if (eventId == Guid.Empty) {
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

		await using (var insert = connection.CreateCommand()) {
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

		if (isNew && cursor > currentCursor) {
			await SqliteCommands.ExecuteAsync(connection, sqliteTransaction,
				"UPDATE local_server_cursor SET cursor = $cursor WHERE singleton = 1 AND cursor < $cursor;", cancellationToken,
				("$cursor", cursor));
			currentCursor = cursor;
		}

		await transaction.CommitAsync(cancellationToken);
		return new LocalEventRecordResult(isNew, cursor, currentCursor);
	}

	public async Task<long> AdvanceServerCursorAsync(
		long cursor,
		CancellationToken cancellationToken = default) {
		ArgumentOutOfRangeException.ThrowIfNegative(cursor);
		await InitializeAsync(cancellationToken);
		await using var connection = await OpenConnectionCoreAsync(cancellationToken);
		await SqliteCommands.ExecuteAsync(connection, null,
			"UPDATE local_server_cursor SET cursor = $cursor WHERE singleton = 1 AND cursor < $cursor;", cancellationToken,
			("$cursor", cursor));
		return await ReadCursorAsync(connection, null, cancellationToken);
	}

	public async ValueTask DisposeAsync() {
		initializeGate.Dispose();
		await ValueTask.CompletedTask;
	}

	private async Task UpdateOutboxStateAsync(
		OperationId operationId,
		LocalOutboxState state,
		DateTimeOffset? nextAttemptAt,
		string? errorCode,
		string? errorMessage,
		CancellationToken cancellationToken) {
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
		if (await command.ExecuteNonQueryAsync(cancellationToken) == 0) {
			throw new KeyNotFoundException($"Outbox operation {operationId} does not exist.");
		}
	}

	private static async Task<LocalOperationResult> InsertOperationResultAsync(
		SqliteConnection connection,
		SqliteTransaction transaction,
		LocalOperationResult result,
		CancellationToken cancellationToken) {
		var existing = await ReadOperationResultAsync(connection, transaction, result.OperationId, cancellationToken);
		if (existing is not null) {
			if (!string.Equals(existing.Outcome, result.Outcome, StringComparison.Ordinal) ||
				!string.Equals(existing.ResponseJson, result.ResponseJson, StringComparison.Ordinal)) {
				throw new InvalidOperationException(
					$"Operation result {result.OperationId} was already recorded with different data.");
			}

			return existing;
		}

		await SqliteCommands.ExecuteAsync(connection, transaction,
			"""
            INSERT INTO local_operation_results (operation_id, outcome, response_json, recorded_at)
            VALUES ($operationId, $outcome, $responseJson, $recordedAt);
            """, cancellationToken,
			("$operationId", result.OperationId.ToString()),
			("$outcome", result.Outcome),
			("$responseJson", result.ResponseJson),
			("$recordedAt", result.RecordedAt.ToString("O")));
		return result;
	}

	private async Task<LocalOutboxEntry?> ReadOutboxByOperationAsync(
		SqliteConnection connection,
		SqliteTransaction? transaction,
		OperationId operationId,
		CancellationToken cancellationToken) {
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
		CancellationToken cancellationToken) {
		await using var reader = await command.ExecuteReaderAsync(cancellationToken);
		var entries = new List<LocalOutboxEntry>();
		while (await reader.ReadAsync(cancellationToken)) {
			entries.Add(ReadOutbox(reader));
		}

		return entries;
	}

	private LocalOutboxEntry ReadOutbox(SqliteDataReader reader) {
		var operationId = new OperationId(ParseGuid(reader.GetString(0), "operation_id"));
		var skillId = new SkillId(ParseGuid(reader.GetString(1), "skill_id"));
		RevisionId? expectedBase = reader.IsDBNull(2)
			? null
			: new RevisionId(ParseGuid(reader.GetString(2), "expected_base_revision_id"));
		if (!Enum.TryParse<LocalOperationKind>(reader.GetString(3), out var kind) ||
			!Enum.IsDefined(kind)) {
			throw new InvalidDataException("The local outbox contains an unknown operation kind.");
		}

		var snapshot = LocalSnapshot.FromJson(reader.GetString(4), limits).ToPortable(limits);
		ValidateSharedSnapshot(snapshot);
		if (snapshot.SkillId != skillId) {
			throw new InvalidDataException("The local outbox snapshot has a different skill ID.");
		}

		if (!Enum.TryParse<LocalOutboxState>(reader.GetString(5), out var state) || !Enum.IsDefined(state)) {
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
			reader.IsDBNull(3) ? null : reader.GetString(3),
			ParseDate(reader.GetString(4), "updated_at"));

	private static RevisionId? ReadNullableRevision(SqliteDataReader reader, int ordinal) =>
		reader.IsDBNull(ordinal) ? null : new RevisionId(ParseGuid(reader.GetString(ordinal), reader.GetName(ordinal)));

	private static async Task<LocalOperationResult?> ReadOperationResultAsync(
		SqliteConnection connection,
		SqliteTransaction? transaction,
		OperationId operationId,
		CancellationToken cancellationToken) {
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
		SqliteTransaction? transaction,
		CancellationToken cancellationToken) {
		await using var command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "SELECT cursor FROM local_server_cursor WHERE singleton = 1;";
		return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
	}

	private static async Task EnsureMigrationTableAsync(
		SqliteConnection connection,
		CancellationToken cancellationToken) {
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
		CancellationToken cancellationToken) {
		await using var command = connection.CreateCommand();
		command.CommandText = $"SELECT version FROM {MigrationTable};";
		await using var reader = await command.ExecuteReaderAsync(cancellationToken);
		var versions = new HashSet<int>();
		while (await reader.ReadAsync(cancellationToken)) {
			versions.Add(reader.GetInt32(0));
		}

		return versions;
	}

	private async Task<SqliteConnection> OpenConnectionCoreAsync(CancellationToken cancellationToken) {
		var builder = new SqliteConnectionStringBuilder {
			DataSource = databasePath,
			Mode = SqliteOpenMode.ReadWriteCreate,
			Cache = SqliteCacheMode.Private,
			Pooling = false,
		};
		var connection = new SqliteConnection(builder.ToString());
		try {
			await connection.OpenAsync(cancellationToken);
			await SqliteCommands.ExecuteAsync(connection, null,
				"PRAGMA foreign_keys = ON; PRAGMA journal_mode = WAL; PRAGMA busy_timeout = 5000;", cancellationToken);
			return connection;
		} catch {
			await connection.DisposeAsync();
			throw;
		}
	}

	private static void ValidateSharedSnapshot(PortableSkillSnapshot snapshot) {
		if (snapshot.Scope != SkillScope.Shared) {
			throw new NotSupportedException("Local-only skill content is not part of the shared synchronization cache.");
		}
	}

	private void RestrictDatabaseFiles() {
		RestrictFile(databasePath);
		RestrictFile(databasePath + "-wal");
		RestrictFile(databasePath + "-shm");
	}

	private static Guid ParseGuid(string value, string field) {
		if (Guid.TryParse(value, out var result) && result != Guid.Empty) {
			return result;
		}

		throw new InvalidDataException($"The local database contains an invalid {field}.");
	}

	private static DateTimeOffset ParseDate(string value, string field) {
		if (DateTimeOffset.TryParse(
				value,
				CultureInfo.InvariantCulture,
				DateTimeStyles.RoundtripKind,
				out var result)) {
			return result;
		}

		throw new InvalidDataException($"The local database contains an invalid {field} timestamp.");
	}

	private static void AddText(SqliteCommand command, string name, string value) =>
		command.Parameters.Add(name, SqliteType.Text).Value = value;

	private static void AddNullableText(SqliteCommand command, string name, string? value) =>
		command.Parameters.Add(name, SqliteType.Text).Value = value is null ? DBNull.Value : value;

	private static void RestrictDirectory(string path) {
		if (!OperatingSystem.IsWindows()) {
			File.SetUnixFileMode(path, OwnerDirectoryMode);
		}
	}

	private static void RestrictFile(string path) {
		if (!OperatingSystem.IsWindows() && File.Exists(path)) {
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
                applied_revision_id TEXT NULL,
                tombstone_revision_id TEXT NULL,
                name TEXT NULL,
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