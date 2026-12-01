// In-process routes for the notebook, work, chat and projects.
// EngineRoutes.Team.cs (another part) fills the team, model, provider, phone and skills routes.
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Planwharf.Engine;

namespace Planwharf.Native.Core;

public static partial class EngineRoutes
{
    // One route. query is the query string parsed the way server.cjs parses it (URLSearchParams).
    // The table key is "METHOD /path": METHOD is the exact token ("GET", "POST") and the path has no query.
    // Add a route with table["POST /api/example"] = Handler. Do not replace a key this file already registers.
    public delegate Task<EngineReply> RouteHandler(
        EngineRequest request,
        IEngineServices services,
        QueryMap query,
        CancellationToken cancellationToken);

    public static async Task<EngineReply> DispatchAsync(EngineRequest request, IEngineServices services, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(services);
        try
        {
            var method = request.Method ?? "";
            var (path, query) = Split(request.Path);
            if (Routes.TryGetValue(method + " " + path, out var handler))
            {
                if (!ReferenceEquals(handler, (RouteHandler)NotPorted)
                    && path.StartsWith("/api/orchestrator/", StringComparison.Ordinal)
                    && path is not ("/api/orchestrator/propose" or "/api/orchestrator/start"))
                {
                    var syncAccounts = method == "POST" && !IsStopOrAbort(path);
                    await services.WaitStartupAsync(waitModels: syncAccounts, waitLegacy: true, ct).ConfigureAwait(false);
                    if (syncAccounts)
                        await services.SyncAccountsAsync(ct).ConfigureAwait(false);
                }
                return await handler(request, services, query, ct).ConfigureAwait(false);
            }
            return Error(404, "Resource unavailable.");
        }
        catch (RouteFailure failure)
        {
            return Error(failure.Status, failure.Message);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return Error(500, "Failed to read or save file. No revision was added.");
        }
    }

    internal static IReadOnlyDictionary<string, RouteHandler> Table => Routes;

    // Declared before Routes: Build() reads this array, and static fields run in source order.
    // Routes whose JavaScript glue belongs to sheet part 3 (commit and push, PR panel, updates,
    // app windows, quit, heartbeat, static pages, OS open).
    internal static readonly string[] SheetParts2And3 =
    [
        "POST /api/repository/commit",
        "GET /api/prs",
        "POST /api/prs/fix",
        "POST /api/prs/fix/stop",
        "GET /api/app/updates",
        "POST /api/app/updates/check",
        "POST /api/app/updates/install",
        "GET /api/app",
        "POST /api/app/heartbeat",
        "POST /api/app/quit",
        "POST /api/planwharf/window",
        "POST /api/orchestrator/window",
        "POST /api/open",
        "POST /api/skills/open",
        "GET /",
        "GET /advanced",
        "GET /index.html",
        "GET /orchestrator.html",
        "GET /chat.css",
        "GET /chat-ui.js",
        "GET /work-summary.js",
        "GET /icon.svg",
        "GET /ship.svg"
    ];

    static readonly Dictionary<string, RouteHandler> Routes = Build();

    // Implemented by EngineRoutes.Team.cs and EngineRoutes.Projects.cs. Missing implementations are no-ops.
    static partial void AddTeamRoutes(IDictionary<string, RouteHandler> table);
    static partial void AddProjectRoutes(IDictionary<string, RouteHandler> table);

    static Dictionary<string, RouteHandler> Build()
    {
        var table = new Dictionary<string, RouteHandler>(StringComparer.Ordinal);
        // Sheet part 3 owns the glue for these routes. Never invent a success for them.
        foreach (var key in SheetParts2And3) table[key] = NotPorted;
        table["POST /api/focus"] = Focus;
        table["GET /api/decisions"] = Decisions;
        table["POST /api/decisions/answer"] = AnswerDecision;
        table["POST /api/decisions/delegate"] = DelegateDecision;
        table["POST /api/decisions/auto"] = DecisionAuto;
        table["GET /api/orchestrator"] = OrchestratorSnapshot;
        table["POST /api/orchestrator/ask"] = Ask;
        table["POST /api/orchestrator/ask/cancel"] = AskCancel;
        table["GET /api/execution"] = ExecutionRoute;
        table["GET /api/orchestrator/activity-sessions"] = ActivityPage;
        table["GET /api/repository"] = Repository;
        table["POST /api/orchestrator/chat-mode"] = ChatModeRoute;
        table["POST /api/orchestrator/saving-mode"] = SavingModeRoute;
        table["POST /api/orchestrator/autonomy"] = Autonomy;
        table["POST /api/orchestrator/mode"] = Mode;
        table["POST /api/orchestrator/stop"] = Stop;
        table["POST /api/orchestrator/resume"] = Resume;
        table["POST /api/orchestrator/approve"] = Approve;
        table["POST /api/orchestrator/reset"] = Reset;
        table["POST /api/orchestrator/add-to-work"] = AddToWork;
        table["POST /api/orchestrator/pause"] = Pause;
        table["POST /api/orchestrator/worker/stop"] = WorkerStop;
        table["POST /api/orchestrator/crew"] = Crew;
        table["POST /api/orchestrator/propose"] = Propose;
        table["POST /api/orchestrator/research/propose"] = ResearchPropose;
        table["GET /api/project-export"] = ProjectExportRoute;
        table["POST /api/project-import"] = ProjectImport;
        table["POST /api/project-home"] = ProjectHome;
        AddTeamRoutes(table);
        AddProjectRoutes(table);
        return table;
    }

