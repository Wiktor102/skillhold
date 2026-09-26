namespace Skillhold.Contracts;

public sealed record DesiredDeploymentState(
    DeviceId DeviceId,
    TargetId TargetId,
    SkillId SkillId,
    RevisionId? RevisionId,
    bool Enabled,
    OperationId OperationId);

public enum DeploymentStatus
{
    Pending,
    Syncing,
    Applied,
    Offline,
    Conflict,
    Failed,
}

public sealed record ObservedDeploymentState(
    DeviceId DeviceId,
    TargetId TargetId,
    SkillId SkillId,
    RevisionId? LocalStoredRevisionId,
    RevisionId? AppliedRevisionId,
    OperationId? AcknowledgedOperationId,
    DeploymentStatus Status,
    string? ErrorCode,
    string? ErrorMessage);
