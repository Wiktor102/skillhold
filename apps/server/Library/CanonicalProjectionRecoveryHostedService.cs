namespace SkillSync.Server.Library;

internal sealed class CanonicalProjectionRecoveryHostedService(
    LibraryDatabase database,
    LibraryRepository repository,
    ILibraryRevisionStorage storage,
    CanonicalLibraryProjection projection) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT skill_id, canonical_revision_id, is_deleted FROM skills;";
        var rows = new List<(Guid SkillId, Guid RevisionId, bool IsDeleted)>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add((
                    LibraryRepository.ReadGuid(reader, 0),
                    LibraryRepository.ReadGuid(reader, 1),
                    reader.GetInt64(2) != 0));
            }
        }

        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var recoveryOperationId = Guid.NewGuid();
            if (row.IsDeleted)
            {
                await projection.DeleteAsync(row.SkillId, recoveryOperationId, cancellationToken);
                continue;
            }

            _ = await repository.GetRevisionAsync(
                row.SkillId,
                row.RevisionId,
                allowTombstone: false,
                cancellationToken);
            var snapshot = await storage.ReadAsync(row.SkillId, row.RevisionId, cancellationToken);
            await projection.ApplyAsync(snapshot, recoveryOperationId, cancellationToken);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
