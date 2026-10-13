using System.Text.Json;
using Skillhold.Agent;
using Skillhold.Contracts;
using Xunit;

namespace Skillhold.Runtime.Tests;

public sealed class WorkingTreeRecoveryOwnershipTests : IDisposable {
	private readonly string root = Path.Combine(Path.GetTempPath(), "skillhold-recovery-" + Guid.NewGuid().ToString("N"));
	private readonly Guid skillId = Guid.NewGuid();
	private readonly Guid operation = Guid.NewGuid();
	private string State => Path.Combine(root, "state");
	private string Destination => Path.Combine(root, "shared", "owned");
	private string Stage => Path.Combine(State, "apply-staging", operation.ToString("N"));
	private string Retained => Path.Combine(State, "retained-working-trees", $"{skillId:D}-{operation:N}");
	private string Journal => Path.Combine(State, "apply-journals", $"{operation:N}.json");

	[Fact]
	public async Task MalformedJournalRemainsForInspectionWithoutBlockingValidCompletion() {
		await TreeAsync(Stage, "remote");
		WriteJournal(Stage, Destination, Retained);
		var malformed = Path.Combine(Path.GetDirectoryName(Journal)!, $"{Guid.NewGuid():N}.json");
		await File.WriteAllTextAsync(malformed, "{ malformed synthetic journal");
		var materializer = new WorkingTreeMaterializer(State);
		var pending = Assert.Single(await materializer.RecoverAsync(CancellationToken.None));
		materializer.Complete(pending.SkillId, pending.RevisionId!.Value);
		Assert.False(File.Exists(Journal));
		Assert.True(File.Exists(malformed));
		Assert.Equal("remote", await File.ReadAllTextAsync(Path.Combine(Destination, "SKILL.md")));
	}

	[Theory]
	[InlineData("stage")]
	[InlineData("destination")]
	[InlineData("retained")]
	[InlineData("operation")]
	[InlineData("kind")]
	[InlineData("identity")]
	public async Task ForgedJournalPreservesEveryTreeAndJournal(string field) {
		await TreeAsync(Stage, "staged");
		await TreeAsync(Destination, "previous");
		var foreign = Path.Combine(root, "unrelated");
		await TreeAsync(foreign, "unrelated");
		WriteJournal(field == "stage" ? foreign : Stage,
			field == "destination" ? foreign : Destination,
			field == "retained" ? foreign : Retained,
			field == "kind" ? "unknown" : "apply",
			field == "identity" ? Guid.NewGuid() : skillId);
		if (field == "operation") {
			File.Move(Journal, Path.Combine(Path.GetDirectoryName(Journal)!, $"{Guid.NewGuid():N}.json"));
		}
		try {
			Assert.Empty(await new WorkingTreeMaterializer(State).RecoverAsync(CancellationToken.None));
		} catch (IOException) when (field == "identity") { }
		Assert.Equal("unrelated", File.ReadAllText(Path.Combine(foreign, "SKILL.md")));
		Assert.Equal("previous", File.ReadAllText(Path.Combine(Destination, "SKILL.md")));
		Assert.Equal("staged", File.ReadAllText(Path.Combine(Stage, "SKILL.md")));
		Assert.Single(Directory.EnumerateFiles(Path.GetDirectoryName(Journal)!));
		Assert.False(Directory.Exists(Retained));
	}

	[UnixTheory]
	[InlineData("stage")]
	[InlineData("destination")]
	[InlineData("retained")]
	[InlineData("metadata")]
	[InlineData("state")]
	[InlineData("journal")]
	public async Task SymlinkPathsFailBeforeMutation(string field) {
		await TreeAsync(Stage, "staged");
		await TreeAsync(Destination, "previous");
		WriteJournal(Stage, Destination, Retained);
		var foreign = Path.Combine(root, "foreign");
		await TreeAsync(foreign, "unrelated");
		var link = field switch {
			"stage" => Stage,
			"destination" => Destination,
			"retained" => Retained,
			"metadata" => Path.Combine(Destination, ".skillhold"),
			"state" => State,
			_ => Journal,
		};
		if (field == "journal") {
			var foreignJournal = Path.Combine(foreign, "journal.json");
			File.Move(Journal, foreignJournal);
			File.CreateSymbolicLink(Journal, foreignJournal);
		} else {
			if (Directory.Exists(link)) Directory.Move(link, link + "-original");
			Directory.CreateSymbolicLink(link, foreign);
		}
		if (field == "destination") {
			Assert.Empty(await new WorkingTreeMaterializer(State).RecoverAsync(CancellationToken.None));
		} else {
			await Assert.ThrowsAsync<IOException>(() => new WorkingTreeMaterializer(State).RecoverAsync(CancellationToken.None));
		}
		Assert.Equal("unrelated", File.ReadAllText(Path.Combine(foreign, "SKILL.md")));
		if (field != "state") Assert.True(File.Exists(Journal));
		if (field is "retained" or "metadata" or "journal") {
			Assert.Equal("staged", File.ReadAllText(Path.Combine(Stage, "SKILL.md")));
			Assert.Equal("previous", File.ReadAllText(Path.Combine(Destination, "SKILL.md")));
		}
	}

