namespace Skillhold.Contracts.Transport;

// Inventory carries metadata only. Local files travel solely in explicit, online commands.
public sealed record TargetInventoryItem(
    string TargetId, string Availability, string DeploymentRoot,
    IReadOnlyList<string> DiscoveryRoots, IReadOnlyList<string> CoupledTargetIds,
    string? Constraint, bool ReloadVerified = false);

public sealed record LocalSkillInventoryItem(
    Guid SkillId, string Name, Guid? RevisionId, string Kind, string Status,
    string? TargetId = null, Guid? SourceSkillId = null, IReadOnlyList<string>? TargetIds = null);

public sealed record DeploymentInventoryRequest(
    IReadOnlyList<TargetInventoryItem> Targets,
    IReadOnlyList<LocalSkillInventoryItem> LocalSkills);

public sealed record SetDeploymentRequest(
    Guid OperationId, Guid? ExpectedOperationId, string Scope, bool Enabled, string Mode = "auto");

public sealed record DeploymentSelection(
    string TargetId, Guid SkillId, string Scope, bool Enabled, string Mode, Guid OperationId);

public sealed record DeploymentObservation(
    string TargetId, Guid SkillId, Guid OperationId, Guid? LocalRevisionId,
    Guid? AppliedRevisionId, string Status, string? ErrorCode = null);

public sealed record DeploymentStateResponse(
    IReadOnlyList<TargetInventoryItem> Targets,
    IReadOnlyList<LocalSkillInventoryItem> LocalSkills,
    IReadOnlyList<DeploymentSelection> Desired,
    IReadOnlyList<DeploymentObservation> Observed,
    DateTimeOffset? LastReportedAt, long ObservationSequence = 0);

public sealed record DeploymentObservationsRequest(IReadOnlyList<DeploymentObservation> Observations, long Sequence);

public sealed record LocalSkillCommandRequest(
    Guid OperationId, string Action, Guid SkillId, Guid? ExpectedRevisionId = null,
    string? Name = null, IReadOnlyList<LibraryFileInput>? Files = null);

public sealed record LocalSkillCommand(Guid RequestId, LocalSkillCommandRequest Request);
public sealed record LocalSkillCommandListResponse(IReadOnlyList<LocalSkillCommand> Commands);

public sealed record LocalSkillCommandResponse(
    string Status, Guid? SkillId = null, Guid? RevisionId = null, string? Name = null,
    IReadOnlyList<LibraryFileInput>? Files = null, string? ErrorCode = null);
