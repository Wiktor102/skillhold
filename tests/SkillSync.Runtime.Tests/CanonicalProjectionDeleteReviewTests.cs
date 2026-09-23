using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using SkillSync.Contracts.Transport;
using SkillSync.Server;
using SkillSync.Server.Library;

namespace SkillSync.Runtime.Tests;

public sealed class CanonicalProjectionDeleteReviewTests
{
    private const string BootstrapSecret = "fixture-projection-delete-bootstrap-secret-32-bytes";
    private const string OwnerPassword = "fixture-projection-delete-owner-password";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task DeleteRacingAnUnscannedEditKeepsItAsAConflictAcrossRestart()
    {
        var root = Path.Combine(Path.GetTempPath(), $"skills-sync-delete-review-{Guid.NewGuid():N}");
        var canonicalRoot = Path.Combine(root, "canonical");
        var quarantineRoot = Path.Combine(root, ".canonical-delete-quarantine");
        var localEdit = new byte[] { 0, 1, 128, 255, 10, 13 };
        Guid skillId;
        Guid incomingRevisionId;
        Guid tombstoneRevisionId;
        string projectedDirectory;
        string quarantinedDirectory;
        try
        {
            await using (var fixture = await LibraryFixture.CreateAsync(root, configureOwner: true))
            {
                var created = await fixture.SendMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
                    HttpMethod.Post,
                    "/api/library/skills",
                    new(
                        Guid.NewGuid(),
                        "Delete race skill",
                        [FileInput("SKILL.md", Encoding.UTF8.GetBytes("canonical"))],
                        null));
                skillId = created.SkillId;
                projectedDirectory = Assert.Single(Directory.GetDirectories(canonicalRoot));

                // Hold the watcher before the edit so this reproduces the window
                // where an owner delete races an edit that has not been scanned.
                await fixture.Factory.Services
                    .GetRequiredService<CanonicalLibraryWatcher>()
                    .StopAsync(CancellationToken.None);
                await System.IO.File.WriteAllBytesAsync(Path.Combine(projectedDirectory, "SKILL.md"), localEdit);
                Directory.CreateDirectory(Path.Combine(projectedDirectory, "assets"));
                await System.IO.File.WriteAllBytesAsync(Path.Combine(projectedDirectory, "assets", "payload.bin"), localEdit);

                var deleted = await fixture.SendMutationAsync<DeleteSkillRequest, LibraryMutationResponse>(
                    HttpMethod.Post,
                    $"/api/library/skills/{skillId:D}/delete",
                    new(Guid.NewGuid(), created.RevisionId!.Value));
                Assert.Equal("published", deleted.Outcome);
                tombstoneRevisionId = deleted.RevisionId!.Value;
                Assert.False(Directory.Exists(projectedDirectory));

                var conflicts = await fixture.Client.GetFromJsonAsync<LibraryConflictListResponse>(
                    "/api/library/conflicts");
                var conflict = Assert.Single(conflicts!.Conflicts);
                Assert.Equal(skillId, conflict.SkillId);
                Assert.Equal(tombstoneRevisionId, conflict.CanonicalRevisionId);
                Assert.Equal(created.RevisionId, conflict.ExpectedBaseRevisionId);
                Assert.Equal("open", conflict.Status);
                incomingRevisionId = conflict.IncomingRevisionId;

                var incomingSkillMarkdown = await fixture.Client.GetByteArrayAsync(
                    $"/api/library/skills/{skillId:D}/files/SKILL.md?revisionId={incomingRevisionId:D}");
                var incomingAsset = await fixture.Client.GetByteArrayAsync(
                    $"/api/library/skills/{skillId:D}/files/assets/payload.bin?revisionId={incomingRevisionId:D}");
                Assert.Equal(localEdit, incomingSkillMarkdown);
                Assert.Equal(localEdit, incomingAsset);

                var history = await fixture.Client.GetFromJsonAsync<LibraryHistoryResponse>(
                    $"/api/library/skills/{skillId:D}/history");
                Assert.Equal(
                    "Delete race skill",
                    history!.Revisions.Single(revision => revision.RevisionId == incomingRevisionId).Name);

                quarantinedDirectory = Assert.Single(
                    Directory.GetDirectories(quarantineRoot, $"{skillId:N}-{tombstoneRevisionId:N}*"));
                Assert.Equal(localEdit, await System.IO.File.ReadAllBytesAsync(Path.Combine(quarantinedDirectory, "SKILL.md")));
                Assert.Equal(localEdit, await System.IO.File.ReadAllBytesAsync(Path.Combine(quarantinedDirectory, "assets", "payload.bin")));
            }

            await using (var restarted = await LibraryFixture.CreateAsync(root, configureOwner: false))
            {
                var conflicts = await restarted.Client.GetFromJsonAsync<LibraryConflictListResponse>(
                    "/api/library/conflicts");
                var conflict = Assert.Single(conflicts!.Conflicts);
                Assert.Equal(incomingRevisionId, conflict.IncomingRevisionId);

                var skills = await restarted.Client.GetFromJsonAsync<LibraryListResponse>(
                    "/api/library/skills?includeDeleted=true");
                Assert.True(Assert.Single(skills!.Skills).IsDeleted);
                Assert.False(Directory.Exists(projectedDirectory));
                Assert.True(Directory.Exists(quarantinedDirectory));
                Assert.Equal(localEdit, await System.IO.File.ReadAllBytesAsync(Path.Combine(quarantinedDirectory, "SKILL.md")));
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ExecutableProjectionHashMatchesTheWatcherOnEveryPlatform()
    {
        var root = Path.Combine(Path.GetTempPath(), $"skills-sync-executable-projection-{Guid.NewGuid():N}");
        try
        {
            await using var fixture = await LibraryFixture.CreateAsync(root, configureOwner: true);
            var created = await fixture.SendMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
                HttpMethod.Post,
                "/api/library/skills",
                new(
                    Guid.NewGuid(),
                    "Executable projection skill",
                    [
                        FileInput("SKILL.md", Encoding.UTF8.GetBytes("canonical")),
                        FileInput("scripts/run.sh", Encoding.UTF8.GetBytes("#!/bin/sh\nexit 0\n"), executable: true),
                    ],
                    null));

            var watcher = fixture.Factory.Services.GetRequiredService<CanonicalLibraryWatcher>();
            await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Explicit);

            var history = await fixture.Client.GetFromJsonAsync<LibraryHistoryResponse>(
                $"/api/library/skills/{created.SkillId:D}/history");
            Assert.Single(history!.Revisions);
            Assert.Equal("owner", history.Revisions[0].Source);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static LibraryFileInput FileInput(string path, byte[] content, bool executable = false) =>
        new(path, Convert.ToBase64String(content), executable);

    private sealed class LibraryFixture : IAsyncDisposable
    {
        private LibraryFixture(string root, LibraryFactory factory, HttpClient client, string csrfToken)
        {
            Root = root;
            Factory = factory;
            Client = client;
            CsrfToken = csrfToken;
        }

        public string Root { get; }

        public LibraryFactory Factory { get; }

        public HttpClient Client { get; }

        private string CsrfToken { get; }

        public static async Task<LibraryFixture> CreateAsync(string root, bool configureOwner)
        {
            Directory.CreateDirectory(root);
            var factory = new LibraryFactory(root);
            var client = factory.CreateClient();
            SessionResponse session;
            if (configureOwner)
            {
                var setup = new HttpRequestMessage(HttpMethod.Post, "/api/setup")
                {
                    Content = JsonContent.Create(new SetupRequest(BootstrapSecret, OwnerPassword)),
                };
                setup.Headers.Add("X-SkillSync-Bootstrap", BootstrapSecret);
                using var response = await client.SendAsync(setup);
                Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
                session = (await response.Content.ReadFromJsonAsync<SessionResponse>())!;
            }
            else
            {
                using var login = await client.PostAsJsonAsync(
                    "/api/auth/login",
                    new LoginRequest(OwnerPassword));
                login.EnsureSuccessStatusCode();
                session = (await login.Content.ReadFromJsonAsync<SessionResponse>())!;
            }

            return new(root, factory, client, session.CsrfToken!);
        }

        public async Task<TResponse> SendMutationAsync<TRequest, TResponse>(
            HttpMethod method,
            string path,
            TRequest body)
        {
            var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) };
            request.Headers.Add("X-CSRF-Token", CsrfToken);
            using var response = await Client.SendAsync(request);
            var responseText = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, responseText);
            return JsonSerializer.Deserialize<TResponse>(responseText, JsonOptions)!;
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Factory.DisposeAsync();
            SqliteConnection.ClearAllPools();
        }
    }

    private sealed class LibraryFactory : WebApplicationFactory<Program>
    {
        private readonly Dictionary<string, string?> previous = [];

        public LibraryFactory(string root)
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

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
        }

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
