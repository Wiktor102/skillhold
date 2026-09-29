using Skillhold.Contracts;

namespace Skillhold.SyncCore;

/// <summary>Options for a complete, stable working-tree scan.</summary>
public sealed record LocalSkillScannerOptions
{
    public PortableLibraryLimits Limits { get; init; } = PortableLibraryLimits.Default;

    /// <summary>
    /// Metadata created by Skillhold and the former SkillSync build is not skill
    /// content.  It is excluded by default and cannot be disabled by the shared
    /// synchronization scanner.
    /// </summary>
    public bool ExcludeSkillholdMetadata { get; init; } = true;

    internal void Validate()
    {
        Limits.Validate();
    }
}

public sealed record LocalSkillScanResult(
    PortableSkillSnapshot Snapshot,
    IReadOnlyList<string> ExcludedMetadataPaths);

/// <summary>
/// Indicates that a file changed during a working-tree scan. The caller can
/// retry the complete scan without treating the partial read as skill content.
/// </summary>
public sealed class LocalSkillScanChangedException(string relativePath)
    : IOException($"The file '{relativePath}' changed while it was being scanned.")
{
    public string RelativePath { get; } = relativePath;
}

/// <summary>
/// Produces a full immutable snapshot from one shared-skill working tree.  File
/// watcher events are hints; this scanner always walks the complete tree.
/// </summary>
public sealed class LocalSkillScanner
{
    private readonly LocalSkillScannerOptions options;

    public LocalSkillScanner(LocalSkillScannerOptions? options = null)
    {
        this.options = options ?? new LocalSkillScannerOptions();
        this.options.Validate();
    }

    public PortableSkillSnapshot Scan(
        string workingDirectory,
        SkillId skillId,
        string? name = null,
        RevisionId? revisionId = null)
    {
        return ScanDetailed(workingDirectory, skillId, name, revisionId).Snapshot;
    }

    public LocalSkillScanResult ScanDetailed(
        string workingDirectory,
        SkillId skillId,
        string? name = null,
        RevisionId? revisionId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);
        if (skillId.Value == Guid.Empty)
        {
            throw new ArgumentException("A stable skill ID is required.", nameof(skillId));
        }

        var root = Path.GetFullPath(workingDirectory);
        if (!Directory.Exists(root))
        {
            throw new DirectoryNotFoundException($"The skill directory '{workingDirectory}' does not exist.");
        }

        RejectReparsePoint(root, root);
        var files = new List<PortableSkillFile>();
        var excluded = new List<string>();
        var pendingDirectories = new Stack<string>();
        pendingDirectories.Push(root);
        long totalBytes = 0;

