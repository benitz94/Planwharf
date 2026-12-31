using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Planwharf.Engine;

namespace Planwharf.Native.Core;

public enum FactoryLaneState { Chosen, Skipped, Unknown }
public enum FactoryRouteStatus { NotRecorded, Ready, Unavailable }

public sealed record FactoryLaneView(
    string LaneId, string Label, FactoryLaneState State,
    string ModelId, string ProviderId);

public sealed record FactoryRouteView(
    FactoryRouteStatus Status, string? Risk,
    bool? TouchesInterface, bool? TouchesSecurity,
    int? MaxReviewRounds, int? MaxGateReturns,
    IReadOnlyList<FactoryLaneView> Lanes);

/// <summary>Detached job evidence read by PipelineViews.</summary>
public sealed record FactoryJobFacts(
    string ProjectId,
    string JobId,
    string Status,
    string AwaitingOwnerReason,
    string AwaitingOwnerLane,
    string Risk,
    long? ReportedTimeMs,
    FactoryRouteView Route,
    int? PullRequestNumber,
    int? TaskIndex,
    int? TaskCount,
    int? CurrentRound,
    int? ReviewReturns,
    int? GateReturns,
    string? RejectionReason = null,
    string? PushError = null,
    string? MergeError = null,
    string? WorktreeError = null);

public enum FactoryNodeId
{
    Requests,
    Questions,
    Specification,
    Builds,
    Tests,
    Reviews,
    Approve,
    PullRequest,
    YouDecide
}

public enum FactoryChipState
{
    WaitingForYou,
    InProgress,
    Done,
    Inactive
}

public sealed record FactoryJobChip(
    string ProjectId,
    string JobId,
    string Title,
    FactoryNodeId Node,
    FactoryChipState State,
    string PlainWords,
    string ElapsedTimeDisplay,
    int? OpenQuestionCount,
    int? PullRequestNumber,
    FactoryRouteView Route);

public sealed record FactoryQuestionView(
    string ProjectId,
    string JobId,
    string DecisionId,
    string JobTitle,
    string Text,
    string Suggestion,
    bool Breaks,
    DateTimeOffset? At,
    IReadOnlyList<string> Choices);

public sealed record FactoryAssemblyLineView(
    string ProjectId,
    IReadOnlyList<FactoryJobChip> Jobs,
    IReadOnlyList<FactoryQuestionView> Questions,
    bool QuestionsAvailable,
    int? MaxConcurrentJobs);

public enum FactoryLoadStatus
{
    Loading,
    Empty,
    Ready,
    Unavailable
}

public sealed record FactoryJobItem(
    string JobId,
    string Title,
    string Stage,
    string StageDisplay,
    string ActiveStageLabel,
    string ActivePlainWords,
    string ElapsedTimeDisplay,
    string TokensDisplay,
    string QuotaDisplay,
    bool NeedsYourDecision,
    string? DecisionLabel,
    string? ScheduleReason,
    bool IsDone,
    bool CanMerge,
    bool CanRetryMerge,
    bool CanDrop,
    IReadOnlyList<PipelineJobStageDetail> StageDetails);

public sealed record FactoryProjectState(
    string ProjectId,
    FactoryLoadStatus Status,
    IReadOnlyList<FactoryJobItem> Jobs,
    string Message,
    string? AttemptsDir = null,
    PipelineExplainerView? Explainer = null,
    string? ErrorDetail = null,
    PipelineProjectView? PipelineView = null);

public static class FactoryViews
{
    public static FactoryProjectState Loading(string? projectId) =>
        new(
            ProjectId: projectId ?? "",
            Status: FactoryLoadStatus.Loading,
            Jobs: [],
            Message: Strings.T("Loading factory\u2026"));

    public static FactoryProjectState Unavailable(
        string? projectId,
        string? message = null,
        string? errorDetail = null) =>
        new(
            ProjectId: projectId ?? "",
            Status: FactoryLoadStatus.Unavailable,
            Jobs: [],
            Message: string.IsNullOrWhiteSpace(message)
                ? Strings.T("Factory is unavailable.")
                : message,
            ErrorDetail: errorDetail);

