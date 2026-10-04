using System.Text;
using System.Security.Cryptography;
using Skillhold.Contracts;
using Skillhold.Contracts.Transport;
using Skillhold.SyncCore;

namespace Skillhold.Server.Library;

internal sealed class LibraryService(
    LibraryRepository repository,
    LibraryMutationStore mutations,
    LibraryContent content,
    ILibraryRevisionStorage storage,
    CanonicalLibraryProjection projection,
    LibraryOptions options,
    TimeProvider timeProvider)
{
    private readonly PortableLibraryLimits limits = new()
    {
        MaxFileCount = options.MaximumFileCount,
        MaxFileBytes = options.MaximumFileBytes,
        MaxTotalBytes = options.MaximumTotalBytes,
        MaxArchiveBytes = options.MaximumTotalBytes,
    };

    public Task<LibraryListResponse> ListAsync(
        string? search,
        bool includeDeleted,
        CancellationToken cancellationToken) =>
        repository.ListAsync(search, includeDeleted, cancellationToken);

    public Task<LibrarySkillDetail> GetAsync(Guid skillId, CancellationToken cancellationToken) =>
        repository.GetAsync(skillId, cancellationToken);

    public Task<LibraryHistoryResponse> HistoryAsync(Guid skillId, CancellationToken cancellationToken) =>
        repository.HistoryAsync(skillId, cancellationToken);

    public Task<LibraryConflictListResponse> ListConflictsAsync(
        bool includeResolved,
        CancellationToken cancellationToken) =>
        repository.ListConflictsAsync(includeResolved, cancellationToken);

    public Task<LibraryChangeListResponse> ListChangesAsync(
        long after,
        int limit,
        CancellationToken cancellationToken) =>
        repository.ListChangesAsync(after, limit, cancellationToken);

    public Task<LibraryChangeListResponse> ListRecentChangesAsync(int limit, CancellationToken cancellationToken) =>
        repository.ListChangesAsync(0, limit, cancellationToken, recent: true);

    public async Task<DeviceLibrarySnapshotResponse> DownloadSnapshotAsync(
        Guid skillId,
        Guid? revisionId,
        CancellationToken cancellationToken)
    {
        var revision = await repository.GetRevisionAsync(
            skillId,
            revisionId,
            allowTombstone: true,
            cancellationToken);
        if (revision.IsTombstone)
        {
            return new(skillId, revision.RevisionId, revision.Name, true, []);
        }

        var snapshot = await storage.ReadAsync(skillId, revision.RevisionId, cancellationToken);
        var files = snapshot.Files
            .Select(file => new LibraryFileInput(
                file.RelativePath,
                Convert.ToBase64String(file.Content.Span),
                file.IsExecutable))
            .ToArray();
        return new(skillId, revision.RevisionId, revision.Name, false, files);
    }

    public async Task<LibraryFileDownload> ReadFileAsync(
        Guid skillId,
        Guid? revisionId,
        string relativePath,
        CancellationToken cancellationToken)
    {
        var revision = await repository.GetRevisionAsync(
            skillId,
            revisionId,
            allowTombstone: false,
            cancellationToken);
        var snapshot = await storage.ReadAsync(skillId, revision.RevisionId, cancellationToken);
        PortableSkillFile file;
        try
        {
            file = snapshot.GetFile(relativePath);
        }
        catch (PortableLibraryValidationException exception)
        {
            throw new LibraryException(400, "invalid_path", exception.Message, exception);
        }
        catch (FileNotFoundException exception)
        {
            throw new LibraryException(404, "file_not_found", "The file was not found in this revision.", exception);
        }

        return new(file.GetContentCopy(), GuessContentType(file.RelativePath));
    }

    public async Task<LibraryArchiveDownload> ExportAsync(
        Guid skillId,
        Guid? revisionId,
        CancellationToken cancellationToken)
    {
        var revision = await repository.GetRevisionAsync(
            skillId,
            revisionId,
            allowTombstone: false,
            cancellationToken);
        var snapshot = await storage.ReadAsync(skillId, revision.RevisionId, cancellationToken);
        return new(
            PortableLibraryExporter.ExportZipToBytes(snapshot, limits),
            $"{SafeDownloadName(revision.Name)}-{revision.RevisionId:D}.zip");
    }

    public async Task<LibraryMutationResponse> CreateAsync(
        CreateSkillRequest request,
        string source,
        CancellationToken cancellationToken)
    {
        EnsureOperationId(request.OperationId);
        var requestHash = LibraryContent.RequestHash("create", request);
        var replay = await mutations.ReplayAsync(request.OperationId, requestHash, cancellationToken);
        if (replay is not null)
        {
            await RepairReplayAsync(
                replay,
                request.OperationId,
                project: !string.Equals(source, "external-directory", StringComparison.Ordinal),
                cancellationToken);
            return replay;
        }

        var skillId = DeterministicGuid(request.OperationId, "skill");
        var revisionId = DeterministicGuid(request.OperationId, "revision");
        var snapshot = content.FromInputs(skillId, revisionId, request.Name, request.Files);
        return await StoreAndCreateAsync(
            snapshot,
            request.OperationId,
            request.Provenance,
            source,
            requestHash,
            cancellationToken);
    }

    public async Task<LibraryMutationResponse> CreateFromDeviceAsync(
        DeviceCreateSkillRequest request,
        string source,
        CancellationToken cancellationToken)
    {
        EnsureIds(request.OperationId, request.SkillId);
        var requestHash = LibraryContent.RequestHash("device-create", request);
        var replay = await mutations.ReplayAsync(request.OperationId, requestHash, cancellationToken);
        if (replay is not null)
        {
            await RepairReplayAsync(replay, request.OperationId, project: true, cancellationToken);
            return replay;
        }

        var revisionId = DeterministicGuid(request.OperationId, "revision");
        var snapshot = content.FromInputs(
            request.SkillId,
            revisionId,
            request.Name,
            request.Files);
        return await StoreAndCreateAsync(
            snapshot,
            request.OperationId,
            request.Provenance,
            source,
            requestHash,
            cancellationToken);
    }

    public async Task<LibraryMutationResponse> PublishAsync(
        Guid skillId,
        PublishSkillRevisionRequest request,
        string source,
        CancellationToken cancellationToken)
    {
        EnsureIds(request.OperationId, request.ExpectedBaseRevisionId);
        var requestHash = LibraryContent.RequestHash("publish", new { skillId, request });
        var replay = await mutations.ReplayAsync(request.OperationId, requestHash, cancellationToken);
        if (replay is not null)
        {
            await RepairReplayAsync(
                replay,
                request.OperationId,
                project: !string.Equals(source, "external-directory", StringComparison.Ordinal),
                cancellationToken);
            return replay;
        }

        var snapshot = content.FromInputs(
            skillId,
            DeterministicGuid(request.OperationId, "revision"),
            request.Name,
            request.Files);
        return await StoreAndPublishAsync(
            snapshot,
            request.OperationId,
            request.ExpectedBaseRevisionId,
            request.Provenance,
            source,
            requestHash,
            "publish",
            cancellationToken);
    }

    public async Task<LibraryMutationResponse> RenameAsync(
        Guid skillId,
        RenameSkillRequest request,
        string source,
        CancellationToken cancellationToken)
    {
        EnsureIds(request.OperationId, request.ExpectedBaseRevisionId);
        var requestHash = LibraryContent.RequestHash("rename", new { skillId, request });
        var replay = await mutations.ReplayAsync(request.OperationId, requestHash, cancellationToken);
        if (replay is not null)
        {
            await RepairReplayAsync(replay, request.OperationId, project: true, cancellationToken);
            return replay;
        }

        var current = await LoadSnapshotAsync(skillId, request.ExpectedBaseRevisionId, cancellationToken);
        var renamed = CreateSnapshot(
            new SkillId(skillId),
            new RevisionId(DeterministicGuid(request.OperationId, "revision")),
            request.Name,
            current.Files,
            SkillScope.Shared,
            limits);
        return await StoreAndPublishAsync(
            renamed,
            request.OperationId,
            request.ExpectedBaseRevisionId,
            null,
            source,
            requestHash,
            "rename",
            cancellationToken);
    }

    public async Task<LibraryMutationResponse> DeleteAsync(
        Guid skillId,
        DeleteSkillRequest request,
        string source,
        CancellationToken cancellationToken)
    {
        EnsureIds(request.OperationId, request.ExpectedBaseRevisionId);
        var requestHash = LibraryContent.RequestHash("delete", new { skillId, request });
        var replay = await mutations.ReplayAsync(request.OperationId, requestHash, cancellationToken);
        if (replay is not null)
        {
            await RepairReplayAsync(replay, request.OperationId, project: true, cancellationToken);
            return replay;
        }

        var current = await mutations.GetCurrentAsync(skillId, cancellationToken) ??
            throw new LibraryException(404, "skill_not_found", "The skill was not found.");
        var revisionId = DeterministicGuid(request.OperationId, "revision");
        var manifest = new SkillManifest(
            new SkillId(skillId),
            new RevisionId(revisionId),
            current.Name,
            SkillScope.Shared,
            [],
            new RevisionId(revisionId));
        var prepared = new PreparedLibraryRevision(
            skillId,
            revisionId,
            request.OperationId,
            current.Name,
            PortableManifestSerializer.Serialize(manifest),
            null,
            true,
            null,
            null,
            source,
            timeProvider.GetUtcNow(),
            OwnsStorage: false);
        var response = await mutations.PublishAsync(
            prepared,
            request.ExpectedBaseRevisionId,
            requestHash,
            "delete",
            cancellationToken);
        if (response.Outcome == "published")
        {
            await projection.DeleteAsync(skillId, request.OperationId, cancellationToken);
        }

        return response;
    }

    public async Task<LibraryMutationResponse> RestoreAsync(
        Guid skillId,
        RestoreSkillRequest request,
        CancellationToken cancellationToken)
    {
        EnsureIds(request.OperationId, request.ExpectedBaseRevisionId, request.RevisionId);
        var requestHash = LibraryContent.RequestHash("restore", new { skillId, request });
        var replay = await mutations.ReplayAsync(request.OperationId, requestHash, cancellationToken);
        if (replay is not null)
        {
            await RepairReplayAsync(replay, request.OperationId, project: true, cancellationToken);
            return replay;
        }

        var source = await LoadSnapshotAsync(skillId, request.RevisionId, cancellationToken);
        var restored = CreateSnapshot(
            new SkillId(skillId),
            new RevisionId(DeterministicGuid(request.OperationId, "revision")),
            source.Name,
            source.Files,
            SkillScope.Shared,
            limits);
        return await StoreAndPublishAsync(
            restored,
            request.OperationId,
            request.ExpectedBaseRevisionId,
            null,
            "restore",
            requestHash,
            "restore",
            cancellationToken);
    }

    public async Task<LibraryMutationResponse> ImportArchiveAsync(
        ImportSkillArchiveRequest request,
        CancellationToken cancellationToken)
    {
        EnsureOperationId(request.OperationId);
        var requestHash = LibraryContent.RequestHash("import-archive", request);
        var replay = await mutations.ReplayAsync(request.OperationId, requestHash, cancellationToken);
        if (replay is not null)
        {
            await RepairReplayAsync(replay, request.OperationId, project: true, cancellationToken);
            return replay;
        }

        byte[] archive;
        try
        {
            if (string.IsNullOrWhiteSpace(request.Name) || request.ArchiveBase64 is null)
            {
                throw new LibraryException(400, "invalid_archive", "An archive and skill name are required.");
            }

            if (request.ArchiveBase64.Length > checked((options.MaximumTotalBytes * 4 / 3) + 16_384))
            {
                throw new LibraryException(413, "archive_limit", "The encoded archive exceeds the configured limit.");
            }

            archive = Convert.FromBase64String(request.ArchiveBase64);
        }
        catch (FormatException exception)
        {
            throw new LibraryException(400, "invalid_base64", "The archive is not valid base64 data.", exception);
        }

        PortableSkillSnapshot snapshot;
        try
        {
            await using var stream = new MemoryStream(archive, writable: false);
            snapshot = await PortableLibraryIngestor.ImportZipAsync(
                stream,
                request.Name,
                new SkillId(DeterministicGuid(request.OperationId, "skill")),
                new RevisionId(DeterministicGuid(request.OperationId, "revision")),
                limits: limits,
                cancellationToken: cancellationToken);
        }
        catch (PortableLibraryValidationException exception)
        {
            throw new LibraryException(400, "invalid_archive", exception.Message, exception);
        }

        return await StoreAndCreateAsync(
            snapshot,
            request.OperationId,
            request.Provenance,
            "archive-import",
            requestHash,
            cancellationToken);
    }

    public async Task<LibraryMutationResponse> ImportPathAsync(
        ImportSkillPathRequest request,
        CancellationToken cancellationToken)
    {
        EnsureOperationId(request.OperationId);
        var requestHash = LibraryContent.RequestHash("import-path", request);
        var replay = await mutations.ReplayAsync(request.OperationId, requestHash, cancellationToken);
        if (replay is not null)
        {
            await RepairReplayAsync(replay, request.OperationId, project: true, cancellationToken);
            return replay;
        }

        var approvedPath = ResolveApprovedPath(request.ApprovedPath);
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new LibraryException(400, "invalid_name", "A skill name is required.");
        }
        PortableSkillSnapshot snapshot;
        try
        {
            snapshot = await PortableLibraryIngestor.IngestDirectoryAsync(
                approvedPath,
                request.Name,
                new SkillId(DeterministicGuid(request.OperationId, "skill")),
                new RevisionId(DeterministicGuid(request.OperationId, "revision")),
                limits: limits,
                cancellationToken: cancellationToken);
        }
        catch (PortableLibraryValidationException exception)
        {
            throw new LibraryException(400, "invalid_directory", exception.Message, exception);
        }
        catch (DirectoryNotFoundException exception)
        {
            throw new LibraryException(404, "import_path_not_found", "The approved import directory was not found.", exception);
        }

        return await StoreAndCreateAsync(
            snapshot,
            request.OperationId,
            request.Provenance,
            "path-import",
            requestHash,
            cancellationToken);
    }

    public async Task<LibraryMutationResponse> ResolveConflictAsync(
        Guid conflictId,
        ResolveLibraryConflictRequest request,
        CancellationToken cancellationToken)
    {
        EnsureIds(request.OperationId, request.ExpectedBaseRevisionId);
        var requestHash = LibraryContent.RequestHash("resolve-conflict", new { conflictId, request });
        var replay = await mutations.ReplayAsync(request.OperationId, requestHash, cancellationToken);
        if (replay is not null)
        {
            await RepairReplayAsync(replay, request.OperationId, project: true, cancellationToken);
            return replay;
        }

        var conflict = await mutations.GetConflictAsync(conflictId, cancellationToken);
        if (!string.Equals(conflict.Status, "open", StringComparison.Ordinal))
        {
            throw new LibraryException(409, "conflict_resolved", "The conflict was already resolved.");
        }

        var sourceRevisionId = request.Resolution == LibraryConflictResolution.UseIncoming ||
            request.Resolution == LibraryConflictResolution.KeepBoth
            ? conflict.IncomingRevisionId
            : request.ExpectedBaseRevisionId;
        var sourceRevision = await repository.GetRevisionAsync(
            conflict.SkillId,
            sourceRevisionId,
            allowTombstone: true,
            cancellationToken);
        var resultSkillId = request.Resolution == LibraryConflictResolution.KeepBoth
            ? DeterministicGuid(request.OperationId, "skill")
            : conflict.SkillId;
        var name = request.Resolution == LibraryConflictResolution.KeepBoth
            ? request.NewSkillName
            : sourceRevision.Name;
        if (request.Resolution == LibraryConflictResolution.KeepBoth && string.IsNullOrWhiteSpace(name))
        {
            throw new LibraryException(400, "new_skill_name_required", "Keeping both versions requires a name for the new skill.");
        }

        PortableSkillSnapshot? resolved = null;
        PreparedLibraryRevision prepared;
        if (sourceRevision.IsTombstone)
        {
            var revisionId = DeterministicGuid(request.OperationId, "revision");
            var manifest = new SkillManifest(
                new SkillId(resultSkillId),
                new RevisionId(revisionId),
                name!,
                SkillScope.Shared,
                [],
                new RevisionId(revisionId));
            prepared = new(
                resultSkillId,
                revisionId,
                request.OperationId,
                name!,
                PortableManifestSerializer.Serialize(manifest),
                null,
                true,
                null,
                sourceRevision.Provenance,
                "conflict-resolution",
                timeProvider.GetUtcNow(),
                OwnsStorage: false);
        }
        else
        {
            var source = await storage.ReadAsync(conflict.SkillId, sourceRevision.RevisionId, cancellationToken);
            resolved = CreateSnapshot(
                new SkillId(resultSkillId),
                new RevisionId(DeterministicGuid(request.OperationId, "revision")),
                name!,
                source.Files,
                SkillScope.Shared,
                limits);
            var storageKey = await storage.PrepareAsync(resolved, request.OperationId, cancellationToken);
            prepared = Prepare(
                resolved,
                request.OperationId,
                storageKey,
                source.Frontmatter?.Description,
                sourceRevision.Provenance,
                "conflict-resolution");
        }

        var response = await mutations.ResolveConflictAsync(
            conflictId,
            conflict.SkillId,
            request.ExpectedBaseRevisionId,
            request.Resolution,
            prepared,
            requestHash,
            cancellationToken);
        if (resolved is null)
        {
            await projection.DeleteAsync(resultSkillId, request.OperationId, cancellationToken);
        }
        else
        {
            await CompleteStorageAsync(request.OperationId, cancellationToken);
            await projection.ApplyAsync(resolved, request.OperationId, cancellationToken);
        }

        return response;
    }

    private async Task<LibraryMutationResponse> StoreAndCreateAsync(
        PortableSkillSnapshot snapshot,
        Guid operationId,
        string? provenance,
        string source,
        string requestHash,
        CancellationToken cancellationToken)
    {
        var storageKey = await storage.PrepareAsync(snapshot, operationId, cancellationToken);
        var prepared = Prepare(
            snapshot,
            operationId,
            storageKey,
            snapshot.Frontmatter?.Description,
            provenance,
            source);
        var response = await mutations.CreateAsync(prepared, requestHash, cancellationToken);
        await CompleteStorageAsync(operationId, cancellationToken);
        if (response.Outcome == "published" &&
            !string.Equals(source, "external-directory", StringComparison.Ordinal))
        {
            await projection.ApplyAsync(snapshot, operationId, cancellationToken);
        }

        return response;
    }

    private async Task<LibraryMutationResponse> StoreAndPublishAsync(
        PortableSkillSnapshot snapshot,
        Guid operationId,
        Guid expectedBaseRevisionId,
        string? provenance,
        string source,
        string requestHash,
        string kind,
        CancellationToken cancellationToken)
    {
        var storageKey = await storage.PrepareAsync(snapshot, operationId, cancellationToken);
        var prepared = Prepare(
            snapshot,
            operationId,
            storageKey,
            snapshot.Frontmatter?.Description,
            provenance,
            source);
        var response = await mutations.PublishAsync(
            prepared,
            expectedBaseRevisionId,
            requestHash,
            kind,
            cancellationToken);
        await CompleteStorageAsync(operationId, cancellationToken);
        if (response.Outcome == "published" &&
            !string.Equals(source, "external-directory", StringComparison.Ordinal))
        {
            await projection.ApplyAsync(snapshot, operationId, cancellationToken);
        }

        return response;
    }

    private async Task CompleteStorageAsync(Guid operationId, CancellationToken cancellationToken)
    {
        await storage.MarkDatabaseCommittedAsync(operationId, cancellationToken);
        await storage.AcknowledgeAsync(operationId, cancellationToken);
        await mutations.AcknowledgeJournalAsync(operationId, cancellationToken);
    }

    private async Task RepairReplayAsync(
        LibraryMutationResponse replay,
        Guid operationId,
        bool project,
        CancellationToken cancellationToken)
    {
        if (replay.RevisionId is not { } revisionId)
        {
            return;
        }

        var revision = await repository.GetRevisionAsync(
            replay.SkillId,
            revisionId,
            allowTombstone: true,
            cancellationToken);
        if (revision.StorageKey is not null)
        {
            await CompleteStorageAsync(operationId, cancellationToken);
        }

        if (!project || replay.Outcome == "conflict")
        {
            return;
        }

        if (revision.IsTombstone)
        {
            await projection.DeleteAsync(replay.SkillId, operationId, cancellationToken);
            return;
        }

        var snapshot = await storage.ReadAsync(replay.SkillId, revisionId, cancellationToken);
        await projection.ApplyAsync(snapshot, operationId, cancellationToken);
    }

    private async Task<PortableSkillSnapshot> LoadSnapshotAsync(
        Guid skillId,
        Guid revisionId,
        CancellationToken cancellationToken)
    {
        var revision = await repository.GetRevisionAsync(
            skillId,
            revisionId,
            allowTombstone: false,
            cancellationToken);
        return await storage.ReadAsync(skillId, revision.RevisionId, cancellationToken);
    }

    private PreparedLibraryRevision Prepare(
        PortableSkillSnapshot snapshot,
        Guid operationId,
        string storageKey,
        string? description,
        string? provenance,
        string source) => new(
        snapshot.SkillId.Value,
        snapshot.RevisionId.Value,
        operationId,
        snapshot.Name,
        snapshot.ManifestJson,
        storageKey,
        false,
        description,
        provenance,
        source,
        timeProvider.GetUtcNow());

    private static PortableSkillSnapshot CreateSnapshot(
        SkillId skillId,
        RevisionId revisionId,
        string name,
        IEnumerable<PortableSkillFile> files,
        SkillScope scope,
        PortableLibraryLimits snapshotLimits)
    {
        try
        {
            return PortableSkillSnapshot.Create(
                skillId,
                revisionId,
                name,
                files,
                scope,
                snapshotLimits);
        }
        catch (PortableLibraryValidationException exception)
        {
            throw new LibraryException(400, "invalid_skill", exception.Message, exception);
        }
    }

    private string ResolveApprovedPath(string requestedPath)
    {
        if (string.IsNullOrWhiteSpace(requestedPath) || !Path.IsPathFullyQualified(requestedPath))
        {
            throw new LibraryException(400, "import_path_not_approved", "The import path must be absolute and inside a configured approved root.");
        }

        var candidate = Path.GetFullPath(requestedPath);
        foreach (var configuredRoot in options.ApprovedImportRoots)
        {
            var root = Path.GetFullPath(configuredRoot);
            var relative = Path.GetRelativePath(root, candidate);
            if (relative != ".." &&
                !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) &&
                !Path.IsPathFullyQualified(relative))
            {
                RejectReparsePath(root, candidate);
                return candidate;
            }
        }

        throw new LibraryException(403, "import_path_not_approved", "The import path is outside the configured approved roots.");
    }

    private static void RejectReparsePath(string root, string candidate)
    {
        var current = root;
        try
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                throw new LibraryException(403, "import_path_not_approved", "Approved import paths cannot cross a symlink or reparse point.");
            }

            var relative = Path.GetRelativePath(root, candidate);
            foreach (var segment in relative.Split(
                         [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                         StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, segment);
                if (Directory.Exists(current) &&
                    (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new LibraryException(403, "import_path_not_approved", "Approved import paths cannot cross a symlink or reparse point.");
                }
            }
        }
        catch (IOException exception)
        {
            throw new LibraryException(400, "import_path_unreadable", "The approved import path could not be inspected.", exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new LibraryException(403, "import_path_unreadable", "The approved import path is not readable.", exception);
        }
    }

    private static string GuessContentType(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.ToLowerInvariant() switch
        {
            ".md" => "text/markdown; charset=utf-8",
            ".txt" or ".json" or ".yaml" or ".yml" or ".js" or ".ts" or ".cs" or ".py" or ".sh" =>
                "text/plain; charset=utf-8",
            _ => "application/octet-stream",
        };
    }

    private static string SafeDownloadName(string name)
    {
        var builder = new StringBuilder(name.Length);
        foreach (var character in name)
        {
            builder.Append(char.IsLetterOrDigit(character) || character is '-' or '_' ? character : '-');
        }

        var result = builder.ToString().Trim('-');
        return result.Length == 0 ? "skill" : result;
    }

    private static void EnsureOperationId(Guid operationId)
    {
        if (operationId == Guid.Empty)
        {
            throw new LibraryException(400, "operation_id_required", "A non-empty operation ID is required.");
        }
    }

    private static void EnsureIds(Guid operationId, params Guid[] ids)
    {
        EnsureOperationId(operationId);
        if (ids.Any(static id => id == Guid.Empty))
        {
            throw new LibraryException(400, "revision_id_required", "A non-empty revision ID is required.");
        }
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
}
