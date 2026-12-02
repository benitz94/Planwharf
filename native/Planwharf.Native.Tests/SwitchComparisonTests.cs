using System.Text.Json.Nodes;
using Planwharf.Native;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

[Collection("Real server")]
public sealed class SwitchComparisonTests
{
    [Theory]
    [InlineData("node", "csharp")]
    [InlineData("csharp", "node")]
    public async Task Shared_data_survives_both_directions_and_only_explicit_resume_starts_work(string first, string second)
    {
        var root = Directory.CreateTempSubdirectory("pw-switch-").FullName;
        var oldPrefs = Prefs.File;
        IEngineConnection? active = null;
        try
        {
            var app = ComparisonFixture.CreateApp(root);
            var data = Path.Combine(root, "data");
            var repo = Path.Combine(root, "repo");
            await ComparisonFixture.SeedStoppedWork(data, repo, app);
            Prefs.File = Path.Combine(root, "native-window.json");
            File.WriteAllText(Prefs.File, """{"engine":"node","theme":"light","futurePreference":{"keep":true}}""");
            Prefs.Load();
            Assert.True(Prefs.Save(engine: first));
            var attempts = Path.Combine(data, ".attempts-plan");
            Directory.CreateDirectory(Path.Combine(attempts, "results"));
            Directory.CreateDirectory(Path.Combine(attempts, "logs"));
            var evidence = Path.Combine(attempts, "logs", "historical.log");
            File.WriteAllText(evidence, "Historical raw evidence: già scritto\r\nSTATUS: BLOCKED\r\n");
            var result = Path.Combine(attempts, "results", "historical.json");
            File.WriteAllText(result, """{"status":"BLOCKED","summary":"Preserved evidence"}""");
            var bytes = File.ReadAllBytes(evidence);
            var resultBytes = File.ReadAllBytes(result);
            active = Open(Prefs.Engine, data, app);
            await active.StartAsync("v9.9.9", TimeSpan.FromSeconds(60));
            await Send(active, "POST", "/api/notes", """{"projectId":"alpha","action":"add","text":"Keep this notebook note"}""");
            await Send(active, "POST", "/api/orchestrator/ask", """{"projectId":"alpha","question":"Explain the saved fixture"}""");
            await Send(active, "POST", "/api/settings", new JsonObject { ["projectsRoot"] = repo, ["keepWorkPlan"] = true }.ToJsonString());
            var before = await Snapshot(active);
            var megaId = before["execution"]!["megaTasks"]![0]!["id"]!.GetValue<string>();
            var chat = before["asks"]!.DeepClone();
            var notebook = File.ReadAllBytes(Path.Combine(data, "plan.json"));
            var settings = File.ReadAllBytes(Path.Combine(data, "plan.json.settings.json"));
            Assert.Equal("checkpointed", before["projects"]![0]!["status"]!.GetValue<string>());
            Assert.True(EngineChoice.CanChange(second, before).Ok);
            Assert.True(Prefs.Save(engine: second));
            Assert.Equal(first == "node", active is NodeEngineConnection);
            Assert.True(JsonNode.Parse(File.ReadAllText(Prefs.File))!["futurePreference"]!["keep"]!.GetValue<bool>());
            await active.DisposeAsync();
            active = null;
            Prefs.Load();
            Assert.Equal(second, Prefs.Engine);
            active = Open(Prefs.Engine, data, app);
            await active.StartAsync("v9.9.9", TimeSpan.FromSeconds(60));
            var restarted = await Snapshot(active);
            Assert.Equal("checkpointed", restarted["projects"]![0]!["status"]!.GetValue<string>());
            Assert.Equal(megaId, restarted["execution"]!["megaTasks"]![0]!["id"]!.GetValue<string>());
            Assert.True(JsonNode.DeepEquals(chat, restarted["asks"]));
            Assert.Equal(notebook, File.ReadAllBytes(Path.Combine(data, "plan.json")));
            Assert.Equal(settings, File.ReadAllBytes(Path.Combine(data, "plan.json.settings.json")));
            Assert.Equal(bytes, File.ReadAllBytes(evidence));
            Assert.Equal(resultBytes, File.ReadAllBytes(result));
            Assert.Empty(restarted["projects"]![0]!["dispatch"]!.AsArray());
            Assert.Contains("Keep this notebook note", (await active.SendAsync("GET", "/api/project-export?projectId=alpha", null)).Body);

            await Resume(active, restarted);
            var running = await Snapshot(active);
            Assert.Equal("watching", running["projects"]![0]!["status"]!.GetValue<string>());
            Assert.NotEmpty(running["projects"]![0]!["dispatch"]!.AsArray());
            var refused = EngineChoice.CanChange(first, running);
            Assert.False(refused.Ok);
            Assert.Equal(EngineChoice.WorkRunningMessage(), refused.Message);
            Assert.Equal(second, Prefs.Engine);
            await Send(active, "POST", "/api/orchestrator/stop", """{"projectId":"alpha"}""");
            var stopped = await Snapshot(active);
            Assert.True(EngineChoice.CanChange(first, stopped).Ok);
            Assert.True(Prefs.Save(engine: first));
            await active.DisposeAsync();
            active = null;
            Prefs.Load();
            active = Open(Prefs.Engine, data, app);
            await active.StartAsync("v9.9.9", TimeSpan.FromSeconds(60));
            var returned = await Snapshot(active);
            Assert.Equal("checkpointed", returned["projects"]![0]!["status"]!.GetValue<string>());
            Assert.True(JsonNode.DeepEquals(chat, returned["asks"]));
            Assert.Equal(bytes, File.ReadAllBytes(evidence));
            Assert.Equal(resultBytes, File.ReadAllBytes(result));
            Assert.DoesNotContain(returned["projects"]![0]!["dispatch"]!.AsArray(), row => row?["alive"]?.GetValue<bool>() == true);
            await Resume(active, returned);
            Assert.Equal("watching", (await Snapshot(active))["projects"]![0]!["status"]!.GetValue<string>());
            await Send(active, "POST", "/api/orchestrator/stop", """{"projectId":"alpha"}""");
        }
        finally
        {
            if (active is not null) await active.DisposeAsync();
            Prefs.File = oldPrefs;
            Prefs.Load();
            Directory.Delete(root, true);
        }
    }

