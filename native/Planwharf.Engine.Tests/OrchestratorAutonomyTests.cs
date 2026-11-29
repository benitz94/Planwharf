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
