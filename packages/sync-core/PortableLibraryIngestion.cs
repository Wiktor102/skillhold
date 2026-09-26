using System.IO.Compression;
using System.Text;
using Skillhold.Contracts;

namespace Skillhold.SyncCore;

/// <summary>
/// Complete, non-executing ingestion of directories and ZIP archives.
/// </summary>
public static class PortableLibraryIngestor
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private const uint UnixFileTypeMask = 0xF000;
    private const uint UnixRegularFile = 0x8000;
    private const uint UnixDirectory = 0x4000;
    private const uint UnixSymlink = 0xA000;

    public static PortableSkillSnapshot IngestDirectory(
        string directoryPath,
        string? name = null,
        SkillId? skillId = null,
        RevisionId? revisionId = null,
        SkillScope scope = SkillScope.Shared,
        PortableLibraryLimits? limits = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        limits ??= PortableLibraryLimits.Default;
        limits.Validate();

        var root = Path.GetFullPath(directoryPath);
        if (!Directory.Exists(root))
        {
            throw new DirectoryNotFoundException($"The skill directory '{directoryPath}' does not exist.");
        }

        RejectReparsePoint(root, root);
        var rootName = name ?? new DirectoryInfo(root).Name;
        var files = new List<PortableSkillFile>();
        var pendingDirectories = new Stack<string>();
        pendingDirectories.Push(root);
        long totalBytes = 0;

        while (pendingDirectories.Count > 0)
        {
            var currentDirectory = pendingDirectories.Pop();
            var entries = Directory
                .EnumerateFileSystemEntries(currentDirectory)
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToArray();

            foreach (var entry in entries)
            {
                var fullEntryPath = Path.GetFullPath(entry);
                EnsureWithinRoot(root, fullEntryPath);
                var relativePath = ToPortableRelativePath(root, fullEntryPath, limits);
                var attributes = File.GetAttributes(fullEntryPath);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new PortableLibraryValidationException(
                        PortableLibraryErrorCode.Symlink,
                        $"Reparse points and symbolic links are not permitted: '{relativePath}'.",
                        relativePath);
                }

                if ((attributes & FileAttributes.Directory) != 0)
                {
                    pendingDirectories.Push(fullEntryPath);
                    continue;
                }

                if (files.Count >= limits.MaxFileCount)
                {
                    throw new PortableLibraryLimitException(
                        $"The directory contains more than the {limits.MaxFileCount}-file limit.");
                }

                var fileInfo = new FileInfo(fullEntryPath);
                if (fileInfo.Length < 0 || fileInfo.Length > limits.MaxFileBytes)
                {
                    throw new PortableLibraryLimitException(
                        $"The file '{relativePath}' exceeds the {limits.MaxFileBytes}-byte limit.",
                        relativePath);
                }

                if (fileInfo.Length > limits.MaxTotalBytes - totalBytes)
                {
                    throw new PortableLibraryLimitException(
                        $"The directory exceeds the {limits.MaxTotalBytes}-byte total limit.",
                        relativePath);
                }

                var content = ReadFileStable(fullEntryPath, fileInfo.Length, limits, relativePath);
                totalBytes = checked(totalBytes + content.LongLength);
                var executable = ReadExecutableBit(fullEntryPath, relativePath, limits.ExecutableBitPolicy);
                files.Add(new PortableSkillFile(relativePath, content, executable, limits));
            }
        }

        return PortableSkillSnapshot.FromFiles(
            rootName,
            files,
            skillId,
            revisionId,
            scope,
            limits);
    }

    public static Task<PortableSkillSnapshot> IngestDirectoryAsync(
        string directoryPath,
        string? name = null,
        SkillId? skillId = null,
        RevisionId? revisionId = null,
        SkillScope scope = SkillScope.Shared,
        PortableLibraryLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.Run(
            () => IngestDirectory(directoryPath, name, skillId, revisionId, scope, limits),
            cancellationToken);
    }

    public static PortableSkillSnapshot ImportZip(
        Stream archive,
        string name,
        SkillId? skillId = null,
        RevisionId? revisionId = null,
        SkillScope scope = SkillScope.Shared,
        PortableLibraryLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(archive);
        limits ??= PortableLibraryLimits.Default;
        limits.Validate();

        var archiveBytes = ReadArchiveBytes(archive, limits.MaxArchiveBytes);
        try
        {
            using var zip = new ZipArchive(
                new MemoryStream(archiveBytes, writable: false),
                ZipArchiveMode.Read,
                leaveOpen: false,
                StrictUtf8);
            var files = new List<PortableSkillFile>();
            var directoryPaths = new HashSet<string>(StringComparer.Ordinal);
            var directoryCollisionKeys = new HashSet<string>(StringComparer.Ordinal);
            long totalBytes = 0;

            foreach (var entry in zip.Entries)
            {
                var rawName = entry.FullName;
                if (string.IsNullOrEmpty(rawName))
                {
                    throw new PortableLibraryValidationException(
                        PortableLibraryErrorCode.ArchiveEntry,
                        "A ZIP entry has an empty name.");
                }

                var mode = GetUnixMode(entry);
                var type = mode & UnixFileTypeMask;
                var markedDirectory = rawName.EndsWith('/') || rawName.EndsWith('\\') ||
                    (entry.ExternalAttributes & 0x10) != 0 ||
                    type == UnixDirectory;
                var pathName = rawName.TrimEnd('/', '\\');
                var normalizedPath = PortablePath.NormalizeAndValidate(pathName, limits);

                if (type == UnixSymlink)
                {
                    throw new PortableLibraryValidationException(
                        PortableLibraryErrorCode.Symlink,
                        $"ZIP symlink entries are not permitted: '{normalizedPath}'.",
                        normalizedPath);
                }

                if (type != 0 && type != UnixRegularFile && type != UnixDirectory)
                {
                    throw new PortableLibraryValidationException(
                        PortableLibraryErrorCode.UnsupportedFileType,
                        $"ZIP entry '{normalizedPath}' is not a regular file or directory.",
                        normalizedPath);
                }

                if (markedDirectory)
                {
                    if (!directoryPaths.Add(normalizedPath) ||
                        !directoryCollisionKeys.Add(PortablePath.GetCollisionKey(normalizedPath)))
                    {
                        throw new PortableLibraryValidationException(
                            PortableLibraryErrorCode.Collision,
                            $"The archive contains colliding directory entries for '{normalizedPath}'.",
                            normalizedPath);
                    }

                    continue;
                }

                if (files.Count >= limits.MaxFileCount)
                {
                    throw new PortableLibraryLimitException(
                        $"The archive contains more than the {limits.MaxFileCount}-file limit.");
                }

                if (entry.Length < 0 || entry.Length > limits.MaxFileBytes)
                {
                    throw new PortableLibraryLimitException(
                        $"The archive entry '{normalizedPath}' exceeds the {limits.MaxFileBytes}-byte limit.",
                        normalizedPath);
                }

                if (entry.Length > limits.MaxTotalBytes - totalBytes)
                {
                    throw new PortableLibraryLimitException(
                        $"The archive exceeds the {limits.MaxTotalBytes}-byte total limit.",
                        normalizedPath);
                }

                var executableMetadataAvailable = mode != 0;
                var executable = ApplyExecutablePolicy(
                    executableMetadataAvailable,
                    (mode & 0x49) != 0,
                    normalizedPath,
                    limits.ExecutableBitPolicy);
                var content = ReadArchiveEntry(entry, limits, normalizedPath);
                totalBytes = checked(totalBytes + content.LongLength);
                files.Add(new PortableSkillFile(normalizedPath, content, executable, limits));
            }

            var snapshot = PortableSkillSnapshot.FromFiles(
                name,
                files,
                skillId,
                revisionId,
                scope,
                limits);
            RejectDirectoryFileCollisions(snapshot, directoryPaths, directoryCollisionKeys);
            return snapshot;
        }
        catch (PortableLibraryValidationException)
        {
            throw;
        }
        catch (InvalidDataException exception)
        {
            throw new PortableLibraryValidationException(
                PortableLibraryErrorCode.InvalidArchive,
                "The ZIP archive is invalid or truncated.",
                innerException: exception);
        }
        catch (DecoderFallbackException exception)
        {
            throw new PortableLibraryValidationException(
                PortableLibraryErrorCode.InvalidArchive,
                "The ZIP archive contains an invalid UTF-8 entry name.",
                innerException: exception);
        }
        catch (NotSupportedException exception)
        {
            throw new PortableLibraryValidationException(
                PortableLibraryErrorCode.InvalidArchive,
                "The ZIP archive uses an unsupported compression or encryption feature.",
                innerException: exception);
        }
    }

    public static PortableSkillSnapshot ImportZip(
        byte[] archive,
        string name,
        SkillId? skillId = null,
        RevisionId? revisionId = null,
        SkillScope scope = SkillScope.Shared,
        PortableLibraryLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(archive);
        return ImportZip(
            new MemoryStream(archive, writable: false),
            name,
            skillId,
            revisionId,
            scope,
            limits);
    }

    public static async Task<PortableSkillSnapshot> ImportZipAsync(
        Stream archive,
        string name,
        SkillId? skillId = null,
        RevisionId? revisionId = null,
        SkillScope scope = SkillScope.Shared,
        PortableLibraryLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(archive);
        limits ??= PortableLibraryLimits.Default;
        limits.Validate();
        var archiveBytes = await ReadArchiveBytesAsync(archive, limits.MaxArchiveBytes, cancellationToken);
        await using var memory = new MemoryStream(archiveBytes, writable: false);
        return ImportZip(memory, name, skillId, revisionId, scope, limits);
    }

    private static byte[] ReadFileStable(
        string path,
        long expectedLength,
        PortableLibraryLimits limits,
        string relativePath)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 64 * 1024,
            options: FileOptions.SequentialScan);
        using var content = new MemoryStream(expectedLength > 0 && expectedLength <= int.MaxValue
            ? (int)expectedLength
            : 0);
        var buffer = new byte[64 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (content.Length > limits.MaxFileBytes - read)
            {
                throw new PortableLibraryLimitException(
                    $"The file '{relativePath}' exceeds the {limits.MaxFileBytes}-byte limit.",
                    relativePath);
            }

            content.Write(buffer, 0, read);
        }

        if (stream.Length != expectedLength)
        {
            throw new PortableLibraryValidationException(
                PortableLibraryErrorCode.InvalidPath,
                $"The file '{relativePath}' changed while it was being ingested.",
                relativePath);
        }

        return content.ToArray();
    }

    private static byte[] ReadArchiveEntry(
        ZipArchiveEntry entry,
        PortableLibraryLimits limits,
        string relativePath)
    {
        using var input = entry.Open();
        using var content = new MemoryStream(entry.Length is > 0 and <= int.MaxValue ? (int)entry.Length : 0);
        var buffer = new byte[64 * 1024];
        long total = 0;
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            total = checked(total + read);
            if (total > limits.MaxFileBytes || total > limits.MaxTotalBytes)
            {
                throw new PortableLibraryLimitException(
                    $"The archive entry '{relativePath}' exceeds the configured byte limit.",
                    relativePath);
            }

            content.Write(buffer, 0, read);
        }

        if (total != entry.Length)
        {
            throw new PortableLibraryValidationException(
                PortableLibraryErrorCode.InvalidArchive,
                $"The archive entry '{relativePath}' is truncated.",
                relativePath);
        }

        return content.ToArray();
    }

    private static byte[] ReadArchiveBytes(Stream archive, long maximumBytes)
    {
        if (archive.CanSeek && archive.Length - archive.Position > maximumBytes)
        {
            throw new PortableLibraryLimitException(
                $"The archive exceeds the {maximumBytes}-byte input limit.");
        }

        using var output = new MemoryStream();
        var buffer = new byte[64 * 1024];
        long total = 0;
        int read;
        while ((read = archive.Read(buffer, 0, buffer.Length)) > 0)
        {
            total = checked(total + read);
            if (total > maximumBytes)
            {
                throw new PortableLibraryLimitException(
                    $"The archive exceeds the {maximumBytes}-byte input limit.");
            }

            output.Write(buffer, 0, read);
        }

        return output.ToArray();
    }

    private static async Task<byte[]> ReadArchiveBytesAsync(
        Stream archive,
        long maximumBytes,
        CancellationToken cancellationToken)
    {
        if (archive.CanSeek && archive.Length - archive.Position > maximumBytes)
        {
            throw new PortableLibraryLimitException(
                $"The archive exceeds the {maximumBytes}-byte input limit.");
        }

        using var output = new MemoryStream();
        var buffer = new byte[64 * 1024];
        long total = 0;
        int read;
        while ((read = await archive.ReadAsync(buffer.AsMemory(), cancellationToken)) > 0)
        {
            total = checked(total + read);
            if (total > maximumBytes)
            {
                throw new PortableLibraryLimitException(
                    $"The archive exceeds the {maximumBytes}-byte input limit.");
            }

            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }

        return output.ToArray();
    }

    private static uint GetUnixMode(ZipArchiveEntry entry) =>
        ((uint)entry.ExternalAttributes >> 16) & 0xFFFF;

    private static void RejectDirectoryFileCollisions(
        PortableSkillSnapshot snapshot,
        HashSet<string> directoryPaths,
        HashSet<string> directoryCollisionKeys)
    {
        foreach (var file in snapshot.Files)
        {
            if (directoryPaths.Contains(file.RelativePath) ||
                directoryCollisionKeys.Contains(PortablePath.GetCollisionKey(file.RelativePath)))
            {
                throw new PortableLibraryValidationException(
                    PortableLibraryErrorCode.Collision,
                    $"The archive contains both a file and directory named '{file.RelativePath}'.",
                    file.RelativePath);
            }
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
        ExecutableBitPolicy policy)
    {
        return policy switch
        {
            ExecutableBitPolicy.Ignore => false,
            ExecutableBitPolicy.PreserveWhenAvailable => available && executable,
            ExecutableBitPolicy.Require when available => executable,
            ExecutableBitPolicy.Require => throw new ExecutableMetadataUnavailableException(relativePath),
            _ => throw new ArgumentOutOfRangeException(nameof(policy)),
        };
    }

    private static string ToPortableRelativePath(
        string root,
        string path,
        PortableLibraryLimits limits)
    {
        var relative = Path.GetRelativePath(root, path);
        return PortablePath.NormalizeAndValidate(relative, limits);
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
}

/// <summary>
/// Deterministic ZIP export for complete validated snapshots.
/// </summary>
public static class PortableLibraryExporter
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private const uint UnixRegularFileMode = 0x81A4;
    private const uint UnixExecutableFileMode = 0x81ED;

    public static byte[] ExportZipToBytes(
        PortableSkillSnapshot snapshot,
        PortableLibraryLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        limits ??= PortableLibraryLimits.Default;
        limits.Validate();
        var buffer = new MemoryStream();
        ExportZip(snapshot, buffer, limits);
        return buffer.ToArray();
    }

    public static void ExportZip(
        PortableSkillSnapshot snapshot,
        Stream destination,
        PortableLibraryLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(destination);
        if (!destination.CanWrite)
        {
            throw new ArgumentException("The destination stream must be writable.", nameof(destination));
        }

        limits ??= PortableLibraryLimits.Default;
        limits.Validate();
        var validatedSnapshot = PortableSkillSnapshot.Create(
            snapshot.SkillId,
            snapshot.RevisionId,
            snapshot.Name,
            snapshot.Files,
            snapshot.Scope,
            limits);
        // Construct the complete archive in memory first.  This ensures an invalid
        // snapshot never leaves a partially published ZIP in the destination.
        using var staged = new MemoryStream();
        using (var zip = new ZipArchive(staged, ZipArchiveMode.Create, leaveOpen: true, StrictUtf8))
        {
            foreach (var file in validatedSnapshot.Files.OrderBy(file => file.RelativePath, StringComparer.Ordinal))
            {
                var entry = zip.CreateEntry(file.RelativePath, CompressionLevel.Optimal);
                entry.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
                entry.ExternalAttributes = unchecked((int)(
                    (file.IsExecutable ? UnixExecutableFileMode : UnixRegularFileMode) << 16));
                using var output = entry.Open();
                output.Write(file.Content.Span);
            }
        }

        if (staged.Length > limits.MaxArchiveBytes)
        {
            throw new PortableLibraryLimitException(
                $"The exported archive exceeds the {limits.MaxArchiveBytes}-byte limit.");
        }

        staged.Position = 0;
        staged.CopyTo(destination);
    }

    public static async Task ExportZipAsync(
        PortableSkillSnapshot snapshot,
        Stream destination,
        PortableLibraryLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(destination);
        if (!destination.CanWrite)
        {
            throw new ArgumentException("The destination stream must be writable.", nameof(destination));
        }

        limits ??= PortableLibraryLimits.Default;
        limits.Validate();
        var bytes = ExportZipToBytes(snapshot, limits);
        await destination.WriteAsync(bytes.AsMemory(), cancellationToken);
    }
}
