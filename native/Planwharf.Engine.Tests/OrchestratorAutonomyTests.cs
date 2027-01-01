using System.Text.Json.Nodes;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Engine.Tests;

public sealed class OrchestratorAutonomyTests
{
    static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";

    [Fact]
    public async Task Set_autonomy_requires_a_known_project_and_persists_session_settings()
    {
        var dir = Path.Combine(Path.GetTempPath(), "planwharf-autonomy-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var root = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir,
                SessionId = "auto-session",
                Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                ReadPlan = _ => Task.FromResult(new NotebookPlan([
                    new NotebookProject("a", "A", dir, Revisions: [new NotebookRevision("Build")])])),
                Now = () => "2026-01-01T00:00:00.000Z",
                IsProcessAlive = _ => false,
                KillWorker = _ => false,
                SpawnWorker = _ => new JsonObject()
            });

            var missing = await root.SetAutonomyAsync("ghost", true);
            Assert.False(missing["ok"]!.GetValue<bool>());
            Assert.Equal("project not found", Text(missing["reason"]));

            var enabled = await root.SetAutonomyAsync("a", true);
            Assert.True(enabled["ok"]!.GetValue<bool>());
            var settings = Assert.IsType<JsonObject>(Assert.IsType<JsonObject>(root.Store["autonomy"])["a"]);
            Assert.True(settings["enabled"]!.GetValue<bool>());
            Assert.Equal("auto-session", Text(settings["sessionId"]));

            var disabled = await root.SetAutonomyAsync("a", false);
            Assert.True(disabled["ok"]!.GetValue<bool>());
            Assert.False(Assert.IsType<JsonObject>(Assert.IsType<JsonObject>(root.Store["autonomy"])["a"])["enabled"]!.GetValue<bool>());
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    // The autonomous start starts the work from the goal, like applyStart in server.cjs. It used to prepare
    // a chat task whose text was the instruction "Autonomous mode: no user interview..." (owner, 5 December 2026).
    [Fact]
    public async Task The_autonomous_start_starts_the_work_from_the_goal()
    {
        var dir = Path.Combine(Path.GetTempPath(), "planwharf-autonomy-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var starts = new List<(string Project, JsonObject Options)>();
            var prepared = 0;
            var root = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir,
                SessionId = "auto-session",
                Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                ReadPlan = _ => Task.FromResult(new NotebookPlan([
                    new NotebookProject("a", "A", dir, Revisions: [new NotebookRevision("Create index.html")])])),
                Now = () => "2026-01-01T00:00:00.000Z",
                IsProcessAlive = _ => false,
                KillWorker = _ => false,
                SpawnWorker = _ => new JsonObject(),
                ApplyStart = (projectId, options, _) => { starts.Add((projectId, options)); return ValueTask.FromResult(new JsonObject { ["ok"] = true }); },
                PrepareTask = (_, _) => { prepared++; return ValueTask.FromResult(new JsonObject { ["ok"] = true }); }
            });
            root.Store["mode"] = "auto";
            Assert.True((await root.SetAutonomyAsync("a", true))["ok"]!.GetValue<bool>());
            await root.AutonomyTickAsync();
            var (project, options) = Assert.Single(starts);
            Assert.Equal("a", project);
            Assert.Equal("discretion", Text(options["timing"]));
            Assert.StartsWith("Autonomous mode", Text(options["grillContext"]));
            Assert.Equal(0, prepared);
            // The window already shows that the crew is being prepared, until the owner stops it.
            var ready = (await root.SnapshotAsync()).Projects.Single().GettingReady;
            Assert.Equal("goal", Text(Assert.Single((JsonArray)ready!["steps"]!)!["step"]));
            await root.SetAutonomyAsync("a", false);
            Assert.Null((await root.SnapshotAsync()).Projects.Single().GettingReady);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public async Task Decision_auto_flags_are_project_scoped()
    {
        var dir = Path.Combine(Path.GetTempPath(), "planwharf-autonomy-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var root = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir,
                SessionId = "auto-session",
                Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                ReadPlan = _ => Task.FromResult(new NotebookPlan([
                    new NotebookProject("a", "A", dir),
                    new NotebookProject("b", "B", dir)])),
                Now = () => "2026-01-01T00:00:00.000Z",
                IsProcessAlive = _ => false,
                KillWorker = _ => false,
                SpawnWorker = _ => new JsonObject()
            });

            var set = root.SetDecisionAuto("a", true);
            Assert.True(set["ok"]!.GetValue<bool>());
            Assert.True(root.IsAutoDecide("a", null));
            Assert.False(root.IsAutoDecide("b", null));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    sealed class FakeLeadAdapter(string replyJson) : OrchestratorLeadQuestions.ILeadModelAdapter
    {
        public List<OrchestratorLeadQuestions.LeadAskInvocation> Invocations { get; } = [];

        public ValueTask<OrchestratorLeadQuestions.LeadSpokenResponse> AskModelAsync(
            OrchestratorLeadQuestions.LeadAskInvocation invocation, CancellationToken cancellationToken = default)
        {
            Invocations.Add(invocation);
            return ValueTask.FromResult(new OrchestratorLeadQuestions.LeadSpokenResponse(replyJson));
        }
    }

    static JsonObject LeadModel(string id = "claude:lead") => new()
    {
        ["id"] = id, ["provider"] = "claude", ["cli"] = "claude-opus", ["label"] = id, ["plan"] = "claude",
        ["enabled"] = true, ["available"] = true, ["cost"] = 1, ["limit"] = 100, ["remaining"] = 100,
        ["orchestratorEligible"] = true,
        ["roles"] = new JsonObject { ["orchestrator"] = true, ["worker"] = true, ["verifier"] = true }
    };

