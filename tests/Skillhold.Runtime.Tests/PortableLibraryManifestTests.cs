using System.Security.Cryptography;
using System.Text;
using Skillhold.Contracts;
using Skillhold.SyncCore;

namespace Skillhold.Runtime.Tests;

public sealed class PortableLibraryManifestTests
{
    private static readonly string[] ExpectedFileOrder = ["SKILL.md", "assets/blob.bin", "scripts/run.sh"];

    [Fact]
    public void CompleteSnapshotPreservesRawBytesAndBuildsDeterministicManifest()
    {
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
    public void SnapshotRejectsCaseUnicodeAndPrefixCollisions()
    {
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
    public void LimitsApplyBeforeSnapshotPublication()
    {
        var limits = new PortableLibraryLimits
        {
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
    public void FrontmatterTreatsComplexYamlAsDataAndNeverExecutesIt()
    {
        var metadata = FrontmatterMetadataExtractor.Extract(
            "---\nname: Safe\nrun: !ruby/object:Payload\ndescription: 'plain value'\n---\n");

        Assert.NotNull(metadata);
        Assert.Equal("Safe", metadata!.Name);
        Assert.Equal("plain value", metadata.Description);
        Assert.Null(metadata.Get("run"));
    }
}
