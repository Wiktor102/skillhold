using Microsoft.Data.Sqlite;

namespace Skillhold.Server.Persistence;

internal static class AuthorityDatabaseConnection {
	public static async Task<SqliteConnection> OpenAsync(
		string connectionString,
		CancellationToken cancellationToken) {
		var connection = new SqliteConnection(connectionString);
		try {
			await connection.OpenAsync(cancellationToken);
			await using var command = connection.CreateCommand();
			command.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;";
			await command.ExecuteNonQueryAsync(cancellationToken);
			return connection;
		} catch {
			await connection.DisposeAsync();
			throw;
		}
	}
}