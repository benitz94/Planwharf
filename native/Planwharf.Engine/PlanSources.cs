using System.Text.Json.Nodes;

namespace Planwharf.Engine;

/// <summary>
/// The files a plan comes from (a roadmap the goal names, for example) when main changed them after the work started.
/// The work's branch keeps the old copy, so the crew went on with the old plan and stopped on an error that main had
/// already corrected (owner, 30 December 2026, attempt 550).
/// </summary>
public static class PlanSources
{
    const int MaxDiff = 8000;

    public sealed record Found(string Commit, IReadOnlyList<Source> Files);
    public sealed record Source(string Path, string Blob, string Diff);

    public static JsonObject? Save(Found? found) => found is null || found.Files.Count == 0 ? null : new JsonObject
    {
        ["commit"] = found.Commit,
        ["files"] = new JsonArray(found.Files.Select(file => (JsonNode?)new JsonObject { ["path"] = file.Path, ["blob"] = file.Blob, ["diff"] = Clip(file.Diff) }).ToArray())
    };

    // The files that changed since the last reading, so the same news is told once and gives one new chance.
    public static IReadOnlyList<string> News(JsonObject? before, Found? found) => (found?.Files ?? [])
        .Where(file => !Files(before).Any(old => Text(old["path"]) == file.Path && Text(old["blob"]) == file.Blob)).Select(file => file.Path).ToList();

    public static IEnumerable<JsonObject> Files(JsonObject? saved) => (saved?["files"] as JsonArray ?? []).OfType<JsonObject>();

    // For the lead and for every worker, or "" when nothing changed.
    public static string Tell(JsonObject? saved)
    {
        var files = Files(saved).ToList();
        if (files.Count == 0) return "";
        var commit = Text(saved!["commit"]);
        var parts = new List<string>
        {
            "Main changed files this plan comes from after the work started. The copies in the project folder are the old ones. "
            + "The version on main wins over the goal, the instructions of the steps and earlier results wherever they disagree. "
            + "If a step stopped on something corrected here, that cause is gone: plan and work from the new text, and do not repeat the old one."
        };
        foreach (var file in files)
            parts.Add($"{Text(file["path"])}, whole new text: git show {commit}:\"{Text(file["path"])}\". What changed:\n<<<\n{Text(file["diff"])}\n>>>");
        return string.Join("\n", parts);
    }

    static string Clip(string text) => text.Length <= MaxDiff ? text : text[..MaxDiff] + "\n[the rest is in the whole new text]";
    static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";
}
