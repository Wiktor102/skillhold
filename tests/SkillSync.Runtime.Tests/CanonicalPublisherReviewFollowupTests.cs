using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Security.Cryptography;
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

public sealed class CanonicalPublisherReviewFollowupTests
{
    private const string BootstrapSecret = "fixture-publisher-followup-bootstrap-secret-32-bytes";
    private const string OwnerPassword = "fixture-publisher-followup-owner-password";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task InFlightExternalEditBasedOnAConflictsAfterOwnerPublishesC()
    {
        await using var fixture = await LibraryFixture.CreateAsync();
        var created = await CreateOwnerSkillAsync(fixture, "A");
        await fixture.StopHostedWatcherAsync();

        var folderPath = Assert.Single(Directory.GetDirectories(fixture.CanonicalRoot));
        var relativePath = Path.GetFileName(folderPath);
        var baseline = SingleFileSnapshot(relativePath, "A");
        var changePublisher = new BlockingPublisher(
            fixture.Factory.Services.GetRequiredService<ICanonicalLibraryChangePublisher>());
        using var watcher = CreateWatcher(fixture.CanonicalRoot, changePublisher);
        watcher.SeedPublishedIdentities(
            [new(relativePath, baseline.ContentHash, created.RevisionId)]);

        await File.WriteAllTextAsync(Path.Combine(folderPath, "SKILL.md"), "B");
        var reconcileTask = watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Explicit);
        var detected = await changePublisher.WaitForChangeAsync();
        Assert.Equal(CanonicalLibraryChangeKind.Changed, detected.Kind);
        Assert.Equal(created.RevisionId, detected.ExpectedBaseRevisionId);

