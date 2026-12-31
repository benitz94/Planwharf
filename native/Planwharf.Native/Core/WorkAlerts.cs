using System.Text.Json.Nodes;
using Planwharf.Engine;

namespace Planwharf.Native.Core;

public sealed record AlertOptions(bool Notification = true, bool Flash = true, bool Sound = true)
{
    public static AlertOptions Read(JsonNode? saved) => new(Flag(saved?["alertNotification"]), Flag(saved?["alertFlash"]), Flag(saved?["alertSound"]));

    static bool Flag(JsonNode? node) => node is not JsonValue v || !v.TryGetValue<bool>(out var flag) || flag;
}

public sealed record WorkAlert(string Goal, bool Done, AlertOptions Options, string? CustomMessage = null)
{
    public string Message => !string.IsNullOrEmpty(CustomMessage) ? CustomMessage : $"{Goal} {(Done ? Strings.T("is done") : Strings.T("needs you"))}";
}

public static class WorkAlerts
{
    static string S(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var text) ? text : "";
    static bool B(JsonNode? node) => node is JsonValue v && v.TryGetValue<bool>(out var flag) && flag;

    // Compare whole works, never steps. The first snapshot establishes a baseline without replaying old work.
    public static IReadOnlyList<WorkAlert> Decide(JsonNode? previous, JsonNode current, AlertOptions options)
    {
        if (previous == null) return [];
        var alerts = new List<WorkAlert>();
        foreach (var row in (current["projects"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var id = S(row["id"]);
            var old = (previous["projects"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(p => S(p["id"]) == id);
            if (old == null) continue;
            var goal = S(row["megaTask"]?["title"]);
            if (goal.Length == 0) goal = S(row["goal"]);
            if (goal.Length == 0) goal = S(row["name"]);
            if (row["goalSplit"]?["chainAlert"] is JsonObject chainAlert)
            {
                var key = S(chainAlert["key"]);
                var text = S(chainAlert["text"]);
                var oldChainAlert = old["goalSplit"]?["chainAlert"] as JsonObject;
                if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(text)
                    && (key != S(oldChainAlert?["key"]) || text != S(oldChainAlert?["text"])))
                {
                    var done = chainAlert["done"] is JsonValue ? B(chainAlert["done"]) : S(chainAlert["type"]).Equals("done", StringComparison.OrdinalIgnoreCase);
                    alerts.Add(new WorkAlert(goal, done, options, CustomMessage: text));
                    continue;
                }
            }
            var outcome = Outcome(current, row);
            if (outcome.Length == 0) continue;
            if (S(old["megaTask"]?["id"]) == S(row["megaTask"]?["id"]) && Outcome(previous, old) == outcome) continue;
            alerts.Add(new WorkAlert(goal, outcome == "done", options));
        }
        return alerts;
    }

    static string Outcome(JsonNode snapshot, JsonObject row)
    {
        var checks = ProjectViews.ResolveCheckOutcomes(row);
        var stop = S(snapshot["autonomy"]?[S(row["id"])]?["stopReason"]);
        if (stop is "GOAL_REACHED" or "GOAL_PART_BUILT") return !checks.IsLegacy && !checks.HasUnmet ? "done" : "needs you";
        if (stop.Length > 0) return "needs you";
        var status = S(row["megaTask"]?["status"]).ToUpperInvariant();
        if (status == "COMPLETE") return !checks.IsLegacy && !checks.HasUnmet ? "done" : "needs you";
        // Planwharf is already looking for a way to go on: it needs the owner only if it gives up (29 December 2026).
        if (status is "FAILED" or "PAUSED" && B(snapshot["autonomy"]?[S(row["id"])]?["enabled"])
            && !B(row["goalSplit"]?["chainPaused"]) && Autonomy.WorkEnded(S(row["checkpoint"]?["reason"]))) return "";
        if (status is "FAILED" or "BLOCKED" or "PAUSED" or "READY_FOR_APPROVAL") return "needs you";
        return "";
    }
}
