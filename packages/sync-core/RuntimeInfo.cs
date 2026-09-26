namespace Skillhold.SyncCore;

/// <summary>
/// Identifies the portable runtime foundation without claiming that synchronization is active.
/// </summary>
public static class SyncCoreInfo
{
    public const string Version = "0.1.0";

    public const string FoundationStatus =
        "Portable synchronization runtime is not configured in this foundation build.";
}
