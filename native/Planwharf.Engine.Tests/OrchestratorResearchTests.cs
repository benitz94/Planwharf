using System.Text.Json.Nodes;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Engine.Tests;

public sealed class OrchestratorResearchTests
{
    static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";

    sealed class Harness : IDisposable
    {
        public string Dir { get; } = Path.Combine(Path.GetTempPath(), "planwharf-research-root-" + Guid.NewGuid().ToString("N"));
        public List<JsonObject> Spawned { get; } = [];
        public HashSet<int> Live { get; } = [];
        public Orchestrator Orchestra { get; }

        public Harness(IEnumerable<string>? projects = null, bool phase2 = false)
        {
            Directory.CreateDirectory(Dir);
            var ids = (projects ?? ["alpha"]).ToArray();
            Orchestra = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = Dir,
                Phase2 = phase2,
                SessionId = "research-session",
                Now = () => "2026-01-01T00:00:00.000Z",
                ReadPlan = _ => Task.FromResult(new NotebookPlan([.. ids.Select(id => new NotebookProject(
                    id, id, Dir, Revisions: [new NotebookRevision("Research")]))])),
                Attempts = AttemptEngine.Create(Path.Combine(Dir, "attempts")),
                Models = new JsonArray(new JsonObject
                {
                    ["id"] = "gpt-research", ["provider"] = "codex", ["cli"] = "gpt-6-research",
                    ["label"] = "Codex Research", ["enabled"] = true, ["available"] = true,
                    ["cost"] = 1, ["limit"] = 100
                }),
                SpawnWorker = info =>
                {
                    Spawned.Add(info);
                    var pid = 4000 + Spawned.Count;
                    Live.Add(pid);
                    return new JsonObject { ["pid"] = pid };
                },
                IsProcessAlive = pid => Live.Contains(pid),
                KillWorker = pid => Live.Remove(pid)
            });
        }

        public void Dispose()
        {
            try { Directory.Delete(Dir, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    static JsonObject Action(string projectId = "alpha", string modelId = "gpt-research") => new()
    {
        ["type"] = "dispatch_research", ["projectId"] = projectId, ["modelId"] = modelId,
        ["title"] = "Read the evidence", ["detail"] = "Compare the supplied sources."
    };

    [Fact]
    public async Task Dispatch_rejected_when_authorization_is_withdrawn_without_writing_a_row()
    {
        using var world = new Harness();

        var result = await world.Orchestra.DispatchResearchAsync(Action(), () => false);

        Assert.False(result["ok"]!.GetValue<bool>());
        Assert.Equal("Research request was cancelled before worker launch.", Text(result["reason"]));
        Assert.Empty((JsonArray)world.Orchestra.Store["researches"]!);
        Assert.Empty(world.Spawned);
    }

    [Fact]
    public async Task Dispatch_records_the_exact_requested_model_and_uses_an_isolated_folder()
    {
        using var world = new Harness();

        var result = await world.Orchestra.DispatchResearchAsync(Action());

        Assert.True(result["ok"]!.GetValue<bool>(), result.ToJsonString());
        var record = Assert.IsType<JsonObject>(result["research"]);
        Assert.Equal("gpt-research", Text(record["modelId"]));
        Assert.Equal("watching", Text(record["status"]));
        Assert.Single(world.Spawned);
        Assert.Equal("gpt-research", Text(world.Spawned[0]["worker"]!["id"]));
        Assert.StartsWith(Path.Combine(world.Dir, "research"), Text(record["folder"]), StringComparison.Ordinal);
        Assert.NotEqual(world.Dir, Text(record["folder"]));
        Assert.Single((JsonArray)world.Orchestra.Store["researches"]!);
    }

    [Fact]
    public async Task Stop_then_resume_keeps_one_row_and_appends_to_its_history()
    {
        using var world = new Harness();
        var dispatched = await world.Orchestra.DispatchResearchAsync(Action());
        var id = Text(dispatched["research"]!["id"]);

        var stopped = await world.Orchestra.StopResearchAsync(id);
        var resumed = await world.Orchestra.ResumeResearchAsync(id);

        Assert.True(stopped["ok"]!.GetValue<bool>());
        Assert.Equal("checkpointed", Text(stopped["research"]!["status"]));
        Assert.True(resumed["ok"]!.GetValue<bool>());
        Assert.Equal("watching", Text(resumed["research"]!["status"]));
        var rows = (JsonArray)world.Orchestra.Store["researches"]!;
        Assert.Single(rows);
        Assert.Equal(id, Text(rows[0]!["id"]));
        Assert.Equal(2, rows[0]!["attempts"]!.AsArray().Count);
    }

    [Fact]
    public void Unknown_report_returns_the_javascript_error_shape()
    {
        using var world = new Harness();

        var result = world.Orchestra.ResearchReport("missing");

        Assert.False(result["ok"]!.GetValue<bool>());
        Assert.Equal("Research job not found.", Text(result["reason"]));
        Assert.Null(result["report"]);
    }

    [Fact]
    public async Task Finished_research_keeps_completed_status_after_reload()
    {
        using var world = new Harness();
        var dispatched = await world.Orchestra.DispatchResearchAsync(Action());
        var record = Assert.IsType<JsonObject>(dispatched["research"]);
        File.WriteAllText(Text(record["resultPath"]), "STATUS: COMPLETE\nEXIT: 0\n");
        File.WriteAllText(Text(record["reportPath"]), "Findings\n");

        world.Orchestra.State.RefreshResearch();
        var report = world.Orchestra.ResearchReport(Text(record["id"]));
        world.Orchestra.Persist();
        var reloaded = OrchestratorState.Load(world.Dir, new OrchestratorStateCollaborators(IsProcessAlive: _ => false));

        var restored = Assert.IsType<JsonObject>(Assert.Single((JsonArray)reloaded.Store["researches"]!));
        Assert.Equal("complete", Text(restored["status"]));
        Assert.Equal("Report and successful provider exit recorded.", Text(restored["reason"]));
        Assert.True(report["ok"]!.GetValue<bool>());
        Assert.Equal("Findings\n", Text(report["report"]));
    }

    [Fact]
    public async Task Research_in_project_A_does_not_touch_project_B_rows()
    {
        using var world = new Harness(["alpha", "beta"]);

        await world.Orchestra.DispatchResearchAsync(Action("alpha"));

        Assert.Empty(world.Orchestra.EntryRow("beta")["log"]!.AsArray());
        Assert.Empty(world.Orchestra.EntryRow("beta")["dispatch"]!.AsArray());
        Assert.All((JsonArray)world.Orchestra.Store["researches"]!, row => Assert.Equal("alpha", Text(row!["projectId"])));
    }

    [Fact]
    public async Task Phase2_research_is_proposed_then_approved_through_the_bridge()
    {
        using var world = new Harness(phase2: true);
        var proposed = await world.Orchestra.DispatchResearchAsync(Action());
        var research = Assert.IsType<JsonObject>(proposed["research"]);
        var request = new JsonObject { ["projectId"] = "alpha", ["megaTaskId"] = research["megaTaskId"]?.DeepClone() };

        var approved = await world.Orchestra.ApproveResearchAsync(Text(research["id"]), request);

        Assert.True(approved["ok"]!.GetValue<bool>(), approved.ToJsonString());
        Assert.Equal("watching", Text(world.Orchestra.RowFor("alpha", Text(research["megaTaskId"]))["status"]));
        Assert.Single(world.Spawned);
        Assert.Equal("RESEARCH", Text(world.Orchestra.Store["execution"]!["subTasks"]![0]!["type"]));
    }

    [Fact]
    public void Report_rejects_junction_or_symlink_pointing_outside_isolated_folder()
    {
        using var world = new Harness();
        var outside = Path.Combine(world.Dir, "outside-secret");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "report.md"), "Secret\n");

        var id = "research-escape";
        var isolatedRoot = Path.Combine(world.Dir, "research", id);
        Directory.CreateDirectory(isolatedRoot);
        var linkedDir = Path.Combine(isolatedRoot, "attempt-1");
        Links.Folder(linkedDir, outside);

        var rows = (JsonArray)world.Orchestra.Store["researches"]!;
        rows.Add(new JsonObject
        {
            ["id"] = id,
            ["status"] = "complete",
            ["executionVersion"] = 1,
            ["reportPath"] = Path.Combine(linkedDir, "report.md")
        });

        var result = world.Orchestra.ResearchReport(id);

        Assert.False(result["ok"]!.GetValue<bool>());
        Assert.Equal("Research report points outside its isolated folder.", Text(result["reason"]));
        Assert.Null(result["report"]);

        // Also verify a direct file symlink escape when the OS account permits creating file symlinks.
        var fileId = "research-file-escape";
        var directFolder = Path.Combine(world.Dir, "research", fileId, "attempt-2");
        Directory.CreateDirectory(directFolder);
        var fileLink = Path.Combine(directFolder, "report.md");
        if (Links.TryFile(fileLink, Path.Combine(outside, "report.md")))
        {
            rows.Add(new JsonObject
            {
                ["id"] = fileId,
                ["status"] = "complete",
                ["executionVersion"] = 1,
                ["reportPath"] = fileLink
            });
            var fileResult = world.Orchestra.ResearchReport(fileId);
            Assert.False(fileResult["ok"]!.GetValue<bool>());
            Assert.Equal("Research report points outside its isolated folder.", Text(fileResult["reason"]));
        }
    }

    [Fact]
    public void Report_succeeds_when_research_root_is_a_junction_and_report_stays_inside()
    {
        using var world = new Harness();
        var realDir = Path.Combine(world.Dir, "real-data");
        var linkedDir = Path.Combine(world.Dir, "linked-data");
        Directory.CreateDirectory(realDir);
        Links.Folder(linkedDir, realDir);

        var orchestra = Orchestrator.Create(new OrchestratorOptions
        {
            Dir = linkedDir,
            SessionId = "research-link-session",
            Now = () => "2026-01-01T00:00:00.000Z",
            ReadPlan = _ => Task.FromResult(new NotebookPlan([new NotebookProject("alpha", "alpha", world.Dir)])),
            Attempts = AttemptEngine.Create(Path.Combine(world.Dir, "attempts-linked"))
        });

        var id = "research-inside";
        var folder = Path.Combine(linkedDir, "research", id, "attempt-1");
        Directory.CreateDirectory(folder);
        var reportPath = Path.Combine(folder, "report.md");
        File.WriteAllText(reportPath, "Verified inside\n");
        ((JsonArray)orchestra.Store["researches"]!).Add(new JsonObject
        {
            ["id"] = id,
            ["status"] = "complete",
            ["executionVersion"] = 1,
            ["reportPath"] = reportPath
        });

        var result = orchestra.ResearchReport(id);

        Assert.True(result["ok"]!.GetValue<bool>(), result.ToJsonString());
        Assert.Equal("Verified inside\n", Text(result["report"]));
    }
}
