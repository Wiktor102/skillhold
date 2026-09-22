using SkillSync.SyncCore;

namespace SkillSync.Server.Library;

internal interface ILibraryRevisionStorage
{
    Task<string> PrepareAsync(
        PortableSkillSnapshot snapshot,
        Guid operationId,
        CancellationToken cancellationToken);

    Task MarkDatabaseCommittedAsync(Guid operationId, CancellationToken cancellationToken);

    Task AcknowledgeAsync(Guid operationId, CancellationToken cancellationToken);

    Task<PortableSkillSnapshot> ReadAsync(
        Guid skillId,
        Guid revisionId,
        CancellationToken cancellationToken);
}
