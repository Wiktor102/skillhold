using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Skillhold.Contracts;
using Skillhold.Server.Library;
using Xunit;

namespace Skillhold.Runtime.Tests;

public sealed class RevisionFileStoreTests {
	[Fact]
	public async Task PublishesCompleteBytesAndRetainsImmutableRevisionAfterRestart() {
		var root = CreateTemporaryRoot();
		try {
			var skillId = SkillId.New();
			var revisionId = RevisionId.New();
			var operationId = OperationId.New();
			var script = Encoding.UTF8.GetBytes("#!/bin/sh\nprintf 'fixture'\n");
			var binary = new byte[] { 0, 1, 2, 0xff, 0x80 };
			var request = CreateRequest(
				skillId,
				revisionId,
				operationId,
				[
					new RevisionFileContent("scripts/check.sh", script, IsExecutable: true),
					new RevisionFileContent("assets/data.bin", binary),
					new RevisionFileContent("SKILL.md", Encoding.UTF8.GetBytes("---\nname: fixture\n---\n")),
				]);

			await using (var store = new RevisionFileStore(root)) {
				await store.SaveAsync(request);

				var revision = await store.GetRevisionAsync(skillId, revisionId);
				Assert.NotNull(revision);
				Assert.Equal(script, await store.ReadFileAsync(skillId, revisionId, "scripts/check.sh"));
				Assert.Equal(binary, await store.ReadFileAsync(skillId, revisionId, "assets/data.bin"));
				Assert.Equal(
					Convert.ToHexString(SHA256.HashData(binary)).ToLowerInvariant(),
					revision!.Files.Single(file => file.Manifest.RelativePath == "assets/data.bin").Manifest.Sha256);
			}

			await using (var restarted = new RevisionFileStore(root)) {
				await restarted.RecoverAsync();

				var revision = await restarted.GetRevisionAsync(skillId, revisionId);
				Assert.NotNull(revision);
				Assert.Equal(script, await restarted.ReadFileAsync(skillId, revisionId, "scripts/check.sh"));
				Assert.Equal(binary, await restarted.ReadFileAsync(skillId, revisionId, "assets/data.bin"));
			}

			Assert.Empty(Directory.EnumerateDirectories(Path.Combine(root, "staging")));
			if (!OperatingSystem.IsWindows()) {
				Assert.Equal(
					UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
					File.GetUnixFileMode(root));
				Assert.Equal(
					UnixFileMode.UserRead | UnixFileMode.UserWrite,
					File.GetUnixFileMode(Path.Combine(root, "revisions", skillId.ToString(), revisionId.ToString(), ".skillhold-manifest.json")));
				Assert.Equal(
					UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
					File.GetUnixFileMode(Path.Combine(root, "revisions")));
			}
		} finally {
			DeleteTemporaryRoot(root);
		}
	}

	[Fact]
	public async Task NewRevisionsUsePortableUtf8PathsAndSurviveRecovery() {
		var root = CreateTemporaryRoot();
		try {
			var longPath = string.Join('/', Enumerable.Repeat(new string('a', 100), 5)) + "/" + new string('b', 27);
			var request = CreateRequest(SkillId.New(), RevisionId.New(), OperationId.New(),
				[new RevisionFileContent(longPath, "long"u8.ToArray()),
				 new RevisionFileContent("cafe\u0301.txt", "unicode"u8.ToArray())]);
			await using (var store = new RevisionFileStore(root)) {
				await store.SaveAsync(request);
				var revision = await store.GetRevisionAsync(request.SkillId, request.RevisionId);
				Assert.Contains(revision!.Manifest.Files, file => file.RelativePath == "café.txt");
			}
			await using var restarted = new RevisionFileStore(root);
			await restarted.RecoverAsync();
			Assert.Equal("long"u8.ToArray(), await restarted.ReadFileAsync(request.SkillId, request.RevisionId, longPath));
			Assert.Equal("unicode"u8.ToArray(), await restarted.ReadFileAsync(request.SkillId, request.RevisionId, "café.txt"));
		} finally {
			DeleteTemporaryRoot(root);
		}
	}

