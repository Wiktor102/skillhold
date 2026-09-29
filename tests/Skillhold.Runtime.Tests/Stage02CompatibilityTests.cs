using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Globalization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Skillhold.Contracts;
using Skillhold.Contracts.Transport;
using Skillhold.Server;
using Skillhold.Server.Auth;
using Skillhold.Server.Library;
using Skillhold.Server.Persistence;
using Skillhold.SyncCore;

namespace Skillhold.Runtime.Tests;

public sealed class Stage02CompatibilityTests
{
    private const string BootstrapSecret = "fixture-stage02-compatibility-bootstrap-secret";
    private const string OwnerPassword = "fixture-stage02-compatibility-password";
    private const string LegacyDeviceCredential = "fixture-stage02-device-credential";
    private const string LegacySessionSecret = "fixture-stage02-session-secret";
    private const string LegacyCsrfSecret = "fixture-stage02-csrf-secret";
    private static readonly DateTimeOffset LegacyNow = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task ConflictIdentityMigrationBackfillsLegacyResolutionEvents()
    {
        var root = CreateTemporaryRoot("conflict-change-migration");
        var databasePath = Path.Combine(root, "authority.sqlite3");
        var fixture = await CreateLegacyInstallationAsync(databasePath, Path.Combine(root, "library-store"));
        var resolutionOperationId = Guid.NewGuid();
        try
        {
            await using (var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False"))
            {
                await connection.OpenAsync();
                await ExecuteAsync(connection, """
                    UPDATE library_conflicts
                       SET status = 'resolved', resolution_operation_id = $operationId,
                           resolution_revision_id = $revisionId, resolved_at = $resolvedAt
                     WHERE conflict_id = $conflictId;
                    INSERT INTO library_change_log (
                        event_id, kind, skill_id, revision_id, operation_id, committed_at)
                    VALUES ($eventId, 'conflict-resolved', $skillId, $revisionId, $operationId, $resolvedAt);
                    """,
                    ("$operationId", resolutionOperationId.ToString("D")),
                    ("$revisionId", fixture.ActiveRevisionId.ToString("D")),
                    ("$resolvedAt", LegacyNow.AddHours(1).ToString("O")),
                    ("$conflictId", fixture.ConflictId.ToString("D")),
                    ("$eventId", Guid.NewGuid().ToString("D")),
                    ("$skillId", fixture.ActiveSkillId.ToString("D")));
            }

            var migrationDirectory = Path.Combine(root, "legacy-migrations");
            File.Copy(Path.Combine(FindRepositoryRoot(), "apps/server/Persistence/Migrations/004_ChangeConflictIdentity.sql"),
                Path.Combine(migrationDirectory, "004_ChangeConflictIdentity.sql"));
            var migrator = new DatabaseMigrator($"Data Source={databasePath};Pooling=False", migrationDirectory,
                TimeProvider.System, NullLogger<DatabaseMigrator>.Instance);
            await migrator.MigrateAsync();

            await using var migrated = new SqliteConnection($"Data Source={databasePath};Pooling=False");
            await migrated.OpenAsync();
            Assert.Equal(fixture.ConflictId.ToString("D"), (string)await ScalarAsync(migrated,
                "SELECT conflict_id FROM library_change_log WHERE operation_id = $operationId;",
                ("$operationId", resolutionOperationId.ToString("D"))));
        }
        finally
        {
            DeleteTemporaryRoot(root);
        }
    }

    [Fact]
    public async Task Stage02DatabaseAndStoreKeepAuthorityLibraryIdentityAndReplayAcrossRestart()
    {
        var root = CreateTemporaryRoot("stage02-database");
        var databasePath = Path.Combine(root, "authority.sqlite3");
        var storeRoot = Path.Combine(root, "library-store");
        var canonicalRoot = Path.Combine(root, "canonical");
        var fixture = await CreateLegacyInstallationAsync(databasePath, storeRoot);

        try
        {
            await using (var factory = new SkillholdWebApplicationFactory(
                             databasePath,
                             storeRoot,
                             canonicalRoot))
            {
                using var legacyCookieClient = factory.CreateClient(new WebApplicationFactoryClientOptions
                {
                    HandleCookies = false,
                });
                legacyCookieClient.DefaultRequestHeaders.Add(
                    "Cookie",
                    $"skillsync_session={fixture.LegacySessionToken}");
                using var legacySessionResponse = await legacyCookieClient.GetAsync("/api/auth/session");
                Assert.Equal(HttpStatusCode.OK, legacySessionResponse.StatusCode);
                var legacySession = await legacySessionResponse.Content.ReadFromJsonAsync<SessionResponse>();
                Assert.True(legacySession!.IsAuthenticated);

                using var deviceRequest = new HttpRequestMessage(HttpMethod.Get, "/api/devices/me");
                deviceRequest.Headers.Authorization = new("Bearer", LegacyDeviceCredential);
                deviceRequest.Headers.Add("X-Skillhold-Protocol", "1");
                using var deviceResponse = await legacyCookieClient.SendAsync(deviceRequest);
                Assert.Equal(HttpStatusCode.OK, deviceResponse.StatusCode);
                var device = await deviceResponse.Content.ReadFromJsonAsync<DeviceSummaryResponse>();
                Assert.Equal(fixture.DeviceId, device!.DeviceId);

                using var loginClient = factory.CreateClient(new WebApplicationFactoryClientOptions
                {
                    HandleCookies = false,
                });
                using var loginResponse = await loginClient.PostAsJsonAsync(
                    "/api/auth/login",
                    new LoginRequest(OwnerPassword));
                Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);
                var login = await loginResponse.Content.ReadFromJsonAsync<SessionResponse>();
                Assert.True(login!.IsAuthenticated);
                var loginCookies = string.Join(
                    "\n",
                    loginResponse.Headers.GetValues("Set-Cookie"));
                Assert.Contains("skillhold_session=", loginCookies, StringComparison.Ordinal);
                Assert.DoesNotContain("skillsync_session=", loginCookies, StringComparison.Ordinal);

                var ownerClient = factory.CreateClient();
                using var ownerLogin = await ownerClient.PostAsJsonAsync(
                    "/api/auth/login",
                    new LoginRequest(OwnerPassword));
                ownerLogin.EnsureSuccessStatusCode();
                var ownerSession = await ownerLogin.Content.ReadFromJsonAsync<SessionResponse>();
                Assert.True(ownerSession!.IsAuthenticated);

                var skills = await ownerClient.GetFromJsonAsync<LibraryListResponse>(
                    "/api/library/skills?includeDeleted=true");
                Assert.NotNull(skills);
                Assert.Contains(skills!.Skills, skill =>
                    skill.SkillId == fixture.ActiveSkillId &&
                    skill.RevisionId == fixture.ActiveRevisionId &&
                    !skill.IsDeleted);
                Assert.Contains(skills.Skills, skill =>
                    skill.SkillId == fixture.DeletedSkillId &&
                    skill.RevisionId == fixture.TombstoneRevisionId &&
                    skill.IsDeleted);

                var detail = await ownerClient.GetFromJsonAsync<LibrarySkillDetail>(
                    $"/api/library/skills/{fixture.ActiveSkillId:D}");
                Assert.Equal(fixture.ActiveRevisionId, detail!.Skill.RevisionId);
                Assert.Contains(detail.Files, file =>
                    file.RelativePath == "SKILL.md" && file.Sha256 == fixture.ActiveRevisionHash);
                var bytes = await ownerClient.GetByteArrayAsync(
                    $"/api/library/skills/{fixture.ActiveSkillId:D}/files/SKILL.md");
                Assert.Equal(fixture.ActiveRevisionBytes, bytes);

                var history = await ownerClient.GetFromJsonAsync<LibraryHistoryResponse>(
                    $"/api/library/skills/{fixture.ActiveSkillId:D}/history");
                Assert.NotNull(history);
                Assert.Contains(history!.Revisions, revision => revision.RevisionId == fixture.InitialRevisionId);
                Assert.Contains(history.Revisions, revision => revision.RevisionId == fixture.ActiveRevisionId);

                var conflicts = await ownerClient.GetFromJsonAsync<LibraryConflictListResponse>(
                    "/api/library/conflicts");
                var conflict = Assert.Single(conflicts!.Conflicts);
                Assert.Equal(fixture.ConflictId, conflict.ConflictId);
                Assert.Equal(fixture.ActiveSkillId, conflict.SkillId);
                Assert.Equal(fixture.ActiveRevisionId, conflict.CanonicalRevisionId);
                Assert.Equal(fixture.IncomingRevisionId, conflict.IncomingRevisionId);
                Assert.Equal(fixture.InitialRevisionId, conflict.ExpectedBaseRevisionId);

                var changes = await ownerClient.GetFromJsonAsync<LibraryChangeListResponse>(
                    "/api/library/changes?after=0&limit=20");
                Assert.NotNull(changes);
                Assert.Equal(fixture.ExpectedChangeCount, changes!.Changes.Count);
                Assert.Equal((long)fixture.ExpectedChangeCount, changes.NextCursor);
                Assert.Contains(changes.Changes, change => change.RevisionId == fixture.ActiveRevisionId);
                Assert.Contains(changes.Changes, change => change.RevisionId == fixture.TombstoneRevisionId);

                var replayRequest = new PublishSkillRevisionRequest(
                    fixture.PublishOperationId,
                    fixture.InitialRevisionId,
                    "Legacy shared skill",
                    [new LibraryFileInput(
                        "SKILL.md",
                        Convert.ToBase64String(fixture.ActiveRevisionBytes))],
                    "legacy-fixture");
                using var replay = new HttpRequestMessage(
                    HttpMethod.Post,
                    $"/api/library/skills/{fixture.ActiveSkillId:D}/revisions")
                {
                    Content = JsonContent.Create(replayRequest),
                };
                replay.Headers.Add("X-CSRF-Token", ownerSession.CsrfToken);
                using var replayResponse = await ownerClient.SendAsync(replay);
                Assert.Equal(HttpStatusCode.OK, replayResponse.StatusCode);
                var replayed = await replayResponse.Content.ReadFromJsonAsync<LibraryMutationResponse>();
                Assert.Equal(
                    new LibraryMutationResponse(
                        fixture.PublishOperationId,
                        fixture.ActiveSkillId,
                        fixture.ActiveRevisionId,
                        "published"),
                    replayed);

                using var logout = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
                logout.Headers.Add("Cookie", loginCookies.Split('\n')[0].Split(';')[0]);
                logout.Headers.Add("X-CSRF-Token", login.CsrfToken);
                using var logoutResponse = await loginClient.SendAsync(logout);
                Assert.Equal(HttpStatusCode.NoContent, logoutResponse.StatusCode);
                var logoutCookies = string.Join(
                    "\n",
                    logoutResponse.Headers.GetValues("Set-Cookie"));
                Assert.Contains("skillhold_session=", logoutCookies, StringComparison.Ordinal);
                Assert.Contains("skillsync_session=", logoutCookies, StringComparison.Ordinal);
            }

            await AssertLegacyDatabaseKeysAsync(databasePath, fixture);

            await using (var restarted = new SkillholdWebApplicationFactory(
                             databasePath,
                             storeRoot,
                             canonicalRoot))
            {
                using var client = restarted.CreateClient();
                using var login = await client.PostAsJsonAsync(
                    "/api/auth/login",
                    new LoginRequest(OwnerPassword));
                login.EnsureSuccessStatusCode();
                var persisted = await client.GetFromJsonAsync<LibrarySkillDetail>(
                    $"/api/library/skills/{fixture.ActiveSkillId:D}");
                Assert.Equal(fixture.ActiveRevisionId, persisted!.Skill.RevisionId);
                Assert.Equal(
                    fixture.ActiveRevisionBytes,
                    await client.GetByteArrayAsync(
                        $"/api/library/skills/{fixture.ActiveSkillId:D}/files/SKILL.md"));
            }

            await AssertLegacyManifestAndBytesRemainAsync(storeRoot, fixture);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            DeleteTemporaryRoot(root);
        }
    }

