using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Skillhold.Contracts.Transport;
using Skillhold.Server.Library;

namespace Skillhold.Server.Devices;

public sealed partial class DeploymentStore {
	// Desired delivery is derived from membership, never from an installation checkbox.
	private async Task EnsureAutomaticAsync(Guid deviceId, CancellationToken ct) {
		await using var connection = await database.OpenConnectionAsync(ct);
		using var transaction = connection.BeginTransaction(deferred: false);
		var skills = new List<(Guid Id, bool Deleted, Guid? Stop, string? Retention, Guid? Keep, Guid? RetainedRevision, Guid Revision)>();
		await using (var command = connection.CreateCommand()) {
			command.Transaction = transaction;
			command.CommandText = """
                SELECT s.skill_id,s.is_deleted,p.operation_id,p.retention,p.keep_on_device_id,p.expected_revision_id,s.canonical_revision_id
                FROM skills s LEFT JOIN skill_sharing_policy p ON p.skill_id=s.skill_id
                """;
			await using var reader = await command.ExecuteReaderAsync(ct);
			while (await reader.ReadAsync(ct)) skills.Add((Guid.Parse(reader.GetString(0)), reader.GetInt64(1) != 0,
				reader.IsDBNull(2) ? null : Guid.Parse(reader.GetString(2)), reader.IsDBNull(3) ? null : reader.GetString(3),
				reader.IsDBNull(4) ? null : Guid.Parse(reader.GetString(4)), reader.IsDBNull(5) ? null : Guid.Parse(reader.GetString(5)), Guid.Parse(reader.GetString(6))));
		}
		foreach (var skill in skills) {
			await using var current = connection.CreateCommand();
			current.Transaction = transaction;
			current.CommandText = "SELECT selection_json FROM device_deployment_selections WHERE device_id=$d AND target_id=$t AND skill_id=$s";
			Key(current, deviceId, "agents", skill.Id);
			var previousJson = await current.ExecuteScalarAsync(ct) as string;
			var previous = previousJson is null ? null : JsonSerializer.Deserialize<DeploymentSelection>(previousJson, Json);
			// A local exception survives global stop-sharing and shared deletion.
			if (previous?.Action == "keep-local") continue;
			if (previous?.Action == "reshared-local" && skill.Stop is not null) continue;
			if (skill.Deleted && previous?.Action == "discard-local" && previous.ExpectedSharedRevisionId == skill.Revision) continue;
			// An explicit replacement finishes retention without restarting sharing.
			if (skill.Stop is not null && previous?.Action == "stop-retain" && previous.ExpectedLocalRevisionId is not null &&
				previous.ExpectedSharedRevisionId == skill.RetainedRevision) continue;
			var action = skill.Stop is not null ? skill.Retention == "keep-all" || skill.Keep == deviceId ? "stop-retain" : "stop-remove"
				: skill.Deleted ? "delete" : "follow";
			if (previous is not null && action == "follow" && previous.Action is not ("stop-retain" or "stop-remove" or "delete" or "reshared-local")) continue;
			var op = StableId($"automatic:{deviceId:D}:{skill.Id:D}:{skill.Stop}:{action}");
			var retainedRevision = skill.Retention == "keep-one" && skill.Keep == deviceId ? skill.RetainedRevision : null;
			if (previous?.OperationId == op && previous.ExpectedSharedRevisionId == retainedRevision) continue;
			var selection = new DeploymentSelection("agents", skill.Id, "shared", action == "follow", "copy", op, action, retainedRevision);
			await WriteSelectionAsync(connection, transaction, deviceId, selection, ct);
		}
		transaction.Commit();
	}

