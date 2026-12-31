using System.Text.Json.Nodes;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public class WorkAlertsTests
{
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
    // A finished part with its checks passed was yellow, "Stopped: goal part built", and its alert said "needs you"
    // (owner, 31 December 2026: green when all is well).
    [Theory]
    [InlineData("passed", "Part 2 done: waiting for merge", "done", true)]
    [InlineData("failed", "Checks failed", "attention", false)]
    public void A_built_part_is_green_only_when_its_checks_passed(string checks, string text, string kind, bool done)
    {
        var before = SampleState.Working();
        var after = before.DeepClone();
        var row = after["projects"]![0]!.AsObject();
        row["megaTask"]!["status"] = "COMPLETE";
        row["checkOutcomes"] = CheckOutcomesFor(checks);
        row["goalSplit"] = new JsonObject { ["partNumber"] = 2, ["stage"] = "built" };
        after["autonomy"] = new JsonObject { [row["id"]!.GetValue<string>()] = new JsonObject { ["enabled"] = true, ["stopReason"] = "GOAL_PART_BUILT" } };

        Assert.Equal(new ProjectStatusView(text, kind), ChatViews.Status(after, row));
        Assert.Equal(done, Assert.Single(WorkAlerts.Decide(before, after, new())).Done);
    }

    [Fact]
    public void Resuming_the_same_work_rearms_its_next_pause()
    {
        var running = SampleState.Working();
        var paused = running.DeepClone();
        paused["projects"]![0]!["megaTask"]!["status"] = "PAUSED";
        Assert.Single(WorkAlerts.Decide(running, paused, new()));
        Assert.Empty(WorkAlerts.Decide(paused, running, new()));
        Assert.Single(WorkAlerts.Decide(running, paused, new()));
    }

    [Fact]
    public void Unavailable_attention_does_not_prevent_sound_or_later_delivery()
    {
        var called = new List<string>();
        DesktopAlerts.Deliver(new(), false, () => called.Add("notification"),
            () => throw new InvalidOperationException("No window manager"), () => called.Add("sound"));
        DesktopAlerts.Deliver(new(), false, () => called.Add("notification"),
            () => called.Add("flash"), () => called.Add("sound"));
        Assert.Equal(new[] { "notification", "sound", "notification", "flash", "sound" }, called);
    }

    [Fact]
    public async Task Concurrent_decisions_do_not_mutate_or_consume_snapshots()
    {
        var before = SampleState.Working();
        var after = SampleState.Finished();
        var originalBefore = before.ToJsonString();
        var originalAfter = after.ToJsonString();
        var results = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(() =>
            WorkAlerts.Decide(before, after, new()))));
        Assert.All(results, result => Assert.True(Assert.Single(result).Done));
        Assert.Equal(originalBefore, before.ToJsonString());
        Assert.Equal(originalAfter, after.ToJsonString());
    }

    [Theory]
    [InlineData("COMPLETE", true)]
    [InlineData("FAILED", false)]
    [InlineData("BLOCKED", false)]
    [InlineData("PAUSED", false)]
    [InlineData("READY_FOR_APPROVAL", false)]
    public void Whole_work_transition_alerts_once(string status, bool done)
    {
        var before = SampleState.Working();
        var after = before.DeepClone();
        after["projects"]![0]!["megaTask"]!["status"] = status;
        if (done)
            after["projects"]![0]!["checkOutcomes"] = CheckOutcomesFor("passed");
        var alert = Assert.Single(WorkAlerts.Decide(before, after, new()));
        Assert.Equal(done, alert.Done);
        Assert.EndsWith(done ? "is done" : "needs you", alert.Message);
        Assert.Empty(WorkAlerts.Decide(after, after.DeepClone(), new()));
    }

    [Fact]
    public void A_snag_that_Planwharf_is_fixing_does_not_call_the_owner_until_it_gives_up()
    {
        JsonObject Snapshot(string status, string? stop = null, string checkpoint = "blocked worker") => new()
        {
            ["autonomy"] = new JsonObject { ["one"] = new JsonObject { ["enabled"] = true, ["stopReason"] = stop } },
            ["projects"] = new JsonArray(new JsonObject
            {
                ["id"] = "one", ["megaTask"] = new JsonObject { ["id"] = "m", ["title"] = "Work", ["status"] = status },
                ["checkpoint"] = new JsonObject { ["reason"] = checkpoint }
            })
        };
        Assert.Empty(WorkAlerts.Decide(Snapshot("RUNNING"), Snapshot("PAUSED"), new()));
        Assert.Single(WorkAlerts.Decide(Snapshot("PAUSED"), Snapshot("PAUSED", "NO_PROGRESS"), new()));
        Assert.Single(WorkAlerts.Decide(Snapshot("RUNNING"), Snapshot("PAUSED", checkpoint: "stop"), new()));
    }

    [Fact]
    public void Startup_and_step_completion_do_not_alert()
    {
        Assert.Empty(WorkAlerts.Decide(null, SampleState.Finished(), new()));
        var before = SampleState.Working();
        var after = before.DeepClone();
        after["projects"]![0]!["subTasks"]![0]!["status"] = "COMPLETE";
        Assert.Empty(WorkAlerts.Decide(before, after, new()));
    }

    [Theory]
    [InlineData("GOAL_REACHED", true)]
    [InlineData("NEEDS_APPROVAL", false)]
    [InlineData("LEAD_FAILED: unavailable", false)]
    public void Autonomy_stopping_alerts(string reason, bool done)
    {
        var before = SampleState.Working();
        var after = before.DeepClone();
        after["autonomy"]!["weather"]!["stopReason"] = reason;
        if (done)
            after["projects"]![0]!["checkOutcomes"] = CheckOutcomesFor("passed");
        Assert.Equal(done, Assert.Single(WorkAlerts.Decide(before, after, new())).Done);
    }

    [Fact]
    public void New_work_and_resumed_work_can_alert_again()
    {
        var finished = SampleState.Finished();
        var next = finished.DeepClone();
        next["projects"]![0]!["megaTask"]!["id"] = "MT-2";
        Assert.Single(WorkAlerts.Decide(finished, next, new()));
        Assert.Single(WorkAlerts.Decide(SampleState.Working(), finished, new()));
    }

    [Fact]
    public void Switches_default_on_and_keep_independent_choices()
    {
        Assert.Equal(new AlertOptions(), AlertOptions.Read(null));
        var options = AlertOptions.Read(JsonNode.Parse("""{"alertNotification":false,"alertFlash":true,"alertSound":false}"""));
        Assert.Equal(new AlertOptions(false, true, false), options);
        Assert.Equal(options, Assert.Single(WorkAlerts.Decide(SampleState.Working(), SampleState.Finished(), options)).Options);
    }

    [Fact]
    public void Lead_failure_after_completion_needs_owner_even_when_last_work_is_complete()
    {
        var before = SampleState.Finished(null);
        var after = SampleState.Finished("LEAD_FAILED");
        Assert.False(Assert.Single(WorkAlerts.Decide(before, after, new())).Done);
    }

    [Fact]
    public void Autonomy_can_need_owner_before_a_work_is_created()
    {
        var before = SampleState.Working();
        before["projects"]![0]!.AsObject().Remove("megaTask");
        var after = before.DeepClone();
        after["autonomy"]!["weather"]!["stopReason"] = "START_FAILED";
        Assert.False(Assert.Single(WorkAlerts.Decide(before, after, new())).Done);
    }

    [Theory]
    [InlineData("quote\" and \\ slash", "\"quote\\\" and \\\\ slash\"")]
    [InlineData("line\r\nbreak", "\"line  break\"")]
    public void Notification_text_stays_an_AppleScript_literal(string value, string expected) =>
        Assert.Equal(expected, DesktopAlerts.AppleString(value));

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public void Each_switch_controls_only_its_own_effect(bool notification, bool flash, bool sound)
    {
        var called = new List<string>();
        DesktopAlerts.Deliver(new(notification, flash, sound), false,
            () => called.Add("notification"), () => called.Add("flash"), () => called.Add("sound"));
        Assert.Equal(notification, called.Contains("notification"));
        Assert.Equal(flash, called.Contains("flash"));
        Assert.Equal(sound, called.Contains("sound"));
    }

    [Fact]
    public void Unavailable_notification_does_not_prevent_other_effects()
    {
        var called = new List<string>();
        DesktopAlerts.Deliver(new(), false, () => throw new InvalidOperationException("No desktop service"),
            () => called.Add("flash"), () => called.Add("sound"));
        Assert.Equal(new[] { "flash", "sound" }, called);
    }

    [Fact]
    public void Open_window_does_not_flash_but_still_notifies_and_plays_sound()
    {
        var called = new List<string>();
        DesktopAlerts.Deliver(new(), true, () => called.Add("notification"),
            () => called.Add("flash"), () => called.Add("sound"));
        Assert.Equal(new[] { "notification", "sound" }, called);
    }

    [Fact]
    public void Split_chain_alerts_cover_continuation_pause_all_merged_and_deduplication()
    {
        var baseState = SampleState.Working();
        var options = new AlertOptions(true, false, true);

        var started = baseState.DeepClone();
        started["projects"]![0]!["goalSplit"] = new JsonObject
        {
            ["chainAlert"] = new JsonObject
            {
                ["key"] = "part-started:g-1-p2",
                ["text"] = "Part 1 of 3 was merged: Planwharf started part 2, Build UI.",
                ["done"] = false
            }
        };

        var startedAlert = Assert.Single(WorkAlerts.Decide(baseState, started, options));
        Assert.False(startedAlert.Done);
        Assert.Equal("Part 1 of 3 was merged: Planwharf started part 2, Build UI.", startedAlert.Message);
        Assert.Equal(options, startedAlert.Options);
        Assert.Empty(WorkAlerts.Decide(started, started.DeepClone(), options));

        var paused = started.DeepClone();
        paused["autonomy"]!["weather"]!["stopReason"] = "GOAL_PART_PR_CLOSED";
        paused["projects"]![0]!["goalSplit"]!["chainAlert"] = new JsonObject
        {
            ["key"] = "pr-closed:g-1-p2",
            ["text"] = "Pull request for part 2 was closed without merging.",
            ["done"] = false
        };

        var pausedAlert = Assert.Single(WorkAlerts.Decide(started, paused, options));
        Assert.False(pausedAlert.Done);
        Assert.Equal("Pull request for part 2 was closed without merging.", pausedAlert.Message);
        Assert.Empty(WorkAlerts.Decide(paused, paused.DeepClone(), options));

        var allMerged = paused.DeepClone();
        allMerged["autonomy"]!["weather"]!["stopReason"] = "GOAL_REACHED";
        allMerged["projects"]![0]!["megaTask"]!["status"] = "COMPLETE";
        allMerged["projects"]![0]!["goalSplit"]!["chainAlert"] = new JsonObject
        {
            ["key"] = "goal-merged:g-1",
            ["text"] = "All 3 parts merged.",
            ["done"] = true
        };

        var mergedAlert = Assert.Single(WorkAlerts.Decide(paused, allMerged, options));
        Assert.True(mergedAlert.Done);
        Assert.Equal("All 3 parts merged.", mergedAlert.Message);
        Assert.Empty(WorkAlerts.Decide(allMerged, allMerged.DeepClone(), options));
    }

    [Fact]
    public void Split_chain_startup_baseline_and_generic_fallback_behave_cleanly()
    {
        var initial = SampleState.Working();
        initial["projects"]![0]!["goalSplit"] = new JsonObject
        {
            ["chainAlert"] = new JsonObject
            {
                ["key"] = "part-started:g-1-p2",
                ["text"] = "Part 1 of 2 was merged: Planwharf started part 2, Verify.",
                ["done"] = false
            }
        };

        Assert.Empty(WorkAlerts.Decide(null, initial, new()));
        Assert.Empty(WorkAlerts.Decide(initial, initial.DeepClone(), new()));

        // A later status transition without a new chainAlert still emits the generic alert.
        var laterComplete = initial.DeepClone();
        laterComplete["projects"]![0]!["megaTask"]!["status"] = "COMPLETE";
        laterComplete["projects"]![0]!["checkOutcomes"] = CheckOutcomesFor("passed");
        var generic = Assert.Single(WorkAlerts.Decide(initial, laterComplete, new()));
        Assert.True(generic.Done);
        Assert.EndsWith("is done", generic.Message);

        // Backwards-compatible 3-argument WorkAlert constructor still works.
        var legacy = new WorkAlert("Ship feature", true, new());
        Assert.Equal("Ship feature is done", legacy.Message);
    }

    [Fact]
    public void Split_chain_alerts_handle_text_updates_done_fallback_whitespace_and_no_next_tick_duplicate()
    {
        var baseState = SampleState.Working();

        var first = baseState.DeepClone();
        first["autonomy"]!["weather"]!["stopReason"] = "GOAL_PART_PR_CLOSED";
        first["projects"]![0]!["goalSplit"] = new JsonObject
        {
            ["chainAlert"] = new JsonObject
            {
                ["key"] = "pr-closed:g-1-p1",
                ["text"] = "Pull request closed.",
                ["done"] = false
            }
        };
        var firstAlert = Assert.Single(WorkAlerts.Decide(baseState, first, new()));
        Assert.False(firstAlert.Done);
        Assert.Equal("Pull request closed.", firstAlert.Message);
        // Next steady tick with same chainAlert and same stopReason must not emit a generic duplicate.
        Assert.Empty(WorkAlerts.Decide(first, first.DeepClone(), new()));

        // Same key with updated text fires once.
        var updatedText = first.DeepClone();
        updatedText["projects"]![0]!["goalSplit"]!["chainAlert"]!["text"] = "Pull request closed: reopen or merge.";
        var updatedAlert = Assert.Single(WorkAlerts.Decide(first, updatedText, new()));
        Assert.Equal("Pull request closed: reopen or merge.", updatedAlert.Message);

        // Whitespace-only key/text is ignored.
        var blank = updatedText.DeepClone();
        blank["projects"]![0]!["goalSplit"]!["chainAlert"] = new JsonObject
        {
            ["key"] = "   ",
            ["text"] = "   ",
            ["done"] = false
        };
        Assert.Empty(WorkAlerts.Decide(updatedText, blank, new()));

        // Omitted done flag falls back to type == "done".
        var doneFallback = blank.DeepClone();
        doneFallback["autonomy"]!["weather"]!["stopReason"] = "GOAL_REACHED";
        doneFallback["projects"]![0]!["megaTask"]!["status"] = "COMPLETE";
        doneFallback["projects"]![0]!["goalSplit"]!["chainAlert"] = new JsonObject
        {
            ["key"] = "goal-merged:g-1",
            ["type"] = "done",
            ["text"] = "All 2 parts merged."
        };
        var doneAlert = Assert.Single(WorkAlerts.Decide(blank, doneFallback, new()));
        Assert.True(doneAlert.Done);
        Assert.Equal("All 2 parts merged.", doneAlert.Message);
        Assert.Empty(WorkAlerts.Decide(doneFallback, doneFallback.DeepClone(), new()));
    }

    [Theory]
    [InlineData("did-not-run", false)]
    [InlineData("command-not-found", false)]
    [InlineData("not-run", false)]
    [InlineData("launch-failed", false)]
    [InlineData("failed", false)]
    [InlineData("timed-out", false)]
    [InlineData("reported-only", false)]
    [InlineData("unknown", false)]
    [InlineData("legacy", false)]
    [InlineData("zero-runtime", true)]
    [InlineData("skipped", true)]
    [InlineData("passed", true)]
    public void Check_outcomes_guard_prevents_done_alert_for_unmet_and_legacy_checks(string kind, bool expectedDone)
    {
        var checkOutcomes = kind == "legacy" ? null : CheckOutcomesFor(kind);

        var before = SampleState.Working();
        var afterGoal = before.DeepClone();
        afterGoal["autonomy"]!["weather"]!["stopReason"] = "GOAL_REACHED";
        afterGoal["projects"]![0]!["checkOutcomes"] = checkOutcomes?.DeepClone();
        var goalAlert = Assert.Single(WorkAlerts.Decide(before, afterGoal, new()));
        Assert.Equal(expectedDone, goalAlert.Done);
        Assert.EndsWith(expectedDone ? "is done" : "needs you", goalAlert.Message);

        var afterComplete = before.DeepClone();
        afterComplete["projects"]![0]!["megaTask"]!["status"] = "COMPLETE";
        afterComplete["projects"]![0]!["checkOutcomes"] = checkOutcomes?.DeepClone();
        var completeAlert = Assert.Single(WorkAlerts.Decide(before, afterComplete, new()));
        Assert.Equal(expectedDone, completeAlert.Done);
        Assert.EndsWith(expectedDone ? "is done" : "needs you", completeAlert.Message);
    }

    [Fact]
    public void Check_outcomes_guard_reads_nested_outcomes_and_alerts_when_checks_recover_to_observed_pass()
    {
        var before = SampleState.Working();

        var nestedUnmet = before.DeepClone();
        nestedUnmet["autonomy"]!["weather"]!["stopReason"] = "GOAL_REACHED";
        nestedUnmet["projects"]![0]!["megaTask"]!["checkOutcomes"] = CheckOutcomesFor("did-not-run");
        var firstAlert = Assert.Single(WorkAlerts.Decide(before, nestedUnmet, new()));
        Assert.False(firstAlert.Done);
        Assert.EndsWith("needs you", firstAlert.Message);

        var legacyFinished = SampleState.Finished(includeCheckOutcomes: false);
        var legacyAlert = Assert.Single(WorkAlerts.Decide(before, legacyFinished, new()));
        Assert.False(legacyAlert.Done);
        Assert.EndsWith("needs you", legacyAlert.Message);

        var recovered = legacyFinished.DeepClone();
        recovered["projects"]![0]!["results"]![0]!["checkOutcomes"] = CheckOutcomesFor("passed");
        var recoveredAlert = Assert.Single(WorkAlerts.Decide(legacyFinished, recovered, new()));
        Assert.True(recoveredAlert.Done);
        Assert.EndsWith("is done", recoveredAlert.Message);
    }
}
