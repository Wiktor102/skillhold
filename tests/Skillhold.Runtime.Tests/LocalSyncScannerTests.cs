using Skillhold.Contracts;
using Skillhold.SyncCore;

namespace Skillhold.Runtime.Tests;

public sealed class LocalSyncScannerTests
{
    [Fact]
    public void ScanPreservesRawBytesAndSkipsSkillholdMetadata()
    {
        using var root = new TemporaryDirectory();
        var source = Directory.CreateDirectory(System.IO.Path.Combine(root.Path, "skill"));
        var raw = new byte[] { 0, 255, 13, 10, 1 };
        File.WriteAllBytes(System.IO.Path.Combine(source.FullName, "asset.bin"), raw);
        File.WriteAllText(System.IO.Path.Combine(source.FullName, ".skillhold-manifest.json"), "metadata");
        File.WriteAllText(System.IO.Path.Combine(source.FullName, ".skillhold-tmp-abandoned"), "metadata");
        var nested = Directory.CreateDirectory(System.IO.Path.Combine(source.FullName, ".skillhold"));
        File.WriteAllText(System.IO.Path.Combine(nested.FullName, "state"), "metadata");

        var result = new LocalSkillScanner().ScanDetailed(
            source.FullName,
            SkillId.New(),
            "scan",
            RevisionId.New());
        Assert.Equal(raw, result.Snapshot.GetFile("asset.bin").Content.ToArray());
        Assert.DoesNotContain(result.Snapshot.Files, file => file.RelativePath.Contains("skillhold", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(3, result.ExcludedMetadataPaths.Count);
    }

    [Theory]
    [InlineData("name:stream")]
    public void ScanRejectsInvalidPortablePaths(string relativePath)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var root = new TemporaryDirectory();
        var source = Directory.CreateDirectory(System.IO.Path.Combine(root.Path, "skill"));
        var path = System.IO.Path.Combine(source.FullName, relativePath.Replace('/', System.IO.Path.DirectorySeparatorChar));
        var parent = System.IO.Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(parent);
        File.WriteAllBytes(path, [1, 2, 3]);

        Assert.Throws<PortablePathException>(() => new LocalSkillScanner().Scan(
            source.FullName,
            SkillId.New(),
            "invalid"));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"skillhold-scan-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (DirectoryNotFoundException)
            {
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
