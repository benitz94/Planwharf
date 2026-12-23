// Team, model, provider, supervisor, phone, skills, pull-request read and quota routes.
// Provider connection, account, models.json, models refresh, and catalog routes are wired here.
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using Planwharf.Engine;

namespace Planwharf.Native.Core;

public static partial class EngineRoutes
{
    // Test seams. Production leaves every one unset: skills use the user profile, status pages and
    // phone calls use the network, and pull-request resolve runs git and gh. Tests set them so they
    // never touch the owner's notebook, a real AI program, or the network.
    internal static readonly AsyncLocal<string?> SkillsHome = new();
    internal static readonly AsyncLocal<Func<CancellationToken, Task<IReadOnlyList<StatusPageRecord>>>?> StatusPages = new();
    // A phone probe uses this instead of the network. A pull-request resolve uses this instead of git and gh.
    // An alert stand-in replaces the send, so a reported failure can return 502 without calling a channel.
    internal static readonly AsyncLocal<Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>?> PhoneFetch = new();
    internal static readonly AsyncLocal<JsonObject?> PhoneAlertStandIn = new();
    internal static readonly AsyncLocal<PrCommand?> PullCommand = new();

    static partial void AddTeamRoutes(IDictionary<string, RouteHandler> table)
    {
        table["GET /api/settings/browser"] = BrowserChoice;
        table["GET /api/attempts"] = AttemptsGet;
        table["POST /api/attempts"] = AttemptsPost;
        table["GET /api/provider-status"] = ProviderStatusRoute;
        table["GET /api/models/status"] = ModelsStatus;
        table["POST /api/models/refresh"] = ModelsRefresh;
        table["GET /models.json"] = ModelsJson;
        table["POST /api/accounts"] = AccountsPost;
        table["GET /api/skills"] = SkillsRoute;
        table["POST /api/providers/connections"] = ProviderConnectionsPost;
        table["GET /api/local-models"] = LocalModelsGet;
        table["POST /api/local-models"] = LocalModelsPost;
        table["GET /api/orchestrator/auto-switch"] = AutoSwitchGet;
        table["POST /api/orchestrator/auto-switch"] = AutoSwitchPost;
        table["POST /api/catalog/settings"] = CatalogSettings;
        table["POST /api/orchestrator/lead"] = Lead;
        table["POST /api/providers/policy"] = ProviderPolicyRoute;
        table["POST /api/models/policy"] = ModelPolicyRoute;
        table["POST /api/models/roles/bulk"] = RolesBulk;
        table["POST /api/models/gold"] = GoldModel;
        table["POST /api/models/roles/many"] = RolesMany;
        table["POST /api/orchestrator/lead-allowed"] = LeadAllowed;
        table["POST /api/models/roles"] = ModelRoles;
        table["POST /api/orchestrator/model"] = ModelEnabled;
        table["POST /api/models/quota-limit"] = QuotaLimit;
        table["POST /api/project-tools"] = ProjectTools;
        table["POST /api/projects/tools"] = ProjectTools;
        table["POST /api/supervisor/settings"] = (request, services, query, cancellationToken) => Supervisor("settings", request, services, cancellationToken);
        table["POST /api/supervisor/ignore"] = (request, services, query, cancellationToken) => Supervisor("ignore", request, services, cancellationToken);
        table["POST /api/supervisor/ask"] = (request, services, query, cancellationToken) => Supervisor("ask", request, services, cancellationToken);
        table["GET /api/settings/phone"] = PhoneGet;
        table["POST /api/settings/phone"] = PhonePost;
        table["POST /api/settings/phone/test"] = PhoneTest;
        table["GET /api/settings/phone/poll"] = PhonePoll;
        table["POST /api/settings/phone/poll"] = PhonePoll;
        table["POST /api/prs/resolve"] = PullResolve;
        table["GET /api/orchestrator/research/report"] = ResearchReportRoute;
    }

