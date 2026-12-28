using System.Text.Json.Nodes;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public class GoalSidebarViewTests
{
    static JsonObject Evidence(
        string command,
        int? exitCode = null,
        string provenance = CheckOutcomes.Observed,
        string status = "",
        string output = "",
        bool launchFailed = false,
        bool timedOut = false,
        string? attemptId = null,
        string? resultId = null,
        string? subTaskId = null,
        string? megaTaskId = null,
        string? projectId = null,
        bool? required = null,
        bool? runtime = null,
        bool verification = false,
        bool ownRun = false)
    {
        var obj = new JsonObject
        {
            ["command"] = command,
            ["provenance"] = provenance
        };
        if (exitCode.HasValue) obj["exitCode"] = exitCode.Value;
        if (status.Length > 0) obj["status"] = status;
        if (output.Length > 0) obj["output"] = output;
        if (launchFailed) obj["launchFailed"] = true;
        if (timedOut) obj["timedOut"] = true;
        if (attemptId is not null) obj["attemptId"] = attemptId;
        if (resultId is not null) obj["resultId"] = resultId;
        if (subTaskId is not null) obj["subTaskId"] = subTaskId;
        if (megaTaskId is not null) obj["megaTaskId"] = megaTaskId;
        if (projectId is not null) obj["projectId"] = projectId;
        if (required.HasValue) obj["required"] = required.Value;
        if (runtime.HasValue) obj["runtime"] = runtime.Value;
        if (verification) obj[CheckOutcomes.Verification] = true;
        if (ownRun) obj[CheckOutcomes.OwnRun] = true;
        return obj;
    }

    static JsonObject BaseSnapshot(params JsonObject[] projects) => new()
    {
        ["orchestratorId"] = "grok",
        ["providers"] = JsonNode.Parse("""
        [
          { "id": "claude", "label": "Claude Code" },
          { "id": "codex", "label": "Codex" },
          { "id": "antigravity", "label": "Gemini" },
          { "id": "grok", "label": "Grok" },
          { "id": "ollama", "label": "Local Ollama" }
        ]
        """),
        ["models"] = JsonNode.Parse("""
        [
          { "id": "grok", "label": "Grok 4.7", "providerId": "grok", "roles": { "orchestrator": true } },
          { "id": "claude-lead", "label": "Claude Lead", "providerId": "claude", "roles": { "orchestrator": true } },
          { "id": "opus", "label": "Opus 5.5", "providerId": "claude", "roles": { "worker": true } },
          { "id": "astra", "label": "GPT-6 Astra", "providerId": "codex", "roles": { "verifier": true } },
          { "id": "gemini", "label": "Gemini 3.5 Pro", "providerId": "antigravity", "roles": { "worker": true } },
          { "id": "bench-local", "label": "Local Bench", "providerId": "ollama", "roles": { "worker": true } }
        ]
        """),
        ["projects"] = new JsonArray(projects.Cast<JsonNode?>().ToArray())
    };

    static GoalSidebarView ProjectAndAssertUnchanged(JsonNode? snapshot, string? projectId)
    {
        var before = snapshot?.DeepClone();
        var view = GoalSidebarViews.Project(snapshot, projectId);
        Assert.NotNull(view);
        AssertSnapshotUnchanged(before, snapshot);
        return view!;
    }

    static void AssertSnapshotUnchanged(JsonNode? before, JsonNode? after)
    {
        Assert.True(JsonNode.DeepEquals(before, after));
        Assert.Equal(before?.ToJsonString(), after?.ToJsonString());
    }

    [Fact]
    public void Missing_or_invalid_selection_and_snapshot_return_null_without_mutation()
    {
        var snapshot = BaseSnapshot(new JsonObject { ["id"] = "alpha", ["name"] = "Alpha", ["goal"] = "Build sidebar" });
        var before = snapshot.DeepClone();

        Assert.Null(GoalSidebarViews.Project(null, "alpha"));
        Assert.Null(GoalSidebarViews.Project(new JsonArray(), "alpha"));
        Assert.Null(GoalSidebarViews.Project(JsonValue.Create("bad"), "alpha"));
        Assert.Null(GoalSidebarViews.Project(snapshot, null));
        Assert.Null(GoalSidebarViews.Project(snapshot, ""));
        Assert.Null(GoalSidebarViews.Project(snapshot, "   "));
        Assert.Null(GoalSidebarViews.Project(snapshot, "missing"));

        var trimmed = ProjectAndAssertUnchanged(snapshot, "  alpha  ");
        Assert.Equal("alpha", trimmed.ProjectId);
        Assert.Equal("Alpha", trimmed.ProjectName);
        AssertSnapshotUnchanged(before, snapshot);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(PlanwharfApi.NoGoal)]
    public void No_goal_projects_empty_goal_and_pending_goal_stage(string rawGoal)
    {
        var snapshot = BaseSnapshot(new JsonObject
        {
            ["id"] = "alpha",
            ["name"] = "Alpha",
            ["status"] = "idle",
            ["goal"] = rawGoal
        });

        var view = ProjectAndAssertUnchanged(snapshot, "alpha");
        Assert.False(view.HasGoal);
        Assert.Equal("", view.Goal);
        Assert.Equal(GoalWorkState.None, view.WorkState);
        Assert.Equal("", view.WorkStatus);
        Assert.Empty(view.Conditions);
        Assert.Equal(GoalConditionOutcome.Unknown, view.CheckSummaryOutcome);
        Assert.Collection(view.Progress,
            s => { Assert.Equal(GoalProgressStageKind.Goal, s.Kind); Assert.Equal(GoalProgressStageState.Pending, s.State); },
            s => { Assert.Equal(GoalProgressStageKind.Build, s.Kind); Assert.Equal(GoalProgressStageState.Pending, s.State); },
            s => { Assert.Equal(GoalProgressStageKind.Verify, s.Kind); Assert.Equal(GoalProgressStageState.Pending, s.State); },
            s => { Assert.Equal(GoalProgressStageKind.Done, s.Kind); Assert.Equal(GoalProgressStageState.Pending, s.State); });
    }

    [Fact]
    public void Goal_without_active_work_shows_goal_completed_only_lead_and_pending_stages()
    {
        var snapshot = BaseSnapshot(new JsonObject
        {
            ["id"] = "alpha",
            ["name"] = "Alpha",
            ["status"] = "idle",
            ["goal"] = "  Add read-only goal sidebar  "
        });

        var view = ProjectAndAssertUnchanged(snapshot, "alpha");
        Assert.True(view.HasGoal);
        Assert.Equal("Add read-only goal sidebar", view.Goal);
        Assert.Equal(GoalWorkState.None, view.WorkState);
        Assert.Equal("", view.WorkStatus);
        Assert.Equal("", view.WorkId);
        Assert.Equal("", view.WorkTitle);
        Assert.Equal(0, view.CompletedSteps);
        Assert.Equal(0, view.TotalSteps);
        Assert.Empty(view.Conditions);
        Assert.Equal(GoalConditionOutcome.Unknown, view.CheckSummaryOutcome);

        var lead = Assert.Single(view.Team);
        Assert.Equal("grok", lead.ModelId);
        Assert.Equal("Grok 4.7", lead.Label);
        Assert.Equal("grok", lead.ProviderId);
        Assert.Equal("Grok", lead.ProviderLabel);
        Assert.Equal([GoalMemberRole.Lead], lead.Roles);
        Assert.True(lead.IsLead);
        Assert.True(lead.IsAssigned);

        Assert.Collection(view.Progress,
            s => { Assert.Equal(GoalProgressStageKind.Goal, s.Kind); Assert.Equal(GoalProgressStageState.Completed, s.State); },
            s => { Assert.Equal(GoalProgressStageKind.Build, s.Kind); Assert.Equal(GoalProgressStageState.Pending, s.State); },
            s => { Assert.Equal(GoalProgressStageKind.Verify, s.Kind); Assert.Equal(GoalProgressStageState.Pending, s.State); },
            s => { Assert.Equal(GoalProgressStageKind.Done, s.Kind); Assert.Equal(GoalProgressStageState.Pending, s.State); });
    }

    [Fact]
    public void Cancelled_work_excludes_stale_steps_conditions_and_assignees()
    {
        var snapshot = BaseSnapshot(new JsonObject
        {
            ["id"] = "alpha",
            ["name"] = "Alpha",
            ["status"] = "watching",
            ["goal"] = "Build sidebar",
            ["megaTaskId"] = "MT-1",
            ["megaTask"] = new JsonObject { ["id"] = "MT-1", ["projectId"] = "alpha", ["title"] = "Build sidebar", ["status"] = "CANCELLED" },
            ["subTasks"] = new JsonArray(
                new JsonObject { ["id"] = "ST-1", ["title"] = "Build feature", ["status"] = "COMPLETE", ["assignedModelId"] = "opus" },
                new JsonObject { ["id"] = "ST-2", ["title"] = "Verify the work independently", ["status"] = "RUNNING", ["assignedModelId"] = "astra" }),
            ["checkOutcomes"] = CheckOutcomes.Aggregate([Evidence("dotnet test", exitCode: 0)])
        });

        var view = ProjectAndAssertUnchanged(snapshot, "alpha");
        Assert.Equal(GoalWorkState.Cancelled, view.WorkState);
        Assert.Equal("CANCELLED", view.WorkStatus);
        Assert.Empty(view.Conditions);
        Assert.Equal(GoalConditionOutcome.Unknown, view.CheckSummaryOutcome);
        Assert.Equal(0, view.CompletedSteps);
        Assert.Equal(0, view.TotalSteps);

        var lead = Assert.Single(view.Team);
        Assert.Equal("grok", lead.ModelId);
        Assert.Equal([GoalMemberRole.Lead], lead.Roles);

        Assert.Collection(view.Progress,
            s => { Assert.Equal(GoalProgressStageKind.Goal, s.Kind); Assert.Equal(GoalProgressStageState.Completed, s.State); },
            s => { Assert.Equal(GoalProgressStageKind.Build, s.Kind); Assert.Equal(GoalProgressStageState.Pending, s.State); },
            s => { Assert.Equal(GoalProgressStageKind.Verify, s.Kind); Assert.Equal(GoalProgressStageState.Pending, s.State); },
            s => { Assert.Equal(GoalProgressStageKind.Done, s.Kind); Assert.Equal(GoalProgressStageState.Pending, s.State); });
    }

    [Fact]
    public void Malformed_or_absent_optional_fields_are_tolerated_without_mutating_snapshot()
    {
        var snapshot = JsonNode.Parse("""
        {
          "orchestratorId": 42,
          "models": "not-an-array",
          "providers": {},
          "execution": { "megaTasks": "invalid", "subTasks": null, "results": 123 },
          "projects": [
            "ignored-non-object",
            {
              "id": "alpha",
              "name": 99,
              "folder": null,
              "goal": { "nested": true },
              "status": "unknown-status",
              "subTasks": [
                "bad-step",
                { "id": "s1", "title": "Build", "status": "RUNNING" }
              ],
              "checkOutcomes": {
                "entries": [
                  "malformed-entry",
                  { "command": "dotnet test", "provenance": "observed", "exitCode": "0" },
                  { "command": "npm test", "provenance": "observed", "exitCode": 1.5 }
                ]
              }
            }
          ]
        }
        """)!;

        var view = ProjectAndAssertUnchanged(snapshot, "alpha");
        Assert.Equal("alpha", view.ProjectId);
        Assert.Equal("", view.ProjectName);
        Assert.False(view.HasGoal);
        Assert.Equal("", view.Goal);
        Assert.Equal(GoalWorkState.None, view.WorkState);
        Assert.Empty(view.Conditions);
        Assert.Equal(GoalConditionOutcome.Unknown, view.CheckSummaryOutcome);

        Assert.Empty(view.Team);
        Assert.All(view.Progress, p => Assert.NotEqual(GoalProgressStageState.Completed, p.State));

        // Non-object entry inside active work's checkOutcomes is preserved as an Unknown condition rather than dropped.
        var active = snapshot.DeepClone();
        active["projects"]![1]!["status"] = "running";
        var activeView = ProjectAndAssertUnchanged(active, "alpha");
        Assert.Equal(GoalWorkState.Active, activeView.WorkState);
        Assert.Equal(3, activeView.Conditions.Count);
        Assert.All(activeView.Conditions, c => Assert.Equal(GoalConditionOutcome.Unknown, c.Outcome));
        var member = Assert.Single(activeView.Team);
        Assert.Equal("", member.ModelId);
        Assert.Equal("", member.Label);
        Assert.False(member.IsAssigned);
    }

    [Fact]
    public void Two_projects_with_overlapping_identifiers_isolate_goal_work_conditions_team_and_progress()
    {
        var snapshot = BaseSnapshot(
            new JsonObject
            {
                ["id"] = "proj-a",
                ["name"] = "Project A",
                ["goal"] = "Goal A",
                ["orchestratorId"] = "grok",
                ["megaTaskId"] = "MT-A",
                ["megaTask"] = new JsonObject { ["id"] = "MT-A", ["projectId"] = "proj-a", ["title"] = "Work A", ["status"] = "COMPLETE" },
                ["subTasks"] = new JsonArray(
                    new JsonObject
                    {
                        ["id"] = "ST-1",
                        ["megaTaskId"] = "MT-A",
                        ["title"] = "Build A",
                        ["status"] = "COMPLETE",
                        ["assignedModelId"] = "opus",
                        ["attemptIds"] = new JsonArray("attempt-1"),
                        ["resultId"] = "R-attempt-1"
                    },
                    new JsonObject
                    {
                        ["id"] = "ST-2",
                        ["megaTaskId"] = "MT-A",
                        ["title"] = "Verify the work independently",
                        ["status"] = "COMPLETE",
                        ["assignedModelId"] = "astra",
                        ["attemptIds"] = new JsonArray("attempt-a2"),
                        ["resultId"] = "R-attempt-a2"
                    }),
                ["checkOutcomes"] = CheckOutcomes.Aggregate(
                [
                    Evidence("dotnet test A", exitCode: 0, attemptId: "attempt-1", resultId: "R-attempt-1", subTaskId: "ST-1", megaTaskId: "MT-A", projectId: "proj-a"),
                    Evidence("dotnet test B-only", exitCode: 1, attemptId: "attempt-b2", resultId: "R-attempt-b2", subTaskId: "ST-B-only", megaTaskId: "MT-B", projectId: "proj-b"),
                    Evidence("dotnet test B-shared-id", exitCode: 1, attemptId: "attempt-1", resultId: "R-attempt-1", subTaskId: "ST-1", projectId: "proj-b")
                ])
            },
            new JsonObject
            {
                ["id"] = "proj-b",
                ["name"] = "Project B",
                ["goal"] = "Goal B",
                ["orchestratorId"] = "claude-lead",
                ["megaTaskId"] = "MT-B",
                ["megaTask"] = new JsonObject { ["id"] = "MT-B", ["projectId"] = "proj-b", ["title"] = "Work B", ["status"] = "RUNNING" },
                ["subTasks"] = new JsonArray(
                    new JsonObject
                    {
                        ["id"] = "ST-1",
                        ["megaTaskId"] = "MT-B",
                        ["title"] = "Build B",
                        ["status"] = "RUNNING",
                        ["assignedModelId"] = "gemini",
                        ["attemptIds"] = new JsonArray("attempt-1", "attempt-b2"),
                        ["resultId"] = "R-attempt-1"
                    }),
                ["checkOutcomes"] = CheckOutcomes.Aggregate(
                [
                    Evidence("npm test B", exitCode: 1, attemptId: "attempt-b2", resultId: "R-attempt-b2", subTaskId: "ST-1", megaTaskId: "MT-B", projectId: "proj-b"),
                    Evidence("dotnet test A", exitCode: 0, attemptId: "attempt-a2", resultId: "R-attempt-a2", subTaskId: "ST-2", megaTaskId: "MT-A")
                ])
            });

        snapshot["execution"] = new JsonObject
        {
            ["megaTasks"] = new JsonArray(
                new JsonObject { ["id"] = "MT-A", ["projectId"] = "proj-a", ["status"] = "COMPLETE" },
                new JsonObject { ["id"] = "MT-B", ["projectId"] = "proj-b", ["status"] = "RUNNING" }),
            ["results"] = new JsonArray(
                new JsonObject { ["resultId"] = "R-attempt-1", ["attemptId"] = "attempt-1", ["subTaskId"] = "ST-1", ["megaTaskId"] = "MT-A", ["projectId"] = "proj-a" },
                new JsonObject { ["resultId"] = "R-attempt-b2", ["attemptId"] = "attempt-b2", ["subTaskId"] = "ST-1", ["megaTaskId"] = "MT-B", ["projectId"] = "proj-b" })
        };

        var viewA = ProjectAndAssertUnchanged(snapshot, "proj-a");
        Assert.Equal("Goal A", viewA.Goal);
        Assert.Equal("MT-A", viewA.WorkId);
        Assert.Equal(GoalWorkState.Finished, viewA.WorkState);
        Assert.Equal(GoalConditionOutcome.Passed, viewA.CheckSummaryOutcome);
        var condA = Assert.Single(viewA.Conditions);
        Assert.Equal("dotnet test A", condA.Label);
        Assert.Equal(GoalConditionOutcome.Passed, condA.Outcome);
        Assert.Equal(["grok", "opus", "astra"], viewA.Team.Select(m => m.ModelId));
        Assert.Equal(GoalProgressStageState.Completed, viewA.Progress.Single(p => p.Kind == GoalProgressStageKind.Done).State);

        var viewB = ProjectAndAssertUnchanged(snapshot, "proj-b");
        Assert.Equal("Goal B", viewB.Goal);
        Assert.Equal("MT-B", viewB.WorkId);
        Assert.Equal(GoalWorkState.Active, viewB.WorkState);
        Assert.Equal(GoalConditionOutcome.Failed, viewB.CheckSummaryOutcome);
        var condB = Assert.Single(viewB.Conditions);
        Assert.Equal("npm test B", condB.Label);
        Assert.Equal(GoalConditionOutcome.Failed, condB.Outcome);
        Assert.Equal(["claude-lead", "gemini"], viewB.Team.Select(m => m.ModelId));
        Assert.Equal(GoalProgressStageState.Pending, viewB.Progress.Single(p => p.Kind == GoalProgressStageKind.Done).State);
    }

    [Fact]
    public void Current_versus_historical_work_excludes_historical_evidence_and_mismatched_megaTask()
    {
        var snapshot = BaseSnapshot(new JsonObject
        {
            ["id"] = "alpha",
            ["name"] = "Alpha",
            ["goal"] = "Current goal",
            ["megaTaskId"] = "MT-2",
            ["subTasks"] = new JsonArray(
                new JsonObject { ["id"] = "ST-old", ["megaTaskId"] = "MT-1", ["title"] = "Old step", ["status"] = "COMPLETE", ["assignedModelId"] = "opus" },
                new JsonObject { ["id"] = "ST-cur", ["megaTaskId"] = "MT-2", ["title"] = "Current step", ["status"] = "RUNNING", ["assignedModelId"] = "gemini" }),
            ["results"] = new JsonArray(
                new JsonObject
                {
                    ["resultId"] = "R-old",
                    ["megaTaskId"] = "MT-1",
                    ["subTaskId"] = "ST-old",
                    ["checkOutcomes"] = CheckOutcomes.Aggregate([Evidence("old test", exitCode: 0, megaTaskId: "MT-1")])
                },
                new JsonObject
                {
                    ["resultId"] = "R-cur",
                    ["megaTaskId"] = "MT-2",
                    ["subTaskId"] = "ST-cur",
                    ["checkOutcomes"] = CheckOutcomes.Aggregate([Evidence("current test", exitCode: 1, megaTaskId: "MT-2")])
                })
        });
        snapshot["execution"] = new JsonObject
        {
            ["megaTasks"] = new JsonArray(
                new JsonObject { ["id"] = "MT-1", ["projectId"] = "alpha", ["title"] = "Historical work", ["status"] = "COMPLETE" },
                new JsonObject { ["id"] = "MT-2", ["projectId"] = "alpha", ["title"] = "Current work", ["status"] = "RUNNING" })
        };

        var view = ProjectAndAssertUnchanged(snapshot, "alpha");
        Assert.Equal("MT-2", view.WorkId);
        Assert.Equal("Current work", view.WorkTitle);
        Assert.Equal(GoalWorkState.Active, view.WorkState);
        Assert.Equal(0, view.CompletedSteps);
        Assert.Equal(1, view.TotalSteps);
        Assert.Equal(["grok", "gemini"], view.Team.Select(m => m.ModelId));
        var cond = Assert.Single(view.Conditions);
        Assert.Equal("current test", cond.Label);
        Assert.Equal(GoalConditionOutcome.Failed, cond.Outcome);

        // Mismatched row.megaTask (id does not match row.megaTaskId) yields no current work.
        var mismatched = snapshot.DeepClone();
        mismatched["projects"]![0]!["megaTask"] = new JsonObject { ["id"] = "MT-1", ["projectId"] = "alpha", ["status"] = "COMPLETE" };
        var mismatchedView = ProjectAndAssertUnchanged(mismatched, "alpha");
        Assert.Equal("", mismatchedView.WorkId);
        Assert.Equal(GoalWorkState.None, mismatchedView.WorkState);
        Assert.Empty(mismatchedView.Conditions);
    }

    [Fact]
    public void Condition_outcomes_map_observed_passes_failures_timeouts_did_not_run_skipped_and_reported_only()
    {
        var snapshot = BaseSnapshot(new JsonObject
        {
            ["id"] = "alpha",
            ["name"] = "Alpha",
            ["goal"] = "Check outcomes",
            ["megaTaskId"] = "MT-1",
            ["megaTask"] = new JsonObject { ["id"] = "MT-1", ["projectId"] = "alpha", ["status"] = "COMPLETE" },
            ["subTasks"] = new JsonArray(
                new JsonObject { ["id"] = "ST-1", ["megaTaskId"] = "MT-1", ["title"] = "Verify the work independently", ["status"] = "COMPLETE", ["assignedModelId"] = "astra" }),
            ["checkOutcomes"] = CheckOutcomes.Aggregate(
            [
                Evidence("dotnet build", exitCode: 0),
                Evidence("dotnet test --unit", exitCode: 1),
                Evidence("dotnet test --e2e", timedOut: true),
                Evidence("pytest", exitCode: 127),
                Evidence("cargo test", launchFailed: true, status: "PASSED"),
                Evidence("lint", provenance: CheckOutcomes.Reported, status: "SKIPPED"),
                Evidence("integration", provenance: CheckOutcomes.Reported, status: "PASSED"),
                Evidence("mystery", provenance: CheckOutcomes.Reported, status: "COMPLETE"),
                Evidence("optional-check", exitCode: 1, required: false),
                Evidence("non-runtime", exitCode: 1, runtime: false)
            ])
        });

        var view = ProjectAndAssertUnchanged(snapshot, "alpha");
        Assert.Equal(GoalConditionOutcome.Failed, view.CheckSummaryOutcome);
        Assert.Collection(view.Conditions,
            c => { Assert.Equal("check:0", c.Key); Assert.Equal("dotnet build", c.Label); Assert.Equal(GoalConditionOutcome.Passed, c.Outcome); Assert.Equal("observed_pass", c.Reason); },
            c => { Assert.Equal("check:1", c.Key); Assert.Equal("dotnet test --unit", c.Label); Assert.Equal(GoalConditionOutcome.Failed, c.Outcome); Assert.Equal("failed", c.Reason); },
            c => { Assert.Equal("check:2", c.Key); Assert.Equal("dotnet test --e2e", c.Label); Assert.Equal(GoalConditionOutcome.Failed, c.Outcome); Assert.Equal("timed_out", c.Reason); },
            c => { Assert.Equal("check:3", c.Key); Assert.Equal("pytest", c.Label); Assert.Equal(GoalConditionOutcome.Unknown, c.Outcome); Assert.Equal("did_not_run", c.Reason); },
            c => { Assert.Equal("check:4", c.Key); Assert.Equal("cargo test", c.Label); Assert.Equal(GoalConditionOutcome.Unknown, c.Outcome); Assert.Equal("did_not_run", c.Reason); },
            c => { Assert.Equal("check:5", c.Key); Assert.Equal("lint", c.Label); Assert.Equal(GoalConditionOutcome.Unknown, c.Outcome); Assert.Equal("skipped", c.Reason); },
            c => { Assert.Equal("check:6", c.Key); Assert.Equal("integration", c.Label); Assert.Equal(GoalConditionOutcome.Unknown, c.Outcome); Assert.Equal("reported_only", c.Reason); },
            c => { Assert.Equal("check:7", c.Key); Assert.Equal("mystery", c.Label); Assert.Equal(GoalConditionOutcome.Unknown, c.Outcome); Assert.Equal("unknown", c.Reason); });
    }

    [Fact]
    public void Effective_reruns_and_superseded_worker_processes_clear_stale_failures_and_ignore_foreign_evidence()
    {
        var snapshot = BaseSnapshot(new JsonObject
        {
            ["id"] = "alpha",
            ["name"] = "Alpha",
            ["goal"] = "Rerun checks",
            ["megaTaskId"] = "MT-1",
            ["megaTask"] = new JsonObject
            {
                ["id"] = "MT-1",
                ["projectId"] = "alpha",
                ["status"] = "COMPLETE",
                ["checkOutcomes"] = CheckOutcomes.Aggregate(
                [
                    Evidence("(worker process)", exitCode: 1, attemptId: "a1", subTaskId: "ST-1", megaTaskId: "MT-1"),
                    Evidence("dotnet test", exitCode: 1, attemptId: "a1", subTaskId: "ST-1", megaTaskId: "MT-1"),
                    Evidence("dotnet test", exitCode: 0, attemptId: "a1", subTaskId: "ST-1", megaTaskId: "MT-1"),
                    Evidence("npm test", exitCode: 1, attemptId: "a1", subTaskId: "ST-1", megaTaskId: "MT-1"),
                    Evidence("npm test", exitCode: 0, attemptId: "a2", subTaskId: "ST-1", megaTaskId: "MT-1"),
                    Evidence("foreign-attempt-fail", exitCode: 1, attemptId: "a-foreign"),
                    Evidence("foreign-result-fail", exitCode: 1, resultId: "R-foreign"),
                    Evidence("foreign-subtask-fail", exitCode: 1, subTaskId: "ST-foreign"),
                    Evidence("foreign-mega-fail", exitCode: 1, megaTaskId: "MT-other")
                ])
            },
            ["subTasks"] = new JsonArray(
                new JsonObject
                {
                    ["id"] = "ST-0",
                    ["megaTaskId"] = "MT-1",
                    ["title"] = "Build feature",
                    ["status"] = "COMPLETE",
                    ["assignedModelId"] = "opus"
                },
                new JsonObject
                {
                    ["id"] = "ST-1",
                    ["megaTaskId"] = "MT-1",
                    ["title"] = "Verify the work independently",
                    ["status"] = "COMPLETE",
                    ["assignedModelId"] = "astra",
                    ["attemptIds"] = new JsonArray("a1", "a2"),
                    ["resultId"] = "R-a2"
                })
        });
        snapshot["execution"] = new JsonObject
        {
            ["megaTasks"] = new JsonArray(
                new JsonObject { ["id"] = "MT-1", ["projectId"] = "alpha", ["status"] = "COMPLETE" },
                new JsonObject { ["id"] = "MT-other", ["projectId"] = "beta", ["status"] = "FAILED" }),
            ["results"] = new JsonArray(
                new JsonObject { ["resultId"] = "R-foreign", ["attemptId"] = "a-foreign", ["subTaskId"] = "ST-foreign", ["megaTaskId"] = "MT-other", ["projectId"] = "beta" })
        };

        var view = ProjectAndAssertUnchanged(snapshot, "alpha");
        Assert.Equal(GoalConditionOutcome.Passed, view.CheckSummaryOutcome);
        Assert.Collection(view.Conditions,
            c => { Assert.Equal("dotnet test", c.Label); Assert.Equal(GoalConditionOutcome.Passed, c.Outcome); },
            c => { Assert.Equal("npm test", c.Label); Assert.Equal(GoalConditionOutcome.Passed, c.Outcome); });
        Assert.Equal(GoalProgressStageState.Completed, view.Progress.Single(p => p.Kind == GoalProgressStageKind.Done).State);
    }

    [Fact]
    public void Completed_steps_and_positive_prose_do_not_manufacture_passing_conditions()
    {
        var snapshot = BaseSnapshot(new JsonObject
        {
            ["id"] = "alpha",
            ["name"] = "Alpha",
            ["goal"] = "No checkOutcomes recorded",
            ["megaTaskId"] = "MT-1",
            ["megaTask"] = new JsonObject
            {
                ["id"] = "MT-1",
                ["projectId"] = "alpha",
                ["status"] = "COMPLETE",
                ["leadSummary"] = "All 47 tests passed with exit code 0!"
            },
            ["subTasks"] = new JsonArray(
                new JsonObject { ["id"] = "ST-1", ["title"] = "Build", ["status"] = "COMPLETE", ["assignedModelId"] = "opus" },
                new JsonObject { ["id"] = "ST-2", ["title"] = "Verify the work independently", ["status"] = "COMPLETE", ["assignedModelId"] = "astra" }),
            ["results"] = new JsonArray(
                new JsonObject { ["subTaskId"] = "ST-1", ["status"] = "COMPLETE", ["summary"] = "Everything passed.", ["testsReported"] = 3 },
                new JsonObject { ["subTaskId"] = "ST-2", ["status"] = "COMPLETE", ["summary"] = "Verified: all checks passed.", ["testsReported"] = 5 })
        });

        var view = ProjectAndAssertUnchanged(snapshot, "alpha");
        Assert.Equal(GoalWorkState.Finished, view.WorkState);
        Assert.Empty(view.Conditions);
        Assert.Equal(GoalConditionOutcome.Unknown, view.CheckSummaryOutcome);
        Assert.Equal(GoalProgressStageState.Current, view.Progress.Single(p => p.Kind == GoalProgressStageKind.Verify).State);
        Assert.Equal(GoalProgressStageState.Pending, view.Progress.Single(p => p.Kind == GoalProgressStageKind.Done).State);

        // Reported-only pass must also stay Unknown and prevent Done from completing.
        snapshot["projects"]![0]!["checkOutcomes"] = CheckOutcomes.Aggregate(
            [Evidence("dotnet test", provenance: CheckOutcomes.Reported, status: "PASSED")]);
        var reportedView = ProjectAndAssertUnchanged(snapshot, "alpha");
        var cond = Assert.Single(reportedView.Conditions);
        Assert.Equal(GoalConditionOutcome.Unknown, cond.Outcome);
        Assert.Equal("reported_only", cond.Reason);
        Assert.Equal(GoalConditionOutcome.Unknown, reportedView.CheckSummaryOutcome);
        Assert.Equal(GoalProgressStageState.Current, reportedView.Progress.Single(p => p.Kind == GoalProgressStageKind.Verify).State);
        Assert.Equal(GoalProgressStageState.Pending, reportedView.Progress.Single(p => p.Kind == GoalProgressStageKind.Done).State);
    }

    [Fact]
    public void Condition_labels_redact_secrets_strip_private_paths_and_truncate_long_commands()
    {
        var projectFolder = Path.Combine(Path.GetTempPath(), "pw-sample-project");
        var privateFile = "/home/secretuser/private/spec.md";
        var windowsPrivateFile = @"C:\Users\secretuser\private\notes.txt";
        var longCommand = "dotnet test --filter " + new string('x', 160);
        var snapshot = BaseSnapshot(new JsonObject
        {
            ["id"] = "alpha",
            ["name"] = "Alpha",
            ["folder"] = projectFolder,
            ["goal"] = "Sanitize labels",
            ["megaTaskId"] = "MT-1",
            ["megaTask"] = new JsonObject { ["id"] = "MT-1", ["projectId"] = "alpha", ["status"] = "RUNNING" },
            ["checkOutcomes"] = new JsonObject
            {
                ["commands"] = new JsonArray(
                    new JsonObject { ["command"] = $"dotnet test \"{Path.Combine(projectFolder, "Tests.csproj")}\" Bearer sk-1234567890abcdef1234567890", ["outcome"] = CheckOutcomes.Passed, ["provenance"] = CheckOutcomes.Observed, ["exitCode"] = 0, ["required"] = true, ["runtime"] = true },
                    new JsonObject { ["command"] = $"cat {privateFile} {windowsPrivateFile}", ["outcome"] = CheckOutcomes.Passed, ["provenance"] = CheckOutcomes.Observed, ["exitCode"] = 0, ["required"] = true, ["runtime"] = true },
                    new JsonObject { ["command"] = "(worker process)", ["outcome"] = CheckOutcomes.Failed, ["provenance"] = CheckOutcomes.Observed, ["exitCode"] = 1, ["required"] = true, ["runtime"] = true },
                    new JsonObject { ["command"] = "(worker report summary)", ["outcome"] = CheckOutcomes.Passed, ["provenance"] = CheckOutcomes.Reported, ["required"] = true, ["runtime"] = true },
                    new JsonObject { ["command"] = longCommand, ["outcome"] = CheckOutcomes.Passed, ["provenance"] = CheckOutcomes.Observed, ["exitCode"] = 0, ["required"] = true, ["runtime"] = true })
            }
        });

        var view = ProjectAndAssertUnchanged(snapshot, "alpha");
        Assert.Equal(5, view.Conditions.Count);
        Assert.Contains("[project]", view.Conditions[0].Label);
        Assert.DoesNotContain(projectFolder, view.Conditions[0].Label);
        Assert.DoesNotContain("sk-1234567890abcdef1234567890", view.Conditions[0].Label);
        Assert.DoesNotContain("secretuser", view.Conditions[1].Label);
        Assert.Contains("spec.md", view.Conditions[1].Label);
        Assert.Contains("notes.txt", view.Conditions[1].Label);
        Assert.Equal("worker process", view.Conditions[2].Label);
        Assert.Equal("worker report", view.Conditions[3].Label);
        Assert.EndsWith("\u2026", view.Conditions[4].Label);
        Assert.True(view.Conditions[4].Label.Length <= 140);
    }

    [Fact]
    public void Team_resolves_all_roles_merges_duplicates_and_excludes_unassigned_roster_members()
    {
        var snapshot = BaseSnapshot(new JsonObject
        {
            ["id"] = "alpha",
            ["name"] = "Alpha",
            ["goal"] = "Team roles",
            ["orchestratorId"] = "grok",
            ["megaTaskId"] = "MT-1",
            ["megaTask"] = new JsonObject { ["id"] = "MT-1", ["projectId"] = "alpha", ["status"] = "RUNNING" },
            ["subTasks"] = new JsonArray(
                new JsonObject { ["id"] = "s1", ["type"] = "RESEARCH", ["title"] = "Explore docs", ["status"] = "COMPLETE", ["assignedModelId"] = "astra" },
                new JsonObject { ["id"] = "s2", ["title"] = "Build part 1", ["status"] = "COMPLETE", ["assignedModelId"] = "opus" },
                new JsonObject { ["id"] = "s3", ["title"] = "Build part 2", ["status"] = "RUNNING", ["assignedModelId"] = "opus" },
                new JsonObject { ["id"] = "s4", ["type"] = "AUDIT", ["title"] = "Review changes", ["status"] = "PENDING", ["assignedModelId"] = "opus" },
                new JsonObject { ["id"] = "s5", ["title"] = "Verify the work independently against the job", ["status"] = "PENDING", ["assignedModelId"] = "grok" })
        });
        snapshot["selectedOrchestratorId"] = "claude-lead";
        snapshot["orchestrators"] = JsonNode.Parse("""
        [
          { "id": "unused-lead", "label": "Unused Lead", "providerId": "codex" }
        ]
        """);

        var view = ProjectAndAssertUnchanged(snapshot, "alpha");
        Assert.Collection(view.Team,
            m =>
            {
                Assert.Equal("grok", m.ModelId);
                Assert.Equal("Grok 4.7", m.Label);
                Assert.Equal("grok", m.ProviderId);
                Assert.Equal("Grok", m.ProviderLabel);
                Assert.True(m.IsLead);
                Assert.True(m.IsAssigned);
                Assert.Equal([GoalMemberRole.Lead, GoalMemberRole.Verify], m.Roles);
            },
            m =>
            {
                Assert.Equal("astra", m.ModelId);
                Assert.Equal("GPT-6 Astra", m.Label);
                Assert.Equal("codex", m.ProviderId);
                Assert.Equal("ChatGPT", m.ProviderLabel);
                Assert.False(m.IsLead);
                Assert.True(m.IsAssigned);
                Assert.Equal([GoalMemberRole.Research], m.Roles);
            },
            m =>
            {
                Assert.Equal("opus", m.ModelId);
                Assert.Equal("Opus 5.5", m.Label);
                Assert.Equal("claude", m.ProviderId);
                Assert.Equal("Claude", m.ProviderLabel);
                Assert.False(m.IsLead);
                Assert.True(m.IsAssigned);
                Assert.Equal([GoalMemberRole.Build, GoalMemberRole.Review], m.Roles);
            });
        Assert.DoesNotContain(view.Team, m => m.ModelId is "gemini" or "bench-local" or "claude-lead" or "unused-lead");
    }

    [Fact]
    public void Team_reassignment_prefers_catalog_and_proposed_provider_over_stale_provider()
    {
        var snapshot = BaseSnapshot(new JsonObject
        {
            ["id"] = "alpha",
            ["name"] = "Alpha",
            ["goal"] = "Reassignment",
            ["megaTaskId"] = "MT-1",
            ["megaTask"] = new JsonObject { ["id"] = "MT-1", ["projectId"] = "alpha", ["status"] = "RUNNING" },
            ["subTasks"] = new JsonArray(
                new JsonObject
                {
                    ["id"] = "s1",
                    ["title"] = "Build 1",
                    ["status"] = "RUNNING",
                    ["assignedModelId"] = "gemini",
                    ["proposedProvider"] = "codex",
                    ["provider"] = "claude",
                    ["fallbackFrom"] = "opus"
                },
                new JsonObject
                {
                    ["id"] = "s2",
                    ["title"] = "Build 2",
                    ["status"] = "PENDING",
                    ["assignedModelId"] = "bare-model-a",
                    ["proposedProvider"] = "codex",
                    ["provider"] = "claude",
                    ["takeover"] = new JsonObject { ["fromModelId"] = "opus" }
                },
                new JsonObject
                {
                    ["id"] = "s3",
                    ["type"] = "AUDIT",
                    ["title"] = "Review",
                    ["status"] = "PENDING",
                    ["assignedModelId"] = "bare-model-b",
                    ["provider"] = "claude",
                    ["fallbackFrom"] = "opus"
                },
                new JsonObject
                {
                    ["id"] = "s4",
                    ["type"] = "RESEARCH",
                    ["title"] = "Research",
                    ["status"] = "PENDING",
                    ["assignedModelId"] = "bare-model-c",
                    ["provider"] = "claude"
                })
        });
        snapshot["models"]!.AsArray().Add(new JsonObject { ["id"] = "bare-model-a" });
        snapshot["models"]!.AsArray().Add(new JsonObject { ["id"] = "bare-model-b" });
        snapshot["models"]!.AsArray().Add(new JsonObject { ["id"] = "bare-model-c" });

        var view = ProjectAndAssertUnchanged(snapshot, "alpha");
        Assert.Collection(view.Team,
            m => Assert.Equal("grok", m.ModelId),
            m =>
            {
                Assert.Equal("gemini", m.ModelId);
                Assert.Equal("antigravity", m.ProviderId);
                Assert.Equal("Gemini", m.ProviderLabel);
            },
            m =>
            {
                Assert.Equal("bare-model-a", m.ModelId);
                Assert.Equal("bare-model-a", m.Label);
                Assert.Equal("codex", m.ProviderId);
                Assert.Equal("ChatGPT", m.ProviderLabel);
            },
            m =>
            {
                Assert.Equal("bare-model-b", m.ModelId);
                Assert.Equal("bare-model-b", m.Label);
                Assert.Equal("", m.ProviderId);
                Assert.Equal("", m.ProviderLabel);
            },
            m =>
            {
                Assert.Equal("bare-model-c", m.ModelId);
                Assert.Equal("bare-model-c", m.Label);
                Assert.Equal("claude", m.ProviderId);
                Assert.Equal("Claude", m.ProviderLabel);
            });
    }

    [Fact]
    public void Team_unknown_provider_unidentified_lead_and_unassigned_steps_use_neutral_fallback()
    {
        var snapshot = BaseSnapshot(new JsonObject
        {
            ["id"] = "alpha",
            ["name"] = "Alpha",
            ["goal"] = "Fallback attribution",
            ["leadLabel"] = "External Lead",
            ["megaTaskId"] = "MT-1",
            ["megaTask"] = new JsonObject { ["id"] = "MT-1", ["projectId"] = "alpha", ["status"] = "RUNNING" },
            ["subTasks"] = new JsonArray(
                new JsonObject { ["id"] = "s1", ["title"] = "Build unknown provider", ["status"] = "RUNNING", ["assignedModelId"] = "custom-1" },
                new JsonObject { ["id"] = "s2", ["title"] = "Build unassigned", ["status"] = "PENDING" },
                new JsonObject { ["id"] = "s3", ["title"] = "Verify the work independently", ["status"] = "PENDING" })
        });
        snapshot.AsObject().Remove("orchestratorId");
        snapshot["models"]!.AsArray().Add(new JsonObject { ["id"] = "custom-1", ["providerId"] = "mystery-vendor" });

        var view = ProjectAndAssertUnchanged(snapshot, "alpha");
        Assert.Collection(view.Team,
            m =>
            {
                Assert.Equal("", m.ModelId);
                Assert.Equal("External Lead", m.Label);
                Assert.Equal("", m.ProviderId);
                Assert.Equal("", m.ProviderLabel);
                Assert.True(m.IsLead);
                Assert.False(m.IsAssigned);
                Assert.Equal([GoalMemberRole.Lead], m.Roles);
            },
            m =>
            {
                Assert.Equal("custom-1", m.ModelId);
                Assert.Equal("custom-1", m.Label);
                Assert.Equal("mystery-vendor", m.ProviderId);
                Assert.Equal("", m.ProviderLabel);
                Assert.False(m.IsLead);
                Assert.True(m.IsAssigned);
                Assert.Equal([GoalMemberRole.Build], m.Roles);
            },
            m =>
            {
                Assert.Equal("", m.ModelId);
                Assert.Equal("", m.Label);
                Assert.Equal("", m.ProviderId);
                Assert.Equal("", m.ProviderLabel);
                Assert.False(m.IsLead);
                Assert.False(m.IsAssigned);
                Assert.Equal([GoalMemberRole.Build, GoalMemberRole.Verify], m.Roles);
            });

        // "None yet" leadLabel must not emit a lead entry; selectedOrchestratorId overrides root orchestratorId.
        snapshot["projects"]![0]!["leadLabel"] = "None yet";
        var noneYetView = ProjectAndAssertUnchanged(snapshot, "alpha");
        Assert.DoesNotContain(noneYetView.Team, m => m.IsLead);

        snapshot["orchestratorId"] = "grok";
        snapshot["selectedOrchestratorId"] = "claude-lead";
        var selectedLeadView = ProjectAndAssertUnchanged(snapshot, "alpha");
        var lead = Assert.Single(selectedLeadView.Team, m => m.IsLead);
        Assert.Equal("claude-lead", lead.ModelId);
        Assert.Equal("Claude Lead", lead.Label);
    }

    [Fact]
    public void Team_tolerates_lead_and_assignee_ids_absent_from_every_catalog()
    {
        var snapshot = BaseSnapshot(new JsonObject
        {
            ["id"] = "alpha",
            ["name"] = "Alpha",
            ["goal"] = "Uncatalogued attribution",
            ["orchestratorId"] = "retired-lead",
            ["megaTaskId"] = "MT-1",
            ["megaTask"] = new JsonObject { ["id"] = "MT-1", ["projectId"] = "alpha", ["status"] = "RUNNING" },
            ["subTasks"] = new JsonArray(
                new JsonObject { ["id"] = "s1", ["title"] = "Build", ["status"] = "RUNNING", ["assignedModelId"] = "retired-worker" },
                new JsonObject { ["id"] = "s2", ["title"] = "Verify the work independently", ["status"] = "PENDING",
                    ["assignedModelId"] = "retired-verifier", ["proposedProvider"] = "codex" })
        });

        var view = ProjectAndAssertUnchanged(snapshot, "alpha");
        Assert.Collection(view.Team,
            m => { Assert.Equal("retired-lead", m.ModelId); Assert.Equal("retired-lead", m.Label); Assert.Equal("", m.ProviderId); Assert.Equal("", m.ProviderLabel); Assert.True(m.IsLead); },
            m => { Assert.Equal("retired-worker", m.ModelId); Assert.Equal("retired-worker", m.Label); Assert.Equal("", m.ProviderId); Assert.Equal("", m.ProviderLabel); Assert.Equal([GoalMemberRole.Build], m.Roles); },
            m => { Assert.Equal("retired-verifier", m.ModelId); Assert.Equal("codex", m.ProviderId); Assert.Equal("ChatGPT", m.ProviderLabel); Assert.Equal([GoalMemberRole.Verify], m.Roles); });
    }

    [Fact]
    public void Progress_for_proposed_and_running_work_orders_stages_and_tracks_step_counts()
    {
        var snapshot = BaseSnapshot(new JsonObject
        {
            ["id"] = "alpha",
            ["name"] = "Alpha",
            ["goal"] = "Deliver feature",
            ["status"] = "needs_approval",
            ["megaTaskId"] = "MT-1",
            ["megaTask"] = new JsonObject { ["id"] = "MT-1", ["projectId"] = "alpha", ["status"] = "READY_FOR_APPROVAL" },
            ["subTasks"] = new JsonArray(
                new JsonObject { ["id"] = "s1", ["type"] = "RESEARCH", ["title"] = "Research", ["status"] = "PENDING", ["assignedModelId"] = "astra" },
                new JsonObject { ["id"] = "s2", ["title"] = "Build A", ["status"] = "PENDING", ["assignedModelId"] = "opus" },
                new JsonObject { ["id"] = "s3", ["title"] = "Build B", ["status"] = "PENDING", ["assignedModelId"] = "gemini" },
                new JsonObject { ["id"] = "s4", ["type"] = "AUDIT", ["title"] = "Review", ["status"] = "PENDING", ["assignedModelId"] = "opus" },
                new JsonObject { ["id"] = "s5", ["title"] = "Verify the work independently", ["status"] = "PENDING", ["assignedModelId"] = "astra" })
        });

        var proposed = ProjectAndAssertUnchanged(snapshot, "alpha");
        Assert.Equal(GoalWorkState.Proposed, proposed.WorkState);
        Assert.Equal("READY_FOR_APPROVAL", proposed.WorkStatus);
        Assert.Equal(0, proposed.CompletedSteps);
        Assert.Equal(5, proposed.TotalSteps);
        Assert.Collection(proposed.Progress,
            s => { Assert.Equal(GoalProgressStageKind.Goal, s.Kind); Assert.Equal(GoalProgressStageState.Completed, s.State); },
            s => { Assert.Equal(GoalProgressStageKind.Research, s.Kind); Assert.Equal(GoalProgressStageState.Pending, s.State); Assert.Equal((0, 1), (s.CompletedSteps, s.TotalSteps)); },
            s => { Assert.Equal(GoalProgressStageKind.Build, s.Kind); Assert.Equal(GoalProgressStageState.Pending, s.State); Assert.Equal((0, 2), (s.CompletedSteps, s.TotalSteps)); },
            s => { Assert.Equal(GoalProgressStageKind.Review, s.Kind); Assert.Equal(GoalProgressStageState.Pending, s.State); Assert.Equal((0, 1), (s.CompletedSteps, s.TotalSteps)); },
            s => { Assert.Equal(GoalProgressStageKind.Verify, s.Kind); Assert.Equal(GoalProgressStageState.Pending, s.State); Assert.Equal((0, 1), (s.CompletedSteps, s.TotalSteps)); },
            s => { Assert.Equal(GoalProgressStageKind.Done, s.Kind); Assert.Equal(GoalProgressStageState.Pending, s.State); });

        // Active with all steps pending highlights first incomplete stage.
        snapshot["projects"]![0]!["megaTask"]!["status"] = "WATCHING";
        var watching = ProjectAndAssertUnchanged(snapshot, "alpha");
        Assert.Equal(GoalWorkState.Active, watching.WorkState);
        Assert.Equal(GoalProgressStageState.Current, watching.Progress[1].State);
        Assert.Equal(GoalProgressStageState.Pending, watching.Progress[2].State);

        // Active with Research complete and Build running.
        snapshot["projects"]![0]!["megaTask"]!["status"] = "RUNNING";
        snapshot["projects"]![0]!["subTasks"]![0]!["status"] = "COMPLETE";
        snapshot["projects"]![0]!["subTasks"]![1]!["status"] = "COMPLETE";
        snapshot["projects"]![0]!["subTasks"]![2]!["status"] = "RUNNING";
        var running = ProjectAndAssertUnchanged(snapshot, "alpha");
        Assert.Equal(GoalWorkState.Active, running.WorkState);
        Assert.Equal(2, running.CompletedSteps);
        Assert.Equal(5, running.TotalSteps);
        Assert.Collection(running.Progress,
            s => { Assert.Equal(GoalProgressStageKind.Goal, s.Kind); Assert.Equal(GoalProgressStageState.Completed, s.State); },
            s => { Assert.Equal(GoalProgressStageKind.Research, s.Kind); Assert.Equal(GoalProgressStageState.Completed, s.State); Assert.Equal((1, 1), (s.CompletedSteps, s.TotalSteps)); },
            s => { Assert.Equal(GoalProgressStageKind.Build, s.Kind); Assert.Equal(GoalProgressStageState.Current, s.State); Assert.Equal((1, 2), (s.CompletedSteps, s.TotalSteps)); },
            s => { Assert.Equal(GoalProgressStageKind.Review, s.Kind); Assert.Equal(GoalProgressStageState.Pending, s.State); },
            s => { Assert.Equal(GoalProgressStageKind.Verify, s.Kind); Assert.Equal(GoalProgressStageState.Pending, s.State); },
            s => { Assert.Equal(GoalProgressStageKind.Done, s.Kind); Assert.Equal(GoalProgressStageState.Pending, s.State); });
    }

    [Fact]
    public void Progress_for_waiting_and_failed_work_highlights_stopped_or_failed_stage()
    {
        var waitingSnapshot = BaseSnapshot(new JsonObject
        {
            ["id"] = "alpha",
            ["name"] = "Alpha",
            ["goal"] = "Waiting work",
            ["megaTaskId"] = "MT-1",
            ["megaTask"] = new JsonObject { ["id"] = "MT-1", ["projectId"] = "alpha", ["status"] = "PAUSED" },
            ["subTasks"] = new JsonArray(
                new JsonObject { ["id"] = "s1", ["title"] = "Build", ["status"] = "COMPLETE", ["assignedModelId"] = "opus" },
                new JsonObject { ["id"] = "s2", ["title"] = "Verify the work independently", ["status"] = "BLOCKED", ["assignedModelId"] = "astra" })
        });

        var waiting = ProjectAndAssertUnchanged(waitingSnapshot, "alpha");
        Assert.Equal(GoalWorkState.Stopped, waiting.WorkState);
        Assert.Equal("PAUSED", waiting.WorkStatus);
        Assert.Collection(waiting.Progress,
            s => { Assert.Equal(GoalProgressStageKind.Goal, s.Kind); Assert.Equal(GoalProgressStageState.Completed, s.State); },
            s => { Assert.Equal(GoalProgressStageKind.Build, s.Kind); Assert.Equal(GoalProgressStageState.Completed, s.State); },
            s => { Assert.Equal(GoalProgressStageKind.Verify, s.Kind); Assert.Equal(GoalProgressStageState.Current, s.State); },
            s => { Assert.Equal(GoalProgressStageKind.Done, s.Kind); Assert.Equal(GoalProgressStageState.Pending, s.State); });

        // Failed Build step becomes Current even when an earlier Research step is still Pending.
        var failedSnapshot = BaseSnapshot(new JsonObject
        {
            ["id"] = "alpha",
            ["name"] = "Alpha",
            ["goal"] = "Failed work",
            ["megaTaskId"] = "MT-2",
            ["megaTask"] = new JsonObject { ["id"] = "MT-2", ["projectId"] = "alpha", ["status"] = "FAILED" },
            ["subTasks"] = new JsonArray(
                new JsonObject { ["id"] = "s1", ["type"] = "RESEARCH", ["title"] = "Research", ["status"] = "PENDING", ["assignedModelId"] = "astra" },
                new JsonObject { ["id"] = "s2", ["title"] = "Build", ["status"] = "FAILED", ["assignedModelId"] = "opus" },
                new JsonObject { ["id"] = "s3", ["title"] = "Verify the work independently", ["status"] = "PENDING", ["assignedModelId"] = "astra" })
        });

        var failed = ProjectAndAssertUnchanged(failedSnapshot, "alpha");
        Assert.Equal(GoalWorkState.Stopped, failed.WorkState);
        Assert.Equal("FAILED", failed.WorkStatus);
        Assert.Collection(failed.Progress,
            s => { Assert.Equal(GoalProgressStageKind.Goal, s.Kind); Assert.Equal(GoalProgressStageState.Completed, s.State); },
            s => { Assert.Equal(GoalProgressStageKind.Research, s.Kind); Assert.Equal(GoalProgressStageState.Pending, s.State); },
            s => { Assert.Equal(GoalProgressStageKind.Build, s.Kind); Assert.Equal(GoalProgressStageState.Current, s.State); },
            s => { Assert.Equal(GoalProgressStageKind.Verify, s.Kind); Assert.Equal(GoalProgressStageState.Pending, s.State); },
            s => { Assert.Equal(GoalProgressStageKind.Done, s.Kind); Assert.Equal(GoalProgressStageState.Pending, s.State); });
    }

    [Fact]
    public void Progress_for_checking_and_finished_work_requires_observed_passing_checks_for_done()
    {
        var snapshot = BaseSnapshot(new JsonObject
        {
            ["id"] = "alpha",
            ["name"] = "Alpha",
            ["goal"] = "Verify and finish",
            ["megaTaskId"] = "MT-1",
            ["megaTask"] = new JsonObject { ["id"] = "MT-1", ["projectId"] = "alpha", ["status"] = "RUNNING" },
            ["subTasks"] = new JsonArray(
                new JsonObject { ["id"] = "s1", ["title"] = "Build", ["status"] = "COMPLETE", ["assignedModelId"] = "opus" },
                new JsonObject { ["id"] = "s2", ["title"] = "Verify the work independently", ["status"] = "COMPLETE", ["assignedModelId"] = "astra" }),
            ["results"] = new JsonArray(
                new JsonObject
                {
                    ["resultId"] = "r2",
                    ["subTaskId"] = "s2",
                    ["megaTaskId"] = "MT-1",
                    ["checkOutcomes"] = CheckOutcomes.Aggregate([Evidence("dotnet test", exitCode: 1)])
                })
        });

        // Checking while Active with failed check outcomes keeps Verify Current and Done Pending.
        var checkingActive = ProjectAndAssertUnchanged(snapshot, "alpha");
        Assert.Equal(GoalWorkState.Active, checkingActive.WorkState);
        Assert.Equal(GoalConditionOutcome.Failed, checkingActive.CheckSummaryOutcome);
        Assert.Collection(checkingActive.Progress,
            s => { Assert.Equal(GoalProgressStageKind.Goal, s.Kind); Assert.Equal(GoalProgressStageState.Completed, s.State); },
            s => { Assert.Equal(GoalProgressStageKind.Build, s.Kind); Assert.Equal(GoalProgressStageState.Completed, s.State); },
            s => { Assert.Equal(GoalProgressStageKind.Verify, s.Kind); Assert.Equal(GoalProgressStageState.Current, s.State); },
            s => { Assert.Equal(GoalProgressStageKind.Done, s.Kind); Assert.Equal(GoalProgressStageState.Pending, s.State); });

        // Finished with DidNotRun (Unknown) check outcome also keeps Verify Current and Done Pending.
        snapshot["projects"]![0]!["megaTask"]!["status"] = "COMPLETE";
        snapshot["projects"]![0]!["results"]![0]!["checkOutcomes"] = CheckOutcomes.Aggregate([Evidence("dotnet test", exitCode: 127)]);
        var checkingFinished = ProjectAndAssertUnchanged(snapshot, "alpha");
        Assert.Equal(GoalWorkState.Finished, checkingFinished.WorkState);
        Assert.Equal(GoalConditionOutcome.Unknown, checkingFinished.CheckSummaryOutcome);
        Assert.Equal(GoalProgressStageState.Current, checkingFinished.Progress.Single(p => p.Kind == GoalProgressStageKind.Verify).State);
        Assert.Equal(GoalProgressStageState.Pending, checkingFinished.Progress.Single(p => p.Kind == GoalProgressStageKind.Done).State);

        // Finished with observed exitCode 0 marks Verify and Done Completed.
        snapshot["projects"]![0]!["results"]![0]!["checkOutcomes"] = CheckOutcomes.Aggregate([Evidence("dotnet test", exitCode: 0)]);
        var finished = ProjectAndAssertUnchanged(snapshot, "alpha");
        Assert.Equal(GoalWorkState.Finished, finished.WorkState);
        Assert.Equal(GoalConditionOutcome.Passed, finished.CheckSummaryOutcome);
        Assert.Collection(finished.Progress,
            s => { Assert.Equal(GoalProgressStageKind.Goal, s.Kind); Assert.Equal(GoalProgressStageState.Completed, s.State); },
            s => { Assert.Equal(GoalProgressStageKind.Build, s.Kind); Assert.Equal(GoalProgressStageState.Completed, s.State); Assert.Equal((1, 1), (s.CompletedSteps, s.TotalSteps)); },
            s => { Assert.Equal(GoalProgressStageKind.Verify, s.Kind); Assert.Equal(GoalProgressStageState.Completed, s.State); Assert.Equal((1, 1), (s.CompletedSteps, s.TotalSteps)); },
            s => { Assert.Equal(GoalProgressStageKind.Done, s.Kind); Assert.Equal(GoalProgressStageState.Completed, s.State); });
    }

    [Fact]
    public void Progress_for_verify_only_finished_work_has_no_empty_build_stage_and_completes()
    {
        var snapshot = BaseSnapshot(new JsonObject
        {
            ["id"] = "alpha",
            ["name"] = "Alpha",
            ["goal"] = "Verify only",
            ["megaTaskId"] = "MT-1",
            ["megaTask"] = new JsonObject { ["id"] = "MT-1", ["projectId"] = "alpha", ["status"] = "COMPLETE" },
            ["subTasks"] = new JsonArray(
                new JsonObject { ["id"] = "s1", ["title"] = "Verify the work independently", ["status"] = "COMPLETE", ["assignedModelId"] = "astra" }),
            ["results"] = new JsonArray(
                new JsonObject
                {
                    ["resultId"] = "r1",
                    ["subTaskId"] = "s1",
                    ["megaTaskId"] = "MT-1",
                    ["checkOutcomes"] = CheckOutcomes.Aggregate([Evidence("dotnet test", exitCode: 0)])
                })
        });

        var view = ProjectAndAssertUnchanged(snapshot, "alpha");
        Assert.Equal(GoalConditionOutcome.Passed, view.CheckSummaryOutcome);
        Assert.Collection(view.Progress,
            s => { Assert.Equal(GoalProgressStageKind.Goal, s.Kind); Assert.Equal(GoalProgressStageState.Completed, s.State); },
            s => { Assert.Equal(GoalProgressStageKind.Verify, s.Kind); Assert.Equal(GoalProgressStageState.Completed, s.State); Assert.Equal((1, 1), (s.CompletedSteps, s.TotalSteps)); },
            s => { Assert.Equal(GoalProgressStageKind.Done, s.Kind); Assert.Equal(GoalProgressStageState.Completed, s.State); });
    }

    const string InlineCheckScript = "python3 - <<'PY'\nfrom pathlib import Path\nnote = Path('docs/notes.md').read_bytes()\nassert note.count(b'approval') == 1\nassert b'MIT' in note\nPY";

    static JsonObject ActiveProjectWithEvidence(params JsonObject[] entries) => BaseSnapshot(new JsonObject
    {
        ["id"] = "alpha",
        ["name"] = "Alpha",
        ["goal"] = "Inline script regression checks",
        ["megaTaskId"] = "MT-1",
        ["megaTask"] = new JsonObject { ["id"] = "MT-1", ["projectId"] = "alpha", ["status"] = "COMPLETE" },
        ["subTasks"] = new JsonArray(
            new JsonObject { ["id"] = "s1", ["title"] = "Build", ["status"] = "COMPLETE", ["assignedModelId"] = "opus" },
            new JsonObject { ["id"] = "s2", ["title"] = "Verify the work independently", ["status"] = "COMPLETE", ["assignedModelId"] = "astra" }),
        ["checkOutcomes"] = CheckOutcomes.Aggregate(entries)
    });

    [Theory]
    [InlineData("corrected")]
    [InlineData("verified")]
    [InlineData("ownRun")]
    [InlineData("inlineCVerified")]
    public void Inline_script_failures_settled_by_correction_verification_or_own_run_pass(string settlement)
    {
        var entries = new List<JsonObject>();
        if (settlement == "inlineCVerified")
        {
            entries.Add(Evidence("python3 -c \"assert 'x' in open('a.md').read()\"", exitCode: 1, attemptId: "a1", output: "AssertionError"));
            entries.Add(Evidence("dotnet test", exitCode: 0, attemptId: "a2", output: "Passed", verification: true));
        }
        else
        {
            entries.Add(Evidence(InlineCheckScript, exitCode: 1, attemptId: "a1", output: "AssertionError"));
            if (settlement == "corrected")
                entries.Add(Evidence(InlineCheckScript.Replace("== 1", "== 2"), exitCode: 0, attemptId: "a1", output: "ok"));
            else if (settlement == "verified")
                entries.Add(Evidence("dotnet test", exitCode: 0, attemptId: "a2", output: "Passed", verification: true));
            else
                entries.Add(Evidence("dotnet test", exitCode: 0, attemptId: "a2", output: "Passed", ownRun: true));
        }

        var view = ProjectAndAssertUnchanged(ActiveProjectWithEvidence(entries.ToArray()), "alpha");
        Assert.Equal(GoalConditionOutcome.Passed, view.CheckSummaryOutcome);
        Assert.All(view.Conditions, c => Assert.Equal(GoalConditionOutcome.Passed, c.Outcome));
        Assert.Equal(GoalProgressStageState.Completed, view.Progress.Single(p => p.Kind == GoalProgressStageKind.Done).State);
    }

    [Theory]
    [InlineData("unsettled")]
    [InlineData("unrelatedScript")]
    [InlineData("subprocessScript")]
    [InlineData("trailingCommand")]
    [InlineData("projectTestAfterVerification")]
    [InlineData("projectTestAfterOwnRun")]
    public void Unrelated_or_genuine_project_failures_remain_visible_and_block_completion(string scenario)
    {
        var entries = new List<JsonObject>();
        switch (scenario)
        {
            case "unsettled":
                entries.Add(Evidence(InlineCheckScript, exitCode: 1, attemptId: "a1", output: "AssertionError"));
                break;
            case "unrelatedScript":
                entries.Add(Evidence(InlineCheckScript, exitCode: 1, attemptId: "a1", output: "AssertionError"));
                entries.Add(Evidence("python3 - <<'PY'\nprint('one')\nprint('two')\nprint('three')\nPY", exitCode: 0, attemptId: "a1", output: "ok"));
                break;
            case "subprocessScript":
                entries.Add(Evidence("python3 - <<'PY'\nimport subprocess\nsubprocess.run(['npm', 'test'], check=True)\nPY", exitCode: 1, attemptId: "a1", output: "failed"));
                entries.Add(Evidence("dotnet test", exitCode: 0, attemptId: "a2", output: "Passed", verification: true));
                break;
            case "trailingCommand":
                entries.Add(Evidence(InlineCheckScript + "\nnpm test\nPY", exitCode: 1, attemptId: "a1", output: "failed"));
                entries.Add(Evidence("dotnet test", exitCode: 0, attemptId: "a2", output: "Passed", verification: true));
                break;
            case "projectTestAfterVerification":
                entries.Add(Evidence("npm test", exitCode: 1, attemptId: "a1", output: "1 failing"));
                entries.Add(Evidence("dotnet test", exitCode: 0, attemptId: "a2", output: "Passed", verification: true));
                break;
            case "projectTestAfterOwnRun":
                entries.Add(Evidence("npm test", exitCode: 1, attemptId: "a1", output: "1 failing"));
                entries.Add(Evidence("dotnet test", exitCode: 0, attemptId: "a2", output: "Passed", ownRun: true));
                break;
        }

        var view = ProjectAndAssertUnchanged(ActiveProjectWithEvidence(entries.ToArray()), "alpha");
        Assert.Equal(GoalConditionOutcome.Failed, view.CheckSummaryOutcome);
        Assert.Contains(view.Conditions, c => c.Outcome == GoalConditionOutcome.Failed);
        Assert.Equal(GoalProgressStageState.Current, view.Progress.Single(p => p.Kind == GoalProgressStageKind.Verify).State);
        Assert.Equal(GoalProgressStageState.Pending, view.Progress.Single(p => p.Kind == GoalProgressStageKind.Done).State);
    }

    [Fact]
    public void Prefix_overlapping_project_ids_and_contradictory_ownership_stay_isolated()
    {
        var snapshot = BaseSnapshot(
            new JsonObject
            {
                ["id"] = "proj",
                ["name"] = "Short",
                ["goal"] = "Short project goal",
                ["megaTaskId"] = "MT-short",
                ["megaTask"] = new JsonObject { ["id"] = "MT-short", ["projectId"] = "proj", ["status"] = "RUNNING" },
                ["subTasks"] = new JsonArray(
                    new JsonObject { ["id"] = "s-short", ["megaTaskId"] = "MT-short", ["projectId"] = "proj", ["title"] = "Build short", ["status"] = "RUNNING", ["assignedModelId"] = "opus" },
                    new JsonObject { ["id"] = "s-wrong-proj", ["megaTaskId"] = "MT-short", ["projectId"] = "proj-2", ["title"] = "Foreign step", ["status"] = "COMPLETE", ["assignedModelId"] = "gemini" },
                    new JsonObject { ["id"] = "s-wrong-mega", ["megaTaskId"] = "MT-other", ["projectId"] = "proj", ["title"] = "Other work", ["status"] = "COMPLETE", ["assignedModelId"] = "astra" }),
                ["results"] = new JsonArray(
                    new JsonObject
                    {
                        ["resultId"] = "r-short",
                        ["megaTaskId"] = "MT-short",
                        ["projectId"] = "proj",
                        ["subTaskId"] = "s-short",
                        ["checkOutcomes"] = CheckOutcomes.Aggregate(
                        [
                            Evidence("short-ok", exitCode: 0, attemptId: "a-short", subTaskId: "s-short", megaTaskId: "MT-short", projectId: "proj"),
                            Evidence("raw-foreign-fail", exitCode: 1, projectId: "proj-2")
                        ])
                    },
                    new JsonObject
                    {
                        ["resultId"] = "r-wrong-proj",
                        ["megaTaskId"] = "MT-short",
                        ["projectId"] = "proj-2",
                        ["subTaskId"] = "s-short",
                        ["checkOutcomes"] = CheckOutcomes.Aggregate([Evidence("wrong-proj-fail", exitCode: 1)])
                    })
            },
            new JsonObject
            {
                ["id"] = "proj-2",
                ["name"] = "Long",
                ["goal"] = "Long project goal",
                ["megaTaskId"] = "MT-long",
                ["megaTask"] = new JsonObject { ["id"] = "MT-long", ["projectId"] = "proj-2", ["status"] = "FAILED" }
            });

        var view = ProjectAndAssertUnchanged(snapshot, "proj");
        Assert.Equal("proj", view.ProjectId);
        Assert.Equal("Short project goal", view.Goal);
        Assert.Equal("MT-short", view.WorkId);
        Assert.Equal(0, view.CompletedSteps);
        Assert.Equal(1, view.TotalSteps);
        Assert.Equal(["grok", "opus"], view.Team.Select(m => m.ModelId));
        var cond = Assert.Single(view.Conditions);
        Assert.Equal("short-ok", cond.Label);
        Assert.Equal(GoalConditionOutcome.Passed, cond.Outcome);

        // Contradictory megaTask.projectId inside row["proj"] yields no active work or conditions.
        var badMega = snapshot.DeepClone();
        badMega["projects"]![0]!["megaTask"]!["projectId"] = "proj-2";
        var badMegaView = ProjectAndAssertUnchanged(badMega, "proj");
        Assert.Equal(GoalWorkState.None, badMegaView.WorkState);
        Assert.Equal("", badMegaView.WorkId);
        Assert.Empty(badMegaView.Conditions);
    }

    [Fact]
    public void Worker_process_failure_remains_visible_when_incomplete_or_on_latest_attempt()
    {
        var incomplete = BaseSnapshot(new JsonObject
        {
            ["id"] = "alpha",
            ["name"] = "Alpha",
            ["goal"] = "Incomplete worker process",
            ["megaTaskId"] = "MT-1",
            ["megaTask"] = new JsonObject { ["id"] = "MT-1", ["projectId"] = "alpha", ["status"] = "FAILED" },
            ["subTasks"] = new JsonArray(
                new JsonObject { ["id"] = "ST-1", ["megaTaskId"] = "MT-1", ["title"] = "Build", ["status"] = "FAILED", ["attemptIds"] = new JsonArray("a1", "a2") },
                new JsonObject { ["id"] = "ST-2", ["megaTaskId"] = "MT-1", ["title"] = "Verify the work independently", ["status"] = "COMPLETE", ["attemptIds"] = new JsonArray("a3") }),
            ["checkOutcomes"] = CheckOutcomes.Aggregate(
            [
                Evidence("(worker process)", exitCode: 1, attemptId: "a1", subTaskId: "ST-1", megaTaskId: "MT-1"),
                Evidence("dotnet test", exitCode: 0, attemptId: "a3", subTaskId: "ST-2", megaTaskId: "MT-1")
            ])
        });
        var incompleteView = ProjectAndAssertUnchanged(incomplete, "alpha");
        Assert.Equal(GoalConditionOutcome.Failed, incompleteView.CheckSummaryOutcome);
        Assert.Contains(incompleteView.Conditions, c => c.Label == "worker process" && c.Outcome == GoalConditionOutcome.Failed);

        // When ST-1 is COMPLETE on a2, WithoutSupersededWorkerProcesses clears a1's wrapper failure.
        var superseded = incomplete.DeepClone();
        superseded["projects"]![0]!["megaTask"]!["status"] = "COMPLETE";
        superseded["projects"]![0]!["subTasks"]![0]!["status"] = "COMPLETE";
        var supersededView = ProjectAndAssertUnchanged(superseded, "alpha");
        Assert.Equal(GoalConditionOutcome.Passed, supersededView.CheckSummaryOutcome);
        Assert.DoesNotContain(supersededView.Conditions, c => c.Label == "worker process");

        // A worker process failure on the latest attempt a2 stays visible even when ST-1 is COMPLETE.
        var latestFail = superseded.DeepClone();
        latestFail["projects"]![0]!["checkOutcomes"] = CheckOutcomes.Aggregate(
        [
            Evidence("(worker process)", exitCode: 1, attemptId: "a1", subTaskId: "ST-1", megaTaskId: "MT-1"),
            Evidence("(worker process)", exitCode: 1, attemptId: "a2", subTaskId: "ST-1", megaTaskId: "MT-1"),
            Evidence("dotnet test", exitCode: 0, attemptId: "a2", subTaskId: "ST-1", megaTaskId: "MT-1")
        ]);
        var latestFailView = ProjectAndAssertUnchanged(latestFail, "alpha");
        Assert.Equal(GoalConditionOutcome.Failed, latestFailView.CheckSummaryOutcome);
        Assert.Single(latestFailView.Conditions, c => c.Label == "worker process" && c.Outcome == GoalConditionOutcome.Failed);
    }

    [Fact]
    public void Command_only_check_outcomes_enforce_observed_exit_and_only_differs_semantics()
    {
        var snapshot = BaseSnapshot(new JsonObject
        {
            ["id"] = "alpha",
            ["name"] = "Alpha",
            ["goal"] = "Command-only outcomes",
            ["megaTaskId"] = "MT-1",
            ["megaTask"] = new JsonObject { ["id"] = "MT-1", ["projectId"] = "alpha", ["status"] = "COMPLETE" },
            ["checkOutcomes"] = new JsonObject
            {
                ["commands"] = new JsonArray(
                    new JsonObject { ["command"] = "no-exit", ["outcome"] = CheckOutcomes.Passed, ["provenance"] = CheckOutcomes.Observed, ["required"] = true, ["runtime"] = true },
                    new JsonObject { ["command"] = "wrong-exit", ["outcome"] = CheckOutcomes.Passed, ["provenance"] = CheckOutcomes.Observed, ["exitCode"] = 1, ["required"] = true, ["runtime"] = true },
                    new JsonObject { ["command"] = "launch-fail", ["outcome"] = CheckOutcomes.Passed, ["provenance"] = CheckOutcomes.Observed, ["launchFailed"] = true, ["required"] = true, ["runtime"] = true },
                    new JsonObject { ["command"] = "timed-out", ["outcome"] = CheckOutcomes.Passed, ["provenance"] = CheckOutcomes.Observed, ["timedOut"] = true, ["required"] = true, ["runtime"] = true },
                    new JsonObject { ["command"] = "git diff --no-index --check -- /dev/null clean.ts", ["outcome"] = CheckOutcomes.Passed, ["provenance"] = CheckOutcomes.Observed, ["exitCode"] = 1, ["required"] = true, ["runtime"] = true, ["rawEvidence"] = new JsonObject { ["output"] = "" } },
                    new JsonObject { ["command"] = "git diff --no-index --check -- /dev/null dirty.ts", ["outcome"] = CheckOutcomes.Passed, ["provenance"] = CheckOutcomes.Observed, ["exitCode"] = 1, ["required"] = true, ["runtime"] = true, ["rawEvidence"] = new JsonObject { ["output"] = "dirty.ts:1: trailing whitespace." } },
                    new JsonObject { ["command"] = "git diff --no-index --check -- /dev/null bad.ts", ["outcome"] = CheckOutcomes.Passed, ["provenance"] = CheckOutcomes.Observed, ["exitCode"] = 3, ["required"] = true, ["runtime"] = true },
                    new JsonObject { ["command"] = "foreign-cmd", ["outcome"] = CheckOutcomes.Failed, ["provenance"] = CheckOutcomes.Observed, ["exitCode"] = 1, ["projectId"] = "beta", ["required"] = true, ["runtime"] = true })
            }
        });

        var view = ProjectAndAssertUnchanged(snapshot, "alpha");
        Assert.Equal(GoalConditionOutcome.Failed, view.CheckSummaryOutcome);
        Assert.Collection(view.Conditions,
            c => { Assert.Equal("no-exit", c.Label); Assert.Equal(GoalConditionOutcome.Unknown, c.Outcome); Assert.Equal("reported_only", c.Reason); },
            c => { Assert.Equal("wrong-exit", c.Label); Assert.Equal(GoalConditionOutcome.Failed, c.Outcome); Assert.Equal("failed", c.Reason); },
            c => { Assert.Equal("launch-fail", c.Label); Assert.Equal(GoalConditionOutcome.Unknown, c.Outcome); Assert.Equal("did_not_run", c.Reason); },
            c => { Assert.Equal("timed-out", c.Label); Assert.Equal(GoalConditionOutcome.Failed, c.Outcome); Assert.Equal("timed_out", c.Reason); },
            c => { Assert.Equal("git diff --no-index --check -- /dev/null clean.ts", c.Label); Assert.Equal(GoalConditionOutcome.Passed, c.Outcome); Assert.Equal("observed_pass", c.Reason); },
            c => { Assert.Equal("git diff --no-index --check -- /dev/null dirty.ts", c.Label); Assert.Equal(GoalConditionOutcome.Failed, c.Outcome); Assert.Equal("failed", c.Reason); },
            c => { Assert.Equal("git diff --no-index --check -- /dev/null bad.ts", c.Label); Assert.Equal(GoalConditionOutcome.Failed, c.Outcome); Assert.Equal("failed", c.Reason); });
    }

    [Theory]
    [InlineData("PROPOSED", null, GoalWorkState.Proposed)]
    [InlineData("READY_FOR_APPROVAL", null, GoalWorkState.Proposed)]
    [InlineData(null, "needs_approval", GoalWorkState.Proposed)]
    [InlineData("RUNNING", null, GoalWorkState.Active)]
    [InlineData("IN_PROGRESS", null, GoalWorkState.Active)]
    [InlineData("WATCHING", null, GoalWorkState.Active)]
    [InlineData(null, "dispatch", GoalWorkState.Active)]
    [InlineData("PAUSED", null, GoalWorkState.Stopped)]
    [InlineData("STOPPED", null, GoalWorkState.Stopped)]
    [InlineData("FAILED", null, GoalWorkState.Stopped)]
    [InlineData("BLOCKED", null, GoalWorkState.Stopped)]
    [InlineData("CHECKPOINTED", null, GoalWorkState.Stopped)]
    [InlineData("CANCELLED", null, GoalWorkState.Cancelled)]
    [InlineData(null, "cancelled", GoalWorkState.Cancelled)]
    [InlineData("COMPLETE", null, GoalWorkState.Finished)]
    [InlineData("COMPLETED", null, GoalWorkState.Finished)]
    public void Work_state_aliases_map_and_verify_only_omits_build_stage(string? megaStatus, string? rowStatus, GoalWorkState expected)
    {
        var project = new JsonObject
        {
            ["id"] = "alpha",
            ["name"] = "Alpha",
            ["goal"] = "State mapping",
            ["subTasks"] = new JsonArray(
                new JsonObject { ["id"] = "s1", ["title"] = "Verify the work independently", ["status"] = "PENDING", ["assignedModelId"] = "astra" })
        };
        if (rowStatus is not null) project["status"] = rowStatus;
        if (megaStatus is not null)
        {
            project["megaTaskId"] = "MT-1";
            project["megaTask"] = new JsonObject { ["id"] = "MT-1", ["projectId"] = "alpha", ["status"] = megaStatus };
        }

        var view = ProjectAndAssertUnchanged(BaseSnapshot(project), "alpha");
        Assert.Equal(expected, view.WorkState);
        if (expected is GoalWorkState.Proposed or GoalWorkState.Active or GoalWorkState.Stopped or GoalWorkState.Finished)
            Assert.DoesNotContain(view.Progress, s => s.Kind == GoalProgressStageKind.Build);
    }

    [Fact]
    public void Skipped_checks_alone_keep_verify_current_and_done_pending_and_labels_preserve_surrogates()
    {
        var projectFolder = Path.Combine(Path.GetTempPath(), "pw-surrogate-proj");
        var forwardFolder = projectFolder.Replace('\\', '/');
        var backwardFolder = projectFolder.Replace('/', '\\');
        var withSurrogateAtLimit = new string('a', 138) + "\U0001F600" + "tail";
        var snapshot = BaseSnapshot(new JsonObject
        {
            ["id"] = "alpha",
            ["name"] = "Alpha",
            ["folder"] = projectFolder,
            ["goal"] = "Skipped and labels",
            ["megaTaskId"] = "MT-1",
            ["megaTask"] = new JsonObject { ["id"] = "MT-1", ["projectId"] = "alpha", ["status"] = "COMPLETE" },
            ["subTasks"] = new JsonArray(
                new JsonObject { ["id"] = "s1", ["title"] = "Verify the work independently", ["status"] = "COMPLETE", ["assignedModelId"] = "astra" }),
            ["checkOutcomes"] = new JsonObject
            {
                ["commands"] = new JsonArray(
                    new JsonObject { ["command"] = $"check\t{forwardFolder}\n{backwardFolder}", ["outcome"] = CheckOutcomes.Skipped, ["provenance"] = CheckOutcomes.Reported, ["required"] = true, ["runtime"] = true },
                    new JsonObject { ["command"] = "ls /home/alice/secretdir", ["outcome"] = CheckOutcomes.Skipped, ["provenance"] = CheckOutcomes.Reported, ["required"] = true, ["runtime"] = true },
                    new JsonObject { ["command"] = withSurrogateAtLimit, ["outcome"] = CheckOutcomes.Skipped, ["provenance"] = CheckOutcomes.Reported, ["required"] = true, ["runtime"] = true })
            }
        });

        var view = ProjectAndAssertUnchanged(snapshot, "alpha");
        Assert.Equal(GoalConditionOutcome.Unknown, view.CheckSummaryOutcome);
        Assert.Equal(GoalProgressStageState.Current, view.Progress.Single(p => p.Kind == GoalProgressStageKind.Verify).State);
        Assert.Equal(GoalProgressStageState.Pending, view.Progress.Single(p => p.Kind == GoalProgressStageKind.Done).State);
        Assert.Equal("check [project] [project]", view.Conditions[0].Label);
        Assert.Equal("ls [path]", view.Conditions[1].Label);
        var truncated = view.Conditions[2].Label;
        Assert.EndsWith("\u2026", truncated);
        Assert.True(truncated.Length <= 140);
        Assert.False(char.IsHighSurrogate(truncated[^2]));
    }

    [Fact]
    public void Reassignment_accepts_provider_when_fallback_matches_assigned_model()
    {
        var snapshot = BaseSnapshot(new JsonObject
        {
            ["id"] = "alpha",
            ["name"] = "Alpha",
            ["goal"] = "Same-model fallback",
            ["megaTaskId"] = "MT-1",
            ["megaTask"] = new JsonObject { ["id"] = "MT-1", ["projectId"] = "alpha", ["status"] = "RUNNING" },
            ["subTasks"] = new JsonArray(
                new JsonObject { ["id"] = "s1", ["title"] = "Build same", ["status"] = "RUNNING", ["assignedModelId"] = "same-model", ["provider"] = "codex", ["fallbackFrom"] = "same-model" },
                new JsonObject { ["id"] = "s2", ["title"] = "Build stale", ["status"] = "PENDING", ["assignedModelId"] = "stale-model", ["provider"] = "codex", ["fallbackFrom"] = "other-model" })
        });
        snapshot["models"]!.AsArray().Add(new JsonObject { ["id"] = "same-model" });
        snapshot["models"]!.AsArray().Add(new JsonObject { ["id"] = "stale-model" });

        var view = ProjectAndAssertUnchanged(snapshot, "alpha");
        var same = Assert.Single(view.Team, m => m.ModelId == "same-model");
        Assert.Equal("codex", same.ProviderId);
        Assert.Equal("ChatGPT", same.ProviderLabel);
        var stale = Assert.Single(view.Team, m => m.ModelId == "stale-model");
        Assert.Equal("", stale.ProviderId);
        Assert.Equal("", stale.ProviderLabel);
    }

    // Independent verification (ST-03): probes written without relying on the implementation's helpers.
    static JsonObject VerifyProbeProject(JsonArray entries) => new()
    {
        ["id"] = "alpha",
        ["name"] = "Alpha",
        ["goal"] = "Probe goal",
        ["megaTaskId"] = "MT-1",
        ["megaTask"] = new JsonObject { ["id"] = "MT-1", ["projectId"] = "alpha", ["status"] = "COMPLETE" },
        ["subTasks"] = new JsonArray(
            new JsonObject { ["id"] = "ST-1", ["megaTaskId"] = "MT-1", ["projectId"] = "alpha", ["title"] = "Build", ["status"] = "COMPLETE", ["assignedModelId"] = "opus", ["attemptIds"] = new JsonArray("a-1") }),
        ["checkOutcomes"] = new JsonObject { ["schemaVersion"] = 1, ["entries"] = entries }
    };

    [Fact]
    public void Verify_contradictory_raw_evidence_identity_is_rejected_not_defaulted()
    {
        // Outer entry claims the current attempt, but its raw proof names a different attempt.
        // The attempt id is the only contradiction, so the outer id must not silently win.
        var contradictory = new JsonObject
        {
            ["command"] = "foreign-fail",
            ["outcome"] = "failed",
            ["provenance"] = CheckOutcomes.Observed,
            ["exitCode"] = 1,
            ["attemptId"] = "a-1",
            ["megaTaskId"] = "MT-1",
            ["rawEvidence"] = Evidence("foreign-fail", exitCode: 1, attemptId: "a-foreign", megaTaskId: "MT-1")
        };
        var ok = Evidence("own-pass", exitCode: 0, attemptId: "a-1", subTaskId: "ST-1", megaTaskId: "MT-1", projectId: "alpha");
        var snapshot = BaseSnapshot(VerifyProbeProject(new JsonArray(contradictory, new JsonObject { ["command"] = "own-pass", ["rawEvidence"] = ok })));

        var view = ProjectAndAssertUnchanged(snapshot, "alpha");
        var cond = Assert.Single(view.Conditions);
        Assert.Equal("own-pass", cond.Label);
        Assert.Equal(GoalConditionOutcome.Passed, view.CheckSummaryOutcome);
        Assert.Equal(GoalProgressStageState.Completed, view.Progress[^1].State);
    }

    [Fact]
    public void Verify_matching_megaTask_with_attempt_registered_to_another_project_is_rejected()
    {
        var foreignAttempt = Evidence("foreign-attempt-fail", exitCode: 1, attemptId: "a-beta", megaTaskId: "MT-1");
        var ok = Evidence("own-pass", exitCode: 0, attemptId: "a-1", subTaskId: "ST-1", megaTaskId: "MT-1");
        var snapshot = BaseSnapshot(VerifyProbeProject(new JsonArray(
            new JsonObject { ["command"] = "foreign-attempt-fail", ["rawEvidence"] = foreignAttempt },
            new JsonObject { ["command"] = "own-pass", ["rawEvidence"] = ok })));
        snapshot["execution"] = new JsonObject
        {
            ["attempts"] = new JsonArray(new JsonObject { ["id"] = "a-beta", ["projectId"] = "beta", ["megaTaskId"] = "MT-9" })
        };

        var view = ProjectAndAssertUnchanged(snapshot, "alpha");
        Assert.Equal(["own-pass"], view.Conditions.Select(c => c.Label));
        Assert.Equal(GoalConditionOutcome.Passed, view.CheckSummaryOutcome);
    }

    [Fact]
    public void Verify_reported_only_success_never_completes_finished_goal()
    {
        var reported = Evidence("dotnet test", provenance: "reported", status: "PASSED", attemptId: "a-1", subTaskId: "ST-1", megaTaskId: "MT-1");
        var snapshot = BaseSnapshot(VerifyProbeProject(new JsonArray(new JsonObject { ["command"] = "dotnet test", ["rawEvidence"] = reported })));

        var view = ProjectAndAssertUnchanged(snapshot, "alpha");
        Assert.Equal(GoalWorkState.Finished, view.WorkState);
        var cond = Assert.Single(view.Conditions);
        Assert.Equal(GoalConditionOutcome.Unknown, cond.Outcome);
        Assert.Equal(GoalConditionOutcome.Unknown, view.CheckSummaryOutcome);
        Assert.Equal(GoalProgressStageState.Pending, view.Progress[^1].State);
        Assert.Equal(GoalProgressStageState.Current, view.Progress.Single(s => s.Kind == GoalProgressStageKind.Verify).State);
    }

    [Fact]
    public void Verify_finished_goal_without_any_evidence_keeps_done_pending_and_unknown_model_neutral()
    {
        var project = VerifyProbeProject(new JsonArray());
        project.Remove("checkOutcomes");
        project["subTasks"]![0]!["assignedModelId"] = "retired-model";
        project["subTasks"]![0]!["proposedProvider"] = "mystery-vendor";
        var snapshot = BaseSnapshot(project);

        var view = ProjectAndAssertUnchanged(snapshot, "alpha");
        Assert.Empty(view.Conditions);
        Assert.Equal(GoalConditionOutcome.Unknown, view.CheckSummaryOutcome);
        Assert.Equal(GoalProgressStageState.Pending, view.Progress[^1].State);
        var member = Assert.Single(view.Team, m => m.ModelId == "retired-model");
        Assert.Equal("retired-model", member.Label);
        Assert.Equal("mystery-vendor", member.ProviderId);
        Assert.Equal("", member.ProviderLabel);
        Assert.Equal([GoalMemberRole.Build], member.Roles);
    }

    [Fact]
    public void Verify_projection_of_other_project_ignores_this_projects_registry_rows()
    {
        var snapshot = BaseSnapshot(
            VerifyProbeProject(new JsonArray(new JsonObject
            {
                ["command"] = "alpha-pass",
                ["rawEvidence"] = Evidence("alpha-pass", exitCode: 0, attemptId: "a-1", subTaskId: "ST-1", megaTaskId: "MT-1")
            })),
            new JsonObject
            {
                ["id"] = "beta",
                ["name"] = "Beta",
                ["goal"] = "Beta goal",
                ["megaTaskId"] = "MT-B",
                ["megaTask"] = new JsonObject { ["id"] = "MT-B", ["projectId"] = "beta", ["status"] = "RUNNING" }
            });
        snapshot["execution"] = new JsonObject
        {
            ["subTasks"] = new JsonArray(new JsonObject { ["id"] = "ST-1", ["megaTaskId"] = "MT-1", ["projectId"] = "alpha", ["title"] = "Build", ["status"] = "COMPLETE", ["assignedModelId"] = "opus" }),
            ["results"] = new JsonArray(new JsonObject
            {
                ["resultId"] = "r-1", ["megaTaskId"] = "MT-1", ["projectId"] = "alpha", ["subTaskId"] = "ST-1",
                ["checkOutcomes"] = CheckOutcomes.Aggregate([Evidence("alpha-fail", exitCode: 1, attemptId: "a-1")])
            })
        };

        var beta = ProjectAndAssertUnchanged(snapshot, "beta");
        Assert.Equal("MT-B", beta.WorkId);
        Assert.Empty(beta.Conditions);
        Assert.Equal(0, beta.TotalSteps);
        Assert.DoesNotContain(beta.Team, m => m.ModelId == "opus");
    }
}
