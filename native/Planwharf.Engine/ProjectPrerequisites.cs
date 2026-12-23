// Job 75a: one prerequisite check shared by every launch route. Discovery reads manifests,
// probing runs bounded version commands per project root, and this file combines both into
// one report with owner install guidance. It never installs anything and never runs scripts.
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Planwharf.Engine;

public enum ProjectPrerequisiteState { Ready, Blocked, Unknown }

// One tool, aggregated over every root that needs it. Roots keep the manifest mapping.
public sealed record PrerequisiteToolReport(
    string ToolKey,
    PrerequisiteProbeStatus Status,
    IReadOnlyList<string> Manifests,
    string? Required,
    string? Detected,
    string? Reason,
    PrerequisiteInstallGuidance Guidance);

public sealed record ProjectPrerequisiteReport(
    string? WorkspaceRoot,
    ProjectPrerequisiteState State,
    IReadOnlyList<PrerequisiteToolReport> Tools,
    IReadOnlyList<DiscoveryIssue> Issues,
    string Platform,
    string CheckedAt)
{
    public bool Ready => State == ProjectPrerequisiteState.Ready;
    public IReadOnlyList<PrerequisiteToolReport> Problems =>
        Tools.Where(tool => tool.Status != PrerequisiteProbeStatus.Satisfied).ToArray();
}

// Every seam is injectable; null means the real computer.
public sealed record ProjectPrerequisiteSeams
{
    public IPrerequisiteFileSystem? FileSystem { get; init; }
    public int? MaxDepth { get; init; }
    public int? MaxEntries { get; init; }
    public ExecutableLookup? Lookup { get; init; }
    public ProbeRunner? Runner { get; init; }
    public Func<OsEnvironmentInfo>? Os { get; init; }
    public Func<string>? Now { get; init; }
}

public static class ProjectPrerequisites
{
    // Roots probed per tool; a bigger mixed project is reported as unknown, never as ready.
    public const int MaxRootsPerTool = 16;

