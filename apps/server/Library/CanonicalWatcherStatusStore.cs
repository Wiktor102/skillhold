using Skillhold.Contracts.Transport;

namespace Skillhold.Server.Library;

internal sealed class CanonicalWatcherStatusStore(TimeProvider timeProvider)
{
    private readonly object gate = new();
    private LibraryWatcherStatusResponse status = new(
        "Starting",
        timeProvider.GetUtcNow(),
        null,
        null,
        [],
        "Canonical library reconciliation has not completed yet.");

    public void Update(CanonicalLibraryWatcherStatus next)
    {
        var mapped = new LibraryWatcherStatusResponse(
            next.State.ToString(),
            next.At,
            next.LastValidScanAt,
            next.LastPublishedChangeAt,
            next.Issues.Select(issue => new LibraryWatcherIssue(
                issue.Code,
                issue.RelativePath,
                issue.Message,
                issue.IsTransient)).ToArray(),
            next.Message);
        lock (gate)
        {
            status = mapped;
        }
    }

    public LibraryWatcherStatusResponse Get()
    {
        lock (gate)
        {
            return status with { Issues = status.Issues.ToArray() };
        }
    }
}
