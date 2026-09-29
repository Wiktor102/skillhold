using System.Text;
using System.Text.Json;
using Skillhold.Contracts;
using Skillhold.SyncCore;

namespace Skillhold.Agent;

internal sealed class WorkingTreeMaterializer(string stateRoot)
{
    internal sealed record PendingApply(string JournalPath, SkillId SkillId, RevisionId? RevisionId,
        RevisionId? PreviousRevisionId, RevisionId? ExpectedRetainedRevisionId,
        string DestinationPath, string RetainedPath, bool IsTombstone, bool? PreviousWasTombstone);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly string stagingRoot = Path.Combine(stateRoot, "apply-staging");
    private readonly string journalRoot = Path.Combine(stateRoot, "apply-journals");
    private readonly string retainedRoot = Path.Combine(stateRoot, "retained-working-trees");

    public async Task<IReadOnlyList<PendingApply>> RecoverAsync(CancellationToken cancellationToken)
    {
        EnsureRoots();
        var recovered = new List<PendingApply>();
        foreach (var journalPath in Directory.EnumerateFiles(journalRoot, "*.json").Order(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            ApplyJournal? journal;
            try
            {
                journal = JsonSerializer.Deserialize<ApplyJournal>(
                    await File.ReadAllTextAsync(journalPath, cancellationToken),
                    JsonOptions);
            }
            catch (JsonException)
            {
                journal = null;
            }

            if (journal is null)
            {
                File.Delete(journalPath);
                continue;
            }

            if (journal.Kind == "tombstone")
            {
                if (Directory.Exists(journal.DestinationPath) && !Directory.Exists(journal.RetainedPath))
                {
                    Directory.Move(journal.DestinationPath, journal.RetainedPath);
                }

                recovered.Add(new PendingApply(journalPath, new SkillId(journal.SkillId),
                    journal.RevisionId is { } deleted ? new RevisionId(deleted) : null,
                    journal.PreviousRevisionId is { } previous ? new RevisionId(previous) : null,
                    journal.ExpectedRetainedRevisionId is { } expected ? new RevisionId(expected) : null,
                    journal.DestinationPath, journal.RetainedPath, true, journal.PreviousWasTombstone));
                continue;
            }

            if (Directory.Exists(journal.StagePath) && Directory.Exists(journal.DestinationPath) &&
                !Directory.Exists(journal.RetainedPath))
            {
                Directory.Move(journal.DestinationPath, journal.RetainedPath);
            }
            if (!Directory.Exists(journal.DestinationPath) && Directory.Exists(journal.StagePath))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(journal.DestinationPath)!);
                Directory.Move(journal.StagePath, journal.DestinationPath);
            }

            if (Directory.Exists(journal.DestinationPath))
            {
                await WriteIdentityAsync(journal.DestinationPath, journal.SkillId, cancellationToken);
                if (Directory.Exists(journal.StagePath))
                {
                    Directory.Delete(journal.StagePath, recursive: true);
                }

                recovered.Add(new PendingApply(journalPath, new SkillId(journal.SkillId),
                    journal.RevisionId is { } revision ? new RevisionId(revision) : null,
                    journal.PreviousRevisionId is { } previous ? new RevisionId(previous) : null,
                    journal.ExpectedRetainedRevisionId is { } expected ? new RevisionId(expected) : null,
                    journal.DestinationPath, journal.RetainedPath, false, journal.PreviousWasTombstone));
            }
        }

