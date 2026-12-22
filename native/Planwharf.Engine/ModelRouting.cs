// Port of engine/model-routing.cjs.
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Planwharf.Engine;

public static class ModelRouting
{
    private static readonly Regex ControlCharsRegex = new(@"[\x00-\x1f\x7f]", RegexOptions.ECMAScript);

    private static readonly Dictionary<string, Regex> NativeModelRegexes = new(StringComparer.Ordinal)
    {
        ["claude"] = new Regex(@"^claude-[a-zA-Z0-9][a-zA-Z0-9._-]*$", RegexOptions.ECMAScript),
        ["codex"] = new Regex(@"^gpt-", RegexOptions.ECMAScript),
        ["grok"] = new Regex(@"^grok-", RegexOptions.ECMAScript),
        ["antigravity"] = new Regex(@"^(gemini-|claude-|gpt-oss-)", RegexOptions.ECMAScript)
    };

    public static string? ModelRouteError(JsonObject? model)
    {
        if (model == null) return "Model configuration is required";
        if (model["available"]?.GetValue<bool>() == false)
            return model["unavailableReason"]?.GetValue<string>() ?? "Model unavailable";

        var provider = model["adapter"]?.GetValue<string>() ?? model["provider"]?.GetValue<string>();
        if (string.IsNullOrEmpty(provider) || !NativeModelRegexes.TryGetValue(provider, out var nativeRegex))
        {
            return "Provider/model mismatch: unsupported provider adapter " + (provider ?? "null");
        }

        var cli = model["cli"]?.GetValue<string>();
        if (string.IsNullOrEmpty(cli) || cli != cli.Trim() || ControlCharsRegex.IsMatch(cli))
        {
            return "Provider/model mismatch: an exact nonempty CLI model ID is required for " + provider;
        }

        if (Encoding.UTF8.GetByteCount(cli) > 512)
        {
            return "CLI model ID exceeds the 512-byte configuration limit";
        }

        if (model.ContainsKey("modelRouting"))
        {
            var routing = model["modelRouting"]?.GetValue<string>();
            if (routing != "configured")
                return "Invalid modelRouting: expected \"configured\" or an omitted value";
        }

        var isConfigured = model["modelRouting"]?.GetValue<string>() == "configured" || LocalModels.Is(model);
        if (!isConfigured && !nativeRegex.IsMatch(cli))
        {
            return $"Provider/model mismatch: {provider}/{cli}. Set modelRouting to \"configured\" only when this exact CLI supports the model.";
        }

        return null;
    }

    public static string? ResolveCliModel(JsonObject? model)
    {
        return ModelRouteError(model) != null ? null : model?["cli"]?.GetValue<string>();
    }

    // The JavaScript model-routing.cjs asks saving-mode.cjs. Underscore runs become one hyphen
    // and any whitespace run becomes one space; a Team weight is only premium, default or light.
    public static string PersistedSavingMode(string? value) => SavingMode.Persisted(value);

    public static string ModelClass(JsonObject? model, int? tier = null) => SavingMode.ModelClass(model, tier);

    public static bool AllowsSavingMode(string mode, JsonObject? model, int? tier = null) =>
        SavingMode.Allows(mode, model, tier);

    public static string SavingModeLabel(string mode) => SavingMode.Label(mode);

    public static string? SavingModeError(JsonObject? model, string? mode, int? tier = null)
    {
        var saved = SavingMode.Persisted(mode);
        if (saved == "normal" || SavingMode.Allows(saved, model, tier))
            return null;

        // JavaScript uses ||, so an empty label falls through to the id.
        var name = SavingMode.CoercedName(model?["label"]) ?? SavingMode.CoercedName(model?["id"]) ?? "This model";
        return $"{name} is {SavingMode.ModelClass(model, tier)}, and {SavingMode.Label(saved)} does not allow it.";
    }
}
