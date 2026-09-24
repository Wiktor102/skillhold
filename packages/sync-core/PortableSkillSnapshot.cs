using System.Buffers;
using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SkillSync.Contracts;

namespace SkillSync.SyncCore;

/// <summary>
/// One complete file in a portable skill snapshot.  Content is copied on input and
/// exposed as read-only memory so its hash cannot be invalidated by a caller mutating
/// the source buffer.
/// </summary>
public sealed class PortableSkillFile
{
    private readonly byte[] content;

    public PortableSkillFile(
        string relativePath,
        byte[] content,
        bool isExecutable = false,
        PortableLibraryLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        RelativePath = PortablePath.NormalizeAndValidate(relativePath, limits);
        this.content = content.ToArray();
        IsExecutable = isExecutable;
        SizeBytes = this.content.LongLength;
        Sha256 = PortableHashing.Sha256Hex(this.content);
    }

    public string RelativePath { get; }

    public ReadOnlyMemory<byte> Content => content;

    public bool IsExecutable { get; }

    public long SizeBytes { get; }

    public string Sha256 { get; }

    public byte[] GetContentCopy() => content.ToArray();

    internal PortableSkillFile WithPath(string path, PortableLibraryLimits limits) =>
        new(path, content, IsExecutable, limits);
}

/// <summary>
/// An immutable, complete candidate revision ready for server publication.
/// </summary>
public sealed class PortableSkillSnapshot
{
    private readonly ReadOnlyDictionary<string, PortableSkillFile> filesByPath;

    private PortableSkillSnapshot(
        SkillId skillId,
        RevisionId revisionId,
        string name,
        SkillScope scope,
        IReadOnlyList<PortableSkillFile> files,
        PortableLibraryLimits limits)
    {
        if (files.Count > limits.MaxFileCount)
        {
            throw new PortableLibraryLimitException(
                $"The snapshot contains more than the {limits.MaxFileCount}-file limit.");
        }

        SkillId = skillId;
        RevisionId = revisionId;
        Name = ValidateName(name);
        Scope = scope;

        var orderedFiles = files
            .OrderBy(file => file.RelativePath, StringComparer.Ordinal)
            .ToArray();
        var exactPaths = new HashSet<string>(StringComparer.Ordinal);
        var collisionKeys = new HashSet<string>(StringComparer.Ordinal);
        var normalizedFiles = new List<PortableSkillFile>(orderedFiles.Length);
        long totalBytes = 0;

        foreach (var sourceFile in orderedFiles)
        {
            ArgumentNullException.ThrowIfNull(sourceFile);
            var normalizedPath = PortablePath.NormalizeAndValidate(sourceFile.RelativePath, limits);
            var file = string.Equals(normalizedPath, sourceFile.RelativePath, StringComparison.Ordinal)
                ? sourceFile
                : sourceFile.WithPath(normalizedPath, limits);

            if (!exactPaths.Add(file.RelativePath))
            {
                throw new PortableLibraryValidationException(
                    PortableLibraryErrorCode.DuplicatePath,
                    $"The path '{file.RelativePath}' occurs more than once.",
                    file.RelativePath);
            }

            if (!collisionKeys.Add(PortablePath.GetCollisionKey(file.RelativePath)))
            {
                throw new PortableLibraryValidationException(
                    PortableLibraryErrorCode.Collision,
                    $"The path '{file.RelativePath}' collides by case or Unicode normalization.",
                    file.RelativePath);
            }

            if (file.SizeBytes > limits.MaxFileBytes)
            {
                throw new PortableLibraryLimitException(
                    $"The file '{file.RelativePath}' exceeds the {limits.MaxFileBytes}-byte limit.",
                    file.RelativePath);
            }

            totalBytes = checked(totalBytes + file.SizeBytes);
            if (totalBytes > limits.MaxTotalBytes)
            {
                throw new PortableLibraryLimitException(
                    $"The snapshot exceeds the {limits.MaxTotalBytes}-byte total limit.",
                    file.RelativePath);
            }

            normalizedFiles.Add(file);
        }

        var filePaths = normalizedFiles
            .Select(file => file.RelativePath)
            .ToHashSet(StringComparer.Ordinal);
        var prefixCollisionKeys = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in filePaths)
        {
            var segmentStart = 0;
            while (segmentStart < path.Length)
            {
                var separator = path.IndexOf('/', segmentStart);
                var prefix = separator < 0 ? path : path[..separator];
                var collisionKey = PortablePath.GetCollisionKey(prefix);
                if (prefixCollisionKeys.TryGetValue(collisionKey, out var existingPrefix) &&
                    !string.Equals(existingPrefix, prefix, StringComparison.Ordinal))
                {
                    throw new PortableLibraryValidationException(
                        PortableLibraryErrorCode.Collision,
                        $"The path segment '{prefix}' collides with '{existingPrefix}' by case or Unicode normalization.",
                        path);
                }

                prefixCollisionKeys[collisionKey] = prefix;
                if (separator < 0)
                {
                    break;
                }

                var parentPath = path[..separator];
                if (filePaths.Contains(parentPath))
                {
                    throw new PortableLibraryValidationException(
                        PortableLibraryErrorCode.Collision,
                        $"The file '{parentPath}' conflicts with the directory needed by '{path}'.",
                        path);
                }

                segmentStart = separator + 1;
            }
        }

        Files = Array.AsReadOnly(normalizedFiles.ToArray());
        filesByPath = new ReadOnlyDictionary<string, PortableSkillFile>(
            normalizedFiles.ToDictionary(file => file.RelativePath, StringComparer.Ordinal));
        Frontmatter = FindFrontmatter(Files, limits);