    [Fact]
    public async Task LegacyStagedPublicationResumesAndNewWritesUseSkillholdMarkers()
    {
        var root = CreateTemporaryRoot("stage02-store");
        try
        {
            var stagedOperation = new OperationId(Guid.Parse("11111111-1111-1111-1111-111111111111"));
            var stagedSkill = new SkillId(Guid.Parse("22222222-2222-2222-2222-222222222222"));
            var stagedRevision = new RevisionId(Guid.Parse("33333333-3333-3333-3333-333333333333"));
            var stagedBytes = Encoding.UTF8.GetBytes("legacy staged bytes\n");
            var stagedRequest = new RevisionFileStoreRequest(
                stagedSkill,
                stagedRevision,
                stagedOperation,
                "Legacy staged skill",
                SkillScope.Shared,
                [new RevisionFileContent("SKILL.md", stagedBytes)]);

            await Assert.ThrowsAsync<RevisionStoreCrashException>(async () =>
            {
                await using var crashing = new RevisionFileStore(
                    root,
                    crashInjector: new RevisionStoreCrashInjector(
                        RevisionStoreCrashPoint.AfterStagePrepared));
                await crashing.StageAsync(stagedRequest);
            });

            var stagedCurrentManifest = Directory
                .EnumerateFiles(root, ".skillhold-manifest.json", SearchOption.AllDirectories)
                .Single();
            var stagedLegacyManifest = Path.Combine(
                Path.GetDirectoryName(stagedCurrentManifest)!,
                ".skillsync-manifest.json");
            File.Move(stagedCurrentManifest, stagedLegacyManifest);
            await File.WriteAllTextAsync(
                Path.Combine(root, "journal", ".skillsync-tmp-interrupted.json"),
                "not a journal");

            await using (var restarted = new RevisionFileStore(root))
            {
                var recovery = await restarted.RecoverAsync();
                Assert.Contains(
                    recovery.Operations,
                    operation => operation.OperationId == stagedOperation &&
                        operation.State == RevisionStoreOperationState.Staged);
                var published = await restarted.PublishAsync(stagedOperation);
                Assert.Equal(RevisionStoreOperationState.Published, published.State);
                Assert.Equal(stagedBytes, await restarted.ReadFileAsync(stagedSkill, stagedRevision, "SKILL.md"));
            }

            var publishedDirectory = Path.Combine(
                root,
                "revisions",
                stagedSkill.ToString(),
                stagedRevision.ToString());
            Assert.True(File.Exists(Path.Combine(publishedDirectory, ".skillsync-manifest.json")));
            Assert.False(File.Exists(Path.Combine(publishedDirectory, ".skillhold-manifest.json")));
            Assert.Equal(
                stagedBytes,
                await File.ReadAllBytesAsync(Path.Combine(publishedDirectory, "SKILL.md")));

            var newOperation = new OperationId(Guid.Parse("44444444-4444-4444-4444-444444444444"));
            var newSkill = new SkillId(Guid.Parse("55555555-5555-5555-5555-555555555555"));
            var newRevision = new RevisionId(Guid.Parse("66666666-6666-6666-6666-666666666666"));
            await using (var writer = new RevisionFileStore(root))
            {
                await writer.StageAsync(new RevisionFileStoreRequest(
                    newSkill,
                    newRevision,
                    newOperation,
                    "New marker skill",
                    SkillScope.Shared,
                    [new RevisionFileContent("SKILL.md", Encoding.UTF8.GetBytes("new bytes\n"))]));
            }

            var currentManifests = Directory
                .EnumerateFiles(root, ".skillhold-manifest.json", SearchOption.AllDirectories)
                .ToArray();
            Assert.Contains(currentManifests, path =>
                path.Contains(newOperation.ToString(), StringComparison.Ordinal));
            Assert.DoesNotContain(
                Directory.EnumerateFiles(root, ".skillsync-manifest.json", SearchOption.AllDirectories),
                path => path.Contains(newOperation.ToString(), StringComparison.Ordinal));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            DeleteTemporaryRoot(root);
        }
    }

