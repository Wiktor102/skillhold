using Skillhold.Contracts;

namespace Skillhold.AgentAdapters;

/// <summary>
/// Inputs are explicit so discovery can run against an isolated user home without touching the caller's home.
/// A root override changes Skillhold's intended destination; it does not configure an agent to scan that path.
/// </summary>
public sealed record TargetDiscoveryOptions(
    string HomeDirectory,
    IReadOnlyDictionary<string, string>? EnvironmentVariables = null,
    IReadOnlyDictionary<string, string>? TargetRootOverrides = null,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? AdditionalConsumedRoots = null)
{
    public static TargetDiscoveryOptions ForCurrentUser(
        IReadOnlyDictionary<string, string>? targetRootOverrides = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? additionalConsumedRoots = null)
    {
        var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in new[] { "PATH", "CLAUDE_CONFIG_DIR", "CODEX_HOME", "XDG_CONFIG_HOME", "OPENCODE_CONFIG_DIR" })
        {
            var value = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrWhiteSpace(value))
                environment[name] = value;
        }

        return new TargetDiscoveryOptions(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            environment, targetRootOverrides, additionalConsumedRoots);
    }
}

public enum SkillRootKind
{
    Native,
    Compatibility,
    Configured,
}

public sealed record PersonalSkillRoot(string Path, SkillRootKind Kind);

public sealed record TargetDiscoveryResult(
    TargetId TargetId,
    string DeploymentRoot,
    IReadOnlyList<PersonalSkillRoot> ConsumedPersonalRoots,
    bool ExecutableFound,
    bool ConfigurationFound,
    bool HasExplicitRootOverride,
    bool DeploymentRootIsKnownToAgent,
    IReadOnlyList<TargetId> OtherTargetsConsumingDeploymentRoot)
{
    public bool IsInstalledOrConfigured => ExecutableFound || ConfigurationFound;
}

/// <summary>
/// Discovers documented personal skill roots only. Project, plugin, managed and system skill roots are excluded.
/// This is a filesystem/PATH probe, not proof that an authenticated agent session loaded a skill.
/// </summary>
public static class TargetDiscovery
{
    public static IReadOnlyList<TargetDiscoveryResult> Discover(TargetDiscoveryOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var home = Absolute(options.HomeDirectory, nameof(options.HomeDirectory));
        var env = options.EnvironmentVariables ?? new Dictionary<string, string>();
        var codexHome = EnvAbsolute(env, "CODEX_HOME") ?? Path.Combine(home, ".codex");
        var claudeHome = EnvAbsolute(env, "CLAUDE_CONFIG_DIR") ?? Path.Combine(home, ".claude");
        var xdgConfigHome = EnvAbsolute(env, "XDG_CONFIG_HOME") ?? Path.Combine(home, ".config");
        var opencodeHome = Path.Combine(xdgConfigHome, "opencode");
        var customOpenCodeHome = EnvAbsolute(env, "OPENCODE_CONFIG_DIR");

        string agents = Path.Combine(home, ".agents", "skills");
        string claude = Path.Combine(claudeHome, "skills");
        string compatibleClaude = Path.Combine(home, ".claude", "skills");
        string cursor = Path.Combine(home, ".cursor", "skills");
        string legacyCodex = Path.Combine(home, ".codex", "skills");
        string opencode = Path.Combine(opencodeHome, "skills");
        string? customOpenCode = customOpenCodeHome is null ? null : Path.Combine(customOpenCodeHome, "skills");

        var paths = new[]
        {
            Spec("codex", agents, [Root(agents, SkillRootKind.Native)], [codexHome], "codex"),
            Spec("claude-code", claude, [Root(claude, SkillRootKind.Native)], [claudeHome], "claude"),
            Spec("cursor", cursor,
                [Root(cursor, SkillRootKind.Native), Root(agents, SkillRootKind.Compatibility),
                    Root(compatibleClaude, SkillRootKind.Compatibility), Root(legacyCodex, SkillRootKind.Compatibility)],
                [Path.Combine(home, ".cursor")], "cursor"),
            Spec("opencode", customOpenCode ?? opencode,
                [.. (customOpenCode is null ? Array.Empty<PersonalSkillRoot>() : new[] { Root(customOpenCode, SkillRootKind.Configured) }),
                    Root(opencode, SkillRootKind.Native), Root(agents, SkillRootKind.Compatibility),
                    Root(compatibleClaude, SkillRootKind.Compatibility)],
                customOpenCodeHome is null ? new[] { opencodeHome } : new[] { opencodeHome, customOpenCodeHome }, "opencode"),
        };
        var knownIds = paths.Select(spec => spec.Id).ToHashSet(StringComparer.Ordinal);
        if (options.TargetRootOverrides?.Keys.Any(id => !knownIds.Contains(id)) == true)
            throw new ArgumentException("A target root override names an unknown agent.", nameof(options));
        if (options.AdditionalConsumedRoots?.Keys.Any(id => !knownIds.Contains(id)) == true)
            throw new ArgumentException("A consumed root list names an unknown agent.", nameof(options));

        var preliminary = paths.Select(spec =>
        {
            string? overridePath = null;
            var hasOverride = options.TargetRootOverrides is not null &&
                options.TargetRootOverrides.TryGetValue(spec.Id, out overridePath);
            var destination = hasOverride ? Absolute(overridePath!, nameof(options.TargetRootOverrides)) : spec.Root;
            var consumed = spec.Consumed.ToList();
            if (options.AdditionalConsumedRoots?.TryGetValue(spec.Id, out var extra) == true)
            {
                foreach (var path in extra)
                    consumed.Add(Root(Absolute(path, nameof(options.AdditionalConsumedRoots)), SkillRootKind.Configured));
            }

            consumed = consumed.DistinctBy(root => ComparablePath(root.Path), PathComparer).ToList();
            var known = consumed.Any(root => SamePath(root.Path, destination));
            return new TargetDiscoveryResult(
                new TargetId(spec.Id), destination, consumed,
                HasExecutable(env, spec.Executable),
                spec.ConfigHomes.Any(Directory.Exists), hasOverride, known, []);
        }).ToArray();

        return preliminary.Select(target => target with
        {
            OtherTargetsConsumingDeploymentRoot = preliminary
                .Where(other => other.TargetId != target.TargetId &&
                    other.ConsumedPersonalRoots.Any(root => SamePath(root.Path, target.DeploymentRoot)))
                .Select(other => other.TargetId).ToArray(),
        }).ToArray();
    }

