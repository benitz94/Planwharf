// Job 74a: the size gate. Before any implementation launch the lead judges whether the goal fits one pull
// request. This is not the parallel worker split (AutonomyPlanByLeadAsync): that shares one deliverable
// among workers, this asks whether the goal is several deliverables. See porting/jobs/74-split-big-goals.md.
using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace Planwharf.Engine;

public sealed partial class Orchestrator
{
    // Proceed false with no message means "wait": launch nothing, say nothing, ask again later.
    // Replacement: the goal was split (74b) and this proposal replaces the one the caller asked about; approve it
    // instead. StopReason is what autonomy records when it must stop.
    internal sealed record GoalSizeDecision(bool Proceed, string? Message, string? Replacement = null,
        string StopReason = "GOAL_TOO_BIG");

    /// <summary>
    /// Owner-only operation. Bind the request to the project, assessment goal ID and the current
    /// notebook task ID. Ok means ordinary approval succeeded (or this same override already did).
    /// A refusal returns Reason; MegaTaskId identifies the restored proposal when available.
    /// Retries may use the original request task ID, but only while the recorded replacement is current.
    /// Attempted/approved parts are refused: stop and review their work, then start a new goal explicitly.
    /// </summary>
    public Task<OrchestratorWorkResult> DoWholeGoalAsync(string projectId, string goalId, string taskId,
        CancellationToken cancellationToken = default)
        => WithWorkContextAsync<OrchestratorWorkResult>(projectId, async () =>
        {
            if (string.IsNullOrWhiteSpace(projectId))
                return new(false, Strings.T("This split goal is no longer current. Refresh the project and try again."));
            _wholeGoalBusy.TryAdd(projectId, 0);
            try { return await DoWholeGoalCoreAsync(projectId, goalId, taskId, cancellationToken).ConfigureAwait(false); }
            finally { _wholeGoalBusy.TryRemove(projectId, out _); }
        }, cancellationToken);

    readonly ConcurrentDictionary<string, byte> _wholeGoalBusy = new(StringComparer.Ordinal);

    Task<OrchestratorWorkResult> DoWholeGoalCoreAsync(string projectId, string goalId, string taskId,
        CancellationToken cancellationToken)
        => WithWorkContextAsync<OrchestratorWorkResult>(projectId, async () =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (item, task) = await WorkFindAsync(projectId, cancellationToken).ConfigureAwait(false);
        const string stale = "This split goal is no longer current. Refresh the project and try again.";
        if (item is null || task is null) return new(false, Strings.T(stale));
        var row = EntryRow(projectId);
        var saved = row["goalSize"] as JsonObject;
        var split = GoalSplitRecord(projectId);
        if (split is not null && (Text(split["goalId"]) != goalId || Text(split["parentTaskId"]) != Text(saved?["taskId"]))) split = null;
        if (string.IsNullOrWhiteSpace(taskId) || string.IsNullOrWhiteSpace(goalId)
            || saved is null || Text(saved["goalId"]) != goalId || GoalSplitting.GoalId(GoalSizeGoal(item)) != goalId
            || Text(saved["verdict"]) != GoalSplitting.TooBig)
            return new(false, Strings.T(stale));
        var folder = ProjectWorkspace.LinkedWorkspace(item.Folder);
        if (folder is null) return new(false, Strings.T(stale));
        var overriding = Text(saved["override"]) == "whole";
        if (!overriding)
        {
            if (task.Id != taskId || (task.Id != Text(saved["taskId"]) &&
                    (split is null || Text(split["goalId"]) != goalId || !GoalSplitIsPart(split, task)))
                || (split is not null && Text(split["folder"]) != folder))
                return new(false, Strings.T(stale));
            var current = Bridge.Find(projectId, task.Id);
            var currentId = current is null ? "" : Text(current["id"]);
            var hasResult = currentId.Length > 0 && (Store["execution"]?["results"] as JsonArray ?? []).OfType<JsonObject>()
                .Any(result => Text(result["megaTaskId"]) == currentId);
            if (current is null || (Text(current["status"]) != "READY_FOR_APPROVAL"
                    && !(Text(current["status"]) == "CANCELLED" && Text(current["cancelledReason"]) == "GOAL_SPLIT"
                        && split is not null && Text(split["parentTaskId"]) == task.Id && Text(split["stage"]) == "cancelled"))
                || Truthy(current["approvedAt"]) || Truthy(current["approvedMegaTaskId"]) || Truthy(current["completedAt"])
                || Truthy(current["detached"]) || hasResult || WholeGoalSubs(currentId).Any(sub =>
                    Text(sub["status"]) != "PENDING" || (sub["attemptIds"] as JsonArray)?.Count > 0 || Truthy(sub["resultId"])))
                return new(false, Strings.T("A part has already started or finished. Stop and review its work, then start a new whole goal to preserve that work."));
            if (_options.PrepareTask is null) return new(false, Strings.T("The whole-goal task cannot be created here."));
            var parentId = split is not null ? Text(split["parentMegaTaskId"]) : currentId;
            JsonObject parent;
            try { parent = Bridge.Target(projectId, parentId); }
            catch (InvalidOperationException) { return new(false, Strings.T(stale)); }
            if (Text(parent["taskId"]) != Text(saved["taskId"])) return new(false, Strings.T(stale));
            var subs = WholeGoalSubs(parentId);
            if (subs.Count == 0) return new(false, Strings.T(stale));
            var wholeGoal = GoalSizeGoal(item);
            // Restore plan.md before persisting the override so dirty-worktree or plan refusals
            // keep the parts card, Do it all at once button, and part-1 approval path intact.
            if (!GoalSplitPlanFile().RestoreWholeGoal(folder, wholeGoal))
                return new(false, Strings.T("The whole goal could not be restored. Save or review local changes and the saved Parts section, then retry."));
            var crew = new JsonArray();
            foreach (var sub in subs)
            {
                var member = (JsonObject)sub.DeepClone();
                member["modelId"] = sub["assignedModelId"]?.DeepClone();
                member["slice"] = sub["title"]?.DeepClone();
                member["dependsOn"] = new JsonArray((sub["dependencies"] as JsonArray ?? []).Select(id =>
                    (JsonNode?)JsonValue.Create(subs.FindIndex(candidate => Text(candidate["id"]) == Text(id)))).ToArray());
                crew.Add((JsonNode)member);
            }
            saved["wholeCrew"] = crew;
            saved["wholeGold"] = WholeGoalGold(projectId, split, task);
            saved["wholeSourceTaskId"] = taskId;
            saved["wholeSourceMegaTaskId"] = currentId;
            saved["wholeFolder"] = folder;
            saved["wholeGoal"] = wholeGoal;
            saved["wholeStage"] = "restoring";
            saved["override"] = "whole";
            Persist();
        }
        else if (Text(saved["wholeFolder"]) != folder ||
            (taskId != Text(saved["wholeSourceTaskId"]) && taskId != Text(saved["wholeTaskId"])) ||
            (task.Id != Text(saved["wholeSourceTaskId"]) && task.Id != Text(saved["wholeTaskId"]) &&
                !(Text(saved["wholeStage"]) == "creating" && task.Detail == Text(saved["wholeGoal"]))))
            return new(false, Strings.T(stale));
        try
        {
            if (Text(saved["wholeStage"]) == "restoring")
            {
                if (overriding && !GoalSplitPlanFile().RestoreWholeGoal(folder, Text(saved["wholeGoal"])))
                    return new(false, Strings.T("The whole goal could not be restored. Save or review local changes and the saved Parts section, then retry."));
                var source = Bridge.Target(projectId, Text(saved["wholeSourceMegaTaskId"]));
                if (Text(source["status"]) != "CANCELLED" || Text(source["cancelledReason"]) != "GOAL_SPLIT")
                    Bridge.CancelForWholeGoal(projectId, Text(saved["wholeSourceMegaTaskId"]), Text(saved["wholeSourceTaskId"]));
                row["megaTaskId"] = null;
                saved["wholeStage"] = "creating";
                foreach (var part in (saved["parts"] as JsonArray ?? []).OfType<JsonObject>()) part["status"] = "dropped";
                Persist();
            }
            if (Text(saved["wholeStage"]) == "creating")
            {
                if (task.Id != Text(saved["wholeSourceTaskId"]) && task.Detail == Text(saved["wholeGoal"]))
                    saved["wholeTaskId"] = task.Id;
                else
                {
                    if (_options.PrepareTask is null) return new(false, Strings.T("The whole-goal task cannot be created here."));
                    var made = await _options.PrepareTask(new OrchestratorLeadQuestions.TaskPreparationRequest(projectId,
                        Text(saved["wholeGoal"]), () => !IsShuttingDown && !cancellationToken.IsCancellationRequested,
                        saved["wholeGold"]?.DeepClone() as JsonObject), cancellationToken).ConfigureAwait(false);
                    if (!Truthy(made["ok"]) || Text(made["task"]?["id"]).Length == 0)
                        return new(false, Strings.T("The whole-goal task could not be created. Retry the same request."));
                    saved["wholeTaskId"] = Text(made["task"]?["id"]);
                }
                saved["wholeStage"] = "ready";
                Persist();
            }
            cancellationToken.ThrowIfCancellationRequested();
            (item, task) = await WorkFindAsync(projectId, cancellationToken).ConfigureAwait(false);
            if (item is null || task?.Id != Text(saved["wholeTaskId"]) || GoalSplitting.GoalId(GoalSizeGoal(item)) != goalId)
                return new(false, Strings.T(stale));
            var snapshot = await TickAsync(projectId, cancellationToken).ConfigureAwait(false);
            var proposal = Bridge.Find(projectId, task.Id);
            if (proposal is null) return new(false, Strings.T("The whole-goal proposal is not ready. Retry the same request."));
            var id = Text(proposal["id"]);
            if (Text(proposal["approvedMegaTaskId"]) == id)
                return new(true, Snapshot: snapshot, MegaTaskId: id);
            return await ApproveAsync(projectId, id, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException)
        { return new(false, error.Message); }
    }, cancellationToken);

