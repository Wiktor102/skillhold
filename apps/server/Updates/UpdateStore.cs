using System.Text.Json;
using Microsoft.Data.Sqlite;
using Skillhold.Contracts.Transport;
using Skillhold.ReleaseTrust;
using Skillhold.Server.Auth;
using Skillhold.Server.Library;

namespace Skillhold.Server.Updates;

public sealed class UpdateStore(AuthDatabase database, UpdateCatalog catalog, TimeProvider clock)
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;
    private static readonly HashSet<string> Terminal = ["healthy", "failed", "rolled-back", "cancelled"];
    private static readonly Dictionary<string, string[]> Transitions = new(StringComparer.Ordinal)
    {
        ["downloading"] = ["verifying", "failed"],
        ["verifying"] = ["staged", "failed"],
        ["staged"] = ["quiescing", "failed"],
        ["quiescing"] = ["switching", "restarting", "rolling-back", "failed"],
        ["switching"] = ["restarting", "rolling-back"],
        ["restarting"] = ["healthy", "rolling-back"],
        ["rolling-back"] = ["rolled-back", "failed"],
    };
    private static LibraryException Error(string code, string message, int status = 409) => new(status, code, message);
    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Json);
    private static T Parse<T>(string value) => JsonSerializer.Deserialize<T>(value, Json)!;
    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string, object?)[] parameters)
    {
        var command = connection.CreateCommand(); command.Transaction = transaction; command.CommandText = sql;
        foreach (var (key, value) in parameters) command.Parameters.AddWithValue(key, value ?? DBNull.Value);
        return command;
    }
    private static async Task Active(SqliteConnection connection, SqliteTransaction transaction, Guid deviceId, CancellationToken ct)
    {
        await using var command = Command(connection, transaction, "SELECT revoked_at FROM devices WHERE device_id=$d", ("$d", deviceId.ToString("D")));
        var value = await command.ExecuteScalarAsync(ct);
        if (value is null || value is not DBNull) throw Error("device_unavailable", "The device is missing or revoked.", 403);
    }
    private async Task Audit(SqliteConnection connection, SqliteTransaction transaction, string type, Guid? deviceId, string actor, CancellationToken ct)
    {
        await using var command = Command(connection, transaction, "INSERT INTO audit_events(event_type,actor_type,device_id,created_at,detail) VALUES($e,$a,$d,$t,'Client update state changed')", ("$e", type), ("$a", actor), ("$d", deviceId?.ToString("D")), ("$t", clock.GetUtcNow().ToString("O")));
        await command.ExecuteNonQueryAsync(ct);
    }
    private static async Task<List<UpdateJobResponse>> Read(SqliteConnection connection, SqliteTransaction? transaction, string where, CancellationToken ct, params (string, object?)[] parameters)
    {
        await using var command = Command(connection, transaction, "SELECT job_json FROM client_update_jobs " + where + " ORDER BY rowid", parameters);
        await using var reader = await command.ExecuteReaderAsync(ct); var jobs = new List<UpdateJobResponse>();
        while (await reader.ReadAsync(ct)) jobs.Add(Parse<UpdateJobResponse>(reader.GetString(0)));
        return jobs;
    }
    public async Task<UpdateJobListResponse> ListAsync(Guid? deviceId, CancellationToken ct)
    {
        await using var connection = await database.OpenConnectionAsync(ct);
        return new(await Read(connection, null, deviceId is null ? "" : "WHERE device_id=$d AND state NOT IN ('healthy','failed','rolled-back','cancelled')", ct, ("$d", deviceId?.ToString("D"))));
    }
    public async Task<UpdateJobListResponse> CreateAsync(CreateUpdateJobsRequest request, CancellationToken ct)
    {
        if (request.OperationId == Guid.Empty || string.IsNullOrWhiteSpace(request.ReleaseId) || request.DeviceIds is null || request.DeviceIds.Count is < 1 or > 100 || request.DeviceIds.Any(d => d == Guid.Empty) || request.DeviceIds.Distinct().Count() != request.DeviceIds.Count)
            throw Error("invalid_update_request", "Choose a release and distinct target devices.", 400);
        var normalized = request with { DeviceIds = request.DeviceIds.Order().ToArray() }; var serialized = Serialize(normalized);
        await using var connection = await database.OpenConnectionAsync(ct); using var transaction = connection.BeginTransaction();
        await using (var replay = Command(connection, transaction, "SELECT request_json FROM client_update_operations WHERE operation_id=$o", ("$o", request.OperationId.ToString("D"))))
        {
            var previous = await replay.ExecuteScalarAsync(ct);
            if (previous is string prior)
            {
                if (prior != serialized) throw Error("operation_reused", "This operation already targets a different release or device set.");
                return new(await Read(connection, transaction, "WHERE operation_id=$o", ct, ("$o", request.OperationId.ToString("D"))));
            }
        }
        var release = catalog.Load().SingleOrDefault(r => r.ReleaseId == request.ReleaseId) ?? throw Error("release_missing", "The selected trusted release is unavailable.");
        foreach (var deviceId in normalized.DeviceIds)
        {
            await Active(connection, transaction, deviceId, ct);
            await using var device = Command(connection, transaction, "SELECT platform,agent_version,negotiated_protocol,capabilities_json FROM devices WHERE device_id=$d", ("$d", deviceId.ToString("D")));
            await using var reader = await device.ExecuteReaderAsync(ct); await reader.ReadAsync(ct);
            var platform = reader.GetString(0); var version = reader.GetString(1); var protocol = reader.GetInt32(2); var capabilities = Parse<string[]>(reader.GetString(3));
            if (platform is not ("linux-x64" or "windows-x64" or "win-x64") || !capabilities.Contains("remote-updates-v1", StringComparer.Ordinal)) throw Error("device_incompatible", "The device does not support trusted remote updates.");
            try
            {
                ReleaseVerifier.SelectArtifact(release.Manifest, "client", platform == "win-x64" ? "windows" : platform.Split('-')[0], "x64", protocol, catalog.AllowDevelopment);
                if (!ReleaseVersion.IsUpgrade(version, release.Manifest.Version)) throw new InvalidDataException();
            }
            catch (InvalidDataException) { throw Error("release_incompatible", "Choose a newer release compatible with every selected device."); }
        }
        await using (var operation = Command(connection, transaction, "INSERT INTO client_update_operations VALUES($o,$j)", ("$o", request.OperationId.ToString("D")), ("$j", serialized))) await operation.ExecuteNonQueryAsync(ct);
        var jobs = new List<UpdateJobResponse>();
        foreach (var deviceId in normalized.DeviceIds)
        {
            var now = clock.GetUtcNow(); var job = new UpdateJobResponse(Guid.NewGuid(), request.OperationId, deviceId, release.ReleaseId, release.Manifest.Version, "queued", 0, null, null, false, now, now);
            var envelope = new UpdateCommandResponse(job, release.ReleaseOrigin, release.ManifestBase64, release.SignatureBase64, release.TrustKeyId);
            await using var insert = Command(connection, transaction, "INSERT INTO client_update_jobs(job_id,operation_id,device_id,state,old_version,job_json,envelope_json) VALUES($j,$o,$d,'queued',(SELECT agent_version FROM devices WHERE device_id=$d),$v,$e)", ("$j", job.JobId.ToString("D")), ("$o", job.OperationId.ToString("D")), ("$d", deviceId.ToString("D")), ("$v", Serialize(job)), ("$e", Serialize(envelope)));
            try { await insert.ExecuteNonQueryAsync(ct); } catch (SqliteException exception) when (exception.SqliteErrorCode == 19) { throw Error("update_active", "A selected device already has an active update."); }
            await Audit(connection, transaction, "client_update_queued", deviceId, "owner", ct); jobs.Add(job);
        }
        transaction.Commit(); return new(jobs);
    }
    public async Task<UpdateCommandResponse> ClaimAsync(Guid deviceId, Guid jobId, CancellationToken ct)
    {
        await using var connection = await database.OpenConnectionAsync(ct); using var transaction = connection.BeginTransaction(); await Active(connection, transaction, deviceId, ct);
        var job = (await Read(connection, transaction, "WHERE job_id=$j AND device_id=$d", ct, ("$j", jobId.ToString("D")), ("$d", deviceId.ToString("D")))).SingleOrDefault() ?? throw Error("update_missing", "The update job is unavailable.", 404);
        if (Terminal.Contains(job.State)) throw Error("update_terminal", "The update job has completed or was cancelled.");
        await using var command = Command(connection, transaction, "SELECT envelope_json FROM client_update_jobs WHERE job_id=$j", ("$j", jobId.ToString("D")));
        var envelope = Parse<UpdateCommandResponse>((string)(await command.ExecuteScalarAsync(ct))!); catalog.Verify(envelope);
        string installedVersion;
        await using (var device = Command(connection, transaction, "SELECT platform,negotiated_protocol,capabilities_json,agent_version FROM devices WHERE device_id=$d", ("$d", deviceId.ToString("D"))))
        {
            await using var reader = await device.ExecuteReaderAsync(ct); await reader.ReadAsync(ct);
            var platform = reader.GetString(0);
            installedVersion = reader.GetString(3);
            if (platform is not ("linux-x64" or "windows-x64" or "win-x64") || !Parse<string[]>(reader.GetString(2)).Contains("remote-updates-v1", StringComparer.Ordinal)) throw Error("device_incompatible", "The device no longer supports remote updates.");
            try
            {
                var manifest = ReleaseVerifier.Verify(Convert.FromBase64String(envelope.ManifestBase64), envelope.SignatureBase64, catalog.PublicKey, catalog.AllowDevelopment);
                ReleaseVerifier.SelectArtifact(manifest, "client", platform == "win-x64" ? "windows" : platform.Split('-')[0], "x64", reader.GetInt32(1), catalog.AllowDevelopment);
                if (job.State == "queued" && !ReleaseVersion.IsUpgrade(installedVersion, manifest.Version)) throw new InvalidDataException();
            }
            catch (InvalidDataException) { throw Error("release_incompatible", "The queued release is incompatible with the device."); }
        }
        if (job.State == "queued")
        {
            await using var previous = Command(connection, transaction, "UPDATE client_update_jobs SET old_version=$v WHERE job_id=$j", ("$v", installedVersion), ("$j", jobId.ToString("D")));
            await previous.ExecuteNonQueryAsync(ct);
            job = job with { State = "downloading", UpdatedAt = clock.GetUtcNow() };
            await Save(connection, transaction, job, null, ct); await Audit(connection, transaction, "client_update_claimed", deviceId, "device", ct);
        }
        transaction.Commit(); return envelope with { Job = job };
    }
    public async Task<UpdateJobResponse> CancelAsync(Guid jobId, CancellationToken ct)
    {
        await using var connection = await database.OpenConnectionAsync(ct); using var transaction = connection.BeginTransaction();
        var job = (await Read(connection, transaction, "WHERE job_id=$j", ct, ("$j", jobId.ToString("D")))).SingleOrDefault() ?? throw Error("update_missing", "The update job is unavailable.", 404);
        if (job.State == "cancelled") return job;
        if (job.State != "queued") throw Error("update_started", "Only queued updates can be cancelled.");
        job = job with { State = "cancelled", UpdatedAt = clock.GetUtcNow() }; await Save(connection, transaction, job, null, ct); await Audit(connection, transaction, "client_update_cancelled", job.DeviceId, "owner", ct); transaction.Commit(); return job;
    }
    public async Task<UpdateJobResponse> CheckpointAsync(Guid deviceId, Guid jobId, ReportUpdateCheckpointRequest request, CancellationToken ct)
    {
        if (request.Checkpoint < 1 || request.ErrorCode?.Length > 200 || request.ErrorCode?.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-' or '.')) == true || request.ObservedVersion?.Length > 80 || request.ObservedVersion?.Any(char.IsControl) == true) throw Error("invalid_checkpoint", "The checkpoint is invalid.", 400);
        await using var connection = await database.OpenConnectionAsync(ct); using var transaction = connection.BeginTransaction(); await Active(connection, transaction, deviceId, ct);
        var job = (await Read(connection, transaction, "WHERE job_id=$j AND device_id=$d", ct, ("$j", jobId.ToString("D")), ("$d", deviceId.ToString("D")))).SingleOrDefault() ?? throw Error("update_missing", "The update job is unavailable.", 404);
        var payload = Serialize(request);
        if (request.Checkpoint == job.Checkpoint)
        {
            await using var replay = Command(connection, transaction, "SELECT checkpoint_json FROM client_update_jobs WHERE job_id=$j", ("$j", jobId.ToString("D")));
            if ((string?)(await replay.ExecuteScalarAsync(ct)) != payload) throw Error("checkpoint_reused", "This checkpoint has a different payload.");
            return job;
        }
        if (request.Checkpoint != job.Checkpoint + 1 || Terminal.Contains(job.State) || job.State == "queued" || (request.State != job.State && (!Transitions.TryGetValue(job.State, out var next) || !next.Contains(request.State, StringComparer.Ordinal)))) throw Error("update_transition_invalid", "The update checkpoint is stale or its transition is invalid.");
        if (request.State == "healthy" && (!request.LocalHealthy || request.ObservedVersion != job.Version)) throw Error("update_health_invalid", "Health requires the target version and local health confirmation.");
        if (request.State == "rolled-back")
        {
            await using var original = Command(connection, transaction, "SELECT old_version FROM client_update_jobs WHERE job_id=$j", ("$j", jobId.ToString("D")));
            if (!request.LocalHealthy || request.ObservedVersion != (string?)(await original.ExecuteScalarAsync(ct))) throw Error("update_rollback_health_invalid", "Rollback requires the original version and local health confirmation.");
        }
        job = job with { State = request.State, Checkpoint = request.Checkpoint, ErrorCode = request.ErrorCode, ObservedVersion = request.ObservedVersion, LocalHealthy = request.LocalHealthy, UpdatedAt = clock.GetUtcNow() };
        await Save(connection, transaction, job, payload, ct); await Audit(connection, transaction, "client_update_checkpoint", deviceId, "device", ct); transaction.Commit(); return job;
    }
    private static async Task Save(SqliteConnection connection, SqliteTransaction transaction, UpdateJobResponse job, string? checkpoint, CancellationToken ct)
    {
        await using var command = Command(connection, transaction, "UPDATE client_update_jobs SET state=$s,job_json=$v,checkpoint_json=COALESCE($c,checkpoint_json) WHERE job_id=$j", ("$s", job.State), ("$v", Serialize(job)), ("$c", checkpoint), ("$j", job.JobId.ToString("D"))); await command.ExecuteNonQueryAsync(ct);
    }
}
