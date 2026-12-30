using Planwharf.Engine;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Planwharf.Native.Core;

public enum GoalConditionOutcome { Passed, Failed, Unknown }
public enum GoalWorkState { None, Proposed, Active, Stopped, Cancelled, Finished }
public enum GoalMemberRole { Lead, Build, Verify, Review, Research }
public enum GoalProgressStageKind { Goal, Build, Verify, Review, Research, Done }
public enum GoalProgressStageState { Completed, Current, Pending }

public sealed record GoalConditionView(
    string Key,
    string Label,
    GoalConditionOutcome Outcome,
    string Reason = "");

public sealed record GoalTeamMemberView(
    string ModelId,
    string Label,
    string ProviderId,
    string ProviderLabel,
    IReadOnlyList<GoalMemberRole> Roles,
    bool IsLead = false,
    bool IsAssigned = false);

public sealed record GoalProgressStageView(
    GoalProgressStageKind Kind,
    GoalProgressStageState State,
    int CompletedSteps = 0,
    int TotalSteps = 0);

public sealed record GoalSidebarView(
    string ProjectId,
    string ProjectName,
    string Goal,
    bool HasGoal,
    GoalWorkState WorkState,
    string WorkStatus,
    IReadOnlyList<GoalConditionView> Conditions,
    IReadOnlyList<GoalTeamMemberView> Team,
    IReadOnlyList<GoalProgressStageView> Progress)
{
    // The goal in the owner's words, or empty.
    public string PlainGoal { get; init; } = "";
    public string WorkId { get; init; } = "";
    public string WorkTitle { get; init; } = "";
    public GoalConditionOutcome CheckSummaryOutcome { get; init; } = GoalConditionOutcome.Unknown;
    public int CompletedSteps { get; init; } = 0;
    public int TotalSteps { get; init; } = 0;
}

// Pure, language-neutral read-only projection for the Job 80c goal sidebar.
// Reuses existing ProjectViews, TeamViews, and CheckOutcomes semantics without mutating the snapshot.
public static class GoalSidebarViews
{
    const string VerifyPrefix = "Verify the work independently";

