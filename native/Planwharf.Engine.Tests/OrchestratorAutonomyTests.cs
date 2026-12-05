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
}

public sealed class OrchestratorReviewLoopAnswerTests
{
    static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";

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