	[Theory]
	[InlineData("Ａ.txt", "A.txt")]
	[InlineData("COM¹.txt", "safe.txt")]
	[InlineData("con.txt", "safe.txt")]
	public async Task NewRevisionsRejectCompatibilityCollisionsAndReservedNames(string first, string second) {
		var root = CreateTemporaryRoot();
		try {
			await using var store = new RevisionFileStore(root);
			var request = CreateRequest(SkillId.New(), RevisionId.New(), OperationId.New(),
				[new RevisionFileContent(first, Array.Empty<byte>()), new RevisionFileContent(second, Array.Empty<byte>())]);
			await Assert.ThrowsAsync<RevisionFileStoreValidationException>(() => store.SaveAsync(request));
			var byteLimitRequest = CreateRequest(SkillId.New(), RevisionId.New(), OperationId.New(),
				[new RevisionFileContent(new string('é', 128), Array.Empty<byte>())]);
			await Assert.ThrowsAsync<RevisionFileStoreValidationException>(() => store.SaveAsync(byteLimitRequest));
			Assert.False(Directory.Exists(Path.Combine(root, "journal")));
		} finally {
			DeleteTemporaryRoot(root);
		}
	}

	[Theory]
	[InlineData(RevisionStoreCrashPoint.AfterFileWrite)]
	[InlineData(RevisionStoreCrashPoint.AfterStagePrepared)]
	[InlineData(RevisionStoreCrashPoint.AfterPublicationMove)]
	public async Task InterruptedSaveCanBeRetriedAfterStartup(RevisionStoreCrashPoint crashPoint) {
		var root = CreateTemporaryRoot();
		try {
			var request = CreateRequest(SkillId.New(), RevisionId.New(), OperationId.New(),
				[new RevisionFileContent("payload.txt", "durable fixture"u8.ToArray())]);
			await using (var crashing = new RevisionFileStore(root,
				crashInjector: new RevisionStoreCrashInjector(crashPoint))) {
				await Assert.ThrowsAsync<RevisionStoreCrashException>(() => crashing.SaveAsync(request));
			}
			var finalPath = Path.Combine(root, "revisions", request.SkillId.ToString(), request.RevisionId.ToString());
			Assert.Equal(crashPoint == RevisionStoreCrashPoint.AfterPublicationMove, Directory.Exists(finalPath));
			await using var restarted = new RevisionFileStore(root);
			await restarted.RecoverAsync();
			Assert.Empty(Directory.EnumerateDirectories(Path.Combine(root, "staging")));
			await restarted.SaveAsync(request);
			Assert.Equal("durable fixture"u8.ToArray(), await restarted.ReadFileAsync(request.SkillId, request.RevisionId, "payload.txt"));
		} finally {
			DeleteTemporaryRoot(root);
		}
	}

	[Fact]
	public async Task DuplicateOperationIsIdempotentButDifferentPayloadIsRejected() {
		var root = CreateTemporaryRoot();
		try {
			var request = CreateRequest(
				SkillId.New(),
				RevisionId.New(),
				OperationId.New(),
				[new RevisionFileContent("one.txt", Encoding.UTF8.GetBytes("one"))]);
			await using var store = new RevisionFileStore(root);

			await store.SaveAsync(request);
			var path = Path.Combine(root, "revisions", request.SkillId.ToString(), request.RevisionId.ToString(), "one.txt");
			var modified = System.IO.File.GetLastWriteTimeUtc(path);
			await store.SaveAsync(request);
			Assert.Equal(modified, System.IO.File.GetLastWriteTimeUtc(path));

			var different = request with {
				Files = [new RevisionFileContent("one.txt", Encoding.UTF8.GetBytes("different"))],
			};
			await Assert.ThrowsAsync<RevisionFileStoreOperationException>(
				() => store.SaveAsync(different));
			Assert.Equal("one", await File.ReadAllTextAsync(path));
			Assert.Equal(modified, File.GetLastWriteTimeUtc(path));
		} finally {
			DeleteTemporaryRoot(root);
		}
	}

