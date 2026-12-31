using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Planwharf.Engine;

// Which companies and models worked most, in all projects since the first saved call, and how often each model was
// replaced by another (owner, 31 December 2026). Counted only from what Planwharf saved, never guessed.
public static class ModelRanking
{
    static readonly Regex LeadSwitch = new(@"^Planwharf switched the lead: (?<from>.+?) → (?<to>.+?)\. Why: ", RegexOptions.CultureInvariant | RegexOptions.Singleline);

    sealed class Row(string company, string model)
    {
        public readonly string Company = company, Model = model;
        public int Calls, Lead, Crew, Replaced;
        public double Ms;
        public JsonObject Json() => new() { ["company"] = Company, ["model"] = Model, ["calls"] = Calls, ["lead"] = Lead, ["crew"] = Crew, ["durationMs"] = Ms, ["replaced"] = Replaced };
    }

    static string S(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";
    static double Ms(JsonNode? node) => node is JsonValue value && value.TryGetValue<double>(out var number) && double.IsFinite(number) && number > 0 ? number : 0;
    static DateTimeOffset? At(JsonNode? node) => DateTimeOffset.TryParse(S(node), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;

    // A second account is the same company, and so are the two programs that served the models of this computer.
    static string Company(string provider)
    {
        var id = provider.Split('@')[0];
        return LocalModels.IsProvider(id) ? LocalModels.ProviderId : id;
    }

    static string Name(string cli) => cli.StartsWith(Ollama.OwnName, StringComparison.Ordinal) ? cli[Ollama.OwnName.Length..] : cli;

    /// <param name="calls">The saved calls, oldest first.</param>
    /// <param name="catalog">The models known now: they name one that was replaced before it ever worked.</param>
    public static JsonObject Build(IEnumerable<JsonObject> calls, JsonArray? timeline, IEnumerable<JsonObject> catalog)
    {
        var rows = new Dictionary<(string, string), Row>();
        var byId = new Dictionary<string, (string Company, string Model)>(StringComparer.Ordinal);
        var byLabel = new Dictionary<string, (string Company, string Model)>(StringComparer.Ordinal);
        Row RowOf((string Company, string Model) key) => rows.TryGetValue(key, out var row) ? row : rows[key] = new Row(key.Company, key.Model);

        foreach (var model in catalog)
        {
            var provider = S(model["providerId"]) is { Length: > 0 } id ? id : S(model["provider"]);
            var key = (Company(provider), Name(S(model["cli"]) is { Length: > 0 } cli ? cli : S(model["id"])));
            byId.TryAdd(S(model["id"]), key);
            byLabel.TryAdd(S(model["label"]), key);
        }

        // The model of each step's calls, in order: a step that goes on with another model was taken from the first.
        var steps = new Dictionary<string, List<(DateTimeOffset? At, string Id)>>(StringComparer.Ordinal);
        DateTimeOffset? since = null;
        foreach (var call in calls)
        {
            var role = S(call["role"]);
            var cli = S(call["model"]);
            var id = S(call["modelId"]) is { Length: > 0 } own ? own : cli;
            if (id.Length == 0 || role is not ("orchestrator" or "worker" or "supervisor")) continue;
            var key = (Company(S(call["provider"])), Name(cli.Length > 0 ? cli : id));
            byId[id] = key;
            var row = RowOf(key);
            row.Calls++;
            if (role == "worker") row.Crew++; else row.Lead++;
            row.Ms += Ms(call["durationMs"]);
            var at = At(call["startTime"]);
            if (at is { } started && (since is null || started < since)) since = started;
            if (role != "worker" || S(call["subTaskId"]) is not { Length: > 0 } step) continue;
            if (!steps.TryGetValue(step, out var models)) steps[step] = models = [];
            if (models.Count > 0 && models[^1].Id != id) RowOf(byId[models[^1].Id]).Replaced++;
            models.Add((at, id));
        }

        // Replaced before it began the step, for example out of quota: only the timeline knows.
        string? lastSwitch = null;
        DateTimeOffset? lastSwitchAt = null;
        foreach (var entry in (timeline ?? []).OfType<JsonObject>())
        {
            var at = At(entry["createdAt"]);
            if (S(entry["type"]) == "MODEL_USAGE_FALLBACK" && S(entry["reference"]?["fromModelId"]) is { Length: > 0 } from)
            {
                var before = steps.TryGetValue(S(entry["reference"]!["subTaskId"]), out var models) ? models.LastOrDefault(call => call.At <= at).Id : null;
                if (before != from) RowOf(byId.TryGetValue(from, out var known) ? known : ("", from)).Replaced++;
            }
            else if (S(entry["type"]) == "NOTE" && LeadSwitch.Match(S(entry["summary"])) is { Success: true } lead)
            {
                // One change is noted in every project that shares the team.
                var again = lastSwitch == S(entry["summary"]) && at - lastSwitchAt < TimeSpan.FromSeconds(5);
                (lastSwitch, lastSwitchAt) = (S(entry["summary"]), at);
                var label = lead.Groups["from"].Value;
                if (!again) RowOf(byLabel.TryGetValue(label, out var known) ? known : byId.TryGetValue(label, out known) ? known : ("", label)).Replaced++;
            }
        }

        static IEnumerable<Row> Ranked(IEnumerable<Row> all) => all.OrderByDescending(row => row.Calls).ThenByDescending(row => row.Ms).ThenBy(row => row.Model, StringComparer.Ordinal);
        var companies = rows.Values.GroupBy(row => row.Company).Select(group => new Row(group.Key, "")
        {
            Calls = group.Sum(row => row.Calls), Lead = group.Sum(row => row.Lead), Crew = group.Sum(row => row.Crew), Replaced = group.Sum(row => row.Replaced), Ms = group.Sum(row => row.Ms)
        });
        return new JsonObject
        {
            ["since"] = since?.ToString("O", CultureInfo.InvariantCulture),
            ["calls"] = rows.Values.Sum(row => row.Calls),
            ["durationMs"] = rows.Values.Sum(row => row.Ms),
            ["replaced"] = rows.Values.Sum(row => row.Replaced),
            ["companies"] = new JsonArray(Ranked(companies).Select(row => (JsonNode)row.Json()).ToArray()),
            ["models"] = new JsonArray(Ranked(rows.Values).Select(row => (JsonNode)row.Json()).ToArray())
        };
    }
}
