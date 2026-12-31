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
                if (path.StartsWith("/api/orchestrator/", StringComparison.Ordinal)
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
        catch (Exception error)
        {
            // The reply stays the generic one, as server.cjs; the diary keeps what really failed.
            // The whole trace of Planwharf's own frames: the first line alone (System.Text.Json) did not say where.
            var frames = (error.ToString().Split('\n'))
                .Select(line => line.Trim())
                .Where(line => line.StartsWith("at Planwharf.", StringComparison.Ordinal) || line.StartsWith("---> ", StringComparison.Ordinal))
                .Take(12);
            var trace = string.Join(" | ", frames);
            // The same failure repeats every two seconds: its trace is written once, then a short line.
            var first = FailuresSeen.TryAdd(error.GetType().Name + error.Message + trace, 0);
            Planwharf.Engine.Diary.Log($"route {request.Method} {request.Path} failed: {error.GetType().Name}: {error.Message}" + (first ? " | " + trace : " (same trace as before)"));
            return Error(500, "Failed to read or save file. No revision was added.");
        }
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> FailuresSeen = new();
    internal static IReadOnlyDictionary<string, RouteHandler> Table => Routes;

    static readonly Dictionary<string, RouteHandler> Routes = Build();

    // Implemented by EngineRoutes.Team.cs, EngineRoutes.Projects.cs, EngineRoutes.PullRequests.cs, EngineRoutes.App.cs and EngineRoutes.Logs.cs.
    static partial void AddTeamRoutes(IDictionary<string, RouteHandler> table);
    static partial void AddProjectRoutes(IDictionary<string, RouteHandler> table);
    static partial void AddPullRequestRoutes(IDictionary<string, RouteHandler> table);
    static partial void AddAppRoutes(IDictionary<string, RouteHandler> table);
    static partial void AddLogsRoutes(IDictionary<string, RouteHandler> table);

    static Dictionary<string, RouteHandler> Build()
    {
        var table = new Dictionary<string, RouteHandler>(StringComparer.Ordinal);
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
        table["POST /api/orchestrator/goal-split/whole"] = DoWholeGoal;
        table["POST /api/orchestrator/reset"] = Reset;
        table["POST /api/orchestrator/add-to-work"] = AddToWork;
        table["POST /api/orchestrator/pause"] = Pause;
        table["POST /api/orchestrator/worker/stop"] = WorkerStop;
        table["POST /api/orchestrator/crew"] = Crew;
        table["POST /api/orchestrator/propose"] = Propose;
        table["POST /api/orchestrator/research/propose"] = ResearchPropose;
        table["POST /api/orchestrator/research/approve"] = (request, services, query, ct) => ResearchAction("approve", request, services, ct);
        table["POST /api/orchestrator/research/stop"] = (request, services, query, ct) => ResearchAction("stop", request, services, ct);
        table["POST /api/orchestrator/research/resume"] = (request, services, query, ct) => ResearchAction("resume", request, services, ct);
        table["GET /api/project-export"] = ProjectExportRoute;
        table["POST /api/project-import"] = ProjectImport;
        table["POST /api/project-home"] = ProjectHome;
        AddTeamRoutes(table);
        AddProjectRoutes(table);
        AddRepositoryRoutes(table);
        AddPullRequestRoutes(table);
        AddAppRoutes(table);
        AddLogsRoutes(table);
        return table;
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
        if (!body.ContainsKey("all"))
            body["all"] = new JsonArray((body["open"] as JsonArray ?? []).Concat(body["answered"] as JsonArray ?? [])
                .Select(item => item?.DeepClone()).ToArray());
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

    static int _snapshotsLogged;
    static async Task<EngineReply> OrchestratorSnapshot(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var team = query.Get("team");
        if (string.IsNullOrEmpty(team)) team = null;
        var readOnly = query.Get("readOnly") == "1";
        var quickRead = readOnly && services.ModelsChecking;
        // The diary follows the first snapshots: the owner's first C# start never answered one (3 December 2026).
        var diary = Interlocked.Increment(ref _snapshotsLogged) <= 3;
        void Step(string text) { if (diary) Planwharf.Engine.Diary.Log("snapshot: " + text); }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Step("waiting for the start" + (readOnly ? " (read only)" : ""));
        await services.WaitStartupAsync(!quickRead, waitLegacy: true, ct).ConfigureAwait(false);
        Step("start finished; checking accounts");
        if (!quickRead)
            await services.SyncAccountsAsync(ct).ConfigureAwait(false);
        Step(readOnly ? "accounts checked; reading" : "accounts checked; waiting for the writer");
        var ready = clock.ElapsedMilliseconds;
        var orchestra = services.Orchestrator;
        Task<OrchestratorStateSnapshot> Take() => team is null
            ? (readOnly ? orchestra.SnapshotAsync(cancellationToken: ct) : orchestra.TickAsync(cancellationToken: ct))
            : orchestra.WithTeamAsync(team, () => readOnly ? orchestra.SnapshotAsync(cancellationToken: ct) : orchestra.TickAsync(cancellationToken: ct));
        var snapshot = readOnly
            ? await Take().ConfigureAwait(false)
            : await services.InWriteQueueAsync(Take, ct).ConfigureAwait(false);
        var taken = clock.ElapsedMilliseconds;
        var reply = SnapshotReply(snapshot, services, team);
        // Which part of a slow answer took the time.
        if (clock.ElapsedMilliseconds > 10000)
            Planwharf.Engine.Diary.Log($"slow {(readOnly ? "reading" : "tick")}: accounts {ready} ms, state {taken - ready} ms, answer {clock.ElapsedMilliseconds - taken} ms, {(reply.Body?.Length ?? 0) / 1024} KB{LargestParts(reply.Body)}");
        return reply;
    }

    // What a slow answer is made of, so the diary shows what to leave out of it.
    internal static string LargestParts(string? body)
    {
        try
        {
            using var parsed = JsonDocument.Parse(body ?? "{}");
            return " (largest: " + string.Join(", ", parsed.RootElement.EnumerateObject().Select(part => (part.Name, Size: part.Value.GetRawText().Length))
                .OrderByDescending(part => part.Size).Take(4).Select(part => $"{part.Name} {part.Size / 1024} KB")) + ")";
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException) { return ""; }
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
        var snapshot = BuildOrderedSnapshot(await services.Orchestrator.SnapshotAsync(StringOrNull(input, "projectId"), ct).ConfigureAwait(false), services, StringOrNull(input, "projectId"));
        var reply = new JsonObject();
        foreach (var pair in asked)
        {
            if (pair.Key == "order") reply["snapshot"] = snapshot;
            reply[pair.Key] = pair.Value?.DeepClone();
        }
        return Ok(reply);
    }

    static async Task<EngineReply> AskCancel(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = ReadJson(request) as JsonObject;
        var projectId = input is not null && IsString(input["projectId"], out var id) ? id : null;
        var reply = await services.Orchestrator.AbortAskAsync(projectId).ConfigureAwait(false);
        reply["snapshot"] = BuildOrderedSnapshot(await services.Orchestrator.TickAsync(cancellationToken: ct).ConfigureAwait(false), services);
        return Ok(reply);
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
        return Ok(new JsonObject
        {
            ["projectId"] = page.ProjectId,
            ["sessions"] = UnwrapList(page.Sessions.Select(session => (session.Raw, (JsonNode?)null))),
            ["total"] = page.Total,
            ["offset"] = page.Offset,
            ["limit"] = page.Limit
        });
    }

    static async Task<EngineReply> Repository(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var projectId = query.Get("projectId") ?? "";
        var options = query.Get("refresh") == "1" ? new RepositoryInspectOptions(true) : null;
        var result = await services.Orchestrator.InspectRepositoryAsync(projectId, options, ct).ConfigureAwait(false);
        if (!result.Ok) throw new RouteFailure(400, result.Reason ?? "");
        var snapshot = await services.Orchestrator.SnapshotAsync(projectId, ct).ConfigureAwait(false);
        var repository = JsonSerializer.SerializeToNode(result.Repository, Camel) as JsonObject ?? new JsonObject();
        if (string.IsNullOrEmpty(result.Repository?.Error)) repository.Remove("error");
        return Ok(new JsonObject
        {
            ["ok"] = true,
            ["repository"] = repository,
            ["snapshot"] = BuildOrderedSnapshot(snapshot, services)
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
            return TickReply(await services.Orchestrator.TickAsync(projectId, ct).ConfigureAwait(false), services);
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
            return TickReply(await services.Orchestrator.TickAsync(projectId, ct).ConfigureAwait(false), services);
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
        return TickReply(await services.Orchestrator.SnapshotAsync(projectId, ct).ConfigureAwait(false), services);
    }

    static async Task<EngineReply> Mode(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        // server.cjs does not put this route on the notebook queue. SetModeAsync does not tick, so the route ticks after it.
        var input = RequireObject(ReadJson(request));
        if (!IsString(input["mode"], out var mode) || mode is not ("auto" or "manual") || !OnlyKeys(input, "mode"))
            throw new RouteFailure(400, "Invalid data.");
        await services.Orchestrator.SetModeAsync(mode).ConfigureAwait(false);
        return TickReply(await services.Orchestrator.TickAsync(cancellationToken: ct).ConfigureAwait(false), services);
    }

    static async Task<EngineReply> Stop(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request));
        if (!IsString(input["projectId"], out var projectId) || !OnlyKeys(input, "projectId", "megaTaskId"))
            throw new RouteFailure(400, "Invalid data.");
        var result = await services.InWriteQueueAsync(
            () => services.Orchestrator.StopAsync(projectId, StringOrNull(input, "megaTaskId"), ct), ct).ConfigureAwait(false);
        return WorkReply(result, services);
    }

    static async Task<EngineReply> Resume(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request));
        if (!IsString(input["projectId"], out var projectId) || !OnlyKeys(input, "projectId", "megaTaskId", "checkpointId", "confirmChanges", "assignments")
            || input.ContainsKey("confirmChanges") && !IsBool(input["confirmChanges"], out _))
            throw new RouteFailure(400, "Invalid data.");
        var result = await services.InWriteQueueAsync(
            () => services.Orchestrator.ResumeAsync(projectId, input, ct), ct).ConfigureAwait(false);
        return WorkReply(result, services);
    }

    static async Task<EngineReply> Approve(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request));
        if (!IsString(input["projectId"], out var projectId) || !OnlyKeys(input, "projectId", "megaTaskId"))
            throw new RouteFailure(400, "Invalid data.");
        var result = await services.InWriteQueueAsync(
            () => services.Orchestrator.ApproveAsync(projectId, StringOrNull(input, "megaTaskId"), cancellationToken: ct), ct).ConfigureAwait(false);
        return WorkReply(result, services);
    }

    static async Task<EngineReply> DoWholeGoal(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request));
        if (!IsString(input["projectId"], out var projectId) || !IsString(input["goalId"], out var goalId)
            || !IsString(input["taskId"], out var taskId) || string.IsNullOrWhiteSpace(projectId)
            || string.IsNullOrWhiteSpace(goalId) || string.IsNullOrWhiteSpace(taskId)
            || !OnlyKeys(input, "projectId", "goalId", "taskId"))
            throw new RouteFailure(400, "Invalid data.");
        var result = await services.InWriteQueueAsync(
            () => services.Orchestrator.DoWholeGoalAsync(projectId, goalId, taskId, ct), ct).ConfigureAwait(false);
        return WorkReply(result, services);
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
        return WorkReply(result, services);
    }

    static async Task<EngineReply> AddToWork(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request));
        if (!IsString(input["projectId"], out var projectId) || !OnlyKeys(input, "projectId", "addition", "detail", "title", "files", "modelId"))
            throw new RouteFailure(400, "Invalid data.");
        var result = await services.InWriteQueueAsync(
            () => services.Orchestrator.AddToWorkAsync(projectId, input, ct), ct).ConfigureAwait(false);
        return WorkReply(result, services);
    }

    static async Task<EngineReply> Pause(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request));
        if (!IsString(input["projectId"], out var projectId) || !IsString(input["megaTaskId"], out var megaTaskId) || !OnlyKeys(input, "projectId", "megaTaskId"))
            throw new RouteFailure(400, "Explicit projectId and megaTaskId required.");
        var result = await services.InWriteQueueAsync(
            () => services.Orchestrator.PauseAfterCurrentAsync(projectId, megaTaskId, ct), ct).ConfigureAwait(false);
        return WorkReply(result, services, "");
    }

    static async Task<EngineReply> WorkerStop(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request));
        if (!IsString(input["projectId"], out var projectId) || !PositivePid(input["pid"], out var pid) || !OnlyKeys(input, "projectId", "pid"))
            throw new RouteFailure(400, "Invalid data.");
        var result = await services.Orchestrator.StopWorkerAsync(projectId, pid, ct).ConfigureAwait(false);
        if (!result.Ok) throw new RouteFailure(400, result.Reason ?? "");
        return Ok(new JsonObject { ["ok"] = true, ["snapshot"] = result.Snapshot is null ? null : BuildOrderedSnapshot(result.Snapshot, services) });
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
            var snapshot = BuildOrderedSnapshot(await services.Orchestrator.TickAsync(cancellationToken: ct).ConfigureAwait(false), services);
            snapshot["message"] = result["text"]?.DeepClone();
            return Ok(snapshot);
        }, ct).ConfigureAwait(false);
    }

    static EngineReply WorkReply(OrchestratorWorkResult result, IEngineServices services, string fallback = "Invalid data.")
    {
        if (result.Details is JsonObject details && details["requiresConfirmation"]?.GetValue<bool>() == true)
            return Ok(details, 409);
        if (!result.Ok) throw new RouteFailure(400, string.IsNullOrEmpty(result.Reason) ? fallback : result.Reason!);
        if (result.Snapshot is null) throw new InvalidOperationException(Strings.T("The work snapshot is missing."));
        return TickReply(result.Snapshot, services);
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
        => services.SaveNotebookAsync(notebook, ct);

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
            return Ok(new JsonObject { ["ok"] = true, ["snapshot"] = BuildOrderedSnapshot(tick, services) }, 201);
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

    static async Task<EngineReply> ResearchAction(string action, EngineRequest request, IEngineServices services, CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request), "Invalid research job ID.");
        if (!IsString(input["id"], out var id)
            || !OnlyKeys(input, "id", "projectId", "megaTaskId", "checkpointId", "confirmChanges", "assignments"))
            throw new RouteFailure(400, "Invalid research job ID.");
        var result = await services.InWriteQueueAsync(() => action switch
        {
            "approve" => services.Orchestrator.ApproveResearchAsync(id, input, ct),
            "stop" => services.Orchestrator.StopResearchAsync(id, input, ct),
            _ => services.Orchestrator.ResumeResearchAsync(id, input, ct)
        }, ct).ConfigureAwait(false);
        if (result["requiresConfirmation"]?.GetValue<bool>() == true)
            return Ok(result, 409);
        if (result["ok"]?.GetValue<bool>() != true)
            throw new RouteFailure(400, ReasonOr(result, "Invalid research job ID."));
        return Ok(result);
    }

    static async Task<EngineReply> ProjectExportRoute(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var projectId = query.Get("projectId") ?? "";
        var notebook = await ReadNotebookAsync(services, ct).ConfigureAwait(false);
        var project = ProjectsOf(notebook).FirstOrDefault(item => Text(item["project"]?["id"]) == projectId);
        if (project is null) throw new RouteFailure(404, "Project not found.");
        var snapshot = await services.Orchestrator.SnapshotAsync(projectId, ct).ConfigureAwait(false);
        var exportSnapshot = BuildOrderedSnapshot(snapshot, services);
        var bundle = ProjectExport.ExportProject(project, services.Orchestrator.ExecutionView(projectId),
            ExportSettings(snapshot with { OrchestratorId = StringOrNull(exportSnapshot, "orchestratorId") }, exportSnapshot["models"]!.AsArray()));
        return new EngineReply(200, bundle.ToJsonString(Pretty) + "\n");
    }

    static JsonObject ExportSettings(OrchestratorStateSnapshot snapshot, JsonArray roster)
    {
        var providerPolicies = new JsonObject();
        var providerEnabled = new JsonObject();
        foreach (var provider in snapshot.Providers)
        {
            var id = Text(provider["id"]);
            if (id.Length == 0) continue;
            providerPolicies[id] = ProviderPolicy.ValidateProviderPolicy(provider["policy"] ?? new JsonObject());
            providerEnabled[id] = provider["enabled"] is JsonValue flag && flag.TryGetValue<bool>(out var providerIsEnabled) ? providerIsEnabled : true;
        }

        var modelPolicies = new JsonObject();
        var modelRoles = new JsonObject();
        var enabled = new JsonObject();
        foreach (var raw in roster.OfType<JsonObject>())
        {
            var id = Text(raw["id"]);
            if (id.Length == 0) continue;
            modelPolicies[id] = raw["policy"]?.DeepClone();
            modelRoles[id] = raw["roles"]?.DeepClone();
            enabled[id] = raw["enabled"]?.DeepClone();
        }
        return new JsonObject
        {
            ["mode"] = snapshot.Mode,
            ["orchestratorId"] = snapshot.OrchestratorId,
            ["providerPolicies"] = providerPolicies,
            ["modelPolicies"] = modelPolicies,
            ["modelRoles"] = modelRoles,
            ["enabled"] = enabled,
            ["providerEnabled"] = providerEnabled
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

    static EngineReply TickReply(OrchestratorStateSnapshot snapshot, IEngineServices services, string? team = null)
        => Ok(BuildOrderedSnapshot(snapshot, services, team));

    static EngineReply SnapshotReply(OrchestratorStateSnapshot snapshot, IEngineServices services, string? team = null)
    {
        var node = BuildOrderedSnapshot(snapshot, services, team);
        if (services.ProviderModels is not null) node["providerModels"] = services.ProviderModels.Snapshot();
        node["modelsChecking"] = services.ModelsChecking;
        return Ok(node);
    }

    internal static JsonObject BuildOrderedSnapshot(OrchestratorStateSnapshot snapshot, IEngineServices services, string? team = null)
    {
        // The stored work is copied once, below.
        var work = services.Orchestrator.Store["execution"] as JsonObject;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var raw = JsonSerializer.SerializeToNode(work is null ? snapshot : snapshot with { Execution = null }, Camel) as JsonObject ?? new JsonObject();
        var scope = !string.IsNullOrEmpty(team) ? team : snapshot.TeamProjectId;
        var copied = clock.ElapsedMilliseconds;
        var (builtRoster, leadModel, leadId, leadLabels) = services.Orchestrator.ReadTogether(null, () =>
        {
            var (roster, lead, id) = services.Orchestrator.WithTeam(scope, () =>
                (services.Orchestrator.Roster(scope), services.Orchestrator.LeadModel(), services.Orchestrator.LeadId()));
            var labels = new Dictionary<string, string>(StringComparer.Ordinal);
            var team = new Lazy<IReadOnlyList<JsonObject>>(() => services.Orchestrator.RosterRows());
            foreach (var project in snapshot.Projects) labels[project.Id] = services.Orchestrator.ProjectLeadLabel(project.Id, lead, () => team.Value);
            return (roster, lead, id, labels);
        });
        var asked = clock.ElapsedMilliseconds;
        var modelsNode = builtRoster.Count > 0
            ? (JsonArray)builtRoster.DeepClone()
            : UnwrapList(snapshot.Models.Select(m => (m.Raw, (JsonNode?)null)), raw["models"] as JsonArray);
        var actualLeadId = builtRoster.Count > 0 ? StringOrNull(leadModel, "id") : snapshot.OrchestratorId;
        var selectedLeadId = builtRoster.Count > 0 ? leadId : snapshot.SelectedOrchestratorId;
        var actualLeadLabel = builtRoster.Count > 0
            ? (StringOrNull(leadModel, "label") ?? OrchestratorState.OrchestratorDefaultName)
            : snapshot.OrchestratorLabel;
        var orchestratorsNode = builtRoster.Count > 0
            ? BuildOrchestrators(builtRoster)
            : UnwrapOrchestrators(snapshot.Orchestrators);

        var ordered = new JsonObject();
        foreach (var kv in raw)
        {
            if (kv.Key is "plans" or "providers" or "aiUsage" or "stepOutcomes" or "leadOrder" or "leadBackups" or "leadBackupsAtLimit")
                continue;
            ordered[kv.Key] = kv.Key switch
            {
                "sessions" => UnwrapList(snapshot.Sessions.Select(s => (s.Raw, (JsonNode?)new JsonObject { ["id"] = s.Id, ["startedAt"] = s.StartedAt }))),
                "workerHistory" => UnwrapList(snapshot.WorkerHistory.Select(h => (h.Raw, (JsonNode?)null)), kv.Value as JsonArray),
                "execution" => work is null ? kv.Value?.DeepClone() : WorkCopy(work),
                "autoDecide" => services.Orchestrator.Store["autoDecide"]?.DeepClone() ?? kv.Value?.DeepClone(),
                "decisionsInbox" => UnwrapDecisions(snapshot.DecisionsInbox, kv.Value as JsonObject),
                "autonomy" => UnwrapMap(snapshot.Autonomy.Select(p => (p.Key, p.Value.Raw)), kv.Value as JsonObject),
                "models" => modelsNode,
                "asks" => UnwrapList(snapshot.Asks.Select(a => (a.Raw, (JsonNode?)null)), kv.Value as JsonArray),
                "thinking" => snapshot.Thinking.Count == 0 ? null : kv.Value?.DeepClone(),
                "projectTools" => UnwrapToolMap(snapshot.ProjectTools),
                "projectToolSettings" => UnwrapToolMap(snapshot.ProjectToolSettings),
                "orchestratorId" => actualLeadId is null ? null : JsonValue.Create(actualLeadId),
                "selectedOrchestratorId" => selectedLeadId is null ? null : JsonValue.Create(selectedLeadId),
                "teamProjectId" => string.IsNullOrEmpty(scope) ? null : JsonValue.Create(scope),
                "ownTeam" => JsonValue.Create(!string.IsNullOrEmpty(scope) && (services.Orchestrator.Store["projectTeams"] as JsonObject)?.ContainsKey(scope) == true),
                "orchestratorUnavailableReason" => !string.IsNullOrEmpty(selectedLeadId) && leadModel is null && builtRoster.Count > 0
                    ? JsonValue.Create("Selected orchestrator is unavailable or blocked by its usage policy. Choose an eligible model or configure an explicit fallback.")
                    : (builtRoster.Count > 0 ? null : kv.Value?.DeepClone()),
                "orchestratorLabel" => JsonValue.Create(actualLeadLabel),
                "orchestrators" => orchestratorsNode,
                "projects" => UnwrapProjects(snapshot.Projects, kv.Value as JsonArray, services, leadLabels, actualLeadId, actualLeadLabel, builtRoster.Count > 0, ordered["asks"] as JsonArray),
                _ => kv.Value?.DeepClone()
            };
        }

        ordered["orchestratorFallbackFrom"] = leadModel?["fallbackFrom"]?.DeepClone();
        ordered["modelPolicySupported"] = true;

        var providers = raw["providers"] as JsonArray ?? new JsonArray();
        var usageAlerts = new JsonArray();
        foreach (var provider in providers.OfType<JsonObject>())
        {
            if (provider["usagePolicy"] is not JsonObject policy) continue;
            var state = Text(policy["state"]);
            if (state is not ("warning" or "limit" or "unread")) continue;
            var alert = new JsonObject
            {
                ["providerId"] = provider["id"]?.DeepClone(),
                ["label"] = provider["label"]?.DeepClone()
            };
            foreach (var entry in policy)
                alert[entry.Key] = entry.Value?.DeepClone();
            usageAlerts.Add((JsonNode)alert);
        }
        ordered["usageAlerts"] = usageAlerts;
        ordered["providerPolicySupported"] = true;
        ordered["plans"] = NormalizePlanWindowOrder(raw["plans"] as JsonArray);
        ordered["providers"] = NormalizeProviders(providers);
        ordered["leadOrder"] = raw["leadOrder"]?.DeepClone() ?? new JsonArray();
        ordered["leadBackups"] = raw["leadBackups"]?.DeepClone() ?? new JsonArray();
        ordered["leadBackupsAtLimit"] = raw["leadBackupsAtLimit"]?.DeepClone() ?? new JsonArray();

        var models = ordered["models"] as JsonArray;
        var projects = ordered["projects"] as JsonArray;
        var plans = ordered["plans"] as JsonArray;
        var researchRows = new JsonArray();
        if (projects is not null)
        {
            foreach (var p in projects) researchRows.Add(p?.DeepClone());
        }
        if (ordered["researches"] is JsonArray researches)
        {
            foreach (var r in researches.OfType<JsonObject>())
            {
                researchRows.Add((JsonNode)new JsonObject
                {
                    ["id"] = r["projectId"]?.DeepClone(),
                    ["name"] = r["projectName"]?.DeepClone(),
                    ["status"] = r["status"]?.DeepClone(),
                    ["dispatch"] = new JsonArray((JsonNode)new JsonObject
                    {
                        ["modelId"] = r["modelId"]?.DeepClone(),
                        ["pid"] = r["pid"]?.DeepClone(),
                        ["alive"] = r["alive"]?.DeepClone(),
                        ["slice"] = "Research: " + Text(r["title"]),
                        ["activity"] = r["activity"]?.DeepClone()
                    })
                });
            }
        }
        ordered["fleet"] = NormalizeFleet(OrchestratorTeamModels.FleetOf(models, researchRows, actualLeadId, plans));
        ordered["interventions"] = CollectInterventions(projects);
        ordered["aiUsage"] = raw["aiUsage"]?.DeepClone() ?? new JsonObject
        {
            ["orchestrator"] = new JsonArray(),
            ["workers"] = new JsonArray(),
            ["supervisors"] = new JsonArray(),
            ["recent"] = new JsonArray(),
            ["stepOutcomes"] = new JsonArray()
        };
        ordered["stepOutcomes"] = raw["stepOutcomes"]?.DeepClone() ?? new JsonArray();
        ordered["supervisor"] = string.IsNullOrEmpty(services.AttemptsFolder)
            ? new JsonObject()
            : services.Orchestrator.ObserveSupervisor(ordered);
        if (clock.ElapsedMilliseconds > 3000)
            Planwharf.Engine.Diary.Log($"slow answer: copying {copied} ms, waiting for the team {asked - copied} ms, putting together {clock.ElapsedMilliseconds - asked} ms");
        return ordered;
    }

    static JsonObject WorkCopy(JsonObject work)
    {
        var copy = new JsonObject();
        foreach (var (key, value) in work)
            copy[key] = key is "megaTasks" or "results" && value is JsonArray
                ? new JsonArray(OrchestratorState.WithoutChecks(value).ToArray<JsonNode?>())
                : value?.DeepClone();
        return copy;
    }

    static JsonArray UnwrapList(IEnumerable<(JsonObject? Raw, JsonNode? Fallback)> items, JsonArray? serialized = null)
    {
        var result = new JsonArray();
        var index = 0;
        foreach (var (raw, fallback) in items)
        {
            var node = raw?.DeepClone() ?? fallback?.DeepClone() ?? serialized?[index]?.DeepClone();
            result.Add(node);
            index++;
        }
        return result;
    }

    static JsonObject UnwrapMap(IEnumerable<(string Key, JsonObject? Raw)> items, JsonObject? serialized)
    {
        var result = new JsonObject();
        foreach (var (key, raw) in items)
            result[key] = raw?.DeepClone() ?? serialized?[key]?.DeepClone();
        return result;
    }

    static JsonObject UnwrapToolMap(IReadOnlyDictionary<string, ToolSettings> map)
    {
        var result = new JsonObject();
        foreach (var (key, value) in map)
            result[key] = value.Values?.DeepClone() ?? new JsonObject();
        return result;
    }

    static JsonObject UnwrapDecisions(DecisionsInbox inbox, JsonObject? serialized)
    {
        var open = UnwrapList(inbox.Open.Select(d => (d.Raw, (JsonNode?)null)), serialized?["open"] as JsonArray);
        var answered = UnwrapList(inbox.Answered.Select(d => (d.Raw, (JsonNode?)null)), serialized?["answered"] as JsonArray);
        var all = new JsonArray();
        foreach (var item in open) all.Add(item?.DeepClone());
        foreach (var item in answered) all.Add(item?.DeepClone());
        return new JsonObject
        {
            ["open"] = open,
            ["answered"] = answered,
            ["openCount"] = inbox.OpenCount,
            ["all"] = all
        };
    }

    static JsonArray BuildOrchestrators(JsonArray roster)
    {
        var result = new JsonArray();
        foreach (var item in roster.OfType<JsonObject>())
        {
            if (!OrchestratorTeamModels.CanOrchestrate(item)) continue;
            result.Add((JsonNode)new JsonObject
            {
                ["id"] = item["id"]?.DeepClone(),
                ["label"] = item["label"]?.DeepClone(),
                ["providerId"] = (item["providerId"] ?? item["provider"])?.DeepClone(),
                ["plan"] = item["plan"]?.DeepClone()
            });
        }
        return result;
    }

    static JsonArray UnwrapOrchestrators(IReadOnlyList<OrchestratorChoice> choices)
    {
        var result = new JsonArray();
        foreach (var item in choices)
        {
            result.Add((JsonNode)new JsonObject
            {
                ["id"] = item.Id,
                ["label"] = item.Label,
                ["providerId"] = item.ProviderId,
                ["plan"] = item.Plan
            });
        }
        return result;
    }

    static JsonArray UnwrapProjects(
        IReadOnlyList<ProjectSnapshot> projects,
        JsonArray? serialized,
        IEngineServices services,
        IReadOnlyDictionary<string, string> leadLabels,
        string? actualLeadId,
        string actualLeadLabel,
        bool hasRoster,
        JsonArray? asks)
    {
        var orchestrator = services.Orchestrator;
        var storeProjects = orchestrator.Store["projects"] as JsonObject;
        var stepHistory = string.IsNullOrEmpty(services.AttemptsFolder)
            ? Array.Empty<JsonObject>()
            : Execution.ReadStepTimes(services.AttemptsFolder);
        var nowText = services.Now();
        var result = new JsonArray();
        for (var i = 0; i < projects.Count; i++)
        {
            var proj = projects[i];
            if (serialized?[i] is not JsonObject rawObj) { result.Add(null); continue; }
            var projectLeadLabel = hasRoster ? leadLabels[proj.Id] : Text(rawObj["leadLabel"]);
            var copy = new JsonObject();
            foreach (var kv in rawObj)
            {
                if (kv.Key == "goldModel") continue;
                copy[kv.Key] = kv.Key switch
                {
                    "subTasks" => UnwrapList(proj.SubTasks.Select(s => (s.Raw, (JsonNode?)null)), kv.Value as JsonArray),
                    "megaTask" => (orchestrator.Store["execution"]?["megaTasks"] as JsonArray)?.OfType<JsonObject>()
                        .FirstOrDefault(mega => Text(mega["id"]) == Text(rawObj["megaTaskId"]))?.DeepClone() ?? kv.Value?.DeepClone(),
                    "resumableCheckpoints" => new JsonArray(proj.ResumableCheckpoints.Select(checkpoint =>
                        (orchestrator.Store["execution"]?["checkpoints"] as JsonArray)?.OfType<JsonObject>()
                            .FirstOrDefault(row => Text(row["id"]) == checkpoint.Path || Text(row["path"]) == checkpoint.Path)?.DeepClone()).ToArray()),
                    "checkpoint" => storeProjects?[proj.Id]?["checkpoint"]?.DeepClone(),
                    "monitoring" => MonitoringJson(proj.Monitoring),
                    "dispatch" => DispatchJson(proj, storeProjects?[proj.Id] as JsonObject, orchestrator.Store["execution"] as JsonObject),
                    "activitySessions" => UnwrapList(proj.ActivitySessions.Select(session => (session.Raw, (JsonNode?)null))),
                    "plain" => proj.Plain.Raw?.DeepClone() ?? kv.Value?.DeepClone(),
                    "results" => ProjectResults(proj.Results),
                    "openDecisions" => UnwrapList(proj.OpenDecisions.Select(d => (d.Raw, (JsonNode?)null)), kv.Value as JsonArray),
                    "docs" => new JsonArray(proj.Docs.Select(d => JsonValue.Create(d.Path)).ToArray<JsonNode?>()),
                    "leadLabel" when hasRoster => JsonValue.Create(projectLeadLabel),
                    "facts" => storeProjects?[proj.Id]?["facts"]?.DeepClone() ?? kv.Value?.DeepClone(),
                    "log" => storeProjects?[proj.Id]?["log"]?.DeepClone() ?? kv.Value?.DeepClone(),
                    "crew" when hasRoster => PatchCrewLead(kv.Value as JsonArray, projectLeadLabel),
                    "orchestratorId" when hasRoster => actualLeadId is null ? null : JsonValue.Create(actualLeadId),
                    "orchestratorLabel" when hasRoster => JsonValue.Create(actualLeadLabel),
                    _ => kv.Value?.DeepClone()
                };
                if (kv.Key == "facts")
                    copy["goldModel"] = rawObj["goldModel"]?.DeepClone();
            }

            var storedRow = storeProjects?[proj.Id] as JsonObject;
            if (storedRow?["goalSize"] is JsonObject goalSize && Text(goalSize["verdict"]) == GoalSplitting.TooBig)
                copy["goalSize"] = goalSize.DeepClone();
            if (storedRow?["goalSplit"] is JsonObject goalSplit)
                copy["goalSplit"] = goalSplit.DeepClone();
            // Job 75a: the last tool check that stopped the work, for the missing-tools block.
            if (storedRow?["prerequisites"] is JsonObject prerequisites)
                copy["prerequisites"] = prerequisites.DeepClone();
            copy["progressAt"] = storedRow?["progressAt"]?.DeepClone();
            copy["tried"] = storedRow?["tried"] is JsonArray triedArr ? triedArr.DeepClone() : new JsonArray();

            var mode = Text(copy["chatMode"]) == "talk" ? "talk" : "plan";
            var lastAnswer = asks?.OfType<JsonObject>()
                .FirstOrDefault(a => Text(a["projectId"]) == proj.Id && a["answer"] is JsonValue av && av.TryGetValue<string>(out _) && a["diagnostic"] is null)
                ?["answer"]?.GetValue<string>();
            // Stopped work takes additions too (the lead's prompt says so); switching engines still counts it as stopped.
            var stoppedMega = Text(copy["megaTask"]?["status"]).ToUpperInvariant();
            var isRunning = ChatMode.WorkInFlight(copy) || stoppedMega == "PAUSED" || (stoppedMega == "FAILED" && Text(copy["status"]) == "checkpointed");
            var addition = ChatMode.Addition(lastAnswer);
            var suggested = ChatMode.SuggestedGoal(lastAnswer);
            var additionValue = mode == "talk" ? null : (isRunning ? addition : null);
            var crewGoalValue = mode == "talk" ? null : (isRunning ? suggested : (suggested ?? addition));
            copy["addition"] = additionValue is null ? null : JsonValue.Create(additionValue);
            copy["crewGoal"] = crewGoalValue is null ? null : JsonValue.Create(crewGoalValue);
            copy["offerUseGoal"] = mode == "plan" && !string.IsNullOrEmpty(crewGoalValue);
            copy["offerStart"] = mode == "plan";
            copy["analysis"] = AnalysisOf(copy);

            var started = new Dictionary<string, string>(StringComparer.Ordinal);
            if (copy["dispatch"] is JsonArray dispatchArr)
            {
                foreach (var part in dispatchArr.OfType<JsonObject>())
                {
                    if (Text(part["subTaskId"]) is { Length: > 0 } subId && part["startedAt"] is JsonValue sv && sv.TryGetValue<string>(out var st))
                        started[subId] = st;
                }
            }
            var steps = new List<JsonObject>();
            if (copy["subTasks"] is JsonArray subArr)
            {
                foreach (var sub in subArr.OfType<JsonObject>())
                {
                    var subId = Text(sub["id"]);
                    var type = Text(sub["type"]);
                    var title = Text(sub["title"]);
                    var role = type == "AUDIT" ? "Review" : type == "RESEARCH" ? "Research" : title.StartsWith("Verify the work independently", StringComparison.Ordinal) ? "Verify" : "Build";
                    steps.Add(new JsonObject
                    {
                        ["id"] = sub["id"]?.DeepClone(),
                        ["role"] = role,
                        ["model"] = Text(sub["assignedModelId"]) is { Length: > 0 } amid ? amid : Text(sub["modelId"]),
                        ["status"] = sub["status"]?.DeepClone(),
                        ["startedAt"] = started.TryGetValue(subId, out var st) ? st : null,
                        ["dependencies"] = sub["dependencies"]?.DeepClone() ?? new JsonArray(),
                        ["size"] = sub["size"]?.DeepClone()
                    });
                }
            }
            var estimate = TimeLeft.Estimate(stepHistory, steps, nowText);
            copy["timeLeft"] = estimate is null ? null : new JsonObject
            {
                ["minutes"] = estimate.Minutes,
                ["endsAt"] = estimate.EndsAt,
                ["sure"] = estimate.Sure,
                ["longerThanUsual"] = estimate.LongerThanUsual
            };
            result.Add((JsonNode)copy);
        }
        return result;
    }

    static JsonObject? MonitoringJson(MonitoringMetrics? monitoring)
    {
        if (monitoring is null) return null;
        var copy = monitoring.Raw?.DeepClone().AsObject() ?? new JsonObject();
        copy["alive"] = monitoring.Alive;
        return copy;
    }

    static JsonArray ProjectResults(IReadOnlyList<PlainResultSummary> results)
    {
        var rows = new JsonArray();
        foreach (var result in results)
        {
            var raw = result.Raw;
            var row = new JsonObject { ["subTaskId"] = raw?["subTaskId"]?.DeepClone() };
            if (!string.IsNullOrEmpty(Text(raw?["assignedModelId"]))) row["modelId"] = raw!["assignedModelId"]!.DeepClone();
            row["status"] = result.Status;
            row["summary"] = result.Summary;
            row["testsReported"] = (raw?["tests"] as JsonArray)?.Count ?? 0;
            if (raw?["modelChange"]?.GetValue<bool>() == true) row["modelChange"] = true;
            rows.Add(row);
        }
        return rows;
    }

    static JsonArray DispatchJson(ProjectSnapshot project, JsonObject? stored, JsonObject? execution)
    {
        var result = new JsonArray();
        var raw = stored?["dispatch"] as JsonArray;
        for (var i = 0; i < project.Dispatch.Count; i++)
        {
            var part = project.Dispatch[i];
            var copy = raw?.ElementAtOrDefault(i)?.DeepClone().AsObject() ?? new JsonObject();
            copy["diagnostic"] = part.Diagnostic?.DeepClone();
            copy["activitySession"] = part.ActivitySession?.Raw?.DeepClone();
            copy["historicalAssignment"] = part.HistoricalAssignment;
            copy["assignmentJobTitle"] = part.AssignmentJobTitle;
            copy["assignmentStatus"] = part.AssignmentStatus;
            if (part.HistoricalAssignment) copy["activity"] = part.Activity;
            copy["observedAlive"] = part.ObservedAlive;
            copy["recordedSubTaskStatus"] = (stored?["subTasks"] as JsonArray)?.OfType<JsonObject>()
                .FirstOrDefault(sub => Text(sub["id"]) == part.SubTaskId)?["status"]?.DeepClone();
            copy["validatedResultStatus"] = (execution?["results"] as JsonArray)?.OfType<JsonObject>()
                .FirstOrDefault(row => Text(row["attemptId"]) == part.AttemptId)?["status"]?.DeepClone();
            copy["alive"] = part.Alive;
            result.Add(copy);
        }
        return result;
    }

    static JsonArray PatchCrewLead(JsonArray? crew, string leadLabel)
    {
        if (crew is null) return new JsonArray();
        var result = new JsonArray();
        foreach (var item in crew)
        {
            if (item is JsonObject obj && Text(obj["role"]) is "Orchestrator" or "Lead")
            {
                var updated = (JsonObject)obj.DeepClone();
                updated["name"] = leadLabel;
                result.Add((JsonNode)updated);
            }
            else
            {
                result.Add(item?.DeepClone());
            }
        }
        return result;
    }

    static string AnalysisOf(JsonObject row)
    {
        var bits = new List<string>();
        var leadDoing = Text(row["orchestratorDoing"]);
        var workerAct = Text(row["workerActivity"]);
        if (leadDoing.Length > 0) bits.Add(leadDoing);
        if (workerAct.Length > 0 && workerAct != leadDoing) bits.Add(workerAct);
        if (workerAct.Contains("Hit an error", StringComparison.OrdinalIgnoreCase))
            bits.Add("This worker looks inefficient or unhealthy. I will switch if it stalls or dies.");
        if (row["tried"] is JsonArray tried && tried.Count > 0)
            bits.Add("Already tried: " + string.Join(", ", tried.Select(t => t?.ToString() ?? "")) + ".");
        var waiting = Text(row["waitingFor"]);
        if (waiting.Length > 0) bits.Add("Waiting for: " + waiting + ".");
        return string.Join(" ", bits);
    }

    static readonly string[] FleetKeyOrder =
    [
        "id", "label", "plan", "providerId", "quotaPoolId",
        "orchestratorEligible", "workerEligible", "reviewerEligible", "supervisorEligible",
        "roles", "roleEligibility", "providerEnabled", "kind", "enabled", "available",
        "unavailableReason", "catalogExcluded", "neverUsable", "availabilityVerified",
        "availabilityCheckedAt", "availabilityWarning", "accountType", "accountKey",
        "provider", "cli", "exhausted", "role", "eligible", "lead", "state", "busy", "assignments"
    ];

    static JsonArray NormalizeFleet(JsonArray fleet)
    {
        var result = new JsonArray();
        foreach (var item in fleet)
        {
            if (item is not JsonObject obj) { result.Add(item?.DeepClone()); continue; }
            var copy = new JsonObject();
            foreach (var key in FleetKeyOrder)
                if (obj.ContainsKey(key)) copy[key] = obj[key]?.DeepClone();
            foreach (var kv in obj)
                if (!copy.ContainsKey(kv.Key)) copy[kv.Key] = kv.Value?.DeepClone();
            result.Add((JsonNode)copy);
        }
        return result;
    }

    static JsonArray NormalizeProviders(JsonArray providers)
    {
        var result = new JsonArray();
        foreach (var item in providers)
        {
            if (item is not JsonObject provider) { result.Add(item?.DeepClone()); continue; }
            var copy = (JsonObject)provider.DeepClone();
            if (copy["account"] is JsonObject acc)
            {
                var meta = new ProviderAccounts.AccountMetadata(
                    StringOrNull(acc, "key"),
                    Text(acc["type"]) is { Length: > 0 } t ? t : "unread",
                    Text(acc["source"]),
                    StringOrNull(acc, "checkedAt"));
                copy["label"] = ProviderAccounts.AccountLabel(Text(copy["label"]), meta);
            }
            if (copy["quota"] is JsonObject quota)
            {
                copy["quota"] = NormalizeSinglePlanWindows(quota);
                if (copy["resetAt"] is null && copy["remainingPercent"] is JsonValue remVal && remVal.TryGetValue<double>(out var rem))
                {
                    var winReset = (copy["quota"]?["windows"] as JsonArray)?.OfType<JsonObject>()
                        .FirstOrDefault(w => w["leftPct"] is JsonValue lv && lv.TryGetValue<double>(out var l) && l == rem)?["resetAt"];
                    if (winReset is not null)
                        copy["resetAt"] = winReset.DeepClone();
                }
            }
            result.Add((JsonNode)copy);
        }
        return result;
    }

    static JsonObject NormalizeSinglePlanWindows(JsonObject plan)
    {
        var copy = new JsonObject();
        if (plan.ContainsKey("id")) copy["id"] = plan["id"]?.DeepClone();
        if (plan.ContainsKey("label")) copy["label"] = plan["label"]?.DeepClone();
        foreach (var kv in plan)
            if (kv.Key is not ("id" or "label")) copy[kv.Key] = kv.Value?.DeepClone();
        if (copy["windows"] is JsonArray windows)
        {
            var reordered = new JsonArray();
            foreach (var w in windows)
            {
                if (w is not JsonObject win || !win.ContainsKey("name")) { reordered.Add(w?.DeepClone()); continue; }
                var orderedWin = new JsonObject { ["name"] = win["name"]?.DeepClone() };
                foreach (var kv in win)
                    if (kv.Key != "name") orderedWin[kv.Key] = kv.Value?.DeepClone();
                reordered.Add((JsonNode)orderedWin);
            }
            copy["windows"] = reordered;
        }
        return copy;
    }

    static JsonArray NormalizePlanWindowOrder(JsonArray? plans)
    {
        if (plans is null) return new JsonArray();
        var result = new JsonArray();
        foreach (var item in plans)
            result.Add(item is JsonObject plan ? (JsonNode)NormalizeSinglePlanWindows(plan) : item?.DeepClone());
        return result;
    }

    static JsonArray CollectInterventions(JsonArray? projects)
    {
        var items = new List<(string At, JsonObject Entry)>();
        if (projects is not null)
        {
            foreach (var row in projects.OfType<JsonObject>())
            {
                if (row["log"] is not JsonArray log) continue;
                foreach (var line in log.OfType<JsonObject>())
                {
                    var text = Text(line["text"]);
                    if (InterventionPattern.IsMatch(text))
                    {
                        items.Add((Text(line["at"]), new JsonObject
                        {
                            ["at"] = line["at"]?.DeepClone(),
                            ["projectId"] = row["id"]?.DeepClone(),
                            ["project"] = row["name"]?.DeepClone(),
                            ["text"] = text
                        }));
                    }
                }
            }
        }
        items.Sort((a, b) => string.CompareOrdinal(b.At, a.At));
        var result = new JsonArray();
        foreach (var item in items.Take(12))
            result.Add((JsonNode)item.Entry);
        return result;
    }

    static readonly System.Text.RegularExpressions.Regex InterventionPattern = new(
        @"Switched from|No remaining worker|worker failed|stalled|\bstall\b|no verdict|Checkpoint saved",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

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
