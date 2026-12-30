// In-process routes for plan reads, settings, projects, notes, revisions, tasks and start/grill.
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Planwharf.Engine;

namespace Planwharf.Native.Core;

public static partial class EngineRoutes
{
    const string StalePlanMessage = "The plan has changed. Reload the page before saving.";
    const string InvalidUpdatedNotebookMessage = "The updated notebook is invalid.";

    static partial void AddProjectRoutes(IDictionary<string, RouteHandler> table)
    {
        table["GET /api/plan"] = GetPlan;
        table["GET /api/settings"] = SettingsGet;
        table["POST /api/settings"] = SettingsPost;
        table["POST /api/settings/browser"] = SettingsBrowserPost;
        table["POST /api/projects"] = CreateProjectRoute;
        table["POST /api/place"] = PlaceRoute;
        table["POST /api/rename-project"] = RenameRoute;
        table["POST /api/start-over"] = StartOverRoute;
        table["POST /api/remove-project"] = RemoveProjectRoute;
        table["POST /api/notes"] = NotesRoute;
        table["POST /api/revisions"] = RevisionsRoute;
        table["POST /api/grill"] = GrillRoute;
        table["POST /api/import"] = ImportRevisionRoute;
        table["POST /api/tasks"] = TasksRoute;
        table["POST /api/remove-task"] = RemoveTaskRoute;
        table["POST /api/grill-start"] = GrillStartRoute;
        table["POST /api/orchestrator/grill"] = OrchestratorGrillRoute;
        table["POST /api/orchestrator/start"] = OrchestratorStartRoute;
        table["POST /api/orchestrator/prerequisites/check"] = PrerequisitesCheckRoute;
    }

