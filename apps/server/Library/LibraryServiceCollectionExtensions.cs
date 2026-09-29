using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Skillhold.Server.Library;

public static class LibraryServiceCollectionExtensions
{
    public static IServiceCollection AddSkillholdLibrary(
        this IServiceCollection services,
        LibraryOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        services.AddSingleton(options);
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.AddSingleton(new LibraryDatabase(options.ConnectionString));
        services.AddSingleton<LibraryRepository>();
        services.AddSingleton<LibraryMutationStore>();
        services.AddSingleton<DeviceLibraryObservationStore>();
        services.AddSingleton<LibraryContent>();
        services.AddSingleton<CanonicalLibraryProjection>();
        services.AddSingleton(sp => new RevisionFileStore(
            options.StoreRoot,
            new RevisionFileStoreOptions
            {
                MaxFileCount = options.MaximumFileCount,
                MaxFileBytes = options.MaximumFileBytes,
                MaxTotalBytes = options.MaximumTotalBytes,
            },
            timeProvider: sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ILibraryRevisionStorage, RevisionFileStoreAdapter>();
        services.AddSingleton<LibraryService>();
        services.AddHostedService<LibraryRecoveryHostedService>();
        services.AddHostedService<CanonicalProjectionRecoveryHostedService>();
        services.AddSingleton<CanonicalLibraryPublisher>();
        services.AddSingleton<CanonicalWatcherStatusStore>();
        services.AddSingleton<ICanonicalLibraryChangePublisher>(sp =>
            sp.GetRequiredService<CanonicalLibraryPublisher>());
        services.AddSingleton(sp =>
        {
            var status = sp.GetRequiredService<CanonicalWatcherStatusStore>();
            return new CanonicalLibraryWatcher(
                new CanonicalLibraryWatcherOptions
                {
                    RootPath = options.CanonicalRoot,
                    ReconciliationInterval = options.ReconciliationInterval,
                    MaximumFileCount = checked(options.MaximumFileCount * 4),
                    MaximumFileBytes = options.MaximumFileBytes,
                    MaximumTotalBytes = checked(options.MaximumTotalBytes * 4),
                    StatusChanged = status.Update,
                },
                sp.GetRequiredService<ICanonicalLibraryChangePublisher>(),
                sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<ILogger<CanonicalLibraryWatcher>>());
        });
        services.AddSingleton<ICanonicalLibraryWatcher>(sp =>
            sp.GetRequiredService<CanonicalLibraryWatcher>());
        services.AddHostedService(sp => sp.GetRequiredService<CanonicalLibraryWatcher>());
        return services;
    }
}
