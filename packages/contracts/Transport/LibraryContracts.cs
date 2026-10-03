namespace Skillhold.Contracts.Transport;

public sealed record LibraryFileInput(
    string RelativePath,
    string ContentBase64,
    bool IsExecutable = false);

public sealed record CreateSkillRequest(
    Guid OperationId,
    string Name,
    IReadOnlyList<LibraryFileInput> Files,
    string? Provenance = null);

public sealed record PublishSkillRevisionRequest(
    Guid OperationId,
    Guid ExpectedBaseRevisionId,
    string Name,
    IReadOnlyList<LibraryFileInput> Files,
    string? Provenance = null);

public sealed record RenameSkillRequest(
    Guid OperationId,
    Guid ExpectedBaseRevisionId,
    string Name);

public sealed record DeleteSkillRequest(
    Guid OperationId,
    Guid ExpectedBaseRevisionId);

public sealed record RestoreSkillRequest(
    Guid OperationId,
    Guid ExpectedBaseRevisionId,
    Guid RevisionId);

public sealed record ImportSkillArchiveRequest(
    Guid OperationId,
    string Name,
    string ArchiveBase64,
    string? Provenance = null);

public sealed record ImportSkillPathRequest(
    Guid OperationId,
    string Name,
    string ApprovedPath,
    string? Provenance = null);

public enum LibraryConflictResolution
{
    KeepCanonical,
    UseIncoming,
    KeepBoth,
}

public sealed record ResolveLibraryConflictRequest(
    Guid OperationId,
    Guid ExpectedBaseRevisionId,
    LibraryConflictResolution Resolution,
    string? NewSkillName = null);

public sealed record LibraryFileEntry(
    string RelativePath,
    string Sha256,
    long SizeBytes,
    bool IsExecutable);

public sealed record LibrarySkillSummary(
    Guid SkillId,
    string Name,
    Guid RevisionId,
    bool IsDeleted,
    DateTimeOffset UpdatedAt,
    string? Description,
    string ValidationStatus);

public sealed record LibrarySkillDetail(
    LibrarySkillSummary Skill,
    IReadOnlyList<LibraryFileEntry> Files,
    string? Provenance);

public sealed record LibraryListResponse(
    IReadOnlyList<LibrarySkillSummary> Skills);

public sealed record LibraryRevisionSummary(
    Guid RevisionId,
    Guid? ParentRevisionId,
    string Name,
    bool IsTombstone,
    DateTimeOffset CreatedAt,
    Guid OperationId,
    string Source);

public sealed record LibraryHistoryResponse(
    Guid SkillId,
    IReadOnlyList<LibraryRevisionSummary> Revisions);

public sealed record LibraryMutationResponse(
    Guid OperationId,
    Guid SkillId,
    Guid? RevisionId,
    string Outcome,
    Guid? ConflictId = null);

public sealed record LibraryConflictResponse(
    Guid ConflictId,
    Guid SkillId,
    Guid CanonicalRevisionId,
    Guid IncomingRevisionId,
    Guid ExpectedBaseRevisionId,
    DateTimeOffset CreatedAt,
    string Status);

public sealed record LibraryConflictListResponse(
    IReadOnlyList<LibraryConflictResponse> Conflicts);

public sealed record LibraryChange(
    long Cursor,
    Guid EventId,
    string Kind,
    Guid SkillId,
    Guid RevisionId,
    Guid OperationId,
    DateTimeOffset CommittedAt,
    Guid? ConflictId = null,
    string? Source = null);

public sealed record LibraryChangeListResponse(
    long NextCursor,
    IReadOnlyList<LibraryChange> Changes);

public sealed record LibraryWatcherIssue(
    string Code,
    string? RelativePath,
    string Message,
    bool IsTransient);

public sealed record LibraryWatcherStatusResponse(
    string State,
    DateTimeOffset At,
    DateTimeOffset? LastValidScanAt,
    DateTimeOffset? LastPublishedChangeAt,
    IReadOnlyList<LibraryWatcherIssue> Issues,
    string? Message);
