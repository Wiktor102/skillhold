using Microsoft.Data.Sqlite;
using Skillhold.Server.Persistence;

namespace Skillhold.Server.Library;

public sealed class LibraryDatabase(string connectionString) {
	public Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken = default) =>
		AuthorityDatabaseConnection.OpenAsync(connectionString, cancellationToken);
}