        return recovered;
    }

    public async Task<string?> ApplyAsync(
        PortableSkillSnapshot snapshot,
        string destinationPath,
        CancellationToken cancellationToken,
        RevisionId? previousRevisionId = null,
        RevisionId? expectedRetainedRevisionId = null,
        bool previousWasTombstone = false)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        EnsureRoots();
        var operationId = Guid.NewGuid();
        var stagePath = Path.Combine(stagingRoot, operationId.ToString("N"));
        var retainedPath = Path.Combine(retainedRoot, $"{snapshot.SkillId}-{operationId:N}");
        var journalPath = Path.Combine(journalRoot, $"{operationId:N}.json");
        Directory.CreateDirectory(stagePath);
        foreach (var file in snapshot.Files)
        {
            var path = Path.Combine(stagePath, file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, file.GetContentCopy(), cancellationToken);
            if (!OperatingSystem.IsWindows() && file.IsExecutable)
            {
                var mode = File.GetUnixFileMode(path);
                File.SetUnixFileMode(path, mode | UnixFileMode.UserExecute);
            }
        }

        await WriteIdentityAsync(stagePath, snapshot.SkillId.Value, cancellationToken);
        var journal = new ApplyJournal(
            "apply",
            snapshot.SkillId.Value,
            snapshot.RevisionId.Value,
            stagePath,
            destinationPath,
            retainedPath,
            previousRevisionId?.Value,
            expectedRetainedRevisionId?.Value,
            previousWasTombstone);
        await WriteJournalAsync(journalPath, journal, cancellationToken);

        string? displacedPath = null;
        if (Directory.Exists(destinationPath))
        {
            Directory.CreateDirectory(retainedRoot);
            Directory.Move(destinationPath, retainedPath);
            displacedPath = retainedPath;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        Directory.Move(stagePath, destinationPath);
        return displacedPath;
    }

    public async Task<string?> ApplyTombstoneAsync(
        SkillId skillId,
        RevisionId revisionId,
        string destinationPath,
        CancellationToken cancellationToken,
        RevisionId? previousRevisionId = null,
        RevisionId? expectedRetainedRevisionId = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureRoots();
        var operationId = Guid.NewGuid();
        var retainedPath = Path.Combine(retainedRoot, $"{skillId}-deleted-{operationId:N}");
        var journalPath = Path.Combine(journalRoot, $"{operationId:N}.json");
        await WriteJournalAsync(
            journalPath,
            new ApplyJournal("tombstone", skillId.Value, revisionId.Value, string.Empty, destinationPath, retainedPath,
                previousRevisionId?.Value, expectedRetainedRevisionId?.Value),
            cancellationToken);
        if (Directory.Exists(destinationPath))
        {
            Directory.Move(destinationPath, retainedPath);
            return retainedPath;
        }
        return null;
    }

    public void Complete(SkillId skillId, RevisionId revisionId)
    {
        foreach (var path in Directory.EnumerateFiles(journalRoot, "*.json"))
        {
            var journal = JsonSerializer.Deserialize<ApplyJournal>(File.ReadAllText(path), JsonOptions);
            if (journal?.SkillId == skillId.Value && journal.RevisionId == revisionId.Value)
            {
                File.Delete(path);
            }
        }
    }

    public Task RestoreRetainedAsync(
        string destinationPath,
        string retainedPath,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Directory.Exists(retainedPath))
        {
            throw new DirectoryNotFoundException("The retained working tree is missing.");
        }

        if (Directory.Exists(destinationPath))
        {
            var remotePath = Path.Combine(retainedRoot, $"remote-displaced-{Guid.NewGuid():N}");
            Directory.Move(destinationPath, remotePath);
        }

        Directory.Move(retainedPath, destinationPath);
        return Task.CompletedTask;
    }

    public static async Task<SkillId?> ReadIdentityAsync(
        string workingDirectory,
        CancellationToken cancellationToken)
    {
        var path = Path.Combine(workingDirectory, ".skillhold", "identity");
        if (!File.Exists(path))
        {
            return null;
        }

        var text = (await File.ReadAllTextAsync(path, cancellationToken)).Trim();
        return Guid.TryParse(text, out var value) && value != Guid.Empty ? new SkillId(value) : null;
    }

    public static async Task WriteIdentityAsync(
        string workingDirectory,
        Guid skillId,
        CancellationToken cancellationToken)
    {
        var directory = Path.Combine(workingDirectory, ".skillhold");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "identity");
        await File.WriteAllTextAsync(path, skillId.ToString("D"), cancellationToken);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                directory,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    private static async Task WriteJournalAsync(
        string path,
        ApplyJournal journal,
        CancellationToken cancellationToken)
    {
        var temporary = $"{path}.tmp-{Guid.NewGuid():N}";
        try
        {
            await using (var stream = new FileStream(
                temporary,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                64 * 1024,
                FileOptions.SequentialScan | FileOptions.WriteThrough))
            {
                var content = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(journal, JsonOptions));
                await stream.WriteAsync(content, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    private void EnsureRoots()
    {
        Directory.CreateDirectory(stagingRoot);
        Directory.CreateDirectory(journalRoot);
        Directory.CreateDirectory(retainedRoot);
        if (!OperatingSystem.IsWindows())
        {
            var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            File.SetUnixFileMode(stagingRoot, mode);
            File.SetUnixFileMode(journalRoot, mode);
            File.SetUnixFileMode(retainedRoot, mode);
        }
    }

    private sealed record ApplyJournal(
        string Kind,
        Guid SkillId,
        Guid? RevisionId,
        string StagePath,
        string DestinationPath,
        string RetainedPath,
        Guid? PreviousRevisionId,
        Guid? ExpectedRetainedRevisionId = null,
        bool? PreviousWasTombstone = null);
}