    private static async Task<LegacyFixture> CreateLegacyInstallationAsync(
        string databasePath,
        string storeRoot)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
        var migrationDirectory = Path.Combine(Path.GetDirectoryName(databasePath)!, "legacy-migrations");
        Directory.CreateDirectory(migrationDirectory);
        var repositoryRoot = FindRepositoryRoot();
        foreach (var migration in new[] { "001_InitialAuthority.sql", "002_LibraryRevisions.sql" })
        {
            File.Copy(
                Path.Combine(repositoryRoot, "apps/server/Persistence/Migrations", migration),
                Path.Combine(migrationDirectory, migration));
        }

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString();
        var migrator = new DatabaseMigrator(
            connectionString,
            migrationDirectory,
            TimeProvider.System,
            NullLogger<DatabaseMigrator>.Instance);
        await migrator.MigrateAsync();

        var createOperationId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var publishOperationId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        var incomingOperationId = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
        var deleteOperationId = Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddddd");
        var activeSkillId = DeterministicGuid(createOperationId, "skill");
        var initialRevisionId = DeterministicGuid(createOperationId, "revision");
        var activeRevisionId = DeterministicGuid(publishOperationId, "revision");
        var incomingRevisionId = DeterministicGuid(incomingOperationId, "revision");
        var deletedSkillId = Guid.Parse("eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee");
        var tombstoneRevisionId = DeterministicGuid(deleteOperationId, "revision");
        var conflictId = Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff");
        var deviceId = Guid.Parse("12121212-1212-1212-1212-121212121212");
        var credentialId = Guid.Parse("13131313-1313-1313-1313-131313131313");
        var sessionId = Guid.Parse("14141414-1414-1414-1414-141414141414");

