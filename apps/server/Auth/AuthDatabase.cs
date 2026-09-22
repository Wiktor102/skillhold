using Microsoft.Data.Sqlite;

namespace SkillSync.Server.Auth;

/// <summary>
/// Opens connections to the authority database. Schema creation and migration
/// stay with the server persistence owner. Auth code only uses the fixed tables
/// from 001_InitialAuthority.sql.
/// </summary>
public sealed class AuthDatabase
{
    private readonly string connectionString;

    public AuthDatabase(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("A SQLite connection string is required.", nameof(connectionString));
        }

        this.connectionString = connectionString;
    }

    public async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken = default)
    {
        var connection = new SqliteConnection(connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            await ConfigureConnectionAsync(connection, cancellationToken);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private static async Task ConfigureConnectionAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;";
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}

internal static class AuthDatabaseValues
{
    public static string Format(DateTimeOffset value) => value.ToUniversalTime().ToString("O");

    public static bool TryParseDateTimeOffset(object value, out DateTimeOffset parsed)
    {
        if (value is string text &&
            DateTimeOffset.TryParse(
                text,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind,
                out parsed))
        {
            return true;
        }

        parsed = default;
        return false;
    }

    public static string? OptionalString(object value) => value is DBNull ? null : value as string;

    public static DateTimeOffset? OptionalDateTimeOffset(object value) =>
        TryParseDateTimeOffset(value, out var parsed) ? parsed : null;
}
