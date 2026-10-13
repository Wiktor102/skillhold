using Skillhold.Contracts.Transport;

namespace Skillhold.Server.Development;

public static class DevelopmentPackageEndpoints {
	public static void MapDevelopmentPackages(this WebApplication app, string ownerPolicy) {
		// Keep the documented route in OpenAPI in every environment. Resolve the
		// Development-only service only after checking the runtime environment.
		var status = app.MapGet("/api/development/packages", async (HttpContext context, CancellationToken cancellationToken) => {
			if (!app.Environment.IsDevelopment()) return Results.NotFound();
			var catalog = context.RequestServices.GetRequiredService<DevelopmentPackageCatalog>();
			return Results.Ok(await catalog.GetStatusAsync(cancellationToken));
		}).WithName("GetDevelopmentPackages")
			.Produces<DevelopmentPackagesResponse>();
		if (app.Environment.IsDevelopment()) status.RequireAuthorization(ownerPolicy);
		else status.AllowAnonymous();
		app.MapGet("/api/development/downloads/{fileName}", async (string fileName, HttpContext context, CancellationToken cancellationToken) => {
			if (!app.Environment.IsDevelopment()) return Results.NotFound();
			var catalog = context.RequestServices.GetRequiredService<DevelopmentPackageCatalog>();
			var stream = await catalog.OpenDownloadAsync(fileName, cancellationToken);
			return stream is null ? Results.NotFound() : Results.File(stream, "application/octet-stream", fileName);
		}).AllowAnonymous().WithName("DownloadDevelopmentPackage");
	}
}