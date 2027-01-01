// Port of engine/plan-file.cjs.
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Planwharf.Engine;

public sealed record PlanStep(string Label = "", bool Done = false, string Commit = "", string Role = "", string Model = "", string Title = "", bool Reset = false, bool ExplicitUndone = false);
public sealed record PlanSpec(string Goal = "", string Base = "", string Branch = "", IReadOnlyList<PlanStep>? Steps = null, string? Done = null)
{ public string? PartsText { get; init; } }
public sealed record ParsedPlan(string Goal, string Base, string Branch, string Rules, string Done, IReadOnlyList<PlanStep> Steps)
{ public string PartsText { get; init; } = ""; }
public sealed record PlanPrepareOptions(string Goal = "", string? Branch = null, IReadOnlyList<PlanStep>? Steps = null, bool KeepWorkPlan = false, bool WriteWorkPlan = true, bool PreviousUnfinished = false);
public sealed record PlanPrepareResult(bool Ok, bool Git = false, string? Branch = null, string? Base = null, bool Offline = false, string? Chat = null, string? Reason = null);
public sealed record PlanGitResult(bool Ok, string Stdout = "", string Stderr = "", string? Error = null);
public interface IPlanGit
{
    PlanGitResult Run(string folder, IReadOnlyList<string> args, int timeoutMs = 20000);
    PlanGitResult RunGh(string folder, IReadOnlyList<string> args, int timeoutMs = 20000) => new(false);
}

public sealed class ProcessPlanGit : IPlanGit
{
    public PlanGitResult Run(string folder, IReadOnlyList<string> args, int timeoutMs = 20000) => RunExecutable("git", folder, args, timeoutMs);
    public PlanGitResult RunGh(string folder, IReadOnlyList<string> args, int timeoutMs = 20000) => RunExecutable("gh", folder, args, timeoutMs);
    static readonly Lazy<IReadOnlyList<(string Key, string Value)>> CredentialSettings = new(ReadCredentialSettings);

    // credential.* from the user's global git config, in order (an empty helper resets the list, as in git).
    public static IReadOnlyList<(string Key, string Value)> ParseCredentialSettings(string configOutput) =>
        configOutput.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.StartsWith("credential.", StringComparison.OrdinalIgnoreCase))
            .Select(line => { var space = line.IndexOf(' '); return space < 0 ? (line, "") : (line[..space], line[(space + 1)..]); }).ToList();

    static IReadOnlyList<(string Key, string Value)> ReadCredentialSettings()
    {
        try
        {
            var info = new ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (var key in info.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray()) info.Environment.Remove(key);
            foreach (var arg in new[] { "config", "--global", "--get-regexp", @"^credential\." }) info.ArgumentList.Add(arg);
            using var process = Process.Start(info);
            if (process is null) return [];
            var stdout = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(5000)) { process.Kill(entireProcessTree: true); return []; }
            return process.ExitCode == 0 ? ParseCredentialSettings(stdout.GetAwaiter().GetResult()) : [];
        }
        catch { return []; }
    }

    static PlanGitResult RunExecutable(string executable, string folder, IReadOnlyList<string> args, int timeoutMs)
    {
        try
        {
            var info = new ProcessStartInfo(executable) { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (var key in info.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray()) info.Environment.Remove(key);
            info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            info.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            info.Environment["GIT_TERMINAL_PROMPT"] = "0";
            info.Environment["GIT_CONFIG_KEY_0"] = "core.longpaths";
            info.Environment["GIT_CONFIG_VALUE_0"] = "true";
            // The user's own sign-in for git (credential helpers such as "gh auth git-credential"), and nothing
            // else of their global config: without it a private repository could not be fetched, and a split
            // part refused to start as "offline" (owner, 18 December 2026).
            var count = 1;
            if (executable == "git")
                foreach (var (key, value) in CredentialSettings.Value)
                {
                    info.Environment[$"GIT_CONFIG_KEY_{count}"] = key;
                    info.Environment[$"GIT_CONFIG_VALUE_{count}"] = value;
                    count++;
                }
            info.Environment["GIT_CONFIG_COUNT"] = count.ToString(System.Globalization.CultureInfo.InvariantCulture);
            foreach (var arg in args) info.ArgumentList.Add(arg);
            using var process = Process.Start(info);
            if (process is null) return new(false, Error: "git did not start");
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(timeoutMs)) { process.Kill(entireProcessTree: true); return new(false, Error: "git timed out"); }
            return new(process.ExitCode == 0, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
        }
        catch (Exception error) { return new(false, Error: error.Message); }
    }
}