    public static FactoryProjectState Project(PipelineProjectView view)
    {
        ArgumentNullException.ThrowIfNull(view);

        var projectId = view.ProjectId ?? "";
        var jobs = view.Jobs.Select(ProjectJob).ToArray();
        if (jobs.Length == 0)
        {
            var emptyMessage = !string.IsNullOrWhiteSpace(view.Explainer?.EmptyQueueMessage)
                ? view.Explainer!.EmptyQueueMessage
                : string.IsNullOrWhiteSpace(projectId)
                    ? Strings.T("No pipeline jobs yet.")
                    : Strings.Format("No pipeline jobs yet for {0}.", projectId);

            return new FactoryProjectState(
                ProjectId: projectId,
                Status: FactoryLoadStatus.Empty,
                Jobs: jobs,
                Message: emptyMessage,
                Explainer: view.Explainer,
                PipelineView: view);
        }

        return new FactoryProjectState(
            ProjectId: projectId,
            Status: FactoryLoadStatus.Ready,
            Jobs: jobs,
            Message: "",
            Explainer: view.Explainer,
            PipelineView: view);
    }

    public static FactoryAssemblyLineView AssemblyLine(
        PipelineProjectView view,
        JsonNode? snapshot,
        string language)
    {
        ArgumentNullException.ThrowIfNull(view);
        var mergeLowRisk = snapshot is JsonObject snapObj && PipelineRun.PipelineRunSettings.FromJson(snapObj).MergeLowRisk;

        var lang = NormalizeLanguage(language);
        var projectId = view.ProjectId ?? "";
        var open = (snapshot as JsonObject)?["decisionsInbox"] is JsonObject inbox
            ? inbox["open"] as JsonArray
            : null;
        var questions = ProjectQuestions(view, open);
        var questionCounts = questions.GroupBy(question => question.JobId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var jobs = view.Jobs is null || view.Jobs.Count == 0
            ? ReadOnlyCollection<FactoryJobChip>.Empty
            : Array.AsReadOnly(view.Jobs.Select(job => ProjectChip(projectId, job, lang, mergeLowRisk) with
            {
                OpenQuestionCount = open is null ? null : questionCounts.GetValueOrDefault(job.JobId ?? "")
            }).ToArray());

        return new FactoryAssemblyLineView(
            ProjectId: projectId,
            Jobs: jobs,
            Questions: questions,
            QuestionsAvailable: open is not null,
            MaxConcurrentJobs: view.RecordedMaxConcurrentJobs);
    }

    static IReadOnlyList<FactoryQuestionView> ProjectQuestions(PipelineProjectView view, JsonArray? open)
    {
        var questions = new List<FactoryQuestionView>();
        var projectId = (view.ProjectId ?? "").Trim();
        if (open is null) return questions.AsReadOnly();

        foreach (var node in open)
        {
            if (node is not JsonObject row) continue;
            var decisionId = QuestionString(row["id"])?.Trim();
            var text = QuestionString(row["text"])?.Trim();
            var rowProjectId = QuestionString(row["projectId"])?.Trim();
            if (string.IsNullOrEmpty(decisionId) || string.IsNullOrEmpty(text) ||
                string.IsNullOrEmpty(rowProjectId) ||
                !string.Equals(rowProjectId, projectId, StringComparison.Ordinal)) continue;

            var segments = decisionId.Split(':');
            if (segments.Length != 3 || segments[0] != "pipeline" ||
                segments.Any(string.IsNullOrWhiteSpace)) continue;
            var jobId = segments[1];
            if (!string.IsNullOrWhiteSpace(QuestionString(row["answer"]))) continue;
            if (row.TryGetPropertyValue("workId", out var workIdNode))
            {
                var workId = QuestionString(workIdNode)?.Trim();
                if (workId is null || (workId.Length > 0 &&
                    !string.Equals(workId, jobId, StringComparison.Ordinal))) continue;
            }

            var title = QuestionString(row["workTitle"]);
            if (string.IsNullOrWhiteSpace(title))
                title = view.Jobs?.FirstOrDefault(job =>
                    string.Equals(job.JobId, jobId, StringComparison.Ordinal))?.Title;
            if (string.IsNullOrWhiteSpace(title)) title = jobId;
            var suggestion = QuestionString(row["suggestion"]);
            var choices = QuestionChoices(row["options"]);
            if (choices.Count == 0) choices = QuestionChoices(row["choices"]);

            questions.Add(new FactoryQuestionView(
                ProjectId: projectId,
                JobId: jobId,
                DecisionId: decisionId,
                JobTitle: title,
                Text: text,
                Suggestion: string.IsNullOrWhiteSpace(suggestion) ? "" : suggestion,
                Breaks: row["breaks"] is JsonValue breaks && breaks.TryGetValue<bool>(out var value) && value,
                At: DateTimeOffset.TryParse(QuestionString(row["at"]), CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var at) ? at : null,
                Choices: choices));
        }

        return questions.AsReadOnly();
    }

    static string? QuestionString(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    static IReadOnlyList<string> QuestionChoices(JsonNode? node)
    {
        var choices = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (node is JsonArray array)
        {
            foreach (var item in array)
            {
                var choice = QuestionString(item)?.Trim();
                if (!string.IsNullOrEmpty(choice) && seen.Add(choice)) choices.Add(choice);
            }
        }
        return choices.AsReadOnly();
    }

    static string NormalizeLanguage(string? language) =>
        string.Equals(language?.Trim(), "it", StringComparison.OrdinalIgnoreCase) ? "it" : "en";

    static FactoryJobChip ProjectChip(string projectId, PipelineJobRow job, string lang, bool mergeLowRisk)
    {
        var (node, state, plainWords) = MapStatus(job, lang, mergeLowRisk);
        var facts = job.FactoryFacts;

        return new FactoryJobChip(
            ProjectId: projectId,
            JobId: job.JobId ?? "",
            Title: job.Title ?? "",
            Node: node,
            State: state,
            PlainWords: plainWords,
            ElapsedTimeDisplay: job.ElapsedTimeDisplay ?? "",
            OpenQuestionCount: null,
            PullRequestNumber: facts?.PullRequestNumber,
            Route: CopyRoute(facts?.Route, lang));
    }

    static FactoryRouteView CopyRoute(FactoryRouteView? route, string lang)
    {
        if (route is null)
        {
            return new FactoryRouteView(
                FactoryRouteStatus.NotRecorded,
                null,
                null,
                null,
                null,
                null,
                ReadOnlyCollection<FactoryLaneView>.Empty);
        }

        if (route.Lanes is null) return route with { Lanes = ReadOnlyCollection<FactoryLaneView>.Empty };
        if (lang != "it") return route;

        return route with
        {
            Lanes = Array.AsReadOnly(route.Lanes.Select(lane => lane with
            {
                Label = lane.LaneId switch
                {
                    "reviewer-code" => Strings.T("Code", lang),
                    "reviewer-interface" => Strings.T("Interface", lang),
                    "reviewer-security" => Strings.T("Security", lang),
                    _ => lane.Label
                }
            }).ToArray())
        };
    }

    static (FactoryNodeId Node, FactoryChipState State, string PlainWords) MapStatus(
        PipelineJobRow job,
        string lang,
        bool mergeLowRisk)
    {
        var rawStatus = job.FactoryFacts is not null ? job.FactoryFacts.Status : job.Stage;
        var trimmedRaw = (rawStatus ?? "").Trim();
        var normalized = trimmedRaw.ToLowerInvariant();

        return normalized switch
        {
            "queued" => (
                FactoryNodeId.Requests,
                FactoryChipState.InProgress,
                Strings.T("Queued for intake", lang)),
            "intake" => (
                FactoryNodeId.Requests,
                FactoryChipState.InProgress,
                Strings.T("Evaluating request", lang)),
            "waiting" or "waiting-questions" or "questions" => (
                FactoryNodeId.Questions,
                FactoryChipState.WaitingForYou,
                Strings.T("Awaiting answers to questions", lang)),
            "specifying" => (
                FactoryNodeId.Specification,
                FactoryChipState.InProgress,
                Strings.T("Specifying tasks and acceptance tests", lang)),
            "awaiting-approval" => (
                FactoryNodeId.Specification,
                FactoryChipState.WaitingForYou,
                Strings.T("Spec and tests ready for approval", lang)),
            "approved" => (
                FactoryNodeId.Builds,
                FactoryChipState.InProgress,
                ApprovedWords(job.ScheduleReason, lang)),
            "routing" => (
                FactoryNodeId.Builds,
                FactoryChipState.InProgress,
                Strings.T("Routing builder and reviewer", lang)),
            "building" => (
                FactoryNodeId.Builds,
                FactoryChipState.InProgress,
                TaskWords(job, lang, "Building task {0} of {1}", "Building job")),
            "gating" => (
                FactoryNodeId.Tests,
                FactoryChipState.InProgress,
                TaskWords(job, lang, "Acceptance gate is checking task {0} of {1}", "Testing job")),
            "reviewing" => (
                FactoryNodeId.Reviews,
                FactoryChipState.InProgress,
                TaskWords(job, lang, "Reviewing task {0} of {1}", "Reviewing job")),
            "syncing" => (
                FactoryNodeId.Approve,
                FactoryChipState.InProgress,
                Strings.T("Syncing changes with main", lang)),
            "ready-local" => (
                FactoryNodeId.YouDecide,
                FactoryChipState.WaitingForYou,
                Join(
                    Strings.T("Checks passed on local branch", lang),
                    Strings.T("Needs you: merge locally or push", lang),
                    job.FactoryFacts?.AwaitingOwnerReason)),
            "opening-pr" => (
                FactoryNodeId.PullRequest,
                FactoryChipState.InProgress,
                Join(Strings.T("Opening pull request", lang), job.FactoryFacts?.PushError)),
            "pull-request" => PullRequestChip(job.FactoryFacts, lang, mergeLowRisk),
            "merging" => (
                FactoryNodeId.PullRequest,
                FactoryChipState.InProgress,
                Strings.T("Merging pull request into main", lang)),
            "merged" => (
                FactoryNodeId.PullRequest,
                FactoryChipState.Done,
                Strings.T("Merged into main", lang)),
            "awaiting-owner" => AwaitingOwnerChip(job.FactoryFacts, lang),
            "dropped" => Inactive(Strings.T("Job dropped", lang)),
            "stopped" => Inactive(Strings.T("Job stopped", lang)),
            "rejected" => Inactive(Join(
                Strings.T("Request rejected", lang),
                job.FactoryFacts?.RejectionReason)),
            "withdrawn" => Inactive(Strings.T("Request withdrawn", lang)),
            _ => FallbackUnknown(trimmedRaw, normalized, lang)
        };
    }

    static (FactoryNodeId Node, FactoryChipState State, string PlainWords) AwaitingOwnerChip(
        FactoryJobFacts? facts,
        string lang)
    {
        if (facts is null || string.IsNullOrWhiteSpace(facts.AwaitingOwnerReason))
        {
            return (FactoryNodeId.YouDecide, FactoryChipState.WaitingForYou, Strings.T("Needs you", lang));
        }

        var trimmed = facts.AwaitingOwnerReason.Trim();
        var normalized = trimmed.ToLowerInvariant();
        var culture = FormatCulture(lang);
        var lane = string.IsNullOrWhiteSpace(facts.AwaitingOwnerLane)
            ? Strings.T("Unknown", lang)
            : facts.AwaitingOwnerLane.Trim();
        var mergeError = string.IsNullOrWhiteSpace(facts.MergeError)
            ? trimmed
            : facts.MergeError.Trim();

        string Detail(string key, params object[] args)
        {
            var detail = args.Length == 0
                ? Strings.T(key, lang)
                : string.Format(culture, Strings.T(key, lang), args);
            return string.Format(culture, Strings.T("Needs you: {0}", lang), detail);
        }

        (FactoryNodeId Node, string PlainWords)? match = normalized switch
        {
            "invalid risk" => (FactoryNodeId.YouDecide, Detail("Invalid risk or part flags")),
            "no-row" => (FactoryNodeId.YouDecide, Detail("No routing row for {0}", lane)),
            "no eligible model" => (FactoryNodeId.YouDecide, Detail("No eligible model for {0}", lane)),
            "branch-name" => (FactoryNodeId.YouDecide, Detail("Invalid job branch name")),
            "builder-quota" => (FactoryNodeId.Builds, Strings.T("Needs you: builder quota exhausted", lang)),
            "reviewer-quota" => (FactoryNodeId.Reviews, Strings.T("Needs you: reviewer quota exhausted", lang)),
            "gate-not-ported" => (FactoryNodeId.YouDecide, Detail("Acceptance gate unavailable")),
            "gate-returns" => (FactoryNodeId.Tests, Strings.T("Needs you: acceptance gate failed repeatedly", lang)),
            "review-rounds" => (FactoryNodeId.Reviews, Strings.T("Needs you: review rounds limit reached", lang)),
            "merge conflict" => (FactoryNodeId.YouDecide, Detail("Conflict with main")),
            "post-sync gate failed" => (FactoryNodeId.YouDecide, Detail("Checks failed after syncing with main")),
            "no linked github repository" => (FactoryNodeId.YouDecide, Strings.T("Needs you: merge locally or push", lang)),
            "unexpected-pr" => (FactoryNodeId.YouDecide, Detail("An unexpected pull request already exists")),
            "failed to open pr" => (FactoryNodeId.YouDecide, Detail("Could not open pull request")),
            "merge-failed" => (FactoryNodeId.PullRequest, string.Format(culture, Strings.T("Needs you: merge failed ({0})", lang), mergeError)),
            "dirty-worktree" => (FactoryNodeId.YouDecide, Detail("Work folder has unsaved changes")),
            _ => null
        };

        if (match is { } matched)
        {
            return (matched.Node, FactoryChipState.WaitingForYou, matched.PlainWords);
        }

        if (normalized.Contains("question", StringComparison.Ordinal))
        {
            return (
                FactoryNodeId.Questions,
                FactoryChipState.WaitingForYou,
                Strings.T("Needs you: answer author questions", lang));
        }

        if (normalized.Contains("spec", StringComparison.Ordinal)
            || normalized.Contains("approval", StringComparison.Ordinal))
        {
            return (
                FactoryNodeId.Specification,
                FactoryChipState.WaitingForYou,
                Strings.T("Needs you: approve spec and tests", lang));
        }

        return (
            FactoryNodeId.YouDecide,
            FactoryChipState.WaitingForYou,
            string.Format(culture, Strings.T("Needs you: {0}", lang), trimmed));
    }

    static (FactoryNodeId, FactoryChipState, string) Inactive(string words) =>
        (FactoryNodeId.Requests, FactoryChipState.Inactive, words);

    static string Join(params string?[] parts) =>
        string.Join(" ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));

    static (FactoryNodeId Node, FactoryChipState State, string PlainWords) PullRequestChip(
        FactoryJobFacts? facts,
        string lang,
        bool mergeLowRisk)
    {
        var number = facts?.PullRequestNumber;
        var open = number is int n && n > 0
            ? string.Format(FormatCulture(lang), Strings.T("Pull request #{0} open", lang), n)
            : Strings.T("Pull request open", lang);

        if (mergeLowRisk && string.Equals(facts?.Risk?.Trim(), "low", StringComparison.Ordinal))
        {
            return (FactoryNodeId.PullRequest, FactoryChipState.InProgress, open);
        }

        return (
            FactoryNodeId.PullRequest,
            FactoryChipState.WaitingForYou,
            Join(open, Strings.T("Needs you: merge pull request", lang)));
    }

    static string ApprovedWords(string? scheduleReason, string lang)
    {
        if (string.IsNullOrWhiteSpace(scheduleReason))
        {
            return Strings.T("Approved, waiting to build", lang);
        }

        return string.Format(
            FormatCulture(lang),
            Strings.T("Approved, waiting to build ({0})", lang),
            scheduleReason);
    }

    static string TaskWords(PipelineJobRow job, string lang, string countedKey, string genericKey)
    {
        var facts = job.FactoryFacts;
        if (facts?.TaskIndex is int taskIndex && taskIndex > 0
            && facts.TaskCount is int taskCount && taskCount > 0)
        {
            return string.Format(
                FormatCulture(lang),
                Strings.T(countedKey, lang),
                taskIndex,
                taskCount);
        }

        return Strings.T(genericKey, lang);
    }

    static CultureInfo FormatCulture(string lang) =>
        CultureInfo.GetCultureInfo(lang == "it" ? "it-IT" : "en-US");

    static (FactoryNodeId Node, FactoryChipState State, string PlainWords) FallbackUnknown(
        string trimmedRaw,
        string normalized,
        string lang)
    {
        var unknown = Strings.T("Unknown", lang);
        var plainWords = trimmedRaw.Length > 0 && !string.Equals(normalized, "unknown", StringComparison.Ordinal)
            ? $"{unknown} {trimmedRaw}"
            : unknown;
        return (FactoryNodeId.Requests, FactoryChipState.Inactive, plainWords);
    }

    public static string? ReadAttemptsDir(JsonNode? appPayload)
    {
        if (appPayload is not JsonObject obj)
        {
            return null;
        }

        if (obj["attemptsDir"] is not JsonValue value || !value.TryGetValue<string>(out var raw))
        {
            return null;
        }

        var trimmed = raw.Trim();
        if (trimmed.Length == 0 || !Path.IsPathRooted(trimmed))
        {
            return null;
        }

        return trimmed;
    }

    static FactoryJobItem ProjectJob(PipelineJobRow job)
    {
        var activeStage = job.Strip?.Stages.FirstOrDefault(s => s.Status == PipelineStageStatus.Active);
        var activeStageLabel = !string.IsNullOrWhiteSpace(activeStage?.Label)
            ? activeStage!.Label
            : !string.IsNullOrWhiteSpace(job.StageDisplay)
                ? job.StageDisplay
                : job.Stage;

        var activePlainWords = job.Strip?.ActiveStagePlainWords ?? "";
        var normalizedStage = (job.Stage ?? "").Trim();
        var isDone = string.Equals(normalizedStage, "merged", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(normalizedStage, "dropped", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(normalizedStage, "completed", StringComparison.OrdinalIgnoreCase);

        return new FactoryJobItem(
            JobId: job.JobId,
            Title: job.Title,
            Stage: job.Stage ?? "",
            StageDisplay: job.StageDisplay,
            ActiveStageLabel: activeStageLabel,
            ActivePlainWords: activePlainWords,
            ElapsedTimeDisplay: job.ElapsedTimeDisplay,
            TokensDisplay: job.TokensDisplay,
            QuotaDisplay: job.QuotaDisplay,
            NeedsYourDecision: job.NeedsYourDecision,
            DecisionLabel: job.DecisionLabel,
            ScheduleReason: job.ScheduleReason,
            IsDone: isDone,
            CanMerge: job.CanMerge,
            CanRetryMerge: job.CanRetryMerge,
            CanDrop: job.CanDrop,
            StageDetails: job.StageDetails);
    }
}

public sealed class FactoryLoader
{
    readonly PlanwharfApi api;
    readonly Func<string, string, PipelineProjectView> reader;
    long sequence;

    public FactoryLoader(
        PlanwharfApi api,
        Func<string, string, PipelineProjectView>? reader = null)
    {
        this.api = api ?? throw new ArgumentNullException(nameof(api));
        this.reader = reader ?? ((attempts, pid) => PipelineViews.ReadProjectView(attempts, pid));
    }

    public long LatestSequence => Interlocked.Read(ref sequence);

    public bool IsSuperseded(long loadSequence) => loadSequence != Interlocked.Read(ref sequence);

    public async Task<FactoryProjectState> LoadAsync(string? projectId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var loadSequence = Interlocked.Increment(ref sequence);

        if (string.IsNullOrWhiteSpace(projectId) || !AcceptanceGate.SafeId(projectId))
        {
            return FactoryViews.Unavailable(projectId, Strings.T("Select an existing project."));
        }

        var validProjectId = projectId;
        try
        {
            var appPayload = await api.GetAsync("/api/app").WaitAsync(ct).ConfigureAwait(false);
            if (IsSuperseded(loadSequence))
            {
                return FactoryViews.Unavailable(
                    validProjectId,
                    Strings.T("Factory is unavailable."),
                    "Superseded by a newer factory load.");
            }

            var attemptsDir = FactoryViews.ReadAttemptsDir(appPayload);
            if (!PipelineViews.TryResolveProjectJobsDir(attemptsDir, validProjectId, out var resolvedAttemptsRoot, out _))
            {
                return FactoryViews.Unavailable(validProjectId, Strings.T("Factory is unavailable."));
            }

            var projectView = reader(resolvedAttemptsRoot, validProjectId);
            if (IsSuperseded(loadSequence))
            {
                return FactoryViews.Unavailable(
                    validProjectId,
                    Strings.T("Factory is unavailable."),
                    "Superseded by a newer factory load.");
            }

            return FactoryViews.Project(projectView) with { AttemptsDir = resolvedAttemptsRoot };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            return FactoryViews.Unavailable(validProjectId, Strings.T("Factory is unavailable."), ex.Message);
        }
        catch (Exception ex)
        {
            return FactoryViews.Unavailable(validProjectId, Strings.T("Factory is unavailable."), ex.Message);
        }
    }
}
