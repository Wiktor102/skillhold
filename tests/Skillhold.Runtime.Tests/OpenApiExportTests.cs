using System.Text.Json;

namespace Skillhold.Runtime.Tests;

public sealed class OpenApiExportTests {
	[Fact]
	public async Task OpenApiExportBuildsMetadataWithoutCreatingRuntimeStorage() {
		var root = Path.Combine(Path.GetTempPath(), $"skillhold-export-{Guid.NewGuid():N}");
		try {
			await using var factory = new ServerTestFactory(new Dictionary<string, string?> {
				["OpenApi:ExportOnly"] = "true",
				["Authority:DatabasePath"] = Path.Combine(root, "authority.sqlite3"),
				["Library:StoreRoot"] = Path.Combine(root, "store"),
			});
			using var client = factory.CreateClient();
			using var response = await client.GetAsync("/openapi/v1.json");
			response.EnsureSuccessStatusCode();
			using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
			var paths = document.RootElement.GetProperty("paths");
			Assert.True(paths.TryGetProperty("/api/bootstrap", out _));
			Assert.True(paths.TryGetProperty("/api/setup", out _));
			Assert.True(paths.TryGetProperty("/api/library/imports/archive", out _));
			Assert.False(paths.TryGetProperty("/api/library/imports/path", out _));
			Assert.False(paths.TryGetProperty("/api/library/watcher", out _));
			Assert.False(Directory.Exists(root));
		} finally {
			if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
		}
	}

}