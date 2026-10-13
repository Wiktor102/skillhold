using Microsoft.Data.Sqlite;

namespace Skillhold.Runtime.Tests;

public sealed class ServerTestFactoryTests {
	[Fact]
	public async Task AlternateDatabaseReadAllowsRootDeletionWhileAnotherHostRemainsRunning() {
		var root = Path.Combine(Path.GetTempPath(), $"skillhold-fixture-cleanup-{Guid.NewGuid():N}");
		await using var otherFactory = new ServerTestFactory();
		using var otherClient = otherFactory.CreateClient();
		try {
			await using (var factory = new ServerTestFactory(root)) {
				using var client = factory.CreateClient();
				using var response = await client.GetAsync("/api/bootstrap");
				response.EnsureSuccessStatusCode();
				// This differs from the host's connection string, so clearing the host
				// pool alone cannot release a pooled helper connection on Windows.
				await using var reader = new SqliteConnection($"Data Source={Path.Combine(root, "authority.sqlite3")};Mode=ReadOnly;Pooling=False");
				await reader.OpenAsync();
				await using var command = reader.CreateCommand();
				command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table';";
				Assert.True((long)(await command.ExecuteScalarAsync())! > 0);
			}

			// The caller owns a supplied root and deletes it only after host shutdown.
			Assert.True(Directory.Exists(root));
			Directory.Delete(root, recursive: true);
			Assert.False(Directory.Exists(root));
			using var otherResponse = await otherClient.GetAsync("/api/bootstrap");
			otherResponse.EnsureSuccessStatusCode();
		} finally {
			if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
		}
	}
}