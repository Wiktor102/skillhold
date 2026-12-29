namespace Skillhold.Contracts.Transport;

// Inventory carries metadata only, including the description from SKILL.md. Local files travel solely in explicit, online commands.
public sealed record TargetInventoryItem(
	string TargetId, string Availability, string DeploymentRoot,
	IReadOnlyList<string> DiscoveryRoots, IReadOnlyList<string> CoupledTargetIds,
	string? Constraint, bool ReloadVerified = false);

public sealed record LocalSkillInventoryItem(
	Guid SkillId, string Name, Guid? RevisionId, string Kind, string Status,
	string? TargetId = null, IReadOnlyList<string>? TargetIds = null,
	string? Location = null, Guid? SharedSkillId = null, string? Relationship = null,
	string? Description = null) {
	/// <summary>Devices shorten to this length. Servers reject a report with a longer one, so raising it breaks older servers.</summary>
	public const int MaxDescriptionLength = 500;
}

public sealed record DeploymentInventoryRequest(
	IReadOnlyList<TargetInventoryItem> Targets,
	IReadOnlyList<LocalSkillInventoryItem> LocalSkills);

public sealed record DeploymentSelection(
	string TargetId, Guid SkillId, bool Enabled, Guid OperationId,
	string Action = "follow", Guid? ExpectedSharedRevisionId = null,
	Guid? ExpectedLocalRevisionId = null, Guid? LocalSkillId = null);

public sealed record DeploymentObservation(
	string TargetId, Guid SkillId, Guid OperationId, Guid? LocalRevisionId,
	Guid? AppliedRevisionId, string Status, string? ErrorCode = null, Guid? LocalSkillId = null,
	bool? NeedsAttention = null, IReadOnlyList<string>? AllowedActions = null);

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
/// <summary><paramref name="Waiting"/> answers a held request: a command is queued and has not been handed out.</summary>
public sealed record LocalSkillCommandListResponse(IReadOnlyList<LocalSkillCommand> Commands, bool Waiting = false);

public sealed record LocalSkillCommandResponse(
	string Status, Guid? SkillId = null, Guid? RevisionId = null, string? Name = null,
	IReadOnlyList<LibraryFileInput>? Files = null, string? ErrorCode = null);
// Rare, explicit scope changes. Revisions guard both sides of a name collision.
public sealed record DeviceSkillActionRequest(
	Guid OperationId, Guid? ExpectedOperationId, string Action,
	Guid ExpectedSharedRevisionId, Guid? ExpectedLocalRevisionId = null, Guid? LocalSkillId = null);

public sealed record StopSharingRequest(
	Guid OperationId, Guid ExpectedSharedRevisionId, string Retention, Guid? KeepOnDeviceId = null);

public sealed record SkillSharingState(
	Guid SkillId, bool IsShared, Guid? OperationId = null,
	string? Retention = null, Guid? KeepOnDeviceId = null);