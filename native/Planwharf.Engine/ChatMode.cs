// Port of engine/chat-mode.cjs.
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Planwharf.Engine;

// Per-project chat mode: Talk or Plan. Pipeline is reserved for a later job: it is never accepted, never
// shown and never restored. Auto was removed: the crew starts only when the owner presses Let the crew do it.
public static class ChatMode
{
    public static readonly IReadOnlyList<string> VISIBLE = ["talk", "plan"];
    public static readonly IReadOnlyList<string> RESERVED = ["pipeline"];
    public const string DEFAULT = "plan";

    public static string? Normalize(string? value)
    {
        var mode = (value ?? "").Trim().ToLowerInvariant();
        return VISIBLE.Contains(mode) ? mode : null;
    }

    // Talk and Plan are saved. Anything else, including a former Auto and the reserved Pipeline, reads as Plan.
    public static string Persisted(string? value)
    {
        var mode = Normalize(value);
        return mode is "talk" or "plan" ? mode : DEFAULT;
    }

    public static string TalkInstruction() =>
        "This project is in Talk: a conversation to think an idea through. " +
        "Do not suggest a goal for the crew. " +
        "Do not write a line that starts with \"Suggested next goal:\". " +
        "Do not offer to start work. Nothing starts from this conversation.";

    public static string AdditionInstruction() =>
        "While work is running, when the user talks about something to add, help shape the plan, then end with one line that starts exactly with \"Addition to this work:\" followed by the agreed addition in one or two sentences, instead of a suggested next goal. " +
        "After finished work, say briefly what it did when it helps. " +
        "The user adds it with the Add to this work button; never claim it has started, and never say you created a task.";

    public static string Label(string? mode) => mode switch
    {
        "talk" => "Talk",
        "plan" => "Plan",
        _ => "Plan"
    };

    // JavaScript /^...$/im and /gim: ECMAScript keeps \s and . ASCII-like; Multiline makes ^/$ per line.
    const RegexOptions Marker = RegexOptions.ECMAScript | RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Compiled;
    static readonly Regex Suggested = new(@"^\s*\**Suggested next goal:\**\s*(.+)$", Marker);
    static readonly Regex StripSuggested = new(@"^\s*\**Suggested next goal:\**\s*.+(?:\r?\n)?", Marker);
    static readonly Regex AdditionMarker = new(@"^\s*\**Addition to this work:\**\s*(.+)$", Marker);
    static readonly Regex StripAddition = new(@"^\s*\**Addition to this work:\**\s*.+(?:\r?\n)?", Marker);
    static readonly Regex CollapseBlanks = new(@"\n{3,}", RegexOptions.ECMAScript | RegexOptions.Compiled);

    public static string? SuggestedGoal(string? answer)
    {
        var match = Suggested.Match(answer ?? "");
        if (!match.Success) return null;
        var goal = match.Groups[1].Value.Trim();
        return goal.Length > 0 ? goal : null;
    }

    public static string WithoutSuggestion(string? answer) =>
        CollapseBlanks.Replace(StripSuggested.Replace(answer ?? "", ""), "\n\n").Trim();

    public static string? Addition(string? answer)
    {
        var match = AdditionMarker.Match(answer ?? "");
        if (!match.Success) return null;
        var text = match.Groups[1].Value.Trim();
        return text.Length > 0 ? text : null;
    }

    public static string WithoutAddition(string? answer) =>
        CollapseBlanks.Replace(StripAddition.Replace(answer ?? "", ""), "\n\n").Trim();

    // A running goal, including one waiting for approval. Switching must not cancel it.
    public static bool WorkInFlight(JsonObject? row)
    {
        if (row is null) return false;
        var mega = MegaStatus(row).ToUpperInvariant();
        if (mega is "RUNNING" or "READY_FOR_APPROVAL") return true;
        // Stopped work (a failed step, Resume from checkpoint) still takes additions: the lead offers "Addition to
        // this work" instead of a new goal that cannot start beside it (owner, 17 December 2026).
        if (mega == "PAUSED") return true;
        if (IsJsonTrue(row["canStop"])) return true;
        var status = StrictString(row["status"]);
        if (status is "watching" or "needs_approval") return true;
        if (row["dispatch"] is not JsonArray dispatch) return false;
        foreach (var part in dispatch)
        {
            if (part is JsonObject obj && IsTruthy(obj["alive"])) return true;
        }
        return false;
    }

