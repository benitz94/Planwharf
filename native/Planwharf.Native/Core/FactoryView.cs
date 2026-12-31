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