    List<JsonObject> WholeGoalSubs(string megaTaskId) => (Store["execution"]?["subTasks"] as JsonArray ?? [])
        .OfType<JsonObject>().Where(sub => Text(sub["megaTaskId"]) == megaTaskId).ToList();

    JsonObject? WholeGoalGold(string projectId, JsonObject? split, NotebookTask task)
    {
        JsonObject? Normalize(JsonNode? node)
        {
            if (node is JsonObject obj) return (JsonObject)obj.DeepClone();
            if (node is not JsonValue val || !val.TryGetValue<string>(out var id) || string.IsNullOrWhiteSpace(id)) return null;
            var found = RosterRows(projectId).FirstOrDefault(model => Text(model["id"]) == id);
            return found is not null
                ? new JsonObject { ["id"] = id, ["label"] = found["label"]?.DeepClone(), ["provider"] = found["provider"]?.DeepClone(), ["cli"] = found["cli"]?.DeepClone() }
                : new JsonObject { ["id"] = id };
        }
        return Normalize(split?["goldModel"]) ?? Normalize(task.Raw?["goldModel"])
            ?? (task.GoldModel is { } gold ? new JsonObject { ["id"] = gold.Id, ["label"] = gold.Label, ["provider"] = gold.Provider } : null);
    }

    JsonObject? WholeGoalForTask(string projectId, NotebookTask? task, string? goal = null)
        => task is not null && EntryRow(projectId)["goalSize"] is JsonObject saved && Text(saved["override"]) == "whole"
            && Text(saved["wholeTaskId"]) == task.Id && (goal is null || Text(saved["goalId"]) == GoalSplitting.GoalId(goal)) ? saved : null;

    const int GoalSizeVersion = 1;
    const int GoalSizeScanLimit = 4000;
    const int GoalSizePromptFiles = 200;
    const string GoalSizeUnassessed = "unassessed";

    // Not persisted: after a restart a project with no matching record is judged again, once.
    readonly ConcurrentDictionary<string, byte> _goalSizeBusy = new(StringComparer.Ordinal);

