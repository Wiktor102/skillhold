using System.IO.Compression;
using System.Text;
using Skillhold.Contracts;
using Skillhold.SyncCore;

namespace Skillhold.Runtime.Tests;

public sealed class PortableLibraryArchiveTests {
	[Fact]
	public void ZipRoundTripPreservesScriptBinaryAndExecutableMetadata() {
		var skillId = new SkillId(Guid.Parse("33333333-3333-3333-3333-333333333333"));
		var revisionId = new RevisionId(Guid.Parse("44444444-4444-4444-4444-444444444444"));
		var script = Encoding.UTF8.GetBytes("#!/bin/sh\r\necho never executed\n");
		var binary = new byte[] { 0x00, 0xFF, 0x01, 0x80, 0xFE };
		var original = PortableSkillSnapshot.Create(
			skillId,
			revisionId,
			"archive",
			[
				new PortableSkillFile("scripts/install.sh", script, isExecutable: true),
				new PortableSkillFile("assets/icon.bin", binary),
			]);

		var archive = PortableLibraryExporter.ExportZipToBytes(original);
		var imported = PortableLibraryIngestor.ImportZip(
			new MemoryStream(archive),
			"archive",
			skillId,
			revisionId);

		Assert.Equal(script, imported.GetFile("scripts/install.sh").Content.ToArray());
		Assert.Equal(binary, imported.GetFile("assets/icon.bin").Content.ToArray());
		Assert.True(imported.GetFile("scripts/install.sh").IsExecutable);
		Assert.Equal(original.ManifestSha256, imported.ManifestSha256);
		Assert.Equal(archive, PortableLibraryExporter.ExportZipToBytes(original));
	}

	[Theory]
	[InlineData("../escape.txt")]
	[InlineData("/absolute.txt")]
	[InlineData("C:/drive.txt")]
	[InlineData("folder/CON.txt")]
	[InlineData("folder/name:stream")]
	public void RejectsMaliciousArchivePathsBeforeReturningSnapshot(string entryName) {
		var archive = MakeArchive((zip, _) => AddEntry(zip, entryName, [1, 2, 3]));

		Assert.ThrowsAny<PortableLibraryValidationException>(() => PortableLibraryIngestor.ImportZip(
			new MemoryStream(archive),
			"malicious"));
	}

	[Fact]
	public void RejectsCaseCollidingArchiveEntries() {
		var archive = MakeArchive((zip, _) => {
			AddEntry(zip, "readme.md", [1]);
			AddEntry(zip, "README.md", [2]);
		});

		Assert.Throws<PortableLibraryValidationException>(() => PortableLibraryIngestor.ImportZip(
			new MemoryStream(archive),
			"collision"));
	}

	[Fact]
	public void RejectsZipSymlinkEntries() {
		var archive = MakeArchive((zip, _) => {
			var entry = zip.CreateEntry("escape", CompressionLevel.NoCompression);
			entry.ExternalAttributes = unchecked((int)(0xA000u << 16));
			using var output = entry.Open();
			output.Write(Encoding.UTF8.GetBytes("../../outside"));
		});

		var exception = Assert.Throws<PortableLibraryValidationException>(() => PortableLibraryIngestor.ImportZip(
			new MemoryStream(archive),
			"symlink"));
		Assert.Equal(PortableLibraryErrorCode.Symlink, exception.Code);
	}

	[Fact]
	public void RejectsFileDirectoryCollisions() {
		var archive = MakeArchive((zip, _) => {
			AddEntry(zip, "docs", [1]);
			AddEntry(zip, "docs/", []);
		});

		Assert.Throws<PortableLibraryValidationException>(() => PortableLibraryIngestor.ImportZip(
			new MemoryStream(archive),
			"collision"));
	}

	[Fact]
	public void ArchiveInputAndExpandedContentAreBounded() {
		var archive = MakeArchive((zip, _) => AddEntry(zip, "large.bin", [1, 2, 3, 4, 5]));
		var limits = new PortableLibraryLimits {
			MaxFileBytes = 4,
			MaxTotalBytes = 4,
			MaxArchiveBytes = archive.Length,
		};

		Assert.Throws<PortableLibraryLimitException>(() => PortableLibraryIngestor.ImportZip(
			new MemoryStream(archive),
			"large",
			limits: limits));
	}

	[Fact]
	public void RejectsTruncatedArchiveBeforeReturningContent() {
		var valid = MakeArchive((zip, _) => AddEntry(zip, "safe.txt", [1, 2, 3]));
		var truncated = valid[..^3];

		Assert.Throws<PortableLibraryValidationException>(() => PortableLibraryIngestor.ImportZip(
			new MemoryStream(truncated),
			"truncated"));
	}

	private static byte[] MakeArchive(Action<ZipArchive, MemoryStream> configure) {
		using var output = new MemoryStream();
		using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true, Encoding.UTF8)) {
			configure(zip, output);
		}

		return output.ToArray();
	}

	private static void AddEntry(ZipArchive zip, string name, byte[] content) {
		var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
		using var output = entry.Open();
		output.Write(content);
	}
}