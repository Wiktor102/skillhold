using System.Text.Json;
using Microsoft.Data.Sqlite;
using Skillhold.Contracts.Transport;
using Skillhold.Server.Library;

namespace Skillhold.Server.Devices;

public sealed class DeploymentStore(LibraryDatabase database, TimeProvider timeProvider)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly HashSet<string> Targets = ["codex", "claude-code", "cursor", "opencode"];
    private static void Invalid([System.Diagnostics.CodeAnalysis.DoesNotReturnIf(true)] bool condition)
    {
        if (condition) throw new LibraryException(400, "invalid_deployment", "The deployment request is invalid.");
    }

    public async Task ReportInventoryAsync(Guid deviceId, DeploymentInventoryRequest request, CancellationToken ct)
    {
        Invalid(request.Targets is null || request.LocalSkills is null);
        Invalid(request.Targets!.Count > 4 || request.LocalSkills!.Count > 2000 ||
            request.Targets.Any(t => t is null) || request.LocalSkills.Any(s => s is null));
        Invalid(request.Targets.Select(t => t.TargetId).Distinct().Count() != request.Targets.Count ||
            request.LocalSkills.Select(s => s.SkillId).Distinct().Count() != request.LocalSkills.Count);
        foreach (var target in request.Targets)
        {
            Invalid(!Targets.Contains(target.TargetId) || target.DeploymentRoot is null || target.DeploymentRoot.Length > 4096 ||
                target.DiscoveryRoots is null || target.DiscoveryRoots.Count > 20 ||
                target.DiscoveryRoots.Any(r => r is null || r.Length > 4096) ||
                target.CoupledTargetIds is null || target.CoupledTargetIds.Count > 4 ||
                target.CoupledTargetIds.Any(t => !Targets.Contains(t)) || target.Constraint?.Length > 2000 ||
                target.Availability is not ("available" or "unavailable" or "unknown"));
        }
        foreach (var skill in request.LocalSkills)
        {
            Invalid(skill.SkillId == Guid.Empty || string.IsNullOrWhiteSpace(skill.Name) || skill.Name.Length > 200 ||
                skill.Kind is not ("managed" or "unmanaged" or "plugin" or "system") ||
                skill.Status is not ("available" or "missing" or "invalid" or "conflict") ||
                (skill.TargetId is not null && !Targets.Contains(skill.TargetId)) ||
                (skill.TargetIds is not null && (skill.TargetIds.Count > 4 || skill.TargetIds.Any(t => !Targets.Contains(t)))));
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

    public async Task<DeploymentStateResponse> ReadAsync(Guid deviceId, CancellationToken ct)
    {
        await using var connection = await database.OpenConnectionAsync(ct);
        DeploymentInventoryRequest inventory = new([], []);
        DateTimeOffset? reported = null;
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT metadata_json, reported_at FROM device_deployment_inventory WHERE device_id=$d";
            command.Parameters.AddWithValue("$d", deviceId.ToString("D"));
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
            {
                inventory = JsonSerializer.Deserialize<DeploymentInventoryRequest>(reader.GetString(0), Json)!;
                reported = DateTimeOffset.Parse(reader.GetString(1), System.Globalization.CultureInfo.InvariantCulture);
            }
        }
        var selections = await ReadRowsAsync<DeploymentSelection>(connection, deviceId,
            "SELECT selection_json FROM device_deployment_selections WHERE device_id=$d ORDER BY target_id,skill_id", ct);
        var observations = await ReadRowsAsync<DeploymentObservation>(connection, deviceId,
            "SELECT observation_json FROM device_deployment_observations WHERE device_id=$d ORDER BY target_id,skill_id", ct);
        var offline = reported is null || timeProvider.GetUtcNow() - reported > TimeSpan.FromSeconds(90);
        var projected = selections.Select(selection =>
        {
            var observation = observations.FirstOrDefault(o => o.TargetId == selection.TargetId && o.SkillId == selection.SkillId);
            if (observation is null || observation.OperationId != selection.OperationId)
                return new DeploymentObservation(selection.TargetId, selection.SkillId, selection.OperationId,
                    observation?.LocalRevisionId, observation?.AppliedRevisionId, offline ? "offline" : "pending");
            return offline ? observation with { Status = "offline" } : observation;
        }).ToArray();
        await using var sequenceCommand = connection.CreateCommand();
        sequenceCommand.CommandText = "SELECT sequence FROM device_deployment_report_sequences WHERE device_id=$d";
        sequenceCommand.Parameters.AddWithValue("$d", deviceId.ToString("D"));
        var sequence = Convert.ToInt64(await sequenceCommand.ExecuteScalarAsync(ct), System.Globalization.CultureInfo.InvariantCulture);
        return new(inventory.Targets, inventory.LocalSkills, selections, projected, reported, sequence);
    }

    public async Task<DeploymentSelection> SetAsync(Guid deviceId, string targetId, Guid skillId,
        SetDeploymentRequest request, CancellationToken ct)
    {
        Invalid(!Targets.Contains(targetId) || skillId == Guid.Empty || request.OperationId == Guid.Empty ||
            request.Scope is not ("shared" or "local-only") || request.Mode is not ("auto" or "link" or "copy"));
        var fingerprint = JsonSerializer.Serialize(new { deviceId, targetId, skillId, request }, Json);
        await using var connection = await database.OpenConnectionAsync(ct);
        using var transaction = connection.BeginTransaction();
        await using var replay = connection.CreateCommand();
        replay.Transaction = transaction;
        replay.CommandText = "SELECT request_json,result_json FROM device_deployment_operations WHERE operation_id=$o";
        replay.Parameters.AddWithValue("$o", request.OperationId.ToString("D"));
        await using (var reader = await replay.ExecuteReaderAsync(ct))
        {
            if (await reader.ReadAsync(ct))
            {
                if (reader.GetString(0) != fingerprint)
                    throw new LibraryException(409, "operation_reused", "The operation ID was used for another request.");
                return JsonSerializer.Deserialize<DeploymentSelection>(reader.GetString(1), Json)!;
            }
        }
        await using var current = connection.CreateCommand();
        current.Transaction = transaction;
        current.CommandText = "SELECT operation_id FROM device_deployment_selections WHERE device_id=$d AND target_id=$t AND skill_id=$s";
        Key(current, deviceId, targetId, skillId);
        var previous = await current.ExecuteScalarAsync(ct) as string;
        if (previous != request.ExpectedOperationId?.ToString("D"))
            throw new LibraryException(409, "selection_changed", "Reload the deployment selection before saving.");
        if (request.Enabled)
        {
            await using var check = connection.CreateCommand();
            check.Transaction = transaction;
            check.Parameters.AddWithValue("$s", skillId.ToString("D"));
            if (request.Scope == "shared")
            {
                check.CommandText = "SELECT COUNT(*) FROM skills WHERE skill_id=$s AND is_deleted=0";
                if (Convert.ToInt32(await check.ExecuteScalarAsync(ct), System.Globalization.CultureInfo.InvariantCulture) == 0)
                    throw new LibraryException(404, "skill_not_found", "The shared skill is unavailable.");
            }
            else
            {
                check.CommandText = "SELECT metadata_json FROM device_deployment_inventory WHERE device_id=$d";
                check.Parameters.AddWithValue("$d", deviceId.ToString("D"));
                var metadata = await check.ExecuteScalarAsync(ct) as string;
                var inventory = metadata is null ? null : JsonSerializer.Deserialize<DeploymentInventoryRequest>(metadata, Json);
                if (inventory?.LocalSkills.Any(s => s.SkillId == skillId && s.Kind == "managed") != true)
                    throw new LibraryException(404, "local_skill_not_found", "Import the local skill on its owning device first.");
            }
        }
        var result = new DeploymentSelection(targetId, skillId, request.Scope, request.Enabled, request.Mode, request.OperationId);
        var resultJson = JsonSerializer.Serialize(result, Json);
        await using var write = connection.CreateCommand();
        write.Transaction = transaction;
        write.CommandText = """
            INSERT INTO device_deployment_selections(device_id,target_id,skill_id,selection_json,operation_id)
            VALUES($d,$t,$s,$j,$o) ON CONFLICT(device_id,target_id,skill_id) DO UPDATE SET
            selection_json=excluded.selection_json,operation_id=excluded.operation_id;
            INSERT INTO device_deployment_operations(operation_id,device_id,request_json,result_json) VALUES($o,$d,$r,$j);
            """;
        Key(write, deviceId, targetId, skillId);
        write.Parameters.AddWithValue("$j", resultJson);
        write.Parameters.AddWithValue("$o", request.OperationId.ToString("D"));
        write.Parameters.AddWithValue("$r", fingerprint);
        await write.ExecuteNonQueryAsync(ct);
        transaction.Commit();
        return result;
    }

    public async Task ObserveAsync(Guid deviceId, DeploymentObservationsRequest request, CancellationToken ct)
    {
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
        foreach (var item in request.Observations!)
        {
            Invalid(!Targets.Contains(item.TargetId) || item.SkillId == Guid.Empty || item.OperationId == Guid.Empty ||
                item.Status is not ("pending" or "applied" or "disabled" or "conflict" or "failed" or "coupled") ||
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

    private static void Key(SqliteCommand command, Guid deviceId, string targetId, Guid skillId)
    {
        command.Parameters.AddWithValue("$d", deviceId.ToString("D"));
        command.Parameters.AddWithValue("$t", targetId);
        command.Parameters.AddWithValue("$s", skillId.ToString("D"));
    }

    private static async Task<IReadOnlyList<T>> ReadRowsAsync<T>(SqliteConnection connection, Guid deviceId,
        string sql, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$d", deviceId.ToString("D"));
        await using var reader = await command.ExecuteReaderAsync(ct);
        var items = new List<T>();
        while (await reader.ReadAsync(ct)) items.Add(JsonSerializer.Deserialize<T>(reader.GetString(0), Json)!);
        return items;
    }
}
