using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Planwharf.Engine;

// The quota and crew-change surface of the composition root. Model selection stays in
// OrchestratorTeamModels/ModelPolicy and durable step mutation stays in ExecutionBridge.
public sealed partial class Orchestrator
{
    int _quotaWatchRunning;
    readonly Dictionary<string, DateTimeOffset> _quotaSwitchedAt = new(StringComparer.Ordinal);
    public JsonObject AutoSwitch() => CoreAutoSwitch();

    public JsonObject LimitFor(JsonObject? model) => CoreLimitFor(model);

    public string LimitSource(JsonObject model) => CoreLimitSource(model);

    public string LimitText(JsonObject model) => CoreLimitText(model);

    public bool IsLow(JsonObject model) => CoreIsLowQuota(model);

    public JsonObject SetAutoSwitch(JsonObject? input = null)
    {
        input ??= new JsonObject();
        var current = AutoSwitch();
        var next = new JsonObject
        {
            ["enabled"] = current["enabled"]!.DeepClone(),
            ["fiveHourPercent"] = current["fiveHourPercent"]!.DeepClone(),
            ["weeklyPercent"] = current["weeklyPercent"]!.DeepClone()
        };
        if (input["enabled"]?.GetValueKind() is JsonValueKind.True or JsonValueKind.False)
            next["enabled"] = input["enabled"]!.DeepClone();

        foreach (var (key, targets) in new[]
        {
            ("thresholdPercent", new[] { "fiveHourPercent", "weeklyPercent" }),
            ("fiveHourPercent", new[] { "fiveHourPercent" }),
            ("weeklyPercent", new[] { "weeklyPercent" })
        })
        {
            if (!input.ContainsKey(key)) continue;
            if (!QuotaPercent(input[key], out var value)) return QuotaError("The threshold must be between 0 and 90.");
            foreach (var target in targets) next[target] = value;
        }
        Store["autoSwitch"] = next;
        Persist();
        return new JsonObject { ["ok"] = true, ["autoSwitch"] = AutoSwitch() };
    }

    public JsonObject SetQuotaLimit(string id, JsonObject? input = null)
    {
        input ??= new JsonObject();
        var pool = Text(input["pool"]);
        var models = Roster().OfType<JsonObject>().ToList();
        var known = string.IsNullOrEmpty(pool)
            ? models.Any(model => Text(model["id"]) == id)
            : models.Any(model => (Text(model["quotaPoolId"]) is { Length: > 0 } quota ? quota : Text(model["plan"])) == pool);
        if (!known) return QuotaError(string.IsNullOrEmpty(pool) ? "Unknown model." : "Unknown company.");

        var key = string.IsNullOrEmpty(pool) ? "quotaLimits" : "poolLimits";
        var name = string.IsNullOrEmpty(pool) ? id : pool;
        if (Store[key] is not JsonObject limits) { limits = new JsonObject(); Store[key] = limits; }
        if (input["reset"]?.GetValueKind() == JsonValueKind.True) limits.Remove(name);
        else if (input["none"]?.GetValueKind() == JsonValueKind.True) limits[name] = new JsonObject { ["none"] = true };
        else
        {
            var own = new JsonObject();
            foreach (var field in new[] { "fiveHourPercent", "weeklyPercent" })
            {
                if (!input.ContainsKey(field)) continue;
                if (!QuotaPercent(input[field], out var value)) return QuotaError("The threshold must be between 0 and 90.");
                own[field] = value;
            }
            if (own.Count == 0) return QuotaError("Give a threshold, no limit, or reset.");
            limits[name] = own;
        }
        Persist();
        return new JsonObject { ["ok"] = true };
    }

