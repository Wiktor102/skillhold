using System.Text.Json;
using Microsoft.Data.Sqlite;
using Skillhold.Contracts.Transport;
using Skillhold.Server.Library;

namespace Skillhold.Server.Devices;

public sealed partial class DeploymentStore(LibraryDatabase database, TimeProvider timeProvider) {
	private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
	private static readonly HashSet<string> Targets = ["agents", "codex", "claude-code", "cursor", "opencode"];
	private static void Invalid([System.Diagnostics.CodeAnalysis.DoesNotReturnIf(true)] bool condition) {
		if (condition) throw new LibraryException(400, "invalid_deployment", "The deployment request is invalid.");
	}

	public async Task ReportInventoryAsync(Guid deviceId, DeploymentInventoryRequest request, CancellationToken ct) {
		Invalid(request.Targets is null || request.LocalSkills is null);
		Invalid(request.Targets!.Count > 5 || request.LocalSkills!.Count > 2000 ||
			request.Targets.Any(t => t is null) || request.LocalSkills.Any(s => s is null));
		Invalid(request.Targets.Select(t => t.TargetId).Distinct().Count() != request.Targets.Count ||
			request.LocalSkills.Select(s => s.SkillId).Distinct().Count() != request.LocalSkills.Count);
		foreach (var target in request.Targets) {
			Invalid(!Targets.Contains(target.TargetId) || target.DeploymentRoot is null || target.DeploymentRoot.Length > 4096 ||
				target.DiscoveryRoots is null || target.DiscoveryRoots.Count > 20 ||
				target.DiscoveryRoots.Any(r => r is null || r.Length > 4096) ||
				target.CoupledTargetIds is null || target.CoupledTargetIds.Count > 5 ||
				target.CoupledTargetIds.Any(t => !Targets.Contains(t)) || target.Constraint?.Length > 2000 ||
				target.Availability is not ("available" or "unavailable" or "unknown"));
		}
		foreach (var skill in request.LocalSkills) {
			Invalid(skill.SkillId == Guid.Empty || string.IsNullOrWhiteSpace(skill.Name) || skill.Name.Length > 200 ||
				skill.Kind is not ("personal" or "managed" or "unmanaged" or "plugin" or "system") ||
				skill.Location?.Length > 4096 || skill.Relationship is not (null or "source" or "following" or "exception" or "alias") ||
				skill.Status is not ("available" or "missing" or "invalid" or "conflict") ||
				(skill.TargetId is not null && !Targets.Contains(skill.TargetId)) ||
				(skill.TargetIds is not null && (skill.TargetIds.Count > 5 || skill.TargetIds.Any(t => !Targets.Contains(t)))));
		}
		await using var connection = await database.OpenConnectionAsync(ct);
		await using var command = connection.CreateCommand();
		command.CommandText = """
            INSERT INTO device_deployment_inventory(device_id, metadata_json, reported_at) VALUES($d,$j,$t)
            ON CONFLICT(device_id) DO UPDATE SET metadata_json=excluded.metadata_json, reported_at=excluded.reported_at;
            """;
		command.Parameters.AddWithValue("$d", deviceId.ToString("D"));
		command.Parameters.AddWithValue("$j", JsonSerializer.Serialize(request, Json));
		command.Parameters.AddWithValue("$t", timeProvider.GetUtcNow().ToString("O"));
		await command.ExecuteNonQueryAsync(ct);
	}