    internal async Task<GoalSizeDecision> GoalSizeGateAsync(string projectId, NotebookProject item, NotebookTask task,
        JsonObject? mega, CancellationToken cancellationToken)
    {
        var proceed = new GoalSizeDecision(true, null);
        var wait = new GoalSizeDecision(false, null);
        if (Text(task.Raw?["kind"]) == "research") return proceed;
        var folder = ProjectWorkspace.LinkedWorkspace(item.Folder);
        var goal = GoalSizeGoal(item);
        var goalId = GoalSplitting.GoalId(goal);
        // A persisted owner override precedes both conversion and the already-split guard.
        if (EntryRow(projectId)["goalSize"] is JsonObject whole && Text(whole["override"]) == "whole"
            && Text(whole["goalId"]) == goalId
            && (task.Id == Text(whole["wholeSourceTaskId"]) || task.Id == Text(whole["wholeTaskId"])))
            return WholeGoalForTask(projectId, task) is not null && Text(whole["wholeStage"]) == "ready" ? proceed : wait;
        // 74b: a recorded part goal is not judged again; a split that stopped half way goes on from its stage.
        if (GoalSplitRecord(projectId) is { } split && folder is not null)
        {
            GoalSplitTrackBuilt(projectId);
            if (GoalSplitIsPart(split, task))
            {
                GoalSplitAdopt(projectId, split, task, mega);
                return proceed;
            }
            if (Text(split["parentTaskId"]) == task.Id && Text(split["goalId"]) == goalId && mega is not null
                && Text(mega["id"]) == Text(split["parentMegaTaskId"]))
                return await GoalSplitConvertAsync(projectId, task, mega, folder, goal, goalId, Text(split["message"]),
                    cancellationToken).ConfigureAwait(false);
        }
        // A detached or already approved MegaTask is not a new launch of this goal.
        if (mega is not null && (Truthy(mega["detached"]) || Text(mega["status"]) != "READY_FOR_APPROVAL")) return proceed;
        if (folder is null || goalId.Length == 0) return proceed;
        if (GoalSplitRecord(projectId) is { } done && Text(done["goalId"]) == goalId && GoalSplitStarted(done))
        {
            // A part that stopped with no worker alive (a blocked or failed step) may be finished by the lead's new
            // proposal: it goes on as that part, without a second judgement (owner, 12 December 2026, job 75 part 1).
            // The same for a part that finished and is not merged yet: the lead checks or completes it on its branch
            // (owner's Nakama, 31 December 2026).
            var finished = GoalSplitPartFinished(done);
            if (Text(done["stage"]) is "tasked" or "proposed" or "built" && (finished || GoalSplitPartStopped(done)))
            {
                var number = done["partNumber"]?.ToString() ?? "1";
                if (Text(done["stage"]) == "built") done["builtBefore"] = true;
                done["partTaskId"] = task.Id;
                done["stage"] = "tasked";
                done.Remove("heldMegaTaskId");
                GoalSplitUnpause(projectId);
                GoalSplitAdopt(projectId, done, task, mega);
                NoteOnce(projectId, "goal-split-recovery:" + goalId + ":" + task.Id, finished
                    ? $"Part {number} (\"{Text(done["partTitle"])}\") is finished; this work goes on with it, on branch {Text(done["branch"])}. The goal is not split again, and the next part starts once this one is merged."
                    : $"Part {number} (\"{Text(done["partTitle"])}\") stopped before it was finished; this work finishes it. The goal is not split again.");
                Persist();
                return proceed;
            }
            // Never split the same goal twice: another task for it waits until the owner starts the goal again.
            // The window reads the mark and offers that button in place of Approve.
            if (mega is not null) done["heldMegaTaskId"] = Text(mega["id"]);
            var held = $"This goal was already split into parts; part {done["partNumber"]?.ToString() ?? "1"} is \"{Text(done["partTitle"])}\". " +
                "Planwharf does not split it again or start other work for it. Press Start the goal again to have it judged anew.";
            NoteOnce(projectId, "goal-split-again:" + goalId + ":" + task.Id, held);
            Persist();
            return new(false, held, StopReason: "GOAL_ALREADY_SPLIT");
        }

        var row = EntryRow(projectId);
        if (row["goalSize"] is JsonObject saved && GoalSizeMatches(saved, goalId, task.Id))
        {
            if (Text(saved["verdict"]) != GoalSplitting.TooBig) return proceed;
            var again = Text(saved["message"]);
            if (mega is not null && Truthy(saved["partsWritten"]))
                return await GoalSplitConvertAsync(projectId, task, mega, folder, goal, goalId, again, cancellationToken)
                    .ConfigureAwait(false);
            NoteOnce(projectId, "goal-too-big:" + goalId, again);
            return new(false, again);
        }

        var lead = LeadModel();
        if (lead is null || _options.AskModel is null)
        {
            NoteOnce(projectId, "size-unjudged:" + goalId,
                "Planwharf could not judge the size of this goal (no lead model); it goes on as one piece.");
            return proceed;
        }

        // One judgement at a time per project: autonomy does not hold the project gate that Approve holds.
        if (!_goalSizeBusy.TryAdd(projectId, 0)) return wait;
        GoalSizeDecision decided;
        try
        {
            var (assessment, problem) = await GoalSizeAskAsync(projectId, item, task, mega, folder, goal, goalId, lead,
                cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (IsShuttingDown || !await GoalSizeCurrentAsync(projectId, task, mega, folder, goalId, cancellationToken)
                    .ConfigureAwait(false))
                return wait;
            decided = GoalSizeRecord(projectId, task, mega, folder, goal, goalId, assessment, problem);
        }
        finally { _goalSizeBusy.TryRemove(projectId, out _); }
        // 74b: suggestions saved safely, so part 1 replaces the whole goal. The 74a stop remains for anything else.
        var record = EntryRow(projectId)["goalSize"] as JsonObject;
        if (!decided.Proceed && mega is not null && Truthy(record?["partsWritten"]))
            return await GoalSplitConvertAsync(projectId, task, mega, folder, goal, goalId, decided.Message ?? "", cancellationToken)
                .ConfigureAwait(false);
        return decided;
    }

    static string GoalSizeGoal(NotebookProject item) => item.Revisions?.LastOrDefault()?.Direction?.Trim() ?? "";

    static bool GoalSizeMatches(JsonObject saved, string goalId, string taskId)
        => saved["version"] is JsonValue version && version.ToJsonString() == "1"
            && Text(saved["goalId"]) == goalId && Text(saved["taskId"]) == taskId
            && Text(saved["verdict"]) is GoalSplitting.Fits or GoalSplitting.TooBig or GoalSizeUnassessed
            && (Text(saved["verdict"]) != GoalSplitting.TooBig || Text(saved["message"]).Length > 0);

    // At most two rounds. A broken reply never becomes a judgement: it comes back as the problem.
    async Task<(SizeAssessment? Assessment, string Problem)> GoalSizeAskAsync(string projectId, NotebookProject item,
        NotebookTask task, JsonObject? mega, string folder, string goal, string goalId, JsonObject lead,
        CancellationToken cancellationToken)
    {
        string question;
        AssessContext context;
        try
        {
            var files = GoalSizeFiles(folder);
            var documents = Autonomy.ReadDocuments(folder, Autonomy.NamedDocuments(goal, files), file =>
            {
                try { return PlanSourceText(projectId, folder, file) is { } newer ? newer : _options.FileSystem is { } injected ? injected.ReadText(file) : File.ReadAllText(file); }
                catch { return null; }
            });
            var measured = GoalSplitting.Measure(documents);
            question = GoalSplitting.AssessPrompt(new AssessInput(item.Name, goal,
                [.. files.Take(GoalSizePromptFiles)], documents, GoalSizeSlices(projectId, mega), measured));
            // The branch is only this goal's when plan.md is for this goal.
            var plan = PlanFile.Parse(PlanFile.Read(folder));
            var branch = plan.Goal == PlanFile.Block(goal) ? plan.Branch : "";
            context = new AssessContext(goalId, branch, _now(), measured);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            return (null, "the question could not be prepared: " + AutonomyClip(error.Message, 200));
        }

        var itemJson = AutonomyItemJson(item);
        var problem = "";
        string? reply = null;
        for (var round = 0; round < 2; round++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ask = round == 0 ? question : Autonomy.CorrectReplyPrompt(question, problem, reply, ".");
            if (round > 0) AutonomyTell(projectId, "again", "the lead is asked again for the size of the goal: " + problem);
            OrchestratorLeadQuestions.LeadSpokenResponse spoken;
            try
            {
                spoken = await _options.AskModel!.AskModelAsync(new OrchestratorLeadQuestions.LeadAskInvocation(
                    Question: ask, Model: new OrchestratorLeadQuestions.Model(lead),
                    ProjectId: projectId, AskKey: "size:" + projectId,
                    Folder: folder, Github: null,
                    State: AutonomyBuildState(itemJson, goal), AllowActions: false), cancellationToken).ConfigureAwait(false);
            }
            // A provider's own timeout is a failed call; only the caller's cancellation goes up.
            catch (Exception error) when (!cancellationToken.IsCancellationRequested)
            {
                problem = "the lead call failed: " + AutonomyClip(error.Message, 200);
                continue;
            }
            var text = spoken.Answer ?? "";
            if (!string.IsNullOrEmpty(spoken.Failure))
            {
                var refused = ProviderRefusal.RefusalReason(text);
                if (refused is not null)
                {
                    ProviderRefusal.RecordRefusal(Store, Text(lead["id"]), refused, _now());
                    CoreNoteCredits(Text(lead["id"]), text);
                }
                return (null, "the lead could not answer: " + AutonomyClip(spoken.Failure, 200));
            }
            reply = text;
            var result = GoalSplitting.ParseAssessment(text, context);
            if (result.Assessment is not null) return (result.Assessment, "");
            problem = result.Problem;
        }
        return (null, problem);
    }

    // The goal, the task and the proposal must still be the ones that were judged.
    async Task<bool> GoalSizeCurrentAsync(string projectId, NotebookTask task, JsonObject? mega, string folder,
        string goalId, CancellationToken cancellationToken)
    {
        var (item, running) = await WorkFindAsync(projectId, cancellationToken).ConfigureAwait(false);
        if (item is null || running?.Id != task.Id) return false;
        if (GoalSplitting.GoalId(GoalSizeGoal(item)) != goalId) return false;
        if (ProjectWorkspace.LinkedWorkspace(item.Folder) != folder) return false;
        if (mega is null) return true;
        var current = Bridge.Find(projectId, task.Id);
        return current is not null && Text(current["id"]) == Text(mega["id"]) && Text(current["status"]) == "READY_FOR_APPROVAL";
    }

    GoalSizeDecision GoalSizeRecord(string projectId, NotebookTask task, JsonObject? mega, string folder, string goal,
        string goalId, SizeAssessment? assessment, string problem)
    {
        var tooBig = assessment?.Verdict == GoalSplitting.TooBig;
        var written = false;
        string? message = null;
        if (tooBig)
        {
            try { written = new PlanFile(null).WriteParts(folder, goal, assessment!); }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
            { written = false; }
            message = GoalSplitting.OwnerMessage(assessment!, written);
        }
        var record = new JsonObject
        {
            ["version"] = GoalSizeVersion,
            ["goalId"] = goalId,
            ["taskId"] = task.Id,
            ["megaTaskId"] = mega is null ? null : Text(mega["id"]),
            ["verdict"] = assessment?.Verdict ?? GoalSizeUnassessed,
            ["assessedAt"] = assessment?.AssessedAt ?? _now(),
            ["problem"] = assessment is null ? problem : null,
            ["partsWritten"] = written,
            ["parts"] = new JsonArray((assessment?.Parts ?? []).Select(part => (JsonNode?)new JsonObject
            {
                ["id"] = part.Id, ["title"] = part.Title, ["branch"] = part.Branch
            }).ToArray())
        };
        // Kept so a repeated approval or a restart says the same thing without asking again.
        if (message is not null) record["message"] = message;
        EntryRow(projectId)["goalSize"] = record;
        if (assessment is null)
            NoteOnce(projectId, "size-unjudged:" + goalId,
                $"Planwharf could not judge the size of this goal ({problem}); it goes on as one piece.");
        // With saved parts and a proposal, the split (74b) writes its own note; the 74a note is for a real stop.
        if (message is not null && !(written && mega is not null)) NoteOnce(projectId, "goal-too-big:" + goalId, message);
        Persist();
        return new(!tooBig, message);
    }

    IReadOnlyList<string> GoalSizeSlices(string projectId, JsonObject? mega)
    {
        var slices = mega is null
            ? (EntryRow(projectId)["dispatch"] as JsonArray ?? []).OfType<JsonObject>().Select(part => Text(part["slice"]))
            : (Store["execution"]?["subTasks"] as JsonArray ?? []).OfType<JsonObject>()
                .Where(sub => Text(sub["megaTaskId"]) == Text(mega["id"])).Select(sub => Text(sub["title"]));
        return [.. slices.Where(title => title.Length > 0)];
    }

    // Relative paths of the project's files, so a goal can name a document in a subfolder (the folder facts
    // list only the top level). Bounded, and links are not followed: nothing outside the folder is read.
    static List<string> GoalSizeFiles(string folder)
    {
        var found = new List<string>();
        var pending = new Queue<string>();
        pending.Enqueue(folder);
        var seen = 0;
        while (pending.Count > 0 && seen < GoalSizeScanLimit)
        {
            var directory = pending.Dequeue();
            try
            {
                foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos()
                             .OrderBy(info => info.Name, StringComparer.Ordinal))
                {
                    if (++seen > GoalSizeScanLimit) break;
                    if (entry.Name.StartsWith('.') || entry.LinkTarget is not null) continue;
                    if (entry is DirectoryInfo)
                    {
                        if (entry.Name is not ("node_modules" or "bin" or "obj")) pending.Enqueue(entry.FullName);
                    }
                    else found.Add(Path.GetRelativePath(folder, entry.FullName).Replace('\\', '/'));
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { /* skip what cannot be read */ }
        }
        return found;
    }

    // ==================== 74b: part 1 replaces the whole goal ====================
    // The row's "goalSplit" record is the durable state of one split. Its stage moves only forward:
    // preparing (record saved) -> prepared (part 1 branch and plan.md) -> cancelled (whole-goal proposal ended)
    // -> tasked (notebook task for part 1) -> proposed (its MegaTask) -> built (finished with a commit).
    // Every stage is persisted before the next starts, under the project gate, so a repeated approval, a tick,
    // a restart or a failure between stages resumes the same split and never splits or launches twice.

    const int GoalSplitVersion = 1;
    int _goalSplitTicking;
    readonly ConcurrentDictionary<string, byte> _goalSplitBusy = new(StringComparer.Ordinal);

    PlanFile GoalSplitPlanFile() => _options.WorkPlan ?? new PlanFile(null);

    JsonObject? GoalSplitRecord(string projectId)
        => EntryRow(projectId)["goalSplit"] is JsonObject record && record["version"]?.ToJsonString() == "1" ? record : null;

    // Beyond "prepared" the whole-goal proposal is gone: the goal counts as split.
    // The part's proposal was approved, a step of it blocked or failed, and no worker of it is still running. Steps
    // still pending behind the stopped one stay as they are: the new proposal replaces them.
    bool GoalSplitPartStopped(JsonObject record)
    {
        var id = Text(record["replacementMegaTaskId"]);
        if (id.Length == 0) return false;
        var subs = WholeGoalSubs(id);
        return !subs.Any(sub => Text(sub["status"]) == "RUNNING")
            && subs.Any(sub => Text(sub["status"]) is "BLOCKED" or "FAILED");
    }

    // Every step of the part ended well, whether or not its commit and its checks let it count as built.
    bool GoalSplitPartFinished(JsonObject record)
    {
        var id = Text(record["replacementMegaTaskId"]);
        var subs = id.Length == 0 ? [] : WholeGoalSubs(id);
        return subs.Count > 0 && subs.All(sub => Text(sub["status"]) == "COMPLETE");
    }

    // The running task is only a proposal of the lead that nobody approved: nothing of it has run.
    bool GoalSplitOnlyProposed(string projectId, NotebookTask task) =>
        Bridge.Find(projectId, task.Id) is { } mega && Text(mega["status"]) == "READY_FOR_APPROVAL" && !Truthy(mega["approvedMegaTaskId"]);

    static bool GoalSplitStarted(JsonObject record) => Text(record["stage"]) is "cancelled" or "tasked" or "proposed" or "built" or "merged" or "complete";

    // The part task: its recorded ID, or, before the ID came back, the new task carrying the part's exact detail.
    static bool GoalSplitIsPart(JsonObject record, NotebookTask task)
        => Text(record["partTaskId"]) is { Length: > 0 } id ? id == task.Id
            : Text(record["stage"]) is "cancelled" or "prepared" && task.Id != Text(record["parentTaskId"]) && task.Detail == Text(record["partDetail"]);

    // The split record whose part task this is, else null.
    JsonObject? GoalSplitForTask(string projectId, NotebookTask task)
        => WholeGoalForTask(projectId, task) is null && GoalSplitRecord(projectId) is { } record && GoalSplitIsPart(record, task) ? record : null;

    // The split record whose replacement proposal this MegaTask is, else null.
    JsonObject? GoalSplitForMega(string projectId, string megaTaskId)
        => GoalSplitRecord(projectId) is { } record && megaTaskId.Length > 0 && Text(record["replacementMegaTaskId"]) == megaTaskId
            ? record : null;

    // A replaced proposal names its replacement, so a caller holding the old ID is told which one to approve.
    string? GoalSplitReplacementFor(string projectId, string? megaTaskId)
        => GoalSplitRecord(projectId) is { } record && !string.IsNullOrEmpty(megaTaskId) && Text(record["parentMegaTaskId"]) == megaTaskId
            && Text(record["replacementMegaTaskId"]) is { Length: > 0 } replacement ? replacement : null;

    // Paths a part may change: inside one of the part's scope entries (a file or a folder).
    static bool GoalSplitInside(string file, IReadOnlyList<string> partScope)
    {
        static string Clean(string path) => path.Replace('\\', '/').Trim().TrimEnd('/');
        return partScope.Select(Clean).Any(scope => scope.Length > 0
            && (Clean(file) == scope || Clean(file).StartsWith(scope + "/", StringComparison.Ordinal)));
    }

    internal static JsonArray GoalSplitScope(JsonArray? files, IReadOnlyList<string> partScope)
    {
        var kept = (files ?? []).Select(node => Text(node)).Where(file => file.Length > 0 && GoalSplitInside(file, partScope)).Distinct().ToList();
        return new JsonArray([.. (kept.Count > 0 ? kept : partScope).Select(path => (JsonNode?)JsonValue.Create(path))]);
    }

    async Task<GoalSizeDecision> GoalSplitConvertAsync(string projectId, NotebookTask task, JsonObject mega, string folder,
        string goal, string goalId, string stopMessage, CancellationToken cancellationToken)
        => await WithProjectGateAsync(projectId, async () =>
        {
            if (!_goalSplitBusy.TryAdd(projectId, 0)) return new GoalSizeDecision(false, null);
            try
            {
                return await GoalSplitStepsAsync(projectId, task, mega, folder, goal, goalId, stopMessage, cancellationToken)
                    .ConfigureAwait(false);
            }
            finally { _goalSplitBusy.TryRemove(projectId, out _); }
        }, cancellationToken).ConfigureAwait(false);

    async Task<GoalSizeDecision> GoalSplitStepsAsync(string projectId, NotebookTask task, JsonObject mega, string folder,
        string goal, string goalId, string stopMessage, CancellationToken cancellationToken)
    {
        var row = EntryRow(projectId);
        GoalSizeDecision Fail(string reason)
        {
            var text = (stopMessage.Length > 0 ? stopMessage + "\n" : "") + "Part 1 could not start: " + reason;
            NoteOnce(projectId, "goal-split-failed:" + goalId + ":" + reason, text);
            Persist();
            return new(false, text);
        }
        // Read again inside the gate: another approval or tick may have moved the work on while this one waited.
        var (item, running) = await WorkFindAsync(projectId, cancellationToken).ConfigureAwait(false);
        if (item is null || running is null || GoalSplitting.GoalId(GoalSizeGoal(item)) != goalId
            || ProjectWorkspace.LinkedWorkspace(item.Folder) != folder)
            return new(false, null);
        var record = GoalSplitRecord(projectId);
        // The part task may already exist (made just before a failure or restart): carry on from the stage below.
        var partRunning = record is not null && Text(record["parentTaskId"]) == task.Id && GoalSplitIsPart(record, running);
        if (!partRunning && running.Id != task.Id) return new(false, null);
        if (record is null || Text(record["goalId"]) != goalId || Text(record["parentTaskId"]) != task.Id)
        {
            var current = Bridge.Find(projectId, task.Id);
            if (current is null || Text(current["id"]) != Text(mega["id"]) || Text(current["status"]) != "READY_FOR_APPROVAL"
                || Truthy(current["detached"]))
                return new(false, null);
            if (_options.PrepareTask is null) return Fail("Planwharf cannot create the task for part 1 here.");
            SizeAssessment? saved;
            try { saved = PlanFile.ParseParts(PlanFile.Parse(PlanFile.Read(folder)).PartsText); }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException) { saved = null; }
            if (saved is null || saved.GoalId != goalId || saved.Parts.Count == 0)
                return Fail("the saved parts in .planwharf/plan.md no longer match this goal.");
            var part = saved.Parts[0];
            var gold = task.Raw?["goldModel"] as JsonObject is { } rawGold ? (JsonObject)rawGold.DeepClone()
                : task.GoldModel is { } typed ? new JsonObject { ["id"] = typed.Id, ["label"] = typed.Label, ["provider"] = typed.Provider } : null;
            var detail = $"{part.Title}\n\n{part.Detail}\n\nScope: {string.Join(", ", part.Scope)}\n\n" +
                $"Part {part.Number} of {saved.Parts.Count} of a goal too big for one pull request (part {part.Id}, branch {part.Branch}). " +
                "Change only what this part needs; the other parts come later, each in its own pull request.";
            record = new JsonObject
            {
                ["version"] = GoalSplitVersion, ["goalId"] = goalId, ["goal"] = goal,
                ["parentTaskId"] = task.Id, ["parentMegaTaskId"] = Text(mega["id"]),
                ["partId"] = part.Id, ["partNumber"] = part.Number, ["partCount"] = saved.Parts.Count,
                ["partTitle"] = part.Title, ["partGoal"] = GoalSplitting.PartGoal(part), ["partDetail"] = detail,
                ["branch"] = part.Branch, ["folder"] = folder,
                ["scope"] = new JsonArray([.. part.Scope.Select(path => (JsonNode?)JsonValue.Create(path))]),
                ["crew"] = GoalSplitCrew(projectId, mega, part, detail), ["goldModel"] = gold,
                ["message"] = stopMessage, ["stage"] = "preparing", ["at"] = _now()
            };
            row["goalSplit"] = record;
            Persist();
        }
        var stage = Text(record["stage"]);
        if (stage == "preparing")
        {
            PlanPrepareResult prepared;
            try { prepared = GoalSplitPlanFile().PrepareFirstPart(folder, goal, Text(record["partId"])); }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
            { prepared = new(false, Reason: error.Message); }
            if (!prepared.Ok)
            {
                // Nothing was cancelled or created: the next approval may try again from the start.
                row.Remove("goalSplit");
                return Fail(prepared.Reason ?? "the branch for part 1 could not be prepared.");
            }
            record["stage"] = stage = "prepared";
            Persist();
        }
        if (stage == "prepared")
        {
            try
            {
                Bridge.CancelForGoalSplit(projectId, Text(record["parentMegaTaskId"]), task.Id,
                    $"Part 1 of {record["partCount"]?.ToString()}: {Text(record["partTitle"])}.");
            }
            catch (InvalidOperationException error) { return Fail(error.Message); }
            // The row no longer points at the cancelled proposal, so preparing the part task does not cancel it again.
            if (Text(row["megaTaskId"]) == Text(record["parentMegaTaskId"])) row["megaTaskId"] = null;
            record["stage"] = stage = "cancelled";
            Persist();
        }
        if (stage == "cancelled")
        {
            if (partRunning) record["partTaskId"] = running.Id;
            else
            {
                if (_options.PrepareTask is null) return Fail("Planwharf cannot create the task for part 1 here.");
                JsonObject made;
                try
                {
                    made = await _options.PrepareTask(new OrchestratorLeadQuestions.TaskPreparationRequest(projectId,
                        Text(record["partDetail"]), () => !IsShuttingDown, record["goldModel"]?.DeepClone() as JsonObject),
                        cancellationToken).ConfigureAwait(false);
                }
                catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException)
                { made = new JsonObject { ["ok"] = false, ["reason"] = error.Message }; }
                var madeId = Text(made["task"]?["id"]);
                if (!Truthy(made["ok"]) || madeId.Length == 0)
                    return Fail("the task for part 1 could not be created: " + (Text(made["reason"]) is { Length: > 0 } why ? why : "unknown reason"));
                record["partTaskId"] = madeId;
            }
            record["stage"] = stage = "tasked";
            Persist();
        }
        if (stage == "tasked")
        {
            // A tick proposes it exactly as any job: Propose(item, job, DispatchPartsFor(item, job)).
            await TickAsync(projectId, cancellationToken).ConfigureAwait(false);
            var replacement = Bridge.Find(projectId, Text(record["partTaskId"]));
            if (replacement is null)
                return Fail("no proposal for part 1 was made" + (Text(row["doing"]) is { Length: > 0 } doing ? ": " + doing : "."));
            record["replacementMegaTaskId"] = Text(replacement["id"]);
            record["stage"] = stage = "proposed";
            Note(projectId, $"Too big for one pull request: split into {record["partCount"]?.ToString()} parts. " +
                $"Part 1, \"{Text(record["partTitle"])}\", replaces the whole goal on branch {Text(record["branch"])}: Build, then Verify. " +
                "The other parts wait; nothing else starts.");
            Persist();
        }
        var proposal = Text(record["replacementMegaTaskId"]);
        return proposal.Length > 0 ? new(true, null, Replacement: proposal) : new(false, null);
    }

