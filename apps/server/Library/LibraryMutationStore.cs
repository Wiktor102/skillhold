using System.Text.Json;
using Microsoft.Data.Sqlite;
using Skillhold.Contracts.Transport;

namespace Skillhold.Server.Library;

internal sealed class LibraryMutationStore(
	LibraryDatabase database,
	TimeProvider timeProvider) {
	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

	public async Task<LibraryMutationResponse?> ReplayAsync(
		Guid operationId,
		string requestHash,
		CancellationToken cancellationToken) {
		await using var connection = await database.OpenConnectionAsync(cancellationToken);
		return await ReplayAsync(connection, null, operationId, requestHash, cancellationToken);
	}

	public async Task<LibraryMutationResponse> CreateAsync(
		PreparedLibraryRevision revision,
		string requestHash,
		CancellationToken cancellationToken) {
		await using var connection = await database.OpenConnectionAsync(cancellationToken);
		await using var transaction = connection.BeginTransaction(deferred: false);
		var replay = await ReplayAsync(connection, transaction, revision.OperationId, requestHash, cancellationToken);
		if (replay is not null) {
			await transaction.RollbackAsync(cancellationToken);
			return replay;
		}

		var previous = await ReadCurrentAsync(connection, transaction, revision.SkillId, cancellationToken);
		await RejoinPromotedLocalExceptionsAsync(connection, transaction, revision, cancellationToken);
		if (previous is not null) {
			await using var stopped = connection.CreateCommand(); stopped.Transaction = transaction;
			stopped.CommandText = "DELETE FROM skill_sharing_policy WHERE skill_id=$s";
			stopped.Parameters.AddWithValue("$s", revision.SkillId.ToString("D"));
			if (previous.Value.IsDeleted || await stopped.ExecuteNonQueryAsync(cancellationToken) != 1)
				throw new LibraryException(409, "skill_already_shared", "This identity already belongs to a shared skill. Use its sharing actions.");
			await InsertRevisionAsync(connection, transaction, revision, previous.Value.RevisionId, cancellationToken);
			await ExecuteAsync(connection, transaction, "UPDATE skills SET name=$n,canonical_revision_id=$r,is_deleted=0,updated_at=$t WHERE skill_id=$s", cancellationToken,
				("$n", revision.Name), ("$r", revision.RevisionId.ToString("D")), ("$t", Format(timeProvider.GetUtcNow())), ("$s", revision.SkillId.ToString("D")));
			var reshared = new LibraryMutationResponse(revision.OperationId, revision.SkillId, revision.RevisionId, "published");
			await InsertCommittedRecordsAsync(connection, transaction, revision, requestHash, "create", "revision-published", reshared, cancellationToken);
			await transaction.CommitAsync(cancellationToken);
			return reshared;
		}
		var now = Format(timeProvider.GetUtcNow());
		await ExecuteAsync(connection, transaction, """
            INSERT INTO skills (
                skill_id, name, canonical_revision_id, is_deleted, validation_status,
                created_at, updated_at)
            VALUES ($skillId, $name, NULL, 0, 'valid', $now, $now);
            """, cancellationToken,
			("$skillId", revision.SkillId.ToString("D")),
			("$name", revision.Name),
			("$now", now));
		await InsertRevisionAsync(connection, transaction, revision, null, cancellationToken);
		await ExecuteAsync(connection, transaction, """
            UPDATE skills
               SET canonical_revision_id = $revisionId
             WHERE skill_id = $skillId;
            """, cancellationToken,
			("$revisionId", revision.RevisionId.ToString("D")),
			("$skillId", revision.SkillId.ToString("D")));

		var result = new LibraryMutationResponse(
			revision.OperationId,
			revision.SkillId,
			revision.RevisionId,
			"published");
		await InsertCommittedRecordsAsync(
			connection,
			transaction,
			revision,
			requestHash,
			"create",
			"revision-published",
			result,
			cancellationToken);
		await transaction.CommitAsync(cancellationToken);
		return result;
	}

	private static async Task RejoinPromotedLocalExceptionsAsync(
		SqliteConnection connection,
		SqliteTransaction transaction,
		PreparedLibraryRevision revision,
		CancellationToken cancellationToken) {
		if (!revision.Source.StartsWith("device:", StringComparison.Ordinal) ||
			!Guid.TryParse(revision.Source[7..], out var deviceId)) return;

		var replacements = new List<DeploymentSelection>();
		await using (var candidates = connection.CreateCommand()) {
			candidates.Transaction = transaction;
			candidates.CommandText = """
                SELECT s.selection_json, o.observation_json
                  FROM device_deployment_selections s
                  JOIN skill_sharing_policy p ON p.skill_id=s.skill_id
                  JOIN device_deployment_observations o
                    ON o.device_id=s.device_id AND o.target_id=s.target_id AND o.skill_id=s.skill_id
                 WHERE s.device_id=$d AND s.target_id='agents';
                """;
			candidates.Parameters.AddWithValue("$d", deviceId.ToString("D"));
			await using var reader = await candidates.ExecuteReaderAsync(cancellationToken);
			while (await reader.ReadAsync(cancellationToken)) {
				var selection = JsonSerializer.Deserialize<DeploymentSelection>(reader.GetString(0), JsonOptions);
				var observation = JsonSerializer.Deserialize<DeploymentObservation>(reader.GetString(1), JsonOptions);
				if (selection?.Action != "keep-local" || observation?.Status != "local" ||
					observation.OperationId != selection.OperationId || observation.LocalSkillId != revision.SkillId) continue;

				// Explicit promotion retires only this computer's completed exception for this identity.
				// A same-identity promotion rejoins only after complete-folder equality is checked.
				var sameIdentity = selection.SkillId == revision.SkillId;
				replacements.Add(selection with {
					Enabled = sameIdentity,
					OperationId = revision.OperationId,
					Action = sameIdentity ? "reshare" : "reshared-local",
					ExpectedSharedRevisionId = sameIdentity ? revision.RevisionId : selection.ExpectedSharedRevisionId,
					ExpectedLocalRevisionId = observation.LocalRevisionId,
					LocalSkillId = revision.SkillId,
				});
			}
		}
		foreach (var selection in replacements) {
			await ExecuteAsync(connection, transaction, """
                UPDATE device_deployment_selections
                   SET selection_json=$j, operation_id=$o
                 WHERE device_id=$d AND target_id='agents' AND skill_id=$s;
                """, cancellationToken,
				("$j", JsonSerializer.Serialize(selection, JsonOptions)),
				("$o", revision.OperationId.ToString("D")),
				("$d", deviceId.ToString("D")),
				("$s", selection.SkillId.ToString("D")));
		}
	}

	public async Task<LibraryMutationResponse> PublishAsync(
		PreparedLibraryRevision revision,
		Guid expectedBaseRevisionId,
		string requestHash,
		string kind,
		CancellationToken cancellationToken) {
		await using var connection = await database.OpenConnectionAsync(cancellationToken);
		await using var transaction = connection.BeginTransaction(deferred: false);
		var replay = await ReplayAsync(connection, transaction, revision.OperationId, requestHash, cancellationToken);
		if (replay is not null) {
			await transaction.RollbackAsync(cancellationToken);
			return replay;
		}

		await ValidateScopeAsync(connection, transaction, revision.SkillId, revision.Source, revision.OperationId, revision.IsTombstone, cancellationToken);
		var current = await ReadCurrentAsync(connection, transaction, revision.SkillId, cancellationToken);
		if (current is null) {
			throw new LibraryException(404, "skill_not_found", "The skill was not found.");
		}

		var parentExists = await RevisionBelongsToSkillAsync(
			connection,
			transaction,
			revision.SkillId,
			expectedBaseRevisionId,
			cancellationToken);
		await InsertRevisionAsync(
			connection,
			transaction,
			revision,
			parentExists ? expectedBaseRevisionId : null,
			cancellationToken);

		LibraryMutationResponse result;
		if (current.Value.RevisionId == expectedBaseRevisionId) {
			await ExecuteAsync(connection, transaction, """
                UPDATE skills
                   SET name = $name,
                       canonical_revision_id = $revisionId,
                       is_deleted = $isDeleted,
                       validation_status = 'valid',
                       validation_detail = NULL,
                       updated_at = $updatedAt
                 WHERE skill_id = $skillId;
                """, cancellationToken,
				("$name", revision.Name),
				("$revisionId", revision.RevisionId.ToString("D")),
				("$isDeleted", revision.IsTombstone ? 1 : 0),
				("$updatedAt", Format(revision.CreatedAt)),
				("$skillId", revision.SkillId.ToString("D")));
			result = new(
				revision.OperationId,
				revision.SkillId,
				revision.RevisionId,
				"published");
			await InsertCommittedRecordsAsync(
				connection,
				transaction,
				revision,
				requestHash,
				kind,
				revision.IsTombstone ? "skill-deleted" : "revision-published",
				result,
				cancellationToken);
		} else {
			var conflictId = Guid.NewGuid();
			await ExecuteAsync(connection, transaction, """
                INSERT INTO library_conflicts (
                    conflict_id, skill_id, canonical_revision_id, incoming_revision_id,
                    expected_base_revision_id, status, created_at)
                VALUES (
                    $conflictId, $skillId, $canonicalRevisionId, $incomingRevisionId,
                    $expectedBaseRevisionId, 'open', $createdAt);
                """, cancellationToken,
				("$conflictId", conflictId.ToString("D")),
				("$skillId", revision.SkillId.ToString("D")),
				("$canonicalRevisionId", current.Value.RevisionId.ToString("D")),
				("$incomingRevisionId", revision.RevisionId.ToString("D")),
				("$expectedBaseRevisionId", expectedBaseRevisionId.ToString("D")),
				("$createdAt", Format(revision.CreatedAt)));
			result = new(
				revision.OperationId,
				revision.SkillId,
				revision.RevisionId,
				"conflict",
				conflictId);
			await InsertCommittedRecordsAsync(
				connection,
				transaction,
				revision,
				requestHash,
				kind,
				"conflict-detected",
				result,
				cancellationToken);
		}

		await transaction.CommitAsync(cancellationToken);
		return result;
	}

	public async Task ValidatePublishingScopeAsync(Guid skillId, string source, Guid operationId, bool isTombstone, CancellationToken cancellationToken) {
		await using var connection = await database.OpenConnectionAsync(cancellationToken);
		await ValidateScopeAsync(connection, null, skillId, source, operationId, isTombstone, cancellationToken);
	}

	private static async Task ValidateScopeAsync(SqliteConnection connection, SqliteTransaction? transaction, Guid skillId,
		string source, Guid operationId, bool isTombstone, CancellationToken cancellationToken) {
		await using (var sharing = connection.CreateCommand()) {
			sharing.Transaction = transaction;
			sharing.CommandText = "SELECT 1 FROM skill_sharing_policy WHERE skill_id=$s";
			sharing.Parameters.AddWithValue("$s", skillId.ToString("D"));
			if (await sharing.ExecuteScalarAsync(cancellationToken) is not null && !isTombstone)
				throw new LibraryException(409, "sharing_stopped", "Sharing has stopped. The pending edit remains on its computer.");
		}
		if (source.StartsWith("device:", StringComparison.Ordinal)) {
			await using var following = connection.CreateCommand(); following.Transaction = transaction;
			following.CommandText = "SELECT selection_json FROM device_deployment_selections WHERE device_id=$d AND target_id='agents' AND skill_id=$s";
			following.Parameters.AddWithValue("$d", source[7..]); following.Parameters.AddWithValue("$s", skillId.ToString("D"));
			if (await following.ExecuteScalarAsync(cancellationToken) is string selected) {
				var policy = JsonSerializer.Deserialize<DeploymentSelection>(selected, JsonOptions);
				if (policy?.Action == "keep-local")
					throw new LibraryException(409, "computer_specific", "This computer keeps its own version. Its edit remains local.");
				if (policy?.Action is "use-shared" or "use-local-everywhere" && policy.OperationId != operationId) {
					await using var applied = connection.CreateCommand(); applied.Transaction = transaction;
					applied.CommandText = "SELECT observation_json FROM device_deployment_observations WHERE device_id=$d AND target_id='agents' AND skill_id=$s";
					applied.Parameters.AddWithValue("$d", source[7..]); applied.Parameters.AddWithValue("$s", skillId.ToString("D"));
					var observed = await applied.ExecuteScalarAsync(cancellationToken) as string;
					var observation = observed is null ? null : JsonSerializer.Deserialize<DeploymentObservation>(observed, JsonOptions);
					if (observation?.OperationId != policy.OperationId || observation.Status != "applied")
						throw new LibraryException(409, "scope_change_pending", "This computer must finish its scope change before publishing another edit.");
				}
			}
		}
	}

	public async Task<CurrentSkill?> GetCurrentAsync(
		Guid skillId,
		CancellationToken cancellationToken) {
		await using var connection = await database.OpenConnectionAsync(cancellationToken);
		return await ReadCurrentAsync(connection, null, skillId, cancellationToken);
	}

	public async Task AcknowledgeJournalAsync(
		Guid operationId,
		CancellationToken cancellationToken) {
		await using var connection = await database.OpenConnectionAsync(cancellationToken);
		await using var command = connection.CreateCommand();
		command.CommandText = """
            UPDATE library_journal
               SET state = 'acknowledged', updated_at = $updatedAt
             WHERE operation_id = $operationId;
            """;
		command.Parameters.AddWithValue("$updatedAt", Format(timeProvider.GetUtcNow()));
		command.Parameters.AddWithValue("$operationId", operationId.ToString("D"));
		await command.ExecuteNonQueryAsync(cancellationToken);
	}

	public async Task<LibraryConflictRecord> GetConflictAsync(
		Guid conflictId,
		CancellationToken cancellationToken) {
		await using var connection = await database.OpenConnectionAsync(cancellationToken);
		await using var command = connection.CreateCommand();
		command.CommandText = """
            SELECT skill_id, canonical_revision_id, incoming_revision_id,
                   expected_base_revision_id, status
              FROM library_conflicts
             WHERE conflict_id = $conflictId;
            """;
		command.Parameters.AddWithValue("$conflictId", conflictId.ToString("D"));
		await using var reader = await command.ExecuteReaderAsync(cancellationToken);
		if (!await reader.ReadAsync(cancellationToken)) {
			throw new LibraryException(404, "conflict_not_found", "The conflict was not found.");
		}

		return new(
			conflictId,
			LibraryRepository.ReadGuid(reader, 0),
			LibraryRepository.ReadGuid(reader, 1),
			LibraryRepository.ReadGuid(reader, 2),
			LibraryRepository.ReadGuid(reader, 3),
			reader.GetString(4));
	}

	public async Task<LibraryMutationResponse> ResolveConflictAsync(
		Guid conflictId,
		Guid originalSkillId,
		Guid expectedBaseRevisionId,
		LibraryConflictResolution resolution,
		PreparedLibraryRevision revision,
		string requestHash,
		CancellationToken cancellationToken) {
		await using var connection = await database.OpenConnectionAsync(cancellationToken);
		await using var transaction = connection.BeginTransaction(deferred: false);
		var replay = await ReplayAsync(connection, transaction, revision.OperationId, requestHash, cancellationToken);
		if (replay is not null) {
			await transaction.RollbackAsync(cancellationToken);
			return replay;
		}

		var current = await ReadCurrentAsync(connection, transaction, originalSkillId, cancellationToken) ??
			throw new LibraryException(404, "skill_not_found", "The conflicted skill was not found.");
		if (current.RevisionId != expectedBaseRevisionId) {
			throw new LibraryException(409, "conflict_base_changed", "The canonical skill changed after this resolution was prepared.");
		}

		await using (var conflict = connection.CreateCommand()) {
			conflict.Transaction = transaction;
			conflict.CommandText = """
                SELECT status FROM library_conflicts
                 WHERE conflict_id = $conflictId AND skill_id = $skillId;
                """;
			conflict.Parameters.AddWithValue("$conflictId", conflictId.ToString("D"));
			conflict.Parameters.AddWithValue("$skillId", originalSkillId.ToString("D"));
			var status = await conflict.ExecuteScalarAsync(cancellationToken) as string;
			if (status is null) {
				throw new LibraryException(404, "conflict_not_found", "The conflict was not found.");
			}

			if (!string.Equals(status, "open", StringComparison.Ordinal)) {
				throw new LibraryException(409, "conflict_resolved", "The conflict was already resolved.");
			}
		}

		// Retention refers to the exact canonical revision selected when sharing stopped.
		// Even keeping canonical would replace that revision and strand pending keepers.
		if (resolution != LibraryConflictResolution.KeepBoth) {
			await ValidateScopeAsync(connection, transaction, originalSkillId, "conflict-resolution", revision.OperationId, false, cancellationToken);
		}

		if (resolution == LibraryConflictResolution.KeepBoth) {
			var now = Format(revision.CreatedAt);
			await ExecuteAsync(connection, transaction, """
                INSERT INTO skills (
                    skill_id, name, canonical_revision_id, is_deleted, validation_status,
                    created_at, updated_at)
                VALUES ($skillId, $name, NULL, $isDeleted, 'valid', $now, $now);
                """, cancellationToken,
				("$skillId", revision.SkillId.ToString("D")),
				("$name", revision.Name),
				("$isDeleted", revision.IsTombstone ? 1 : 0),
				("$now", now));
			await InsertRevisionAsync(connection, transaction, revision, null, cancellationToken);
			await ExecuteAsync(connection, transaction, """
                UPDATE skills SET canonical_revision_id = $revisionId WHERE skill_id = $skillId;
                """, cancellationToken,
				("$revisionId", revision.RevisionId.ToString("D")),
				("$skillId", revision.SkillId.ToString("D")));
		} else {
			if (revision.SkillId != originalSkillId) {
				throw new InvalidOperationException("A replacement conflict revision must retain the skill ID.");
			}

			await InsertRevisionAsync(connection, transaction, revision, expectedBaseRevisionId, cancellationToken);
			await ExecuteAsync(connection, transaction, """
                UPDATE skills
                   SET name = $name, canonical_revision_id = $revisionId,
                       is_deleted = $isDeleted, validation_status = 'valid',
                       validation_detail = NULL, updated_at = $updatedAt
                 WHERE skill_id = $skillId;
                """, cancellationToken,
				("$name", revision.Name),
				("$revisionId", revision.RevisionId.ToString("D")),
				("$isDeleted", revision.IsTombstone ? 1 : 0),
				("$updatedAt", Format(revision.CreatedAt)),
				("$skillId", originalSkillId.ToString("D")));
		}

		await ExecuteAsync(connection, transaction, """
            UPDATE library_conflicts
               SET status = 'resolved', resolution_operation_id = $operationId,
                   resolution_revision_id = $revisionId, resolved_at = $resolvedAt
             WHERE conflict_id = $conflictId;
            """, cancellationToken,
			("$operationId", revision.OperationId.ToString("D")),
			("$revisionId", revision.RevisionId.ToString("D")),
			("$resolvedAt", Format(revision.CreatedAt)),
			("$conflictId", conflictId.ToString("D")));

		var result = new LibraryMutationResponse(
			revision.OperationId,
			revision.SkillId,
			revision.RevisionId,
			resolution == LibraryConflictResolution.KeepBoth ? "created-from-conflict" : "resolved");
		await InsertCommittedRecordsAsync(
			connection,
			transaction,
			revision,
			requestHash,
			"resolve-conflict",
			"conflict-resolved",
			result,
			cancellationToken);
		await ExecuteAsync(connection, transaction, """
            UPDATE library_change_log SET conflict_id = $conflictId
             WHERE operation_id = $operationId AND kind = 'conflict-resolved';
            """, cancellationToken,
			("$conflictId", conflictId.ToString("D")),
			("$operationId", revision.OperationId.ToString("D")));
		if (resolution == LibraryConflictResolution.KeepBoth) {
			// The new skill's event cannot release clients blocked on the original skill.
			await ExecuteAsync(connection, transaction, """
                INSERT INTO library_change_log (
                    event_id, kind, skill_id, revision_id, operation_id, committed_at, conflict_id)
                VALUES ($eventId, 'conflict-resolved', $skillId, $revisionId, $operationId, $committedAt, $conflictId);
                """, cancellationToken,
				("$eventId", Guid.NewGuid().ToString("D")),
				("$skillId", originalSkillId.ToString("D")),
				("$revisionId", expectedBaseRevisionId.ToString("D")),
				("$operationId", revision.OperationId.ToString("D")),
				("$committedAt", Format(revision.CreatedAt)),
				("$conflictId", conflictId.ToString("D")));
		}
		await transaction.CommitAsync(cancellationToken);
		return result;
	}

	private static async Task<CurrentSkill?> ReadCurrentAsync(
		SqliteConnection connection,
		SqliteTransaction? transaction,
		Guid skillId,
		CancellationToken cancellationToken) {
		await using var command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = """
            SELECT name, canonical_revision_id, is_deleted
              FROM skills
             WHERE skill_id = $skillId;
            """;
		command.Parameters.AddWithValue("$skillId", skillId.ToString("D"));
		await using var reader = await command.ExecuteReaderAsync(cancellationToken);
		return await reader.ReadAsync(cancellationToken)
			? new CurrentSkill(reader.GetString(0), LibraryRepository.ReadGuid(reader, 1), reader.GetInt64(2) != 0)
			: null;
	}

	private static async Task<bool> RevisionBelongsToSkillAsync(
		SqliteConnection connection,
		SqliteTransaction transaction,
		Guid skillId,
		Guid revisionId,
		CancellationToken cancellationToken) {
		await using var command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = """
            SELECT 1 FROM skill_revisions
             WHERE skill_id = $skillId AND revision_id = $revisionId;
            """;
		command.Parameters.AddWithValue("$skillId", skillId.ToString("D"));
		command.Parameters.AddWithValue("$revisionId", revisionId.ToString("D"));
		return await command.ExecuteScalarAsync(cancellationToken) is not null;
	}

	private static async Task InsertRevisionAsync(
		SqliteConnection connection,
		SqliteTransaction transaction,
		PreparedLibraryRevision revision,
		Guid? parentRevisionId,
		CancellationToken cancellationToken) {
		await ExecuteAsync(connection, transaction, """
            INSERT INTO skill_revisions (
                revision_id, skill_id, parent_revision_id, operation_id, name,
                manifest_json, storage_key, is_tombstone, description, provenance,
                source, created_at)
            VALUES (
                $revisionId, $skillId, $parentRevisionId, $operationId, $name,
                $manifestJson, $storageKey, $isTombstone, $description, $provenance,
                $source, $createdAt);
            """, cancellationToken,
			("$revisionId", revision.RevisionId.ToString("D")),
			("$skillId", revision.SkillId.ToString("D")),
			("$parentRevisionId", DbValue(parentRevisionId?.ToString("D"))),
			("$operationId", revision.OperationId.ToString("D")),
			("$name", revision.Name),
			("$manifestJson", revision.ManifestJson),
			("$storageKey", DbValue(revision.StorageKey)),
			("$isTombstone", revision.IsTombstone ? 1 : 0),
			("$description", DbValue(revision.Description)),
			("$provenance", DbValue(revision.Provenance)),
			("$source", revision.Source),
			("$createdAt", Format(revision.CreatedAt)));
	}

	private static async Task InsertCommittedRecordsAsync(
		SqliteConnection connection,
		SqliteTransaction transaction,
		PreparedLibraryRevision revision,
		string requestHash,
		string kind,
		string changeKind,
		LibraryMutationResponse result,
		CancellationToken cancellationToken) {
		if (revision.OwnsStorage && revision.StorageKey is not null) {
			await ExecuteAsync(connection, transaction, """
                INSERT INTO library_journal (
                    operation_id, skill_id, revision_id, storage_key,
                    manifest_json, state, updated_at)
                VALUES (
                    $operationId, $skillId, $revisionId, $storageKey,
                    $manifestJson, 'committed', $updatedAt);
                """, cancellationToken,
				("$operationId", revision.OperationId.ToString("D")),
				("$skillId", revision.SkillId.ToString("D")),
				("$revisionId", revision.RevisionId.ToString("D")),
				("$storageKey", revision.StorageKey),
				("$manifestJson", revision.ManifestJson),
				("$updatedAt", Format(revision.CreatedAt)));
		}

		await ExecuteAsync(connection, transaction, """
            INSERT INTO library_operations (
                operation_id, request_hash, kind, skill_id, outcome,
                revision_id, conflict_id, result_json, created_at)
            VALUES (
                $operationId, $requestHash, $kind, $skillId, $outcome,
                $revisionId, $conflictId, $resultJson, $createdAt);
            """, cancellationToken,
			("$operationId", result.OperationId.ToString("D")),
			("$requestHash", requestHash),
			("$kind", kind),
			("$skillId", result.SkillId.ToString("D")),
			("$outcome", result.Outcome),
			("$revisionId", DbValue(result.RevisionId?.ToString("D"))),
			("$conflictId", DbValue(result.ConflictId?.ToString("D"))),
			("$resultJson", JsonSerializer.Serialize(result, JsonOptions)),
			("$createdAt", Format(revision.CreatedAt)));
		await ExecuteAsync(connection, transaction, """
            INSERT INTO library_change_log (
                event_id, kind, skill_id, revision_id, operation_id, committed_at)
            VALUES ($eventId, $kind, $skillId, $revisionId, $operationId, $committedAt);
            """, cancellationToken,
			("$eventId", Guid.NewGuid().ToString("D")),
			("$kind", changeKind),
			("$skillId", revision.SkillId.ToString("D")),
			("$revisionId", revision.RevisionId.ToString("D")),
			("$operationId", revision.OperationId.ToString("D")),
			("$committedAt", Format(revision.CreatedAt)));
	}

	private static async Task<LibraryMutationResponse?> ReplayAsync(
		SqliteConnection connection,
		SqliteTransaction? transaction,
		Guid operationId,
		string requestHash,
		CancellationToken cancellationToken) {
		await using var command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = """
            SELECT request_hash, result_json
              FROM library_operations
             WHERE operation_id = $operationId;
            """;
		command.Parameters.AddWithValue("$operationId", operationId.ToString("D"));
		await using var reader = await command.ExecuteReaderAsync(cancellationToken);
		if (!await reader.ReadAsync(cancellationToken)) {
			return null;
		}

		if (!string.Equals(reader.GetString(0), requestHash, StringComparison.Ordinal)) {
			throw new LibraryException(409, "operation_reused", "The operation ID was already used for a different request.");
		}

		return JsonSerializer.Deserialize<LibraryMutationResponse>(reader.GetString(1), JsonOptions) ??
			throw new InvalidDataException("A stored library operation result is invalid.");
	}

	private static async Task ExecuteAsync(
		SqliteConnection connection,
		SqliteTransaction transaction,
		string sql,
		CancellationToken cancellationToken,
		params (string Name, object? Value)[] parameters) {
		await using var command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = sql;
		foreach (var parameter in parameters) {
			command.Parameters.AddWithValue(parameter.Name, parameter.Value ?? DBNull.Value);
		}

		await command.ExecuteNonQueryAsync(cancellationToken);
	}

	private static object DbValue(string? value) => value is null ? DBNull.Value : value;

	private static string Format(DateTimeOffset value) => value.ToUniversalTime().ToString("O");
}

internal sealed record PreparedLibraryRevision(
	Guid SkillId,
	Guid RevisionId,
	Guid OperationId,
	string Name,
	string ManifestJson,
	string? StorageKey,
	bool IsTombstone,
	string? Description,
	string? Provenance,
	string Source,
	DateTimeOffset CreatedAt,
	bool OwnsStorage = true);

internal readonly record struct CurrentSkill(string Name, Guid RevisionId, bool IsDeleted);

internal sealed record LibraryConflictRecord(
	Guid ConflictId,
	Guid SkillId,
	Guid CanonicalRevisionId,
	Guid IncomingRevisionId,
	Guid ExpectedBaseRevisionId,
	string Status);