    public static async Task<ProjectPrerequisiteReport> CheckAsync(string? workspaceFolder,
        ProjectPrerequisiteSeams? seams = null, CancellationToken ct = default)
    {
        seams ??= new ProjectPrerequisiteSeams();
        var now = seams.Now?.Invoke() ?? DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        var discovery = ProjectPrerequisiteDiscovery.Discover(workspaceFolder, new PrerequisiteDiscoveryOptions
        {
            FileSystem = seams.FileSystem,
            IgnoredFolders = seams.FileSystem is null ? IgnoredByGit(workspaceFolder) : null,
            MaxDepth = seams.MaxDepth ?? ProjectPrerequisiteDiscovery.DefaultMaxDepth,
            MaxEntries = seams.MaxEntries ?? ProjectPrerequisiteDiscovery.DefaultMaxEntries
        });
        OsEnvironmentInfo os;
        try { os = (seams.Os ?? ProjectPrerequisiteProbing.DefaultOsEnvironment)(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        { os = new OsEnvironmentInfo("unknown"); }
        var tools = new List<PrerequisiteToolReport>();
        if (discovery.WorkspaceRoot is not null)
        {
            var checks = discovery.Requirements
                .Where(requirement => requirement.Tool != PrerequisiteToolKind.Unknown)
                .Select(requirement => CheckToolAsync(discovery.WorkspaceRoot, requirement, seams, os, ct))
                .ToArray();
            tools.AddRange(await Task.WhenAll(checks).ConfigureAwait(false));
            foreach (var unknown in discovery.Requirements.Where(r => r.Tool == PrerequisiteToolKind.Unknown))
                foreach (var group in unknown.Constraints.GroupBy(c => c.ExplicitUnknownTool ?? "unknown", StringComparer.Ordinal))
                    tools.Add(new PrerequisiteToolReport(group.Key, PrerequisiteProbeStatus.Unknown,
                        group.Select(c => c.ManifestRelativePath).Distinct(StringComparer.Ordinal).ToArray(),
                        group.Select(c => c.VersionConstraint).FirstOrDefault(v => !string.IsNullOrEmpty(v)), null,
                        "unsupported-tool", ProjectPrerequisiteProbing.ResolveInstallGuidance(group.Key, null, os)));
        }
        var state = tools.Any(t => t.Status is PrerequisiteProbeStatus.Missing or PrerequisiteProbeStatus.Incompatible)
            ? ProjectPrerequisiteState.Blocked
            // A big project is checked as far as the budget goes: the tools found there decide. Stopping at the budget is
            // not a reason to refuse every work (owner, 13 December 2026: Planwharf's own folder, with the crew's logs,
            // was "too big to check completely" and no work could start).
            : tools.Any(t => t.Status == PrerequisiteProbeStatus.Unknown) || discovery.Issues.Any(issue => !BudgetIssue(issue))
                ? ProjectPrerequisiteState.Unknown
                : ProjectPrerequisiteState.Ready;
        return new ProjectPrerequisiteReport(discovery.WorkspaceRoot, state, tools, discovery.Issues, os.Platform, now);
    }

    // What git ignores is not the project. The crew's logs held whole copies of Planwharf, each with its own manifests:
    // more roots than the check allows, and the work could not go on (owner, 23 December 2026).
    internal static HashSet<string>? IgnoredByGit(string? folder)
    {
        if (ProjectWorkspace.LinkedWorkspace(folder) is not { } root) return null;
        var reply = Worktrees.RunGit(new(root, ["ls-files", "--others", "--ignored", "--exclude-standard", "--directory", "-z"], 10000, 8 * 1024 * 1024));
        // Not a git folder, or no answer: every folder is looked at, as before.
        return reply.Status != 0 ? null
            : reply.Stdout.Split('\0').Where(path => path.EndsWith('/')).Select(path => path.TrimEnd('/')).ToHashSet(StringComparer.Ordinal);
    }

    static bool BudgetIssue(DiscoveryIssue issue) =>
        issue.Kind is DiscoveryIssueKind.DepthBudgetExceeded or DiscoveryIssueKind.EntryBudgetExceeded;

    static async Task<PrerequisiteToolReport> CheckToolAsync(string workspaceRoot, ToolRequirement requirement,
        ProjectPrerequisiteSeams seams, OsEnvironmentInfo os, CancellationToken ct)
    {
        // A version pin applies to its own folder: dotnet, rustup and go read files beside the manifest.
        var roots = requirement.Constraints
            .GroupBy(c => RootOf(workspaceRoot, c.ManifestRelativePath), StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .ToArray();
        var manifests = requirement.ManifestRelativePaths;
        var required = string.Join(", ", requirement.Constraints.Select(Describe).Where(text => text.Length > 0)
            .Distinct(StringComparer.Ordinal));
        var guidance = ProjectPrerequisiteProbing.ResolveInstallGuidance(requirement.ToolKey,
            requirement.Constraints.Select(GuidanceConstraint).FirstOrDefault(c => c is not null), os);
        if (roots.Length > MaxRootsPerTool)
            return new(requirement.ToolKey, PrerequisiteProbeStatus.Unknown, manifests, Blank(required), null, "too-many-roots", guidance);
        ToolProbeResult? worst = null;
        foreach (var root in roots)
        {
            var mapped = root.SelectMany(Map).ToArray();
            var result = mapped.Any(m => m is null)
                ? new ToolProbeResult(requirement.ToolKey, PrerequisiteProbeStatus.Unknown, null, "unsupported-constraint")
                : await ProjectPrerequisiteProbing.ProbeAsync(requirement.ToolKey, mapped!, root.Key,
                    seams.Lookup, seams.Runner, ct).ConfigureAwait(false);
            if (worst is null || Rank(result.Status) > Rank(worst.Status)) worst = result;
            // A missing executable is missing everywhere; do not probe the other roots.
            if (result.Status == PrerequisiteProbeStatus.Missing && result.Reason == "executable-missing") break;
        }
        worst ??= new ToolProbeResult(requirement.ToolKey, PrerequisiteProbeStatus.Unknown, null, "no-root");
        return new(requirement.ToolKey, worst.Status, manifests, Blank(required), worst.DetectedVersion, worst.Reason, guidance);
    }

    static string? Blank(string text) => text.Length == 0 ? null : text;

    static int Rank(PrerequisiteProbeStatus status) => status switch
    {
        PrerequisiteProbeStatus.Missing => 3,
        PrerequisiteProbeStatus.Incompatible => 2,
        PrerequisiteProbeStatus.Unknown => 1,
        _ => 0
    };

    static string RootOf(string workspaceRoot, string manifest)
    {
        var directory = Path.GetDirectoryName(manifest);
        return string.IsNullOrEmpty(directory) || directory == "." ? workspaceRoot : Path.Combine(workspaceRoot, directory);
    }

    // Discovery constraints become probe constraints; null marks one the probe cannot evaluate.
    public static IEnumerable<ToolVersionConstraint?> Map(ToolConstraint constraint)
    {
        var value = constraint.VersionConstraint?.Trim();
        switch (constraint.Stack)
        {
            case "dotnet":
                if (constraint.TargetFramework is null && constraint.GlobalJson is { } own
                    && own.ManifestRelativePath == constraint.ManifestRelativePath)
                {
                    // global.json itself: a pin only when it names a version.
                    if (!string.IsNullOrEmpty(own.Version))
                        yield return new("global.json", own.Version, own.RollForward, own.AllowPrerelease);
                    yield break;
                }
                if (!string.IsNullOrEmpty(value)) yield return new("minimum", value);
                if (constraint.GlobalJson is { Version: { Length: > 0 } pin } inherited)
                    yield return new("global.json", pin, inherited.RollForward, inherited.AllowPrerelease);
                yield break;
            case "node":
                if (!string.IsNullOrEmpty(value)) yield return new("semver", value);
                yield break;
            case "npm":
                if (string.IsNullOrEmpty(value)) yield break;
                yield return constraint.SecondaryConstraint == "packageManager" ? new("exact", value) : new("semver", value);
                yield break;
            case "python":
                if (string.IsNullOrEmpty(value)) yield break;
                yield return constraint.SecondaryConstraint == "tool.poetry.dependencies.python"
                    ? PoetryToPep440(value) is { } pep ? new("python", pep) : null
                    : new("python", value);
                yield break;
            case "go":
                if (!string.IsNullOrEmpty(value)) yield return new("go", value);
                var toolchain = constraint.SecondaryConstraint?.Trim();
                if (!string.IsNullOrEmpty(toolchain) && toolchain != "default") yield return new("toolchain", toolchain);
                yield break;
            case "rust":
                if (!string.IsNullOrEmpty(value)) yield return new("rust-version", value);
                var channel = constraint.SecondaryConstraint?.Trim();
                // A named channel (stable, beta, nightly) is rustup's job: a usable cargo probe proves it.
                if (string.IsNullOrEmpty(channel) || channel.StartsWith("stable", StringComparison.Ordinal)
                    || channel.StartsWith("beta", StringComparison.Ordinal) || channel.StartsWith("nightly", StringComparison.Ordinal))
                    yield break;
                var numeric = channel.Split('-')[0];
                yield return numeric.Count(c => c == '.') == 2 ? new("toolchain", numeric) : new("minimum", numeric);
                yield break;
            default:
                yield return null;
                yield break;
        }
    }

    // Poetry's ^ and ~ become PEP 440 ranges; anything else is passed through as PEP 440.
    public static string? PoetryToPep440(string spec)
    {
        var text = spec.Trim();
        var match = Regex.Match(text, @"^([\^~])\s*([0-9]+)(?:\.([0-9]+))?(?:\.([0-9]+))?$", RegexOptions.CultureInvariant);
        if (!match.Success) return text.StartsWith('^') || text.StartsWith('~') && !text.StartsWith("~=", StringComparison.Ordinal) ? null : text;
        var major = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        var minor = match.Groups[3].Success ? int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture) : 0;
        var lower = match.Groups[2].Value + (match.Groups[3].Success ? "." + match.Groups[3].Value : "")
            + (match.Groups[4].Success ? "." + match.Groups[4].Value : "");
        string upper;
        if (match.Groups[1].Value == "^") upper = major > 0 ? $"{major + 1}.0" : $"0.{minor + 1}";
        else upper = match.Groups[3].Success ? $"{major}.{minor + 1}" : $"{major + 1}.0";
        return $">={lower},<{upper}";
    }

    // One concise owner message naming every tool that stops the work. English unless "it".
    public static string Message(ProjectPrerequisiteReport report, string language = "en")
    {
        if (report.Ready) return Strings.T("All project tools are ready.", language);
        var lines = new List<string> { Strings.T("Planwharf cannot start work in this project until these tools are ready:", language) };
        foreach (var tool in report.Problems) lines.Add("• " + ToolLine(tool, language));
        foreach (var issue in report.Issues) lines.Add("• " + IssueLine(issue, language));
        lines.Add(Strings.T("Install them yourself, then press Check again. Planwharf never runs an install command.", language));
        return string.Join("\n", lines);
    }

    public static string ToolLine(PrerequisiteToolReport tool, string language = "en")
    {
        var manifests = string.Join(", ", tool.Manifests);
        return tool.Status switch
        {
            PrerequisiteProbeStatus.Missing => Format(language, "{0} is missing (needed by {1}).", tool.ToolKey, manifests),
            PrerequisiteProbeStatus.Incompatible => Format(language, "{0} {1} does not match {2} (needed by {3}).",
                tool.ToolKey, tool.Detected ?? Strings.T("unknown version", language), tool.Required ?? "?", manifests),
            _ when tool.Reason == "unsupported-tool" => Format(language,
                "{0} is named by {1}, but Planwharf cannot check it. Check it yourself.", tool.ToolKey, manifests),
            _ => Format(language, "Planwharf could not confirm {0} (needed by {1}): {2}.", tool.ToolKey, manifests, tool.Reason ?? "unknown")
        };
    }

    public static string IssueLine(DiscoveryIssue issue, string language = "en") => issue.Kind switch
    {
        DiscoveryIssueKind.InvalidWorkspace => Strings.T("The project folder could not be read. Relink it, then press Check again.", language),
        DiscoveryIssueKind.DepthBudgetExceeded or DiscoveryIssueKind.EntryBudgetExceeded => Format(language,
            "The project is too big to check completely (stopped at {0}). Check its tools yourself.", issue.RelativePath),
        DiscoveryIssueKind.UnsupportedPackageManager => Format(language,
            "{0} names {1}, but Planwharf cannot check it. Check it yourself.", issue.RelativePath, issue.Detail),
        _ => Format(language, "Planwharf could not read {0}: {1}.", issue.RelativePath, issue.Detail)
    };

    static string Format(string language, string key, params object?[] args)
        => string.Format(Strings.Culture, Strings.T(key, language), args);

    // The shape the routes and the native window read.
    public static JsonObject ToJson(ProjectPrerequisiteReport report, string language = "en")
    {
        var problems = new JsonArray();
        foreach (var tool in report.Problems)
            problems.Add((JsonNode)new JsonObject
            {
                ["tool"] = tool.ToolKey,
                ["status"] = tool.Status.ToString().ToLowerInvariant(),
                ["manifests"] = new JsonArray(tool.Manifests.Select(m => (JsonNode?)m).ToArray()),
                ["required"] = tool.Required,
                ["detected"] = tool.Detected,
                ["reason"] = tool.Reason,
                ["text"] = ToolLine(tool, language),
                ["installCommand"] = tool.Guidance.Command,
                ["downloadUrl"] = tool.Guidance.DownloadUrl.Length == 0 ? null : tool.Guidance.DownloadUrl,
                ["guidance"] = tool.Guidance.GuidanceKey
            });
        var issues = new JsonArray();
        foreach (var issue in report.Issues)
            issues.Add((JsonNode)new JsonObject
            {
                ["kind"] = issue.Kind.ToString(), ["path"] = issue.RelativePath, ["detail"] = issue.Detail,
                ["text"] = IssueLine(issue, language)
            });
        return new JsonObject
        {
            ["state"] = report.State.ToString().ToLowerInvariant(),
            ["ready"] = report.Ready,
            ["platform"] = report.Platform,
            ["checkedAt"] = report.CheckedAt,
            ["message"] = Message(report, language),
            ["problems"] = problems,
            ["issues"] = issues,
            ["tools"] = new JsonArray(report.Tools.Select(t => (JsonNode?)new JsonObject
            {
                ["tool"] = t.ToolKey, ["status"] = t.Status.ToString().ToLowerInvariant(), ["detected"] = t.Detected
            }).ToArray())
        };
    }

    static string Describe(ToolConstraint constraint)
    {
        if (constraint.GlobalJson is { Version: { Length: > 0 } pin }) return "SDK " + pin;
        if (constraint.TargetFramework is { Length: > 0 } tfm) return tfm;
        return constraint.VersionConstraint?.Trim() ?? "";
    }

    static string? GuidanceConstraint(ToolConstraint constraint)
    {
        if (constraint.Stack != "dotnet") return null;
        if (constraint.GlobalJson is { Version: { Length: > 0 } pin })
        {
            var parts = pin.Split('.');
            return parts.Length >= 2 ? parts[0] + "." + parts[1] : null;
        }
        return string.IsNullOrEmpty(constraint.VersionConstraint) ? null : constraint.VersionConstraint;
    }
}
