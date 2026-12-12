using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Planwharf.Engine;

/// <summary>Classifies command evidence without treating worker completion as execution.</summary>
public static class CheckOutcomes
{
    public const string Passed = "passed";
    public const string Failed = "failed";
    public const string DidNotRun = "did not run";
    public const string TimedOut = "timed out";
    public const string Skipped = "skipped";
    public const string Unknown = "unknown";
    public const string Observed = "observed";
    public const string Reported = "reported";
    public const int SchemaVersion = 1;

    static readonly Regex NotRunSignal = new(
        @"\b(not[_ -]run|not[_ -]executed|did[_ -]not[_ -]run|command[_ -]not[_ -]found|enoent|launch[- ]fail(?:ure|ed)|spawn[- ](?:error|failed)|failed to (?:start|launch|spawn)|is not recognized as (?:an internal|the name|a name))\b|\bexit(?:ed)?(?:\s+with)?(?:[ _-]*(?:code|status))?\s*[""']?\s*[:=]?\s*127\b|:\s*not found\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex TimeoutSignal = new(@"\b(timed[ _-]out|timeout)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string CanonicalState(string? state) => state?.Trim().ToLowerInvariant() switch
    {
        "pass" or "passed" => Passed,
        "fail" or "failed" => Failed,
        "not_run" or "not run" or "did not run" or "not executed" => DidNotRun,
        "timeout" or "timed_out" or "timed out" => TimedOut,
        "skip" or "skipped" => Skipped,
        _ => Unknown
    };

    /// <summary>Only trims surrounding whitespace: quoting, case and internal spacing can be significant.</summary>
    public static string NormalizeCommand(string? command) => (command ?? "").Trim();

    public static string? NegativeControl(string? text)
    {
        if (NotRunSignal.IsMatch(text ?? "")) return DidNotRun;
        return TimeoutSignal.IsMatch(text ?? "") ? TimedOut : null;
    }

    /// <summary>
    /// Input is a command record, not a provider process record. Only exitCode is a command exit;
    /// providerExitCode is deliberately ignored. Callers must establish provenance before passing it.
    /// Raw inputs are retained separately from derived fields for deterministic recomputation.
    /// </summary>
    public static JsonObject Classify(JsonObject evidence)
    {
        var raw = evidence.ContainsKey("rawEvidence")
            ? evidence["rawEvidence"] as JsonObject ?? new JsonObject { ["unparsedEvidence"] = evidence["rawEvidence"]?.DeepClone() }
            : evidence;
        var exit = Integer(raw["exitCode"]);
        var observed = Text(raw["provenance"]) == Observed &&
            (exit.HasValue || Flag(raw, "timedOut") || Flag(raw, "launchFailed"));
        var signal = NegativeControl(string.Join("\n", new[] { "status", "state", "output", "evidence", "summary", "blockers" }
            .Select(key => raw[key]?.ToString() ?? "")));
        var claimed = CanonicalState(Text(raw["status"]) ?? Text(raw["state"]));
        var outcome = exit == 127 || Flag(raw, "launchFailed") || signal == DidNotRun ? DidNotRun
            : Flag(raw, "timedOut") || signal == TimedOut ? TimedOut
            : observed && exit.HasValue ? (exit == 0 ? Passed : Failed)
            : claimed;
        return new JsonObject
        {
            ["command"] = Text(raw["command"]) ?? "",
            ["normalizedCommand"] = NormalizeCommand(Text(raw["command"])),
            ["attemptId"] = Text(raw["attemptId"]),
            ["outcome"] = outcome,
            ["provenance"] = observed ? Observed : Reported,
            ["required"] = !IsFalse(raw["required"]),
            ["runtime"] = !IsFalse(raw["runtime"]),
            ["exitCode"] = exit,
            ["rawEvidence"] = CanonicalJson(raw)
        };
    }

    /// <summary>
    /// Consumes retained TechnicalEvidence entries without changing that API's legacy output.
    /// Entries without a command or output (for example file-write events) are not runtime checks.
    /// Context contains immutable references such as attemptId, resultId, evidencePath, logPath and exitPath.
    /// </summary>
    public static JsonArray ExtractCommands(JsonObject technicalEvidence, JsonObject? context = null)
    {
        var commands = new JsonArray();
        foreach (var entry in (technicalEvidence["entries"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (string.IsNullOrWhiteSpace(Text(entry["command"])) && string.IsNullOrWhiteSpace(Text(entry["output"]))) continue;
            var raw = (JsonObject)entry.DeepClone();
            // A stream event's tool/state flags cannot replace its missing command exit code.
            if (!Integer(raw["exitCode"]).HasValue) raw["provenance"] = Reported;
            foreach (var key in new[] { "attemptId", "resultId", "evidencePath", "logPath", "exitPath" })
                if (context?[key] is { } reference) raw[key] = reference.DeepClone();
            commands.Add((JsonNode)Classify(raw));
        }
        return commands;
    }

    /// <summary>
    /// Evidence must be in chronological attempt order. IDs are opaque and are never sorted.
    /// Every entry is retained; commands contains the effective result after resolving retries.
    /// Only a distinct identified attempt with an observed pass can clear an earlier adverse result.
    /// </summary>
    public static JsonObject Aggregate(IEnumerable<JsonObject> evidence)
    {
        var entries = evidence.Select(Classify).ToList();
        var supersededSynthetic = SupersededSyntheticAttempts(entries);
        var commands = new JsonArray();
        var groups = entries.Select((entry, index) => (Entry: entry, Index: index))
            .Where(item => !IsSupersededSynthetic(item.Entry, supersededSynthetic))
            .GroupBy(item => (Command: Text(item.Entry["normalizedCommand"]) ?? "",
                Anonymous: string.IsNullOrEmpty(Text(item.Entry["normalizedCommand"])) ? item.Index : -1));
        foreach (var group in groups)
        {
            JsonObject? effective = null;
            foreach (var attempt in group.GroupBy(item => Text(item.Entry["attemptId"]) ?? "", StringComparer.Ordinal))
            {
                var candidate = attempt.Select(item => item.Entry).OrderByDescending(EvidenceRank).First();
                var identifiedRetryPass = !string.IsNullOrWhiteSpace(attempt.Key) && effective != null &&
                    !string.IsNullOrWhiteSpace(Text(effective["attemptId"])) &&
                    Text(effective["attemptId"]) != attempt.Key && IsObservedPass(candidate);
                if (effective == null || identifiedRetryPass || EvidenceRank(candidate) > EvidenceRank(effective))
                    effective = candidate;
            }
            var command = (JsonObject)effective!.DeepClone();
            command["required"] = group.Any(item => Flag(item.Entry, "required"));
            command["runtime"] = group.Any(item => Flag(item.Entry, "runtime"));
            command["evidenceIndexes"] = new JsonArray(group.Select(item => (JsonNode?)JsonValue.Create(item.Index)).ToArray());
            commands.Add((JsonNode)command);
        }
        var runtime = commands.OfType<JsonObject>().Where(command => Flag(command, "runtime")).ToList();
        var required = runtime.Where(command => Flag(command, "required")).ToList();
        var observed = runtime.Where(command => Text(command["provenance"]) == Observed).ToList();
        var reported = entries.Where(entry => Flag(entry, "runtime") && Text(entry["provenance"]) == Reported).ToList();
        return new JsonObject
        {
            ["schemaVersion"] = SchemaVersion,
            ["outcome"] = Rollup(required),
            ["runtimeChecks"] = runtime.Count,
            ["requiredChecks"] = required.Count,
            ["testsObserved"] = observed.Count,
            ["testsReported"] = reported.Count,
            ["observed"] = Counts(observed),
            ["reported"] = Counts(reported),
            ["entries"] = new JsonArray(entries.Cast<JsonNode?>().ToArray()),
            ["commands"] = commands
        };
    }

    static bool IsObservedPass(JsonObject entry) => Text(entry["provenance"]) == Observed && Text(entry["outcome"]) == Passed;

    static bool IsSyntheticAttemptEntry(JsonObject entry)
    {
        var command = Text(entry["normalizedCommand"]);
        return command == "(worker process)" ||
            (command is not null && command.StartsWith("(worker report ", StringComparison.Ordinal));
    }

    static bool IsSupersededSynthetic(JsonObject entry, HashSet<(string SubTaskId, string AttemptId)> superseded)
    {
        if (!IsSyntheticAttemptEntry(entry)) return false;
        var subTaskId = Text((entry["rawEvidence"] as JsonObject)?["subTaskId"]);
        var attemptId = Text(entry["attemptId"]);
        return !string.IsNullOrWhiteSpace(subTaskId) && !string.IsNullOrWhiteSpace(attemptId) &&
            superseded.Contains((subTaskId, attemptId));
    }

    static HashSet<(string SubTaskId, string AttemptId)> SupersededSyntheticAttempts(List<JsonObject> entries)
    {
        var superseded = new HashSet<(string SubTaskId, string AttemptId)>();
        var bySubTask = new Dictionary<string, List<(string AttemptId, List<JsonObject> Entries)>>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            var subTaskId = Text((entry["rawEvidence"] as JsonObject)?["subTaskId"]);
            var attemptId = Text(entry["attemptId"]);
            if (string.IsNullOrWhiteSpace(subTaskId) || string.IsNullOrWhiteSpace(attemptId)) continue;
            if (!bySubTask.TryGetValue(subTaskId, out var attempts))
            {
                attempts = [];
                bySubTask[subTaskId] = attempts;
            }
            var existing = attempts.FirstOrDefault(item => string.Equals(item.AttemptId, attemptId, StringComparison.Ordinal));
            if (existing.Entries is null)
            {
                existing = (attemptId, []);
                attempts.Add(existing);
            }
            existing.Entries.Add(entry);
        }
        foreach (var (subTaskId, attempts) in bySubTask)
        {
            var lastCleanPassIndex = -1;
            for (var i = 0; i < attempts.Count; i++)
            {
                var attemptEntries = attempts[i].Entries;
                var hasObservedPass = attemptEntries.Any(IsObservedPass);
                var hasAdverse = attemptEntries.Any(entry =>
                    Text(entry["outcome"]) is DidNotRun or TimedOut or Failed);
                if (hasObservedPass && !hasAdverse) lastCleanPassIndex = i;
            }
            for (var i = 0; i < lastCleanPassIndex; i++)
                superseded.Add((subTaskId, attempts[i].AttemptId));
        }
        return superseded;
    }

    // Adverse evidence wins within an attempt, including a reported negative control.
    static int EvidenceRank(JsonObject entry) => Text(entry["outcome"]) switch
    {
        DidNotRun => 60,
        TimedOut => 50,
        Failed => 40,
        _ when IsObservedPass(entry) => 30,
        Unknown => 20,
        Skipped => 10,
        _ => 0
    };

    static string Rollup(List<JsonObject> required)
    {
        if (required.Count == 0) return Unknown;
        foreach (var state in new[] { DidNotRun, TimedOut, Failed })
            if (required.Any(entry => Text(entry["outcome"]) == state)) return state;
        if (required.All(IsObservedPass)) return Passed;
        if (required.All(entry => Text(entry["outcome"]) == Skipped)) return Skipped;
        return Unknown;
    }

    static JsonObject Counts(List<JsonObject> entries)
    {
        var counts = new JsonObject();
        foreach (var state in new[] { Passed, Failed, DidNotRun, TimedOut, Skipped, Unknown })
            counts[state] = entries.Count(entry => Text(entry["outcome"]) == state);
        return counts;
    }

    /// <summary>
    /// Derived outcomes and counts are discarded and rebuilt from retained raw evidence.
    /// Malformed entries remain unknown checks rather than disappearing from a passing rollup.
    /// Counts in observed describe effective runtime commands; reported counts retain all claims.
    /// </summary>
    public static JsonObject Recompute(JsonObject stored) => Aggregate(
        (stored["entries"] as JsonArray ?? []).Select(entry => entry as JsonObject ??
            new JsonObject { ["unparsedEvidence"] = entry?.DeepClone() }));

    public static string Serialize(JsonObject stored) => Recompute(stored).ToJsonString();

    public static JsonObject Deserialize(string json) => Recompute(
        JsonNode.Parse(json) as JsonObject ?? throw new System.Text.Json.JsonException("Check outcomes must be an object."));

    static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    // Read the JSON representation so in-memory long values and their persisted form agree.
    // Strings, fractional numbers and values outside the process exit-code range are not exits.
    static int? Integer(JsonNode? node) => node is JsonValue value && value.GetValueKind() == JsonValueKind.Number &&
        int.TryParse(value.ToJsonString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) ? number : null;
    static bool Flag(JsonObject obj, string key) => obj[key] is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;
    static bool IsFalse(JsonNode? node) => node is JsonValue value && value.TryGetValue<bool>(out var flag) && !flag;

    static JsonNode? CanonicalJson(JsonNode? node) => node switch
    {
        JsonObject obj => new JsonObject(obj.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new KeyValuePair<string, JsonNode?>(pair.Key, CanonicalJson(pair.Value)))),
        JsonArray array => new JsonArray(array.Select(CanonicalJson).ToArray()),
        _ => node?.DeepClone()
    };
}
