// Port of the createOrchestrator cases of engine/lifecycle.test.cjs, engine/worker-snapshot.test.cjs,
// engine/parallel-projects.test.cjs, engine/activity-sessions.test.cjs, engine/project-tools.test.cjs,
// engine/repository.test.cjs, engine/step-outcomes.test.cjs, engine/worker-containment.test.cjs and
// engine/app-updates.test.cjs that the Job 52 composition root owns.
using System.Text.Json;
using System.Text.Json.Nodes;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Engine.Tests;

public sealed class OrchestratorTests
{
    [Theory]
    [InlineData("roster")]
    [InlineData("lead")]
    [InlineData("snapshot")]
    public async Task Roster_initialization_and_persistence_share_state_ownership(string operation)
    {
        var dir = Path.Combine(Path.GetTempPath(), "planwharf-roster-gate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var persistStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var armed = 0;
        var orchestra = Orchestrator.Create(new OrchestratorOptions
        {
            Dir = dir,
            Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
            ReadPlan = _ => Task.FromResult(new NotebookPlan([])),
            Models = FixtureModels(),
            Now = () =>
            {
                if (Interlocked.CompareExchange(ref armed, 0, 1) == 1)
                {
                    entered.TrySetResult();
                    if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("Roster was not released.");
                }
                return "2026-12-01T00:00:00.000Z";
            }
        });
        Volatile.Write(ref armed, 1);
        var roster = Task.Run(async () =>
        {
            if (operation == "snapshot") await orchestra.SnapshotAsync();
            else if (operation == "lead") orchestra.LeadModel();
            else orchestra.Roster();
        });
        Task persist = Task.CompletedTask;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            // A dedicated thread reaches Persist while roster initialization is paused.
            // Before the fix Persist completes through the unowned roster boundary.
            persist = Task.Factory.StartNew(() =>
            {
                persistStarted.TrySetResult();
                orchestra.State.Persist();
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            await persistStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.NotSame(persist, await Task.WhenAny(persist, Task.Delay(250)));
        }
        finally
        {
            release.Set();
            try { await Task.WhenAll(roster, persist).WaitAsync(TimeSpan.FromSeconds(5)); }
            finally { Directory.Delete(dir, true); }
        }
    }

    static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";

    static JsonArray FixtureModels() => new(new JsonObject
    {
        ["id"] = "fixture", ["provider"] = "codex", ["cli"] = "gpt-6-luna", ["label"] = "Fixture",
        ["enabled"] = true, ["available"] = true, ["cost"] = 1, ["limit"] = 100
    });

    // A deterministic world: a temp folder, a fixed clock, fake process liveness and an in-memory worker.
    sealed class Harness : IDisposable
    {
        public string Dir { get; }
        public List<string> Projects { get; } = [];
        public int ExecutionVersion { get; set; } = 2;
        // The folder facts the engine sees: the test decides them, never the computer.
        public List<string> Names { get; } = [];
        public HashSet<int> Live { get; } = [];
        public bool KillAllowed { get; set; } = true;
        public int Ticks { get; private set; }
        public Orchestrator Orchestra { get; }
        public List<JsonObject> Spawned { get; } = [];

        public Harness(IEnumerable<string>? projects = null, bool withDir = true, Action<JsonObject>? seed = null)
        {
            Dir = Path.Combine(Path.GetTempPath(), "planwharf-orchestrator-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Dir);
            Projects.AddRange(projects ?? ["alpha"]);
            Orchestra = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = withDir ? Dir : null,
                Phase2 = true,
                SessionId = "session-1",
                Now = () => "2026-01-0" + (++Ticks % 9 + 1) + "T00:00:00.000Z",
                ReadPlan = _ => Task.FromResult(Plan()),
                Attempts = AttemptEngine.Create(Path.Combine(Dir, "attempts")),
                Models = FixtureModels(),
                InspectFolder = _ => new JsonObject
                {
                    ["git"] = false, ["dirty"] = new JsonArray(), ["fileCount"] = Names.Count,
                    ["names"] = new JsonArray([.. Names.Select(name => (JsonNode?)JsonValue.Create(name))])
                },
                IsProcessAlive = pid => Live.Contains(pid),
                KillWorker = pid => KillAllowed && Live.Remove(pid),
                SpawnWorker = info => { var pid = 1000 + Live.Count; Live.Add(pid); Spawned.Add(info); return new JsonObject { ["pid"] = pid }; }
            });
            seed?.Invoke(Orchestra.Store);
        }

        public NotebookPlan Plan() => new([.. Projects.Select(id => new NotebookProject(id, id, Dir,
            Revisions: [new NotebookRevision("Build it", Id: "1")],
            Tasks: [new NotebookTask("job-" + id, "Isolated task", "Fixture", "running", "1", ExecutionVersion)]))]);

        public JsonObject Item(string projectId) => new()
        {
            ["project"] = new JsonObject { ["id"] = projectId, ["name"] = projectId, ["folder"] = Dir },
            ["revisions"] = new JsonArray(new JsonObject { ["id"] = 1, ["direction"] = "Build it" })
        };

        public JsonObject Job(string projectId) => new()
        {
            ["id"] = "job-" + projectId, ["title"] = "Isolated task", ["detail"] = "Fixture",
            ["revision_id"] = 1, ["kind"] = "implementation", ["executionVersion"] = 2
        };

        public static JsonObject Part() => new() { ["slice"] = "Build", ["modelId"] = "fixture" };

        // Propose, approve and advance one MegaTask through the one bridge the root created.
        public JsonObject StartWork(string projectId)
        {
            var item = Item(projectId);
            var job = Job(projectId);
            var mega = Orchestra.Bridge.Propose(item, job, [Part()]);
            Orchestra.Bridge.Approve(projectId, Text(mega["id"]));
            Orchestra.Bridge.Advance(item, job, [Part()]);
            return mega;
        }

        public void Dispose()
        {
            try { Directory.Delete(Dir, true); } catch (IOException) { /* the folder is already gone */ }
            catch (UnauthorizedAccessException) { /* a worker log is still held */ }
        }
    }

    [Fact]
    public void Creation_wires_all_five_parts_and_the_bridge_over_one_store()
    {
        using var world = new Harness();
        var orchestra = world.Orchestra;

        // The bridge is built on the very store OrchestratorState loaded: one store, no split brain.
        Assert.Same(orchestra.Store, orchestra.Bridge.Options.Store);
        Assert.Same(orchestra.State.Store, orchestra.Store);

        // OrchestratorTeamModels answers for the roster and the lead.
        var roster = orchestra.Roster();
        Assert.Equal("fixture", Text(Assert.IsType<JsonObject>(Assert.Single(roster))["id"]));

        // OrchestratorLeadQuestions answers for the docs of the inspected folder.
        world.Names.Add("README.md");
        world.Names.Add("notes.txt");
        Assert.Equal(["README.md"], orchestra.DocsFor(world.Dir));

        // OrchestratorOrderParsing supplies the checkpoint words the root paints with.
        var row = orchestra.EntryRow("alpha");
        row["checkpoint"] = new JsonObject { ["reason"] = "stop" };
        orchestra.CorePaintCheckpoint(row, "alpha", "Isolated task");
        Assert.Equal("checkpointed", Text(row["status"]));
        Assert.Equal("Stopped alpha · Isolated task. Checkpoint saved.", Text(row["doing"]));

        // OrchestratorState owns the step and the pipeline of that row.
        Assert.Equal("watch", OrchestratorState.StepOf(row));
    }

    [Fact]
    public void Orchestrator_json_is_written_only_by_the_state_part_and_survives_a_reload()
    {
        using var world = new Harness();
        var file = Path.Combine(world.Dir, "orchestrator.json");
        Assert.False(File.Exists(file));

        world.Orchestra.Note("alpha", "A note of the lead.");
        world.Orchestra.Persist();
        Assert.True(File.Exists(file));
        Assert.Equal(file, world.Orchestra.State.StateFile);

        var reloaded = OrchestratorState.Load(world.Dir, new OrchestratorStateCollaborators());
        var log = Assert.IsType<JsonArray>(reloaded.EntryRow("alpha")["log"]);
        Assert.Equal("A note of the lead.", Text(log[0]!["text"]));
    }

    [Fact]
    public void Durable_rows_through_the_bridge_and_through_state_are_the_same_object()
    {
        using var world = new Harness();
        var orchestra = world.Orchestra;

        var fromState = orchestra.State.EntryRow("alpha");
        var fromRoot = orchestra.EntryRow("alpha");
        var fromBridge = orchestra.Bridge.Options.RowFor("alpha", null);
        Assert.Same(fromState, fromRoot);
        Assert.Same(fromState, fromBridge);

        // A research row with the asked MegaTask wins over the project row, and is still one object.
        var research = new JsonObject { ["id"] = "r1", ["projectId"] = "alpha", ["megaTaskId"] = "MT-1", ["status"] = "watching" };
        ((JsonArray)orchestra.Store["researches"]!).Add(research);
        Assert.Same(research, orchestra.Bridge.Options.RowFor("alpha", "MT-1"));
        Assert.Same(research, orchestra.RowFor("alpha", "MT-1"));
        Assert.Same(fromState, orchestra.RowFor("alpha", "MT-2"));

        // A note taken through the root is visible on the row the bridge holds: no copy was made.
        orchestra.Note("alpha", "Shared row.");
        Assert.Equal("Shared row.", Text((fromBridge["log"] as JsonArray)![0]!["text"]));
    }

    [Fact]
    public async Task Stopping_project_A_leaves_project_B_token_gate_and_row_untouched()
    {
        using var world = new Harness(["alpha", "beta"]);
        var orchestra = world.Orchestra;

        var alphaToken = orchestra.NewAskToken("alpha");
        var betaToken = orchestra.NewAskToken("beta");
        var alphaCancellation = orchestra.AskCancellation("alpha");
        var betaCancellation = orchestra.AskCancellation("beta");
        orchestra.Note("beta", "Beta keeps working.");

        orchestra.CancelAsk("alpha");

        Assert.False(orchestra.AskCurrent(alphaToken));
        Assert.True(alphaCancellation.IsCancellationRequested);
        Assert.True(orchestra.AskCurrent(betaToken));
        Assert.False(betaCancellation.IsCancellationRequested);
        Assert.Equal("Beta keeps working.", Text((orchestra.EntryRow("beta")["log"] as JsonArray)![0]!["text"]));
        Assert.Empty(orchestra.EntryRow("alpha")["log"] as JsonArray ?? []);

        // Beta's gate is free while alpha's is held: different projects run fully in parallel.
        var betaRan = false;
        await orchestra.WithProjectGateAsync("alpha", async () =>
        {
            var beta = orchestra.WithProjectGateAsync("beta", () => { betaRan = true; return Task.CompletedTask; });
            Assert.Same(beta, await Task.WhenAny(beta, Task.Delay(TimeSpan.FromSeconds(5))));
            await beta;
        });
        Assert.True(betaRan);
    }

    [Fact]
    public async Task Orders_of_one_project_run_one_after_another()
    {
        using var world = new Harness();
        var orchestra = world.Orchestra;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var order = new List<string>();
        // The first order holds the gate in its own flow; the second is a different order of the project.
        var holder = Task.Run(() => orchestra.WithProjectGateAsync("alpha", async () =>
        {
            order.Add("first");
            entered.SetResult();
            await release.Task;
        }));
        await entered.Task;
        var second = orchestra.WithProjectGateAsync("alpha", () => { order.Add("second"); return Task.CompletedTask; });
        Assert.NotSame(second, await Task.WhenAny(second, Task.Delay(TimeSpan.FromMilliseconds(250))));
        Assert.Equal(["first"], order);
        release.SetResult();
        await holder;
        Assert.Same(second, await Task.WhenAny(second, Task.Delay(TimeSpan.FromSeconds(5))));
        await second;
        Assert.Equal(["first", "second"], order);

        // Re-entering the same project's gate inside its own order does not deadlock.
        var nested = await orchestra.WithProjectGateAsync("alpha", () =>
            orchestra.WithProjectGateAsync("alpha", () => Task.FromResult(orchestra.HoldsProjectGate("alpha"))));
        Assert.True(nested);
        Assert.False(orchestra.HoldsProjectGate("alpha"));
    }

    [Fact]
    public void The_project_context_is_the_flow_s_own_and_leaves_no_trace()
    {
        using var world = new Harness(["alpha", "beta"]);
        var orchestra = world.Orchestra;
        Assert.Null(orchestra.CurrentProjectId);
        var inside = orchestra.WithTeam("alpha", () => orchestra.CurrentProjectId);
        Assert.Equal("alpha", inside);
        Assert.Null(orchestra.CurrentProjectId);

        ((JsonObject)orchestra.Store["savingModes"]!)["beta"] = "ultra-safe";
        Assert.Equal("normal", orchestra.SavingModeOf("alpha"));
        Assert.Equal("ultra-safe", orchestra.SavingModeOf("beta"));
        Assert.Equal("plan", orchestra.ChatModeOf("alpha"));
    }

    [Fact]
    public async Task Snapshot_refreshes_research_and_tick_persists_the_store()
    {
        using var world = new Harness();
        var orchestra = world.Orchestra;
        ((JsonArray)orchestra.Store["researches"]!).Add(new JsonObject
        {
            ["id"] = "r1", ["projectId"] = "alpha", ["status"] = "watching", ["pid"] = 4242
        });

        var snapshot = await orchestra.SnapshotAsync("alpha");
        Assert.Equal("alpha", Assert.Single(snapshot.Projects).Id);
        // A watched research whose process is gone is refreshed before the view is built.
        Assert.Equal("failed", Text(((JsonArray)orchestra.Store["researches"]!)[0]!["status"]));

        await orchestra.TickAsync("alpha");
        var stored = JsonNode.Parse(File.ReadAllText(Path.Combine(world.Dir, "orchestrator.json")))!.AsObject();
        Assert.Equal("failed", Text(stored["researches"]![0]!["status"]));
        var sessions = stored["sessions"]!.AsArray();
        Assert.Equal("session-1", Text(sessions[sessions.Count - 1]!["id"]));
    }

    [Fact]
    public async Task Activity_session_page_refuses_an_unknown_project_and_an_invalid_page()
    {
        using var world = new Harness();
        var orchestra = world.Orchestra;
        await Assert.ThrowsAsync<InvalidOperationException>(() => orchestra.ActivitySessionPageAsync("ghost"));
        Assert.Equal("Invalid activity session page.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => orchestra.ActivitySessionPageAsync("alpha", -1))).Message);
        var page = await orchestra.ActivitySessionPageAsync("alpha");
        Assert.Equal("alpha", page.ProjectId);
        Assert.Equal(0, page.Offset);
        Assert.Empty(page.Sessions);
    }

    [Fact]
    public async Task Inspect_repository_keeps_the_repository_and_the_facts_on_the_project_row()
    {
        using var world = new Harness();
        var orchestra = world.Orchestra;
        world.Names.Add("README.md");

        var missing = await orchestra.InspectRepositoryAsync("ghost");
        Assert.False(missing.Ok);
        Assert.Equal("project not found", missing.Reason);

        var result = await orchestra.InspectRepositoryAsync("alpha");
        Assert.True(result.Ok);
        var row = orchestra.EntryRow("alpha");
        Assert.Equal(ScenarioParityTests.RealRootForTests(world.Dir), Text(row["repository"]!["folder"]));
        Assert.Equal(1, row["facts"]!["fileCount"]!.GetValue<int>());
    }

    [Fact]
    public void Step_outcomes_come_from_the_engine_folder_and_nowhere_else()
    {
        using var withoutDir = new Harness(withDir: false);
        Assert.Empty(withoutDir.Orchestra.StepOutcomes());

        using var world = new Harness();
        Assert.Empty(world.Orchestra.StepOutcomes());
        StepOutcomes.AppendStepOutcome(world.Dir, new JsonObject
        {
            ["subTaskId"] = "MT-1-ST-01", ["status"] = "COMPLETE", ["role"] = "worker",
            ["model"] = "fixture", ["at"] = "2026-01-01T00:00:00.000Z"
        });
        Assert.Single(world.Orchestra.StepOutcomes());
    }

    [Fact]
    public void Pid_for_an_attempt_reads_the_project_row_then_the_research_rows()
    {
        using var world = new Harness();
        var orchestra = world.Orchestra;
        Assert.Null(orchestra.PidFor(null));
        Assert.Null(orchestra.PidFor(new JsonObject()));

        var row = orchestra.EntryRow("alpha");
        row["attemptId"] = "attempt-1";
        row["workerPid"] = 0;
        // JavaScript returns null for a pid of 0: an unclaimed worker is not a process.
        Assert.Null(orchestra.PidFor(new JsonObject { ["id"] = "attempt-1" }));
        row["workerPid"] = 777;
        Assert.Equal(777, orchestra.PidFor(new JsonObject { ["id"] = "attempt-1" }));

        ((JsonArray)orchestra.Store["researches"]!).Add(new JsonObject { ["attemptId"] = "attempt-2", ["pid"] = 999 });
        Assert.Equal(999, orchestra.PidFor(new JsonObject { ["id"] = "attempt-2" }));
        Assert.Null(orchestra.PidFor(new JsonObject { ["id"] = "attempt-3" }));
    }

    [Fact]
    public void Restore_imported_and_the_execution_view_share_the_one_durable_execution()
    {
        using var world = new Harness();
        var orchestra = world.Orchestra;
        var imported = new JsonObject
        {
            ["megaTasks"] = new JsonArray(new JsonObject
            {
                ["id"] = "MT-imported", ["projectId"] = "alpha", ["title"] = "Imported", ["status"] = "COMPLETE"
            }),
            ["subTasks"] = new JsonArray(), ["results"] = new JsonArray(),
            ["checkpoints"] = new JsonArray(), ["timeline"] = new JsonArray()
        };
        var restored = orchestra.RestoreImported("alpha", imported);
        Assert.True(restored["ok"]!.GetValue<bool>());
        Assert.Equal("MT-imported", Text(restored["execution"]!["megaTasks"]![0]!["id"]));
        Assert.Equal("MT-imported", Text(orchestra.ExecutionView("alpha")["megaTasks"]![0]!["id"]));
        // The view is built from the one store the bridge and the state share.
        Assert.Equal("MT-imported", Text(orchestra.Store["execution"]!["megaTasks"]![0]!["id"]));
    }

    [Fact]
    public async Task Two_active_projects_checkpoint_durably_and_an_unkillable_worker_blocks_the_update()
    {
        using var world = new Harness(["one", "two"]);
        var orchestra = world.Orchestra;
        foreach (var projectId in world.Projects) world.StartWork(projectId);
        Assert.Equal(2, world.Live.Count);

        world.KillAllowed = false;
        var blocked = await Assert.ThrowsAsync<InvalidOperationException>(() => orchestra.CheckpointForUpdateAsync());
        Assert.StartsWith("Checkpoint failed: ", blocked.Message);
        Assert.Equal(2, world.Live.Count);

        world.KillAllowed = true;
        Assert.True((await orchestra.CheckpointForUpdateAsync())["ok"]!.GetValue<bool>());
        Assert.Empty(world.Live);
        foreach (var projectId in world.Projects)
        {
            var durable = orchestra.ExecutionView(projectId);
            Assert.NotEmpty(durable["checkpoints"]!.AsArray());
            Assert.Equal("PAUSED", Text(durable["megaTasks"]![0]!["status"]));
            // The paused work is the one the bridge painted on the shared row.
            Assert.Equal(Text(durable["megaTasks"]![0]!["id"]), Text(orchestra.EntryRow(projectId)["megaTaskId"]));
        }
        var stored = JsonNode.Parse(File.ReadAllText(Path.Combine(world.Dir, "orchestrator.json")))!.AsObject();
        Assert.True(stored["execution"]!["checkpoints"]!.AsArray().Count >= 2);
    }

    [Fact]
    public void Stopping_the_work_of_one_project_leaves_the_other_project_s_workers_alive()
    {
        using var world = new Harness(["one", "two"]);
        var orchestra = world.Orchestra;
        var first = world.StartWork("one");
        var second = world.StartWork("two");
        Assert.Equal(2, world.Live.Count);

        orchestra.Bridge.Stop(world.Item("one"), world.Job("one"), Text(first["id"]));

        Assert.Single(world.Live);
        Assert.Equal("PAUSED", Text(orchestra.ExecutionView("one")["megaTasks"]![0]!["status"]));
        Assert.Equal("RUNNING", Text(orchestra.ExecutionView("two")["megaTasks"]![0]!["status"]));
        Assert.Equal(Text(second["id"]), Text(orchestra.EntryRow("two")["megaTaskId"]));
        // Each project's snapshot sees only its own work.
        Assert.Single(orchestra.ExecutionView("one")["megaTasks"]!.AsArray());
        Assert.Single(orchestra.ExecutionView("two")["megaTasks"]!.AsArray());
    }

    [Fact]
    public async Task Shutdown_stops_watched_research_and_leaves_every_other_row_alone()
    {
        using var world = new Harness(["one", "two"]);
        var orchestra = world.Orchestra;
        world.Live.Add(5150);
        ((JsonArray)orchestra.Store["researches"]!).Add(new JsonObject
        {
            ["id"] = "r1", ["projectId"] = "one", ["status"] = "watching", ["pid"] = 5150, ["alive"] = true
        });
        ((JsonArray)orchestra.Store["researches"]!).Add(new JsonObject
        {
            ["id"] = "r2", ["projectId"] = "two", ["status"] = "complete", ["reason"] = "historical"
        });

        await orchestra.ShutdownAsync();

        var researches = (JsonArray)orchestra.Store["researches"]!;
        Assert.Equal("checkpointed", Text(researches[0]!["status"]));
        Assert.Equal("Notebook shutdown; research evidence preserved.", Text(researches[0]!["reason"]));
        // A finished research keeps its own status and reason across the shutdown.
        Assert.Equal("complete", Text(researches[1]!["status"]));
        Assert.Equal("historical", Text(researches[1]!["reason"]));
        Assert.True(orchestra.IsShuttingDown);
        Assert.True(File.Exists(Path.Combine(world.Dir, "orchestrator.json")));
    }

    [Fact]
    public async Task Shutdown_checkpoints_a_watching_project_without_the_notebook()
    {
        using var world = new Harness();
        world.ExecutionVersion = 1;
        var orchestra = world.Orchestra;
        var row = orchestra.EntryRow("alpha");
        row["status"] = "watching";
        row["jobId"] = "job-alpha";
        row["jobTitle"] = "Isolated task";
        row["workerPid"] = 4100;
        world.Live.Add(4100);
        // Legacy work (no executionVersion 2 MegaTask) is checkpointed by the root itself.
        await orchestra.ShutdownAsync();

        Assert.Equal("checkpointed", Text(row["status"]));
        Assert.Equal("Stopped. Checkpoint saved.", Text(row["workerActivity"]));
        Assert.Equal("Resume from checkpoint", Text(row["waitingFor"]));
        Assert.Equal("shutdown", Text(row["checkpoint"]!["reason"]));
        Assert.Empty(world.Live);
        Assert.True(File.Exists(Path.Combine(world.Dir, "checkpoints", "alpha.json")));
    }

    [Fact]
    public void Inspection_refuses_a_folder_that_is_not_a_linked_project_folder()
    {
        using var world = new Harness();
        var orchestra = world.Orchestra;
        Assert.Equal("Relink a real local project folder before inspection.",
            Text(orchestra.Inspect(null)["error"]));
        Assert.Equal("Relink a real local project folder before inspection.",
            Text(orchestra.Inspect("not-an-absolute-path")["error"]));
        Assert.Equal("Relink a real local project folder before inspection.",
            Text(orchestra.Inspect(Path.Combine(world.Dir, "missing"))["error"]));

        var facts = orchestra.Inspect(world.Dir);
        Assert.Null(facts["error"]);
        Assert.Equal(ScenarioParityTests.RealRootForTests(world.Dir), Text(facts["folder"]));
        Assert.Empty(orchestra.DocsFor(Path.Combine(world.Dir, "missing")));
    }

    [Fact]
    public void A_part_may_install_its_own_bridge_decisions_without_editing_the_core()
    {
        using var world = new Harness();
        var orchestra = world.Orchestra;
        var sub = new JsonObject { ["id"] = "MT-1-ST-01", ["megaTaskId"] = "MT-1", ["type"] = "IMPLEMENTATION" };
        var worker = Assert.IsType<JsonObject>(orchestra.Roster()[0]);

        // Without a hook the core's own default answers, exactly as the JavaScript bridge does.
        Assert.True(orchestra.Bridge.Options.WorkerEligible!(worker, sub));

        var asked = 0;
        orchestra.InstallBridgeHooks(new OrchestratorBridgeHooks
        {
            WorkerEligible = (_, _) => { asked++; return false; },
            ResolveWorker = (_, _) => null
        });
        Assert.False(orchestra.Bridge.Options.WorkerEligible!(worker, sub));
        Assert.Equal(1, asked);
        Assert.Null(orchestra.Bridge.Options.ResolveWorker!(worker, sub));
    }

    [Fact]
    public void Quota_limits_follow_the_model_then_its_company_then_the_general_setting()
    {
        using var world = new Harness();
        var orchestra = world.Orchestra;
        var model = Assert.IsType<JsonObject>(orchestra.Roster()[0]);
        var pool = Text(model["quotaPoolId"]) is { Length: > 0 } own ? own : Text(model["plan"]);

        Assert.Equal("general", orchestra.CoreLimitSource(model));
        var general = orchestra.CoreLimitText(model);

        orchestra.Store["poolLimits"] = new JsonObject { [pool] = new JsonObject { ["fiveHourPercent"] = 40, ["weeklyPercent"] = 40 } };
        Assert.Equal("company", orchestra.CoreLimitSource(model));
        Assert.Equal("40%", orchestra.CoreLimitText(model));

        orchestra.Store["quotaLimits"] = new JsonObject { ["fixture"] = new JsonObject { ["fiveHourPercent"] = 10, ["weeklyPercent"] = 20 } };
        Assert.Equal("model", orchestra.CoreLimitSource(model));
        Assert.Equal("10% on 5 hours, 20% on the week", orchestra.CoreLimitText(model));

        orchestra.Store["quotaLimits"] = new JsonObject { ["fixture"] = new JsonObject { ["none"] = true } };
        Assert.Equal("no limit", orchestra.CoreLimitText(model));
        Assert.False(orchestra.CoreIsLowQuota(model));
        Assert.NotEqual("no limit", general);
    }

    [Fact]
    public void Create_refuses_without_the_notebook_or_the_attempt_store()
    {
        Assert.Throws<ArgumentException>(() => Orchestrator.Create(new OrchestratorOptions
        {
            Attempts = AttemptEngine.Create(Path.Combine(Path.GetTempPath(), "planwharf-no-plan-" + Guid.NewGuid().ToString("N")))
        }));
        Assert.Throws<ArgumentException>(() => Orchestrator.Create(new OrchestratorOptions
        {
            ReadPlan = _ => Task.FromResult(new NotebookPlan([]))
        }));
        Assert.Throws<ArgumentNullException>(() => Orchestrator.Create(null!));
    }

    sealed class RecordingLeadAdapter : OrchestratorLeadQuestions.ILeadModelAdapter
    {
        public TaskCompletionSource<OrchestratorLeadQuestions.LeadSpokenResponse>? Pending { get; set; }
        public TaskCompletionSource? Entered { get; set; }
        public ValueTask<OrchestratorLeadQuestions.LeadSpokenResponse> AskModelAsync(
            OrchestratorLeadQuestions.LeadAskInvocation invocation,
            CancellationToken cancellationToken = default)
        {
            if (Pending is not null)
            {
                Entered?.TrySetResult();
                cancellationToken.Register(() => Pending.TrySetCanceled(cancellationToken));
                return new ValueTask<OrchestratorLeadQuestions.LeadSpokenResponse>(Pending.Task);
            }
            return ValueTask.FromResult(new OrchestratorLeadQuestions.LeadSpokenResponse(
                Answer: "All clear.",
                ProcessExit: 0,
                Tokens: new JsonObject { ["input"] = 12, ["output"] = 7 }));
        }
    }

    [Fact]
    public async Task Snapshot_and_tick_enrich_parity_fields_and_serialize_camel_case_json()
    {
        using var withoutDir = new Harness(withDir: false);
        Assert.Null(withoutDir.Orchestra.Ledger);
        var defaultSnap = await withoutDir.Orchestra.SnapshotAsync();
        Assert.Empty(defaultSnap.StepOutcomes);
        Assert.NotNull(defaultSnap.AiUsage["orchestrator"]);
        Assert.NotNull(defaultSnap.AiUsage["workers"]);
        Assert.NotNull(defaultSnap.AiUsage["supervisors"]);
        Assert.NotNull(defaultSnap.AiUsage["recent"]);
        Assert.NotNull(defaultSnap.AiUsage["stepOutcomes"]);

        var dir = Path.Combine(Path.GetTempPath(), "planwharf-parity-snap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var providers = new JsonArray(
                new JsonObject
                {
                    ["id"] = "claude", ["label"] = "Claude Code", ["adapter"] = "claude", ["quotaPoolId"] = "Claude", ["enabled"] = true,
                    ["models"] = new JsonArray(
                        new JsonObject { ["id"] = "lead-current", ["cli"] = "claude-opus-4-6", ["label"] = "Opus", ["kind"] = "premium", ["enabled"] = true },
                        new JsonObject { ["id"] = "backup-1", ["cli"] = "claude-sonnet-4-6", ["label"] = "Sonnet", ["kind"] = "default", ["enabled"] = true })
                },
                new JsonObject
                {
                    ["id"] = "codex", ["label"] = "ChatGPT", ["adapter"] = "codex", ["quotaPoolId"] = "ChatGPT", ["enabled"] = true,
                    ["models"] = new JsonArray(
                        new JsonObject { ["id"] = "backup-2", ["cli"] = "gpt-6-astra", ["label"] = "Astra", ["kind"] = "premium", ["enabled"] = true },
                        new JsonObject { ["id"] = "backup-3", ["cli"] = "gpt-5.4", ["label"] = "GPT 5.4", ["kind"] = "default", ["enabled"] = true },
                        new JsonObject { ["id"] = "backup-4", ["cli"] = "gpt-5.3", ["label"] = "GPT 5.3", ["kind"] = "default", ["enabled"] = true },
                        new JsonObject { ["id"] = "backup-5", ["cli"] = "gpt-5.2", ["label"] = "GPT 5.2", ["kind"] = "default", ["enabled"] = true },
                        new JsonObject { ["id"] = "backup-6", ["cli"] = "gpt-5.1", ["label"] = "GPT 5.1", ["kind"] = "default", ["enabled"] = true },
                        new JsonObject { ["id"] = "benched", ["cli"] = "gpt-6-luna", ["label"] = "Benched", ["kind"] = "local", ["enabled"] = true })
                },
                new JsonObject
                {
                    ["id"] = "grok", ["label"] = "Grok", ["adapter"] = "grok", ["quotaPoolId"] = "Grok", ["enabled"] = true,
                    ["models"] = new JsonArray(
                        new JsonObject { ["id"] = "low-backup", ["cli"] = "grok-4", ["label"] = "Grok 4", ["kind"] = "premium", ["enabled"] = true })
                });

            var plansPayload = new JsonArray(
                new JsonObject { ["id"] = "Claude", ["readable"] = true, ["leftPct"] = 80, ["pct"] = 20 },
                new JsonObject { ["id"] = "ChatGPT", ["readable"] = true, ["leftPct"] = 70, ["pct"] = 30 },
                new JsonObject { ["id"] = "Grok", ["readable"] = true, ["leftPct"] = 10, ["pct"] = 90 });

            var orchestra = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir,
                Phase2 = true,
                SessionId = "snap-session",
                Now = () => "2026-01-01T00:00:00.000Z",
                ReadPlan = _ => Task.FromResult(new NotebookPlan([new NotebookProject("alpha", "Alpha", dir)])),
                Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                Providers = providers,
                FetchPlans = _ => Task.FromResult((JsonArray)plansPayload.DeepClone())
            });
            orchestra.Store["orchestratorId"] = "lead-current";
            orchestra.Store["notLead"] = new JsonArray("lead-current", "backup-6");
            orchestra.Store["enabled"] = new JsonObject { ["benched"] = false };
            orchestra.Store["modelRoles"] = new JsonObject
            {
                ["benched"] = new JsonObject { ["orchestrator"] = false, ["worker"] = false, ["verifier"] = false, ["reviewer"] = false }
            };
            orchestra.Store["providerPolicies"] = new JsonObject
            {
                ["claude"] = new JsonObject { ["minRemainingPercent"] = 20, ["alwaysApprove"] = true }
            };
            StepOutcomes.AppendStepOutcome(dir, new JsonObject
            {
                ["model"] = "backup-2", ["role"] = "Build", ["accepted"] = true
            });

            await orchestra.RefreshPlansAsync(force: true);

            foreach (var snap in new[] { await orchestra.SnapshotAsync(), await orchestra.TickAsync() })
            {
                Assert.Equal(3, snap.Plans.Count);
                Assert.Equal("Claude", Text(snap.Plans[0]["id"]));
                // Snapshot plans are cloned so mutating them never mutates _plansLive.
                snap.Plans[0]["leftPct"] = 1;
                Assert.Equal(80, orchestra.PlansLive[0]!["leftPct"]!.GetValue<int>());

                var claudeProvider = Assert.Single(snap.Providers, p => Text(p["id"]) == "claude");
                Assert.Equal("saved", Text(claudeProvider["policySource"]));
                Assert.True(claudeProvider["policy"]!["alwaysApprove"]!.GetValue<bool>());
                Assert.Equal("ok", Text(claudeProvider["usagePolicy"]!["state"]));

                var outcome = Assert.Single(snap.StepOutcomes);
                Assert.Equal("backup-2", Text(outcome["model"]));
                Assert.Equal(1, outcome["steps"]!.GetValue<int>());
                Assert.Single((JsonArray)snap.AiUsage["stepOutcomes"]!);

                // Current orchestratorId stays in LeadOrder even when marked notLead, while benched & other notLead stay out.
                Assert.Contains("lead-current", snap.LeadOrder);
                Assert.DoesNotContain("benched", snap.LeadOrder);
                Assert.DoesNotContain("backup-6", snap.LeadOrder);

                // LeadBackups excludes current lead, low-quota grok, notLead backup-6, and caps at 5.
                Assert.Equal(5, snap.LeadBackups.Count);
                Assert.DoesNotContain("lead-current", snap.LeadBackups);
                Assert.DoesNotContain("low-backup", snap.LeadBackups);
                Assert.DoesNotContain("backup-6", snap.LeadBackups);
                // The low-quota model could lead but is at its limit; a model kept out of the lead is not listed.
                Assert.Contains("low-backup", snap.LeadBackupsAtLimit);
                Assert.DoesNotContain("backup-6", snap.LeadBackupsAtLimit);
                Assert.DoesNotContain("lead-current", snap.LeadBackupsAtLimit);

                var json = JsonSerializer.SerializeToNode(snap, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })!.AsObject();
                foreach (var key in new[] { "plans", "providers", "aiUsage", "stepOutcomes", "leadOrder", "leadBackups", "leadBackupsAtLimit" })
                    Assert.True(json.ContainsKey(key), $"Missing serialized key '{key}'.");
            }
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public async Task Invocation_ledger_records_lead_abort_and_worker_reconcile_into_ai_usage()
    {
        var dir = Path.Combine(Path.GetTempPath(), "planwharf-ledger-orch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var live = new HashSet<int>();
            var lead = new RecordingLeadAdapter();
            var orchestra = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir,
                Phase2 = true,
                SessionId = "ledger-session",
                Now = () => "2026-01-01T00:00:00.000Z",
                ReadPlan = _ => Task.FromResult(new NotebookPlan([new NotebookProject("alpha", "Alpha", dir,
                    Revisions: [new NotebookRevision("Ship it", Id: "1")],
                    Tasks: [new NotebookTask("job-alpha", "Build it", "Fixture", "running", "1", 2)])])),
                Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                Models = FixtureModels(),
                InspectFolder = _ => new JsonObject { ["git"] = false, ["dirty"] = new JsonArray(), ["fileCount"] = 0, ["names"] = new JsonArray() },
                IsProcessAlive = pid => live.Contains(pid),
                KillWorker = pid => live.Remove(pid),
                SpawnWorker = _ => { live.Add(701); return new JsonObject { ["pid"] = 701 }; },
                AskModel = lead
            });
            orchestra.Store["orchestratorId"] = "fixture";

