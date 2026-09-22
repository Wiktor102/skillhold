using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Globalization;
using SkillSync.Contracts.Transport;

namespace SkillSync.Server.Devices;

internal static class DeviceAuthoritySecurity
{
    private const int SecretByteLength = 32;
    private const int DisplayCodeMinimum = 10_000_000;
    private const int DisplayCodeMaximumExclusive = 100_000_000;

    public static string CreateBearerSecret()
    {
        Span<byte> bytes = stackalloc byte[SecretByteLength];
        RandomNumberGenerator.Fill(bytes);
        return Base64UrlEncode(bytes);
    }

    public static string CreateDisplayCode()
    {
        return RandomNumberGenerator.GetInt32(DisplayCodeMinimum, DisplayCodeMaximumExclusive)
            .ToString("D8", CultureInfo.InvariantCulture);
    }

    public static byte[] HashSecret(string secret)
    {
        ArgumentException.ThrowIfNullOrEmpty(secret);
        return SHA256.HashData(Encoding.UTF8.GetBytes(secret));
    }

    public static bool FixedTimeEquals(byte[] left, byte[] right)
    {
        return left.Length == right.Length && CryptographicOperations.FixedTimeEquals(left, right);
    }

    public static string SerializeCapabilities(IReadOnlyList<string> capabilities)
    {
        return JsonSerializer.Serialize(capabilities, JsonSerializerOptions.Web);
    }

    public static IReadOnlyList<string> DeserializeCapabilities(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<string[]>(json, JsonSerializerOptions.Web) ?? Array.Empty<string>();
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException("The capabilities value in SQLite is invalid.", exception);
        }
    }

    private static string Base64UrlEncode(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToBase64String(bytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }
}

internal static class DeviceAuthorityInput
{
    private const int MaxNameLength = 200;
    private const int MaxPlatformLength = 80;
    private const int MaxVersionLength = 80;
    private const int MaxCapabilityLength = 100;
    private const int MaxCapabilityCount = 64;

    public static IReadOnlyList<string> ValidateCapabilities(IReadOnlyList<string>? capabilities)
    {
        if (capabilities is null || capabilities.Count > MaxCapabilityCount)
        {
            throw new DeviceAuthorityException(StatusCodes.Status400BadRequest, "invalid_capabilities", "The capability list is invalid.");
        }

        var result = new List<string>(capabilities.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var capability in capabilities)
        {
            if (string.IsNullOrWhiteSpace(capability) || capability.Length > MaxCapabilityLength || ContainsControlCharacter(capability) ||
                !seen.Add(capability))
            {
                throw new DeviceAuthorityException(StatusCodes.Status400BadRequest, "invalid_capabilities", "The capability list is invalid.");
            }

            result.Add(capability);
        }

        return result;
    }

    public static string ValidateName(string? value)
    {
        return ValidateText(value, "name", MaxNameLength);
    }

    public static string ValidatePlatform(string? value)
    {
        return ValidateText(value, "platform", MaxPlatformLength);
    }

    public static string ValidateAgentVersion(string? value)
    {
        return ValidateText(value, "agent_version", MaxVersionLength);
    }

    public static string ValidateStatus(string? value)
    {
        var status = ValidateText(value, "status", 32);
        if (!status.Equals("online", StringComparison.OrdinalIgnoreCase) &&
            !status.Equals("offline", StringComparison.OrdinalIgnoreCase) &&
            !status.Equals("degraded", StringComparison.OrdinalIgnoreCase) &&
            !status.Equals("error", StringComparison.OrdinalIgnoreCase))
        {
            throw new DeviceAuthorityException(StatusCodes.Status400BadRequest, "invalid_status", "The device status is invalid.");
        }

        return status.ToLowerInvariant();
    }

    public static ProtocolRange ValidateProtocol(ProtocolRange? protocol)
    {
        if (protocol is null || protocol.Minimum < 1 || protocol.Maximum < protocol.Minimum ||
            protocol.Maximum > 100 || protocol.Preferred < protocol.Minimum || protocol.Preferred > protocol.Maximum)
        {
            throw new DeviceAuthorityException(StatusCodes.Status400BadRequest, "invalid_protocol_range", "The protocol range is invalid.");
        }

        return protocol;
    }

    private static string ValidateText(string? value, string field, int maximumLength)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > maximumLength || ContainsControlCharacter(value))
        {
            throw new DeviceAuthorityException(StatusCodes.Status400BadRequest, $"invalid_{field}", $"The {field} value is invalid.");
        }

        return value.Trim();
    }

    private static bool ContainsControlCharacter(string value)
    {
        foreach (var character in value)
        {
            if (char.IsControl(character))
            {
                return true;
            }
        }

        return false;
    }
}

internal static class DeviceProtocolNegotiator
{
    public static int Negotiate(ProtocolRange client, DeviceAuthorityOptions options)
    {
        var minimum = Math.Max(client.Minimum, options.ProtocolMinimum);
        var maximum = Math.Min(client.Maximum, options.ProtocolMaximum);
        if (minimum > maximum)
        {
            throw new ProtocolNegotiationException();
        }

        if (client.Preferred >= minimum && client.Preferred <= maximum)
        {
            return client.Preferred;
        }

        if (options.ProtocolPreferred >= minimum && options.ProtocolPreferred <= maximum)
        {
            return options.ProtocolPreferred;
        }

        return maximum;
    }

    public static bool IsSupported(int protocol, DeviceAuthorityOptions options)
    {
        return protocol >= options.ProtocolMinimum && protocol <= options.ProtocolMaximum;
    }
}

internal static class DeviceAuthorityTime
{
    public static string Format(DateTimeOffset value)
    {
        return value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
    }

    public static DateTimeOffset Parse(string value)
    {
        return DateTimeOffset.Parse(value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal);
    }
}
