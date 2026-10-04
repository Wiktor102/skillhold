using System.Text.Json.Serialization;

namespace Skillhold.Notifications;

/// <summary>
/// The small set of outcomes that can result in an enrolled user's native
/// notification.  Successful editor saves are deliberately not represented
/// as a separate kind: callers should publish a SharedChange only for a
/// change that another device may need to know about.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<NotificationKind>))]
public enum NotificationKind
{
    SharedChange,
    Conflict,
    Failure,
}

[JsonConverter(typeof(JsonStringEnumConverter<NotificationOrigin>))]
public enum NotificationOrigin
{
    ExternalDevice,
    WebEditor,
    BackgroundService,
    Unknown,
}

/// <summary>
/// Metadata recorded by the agent.  It intentionally has no file names,
/// file contents, snapshots, exception messages, or other skill body data.
/// </summary>
public sealed record NotificationEvent(
    string SourceEventId,
    NotificationKind Kind,
    NotificationOrigin Origin = NotificationOrigin.Unknown,
    Guid? SourceDeviceId = null,
    string? SourceDeviceName = null,
    Guid? SkillId = null,
    string? SkillName = null,
    Guid? RevisionId = null,
    Guid? EntityId = null,
    string? Code = null,
    DateTimeOffset? OccurredAt = null,
    bool Resolved = false,
    bool NormalSuccess = false);

public sealed record NotificationFetchOptions(
    bool IsReturning = false,
    bool IsQuiet = false,
    bool Enabled = true,
    int MaximumItems = 32);

public sealed record NotificationSourceSummary(
    Guid? SourceDeviceId,
    string? SourceDeviceName,
    Guid? SkillId,
    string? SkillName,
    Guid? RevisionId,
    string? Code);

public sealed record NotificationItem(
    NotificationKind Kind,
    string Title,
    string Detail,
    int Count,
    long FirstSequence,
    long LastSequence,
    IReadOnlyList<NotificationSourceSummary> Sources,
    bool IsCatchUp,
    bool IsUnresolved);

public sealed record NotificationDelivery(
    Guid DeviceId,
    long Cursor,
    long AcknowledgeThrough,
    bool IsCatchUp,
    bool SuppressedByQuietHours,
    IReadOnlyList<NotificationItem> Items,
    bool HasMore = false);

public static class NotificationItemExtensions
{
    /// <summary>Compatibility name for native toast adapters.</summary>
    public static string Body(this NotificationItem item) => item.Detail;
}

public sealed record NotificationAppendResult(
    bool Published,
    long? Sequence,
    string SourceEventId);

public sealed record NotificationCursor(
    Guid DeviceId,
    long AcknowledgedSequence,
    DateTimeOffset? LastSeenAt);

public sealed record NotificationAckResult(
    Guid DeviceId,
    long AcknowledgedSequence,
    bool Advanced);

public sealed record NotificationJournalStatus(
    Guid DeviceId,
    long AcknowledgedSequence,
    long LatestSequence,
    int PendingCount,
    int UnresolvedCount);
