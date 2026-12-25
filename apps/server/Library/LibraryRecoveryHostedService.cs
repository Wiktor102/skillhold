using Microsoft.Data.Sqlite;

namespace Skillhold.Server.Library;

internal sealed class LibraryRecoveryHostedService(
	RevisionFileStore store,
	RevisionFileStoreAdapter storage,
	LibraryDatabase database) : IHostedService {
	public async Task StartAsync(CancellationToken cancellationToken) {
		await store.RecoverAsync(cancellationToken);
		await using var connection = await database.OpenConnectionAsync(cancellationToken);
		await RefreshDescriptionsAsync(connection, cancellationToken);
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