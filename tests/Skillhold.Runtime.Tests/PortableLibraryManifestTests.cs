using System.Security.Cryptography;
using System.Text;
using Skillhold.Contracts;
using Skillhold.SyncCore;

namespace Skillhold.Runtime.Tests;

public sealed class PortableLibraryManifestTests {
	private static readonly string[] ExpectedFileOrder = ["SKILL.md", "assets/blob.bin", "scripts/run.sh"];

	[Fact]
	public void CompleteSnapshotPreservesRawBytesAndBuildsDeterministicManifest() {
		var skillId = new SkillId(Guid.Parse("11111111-1111-1111-1111-111111111111"));
		var revisionId = new RevisionId(Guid.Parse("22222222-2222-2222-2222-222222222222"));
		var script = Encoding.UTF8.GetBytes("#!/bin/sh\r\nprintf 'raw bytes\\n'\n");
		var binary = new byte[] { 0x00, 0xFF, 0x10, 0x7F, 0x00 };

		var first = PortableSkillSnapshot.Create(
			skillId,
			revisionId,
			"roundtrip",
			[
				new PortableSkillFile("assets/blob.bin", binary),
				new PortableSkillFile(
					"SKILL.md",
					Encoding.UTF8.GetBytes("---\nname: Round trip\ndescription: Keeps bytes\n---\n# Body\n")),
				new PortableSkillFile("scripts/run.sh", script, isExecutable: true),
			]);
		var second = PortableSkillSnapshot.Create(
			skillId,
			revisionId,
			"roundtrip",
			[
				new PortableSkillFile("scripts/run.sh", script, isExecutable: true),
				new PortableSkillFile("assets/blob.bin", binary),
				new PortableSkillFile(
					"SKILL.md",
					Encoding.UTF8.GetBytes("---\nname: Round trip\ndescription: Keeps bytes\n---\n# Body\n")),
			]);

		Assert.Equal(first.ManifestJson, second.ManifestJson);
		Assert.Equal(first.ManifestSha256, second.ManifestSha256);
		Assert.Equal("Round trip", first.Frontmatter?.Name);
		Assert.Equal("Keeps bytes", first.Frontmatter?.Description);
		Assert.Equal(
			Convert.ToHexString(SHA256.HashData(binary)).ToLowerInvariant(),
			first.GetFile("assets/blob.bin").Sha256);
		Assert.Equal(binary, first.GetFile("assets/blob.bin").Content.ToArray());
		Assert.Equal(script, first.GetFile("scripts/run.sh").Content.ToArray());
		Assert.True(first.GetFile("scripts/run.sh").IsExecutable);
		Assert.Equal(
			ExpectedFileOrder,
			first.Files.Select(file => file.RelativePath).ToArray());
	}

	[Fact]
	public void SnapshotRejectsCaseUnicodeAndPrefixCollisions() {
		Assert.Throws<PortableLibraryValidationException>(() => PortableSkillSnapshot.FromFiles(
			"collision",
			[
				new PortableSkillFile("Readme.md", [1]),
				new PortableSkillFile("README.md", [2]),
			]));

		Assert.Throws<PortableLibraryValidationException>(() => PortableSkillSnapshot.FromFiles(
			"unicode collision",
			[
				new PortableSkillFile("caf\u00e9.txt", [1]),
				new PortableSkillFile("cafe\u0301.txt", [2]),
			]));

		Assert.Throws<PortableLibraryValidationException>(() => PortableSkillSnapshot.FromFiles(
			"prefix collision",
			[
				new PortableSkillFile("docs", [1]),
				new PortableSkillFile("docs/readme.md", [2]),
			]));
	}

