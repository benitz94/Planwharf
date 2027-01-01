using System.Text.Json.Nodes;

namespace Planwharf.Engine;

public sealed record OrchestratorWorkResult(bool Ok, string? Reason = null,
    OrchestratorStateSnapshot? Snapshot = null, string? MegaTaskId = null, JsonObject? SubTask = null,
    JsonObject? Details = null);

public sealed partial class Orchestrator
{
    Task<T> WithWorkContextAsync<T>(string? projectId, Func<Task<T>> work, CancellationToken ct)
        => WithProjectGateAsync(projectId, () => WithTeamAsync(projectId, work), ct);
    async Task<(NotebookProject? Item, NotebookTask? Job)> WorkFindAsync(string projectId, CancellationToken cancellationToken)
    {
        var plan = await Options.ReadPlan!(cancellationToken).ConfigureAwait(false);
        var item = (plan.Projects ?? []).FirstOrDefault(project => project.Id == projectId);
        return (item, item?.Tasks?.FirstOrDefault(task => task.Status == "running"));
    }

    public Task<OrchestratorWorkResult> ApproveAsync(string projectId, string? megaTaskId = null,
        JsonNode? policy = null, CancellationToken cancellationToken = default)
        => WithWorkContextAsync<OrchestratorWorkResult>(projectId, async () =>
    {
        if (string.IsNullOrWhiteSpace(projectId)) return new(false, "invalid data");
        var plan = await Options.ReadPlan!(cancellationToken).ConfigureAwait(false);
        var item = (plan.Projects ?? []).FirstOrDefault(project => project.Id == projectId);
        if (item is null) return new(false, "project not found");
        var latest = item.Revisions?.LastOrDefault();
        var open = latest?.Open ?? [];
        var running = (item.Tasks ?? []).FirstOrDefault(task => task.Status == "running");
        if (open.Count > 0 && (running is null || Text(running.Raw?["source"]) != "chat"))
            return new(false, "open questions remain");
        if (running is null) return new(false, "no running job");
        if (Text(running.Raw?["kind"]) != "research" && ProjectWorkspace.LinkedWorkspace(item.Folder) is null)
            return new(false, "Relink a real local project folder before approval.");
        var row = EntryRow(projectId);
        if (Options.Phase2 && running.ExecutionVersion != 2)
            return new(false, "This work was saved by an older version of Planwharf and cannot continue. Start it again with Let the crew do it.");
        if (!string.IsNullOrEmpty(megaTaskId) && running.ExecutionVersion != 2)
            return new(false, "The legacy job has no matching MegaTask approval target.");
        try
        {
            if (running.ExecutionVersion == 2)
            {
                var mega = Bridge.Find(projectId, running.Id);
                if (mega is null) return new(false, "No MegaTask proposal is available.");
                if (string.IsNullOrEmpty(megaTaskId)) return new(false, "Approve requires the explicit proposed MegaTask ID.");
                if (megaTaskId != Text(mega["id"]))
                {
                    // 74b: the goal was split; the old ID is cancelled and never approved.
                    if (GoalSplitReplacementFor(projectId, megaTaskId) is { } replaced)
                        return new(false, $"This proposal was replaced by part 1 of the split goal. Approve {replaced} instead.",
                            MegaTaskId: replaced);
                    return new(false, "Approval targets a different MegaTask from the current proposal.");
                }
                if (Text(running.Raw?["kind"]) != "research" && mega["detached"]?.GetValueKind() != System.Text.Json.JsonValueKind.True)
                {
                    var tools = await CheckProjectPrerequisitesAsync(projectId, item.Folder, cancellationToken).ConfigureAwait(false);
                    if (!tools.Ready) return PrerequisitesRefused(tools);
                }
                var size = await GoalSizeGateAsync(projectId, item, running, mega, cancellationToken).ConfigureAwait(false);
                if (!size.Proceed) return WorkHeldBySize(size);
                var steps = row["subTasks"] as JsonArray;
                if (size.Replacement is { } replacement)
                {
                    // The owner approved the goal; its first part goes on through the same checks below.
                    (item, running) = await WorkFindAsync(projectId, cancellationToken).ConfigureAwait(false);
                    if (item is null || running is null) return new(false, "no running job");
                    if (GoalSplitForTask(projectId, running) is null || Bridge.Find(projectId, running.Id)?["id"]?.ToString() != replacement)
                        return new(false, "The task for part 1 is not the running job. Nothing was started.");
                    mega = Bridge.Target(projectId, replacement);
                    megaTaskId = replacement;
                    steps = Bridge.Paint(mega)["subTasks"] as JsonArray;
                }
                if (Text(running.Raw?["kind"]) != "research" && mega["detached"]?.GetValueKind() != System.Text.Json.JsonValueKind.True)
                {
                    var opened = WorkOpenPlan(projectId, item, steps, running);
                    if (!opened.Ok) { Persist(); return new(false, opened.Reason); }
                }
                Bridge.Approve(projectId, megaTaskId, policy);
                row["authorizedSessionId"] = SessionId;
                Persist();
                OrchestratorStateSnapshot? snapshot = null;
                try { snapshot = await TickAsync(projectId, cancellationToken).ConfigureAwait(false); }
                catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException)
                {
                    // The MegaTask is already approved; a later tick refusal must not undo that.
                    Note(projectId, "Approved; snapshot refresh deferred: " + error.Message);
                    Persist();
                }
                return new(true, Snapshot: snapshot, MegaTaskId: Text(mega["id"]));
            }
            if (Text(running.Raw?["kind"]) != "research")
            {
                var tools = await CheckProjectPrerequisitesAsync(projectId, item.Folder, cancellationToken).ConfigureAwait(false);
                if (!tools.Ready) return PrerequisitesRefused(tools);
            }
            if (!(Truthy(row["approved"]) && Text(row["jobId"]) == running.Id))
            {
                var size = await GoalSizeGateAsync(projectId, item, running, null, cancellationToken).ConfigureAwait(false);
                if (!size.Proceed) return WorkHeldBySize(size);
            }
            if (Text(running.Raw?["kind"]) != "research")
            {
                var opened = WorkOpenPlan(projectId, item, row["dispatch"] as JsonArray);
                if (!opened.Ok) { Persist(); return new(false, opened.Reason); }
            }
            row["approved"] = true;
            row["authorizedSessionId"] = SessionId;
            row["holdApproval"] = false;
            Note(projectId, "User approved the execution plan. Passing the job to the worker.");
            Persist();
            return new(true, Snapshot: await TickAsync(projectId, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException)
        { return new(false, error.Message); }
    }, cancellationToken);

    // The size gate refused or asked to wait: nothing was approved and nothing starts.
    OrchestratorWorkResult WorkHeldBySize(GoalSizeDecision size)
    {
        Persist();
        return new(false, size.Message ?? "Planwharf has not finished judging the size of this goal. Nothing was started; approve again.");
    }

    public Task<OrchestratorWorkResult> StartAutoTaskAsync(string projectId, JsonObject? request = null,
        string? goldModel = null, CancellationToken cancellationToken = default)
        => WithWorkContextAsync<OrchestratorWorkResult>(projectId, async () =>
    {
        if (string.IsNullOrWhiteSpace(projectId)) return new(false, "project not found");
        var plan = await Options.ReadPlan!(cancellationToken).ConfigureAwait(false);
        var item = (plan.Projects ?? []).FirstOrDefault(project => project.Id == projectId);
        if (item is null) return new(false, "project not found");
        if (string.IsNullOrEmpty(item.Folder)) return new(false, "no folder");
        var row = EntryRow(projectId);
        var source = request is not null && request.ContainsKey("timing") ? request
            : row["pendingAutoStart"] as JsonObject ?? request;
        var timing = WorkReadTiming(source);
        if (!timing.Ok) return new(false, timing.Reason);
        var facts = Inspect(item.Folder);
        if (facts["error"] is not null) return new(false, Text(facts["error"]));
        // Job 75a: with job 05's checks, before anything of the start is saved.
        var tools = await CheckProjectPrerequisitesAsync(projectId, item.Folder, cancellationToken).ConfigureAwait(false);
        if (!tools.Ready) return PrerequisitesRefused(tools);
        row["authorizedSessionId"] = SessionId;
        var clearJob = WorkReleaseRunningJob(projectId, item, facts);
        var latest = item.Revisions?.LastOrDefault();
        var continuing = row["pendingAutoStart"] is JsonObject;
        var gold = goldModel;
        if (string.IsNullOrEmpty(gold)) gold = Text(source?["goldModel"]);
        if (string.IsNullOrEmpty(gold)) gold = Text((row["pendingAutoStart"] as JsonObject)?["goldModel"]);
        row["pendingAutoStart"] = new JsonObject
        {
            ["timing"] = timing.Timing,
            ["deadlineAt"] = timing.DeadlineAt,
            ["goldModel"] = string.IsNullOrEmpty(gold) ? null : gold
        };
        row["facts"] = facts.DeepClone();
        // Starting the goal again ends a split or prior override (74b/74c): the new start is judged anew.
        row.Remove("goalSplit");
        row.Remove("goalSize");
        if (!continuing) row["grillAsked"] = false;
        var sessionGrill = Store["grillPropose"]?.GetValueKind() != System.Text.Json.JsonValueKind.False
            && Text(Store["grillKind"]) != "off"
            && row["grillSkipped"]?.GetValueKind() != System.Text.Json.JsonValueKind.True
            && string.IsNullOrEmpty(Text(source?["grillContext"]));
        if (sessionGrill && row["grillAsked"]?.GetValueKind() != System.Text.Json.JsonValueKind.True)
        {
            var docs = DocsFor(item.Folder);
            var wanted = Text(Store["grillKind"]);
            if (wanted == "docs" && docs.Count == 0) return new(false, "No docs in the folder to grill with");
            var kind = wanted == "me" ? "me" : (wanted == "docs" || docs.Count > 0 ? "docs" : "me");
            IReadOnlyList<string> questions;
            try
            {
                questions = await ComposeGrillRoundAsync(CoreItemJson(item), facts, kind, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException)
            {
                row["pendingAutoStart"] = null;
                Note(projectId, "Clarification interview unavailable: " + error.Message);
                Persist();
                return new(false, error.Message);
            }
            row["grillAsked"] = true;
            Note(projectId, $"Auto start: clarification interview ({kind}).");
            Persist();
            await TickAsync(projectId, cancellationToken).ConfigureAwait(false);
            return new(true, Details: new JsonObject
            {
                ["phase"] = "grill",
                ["job"] = null,
                ["facts"] = facts.DeepClone(),
                ["questions"] = new JsonArray([.. questions.Select(q => (JsonNode?)q)]),
                ["title"] = kind == "docs" ? "Grill with the docs" : "Grill me",
                ["kind"] = kind,
                ["clearJob"] = clearJob
            });
        }
        var opened = WorkOpenPlan(projectId, item, []);
        if (!opened.Ok)
        {
            row["pendingAutoStart"] = null;
            Persist();
            return new(false, opened.Reason);
        }
        var title = string.IsNullOrWhiteSpace(latest?.Direction) ? "Work from the folder" : latest!.Direction!.Trim();
        var detail = Text(source?["grillContext"]) is { Length: > 0 } grill
            ? title + "\n\nGrill discussion for this task:\n" + grill
            : title;
        row["jobId"] = null;
        row["holdApproval"] = true;
        row["approved"] = false;
        row["pendingAutoStart"] = null;
        Note(projectId, "Read the repo and latest changes. Plan ready for approval.");
        Persist();
        var payload = new JsonObject
        {
            ["title"] = title,
            ["detail"] = detail,
            ["revision_id"] = latest?.Id,
            ["timing"] = timing.Timing,
            ["deadlineAt"] = timing.DeadlineAt,
            ["goldModel"] = string.IsNullOrEmpty(gold) ? null : gold,
            ["source"] = string.IsNullOrEmpty(Text(source?["grillContext"])) ? null : "chat"
        };
        return new(true, Details: new JsonObject
        {
            ["phase"] = "plan",
            ["job"] = payload,
            ["facts"] = facts.DeepClone(),
            ["clearJob"] = clearJob
        });
    }, cancellationToken);

    public Task<OrchestratorWorkResult> ResumeAsync(string projectId, JsonObject? request = null,
        CancellationToken cancellationToken = default) => WithWorkContextAsync<OrchestratorWorkResult>(projectId, async () =>
    {
        if (string.IsNullOrWhiteSpace(projectId)) return new(false, "invalid data");
        var (item, job) = await WorkFindAsync(projectId, cancellationToken).ConfigureAwait(false);
        if (item is null) return new(false, "project not found");
        if (job is null) return new(false, "no running job");
        if (Text(job.Raw?["kind"]) != "research" && ProjectWorkspace.LinkedWorkspace(item.Folder) is null)
            return new(false, "Relink a real local project folder before Resume.");
        if (Text(job.Raw?["kind"]) != "research")
        {
            var tools = await CheckProjectPrerequisitesAsync(projectId, item.Folder, cancellationToken).ConfigureAwait(false);
            if (!tools.Ready) return PrerequisitesRefused(tools);
        }
        if ((request?["megaTaskId"] is not null || request?["checkpointId"] is not null) && job.ExecutionVersion != 2)
            return new(false, "The explicit checkpoint does not belong to this legacy job.");
        // Resume with no choice resumes the current work: its latest stopped MegaTask and checkpoint, even when an
        // older stopped one of the project still keeps its own (owner, 13 December 2026).
        if (request?["megaTaskId"] is null && request?["checkpointId"] is null && job.ExecutionVersion == 2
            && (Store["execution"]?["megaTasks"] as JsonArray ?? []).OfType<JsonObject>().LastOrDefault(mega =>
                Text(mega["projectId"]) == projectId && Text(mega["taskId"]) == job.Id
                && Text(mega["status"]) is "PAUSED" or "FAILED" && Text(mega["currentCheckpointId"]).Length > 0) is { } current)
        {
            request = request is null ? new JsonObject() : (JsonObject)request.DeepClone();
            request["megaTaskId"] = Text(current["id"]);
            request["checkpointId"] = Text(current["currentCheckpointId"]);
        }
        try
        {
            GoalSplitTrackIfComplete(projectId);
            if (GoalSplitRecord(projectId) is { } chain && Truthy(chain["chainPaused"])
                && (Text(chain["stage"]) is "built" or "merged" or "preparing" or "prepared" or "tasked"
                    || Text(chain["stage"]) == "proposed"
                    && Text(Bridge.Target(projectId, Text(chain["replacementMegaTaskId"]))["status"]) == "READY_FOR_APPROVAL"))
            {
                if (Text(request?["megaTaskId"]) is { Length: > 0 } requested && requested != Text(chain["replacementMegaTaskId"]))
                    return new(false, "MegaTask does not belong to the current job.");
                if (request?["checkpointId"] is not null)
                    return new(false, "The explicit checkpoint does not belong to this legacy job.");
                GoalSplitUnpause(projectId);
                await GoalSplitContinueProjectAsync(projectId, cancellationToken).ConfigureAwait(false);
                return new(true, Snapshot: await SnapshotAsync(projectId, cancellationToken).ConfigureAwait(false));
            }
            WorkReturnToBranch(projectId, item.Folder);
            if (WorkCatchUp(projectId, item.Folder, Text(request?["megaTaskId"])))
            {
                // Planwharf itself moved the folder, and nothing of the work was in it: no reason to ask the owner.
                request = (JsonObject)request!.DeepClone();
                request["confirmChanges"] = true;
            }
            if (Text(job.Raw?["kind"]) != "research")
                await ReadPlanSourcesAsync(projectId, AutonomyItemJson(item), Text(request?["megaTaskId"])).ConfigureAwait(false);
            var result = Bridge.Resume(CoreItemJson(item), CoreTaskJson(job), request ?? new JsonObject());
            if (result["ok"]?.GetValue<bool>() != true)
                return new(false, Text(result["reason"]), Details: result);
            GoalSplitUnpause(projectId);
            WorkCrewAgainAfterResume(projectId, Text(result["megaTaskId"]));
            return new(true, Snapshot: await TickAsync(projectId, cancellationToken).ConfigureAwait(false),
                MegaTaskId: Text(result["megaTaskId"]), Details: result);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException)
        { return new(false, error.Message); }
    }, cancellationToken);

    // True when the branch of stopped work, with nothing saved on it yet, was moved to what main holds now.
    bool WorkCatchUp(string projectId, string? folder, string megaTaskId)
    {
        if (_options.WorkPlan is not { } workPlan || ProjectWorkspace.LinkedWorkspace(folder) is not { } workFolder
            || (Store["execution"]?["megaTasks"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(mega => Text(mega["id"]) == megaTaskId) is not { } stopped
            || Text(stopped["projectId"]) != projectId || Text(stopped["status"]) is not ("PAUSED" or "FAILED")
            || workPlan.CatchUp(workFolder) is not { Length: > 0 } commit) return false;
        Note(projectId, Strings.Format("This work had nothing saved yet, so Planwharf moved it to the newest main, {0}.", commit[..7]));
        return true;
    }

    void WorkReturnToBranch(string projectId, string? folder)
    {
        if (_options.WorkPlan is { } workPlan && ProjectWorkspace.LinkedWorkspace(folder) is { } workFolder
            && workPlan.ReturnToWork(workFolder) is { Length: > 0 } moved)
            Note(projectId, Strings.Format("The folder was on the branch {0}. Planwharf went back to {1}, where this work is.", moved, workPlan.CurrentBranch(workFolder)));
    }

    // Work the crew started ("Let the crew do it") goes on with the crew after Resume: when a step then stops
    // part way, the lead names the rest and the crew continues, as before the stop. Without it, a resumed
    // job 45 stopped for good on the first partial step (2026-11-25). Port of crewAgainAfterResume.
    void WorkCrewAgainAfterResume(string projectId, string megaTaskId)
    {
        var mega = (Store["execution"]?["megaTasks"] as JsonArray ?? []).OfType<JsonObject>()
            .FirstOrDefault(item => Text(item["id"]) == megaTaskId);
        if (mega is null) return;
        if (Store["autonomy"] is not JsonObject autonomy) { autonomy = new JsonObject(); Store["autonomy"] = autonomy; }
        var previous = autonomy[projectId] as JsonObject ?? new JsonObject();
        if (AutonomyActive(projectId) && !Truthy(previous["stopReason"])) return;
        var byCrew = Text(mega["approvedBy"]) == "autonomy" || (Store["execution"]?["timeline"] as JsonArray ?? []).OfType<JsonObject>()
            .Any(item => Text(item["type"]) == "MEGATASK_APPROVED" && Text(item["reference"]?["megaTaskId"]) == megaTaskId
                && Text(item["summary"]).Contains("by the project autonomy setting", StringComparison.Ordinal));
        if (!byCrew) return;
        var settings = new JsonObject();
        foreach (var pair in Autonomy.CreateSettings(_sessionId, _now())) settings[pair.Key] = pair.Value?.DeepClone();
        settings["started"] = true;
        var approved = (previous["approved"] as JsonArray ?? []).Select(Text).Where(id => id.Length > 0).ToList();
        if (!approved.Contains(megaTaskId)) approved.Add(megaTaskId);
        settings["approved"] = new JsonArray(approved.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());
        settings["continued"] = (previous["continued"] as JsonArray)?.DeepClone() ?? new JsonArray();
        settings["evaluated"] = (previous["evaluated"] as JsonArray)?.DeepClone() ?? new JsonArray();
        autonomy[projectId] = settings;
        Note(projectId, Text(Store["mode"]) == "auto" ? "Resumed work the crew started: the crew carries on with it."
            : "Resumed work the crew started. Press Let the crew do it so the crew carries on when a step stops part way.");
        Persist();
    }

    sealed record WorkTiming(bool Ok, string? Reason = null, string Timing = "discretion", string? DeadlineAt = null);

    static WorkTiming WorkReadTiming(JsonObject? input)
    {
        if (Text(input?["timing"]) != "deadline") return new(true);
        var deadline = Text(input?["deadlineAt"]);
        if (string.IsNullOrEmpty(deadline) || !DateTimeOffset.TryParse(deadline, out var at))
            return new(false, "deadline required");
        return new(true, Timing: "deadline", DeadlineAt: at.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ"));
    }

    (bool Ok, string? Reason) WorkOpenPlan(string projectId, NotebookProject item, JsonArray? steps, NotebookTask? task = null)
    {
        var folder = ProjectWorkspace.LinkedWorkspace(item.Folder);
        if (string.IsNullOrEmpty(folder)) return (true, null);
        try
        {
            var planFile = GoalSplitPlanFile();
            var goal = item.Revisions?.LastOrDefault()?.Direction?.Trim() ?? "";
            // A part of a split goal (74b) works on the part's goal and on the part's own branch.
            var part = task is null ? null : GoalSplitForTask(projectId, task);
            if (part is not null) goal = Text(part["partGoal"]);
            if (WholeGoalForTask(projectId, task, goal) is not null && !planFile.RestoreWholeGoal(folder, goal))
                return (false, Strings.T("The whole goal could not be restored. Save or review local changes and the saved Parts section, then retry."));
            var roster = RosterRows(projectId);
            var crewSteps = (steps ?? []).OfType<JsonObject>().Select(sub =>
            {
                var title = Text(sub["title"]) is { Length: > 0 } named ? named : Text(sub["slice"]);
                var modelId = Text(sub["assignedModelId"]) is { Length: > 0 } assigned ? assigned : Text(sub["modelId"]);
                var label = Text(roster.FirstOrDefault(model => Text(model["id"]) == modelId)?["label"]);
                if (label.Length == 0) label = Text(sub["label"]);
                if (label.Length == 0) label = modelId.Length == 0 ? "unassigned" : modelId;
                var role = Text(sub["type"]) == "AUDIT" ? "Review" : Text(sub["type"]) == "RESEARCH" ? "Research"
                    : title.StartsWith("Verify the work independently", StringComparison.Ordinal) ? "Verify" : "Build";
                return new PlanStep(Role: role, Model: label, Title: title);
            }).ToArray();
            var prepared = planFile.Prepare(folder, new PlanPrepareOptions(Goal: goal, Steps: crewSteps,
                KeepWorkPlan: Options.KeepWorkPlan?.Invoke() ?? false, Branch: WholeGoalForTask(projectId, task, goal) is not null ? planFile.CurrentBranch(folder) : part is null ? null : Text(part["branch"]),
                PreviousUnfinished: WorkPreviousUnfinished(projectId, task?.Id)));
            if (!prepared.Ok) return (false, prepared.Reason);
            // Where the files went, or that the remote could not be read: the owner must see it.
            if (!string.IsNullOrEmpty(prepared.Chat)) Note(projectId, prepared.Chat);
            // On the branch of earlier work the plan's files may be old; on a new branch from main nothing is left to tell.
            if (_options.WorkPlan is not null)
                KeepPlanSources(projectId, planFile.ChangedOnMain(folder, goal + "\n" + PlanSourceNames(projectId, AutonomyItemJson(item), null), fetch: false));
            return (true, null);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException)
        {
            return (false, error.Message);
        }
    }

    // Whether the last work the crew started here, before this task, was left unfinished: not complete, with checks that
    // did not pass, or sent back by the lead and not accepted by the owner.
    public bool WorkPreviousUnfinished(string projectId, string? taskId)
    {
        var last = (Store["execution"]?["megaTasks"] as JsonArray ?? []).OfType<JsonObject>().LastOrDefault(mega =>
            Text(mega["projectId"]) == projectId && Text(mega["approvedMegaTaskId"]).Length > 0 && !Truthy(mega["detached"])
            && (taskId is null || Text(mega["taskId"]) != taskId));
        if (last is null) return false;
        if (Text(last["status"]) != "COMPLETE" || CheckOutcomes.HasUnmetRequiredChecks(AutonomyMegaCheckOutcomes(projectId, Text(last["id"])))) return true;
        return (Store["execution"]?["decisions"] as JsonArray ?? []).OfType<JsonObject>().Any(decision =>
            Text(decision["projectId"]) == projectId && Text(decision["id"]) == "review-loop-" + Text(last["id"]) && !AutonomyAccepts(decision));
    }

    bool WorkReleaseRunningJob(string projectId, NotebookProject item, JsonObject facts)
    {
        var job = (item.Tasks ?? []).FirstOrDefault(task => task.Status == "running");
        if (job is null) return false;
        var row = EntryRow(projectId);
        if (job.ExecutionVersion == 2)
        {
            var mega = Bridge.Find(projectId, job.Id);
            if (Text(mega?["status"]) == "RUNNING") Bridge.Stop(CoreItemJson(item), CoreTaskJson(job), Text(mega?["id"]));
            if (mega is not null && Text(mega["status"]) != "COMPLETE")
            {
                mega["status"] = "CANCELLED";
                Bridge.Event(projectId, "MEGATASK_CANCELLED", $"Replaced {Text(mega["title"])} with a new Start request.",
                    new JsonObject { ["megaTaskId"] = Text(mega["id"]) });
            }
            row["jobId"] = null; row["attemptId"] = null; row["megaTaskId"] = null; row["megaTask"] = null;
            row["subTasks"] = new JsonArray(); row["dispatch"] = new JsonArray(); row["approved"] = false;
            Persist();
            return true;
        }
        if (Text(row["status"]) == "watching" || (row["dispatch"] as JsonArray)?.OfType<JsonObject>().Any(part => part["pid"] is not null) == true)
            CoreApplyCheckpoint(item, job, facts["error"] is null ? facts : row["facts"] as JsonObject, "stop");
        row["jobId"] = null; row["attemptId"] = null; row["modelId"] = null;
        row["approved"] = false; row["holdApproval"] = false; row["resumeRequested"] = false; row["watchingSince"] = null;
        return true;
    }

    public Task<OrchestratorWorkResult> AddToWorkAsync(string projectId, JsonObject? request = null,
        CancellationToken cancellationToken = default) => WithWorkContextAsync<OrchestratorWorkResult>(projectId, async () =>
    {
        if (string.IsNullOrWhiteSpace(projectId)) return new(false, "invalid data");
        var (item, job) = await WorkFindAsync(projectId, cancellationToken).ConfigureAwait(false);
        if (item is null) return new(false, "project not found");
        if (ChatModeOf(projectId) == "talk") return new(false, "Talk mode does not allow additions.");
        if (job is null) return new(false, "no running job");
        var row = EntryRow(projectId);
        var megaId = Text(row["megaTaskId"]);
        if (megaId.Length == 0) megaId = Text(Bridge.Find(projectId, job.Id)?["id"]);
        if (megaId.Length == 0) return new(false, "no active work");
        var addition = Text(request?["addition"]);
        if (addition.Length == 0) addition = Text(request?["detail"]);
        if (string.IsNullOrWhiteSpace(addition)) return new(false, "addition required");
        try
        {
            var mega = Bridge.Target(projectId, megaId);
            var status = Text(mega["status"]);
            if (status == "COMPLETE") return new(false, "work is already complete");
            var stoppedAtCheckpoint = status == "FAILED" && Text(mega["currentCheckpointId"]).Length > 0;
            if (status is not ("RUNNING" or "PAUSED") && !stoppedAtCheckpoint) return new(false, "no running work");
            var spec = request?.DeepClone() as JsonObject ?? new JsonObject();
            spec["addition"] = addition.Trim();
            var added = Bridge.AppendAddition(CoreItemJson(item), CoreTaskJson(job), megaId, spec);
            if (added["ok"]?.GetValue<bool>() != true) return new(false, Text(added["reason"]), Details: added);
            var sub = added["subTask"] as JsonObject;
            var modelId = Text(sub?["assignedModelId"]);
            var label = RosterRows(projectId).FirstOrDefault(model => Text(model["id"]) == modelId);
            var modelLabel = Text(label?["label"]);
            if (modelLabel.Length == 0) modelLabel = modelId;
            Note(projectId, $"Added to this work: {Text(sub?["detail"])} ({modelLabel}).");
            row["authorizedSessionId"] = SessionId; row["approved"] = true; row["holdApproval"] = false;
            row["addition"] = null;
            if (status is "PAUSED" or "FAILED") GoalSplitUnpause(projectId);
            Persist();
            return new(true, Snapshot: await TickAsync(projectId, cancellationToken).ConfigureAwait(false),
                SubTask: sub?.DeepClone() as JsonObject);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException)
        { return new(false, error.Message); }
    }, cancellationToken);

    public Task<OrchestratorWorkResult> StopAsync(string projectId, string? megaTaskId = null,
        CancellationToken cancellationToken = default) => WithWorkContextAsync<OrchestratorWorkResult>(projectId, async () =>
    {
        if (string.IsNullOrWhiteSpace(projectId)) return new(false, "invalid data");
        var (item, job) = await WorkFindAsync(projectId, cancellationToken).ConfigureAwait(false);
        if (item is null) return new(false, "project not found");
        if (job is null) return new(false, "no running job");
        var row = EntryRow(projectId);
        if (!string.IsNullOrEmpty(megaTaskId) && job.ExecutionVersion != 2)
            return new(false, "The legacy job has no matching MegaTask stop target.");
        try
        {
            GoalSplitTrackIfComplete(projectId);
            if (GoalSplitRecord(projectId) is { } chain && Text(chain["stage"]) is "built" or "merged" or "preparing" or "prepared" or "tasked"
                && (string.IsNullOrEmpty(megaTaskId) || megaTaskId == Text(chain["replacementMegaTaskId"])))
            {
                GoalSplitPause(projectId, "OWNER_STOPPED", "The owner stopped the split chain. Continue when ready.");
                return new(true, Snapshot: await SnapshotAsync(projectId, cancellationToken).ConfigureAwait(false));
            }
            if (job.ExecutionVersion == 2)
                Bridge.Stop(CoreItemJson(item), CoreTaskJson(job), megaTaskId ?? Text(row["megaTaskId"]));
            else
            {
                if (Text(row["status"]) != "watching") return new(false, "nothing to stop");
                var facts = string.IsNullOrEmpty(item.Folder) ? row["facts"] as JsonObject : Inspect(item.Folder);
                if (facts?["error"] is not null) facts = row["facts"] as JsonObject;
                CoreApplyCheckpoint(item, job, facts, "stop");
                Persist();
            }
            GoalSplitPause(projectId, "OWNER_STOPPED", "The owner stopped the split chain. Continue when ready.");
            return new(true, Snapshot: await TickAsync(projectId, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException)
        { return new(false, error.Message); }
    }, cancellationToken);

    public Task<OrchestratorWorkResult> PauseAfterCurrentAsync(string projectId, string megaTaskId,
        CancellationToken cancellationToken = default) => WithWorkContextAsync<OrchestratorWorkResult>(projectId, async () =>
    {
        var (item, job) = await WorkFindAsync(projectId, cancellationToken).ConfigureAwait(false);
        if (item is null || job?.ExecutionVersion != 2) return new(false, "No running MegaTask on this project.");
        try
        {
            GoalSplitTrackIfComplete(projectId);
            if (GoalSplitRecord(projectId) is { } chain && Text(chain["stage"]) is "built" or "merged" or "preparing" or "prepared" or "tasked"
                && (string.IsNullOrEmpty(megaTaskId) || megaTaskId == Text(chain["replacementMegaTaskId"])))
            {
                GoalSplitPause(projectId, "OWNER_STOPPED", "The owner stopped the split chain. Continue when ready.");
                return new(true, Snapshot: await SnapshotAsync(projectId, cancellationToken).ConfigureAwait(false));
            }
            Bridge.Stop(CoreItemJson(item), CoreTaskJson(job), megaTaskId, true);
            GoalSplitPause(projectId, "OWNER_STOPPED", "The owner stopped the split chain. Continue when ready.");
            return new(true, Snapshot: await TickAsync(projectId, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException)
        { return new(false, error.Message); }
    }, cancellationToken);

    public Task<OrchestratorWorkResult> StopWorkerAsync(string projectId, int pid,
        CancellationToken cancellationToken = default) => WithWorkContextAsync<OrchestratorWorkResult>(projectId, async () =>
    {
        var (item, job) = await WorkFindAsync(projectId, cancellationToken).ConfigureAwait(false);
        if (item is null) return new(false, "project not found");
        var row = EntryRow(projectId);
        try
        {
            if (job?.ExecutionVersion != 2) return new(false, "Worker is no longer active on this project.");
            Bridge.StopWorker(CoreItemJson(item), CoreTaskJson(job), Text(row["megaTaskId"]), pid);
            return new(true, Snapshot: await TickAsync(projectId, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException)
        { return new(false, error.Message); }
    }, cancellationToken);

    public Task<OrchestratorWorkResult> ResetWorkAsync(string projectId,
        CancellationToken cancellationToken = default) => WithWorkContextAsync<OrchestratorWorkResult>(projectId, async () =>
    {
        if (string.IsNullOrWhiteSpace(projectId)) return new(false, "invalid data");
        var (item, job) = await WorkFindAsync(projectId, cancellationToken).ConfigureAwait(false);
        if (item is null) return new(false, "project not found");
        if (job is null) return new(false, "Nothing to reset on this project.");
        var row = EntryRow(projectId);
        try
        {
            var id = Text(row["megaTaskId"]);
            var mega = id.Length == 0 ? null : Bridge.Target(projectId, id);
            if (mega is not null && Text(mega["status"]) == "RUNNING")
                Bridge.Stop(CoreItemJson(item), CoreTaskJson(job), id);
            else if (CoreCollectPids(row).Any(pid => Options.IsProcessAlive?.Invoke(pid) == true))
                return new(false, "Worker is still active on this project.");
            if (mega is not null)
            {
                Bridge.DropWork(CoreItemJson(item), id);
                if (Text(mega["status"]) != "COMPLETE")
                {
                    mega["status"] = "CANCELLED";
                    Bridge.Event(projectId, "MEGATASK_CANCELLED", $"Replaced {Text(mega["title"])} with a new Start request.",
                        new JsonObject { ["megaTaskId"] = id });
                }
            }
            if (Store["autonomy"] is JsonObject autonomy && autonomy[projectId] is JsonObject settings && Truthy(settings["enabled"]))
                autonomy[projectId] = new JsonObject { ["enabled"] = false };
            row["jobId"] = null; row["attemptId"] = null; row["megaTaskId"] = null; row["megaTask"] = null;
            row["subTasks"] = new JsonArray(); row["dispatch"] = new JsonArray(); row["approved"] = false;
            row["checkpoint"] = null; row["pendingAutoStart"] = null; row["resumeRequested"] = false; row["holdApproval"] = false;
            row.Remove("goalSplit");
            row.Remove("goalSize");
            Note(projectId, "Work reset by the user. Files in the project folder were left as they are.");
            Persist();
            return new(true);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException)
        { return new(false, error.Message); }
    }, cancellationToken);

    // The crew of a new job, as decide() in orchestrator.js builds it: the steps the lead proposed, else the
    // workers picked from this project's team for the job. The C# engine passed no crew at all, so every job
    // stopped with "No eligible workers for the proposed MegaTask" whatever the team (owner, 5 December 2026).
    IReadOnlyList<JsonObject> DispatchPartsFor(NotebookProject item, NotebookTask task)
    {
        GoalSplitTrackBuilt(item.Id);
        var job = CoreTaskJson(task);
        if (!job.ContainsKey("timing") && task.Timing is not null) job["timing"] = task.Timing;
        if (!job.ContainsKey("source") && !string.IsNullOrEmpty(task.Source)) job["source"] = task.Source;
        var goldId = Text(job["goldModel"]?["id"]) is { Length: > 0 } stored ? stored : task.GoldModel?.Id ?? "";
        // PrepareTask may tick before returning its new task ID. Adopt that task before proposing,
        // so the original crew, rather than a newly selected team, is used even after a lost reply.
        if (EntryRow(item.Id)["goalSize"] is JsonObject pending && Text(pending["override"]) == "whole"
            && Text(pending["wholeStage"]) == "creating" && Text(pending["wholeTaskId"]).Length == 0
            && task.Id != Text(pending["wholeSourceTaskId"]) && task.Detail == Text(pending["wholeGoal"])
            && Text(pending["goalId"]) == GoalSplitting.GoalId(GoalSizeGoal(item)))
        {
            pending["wholeTaskId"] = task.Id;
            Persist();
        }
        if (WholeGoalForTask(item.Id, task, GoalSizeGoal(item)) is { } whole)
            return (whole["wholeCrew"] as JsonArray ?? []).OfType<JsonObject>().Select(member => (JsonObject)member.DeepClone()).ToList();
        // Part 1 of a split goal (74b): the crew of the replaced proposal, every build step held to the part's scope.
        if (GoalSplitForTask(item.Id, task) is { } split)
        {
            var partScope = (split["scope"] as JsonArray ?? []).Select(node => Text(node)).Where(path => path.Length > 0).ToList();
            var crew = (split["crew"] as JsonArray ?? []).OfType<JsonObject>().Select(member => (JsonObject)member.DeepClone()).ToList();
            if (crew.Count == 0) crew = [.. DispatchTeamFor(item, job)];
            foreach (var member in crew)
            {
                var worker = ModelRoles.AssignmentRole(member) == "worker";
                if (goldId.Length > 0 && worker) member["modelId"] = goldId;
                if (worker && Text(member["type"]) is "" or "IMPLEMENTATION" && partScope.Count > 0)
                    member["scope"] = GoalSplitScope(member["scope"] as JsonArray, partScope);
            }
            return crew;
        }
        if (job["proposedSubTasks"] is JsonArray { Count: > 0 } proposed)
            return [.. proposed.OfType<JsonObject>().Select(sub =>
            {
                var part = (JsonObject)sub.DeepClone();
                part["modelId"] = goldId.Length > 0 && ModelRoles.AssignmentRole(sub) == "worker" ? goldId : sub["assignedModelId"]?.DeepClone();
                part["slice"] = sub["title"]?.DeepClone();
                return part;
            })];
        return DispatchTeamFor(item, job);
    }

    IReadOnlyList<JsonObject> DispatchTeamFor(NotebookProject item, JsonObject job)
    {
        var facts = EntryRow(item.Id)["facts"] as JsonObject;
        var roster = new JsonArray(RosterRows(item.Id).Select(model => (JsonNode?)model.DeepClone()).ToArray());
        var options = new JsonObject
        {
            ["job"] = job.DeepClone(),
            ["usage"] = Store["usage"]?.DeepClone() ?? new JsonObject(),
            ["facts"] = facts?.DeepClone(),
            ["plans"] = PlansLive.DeepClone(),
            ["savingMode"] = SavingModeOf(item.Id)
        };
        var workers = OrchestratorTeamModels.PickWorkers(roster, options, IsLow);
        return [.. OrchestratorTeamModels.DispatchPlan(workers, job, facts).OfType<JsonObject>()];
    }

    // ---------------------------------------------------------------------------------------------
    // Job 75a: one prerequisite guard for every launch route (start, approval, resume, chat, autonomy,
    // pull-request fix and the dispatch before SpawnWorker). Research is excluded: it builds nothing.
    // ---------------------------------------------------------------------------------------------

    // A dispatch reuses a blocked/unknown check this recent; a Ready check is never reused so a
    // tool removed after start or approval always blocks at the next launch boundary.
    const long PrerequisiteReuseMs = 30_000;
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, (ProjectPrerequisiteReport Report, string? Folder, long At)> _prerequisiteChecks
        = new(StringComparer.Ordinal);

    async Task<ProjectPrerequisiteReport> RunPrerequisiteCheckAsync(string? folder, CancellationToken cancellationToken)
    {
        try
        {
            if (_options.CheckPrerequisites is { } check) return await check(folder, cancellationToken).ConfigureAwait(false);
            return await ProjectPrerequisites.CheckAsync(folder, null, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // A check that failed is unknown, never ready.
            return new ProjectPrerequisiteReport(folder, ProjectPrerequisiteState.Unknown, [],
                [new DiscoveryIssue(DiscoveryIssueKind.UnreadableDirectory, ".", "check_failed: " + error.Message)], "unknown", _now());
        }
    }

    // Checks the project's tools now and records the outcome on the project row for the window.
    public async Task<ProjectPrerequisiteReport> CheckProjectPrerequisitesAsync(string projectId, string? folder,
        CancellationToken cancellationToken = default, bool reuseRecent = false)
    {
        if (reuseRecent && _prerequisiteChecks.TryGetValue(projectId, out var recent)
            && !recent.Report.Ready
            && string.Equals(recent.Folder, folder, StringComparison.Ordinal)
            && Environment.TickCount64 - recent.At < PrerequisiteReuseMs) return recent.Report;
        var report = await RunPrerequisiteCheckAsync(folder, cancellationToken).ConfigureAwait(false);
        RecordPrerequisites(projectId, folder, report);
        return report;
    }

    void RecordPrerequisites(string projectId, string? folder, ProjectPrerequisiteReport report)
    {
        _prerequisiteChecks[projectId] = (report, folder, Environment.TickCount64);
        var row = EntryRow(projectId);
        var before = row["prerequisites"]?.ToJsonString();
        if (report.Ready) row.Remove("prerequisites");
        else
        {
            var json = ProjectPrerequisites.ToJson(report);
            // The check time alone is not a change worth a log line.
            var same = row["prerequisites"] is JsonObject old && Text(old["message"]) == Text(json["message"]);
            row["prerequisites"] = json;
            if (!same) Note(projectId, ProjectPrerequisites.Message(report));
        }
        if (before != row["prerequisites"]?.ToJsonString()) Persist();
    }

    // "Check again" from the window: checks, records, and never starts or approves anything.
    public Task<JsonObject> CheckPrerequisitesAgainAsync(string projectId, CancellationToken cancellationToken = default)
        => WithProjectGateAsync<JsonObject>(projectId, async () =>
    {
        if (string.IsNullOrWhiteSpace(projectId)) return new JsonObject { ["ok"] = false, ["reason"] = "invalid data" };
        var (item, _) = await WorkFindAsync(projectId, cancellationToken).ConfigureAwait(false);
        if (item is null) return new JsonObject { ["ok"] = false, ["reason"] = "project not found" };
        var report = await CheckProjectPrerequisitesAsync(projectId, item.Folder, cancellationToken).ConfigureAwait(false);
        return new JsonObject { ["ok"] = true, ["ready"] = report.Ready, ["prerequisites"] = ProjectPrerequisites.ToJson(report) };
    }, cancellationToken);

    // The refusal every explicit route returns: nothing started, the proposal and approval are kept.
    static OrchestratorWorkResult PrerequisitesRefused(ProjectPrerequisiteReport report) =>
        new(false, ProjectPrerequisites.Message(report) + "\n" + Strings.T("Nothing was started. Your proposal and approval are kept."),
            Details: new JsonObject { ["prerequisites"] = ProjectPrerequisites.ToJson(report) });

    // The sync guard for Execution's dispatch: a recent blocked/unknown check is reused, else the tools are checked now.
    string? PrerequisiteBlockForDispatch(string projectId, string? folder)
    {
        if (string.IsNullOrEmpty(folder)) return null;
        ProjectPrerequisiteReport report;
        if (_prerequisiteChecks.TryGetValue(projectId, out var recent)
            && !recent.Report.Ready
            && Environment.TickCount64 - recent.At < PrerequisiteReuseMs
            && string.Equals(recent.Folder, folder, StringComparison.Ordinal))
            report = recent.Report;
        else
        {
            report = Task.Run(() => RunPrerequisiteCheckAsync(folder, CancellationToken.None)).GetAwaiter().GetResult();
            RecordPrerequisites(projectId, folder, report);
        }
        return report.Ready ? null : ProjectPrerequisites.Message(report);
    }
}
