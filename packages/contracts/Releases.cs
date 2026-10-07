namespace Skillhold.Contracts;

public static class ProductVersion
{
    public const string Value = "0.7.0";
}

public sealed record ReleaseProtocol(int Minimum, int Maximum);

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
