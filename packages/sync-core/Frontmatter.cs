using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;

namespace Skillhold.SyncCore;

/// <summary>
/// Scalar metadata extracted from a Markdown frontmatter block.  Values are kept as
/// strings intentionally: this parser never evaluates YAML tags, expressions, or
/// embedded content.
/// </summary>
public sealed class FrontmatterMetadata
{
    public FrontmatterMetadata(IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        Values = new ReadOnlyDictionary<string, string>(
            new Dictionary<string, string>(values, StringComparer.OrdinalIgnoreCase));
    }

    public IReadOnlyDictionary<string, string> Values { get; }

    public string? Name => GetFirst("name", "title");

    public string? Description => GetFirst("description", "summary");

    public string? Get(string key) =>
        Values.TryGetValue(key, out var value) ? value : null;

    private string? GetFirst(params string[] keys)
    {
        foreach (var key in keys)
        {
            if (Values.TryGetValue(key, out var value))
            {
                return value;
            }
        }

        return null;
    }
}

/// <summary>
/// Safe, scalar-only extraction of Markdown frontmatter.
/// </summary>
public static class FrontmatterMetadataExtractor
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static FrontmatterMetadata? Extract(
        ReadOnlySpan<byte> content,
        PortableLibraryLimits? limits = null)
    {
        limits ??= PortableLibraryLimits.Default;
        limits.Validate();

        if (content.Length > limits.MaxFrontmatterBytes)
        {
            return null;
        }

        string text;
        try
        {
            text = StrictUtf8.GetString(content);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }

        if (text.Length > 0 && text[0] == '\ufeff')
        {
            text = text[1..];
        }

        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n');
        if (lines.Length == 0 || !string.Equals(lines[0].Trim(), "---", StringComparison.Ordinal))
        {
            return null;
        }

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var closed = false;
        for (var index = 1; index < lines.Length; index++)
        {
            var line = lines[index].Trim();
            if (line is "---" or "...")
            {
                closed = true;
                break;
            }

            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var colon = line.IndexOf(':');
            if (colon <= 0)
            {
                return null;
            }

            var key = line[..colon].Trim();
            var rawValue = line[(colon + 1)..].Trim();
            if (!IsSafeKey(key) || rawValue.Length == 0)
            {
                continue;
            }

            if (!TryReadScalar(rawValue, out var value))
            {
                // Complex YAML values are deliberately ignored.  Treating a tag,
                // anchor, or collection as metadata would make this parser an
                // instruction/data execution boundary.
                continue;
            }

            if (value.Length > 16 * 1024)
            {
                continue;
            }

            values[key] = value;
            if (values.Count > 128)
            {
                return null;
            }
        }

        return closed ? new FrontmatterMetadata(values) : null;
    }

    public static FrontmatterMetadata? Extract(
        byte[] content,
        PortableLibraryLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        return Extract(content.AsSpan(), limits);
    }

    public static FrontmatterMetadata? Extract(
        string content,
        PortableLibraryLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        try
        {
            return Extract(StrictUtf8.GetBytes(content), limits);
        }
        catch (EncoderFallbackException)
        {
            return null;
        }
    }

    public static bool TryExtract(
        ReadOnlySpan<byte> content,
        out FrontmatterMetadata? metadata,
        PortableLibraryLimits? limits = null)
    {
        metadata = Extract(content, limits);
        return metadata is not null;
    }

    public static bool TryExtract(
        string content,
        out FrontmatterMetadata? metadata,
        PortableLibraryLimits? limits = null)
    {
        metadata = Extract(content, limits);
        return metadata is not null;
    }

    private static bool IsSafeKey(string key)
    {
        foreach (var character in key)
        {
            if (char.IsLetterOrDigit(character) || character is '_' or '-' or '.')
            {
                continue;
            }

            return false;
        }

        return key.Length > 0;
    }

    private static bool TryReadScalar(string rawValue, out string value)
    {
        value = string.Empty;
        if (rawValue.StartsWith('!') || rawValue.StartsWith('&') || rawValue.StartsWith('*') ||
            rawValue.StartsWith('[') || rawValue.StartsWith('{') ||
            rawValue is "|" or ">")
        {
            return false;
        }

        if (rawValue.Length >= 2 && rawValue[0] == '"' && rawValue[^1] == '"')
        {
            try
            {
                value = JsonSerializer.Deserialize<string>(rawValue) ?? string.Empty;
                return !ContainsUnsafeText(value);
            }
            catch (JsonException)
            {
                return false;
            }
        }

        if (rawValue.Length >= 2 && rawValue[0] == '\'' && rawValue[^1] == '\'')
        {
            value = rawValue[1..^1].Replace("''", "'", StringComparison.Ordinal);
            return !ContainsUnsafeText(value);
        }

        value = rawValue;
        return !ContainsUnsafeText(value);
    }

    private static bool ContainsUnsafeText(string value)
    {
        foreach (var character in value)
        {
            if (char.IsControl(character) && character is not '\t')
            {
                return true;
            }
        }

        return false;
    }
}
