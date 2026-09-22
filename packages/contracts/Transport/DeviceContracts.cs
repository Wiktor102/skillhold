namespace SkillSync.Contracts.Transport;

public sealed record BeginPairingRequest(
    string Name,
    string Platform,
    string AgentVersion,
    ProtocolRange Protocol,
    IReadOnlyList<string> Capabilities);

public sealed record BeginPairingResponse(
    Guid PairingId,
    string PendingSecret,
    string DisplayCode,
    DateTimeOffset ExpiresAt,
    int NegotiatedProtocol);

public sealed record PairingStatusResponse(
    Guid PairingId,
    string State,
    DateTimeOffset ExpiresAt,
    Guid? DeviceId);

public sealed record ClaimPairingResponse(
    Guid DeviceId,
    string Credential,
    DateTimeOffset CredentialExpiresAt,
    int NegotiatedProtocol);

public sealed record DeviceSummaryResponse(
    Guid DeviceId,
    string Name,
    string Platform,
    string AgentVersion,
    string State,
    int NegotiatedProtocol,
    IReadOnlyList<string> Capabilities,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastSeenAt,
    DateTimeOffset? RevokedAt);

public sealed record PendingPairingSummaryResponse(
    Guid PairingId,
    string Name,
    string Platform,
    string AgentVersion,
    string DisplayCode,
    int NegotiatedProtocol,
    IReadOnlyList<string> Capabilities,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    string State);

public sealed record DeviceListResponse(
    IReadOnlyList<DeviceSummaryResponse> Devices,
    IReadOnlyList<PendingPairingSummaryResponse> Pairings);

public sealed record HeartbeatRequest(
    string AgentVersion,
    ProtocolRange Protocol,
    IReadOnlyList<string> Capabilities,
    string Status);

public sealed record HeartbeatResponse(
    Guid DeviceId,
    int NegotiatedProtocol,
    DateTimeOffset ServerTime);

public sealed record RotateCredentialResponse(
    Guid DeviceId,
    string Credential,
    DateTimeOffset ExpiresAt);

public sealed record AuditEventResponse(
    long EventId,
    string EventType,
    string ActorType,
    Guid? DeviceId,
    DateTimeOffset CreatedAt,
    string Detail);

public sealed record AuditEventListResponse(IReadOnlyList<AuditEventResponse> Events);
