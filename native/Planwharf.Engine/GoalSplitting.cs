using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Planwharf.Engine;

public sealed record SizeEvidence(int Areas, int Files, int Steps, int Cases, IReadOnlyList<string> Documents);
public sealed record GoalPart(int Number, string Id, string Title, string Detail,
    IReadOnlyList<string> Scope, IReadOnlyList<int> DependsOn, string Branch, string Status = "suggested", string Commit = "");
public sealed record SizeAssessment(string GoalId, string Verdict, string Why, SizeEvidence Evidence,
    string AssessedAt, IReadOnlyList<GoalPart> Parts);
public sealed record AssessInput(string Name, string Goal, IReadOnlyList<string> Files, JsonArray Documents,
    IReadOnlyList<string> ProposedSlices, SizeEvidence Measured);
public sealed record AssessContext(string GoalId, string GoalBranch, string NowIso, SizeEvidence Measured);
public sealed record AssessResult(SizeAssessment? Assessment, string Problem) { public bool Ok => Assessment is not null; }

public static class GoalSplitting
{
    public const string Fits = "fits", TooBig = "too-big";
    public static string PartGoal(GoalPart part) => part.Title + ": " + part.Detail;
    public static GoalPart? NextReadyPart(SizeAssessment assessment) => assessment.Parts
        .Where(part => part.Status == "suggested" && part.DependsOn.All(number =>
            assessment.Parts.Any(dependency => dependency.Number == number && dependency.Status == "merged")))
        .OrderBy(part => part.Number).FirstOrDefault();

    public static bool AllPartsMerged(SizeAssessment assessment) =>
        assessment.Parts.Count > 0 && assessment.Parts.All(part => part.Status == "merged");

    public static string PartMergedStartedMessage(int mergedNumber, int totalParts, GoalPart nextPart) =>
        $"Part {mergedNumber} of {totalParts} was merged: Planwharf started part {nextPart.Number}, {nextPart.Title}.";

    public static string AllPartsMergedMessage(int totalParts) =>
        $"All {totalParts} parts were merged: the original goal is complete.";
    public const int MinParts = 2, MaxParts = 6;
    public const int AreasThreshold = 3, FilesThreshold = 20, StepsThreshold = 10, CasesThreshold = 15;
    public const int MaxTitle = 100, MaxDetail = 600, MaxWhy = 300, MaxScope = 30, MaxPath = 200, MaxCount = 10000;

    static string Clean(string? value) => Regex.Replace(value ?? "", @"\s+", " ").Trim();
    static string Clip(string value, int limit) => value[..Math.Min(value.Length, limit)];

    public static string GoalId(string? goal)
    {
        var normalized = Clean((goal ?? "").Replace("\r\n", "\n").Replace('\r', '\n'));
        return normalized.Length == 0 ? "" : "g-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized))).ToLowerInvariant()[..12];
    }

    public static bool ValidBranch(string? name) => name is { Length: > 0 and <= 120 }
        && Regex.IsMatch(name, @"^[A-Za-z0-9][A-Za-z0-9._/-]*$", RegexOptions.CultureInvariant)
        && !name.Contains("..", StringComparison.Ordinal) && !name.Contains("//", StringComparison.Ordinal)
        && !name.EndsWith('/') && !name.EndsWith('.') && !name.EndsWith(".lock", StringComparison.OrdinalIgnoreCase);

    public static string PartBranch(string? goalBranch, string goalId, int number)
    {
        var candidate = $"{goalBranch}-part-{number}";
        return ValidBranch(goalBranch) && ValidBranch(candidate) ? candidate : $"planwharf/{goalId}-part-{number}";
    }