        while (pendingDirectories.Count > 0)
        {
            var currentDirectory = pendingDirectories.Pop();
            var entries = Directory
                .EnumerateFileSystemEntries(currentDirectory)
                .Order(StringComparer.Ordinal)
                .ToArray();

            foreach (var entry in entries)
            {
                var fullEntryPath = Path.GetFullPath(entry);
                EnsureWithinRoot(root, fullEntryPath);
                var relativePath = ToPortableRelativePath(root, fullEntryPath);
                var attributes = File.GetAttributes(fullEntryPath);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new PortableLibraryValidationException(
                        PortableLibraryErrorCode.Symlink,
                        $"Reparse points and symbolic links are not permitted: '{relativePath}'.",
                        relativePath);
                }

                if (options.ExcludeSkillholdMetadata && IsSkillholdMetadata(relativePath))
                {
                    excluded.Add(relativePath);
                    continue;
                }

                if ((attributes & FileAttributes.Directory) != 0)
                {
                    pendingDirectories.Push(fullEntryPath);
                    continue;
                }

                if (files.Count >= options.Limits.MaxFileCount)
                {
                    throw new PortableLibraryLimitException(
                        $"The directory contains more than the {options.Limits.MaxFileCount}-file limit.");
                }

                var fileInfo = new FileInfo(fullEntryPath);
                if (fileInfo.Length < 0 || fileInfo.Length > options.Limits.MaxFileBytes)
                {
                    throw new PortableLibraryLimitException(
                        $"The file '{relativePath}' exceeds the {options.Limits.MaxFileBytes}-byte limit.",
                        relativePath);
                }

                if (fileInfo.Length > options.Limits.MaxTotalBytes - totalBytes)
                {
                    throw new PortableLibraryLimitException(
                        $"The directory exceeds the {options.Limits.MaxTotalBytes}-byte total limit.",
                        relativePath);
                }

                var content = ReadFileStable(fullEntryPath, fileInfo, relativePath);
                totalBytes = checked(totalBytes + content.LongLength);
                var executable = ReadExecutableBit(
                    fullEntryPath,
                    relativePath,
                    options.Limits.ExecutableBitPolicy);
                files.Add(new PortableSkillFile(relativePath, content, executable, options.Limits));
            }
        }

        var snapshot = PortableSkillSnapshot.Create(
            skillId,
            revisionId ?? RevisionId.New(),
            name ?? new DirectoryInfo(root).Name,
            files,
            SkillScope.Shared,
            options.Limits);
        return new LocalSkillScanResult(snapshot, Array.AsReadOnly(excluded.ToArray()));
    }

    public Task<PortableSkillSnapshot> ScanAsync(
        string workingDirectory,
        SkillId skillId,
        string? name = null,
        RevisionId? revisionId = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.Run(
            () => Scan(workingDirectory, skillId, name, revisionId),
            cancellationToken);
    }

    public Task<LocalSkillScanResult> ScanDetailedAsync(
        string workingDirectory,
        SkillId skillId,
        string? name = null,
        RevisionId? revisionId = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.Run(
            () => ScanDetailed(workingDirectory, skillId, name, revisionId),
            cancellationToken);
    }

    private static byte[] ReadFileStable(
        string path,
        FileInfo before,
        string relativePath)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 64 * 1024,
            options: FileOptions.SequentialScan);
        using var content = new MemoryStream(before.Length is > 0 and <= int.MaxValue
            ? (int)before.Length
            : 0);
        var buffer = new byte[64 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (content.Length > before.Length - read)
            {
                throw new LocalSkillScanChangedException(relativePath);
            }

            content.Write(buffer, 0, read);
        }

        var after = new FileInfo(path);
        if (stream.Length != before.Length || after.Length != before.Length ||
            after.LastWriteTimeUtc != before.LastWriteTimeUtc)
        {
            throw new LocalSkillScanChangedException(relativePath);
        }

        return content.ToArray();
    }

    private static bool IsSkillholdMetadata(string relativePath)
    {
        foreach (var segment in relativePath.Split('/'))
        {
            if (string.Equals(segment, ".skillhold", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(segment, ".skillsync", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(segment, ".skillhold-manifest.json", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(segment, ".skillsync-manifest.json", StringComparison.OrdinalIgnoreCase) ||
                segment.StartsWith(".skillhold-tmp-", StringComparison.OrdinalIgnoreCase) ||
                segment.StartsWith(".skillsync-tmp-", StringComparison.OrdinalIgnoreCase) ||
                segment.StartsWith(".skillhold-journal-", StringComparison.OrdinalIgnoreCase) ||
                segment.StartsWith(".skillsync-journal-", StringComparison.OrdinalIgnoreCase) ||
                segment.StartsWith(".skillhold-snapshot-", StringComparison.OrdinalIgnoreCase) ||
                segment.StartsWith(".skillsync-snapshot-", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(segment, ".skillhold-staging", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(segment, ".skillsync-staging", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(segment, ".skillhold-journals", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(segment, ".skillsync-journals", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private string ToPortableRelativePath(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return PortablePath.NormalizeAndValidate(relative, options.Limits);
    }

    private static void EnsureWithinRoot(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        if (relative == ".." ||
            relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new PortableLibraryValidationException(
                PortableLibraryErrorCode.Symlink,
                "A source entry escapes the approved directory root.",
                path);
        }
    }

    private static void RejectReparsePoint(string path, string root)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
        {
            throw new PortableLibraryValidationException(
                PortableLibraryErrorCode.Symlink,
                "The approved directory root cannot be a symbolic link or reparse point.",
                root);
        }
    }

    private static bool ReadExecutableBit(
        string path,
        string relativePath,
        ExecutableBitPolicy policy)
    {
        if (OperatingSystem.IsWindows())
        {
            return ApplyExecutablePolicy(false, false, relativePath, policy);
        }

        try
        {
            var mode = File.GetUnixFileMode(path);
            return ApplyExecutablePolicy(
                available: true,
                (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0,
                relativePath,
                policy);
        }
        catch (PlatformNotSupportedException)
        {
            return ApplyExecutablePolicy(false, false, relativePath, policy);
        }
        catch (NotSupportedException)
        {
            return ApplyExecutablePolicy(false, false, relativePath, policy);
        }
        catch (UnauthorizedAccessException)
        {
            return ApplyExecutablePolicy(false, false, relativePath, policy);
        }
        catch (IOException)
        {
            return ApplyExecutablePolicy(false, false, relativePath, policy);
        }
    }

    private static bool ApplyExecutablePolicy(
        bool available,
        bool executable,
        string relativePath,
        ExecutableBitPolicy policy) =>
        policy switch
        {
            ExecutableBitPolicy.Ignore => false,
            ExecutableBitPolicy.PreserveWhenAvailable => available && executable,
            ExecutableBitPolicy.Require when available => executable,
            ExecutableBitPolicy.Require => throw new ExecutableMetadataUnavailableException(relativePath),
            _ => throw new ArgumentOutOfRangeException(nameof(policy)),
        };
}
