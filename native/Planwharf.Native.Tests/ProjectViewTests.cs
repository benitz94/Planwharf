using System.Text.Json.Nodes;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public class ProjectViewTests
{
    [Fact]
    public void Open_decision_preserves_recorded_fields_and_normalizes_only_recorded_options()
    {
        var raw = JsonNode.Parse("""
            {"id":"d", "text":"Fast or safe? yes/no?", "suggestion":"Keep both, or ask later",
             "breaks":true, "at":"2026-11-12T10:02:00Z",
             "options":[" Italian ","Numeric","italian",null,7], "choices":["Ignored"]}
            """)!.AsObject();
        var before = raw.ToJsonString();
        var view = ProjectViews.OpenDecision(raw);
        Assert.Equal("d", view.Id);
        Assert.Equal("Fast or safe? yes/no?", view.Text);
        Assert.Equal("Keep both, or ask later", view.Suggestion);
        Assert.True(view.Breaks);
        Assert.Equal(DateTimeOffset.Parse("2026-11-12T10:02:00Z"), view.At);
        Assert.Equal(new[] { "Italian", "Numeric" }, view.Choices);
        Assert.Equal(before, raw.ToJsonString());
    }

    [Fact]
    public void Recorded_choices_fall_back_only_to_another_usable_array()
    {
        var raw = JsonNode.Parse("""
            {"text":"Choose yes or no?", "options":[null, 1, "  "], "choices":[" Compact ","compact","Detailed"]}
            """)!.AsObject();
        Assert.Equal(new[] { "Compact", "Detailed" }, ProjectViews.DecisionChoices(raw));
        raw.Remove("choices");
        Assert.Empty(ProjectViews.DecisionChoices(raw));
        Assert.Null(ProjectViews.OpenDecision(raw).At);
    }

    [Fact]
    public void Reads_the_server_address_line()
    {
        Assert.Equal("http://127.0.0.1:4173", ServerHost.ReadAddress("Planwharf starting\nhttp://127.0.0.1:4173\n"));
        // An engine already running on the same data: the app connects to it instead of failing.
        Assert.Equal("http://127.0.0.1:4173", ServerHost.ReadAddress("Planwharf already running: http://127.0.0.1:4173\n"));
    }

    [Fact]
    public void Lists_the_project_used_last_first()
    {
        var snapshot = JsonNode.Parse("""
        { "projects": [ { "id": "old", "name": "Old" }, { "id": "new", "name": "New" }, { "id": "never", "name": "Never" }, { "id": "work", "name": "Work" } ],
          "asks": [ { "projectId": "old", "at": "2026-11-01T10:00:00Z" }, { "projectId": "new", "at": "2026-11-15T09:00:00Z" } ],
          "execution": { "megaTasks": [ { "projectId": "work", "createdAt": "2026-11-10T08:00:00Z", "completedAt": "2026-11-15T10:00:00Z" } ] } }
        """)!;
        Assert.Equal(["work", "new", "old", "never"], ProjectViews.Projects(snapshot).Select(project => project.Id));
    }

    [Fact]
    public void Picks_out_what_needs_the_owner_decision()
    {
        var results = new[] { "Verified job 05. Added 34 tests.\nNeeds your decision: test X fails already on main.", "Built it.", "- needs your decision: keep the plan file in git?" };
        Assert.Equal(["test X fails already on main.", "keep the plan file in git?"], ProjectViews.Decisions(results));
        Assert.Empty(ProjectViews.Decisions(["All good."]));
    }

    [Fact]
    public void Lists_projects_with_the_crew_status()
    {
        var projects = ProjectViews.Projects(SampleState.Finished());
        Assert.Equal(["Weather dashboard", "Recipe notes app"], projects.Select(p => p.Name));
        Assert.Equal("Goal reached", projects[0].Status);
        Assert.Equal("Ready", projects[1].Status);
    }

    [Fact]
    public void Shows_the_chat_and_the_finished_work_without_model_changes()
    {
        var view = ProjectViews.Project(SampleState.Finished(), "weather")!;
        Assert.Equal(2, view.Messages.Count);
        Assert.Equal("Grok 4.7", view.Messages[1].Who);
        Assert.Equal(["Build · Opus 5.5", "Verify · GPT-6 Astra"], view.Work!.Steps.Select(s => $"{s.Role} · {s.Model}"));
        Assert.Equal(2, view.Work.Done);
        Assert.DoesNotContain("Model changed.", view.Work.Results);
    }

    [Fact]
    public void An_old_audit_step_still_shows_the_review_role()
    {
        var snapshot = JsonNode.Parse("""
        { "projects": [
            { "id": "audit-proj", "name": "Audit Sample",
              "megaTask": { "id": "mt-audit", "title": "Audit dependencies", "status": "COMPLETE" },
              "subTasks": [
                { "id": "st-audit", "type": "AUDIT", "title": "Check package integrity", "status": "COMPLETE", "assignedModelId": "opus" }
              ],
              "results": [ { "subTaskId": "st-audit", "status": "COMPLETE", "summary": "Audit passed" } ] }
          ] }
        """)!;
        var view = ProjectViews.Project(snapshot, "audit-proj")!;
        Assert.NotNull(view.Work);
        Assert.Single(view.Work.Steps);
        Assert.Equal("Review", view.Work.Steps[0].Role);
        Assert.Equal("Check package integrity", view.Work.Steps[0].Title);
        Assert.Equal("done", view.Work.Steps[0].Status);
    }

    [Fact]
    public void Offers_one_clear_next_action()
    {
        Assert.Equal(CrewAction.LetTheCrewDoIt, ProjectViews.Project(SampleState.Finished(), "weather")!.Action);
        Assert.Equal(CrewAction.StopTheCrew, ProjectViews.Project(SampleState.Finished(stopReason: null), "weather")!.Action);
        Assert.StartsWith("The work is done. The lead is checking", ProjectViews.Project(SampleState.Finished(stopReason: null), "weather")!.Hint);
        Assert.StartsWith("The crew is working", ProjectViews.Project(SampleState.Working(), "weather")!.Hint);
        Assert.Equal("", ProjectViews.Project(SampleState.Working(), "weather")!.TimeLeft);
        var idle = ProjectViews.Project(SampleState.Finished(), "notes")!;
        Assert.StartsWith("Talk with the lead about what to build", idle.Hint);
    }

    [Fact]
    public void Shows_the_time_left_under_the_crew_and_hides_it_when_nothing_is_open()
    {
        var working = SampleState.Working();
        working["projects"]![0]!["timeLeft"] = JsonNode.Parse("""{ "minutes": 25, "endsAt": "2026-11-12T17:40:00Z", "sure": "rough", "longerThanUsual": false }""");
        var view = ProjectViews.Project(working, "weather", TimeZoneInfo.Utc)!;
        Assert.StartsWith("The crew is working", view.Hint);
        Assert.Equal("About 25 minutes left (ends around 17:40) · rough", view.TimeLeft);

        working["projects"]![0]!["timeLeft"] = JsonNode.Parse("""{ "minutes": 2, "endsAt": "2026-11-12T17:40:00Z", "sure": "based on 6 past steps", "longerThanUsual": true }""");
        Assert.Equal("Longer than usual · about 2 minutes left (ends around 17:40) · based on 6 past steps", ProjectViews.Project(working, "weather", TimeZoneInfo.Utc)!.TimeLeft);

        var finished = SampleState.Finished();
        finished["projects"]![0]!["timeLeft"] = JsonNode.Parse("""{ "minutes": 25, "endsAt": "2026-11-12T17:40:00Z", "sure": "rough" }""");
        Assert.Equal("", ProjectViews.Project(finished, "weather", TimeZoneInfo.Utc)!.TimeLeft);

        var quotaState = SampleState.Working();
        quotaState["projects"]![0]!["subTasks"]![1]!["status"] = "PENDING";
        quotaState["projects"]![0]!["subTasks"]![1]!["waitingFor"] = "Waiting for quota: Opus 0%";
        quotaState["projects"]![0]!["timeLeft"] = JsonNode.Parse("""{ "minutes": 15, "endsAt": "2026-11-12T17:30:00Z", "sure": "rough" }""");
        Assert.Equal("About 15 minutes left (ends around 17:30) · rough", ProjectViews.Project(quotaState, "weather", TimeZoneInfo.Utc)!.TimeLeft);

        // Only a wait for quota is called so (owner, 23 December 2026: a wait for the tools said "waiting for quota").
        Assert.Equal("waiting for quota", ProjectViews.Project(quotaState, "weather", TimeZoneInfo.Utc)!.Work!.Steps[1].Status);
        quotaState["projects"]![0]!["subTasks"]![1]!["waitingOn"] = "tools";
        var tools = ProjectViews.Project(quotaState, "weather", TimeZoneInfo.Utc)!.Work!;
        Assert.Equal("waiting", tools.Steps[1].Status);
        Assert.Equal("tools", tools.WaitingOn);

        var cancelledState = SampleState.Working();
        cancelledState["projects"]![0]!["megaTask"]!["status"] = "CANCELLED";
        cancelledState["projects"]![0]!["timeLeft"] = JsonNode.Parse("""{ "minutes": 25, "endsAt": "2026-11-12T17:40:00Z", "sure": "rough" }""");
        Assert.Equal("", ProjectViews.Project(cancelledState, "weather", TimeZoneInfo.Utc)!.TimeLeft);
    }

    [Fact]
    public void Says_why_the_crew_stopped_in_plain_English()
    {
        var view = ProjectViews.Project(SampleState.Finished("LEAD_UNCONFIRMED"), "weather")!;
        Assert.Equal("Work finished, but the lead did not confirm the goal. Check the result in the project folder.", view.Hint);
        Assert.Equal("The crew could not start the work: no folder", ProjectViews.StopSentence("START_FAILED: no folder"));
    }

    [Fact]
    public void The_goal_agreed_in_the_chat_is_offered_only_when_it_is_new()
    {
        var state = SampleState.Finished();
        Assert.Null(ProjectViews.Project(state, "weather")!.NextGoal);
        state["projects"]![0]!["goal"] = "Something older";
        // That reply is older than the work that already started, so it is not offered again.
        Assert.Null(ProjectViews.Project(state, "weather")!.NextGoal);
        var fresh = state["asks"]![0]!.DeepClone();
        fresh["at"] = "2026-11-13T12:00:00Z";
        fresh["answer"] = "Next.\n\nSuggested next goal: Port the five modules of job 02.";
        state["asks"] = new JsonArray(fresh);
        Assert.Equal("Port the five modules of job 02.", ProjectViews.Project(state, "weather")!.NextGoal);
    }

    // Planwharf keeps the chat newest first: the goal offered is the one from the lead's latest reply,
    // never an old one from the start of the project (it once restarted a finished job).
    [Fact]
    public void The_goal_offered_comes_from_the_latest_reply_not_the_first()
    {
        var state = SampleState.Finished();
        state["projects"]![0]!["goal"] = "Fix the build errors of the pilot.";
        var older = state["asks"]![0]!.DeepClone();
        var newer = state["asks"]![0]!.DeepClone();
        newer["at"] = "2026-11-13T12:00:00Z";
        newer["answer"] = "Job 02 is ready.\n\nSuggested next goal: Port the five modules of job 02.";
        state["asks"] = new System.Text.Json.Nodes.JsonArray(newer, older);
        Assert.Equal("Port the five modules of job 02.", ProjectViews.Project(state, "weather")!.NextGoal);
    }

    static JsonObject Evidence(string command, int? exitCode = null, string provenance = CheckOutcomes.Observed, string status = "", string output = "", bool launchFailed = false, bool timedOut = false)
    {
        var obj = new JsonObject { ["command"] = command, ["provenance"] = provenance };
        if (exitCode.HasValue) obj["exitCode"] = exitCode.Value;
        if (status.Length > 0) obj["status"] = status;
        if (output.Length > 0) obj["output"] = output;
        if (launchFailed) obj["launchFailed"] = true;
        if (timedOut) obj["timedOut"] = true;
        return obj;
    }

    static JsonObject BuildCheckOutcomes(string kind) => kind switch
    {
        "did-not-run" => CheckOutcomes.Aggregate([Evidence("dotnet test", exitCode: 127)]),
        "failed" => CheckOutcomes.Aggregate([Evidence("dotnet test", exitCode: 1)]),
        "timed-out" => CheckOutcomes.Aggregate([Evidence("dotnet test", timedOut: true)]),
        "reported-only" => CheckOutcomes.Aggregate([Evidence("dotnet test", provenance: CheckOutcomes.Reported, status: "PASSED")]),
        "unknown" => CheckOutcomes.Aggregate([Evidence("dotnet test", provenance: CheckOutcomes.Reported, status: "COMPLETE")]),
        "zero-runtime" => CheckOutcomes.Aggregate([]),
        "skipped" => CheckOutcomes.Aggregate([Evidence("dotnet test", provenance: CheckOutcomes.Reported, status: "SKIPPED")]),
        "passed" => CheckOutcomes.Aggregate([Evidence("dotnet test", exitCode: 0)]),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };

    [Fact]
    public void Resolve_check_outcomes_marks_null_and_legacy_records_as_legacy()
    {
        foreach (var row in new[]
        {
            null,
            new JsonObject { ["id"] = "p" },
            new JsonObject { ["id"] = "p", ["results"] = new JsonArray(new JsonObject { ["summary"] = "All good." }) }
        })
        {
            var legacy = ProjectViews.ResolveCheckOutcomes(row);
            Assert.True(legacy.IsLegacy);
            Assert.Equal(CheckOutcomes.Unknown, legacy.State);
            Assert.False(legacy.HasUnmet);
            Assert.False(legacy.HasObservedPass);
            Assert.False(legacy.IsReportedOnly);
            Assert.False(legacy.IsZeroRuntimeChecks);
            Assert.Equal("", legacy.UnresolvedDetail);
        }
    }

    [Theory]
    [InlineData(127, "", "", false)]
    [InlineData(1, "", "pytest: command not found", false)]
    [InlineData(null, "PASSED", "pytest: command not found", false)]
    [InlineData(null, "NOT_RUN", "", false)]
    [InlineData(null, "", "", true)]
    public void Resolve_check_outcomes_identifies_all_did_not_run_signals(
        int? exitCode, string status, string output, bool launchFailed)
    {
        var row = new JsonObject
        {
            ["checkOutcomes"] = CheckOutcomes.Aggregate([Evidence("pytest", exitCode: exitCode, status: status, output: output, launchFailed: launchFailed)])
        };
        var resolved = ProjectViews.ResolveCheckOutcomes(row);
        Assert.False(resolved.IsLegacy);
        Assert.Equal(CheckOutcomes.DidNotRun, resolved.State);
        Assert.True(resolved.HasUnmet);
        Assert.False(resolved.HasObservedPass);
        Assert.Equal("pytest", resolved.UnresolvedDetail);

        var unnamed = ProjectViews.ResolveCheckOutcomes(new JsonObject
        {
            ["checkOutcomes"] = CheckOutcomes.Aggregate([Evidence("   ", exitCode: exitCode, status: status, output: output, launchFailed: launchFailed)])
        });
        Assert.Equal(CheckOutcomes.DidNotRun, unnamed.State);
        Assert.True(unnamed.HasUnmet);
        Assert.Equal("", unnamed.UnresolvedDetail);
    }

    [Fact]
    public void A_failed_check_line_names_the_failed_check_not_passes_that_were_only_reported()
    {
        // AI_COMPANION_3D, 19 December 2026: one mistyped unittest failed, and the card read
        // "Tests failed: npm test, npm run typecheck, ollama", three checks that had passed.
        var row = new JsonObject
        {
            ["checkOutcomes"] = CheckOutcomes.Aggregate([
                Evidence("npm test (via run-check.py)", provenance: CheckOutcomes.Reported, status: "PASSED"),
                Evidence("npm run typecheck (via run-check.py)", provenance: CheckOutcomes.Reported, status: "PASSED"),
                Evidence("command -v ollama && ollama --version", provenance: CheckOutcomes.Reported, status: "PASSED"),
                Evidence("python3 -I -m unittest test_runner", provenance: CheckOutcomes.Reported, status: "FAILED"),
                Evidence("python3 -I test_runner.py -v", provenance: CheckOutcomes.Reported, status: "PASSED"),
            ])
        };

        var resolved = ProjectViews.ResolveCheckOutcomes(row);

        Assert.Equal(CheckOutcomes.Failed, resolved.State);
        Assert.Equal("python3 -I -m unittest test_runner", resolved.UnresolvedDetail);
    }

    [Fact]
    public void A_failed_script_of_many_lines_is_named_by_its_first_line()
    {
        var row = new JsonObject { ["checkOutcomes"] = CheckOutcomes.Aggregate([Evidence("python3 - <<'PY'\nimport json\nassert False\nPY", exitCode: 1)]) };
        Assert.Equal("python3 - <<'PY' …", ProjectViews.ResolveCheckOutcomes(row).UnresolvedDetail);
    }

    [Fact]
    public void Resolve_check_outcomes_distinguishes_failed_timed_out_reported_only_unknown_zero_runtime_skipped_and_passed()
    {
        var failed = ProjectViews.ResolveCheckOutcomes(new JsonObject { ["checkOutcomes"] = BuildCheckOutcomes("failed") });
        Assert.Equal(CheckOutcomes.Failed, failed.State);
        Assert.True(failed.HasUnmet);
        Assert.False(failed.HasObservedPass);
        Assert.Equal("dotnet test", failed.UnresolvedDetail);

        var timedOut = ProjectViews.ResolveCheckOutcomes(new JsonObject { ["checkOutcomes"] = BuildCheckOutcomes("timed-out") });
        Assert.Equal(CheckOutcomes.TimedOut, timedOut.State);
        Assert.True(timedOut.HasUnmet);
        Assert.Equal("dotnet test", timedOut.UnresolvedDetail);

        var reportedOnly = ProjectViews.ResolveCheckOutcomes(new JsonObject { ["checkOutcomes"] = BuildCheckOutcomes("reported-only") });
        Assert.Equal(CheckOutcomes.Unknown, reportedOnly.State);
        Assert.True(reportedOnly.HasUnmet);
        Assert.True(reportedOnly.IsReportedOnly);
        Assert.False(reportedOnly.HasObservedPass);
        Assert.Equal(0, reportedOnly.TestsObserved);
        Assert.Equal(1, reportedOnly.TestsReported);

        var unknown = ProjectViews.ResolveCheckOutcomes(new JsonObject { ["checkOutcomes"] = BuildCheckOutcomes("unknown") });
        Assert.Equal(CheckOutcomes.Unknown, unknown.State);
        Assert.True(unknown.HasUnmet);
        Assert.False(unknown.IsReportedOnly);
        Assert.False(unknown.HasObservedPass);

        var zeroRuntime = ProjectViews.ResolveCheckOutcomes(new JsonObject { ["checkOutcomes"] = BuildCheckOutcomes("zero-runtime") });
        Assert.False(zeroRuntime.HasUnmet);
        Assert.True(zeroRuntime.IsZeroRuntimeChecks);
        Assert.False(zeroRuntime.HasObservedPass);

        var skipped = ProjectViews.ResolveCheckOutcomes(new JsonObject { ["checkOutcomes"] = BuildCheckOutcomes("skipped") });
        Assert.Equal(CheckOutcomes.Skipped, skipped.State);
        Assert.False(skipped.HasUnmet);
        Assert.False(skipped.IsZeroRuntimeChecks);
        Assert.False(skipped.HasObservedPass);

        var passed = ProjectViews.ResolveCheckOutcomes(new JsonObject { ["checkOutcomes"] = BuildCheckOutcomes("passed") });
        Assert.Equal(CheckOutcomes.Passed, passed.State);
        Assert.False(passed.HasUnmet);
        Assert.True(passed.HasObservedPass);
        Assert.False(passed.IsReportedOnly);
        Assert.False(passed.IsZeroRuntimeChecks);
    }

    [Fact]
    public void Resolve_check_outcomes_aggregates_mixed_commands_prioritizes_adverse_states_and_caps_detail_at_three()
    {
        var mixedDidNotRun = ProjectViews.ResolveCheckOutcomes(new JsonObject
        {
            ["checkOutcomes"] = CheckOutcomes.Aggregate([Evidence("npm test", exitCode: 0), Evidence("dotnet test", exitCode: 127)])
        });
        Assert.Equal(CheckOutcomes.DidNotRun, mixedDidNotRun.State);
        Assert.True(mixedDidNotRun.HasUnmet);
        Assert.Equal("dotnet test", mixedDidNotRun.UnresolvedDetail);

        var mixedFailed = ProjectViews.ResolveCheckOutcomes(new JsonObject
        {
            ["checkOutcomes"] = CheckOutcomes.Aggregate([Evidence("npm test", exitCode: 0), Evidence("cargo test", exitCode: 1)])
        });
        Assert.Equal(CheckOutcomes.Failed, mixedFailed.State);
        Assert.Equal("cargo test", mixedFailed.UnresolvedDetail);

        var mixedReported = ProjectViews.ResolveCheckOutcomes(new JsonObject
        {
            ["checkOutcomes"] = CheckOutcomes.Aggregate([Evidence("npm test", exitCode: 0), Evidence("dotnet test", provenance: CheckOutcomes.Reported, status: "PASSED")])
        });
        Assert.Equal(CheckOutcomes.Unknown, mixedReported.State);
        Assert.True(mixedReported.HasUnmet);
        Assert.False(mixedReported.IsReportedOnly);
        Assert.Equal("dotnet test", mixedReported.UnresolvedDetail);

        var many = ProjectViews.ResolveCheckOutcomes(new JsonObject
        {
            ["checkOutcomes"] = CheckOutcomes.Aggregate(
            [
                Evidence("dotnet test", exitCode: 1),
                Evidence("npm test", timedOut: true),
                Evidence("pytest", exitCode: 127),
                Evidence("go test ./...", exitCode: 1)
            ])
        });
        Assert.Equal(CheckOutcomes.DidNotRun, many.State);
        Assert.Equal("dotnet test, npm test, pytest", many.UnresolvedDetail);

        var commandsOnlyMismatch = ProjectViews.ResolveCheckOutcomes(JsonNode.Parse("""
        {
          "checkOutcomes": {
            "schemaVersion": 1,
            "outcome": "passed",
            "runtimeChecks": 1,
            "requiredChecks": 1,
            "testsObserved": 0,
            "testsReported": 0,
            "commands": [
              { "command": "dotnet test", "outcome": "did not run", "provenance": "observed", "required": true, "runtime": true, "exitCode": 127 }
            ]
          }
        }
        """) as JsonObject);
        Assert.Equal(CheckOutcomes.DidNotRun, commandsOnlyMismatch.State);
        Assert.True(commandsOnlyMismatch.HasUnmet);
        Assert.Equal("dotnet test", commandsOnlyMismatch.UnresolvedDetail);
    }

    [Fact]
    public void Resolve_check_outcomes_reads_nested_megaTask_and_results_with_precedence()
    {
        var fromMegaTask = ProjectViews.ResolveCheckOutcomes(new JsonObject
        {
            ["megaTask"] = new JsonObject { ["checkOutcomes"] = BuildCheckOutcomes("failed") }
        });
        Assert.Equal(CheckOutcomes.Failed, fromMegaTask.State);
        Assert.Equal("dotnet test", fromMegaTask.UnresolvedDetail);

        var commandsOnlyResult = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["outcome"] = CheckOutcomes.DidNotRun,
            ["runtimeChecks"] = 1,
            ["requiredChecks"] = 1,
            ["commands"] = new JsonArray(new JsonObject
            {
                ["command"] = "dotnet test",
                ["outcome"] = CheckOutcomes.DidNotRun,
                ["provenance"] = CheckOutcomes.Observed,
                ["required"] = true,
                ["runtime"] = true,
                ["exitCode"] = 127
            })
        };
        var mixedResults = ProjectViews.ResolveCheckOutcomes(new JsonObject
        {
            ["results"] = new JsonArray(
                new JsonObject { ["checkOutcomes"] = CheckOutcomes.Aggregate([Evidence("npm test", exitCode: 0)]) },
                new JsonObject { ["checkOutcomes"] = commandsOnlyResult })
        });
        Assert.Equal(CheckOutcomes.DidNotRun, mixedResults.State);
        Assert.True(mixedResults.HasUnmet);
        Assert.Equal(2, mixedResults.RuntimeChecks);
        Assert.Equal(2, mixedResults.RequiredChecks);
        Assert.Equal("dotnet test", mixedResults.UnresolvedDetail);

        var zeroResults = ProjectViews.ResolveCheckOutcomes(new JsonObject
        {
            ["results"] = new JsonArray(
                new JsonObject { ["checkOutcomes"] = BuildCheckOutcomes("zero-runtime") },
                new JsonObject { ["checkOutcomes"] = BuildCheckOutcomes("zero-runtime") })
        });
        Assert.True(zeroResults.IsZeroRuntimeChecks);
        Assert.False(zeroResults.HasUnmet);

        var rowOverridesMegaTask = ProjectViews.ResolveCheckOutcomes(new JsonObject
        {
            ["checkOutcomes"] = BuildCheckOutcomes("passed"),
            ["megaTask"] = new JsonObject { ["checkOutcomes"] = BuildCheckOutcomes("failed") },
            ["results"] = new JsonArray(new JsonObject { ["checkOutcomes"] = BuildCheckOutcomes("did-not-run") })
        });
        Assert.Equal(CheckOutcomes.Passed, rowOverridesMegaTask.State);
        Assert.True(rowOverridesMegaTask.HasObservedPass);
    }

    [Theory]
    [InlineData("legacy", "Finished: check the result", "attention")]
    [InlineData("did-not-run", "Tests did not run", "attention")]
    [InlineData("failed", "Checks failed", "attention")]
    [InlineData("timed-out", "Checks timed out", "attention")]
    [InlineData("reported-only", "A check is not confirmed", "attention")]
    [InlineData("unknown", "A check is not confirmed", "attention")]
    [InlineData("zero-runtime", "Goal reached", "done")]
    [InlineData("skipped", "Goal reached", "done")]
    [InlineData("passed", "Goal reached", "done")]
    public void Projects_list_and_project_view_reflect_attention_vs_done_and_hint_guards(
        string kind, string expectedStatus, string expectedKind)
    {
        var state = SampleState.Finished(stopReason: "GOAL_REACHED", includeCheckOutcomes: false);
        if (kind != "legacy")
            state["projects"]![0]!["megaTask"]!["checkOutcomes"] = BuildCheckOutcomes(kind);

        var listProject = ProjectViews.Projects(state).First(p => p.Id == "weather");
        Assert.Equal(expectedStatus, listProject.Status);
        Assert.Equal(expectedKind, listProject.StatusKind);

        var view = ProjectViews.Project(state, "weather")!;
        Assert.Equal(expectedStatus, view.Status);
        Assert.Equal(expectedKind, view.StatusKind);
        Assert.NotNull(view.Work?.CheckOutcomes);
        Assert.Equal(expectedKind == "done"
            ? "Ready. The crew will plan, build, check and stop when the goal is reached."
            : kind == "legacy" ? "Work finished, but the lead did not confirm the goal. Check the result in the project folder."
            : "The work is built, but a check is missing or did not pass. Tell the lead to fix it.",
            view.Hint);
    }

    [Fact]
    public void Project_view_guards_goal_reached_hint_without_work_view_and_when_resumable()
    {
        var cancelledUnmet = SampleState.Working();
        cancelledUnmet["autonomy"]!["weather"]!["stopReason"] = "GOAL_REACHED";
        cancelledUnmet["projects"]![0]!["megaTask"]!["status"] = "CANCELLED";
        cancelledUnmet["projects"]![0]!["checkOutcomes"] = BuildCheckOutcomes("did-not-run");
        var cancelledView = ProjectViews.Project(cancelledUnmet, "weather")!;
        Assert.Null(cancelledView.Work);
        Assert.Equal("Tests did not run", cancelledView.Status);
        Assert.Equal("attention", cancelledView.StatusKind);
        Assert.Equal("The work is built, but a check is missing or did not pass. Tell the lead to fix it.", cancelledView.Hint);

        var legacyNoWork = SampleState.Working();
        legacyNoWork["autonomy"]!["weather"]!["stopReason"] = "GOAL_REACHED";
        legacyNoWork["projects"]![0]!.AsObject().Remove("megaTask");
        var legacyView = ProjectViews.Project(legacyNoWork, "weather")!;
        Assert.Null(legacyView.Work);
        Assert.Equal("Finished: check the result", legacyView.Status);
        Assert.Equal("attention", legacyView.StatusKind);
        Assert.Equal("Work finished, but the lead did not confirm the goal. Check the result in the project folder.", legacyView.Hint);

        var resumableUnmet = SampleState.Finished(stopReason: "GOAL_REACHED", includeCheckOutcomes: false);
        resumableUnmet["projects"]![0]!["canResume"] = true;
        resumableUnmet["projects"]![0]!["checkOutcomes"] = BuildCheckOutcomes("failed");
        var resumableView = ProjectViews.Project(resumableUnmet, "weather")!;
        Assert.Equal(CrewAction.Resume, resumableView.Action);
        Assert.StartsWith("The work is built, but a check is missing or did not pass. Tell the lead to fix it.", resumableView.Hint);
        Assert.Contains("Work was stopped. Resume continues", resumableView.Hint);

        var workingView = ProjectViews.Project(SampleState.Working(), "weather")!;
        Assert.True(workingView.Work!.CheckOutcomes!.IsLegacy);
        Assert.Equal("Crew working", workingView.Status);
        Assert.Equal("running", workingView.StatusKind);

        var finishedDefault = ProjectViews.Project(SampleState.Finished(), "weather")!;
        Assert.False(finishedDefault.Work!.CheckOutcomes!.IsLegacy);
        Assert.True(finishedDefault.Work.CheckOutcomes.HasObservedPass);
        Assert.Equal(1, finishedDefault.Work.CheckOutcomes.RequiredChecks);
        Assert.Equal(1, finishedDefault.Work.CheckOutcomes.TestsObserved);
        Assert.Equal("npm test", SampleState.Finished()["projects"]![0]!["checkOutcomes"]!["commands"]![0]!["command"]!.GetValue<string>());
    }
}

