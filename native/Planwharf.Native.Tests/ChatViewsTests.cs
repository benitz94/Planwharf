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

    static JsonObject CrewSnapshot() => JsonNode.Parse("""
        {"models":[{"id":"opus","providerId":"claude"},{"id":"grok","provider":"grok"}],
         "projects":[{"id":"p","dispatch":[]}],"asks":[],
         "execution":{"megaTasks":[{"id":"m","projectId":"p"}],"subTasks":[],"results":[],"timeline":[]}}
        """)!.AsObject();

    static JsonObject CrewEvent(string id, string type = "SUBTASK_COMPLETED", string summary = "Recorded work", string at = "2026-11-12T10:00:00Z", string reference = "{}", string project = "p") => new()
    {
        ["id"] = id, ["projectId"] = project, ["type"] = type, ["summary"] = summary, ["createdAt"] = at,
        ["reference"] = JsonNode.Parse(reference)
    };

    static void AddEvent(JsonObject snapshot, JsonObject e) => snapshot["execution"]!["timeline"]!.AsArray().Add(e);
    static void AddResult(JsonObject snapshot, string result) => snapshot["execution"]!["results"]!.AsArray().Add(JsonNode.Parse(result));
    static CrewActivityEntry SingleCrew(JsonObject snapshot) => Assert.Single(Assert.IsType<CrewGroupItem>(Assert.Single(ChatViews.Thread(snapshot, "p", Label))).Entries);

    [Fact]
    public void Historical_results_keep_the_actor_after_reassignment_and_do_not_mutate_the_snapshot()
    {
        var snapshot = CrewSnapshot();
        snapshot["orchestratorId"] = "grok";
        snapshot["execution"]!["subTasks"]!.AsArray().Add(JsonNode.Parse("""{"id":"s","megaTaskId":"m","assignedModelId":"grok"}"""));
        AddResult(snapshot, """{"resultId":"r","attemptId":"a","megaTaskId":"m","subTaskId":"s","assignedModelId":"opus","provider":"claude"}""");
        AddEvent(snapshot, CrewEvent("e", reference: """{"resultId":"r","megaTaskId":"m","subTaskId":"s"}"""));
        var before = snapshot.ToJsonString();

        var entry = SingleCrew(snapshot);

        Assert.Equal(("Opus 5.5", "claude", "Recorded work", "good", 1), (entry.Speaker, entry.Provider, entry.Text, entry.Kind, entry.Count));
        Assert.Equal(("e", "SUBTASK_COMPLETED"), (entry.EventId, entry.EventType));
        Assert.Equal(before, snapshot.ToJsonString());
        var again = SingleCrew(snapshot);
        Assert.Equal(entry, again);
        snapshot["execution"]!["results"]![0]!["assignedModelId"] = "grok";
        Assert.Equal("Opus 5.5", entry.Speaker);
    }

    [Theory]
    [InlineData("{}", "Crew member", "")]
    [InlineData("{\"resultId\":\"missing\",\"attemptId\":\"missing\"}", "Crew member", "")]
    [InlineData("{\"provider\":\" CoDeX \"}", "ChatGPT", "codex")]
    [InlineData("{\"provider\":\"openai\"}", "ChatGPT", "openai")]
    [InlineData("{\"provider\":\"anthropic\"}", "Claude", "anthropic")]
    [InlineData("{\"provider\":\"google\"}", "Gemini", "google")]
    [InlineData("{\"provider\":\"xai\"}", "Grok", "xai")]
    [InlineData("{\"provider\":\"unrecognized\"}", "Crew member", "")]
    public void Starts_use_only_recorded_provider_evidence_when_no_attempt_actor_is_available(string reference, string speaker, string provider)
    {
        var snapshot = CrewSnapshot();
        AddEvent(snapshot, CrewEvent("e", type: "SUBTASK_STARTED", summary: "Opus started a step; Grok is now assigned.", reference: reference));
        var entry = SingleCrew(snapshot);
        Assert.Equal((speaker, provider), (entry.Speaker, entry.Provider));
        Assert.Equal("Opus started a step; Grok is now assigned.", entry.Text);
    }

    [Theory]
    [InlineData("opus", "", "Opus 5.5", "claude")]
    [InlineData("grok", "", "Grok 4.7", "grok")]
    [InlineData("retired-model", "claude", "retired-model", "claude")]
    [InlineData("retired-model", "", "retired-model", "")]
    [InlineData("opus", "unknown-provider", "Opus 5.5", "")]
    public void Result_identity_survives_absent_roster_entries_without_guessing_a_provider(string model, string provider, string speaker, string expectedProvider)
    {
        var snapshot = CrewSnapshot();
        snapshot["execution"]!["results"]!.AsArray().Add(new JsonObject { ["resultId"] = "r", ["assignedModelId"] = model, ["provider"] = provider });
        AddEvent(snapshot, CrewEvent("e", reference: """{"resultId":"r"}"""));
        var entry = SingleCrew(snapshot);
        Assert.Equal((speaker, expectedProvider), (entry.Speaker, entry.Provider));
    }

    [Fact]
    public void Starts_link_to_the_saved_attempt_result_before_dispatch_and_retry_with_the_new_attempt()
    {
        var snapshot = CrewSnapshot();
        AddResult(snapshot, """{"resultId":"old","attemptId":"a1","megaTaskId":"m","assignedModelId":"opus","provider":"claude"}""");
        snapshot["projects"]![0]!["dispatch"]!.AsArray().Add(JsonNode.Parse("""{"attemptId":"a1","modelId":"grok","provider":"grok"}"""));
        snapshot["projects"]![0]!["dispatch"]!.AsArray().Add(JsonNode.Parse("""{"attemptId":"a2","modelId":"grok","provider":"grok"}"""));
        AddEvent(snapshot, CrewEvent("start1", "SUBTASK_STARTED", "First attempt", reference: """{"attemptId":"a1","megaTaskId":"m"}"""));
        AddEvent(snapshot, CrewEvent("reassign", "SUBTASK_REASSIGNED", "Retrying with a new model", reference: """{"resultId":"old","megaTaskId":"m"}"""));
        AddEvent(snapshot, CrewEvent("start2", "SUBTASK_STARTED", "Second attempt", reference: """{"attemptId":"a2","megaTaskId":"m"}"""));

        var group = Assert.IsType<CrewGroupItem>(Assert.Single(ChatViews.Thread(snapshot, "p", Label)));
        Assert.Equal(new[] { "Opus 5.5", "Opus 5.5", "Grok 4.7" }, group.Entries.Select(e => e.Speaker));
        Assert.Equal(new[] { "claude", "claude", "grok" }, group.Entries.Select(e => e.Provider));
    }

    [Theory]
    [InlineData("retired", "Saved label", "retired")]
    [InlineData("", "Saved label", "Saved label")]
    [InlineData("", "", "Gemini")]
    public void Dispatch_requires_the_exact_attempt_and_supports_recorded_labels(string model, string label, string expectedSpeaker)
    {
        var snapshot = CrewSnapshot();
        snapshot["projects"]![0]!["dispatch"]!.AsArray().Add(new JsonObject { ["attemptId"] = "a", ["modelId"] = model, ["label"] = label, ["provider"] = "antigravity" });
        AddEvent(snapshot, CrewEvent("e", "SUBTASK_STARTED", reference: """{"resultId":"missing","attemptId":"a"}"""));
        var entry = SingleCrew(snapshot);
        Assert.Equal((expectedSpeaker, "antigravity"), (entry.Speaker, entry.Provider));
    }

    [Theory]
    [InlineData("{\"megaTaskId\":\"other\"}")]
    [InlineData("{\"projectId\":\"q\"}")]
    [InlineData("{\"megaTaskId\":\"m\",\"subTaskId\":\"other-step\"}")]
    public void Result_links_cannot_borrow_actors_from_another_project_or_job(string mismatch)
    {
        var snapshot = CrewSnapshot();
        snapshot["execution"]!["megaTasks"]!.AsArray().Add(JsonNode.Parse("""{"id":"other","projectId":"q"}"""));
        var result = JsonNode.Parse("""{"resultId":"r","attemptId":"a","assignedModelId":"opus","provider":"claude"}""")!.AsObject();
        foreach (var field in JsonNode.Parse(mismatch)!.AsObject()) result[field.Key] = field.Value?.DeepClone();
        snapshot["execution"]!["results"]!.AsArray().Add(result);
        AddEvent(snapshot, CrewEvent("e", reference: """{"resultId":"r","attemptId":"a","megaTaskId":"m","subTaskId":"s"}"""));
        Assert.Equal(("Crew member", ""), (SingleCrew(snapshot).Speaker, SingleCrew(snapshot).Provider));
    }

    [Fact]
    public void Matching_ids_resolve_the_scoped_record_even_when_another_project_uses_the_same_ids()
    {
        var snapshot = CrewSnapshot();
        snapshot["execution"]!["megaTasks"]!.AsArray().Add(JsonNode.Parse("""{"id":"other","projectId":"q"}"""));
        AddResult(snapshot, """{"resultId":"r","megaTaskId":"other","assignedModelId":"grok","provider":"grok"}""");
        AddResult(snapshot, """{"resultId":"r","megaTaskId":"m","assignedModelId":"opus","provider":"claude"}""");
        AddEvent(snapshot, CrewEvent("e", reference: """{"resultId":"r","megaTaskId":"m"}"""));
        Assert.Equal("Opus 5.5", SingleCrew(snapshot).Speaker);
    }

    [Theory]
    [InlineData(false, "Opus 5.5", "claude")]
    [InlineData(true, "Crew member", "")]
    public void Duplicate_result_records_are_safe_but_conflicting_actors_are_neutral(bool conflict, string speaker, string provider)
    {
        var snapshot = CrewSnapshot();
        AddResult(snapshot, """{"resultId":"r","assignedModelId":"opus","provider":"claude"}""");
        AddResult(snapshot, conflict ? """{"resultId":"r","assignedModelId":"grok","provider":"grok"}""" : """{"resultId":"r","assignedModelId":"opus","provider":" CLAUDE "}""");
        AddEvent(snapshot, CrewEvent("e", reference: """{"resultId":"r"}"""));
        var entry = SingleCrew(snapshot);
        Assert.Equal((speaker, provider), (entry.Speaker, entry.Provider));
    }

    [Fact]
    public void Crew_counts_collapse_only_consecutive_equal_presentations_and_preserve_recorded_occurrences()
    {
        var snapshot = CrewSnapshot();
        var duplicate = CrewEvent("first", summary: "Same summary", reference: """{"provider":"codex"}""");
        AddEvent(snapshot, duplicate);
        AddEvent(snapshot, duplicate.DeepClone().AsObject());
        AddEvent(snapshot, CrewEvent("second", summary: "Same summary", at: "2026-11-12T10:01:00Z", reference: """{"provider":"codex"}"""));
        AddEvent(snapshot, CrewEvent("third", summary: "Same summary", reference: """{"provider":"claude"}""", at: "2026-11-12T10:02:00Z"));
        AddEvent(snapshot, CrewEvent("fourth", "SUBTASK_FAILED", "Same summary", "2026-11-12T10:03:00Z", """{"provider":"codex"}"""));
        AddEvent(snapshot, CrewEvent("fifth", summary: "Same summary", at: "2026-11-12T10:04:00Z", reference: """{"provider":"codex"}"""));

        var group = Assert.IsType<CrewGroupItem>(Assert.Single(ChatViews.Thread(snapshot, "p", Label)));

        Assert.Equal(4, group.Entries.Count);
        Assert.Equal(6, group.Entries.Sum(e => e.Count));
        Assert.Equal(new[] { 3, 1, 1, 1 }, group.Entries.Select(e => e.Count));
        Assert.Equal("first", group.Entries[0].EventId);
        Assert.Equal(DateTimeOffset.Parse("2026-11-12T10:01:00Z"), group.Entries[0].At);
        Assert.Equal(group.Entries[0].At, group.At);
        Assert.Equal("crew:p:first", group.GroupKey);
    }

    [Fact]
    public void Lead_asks_and_operational_notices_break_groups_even_when_summaries_repeat()
    {
        var snapshot = CrewSnapshot();
        AddEvent(snapshot, CrewEvent("before", at: "2026-11-12T10:00:00Z"));
        snapshot["asks"]!.AsArray().Add(JsonNode.Parse("""
            {"projectId":"p","at":"2026-11-12T10:01:00Z","question":"Can you explain?","answer":"Recorded answer",
             "orchestratorId":"opus","diagnostic":{"code":"AUTH"},"thinking":"Read the result","toolRequest":"browser","ms":3200}
            """));
        AddEvent(snapshot, CrewEvent("between", at: "2026-11-12T10:02:00Z"));
        AddEvent(snapshot, CrewEvent("notice", "QUOTA_STOPPED", "Quota notice", "2026-11-12T10:03:00Z"));
        AddEvent(snapshot, CrewEvent("after", at: "2026-11-12T10:04:00Z"));

        var thread = ChatViews.Thread(snapshot, "p", Label);
        Assert.Equal(new[] { typeof(CrewGroupItem), typeof(AskItem), typeof(CrewGroupItem), typeof(EventItem), typeof(CrewGroupItem) }, thread.Select(i => i.GetType()));
        Assert.All(thread.OfType<CrewGroupItem>(), g => Assert.Equal(1, Assert.Single(g.Entries).Count));
        var ask = Assert.IsType<AskItem>(thread[1]);
        Assert.Equal(("Can you explain?", "Recorded answer", "Opus 5.5", "opus", true, "Read the result", "browser", "3 s"),
            (ask.Question, ask.Answer, ask.Who, ask.ModelId, ask.Failed, ask.Thinking, ask.ToolRequest, ask.Elapsed));
        Assert.Equal("Quota notice", Assert.IsType<EventItem>(thread[3]).Text);
    }

    [Theory]
    [InlineData("LEAD_SWITCHED")]
    [InlineData("PLAN_REVISION")]
    [InlineData("MEGATASK_COMPLETED")]
    [InlineData("CHECKPOINT_WAITING")]
    [InlineData("GOAL_REACHED")]
    [InlineData("AUTONOMY_STOPPED")]
    [InlineData("PREFIX_SUBTASK_STARTED")]
    public void Every_visible_unsupported_event_stays_a_notice_and_separates_crew_activity(string type)
    {
        var snapshot = CrewSnapshot();
        AddEvent(snapshot, CrewEvent("before", summary: "Before"));
        AddEvent(snapshot, CrewEvent("notice", type, "Operational notice"));
        AddEvent(snapshot, CrewEvent("after", summary: "After"));
        var thread = ChatViews.Thread(snapshot, "p", Label);
        Assert.Equal(3, thread.Count);
        Assert.IsType<CrewGroupItem>(thread[0]);
        Assert.IsType<EventItem>(thread[1]);
        Assert.IsType<CrewGroupItem>(thread[2]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Groups_do_not_cross_the_finished_work_boundary_from_either_snapshot_location(bool onRow)
    {
        var snapshot = CrewSnapshot();
        var mega = JsonNode.Parse("""{"id":"m","projectId":"p","status":"COMPLETE","completedAt":"2026-11-12T10:01:00Z"}""")!;
        if (onRow) snapshot["projects"]![0]!["megaTask"] = mega;
        else snapshot["execution"]!["megaTasks"]![0] = mega;
        AddEvent(snapshot, CrewEvent("before", summary: "Before", at: "2026-11-12T10:00:00Z"));
        AddEvent(snapshot, CrewEvent("equal", summary: "At completion", at: "2026-11-12T10:01:00Z"));
        AddEvent(snapshot, CrewEvent("after", summary: "After", at: "2026-11-12T10:02:00Z"));
        var groups = ChatViews.Thread(snapshot, "p", Label).Cast<CrewGroupItem>().ToArray();
        Assert.Equal(2, groups.Length);
        Assert.Equal(new[] { "before", "equal" }, groups[0].Entries.Select(e => e.EventId));
        Assert.Equal("after", Assert.Single(groups[1].Entries).EventId);
    }

    [Theory]
    [InlineData("COMPLETE", "not a date")]
    [InlineData("RUNNING", "2026-11-12T10:01:00Z")]
    public void Invalid_or_unfinished_completion_dates_do_not_add_a_finished_work_boundary(string status, string completedAt)
    {
        var snapshot = CrewSnapshot();
        snapshot["projects"]![0]!["megaTask"] = new JsonObject { ["status"] = status, ["completedAt"] = completedAt };
        AddEvent(snapshot, CrewEvent("before", summary: "Before"));
        AddEvent(snapshot, CrewEvent("after", summary: "After", at: "2026-11-12T10:02:00Z"));
        Assert.Equal(2, Assert.IsType<CrewGroupItem>(Assert.Single(ChatViews.Thread(snapshot, "p", Label))).Entries.Count);
    }

    [Fact]
    public void Ordering_is_chronological_with_stable_ask_and_timeline_ties_and_invalid_dates_first()
    {
        var snapshot = CrewSnapshot();
        snapshot["asks"]!.AsArray().Add(JsonNode.Parse("""{"projectId":"p","question":"Invalid ask","at":"invalid"}"""));
        snapshot["asks"]!.AsArray().Add(JsonNode.Parse("""{"projectId":"p","question":"Tie one","at":"2026-11-12T10:00:00Z"}"""));
        snapshot["asks"]!.AsArray().Add(JsonNode.Parse("""{"projectId":"p","question":"Tie two","at":"2026-11-12T10:00:00Z"}"""));
        AddEvent(snapshot, CrewEvent("late", summary: "Last", at: "2026-11-12T10:03:00Z"));
        AddEvent(snapshot, CrewEvent("tie1", summary: "Tie one"));
        AddEvent(snapshot, CrewEvent("invalid1", summary: "Invalid one", at: "invalid"));
        AddEvent(snapshot, CrewEvent("tie2", summary: "Tie two"));
        AddEvent(snapshot, CrewEvent("invalid2", summary: "Invalid two", at: ""));
        var thread = ChatViews.Thread(snapshot, "p", Label);
        Assert.Equal("Invalid ask", Assert.IsType<AskItem>(thread[0]).Question);
        var invalid = Assert.IsType<CrewGroupItem>(thread[1]);
        Assert.Equal(DateTimeOffset.MinValue, invalid.At);
        Assert.Equal(new[] { "invalid1", "invalid2" }, invalid.Entries.Select(e => e.EventId));
        Assert.Equal("Tie one", Assert.IsType<AskItem>(thread[2]).Question);
        Assert.Equal("Tie two", Assert.IsType<AskItem>(thread[3]).Question);
        var valid = Assert.IsType<CrewGroupItem>(thread[4]);
        Assert.Equal(new[] { "tie1", "tie2", "late" }, valid.Entries.Select(e => e.EventId));
        Assert.Equal(thread.Select(i => i.At).OrderBy(at => at), thread.Select(i => i.At));
    }

    [Theory]
    [InlineData("anchor")]
    [InlineData("")]
    public void Group_keys_are_project_scoped_and_stay_anchored_when_repeated_activity_is_appended(string eventId)
    {
        var snapshot = CrewSnapshot();
        AddEvent(snapshot, CrewEvent(eventId));
        AddEvent(snapshot, CrewEvent(eventId, project: "q"));
        var first = Assert.IsType<CrewGroupItem>(Assert.Single(ChatViews.Thread(snapshot, "p", Label)));
        var other = Assert.IsType<CrewGroupItem>(Assert.Single(ChatViews.Thread(snapshot, "q", Label)));
        Assert.NotEqual(first.GroupKey, other.GroupKey);
        var expected = eventId.Length > 0 ? "crew:p:anchor" : $"crew:p:{first.At.ToUnixTimeMilliseconds()}:SUBTASK_COMPLETED:0";
        Assert.Equal(expected, first.GroupKey);
        AddEvent(snapshot, CrewEvent("append", at: "2026-11-12T10:02:00Z"));
        var appended = Assert.IsType<CrewGroupItem>(Assert.Single(ChatViews.Thread(snapshot, "p", Label)));
        Assert.Equal(first.GroupKey, appended.GroupKey);
        Assert.Equal(2, Assert.Single(appended.Entries).Count);
        Assert.Equal(1, Assert.Single(first.Entries).Count);
    }

    [Fact]
    public void The_last_sixty_visible_project_events_are_selected_before_sorting_or_collapsing()
    {
        var snapshot = CrewSnapshot();
        for (var index = 0; index < 65; index++)
            AddEvent(snapshot, CrewEvent(index.ToString(), summary: "Repeated work"));
        // Neither another project's events nor hidden heartbeat events consume this project's window.
        for (var index = 0; index < 65; index++)
        {
            AddEvent(snapshot, CrewEvent("other", project: "q"));
            AddEvent(snapshot, CrewEvent("heartbeat", "WORKER_HEARTBEAT"));
        }
        snapshot["asks"]!.AsArray().Add(JsonNode.Parse("""{"projectId":"p","question":"Older ask","at":"2026-01-01T00:00:00Z"}"""));
        var thread = ChatViews.Thread(snapshot, "p", Label);
        Assert.IsType<AskItem>(thread[0]);
        var group = Assert.IsType<CrewGroupItem>(thread[1]);
        Assert.Equal(60, Assert.Single(group.Entries).Count);
        Assert.Equal("5", group.Entries[0].EventId);
        Assert.Equal("crew:p:5", group.GroupKey);
    }

    [Fact]
    public void Idless_keys_use_the_original_timeline_index_including_hidden_foreign_and_malformed_records()
    {
        var snapshot = CrewSnapshot();
        snapshot["execution"]!["timeline"]!.AsArray().Add(null);
        AddEvent(snapshot, CrewEvent("hidden", "WORKER_HEARTBEAT"));
        AddEvent(snapshot, CrewEvent("foreign", project: "q"));
        AddEvent(snapshot, CrewEvent("", at: "invalid"));
        var group = Assert.IsType<CrewGroupItem>(Assert.Single(ChatViews.Thread(snapshot, "p", Label)));
        Assert.Equal($"crew:p:{DateTimeOffset.MinValue.ToUnixTimeMilliseconds()}:SUBTASK_COMPLETED:3", group.GroupKey);
    }

    [Fact]
    public void Attempt_dispatch_cannot_borrow_a_matching_id_from_another_project_or_another_job()
    {
        var snapshot = CrewSnapshot();
        snapshot["projects"]!.AsArray().Add(JsonNode.Parse("""{"id":"q","dispatch":[{"attemptId":"a","modelId":"opus","provider":"claude"}]}"""));
        snapshot["projects"]![0]!["dispatch"]!.AsArray().Add(JsonNode.Parse("""{"attemptId":"a","megaTaskId":"wrong-job","modelId":"grok","provider":"grok"}"""));
        AddEvent(snapshot, CrewEvent("e", "SUBTASK_STARTED", reference: """{"attemptId":"a","megaTaskId":"m"}"""));
        var entry = SingleCrew(snapshot);
        Assert.Equal(("Crew member", ""), (entry.Speaker, entry.Provider));
    }

    [Fact]
    public void A_reference_to_another_projects_job_cannot_authorize_an_unscoped_result()
    {
        var snapshot = CrewSnapshot();
        snapshot["execution"]!["megaTasks"]!.AsArray().Add(JsonNode.Parse("""{"id":"other","projectId":"q"}"""));
        AddResult(snapshot, """{"resultId":"r","assignedModelId":"opus","provider":"claude"}""");
        AddEvent(snapshot, CrewEvent("e", reference: """{"resultId":"r","megaTaskId":"other"}"""));
        var entry = SingleCrew(snapshot);
        Assert.Equal(("Crew member", ""), (entry.Speaker, entry.Provider));
    }

    [Fact]
    public void A_known_foreign_job_is_rejected_even_without_any_jobs_for_the_requested_project()
    {
        var snapshot = CrewSnapshot();
        snapshot["execution"]!["megaTasks"]![0]!["projectId"] = "q";
        AddResult(snapshot, """{"resultId":"r","megaTaskId":"m","assignedModelId":"opus","provider":"claude"}""");
        AddEvent(snapshot, CrewEvent("e", reference: """{"resultId":"r"}"""));
        Assert.Equal("Crew member", SingleCrew(snapshot).Speaker);
    }

    [Fact]
    public void Catalog_provider_labels_are_supported_without_inventing_a_model()
    {
        var snapshot = CrewSnapshot();
        snapshot["providers"] = JsonNode.Parse("""[{"id":"custom","label":"Recorded provider"}]""");
        AddEvent(snapshot, CrewEvent("e", "SUBTASK_STARTED", reference: """{"provider":" CUSTOM "}"""));
        var entry = SingleCrew(snapshot);
        Assert.Equal(("Recorded provider", "custom"), (entry.Speaker, entry.Provider));
    }

    [Fact]
    public void Conflicting_dispatch_actor_records_are_neutral_in_either_record_order()
    {
        var snapshot = CrewSnapshot();
        var dispatch = snapshot["projects"]![0]!["dispatch"]!.AsArray();
        dispatch.Add(JsonNode.Parse("""{"attemptId":"a","modelId":"opus","provider":"claude"}"""));
        dispatch.Add(JsonNode.Parse("""{"attemptId":"a","modelId":"grok","provider":"grok"}"""));
        AddEvent(snapshot, CrewEvent("e", "SUBTASK_STARTED", reference: """{"attemptId":"a","provider":"codex"}"""));
        Assert.Equal(("Crew member", ""), (SingleCrew(snapshot).Speaker, SingleCrew(snapshot).Provider));
        var first = dispatch[0];
        dispatch.RemoveAt(0);
        dispatch.Add(first);
        Assert.Equal(("Crew member", ""), (SingleCrew(snapshot).Speaker, SingleCrew(snapshot).Provider));
    }

    [Fact]
    public void Empty_recorded_summaries_add_no_dialogue_but_operational_boundaries_still_separate_activity()
    {
        var snapshot = CrewSnapshot();
        AddEvent(snapshot, CrewEvent("empty", summary: "  "));
        Assert.Empty(ChatViews.Thread(snapshot, "p", Label));
        AddEvent(snapshot, CrewEvent("before", summary: "Before"));
        AddEvent(snapshot, CrewEvent("notice", "MEGATASK_COMPLETED", ""));
        AddEvent(snapshot, CrewEvent("after", summary: "After"));
        var groups = ChatViews.Thread(snapshot, "p", Label).Cast<CrewGroupItem>().ToArray();
        Assert.Equal(2, groups.Length);
        Assert.Equal("Before", Assert.Single(groups[0].Entries).Text);
        Assert.Equal("After", Assert.Single(groups[1].Entries).Text);
    }

    [Fact]
    public void Existing_operational_notice_collapsing_and_latest_news_stay_unchanged()
    {
        var snapshot = CrewSnapshot();
        AddEvent(snapshot, CrewEvent("first", "GOAL_REACHED", "Goal reached", "2026-11-12T10:00:00Z"));
        AddEvent(snapshot, CrewEvent("second", "GOAL_REACHED", "Goal reached", "2026-11-12T10:01:00Z"));
        var notice = Assert.IsType<EventItem>(Assert.Single(ChatViews.Thread(snapshot, "p", Label)));
        Assert.Equal(("good", "Goal reached", 2), (notice.Kind, notice.Text, notice.Count));
        Assert.Equal(DateTimeOffset.Parse("2026-11-12T10:01:00Z"), notice.At);
        Assert.Equal(notice.At, ChatViews.LastNews(snapshot, "p"));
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

    [Fact]
    public void A_saved_result_takes_precedence_over_a_matching_attempt_and_reference_provider()
    {
        var snapshot = CrewSnapshot();
        AddResult(snapshot, """{"resultId":"r","assignedModelId":"opus","provider":"claude"}""");
        AddResult(snapshot, """{"resultId":"other-result","attemptId":"a","assignedModelId":"grok","provider":"grok"}""");
        AddEvent(snapshot, CrewEvent("e", reference: """{"resultId":"r","attemptId":"a","provider":"codex"}"""));

        var entry = SingleCrew(snapshot);
        Assert.Equal(("Opus 5.5", "claude"), (entry.Speaker, entry.Provider));
    }

    [Theory]
    [InlineData(" ClAuDe ", "claude")]
    [InlineData("   ", "grok")]
    public void Historical_identity_normalizes_whitespace_and_prefers_the_recorded_provider(string provider, string expectedProvider)
    {
        var snapshot = CrewSnapshot();
        snapshot["models"]!.AsArray().Add(JsonNode.Parse("""{"id":"retired-worker","providerId":"  ","provider":" Grok "}"""));
        snapshot["execution"]!["results"]!.AsArray().Add(new JsonObject
        {
            ["resultId"] = "r", ["assignedModelId"] = " retired-worker ", ["provider"] = provider
        });
        AddEvent(snapshot, CrewEvent("e", reference: """{"resultId":"r","provider":"codex"}"""));

        var thread = ChatViews.Thread(snapshot, "p", id => id == "retired-worker" ? " \t " : "");
        var entry = Assert.Single(Assert.IsType<CrewGroupItem>(Assert.Single(thread)).Entries);
        Assert.Equal(("retired-worker", expectedProvider), (entry.Speaker, entry.Provider));
    }

    [Fact]
    public void Whitespace_fields_fall_back_to_recorded_model_provider_or_neutral_crew_member()
    {
        var snapshot = CrewSnapshot();
        snapshot["providers"] = JsonNode.Parse("""[{"id":"custom","label":"   "}]""")!;
        AddResult(snapshot, """{"resultId":"r-ws","megaTaskId":"m","assignedModelId":"opus","provider":"   "}""");
        snapshot["projects"]![0]!["dispatch"]!.AsArray().Add(JsonNode.Parse("""{"attemptId":"a-ws","megaTaskId":"m","modelId":"   ","label":"   ","provider":"antigravity"}""")!);
        AddEvent(snapshot, CrewEvent("e1", reference: """{"resultId":"r-ws","megaTaskId":"m"}"""));
        AddEvent(snapshot, CrewEvent("e2", "SUBTASK_STARTED", reference: """{"attemptId":"a-ws","megaTaskId":"m"}"""));
        AddEvent(snapshot, CrewEvent("e3", "SUBTASK_STARTED", reference: """{"provider":"custom"}"""));

        var group = Assert.IsType<CrewGroupItem>(Assert.Single(ChatViews.Thread(snapshot, "p", Label)));
        Assert.Equal([("Opus 5.5", "claude"), ("Gemini", "antigravity"), ("Crew member", "")],
            group.Entries.Select(e => (e.Speaker, e.Provider)));
    }

    [Fact]
    public void Foreign_malformed_megatask_without_id_does_not_block_unscoped_results()
    {
        var snapshot = CrewSnapshot();
        snapshot["execution"]!["megaTasks"] = JsonNode.Parse("""[{"projectId":"q"}]""")!;
        AddResult(snapshot, """{"resultId":"r","assignedModelId":"opus","provider":"claude"}""");
        AddEvent(snapshot, CrewEvent("e", reference: """{"resultId":"r"}"""));
        var entry = SingleCrew(snapshot);
        Assert.Equal(("Opus 5.5", "claude"), (entry.Speaker, entry.Provider));
    }

    [Fact]
    public void Idless_group_keys_stay_stable_when_the_sixty_event_window_advances()
    {
        var snapshot = CrewSnapshot();
        for (var i = 0; i < 58; i++)
            AddEvent(snapshot, CrewEvent($"old-{i}", summary: "Older work", at: "2026-11-12T09:00:00Z"));
        AddEvent(snapshot, CrewEvent("notice", "MEGATASK_APPROVED", "Approved work", "2026-11-12T10:00:00Z"));
        AddEvent(snapshot, CrewEvent("", summary: "Recent work", at: "2026-11-12T10:01:00Z"));

        var before = ChatViews.Thread(snapshot, "p", Label).OfType<CrewGroupItem>().Last();
        Assert.Equal($"crew:p:{DateTimeOffset.Parse("2026-11-12T10:01:00Z").ToUnixTimeMilliseconds()}:SUBTASK_COMPLETED:59", before.GroupKey);

        AddEvent(snapshot, CrewEvent("", summary: "Recent work", at: "2026-11-12T10:02:00Z"));
        var after = ChatViews.Thread(snapshot, "p", Label).OfType<CrewGroupItem>().Last();
        Assert.Equal(before.GroupKey, after.GroupKey);
        Assert.Equal(2, Assert.Single(after.Entries).Count);
    }

    [Fact]
    public void Equal_timestamp_orders_ask_before_crew_group_and_localizes_neutral_blocked_fallback()
    {
        var previous = Strings.CurrentLanguage;
        try
        {
            Strings.CurrentLanguage = "it";
            var snapshot = CrewSnapshot();
            snapshot["asks"]!.AsArray().Add(JsonNode.Parse("""{"projectId":"p","at":"2026-11-12T10:00:00Z","question":"Stato?","answer":"In corso.","orchestratorId":"grok"}"""));
            AddEvent(snapshot, CrewEvent("e1", "SUBTASK_BLOCKED", "Passo bloccato", "2026-11-12T10:00:00Z"));
            AddEvent(snapshot, CrewEvent("e2", "SUBTASK_COMPLETED", "Fatto", "2026-11-12T10:00:00Z"));

            var thread = ChatViews.Thread(snapshot, "p", Label);
            Assert.Equal([typeof(AskItem), typeof(CrewGroupItem)], thread.Select(i => i.GetType()));
            var group = Assert.IsType<CrewGroupItem>(thread[1]);
            Assert.Equal(("Membro della squadra", "", "bad"), (group.Entries[0].Speaker, group.Entries[0].Provider, group.Entries[0].Kind));
            Assert.Equal(2, group.Entries.Count);
        }
        finally { Strings.CurrentLanguage = previous; }
    }

    [Theory]
    [InlineData("chatgpt", "ChatGPT", "chatgpt")]
    [InlineData("claude code", "Claude", "claude code")]
    [InlineData("gemini", "Gemini", "gemini")]
    [InlineData("claude", "Claude", "claude")]
    [InlineData("grok", "Grok", "grok")]
    [InlineData("api", "Crew member", "api")]
    public void Provider_aliases_and_api_provider_resolve_without_a_model_entry(string rawProvider, string expectedSpeaker, string expectedProvider)
    {
        var snapshot = CrewSnapshot();
        AddEvent(snapshot, CrewEvent("e", "SUBTASK_STARTED", reference: $$"""{"provider":"{{rawProvider}}"}"""));
        var entry = SingleCrew(snapshot);
        Assert.Equal((expectedSpeaker, expectedProvider), (entry.Speaker, entry.Provider));
    }

    [Fact]
    public void Multiple_completed_megatasks_split_groups_at_every_completion_boundary()
    {
        var snapshot = CrewSnapshot();
        snapshot["execution"]!["megaTasks"] = JsonNode.Parse("""
            [{"id":"m1","projectId":"p","status":"COMPLETE","completedAt":"2026-11-12T10:01:00Z"},
             {"id":"m2","projectId":"p","status":"COMPLETE","completedAt":"2026-11-12T10:03:00Z"}]
            """)!;
        AddEvent(snapshot, CrewEvent("e0", summary: "Step 0", at: "2026-11-12T10:00:00Z"));
        AddEvent(snapshot, CrewEvent("e1", summary: "Step 1", at: "2026-11-12T10:01:00Z"));
        AddEvent(snapshot, CrewEvent("e2", summary: "Step 2", at: "2026-11-12T10:02:00Z"));
        AddEvent(snapshot, CrewEvent("e3", summary: "Step 3", at: "2026-11-12T10:03:00Z"));
        AddEvent(snapshot, CrewEvent("e4", summary: "Step 4", at: "2026-11-12T10:04:00Z"));

        var groups = ChatViews.Thread(snapshot, "p", Label).Cast<CrewGroupItem>().ToArray();
        Assert.Equal(3, groups.Length);
        Assert.Equal(new[] { "e0", "e1" }, groups[0].Entries.Select(e => e.EventId));
        Assert.Equal(new[] { "e2", "e3" }, groups[1].Entries.Select(e => e.EventId));
        Assert.Equal(new[] { "e4" }, groups[2].Entries.Select(e => e.EventId));
    }

    [Fact]
    public void Whitespace_only_event_ids_use_the_idless_group_key_anchor()
    {
        var snapshot = CrewSnapshot();
        var at = "2026-11-12T10:00:00Z";
        var ms = DateTimeOffset.Parse(at).ToUnixTimeMilliseconds();
        AddEvent(snapshot, CrewEvent("   ", summary: "First work", at: at));
        AddEvent(snapshot, CrewEvent("notice", "QUOTA_STOPPED", "Quota notice", "2026-11-12T10:01:00Z"));
        AddEvent(snapshot, CrewEvent("\t", summary: "Second work", at: "2026-11-12T10:02:00Z"));

        var groups = ChatViews.Thread(snapshot, "p", Label).OfType<CrewGroupItem>().ToArray();
        Assert.Equal(2, groups.Length);
        Assert.Equal("", groups[0].Entries[0].EventId);
        Assert.Equal("", groups[1].Entries[0].EventId);
        Assert.Equal($"crew:p:{ms}:SUBTASK_COMPLETED:0", groups[0].GroupKey);
        Assert.Equal($"crew:p:{DateTimeOffset.Parse("2026-11-12T10:02:00Z").ToUnixTimeMilliseconds()}:SUBTASK_COMPLETED:2", groups[1].GroupKey);
        Assert.NotEqual(groups[0].GroupKey, groups[1].GroupKey);
    }

    [Fact]
    public void Whitespace_only_scope_and_link_ids_are_treated_as_absent_in_actor_resolution()
    {
        var snapshot = CrewSnapshot();
        snapshot["execution"]!["megaTasks"]!.AsArray().Add(JsonNode.Parse("""{"id":"   ","projectId":"q"}""")!);
        snapshot["execution"]!["megaTasks"]!.AsArray().Add(JsonNode.Parse("""{"id":"m-blank-owner","projectId":"   "}""")!);
        AddResult(snapshot, """{"resultId":"   ","attemptId":"other","assignedModelId":"grok","provider":"grok"}""");
        AddResult(snapshot, """{"resultId":"r1","attemptId":"a1","projectId":"   ","megaTaskId":"m","subTaskId":"s","assignedModelId":"opus","provider":"claude"}""");
        snapshot["projects"]![0]!["dispatch"]!.AsArray().Add(JsonNode.Parse("""{"attemptId":"   ","modelId":"grok","provider":"grok"}""")!);
        AddEvent(snapshot, CrewEvent("e1", "SUBTASK_COMPLETED", "First", reference: """{"resultId":"   ","attemptId":"a1","megaTaskId":"   ","subTaskId":"   "}"""));
        AddEvent(snapshot, CrewEvent("e2", "SUBTASK_STARTED", "Second", reference: """{"attemptId":"   ","provider":"codex"}"""));
        AddResult(snapshot, """{"resultId":"r2","megaTaskId":"   ","subTaskId":"   ","assignedModelId":"opus","provider":"claude"}""");
        AddEvent(snapshot, CrewEvent("e3", "SUBTASK_COMPLETED", "Third", reference: """{"resultId":"r2","megaTaskId":"m","subTaskId":"s"}"""));

        var group = Assert.IsType<CrewGroupItem>(Assert.Single(ChatViews.Thread(snapshot, "p", Label)));
        Assert.Equal(
            [("Opus 5.5", "claude"), ("ChatGPT", "codex"), ("Opus 5.5", "claude")],
            group.Entries.Select(e => (e.Speaker, e.Provider)));

        var unownedJobSnapshot = CrewSnapshot();
        unownedJobSnapshot["execution"]!["megaTasks"] = JsonNode.Parse("""[{"id":"m-blank-owner","projectId":"   "}]""")!;
        AddResult(unownedJobSnapshot, """{"resultId":"r","megaTaskId":"m-blank-owner","assignedModelId":"opus","provider":"claude"}""");
        AddEvent(unownedJobSnapshot, CrewEvent("e4", "SUBTASK_COMPLETED", "Fourth", reference: """{"resultId":"r","megaTaskId":"m-blank-owner"}"""));
        Assert.Equal(("Opus 5.5", "claude"), (SingleCrew(unownedJobSnapshot).Speaker, SingleCrew(unownedJobSnapshot).Provider));
    }

    static JsonObject DecisionSnapshot(params JsonObject[] openDecisions) => new()
    {
        ["projects"] = new JsonArray(new JsonObject
        {
            ["id"] = "p",
            ["openDecisions"] = new JsonArray(openDecisions)
        }),
        ["asks"] = new JsonArray(),
        ["execution"] = new JsonObject
        {
            ["megaTasks"] = new JsonArray(new JsonObject { ["id"] = "m", ["projectId"] = "p" }),
            ["subTasks"] = new JsonArray(),
            ["results"] = new JsonArray(),
            ["timeline"] = new JsonArray()
        }
    };

    [Fact]
    public void Suggestion_only_decision_keeps_suggestion_separate_without_mutating_snapshot()
    {
        var snapshot = DecisionSnapshot(JsonNode.Parse("""
            {"id":"d1","projectId":"p","text":"Pick a database","suggestion":"Use SQLite","breaks":true,"at":"2026-11-12T10:05:00Z"}
            """)!.AsObject());
        var before = snapshot.ToJsonString();

        var item = Assert.IsType<DecisionThreadItem>(Assert.Single(ChatViews.Thread(snapshot, "p", Label)));

        Assert.Equal(("d1", "p", "Pick a database", "Use SQLite", true), (item.DecisionId, item.ProjectId, item.Text, item.Suggestion, item.Breaks));
        Assert.Equal(DateTimeOffset.Parse("2026-11-12T10:05:00Z"), item.At);
        Assert.Empty(item.Choices);
        Assert.Equal(before, snapshot.ToJsonString());
    }

    [Theory]
    [InlineData("yes-no")]
    [InlineData("BOOLEAN")]
    public void Recorded_yes_no_kind_does_not_create_recorded_choices(string kind)
    {
        var snapshot = DecisionSnapshot(new JsonObject
        {
            ["id"] = "d-yn",
            ["text"] = "Continue with migration?",
            ["kind"] = kind,
            ["suggestion"] = "yes",
            ["at"] = "2026-11-12T10:05:00Z"
        });

        var item = Assert.IsType<DecisionThreadItem>(Assert.Single(ChatViews.Thread(snapshot, "p", Label)));
        Assert.Empty(item.Choices);
    }

    [Theory]
    [InlineData("options")]
    [InlineData("choices")]
    public void Recorded_options_array_trims_deduplicates_and_outranks_kind_and_suggestion(string field)
    {
        var decision = new JsonObject
        {
            ["id"] = "d-opts",
            ["text"] = "Select deployment mode",
            ["kind"] = "yes-no",
            ["suggestion"] = "Fallback",
            [field] = new JsonArray("  Blue/Green  ", "", "   ", 42, "Canary", "Blue/Green", "Rolling")
        };
        var snapshot = DecisionSnapshot(decision);

        var item = Assert.IsType<DecisionThreadItem>(Assert.Single(ChatViews.Thread(snapshot, "p", Label)));
        Assert.Equal(new[] { "Blue/Green", "Canary", "Rolling" }, item.Choices);
    }

    [Fact]
    public void Recorded_yes_and_no_options_keep_recorded_pair()
    {
        var snapshot = DecisionSnapshot(JsonNode.Parse("""
            {"id":"d-pair","text":"Confirm","options":["Yes","No"]}
            """)!.AsObject());

        var item = Assert.IsType<DecisionThreadItem>(Assert.Single(ChatViews.Thread(snapshot, "p", Label)));
        Assert.Equal(new[] { "Yes", "No" }, item.Choices);
    }

    [Fact]
    public void Recorded_options_deduplicate_case_insensitively_and_preserve_first_spelling()
    {
        var snapshot = DecisionSnapshot(JsonNode.Parse("""
            {"id":"d-case","text":"Confirm","options":["yes","YES","no"],"suggestion":"yes"}
            """)!.AsObject());

        var item = Assert.IsType<DecisionThreadItem>(Assert.Single(ChatViews.Thread(snapshot, "p", Label)));
        Assert.Equal(new[] { "yes", "no" }, item.Choices);
        Assert.Equal("yes", item.Suggestion);
    }

    [Theory]
    [InlineData("Should we proceed? Answer yes or no.", "")]
    [InlineData("Choose: 1) Fast, 2) Safe — yes/no?", "no-progress")]
    public void Choices_are_never_inferred_from_decision_text_and_fall_back_to_empty(string prose, string kind)
    {
        var decision = new JsonObject { ["id"] = "d-prose", ["text"] = prose };
        if (kind.Length > 0) decision["kind"] = kind;
        var snapshot = DecisionSnapshot(decision);

        var item = Assert.IsType<DecisionThreadItem>(Assert.Single(ChatViews.Thread(snapshot, "p", Label)));
        Assert.Equal("", item.Suggestion);
        Assert.False(item.Breaks);
        Assert.Empty(item.Choices);
    }

    [Fact]
    public void Decisions_are_isolated_per_project_and_skip_empty_or_answered_rows()
    {
        var snapshot = DecisionSnapshot(
            new JsonObject { ["id"] = "", ["text"] = "Missing id" },
            new JsonObject { ["id"] = "   ", ["text"] = "Whitespace id" },
            new JsonObject { ["id"] = "no-text", ["text"] = "   " },
            new JsonObject { ["id"] = "foreign", ["projectId"] = "q", ["text"] = "Misplaced foreign decision" },
            new JsonObject { ["id"] = "blank-owner", ["projectId"] = "   ", ["text"] = "Whitespace foreign owner" },
            new JsonObject { ["id"] = "answered", ["text"] = "Already done", ["answer"] = "Use A" },
            new JsonObject { ["id"] = "p-open", ["projectId"] = "p", ["text"] = "Valid open decision" },
            new JsonObject { ["id"] = "p-blank-answer", ["text"] = "Inherited project with blank answer", ["answer"] = "   " });
        snapshot["projects"]!.AsArray().Add(new JsonObject
        {
            ["id"] = "q",
            ["openDecisions"] = new JsonArray(new JsonObject { ["id"] = "q-open", ["projectId"] = "q", ["text"] = "Other project decision" })
        });

        var pItems = ChatViews.Thread(snapshot, "p", Label).Cast<DecisionThreadItem>().ToArray();
        Assert.Equal(new[] { ("p-open", "p"), ("p-blank-answer", "p") }, pItems.Select(item => (item.DecisionId, item.ProjectId)));

        var qItem = Assert.IsType<DecisionThreadItem>(Assert.Single(ChatViews.Thread(snapshot, "q", Label)));
        Assert.Equal(("q-open", "q"), (qItem.DecisionId, qItem.ProjectId));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("\"bad\"")]
    [InlineData("[null, 42, {}, \"str\"]")]
    public void Missing_or_malformed_open_decisions_collections_are_ignored_safely(string rawCollection)
    {
        var snapshot = DecisionSnapshot();
        snapshot["projects"]![0]!["openDecisions"] = JsonNode.Parse(rawCollection);

        Assert.Empty(ChatViews.Thread(snapshot, "p", Label).OfType<DecisionThreadItem>());
    }

    [Fact]
    public void Open_decisions_order_with_asks_and_break_crew_groups()
    {
        var snapshot = DecisionSnapshot(JsonNode.Parse("""
            {"id":"d1","text":"Approve schema change?","suggestion":"Approve","breaks":true,"at":"2026-11-12T10:02:00Z"}
            """)!.AsObject());
        snapshot["asks"]!.AsArray().Add(JsonNode.Parse("""
            {"projectId":"p","at":"2026-11-12T10:00:00Z","question":"Start?","answer":"Starting.","orchestratorId":"opus"}
            """));
        AddEvent(snapshot, CrewEvent("before", summary: "First crew step", at: "2026-11-12T10:01:00Z"));
        AddEvent(snapshot, CrewEvent("after", summary: "Second crew step", at: "2026-11-12T10:03:00Z"));

        var thread = ChatViews.Thread(snapshot, "p", Label);

        Assert.Equal(new[] { typeof(AskItem), typeof(CrewGroupItem), typeof(DecisionThreadItem), typeof(CrewGroupItem) },
            thread.Select(i => i.GetType()));
        Assert.Equal("before", Assert.Single(Assert.IsType<CrewGroupItem>(thread[1]).Entries).EventId);
        Assert.Equal("d1", Assert.IsType<DecisionThreadItem>(thread[2]).DecisionId);
        Assert.Equal("after", Assert.Single(Assert.IsType<CrewGroupItem>(thread[3]).Entries).EventId);
    }

    [Fact]
    public void Missing_or_invalid_decision_timestamps_follow_dated_items_in_recorded_order()
    {
        var snapshot = DecisionSnapshot(
            new JsonObject { ["id"] = "dated", ["text"] = "Later decision", ["at"] = "2026-11-12T10:01:00Z" },
            new JsonObject { ["id"] = "missing", ["text"] = "Missing timestamp" },
            new JsonObject { ["id"] = "invalid", ["text"] = "Invalid timestamp", ["at"] = "not-a-timestamp" });
        snapshot["asks"]!.AsArray().Add(JsonNode.Parse("""
            {"projectId":"p","at":"invalid","question":"Invalid ask"}
            """));
        snapshot["asks"]!.AsArray().Add(JsonNode.Parse("""
            {"projectId":"p","at":"2026-11-12T10:00:00Z","question":"Hi","answer":"Hello"}
            """));

        var thread = ChatViews.Thread(snapshot, "p", Label);

        Assert.Equal(new[] { typeof(AskItem), typeof(AskItem), typeof(DecisionThreadItem), typeof(DecisionThreadItem), typeof(DecisionThreadItem) },
            thread.Select(i => i.GetType()));
        Assert.Equal("Invalid ask", Assert.IsType<AskItem>(thread[0]).Question);
        var dated = Assert.IsType<DecisionThreadItem>(thread[2]);
        var missing = Assert.IsType<DecisionThreadItem>(thread[3]);
        var invalid = Assert.IsType<DecisionThreadItem>(thread[4]);
        Assert.Equal(("missing", DateTimeOffset.MinValue), (missing.DecisionId, missing.At));
        Assert.Equal(("invalid", DateTimeOffset.MinValue), (invalid.DecisionId, invalid.At));
        Assert.Equal(("dated", DateTimeOffset.Parse("2026-11-12T10:01:00Z")), (dated.DecisionId, dated.At));
    }

    [Fact]
    public void Choices_fall_back_to_recorded_choices_when_options_have_no_strings()
    {
        var snapshot = DecisionSnapshot(JsonNode.Parse("""
            {"id":"d","text":"Choose yes or no, or something else","suggestion":"One, or two / three",
             "options":[null, 12, true, {}, "  "], "choices":[" Alpha ","Alpha","alpha",false," Beta "]}
            """)!.AsObject());
        var item = Assert.IsType<DecisionThreadItem>(Assert.Single(ChatViews.Thread(snapshot, "p", Label)));
        Assert.Equal("One, or two / three", item.Suggestion);
        Assert.Equal(new[] { "Alpha", "Beta" }, item.Choices);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("true")]
    [InlineData("42")]
    [InlineData("\"Fast or safe\"")]
    [InlineData("{}")]
    [InlineData("[]")]
    public void Malformed_or_empty_options_fall_back_to_recorded_choices_without_parsing_prose(string rawOptions)
    {
        var decision = new JsonObject
        {
            ["id"] = "fallback", ["text"] = "Choose Fast or Safe?", ["options"] = JsonNode.Parse(rawOptions),
            ["choices"] = new JsonArray(null, 12, true, new JsonObject(), new JsonArray("Nested"), " Alpha ", "Alpha", "alpha"),
            ["suggestion"] = "  One, or two / three  "
        };
        var snapshot = DecisionSnapshot(decision);
        var before = snapshot.ToJsonString();
        var item = Assert.Single(ChatViews.Thread(snapshot, "p", Label).OfType<DecisionThreadItem>());
        Assert.Equal(new[] { "Alpha" }, item.Choices);
        Assert.Equal("  One, or two / three  ", item.Suggestion);
        Assert.Equal(before, snapshot.ToJsonString());
    }

    [Fact]
    public void Cancelled_project_omits_stale_decisions_without_mutating_snapshot()
    {
        var snapshot = DecisionSnapshot(new JsonObject { ["id"] = "d", ["text"] = "Choose" });
        snapshot["projects"]![0]!["megaTask"] = new JsonObject { ["status"] = "CANCELLED" };
        var before = snapshot.ToJsonString();
        Assert.Empty(ChatViews.Thread(snapshot, "p", Label).OfType<ChatDecisionItem>());
        Assert.Equal(before, snapshot.ToJsonString());
    }

    [Fact]
    public void Usable_options_outrank_choices_and_whitespace_suggestion_is_absent()
    {
        var snapshot = DecisionSnapshot(new JsonObject
        {
            ["id"] = "priority", ["text"] = "Choose a mode", ["options"] = new JsonArray(" Recorded, or whole "),
            ["choices"] = new JsonArray("Ignored"), ["suggestion"] = "  \t "
        });
        var before = snapshot.ToJsonString();
        var item = Assert.Single(ChatViews.Thread(snapshot, "p", Label).OfType<DecisionThreadItem>());
        Assert.Equal(new[] { "Recorded, or whole" }, item.Choices);
        Assert.Empty(item.Suggestion);
        Assert.Equal("p", item.ProjectId);
        Assert.Equal(before, snapshot.ToJsonString());
    }

    [Fact]
    public void Equal_timestamps_preserve_ask_event_and_decision_order()
    {
        const string at = "2026-11-12T10:00:00Z";
        var snapshot = DecisionSnapshot(
            new JsonObject { ["id"] = "first", ["text"] = "First", ["at"] = at },
            new JsonObject { ["id"] = "second", ["text"] = "Second", ["at"] = at });
        snapshot["asks"]!.AsArray().Add(new JsonObject { ["projectId"] = "p", ["at"] = at, ["question"] = "Hi" });
        AddEvent(snapshot, CrewEvent("crew", summary: "Working", at: at));
        var thread = ChatViews.Thread(snapshot, "p", Label);
        Assert.Collection(thread,
            item => Assert.IsType<AskItem>(item),
            item => Assert.IsType<CrewGroupItem>(item),
            item => Assert.Equal("first", Assert.IsType<DecisionThreadItem>(item).DecisionId),
            item => Assert.Equal("second", Assert.IsType<DecisionThreadItem>(item).DecisionId));
    }

    [Fact]
    public void Decisions_are_not_limited_by_timeline_window_or_taken_from_inbox()
    {
        var snapshot = DecisionSnapshot(new JsonObject { ["id"] = "old", ["text"] = "Old open decision" });
        snapshot["decisionsInbox"] = new JsonArray(new JsonObject { ["id"] = "inbox", ["projectId"] = "p", ["text"] = "Inbox only" });
        for (var i = 0; i < 65; i++)
            AddEvent(snapshot, CrewEvent($"event-{i}", summary: $"Step {i}", at: "2026-11-12T10:00:00Z"));
        Assert.Equal("old", Assert.Single(ChatViews.Thread(snapshot, "p", Label).OfType<DecisionThreadItem>()).DecisionId);
        Assert.Empty(ChatViews.Thread(snapshot, "missing", Label).OfType<DecisionThreadItem>());
    }
}
