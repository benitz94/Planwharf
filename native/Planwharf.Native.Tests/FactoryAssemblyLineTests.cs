using System.Globalization;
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
            Assert.True(enResult.QuestionsAvailable);
            var question = Assert.Single(enResult.Questions);
            Assert.Equal("proj-order", question.ProjectId);
            Assert.Equal("job-2", question.JobId);
            Assert.Equal("pipeline:job-2:q1", question.DecisionId);
            Assert.Equal("Second created", question.JobTitle);
            Assert.Equal("Pick one", question.Text);
            Assert.Empty(question.Suggestion);
            Assert.False(question.Breaks);
            Assert.Empty(question.Choices);
            Assert.Null(question.At);

            Assert.Collection(
                enResult.Jobs,
                first =>
                {
                    Assert.Equal("proj-order", first.ProjectId);
                    Assert.Equal("job-3", first.JobId);
                    Assert.Equal("Third created", first.Title);
                    Assert.Equal("10s", first.ElapsedTimeDisplay);
                    Assert.Equal(0, first.OpenQuestionCount);
                },
                second =>
                {
                    Assert.Equal("job-1", second.JobId);
                    Assert.Equal("First created", second.Title);
                    Assert.Equal("time not reported", second.ElapsedTimeDisplay);
                    Assert.Equal(0, second.OpenQuestionCount);
                },
                third =>
                {
                    Assert.Equal("job-2", third.JobId);
                    Assert.Equal("Second created", third.Title);
                    Assert.Equal("1m 30s", third.ElapsedTimeDisplay);
                    Assert.Equal(1, third.OpenQuestionCount);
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

    [Fact]
    public void AssemblyLine_ItalianCopiesReviewerLabelsAndPreservesInputRoute()
    {
        var route = new FactoryRouteView(FactoryRouteStatus.Ready, "high", true, true, 3, 2,
        [
            new("builder", "Recorded builder", FactoryLaneState.Chosen, "build-model", "openai"),
            new("reviewer-code", "Recorded code", FactoryLaneState.Chosen, "code-model", "anthropic"),
            new("reviewer-interface", "Recorded interface", FactoryLaneState.Unknown, "ui-model", "google"),
            new("reviewer-security", "Recorded security", FactoryLaneState.Skipped, "security-model", "openai")
        ]);
        var row = MakeRow("job", "reviewing", facts: MakeFacts("project", "job", "reviewing", route));
        var view = new PipelineProjectView("project", [row]);

        var translated = Assert.Single(FactoryViews.AssemblyLine(view, null, " it ").Jobs).Route;

        Assert.Equal(["Recorded builder", "Codice", "Interfaccia", "Sicurezza"],
            translated.Lanes.Select(lane => lane.Label));
        Assert.Equal(["Recorded builder", "Recorded code", "Recorded interface", "Recorded security"],
            route.Lanes.Select(lane => lane.Label));
        Assert.Equal(route, translated with { Lanes = route.Lanes });
        for (var index = 0; index < route.Lanes.Count; index++)
        {
            Assert.NotSame(route.Lanes[index], translated.Lanes[index]);
            Assert.Equal(route.Lanes[index], translated.Lanes[index] with { Label = route.Lanes[index].Label });
        }
        Assert.Equal(route, Assert.Single(FactoryViews.AssemblyLine(view, null, "en").Jobs).Route);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("[]")]
    [InlineData("true")]
    [InlineData("{}")]
    [InlineData("{\"decisionsInbox\":null}")]
    [InlineData("{\"decisionsInbox\":[]}")]
    [InlineData("{\"decisionsInbox\":{}}")]
    [InlineData("{\"decisionsInbox\":{\"open\":null}}")]
    [InlineData("{\"decisionsInbox\":{\"open\":{}}}")]
    [InlineData("{\"decisionsInbox\":{\"open\":\"unknown\"}}")]
    public void AssemblyLine_UnavailableInboxLeavesCountsUnknown(string? json)
    {
        var snapshot = json is null ? null : Snap(json);
        var before = snapshot?.ToJsonString();
        var view = new PipelineProjectView("project", [MakeRow("job", "building")]);

        var result = FactoryViews.AssemblyLine(view, snapshot, "en");

        Assert.False(result.QuestionsAvailable);
        Assert.Empty(result.Questions);
        Assert.Null(Assert.Single(result.Jobs).OpenQuestionCount);
        Assert.Equal(before, snapshot?.ToJsonString());
        Assert.Throws<NotSupportedException>(() => ((IList<FactoryQuestionView>)result.Questions).Clear());
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("[null,1,false,\"question\",{}]")]
    public void AssemblyLine_UsableInboxRemainsAvailableWithoutValidQuestions(string rows)
    {
        var snapshot = new JsonObject
        {
            ["decisionsInbox"] = new JsonObject
            {
                ["open"] = Snap(rows),
                ["answered"] = new JsonArray(new JsonObject
                {
                    ["id"] = "pipeline:job:q", ["projectId"] = "project", ["text"] = "Answered only"
                })
            }
        };
        var view = new PipelineProjectView("project", [MakeRow("job", "building"), MakeRow("other", "queued")]);

        var result = FactoryViews.AssemblyLine(view, snapshot, "en");

        Assert.True(result.QuestionsAvailable);
        Assert.Empty(result.Questions);
        Assert.All(result.Jobs, chip => Assert.Equal(0, chip.OpenQuestionCount));
        Assert.Equal(FactoryNodeId.Builds, result.Jobs[0].Node);
        Assert.Equal(FactoryNodeId.Requests, result.Jobs[1].Node);
        Assert.Throws<NotSupportedException>(() => ((IList<FactoryQuestionView>)result.Questions).Clear());
    }

    [Theory]
    [InlineData("projectId", "\"other\"", false)]
    [InlineData("projectId", "\"PROJECT\"", false)]
    [InlineData("projectId", "\" \"", false)]
    [InlineData("projectId", "4", false)]
    [InlineData("projectId", "\" project \"", true)]
    [InlineData("id", "\" \"", false)]
    [InlineData("id", "4", false)]
    [InlineData("id", "null", false)]
    [InlineData("id", "\"chat:job:q\"", false)]
    [InlineData("id", "\"Pipeline:job:q\"", false)]
    [InlineData("id", "\"pipeline:job\"", false)]
    [InlineData("id", "\"pipeline:job:q:extra\"", false)]
    [InlineData("id", "\"pipeline::q\"", false)]
    [InlineData("id", "\"pipeline:job:\"", false)]
    [InlineData("text", "\" \"", false)]
    [InlineData("text", "false", false)]
    [InlineData("text", "null", false)]
    [InlineData("answer", "\"answered\"", false)]
    [InlineData("answer", "\" \"", true)]
    [InlineData("answer", "false", true)]
    [InlineData("workId", "\"other\"", false)]
    [InlineData("workId", "\"JOB\"", false)]
    [InlineData("workId", "null", false)]
    [InlineData("workId", "42", false)]
    [InlineData("workId", "\" job \"", true)]
    [InlineData("workId", "\" \"", true)]
    [InlineData("isPipeline", "false", true)]
    public void AssemblyLine_QuestionRowsRequireMatchingProjectAndPipelineIdentity(
        string property, string value, bool keep)
    {
        var question = Snap("""{"id":"pipeline:job:q","projectId":"project","text":"Pick one"}""");
        question[property] = JsonNode.Parse(value);
        var snapshot = new JsonObject { ["decisionsInbox"] = new JsonObject { ["open"] = new JsonArray(question) } };
        var before = snapshot.ToJsonString();
        var view = new PipelineProjectView(" project ", [MakeRow("job", "building")]);

        var result = FactoryViews.AssemblyLine(view, snapshot, "en");

        Assert.True(result.QuestionsAvailable);
        Assert.Equal(keep ? 1 : 0, result.Questions.Count);
        Assert.Equal(keep ? 1 : 0, Assert.Single(result.Jobs).OpenQuestionCount);
        Assert.Equal(FactoryNodeId.Builds, result.Jobs[0].Node);
        Assert.Equal(before, snapshot.ToJsonString());
    }

    [Fact]
    public void AssemblyLine_QuestionsAreOrderedReadOnlyCopiesWithRecordedContent()
    {
        var snapshot = Snap("""
            {"decisionsInbox":{"open":[
              {"id":"pipeline:job:q2","projectId":"project","text":"Choose a route",
               "suggestion":"  Keep this; or that  ","breaks":true,"at":"2026-12-31T12:15:00+02:00",
               "options":[" First ",7,"FIRST","","Second",null],"choices":["Ignored"]},
              {"id":"pipeline:absent:q1","projectId":"project","text":"Keep English",
               "suggestion":"  ","breaks":"true","at":"bad","options":[false," "],
               "choices":[" Fallback ","fallback","Other"]},
              {"id":"pipeline:job:q3","projectId":"project","text":"Last question",
               "workTitle":"Recorded title","suggestion":"One; two or three","breaks":1}
            ]}}
            """);
        var view = new PipelineProjectView("project", [MakeRow("job", "building", title: "View title")]);
        var before = snapshot.ToJsonString();
        var language = Strings.CurrentLanguage;

        var result = FactoryViews.AssemblyLine(view, snapshot, "it");

        Assert.Equal(language, Strings.CurrentLanguage);
        Assert.Equal(before, snapshot.ToJsonString());
        Assert.Equal(["pipeline:job:q2", "pipeline:absent:q1", "pipeline:job:q3"],
            result.Questions.Select(question => question.DecisionId));
        Assert.Equal(2, Assert.Single(result.Jobs).OpenQuestionCount);
        Assert.Equal(FactoryNodeId.Builds, result.Jobs[0].Node);
        var first = result.Questions[0];
        Assert.Equal("View title", first.JobTitle);
        Assert.Equal("Choose a route", first.Text);
        Assert.Equal("  Keep this; or that  ", first.Suggestion);
        Assert.True(first.Breaks);
        Assert.Equal(new DateTimeOffset(2026, 12, 31, 12, 15, 0, TimeSpan.FromHours(2)), first.At);
        Assert.Equal(["First", "Second"], first.Choices);
        var absent = result.Questions[1];
        Assert.Equal("absent", absent.JobTitle);
        Assert.Equal("Keep English", absent.Text);
        Assert.Empty(absent.Suggestion);
        Assert.False(absent.Breaks);
        Assert.Null(absent.At);
        Assert.Equal(["Fallback", "Other"], absent.Choices);
        Assert.Equal("Recorded title", result.Questions[2].JobTitle);
        Assert.Empty(result.Questions[2].Choices);
        Assert.False(result.Questions[2].Breaks);
        Assert.Throws<NotSupportedException>(() => ((IList<FactoryQuestionView>)result.Questions).Clear());
        Assert.All(result.Questions, question =>
            Assert.Throws<NotSupportedException>(() => ((IList<string>)question.Choices).Clear()));

        snapshot["decisionsInbox"]!["open"]![0]!["text"] = "Changed";
        snapshot["decisionsInbox"]!["open"]![0]!["options"]![0] = "Changed";
        ((JsonArray)snapshot["decisionsInbox"]!["open"]!).Clear();
        Assert.Equal(3, result.Questions.Count);
        Assert.Equal("Choose a route", first.Text);
        Assert.Equal(["First", "Second"], first.Choices);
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

    static FactoryJobChip OneChip(
        string status,
        string language = "en",
        FactoryJobFacts? factsOverride = null,
        JsonNode? snapshot = null,
        Func<FactoryJobFacts, FactoryJobFacts>? tweak = null)
    {
        var facts = factsOverride ?? MakeFacts("proj-1", "j", status);
        if (tweak is not null) facts = tweak(facts);
        var row = MakeRow("j", "queued", facts: facts);
        return Assert.Single(
            FactoryViews.AssemblyLine(new PipelineProjectView("proj-1", [row]), snapshot, language).Jobs);
    }

    [Theory]
    [InlineData("ready-local", "en", "Checks passed on local branch Needs you: merge locally or push")]
    [InlineData("ready-local", "it", "Controlli superati sul branch locale Serve il tuo intervento: esegui il merge in locale o fai push")]
    public void ReadyLocal_WithoutReason_JoinsTwoKeys(string status, string lang, string words)
    {
        var chip = OneChip(" " + status.ToUpperInvariant() + " ", lang);
        Assert.Equal(FactoryNodeId.YouDecide, chip.Node);
        Assert.Equal(FactoryChipState.WaitingForYou, chip.State);
        Assert.Equal(words, chip.PlainWords);
        Assert.Null(chip.PullRequestNumber);
    }

    [Fact]
    public void ReadyLocal_WithReason_AppendsRawReason()
    {
        var chip = OneChip("ready-local", tweak: f => f with { AwaitingOwnerReason = "push blocked" });
        Assert.Equal("Checks passed on local branch Needs you: merge locally or push push blocked", chip.PlainWords);
        Assert.DoesNotContain("pull request", chip.PlainWords, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("en", "Opening pull request")]
    [InlineData("it", "Apertura della pull request")]
    public void OpeningPr_InProgress(string lang, string words)
    {
        var chip = OneChip("opening-pr", lang);
        Assert.Equal(FactoryNodeId.PullRequest, chip.Node);
        Assert.Equal(FactoryChipState.InProgress, chip.State);
        Assert.Equal(words, chip.PlainWords);
    }

    [Fact]
    public void OpeningPr_WithPushError_AppendsRawError()
    {
        var chip = OneChip("opening-pr", tweak: f => f with { PushError = "remote rejected" });
        Assert.Equal("Opening pull request remote rejected", chip.PlainWords);
        Assert.DoesNotContain("open ", chip.PlainWords + " ", StringComparison.Ordinal);
    }

    static JsonNode Snap(string json) => JsonNode.Parse(json)!;

    [Theory]
    [InlineData("low", "{\"mergeLowRisk\":true}", true)]
    [InlineData(" low ", "{\"pipeline.run.mergeLowRisk\":true}", true)]
    [InlineData("low", "{\"mergeLowRisk\":false}", false)]
    [InlineData("low", "{\"mergeLowRisk\":\"true\"}", false)]
    [InlineData("low", "{\"mergeLowRisk\":1}", false)]
    [InlineData("low", "{}", false)]
    [InlineData("low", null, false)]
    [InlineData("low", "[true]", false)]
    [InlineData("medium", "{\"mergeLowRisk\":true}", false)]
    [InlineData("high", "{\"mergeLowRisk\":true}", false)]
    [InlineData("LOW", "{\"mergeLowRisk\":true}", false)]
    [InlineData("", "{\"mergeLowRisk\":true}", false)]
    public void PullRequest_AutoMergeOnlyWhenRiskLowAndFlagExplicitTrue(string risk, string? snapshot, bool inProgress)
    {
        var chip = OneChip(
            "pull-request",
            snapshot: snapshot is null ? null : Snap(snapshot),
            tweak: f => f with { Risk = risk, PullRequestNumber = 12 });

        Assert.Equal(FactoryNodeId.PullRequest, chip.Node);
        Assert.Equal(12, chip.PullRequestNumber);
        if (inProgress)
        {
            Assert.Equal(FactoryChipState.InProgress, chip.State);
            Assert.Equal("Pull request #12 open", chip.PlainWords);
        }
        else
        {
            Assert.Equal(FactoryChipState.WaitingForYou, chip.State);
            Assert.Equal("Pull request #12 open Needs you: merge pull request", chip.PlainWords);
        }
    }

    [Fact]
    public void PullRequest_MissingRisk_Waits_RowDecisionFlagIgnored()
    {
        var row = MakeRow("j", "queued", needsYourDecision: false,
            facts: MakeFacts("proj-1", "j", "pull-request"));
        var chip = Assert.Single(FactoryViews.AssemblyLine(
            new PipelineProjectView("proj-1", [row]), Snap("{\"mergeLowRisk\":true}"), "en").Jobs);
        Assert.Equal(FactoryChipState.WaitingForYou, chip.State);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-3)]
    public void PullRequest_NoPositiveNumber_UsesGenericWords(int? number)
    {
        var chip = OneChip("pull-request", tweak: f => f with { PullRequestNumber = number });
        Assert.Equal("Pull request open Needs you: merge pull request", chip.PlainWords);
    }

    [Fact]
    public void PullRequest_Italian_NumberedAndAutoMerge()
    {
        var waiting = OneChip("pull-request", "it", tweak: f => f with { PullRequestNumber = 7 });
        Assert.Equal(
            "Pull request #7 aperta Serve il tuo intervento: esegui il merge della pull request",
            waiting.PlainWords);

        var auto = OneChip("pull-request", "it", snapshot: Snap("{\"mergeLowRisk\":true}"),
            tweak: f => f with { PullRequestNumber = 7, Risk = "low" });
        Assert.Equal(FactoryChipState.InProgress, auto.State);
        Assert.Equal("Pull request #7 aperta", auto.PlainWords);
    }

    [Fact]
    public void PullRequest_SnapshotNotMutated()
    {
        var snap = Snap("{\"mergeLowRisk\":true}");
        var before = snap.ToJsonString();
        OneChip("pull-request", snapshot: snap, tweak: f => f with { Risk = "low" });
        Assert.Equal(before, snap.ToJsonString());
    }

    [Theory]
    [InlineData("merging", "en", FactoryChipState.InProgress, "Merging pull request into main")]
    [InlineData("merging", "it", FactoryChipState.InProgress, "Merge della pull request in main")]
    [InlineData("merged", "en", FactoryChipState.Done, "Merged into main")]
    [InlineData("merged", "it", FactoryChipState.Done, "Integrata in main")]
    public void MergingAndMerged(string status, string lang, FactoryChipState state, string words)
    {
        var chip = OneChip(status, lang);
        Assert.Equal(FactoryNodeId.PullRequest, chip.Node);
        Assert.Equal(state, chip.State);
        Assert.Equal(words, chip.PlainWords);
    }

    [Fact]
    public void OnlyMerged_IsDone()
    {
        string[] statuses =
        [
            "queued", "intake", "waiting", "questions", "specifying", "awaiting-approval", "approved",
            "routing", "building", "gating", "reviewing", "syncing", "ready-local", "opening-pr",
            "pull-request", "merging", "awaiting-owner", "dropped", "stopped", "rejected", "withdrawn",
            "unknown", "", "  ", "completed", "done", "weird"
        ];
        foreach (var st in statuses)
        {
            Assert.NotEqual(FactoryChipState.Done, OneChip(st).State);
        }

        Assert.Equal(FactoryChipState.Done, OneChip(" MERGED ").State);
    }

    [Theory]
    [InlineData("", "blank")]
    [InlineData("  ", "blank")]
    [InlineData("question", "question")]
    [InlineData("question about quota and merge", "question")]
    [InlineData("approval needed", "spec")]
    [InlineData("spec ready", "spec")]
    [InlineData("builder-quota", "builder")]
    [InlineData("merge failed (conflict)", "generic")]
    [InlineData("quota exhausted", "generic")]
    [InlineData("cap", "generic")]
    [InlineData("  Cap  ", "generic")]
    [InlineData("model-busy", "generic")]
    [InlineData("quota", "generic")]
    [InlineData("unread-quota", "generic")]
    [InlineData("  Quota  ", "generic")]
    [InlineData("wrong-head", "generic")]
    [InlineData("not-mergeable", "generic")]
    [InlineData("cleanup-failed", "generic")]
    [InlineData("routing-missing", "generic")]
    [InlineData("routing-unreadable", "generic")]
    [InlineData("reviewer-lane-missing", "generic")]
    [InlineData("reviewer-model-missing", "generic")]
    [InlineData("invalid-cap", "generic")]
    [InlineData("worktree-collision", "generic")]
    [InlineData("branch-collision", "generic")]
    [InlineData("builder-quota now", "generic")]
    [InlineData("worktree problem", "generic")]
    [InlineData("Failed to open PR: denied", "generic")]
    [InlineData("missing", "generic")]
    [InlineData("unknown", "generic")]
    [InlineData("only-scheduled", "generic")]
    public void AwaitingOwner_UsesExpectedNodeAndWords(string reason, string kind)
    {
        var trimmedReason = reason.Trim();
        foreach (var lang in new[] { "en", "it" })
        {
            var chip = OneChip("awaiting-owner", lang, tweak: f => f with { AwaitingOwnerReason = reason });
            Assert.Equal(FactoryChipState.WaitingForYou, chip.State);

            var (node, words) = kind switch
            {
                "blank" => (FactoryNodeId.YouDecide, Strings.T("Needs you", lang)),
                "question" => (FactoryNodeId.Questions, Strings.T("Needs you: answer author questions", lang)),
                "spec" => (FactoryNodeId.Specification, Strings.T("Needs you: approve spec and tests", lang)),
                "builder" => (FactoryNodeId.Builds, Strings.T("Needs you: builder quota exhausted", lang)),
                "generic" => (FactoryNodeId.YouDecide, FormatOwnerWords(lang, "Needs you: {0}", trimmedReason)),
                _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown test case kind")
            };
            Assert.Equal(node, chip.Node);
            Assert.Equal(words, chip.PlainWords);

            if (kind is "blank" or "generic")
            {
                AssertNoNamedOwnerWords(chip.PlainWords, lang, trimmedReason);
            }
        }
    }

    [Fact]
    public void AwaitingOwner_NamedReasons_MatchCatalogInEnglishAndItalian()
    {
        foreach (var lang in new[] { "en", "it" })
        {
            var unknown = Strings.T("Unknown", lang);
            (string Reason, string? Lane, string? MergeError, FactoryNodeId Node,
                string Key, bool IsDetail, string? Argument)[] cases =
            [
                ("invalid risk", null, null, FactoryNodeId.YouDecide,
                    "Invalid risk or part flags", IsDetail: true, null),
                ("  INVALID RISK  ", null, null, FactoryNodeId.YouDecide,
                    "Invalid risk or part flags", IsDetail: true, null),
                ("no-row", "  reviewer-code  ", null, FactoryNodeId.YouDecide,
                    "No routing row for {0}", IsDetail: true, "reviewer-code"),
                ("no-row", "", null, FactoryNodeId.YouDecide,
                    "No routing row for {0}", IsDetail: true, unknown),
                ("no-row", "   ", null, FactoryNodeId.YouDecide,
                    "No routing row for {0}", IsDetail: true, unknown),
                ("no eligible model", "builder", null, FactoryNodeId.YouDecide,
                    "No eligible model for {0}", IsDetail: true, "builder"),
                ("No Eligible Model", null, null, FactoryNodeId.YouDecide,
                    "No eligible model for {0}", IsDetail: true, unknown),
                ("branch-name", null, null, FactoryNodeId.YouDecide,
                    "Invalid job branch name", IsDetail: true, null),
                ("builder-quota", null, null, FactoryNodeId.Builds,
                    "Needs you: builder quota exhausted", IsDetail: false, null),
                ("reviewer-quota", null, null, FactoryNodeId.Reviews,
                    "Needs you: reviewer quota exhausted", IsDetail: false, null),
                ("  Reviewer-Quota ", null, null, FactoryNodeId.Reviews,
                    "Needs you: reviewer quota exhausted", IsDetail: false, null),
                ("gate-not-ported", null, null, FactoryNodeId.YouDecide,
                    "Acceptance gate unavailable", IsDetail: true, null),
                ("gate-returns", null, null, FactoryNodeId.Tests,
                    "Needs you: acceptance gate failed repeatedly", IsDetail: false, null),
                ("review-rounds", null, null, FactoryNodeId.Reviews,
                    "Needs you: review rounds limit reached", IsDetail: false, null),
                ("merge conflict", null, null, FactoryNodeId.YouDecide,
                    "Conflict with main", IsDetail: true, null),
                ("post-sync gate failed", null, null, FactoryNodeId.YouDecide,
                    "Checks failed after syncing with main", IsDetail: true, null),
                ("no linked github repository", null, null, FactoryNodeId.YouDecide,
                    "Needs you: merge locally or push", IsDetail: false, null),
                ("  No Linked GitHub Repository ", null, null, FactoryNodeId.YouDecide,
                    "Needs you: merge locally or push", IsDetail: false, null),
                ("unexpected-pr", null, null, FactoryNodeId.YouDecide,
                    "An unexpected pull request already exists", IsDetail: true, null),
                ("failed to open pr", null, null, FactoryNodeId.YouDecide,
                    "Could not open pull request", IsDetail: true, null),
                ("  Failed To Open PR ", null, null, FactoryNodeId.YouDecide,
                    "Could not open pull request", IsDetail: true, null),
                ("merge-failed", null, "  boom  ", FactoryNodeId.PullRequest,
                    "Needs you: merge failed ({0})", IsDetail: false, "boom"),
                ("merge-failed", null, "   ", FactoryNodeId.PullRequest,
                    "Needs you: merge failed ({0})", IsDetail: false, "merge-failed"),
                ("  Merge-Failed ", null, "", FactoryNodeId.PullRequest,
                    "Needs you: merge failed ({0})", IsDetail: false, "Merge-Failed"),
                ("dirty-worktree", null, null, FactoryNodeId.YouDecide,
                    "Work folder has unsaved changes", IsDetail: true, null)
            ];

            foreach (var (reason, lane, mergeError, node, key, isDetail, argument) in cases)
            {
                var chip = OneChip("awaiting-owner", lang, tweak: f => f with
                {
                    AwaitingOwnerReason = reason,
                    AwaitingOwnerLane = lane!,
                    MergeError = mergeError
                });
                var translated = argument is null ? Strings.T(key, lang) : FormatOwnerWords(lang, key, argument);
                var words = isDetail ? FormatOwnerWords(lang, "Needs you: {0}", translated) : translated;

                Assert.Equal(node, chip.Node);
                Assert.Equal(FactoryChipState.WaitingForYou, chip.State);
                Assert.Equal(words, chip.PlainWords);

                if (key == "Needs you: merge locally or push")
                {
                    Assert.DoesNotContain(reason.Trim(), chip.PlainWords, StringComparison.OrdinalIgnoreCase);
                }

                if (reason == "dirty-worktree")
                {
                    Assert.DoesNotContain(Strings.T("Merged into main", lang), chip.PlainWords,
                        StringComparison.OrdinalIgnoreCase);
                }
            }
        }
    }

    [Fact]
    public void AwaitingOwner_MissingFacts_IsNeedsYou()
    {
        var row = MakeRow("j", "awaiting-owner");
        Assert.Null(row.FactoryFacts);
        var view = new PipelineProjectView("proj-1", [row]);

        foreach (var lang in new[] { "en", "it" })
        {
            var chip = Assert.Single(FactoryViews.AssemblyLine(view, null, lang).Jobs);

            Assert.Equal(FactoryNodeId.YouDecide, chip.Node);
            Assert.Equal(FactoryChipState.WaitingForYou, chip.State);
            Assert.Equal(Strings.T("Needs you", lang), chip.PlainWords);
        }
    }

    private static string FormatOwnerWords(string lang, string key, string argument) =>
        string.Format(CultureInfo.GetCultureInfo(lang == "it" ? "it-IT" : "en-US"), Strings.T(key, lang), argument);

    private static void AssertNoNamedOwnerWords(string words, string lang, string reason)
    {
        string[] forbiddenKeys =
        [
            "Needs you: builder quota exhausted",
            "Needs you: reviewer quota exhausted",
            "Needs you: merge pull request",
            "Needs you: answer author questions",
            "Needs you: approve spec and tests"
        ];
        foreach (var key in forbiddenKeys)
        {
            Assert.DoesNotContain(Strings.T(key, lang), words, StringComparison.OrdinalIgnoreCase);
        }

        Assert.DoesNotContain(FormatOwnerWords(lang, "Needs you: merge failed ({0})", reason),
            words, StringComparison.OrdinalIgnoreCase);

        var forbiddenDetail = reason switch
        {
            "not-mergeable" => Strings.T("Conflict with main", lang),
            "branch-collision" => Strings.T("Invalid job branch name", lang),
            "worktree-collision" => Strings.T("Work folder has unsaved changes", lang),
            "routing-missing" => FormatOwnerWords(lang, "No routing row for {0}", Strings.T("Unknown", lang)),
            _ when reason.Contains("open pr", StringComparison.OrdinalIgnoreCase) &&
                !reason.Equals("failed to open pr", StringComparison.OrdinalIgnoreCase) =>
                Strings.T("Could not open pull request", lang),
            _ => null
        };
        if (forbiddenDetail is not null)
        {
            Assert.DoesNotContain(FormatOwnerWords(lang, "Needs you: {0}", forbiddenDetail),
                words, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void PullRequest_WithoutFacts_WaitsEvenWhenMergeLowRiskTrue()
    {
        var row = MakeRow("j", "pull-request", needsYourDecision: false);
        var chip = Assert.Single(FactoryViews.AssemblyLine(
            new PipelineProjectView("proj-1", [row]),
            Snap("{\"mergeLowRisk\":true}"),
            "en").Jobs);

        Assert.Null(row.FactoryFacts);
        Assert.Equal(FactoryNodeId.PullRequest, chip.Node);
        Assert.Equal(FactoryChipState.WaitingForYou, chip.State);
        Assert.Equal("Pull request open Needs you: merge pull request", chip.PlainWords);
        Assert.Null(chip.PullRequestNumber);
    }

    [Theory]
    [InlineData("dropped", "en", "Job dropped")]
    [InlineData("dropped", "it", "Attività scartata")]
    [InlineData("stopped", "en", "Job stopped")]
    [InlineData("stopped", "it", "Attività interrotta")]
    [InlineData("withdrawn", "en", "Request withdrawn")]
    [InlineData("withdrawn", "it", "Richiesta ritirata")]
    [InlineData("rejected", "en", "Request rejected")]
    [InlineData("rejected", "it", "Richiesta rifiutata")]
    public void InactiveStatuses_StayInResultOnRequests(string status, string lang, string words)
    {
        var chip = OneChip(" " + status + " ", lang);
        Assert.Equal(FactoryNodeId.Requests, chip.Node);
        Assert.Equal(FactoryChipState.Inactive, chip.State);
        Assert.Equal(words, chip.PlainWords);
    }

    [Fact]
    public void Rejected_AppendsReasonWhenPresent()
    {
        var chip = OneChip("rejected", tweak: f => f with { RejectionReason = "out of scope" });
        Assert.Equal("Request rejected out of scope", chip.PlainWords);
    }

    [Theory]
    [InlineData("unknown", "en", "Unknown")]
    [InlineData(" UNKNOWN ", "it", "Sconosciuto")]
    [InlineData("", "en", "Unknown")]
    [InlineData("   ", "it", "Sconosciuto")]
    [InlineData("completed", "en", "Unknown completed")]
    [InlineData(" Completed ", "it", "Sconosciuto Completed")]
    [InlineData("whatever", "en", "Unknown whatever")]
    public void UnknownAndLegacy_AreInactive(string status, string lang, string words)
    {
        var chip = OneChip(status, lang);
        Assert.Equal(FactoryNodeId.Requests, chip.Node);
        Assert.Equal(FactoryChipState.Inactive, chip.State);
        Assert.Equal(words, chip.PlainWords);
    }

    [Fact]
    public void InactiveJobs_KeepOrderAmongOthers()
    {
        var rows = new[] { "dropped", "merged", "mystery" }
            .Select((st, i) => MakeRow($"j{i}", st)).ToArray();
        var result = FactoryViews.AssemblyLine(new PipelineProjectView("p", rows), null, "en");
        Assert.Equal(["j0", "j1", "j2"], result.Jobs.Select(j => j.JobId));
    }
}
