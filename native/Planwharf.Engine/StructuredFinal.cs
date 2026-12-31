// Port of engine/structured-final.cjs.
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Planwharf.Engine;

// Claude can return the worker result as schema-checked final output, saving the
// file-writing call. Grok is deliberately excluded: on 2026-11-03 grok-4.7 with
// --json-schema reported nonexistent files and passing tests. See docs/PROJECT-AUTONOMY.md.
public static class StructuredFinal
{
    public const int MaxOutputChars = 8 * 1024 * 1024;
    internal static readonly string[] IdentityKeys = ["resultId", "attemptId", "subTaskId", "megaTaskId"];
    static readonly char[] WhiteSpace = "\u0009\u000a\u000b\u000c\u000d\u0020\u00a0\u1680\u2000\u2001\u2002\u2003\u2004\u2005\u2006\u2007\u2008\u2009\u200a\u2028\u2029\u202f\u205f\u3000\ufeff".ToCharArray();
    internal static string Trim(string text) => text.Trim(WhiteSpace);
    internal static string? String(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    internal static JsonNode? Field(JsonNode? node, string key) => node is JsonObject o ? o[key] : null;
    // JS: null, false, "" and numeric 0 are falsy. JsonValue may store 0 as int, long or double.
    internal static bool Truthy(JsonNode? node)
    {
        if (node is null) return false;
        if (node is not JsonValue v) return true;
        return v.GetValueKind() switch
        {
            JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.False => false,
            JsonValueKind.String => v.GetValue<string>().Length > 0,
            JsonValueKind.Number => Convert.ToDouble(v.ToString(), System.Globalization.CultureInfo.InvariantCulture) != 0,
            _ => true
        };
    }
    public static bool SupportsFinalResult(JsonNode? model)
    {
        var adapter = Field(model, "adapter");
        return String(Truthy(adapter) ? adapter : Field(model, "provider")) == "claude";
    }

    public static JsonObject ResultSchema(JsonObject identity)
    {
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (var key in IdentityKeys)
        {
            properties[key] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(identity[key]?.DeepClone()) };
            required.Add((JsonNode?)JsonValue.Create(key));
        }
        foreach (var key in new[] { "status", "summary", "filesChanged", "tests", "blockers", "nextAction" }) required.Add((JsonNode?)JsonValue.Create(key));
        properties["status"] = JsonNode.Parse("""{"type":"string","enum":["COMPLETE","FAILED","BLOCKED"]}""");
        properties["summary"] = new JsonObject { ["type"] = "string" };
        properties["filesChanged"] = Strings();
        properties["tests"] = JsonNode.Parse("""{"type":"array","items":{"type":"object","required":["command","status","evidence"],"properties":{"command":{"type":"string"},"status":{"type":"string","enum":["PASSED","FAILED","NOT_RUN"]},"evidence":{"type":"string"}}}}""");
        properties["blockers"] = Strings();
        properties["nextAction"] = new JsonObject { ["type"] = "string" };
        properties["reportPath"] = new JsonObject { ["type"] = "string" };
        properties["sources"] = Strings();
        properties["recommendedNextAction"] = new JsonObject { ["type"] = "string" };
        return new JsonObject { ["type"] = "object", ["required"] = required, ["properties"] = properties };
    }

    static JsonNode Strings() => JsonNode.Parse("""{"type":"array","items":{"type":"string"}}""")!;

    // Format captured from Claude Code stream-json output, 2026-11-03.
    public static JsonNode? ReadFinalResult(string? adapter, string? output)
    {
        if (adapter != "claude" || output is null || Trim(output).Length == 0) return null;
        foreach (var line in Trim(output).Split('\n').Reverse())
        {
            JsonNode? item;
            try { item = JsonNode.Parse(line.TrimEnd('\r')); }
            catch (System.Text.Json.JsonException) { continue; }
            if (String(Field(item, "type")) == "result")
                return Truthy(Field(item, "is_error")) ? null : Field(item, "structured_output")?.DeepClone() ?? FencedResult(String(Field(item, "result")));
        }
        return null;
    }

    // When Claude Code gives no structured_output, the worker's last ```json block in its final text is the result, if
    // it is an object. The runner still validates it (identity, files, tests) like any result file.
    public static JsonNode? FencedResult(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var blocks = System.Text.RegularExpressions.Regex.Matches(text, "```json[ \t]*\r?\n(.*?)\r?\n```", System.Text.RegularExpressions.RegexOptions.Singleline);
        for (var i = blocks.Count - 1; i >= 0; i--)
        {
            try { if (JsonNode.Parse(blocks[i].Groups[1].Value) is JsonObject found) return found; }
            catch (JsonException) { }
        }
        return null;
    }

    /// <summary>
    /// Normalized view of tests[]: raw command/status/evidence are kept verbatim; claimed is the canonical
    /// state the worker asserted and negativeControl is a signal found in the status or evidence.
    /// The result itself is never modified.
    /// </summary>
    public static JsonArray TestClaims(JsonNode? result)
    {
        var claims = new JsonArray();
        if (Field(result, "tests") is not JsonArray tests) return claims;
        for (var i = 0; i < tests.Count; i++)
        {
            if (tests[i] is not JsonObject test) continue;
            var status = String(test["status"]);
            var evidence = String(test["evidence"]);
            var command = String(test["command"]) ?? "";
            claims.Add((JsonNode)new JsonObject
            {
                ["index"] = i,
                ["command"] = command,
                ["normalizedCommand"] = CheckOutcomes.NormalizeCommand(command),
                ["status"] = status,
                ["evidence"] = evidence,
                ["claimed"] = CheckOutcomes.CanonicalState(status),
                ["negativeControl"] = CheckOutcomes.NegativeControl(status) ?? CheckOutcomes.NegativeControl(evidence)
            });
        }
        return claims;
    }

    static readonly System.Text.RegularExpressions.Regex ForTheOwner = new(@"^[ \t#*_]*For the owner to check\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.Multiline);

    /// <summary>
    /// Negative-control signals (NOT_RUN, exit 127, command not found, not executed, timeout, launch failure)
    /// in status, summary, blockers and tests[] status/evidence. Each item names its source and signal.
    /// </summary>
    public static JsonArray NegativeControls(JsonNode? result)
    {
        var found = new JsonArray();
        void Scan(string source, string? text)
        {
            if (CheckOutcomes.NegativeControl(text) is { } signal)
                found.Add((JsonNode)new JsonObject { ["source"] = source, ["signal"] = signal, ["text"] = text });
        }
        Scan("status", String(Field(result, "status")));
        // Execution.NotABlocker asks for the list "For the owner to check:" of what cannot be done here. Its "GitHub CI was
        // not run" stopped finished work (owner's attempts 630 and 636, 31 December 2026). It is left out only when a check passed.
        var summary = String(Field(result, "summary"));
        if (summary is not null && String(Field(result, "status")) == "COMPLETE" && ForTheOwner.Match(summary) is { Success: true } list
            && TestClaims(result).OfType<JsonObject>().Any(claim => CheckOutcomes.CanonicalState(String(claim["status"])) == CheckOutcomes.Passed))
            summary = summary[..list.Index];
        Scan("summary", summary);
        if (Field(result, "blockers") is JsonArray blockers)
            for (var i = 0; i < blockers.Count; i++) Scan($"blockers[{i}]", String(blockers[i]));
        foreach (var claim in TestClaims(result).OfType<JsonObject>())
        {
            var index = claim["index"]!.GetValue<int>();
            Scan($"tests[{index}].status", String(claim["status"]));
            Scan($"tests[{index}].evidence", String(claim["evidence"]));
        }
        return found;
    }
}