    static IEngineConnection Open(string choice, string data, string app) => choice == "node"
        ? ComparisonFixture.Node(data, app) : ComparisonFixture.CSharp(data, app);

    static async Task<JsonObject> Send(IEngineConnection engine, string method, string path, string? body = null)
    {
        var reply = await engine.SendAsync(method, path, body);
        Assert.True(reply.StatusCode is >= 200 and < 300, $"{method} {path}: {reply.StatusCode} {reply.Body}");
        return JsonNode.Parse(reply.Body)!.AsObject();
    }

    static Task<JsonObject> Snapshot(IEngineConnection engine) => Send(engine, "GET", "/api/orchestrator?x=1&team=alpha");

    static Task<JsonObject> Resume(IEngineConnection engine, JsonObject snapshot) => Send(engine, "POST", "/api/orchestrator/resume",
        new JsonObject
        {
            ["projectId"] = "alpha", ["megaTaskId"] = snapshot["projects"]![0]!["megaTaskId"]!.DeepClone(),
            ["checkpointId"] = snapshot["projects"]![0]!["checkpointId"]!.DeepClone()
        }.ToJsonString());

    [Fact]
    public void Prefs_Save_rejects_read_only_preferences_file_without_changing_engine_or_dropping_unknown_fields()
    {
        var root = Directory.CreateTempSubdirectory("pw-prefs-ro-").FullName;
        var oldPrefs = Prefs.File;
        var prefsPath = Path.Combine(root, "native-window.json");
        try
        {
            Prefs.File = prefsPath;
            File.WriteAllText(prefsPath, """{"engine":"node","theme":"dark","customFlag":{"x":42}}""");
            Prefs.Load();
            Assert.Equal("node", Prefs.Engine);

            var beforeBytes = File.ReadAllBytes(prefsPath);
            File.SetAttributes(prefsPath, FileAttributes.ReadOnly);

            Assert.False(Prefs.Save(engine: "csharp"));
            Assert.Equal("node", Prefs.Engine);
            Assert.Equal(beforeBytes, File.ReadAllBytes(prefsPath));

            File.SetAttributes(prefsPath, FileAttributes.Normal);
            Assert.True(Prefs.Save(engine: "csharp"));
            Prefs.Load();
            Assert.Equal("csharp", Prefs.Engine);
            var saved = JsonNode.Parse(File.ReadAllText(prefsPath))!.AsObject();
            Assert.Equal("dark", saved["theme"]!.GetValue<string>());
            Assert.Equal(42, saved["customFlag"]!["x"]!.GetValue<int>());
        }
        finally
        {
            if (File.Exists(prefsPath)) File.SetAttributes(prefsPath, FileAttributes.Normal);
            Prefs.File = oldPrefs;
            Prefs.Load();
            Directory.Delete(root, true);
        }
    }
}
