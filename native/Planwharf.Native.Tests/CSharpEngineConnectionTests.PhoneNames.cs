using System.Net;
using System.Text.Json.Nodes;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public sealed partial class CSharpEngineConnectionTests
{
    // A business Codex account: Team adds " Business" to its models' names, which the stored state never has.
    async Task<(CSharpEngineConnection Engine, List<string> Sent)> PhoneNamesEngine(string language)
    {
        var app = CreateAppRoot(JsonNode.Parse("""
            {"schema":3,"providers":[{"id":"codex","adapter":"codex","enabled":true,"models":[
              {"id":"gpt-6.1-sol","cli":"gpt-6.1-sol","label":"GPT-6.1 Sol","enabled":true},
              {"id":"luna","cli":"gpt-6.1-luna","label":"GPT-6.1 Luna","enabled":true}]}]}
            """)!.AsObject());
        var data = Directory.CreateDirectory(Path.Combine(_root, "phone-names-" + language)).FullName;
        File.WriteAllText(Path.Combine(data, "plan.json"), new JsonObject
        {
            ["schema"] = 2,
            ["projects"] = new JsonArray(CreateProjectJson("alpha", "Alpha", new JsonArray()))
        }.ToJsonString());
        var sent = new List<string>();
        var engine = new CSharpEngineConnection(data)
        {
            AppRootOverride = app, RefreshModelsOverride = false, MonitorIntervalMs = 0,
            SpawnWorkerOverride = _ => new JsonObject(),
            FetchPlansOverride = _ => Task.FromResult(new JsonArray()),
            PhoneFetchOverride = async (req, ct) =>
            {
                sent.Add(JsonNode.Parse(await req.Content!.ReadAsStringAsync(ct))!["text"]!.GetValue<string>());
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"ok\":true,\"result\":{}}") };
            }
        };
        await engine.StartAsync("test", TimeSpan.FromSeconds(5));
        await engine.WaitStartupAsync(waitModels: true, waitLegacy: true);
        var provider = engine.Orchestrator.ProviderDefinitions.OfType<JsonObject>().Single(p => p["id"]!.GetValue<string>() == "codex");
        provider["account"] = new JsonObject { ["key"] = "synthetic-account", ["type"] = "business" };
        engine.Orchestrator.Store["orchestratorId"] = "gpt-6.1-sol";
        Phone.SavePhoneSettings(engine.AttemptsFolder, new JsonObject
        {
            ["telegram"] = new JsonObject { ["enabled"] = true, ["pairedChatId"] = "owner" },
            ["language"] = language
        }, newToken: "synthetic-token");
        return (engine, sent);
    }

    static void SetPhoneNamesWork(CSharpEngineConnection engine, string status)
    {
        JsonObject Sub(string id, string title, string state, string? model) => new()
        {
            ["id"] = id, ["title"] = title, ["status"] = state, ["assignedModelId"] = model
        };
        engine.Orchestrator.Store["projects"] = new JsonObject
        {
            ["alpha"] = new JsonObject
            {
                ["status"] = status,
                ["subTasks"] = new JsonArray(
                    Sub("s1", "Implement the names", "COMPLETE", "gpt-6.1-sol"),
                    Sub("s2", "Verify the work independently against the job", "COMPLETE", "luna"),
                    Sub("s3", "Add the notes", "BLOCKED", "retired-model"),
                    Sub("s4", "Tidy up", "FAILED", null))
            }
        };
    }

    [Theory]
    [InlineData("en", "Mission")]
    [InlineData("it", "Missione")]
    public async Task Telegram_alert_names_lead_builders_and_verifiers_as_Team_does(string language, string missionWord)
    {
        var (engine, sent) = await PhoneNamesEngine(language);
        await using (engine)
        {
            var team = engine.Orchestrator.Roster().OfType<JsonObject>()
                .ToDictionary(m => m["id"]!.GetValue<string>(), m => m["label"]!.GetValue<string>());
            Assert.Equal("GPT-6.1 Sol Business", team["gpt-6.1-sol"]);
            Assert.Equal("GPT-6.1 Luna Business", team["luna"]);

            SetPhoneNamesWork(engine, "watching");
            await engine.PhoneNotifier!.CheckTransitionsAsync();
            Assert.Empty(sent);
            SetPhoneNamesWork(engine, "complete");
            await engine.PhoneNotifier!.CheckTransitionsAsync();

            var text = Assert.Single(sent);
            Assert.Contains(missionWord, text);
            var lines = text.Split('\n');
            Assert.Contains("👑 <b>Lead</b> GPT-6.1 Sol Business", lines);
            Assert.Contains("🔨 <b>Build</b> GPT-6.1 Sol Business ✅", lines);
            Assert.Contains("🔍 <b>Verify</b> GPT-6.1 Luna Business ✅", lines);
            // A model Team does not know keeps its id; a step with none stays empty.
            Assert.Contains("🔨 <b>Build</b> retired-model ⚠️", lines);
            Assert.Contains("🔨 <b>Build</b>  ❌", lines);
            // Same names on the next message: no false "before → now".
            Assert.DoesNotContain("→", text);
        }
    }

    [Fact]
    public async Task Phone_snapshot_uses_a_project_teams_lead_and_keeps_takeover_arrows()
    {
        var (engine, _) = await PhoneNamesEngine("en");
        await using (engine)
        {
            SetPhoneNamesWork(engine, "watching");
            engine.Orchestrator.EnsureTeam("alpha")["orchestratorId"] = "luna";

            var json = (await engine.PhoneSnapshotAsync())!;
            var crew = Phone.CrewOfProject(json["projects"]![0], json["models"],
                new JsonObject { ["__lead"] = "GPT-6.1 Sol Business", ["s1"] = "GPT-6.1 Luna Business" })!;

            Assert.Equal("GPT-6.1 Luna Business", crew["lead"]!.GetValue<string>());
            Assert.Equal("GPT-6.1 Sol Business", crew["leadFrom"]!.GetValue<string>());
            Assert.Equal("GPT-6.1 Sol Business", crew["build"]![0]!["name"]!.GetValue<string>());
            Assert.Equal("GPT-6.1 Luna Business", crew["build"]![0]!["from"]!.GetValue<string>());
        }
    }

    [Fact]
    public void Phone_snapshot_carries_the_autonomy_stop_reason_for_the_final_check()
    {
        var snap = new OrchestratorStateSnapshot { Projects = [new ProjectSnapshot { Id = "p1" }, new ProjectSnapshot { Id = "p2" }] };
        var store = new JsonObject { ["autonomy"] = new JsonObject { ["p1"] = new JsonObject { ["enabled"] = true, ["stopReason"] = "CHECKS_UNMET", ["nudgeTimes"] = new JsonArray() } } };

        var json = CSharpEngineConnection.PhoneSnapshot(snap, store)!;

        Assert.Equal("""{"enabled":true,"stopReason":"CHECKS_UNMET"}""", json["projects"]![0]!["autonomy"]!.ToJsonString());
        Assert.Null(json["projects"]![1]!["autonomy"]);
    }

    [Fact]
    public void Phone_snapshot_without_a_roster_keeps_the_stored_names()
    {
        var snap = new OrchestratorStateSnapshot
        {
            Models = [new ModelInfo("gpt", "GPT Builder")],
            Projects = [new ProjectSnapshot { Id = "p1", LeadLabel = "Stored lead" }]
        };

        var json = CSharpEngineConnection.PhoneSnapshot(snap, null, new JsonArray(), _ => "Unused")!;

        Assert.Equal("Stored lead", json["projects"]![0]!["leadLabel"]!.GetValue<string>());
        Assert.Equal("GPT Builder", json["models"]![0]!["label"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("en")]
    [InlineData("it")]
    public async Task Telegram_lead_takeover_alert_shows_the_project_teams_lead_with_an_arrow(string language)
    {
        var (engine, sent) = await PhoneNamesEngine(language);
        await using (engine)
        {
            SetPhoneNamesWork(engine, "watching");
            await engine.PhoneNotifier!.CheckTransitionsAsync();
            SetPhoneNamesWork(engine, "complete");
            await engine.PhoneNotifier!.CheckTransitionsAsync();
            sent.Clear();

            engine.Orchestrator.EnsureTeam("alpha")["orchestratorId"] = "luna";
            await engine.PhoneNotifier!.CheckTransitionsAsync();

            var lines = Assert.Single(sent).Split('\n');
            Assert.Contains("👑 <b>Lead</b> GPT-6.1 Sol Business → GPT-6.1 Luna Business", lines);
            Assert.Contains("🔨 <b>Build</b> GPT-6.1 Sol Business ✅", lines);
            Assert.Contains("🔍 <b>Verify</b> GPT-6.1 Luna Business ✅", lines);
        }
    }

    [Fact]
    public void Phone_snapshot_keeps_the_name_of_a_model_the_roster_no_longer_lists()
    {
        var snap = new OrchestratorStateSnapshot
        {
            Models = [new ModelInfo("old", "Old Builder"), new ModelInfo("gpt", "GPT")]
        };
        var roster = new JsonArray(new JsonObject { ["id"] = "gpt", ["label"] = "GPT Business" });

        var json = CSharpEngineConnection.PhoneSnapshot(snap, null, roster)!;
        var project = JsonNode.Parse("""
            {"subTasks":[{"id":"s1","assignedModelId":"old"},{"id":"s2","assignedModelId":"gpt"},{"id":"s3","assignedModelId":""}]}
            """);
        var build = Phone.CrewOfProject(project, json["models"])!["build"]!.AsArray();

        Assert.Equal(["Old Builder", "GPT Business", ""], build.Select(row => row!["name"]!.GetValue<string>()));
    }
}