	public async Task<DeploymentSelection> SetSkillActionAsync(Guid deviceId, Guid skillId, DeviceSkillActionRequest request, CancellationToken ct) {
		Invalid(request.OperationId == Guid.Empty || request.ExpectedSharedRevisionId == Guid.Empty ||
			request.Action is not ("keep-local" or "use-shared" or "use-local-everywhere" or "discard-local"));
		await EnsureAutomaticAsync(deviceId, ct);
		await using var connection = await database.OpenConnectionAsync(ct);
		using var transaction = connection.BeginTransaction(deferred: false);
		var fingerprint = JsonSerializer.Serialize(new { deviceId, skillId, request }, Json);
		await using var replay = connection.CreateCommand();
		replay.Transaction = transaction;
		replay.CommandText = "SELECT request_json,result_json FROM device_deployment_operations WHERE operation_id=$o";
		replay.Parameters.AddWithValue("$o", request.OperationId.ToString("D"));
		await using (var reader = await replay.ExecuteReaderAsync(ct)) {
			if (await reader.ReadAsync(ct)) {
				if (reader.GetString(0) != fingerprint) throw new LibraryException(409, "operation_reused", "The operation ID was used for another action.");
				return JsonSerializer.Deserialize<DeploymentSelection>(reader.GetString(1), Json)!;
			}
		}
		await using var stopped = connection.CreateCommand(); stopped.Transaction = transaction;
		stopped.CommandText = "SELECT 1 FROM skill_sharing_policy WHERE skill_id=$s AND expected_revision_id=$r";
		stopped.Parameters.AddWithValue("$s", skillId.ToString("D")); stopped.Parameters.AddWithValue("$r", request.ExpectedSharedRevisionId.ToString("D"));
		var retainingStopped = request.Action == "use-shared" && await stopped.ExecuteScalarAsync(ct) is not null;
		await RequireSharedRevisionAsync(connection, transaction, skillId, request.ExpectedSharedRevisionId, ct, request.Action is "keep-local" or "discard-local" || retainingStopped);
		if (request.Action == "discard-local") {
			await using var deleted = connection.CreateCommand(); deleted.Transaction = transaction;
			deleted.CommandText = "SELECT 1 FROM skills WHERE skill_id=$s AND is_deleted=1";
			deleted.Parameters.AddWithValue("$s", skillId.ToString("D"));
			if (await deleted.ExecuteScalarAsync(ct) is null)
				throw new LibraryException(409, "skill_not_deleted", "Discard is only available after shared deletion.");
		}
		await using var current = connection.CreateCommand();
		current.Transaction = transaction;
		current.CommandText = "SELECT operation_id FROM device_deployment_selections WHERE device_id=$d AND target_id=$t AND skill_id=$s";
		Key(current, deviceId, "agents", skillId);
		if (await current.ExecuteScalarAsync(ct) as string != request.ExpectedOperationId?.ToString("D"))
			throw new LibraryException(409, "selection_changed", "Reload this computer's skill status before trying again.");
		if ((request.Action is "use-local-everywhere" or "discard-local" || retainingStopped) && (request.LocalSkillId is null || request.ExpectedLocalRevisionId is null))
			throw new LibraryException(400, "local_revision_required", "Read the computer's current version first.");
		var selection = new DeploymentSelection("agents", skillId, "shared", true, "copy", request.OperationId,
			retainingStopped ? "stop-retain" : request.Action, request.ExpectedSharedRevisionId, request.ExpectedLocalRevisionId, request.LocalSkillId);
		// Scope resolution closes only conflicts submitted by this computer. The
		// incoming immutable revisions remain retained for history and recovery.
		var conflicts = new List<Guid>();
		await using (var pending = connection.CreateCommand()) {
			pending.Transaction = transaction;
			pending.CommandText = "SELECT c.conflict_id FROM library_conflicts c JOIN skill_revisions r ON r.revision_id=c.incoming_revision_id WHERE c.skill_id=$s AND c.status='open' AND r.source=$source";
			pending.Parameters.AddWithValue("$s", skillId.ToString("D")); pending.Parameters.AddWithValue("$source", $"device:{deviceId:D}");
			await using var reader = await pending.ExecuteReaderAsync(ct);
			while (await reader.ReadAsync(ct)) conflicts.Add(Guid.Parse(reader.GetString(0)));
		}
		foreach (var conflict in conflicts) {
			await using var close = connection.CreateCommand(); close.Transaction = transaction;
			close.CommandText = """
                UPDATE library_conflicts SET status='resolved',resolution_operation_id=$o,resolution_revision_id=$r,resolved_at=$at WHERE conflict_id=$c;
                INSERT INTO library_change_log(event_id,kind,skill_id,revision_id,operation_id,committed_at,conflict_id) VALUES($e,'conflict-resolved',$s,$r,$o,$at,$c);
                """;
			close.Parameters.AddWithValue("$o", request.OperationId.ToString("D")); close.Parameters.AddWithValue("$r", request.ExpectedSharedRevisionId.ToString("D"));
			close.Parameters.AddWithValue("$at", timeProvider.GetUtcNow().ToString("O")); close.Parameters.AddWithValue("$c", conflict.ToString("D"));
			close.Parameters.AddWithValue("$e", StableId($"scope:{request.OperationId}:{conflict}").ToString("D")); close.Parameters.AddWithValue("$s", skillId.ToString("D"));
			await close.ExecuteNonQueryAsync(ct);
		}
		await WriteSelectionAsync(connection, transaction, deviceId, selection, ct);
		await using var save = connection.CreateCommand();
		save.Transaction = transaction;
		save.CommandText = "INSERT INTO device_deployment_operations(operation_id,device_id,request_json,result_json) VALUES($o,$d,$r,$j)";
		save.Parameters.AddWithValue("$o", request.OperationId.ToString("D"));
		save.Parameters.AddWithValue("$d", deviceId.ToString("D"));
		save.Parameters.AddWithValue("$r", fingerprint);
		save.Parameters.AddWithValue("$j", JsonSerializer.Serialize(selection, Json));
		await save.ExecuteNonQueryAsync(ct);
		transaction.Commit();
		return selection;
	}