    static Task<EngineReply> BrowserChoice(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken cancellationToken)
    {
        var selected = BrowserSettings.ReadBrowserPreference(services.PlanFile)?.DeepClone() ?? JsonNode.Parse("null");
        var browsers = new JsonArray();
        foreach (var browser in BrowserSettings.DetectBrowsers())
            browsers.Add(JsonSerializer.SerializeToNode(browser, Camel));
        return Task.FromResult(Ok(new JsonObject { ["selected"] = selected, ["browsers"] = browsers }));
    }

    static Task<EngineReply> ModelsStatus(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken cancellationToken)
    {
        if (services.ProviderModels is null) return Task.FromResult(services.NotPorted("GET", "/api/models/status"));
        return Task.FromResult(Ok(services.ProviderModels.Snapshot()));
    }

    static async Task<EngineReply> ModelsRefresh(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken cancellationToken)
    {
        await WaitStartupAndSyncAsync(services, cancellationToken).ConfigureAwait(false);
        if (services.ProviderModels is not null)
            await services.ProviderModels.RefreshAsync(force: true).ConfigureAwait(false);
        await services.Orchestrator.TickAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        var snapshot = await services.Orchestrator.SnapshotAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        var node = BuildOrderedSnapshot(snapshot, services);
        if (services.ProviderModels is not null) node["providerModels"] = services.ProviderModels.Snapshot();
        return Ok(node);
    }

    static async Task<EngineReply> ModelsJson(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken cancellationToken)
    {
        await services.WaitStartupAsync(waitModels: true, waitLegacy: false, cancellationToken).ConfigureAwait(false);
        return Ok(services.SnapshotLiveModels());
    }

