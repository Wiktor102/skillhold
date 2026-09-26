using Microsoft.Data.Sqlite;
using System.Globalization;

namespace Skillhold.Server.Persistence;

public sealed class DatabaseMigrator(
    string connectionString,
    string migrationDirectory,
    TimeProvider timeProvider,
    ILogger<DatabaseMigrator> logger)
{
    private const int BackupRetentionCount = 5;
    private const UnixFileMode OwnerDirectoryMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode OwnerFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private static readonly Action<ILogger, string, Exception?> LogBackupCreated =
        LoggerMessage.Define<string>(
            LogLevel.Information,
            new EventId(10, "MigrationBackupCreated"),
            "Created pre-migration SQLite backup at {BackupPath}.");

    private static readonly Action<ILogger, string, Exception?> LogMigrationApplied =
        LoggerMessage.Define<string>(
            LogLevel.Information,
            new EventId(11, "MigrationApplied"),
            "Applied database migration {MigrationName}.");

    public async Task MigrateAsync(CancellationToken cancellationToken = default)
    {
        var builder = new SqliteConnectionStringBuilder(connectionString);
        if (string.IsNullOrWhiteSpace(builder.DataSource))
        {
            throw new InvalidOperationException("The SQLite data source is required.");
        }

        var dataSource = Path.GetFullPath(builder.DataSource);
        Directory.CreateDirectory(Path.GetDirectoryName(dataSource)!);
        RestrictDirectory(Path.GetDirectoryName(dataSource)!);

        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await ConfigureConnectionAsync(connection, cancellationToken);
        await EnsureMigrationTableAsync(connection, cancellationToken);

        var migrations = Directory
            .EnumerateFiles(migrationDirectory, "*.sql", SearchOption.TopDirectoryOnly)
            .Order(StringComparer.Ordinal)
            .ToArray();
        var applied = await ReadAppliedMigrationsAsync(connection, cancellationToken);
        var pending = migrations.Where(path => !applied.Contains(Path.GetFileName(path))).ToArray();
        if (pending.Length == 0)
        {
            RestrictDatabaseFiles(dataSource);
            return;
        }

        if (File.Exists(dataSource) && new FileInfo(dataSource).Length > 0)
        {
            await CreateBackupAsync(connection, dataSource, cancellationToken);
        }

        foreach (var path in pending)
        {
            await ApplyMigrationAsync(connection, path, cancellationToken);
        }

        RestrictDatabaseFiles(dataSource);
    }

    private static async Task ConfigureConnectionAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_keys = ON; PRAGMA journal_mode = WAL; PRAGMA busy_timeout = 5000;";
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task EnsureMigrationTableAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS schema_migrations (
                migration_name TEXT PRIMARY KEY,
                applied_at TEXT NOT NULL
            );
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<HashSet<string>> ReadAppliedMigrationsAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        var applied = new HashSet<string>(StringComparer.Ordinal);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT migration_name FROM schema_migrations;";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            applied.Add(reader.GetString(0));
        }

        return applied;
    }

    private async Task CreateBackupAsync(
        SqliteConnection connection,
        string dataSource,
        CancellationToken cancellationToken)
    {
        var backupDirectory = Path.Combine(Path.GetDirectoryName(dataSource)!, "backups");
        Directory.CreateDirectory(backupDirectory);
        RestrictDirectory(backupDirectory);
        var stamp = timeProvider
            .GetUtcNow()
            .ToString("yyyyMMddTHHmmssfffZ", CultureInfo.InvariantCulture);
        var backupPath = Path.Combine(backupDirectory, $"authority-before-migration-{stamp}.sqlite3");
        await using (var backup = new SqliteConnection($"Data Source={backupPath};Mode=ReadWriteCreate;Pooling=False"))
        {
            await backup.OpenAsync(cancellationToken);
            connection.BackupDatabase(backup);
        }
        RestrictFile(backupPath);
        PruneBackups(backupDirectory);
        LogBackupCreated(logger, backupPath, null);
    }

    private async Task ApplyMigrationAsync(
        SqliteConnection connection,
        string path,
        CancellationToken cancellationToken)
    {
        var migrationName = Path.GetFileName(path);
        var sql = await File.ReadAllTextAsync(path, cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await using (var migration = connection.CreateCommand())
        {
            migration.Transaction = (SqliteTransaction)transaction;
            migration.CommandText = sql;
            await migration.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var record = connection.CreateCommand())
        {
            record.Transaction = (SqliteTransaction)transaction;
            record.CommandText =
                "INSERT INTO schema_migrations (migration_name, applied_at) VALUES ($name, $appliedAt);";
            record.Parameters.AddWithValue("$name", migrationName);
            record.Parameters.AddWithValue("$appliedAt", timeProvider.GetUtcNow().ToString("O"));
            await record.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        LogMigrationApplied(logger, migrationName, null);
    }

    private static void RestrictDatabaseFiles(string dataSource)
    {
        RestrictFile(dataSource);
        RestrictFile($"{dataSource}-wal");
        RestrictFile($"{dataSource}-shm");
    }

    private static void RestrictDirectory(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, OwnerDirectoryMode);
        }
    }

    private static void RestrictFile(string path)
    {
        if (!OperatingSystem.IsWindows() && File.Exists(path))
        {
            File.SetUnixFileMode(path, OwnerFileMode);
        }
    }

    private static void PruneBackups(string backupDirectory)
    {
        foreach (var expiredBackup in Directory
            .EnumerateFiles(backupDirectory, "authority-before-migration-*.sqlite3")
            .OrderDescending(StringComparer.Ordinal)
            .Skip(BackupRetentionCount))
        {
            File.Delete(expiredBackup);
        }
    }
}