            var asked = await orchestra.AskAsync("How is alpha?", "alpha");
            Assert.True(asked["ok"]!.GetValue<bool>());

            // Hold a second ask open and cancel it so AbortAsk marks it BLOCKED in the ledger.
            lead.Entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lead.Pending = new TaskCompletionSource<OrchestratorLeadQuestions.LeadSpokenResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            var inFlight = orchestra.AskAsync("Still there?", "alpha");
            await lead.Entered.Task;
            await orchestra.AbortAskAsync("alpha");
            lead.Pending.TrySetResult(new OrchestratorLeadQuestions.LeadSpokenResponse(Answer: "late"));
            var cancelled = await inFlight;
            Assert.True(cancelled["cancelled"]!.GetValue<bool>());

            var job = new JsonObject { ["id"] = "job-alpha", ["title"] = "Build it", ["detail"] = "Fixture", ["revision_id"] = "1", ["executionVersion"] = 2 };
            var mega = orchestra.Bridge.Propose(
                new JsonObject { ["project"] = new JsonObject { ["id"] = "alpha", ["name"] = "Alpha", ["folder"] = dir }, ["revisions"] = new JsonArray() },
                job,
                [Harness.Part()]);
            orchestra.Bridge.Approve("alpha", Text(mega["id"]));
            orchestra.Bridge.Advance(
                new JsonObject { ["project"] = new JsonObject { ["id"] = "alpha", ["name"] = "Alpha", ["folder"] = dir }, ["revisions"] = new JsonArray() },
                job,
                [Harness.Part()]);

