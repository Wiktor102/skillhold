using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SkillSync.Contracts;
using SkillSync.Contracts.Transport;
using SkillSync.SyncCore;

namespace SkillSync.Server.Library;

internal sealed class LibraryContent(LibraryOptions options)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly PortableLibraryLimits limits = new()
    {
        MaxFileCount = options.MaximumFileCount,
        MaxFileBytes = options.MaximumFileBytes,
        MaxTotalBytes = options.MaximumTotalBytes,
        MaxArchiveBytes = options.MaximumTotalBytes,
    };

    public PortableSkillSnapshot FromInputs(
        Guid skillId,
        Guid revisionId,
        string name,
        IReadOnlyList<LibraryFileInput> files)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw Invalid("invalid_name", "A skill name is required.");
        }

        if (files is null)
        {
            throw Invalid("invalid_content", "A complete file list is required.");
        }

        if (files.Count > options.MaximumFileCount)
        {
            throw Invalid("content_limit", $"A skill can contain at most {options.MaximumFileCount} files.");
        }

        var portableFiles = new List<PortableSkillFile>(files.Count);
        long encodedBytes = 0;
        try
        {
            foreach (var file in files)
            {
                if (file is null)
                {
                    throw Invalid("invalid_content", "The file list contains an empty entry.");
                }

                if (file.ContentBase64 is null)
                {
                    throw Invalid("invalid_content", $"The file '{file.RelativePath}' has no content.");
                }

                encodedBytes = checked(encodedBytes + file.ContentBase64.Length);
                if (encodedBytes > checked((options.MaximumTotalBytes * 4 / 3) + 16_384))
                {
                    throw Invalid("content_limit", "The encoded skill content exceeds the configured limit.");
                }

                portableFiles.Add(new(
                    file.RelativePath,
                    Convert.FromBase64String(file.ContentBase64),
                    file.IsExecutable,
                    limits));
            }

            return PortableSkillSnapshot.Create(
                new SkillId(skillId),
                new RevisionId(revisionId),
                name,
                portableFiles,
                SkillScope.Shared,
                limits);
        }
        catch (FormatException exception)
        {
            throw new LibraryException(400, "invalid_base64", "A file contains invalid base64 data.", exception);
        }
        catch (PortableLibraryValidationException exception)
        {
            throw Invalid("invalid_skill", exception.Message);
        }
        catch (OverflowException)
        {
            throw Invalid("content_limit", "The encoded skill content exceeds the configured limit.");
        }
    }

    public static string RequestHash<T>(string kind, T request)
    {
        var json = JsonSerializer.Serialize(new { kind, request }, JsonOptions);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
    }

    private static LibraryException Invalid(string code, string message) => new(400, code, message);
}
