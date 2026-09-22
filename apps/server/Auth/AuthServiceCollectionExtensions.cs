using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace SkillSync.Server.Auth;

public static class AuthServiceCollectionExtensions
{
    /// <summary>
    /// Registers the server authentication and device-authority services.
    /// The caller owns migration execution and supplies the SQLite connection
    /// string used by the fixed authority schema.
    /// </summary>
    public static IServiceCollection AddSkillSyncAuth(
        this IServiceCollection services,
        string connectionString,
        Action<AuthOptions>? configure = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("A SQLite connection string is required.", nameof(connectionString));
        }

        var options = new AuthOptions();
        configure?.Invoke(options);
        options.Validate();

        services.AddSingleton(options);
        services.AddSingleton(new AuthDatabase(connectionString));
        services.TryAddSingleton(timeProvider ?? TimeProvider.System);
        services.TryAddSingleton<IPasswordHasher, Pbkdf2PasswordHasher>();
        services.AddSingleton<AuthService>();
        return services;
    }
}
