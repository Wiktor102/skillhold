using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using Skillhold.Contracts.Transport;
using Skillhold.ReleaseTrust;

namespace Skillhold.Updater;

public sealed partial class UpdateEngine(UpdateInstallation installation)
{
    private readonly string journalPath = Path.Combine(installation.StateRoot, "update-journal.json");
    private readonly string stopPath = Path.Combine(installation.StateRoot, "update-stop.json");
    private readonly string healthPath = Path.Combine(installation.StateRoot, "update-health.json");
    private UpdateJournal journal = null!;

    public async Task<UpdateJournal> RunAsync(UpdateCommandResponse? command, CancellationToken token)
    {
        installation.Validate();
        Directory.CreateDirectory(installation.StateRoot);
        using var jobLock = new FileStream(Path.Combine(installation.StateRoot, "updater.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        journal = File.Exists(journalPath) ? UpdateFiles.Read<UpdateJournal>(journalPath) :
            new(command?.Job.JobId ?? throw new InvalidDataException("No pending update."), CurrentVersion(),
                command.Job.Version, "downloading", command.Job.Checkpoint, command);
        if (command is not null && journal.JobId != command.Job.JobId && journal.State is not ("healthy" or "failed" or "rolled-back"))
            throw new IOException("An update is already pending.");
        if (command is not null && journal.JobId != command.Job.JobId)
            journal = new(command.Job.JobId, CurrentVersion(), command.Job.Version, "downloading", command.Job.Checkpoint, command);
        var checkpointDirectory = Path.Combine(installation.StateRoot, "update-checkpoints", journal.JobId.ToString("N"));
        if (Directory.Exists(checkpointDirectory))
        {
            var latest = Directory.GetFiles(checkpointDirectory, "*.json").Where(file => Path.GetFileName(file) != "ack.json").Order().LastOrDefault();
            if (latest is not null)
            {
                var recovered = UpdateFiles.Read<UpdateJournal>(latest);
                if (recovered.Checkpoint > journal.Checkpoint) { journal = recovered; UpdateFiles.Write(journalPath, journal); }
            }
        }
        if (journal.State == "healthy")
        {
            var signed = ReleaseVerifier.Verify(Convert.FromBase64String(journal.Command.ManifestBase64), journal.Command.SignatureBase64,
                File.ReadAllText(installation.PublicKeyPath), installation.FixtureMode);
            if (signed.Version != journal.Version || CurrentVersion() != journal.Version) throw new InvalidDataException("Terminal update differs from active release.");
            UpdateFiles.Write(Path.Combine(installation.ConfigRoot, "update-config.json"), installation with { CurrentVersion = journal.Version });
            File.Delete(stopPath);
            return journal;
        }
        if (journal.State is "failed" or "rolled-back") { File.Delete(stopPath); return journal; }
        if (!File.Exists(journalPath)) Save(journal.State);
        try
        {
            var envelope = journal.Command;
            if (!string.Equals(new Uri(envelope.ReleaseOrigin).AbsoluteUri.TrimEnd('/'), new Uri(installation.ReleaseOrigin).AbsoluteUri.TrimEnd('/'), StringComparison.Ordinal))
                throw new InvalidDataException("Release origin differs from the installed origin.");
            if (envelope.ManifestBase64.Length > 90000) throw new InvalidDataException("Manifest exceeds limits.");
            var key = File.ReadAllText(installation.PublicKeyPath);
            if (ReleaseVerifier.KeyId(key) != envelope.TrustKeyId) throw new InvalidDataException("Release key identity differs.");
            var manifest = ReleaseVerifier.Verify(Convert.FromBase64String(envelope.ManifestBase64), envelope.SignatureBase64, key, installation.FixtureMode);
            if (manifest.Version != journal.Version || !ReleaseVersion.IsUpgrade(journal.OldVersion, manifest.Version))
                throw new InvalidDataException("Updates require a newer signed version.");
            var artifact = ReleaseVerifier.SelectArtifact(manifest, "client", OperatingSystem.IsWindows() ? "windows" : "linux",
                RuntimeInformation.ProcessArchitecture == Architecture.X64 ? "x64" : "unsupported", 1, installation.FixtureMode);
            if (journal.State is "downloading" or "verifying")
            {
                var archive = Path.Combine(installation.StateRoot, "update-artifact");
                if (journal.State == "downloading")
                {
                    using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(5) };
                    using var response = await http.GetAsync(new Uri(installation.ReleaseOrigin.TrimEnd('/') + "/" + manifest.Version + "/" + artifact.FileName), HttpCompletionOption.ResponseHeadersRead, token);
                    response.EnsureSuccessStatusCode();
                    await using (var input = await response.Content.ReadAsStreamAsync(token))
                    await using (var output = new FileStream(archive, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        var bytes = new byte[65536]; long total = 0; int count;
                        while ((count = await input.ReadAsync(bytes, token)) != 0)
                        {
                            total += count;
                            if (total > artifact.SizeBytes) throw new InvalidDataException("Artifact exceeds signed byte count.");
                            await output.WriteAsync(bytes.AsMemory(0, count), token);
                        }
                        output.Flush(true);
                    }
                    Save("verifying");
                }
                await ReleaseVerifier.VerifyArtifactAsync(archive, artifact, token);
                var destination = VersionRoot(journal.Version);
                var staging = destination + ".stage";
                if (Directory.Exists(staging)) Directory.Delete(staging, true);
                Directory.CreateDirectory(staging);
                Extract(archive, staging, artifact.Platform);
                using (var metadata = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(staging, "version.json"))))
                    if (metadata.RootElement.GetProperty("version").GetString() != journal.Version || metadata.RootElement.GetProperty("protocol").GetInt32() != 1 ||
                        !metadata.RootElement.TryGetProperty("clientStateSchema", out var schema) || schema.GetInt32() != 1 ||
                        !metadata.RootElement.TryGetProperty("rollbackReadableSchema", out var rollbackSchema) || rollbackSchema.GetInt32() != 1)
                        throw new InvalidDataException("Packaged version, protocol or reversible state schema differs from this installation.");
                WriteOwnership(staging, artifact.Sha256, Convert.FromBase64String(envelope.ManifestBase64));
                if (!File.Exists(AgentPath(staging))) throw new InvalidDataException("Release has no background service.");
                if (Directory.Exists(destination))
                {
                    var expected = Directory.GetFiles(staging, "*", SearchOption.AllDirectories).Order().ToArray();
                    var actual = Directory.GetFiles(destination, "*", SearchOption.AllDirectories).Order().ToArray();
                    if (expected.Length != actual.Length || expected.Where((file, index) =>
                        Path.GetRelativePath(staging, file) != Path.GetRelativePath(destination, actual[index]) ||
                        !HashFile(file).SequenceEqual(
                            HashFile(actual[index]))).Any())
                        throw new InvalidDataException("Existing target release differs from verified bytes.");
                    Directory.Delete(staging, true);
                }
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    Directory.Move(staging, destination);
                }
                Save("staged");
            }
            if (journal.State == "staged") Save("quiescing");
            if (journal.State == "quiescing")
            {
                UpdateFiles.Write(stopPath, journal.JobId);
                await WaitStoppedAsync(token);
                journal = journal with { HealthNonce = Guid.NewGuid().ToString("N") };
                Save("restarting");
            }
            if (journal.State == "restarting")
            {
                if (!IsHealthy(journal.Version))
                {
                    UpdateFiles.Write(stopPath, journal.JobId);
                    await WaitStoppedAsync(token);
                    Switch(journal.Version);
                    Start(journal.Version);
                    if (!await WaitHealthyAsync(journal.Version, token)) throw new IOException("New background service failed local health.");
                }
                UpdateFiles.Write(Path.Combine(installation.ConfigRoot, "update-config.json"), installation with { CurrentVersion = journal.Version });
                Save("healthy");
            }
            if (journal.State == "rolling-back") await RollbackAsync(token);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or HttpRequestException or FormatException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or System.Security.Cryptography.CryptographicException)
        {
            Console.Error.WriteLine($"Update phase {journal.State} failed ({exception.GetType().Name}). Durable recovery state retained.");
            if (journal.State is "quiescing" or "restarting" or "rolling-back")
            {
                journal = journal with { HealthNonce = Guid.NewGuid().ToString("N") };
                Save("rolling-back", "local-health-failed");
                await RollbackAsync(token);
            }
            else Save("failed", "release-verification-or-staging-failed");
        }
        finally
        {
            if (journal.State is "healthy" or "failed" or "rolled-back") File.Delete(stopPath);
        }
        return journal;
    }

    private async Task RollbackAsync(CancellationToken token)
    {
        if (IsHealthy(journal.OldVersion) && CurrentVersion() == journal.OldVersion)
        {
            Save("rolled-back", "local-health-failed");
            return;
        }
        if (journal.RollbackAttempts >= 3)
        {
            if (CurrentVersion() != journal.OldVersion) Switch(journal.OldVersion);
            Save("failed", "rollback-health-failed");
            return;
        }
        journal = journal with { RollbackAttempts = journal.RollbackAttempts + 1, HealthNonce = Guid.NewGuid().ToString("N") };
        Save("rolling-back", "local-health-failed");
        try
        {
            UpdateFiles.Write(stopPath, journal.JobId);
            Switch(journal.OldVersion);
            await WaitStoppedAsync(token);
            Start(journal.OldVersion);
            if (!await WaitHealthyAsync(journal.OldVersion, token)) throw new IOException("Rollback background service failed local health.");
            Save("rolled-back", "local-health-failed");
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Console.Error.WriteLine($"Rollback attempt {journal.RollbackAttempts} failed ({exception.GetType().Name}).");
            if (journal.RollbackAttempts >= 3) Save("failed", "rollback-health-failed");
            else throw;
        }
    }

    private void Save(string state, string? error = null)
    {
        journal = journal with { State = state, Checkpoint = journal.Checkpoint + 1, ErrorCode = error };
        UpdateFiles.Write(Path.Combine(installation.StateRoot, "update-checkpoints", journal.JobId.ToString("N"), journal.Checkpoint.ToString("D12", System.Globalization.CultureInfo.InvariantCulture) + ".json"), journal);
        UpdateFiles.Write(journalPath, journal);
        if (installation.FixtureMode && installation.FixturePauseState == state)
        {
            var marker = Path.Combine(installation.StateRoot, "fixture-paused-" + state);
            File.WriteAllText(marker, journal.JobId.ToString("N"));
            var deadline = DateTime.UtcNow.AddSeconds(120);
            while (!File.Exists(Path.Combine(installation.StateRoot, "fixture-continue-" + state)) && DateTime.UtcNow < deadline)
                Thread.Sleep(25);
        }
    }
    private string CurrentVersion()
    {
        if (OperatingSystem.IsWindows())
        {
            using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(installation.InstallRoot, "current.json")));
            return document.RootElement.GetProperty("version").GetString() ?? throw new InvalidDataException("No active release.");
        }
        var target = new DirectoryInfo(Path.Combine(installation.InstallRoot, "current")).ResolveLinkTarget(true);
        if (target is null || Path.GetDirectoryName(target.FullName) != Path.Combine(installation.InstallRoot, "releases"))
            throw new InvalidDataException("Active release pointer is outside owned versions.");
        return target.Name;
    }
    private string VersionRoot(string version)
    {
        if (Skillhold.SyncCore.PortablePath.NormalizeAndValidate(version) != version || version.Contains('/'))
            throw new InvalidDataException("Unsafe release version.");
        var parent = Path.Combine(installation.InstallRoot, OperatingSystem.IsWindows() ? "versions" : "releases");
        var root = Path.Combine(parent, version);
        foreach (var path in new[] { parent, root, root + ".stage" })
            if ((Directory.Exists(path) || File.Exists(path)) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("Release directories cannot be links.");
        return root;
    }
    private static byte[] HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return System.Security.Cryptography.SHA256.HashData(stream);
    }
    private static string AgentPath(string root) => Path.Combine(root, "bin", OperatingSystem.IsWindows() ? "Skillhold.Agent.exe" : "Skillhold.Agent");
    [LibraryImport("libc", EntryPoint = "rename", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int Rename(string source, string destination);
    private void Switch(string version)
    {
        if (OperatingSystem.IsWindows()) { WindowsLifecycle("switch", version); return; }
        var next = Path.Combine(installation.InstallRoot, "current.update");
        File.Delete(next);
        Directory.CreateSymbolicLink(next, VersionRoot(version));
        if (Rename(next, Path.Combine(installation.InstallRoot, "current")) != 0)
            throw new IOException("Active release pointer rename failed.");
    }
    private void Start(string version)
    {
        File.Delete(stopPath);
        File.Delete(healthPath);
        if (installation.Lifecycle == "task-scheduler") { WindowsLifecycle("start", version); return; }
        if (installation.Lifecycle == "systemd-user")
        {
            RunSystemctl("restart");
            return;
        }
        var info = new ProcessStartInfo(AgentPath(VersionRoot(version))) { UseShellExecute = false };
        foreach (var argument in new[] { "run", "--config-root", installation.ConfigRoot, "--data-root", installation.DataRoot }) info.ArgumentList.Add(argument);
        Process.Start(info)?.Dispose();
    }
    private void WindowsLifecycle(string action, string version)
    {
        var script = Path.Combine(installation.InstallRoot, "updater", "UpdateLifecycle.ps1");
        if (!File.Exists(script)) throw new IOException("Installed Windows lifecycle adapter is missing.");
        var info = new ProcessStartInfo("pwsh.exe") { UseShellExecute = false };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-File", script, "-Action", action,
            "-InstallRoot", installation.InstallRoot, "-DataRoot", installation.DataRoot, "-Version", version }) info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new IOException("Cannot start Windows lifecycle adapter.");
        if (!process.WaitForExit(30000) || process.ExitCode != 0) throw new IOException("Windows lifecycle operation failed.");
    }
    private void RunSystemctl(string action)
    {
        installation.Validate();
        var info = new ProcessStartInfo("/usr/bin/systemctl") { UseShellExecute = false };
        foreach (var argument in new[] { "--user", action, Path.GetFileName(installation.UnitPath!) }) info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new IOException("Cannot start lifecycle controller.");
        if (!process.WaitForExit(15000) || process.ExitCode != 0) throw new IOException("Lifecycle operation failed.");
    }
    private async Task WaitStoppedAsync(CancellationToken token)
    {
        if (installation.Lifecycle == "task-scheduler") WindowsLifecycle("stop", journal.OldVersion);
        if (installation.Lifecycle == "systemd-user") RunSystemctl("stop");
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            try
            {
                using var stream = new FileStream(Path.Combine(installation.StateRoot, "background-service.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                return;
            }
            catch (IOException) when (DateTime.UtcNow < deadline) { await Task.Delay(100, token); }
        }
    }
    private async Task<bool> WaitHealthyAsync(string version, CancellationToken token)
    {
        var deadline = DateTime.UtcNow.AddSeconds(installation.HealthTimeoutSeconds);
        while (DateTime.UtcNow < deadline)
        {
            if (IsHealthy(version)) return true;
            await Task.Delay(100, token);
        }
        return false;
    }
    private bool IsHealthy(string version)
    {
        if (!File.Exists(healthPath)) return false;
        var health = UpdateFiles.Read<LocalUpdateHealth>(healthPath);
        if (health.JobId != journal.JobId || health.Version != version || health.Nonce != journal.HealthNonce) return false;
        try { using var process = Process.GetProcessById(health.ProcessId); return !process.HasExited; }
        catch (ArgumentException) { return false; }
    }
    private void WriteOwnership(string root, string artifactHash, byte[] manifest)
    {
        var rows = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .Select(file => new
            {
                path = Path.GetRelativePath(root, file).Replace('\\', '/'),
                sha256 = Convert.ToHexStringLower(HashFile(file)),
                sizeBytes = new FileInfo(file).Length,
                mode = OperatingSystem.IsWindows() ? 0 : (int)File.GetUnixFileMode(file)
            })
            .OrderBy(row => row.path, StringComparer.Ordinal).ToArray();
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(Path.Combine(root, ".skillhold-artifact-sha256"), artifactHash + "\n");
            UpdateFiles.Write(Path.Combine(root, ".skillhold-release-files.json"), new
            {
                schemaVersion = 1,
                artifactSha256 = artifactHash,
                files = rows.Select(row => new { row.path, row.sha256, row.sizeBytes })
            });
        }
        else
        {
            var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(rows, ReleaseVerifier.JsonOptions);
            var treeHash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
            var manifestHash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(manifest));
            Directory.CreateDirectory(Path.Combine(root, "metadata"));
            File.WriteAllBytes(Path.Combine(root, "metadata", "release.json"), manifest);
            File.WriteAllText(Path.Combine(root, "metadata", "tree.sha256"), treeHash + "\n");
            File.WriteAllText(Path.Combine(root, ".skillhold-release"), $"version={journal.Version}\nartifactSha256={artifactHash}\nmanifestSha256={manifestHash}\ntreeSha256={treeHash}\ncomponent=client\n");
        }
    }
    private static void Extract(string archive, string root, string platform)
    {
        long total = 0; int count = 0;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Write(string name, Stream? source, long length, int mode)
        {
            try { _ = Skillhold.SyncCore.PortablePath.NormalizeAndValidate(name); }
            catch (Skillhold.SyncCore.PortablePathException exception) { throw new InvalidDataException("Unsafe release archive path.", exception); }
            if (!names.Add(name.Normalize()) || ++count > 20000 || (total += length) > 2L * 1024 * 1024 * 1024 || name.Contains('\\') || name.Split('/').Any(p => p is ".." or "." || p.Contains(':')) || Path.IsPathRooted(name))
                throw new InvalidDataException("Unsafe release archive entry.");
            var target = Path.GetFullPath(Path.Combine(root, name));
            if (!target.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal)) throw new InvalidDataException("Archive traversal.");
            if (source is null) { Directory.CreateDirectory(target); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var buffer = new byte[65536]; long written = 0; int read;
            while ((read = source.Read(buffer)) != 0)
            {
                written += read;
                if (written > length) throw new InvalidDataException("Expanded entry exceeds declared bytes.");
                output.Write(buffer, 0, read);
            }
            if (written != length) throw new InvalidDataException("Truncated archive entry.");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(target, (UnixFileMode)(mode & 511));
        }
        if (platform == "linux")
        {
            using var file = File.OpenRead(archive); using var gzip = new GZipStream(file, CompressionMode.Decompress); using var tar = new TarReader(gzip);
            TarEntry? entry;
            while ((entry = tar.GetNextEntry()) is not null)
            {
                if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.Directory)) throw new InvalidDataException("Archive links and special entries are forbidden.");
                Write(entry.Name.TrimEnd('/'), entry.DataStream, entry.Length, (int)entry.Mode);
            }
        }
        else
        {
            using var zip = ZipFile.OpenRead(archive);
            foreach (var entry in zip.Entries)
            {
                if (((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000) throw new InvalidDataException("Archive symlink.");
                using var input = entry.Name.Length == 0 ? null : entry.Open();
                Write(entry.FullName.TrimEnd('/'), input, entry.Length, 384);
            }
        }
    }
}
