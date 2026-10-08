namespace Skillhold.Contracts.Transport;

public sealed record ReleaseSummaryResponse(
    string ReleaseId,
    string Version,
    string TrustKeyId,
    int ProtocolMinimum,
    int ProtocolMaximum,
    IReadOnlyList<ReleaseArtifact> Artifacts);

public sealed record ReleaseCatalogResponse(
    IReadOnlyList<ReleaseSummaryResponse> Releases,
    string? UnavailableReason);

public sealed record CreateUpdateJobsRequest(
    Guid OperationId,
    string ReleaseId,
    IReadOnlyList<Guid> DeviceIds);

public sealed record UpdateJobResponse(
    Guid JobId,
    Guid OperationId,
    Guid DeviceId,
    string ReleaseId,
    string Version,
    string State,
    long Checkpoint,
    string? ErrorCode,
    string? ObservedVersion,
    bool LocalHealthy,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record UpdateJobListResponse(IReadOnlyList<UpdateJobResponse> Jobs);

// The client checks these exact signed bytes against its independently pinned key.
// The server never supplies an execution command or a replacement trust key.
public sealed record UpdateCommandResponse(
    UpdateJobResponse Job,
    string ReleaseOrigin,
    string ManifestBase64,
    string SignatureBase64,
    string TrustKeyId);

public sealed record ReportUpdateCheckpointRequest(
    long Checkpoint,
    string State,
    string? ErrorCode,
    string? ObservedVersion,
    bool LocalHealthy);
