using System.Text.Json;
using Microsoft.Data.Sqlite;
using Skillhold.Contracts.Transport;

namespace Skillhold.Server.Settings;

public sealed class StreamSettingsRepository(string connectionString)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<StreamSettingsResponse> GetAsync(CancellationToken cancellationToken)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT revision, streams_json FROM stream_settings WHERE id = 1;";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new InvalidOperationException("Stream settings have not been initialized.");
        }

        var streams = JsonSerializer.Deserialize<List<StreamEntry>>(reader.GetString(1), JsonOptions)
            ?? throw new InvalidOperationException("Stored stream settings are invalid.");
        return new StreamSettingsResponse(reader.GetInt64(0), streams);
    }

    public async Task<StreamSettingsResponse?> UpdateAsync(
        UpdateStreamSettingsRequest request,
        CancellationToken cancellationToken)
    {
        var streams = request.Streams
            .Select(stream => new StreamEntry(stream.Id.Trim(), stream.Platform.Trim(), stream.Url.Trim()))
            .ToArray();
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE stream_settings
               SET revision = revision + 1,
                   streams_json = $streams
             WHERE id = 1 AND revision = $expectedRevision;
            """;
        command.Parameters.AddWithValue("$streams", JsonSerializer.Serialize(streams, JsonOptions));
        command.Parameters.AddWithValue("$expectedRevision", request.ExpectedRevision);
        var changed = await command.ExecuteNonQueryAsync(cancellationToken);
        return changed == 0
            ? null
            : new StreamSettingsResponse(request.ExpectedRevision + 1, streams);
    }
}
