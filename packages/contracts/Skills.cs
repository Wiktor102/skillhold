namespace Skillhold.Contracts;

public enum SkillScope
{
    Shared,
    LocalOnly,
}

public sealed record SkillFileManifestEntry(
    string RelativePath,
    string Sha256,
    long SizeBytes,
    bool IsExecutable);

public sealed record SkillManifest(
    SkillId SkillId,
    RevisionId RevisionId,
    string Name,
    SkillScope Scope,
    IReadOnlyList<SkillFileManifestEntry> Files,
    RevisionId? TombstoneRevisionId = null);

public enum TargetCapability
{
    SymlinkDeployment,
    CopyDeployment,
    ExecutableBit,
    NativeNotifications,
    RemoteUpdate,
}

public sealed record DeviceCapabilities(
    DeviceId DeviceId,
    IReadOnlySet<TargetCapability> Supported,
    IReadOnlyList<TargetId> Targets);
