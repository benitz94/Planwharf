using System.Diagnostics;
using System.Text.Json.Nodes;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public class WorkDetailsTests
{
    static readonly string[] Rows =
    [
        """{ "subTasks": [ { "id": "s1", "title": "Build it", "status": "COMPLETE", "assignedModelId": "opus" }, { "id": "s2", "title": "Verify the work independently against the job.", "status": "COMPLETE", "assignedModelId": "astra", "takeover": { "fromModelId": "grok" } } ], "results": [ { "subTaskId": "s1", "status": "COMPLETE", "testsReported": 2 }, { "subTaskId": "s2", "status": "BLOCKED", "summary": "Model changed.", "modelChange": true } ] }""",
        """{ "subTasks": [ { "id": "s1", "status": "COMPLETE", "assignedModelId": "opus" }, { "id": "s2", "type": "AUDIT", "status": "RUNNING", "fallbackFrom": "opus", "assignedModelId": "zeta" } ], "results": [ { "subTaskId": "s2", "status": "FAILED", "summary": "  Tests fail on Windows. " }, { "subTaskId": "x", "status": "BLOCKED" } ] }""",
        """{ "subTasks": [ { "id": "s1", "type": "RESEARCH", "status": "COMPLETE" } ], "results": [ { "subTaskId": "s1", "status": "COMPLETE", "testsReported": 1 } ] }"""
    ];
    static readonly (string? Stop, int? Changed)[] Cases = [("GOAL_REACHED", 3), ("LEAD_UNCONFIRMED: no answer", 0), (null, null), ("TIME_LIMIT", 1)];
    static string Label(string id) => id switch { "opus" => "Opus 5.5", "astra" => "GPT-6 Astra", "grok" => "Grok 4.7", _ => "" };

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

    // The native summary says exactly what the web and desktop summary (work-summary.js) says.
    [Fact]
    public void Summary_matches_the_chat_page()
    {
        var app = ServerHost.FindAppFolder(AppContext.BaseDirectory)!;
        var script = """
            const { workSummary } = require(process.argv[1]);
            const input = JSON.parse(require('fs').readFileSync(0, 'utf8'));
            const labels = { opus: 'Opus 5.5', astra: 'GPT-6 Astra', grok: 'Grok 4.7' };
            process.stdout.write(JSON.stringify(input.map(({ row, stop, changed }) => workSummary(row, { stopReason: stop, changedFiles: changed, modelLabel: id => labels[id] || '' }))));
            """;
        var input = new JsonArray(Rows.SelectMany(row => Cases.Select(c =>
        {
            var obj = JsonNode.Parse(row)!.AsObject();
            obj["checkOutcomes"] = CheckOutcomesFor("passed");
            return (JsonNode)new JsonObject { ["row"] = obj, ["stop"] = c.Stop, ["changed"] = c.Changed };
        })).ToArray());
        var node = Process.Start(new ProcessStartInfo(ServerHost.FindNode(AppContext.BaseDirectory)) { ArgumentList = { "-e", script, Path.Combine(app, "work-summary.js") }, RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false })!;
        node.StandardInput.Write(input.ToJsonString()); node.StandardInput.Close();
        var expected = JsonNode.Parse(node.StandardOutput.ReadToEnd())!.AsArray();
        node.WaitForExit();
        var i = 0;
        foreach (var row in Rows)
            foreach (var (stop, changed) in Cases)
            {
                var obj = JsonNode.Parse(row)!.AsObject();
                obj["checkOutcomes"] = CheckOutcomesFor("passed");
                Assert.Equal(expected[i++]!.AsArray().Select(line => line!.GetValue<string>()), WorkDetails.Summary(obj, stop, changed, Label));
            }
    }

    [Fact]
    public void Durations_read_as_in_the_chat_page()
    {
        Assert.Equal("1 s", WorkDetails.Duration(200)); Assert.Equal("45 s", WorkDetails.Duration(45000));
        Assert.Equal("4 min", WorkDetails.Duration(240000)); Assert.Equal("1.5 h", WorkDetails.Duration(5400000));
        Assert.Equal("", WorkDetails.Duration(-1)); Assert.Equal("", WorkDetails.Duration(null));
    }

    [Fact]
    public void Usage_says_what_is_not_reported_and_never_estimates()
    {
        var snapshot = JsonNode.Parse("""
        { "aiUsage": { "recent": [
          { "megaTaskId": "MT-1", "modelId": "opus", "durationMs": 120000, "tokens": { "input": 12000, "output": 3400, "cachedInput": 9000 } },
          { "megaTaskId": "MT-1", "modelId": "opus", "durationMs": 60000, "tokens": { "input": 1000, "output": 600, "cachedInput": 0 } },
          { "megaTaskId": "MT-1", "modelId": "astra", "durationMs": 30000, "tokens": { "input": 500 } },
          { "megaTaskId": "MT-2", "modelId": "opus", "durationMs": 999999 } ] } }
        """)!;
        var row = JsonNode.Parse("""{ "megaTask": { "id": "MT-1" }, "subTasks": [ { "assignedModelId": "opus" }, { "assignedModelId": "astra" }, { "assignedModelId": "grok" } ] }""")!.AsObject();
        var usage = WorkDetails.Usage(snapshot, row, new Dictionary<string, int?> { ["opus"] = 80 }, Label, id => id == "opus" ? 71 : id == "astra" ? 38 : null);
        Assert.Equal(("Opus 5.5", "3 min · 13,000 in · 4,000 out · 9,000 from cache · quota 80% → 71%"), usage[0]);
        Assert.Equal(("GPT-6 Astra", "30 s · 500 in · quota now 38% left"), usage[1]);
        Assert.Equal(("Grok 4.7", "time not reported · tokens not reported · quota not reported"), usage[2]);
    }

    [Fact]
    public void Reads_activity_alerts_and_the_repository()
    {
        var row = JsonNode.Parse("""
        { "dispatch": [ { "alive": false, "modelId": "grok" }, { "alive": true, "modelId": "opus", "activitySession": { "events": [
          { "friendly": "Reading src/api.js" }, { "friendly": "Running tests" }, { "friendly": "Running tests" }, { "friendly": "Unclassified worker activity: x" } ] } } ] }
        """)!.AsObject();
        Assert.Equal(("Opus 5.5", "Reading src/api.js\nRunning tests (x2)"), WorkDetails.Activity(row, Label));
        Assert.Equal(("the crew", "line 7\nline 8"), WorkDetails.Activity(JsonNode.Parse("""{ "workerTail": "line 7\nline 8\n" }""")!.AsObject(), Label));
        var snapshot = JsonNode.Parse("""{ "supervisor": { "projects": [ { "projectId": "p", "alerts": [ { "id": "a1", "title": "Stalled", "message": "No output for 10 min." }, { "id": "a2", "title": "Old", "active": false }, { "id": "a3", "title": "Seen", "ignored": true } ] } ] } }""")!;
        Assert.Equal([new AlertView("a1", "Stalled", "No output for 10 min.")], WorkDetails.Alerts(snapshot, "p"));
        Assert.Equal(new RepoView(true, 4, 2, null), WorkDetails.Repo(JsonNode.Parse("""{ "local": { "git": true, "uncommitted": 4 }, "comparison": { "ahead": 2 } }""")));
        Assert.Equal(new RepoView(true, 2, 0, null), WorkDetails.Repo(JsonNode.Parse("""{ "local": { "git": true, "changes": [" M a", "?? b"] } }""")));
        Assert.False(WorkDetails.Repo(JsonNode.Parse("""{ "local": { "git": false } }""")).Git);
    }

    [Fact]
    public void A_step_blocked_then_finished_is_not_a_failed_check()
    {
        JsonObject Result(string step, string status, string summary) => new() { ["subTaskId"] = step, ["status"] = status, ["summary"] = summary };
        var results = new[] { Result("wire", "BLOCKED", "Stopped: changed files outside its scope"), Result("port", "COMPLETE", "Ported"), Result("wire", "COMPLETE", "Wired"), Result("check", "COMPLETE", "Checked") };
        Assert.Empty(WorkDetails.OpenProblems(results));
        var still = new[] { Result("wire", "COMPLETE", "Wired"), Result("check", "FAILED", "Tests fail") };
        Assert.Equal("Tests fail", WorkDetails.OpenProblems(still).Single()["summary"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("did-not-run", "All 2 steps finished, but tests did not run: check the result before you rely on it.")]
    [InlineData("command-not-found", "All 2 steps finished, but tests did not run: check the result before you rely on it.")]
    [InlineData("not-run", "All 2 steps finished, but tests did not run: check the result before you rely on it.")]
    [InlineData("launch-failed", "All 2 steps finished, but tests did not run: check the result before you rely on it.")]
    [InlineData("failed", "All 2 steps finished, but checks failed: check the result before you rely on it.")]
    [InlineData("timed-out", "All 2 steps finished, but checks timed out: check the result before you rely on it.")]
    [InlineData("reported-only", "All 2 steps finished, but no observed checks were recorded: check the result before you rely on it.")]
    [InlineData("unknown", "All 2 steps finished, but no observed checks were recorded: check the result before you rely on it.")]
    [InlineData("legacy", "All 2 steps finished, but no observed checks were recorded: check the result before you rely on it.")]
    [InlineData("zero-runtime", "All 2 steps finished and the lead confirmed the goal.")]
    [InlineData("skipped", "All 2 steps finished and the lead confirmed the goal.")]
    [InlineData("passed", "All 2 steps finished and the lead confirmed the goal.")]
    public void Summary_with_goal_reached_reflects_check_outcomes_truthfully(string kind, string expectedFirstLine)
    {
        var row = JsonNode.Parse(Rows[0])!.AsObject();
        if (kind != "legacy")
            row["checkOutcomes"] = CheckOutcomesFor(kind);
        var summary = WorkDetails.Summary(row, "GOAL_REACHED", 3, Label);
        Assert.Equal(expectedFirstLine, summary[0]);
    }

    [Fact]
    public void Summary_reads_nested_megaTask_and_results_checkOutcomes_and_singular_step_counts()
    {
        var megaTaskFailed = JsonNode.Parse(Rows[0])!.AsObject();
        megaTaskFailed["megaTask"] = new JsonObject { ["checkOutcomes"] = CheckOutcomesFor("failed") };
        Assert.Equal("All 2 steps finished, but checks failed: check the result before you rely on it.",
            WorkDetails.Summary(megaTaskFailed, "GOAL_REACHED", 0, Label)[0]);

        var resultsDidNotRun = JsonNode.Parse(Rows[2])!.AsObject();
        resultsDidNotRun["results"]![0]!["checkOutcomes"] = CheckOutcomesFor("command-not-found");
        Assert.Equal("All 1 step finished, but tests did not run: check the result before you rely on it.",
            WorkDetails.Summary(resultsDidNotRun, "GOAL_REACHED", 1, Label)[0]);

        var resultsPassed = JsonNode.Parse(Rows[2])!.AsObject();
        resultsPassed["results"]![0]!["checkOutcomes"] = CheckOutcomesFor("passed");
        Assert.Equal("All 1 step finished and the lead confirmed the goal.",
            WorkDetails.Summary(resultsPassed, "GOAL_REACHED", 1, Label)[0]);
    }
}
