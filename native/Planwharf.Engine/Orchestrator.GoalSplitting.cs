// Job 74a: the size gate. Before any implementation launch the lead judges whether the goal fits one pull
// request. This is not the parallel worker split (AutonomyPlanByLeadAsync): that shares one deliverable
// among workers, this asks whether the goal is several deliverables. See porting/jobs/74-split-big-goals.md.
using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace Planwharf.Engine;

public sealed partial class Orchestrator
{
    // Proceed false with no message means "wait": launch nothing, say nothing, ask again later.
    internal sealed record GoalSizeDecision(bool Proceed, string? Message);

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
        // A detached or already approved MegaTask is not a new launch of this goal.
        if (mega is not null && (Truthy(mega["detached"]) || Text(mega["status"]) != "READY_FOR_APPROVAL")) return proceed;
        var folder = ProjectWorkspace.LinkedWorkspace(item.Folder);
        var goal = GoalSizeGoal(item);
        var goalId = GoalSplitting.GoalId(goal);
        if (folder is null || goalId.Length == 0) return proceed;

        var row = EntryRow(projectId);
        if (row["goalSize"] is JsonObject saved && GoalSizeMatches(saved, goalId, task.Id))
        {
            if (Text(saved["verdict"]) != GoalSplitting.TooBig) return proceed;
            var again = Text(saved["message"]);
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
        try
        {
            var (assessment, problem) = await GoalSizeAskAsync(projectId, item, task, mega, folder, goal, goalId, lead,
                cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (IsShuttingDown || !await GoalSizeCurrentAsync(projectId, task, mega, folder, goalId, cancellationToken)
                    .ConfigureAwait(false))
                return wait;
            return GoalSizeRecord(projectId, task, mega, folder, goal, goalId, assessment, problem);
        }
        finally { _goalSizeBusy.TryRemove(projectId, out _); }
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
                try { return _options.FileSystem is { } injected ? injected.ReadText(file) : File.ReadAllText(file); }
                catch { return null; }
            });
            var measured = GoalSplitting.Measure(documents);
            question = GoalSplitting.AssessPrompt(new AssessInput(item.Name, goal,
                [.. files.Take(GoalSizePromptFiles)], documents, GoalSizeSlices(projectId, mega), measured));
            // The branch is only this goal's when plan.md is for this goal.
            var plan = PlanFile.Parse(PlanFile.Read(folder));
            var branch = GoalSplitting.GoalId(plan.Goal) == goalId ? plan.Branch : "";
            context = new AssessContext(goalId, branch, _now(), measured);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            return (null, "the question could not be prepared: " + AutonomyClip(error.Message, 200));
        }

        var itemJson = AutonomyItemJson(item);
        var problem = "";
        for (var round = 0; round < 2; round++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ask = round == 0 ? question
                : $"{question}\n\nYour previous reply could not be used ({problem}). Reply with only the JSON object.";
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
        if (message is not null) NoteOnce(projectId, "goal-too-big:" + goalId, message);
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
}
