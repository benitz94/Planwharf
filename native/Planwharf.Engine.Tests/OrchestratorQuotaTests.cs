using System.Text.Json.Nodes;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Engine.Tests;

// Port of the quota and crew-change cases from engine/quota-*.test.cjs and
// engine/crew-*.test.cjs. The world below contains no provider, process or network access.
public sealed class OrchestratorQuotaTests
{
    static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";

    sealed class World : IDisposable
    {
        public string Dir { get; } = Path.Combine(Path.GetTempPath(), "planwharf-quota-" + Guid.NewGuid().ToString("N"));
        public Orchestrator Orchestra { get; }
        public HashSet<int> Live { get; } = [];
        public JsonArray Plans { get; set; } = new();
        public Action? WhenStopped { get; set; }
        int _nextPid = 100;

        public World()
        {
            Directory.CreateDirectory(Dir);
            Orchestra = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = Dir,
                SessionId = "quota-session",
                Now = () => "2026-11-28T12:00:00.000Z",
                Attempts = AttemptEngine.Create(Path.Combine(Dir, "attempts")),
                ReadPlan = _ => Task.FromResult(new NotebookPlan([new NotebookProject("alpha", "Alpha", Dir)])),
                FetchPlans = _ => Task.FromResult((JsonArray)Plans.DeepClone()),
                PlansTtlMs = 0,
                IsProcessAlive = pid => Live.Contains(pid),
                KillWorker = pid => { var stopped = Live.Remove(pid); WhenStopped?.Invoke(); return stopped; },
                SpawnWorker = _ => { var pid = _nextPid++; Live.Add(pid); return new JsonObject { ["pid"] = pid }; },
                Models = new JsonArray(
                    new JsonObject { ["id"] = "low", ["label"] = "Low", ["provider"] = "codex", ["cli"] = "gpt-6-luna", ["plan"] = "low-plan", ["enabled"] = true, ["available"] = true },
                    new JsonObject { ["id"] = "high", ["label"] = "High", ["provider"] = "claude", ["cli"] = "claude-sonnet", ["plan"] = "high-plan", ["enabled"] = true, ["available"] = true })
            });
        }

        public void Dispose()
        {
            try { Directory.Delete(Dir, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        public JsonObject StartWork(string projectId = "alpha")
        {
            var item = new JsonObject { ["project"] = new JsonObject { ["id"] = projectId, ["name"] = projectId, ["folder"] = Dir }, ["revisions"] = new JsonArray(new JsonObject { ["id"] = "1", ["direction"] = "Build" }) };
            var job = new JsonObject { ["id"] = "job-" + projectId, ["title"] = "Task", ["detail"] = "Task detail", ["revision_id"] = "1", ["executionVersion"] = 2 };
            var mega = Orchestra.Bridge.Propose(item, job, [new JsonObject { ["slice"] = "Build", ["modelId"] = "low" }]);
            Orchestra.Bridge.Approve(projectId, Text(mega["id"]));
            Orchestra.Bridge.Advance(item, job, [new JsonObject { ["slice"] = "Build", ["modelId"] = "low" }]);
            return mega;
        }
    }

    [Fact]
    public void Auto_switch_defaults_and_its_limit_text_match_the_javascript_contract()
    {
        using var world = new World();

        var settings = world.Orchestra.AutoSwitch();

        Assert.True(settings["enabled"]!.GetValue<bool>());
        Assert.Equal(35, settings["fiveHourPercent"]!.GetValue<double>());
        Assert.Equal(35, settings["weeklyPercent"]!.GetValue<double>());
        Assert.Equal("35%", world.Orchestra.LimitText(Assert.IsType<JsonObject>(world.Orchestra.Roster()[0])));
    }

    [Fact]
    public void Auto_switch_and_model_limits_validate_and_persist_the_javascript_values()
    {
        using var world = new World();

        var invalid = world.Orchestra.SetAutoSwitch(new JsonObject { ["thresholdPercent"] = 91 });
        var changed = world.Orchestra.SetAutoSwitch(new JsonObject { ["thresholdPercent"] = 42, ["enabled"] = false });
        var modelLimit = world.Orchestra.SetQuotaLimit("low", new JsonObject { ["fiveHourPercent"] = 11, ["weeklyPercent"] = 22 });
        var model = Assert.IsType<JsonObject>(world.Orchestra.Roster().OfType<JsonObject>().Single(item => Text(item["id"]) == "low"));

        Assert.False(invalid["ok"]!.GetValue<bool>());
        Assert.Equal("The threshold must be between 0 and 90.", Text(invalid["reason"]));
        Assert.False(changed["autoSwitch"]!["enabled"]!.GetValue<bool>());
        Assert.True(modelLimit["ok"]!.GetValue<bool>());
        Assert.Equal("11% on 5 hours, 22% on the week", world.Orchestra.LimitText(model));
    }

    [Fact]
    public async Task Under_limit_model_switches_with_the_javascript_note_and_keeps_other_projects_untouched()
    {
        using var world = new World();
        world.Plans = Plans(20, 80);
        var mega = world.StartWork();
        var alphaSub = Assert.Single(world.Orchestra.Bridge.Data.SubTasks.OfType<JsonObject>());
        var beta = new JsonObject { ["id"] = "beta-mega", ["projectId"] = "beta", ["status"] = "RUNNING" };
        world.Orchestra.Bridge.Data.MegaTasks.Add(beta);

        await world.Orchestra.QuotaWatchTickAsync();

        Assert.Equal("high", Text(alphaSub["assignedModelId"]));
        Assert.Equal("RUNNING", Text(alphaSub["status"]));
        var note = Assert.Single((world.Orchestra.EntryRow("alpha")["log"] as JsonArray)!.OfType<JsonObject>());
        Assert.Equal("Switched Low to High: Quota of Low is at 20% (switch at 35%).", Text(note["text"]));
        Assert.Equal("RUNNING", Text(beta["status"]));
    }

    // Owner's log, 31 December 2026: the regular check read the step while its worker was being stopped for the switch.
    // It took the stop for a worker that ended by itself, and the work was planned again while the new model worked.
    [Fact]
    public async Task The_regular_check_waits_while_a_step_changes_model()
    {
        using var world = new World();
        world.Plans = Plans(20, 80);
        var mega = world.StartWork();
        var bridge = world.Orchestra.Bridge;
        var sub = Assert.Single(bridge.Data.SubTasks.OfType<JsonObject>());
        var item = new JsonObject { ["project"] = new JsonObject { ["id"] = "alpha", ["name"] = "alpha", ["folder"] = world.Dir }, ["revisions"] = new JsonArray() };
        var job = new JsonObject { ["id"] = "job-alpha", ["title"] = "Task", ["detail"] = "Task detail", ["revision_id"] = "1", ["executionVersion"] = 2 };
        Task? check = null;
        var finishedDuringSwitch = false;
        world.WhenStopped = () =>
        {
            world.WhenStopped = null;
            // The regular check runs on its own, not as a part of the switch.
            using (ExecutionContext.SuppressFlow()) check = Task.Run(() => bridge.Advance(item, job, []));
            finishedDuringSwitch = check.Wait(TimeSpan.FromSeconds(1));
        };

        await world.Orchestra.QuotaWatchTickAsync();
        await check!;

        Assert.DoesNotContain(bridge.Data.Timeline.OfType<JsonObject>(), entry => Text(entry["type"]) is "MODEL_NO_VERDICT_RETRY" or "CHECKPOINT_SAVED");
        Assert.Equal("high", Text(sub["assignedModelId"]));
        Assert.Equal("RUNNING", Text(sub["status"]));
        Assert.Equal("RUNNING", Text(mega["status"]));
        Assert.Equal(2, (sub["attemptIds"] as JsonArray)!.Count);
        Assert.Single(world.Live);
        Assert.False(finishedDuringSwitch);
    }

    // Owner's log, 31 December 2026: "Automatic model switch failed: Collection was modified". The quota check read the
    // steps while something else was adding to them.
    [Fact]
    public async Task The_quota_check_reads_the_work_while_nothing_else_changes_it()
    {
        using var world = new World();
        world.Plans = Plans(80, 80);
        world.StartWork();
        var data = world.Orchestra.Bridge.Data;
        var stop = false;
        var busy = Task.Run(() =>
        {
            while (!Volatile.Read(ref stop))
                world.Orchestra.ReadTogether(null, () =>
                {
                    for (var i = 0; i < 200; i++) { data.SubTasks.Add(new JsonObject { ["id"] = "x" + i }); data.MegaTasks.Add(new JsonObject { ["id"] = "x" + i }); }
                    while (data.SubTasks.Count > 1) data.SubTasks.RemoveAt(data.SubTasks.Count - 1);
                    while (data.MegaTasks.Count > 1) data.MegaTasks.RemoveAt(data.MegaTasks.Count - 1);
                    return 0;
                });
        });
        try { for (var i = 0; i < 150; i++) await world.Orchestra.QuotaWatchTickAsync(); }
        finally { Volatile.Write(ref stop, true); await busy; }

        Assert.Equal("RUNNING", Text(Assert.Single(data.SubTasks.OfType<JsonObject>())["status"]));
    }

    [Fact]
    public async Task Auto_switch_off_leaves_a_running_step_on_its_model()
    {
        using var world = new World();
        world.Plans = Plans(20, 80);
        world.StartWork();
        var sub = Assert.Single(world.Orchestra.Bridge.Data.SubTasks.OfType<JsonObject>());
        world.Orchestra.SetAutoSwitch(new JsonObject { ["enabled"] = false });

        await world.Orchestra.QuotaWatchTickAsync();

        Assert.Equal("low", Text(sub["assignedModelId"]));
        Assert.Equal("RUNNING", Text(sub["status"]));
    }

    [Fact]
    public async Task Crew_change_on_a_running_step_stops_the_old_worker_and_queues_its_restart()
    {
        using var world = new World();
        world.Plans = Plans(80, 80);
        world.StartWork();
        var sub = Assert.Single(world.Orchestra.Bridge.Data.SubTasks.OfType<JsonObject>());
        var firstPid = Assert.IsType<JsonObject>(world.Orchestra.EntryRow("alpha")["dispatch"]![0]!)["pid"]!.GetValue<int>();
        Assert.NotEmpty(world.Live);

        var changed = await world.Orchestra.ChangeCrewAsync("alpha", new JsonObject { [Text(sub["id"])] = "high" });

        Assert.True(changed["ok"]!.GetValue<bool>());
        Assert.Equal("Crew changed; the remaining steps start with the new models.", Text(changed["text"]));
        Assert.Equal("high", Text(sub["assignedModelId"]));
        Assert.Equal("RUNNING", Text(sub["status"]));
        var dispatch = world.Orchestra.EntryRow("alpha")["dispatch"] as JsonArray;
        Assert.NotNull(dispatch);
        Assert.NotEqual(firstPid, Assert.IsType<JsonObject>(dispatch![^1]) ["pid"]!.GetValue<int>());
        Assert.NotEmpty(world.Live);
        Assert.Equal("low", Text((sub["takeover"] as JsonObject)!["fromModelId"]));
    }

    [Fact]
    public async Task A_low_quota_step_without_an_eligible_replacement_stops_with_the_quota_note()
    {
        using var world = new World();
        world.Plans = Plans(20, 80);
        world.StartWork();
        ((JsonObject)world.Orchestra.ModelCatalog.OfType<JsonObject>().Single(item => Text(item["id"]) == "high"))["enabled"] = false;

        await world.Orchestra.QuotaWatchTickAsync();

        var mega = Assert.Single(world.Orchestra.Bridge.Data.MegaTasks.OfType<JsonObject>());
        Assert.Equal("PAUSED", Text(mega["status"]));
        var note = Assert.Single((world.Orchestra.EntryRow("alpha")["log"] as JsonArray)!.OfType<JsonObject>());
        Assert.Equal("Stopped: Low is under its quota limit on Build and no other model can take the step. Resume when quota is back, or give the role to a model above its limit in Team.", Text(note["text"]));
    }

    [Fact]
    public async Task A_verifier_replacement_is_ranked_ahead_of_the_model_that_built_the_slice()
    {
        using var world = new World();
        world.Plans = Plans(80, 80);
        await world.Orchestra.RefreshPlansAsync(true);
        var mega = world.StartWork();
        var build = Assert.Single(world.Orchestra.Bridge.Data.SubTasks.OfType<JsonObject>());
        var verify = new JsonObject
        {
            ["id"] = "verify-1", ["megaTaskId"] = mega["id"]!.DeepClone(),
            ["title"] = "Verify the work independently", ["type"] = "IMPLEMENTATION",
            ["assignedModelId"] = "low", ["status"] = "PENDING"
        };
        world.Orchestra.Bridge.Data.SubTasks.Add(verify);

        var replacement = world.Orchestra.Bridge.Options.Replacement!(verify, [Text(build["assignedModelId"])]);

        Assert.NotNull(replacement);
        Assert.NotEqual(Text(build["assignedModelId"]), Text(replacement!["id"]));
        Assert.Equal("high", Text(replacement["id"]));
    }

    static JsonArray Plans(double low, double high) => new(
        new JsonObject { ["id"] = "low-plan", ["readable"] = true, ["leftPct"] = low },
        new JsonObject { ["id"] = "high-plan", ["readable"] = true, ["leftPct"] = high });
}
