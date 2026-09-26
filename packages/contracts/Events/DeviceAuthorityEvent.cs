namespace Skillhold.Contracts.Events;

public sealed record DeviceAuthorityEvent(
    Guid EventId,
    string EventType,
    Guid DeviceId,
    DateTimeOffset OccurredAt);