	[Fact]
	public void LimitsApplyBeforeSnapshotPublication() {
		var limits = new PortableLibraryLimits {
			MaxFileCount = 1,
			MaxFileBytes = 4,
			MaxTotalBytes = 4,
		};

		Assert.Throws<PortableLibraryLimitException>(() => PortableSkillSnapshot.FromFiles(
			"too many",
			[
				new PortableSkillFile("one.txt", [1]),
				new PortableSkillFile("two.txt", [2]),
			],
			limits: limits));

		Assert.Throws<PortableLibraryLimitException>(() => PortableSkillSnapshot.FromFiles(
			"too large",
			[new PortableSkillFile("large.bin", [1, 2, 3, 4, 5])],
			limits: limits));
	}

	[Fact]
	public void FrontmatterTreatsComplexYamlAsDataAndNeverExecutesIt() {
		var metadata = FrontmatterMetadataExtractor.Extract(
			"---\nname: Safe\nrun: !ruby/object:Payload\nfolded: >-\ndescription: 'plain value'\n---\n");

		Assert.NotNull(metadata);
		Assert.Equal("Safe", metadata!.Name);
		Assert.Equal("plain value", metadata.Description);
		Assert.Null(metadata.Get("run"));
		Assert.Null(metadata.Get("folded"));
	}

	[Theory]
	[InlineData("description: >\n  First line.\n  Second line.", "First line. Second line.")]
	[InlineData("description: |\n  First line.\n\n    Second line.\n", "First line. Second line.")]
	[InlineData("description: >-\n  Folded", "Folded")]
	[InlineData("description: |+2 # comment\n  Kept\n\n", "Kept")]
	[InlineData("description: >2-\n    Indented", "Indented")]
	[InlineData("description: >\n  Use for:\n  name: other\n  # not a comment\n  ---\n  - end", "Use for: name: other # not a comment --- - end")]
	[InlineData("description: Plain text\n  that: continues\n  # a comment\n  here", "Plain text that: continues here")]
	[InlineData("description:\n  On the next line\n  and another", "On the next line and another")]
	[InlineData("description: \"Quoted \\\"text\\\"\n  # continues\"", "Quoted \"text\" # continues")]
	[InlineData("description: \"Escaped\\nbreak\"", "Escaped break")]
	[InlineData("description: 'It''s\n  quoted'", "It's quoted")]
	[InlineData("description: >\n", null)]
	[InlineData("description:\n  nested: value", null)]
	[InlineData("description: [a,\n  b]", null)]
	public void FrontmatterReadsMultiLineValuesAsOneLine(string field, string? expected) {
		foreach (var newline in new[] { "\n", "\r\n" }) {
			var metadata = FrontmatterMetadataExtractor.Extract($"---\nname: real\n{field}\nlicense: MIT\n---\n".Replace("\n", newline));

			Assert.NotNull(metadata);
			Assert.Equal("real", metadata!.Name);
			Assert.Equal(expected, metadata.Description);
			Assert.Equal("MIT", metadata.Get("license"));
		}
	}

	[Fact]
	public void FrontmatterNeverReadsNestedLinesAsFields() {
		var metadata = FrontmatterMetadataExtractor.Extract(
			"---\nname: real\ndescription: Kept\ntags:\n- one\n- two\nmetadata:\n  name: other\n  notes: |\n    ---\n    description: other\nrun: !tag\n  name: other\n---\n");

		Assert.Equal("real", metadata!.Name);
		Assert.Equal("Kept", metadata.Description);
		Assert.Equal(["description", "name"], metadata.Values.Keys.Order());
	}

	[Fact]
	public void FrontmatterStillDropsOversizedAndUnclosedMultiLineValues() {
		var oversized = string.Concat(Enumerable.Repeat("  aaaaaaaaaaaaaaaa\n", 1024));

		var metadata = FrontmatterMetadataExtractor.Extract($"---\nname: real\ndescription: >\n{oversized}---\n");
		Assert.Equal("real", metadata!.Name);
		Assert.Null(metadata.Description);
		Assert.Null(FrontmatterMetadataExtractor.Extract("---\nname: real\ndescription: >\n  open\n"));
	}
}