        var initialBytes = Encoding.UTF8.GetBytes("legacy initial bytes\n");
        var activeBytes = Encoding.UTF8.GetBytes("legacy active bytes\n");
        var incomingBytes = Encoding.UTF8.GetBytes("legacy incoming bytes\n");
        var initialSnapshot = PortableSkillSnapshot.Create(
            new SkillId(activeSkillId),
            new RevisionId(initialRevisionId),
            "Legacy shared skill",
            [new PortableSkillFile("SKILL.md", initialBytes)]);
        var activeSnapshot = PortableSkillSnapshot.Create(
            new SkillId(activeSkillId),
            new RevisionId(activeRevisionId),
            "Legacy shared skill",
            [new PortableSkillFile("SKILL.md", activeBytes)]);
        var incomingSnapshot = PortableSkillSnapshot.Create(
            new SkillId(activeSkillId),
            new RevisionId(incomingRevisionId),
            "Legacy incoming skill",
            [new PortableSkillFile("SKILL.md", incomingBytes)]);
        var tombstoneManifest = PortableManifestSerializer.Serialize(new SkillManifest(
            new SkillId(deletedSkillId),
            new RevisionId(tombstoneRevisionId),
            "Legacy deleted skill",
            SkillScope.Shared,
            [],
            new RevisionId(tombstoneRevisionId)));

        await using (var store = new RevisionFileStore(storeRoot))
        {
            await PublishSnapshotAsync(store, initialSnapshot, createOperationId);
            await PublishSnapshotAsync(store, activeSnapshot, publishOperationId);
            await PublishSnapshotAsync(store, incomingSnapshot, incomingOperationId);
        }

        foreach (var currentManifest in Directory.EnumerateFiles(
                     storeRoot,
                     ".skillhold-manifest.json",
                     SearchOption.AllDirectories))
        {
            File.Move(
                currentManifest,
                Path.Combine(Path.GetDirectoryName(currentManifest)!, ".skillsync-manifest.json"));
        }

        var passwordHash = new Pbkdf2PasswordHasher(new AuthOptions()).HashPassword(OwnerPassword);
        var sessionToken = CreateOpaqueToken(sessionId, LegacySessionSecret);
        var csrfToken = CreateOpaqueToken(Guid.Parse("15151515-1515-1515-1515-151515151515"), LegacyCsrfSecret);
        var now = LegacyNow.ToString("O");
        var later = LegacyNow.AddYears(20).ToString("O");