    // Short orders. mode manual selects Plan: there is no separate visible Manual position.
    // mode auto only sets the approval mode, as it did before the chat modes: it is not a chat mode.
    public static JsonObject? Order(string? text)
    {
        var command = TrailingPunct.Replace((text ?? "").Trim().ToLowerInvariant(), "").Trim();
        if (command.Length == 0) return null;
        if (TalkOrder.IsMatch(command)) return Pack("talk");
        if (PlanOrder.IsMatch(command)) return Pack("plan");
        if (PipelineOrder.IsMatch(command)) return RejectPipeline();
        if (!WantsMode.IsMatch(command)) return null;
        if (PipelineWord.IsMatch(command)) return RejectPipeline();
        if (AutoWord.IsMatch(command) && !AutoStart.IsMatch(command))
            return new JsonObject { ["action"] = "mode", ["mode"] = "auto" };
        if (ManualWord.IsMatch(command)) return Pack("plan", "manual");
        if (TalkWord.IsMatch(command) || ChatWord.IsMatch(command)) return Pack("talk");
        if (PlanWord.IsMatch(command)) return Pack("plan");
        return null;
    }

    const RegexOptions Js = RegexOptions.ECMAScript | RegexOptions.Compiled;
    const RegexOptions JsI = Js | RegexOptions.IgnoreCase;
    static readonly Regex TrailingPunct = new(@"[.!?]+$", Js);
    static readonly Regex TalkOrder = new(@"^(?:mode talk|mode chat|modalit[aà] chat)$", Js);
    static readonly Regex PlanOrder = new(@"^(?:mode plan|modalit[aà] (?:plan|piano))$", Js);
    static readonly Regex PipelineOrder = new(@"^(?:mode pipeline|modalit[aà] pipeline)$", Js);
    // JS \b is ASCII; the lookbehind after à keeps modalità a command after the accented letter.
    static readonly Regex WantsMode = new(@"\b(mode|modalit[aà]|switch to|set to|passa a|passa ad)(?:\b|(?<=[à]))", JsI);
    static readonly Regex PipelineWord = new(@"\bpipeline\b", JsI);
    static readonly Regex AutoWord = new(@"\b(automatic|auto)\b", JsI);
    static readonly Regex AutoStart = new(@"\bauto start\b", JsI);
    static readonly Regex ManualWord = new(@"\b(manual|manuale)\b", JsI);
    static readonly Regex TalkWord = new(@"\btalk\b", JsI);
    static readonly Regex ChatWord = new(@"\bchat\b", JsI);
    static readonly Regex PlanWord = new(@"\b(?:plan|piano)\b", JsI);

    static JsonObject Pack(string chatMode, string? approval = null) => new()
    {
        ["action"] = "mode",
        ["mode"] = approval == "manual" ? "manual" : chatMode,
        ["chatMode"] = chatMode
    };

    static JsonObject RejectPipeline() => new()
    {
        ["action"] = "reject",
        ["mode"] = "pipeline"
    };

    static string MegaStatus(JsonObject row)
    {
        if (row["megaTask"] is not JsonObject megaTask) return "";
        var status = megaTask["status"];
        return IsTruthy(status) ? CoerceString(status) : "";
    }

    static string? StrictString(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.String && value.TryGetValue<string>(out var text)
            ? text
            : null;

    static string CoerceString(JsonNode? node)
    {
        if (node is null) return "";
        if (node is JsonValue value)
        {
            return value.GetValueKind() switch
            {
                JsonValueKind.String => value.TryGetValue<string>(out var text) ? text : "",
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                JsonValueKind.Number => value.ToJsonString(),
                _ => ""
            };
        }
        if (node is JsonArray) return node.ToJsonString();
        return "[object Object]";
    }

    static bool IsJsonTrue(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.True;

    static bool IsTruthy(JsonNode? node)
    {
        if (node is null) return false;
        if (node is JsonObject or JsonArray) return true;
        if (node is not JsonValue value) return true;
        return value.GetValueKind() switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined or JsonValueKind.False => false,
            JsonValueKind.True => true,
            JsonValueKind.Number => NumberTruthy(value),
            JsonValueKind.String => value.TryGetValue<string>(out var text) && text.Length > 0,
            _ => true
        };
    }

    static bool NumberTruthy(JsonValue value) =>
        double.TryParse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? number != 0 && !double.IsNaN(number)
            : true;
}