public class AppLayoutTests
{
    // A published app carries Planwharf in "app" and Node.js in "node" next to the program.
    [Fact]
    public void Finds_the_bundled_app_files_and_node()
    {
        var root = Directory.CreateTempSubdirectory("pw-native-layout-");
        try
        {
            Directory.CreateDirectory(Path.Combine(root.FullName, "app"));
            File.WriteAllText(Path.Combine(root.FullName, "app", "planwharf.cjs"), "");
            Directory.CreateDirectory(Path.Combine(root.FullName, "node"));
            var node = Path.Combine(root.FullName, "node", OperatingSystem.IsWindows() ? "node.exe" : "node");
            File.WriteAllText(node, "");
            Assert.Equal(Path.Combine(root.FullName, "app"), ServerHost.FindAppFolder(root.FullName));
            Assert.Equal(node, ServerHost.FindNode(root.FullName));
        }
        finally { root.Delete(true); }
    }

    // Since job 56 a release carries no Node files: the app folder holds the data the C# engine reads.
    [Fact]
    public void Finds_the_bundled_app_files_without_node()
    {
        var root = Directory.CreateTempSubdirectory("pw-native-layout-");
        try
        {
            Directory.CreateDirectory(Path.Combine(root.FullName, "app"));
            File.WriteAllText(Path.Combine(root.FullName, "app", "models.json"), "{}");
            Assert.Equal(Path.Combine(root.FullName, "app"), ServerHost.FindAppFolder(root.FullName));
        }
        finally { root.Delete(true); }
    }
}