    private static (string Id, string Root, PersonalSkillRoot[] Consumed, string[] ConfigHomes, string Executable)
        Spec(string id, string root, PersonalSkillRoot[] consumed, string[] configHomes, string executable) =>
        (id, root, consumed, configHomes, executable);

    private static PersonalSkillRoot Root(string path, SkillRootKind kind) => new(path, kind);

    private static string? EnvAbsolute(IReadOnlyDictionary<string, string> env, string name) =>
        env.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value)
            ? Absolute(value, name)
            : null;

    private static string Absolute(string path, string parameter)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new ArgumentException("An absolute path is required.", parameter);
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    private static bool HasExecutable(IReadOnlyDictionary<string, string> env, string name)
    {
        if (!env.TryGetValue("PATH", out var path))
            return false;

        foreach (var part in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Path.IsPathFullyQualified(part))
                continue;
            try
            {
                if (File.Exists(Path.Combine(part, name)) ||
                    (OperatingSystem.IsWindows() &&
                        (File.Exists(Path.Combine(part, name + ".exe")) ||
                         File.Exists(Path.Combine(part, name + ".cmd")))))
                    return true;
            }
            catch (ArgumentException)
            {
                // Ignore a malformed PATH component rather than probing the current directory.
            }
        }
        return false;
    }

    private static bool SamePath(string left, string right) =>
        PathComparer.Equals(ComparablePath(left), ComparablePath(right));

    private static string ComparablePath(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var root = Path.GetPathRoot(full)!;
        var current = root;
        try
        {
            foreach (var segment in full[root.Length..].Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, segment);
                var resolved = new DirectoryInfo(current).ResolveLinkTarget(true);
                if (resolved is not null)
                    current = resolved.FullName;
            }

            return Path.TrimEndingDirectorySeparator(current);
        }
        catch (IOException)
        {
            return full;
        }
    }

    private static StringComparer PathComparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
}