        await using (var connection = new SqliteConnection(connectionString))
        {
            await connection.OpenAsync();
            await ExecuteAsync(connection, """
                INSERT INTO owner_account (singleton_id, password_hash, created_at, password_changed_at)
                VALUES (1, $passwordHash, $createdAt, $createdAt);
                INSERT INTO browser_sessions (
                    session_id, token_hash, csrf_hash, created_at, expires_at, revoked_at, last_seen_at)
                VALUES ( $sessionId, $tokenHash, $csrfHash, $createdAt, $expiresAt, NULL, $createdAt);
                INSERT INTO devices (
                    device_id, device_name, platform, agent_version, negotiated_protocol,
                    capabilities_json, status, created_at, last_seen_at, revoked_at)
                VALUES ($deviceId, 'Legacy Linux', 'linux-x64', '0.2.0-stage02', 1,
                    '["library-cursor"]', 'offline', $createdAt, $createdAt, NULL);
                INSERT INTO device_credentials (
                    credential_id, device_id, secret_hash, created_at, expires_at,
                    last_used_at, revoked_at, replaced_by_id)
                VALUES ($credentialId, $deviceId, $credentialHash, $createdAt, $expiresAt,
                    NULL, NULL, NULL);
                """,
                ("$passwordHash", passwordHash),
                ("$sessionId", sessionId.ToString("D")),
                ("$tokenHash", SHA256.HashData(Encoding.UTF8.GetBytes(sessionToken))),
                ("$csrfHash", SHA256.HashData(Encoding.UTF8.GetBytes(csrfToken))),
                ("$deviceId", deviceId.ToString("D")),
                ("$credentialId", credentialId.ToString("D")),
                ("$credentialHash", SHA256.HashData(Encoding.UTF8.GetBytes(LegacyDeviceCredential))),
                ("$createdAt", now),
                ("$expiresAt", later));

            await ExecuteAsync(connection, """
                INSERT INTO skills (
                    skill_id, name, canonical_revision_id, is_deleted, validation_status,
                    validation_detail, canonical_path, created_at, updated_at)
                VALUES ($activeSkillId, 'Legacy shared skill', $activeRevisionId, 0, 'valid',
                    NULL, NULL, $createdAt, $updatedAt);
                INSERT INTO skills (
                    skill_id, name, canonical_revision_id, is_deleted, validation_status,
                    validation_detail, canonical_path, created_at, updated_at)
                VALUES ($deletedSkillId, 'Legacy deleted skill', $tombstoneRevisionId, 1, 'valid',
                    NULL, NULL, $createdAt, $updatedAt);
                INSERT INTO skill_revisions (
                    revision_id, skill_id, parent_revision_id, operation_id, name, manifest_json,
                    storage_key, is_tombstone, description, provenance, source, created_at)
                VALUES ($initialRevisionId, $activeSkillId, NULL, $createOperationId,
                    'Legacy shared skill', $initialManifest, $initialRevisionId, 0,
                    'Legacy description', 'legacy-fixture', 'owner', $createdAt);
                INSERT INTO skill_revisions (
                    revision_id, skill_id, parent_revision_id, operation_id, name, manifest_json,
                    storage_key, is_tombstone, description, provenance, source, created_at)
                VALUES ($activeRevisionId, $activeSkillId, $initialRevisionId, $publishOperationId,
                    'Legacy shared skill', $activeManifest, $activeRevisionId, 0,
                    'Legacy description', 'legacy-fixture', 'owner', $updatedAt);
                INSERT INTO skill_revisions (
                    revision_id, skill_id, parent_revision_id, operation_id, name, manifest_json,
                    storage_key, is_tombstone, description, provenance, source, created_at)
                VALUES ($incomingRevisionId, $activeSkillId, $initialRevisionId, $incomingOperationId,
                    'Legacy incoming skill', $incomingManifest, $incomingRevisionId, 0,
                    NULL, 'legacy-fixture', 'external-directory', $updatedAt);
                INSERT INTO skill_revisions (
                    revision_id, skill_id, parent_revision_id, operation_id, name, manifest_json,
                    storage_key, is_tombstone, description, provenance, source, created_at)
                VALUES ($tombstoneRevisionId, $deletedSkillId, NULL, $deleteOperationId,
                    'Legacy deleted skill', $tombstoneManifest, NULL, 1,
                    NULL, NULL, 'owner', $updatedAt);
                """,
                ("$activeSkillId", activeSkillId.ToString("D")),
                ("$activeRevisionId", activeRevisionId.ToString("D")),
                ("$deletedSkillId", deletedSkillId.ToString("D")),
                ("$tombstoneRevisionId", tombstoneRevisionId.ToString("D")),
                ("$initialRevisionId", initialRevisionId.ToString("D")),
                ("$incomingRevisionId", incomingRevisionId.ToString("D")),
                ("$initialManifest", initialSnapshot.ManifestJson),
                ("$activeManifest", activeSnapshot.ManifestJson),
                ("$incomingManifest", incomingSnapshot.ManifestJson),
                ("$tombstoneManifest", tombstoneManifest),
                ("$createOperationId", createOperationId.ToString("D")),
                ("$publishOperationId", publishOperationId.ToString("D")),
                ("$incomingOperationId", incomingOperationId.ToString("D")),
                ("$deleteOperationId", deleteOperationId.ToString("D")),
                ("$createdAt", now),
                ("$updatedAt", LegacyNow.AddMinutes(1).ToString("O")));

            var createRequest = new CreateSkillRequest(
                createOperationId,
                "Legacy shared skill",
                [new LibraryFileInput("SKILL.md", Convert.ToBase64String(initialBytes))],
                "legacy-fixture");
            var publishRequest = new PublishSkillRevisionRequest(
                publishOperationId,
                initialRevisionId,
                "Legacy shared skill",
                [new LibraryFileInput("SKILL.md", Convert.ToBase64String(activeBytes))],
                "legacy-fixture");
            var incomingRequest = new PublishSkillRevisionRequest(
                incomingOperationId,
                initialRevisionId,
                "Legacy incoming skill",
                [new LibraryFileInput("SKILL.md", Convert.ToBase64String(incomingBytes))],
                "legacy-fixture");
            var deleteRequest = new DeleteSkillRequest(deleteOperationId, tombstoneRevisionId);
            await ExecuteAsync(connection, """
                INSERT INTO library_operations (
                    operation_id, request_hash, kind, skill_id, outcome,
                    revision_id, conflict_id, result_json, created_at)
                VALUES ($operationId, $requestHash, $kind, $skillId, $outcome,
                    $revisionId, $conflictId, $resultJson, $createdAt);
                """,
                OperationParameters(
                    createOperationId,
                    ComputeRequestHash("create", createRequest),
                    "create",
                    activeSkillId,
                    "published",
                    initialRevisionId,
                    null,
                    new LibraryMutationResponse(
                        createOperationId,
                        activeSkillId,
                        initialRevisionId,
                        "published"),
                    now));
            await ExecuteAsync(connection, """
                INSERT INTO library_operations (
                    operation_id, request_hash, kind, skill_id, outcome,
                    revision_id, conflict_id, result_json, created_at)
                VALUES ($operationId, $requestHash, $kind, $skillId, $outcome,
                    $revisionId, $conflictId, $resultJson, $createdAt);
                """,
                OperationParameters(
                    publishOperationId,
                    ComputeRequestHash("publish", new { skillId = activeSkillId, request = publishRequest }),
                    "publish",
                    activeSkillId,
                    "published",
                    activeRevisionId,
                    null,
                    new LibraryMutationResponse(
                        publishOperationId,
                        activeSkillId,
                        activeRevisionId,
                        "published"),
                    LegacyNow.AddMinutes(1).ToString("O")));
            await ExecuteAsync(connection, """
                INSERT INTO library_operations (
                    operation_id, request_hash, kind, skill_id, outcome,
                    revision_id, conflict_id, result_json, created_at)
                VALUES ($operationId, $requestHash, $kind, $skillId, $outcome,
                    $revisionId, $conflictId, $resultJson, $createdAt);
                """,
                OperationParameters(
                    incomingOperationId,
                    ComputeRequestHash("publish", new { skillId = activeSkillId, request = incomingRequest }),
                    "publish",
                    activeSkillId,
                    "conflict",
                    incomingRevisionId,
                    conflictId,
                    new LibraryMutationResponse(
                        incomingOperationId,
                        activeSkillId,
                        incomingRevisionId,
                        "conflict",
                        conflictId),
                    LegacyNow.AddMinutes(2).ToString("O")));
            await ExecuteAsync(connection, """
                INSERT INTO library_operations (
                    operation_id, request_hash, kind, skill_id, outcome,
                    revision_id, conflict_id, result_json, created_at)
                VALUES ($operationId, $requestHash, $kind, $skillId, $outcome,
                    $revisionId, NULL, $resultJson, $createdAt);
                """,
                OperationParameters(
                    deleteOperationId,
                    ComputeRequestHash("delete", deleteRequest),
                    "delete",
                    deletedSkillId,
                    "published",
                    tombstoneRevisionId,
                    null,
                    new LibraryMutationResponse(
                        deleteOperationId,
                        deletedSkillId,
                        tombstoneRevisionId,
                        "published"),
                    LegacyNow.AddMinutes(3).ToString("O")));

            await ExecuteAsync(connection, """
                INSERT INTO library_conflicts (
                    conflict_id, skill_id, canonical_revision_id, incoming_revision_id,
                    expected_base_revision_id, status, resolution_operation_id,
                    resolution_revision_id, created_at, resolved_at)
                VALUES ($conflictId, $skillId, $canonicalRevisionId, $incomingRevisionId,
                    $expectedBaseRevisionId, 'open', NULL, NULL, $createdAt, NULL);
                INSERT INTO library_journal (
                    operation_id, skill_id, revision_id, storage_key, manifest_json, state, updated_at)
                VALUES ($createOperationId, $skillId, $initialRevisionId, $initialRevisionId,
                    $initialManifest, 'acknowledged', $createdAt);
                INSERT INTO library_journal (
                    operation_id, skill_id, revision_id, storage_key, manifest_json, state, updated_at)
                VALUES ($publishOperationId, $skillId, $activeRevisionId, $activeRevisionId,
                    $activeManifest, 'acknowledged', $updatedAt);
                INSERT INTO library_journal (
                    operation_id, skill_id, revision_id, storage_key, manifest_json, state, updated_at)
                VALUES ($incomingOperationId, $skillId, $incomingRevisionId, $incomingRevisionId,
                    $incomingManifest, 'acknowledged', $updatedAt);
                INSERT INTO canonical_identities (
                    skill_id, directory_name, last_manifest_hash, last_seen_at)
                VALUES ($skillId, $directoryName, $manifestHash, $updatedAt);
                """,
                ("$conflictId", conflictId.ToString("D")),
                ("$skillId", activeSkillId.ToString("D")),
                ("$canonicalRevisionId", activeRevisionId.ToString("D")),
                ("$incomingRevisionId", incomingRevisionId.ToString("D")),
                ("$expectedBaseRevisionId", initialRevisionId.ToString("D")),
                ("$createOperationId", createOperationId.ToString("D")),
                ("$publishOperationId", publishOperationId.ToString("D")),
                ("$incomingOperationId", incomingOperationId.ToString("D")),
                ("$initialRevisionId", initialRevisionId.ToString("D")),
                ("$activeRevisionId", activeRevisionId.ToString("D")),
                ("$initialManifest", initialSnapshot.ManifestJson),
                ("$activeManifest", activeSnapshot.ManifestJson),
                ("$incomingManifest", incomingSnapshot.ManifestJson),
                ("$directoryName", $"legacy-shared-{activeSkillId:N}"),
                ("$manifestHash", activeSnapshot.ManifestSha256),
                ("$createdAt", now),
                ("$updatedAt", LegacyNow.AddMinutes(1).ToString("O")));
            await ExecuteAsync(connection, """
                INSERT INTO library_change_log (
                    event_id, kind, skill_id, revision_id, operation_id, committed_at)
                VALUES ($event1, 'revision-published', $skillId, $initialRevisionId,
                    $createOperationId, $createdAt);
                INSERT INTO library_change_log (
                    event_id, kind, skill_id, revision_id, operation_id, committed_at)
                VALUES ($event2, 'revision-published', $skillId, $activeRevisionId,
                    $publishOperationId, $updatedAt);
                INSERT INTO library_change_log (
                    event_id, kind, skill_id, revision_id, operation_id, committed_at)
                VALUES ($event3, 'conflict-detected', $skillId, $incomingRevisionId,
                    $incomingOperationId, $updatedAt);
                INSERT INTO library_change_log (
                    event_id, kind, skill_id, revision_id, operation_id, committed_at)
                VALUES ($event4, 'skill-deleted', $deletedSkillId, $tombstoneRevisionId,
                    $deleteOperationId, $updatedAt);
                """,
                ("$event1", Guid.Parse("16161616-1616-1616-1616-161616161616").ToString("D")),
                ("$event2", Guid.Parse("17171717-1717-1717-1717-171717171717").ToString("D")),
                ("$event3", Guid.Parse("18181818-1818-1818-1818-181818181818").ToString("D")),
                ("$event4", Guid.Parse("19191919-1919-1919-1919-191919191919").ToString("D")),
                ("$skillId", activeSkillId.ToString("D")),
                ("$deletedSkillId", deletedSkillId.ToString("D")),
                ("$initialRevisionId", initialRevisionId.ToString("D")),
                ("$activeRevisionId", activeRevisionId.ToString("D")),
                ("$incomingRevisionId", incomingRevisionId.ToString("D")),
                ("$tombstoneRevisionId", tombstoneRevisionId.ToString("D")),
                ("$createOperationId", createOperationId.ToString("D")),
                ("$publishOperationId", publishOperationId.ToString("D")),
                ("$incomingOperationId", incomingOperationId.ToString("D")),
                ("$deleteOperationId", deleteOperationId.ToString("D")),
                ("$createdAt", now),
                ("$updatedAt", LegacyNow.AddMinutes(1).ToString("O")));
        }

