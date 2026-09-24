using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using SkillSync.Contracts.Transport;
using SkillSync.Server;
using SkillSync.Server.Library;

namespace SkillSync.Runtime.Tests;

public sealed class CanonicalStartupReconcileReviewTests
{
    private const string BootstrapSecret = "fixture-startup-bootstrap-secret-32-bytes";
    private const string OwnerPassword = "fixture-startup-owner-password";

    [Fact]
    public async Task RestartPublishesAnOfflineDeletionWithoutRestoringItsFolder()
    {
        var root = NewRoot();
        try
        {
            var (skillId, folderPath) = await CreateSkillAndStopServerAsync(root);
            Directory.Delete(folderPath, recursive: true);

            await using var factory = new StartupReviewFactory(root);
            using var client = factory.CreateClient();
            var watcher = factory.Services.GetRequiredService<ICanonicalLibraryWatcher>();

            Assert.False(Directory.Exists(folderPath));
            await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Explicit);
            await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Periodic);
            Assert.False(Directory.Exists(folderPath));

            await LoginAsync(client);
            var history = await client.GetFromJsonAsync<LibraryHistoryResponse>(
                $"/api/library/skills/{skillId:D}/history");

            Assert.Contains(history!.Revisions, revision => revision.IsTombstone);
        }
        finally
        {
            await DeleteRootAsync(root);
        }
    }

    [Fact]
    public async Task RestartKeepsAnOfflineRenameAndPublishesItAgainstTheExistingIdentity()
    {
        var root = NewRoot();
        try
        {
            var (skillId, folderPath) = await CreateSkillAndStopServerAsync(root);
            var renamedFolderPath = Path.Combine(Path.GetDirectoryName(folderPath)!, "After");
            Directory.Move(folderPath, renamedFolderPath);
            await File.WriteAllTextAsync(Path.Combine(renamedFolderPath, "SKILL.md"), "# After\n");

            await using var factory = new StartupReviewFactory(root);
            using var client = factory.CreateClient();
            var watcher = factory.Services.GetRequiredService<ICanonicalLibraryWatcher>();

            Assert.False(Directory.Exists(folderPath));
            Assert.True(Directory.Exists(renamedFolderPath));
            await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Explicit);

            await LoginAsync(client);
            var detail = await client.GetFromJsonAsync<LibrarySkillDetail>(
                $"/api/library/skills/{skillId:D}");
            var history = await client.GetFromJsonAsync<LibraryHistoryResponse>(
                $"/api/library/skills/{skillId:D}/history");

            Assert.Equal(skillId, detail!.Skill.SkillId);
            Assert.Equal("After", detail.Skill.Name);
            Assert.Equal(2, history!.Revisions.Count);
            Assert.DoesNotContain(history.Revisions, revision => revision.IsTombstone);
            Assert.Equal(
                "# After\n",
                await client.GetStringAsync($"/api/library/skills/{skillId:D}/files/SKILL.md"));
            Assert.False(Directory.Exists(folderPath));
            Assert.True(Directory.Exists(renamedFolderPath));
        }
        finally
        {
            await DeleteRootAsync(root);
        }
    }

    private static async Task<(Guid SkillId, string FolderPath)> CreateSkillAndStopServerAsync(string root)
    {
        await using var factory = new StartupReviewFactory(root);
        using var client = factory.CreateClient();
        var setup = new HttpRequestMessage(HttpMethod.Post, "/api/setup")
        {
            Content = JsonContent.Create(new SetupRequest(BootstrapSecret, OwnerPassword)),
        };
        setup.Headers.Add("X-SkillSync-Bootstrap", BootstrapSecret);
        using var setupResponse = await client.SendAsync(setup);
        setupResponse.EnsureSuccessStatusCode();
        var session = (await setupResponse.Content.ReadFromJsonAsync<SessionResponse>())!;

        var request = new CreateSkillRequest(
            Guid.NewGuid(),
            "Before",
            [new("SKILL.md", Convert.ToBase64String(Encoding.UTF8.GetBytes("# Before\n")), false)],
            "startup-review-fixture");
        var create = new HttpRequestMessage(HttpMethod.Post, "/api/library/skills")
        {
            Content = JsonContent.Create(request),
        };
        create.Headers.Add("X-CSRF-Token", session.CsrfToken!);
        using var createResponse = await client.SendAsync(create);
        createResponse.EnsureSuccessStatusCode();
        var created = (await createResponse.Content.ReadFromJsonAsync<LibraryMutationResponse>())!;
        var folderPath = Assert.Single(Directory.GetDirectories(Path.Combine(root, "canonical")));

        return (created.SkillId, folderPath);
    }

    private static async Task LoginAsync(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(OwnerPassword));
        response.EnsureSuccessStatusCode();
    }

    private static string NewRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), $"skills-sync-startup-review-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        return root;
    }

    private static Task DeleteRootAsync(string root)
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }

        return Task.CompletedTask;
    }

    private sealed class StartupReviewFactory : WebApplicationFactory<Program>
    {
        private readonly Dictionary<string, string?> previous = [];

        public StartupReviewFactory(string root)
        {
            var values = new Dictionary<string, string?>
            {
                ["Authority__DatabasePath"] = Path.Combine(root, "authority.sqlite3"),
                ["Authority__BootstrapSecret"] = BootstrapSecret,
                ["Authority__AllowInsecureCookies"] = "true",
                ["Library__StoreRoot"] = Path.Combine(root, "store"),
                ["Library__CanonicalRoot"] = Path.Combine(root, "canonical"),
                ["Library__ReconcileSeconds"] = "3600",
            };
            foreach (var (key, value) in values)
            {
                previous[key] = Environment.GetEnvironmentVariable(key);
                Environment.SetEnvironmentVariable(key, value);
            }
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.UseEnvironment("Development");

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            foreach (var (key, value) in previous)
            {
                Environment.SetEnvironmentVariable(key, value);
            }
        }
    }
}
