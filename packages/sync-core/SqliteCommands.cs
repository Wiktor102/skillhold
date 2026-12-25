using Microsoft.Data.Sqlite;

namespace Skillhold.SyncCore;

public static class SqliteCommands {
	public static async Task<int> ExecuteAsync(
		SqliteConnection connection,
		SqliteTransaction? transaction,
		string sql,
		CancellationToken cancellationToken,
		params (string Name, object? Value)[] parameters) {
		await using var command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = sql;
		foreach (var (name, value) in parameters) {
			command.Parameters.AddWithValue(name, value ?? DBNull.Value);
		}
		return await command.ExecuteNonQueryAsync(cancellationToken);
	}
}