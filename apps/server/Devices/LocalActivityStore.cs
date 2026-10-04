using System.Globalization;
using Skillhold.Contracts.Transport;
using Skillhold.Server.Library;

namespace Skillhold.Server.Devices;

public sealed class LocalActivityStore(LibraryDatabase database, TimeProvider timeProvider)
{
    public async Task ValidateOperationAsync(Guid deviceId, LocalSkillCommandRequest request, Guid? revisionId = null)
    {
        await using var connection = await database.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT source_device_id,skill_id,base_revision_id,revision_id FROM local_skill_activity WHERE operation_id=$o";
        command.Parameters.AddWithValue("$o", request.OperationId.ToString("D"));
        await using var reader = await command.ExecuteReaderAsync();
        if (await reader.ReadAsync() && (request.Action != "edit" ||
            reader.GetString(0) != deviceId.ToString("D") || reader.GetString(1) != request.SkillId.ToString("D") ||
            reader.GetString(2) != request.ExpectedRevisionId?.ToString("D") ||
            (revisionId is not null && reader.GetString(3) != revisionId.Value.ToString("D"))))
            throw new LibraryException(409, "local_operation_mismatch", "The local operation ID belongs to a different edit.");
    }

    public async Task RecordAsync(Guid deviceId, LocalSkillCommandRequest request, Guid revisionId)
    {
        await using var connection = await database.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO local_skill_activity(event_id,operation_id,source_device_id,skill_id,base_revision_id,revision_id,committed_at)
            VALUES($e,$o,$d,$s,$b,$r,$t) ON CONFLICT(operation_id) DO NOTHING;
            """;
        command.Parameters.AddWithValue("$e", Guid.NewGuid().ToString("D"));
        command.Parameters.AddWithValue("$o", request.OperationId.ToString("D"));
        command.Parameters.AddWithValue("$d", deviceId.ToString("D"));
        command.Parameters.AddWithValue("$s", request.SkillId.ToString("D"));
        command.Parameters.AddWithValue("$b", request.ExpectedRevisionId!.Value.ToString("D"));
        command.Parameters.AddWithValue("$r", revisionId.ToString("D"));
        command.Parameters.AddWithValue("$t", timeProvider.GetUtcNow().ToString("O"));
        await command.ExecuteNonQueryAsync();
        await ValidateOperationAsync(deviceId, request, revisionId);
    }

    public async Task<LocalActivityListResponse> ReadAsync(int limit, CancellationToken ct)
    {
        await using var connection = await database.OpenConnectionAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT event_id,operation_id,source_device_id,skill_id,revision_id,committed_at FROM local_skill_activity ORDER BY sequence DESC LIMIT $l";
        command.Parameters.AddWithValue("$l", Math.Clamp(limit, 1, 200));
        await using var reader = await command.ExecuteReaderAsync(ct);
        var items = new List<LocalActivityItem>();
        while (await reader.ReadAsync(ct))
            items.Add(new(Guid.Parse(reader.GetString(0)), Guid.Parse(reader.GetString(1)),
                Guid.Parse(reader.GetString(2)), Guid.Parse(reader.GetString(3)), Guid.Parse(reader.GetString(4)),
                DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture)));
        return new(items);
    }
}
