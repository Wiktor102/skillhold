namespace Skillhold.Server.Library;

internal sealed class LibraryRecoveryHostedService(
	RevisionFileStore store,
	RevisionFileStoreAdapter storage,
	LibraryDatabase database,
	ILogger<LibraryRecoveryHostedService> logger) : IHostedService {
	private static readonly Action<ILogger, int, Exception?> LogRecovered =
		LoggerMessage.Define<int>(
			LogLevel.Information,
			new EventId(40, "LibraryRecoveryCompleted"),
			"Library revision-store recovery completed with {RecoveredOperationCount} repaired operations.");

	public async Task StartAsync(CancellationToken cancellationToken) {
		var report = await store.RecoverAsync(cancellationToken);
		var operations = report.Operations.ToDictionary(operation => operation.OperationId.Value);
		await using var connection = await database.OpenConnectionAsync(cancellationToken);
		await using var command = connection.CreateCommand();
		command.CommandText = """
            SELECT operation_id, skill_id, revision_id FROM skill_revisions WHERE is_tombstone = 0;
            """;
		await using var reader = await command.ExecuteReaderAsync(cancellationToken);
		while (await reader.ReadAsync(cancellationToken)) {
			var id = LibraryRepository.ReadGuid(reader, 0);
			if (!operations.TryGetValue(id, out var operation) ||
				operation.SkillId.Value != LibraryRepository.ReadGuid(reader, 1) ||
				operation.RevisionId.Value != LibraryRepository.ReadGuid(reader, 2)) {
				throw new InvalidDataException($"Library operation {id:D} has no matching revision-store journal.");
			}

			if (operation.State != RevisionStoreOperationState.Acknowledged) {
				await storage.CompleteAsync(id, cancellationToken);
			}
		}

		LogRecovered(logger, report.RecoveredOperationCount, null);
	}

	public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}