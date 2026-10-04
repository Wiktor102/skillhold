using System.Net;
using System.Net.Http.Json;
using Skillhold.Agent;
using Skillhold.AgentAdapters;
using Skillhold.Contracts;
using Skillhold.Contracts.Transport;
using Skillhold.SyncCore;

namespace Skillhold.Runtime.Tests;

public sealed class DeploymentCoordinatorTests
{
    [Fact]
    public async Task CopiedSharedEditPublishesAndUpdatesObservedRevision()
    {
        await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
        var enrolled = await fixture.EnrollAsync("Copy fixture device");
        var (paths, options, home) = IsolatedAgent(fixture.Root);
        var created = await fixture.SendOwnerMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
            "/api/library/skills",
            new(Guid.NewGuid(), "Shared fixture", [new("SKILL.md", Convert.ToBase64String("base"u8.ToArray()))], null));
        using var api = fixture.CreateApi(enrolled.Credential);
        await using var sync = new BackgroundServiceReconciler(paths, api);
        _ = await sync.ReconcileAsync(CancellationToken.None);
        var coordinator = new DeploymentCoordinator(paths, api, sync, options);
        await coordinator.CaptureAsync(CancellationToken.None);
        await coordinator.ReconcileAsync(CancellationToken.None);
        var desired = await fixture.SendOwnerMutationAsync<SetDeploymentRequest, DeploymentSelection>(
            $"/api/devices/{enrolled.DeviceId:D}/deployment/targets/codex/skills/{created.SkillId:D}",
            new(Guid.NewGuid(), null, "shared", true, "copy"));
        await coordinator.ReconcileAsync(CancellationToken.None);
        var copyPath = Path.Combine(home, ".agents", "skills", $"skillhold-{created.SkillId:N}");
        Assert.Equal("base", await File.ReadAllTextAsync(Path.Combine(copyPath, "SKILL.md")));

        await File.WriteAllTextAsync(Path.Combine(copyPath, "SKILL.md"), "external copy edit");
        await coordinator.CaptureAsync(CancellationToken.None);
        var pending = Assert.Single(await sync.ListPendingAsync(CancellationToken.None));
        Assert.Equal(LocalOperationKind.DeploymentPublish, pending.Kind);
        Assert.Equal(created.RevisionId, pending.ExpectedBaseRevisionId?.Value);
        _ = await sync.ReconcileAsync(CancellationToken.None);
        await coordinator.ReconcileAsync(CancellationToken.None);

        var library = (await fixture.Client.GetFromJsonAsync<LibrarySkillDetail>(
            $"/api/library/skills/{created.SkillId:D}"))!.Skill;
        Assert.NotEqual(created.RevisionId, library.RevisionId);
        var snapshot = await api.DownloadSnapshotAsync(created.SkillId, library.RevisionId, CancellationToken.None);
        Assert.Equal("external copy edit", System.Text.Encoding.UTF8.GetString(
            Convert.FromBase64String(Assert.Single(snapshot.Files).ContentBase64)));
        var state = await api.GetDeploymentsAsync(CancellationToken.None);
        var applied = Assert.Single(state.Observed, item => item.SkillId == created.SkillId && item.TargetId == "codex");
        Assert.Equal(desired.OperationId, applied.OperationId);
        Assert.Equal("applied", applied.Status);
        Assert.Equal(library.RevisionId, applied.AppliedRevisionId);
        var notices = await sync.NotificationJournal.GetDeliveryAsync(enrolled.DeviceId);
        Assert.DoesNotContain(notices.Items, item => item.Kind == Skillhold.Notifications.NotificationKind.Failure);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishedCopyCanReceiveLaterRevisionOnlyWithoutFurtherEdits(bool editedAgain)
    {
        await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
        var enrolled = await fixture.EnrollAsync("Published copy device");
        var (paths, options, home) = IsolatedAgent(fixture.Root);
        var created = await fixture.SendOwnerMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
            "/api/library/skills",
            new(Guid.NewGuid(), "Published copy fixture", [new("SKILL.md", Convert.ToBase64String("base"u8.ToArray()))], null));
        using var api = fixture.CreateApi(enrolled.Credential);
        await using var sync = new BackgroundServiceReconciler(paths, api);
        _ = await sync.ReconcileAsync(CancellationToken.None);
        var coordinator = new DeploymentCoordinator(paths, api, sync, options);
        await coordinator.CaptureAsync(CancellationToken.None);
        await coordinator.ReconcileAsync(CancellationToken.None);
        _ = await fixture.SendOwnerMutationAsync<SetDeploymentRequest, DeploymentSelection>(
            $"/api/devices/{enrolled.DeviceId:D}/deployment/targets/codex/skills/{created.SkillId:D}",
            new(Guid.NewGuid(), null, "shared", true, "copy"));
        await coordinator.ReconcileAsync(CancellationToken.None);
        var copiedFile = Path.Combine(home, ".agents", "skills", $"skillhold-{created.SkillId:N}", "SKILL.md");
        await File.WriteAllTextAsync(copiedFile, "published copy edit");
        await coordinator.CaptureAsync(CancellationToken.None);
        var pending = Assert.Single(await sync.ListPendingAsync(CancellationToken.None));

