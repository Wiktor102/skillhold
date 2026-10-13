using Skillhold.SyncCore;

namespace Skillhold.Runtime.Tests;

public sealed class PortableLibraryPathTests {
	[Theory]
	[InlineData("../escape")]
	[InlineData("..\\escape")]
	[InlineData("/absolute")]
	[InlineData("\\\\server\\share\\file")]
	[InlineData("\\\\?\\C:\\file")]
	[InlineData("C:\\file")]
	[InlineData("file.txt:secret")]
	[InlineData("folder/./file.txt")]
	[InlineData("folder//file.txt")]
	[InlineData("CON.txt")]
	[InlineData("CON .txt")]
	[InlineData("folder/LPT1.log")]
	[InlineData("folder/name.")]
	[InlineData("folder/name ")]
	[InlineData("folder/na\u0001me")]
	[InlineData("folder/name?.txt")]
	public void RejectsNonPortablePath(string path) {
		var exception = Assert.Throws<PortablePathException>(() => PortablePath.NormalizeAndValidate(path));
		Assert.NotNull(exception.Path);
	}

	[Fact]
	public void CanonicalizesWindowsSeparatorsAndExposesCollisionKey() {
		Assert.Equal("docs/readme.md", PortablePath.NormalizeAndValidate("docs\\readme.md"));
		Assert.Equal(
			PortablePath.GetCollisionKey("caf\u00e9.txt"),
			PortablePath.GetCollisionKey("cafe\u0301.txt"));

		Assert.True(
			PortablePath.TryNormalizeAndValidate("safe/file.txt", out var normalized, out var error));
		Assert.Equal("safe/file.txt", normalized);
		Assert.Null(error);
	}

	[Fact]
	public void AcceptsLongPortablePathsAndRejectsCompatibilityCollisions() {
		var path = string.Join('/', Enumerable.Repeat(new string('a', 100), 5)) + "/" + new string('b', 27);
		Assert.Equal(532, path.Length);
		Assert.Equal(path, PortablePath.NormalizeAndValidate(path));
		Assert.Throws<PortablePathException>(() => PortablePath.NormalizeAndValidate(new string('é', 128)));
		Assert.Equal(PortablePath.GetCollisionKey("A.txt"), PortablePath.GetCollisionKey("Ａ.txt"));
		Assert.Throws<PortableLibraryValidationException>(() => PortableSkillSnapshot.Create(
			Skillhold.Contracts.SkillId.New(), Skillhold.Contracts.RevisionId.New(), "fixture",
			[new PortableSkillFile("A.txt", []), new PortableSkillFile("Ａ.txt", [])]));
	}

	[Fact]
	public void EnforcesUtf8PathLimits() {
		var limits = new PortableLibraryLimits {
			MaxPathBytes = 8,
			MaxSegmentBytes = 8,
		};

		Assert.Throws<PortablePathException>(() => PortablePath.NormalizeAndValidate("123456789", limits));
		Assert.Throws<PortablePathException>(() => PortablePath.NormalizeAndValidate("ok/123456789", limits));
	}
}