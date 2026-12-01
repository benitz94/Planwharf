using System.Text;
using System.Globalization;
using System.Text.Json.Nodes;

namespace Planwharf.Engine;

public sealed partial class Orchestrator
{
    public async Task<JsonObject> DispatchResearchAsync(
        JsonObject action,
        Func<bool>? stillAuthorized = null,
        JsonObject? goldModel = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            ResearchValidateDispatch(action);
            var projectId = ResearchText(action, "projectId");
            var plan = await Options.ReadPlan!(cancellationToken).ConfigureAwait(false);
            var project = plan.Projects.FirstOrDefault(item => item.Id == projectId);
            if (project is null) throw new InvalidOperationException(Strings.Format("Research project not found: {0}", projectId));

            await RefreshPlansAsync(false, cancellationToken).ConfigureAwait(false);
            var worker = OrchestratorTeamModels.ResearchModel(RosterContext(projectId), ResearchText(action, "modelId"));
            if (string.IsNullOrWhiteSpace(Dir) || Options.SpawnWorker is null)
                throw new InvalidOperationException(Strings.T("Research worker launcher or attempt storage is unavailable."));

            var duplicate = ResearchRows().OfType<JsonObject>().FirstOrDefault(record =>
                ResearchText(record, "status") == "watching" && ResearchText(record, "projectId") == projectId &&
                ResearchText(record, "modelId") == ResearchText(action, "modelId") &&
                ResearchText(record, "title") == ResearchText(action, "title") &&
                ResearchText(record, "detail") == ResearchText(action, "detail"));
            if (!(stillAuthorized ?? (() => true))())
                throw new InvalidOperationException(Strings.T("Research request was cancelled before worker launch."));
            if (duplicate is not null)
                return new JsonObject { ["ok"] = true, ["duplicate"] = true, ["research"] = duplicate.DeepClone() };

            var record = new JsonObject
            {
                ["id"] = "research-" + Guid.NewGuid().ToString(),
                ["projectId"] = projectId,
                ["projectName"] = project.Name,
                ["modelId"] = ResearchText(action, "modelId"),
                ["title"] = ResearchText(action, "title"),
                ["detail"] = ResearchText(action, "detail"),
                ["sourceFolder"] = project.Folder,
                ["github"] = project.Github,
                ["createdAt"] = Now(),
                ["attempts"] = new JsonArray()
            };
            ResearchRows().Add((JsonNode)record);

            if (Options.Phase2)
                return ResearchProposePhase2(record, project, worker, goldModel);

            try
            {
                ResearchLaunch(record, worker);
                ((JsonArray)record["attempts"]!).Add((JsonNode)new JsonObject
                {
                    ["attemptId"] = record["attemptId"]?.DeepClone(),
                    ["folder"] = record["folder"]?.DeepClone()
                });
            }
            catch (Exception error)
            {
                CoreFinishResearch(record, "failed", error.Message);
                throw;
            }
            finally { Persist(); }
            return new JsonObject { ["ok"] = true, ["research"] = record.DeepClone() };
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException)
        {
            return new JsonObject { ["ok"] = false, ["reason"] = error.Message };
        }
    }

    private static void ResearchValidateDispatch(JsonObject action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (action.Any(pair => pair.Key is not ("type" or "projectId" or "modelId" or "title" or "detail")) ||
            ResearchText(action, "type") != "dispatch_research")
            throw new InvalidOperationException(Strings.T("Invalid research dispatch action."));
        foreach (var key in new[] { "projectId", "modelId", "title", "detail" })
            if (action[key] is not JsonValue value || !value.TryGetValue<string>(out var text) || string.IsNullOrWhiteSpace(text))
                throw new InvalidOperationException(Strings.Format("Research action requires {0}.", key));
        if (ResearchText(action, "title").Length > 200 || ResearchText(action, "detail").Length > 12000)
            throw new InvalidOperationException(Strings.T("Research instructions are too large (title 200, detail 12000 characters)."));
    }

    private static string ResearchText(JsonObject? node, string key)
        => node?[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";

    private JsonArray ResearchRows() => (JsonArray)(Store["researches"] ??= new JsonArray());

    private JsonObject ResearchProposePhase2(JsonObject record, NotebookProject project, JsonObject worker, JsonObject? goldModel)
    {
        var revisionId = project.Revisions?.LastOrDefault()?.Id;
        var job = new JsonObject
        {
            ["id"] = record["id"]?.DeepClone(),
            ["title"] = record["title"]?.DeepClone(),
            ["detail"] = record["detail"]?.DeepClone(),
            ["revision_id"] = revisionId,
            ["kind"] = "research",
            ["detached"] = true
        };
        if (goldModel is not null) job["goldModel"] = goldModel.DeepClone();
        record["executionVersion"] = 2;
        record["job"] = job.DeepClone();
        record["status"] = "needs_approval";
        record["workerLabel"] = ResearchText(worker, "label");
        record["provider"] = worker["provider"]?.DeepClone();
        record["cli"] = worker["cli"]?.DeepClone();
        record["sessionId"] = SessionId;
        record["startedAt"] = null;
        var part = new JsonObject
        {
            ["modelId"] = record["modelId"]?.DeepClone(),
            ["slice"] = record["title"]?.DeepClone(),
            ["detail"] = record["detail"]?.DeepClone(),
            ["type"] = "RESEARCH",
            ["dependsOn"] = new JsonArray()
        };
        var mega = Bridge.Propose(CoreItemJson(project), job, [part]);
        record["megaTaskId"] = mega["id"]?.DeepClone();
        Bridge.Paint(mega);
        Persist();
        return new JsonObject
        {
            ["ok"] = true, ["proposal"] = true, ["research"] = record.DeepClone(),
            ["snapshot"] = new JsonObject()
        };
    }

    private void ResearchLaunch(JsonObject record, JsonObject worker)
    {
        if (IsShuttingDown) throw new InvalidOperationException(Strings.T("The notebook is shutting down."));
        var modelId = ResearchText(record, "modelId");
        var claimInput = new JsonObject
        {
            ["taskId"] = record["id"]?.DeepClone(),
            ["projectId"] = "research:" + ResearchText(record, "id"),
            ["modelId"] = modelId,
            ["candidates"] = new JsonArray(RosterRows(ResearchText(record, "projectId")).Select(row => (JsonNode?)row.DeepClone()).ToArray())
        };
        var claim = Options.AttemptAdapter?.Claim(claimInput) ?? Options.Attempts!.Claim(claimInput);
        if (claim["ok"]?.GetValueKind() != System.Text.Json.JsonValueKind.True)
            throw new InvalidOperationException(ResearchText(claim, "reason") is { Length: > 0 } reason ? reason : Strings.T("Research attempt claim failed."));
        var attempt = claim["attempt"] as JsonObject ?? throw new InvalidOperationException(Strings.T("Research attempt claim failed."));
        var attemptId = ResearchText(attempt, "id");
        var id = ResearchText(record, "id");
        var folder = Path.Combine(Dir!, "research", id, attemptId);
        Directory.CreateDirectory(folder);
        var resultPath = Path.Combine(folder, "result.txt");
        var logPath = Path.Combine(folder, "worker.log");
        var reportPath = Path.Combine(folder, "report.md");
        File.WriteAllText(resultPath, "STATUS: WATCHING\n", Encoding.UTF8);
        var attach = new JsonObject { ["attemptId"] = attemptId, ["resultPath"] = resultPath };
        if (Options.AttemptAdapter is not null) Options.AttemptAdapter.AttachResult(attach); else Options.Attempts!.AttachResult(attach);
        record["attemptId"] = attemptId; record["folder"] = folder; record["reportPath"] = reportPath;
        record["resultPath"] = resultPath; record["logPath"] = logPath; record["status"] = "watching";
        record["sessionId"] = SessionId; record["startedAt"] = Now(); record["reason"] = "";
        record["workerLabel"] = ResearchText(worker, "label"); record["provider"] = worker["provider"]?.DeepClone();
        record["cli"] = worker["cli"]?.DeepClone(); record["updatedAt"] = Now();
        var launch = Options.SpawnWorker!(new JsonObject
        {
            ["projectId"] = record["projectId"]?.DeepClone(), ["folder"] = folder,
            ["resultPath"] = resultPath, ["logPath"] = logPath, ["attemptId"] = attemptId,
            ["worker"] = worker.DeepClone(),
            ["job"] = new JsonObject
            {
                ["kind"] = "research", ["title"] = record["title"]?.DeepClone(),
                ["detail"] = ResearchLaunchDetail(record)
            },
            ["slice"] = "Research only; report.md; no source changes"
        });
        var pid = launch?["pid"]?.GetValue<int>() ?? 0;
        if (pid <= 0) throw new InvalidOperationException(Strings.T("Research worker did not return a process ID."));
        record["pid"] = pid; record["alive"] = true; record["reportAvailable"] = false;
        var usage = (JsonObject)(Store["usage"] ??= new JsonObject());
        var usageRow = (JsonObject)(usage[modelId] ??= new JsonObject { ["used"] = 0 });
        usageRow["used"] = ResearchNumber(usageRow["used"]) + ResearchNumber(worker["cost"], 1);
    }

    private static double ResearchNumber(JsonNode? value, double fallback = 0)
        => double.TryParse(value?.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : fallback;

    private static string ResearchLaunchDetail(JsonObject record)
        => string.Join("\n\n", new[]
        {
            ResearchText(record, "detail"),
            string.IsNullOrEmpty(ResearchText(record, "sourceFolder")) ? "" : "Read-only source folder: " + ResearchText(record, "sourceFolder"),
            "Write findings and citations to report.md in this isolated folder. Linked project source must remain unchanged."
        }.Where(text => text.Length > 0));

    public async Task<JsonObject> StopResearchAsync(string id, JsonObject? request = null,
        CancellationToken cancellationToken = default)
    {
        var record = ResearchRows().OfType<JsonObject>().FirstOrDefault(item => ResearchText(item, "id") == id);
        if (record is null) return new JsonObject { ["ok"] = false, ["reason"] = "Research job not found." };
        if (ResearchNumber(record["executionVersion"]) == 2)
        {
            if (ResearchText(request, "projectId") != ResearchText(record, "projectId") ||
                ResearchText(request, "megaTaskId") != ResearchText(record, "megaTaskId"))
                return new JsonObject { ["ok"] = false, ["reason"] = "Research target project and MegaTask must be explicit." };
            var plan = await Options.ReadPlan!(cancellationToken).ConfigureAwait(false);
            var project = plan.Projects.FirstOrDefault(item => item.Id == ResearchText(record, "projectId"));
            if (project is null) return new JsonObject { ["ok"] = false, ["reason"] = "Research project no longer exists." };
            try
            {
                Bridge.Stop(CoreItemJson(project), record["job"] as JsonObject ?? new JsonObject(), ResearchText(record, "megaTaskId"));
                return new JsonObject { ["ok"] = true, ["research"] = record.DeepClone() };
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException)
            {
                return new JsonObject { ["ok"] = false, ["reason"] = error.Message };
            }
        }

        State.RefreshResearch();
        if (ResearchText(record, "status") == "watching")
        {
            var pid = (int)ResearchNumber(record["pid"]);
            if (record["alive"]?.GetValueKind() == System.Text.Json.JsonValueKind.True &&
                (Options.KillWorker is null || !Options.KillWorker(pid)))
                return new JsonObject { ["ok"] = false, ["reason"] = "Could not stop the research process." };
            record["alive"] = false;
            CoreFinishResearch(record, "checkpointed", "Research stopped; existing evidence preserved.");
            Persist();
        }
        return new JsonObject { ["ok"] = true, ["research"] = record.DeepClone() };
    }

    public async Task<JsonObject> ResumeResearchAsync(string id, JsonObject? request = null,
        CancellationToken cancellationToken = default)
    {
        var record = ResearchRows().OfType<JsonObject>().FirstOrDefault(item => ResearchText(item, "id") == id);
        if (record is null) return new JsonObject { ["ok"] = false, ["reason"] = "Research job not found." };
        if (ResearchNumber(record["executionVersion"]) == 2)
        {
            if (ResearchText(request, "projectId") != ResearchText(record, "projectId") ||
                ResearchText(request, "megaTaskId") != ResearchText(record, "megaTaskId"))
                return new JsonObject { ["ok"] = false, ["reason"] = "Research target project and MegaTask must be explicit." };
            var plan = await Options.ReadPlan!(cancellationToken).ConfigureAwait(false);
            var project = plan.Projects.FirstOrDefault(item => item.Id == ResearchText(record, "projectId"));
            if (project is null) return new JsonObject { ["ok"] = false, ["reason"] = "Research project no longer exists." };
            try
            {
                var resumed = Bridge.Resume(CoreItemJson(project), record["job"] as JsonObject ?? new JsonObject(), request ?? new JsonObject());
                if (resumed["ok"]?.GetValueKind() != System.Text.Json.JsonValueKind.True) return resumed;
                resumed["research"] = record.DeepClone();
                return resumed;
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException)
            {
                return new JsonObject { ["ok"] = false, ["reason"] = error.Message };
            }
        }

        State.RefreshResearch();
        var status = ResearchText(record, "status");
        if (status is not ("checkpointed" or "failed"))
            return new JsonObject { ["ok"] = false, ["reason"] = "Only stopped or failed research can resume." };
        try
        {
            var worker = OrchestratorTeamModels.ResearchModel(RosterContext(ResearchText(record, "projectId")), ResearchText(record, "modelId"));
            ResearchLaunch(record, worker);
            ((JsonArray)record["attempts"]!).Add((JsonNode)new JsonObject
            {
                ["attemptId"] = record["attemptId"]?.DeepClone(), ["folder"] = record["folder"]?.DeepClone()
            });
            Persist();
            return new JsonObject { ["ok"] = true, ["research"] = record.DeepClone() };
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException)
        {
            Persist();
            return new JsonObject { ["ok"] = false, ["reason"] = error.Message };
        }
    }

    public JsonObject ResearchReport(string id)
    {
        var record = ResearchRows().OfType<JsonObject>().FirstOrDefault(item => ResearchText(item, "id") == id);
        if (record is null) return new JsonObject { ["ok"] = false, ["reason"] = "Research job not found." };
        State.RefreshResearch();
        if (string.IsNullOrWhiteSpace(Dir)) return new JsonObject { ["ok"] = false, ["reason"] = "Research report is not available yet." };
        var root = Path.GetFullPath(Path.Combine(Dir, "research", ResearchNumber(record["executionVersion"]) == 2
            ? ResearchText(record, "megaTaskId") : ResearchText(record, "id")));
        var reportText = ResearchText(record, "reportPath");
        var report = Path.GetFullPath(string.IsNullOrEmpty(reportText) ? root : reportText);
        var relative = Path.GetRelativePath(root, report);
        if (relative == "." || relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
            return new JsonObject { ["ok"] = false, ["reason"] = "Invalid research report path." };
        var canonicalRoot = ProjectWorkspace.LinkedWorkspace(root);
        if (canonicalRoot is null)
            return new JsonObject { ["ok"] = false, ["reason"] = "Research report is not available yet." };
        var canonicalReport = ResolveCanonicalReportPath(report);
        if (canonicalReport is null)
            return new JsonObject { ["ok"] = false, ["reason"] = "Research report is not available yet." };
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var rootPrefix = canonicalRoot.EndsWith(Path.DirectorySeparatorChar)
            ? canonicalRoot : canonicalRoot + Path.DirectorySeparatorChar;
        if (!canonicalReport.StartsWith(rootPrefix, comparison))
            return new JsonObject { ["ok"] = false, ["reason"] = "Research report points outside its isolated folder." };
        try
        {
            return new JsonObject { ["ok"] = true, ["id"] = id, ["status"] = record["status"]?.DeepClone(),
                ["report"] = File.ReadAllText(canonicalReport, Encoding.UTF8) };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new JsonObject { ["ok"] = false, ["reason"] = "Research report is not available yet." };
        }
    }

    private static string? ResolveCanonicalReportPath(string report)
    {
        try
        {
            var parent = ProjectWorkspace.LinkedWorkspace(Path.GetDirectoryName(report));
            if (parent is null) return null;
            var candidate = Path.Combine(parent, Path.GetFileName(report));
            if (!Path.Exists(candidate)) return null;
            var attributes = File.GetAttributes(candidate);
            FileSystemInfo info = (attributes & FileAttributes.Directory) != 0
                ? new DirectoryInfo(candidate) : new FileInfo(candidate);
            if (info.LinkTarget is null) return candidate;
            var resolved = info.ResolveLinkTarget(returnFinalTarget: true);
            if (resolved is null || !Path.Exists(resolved.FullName)) return null;
            var resolvedPath = resolved.FullName;
            if (resolvedPath.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
                resolvedPath = @"\\" + resolvedPath[8..];
            else if (resolvedPath.StartsWith(@"\\?\", StringComparison.Ordinal))
                resolvedPath = resolvedPath[4..];
            if ((File.GetAttributes(resolvedPath) & FileAttributes.Directory) != 0)
                return ProjectWorkspace.LinkedWorkspace(resolvedPath);
            var targetParent = ProjectWorkspace.LinkedWorkspace(Path.GetDirectoryName(resolvedPath));
            if (targetParent is null) return null;
            return Path.Combine(targetParent, Path.GetFileName(resolvedPath));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public async Task<JsonObject> ApproveResearchAsync(string id, JsonObject request,
        CancellationToken cancellationToken = default)
    {
        var record = ResearchRows().OfType<JsonObject>().FirstOrDefault(item => ResearchText(item, "id") == id &&
            ResearchText(item, "projectId") == ResearchText(request, "projectId") &&
            ResearchText(item, "megaTaskId") == ResearchText(request, "megaTaskId"));
        if (record is null || ResearchNumber(record["executionVersion"]) != 2)
            return new JsonObject { ["ok"] = false, ["reason"] = "Research proposal does not belong to this project and MegaTask." };
        var plan = await Options.ReadPlan!(cancellationToken).ConfigureAwait(false);
        var project = plan.Projects.FirstOrDefault(item => item.Id == ResearchText(record, "projectId"));
        if (project is null) return new JsonObject { ["ok"] = false, ["reason"] = "Research project no longer exists." };
        try
        {
            Bridge.Approve(ResearchText(record, "projectId"), ResearchText(record, "megaTaskId"));
            await TickAsync(ResearchText(record, "projectId"), cancellationToken).ConfigureAwait(false);
            return new JsonObject { ["ok"] = true, ["research"] = record.DeepClone() };
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        {
            return new JsonObject { ["ok"] = false, ["reason"] = error.Message };
        }
    }
}