public class DataFolderTests
{
    // A new Linux user has no ~/.config yet: the data folder must still be a real, absolute folder.
    [Fact]
    public void The_data_folder_is_absolute_even_before_the_config_folder_exists()
    {
        if (!OperatingSystem.IsLinux()) return;
        var saved = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        var missing = Path.Combine(Path.GetTempPath(), "pw-native-config-" + Guid.NewGuid().ToString("N"));
        try
        {
            Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", missing);
            var folder = ServerHost.DefaultDataFolder();
            Assert.True(Path.IsPathRooted(folder), folder);
            Assert.Equal(Path.Combine(missing, "Planwharf", "data"), folder);
        }
        finally { Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", saved); if (Directory.Exists(missing)) Directory.Delete(missing, true); }
    }
}

public class MacDataFolderTests
{
    // On a Mac the native app uses the desktop app's folder, so both see the same projects.
    [Fact]
    public void On_a_Mac_the_data_folder_is_the_desktop_apps()
    {
        if (!OperatingSystem.IsMacOS()) return;
        Assert.EndsWith(Path.Combine("Library", "Application Support", "Planwharf", "data"), ServerHost.DefaultDataFolder());
    }
}

public class GoalFromChatTests
{
    // Only a goal the lead suggested is offered to the crew: a plain question is not work to do.
    [Fact]
    public void A_question_without_a_suggested_goal_is_not_offered_as_the_goal()
    {
        var state = SampleState.Finished();
        state["projects"]![0]!["goal"] = "Something older";
        state["asks"]![0]!["question"] = "Why two workers on this project?";
        state["asks"]![0]!["answer"] = "Because the work has a build step and a check step.";
        var view = ProjectViews.Project(state, "weather")!;
        Assert.Null(view.NextGoal);
    }
}

public class TextRunsTests
{
    [Fact]
    public void Bold_and_code_are_shown_as_such_not_as_asterisks()
    {
        var runs = Planwharf.Native.Core.TextRuns.Parse("Found **24 files** in `tools/check.py`, done.");
        Assert.Equal(["Found ", "24 files", " in ", "tools/check.py", ", done."], runs.Select(run => run.Text));
        Assert.True(runs[1].Bold); Assert.True(runs[3].Code); Assert.False(runs[0].Bold || runs[0].Code);
    }
}
