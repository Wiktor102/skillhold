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
				var staged = await store.StageAsync(request);
				Assert.Equal(RevisionStoreOperationState.Staged, staged.State);
				Assert.Equal(3, staged.Manifest.Files.Count);

				var published = await store.PublishAsync(operationId);
				Assert.Equal(RevisionStoreOperationState.Published, published.State);
				await store.MarkDatabaseReadyAsync(operationId);
				var acknowledged = await store.AcknowledgeAsync(operationId);
				Assert.Equal(RevisionStoreOperationState.Acknowledged, acknowledged.State);

				var revision = await store.GetRevisionAsync(skillId, revisionId);
				Assert.NotNull(revision);
				Assert.Equal(script, await store.ReadFileAsync(skillId, revisionId, "scripts/check.sh"));
				Assert.Equal(binary, await store.ReadFileAsync(skillId, revisionId, "assets/data.bin"));
				Assert.Equal(
					Convert.ToHexString(SHA256.HashData(binary)).ToLowerInvariant(),
					revision!.Files.Single(file => file.Manifest.RelativePath == "assets/data.bin").Manifest.Sha256);
			}

			await using (var restarted = new RevisionFileStore(root)) {
				var report = await restarted.RecoverAsync();
				Assert.Contains(
					report.Operations,
					operation => operation.OperationId == operationId
						&& operation.State == RevisionStoreOperationState.Acknowledged);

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
					File.GetUnixFileMode(Path.Combine(root, "state.json")));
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
				var staged = await store.StageAsync(request);
				Assert.Contains(staged.Manifest.Files, file => file.RelativePath == "café.txt");
				await store.PublishAsync(request.OperationId);
			}
			await using var restarted = new RevisionFileStore(root);
			var recovered = await restarted.RecoverAsync();
			Assert.DoesNotContain(recovered.Operations, operation => operation.State == RevisionStoreOperationState.Corrupt);
			Assert.Equal("long"u8.ToArray(), await restarted.ReadFileAsync(request.SkillId, request.RevisionId, longPath));
			Assert.Equal("unicode"u8.ToArray(), await restarted.ReadFileAsync(request.SkillId, request.RevisionId, "café.txt"));
		} finally {
			DeleteTemporaryRoot(root);
		}
	}

	[Fact]
	public async Task HistoricalSnapshotsKeepTheirDecomposedUnicodeSpelling() {
		var root = CreateTemporaryRoot();
		try {
			var request = CreateRequest(SkillId.New(), RevisionId.New(), OperationId.New(),
				[new RevisionFileContent("café.txt", "legacy"u8.ToArray())]);
			await using (var store = new RevisionFileStore(root)) {
				await store.StageAsync(request);
				await store.PublishAsync(request.OperationId);
			}
			var revisionRoot = Path.Combine(root, "revisions", request.SkillId.ToString(), request.RevisionId.ToString());
			File.Move(Path.Combine(revisionRoot, "café.txt"), Path.Combine(revisionRoot, "cafe\u0301.txt"));
			foreach (var document in new[] {
				Path.Combine(revisionRoot, ".skillhold-manifest.json"),
				Path.Combine(root, "journal", request.OperationId + ".json"),
			}) {
				var json = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(document))!;
				json["manifest"]![0]!["relativePath"] = "cafe\u0301.txt";
				await File.WriteAllTextAsync(document, json.ToJsonString());
			}
			await using var restarted = new RevisionFileStore(root);
			var recovery = await restarted.RecoverAsync();
			Assert.DoesNotContain(recovery.Operations, operation => operation.State == RevisionStoreOperationState.Corrupt);
			Assert.Equal("legacy"u8.ToArray(), await restarted.ReadFileAsync(request.SkillId, request.RevisionId, "cafe\u0301.txt"));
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
			await Assert.ThrowsAsync<RevisionFileStoreValidationException>(() => store.StageAsync(request));
			var byteLimitRequest = CreateRequest(SkillId.New(), RevisionId.New(), OperationId.New(),
				[new RevisionFileContent(new string('é', 128), Array.Empty<byte>())]);
			await Assert.ThrowsAsync<RevisionFileStoreValidationException>(() => store.StageAsync(byteLimitRequest));
			Assert.Empty(Directory.EnumerateFiles(Path.Combine(root, "journal")));
		} finally {
			DeleteTemporaryRoot(root);
		}
	}

	[Theory]
	[InlineData(RevisionStoreCrashPoint.AfterStagingJournal)]
	[InlineData(RevisionStoreCrashPoint.AfterFileWrite)]
	[InlineData(RevisionStoreCrashPoint.AfterStagePrepared)]
	[InlineData(RevisionStoreCrashPoint.AfterPublicationJournal)]
	[InlineData(RevisionStoreCrashPoint.AfterPublicationMove)]
	[InlineData(RevisionStoreCrashPoint.AfterPublishedJournal)]
	[InlineData(RevisionStoreCrashPoint.AfterDatabaseReady)]
	[InlineData(RevisionStoreCrashPoint.AfterAcknowledgement)]
	public async Task RecoveryResolvesEveryInjectedBoundary(RevisionStoreCrashPoint crashPoint) {
		var root = CreateTemporaryRoot();
		try {
			var skillId = SkillId.New();
			var revisionId = RevisionId.New();
			var operationId = OperationId.New();
			var request = CreateRequest(
				skillId,
				revisionId,
				operationId,
				[new RevisionFileContent("payload.txt", Encoding.UTF8.GetBytes("durable fixture"))]);

			if (crashPoint is RevisionStoreCrashPoint.AfterStagingJournal
				or RevisionStoreCrashPoint.AfterFileWrite
				or RevisionStoreCrashPoint.AfterStagePrepared) {
				await using var crashingStore = new RevisionFileStore(
					root,
					crashInjector: new RevisionStoreCrashInjector(crashPoint));
				await Assert.ThrowsAsync<RevisionStoreCrashException>(
					() => crashingStore.StageAsync(request));
			} else {
				await using (var initial = new RevisionFileStore(root)) {
					await initial.StageAsync(request);
				}

				await using var crashingStore = new RevisionFileStore(
					root,
					crashInjector: new RevisionStoreCrashInjector(crashPoint));
				if (crashPoint is RevisionStoreCrashPoint.AfterPublicationJournal
					or RevisionStoreCrashPoint.AfterPublicationMove
					or RevisionStoreCrashPoint.AfterPublishedJournal) {
					await Assert.ThrowsAsync<RevisionStoreCrashException>(
						() => crashingStore.PublishAsync(operationId));
				} else {
					await crashingStore.PublishAsync(operationId);
					if (crashPoint == RevisionStoreCrashPoint.AfterDatabaseReady) {
						await Assert.ThrowsAsync<RevisionStoreCrashException>(
							() => crashingStore.MarkDatabaseReadyAsync(operationId));
					} else {
						await crashingStore.MarkDatabaseReadyAsync(operationId);
						await Assert.ThrowsAsync<RevisionStoreCrashException>(
							() => crashingStore.AcknowledgeAsync(operationId));
					}
				}
			}

			await using var restarted = new RevisionFileStore(root);
			var recovery = await restarted.RecoverAsync();
			var operation = await restarted.GetOperationAsync(operationId);
			Assert.NotNull(operation);
			Assert.DoesNotContain(recovery.Operations, item => item.State == RevisionStoreOperationState.Corrupt);

			if (crashPoint is RevisionStoreCrashPoint.AfterStagingJournal or RevisionStoreCrashPoint.AfterFileWrite) {
				Assert.Equal(RevisionStoreOperationState.Aborted, operation!.State);
				await restarted.StageAsync(request);
				await restarted.PublishAsync(operationId);
			} else if (crashPoint == RevisionStoreCrashPoint.AfterStagePrepared) {
				Assert.Equal(RevisionStoreOperationState.Staged, operation!.State);
				await restarted.PublishAsync(operationId);
			} else {
				Assert.True(
					operation!.State is RevisionStoreOperationState.Published
						or RevisionStoreOperationState.DatabaseReady
						or RevisionStoreOperationState.Acknowledged);
			}

			operation = await restarted.GetOperationAsync(operationId);
			if (operation!.State == RevisionStoreOperationState.Published) {
				await restarted.MarkDatabaseReadyAsync(operationId);
			}

			operation = await restarted.GetOperationAsync(operationId);
			if (operation!.State == RevisionStoreOperationState.DatabaseReady) {
				await restarted.AcknowledgeAsync(operationId);
			}

			Assert.Equal(
				Encoding.UTF8.GetBytes("durable fixture"),
				await restarted.ReadFileAsync(skillId, revisionId, "payload.txt"));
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

			var firstStage = await store.StageAsync(request);
			var duplicateStage = await store.StageAsync(request);
			Assert.False(firstStage.AlreadyStaged);
			Assert.True(duplicateStage.AlreadyStaged);

			var firstPublish = await store.PublishAsync(request.OperationId);
			var duplicatePublish = await store.PublishAsync(request.OperationId);
			Assert.False(firstPublish.AlreadyPublished);
			Assert.True(duplicatePublish.AlreadyPublished);

			await store.MarkDatabaseReadyAsync(request.OperationId);
			await store.MarkDatabaseReadyAsync(request.OperationId);
			await store.AcknowledgeAsync(request.OperationId);
			await store.AcknowledgeAsync(request.OperationId);

			var different = request with {
				Files = [new RevisionFileContent("one.txt", Encoding.UTF8.GetBytes("different"))],
			};
			await Assert.ThrowsAsync<RevisionFileStoreOperationException>(
				() => store.StageAsync(different));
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
	public async Task UnsafePathsAreRejectedBeforeAnyJournalIsCreated(string path) {
		var root = CreateTemporaryRoot();
		try {
			await using var store = new RevisionFileStore(root);
			var request = CreateRequest(
				SkillId.New(),
				RevisionId.New(),
				OperationId.New(),
				[new RevisionFileContent(path, Encoding.UTF8.GetBytes("unsafe"))]);
			await Assert.ThrowsAsync<RevisionFileStoreValidationException>(
				() => store.StageAsync(request));
			Assert.Empty(Directory.EnumerateFiles(Path.Combine(root, "journal")));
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
				() => store.StageAsync(collisionRequest));

			var unicodeCollisionRequest = CreateRequest(
				SkillId.New(),
				RevisionId.New(),
				OperationId.New(),
				[
					new RevisionFileContent("café.txt", "a"u8.ToArray()),
					new RevisionFileContent("cafe\u0301.txt", "b"u8.ToArray()),
				]);
			await Assert.ThrowsAsync<RevisionFileStoreValidationException>(
				() => store.StageAsync(unicodeCollisionRequest));

			var hashRequest = CreateRequest(
				SkillId.New(),
				RevisionId.New(),
				OperationId.New(),
				[new RevisionFileContent("hash.txt", "actual"u8.ToArray(), ExpectedSha256: new string('0', 64))]);
			await Assert.ThrowsAsync<RevisionFileStoreValidationException>(
				() => store.StageAsync(hashRequest));
		} finally {
			DeleteTemporaryRoot(root);
		}
	}

	[Fact]
	public async Task TamperedPublishedBytesAreRejectedOnReadAndRecovery() {
		var root = CreateTemporaryRoot();
		try {
			var request = CreateRequest(
				SkillId.New(),
				RevisionId.New(),
				OperationId.New(),
				[new RevisionFileContent("payload.txt", "original"u8.ToArray())]);
			await using (var store = new RevisionFileStore(root)) {
				await store.StageAsync(request);
				await store.PublishAsync(request.OperationId);
			}

			var payloadPath = Path.Combine(
				root,
				"revisions",
				request.SkillId.ToString(),
				request.RevisionId.ToString(),
				"payload.txt");
			await File.WriteAllTextAsync(payloadPath, "tampered");

			await using var restarted = new RevisionFileStore(root);
			await Assert.ThrowsAsync<RevisionFileStoreCorruptionException>(
				() => restarted.RecoverAsync());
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