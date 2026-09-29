namespace Skillhold.Contracts.Transport;

public sealed record DeviceCreateSkillRequest(
    Guid OperationId,
    Guid SkillId,
    string Name,
    IReadOnlyList<LibraryFileInput> Files,
    string? Provenance = null);

public sealed record DeviceLibrarySnapshotResponse(
    Guid SkillId,
    Guid RevisionId,
    string Name,
    bool IsTombstone,
    IReadOnlyList<LibraryFileInput> Files);

public sealed record DeviceLibraryAcknowledgementRequest(
    Guid OperationId,
    Guid SkillId,
    Guid? LocalStoredRevisionId,
    string Status,
    string? ErrorCode = null,
    string? ErrorMessage = null);

public sealed record DeviceLibraryObservationResponse(
    Guid SkillId,
    Guid? LocalStoredRevisionId,
    Guid? AcknowledgedOperationId,
    string Status,
    string? ErrorCode,
    string? ErrorMessage,
    DateTimeOffset ObservedAt);

public sealed record DeviceLibraryObservationListResponse(
    IReadOnlyList<DeviceLibraryObservationResponse> Skills);
