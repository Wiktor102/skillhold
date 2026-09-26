namespace Skillhold.SyncCore;

/// <summary>
/// The failure categories used by the portable library validator.  The category is
/// deliberately stable so a server can turn a validation failure into an actionable
/// API error without parsing exception text.
/// </summary>
public enum PortableLibraryErrorCode
{
    InvalidName,
    InvalidPath,
    AbsolutePath,
    Traversal,
    ReservedName,
    UnsafeCharacter,
    AlternateDataStream,
    PathTooLong,
    DuplicatePath,
    Collision,
    Symlink,
    UnsupportedFileType,
    LimitExceeded,
    InvalidArchive,
    ArchiveEntry,
    ExecutableMetadataUnavailable,
    InvalidFrontmatter,
}

/// <summary>
/// A validation failure raised before a candidate library revision is published.
/// </summary>
public class PortableLibraryValidationException : Exception
{
    public PortableLibraryValidationException(
        PortableLibraryErrorCode code,
        string message,
        string? path = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
        Path = path;
    }

    public PortableLibraryErrorCode Code { get; }

    public string? Path { get; }
}

/// <summary>
/// Raised when a path is not representable by the cross-platform skill format.
/// </summary>
public sealed class PortablePathException : PortableLibraryValidationException
{
    public PortablePathException(
        PortableLibraryErrorCode code,
        string message,
        string path)
        : base(code, message, path)
    {
    }

    public PortablePathException(
        PortableLibraryErrorCode code,
        string message,
        string path,
        Exception innerException)
        : base(code, message, path, innerException)
    {
    }
}

/// <summary>
/// Raised when an input exceeds an explicit portable library limit.
/// </summary>
public sealed class PortableLibraryLimitException : PortableLibraryValidationException
{
    public PortableLibraryLimitException(string message, string? path = null)
        : base(PortableLibraryErrorCode.LimitExceeded, message, path)
    {
    }
}

/// <summary>
/// Raised when executable metadata cannot be represented under the selected policy.
/// </summary>
public sealed class ExecutableMetadataUnavailableException : PortableLibraryValidationException
{
    public ExecutableMetadataUnavailableException(string? path = null)
        : base(
            PortableLibraryErrorCode.ExecutableMetadataUnavailable,
            "The source does not expose a portable executable-bit value.",
            path)
    {
    }
}

/// <summary>
/// Limits applied before a complete skill snapshot can be materialized.
/// </summary>
public sealed record PortableLibraryLimits
{
    /// <summary>Maximum number of regular files in one snapshot.</summary>
    public int MaxFileCount { get; init; } = 2_000;

    /// <summary>Maximum bytes in one regular file.</summary>
    public long MaxFileBytes { get; init; } = 16L * 1024 * 1024;

    /// <summary>Maximum bytes across all regular files in one snapshot.</summary>
    public long MaxTotalBytes { get; init; } = 64L * 1024 * 1024;

    /// <summary>Maximum UTF-8 bytes in one portable relative path.</summary>
    public int MaxPathBytes { get; init; } = 4_096;

    /// <summary>Maximum UTF-8 bytes in one portable path segment.</summary>
    public int MaxSegmentBytes { get; init; } = 255;

    /// <summary>Maximum bytes read from an archive, including compressed bytes.</summary>
    public long MaxArchiveBytes { get; init; } = 128L * 1024 * 1024;

    /// <summary>Maximum bytes accepted for frontmatter parsing.</summary>
    public int MaxFrontmatterBytes { get; init; } = 256 * 1024;

    /// <summary>
    /// Controls whether execute bits are retained when the source exposes them.
    /// </summary>
    public ExecutableBitPolicy ExecutableBitPolicy { get; init; } = ExecutableBitPolicy.PreserveWhenAvailable;

    public static PortableLibraryLimits Default { get; } = new();

    public void Validate()
    {
        if (MaxFileCount is < 1 or > 1_000_000)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxFileCount));
        }

        if (MaxFileBytes is < 1 or > 16L * 1024 * 1024 * 1024)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxFileBytes));
        }

        if (MaxTotalBytes < MaxFileBytes || MaxTotalBytes > 64L * 1024 * 1024 * 1024)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxTotalBytes));
        }

        if (MaxPathBytes is < 1 or > 32 * 1024)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxPathBytes));
        }

        if (MaxSegmentBytes is < 1 or > 32 * 1024)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxSegmentBytes));
        }

        if (MaxArchiveBytes is < 1 or > 64L * 1024 * 1024 * 1024)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxArchiveBytes));
        }

        if (MaxFrontmatterBytes is < 1 or > 16 * 1024 * 1024)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxFrontmatterBytes));
        }

        if (!Enum.IsDefined(ExecutableBitPolicy))
        {
            throw new ArgumentOutOfRangeException(nameof(ExecutableBitPolicy));
        }
    }
}

/// <summary>
/// Policy for mapping source execute metadata into a portable manifest.
/// </summary>
public enum ExecutableBitPolicy
{
    /// <summary>Retain execute bits when the source format exposes them; otherwise use false.</summary>
    PreserveWhenAvailable,

    /// <summary>Always publish files as non-executable.</summary>
    Ignore,

    /// <summary>Fail if the source format cannot expose execute metadata.</summary>
    Require,
}
