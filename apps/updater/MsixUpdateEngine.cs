using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using Skillhold.Contracts;
using Skillhold.Contracts.Transport;
using Skillhold.ReleaseTrust;

namespace Skillhold.Updater;

public sealed class MsixUpdateEngine(UpdateInstallation installation, IMsixDeployment? deployment = null,
	Func<string, ReleaseArtifact, CancellationToken, Task>? download = null) {
	private readonly IMsixDeployment platform = deployment ?? new MsixDeployment(installation);
	private UpdateJournal journal = null!;
	private string JournalPath => Path.Combine(installation.StateRoot, "update-journal.json");
	private string StopPath => Path.Combine(installation.StateRoot, "update-stop.json");
	private string ArchivePath => Path.Combine(installation.StateRoot, "update-artifact.msix");
	private string HealthPath => Path.Combine(installation.StateRoot, "update-health.json");

	public async Task<UpdateJournal> RunAsync(UpdateCommandResponse? command, CancellationToken token) {
		installation.Validate();
		Directory.CreateDirectory(installation.StateRoot);
		NativePackageInstallation.EnsureNoLinks(JournalPath);
		using var jobLock = new FileStream(Path.Combine(installation.StateRoot, "updater.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
		journal = File.Exists(JournalPath) ? UpdateFiles.Read<UpdateJournal>(JournalPath) : NewJournal(command);
		if (command is not null && command.Job.JobId != journal.JobId) {
			if (journal.State is not ("healthy" or "failed")) throw new IOException("A native package update is already active.");
			journal = NewJournal(command);
		}
		var checkpointRoot = Path.Combine(installation.StateRoot, "update-checkpoints", journal.JobId.ToString("N"));
		if (Directory.Exists(checkpointRoot)) {
			var last = Directory.GetFiles(checkpointRoot, "*.json").Where(path => Path.GetFileName(path) != "ack.json").Order().LastOrDefault();
			if (last is not null) {
				var recovered = UpdateFiles.Read<UpdateJournal>(last);
				if (recovered.JobId != journal.JobId) throw new InvalidDataException("Native update recovery job differs.");
				if (recovered.Checkpoint > journal.Checkpoint) { journal = recovered; UpdateFiles.Write(JournalPath, journal); }
			}
		}
		if (journal.State is "healthy" or "failed") { File.Delete(StopPath); return journal; }
		if (!File.Exists(JournalPath)) Save("downloading");
		var quiesced = journal.State is "quiescing" or "switching" or "restarting";
		try {
			var envelope = journal.Command;
			if (envelope.ManifestBase64.Length > 90000 ||
				new Uri(envelope.ReleaseOrigin).AbsoluteUri.TrimEnd('/') != new Uri(installation.ReleaseOrigin).AbsoluteUri.TrimEnd('/'))
				throw new InvalidDataException("Native update origin differs from installed trust.");
			var key = File.ReadAllText(installation.PublicKeyPath);
			if (ReleaseVerifier.KeyId(key) != envelope.TrustKeyId) throw new InvalidDataException("Native release key differs.");
			var manifest = ReleaseVerifier.Verify(Convert.FromBase64String(envelope.ManifestBase64), envelope.SignatureBase64, key, installation.DevelopmentPackage);
			if (manifest.Version != journal.Version || !ReleaseVersion.IsUpgrade(journal.OldVersion, journal.Version) ||
				manifest.Version.Contains("-dev.", StringComparison.Ordinal))
				throw new InvalidDataException("Automatic native updates require a newer release candidate or stable version.");
			var artifact = ReleaseVerifier.SelectArtifact(manifest, "client", "windows", "x64", 1, installation.DevelopmentPackage);
			if (!artifact.FileName.EndsWith(".msix", StringComparison.Ordinal)) throw new InvalidDataException("This installation requires a native MSIX release.");
			if (journal.State == "downloading") {
				NativePackageInstallation.EnsureNoLinks(ArchivePath);
				if (download is not null) await download(ArchivePath, artifact, token);
				else await DownloadAsync(artifact, token);
				Save("verifying");
			}
			// Recheck signed bytes on every recovery before Windows sees a file path.
			NativePackageInstallation.EnsureNoLinks(ArchivePath);
			await using var verifiedArchive = new FileStream(ArchivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
			await ReleaseVerifier.VerifyArtifactAsync(verifiedArchive, artifact.Sha256, artifact.SizeBytes, token);
			ValidatePackage(ArchivePath, installation, manifest.Version);
			if (journal.State == "verifying") Save("staged");
			if (journal.State == "staged") Save("quiescing");
			if (journal.State == "quiescing") {
				UpdateFiles.Write(StopPath, journal.JobId);
				quiesced = true;
				await WaitStoppedAsync(token);
				journal = journal with { HealthNonce = Guid.NewGuid().ToString("N") };
				Save("switching");
			}
			if (journal.State == "switching") {
				var current = await platform.InspectAsync(token);
				if (current.Version != journal.Version) {
					if (current.Version != journal.OldVersion) throw new InvalidDataException("Installed native package changed during update.");
					await platform.DeployAsync(ArchivePath, token);
				}
				Save("restarting");
			}
			if (journal.State != "restarting") throw new InvalidDataException("Unsupported native recovery phase.");
			var installed = await platform.InspectAsync(token);
			journal = journal with { ObservedVersion = installed.Version };
			if (installed.Version != journal.Version || installed.NumericVersion != WindowsPackageVersion.ToNumeric(journal.Version).ToString())
				throw new InvalidDataException("Windows did not register the requested version.");
			File.Delete(StopPath);
			await platform.StartAsync(token);
			if (!await WaitHealthyAsync(token)) throw new IOException("The new native background agent did not confirm health.");
			Save("healthy");
		} catch (Exception exception) when (IsOperationalFailure(exception)) {
			journal = journal with { ObservedVersion = null };
			if (quiesced) {
				// Windows may retain the old package on deployment rejection. Restart
				// the registered package, but never invent a successful binary rollback.
				try {
					var installed = await platform.InspectAsync(token);
					journal = journal with { ObservedVersion = installed.Version };
					File.Delete(StopPath);
					await platform.StartAsync(token);
				} catch (Exception recoveryError) when (IsOperationalFailure(recoveryError)) { }
			}
			Save("failed", quiesced ? "msix-repair-required" : "native-release-verification-failed");
		} finally {
			if (journal.State is "healthy" or "failed") File.Delete(StopPath);
		}
		return journal;
	}

	private static bool IsOperationalFailure(Exception exception) => exception is IOException or InvalidDataException or
		HttpRequestException or FormatException or JsonException or System.Xml.XmlException or KeyNotFoundException or
		ArgumentException or CryptographicException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception;

	private UpdateJournal NewJournal(UpdateCommandResponse? command) => command is null ? throw new InvalidDataException("No pending native update.") :
		new(command.Job.JobId, installation.CurrentVersion, command.Job.Version, "downloading", command.Job.Checkpoint, command);

	private void Save(string state, string? error = null) {
		journal = journal with { State = state, Checkpoint = journal.Checkpoint + 1, ErrorCode = error };
		UpdateFiles.Write(Path.Combine(installation.StateRoot, "update-checkpoints", journal.JobId.ToString("N"),
			journal.Checkpoint.ToString("D12", System.Globalization.CultureInfo.InvariantCulture) + ".json"), journal);
		UpdateFiles.Write(JournalPath, journal);
	}

	private async Task DownloadAsync(ReleaseArtifact artifact, CancellationToken token) {
		using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(5) };
		using var response = await http.GetAsync(new Uri(installation.ReleaseOrigin.TrimEnd('/') + "/" + journal.Version + "/" + artifact.FileName), HttpCompletionOption.ResponseHeadersRead, token);
		response.EnsureSuccessStatusCode();
		await using var input = await response.Content.ReadAsStreamAsync(token);
		await using var output = new FileStream(ArchivePath, FileMode.Create, FileAccess.Write, FileShare.None);
		var buffer = new byte[65536]; long total = 0; int count;
		while ((count = await input.ReadAsync(buffer, token)) != 0) {
			total += count;
			if (total > artifact.SizeBytes) throw new InvalidDataException("Native artifact exceeds signed size.");
			await output.WriteAsync(buffer.AsMemory(0, count), token);
		}
		output.Flush(true);
	}

	public static void ValidatePackage(string path, UpdateInstallation installation, string version) {
		using var archive = ZipFile.OpenRead(path);
		byte[] Read(string name) {
			var entries = archive.Entries.Where(entry => entry.FullName == name).ToArray();
			if (entries.Length != 1 || entries[0].Length > 65536) throw new InvalidDataException("Native package metadata is missing, duplicated or oversized.");
			using var input = entries[0].Open(); using var output = new MemoryStream(); input.CopyTo(output);
			return output.ToArray();
		}
		using var reader = System.Xml.XmlReader.Create(new MemoryStream(Read("AppxManifest.xml")), new() { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null });
		var xml = XDocument.Load(reader);
		XNamespace ns = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";
		var identity = xml.Root?.Element(ns + "Identity") ?? throw new InvalidDataException("Native package identity is missing.");
		if ((string?)identity.Attribute("Name") != installation.PackageName || (string?)identity.Attribute("Publisher") != installation.PackagePublisher ||
			(string?)identity.Attribute("ProcessorArchitecture") != "x64" || (string?)identity.Attribute("Version") != WindowsPackageVersion.ToNumeric(version).ToString())
			throw new InvalidDataException("Native package identity or numeric version differs from signed release.");
		if (ReleaseVerifier.KeyId(System.Text.Encoding.UTF8.GetString(Read("release-public-key.pem"))) != ReleaseVerifier.KeyId(File.ReadAllText(installation.PublicKeyPath)))
			throw new InvalidDataException("Native package changes the pinned RSA release key.");
		using var metadata = JsonDocument.Parse(Read("version.json"));
		var root = metadata.RootElement;
		if (root.GetProperty("version").GetString() != version || root.GetProperty("protocol").GetInt32() != 1 ||
			root.GetProperty("component").GetString() != "client" || root.GetProperty("clientStateSchema").GetInt32() != 1 ||
			root.GetProperty("rollbackReadableSchema").GetInt32() != 1)
			throw new InvalidDataException("Native package state or protocol is incompatible.");
		using var native = JsonDocument.Parse(Read("native-package.json"));
		var settings = native.RootElement;
		if (settings.GetProperty("schemaVersion").GetInt32() != 1 || settings.GetProperty("packageName").GetString() != installation.PackageName ||
			settings.GetProperty("publisher").GetString() != installation.PackagePublisher || settings.GetProperty("development").GetBoolean() != installation.DevelopmentPackage ||
			settings.GetProperty("releaseOrigin").GetString()?.TrimEnd('/') != installation.ReleaseOrigin.TrimEnd('/'))
			throw new InvalidDataException("Native package changes installed release trust.");
	}

	private async Task WaitStoppedAsync(CancellationToken token) {
		var deadline = DateTime.UtcNow.AddSeconds(30);
		while (true) {
			try { using var held = new FileStream(Path.Combine(installation.StateRoot, "background-service.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); return; } catch (IOException) when (DateTime.UtcNow < deadline) { await Task.Delay(100, token); }
		}
	}
	private async Task<bool> WaitHealthyAsync(CancellationToken token) {
		var deadline = DateTime.UtcNow.AddSeconds(installation.HealthTimeoutSeconds);
		while (DateTime.UtcNow < deadline) {
			if (File.Exists(HealthPath)) {
				var health = UpdateFiles.Read<LocalUpdateHealth>(HealthPath);
				if (health.JobId == journal.JobId && health.Version == journal.Version && health.Nonce == journal.HealthNonce) {
					try { using var process = Process.GetProcessById(health.ProcessId); if (!process.HasExited) return true; } catch (ArgumentException) { }
				}
			}
			await Task.Delay(100, token);
		}
		return false;
	}
}