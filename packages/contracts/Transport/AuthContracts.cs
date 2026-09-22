namespace SkillSync.Contracts.Transport;

public sealed record SetupStatusResponse(bool IsConfigured);

public sealed record SetupRequest(string BootstrapSecret, string Password);

public sealed record LoginRequest(string Password);

public sealed record SessionResponse(
    bool IsAuthenticated,
    DateTimeOffset? ExpiresAt,
    string? CsrfToken);
