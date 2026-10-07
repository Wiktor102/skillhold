using System.Security.Cryptography;
using System.Text.Json;
using Skillhold.Contracts;
using Skillhold.Contracts.Transport;
using Skillhold.ReleaseTrust;
using Skillhold.Updater;

namespace Skillhold.Runtime.Tests;

public sealed class UpdaterTests
{
    [Fact]
    public async Task InvalidSignatureNeverStopsOldServiceOrChangesLocalState()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        using var wrongSigner = RSA.Create(3072);
        var command = fixture.Command(wrongSigner);
        var result = await new UpdateEngine(fixture.Installation).RunAsync(command, CancellationToken.None);
        Assert.Equal("failed", result.State);
        Assert.Equal("1.0.0", new DirectoryInfo(Path.Combine(fixture.Installation.InstallRoot, "current")).ResolveLinkTarget(true)!.Name);
        Assert.Equal("unsent edit", await File.ReadAllTextAsync(fixture.EditPath));
        Assert.False(File.Exists(Path.Combine(fixture.Installation.StateRoot, "update-stop.json")));
    }

    [Fact]
    public async Task SingleJobLockRejectsConcurrentHelperBeforeAnyCheckpoint()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        using var held = new FileStream(Path.Combine(fixture.Installation.StateRoot, "updater.lock"), FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        await Assert.ThrowsAsync<IOException>(() => new UpdateEngine(fixture.Installation).RunAsync(fixture.Command(fixture.Signer), CancellationToken.None));
        Assert.False(File.Exists(Path.Combine(fixture.Installation.StateRoot, "update-journal.json")));
    }

    [Fact]
    public async Task ServerSuppliedOriginCannotOverridePinnedInstallation()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        var result = await new UpdateEngine(fixture.Installation).RunAsync(
            fixture.Command(fixture.Signer) with { ReleaseOrigin = "https://other.invalid/releases" }, CancellationToken.None);
        Assert.Equal("failed", result.State);
        Assert.Equal("unsent edit", await File.ReadAllTextAsync(fixture.EditPath));
    }

    [Fact]
    public async Task ExhaustedRollbackJournalDoesNotSpawnAFourthProcess()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        var command = fixture.Command(fixture.Signer);
        var journal = new UpdateJournal(command.Job.JobId, "1.0.0", "1.1.0", "rolling-back", 9,
            command, "local-health-failed", "fixture-nonce", 3);
        UpdateFiles.Write(Path.Combine(fixture.Installation.StateRoot, "update-journal.json"), journal);
        var result = await new UpdateEngine(fixture.Installation).RunAsync(null, CancellationToken.None);
        Assert.Equal("failed", result.State);
        Assert.Equal("rollback-health-failed", result.ErrorCode);
        Assert.Equal(3, result.RollbackAttempts);
        Assert.False(File.Exists(Path.Combine(fixture.Installation.StateRoot, "update-health.json")));
        Assert.Equal("1.0.0", new DirectoryInfo(Path.Combine(fixture.Installation.InstallRoot, "current")).ResolveLinkTarget(true)!.Name);
    }

    [Fact]
    public async Task LinuxOwnershipFingerprintMatchesInstallerCanonicalRows()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        using var wrongSigner = RSA.Create(3072);
        var command = fixture.Command(wrongSigner);
        var engine = new UpdateEngine(fixture.Installation);
        await engine.RunAsync(command, CancellationToken.None);
        var staging = Path.Combine(fixture.Installation.InstallRoot, "fingerprint-fixture");
        Directory.CreateDirectory(Path.Combine(staging, "bin"));
        var executable = Path.Combine(staging, "bin", "Skillhold.Agent");
        await File.WriteAllTextAsync(executable, "fixture executable");
        File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var writeOwnership = typeof(UpdateEngine).GetMethod("WriteOwnership", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        writeOwnership.Invoke(engine, [staging, new string('a', 64), Convert.FromBase64String(command.ManifestBase64)]);
        // Fixture digest produced with install.sh release_tree_hash's Python JSON row format.
        Assert.Equal("720b5991cb9ff51491263bbe849b3265f64de2f3c43230e90f2f1068591e75e4\n",
            await File.ReadAllTextAsync(Path.Combine(staging, "metadata", "tree.sha256")));
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "skillhold-updater-" + Guid.NewGuid().ToString("N"));
        public RSA Signer { get; } = RSA.Create(3072);
        public UpdateInstallation Installation { get; }
        public string EditPath { get; }
        public Fixture()
        {
            var install = Path.Combine(root, "app"); var config = Path.Combine(root, "config");
            var data = Path.Combine(root, "data"); var state = Path.Combine(data, "state");
            foreach (var path in new[] { install, config, data, state, Path.Combine(install, "releases", "1.0.0") }) Directory.CreateDirectory(path);
            Directory.CreateSymbolicLink(Path.Combine(install, "current"), Path.Combine(install, "releases", "1.0.0"));
            var key = Path.Combine(config, "release-public-key.pem"); File.WriteAllText(key, Signer.ExportSubjectPublicKeyInfoPem());
            var helper = Path.Combine(install, "helper"); File.WriteAllText(helper, "fixture");
            EditPath = Path.Combine(data, "pending-edit.txt"); File.WriteAllText(EditPath, "unsent edit");
            Installation = new(install, config, data, state, "http://127.0.0.1:1/releases", key, helper, "1.0.0", "process", FixtureMode: true);
        }
        public UpdateCommandResponse Command(RSA signer)
        {
            var manifest = new ReleaseManifest(1, "1.1.0", DateTimeOffset.UtcNow, new(1, 1),
                [new("client", "linux", "x64", "client.tar.gz", new string('a', 64), 1)], "production");
            var bytes = JsonSerializer.SerializeToUtf8Bytes(manifest, ReleaseVerifier.JsonOptions);
            var job = new UpdateJobResponse(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "1.1.0", "1.1.0", "downloading", 1,
                null, null, false, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
            return new(job, Installation.ReleaseOrigin, Convert.ToBase64String(bytes),
                Convert.ToBase64String(signer.SignData(bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pss)), ReleaseVerifier.KeyId(Signer.ExportSubjectPublicKeyInfoPem()));
        }
        public void Dispose() { Signer.Dispose(); Directory.Delete(root, true); }
    }
}