        return new LegacyFixture(
            activeSkillId,
            initialRevisionId,
            activeRevisionId,
            incomingRevisionId,
            deletedSkillId,
            tombstoneRevisionId,
            conflictId,
            deviceId,
            credentialId,
            sessionId,
            sessionToken,
            activeBytes,
            activeSnapshot.GetFile("SKILL.md").Sha256,
            4,
            passwordHash,
            SHA256.HashData(Encoding.UTF8.GetBytes(sessionToken)),
            SHA256.HashData(Encoding.UTF8.GetBytes(LegacyDeviceCredential)));
    }

    private static async Task PublishSnapshotAsync(
        RevisionFileStore store,
        PortableSkillSnapshot snapshot,
        Guid operationId)
    {
        await store.StageAsync(new RevisionFileStoreRequest(
            snapshot.SkillId,
            snapshot.RevisionId,
            new OperationId(operationId),
            snapshot.Name,
            snapshot.Scope,
            snapshot.Files.Select(file => new RevisionFileContent(
                file.RelativePath,
                file.Content,
                file.IsExecutable,
                file.Sha256)).ToArray()));
        await store.PublishAsync(new OperationId(operationId));
        await store.MarkDatabaseReadyAsync(new OperationId(operationId));
        await store.AcknowledgeAsync(new OperationId(operationId));
    }

    private static async Task AssertLegacyDatabaseKeysAsync(
        string databasePath,
        LegacyFixture fixture)
    {
        await using var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False");
        await connection.OpenAsync();
        Assert.Equal(
            fixture.PasswordHash,
            (string)await ScalarAsync(connection, "SELECT password_hash FROM owner_account WHERE singleton_id = 1;"));
        Assert.Equal(
            fixture.SessionTokenHash,
            (byte[])await ScalarAsync(
                connection,
                "SELECT token_hash FROM browser_sessions WHERE session_id = $id;",
                ("$id", fixture.SessionId.ToString("D"))));
        Assert.Equal(
            fixture.CredentialHash,
            (byte[])await ScalarAsync(
                connection,
                "SELECT secret_hash FROM device_credentials WHERE credential_id = $id;",
                ("$id", fixture.CredentialId.ToString("D"))));
        Assert.Equal(
            fixture.SessionId.ToString("D"),
            (string)await ScalarAsync(
                connection,
                "SELECT session_id FROM browser_sessions WHERE session_id = $id;",
                ("$id", fixture.SessionId.ToString("D"))));
        Assert.Equal(
            fixture.CredentialId.ToString("D"),
            (string)await ScalarAsync(
                connection,
                "SELECT credential_id FROM device_credentials WHERE credential_id = $id;",
                ("$id", fixture.CredentialId.ToString("D"))));
        Assert.Equal(
            fixture.ActiveSkillId.ToString("D"),
            (string)await ScalarAsync(
                connection,
                "SELECT skill_id FROM skills WHERE skill_id = $id;",
                ("$id", fixture.ActiveSkillId.ToString("D"))));
        Assert.Equal(
            fixture.ActiveRevisionId.ToString("D"),
            (string)await ScalarAsync(
                connection,
                "SELECT revision_id FROM skill_revisions WHERE revision_id = $id;",
                ("$id", fixture.ActiveRevisionId.ToString("D"))));
        Assert.Equal(
            fixture.ConflictId.ToString("D"),
            (string)await ScalarAsync(
                connection,
                "SELECT conflict_id FROM library_conflicts WHERE conflict_id = $id;",
                ("$id", fixture.ConflictId.ToString("D"))));
        Assert.Equal(
            fixture.ExpectedChangeCount,
            Convert.ToInt32(
                await ScalarAsync(connection, "SELECT COUNT(*) FROM library_change_log;"),
                CultureInfo.InvariantCulture));
    }

    private static async Task AssertLegacyManifestAndBytesRemainAsync(
        string storeRoot,
        LegacyFixture fixture)
    {
        var revisionPath = Path.Combine(
            storeRoot,
            "revisions",
            fixture.ActiveSkillId.ToString("D"),
            fixture.ActiveRevisionId.ToString("D"));
        Assert.True(File.Exists(Path.Combine(revisionPath, ".skillsync-manifest.json")));
        Assert.False(File.Exists(Path.Combine(revisionPath, ".skillhold-manifest.json")));
        Assert.Equal(fixture.ActiveRevisionBytes, await File.ReadAllBytesAsync(Path.Combine(revisionPath, "SKILL.md")));
    }

    private static async Task ExecuteAsync(
        SqliteConnection connection,
        string sql,
        params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync();
    }

    private static (string Name, object? Value)[] OperationParameters(
        Guid operationId,
        string requestHash,
        string kind,
        Guid skillId,
        string outcome,
        Guid revisionId,
        Guid? conflictId,
        LibraryMutationResponse result,
        string createdAt) =>
    [
        ("$operationId", operationId.ToString("D")),
        ("$requestHash", requestHash),
        ("$kind", kind),
        ("$skillId", skillId.ToString("D")),
        ("$outcome", outcome),
        ("$revisionId", revisionId.ToString("D")),
        ("$conflictId", conflictId?.ToString("D")),
        ("$resultJson", JsonSerializer.Serialize(result, JsonOptions)),
        ("$createdAt", createdAt),
    ];

    private static string ComputeRequestHash<T>(string kind, T request)
    {
        var json = JsonSerializer.Serialize(new { kind, request }, JsonOptions);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
    }

    private static async Task<object> ScalarAsync(
        SqliteConnection connection,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (await command.ExecuteScalarAsync())!;
    }

    private static string CreateOpaqueToken(Guid identifier, string secret)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(secret));
        return $"{identifier:N}.{Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_')}";
    }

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

    private static string CreateTemporaryRoot(string suffix)
    {
        var root = Path.Combine(Path.GetTempPath(), $"skillhold-{suffix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        return root;
    }

    private static void DeleteTemporaryRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Skillhold.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
    }

    private sealed class SkillholdWebApplicationFactory : WebApplicationFactory<Program>
    {
        private readonly Dictionary<string, string?> previousEnvironment = [];

        public SkillholdWebApplicationFactory(
            string databasePath,
            string storeRoot,
            string canonicalRoot)
        {
            var values = new Dictionary<string, string?>
            {
                ["Authority:DatabasePath"] = databasePath,
                ["Authority:BootstrapSecret"] = BootstrapSecret,
                ["Authority:AllowInsecureCookies"] = "true",
                ["Library:StoreRoot"] = storeRoot,
                ["Library:CanonicalRoot"] = canonicalRoot,
                ["Library:ReconcileSeconds"] = "3600",
            };
            foreach (var (key, value) in values)
            {
                var environmentKey = key.Replace(":", "__", StringComparison.Ordinal);
                previousEnvironment[environmentKey] = Environment.GetEnvironmentVariable(environmentKey);
                Environment.SetEnvironmentVariable(environmentKey, value);
            }
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.UseEnvironment("Development");

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            foreach (var (key, value) in previousEnvironment)
            {
                Environment.SetEnvironmentVariable(key, value);
            }
        }
    }

    private sealed record LegacyFixture(
        Guid ActiveSkillId,
        Guid InitialRevisionId,
        Guid ActiveRevisionId,
        Guid IncomingRevisionId,
        Guid DeletedSkillId,
        Guid TombstoneRevisionId,
        Guid ConflictId,
        Guid DeviceId,
        Guid CredentialId,
        Guid SessionId,
        string LegacySessionToken,
        byte[] ActiveRevisionBytes,
        string ActiveRevisionHash,
        int ExpectedChangeCount,
        string PasswordHash,
        byte[] SessionTokenHash,
        byte[] CredentialHash)
    {
        public Guid PublishOperationId { get; } = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    }
}
