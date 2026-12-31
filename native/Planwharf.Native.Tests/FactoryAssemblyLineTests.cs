using System.Text.Json.Nodes;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public sealed class FactoryAssemblyLineTests
{
    static PipelineJobRow MakeRow(
        string jobId,
        string stage,
        string? title = null,
        string elapsed = "2m 5s",
        FactoryJobFacts? facts = null,
        string? scheduleReason = null,
        bool needsYourDecision = false) =>
        new(
            JobId: jobId,
            Title: title ?? $"Title for {jobId}",
            Stage: stage,
            StageDisplay: stage,
            ElapsedTimeDisplay: elapsed,
            TokensDisplay: "tokens not reported",
            QuotaDisplay: "not reported",
            NeedsYourDecision: needsYourDecision,
            DecisionLabel: null,
            ScheduleReason: scheduleReason,
            CanMerge: false,
            CanRetryMerge: false,
            CanDrop: true,
            StageDetails: [],
            Strip: null,
            FactoryFacts: facts);

    static FactoryJobFacts MakeFacts(
        string projectId,
        string jobId,
        string status,
        FactoryRouteView? route = null,
        int? pullRequestNumber = null,
        int? taskIndex = null,
        int? taskCount = null) =>
        new(
            ProjectId: projectId,
            JobId: jobId,
            Status: status,
            AwaitingOwnerReason: "",
            AwaitingOwnerLane: "",
            Risk: "",
            ReportedTimeMs: null,
            Route: route!,
            PullRequestNumber: pullRequestNumber,
            TaskIndex: taskIndex,
            TaskCount: taskCount,
            CurrentRound: null,
            ReviewReturns: null,
            GateReturns: null);

    [Fact]
    public void AssemblyLine_NullView_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() =>
            FactoryViews.AssemblyLine(null!, null, "en"));
    }

    [Fact]
    public void AssemblyLine_NullJobsAndNullProjectId_ReturnsEmptyReadOnlyResult()
    {
        var view = new PipelineProjectView(
            ProjectId: null!,
            Jobs: null!,
            Explainer: null,
            RecordedMaxConcurrentJobs: 4);

        var result = FactoryViews.AssemblyLine(view, null, "en");

        Assert.Equal("", result.ProjectId);
        Assert.Empty(result.Jobs);
        Assert.Empty(result.Questions);
        Assert.False(result.QuestionsAvailable);
        Assert.Equal(4, result.MaxConcurrentJobs);
        Assert.Throws<NotSupportedException>(() => ((IList<FactoryQuestionView>)result.Questions).Clear());
    }

    [Theory]
    [InlineData("queued", "en", FactoryNodeId.Requests, FactoryChipState.InProgress, "Queued for intake")]
    [InlineData("  QuEuEd  ", "en", FactoryNodeId.Requests, FactoryChipState.InProgress, "Queued for intake")]
    [InlineData("queued", "it", FactoryNodeId.Requests, FactoryChipState.InProgress, "In coda per l’accettazione")]
    [InlineData("intake", "en", FactoryNodeId.Requests, FactoryChipState.InProgress, "Evaluating request")]
    [InlineData("\tInTake ", " IT ", FactoryNodeId.Requests, FactoryChipState.InProgress, "Valutazione della richiesta")]
    [InlineData("waiting", "en", FactoryNodeId.Questions, FactoryChipState.WaitingForYou, "Awaiting answers to questions")]
    [InlineData("waiting-questions", "en", FactoryNodeId.Questions, FactoryChipState.WaitingForYou, "Awaiting answers to questions")]
    [InlineData("questions", "en", FactoryNodeId.Questions, FactoryChipState.WaitingForYou, "Awaiting answers to questions")]
    [InlineData("  Waiting-Questions  ", "it", FactoryNodeId.Questions, FactoryChipState.WaitingForYou, "In attesa di risposte alle domande")]
    [InlineData("specifying", "en", FactoryNodeId.Specification, FactoryChipState.InProgress, "Specifying tasks and acceptance tests")]
    [InlineData(" SPECIFYING ", "it", FactoryNodeId.Specification, FactoryChipState.InProgress, "Definizione di attività e test di accettazione")]
    [InlineData("awaiting-approval", "en", FactoryNodeId.Specification, FactoryChipState.WaitingForYou, "Spec and tests ready for approval")]
    [InlineData(" Awaiting-Approval ", "it", FactoryNodeId.Specification, FactoryChipState.WaitingForYou, "Specifica e test pronti per l’approvazione")]
    public void AssemblyLine_OwnedStatusesAndAliases_MapInEnglishAndItalian(
        string rawStatus,
        string language,
        FactoryNodeId expectedNode,
        FactoryChipState expectedState,
        string expectedWords)
    {
        var rowWithFacts = MakeRow(
            "job-facts",
            stage: "queued",
            facts: MakeFacts("proj-1", "job-facts", rawStatus));
        var rowWithoutFacts = MakeRow("job-row", stage: rawStatus);

        var view = new PipelineProjectView("proj-1", [rowWithFacts, rowWithoutFacts]);
        var result = FactoryViews.AssemblyLine(view, null, language);

        Assert.Equal(2, result.Jobs.Count);
        foreach (var chip in result.Jobs)
        {
            Assert.Equal(expectedNode, chip.Node);
            Assert.Equal(expectedState, chip.State);
            Assert.Equal(expectedWords, chip.PlainWords);
            Assert.Null(chip.OpenQuestionCount);
        }

        Assert.Equal(rawStatus, rowWithFacts.FactoryFacts!.Status);
        Assert.Equal(rawStatus, rowWithoutFacts.Stage);
    }

    [Theory]
    [InlineData("", "en", "Unknown")]
    [InlineData("   ", "it", "Sconosciuto")]
    [InlineData("unknown", "en", "Unknown")]
    [InlineData(" UNKNOWN ", "it", "Sconosciuto")]
    [InlineData("  CustomFutureState  ", "en", "Unknown CustomFutureState")]
    [InlineData("  CustomFutureState  ", "it", "Sconosciuto CustomFutureState")]
    [InlineData("fr", "en", "Unknown fr")]
    public void AssemblyLine_UnrecognizedAndBlankStatuses_UseInactiveFallbackNeverDone(
        string rawStatus,
        string language,
        string expectedWords)
    {
        var row = MakeRow("job-unknown", stage: rawStatus);
        var view = new PipelineProjectView("proj-1", [row]);

        var result = FactoryViews.AssemblyLine(view, null, language);
        var chip = Assert.Single(result.Jobs);

        Assert.Equal(FactoryNodeId.Requests, chip.Node);
        Assert.Equal(FactoryChipState.Inactive, chip.State);
        Assert.NotEqual(FactoryChipState.Done, chip.State);
        Assert.Equal(expectedWords, chip.PlainWords);
    }

    [Theory]
    [InlineData("fr", "Queued for intake")]
    [InlineData("", "Queued for intake")]
    [InlineData("en-US", "Queued for intake")]
    [InlineData("it-IT", "Queued for intake")]
    [InlineData(" it ", "In coda per l’accettazione")]
    [InlineData("IT", "In coda per l’accettazione")]
    public void AssemblyLine_LanguageRule_OnlyTrimmedItIsItalian(string language, string expectedWords)
    {
        var view = new PipelineProjectView("proj-1", [MakeRow("job-1", "queued")]);

        var result = FactoryViews.AssemblyLine(view, null, language);

        Assert.Equal(expectedWords, Assert.Single(result.Jobs).PlainWords);
    }

    [Fact]
    public void AssemblyLine_PreservesOrderSnapshotAndCurrentLanguage()
    {
        var previousLanguage = Strings.CurrentLanguage;
        try
        {
            Strings.CurrentLanguage = "it";

            var snapshot = JsonNode.Parse(
                """
                {
                  "decisionsInbox": {
                    "open": [
                      { "id": "pipeline:job-2:q1", "projectId": "proj-order", "text": "Pick one" }
                    ]
                  },
                  "settings": { "mergeLowRisk": true }
                }
                """)!;
            var beforeSnapshot = snapshot.ToJsonString();

            var view = new PipelineProjectView(
                ProjectId: "proj-order",
                Jobs:
                [
                    MakeRow("job-3", "queued", title: "Third created", elapsed: "10s"),
                    MakeRow("job-1", "waiting", title: "First created", elapsed: "time not reported"),
                    MakeRow("job-2", "awaiting-approval", title: "Second created", elapsed: "1m 30s")
                ],
                RecordedMaxConcurrentJobs: 2);

            var enResult = FactoryViews.AssemblyLine(view, snapshot, "en");

            Assert.Equal("it", Strings.CurrentLanguage);
            Assert.Equal(beforeSnapshot, snapshot.ToJsonString());
            Assert.Equal("proj-order", enResult.ProjectId);
            Assert.Equal(2, enResult.MaxConcurrentJobs);
            Assert.Empty(enResult.Questions);
            Assert.False(enResult.QuestionsAvailable);

            Assert.Collection(
                enResult.Jobs,
                first =>
                {
                    Assert.Equal("proj-order", first.ProjectId);
                    Assert.Equal("job-3", first.JobId);
                    Assert.Equal("Third created", first.Title);
                    Assert.Equal("10s", first.ElapsedTimeDisplay);
                    Assert.Null(first.OpenQuestionCount);
                },
                second =>
                {
                    Assert.Equal("job-1", second.JobId);
                    Assert.Equal("First created", second.Title);
                    Assert.Equal("time not reported", second.ElapsedTimeDisplay);
                    Assert.Null(second.OpenQuestionCount);
                },
                third =>
                {
                    Assert.Equal("job-2", third.JobId);
                    Assert.Equal("Second created", third.Title);
                    Assert.Equal("1m 30s", third.ElapsedTimeDisplay);
                    Assert.Null(third.OpenQuestionCount);
                });

            Strings.CurrentLanguage = "en";
            var itResult = FactoryViews.AssemblyLine(view, snapshot, "IT");
            Assert.Equal("en", Strings.CurrentLanguage);
            Assert.Equal("In coda per l’accettazione", itResult.Jobs[0].PlainWords);
        }
        finally
        {
            Strings.CurrentLanguage = previousLanguage;
        }
    }

    [Fact]
    public void AssemblyLine_CopiesRouteAndPullRequestNumber_OrUsesNotRecordedFallback()
    {
        var recordedRoute = new FactoryRouteView(
            Status: FactoryRouteStatus.Ready,
            Risk: "medium",
            TouchesInterface: true,
            TouchesSecurity: false,
            MaxReviewRounds: 3,
            MaxGateReturns: 2,
            Lanes:
            [
                new FactoryLaneView("builder", "Builder", FactoryLaneState.Chosen, "m-build", "openai"),
                new FactoryLaneView("reviewer-code", "Code", FactoryLaneState.Chosen, "m-code", "anthropic"),
                new FactoryLaneView("reviewer-interface", "Interface", FactoryLaneState.Chosen, "m-ui", "google"),
                new FactoryLaneView("reviewer-security", "Security", FactoryLaneState.Skipped, "", "")
            ]);

        var withFacts = MakeRow(
            "job-routed",
            stage: "queued",
            facts: MakeFacts("proj-route", "job-routed", "specifying", recordedRoute, pullRequestNumber: 42));
        var withoutFacts = MakeRow("job-plain", stage: "intake");

        var view = new PipelineProjectView("proj-route", [withFacts, withoutFacts]);
        var result = FactoryViews.AssemblyLine(view, null, "en");

        var routedChip = result.Jobs[0];
        Assert.Equal(42, routedChip.PullRequestNumber);
        Assert.Equal(recordedRoute, routedChip.Route);
        Assert.Equal(4, routedChip.Route.Lanes.Count);
        Assert.Equal("Builder", routedChip.Route.Lanes[0].Label);

        var plainChip = result.Jobs[1];
        Assert.Null(plainChip.PullRequestNumber);
        Assert.Equal(FactoryRouteStatus.NotRecorded, plainChip.Route.Status);
        Assert.Empty(plainChip.Route.Lanes);
    }

    static void AssertInProgress(
        FactoryJobChip chip,
        FactoryNodeId node,
        string words)
    {
        Assert.Equal(node, chip.Node);
        Assert.Equal(FactoryChipState.InProgress, chip.State);
        Assert.NotEqual(FactoryNodeId.YouDecide, chip.Node);
        Assert.NotEqual(FactoryChipState.WaitingForYou, chip.State);
        Assert.NotEqual(FactoryChipState.Done, chip.State);
        Assert.Equal(words, chip.PlainWords);
        Assert.Null(chip.OpenQuestionCount);
    }

    [Theory]
    [InlineData("routing", "en", FactoryNodeId.Builds, "Routing builder and reviewer")]
    [InlineData("  RoUtInG  ", "it", FactoryNodeId.Builds, "Assegnazione di costruttore e revisore")]
    [InlineData("syncing", "en", FactoryNodeId.Approve, "Syncing changes with main")]
    [InlineData(" SYNCING ", "it", FactoryNodeId.Approve, "Sincronizzazione delle modifiche con main")]
    [InlineData("approved", "en", FactoryNodeId.Builds, "Approved, waiting to build")]
    [InlineData(" Approved ", "it", FactoryNodeId.Builds, "Approvato, in attesa di costruzione")]
    public void AssemblyLine_RoutingSyncingAndPlainApproved_MapInEnglishAndItalian(
        string rawStatus,
        string language,
        FactoryNodeId expectedNode,
        string expectedWords)
    {
        var withFacts = MakeRow(
            "job-facts",
            stage: "queued",
            facts: MakeFacts("proj-1", "job-facts", rawStatus),
            scheduleReason: "   ");
        var fromStage = MakeRow("job-stage", stage: rawStatus, scheduleReason: "");

        var result = FactoryViews.AssemblyLine(
            new PipelineProjectView("proj-1", [withFacts, fromStage]),
            null,
            language);

        Assert.Equal(2, result.Jobs.Count);
        AssertInProgress(result.Jobs[0], expectedNode, expectedWords);
        AssertInProgress(result.Jobs[1], expectedNode, expectedWords);
        Assert.Equal(rawStatus, withFacts.FactoryFacts!.Status);
        Assert.Equal(rawStatus, fromStage.Stage);
        Assert.Equal("   ", withFacts.ScheduleReason);
    }

    [Theory]
    [InlineData("cap", "en", "Approved, waiting to build (cap)")]
    [InlineData("cap", "it", "Approvato, in attesa di costruzione (cap)")]
    [InlineData("quota", "en", "Approved, waiting to build (quota)")]
    [InlineData("quota", "it", "Approvato, in attesa di costruzione (quota)")]
    [InlineData("model-busy", "en", "Approved, waiting to build (model-busy)")]
    [InlineData("model-busy", "it", "Approvato, in attesa di costruzione (model-busy)")]
    [InlineData("worktree-collision", "en", "Approved, waiting to build (worktree-collision)")]
    [InlineData("worktree-collision", "it", "Approvato, in attesa di costruzione (worktree-collision)")]
    [InlineData("branch-collision", "en", "Approved, waiting to build (branch-collision)")]
    [InlineData("branch-collision", "it", "Approvato, in attesa di costruzione (branch-collision)")]
    [InlineData(" Keep This Reason ", "en", "Approved, waiting to build ( Keep This Reason )")]
    [InlineData(" Keep This Reason ", "it", "Approvato, in attesa di costruzione ( Keep This Reason )")]
    public void AssemblyLine_ApprovedScheduleReasons_StayInProgressOnBuilds(
        string reason,
        string language,
        string expectedWords)
    {
        var withFacts = MakeRow(
            "job-facts",
            stage: "queued",
            facts: MakeFacts("proj-1", "job-facts", "  Approved "),
            scheduleReason: reason,
            needsYourDecision: true);
        var fromStage = MakeRow(
            "job-stage",
            stage: "approved",
            scheduleReason: reason,
            needsYourDecision: true);

        var result = FactoryViews.AssemblyLine(
            new PipelineProjectView("proj-1", [withFacts, fromStage]),
            null,
            language);

        AssertInProgress(result.Jobs[0], FactoryNodeId.Builds, expectedWords);
        AssertInProgress(result.Jobs[1], FactoryNodeId.Builds, expectedWords);
        Assert.Equal(reason, withFacts.ScheduleReason);
        Assert.Equal(reason, fromStage.ScheduleReason);
        Assert.Equal("  Approved ", withFacts.FactoryFacts!.Status);
    }

    [Theory]
    [InlineData("building", 2, 3, "en", FactoryNodeId.Builds, "Building task 2 of 3")]
    [InlineData(" BUILDING ", 2, 3, "it", FactoryNodeId.Builds, "Costruzione dell’attività 2 di 3")]
    [InlineData("building", 5, 3, "en", FactoryNodeId.Builds, "Building task 5 of 3")]
    [InlineData("building", 5, 3, "it", FactoryNodeId.Builds, "Costruzione dell’attività 5 di 3")]
    [InlineData("gating", 1, 4, "en", FactoryNodeId.Tests, "Acceptance gate is checking task 1 of 4")]
    [InlineData(" Gating ", 1, 4, "it", FactoryNodeId.Tests, "Il controllo di accettazione sta verificando l’attività 1 di 4")]
    [InlineData("gating", 9, 2, "en", FactoryNodeId.Tests, "Acceptance gate is checking task 9 of 2")]
    [InlineData("gating", 9, 2, "it", FactoryNodeId.Tests, "Il controllo di accettazione sta verificando l’attività 9 di 2")]
    [InlineData("reviewing", 2, 4, "en", FactoryNodeId.Reviews, "Reviewing task 2 of 4")]
    [InlineData(" Reviewing ", 2, 4, "it", FactoryNodeId.Reviews, "Revisione dell’attività 2 di 4")]
    [InlineData("reviewing", 8, 1, "en", FactoryNodeId.Reviews, "Reviewing task 8 of 1")]
    [InlineData("reviewing", 8, 1, "it", FactoryNodeId.Reviews, "Revisione dell’attività 8 di 1")]
    public void AssemblyLine_RecordedTaskCounts_FormatEvenWhenIndexExceedsCount(
        string rawStatus,
        int taskIndex,
        int taskCount,
        string language,
        FactoryNodeId expectedNode,
        string expectedWords)
    {
        var row = MakeRow(
            "job-tasks",
            stage: "queued",
            facts: MakeFacts(
                "proj-1",
                "job-tasks",
                rawStatus,
                taskIndex: taskIndex,
                taskCount: taskCount));

        var result = FactoryViews.AssemblyLine(
            new PipelineProjectView("proj-1", [row]),
            null,
            language);

        AssertInProgress(Assert.Single(result.Jobs), expectedNode, expectedWords);
        Assert.Equal(taskIndex, row.FactoryFacts!.TaskIndex);
        Assert.Equal(taskCount, row.FactoryFacts.TaskCount);
        Assert.Equal(rawStatus, row.FactoryFacts.Status);
    }

    [Theory]
    [InlineData("building", null, null, "en", FactoryNodeId.Builds, "Building job")]
    [InlineData("building", null, null, "it", FactoryNodeId.Builds, "Costruzione dell’attività")]
    [InlineData("building", null, 3, "en", FactoryNodeId.Builds, "Building job")]
    [InlineData("building", 2, null, "it", FactoryNodeId.Builds, "Costruzione dell’attività")]
    [InlineData("building", 0, 3, "en", FactoryNodeId.Builds, "Building job")]
    [InlineData("building", 2, 0, "it", FactoryNodeId.Builds, "Costruzione dell’attività")]
    [InlineData("building", 0, 0, "en", FactoryNodeId.Builds, "Building job")]
    [InlineData("building", -1, 3, "en", FactoryNodeId.Builds, "Building job")]
    [InlineData("gating", null, null, "en", FactoryNodeId.Tests, "Testing job")]
    [InlineData("gating", null, null, "it", FactoryNodeId.Tests, "Test dell’attività")]
    [InlineData("gating", 0, 4, "en", FactoryNodeId.Tests, "Testing job")]
    [InlineData("gating", 2, 0, "it", FactoryNodeId.Tests, "Test dell’attività")]
    [InlineData("gating", null, 4, "en", FactoryNodeId.Tests, "Testing job")]
    [InlineData("reviewing", null, null, "en", FactoryNodeId.Reviews, "Reviewing job")]
    [InlineData("reviewing", null, null, "it", FactoryNodeId.Reviews, "Revisione dell’attività")]
    [InlineData("reviewing", 0, 3, "en", FactoryNodeId.Reviews, "Reviewing job")]
    [InlineData("reviewing", 2, 0, "it", FactoryNodeId.Reviews, "Revisione dell’attività")]
    [InlineData("reviewing", 3, null, "en", FactoryNodeId.Reviews, "Reviewing job")]
    public void AssemblyLine_MissingOrZeroTaskCounts_UseGenericJobWords(
        string rawStatus,
        int? taskIndex,
        int? taskCount,
        string language,
        FactoryNodeId expectedNode,
        string expectedWords)
    {
        var row = MakeRow(
            "job-tasks",
            stage: "queued",
            facts: MakeFacts(
                "proj-1",
                "job-tasks",
                rawStatus,
                taskIndex: taskIndex,
                taskCount: taskCount));

        var result = FactoryViews.AssemblyLine(
            new PipelineProjectView("proj-1", [row]),
            null,
            language);

        AssertInProgress(Assert.Single(result.Jobs), expectedNode, expectedWords);
    }

    [Theory]
    [InlineData("building", "en", FactoryNodeId.Builds, "Building job")]
    [InlineData(" BUILDING ", "it", FactoryNodeId.Builds, "Costruzione dell’attività")]
    [InlineData("gating", "en", FactoryNodeId.Tests, "Testing job")]
    [InlineData(" gating ", "it", FactoryNodeId.Tests, "Test dell’attività")]
    [InlineData("reviewing", "en", FactoryNodeId.Reviews, "Reviewing job")]
    [InlineData(" reviewing ", "it", FactoryNodeId.Reviews, "Revisione dell’attività")]
    public void AssemblyLine_TaskStatusesWithoutFacts_UseGenericJobWords(
        string rawStatus,
        string language,
        FactoryNodeId expectedNode,
        string expectedWords)
    {
        var row = MakeRow("job-stage", stage: rawStatus);
        var result = FactoryViews.AssemblyLine(
            new PipelineProjectView("proj-1", [row]),
            null,
            language);

        AssertInProgress(Assert.Single(result.Jobs), expectedNode, expectedWords);
        Assert.Null(row.FactoryFacts);
        Assert.Equal(rawStatus, row.Stage);
    }

    [Fact]
    public void AssemblyLine_Reviewing_DoesNotNameAModelOrInventALane()
    {
        var route = new FactoryRouteView(
            Status: FactoryRouteStatus.Ready,
            Risk: "high",
            TouchesInterface: false,
            TouchesSecurity: true,
            MaxReviewRounds: 2,
            MaxGateReturns: 1,
            Lanes:
            [
                new FactoryLaneView("builder", "Builder", FactoryLaneState.Chosen, "claude-opus", "anthropic"),
                new FactoryLaneView("reviewer-security", "Security", FactoryLaneState.Chosen, "gpt-review", "openai")
            ]);
        var row = MakeRow(
            "job-review",
            stage: "building",
            facts: MakeFacts(
                "proj-1",
                "job-review",
                "reviewing",
                route,
                taskIndex: 2,
                taskCount: 4));

        var chip = Assert.Single(
            FactoryViews.AssemblyLine(new PipelineProjectView("proj-1", [row]), null, "en").Jobs);

        AssertInProgress(chip, FactoryNodeId.Reviews, "Reviewing task 2 of 4");
        Assert.DoesNotContain("claude", chip.PlainWords, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("gpt", chip.PlainWords, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(route, chip.Route);
        Assert.Equal("Security", chip.Route.Lanes[1].Label);
    }
}
