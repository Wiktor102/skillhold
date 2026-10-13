using Microsoft.Data.Sqlite;
using Skillhold.Server.Persistence;

namespace Skillhold.Server.Auth;

/// <summary>
/// Opens connections to the authority database. Schema creation and migration
/// stay with the server persistence owner. Auth code only uses the fixed tables
/// from 001_InitialAuthority.sql.
/// </summary>
public sealed class AuthDatabase {
	private readonly string connectionString;

	public AuthDatabase(string connectionString) {
		if (string.IsNullOrWhiteSpace(connectionString)) {
			throw new ArgumentException("A SQLite connection string is required.", nameof(connectionString));
		}

		this.connectionString = connectionString;
	}

	public Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken = default) =>
		AuthorityDatabaseConnection.OpenAsync(connectionString, cancellationToken);
}

internal static class AuthDatabaseValues {
	public static string Format(DateTimeOffset value) => value.ToUniversalTime().ToString("O");

	public static bool TryParseDateTimeOffset(object value, out DateTimeOffset parsed) {
		if (value is string text &&
			DateTimeOffset.TryParse(
				text,
				System.Globalization.CultureInfo.InvariantCulture,
				System.Globalization.DateTimeStyles.RoundtripKind,
				out parsed)) {
			return true;
		}

		parsed = default;
		return false;
	}

	public static string? OptionalString(object value) => value is DBNull ? null : value as string;

	public static DateTimeOffset? OptionalDateTimeOffset(object value) =>
		TryParseDateTimeOffset(value, out var parsed) ? parsed : null;
}