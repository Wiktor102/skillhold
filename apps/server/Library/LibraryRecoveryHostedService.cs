using Microsoft.Data.Sqlite;
using Skillhold.Contracts;

namespace Skillhold.Server.Library;

internal sealed class LibraryRecoveryHostedService(
    RevisionFileStore store,
    LibraryDatabase database,
    ILogger<LibraryRecoveryHostedService> logger) : IHostedService
{
    private static readonly Action<ILogger, int, Exception?> LogRecovered =
        LoggerMessage.Define<int>(
            LogLevel.Information,
            new EventId(40, "LibraryRecoveryCompleted"),
            "Library revision-store recovery completed with {RecoveredOperationCount} repaired operations.");

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var report = await store.RecoverAsync(cancellationToken);
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT operation_id
              FROM library_journal
             WHERE state IN ('committed', 'acknowledged');
            """;
        var operationIds = new List<Guid>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                operationIds.Add(Guid.ParseExact(reader.GetString(0), "D"));
            }
        }

        foreach (var operationId in operationIds)
        {
            var operation = await store.GetOperationAsync(new OperationId(operationId), cancellationToken);
            if (operation is null)
            {
                throw new InvalidDataException(
                    $"Library database operation {operationId:D} has no revision-store journal.");
            }

            if (operation.State == RevisionStoreOperationState.Published)
            {
                await store.MarkDatabaseReadyAsync(new OperationId(operationId), cancellationToken);
            }

            if (operation.State == RevisionStoreOperationState.DatabaseReady)
            {
                await store.AcknowledgeAsync(new OperationId(operationId), cancellationToken);
            }

            await using var acknowledge = connection.CreateCommand();
            acknowledge.CommandText = """
                UPDATE library_journal
                   SET state = 'acknowledged', updated_at = $updatedAt
                 WHERE operation_id = $operationId;
                """;
            acknowledge.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToString("O"));
            acknowledge.Parameters.AddWithValue("$operationId", operationId.ToString("D"));
            await acknowledge.ExecuteNonQueryAsync(cancellationToken);
        }

        LogRecovered(logger, report.RecoveredOperationCount, null);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
