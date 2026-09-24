using System.Security.Cryptography;
using System.Text;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using SkillSync.Contracts.Transport;
using SkillSync.Server;
using SkillSync.Server.Library;

namespace SkillSync.Runtime.Tests;

public sealed class CanonicalWatcherOperationReviewTests : IDisposable
{
    private const string BootstrapSecret = "fixture-watcher-operation-bootstrap-secret-32-bytes";
    private const string OwnerPassword = "fixture-watcher-operation-owner-password";

    private readonly string temporaryRoot = Path.Combine(
        Path.GetTempPath(),
        $"skills-sync-canonical-operation-review-{Guid.NewGuid():N}");

    [Fact]
    public async Task RepeatedContentStatesUseTheCanonicalRevisionAsTheOperationBase()
    {
        var initialRevisionId = Guid.NewGuid();
        var revisionForB = Guid.NewGuid();
        var revisionForA = Guid.NewGuid();
        var publisher = new RevisionRecordingPublisher([revisionForB, revisionForA, Guid.NewGuid()]);
        using var watcher = CreateWatcher(publisher);

        WriteSkill("A");
        var initialSnapshot = CreateSnapshot("A");
        watcher.SeedPublishedIdentities(
            [new("alpha", initialSnapshot.ContentHash, initialRevisionId)]);
        await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Startup);