    // Job 75a "Check again": checks the project's tools now and records the result. It never starts,
    // approves or resumes work; the owner presses the pending Start or Approve again.
    static async Task<EngineReply> PrerequisitesCheckRoute(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request));
        if (!IsString(input["projectId"], out var projectId) || string.IsNullOrWhiteSpace(projectId) || !OnlyKeys(input, "projectId"))
            throw new RouteFailure(400, "Invalid data.");
        var result = await services.InWriteQueueAsync(
            () => services.Orchestrator.CheckPrerequisitesAgainAsync(projectId, ct), ct).ConfigureAwait(false);
        if (result["ok"]?.GetValue<bool>() != true) throw new RouteFailure(400, ReasonOr(result, "Invalid data."));
        var snapshot = await services.Orchestrator.SnapshotAsync(projectId, ct).ConfigureAwait(false);
        var body = (JsonObject)result.DeepClone();
        body["snapshot"] = BuildOrderedSnapshot(snapshot, services);
        return Ok(body);
    }

    static async Task<EngineReply> GetPlan(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        await services.WaitStartupAsync(waitModels: false, waitLegacy: true, ct).ConfigureAwait(false);
        var plan = await ReadNotebookAsync(services, ct).ConfigureAwait(false);
        return Ok(new JsonObject
        {
            ["plan"] = plan.DeepClone(),
            ["version"] = NotebookVersion(plan)
        });
    }

    static async Task<EngineReply> SettingsGet(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var settings = await ServerSettings.ReadSettingsAsync(services.PlanFile, ct).ConfigureAwait(false);
        return Ok(SettingsJson(settings));
    }

    static async Task<EngineReply> SettingsPost(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request), "Invalid settings.");
        if (!OnlyKeys(input, "projectsRoot", "keepWorkPlan"))
            throw new RouteFailure(400, "Invalid settings.");
        if (input.ContainsKey("keepWorkPlan") && !IsBool(input["keepWorkPlan"], out _))
            throw new RouteFailure(400, "Invalid work plan preference.");

        var updated = await services.InWriteQueueAsync(async () =>
        {
            try
            {
                var settings = input.ContainsKey("projectsRoot")
                    ? await ServerSettings.SetProjectsRootAsync(
                        services.PlanFile,
                        StringOrNull(input, "projectsRoot"),
                        NotebookFile.WritePlanAsync,
                        ct).ConfigureAwait(false)
                    : await ServerSettings.ReadSettingsAsync(services.PlanFile, ct).ConfigureAwait(false);
                if (IsBool(input["keepWorkPlan"], out var keepWorkPlan))
                {
                    settings = settings with { KeepWorkPlan = keepWorkPlan };
                    await NotebookFile.WritePlanAsync(
                        ServerSettings.SettingsFilePath(services.PlanFile),
                        SettingsJson(settings),
                        ct).ConfigureAwait(false);
                }
                return settings;
            }
            catch (ServerSettingsException error)
            {
                throw new RouteFailure(error.StatusCode, error.Message);
            }
        }, ct).ConfigureAwait(false);

        return Ok(SettingsJson(updated));
    }

    static async Task<EngineReply> SettingsBrowserPost(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = ReadJson(request);
        JsonObject selected;
        try
        {
            selected = BrowserSettings.ValidateBrowser(input);
        }
        catch (InvalidOperationException error)
        {
            throw new RouteFailure(400, error.Message);
        }

        await services.InWriteQueueAsync(async () =>
        {
            await NotebookFile.WritePlanAsync(services.PlanFile + ".browser.json", selected, ct).ConfigureAwait(false);
            return 0;
        }, ct).ConfigureAwait(false);

        var browsers = new JsonArray();
        foreach (var browser in BrowserSettings.DetectBrowsers())
            browsers.Add(JsonSerializer.SerializeToNode(browser, Camel));
        return Ok(new JsonObject { ["selected"] = selected.DeepClone(), ["browsers"] = browsers });
    }

    static async Task<EngineReply> CreateProjectRoute(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request));
        if (!IsString(input["version"], out var version)
            || !input.ContainsKey("project")
            || (input.ContainsKey("createFolder") && input["createFolder"] is not null && !IsBool(input["createFolder"], out _))
            || !OnlyKeys(input, "version", "project", "createFolder"))
            throw new RouteFailure(400, "Invalid data.");
        if (input["project"] is not JsonObject project || !OnlyKeys(project, "name", "direction", "folder", "github"))
            throw new RouteFailure(400, "Invalid data.");

        var createFolder = IsBool(input["createFolder"], out var makeFolder) && makeFolder;
        var reply = await services.InWriteQueueAsync(async () =>
        {
            var current = await ReadNotebookAsync(services, ct).ConfigureAwait(false);
            if (!string.Equals(version, NotebookVersion(current), StringComparison.Ordinal))
                throw new RouteFailure(409, StalePlanMessage);

            JsonObject next;
            try
            {
                next = Plan.CreateProject(current, project, services.Now());
                if (!Plan.Validate(next)) throw new InvalidOperationException(InvalidUpdatedNotebookMessage);
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException)
            {
                throw new RouteFailure(400, error.Message);
            }

            string? createdFolder = null;
            try
            {
                var added = next["projects"]!.AsArray()[^1]!.AsObject();
                var addedProject = added["project"]!.AsObject();
                if (createFolder)
                {
                    if (IsString(project["folder"], out var rawFolder) && !string.IsNullOrWhiteSpace(rawFolder))
                        throw new RouteFailure(400, "Choose either a new folder or an existing folder.");
                    createdFolder = await ServerSettings.CreateProjectFolderAsync(services.PlanFile, Text(addedProject["name"]), ct).ConfigureAwait(false);
                    addedProject["folder"] = createdFolder;
                }
                await ServerSettings.AssertFolderAsync(StringOrNull(addedProject, "folder")).ConfigureAwait(false);
                await SaveNotebookAsync(services, next, ct).ConfigureAwait(false);
            }
            catch (ServerSettingsException error)
            {
                CleanupEmptyDirectory(createdFolder);
                throw new RouteFailure(error.StatusCode, error.Message);
            }
            catch
            {
                CleanupEmptyDirectory(createdFolder);
                throw;
            }

            return PlanVersionReply(next);
        }, ct).ConfigureAwait(false);

        return Ok(reply, 201);
    }

    static async Task<EngineReply> PlaceRoute(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request));
        if (!IsString(input["version"], out var version) || !input.ContainsKey("project") || !OnlyKeys(input, "version", "project"))
            throw new RouteFailure(400, "Invalid data.");
        if (input["project"] is not JsonObject project || !OnlyKeys(project, "id", "folder", "github"))
            throw new RouteFailure(400, "Invalid data.");

        var reply = await services.InWriteQueueAsync(async () =>
        {
            var current = await ReadNotebookAsync(services, ct).ConfigureAwait(false);
            if (!string.Equals(version, NotebookVersion(current), StringComparison.Ordinal))
                throw new RouteFailure(409, StalePlanMessage);

            JsonObject next;
            try
            {
                next = Plan.SetPlace(current, project);
                if (!Plan.Validate(next)) throw new InvalidOperationException(InvalidUpdatedNotebookMessage);
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException)
            {
                throw new RouteFailure(400, error.Message);
            }

            var updated = ProjectsOf(next).FirstOrDefault(item => Text(item["project"]?["id"]) == Text(project["id"])) ?? next;
            try
            {
                await ServerSettings.AssertFolderAsync(StringOrNull(updated["project"] as JsonObject, "folder")).ConfigureAwait(false);
            }
            catch (ServerSettingsException error)
            {
                throw new RouteFailure(error.StatusCode, error.Message);
            }

            await SaveNotebookAsync(services, next, ct).ConfigureAwait(false);
            return PlanVersionReply(next);
        }, ct).ConfigureAwait(false);

        return Ok(reply, 201);
    }

    static async Task<EngineReply> RenameRoute(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request));
        if (!IsString(input["version"], out var version) || !IsString(input["projectId"], out var projectId) || !IsString(input["name"], out var name)
            || !OnlyKeys(input, "version", "projectId", "name"))
            throw new RouteFailure(400, "Invalid data.");
        var reply = await services.InWriteQueueAsync(async () =>
        {
            var current = await ReadNotebookAsync(services, ct).ConfigureAwait(false);
            if (!string.Equals(version, NotebookVersion(current), StringComparison.Ordinal))
                throw new RouteFailure(409, StalePlanMessage);
            JsonObject next;
            try { next = Plan.RenameProject(current, projectId!, name!); }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException) { throw new RouteFailure(400, error.Message); }
            await SaveNotebookAsync(services, next, ct).ConfigureAwait(false);
            return PlanVersionReply(next);
        }, ct).ConfigureAwait(false);
        return Ok(reply, 201);
    }

    static async Task<EngineReply> StartOverRoute(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request));
        if (!IsString(input["version"], out var version) || !IsString(input["projectId"], out var projectId) || !OnlyKeys(input, "version", "projectId"))
            throw new RouteFailure(400, "Invalid data.");

        var reply = await services.InWriteQueueAsync(async () =>
        {
            var current = await ReadNotebookAsync(services, ct).ConfigureAwait(false);
            if (!string.Equals(version, NotebookVersion(current), StringComparison.Ordinal))
                throw new RouteFailure(409, StalePlanMessage);

            JsonObject next;
            try
            {
                next = Plan.ResetProject(
                    current,
                    new JsonObject { ["id"] = projectId, ["direction"] = "Not set yet: tell the lead in the chat what to build." },
                    services.Now());
                if (!Plan.Validate(next)) throw new InvalidOperationException(InvalidUpdatedNotebookMessage);
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException)
            {
                throw new RouteFailure(400, error.Message);
            }

            var currentItem = ProjectsOf(current).FirstOrDefault(item => Text(item["project"]?["id"]) == projectId);
            var archived = await services.Orchestrator.ArchiveProjectAsync(
                projectId,
                "start over",
                new ArchiveProjectOptions(KeepTeam: true, Notebook: currentItem is null ? null : NotebookProjectFromJson(currentItem)),
                ct).ConfigureAwait(false);
            if (!archived.Ok) throw new RouteFailure(409, archived.Reason ?? "Invalid data.");

            CloseActiveAttempts(services, attempt => Text(attempt["projectId"]) == projectId, "start over");
            await SaveNotebookAsync(services, next, ct).ConfigureAwait(false);

            var body = PlanVersionReply(next);
            body["archived"] = JsonSerializer.SerializeToNode(archived.Archived, Camel);
            return body;
        }, ct).ConfigureAwait(false);

        return Ok(reply, 201);
    }

    static async Task<EngineReply> RemoveProjectRoute(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request));
        if (!IsString(input["version"], out var version) || !IsString(input["projectId"], out var projectId) || !OnlyKeys(input, "version", "projectId"))
            throw new RouteFailure(400, "Invalid data.");

        var reply = await services.InWriteQueueAsync(async () =>
        {
            var current = await ReadNotebookAsync(services, ct).ConfigureAwait(false);
            if (!string.Equals(version, NotebookVersion(current), StringComparison.Ordinal))
                throw new RouteFailure(409, StalePlanMessage);

            JsonObject next;
            try
            {
                next = Plan.RemoveProject(current, new JsonObject { ["id"] = projectId });
                if (!Plan.Validate(next)) throw new InvalidOperationException(InvalidUpdatedNotebookMessage);
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException)
            {
                throw new RouteFailure(400, error.Message);
            }

            var currentItem = ProjectsOf(current).FirstOrDefault(item => Text(item["project"]?["id"]) == projectId);
            var archived = await services.Orchestrator.ArchiveProjectAsync(
                projectId,
                "removed",
                new ArchiveProjectOptions(Notebook: currentItem is null ? null : NotebookProjectFromJson(currentItem)),
                ct).ConfigureAwait(false);
            if (!archived.Ok) throw new RouteFailure(409, archived.Reason ?? "Invalid data.");

            CloseActiveAttempts(services, attempt => Text(attempt["projectId"]) == projectId, "removed");
            await SaveNotebookAsync(services, next, ct).ConfigureAwait(false);
            return PlanVersionReply(next);
        }, ct).ConfigureAwait(false);

        return Ok(reply, 201);
    }

    static async Task<EngineReply> NotesRoute(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request));
        var notes = await services.InWriteQueueAsync(async () =>
        {
            var notebook = await ReadNotebookAsync(services, ct).ConfigureAwait(false);
            var projectId = StringOrNull(input, "projectId");
            var project = projectId is null ? null : ProjectsOf(notebook).FirstOrDefault(p => Text(p["project"]?["id"]) == projectId);
            if (project is null) throw new RouteFailure(404, "Project not found.");

            var home = project["home"] as JsonObject ?? new JsonObject { ["notes"] = new JsonArray() };
            var list = home["notes"] is JsonArray existing ? (JsonArray)existing.DeepClone() : new JsonArray();
            var action = StringOrNull(input, "action");
            if (action == "add")
            {
                if (!IsString(input["text"], out var text) || string.IsNullOrWhiteSpace(text) || text.Length > 10000 || list.Count >= 1000)
                    throw new RouteFailure(400, "Enter a note of up to 10,000 characters.");
                list.Add((JsonNode)new JsonObject
                {
                    ["id"] = Guid.NewGuid().ToString("D"),
                    ["text"] = text.Trim(),
                    ["createdAt"] = services.Now(),
                    ["pinned"] = false,
                    ["aiRelevant"] = IsBool(input["aiRelevant"], out var relevant) && relevant
                });
            }
            else
            {
                var noteId = StringOrNull(input, "id");
                var index = -1;
                if (noteId is not null)
                {
                    for (var i = 0; i < list.Count; i++)
                        if (Text(list[i]?["id"]) == noteId) { index = i; break; }
                }
                if (index < 0) throw new RouteFailure(404, "Note not found.");
                if (action == "delete")
                {
                    list.RemoveAt(index);
                }
                else if (action == "pin" && IsBool(input["pinned"], out var pinned))
                {
                    var updatedNote = (JsonObject)list[index]!.DeepClone();
                    updatedNote["pinned"] = pinned;
                    list[index] = updatedNote;
                }
                else if (action == "relevance" && IsBool(input["aiRelevant"], out var aiRelevant))
                {
                    var updatedNote = (JsonObject)list[index]!.DeepClone();
                    updatedNote["aiRelevant"] = aiRelevant;
                    list[index] = updatedNote;
                }
                else
                {
                    throw new RouteFailure(400, "Invalid note action.");
                }
            }

            var updatedHome = (JsonObject)home.DeepClone();
            updatedHome["notes"] = list;
            project["home"] = updatedHome;
            await SaveNotebookAsync(services, notebook, ct).ConfigureAwait(false);
            return (JsonArray)list.DeepClone();
        }, ct).ConfigureAwait(false);

        return Ok(new JsonObject { ["notes"] = notes });
    }

    static readonly string[] DraftKeys = ["title", "direction", "state", "closed", "open"];
    static readonly string[] GrillRoundKeys = ["title", "answers"];
    static readonly string[] TaskKeys = ["title", "detail", "revision_id", "timing", "deadlineAt"];

    static Task<EngineReply> RevisionsRoute(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
        => SaveRevisionActionAsync(request, services, "draft", DraftKeys, ct);

    static Task<EngineReply> GrillRoute(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
        => SaveRevisionActionAsync(request, services, "round", GrillRoundKeys, ct);

    static Task<EngineReply> ImportRevisionRoute(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
        => SaveRevisionActionAsync(request, services, "json", [], ct);

    static Task<EngineReply> TasksRoute(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
        => SaveRevisionActionAsync(request, services, "task", TaskKeys, ct);

    static async Task<EngineReply> SaveRevisionActionAsync(
        EngineRequest request,
        IEngineServices services,
        string field,
        string[] allowedKeys,
        CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request));
        if (!IsString(input["version"], out var version)
            || !input.ContainsKey(field)
            || !OnlyKeys(input, "version", "projectId", field))
            throw new RouteFailure(400, "Invalid data.");

        string? importJson = null;
        JsonObject? payload = null;
        if (field == "json")
        {
            if (!IsString(input["json"], out var jsonText))
                throw new RouteFailure(400, "Invalid import JSON.");
            importJson = jsonText;
        }
        else
        {
            if (input[field] is not JsonObject obj || !OnlyKeys(obj, allowedKeys))
                throw new RouteFailure(400, "Invalid data.");
            payload = obj;
        }

        var reply = await services.InWriteQueueAsync(async () =>
        {
            var current = await ReadNotebookAsync(services, ct).ConfigureAwait(false);
            if (!string.Equals(version, NotebookVersion(current), StringComparison.Ordinal))
                throw new RouteFailure(409, StalePlanMessage);

            JsonObject next;
            try
            {
                var project = FindProjectForAction(current, input["projectId"]);
                var updated = field switch
                {
                    "draft" => Plan.AppendRevision(project, payload, services.Now()),
                    "round" => Plan.Grill(project, payload, services.Now()),
                    "json" => Plan.ImportRevision(project, importJson!, services.Now()),
                    "task" => CreateTaskForRoute(project, payload, services.Orchestrator.Options.Phase2),
                    _ => throw new RouteFailure(400, InvalidUpdatedNotebookMessage)
                };
                next = ReplaceOrReturnProject(current, project, updated);
                if (!Plan.Validate(next)) throw new InvalidOperationException(InvalidUpdatedNotebookMessage);
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException)
            {
                throw new RouteFailure(400, error.Message);
            }

            await SaveNotebookAsync(services, next, ct).ConfigureAwait(false);
            if (field == "task")
            {
                await services.Orchestrator.TickAsync(cancellationToken: ct).ConfigureAwait(false);
                next = await ReadNotebookAsync(services, ct).ConfigureAwait(false);
            }
            return PlanVersionReply(next);
        }, ct).ConfigureAwait(false);

        return Ok(reply, 201);
    }

    static async Task<EngineReply> RemoveTaskRoute(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request));
        if (!IsString(input["version"], out var version)
            || !IsString(input["projectId"], out var projectId)
            || input["task"] is not JsonObject task
            || !OnlyKeys(task, "id")
            || !OnlyKeys(input, "version", "projectId", "task"))
            throw new RouteFailure(400, "Invalid data.");

        var reply = await services.InWriteQueueAsync(async () =>
        {
            var current = await ReadNotebookAsync(services, ct).ConfigureAwait(false);
            if (!string.Equals(version, NotebookVersion(current), StringComparison.Ordinal))
                throw new RouteFailure(409, StalePlanMessage);

            var project = FindExactProjectOrNull(current, projectId)
                ?? throw new RouteFailure(400, "Project not found.");

            JsonObject updated;
            try
            {
                updated = Plan.RemoveTask(project, task);
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException)
            {
                throw new RouteFailure(400, error.Message);
            }

            var next = ReplaceOrReturnProject(current, project, updated);
            if (!Plan.Validate(next)) throw new RouteFailure(400, InvalidUpdatedNotebookMessage);

            var taskId = Text(task["id"]);
            CloseActiveAttempts(services, attempt => Text(attempt["taskId"]) == taskId, "removed");
            await SaveNotebookAsync(services, next, ct).ConfigureAwait(false);
            return PlanVersionReply(next);
        }, ct).ConfigureAwait(false);

        return Ok(reply, 201);
    }

    static async Task<EngineReply> GrillStartRoute(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request));
        if (!IsString(input["version"], out var version)
            || !IsString(input["projectId"], out var projectId)
            || (input.ContainsKey("kind") && (!IsString(input["kind"], out var kind) || kind is not ("me" or "docs")))
            || !OnlyKeys(input, "version", "projectId", "kind"))
            throw new RouteFailure(400, "Invalid data.");

        var grillKind = StringOrNull(input, "kind");
        var reply = await services.InWriteQueueAsync(async () =>
        {
            var current = await ReadNotebookAsync(services, ct).ConfigureAwait(false);
            if (!string.Equals(version, NotebookVersion(current), StringComparison.Ordinal))
                throw new RouteFailure(409, StalePlanMessage);

            var project = FindExactProjectOrNull(current, projectId)
                ?? throw new RouteFailure(400, "Project not found.");

            JsonObject updated;
            try
            {
                var latest = project["revisions"] is JsonArray revisions && revisions.Count > 0
                    ? revisions[^1] as JsonObject
                    : null;
                var context = new JsonObject
                {
                    ["name"] = project["project"]?["name"]?.DeepClone(),
                    ["goal"] = latest?["direction"]?.DeepClone(),
                    ["folder"] = project["project"]?["folder"]?.DeepClone()
                };
                if (grillKind == "docs")
                {
                    var folder = StringOrNull(project["project"] as JsonObject, "folder");
                    if (string.IsNullOrEmpty(folder)) throw new RouteFailure(400, "no folder");
                    var docs = services.Orchestrator.DocsFor(folder);
                    var docsArray = new JsonArray(docs.Select(d => (JsonNode?)d).ToArray());
                    updated = Plan.StartGrillDocs(project, docsArray, services.Now(), context);
                }
                else
                {
                    updated = Plan.StartGrill(project, services.Now(), context);
                }
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException)
            {
                throw new RouteFailure(400, error.Message);
            }

            if (ReferenceEquals(updated, project))
                return PlanVersionReply(current);

            var next = ReplaceOrReturnProject(current, project, updated);
            if (!Plan.Validate(next)) throw new RouteFailure(400, InvalidUpdatedNotebookMessage);
            await SaveNotebookAsync(services, next, ct).ConfigureAwait(false);
            return PlanVersionReply(next);
        }, ct).ConfigureAwait(false);

        return Ok(reply, 201);
    }

    static async Task<EngineReply> OrchestratorGrillRoute(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        var input = RequireObject(ReadJson(request));
        if (IsBool(input["propose"], out var propose) && OnlyKeys(input, "propose", "kind"))
        {
            if (input.ContainsKey("kind") && input["kind"] is not null
                && (!IsString(input["kind"], out var kind) || kind is not ("me" or "docs")))
                throw new RouteFailure(400, "Invalid data.");
            return Ok(await services.Orchestrator.SetGrillProposeAsync(propose, StringOrNull(input, "kind")).ConfigureAwait(false));
        }

        if (IsString(input["projectId"], out var projectId)
            && IsBool(input["skip"], out var skip)
            && skip
            && OnlyKeys(input, "projectId", "skip", "version"))
        {
            var skipped = await services.InWriteQueueAsync(async () =>
            {
                var current = await ReadNotebookAsync(services, ct).ConfigureAwait(false);
                if (HasTruthyVersion(input, out var version)
                    && !string.Equals(version, NotebookVersion(current), StringComparison.Ordinal))
                    throw new RouteFailure(409, StalePlanMessage);

                var project = FindExactProjectOrNull(current, projectId)
                    ?? throw new RouteFailure(400, "project not found");
                var latest = project["revisions"] is JsonArray revisions && revisions.Count > 0
                    ? revisions[^1] as JsonObject
                    : null;
                var next = current;
                if (latest?["open"] is JsonArray open && open.Count > 0)
                {
                    var state = Text(latest["state"]);
                    var draft = new JsonObject
                    {
                        ["title"] = "Skip grill",
                        ["direction"] = latest["direction"]?.DeepClone() ?? "",
                        ["state"] = !string.IsNullOrWhiteSpace(state) ? state : "Skipped grill so Auto start can plan.",
                        ["closed"] = latest["closed"] is JsonArray closed ? (JsonArray)closed.DeepClone() : new JsonArray(),
                        ["open"] = new JsonArray()
                    };
                    var updated = Plan.AppendRevision(project, draft, services.Now());
                    next = ReplaceOrReturnProject(current, project, updated);
                    if (!Plan.Validate(next)) throw new RouteFailure(400, InvalidUpdatedNotebookMessage);
                    await SaveNotebookAsync(services, next, ct).ConfigureAwait(false);
                }

                var result = await services.Orchestrator.SkipGrillAsync(projectId, ct).ConfigureAwait(false);
                if (result["ok"]?.GetValue<bool>() != true)
                    throw new RouteFailure(400, ReasonOr(result, "Invalid data."));

                var snapshotNode = result["snapshot"]?.DeepClone()
                    ?? BuildOrderedSnapshot(await services.Orchestrator.TickAsync(cancellationToken: ct).ConfigureAwait(false), services);
                return new JsonObject
                {
                    ["plan"] = next.DeepClone(),
                    ["version"] = NotebookVersion(next),
                    ["snapshot"] = snapshotNode
                };
            }, ct).ConfigureAwait(false);

            return Ok(skipped);
        }

        throw new RouteFailure(400, "Invalid data.");
    }

    static async Task<EngineReply> OrchestratorStartRoute(EngineRequest request, IEngineServices services, QueryMap query, CancellationToken ct)
    {
        await services.WaitStartupAsync(waitModels: true, waitLegacy: true, ct).ConfigureAwait(false);
        await services.SyncAccountsAsync(ct).ConfigureAwait(false);

        var input = RequireObject(ReadJson(request));
        if (!IsString(input["version"], out var version)
            || !IsString(input["projectId"], out var projectId)
            || !OnlyKeys(input, "version", "projectId", "timing", "deadlineAt", "again"))
            throw new RouteFailure(400, "Invalid data.");

        var startOptions = new JsonObject();
        // The goal was already agreed once: starting it again asks no interview.
        if (input["again"]?.GetValueKind() == JsonValueKind.True)
            startOptions["grillContext"] = "The owner started this goal again. Decide open questions yourself and report your assumptions.";
        if (input.ContainsKey("timing") && input["timing"] is not null)
            startOptions["timing"] = input["timing"]!.DeepClone();
        if (input.ContainsKey("deadlineAt") && input["deadlineAt"] is not null)
            startOptions["deadlineAt"] = input["deadlineAt"]!.DeepClone();

        var (status, reply) = await services.InWriteQueueAsync(async () =>
        {
            var current = await ReadNotebookAsync(services, ct).ConfigureAwait(false);
            if (!string.Equals(version, NotebookVersion(current), StringComparison.Ordinal))
                throw new RouteFailure(409, StalePlanMessage);

            return await ExecuteStartAsync(services, current, projectId, startOptions, ct).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);

        return Ok(reply, status);
    }

    // Start the work of a project: the start route and the autonomous start (the lead names the work itself)
    // both come here, as both call executeStart in server.cjs. Runs inside the write queue.
    internal static async Task<(int Status, JsonObject Body)> ExecuteStartAsync(IEngineServices services, JsonObject current,
        string projectId, JsonObject startOptions, CancellationToken ct)
    {
        var prepared = await services.Orchestrator.StartAutoTaskAsync(projectId, startOptions, cancellationToken: ct).ConfigureAwait(false);
        if (!prepared.Ok)
            throw new RouteFailure(400, string.IsNullOrEmpty(prepared.Reason) ? "Invalid data." : prepared.Reason!);

        var details = prepared.Details as JsonObject ?? new JsonObject();
        var project = FindExactProjectOrNull(current, projectId)
            ?? throw new RouteFailure(400, "project not found");

        var updated = project;
        try
        {
            if (details["clearJob"]?.GetValue<bool>() == true)
                updated = ClearRunningTask(updated);

            if (details["questions"] is JsonArray questions && questions.Count > 0)
            {
                var ctx = new JsonObject
                {
                    ["questions"] = questions.DeepClone(),
                    ["replace"] = details["replace"]?.GetValue<bool>() == true
                };
                var grilled = Text(details["kind"]) == "docs"
                    ? Plan.StartGrillDocs(
                        updated,
                        new JsonArray(services.Orchestrator.DocsFor(StringOrNull(updated["project"] as JsonObject, "folder")).Select(d => (JsonNode?)d).ToArray()),
                        services.Now(),
                        ctx)
                    : Plan.StartGrill(updated, services.Now(), ctx);
                if (!ReferenceEquals(grilled, updated)) updated = grilled;
            }

            if (details["job"] is JsonObject rawJob)
            {
                var job = NormalizeStartJob(rawJob, updated);
                updated = Plan.CreateTask(updated, job);
                var created = updated["tasks"]!.AsArray()[^1]!.AsObject();
                if (Text(job["source"]) == "chat") created["source"] = "chat";
                if (IsString(job["goldModel"], out var goldModel) && goldModel.Length > 0) created["goldModel"] = goldModel;
                if (services.Orchestrator.Options.Phase2)
                {
                    created["executionVersion"] = 2;
                    created["id"] = "task-" + Guid.NewGuid().ToString("D");
                }
            }
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        {
            throw new RouteFailure(400, error.Message);
        }

        var phase = Text(details["phase"]);
        if (ReferenceEquals(updated, project))
        {
            if (phase.Length == 0) phase = "grill";
            var snapshot = await services.Orchestrator.TickAsync(cancellationToken: ct).ConfigureAwait(false);
            var unchanged = new JsonObject
            {
                ["ok"] = true,
                ["plan"] = current.DeepClone(),
                ["version"] = NotebookVersion(current),
                ["snapshot"] = BuildOrderedSnapshot(snapshot, services),
                ["phase"] = phase
            };
            return (phase == "plan" ? 201 : 200, unchanged);
        }

        var next = ReplaceOrReturnProject(current, project, updated);
        if (!Plan.Validate(next)) throw new RouteFailure(400, InvalidUpdatedNotebookMessage);
        await SaveNotebookAsync(services, next, ct).ConfigureAwait(false);

        if (phase.Length == 0) phase = details["job"] is JsonObject ? "plan" : "grill";
        var tickSnapshot = await services.Orchestrator.TickAsync(cancellationToken: ct).ConfigureAwait(false);
        var body = new JsonObject
        {
            ["ok"] = true,
            ["plan"] = next.DeepClone(),
            ["version"] = NotebookVersion(next),
            ["snapshot"] = BuildOrderedSnapshot(tickSnapshot, services),
            ["phase"] = phase
        };
        return (phase == "plan" ? 201 : 200, body);
    }

    static JsonObject NormalizeStartJob(JsonObject rawJob, JsonObject project)
    {
        var job = (JsonObject)rawJob.DeepClone();
        if (job["revision_id"] is JsonValue revVal && revVal.TryGetValue<string>(out var revStr)
            && long.TryParse(revStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedRev))
        {
            job["revision_id"] = parsedRev;
        }
        else if (job["revision_id"] is null && project["revisions"] is JsonArray revisions && revisions.Count > 0)
        {
            job["revision_id"] = revisions[^1]?["id"]?.DeepClone();
        }
        return job;
    }

    static JsonObject CreateTaskForRoute(JsonObject project, JsonObject? taskInput, bool phase2)
    {
        var updated = Plan.CreateTask(project, taskInput);
        if (phase2)
        {
            var created = updated["tasks"]!.AsArray()[^1]!.AsObject();
            created["executionVersion"] = 2;
            created["id"] = "task-" + Guid.NewGuid().ToString("D");
        }
        return updated;
    }

    static JsonObject ClearRunningTask(JsonObject project)
    {
        if (project["tasks"] is not JsonArray tasks) return project;
        JsonObject? running = null;
        foreach (var item in tasks.OfType<JsonObject>())
        {
            if (Text(item["status"]) == "running") { running = item; break; }
        }
        if (running is null) return project;
        if (running["executionVersion"] is JsonValue ev && ev.TryGetValue<int>(out var ver) && ver == 2)
        {
            var copy = (JsonObject)project.DeepClone();
            var runningId = Text(running["id"]);
            foreach (var item in copy["tasks"]!.AsArray().OfType<JsonObject>())
                if (Text(item["id"]) == runningId) item["status"] = "superseded";
            return copy;
        }
        return Plan.RemoveTask(project, new JsonObject { ["id"] = running["id"]?.DeepClone() });
    }

    static bool IsSchema2(JsonObject notebook)
        => notebook["schema"] is JsonValue schema && schema.TryGetValue<int>(out var num) && num == 2;

    static JsonObject FindProjectForAction(JsonObject current, JsonNode? projectIdNode)
    {
        if (IsSchema2(current))
        {
            var projectId = IsString(projectIdNode, out var id) ? id : null;
            var found = projectId is null ? null : ProjectsOf(current).FirstOrDefault(p => Text(p["project"]?["id"]) == projectId);
            return found ?? throw new RouteFailure(400, "Project not found.");
        }
        if (projectIdNode is not null && !IsFalsyJson(projectIdNode))
        {
            if (!IsString(projectIdNode, out var given) || given != Text(current["project"]?["id"]))
                throw new RouteFailure(400, "Project not found.");
        }
        return current;
    }

    static JsonObject? FindExactProjectOrNull(JsonObject current, string projectId)
    {
        if (IsSchema2(current))
            return ProjectsOf(current).FirstOrDefault(item => Text(item["project"]?["id"]) == projectId);
        return Text(current["project"]?["id"]) == projectId ? current : null;
    }

    static JsonObject ReplaceOrReturnProject(JsonObject current, JsonObject project, JsonObject updated)
    {
        if (!IsSchema2(current)) return updated;
        var clone = (JsonObject)current.DeepClone();
        var targetId = Text(project["project"]?["id"]);
        if (clone["projects"] is JsonArray projects)
        {
            for (var i = 0; i < projects.Count; i++)
            {
                if (Text(projects[i]?["project"]?["id"]) == targetId)
                {
                    projects[i] = (JsonObject)updated.DeepClone();
                    return clone;
                }
            }
        }
        return clone;
    }

    static bool IsFalsyJson(JsonNode? node)
    {
        if (node is null) return true;
        if (node is not JsonValue value) return false;
        return value.GetValueKind() switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined or JsonValueKind.False => true,
            JsonValueKind.String => value.GetValue<string>().Length == 0,
            JsonValueKind.Number => value.TryGetValue<double>(out var num) && (num == 0 || double.IsNaN(num)),
            _ => false
        };
    }

    static bool HasTruthyVersion(JsonObject input, out string? version)
    {
        version = null;
        if (!input.TryGetPropertyValue("version", out var node) || IsFalsyJson(node)) return false;
        version = IsString(node, out var text) ? text : null;
        return true;
    }

    static JsonObject SettingsJson(ServerSettingsData settings) => new()
    {
        ["projectsRoot"] = settings.ProjectsRoot,
        ["keepWorkPlan"] = settings.KeepWorkPlan
    };

    static JsonObject PlanVersionReply(JsonObject plan) => new()
    {
        ["plan"] = plan.DeepClone(),
        ["version"] = NotebookVersion(plan)
    };

    static NotebookProject NotebookProjectFromJson(JsonObject item)
    {
        var project = item["project"] as JsonObject;
        return new NotebookProject(
            Text(project?["id"]),
            Text(project?["name"]),
            StringOrNull(project, "folder"),
            StringOrNull(project, "github"),
            Raw: (JsonObject)item.DeepClone());
    }

    static void CloseActiveAttempts(IEngineServices services, Func<JsonObject, bool> matches, string reason)
    {
        var engine = services.Orchestrator.Options.Attempts ?? AttemptEngine.Create(services.AttemptsFolder);
        foreach (var item in engine.GetAttempts())
        {
            if (Text(item["status"]) == "active" && matches(item))
                engine.CloseAttempt(new JsonObject { ["attemptId"] = item["id"]?.DeepClone(), ["reason"] = reason });
        }
    }

    static void CleanupEmptyDirectory(string? folder)
    {
        if (string.IsNullOrEmpty(folder)) return;
        try { Directory.Delete(folder, recursive: false); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
