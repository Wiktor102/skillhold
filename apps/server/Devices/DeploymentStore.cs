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
		// Accept legacy kinds and relationships reported by older companions or retained in SQLite.
		foreach (var skill in request.LocalSkills) {
			Invalid(skill.SkillId == Guid.Empty || string.IsNullOrWhiteSpace(skill.Name) || skill.Name.Length > 200 ||
				skill.Kind is not ("personal" or "managed" or "unmanaged" or "plugin" or "system") ||
				skill.Location?.Length > 4096 || skill.Description?.Length > LocalSkillInventoryItem.MaxDescriptionLength ||
				skill.Relationship is not (null or "source" or "following" or "exception" or "alias") ||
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
		var offline = reported is null || timeProvider.GetUtcNow() - reported > TimeSpan.FromSeconds(90);
		var selections = new List<DeploymentSelection>();
		var projected = new List<DeploymentObservation>();
		var copies = inventory.LocalSkills.ToLookup(i => (i.SharedSkillId, i.Relationship));
		var byId = inventory.LocalSkills.ToDictionary(i => i.SkillId);
		await using var delivery = connection.CreateCommand();
		delivery.CommandText = """
            SELECT d.selection_json,o.observation_json,s.canonical_revision_id,s.is_deleted,p.operation_id,
                (SELECT CASE WHEN SUM(c.status='open')=0 THEN MAX(c.resolved_at) END
                 FROM library_conflicts c JOIN skill_revisions r ON r.revision_id=c.incoming_revision_id
                 WHERE c.skill_id=d.skill_id AND r.source='device:'||d.device_id),
                json_extract(o.observation_json,'$.receivedAt')
            FROM device_deployment_selections d
            LEFT JOIN device_deployment_observations o USING(device_id,target_id,skill_id)
            LEFT JOIN skills s ON s.skill_id=d.skill_id
            LEFT JOIN skill_sharing_policy p ON p.skill_id=d.skill_id
            WHERE d.device_id=$d AND d.target_id='agents' ORDER BY d.skill_id
            """;
		delivery.Parameters.AddWithValue("$d", deviceId.ToString("D"));
		await using (var reader = await delivery.ExecuteReaderAsync(ct)) {
			while (await reader.ReadAsync(ct)) {
				var (selection, report) = ReadDelivery(reader);
				selections.Add(selection);
				var revision = reader.IsDBNull(2) ? Guid.Empty : reader.GetGuid(2);
				var deleted = !reader.IsDBNull(3) && reader.GetBoolean(3);
				var stopped = !reader.IsDBNull(4);
				if (report.Status == "applied" && selection.Action is not ("keep-local" or "stop-retain" or "stop-remove" or "delete") &&
					revision != report.AppliedRevisionId) report = report with { Status = "pending" };
				// The owner has already chosen a version, but this device has not reported since then.
				if (report is { Status: "conflict", ErrorCode: "versions_differ" } && !deleted && !stopped && !reader.IsDBNull(5) && !reader.IsDBNull(6) &&
					string.CompareOrdinal(reader.GetString(6), reader.GetString(5)) < 0)
					report = report with { Status = "pending", ErrorCode = null };

				var local = copies[(selection.SkillId, "exception")].FirstOrDefault()
					?? byId.GetValueOrDefault(report.LocalSkillId.GetValueOrDefault())
					?? copies[(selection.SkillId, "following")].FirstOrDefault();
				var waiting = report.Status == "pending" && report.ErrorCode is "revision_pending" or "publishing_local_version";
				var attention = local?.Status is "conflict" or "invalid" || report.Status is "conflict" or "failed" ||
					(!waiting && !string.IsNullOrEmpty(report.ErrorCode));
				projected.Add(report with {
					Status = offline ? "offline" : report.Status,
					NeedsAttention = attention,
					AllowedActions = AllowedActions(selection, report, local, attention, deleted, stopped),
					LocalSkillId = local?.SkillId ?? report.LocalSkillId,
					LocalRevisionId = local?.RevisionId ?? report.LocalRevisionId
				});
			}
		}
		await using var sequenceCommand = connection.CreateCommand();
		sequenceCommand.CommandText = "SELECT sequence FROM device_deployment_report_sequences WHERE device_id=$d";
		sequenceCommand.Parameters.AddWithValue("$d", deviceId.ToString("D"));
		var sequence = Convert.ToInt64(await sequenceCommand.ExecuteScalarAsync(ct), System.Globalization.CultureInfo.InvariantCulture);
		return new(inventory.Targets, inventory.LocalSkills, selections, projected, reported, sequence);
	}

	internal static (DeploymentSelection Selection, DeploymentObservation Report) ReadDelivery(SqliteDataReader reader) {
		var selection = JsonSerializer.Deserialize<DeploymentSelection>(reader.GetString(0), Json)!;
		var report = reader.IsDBNull(1) ? null : JsonSerializer.Deserialize<DeploymentObservation>(reader.GetString(1), Json);
		// Earlier revisions are useful history, but only the current operation can confirm delivery.
		if (report?.OperationId != selection.OperationId)
			report = new(selection.TargetId, selection.SkillId, selection.OperationId, report?.LocalRevisionId, report?.AppliedRevisionId, "pending");
		return (selection, report);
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
		// Older companions can still report the legacy coupled status.
		foreach (var item in request.Observations!) {
			Invalid(!Targets.Contains(item.TargetId) || item.SkillId == Guid.Empty || item.OperationId == Guid.Empty ||
				item.Status is not ("pending" or "applied" or "disabled" or "conflict" or "failed" or "coupled" or "local" or "retained" or "not-present") ||
				item.ErrorCode?.Length > 128);
			await using var write = connection.CreateCommand();
			write.Transaction = transaction;
			write.CommandText = """
                INSERT INTO device_deployment_observations(device_id,target_id,skill_id,observation_json)
                SELECT $d,$t,$s,json_set($j,'$.receivedAt',$at) WHERE EXISTS(SELECT 1 FROM device_deployment_selections
                WHERE device_id=$d AND target_id=$t AND skill_id=$s AND operation_id=$o)
                ON CONFLICT(device_id,target_id,skill_id) DO UPDATE SET observation_json=excluded.observation_json;
                """;
			Key(write, deviceId, item.TargetId, item.SkillId);
			write.Parameters.AddWithValue("$o", item.OperationId.ToString("D"));
			write.Parameters.AddWithValue("$j", JsonSerializer.Serialize(item with { NeedsAttention = null, AllowedActions = null }, Json));
			write.Parameters.AddWithValue("$at", timeProvider.GetUtcNow().ToString("O"));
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

	private static List<string> AllowedActions(DeploymentSelection selection, DeploymentObservation report, LocalSkillInventoryItem? local,
		bool attention, bool deleted, bool stopped) {
		if (selection.Action == "keep-local" && report.Status == "pending") return [];
		var separate = report.Status == "local" || local?.Relationship == "exception";
		if (deleted) return attention && !separate && local is not null ? ["keep-local", "discard-local"] : [];
		if (stopped && local is null) return [];
		if (!stopped && !separate && !attention) return ["keep-local"];
		var actions = new List<string>();
		if (!separate) actions.Add("keep-local");
		actions.Add("use-shared");
		if (!stopped && local?.RevisionId is not null) actions.Add("use-local-everywhere");
		return actions;
	}
}