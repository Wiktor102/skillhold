namespace SkillSync.Server.Library;

public sealed class LibraryOptions
{
    public required string ConnectionString { get; init; }

    public required string StoreRoot { get; init; }

    public required string CanonicalRoot { get; init; }

    public IReadOnlyList<string> ApprovedImportRoots { get; init; } = [];

    public int MaximumFileCount { get; init; } = 2_000;

    public long MaximumFileBytes { get; init; } = 16 * 1024 * 1024;

    public long MaximumTotalBytes { get; init; } = 64 * 1024 * 1024;

    public TimeSpan ReconciliationInterval { get; init; } = TimeSpan.FromSeconds(30);

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(ConnectionString))
        {
            throw new InvalidOperationException("The library database connection string is required.");
        }

        if (string.IsNullOrWhiteSpace(StoreRoot) || string.IsNullOrWhiteSpace(CanonicalRoot))
        {
            throw new InvalidOperationException("Library store and canonical roots are required.");
        }

        if (MaximumFileCount is < 1 or > 100_000 ||
            MaximumFileBytes is < 1 or > 1024L * 1024 * 1024 ||
            MaximumTotalBytes < MaximumFileBytes ||
            MaximumTotalBytes > 4L * 1024 * 1024 * 1024)
        {
            throw new InvalidOperationException("Library content limits are invalid.");
        }

        if (ReconciliationInterval < TimeSpan.FromSeconds(1))
        {
            throw new InvalidOperationException("The library reconciliation interval must be at least one second.");
        }
    }
}

public sealed class LibraryException(
    int statusCode,
    string code,
    string message,
    Exception? innerException = null) : Exception(message, innerException)
{
    public int StatusCode { get; } = statusCode;

    public string Code { get; } = code;
}
