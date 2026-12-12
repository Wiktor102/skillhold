using System.Diagnostics;
using Skillhold.Contracts;
using Skillhold.SyncCore;

namespace Skillhold.Runtime.Tests;

public sealed class LocalSyncScannerTests {
	[Fact]
	public void ScanPreservesRawBytesOfEveryFileIncludingDotSkillholdNames() {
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
		// Installed folders are the only copy, so every file belongs to the skill.
		Assert.Equal(4, result.Snapshot.Files.Count);
		Assert.Equal("metadata"u8.ToArray(), result.Snapshot.GetFile(".skillhold/state").Content.ToArray());
	}

	[UnixTheory]
	[InlineData("name:stream")]
	public void ScanRejectsInvalidPortablePaths(string relativePath) {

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

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void ScanLinkedRootPreservesNestedBytes(bool chained) {
		using var root = new TemporaryDirectory();
		var target = Directory.CreateDirectory(System.IO.Path.Combine(root.Path, "target"));
		var nested = Directory.CreateDirectory(System.IO.Path.Combine(target.FullName, "assets"));
		byte[] raw = [0, 255, 13, 10, 1];
		File.WriteAllBytes(System.IO.Path.Combine(nested.FullName, "data.bin"), raw);
		var link = System.IO.Path.Combine(root.Path, "skill");
		var destination = target.FullName;
		if (chained) {
			destination = System.IO.Path.Combine(root.Path, "intermediate");
			CreateDirectoryLink(destination, target.FullName);
		}
		CreateDirectoryLink(link, destination);

		var result = new LocalSkillScanner().ScanDetailed(link + System.IO.Path.DirectorySeparatorChar, SkillId.New());

		Assert.Equal("skill", result.Snapshot.Name);
		Assert.Single(result.Snapshot.Files);
		Assert.Equal(raw, result.Snapshot.GetFile("assets/data.bin").Content.ToArray());
		var strict = new LocalSkillScanner(new LocalSkillScannerOptions { AllowLinkedRoot = false });
		var error = Assert.Throws<PortableLibraryValidationException>(() => strict.Scan(link, SkillId.New()));
		Assert.Equal(PortableLibraryErrorCode.Symlink, error.Code);
	}

	private static void CreateDirectoryLink(string link, string target) {
		if (!OperatingSystem.IsWindows()) {
			Directory.CreateSymbolicLink(link, target);
			return;
		}

		using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /j \"{link}\" \"{target}\"") {
			CreateNoWindow = true,
			UseShellExecute = false,
		})!;
		Assert.True(process.WaitForExit(10_000), "Creating the test junction timed out.");
		Assert.Equal(0, process.ExitCode);
	}

	[UnixTheory]
	[InlineData(false)]
	[InlineData(true)]
	public void ScanRejectsLinkedRootWithoutDirectoryTarget(bool fileTarget) {
		using var root = new TemporaryDirectory();
		var target = System.IO.Path.Combine(root.Path, "target");
		if (fileTarget) {
			File.WriteAllBytes(target, [1]);
		}
		var link = System.IO.Path.Combine(root.Path, "skill");
		Directory.CreateSymbolicLink(link, target);

		Assert.Throws<DirectoryNotFoundException>(() => new LocalSkillScanner().Scan(link, SkillId.New()));
	}

	[UnixTheory]
	[InlineData(false)]
	[InlineData(true)]
	public void ScanLinkedRootRejectsInteriorLinks(bool directory) {
		using var root = new TemporaryDirectory();
		var target = Directory.CreateDirectory(System.IO.Path.Combine(root.Path, "target"));
		var outside = Directory.CreateDirectory(System.IO.Path.Combine(root.Path, "outside"));
		var file = System.IO.Path.Combine(outside.FullName, "data.bin");
		File.WriteAllBytes(file, [1, 2]);
		var interior = System.IO.Path.Combine(target.FullName, "interior");
		if (directory) {
			Directory.CreateSymbolicLink(interior, outside.FullName);
		} else {
			File.CreateSymbolicLink(interior, file);
		}
		var link = System.IO.Path.Combine(root.Path, "skill");
		Directory.CreateSymbolicLink(link, target.FullName);

		var error = Assert.Throws<PortableLibraryValidationException>(() =>
			new LocalSkillScanner().Scan(link, SkillId.New()));
		Assert.Equal(PortableLibraryErrorCode.Symlink, error.Code);
	}

	private sealed class TemporaryDirectory : IDisposable {
		public TemporaryDirectory() {
			Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"skillhold-scan-{Guid.NewGuid():N}");
			Directory.CreateDirectory(Path);
		}

		public string Path { get; }

		public void Dispose() {
			try {
				Directory.Delete(Path, recursive: true);
			} catch (DirectoryNotFoundException) {
			} catch (IOException) {
			} catch (UnauthorizedAccessException) {
			}
		}
	}
}