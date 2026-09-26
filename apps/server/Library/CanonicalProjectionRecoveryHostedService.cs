namespace Skillhold.Server.Library;

internal sealed class CanonicalProjectionRecoveryHostedService(
    LibraryDatabase database,
    LibraryRepository repository,
    ILibraryRevisionStorage storage,
    CanonicalLibraryProjection projection,
    LibraryOptions options,
    ICanonicalLibraryWatcher watcher) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var rows = await ReadProjectionRowsAsync(cancellationToken);
        watcher.SeedPublishedIdentities(rows
            .Where(static row => !row.IsDeleted && row.DirectoryName is not null && row.ManifestHash is not null)
            .Select(static row => new CanonicalLibraryPublishedFolderIdentity(
                row.DirectoryName!,
                row.ManifestHash!,
                row.RevisionId)));

        var canonicalRootExists = Directory.Exists(options.CanonicalRoot);
        if (canonicalRootExists)
        {
            // Reconcile before repairing projections. Two scans satisfy the
            // watcher's missing-folder confirmation rule for deletions, while
            // a rename can be paired on the first scan. The watcher hosted
            // service starts after this service and then observes the updated
            // in-memory baseline.
            await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Startup, cancellationToken);
            await watcher.ReconcileNowAsync(CanonicalLibraryReconciliationReason.Startup, cancellationToken);
            rows = await ReadProjectionRowsAsync(cancellationToken);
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

            if (row.DirectoryName is not null &&
                canonicalRootExists &&
                !Directory.Exists(Path.Combine(options.CanonicalRoot, row.DirectoryName)))
            {
                // An identity with no projected folder is an offline filesystem
                // change unless reconciliation published it. Do not create it
                // here if the scan was invalid or publication needs a retry.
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

    private async Task<List<ProjectionRecoveryRow>> ReadProjectionRowsAsync(CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT s.skill_id, s.canonical_revision_id, s.is_deleted,
                   i.directory_name, i.last_manifest_hash
              FROM skills s
              LEFT JOIN canonical_identities i ON i.skill_id = s.skill_id;
            """;
        var rows = new List<ProjectionRecoveryRow>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add(new(
                    LibraryRepository.ReadGuid(reader, 0),
                    LibraryRepository.ReadGuid(reader, 1),
                    reader.GetInt64(2) != 0,
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4)));
            }
        }

        return rows;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private sealed record ProjectionRecoveryRow(
        Guid SkillId,
        Guid RevisionId,
        bool IsDeleted,
        string? DirectoryName,
        string? ManifestHash);
}
