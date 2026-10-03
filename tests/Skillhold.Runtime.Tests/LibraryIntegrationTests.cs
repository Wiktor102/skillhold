using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Skillhold.Contracts.Transport;
using Skillhold.Server;
using Skillhold.Server.Library;

namespace Skillhold.Runtime.Tests;

public sealed class LibraryIntegrationTests
{
    private const string BootstrapSecret = "fixture-library-bootstrap-secret-32-bytes";
    private const string OwnerPassword = "fixture-library-owner-password";

    [Fact]
    public async Task OwnerSnapshotsExposeExactHistoricalAndConflictedFilesOnlyToOwner()
    {
        await using var fixture = await LibraryFixture.CreateAsync();
        var originalFiles = new LibraryFileInput[]
        {
            File("SKILL.md", "---\ndescription: Synthetic snapshot\n---\n# Original\r\n"),
            File("assets/fixture.bin", new byte[] { 0, 255, 1 }),
            File("scripts/run.sh", "#!/bin/sh\nexit 0\n") with { IsExecutable = true },
        };
        var created = await SendMutationAsync<CreateSkillRequest, LibraryMutationResponse>(fixture,
            HttpMethod.Post, "/api/library/skills", new(Guid.NewGuid(), "snapshot-fixture", originalFiles));
        var winner = await SendMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(fixture,
            HttpMethod.Post, $"/api/library/skills/{created.SkillId}/revisions",
            new(Guid.NewGuid(), created.RevisionId!.Value, "snapshot-fixture", [File("SKILL.md", "# Winner\n")]));
        var conflict = await SendMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(fixture,
            HttpMethod.Post, $"/api/library/skills/{created.SkillId}/revisions",
            new(Guid.NewGuid(), created.RevisionId.Value, "snapshot-fixture", originalFiles));
        Assert.Equal("conflict", conflict.Outcome);
        var conflicts = await fixture.Client.GetFromJsonAsync<LibraryConflictListResponse>("/api/library/conflicts");
        var incoming = conflicts!.Conflicts.Single().IncomingRevisionId;
        foreach (var revision in new[] { created.RevisionId.Value, incoming })
        {
            var snapshot = await fixture.Client.GetFromJsonAsync<DeviceLibrarySnapshotResponse>(
                $"/api/library/skills/{created.SkillId}/snapshot?revisionId={revision}");
            Assert.Equal(originalFiles, snapshot!.Files);
            Assert.Equal(revision, snapshot.RevisionId);
        }
        var current = await fixture.Client.GetFromJsonAsync<DeviceLibrarySnapshotResponse>(
            $"/api/library/skills/{created.SkillId}/snapshot");
        Assert.Equal(winner.RevisionId, current!.RevisionId);
        using var anonymous = fixture.Factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        using var denied = await anonymous.GetAsync($"/api/library/skills/{created.SkillId}/snapshot");
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        using var otherSkillRevision = await fixture.Client.GetAsync(
            $"/api/library/skills/{Guid.NewGuid()}/snapshot?revisionId={incoming}");
        Assert.Equal(HttpStatusCode.NotFound, otherSkillRevision.StatusCode);
    }

    [Fact]
    public async Task RecentActivityIsBoundedAndDoesNotChangeDurableCursorPages()
    {
        await using var fixture = await LibraryFixture.CreateAsync();
        for (var index = 0; index < 4; index++)
            await SendMutationAsync<CreateSkillRequest, LibraryMutationResponse>(fixture, HttpMethod.Post,
                "/api/library/skills", new(Guid.NewGuid(), $"activity-{index}", [File("SKILL.md", "# Synthetic\n")]));
        var durable = await fixture.Client.GetFromJsonAsync<LibraryChangeListResponse>("/api/library/changes?limit=2");
        var recent = await fixture.Client.GetFromJsonAsync<LibraryChangeListResponse>("/api/library/changes?recent=true&limit=2");
        Assert.Equal(new long[] { 1, 2 }, durable!.Changes.Select(change => change.Cursor));
        Assert.Equal(new long[] { 3, 4 }, recent!.Changes.Select(change => change.Cursor));
        Assert.Equal(4, recent.NextCursor);
        Assert.All(recent.Changes, change => Assert.Equal("owner", change.Source));
        var next = await fixture.Client.GetFromJsonAsync<LibraryChangeListResponse>($"/api/library/changes?after={durable.NextCursor}");
        Assert.Equal(recent.Changes, next!.Changes);
    }