            // Process exits while result file lacks STATUS: COMPLETE -> SnapshotAsync reconciles worker as BLOCKED.
            live.Clear();
            var snap = await orchestra.SnapshotAsync("alpha");
            Assert.NotNull(orchestra.Ledger);
            Assert.True(File.Exists(Path.Combine(dir, "invocations.jsonl")));
            var orchRow = Assert.IsType<JsonObject>(Assert.Single((JsonArray)snap.AiUsage["orchestrator"]!));
            Assert.Equal(2, orchRow["calls"]!.GetValue<int>());
            Assert.Equal(1, orchRow["COMPLETE"]!.GetValue<int>());
            Assert.Equal(1, orchRow["BLOCKED"]!.GetValue<int>());
            var workerRow = Assert.IsType<JsonObject>(Assert.Single((JsonArray)snap.AiUsage["workers"]!));
            Assert.Equal(1, workerRow["calls"]!.GetValue<int>());
            Assert.Equal(1, workerRow["BLOCKED"]!.GetValue<int>());
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public async Task A_slow_repository_read_does_not_hold_other_requests()
    {
        // Owner's diary, 4 December 2026: the Decisions panel waited 10 s behind a 12 s repository read.
        var dir = Path.Combine(ScenarioParityTests.RealRootForTests(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar)), "planwharf-repo-slow-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var plan = new NotebookPlan([new NotebookProject("alpha", "Alpha", dir, Github: "https://github.com/org/alpha")]);
            var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var orchestra = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir,
                Phase2 = true,
                SessionId = "slow-session",
                Now = () => "2026-01-01T00:00:00.000Z",
                ReadPlan = _ => Task.FromResult(plan),
                Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                Models = FixtureModels(),
                InspectFolder = _ => new JsonObject { ["git"] = false, ["dirty"] = new JsonArray(), ["fileCount"] = 0, ["names"] = new JsonArray() },
                ReadRepository = async (_, _, _) =>
                {
                    reading.TrySetResult();
                    await release.Task;
                    return new RepositoryInfo(DateTimeOffset.UtcNow.ToString("O"), dir, "https://github.com/org/alpha", null, null, null, null);
                }
            });
            var inspect = orchestra.InspectRepositoryAsync("alpha");
            await reading.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var inbox = orchestra.DecisionsInboxAsync();
            var snapshot = orchestra.SnapshotAsync();
            Assert.Same(inbox, await Task.WhenAny(inbox, Task.Delay(TimeSpan.FromSeconds(5))));
            Assert.Same(snapshot, await Task.WhenAny(snapshot, Task.Delay(TimeSpan.FromSeconds(5))));
            release.SetResult();
            Assert.True((await inspect).Ok);
            Assert.Equal("https://github.com/org/alpha", Text(orchestra.EntryRow("alpha")["repository"]!["github"]));
        }
        finally { release.TrySetResult(); try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public async Task A_repository_refresh_waiting_for_the_state_does_not_block_a_tick_for_ever()
    {
        // The owner's first C# start (3 December 2026): the tick held the state gate and waited for the repository
        // lock, while the 4-second monitor's repository refresh held that lock and waited for the gate.
        var dir = Path.Combine(ScenarioParityTests.RealRootForTests(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar)), "planwharf-repo-gate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var plan = new NotebookPlan([new NotebookProject("alpha", "Alpha", dir, Github: "https://github.com/org/alpha")]);
            var inTick = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var armed = false;
            var orchestra = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir,
                Phase2 = true,
                SessionId = "gate-session",
                Now = () => "2026-01-01T00:00:00.000Z",
                // The tick waits here, holding the state gate.
                ReadPlan = async _ => { if (armed) { armed = false; inTick.TrySetResult(); await release.Task; } return plan; },
                Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                Models = FixtureModels(),
                RepositoryPollMs = 0,
                InspectFolder = _ => new JsonObject { ["git"] = false, ["dirty"] = new JsonArray(), ["fileCount"] = 0, ["names"] = new JsonArray() },
                FetchPlans = _ => { armed = true; return Task.FromResult(new JsonArray()); },
                ReadRepository = (_, _, _) => Task.FromResult(new RepositoryInfo(DateTimeOffset.UtcNow.ToString("O"), dir, "https://github.com/org/alpha", null, null, null, null))
            });
            var tick = Task.Run(() => orchestra.TickAsync("alpha"));
            await inTick.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var refresh = Task.Run(() => orchestra.RefreshRepositoriesAsync());
            await Task.Delay(300);
            release.SetResult();
            var both = Task.WhenAll(tick, refresh);
            Assert.Same(both, await Task.WhenAny(both, Task.Delay(TimeSpan.FromSeconds(15))));
            await both;
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public async Task Refresh_repositories_deduplicates_inflight_respects_poll_ms_and_handles_errors()
    {
        var dir = Path.Combine(Path.GetTempPath(), "planwharf-repo-refresh-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "README.md"), "# Repo\n");
            var plan = new NotebookPlan([
                new NotebookProject("alpha", "Alpha", dir, Github: "https://github.com/org/alpha"),
                new NotebookProject("beta", "Beta", dir)
            ]);
            var gate = new TaskCompletionSource<RepositoryInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            var fail = false;
            var pollMs = 60_000;

            Orchestrator Build(int poll) => Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir,
                Phase2 = true,
                SessionId = "repo-session",
                Now = () => "2026-01-01T00:00:00.000Z",
                ReadPlan = _ => Task.FromResult(plan),
                Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                Models = FixtureModels(),
                RepositoryPollMs = poll,
                InspectFolder = _ => new JsonObject { ["git"] = false, ["dirty"] = new JsonArray(), ["fileCount"] = 1, ["names"] = new JsonArray("README.md") },
                ReadRepository = (_, _, _) =>
                {
                    Interlocked.Increment(ref calls);
                    if (fail) return Task.FromException<RepositoryInfo>(new IOException("network down"));
                    return gate.Task;
                }
            });

            var orchestra = Build(pollMs);
            var first = orchestra.RefreshRepositoriesAsync();
            var second = orchestra.RefreshRepositoriesAsync();
            // TickAsync triggers RefreshRepositoryMetadata through OrchestratorStateCollaborators and deduplicates on the same in-flight task.
            await orchestra.TickAsync("alpha");
            // The refresh starts on the thread pool: wait for it to reach ReadRepository (a slow CI Mac read 0 here).
            for (var waited = 0; Volatile.Read(ref calls) == 0 && waited < 5000; waited += 10) await Task.Delay(10);
            await Task.Delay(50);
            Assert.Equal(1, Volatile.Read(ref calls));

            gate.SetResult(new RepositoryInfo(
                CheckedAt: DateTimeOffset.UtcNow.ToString("O"),
                Folder: dir,
                Github: "https://github.com/org/alpha",
                Comparison: new JsonObject { ["status"] = "in-sync", ["ahead"] = 0, ["behind"] = 0 }));
            await Task.WhenAll(first, second);

            var row = orchestra.EntryRow("alpha");
            Assert.Equal("in-sync", Text(row["repository"]!["comparison"]!["status"]));
            Assert.Equal(1, row["facts"]!["fileCount"]!.GetValue<int>());
            Assert.Null(orchestra.EntryRow("beta")["repository"]);

            // Subsequent refresh within RepositoryPollMs skips calling ReadRepository again.
            await orchestra.RefreshRepositoriesAsync();
            Assert.Equal(1, calls);

            // With poll interval = 0, failures record fallback repository metadata without throwing.
            var zeroPoll = Build(0);
            fail = true;
            await zeroPoll.RefreshRepositoriesAsync();
            Assert.Equal(2, calls);
            Assert.Equal("Repository refresh failed.", Text(zeroPoll.EntryRow("alpha")["repository"]!["error"]));
            Assert.Equal("unknown", Text(zeroPoll.EntryRow("alpha")["repository"]!["comparison"]!["status"]));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void Prepare_for_new_task_cancels_megatask_archives_checkpoint_and_resets_row()
    {
        using var world = new Harness(["alpha", "beta"]);
        var orchestra = world.Orchestra;
        var mega = world.StartWork("alpha");
        var megaId = Text(mega["id"]);
        var row = orchestra.EntryRow("alpha");
        Assert.Equal(megaId, Text(row["megaTaskId"]));

        var cpPath = Path.Combine(world.Dir, "checkpoints", "alpha.json");
        Directory.CreateDirectory(Path.GetDirectoryName(cpPath)!);
        File.WriteAllText(cpPath, "{\"checkpoint\":true}");
        row["checkpoint"] = new JsonObject { ["path"] = cpPath };
        row["workerTail"] = "last log line";
        row["authorizedSessionId"] = "prior-session";
        row["plan"] = new JsonArray("step 1");
        row["tried"] = new JsonArray("fixture");

        orchestra.PrepareForNewTask("alpha");

        Assert.Equal("CANCELLED", Text(orchestra.Bridge.Target("alpha", megaId)["status"]));
        Assert.Contains(orchestra.Bridge.Data.Timeline.OfType<JsonObject>(),
            e => Text(e["type"]) == "MEGATASK_CANCELLED" && Text(e["projectId"]) == "alpha");

        var historyFiles = Directory.GetFiles(Path.Combine(world.Dir, "checkpoints", "history"), "alpha-*.json");
        Assert.Single(historyFiles);
        Assert.Equal("{\"checkpoint\":true}", File.ReadAllText(historyFiles[0]));

        var workerHistory = Assert.IsType<JsonArray>(orchestra.Store["workerHistory"]);
        var historyEntry = Assert.IsType<JsonObject>(Assert.Single(workerHistory));
        Assert.Equal("alpha", Text(historyEntry["id"]));
        Assert.Equal("checkpointed", Text(historyEntry["status"]));
        Assert.Equal("last log line", Text(historyEntry["workerTail"]));
        Assert.Equal("prior-session", Text(historyEntry["sessionId"]));
        Assert.False(historyEntry["dispatch"]![0]!["alive"]!.GetValue<bool>());

        Assert.Null(orchestra.Options.Attempts!.GetActiveAttempt(new JsonObject { ["projectId"] = "alpha" }));

        Assert.Equal("needs_approval", Text(row["status"]));
        Assert.False(row["approved"]!.GetValue<bool>());
        Assert.True(row["holdApproval"]!.GetValue<bool>());
        Assert.Equal(orchestra.SessionId, Text(row["authorizedSessionId"]));
        Assert.False(row["resumeRequested"]!.GetValue<bool>());
        Assert.Null(row["checkpoint"]);
        Assert.Empty((JsonArray)row["dispatch"]!);
        Assert.Empty((JsonArray)row["plan"]!);
        Assert.Empty((JsonArray)row["tried"]!);
        Assert.Null(row["jobId"]);
        Assert.Null(row["jobFingerprint"]);
        Assert.Null(row["attemptId"]);
        Assert.Null(row["modelId"]);
        Assert.Null(row["workerPid"]);
        Assert.False(row["workerAlive"]!.GetValue<bool>());
        Assert.Null(row["workerLog"]);
        Assert.Null(row["resultPath"]);
        Assert.Equal("", Text(row["workerTail"]));

        var persisted = JsonNode.Parse(File.ReadAllText(Path.Combine(world.Dir, "orchestrator.json")))!;
        Assert.Equal("needs_approval", Text(persisted["projects"]!["alpha"]!["status"]));

        // Complete MegaTasks are never cancelled on PrepareForNewTask.
        var betaMega = orchestra.Bridge.Propose(world.Item("beta"), world.Job("beta"), [Harness.Part()]);
        var betaId = Text(betaMega["id"]);
        betaMega["status"] = "COMPLETE";
        orchestra.EntryRow("beta")["megaTaskId"] = betaId;
        orchestra.PrepareForNewTask("beta");
        Assert.Equal("COMPLETE", Text(orchestra.Bridge.Target("beta", betaId)["status"]));
    }

    [Fact]
    public async Task Supervisor_ledger_invocation_survives_chat_abort_and_records_under_supervisors()
    {
        var dir = Path.Combine(Path.GetTempPath(), "planwharf-sup-ledger-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var lead = new RecordingLeadAdapter
            {
                Entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
                Pending = new TaskCompletionSource<OrchestratorLeadQuestions.LeadSpokenResponse>(TaskCreationOptions.RunContinuationsAsynchronously)
            };
            var models = new JsonArray(new JsonObject
            {
                ["id"] = "sup-model", ["provider"] = "codex", ["cli"] = "gpt-5.4", ["label"] = "Sup",
                ["enabled"] = true, ["available"] = true, ["cost"] = 1, ["limit"] = 100,
                ["roles"] = new JsonObject { ["supervisor"] = true }
            });
            var orchestra = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir,
                Phase2 = true,
                SessionId = "sup-session",
                Now = () => "2026-01-01T00:00:00.000Z",
                ReadPlan = _ => Task.FromResult(new NotebookPlan([new NotebookProject("alpha", "Alpha", dir)])),
                Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                Models = models,
                AskModel = lead
            });

            var reviewTask = orchestra.Options.AskModel!.AskModelAsync(new OrchestratorLeadQuestions.LeadAskInvocation(
                Question: "Review status",
                Model: new OrchestratorLeadQuestions.Model((JsonObject)orchestra.Roster()[0]!),
                ProjectId: "alpha",
                AskKey: null,
                Folder: null,
                Github: null,
                State: new JsonObject { ["facts"] = new JsonObject { ["megaTaskId"] = "MT-9" } },
                AllowActions: false,
                Purpose: "supervisor")).AsTask();
            await lead.Entered.Task;

            // Aborting chat for alpha must not mark an active supervisor invocation as BLOCKED.
            await orchestra.AbortAskAsync("alpha");
            lead.Pending.TrySetResult(new OrchestratorLeadQuestions.LeadSpokenResponse(
                Answer: "Looks healthy.",
                ProcessExit: 0,
                Tokens: new JsonObject { ["input"] = 10, ["output"] = 5 }));
            await reviewTask;

            var aiUsage = orchestra.AiUsage();
            var supRow = Assert.IsType<JsonObject>(Assert.Single((JsonArray)aiUsage["supervisors"]!));
            Assert.Equal(1, supRow["calls"]!.GetValue<int>());
            Assert.Equal(1, supRow["COMPLETE"]!.GetValue<int>());
            Assert.Equal(0, supRow["BLOCKED"]!.GetValue<int>());
            Assert.Equal(1, aiUsage["ranking"]!["calls"]!.GetValue<int>());
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public async Task Snapshot_project_filter_keeps_shared_team_until_team_context_is_explicit()
    {
        var dir = Path.Combine(Path.GetTempPath(), "planwharf-own-team-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var providers = new JsonArray(new JsonObject
            {
                ["id"] = "codex", ["label"] = "ChatGPT", ["adapter"] = "codex", ["quotaPoolId"] = "ChatGPT", ["enabled"] = true,
                ["models"] = new JsonArray(
                    new JsonObject { ["id"] = "lead-a", ["cli"] = "gpt-5.4", ["label"] = "GPT 5.4", ["kind"] = "premium", ["enabled"] = true },
                    new JsonObject { ["id"] = "lead-b", ["cli"] = "gpt-5.3", ["label"] = "GPT 5.3", ["kind"] = "default", ["enabled"] = true })
            });
            var orchestra = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir,
                Phase2 = true,
                SessionId = "own-team-session",
                Now = () => "2026-01-01T00:00:00.000Z",
                ReadPlan = _ => Task.FromResult(new NotebookPlan([new NotebookProject("alpha", "Alpha", dir)])),
                Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                Providers = providers
            });
            await orchestra.SetOrchestratorAsync("lead-a");
            await orchestra.SetOrchestratorAsync("lead-b", "alpha");
            await orchestra.SetLeadAllowedAsync("lead-a", false, "alpha");

            var sharedSnap = await orchestra.SnapshotAsync();
            Assert.Contains("lead-a", sharedSnap.LeadOrder);

            var filtered = await orchestra.SnapshotAsync("alpha");
            Assert.Null(filtered.TeamProjectId);
            Assert.Contains("lead-a", filtered.LeadOrder);
            var alphaSnap = await orchestra.WithTeamAsync("alpha", () => orchestra.SnapshotAsync("alpha"));
            Assert.Equal("alpha", alphaSnap.TeamProjectId);
            Assert.DoesNotContain("lead-a", alphaSnap.LeadOrder);
            Assert.Contains("lead-b", alphaSnap.LeadOrder);
            Assert.DoesNotContain("lead-b", alphaSnap.LeadBackups);
            Assert.DoesNotContain("lead-a", alphaSnap.LeadBackups);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public async Task A_cancelled_repository_refresh_is_not_shared_with_the_next_caller()
    {
        // A slow CI Mac: the first caller had given up, its refresh was still winding down, and the next caller got
        // that cancelled refresh instead of a new one.
        var dir = Path.Combine(Path.GetTempPath(), "planwharf-repo-cancel2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var calls = 0;
            var orchestra = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir,
                Phase2 = true,
                SessionId = "repo-cancel2-session",
                Now = () => "2026-01-01T00:00:00.000Z",
                ReadPlan = _ => Task.FromResult(new NotebookPlan([new NotebookProject("alpha", "Alpha", null, Github: "https://github.com/org/alpha")])),
                Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                Models = FixtureModels(),
                RepositoryPollMs = 0,
                InspectFolder = _ => new JsonObject(),
                ReadRepository = async (_, _, ct) =>
                {
                    if (Interlocked.Increment(ref calls) == 1)
                    {
                        // The first read notices the cancellation only after a while.
                        try { await Task.Delay(Timeout.Infinite, ct); } catch (OperationCanceledException) { await Task.Delay(500); throw; }
                    }
                    return new RepositoryInfo(CheckedAt: "2026-01-01T00:00:00.000Z", Folder: null, Github: "https://github.com/org/alpha");
                }
            });
            using var cts = new CancellationTokenSource();
            var first = orchestra.RefreshRepositoriesAsync(cts.Token);
            await Task.Delay(100);
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
            await orchestra.RefreshRepositoriesAsync();
            Assert.Equal(2, Volatile.Read(ref calls));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public async Task Refresh_repositories_honors_cancellation_and_skips_inspect_without_folder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "planwharf-repo-cancel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var inspectCalls = 0;
            var gate = new TaskCompletionSource<RepositoryInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
            var orchestra = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir,
                Phase2 = true,
                SessionId = "repo-cancel-session",
                Now = () => "2026-01-01T00:00:00.000Z",
                ReadPlan = _ => Task.FromResult(new NotebookPlan([new NotebookProject("alpha", "Alpha", null, Github: "https://github.com/org/alpha")])),
                Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                Models = FixtureModels(),
                RepositoryPollMs = 0,
                InspectFolder = _ => { inspectCalls++; return new JsonObject(); },
                ReadRepository = (_, _, ct) =>
                {
                    ct.Register(() => gate.TrySetCanceled(ct));
                    return gate.Task;
                }
            });

            using var cts = new CancellationTokenSource();
            var refresh = orchestra.RefreshRepositoriesAsync(cts.Token);
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => refresh);
            Assert.Equal(0, inspectCalls);

            // Next call creates a fresh pending task and succeeds without inspecting a null folder.
            gate = new TaskCompletionSource<RepositoryInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
            gate.SetResult(new RepositoryInfo(CheckedAt: "2026-01-01T00:00:00.000Z", Folder: null, Github: "https://github.com/org/alpha"));
            await orchestra.RefreshRepositoriesAsync();
            Assert.Equal(0, inspectCalls);
            Assert.Null(orchestra.EntryRow("alpha")["facts"]);
            Assert.Equal("https://github.com/org/alpha", Text(orchestra.EntryRow("alpha")["repository"]!["github"]));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void Prepare_for_new_task_handles_idle_project_without_checkpoint_or_dispatch()
    {
        using var world = new Harness(["alpha"]);
        var orchestra = world.Orchestra;
        var row = orchestra.EntryRow("alpha");
        row["status"] = "idle";
        row["approved"] = true;

        orchestra.PrepareForNewTask("alpha");

        Assert.Equal("needs_approval", Text(row["status"]));
        Assert.False(row["approved"]!.GetValue<bool>());
        Assert.Empty(orchestra.Store["workerHistory"] as JsonArray ?? []);
        Assert.ThrowsAny<ArgumentException>(() => orchestra.PrepareForNewTask(" "));
    }
}
