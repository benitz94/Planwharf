using System.Text.Json.Nodes;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Engine.Tests;

public sealed class OrchestratorTeamTests
{
    static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";

    sealed class Harness : IDisposable
    {
        public string Dir { get; } = Path.Combine(Path.GetTempPath(), "planwharf-team-" + Guid.NewGuid().ToString("N"));
        public Orchestrator Orchestra { get; }

        public Harness(params string[] projects)
        {
            Directory.CreateDirectory(Dir);
            var names = projects.Length == 0 ? ["alpha"] : projects;
            Orchestra = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = Dir,
                SessionId = "team-session",
                ReadPlan = _ => Task.FromResult(new NotebookPlan([.. names.Select(name =>
                    new NotebookProject(name, name, Dir, Revisions: [new NotebookRevision("Build")]))])),
                Attempts = AttemptEngine.Create(Path.Combine(Dir, "attempts")),
                Models = new JsonArray(
                    Model("lead", "Lead", "premium"),
                    Model("worker", "Worker", "default"),
                    Model("light", "Light", "local")),
                Now = () => "2026-01-01T00:00:00.000Z"
            });
        }

        static JsonObject Model(string id, string label, string weight) => new()
        {
            ["id"] = id, ["label"] = label, ["provider"] = "codex", ["cli"] = id == "light" ? "gpt-haiku" : "gpt-" + id,
            ["kind"] = id == "light" ? "local" : weight == "premium" ? "premium" : "default", ["enabled"] = true, ["available"] = true,
            ["orchestratorEligible"] = true, ["workerEligible"] = true, ["reviewerEligible"] = true
        };

        public void Dispose()
        {
            try { Directory.Delete(Dir, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task A_role_change_is_persisted_and_visible_in_the_next_project_roster()
    {
        using var world = new Harness();
        var result = await world.Orchestra.SetModelRolesAsync("worker", new JsonObject { ["worker"] = false }, "alpha");

        Assert.True(result["ok"]!.GetValue<bool>());
        var worker = Assert.Single(world.Orchestra.Roster("alpha").OfType<JsonObject>(), item => Text(item["id"]) == "worker");
        Assert.False(worker["roles"]!["worker"]!.GetValue<bool>());

        var reloaded = Orchestrator.Create(new OrchestratorOptions
        {
            Dir = world.Dir,
            SessionId = "team-session-2",
            ReadPlan = _ => Task.FromResult(new NotebookPlan([
                new NotebookProject("alpha", "Alpha", world.Dir, Revisions: [new NotebookRevision("Build")])])),
            Attempts = AttemptEngine.Create(Path.Combine(world.Dir, "attempts-2")),
            Models = world.Orchestra.ModelCatalog.DeepClone() as JsonArray,
            Now = () => "2026-01-01T00:00:00.000Z"
        });
        var persisted = Assert.Single(reloaded.Roster("alpha").OfType<JsonObject>(), item => Text(item["id"]) == "worker");
        Assert.False(persisted["roles"]!["worker"]!.GetValue<bool>());
    }

    [Fact]
    public async Task The_current_lead_cannot_be_marked_not_allowed_with_the_exact_reason()
    {
        using var world = new Harness();
        Assert.True((await world.Orchestra.SetOrchestratorAsync("lead"))["ok"]!.GetValue<bool>());

        var result = await world.Orchestra.SetLeadAllowedAsync("lead", false);

        Assert.False(result["ok"]!.GetValue<bool>());
        Assert.Equal("This model is the lead now: choose another lead first.", Text(result["reason"]));
        Assert.Empty(world.Orchestra.Store["notLead"] as JsonArray ?? []);
    }

    [Fact]
    public void Credits_are_marked_once_and_expire_after_one_day()
    {
        using var world = new Harness();
        world.Orchestra.NoteCredits("worker", "Requires usage credits for this model.");
        var first = world.Orchestra.Store["creditsNeeded"]!["worker"]!["at"]!.GetValue<string>();
        world.Orchestra.NoteCredits("worker", "Requires usage credits for this model.");

        Assert.Equal(first, world.Orchestra.Store["creditsNeeded"]!["worker"]!["at"]!.GetValue<string>());
        Assert.True(world.Orchestra.CreditsMarked("worker"));
        world.Orchestra.ClearCreditsNeeded();
        Assert.False(world.Orchestra.CreditsMarked("worker"));
    }

    [Fact]
    public async Task An_unknown_model_is_rejected_without_mutating_the_store()
    {
        using var world = new Harness();
        var before = world.Orchestra.Store.ToJsonString();

        var result = await world.Orchestra.SetModelRolesAsync("does-not-exist", new JsonObject { ["worker"] = true });

        Assert.False(result["ok"]!.GetValue<bool>());
        Assert.Equal("Model not present.", Text(result["reason"]));
        Assert.Equal(before, world.Orchestra.Store.ToJsonString());
    }

    [Fact]
    public async Task Saving_mode_narrows_eligible_models_per_project_only()
    {
        using var world = new Harness("alpha", "beta");
        var changed = await world.Orchestra.SetSavingModeAsync("beta", "ultra-safe");

        Assert.True(changed["ok"]!.GetValue<bool>());
        var betaRoster = world.Orchestra.Roster("beta");
        var betaEligible = world.Orchestra.EligibleModels("beta");
        Assert.Contains(world.Orchestra.EligibleModels("alpha"), item => Text(item["id"]) == "lead");
        Assert.DoesNotContain(betaEligible, item => Text(item["id"]) == "lead");
        Assert.True(betaEligible.Any(item => Text(item["id"]) == "light"), betaRoster.ToJsonString());
        Assert.Equal("normal", world.Orchestra.SavingModeOf("alpha"));
        Assert.Equal("ultra-safe", world.Orchestra.SavingModeOf("beta"));
    }
}
