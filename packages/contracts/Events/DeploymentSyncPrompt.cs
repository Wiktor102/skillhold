namespace Skillhold.Contracts.Events;

public sealed record DeploymentSyncPrompt(Guid EventId, int ProtocolVersion, Guid DeviceId, DateTimeOffset OccurredAt);