    static JsonObject CompleteResult(string megaId, string subId, string attemptId, JsonObject? checkOutcomes = null)
    {
        var obj = new JsonObject
        {
            ["resultId"] = "R-" + attemptId,
            ["attemptId"] = attemptId,
            ["megaTaskId"] = megaId,
            ["subTaskId"] = subId,
            ["status"] = "COMPLETE",
            ["summary"] = "Finished slice " + subId,
            ["filesChanged"] = new JsonArray("src/file.cs"),
            ["blockers"] = new JsonArray()
        };
        if (checkOutcomes is not null) obj["checkOutcomes"] = checkOutcomes;
        return obj;
    }

    static void SeedCompleteMegaTask(Orchestrator root, string projectId, string megaId, params JsonObject[] results)
    {
        var execution = (JsonObject)root.Store["execution"]!;
        var subTasks = (JsonArray)execution["subTasks"]!;
        var resultArray = (JsonArray)execution["results"]!;
        for (var i = 0; i < results.Length; i++)
        {
            var r = results[i];
            var subId = Text(r["subTaskId"]);
            var attemptId = Text(r["attemptId"]);
            subTasks.Add((JsonNode)new JsonObject
            {
                ["id"] = subId,
                ["megaTaskId"] = megaId,
                ["title"] = "Slice " + (i + 1),
                ["status"] = "COMPLETE",
                ["attemptIds"] = new JsonArray(attemptId)
            });
            resultArray.Add((JsonNode)r);
        }
        var mega = new JsonObject
        {
            ["id"] = megaId,
            ["projectId"] = projectId,
            ["taskId"] = "task-1",
            ["title"] = "Build project",
            ["goal"] = "Build and test project",
            ["status"] = "COMPLETE"
        };
        ((JsonArray)execution["megaTasks"]!).Add((JsonNode)mega);
        root.Bridge.Paint(mega);
    }

