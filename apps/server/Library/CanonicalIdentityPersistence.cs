namespace Skillhold.Server.Library;

internal static class CanonicalIdentityPersistence {
	public static async Task UpsertAsync(
		LibraryDatabase database,
		Guid skillId,
		string directoryName,
		string hash,
		DateTimeOffset? observedAt,
		CancellationToken cancellationToken) {
		await using var connection = await database.OpenConnectionAsync(cancellationToken);
		await using var command = connection.CreateCommand();
		command.CommandText = """
            INSERT INTO canonical_identities (
                skill_id, directory_name, last_manifest_hash, last_seen_at)
            VALUES ($skillId, $directoryName, $hash, $seenAt)
            ON CONFLICT(skill_id) DO UPDATE SET
                directory_name = excluded.directory_name,
                last_manifest_hash = excluded.last_manifest_hash,
                last_seen_at = excluded.last_seen_at;
            """;
		command.Parameters.AddWithValue("$skillId", skillId.ToString("D"));
		command.Parameters.AddWithValue("$directoryName", directoryName);
		command.Parameters.AddWithValue("$hash", hash);
		command.Parameters.AddWithValue("$seenAt", (observedAt ?? DateTimeOffset.UtcNow).ToUniversalTime().ToString("O"));
		await command.ExecuteNonQueryAsync(cancellationToken);
	}
}