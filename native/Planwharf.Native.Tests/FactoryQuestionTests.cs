using System.Text.Json.Nodes;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public sealed class FactoryQuestionTests
{
    static PipelineJobRow MakeRow(
        string jobId,
        string stage = "building",
        string? title = null,
        FactoryJobFacts? facts = null) =>
        new(
            JobId: jobId,
            Title: title ?? $"Title for {jobId}",
            Stage: stage,
            StageDisplay: stage,
            ElapsedTimeDisplay: "1m",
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
        FactoryRouteView? route = null) =>
        new(
            ProjectId: projectId,
            JobId: jobId,
            Status: status,
            AwaitingOwnerReason: "",
            AwaitingOwnerLane: "",
            Risk: "",
            ReportedTimeMs: null,
            Route: route!,
            PullRequestNumber: null,
            TaskIndex: null,
            TaskCount: null,
            CurrentRound: null,
            ReviewReturns: null,
            GateReturns: null);

    static JsonNode Snap(string json) => JsonNode.Parse(json)!;

    static JsonObject OpenInbox(params JsonNode[] rows) =>
        new()
        {
            ["decisionsInbox"] = new JsonObject
            {
                ["open"] = new JsonArray(rows)
            }
        };

    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("{\"decisionsInbox\":null}")]
    [InlineData("{\"decisionsInbox\":[]}")]
    [InlineData("{\"decisionsInbox\":\"inbox\"}")]
    [InlineData("{\"decisionsInbox\":{}}")]
    [InlineData("{\"decisionsInbox\":{\"open\":null}}")]
    [InlineData("{\"decisionsInbox\":{\"open\":{}}}")]
    public void UnavailableInbox_ReturnsFalseNoQuestionsNullCountsAndLeavesSnapshotUnchanged(string? json)
    {
        var snapshot = json is null ? null : Snap(json);
        var before = snapshot?.ToJsonString();
        var view = new PipelineProjectView("proj-1", [MakeRow("job-1"), MakeRow("job-2")]);

        var result = FactoryViews.AssemblyLine(view, snapshot, "en");

        Assert.False(result.QuestionsAvailable);
        Assert.Empty(result.Questions);
        Assert.All(result.Jobs, chip => Assert.Null(chip.OpenQuestionCount));
        Assert.Equal(before, snapshot?.ToJsonString());
        Assert.Throws<NotSupportedException>(() => ((IList<FactoryQuestionView>)result.Questions).Clear());
    }

    [Fact]
    public void EmptyOpenArray_IsAvailableWithNoQuestionsAndZeroCountOnEveryChip()
    {
        var snapshot = OpenInbox();
        var before = snapshot.ToJsonString();
        var view = new PipelineProjectView("proj-1", [MakeRow("job-1"), MakeRow("job-2")]);

        var result = FactoryViews.AssemblyLine(view, snapshot, "en");

        Assert.True(result.QuestionsAvailable);
        Assert.Empty(result.Questions);
        Assert.All(result.Jobs, chip => Assert.Equal(0, chip.OpenQuestionCount));
        Assert.Equal(before, snapshot.ToJsonString());
    }

    [Fact]
    public void SingleValidRow_IsKeptWithMatchingChipCountOneAndOthersZero()
    {
        var snapshot = OpenInbox(Snap("""
            { "id": "pipeline:job-2:q1", "projectId": "proj-1", "text": "Which database?" }
            """));
        var view = new PipelineProjectView(
            "proj-1",
            [MakeRow("job-1", title: "First"), MakeRow("job-2", title: "Second"), MakeRow("job-3", title: "Third")]);

        var result = FactoryViews.AssemblyLine(view, snapshot, "en");

        Assert.True(result.QuestionsAvailable);
        var question = Assert.Single(result.Questions);
        Assert.Equal("proj-1", question.ProjectId);
        Assert.Equal("job-2", question.JobId);
        Assert.Equal("pipeline:job-2:q1", question.DecisionId);
        Assert.Equal("Second", question.JobTitle);
        Assert.Equal("Which database?", question.Text);
        Assert.Equal("", question.Suggestion);
        Assert.False(question.Breaks);
        Assert.Null(question.At);
        Assert.Empty(question.Choices);
        Assert.Equal([0, 1, 0], result.Jobs.Select(chip => chip.OpenQuestionCount));
    }

    [Theory]
    [InlineData("projectId", "\"other-project\"")]
    [InlineData("projectId", "\"\"")]
    [InlineData("projectId", "\"   \"")]
    [InlineData("projectId", "123")]
    [InlineData("answer", "\"chosen\"")]
    [InlineData("id", "\"\"")]
    [InlineData("id", "\"   \"")]
    [InlineData("id", "42")]
    [InlineData("id", "null")]
    [InlineData("id", "true")]
    [InlineData("text", "\"\"")]
    [InlineData("text", "\"   \"")]
    [InlineData("text", "99")]
    [InlineData("text", "null")]
    [InlineData("text", "false")]
    [InlineData("id", "\"chat:job-1:q1\"")]
    [InlineData("id", "\"Pipeline:job-1:q1\"")]
    [InlineData("id", "\"pipeline\"")]
    [InlineData("id", "\"pipeline:job-1\"")]
    [InlineData("id", "\"pipeline:job-1:q1:extra\"")]
    [InlineData("id", "\"pipeline::q1\"")]
    [InlineData("id", "\"pipeline:job-1:\"")]
    [InlineData("id", "\":job-1:q1\"")]
    [InlineData("id", "\"pipeline: :q1\"")]
    [InlineData("id", "\"pipeline:job-1: \"")]
    [InlineData("workId", "\"job-2\"")]
    [InlineData("workId", "\"JOB-1\"")]
    [InlineData("workId", "null")]
    [InlineData("workId", "42")]
    public void InvalidRows_AreSkipped(string property, string jsonValue)
    {
        var row = Snap("""{ "id": "pipeline:job-1:q1", "projectId": "proj-1", "text": "Pick one" }""");
        row[property] = JsonNode.Parse(jsonValue);
        var snapshot = OpenInbox(row);
        var before = snapshot.ToJsonString();
        var view = new PipelineProjectView("proj-1", [MakeRow("job-1")]);

        var result = FactoryViews.AssemblyLine(view, snapshot, "en");

        Assert.True(result.QuestionsAvailable);
        Assert.Empty(result.Questions);
        Assert.Equal(0, Assert.Single(result.Jobs).OpenQuestionCount);
        Assert.Equal(before, snapshot.ToJsonString());
    }

    [Theory]
    [InlineData("{\"id\":\"pipeline:job-1:q1\",\"projectId\":\"proj-1\",\"text\":\"Q\",\"answer\":\"   \"}")]
    [InlineData("{\"id\":\"pipeline:job-1:q1\",\"projectId\":\"proj-1\",\"text\":\"Q\"}")]
    [InlineData("{\"id\":\"pipeline:job-1:q1\",\"projectId\":\"proj-1\",\"text\":\"Q\",\"workId\":\"job-1\"}")]
    [InlineData("{\"id\":\"pipeline:job-1:q1\",\"projectId\":\"proj-1\",\"text\":\"Q\",\"workId\":\" job-1 \"}")]
    [InlineData("{\"id\":\"pipeline:job-1:q1\",\"projectId\":\"proj-1\",\"text\":\"Q\",\"workId\":\"   \"}")]
    [InlineData("{\"id\":\"pipeline:job-1:q1\",\"projectId\":\"proj-1\",\"text\":\"Q\",\"isPipeline\":false}")]
    public void ValidVariations_AreKept(string rowJson)
    {
        var snapshot = OpenInbox(Snap(rowJson));
        var before = snapshot.ToJsonString();
        var view = new PipelineProjectView("proj-1", [MakeRow("job-1")]);

        var result = FactoryViews.AssemblyLine(view, snapshot, "en");

        Assert.True(result.QuestionsAvailable);
        var question = Assert.Single(result.Questions);
        Assert.Equal("job-1", question.JobId);
        Assert.Equal(1, Assert.Single(result.Jobs).OpenQuestionCount);
        Assert.Equal(before, snapshot.ToJsonString());
    }

    [Fact]
    public void Choices_PreferOptionsTrimDropBlanksDedupeKeepFirst_FallbackToChoices_NeverSplitSuggestion()
    {
        var snapshot = OpenInbox(
            Snap("""
                {
                  "id": "pipeline:job-1:q1", "projectId": "proj-1", "text": "Options win",
                  "options": [" Alpha ", "alpha", "", "   ", 7, null, "Beta", "beta "],
                  "choices": ["Ignored"]
                }
                """),
            Snap("""
                {
                  "id": "pipeline:job-1:q2", "projectId": "proj-1", "text": "Fallback to choices",
                  "options": ["", "   ", null, false],
                  "choices": [" First ", "first", " ", "Second"]
                }
                """),
            Snap("""
                {
                  "id": "pipeline:job-1:q3", "projectId": "proj-1", "text": "Never split suggestion",
                  "suggestion": "Option A; Option B, or Option C"
                }
                """),
            Snap("""
                {
                  "id": "pipeline:job-1:q4", "projectId": "proj-1", "text": "Non-array ignored",
                  "options": "A, B",
                  "choices": { "a": "B" }
                }
                """));
        var view = new PipelineProjectView("proj-1", [MakeRow("job-1")]);

        var result = FactoryViews.AssemblyLine(view, snapshot, "en");

        Assert.Equal(4, result.Questions.Count);
        Assert.Equal(["Alpha", "Beta"], result.Questions[0].Choices);
        Assert.Equal(["First", "Second"], result.Questions[1].Choices);
        Assert.Empty(result.Questions[2].Choices);
        Assert.Equal("Option A; Option B, or Option C", result.Questions[2].Suggestion);
        Assert.Empty(result.Questions[3].Choices);
    }

    [Theory]
    [InlineData("null", "")]
    [InlineData("\"\"", "")]
    [InlineData("\"   \\t  \"", "")]
    [InlineData("123", "")]
    [InlineData("\"  keep  spaces  \"", "  keep  spaces  ")]
    [InlineData("\"inner  gap\"", "inner  gap")]
    public void Suggestion_NormalizesWhitespaceOnlyToEmptyAndPreservesInnerTextSpaces(
        string suggestionJson,
        string expected)
    {
        var row = Snap("""{ "id": "pipeline:job-1:q1", "projectId": "proj-1", "text": "Q" }""");
        row["suggestion"] = JsonNode.Parse(suggestionJson);
        var view = new PipelineProjectView("proj-1", [MakeRow("job-1")]);

        var question = Assert.Single(FactoryViews.AssemblyLine(view, OpenInbox(row), "en").Questions);

        Assert.Equal(expected, question.Suggestion);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    [InlineData("\"true\"", false)]
    [InlineData("1", false)]
    [InlineData("null", false)]
    public void Breaks_IsTrueOnlyForJsonTrue(string breaksJson, bool expected)
    {
        var row = Snap("""{ "id": "pipeline:job-1:q1", "projectId": "proj-1", "text": "Q" }""");
        row["breaks"] = JsonNode.Parse(breaksJson);
        var view = new PipelineProjectView("proj-1", [MakeRow("job-1")]);

        var question = Assert.Single(FactoryViews.AssemblyLine(view, OpenInbox(row), "en").Questions);

        Assert.Equal(expected, question.Breaks);
    }

    [Fact]
    public void At_ParsesValidDateTimeOffsetAndReturnsNullForBadValues()
    {
        var snapshot = OpenInbox(
            Snap("""{ "id": "pipeline:job-1:q1", "projectId": "proj-1", "text": "Valid", "at": "2026-12-31T10:20:30+02:00" }"""),
            Snap("""{ "id": "pipeline:job-1:q2", "projectId": "proj-1", "text": "Bad", "at": "not-a-timestamp" }"""),
            Snap("""{ "id": "pipeline:job-1:q3", "projectId": "proj-1", "text": "Number", "at": 1700000000 }"""),
            Snap("""{ "id": "pipeline:job-1:q4", "projectId": "proj-1", "text": "Missing" }"""));
        var view = new PipelineProjectView("proj-1", [MakeRow("job-1")]);

        var result = FactoryViews.AssemblyLine(view, snapshot, "en");

        Assert.Equal(new DateTimeOffset(2026, 12, 31, 10, 20, 30, TimeSpan.FromHours(2)), result.Questions[0].At);
        Assert.Null(result.Questions[1].At);
        Assert.Null(result.Questions[2].At);
        Assert.Null(result.Questions[3].At);
    }

    [Fact]
    public void PreservesArrayOrder_DoesNotResort()
    {
        var snapshot = OpenInbox(
            Snap("""{ "id": "pipeline:job-9:q9", "projectId": "proj-1", "text": "First row", "at": "2026-12-31T20:00:00Z" }"""),
            Snap("""{ "id": "pipeline:job-1:q1", "projectId": "proj-1", "text": "Second row", "at": "2026-01-01T00:00:00Z" }"""),
            Snap("""{ "id": "pipeline:job-2:q2", "projectId": "proj-1", "text": "Third row" }"""),
            Snap("""{ "id": "pipeline:job-9:q2", "projectId": "proj-1", "text": "Fourth row", "at": "2026-06-15T12:00:00Z" }"""));
        var view = new PipelineProjectView("proj-1", [MakeRow("job-1"), MakeRow("job-2"), MakeRow("job-9")]);

        var result = FactoryViews.AssemblyLine(view, snapshot, "en");

        Assert.Equal(
            ["pipeline:job-9:q9", "pipeline:job-1:q1", "pipeline:job-2:q2", "pipeline:job-9:q2"],
            result.Questions.Select(question => question.DecisionId));
    }

    [Fact]
    public void AbsentJob_IsKeptUsingJobIdOrWorkTitle()
    {
        var snapshot = OpenInbox(
            Snap("""{ "id": "pipeline:absent-1:q1", "projectId": "proj-1", "text": "No title" }"""),
            Snap("""{ "id": "pipeline:absent-2:q1", "projectId": "proj-1", "text": "Blank title", "workTitle": "   " }"""),
            Snap("""{ "id": "pipeline:absent-3:q1", "projectId": "proj-1", "text": "With title", "workTitle": "Recorded absent title" }"""),
            Snap("""{ "id": "pipeline:job-1:q1", "projectId": "proj-1", "text": "Present no workTitle" }"""),
            Snap("""{ "id": "pipeline:job-1:q2", "projectId": "proj-1", "text": "Present with workTitle", "workTitle": "Override title" }"""));
        var view = new PipelineProjectView("proj-1", [MakeRow("job-1", title: "View job title")]);

        var result = FactoryViews.AssemblyLine(view, snapshot, "en");

        Assert.Equal(
            ["absent-1", "absent-2", "Recorded absent title", "View job title", "Override title"],
            result.Questions.Select(question => question.JobTitle));
        Assert.Equal(2, Assert.Single(result.Jobs).OpenQuestionCount);
    }

    [Fact]
    public void Italian_KeepsQuestionTextSuggestionAndChoicesUntranslatedAndLeavesCurrentLanguageUnchanged()
    {
        var previousLanguage = Strings.CurrentLanguage;
        try
        {
            Strings.CurrentLanguage = "en";
            var snapshot = OpenInbox(Snap("""
                {
                  "id": "pipeline:job-1:q1",
                  "projectId": "proj-1",
                  "text": "Approve",
                  "suggestion": "  Code  ",
                  "options": ["Security", "Interface"]
                }
                """));
            var view = new PipelineProjectView("proj-1", [MakeRow("job-1")]);

            var itResult = FactoryViews.AssemblyLine(view, snapshot, "it");
            Assert.Equal("en", Strings.CurrentLanguage);
            var question = Assert.Single(itResult.Questions);
            Assert.Equal("Approve", question.Text);
            Assert.Equal("  Code  ", question.Suggestion);
            Assert.Equal(["Security", "Interface"], question.Choices);

            Strings.CurrentLanguage = "it";
            var enResult = FactoryViews.AssemblyLine(view, snapshot, "en");
            Assert.Equal("it", Strings.CurrentLanguage);
            Assert.Equal("Approve", Assert.Single(enResult.Questions).Text);
        }
        finally
        {
            Strings.CurrentLanguage = previousLanguage;
        }
    }

    [Fact]
    public void ReturnedListsThrowWhenClearedAndIgnoreLaterSnapshotMutations()
    {
        var snapshot = OpenInbox(Snap("""
            {
              "id": "pipeline:job-1:q1",
              "projectId": "proj-1",
              "text": "Original text",
              "suggestion": "Original suggestion",
              "options": ["One", "Two"]
            }
            """));
        var view = new PipelineProjectView("proj-1", [MakeRow("job-1")]);

        var result = FactoryViews.AssemblyLine(view, snapshot, "en");
        var question = Assert.Single(result.Questions);

        Assert.Throws<NotSupportedException>(() => ((IList<FactoryQuestionView>)result.Questions).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<string>)question.Choices).Clear());

        var open = (JsonArray)snapshot["decisionsInbox"]!["open"]!;
        open[0]!["text"] = "Mutated text";
        open[0]!["suggestion"] = "Mutated suggestion";
        open[0]!["options"]![0] = "Mutated";
        open.Clear();

        Assert.Single(result.Questions);
        Assert.Equal("Original text", question.Text);
        Assert.Equal("Original suggestion", question.Suggestion);
        Assert.Equal(["One", "Two"], question.Choices);
    }

    [Fact]
    public void Route_EnglishUnchanged_ItalianRewritesOnlyKnownReviewersAndPreservesOriginal()
    {
        var originalLanes = new[]
        {
            new FactoryLaneView("builder", "My Builder", FactoryLaneState.Chosen, "m-build", "openai"),
            new FactoryLaneView("reviewer-code", "My Code", FactoryLaneState.Chosen, "m-code", "anthropic"),
            new FactoryLaneView("reviewer-interface", "My UI", FactoryLaneState.Unknown, "m-ui", "google"),
            new FactoryLaneView("reviewer-security", "My Sec", FactoryLaneState.Skipped, "m-sec", "openai"),
            new FactoryLaneView("reviewer-custom", "My Custom", FactoryLaneState.Chosen, "m-custom", "local")
        };
        var originalRoute = new FactoryRouteView(
            Status: FactoryRouteStatus.Ready,
            Risk: "high",
            TouchesInterface: true,
            TouchesSecurity: true,
            MaxReviewRounds: 4,
            MaxGateReturns: 2,
            Lanes: originalLanes);
        var view = new PipelineProjectView(
            "proj-1",
            [MakeRow("job-1", facts: MakeFacts("proj-1", "job-1", "reviewing", originalRoute))]);

        var enRoute = Assert.Single(FactoryViews.AssemblyLine(view, null, "en").Jobs).Route;
        Assert.Equal(originalRoute, enRoute);
        Assert.Equal(["My Builder", "My Code", "My UI", "My Sec", "My Custom"], enRoute.Lanes.Select(l => l.Label));

        var itRoute = Assert.Single(FactoryViews.AssemblyLine(view, null, "it").Jobs).Route;
        Assert.Equal(originalRoute with { Lanes = originalRoute.Lanes }, itRoute with { Lanes = originalRoute.Lanes });
        Assert.Equal(["My Builder", "Codice", "Interfaccia", "Sicurezza", "My Custom"], itRoute.Lanes.Select(l => l.Label));
        for (var i = 0; i < originalLanes.Length; i++)
        {
            Assert.NotSame(originalLanes[i], itRoute.Lanes[i]);
            Assert.Equal(originalLanes[i].LaneId, itRoute.Lanes[i].LaneId);
            Assert.Equal(originalLanes[i].State, itRoute.Lanes[i].State);
            Assert.Equal(originalLanes[i].ModelId, itRoute.Lanes[i].ModelId);
            Assert.Equal(originalLanes[i].ProviderId, itRoute.Lanes[i].ProviderId);
        }

        Assert.Equal(["My Builder", "My Code", "My UI", "My Sec", "My Custom"], originalRoute.Lanes.Select(l => l.Label));
        Assert.Equal(["My Builder", "My Code", "My UI", "My Sec", "My Custom"], originalLanes.Select(l => l.Label));
    }
}
