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
        public List<(string Method, string Path, string? Body)> Calls { get; } = [];
        public Func<string, string, string?, CancellationToken, Task<EngineReply>>? Responder { get; set; }
        public EngineReply Reply = new(200, "{}");
        public Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default) => Task.CompletedTask;
        public async Task<EngineReply> SendAsync(string method, string path, string? jsonBody, CancellationToken ct = default)
        {
            Method = method; Path = path; Body = jsonBody;
            Calls.Add((method, path, jsonBody));
            if (Responder is not null) return await Responder(method, path, jsonBody, ct);
            return Reply;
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
        row["megaTask"]!["taskId"] = "task-newer";
        Assert.Null(ProjectViews.Split(row));
        row = Row();
        row["megaTask"]!["detached"] = true;
        Assert.False(ProjectViews.Split(row)!.CanDoWhole);
        row = Row();
        row.Remove("goalSplit");
        row["goalSize"]!["partsWritten"] = true;
        var beforeSplit = ProjectViews.Split(row);
        Assert.NotNull(beforeSplit);
        Assert.True(beforeSplit!.CanDoWhole);
        Assert.Equal("task-parent", beforeSplit.TaskId);
        row = Row();
        row.Remove("goalSize");
        Assert.Null(ProjectViews.Split(row));
    }

    [AvaloniaFact]
    public async Task Native_button_sets_accessible_name_prevents_double_submit_and_recovers_on_refusal()
    {
        var state = SampleState.Working();
        state["providers"] = new JsonArray();
        var row = state["projects"]![0]!.AsObject();
        var saved = Row();
        row["goal"] = saved["goal"]!.DeepClone();
        row["goalSize"] = saved["goalSize"]!.DeepClone();
        row["goalSplit"] = saved["goalSplit"]!.DeepClone();
        row["megaTask"]!["status"] = "READY_FOR_APPROVAL";
        row["subTasks"] = saved["subTasks"]!.DeepClone();

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var connectionCalls = 0;
        var connection = new CaptureConnection
        {
            Responder = async (method, path, body, _) =>
            {
                if (method == "POST" && path == "/api/orchestrator/goal-split/whole")
                {
                    connectionCalls++;
                    entered.TrySetResult();
                    await gate.Task;
                    if (connectionCalls == 1)
                        return new EngineReply(400, """{"error":"The whole goal could not be restored."}""");
                    row["goalSize"]!["override"] = "whole";
                    row["megaTask"]!["status"] = "RUNNING";
                    return new EngineReply(200, state.ToJsonString());
                }
                return new EngineReply(200, state.ToJsonString());
            }
        };

        var window = new Planwharf.Native.MainWindow("test");
        try
        {
            window.Show();
            window.Show(state);
            window.Connect(new PlanwharfApi(connection));
            window.UpdateLayout();

            Button? WholeButton() => window.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(button => Avalonia.Automation.AutomationProperties.GetName(button) == "Do it all at once");

            var button = WholeButton();
            Assert.NotNull(button);
            Assert.Equal("Do it all at once", Avalonia.Automation.AutomationProperties.GetName(button!));

            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(button.IsEnabled);
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Single(connection.Calls, call => call.Path == "/api/orchestrator/goal-split/whole");

            gate.SetResult();
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline && !WholeButton()!.IsEnabled) await Task.Delay(20);
            window.UpdateLayout();
            Assert.True(WholeButton()!.IsEnabled);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(),
                block => (block.Text ?? "").Contains("The whole goal could not be restored.", StringComparison.Ordinal));

            // Second attempt succeeds and updates the card immediately.
            gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            gate.SetResult();
            WholeButton()!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline && WholeButton() is not null) await Task.Delay(20);
            window.UpdateLayout();
            Assert.Null(WholeButton());
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(),
                block => (block.Text ?? "").Contains("dropped", StringComparison.Ordinal));
            var post = connection.Calls.Last(call => call.Path == "/api/orchestrator/goal-split/whole");
            var bodyJson = JsonNode.Parse(post.Body!)!;
            Assert.Equal("weather", bodyJson["projectId"]!.GetValue<string>());
            Assert.Equal(GoalSplitting.GoalId("Build a large feature"), bodyJson["goalId"]!.GetValue<string>());
            Assert.Equal("task-part", bodyJson["taskId"]!.GetValue<string>());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Checking_card_preserves_split_history_while_lead_checks_completed_work()
    {
        var state = SampleState.Finished(stopReason: null, enabled: true);
        var row = state["projects"]![0]!.AsObject();
        var saved = Row();
        row["goal"] = saved["goal"]!.DeepClone();
        row["goalSize"] = saved["goalSize"]!.DeepClone();
        row["goalSize"]!["override"] = "whole";
        row["goalSplit"] = saved["goalSplit"]!.DeepClone();

        var window = new Planwharf.Native.MainWindow("test");
        try
        {
            window.Show();
            window.Show(state);
            window.UpdateLayout();
            var texts = window.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToArray();
            Assert.Contains(texts, text => text == "Planwharf is checking the result");
            Assert.DoesNotContain(texts, text => text == "Work finished");
            Assert.Contains(texts, text => text.Contains("split into 2 parts", StringComparison.Ordinal));
            Assert.Contains(texts, text => text.Contains("dropped", StringComparison.Ordinal));
        }
        finally { window.Close(); }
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