    static Task<EngineReply> NotPorted(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken cancellationToken)
    {
        var (path, _) = Split(request.Path);
        return Task.FromResult(services.NotPorted(request.Method ?? "", path));
    }

    static async Task<EngineReply> Focus(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request), "Explicit projectId required.");
        if (!IsString(input["projectId"], out var projectId) || !OnlyKeys(input, "projectId"))
            throw new RouteFailure(400, "Explicit projectId required.");
        var result = await services.InWriteQueueAsync(() => services.Orchestrator.SetFocusAsync(projectId, ct), ct).ConfigureAwait(false);
        if (!result.Ok) throw new RouteFailure(400, result.Reason ?? "");
        return Ok(new JsonObject { ["ok"] = true, ["selectedProjectId"] = result.SelectedProjectId });
    }

    static async Task<EngineReply> Decisions(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var inbox = await services.Orchestrator.DecisionsInboxAsync(ct).ConfigureAwait(false);
        var body = new JsonObject { ["ok"] = true };
        foreach (var pair in inbox) body[pair.Key] = pair.Value?.DeepClone();
        return Ok(body);
    }

    static Task<EngineReply> AnswerDecision(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = ReadJson(request) as JsonObject;
        var result = services.Orchestrator.AnswerDecision(StringOrNull(input, "projectId") ?? "", StringOrNull(input, "decisionId") ?? "", StringOrNull(input, "answer") ?? "");
        if (result["ok"]?.GetValue<bool>() != true) throw new RouteFailure(400, Text(result["reason"]));
        return Task.FromResult(Ok(result));
    }

    static Task<EngineReply> DelegateDecision(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = ReadJson(request) as JsonObject;
        var result = services.Orchestrator.DelegateDecision(StringOrNull(input, "projectId") ?? "", StringOrNull(input, "decisionId") ?? "");
        if (result["ok"]?.GetValue<bool>() != true) throw new RouteFailure(400, Text(result["reason"]));
        return Task.FromResult(Ok(result));
    }

    static Task<EngineReply> DecisionAuto(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = ReadJson(request) as JsonObject;
        if (input is not null && IsString(input["projectId"], out var projectId))
        {
            var enabled = IsBool(input["enabled"], out var flag) && flag;
            return Task.FromResult(Ok(services.Orchestrator.SetDecisionAuto(projectId, enabled)));
        }
        if (input is not null && IsBool(input["defaultEnabled"], out var defaultEnabled))
            return Task.FromResult(Ok(services.Orchestrator.SetDefaultDecisionAuto(defaultEnabled)));
        throw new RouteFailure(400, "Invalid data.");
    }

    static async Task<EngineReply> OrchestratorSnapshot(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var team = query.Get("team");
        if (string.IsNullOrEmpty(team)) team = null;
        var readOnly = query.Get("readOnly") == "1";
        var quickRead = readOnly && services.ModelsChecking;
        await services.WaitStartupAsync(!quickRead, waitLegacy: true, ct).ConfigureAwait(false);
        if (!quickRead)
            await services.SyncAccountsAsync(ct).ConfigureAwait(false);
        var orchestra = services.Orchestrator;
        Task<OrchestratorStateSnapshot> Take() => team is null
            ? (readOnly ? orchestra.SnapshotAsync(cancellationToken: ct) : orchestra.TickAsync(cancellationToken: ct))
            : orchestra.WithTeamAsync(team, () => readOnly ? orchestra.SnapshotAsync(cancellationToken: ct) : orchestra.TickAsync(cancellationToken: ct));
        var snapshot = readOnly
            ? await Take().ConfigureAwait(false)
            : await services.InWriteQueueAsync(Take, ct).ConfigureAwait(false);
        return SnapshotReply(snapshot, services);
    }

    static async Task<EngineReply> Ask(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request, Mebibyte, "Chat request too large (maximum 1 MiB)."));
        if (!IsString(input["question"], out var question) || !ChatSessionAllowed(input) || !OnlyKeys(input, "question", "projectId", "chatSessionId", "requestMode", "grillKind"))
            throw new RouteFailure(400, "Invalid data.");
        var asked = await services.Orchestrator.AskAsync(
            question,
            StringOrNull(input, "projectId"),
            StringOrNull(input, "chatSessionId"),
            input.ContainsKey("requestMode") ? (IsString(input["requestMode"], out var mode) ? mode : "") : "default",
            GrillKind(input),
            ct).ConfigureAwait(false);
        if (asked["ok"]?.GetValue<bool>() != true) throw new RouteFailure(400, ReasonOr(asked, "Invalid data."));
        return Ok(asked);
    }

    static async Task<EngineReply> AskCancel(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = ReadJson(request) as JsonObject;
        var projectId = input is not null && IsString(input["projectId"], out var id) ? id : null;
        return Ok(await services.Orchestrator.AbortAskAsync(projectId).ConfigureAwait(false));
    }

    static async Task<EngineReply> ExecutionRoute(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var projectId = query.Get("projectId") ?? "";
        var notebook = await ReadNotebookAsync(services, ct).ConfigureAwait(false);
        if (!ProjectsOf(notebook).Any(item => Text(item["project"]?["id"]) == projectId))
            throw new RouteFailure(404, "Project not found.");
        await services.InWriteQueueAsync(async () =>
        {
            await services.Orchestrator.SnapshotAsync(projectId, ct).ConfigureAwait(false);
            return 0;
        }, ct).ConfigureAwait(false);
        return Ok(services.Orchestrator.ExecutionView(projectId));
    }

    static async Task<EngineReply> ActivityPage(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        foreach (var key in query.Keys)
            if (key is not ("projectId" or "offset" or "limit"))
                throw new RouteFailure(400, "Invalid activity session page fields.");
        var projectId = query.Get("projectId") ?? "";
        var notebook = await ReadNotebookAsync(services, ct).ConfigureAwait(false);
        if (!ProjectsOf(notebook).Any(item => Text(item["project"]?["id"]) == projectId))
            throw new RouteFailure(400, "Select an existing project.");
        if (!JsSafeInt(query.Get("offset") ?? "0", out var offset) || offset < 0
            || !JsSafeInt(query.Get("limit") ?? "24", out var limit) || limit < 1 || limit > 24)
            throw new RouteFailure(400, "Invalid activity session page.");
        var page = await services.Orchestrator.ActivitySessionPageAsync(projectId, offset, limit, ct).ConfigureAwait(false);
        return Ok(JsonSerializer.SerializeToNode(page, Camel)!);
    }

    static async Task<EngineReply> Repository(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var projectId = query.Get("projectId") ?? "";
        var options = query.Get("refresh") == "1" ? new RepositoryInspectOptions(true) : null;
        var result = await services.Orchestrator.InspectRepositoryAsync(projectId, options, ct).ConfigureAwait(false);
        if (!result.Ok) throw new RouteFailure(400, result.Reason ?? "");
        return Ok(new JsonObject
        {
            ["ok"] = true,
            ["repository"] = JsonSerializer.SerializeToNode(result.Repository, Camel),
            ["snapshot"] = JsonSerializer.SerializeToNode(result.Snapshot, Camel)
        });
    }

    static async Task<EngineReply> ChatModeRoute(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request));
        if (!IsString(input["projectId"], out var projectId) || !IsString(input["mode"], out var mode) || !OnlyKeys(input, "projectId", "mode"))
            throw new RouteFailure(400, "Invalid data.");
        if (ChatMode.Normalize(mode) is null) throw new RouteFailure(400, "Unknown chat mode.");
        return await services.InWriteQueueAsync(async () =>
        {
            var result = await services.Orchestrator.SetChatModeAsync(projectId, mode, cancellationToken: ct).ConfigureAwait(false);
            if (result["ok"]?.GetValue<bool>() != true) throw new RouteFailure(400, ReasonOr(result, "Invalid data."));
            return TickReply(await services.Orchestrator.TickAsync(projectId, ct).ConfigureAwait(false));
        }, ct).ConfigureAwait(false);
    }

    static async Task<EngineReply> SavingModeRoute(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request));
        if (!IsString(input["projectId"], out var projectId) || !IsString(input["mode"], out var mode) || !OnlyKeys(input, "projectId", "mode"))
            throw new RouteFailure(400, "Invalid data.");
        if (SavingMode.Normalize(mode) is null) throw new RouteFailure(400, "Unknown saving mode.");
        return await services.InWriteQueueAsync(async () =>
        {
            var result = await services.Orchestrator.SetSavingModeAsync(projectId, mode, ct).ConfigureAwait(false);
            if (result["ok"]?.GetValue<bool>() != true) throw new RouteFailure(400, ReasonOr(result, "Invalid data."));
            return TickReply(await services.Orchestrator.TickAsync(projectId, ct).ConfigureAwait(false));
        }, ct).ConfigureAwait(false);
    }

    static async Task<EngineReply> Autonomy(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request));
        if (!IsString(input["projectId"], out var projectId) || !IsBool(input["enabled"], out var enabled) || !OnlyKeys(input, "projectId", "enabled"))
            throw new RouteFailure(400, "Invalid data.");
        var result = await services.InWriteQueueAsync(
            () => services.Orchestrator.SetAutonomyAsync(projectId, enabled, ct), ct).ConfigureAwait(false);
        if (result["ok"]?.GetValue<bool>() != true) throw new RouteFailure(400, ReasonOr(result, "Invalid data."));
        return Ok(result["snapshot"]?.DeepClone() ?? new JsonObject());
    }

    static async Task<EngineReply> Mode(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        // server.cjs does not put this route on the notebook queue. SetModeAsync does not tick, so the route ticks after it.
        var input = RequireObject(ReadJson(request));
        if (!IsString(input["mode"], out var mode) || mode is not ("auto" or "manual") || !OnlyKeys(input, "mode"))
            throw new RouteFailure(400, "Invalid data.");
        await services.Orchestrator.SetModeAsync(mode).ConfigureAwait(false);
        return TickReply(await services.Orchestrator.TickAsync(cancellationToken: ct).ConfigureAwait(false));
    }

    static async Task<EngineReply> Stop(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request));
        if (!IsString(input["projectId"], out var projectId) || !OnlyKeys(input, "projectId", "megaTaskId"))
            throw new RouteFailure(400, "Invalid data.");
        var result = await services.InWriteQueueAsync(
            () => services.Orchestrator.StopAsync(projectId, StringOrNull(input, "megaTaskId"), ct), ct).ConfigureAwait(false);
        return WorkReply(result);
    }

    static async Task<EngineReply> Resume(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request));
        if (!IsString(input["projectId"], out var projectId) || !OnlyKeys(input, "projectId", "megaTaskId", "checkpointId", "confirmChanges", "assignments")
            || input.ContainsKey("confirmChanges") && !IsBool(input["confirmChanges"], out _))
            throw new RouteFailure(400, "Invalid data.");
        var result = await services.InWriteQueueAsync(
            () => services.Orchestrator.ResumeAsync(projectId, input, ct), ct).ConfigureAwait(false);
        return WorkReply(result);
    }

    static async Task<EngineReply> Approve(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request));
        if (!IsString(input["projectId"], out var projectId) || !OnlyKeys(input, "projectId", "megaTaskId"))
            throw new RouteFailure(400, "Invalid data.");
        var result = await services.InWriteQueueAsync(
            () => services.Orchestrator.ApproveAsync(projectId, StringOrNull(input, "megaTaskId"), cancellationToken: ct), ct).ConfigureAwait(false);
        return WorkReply(result);
    }

    static async Task<EngineReply> Reset(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request));
        if (!IsString(input["projectId"], out var projectId) || !OnlyKeys(input, "projectId"))
            throw new RouteFailure(400, "Invalid data.");
        var result = await services.InWriteQueueAsync(async () =>
        {
            var reset = await services.Orchestrator.ResetWorkAsync(projectId, ct).ConfigureAwait(false);
            if (!reset.Ok) return reset;
            var notebook = await ReadNotebookAsync(services, ct).ConfigureAwait(false);
            SupersedeRunning(notebook, projectId);
            await SaveNotebookAsync(services, notebook, ct).ConfigureAwait(false);
            return reset with { Snapshot = await services.Orchestrator.TickAsync(cancellationToken: ct).ConfigureAwait(false) };
        }, ct).ConfigureAwait(false);
        return WorkReply(result);
    }

    static async Task<EngineReply> AddToWork(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request));
        if (!IsString(input["projectId"], out var projectId) || !OnlyKeys(input, "projectId", "addition", "detail", "title", "files", "modelId"))
            throw new RouteFailure(400, "Invalid data.");
        var result = await services.InWriteQueueAsync(
            () => services.Orchestrator.AddToWorkAsync(projectId, input, ct), ct).ConfigureAwait(false);
        return WorkReply(result);
    }

    static async Task<EngineReply> Pause(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request));
        if (!IsString(input["projectId"], out var projectId) || !IsString(input["megaTaskId"], out var megaTaskId) || !OnlyKeys(input, "projectId", "megaTaskId"))
            throw new RouteFailure(400, "Explicit projectId and megaTaskId required.");
        var result = await services.InWriteQueueAsync(
            () => services.Orchestrator.PauseAfterCurrentAsync(projectId, megaTaskId, ct), ct).ConfigureAwait(false);
        return WorkReply(result, "");
    }

    static async Task<EngineReply> WorkerStop(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request));
        if (!IsString(input["projectId"], out var projectId) || !PositivePid(input["pid"], out var pid) || !OnlyKeys(input, "projectId", "pid"))
            throw new RouteFailure(400, "Invalid data.");
        var result = await services.Orchestrator.StopWorkerAsync(projectId, pid, ct).ConfigureAwait(false);
        if (!result.Ok) throw new RouteFailure(400, result.Reason ?? "");
        return Ok(new JsonObject { ["ok"] = true, ["snapshot"] = JsonSerializer.SerializeToNode(result.Snapshot, Camel) });
    }

    static async Task<EngineReply> Crew(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request));
        if (!IsString(input["projectId"], out var projectId) || input["assignments"] is not JsonObject assignments || !OnlyKeys(input, "projectId", "assignments"))
            throw new RouteFailure(400, "Invalid data.");
        return await services.InWriteQueueAsync(async () =>
        {
            var result = await services.Orchestrator.ChangeCrewAsync(projectId, assignments, ct).ConfigureAwait(false);
            if (result["ok"]?.GetValue<bool>() != true) throw new RouteFailure(400, ReasonOr(result, "Invalid data."));
            var snapshot = JsonSerializer.SerializeToNode(await services.Orchestrator.TickAsync(cancellationToken: ct).ConfigureAwait(false), Camel) as JsonObject ?? new JsonObject();
            snapshot["message"] = result["text"]?.DeepClone();
            return Ok(snapshot);
        }, ct).ConfigureAwait(false);
    }

    static EngineReply WorkReply(OrchestratorWorkResult result, string fallback = "Invalid data.")
    {
        if (result.Details is JsonObject details && details["requiresConfirmation"]?.GetValue<bool>() == true)
            return Ok(details, 409);
        if (!result.Ok) throw new RouteFailure(400, string.IsNullOrEmpty(result.Reason) ? fallback : result.Reason!);
        if (result.Snapshot is null) throw new InvalidOperationException(Strings.T("The work snapshot is missing."));
        return TickReply(result.Snapshot);
    }

    static void SupersedeRunning(JsonObject notebook, string projectId)
    {
        if (notebook["schema"] is JsonValue schema && schema.TryGetValue<int>(out var number) && number == 2)
        {
            if (notebook["projects"] is JsonArray projects)
                foreach (var item in projects.OfType<JsonObject>())
                    if (Text(item["project"]?["id"]) == projectId) SupersedeTasks(item);
            return;
        }
        SupersedeTasks(notebook);
    }

    static void SupersedeTasks(JsonObject item)
    {
        if (item["tasks"] is not JsonArray tasks) return;
        foreach (var task in tasks.OfType<JsonObject>())
            if (Text(task["status"]) == "running") task["status"] = "superseded";
    }

    static Task SaveNotebookAsync(IEngineServices services, JsonObject notebook, CancellationToken ct = default)
        => NotebookFile.WritePlanAsync(services.PlanFile, notebook, ct);

    static bool IsStopOrAbort(string path)
        => path.EndsWith("/stop", StringComparison.Ordinal)
           || path.EndsWith("/abort", StringComparison.Ordinal)
           || path.Contains("/stop/", StringComparison.Ordinal)
           || path.Contains("/abort/", StringComparison.Ordinal);

    static bool PositivePid(JsonNode? node, out int pid)
    {
        pid = 0;
        if (node is not JsonValue value || !value.TryGetValue<double>(out var number)) return false;
        if (double.IsNaN(number) || double.IsInfinity(number) || number != Math.Truncate(number)) return false;
        if (number <= 0 || number > int.MaxValue) return false;
        pid = (int)number;
        return true;
    }

    static async Task<EngineReply> Propose(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        await services.WaitStartupAsync(waitModels: true, waitLegacy: true, ct).ConfigureAwait(false);
        await services.SyncAccountsAsync(ct).ConfigureAwait(false);
        if (services.RefreshModelsEnabled && services.ProviderModels is not null)
            await services.ProviderModels.RefreshAsync(false).ConfigureAwait(false);
        var input = RequireObject(ReadJson(request, Mebibyte), "Invalid MegaTask proposal.");
        if (!ProposalShape(input, out var kind)) throw new RouteFailure(400, "Invalid MegaTask proposal.");
        var projectId = Text(input["projectId"]);
        return await services.InWriteQueueAsync(async () =>
        {
            var notebook = await ReadNotebookAsync(services, ct).ConfigureAwait(false);
            var item = ProjectsOf(notebook).FirstOrDefault(project => Text(project["project"]?["id"]) == projectId);
            if (item is null) throw new RouteFailure(404, "Project not found.");
            if (item["tasks"] is JsonArray existing && existing.OfType<JsonObject>().Any(task => Text(task["status"]) == "running"))
                throw new RouteFailure(409, "Finish or cancel the current task before proposing another MegaTask.");
            // The typed snapshot's models list is store["models"], which stays empty until a catalog is copied there.
            // JavaScript checks snapshot().models, and that list is the team roster. Roster(projectId) is that roster.
            var models = await services.Orchestrator.WithTeamAsync(projectId, () => Task.FromResult(services.Orchestrator.Roster(projectId))).ConfigureAwait(false);
            var subs = (JsonArray)input["subTasks"]!;
            for (var index = 0; index < subs.Count; index++)
            {
                if (subs[index] is not JsonObject sub || !SubTaskShape(sub, index, models))
                    throw new RouteFailure(400, "Invalid SubTask or dependency.");
            }
            var revisionId = item["revisions"] is JsonArray revisions && revisions.Count > 0 ? revisions[^1]?["id"]?.DeepClone() : null;
            var updated = Plan.CreateTask(item, new JsonObject { ["title"] = Text(input["title"]), ["detail"] = Text(input["goal"]), ["revision_id"] = revisionId });
            var created = updated["tasks"]!.AsArray()[^1] as JsonObject ?? throw new InvalidOperationException(Strings.T("The task was not saved."));
            created["executionVersion"] = 2;
            created["kind"] = kind;
            created["proposedSubTasks"] = subs.DeepClone();
            await SaveNotebookAsync(services, ReplaceProject(notebook, item, updated), ct).ConfigureAwait(false);
            var tick = await services.Orchestrator.TickAsync(cancellationToken: ct).ConfigureAwait(false);
            return Ok(new JsonObject { ["ok"] = true, ["snapshot"] = JsonSerializer.SerializeToNode(tick, Camel) }, 201);
        }, ct).ConfigureAwait(false);
    }

    static bool ProposalShape(JsonObject input, out string kind)
    {
        kind = "implementation";
        if (!OnlyKeys(input, "projectId", "title", "goal", "kind", "subTasks")) return false;
        if (!IsString(input["projectId"], out _) || !IsString(input["title"], out var title) || title.Trim().Length == 0) return false;
        if (!IsString(input["goal"], out var goal) || goal.Trim().Length == 0) return false;
        if (input.ContainsKey("kind") && input["kind"] is not null)
        {
            if (!IsString(input["kind"], out var text)) return false;
            if (text.Length > 0) kind = text;
        }
        if (kind is not ("implementation" or "audit" or "research")) return false;
        return input["subTasks"] is JsonArray subs && subs.Count is >= 1 and <= 50;
    }

    static bool SubTaskShape(JsonObject sub, int index, JsonArray models)
    {
        if (!OnlyKeys(sub, "title", "detail", "assignedModelId", "dependsOn", "type")) return false;
        if (!IsString(sub["title"], out var title) || title.Trim().Length == 0 || !IsString(sub["detail"], out _)) return false;
        if (!IsString(sub["assignedModelId"], out var modelId) || !RosterAllows(models, modelId)) return false;
        if (sub.ContainsKey("dependsOn") && !DependsOnEarlier(sub["dependsOn"], index)) return false;
        if (!sub.ContainsKey("type") || sub["type"] is null) return !sub.ContainsKey("type");
        return IsString(sub["type"], out var type) && type is "IMPLEMENTATION" or "RESEARCH" or "AUDIT";
    }

    static bool DependsOnEarlier(JsonNode? node, int index)
    {
        if (node is not JsonArray parents) return false;
        foreach (var parent in parents)
        {
            if (!JsInteger(parent, out var at) || at < 0 || at >= index) return false;
        }
        return true;
    }

    static bool RosterAllows(JsonArray models, string modelId)
    {
        foreach (var model in models.OfType<JsonObject>())
        {
            if (Text(model["id"]) != modelId) continue;
            if (model["enabled"] is not JsonValue enabled || !enabled.TryGetValue<bool>(out var on) || !on) continue;
            if (model["available"] is JsonValue available && available.TryGetValue<bool>(out var present) && !present) continue;
            return true;
        }
        return false;
    }

    static JsonObject ReplaceProject(JsonObject notebook, JsonObject item, JsonObject updated)
    {
        if (notebook["projects"] is JsonArray projects)
            for (var i = 0; i < projects.Count; i++)
                if (ReferenceEquals(projects[i], item)) { projects[i] = updated; return notebook; }
        return updated;
    }

    static async Task<EngineReply> ResearchPropose(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var parsed = ReadJson(request);
        if (parsed is not null and not JsonObject) throw new RouteFailure(400, "Invalid research dispatch action.");
        var action = parsed as JsonObject ?? new JsonObject();
        action["type"] = "dispatch_research";
        var result = await services.InWriteQueueAsync(
            () => services.Orchestrator.DispatchResearchAsync(action, cancellationToken: ct), ct).ConfigureAwait(false);
        if (result["ok"]?.GetValue<bool>() != true) throw new RouteFailure(400, Text(result["reason"]));
        return Ok(result, 201);
    }

    static async Task<EngineReply> ProjectExportRoute(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var projectId = query.Get("projectId") ?? "";
        var notebook = await ReadNotebookAsync(services, ct).ConfigureAwait(false);
        var project = ProjectsOf(notebook).FirstOrDefault(item => Text(item["project"]?["id"]) == projectId);
        if (project is null) throw new RouteFailure(404, "Project not found.");
        var snapshot = await services.Orchestrator.SnapshotAsync(projectId, ct).ConfigureAwait(false);
        var bundle = ProjectExport.ExportProject(project, services.Orchestrator.ExecutionView(projectId), ExportSettings(snapshot));
        return new EngineReply(200, bundle.ToJsonString(Pretty) + "\n");
    }

    // The C# snapshot has models, and no providers list. Policy maps stay empty rather than invented rows.
    static JsonObject ExportSettings(OrchestratorStateSnapshot snapshot)
    {
        var node = JsonSerializer.SerializeToNode(snapshot, Camel) as JsonObject ?? new JsonObject();
        var enabled = new JsonObject();
        if (node["models"] is JsonArray models)
            foreach (var model in models.OfType<JsonObject>())
                if (Text(model["id"]) is { Length: > 0 } id && model["enabled"] is JsonValue flag && flag.TryGetValue<bool>(out var on))
                    enabled[id] = on;
        return new JsonObject
        {
            ["mode"] = node["mode"]?.DeepClone(),
            ["orchestratorId"] = node["orchestratorId"]?.DeepClone(),
            ["providerPolicies"] = new JsonObject(),
            ["modelPolicies"] = new JsonObject(),
            ["modelRoles"] = new JsonObject(),
            ["enabled"] = enabled,
            ["providerEnabled"] = new JsonObject()
        };
    }

    static async Task<EngineReply> ProjectImport(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request, 4 * Mebibyte, "Export is too large."));
        if (!IsString(input["version"], out var version) || !input.ContainsKey("bundle") || !OnlyKeys(input, "version", "bundle", "folder", "github"))
            throw new RouteFailure(400, "Invalid data.");
        return await services.InWriteQueueAsync(async () =>
        {
            var current = await ReadNotebookAsync(services, ct).ConfigureAwait(false);
            if (!string.Equals(version, NotebookVersion(current), StringComparison.Ordinal))
                throw new RouteFailure(409, "The plan has changed. Reload the page before saving.");
            if (input["bundle"] is not JsonObject bundle) throw new RouteFailure(400, "Import a Planwharf project export (schema 1).");
            JsonObject imported;
            try
            {
                var place = new JsonObject();
                if (input.ContainsKey("folder")) place["folder"] = input["folder"]?.DeepClone();
                if (input.ContainsKey("github")) place["github"] = input["github"]?.DeepClone();
                imported = ProjectExport.ImportProject(current, bundle, place);
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException)
            {
                throw new RouteFailure(400, error.Message);
            }
            var folder = Text(imported["project"]?["project"]?["folder"]);
            if (folder.Length > 0 && !Directory.Exists(folder)) throw new RouteFailure(400, "Folder not found.");
            if (imported["notebook"] is not JsonObject notebook || !Plan.Validate(notebook))
                throw new RouteFailure(400, "The updated notebook is invalid.");
            await SaveNotebookAsync(services, notebook, ct).ConfigureAwait(false);
            var projectId = Text(imported["project"]?["project"]?["id"]);
            services.Orchestrator.RestoreImported(projectId, imported["execution"]);
            return Ok(new JsonObject
            {
                ["plan"] = notebook.DeepClone(),
                ["version"] = NotebookVersion(notebook),
                ["projectId"] = projectId,
                ["continue"] = imported["continue"]?.DeepClone()
            }, 201);
        }, ct).ConfigureAwait(false);
    }

    internal static string NotebookVersion(JsonNode? plan) => NotebookFile.PlanVersion(plan);

    static async Task<EngineReply> ProjectHome(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request, Mebibyte));
        var projectId = IsString(input["projectId"], out var id) ? id : "";
        var notebook = await ReadNotebookAsync(services, ct).ConfigureAwait(false);
        var project = ProjectsOf(notebook).FirstOrDefault(item => Text(item["project"]?["id"]) == projectId);
        if (project is null) throw new RouteFailure(404, "Project not found.");
        var baseline = input["baseline"];
        if (baseline is not null && baseline.GetValueKind() == JsonValueKind.Null) baseline = null;
        if (baseline is not null && !BaselineOk(baseline)) throw new RouteFailure(400, "Invalid visit baseline.");
        var snapshot = JsonSerializer.SerializeToNode(await services.Orchestrator.SnapshotAsync(projectId, ct).ConfigureAwait(false), Camel) as JsonObject ?? new JsonObject();
        var home = await services.Orchestrator.HomeAsync(project, snapshot, baseline).ConfigureAwait(false);
        if (IsBool(input["visit"], out var visit) && visit)
        {
            var current = home["current"]?.DeepClone();
            await services.InWriteQueueAsync(async () =>
            {
                await WriteVisitAsync(services, projectId, current, ct).ConfigureAwait(false);
                return 0;
            }, ct).ConfigureAwait(false);
        }
        return Ok(home);
    }

    static bool BaselineOk(JsonNode baseline)
    {
        if (baseline is not JsonObject visit || visit["revisionIds"] is not JsonArray ids) return false;
        foreach (var revisionId in ids)
            if (!SafeIntegerNode(revisionId)) return false;
        if (visit["git"] is JsonObject git && git["head"] is not null && git["head"]!.ToJsonString() != "\"\"" && git["head"]!.ToJsonString() != "null")
        {
            if (!IsString(git["head"], out var head) || !GitHead.IsMatch(head)) return false;
        }
        return true;
    }

    static async Task WriteVisitAsync(IEngineServices services, string projectId, JsonNode? current, CancellationToken ct)
    {
        var latest = await ReadNotebookAsync(services, ct).ConfigureAwait(false);
        var target = ProjectsOf(latest).FirstOrDefault(item => Text(item["project"]?["id"]) == projectId);
        if (target is null) throw new RouteFailure(404, "Project not found.");
        var home = target["home"] is JsonObject existing ? (JsonObject)existing.DeepClone() : new JsonObject { ["notes"] = new JsonArray() };
        home["lastVisit"] = current;
        target["home"] = home;
        await SaveNotebookAsync(services, latest, ct).ConfigureAwait(false);
    }

    static bool SafeIntegerNode(JsonNode? node)
    {
        if (node is not JsonValue value || !value.TryGetValue<double>(out var number)) return false;
        if (double.IsNaN(number) || double.IsInfinity(number) || number != Math.Truncate(number)) return false;
        return Math.Abs(number) <= 9007199254740991d;
    }

    static bool JsInteger(JsonNode? node, out int number)
    {
        number = 0;
        if (node is not JsonValue value || !value.TryGetValue<double>(out var parsed)) return false;
        if (double.IsNaN(parsed) || double.IsInfinity(parsed) || parsed != Math.Truncate(parsed)) return false;
        if (parsed < int.MinValue || parsed > int.MaxValue) return false;
        number = (int)parsed;
        return true;
    }

    static readonly System.Text.RegularExpressions.Regex GitHead = new(
        "^[a-f0-9]{40,64}$",
        System.Text.RegularExpressions.RegexOptions.ECMAScript | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    static JsonObject ReadNotebook(IEngineServices services)
    {
        if (NotebookFile.ReadPlan(services.PlanFile, services.AppRoot) is not JsonObject notebook)
            throw new InvalidOperationException(Strings.T("The plan file is invalid."));
        return notebook;
    }

    static async Task<JsonObject> ReadNotebookAsync(IEngineServices services, CancellationToken ct = default)
    {
        if (await NotebookFile.ReadPlanAsync(services.PlanFile, services.AppRoot, ct).ConfigureAwait(false) is not JsonObject notebook)
            throw new InvalidOperationException(Strings.T("The plan file is invalid."));
        return notebook;
    }

    static IEnumerable<JsonObject> ProjectsOf(JsonObject notebook)
    {
        if (notebook["schema"] is JsonValue schema && schema.TryGetValue<int>(out var number) && number == 2)
        {
            if (notebook["projects"] is JsonArray projects)
                foreach (var item in projects)
                    if (item is JsonObject project) yield return project;
            yield break;
        }
        yield return notebook;
    }

    static bool JsSafeInt(string text, out int number)
    {
        number = 0;
        if (text.Length == 0) return true;
        const NumberStyles style = NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite
            | NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;
        if (!double.TryParse(text, style, CultureInfo.InvariantCulture, out var value)) return false;
        if (double.IsNaN(value) || double.IsInfinity(value) || value != Math.Truncate(value)) return false;
        if (value < int.MinValue || value > int.MaxValue) return false;
        number = (int)value;
        return true;
    }

    const int DefaultLimit = 65536;
    const int Mebibyte = 1024 * 1024;

    static readonly JsonSerializerOptions Compact = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    static readonly JsonSerializerOptions Camel = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    static readonly JsonSerializerOptions Pretty = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
        NewLine = "\n"
    };

    static readonly System.Text.RegularExpressions.Regex ChatSessionPattern = new(
        @"^[\w-]{1,100}$",
        System.Text.RegularExpressions.RegexOptions.ECMAScript | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    static EngineReply Error(int status, string message)
        => new(status, new JsonObject { ["error"] = Strings.T(message) }.ToJsonString(Compact));

    static EngineReply Ok(JsonNode body, int status = 200) => new(status, body.ToJsonString(Compact));

    static EngineReply TickReply(OrchestratorStateSnapshot snapshot)
        => Ok(JsonSerializer.SerializeToNode(snapshot, Camel)!);

    static EngineReply SnapshotReply(OrchestratorStateSnapshot snapshot, IEngineServices services)
    {
        var node = JsonSerializer.SerializeToNode(snapshot, Camel) as JsonObject ?? new JsonObject();
        if (services.ProviderModels is not null) node["providerModels"] = services.ProviderModels.Snapshot();
        node["modelsChecking"] = services.ModelsChecking;
        return Ok(node);
    }

    static bool ChatSessionAllowed(JsonObject input)
    {
        // Missing is allowed. A present value, including null, must be a short token.
        if (!input.ContainsKey("chatSessionId")) return true;
        if (!IsString(input["chatSessionId"], out var session)) return false;
        return ChatSessionPattern.IsMatch(session);
    }

    static string? GrillKind(JsonObject input)
    {
        if (!input.ContainsKey("grillKind") || input["grillKind"] is null) return null;
        return IsString(input["grillKind"], out var kind) ? kind : "";
    }

    static JsonNode? ReadJson(EngineRequest request, int maxBytes = DefaultLimit, string tooLarge = "Revision too large.")
    {
        var text = request.JsonBody ?? "";
        if (Encoding.UTF8.GetByteCount(text) > maxBytes) throw new RouteFailure(413, tooLarge);
        if (text.Length == 0) throw new RouteFailure(400, "Request unreadable.");
        try { return JsonNode.Parse(text); }
        catch (JsonException) { throw new RouteFailure(400, "Request unreadable."); }
    }

    static JsonObject RequireObject(JsonNode? node, string message = "Invalid data.")
        => node as JsonObject ?? throw new RouteFailure(400, message);

    static bool OnlyKeys(JsonObject obj, params string[] allowed)
    {
        foreach (var pair in obj)
        {
            var found = false;
            foreach (var key in allowed)
                if (string.Equals(key, pair.Key, StringComparison.Ordinal)) { found = true; break; }
            if (!found) return false;
        }
        return true;
    }

    static bool IsString(JsonNode? node, out string text)
    {
        if (node is JsonValue value && value.TryGetValue<string>(out var found)) { text = found; return true; }
        text = "";
        return false;
    }

    static bool IsBool(JsonNode? node, out bool flag)
    {
        if (node is JsonValue value && value.TryGetValue<bool>(out flag)) return true;
        flag = false;
        return false;
    }

    static string Text(JsonNode? node) => IsString(node, out var text) ? text : "";

    static string? StringOrNull(JsonObject? obj, string key)
        => obj is not null && IsString(obj[key], out var text) ? text : null;

    static string ReasonOr(JsonObject result, string fallback)
    {
        var reason = Text(result["reason"]);
        return reason.Length == 0 ? fallback : reason;
    }

    static (string Path, QueryMap Query) Split(string? raw)
    {
        var text = raw ?? "";
        var hash = text.IndexOf('#');
        if (hash >= 0) text = text[..hash];
        var question = text.IndexOf('?');
        var path = question >= 0 ? text[..question] : text;
        var query = question >= 0 ? text[(question + 1)..] : "";
        if (path.Length == 0) path = "/";
        return (path, QueryMap.Parse(query));
    }

    sealed class RouteFailure : Exception
    {
        public int Status { get; }
        public RouteFailure(int status, string message) : base(message) => Status = status;
    }
}

