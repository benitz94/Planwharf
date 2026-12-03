using System.Globalization;
using System.Text.Json.Nodes;

namespace Planwharf.Engine;

// The composition-root command surface for teams, models and account policy. Selection and role
// semantics stay in OrchestratorTeamModels; this partial owns authority, durable notes and persistence.
public sealed partial class Orchestrator
{
    static JsonObject TeamOk() => new() { ["ok"] = true };
    static JsonObject TeamError(string reason) => new() { ["ok"] = false, ["reason"] = reason };
    static string TeamText(JsonNode? node) => Text(node);
    static bool TeamBool(JsonNode? node) => node?.GetValueKind() == System.Text.Json.JsonValueKind.True;

    bool TeamHasModel(string? id)
        => !string.IsNullOrWhiteSpace(id) && SnapshotModelCatalog().OfType<JsonObject>().Any(item => TeamText(item["id"]) == id);

    bool TeamHasProvider(string? id)
        => !string.IsNullOrWhiteSpace(id) && SnapshotProviderDefinitions().OfType<JsonObject>().Any(item => TeamText(item["id"]) == id);

    TeamRosterContext TeamContext(string? projectId = null)
        => RosterContext(projectId) with { Persist = null };

    static JsonObject TeamMerge(JsonObject? original, JsonObject changes)
    {
        var merged = original is null ? new JsonObject() : (JsonObject)original.DeepClone();
        foreach (var pair in changes) merged[pair.Key] = pair.Value?.DeepClone();
        return merged;
    }

    public Task<JsonObject> SetLeadAllowedAsync(string id, bool allowed, string? projectId = null)
    {
        if (string.IsNullOrWhiteSpace(id)) return Task.FromResult(TeamError("invalid data"));
        if (!TeamHasModel(id)) return Task.FromResult(TeamError("model not present"));
        if (!string.IsNullOrWhiteSpace(projectId)) EnsureTeam(projectId);
        var context = TeamContext(projectId);
        var result = OrchestratorTeamModels.SetLeadAllowed(context, id, allowed, projectId);
        if (result["ok"]?.GetValue<bool>() == true) Persist();
        return Task.FromResult(result["ok"]?.GetValue<bool>() == true ? TeamOk() : result);
    }

    public JsonObject SetLeadAllowed(string id, bool allowed, string? projectId = null)
        => SetLeadAllowedAsync(id, allowed, projectId).GetAwaiter().GetResult();

    public Task<JsonObject> SetOrchestratorAsync(string? id, string? projectId = null)
    {
        if (!string.IsNullOrWhiteSpace(projectId)) EnsureTeam(projectId);
        if (!string.IsNullOrWhiteSpace(id) && !TeamHasModel(id)) return Task.FromResult(TeamError("model not present"));
        var result = OrchestratorTeamModels.SetOrchestrator(TeamContext(projectId), id, projectId);
        if (result["ok"]?.GetValue<bool>() == true) Persist();
        return Task.FromResult(result);
    }

    public JsonObject SetOrchestrator(string? id, string? projectId = null)
        => SetOrchestratorAsync(id, projectId).GetAwaiter().GetResult();

    public Task<JsonObject> SetModelEnabledAsync(string id, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(id)) return Task.FromResult(TeamError("invalid data"));
        if (!TeamHasModel(id)) return Task.FromResult(TeamError("model not present"));
        var model = RosterRows().FirstOrDefault(item => TeamText(item["id"]) == id);
        if (enabled && model is not null && model["available"]?.GetValueKind() == System.Text.Json.JsonValueKind.False
            && model["providerCatalog"]?.GetValueKind() != System.Text.Json.JsonValueKind.True)
            return Task.FromResult(TeamError(TeamText(model["unavailableReason"]) is { Length: > 0 } reason ? reason : "model unavailable"));

