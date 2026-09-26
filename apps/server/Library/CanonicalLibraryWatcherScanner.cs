using System.Security.Cryptography;
using System.Text;

namespace Skillhold.Server.Library;

internal sealed class CanonicalLibraryFolderScanner
{
    private readonly CanonicalLibraryWatcherOptions options;

    public CanonicalLibraryFolderScanner(string rootPath, CanonicalLibraryWatcherOptions options)
    {
        RootPath = rootPath;
        this.options = options;
    }

    public string RootPath { get; }

    public async Task<CanonicalLibraryScanAttempt> ScanAsync(CancellationToken cancellationToken)
    {
        var folders = new Dictionary<string, CanonicalLibraryFolderSnapshot>(StringComparer.Ordinal);
        var blockedFolders = new HashSet<string>(StringComparer.Ordinal);
        var issues = new List<CanonicalLibraryScanIssue>();
        var fileCount = 0;
        var totalBytes = 0L;

        try
        {
            if (!Directory.Exists(RootPath))
            {
                if (!options.CreateRootIfMissing)
                {
                    issues.Add(new(
                        "root_missing",
                        null,
                        $"The canonical root '{RootPath}' does not exist.",
                        IsTransient: false));
                }
                else
                {
                    Directory.CreateDirectory(RootPath);
                }
            }

            if (issues.Count == 0)
            {
                var rootAttributes = File.GetAttributes(RootPath);
                if ((rootAttributes & FileAttributes.ReparsePoint) != 0)
                {
                    issues.Add(new(
                        "root_reparse_point",
                        null,
                        "The canonical root is a symlink or reparse point; use a real directory.",
                        IsTransient: false));
                }
                else
                {
                    ScanRootEntries(
                        folders,
                        blockedFolders,
                        issues,
                        ref fileCount,
                        ref totalBytes,
                        cancellationToken);
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (IsFilesystemException(exception))
        {
            issues.Add(new(
                "root_scan_failed",
                null,
                "The canonical root could not be scanned. Check that it exists and is readable.",
                IsTransient: true));
        }

        var fingerprint = CanonicalLibraryFingerprint.ForScan(folders.Values, issues);
        await Task.CompletedTask.ConfigureAwait(false);
        return new(folders, blockedFolders, issues, fingerprint);
    }

    private void ScanRootEntries(
        Dictionary<string, CanonicalLibraryFolderSnapshot> folders,
        HashSet<string> blockedFolders,
        List<CanonicalLibraryScanIssue> issues,
        ref int fileCount,
        ref long totalBytes,
        CancellationToken cancellationToken)
    {
        var entries = GetEntries(RootPath, null, issues);
        var childKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Path.GetFileName(entry);
            if (string.IsNullOrEmpty(name))
            {
                continue;
            }

            var key = CanonicalLibraryPathRules.CollisionKey(name);
            if (!childKeys.Add(key))
            {
                issues.Add(new(
                    "path_collision",
                    name,
                    "Two canonical entries collide under case-insensitive Unicode normalization.",
                    IsTransient: false));
                if (Directory.Exists(entry))
                {
                    blockedFolders.Add(name);
                }

                continue;
            }

            if (!CanonicalLibraryPathRules.IsSafeSegment(name, out var segmentError))
            {
                issues.Add(new("unsafe_path", name, segmentError!, IsTransient: false));
                blockedFolders.Add(name);

                continue;
            }

            var attributes = TryGetAttributes(entry, issues, name);
            if (attributes is null)
            {
                blockedFolders.Add(name);
                continue;
            }

            if ((attributes.Value & FileAttributes.ReparsePoint) != 0)
            {
                issues.Add(new(
                    "reparse_point",
                    name,
                    "Symlinks and reparse points are not allowed in the canonical library.",
                    IsTransient: false));
                blockedFolders.Add(name);

                continue;
            }

            if ((attributes.Value & FileAttributes.Directory) == 0)
            {
                issues.Add(new(
                    "root_file_not_allowed",
                    name,
                    "Canonical library entries must be complete skill folders, not root-level files.",
                    IsTransient: false));
                blockedFolders.Add(name);
                continue;
            }

            var folder = ScanFolder(
                entry,
                name,
                issues,
                ref fileCount,
                ref totalBytes,
                cancellationToken);
            if (folder is null)
            {
                blockedFolders.Add(name);
            }
            else
            {
                folders[name] = folder;
            }
        }
    }

    private CanonicalLibraryFolderSnapshot? ScanFolder(
        string absolutePath,
        string relativePath,
        List<CanonicalLibraryScanIssue> issues,
        ref int fileCount,
        ref long totalBytes,
        CancellationToken cancellationToken)
    {
        var files = new List<CanonicalLibraryFileSnapshot>();
        var collisionKeys = new HashSet<string>(StringComparer.Ordinal);
        var folderIssueCount = issues.Count;
        ScanDirectory(
            absolutePath,
            relativePath,
            relativePath,
            files,
            collisionKeys,
            issues,
            ref fileCount,
            ref totalBytes,
            cancellationToken);

        var hasFolderIssue = issues
            .Skip(folderIssueCount)
            .Any(issue => issue.RelativePath is null ||
                          issue.RelativePath.Equals(relativePath, StringComparison.Ordinal) ||
                          issue.RelativePath.StartsWith(relativePath + "/", StringComparison.Ordinal));
        if (hasFolderIssue)
        {
            return null;
        }

        return CanonicalLibraryFolderSnapshot.Create(relativePath, files);
    }

    private void ScanDirectory(
        string absolutePath,
        string relativeDirectory,
        string folderPath,
        List<CanonicalLibraryFileSnapshot> files,
        HashSet<string> collisionKeys,
        List<CanonicalLibraryScanIssue> issues,
        ref int fileCount,
        ref long totalBytes,
        CancellationToken cancellationToken)
    {
        var entries = GetEntries(absolutePath, folderPath, issues);
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Path.GetFileName(entry);
            if (string.IsNullOrEmpty(name))
            {
                continue;
            }

            if (!CanonicalLibraryPathRules.IsSafeSegment(name, out var segmentError))
            {
                issues.Add(new(
                    "unsafe_path",
                    Combine(relativeDirectory, name),
                    segmentError!,
                    IsTransient: false));
                continue;
            }

            var relativeEntry = Combine(relativeDirectory, name);
            var collisionKey = CanonicalLibraryPathRules.CollisionKey(relativeEntry);
            if (!collisionKeys.Add(collisionKey))
            {
                issues.Add(new(
                    "path_collision",
                    relativeEntry,
                    "Two canonical entries collide under case-insensitive Unicode normalization.",
                    IsTransient: false));
                continue;
            }

            var attributes = TryGetAttributes(entry, issues, relativeEntry);
            if (attributes is null)
            {
                continue;
            }

            if ((attributes.Value & FileAttributes.ReparsePoint) != 0)
            {
                issues.Add(new(
                    "reparse_point",
                    relativeEntry,
                    "Symlinks and reparse points are not allowed in the canonical library.",
                    IsTransient: false));
                continue;
            }

            if ((attributes.Value & FileAttributes.Directory) != 0)
            {
                ScanDirectory(
                    entry,
                    relativeEntry,
                    folderPath,
                    files,
                    collisionKeys,
                    issues,
                    ref fileCount,
                    ref totalBytes,
                    cancellationToken);
                continue;
            }

            if (fileCount >= options.MaximumFileCount)
            {
                issues.Add(new(
                    "file_count_limit",
                    folderPath,
                    $"The canonical library exceeds the {options.MaximumFileCount} file limit.",
                    IsTransient: false));
                return;
            }

            var snapshot = ReadFile(
                entry,
                relativeEntry,
                attributes.Value,
                issues,
                relativeEntry,
                cancellationToken);
            if (snapshot is null)
            {
                continue;
            }

            if (snapshot.SizeBytes > options.MaximumFileBytes)
            {
                issues.Add(new(
                    "file_size_limit",
                    relativeEntry,
                    $"The file exceeds the {options.MaximumFileBytes} byte limit.",
                    IsTransient: false));
                continue;
            }

            if (totalBytes > options.MaximumTotalBytes - snapshot.SizeBytes)
            {
                issues.Add(new(
                    "total_size_limit",
                    folderPath,
                    $"The canonical library exceeds the {options.MaximumTotalBytes} byte limit.",
                    IsTransient: false));
                return;
            }

            files.Add(snapshot);
            fileCount++;
            totalBytes += snapshot.SizeBytes;
        }
    }

    private CanonicalLibraryFileSnapshot? ReadFile(
        string absolutePath,
        string relativePath,
        FileAttributes attributes,
        List<CanonicalLibraryScanIssue> issues,
        string issuePath,
        CancellationToken cancellationToken)
    {
        try
        {
            var infoBefore = new FileInfo(absolutePath);
            var lengthBefore = infoBefore.Length;
            if (lengthBefore > options.MaximumFileBytes)
            {
                return new(
                    relativePath,
                    Convert.ToHexString(SHA256.HashData(Array.Empty<byte>())).ToLowerInvariant(),
                    lengthBefore,
                    IsExecutable(absolutePath, attributes),
                    []);
            }

            byte[] content;
            using (var stream = new FileStream(
                       absolutePath,
                       new FileStreamOptions
                       {
                           Mode = FileMode.Open,
                           Access = FileAccess.Read,
                           Share = FileShare.ReadWrite | FileShare.Delete,
                           Options = FileOptions.SequentialScan,
                       }))
            {
                using var buffer = new MemoryStream(lengthBefore > int.MaxValue ? 0 : (int)lengthBefore);
                stream.CopyTo(buffer);
                content = buffer.ToArray();
            }

            cancellationToken.ThrowIfCancellationRequested();
            var infoAfter = new FileInfo(absolutePath);
            if (infoAfter.Length != lengthBefore ||
                infoAfter.LastWriteTimeUtc != infoBefore.LastWriteTimeUtc)
            {
                issues.Add(new(
                    "file_changed_during_scan",
                    issuePath,
                    "The file changed while it was being read; no partial revision was published.",
                    IsTransient: true));
                return null;
            }

            var hash = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
            return new(
                relativePath,
                hash,
                content.LongLength,
                IsExecutable(absolutePath, attributes),
                content);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (IsFilesystemException(exception))
        {
            issues.Add(new(
                "file_read_failed",
                issuePath,
                "The file could not be read completely; the last published revision was retained.",
                IsTransient: true));
            return null;
        }
    }

    private static bool IsExecutable(string path, FileAttributes attributes)
    {
        if (OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            var mode = File.GetUnixFileMode(path);
            return (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
        }
        catch (Exception exception) when (exception is PlatformNotSupportedException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static FileAttributes? TryGetAttributes(
        string path,
        List<CanonicalLibraryScanIssue> issues,
        string relativePath)
    {
        try
        {
            return File.GetAttributes(path);
        }
        catch (Exception exception) when (IsFilesystemException(exception))
        {
            issues.Add(new(
                "entry_unavailable",
                relativePath,
                "The canonical entry disappeared or could not be inspected; reconciliation will retry.",
                IsTransient: true));
            return null;
        }
    }

    private static string[] GetEntries(
        string path,
        string? relativePath,
        List<CanonicalLibraryScanIssue> issues)
    {
        try
        {
            return Directory.EnumerateFileSystemEntries(path)
                .OrderBy(static item => Path.GetFileName(item), StringComparer.Ordinal)
                .ThenBy(static item => item, StringComparer.Ordinal)
                .ToArray();
        }
        catch (Exception exception) when (IsFilesystemException(exception))
        {
            issues.Add(new(
                "directory_unavailable",
                relativePath,
                "The canonical directory could not be enumerated; the last published revision was retained.",
                IsTransient: true));
            return [];
        }
    }

    private static string Combine(string directory, string entry) =>
        string.IsNullOrEmpty(directory) ? CanonicalLibraryPath.Normalize(entry) : $"{directory}/{entry}";

    private static bool IsFilesystemException(Exception exception) =>
        exception is IOException or
        UnauthorizedAccessException or
        DirectoryNotFoundException or
        FileNotFoundException or
        PathTooLongException or
        NotSupportedException or
        ArgumentException;
}

internal sealed record CanonicalLibraryScanAttempt(
    IReadOnlyDictionary<string, CanonicalLibraryFolderSnapshot> Folders,
    IReadOnlySet<string> BlockedFolderPaths,
    IReadOnlyList<CanonicalLibraryScanIssue> Issues,
    string Fingerprint);

internal static class CanonicalLibraryPathRules
{
    public static bool IsSafeSegment(string segment, out string? error)
    {
        if (segment is "." or "..")
        {
            error = "Dot path segments are not allowed.";
            return false;
        }

        if (segment.Length == 0 || segment.EndsWith(' ') || segment.EndsWith('.'))
        {
            error = "Names may not be empty or end with a space or dot on portable paths.";
            return false;
        }

        if (segment.Any(static character => character < 0x20 || character == ':' || character == '\0'))
        {
            error = "Names may not contain controls or alternate-data-stream syntax.";
            return false;
        }

        var stem = segment.Split('.', 2)[0].ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" ||
            (stem.Length == 4 &&
             (stem.StartsWith("COM", StringComparison.Ordinal) ||
              stem.StartsWith("LPT", StringComparison.Ordinal)) &&
             stem[3] is >= '1' and <= '9'))
        {
            error = "Windows reserved device names are not allowed.";
            return false;
        }

        error = null;
        return true;
    }

    public static string CollisionKey(string path) =>
        path.Normalize(NormalizationForm.FormC).ToUpperInvariant();
}