        var manifestEntries = Files
            .Select(file => new SkillFileManifestEntry(
                file.RelativePath,
                file.Sha256,
                file.SizeBytes,
                file.IsExecutable))
            .ToArray();
        Manifest = new SkillManifest(
            SkillId,
            RevisionId,
            Name,
            Scope,
            Array.AsReadOnly(manifestEntries));
        ManifestJson = PortableManifestSerializer.Serialize(Manifest);
        ManifestFilesJson = PortableManifestSerializer.SerializeFiles(Manifest.Files);
        ManifestSha256 = PortableHashing.Sha256Hex(Encoding.UTF8.GetBytes(ManifestJson));
    }

    public SkillId SkillId { get; }

    public RevisionId RevisionId { get; }

    public string Name { get; }

    public SkillScope Scope { get; }

    public IReadOnlyList<PortableSkillFile> Files { get; }

    public SkillManifest Manifest { get; }

    public string ManifestJson { get; }

    /// <summary>
    /// Canonical JSON for only the sorted file entries.  This is useful for storage
    /// schemas whose manifest column intentionally stores the file list separately
    /// from revision identity and display metadata.
    /// </summary>
    public string ManifestFilesJson { get; }

    public string ManifestSha256 { get; }

    public FrontmatterMetadata? Frontmatter { get; }

    public static PortableSkillSnapshot Create(
        SkillId skillId,
        RevisionId revisionId,
        string name,
        IEnumerable<PortableSkillFile> files,
        SkillScope scope = SkillScope.Shared,
        PortableLibraryLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(files);
        limits ??= PortableLibraryLimits.Default;
        limits.Validate();
        return new PortableSkillSnapshot(
            skillId,
            revisionId,
            name,
            scope,
            files.ToArray(),
            limits);
    }

    public static PortableSkillSnapshot FromFiles(
        string name,
        IEnumerable<PortableSkillFile> files,
        SkillId? skillId = null,
        RevisionId? revisionId = null,
        SkillScope scope = SkillScope.Shared,
        PortableLibraryLimits? limits = null) =>
        Create(
            skillId ?? SkillId.New(),
            revisionId ?? RevisionId.New(),
            name,
            files,
            scope,
            limits);

    public bool TryGetFile(string relativePath, out PortableSkillFile? file)
    {
        var normalized = PortablePath.NormalizeAndValidate(relativePath);
        return filesByPath.TryGetValue(normalized, out file);
    }

    public PortableSkillFile GetFile(string relativePath)
    {
        if (TryGetFile(relativePath, out var file))
        {
            return file!;
        }

        throw new FileNotFoundException($"The snapshot does not contain '{relativePath}'.", relativePath);
    }

    private static string ValidateName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var normalized = name.Normalize(NormalizationForm.FormC).Trim();
        if (normalized.Length == 0 || normalized.Length > 256)
        {
            throw new PortableLibraryValidationException(
                PortableLibraryErrorCode.InvalidName,
                "A skill name must contain between one and 256 characters.");
        }

        foreach (var character in normalized)
        {
            if (char.IsControl(character))
            {
                throw new PortableLibraryValidationException(
                    PortableLibraryErrorCode.InvalidName,
                    "A skill name cannot contain control characters.");
            }
        }

        return normalized;
    }

    private static FrontmatterMetadata? FindFrontmatter(
        IReadOnlyList<PortableSkillFile> files,
        PortableLibraryLimits limits)
    {
        var skillFile = files.FirstOrDefault(file =>
            string.Equals(file.RelativePath, "SKILL.md", StringComparison.OrdinalIgnoreCase));
        return skillFile is null ? null : FrontmatterMetadataExtractor.Extract(skillFile.Content.Span, limits);
    }
}

/// <summary>
/// Canonical JSON serialization and hashing for a complete skill manifest.
/// </summary>
public static class PortableManifestSerializer
{
    public static string Serialize(SkillManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteString("skillId", manifest.SkillId.ToString());
            writer.WriteString("revisionId", manifest.RevisionId.ToString());
            writer.WriteString("name", manifest.Name);
            writer.WriteString("scope", manifest.Scope.ToString());
            writer.WritePropertyName("files");
            writer.WriteStartArray();
            foreach (var file in manifest.Files.OrderBy(file => file.RelativePath, StringComparer.Ordinal))
            {
                writer.WriteStartObject();
                writer.WriteString("relativePath", file.RelativePath);
                writer.WriteString("sha256", file.Sha256);
                writer.WriteNumber("sizeBytes", file.SizeBytes);
                writer.WriteBoolean("isExecutable", file.IsExecutable);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            if (manifest.TombstoneRevisionId is { } tombstoneRevisionId)
            {
                writer.WriteString("tombstoneRevisionId", tombstoneRevisionId.ToString());
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public static string Sha256(SkillManifest manifest) =>
        PortableHashing.Sha256Hex(Encoding.UTF8.GetBytes(Serialize(manifest)));

    public static string SerializeFiles(IReadOnlyList<SkillFileManifestEntry> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartArray();
            foreach (var file in files.OrderBy(file => file.RelativePath, StringComparer.Ordinal))
            {
                writer.WriteStartObject();
                writer.WriteString("relativePath", file.RelativePath);
                writer.WriteString("sha256", file.Sha256);
                writer.WriteNumber("sizeBytes", file.SizeBytes);
                writer.WriteBoolean("isExecutable", file.IsExecutable);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}

internal static class PortableHashing
{
    public static string Sha256Hex(ReadOnlySpan<byte> bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
