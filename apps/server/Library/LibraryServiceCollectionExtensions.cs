using Microsoft.Extensions.DependencyInjection.Extensions;
using Skillhold.SyncCore;

namespace Skillhold.Server.Library;

public static class LibraryServiceCollectionExtensions {
	public static IServiceCollection AddSkillholdLibrary(
		this IServiceCollection services,
		LibraryOptions options,
		string connectionString,
		string contentRoot,
		bool startRuntimeServices = true) {
		services.AddSingleton(new PortableLibraryLimits {
			MaxFileCount = options.MaximumFileCount,
			MaxFileBytes = options.MaximumFileBytes,
			MaxTotalBytes = options.MaximumTotalBytes,
			MaxArchiveBytes = options.MaximumTotalBytes,
		});
		services.TryAddSingleton<TimeProvider>(TimeProvider.System);
		services.AddSingleton(new LibraryDatabase(connectionString));
		services.AddSingleton<LibraryRepository>();
		services.AddSingleton<LibraryMutationStore>();
		services.AddSingleton<DeviceLibraryObservationStore>();
		services.AddSingleton<LibraryContent>();
		services.AddSingleton(sp => new RevisionFileStore(
			Path.GetFullPath(options.StoreRoot, contentRoot),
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