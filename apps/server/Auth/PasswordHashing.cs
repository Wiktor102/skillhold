using System.Security.Cryptography;
using System.Text;

namespace Skillhold.Server.Auth;

public interface IPasswordHasher
{
    string HashPassword(string password);

    bool VerifyHashedPassword(string hashedPassword, string providedPassword);
}

/// <summary>
/// Password hashing with a versioned PBKDF2-SHA256 format. The interface is
/// deliberately small so the server can replace this implementation with
/// Microsoft.Extensions.Identity.Core's password hasher later without
/// changing the auth services.
/// </summary>
public sealed class Pbkdf2PasswordHasher : IPasswordHasher
{
    private const string Prefix = "PBKDF2-SHA256";
    private const string Version = "v1";
    private const int SaltLength = 32;
    private const int HashLength = 32;
    private readonly int iterations;

    public Pbkdf2PasswordHasher(AuthOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        iterations = options.PasswordIterations;
    }

    public string HashPassword(string password)
    {
        ArgumentNullException.ThrowIfNull(password);

        var salt = RandomNumberGenerator.GetBytes(SaltLength);
        var hash = Rfc2898DeriveBytes.Pbkdf2(
            password,
            salt,
            iterations,
            HashAlgorithmName.SHA256,
            HashLength);

        return string.Join(
            '$',
            Prefix,
            Version,
            iterations.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Convert.ToBase64String(salt),
            Convert.ToBase64String(hash));
    }

    public bool VerifyHashedPassword(string hashedPassword, string providedPassword)
    {
        if (string.IsNullOrEmpty(hashedPassword) || providedPassword is null)
        {
            return false;
        }

        var parts = hashedPassword.Split('$', StringSplitOptions.None);
        if (parts.Length != 5 || !string.Equals(parts[0], Prefix, StringComparison.Ordinal) ||
            !string.Equals(parts[1], Version, StringComparison.Ordinal) ||
            !int.TryParse(parts[2], System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var storedIterations) ||
            storedIterations < 100_000 || storedIterations > 2_000_000)
        {
            return false;
        }

        try
        {
            var salt = Convert.FromBase64String(parts[3]);
            var expected = Convert.FromBase64String(parts[4]);
            if (salt.Length != SaltLength || expected.Length != HashLength)
            {
                return false;
            }

            var actual = Rfc2898DeriveBytes.Pbkdf2(
                providedPassword,
                salt,
                storedIterations,
                HashAlgorithmName.SHA256,
                expected.Length);

            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}

internal static class SecretUtilities
{
    private const int OpaqueSecretBytes = 32;

    public static string CreateOpaqueToken(Guid identifier)
    {
        var secret = RandomNumberGenerator.GetBytes(OpaqueSecretBytes);
        return $"{identifier:N}.{ToBase64Url(secret)}";
    }

    public static string CreateOpaqueSecret() => ToBase64Url(RandomNumberGenerator.GetBytes(OpaqueSecretBytes));

    public static string DeriveSessionCsrf(string sessionToken) => ToBase64Url(
        HMACSHA256.HashData(Encoding.UTF8.GetBytes(sessionToken), "skillhold.browser-csrf.v1"u8));

    public static string CreateDisplayCode() =>
        RandomNumberGenerator.GetInt32(0, 100_000_000).ToString("D8", System.Globalization.CultureInfo.InvariantCulture);

    public static byte[] HashToken(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    public static bool FixedTimeTokenEquals(string? suppliedToken, ReadOnlySpan<byte> expectedHash)
    {
        if (string.IsNullOrEmpty(suppliedToken))
        {
            return false;
        }

        var suppliedHash = HashToken(suppliedToken);
        return CryptographicOperations.FixedTimeEquals(suppliedHash, expectedHash);
    }

    public static bool FixedTimeSecretEquals(string? expected, string? supplied)
    {
        if (string.IsNullOrWhiteSpace(expected) || string.IsNullOrWhiteSpace(supplied))
        {
            return false;
        }

        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        var suppliedHash = SHA256.HashData(Encoding.UTF8.GetBytes(supplied));
        return CryptographicOperations.FixedTimeEquals(expectedHash, suppliedHash);
    }

    public static bool TryGetIdentifier(string? token, out Guid identifier)
    {
        identifier = default;
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        var separator = token.IndexOf('.');
        return separator == 32 &&
            Guid.TryParseExact(token[..separator], "N", out identifier) &&
            separator + 1 < token.Length &&
            token.Length - separator - 1 >= 43;
    }

    private static string ToBase64Url(ReadOnlySpan<byte> value) =>
        Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