    [Theory]
    [InlineData("passed", 0, false, "12 passed", CheckOutcomes.Passed, false)]
    [InlineData("failed", 1, false, "1 failed", CheckOutcomes.Failed, true)]
    [InlineData("timed-out", null, true, "killed after 600s", CheckOutcomes.TimedOut, true)]
    [InlineData("did-not-run-127", 127, false, "sh: npm: command not found", CheckOutcomes.DidNotRun, true)]
    [InlineData("did-not-run-neg-control", 0, false, "npm: command not found", CheckOutcomes.DidNotRun, true)]
    public async Task AutonomyRunChecksAsync_uses_injected_RunChecks_and_attaches_derived_checkOutcomes(
        string kind, int? exitCode, bool timedOut, string output, string expectedOutcome, bool expectedUnmet)
    {
        var dir = Path.Combine(ScenarioParityTests.RealRootForTests(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar)), "planwharf-runchecks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string? seenFolder = null;
            var root = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir,
                SessionId = "auto-session",
                Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                ReadPlan = _ => Task.FromResult(new NotebookPlan([new NotebookProject("a", "A", dir)])),
                Now = () => "2026-01-01T00:00:00.000Z",
                IsProcessAlive = _ => false,
                KillWorker = _ => false,
                SpawnWorker = _ => new JsonObject(),
                RunChecks = (folder, _) =>
                {
                    seenFolder = folder;
                    return Task.FromResult<JsonObject?>(new JsonObject
                    {
                        ["label"] = "npm test",
                        ["exitCode"] = exitCode,
                        ["timedOut"] = timedOut,
                        ["seconds"] = 1.2,
                        ["output"] = output
                    });
                }
            });

            var result = await root.AutonomyRunChecksAsync(dir);
            Assert.Equal(dir, seenFolder);
            Assert.NotNull(result);
            Assert.Equal("npm test", Text(result!["label"]));
            Assert.Equal(timedOut, result["timedOut"]!.GetValue<bool>());
            Assert.Equal(output, Text(result["output"]));
            var outcomes = Assert.IsType<JsonObject>(result["checkOutcomes"]);
            Assert.Equal(expectedOutcome, Text(outcomes["outcome"]));
            Assert.Equal(expectedUnmet, CheckOutcomes.HasUnmetRequiredChecks(outcomes));
            if (kind == "passed")
                Assert.Equal(1, outcomes["testsObserved"]!.GetValue<int>());

            var rootNull = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir,
                SessionId = "auto-session",
                Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                ReadPlan = _ => Task.FromResult(new NotebookPlan([new NotebookProject("a", "A", dir)])),
                Now = () => "2026-01-01T00:00:00.000Z",
                IsProcessAlive = _ => false,
                KillWorker = _ => false,
                SpawnWorker = _ => new JsonObject(),
                RunChecks = (_, _) => Task.FromResult<JsonObject?>(null)
            });
            Assert.Null(await rootNull.AutonomyRunChecksAsync(dir));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("timed-out")]
    [InlineData("unknown")]
    [InlineData("did-not-run")]
    public async Task Autonomy_evaluation_blocks_CleanFinish_and_lead_done_for_unmet_required_checks(string kind)
    {
        var dir = Path.Combine(ScenarioParityTests.RealRootForTests(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar)), "planwharf-eval-unmet-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var lead = new FakeLeadAdapter("""{"done":true,"next":null,"assumptions":[],"summary":"Everything looks done"}""");
            JsonObject? injectedChecks = kind switch
            {
                "failed" => new JsonObject { ["label"] = "dotnet test", ["exitCode"] = 1, ["timedOut"] = false, ["seconds"] = 0.5, ["output"] = "2 failed" },
                "timed-out" => new JsonObject { ["label"] = "dotnet test", ["exitCode"] = null, ["timedOut"] = true, ["seconds"] = 600.0, ["output"] = "timed out" },
                "did-not-run" => new JsonObject { ["label"] = "dotnet test", ["exitCode"] = 127, ["timedOut"] = false, ["seconds"] = 0.1, ["output"] = "sh: dotnet: command not found" },
                "unknown" => null,
                _ => throw new ArgumentOutOfRangeException(nameof(kind))
            };

            var root = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir,
                SessionId = "auto-session",
                Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                Models = new JsonArray(LeadModel()),
                AskModel = lead,
                ReadPlan = _ => Task.FromResult(new NotebookPlan([
                    new NotebookProject("a", "A", dir, Revisions: [new NotebookRevision("Build and verify")])])),
                Now = () => "2026-01-01T00:00:00.000Z",
                IsProcessAlive = _ => false,
                KillWorker = _ => false,
                SpawnWorker = _ => new JsonObject(),
                RunChecks = (_, _) => Task.FromResult(injectedChecks)
            });
            root.Store["orchestratorId"] = "claude:lead";
            root.Store["mode"] = "auto";
            Assert.True((await root.SetAutonomyAsync("a", true))["ok"]!.GetValue<bool>());
            var settings = (JsonObject)root.Store["autonomy"]!["a"]!;
            settings["started"] = true;

            var r1Outcomes = kind == "unknown"
                ? CheckOutcomes.Aggregate([new JsonObject { ["command"] = "dotnet test", ["provenance"] = "reported", ["status"] = "PASSED", ["required"] = true, ["runtime"] = true }])
                : CheckOutcomes.Aggregate([]);
            var r2Outcomes = CheckOutcomes.Aggregate([]);
            SeedCompleteMegaTask(root, "a", "MT-1",
                CompleteResult("MT-1", "ST-1", "att-1", r1Outcomes),
                CompleteResult("MT-1", "ST-2", "att-2", r2Outcomes));

            await root.AutonomyTickAsync();

            // CleanFinish must NOT short-circuit to GOAL_REACHED; lead must be invoked and even done=true must be blocked.
            var call = Assert.Single(lead.Invocations);
            Assert.Contains("Derived check outcomes:", call.Question);
            Assert.Contains("dotnet test", call.Question);
            Assert.Equal("CHECKS_UNMET", Text(settings["stopReason"]));
            Assert.NotEqual("GOAL_REACHED", Text(settings["stopReason"]));
            var logText = string.Join("\n", (root.EntryRow("a")["log"] as JsonArray ?? []).OfType<JsonObject>().Select(e => Text(e["text"])));
            Assert.Contains("dotnet test", logText);
            Assert.Contains("Completion blocked because required checks are unmet", logText);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    // Owner, 23 December 2026: how a worker words its report no longer stops work whose tests Planwharf saw pass. The
    // lead still judges it. A check that the worker says failed stops it.
    [Theory]
    [InlineData("PASSED", "GOAL_REACHED")]
    [InlineData("FAILED", "CHECKS_UNMET")]
    public async Task Autonomy_evaluation_asks_the_lead_when_RunChecks_passes_but_a_check_is_only_reported(string status, string stop)
    {
        var dir = Path.Combine(ScenarioParityTests.RealRootForTests(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar)), "planwharf-eval-merge-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var lead = new FakeLeadAdapter("""{"done":true,"next":null,"assumptions":[],"summary":"Done"}""");
            var root = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir,
                SessionId = "auto-session",
                Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                Models = new JsonArray(LeadModel()),
                AskModel = lead,
                ReadPlan = _ => Task.FromResult(new NotebookPlan([
                    new NotebookProject("a", "A", dir, Revisions: [new NotebookRevision("Build and verify")])])),
                Now = () => "2026-01-01T00:00:00.000Z",
                IsProcessAlive = _ => false,
                KillWorker = _ => false,
                SpawnWorker = _ => new JsonObject(),
                RunChecks = (_, _) => Task.FromResult<JsonObject?>(new JsonObject
                {
                    ["label"] = "npm test", ["exitCode"] = 0, ["timedOut"] = false, ["seconds"] = 0.3, ["output"] = "5 passed"
                })
            });
            root.Store["orchestratorId"] = "claude:lead";
            root.Store["mode"] = "auto";
            Assert.True((await root.SetAutonomyAsync("a", true))["ok"]!.GetValue<bool>());
            var settings = (JsonObject)root.Store["autonomy"]!["a"]!;
            settings["started"] = true;

            SeedCompleteMegaTask(root, "a", "MT-1",
                CompleteResult("MT-1", "ST-1", "att-1", CheckOutcomes.Aggregate([
                    new JsonObject { ["command"] = "dotnet test", ["provenance"] = "reported", ["status"] = status, ["evidence"] = "both timed out cases were looked at", ["required"] = true, ["runtime"] = true }
                ])),
                CompleteResult("MT-1", "ST-2", "att-2", CheckOutcomes.Aggregate([])));

            await root.AutonomyTickAsync();

            var call = Assert.Single(lead.Invocations);
            Assert.Contains("dotnet test", call.Question);
            Assert.Equal(status == "PASSED", call.Question.Contains("Known only from the workers' reports", StringComparison.Ordinal));
            Assert.Equal(stop, Text(settings["stopReason"]));
            // With everything in order the lead only decides; it does not review the project again.
            Assert.Equal(status == "PASSED", call.Question.Contains("This is a short decision, not another review", StringComparison.Ordinal));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public async Task Autonomy_evaluation_reaches_GOAL_REACHED_when_observed_checks_pass()
    {
        var dir = Path.Combine(ScenarioParityTests.RealRootForTests(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar)), "planwharf-eval-pass-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // 1) Two complete slices + observed passing RunChecks => CleanFinish reaches GOAL_REACHED without calling lead.
            var leadClean = new FakeLeadAdapter("""{"done":true,"next":null,"assumptions":[],"summary":"Done"}""");
            var rootClean = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir,
                SessionId = "auto-session",
                Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                Models = new JsonArray(LeadModel()),
                AskModel = leadClean,
                ReadPlan = _ => Task.FromResult(new NotebookPlan([
                    new NotebookProject("a", "A", dir, Revisions: [new NotebookRevision("Build and verify")])])),
                Now = () => "2026-01-01T00:00:00.000Z",
                IsProcessAlive = _ => false,
                KillWorker = _ => false,
                SpawnWorker = _ => new JsonObject(),
                RunChecks = (_, _) => Task.FromResult<JsonObject?>(new JsonObject
                {
                    ["label"] = "dotnet test", ["exitCode"] = 0, ["timedOut"] = false, ["seconds"] = 0.4, ["output"] = "10 passed"
                })
            });
            rootClean.Store["orchestratorId"] = "claude:lead";
            rootClean.Store["mode"] = "auto";
            Assert.True((await rootClean.SetAutonomyAsync("a", true))["ok"]!.GetValue<bool>());
            ((JsonObject)rootClean.Store["autonomy"]!["a"]!)["started"] = true;
            var passedOutcomes = CheckOutcomes.Aggregate([
                new JsonObject { ["command"] = "dotnet test", ["provenance"] = "observed", ["exitCode"] = 0, ["required"] = true, ["runtime"] = true }
            ]);
            // The first try of a step was blocked; what counts is how it ended (owner, 1 January 2027).
            var blocked = CompleteResult("MT-1", "ST-1", "att-0");
            blocked["status"] = "BLOCKED"; blocked["blockers"] = new JsonArray("a wrong text");
            SeedCompleteMegaTask(rootClean, "a", "MT-1",
                blocked,
                CompleteResult("MT-1", "ST-1", "att-1", passedOutcomes),
                CompleteResult("MT-1", "ST-2", "att-2", (JsonObject)passedOutcomes.DeepClone()));

            await rootClean.AutonomyTickAsync();
            Assert.Empty(leadClean.Invocations);
            Assert.Equal("GOAL_REACHED", Text(rootClean.Store["autonomy"]!["a"]!["stopReason"]));

            // 2) Single slice + observed passing RunChecks => lead done=true reaches GOAL_REACHED.
            var leadSingle = new FakeLeadAdapter("""{"done":true,"next":null,"assumptions":[],"summary":"Verified"}""");
            var rootSingle = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir,
                SessionId = "auto-session",
                Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                Models = new JsonArray(LeadModel()),
                AskModel = leadSingle,
                ReadPlan = _ => Task.FromResult(new NotebookPlan([
                    new NotebookProject("a", "A", dir, Revisions: [new NotebookRevision("Build and verify")])])),
                Now = () => "2026-01-01T00:00:00.000Z",
                IsProcessAlive = _ => false,
                KillWorker = _ => false,
                SpawnWorker = _ => new JsonObject(),
                RunChecks = (_, _) => Task.FromResult<JsonObject?>(new JsonObject
                {
                    ["label"] = "dotnet test", ["exitCode"] = 0, ["timedOut"] = false, ["seconds"] = 0.4, ["output"] = "10 passed"
                })
            });
            rootSingle.Store["orchestratorId"] = "claude:lead";
            rootSingle.Store["mode"] = "auto";
            Assert.True((await rootSingle.SetAutonomyAsync("a", true))["ok"]!.GetValue<bool>());
            ((JsonObject)rootSingle.Store["autonomy"]!["a"]!)["started"] = true;
            SeedCompleteMegaTask(rootSingle, "a", "MT-2",
                CompleteResult("MT-2", "ST-1", "att-1", (JsonObject)passedOutcomes.DeepClone()));

            await rootSingle.AutonomyTickAsync();
            var call = Assert.Single(leadSingle.Invocations);
            Assert.Contains("Derived check outcomes: passed.", call.Question);
            Assert.Equal("GOAL_REACHED", Text(rootSingle.Store["autonomy"]!["a"]!["stopReason"]));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public async Task Autonomy_split_goal_complete_shortcut_blocks_GOAL_REACHED_when_checks_are_unmet()
    {
        var dir = Path.Combine(ScenarioParityTests.RealRootForTests(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar)), "planwharf-split-shortcut-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var root = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir,
                SessionId = "auto-session",
                Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                ReadPlan = _ => Task.FromResult(new NotebookPlan([
                    new NotebookProject("a", "A", dir, Revisions: [new NotebookRevision("Build and verify")])])),
                Now = () => "2026-01-01T00:00:00.000Z",
                IsProcessAlive = _ => false,
                KillWorker = _ => false,
                SpawnWorker = _ => new JsonObject()
            });
            root.Store["mode"] = "auto";
            Assert.True((await root.SetAutonomyAsync("a", true))["ok"]!.GetValue<bool>());
            var settings = (JsonObject)root.Store["autonomy"]!["a"]!;
            settings["started"] = true;

            SeedCompleteMegaTask(root, "a", "MT-split",
                CompleteResult("MT-split", "ST-1", "att-1", CheckOutcomes.Aggregate([
                    new JsonObject { ["command"] = "dotnet test", ["provenance"] = "observed", ["exitCode"] = 1, ["required"] = true, ["runtime"] = true }
                ])));
            root.EntryRow("a")["goalSplit"] = new JsonObject
            {
                ["version"] = 1,
                ["stage"] = "complete",
                ["partNumber"] = 1,
                ["replacementMegaTaskId"] = "MT-split"
            };

            await root.AutonomyTickAsync();

            Assert.Equal("CHECKS_UNMET", Text(settings["stopReason"]));
            Assert.NotEqual("GOAL_REACHED", Text(settings["stopReason"]));
            var logText = string.Join("\n", (root.EntryRow("a")["log"] as JsonArray ?? []).OfType<JsonObject>().Select(e => Text(e["text"])));
            Assert.Contains("dotnet test", logText);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public async Task Autonomy_evaluation_recovers_when_retried_worker_and_fresh_RunChecks_clear_prior_failures()
    {
        var dir = Path.Combine(ScenarioParityTests.RealRootForTests(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar)), "planwharf-eval-recover-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // 1) A negative-control RunChecks with exitCode 0 logs "did not run", never "failed, exit 0".
            var leadBlocked = new FakeLeadAdapter("""{"done":true,"next":null,"assumptions":[],"summary":"Done"}""");
            var rootNeg = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir,
                SessionId = "auto-session",
                Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                Models = new JsonArray(LeadModel()),
                AskModel = leadBlocked,
                ReadPlan = _ => Task.FromResult(new NotebookPlan([
                    new NotebookProject("a", "A", dir, Revisions: [new NotebookRevision("Build and verify")])])),
                Now = () => "2026-01-01T00:00:00.000Z",
                IsProcessAlive = _ => false,
                KillWorker = _ => false,
                SpawnWorker = _ => new JsonObject(),
                RunChecks = (_, _) => Task.FromResult<JsonObject?>(new JsonObject
                {
                    ["label"] = "npm test", ["exitCode"] = 0, ["timedOut"] = false, ["seconds"] = 0.2, ["output"] = "npm: command not found"
                })
            });
            rootNeg.Store["orchestratorId"] = "claude:lead";
            rootNeg.Store["mode"] = "auto";
            Assert.True((await rootNeg.SetAutonomyAsync("a", true))["ok"]!.GetValue<bool>());
            ((JsonObject)rootNeg.Store["autonomy"]!["a"]!)["started"] = true;
            SeedCompleteMegaTask(rootNeg, "a", "MT-neg",
                CompleteResult("MT-neg", "ST-1", "att-1", CheckOutcomes.Aggregate([])),
                CompleteResult("MT-neg", "ST-2", "att-2", CheckOutcomes.Aggregate([])));

            await rootNeg.AutonomyTickAsync();
            var negLogs = string.Join("\n", (rootNeg.EntryRow("a")["log"] as JsonArray ?? []).OfType<JsonObject>().Select(e => Text(e["text"])));
            Assert.Contains("Planwharf ran npm test: did not run (exit 0)", negLogs);
            Assert.DoesNotContain("failed, exit 0", negLogs);
            Assert.Equal("CHECKS_UNMET", Text(rootNeg.Store["autonomy"]!["a"]!["stopReason"]));

            // 2) An earlier failed worker-process crash + earlier failed npm test recover when ST-1 later completes on att-2 and RunChecks passes npm test.
            var leadPass = new FakeLeadAdapter("""{"done":true,"next":null,"assumptions":[],"summary":"Done"}""");
            var rootRecover = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir,
                SessionId = "auto-session",
                Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                Models = new JsonArray(LeadModel()),
                AskModel = leadPass,
                ReadPlan = _ => Task.FromResult(new NotebookPlan([
                    new NotebookProject("a", "A", dir, Revisions: [new NotebookRevision("Build and verify")])])),
                Now = () => "2026-01-01T00:00:00.000Z",
                IsProcessAlive = _ => false,
                KillWorker = _ => false,
                SpawnWorker = _ => new JsonObject(),
                RunChecks = (_, _) => Task.FromResult<JsonObject?>(new JsonObject
                {
                    ["label"] = "npm test", ["exitCode"] = 0, ["timedOut"] = false, ["seconds"] = 0.5, ["output"] = "8 passed"
                })
            });
            rootRecover.Store["orchestratorId"] = "claude:lead";
            rootRecover.Store["mode"] = "auto";
            Assert.True((await rootRecover.SetAutonomyAsync("a", true))["ok"]!.GetValue<bool>());
            ((JsonObject)rootRecover.Store["autonomy"]!["a"]!)["started"] = true;

            var execution = (JsonObject)rootRecover.Store["execution"]!;
            ((JsonArray)execution["subTasks"]!).Add((JsonNode)new JsonObject
            {
                ["id"] = "ST-1",
                ["megaTaskId"] = "MT-rec",
                ["title"] = "Build",
                ["status"] = "COMPLETE",
                ["attemptIds"] = new JsonArray("att-1", "att-2"),
                ["historicalCheckEntries"] = new JsonArray(
                    new JsonObject { ["command"] = "(worker process)", ["subTaskId"] = "ST-1", ["attemptId"] = "att-1", ["provenance"] = "observed", ["exitCode"] = 1, ["status"] = "FAILED" },
                    new JsonObject { ["command"] = "npm test", ["subTaskId"] = "ST-1", ["attemptId"] = "att-1", ["provenance"] = "observed", ["exitCode"] = 1, ["status"] = "FAILED" })
            });
            ((JsonArray)execution["subTasks"]!).Add((JsonNode)new JsonObject
            {
                ["id"] = "ST-2",
                ["megaTaskId"] = "MT-rec",
                ["title"] = "Verify",
                ["status"] = "COMPLETE",
                ["attemptIds"] = new JsonArray("att-3")
            });
            ((JsonArray)execution["results"]!).Add((JsonNode)CompleteResult("MT-rec", "ST-1", "att-2", CheckOutcomes.Aggregate([])));
            ((JsonArray)execution["results"]!).Add((JsonNode)CompleteResult("MT-rec", "ST-2", "att-3", CheckOutcomes.Aggregate([])));
            var mega = new JsonObject
            {
                ["id"] = "MT-rec",
                ["projectId"] = "a",
                ["taskId"] = "task-1",
                ["title"] = "Build project",
                ["goal"] = "Build and test project",
                ["status"] = "COMPLETE"
            };
            ((JsonArray)execution["megaTasks"]!).Add((JsonNode)mega);
            rootRecover.Bridge.Paint(mega);

            await rootRecover.AutonomyTickAsync();
            Assert.Empty(leadPass.Invocations);
            Assert.Equal("GOAL_REACHED", Text(rootRecover.Store["autonomy"]!["a"]!["stopReason"]));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}

public sealed class OrchestratorReviewLoopAnswerTests
{
    static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";

    [Theory]
    [InlineData("Accept the work as it is", false)]
    [InlineData("sì", false)]
    [InlineData("Accetto il lavoro così com'è. Non fare commit e fermati.", false)]
    [InlineData("Ok, I accept the work as it is. No commits, stop here.", false)]
    [InlineData("Accetto il lavoro, ma aggiungi un test", true)]
    [InlineData("I accept it if the tests pass", true)]
    [InlineData("Non accetto il lavoro: manca il test", true)]
    public async Task Written_acceptance_ends_the_work_and_starts_no_model(string answer, bool goesOn)
    {
        var dir = Path.Combine(ScenarioParityTests.RealRootForTests(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar)), "planwharf-review-loop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var asked = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var root = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir, SessionId = "auto-session", Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                ReadPlan = _ => Task.FromResult(new NotebookPlan([new NotebookProject("a", "A", dir, Revisions: [new NotebookRevision("Build")])])),
                Now = () => "2026-01-01T00:00:00.000Z", IsProcessAlive = _ => false, KillWorker = _ => false, SpawnWorker = _ => new JsonObject(),
                PrepareTask = (request, _) => { asked.TrySetResult("started"); return ValueTask.FromResult(new JsonObject { ["ok"] = true }); }
            });
            Assert.True((await root.SetAutonomyAsync("a", true))["ok"]!.GetValue<bool>());
            root.Store["autonomy"]!["a"]!["stopReason"] = "REVIEW_LOOP";
            ((JsonArray)root.Store["execution"]!["decisions"]!).Add((JsonNode)new JsonObject
            {
                ["id"] = "review-loop-MT-1", ["kind"] = "no-progress", ["projectId"] = "a", ["megaTaskId"] = "MT-1", ["breaks"] = true,
                ["at"] = "2026-01-01T00:00:00.000Z", ["answer"] = "", ["text"] = "Loop.", ["suggestion"] = "Accept the work as it is"
            });
            Assert.True(root.AnswerDecision("a", "review-loop-MT-1", answer)["ok"]!.GetValue<bool>());
            if (goesOn) Assert.Equal("started", await asked.Task.WaitAsync(TimeSpan.FromSeconds(10)));
            else
            {
                Assert.Equal("GOAL_REACHED", Text(root.Store["autonomy"]!["a"]!["stopReason"]));
                Assert.False(asked.Task.IsCompleted);
            }
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public async Task Accepting_a_review_loop_decision_ends_the_work_as_the_goal_reached()
    {
        var dir = Path.Combine(ScenarioParityTests.RealRootForTests(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar)), "planwharf-review-loop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var root = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir,
                SessionId = "auto-session",
                Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                ReadPlan = _ => Task.FromResult(new NotebookPlan([
                    new NotebookProject("a", "A", dir, Revisions: [new NotebookRevision("Build")])])),
                Now = () => "2026-01-01T00:00:00.000Z",
                IsProcessAlive = _ => false,
                KillWorker = _ => false,
                SpawnWorker = _ => new JsonObject()
            });
            Assert.True((await root.SetAutonomyAsync("a", true))["ok"]!.GetValue<bool>());
            var settings = (JsonObject)root.Store["autonomy"]!["a"]!;
            settings["stopReason"] = "REVIEW_LOOP";
            if (root.Store["execution"] is not JsonObject execution) { execution = new JsonObject(); root.Store["execution"] = execution; }
            if (execution["decisions"] is not JsonArray decisions) { decisions = new JsonArray(); execution["decisions"] = decisions; }
            decisions.Add((JsonNode)new JsonObject
            {
                ["id"] = "review-loop-MT-1", ["kind"] = "no-progress", ["projectId"] = "a", ["megaTaskId"] = "MT-1",
                ["breaks"] = true, ["at"] = "2026-01-01T00:00:00.000Z", ["answer"] = "",
                ["text"] = "The crew finished two works in a row and the lead sent each back as not done.",
                ["suggestion"] = "Accept the work as it is"
            });

            var answered = root.AnswerDecision("a", "review-loop-MT-1", "Accept the work as it is");
            Assert.True(answered["ok"]!.GetValue<bool>(), answered.ToJsonString());
            var after = (JsonObject)root.Store["autonomy"]!["a"]!;
            Assert.Equal("GOAL_REACHED", Text(after["stopReason"]));
            Assert.Null(after["preparing"]);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("timed-out")]
    [InlineData("unknown")]
    [InlineData("did-not-run")]
    public async Task Accepting_a_review_loop_decision_blocks_goal_reached_when_megatask_checks_are_unmet(string kind)
    {
        var dir = Path.Combine(ScenarioParityTests.RealRootForTests(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar)), "planwharf-review-loop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var root = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir,
                SessionId = "auto-session",
                Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                ReadPlan = _ => Task.FromResult(new NotebookPlan([
                    new NotebookProject("a", "A", dir, Revisions: [new NotebookRevision("Build")])])),
                Now = () => "2026-01-01T00:00:00.000Z",
                IsProcessAlive = _ => false,
                KillWorker = _ => false,
                SpawnWorker = _ => new JsonObject()
            });
            Assert.True((await root.SetAutonomyAsync("a", true))["ok"]!.GetValue<bool>());
            var settings = (JsonObject)root.Store["autonomy"]!["a"]!;
            settings["stopReason"] = "REVIEW_LOOP";
            var execution = (JsonObject)root.Store["execution"]!;
            var checkEntry = kind switch
            {
                "failed" => new JsonObject { ["command"] = "dotnet test", ["provenance"] = "observed", ["exitCode"] = 1, ["required"] = true, ["runtime"] = true },
                "timed-out" => new JsonObject { ["command"] = "dotnet test", ["provenance"] = "observed", ["timedOut"] = true, ["required"] = true, ["runtime"] = true },
                "unknown" => new JsonObject { ["command"] = "dotnet test", ["provenance"] = "reported", ["status"] = "PASSED", ["required"] = true, ["runtime"] = true },
                "did-not-run" => new JsonObject { ["command"] = "dotnet test", ["provenance"] = "observed", ["exitCode"] = 127, ["required"] = true, ["runtime"] = true },
                _ => throw new ArgumentOutOfRangeException(nameof(kind))
            };
            ((JsonArray)execution["megaTasks"]!).Add((JsonNode)new JsonObject
            {
                ["id"] = "MT-1",
                ["projectId"] = "a",
                ["status"] = "COMPLETE",
                ["checkOutcomes"] = CheckOutcomes.Aggregate([checkEntry])
            });
            ((JsonArray)execution["decisions"]!).Add((JsonNode)new JsonObject
            {
                ["id"] = "review-loop-MT-1", ["kind"] = "no-progress", ["projectId"] = "a", ["megaTaskId"] = "MT-1",
                ["breaks"] = true, ["at"] = "2026-01-01T00:00:00.000Z", ["answer"] = "",
                ["text"] = "The crew finished two works in a row and the lead sent each back as not done.",
                ["suggestion"] = "Accept the work as it is"
            });

            var answered = root.AnswerDecision("a", "review-loop-MT-1", "Accept the work as it is");
            Assert.True(answered["ok"]!.GetValue<bool>(), answered.ToJsonString());
            var after = (JsonObject)root.Store["autonomy"]!["a"]!;
            Assert.Equal("CHECKS_UNMET", Text(after["stopReason"]));
            Assert.NotEqual("GOAL_REACHED", Text(after["stopReason"]));
            var logText = string.Join("\n", (root.EntryRow("a")["log"] as JsonArray ?? []).OfType<JsonObject>().Select(e => Text(e["text"])));
            Assert.Contains("dotnet test", logText);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public async Task Accepting_a_review_loop_decision_blocks_goal_reached_from_row_checkOutcomes_and_allows_passed_or_zero_checks()
    {
        var dir = Path.Combine(ScenarioParityTests.RealRootForTests(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar)), "planwharf-review-loop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            Orchestrator CreateOrchestrator() => Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir,
                SessionId = "auto-session",
                Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                ReadPlan = _ => Task.FromResult(new NotebookPlan([
                    new NotebookProject("a", "A", dir, Revisions: [new NotebookRevision("Build")])])),
                Now = () => "2026-01-01T00:00:00.000Z",
                IsProcessAlive = _ => false,
                KillWorker = _ => false,
                SpawnWorker = _ => new JsonObject()
            });

            // 1) Unmet row checkOutcomes without MegaTask record still blocks GOAL_REACHED.
            var rootRowUnmet = CreateOrchestrator();
            Assert.True((await rootRowUnmet.SetAutonomyAsync("a", true))["ok"]!.GetValue<bool>());
            ((JsonObject)rootRowUnmet.Store["autonomy"]!["a"]!)["stopReason"] = "REVIEW_LOOP";
            rootRowUnmet.EntryRow("a")["megaTaskId"] = "MT-row";
            rootRowUnmet.EntryRow("a")["checkOutcomes"] = CheckOutcomes.Aggregate([
                new JsonObject { ["command"] = "npm test", ["provenance"] = "observed", ["exitCode"] = 1, ["required"] = true, ["runtime"] = true }
            ]);
            ((JsonArray)rootRowUnmet.Store["execution"]!["decisions"]!).Add((JsonNode)new JsonObject
            {
                ["id"] = "review-loop-MT-row", ["kind"] = "no-progress", ["projectId"] = "a", ["megaTaskId"] = "MT-row",
                ["breaks"] = true, ["at"] = "2026-01-01T00:00:00.000Z", ["answer"] = "",
                ["text"] = "Loop.", ["suggestion"] = "Accept the work as it is"
            });
            Assert.True(rootRowUnmet.AnswerDecision("a", "review-loop-MT-row", "yes")["ok"]!.GetValue<bool>());
            Assert.Equal("CHECKS_UNMET", Text(rootRowUnmet.Store["autonomy"]!["a"]!["stopReason"]));

            // 2) Observed passing checks allow GOAL_REACHED.
            var rootPassed = CreateOrchestrator();
            Assert.True((await rootPassed.SetAutonomyAsync("a", true))["ok"]!.GetValue<bool>());
            ((JsonObject)rootPassed.Store["autonomy"]!["a"]!)["stopReason"] = "REVIEW_LOOP";
            ((JsonArray)rootPassed.Store["execution"]!["megaTasks"]!).Add((JsonNode)new JsonObject
            {
                ["id"] = "MT-pass", ["projectId"] = "a", ["status"] = "COMPLETE",
                ["checkOutcomes"] = CheckOutcomes.Aggregate([
                    new JsonObject { ["command"] = "npm test", ["provenance"] = "observed", ["exitCode"] = 0, ["required"] = true, ["runtime"] = true }
                ])
            });
            ((JsonArray)rootPassed.Store["execution"]!["decisions"]!).Add((JsonNode)new JsonObject
            {
                ["id"] = "review-loop-MT-pass", ["kind"] = "no-progress", ["projectId"] = "a", ["megaTaskId"] = "MT-pass",
                ["breaks"] = true, ["at"] = "2026-01-01T00:00:00.000Z", ["answer"] = "",
                ["text"] = "Loop.", ["suggestion"] = "Accept the work as it is"
            });
            Assert.True(rootPassed.AnswerDecision("a", "review-loop-MT-pass", "yes")["ok"]!.GetValue<bool>());
            Assert.Equal("GOAL_REACHED", Text(rootPassed.Store["autonomy"]!["a"]!["stopReason"]));

            // 3) Zero required checks (doc-only) allow GOAL_REACHED.
            var rootDocOnly = CreateOrchestrator();
            Assert.True((await rootDocOnly.SetAutonomyAsync("a", true))["ok"]!.GetValue<bool>());
            ((JsonObject)rootDocOnly.Store["autonomy"]!["a"]!)["stopReason"] = "REVIEW_LOOP";
            ((JsonArray)rootDocOnly.Store["execution"]!["megaTasks"]!).Add((JsonNode)new JsonObject
            {
                ["id"] = "MT-doc", ["projectId"] = "a", ["status"] = "COMPLETE",
                ["checkOutcomes"] = CheckOutcomes.Aggregate([])
            });
            ((JsonArray)rootDocOnly.Store["execution"]!["decisions"]!).Add((JsonNode)new JsonObject
            {
                ["id"] = "review-loop-MT-doc", ["kind"] = "no-progress", ["projectId"] = "a", ["megaTaskId"] = "MT-doc",
                ["breaks"] = true, ["at"] = "2026-01-01T00:00:00.000Z", ["answer"] = "",
                ["text"] = "Loop.", ["suggestion"] = "Accept the work as it is"
            });
            Assert.True(rootDocOnly.AnswerDecision("a", "review-loop-MT-doc", "Accept the work as it is")["ok"]!.GetValue<bool>());
            Assert.Equal("GOAL_REACHED", Text(rootDocOnly.Store["autonomy"]!["a"]!["stopReason"]));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}

public sealed class OrchestratorBindAccountTests
{
    [Fact]
    public void An_unreadable_account_stored_as_null_is_not_a_change_every_time()
    {
        // As bindAccount in orchestrator.js. The owner's orchestrator.json has "claude": null and "antigravity": null;
        // reading null as "" made both look changed at every request (3 December 2026).
        var dir = Path.Combine(Path.GetTempPath(), "planwharf-bind-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var root = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir,
                SessionId = "bind-session",
                Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                ReadPlan = _ => Task.FromResult(new NotebookPlan([])),
                Now = () => "2026-01-01T00:00:00.000Z",
                IsProcessAlive = _ => false,
                KillWorker = _ => false,
                SpawnWorker = _ => new System.Text.Json.Nodes.JsonObject()
            });
            Assert.False(root.BindAccount("claude", null, commit: false), "never seen is not a change");
            Assert.False(root.BindAccount("claude", null));
            Assert.False(root.BindAccount("claude", null, commit: false), "null after null is not a change");
            Assert.False(root.BindAccount("claude", null));
            Assert.True(root.BindAccount("claude", "key-1", commit: false), "a real key after null is a change");
            Assert.True(root.BindAccount("claude", "key-1"));
            Assert.False(root.BindAccount("claude", "key-1"));
            Assert.True(root.BindAccount("claude", null), "back to unreadable is a change");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
