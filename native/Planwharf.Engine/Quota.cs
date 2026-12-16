// Port of quota.js.
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Planwharf.Engine;

// Remaining-quota sentence for one plan. The browser root / window / AMD wrapper stays in quota.js.
public static class Quota
{
    public static JsonObject Describe(JsonNode? plan)
    {
        double? value = null;
        if (plan is JsonObject obj && Truthy(obj, "readable"))
        {
            if (Finite(obj, "leftPct", out var left)) value = left;
            else if (Finite(obj, "pct", out var pct)) value = 100 - pct;
        }
        if (value is null) return Unread();
        var remaining = ClampRound(value.Value);
        var band = remaining >= 75 ? "green" : remaining >= 50 ? "orange" : remaining >= 25 ? "yellow" : "red";
        var text = remaining + "% REMAINING" + (remaining == 0 ? " \u00b7 EXHAUSTED" : "");
        return new JsonObject
        {
            ["remaining"] = JsonValue.Create(remaining),
            ["band"] = band,
            ["text"] = text
        };
    }

    public static string Html(JsonNode? plan)
    {
        var described = Describe(plan);
        return "<span class=\"quota-remaining quota-" + described["band"]!.GetValue<string>() + "\">" + described["text"]!.GetValue<string>() + "</span>";
    }

    static JsonObject Unread() => new()
    {
        ["remaining"] = null,
        ["band"] = "grey",
        ["text"] = "REMAINING UNREAD"
    };

    // JavaScript Math.round: a midpoint goes toward +infinity, then the result is clamped to 0..100.
    static int ClampRound(double value)
    {
        var rounded = JsRound(value);
        if (double.IsNaN(rounded) || rounded <= 0) return 0;
        if (rounded >= 100) return 100;
        return (int)rounded;
    }

    static double JsRound(double number)
    {
        if (double.IsNaN(number) || double.IsInfinity(number)) return number;
        if (number < 0.5 && number > 0) return 0;
        if (number < 0 && number >= -0.5) return 0;
        var floor = Math.Floor(number);
        return number - floor >= 0.5 ? floor + 1 : floor;
    }

    static bool Truthy(JsonObject owner, string key)
    {
        if (!owner.TryGetPropertyValue(key, out var node) || node is null) return false;
        if (node is not JsonValue value) return true;
        return value.GetValueKind() switch
        {
            JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.False => false,
            JsonValueKind.String => value.GetValue<string>().Length > 0,
            JsonValueKind.Number => Number(value) is var number && number != 0 && !double.IsNaN(number),
            _ => true
        };
    }

    static bool Finite(JsonObject owner, string key, out double number)
    {
        number = 0;
        if (!owner.TryGetPropertyValue(key, out var node) || node is not JsonValue value || value.GetValueKind() != JsonValueKind.Number) return false;
        number = Number(value);
        return double.IsFinite(number);
    }

    static double Number(JsonValue value) => double.Parse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture);
}

// Planwharf's own count of the steps each model started. It used to count for ever against a limit of
// 50 per model, so a model that had run 50 steps could never be chosen again, whatever its real quota
// (owner, 16 December 2026: every Codex model "unavailable or has insufficient remaining quota" at 28%
// left). The count is now per day (UTC); the real provider quota is checked separately.
public static class StepUsage
{
    public static string Day(string? now) =>
        DateTimeOffset.TryParse(now, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
            ? at.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "";

    public static void Add(JsonObject store, string modelId, double cost, string? now)
    {
        if (string.IsNullOrEmpty(modelId)) return;
        var usage = store["usage"] as JsonObject;
        if (usage is null) { usage = new JsonObject(); store["usage"] = usage; }
        var day = Day(now);
        var row = usage[modelId] as JsonObject;
        var used = row is not null && row["day"]?.GetValueKind() == JsonValueKind.String && row["day"]!.GetValue<string>() == day
            && double.TryParse(row["used"]?.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var before) ? before : 0;
        usage[modelId] = new JsonObject { ["used"] = used + cost, ["day"] = day };
    }

    /// <summary>The counts of today only; an older count, or one without a day, is gone.</summary>
    public static void KeepToday(JsonObject store, string? now)
    {
        if (store["usage"] is not JsonObject usage) return;
        var day = Day(now);
        foreach (var id in usage.Select(pair => pair.Key).ToList())
            if (usage[id] is not JsonObject row || row["day"]?.GetValueKind() != JsonValueKind.String || row["day"]!.GetValue<string>() != day)
                usage.Remove(id);
    }
}