    static bool QuotaPercent(JsonNode? node, out int value)
    {
        value = 0;
        if (node?.GetValueKind() != JsonValueKind.Number
            || !double.TryParse(node.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            || !double.IsFinite(number) || number < 0 || number > 90) return false;
        value = (int)Math.Round(number, MidpointRounding.AwayFromZero);
        return true;
    }

    static JsonObject QuotaError(string reason) => new() { ["ok"] = false, ["reason"] = reason };

    // quotaWatchTick: each project receives its own team context. The bridge owns stopping a
    // running worker and records the interrupted attempt before the next Tick launches it again.
    public async Task QuotaWatchTickAsync(CancellationToken cancellationToken = default)
    {
        if (!AutoSwitch()["enabled"]!.GetValue<bool>() || IsShuttingDown || Interlocked.Exchange(ref _quotaWatchRunning, 1) != 0) return;
        try
        {
            await RefreshPlansAsync(false, cancellationToken).ConfigureAwait(false);
            foreach (var mega in _state.WithStore(() => Bridge.Data.MegaTasks.OfType<JsonObject>().Where(QuotaBusyMega).ToArray(), "the quota check"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var projectId = Text(mega["projectId"]);
                if (string.IsNullOrEmpty(projectId)) continue;
                await WithProjectGateAsync(projectId, async () =>
                {
                    await WithTeamAsync(projectId, async () =>
                    {
                        await QuotaWatchProjectAsync(projectId, mega).ConfigureAwait(false);
                        return true;
                    }).ConfigureAwait(false);
                }, cancellationToken).ConfigureAwait(false);
            }
            Persist();
        }
        finally { Volatile.Write(ref _quotaWatchRunning, 0); }
    }

    public Task<JsonObject> ChangeCrewAsync(string projectId, JsonObject assignments, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentNullException.ThrowIfNull(assignments);
        return WithProjectGateAsync(projectId, () => WithTeamAsync(projectId, () =>
            OrchestratorTeamModels.ChangeCrew(RosterContext(projectId) with { Tick = () => QuotaTickJsonAsync(projectId, cancellationToken) }, projectId, assignments)), cancellationToken);
    }

    public Task<JsonObject> ReassignCrewAsync(JsonObject action, JsonObject row, string by = "lead", CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(row);
        var projectId = Text(action["projectId"]);
        return WithProjectGateAsync(projectId, () => WithTeamAsync(projectId, () =>
            OrchestratorTeamModels.ReassignCrew(RosterContext(projectId) with { Tick = () => QuotaTickJsonAsync(projectId, cancellationToken) }, action, row, by)), cancellationToken);
    }

    static bool QuotaBusyMega(JsonObject mega)
        => string.Equals(Text(mega["status"]), "RUNNING", StringComparison.OrdinalIgnoreCase);

    async Task QuotaWatchProjectAsync(string projectId, JsonObject mega)
    {
        // The steps are read and changed in one turn: the regular check must not add to them meanwhile.
        var (stop, changed) = _state.WithStore(() => QuotaWatchSteps(projectId, mega), "the quota check");
        if (stop) await QuotaStopAsync(projectId, mega).ConfigureAwait(false);
        // Re-enter the bridge rather than spawning directly: it checks dependencies, records the
        // new attempt and starts the replacement worker with the durable model assignment.
        else if (changed) await QuotaRestartAsync(projectId, mega).ConfigureAwait(false);
    }

    (bool Stop, bool Changed) QuotaWatchSteps(string projectId, JsonObject mega)
    {
        var roster = Roster(projectId);
        var subs = Bridge.Data.SubTasks.OfType<JsonObject>().Where(sub => JsonNode.DeepEquals(sub["megaTaskId"], mega["id"])).ToArray();
        var running = QuotaSteps(subs, "RUNNING", roster);
        var waiting = QuotaSteps(subs, "PENDING", roster);
        var switches = ModelPolicy.QuotaSwitches(running, roster, PlansLive, CoreLimitForNode, true, QuotaEligible);
        var waitingSwitches = ModelPolicy.QuotaSwitches(waiting, roster, PlansLive, CoreLimitForNode, true,
            (candidate, step) => QuotaEligible(candidate, step) && (ModelRoles.AssignmentRole(QuotaSub(step)) != "verifier" || ModelRoles.PermitsAssignment(candidate, QuotaSub(step))));
        var switched = switches.OfType<JsonObject>().Select(change => Text(change["subTaskId"])).ToHashSet(StringComparer.Ordinal);

        var stuck = new List<string>();
        foreach (var step in running.OfType<JsonObject>())
        {
            if (switched.Contains(Text(step["subTaskId"]))) continue;
            var current = roster.OfType<JsonObject>().FirstOrDefault(model => Text(model["id"]) == Text(step["modelId"]));
            if (current is null || !IsLow(current)) continue;
            var alternatives = roster.OfType<JsonObject>().Where(model => Text(model["id"]) != Text(current["id"]) && Truthy(model["enabled"])
                && model["available"]?.GetValueKind() != JsonValueKind.False).Select(model =>
                    !QuotaEligible(model, step) ? $"{Text(model["label"] ?? model["id"])}: no {QuotaRole(QuotaSub(step))} role in this project"
                    : IsLow(model) ? $"{Text(model["label"] ?? model["id"])}: under its limit" : "").Where(reason => reason.Length > 0).Take(8);
            var detail = alternatives.Any() ? " (" + string.Join("; ", alternatives) + ")" : "";
            stuck.Add($"{Text(current["label"] ?? current["id"])} is under its quota limit on {QuotaRole(QuotaSub(step))} and no other model can take the step{detail}");
        }
        if (stuck.Count > 0)
        {
            var text = "Stopped: " + string.Join(". ", stuck) + ". Resume when quota is back, or give the role to a model above its limit in Team.";
            Bridge.Event(projectId, "QUOTA_STOPPED", text, new JsonObject { ["megaTaskId"] = mega["id"]?.DeepClone() });
            Note(projectId, text);
            return (true, false);
        }

        var changed = false;
        foreach (var change in switches.OfType<JsonObject>()) changed |= QuotaApplyChange(projectId, mega, roster, change, false);
        foreach (var change in waitingSwitches.OfType<JsonObject>()) changed |= QuotaApplyChange(projectId, mega, roster, change, true);

        // Losing a role has the same result as an automatic quota replacement, but it can happen
        // when quota is healthy. Use the same selection/ranking as the JavaScript bestAboveQuota.
        foreach (var step in running.OfType<JsonObject>())
        {
            var subId = Text(step["subTaskId"]);
            if (switched.Contains(subId)) continue;
            var current = roster.OfType<JsonObject>().FirstOrDefault(model => Text(model["id"]) == Text(step["modelId"]));
            if (current is not null && ModelRoles.PermitsAssignment(current, QuotaSub(step))) continue;
            var best = QuotaBestAbove(step, roster);
            if (best is null) continue;
            var role = QuotaRole(QuotaSub(step));
            changed |= QuotaApplyChange(projectId, mega, roster, new JsonObject { ["subTaskId"] = subId, ["fromModelId"] = step["modelId"]?.DeepClone(), ["toModelId"] = best["id"]?.DeepClone() }, false,
                $"{Text(current?["label"] ?? current?["id"] ?? step["modelId"])} no longer has the {role} role in this project's team.");
        }
        return (false, changed);
    }

    JsonArray QuotaSteps(IEnumerable<JsonObject> subs, string status, JsonArray roster)
    {
        var now = QuotaNow();
        var rows = new JsonArray();
        foreach (var sub in subs.Where(sub => Text(sub["status"]) == status && Text(sub["type"]) != "RESEARCH" && sub["goldModel"] is null))
        {
            var id = Text(sub["id"]);
            if (_quotaSwitchedAt.TryGetValue(id, out var changed) && now - changed <= TimeSpan.FromMinutes(10)) continue;
            var avoid = new JsonArray();
            foreach (var other in subs.Where(other => !JsonNode.DeepEquals(other["id"], sub["id"])))
            {
                var model = roster.OfType<JsonObject>().FirstOrDefault(item => Text(item["id"]) == Text(other["assignedModelId"]));
                var provider = Text(model?["providerId"] ?? model?["provider"] ?? other["provider"]);
                if (!string.IsNullOrEmpty(provider)) avoid.Add((JsonNode?)JsonValue.Create(provider));
            }
            rows.Add((JsonNode)new JsonObject { ["subTaskId"] = sub["id"]?.DeepClone(), ["modelId"] = sub["assignedModelId"]?.DeepClone(), ["sub"] = sub.DeepClone(), ["avoidProviders"] = avoid });
        }
        return rows;
    }

    bool QuotaEligible(JsonObject candidate, JsonObject step)
    {
        var sub = QuotaSub(step);
        var mode = StepSavingMode(ProjectOfSub(sub), sub, false);
        var job = mode == "normal" ? sub : (JsonObject)sub.DeepClone();
        if (mode != "normal") job["savingMode"] = mode;
        return OrchestratorTeamModels.AllowedBySavingMode(mode, candidate)
            && ModelRoles.PermitsAssignment(candidate, job)
            && (Text(sub["type"]) == "AUDIT" || candidate["capabilities"]?["canCode"]?.GetValueKind() != JsonValueKind.False)
            && !Truthy(ModelPolicy.UsagePolicy(candidate, PlansLive)["blocked"]);
    }

    JsonObject? QuotaBestAbove(JsonObject step, JsonArray models)
    {
        return models.OfType<JsonObject>()
            .Where(model => Text(model["id"]) != Text(step["modelId"])
                && Truthy(model["enabled"])
                && model["available"]?.GetValueKind() != JsonValueKind.False
                && model["providerEnabled"]?.GetValueKind() != JsonValueKind.False
                && QuotaEligible(model, step))
            .Select(model => new { Model = model, Left = ModelPolicy.QuotaLeft(model, PlansLive), Shared = (step["avoidProviders"] as JsonArray ?? []).Any(provider => JsonNode.DeepEquals(provider, model["providerId"] ?? model["provider"])) })
            .Where(item => !ModelPolicy.LowQuota(item.Model, PlansLive, CoreLimitForNode))
            .OrderBy(item => item.Shared).ThenBy(item => item.Left is null).ThenByDescending(item => item.Left ?? 0)
            .Select(item => item.Model).FirstOrDefault();
    }

    bool QuotaApplyChange(string projectId, JsonObject mega, JsonArray roster, JsonObject change, bool beforeStart, string? explicitWhy = null)
    {
        var subId = Text(change["subTaskId"]);
        var fromId = Text(change["fromModelId"]);
        var toId = Text(change["toModelId"]);
        if (string.IsNullOrEmpty(subId) || string.IsNullOrEmpty(toId)) return false;
        var from = roster.OfType<JsonObject>().FirstOrDefault(model => Text(model["id"]) == fromId);
        var to = roster.OfType<JsonObject>().FirstOrDefault(model => Text(model["id"]) == toId);
        var left = change["leftPercent"]?.GetValueKind() == JsonValueKind.Number ? change["leftPercent"]!.ToJsonString() : "0";
        var why = explicitWhy ?? $"Quota of {Text(from?["label"] ?? from?["id"] ?? change["fromModelId"])} is at {left}% (switch at {LimitText(from ?? new JsonObject())})" + (beforeStart ? ", before this step starts." : ".");
        try
        {
            Bridge.ReassignRemaining(projectId, Text(mega["id"]), new JsonObject { [subId] = toId }, why, "auto");
            _quotaSwitchedAt[subId] = QuotaNow();
            Note(projectId, $"Switched {Text(from?["label"] ?? from?["id"] ?? change["fromModelId"])} to {Text(to?["label"] ?? to?["id"] ?? change["toModelId"])}: {why}");
            return true;
        }
        catch (Exception error) { Note(projectId, "Automatic model switch failed: " + error.Message); return false; }
    }

    static JsonObject QuotaSub(JsonObject step) => step["sub"] as JsonObject ?? step;
    static string QuotaRole(JsonObject sub) => ModelRoles.AssignmentRole(sub) switch { "verifier" => "Verify", "reviewer" => "Review", _ => "Build" };
    DateTimeOffset QuotaNow() => DateTimeOffset.TryParse(Now(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var now) ? now : DateTimeOffset.UtcNow;
    async Task<JsonObject> QuotaTickJsonAsync(string projectId, CancellationToken cancellationToken)
    {
        var mega = Bridge.Data.MegaTasks.OfType<JsonObject>().FirstOrDefault(candidate => Text(candidate["projectId"]) == projectId && QuotaBusyMega(candidate));
        if (mega is null) await TickAsync(projectId, cancellationToken).ConfigureAwait(false);
        else await QuotaRestartAsync(projectId, mega, cancellationToken).ConfigureAwait(false);
        return new JsonObject { ["ok"] = true };
    }

    async Task QuotaRestartAsync(string projectId, JsonObject mega, CancellationToken cancellationToken = default)
    {
        var (itemJson, job) = await QuotaItemAndJobAsync(projectId, mega, cancellationToken).ConfigureAwait(false);
        if (itemJson is null || job is null) return;
        Bridge.Advance(itemJson, job, []);
    }

    async Task QuotaStopAsync(string projectId, JsonObject mega)
    {
        var (item, job) = await QuotaItemAndJobAsync(projectId, mega, default).ConfigureAwait(false);
        if (item is not null && job is not null) Bridge.Stop(item, job, Text(mega["id"]), false, "quota");
    }

    async Task<(JsonObject? Item, JsonObject? Job)> QuotaItemAndJobAsync(string projectId, JsonObject mega, CancellationToken cancellationToken)
    {
        var plan = await Options.ReadPlan!(cancellationToken).ConfigureAwait(false);
        var project = (plan.Projects ?? []).FirstOrDefault(item => item.Id == projectId);
        if (project is null) return (null, null);
        var taskId = Text(mega["taskId"]);
        var task = (project.Tasks ?? []).FirstOrDefault(candidate => candidate.Id == taskId);
        var job = task is null ? new JsonObject { ["id"] = taskId, ["title"] = mega["title"]?.DeepClone(), ["detail"] = mega["goal"]?.DeepClone(), ["revision_id"] = mega["planRevisionId"]?.DeepClone() } : CoreTaskJson(task);
        return (CoreItemJson(project), job);
    }
}
