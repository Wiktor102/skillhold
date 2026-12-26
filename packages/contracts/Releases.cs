using System.Reflection;

namespace Skillhold.Contracts;

public static class ProductVersion {
	public static readonly string Value = typeof(ProductVersion).Assembly
		.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>()!
		.InformationalVersion.Split('+')[0];
}

public sealed record ReleaseProtocol(int Minimum, int Maximum) {
	public const int Current = 1;
}

public sealed record ReleaseArtifact(
	string Component,
	string Platform,
	string Architecture,
	string FileName,
	string Sha256,
	long SizeBytes);

public sealed record ReleaseManifest(
	int SchemaVersion,
	string Version,
	DateTimeOffset PublishedAt,
	ReleaseProtocol Protocol,
	IReadOnlyList<ReleaseArtifact> Artifacts,
	string Trust);