    [Fact]
    public async Task CompleteFolderRoundTripsAndHistoryIsImmutable()
    {
        await using var fixture = await LibraryFixture.CreateAsync();
        var script = Encoding.UTF8.GetBytes("#!/bin/sh\nprintf 'fixture'\n");
        var binary = new byte[] { 0, 1, 2, 127, 128, 254, 255 };
        var createRequest = new CreateSkillRequest(
            Guid.NewGuid(),
            "Same name",
            [
                File("SKILL.md", "---\ndescription: Fixture description\n---\n# Test\n"),
                File("scripts/run.sh", script, executable: true),
                File("assets/blob.bin", binary),
            ],
            "synthetic-test");

        var created = await SendMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
            fixture,
            HttpMethod.Post,
            "/api/library/skills",
            createRequest);
        Assert.Equal("published", created.Outcome);

        var replay = await SendMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
            fixture,
            HttpMethod.Post,
            "/api/library/skills",
            createRequest);
        Assert.Equal(created, replay);

        using (var reusedOperation = await SendMutationRawAsync(
                   fixture,
                   HttpMethod.Post,
                   "/api/library/skills",
                   createRequest with { Name = "Different request" }))
        {
            Assert.Equal(HttpStatusCode.Conflict, reusedOperation.StatusCode);
        }

        var second = await SendMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
            fixture,
            HttpMethod.Post,
            "/api/library/skills",
            createRequest with { OperationId = Guid.NewGuid() });
        Assert.NotEqual(created.SkillId, second.SkillId);

        var list = await fixture.Client.GetFromJsonAsync<LibraryListResponse>("/api/library/skills?search=same");
        Assert.Equal(2, list!.Skills.Count);
        Assert.All(list.Skills, skill => Assert.Equal("Same name", skill.Name));

        var detail = await fixture.Client.GetFromJsonAsync<LibrarySkillDetail>(
            $"/api/library/skills/{created.SkillId:D}");
        Assert.Equal("Fixture description", detail!.Skill.Description);
        Assert.Equal(3, detail.Files.Count);
        Assert.True(detail.Files.Single(file => file.RelativePath == "scripts/run.sh").IsExecutable);

        var readBinary = await fixture.Client.GetByteArrayAsync(
            $"/api/library/skills/{created.SkillId:D}/files/assets/blob.bin");
        Assert.Equal(binary, readBinary);

        var archiveBytes = await fixture.Client.GetByteArrayAsync(
            $"/api/library/skills/{created.SkillId:D}/export");
        using (var archive = new ZipArchive(new MemoryStream(archiveBytes), ZipArchiveMode.Read))
        {
            Assert.Equal(binary, await ReadEntryAsync(archive, "assets/blob.bin"));
            Assert.Equal(script, await ReadEntryAsync(archive, "scripts/run.sh"));
            var mode = (uint)archive.GetEntry("scripts/run.sh")!.ExternalAttributes >> 16;
            Assert.NotEqual(0u, mode & 0x49u);
        }

        var renamed = await SendMutationAsync<RenameSkillRequest, LibraryMutationResponse>(
            fixture,
            HttpMethod.Post,
            $"/api/library/skills/{created.SkillId:D}/rename",
            new(Guid.NewGuid(), created.RevisionId!.Value, "Renamed skill"));
        var restored = await SendMutationAsync<RestoreSkillRequest, LibraryMutationResponse>(
            fixture,
            HttpMethod.Post,
            $"/api/library/skills/{created.SkillId:D}/restore",
            new(Guid.NewGuid(), renamed.RevisionId!.Value, created.RevisionId.Value));
        Assert.NotEqual(created.RevisionId, restored.RevisionId);

        var history = await fixture.Client.GetFromJsonAsync<LibraryHistoryResponse>(
            $"/api/library/skills/{created.SkillId:D}/history");
        Assert.Equal(3, history!.Revisions.Count);
        Assert.Contains(history.Revisions, revision => revision.RevisionId == created.RevisionId);

        var deleted = await SendMutationAsync<DeleteSkillRequest, LibraryMutationResponse>(
            fixture,
            HttpMethod.Post,
            $"/api/library/skills/{created.SkillId:D}/delete",
            new(Guid.NewGuid(), restored.RevisionId!.Value));
        Assert.Equal("published", deleted.Outcome);
        using var deletedRead = await fixture.Client.GetAsync(
            $"/api/library/skills/{created.SkillId:D}/files/SKILL.md");
        Assert.Equal(HttpStatusCode.Gone, deletedRead.StatusCode);
    }

    [Fact]
    public async Task StaleWritesPreserveIncomingSnapshotAndResolutionChecksCurrentBase()
    {
        await using var fixture = await LibraryFixture.CreateAsync();
        var created = await SendMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
            fixture,
            HttpMethod.Post,
            "/api/library/skills",
            new(Guid.NewGuid(), "Conflict skill", [File("SKILL.md", "base")], null));
        var winner = await SendMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
            fixture,
            HttpMethod.Post,
            $"/api/library/skills/{created.SkillId:D}/revisions",
            new(Guid.NewGuid(), created.RevisionId!.Value, "Conflict skill", [File("SKILL.md", "winner")], null));
        var staleRequest = new PublishSkillRevisionRequest(
            Guid.NewGuid(),
            created.RevisionId.Value,
            "Conflict skill",
            [File("SKILL.md", "incoming")],
            null);
        var conflict = await SendMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
            fixture,
            HttpMethod.Post,
            $"/api/library/skills/{created.SkillId:D}/revisions",
            staleRequest);
        Assert.Equal("conflict", conflict.Outcome);
        Assert.NotNull(conflict.ConflictId);

        var conflictReplay = await SendMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
            fixture,
            HttpMethod.Post,
            $"/api/library/skills/{created.SkillId:D}/revisions",
            staleRequest);
        Assert.Equal(conflict, conflictReplay);
        using var incomingResponse = await fixture.Client.GetAsync(
            $"/api/library/skills/{created.SkillId:D}/files/SKILL.md?revisionId={conflict.RevisionId:D}");
        var incoming = await incomingResponse.Content.ReadAsStringAsync();
        Assert.True(incomingResponse.IsSuccessStatusCode, incoming);
        Assert.Equal("incoming", incoming);

        var later = await SendMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
            fixture,
            HttpMethod.Post,
            $"/api/library/skills/{created.SkillId:D}/revisions",
            new(Guid.NewGuid(), winner.RevisionId!.Value, "Conflict skill", [File("SKILL.md", "later")], null));
        using (var racedResolution = await SendMutationRawAsync(
                   fixture,
                   HttpMethod.Post,
                   $"/api/library/conflicts/{conflict.ConflictId:D}/resolve",
                   new ResolveLibraryConflictRequest(
                       Guid.NewGuid(),
                       winner.RevisionId.Value,
                       LibraryConflictResolution.UseIncoming)))
        {
            Assert.Equal(HttpStatusCode.Conflict, racedResolution.StatusCode);
        }

        var resolved = await SendMutationAsync<ResolveLibraryConflictRequest, LibraryMutationResponse>(
            fixture,
            HttpMethod.Post,
            $"/api/library/conflicts/{conflict.ConflictId:D}/resolve",
            new(Guid.NewGuid(), later.RevisionId!.Value, LibraryConflictResolution.UseIncoming));
        Assert.Equal("resolved", resolved.Outcome);
        Assert.NotEqual(conflict.RevisionId, resolved.RevisionId);
        var canonical = await fixture.Client.GetStringAsync(
            $"/api/library/skills/{created.SkillId:D}/files/SKILL.md");
        Assert.Equal("incoming", canonical);

        using var repeatedResolution = await SendMutationRawAsync(
            fixture,
            HttpMethod.Post,
            $"/api/library/conflicts/{conflict.ConflictId:D}/resolve",
            new ResolveLibraryConflictRequest(
                Guid.NewGuid(),
                resolved.RevisionId!.Value,
                LibraryConflictResolution.KeepCanonical));
        Assert.Equal(HttpStatusCode.Conflict, repeatedResolution.StatusCode);
    }

    [Fact]
    public async Task UnsafeAndCollidingArchivesFailBeforePublication()
    {
        await using var fixture = await LibraryFixture.CreateAsync();
        foreach (var entries in new[]
                 {
                     new[] { ("../escape.txt", "escape") },
                     new[] { ("Readme.md", "one"), ("README.md", "two") },
                 })
        {
            var request = new ImportSkillArchiveRequest(
                Guid.NewGuid(),
                "Rejected archive",
                Convert.ToBase64String(CreateZip(entries)),
                null);
            using var response = await SendMutationRawAsync(
                fixture,
                HttpMethod.Post,
                "/api/library/imports/archive",
                request);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        var list = await fixture.Client.GetFromJsonAsync<LibraryListResponse>("/api/library/skills");
        Assert.Empty(list!.Skills);
    }

    [Fact]
    public async Task RetryAfterFilesystemPublicationBeforeDatabaseCommitUsesTheSameRevision()
    {
        var root = Path.Combine(Path.GetTempPath(), $"skillhold-library-crash-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var request = new CreateSkillRequest(
            Guid.NewGuid(),
            "Crash retry",
            [File("SKILL.md", "retry-safe")],
            null);
        try
        {
            await using (var crashingFactory = new LibraryFactory(
                             root,
                             RevisionStoreCrashPoint.AfterPublishedJournal))
            {
                using var client = crashingFactory.CreateClient();
                var session = await SetupOwnerAsync(client);
                using var failed = await SendMutationRawAsync(
                    client,
                    session.CsrfToken!,
                    HttpMethod.Post,
                    "/api/library/skills",
                    request);
                Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
            }

            await using (var recoveredFactory = new LibraryFactory(root))
            {
                using var client = recoveredFactory.CreateClient();
                using var login = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(OwnerPassword));
                login.EnsureSuccessStatusCode();
                var session = await login.Content.ReadFromJsonAsync<SessionResponse>();
                using var retried = await SendMutationRawAsync(
                    client,
                    session!.CsrfToken!,
                    HttpMethod.Post,
                    "/api/library/skills",
                    request);
                retried.EnsureSuccessStatusCode();
                var result = await retried.Content.ReadFromJsonAsync<LibraryMutationResponse>();
                Assert.Equal("published", result!.Outcome);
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
    public async Task OwnerPublicationDoesNotOverwriteAnUnobservedCanonicalFolderEdit()
    {
        await using var fixture = await LibraryFixture.CreateAsync();
        var created = await SendMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
            fixture,
            HttpMethod.Post,
            "/api/library/skills",
            new(Guid.NewGuid(), "Projection race", [File("SKILL.md", "base")], null));
        var canonicalRoot = Path.Combine(fixture.Root, "canonical");
        var skillFolder = Assert.Single(Directory.GetDirectories(canonicalRoot));
        var projectedFile = Path.Combine(skillFolder, "SKILL.md");
        await fixture.Factory.Services
            .GetRequiredService<CanonicalLibraryWatcher>()
            .StopAsync(CancellationToken.None);
        await System.IO.File.WriteAllTextAsync(projectedFile, "external-edit");

        var published = await SendMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
            fixture,
            HttpMethod.Post,
            $"/api/library/skills/{created.SkillId:D}/revisions",
            new(
                Guid.NewGuid(),
                created.RevisionId!.Value,
                "Projection race",
                [File("SKILL.md", "owner-update")],
                null));

        Assert.Equal("published", published.Outcome);
        Assert.Equal("external-edit", await System.IO.File.ReadAllTextAsync(projectedFile));
        Assert.Equal(
            "owner-update",
            await fixture.Client.GetStringAsync($"/api/library/skills/{created.SkillId:D}/files/SKILL.md"));
    }

    private static LibraryFileInput File(string path, string content, bool executable = false) =>
        File(path, Encoding.UTF8.GetBytes(content), executable);

    private static LibraryFileInput File(string path, byte[] content, bool executable = false) =>
        new(path, Convert.ToBase64String(content), executable);

    private static async Task<TResponse> SendMutationAsync<TRequest, TResponse>(
        LibraryFixture fixture,
        HttpMethod method,
        string path,
        TRequest body)
    {
        using var response = await SendMutationRawAsync(fixture, method, path, body);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<TResponse>())!;
    }

    private static Task<HttpResponseMessage> SendMutationRawAsync<TRequest>(
        LibraryFixture fixture,
        HttpMethod method,
        string path,
        TRequest body)
    {
        var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF-Token", fixture.CsrfToken);
        return fixture.Client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> SendMutationRawAsync<TRequest>(
        HttpClient client,
        string csrfToken,
        HttpMethod method,
        string path,
        TRequest body)
    {
        var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF-Token", csrfToken);
        return client.SendAsync(request);
    }

    private static async Task<SessionResponse> SetupOwnerAsync(HttpClient client)
    {
        var setup = new HttpRequestMessage(HttpMethod.Post, "/api/setup")
        {
            Content = JsonContent.Create(new SetupRequest(BootstrapSecret, OwnerPassword)),
        };
        setup.Headers.Add("X-Skillhold-Bootstrap", BootstrapSecret);
        using var response = await client.SendAsync(setup);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<SessionResponse>())!;
    }

    private static async Task<byte[]> ReadEntryAsync(ZipArchive archive, string path)
    {
        await using var content = archive.GetEntry(path)!.Open();
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer);
        return buffer.ToArray();
    }

    private static byte[] CreateZip(IEnumerable<(string Path, string Content)> entries)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in entries)
            {
                var entry = archive.CreateEntry(path);
                using var writer = new StreamWriter(entry.Open(), Encoding.UTF8, leaveOpen: false);
                writer.Write(content);
            }
        }

        return buffer.ToArray();
    }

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

        public string CsrfToken { get; }

        public static async Task<LibraryFixture> CreateAsync()
        {
            var root = Path.Combine(Path.GetTempPath(), $"skillhold-library-{Guid.NewGuid():N}");
            Directory.CreateDirectory(root);
            var factory = new LibraryFactory(root);
            var client = factory.CreateClient();
            var session = await SetupOwnerAsync(client);
            return new(root, factory, client, session!.CsrfToken!);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Factory.DisposeAsync();
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
    }

    private sealed class LibraryFactory : WebApplicationFactory<Program>
    {
        private readonly Dictionary<string, string?> previous = [];
        private readonly string root;
        private readonly RevisionStoreCrashPoint? crashPoint;

        public LibraryFactory(string root, RevisionStoreCrashPoint? crashPoint = null)
        {
            this.root = root;
            this.crashPoint = crashPoint;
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
            if (crashPoint is { } point)
            {
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<RevisionFileStore>();
                    services.AddSingleton(new RevisionFileStore(
                        Path.Combine(root, "store"),
                        crashInjector: new RevisionStoreCrashInjector(point)));
                });
            }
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
