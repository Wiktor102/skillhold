using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Skillhold.Server.Persistence;

namespace Skillhold.Runtime.Tests;

public sealed class DatabaseMigrationTests : IDisposable {
	private readonly string temporaryRoot = Path.Combine(
		Path.GetTempPath(),
		$"skillhold-migration-{Guid.NewGuid():N}");

	[Fact]
	public async Task FailedSchemaUpgradeCanBeRetriedAndOlderBinaryRefusesNewSchema() {
		var before = Directory.CreateDirectory(Path.Combine(temporaryRoot, "before")).FullName;
		var after = Directory.CreateDirectory(Path.Combine(temporaryRoot, "after")).FullName;
		var initial = Path.Combine(FindRepositoryRoot(), "apps/server/Persistence/Migrations/001_InitialAuthority.sql");
		File.Copy(initial, Path.Combine(before, Path.GetFileName(initial)));
		File.Copy(initial, Path.Combine(after, Path.GetFileName(initial)));
		var databasePath = Path.Combine(temporaryRoot, "authority.sqlite3");
		var connectionString = $"Data Source={databasePath};Pooling=False";
		var older = new DatabaseMigrator(connectionString, before, TimeProvider.System, NullLogger<DatabaseMigrator>.Instance);
		var newer = new DatabaseMigrator(connectionString, after, TimeProvider.System, NullLogger<DatabaseMigrator>.Instance);
		await older.MigrateAsync();

		var migration = Path.Combine(after, "002_TestUpgrade.sql");
		await File.WriteAllTextAsync(migration, "CREATE TABLE upgrade_marker (id INTEGER); INVALID SQL;");
		await Assert.ThrowsAsync<SqliteException>(() => newer.MigrateAsync());
		await older.MigrateAsync();

		// The retry can create the same table because the failed migration rolled back.
		await File.WriteAllTextAsync(migration, "CREATE TABLE upgrade_marker (id INTEGER);");
		await newer.MigrateAsync();
		var mismatch = await Assert.ThrowsAsync<InvalidOperationException>(() => older.MigrateAsync());
		Assert.Contains("migrations unknown to this server binary", mismatch.Message, StringComparison.Ordinal);
		await newer.MigrateAsync();
	}

	[Fact]
	public async Task MigrationsPersistDataAndCreateAPreMigrationBackup() {
		Directory.CreateDirectory(temporaryRoot);
		var migrationDirectory = Path.Combine(temporaryRoot, "migrations");
		Directory.CreateDirectory(migrationDirectory);
		File.Copy(
			Path.Combine(FindRepositoryRoot(), "apps/server/Persistence/Migrations/001_InitialAuthority.sql"),
			Path.Combine(migrationDirectory, "001_InitialAuthority.sql"));

		var databasePath = Path.Combine(temporaryRoot, "authority.sqlite3");
		var connectionString = $"Data Source={databasePath};Pooling=False";
		var migrator = new DatabaseMigrator(
			connectionString,
			migrationDirectory,
			TimeProvider.System,
			NullLogger<DatabaseMigrator>.Instance);

		await migrator.MigrateAsync();

		await using (var connection = new SqliteConnection(connectionString)) {
			await connection.OpenAsync();
			await using var insert = connection.CreateCommand();
			insert.CommandText = """
                INSERT INTO owner_account (
                    singleton_id,
                    password_hash,
                    created_at,
                    password_changed_at
                ) VALUES (1, 'synthetic-hash', '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z');
                """;
			await insert.ExecuteNonQueryAsync();
		}

		for (var version = 2; version <= 8; version++) {
			await Task.Delay(TimeSpan.FromMilliseconds(5));
			await File.WriteAllTextAsync(
				Path.Combine(migrationDirectory, $"{version:D3}_TestRestart.sql"),
				$"CREATE TABLE restart_marker_{version} (marker INTEGER PRIMARY KEY);");
			await migrator.MigrateAsync();
		}

		await using (var connection = new SqliteConnection(connectionString)) {
			await connection.OpenAsync();
			await using var query = connection.CreateCommand();
			query.CommandText = "SELECT password_hash FROM owner_account WHERE singleton_id = 1;";
			Assert.Equal("synthetic-hash", await query.ExecuteScalarAsync());
		}

		var backups = Directory.GetFiles(
			Path.Combine(temporaryRoot, "backups"),
			"authority-before-migration-*.sqlite3");
		Assert.Equal(5, backups.Length);

		var latestBackup = backups.OrderDescending(StringComparer.Ordinal).First();
		await using (var backup = new SqliteConnection($"Data Source={latestBackup};Mode=ReadOnly;Pooling=False")) {
			await backup.OpenAsync();
			await using var query = backup.CreateCommand();
			query.CommandText = "SELECT password_hash FROM owner_account WHERE singleton_id = 1;";
			Assert.Equal("synthetic-hash", await query.ExecuteScalarAsync());
		}

		if (!OperatingSystem.IsWindows()) {
			Assert.Equal(
				UnixFileMode.UserRead | UnixFileMode.UserWrite,
				File.GetUnixFileMode(databasePath));
			Assert.Equal(
				UnixFileMode.UserRead | UnixFileMode.UserWrite,
				File.GetUnixFileMode(latestBackup));
		}
	}

	[Fact]
	public async Task MigrationsRefuseADatabaseWithAMigrationThisServerDoesNotInclude() {
		var migrationDirectory = Path.Combine(temporaryRoot, "migrations");
		Directory.CreateDirectory(migrationDirectory);
		await File.WriteAllTextAsync(
			Path.Combine(migrationDirectory, "001_Current.sql"),
			"CREATE TABLE current_marker (marker INTEGER PRIMARY KEY);");
		var connectionString = $"Data Source={Path.Combine(temporaryRoot, "authority.sqlite3")};Pooling=False";
		var migrator = new DatabaseMigrator(
			connectionString,
			migrationDirectory,
			TimeProvider.System,
			NullLogger<DatabaseMigrator>.Instance);
		await migrator.MigrateAsync();

		await using (var connection = new SqliteConnection(connectionString)) {
			await connection.OpenAsync();
			await using var insert = connection.CreateCommand();
			insert.CommandText = """
                INSERT INTO schema_migrations (migration_name, applied_at)
                VALUES ('002_Retired.sql', '2026-01-01T00:00:00Z');
                """;
			await insert.ExecuteNonQueryAsync();
		}

		var error = await Assert.ThrowsAsync<InvalidOperationException>(() => migrator.MigrateAsync());
		Assert.Contains("002_Retired.sql", error.Message, StringComparison.Ordinal);
	}

	public void Dispose() {
		if (Directory.Exists(temporaryRoot)) {
			Directory.Delete(temporaryRoot, recursive: true);
		}

		GC.SuppressFinalize(this);
	}

	private static string FindRepositoryRoot() {
		var directory = new DirectoryInfo(Directory.GetCurrentDirectory());
		while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Skillhold.sln"))) {
			directory = directory.Parent;
		}

		return directory?.FullName
			?? throw new DirectoryNotFoundException("Could not locate the repository root.");
	}
}