    public static int CountCases(string? documentText)
    {
        var inCases = false;
        var count = 0;
        foreach (var line in Regex.Split(documentText ?? "", "\r\n|\n|\r"))
        {
            var heading = Regex.Match(line, @"^#{1,6}\s+(.+)");
            if (heading.Success) inCases = Regex.IsMatch(heading.Groups[1].Value, "check|case|test|accept", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            else if (inCases && Regex.IsMatch(line, @"^\s{0,3}\d{1,3}[.)]\s")) count++;
        }
        return count;
    }

    public static SizeEvidence Measure(JsonArray documents)
    {
        var paths = new List<string>();
        var cases = 0;
        foreach (var document in documents)
        {
            if (document is not JsonObject obj) continue;
            var path = obj["path"]?.GetValue<string>();
            if (path is null) continue;
            paths.Add(path);
            cases += CountCases(obj["text"]?.GetValue<string>());
        }
        return new(0, 0, 0, cases, paths);
    }

    public static string AssessPrompt(AssessInput input) =>
        $"Project: {input.Name}\nGoal: {input.Goal}\nFiles:\n{string.Join("\n", input.Files)}\n" +
        $"Named documents:\n{string.Join("\n", input.Documents.Select(d => $"{d?["path"]}: {d?["text"]}"))}\n" +
        $"Proposed slices:\n{string.Join("\n", input.ProposedSlices)}\nMeasured cases: {input.Measured.Cases}\n" +
        "One pull request should touch one part of the app and carry what one change can review. " +
        "Each suggested part must stand alone as its own pull request. Part 1 must not depend on another part. " +
        "Reply with only this JSON object: {\"verdict\":\"fits\"|\"too-big\",\"why\":\"...\",\"areas\":N,\"files\":N,\"steps\":N,\"cases\":N,\"parts\":[{\"title\":\"...\",\"detail\":\"...\",\"files\":[\"relative/path\"],\"dependsOn\":[0]}]}. dependsOn uses zero-based indexes of earlier parts.";

    static bool Count(JsonObject obj, string name, out int count)
    {
        count = 0;
        try { return obj[name] is JsonValue value && value.TryGetValue<int>(out count) && count is >= 0 and <= MaxCount; }
        catch { return false; }
    }

    public static AssessResult ParseAssessment(string? reply, AssessContext context)
    {
        var start = reply?.IndexOf('{') ?? -1;
        var end = reply?.LastIndexOf('}') ?? -1;
        if (start < 0 || end <= start) return new(null, "no JSON object");
        JsonObject? root;
        try { root = JsonNode.Parse(reply![start..(end + 1)]) as JsonObject; }
        catch { return new(null, "invalid JSON object"); }
        if (root is null) return new(null, "invalid JSON object");
        string? verdict;
        try { verdict = root["verdict"]?.GetValue<string>(); }
        catch { return new(null, "unknown verdict"); }
        if (verdict is not (Fits or TooBig)) return new(null, "unknown verdict");
        foreach (var name in new[] { "areas", "files", "steps", "cases" })
            if (!Count(root, name, out _)) return new(null, "missing or invalid count: " + name);
        var why = root["why"] is JsonValue whyValue && whyValue.TryGetValue<string>(out var reason) ? Clean(reason) : "";
        if (why.Length == 0) return new(null, "missing why");
        var evidence = new SizeEvidence(root["areas"]!.GetValue<int>(), root["files"]!.GetValue<int>(),
            root["steps"]!.GetValue<int>(), Math.Max(root["cases"]!.GetValue<int>(), context.Measured.Cases), context.Measured.Documents);
        if (verdict == Fits) return new(new(context.GoalId, Fits, Clip(why, MaxWhy), evidence, context.NowIso, []), "");
        if (evidence.Areas < AreasThreshold && evidence.Files < FilesThreshold && evidence.Steps < StepsThreshold && evidence.Cases < CasesThreshold)
            return new(null, "too-big without evidence");
        if (root["parts"] is not JsonArray rawParts || rawParts.Count is < MinParts or > MaxParts)
            return new(null, "needs 2 to 6 parts");
        var parts = new List<GoalPart>();
        var titles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < rawParts.Count; index++)
        {
            if (rawParts[index] is not JsonObject raw) return new(null, $"part {index + 1}: invalid object");
            var title = raw["title"] is JsonValue titleValue && titleValue.TryGetValue<string>(out var titleText) ? Clean(titleText) : "";
            var detail = raw["detail"] is JsonValue detailValue && detailValue.TryGetValue<string>(out var detailText) ? Clean(detailText) : "";
            if (title.Length is 0 or > MaxTitle || !titles.Add(title)) return new(null, $"part {index + 1}: invalid or duplicate title");
            if (detail.Length == 0) return new(null, $"part {index + 1}: missing detail");
            if (raw["files"] is not JsonArray files || files.Count is < 1 or > MaxScope) return new(null, $"part {index + 1}: invalid scope");
            var scope = new List<string>();
            foreach (var file in files)
            {
                if (file is not JsonValue pathValue || !pathValue.TryGetValue<string>(out var path) || !ValidScope(path))
                    return new(null, $"part {index + 1}: absolute or parent path");
                scope.Add(path.Replace('\\', '/'));
            }
            if (raw["dependsOn"] is not JsonArray dependencies) return new(null, $"part {index + 1}: invalid dependencies");
            var depends = new List<int>();
            foreach (var node in dependencies)
            {
                if (node is not JsonValue value || !value.TryGetValue<int>(out var dependency) || dependency < 0 || dependency >= index || depends.Contains(dependency + 1))
                    return new(null, index == 0 ? "part 1 depends on another part" : $"part {index + 1}: depends on a later or duplicate part");
                depends.Add(dependency + 1);
            }
            parts.Add(new(index + 1, $"{context.GoalId}-p{index + 1}", title, Clip(detail, MaxDetail), scope, depends,
                PartBranch(context.GoalBranch, context.GoalId, index + 1)));
        }
        return new(new(context.GoalId, TooBig, Clip(why, MaxWhy), evidence, context.NowIso, parts), "");
    }

    static bool ValidScope(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > MaxPath || path.Contains('\0')
            || path.Contains('\n') || path.Contains('\r') || Path.IsPathRooted(path)
            || path.StartsWith('/') || path.StartsWith('\\') || Regex.IsMatch(path, @"^[A-Za-z]:")) return false;
        return !path.Replace('\\', '/').Split('/').Contains("..");
    }

    public static string OwnerMessage(SizeAssessment assessment, bool saved)
    {
        var lines = new List<string> { $"Too big for one pull request: Planwharf suggests {assessment.Parts.Count} parts. Nothing was started." };
        foreach (var part in assessment.Parts)
        {
            var line = $"{part.Number}. {part.Title} (branch {part.Branch})" +
                (part.DependsOn.Count > 0 ? ", after " + string.Join(", ", part.DependsOn) : "");
            lines.Add(line);
        }
        lines.Add(saved ? "The parts are saved in .planwharf/plan.md." : "The parts could not be saved in .planwharf/plan.md.");
        if (assessment.Parts.Count > 0)
        {
            var prefix = $"To go on, start a goal for one part, for example: \"{assessment.Parts[0].Title}: ";
            var remaining = Math.Max(0, 1900 - string.Join("\n", lines).Length - prefix.Length - 4);
            lines.Add(prefix + Clip(assessment.Parts[0].Detail, remaining) + "\".");
        }
        return string.Join("\n", lines);
    }
}