	public async Task<DeploymentStateResponse> ReadAsync(Guid deviceId, CancellationToken ct) {
		await EnsureAutomaticAsync(deviceId, ct);
		await using var connection = await database.OpenConnectionAsync(ct);
		DeploymentInventoryRequest inventory = new([], []);
		DateTimeOffset? reported = null;
		await using (var command = connection.CreateCommand()) {
			command.CommandText = "SELECT metadata_json, reported_at FROM device_deployment_inventory WHERE device_id=$d";
			command.Parameters.AddWithValue("$d", deviceId.ToString("D"));
			await using var reader = await command.ExecuteReaderAsync(ct);
			if (await reader.ReadAsync(ct)) {
				inventory = JsonSerializer.Deserialize<DeploymentInventoryRequest>(reader.GetString(0), Json)!;
				reported = DateTimeOffset.Parse(reader.GetString(1), System.Globalization.CultureInfo.InvariantCulture);
			}
		}
		var selections = await ReadRowsAsync<DeploymentSelection>(connection, deviceId,
			"SELECT selection_json FROM device_deployment_selections WHERE device_id=$d AND target_id='agents' ORDER BY skill_id", ct);
		var observations = await ReadRowsAsync<DeploymentObservation>(connection, deviceId,
			"SELECT observation_json FROM device_deployment_observations WHERE device_id=$d AND target_id='agents' ORDER BY skill_id", ct);
		var revisions = new Dictionary<Guid, Guid>();
		await using (var canonical = connection.CreateCommand()) {
			canonical.CommandText = "SELECT skill_id,canonical_revision_id FROM skills";
			await using var reader = await canonical.ExecuteReaderAsync(ct);
			while (await reader.ReadAsync(ct)) revisions[Guid.Parse(reader.GetString(0))] = Guid.Parse(reader.GetString(1));
		}
		var offline = reported is null || timeProvider.GetUtcNow() - reported > TimeSpan.FromSeconds(90);
		var projected = selections.Select(selection => {
			var observation = observations.FirstOrDefault(o => o.TargetId == selection.TargetId && o.SkillId == selection.SkillId);
			if (observation is null || observation.OperationId != selection.OperationId)
				return new DeploymentObservation(selection.TargetId, selection.SkillId, selection.OperationId,
					observation?.LocalRevisionId, observation?.AppliedRevisionId, offline ? "offline" : "pending");
			if (offline) return observation with { Status = "offline" };
			return observation.Status == "applied" && selection.Action is not ("keep-local" or "stop-retain" or "stop-remove" or "delete") &&
				revisions.GetValueOrDefault(selection.SkillId) != observation.AppliedRevisionId
				? observation with { Status = "pending" } : observation;
		}).ToArray();
		await using var sequenceCommand = connection.CreateCommand();
		sequenceCommand.CommandText = "SELECT sequence FROM device_deployment_report_sequences WHERE device_id=$d";
		sequenceCommand.Parameters.AddWithValue("$d", deviceId.ToString("D"));
		var sequence = Convert.ToInt64(await sequenceCommand.ExecuteScalarAsync(ct), System.Globalization.CultureInfo.InvariantCulture);
		return new(inventory.Targets, inventory.LocalSkills, selections, projected, reported, sequence);
	}


	public async Task ObserveAsync(Guid deviceId, DeploymentObservationsRequest request, CancellationToken ct) {
		Invalid(request.Sequence <= 0 || request.Sequence == long.MaxValue);
		Invalid(request.Observations is null || request.Observations.Count > 8000 || request.Observations.Any(o => o is null));
		await using var connection = await database.OpenConnectionAsync(ct);
		using var transaction = connection.BeginTransaction();
		await using var sequence = connection.CreateCommand();
		sequence.Transaction = transaction;
		sequence.CommandText = "SELECT sequence FROM device_deployment_report_sequences WHERE device_id=$d";
		sequence.Parameters.AddWithValue("$d", deviceId.ToString("D"));
		if (request.Sequence <= Convert.ToInt64(await sequence.ExecuteScalarAsync(ct), System.Globalization.CultureInfo.InvariantCulture))
			return;
		foreach (var item in request.Observations!) {
			Invalid(!Targets.Contains(item.TargetId) || item.SkillId == Guid.Empty || item.OperationId == Guid.Empty ||
				item.Status is not ("pending" or "applied" or "disabled" or "conflict" or "failed" or "coupled" or "local" or "retained" or "not-present") ||
				item.ErrorCode?.Length > 128);
			await using var write = connection.CreateCommand();
			write.Transaction = transaction;
			write.CommandText = """
                INSERT INTO device_deployment_observations(device_id,target_id,skill_id,observation_json)
                SELECT $d,$t,$s,$j WHERE EXISTS(SELECT 1 FROM device_deployment_selections
                WHERE device_id=$d AND target_id=$t AND skill_id=$s AND operation_id=$o)
                ON CONFLICT(device_id,target_id,skill_id) DO UPDATE SET observation_json=excluded.observation_json;
                """;
			Key(write, deviceId, item.TargetId, item.SkillId);
			write.Parameters.AddWithValue("$o", item.OperationId.ToString("D"));
			write.Parameters.AddWithValue("$j", JsonSerializer.Serialize(item, Json));
			await write.ExecuteNonQueryAsync(ct);
		}
		sequence.CommandText = """
            INSERT INTO device_deployment_report_sequences(device_id,sequence) VALUES($d,$q)
            ON CONFLICT(device_id) DO UPDATE SET sequence=excluded.sequence;
            """;
		sequence.Parameters.AddWithValue("$q", request.Sequence);
		await sequence.ExecuteNonQueryAsync(ct);
		transaction.Commit();
	}

	private static void Key(SqliteCommand command, Guid deviceId, string targetId, Guid skillId) {
		command.Parameters.AddWithValue("$d", deviceId.ToString("D"));
		command.Parameters.AddWithValue("$t", targetId);
		command.Parameters.AddWithValue("$s", skillId.ToString("D"));
	}

	private static async Task<IReadOnlyList<T>> ReadRowsAsync<T>(SqliteConnection connection, Guid deviceId,
		string sql, CancellationToken ct) {
		await using var command = connection.CreateCommand();
		command.CommandText = sql;
		command.Parameters.AddWithValue("$d", deviceId.ToString("D"));
		await using var reader = await command.ExecuteReaderAsync(ct);
		var items = new List<T>();
		while (await reader.ReadAsync(ct)) items.Add(JsonSerializer.Deserialize<T>(reader.GetString(0), Json)!);
		return items;
	}
}