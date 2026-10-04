namespace Skillhold.Contracts.Transport;

// Local activity contains identity/revision metadata only, never file contents.
public sealed record LocalActivityItem(
    Guid EventId, Guid OperationId, Guid SourceDeviceId, Guid SkillId,
    Guid RevisionId, DateTimeOffset CommittedAt);

public sealed record LocalActivityListResponse(IReadOnlyList<LocalActivityItem> Activities);