    static string S(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.String && value.TryGetValue<string>(out var text)
            ? text
            : "";

    static string Id(JsonNode? node) => S(node).Trim();

    static int? IntOrNull(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.Number
        && int.TryParse(value.ToJsonString(), System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var number)
            ? number
            : null;

    static IEnumerable<JsonObject> Rows(JsonNode? node) =>
        node is JsonArray array ? array.OfType<JsonObject>() : [];

    public static GoalSidebarView? Project(JsonNode? snapshot, string? projectId)
    {
        if (snapshot is not JsonObject root || string.IsNullOrWhiteSpace(projectId))
            return null;

        var selectedId = projectId.Trim();
        var row = Rows(root["projects"]).FirstOrDefault(item => Id(item["id"]) == selectedId);
        if (row is null)
            return null;

        var hasGoal = TeamViews.HasGoal(row);
        var goal = hasGoal ? S(row["goal"]).Trim() : "";
        var projectName = S(row["name"]).Trim();
        var projectFolder = S(row["folder"]).Trim();

        var mega = ResolveCurrentMega(root, row, selectedId);
        var workId = mega is null ? "" : FirstNonEmpty(Id(mega["id"]), Id(row["megaTaskId"]));
        var workTitle = mega is null ? "" : S(mega["title"]).Trim();
        var taskId = WorkTaskId(root, row, mega, selectedId, workId);
        var (workState, workStatus) = ResolveWorkState(row, mega);
        var subRows = ResolveSubTasks(root, row, selectedId, mega, workId, taskId, workState);
        var subs = subRows.Select(StepOf).ToArray();

        var (conditions, checkSummaryOutcome) = ResolveConditions(root, row, mega, workId, taskId, workState, subRows, projectFolder);
        var team = ResolveTeam(root, row, workState, subs);
        var progress = ResolveProgress(hasGoal, workState, subs, checkSummaryOutcome);

        var completedSteps = subs.Count(step => step.Status == "COMPLETE");
        return new GoalSidebarView(
            selectedId,
            projectName,
            goal,
            hasGoal,
            workState,
            workStatus,
            conditions,
            team,
            progress)
        {
            PlainGoal = hasGoal ? ProjectViews.PlainGoal(root["asks"], selectedId, goal) : "",
            WorkId = workId,
            WorkTitle = workTitle,
            CheckSummaryOutcome = checkSummaryOutcome,
            CompletedSteps = completedSteps,
            TotalSteps = subs.Length
        };
    }

    sealed record StepInfo(
        GoalMemberRole Role,
        string Status,
        string AssignedModelId,
        string ProposedProvider,
        string Provider,
        string FallbackFrom);

    static JsonObject? ResolveCurrentMega(JsonObject root, JsonObject row, string projectId)
    {
        if (!Agrees(Id(row["jobId"]), Id(row["taskId"]))) return null;
        var rowMegaId = Id(row["megaTaskId"]);
        var taskId = ProjectTaskId(row);
        bool Matches(JsonObject candidate) =>
            Agrees(projectId, Id(candidate["projectId"])) && Agrees(taskId, Id(candidate["taskId"]));

        var rowMega = row["megaTask"] as JsonObject;
        if (rowMega is not null && (!Matches(rowMega) || !Agrees(rowMegaId, Id(rowMega["id"]))))
            return null;

        var workId = FirstNonEmpty(rowMegaId, Id(rowMega?["id"]));
        if (workId.Length == 0) return rowMega;

        var registered = ExecutionRows(root, "megaTasks").Where(m => Id(m["id"]) == workId).ToArray();
        var matching = registered.Where(m => Id(m["projectId"]) == projectId && Matches(m)).ToArray();
        if (matching.Length == 0)
        {
            // A legacy registry row without an owner adds no corroboration either way.
            return registered.All(m => Matches(m) && Agrees(Id(rowMega?["taskId"]), Id(m["taskId"]))) ? rowMega : null;
        }

        if (matching.Any(m => !Agrees(Id(rowMega?["taskId"]), Id(m["taskId"]))) ||
            matching.Select(m => Id(m["taskId"])).Where(id => id.Length > 0).Distinct(StringComparer.Ordinal).Skip(1).Any())
            return null;
        return matching.FirstOrDefault(IsCancelled) ?? rowMega ?? matching[0];
    }

    static IEnumerable<JsonObject> ExecutionRows(JsonObject root, string key) =>
        Rows((root["execution"] as JsonObject)?[key]);

    static string ProjectTaskId(JsonObject row) => FirstNonEmpty(Id(row["jobId"]), Id(row["taskId"]));

    static string WorkTaskId(JsonObject root, JsonObject row, JsonObject? mega, string projectId, string workId)
    {
        var taskId = FirstNonEmpty(Id(mega?["taskId"]), ProjectTaskId(row));
        if (taskId.Length > 0 || workId.Length == 0) return taskId;
        var registered = ExecutionRows(root, "megaTasks").FirstOrDefault(m =>
            Id(m["id"]) == workId && Id(m["projectId"]) == projectId);
        return Id(registered?["taskId"]);
    }

    static bool SharedWorkId(JsonObject root, string projectId, string workId) =>
        workId.Length > 0 &&
        (ExecutionRows(root, "megaTasks").Any(m => Id(m["id"]) == workId && !Agrees(projectId, Id(m["projectId"]))) ||
         Rows(root["projects"]).Any(project => Id(project["id"]) != projectId &&
             FirstNonEmpty(Id(project["megaTaskId"]), Id((project["megaTask"] as JsonObject)?["id"])) == workId));

    static bool IsCancelled(JsonObject row) => S(row["status"]).Trim().Equals("CANCELLED", StringComparison.OrdinalIgnoreCase);

    static bool Agrees(string expected, string actual) =>
        expected.Length == 0 || actual.Length == 0 || expected == actual;

    static (GoalWorkState State, string Status) ResolveWorkState(JsonObject row, JsonObject? mega)
    {
        var rowStatus = S(row["status"]).Trim().ToLowerInvariant();
        var megaStatus = S(mega?["status"]).Trim().ToUpperInvariant();
        if (rowStatus == "cancelled")
            return (GoalWorkState.Cancelled, megaStatus == "CANCELLED" ? megaStatus : rowStatus);
        if (!Agrees(Id(row["jobId"]), Id(row["taskId"])) ||
            (mega is null && (row["megaTask"] is JsonObject || Id(row["megaTaskId"]).Length > 0)))
            return (GoalWorkState.None, "");

        if (megaStatus.Length > 0)
        {
            var mapped = megaStatus switch
            {
                "CANCELLED" => GoalWorkState.Cancelled,
                "READY_FOR_APPROVAL" or "PROPOSED" => GoalWorkState.Proposed,
                "RUNNING" or "IN_PROGRESS" or "WATCHING" => GoalWorkState.Active,
                "PAUSED" or "STOPPED" or "FAILED" or "BLOCKED" or "CHECKPOINTED" => GoalWorkState.Stopped,
                "COMPLETE" or "COMPLETED" => GoalWorkState.Finished,
                _ => GoalWorkState.None
            };
            if (mapped != GoalWorkState.None)
                return (mapped, megaStatus);
        }

        var rowState = rowStatus switch
        {
            "needs_approval" => GoalWorkState.Proposed,
            "running" or "watching" or "dispatch" => GoalWorkState.Active,
            "checkpointed" or "stopped" or "paused" or "failed" or "blocked" => GoalWorkState.Stopped,
            "complete" or "completed" => GoalWorkState.Finished,
            _ => GoalWorkState.None
        };
        return (rowState, rowState == GoalWorkState.None ? "" : rowStatus);
    }

    static IReadOnlyList<JsonObject> ResolveSubTasks(
        JsonObject root,
        JsonObject row,
        string projectId,
        JsonObject? mega,
        string workId,
        string taskId,
        GoalWorkState workState)
    {
        if (workState is GoalWorkState.None or GoalWorkState.Cancelled)
            return [];

        var ambiguousWorkId = SharedWorkId(root, projectId, workId);
        var registered = ExecutionRows(root, "subTasks").ToLookup(sub => Id(sub["id"]), StringComparer.Ordinal);
        bool BelongsToWork(JsonObject sub) =>
            Agrees(projectId, Id(sub["projectId"])) && Agrees(taskId, Id(sub["taskId"])) &&
            (Id(sub["megaTaskId"]).Length == 0 || Id(sub["megaTaskId"]) == workId);
        bool Matches(JsonObject sub)
        {
            if (IsCancelled(sub) || !BelongsToWork(sub)) return false;
            var id = Id(sub["id"]);
            return id.Length == 0 || !registered.Contains(id) ||
                registered[id].Any(s => !IsCancelled(s) && BelongsToWork(s));
        }

        var fromExecution = workId.Length == 0 ? [] : registered.SelectMany(group => group)
            .Where(sub => Id(sub["megaTaskId"]) == workId && (!ambiguousWorkId || Id(sub["projectId"]) == projectId));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return Rows(row["subTasks"]).Concat(Rows(mega?["subTasks"])).Concat(fromExecution)
            .Where(Matches)
            .Where(sub => Id(sub["id"]) is var id && (id.Length == 0 || seen.Add(id)))
            .ToArray();
    }

    static StepInfo StepOf(JsonObject sub) => new(
        RoleOf(sub),
        S(sub["status"]).Trim().ToUpperInvariant(),
        FirstNonEmpty(Id(sub["assignedModelId"]), Id(sub["modelId"])),
        S(sub["proposedProvider"]).Trim().ToLowerInvariant(),
        S(sub["provider"]).Trim().ToLowerInvariant(),
        FirstNonEmpty(Id((sub["takeover"] as JsonObject)?["fromModelId"]), Id(sub["fallbackFrom"])));

    static GoalMemberRole RoleOf(JsonObject sub)
    {
        var type = S(sub["type"]).Trim().ToUpperInvariant();
        if (type is "AUDIT" or "REVIEW") return GoalMemberRole.Review;
        if (type == "RESEARCH") return GoalMemberRole.Research;
        if (type is "VERIFY" or "VERIFICATION" || S(sub["title"]).Trim().StartsWith(VerifyPrefix, StringComparison.Ordinal))
            return GoalMemberRole.Verify;
        return GoalMemberRole.Build;
    }

    static GoalProgressStageKind StageKindOf(GoalMemberRole role) => role switch
    {
        GoalMemberRole.Research => GoalProgressStageKind.Research,
        GoalMemberRole.Review => GoalProgressStageKind.Review,
        GoalMemberRole.Verify => GoalProgressStageKind.Verify,
        _ => GoalProgressStageKind.Build
    };

    static string FirstNonEmpty(string first, string second) => first.Length > 0 ? first : second;

    sealed record EvidenceLinks(
        string ProjectId = "",
        string MegaTaskId = "",
        string TaskId = "",
        string SubTaskId = "",
        string ResultId = "",
        string AttemptId = "",
        bool Cancelled = false)
    {
        public bool AgreesWith(EvidenceLinks other) =>
            Agrees(ProjectId, other.ProjectId) && Agrees(MegaTaskId, other.MegaTaskId) &&
            Agrees(TaskId, other.TaskId) && Agrees(SubTaskId, other.SubTaskId) &&
            Agrees(ResultId, other.ResultId) && Agrees(AttemptId, other.AttemptId);

        public EvidenceLinks WithDefaults(EvidenceLinks defaults) => new(
            FirstNonEmpty(ProjectId, defaults.ProjectId),
            FirstNonEmpty(MegaTaskId, defaults.MegaTaskId),
            FirstNonEmpty(TaskId, defaults.TaskId),
            FirstNonEmpty(SubTaskId, defaults.SubTaskId),
            FirstNonEmpty(ResultId, defaults.ResultId),
            FirstNonEmpty(AttemptId, defaults.AttemptId),
            Cancelled || defaults.Cancelled);

        public static EvidenceLinks Read(JsonObject row) => new(
            Id(row["projectId"]), Id(row["megaTaskId"]), Id(row["taskId"]),
            Id(row["subTaskId"]), Id(row["resultId"]), Id(row["attemptId"]));

        public static EvidenceLinks ReadWork(JsonObject row) => Read(row) with { Cancelled = IsCancelled(row) };

        public static EvidenceLinks? ReadEvidence(JsonObject item)
        {
            var links = Read(item);
            if (item["rawEvidence"] is not JsonObject raw) return links;
            var rawLinks = Read(raw);
            return links.AgreesWith(rawLinks) ? links.WithDefaults(rawLinks) : null;
        }
    }

    sealed class EvidenceScope
    {
        readonly EvidenceLinks current;
        readonly ILookup<string, EvidenceLinks> subtasks;
        readonly ILookup<string, EvidenceLinks> registeredSubtasks;
        readonly ILookup<string, EvidenceLinks> subtaskHints;
        readonly ILookup<string, EvidenceLinks> results;
        readonly ILookup<string, EvidenceLinks> attempts;
        readonly ILookup<string, EvidenceLinks> resultAttempts;
        readonly ILookup<string, EvidenceLinks> resultHints;
        readonly ILookup<string, EvidenceLinks> attemptHints;

        public EvidenceScope(JsonObject root, JsonObject row, string workId, string taskId)
        {
            current = new(Id(row["id"]), workId, taskId);
            var subLinks = new List<EvidenceLinks>();
            var registeredSubLinks = new List<EvidenceLinks>();
            var resultLinks = new List<EvidenceLinks>();
            var attemptLinks = new List<EvidenceLinks>();
            var knownResultHints = new List<EvidenceLinks>();
            var knownAttemptHints = new List<EvidenceLinks>();

            void AddSub(JsonObject sub, EvidenceLinks parent, List<EvidenceLinks> owners)
            {
                var links = EvidenceLinks.ReadWork(sub) with { SubTaskId = Id(sub["id"]) };
                links = links.WithDefaults(parent);
                owners.Add(links with { ResultId = "", AttemptId = "" });
                knownResultHints.Add(links);
                if (sub["attemptIds"] is JsonArray ids)
                    foreach (var id in ids.Select(Id).Where(id => id.Length > 0))
                        knownAttemptHints.Add(links with { AttemptId = id, ResultId = "" });
            }

            foreach (var project in Rows(root["projects"]))
            {
                var nested = project["megaTask"] as JsonObject;
                var parent = new EvidenceLinks(Id(project["id"]),
                    FirstNonEmpty(Id(project["megaTaskId"]), Id(nested?["id"])),
                    FirstNonEmpty(ProjectTaskId(project), Id(nested?["taskId"])),
                    Cancelled: IsCancelled(project) || (nested is not null && IsCancelled(nested)));
                foreach (var sub in Rows(project["subTasks"]).Concat(Rows(nested?["subTasks"])))
                    AddSub(sub, parent, subLinks);
                resultLinks.AddRange(Rows(project["results"]).Concat(Rows(nested?["results"]))
                    .Select(result => EvidenceLinks.ReadWork(result).WithDefaults(parent)));
                attemptLinks.AddRange(Rows(project["dispatch"]).Select(attempt => EvidenceLinks.ReadWork(attempt).WithDefaults(parent)));
            }

            foreach (var sub in ExecutionRows(root, "subTasks"))
                AddSub(sub, new EvidenceLinks(), registeredSubLinks);
            resultLinks.AddRange(ExecutionRows(root, "results").Select(EvidenceLinks.ReadWork));
            attemptLinks.AddRange(ExecutionRows(root, "attempts").Select(attempt =>
            {
                var links = EvidenceLinks.ReadWork(attempt);
                return links with { AttemptId = FirstNonEmpty(links.AttemptId, Id(attempt["id"])) };
            }));

            subtasks = Index(subLinks, link => link.SubTaskId);
            registeredSubtasks = Index(registeredSubLinks, link => link.SubTaskId);
            results = Index(resultLinks, link => link.ResultId);
            attempts = Index(attemptLinks, link => link.AttemptId);
            resultAttempts = Index(resultLinks, link => link.AttemptId);
            subtaskHints = Index(resultLinks.Concat(attemptLinks).Select(link => link with { ResultId = "", AttemptId = "" }),
                link => link.SubTaskId);
            resultHints = Index(knownResultHints, link => link.ResultId);
            attemptHints = Index(knownAttemptHints, link => link.AttemptId);
        }

        static ILookup<string, EvidenceLinks> Index(IEnumerable<EvidenceLinks> links, Func<EvidenceLinks, string> key) =>
            links.Where(link => key(link).Length > 0).ToLookup(key, StringComparer.Ordinal);

        bool InCurrentWork(EvidenceLinks links) =>
            !links.Cancelled && current.AgreesWith(links) && (links.MegaTaskId.Length == 0 || current.MegaTaskId == links.MegaTaskId);

        static bool MatchesKnown(IEnumerable<EvidenceLinks> known, Func<EvidenceLinks, bool> matches) =>
            !known.Any() || known.Any(matches);

        bool MatchesSubTask(EvidenceLinks expected) =>
            MatchesKnown(registeredSubtasks.Contains(expected.SubTaskId) ? registeredSubtasks[expected.SubTaskId] :
                subtasks.Contains(expected.SubTaskId) ? subtasks[expected.SubTaskId] : subtaskHints[expected.SubTaskId],
                sub => InCurrentWork(sub) && expected.AgreesWith(sub));

        bool MatchesRecord(EvidenceLinks expected, EvidenceLinks record) =>
            InCurrentWork(record) && expected.AgreesWith(record) &&
            MatchesSubTask(record.WithDefaults(expected));

        bool MatchesKnownAttempts(EvidenceLinks expected) =>
            MatchesKnown(attempts[expected.AttemptId], record => MatchesRecord(expected, record)) &&
            MatchesKnown(attemptHints[expected.AttemptId], record => MatchesRecord(expected, record));

        public EvidenceLinks? Match(JsonObject item, EvidenceLinks? parent = null)
        {
            if (EvidenceLinks.ReadEvidence(item) is not { } links || (parent is not null && !parent.AgreesWith(links)))
                return null;

            links = links.WithDefaults(parent ?? current);
            if (!InCurrentWork(links)) return null;

            var expected = links.WithDefaults(current);
            var knownResults = results.Contains(expected.ResultId) ? results[expected.ResultId] : resultHints[expected.ResultId];
            return MatchesSubTask(expected) &&
                MatchesKnown(knownResults, record => MatchesRecord(expected, record) &&
                    MatchesKnownAttempts(record.WithDefaults(expected))) &&
                MatchesKnownAttempts(expected) &&
                MatchesKnown(resultAttempts[expected.AttemptId], record => MatchesRecord(expected, record))
                ? expected : null;
        }

    }

    static List<JsonObject> ScopedEntries(JsonObject? checks, EvidenceScope scope, EvidenceLinks? parent = null)
    {
        if (checks is null || scope.Match(checks, parent) is not { } reportLinks)
            return [];

        var entries = checks["entries"] as JsonArray;
        var commandOnly = entries is not { Count: > 0 };
        var evidence = new List<JsonObject>();
        foreach (var node in (commandOnly ? checks["commands"] as JsonArray : entries) ?? [])
        {
            if (node is not JsonObject item)
            {
                evidence.Add(new JsonObject { ["unparsedEvidence"] = node?.DeepClone() });
                continue;
            }

            if (scope.Match(item, reportLinks) is not { } links) continue;
            var raw = item["rawEvidence"] is JsonObject observed
                ? (JsonObject)observed.DeepClone()
                : item.ContainsKey("rawEvidence")
                    ? new JsonObject { ["unparsedEvidence"] = item["rawEvidence"]?.DeepClone() }
                    : (JsonObject)item.DeepClone();

            // Older snapshots only retained effective command records. Recover their proof fields
            // and flags where available so the same engine classification applies.
            if (commandOnly && (!item.ContainsKey("rawEvidence") || item["rawEvidence"] is JsonObject))
            {
                foreach (var field in new[] { "command", "provenance", "exitCode", "launchFailed", "timedOut" })
                    if (!raw.ContainsKey(field)) raw[field] = item[field]?.DeepClone();
                foreach (var field in new[] { "required", "runtime" })
                    if (item[field] is JsonValue flag && flag.TryGetValue<bool>(out _)) raw[field] = flag.DeepClone();
                if (S(raw["command"]).Length == 0) raw["command"] = S(item["normalizedCommand"]);
                if (S(raw["status"]).Length == 0 && S(raw["state"]).Length == 0)
                    raw["status"] = item["outcome"]?.DeepClone();
            }

            if (links.AttemptId.Length > 0) raw["attemptId"] = links.AttemptId;
            if (links.SubTaskId.Length > 0) raw["subTaskId"] = links.SubTaskId;
            evidence.Add(raw);
        }

        return evidence;
    }

    static (IReadOnlyList<GoalConditionView> Conditions, GoalConditionOutcome Summary) ResolveConditions(
        JsonObject root,
        JsonObject row,
        JsonObject? mega,
        string workId,
        string taskId,
        GoalWorkState workState,
        IReadOnlyList<JsonObject> subs,
        string projectFolder)
    {
        if (workState is GoalWorkState.None or GoalWorkState.Cancelled)
            return ([], GoalConditionOutcome.Unknown);

        var scope = new EvidenceScope(root, row, workId, taskId);
        var evidence = ScopedEntries(row["checkOutcomes"] as JsonObject, scope);
        if (evidence.Count == 0)
            evidence = ScopedEntries(mega?["checkOutcomes"] as JsonObject, scope);
        if (evidence.Count == 0)
        {
            var results = Rows(row["results"]).Concat(Rows(mega?["results"]));
            if (workId.Length > 0)
            {
                var projectId = Id(row["id"]);
                var sharedWorkId = SharedWorkId(root, projectId, workId);
                results = results.Concat(ExecutionRows(root, "results").Where(r =>
                    Id(r["megaTaskId"]) == workId && (!sharedWorkId || Id(r["projectId"]) == projectId)));
            }

            var seenResults = new HashSet<string>(StringComparer.Ordinal);
            var seenAttempts = new HashSet<string>(StringComparer.Ordinal);
            foreach (var result in results)
            {
                if (IsCancelled(result) || scope.Match(result) is not { } links ||
                    seenResults.Contains(links.ResultId) || seenAttempts.Contains(links.AttemptId))
                    continue;

                var fromResult = ScopedEntries(result["checkOutcomes"] as JsonObject, scope, links);
                if (fromResult.Count == 0) continue;
                evidence.AddRange(fromResult);
                if (links.ResultId.Length > 0) seenResults.Add(links.ResultId);
                if (links.AttemptId.Length > 0) seenAttempts.Add(links.AttemptId);
            }
        }

        var effective = CheckOutcomes.Aggregate(CheckOutcomes.WithoutSupersededWorkerProcesses(evidence, subs));
        var conditions = new List<GoalConditionView>();
        var index = 0;
        foreach (var cmd in Rows(effective["commands"]))
        {
            if (cmd["runtime"] is JsonValue rt && rt.GetValueKind() == JsonValueKind.False) continue;
            if (cmd["required"] is JsonValue rq && rq.GetValueKind() == JsonValueKind.False) continue;

            var rawCmd = FirstNonEmpty(S(cmd["command"]), S(cmd["normalizedCommand"]));
            var label = SanitizeConditionLabel(rawCmd, projectFolder);
            var cmdState = CheckOutcomes.CanonicalState(
                FirstNonEmpty(S(cmd["outcome"]), FirstNonEmpty(S(cmd["status"]), S(cmd["state"]))));
            var (outcome, reason) = cmdState switch
            {
                CheckOutcomes.Failed => (GoalConditionOutcome.Failed, "failed"),
                CheckOutcomes.TimedOut => (GoalConditionOutcome.Failed, "timed_out"),
                CheckOutcomes.DidNotRun => (GoalConditionOutcome.Unknown, "did_not_run"),
                CheckOutcomes.Skipped => (GoalConditionOutcome.Unknown, "skipped"),
                CheckOutcomes.Passed when S(cmd["provenance"]) == CheckOutcomes.Observed && IntOrNull(cmd["exitCode"]).HasValue
                    => (GoalConditionOutcome.Passed, "observed_pass"),
                CheckOutcomes.Passed => (GoalConditionOutcome.Unknown, "reported_only"),
                _ => (GoalConditionOutcome.Unknown, "unknown")
            };

            conditions.Add(new GoalConditionView($"check:{index}", label, outcome, reason));
            index++;
        }

        if (conditions.Count == 0)
            return ([], GoalConditionOutcome.Unknown);

        var summary = conditions.Any(c => c.Outcome == GoalConditionOutcome.Failed)
            ? GoalConditionOutcome.Failed
            : conditions.All(c => c.Outcome == GoalConditionOutcome.Passed)
                ? GoalConditionOutcome.Passed
                : GoalConditionOutcome.Unknown;

        return (conditions, summary);
    }

    static IReadOnlyList<GoalTeamMemberView> ResolveTeam(
        JsonObject root,
        JsonObject row,
        GoalWorkState workState,
        IReadOnlyList<StepInfo> subs)
    {
        var providerLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var provider in Rows(root["providers"]))
        {
            var pid = Id(provider["id"]).ToLowerInvariant();
            if (pid.Length == 0) continue;
            var label = S(provider["label"]).Trim();
            if (label.Length > 0) providerLabels[pid] = label;
        }

        var models = new Dictionary<string, (string Label, string ProviderId)>(StringComparer.Ordinal);
        void IndexModels(JsonNode? node)
        {
            foreach (var model in Rows(node))
            {
                var id = Id(model["id"]);
                if (id.Length == 0) continue;
                var label = S(model["label"]).Trim();
                var providerId = FirstNonEmpty(S(model["providerId"]).Trim(), S(model["provider"]).Trim()).ToLowerInvariant();
                if (!models.TryGetValue(id, out var existing))
                    models[id] = (label, providerId);
                else
                    models[id] = (FirstNonEmpty(existing.Label, label), FirstNonEmpty(existing.ProviderId, providerId));
            }
        }
        IndexModels(root["models"]);
        IndexModels(root["orchestrators"]);

        // A lead or worker may be missing from both catalogs (retired or renamed model);
        // fall back to empty attribution instead of the default (null, null) tuple.
        (string Label, string ProviderId) Catalogued(string id) =>
            models.TryGetValue(id, out var found) ? found : ("", "");

        string ProviderDisplay(string providerId) => providerId switch
        {
            "codex" or "openai" or "chatgpt" => "ChatGPT",
            "claude" or "anthropic" or "claude code" => "Claude",
            "antigravity" or "gemini" or "google" => "Gemini",
            "grok" or "xai" => "Grok",
            "api" => "API",
            "local" or "ollama" => providerLabels.TryGetValue(providerId, out var lbl) ? lbl : "Ollama",
            "" => "",
            _ => providerLabels.TryGetValue(providerId, out var custom) ? custom : ""
        };

        var order = new List<string>();
        var members = new Dictionary<string, (string ModelId, string Label, string ProviderId, int ProviderRank, bool IsLead, bool IsAssigned, HashSet<GoalMemberRole> Roles)>(StringComparer.Ordinal);

        void AddRole(string key, string modelId, string label, string providerId, int providerRank, bool isLead, bool isAssigned, GoalMemberRole role)
        {
            if (!members.TryGetValue(key, out var existing))
            {
                var roles = new HashSet<GoalMemberRole> { role };
                members[key] = (modelId, label, providerId, providerRank, isLead, isAssigned, roles);
                order.Add(key);
                return;
            }
            existing.Roles.Add(role);
            members[key] = (
                FirstNonEmpty(existing.ModelId, modelId),
                FirstNonEmpty(existing.Label, label),
                providerRank > existing.ProviderRank ? providerId : existing.ProviderId,
                Math.Max(existing.ProviderRank, providerRank),
                existing.IsLead || isLead,
                existing.IsAssigned || isAssigned,
                existing.Roles);
        }

        var teamProjectId = Id(root["teamProjectId"]);
        var projectId = Id(row["id"]);
        var leadLabel = S(row["leadLabel"]).Trim();
        var leadId = Id(row["orchestratorId"]);
        if (leadId.Length == 0 && (teamProjectId == projectId ||
            (teamProjectId.Length == 0 && !row.ContainsKey("orchestratorId"))))
            leadId = FirstNonEmpty(Id(root["selectedOrchestratorId"]), Id(root["orchestratorId"]));

        // The route can copy the scoped roster's active lead ID into every project row.
        // The label, when present, still describes the project's own lead.
        if (!Agrees(teamProjectId, projectId) && leadId == Id(root["orchestratorId"]) &&
            (leadLabel.Length == 0 || leadLabel != FirstNonEmpty(Catalogued(leadId).Label, leadId)))
            leadId = "";

        if (leadId.Length > 0)
        {
            var info = Catalogued(leadId);
            var label = FirstNonEmpty(info.Label, leadId);
            AddRole($"id:{leadId}", leadId, label, info.ProviderId, info.ProviderId.Length > 0 ? 3 : 0,
                isLead: true, isAssigned: true, GoalMemberRole.Lead);
        }
        else
        {
            if (leadLabel.Length > 0 && !string.Equals(leadLabel, "None yet", StringComparison.OrdinalIgnoreCase))
                AddRole("lead:unidentified", "", leadLabel, "", 0, isLead: true, isAssigned: false, GoalMemberRole.Lead);
        }

        if (workState is not (GoalWorkState.None or GoalWorkState.Cancelled))
        {
            foreach (var sub in subs)
            {
                if (sub.AssignedModelId.Length == 0)
                {
                    AddRole("unassigned", "", "", "", 0, isLead: false, isAssigned: false, sub.Role);
                    continue;
                }
                var info = Catalogued(sub.AssignedModelId);
                var label = FirstNonEmpty(info.Label, sub.AssignedModelId);
                // Reassign updates proposedProvider without clearing an older provider field,
                // so prefer catalog metadata, then proposedProvider, and ignore stale provider after takeover.
                var providerId = FirstNonEmpty(info.ProviderId, sub.ProposedProvider);
                var providerRank = info.ProviderId.Length > 0 ? 3 : providerId.Length > 0 ? 2 : 0;
                if (providerId.Length == 0 && sub.Provider.Length > 0
                    && (sub.FallbackFrom.Length == 0 || sub.FallbackFrom == sub.AssignedModelId))
                {
                    providerId = sub.Provider;
                    providerRank = 1;
                }
                AddRole($"id:{sub.AssignedModelId}", sub.AssignedModelId, label, providerId, providerRank,
                    isLead: false, isAssigned: true, sub.Role);
            }
        }

        return order.Select(key =>
        {
            var m = members[key];
            var sortedRoles = m.Roles.OrderBy(r => r).ToArray();
            return new GoalTeamMemberView(m.ModelId, m.Label, m.ProviderId, ProviderDisplay(m.ProviderId), sortedRoles, m.IsLead, m.IsAssigned);
        }).ToArray();
    }

    static IReadOnlyList<GoalProgressStageView> ResolveProgress(
        bool hasGoal,
        GoalWorkState workState,
        IReadOnlyList<StepInfo> subs,
        GoalConditionOutcome checkSummaryOutcome)
    {
        var stages = new List<GoalProgressStageView>
        {
            new(GoalProgressStageKind.Goal, hasGoal ? GoalProgressStageState.Completed : GoalProgressStageState.Pending)
        };

        var counts = new Dictionary<GoalProgressStageKind, (int Done, int Total, bool Running, bool Failed)>();
        foreach (var sub in subs)
        {
            var kind = StageKindOf(sub.Role);
            counts.TryGetValue(kind, out var cur);
            counts[kind] = (
                cur.Done + (sub.Status == "COMPLETE" ? 1 : 0),
                cur.Total + 1,
                cur.Running || sub.Status is "RUNNING" or "WORKING",
                cur.Failed || sub.Status is "FAILED" or "BLOCKED" or "PAUSED");
        }

        var workKinds = new List<GoalProgressStageKind>();
        if (subs.Count == 0)
        {
            workKinds.Add(GoalProgressStageKind.Build);
            workKinds.Add(GoalProgressStageKind.Verify);
        }
        else
        {
            var hasResearch = counts.ContainsKey(GoalProgressStageKind.Research);
            var hasBuild = counts.ContainsKey(GoalProgressStageKind.Build);
            var hasReview = counts.ContainsKey(GoalProgressStageKind.Review);
            var hasVerify = counts.ContainsKey(GoalProgressStageKind.Verify);
            if (hasResearch) workKinds.Add(GoalProgressStageKind.Research);
            if (hasBuild) workKinds.Add(GoalProgressStageKind.Build);
            if (hasReview) workKinds.Add(GoalProgressStageKind.Review);
            if (hasVerify || hasBuild) workKinds.Add(GoalProgressStageKind.Verify);
        }

        var states = new GoalProgressStageState[workKinds.Count];
        for (var i = 0; i < workKinds.Count; i++)
            states[i] = GoalProgressStageState.Pending;

        if (workState is GoalWorkState.Active or GoalWorkState.Stopped or GoalWorkState.Finished)
        {
            var anyCurrent = false;
            var firstIncomplete = -1;
            var firstFailed = -1;
            for (var i = 0; i < workKinds.Count; i++)
            {
                var kind = workKinds[i];
                counts.TryGetValue(kind, out var c);
                var checksComplete = kind == GoalProgressStageKind.Verify && c.Total == 0 && subs.Count > 0 &&
                    checkSummaryOutcome == GoalConditionOutcome.Passed && states.Take(i).All(stage => stage == GoalProgressStageState.Completed);
                if (checksComplete || (c.Total > 0 && c.Done == c.Total))
                {
                    var verifyUnmet = kind == GoalProgressStageKind.Verify && checkSummaryOutcome != GoalConditionOutcome.Passed;
                    states[i] = verifyUnmet ? GoalProgressStageState.Current : GoalProgressStageState.Completed;
                    if (verifyUnmet) anyCurrent = true;
                }
                else
                {
                    if (firstIncomplete < 0) firstIncomplete = i;
                    if (firstFailed < 0 && c.Failed) firstFailed = i;
                    if (workState == GoalWorkState.Active && c.Running)
                    {
                        states[i] = GoalProgressStageState.Current;
                        anyCurrent = true;
                    }
                }
            }

            if (!anyCurrent)
            {
                var target = workState == GoalWorkState.Stopped && firstFailed >= 0 ? firstFailed : firstIncomplete;
                if (target >= 0)
                    states[target] = GoalProgressStageState.Current;
            }
        }

        for (var i = 0; i < workKinds.Count; i++)
        {
            counts.TryGetValue(workKinds[i], out var c);
            stages.Add(new GoalProgressStageView(workKinds[i], states[i], c.Done, c.Total));
        }

        var allWorkCompleted = states.Length > 0 && states.All(s => s == GoalProgressStageState.Completed);
        var doneState = hasGoal && workState == GoalWorkState.Finished && allWorkCompleted && checkSummaryOutcome == GoalConditionOutcome.Passed
            ? GoalProgressStageState.Completed
            : GoalProgressStageState.Pending;
        stages.Add(new GoalProgressStageView(GoalProgressStageKind.Done, doneState));
        return stages;
    }

    static readonly Regex Whitespace = new(@"\s+", RegexOptions.CultureInvariant);
    const string UnixPrivateRoot = @"/(?:home|Users|root|tmp|var|private|opt|mnt|media|workspace|workspaces|srv)/";
    const string WindowsPrivateRoot = @"(?:[A-Za-z]:[\\/]|\\\\[^\\/\s""']+[\\/])";
    const string PathSegment = @"[^\s""'`,;]+";
    static readonly Regex UnixPrivatePath = new(@"(?<![A-Za-z0-9:_-])" + UnixPrivateRoot + PathSegment, RegexOptions.CultureInvariant);
    static readonly Regex WindowsPrivatePath = new(@"(?<![A-Za-z0-9])" + WindowsPrivateRoot + PathSegment, RegexOptions.CultureInvariant);
    static readonly Regex QuotedPrivatePath = new(
        @"(?<quote>[""'])(?<path>(?:" + UnixPrivateRoot + "|" + WindowsPrivateRoot + @")[^""'\r\n]+)\k<quote>",
        RegexOptions.CultureInvariant);
    const int MaxConditionLabelLength = 140;

    static string SanitizeConditionLabel(string raw, string projectFolder)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var text = LogRedaction.Redact(raw);
        text = text.Trim();
        if (text.Equals("(worker process)", StringComparison.OrdinalIgnoreCase))
            return "worker process";
        if (text.StartsWith("(worker report ", StringComparison.OrdinalIgnoreCase))
            return "worker report";

        if (projectFolder.Length > 0)
        {
            var forward = projectFolder.Replace('\\', '/').TrimEnd('/');
            var backward = projectFolder.Replace('/', '\\').TrimEnd('\\');
            text = text.Replace(projectFolder, "[project]", StringComparison.OrdinalIgnoreCase);
            if (forward.Length > 0) text = text.Replace(forward, "[project]", StringComparison.OrdinalIgnoreCase);
            if (backward.Length > 0) text = text.Replace(backward, "[project]", StringComparison.OrdinalIgnoreCase);
        }

        static string BasenameOrPlaceholder(string path)
        {
            var trimmed = path.TrimEnd('/', '\\');
            var sep = trimmed.LastIndexOfAny(['/', '\\']);
            if (sep < 0 || sep == trimmed.Length - 1) return "[path]";
            var leaf = trimmed[(sep + 1)..];
            return leaf.Contains('.') ? leaf : "[path]";
        }

        text = QuotedPrivatePath.Replace(text, m => m.Groups["quote"].Value +
            BasenameOrPlaceholder(m.Groups["path"].Value) + m.Groups["quote"].Value);
        text = UnixPrivatePath.Replace(text, m => BasenameOrPlaceholder(m.Value));
        text = WindowsPrivatePath.Replace(text, m => BasenameOrPlaceholder(m.Value));
        text = Whitespace.Replace(text, " ").Trim();
        if (text.Length <= MaxConditionLabelLength)
            return text;

        var cut = MaxConditionLabelLength - 1;
        if (cut > 0 && char.IsHighSurrogate(text[cut - 1]))
            cut--;
        return text[..cut].TrimEnd() + "\u2026";
    }
}
