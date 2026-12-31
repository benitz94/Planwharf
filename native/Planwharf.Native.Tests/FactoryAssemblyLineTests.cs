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
        FactoryJobFacts? facts = null) =>
        new(
            JobId: jobId,
            Title: title ?? $"Title for {jobId}",
            Stage: stage,
            StageDisplay: stage,
            ElapsedTimeDisplay: elapsed,
            TokensDisplay: "tokens not reported",
            QuotaDisplay: "not reported",
            NeedsYourDecision: false,
            DecisionLabel: null,
            ScheduleReason: null,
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
        int? pullRequestNumber = null) =>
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
            TaskIndex: null,
            TaskCount: null,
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
}
