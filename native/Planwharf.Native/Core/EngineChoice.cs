using System.Text.Json.Nodes;
using Planwharf.Engine;

namespace Planwharf.Native.Core;

// Testable logic for the Settings engine choice: normalise the saved preference, exact owner
// labels, active-versus-saved-next-start display, and refuse a change while work or a reply runs.
// Choosing an engine saves the next start only; it never restyles or reconnects the open window.
public static class EngineChoice
{
    public const string Node = EngineFactory.Node;
    public const string CSharp = EngineFactory.CSharp;

    // Combined choice label from the job 53 sheet. Individual strings follow.
    public static string CombinedLabel() => Strings.T("Engine: Node (default) / C# (test)");
    public static string LabelEngine() => Strings.T("Engine");
    public static string LabelNode() => Strings.T("Node (default)");
    public static string LabelCSharp() => Strings.T("C# (test)");
    public static string TestWarning() => Strings.T("C# is being tested. Some things may not work as expected.");
    public static string RestartMessage() => Strings.T("Restart Planwharf to use this choice.");
    public static string WorkRunningMessage() =>
        Strings.T("Work or a reply is still running. Stop the work or wait for the reply, then change the engine.");
    public static string SaveFailedMessage() => Strings.T("Could not save the engine choice.");

    // Missing, invalid or unreadable values become Node (the everyday default).
    public static string Normalize(string? preference) => EngineFactory.Normalize(preference);

    public static string LabelOf(string? preference) =>
        Normalize(preference) == CSharp ? LabelCSharp() : LabelNode();

    // True when the saved next-start choice differs from the engine that is actually running.
    public static bool SavedDiffersFromActive(string? saved, string? active) =>
        Normalize(saved) != Normalize(active);

    // Show the C# test warning when C# is selected for next start or is the active engine.
    public static bool ShowTestWarning(string? saved, string? active) =>
        Normalize(saved) == CSharp || Normalize(active) == CSharp;

    // Line shown when saved next-start and active differ (active is what counts after a restart).
    public static string ActiveRunningLine(string? active) =>
        Strings.Format("Running now: {0}", LabelOf(active));

    public static string SavedNextStartLine(string? saved) =>
        Strings.Format("Next start: {0}", LabelOf(saved));

    // Refuse while any project has running work (ChatMode.WorkInFlight), running research, a
    // spawned worker, another live background operation, or an in-flight chat reply.
    public static bool IsWorkOrReplyRunning(
        JsonNode? snapshot,
        bool chatReplyInFlight = false,
        bool otherBackgroundRunning = false)
    {
        if (chatReplyInFlight || otherBackgroundRunning) return true;
        if (snapshot is null) return false;
        // A snapshot that is not an object cannot show the work is idle; refuse instead of throwing.
        if (snapshot is not JsonObject) return true;

        if (IsTruthy(snapshot["modelsChecking"])) return true;

        foreach (var item in snapshot["projects"] as JsonArray ?? [])
        {
            if (item is JsonObject row && ChatMode.WorkInFlight(row)) return true;
        }

        foreach (var item in snapshot["researches"] as JsonArray ?? [])
        {
            if (item is not JsonObject research) continue;
            if (ChatMode.WorkInFlight(research)) return true;
            var status = StrictString(research["status"]).ToLowerInvariant();
            if (status is "watching" or "running" or "needs_approval") return true;
            if (IsTruthy(research["alive"])) return true;
            if (IsPositiveNumber(research["pid"])) return true;
        }

        return false;
    }

    // Result of attempting to choose a next-start engine. Ok means the preference may be saved;
    // the caller still reports a write failure separately and never claims a restart happened.
    public sealed record ChangeResult(bool Ok, string? Message)
    {
        public static ChangeResult Allowed() => new(true, null);
        public static ChangeResult Refused(string message) => new(false, message);
    }

    // Recheck immediately before saving. A stale snapshot must not slip through.
    public static ChangeResult CanChange(
        string? wanted,
        JsonNode? freshSnapshot,
        bool chatReplyInFlight = false,
        bool otherBackgroundRunning = false)
    {
        _ = Normalize(wanted);
        if (IsWorkOrReplyRunning(freshSnapshot, chatReplyInFlight, otherBackgroundRunning))
            return ChangeResult.Refused(WorkRunningMessage());
        return ChangeResult.Allowed();
    }

    static string StrictString(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";

    // A positive number, whether the node is JsonElement-backed (parsed JSON, where double reads it)
    // or CLR-backed (an in-memory int or long, where double can fail). A string pid never counts.
    static bool IsPositiveNumber(JsonNode? node)
    {
        if (node is not JsonValue value) return false;
        if (value.TryGetValue<double>(out var d)) return d > 0;
        if (value.TryGetValue<long>(out var l)) return l > 0;
        if (value.TryGetValue<int>(out var i)) return i > 0;
        return false;
    }

    static bool IsTruthy(JsonNode? node)
    {
        if (node is null) return false;
        if (node is JsonValue value)
        {
            if (value.TryGetValue<bool>(out var flag)) return flag;
            if (value.TryGetValue<double>(out var number)) return number != 0;
            if (value.TryGetValue<string>(out var text)) return text.Length > 0;
        }
        return true;
    }
}