    // The part task or its proposal appeared without being recorded (a lost reply, a restart): record them now,
    // so the split is not made again and part 1 can be tracked to built.
    void GoalSplitAdopt(string projectId, JsonObject record, NotebookTask task, JsonObject? mega)
    {
        var changed = false;
        if (Text(record["partTaskId"]).Length == 0) { record["partTaskId"] = task.Id; changed = true; }
        if (Text(record["stage"]) is "cancelled" or "prepared") { record["stage"] = "tasked"; changed = true; }
        if (Text(record["stage"]) == "tasked" && mega is not null && Text(mega["taskId"]) == task.Id)
        {
            record["replacementMegaTaskId"] = Text(mega["id"]);
            record["stage"] = "proposed";
            changed = true;
        }
        if (changed) Persist();
    }

    // Part 1 keeps the crew the owner saw: the first builder builds the part (within its scope), every other step
    // (Verify, review) keeps its model and role. Gold is forced again when the part is dispatched.
    JsonArray GoalSplitCrew(string projectId, JsonObject mega, GoalPart part, string detail)
    {
        var subs = (Store["execution"]?["subTasks"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(sub => Text(sub["megaTaskId"]) == Text(mega["id"])).ToList();
        static bool Builds(JsonObject sub) => Text(sub["type"]) is "" or "IMPLEMENTATION"
            && !Text(sub["title"]).StartsWith("Verify the work independently", StringComparison.Ordinal);
        var builder = subs.FirstOrDefault(Builds);
        if (builder is null) return [];
        var scope = new JsonArray([.. part.Scope.Select(path => (JsonNode?)JsonValue.Create(path))]);
        var crew = new JsonArray((JsonNode)new JsonObject
        {
            ["modelId"] = Text(builder["assignedModelId"]), ["slice"] = part.Title, ["detail"] = detail,
            ["type"] = "IMPLEMENTATION", ["scope"] = scope, ["size"] = builder["size"]?.DeepClone()
        });
        foreach (var other in subs.Where(sub => !Builds(sub)))
            crew.Add((JsonNode)new JsonObject
            {
                ["modelId"] = Text(other["assignedModelId"]), ["slice"] = Text(other["title"]),
                ["detail"] = Text(other["detail"]) is { Length: > 0 } text ? text : Text(other["title"]),
                ["type"] = Text(other["type"]) is { Length: > 0 } type ? type : "IMPLEMENTATION",
                ["dependsOn"] = new JsonArray(Enumerable.Range(0, crew.Count).Select(index => (JsonNode?)JsonValue.Create(index)).ToArray())
            });
        return crew;
    }

    // A part is built only after Build and Verify complete with a commit on its branch.
    // Merge confirmation is a separate transition, never inferred from worker completion.
    static bool GoalSplitPartStarted(JsonObject record)
    {
        var startedKey = "part-started:" + Text(record["partId"]);
        return (record["startedKeys"] as JsonArray)?.Any(key => Text(key) == startedKey) == true;
    }

    void GoalSplitTrackIfComplete(string projectId)
    {
        if (GoalSplitRecord(projectId) is { } split && Text(split["stage"]) == "proposed"
            && Text(split["replacementMegaTaskId"]) is { Length: > 0 } megaId
            && Text(Bridge.Target(projectId, megaId)["status"]) == "COMPLETE")
            GoalSplitTrackBuilt(projectId);
    }

    IReadOnlyList<JsonObject> GoalSplitStepsToFix(string projectId, JsonObject record, JsonObject mega)
        => Truthy(record["chainPaused"]) || Text(Store["mode"]) != "auto" || !AutonomyActive(projectId)
            || Truthy(Store["autonomy"]?[projectId]?["stopReason"]) ? [] : Bridge.StepsToFix(mega);

    // The last check of a part found eight wrong texts and changed nothing, and the whole chain stopped for the owner
    // (30 December 2026). A part goes back to the step that found the mistake, at most twice; then it stops as before.
    async Task<bool> GoalSplitFixAsync(string projectId, CancellationToken cancellationToken)
    {
        if (GoalSplitRecord(projectId) is not { } record || Text(record["stage"]) != "proposed") return false;
        var megaId = Text(record["replacementMegaTaskId"]);
        var mega = (Store["execution"]?["megaTasks"] as JsonArray ?? []).OfType<JsonObject>()
            .FirstOrDefault(candidate => Text(candidate["id"]) == megaId && Text(candidate["projectId"]) == projectId);
        var checkpoint = Text(mega?["currentCheckpointId"]);
        if (mega is null || Text(mega["status"]) is not ("FAILED" or "PAUSED") || checkpoint.Length == 0
            || Text(EntryRow(projectId)["checkpoint"]?["reason"]) is not ("worker failure" or "blocked worker")) return false;
        var steps = GoalSplitStepsToFix(projectId, record, mega);
        if (steps.Count == 0) return false;
        // The crew looks at the folder as it is now, so files changed since the stop are no reason to ask. Another branch is.
        var folder = Text(record["folder"]);
        WorkReturnToBranch(projectId, folder);
        var here = GoalSplitPlanFile().CurrentBranch(folder);
        var round = Bridge.PrepareFix(mega, steps);
        var resumed = here != Text(record["branch"]) && (here.Length > 0 || GoalSplitPlanFile().IsGit(folder))
            ? new OrchestratorWorkResult(false, Strings.Format("the folder is on the branch {0}, not on {1}", here.Length > 0 ? here : "(none)", Text(record["branch"])))
            : await ResumeAsync(projectId, new JsonObject { ["megaTaskId"] = megaId, ["checkpointId"] = checkpoint, ["confirmChanges"] = true }, cancellationToken).ConfigureAwait(false);
        if (resumed.Ok)
        {
            Note(projectId, Strings.Format("A step found mistakes in this part. The crew corrects them (try {0} of {1}).", round, ExecutionBridge.MaxFixRounds));
            Persist();
            return true;
        }
        mega["fixRounds"] = ExecutionBridge.MaxFixRounds;
        Note(projectId, Strings.Format("The part could not go back to the crew for its corrections: {0}", resumed.Reason ?? ""));
        GoalSplitTrackBuilt(projectId);
        return true;
    }

    internal bool GoalSplitTrackBuilt(string projectId)
    {
        if (GoalSplitRecord(projectId) is not { } record || Text(record["stage"]) != "proposed") return false;
        var megaId = Text(record["replacementMegaTaskId"]);
        var mega = (Store["execution"]?["megaTasks"] as JsonArray ?? []).OfType<JsonObject>()
            .FirstOrDefault(candidate => Text(candidate["id"]) == megaId && Text(candidate["projectId"]) == projectId);
        if (mega is null) return false;
        var megaStatus = Text(mega["status"]);
        if (megaStatus is "FAILED" or "BLOCKED"
            || (megaStatus == "PAUSED" && Text(EntryRow(projectId)["checkpoint"]?["reason"]) is "worker failure" or "blocked worker"))
        {
            // One pause per failure: after Resume or Let the crew do it the owner's choice stands until the part runs again.
            if (Text(record["failedMegaTaskId"]) == megaId) return false;
            // The crew corrects its own mistakes first; the next step of the autonomy sends the part back.
            if (GoalSplitStepsToFix(projectId, record, mega).Count > 0) return false;
            record["failedMegaTaskId"] = megaId;
            GoalSplitPause(projectId, "PART_FAILED", "The split part failed or is blocked. Review it before continuing.");
            if (Store["autonomy"]?[projectId] is JsonObject settings && Truthy(settings["enabled"])
                && Text(settings["stopReason"]) != "GOAL_PART_FAILED")
                AutonomyStop(projectId, settings, "GOAL_PART_FAILED");
            return false;
        }
        if (record.Remove("failedMegaTaskId")) Persist();
        if (Text(mega["status"]) != "COMPLETE") return false;
        var subs = (Store["execution"]?["subTasks"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(sub => Text(sub["megaTaskId"]) == megaId).ToList();
        if (subs.Count == 0 || subs.Any(sub => Text(sub["status"]) != "COMPLETE")) return false;
        var checkOutcomes = GoalSplitMegaCheckOutcomes(mega);
        if (CheckOutcomes.HasUnmetRequiredChecks(checkOutcomes))
        {
            // Planwharf runs the project's tests itself before it stops the work; the next tick does that.
            if (_ownTestsRunning.ContainsKey(megaId) || OwnTestsDue(projectId, mega)) return false;
            // One pause per part, as for a failure: after Let the crew do it the owner's choice stands,
            // so a new goal can start instead of the same unmet checks stopping it again.
            if (Text(record["uncheckedMegaTaskId"]) == megaId) return false;
            record["uncheckedMegaTaskId"] = megaId;
            var partNumberForChecks = (int?)record["partNumber"] ?? 1;
            var summary = CheckOutcomes.FormatUnmetSummary(checkOutcomes) ?? "Required checks have not passed with an observed exit code 0.";
            GoalSplitPause(projectId, "CHECKS_UNMET",
                $"Part {partNumberForChecks} finished, but required checks are unmet and it is not marked built. {summary}");
            if (Store["autonomy"]?[projectId] is JsonObject settings && Truthy(settings["enabled"])
                && Text(settings["stopReason"]) != "CHECKS_UNMET")
                AutonomyStop(projectId, settings, "CHECKS_UNMET");
            return false;
        }
        var folder = Text(record["folder"]);
        var partId = Text(record["partId"]);
        var partNumber = (int?)record["partNumber"] ?? 1;
        var planFile = GoalSplitPlanFile();
        string commit;
        // The owner may have merged the part and gone back to main before its checks were read again: the commit is then
        // on the part's own branch (owner's AI_COMPANION_3D, 26 December 2026: part 2 never started, and nothing said why).
        try
        {
            commit = planFile.CurrentBranch(folder) == Text(record["branch"]) ? planFile.CommitNote(folder)
                : planFile.BranchCommit(folder, Text(record["branch"]));
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException)
        { commit = ""; }
        if (!System.Text.RegularExpressions.Regex.IsMatch(commit, @"\A[0-9a-fA-F]{7,40}\z"))
        {
            AutonomyTell(projectId, "part", $"part {partNumber} has no commit yet ({(commit.Length > 0 ? commit : "nothing new on its branch")})");
            NoteOnce(projectId, "goal-part-uncommitted:" + partId,
                $"Part {partNumber} finished, but no new commit was found on {Text(record["branch"])}; it is not marked built.");
            Persist();
            return false;
        }
        if (!planFile.UpdatePartStatus(folder, Text(record["goal"]), partId, "built", commit, again: Truthy(record["builtBefore"])))
        {
            NoteOnce(projectId, "goal-part-unsaved:" + partId, $"Part {partNumber} finished, but .planwharf/plan.md could not record it as built.");
            Persist();
            return false;
        }
        GoalSplitPartStatus(projectId, partId, "built", commit);
        record["stage"] = "built";
        record["commit"] = commit;
        record["builtAt"] = _now();
        record.Remove("builtBefore"); record.Remove("heldMegaTaskId");
        Note(projectId, $"Part {partNumber}, \"{Text(record["partTitle"])}\", is built at {commit}. The goal is not finished: " +
            $"the next part does not start until part {partNumber} is merged.");
        Persist();
        return true;
    }
    JsonObject? GoalSplitMegaCheckOutcomes(JsonObject mega) =>
        PaintMegaCheckOutcomes(mega);

    void GoalSplitPartStatus(string projectId, string partId, string status, string commit)
    {
        var parts = EntryRow(projectId)["goalSize"]?["parts"] as JsonArray;
        var part = parts?.OfType<JsonObject>().FirstOrDefault(p => Text(p["id"]) == partId);
        if (part is not null) { part["status"] = status; part["commit"] = commit; }
    }

    void GoalSplitPause(string projectId, string reason, string message)
    {
        if (GoalSplitRecord(projectId) is not { } record || Text(record["stage"]) == "complete"
            || Text(EntryRow(projectId)["goalSize"]?["override"]) == "whole") return;
        record["chainPaused"] = true;
        record["pauseReason"] = reason;
        var key = "part-paused:" + Text(record["partId"]) + ":" + reason;
        record["chainAlert"] = new JsonObject { ["key"] = key, ["type"] = "needs_owner", ["text"] = message, ["done"] = false };
        NoteOnce(projectId, key, message);
        Persist();
    }

    void GoalSplitUnpause(string projectId)
    {
        if (GoalSplitRecord(projectId) is not { } record) return;
        var pauseReason = Text(record["pauseReason"]);
        record["chainPaused"] = false;
        record.Remove("pauseReason");
        if (Store["autonomy"]?[projectId] is JsonObject settings && Truthy(settings["enabled"])
            && Text(settings["stopReason"]) is { Length: > 0 } stopReason
            && (stopReason == pauseReason || stopReason is "GOAL_PART_PR_CLOSED" or "GOAL_SPLIT_PAUSED" or "GOAL_PART_FAILED" or "CHECKS_UNMET"))
            settings["stopReason"] = null;
        Persist();
    }

    PrCommand GoalSplitPrCommand() => async (folder, command, args) =>
    {
        if (Options.RunCommand is not null)
        {
            var reply = await Options.RunCommand(command, args, new JsonObject { ["cwd"] = folder }).ConfigureAwait(false);
            return new PrCommandResult(PullRequestInt(reply?["status"]) ?? PullRequestInt(reply?["exitCode"]) ?? 1,
                Text(reply?["stdout"]), Text(reply?["stderr"]));
        }
        if (_options.WorkPlan is null) return await PrPanel.SpawnRun(folder, command, args).ConfigureAwait(false);
        var result = GoalSplitPlanFile().RunGh(folder, [.. args]);
        return new PrCommandResult(result.Ok ? 0 : 1, result.Stdout, result.Stderr);
    };

    public async Task<OrchestratorStateSnapshot> GoalSplitTickAsync(CancellationToken cancellationToken = default)
    {
        // One at a time: the monitor starts one at every tick, and slow ones queued up in front of the other work.
        if (!IsShuttingDown && Interlocked.Exchange(ref _goalSplitTicking, 1) == 0)
        {
            try
            {
                var plan = await _options.ReadPlan!(cancellationToken).ConfigureAwait(false);
                foreach (var project in plan.Projects ?? [])
                    await GoalSplitContinueProjectAsync(project.Id, cancellationToken).ConfigureAwait(false);
            }
            finally { Volatile.Write(ref _goalSplitTicking, 0); }
        }
        return await SnapshotAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    readonly ConcurrentDictionary<string, byte> _checksReadAgain = new(StringComparer.Ordinal);

    // The parts whose tests Planwharf is running now: a tick that came meanwhile stopped the part without their result
    // (owner's project Planwharf, 31 December 2026).
    readonly ConcurrentDictionary<string, byte> _ownTestsRunning = new(StringComparer.Ordinal);

    // The tests of a finished split part whose checks could not be confirmed have not been run by Planwharf yet.
    bool OwnTestsDue(string projectId, JsonObject mega) =>
        !Truthy(mega["ownRunTried"]) && Text(mega["status"]) == "COMPLETE" && Text(GoalSplitRecord(projectId)?["replacementMegaTaskId"]) == Text(mega["id"])
        && ProjectWorkspace.LinkedWorkspace(Text(GoalSplitRecord(projectId)?["folder"])) is { } folder
        && (_options.RunChecks is not null || ProjectChecks.HasTests(folder))
        && CheckOutcomes.HasUnmetRequiredChecks(PaintMegaCheckOutcomes(mega));

    // A part is not evaluated by the lead, so its unconfirmed checks stopped it at once (owner's AI_COMPANION_3D,
    // 23 December 2026: every test had passed). Once per finished part, Planwharf runs the tests and that decides.
    async Task GoalSplitRunOwnTestsAsync(string projectId, CancellationToken cancellationToken)
    {
        var megaId = Text(GoalSplitRecord(projectId)?["replacementMegaTaskId"]);
        var mega = megaId.Length == 0 ? null : (Store["execution"]?["megaTasks"] as JsonArray ?? []).OfType<JsonObject>()
            .FirstOrDefault(candidate => Text(candidate["id"]) == megaId && Text(candidate["projectId"]) == projectId);
        if (mega is null || !OwnTestsDue(projectId, mega)) return;
        if (!_ownTestsRunning.TryAdd(megaId, 0)) return;
        try
        {
            mega["ownRunTried"] = true;
            JsonObject? checks;
            Note(projectId, RunsTestsNow);
            using var checking = new ReadyEnds(this, projectId);
            ReadyOver(projectId);
            ReadyStep(projectId, "tests");
            try { checks = await AutonomyRunChecksAsync(Text(GoalSplitRecord(projectId)!["folder"]), cancellationToken, projectId).ConfigureAwait(false); }
            catch (OperationCanceledException) { mega.Remove("ownRunTried"); throw; }
            catch (Exception error) { Diary.Log("the project's own tests: " + error); checks = null; }
            if (checks is not null) NoteOwnRun(projectId, megaId, checks);
        }
        finally { _ownTestsRunning.TryRemove(megaId, out _); }
    }

    // Finished work whose checks were unmet is read once more after every start: a later version may understand its log
    // better, and nothing else looks at finished work, which has no Resume (owner's AI_COMPANION_3D, 23 December 2026).
    // When the checks are met now, a part stopped only for them goes on.
    void ReadUnmetChecksAgain(string projectId)
    {
        var split = GoalSplitRecord(projectId);
        var megaId = Text(EntryRow(projectId)["megaTaskId"]);
        if (megaId.Length == 0 || !_checksReadAgain.TryAdd(megaId, 0)) return;
        var mega = (Store["execution"]?["megaTasks"] as JsonArray ?? []).OfType<JsonObject>()
            .FirstOrDefault(candidate => Text(candidate["id"]) == megaId && Text(candidate["projectId"]) == projectId);
        if (mega is null || Text(mega["status"]) != "COMPLETE")
        {
            _checksReadAgain.TryRemove(megaId, out _);
            return;
        }
        if (!(CheckOutcomes.HasUnmetRequiredChecks(mega["checkOutcomes"] as JsonObject) || Text(split?["uncheckedMegaTaskId"]) == megaId)
            || CheckOutcomes.HasUnmetRequiredChecks(PaintMegaCheckOutcomes(mega))) return;
        Note(projectId, "The checks of the finished work were read again: they passed.");
        if (split is not null && Text(split["replacementMegaTaskId"]) == megaId && Text(split["uncheckedMegaTaskId"]) == megaId)
        {
            split.Remove("uncheckedMegaTaskId");
            if (Truthy(split["chainPaused"]) && Text(split["pauseReason"]) == "CHECKS_UNMET")
            {
                split.Remove("chainAlert");
                GoalSplitUnpause(projectId);
            }
        }
        Persist();
    }

    // A part that finished without a commit paused the chain. The owner then committed it with the Commit button and merged
    // it, and nothing looked again: the next part never started (owner's job 80c, 28 December 2026).
    void GoalSplitCommittedLater(string projectId)
    {
        if (GoalSplitRecord(projectId) is not { } record || !Truthy(record["chainPaused"])
            || Text(record["pauseReason"]) != "GOAL_PART_NOT_BUILT" || !GoalSplitTrackBuilt(projectId)) return;
        GoalSplitUnpause(projectId);
        if (Store["autonomy"]?[projectId] is JsonObject settings && Truthy(settings["enabled"]) && !Truthy(settings["stopReason"]))
            settings["stopReason"] = "GOAL_PART_BUILT";
        Persist();
    }

    internal Task<bool> GoalSplitContinueProjectAsync(string projectId, CancellationToken cancellationToken)
        => WithWorkContextAsync(projectId, async () =>
        {
            if (!_goalSplitBusy.TryAdd(projectId, 0)) return false;
            try { return await GoalSplitContinueCoreAsync(projectId, cancellationToken).ConfigureAwait(false); }
            finally { _goalSplitBusy.TryRemove(projectId, out _); }
        }, cancellationToken);

    async Task<bool> GoalSplitContinueCoreAsync(string projectId, CancellationToken cancellationToken)
    {
        if (IsShuttingDown) return false;
        await GoalSplitRunOwnTestsAsync(projectId, cancellationToken).ConfigureAwait(false);
        ReadUnmetChecksAgain(projectId);
        GoalSplitCommittedLater(projectId);
        if (GoalSplitRecord(projectId) is not { } record
            || Truthy(record["chainPaused"]) || Text(EntryRow(projectId)["goalSize"]?["override"]) == "whole") return false;
        var (item, task) = await WorkFindAsync(projectId, cancellationToken).ConfigureAwait(false);
        var folder = Text(record["folder"]);
        var goal = Text(record["goal"]);
        if (item is null || task is null || ProjectWorkspace.LinkedWorkspace(item.Folder) != folder
            || GoalSplitting.GoalId(GoalSizeGoal(item)) != Text(record["goalId"])) return false;
        var currentStage = Text(record["stage"]);
        // A proposal nobody approved does not hold the chain: when the part is merged, the next part takes its place.
        var replaced = currentStage is "built" or "merged" && task.Id != Text(record["partTaskId"]) && GoalSplitOnlyProposed(projectId, task);
        if (currentStage is "built" or "merged" or "proposed" or "tasked" && task.Id != Text(record["partTaskId"]) && !replaced) return false;
        if (currentStage is "preparing" or "prepared" && (int?)record["partNumber"] >= 2
            && task.Id != Text(record["previousTaskId"]) && !GoalSplitIsPart(record, task)) return false;
        var settings = Store["autonomy"]?[projectId] as JsonObject;
        var autonomous = Truthy(settings?["enabled"]);
        void Fail(string reason, string message, string stop = "GOAL_SPLIT_PAUSED")
        {
            GoalSplitPause(projectId, reason, message);
            if (autonomous) AutonomyStop(projectId, settings!, stop);
        }
        try
        {
            GoalSplitTrackBuilt(projectId);
            if (Truthy(record["chainPaused"])) return false;
            var stage = Text(record["stage"]);
            if (stage == "built")
            {
                var pr = await PrPanel.ReadBranchPullRequestAsync(folder, Text(record["branch"]), GoalSplitPrCommand()).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (Truthy(record["chainPaused"]) || IsShuttingDown) return false;
                if (pr.ClosedWithoutMerge)
                {
                    Fail("PR_CLOSED", "The part pull request was closed without merging. Review it before continuing.", "GOAL_PART_PR_CLOSED");
                    return false;
                }
                if (!pr.Merged || !DateTimeOffset.TryParse(pr.MergedAt, out _)) return false;
                if (!GoalSplitPlanFile().UpdatePartStatus(folder, goal, Text(record["partId"]), "merged", Text(record["commit"])))
                { Fail("PLAN_CHANGED", "The merged part could not be saved in the work plan. Review the saved parts."); return false; }
                GoalSplitPartStatus(projectId, Text(record["partId"]), "merged", Text(record["commit"]));
                record["stage"] = stage = "merged";
                record["mergedAt"] = pr.MergedAt;
                Persist();
            }
            if (stage == "merged")
            {
                var assessment = PlanFile.ParseParts(PlanFile.Parse(PlanFile.Read(folder)).PartsText);
                if (assessment is null || assessment.GoalId != Text(record["goalId"]))
                { Fail("PLAN_CHANGED", "The saved parts no longer match this goal."); return false; }
                var next = GoalSplitting.NextReadyPart(assessment);
                if (next is null)
                {
                    if (!GoalSplitting.AllPartsMerged(assessment))
                    { Fail("DEPENDENCIES", "No next part is ready. Review the unmerged parts and their dependencies."); return false; }
                    var latestMegaId = Text(record["replacementMegaTaskId"]);
                    var latestMega = latestMegaId.Length == 0 ? null : (Store["execution"]?["megaTasks"] as JsonArray ?? []).OfType<JsonObject>()
                        .FirstOrDefault(candidate => Text(candidate["id"]) == latestMegaId && Text(candidate["projectId"]) == projectId);
                    if (latestMega is not null)
                    {
                        var latestChecks = GoalSplitMegaCheckOutcomes(latestMega);
                        if (CheckOutcomes.HasUnmetRequiredChecks(latestChecks))
                        {
                            var unmetSummary = CheckOutcomes.FormatUnmetSummary(latestChecks)
                                ?? "Required checks have not passed with an observed exit code 0.";
                            Fail("CHECKS_UNMET",
                                $"All parts are merged, but required checks on the latest part are unmet. {unmetSummary}",
                                "CHECKS_UNMET");
                            return false;
                        }
                    }
                    var key = "goal-merged:" + assessment.GoalId;
                    var message = GoalSplitting.AllPartsMergedMessage(assessment.Parts.Count);
                    record["stage"] = "complete";
                    record["chainAlert"] = new JsonObject { ["key"] = key, ["type"] = "done", ["text"] = message, ["done"] = true };
                    NoteOnce(projectId, key, message);
                    if (autonomous) AutonomyStop(projectId, settings!, "GOAL_REACHED");
                    Persist();
                    return false;
                }
                if (autonomous && (settings!["approved"] as JsonArray)?.Count >= Autonomy.LIMITS.MaxMegaTasks)
                { Fail("MEGATASK_LIMIT", "The split chain reached the MegaTask limit.", "MEGATASK_LIMIT"); return false; }
                if (replaced) Note(projectId, $"The proposal \"{task.Title}\" was set aside: part {record["partNumber"]?.ToString()} is merged, so the next part starts.");
                record["previousTaskId"] = task.Id;
                record.Remove("heldMegaTaskId"); record.Remove("builtBefore");
                record["previousNumber"] = record["partNumber"]?.DeepClone();
                record["partId"] = next.Id;
                record["partNumber"] = next.Number;
                record["partTitle"] = next.Title;
                record["partGoal"] = GoalSplitting.PartGoal(next);
                record["partDetail"] = $"{next.Title}\n\n{next.Detail}\n\nScope: {string.Join(", ", next.Scope)}\n\nPart {next.Number} of {assessment.Parts.Count} (part {next.Id}, branch {next.Branch}).";
                record["branch"] = next.Branch;
                record["scope"] = new JsonArray([.. next.Scope.Select(path => (JsonNode?)JsonValue.Create(path))]);
                var crew = record["crew"] as JsonArray;
                if (crew?.FirstOrDefault() is JsonObject builder)
                {
                    builder["slice"] = next.Title; builder["detail"] = record["partDetail"]?.DeepClone();
                    builder["scope"] = record["scope"]?.DeepClone();
                }
                record.Remove("partTaskId"); record.Remove("replacementMegaTaskId"); record.Remove("commit");
                record["stage"] = stage = "preparing";
                Persist();
            }
            // Part one uses its original conversion pipeline; continuation owns only later parts.
            if ((int?)record["partNumber"] < 2) return false;
            if (stage == "preparing")
            {
                var prepared = GoalSplitPlanFile().PrepareNextPart(folder, goal, Text(record["partId"]));
                if (!prepared.Ok) { Fail("PREPARE_FAILED", "The next part could not start: " + prepared.Reason); return false; }
                record["stage"] = stage = "prepared";
                Persist();
            }
            if (stage == "prepared")
            {
                // A lost task-creation reply is recovered from the notebook before another task is made.
                if (task.Detail == Text(record["partDetail"])) record["partTaskId"] = task.Id;
                else
                {
                    if (_options.PrepareTask is null) { Fail("TASK_FAILED", "The next part task cannot be created here."); return false; }
                    var made = await _options.PrepareTask(new OrchestratorLeadQuestions.TaskPreparationRequest(projectId,
                        Text(record["partDetail"]), () => !IsShuttingDown && !Truthy(record["chainPaused"]),
                        record["goldModel"]?.DeepClone() as JsonObject), cancellationToken).ConfigureAwait(false);
                    if (!Truthy(made["ok"]) || Text(made["task"]?["id"]).Length == 0)
                    { Fail("TASK_FAILED", "The next part task could not be created: " + Text(made["reason"])); return false; }
                    record["partTaskId"] = Text(made["task"]?["id"]);
                }
                record["stage"] = stage = "tasked";
                Persist();
            }
            if (stage == "tasked")
            {
                await TickAsync(projectId, cancellationToken).ConfigureAwait(false);
                var mega = Bridge.Find(projectId, Text(record["partTaskId"]));
                if (mega is null) { Fail("TASK_FAILED", "The next part proposal could not be created."); return false; }
                record["replacementMegaTaskId"] = Text(mega["id"]);
                record["stage"] = stage = "proposed";
                Persist();
            }
            var startedKey = "part-started:" + Text(record["partId"]);
            if (stage != "proposed" || (record["startedKeys"] as JsonArray)?.Any(key => Text(key) == startedKey) == true) return false;
            cancellationToken.ThrowIfCancellationRequested();
            if (Truthy(record["chainPaused"]) || IsShuttingDown) return false;
            var target = Text(record["replacementMegaTaskId"]);
            var proposal = Bridge.Target(projectId, target);
            if (Text(proposal["status"]) == "READY_FOR_APPROVAL")
            {
                if (autonomous)
                {
                    using var ready = new ReadyEnds(this, projectId);
                    if ((settings!["approved"] as JsonArray)?.Count >= Autonomy.LIMITS.MaxMegaTasks
                        && !(settings["approved"] as JsonArray)!.Any(id => Text(id) == target))
                    { Fail("MEGATASK_LIMIT", "The split chain reached the MegaTask limit.", "MEGATASK_LIMIT"); return false; }
                    var fresh = await WorkFindAsync(projectId, cancellationToken).ConfigureAwait(false);
                    if (fresh.Item is null || fresh.Job?.Id != Text(record["partTaskId"])
                        || GoalSplitting.GoalId(GoalSizeGoal(fresh.Item)) != Text(record["goalId"])) return false;
                    var itemJson = AutonomyItemJson(fresh.Item);
                    ReadyStep(projectId, "crew");
                    if (!await AutonomyPlanByLeadAsync(projectId, itemJson, target, cancellationToken).ConfigureAwait(false))
                        await AutonomyAssignByLeadAsync(projectId, itemJson, target, cancellationToken).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (Truthy(record["chainPaused"]) || !ReferenceEquals(settings, Store["autonomy"]?[projectId])
                        || !Truthy(settings["enabled"])
                        || (Truthy(settings["stopReason"]) && Text(settings["stopReason"]) != "GOAL_PART_BUILT")) return false;
                    ReadyStep(projectId, "start");
                    // Job 75a: the next part waits for the project's tools like any other approval.
                    if (!(await CheckProjectPrerequisitesAsync(projectId, fresh.Item.Folder, cancellationToken, reuseRecent: true).ConfigureAwait(false)).Ready)
                        return false;
                    Bridge.Approve(projectId, target, JsonValue.Create("autonomy-setting"));
                }
                else
                {
                    var approved = await ApproveAsync(projectId, target, cancellationToken: cancellationToken).ConfigureAwait(false);
                    if (!approved.Ok) { Fail("APPROVAL_FAILED", "The next part could not be approved: " + approved.Reason); return false; }
                }
            }
            else if (Text(proposal["status"]) is not ("RUNNING" or "COMPLETE")) return false;
            if (autonomous)
            {
                var approved = settings!["approved"] as JsonArray;
                if (approved is null) settings["approved"] = approved = new JsonArray();
                if (!approved.Any(id => Text(id) == target)) approved.Add((JsonNode)JsonValue.Create(target));
                settings["stopReason"] = null;
            }
            var keys = record["startedKeys"] as JsonArray;
            if (keys is null) record["startedKeys"] = keys = new JsonArray();
            keys.Add((JsonNode)JsonValue.Create(startedKey));
            var number = (int)record["partNumber"]!;
            var part = new GoalPart(number, Text(record["partId"]), Text(record["partTitle"]), "", [], [], Text(record["branch"]));
            var announcement = GoalSplitting.PartMergedStartedMessage((int)record["previousNumber"]!, (int)record["partCount"]!, part);
            record["chainAlert"] = new JsonObject { ["key"] = startedKey, ["type"] = "started", ["text"] = announcement, ["done"] = false };
            NoteOnce(projectId, startedKey, announcement);
            Persist();
            return true;
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
        { Fail("CONTINUATION_FAILED", "The split chain paused: " + error.Message); return false; }
    }

}