        // Accept the outbox operation before its response is durably recorded locally.
        // Its retry must recover publication while pulling both intervening revisions.
        var published = await api.PublishAsync(created.SkillId, new PublishSkillRevisionRequest(
            pending.OperationId.Value, created.RevisionId!.Value, pending.Snapshot.Name,
            pending.Snapshot.Files.Select(f => new LibraryFileInput(f.RelativePath,
                Convert.ToBase64String(f.Content.Span), f.IsExecutable)).ToArray(), "background-service"), CancellationToken.None);
        var newer = await fixture.SendOwnerMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
            $"/api/library/skills/{created.SkillId:D}/revisions",
            new(Guid.NewGuid(), published.RevisionId!.Value, "Published copy fixture",
                [new("SKILL.md", Convert.ToBase64String("newer canonical bytes"u8.ToArray()))], null));
        if (editedAgain) await File.WriteAllTextAsync(copiedFile, "further copy edit");
        var reconciled = await sync.ReconcileAsync(CancellationToken.None);
        Assert.Equal(2, reconciled.AppliedChanges);
        Assert.Empty(await sync.ListPendingAsync(CancellationToken.None));
        await coordinator.ReconcileAsync(CancellationToken.None);

        Assert.Equal(editedAgain ? "further copy edit" : "newer canonical bytes", await File.ReadAllTextAsync(copiedFile));
        var deployments = await api.GetDeploymentsAsync(CancellationToken.None);
        var observed = Assert.Single(deployments.Observed, item => item.SkillId == created.SkillId && item.TargetId == "codex");
        Assert.Equal(editedAgain ? "conflict" : "applied", observed.Status);
        Assert.Equal(editedAgain ? created.RevisionId : newer.RevisionId, observed.AppliedRevisionId);
        var notification = await sync.NotificationJournal.GetDeliveryAsync(enrolled.DeviceId);
        Assert.True(editedAgain == notification.Items.Any(item =>
            item.Kind == Skillhold.Notifications.NotificationKind.Conflict && item.IsUnresolved),
            System.Text.Json.JsonSerializer.Serialize(notification));
        await coordinator.CaptureAsync(CancellationToken.None);
        await coordinator.ReconcileAsync(CancellationToken.None);
        Assert.Equal(editedAgain ? "further copy edit" : "newer canonical bytes", await File.ReadAllTextAsync(copiedFile));
        if (editedAgain)
        {
            var later = Assert.Single(await sync.ListPendingAsync(CancellationToken.None));
            Assert.NotEqual(pending.OperationId, later.OperationId);
            _ = await sync.ReconcileAsync(CancellationToken.None);
            Assert.Single(await sync.ListPendingAsync(CancellationToken.None), item => item.State == LocalOutboxState.Conflict);
            Assert.Equal("further copy edit", await File.ReadAllTextAsync(copiedFile));
        }
        else Assert.Empty(await sync.ListPendingAsync(CancellationToken.None));
    }

    [Fact]
    public async Task LocalImportAndEditStayOnOwnerUntilExplicitPromotion()
    {
        await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
        var enrolled = await fixture.EnrollAsync("Local fixture device");
        var (paths, options, home) = IsolatedAgent(fixture.Root);
        var source = Path.Combine(home, ".agents", "skills", "personal-fixture");
        Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source, "SKILL.md"), "private local bytes");
        using var api = fixture.CreateApi(enrolled.Credential);
        await using var sync = new BackgroundServiceReconciler(paths, api);
        _ = await sync.ReconcileAsync(CancellationToken.None);
        var coordinator = new DeploymentCoordinator(paths, api, sync, options);
        await coordinator.CaptureAsync(CancellationToken.None);
        await coordinator.ReconcileAsync(CancellationToken.None);
        var inventory = await api.GetDeploymentsAsync(CancellationToken.None);
        var discovered = Assert.Single(inventory.LocalSkills, item => item.Name == "personal-fixture");
        Assert.Equal("unmanaged", discovered.Kind);
        Assert.NotNull(discovered.RevisionId);

        var imported = await CommandAsync(fixture, enrolled.DeviceId, coordinator,
            new(Guid.NewGuid(), "import", discovered.SkillId, discovered.RevisionId));
        Assert.Equal("ok", imported.Status);
        Assert.NotEqual(discovered.SkillId, imported.SkillId);
        var managedId = imported.SkillId!.Value;
        var edited = await CommandAsync(fixture, enrolled.DeviceId, coordinator,
            new(Guid.NewGuid(), "edit", managedId, imported.RevisionId, "Edited local fixture",
                [new("SKILL.md", Convert.ToBase64String("edited local bytes"u8.ToArray()))]));
        Assert.Equal("ok", edited.Status);
        Assert.Equal("private local bytes", await File.ReadAllTextAsync(Path.Combine(source, "SKILL.md")));
        Assert.Empty(Directory.GetFiles(paths.SharedRoot, "SKILL.md", SearchOption.AllDirectories));
        using (var unavailable = await fixture.Client.GetAsync($"/api/library/skills/{managedId:D}"))
            Assert.Equal(HttpStatusCode.NotFound, unavailable.StatusCode);
        Assert.DoesNotContain("edited local bytes", await File.ReadAllTextAsync(
            Path.Combine(paths.DataRoot, "local-only", "inventory.json")), StringComparison.Ordinal);

        var otherDevice = await fixture.EnrollAsync("Other local fixture device");
        var (otherPaths, otherOptions, _) = IsolatedAgent(fixture.Root);
        using (var otherApi = fixture.CreateApi(otherDevice.Credential))
        {
            await using var otherSync = new BackgroundServiceReconciler(otherPaths, otherApi);
            _ = await otherSync.ReconcileAsync(CancellationToken.None);
            var otherCoordinator = new DeploymentCoordinator(otherPaths, otherApi, otherSync, otherOptions);
            await otherCoordinator.CaptureAsync(CancellationToken.None);
            await otherCoordinator.ReconcileAsync(CancellationToken.None);
            Assert.Empty((await otherApi.GetDeploymentsAsync(CancellationToken.None)).LocalSkills);
            Assert.Empty(Directory.GetFiles(otherPaths.SharedRoot, "SKILL.md", SearchOption.AllDirectories));
        }

        await coordinator.ReconcileAsync(CancellationToken.None);
        var enabled = await fixture.SendOwnerMutationAsync<SetDeploymentRequest, DeploymentSelection>(
            $"/api/devices/{enrolled.DeviceId:D}/deployment/targets/codex/skills/{managedId:D}",
            new(Guid.NewGuid(), null, "local-only", true, "copy"));
        await coordinator.ReconcileAsync(CancellationToken.None);
        _ = await fixture.SendOwnerMutationAsync<SetDeploymentRequest, DeploymentSelection>(
            $"/api/devices/{enrolled.DeviceId:D}/deployment/targets/codex/skills/{managedId:D}",
            new(Guid.NewGuid(), enabled.OperationId, "local-only", false, "copy"));
        await coordinator.ReconcileAsync(CancellationToken.None);
        var disabled = await api.GetDeploymentsAsync(CancellationToken.None);
        var retainedOriginal = Assert.Single(disabled.Observed,
            item => item.SkillId == managedId && item.TargetId == "codex");
        Assert.Equal("coupled", retainedOriginal.Status);
        Assert.Equal("unmanaged_original_remains", retainedOriginal.ErrorCode);
        Assert.Equal("private local bytes", await File.ReadAllTextAsync(Path.Combine(source, "SKILL.md")));

        var promoted = await CommandAsync(fixture, enrolled.DeviceId, coordinator,
            new(Guid.NewGuid(), "promote", managedId, edited.RevisionId));
        Assert.Equal("ok", promoted.Status);
        Assert.NotEqual(managedId, promoted.SkillId);
        _ = await sync.ReconcileAsync(CancellationToken.None);
        var shared = (await fixture.Client.GetFromJsonAsync<LibrarySkillDetail>(
            $"/api/library/skills/{promoted.SkillId:D}"))!.Skill;
        var snapshot = await api.DownloadSnapshotAsync(promoted.SkillId!.Value, shared.RevisionId, CancellationToken.None);
        Assert.Equal("edited local bytes", System.Text.Encoding.UTF8.GetString(
            Convert.FromBase64String(Assert.Single(snapshot.Files).ContentBase64)));
    }

    [Theory]
    [InlineData("codex", ".agents", false)]
    [InlineData("claude-code", ".claude", false)]
    [InlineData("cursor", ".cursor", false)]
    [InlineData("opencode", ".config/opencode", false)]
    [InlineData("codex", ".agents", true)]
    public async Task ImportedFrontmatterPreservesOriginalAndUsesSafeStableDestination(
        string target, string targetHome, bool occupiedManagedDestination)
    {
        await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
        var enrolled = await fixture.EnrollAsync("Imported frontmatter device");
        var (paths, options, home) = IsolatedAgent(fixture.Root);
        var root = Path.Combine(home, targetHome.Replace('/', Path.DirectorySeparatorChar), "skills");
        var original = Path.Combine(root, "personal-fixture");
        Directory.CreateDirectory(original);
        var bytes = System.Text.Encoding.UTF8.GetBytes(
            "---\r\nname: personal-fixture\r\ndescription: Synthetic personal fixture\r\n---\r\nOriginal bytes\r\n");
        var binary = new byte[] { 0, 255, 13, 10 };
        await File.WriteAllBytesAsync(Path.Combine(original, "SKILL.md"), bytes);
        await File.WriteAllBytesAsync(Path.Combine(original, "asset.bin"), binary);
        using var api = fixture.CreateApi(enrolled.Credential);
        await using var sync = new BackgroundServiceReconciler(paths, api);
        _ = await sync.ReconcileAsync(CancellationToken.None);
        var coordinator = new DeploymentCoordinator(paths, api, sync, options);
        await coordinator.CaptureAsync(CancellationToken.None);
        await coordinator.ReconcileAsync(CancellationToken.None);
        var discovered = Assert.Single((await api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills);
        var imported = await CommandAsync(fixture, enrolled.DeviceId, coordinator,
            new(Guid.NewGuid(), "import", discovered.SkillId, discovered.RevisionId));
        Assert.Equal("ok", imported.Status);
        var managedId = imported.SkillId!.Value;
        var destination = Path.Combine(root, $"skillhold-{managedId:N}");
        if (occupiedManagedDestination)
        {
            Directory.CreateDirectory(destination);
            await File.WriteAllTextAsync(Path.Combine(destination, "SKILL.md"), "Unrelated unmanaged bytes");
        }
        await coordinator.ReconcileAsync(CancellationToken.None);
        var enabled = await fixture.SendOwnerMutationAsync<SetDeploymentRequest, DeploymentSelection>(
            $"/api/devices/{enrolled.DeviceId:D}/deployment/targets/{target}/skills/{managedId:D}",
            new(Guid.NewGuid(), null, "local-only", true, "copy"));
        await coordinator.ReconcileAsync(CancellationToken.None);
        var observation = Assert.Single((await api.GetDeploymentsAsync(CancellationToken.None)).Observed);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(original, "SKILL.md")));
        Assert.Equal(binary, await File.ReadAllBytesAsync(Path.Combine(original, "asset.bin")));
        if (target == "opencode" || occupiedManagedDestination)
        {
            Assert.Equal(target == "opencode" ? "pending" : "failed", observation.Status);
            Assert.Equal(target == "opencode" ? "imported_original_name_collision" : "deployment_unavailable",
                observation.ErrorCode);
            if (occupiedManagedDestination)
                Assert.Equal("Unrelated unmanaged bytes", await File.ReadAllTextAsync(Path.Combine(destination, "SKILL.md")));
            else Assert.False(Directory.Exists(destination));
        }
        else
        {
            Assert.Equal("applied", observation.Status);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(destination, "SKILL.md")));
            Assert.Equal(binary, await File.ReadAllBytesAsync(Path.Combine(destination, "asset.bin")));
            coordinator = new DeploymentCoordinator(paths, api, sync, options);
            await coordinator.ReconcileAsync(CancellationToken.None);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(destination, "SKILL.md")));
        }
        var disabled = await fixture.SendOwnerMutationAsync<SetDeploymentRequest, DeploymentSelection>(
            $"/api/devices/{enrolled.DeviceId:D}/deployment/targets/{target}/skills/{managedId:D}",
            new(Guid.NewGuid(), enabled.OperationId, "local-only", false, "copy"));
        await coordinator.ReconcileAsync(CancellationToken.None);
        observation = Assert.Single((await api.GetDeploymentsAsync(CancellationToken.None)).Observed);
        Assert.Equal("coupled", observation.Status);
        Assert.Equal("unmanaged_original_remains", observation.ErrorCode);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(original, "SKILL.md")));
        if (!occupiedManagedDestination) Assert.False(Directory.Exists(destination));
        if (!occupiedManagedDestination)
        {
            // OpenCode can use its required native name once the owner removes the collision.
            // Other providers retain the alternate destination even after the original disappears.
            Directory.Delete(original, recursive: true);
            var reenabled = await fixture.SendOwnerMutationAsync<SetDeploymentRequest, DeploymentSelection>(
                $"/api/devices/{enrolled.DeviceId:D}/deployment/targets/{target}/skills/{managedId:D}",
                new(Guid.NewGuid(), disabled.OperationId, "local-only", true, "copy"));
            coordinator = new DeploymentCoordinator(paths, api, sync, options);
            await coordinator.ReconcileAsync(CancellationToken.None);
            Assert.Equal("applied", Assert.Single((await api.GetDeploymentsAsync(CancellationToken.None)).Observed).Status);
            var reappliedDestination = target == "opencode" ? original : destination;
            Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(reappliedDestination, "SKILL.md")));
            Assert.Equal(binary, await File.ReadAllBytesAsync(Path.Combine(reappliedDestination, "asset.bin")));
            if (target != "opencode") Assert.False(Directory.Exists(original));
            coordinator = new DeploymentCoordinator(paths, api, sync, options);
            await coordinator.ReconcileAsync(CancellationToken.None);
            Assert.Equal("applied", Assert.Single((await api.GetDeploymentsAsync(CancellationToken.None)).Observed).Status);
            var redisabled = await fixture.SendOwnerMutationAsync<SetDeploymentRequest, DeploymentSelection>(
                $"/api/devices/{enrolled.DeviceId:D}/deployment/targets/{target}/skills/{managedId:D}",
                new(Guid.NewGuid(), reenabled.OperationId, "local-only", false, "copy"));
            await coordinator.ReconcileAsync(CancellationToken.None);
            Assert.Equal("disabled", Assert.Single((await api.GetDeploymentsAsync(CancellationToken.None)).Observed).Status);
            Assert.False(Directory.Exists(reappliedDestination));
            _ = await fixture.SendOwnerMutationAsync<SetDeploymentRequest, DeploymentSelection>(
                $"/api/devices/{enrolled.DeviceId:D}/deployment/targets/{target}/skills/{managedId:D}",
                new(Guid.NewGuid(), redisabled.OperationId, "local-only", true, "copy"));
            await coordinator.ReconcileAsync(CancellationToken.None);
            Assert.Equal("applied", Assert.Single((await api.GetDeploymentsAsync(CancellationToken.None)).Observed).Status);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(reappliedDestination, "SKILL.md")));
        }
    }

    [Theory]
    [InlineData("cursor", ".cursor")]
    [InlineData("opencode", ".config/opencode")]
    public async Task ImportedSkillUsesNativeNameInDifferentTargetRoot(string target, string targetHome)
    {
        await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
        var enrolled = await fixture.EnrollAsync("Other target import device");
        var (paths, options, home) = IsolatedAgent(fixture.Root);
        var targetRoot = Path.Combine(home, targetHome.Replace('/', Path.DirectorySeparatorChar), "skills");
        Directory.CreateDirectory(targetRoot);
        var original = Path.Combine(home, ".agents", "skills", "personal-fixture");
        Directory.CreateDirectory(original);
        var bytes = "---\nname: personal-fixture\ndescription: Synthetic fixture\n---\nOriginal\n"u8.ToArray();
        await File.WriteAllBytesAsync(Path.Combine(original, "SKILL.md"), bytes);
        using var api = fixture.CreateApi(enrolled.Credential);
        await using var sync = new BackgroundServiceReconciler(paths, api);
        _ = await sync.ReconcileAsync(CancellationToken.None);
        var coordinator = new DeploymentCoordinator(paths, api, sync, options);
        await coordinator.ReconcileAsync(CancellationToken.None);
        var discovered = Assert.Single((await api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills);
        var imported = await CommandAsync(fixture, enrolled.DeviceId, coordinator,
            new(Guid.NewGuid(), "import", discovered.SkillId, discovered.RevisionId));
        await coordinator.ReconcileAsync(CancellationToken.None);
        _ = await fixture.SendOwnerMutationAsync<SetDeploymentRequest, DeploymentSelection>(
            $"/api/devices/{enrolled.DeviceId:D}/deployment/targets/{target}/skills/{imported.SkillId:D}",
            new(Guid.NewGuid(), null, "local-only", true, "copy"));
        await coordinator.ReconcileAsync(CancellationToken.None);
        Assert.Equal("applied", Assert.Single((await api.GetDeploymentsAsync(CancellationToken.None)).Observed).Status);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(targetRoot, "personal-fixture", "SKILL.md")));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(original, "SKILL.md")));
        Assert.False(Directory.Exists(Path.Combine(targetRoot, $"skillhold-{imported.SkillId:N}")));
    }

    [Fact]
    public async Task CompetingCopiedEditsKeepBothCopiesAndRecordAConflict()
    {
        await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
        var enrolled = await fixture.EnrollAsync("Competing copies device");
        var (paths, options, home) = IsolatedAgent(fixture.Root);
        var created = await fixture.SendOwnerMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
            "/api/library/skills",
            new(Guid.NewGuid(), "Competing fixture", [new("SKILL.md", Convert.ToBase64String("base"u8.ToArray()))], null));
        using var api = fixture.CreateApi(enrolled.Credential);
        await using var sync = new BackgroundServiceReconciler(paths, api);
        _ = await sync.ReconcileAsync(CancellationToken.None);
        var coordinator = new DeploymentCoordinator(paths, api, sync, options);
        await coordinator.CaptureAsync(CancellationToken.None);
        await coordinator.ReconcileAsync(CancellationToken.None);
        foreach (var target in new[] { "codex", "cursor" })
            _ = await fixture.SendOwnerMutationAsync<SetDeploymentRequest, DeploymentSelection>(
                $"/api/devices/{enrolled.DeviceId:D}/deployment/targets/{target}/skills/{created.SkillId:D}",
                new(Guid.NewGuid(), null, "shared", true, "copy"));
        await coordinator.ReconcileAsync(CancellationToken.None);
        var codexCopy = Path.Combine(home, ".agents", "skills", $"skillhold-{created.SkillId:N}", "SKILL.md");
        var cursorCopy = Path.Combine(home, ".cursor", "skills", $"skillhold-{created.SkillId:N}", "SKILL.md");
        await File.WriteAllTextAsync(codexCopy, "codex edit");
        await File.WriteAllTextAsync(cursorCopy, "cursor edit");

        await coordinator.CaptureAsync(CancellationToken.None);
        Assert.Equal(2, (await sync.ListPendingAsync(CancellationToken.None)).Count);
        _ = await sync.ReconcileAsync(CancellationToken.None);
        var conflicts = await fixture.Client.GetFromJsonAsync<LibraryConflictListResponse>("/api/library/conflicts");
        Assert.Single(conflicts!.Conflicts);
        Assert.Equal("codex edit", await File.ReadAllTextAsync(codexCopy));
        Assert.Equal("cursor edit", await File.ReadAllTextAsync(cursorCopy));
        Assert.Single(await sync.ListPendingAsync(CancellationToken.None),
            item => item.Kind == LocalOperationKind.DeploymentPublish && item.State == LocalOutboxState.Conflict);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResolvedCopiedEditOnlyReplacesTheCapturedCopy(bool editedAgainAfterConflict)
    {
        await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
        var enrolled = await fixture.EnrollAsync("Copy resolution device");
        var (paths, options, home) = IsolatedAgent(fixture.Root);
        var created = await fixture.SendOwnerMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
            "/api/library/skills",
            new(Guid.NewGuid(), "Copy resolution fixture", [new("SKILL.md", Convert.ToBase64String("base"u8.ToArray()))], null));
        using var api = fixture.CreateApi(enrolled.Credential);
        await using var sync = new BackgroundServiceReconciler(paths, api);
        _ = await sync.ReconcileAsync(CancellationToken.None);
        var coordinator = new DeploymentCoordinator(paths, api, sync, options);
        await coordinator.CaptureAsync(CancellationToken.None);
        await coordinator.ReconcileAsync(CancellationToken.None);
        _ = await fixture.SendOwnerMutationAsync<SetDeploymentRequest, DeploymentSelection>(
            $"/api/devices/{enrolled.DeviceId:D}/deployment/targets/codex/skills/{created.SkillId:D}",
            new(Guid.NewGuid(), null, "shared", true, "copy"));
        await coordinator.ReconcileAsync(CancellationToken.None);
        var copiedFile = Path.Combine(home, ".agents", "skills", $"skillhold-{created.SkillId:N}", "SKILL.md");
        await File.WriteAllTextAsync(copiedFile, "incoming copy");
        var winner = await fixture.SendOwnerMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
            $"/api/library/skills/{created.SkillId:D}/revisions",
            new(Guid.NewGuid(), created.RevisionId!.Value, "Copy resolution fixture",
                [new("SKILL.md", Convert.ToBase64String("winner"u8.ToArray()))], null));
        await coordinator.CaptureAsync(CancellationToken.None);
        _ = await sync.ReconcileAsync(CancellationToken.None);
        var conflicted = Assert.Single(await sync.ListPendingAsync(CancellationToken.None),
            item => item.Kind == LocalOperationKind.DeploymentPublish && item.State == LocalOutboxState.Conflict);
        var conflicts = await fixture.Client.GetFromJsonAsync<LibraryConflictListResponse>("/api/library/conflicts");
        var conflict = Assert.Single(conflicts!.Conflicts);
        if (editedAgainAfterConflict)
            await File.WriteAllTextAsync(copiedFile, "later copy edit");

        _ = await fixture.SendOwnerMutationAsync<ResolveLibraryConflictRequest, LibraryMutationResponse>(
            $"/api/library/conflicts/{conflict.ConflictId:D}/resolve",
            new(Guid.NewGuid(), winner.RevisionId!.Value, LibraryConflictResolution.KeepCanonical));
        _ = await sync.ReconcileAsync(CancellationToken.None);
        await coordinator.ReconcileAsync(CancellationToken.None);

        Assert.DoesNotContain(await sync.ListPendingAsync(CancellationToken.None),
            item => item.OperationId == conflicted.OperationId && item.State == LocalOutboxState.Conflict);
        Assert.Equal(editedAgainAfterConflict ? "later copy edit" : "winner", await File.ReadAllTextAsync(copiedFile));
        var deployment = await api.GetDeploymentsAsync(CancellationToken.None);
        var observation = Assert.Single(deployment.Observed,
            item => item.SkillId == created.SkillId && item.TargetId == "codex");
        Assert.Equal(editedAgainAfterConflict ? "conflict" : "applied", observation.Status);
        if (editedAgainAfterConflict)
        {
            await coordinator.CaptureAsync(CancellationToken.None);
            var later = Assert.Single(await sync.ListPendingAsync(CancellationToken.None),
                item => item.Kind == LocalOperationKind.DeploymentPublish && item.State == LocalOutboxState.Pending);
            Assert.NotEqual(conflicted.OperationId, later.OperationId);
            _ = await sync.ReconcileAsync(CancellationToken.None);
            Assert.Contains(await sync.ListPendingAsync(CancellationToken.None),
                item => item.OperationId == later.OperationId && item.State == LocalOutboxState.Conflict);
            Assert.Equal("later copy edit", await File.ReadAllTextAsync(copiedFile));
        }
    }

    private static async Task<LocalSkillCommandResponse> CommandAsync(
        DeviceSynchronizationIntegrationTests.Fixture fixture, Guid deviceId,
        DeploymentCoordinator coordinator, LocalSkillCommandRequest request)
    {
        await coordinator.PollCommandsAsync(CancellationToken.None);
        var waiting = fixture.SendOwnerMutationAsync<LocalSkillCommandRequest, LocalSkillCommandResponse>(
            $"/api/devices/{deviceId:D}/deployment/local-commands", request);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!waiting.IsCompleted)
        {
            timeout.Token.ThrowIfCancellationRequested();
            await coordinator.PollCommandsAsync(CancellationToken.None);
            await Task.Delay(20, timeout.Token);
        }
        return await waiting;
    }

    private static (BackgroundServicePaths Paths, TargetDiscoveryOptions Options, string Home) IsolatedAgent(string fixtureRoot)
    {
        var home = Path.Combine(fixtureRoot, "target-home-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(home, ".codex"));
        Directory.CreateDirectory(Path.Combine(home, ".cursor"));
        Directory.CreateDirectory(Path.Combine(home, ".agents", "skills"));
        var paths = BackgroundServicePaths.Resolve(
            Path.Combine(fixtureRoot, "agent-config-" + Guid.NewGuid().ToString("N")),
            Path.Combine(fixtureRoot, "agent-data-" + Guid.NewGuid().ToString("N")));
        return (paths, new TargetDiscoveryOptions(home), home);
    }
}
