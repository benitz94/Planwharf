// Port of engine/saving-mode.cjs.
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Planwharf.Engine;

// Per-project saving mode. Normal keeps today's picking. Safe drops flagship models.
// Ultra safe keeps light models only. This is not a second picker: the existing
// pickers ask Allows and then choose as they do now.
public static class SavingMode
{
    public static readonly IReadOnlyList<string> Modes = ["normal", "safe", "ultra-safe"];
    public const string Default = "normal";

    // Keys are the stored weights. "flagship" and "mid" are class names, not keys.
    public static readonly IReadOnlyDictionary<string, string> WeightClass =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["premium"] = "flagship",
            ["default"] = "mid",
            ["light"] = "light"
        };

    public static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Labels =
        new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal)
        {
            ["en"] = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["normal"] = "Normal",
                ["safe"] = "Safe",
                ["ultra-safe"] = "Ultra safe"
            },
            ["it"] = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["normal"] = "Normale",
                ["safe"] = "Sicura",
                ["ultra-safe"] = "Ultra sicura"
            }
        };

    private static readonly string[] TierClass = ["flagship", "mid", "light"];

    public static string? Normalize(string? value)
    {
        // JavaScript: trim, lower case, each underscore run becomes one hyphen, then any
        // whitespace run (the JavaScript \s set, not a single double space) becomes one space.
        var mode = CollapseJsWhitespace(CollapseUnderscores(JsTrim(value ?? "").ToLowerInvariant()));
        if (mode is "normal" or "normale") return "normal";
        if (mode is "safe" or "sicura" or "sicuro") return "safe";
        if (mode is "ultra-safe" or "ultra safe" or "ultrasafe" or "ultra sicura" or "ultra sicuro") return "ultra-safe";
        return null;
    }

    public static string Persisted(string? value) => Normalize(value) ?? Default;

    // A weight the owner set in Team (premium, default, light). Anything else is not an override.
    public static string? TeamWeight(string? value)
    {
        var weight = JsTrim(value ?? "").ToLowerInvariant();
        if (weight is "premium" or "flagship") return "premium";
        if (weight is "default" or "mid") return "default";
        if (weight == "light") return "light";
        return null;
    }

    // Team weight wins. Otherwise tier is leadTier: 0 flagship, 1 mid, 2 light.
    public static string ModelClass(JsonObject? model, int? tier = null)
    {
        if (model != null && ExactText(model["weightSource"]) == "team" && ClassOfWeight(model["weight"]) is string teamClass)
            return teamClass;

        var hasRank = tier.HasValue;
        var ranked = tier ?? 0;
        if (!hasRank) hasRank = TryJsInteger(model?["leadTier"], out ranked);
        if (hasRank && ranked is >= 0 and <= 2) return TierClass[ranked];

        if (model != null && ClassOfWeight(model["weight"]) is string weightClass)
            return weightClass;
        return "mid";
    }

    public static IReadOnlyList<string> AllowedClasses(string? mode)
    {
        var saved = Persisted(mode);
        if (saved == "safe") return ["mid", "light"];
        if (saved == "ultra-safe") return ["light"];
        return ["flagship", "mid", "light"];
    }

    public static bool Allows(string? mode, JsonObject? model, int? tier = null) =>
        AllowedClasses(mode).Contains(ModelClass(model, tier));

    // Exact chat orders. Chat modes (Talk, Plan) stay with their own parser.
    // The JavaScript tests these with anchored alternatives; after trim, lower case,
    // trailing punctuation and whitespace collapse, each alternative is one exact string.
    public static JsonObject? Order(string? text)
    {
        var lowered = JsTrim(text ?? "").ToLowerInvariant();
        var command = CollapseJsWhitespace(JsTrim(StripTrailingPunctuation(lowered)));
        if (command.Length == 0) return null;
        var mode = command switch
        {
            "mode normal" or "modalita normale" or "modalità normale" => "normal",
            "mode safe" or "modalita sicura" or "modalità sicura" => "safe",
            "mode ultra safe" or "mode ultra-safe" or "modalita ultra sicura" or "modalità ultra sicura" => "ultra-safe",
            _ => null
        };
        if (mode == null) return null;
        return new JsonObject
        {
            ["action"] = "saving-mode",
            ["savingMode"] = mode
        };
    }

    public static string Label(string? mode, string? language = null)
    {
        var lang = language == "it" ? "it" : "en";
        return Labels[lang][Persisted(mode)];
    }

    public static string BlockedReason(JsonObject? request)
    {
        // The JavaScript default `= {}` applies only when the argument is missing.
        // An explicit null throws while the parameter is destructured.
        if (request is null)
            throw new InvalidOperationException("Cannot destructure property 'mode' of '(intermediate value)(intermediate value)(intermediate value)' as it is null.");
        // `leftOut = []` does not replace an explicit null, and `.length` then throws.
        if (ExplicitNull(request, "leftOut") || ExplicitNull(request, "underLimit"))
            throw new InvalidOperationException("Cannot read properties of null (reading 'length')");
        var name = Label(StringArg(request["mode"]));
        var step = Truthy(request["title"]) ? "\"" + Slice(JsToString(request["title"]), 80) + "\"" : "this step";
        var job = Truthy(request["role"]) ? JsToString(request["role"]) : "Build";
        var parts = new List<string>();
        if (JoinList(request["leftOut"]) is string leftOut)
            parts.Add($"{name} leaves out {leftOut}");
        if (JoinList(request["underLimit"]) is string underLimit)
            parts.Add($"under their limit: {underLimit}");
        var why = parts.Count > 0 ? " " + string.Join(". ", parts) + "." : "";
        return $"Stopped: {name} allows no model for {job} on {step}.{why} Change the saving mode in Team, or give an allowed model the role.";
    }

    public static string LeadFallbackNote(string? mode, JsonObject? model)
    {
        var name = Present(model?["label"]) ?? Present(model?["id"]) ?? "a model";
        return $"{Label(mode)} allows no lead. Planwharf keeps {name}, the best model of the lowest class that can still answer.";
    }

    public static string VerifyLightNote(string? mode) =>
        $"{Label(mode)} uses a light model to verify. The usual strong model for Verify gives way to this mode.";

    public static string LeadInstruction(string? mode)
    {
        var saved = Persisted(mode);
        if (saved == "safe")
            return "Saving mode is Safe: do not choose a flagship model for the lead or the crew. Use mid and light models only.";
        if (saved == "ultra-safe")
            return "Saving mode is Ultra safe: use light models only for the lead and the crew. A light model verifies, and that replaces the usual strong model for Verify.";
        return "";
    }

    public static string ChangedSentence(string? mode, string? language)
    {
        var name = Label(mode, language);
        if (language == "it") return $"La modalità di risparmio è ora {name}. Vale dal prossimo passo.";
        return $"Saving mode is now {name}. It applies from the next step.";
    }

    private static string? ClassOfWeight(JsonNode? weight)
    {
        var text = ExactText(weight);
        return text != null && WeightClass.TryGetValue(text, out var cls) ? cls : null;
    }

    // Number.isInteger: a JSON number with no fraction. Strings and booleans are not integers.
    private static bool TryJsInteger(JsonNode? node, out int value)
    {
        value = 0;
        if (node is not JsonValue json || json.GetValueKind() != JsonValueKind.Number) return false;
        if (json.TryGetValue<int>(out value)) return true;
        if (json.TryGetValue<long>(out var asLong))
        {
            if (asLong is < int.MinValue or > int.MaxValue) return false;
            value = (int)asLong;
            return true;
        }
        if (!json.TryGetValue<double>(out var asDouble)
            || !double.IsFinite(asDouble)
            || asDouble != Math.Truncate(asDouble)
            || asDouble < int.MinValue
            || asDouble > int.MaxValue)
            return false;
        value = (int)asDouble;
        return true;
    }

    private static string? StringArg(JsonNode? node) => ExactText(node);

    private static string? ExactText(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    // JavaScript || : missing, null, false, 0 and "" drop through. Objects and arrays stay.
    internal static string? CoercedName(JsonNode? node) => Present(node);

    private static string? Present(JsonNode? node) => Truthy(node) ? JsToString(node) : null;

    private static bool Truthy(JsonNode? node)
    {
        if (node is null) return false;
        if (node is not JsonValue value) return true;
        return value.GetValueKind() switch
        {
            JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.False => false,
            JsonValueKind.String => value.GetValue<string>().Length > 0,
            JsonValueKind.Number => NumberValue(value) != 0,
            _ => true
        };
    }

    private static double NumberValue(JsonValue value)
    {
        if (value.TryGetValue<double>(out var number)) return number;
        if (value.TryGetValue<long>(out var whole)) return whole;
        return 0;
    }

    private static string JsToString(JsonNode? node)
    {
        if (node is null) return "null";
        if (node is JsonArray array) return JsArrayToString(array);
        if (node is JsonObject) return "[object Object]";
        if (node is not JsonValue value) return "";
        return value.GetValueKind() switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => "null",
            JsonValueKind.String => value.GetValue<string>(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Number => JsNumberString(value),
            _ => value.ToJsonString()
        };
    }

    // Array.prototype.toString joins with "," and turns null into an empty string.
    private static string JsArrayToString(JsonArray array)
    {
        var parts = new string[array.Count];
        for (var i = 0; i < array.Count; i++)
        {
            var item = array[i];
            parts[i] = item is null || (item is JsonValue empty && empty.GetValueKind() is JsonValueKind.Null or JsonValueKind.Undefined)
                ? ""
                : JsToString(item);
        }
        return string.Join(",", parts);
    }

    // True only when the property is present and JSON null. A missing property stays the default [].
    private static bool ExplicitNull(JsonObject request, string name) =>
        request.TryGetPropertyValue(name, out var node)
        && (node is null || node is JsonValue value && value.GetValueKind() is JsonValueKind.Null or JsonValueKind.Undefined);

    private static string? JoinList(JsonNode? node)
    {
        if (node is not JsonArray array || array.Count == 0) return null;
        var parts = new string[array.Count];
        for (var i = 0; i < array.Count; i++)
        {
            var item = array[i];
            parts[i] = item is null || (item is JsonValue empty && empty.GetValueKind() is JsonValueKind.Null or JsonValueKind.Undefined)
                ? ""
                : JsToString(item);
        }
        return string.Join(", ", parts);
    }

    private static string JsNumberString(JsonValue value)
    {
        if (value.TryGetValue<int>(out var i)) return i.ToString(CultureInfo.InvariantCulture);
        if (value.TryGetValue<long>(out var l) && l >= int.MinValue && l <= int.MaxValue)
            return l.ToString(CultureInfo.InvariantCulture);
        if (!value.TryGetValue<double>(out var d)) return value.ToJsonString();
        if (double.IsNaN(d)) return "NaN";
        if (double.IsPositiveInfinity(d)) return "Infinity";
        if (double.IsNegativeInfinity(d)) return "-Infinity";
        return d.ToString("R", CultureInfo.InvariantCulture);
    }

    // JavaScript String.slice counts UTF-16 code units, the same as a .NET string index.
    private static string Slice(string text, int length) =>
        text.Length <= length ? text : text.Substring(0, length);

    private static string StripTrailingPunctuation(string value)
    {
        var end = value.Length;
        while (end > 0 && value[end - 1] is '.' or '!' or '?') end--;
        return end == value.Length ? value : value.Substring(0, end);
    }

    // White space that JavaScript trim and \s (without the unicode flag) both remove.
    // U+0085 is white space in .NET and is not in that set.
    private static bool IsJsWhitespace(char c)
    {
        if (c is '\t' or '\n' or '\v' or '\f' or '\r' or '\u2028' or '\u2029' or '\ufeff')
            return true;
        return char.GetUnicodeCategory(c) == UnicodeCategory.SpaceSeparator;
    }

    private static string JsTrim(string value)
    {
        var start = 0;
        var end = value.Length - 1;
        while (start <= end && IsJsWhitespace(value[start])) start++;
        while (end >= start && IsJsWhitespace(value[end])) end--;
        return start == 0 && end == value.Length - 1 ? value : value.Substring(start, end - start + 1);
    }

    private static string CollapseUnderscores(string value)
    {
        if (value.IndexOf('_') < 0) return value;
        var built = new StringBuilder(value.Length);
        var inRun = false;
        foreach (var c in value)
        {
            if (c == '_')
            {
                if (inRun) continue;
                built.Append('-');
                inRun = true;
            }
            else
            {
                inRun = false;
                built.Append(c);
            }
        }
        return built.ToString();
    }

    private static string CollapseJsWhitespace(string value)
    {
        // A lone tab or a no-break space is still one JavaScript \s, so it becomes a space.
        foreach (var c in value)
        {
            if (c != ' ' && IsJsWhitespace(c)) return CollapseJsWhitespaceSlow(value);
        }
        return value.Contains("  ", StringComparison.Ordinal) ? CollapseJsWhitespaceSlow(value) : value;
    }

    private static string CollapseJsWhitespaceSlow(string value)
    {
        var built = new StringBuilder(value.Length);
        var inRun = false;
        foreach (var c in value)
        {
            if (IsJsWhitespace(c))
            {
                if (inRun) continue;
                built.Append(' ');
                inRun = true;
            }
            else
            {
                inRun = false;
                built.Append(c);
            }
        }
        return built.ToString();
    }
}
