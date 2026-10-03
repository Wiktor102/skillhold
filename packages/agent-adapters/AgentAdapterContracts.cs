using Skillhold.Contracts;

namespace Skillhold.AgentAdapters;

public enum AdapterAvailability
{
    Unknown,
    Available,
    Unavailable,
}

public sealed record AdapterProbeResult(
    AdapterAvailability Availability,
    string? Message = null);

/// <summary>
/// Boundary for coding-agent discovery and deployment adapters.
/// TargetDiscovery exposes the detailed personal-path and shared-discovery capabilities.
/// </summary>
public interface IAgentAdapter
{
    TargetId TargetId { get; }

    ValueTask<AdapterProbeResult> ProbeAsync(CancellationToken cancellationToken = default);
}

public static class KnownAgentTargets
{
    public static IReadOnlyList<TargetId> All { get; } =
    [
        new TargetId("codex"),
        new TargetId("claude-code"),
        new TargetId("cursor"),
        new TargetId("opencode"),
    ];
}
