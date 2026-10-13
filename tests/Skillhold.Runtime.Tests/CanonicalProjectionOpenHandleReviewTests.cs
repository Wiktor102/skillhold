using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Skillhold.Contracts.Transport;
using Skillhold.Server;
using Skillhold.Server.Library;

namespace Skillhold.Runtime.Tests;

public sealed class CanonicalProjectionOpenHandleReviewTests {
	private const string BootstrapSecret = "fixture-projection-open-handle-bootstrap-secret-32-bytes";
	private const string OwnerPassword = "fixture-projection-open-handle-owner-password";
	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

	[Fact]
	public async Task EditThroughOpenLinuxHandleAfterOwnerProjectionRemainsInProjectionQuarantine() {
		// Linux permits renaming and unlinking a directory while a file in it
		// remains open. The later write then targets an unlinked inode unless
		// the projection keeps the old directory reachable for recovery.
		if (!OperatingSystem.IsLinux()) {
			return;
		}

		await using var fixture = await LibraryFixture.CreateAsync();
		var created = await fixture.SendMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
			HttpMethod.Post,
			"/api/library/skills",
			new(
				Guid.NewGuid(),
				"Open handle projection race",
				[FileInput("SKILL.md", "published-base")],
				null));

		var watcher = fixture.Factory.Services.GetRequiredService<CanonicalLibraryWatcher>();
		await watcher.StopAsync(CancellationToken.None);

		var skillDirectory = Assert.Single(Directory.GetDirectories(fixture.CanonicalRoot));
		var projectedFilePath = Path.Combine(skillDirectory, "SKILL.md");
		var lateEdit = Encoding.UTF8.GetBytes("edit-written-through-old-file-handle");
		await using (var oldFileHandle = new FileStream(
						 projectedFilePath,
						 FileMode.Open,
						 FileAccess.ReadWrite,
						 FileShare.ReadWrite | FileShare.Delete,
						 bufferSize: 4096,
						 useAsync: true)) {
			var published = await fixture.SendMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
				HttpMethod.Post,
				$"/api/library/skills/{created.SkillId:D}/revisions",
				new(
					Guid.NewGuid(),
					created.RevisionId!.Value,
					"Open handle projection race",
					[FileInput("SKILL.md", "owner-update")],
					null));

			Assert.Equal("published", published.Outcome);
			Assert.Equal(
				"owner-update",
				await System.IO.File.ReadAllTextAsync(
					Path.Combine(fixture.CanonicalRoot, Path.GetFileName(skillDirectory), "SKILL.md")));

			// The handle still references the pre-projection inode even though
			// the owner request has completed and installed the new folder.
			oldFileHandle.SetLength(0);
			oldFileHandle.Position = 0;
			await oldFileHandle.WriteAsync(lateEdit);
			await oldFileHandle.FlushAsync();
		}

		var quarantineRoot = Path.Combine(
			Path.GetDirectoryName(fixture.CanonicalRoot)!,
			$".{Path.GetFileName(fixture.CanonicalRoot)}-projection-quarantine");
		var retainedMarkdownFiles = Directory.Exists(quarantineRoot)
			? Directory.EnumerateFiles(quarantineRoot, "SKILL.md", SearchOption.AllDirectories)
			: Array.Empty<string>();
		var retainedLateEdit = false;
		foreach (var retainedFile in retainedMarkdownFiles) {
			var content = await System.IO.File.ReadAllBytesAsync(retainedFile);
			if (content.AsSpan().SequenceEqual(lateEdit)) {
				retainedLateEdit = true;
				break;
			}
		}

		Assert.True(
			retainedLateEdit,
			"The post-projection write through the old Linux file handle must remain reachable in projection quarantine.");
	}

	private static LibraryFileInput FileInput(string relativePath, string content) =>
		new(relativePath, Convert.ToBase64String(Encoding.UTF8.GetBytes(content)), false);

	private sealed class LibraryFixture : IAsyncDisposable {
		private LibraryFixture(string root, ServerTestFactory factory, HttpClient client, string csrfToken) {
			Root = root;
			Factory = factory;
			Client = client;
			CsrfToken = csrfToken;
		}

		public string Root { get; }

		public string CanonicalRoot => Path.Combine(Root, "canonical");

		public ServerTestFactory Factory { get; }

		private HttpClient Client { get; }

		private string CsrfToken { get; }

		public static async Task<LibraryFixture> CreateAsync() {
			var root = Path.Combine(Path.GetTempPath(), $"skillhold-open-handle-{Guid.NewGuid():N}");
			Directory.CreateDirectory(root);
			var factory = new ServerTestFactory(root, new Dictionary<string, string?> { ["Authority:BootstrapSecret"] = BootstrapSecret });
			var client = factory.CreateClient();
			var setup = new HttpRequestMessage(HttpMethod.Post, "/api/setup") {
				Content = JsonContent.Create(new SetupRequest(BootstrapSecret, OwnerPassword)),
			};
			setup.Headers.Add("X-Skillhold-Bootstrap", BootstrapSecret);
			using var response = await client.SendAsync(setup);
			Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
			var session = (await response.Content.ReadFromJsonAsync<SessionResponse>())!;
			return new(root, factory, client, session.CsrfToken!);
		}

		public async Task<TResponse> SendMutationAsync<TRequest, TResponse>(
			HttpMethod method,
			string path,
			TRequest body) {
			var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) };
			request.Headers.Add("X-CSRF-Token", CsrfToken);
			using var response = await Client.SendAsync(request);
			var responseText = await response.Content.ReadAsStringAsync();
			Assert.True(response.IsSuccessStatusCode, responseText);
			return JsonSerializer.Deserialize<TResponse>(responseText, JsonOptions)!;
		}

		public async ValueTask DisposeAsync() {
			Client.Dispose();
			await Factory.DisposeAsync();
			if (Directory.Exists(Root)) {
				Directory.Delete(Root, recursive: true);
			}
		}
	}

}