        WriteSkill("B");
        var first = await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Periodic);
        WriteSkill("A");
        var second = await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Periodic);
        WriteSkill("B");
        var third = await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Periodic);

        Assert.Equal(1, first.PublishedChangeCount);
        Assert.Equal(1, second.PublishedChangeCount);
        Assert.Equal(1, third.PublishedChangeCount);
        Assert.Equal(3, publisher.Changes.Count);
        Assert.Equal(initialRevisionId, publisher.Changes[0].ExpectedBaseRevisionId);
        Assert.Equal(revisionForB, publisher.Changes[1].ExpectedBaseRevisionId);
        Assert.Equal(revisionForA, publisher.Changes[2].ExpectedBaseRevisionId);
        Assert.Equal(3, publisher.Changes.Select(static change => change.ChangeId).Distinct().Count());
        Assert.NotEqual(publisher.Changes[0].ChangeId, publisher.Changes[2].ChangeId);
    }

    [Fact]
    public async Task RetryAfterCommitBeforeWatcherAdvanceReusesTheOperationId()
    {
        var initialRevisionId = Guid.NewGuid();
        var publisher = new CommitThenFailOncePublisher();
        using var watcher = CreateWatcher(publisher);

        WriteSkill("A");
        var initialSnapshot = CreateSnapshot("A");
        watcher.SeedPublishedIdentities(
            [new("alpha", initialSnapshot.ContentHash, initialRevisionId)]);
        await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Startup);

        WriteSkill("B");
        var firstAttempt = await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Periodic);
        var retry = await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Periodic);
        var unchanged = await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Periodic);

        Assert.Equal(0, firstAttempt.PublishedChangeCount);
        Assert.Equal(1, retry.PublishedChangeCount);
        Assert.Equal(0, unchanged.PublishedChangeCount);
        Assert.Equal(2, publisher.AttemptedChangeIds.Count);
        Assert.Equal(publisher.AttemptedChangeIds[0], publisher.AttemptedChangeIds[1]);
        Assert.Single(publisher.AppliedChangeIds);
    }

    [Fact]
    public async Task AlreadyAppliedComparisonUsesWindowsObservableExecutableMode()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var root = Path.Combine(Path.GetTempPath(), $"skills-sync-watcher-mode-review-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var factory = new PublisherFactory(root);
        try
        {
            using var client = factory.CreateClient();
            var session = await SetupOwnerAsync(client);
            var publisher = Assert.IsAssignableFrom<ICanonicalLibraryRevisionAwareChangePublisher>(
                factory.Services.GetRequiredService<ICanonicalLibraryChangePublisher>());

            var externalSnapshot = CreateSnapshot("alpha", "before", scriptExecutable: false);
            var createdRevisionId = await publisher.PublishWithRevisionAsync(
                new CanonicalLibraryExternalChange(
                    Guid.NewGuid(),
                    CanonicalLibraryChangeKind.Added,
                    "alpha",
                    null,
                    externalSnapshot,
                    CanonicalLibraryReconciliationReason.Explicit,
                    DateTimeOffset.UtcNow,
                    "fixture"),
                CancellationToken.None);
            Assert.NotNull(createdRevisionId);

            var skillContent = Encoding.UTF8.GetBytes("before");
            var scriptContent = Encoding.UTF8.GetBytes("#!/bin/sh\nprintf 'fixture'\n");
            var createdSkillId = await ReadCanonicalSkillIdAsync(root, "alpha");
            using var publishRequest = new HttpRequestMessage(
                HttpMethod.Post,
                $"/api/library/skills/{createdSkillId:D}/revisions");
            publishRequest.Content = JsonContent.Create(new PublishSkillRevisionRequest(
                Guid.NewGuid(),
                createdRevisionId.Value,
                "alpha",
                [
                    Input("SKILL.md", skillContent),
                    Input("scripts/run.sh", scriptContent, executable: true),
                ]));
            publishRequest.Headers.Add("X-CSRF-Token", session.CsrfToken!);
            using var publishResponse = await client.SendAsync(publishRequest);
            publishResponse.EnsureSuccessStatusCode();
            var ownerRevision = (await publishResponse.Content.ReadFromJsonAsync<LibraryMutationResponse>())!;
            Assert.NotNull(ownerRevision.RevisionId);

            var observableSnapshot = CreateSnapshot("alpha", "before", scriptExecutable: false);
            var replayedRevisionId = await publisher.PublishWithRevisionAsync(
                new CanonicalLibraryExternalChange(
                    Guid.NewGuid(),
                    CanonicalLibraryChangeKind.Changed,
                    "alpha",
                    null,
                    observableSnapshot,
                    CanonicalLibraryReconciliationReason.Explicit,
                    DateTimeOffset.UtcNow,
                    "fixture",
                    ownerRevision.RevisionId),
                CancellationToken.None);

            Assert.Equal(ownerRevision.RevisionId, replayedRevisionId);
        }
        finally
        {
            await factory.DisposeAsync();
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(temporaryRoot))
        {
            Directory.Delete(temporaryRoot, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    private CanonicalLibraryWatcher CreateWatcher(ICanonicalLibraryChangePublisher publisher)
    {
        Directory.CreateDirectory(temporaryRoot);
        return new CanonicalLibraryWatcher(
            new CanonicalLibraryWatcherOptions
            {
                RootPath = temporaryRoot,
                DebounceDelay = TimeSpan.Zero,
                StableScanDelay = TimeSpan.Zero,
                ReconciliationInterval = TimeSpan.FromHours(1),
                StableScanCount = 1,
                MaximumStableScanAttempts = 1,
                MissingFolderConfirmationScans = 2,
                MaximumFileBytes = 64 * 1024,
                MaximumTotalBytes = 256 * 1024,
            },
            publisher);
    }

    private void WriteSkill(string content)
    {
        var directory = Path.Combine(temporaryRoot, "alpha");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "SKILL.md"), content);
    }

    private static CanonicalLibraryFolderSnapshot CreateSnapshot(string content)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        return CanonicalLibraryFolderSnapshot.Create(
            "alpha",
            [new("alpha/SKILL.md", hash, bytes.LongLength, false, bytes)]);
    }

    private static CanonicalLibraryFolderSnapshot CreateSnapshot(
        string relativePath,
        string skillContent,
        bool scriptExecutable)
    {
        var skillBytes = Encoding.UTF8.GetBytes(skillContent);
        var scriptBytes = Encoding.UTF8.GetBytes("#!/bin/sh\nprintf 'fixture'\n");
        return CanonicalLibraryFolderSnapshot.Create(
            relativePath,
            [
                CreateFileSnapshot($"{relativePath}/SKILL.md", skillBytes, false),
                CreateFileSnapshot($"{relativePath}/scripts/run.sh", scriptBytes, scriptExecutable),
            ]);
    }

    private static CanonicalLibraryFileSnapshot CreateFileSnapshot(
        string relativePath,
        byte[] content,
        bool isExecutable) =>
        new(
            relativePath,
            Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant(),
            content.LongLength,
            isExecutable,
            content);

    private static LibraryFileInput Input(string relativePath, byte[] content, bool executable = false) =>
        new(relativePath, Convert.ToBase64String(content), executable);

    private static async Task<SessionResponse> SetupOwnerAsync(HttpClient client)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/setup")
        {
            Content = JsonContent.Create(new SetupRequest(BootstrapSecret, OwnerPassword)),
        };
        request.Headers.Add("X-SkillSync-Bootstrap", BootstrapSecret);
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<SessionResponse>())!;
    }

    private static async Task<Guid> ReadCanonicalSkillIdAsync(string root, string directoryName)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(root, "authority.sqlite3"),
            Mode = SqliteOpenMode.ReadWrite,
            Cache = SqliteCacheMode.Shared,
            Pooling = true,
        }.ToString();
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT skill_id FROM canonical_identities WHERE directory_name = $directoryName;";
        command.Parameters.AddWithValue("$directoryName", directoryName);
        var value = await command.ExecuteScalarAsync();
        return Guid.Parse((string)value!);
    }

    private sealed class PublisherFactory : WebApplicationFactory<Program>
    {
        private readonly Dictionary<string, string?> previous = [];

        public PublisherFactory(string root)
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
            if (!disposing)
            {
                return;
            }

            foreach (var (key, value) in previous)
            {
                Environment.SetEnvironmentVariable(key, value);
            }
        }
    }

    private sealed class RevisionRecordingPublisher(IReadOnlyList<Guid> revisions)
        : ICanonicalLibraryRevisionAwareChangePublisher
    {
        public List<CanonicalLibraryExternalChange> Changes { get; } = [];

        private int nextRevision;

        public async ValueTask PublishAsync(
            CanonicalLibraryExternalChange change,
            CancellationToken cancellationToken)
        {
            _ = await PublishWithRevisionAsync(change, cancellationToken);
        }

        public ValueTask<Guid?> PublishWithRevisionAsync(
            CanonicalLibraryExternalChange change,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Changes.Add(change);
            return ValueTask.FromResult<Guid?>(revisions[nextRevision++]);
        }
    }

    private sealed class CommitThenFailOncePublisher : ICanonicalLibraryRevisionAwareChangePublisher
    {
        private readonly Dictionary<Guid, Guid> applied = [];

        public List<Guid> AttemptedChangeIds { get; } = [];

        public IReadOnlyCollection<Guid> AppliedChangeIds => applied.Keys;

        public async ValueTask PublishAsync(
            CanonicalLibraryExternalChange change,
            CancellationToken cancellationToken)
        {
            _ = await PublishWithRevisionAsync(change, cancellationToken);
        }

        public async ValueTask<Guid?> PublishWithRevisionAsync(
            CanonicalLibraryExternalChange change,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AttemptedChangeIds.Add(change.ChangeId);
            if (applied.TryGetValue(change.ChangeId, out var existingRevision))
            {
                return existingRevision;
            }

            var revision = Guid.NewGuid();
            applied.Add(change.ChangeId, revision);
            if (AttemptedChangeIds.Count == 1)
            {
                throw new IOException("Synthetic crash after durable publication.");
            }

            return revision;
        }
    }
}