	[Theory]
	[InlineData("../escape.txt")]
	[InlineData("/absolute.txt")]
	[InlineData("folder//file.txt")]
	[InlineData("folder/../file.txt")]
	[InlineData("CON")]
	[InlineData("folder/name:stream")]
	[InlineData("folder/trailing. ")]
	public async Task UnsafePathsAreRejectedBeforeAnyFilesAreWritten(string path) {
		var root = CreateTemporaryRoot();
		try {
			await using var store = new RevisionFileStore(root);
			var request = CreateRequest(
				SkillId.New(),
				RevisionId.New(),
				OperationId.New(),
				[new RevisionFileContent(path, Encoding.UTF8.GetBytes("unsafe"))]);
			await Assert.ThrowsAsync<RevisionFileStoreValidationException>(
				() => store.SaveAsync(request));
			Assert.False(Directory.Exists(Path.Combine(root, "journal")));
			Assert.Empty(Directory.EnumerateFiles(Path.Combine(root, "revisions"), "*", SearchOption.AllDirectories));
		} finally {
			DeleteTemporaryRoot(root);
		}
	}

	[Fact]
	public async Task CaseAndUnicodeCollisionsAndHashMismatchesAreRejected() {
		var root = CreateTemporaryRoot();
		try {
			await using var store = new RevisionFileStore(root);
			var collisionRequest = CreateRequest(
				SkillId.New(),
				RevisionId.New(),
				OperationId.New(),
				[
					new RevisionFileContent("Readme.md", "a"u8.ToArray()),
					new RevisionFileContent("README.MD", "b"u8.ToArray()),
				]);
			await Assert.ThrowsAsync<RevisionFileStoreValidationException>(
				() => store.SaveAsync(collisionRequest));

			var unicodeCollisionRequest = CreateRequest(
				SkillId.New(),
				RevisionId.New(),
				OperationId.New(),
				[
					new RevisionFileContent("café.txt", "a"u8.ToArray()),
					new RevisionFileContent("cafe\u0301.txt", "b"u8.ToArray()),
				]);
			await Assert.ThrowsAsync<RevisionFileStoreValidationException>(
				() => store.SaveAsync(unicodeCollisionRequest));

			var hashRequest = CreateRequest(
				SkillId.New(),
				RevisionId.New(),
				OperationId.New(),
				[new RevisionFileContent("hash.txt", "actual"u8.ToArray(), ExpectedSha256: new string('0', 64))]);
			await Assert.ThrowsAsync<RevisionFileStoreValidationException>(
				() => store.SaveAsync(hashRequest));
		} finally {
			DeleteTemporaryRoot(root);
		}
	}

	[Fact]
	public async Task TamperedPublishedBytesDoNotStopStartupButAreRejectedOnRead() {
		var root = CreateTemporaryRoot();
		try {
			var request = CreateRequest(
				SkillId.New(),
				RevisionId.New(),
				OperationId.New(),
				[new RevisionFileContent("payload.txt", "original"u8.ToArray())]);
			await using (var store = new RevisionFileStore(root)) {
				await store.SaveAsync(request);
			}

			var payloadPath = Path.Combine(
				root,
				"revisions",
				request.SkillId.ToString(),
				request.RevisionId.ToString(),
				"payload.txt");
			await File.WriteAllTextAsync(payloadPath, "tampered");

			await using var restarted = new RevisionFileStore(root);
			await restarted.RecoverAsync();
			await Assert.ThrowsAsync<RevisionFileStoreCorruptionException>(
				() => restarted.GetRevisionAsync(request.SkillId, request.RevisionId));
		} finally {
			DeleteTemporaryRoot(root);
		}
	}

