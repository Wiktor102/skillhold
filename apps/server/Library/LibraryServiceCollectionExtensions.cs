using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Skillhold.Server.Library;

public static class LibraryServiceCollectionExtensions {
	public static IServiceCollection AddSkillholdLibrary(
		this IServiceCollection services,
		LibraryOptions options,
		bool startRuntimeServices = true) {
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
		services.AddSingleton(sp => new RevisionFileStore(
			options.StoreRoot,
			new RevisionFileStoreOptions {
				MaxFileCount = options.MaximumFileCount,
				MaxFileBytes = options.MaximumFileBytes,
				MaxTotalBytes = options.MaximumTotalBytes,
			},
			timeProvider: sp.GetRequiredService<TimeProvider>()));
		services.AddSingleton<RevisionFileStoreAdapter>();
		services.AddSingleton<LibraryService>();
		if (startRuntimeServices) {
			services.AddHostedService<LibraryRecoveryHostedService>();
		}

		return services;
	}
}