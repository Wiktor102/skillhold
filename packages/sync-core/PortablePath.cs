using System.Text;

namespace SkillSync.SyncCore;

/// <summary>
/// Validation and canonicalization for paths stored in a skill snapshot.
/// </summary>
public static class PortablePath
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON",
        "PRN",
        "AUX",
        "NUL",
        "COM1",
        "COM2",
        "COM3",
        "COM4",
        "COM5",
        "COM6",
        "COM7",
        "COM8",
        "COM9",
        "LPT1",
        "LPT2",
        "LPT3",
        "LPT4",
        "LPT5",
        "LPT6",
        "LPT7",
        "LPT8",
        "LPT9",
    };

    /// <summary>
    /// Returns a canonical slash-separated relative path or throws a typed validation error.
    /// Backslashes are treated as separators so that a path safe on Unix cannot become a
    /// traversal when it is later materialized on Windows.
    /// </summary>
    public static string NormalizeAndValidate(
        string relativePath,
        PortableLibraryLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        limits ??= PortableLibraryLimits.Default;
        limits.Validate();

        if (relativePath.Length == 0)
        {
            throw Invalid(relativePath, "A portable path cannot be empty.");
        }

        string slashPath;
        try
        {
            slashPath = relativePath.Replace('\\', '/');
            _ = StrictUtf8.GetBytes(slashPath);
        }
        catch (EncoderFallbackException exception)
        {
            throw Invalid(
                relativePath,
                "The path contains an invalid Unicode surrogate pair.",
                PortableLibraryErrorCode.UnsafeCharacter,
                exception);
        }

        if (slashPath[0] == '/' ||
            slashPath.StartsWith("//", StringComparison.Ordinal))
        {
            throw Invalid(
                relativePath,
                "Absolute, UNC and device paths are not portable relative paths.",
                PortableLibraryErrorCode.AbsolutePath);
        }

        var segments = slashPath.Split('/', StringSplitOptions.None);
        if (segments.Length == 0)
        {
            throw Invalid(relativePath, "A portable path must contain a file name.");
        }

        var canonicalSegments = new string[segments.Length];
        for (var index = 0; index < segments.Length; index++)
        {
            var segment = segments[index];
            if (segment.Length == 0)
            {
                throw Invalid(relativePath, "Empty path segments are not permitted.");
            }

            string normalized;
            try
            {
                normalized = segment.Normalize(NormalizationForm.FormC);
                _ = StrictUtf8.GetBytes(normalized);
            }
            catch (EncoderFallbackException exception)
            {
                throw Invalid(
                    relativePath,
                    "The path contains an invalid Unicode surrogate pair.",
                    PortableLibraryErrorCode.UnsafeCharacter,
                    exception);
            }

            if (normalized is "." or "..")
            {
                throw Invalid(
                    relativePath,
                    "Traversal and dot path segments are not permitted.",
                    PortableLibraryErrorCode.Traversal);
            }

            if (normalized.EndsWith(' ') || normalized.EndsWith('.'))
            {
                throw Invalid(
                    relativePath,
                    "Windows-incompatible trailing dots and spaces are not permitted.",
                    PortableLibraryErrorCode.InvalidPath);
            }

            if (normalized.Contains(':', StringComparison.Ordinal))
            {
                throw Invalid(
                    relativePath,
                    "Alternate data streams, drive-qualified paths and device paths are not permitted.",
                    PortableLibraryErrorCode.AlternateDataStream);
            }

            foreach (var character in normalized)
            {
                if (char.IsControl(character) || character == '\u007f' || character is '<' or '>' or '"' or '|' or '?' or '*')
                {
                    throw Invalid(
                        relativePath,
                        "The path contains a control or Windows-unsafe character.",
                        PortableLibraryErrorCode.UnsafeCharacter);
                }
            }

            if (IsReservedDeviceName(normalized))
            {
                throw Invalid(
                    relativePath,
                    "Windows reserved device names are not portable.",
                    PortableLibraryErrorCode.ReservedName);
            }

            if (StrictUtf8.GetByteCount(normalized) > limits.MaxSegmentBytes)
            {
                throw Invalid(
                    relativePath,
                    $"The path segment exceeds the {limits.MaxSegmentBytes}-byte limit.",
                    PortableLibraryErrorCode.PathTooLong);
            }

            canonicalSegments[index] = normalized;
        }

        var canonical = string.Join('/', canonicalSegments);
        if (StrictUtf8.GetByteCount(canonical) > limits.MaxPathBytes)
        {
            throw Invalid(
                relativePath,
                $"The path exceeds the {limits.MaxPathBytes}-byte limit.",
                PortableLibraryErrorCode.PathTooLong);
        }

        return canonical;
    }

    /// <summary>
    /// Attempts to canonicalize a path without throwing for expected validation failures.
    /// </summary>
    public static bool TryNormalizeAndValidate(
        string relativePath,
        out string? normalizedPath,
        out PortablePathException? error,
        PortableLibraryLimits? limits = null)
    {
        try
        {
            normalizedPath = NormalizeAndValidate(relativePath, limits);
            error = null;
            return true;
        }
        catch (PortablePathException exception)
        {
            normalizedPath = null;
            error = exception;
            return false;
        }
    }

    /// <summary>
    /// Computes the conservative collision key used for case-insensitive and
    /// Unicode-normalization-insensitive filesystems.
    /// </summary>
    public static string GetCollisionKey(string normalizedPath)
    {
        ArgumentNullException.ThrowIfNull(normalizedPath);
        return normalizedPath.Normalize(NormalizationForm.FormC).ToUpperInvariant();
    }

    private static bool IsReservedDeviceName(string segment)
    {
        var dotIndex = segment.IndexOf('.', StringComparison.Ordinal);
        var stem = dotIndex < 0 ? segment : segment[..dotIndex];
        stem = stem.TrimEnd(' ', '.');
        if (ReservedDeviceNames.Contains(stem))
        {
            return true;
        }

        // Windows also treats the superscript forms as COM/LPT device suffixes.
        if (stem.Length == 4 &&
            (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
             stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) &&
            stem[3] is '\u00b9' or '\u00b2' or '\u00b3')
        {
            return true;
        }

        return false;
    }

    private static PortablePathException Invalid(
        string path,
        string message,
        PortableLibraryErrorCode code = PortableLibraryErrorCode.InvalidPath,
        Exception? innerException = null) =>
        innerException is null
            ? new(code, message, path)
            : new(code, message, path, innerException);
}
