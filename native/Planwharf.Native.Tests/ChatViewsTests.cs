using System.Text.Json.Nodes;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public class ChatViewsTests
{
    static string Label(string id) => id == "opus" ? "Opus 5.5" : id == "grok" ? "Grok 4.7" : "";

    static JsonObject CheckOutcomesFor(string kind) => kind switch
    {
        "did-not-run" => CheckOutcomes.Aggregate([new JsonObject { ["command"] = "dotnet test", ["provenance"] = CheckOutcomes.Observed, ["exitCode"] = 127 }]),
        "command-not-found" => CheckOutcomes.Aggregate([new JsonObject { ["command"] = "dotnet test", ["provenance"] = CheckOutcomes.Observed, ["output"] = "dotnet: command not found" }]),
        "not-run" => CheckOutcomes.Aggregate([new JsonObject { ["command"] = "dotnet test", ["status"] = "NOT_RUN" }]),
        "launch-failed" => CheckOutcomes.Aggregate([new JsonObject { ["command"] = "dotnet test", ["provenance"] = CheckOutcomes.Observed, ["launchFailed"] = true }]),
        "failed" => CheckOutcomes.Aggregate([new JsonObject { ["command"] = "dotnet test", ["provenance"] = CheckOutcomes.Observed, ["exitCode"] = 1 }]),
        "timed-out" => CheckOutcomes.Aggregate([new JsonObject { ["command"] = "dotnet test", ["provenance"] = CheckOutcomes.Observed, ["timedOut"] = true }]),
        "reported-only" => CheckOutcomes.Aggregate([new JsonObject { ["command"] = "dotnet test", ["provenance"] = CheckOutcomes.Reported, ["status"] = "PASSED" }]),
        "unknown" => CheckOutcomes.Aggregate([new JsonObject { ["command"] = "dotnet test", ["provenance"] = CheckOutcomes.Reported, ["status"] = "COMPLETE" }]),
        "zero-runtime" => CheckOutcomes.Aggregate([]),
        "skipped" => CheckOutcomes.Aggregate([new JsonObject { ["command"] = "dotnet test", ["provenance"] = CheckOutcomes.Reported, ["status"] = "SKIPPED" }]),
        "passed" => CheckOutcomes.Aggregate([new JsonObject { ["command"] = "dotnet test", ["provenance"] = CheckOutcomes.Observed, ["exitCode"] = 0 }]),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };

    [Theory]
    [InlineData("""{ "autonomy": { "p": { "enabled": true, "stopReason": "GOAL_REACHED" } } }""", "running", "Goal reached", "done")]
    [InlineData("""{ "autonomy": { "p": { "enabled": true, "stopReason": "TIME_LIMIT" } } }""", "idle", "Stopped: time limit reached", "attention")]
    [InlineData("""{ "autonomy": { "p": { "enabled": true, "stopReason": "NEW_THING: x" } } }""", "idle", "Stopped: new thing", "attention")]
    [InlineData("""{ "autonomy": { "p": { "enabled": true } } }""", "idle", "Crew working", "running")]
    [InlineData("""{}""", "watching", "Working", "running")]
    [InlineData("""{}""", "needs_approval", "Needs you", "attention")]
    [InlineData("""{}""", "complete", "Done", "done")]
    [InlineData("""{}""", "idle", "Ready", "")]
    public void Project_status_reads_as_in_the_chat_page(string snapshot, string status, string text, string kind)
    {
        var row = new JsonObject { ["id"] = "p", ["status"] = status };
        if (kind == "done")
            row["checkOutcomes"] = CheckOutcomesFor("passed");
        Assert.Equal(new ProjectStatusView(text, kind), ChatViews.Status(JsonNode.Parse(snapshot)!, row));
    }

    [Theory]
    [InlineData("did-not-run", "Tests did not run")]
    [InlineData("command-not-found", "Tests did not run")]
    [InlineData("not-run", "Tests did not run")]
    [InlineData("launch-failed", "Tests did not run")]
    [InlineData("failed", "Checks failed")]
    [InlineData("timed-out", "Checks timed out")]
    [InlineData("reported-only", "Finished: check the result")]
    [InlineData("unknown", "Finished: check the result")]
    [InlineData("legacy", "Finished: check the result")]
    public void Project_status_never_claims_done_when_checks_are_unmet_or_legacy(string checkKind, string expectedText)
    {
        var checkOutcomes = checkKind == "legacy" ? null : CheckOutcomesFor(checkKind);

        var goalRow = new JsonObject { ["id"] = "p", ["status"] = "running", ["checkOutcomes"] = checkOutcomes?.DeepClone() };
        var goalStatus = ChatViews.Status(JsonNode.Parse("""{ "autonomy": { "p": { "enabled": true, "stopReason": "GOAL_REACHED" } } }""")!, goalRow);
        Assert.Equal(expectedText, goalStatus.Text);
        Assert.Equal("attention", goalStatus.Kind);

        var completeRow = new JsonObject { ["id"] = "p", ["status"] = "complete", ["checkOutcomes"] = checkOutcomes?.DeepClone() };
        var completeStatus = ChatViews.Status(JsonNode.Parse("""{}""")!, completeRow);
        Assert.Equal(expectedText, completeStatus.Text);
        Assert.Equal("attention", completeStatus.Kind);
    }

    [Theory]
    [InlineData("zero-runtime")]
    [InlineData("skipped")]
    [InlineData("passed")]
    public void Project_status_allows_done_for_zero_runtime_skipped_and_passed_checks(string checkKind)
    {
        var checkOutcomes = CheckOutcomesFor(checkKind);
        var goalRow = new JsonObject { ["id"] = "p", ["status"] = "running", ["checkOutcomes"] = checkOutcomes.DeepClone() };
        Assert.Equal(new ProjectStatusView("Goal reached", "done"),
            ChatViews.Status(JsonNode.Parse("""{ "autonomy": { "p": { "enabled": true, "stopReason": "GOAL_REACHED" } } }""")!, goalRow));

        var completeRow = new JsonObject { ["id"] = "p", ["status"] = "complete", ["checkOutcomes"] = checkOutcomes.DeepClone() };
        Assert.Equal(new ProjectStatusView("Done", "done"),
            ChatViews.Status(JsonNode.Parse("""{}""")!, completeRow));
    }

    [Fact]
    public void Project_status_reads_nested_checkOutcomes_and_ignores_disabled_autonomy_goal_reached()
    {
        var nestedMegaTask = new JsonObject
        {
            ["id"] = "p",
            ["status"] = "complete",
            ["megaTask"] = new JsonObject { ["checkOutcomes"] = CheckOutcomesFor("did-not-run") }
        };
        Assert.Equal(new ProjectStatusView("Tests did not run", "attention"),
            ChatViews.Status(JsonNode.Parse("""{ "autonomy": { "p": { "enabled": false, "stopReason": "GOAL_REACHED" } } }""")!, nestedMegaTask));

        var nestedResults = new JsonObject
        {
            ["id"] = "p",
            ["status"] = "running",
            ["results"] = new JsonArray(new JsonObject { ["checkOutcomes"] = CheckOutcomesFor("timed-out") })
        };
        Assert.Equal(new ProjectStatusView("Checks timed out", "attention"),
            ChatViews.Status(JsonNode.Parse("""{ "autonomy": { "p": { "enabled": true, "stopReason": "GOAL_REACHED" } } }""")!, nestedResults));

        var stillRunning = new JsonObject
        {
            ["id"] = "p",
            ["status"] = "running",
            ["checkOutcomes"] = CheckOutcomesFor("did-not-run")
        };
        Assert.Equal(new ProjectStatusView("Crew working", "running"),
            ChatViews.Status(JsonNode.Parse("""{ "autonomy": { "p": { "enabled": true } } }""")!, stillRunning));
    }

    [Fact]
    public void Says_who_is_working_and_for_how_long()
    {
        var row = JsonNode.Parse("""{ "dispatch": [ { "alive": false, "modelId": "grok" }, { "alive": true, "modelId": "opus", "startedAt": "2026-11-12T10:00:00Z" } ] }""")!.AsObject();
        var (who, since) = ChatViews.Working(row, Label)!.Value;
        Assert.Equal("Opus 5.5 is working · 4 min", ChatViews.WorkingText(who, since, DateTimeOffset.Parse("2026-11-12T10:04:00Z")));
        Assert.Null(ChatViews.Working(new JsonObject(), Label));
    }

    [Fact]
    public void Events_read_in_plain_words()
    {
        Assert.Equal(("good", "Step done: Add the chart"), ChatViews.Event("SUBTASK_COMPLETED", "Add the chart: Finished Add the chart."));
        Assert.Equal(("plan", "Add charts: proposed in 2 steps."), ChatViews.Event("MEGATASK_PROPOSED", "Add charts: 2 proposed slice(s)."));
        Assert.Equal(("plan", "Plan updated: Goal from the chat"), ChatViews.Event("PLAN_REVISION", "Living Plan R4: Goal from the chat"));
        Assert.Equal(("plan", "Plan updated."), ChatViews.Event("PLAN_REVISION", "Living Plan R1: "));
        Assert.Equal(("good", "You approved: Add charts"), ChatViews.Event("MEGATASK_APPROVED", "Approved Add charts"));
        Assert.Equal(("start", "Check: the chart"), ChatViews.Event("SUBTASK_STARTED", "Verify the work independently against the job: the chart"));
        Assert.Equal(("bad", "Build stopped."), ChatViews.Event("SUBTASK_BLOCKED", "Build stopped. COMPLETE"));
        // A model change is a change, not an error, and it shows in the chat.
        Assert.Equal(("plan", "Build: Model changed to Opus 5.5; the step restarts with it."), ChatViews.Event("SUBTASK_REASSIGNED", "Build: Model changed to Opus 5.5; the step restarts with it."));
    }

    [Fact]
    public void A_long_event_keeps_all_its_words()
    {
        var summary = "Build: " + string.Join(" ", Enumerable.Repeat("The heading overflows the card at 1920x1080.", 12)) + " Why: the last words.";
        Assert.Equal(("bad", summary), ChatViews.Event("SUBTASK_FAILED", summary));
    }

    [Fact]
    public void The_thread_mixes_messages_and_events_in_time_order()
    {
        var snapshot = JsonNode.Parse("""
        { "asks": [ { "projectId": "p", "at": "2026-11-12T10:00:00Z", "question": "Add charts?", "answer": "Yes.", "orchestratorId": "grok", "ms": 4200, "thinking": "Reading files", "toolRequest": "browser" },
                    { "projectId": "p", "at": "2026-11-12T10:10:00Z", "question": "Again", "answer": "Claude is not signed in.", "diagnostic": { "code": "AUTH" } },
                    { "projectId": "q", "at": "2026-11-12T10:01:00Z", "question": "Other" } ],
          "execution": { "timeline": [ { "projectId": "p", "type": "MEGATASK_APPROVED", "createdAt": "2026-11-12T10:05:00Z", "summary": "Approved Add charts" },
                                       { "projectId": "p", "type": "WORKER_HEARTBEAT", "createdAt": "2026-11-12T10:06:00Z", "summary": "tick" } ] } }
        """)!;
        var thread = ChatViews.Thread(snapshot, "p", Label);
        Assert.Equal(3, thread.Count);
        var first = Assert.IsType<AskItem>(thread[0]);
        Assert.Equal(("Grok 4.7", "4 s", "Reading files", "browser", false), (first.Who, first.Elapsed, first.Thinking, first.ToolRequest, first.Failed));
        Assert.Equal("You approved: Add charts", Assert.IsType<EventItem>(thread[1]).Text);
        var failed = Assert.IsType<AskItem>(thread[2]);
        Assert.True(failed.Failed); Assert.Equal("Lead", failed.Who); Assert.Equal("", failed.Elapsed);
        Assert.Equal(DateTimeOffset.Parse("2026-11-12T10:10:00Z"), ChatViews.LastNews(snapshot, "p"));
    }

    [Theory]
    [InlineData("stop", CommandKind.StopNow, 0, "")]
    [InlineData("Fermati adesso!", CommandKind.StopNow, 0, "")]
    [InlineData("stop in 10 minutes", CommandKind.StopIn, 10, "")]
    [InlineData("fermati tra 5 min", CommandKind.StopIn, 5, "")]
    [InlineData("stop in 0 minutes", CommandKind.StopNow, 0, "")]
    [InlineData("open team", CommandKind.OpenPanel, 0, "team")]
    [InlineData("mostra consumi", CommandKind.OpenPanel, 0, "usage")]
    [InlineData("files", CommandKind.OpenPanel, 0, "files")]
    [InlineData("Impostazioni", CommandKind.OpenPanel, 0, "settings")]
    [InlineData("add a stop button to the page", CommandKind.None, 0, "")]
    [InlineData("please show me the team and then the usage of every model today", CommandKind.None, 0, "")]
    public void Short_orders_are_handled_by_planwharf(string text, CommandKind kind, int minutes, string panel)
    {
        var command = ChatViews.Command(text);
        Assert.Equal((kind, minutes, panel), (command.Kind, command.Minutes, command.Panel));
    }

    [Fact]
    public void Bench_orders_name_the_model()
    {
        Assert.Equal(new LocalCommand(CommandKind.Bench, Model: "grok"), ChatViews.Command("bench grok"));
        Assert.Equal(new LocalCommand(CommandKind.Bench, Model: "opus"), ChatViews.Command("metti opus in panchina"));
        Assert.Equal(CommandKind.None, ChatViews.Command("put the chart on the page").Kind);
        Assert.Equal("pulls", ChatViews.Command("pull requests").Panel);
        Assert.Equal("pulls", ChatViews.Command("prs").Panel);
        Assert.Equal("pulls", ChatViews.Command("mostra richieste").Panel);
        Assert.Equal(CommandKind.None, ChatViews.Command("please show me the pull requests of every project today").Kind);
    }

    [Fact]
    public void A_pull_request_fix_stays_in_the_Pull_requests_panel_not_in_the_chat()
    {
        var snapshot = JsonNode.Parse("""
            {"asks":[],"execution":{"timeline":[
              {"projectId":"p","type":"PR_FIX_STARTED","summary":"Opus is fixing pull request #241 in the background.","createdAt":"2026-11-25T15:22:00Z"},
              {"projectId":"p","type":"PR_FIX_FAILED","summary":"Pull request #241 was not fixed.","createdAt":"2026-11-25T15:22:30Z"},
              {"projectId":"p","type":"GOAL_REACHED","summary":"Goal reached.","createdAt":"2026-11-25T15:20:00Z"}]}}
            """)!;
        var thread = ChatViews.Thread(snapshot, "p", id => id);
        Assert.DoesNotContain(thread, item => item.ToString()!.Contains("pull request #241", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(DateTimeOffset.Parse("2026-11-25T15:20:00Z"), ChatViews.LastNews(snapshot, "p"));
    }
}