        try
        {
            var ownerRevision = await PublishOwnerRevisionAsync(fixture, created, "C");
            Assert.Equal("published", ownerRevision.Outcome);

            changePublisher.Release();
            var reconciliation = await reconcileTask.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Equal(0, reconciliation.PublishedChangeCount);

            var conflict = await ReadSingleConflictAsync(fixture.Client);
            Assert.Equal(created.SkillId, conflict.SkillId);
            Assert.Equal(created.RevisionId, conflict.ExpectedBaseRevisionId);
            Assert.Equal(ownerRevision.RevisionId, conflict.CanonicalRevisionId);
            Assert.Equal("open", conflict.Status);
            Assert.Equal("C", await ReadSkillFileAsync(fixture.Client, created.SkillId, "SKILL.md"));
            Assert.Equal("B", await ReadSkillFileAsync(
                fixture.Client,
                created.SkillId,
                "SKILL.md",
                conflict.IncomingRevisionId));
        }
        finally
        {
            changePublisher.Release();
        }
    }

    [Fact]
    public async Task InFlightExternalDeletionBasedOnADoesNotDeleteOwnerRevisionC()
    {
        await using var fixture = await LibraryFixture.CreateAsync();
        var created = await CreateOwnerSkillAsync(fixture, "A");
        await fixture.StopHostedWatcherAsync();

        var folderPath = Assert.Single(Directory.GetDirectories(fixture.CanonicalRoot));
        var relativePath = Path.GetFileName(folderPath);
        var baseline = SingleFileSnapshot(relativePath, "A");
        var changePublisher = new BlockingPublisher(
            fixture.Factory.Services.GetRequiredService<ICanonicalLibraryChangePublisher>());
        using var watcher = CreateWatcher(fixture.CanonicalRoot, changePublisher);
        watcher.SeedPublishedIdentities(
            [new(relativePath, baseline.ContentHash, created.RevisionId)]);

        Directory.Delete(folderPath, recursive: true);
        var reconcileTask = watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Explicit);
        var detected = await changePublisher.WaitForChangeAsync();
        Assert.Equal(CanonicalLibraryChangeKind.Deleted, detected.Kind);
        Assert.Equal(created.RevisionId, detected.ExpectedBaseRevisionId);

        try
        {
            var ownerRevision = await PublishOwnerRevisionAsync(fixture, created, "C");
            Assert.Equal("published", ownerRevision.Outcome);

            changePublisher.Release();
            var reconciliation = await reconcileTask.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Equal(0, reconciliation.PublishedChangeCount);

            var conflict = await ReadSingleConflictAsync(fixture.Client);
            Assert.Equal(created.SkillId, conflict.SkillId);
            Assert.Equal(created.RevisionId, conflict.ExpectedBaseRevisionId);
            Assert.Equal(ownerRevision.RevisionId, conflict.CanonicalRevisionId);
            Assert.Equal("C", await ReadSkillFileAsync(fixture.Client, created.SkillId, "SKILL.md"));
            Assert.Equal("C", await File.ReadAllTextAsync(Path.Combine(folderPath, "SKILL.md")));
        }
        finally
        {
            changePublisher.Release();
        }
    }

    [Fact]
    public async Task InFlightEditAfterOwnerDeleteStaysOnTheOriginalTombstonedSkill()
    {
        await using var fixture = await LibraryFixture.CreateAsync();
        var created = await CreateOwnerSkillAsync(fixture, "A");
        await fixture.StopHostedWatcherAsync();

        var folderPath = Assert.Single(Directory.GetDirectories(fixture.CanonicalRoot));
        var relativePath = Path.GetFileName(folderPath);
        var baseline = SingleFileSnapshot(relativePath, "A");
        var changePublisher = new BlockingPublisher(
            fixture.Factory.Services.GetRequiredService<ICanonicalLibraryChangePublisher>());
        using var watcher = CreateWatcher(fixture.CanonicalRoot, changePublisher);
        watcher.SeedPublishedIdentities(
            [new(relativePath, baseline.ContentHash, created.RevisionId)]);

        await File.WriteAllTextAsync(Path.Combine(folderPath, "SKILL.md"), "B");
        var reconcileTask = watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Explicit);
        var detected = await changePublisher.WaitForChangeAsync();
        Assert.Equal(CanonicalLibraryChangeKind.Changed, detected.Kind);
        Assert.Equal(created.RevisionId, detected.ExpectedBaseRevisionId);

        try
        {
            var deleted = await fixture.SendMutationAsync<DeleteSkillRequest, LibraryMutationResponse>(
                HttpMethod.Post,
                $"/api/library/skills/{created.SkillId:D}/delete",
                new(Guid.NewGuid(), created.RevisionId!.Value));
            Assert.Equal("published", deleted.Outcome);

            changePublisher.Release();
            var reconciliation = await reconcileTask.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Equal(0, reconciliation.PublishedChangeCount);

            var skills = await fixture.Client.GetFromJsonAsync<LibraryListResponse>(
                "/api/library/skills?includeDeleted=true");
            var skill = Assert.Single(skills!.Skills);
            Assert.Equal(created.SkillId, skill.SkillId);
            Assert.True(skill.IsDeleted);

            var conflicts = await fixture.Client.GetFromJsonAsync<LibraryConflictListResponse>("/api/library/conflicts");
            Assert.NotEmpty(conflicts!.Conflicts);
            Assert.All(conflicts.Conflicts, conflict => Assert.Equal(created.SkillId, conflict.SkillId));
            Assert.Contains(conflicts.Conflicts, conflict =>
                conflict.ExpectedBaseRevisionId == created.RevisionId &&
                conflict.CanonicalRevisionId == deleted.RevisionId);
            foreach (var conflict in conflicts.Conflicts)
            {
                Assert.Equal("B", await ReadSkillFileAsync(
                    fixture.Client,
                    created.SkillId,
                    "SKILL.md",
                    conflict.IncomingRevisionId));
            }
        }
        finally
        {
            changePublisher.Release();
        }
    }

    [Fact]
    public async Task FreshExternalEditUsesTheRevisionInstalledByOwnerProjection()
    {
        await using var fixture = await LibraryFixture.CreateAsync();
        var created = await CreateOwnerSkillAsync(fixture, "A");
        var watcher = fixture.Factory.Services.GetRequiredService<CanonicalLibraryWatcher>();
        await watcher.StopAsync(CancellationToken.None);

        var ownerRevision = await PublishOwnerRevisionAsync(fixture, created, "C");
        Assert.Equal("published", ownerRevision.Outcome);

        var appliedProjection = await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Explicit);
        Assert.True(appliedProjection.IsValid);

        var folderPath = Assert.Single(Directory.GetDirectories(fixture.CanonicalRoot));
        await File.WriteAllTextAsync(Path.Combine(folderPath, "SKILL.md"), "D");
        var externalEdit = await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Explicit);

        Assert.Equal(1, externalEdit.PublishedChangeCount);
        Assert.Equal("D", await ReadSkillFileAsync(fixture.Client, created.SkillId, "SKILL.md"));
        var conflicts = await fixture.Client.GetFromJsonAsync<LibraryConflictListResponse>("/api/library/conflicts");
        Assert.Empty(conflicts!.Conflicts);

        var history = await fixture.Client.GetFromJsonAsync<LibraryHistoryResponse>(
            $"/api/library/skills/{created.SkillId:D}/history");
        Assert.Equal(3, history!.Revisions.Count);
        Assert.Contains(history.Revisions, revision => revision.RevisionId == ownerRevision.RevisionId);
    }

    [Fact]
    public async Task FirstScanPublishesAnEditToAnOwnerCreatedFolderAgainstItsStoredRevision()
    {
        await using var fixture = await LibraryFixture.CreateAsync();
        var watcher = fixture.Factory.Services.GetRequiredService<CanonicalLibraryWatcher>();
        await watcher.StopAsync(CancellationToken.None);

        var created = await CreateOwnerSkillAsync(fixture, "A");
        var folderPath = Assert.Single(Directory.GetDirectories(fixture.CanonicalRoot));
        await File.WriteAllTextAsync(Path.Combine(folderPath, "SKILL.md"), "B");

        var reconciliation = await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Startup);

        Assert.Equal(1, reconciliation.PublishedChangeCount);
        Assert.Equal("B", await ReadSkillFileAsync(fixture.Client, created.SkillId, "SKILL.md"));
        var history = await fixture.Client.GetFromJsonAsync<LibraryHistoryResponse>(
            $"/api/library/skills/{created.SkillId:D}/history");
        Assert.Equal(2, history!.Revisions.Count);
        Assert.Contains(history.Revisions, revision => revision.RevisionId == created.RevisionId);
        Assert.Contains(history.Revisions, revision => revision.ParentRevisionId == created.RevisionId);

        var conflicts = await fixture.Client.GetFromJsonAsync<LibraryConflictListResponse>("/api/library/conflicts");
        Assert.Empty(conflicts!.Conflicts);
    }

    [Theory]
    [InlineData("A")]
    [InlineData("B")]
    public async Task DeclinedOwnerProjectionDoesNotClaimAPreexistingFolder(
        string preexistingContent)
    {
        await using var fixture = await LibraryFixture.CreateAsync();
        var watcher = fixture.Factory.Services.GetRequiredService<CanonicalLibraryWatcher>();
        await watcher.StopAsync(CancellationToken.None);

        var operationId = Guid.NewGuid();
        var ownerSkillId = DeterministicGuid(operationId, "skill");
        var directoryName = $"collision--{ownerSkillId:N}";
        var preexistingFolder = Path.Combine(fixture.CanonicalRoot, directoryName);
        Directory.CreateDirectory(preexistingFolder);
        await File.WriteAllTextAsync(Path.Combine(preexistingFolder, "SKILL.md"), preexistingContent);

        var created = await fixture.SendMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
            HttpMethod.Post,
            "/api/library/skills",
            new(operationId, "collision", [Input("SKILL.md", "A")], null));
        Assert.Equal(ownerSkillId, created.SkillId);
        Assert.Equal("A", await ReadSkillFileAsync(fixture.Client, ownerSkillId, "SKILL.md"));
        Assert.Equal(preexistingContent, await File.ReadAllTextAsync(Path.Combine(preexistingFolder, "SKILL.md")));

        var reconciliation = await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Startup);

        Assert.Equal(1, reconciliation.PublishedChangeCount);
        var skills = await fixture.Client.GetFromJsonAsync<LibraryListResponse>(
            "/api/library/skills?includeDeleted=true");
        Assert.Equal(2, skills!.Skills.Count);
        Assert.Equal("A", await ReadSkillFileAsync(fixture.Client, ownerSkillId, "SKILL.md"));
        var separateExternalSkill = Assert.Single(skills.Skills, skill => skill.SkillId != ownerSkillId);
        Assert.Equal(preexistingContent, await ReadSkillFileAsync(
            fixture.Client,
            separateExternalSkill.SkillId,
            "SKILL.md"));
        Assert.Equal(preexistingContent, await File.ReadAllTextAsync(Path.Combine(preexistingFolder, "SKILL.md")));

        var conflicts = await fixture.Client.GetFromJsonAsync<LibraryConflictListResponse>("/api/library/conflicts");
        Assert.Empty(conflicts!.Conflicts);
    }

    [Fact]
    public async Task RecreatedSamePathAndContentGetsNewSkillIdAndRetriesStably()
    {
        await using var fixture = await LibraryFixture.CreateAsync();
        await fixture.StopHostedWatcherAsync();

        var retryPublisher = new CommitThenFailOncePublisher(
            fixture.Factory.Services.GetRequiredService<ICanonicalLibraryChangePublisher>());
        using var watcher = CreateWatcher(fixture.CanonicalRoot, retryPublisher);
        var fooPath = Path.Combine(fixture.CanonicalRoot, "foo");
        Directory.CreateDirectory(fooPath);
        await File.WriteAllTextAsync(Path.Combine(fooPath, "SKILL.md"), "A");

        var created = await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Explicit);
        Assert.Equal(1, created.PublishedChangeCount);
        var firstSkill = await ReadSingleSkillAsync(fixture.Client);

        var barPath = Path.Combine(fixture.CanonicalRoot, "bar");
        Directory.Move(fooPath, barPath);
        var renamed = await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Explicit);
        Assert.Equal(1, renamed.PublishedChangeCount);
        var renamedSkill = await ReadSingleSkillAsync(fixture.Client);
        Assert.Equal(firstSkill.SkillId, renamedSkill.SkillId);
        Assert.Equal("bar", renamedSkill.Name);

        Directory.CreateDirectory(fooPath);
        await File.WriteAllTextAsync(Path.Combine(fooPath, "SKILL.md"), "A");
        retryPublisher.FailAfterNextCommit();

        var interrupted = await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Explicit);
        Assert.Equal(0, interrupted.PublishedChangeCount);
        var retried = await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Explicit);
        Assert.Equal(1, retried.PublishedChangeCount);
        var unchanged = await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Explicit);
        Assert.Equal(0, unchanged.PublishedChangeCount);

        var skills = await fixture.Client.GetFromJsonAsync<LibraryListResponse>("/api/library/skills");
        Assert.Equal(2, skills!.Skills.Count);
        var recreatedSkill = Assert.Single(skills.Skills, skill => skill.Name == "foo");
        Assert.NotEqual(firstSkill.SkillId, recreatedSkill.SkillId);
        Assert.Equal("bar", Assert.Single(skills.Skills, skill => skill.SkillId == firstSkill.SkillId).Name);
        Assert.Equal("A", await ReadSkillFileAsync(fixture.Client, firstSkill.SkillId, "SKILL.md"));
        Assert.Equal("A", await ReadSkillFileAsync(fixture.Client, recreatedSkill.SkillId, "SKILL.md"));

        var repeatedAddIds = retryPublisher.Attempts
            .Where(change => change.Kind == CanonicalLibraryChangeKind.Added && change.RelativePath == "foo")
            .Select(change => change.ChangeId)
            .ToArray();
        Assert.Equal(3, repeatedAddIds.Length);
        Assert.All(repeatedAddIds, id => Assert.Equal(repeatedAddIds[0], id));
    }

    private static async Task<LibraryMutationResponse> CreateOwnerSkillAsync(
        LibraryFixture fixture,
        string content)
    {
        var created = await fixture.SendMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
            HttpMethod.Post,
            "/api/library/skills",
            new(Guid.NewGuid(), "Publisher review skill", [Input("SKILL.md", content)], null));
        Assert.Equal("published", created.Outcome);
        return created;
    }

    private static Task<LibraryMutationResponse> PublishOwnerRevisionAsync(
        LibraryFixture fixture,
        LibraryMutationResponse created,
        string content) =>
        fixture.SendMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
            HttpMethod.Post,
            $"/api/library/skills/{created.SkillId:D}/revisions",
            new(
                Guid.NewGuid(),
                created.RevisionId!.Value,
                "Publisher review skill",
                [Input("SKILL.md", content)],
                null));

    private static LibraryFileInput Input(string path, string content) =>
        new(path, Convert.ToBase64String(Encoding.UTF8.GetBytes(content)));

    private static Guid DeterministicGuid(Guid operationId, string discriminator)
    {
        var operationBytes = operationId.ToByteArray();
        var discriminatorBytes = Encoding.UTF8.GetBytes(discriminator);
        var input = new byte[operationBytes.Length + discriminatorBytes.Length];
        operationBytes.CopyTo(input, 0);
        discriminatorBytes.CopyTo(input, operationBytes.Length);
        var guidBytes = SHA256.HashData(input)[..16];
        guidBytes[6] = (byte)((guidBytes[6] & 0x0f) | 0x50);
        guidBytes[8] = (byte)((guidBytes[8] & 0x3f) | 0x80);
        return new Guid(guidBytes);
    }

    private static CanonicalLibraryFolderSnapshot SingleFileSnapshot(string relativePath, string content)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        return CanonicalLibraryFolderSnapshot.Create(
            relativePath,
            [new(
                $"{relativePath}/SKILL.md",
                Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
                bytes.LongLength,
                false,
                bytes)]);
    }

    private static CanonicalLibraryWatcher CreateWatcher(
        string root,
        ICanonicalLibraryChangePublisher publisher) =>
        new(
            new CanonicalLibraryWatcherOptions
            {
                RootPath = root,
                DebounceDelay = TimeSpan.Zero,
                StableScanDelay = TimeSpan.Zero,
                ReconciliationInterval = TimeSpan.FromHours(1),
                StableScanCount = 1,
                MaximumStableScanAttempts = 1,
                MissingFolderConfirmationScans = 1,
                MaximumFileBytes = 64 * 1024,
                MaximumTotalBytes = 256 * 1024,
            },
            publisher);

    private static async Task<LibraryConflictResponse> ReadSingleConflictAsync(HttpClient client)
    {
        var conflicts = await client.GetFromJsonAsync<LibraryConflictListResponse>("/api/library/conflicts");
        return Assert.Single(conflicts!.Conflicts);
    }

    private static async Task<LibrarySkillSummary> ReadSingleSkillAsync(HttpClient client)
    {
        var skills = await client.GetFromJsonAsync<LibraryListResponse>("/api/library/skills");
        return Assert.Single(skills!.Skills);
    }

    private static async Task<string> ReadSkillFileAsync(
        HttpClient client,
        Guid skillId,
        string path,
        Guid? revisionId = null)
    {
        var revision = revisionId is { } id ? $"?revisionId={id:D}" : string.Empty;
        var bytes = await client.GetByteArrayAsync($"/api/library/skills/{skillId:D}/files/{path}{revision}");
        return Encoding.UTF8.GetString(bytes);
    }

    private sealed class BlockingPublisher(ICanonicalLibraryChangePublisher inner)
        : ICanonicalLibraryRevisionAwareChangePublisher
    {
        private readonly TaskCompletionSource<CanonicalLibraryExternalChange> observed =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<CanonicalLibraryExternalChange> WaitForChangeAsync() =>
            observed.Task.WaitAsync(TimeSpan.FromSeconds(15));

        public void Release() => released.TrySetResult();

        public ValueTask PublishAsync(
            CanonicalLibraryExternalChange change,
            CancellationToken cancellationToken) =>
            inner.PublishAsync(change, cancellationToken);

        public async ValueTask<Guid?> PublishWithRevisionAsync(
            CanonicalLibraryExternalChange change,
            CancellationToken cancellationToken)
        {
            observed.TrySetResult(change);
            await released.Task.WaitAsync(cancellationToken);
            if (inner is ICanonicalLibraryRevisionAwareChangePublisher revisionAware)
            {
                return await revisionAware.PublishWithRevisionAsync(change, cancellationToken);
            }

            await inner.PublishAsync(change, cancellationToken);
            return null;
        }
    }

    private sealed class CommitThenFailOncePublisher(ICanonicalLibraryChangePublisher inner)
        : ICanonicalLibraryRevisionAwareChangePublisher
    {
        private int failAfterCommit;

        public ConcurrentQueue<CanonicalLibraryExternalChange> Attempts { get; } = new();

        public void FailAfterNextCommit() => Interlocked.Exchange(ref failAfterCommit, 1);

        public ValueTask PublishAsync(
            CanonicalLibraryExternalChange change,
            CancellationToken cancellationToken) =>
            inner.PublishAsync(change, cancellationToken);

        public async ValueTask<Guid?> PublishWithRevisionAsync(
            CanonicalLibraryExternalChange change,
            CancellationToken cancellationToken)
        {
            Attempts.Enqueue(change);
            var revisionAware = Assert.IsAssignableFrom<ICanonicalLibraryRevisionAwareChangePublisher>(inner);
            var revisionId = await revisionAware.PublishWithRevisionAsync(change, cancellationToken);
            if (change.Kind == CanonicalLibraryChangeKind.Added &&
                string.Equals(change.RelativePath, "foo", StringComparison.Ordinal) &&
                Interlocked.Exchange(ref failAfterCommit, 0) == 1)
            {
                throw new IOException("Injected failure after the publisher committed the operation.");
            }

            return revisionId;
        }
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

        public string CanonicalRoot => Path.Combine(Root, "canonical");

        public LibraryFactory Factory { get; }

        public HttpClient Client { get; }

        private string CsrfToken { get; }

        public static async Task<LibraryFixture> CreateAsync()
        {
            var root = Path.Combine(Path.GetTempPath(), $"skills-sync-publisher-followup-{Guid.NewGuid():N}");
            Directory.CreateDirectory(root);
            var factory = new LibraryFactory(root);
            var client = factory.CreateClient();
            try
            {
                var setup = new HttpRequestMessage(HttpMethod.Post, "/api/setup")
                {
                    Content = JsonContent.Create(new SetupRequest(BootstrapSecret, OwnerPassword)),
                };
                setup.Headers.Add("X-SkillSync-Bootstrap", BootstrapSecret);
                using var response = await client.SendAsync(setup);
                Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
                var session = (await response.Content.ReadFromJsonAsync<SessionResponse>())!;
                return new(root, factory, client, session.CsrfToken!);
            }
            catch
            {
                client.Dispose();
                await factory.DisposeAsync();
                SqliteConnection.ClearAllPools();
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, recursive: true);
                }

                throw;
            }
        }

        public async Task<TResponse> SendMutationAsync<TRequest, TResponse>(
            HttpMethod method,
            string path,
            TRequest body)
        {
            using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) };
            request.Headers.Add("X-CSRF-Token", CsrfToken);
            using var response = await Client.SendAsync(request);
            var responseText = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, responseText);
            return JsonSerializer.Deserialize<TResponse>(responseText, JsonOptions)!;
        }

        public Task StopHostedWatcherAsync() =>
            Factory.Services.GetRequiredService<CanonicalLibraryWatcher>().StopAsync(CancellationToken.None);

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