// First value wins, '+' is a space, and a key with an empty value is present. Matches URLSearchParams.
public sealed class QueryMap
{
    readonly List<(string Key, string Value)> _items;

    QueryMap(List<(string Key, string Value)> items) => _items = items;

    public IReadOnlyList<string> Keys
    {
        get
        {
            var keys = new string[_items.Count];
            for (var i = 0; i < _items.Count; i++) keys[i] = _items[i].Key;
            return keys;
        }
    }

    public string? Get(string key)
    {
        foreach (var item in _items)
            if (string.Equals(item.Key, key, StringComparison.Ordinal)) return item.Value;
        return null;
    }

    public bool Has(string key)
    {
        foreach (var item in _items)
            if (string.Equals(item.Key, key, StringComparison.Ordinal)) return true;
        return false;
    }

    public static QueryMap Parse(string query)
    {
        var items = new List<(string, string)>();
        if (query.Length == 0) return new QueryMap(items);
        foreach (var part in query.Split('&'))
        {
            if (part.Length == 0) continue;
            var eq = part.IndexOf('=');
            var rawKey = eq >= 0 ? part[..eq] : part;
            var rawValue = eq >= 0 ? part[(eq + 1)..] : "";
            items.Add((Decode(rawKey), Decode(rawValue)));
        }
        return new QueryMap(items);
    }

    static string Decode(string text)
    {
        var plus = text.Replace('+', ' ');
        try { return Uri.UnescapeDataString(plus); }
        catch (UriFormatException) { return plus; }
    }
}