	public async Task<SkillSharingState> ReadSharingAsync(Guid skillId, CancellationToken ct) {
		await using var connection = await database.OpenConnectionAsync(ct);
		await using var command = connection.CreateCommand();
		command.CommandText = "SELECT p.operation_id,p.retention,p.keep_on_device_id FROM skills s LEFT JOIN skill_sharing_policy p ON p.skill_id=s.skill_id WHERE s.skill_id=$s";
		command.Parameters.AddWithValue("$s", skillId.ToString("D"));
		await using var reader = await command.ExecuteReaderAsync(ct);
		if (!await reader.ReadAsync(ct)) throw new LibraryException(404, "skill_not_found", "The skill was not found.");
		return new(skillId, reader.IsDBNull(0), reader.IsDBNull(0) ? null : Guid.Parse(reader.GetString(0)),
			reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : Guid.Parse(reader.GetString(2)));
	}

	public async Task<SkillSharingState> StopSharingAsync(Guid skillId, StopSharingRequest request, CancellationToken ct) {
		Invalid(request.OperationId == Guid.Empty || request.Retention is not ("keep-all" or "keep-one") ||
			(request.Retention == "keep-one") != (request.KeepOnDeviceId is not null));
		await using var connection = await database.OpenConnectionAsync(ct);
		using var transaction = connection.BeginTransaction(deferred: false);
		var fingerprint = JsonSerializer.Serialize(request, Json);
		await using var replay = connection.CreateCommand();
		replay.Transaction = transaction;
		replay.CommandText = "SELECT skill_id,request_json FROM skill_sharing_operations WHERE operation_id=$o";
		replay.Parameters.AddWithValue("$o", request.OperationId.ToString("D"));
		replay.Parameters.AddWithValue("$s", skillId.ToString("D"));
		await using (var reader = await replay.ExecuteReaderAsync(ct)) {
			if (await reader.ReadAsync(ct)) {
				if (reader.GetString(0) != skillId.ToString("D") || reader.GetString(1) != fingerprint)
					throw new LibraryException(409, "sharing_changed", "Sharing has already changed. Reload the skill.");
				return new(skillId, false, request.OperationId, request.Retention, request.KeepOnDeviceId);
			}
		}
		await RequireSharedRevisionAsync(connection, transaction, skillId, request.ExpectedSharedRevisionId, ct);
		if (request.KeepOnDeviceId is { } keep) {
			await using var device = connection.CreateCommand();
			device.Transaction = transaction;
			device.CommandText = "SELECT 1 FROM devices WHERE device_id=$d AND revoked_at IS NULL";
			device.Parameters.AddWithValue("$d", keep.ToString("D"));
			if (await device.ExecuteScalarAsync(ct) is null) throw new LibraryException(400, "device_unavailable", "Choose an active paired computer.");
		}
		await using var write = connection.CreateCommand();
		write.Transaction = transaction;
		write.CommandText = "INSERT INTO skill_sharing_policy(skill_id,operation_id,expected_revision_id,retention,keep_on_device_id,request_json) VALUES($s,$o,$r,$m,$d,$j)";
		write.Parameters.AddWithValue("$s", skillId.ToString("D"));
		write.Parameters.AddWithValue("$o", request.OperationId.ToString("D"));
		write.Parameters.AddWithValue("$r", request.ExpectedSharedRevisionId.ToString("D"));
		write.Parameters.AddWithValue("$m", request.Retention);
		write.Parameters.AddWithValue("$d", request.KeepOnDeviceId?.ToString("D") ?? (object)DBNull.Value);
		write.Parameters.AddWithValue("$j", fingerprint);
		await write.ExecuteNonQueryAsync(ct);
		await using var receipt = connection.CreateCommand(); receipt.Transaction = transaction;
		receipt.CommandText = "INSERT INTO skill_sharing_operations(operation_id,skill_id,request_json,result_json) VALUES($o,$s,$j,$r)";
		receipt.Parameters.AddWithValue("$o", request.OperationId.ToString("D")); receipt.Parameters.AddWithValue("$s", skillId.ToString("D"));
		receipt.Parameters.AddWithValue("$j", fingerprint);
		receipt.Parameters.AddWithValue("$r", JsonSerializer.Serialize(new SkillSharingState(skillId, false, request.OperationId, request.Retention, request.KeepOnDeviceId), Json));
		await receipt.ExecuteNonQueryAsync(ct);
		transaction.Commit();
		return new(skillId, false, request.OperationId, request.Retention, request.KeepOnDeviceId);
	}

