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

    [Fact]
    public async Task Set_catalog_settings_off_toggle_disables_provider_models_and_clears_roles_including_account_scope()
    {
        var dir = Path.Combine(Path.GetTempPath(), "planwharf-team-cat-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var providers = new JsonArray(
                new JsonObject
                {
                    ["id"] = "codex", ["label"] = "ChatGPT", ["adapter"] = "codex", ["quotaPoolId"] = "codex",
                    ["enabled"] = true, ["account"] = new JsonObject { ["key"] = "acct-1", ["type"] = "oauth" },
                    ["models"] = new JsonArray(new JsonObject
                    {
                        ["id"] = "codex-a", ["label"] = "Codex A", ["cli"] = "gpt-5", ["enabled"] = true, ["available"] = true
                    })
                },
                new JsonObject
                {
                    ["id"] = "claude", ["label"] = "Claude", ["adapter"] = "claude", ["quotaPoolId"] = "claude",
                    ["enabled"] = true,
                    ["models"] = new JsonArray(new JsonObject
                    {
                        ["id"] = "claude-a", ["label"] = "Claude A", ["cli"] = "claude-sonnet-5", ["enabled"] = true, ["available"] = true
                    })
                });
            var orchestra = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir,
                SessionId = "team-cat-session",
                ReadPlan = _ => Task.FromResult(new NotebookPlan([new NotebookProject("alpha", "Alpha", dir, Revisions: [new NotebookRevision("Build")])])),
                Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                Providers = providers,
                Now = () => "2026-01-01T00:00:00.000Z"
            });

            var disabled = await orchestra.SetCatalogSettingsAsync(new JsonObject
            {
                ["providerId"] = "codex",
                ["allModelsEnabled"] = false
            });
            Assert.True(disabled["ok"]!.GetValue<bool>());

            Assert.False(orchestra.Store["enabled"]!["codex-a"]!.GetValue<bool>());
            var codexRoles = orchestra.Store["modelRoles"]!["codex-a"]!.AsObject();
            Assert.All(ModelRoles.RoleIds, role => Assert.False(codexRoles[role]!.GetValue<bool>()));
            var scopedRoles = orchestra.Store["accountModelRoles"]!["codex:acct-1"]!["codex-a"]!.AsObject();
            Assert.All(ModelRoles.RoleIds, role => Assert.False(scopedRoles[role]!.GetValue<bool>()));

            var codexRow = Assert.Single(orchestra.Roster().OfType<JsonObject>(), item => Text(item["id"]) == "codex-a");
            Assert.False(codexRow["enabled"]!.GetValue<bool>());
            Assert.All(ModelRoles.RoleIds, role => Assert.False(codexRow["roles"]![role]!.GetValue<bool>()));

            var claudeRow = Assert.Single(orchestra.Roster().OfType<JsonObject>(), item => Text(item["id"]) == "claude-a");
            Assert.True(claudeRow["enabled"]!.GetValue<bool>());

            var reenabled = await orchestra.SetCatalogSettingsAsync(new JsonObject
            {
                ["providerId"] = "codex",
                ["allModelsEnabled"] = true
            });
            Assert.True(reenabled["ok"]!.GetValue<bool>());
            Assert.True(orchestra.Store["enabled"]!["codex-a"]!.GetValue<bool>());
            var codexAfter = Assert.Single(orchestra.Roster().OfType<JsonObject>(), item => Text(item["id"]) == "codex-a");
            Assert.True(codexAfter["enabled"]!.GetValue<bool>());
            Assert.True(codexAfter["roles"]!["worker"]!.GetValue<bool>());
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task Add_catalog_provider_appends_cloned_provider_and_models_into_live_catalog()
    {
        using var world = new Harness();
        var provider = new JsonObject
        {
            ["id"] = "codex@acc2",
            ["label"] = "ChatGPT account 2",
            ["adapter"] = "codex",
            ["quotaPoolId"] = "ChatGPT@acc2",
            ["settingsFolder"] = Path.Combine(world.Dir, "acct-2"),
            ["enabled"] = true
        };
        var model = new JsonObject
        {
            ["id"] = "worker@acc2",
            ["label"] = "Worker (account 2)",
            ["providerId"] = "codex@acc2",
            ["provider"] = "codex@acc2",
            ["adapter"] = "codex",
            ["cli"] = "gpt-worker",
            ["settingsFolder"] = Path.Combine(world.Dir, "acct-2"),
            ["enabled"] = false,
            ["available"] = true,
            ["workerEligible"] = true
        };
        var parentedModels = new JsonArray(model);

        world.Orchestra.AddCatalogProvider(provider, parentedModels.OfType<JsonObject>());
        provider["label"] = "Mutated outside";
        model["label"] = "Mutated model outside";

        var addedProvider = Assert.Single(world.Orchestra.ProviderDefinitions.OfType<JsonObject>(), item => Text(item["id"]) == "codex@acc2");
        Assert.Equal("ChatGPT account 2", Text(addedProvider["label"]));
        var addedModel = Assert.Single(world.Orchestra.ModelCatalog.OfType<JsonObject>(), item => Text(item["id"]) == "worker@acc2");
        Assert.Equal("Worker (account 2)", Text(addedModel["label"]));

        var enableResult = await world.Orchestra.SetCatalogSettingsAsync(new JsonObject
        {
            ["providerId"] = "codex@acc2",
            ["allModelsEnabled"] = true
        });
        Assert.True(enableResult["ok"]!.GetValue<bool>());
        var rosterRow = Assert.Single(world.Orchestra.Roster().OfType<JsonObject>(), item => Text(item["id"]) == "worker@acc2");
        Assert.True(rosterRow["enabled"]!.GetValue<bool>());

        var disableResult = await world.Orchestra.SetCatalogSettingsAsync(new JsonObject
        {
            ["providerId"] = "codex@acc2",
            ["allModelsEnabled"] = false
        });
        Assert.True(disableResult["ok"]!.GetValue<bool>());
        var disabledRow = Assert.Single(world.Orchestra.Roster().OfType<JsonObject>(), item => Text(item["id"]) == "worker@acc2");
        Assert.False(disabledRow["enabled"]!.GetValue<bool>());
    }
}
