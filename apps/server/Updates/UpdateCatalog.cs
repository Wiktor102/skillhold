using Skillhold.Contracts.Transport;
using Skillhold.ReleaseTrust;
using Skillhold.Server.Library;

namespace Skillhold.Server.Updates;

public sealed class UpdateSettings {
	public string? CatalogRoot { get; init; }
	public string? PublicKeyPath { get; init; }
	public string? ReleaseOrigin { get; init; }
	public bool AllowDevelopment { get; init; }
}

public sealed class UpdateCatalog(UpdateSettings settings, IHostEnvironment environment) {
	private string Resolve(string path) => Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(environment.ContentRootPath, path));
	public bool AllowDevelopment => settings.AllowDevelopment && environment.IsDevelopment();
	// A partly configured server is a mistake to report, not a server without updates.
	private bool IsConfigured => !(string.IsNullOrWhiteSpace(settings.CatalogRoot) && string.IsNullOrWhiteSpace(settings.PublicKeyPath) && string.IsNullOrWhiteSpace(settings.ReleaseOrigin));
	public string PublicKey => File.ReadAllText(Resolve(settings.PublicKeyPath!));

	public IReadOnlyList<TrustedRelease> Load() {
		if (string.IsNullOrWhiteSpace(settings.CatalogRoot) || string.IsNullOrWhiteSpace(settings.PublicKeyPath) || string.IsNullOrWhiteSpace(settings.ReleaseOrigin))
			throw new LibraryException(503, "updates_unavailable", "Configure the signed release catalog, pinned public key and HTTPS release origin.");
		try {
			if (settings.AllowDevelopment && !environment.IsDevelopment()) throw new InvalidDataException();
			return TrustedReleaseCatalog.Load(Resolve(settings.CatalogRoot), PublicKey, settings.ReleaseOrigin, AllowDevelopment);
		} catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or System.Security.Cryptography.CryptographicException) {
			throw new LibraryException(503, "release_trust_invalid", "The release catalog or pinned trust configuration is invalid.");
		}
	}

	public ReleaseCatalogResponse Read() {
		try {
			var releases = Load();
			var summaries = releases.Select(r => new ReleaseSummaryResponse(
				r.ReleaseId, r.Manifest.Version, r.TrustKeyId, r.Manifest.Protocol.Minimum,
				r.Manifest.Protocol.Maximum, r.Manifest.Artifacts)).ToArray();
			return new(summaries, null, releases.Count == 0 ? settings.ReleaseOrigin : releases[0].ReleaseOrigin, true);
		} catch (LibraryException exception) {
			return new([], exception.Message, null, IsConfigured);
		}
	}

	public void Verify(UpdateCommandResponse envelope) {
		try {
			// Revalidate pinned trust without depending on catalog retention.
			if (string.IsNullOrWhiteSpace(settings.PublicKeyPath) || string.IsNullOrWhiteSpace(settings.ReleaseOrigin) || settings.AllowDevelopment && !environment.IsDevelopment()) throw new InvalidDataException();
			if (envelope.ReleaseOrigin != ReleaseTrustPolicy.EnsureOrigin(settings.ReleaseOrigin).AbsoluteUri || envelope.TrustKeyId != ReleaseVerifier.KeyId(PublicKey)) throw new InvalidDataException();
			var manifest = ReleaseVerifier.Verify(Convert.FromBase64String(envelope.ManifestBase64), envelope.SignatureBase64, PublicKey, AllowDevelopment);
			if (manifest.Version != envelope.Job.Version || envelope.Job.ReleaseId != Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Convert.FromBase64String(envelope.ManifestBase64)))) throw new InvalidDataException();
		} catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or FormatException or ArgumentException or System.Security.Cryptography.CryptographicException) { throw new LibraryException(409, "release_trust_changed", "The queued release no longer passes the configured trust policy."); }
	}
}