	private static async Task RequireSharedRevisionAsync(SqliteConnection connection, SqliteTransaction transaction, Guid skillId, Guid revision, CancellationToken ct, bool allowClosed = false) {
		await using var command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "SELECT 1 FROM skills s WHERE skill_id=$s AND canonical_revision_id=$r AND ($closed=1 OR (is_deleted=0 AND NOT EXISTS(SELECT 1 FROM skill_sharing_policy p WHERE p.skill_id=s.skill_id)))";
		command.Parameters.AddWithValue("$s", skillId.ToString("D")); command.Parameters.AddWithValue("$r", revision.ToString("D"));
		command.Parameters.AddWithValue("$closed", allowClosed ? 1 : 0);
		if (await command.ExecuteScalarAsync(ct) is null) throw new LibraryException(409, "shared_revision_changed", "The shared version changed. Reload it before changing scope.");
	}

	private static async Task WriteSelectionAsync(SqliteConnection connection, SqliteTransaction transaction, Guid deviceId, DeploymentSelection selection, CancellationToken ct) {
		await using var write = connection.CreateCommand(); write.Transaction = transaction;
		write.CommandText = "INSERT INTO device_deployment_selections(device_id,target_id,skill_id,selection_json,operation_id) VALUES($d,$t,$s,$j,$o) ON CONFLICT(device_id,target_id,skill_id) DO UPDATE SET selection_json=excluded.selection_json,operation_id=excluded.operation_id";
		Key(write, deviceId, selection.TargetId, selection.SkillId);
		write.Parameters.AddWithValue("$j", JsonSerializer.Serialize(selection, Json)); write.Parameters.AddWithValue("$o", selection.OperationId.ToString("D"));
		await write.ExecuteNonQueryAsync(ct);
	}

	private static Guid StableId(string value) => new(SHA256.HashData(Encoding.UTF8.GetBytes(value)).AsSpan(0, 16));
}