    static async Task<EngineReply> AccountsPost(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken cancellationToken)
    {
        var input = RequireObject(ReadJson(request), "Invalid account request.");
        if (!IsString(input["providerId"], out var providerId) || !OnlyKeys(input, "providerId"))
            throw new RouteFailure(400, "Invalid account request.");
        var baseProvider = services.Orchestrator.SnapshotProviderDefinitions()
            .OfType<JsonObject>()
            .FirstOrDefault(provider => Text(provider["id"]) == providerId);
        var adapter = Text(baseProvider?["adapter"]);
        if (baseProvider is null || adapter is not ("claude" or "codex") || Text(baseProvider["id"]) != adapter)
            throw new RouteFailure(400, "This AI tool does not support another account.");
        JsonObject added;
        try
        {
            added = await services.AddAccountAsync(providerId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        {
            throw new RouteFailure(400, error.Message);
        }
        var snapshot = await services.Orchestrator.SnapshotAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        return Ok(new JsonObject
        {
            ["providerId"] = added["providerId"]?.DeepClone() ?? JsonNode.Parse("null"),
            ["folder"] = added["folder"]?.DeepClone() ?? JsonNode.Parse("null"),
            ["signInCommand"] = added["signInCommand"]?.DeepClone() ?? JsonNode.Parse("null"),
            ["snapshot"] = BuildOrderedSnapshot(snapshot, services)
        });
    }

    static async Task<EngineReply> ProviderConnectionsPost(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken cancellationToken)
    {
        var parsed = ReadJson(request);
        try
        {
            ProviderConnections.Connection(parsed);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        {
            throw new RouteFailure(400, error.Message);
        }
        var input = (JsonObject)parsed!;
        try
        {
            await services.InWriteQueueAsync(() => services.AddConnectionAsync(input, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        {
            throw new RouteFailure(400, error.Message);
        }
        var snapshot = await services.Orchestrator.SnapshotAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        return TickReply(snapshot, services);
    }

    // The program that serves the models of this computer: how it is, and its switch.
    static async Task<EngineReply> LocalModelsGet(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken cancellationToken)
    {
        var ollama = Ollama.AnswersAsync(cancellationToken);
        var state = await LocalServer.StateAsync(cancellationToken).ConfigureAwait(false);
        var reply = new JsonObject { ["ok"] = true, ["state"] = state };
        if (state == LocalServer.On) reply["changed"] = await FollowLocalModelsAsync(services, cancellationToken).ConfigureAwait(false);
        reply["ollama"] = await ollama.ConfigureAwait(false);
        return Ok(reply);
    }

    // Magnitude lists its models one by one while it measures them. Read once just after the start, one was there and the
    // others, with the one at work, left Team (owner, 23 December 2026). So the list is followed: true when it changed.
    static async Task<bool> FollowLocalModelsAsync(IEngineServices services, CancellationToken cancellationToken)
    {
        var provider = services.Orchestrator.SnapshotProviderDefinitions().OfType<JsonObject>()
            .FirstOrDefault(item => Text(item["id"]) == LocalModels.ProviderId && item["enabled"]?.GetValueKind() != JsonValueKind.False);
        if (provider is null || services.ProviderModels is null || services.ModelsChecking) return false;
        var listed = await LocalModels.DiscoverAsync(provider, cancellationToken).ConfigureAwait(false);
        if (listed["models"] is not JsonArray rows) return false;
        HashSet<string> Shown() => services.Orchestrator.SnapshotModelCatalog().OfType<JsonObject>()
            .Where(model => Text(model["providerId"]) == LocalModels.ProviderId && model["available"]?.GetValueKind() != JsonValueKind.False
                && model["catalogExcluded"]?.GetValueKind() != JsonValueKind.True)
            .Select(model => Text(model["cli"])).ToHashSet(StringComparer.Ordinal);
        var before = Shown();
        if (before.SetEquals(rows.OfType<JsonObject>().Select(row => Text(row["cli"])))) return false;
        await services.ProviderModels.RefreshAsync(force: true, LocalModels.ProviderId).ConfigureAwait(false);
        return !before.SetEquals(Shown());
    }

    static async Task<EngineReply> LocalModelsPost(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken cancellationToken)
    {
        var input = ReadJson(request) as JsonObject;
        if (input is null || !IsBool(input["on"], out var on) || !OnlyKeys(input, "on")) throw new RouteFailure(400, "Say whether to turn the local models on or off.");
        if (!on && LocalServer.Working(services.Orchestrator.Store))
            throw new RouteFailure(400, Strings.T("A local model is working on a step. Wait for it to finish, or stop the crew first."));
        try
        {
            var state = LocalServer.Off;
            if (on) state = await LocalServer.TurnOnAsync(TimeSpan.FromSeconds(60), cancellationToken).ConfigureAwait(false);
            else await LocalServer.TurnOffAsync(TimeSpan.FromSeconds(20), cancellationToken).ConfigureAwait(false);
            return Ok(new JsonObject { ["ok"] = true, ["state"] = state });
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        {
            throw new RouteFailure(400, error.Message);
        }
    }

    static Task<EngineReply> SkillsRoute(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken cancellationToken)
    {
        var programs = new JsonArray();
        foreach (var program in Skills.SkillsOverview(SkillsHome.Value))
            programs.Add(JsonSerializer.SerializeToNode(program, Camel));
        return Task.FromResult(Ok(new JsonObject { ["programs"] = programs }));
    }

    static async Task<EngineReply> ProviderStatusRoute(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken cancellationToken)
    {
        var pages = StatusPages.Value is { } custom
            ? await custom(cancellationToken).ConfigureAwait(false)
            : await ProviderStatus.GetProviderStatusAsync().ConfigureAwait(false);
        var status = new JsonArray();
        foreach (var page in pages) status.Add(JsonSerializer.SerializeToNode(page, Camel));
        return Ok(new JsonObject { ["status"] = status });
    }

    static Task<EngineReply> AutoSwitchGet(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken cancellationToken)
        => Task.FromResult(Ok(services.Orchestrator.AutoSwitch()));

    static Task<EngineReply> AutoSwitchPost(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken cancellationToken)
    {
        var input = RequireObject(ReadJson(request), "Invalid data.");
        if (!OnlyKeys(input, "enabled", "thresholdPercent", "fiveHourPercent", "weeklyPercent"))
            throw new RouteFailure(400, "Invalid data.");
        var result = services.Orchestrator.SetAutoSwitch(input);
        if (result["ok"]?.GetValue<bool>() != true) throw new RouteFailure(400, ReasonOr(result, "Invalid data."));
        return Task.FromResult(Ok(result["autoSwitch"]!.DeepClone()));
    }

    static Task<EngineReply> AttemptsGet(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken cancellationToken)
    {
        var attempts = new JsonArray();
        foreach (var attempt in AttemptEngine.Create(services.AttemptsFolder).GetAttempts())
            attempts.Add((JsonNode)attempt.DeepClone());
        return Task.FromResult(Ok(new JsonObject { ["attempts"] = attempts }));
    }

    static Task<EngineReply> AttemptsPost(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken cancellationToken)
    {
        var parsed = ReadJson(request);
        var engine = AttemptEngine.Create(services.AttemptsFolder);
        var result = engine.Claim(parsed as JsonObject);
        var attempts = new JsonArray();
        foreach (var attempt in engine.GetAttempts()) attempts.Add((JsonNode)attempt.DeepClone());
        result["attempts"] = attempts;
        return Task.FromResult(Ok(result, result["ok"]?.GetValue<bool>() == true ? 201 : 409));
    }

    static async Task<EngineReply> CatalogSettings(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken cancellationToken)
    {
        await WaitStartupAndSyncAsync(services, cancellationToken).ConfigureAwait(false);
        var input = RequireObject(ReadJson(request), "Invalid provider catalog settings.");
        if (!IsString(input["providerId"], out _) || !OnlyKeys(input, "providerId", "enabled", "showAll", "allModelsEnabled")
            || !OptionalBool(input, "enabled") || !OptionalBool(input, "showAll") || !OptionalBool(input, "allModelsEnabled"))
            throw new RouteFailure(400, "Invalid provider catalog settings.");
        return await services.InWriteQueueAsync(() => SaveSnapshot(services, () => services.Orchestrator.SetCatalogSettingsAsync(input), cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    static async Task<EngineReply> Lead(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken cancellationToken)
    {
        var input = RequireObject(ReadJson(request), "Invalid data.");
        if (!OnlyKeys(input, "id", "projectId") || !NullOrString(input["id"]) || !NullOrString(input["projectId"]))
            throw new RouteFailure(400, "Invalid data.");
        var id = IsString(input["id"], out var text) ? text : "";
        var projectId = BlankToNull(input, "projectId");
        var result = await services.Orchestrator.SetOrchestratorAsync(id, projectId).ConfigureAwait(false);
        return await TickSnapshot(services, result, cancellationToken, team: projectId).ConfigureAwait(false);
    }

    static Task<EngineReply> ProviderPolicyRoute(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken cancellationToken)
    {
        var input = RequireObject(ReadJson(request), "Invalid provider policy settings.");
        if (!IsString(input["id"], out var id) || !OnlyKeys(input, "id", "policy"))
            throw new RouteFailure(400, "Invalid provider policy settings.");
        return services.InWriteQueueAsync(async () =>
        {
            if (input["policy"] is not JsonObject policy) throw new RouteFailure(400, "Invalid provider policy.");
            return await SaveSnapshot(services, () => services.Orchestrator.SetProviderPolicyAsync(id, policy), cancellationToken).ConfigureAwait(false);
        }, cancellationToken);
    }

    static Task<EngineReply> ModelPolicyRoute(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken cancellationToken)
    {
        var input = RequireObject(ReadJson(request), "Invalid model policy settings.");
        if (!IsString(input["id"], out var id) || !OnlyKeys(input, "id", "policy"))
            throw new RouteFailure(400, "Invalid model policy settings.");
        return services.InWriteQueueAsync(async () =>
        {
            if (input["policy"] is not JsonObject policy) throw new RouteFailure(400, "Invalid model policy.");
            return await SaveSnapshot(services, () => services.Orchestrator.SetModelPolicyAsync(id, policy), cancellationToken).ConfigureAwait(false);
        }, cancellationToken);
    }

    static Task<EngineReply> RolesBulk(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken cancellationToken)
    {
        var input = RequireObject(ReadJson(request), "Invalid bulk role settings.");
        if (!OnlyKeys(input, "role", "enabled") || !IsString(input["role"], out var role))
            throw new RouteFailure(400, "Invalid bulk role settings.");
        var enabled = IsBool(input["enabled"], out var flag) && flag;
        return services.InWriteQueueAsync(
            () => SaveSnapshot(services, () => services.Orchestrator.SetRoleForAllAsync(role, enabled), cancellationToken),
            cancellationToken);
    }

    static Task<EngineReply> GoldModel(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken cancellationToken)
    {
        var input = RequireObject(ReadJson(request), "Invalid Gold model settings.");
        if (!input.ContainsKey("id") || !OnlyKeys(input, "id"))
            throw new RouteFailure(400, "Invalid Gold model settings.");
        var id = input["id"] is null ? null : (IsString(input["id"], out var text) ? text : "");
        return services.InWriteQueueAsync(
            () => SaveSnapshot(services, () => services.Orchestrator.SetGoldModelAsync(id), cancellationToken),
            cancellationToken);
    }

    static async Task<EngineReply> ModelEnabled(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken cancellationToken)
    {
        var input = RequireObject(ReadJson(request), "Invalid data.");
        if (!IsString(input["id"], out var id) || !IsBool(input["enabled"], out var enabled) || !OnlyKeys(input, "id", "enabled"))
            throw new RouteFailure(400, "Invalid data.");
        var result = await services.Orchestrator.SetModelEnabledAsync(id, enabled).ConfigureAwait(false);
        return await TickSnapshot(services, result, cancellationToken).ConfigureAwait(false);
    }

    static async Task<EngineReply> RolesMany(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken cancellationToken)
    {
        await WaitStartupAndSyncAsync(services, cancellationToken).ConfigureAwait(false);
        var input = RequireObject(ReadJson(request), "Invalid role settings.");
        if (input["ids"] is not JsonArray ids || !OnlyKeys(input, "ids", "roles", "projectId") || !NullOrString(input["projectId"]))
            throw new RouteFailure(400, "Invalid role settings.");
        var roles = input["roles"] as JsonObject;
        var updates = new JsonArray();
        foreach (var idNode in ids)
        {
            var update = new JsonObject { ["id"] = idNode?.DeepClone() ?? JsonNode.Parse("null") };
            if (roles is not null) update["roles"] = roles.DeepClone();
            updates.Add(update);
        }
        var projectId = BlankToNull(input, "projectId");
        return await services.InWriteQueueAsync(() => SaveSnapshot(services, () => services.Orchestrator.SetRolesForManyAsync(updates, projectId), cancellationToken, team: projectId), cancellationToken).ConfigureAwait(false);
    }

    static Task<EngineReply> LeadAllowed(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken cancellationToken)
    {
        var input = RequireObject(ReadJson(request), "Invalid lead setting.");
        if (!IsString(input["id"], out var id) || !IsBool(input["allowed"], out var allowed)
            || !OnlyKeys(input, "id", "allowed", "projectId") || !NullOrString(input["projectId"]))
            throw new RouteFailure(400, "Invalid lead setting.");
        var projectId = BlankToNull(input, "projectId");
        return services.InWriteQueueAsync(async () =>
        {
            var result = await services.Orchestrator.SetLeadAllowedAsync(id, allowed, projectId).ConfigureAwait(false);
            return await TickSnapshot(services, result, cancellationToken, team: projectId).ConfigureAwait(false);
        }, cancellationToken);
    }

    static async Task<EngineReply> ModelRoles(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken cancellationToken)
    {
        await WaitStartupAndSyncAsync(services, cancellationToken).ConfigureAwait(false);
        var input = RequireObject(ReadJson(request), "Invalid model role settings.");
        if (!IsString(input["id"], out var id) || !OnlyKeys(input, "id", "roles", "projectId") || !NullOrString(input["projectId"]))
            throw new RouteFailure(400, "Invalid model role settings.");
        var roles = input["roles"] as JsonObject ?? new JsonObject();
        var projectId = BlankToNull(input, "projectId");
        return await services.InWriteQueueAsync(() => SaveSnapshot(services, async () =>
        {
            var result = await services.Orchestrator.SetModelRolesAsync(id, roles, projectId).ConfigureAwait(false);
            if (result["ok"]?.GetValue<bool>() == true)
                StripSpuriousModelRolesNote(services.Orchestrator, id, projectId);
            return result;
        }, cancellationToken, team: projectId), cancellationToken).ConfigureAwait(false);
    }

    static void StripSpuriousModelRolesNote(Orchestrator orchestrator, string id, string? projectId)
    {
        var text = $"Model roles changed for {id}.";
        var key = projectId ?? "";
        if (orchestrator.Store["projects"] is JsonObject projects && projects[key] is JsonObject row
            && row["log"] is JsonArray log && log.Count > 0 && Text(log[0]?["text"]) == text)
        {
            log.RemoveAt(0);
        }
        if (!string.IsNullOrEmpty(projectId) && orchestrator.Store["execution"]?["timeline"] is JsonArray timeline && timeline.Count > 0)
        {
            for (var i = timeline.Count - 1; i >= 0; i--)
            {
                if (Text(timeline[i]?["type"]) == "NOTE"
                    && Text(timeline[i]?["projectId"]) == projectId
                    && Text(timeline[i]?["summary"]) == text)
                {
                    timeline.RemoveAt(i);
                    break;
                }
            }
        }
    }

    static async Task<EngineReply> QuotaLimit(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken cancellationToken)
    {
        await WaitStartupAndSyncAsync(services, cancellationToken).ConfigureAwait(false);
        var input = RequireObject(ReadJson(request), "Invalid data.");
        if ((!IsString(input["id"], out _) && !IsString(input["pool"], out _))
            || !OnlyKeys(input, "id", "pool", "fiveHourPercent", "weeklyPercent", "none", "reset"))
            throw new RouteFailure(400, "Invalid data.");
        var id = IsString(input["id"], out var text) ? text : "";
        var result = services.Orchestrator.SetQuotaLimit(id, input);
        if (result["ok"]?.GetValue<bool>() != true) throw new RouteFailure(400, ReasonOr(result, "Invalid data."));
        return TickReply(await services.Orchestrator.TickAsync(cancellationToken: cancellationToken).ConfigureAwait(false), services);
    }

    static async Task<EngineReply> ProjectTools(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken cancellationToken)
    {
        var input = RequireObject(ReadJson(request), "Invalid data.");
        if (!IsString(input["projectId"], out var projectId) || !OnlyKeys(input, "projectId", "tools", "modelId"))
            throw new RouteFailure(400, "Invalid data.");
        string? modelId = null;
        if (input.ContainsKey("modelId"))
        {
            if (!IsString(input["modelId"], out var found) || found.Length == 0)
                throw new RouteFailure(400, "Model not found.");
            modelId = found;
        }
        JsonObject? tools;
        if (!input.ContainsKey("tools") || input["tools"] is null || input["tools"]!.GetValueKind() is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            if (modelId is null) throw new RouteFailure(400, "Invalid tools.");
            tools = null;
        }
        else if (input["tools"] is not JsonObject toolObject)
            throw new RouteFailure(400, "Invalid tools.");
        else tools = toolObject;

        var saved = await services.Orchestrator.SetProjectToolsAsync(projectId, tools, modelId, cancellationToken).ConfigureAwait(false);
        if (saved["ok"]?.GetValue<bool>() != true) throw new RouteFailure(400, ReasonOr(saved, "Invalid data."));
        var tick = await services.Orchestrator.TickAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        return Ok(new JsonObject
        {
            ["ok"] = true,
            ["tools"] = saved["tools"]?.DeepClone() ?? JsonNode.Parse("null"),
            ["snapshot"] = BuildOrderedSnapshot(tick, services)
        });
    }

    static async Task<EngineReply> Supervisor(string action, EngineRequest request, IEngineServices services, CancellationToken cancellationToken)
    {
        await WaitStartupAndSyncAsync(services, cancellationToken).ConfigureAwait(false);
        var input = RequireObject(ReadJson(request, 16000, "Supervisor request too large."), "Invalid Supervisor request.");
        var allowed = action == "settings" ? new[] { "name", "modelId", "autoReview" }
            : action == "ignore" ? new[] { "projectId", "alertId" } : new[] { "projectId", "question" };
        if (!OnlyKeys(input, allowed)
            || action != "settings" && !IsString(input["projectId"], out _)
            || input.ContainsKey("name") && !IsString(input["name"], out _)
            || input.ContainsKey("modelId") && !IsString(input["modelId"], out _)
            || input.ContainsKey("autoReview") && !IsBool(input["autoReview"], out _)
            || action == "ignore" && !IsString(input["alertId"], out _))
            throw new RouteFailure(400, "Invalid Supervisor request.");
        try
        {
            return Ok(await services.Orchestrator.SupervisorRequestAsync(action, input, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            throw new RouteFailure(400, error.Message);
        }
    }

    static Task<EngineReply> PhoneGet(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken cancellationToken)
        => Task.FromResult(Ok(PhoneFor(services).GetSettings()));

    static Task<EngineReply> PhonePost(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken cancellationToken)
    {
        var parsed = ReadJson(request);
        // A JSON null is the omitted patch. A primitive is not an object, so the save fails closed.
        if (parsed is JsonValue value && value.GetValueKind() is not (JsonValueKind.Null or JsonValueKind.Undefined))
            throw new InvalidOperationException(Strings.T("Phone settings were not an object."));
        var patch = parsed as JsonObject ?? new JsonObject();
        var token = IsString(patch["telegramToken"], out var text) ? text : null;
        return Task.FromResult(Ok(PhoneFor(services).UpdateSettings(patch, token)));
    }

    static async Task<EngineReply> PhoneTest(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken cancellationToken)
    {
        JsonObject result;
        if (PhoneAlertStandIn.Value is { } standIn) result = (JsonObject)standIn.DeepClone();
        else
        {
            var sent = await PhoneFor(services).SendAlertAsync(new JsonObject
            {
                ["type"] = "done",
                ["projectName"] = "Planwharf Test",
                ["goalTitle"] = "Test Phone Alert",
                ["durationMinutes"] = 1
            }).ConfigureAwait(false);
            result = new JsonObject
            {
                ["ntfy"] = Channel(sent, "ntfy"),
                ["telegram"] = Channel(sent, "telegram")
            };
        }
        var failed = ReportsFailure(result);
        return Ok(new JsonObject { ["ok"] = !failed, ["result"] = result }, failed ? 502 : 200);
    }

    static async Task<EngineReply> PullResolve(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken cancellationToken)
    {
        var input = ReadJson(request);
        // The notebook is read before the field check, so a missing plan is a save failure rather than a 400.
        var notebook = ReadNotebook(services);
        string? folder = null;
        if (input is JsonObject body && IsString(body["projectId"], out var projectId))
        {
            var item = ProjectsOf(notebook).FirstOrDefault(entry => Text(entry["project"]?["id"]) == projectId);
            if (IsString(item?["project"]?["folder"], out var found) && found.Length > 0) folder = found;
        }
        if (folder is null || input is not JsonObject parsed || !JsInteger(parsed["number"], out var number))
            throw new RouteFailure(400, "Project and pull request number required.");
        var check = new PrCheck(PullCommand.Value);
        var result = await check.ResolveConflicts(folder, number).ConfigureAwait(false);
        return Ok(result, result["ok"]?.GetValue<bool>() == true ? 200 : 409);
    }

    static Task<EngineReply> ResearchReportRoute(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken cancellationToken)
    {
        // ResearchReport checks the path with GetRelativePath. The JavaScript realpath containment
        // ("Research report points outside its isolated folder.") is not a separate engine call.
        var result = services.Orchestrator.ResearchReport(query.Get("id") ?? "");
        if (result["ok"]?.GetValue<bool>() != true)
            throw new RouteFailure(404, ReasonOr(result, "Research report is not available yet."));
        return Task.FromResult(Ok(result));
    }

    static PhoneNotifier PhoneFor(IEngineServices services)
        => new(new PhoneNotifierOptions { StoreDir = services.AttemptsFolder, Fetch = PhoneFetch.Value });

    static async Task<EngineReply> PhonePoll(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken cancellationToken)
    {
        var notifier = services.PhoneNotifier ?? PhoneFor(services);
        if (request.Method == "POST") await notifier.PollUpdatesAsync().ConfigureAwait(false);
        return Ok(new JsonObject { ["state"] = notifier.PollState });
    }

    static JsonNode Channel(JsonObject sent, string key)
        => sent.ContainsKey(key) ? sent[key]?.DeepClone() ?? JsonNode.Parse("null")! : JsonNode.Parse("null")!;

    static bool ReportsFailure(JsonObject? result)
        => result?["ok"] is JsonValue value && value.TryGetValue<bool>(out var ok) && ok == false;

    static async Task<EngineReply> SaveSnapshot(IEngineServices services, Func<Task<JsonObject>> save, CancellationToken cancellationToken, string? team = null)
    {
        var result = await save().ConfigureAwait(false);
        if (result["ok"]?.GetValue<bool>() != true) throw new RouteFailure(400, ReasonOr(result, "Invalid data."));
        var snapshot = team is null
            ? await services.Orchestrator.SnapshotAsync(cancellationToken: cancellationToken).ConfigureAwait(false)
            : await services.Orchestrator.WithTeamAsync(team, () => services.Orchestrator.SnapshotAsync(cancellationToken: cancellationToken)).ConfigureAwait(false);
        return TickReply(snapshot, services, team);
    }

    static async Task<EngineReply> TickSnapshot(IEngineServices services, JsonObject result, CancellationToken cancellationToken, string fallback = "Invalid data.", string? team = null)
    {
        if (result["ok"]?.GetValue<bool>() != true) throw new RouteFailure(400, ReasonOr(result, fallback));
        var snapshot = team is null
            ? await services.Orchestrator.TickAsync(cancellationToken: cancellationToken).ConfigureAwait(false)
            : await services.Orchestrator.WithTeamAsync(team, () => services.Orchestrator.TickAsync(cancellationToken: cancellationToken)).ConfigureAwait(false);
        return TickReply(snapshot, services, team);
    }

    static bool OptionalBool(JsonObject obj, string key) => !obj.ContainsKey(key) || IsBool(obj[key], out _);

    static bool NullOrString(JsonNode? node)
        => node is null || node.GetValueKind() is JsonValueKind.Null or JsonValueKind.Undefined || IsString(node, out _);

    static string? BlankToNull(JsonObject obj, string key)
        => IsString(obj[key], out var text) && text.Length > 0 ? text : null;

    static async Task WaitStartupAndSyncAsync(IEngineServices services, CancellationToken cancellationToken)
    {
        await services.WaitStartupAsync(waitModels: true, waitLegacy: false, cancellationToken).ConfigureAwait(false);
        await services.SyncAccountsAsync(cancellationToken).ConfigureAwait(false);
    }
}
