using Microsoft.Data.Sqlite;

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

		await RefreshDescriptionsAsync(connection, cancellationToken);
		LogRecovered(logger, report.RecoveredOperationCount, null);
	}

	/// <summary>
	/// Descriptions are saved with each revision, so skills published before the parser
	/// could read theirs need it read again from the stored SKILL.md.
	/// </summary>
	private async Task RefreshDescriptionsAsync(SqliteConnection connection, CancellationToken cancellationToken) {
		var current = new List<(Guid SkillId, Guid RevisionId)>();
		await using (var select = connection.CreateCommand()) {
			select.CommandText = """
                SELECT s.skill_id, r.revision_id
                  FROM skills s
                  JOIN skill_revisions r ON r.revision_id = s.canonical_revision_id
                 WHERE r.is_tombstone = 0;
                """;
			await using var reader = await select.ExecuteReaderAsync(cancellationToken);
			while (await reader.ReadAsync(cancellationToken)) {
				current.Add((LibraryRepository.ReadGuid(reader, 0), LibraryRepository.ReadGuid(reader, 1)));
			}
		}

		foreach (var (skillId, revisionId) in current) {
			string? description;
			try {
				description = (await storage.ReadAsync(skillId, revisionId, cancellationToken)).Frontmatter?.Description;
			} catch (Exception exception) when (exception is LibraryException or IOException or UnauthorizedAccessException) {
				// An unreadable description must not stop the server from starting.
				continue;
			}

			await using var update = connection.CreateCommand();
			update.CommandText = """
                UPDATE skill_revisions SET description = $description
                 WHERE revision_id = $revisionId AND description IS NOT $description;
                """;
			update.Parameters.AddWithValue("$description", (object?)description ?? DBNull.Value);
			update.Parameters.AddWithValue("$revisionId", revisionId.ToString("D"));
			await update.ExecuteNonQueryAsync(cancellationToken);
		}
	}

	public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}