	[Fact]
	public async Task LegacyStoreIsReadAndExtendedWithoutChangingJournalsOrState() {
		var root = CreateTemporaryRoot();
		try {
			var skillId = new SkillId(Guid.Parse("11111111-1111-1111-1111-111111111111"));
			var revisionId = new RevisionId(Guid.Parse("22222222-2222-2222-2222-222222222222"));
			var directory = Path.Combine(root, "revisions", skillId.ToString(), revisionId.ToString());
			Directory.CreateDirectory(directory);
			await File.WriteAllTextAsync(Path.Combine(directory, "payload.txt"), "legacy");
			await File.WriteAllTextAsync(Path.Combine(directory, ".skillhold-manifest.json"),
				"""{"formatVersion":1,"skillId":"11111111-1111-1111-1111-111111111111","revisionId":"22222222-2222-2222-2222-222222222222","operationId":"33333333-3333-3333-3333-333333333333","name":"legacy fixture","scope":"Shared","tombstoneRevisionId":null,"manifest":[{"relativePath":"payload.txt","sha256":"c49fea7425fa7f8699897a97c159c6690267d9003bb78c53fafa8fc15c325d84","sizeBytes":6,"isExecutable":false}],"requestDigest":"3ba33cdd43e46b3fa717a130531d0a97b6df49b1619ba244c0878c7769cbb7dc"}""");
			Directory.CreateDirectory(Path.Combine(root, "journal"));
			var journalPath = Path.Combine(root, "journal", "33333333-3333-3333-3333-333333333333.json");
			const string journal = """{"formatVersion":1,"skillId":"11111111-1111-1111-1111-111111111111","revisionId":"22222222-2222-2222-2222-222222222222","operationId":"33333333-3333-3333-3333-333333333333","name":"legacy fixture","scope":"Shared","tombstoneRevisionId":null,"manifest":[{"relativePath":"payload.txt","sha256":"c49fea7425fa7f8699897a97c159c6690267d9003bb78c53fafa8fc15c325d84","sizeBytes":6,"isExecutable":false}],"requestDigest":"3ba33cdd43e46b3fa717a130531d0a97b6df49b1619ba244c0878c7769cbb7dc","state":"Acknowledged","createdAt":"2026-09-21T00:00:00+00:00","updatedAt":"2026-09-21T00:00:00+00:00"}""";
			const string state = """{"formatVersion":1,"operations":[{"operationId":"33333333-3333-3333-3333-333333333333","skillId":"11111111-1111-1111-1111-111111111111","revisionId":"22222222-2222-2222-2222-222222222222","state":"Acknowledged","updatedAt":"2026-09-21T00:00:00+00:00"}]}""";
			await File.WriteAllTextAsync(journalPath, journal);
			await File.WriteAllTextAsync(Path.Combine(root, "state.json"), state);
			var stage = Path.Combine(root, "staging", "33333333-3333-3333-3333-333333333333");
			Directory.CreateDirectory(stage);
			await File.WriteAllTextAsync(Path.Combine(stage, "partial.txt"), "interrupted");
			await using (var store = new RevisionFileStore(root)) {
				await store.RecoverAsync();
				Assert.Equal("legacy"u8.ToArray(), await store.ReadFileAsync(skillId, revisionId, "payload.txt"));
				await store.SaveAsync(CreateRequest(SkillId.New(), RevisionId.New(), OperationId.New(),
					[new RevisionFileContent("new.txt", "new"u8.ToArray())]));
				Assert.False(Directory.Exists(stage));
			}
			Assert.Equal(journal, await File.ReadAllTextAsync(journalPath));
			Assert.Equal(state, await File.ReadAllTextAsync(Path.Combine(root, "state.json")));
			Assert.Single(Directory.EnumerateFiles(Path.Combine(root, "journal")));
			// These files are ignored even when an old interrupted write left invalid JSON.
			await File.WriteAllTextAsync(journalPath, "interrupted");
			await File.WriteAllTextAsync(Path.Combine(root, "state.json"), "interrupted");
			await using var restarted = new RevisionFileStore(root);
			await restarted.RecoverAsync();
			Assert.Equal("legacy"u8.ToArray(), await restarted.ReadFileAsync(skillId, revisionId, "payload.txt"));
		} finally {
			DeleteTemporaryRoot(root);
		}
	}