	[Theory]
	[InlineData("staged")]
	[InlineData("displaced")]
	[InlineData("published")]
	public async Task ValidInterruptedApplyRecoversAndPreservesPreviousTree(string phase) {
		await TreeAsync(Stage, "remote");
		await TreeAsync(Destination, "previous");
		WriteJournal(Stage, Destination, Retained);
		if (phase != "staged") Directory.Move(Destination, Retained);
		if (phase == "published") Directory.Move(Stage, Destination);
		var pending = Assert.Single(await new WorkingTreeMaterializer(State).RecoverAsync(CancellationToken.None));
		Assert.Equal(new SkillId(skillId), pending.SkillId);
		Assert.Equal("remote", File.ReadAllText(Path.Combine(Destination, "SKILL.md")));
		Assert.Equal("previous", File.ReadAllText(Path.Combine(Retained, "SKILL.md")));
		Assert.False(Directory.Exists(Stage));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ValidInterruptedTombstoneRetainsOwnedTree(bool alreadyMoved) {
		await TreeAsync(Destination, "previous");
		var retained = Path.Combine(State, "retained-working-trees", $"{skillId:D}-deleted-{operation:N}");
		WriteJournal(string.Empty, Destination, retained, "tombstone");
		if (alreadyMoved) Directory.Move(Destination, retained);
		var pending = Assert.Single(await new WorkingTreeMaterializer(State).RecoverAsync(CancellationToken.None));
		Assert.True(pending.IsTombstone);
		Assert.False(Directory.Exists(Destination));
		Assert.Equal("previous", File.ReadAllText(Path.Combine(retained, "SKILL.md")));
	}

	[Theory]
	[InlineData("stage")]
	[InlineData("destination")]
	[InlineData("retained")]
	public async Task MismatchedTreeIdentityFailsBeforeMovingAnyTree(string tree) {
		await TreeAsync(Stage, "staged");
		await TreeAsync(Destination, "previous");
		await TreeAsync(Retained, "retained");
		var path = tree == "stage" ? Stage : tree == "destination" ? Destination : Retained;
		await WorkingTreeMaterializer.WriteIdentityAsync(path, Guid.NewGuid(), CancellationToken.None);
		WriteJournal(Stage, Destination, Retained);
		await Assert.ThrowsAsync<IOException>(() => new WorkingTreeMaterializer(State).RecoverAsync(CancellationToken.None));
		Assert.Equal("staged", File.ReadAllText(Path.Combine(Stage, "SKILL.md")));
		Assert.Equal("previous", File.ReadAllText(Path.Combine(Destination, "SKILL.md")));
		Assert.Equal("retained", File.ReadAllText(Path.Combine(Retained, "SKILL.md")));
		Assert.True(File.Exists(Journal));
	}

	private async Task TreeAsync(string path, string text) {
		Directory.CreateDirectory(path);
		await WorkingTreeMaterializer.WriteIdentityAsync(path, skillId, CancellationToken.None);
		File.WriteAllText(Path.Combine(path, "SKILL.md"), text);
	}

	private void WriteJournal(string stage, string destination, string retained, string kind = "apply", Guid? identity = null) {
		Directory.CreateDirectory(Path.GetDirectoryName(Journal)!);
		Directory.CreateDirectory(Path.GetDirectoryName(Retained)!);
		File.WriteAllText(Journal, JsonSerializer.Serialize(new {
			kind,
			skillId = identity ?? skillId,
			revisionId = Guid.NewGuid(),
			stagePath = stage,
			destinationPath = destination,
			retainedPath = retained,
		}));
	}

	public void Dispose() {
		if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
	}
}