        var enabledStore = TeamObject(Store, "enabled");
        var rolesStore = TeamObject(Store, "modelRoles");
        enabledStore[id] = enabled;
        var resolved = model is null ? new Dictionary<string, bool>(StringComparer.Ordinal) : ModelRoles.RoleEligibility(model);
        var roles = new JsonObject();
        foreach (var role in ModelRoles.RoleIds)
            roles[role] = enabled && resolved.GetValueOrDefault(role);
        rolesStore[id] = roles;
        if (model is not null && TeamText(model["accountScope"]) is { Length: > 0 } scope)
            TeamObject(TeamObject(Store, "accountModelRoles"), scope)[id] = roles.DeepClone();
        Persist();
        return Task.FromResult(TeamOk());
    }

    public JsonObject SetModelEnabled(string id, bool enabled)
        => SetModelEnabledAsync(id, enabled).GetAwaiter().GetResult();

    public Task<JsonObject> SetGoldModelAsync(string? id)
    {
        var model = id is null ? null : RosterRows().FirstOrDefault(item => TeamText(item["id"]) == id);
        if (id is not null && (model is null || !ModelRoles.RoleEligibility(model)["worker"]))
            return Task.FromResult(TeamError("Choose a configured model compatible with the Worker role."));
        Store["goldModelId"] = id;
        Persist();
        return Task.FromResult(TeamOk());
    }

    public JsonObject SetGoldModel(string? id) => SetGoldModelAsync(id).GetAwaiter().GetResult();

    public Task<JsonObject> SetRoleForAllAsync(string role, bool enabled, string? projectId = null)
    {
        if (!ModelRoles.RoleIds.Contains(role, StringComparer.Ordinal))
            return Task.FromResult(TeamError("Invalid bulk role settings."));
        if (!string.IsNullOrWhiteSpace(projectId)) EnsureTeam(projectId);
        var context = TeamContext(projectId);
        var result = OrchestratorTeamModels.SetRoleForAll(context, role, enabled, projectId);
        if (result["ok"]?.GetValue<bool>() == true) Persist();
        return Task.FromResult(result);
    }

    public JsonObject SetRoleForAll(string role, bool enabled, string? projectId = null)
        => SetRoleForAllAsync(role, enabled, projectId).GetAwaiter().GetResult();

    public Task<JsonObject> SetRolesForManyAsync(JsonArray updates, string? projectId = null)
    {
        if (!string.IsNullOrWhiteSpace(projectId)) EnsureTeam(projectId);
        var result = OrchestratorTeamModels.SetRolesForMany(TeamContext(projectId), updates, projectId);
        if (result["ok"]?.GetValue<bool>() == true) Persist();
        return Task.FromResult(result);
    }

    public JsonObject SetRolesForMany(JsonArray updates, string? projectId = null)
        => SetRolesForManyAsync(updates, projectId).GetAwaiter().GetResult();

    public Task<JsonObject> SetModelRolesAsync(string id, JsonObject roles, string? projectId = null)
    {
        if (string.IsNullOrWhiteSpace(id) || !TeamHasModel(id)) return Task.FromResult(TeamError("Model not present."));
        if (!string.IsNullOrWhiteSpace(projectId)) EnsureTeam(projectId);
        var result = OrchestratorTeamModels.SetModelRoles(TeamContext(projectId), id, roles, projectId);
        if (result["ok"]?.GetValue<bool>() == true)
        {
            Note(projectId ?? "", $"Model roles changed for {id}.");
            Persist();
        }
        return Task.FromResult(result);
    }

    public JsonObject SetModelRoles(string id, JsonObject roles, string? projectId = null)
        => SetModelRolesAsync(id, roles, projectId).GetAwaiter().GetResult();

    public Task<JsonObject> SetProviderPolicyAsync(string id, JsonObject input)
    {
        var provider = SnapshotProviderDefinitions().OfType<JsonObject>().FirstOrDefault(item => TeamText(item["id"]) == id);
        if (provider is null) return Task.FromResult(TeamError("Provider not present."));
        try
        {
            var saved = TeamObject(Store, "providerPolicies");
            var current = saved[id] as JsonObject ?? ProviderPolicy.GetPolicyAndSource(provider, SnapshotModelCatalog(), Store).Policy;
            var policy = ProviderPolicy.ValidateProviderPolicy(TeamMerge(current, input));
            var fallback = TeamText(policy["fallbackProviderId"]);
            if (!string.IsNullOrEmpty(fallback) && fallback != "@automatic" &&
                (fallback == id || !TeamHasProvider(fallback)))
                return Task.FromResult(TeamError("Fallback must refer to another configured provider."));
            saved[id] = policy;
            Persist();
            return Task.FromResult(TeamOk());
        }
        catch (Exception error) { return Task.FromResult(TeamError(error.Message)); }
    }

    public JsonObject SetProviderPolicy(string id, JsonObject input)
        => SetProviderPolicyAsync(id, input).GetAwaiter().GetResult();

    public Task<JsonObject> SetModelPolicyAsync(string id, JsonObject input)
    {
        var model = RosterRows().FirstOrDefault(item => TeamText(item["id"]) == id);
        if (model is null) return Task.FromResult(TeamError("Model not present."));
        try
        {
            var policy = ModelPolicy.ValidatePolicy(TeamMerge(model["policy"] as JsonObject, input));
            var fallback = TeamText(policy["fallbackModelId"]);
            if (!string.IsNullOrEmpty(fallback) && (fallback == id || !TeamHasModel(fallback)))
                return Task.FromResult(TeamError("Fallback must refer to another configured model."));
            TeamObject(Store, "modelPolicies")[id] = policy;
            Persist();
            return Task.FromResult(TeamOk());
        }
        catch (Exception error) { return Task.FromResult(TeamError(error.Message)); }
    }

    public JsonObject SetModelPolicy(string id, JsonObject input)
        => SetModelPolicyAsync(id, input).GetAwaiter().GetResult();

    public Task<JsonObject> SetCatalogSettingsAsync(JsonObject input)
    {
        var providerId = TeamText(input["providerId"]);
        var provider = SnapshotProviderDefinitions().OfType<JsonObject>().FirstOrDefault(item => TeamText(item["id"]) == providerId);
        if (provider is null) return Task.FromResult(TeamError("Provider not present."));
        var providerEnabled = TeamObject(Store, "providerEnabled");
        var visibility = TeamObject(Store, "catalogVisibility");
        if (input["enabled"]?.GetValueKind() is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False)
            providerEnabled[providerId] = TeamBool(input["enabled"]);
        if (input["showAll"]?.GetValueKind() is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False)
            visibility[providerId] = TeamBool(input["showAll"]);
        if (input["allModelsEnabled"]?.GetValueKind() is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False)
        {
            var allModelsEnabled = TeamBool(input["allModelsEnabled"]);
            var enabledStore = TeamObject(Store, "enabled");
            var rolesStore = TeamObject(Store, "modelRoles");
            foreach (var model in RosterRows().Where(item => (TeamText(item["providerId"]) is { Length: > 0 } pid ? pid : TeamText(item["provider"])) == providerId))
            {
                var eligible = ModelRoles.RoleEligibility(model);
                var modelId = TeamText(model["id"]);
                enabledStore[modelId] = allModelsEnabled;
                var roles = new JsonObject();
                foreach (var role in ModelRoles.RoleIds)
                    roles[role] = allModelsEnabled && eligible[role] && (role != "supervisor" || ModelRoles.WithModelRoles(model)["roles"]?[role]?.GetValueKind() == System.Text.Json.JsonValueKind.True);
                rolesStore[modelId] = roles;
                if (TeamText(model["accountScope"]) is { Length: > 0 } scope)
                    TeamObject(TeamObject(Store, "accountModelRoles"), scope)[modelId] = roles.DeepClone();
            }
        }
        Persist();
        return Task.FromResult(TeamOk());
    }

    public JsonObject SetCatalogSettings(JsonObject input)
        => SetCatalogSettingsAsync(input).GetAwaiter().GetResult();

    /// <summary>Appends a runtime-attached or saved-connection provider and its models to the live catalog.</summary>
    public void AddCatalogProvider(JsonObject provider, IEnumerable<JsonObject> models)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(models);
        lock (_catalogGate)
        {
            ProviderDefinitions.Add((JsonNode)provider.DeepClone());
            foreach (var model in models)
                if (model is not null)
                    ModelCatalog.Add((JsonNode)model.DeepClone());
        }
    }

    public async Task<JsonObject> SetSavingModeAsync(string projectId, string mode, CancellationToken cancellationToken = default)
    {
        var next = NormalizeSavingMode(mode);
        if (next is null) return TeamError("Unknown saving mode.");
        var plan = await Options.ReadPlan!(cancellationToken).ConfigureAwait(false);
        if (!plan.Projects.Any(item => item.Id == projectId)) return TeamError("project not found");
        TeamObject(Store, "savingModes")[projectId] = next;
        Note(projectId, $"Saving mode is now {ModelRouting.SavingModeLabel(next)}. It applies from the next step.");
        Persist();
        return TeamOk();
    }

    public JsonObject SetSavingMode(string projectId, string mode)
        => SetSavingModeAsync(projectId, mode).GetAwaiter().GetResult();

    public Task<JsonObject> SetModelWeightAsync(string modelId, string? weight)
    {
        var clearing = string.IsNullOrEmpty(weight) || weight == "lineup";
        var next = clearing ? null : weight?.Trim().ToLowerInvariant();
        if (!clearing && next is not ("premium" or "default" or "light")) return Task.FromResult(TeamError("Unknown model weight."));
        if (!TeamHasModel(modelId)) return Task.FromResult(TeamError("Model not found."));
        var weights = TeamObject(Store, "modelWeights");
        if (next is null) weights.Remove(modelId); else weights[modelId] = next;
        Persist();
        return Task.FromResult(new JsonObject { ["ok"] = true, ["modelId"] = modelId, ["weight"] = next });
    }

    public JsonObject SetModelWeight(string modelId, string? weight)
        => SetModelWeightAsync(modelId, weight).GetAwaiter().GetResult();

    public void NoteCredits(string? modelId, string? reason)
    {
        if (string.IsNullOrWhiteSpace(modelId) || string.IsNullOrWhiteSpace(reason)
            || !reason.Contains("requires usage credits", StringComparison.OrdinalIgnoreCase)
                && !reason.Contains("purchase usage credits", StringComparison.OrdinalIgnoreCase)
                && !reason.Contains("purchase more usage credits", StringComparison.OrdinalIgnoreCase)
                && !reason.Contains("manage usage credits", StringComparison.OrdinalIgnoreCase)) return;
        TeamObject(Store, "creditsNeeded")[modelId] = new JsonObject { ["at"] = Now() };
    }

    public void ClearCreditsNeeded()
    {
        Store["creditsNeeded"] = new JsonObject();
        Persist();
    }

    public bool CreditsMarked(string? modelId)
    {
        var at = TeamText((Store["creditsNeeded"] as JsonObject)?[modelId ?? ""]?["at"]);
        return DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var marked)
            && DateTimeOffset.TryParse(Now(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var now)
            && now - marked < TimeSpan.FromDays(1);
    }

    public bool BindAccount(string providerId, string? key, bool commit = true)
    {
        var keys = TeamObject(Store, "lastAccountKeys");
        // As bindAccount in orchestrator.js: a provider never seen (undefined) is not a change; a stored null (no
        // readable account) is a value like any other. Reading null as "" made an unreadable account look changed
        // at every request, and its models were looked for again each time (owner's diary, 3 December 2026).
        var known = keys.ContainsKey(providerId);
        var previous = known && keys[providerId] is { } stored ? TeamText(stored) : null;
        var changed = known && previous != key;
        if (commit && (!known || previous != key)) { keys[providerId] = key; Persist(); }
        return changed;
    }

    public void InvalidateAccountCache(string providerId)
    {
        var provider = SnapshotProviderDefinitions().OfType<JsonObject>().FirstOrDefault(item => TeamText(item["id"]) == providerId);
        if (provider is null) return;
        var poolId = TeamText(provider["quotaPoolId"]);
        _plansAtMs = 0;
        var pools = new JsonArray();
        foreach (var pool in _plansLive.OfType<JsonObject>())
        {
            if (TeamText(pool["id"]) != poolId) { pools.Add(pool.DeepClone()); continue; }
            pools.Add((JsonNode)new JsonObject
            {
                ["id"] = pool["id"]?.DeepClone(), ["label"] = provider["label"]?.DeepClone(),
                ["readable"] = false, ["exhausted"] = false, ["pct"] = null, ["leftPct"] = null,
                ["windows"] = new JsonArray(), ["reason"] = "CLI account changed; remaining quota must be refreshed."
            });
        }
        _plansLive = pools;
    }

    public async Task<JsonObject> SetProjectToolsAsync(string projectId, JsonObject? tools, string? modelId = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(projectId) || projectId is "__proto__" or "constructor" or "prototype")
            return TeamError("Project not found.");
        var plan = await Options.ReadPlan!(cancellationToken).ConfigureAwait(false);
        if (!plan.Projects.Any(item => item.Id == projectId)) return TeamError("Project not found.");
        if (modelId is not null && !TeamHasModel(modelId)) return TeamError("Model not found.");
        if (modelId is null && tools is null) return TeamError("Invalid tools.");
        if (tools is not null && tools.Any(pair => !Claude.ToolNames.Contains(pair.Key, StringComparer.Ordinal)
            || pair.Value?.GetValueKind() is not System.Text.Json.JsonValueKind.True and not System.Text.Json.JsonValueKind.False))
            return TeamError("Invalid tools.");

        var all = TeamObject(Store, "projectTools");
        var settings = all[projectId] as JsonObject ?? new JsonObject();
        var defaults = TeamObject(settings, "default");
        var models = TeamObject(settings, "models");
        all[projectId] = settings;
        if (modelId is null)
        {
            foreach (var pair in tools!) defaults[pair.Key] = pair.Value?.DeepClone();
        }
        else if (tools is null) models.Remove(modelId);
        else
        {
            var selected = TeamObject(models, modelId);
            foreach (var name in Claude.ToolNames) selected[name] = ToolsFor(projectId, modelId)[name]?.DeepClone();
            foreach (var pair in tools) selected[pair.Key] = pair.Value?.DeepClone();
        }
        var active = ToolsFor(projectId, modelId);
        var names = string.Join(", ", Claude.ToolNames.Where(name => TeamBool(active[name])));
        Note(projectId, "Tools" + (modelId is null ? "" : " for " + modelId) + ": "
            + (names.Length == 0 ? "none" : names) + "." );
        Persist();
        return new JsonObject { ["ok"] = true, ["tools"] = active };
    }

    public JsonObject SetProjectTools(string projectId, JsonObject? tools, string? modelId = null)
        => SetProjectToolsAsync(projectId, tools, modelId).GetAwaiter().GetResult();

    public IReadOnlyList<JsonObject> EligibleModels(string? projectId = null)
        => RosterRows(projectId).Where(item => OrchestratorTeamModels.AllowedBySavingMode(SavingModeOf(projectId), item)).ToArray();

    static JsonObject TeamObject(JsonObject parent, string key)
    {
        if (parent[key] is JsonObject value) return value;
        var created = new JsonObject();
        parent[key] = created;
        return created;
    }
}