	[Theory]
	[InlineData("file")]
	[InlineData("revision")]
	[InlineData("stage")]
	[InlineData("ancestor")]
	public async Task LinksCannotRedirectReadsWritesOrCleanup(string target) {
		if (OperatingSystem.IsWindows()) {
			return; // Creating Windows links requires privileges; this fixture exercises Unix links.
		}
		var root = CreateTemporaryRoot();
		var outside = CreateTemporaryRoot();
		try {
			var request = CreateRequest(SkillId.New(), RevisionId.New(), OperationId.New(),
				[new RevisionFileContent("payload.txt", "original"u8.ToArray())]);
			await File.WriteAllTextAsync(Path.Combine(outside, "payload.txt"), "original");
			var revision = Path.Combine(root, "revisions", request.SkillId.ToString(), request.RevisionId.ToString());
			await using (var store = new RevisionFileStore(root)) {
				await store.SaveAsync(request);
			}
			if (target == "file") {
				File.Delete(Path.Combine(revision, "payload.txt"));
				File.CreateSymbolicLink(Path.Combine(revision, "payload.txt"), Path.Combine(outside, "payload.txt"));
			} else if (target == "revision") {
				Directory.Delete(revision, true);
				Directory.CreateSymbolicLink(revision, outside);
			} else if (target == "stage") {
				Directory.CreateSymbolicLink(Path.Combine(root, "staging", request.OperationId.ToString()), outside);
			} else {
				Directory.CreateSymbolicLink(Path.Combine(root, "linked"), outside);
				Assert.Throws<RevisionFileStoreValidationException>(() => new RevisionFileStore(Path.Combine(root, "linked", "store")));
				Assert.False(Directory.Exists(Path.Combine(outside, "store")));
				return;
			}
			await using var restarted = new RevisionFileStore(root);
			if (target == "stage") {
				await Assert.ThrowsAsync<RevisionFileStoreCorruptionException>(() => restarted.RecoverAsync());
			} else {
				await restarted.RecoverAsync();
				await Assert.ThrowsAsync<RevisionFileStoreCorruptionException>(() => restarted.GetRevisionAsync(request.SkillId, request.RevisionId));
				await Assert.ThrowsAsync<RevisionFileStoreCorruptionException>(() => restarted.SaveAsync(request));
			}
			Assert.Equal("original", await File.ReadAllTextAsync(Path.Combine(outside, "payload.txt")));
		} finally {
			DeleteTemporaryRoot(root);
			DeleteTemporaryRoot(outside);
		}
	}

	[Fact]
	public async Task LimitsAreEnforcedBeforeWriting() {
		var root = CreateTemporaryRoot();
		try {
			await using var store = new RevisionFileStore(root, new RevisionFileStoreOptions {
				MaxFileBytes = 3,
				MaxTotalBytes = 4,
				MaxFileCount = 2,
			});
			foreach (var files in new RevisionFileContent[][] {
				[new("big.txt", "large"u8.ToArray())],
				[new("a", "one"u8.ToArray()), new("b", "two"u8.ToArray())],
				[new("a", Array.Empty<byte>()), new("b", Array.Empty<byte>()), new("c", Array.Empty<byte>())],
			}) {
				await Assert.ThrowsAsync<RevisionFileStoreValidationException>(() => store.SaveAsync(
					CreateRequest(SkillId.New(), RevisionId.New(), OperationId.New(), files)));
			}
			Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(root, "staging")));
			Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(root, "revisions")));
		} finally {
			DeleteTemporaryRoot(root);
		}
	}

	[Fact]
	public void RootMustBeAbsoluteAndDedicated() {
		Assert.Throws<ArgumentException>(() => new RevisionFileStore("relative-root"));
		Assert.Throws<ArgumentException>(() => new RevisionFileStore(Path.GetPathRoot(Path.GetFullPath("."))!));
	}

	private static RevisionFileStoreRequest CreateRequest(
		SkillId skillId,
		RevisionId revisionId,
		OperationId operationId,
		IReadOnlyList<RevisionFileContent> files) {
		return new RevisionFileStoreRequest(
			skillId,
			revisionId,
			operationId,
			"fixture skill",
			SkillScope.Shared,
			files);
	}

	private static string CreateTemporaryRoot() {
		var root = Path.Combine(Path.GetTempPath(), $"skillhold-revision-store-{Guid.NewGuid():N}");
		Directory.CreateDirectory(root);
		return root;
	}

	private static void DeleteTemporaryRoot(string root) {
		if (Directory.Exists(root)) {
			Directory.Delete(root, recursive: true);
		}
	}
}