using System.Text;
using System.Text.Json.Nodes;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public sealed class EngineRoutesTests
{
    [Fact]
    public void Route_table_keys_are_method_and_path()
    {
        Assert.Contains("GET /api/orchestrator", EngineRoutes.Table.Keys);
        Assert.Contains("POST /api/focus", EngineRoutes.Table.Keys);
        Assert.Contains("POST /api/orchestrator/ask", EngineRoutes.Table.Keys);
        Assert.Contains("GET /api/plan", EngineRoutes.SheetParts2And3);
        Assert.DoesNotContain(EngineRoutes.Table.Keys, key => key.Contains('?', StringComparison.Ordinal));
    }

    [Fact]
    public async Task Unknown_path_and_method_are_unavailable()
    {
        using var world = new World();
        var path = await world.Send("GET", "/api/does-not-exist");
        Assert.Equal(404, path.StatusCode);
        Assert.Contains("Resource unavailable.", path.Body, StringComparison.Ordinal);

        var method = await world.Send("PUT", "/api/focus", "{}");
        Assert.Equal(404, method.StatusCode);
        Assert.Contains("Resource unavailable.", method.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Not_ported_route_names_itself()
    {
        using var world = new World();
        var reply = await world.Send("GET", "/api/plan");
        Assert.Equal(501, reply.StatusCode);
        Assert.Contains("GET /api/plan", reply.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("\"ok\":true", reply.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Focus_rejects_an_extra_key_and_selects_a_project()
    {
        using var world = new World();
        var rejected = await world.Send("POST", "/api/focus", """{"projectId":"alpha","extra":1}""");
        Assert.Equal(400, rejected.StatusCode);
        Assert.Contains("Explicit projectId required.", rejected.Body, StringComparison.Ordinal);

        var selected = await world.Send("POST", "/api/focus", """{"projectId":"alpha"}""");
        Assert.Equal(200, selected.StatusCode);
        var json = JsonNode.Parse(selected.Body) as JsonObject;
        Assert.True(json!["ok"]!.GetValue<bool>());
        Assert.Equal("alpha", json["selectedProjectId"]!.GetValue<string>());
        Assert.False(json.ContainsKey("reason"));
    }

    [Fact]
    public async Task Ask_rejects_an_unreadable_body_and_a_body_over_one_mebibyte()
    {
        using var world = new World();
        var unreadable = await world.Send("POST", "/api/orchestrator/ask", "not json");
        Assert.Equal(400, unreadable.StatusCode);
        Assert.Contains("Request unreadable.", unreadable.Body, StringComparison.Ordinal);

        var huge = new string('a', (1024 * 1024) + 20);
        var tooLarge = await world.Send("POST", "/api/orchestrator/ask", "{\"question\":\"" + huge + "\"}");
        Assert.Equal(413, tooLarge.StatusCode);
        Assert.Contains("Chat request too large (maximum 1 MiB).", tooLarge.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Read_only_snapshot_names_the_project_and_ignores_the_poll_flag()
    {
        using var world = new World();
        var reply = await world.Send("GET", "/api/orchestrator?readOnly=1&x=1&team=alpha");
        Assert.Equal(200, reply.StatusCode);
        var json = JsonNode.Parse(reply.Body) as JsonObject;
        Assert.NotNull(json!["projects"]);
        Assert.DoesNotContain("modelsChecking", reply.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("\"plans\"", reply.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Execution_is_missing_until_the_project_is_in_the_notebook()
    {
        using var world = new World();
        world.WriteNotebook();
        var missing = await world.Send("GET", "/api/execution?projectId=other");
        Assert.Equal(404, missing.StatusCode);
        Assert.Contains("Project not found.", missing.Body, StringComparison.Ordinal);

        var found = await world.Send("GET", "/api/execution?projectId=alpha");
        Assert.Equal(200, found.StatusCode);
        Assert.NotNull((JsonNode.Parse(found.Body) as JsonObject)!["megaTasks"]);
    }

    [Fact]
    public async Task Activity_page_rejects_an_unknown_field_and_an_unknown_project()
    {
        using var world = new World();
        var field = await world.Send("GET", "/api/orchestrator/activity-sessions?projectId=alpha&extra=1");
        Assert.Equal(400, field.StatusCode);
        Assert.Contains("Invalid activity session page fields.", field.Body, StringComparison.Ordinal);

        world.WriteNotebook();
        var project = await world.Send("GET", "/api/orchestrator/activity-sessions?projectId=other");
        Assert.Equal(400, project.StatusCode);
        Assert.Contains("Select an existing project.", project.Body, StringComparison.Ordinal);

        var page = await world.Send("GET", "/api/orchestrator/activity-sessions?projectId=alpha&offset=0&limit=24");
        Assert.Equal(200, page.StatusCode);
        var json = JsonNode.Parse(page.Body) as JsonObject;
        Assert.Equal("alpha", json!["projectId"]!.GetValue<string>());
        Assert.Equal(24, json["limit"]!.GetValue<int>());
    }

    [Fact]
    public async Task Repository_read_uses_400_for_an_unknown_project()
    {
        using var world = new World();
        var missing = await world.Send("GET", "/api/repository?projectId=other");
        Assert.Equal(400, missing.StatusCode);
        Assert.Contains("project not found", missing.Body, StringComparison.Ordinal);

        var found = await world.Send("GET", "/api/repository?projectId=alpha&refresh=1");
        Assert.Equal(200, found.StatusCode);
        var json = JsonNode.Parse(found.Body) as JsonObject;
        Assert.True(json!["ok"]!.GetValue<bool>());
        Assert.NotNull(json["repository"]);
        Assert.NotNull(json["snapshot"]);
        Assert.False(json.ContainsKey("reason"));
    }

    [Fact]
    public async Task Chat_and_saving_modes_reject_unknown_values_and_then_tick()
    {
        using var world = new World();
        var chat = await world.Send("POST", "/api/orchestrator/chat-mode", """{"projectId":"alpha","mode":"pipeline"}""");
        Assert.Equal(400, chat.StatusCode);
        Assert.Contains("Unknown chat mode.", chat.Body, StringComparison.Ordinal);

        var saving = await world.Send("POST", "/api/orchestrator/saving-mode", """{"projectId":"alpha","mode":"luxury","extra":1}""");
        Assert.Equal(400, saving.StatusCode);
        Assert.Contains("Invalid data.", saving.Body, StringComparison.Ordinal);

        var set = await world.Send("POST", "/api/orchestrator/chat-mode", """{"projectId":"alpha","mode":"talk"}""");
        Assert.Equal(200, set.StatusCode);
        Assert.NotNull((JsonNode.Parse(set.Body) as JsonObject)!["projects"]);

        var safe = await world.Send("POST", "/api/orchestrator/saving-mode", """{"projectId":"alpha","mode":"safe"}""");
        Assert.Equal(200, safe.StatusCode);
        Assert.NotNull((JsonNode.Parse(safe.Body) as JsonObject)!["projects"]);
    }

    [Fact]
    public async Task Autonomy_and_mode_validate_their_bodies()
    {
        using var world = new World();
        var autonomy = await world.Send("POST", "/api/orchestrator/autonomy", """{"projectId":"alpha","enabled":"yes"}""");
        Assert.Equal(400, autonomy.StatusCode);
        Assert.Contains("Invalid data.", autonomy.Body, StringComparison.Ordinal);

        var mode = await world.Send("POST", "/api/orchestrator/mode", """{"mode":"sometimes"}""");
        Assert.Equal(400, mode.StatusCode);
        Assert.Contains("Invalid data.", mode.Body, StringComparison.Ordinal);

        var manual = await world.Send("POST", "/api/orchestrator/mode", """{"mode":"auto"}""");
        Assert.Equal(200, manual.StatusCode);
        Assert.Equal("auto", (JsonNode.Parse(manual.Body) as JsonObject)!["mode"]!.GetValue<string>());
    }

    [Fact]
    public async Task Work_routes_reject_invalid_input()
    {
        using var world = new World();
        var pause = await world.Send("POST", "/api/orchestrator/pause", """{"projectId":"alpha"}""");
        Assert.Equal(400, pause.StatusCode);
        Assert.Contains("Explicit projectId and megaTaskId required.", pause.Body, StringComparison.Ordinal);

        var pid = await world.Send("POST", "/api/orchestrator/worker/stop", """{"projectId":"alpha","pid":1.5}""");
        Assert.Equal(400, pid.StatusCode);
        Assert.Contains("Invalid data.", pid.Body, StringComparison.Ordinal);

        var resume = await world.Send("POST", "/api/orchestrator/resume", """{"projectId":"alpha","confirmChanges":"yes"}""");
        Assert.Equal(400, resume.StatusCode);
        Assert.Contains("Invalid data.", resume.Body, StringComparison.Ordinal);

        var crew = await world.Send("POST", "/api/orchestrator/crew", """{"projectId":"alpha"}""");
        Assert.Equal(400, crew.StatusCode);
        Assert.Contains("Invalid data.", crew.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reset_closes_the_running_notebook_task()
    {
        using var world = new World();
        world.WriteNotebook(running: true);
        world.Use(new NotebookPlan([new NotebookProject("alpha", "Alpha", world.Dir, Tasks: [new NotebookTask("task-1", "Do work", "Implement it", "running")])]));
        var reply = await world.Send("POST", "/api/orchestrator/reset", """{"projectId":"alpha"}""");
        Assert.Equal(200, reply.StatusCode);
        Assert.NotNull((JsonNode.Parse(reply.Body) as JsonObject)!["projects"]);
        var saved = JsonNode.Parse(File.ReadAllText(world.PlanFile))!;
        Assert.Equal("superseded", saved["projects"]![0]!["tasks"]![0]!["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task Resume_asks_for_confirmation_when_the_plan_moved()
    {
        using var world = new World();
        var job = new JsonObject
        {
            ["id"] = "job",
            ["title"] = "Do work",
            ["detail"] = "Implement it",
            ["revision_id"] = 1,
            ["status"] = "running",
            ["executionVersion"] = 2,
            ["projectId"] = "alpha",
            ["kind"] = "implementation"
        };
        var item = new JsonObject
        {
            ["project"] = new JsonObject { ["id"] = "alpha", ["name"] = "Alpha", ["folder"] = world.Dir },
            ["revisions"] = new JsonArray(new JsonObject { ["id"] = 1, ["direction"] = "Build it" }),
            ["tasks"] = new JsonArray(job.DeepClone())
        };
        var task = new NotebookTask("job", "Do work", "Implement it", "running", "1", ExecutionVersion: 2, Raw: (JsonObject)job.DeepClone());
        world.Use(new NotebookPlan([new NotebookProject("alpha", "Alpha", world.Dir, Raw: item, Tasks: [task])]));
        var mega = world.Orchestrator.Bridge.Propose(item, job, [new JsonObject { ["slice"] = "Build", ["modelId"] = "fixture" }]);
        world.Orchestrator.Bridge.Approve("alpha", mega["id"]!.GetValue<string>());
        world.Orchestrator.Bridge.Stop(item, job, mega["id"]!.GetValue<string>());
        item["revisions"] = new JsonArray(new JsonObject { ["id"] = 2, ["direction"] = "Changed" });
        var reply = await world.Send("POST", "/api/orchestrator/resume",
            "{\"projectId\":\"alpha\",\"megaTaskId\":" + JsonValue.Create(mega["id"]!.GetValue<string>())!.ToJsonString()
            + ",\"checkpointId\":" + JsonValue.Create(world.Orchestrator.Bridge.Data.Checkpoints[0]!["id"]!.GetValue<string>())!.ToJsonString() + "}");
        Assert.Equal(409, reply.StatusCode);
        var json = JsonNode.Parse(reply.Body) as JsonObject;
        Assert.True(json!["requiresConfirmation"]!.GetValue<bool>());
        Assert.NotNull(json["diff"]!["changes"]);
        Assert.DoesNotContain("\"error\"", reply.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Export_is_raw_text_and_import_rejects_a_stale_version()
    {
        using var world = new World();
        world.WriteNotebook();
        var missing = await world.Send("GET", "/api/project-export?projectId=other");
        Assert.Equal(404, missing.StatusCode);
        Assert.Contains("Project not found.", missing.Body, StringComparison.Ordinal);

        var exported = await world.Send("GET", "/api/project-export?projectId=alpha");
        Assert.Equal(200, exported.StatusCode);
        Assert.EndsWith("\n", exported.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", exported.Body, StringComparison.Ordinal);
        var bundle = JsonNode.Parse(exported.Body) as JsonObject;
        Assert.NotNull(bundle);
        Assert.False(bundle.ContainsKey("error"));

        var stale = await world.Send("POST", "/api/project-import", """{"version":"stale","bundle":{}}""");
        Assert.Equal(409, stale.StatusCode);
        Assert.Contains("The plan has changed. Reload the page before saving.", stale.Body, StringComparison.Ordinal);

        var huge = new string('a', (4 * 1024 * 1024) + 8);
        var tooLarge = await world.Send("POST", "/api/project-import", "{\"version\":\"x\",\"bundle\":\"" + huge + "\"}");
        Assert.Equal(413, tooLarge.StatusCode);
        Assert.Contains("Export is too large.", tooLarge.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Propose_writes_the_task_and_home_rejects_a_bad_baseline()
    {
        using var world = new World();
        world.WriteNotebook();
        var proposal = """
            {"projectId":"alpha","title":"Ship it","goal":"Build the route","subTasks":[{"title":"Write it","detail":"Add the route","assignedModelId":"fixture"}]}
            """;
        var proposed = await world.Send("POST", "/api/orchestrator/propose", proposal);
        Assert.Equal(201, proposed.StatusCode);
        var saved = JsonNode.Parse(File.ReadAllText(world.PlanFile))!;
        var task = saved["projects"]![0]!["tasks"]![0] as JsonObject;
        Assert.Equal(2, task!["executionVersion"]!.GetValue<int>());
        Assert.Equal("implementation", task["kind"]!.GetValue<string>());
        Assert.NotNull(task["proposedSubTasks"]);

        var again = await world.Send("POST", "/api/orchestrator/propose", proposal);
        Assert.Equal(409, again.StatusCode);
        Assert.Contains("Finish or cancel the current task before proposing another MegaTask.", again.Body, StringComparison.Ordinal);

        var baseline = await world.Send("POST", "/api/project-home", """{"projectId":"alpha","baseline":{"revisionIds":["nope"]}}""");
        Assert.Equal(400, baseline.StatusCode);
        Assert.Contains("Invalid visit baseline.", baseline.Body, StringComparison.Ordinal);

        var home = await world.Send("POST", "/api/project-home", """{"projectId":"alpha","visit":true}""");
        Assert.Equal(200, home.StatusCode);
        Assert.NotNull(JsonNode.Parse(home.Body));
        var visited = JsonNode.Parse(File.ReadAllText(world.PlanFile))!;
        Assert.NotNull(visited["projects"]![0]!["home"]!["lastVisit"]);

        var research = await world.Send("POST", "/api/orchestrator/research/propose", """{"projectId":"alpha","modelId":"fixture","title":"Look","detail":"Read the folder"}""");
        Assert.Equal(201, research.StatusCode);
        Assert.True((JsonNode.Parse(research.Body) as JsonObject)!["ok"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Query_plus_is_a_space_and_the_first_value_wins()
    {
        var query = QueryMap.Parse("team=a+b&team=second&readOnly=1");
        Assert.Equal("a b", query.Get("team"));
        Assert.Equal("1", query.Get("readOnly"));
        Assert.Equal(new[] { "team", "team", "readOnly" }, query.Keys);
    }

    sealed class World : IEngineServices, IDisposable
    {
        readonly SemaphoreSlim _gate = new(1, 1);
        readonly AsyncLocal<int> _depth = new();
        public string Dir { get; }
        public Orchestrator Orchestrator { get; }
        public string DataFolder => Dir;
        public string PlanFile { get; }
        public string AttemptsFolder { get; }
        public Func<string> Now { get; } = () => "2026-01-01T00:00:00.000Z";
        public ProviderModels.IProviderModelsInstance? ProviderModels => null;

        public World()
        {
            Dir = Path.Combine(Path.GetTempPath(), "planwharf-routes-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Dir);
            PlanFile = Path.Combine(Dir, "plan.json");
            AttemptsFolder = Path.Combine(Dir, ".attempts-plan");
            Directory.CreateDirectory(AttemptsFolder);
            Orchestrator = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = Dir,
                Phase2 = true,
                SessionId = "session-routes",
                Now = Now,
                ReadPlan = _ => Task.FromResult(_override ?? Plan()),
                Attempts = AttemptEngine.Create(AttemptsFolder),
                Models = new JsonArray(new JsonObject
                {
                    ["id"] = "fixture",
                    ["provider"] = "codex",
                    ["cli"] = "gpt-6-luna",
                    ["label"] = "Fixture",
                    ["enabled"] = true,
                    ["available"] = true,
                    ["roles"] = new JsonObject { ["orchestrator"] = true, ["worker"] = true, ["reviewer"] = true }
                }),
                InspectFolder = _ => new JsonObject { ["git"] = false, ["dirty"] = new JsonArray(), ["fileCount"] = 0 },
                SpawnWorker = _ => new JsonObject { ["pid"] = 1 },
                IsProcessAlive = _ => false,
                KillWorker = _ => true
            });
            Orchestrator.Store["orchestratorId"] = "fixture";
        }

        public NotebookPlan Plan() => new(
        [
            new NotebookProject("alpha", "Alpha", Dir, Revisions: [new NotebookRevision("Build it", Id: "1")])
        ]);

        public void WriteNotebook(bool running = false)
        {
            var tasks = new JsonArray();
            if (running)
            {
                tasks.Add(new JsonObject
                {
                    ["id"] = "task-1",
                    ["projectId"] = "alpha",
                    ["revision_id"] = 1,
                    ["title"] = "Do work",
                    ["detail"] = "Implement it",
                    ["status"] = "running"
                });
            }
            var project = new JsonObject
            {
                ["schema"] = 1,
                ["project"] = new JsonObject { ["id"] = "alpha", ["name"] = "Alpha", ["folder"] = Dir },
                ["revisions"] = new JsonArray(new JsonObject
                {
                    ["id"] = 1,
                    ["mode"] = "manual",
                    ["title"] = "Build it",
                    ["createdAt"] = "2026-01-01T00:00:00.000Z",
                    ["direction"] = "Build it",
                    ["state"] = "open",
                    ["closed"] = new JsonArray(),
                    ["open"] = new JsonArray()
                }),
                ["tasks"] = tasks
            };
            var notebook = new JsonObject { ["schema"] = 2, ["projects"] = new JsonArray(project) };
            File.WriteAllText(PlanFile, notebook.ToJsonString());
        }

        public Task<EngineReply> Send(string method, string path, string? body = null)
            => EngineRoutes.DispatchAsync(new EngineRequest(method, path, body), this);

        NotebookPlan? _override;

        public void Use(NotebookPlan plan) => _override = plan;

        public async Task<T> InWriteQueueAsync<T>(Func<Task<T>> work, CancellationToken ct = default)
        {
            if (_depth.Value > 0) return await work().ConfigureAwait(false);
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            _depth.Value = 1;
            try { return await work().ConfigureAwait(false); }
            finally { _depth.Value = 0; _gate.Release(); }
        }

        public EngineReply NotPorted(string method, string path)
            => new(501, "{\"error\":\"Not ported yet: " + method + " " + path + "\"}");

        public void Dispose()
        {
            _gate.Dispose();
            try { Directory.Delete(Dir, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
