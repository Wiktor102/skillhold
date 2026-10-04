using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Skillhold.AgentAdapters;
using Skillhold.Contracts;
using Skillhold.Contracts.Transport;
using Skillhold.Notifications;
using Skillhold.SyncCore;

namespace Skillhold.Agent;

/// <summary>Runs under the same instance lock and sequential loop as shared synchronization.</summary>
public sealed class DeploymentCoordinator
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly BackgroundServiceApiClient api;
    private readonly BackgroundServiceReconciler sync;
    private readonly OwnedDeploymentEngine engine;
    private readonly LocalSkillInventory local;
    private readonly LocalSnapshotStore snapshots;
    private readonly TargetDiscoveryOptions options;
    private readonly string sequencePath;
    private IReadOnlyList<TargetDiscoveryResult> targets = [];
    private readonly HashSet<SkillId> localConflicts = [];

    public DeploymentCoordinator(BackgroundServicePaths paths, BackgroundServiceApiClient api,
        BackgroundServiceReconciler sync, TargetDiscoveryOptions? options = null)
    {
        this.api = api;
        sequencePath = Path.Combine(paths.StateRoot, "deployment-observation-sequence");
        this.sync = sync;
        this.options = options ?? LoadOptions(paths.ConfigRoot);
        engine = new OwnedDeploymentEngine(Path.Combine(paths.StateRoot, "deployments"));
        local = new LocalSkillInventory(Path.Combine(paths.DataRoot, "local-only"));
        snapshots = new LocalSnapshotStore(Path.Combine(paths.StateRoot, "snapshots"));
    }

    public async Task CaptureAsync(CancellationToken ct)
    {
        await engine.RecoverAsync(ct);
        targets = TargetDiscovery.Discover(options);
        localConflicts.Clear();
        // Links write the source directly. Copies need their own immutable outbox entry.
        foreach (var edit in (await engine.ScanDetailedAsync(ct)).Edits)
        {
            if (edit.Deployment.Mode == DeploymentMode.Link) continue;
            var operation = EditOperation(edit);
            if (edit.Snapshot.Scope == SkillScope.Shared)
                await sync.QueueDeploymentEditAsync(operation, edit.Deployment.AppliedRevision, edit.Snapshot, ct);
            else
            {
                try
                {
                    local.Edit(edit.Snapshot.SkillId, edit.Deployment.AppliedRevision, operation, edit.Snapshot);
                }
                catch (LocalSkillRevisionConflictException) { localConflicts.Add(edit.Snapshot.SkillId); }
            }
        }
    }

    public async Task ReconcileAsync(CancellationToken ct)
    {
        targets = TargetDiscovery.Discover(options);
        var owned = await engine.ListAsync(ct);
        var scan = await engine.ScanDetailedAsync(ct);
        var verifiedOwned = owned.Where(d => !scan.Issues.Any(i => i.Deployment == d)).ToArray();
        var items = local.List(DiscoverLocalEntries(verifiedOwned));
        await api.ReportInventoryAsync(new(targets.Select(ToTransport).ToArray(), items.Select(item =>
            new Skillhold.Contracts.Transport.LocalSkillInventoryItem(item.SkillId.Value, item.Name, item.RevisionId?.Value,
                item.Origin switch { LocalSkillOrigin.Managed => "managed", LocalSkillOrigin.PluginManaged => "plugin", LocalSkillOrigin.System => "system", _ => "unmanaged" },
                item.Status.ToString().ToLowerInvariant(), item.Targets.Count > 0 ? item.Targets[0].Value : null, item.SourceDiscoveryId?.Value,
                item.Targets.Select(t => t.Value).ToArray())).ToArray()), ct);
        var desired = await api.GetDeploymentsAsync(ct);
        var states = (await sync.ListSkillStatesAsync(ct)).ToDictionary(s => s.SkillId);
        var reports = new List<DeploymentObservation>();
        foreach (var selection in desired.Desired)
        {
            var skillId = new SkillId(selection.SkillId);
            var target = targets.Single(t => t.TargetId.Value == selection.TargetId);
            var existing = owned.SingleOrDefault(d => d.TargetId.Value == selection.TargetId && d.SkillId == skillId);
            Guid? localRevision = null;
            try
            {
                PortableSkillSnapshot? snapshot = null;
                string? source = null;
                var enabled = selection.Enabled;
                if (enabled && (!target.IsInstalledOrConfigured && !target.HasExplicitRootOverride))
                    throw new DeploymentUnavailableException("target_missing");
                if (enabled && targets.SelectMany(t => t.ConsumedPersonalRoots).Any(root =>
                    !SamePath(root.Path, target.DeploymentRoot) && IsInside(root.Path, target.DeploymentRoot)))
                    throw new DeploymentUnavailableException("nested_discovery_roots");
                if (enabled && !target.DeploymentRootIsKnownToAgent)
                    throw new DeploymentUnavailableException("target_root_unverified");
                if (enabled && selection.Scope == "shared")
                {
                    if (!states.TryGetValue(skillId, out var state) || state.AppliedRevisionId is null)
                        throw new DeploymentUnavailableException("revision_pending");
                    localRevision = state.LocalRevisionId?.Value;
                    if (state.ConflictId is not null || state.IsDirty)
                        throw new DeploymentDirtyException("The shared skill has pending edits or a conflict.");
                    if (state.TombstoneRevisionId is not null) enabled = false;
                    else
                    {
                        snapshot = await snapshots.ReadAsync(skillId, state.AppliedRevisionId.Value, ct);
                        source = state.WorkingDirectory;
                    }
                }
                else if (enabled)
                {
                    if (localConflicts.Contains(skillId)) throw new DeploymentDirtyException("A local copy has competing edits.");
                    snapshot = local.Read(skillId);
                    localRevision = snapshot.RevisionId.Value;
                    source = local.GetSourceDirectory(skillId);
                }
                if (enabled && target.TargetId.Value == "opencode" &&
                    (!IsSkillName(snapshot!.Frontmatter?.Get("name")) ||
                     string.IsNullOrWhiteSpace(snapshot.Frontmatter?.Get("description")) ||
                     snapshot.Frontmatter.Get("description")!.Length > 1024))
                    throw new DeploymentUnavailableException("opencode_frontmatter_required");
                var importedItem = items.FirstOrDefault(item => item.SkillId == skillId);
                var original = importedItem?.SourceDiscoveryId is { } originalId
                    ? items.FirstOrDefault(item => item.SkillId == originalId) : null;
                var entryName = EntryName(skillId, snapshot, existing);
                if (importedItem?.SourceDiscoveryId is not null)
                {
                    var originalDirectory = local.GetImportedOriginalDirectory(skillId);
                    // Provenance, rather than existence, keeps the chosen destination stable after
                    // disable/re-enable or disappearance of the unmanaged original.
                    var originalCollision = originalDirectory is not null &&
                        SameDeploymentEntry(originalDirectory, Path.Combine(target.DeploymentRoot, entryName));
                    if (originalCollision)
                    {
                        // OpenCode requires the directory name to match unchanged frontmatter.
                        if (target.TargetId.Value == "opencode")
                        {
                            if (enabled && EntryExists(originalDirectory!) &&
                                (existing is null || !SamePath(existing.Path, originalDirectory!)))
                                throw new DeploymentUnavailableException("imported_original_name_collision");
                        }
                        else entryName = $"skillhold-{skillId.Value:N}";
                    }
                }
                var dirty = scan.Edits.FirstOrDefault(e => e.Deployment.TargetId.Value == selection.TargetId && e.Snapshot.SkillId == skillId);
                // The operation binds the target, applied base and exact captured manifest.
                // A later copy edit cannot reuse permission from a published or resolved edit.
                var replaceableHash = dirty is not null && selection.Scope == "shared" &&
                    await sync.IsDeploymentEditReplaceableAsync(EditOperation(dirty), ct) ? dirty.Snapshot.ManifestSha256 : null;
                var result = await engine.ApplyAsync(new(new TargetId(selection.TargetId), skillId,
                    StableOperation(JsonSerializer.Serialize(new object?[]
                    {
                        "deploy", selection.OperationId, snapshot?.RevisionId, enabled, source,
                        NormalizeOperationPath(target.DeploymentRoot), entryName,
                    }, Json)), target.DeploymentRoot,
                    entryName, enabled, source, snapshot, selection.Mode != "copy", replaceableHash), ct);
                var coupled = !enabled && desired.Desired.Any(other => other.Enabled && other.SkillId == selection.SkillId &&
                    other.TargetId != selection.TargetId && targets.Single(t => t.TargetId.Value == other.TargetId)
                        .OtherTargetsConsumingDeploymentRoot.Any(t => t.Value == selection.TargetId));
                var originalRemains = !enabled && original?.Status == LocalSkillInventoryStatus.Available &&
                    original.Targets.Any(t => t.Value == selection.TargetId);
                reports.Add(new(selection.TargetId, selection.SkillId, selection.OperationId, localRevision,
                    result.Deployment?.AppliedRevision.Value, enabled ? "applied" : coupled || originalRemains ? "coupled" : "disabled",
                    originalRemains ? "unmanaged_original_remains" : coupled ? "shared_discovery_path" : null));
            }
            catch (DeploymentUnavailableException ex)
            {
                reports.Add(Report(selection, localRevision, existing, "pending", ex.Code));
            }
            catch (DeploymentDirtyException)
            {
                reports.Add(Report(selection, localRevision, existing, "conflict", "deployment_modified"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or PortableLibraryValidationException)
            {
                reports.Add(Report(selection, localRevision, existing, "failed", "deployment_unavailable"));
            }
        }
        foreach (var report in reports)
        {
            await RecordNotificationAsync(report, states.GetValueOrDefault(new SkillId(report.SkillId))?.Name, ct);
        }
        await api.ReportDeploymentsAsync(new(reports, NextObservationSequence(desired.ObservationSequence)), ct);
    }

    private async Task RecordNotificationAsync(DeploymentObservation report, string? skillName, CancellationToken ct)
    {
        var entity = StableOperation($"notification-deployment:{report.TargetId}:{report.SkillId:D}").Value;
        if (report.Status is "applied" or "disabled" or "coupled")
        {
            await sync.NotificationJournal.ResolveEntityAsync(entity, ct);
            return;
        }
        if (report.Status == "pending" && report.ErrorCode == "revision_pending") return;
        if (report.Status is not ("failed" or "conflict" or "pending")) return;
        var kind = report.Status == "conflict" ? NotificationKind.Conflict : NotificationKind.Failure;
        await sync.NotificationJournal.AppendEpisodeAsync(new NotificationEvent(
            $"deployment:{report.TargetId}:{report.SkillId:D}:{report.OperationId:D}:{report.Status}:{report.ErrorCode}",
            kind,
            NotificationOrigin.BackgroundService,
            SourceDeviceId: sync.NotificationDeviceId,
            SourceDeviceName: sync.NotificationDeviceName,
            SkillId: report.SkillId,
            SkillName: skillName,
            RevisionId: report.LocalRevisionId,
            EntityId: entity,
            Code: report.ErrorCode), ct);
    }

    public async Task PollCommandsAsync(CancellationToken ct)
    {
        foreach (var command in (await api.PollLocalCommandsAsync(ct)).Commands)
        {
            LocalSkillCommandResponse response;
            try
            {
                var request = command.Request;
                var skillId = new SkillId(request.SkillId);
                var operation = new OperationId(request.OperationId);
                var expected = new RevisionId(request.ExpectedRevisionId ?? Guid.Empty);
                switch (request.Action)
                {
                    case "read":
                        var read = local.Read(skillId);
                        if (read.Files.Sum(f => ((f.SizeBytes + 2) / 3) * 4) > 6 * 1024 * 1024)
                        {
                            response = new("failed", ErrorCode: "local_transfer_limit");
                            break;
                        }
                        response = new("ok", read.SkillId.Value, read.RevisionId.Value, read.Name,
                            read.Files.Select(f => new LibraryFileInput(f.RelativePath, Convert.ToBase64String(f.Content.Span), f.IsExecutable)).ToArray());
                        break;
                    case "import":
                        var imported = local.Import(skillId, expected, operation);
                        response = new("ok", imported.SkillId.Value, imported.RevisionId?.Value, imported.Name);
                        break;
                    case "edit":
                        var proposed = PortableSkillSnapshot.Create(skillId, RevisionId.New(), request.Name ?? local.Read(skillId).Name,
                            (request.Files ?? []).Select(f => new PortableSkillFile(f.RelativePath, Convert.FromBase64String(f.ContentBase64), f.IsExecutable)), SkillScope.LocalOnly);
                        var edited = local.Edit(skillId, expected, operation, proposed);
                        response = new("ok", edited.SkillId.Value, edited.RevisionId?.Value, edited.Name);
                        break;
                    case "promote":
                        var promotion = local.Promote(skillId, expected, operation);
                        await sync.QueuePromotionAsync(operation, promotion.Snapshot, ct);
                        response = new("ok", promotion.Snapshot.SkillId.Value, promotion.Snapshot.RevisionId.Value, promotion.Snapshot.Name);
                        break;
                    default: throw new InvalidOperationException("Unsupported local command.");
                }
            }
            catch (LocalSkillRevisionConflictException ex)
            {
                response = new("conflict", RevisionId: ex.CurrentRevision?.Value, ErrorCode: "local_revision_changed");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or FormatException or PortableLibraryValidationException or KeyNotFoundException or InvalidDataException)
            {
                response = new("failed", ErrorCode: "local_command_failed");
            }
            await api.CompleteLocalCommandAsync(command.RequestId, response, ct);
        }
    }

    private IEnumerable<LocalSkillDiscovery> DiscoverLocalEntries(IReadOnlyList<DeploymentRecord> owned)
    {
        foreach (var target in targets)
            foreach (var root in target.ConsumedPersonalRoots)
            {
                if (!Directory.Exists(root.Path) || HasReparseAncestor(root.Path)) continue;
                foreach (var directory in Directory.EnumerateDirectories(root.Path))
                {
                    if (Path.GetFileName(directory).StartsWith('.') ||
                        owned.Any(d => SamePath(d.Path, directory))) continue;
                    yield return new(directory, target.TargetId, LocalSkillOrigin.PersonalUnmanaged);
                }
                // Only known native built-in folders are classified; never recurse arbitrary projects/plugins.
                var system = Path.Combine(root.Path, ".system");
                if (Directory.Exists(system) && !HasReparseAncestor(system))
                    foreach (var directory in Directory.EnumerateDirectories(system))
                        yield return new(directory, target.TargetId, LocalSkillOrigin.System);
            }
    }

    private long NextObservationSequence(long serverSequence)
    {
        var localSequence = File.Exists(sequencePath)
            ? long.Parse(File.ReadAllText(sequencePath), System.Globalization.CultureInfo.InvariantCulture) : 0;
        var next = checked(Math.Max(localSequence, serverSequence) + 1);
        var temporary = sequencePath + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(Encoding.UTF8.GetBytes(next.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporary, sequencePath, overwrite: true);
        return next;
    }

    private static bool HasReparseAncestor(string path)
    {
        for (DirectoryInfo? current = new(path); current is not null; current = current.Parent)
            if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0) return true;
        return false;
    }

    private static bool IsInside(string parent, string path)
    {
        var relative = Path.GetRelativePath(parent, path);
        return relative == "." || (!Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal));
    }

    private static bool SameDeploymentEntry(string a, string b) =>
        SamePath(Path.GetDirectoryName(Path.GetFullPath(a))!, Path.GetDirectoryName(Path.GetFullPath(b))!) &&
        PortablePath.GetCollisionKey(Path.GetFileName(a)) == PortablePath.GetCollisionKey(Path.GetFileName(b));

    private static bool SamePath(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    private static string EntryName(SkillId id, PortableSkillSnapshot? snapshot, DeploymentRecord? existing)
    {
        var name = snapshot?.Frontmatter?.Get("name");
        return IsSkillName(name) ? name! : snapshot is null && existing is not null ? existing.Name : $"skillhold-{id.Value:N}";
    }

    private static bool EntryExists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static bool IsSkillName(string? name) => name is { Length: > 0 and <= 64 } &&
        name[0] != '-' && name[^1] != '-' && !name.Contains("--", StringComparison.Ordinal) &&
        name.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-');
    private static DeploymentObservation Report(DeploymentSelection s, Guid? revision, DeploymentRecord? prior, string status, string error) =>
        new(s.TargetId, s.SkillId, s.OperationId, revision, prior?.AppliedRevision.Value, status, error);
    private static OperationId EditOperation(DeploymentEdit edit) => StableOperation(
        $"copy:{edit.Deployment.TargetId}:{edit.Snapshot.SkillId}:{edit.Deployment.AppliedRevision}:{edit.Snapshot.ManifestSha256}");
    private static string NormalizeOperationPath(string path)
    {
        var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return OperatingSystem.IsWindows() ? normalized.ToUpperInvariant() : normalized;
    }
    private static OperationId StableOperation(string text) => new(new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0, 16)));
    private static TargetInventoryItem ToTransport(TargetDiscoveryResult target) => new(target.TargetId.Value,
        target.IsInstalledOrConfigured || target.HasExplicitRootOverride ? "available" : "unavailable", target.DeploymentRoot,
        target.ConsumedPersonalRoots.Select(r => r.Path).ToArray(), target.OtherTargetsConsumingDeploymentRoot.Select(t => t.Value).ToArray(),
        !target.DeploymentRootIsKnownToAgent ? "Configure the coding agent to scan this override before deploying." :
        target.OtherTargetsConsumingDeploymentRoot.Count > 0 ? "Skills in this directory are also discovered by the listed targets. Independent disabling is unavailable there." : null);

    private static TargetDiscoveryOptions LoadOptions(string configRoot)
    {
        var path = Path.Combine(configRoot, "targets.json");
        if (File.Exists(path))
            return JsonSerializer.Deserialize<TargetDiscoveryOptions>(File.ReadAllText(path), Json)
                ?? throw new InvalidDataException("Target configuration is empty.");
        var home = Environment.GetEnvironmentVariable("SKILLHOLD_TARGET_HOME");
        return string.IsNullOrWhiteSpace(home) ? TargetDiscoveryOptions.ForCurrentUser() : new TargetDiscoveryOptions(home);
    }

    private sealed class DeploymentUnavailableException(string code) : Exception
    {
        public string Code { get; } = code;
    }
}
