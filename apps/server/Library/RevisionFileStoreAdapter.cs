using Skillhold.Contracts;
using Skillhold.SyncCore;

namespace Skillhold.Server.Library;

internal sealed class RevisionFileStoreAdapter(
	RevisionFileStore store,
	PortableLibraryLimits limits) {
	public async Task PrepareAsync(
		PortableSkillSnapshot snapshot,
		Guid operationId,
		CancellationToken cancellationToken) {
		var request = new RevisionFileStoreRequest(
			snapshot.SkillId,
			snapshot.RevisionId,
			new OperationId(operationId),
			snapshot.Name,
			snapshot.Scope,
			snapshot.Files.Select(static file => new RevisionFileContent(
				file.RelativePath,
				file.Content,
				file.IsExecutable,
				file.Sha256)).ToArray(),
			snapshot.Manifest.Files);
		try {
			await store.SaveAsync(request, cancellationToken);
		} catch (RevisionFileStoreOperationException exception) {
			throw new LibraryException(409, "operation_reused", "The operation ID was already used for a different request.", exception);
		}
	}

	public async Task<PortableSkillSnapshot> ReadAsync(
		Guid skillId,
		Guid revisionId,
		CancellationToken cancellationToken) {
		try {
			var stored = await store.GetRevisionAsync(
				new SkillId(skillId),
				new RevisionId(revisionId),
				cancellationToken) ?? throw new LibraryException(
					503,
					"revision_content_missing",
					"The revision metadata exists, but its immutable content is unavailable.");
			return PortableSkillSnapshot.Create(
				stored.Manifest.SkillId,
				stored.Manifest.RevisionId,
				stored.Manifest.Name,
				stored.Files.Select(file => new PortableSkillFile(
					file.Manifest.RelativePath,
					file.Content,
					file.Manifest.IsExecutable,
					limits)),
				stored.Manifest.Scope,
				limits);
		} catch (Exception exception) when (exception is PortableLibraryValidationException or RevisionFileStoreValidationException or IOException or UnauthorizedAccessException) {
			throw new LibraryException(
				503,
				"revision_content_corrupt",
				"The stored revision failed manifest validation.",
				exception);
		}
	}
}