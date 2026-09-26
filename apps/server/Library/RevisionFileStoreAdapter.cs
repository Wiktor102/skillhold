using Skillhold.Contracts;
using Skillhold.SyncCore;

namespace Skillhold.Server.Library;

internal sealed class RevisionFileStoreAdapter(
    RevisionFileStore store,
    LibraryOptions options) : ILibraryRevisionStorage
{
    private readonly PortableLibraryLimits limits = new()
    {
        MaxFileCount = options.MaximumFileCount,
        MaxFileBytes = options.MaximumFileBytes,
        MaxTotalBytes = options.MaximumTotalBytes,
        MaxArchiveBytes = options.MaximumTotalBytes,
    };

    public async Task<string> PrepareAsync(
        PortableSkillSnapshot snapshot,
        Guid operationId,
        CancellationToken cancellationToken)
    {
        var request = new RevisionFileStoreRequest(
            snapshot.SkillId,
            snapshot.RevisionId,
            new OperationId(operationId),
            snapshot.Name,
            snapshot.Scope,
            snapshot.Files.Select(static file => new RevisionFileContent(
                file.RelativePath,
                file.Content,
                file.IsExecutable,
                file.Sha256)).ToArray(),
            snapshot.Manifest.Files);
        await store.StageAsync(request, cancellationToken);
        await store.PublishAsync(new OperationId(operationId), cancellationToken);
        return snapshot.RevisionId.ToString();
    }

    public async Task MarkDatabaseCommittedAsync(
        Guid operationId,
        CancellationToken cancellationToken) =>
        _ = await store.MarkDatabaseReadyAsync(new OperationId(operationId), cancellationToken);

    public async Task AcknowledgeAsync(
        Guid operationId,
        CancellationToken cancellationToken) =>
        _ = await store.AcknowledgeAsync(new OperationId(operationId), cancellationToken);

    public async Task<PortableSkillSnapshot> ReadAsync(
        Guid skillId,
        Guid revisionId,
        CancellationToken cancellationToken)
    {
        var stored = await store.GetRevisionAsync(
            new SkillId(skillId),
            new RevisionId(revisionId),
            cancellationToken) ?? throw new LibraryException(
                503,
                "revision_content_missing",
                "The revision metadata exists, but its immutable content is unavailable.");
        try
        {
            return PortableSkillSnapshot.Create(
                stored.Manifest.SkillId,
                stored.Manifest.RevisionId,
                stored.Manifest.Name,
                stored.Files.Select(file => new PortableSkillFile(
                    file.Manifest.RelativePath,
                    file.Content,
                    file.Manifest.IsExecutable,
                    limits)),
                stored.Manifest.Scope,
                limits);
        }
        catch (PortableLibraryValidationException exception)
        {
            throw new LibraryException(
                503,
                "revision_content_corrupt",
                "The stored revision failed manifest validation.",
                exception);
        }
    }
}