public sealed class PlanFile(IPlanGit? git = null, Func<DateTimeOffset>? clock = null, Action<string, string>? replacePartPlan = null)
{
    public const string ExcludeLine = "/.planwharf/";
    public const string Rules = "No push or merge. Files outside the goal are not touched.";
    const string ExcludeMarker = "# Planwharf managed work plan";
    readonly IPlanGit _git = git ?? new ProcessPlanGit();
    internal PlanGitResult RunGh(string folder, params string[] args) => _git.RunGh(folder, args);
    readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);
    PlanGitResult Git(string folder, int timeout, params string[] args) => _git.Run(folder, args, timeout);
    PlanGitResult Git(string folder, params string[] args) => Git(folder, 20000, args);
    static string FirstLine(string text) => text.Split('\n')[0].TrimEnd('\r');
    public static string PlanPath(string folder) => Path.Combine(folder, ".planwharf", "plan.md");
    public static string Read(string folder) { try { return File.ReadAllText(PlanPath(folder)); } catch { return ""; } }
    // A folder inside another project that this project does not hold (a temporary one, for example) is not that project.
    // Planwharf's own tests, run with their temporary files inside its repository, moved the owner's folder to the branch
    // of a test while the crew worked there (29 December 2026).
    public bool IsGit(string folder) => !string.IsNullOrEmpty(folder) && Git(folder, "rev-parse", "--is-inside-work-tree") is { Ok: true, Stdout: var output } && output.Trim() == "true"
        && (Git(folder, "rev-parse", "--show-prefix").Stdout.Trim().Length == 0 || Git(folder, "rev-parse", "--verify", "--quiet", "HEAD:./").Ok);
    static string DirtyName(string line) { var body = line.Length > 3 ? line[3..] : ""; return body.Split(" -> ").Last().Trim() is { Length: > 0 } name ? name : line.Trim(); }
    public static bool IsNoise(string line)
    {
        var name = DirtyName(line).Replace('\\', '/');
        return Regex.IsMatch(name, @"(^|/)__pycache__(/|$)|(^|/)\.(pytest_cache|mypy_cache|ruff_cache)(/|$)|\.(pyc|pyo)$|(^|/)\.DS_Store$");
    }
    public static string DirtyMessage(IReadOnlyList<string> lines)
    {
        var names = lines.Select(DirtyName).Where(name => name.Length > 0).Take(8).ToArray();
        var more = lines.Count > names.Length ? $", and {lines.Count - names.Length} more" : "";
        return $"Commit or stash the changes in the folder first: {string.Join(", ", names)}{more}, then press Let the crew do it again.";
    }
    static string ShortSha(string? sha) => (sha ?? "")[..Math.Min((sha ?? "").Length, 7)];
    public static string ShortGoal(string? goal)
    {
        var slug = Regex.Replace((goal is { Length: > 0 } ? goal : "work").ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        return slug.Length == 0 ? "work" : slug[..Math.Min(slug.Length, 40)].TrimEnd('-');
    }
    public static string? NamedBranch(string? text)
    {
        var source = text ?? "";
        string[] patterns = [@"\bbranch\s+`([^`]+)`", @"\bbranch\s+'([^']+)'", "\\bbranch\\s+\"([^\"]+)\"", @"\b(?:on|onto)\s+`(?!origin/)([A-Za-z0-9][A-Za-z0-9._-]*/[A-Za-z0-9._/-]*[A-Za-z0-9_-])`", @"\bbranch\s+(?:named|called)\s+([A-Za-z0-9][A-Za-z0-9._/-]*)", @"\b(?:on|to|onto|into|new|use|switch|checkout)\s+(?:the\s+|a\s+)?branch\s+([A-Za-z0-9][A-Za-z0-9._/-]*)", @"\bbranch\s+((?=[A-Za-z0-9._/-]*(?:[0-9]|[._/-][A-Za-z0-9]))[A-Za-z0-9][A-Za-z0-9._/-]*)"];
        foreach (var pattern in patterns)
        {
            var match = Regex.Match(source, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (!match.Success) continue;
            var name = match.Groups[1].Value.Trim().TrimEnd('.', ',', ';', ':');
            if (Regex.IsMatch(name, "^[A-Za-z0-9][A-Za-z0-9._/-]*$") && !Regex.IsMatch(name, "^(from|the|a|an|on|name|named|called|is|that|this|and|or)$", RegexOptions.IgnoreCase)) return name;
        }
        return null;
    }
    public static string BranchName(string? goal, string? requested) => requested is not null && Regex.IsMatch(requested, "^[A-Za-z0-9][A-Za-z0-9._/-]*$") ? requested : NamedBranch(goal) ?? "planwharf/" + ShortGoal(goal);
    public static string PullRequestTitle(string? goal, IReadOnlyList<string>? stepTitles = null)
    {
        var first = Regex.Split(goal ?? "", "\\r?\\n")[0].Trim();
        var cut = Regex.Match(first, @"\s+(?:on|onto)\s+`|\s+from\s+(?:the\s+)?(?:refreshed\s+)?`|,\s*following\s|\s+on\s+a\s+new\s+branch\b|\s+su\s+un\s+nuovo\s+(?:branch|ramo)\b", RegexOptions.IgnoreCase);
        var shortTitle = (cut.Success && cut.Index > 0 ? first[..cut.Index] : first).Replace("`", "").TrimEnd(' ', '.', ',', ';', ':').Trim();
        var fuller = (stepTitles ?? []).Select(text => text.Trim()).FirstOrDefault(text => shortTitle.Length > 0 && text.Length > shortTitle.Length && text.StartsWith(shortTitle, StringComparison.OrdinalIgnoreCase) && !text.Contains('`') && !text.Contains('\n'));
        var title = fuller ?? shortTitle;
        return ShortTitle(title);
    }

    /// <summary>A title of at most <paramref name="max"/> characters that never ends inside a word: a whole sentence, else what
    /// comes before a bracket, colon or semicolon, else whole words and "…".</summary>
    public static string ShortTitle(string? text, int max = 100)
    {
        var title = Regex.Replace(text ?? "", @"\s+", " ").Trim();
        if (title.Length <= max) return title;
        foreach (var end in new[] { @"[.!?](?=\s)", @"\s\(|[:;](?=\s)|\s[—–-]\s" })
            if (Regex.Matches(title[..(max + 1)], end).LastOrDefault(match => match.Index >= 12) is { } match)
                return title[..match.Index].TrimEnd(' ', ',', '.');
        var room = title[..max];
        var word = title[max - 1] == ' ' ? max - 1 : room.LastIndexOf(' ');
        return (word > 0 ? room[..word] : room[..(max - 1)]).TrimEnd(' ', ',', ';', ':', '.') + "…";
    }

    /// <summary>The whole report on one line. A very long one ends with a whole sentence, else with a whole word and "…".</summary>
    public static string WholeSentences(string? text, int max = 3000)
    {
        var line = Regex.Replace(text ?? "", @"\s+", " ").Trim();
        if (line.Length <= max) return line;
        return Regex.Matches(line[..(max + 1)], @"[.!?](?=\s)").LastOrDefault() is { Index: > 0 } last ? line[..(last.Index + 1)] : ShortTitle(line, max);
    }
    public sealed record CrewMember(string Role, string Name);
    public sealed record CrewSubTask(string Id, string Title, string AssignedModelId);
    public sealed record CrewResult(string SubTaskId, string ModelId);
    public sealed record CrewModel(string Id, string Label);
    public sealed record CrewRow(string LeadLabel = "", IReadOnlyList<CrewMember>? Crew = null, IReadOnlyList<CrewSubTask>? SubTasks = null, IReadOnlyList<CrewResult>? Results = null);
    public static string CrewSection(CrewRow? row = null, IReadOnlyList<CrewModel>? models = null)
    {
        row ??= new();
        string Label(string? id) => models?.FirstOrDefault(model => model.Id == id)?.Label ?? id ?? "";
        var lead = row.LeadLabel.Length > 0 ? row.LeadLabel : row.Crew?.FirstOrDefault(member => member.Role == "Orchestrator")?.Name ?? "";
        var lines = new List<string>();
        if (lead.Length > 0) lines.Add("- Lead: " + lead);
        foreach (var sub in row.SubTasks ?? [])
        {
            var who = new List<string>();
            foreach (var result in row.Results ?? [])
            {
                var label = Label(result.ModelId);
                if (result.SubTaskId == sub.Id && result.ModelId.Length > 0 && !who.Contains(label)) who.Add(label);
            }
            var last = Label(sub.AssignedModelId);
            if (last.Length > 0 && (who.Count == 0 || who[^1] != last)) who.Add(last);
            if (who.Count == 0) continue;
            var role = Regex.IsMatch(sub.Title, "^Verify the work independently", RegexOptions.IgnoreCase) ? "Verify" : "Build";
            var title = sub.Title.Split('\n')[0];
            lines.Add($"- {role}: {string.Join(" → ", who)}{(role == "Build" && title.Length > 0 ? " (" + ShortTitle(title, 80) + ")" : "")}");
        }
        return lines.Count > 0 ? "## Crew\n\n" + string.Join("\n", lines) : "";
    }
    public static string StepLabel(PlanStep step, IReadOnlyList<PlanStep>? all)
    {
        var role = step.Role.Length > 0 ? step.Role : "Build";
        var model = step.Model.Length > 0 ? step.Model : "unassigned";
        var twins = (all ?? []).Count(other => (other.Role.Length > 0 ? other.Role : "Build") == role && (other.Model.Length > 0 ? other.Model : "unassigned") == model);
        var title = twins > 1 && step.Title.Length > 0 ? ": " + Regex.Replace(step.Title, @"\s+", " ").Trim()[..Math.Min(Regex.Replace(step.Title, @"\s+", " ").Trim().Length, 80)] : "";
        return $"{role} ({model}){title}";
    }
    public static string Block(string? text) => Regex.Replace((text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim(), @"(?m)^(#+\s)", @"\$1");
    public static ParsedPlan Parse(string? text)
    {
        var sections = new Dictionary<string, List<string>>();
        var name = "";
        foreach (var line in Regex.Split(text ?? "", "\\r?\\n"))
        {
            var heading = Regex.Match(line, @"^##\s+(.+?)\s*$");
            if (heading.Success) { name = heading.Groups[1].Value.Trim().ToLowerInvariant(); sections[name] = []; continue; }
            if (name.Length > 0) sections[name].Add(line);
        }
        string Body(string key) => sections.TryGetValue(key, out var lines) ? string.Join("\n", lines).Trim() : "";
        var steps = sections.GetValueOrDefault("steps")?.Where(line => Regex.IsMatch(line, @"^- \[[ xX]\] ")).Select(line =>
        {
            var done = Regex.IsMatch(line, @"^- \[[xX]\]");
            return new PlanStep(line, done, done ? line.Split(" — ").Last().Trim() : "");
        }).ToArray() ?? [];
        return new(Body("goal"), Body("base"), Body("branch"), Body("rules"), Body("done"), steps) { PartsText = Body("parts") };
    }
    public static string Render(PlanSpec spec)
    {
        var steps = (spec.Steps ?? []).Select(step => step.Label.StartsWith("- [", StringComparison.Ordinal) ? step.Label : $"- [{(step.Done ? "x" : " ")}] {(step.Label.Length > 0 ? step.Label : StepLabel(step, spec.Steps))}{(step.Done ? " — " + (step.Commit.Length > 0 ? step.Commit : "not committed") : "")}").ToArray();
        string[] lines = ["# Work plan", "", "## Goal", "", Block(spec.Goal), "", "## Base", "", Block(spec.Base), "", "## Branch", "", Block(spec.Branch), "", "## Steps", "", ..(steps.Length > 0 ? steps : ["- [ ] Build (unassigned)"]), "", ..(string.IsNullOrEmpty(spec.PartsText) ? [] : new[] { "## Parts", "", spec.PartsText, "" }), "## Rules", "", Rules, "", "## Done", "", Block(spec.Done), "", ""];
        return string.Join("\n", lines);
    }

    public static string RenderParts(SizeAssessment assessment)
    {
        var evidence = assessment.Evidence;
        var lines = new List<string>
        {
            "Goal: " + assessment.GoalId,
            "Verdict: " + assessment.Verdict,
            "Assessed: " + assessment.AssessedAt,
            "Why: " + assessment.Why,
            $"Evidence: areas {evidence.Areas}; files {evidence.Files}; steps {evidence.Steps}; cases {evidence.Cases}; documents " +
                (evidence.Documents.Count == 0 ? "none" : string.Join(", ", evidence.Documents))
        };
        foreach (var part in assessment.Parts)
        {
            lines.Add("");
            lines.Add($"{part.Number}. {part.Title}");
            lines.Add("  Id: " + part.Id);
            lines.Add("  Branch: " + part.Branch);
            lines.Add("  Scope: " + string.Join(", ", part.Scope));
            lines.Add("  Depends on: " + (part.DependsOn.Count == 0 ? "none" : string.Join(", ", part.DependsOn)));
            lines.Add("  Status: " + part.Status);
            lines.Add("  Detail: " + part.Detail);
            if (part.Commit.Length > 0) lines.Add("  Commit: " + part.Commit);
        }
        return string.Join("\n", lines);
    }

    public static SizeAssessment? ParseParts(string? partsText)
    {
        if (string.IsNullOrWhiteSpace(partsText)) return null;
        var lines = Regex.Split(partsText.Trim(), "\r\n|\n|\r");
        if (lines.Length < 5 || !lines[0].StartsWith("Goal: ", StringComparison.Ordinal)
            || lines[1] != "Verdict: too-big" || !lines[2].StartsWith("Assessed: ", StringComparison.Ordinal)
            || !lines[3].StartsWith("Why: ", StringComparison.Ordinal)) return null;
        var goalId = lines[0][6..];
        if (!Regex.IsMatch(goalId, @"^g-[0-9a-f]{12}$")) return null;
        var evidenceMatch = Regex.Match(lines[4], @"^Evidence: areas (\d+); files (\d+); steps (\d+); cases (\d+); documents (.+)$");
        if (!evidenceMatch.Success || !int.TryParse(evidenceMatch.Groups[1].Value, out var areas)
            || !int.TryParse(evidenceMatch.Groups[2].Value, out var files)
            || !int.TryParse(evidenceMatch.Groups[3].Value, out var steps)
            || !int.TryParse(evidenceMatch.Groups[4].Value, out var cases)) return null;
        var docsText = evidenceMatch.Groups[5].Value;
        var documents = docsText == "none" ? [] : docsText.Split(", ", StringSplitOptions.None);
        var parts = new List<GoalPart>();
        for (var index = 5; index < lines.Length;)
        {
            if (lines[index].Length == 0) { index++; continue; }
            if (Regex.IsMatch(lines[index], @"^[A-Za-z][^:]*: ")) { index++; continue; }
            var title = Regex.Match(lines[index], @"^(\d+)\. (.+)$");
            if (!title.Success || !int.TryParse(title.Groups[1].Value, out var number) || number != parts.Count + 1) return null;
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            index++;
            while (index < lines.Length && !Regex.IsMatch(lines[index], @"^\d+\. "))
            {
                var field = Regex.Match(lines[index], @"^  ([^:]+): (.*)$");
                if (field.Success && !fields.TryAdd(field.Groups[1].Value, field.Groups[2].Value)) return null;
                index++;
            }
            var id = fields.GetValueOrDefault("Id");
            var branch = fields.GetValueOrDefault("Branch");
            var scopeText = fields.GetValueOrDefault("Scope");
            var depsText = fields.GetValueOrDefault("Depends on");
            var status = fields.GetValueOrDefault("Status");
            var detail = fields.GetValueOrDefault("Detail");
            if (id != $"{goalId}-p{number}" || !GoalSplitting.ValidBranch(branch) || scopeText is null || depsText is null
                || string.IsNullOrWhiteSpace(status) || string.IsNullOrWhiteSpace(detail)) return null;
            var scopes = scopeText.Split(", ", StringSplitOptions.None);
            if (scopes.Length is < 1 or > GoalSplitting.MaxScope || scopes.Any(path => path.Length == 0 || path.Contains('\0') || path.StartsWith('/') || path.Replace('\\', '/').Split('/').Contains(".."))) return null;
            var dependencies = new List<int>();
            if (depsText != "none")
            {
                foreach (var text in depsText.Split(", ", StringSplitOptions.None))
                {
                    if (!int.TryParse(text, out var dependency) || dependency < 1 || dependency >= number || dependencies.Contains(dependency)) return null;
                    dependencies.Add(dependency);
                }
            }
            var commit = fields.GetValueOrDefault("Commit", "");
            parts.Add(new(number, id, title.Groups[2].Value, detail, scopes, dependencies, branch!, status, commit));
        }
        if (parts.Count is < GoalSplitting.MinParts or > GoalSplitting.MaxParts) return null;
        return new(goalId, GoalSplitting.TooBig, lines[3][5..], new(areas, files, steps, cases, documents), lines[2][10..], parts);
    }

    // Call only after WriteParts succeeds. The parent goal and part ID must match the
    // persisted assessment, and dependencies must be merged. Prepare the explicit
    // branch, change Goal/Base/Branch and mark the part building in one
    // atomic plan replacement. No steps or Done history are reset. The original goal is
    // retained as a JSON string in Parts; the assessment Goal remains the parent ID.
    // A retry of an already building/built/merged part is a no-op (including after restart).
    // Failure must prevent proposal launch; git may have switched before a write fails.
    // Callers still own notebook/proposal authorization, launch deduplication and recovery.
    public PlanPrepareResult PrepareFirstPart(string folder, string parentGoal, string partId)
        => PreparePart(folder, parentGoal, partId, firstOnly: true);

    public PlanPrepareResult PrepareNextPart(string folder, string parentGoal, string partId)
        => PreparePart(folder, parentGoal, partId, firstOnly: false);

    PlanPrepareResult PreparePart(string folder, string parentGoal, string partId, bool firstOnly)
    {
        lock (PartUpdates)
        {
            try
            {
                var original = File.ReadAllText(PlanPath(folder));
                var parsed = Parse(original);
                var assessment = ParseParts(parsed.PartsText);
                var part = assessment?.Parts.FirstOrDefault(item => item.Id == partId);
                if (assessment?.GoalId != GoalSplitting.GoalId(parentGoal) || part is null || part.Number < 1
                    || (firstOnly && part.Number != 1))
                    return new(false, Reason: "The saved first part does not match this goal.");
                if (part.DependsOn.Any(number => !assessment.Parts.Any(dependency => dependency.Number == number && dependency.Status == "merged")))
                    return new(false, Reason: "The work plan changed before the first part could start.");
                var partGoal = Block(GoalSplitting.PartGoal(part));
                if (parsed.Goal == partGoal && parsed.Branch == part.Branch && part.Status is "building" or "built" or "merged")
                    return new(true, Git: true, Branch: parsed.Branch, Base: parsed.Base);
                var previousMerged = !firstOnly && assessment.Parts.Any(previous => previous.Status == "merged"
                    && parsed.Goal == Block(GoalSplitting.PartGoal(previous)) && parsed.Branch == previous.Branch);
                if ((parsed.Goal != Block(parentGoal) && !previousMerged) || part.Status != "suggested")
                    return new(false, Reason: "The work plan changed before the first part could start.");
                var prepared = Prepare(folder, new(Goal: GoalSplitting.PartGoal(part), Branch: part.Branch, WriteWorkPlan: false));
                if (!prepared.Ok) return prepared;
                if (!prepared.Git || prepared.Offline || prepared.Branch != part.Branch)
                    return new(false, Reason: "The first part requires a branch from the refreshed remote base." + (prepared.Chat is { Length: > 0 } said ? " " + said : ""));
                var updated = ReplaceSection(original, "Goal", partGoal);
                updated = ReplaceSection(updated, "Base", prepared.Base ?? "");
                updated = ReplaceSection(updated, "Branch", part.Branch);
                var newline = Newline(original);
                var partsHeading = Regex.Match(updated, @"(?m)^## Parts\r?\n[\s\S]*?^Evidence: [^\r\n]*\r?\n");
                var insertion = partsHeading.Index + partsHeading.Length;
                if (partsHeading.Success && !Regex.IsMatch(parsed.PartsText, @"(?m)^Original goal: "))
                    updated = updated.Insert(insertion, "Original goal: " +
                        System.Text.Json.Nodes.JsonValue.Create(parentGoal)!.ToJsonString() + newline);
                updated = ChangePart(updated, partId, "building", "");
                if (!ReplaceUnchanged(folder, original, updated))
                    return new(false, Reason: "The work plan changed before the first part could be saved.");
                return prepared;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { return new(false, Reason: "Could not save the first part: " + error.Message); }
        }
    }

    // Runtime calls built only after Build AND independent Verify succeed, supplying the
    // actual completion commit. This API records that evidence; it does not infer success
    // or mark the parent complete. Only building -> built -> merged is accepted.
    // Same-state retries are no-ops; built cannot be downgraded, and gets another commit only with
    // again: more work was done on a finished part before its merge.
    // Unknown fields, other parts, steps, Done and line endings remain byte-identical.
    public bool UpdatePartStatus(string folder, string parentGoal, string partId, string status, string commit = "", bool again = false)
    {
        lock (PartUpdates)
        {
            try
            {
                if (status is not ("building" or "built" or "merged") ||
                    (status == "built" ? !Regex.IsMatch(commit, @"\A[0-9a-fA-F]{7,40}\z") : status == "building" && commit.Length > 0)) return false;
                var original = File.ReadAllText(PlanPath(folder));
                var parsed = Parse(original);
                var assessment = ParseParts(parsed.PartsText);
                var part = assessment?.Parts.FirstOrDefault(item => item.Id == partId);
                if (assessment?.GoalId != GoalSplitting.GoalId(parentGoal) || part is null || part.Number < 1 ||
                    parsed.Goal != Block(GoalSplitting.PartGoal(part)) || parsed.Branch != part.Branch) return false;
                if (status == "merged")
                {
                    if (part.Status is not ("built" or "merged") || !Regex.IsMatch(part.Commit, @"\A[0-9a-fA-F]{7,40}\z")
                        || (commit.Length > 0 && commit != part.Commit)) return false;
                    commit = part.Commit;
                }
                if (again && part.Status == "built" && status == "built" && part.Commit != commit)
                    return ReplaceUnchanged(folder, original, ChangePart(original, partId, status, commit));
                if (part.Status == status) return part.Commit == commit;
                if (!((part.Status == "building" && status == "built") || (part.Status == "built" && status == "merged"))) return false;
                return ReplaceUnchanged(folder, original, ChangePart(original, partId, status, commit));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    // Restore on the current branch: never switch, stash, reset or discard source work.
    // The orchestrator must first prove that no part has execution evidence.
    public bool RestoreWholeGoal(string folder, string goal)
    {
        lock (PartUpdates)
        {
            try
            {
                var original = File.ReadAllText(PlanPath(folder));
                var parsed = Parse(original);
                var assessment = ParseParts(parsed.PartsText);
                if (assessment is null || assessment.GoalId != GoalSplitting.GoalId(goal)
                    || assessment.Parts.Any(part => part.Status is not ("suggested" or "building" or "dropped") || part.Commit.Length > 0)
                    || (parsed.Goal != Block(goal) && !assessment.Parts.Any(part => parsed.Goal == Block(GoalSplitting.PartGoal(part)))))
                    return false;
                if (IsGit(folder))
                {
                    var status = Git(folder, "status", "--porcelain", "--untracked-files=all");
                    if (!status.Ok || CurrentBranch(folder) != parsed.Branch || status.Stdout.Split('\n')
                        .Any(line => line.Trim().Length > 0 && !IsNoise(line) && DirtyName(line).Replace('\\', '/') != ".planwharf/plan.md"))
                        return false;
                }
                var updated = ReplaceSection(original, "Goal", Block(goal));
                foreach (var part in assessment.Parts) updated = ChangePart(updated, part.Id, "dropped", "");
                return updated == original || ReplaceUnchanged(folder, original, updated);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    static readonly object PartUpdates = new();
    static string Newline(string text) => text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
    static string ReplaceSection(string text, string heading, string body)
    {
        var newline = Newline(text);
        var pattern = new Regex(@"(?m)^## " + Regex.Escape(heading) + @"\r?\n[\s\S]*?(?=^## |\z)");
        var replacement = "## " + heading + newline + newline + body.Replace("\n", newline, StringComparison.Ordinal) + newline + newline;
        return pattern.IsMatch(text) ? pattern.Replace(text, _ => replacement, 1)
            : text.Insert(Regex.Match(text, @"(?m)^## Parts\r?\n").Index, replacement);
    }
    static string ChangePart(string text, string partId, string status, string commit)
    {
        var section = Regex.Match(text, @"(?m)^## Parts\r?\n[\s\S]*?(?=^## |\z)");
        var block = Regex.Matches(section.Value, @"(?m)^\d+\. [^\r\n]+\r?\n[\s\S]*?(?=^\d+\. |\z)")
            .FirstOrDefault(candidate => Regex.IsMatch(candidate.Value, @"(?m)^  Id: " + Regex.Escape(partId) + @"\r?$"));
        if (block is null) throw new IOException(Strings.T("The saved part is missing."));
        var updated = Regex.Replace(block.Value, @"(?m)^  Status: [^\r\n]*", _ => "  Status: " + status);
        if (commit.Length > 0)
        {
            if (Regex.IsMatch(updated, @"(?m)^  Commit: "))
                updated = Regex.Replace(updated, @"(?m)^  Commit: [^\r\n]*", _ => "  Commit: " + commit);
            else updated = Regex.Replace(updated, @"(?m)^  Detail: [^\r\n]*", match => match.Value + Newline(text) + "  Commit: " + commit);
        }
        var offset = section.Index + block.Index;
        return text.Remove(offset, block.Length).Insert(offset, updated);
    }
    bool ReplaceUnchanged(string folder, string original, string updated)
    {
        var path = PlanPath(folder);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, updated);
            if (File.ReadAllText(path) != original) return false;
            AtomicRename.RenameWithRetry(temporary, path, rename: replacePartPlan);
            return true;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public bool WriteParts(string folder, string goal, SizeAssessment assessment)
    {
        var path = PlanPath(folder);
        if (!File.Exists(path) || assessment.Verdict != GoalSplitting.TooBig || assessment.GoalId != GoalSplitting.GoalId(goal)) return false;
        var original = File.ReadAllText(path);
        if (Parse(original).Goal != Block(goal)) return false;
        var newline = original.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var section = "## Parts" + newline + newline + RenderParts(assessment).Replace("\n", newline, StringComparison.Ordinal) + newline + newline;
        var existing = Regex.Match(original, @"(?m)^## Parts\s*\r?\n[\s\S]*?(?=^## [^\r\n]+|\z)");
        string updated;
        if (existing.Success)
        {
            var replacement = existing.Index + existing.Length == original.Length ? section.TrimEnd('\r', '\n') + newline : section;
            updated = original.Remove(existing.Index, existing.Length).Insert(existing.Index, replacement);
        }
        else
        {
            var rules = Regex.Match(original, @"(?m)^## Rules\s*\r?\n");
            if (rules.Success) updated = original.Insert(rules.Index, section);
            else updated = original.TrimEnd('\r', '\n') + newline + newline + section.TrimEnd('\r', '\n') + newline;
        }
        File.WriteAllText(path, updated);
        return true;
    }

    public string? Archive(string folder, string? goal)
    {
        var file = PlanPath(folder);
        if (!File.Exists(file)) return null;
        var dir = Path.Combine(folder, ".planwharf", "done");
        Directory.CreateDirectory(dir);
        var basename = $"{_clock().UtcDateTime:yyyy-MM-dd}-{ShortGoal(goal)}";
        var destination = Path.Combine(dir, basename + ".md");
        for (var number = 2; File.Exists(destination); number++) destination = Path.Combine(dir, $"{basename}-{number}.md");
        File.Copy(file, destination);
        return destination;
    }
    static string ParsedLabel(PlanStep step) => Regex.Replace(Regex.Replace(step.Label, @"^- \[[ xX]\] ", ""), " — .*", "");
    public string WritePlan(string folder, PlanSpec spec)
    {
        var previous = Parse(Read(folder));
        var goal = Block(spec.Goal);
        var same = previous.Goal.Length > 0 && previous.Goal == goal;
        // finish() already archived a finished plan; a new goal archives unfinished work only.
        if (previous.Goal.Length > 0 && !same && previous.Done.Length == 0) Archive(folder, previous.Goal);
        IReadOnlyList<PlanStep> steps;
        if (spec.Steps is { Count: > 0 })
        {
            steps = spec.Steps.Select(step =>
            {
                var label = step.Label.Length > 0 ? step.Label : StepLabel(step, spec.Steps);
                var kept = same && !step.Reset && !step.ExplicitUndone ? previous.Steps.FirstOrDefault(old => old.Done && old.Label.Contains(label, StringComparison.Ordinal)) : null;
                return kept is not null ? new PlanStep(label, true, kept.Commit) : step with { Label = label, Commit = step.Commit };
            }).ToArray();
        }
        else steps = same ? previous.Steps.Select(step => new PlanStep(ParsedLabel(step), step.Done, step.Commit)).ToArray() : [];
        Directory.CreateDirectory(Path.GetDirectoryName(PlanPath(folder))!);
        var rendered = Render(new PlanSpec(goal, spec.Base.Length > 0 ? spec.Base : previous.Base, spec.Branch.Length > 0 ? spec.Branch : previous.Branch, steps, spec.Done ?? (same ? previous.Done : ""))
            { PartsText = spec.PartsText ?? (same ? previous.PartsText : "") }).TrimEnd('\n') + "\n";
        File.WriteAllText(PlanPath(folder), rendered);
        return rendered;
    }
    public bool TickStep(string folder, PlanStep spec)
    {
        var file = PlanPath(folder);
        if (!File.Exists(file)) return false;
        var lines = Regex.Split(File.ReadAllText(file), "\\r?\\n");
        var title = spec.Title.Length > 0 ? Regex.Replace(spec.Title, @"\s+", " ").Trim() : "";
        title = title[..Math.Min(title.Length, 80)];
        var index = title.Length > 0 ? Array.FindIndex(lines, line => line.StartsWith("- [ ]", StringComparison.Ordinal) && line.Contains(title, StringComparison.Ordinal)) : -1;
        if (index < 0 && spec.Role.Length > 0) index = Array.FindIndex(lines, line => line.StartsWith("- [ ]", StringComparison.Ordinal) && line.Contains($"{spec.Role} ({spec.Model}", StringComparison.Ordinal));
        if (index < 0) index = Array.FindIndex(lines, line => line.StartsWith("- [ ]", StringComparison.Ordinal));
        if (index < 0) return false;
        lines[index] = lines[index].Replace("- [ ]", "- [x]", StringComparison.Ordinal) + " — " + (spec.Commit.Length > 0 ? spec.Commit : "not committed");
        File.WriteAllText(file, string.Join("\n", lines).TrimEnd('\n') + "\n");
        return true;
    }
    public bool CurrentBranchExists(string folder, string name) => Git(folder, "show-ref", "--verify", "--quiet", "refs/heads/" + name).Ok;
    public string CurrentBranch(string folder) => IsGit(folder) ? Git(folder, "branch", "--show-current").Stdout.Trim() : "";
    public bool Pushed(string folder, string? branch = null)
    {
        var name = branch ?? CurrentBranch(folder);
        if (name.Length == 0 || !IsGit(folder)) return false;
        var remote = Git(folder, "rev-parse", "origin/" + name);
        var head = Git(folder, "rev-parse", "HEAD");
        return remote.Ok && head.Ok && remote.Stdout.Trim() == head.Stdout.Trim();
    }
    string[] DirtyLines(string folder, bool allUntracked = false)
    {
        var result = allUntracked ? Git(folder, "status", "--porcelain", "--untracked-files=all") : Git(folder, "status", "--porcelain");
        return result.Ok ? result.Stdout.Split('\n').Select(line => line.TrimEnd('\r', '\n')).Where(line => line.Length > 0).ToArray() : [];
    }
    public string CommitNote(string folder)
    {
        if (!IsGit(folder) || DirtyLines(folder).Length > 0) return "not committed";
        var head = Git(folder, "rev-parse", "HEAD");
        if (!head.Ok) return "not committed";
        var full = head.Stdout.Trim();
        var match = Regex.Match(Parse(Read(folder)).Base, @"\b([0-9a-f]{7,40})\b", RegexOptions.IgnoreCase);
        var recorded = match.Success ? match.Groups[1].Value : "";
        if (recorded.Length > 0 && (full.StartsWith(recorded, StringComparison.OrdinalIgnoreCase) || recorded.StartsWith(full[..Math.Min(full.Length, recorded.Length)], StringComparison.OrdinalIgnoreCase))) return "not committed";
        var shortHead = Git(folder, "rev-parse", "--short=7", "HEAD");
        return shortHead.Ok ? shortHead.Stdout.Trim() : "not committed";
    }
    static readonly Regex Secret = new(@"(^|/)(?:\.env(?:\.(?!example$|sample$|template$|dist$)[^/]*)?|id_(?:rsa|dsa|ecdsa|ed25519)|[^/]*\.(?:pem|p12|pfx|key))$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    const long TooLarge = 50L * 1024 * 1024;

    // Without a name and an email git refuses every commit: on the owner's PC no step was saved (28 December 2026). The
    // GitHub account the computer is signed in to signs this commit, with its private address; git's settings stay as they
    // are. When GitHub does not answer, git's own message goes to the chat.
    string[] Author(string folder)
    {
        var name = Git(folder, "config", "user.name").Stdout.Trim();
        var email = Git(folder, "config", "user.email").Stdout.Trim();
        if (name.Length > 0 && email.Length > 0) return [];
        var account = RunGh(folder, "api", "user", "--jq", "\"\\(.id)+\\(.login)@users.noreply.github.com\"");
        var address = Regex.Match(account.Ok ? account.Stdout.Trim() : "", @"\A\d+\+([A-Za-z0-9-]+)@users\.noreply\.github\.com\z");
        if (!address.Success) return [];
        return ["-c", "user.name=" + (name.Length > 0 ? name : address.Groups[1].Value), "-c", "user.email=" + (email.Length > 0 ? email : address.Value)];
    }

    /// <summary>
    /// Saves what the crew has in the folder as a commit on the work's own branch, after a step that finished. Nothing is
    /// sent to GitHub. Seven finished files stayed unsaved for hours (owner, 28 December 2026: "Attiva salvataggio").
    /// Commit is empty when nothing was saved, and Reason then says why, or is empty when there was nothing to save.
    /// </summary>
    public (string Commit, string Reason) SaveStep(string folder, string title, string body)
    {
        if (!IsGit(folder)) return ("", "");
        var branch = CurrentBranch(folder);
        // Only the branch that Planwharf made for this work: main and any other branch are the owner's.
        if (branch.Length == 0 || branch is "main" or "master" || branch != Parse(Read(folder)).Branch) return ("", "");
        var main = Git(folder, "symbolic-ref", "--short", "refs/remotes/origin/HEAD");
        if (main.Ok && main.Stdout.Trim() == "origin/" + branch) return ("", "");
        var listed = Git(folder, "status", "--porcelain", "-z", "--untracked-files=all");
        if (!listed.Ok) return ("", "git could not read the folder.");
        var rows = listed.Stdout.Split('\0');
        var files = new List<string>();
        for (var i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            if (row.Length < 4) continue;
            if (row[0] == 'U' || row[1] == 'U' || row[..2] is "AA" or "DD") return ("", "the folder has a merge with conflicts.");
            if (!IsNoise(row)) files.Add(row[3..]);
            if (row[0] is 'R' or 'C') i++;
        }
        if (files.Count == 0) return ("", "");
        if (Git(folder, "rev-parse", "-q", "--verify", "MERGE_HEAD").Ok) return ("", "a merge is not finished in the folder.");
        if (files.FirstOrDefault(name => Secret.IsMatch(name)) is { } secret) return ("", $"{secret} may hold a password or a key. Add it to .gitignore, or commit yourself.");
        if (files.FirstOrDefault(name => new FileInfo(Path.Combine(folder, name)) is { Exists: true, Length: > TooLarge }) is { } large)
            return ("", $"{large} is larger than 50 MB, and GitHub may refuse it. Add it to .gitignore, or commit yourself.");
        var added = Git(folder, "add", "-A");
        var saved = added.Ok ? Git(folder, 60000, [.. Author(folder), "commit", "-m", title, "-m", body]) : added;
        if (!saved.Ok)
        {
            Git(folder, "reset", "-q");
            var said = FirstLine((saved.Stderr.Trim().Length > 0 ? saved.Stderr : saved.Stdout).Trim());
            return ("", "git said: " + LogRedaction.Redact(said.Length > 0 ? said : saved.Error ?? "commit failed"));
        }
        var head = Git(folder, "rev-parse", "HEAD");
        return (head.Ok ? head.Stdout.Trim() : "", "");
    }

    // Whether the branch in the folder holds commits that the main branch on GitHub does not have.
    bool HasOwnCommits(string folder, string? main) =>
        main is not null && Git(folder, "rev-list", "--count", main + "..HEAD") is { Ok: true, Stdout: var count } && int.TryParse(count.Trim(), out var ahead) && ahead > 0;

    // The last commit of a branch the folder is no longer on, or "" when the branch is gone or holds nothing new.
    public string BranchCommit(string folder, string branch)
    {
        if (branch.Length == 0 || !IsGit(folder)) return "";
        foreach (var name in new[] { "refs/heads/" + branch, "refs/remotes/origin/" + branch })
        {
            var tip = Git(folder, "rev-parse", "--verify", "--quiet", name);
            var full = tip.Stdout.Trim();
            if (!tip.Ok || full.Length < 7) continue;
            var match = Regex.Match(Parse(Read(folder)).Base, @"\b([0-9a-f]{7,40})\b", RegexOptions.IgnoreCase);
            return match.Success && full.StartsWith(match.Groups[1].Value, StringComparison.OrdinalIgnoreCase) ? "" : full[..7];
        }
        return "";
    }
    public bool Finish(string folder, string? summary = null, string? branch = null, bool? pushed = null)
    {
        if (!File.Exists(PlanPath(folder))) return false;
        var parsed = Parse(Read(folder));
        var chosenBranch = branch ?? (parsed.Branch.Length > 0 ? parsed.Branch : CurrentBranch(folder));
        if (chosenBranch.Length == 0) chosenBranch = "(none)";
        var sent = pushed ?? Pushed(folder, chosenBranch);
        var lines = new List<string>();
        if (parsed.Goal.Length > 0) lines.Add("Goal: " + parsed.Goal);
        if (!string.IsNullOrWhiteSpace(summary)) lines.Add("Summary: " + summary.Trim());
        lines.Add("Branch: " + chosenBranch);
        lines.Add("Pushed: " + (sent ? "yes" : "no"));
        WritePlan(folder, new(parsed.Goal, parsed.Base, chosenBranch, parsed.Steps.Select(step => new PlanStep(ParsedLabel(step), step.Done, step.Commit)).ToArray(), string.Join("\n", lines)));
        Archive(folder, parsed.Goal);
        return true;
    }
    public void EnsureExclude(string folder, bool keepWorkPlan = false)
    {
        var located = Git(folder, "rev-parse", "--git-path", "info/exclude");
        if (!located.Ok || located.Stdout.Trim().Length == 0) return;
        var raw = located.Stdout.Trim();
        var file = Path.GetFullPath(Path.IsPathRooted(raw) ? raw : Path.Combine(folder, raw));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var current = File.Exists(file) ? File.ReadAllText(file) : "";
        if (keepWorkPlan)
        {
            var next = Regex.Replace(current, "(?m)^" + Regex.Escape(ExcludeMarker) + "\\r?\\n/\\.planwharf/\\r?\\n", "");
            if (next != current) File.WriteAllText(file, next);
            return;
        }
        if (Regex.Split(current, "\\r?\\n").Any(line => line.Trim() == ExcludeLine)) return;
        var suffix = current.Length > 0 && !current.EndsWith('\n') ? "\n" : "";
        File.WriteAllText(file, current + suffix + ExcludeMarker + "\n" + ExcludeLine + "\n");
    }
    string? PullRequestBranch(string folder, string text)
    {
        var match = Regex.Match(text, @"\bpull request #(\d+)\b", RegexOptions.IgnoreCase);
        if (!match.Success) return null;
        // The PR lookup is optional. A failed lookup falls through to normal branch naming.
        var result = _git.RunGh(folder, ["pr", "view", match.Groups[1].Value, "--json", "headRefName", "--jq", ".headRefName"]);
        var name = result.Ok ? result.Stdout.Trim() : "";
        return Regex.IsMatch(name, "^[A-Za-z0-9][A-Za-z0-9._/-]*$") ? name : null;
    }
    string? LeadingBranch(string folder, string text)
    {
        var match = Regex.Match(text, @"^\s*on\s+([A-Za-z0-9][A-Za-z0-9._-]*/[A-Za-z0-9._/-]*[A-Za-z0-9_-])\s*[,:]", RegexOptions.IgnoreCase);
        if (!match.Success) return null;
        var name = match.Groups[1].Value;
        return CurrentBranchExists(folder, name) || Git(folder, "show-ref", "--verify", "--quiet", "refs/remotes/origin/" + name).Ok ? name : null;
    }
    string? RemoteDefault(string folder)
    {
        var symbolic = Git(folder, "symbolic-ref", "--short", "refs/remotes/origin/HEAD");
        if (symbolic.Ok && symbolic.Stdout.Trim().Length > 0) return symbolic.Stdout.Trim();
        var listed = Git(folder, 30000, "ls-remote", "--symref", "origin", "HEAD");
        var match = listed.Ok ? Regex.Match(listed.Stdout, @"ref:\s+refs/heads/(\S+)\s+HEAD") : Match.Empty;
        if (match.Success) return "origin/" + match.Groups[1].Value;
        if (Git(folder, "rev-parse", "--verify", "--quiet", "origin/main").Ok) return "origin/main";
        if (Git(folder, "rev-parse", "--verify", "--quiet", "origin/master").Ok) return "origin/master";
        return null;
    }
    /// <summary>
    /// The files named in the text that main on GitHub changed since the work's branch left it, and that the branch does
    /// not already have as they are there. Null when it cannot be known. Only reads: the folder stays as it is.
    /// </summary>
    public PlanSources.Found? ChangedOnMain(string folder, string text, bool fetch)
    {
        if (!IsGit(folder)) return null;
        // Offline, what this computer already knows of main still counts.
        if (fetch) Git(folder, 30000, "fetch", "origin");
        if (RemoteDefault(folder) is not { } remote) return null;
        var main = Git(folder, "rev-parse", "--verify", "--quiet", remote + "^{commit}");
        var start = Git(folder, "merge-base", "HEAD", remote);
        if (!main.Ok || !start.Ok) return null;
        var (commit, since) = (main.Stdout.Trim(), start.Stdout.Trim());
        if (commit == since) return new(commit, []);
        var changed = Git(folder, "diff", "--name-only", "--no-renames", "-z", since, commit);
        if (!changed.Ok) return null;
        var found = new List<PlanSources.Source>();
        foreach (var path in Autonomy.NamedDocuments(text, changed.Stdout.Split('\0', StringSplitOptions.RemoveEmptyEntries)))
        {
            var blob = Git(folder, "rev-parse", "--verify", "--quiet", commit + ":" + path).Stdout.Trim();
            if (blob.Length > 0 && Git(folder, "rev-parse", "--verify", "--quiet", "HEAD:" + path).Stdout.Trim() == blob) continue;
            found.Add(new(path, blob, Git(folder, "diff", "--no-ext-diff", "--no-renames", since, commit, "--", path).Stdout.Trim()));
        }
        return new(commit, found);
    }

    public string? TextAt(string folder, string commit, string path) =>
        Git(folder, "show", commit + ":" + path) is { Ok: true } shown ? shown.Stdout : null;

    PlanPrepareResult SwitchTo(string folder, string name, string? startPoint)
    {
        if (CurrentBranchExists(folder, name))
        {
            if (Git(folder, "branch", "--show-current").Stdout.Trim() == name) return new(true);
            var switched = Git(folder, "switch", name);
            return switched.Ok ? new(true) : new(false, Reason: $"Could not switch to {name}: {FirstLine(switched.Stderr.Length > 0 ? switched.Stderr : switched.Error ?? "git switch failed")}");
        }
        var args = startPoint is null ? new[] { "switch", "-c", name } : new[] { "switch", "--no-track", "-c", name, startPoint };
        var made = Git(folder, args);
        return made.Ok ? new(true) : new(false, Reason: $"Could not create {name}: {FirstLine(made.Stderr.Length > 0 ? made.Stderr : made.Error ?? "git switch failed")}");
    }
    /// <summary>
    /// Puts the folder back on the branch of the stopped work, when something moved it to another one and nothing in it is
    /// unsaved. Returns the branch it was on, or "" when nothing changed.
    /// </summary>
    public string ReturnToWork(string folder)
    {
        if (!IsGit(folder)) return "";
        var (here, branch) = (CurrentBranch(folder), Parse(Read(folder)).Branch);
        if (here.Length == 0 || branch.Length == 0 || here == branch || !CurrentBranchExists(folder, branch)
            || DirtyLines(folder).Any(line => !IsNoise(line))) return "";
        return Git(folder, "switch", branch).Ok ? here : "";
    }

    /// <summary>
    /// Moves the branch of the work to what the main branch on GitHub holds now, when the work has saved nothing on it yet:
    /// a crew that had waited for a merge was started again on the code from before it, and stopped again (owner,
    /// 1 January 2027). Returns the new commit, or "" when nothing moved. It only goes forward and never touches unsaved files.
    /// </summary>
    public string CatchUp(string folder)
    {
        if (!IsGit(folder)) return "";
        var (here, original) = (CurrentBranch(folder), Read(folder));
        if (here.Length == 0 || here != Parse(original).Branch || RemoteDefault(folder) is not { } main || here == main.Split('/', 2)[^1]
            || DirtyLines(folder).Any(line => !IsNoise(line)) || !Git(folder, 30000, "fetch", "origin").Ok) return "";
        var moved = Forward(folder, main);
        if (moved.Length > 0) File.WriteAllText(PlanPath(folder), ReplaceSection(original, "Base", $"{main} {ShortSha(moved)}"));
        return moved;
    }

    // Only forward: with a commit of its own, or unsaved changes in the way, git leaves the branch as it is.
    string Forward(string folder, string main)
    {
        var before = Git(folder, "rev-parse", "HEAD").Stdout.Trim();
        if (HasOwnCommits(folder, main) || !Git(folder, 30000, "merge", "--ff-only", main).Ok) return "";
        var after = Git(folder, "rev-parse", "HEAD").Stdout.Trim();
        return after == before ? "" : after;
    }

    public PlanPrepareResult Prepare(string folder, PlanPrepareOptions options)
    {
        if (!IsGit(folder))
        {
            var goal = options.Goal.Trim();
            if (options.WriteWorkPlan && (goal.Length > 0 || options.Steps is { Count: > 0 })) WritePlan(folder, new(goal, "Not a git repository.", "(none)", options.Steps, ""));
            return new(true, Git: false);
        }
        if (!options.KeepWorkPlan) EnsureExclude(folder);
        var goalText = options.Goal.Trim();
        var asked = options.Branch is not null && Regex.IsMatch(options.Branch, "^[A-Za-z0-9][A-Za-z0-9._/-]*$") ? options.Branch : null;
        var dirty = DirtyLines(folder, options.KeepWorkPlan).Where(line => !IsNoise(line)).ToList();
        var named = asked ?? NamedBranch(goalText) ?? PullRequestBranch(folder, goalText) ?? LeadingBranch(folder, goalText);
        // Work that corrects or checks the unfinished one before it needs that work in the folder: the files went to the
        // stash, the new branch came from main, and the crew tested the old code (owner, 27 December 2026).
        // The same when its steps are already saved as commits. GitHub is read first: a branch merged there is not gone on with.
        var here = CurrentBranch(folder);
        var crewBranch = here.Length > 0 && here == Parse(Read(folder)).Branch && here != RemoteDefault(folder)?.Split('/', 2)[^1];
        if (crewBranch && dirty.Count == 0) Git(folder, 30000, "fetch", "origin");
        var ownCommits = crewBranch && HasOwnCommits(folder, RemoteDefault(folder));
        var kept = named is null && options.PreviousUnfinished && crewBranch && (dirty.Count > 0 || ownCommits) ? here : null;
        var unsent = ownCommits && !Pushed(folder, here);
        var name = named ?? kept ?? BranchName(goalText, null);
        if (options.KeepWorkPlan)
        {
            var previous = Parse(Read(folder));
            if (previous.Goal.Length > 0 && previous.Goal == Block(options.Goal) && previous.Branch == CurrentBranch(folder) && previous.Done.Length == 0)
                dirty.RemoveAll(line => line == "?? .planwharf/plan.md");
        }
        var setAside = "";
        if (dirty.Count > 0 && CurrentBranch(folder) != name)
        {
            var names = dirty.Select(DirtyName).Where(value => value.Length > 0).Take(8);
            var stashed = Git(folder, "stash", "push", "-u", "-m", "Planwharf set these aside to start " + name);
            if (!stashed.Ok) return new(false, Reason: DirtyMessage(dirty));
            setAside = $"Set aside uncommitted changes so the crew could start: {string.Join(", ", names)}. They are safe in the git stash of this folder, under the name \"Planwharf set these aside to start {name}\".";
        }
        if (options.KeepWorkPlan) EnsureExclude(folder, true);
        var fetched = Git(folder, 30000, "fetch", "origin");
        string baseText, baseSha;
        string? startPoint = null, chat = null;
        if (!fetched.Ok)
        {
            var head = Git(folder, "rev-parse", "HEAD");
            baseSha = head.Ok ? head.Stdout.Trim() : "";
            var shown = ShortSha(baseSha);
            baseText = $"Offline: the remote could not be read, so this work starts on the current commit {shown}.";
            // What git said, so the reason is never a guess.
            var said = LogRedaction.Redact(FirstLine((fetched.Stderr ?? "").Trim()) is { Length: > 0 } line ? line : (fetched.Error ?? ""));
            chat = $"The remote could not be read, so the crew starts on the current commit {shown}." + (said.Length > 0 ? $" Git said: {said}" : "");
        }
        else
        {
            var remote = RemoteDefault(folder);
            if (remote is null) return new(false, Reason: "The remote has no default branch. Set origin/HEAD, then press Let the crew do it again.");
            var sha = Git(folder, "rev-parse", remote);
            if (!sha.Ok) return new(false, Reason: $"Could not read {remote}. Fetch the remote, then press Let the crew do it again.");
            baseSha = sha.Stdout.Trim();
            baseText = $"{remote} {ShortSha(baseSha)}";
            startPoint = remote;
        }
        var remoteOnly = !CurrentBranchExists(folder, name) && Git(folder, "show-ref", "--verify", "--quiet", "refs/remotes/origin/" + name).Ok;
        var existed = CurrentBranchExists(folder, name) || remoteOnly;
        var switchedResult = SwitchTo(folder, name, remoteOnly ? "origin/" + name : existed ? null : startPoint);
        if (!switchedResult.Ok) return switchedResult;
        if (existed && startPoint is not null)
        {
            // The same goal started again has the same branch: with nothing saved on it, it begins from main as it is now.
            // A branch that the goal names is the owner's choice and stays where it is.
            if (named is null) Forward(folder, startPoint);
            var since = Git(folder, "merge-base", "HEAD", startPoint);
            if (!since.Ok || since.Stdout.Trim().Length == 0) return new(false, Reason: $"Branch {name} has no history in common with {startPoint}. Delete the branch and press Let the crew do it again.");
            baseSha = since.Stdout.Trim();
            baseText = $"{startPoint} {ShortSha(baseSha)}";
        }
        if (baseSha.Length > 0 && !Git(folder, "merge-base", "--is-ancestor", baseSha, "HEAD").Ok)
            return new(false, Reason: $"Branch {name} does not contain {baseText}. Start again from that commit, or delete the branch and press Let the crew do it again.");
        var current = Git(folder, "branch", "--show-current").Stdout.Trim();
        if (current.Length == 0) current = name;
        if (options.WriteWorkPlan) WritePlan(folder, new(goalText, baseText, current, options.Steps ?? []));
        if (kept is not null && kept != BranchName(goalText, null)) setAside = dirty.Count > 0
            ? $"The work before this one is not finished and not saved, so the crew goes on from its files, on branch {kept}."
            : $"The work before this one is not finished, so the crew goes on from it, on branch {kept}.";
        if (unsent && current != here)
            setAside = (setAside + $" The work on branch {here} is saved on this computer and is not on GitHub yet.").Trim();
        if (setAside.Length > 0) chat = chat is null ? setAside : setAside + " " + chat;
        // Offline only when the remote could not be read: changes set aside alone also leave a chat line
        // (owner, 17 December 2026: a split part refused to start after Planwharf set changes aside).
        return new(true, true, current, baseText, !fetched.Ok, chat);
    }
}
