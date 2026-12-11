using System.Text.Json.Nodes;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Avalonia.Controls;
using Xunit;

namespace Planwharf.Native.Tests;

public sealed class GoalSplitCardTests
{
    sealed class CaptureConnection : IEngineConnection
    {
        public string? Method, Path, Body;
        public EngineReply Reply = new(200, "{}");
        public Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default) => Task.CompletedTask;
        public Task<EngineReply> SendAsync(string method, string path, string? jsonBody, CancellationToken ct = default)
        {
            Method = method; Path = path; Body = jsonBody;
            return Task.FromResult(Reply);
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Owner_facade_sends_all_three_identities_and_surfaces_refusal()
    {
        var connection = new CaptureConnection();
        var api = new PlanwharfApi(connection);
        await api.DoWholeGoalAsync("alpha", "goal-1", "task-1");
        Assert.Equal("POST", connection.Method);
        Assert.Equal("/api/orchestrator/goal-split/whole", connection.Path);
        var body = JsonNode.Parse(connection.Body!)!;
        Assert.Equal("alpha", body["projectId"]!.GetValue<string>());
        Assert.Equal("goal-1", body["goalId"]!.GetValue<string>());
        Assert.Equal("task-1", body["taskId"]!.GetValue<string>());
        connection.Reply = new EngineReply(400, "{\"error\":\"A part has already started\"}");
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => api.DoWholeGoalAsync("alpha", "goal-1", "task-1"));
        Assert.Equal("A part has already started", failure.Message);
    }

    static JsonObject Row()
    {
        const string goal = "Build a large feature";
        return new JsonObject
        {
            ["id"] = "alpha", ["goal"] = goal,
            ["megaTask"] = new JsonObject { ["id"] = "mt-part", ["status"] = "READY_FOR_APPROVAL" },
            ["subTasks"] = new JsonArray(new JsonObject { ["status"] = "PENDING" }),
            ["goalSize"] = new JsonObject
            {
                ["verdict"] = "too-big", ["goalId"] = GoalSplitting.GoalId(goal), ["taskId"] = "task-parent",
                ["parts"] = new JsonArray(
                    new JsonObject { ["id"] = "part-one", ["title"] = "First change", ["branch"] = "feature/one" },
                    new JsonObject { ["id"] = "part-two", ["title"] = "Second change", ["branch"] = "feature/two", ["status"] = "suggested" })
            },
            ["goalSplit"] = new JsonObject
            {
                ["goalId"] = GoalSplitting.GoalId(goal), ["partId"] = "part-one", ["partTaskId"] = "task-part",
                ["stage"] = "proposed"
            }
        };
    }

    [Fact]
    public void Lists_titles_statuses_and_branches_and_binds_the_current_part_task()
    {
        var split = ProjectViews.Split(Row())!;
        Assert.Equal(GoalSplitting.GoalId("Build a large feature"), split.GoalId);
        Assert.Equal("task-part", split.TaskId);
        Assert.Equal(["First change", "Second change"], split.Parts.Select(part => part.Title));
        Assert.Equal(["building", "suggested"], split.Parts.Select(part => part.Status));
        Assert.Equal(["feature/one", "feature/two"], split.Parts.Select(part => part.Branch));
        Assert.True(split.CanDoWhole);
    }

    [Fact]
    public void Restart_and_override_keep_history_without_offering_a_second_submission()
    {
        var row = Row();
        row["goalSplit"]!["stage"] = "built";
        Assert.Equal("built", ProjectViews.Split(JsonNode.Parse(row.ToJsonString())!.AsObject())!.Parts[0].Status);
        row["goalSize"]!["override"] = "whole";
        var restored = ProjectViews.Split(JsonNode.Parse(row.ToJsonString())!.AsObject())!;
        Assert.Equal(["dropped", "dropped"], restored.Parts.Select(part => part.Status));
        Assert.False(restored.CanDoWhole);
    }

    [Fact]
    public void Hides_stale_assessment_and_disables_unsafe_transition()
    {
        var row = Row();
        row["goal"] = "A different goal";
        Assert.Null(ProjectViews.Split(row));
        row = Row();
        row["subTasks"]![0]!["attemptIds"] = new JsonArray("attempt-1");
        Assert.False(ProjectViews.Split(row)!.CanDoWhole);
        row = Row();
        row.Remove("goalSize");
        Assert.Null(ProjectViews.Split(row));
    }

    [AvaloniaFact]
    public void Native_card_lists_saved_parts_and_hides_action_after_override()
    {
        var state = SampleState.Working();
        var row = state["projects"]![0]!.AsObject();
        var saved = Row();
        row["goal"] = saved["goal"]!.DeepClone();
        row["goalSize"] = saved["goalSize"]!.DeepClone();
        row["goalSplit"] = saved["goalSplit"]!.DeepClone();
        row["megaTask"]!["status"] = "READY_FOR_APPROVAL";
        row["subTasks"] = saved["subTasks"]!.DeepClone();
        var window = new Planwharf.Native.MainWindow("test");
        try
        {
            window.Show();
            window.Show(state);
            window.UpdateLayout();
            string[] Texts() => window.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToArray();
            Assert.Contains(Texts(), text => text.Contains("split into 2 parts", StringComparison.Ordinal));
            Assert.Contains(Texts(), text => text.Contains("First change", StringComparison.Ordinal) && text.Contains("feature/one", StringComparison.Ordinal));
            Assert.Contains(window.GetVisualDescendants().OfType<Button>(), button => button.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Do it all at once"));
            row["goalSize"]!["override"] = "whole";
            window.Show(state);
            window.UpdateLayout();
            Assert.Contains(Texts(), text => text.Contains("dropped", StringComparison.Ordinal));
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), button => button.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Do it all at once"));
        }
        finally { window.Close(); }
    }
}
