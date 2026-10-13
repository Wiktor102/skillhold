namespace Skillhold.Contracts.Transport;

public sealed record DevelopmentPlatformDownload(
	string Platform,
	string Architecture,
	string InstallerFileName,
	string ArtifactFileName);

public sealed record DevelopmentPackagesResponse(
	string Version,
	string SourceCommit,
	bool Dirty,
	string InputFingerprint,
	DateTimeOffset? BuiltAt,
	bool Stale,
	IReadOnlyList<DevelopmentPlatformDownload> Platforms,
	string WindowsPrerequisite);