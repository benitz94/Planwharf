using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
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
        Assert.Contains("POST /api/orchestrator/goal-split/whole", EngineRoutes.Table.Keys);
        Assert.Contains("GET /api/plan", EngineRoutes.Table.Keys);
        string[] part3Routes =
        [
            "POST /api/repository/commit",
            "GET /api/prs",
            "POST /api/prs/fix",
            "POST /api/prs/fix/stop",
            "GET /api/app/updates",
            "POST /api/app/updates/check",
            "POST /api/app/updates/install",
            "GET /api/app",
            "POST /api/app/heartbeat",
            "POST /api/app/quit",
            "POST /api/planwharf/window",
            "POST /api/orchestrator/window",
            "POST /api/open",
            "POST /api/skills/open",
            "GET /",
            "GET /advanced",
            "GET /index.html",
            "GET /orchestrator.html",
            "GET /chat.css",
            "GET /chat-ui.js",
            "GET /work-summary.js",
            "GET /icon.svg",
            "GET /ship.svg"
        ];
        foreach (var route in part3Routes)
            Assert.Contains(route, EngineRoutes.Table.Keys);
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
    public async Task No_route_in_table_uses_NotPorted()
    {
        Assert.DoesNotContain(
            EngineRoutes.Table.Values,
            handler => handler.Method.Name.Contains("NotPorted", StringComparison.Ordinal));

        using var world = new World { Models = new FakeModels(), AppRoot = Path.Combine(Path.GetTempPath(), "pw-routes-app-" + Guid.NewGuid().ToString("N")) };
        Directory.CreateDirectory(world.AppRoot);
        foreach (var file in new[] { "chat.html", "chat.css", "chat-ui.js", "work-summary.js", "icon.svg", "ship.svg" })
            File.WriteAllText(Path.Combine(world.AppRoot, file), "asset:" + file);
        world.WriteNotebook();
        EngineRoutes.PullCommand.Value = (_, _, _) => Task.FromResult(new PrCommandResult(0, "[]", ""));
        EngineRoutes.StatusPages.Value = _ => Task.FromResult<IReadOnlyList<StatusPageRecord>>([]);
        EngineRoutes.PhoneFetch.Value = (_, _) => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
        EngineRoutes.UpdateCheck.Value = _ => Task.FromResult<NativeRelease?>(null);
        EngineRoutes.OpenTarget.Value = (_, _) => { };
        try
        {
            foreach (var key in EngineRoutes.Table.Keys)
            {
                var parts = key.Split(' ', 2);
                var body = parts[0] == "POST" ? "{}" : null;
                var reply = await world.Send(parts[0], parts[1], body);
                Assert.True(reply.StatusCode != 501, $"Route {key} unexpectedly returned 501: {reply.Body}");
            }
            Assert.Equal(0, world.NotPortedCalls);
        }
        finally
        {
            EngineRoutes.PullCommand.Value = null;
            EngineRoutes.StatusPages.Value = null;
            EngineRoutes.PhoneFetch.Value = null;
            EngineRoutes.UpdateCheck.Value = null;
            EngineRoutes.OpenTarget.Value = null;
            try { Directory.Delete(world.AppRoot, true); } catch { }
        }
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
        Assert.False(json["modelsChecking"]!.GetValue<bool>());
        Assert.NotNull(json["plans"]);
        Assert.Single(world.WaitStartupCalls);
        Assert.Equal((true, true), world.WaitStartupCalls[0]);
        Assert.Equal(1, world.SyncAccountsCalls);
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

        var missingIdentity = await world.Send("POST", "/api/orchestrator/goal-split/whole", """{"projectId":"alpha","goalId":"g-1"}""");
        Assert.Equal(400, missingIdentity.StatusCode);
        Assert.Contains("Invalid data.", missingIdentity.Body, StringComparison.Ordinal);

        var extraField = await world.Send("POST", "/api/orchestrator/goal-split/whole", """{"projectId":"alpha","goalId":"g-1","taskId":"task-1","override":true}""");
        Assert.Equal(400, extraField.StatusCode);
        Assert.Contains("Invalid data.", extraField.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Whole_goal_route_refuses_stale_identity_without_mutating_the_notebook()
    {
        using var world = new World();
        world.WriteNotebook(running: true);
        var before = File.ReadAllText(world.PlanFile);
        var reply = await world.Send("POST", "/api/orchestrator/goal-split/whole",
            """{"projectId":"alpha","goalId":"g-stale","taskId":"task-stale"}""");
        Assert.Equal(400, reply.StatusCode);
        Assert.Contains("split goal is no longer current", reply.Body, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(world.PlanFile));
    }

    [Fact]
    public async Task Snapshot_carries_saved_split_history_after_restart()
    {
        using var world = new World();
        world.WriteNotebook(running: true);
        world.Orchestrator.Store["projects"] = new JsonObject
        {
            ["alpha"] = new JsonObject
            {
                ["goalSize"] = new JsonObject
                {
                    ["goalId"] = "g-original", ["verdict"] = "too-big", ["override"] = "whole",
                    ["parts"] = new JsonArray(new JsonObject { ["title"] = "Part one", ["status"] = "dropped", ["branch"] = "feature/one" })
                },
                ["goalSplit"] = new JsonObject { ["goalId"] = "g-original", ["stage"] = "built" }
            }
        };
        var reply = await world.Send("GET", "/api/orchestrator?readOnly=1");
        Assert.Equal(200, reply.StatusCode);
        var project = JsonNode.Parse(reply.Body)!["projects"]!.AsArray().Single()!;
        Assert.Equal("whole", project["goalSize"]!["override"]!.GetValue<string>());
        Assert.Equal("dropped", project["goalSize"]!["parts"]![0]!["status"]!.GetValue<string>());
        Assert.Equal("built", project["goalSplit"]!["stage"]!.GetValue<string>());
    }

    [Fact]
    public async Task Whole_goal_route_succeeds_through_engine_routes_and_retries_idempotently()
    {
        World? world = null;
        var prepared = 0;
        world = new World(prepareTask: (request, _) =>
        {
            prepared++;
            var notebook = JsonNode.Parse(File.ReadAllText(world!.PlanFile))!.AsObject();
            var project = notebook["projects"]![0]!.AsObject();
            foreach (var existing in project["tasks"]!.AsArray().OfType<JsonObject>())
                if (existing["status"]?.GetValue<string>() == "running") existing["status"] = "superseded";
            var id = "task-whole-" + prepared;
            project["tasks"]!.AsArray().Add((JsonNode)new JsonObject
            {
                ["id"] = id, ["projectId"] = request.ProjectId, ["revision_id"] = 1,
                ["title"] = request.Question, ["detail"] = request.Question,
                ["status"] = "running", ["executionVersion"] = 2, ["source"] = "chat"
            });
            File.WriteAllText(world.PlanFile, notebook.ToJsonString());
            return ValueTask.FromResult(new JsonObject { ["ok"] = true, ["task"] = new JsonObject { ["id"] = id } });
        }) { UseDiskPlan = true };
        try
        {
            var projectDir = Path.Combine(world.Dir, "repo");
            Directory.CreateDirectory(projectDir);
            var notebook = new JsonObject
            {
                ["schema"] = 2,
                ["projects"] = new JsonArray(new JsonObject
                {
                    ["schema"] = 1,
                    ["project"] = new JsonObject { ["id"] = "alpha", ["name"] = "Alpha", ["folder"] = projectDir },
                    ["revisions"] = new JsonArray(new JsonObject
                    {
                        ["id"] = 1, ["mode"] = "manual", ["title"] = "Build it",
                        ["createdAt"] = "2026-01-01T00:00:00.000Z", ["direction"] = "Build it",
                        ["state"] = "open", ["closed"] = new JsonArray(), ["open"] = new JsonArray()
                    }),
                    ["tasks"] = new JsonArray(new JsonObject
                    {
                        ["id"] = "task-1", ["projectId"] = "alpha", ["revision_id"] = 1,
                        ["title"] = "Part 1", ["detail"] = "Part 1 detail",
                        ["status"] = "running", ["executionVersion"] = 2
                    })
                })
            };
            File.WriteAllText(world.PlanFile, notebook.ToJsonString());
            var goalId = GoalSplitting.GoalId("Build it");
            var planFile = new PlanFile(null);
            var parts = new SizeAssessment(goalId, GoalSplitting.TooBig, "Too big.",
                new SizeEvidence(3, 21, 10, 0, []), "2026-01-01T00:00:00.000Z",
                [
                    new GoalPart(1, goalId + "-p1", "Part one", "First part.", ["a.cs"], [], "planwharf/" + goalId + "-part-1"),
                    new GoalPart(2, goalId + "-p2", "Part two", "Second part.", ["b.cs"], [1], "planwharf/" + goalId + "-part-2")
                ]);
            planFile.WritePlan(projectDir, new("Build it", "Not a git repository.", "(none)"));
            Assert.True(planFile.WriteParts(projectDir, "Build it", parts));

            var itemJson = new JsonObject { ["project"] = new JsonObject { ["id"] = "alpha", ["folder"] = projectDir }, ["revisions"] = new JsonArray(new JsonObject { ["direction"] = "Build it" }) };
            var partJob = new JsonObject { ["id"] = "task-1", ["title"] = "Part 1", ["detail"] = "Part 1 detail", ["revision_id"] = 1 };
            var partMega = world.Orchestrator.Bridge.Propose(itemJson, partJob, [new JsonObject { ["modelId"] = "fixture", ["slice"] = "Implement it" }]);
            var partMegaId = partMega["id"]!.GetValue<string>();

            world.Orchestrator.Store["projects"] = new JsonObject
            {
                ["alpha"] = new JsonObject
                {
                    ["megaTaskId"] = partMegaId,
                    ["goalSize"] = new JsonObject
                    {
                        ["version"] = 1, ["goalId"] = goalId, ["taskId"] = "task-1", ["verdict"] = GoalSplitting.TooBig,
                        ["partsWritten"] = true, ["message"] = "Too big",
                        ["parts"] = new JsonArray(
                            new JsonObject { ["id"] = goalId + "-p1", ["title"] = "Part one", ["branch"] = "planwharf/" + goalId + "-part-1" },
                            new JsonObject { ["id"] = goalId + "-p2", ["title"] = "Part two", ["branch"] = "planwharf/" + goalId + "-part-2" })
                    }
                }
            };

            var payload = new JsonObject { ["projectId"] = "alpha", ["goalId"] = goalId, ["taskId"] = "task-1" }.ToJsonString();
            var first = await world.Send("POST", "/api/orchestrator/goal-split/whole", payload);
            Assert.Equal(200, first.StatusCode);
            var firstJson = JsonNode.Parse(first.Body)!;
            var project = firstJson["projects"]!.AsArray().Single()!;
            Assert.Equal("whole", project["goalSize"]!["override"]!.GetValue<string>());
            Assert.Equal("dropped", project["goalSize"]!["parts"]![0]!["status"]!.GetValue<string>());
            Assert.Equal("dropped", project["goalSize"]!["parts"]![1]!["status"]!.GetValue<string>());
            Assert.Equal("RUNNING", project["megaTask"]!["status"]!.GetValue<string>());
            Assert.Equal("CANCELLED", world.Orchestrator.Bridge.Target("alpha", partMegaId)["status"]!.GetValue<string>());

            var retry = await world.Send("POST", "/api/orchestrator/goal-split/whole", payload);
            Assert.Equal(200, retry.StatusCode);
            var retryJson = JsonNode.Parse(retry.Body)!;
            Assert.Equal(project["megaTaskId"]!.GetValue<string>(), retryJson["projects"]![0]!["megaTaskId"]!.GetValue<string>());
            Assert.Equal(1, prepared);
        }
        finally { world.Dispose(); }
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

    [Fact]
    public async Task Plan_get_waits_legacy_and_returns_plan_and_version()
    {
        using var world = new World();
        world.WriteNotebook();
        var reply = await world.Send("GET", "/api/plan");
        Assert.Equal(200, reply.StatusCode);
        var json = JsonNode.Parse(reply.Body)!.AsObject();
        var plan = json["plan"]!.AsObject();
        Assert.Equal(NotebookFile.PlanVersion(plan), json["version"]!.GetValue<string>());
        Assert.Equal("alpha", plan["projects"]![0]!["project"]!["id"]!.GetValue<string>());
        Assert.Single(world.WaitStartupCalls);
        Assert.Equal((false, true), world.WaitStartupCalls[0]);
        Assert.Equal(0, world.SyncAccountsCalls);
    }

    [Fact]
    public async Task Snapshot_quick_read_skips_model_wait_and_account_sync_while_checking()
    {
        using var world = new World { ModelsChecking = true };
        var reply = await world.Send("GET", "/api/orchestrator?readOnly=1");
        Assert.Equal(200, reply.StatusCode);
        var json = JsonNode.Parse(reply.Body)!.AsObject();
        Assert.True(json["modelsChecking"]!.GetValue<bool>());
        Assert.Single(world.WaitStartupCalls);
        Assert.Equal((false, true), world.WaitStartupCalls[0]);
        Assert.Equal(0, world.SyncAccountsCalls);
    }

    [Fact]
    public async Task Orchestrator_post_routes_wait_startup_and_sync_except_stop_and_propose_refreshes()
    {
        using var world = new World
        {
            RefreshModelsEnabled = true,
            Models = new FakeModels()
        };
        world.WriteNotebook();

        var mode = await world.Send("POST", "/api/orchestrator/mode", """{"mode":"auto"}""");
        Assert.Equal(200, mode.StatusCode);
        Assert.Equal((true, true), world.WaitStartupCalls[^1]);
        Assert.Equal(1, world.SyncAccountsCalls);

        var stop = await world.Send("POST", "/api/orchestrator/stop", """{"projectId":"alpha"}""");
        Assert.Equal(400, stop.StatusCode);
        Assert.Equal((false, true), world.WaitStartupCalls[^1]);
        Assert.Equal(1, world.SyncAccountsCalls);

        var proposal = """{"projectId":"alpha","title":"Ship it","goal":"Build the route","subTasks":[{"title":"Write it","detail":"Add the route","assignedModelId":"fixture"}]}""";
        var proposed = await world.Send("POST", "/api/orchestrator/propose", proposal);
        Assert.Equal(201, proposed.StatusCode);
        Assert.Equal((true, true), world.WaitStartupCalls[^1]);
        Assert.Equal(2, world.SyncAccountsCalls);
        Assert.Equal(1, world.Models!.RefreshCalls);
    }

    [Fact]
    public async Task Settings_get_and_post_validate_and_persist()
    {
        using var world = new World();
        var initial = await world.Send("GET", "/api/settings");
        Assert.Equal(200, initial.StatusCode);
        var initialJson = JsonNode.Parse(initial.Body)!.AsObject();
        Assert.Equal("", initialJson["projectsRoot"]!.GetValue<string>());
        Assert.False(initialJson["keepWorkPlan"]!.GetValue<bool>());

        var extra = await world.Send("POST", "/api/settings", """{"extra":1}""");
        Assert.Equal(400, extra.StatusCode);
        Assert.Contains("Invalid settings.", extra.Body, StringComparison.Ordinal);

        var badKeep = await world.Send("POST", "/api/settings", """{"keepWorkPlan":"yes"}""");
        Assert.Equal(400, badKeep.StatusCode);
        Assert.Contains("Invalid work plan preference.", badKeep.Body, StringComparison.Ordinal);

        var relative = await world.Send("POST", "/api/settings", """{"projectsRoot":"relative/path"}""");
        Assert.Equal(400, relative.StatusCode);
        Assert.Contains("Use an absolute projects folder path.", relative.Body, StringComparison.Ordinal);

        var missing = await world.Send("POST", "/api/settings", JsonSerializer.Serialize(new { projectsRoot = Path.Combine(world.Dir, "missing") }));
        Assert.Equal(400, missing.StatusCode);
        Assert.Contains("Folder not found.", missing.Body, StringComparison.Ordinal);

        var rootDir = Path.Combine(world.Dir, "projects");
        Directory.CreateDirectory(rootDir);
        var saved = await world.Send("POST", "/api/settings", JsonSerializer.Serialize(new { projectsRoot = rootDir, keepWorkPlan = true }));
        Assert.Equal(200, saved.StatusCode);
        var savedJson = JsonNode.Parse(saved.Body)!.AsObject();
        Assert.Equal(Path.GetFullPath(rootDir), savedJson["projectsRoot"]!.GetValue<string>());
        Assert.True(savedJson["keepWorkPlan"]!.GetValue<bool>());

        var reloaded = await world.Send("GET", "/api/settings");
        Assert.Equal(200, reloaded.StatusCode);
        Assert.True(JsonNode.Parse(reloaded.Body)!["keepWorkPlan"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Settings_browser_post_validates_and_saves_file()
    {
        using var world = new World();
        var invalid = await world.Send("POST", "/api/settings/browser", """{"id":"unknown"}""");
        Assert.Equal(400, invalid.StatusCode);
        Assert.Contains("Invalid browser selection.", invalid.Body, StringComparison.Ordinal);

        var saved = await world.Send("POST", "/api/settings/browser", """{"id":"default"}""");
        Assert.Equal(200, saved.StatusCode);
        var json = JsonNode.Parse(saved.Body)!.AsObject();
        Assert.Equal("default", json["selected"]!["id"]!.GetValue<string>());
        Assert.NotEmpty(json["browsers"]!.AsArray());
        Assert.True(File.Exists(world.PlanFile + ".browser.json"));
    }

    [Fact]
    public async Task Projects_post_creates_project_with_folder_and_rolls_back_empty_dir_on_save_error()
    {
        using var world = new World();
        world.WriteNotebook();
        var planReply = await world.Send("GET", "/api/plan");
        var version = JsonNode.Parse(planReply.Body)!["version"]!.GetValue<string>();

        var stale = await world.Send("POST", "/api/projects", """{"version":"stale","project":{"name":"Beta","direction":"Goal"}}""");
        Assert.Equal(409, stale.StatusCode);

        var noRoot = await world.Send("POST", "/api/projects", JsonSerializer.Serialize(new { version, createFolder = true, project = new { name = "Beta", direction = "Goal" } }));
        Assert.Equal(400, noRoot.StatusCode);
        Assert.Contains("Choose a projects folder first.", noRoot.Body, StringComparison.Ordinal);

        var rootDir = Path.Combine(world.Dir, "projects");
        Directory.CreateDirectory(rootDir);
        await world.Send("POST", "/api/settings", JsonSerializer.Serialize(new { projectsRoot = rootDir }));

        var conflict = await world.Send("POST", "/api/projects", JsonSerializer.Serialize(new { version, createFolder = true, project = new { name = "Beta", direction = "Goal", folder = world.Dir } }));
        Assert.Equal(400, conflict.StatusCode);
        Assert.Contains("Choose either a new folder or an existing folder.", conflict.Body, StringComparison.Ordinal);

        var created = await world.Send("POST", "/api/projects", JsonSerializer.Serialize(new { version, createFolder = true, project = new { name = "Beta", direction = "Build Beta" } }));
        Assert.Equal(201, created.StatusCode);
        var createdJson = JsonNode.Parse(created.Body)!.AsObject();
        var betaFolder = createdJson["plan"]!["projects"]![1]!["project"]!["folder"]!.GetValue<string>();
        Assert.True(Directory.Exists(betaFolder));
        Assert.Equal(Path.GetFullPath(rootDir), Path.GetDirectoryName(betaFolder));
        var nextVersion = createdJson["version"]!.GetValue<string>();

        // Verify empty-dir rollback if saving the notebook fails after CreateProjectFolderAsync. The save writes a
        // new file next to the notebook and renames it over: on Linux and macOS a read-only notebook does not stop
        // that, a folder that cannot be written does (the projects folder below it stays writable).
        var planFolder = Path.GetDirectoryName(world.PlanFile)!;
        if (OperatingSystem.IsWindows()) File.SetAttributes(world.PlanFile, FileAttributes.ReadOnly);
        else File.SetUnixFileMode(planFolder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var failed = await world.Send("POST", "/api/projects", JsonSerializer.Serialize(new { version = nextVersion, createFolder = true, project = new { name = "RollbackMe", direction = "Fail save" } }));
            Assert.Equal(500, failed.StatusCode);
            Assert.False(Directory.Exists(Path.Combine(rootDir, "RollbackMe")));
        }
        finally
        {
            if (OperatingSystem.IsWindows()) File.SetAttributes(world.PlanFile, FileAttributes.Normal);
            else File.SetUnixFileMode(planFolder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public async Task Place_post_validates_version_and_folder_and_updates_project()
    {
        using var world = new World();
        world.WriteNotebook();
        var version = JsonNode.Parse((await world.Send("GET", "/api/plan")).Body)!["version"]!.GetValue<string>();

        var stale = await world.Send("POST", "/api/place", """{"version":"stale","project":{"id":"alpha"}}""");
        Assert.Equal(409, stale.StatusCode);

        var missingFolder = await world.Send("POST", "/api/place", JsonSerializer.Serialize(new { version, project = new { id = "alpha", folder = Path.Combine(world.Dir, "nope") } }));
        Assert.Equal(400, missingFolder.StatusCode);
        Assert.Contains("Folder not found.", missingFolder.Body, StringComparison.Ordinal);

        var nextDir = Path.Combine(world.Dir, "placed");
        Directory.CreateDirectory(nextDir);
        var placed = await world.Send("POST", "/api/place", JsonSerializer.Serialize(new { version, project = new { id = "alpha", folder = nextDir, github = "https://github.com/org/repo" } }));
        Assert.Equal(201, placed.StatusCode);
        var json = JsonNode.Parse(placed.Body)!.AsObject();
        Assert.Equal(nextDir, json["plan"]!["projects"]![0]!["project"]!["folder"]!.GetValue<string>());
        Assert.Equal("https://github.com/org/repo", json["plan"]!["projects"]![0]!["project"]!["github"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_project_gets_another_name_and_keeps_its_id()
    {
        using var world = new World();
        world.WriteNotebook();
        var version = JsonNode.Parse((await world.Send("GET", "/api/plan")).Body)!["version"]!.GetValue<string>();
        Assert.Equal(409, (await world.Send("POST", "/api/rename-project", """{"version":"stale","projectId":"alpha","name":"Shop"}""")).StatusCode);
        Assert.Equal(400, (await world.Send("POST", "/api/rename-project", JsonSerializer.Serialize(new { version, projectId = "alpha", name = " " }))).StatusCode);
        Assert.Equal(400, (await world.Send("POST", "/api/rename-project", JsonSerializer.Serialize(new { version, projectId = "nobody", name = "Shop" }))).StatusCode);
        var renamed = await world.Send("POST", "/api/rename-project", JsonSerializer.Serialize(new { version, projectId = "alpha", name = "Shop" }));
        Assert.Equal(201, renamed.StatusCode);
        var project = JsonNode.Parse((await world.Send("GET", "/api/plan")).Body)!["plan"]!["projects"]![0]!["project"]!;
        Assert.Equal("Shop", project["name"]!.GetValue<string>());
        Assert.Equal("alpha", project["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task Start_over_and_remove_project_archive_state_and_close_active_attempts()
    {
        using var world = new World { UseDiskPlan = true };
        world.WriteNotebook();
        var version = JsonNode.Parse((await world.Send("GET", "/api/plan")).Body)!["version"]!.GetValue<string>();

        // Cannot remove the sole remaining project.
        var lastProject = await world.Send("POST", "/api/remove-project", JsonSerializer.Serialize(new { version, projectId = "alpha" }));
        Assert.Equal(400, lastProject.StatusCode);
        Assert.Contains("The notebook must keep at least one project.", lastProject.Body, StringComparison.Ordinal);

        // Add a second project and claim active attempts on both.
        var added = await world.Send("POST", "/api/projects", JsonSerializer.Serialize(new { version, project = new { name = "Beta", direction = "Build Beta", folder = world.Dir } }));
        Assert.Equal(201, added.StatusCode);
        version = JsonNode.Parse(added.Body)!["version"]!.GetValue<string>();

        var attempts = world.Orchestrator.Options.Attempts!;
        var a1 = attempts.Claim(new JsonObject { ["taskId"] = "t-alpha", ["projectId"] = "alpha", ["modelId"] = "fixture", ["candidates"] = new JsonArray(new JsonObject { ["id"] = "fixture", ["enabled"] = true }) });
        Assert.True(a1["ok"]!.GetValue<bool>());
        var a2 = attempts.Claim(new JsonObject { ["taskId"] = "t-beta", ["projectId"] = "beta", ["modelId"] = "fixture", ["candidates"] = new JsonArray(new JsonObject { ["id"] = "fixture", ["enabled"] = true }) });
        Assert.True(a2["ok"]!.GetValue<bool>());

        // Start over resets alpha, keeps team, archives, and closes alpha's active attempt.
        world.Orchestrator.EnsureTeam("alpha")["orchestratorId"] = "fixture";
        var reset = await world.Send("POST", "/api/start-over", JsonSerializer.Serialize(new { version, projectId = "alpha" }));
        Assert.Equal(201, reset.StatusCode);
        var resetJson = JsonNode.Parse(reset.Body)!.AsObject();
        Assert.Equal("Not set yet: tell the lead in the chat what to build.", resetJson["plan"]!["projects"]![0]!["revisions"]![0]!["direction"]!.GetValue<string>());
        Assert.Equal("start over", resetJson["archived"]!["reason"]!.GetValue<string>());
        Assert.NotNull(world.Orchestrator.Store["projectTeams"]?["alpha"]);
        Assert.Equal("closed", attempts.GetAttempts().First(a => a["projectId"]!.GetValue<string>() == "alpha")["status"]!.GetValue<string>());
        Assert.Equal("active", attempts.GetAttempts().First(a => a["projectId"]!.GetValue<string>() == "beta")["status"]!.GetValue<string>());

        version = resetJson["version"]!.GetValue<string>();
        var removed = await world.Send("POST", "/api/remove-project", JsonSerializer.Serialize(new { version, projectId = "beta" }));
        Assert.Equal(201, removed.StatusCode);
        var removedJson = JsonNode.Parse(removed.Body)!.AsObject();
        Assert.Single(removedJson["plan"]!["projects"]!.AsArray());
        Assert.Equal("closed", attempts.GetAttempts().First(a => a["projectId"]!.GetValue<string>() == "beta")["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task Notes_add_pin_relevance_delete_and_limits_preserve_plan_version()
    {
        using var world = new World();
        world.WriteNotebook();
        var versionBefore = JsonNode.Parse((await world.Send("GET", "/api/plan")).Body)!["version"]!.GetValue<string>();

        var missingProj = await world.Send("POST", "/api/notes", """{"projectId":"other","action":"add","text":"hello"}""");
        Assert.Equal(404, missingProj.StatusCode);

        var blank = await world.Send("POST", "/api/notes", """{"projectId":"alpha","action":"add","text":"   "}""");
        Assert.Equal(400, blank.StatusCode);
        Assert.Contains("Enter a note of up to 10,000 characters.", blank.Body, StringComparison.Ordinal);

        var tooLong = await world.Send("POST", "/api/notes", JsonSerializer.Serialize(new { projectId = "alpha", action = "add", text = new string('x', 10001) }));
        Assert.Equal(400, tooLong.StatusCode);

        var added = await world.Send("POST", "/api/notes", """{"projectId":"alpha","action":"add","text":"  Keep tests fast  ","aiRelevant":true}""");
        Assert.Equal(200, added.StatusCode);
        var notes = JsonNode.Parse(added.Body)!["notes"]!.AsArray();
        Assert.Single(notes);
        var noteId = notes[0]!["id"]!.GetValue<string>();
        Assert.Equal("Keep tests fast", notes[0]!["text"]!.GetValue<string>());
        Assert.False(notes[0]!["pinned"]!.GetValue<bool>());
        Assert.True(notes[0]!["aiRelevant"]!.GetValue<bool>());

        // Plan version ignores home.notes.
        var versionAfter = JsonNode.Parse((await world.Send("GET", "/api/plan")).Body)!["version"]!.GetValue<string>();
        Assert.Equal(versionBefore, versionAfter);

        var pinned = await world.Send("POST", "/api/notes", JsonSerializer.Serialize(new { projectId = "alpha", action = "pin", id = noteId, pinned = true }));
        Assert.Equal(200, pinned.StatusCode);
        Assert.True(JsonNode.Parse(pinned.Body)!["notes"]![0]!["pinned"]!.GetValue<bool>());

        var relevance = await world.Send("POST", "/api/notes", JsonSerializer.Serialize(new { projectId = "alpha", action = "relevance", id = noteId, aiRelevant = false }));
        Assert.Equal(200, relevance.StatusCode);
        Assert.False(JsonNode.Parse(relevance.Body)!["notes"]![0]!["aiRelevant"]!.GetValue<bool>());

        var badAction = await world.Send("POST", "/api/notes", JsonSerializer.Serialize(new { projectId = "alpha", action = "rename", id = noteId }));
        Assert.Equal(400, badAction.StatusCode);

        var deleted = await world.Send("POST", "/api/notes", JsonSerializer.Serialize(new { projectId = "alpha", action = "delete", id = noteId }));
        Assert.Equal(200, deleted.StatusCode);
        Assert.Empty(JsonNode.Parse(deleted.Body)!["notes"]!.AsArray());

        var missingNote = await world.Send("POST", "/api/notes", JsonSerializer.Serialize(new { projectId = "alpha", action = "delete", id = noteId }));
        Assert.Equal(404, missingNote.StatusCode);

        var notebook = JsonNode.Parse(File.ReadAllText(world.PlanFile))!.AsObject();
        var filled = new JsonArray();
        for (var i = 0; i < 1000; i++)
        {
            filled.Add(new JsonObject
            {
                ["id"] = "note-" + i,
                ["text"] = "n" + i,
                ["createdAt"] = "2026-01-01T00:00:00.000Z",
                ["pinned"] = false,
                ["aiRelevant"] = false
            });
        }
        notebook["projects"]![0]!["home"] = new JsonObject { ["notes"] = filled };
        File.WriteAllText(world.PlanFile, notebook.ToJsonString());
        var atCap = await world.Send("POST", "/api/notes", """{"projectId":"alpha","action":"add","text":"one more"}""");
        Assert.Equal(400, atCap.StatusCode);
        Assert.Contains("Enter a note of up to 10,000 characters.", atCap.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Projects_post_accepts_a_projects_root_with_a_trailing_slash()
    {
        using var world = new World();
        world.WriteNotebook();
        var version = JsonNode.Parse((await world.Send("GET", "/api/plan")).Body)!["version"]!.GetValue<string>();
        var rootDir = Path.Combine(world.Dir, "slash-projects");
        Directory.CreateDirectory(rootDir);
        var withSlash = rootDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var saved = await world.Send("POST", "/api/settings", JsonSerializer.Serialize(new { projectsRoot = withSlash }));
        Assert.Equal(200, saved.StatusCode);
        var storedRoot = JsonNode.Parse(saved.Body)!["projectsRoot"]!.GetValue<string>();
        Assert.False(storedRoot.EndsWith(Path.DirectorySeparatorChar) || storedRoot.EndsWith(Path.AltDirectorySeparatorChar));

        var created = await world.Send("POST", "/api/projects", JsonSerializer.Serialize(new { version, createFolder = true, project = new { name = "SlashChild", direction = "Build it" } }));
        Assert.Equal(201, created.StatusCode);
        var folder = JsonNode.Parse(created.Body)!["plan"]!["projects"]![1]!["project"]!["folder"]!.GetValue<string>();
        Assert.True(Directory.Exists(folder));
        Assert.Equal(Path.Combine(storedRoot, "SlashChild"), folder);
    }

    [Fact]
    public async Task Revisions_grill_import_tasks_and_remove_task_update_notebook_and_close_attempts()
    {
        using var world = new World { UseDiskPlan = true };
        world.WriteNotebook();
        var version = JsonNode.Parse((await world.Send("GET", "/api/plan")).Body)!["version"]!.GetValue<string>();

        var stale = await world.Send("POST", "/api/revisions", """{"version":"stale","projectId":"alpha","draft":{"title":"T","direction":"D","state":"S","closed":[],"open":[]}}""");
        Assert.Equal(409, stale.StatusCode);

        var revReply = await world.Send("POST", "/api/revisions", JsonSerializer.Serialize(new
        {
            version,
            projectId = "alpha",
            draft = new { title = "Rev 2", direction = "Ship routes", state = "Ready", closed = new[] { "Auth done" }, open = new[] { "Which port?" } }
        }));
        Assert.Equal(201, revReply.StatusCode);
        version = JsonNode.Parse(revReply.Body)!["version"]!.GetValue<string>();

        var grillReply = await world.Send("POST", "/api/grill", JsonSerializer.Serialize(new
        {
            version,
            projectId = "alpha",
            round = new { title = "Answered", answers = new[] { new { question = "Which port?", action = "close", answer = "4173" } } }
        }));
        Assert.Equal(201, grillReply.StatusCode);
        version = JsonNode.Parse(grillReply.Body)!["version"]!.GetValue<string>();

        var badImport = await world.Send("POST", "/api/import", JsonSerializer.Serialize(new { version, projectId = "alpha", json = 123 }));
        Assert.Equal(400, badImport.StatusCode);
        Assert.Contains("Invalid import JSON.", badImport.Body, StringComparison.Ordinal);

        var importJson = JsonSerializer.Serialize(new { title = "Imported", direction = "Ship routes", state = "Imported state", closed = Array.Empty<string>(), open = Array.Empty<string>() });
        var imported = await world.Send("POST", "/api/import", JsonSerializer.Serialize(new { version, projectId = "alpha", json = importJson }));
        Assert.Equal(201, imported.StatusCode);
        version = JsonNode.Parse(imported.Body)!["version"]!.GetValue<string>();

        var taskReply = await world.Send("POST", "/api/tasks", JsonSerializer.Serialize(new
        {
            version,
            projectId = "alpha",
            task = new { title = "Execute slice", detail = "Build it", revision_id = 4, timing = "discretion" }
        }));
        Assert.Equal(201, taskReply.StatusCode);
        var taskJson = JsonNode.Parse(taskReply.Body)!.AsObject();
        var createdTask = taskJson["plan"]!["projects"]![0]!["tasks"]![0]!.AsObject();
        var taskId = createdTask["id"]!.GetValue<string>();
        Assert.StartsWith("task-", taskId, StringComparison.Ordinal);
        Assert.Equal(2, createdTask["executionVersion"]!.GetValue<int>());
        version = taskJson["version"]!.GetValue<string>();

        var attempts = world.Orchestrator.Options.Attempts!;
        var claimed = attempts.Claim(new JsonObject { ["taskId"] = taskId, ["projectId"] = "alpha", ["modelId"] = "fixture", ["candidates"] = new JsonArray(new JsonObject { ["id"] = "fixture", ["enabled"] = true }) });
        Assert.True(claimed["ok"]!.GetValue<bool>());

        var removedTask = await world.Send("POST", "/api/remove-task", JsonSerializer.Serialize(new { version, projectId = "alpha", task = new { id = taskId } }));
        Assert.Equal(201, removedTask.StatusCode);
        Assert.Empty(JsonNode.Parse(removedTask.Body)!["plan"]!["projects"]![0]!["tasks"]!.AsArray());
        Assert.Equal("closed", attempts.GetAttempts().First(a => a["taskId"]!.GetValue<string>() == taskId)["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task Grill_start_supports_me_and_docs_modes()
    {
        using var world = new World
        {
            InspectFolderOverride = _ => new JsonObject
            {
                ["git"] = false,
                ["dirty"] = new JsonArray(),
                ["fileCount"] = 1,
                ["docs"] = new JsonArray("README.md")
            }
        };
        world.WriteNotebook();
        var version = JsonNode.Parse((await world.Send("GET", "/api/plan")).Body)!["version"]!.GetValue<string>();

        var badKind = await world.Send("POST", "/api/grill-start", JsonSerializer.Serialize(new { version, projectId = "alpha", kind = "other" }));
        Assert.Equal(400, badKind.StatusCode);

        var startedMe = await world.Send("POST", "/api/grill-start", JsonSerializer.Serialize(new { version, projectId = "alpha", kind = "me" }));
        Assert.Equal(201, startedMe.StatusCode);
        var meJson = JsonNode.Parse(startedMe.Body)!.AsObject();
        var meRevisions = meJson["plan"]!["projects"]![0]!["revisions"]!.AsArray();
        Assert.Equal("Grill me", meRevisions[^1]!["title"]!.GetValue<string>());
        Assert.NotEmpty(meRevisions[^1]!["open"]!.AsArray());
        version = meJson["version"]!.GetValue<string>();

        // Clear open questions then test docs grill mode.
        var cleared = await world.Send("POST", "/api/revisions", JsonSerializer.Serialize(new
        {
            version,
            projectId = "alpha",
            draft = new { title = "Clear", direction = "Build it", state = "Clean", closed = Array.Empty<string>(), open = Array.Empty<string>() }
        }));
        version = JsonNode.Parse(cleared.Body)!["version"]!.GetValue<string>();

        var startedDocs = await world.Send("POST", "/api/grill-start", JsonSerializer.Serialize(new { version, projectId = "alpha", kind = "docs" }));
        Assert.Equal(201, startedDocs.StatusCode);
        var docsRevisions = JsonNode.Parse(startedDocs.Body)!["plan"]!["projects"]![0]!["revisions"]!.AsArray();
        Assert.Equal("Grill with the docs", docsRevisions[^1]!["title"]!.GetValue<string>());
    }

    [Fact]
    public async Task Orchestrator_grill_toggles_propose_and_skips_open_questions()
    {
        using var world = new World { UseDiskPlan = true };
        world.WriteNotebook();
        var version = JsonNode.Parse((await world.Send("GET", "/api/plan")).Body)!["version"]!.GetValue<string>();

        var badKind = await world.Send("POST", "/api/orchestrator/grill", """{"propose":true,"kind":"invalid"}""");
        Assert.Equal(400, badKind.StatusCode);

        var set = await world.Send("POST", "/api/orchestrator/grill", """{"propose":true,"kind":"docs"}""");
        Assert.Equal(200, set.StatusCode);
        var setJson = JsonNode.Parse(set.Body)!.AsObject();
        Assert.True(setJson["grillPropose"]!.GetValue<bool>());
        Assert.Equal("docs", setJson["grillKind"]!.GetValue<string>());

        var started = await world.Send("POST", "/api/grill-start", JsonSerializer.Serialize(new { version, projectId = "alpha", kind = "me" }));
        version = JsonNode.Parse(started.Body)!["version"]!.GetValue<string>();

        var stale = await world.Send("POST", "/api/orchestrator/grill", """{"projectId":"alpha","skip":true,"version":"stale"}""");
        Assert.Equal(409, stale.StatusCode);

        var skipped = await world.Send("POST", "/api/orchestrator/grill", JsonSerializer.Serialize(new { projectId = "alpha", skip = true, version }));
        Assert.Equal(200, skipped.StatusCode);
        var skipJson = JsonNode.Parse(skipped.Body)!.AsObject();
        var latestRev = skipJson["plan"]!["projects"]![0]!["revisions"]!.AsArray()[^1]!.AsObject();
        Assert.Equal("Skip grill", latestRev["title"]!.GetValue<string>());
        Assert.Empty(latestRev["open"]!.AsArray());
        Assert.NotNull(skipJson["snapshot"]);
    }

    // Owner, 23 December 2026: 13 MB at every reading, most of it the evidence of the checks of past work.
    [Fact]
    public async Task A_reading_leaves_out_the_evidence_of_past_checks_and_keeps_it_stored()
    {
        using var world = new World();
        JsonObject Checks() => new() { ["outcome"] = "passed", ["entries"] = new JsonArray(new JsonObject { ["command"] = "npm test", ["exitCode"] = 0, ["provenance"] = "observed" }) };
        var work = (JsonObject)world.Orchestrator.Store["execution"]!;
        ((JsonArray)work["megaTasks"]!).Add((JsonNode)new JsonObject { ["id"] = "past", ["projectId"] = "alpha", ["taskId"] = "gone", ["status"] = "COMPLETE", ["goal"] = "Old work", ["checkOutcomes"] = Checks() });
        ((JsonArray)work["results"]!).Add((JsonNode)new JsonObject { ["resultId"] = "R-past", ["megaTaskId"] = "past", ["summary"] = "Done", ["checkOutcomes"] = Checks() });

        var read = JsonNode.Parse((await world.Send("GET", "/api/orchestrator?readOnly=1")).Body)!["execution"]!;
        var mega = read["megaTasks"]!.AsArray().OfType<JsonObject>().Single(row => row["id"]!.GetValue<string>() == "past");
        var result = read["results"]!.AsArray().OfType<JsonObject>().Single(row => row["resultId"]!.GetValue<string>() == "R-past");
        Assert.Equal("Old work", mega["goal"]!.GetValue<string>());
        Assert.Equal("Done", result["summary"]!.GetValue<string>());
        Assert.False(mega.ContainsKey("checkOutcomes"));
        Assert.False(result.ContainsKey("checkOutcomes"));
        Assert.NotNull(world.Orchestrator.Store["execution"]!["results"]!.AsArray().OfType<JsonObject>().Single(row => (string?)row["resultId"] == "R-past")["checkOutcomes"]);
    }

    [Fact]
    public async Task Start_with_missing_tools_is_refused_and_check_again_clears_the_block_without_starting()
    {
        using var world = new World { UseDiskPlan = true };
        world.WriteNotebook();
        var version = JsonNode.Parse((await world.Send("GET", "/api/plan")).Body)!["version"]!.GetValue<string>();
        world.ToolsOverride = new ProjectPrerequisiteReport(null, ProjectPrerequisiteState.Blocked,
            [new PrerequisiteToolReport("dotnet", PrerequisiteProbeStatus.Missing, ["App/App.csproj"], "net10.0", null, "executable-missing",
                new PrerequisiteInstallGuidance("sudo apt install dotnet-sdk-10.0", "https://dotnet.microsoft.com/download/dotnet", "install-then-check-again"))],
            [], "linux", "2026-01-01T00:00:00.000Z");

        var refused = await world.Send("POST", "/api/orchestrator/start", JsonSerializer.Serialize(new { version, projectId = "alpha" }));
        Assert.Equal(400, refused.StatusCode);
        Assert.Contains("dotnet is missing", refused.Body, StringComparison.Ordinal);
        var plan = JsonNode.Parse((await world.Send("GET", "/api/plan")).Body)!;
        Assert.Equal(version, plan["version"]!.GetValue<string>());
        var row = JsonNode.Parse((await world.Send("GET", "/api/orchestrator")).Body)!["projects"]!.AsArray().OfType<JsonObject>()
            .Single(p => p["id"]?.GetValue<string>() == "alpha");
        Assert.Equal("sudo apt install dotnet-sdk-10.0", row["prerequisites"]!["problems"]![0]!["installCommand"]!.GetValue<string>());

        Assert.Equal(400, (await world.Send("POST", "/api/orchestrator/prerequisites/check", "{}")).StatusCode);
        Assert.Equal(400, (await world.Send("POST", "/api/orchestrator/prerequisites/check", """{"projectId":"alpha","start":true}""")).StatusCode);

        world.ToolsOverride = new ProjectPrerequisiteReport(null, ProjectPrerequisiteState.Ready, [], [], "linux", "2026-01-01T00:00:00.000Z");
        var again = await world.Send("POST", "/api/orchestrator/prerequisites/check", """{"projectId":"alpha"}""");
        Assert.Equal(200, again.StatusCode);
        var body = JsonNode.Parse(again.Body)!;
        Assert.True(body["ready"]!.GetValue<bool>());
        var cleared = body["snapshot"]!["projects"]!.AsArray().OfType<JsonObject>().Single(p => p["id"]?.GetValue<string>() == "alpha");
        Assert.Null(cleared["prerequisites"]);
        // Check again started nothing: the notebook is unchanged and no worker was asked for.
        Assert.Equal(version, JsonNode.Parse((await world.Send("GET", "/api/plan")).Body)!["version"]!.GetValue<string>());
        Assert.Equal(0, world.SpawnCount);
    }

    [Fact]
    public async Task Starting_a_goal_again_ends_its_split_and_asks_no_interview()
    {
        using var world = new World { UseDiskPlan = true };
        world.WriteNotebook();
        world.Orchestrator.EntryRow("alpha")["goalSplit"] = new JsonObject { ["version"] = 1, ["stage"] = "complete" };
        var version = JsonNode.Parse((await world.Send("GET", "/api/plan")).Body)!["version"]!.GetValue<string>();
        var started = await world.Send("POST", "/api/orchestrator/start", JsonSerializer.Serialize(new { version, projectId = "alpha", timing = "discretion", again = true }));
        Assert.Equal(201, started.StatusCode);
        Assert.Null(world.Orchestrator.EntryRow("alpha")["goalSplit"]);
        var tasks = JsonNode.Parse((await world.Send("GET", "/api/plan")).Body)!["plan"]!["projects"]![0]!["tasks"]!.AsArray();
        Assert.Equal("running", tasks[^1]!["status"]!.GetValue<string>());
        Assert.NotEqual("grill", JsonNode.Parse(started.Body)!["phase"]?.GetValue<string>());
    }

    [Fact]
    public async Task Approve_and_resume_routes_refuse_missing_tools_preserve_state_and_recover_after_check_again()
    {
        using var world = new World { UseDiskPlan = true };
        world.WriteNotebook();
        var version = JsonNode.Parse((await world.Send("GET", "/api/plan")).Body)!["version"]!.GetValue<string>();
        Assert.Equal(200, (await world.Send("POST", "/api/orchestrator/grill", """{"propose":false,"kind":"me"}""")).StatusCode);
        Assert.Equal(201, (await world.Send("POST", "/api/orchestrator/start", JsonSerializer.Serialize(new { version, projectId = "alpha" }))).StatusCode);
        await world.Orchestrator.TickAsync("alpha");

        var row = JsonNode.Parse((await world.Send("GET", "/api/orchestrator")).Body)!["projects"]!.AsArray().OfType<JsonObject>()
            .Single(p => p["id"]?.GetValue<string>() == "alpha");
        var megaTaskId = row["megaTask"]!["id"]!.GetValue<string>();
        Assert.Equal("READY_FOR_APPROVAL", row["megaTask"]!["status"]!.GetValue<string>());

        world.ToolsOverride = new ProjectPrerequisiteReport(null, ProjectPrerequisiteState.Blocked,
            [new PrerequisiteToolReport("dotnet", PrerequisiteProbeStatus.Missing, ["App/App.csproj"], "net10.0", null, "executable-missing",
                new PrerequisiteInstallGuidance("sudo apt install dotnet-sdk-10.0", "https://dotnet.microsoft.com/download/dotnet", "install-then-check-again"))],
            [], "linux", "2026-01-01T00:00:00.000Z");

        var refusedApprove = await world.Send("POST", "/api/orchestrator/approve", JsonSerializer.Serialize(new { projectId = "alpha", megaTaskId }));
        Assert.Equal(400, refusedApprove.StatusCode);
        Assert.Contains("dotnet is missing", refusedApprove.Body, StringComparison.Ordinal);
        Assert.Equal(0, world.SpawnCount);
        Assert.Equal(400, (await world.Send("POST", "/api/orchestrator/prerequisites/check", """{"projectId":"missing-project"}""")).StatusCode);

        world.ToolsOverride = new ProjectPrerequisiteReport(null, ProjectPrerequisiteState.Ready, [], [], "linux", "2026-01-01T00:00:00.000Z");
        Assert.Equal(200, (await world.Send("POST", "/api/orchestrator/prerequisites/check", """{"projectId":"alpha"}""")).StatusCode);
        Assert.Equal(0, world.SpawnCount);

        var approved = await world.Send("POST", "/api/orchestrator/approve", JsonSerializer.Serialize(new { projectId = "alpha", megaTaskId }));
        Assert.Equal(200, approved.StatusCode);
        var afterApprove = world.SpawnCount;
        Assert.True(afterApprove > 0);

        Assert.Equal(200, (await world.Send("POST", "/api/orchestrator/stop", JsonSerializer.Serialize(new { projectId = "alpha", megaTaskId }))).StatusCode);
        world.ToolsOverride = new ProjectPrerequisiteReport(null, ProjectPrerequisiteState.Blocked,
            [new PrerequisiteToolReport("dotnet", PrerequisiteProbeStatus.Missing, ["App/App.csproj"], "net10.0", null, "executable-missing",
                new PrerequisiteInstallGuidance("sudo apt install dotnet-sdk-10.0", "https://dotnet.microsoft.com/download/dotnet", "install-then-check-again"))],
            [], "linux", "2026-01-01T00:00:00.000Z");

        var refusedResume = await world.Send("POST", "/api/orchestrator/resume", JsonSerializer.Serialize(new { projectId = "alpha", megaTaskId }));
        Assert.Equal(400, refusedResume.StatusCode);
        Assert.Contains("dotnet is missing", refusedResume.Body, StringComparison.Ordinal);
        Assert.Equal(afterApprove, world.SpawnCount);

        world.ToolsOverride = new ProjectPrerequisiteReport(null, ProjectPrerequisiteState.Ready, [], [], "linux", "2026-01-01T00:00:00.000Z");
        Assert.Equal(200, (await world.Send("POST", "/api/orchestrator/prerequisites/check", """{"projectId":"alpha"}""")).StatusCode);
        var resumed = await world.Send("POST", "/api/orchestrator/resume", JsonSerializer.Serialize(new { projectId = "alpha", megaTaskId }));
        Assert.Equal(200, resumed.StatusCode);
        Assert.True(world.SpawnCount > afterApprove);
    }

    [Fact]
    public async Task Orchestrator_start_enters_grill_then_creates_phase2_task_and_ticks()
    {
        using var world = new World { UseDiskPlan = true };
        world.WriteNotebook();
        var version = JsonNode.Parse((await world.Send("GET", "/api/plan")).Body)!["version"]!.GetValue<string>();

        var stale = await world.Send("POST", "/api/orchestrator/start", """{"version":"stale","projectId":"alpha"}""");
        Assert.Equal(409, stale.StatusCode);

        await world.Send("POST", "/api/orchestrator/grill", """{"propose":true,"kind":"me"}""");

        var grillPhase = await world.Send("POST", "/api/orchestrator/start", JsonSerializer.Serialize(new { version, projectId = "alpha", timing = "discretion" }));
        Assert.True(grillPhase.StatusCode == 200, $"Expected 200 but got {grillPhase.StatusCode}: {grillPhase.Body}");
        var grillJson = JsonNode.Parse(grillPhase.Body)!.AsObject();
        Assert.Equal("grill", grillJson["phase"]!.GetValue<string>());
        Assert.True(grillJson["ok"]!.GetValue<bool>());
        version = grillJson["version"]!.GetValue<string>();
        Assert.NotEmpty(grillJson["plan"]!["projects"]![0]!["revisions"]!.AsArray()[^1]!["open"]!.AsArray());

        // Second start proceeds to plan phase and creates a Phase 2 task.
        var planPhase = await world.Send("POST", "/api/orchestrator/start", JsonSerializer.Serialize(new { version, projectId = "alpha" }));
        Assert.Equal(201, planPhase.StatusCode);
        var planJson = JsonNode.Parse(planPhase.Body)!.AsObject();
        Assert.Equal("plan", planJson["phase"]!.GetValue<string>());
        var tasks = planJson["plan"]!["projects"]![0]!["tasks"]!.AsArray();
        Assert.Single(tasks);
        var firstTaskId = tasks[0]!["id"]!.GetValue<string>();
        Assert.StartsWith("task-", firstTaskId, StringComparison.Ordinal);
        Assert.Equal(2, tasks[0]!["executionVersion"]!.GetValue<int>());
        Assert.NotNull(planJson["snapshot"]);

        // Starting again with grillPropose disabled supersedes the running Phase 2 task (clearJob) and creates a replacement task.
        await world.Send("POST", "/api/orchestrator/grill", """{"propose":false}""");
        version = planJson["version"]!.GetValue<string>();
        var restarted = await world.Send("POST", "/api/orchestrator/start", JsonSerializer.Serialize(new { version, projectId = "alpha" }));
        Assert.Equal(201, restarted.StatusCode);
        var nextTasks = JsonNode.Parse(restarted.Body)!["plan"]!["projects"]![0]!["tasks"]!.AsArray();
        Assert.Equal(2, nextTasks.Count);
        Assert.Equal("superseded", nextTasks[0]!["status"]!.GetValue<string>());
        Assert.Equal("running", nextTasks[1]!["status"]!.GetValue<string>());
        Assert.NotEqual(firstTaskId, nextTasks[1]!["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task Prs_get_handles_missing_project_missing_folder_and_panel_params()
    {
        using var world = new World();
        world.WriteNotebook();

        var missing = await world.Send("GET", "/api/prs?projectId=unknown");
        Assert.Equal(404, missing.StatusCode);
        Assert.Contains("Project not found.", missing.Body, StringComparison.Ordinal);

        var noFolderPlan = new JsonObject
        {
            ["schema"] = 2,
            ["projects"] = new JsonArray(new JsonObject
            {
                ["schema"] = 1,
                ["project"] = new JsonObject { ["id"] = "empty", ["name"] = "Empty" },
                ["revisions"] = new JsonArray(new JsonObject
                {
                    ["id"] = 1, ["mode"] = "manual", ["title"] = "T",
                    ["createdAt"] = "2026-01-01T00:00:00.000Z", ["direction"] = "D",
                    ["state"] = "open", ["closed"] = new JsonArray(), ["open"] = new JsonArray()
                }),
                ["tasks"] = new JsonArray()
            })
        };
        await File.WriteAllTextAsync(world.PlanFile, noFolderPlan.ToJsonString());
        var noFolder = await world.Send("GET", "/api/prs?projectId=empty");
        Assert.Equal(200, noFolder.StatusCode);
        var noFolderJson = JsonNode.Parse(noFolder.Body)!.AsObject();
        Assert.False(noFolderJson["ok"]!.GetValue<bool>());
        Assert.Equal("This project has no folder yet. Set it in Settings.", noFolderJson["reason"]!.GetValue<string>());

        world.WriteNotebook();
        var calls = new List<string[]>();
        EngineRoutes.PullCommand.Value = (_, _, args) =>
        {
            calls.Add(args);
            if (args[0] == "run") return Task.FromResult(new PrCommandResult(0, "[]", ""));
            var stateArg = args[3];
            var rows = stateArg == "open"
                ? """[{"number":7,"title":"Fix bugs","headRefName":"feat/bugs","state":"OPEN","createdAt":"2026-01-01T00:00:00Z","updatedAt":"2026-01-01T01:00:00Z","mergeable":"MERGEABLE","statusCheckRollup":[],"url":"https://github.com/o/r/pull/7","author":{"login":"u"},"body":"Opened by Planwharf"}]"""
                : "[]";
            return Task.FromResult(new PrCommandResult(0, rows, ""));
        };
        try
        {
            var reply = await world.Send("GET", "/api/prs?projectId=alpha&state=open&author=planwharf&offset=0");
            Assert.Equal(200, reply.StatusCode);
            var json = JsonNode.Parse(reply.Body)!.AsObject();
            Assert.True(json["ok"]!.GetValue<bool>());
            Assert.Equal("open", json["state"]!.GetValue<string>());
            Assert.Equal("planwharf", json["author"]!.GetValue<string>());
            var items = json["items"]!.AsArray();
            Assert.Single(items);
            Assert.Equal(7, items[0]!["number"]!.GetValue<int>());
            Assert.Equal(4, calls.Count);
        }
        finally { EngineRoutes.PullCommand.Value = null; }
    }

    [Fact]
    public async Task Pr_fix_and_stop_validate_and_return_200_or_409()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var world = new World
        {
            RunCommandOverride = async (_, _, _) =>
            {
                await gate.Task;
                return new JsonObject { ["status"] = 1, ["stdout"] = "", ["stderr"] = "stopped" };
            }
        };
        world.WriteNotebook();

        var badStop = await world.Send("POST", "/api/prs/fix/stop", """{"projectId":"alpha","number":1.5}""");
        Assert.Equal(400, badStop.StatusCode);
        Assert.Contains("Project and pull request number required.", badStop.Body, StringComparison.Ordinal);

        var noRunningStop = await world.Send("POST", "/api/prs/fix/stop", """{"projectId":"alpha","number":9}""");
        Assert.Equal(409, noRunningStop.StatusCode);

        var badFix = await world.Send("POST", "/api/prs/fix", """{"projectId":"alpha","number":1.5}""");
        Assert.Equal(409, badFix.StatusCode);
        Assert.False(JsonNode.Parse(badFix.Body)!["ok"]!.GetValue<bool>());

        var started = await world.Send("POST", "/api/prs/fix", """{"projectId":"alpha","number":12}""");
        Assert.Equal(200, started.StatusCode);
        Assert.True(JsonNode.Parse(started.Body)!["started"]!.GetValue<bool>());

        var stopped = await world.Send("POST", "/api/prs/fix/stop", """{"projectId":"alpha","number":12}""");
        Assert.Equal(200, stopped.StatusCode);
        Assert.True(JsonNode.Parse(stopped.Body)!["ok"]!.GetValue<bool>());

        gate.TrySetResult();
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            var ctx = world.Orchestrator.PullRequestContext("alpha");
            if ((ctx["fixing"] as JsonArray)?.Count == 0) break;
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task Repository_commit_route_dispatches_through_engine_routes()
    {
        using var world = new World();
        world.WriteNotebook();
        var missing = await world.Send("POST", "/api/repository/commit", """{"projectId":"alpha","message":""}""");
        Assert.Equal(400, missing.StatusCode);
        Assert.Contains("Write a commit message.", missing.Body, StringComparison.Ordinal);

        EngineRoutes.CommitGitCommand.Value = (args, _) => Task.FromResult(args[0] switch
        {
            "rev-parse" when args[1] == "--is-inside-work-tree" => new ProcessResult(0, "true\n", ""),
            "rev-parse" when args[1] == "--abbrev-ref" => new ProcessResult(0, "topic\n", ""),
            "config" => new ProcessResult(0, "Captain\n", ""),
            "status" => new ProcessResult(0, " M file.txt\n", ""),
            "add" => new ProcessResult(0, "", ""),
            "commit" => new ProcessResult(0, "", ""),
            "rev-parse" when args[1] == "--short" => new ProcessResult(0, "def5678\n", ""),
            _ => new ProcessResult(1, "", "unexpected")
        });
        try
        {
            var committed = await world.Send("POST", "/api/repository/commit", """{"projectId":"alpha","message":"Commit via dispatch","push":false}""");
            Assert.Equal(200, committed.StatusCode);
            var json = JsonNode.Parse(committed.Body)!.AsObject();
            Assert.True(json["ok"]!.GetValue<bool>());
            Assert.Equal("def5678", json["commit"]!.GetValue<string>());
            Assert.Equal("topic", json["branch"]!.GetValue<string>());
            Assert.False(json["pushed"]!.GetValue<bool>());
        }
        finally { EngineRoutes.CommitGitCommand.Value = null; }
    }

    [Fact]
    public async Task Open_and_skills_open_validate_and_invoke_os_open_seam()
    {
        using var world = new World();
        var notebook = new JsonObject
        {
            ["schema"] = 2,
            ["projects"] = new JsonArray(
                new JsonObject
                {
                    ["schema"] = 1,
                    ["project"] = new JsonObject
                    {
                        ["id"] = "alpha",
                        ["name"] = "Alpha",
                        ["folder"] = world.Dir,
                        ["github"] = "https://github.com/owner/repo"
                    },
                    ["revisions"] = new JsonArray(new JsonObject
                    {
                        ["id"] = 1, ["mode"] = "manual", ["title"] = "T",
                        ["createdAt"] = "2026-01-01T00:00:00.000Z", ["direction"] = "D",
                        ["state"] = "open", ["closed"] = new JsonArray(), ["open"] = new JsonArray()
                    }),
                    ["tasks"] = new JsonArray()
                },
                new JsonObject
                {
                    ["schema"] = 1,
                    ["project"] = new JsonObject { ["id"] = "empty", ["name"] = "Empty" },
                    ["revisions"] = new JsonArray(new JsonObject
                    {
                        ["id"] = 1, ["mode"] = "manual", ["title"] = "T",
                        ["createdAt"] = "2026-01-01T00:00:00.000Z", ["direction"] = "D",
                        ["state"] = "open", ["closed"] = new JsonArray(), ["open"] = new JsonArray()
                    }),
                    ["tasks"] = new JsonArray()
                },
                new JsonObject
                {
                    ["schema"] = 1,
                    ["project"] = new JsonObject
                    {
                        ["id"] = "broken",
                        ["name"] = "Broken",
                        ["folder"] = Path.Combine(world.Dir, "missing-folder"),
                        ["github"] = "https://github.com/owner/repo"
                    },
                    ["revisions"] = new JsonArray(new JsonObject
                    {
                        ["id"] = 1, ["mode"] = "manual", ["title"] = "T",
                        ["createdAt"] = "2026-01-01T00:00:00.000Z", ["direction"] = "D",
                        ["state"] = "open", ["closed"] = new JsonArray(), ["open"] = new JsonArray()
                    }),
                    ["tasks"] = new JsonArray()
                })
        };
        await File.WriteAllTextAsync(world.PlanFile, notebook.ToJsonString());

        var badTarget = await world.Send("POST", "/api/open", """{"projectId":"alpha","target":"ftp"}""");
        Assert.Equal(400, badTarget.StatusCode);
        Assert.Contains("Invalid data.", badTarget.Body, StringComparison.Ordinal);

        var missingProj = await world.Send("POST", "/api/open", """{"projectId":"missing","target":"folder"}""");
        Assert.Equal(400, missingProj.StatusCode);
        Assert.Contains("Project not found.", missingProj.Body, StringComparison.Ordinal);

        var noFolder = await world.Send("POST", "/api/open", """{"projectId":"empty","target":"folder"}""");
        Assert.Equal(400, noFolder.StatusCode);
        Assert.Contains("No folder for this project.", noFolder.Body, StringComparison.Ordinal);

        var missingFolder = await world.Send("POST", "/api/open", """{"projectId":"broken","target":"folder"}""");
        Assert.Equal(400, missingFolder.StatusCode);
        Assert.Contains("Folder not found.", missingFolder.Body, StringComparison.Ordinal);

        var noGithub = await world.Send("POST", "/api/open", """{"projectId":"empty","target":"github"}""");
        Assert.Equal(400, noGithub.StatusCode);
        Assert.Contains("No GitHub for this project.", noGithub.Body, StringComparison.Ordinal);

        var opened = new List<(string Kind, string Target)>();
        Directory.CreateDirectory(Path.Combine(world.Dir, ".codex"));
        EngineRoutes.OpenTarget.Value = (kind, target) => opened.Add((kind, target));
        EngineRoutes.SkillsHome.Value = world.Dir;
        try
        {
            var openFolder = await world.Send("POST", "/api/open", """{"projectId":"alpha","target":"folder"}""");
            Assert.Equal(200, openFolder.StatusCode);
            Assert.True(JsonNode.Parse(openFolder.Body)!["ok"]!.GetValue<bool>());

            var openGithub = await world.Send("POST", "/api/open", """{"projectId":"alpha","target":"github"}""");
            Assert.Equal(200, openGithub.StatusCode);
            Assert.True(JsonNode.Parse(openGithub.Body)!["ok"]!.GetValue<bool>());

            var missingSkill = await world.Send("POST", "/api/skills/open", """{"cli":"claude","what":"settings"}""");
            Assert.Equal(404, missingSkill.StatusCode);
            Assert.Contains("Nothing to open there.", missingSkill.Body, StringComparison.Ordinal);

            var openSkills = await world.Send("POST", "/api/skills/open", """{"cli":"claude","what":"skills"}""");
            Assert.Equal(200, openSkills.StatusCode);
            var skillsJson = JsonNode.Parse(openSkills.Body)!.AsObject();
            Assert.True(skillsJson["ok"]!.GetValue<bool>());
            Assert.True(Directory.Exists(skillsJson["path"]!.GetValue<string>()));

            var openInst = await world.Send("POST", "/api/skills/open", """{"cli":"codex","what":"instructions"}""");
            Assert.Equal(200, openInst.StatusCode);
            var instJson = JsonNode.Parse(openInst.Body)!.AsObject();
            Assert.True(File.Exists(instJson["path"]!.GetValue<string>()));

            Assert.Equal(4, opened.Count);
            Assert.Equal(("folder", world.Dir), opened[0]);
            Assert.Equal(("url", "https://github.com/owner/repo"), opened[1]);
            Assert.Equal("folder", opened[2].Kind);
            Assert.Equal("text", opened[3].Kind);
        }
        finally
        {
            EngineRoutes.OpenTarget.Value = null;
            EngineRoutes.SkillsHome.Value = null;
        }
    }

    [Fact]
    public async Task App_info_heartbeat_quit_and_windows_follow_app_side_contract()
    {
        using var world = new World { AppVersion = "v1.2.3" };
        var app = await world.Send("GET", "/api/app");
        Assert.Equal(200, app.StatusCode);
        var appJson = JsonNode.Parse(app.Body)!.AsObject();
        Assert.Equal("v1.2.3", appJson["version"]!.GetValue<string>());
        Assert.Equal(Path.GetFullPath(world.PlanFile), appJson["planFile"]!.GetValue<string>());
        Assert.Equal(Path.GetFullPath(world.AttemptsFolder), appJson["attemptsDir"]!.GetValue<string>());
        Assert.Equal(Environment.ProcessId, appJson["pid"]!.GetValue<int>());
        Assert.Empty(appJson["views"]!.AsObject());

        var badHeartbeat = await world.Send("POST", "/api/app/heartbeat", """{"view":"other","id":"1"}""");
        Assert.Equal(400, badHeartbeat.StatusCode);
        Assert.Contains("Invalid view.", badHeartbeat.Body, StringComparison.Ordinal);

        var longId = new string('x', 101);
        var tooLong = await world.Send("POST", "/api/app/heartbeat", JsonSerializer.Serialize(new { view = "planwharf", id = longId }));
        Assert.Equal(400, tooLong.StatusCode);

        var heartbeat = await world.Send("POST", "/api/app/heartbeat", """{"view":"orchestrator","id":"win-1","closed":false}""");
        Assert.Equal(200, heartbeat.StatusCode);
        var hbJson = JsonNode.Parse(heartbeat.Body)!.AsObject();
        Assert.Empty(hbJson["views"]!.AsObject());
        Assert.False(hbJson["focus"]!.GetValue<bool>());

        var noQuit = await world.Send("POST", "/api/app/quit");
        Assert.Equal(409, noQuit.StatusCode);
        Assert.Contains("Quit this server with Ctrl+C.", noQuit.Body, StringComparison.Ordinal);

        var badWatchWindow = await world.Send("POST", "/api/orchestrator/window", """{"extra":1}""");
        Assert.Equal(400, badWatchWindow.StatusCode);
        Assert.Contains("Invalid data.", badWatchWindow.Body, StringComparison.Ordinal);

        var defaultPlanWin = await world.Send("POST", "/api/planwharf/window");
        Assert.Equal(200, defaultPlanWin.StatusCode);
        var defaultPlanJson = JsonNode.Parse(defaultPlanWin.Body)!.AsObject();
        Assert.True(defaultPlanJson["ok"]!.GetValue<bool>());
        Assert.Null(defaultPlanJson["url"]);
        Assert.False(defaultPlanJson["opened"]!.GetValue<bool>());

        var quitCalls = 0;
        var windowViews = new List<string>();
        EngineRoutes.QuitApp.Value = () => quitCalls++;
        EngineRoutes.OpenWindow.Value = view => { windowViews.Add(view); return true; };
        try
        {
            var quit = await world.Send("POST", "/api/app/quit");
            Assert.Equal(200, quit.StatusCode);
            Assert.True(JsonNode.Parse(quit.Body)!["ok"]!.GetValue<bool>());
            Assert.Equal(1, quitCalls);

            var planWin = await world.Send("POST", "/api/planwharf/window");
            Assert.True(JsonNode.Parse(planWin.Body)!["opened"]!.GetValue<bool>());
            var watchWin = await world.Send("POST", "/api/orchestrator/window", "{}");
            Assert.True(JsonNode.Parse(watchWin.Body)!["opened"]!.GetValue<bool>());
            Assert.Equal(new[] { "planwharf", "orchestrator" }, windowViews);

            EngineRoutes.OpenWindow.Value = _ => throw new InvalidOperationException("boom");
            var failedWatchWin = await world.Send("POST", "/api/orchestrator/window", "{}");
            Assert.Equal(200, failedWatchWin.StatusCode);
            Assert.False(JsonNode.Parse(failedWatchWin.Body)!["opened"]!.GetValue<bool>());
        }
        finally
        {
            EngineRoutes.QuitApp.Value = null;
            EngineRoutes.OpenWindow.Value = null;
        }
    }

    [Fact]
    public async Task App_updates_tracks_state_computes_active_tasks_and_requires_confirmation()
    {
        var appRoot = Path.Combine(Path.GetTempPath(), "pw-updates-app-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(appRoot);
        await File.WriteAllTextAsync(Path.Combine(appRoot, ".planwharf-update-result.json"), """{"ok":false,"error":"prior error"}""");
        using var world = new World { AppVersion = "v1.0.0", AppRoot = appRoot };
        world.WriteNotebook(running: true);
        world.Orchestrator.Store["researches"] = new JsonArray(
            new JsonObject { ["id"] = "r1", ["projectId"] = "alpha", ["status"] = "watching" },
            new JsonObject { ["id"] = "r2", ["projectId"] = "alpha", ["status"] = "complete" });

        try
        {
            var initial = await world.Send("GET", "/api/app/updates");
            Assert.Equal(200, initial.StatusCode);
            var initialJson = JsonNode.Parse(initial.Body)!.AsObject();
            Assert.Equal("unchecked", initialJson["state"]!.GetValue<string>());
            Assert.Equal(2, initialJson["activeTasks"]!.GetValue<int>());
            Assert.Equal("prior error", initialJson["lastUpdateError"]!.GetValue<string>());

            var badCheck = await world.Send("POST", "/api/app/updates/check", """{"extra":1}""");
            Assert.Equal(400, badCheck.StatusCode);
            Assert.Contains("Invalid update check.", badCheck.Body, StringComparison.Ordinal);

            EngineRoutes.UpdateCheck.Value = _ => Task.FromResult<NativeRelease?>(
                new NativeRelease("v1.1.0", "https://github.com/benitz94/Planwharf/releases/tag/v1.1.0", "asset.zip", "https://github.com/benitz94/Planwharf/releases/download/v1.1.0/asset.zip", new string('0', 64)));
            var checkedReply = await world.Send("POST", "/api/app/updates/check", "{}");
            Assert.Equal(200, checkedReply.StatusCode);
            var checkedJson = JsonNode.Parse(checkedReply.Body)!.AsObject();
            Assert.Equal("available", checkedJson["state"]!.GetValue<string>());
            Assert.Equal("v1.0.0", checkedJson["currentVersion"]!.GetValue<string>());
            Assert.Equal("v1.1.0", checkedJson["latestVersion"]!.GetValue<string>());
            Assert.True(checkedJson["available"]!.GetValue<bool>());
            Assert.Equal(2, checkedJson["activeTasks"]!.GetValue<int>());

            EngineRoutes.UpdateCheck.Value = _ => Task.FromResult<NativeRelease?>(
                new NativeRelease("v1.0.0", "https://github.com/benitz94/Planwharf/releases/tag/v1.0.0", "asset.zip", "https://github.com/benitz94/Planwharf/releases/download/v1.0.0/asset.zip", new string('0', 64)));
            var upToDate = await world.Send("POST", "/api/app/updates/check", "{}");
            var upToDateJson = JsonNode.Parse(upToDate.Body)!.AsObject();
            Assert.Equal("current", upToDateJson["state"]!.GetValue<string>());
            Assert.False(upToDateJson["available"]!.GetValue<bool>());

            var badInstall = await world.Send("POST", "/api/app/updates/install", """{"confirmRunning":"yes"}""");
            Assert.Equal(400, badInstall.StatusCode);
            Assert.Contains("Invalid update request.", badInstall.Body, StringComparison.Ordinal);

            // As app-updates.cjs: nothing installable (the native app installs through NativeUpdater), so the
            // install is refused before running work is counted, with or without confirmRunning.
            var needsConfirm = await world.Send("POST", "/api/app/updates/install", "{}");
            Assert.Equal(500, needsConfirm.StatusCode);
            Assert.DoesNotContain("requiresConfirmation", needsConfirm.Body, StringComparison.Ordinal);

            var confirmed = await world.Send("POST", "/api/app/updates/install", """{"confirmRunning":true}""");
            Assert.Equal(500, confirmed.StatusCode);

            EngineRoutes.UpdateCheck.Value = _ => Task.FromException<NativeRelease?>(new InvalidOperationException("offline"));
            var errReply = await world.Send("POST", "/api/app/updates/check", "{}");
            Assert.Equal(200, errReply.StatusCode);
            var errJson = JsonNode.Parse(errReply.Body)!.AsObject();
            Assert.Equal("error", errJson["state"]!.GetValue<string>());
            Assert.Equal("offline", errJson["reason"]!.GetValue<string>());
        }
        finally
        {
            EngineRoutes.UpdateCheck.Value = null;
            try { Directory.Delete(appRoot, true); } catch { }
        }
    }

    [Fact]
    public async Task Static_and_redirect_routes_serve_assets_from_app_root_or_404()
    {
        using var world = new World();
        Assert.Equal(404, (await world.Send("GET", "/")).StatusCode);
        Assert.Equal(404, (await world.Send("GET", "/chat.css")).StatusCode);

        foreach (var redirect in new[] { "/advanced", "/index.html", "/orchestrator.html", "/?watch=1", "/?view", "/?window=" })
        {
            var res = await world.Send("GET", redirect);
            Assert.Equal(302, res.StatusCode);
            Assert.Equal("/", res.Headers!["Location"]);
        }

        var appRoot = Path.Combine(world.Dir, "app");
        Directory.CreateDirectory(appRoot);
        File.WriteAllText(Path.Combine(appRoot, "chat.html"), "<html>chat</html>");
        File.WriteAllText(Path.Combine(appRoot, "chat.css"), "body{}");
        File.WriteAllText(Path.Combine(appRoot, "chat-ui.js"), "console.log(1);");
        File.WriteAllText(Path.Combine(appRoot, "work-summary.js"), "console.log(2);");
        File.WriteAllText(Path.Combine(appRoot, "icon.svg"), "<svg/>");
        File.WriteAllText(Path.Combine(appRoot, "ship.svg"), "<svg id='ship'/>");
        world.AppRoot = appRoot;

        foreach (var (path, body, mime) in new[]
        {
            ("/", "<html>chat</html>", "text/html"),
            ("/chat.css", "body{}", "text/css"),
            ("/chat-ui.js", "console.log(1);", "text/javascript"),
            ("/work-summary.js", "console.log(2);", "text/javascript"),
            ("/icon.svg", "<svg/>", "image/svg+xml"),
            ("/ship.svg", "<svg id='ship'/>", "image/svg+xml")
        })
        {
            var reply = await world.Send("GET", path);
            Assert.Equal(200, reply.StatusCode);
            Assert.Equal(body, reply.Body);
            Assert.Equal(mime + "; charset=utf-8", reply.Headers!["Content-Type"]);
            Assert.Equal("no-store", reply.Headers["Cache-Control"]);
        }
    }

    [Fact]
    public async Task App_updates_check_coalesces_concurrent_calls_handles_cancellation_and_installs_with_zero_active_tasks()
    {
        var appRoot = Path.Combine(Path.GetTempPath(), "pw-updates-conc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(appRoot);
        using var world = new World { AppVersion = "v1.0.0", AppRoot = appRoot };
        world.WriteNotebook(running: false);

        var releaseTcs = new TaskCompletionSource<NativeRelease?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var checkStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var checkCalls = 0;
        var asked = 0;

        try
        {
            EngineRoutes.UpdateCheck.Value = _ =>
            {
                Interlocked.Increment(ref checkCalls);
                checkStarted.TrySetResult();
                return releaseTcs.Task;
            };

            using var cancelledCaller = new CancellationTokenSource();
            var cancelledTask = world.Send("POST", "/api/app/updates/check", "{}", cancelledCaller.Token);
            var concurrentTasks = Enumerable.Range(0, 8)
                .Select(_ => Task.Run(() => { Interlocked.Increment(ref asked); return world.Send("POST", "/api/app/updates/check", "{}"); }))
                .ToArray();

            await checkStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            // Every caller must have joined the check before it ends: on a busy computer a late one started a second check.
            for (var i = 0; i < 500 && Volatile.Read(ref asked) < 8; i++) await Task.Delay(10);
            await Task.Delay(300);
            cancelledCaller.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelledTask);

            releaseTcs.SetResult(new NativeRelease(
                "v1.2.0",
                "https://github.com/benitz94/Planwharf/releases/tag/v1.2.0",
                "asset.zip",
                "https://github.com/benitz94/Planwharf/releases/download/v1.2.0/asset.zip",
                new string('0', 64)));

            var replies = await Task.WhenAll(concurrentTasks);
            Assert.Equal(1, Volatile.Read(ref checkCalls));
            foreach (var reply in replies)
            {
                Assert.Equal(200, reply.StatusCode);
                var body = JsonNode.Parse(reply.Body)!.AsObject();
                Assert.Equal("available", body["state"]!.GetValue<string>());
                Assert.Equal(0, body["activeTasks"]!.GetValue<int>());
            }

            // An available release is still not installable here: the native app installs through NativeUpdater.
            var install = await world.Send("POST", "/api/app/updates/install", "{}");
            Assert.Equal(500, install.StatusCode);
            Assert.DoesNotContain("requiresConfirmation", install.Body, StringComparison.Ordinal);
        }
        finally
        {
            EngineRoutes.UpdateCheck.Value = null;
            try { Directory.Delete(appRoot, true); } catch { }
        }
    }

    [Fact]
    public async Task Open_handles_missing_github_missing_folder_valid_url_and_missing_static_file_404()
    {
        var appRoot = Path.Combine(Path.GetTempPath(), "pw-static-miss-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(appRoot);
        File.WriteAllText(Path.Combine(appRoot, "chat.html"), "<html>ok</html>");
        using var world = new World { AppRoot = appRoot };
        (string Kind, string Target)? opened = null;
        EngineRoutes.OpenTarget.Value = (kind, target) => opened = (kind, target);

        try
        {
            world.WriteNotebook(running: false);

            var noGithub = await world.Send("POST", "/api/open", """{"projectId":"alpha","target":"github"}""");
            Assert.Equal(400, noGithub.StatusCode);
            Assert.Contains("No GitHub", noGithub.Body, StringComparison.Ordinal);

            var doc = JsonNode.Parse(File.ReadAllText(world.PlanFile))!.AsObject();
            doc["projects"]![0]!["project"]!["github"] = "https://github.com/owner/repo";
            doc["projects"]![0]!["project"]!["folder"] = Path.Combine(world.Dir, "missing-folder");
            File.WriteAllText(world.PlanFile, doc.ToJsonString());

            var validUrl = await world.Send("POST", "/api/open", """{"projectId":"alpha","target":"github"}""");
            Assert.Equal(200, validUrl.StatusCode);
            Assert.Equal(("url", "https://github.com/owner/repo"), opened);

            var badFolder = await world.Send("POST", "/api/open", """{"projectId":"alpha","target":"folder"}""");
            Assert.Equal(400, badFolder.StatusCode);

            Assert.Equal(200, (await world.Send("GET", "/")).StatusCode);
            Assert.Equal(404, (await world.Send("GET", "/work-summary.js")).StatusCode);
            Assert.Equal(404, (await world.Send("GET", "/unknown-file.txt")).StatusCode);
        }
        finally
        {
            EngineRoutes.OpenTarget.Value = null;
            try { Directory.Delete(appRoot, true); } catch { }
        }
    }

    [Fact]
    public async Task PhoneSnapshot_and_RunCommand_preserve_parity_and_share_PullCommand_and_override()
    {
        var snap = new OrchestratorStateSnapshot
        {
            Projects =
            [
                new ProjectSnapshot { Id = "split", Name = "Split" },
                new ProjectSnapshot { Id = "fits", Name = "Fits" },
                new ProjectSnapshot { Id = "plain", Name = "Plain" }
            ]
        };

        var withoutStore = CSharpEngineConnection.PhoneSnapshot(snap)!;
        Assert.All(withoutStore["projects"]!.AsArray().OfType<JsonObject>(), row =>
        {
            Assert.False(row.ContainsKey("goalSize"));
            Assert.False(row.ContainsKey("goalSplit"));
        });

        var store = new JsonObject
        {
            ["projects"] = new JsonObject
            {
                ["split"] = new JsonObject
                {
                    ["goalSize"] = new JsonObject { ["verdict"] = "too-big", ["goalId"] = "g-1" },
                    ["goalSplit"] = new JsonObject { ["stage"] = "built", ["chainAlert"] = new JsonObject { ["key"] = "k1", ["text"] = "msg", ["done"] = false } },
                    ["checkpoint"] = new JsonObject { ["id"] = "CP-1", ["reason"] = "blocked worker" }
                },
                ["fits"] = new JsonObject
                {
                    ["goalSize"] = new JsonObject { ["verdict"] = "fits", ["goalId"] = "g-2" }
                }
            }
        };

        var withStore = CSharpEngineConnection.PhoneSnapshot(snap, store)!;
        var rows = withStore["projects"]!.AsArray().OfType<JsonObject>().ToList();
        Assert.Equal("too-big", rows[0]["goalSize"]!["verdict"]!.GetValue<string>());
        Assert.Equal("msg", rows[0]["goalSplit"]!["chainAlert"]!["text"]!.GetValue<string>());
        Assert.Equal("blocked worker", rows[0]["checkpoint"]!["reason"]!.GetValue<string>());
        Assert.False(rows[1].ContainsKey("goalSize"));
        Assert.False(rows[1].ContainsKey("goalSplit"));
        Assert.False(rows[2].ContainsKey("goalSize"));
        Assert.False(rows[2].ContainsKey("goalSplit"));

        var root = Path.Combine(Path.GetTempPath(), "pw-runcmd-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var appRoot = Path.Combine(root, "app");
            Directory.CreateDirectory(Path.Combine(appRoot, "fixtures"));
            File.WriteAllText(Path.Combine(appRoot, "models.json"), """{"schema":3,"providers":[]}""");
            File.WriteAllText(Path.Combine(appRoot, "fixtures", "starter-notebook.json"), """{"schema":2,"projects":[]}""");
            var pullCalls = 0;
            var overrideCalls = 0;
            EngineRoutes.PullCommand.Value = (_, _, _) =>
            {
                pullCalls++;
                return Task.FromResult(new PrCommandResult(0, """[{"headRefName":"b1","state":"OPEN"}]""", ""));
            };
            await using var engine = new CSharpEngineConnection(Path.Combine(root, "data"))
            {
                AppRootOverride = appRoot,
                RefreshModelsOverride = false,
                MonitorIntervalMs = 0
            };
            await engine.StartAsync("test", TimeSpan.FromSeconds(5));
            await engine.WaitStartupAsync(waitModels: true, waitLegacy: true);

            var viaPull = await engine.Orchestrator.Options.RunCommand!("gh", ["pr", "list"], new JsonObject { ["cwd"] = root });
            Assert.Equal(0, viaPull["status"]!.GetValue<int>());
            Assert.Equal(1, pullCalls);

            engine.RunCommandOverride = (_, _, _) =>
            {
                overrideCalls++;
                return Task.FromResult(new JsonObject { ["status"] = 0, ["stdout"] = "[]", ["stderr"] = "" });
            };
            var viaOverride = await engine.Orchestrator.Options.RunCommand!("gh", ["pr", "list"], new JsonObject { ["cwd"] = root });
            Assert.Equal(0, viaOverride["status"]!.GetValue<int>());
            Assert.Equal(1, overrideCalls);
            Assert.Equal(1, pullCalls);
        }
        finally
        {
            EngineRoutes.PullCommand.Value = null;
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public async Task Split_goal_continuation_end_to_end_via_CSharpEngineConnection_monitor_phone_alerts_and_routes()
    {
        var root = Path.Combine(Path.GetTempPath(), "pw-74d-e2e-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var dataDir = Path.Combine(root, "data");
            var attemptsDir = Path.Combine(dataDir, ".attempts-plan");
            var appRoot = Path.Combine(root, "app");
            var remoteDir = Path.Combine(root, "remote.git");
            var splitRepo = Path.Combine(root, "split-repo");
            var plainRepo = Path.Combine(root, "plain-repo");
            Directory.CreateDirectory(Path.Combine(appRoot, "fixtures"));
            Directory.CreateDirectory(remoteDir);
            Directory.CreateDirectory(splitRepo);
            Directory.CreateDirectory(plainRepo);

            RunGit(root, "init", "--bare", remoteDir);
            RunGit(remoteDir, "symbolic-ref", "HEAD", "refs/heads/main");
            RunGit(splitRepo, "init", "--initial-branch=main");
            RunGit(splitRepo, "config", "user.name", "Planwharf Test");
            RunGit(splitRepo, "config", "user.email", "test@example.invalid");
            File.WriteAllText(Path.Combine(splitRepo, "README.md"), "split repo\n");
            RunGit(splitRepo, "add", "README.md");
            RunGit(splitRepo, "commit", "-m", "initial commit");
            RunGit(splitRepo, "remote", "add", "origin", remoteDir);
            RunGit(splitRepo, "push", "-u", "origin", "main");

            File.WriteAllText(Path.Combine(plainRepo, "README.md"), "plain repo\n");

            var modelsCatalog = new JsonObject
            {
                ["schema"] = 3,
                ["providers"] = new JsonArray(
                    new JsonObject
                    {
                        ["id"] = "codex",
                        ["label"] = "ChatGPT",
                        ["adapter"] = "codex",
                        ["enabled"] = true,
                        ["quotaPoolId"] = "ChatGPT",
                        ["models"] = new JsonArray(
                            new JsonObject
                            {
                                ["id"] = "luna", ["label"] = "GPT-5.6 Luna", ["cli"] = "gpt-5.6-luna",
                                ["provider"] = "codex", ["providerId"] = "codex", ["plan"] = "ChatGPT",
                                ["kind"] = "local", ["cost"] = 1, ["limit"] = 200,
                                ["enabled"] = true, ["available"] = true,
                                ["orchestratorEligible"] = true, ["workerEligible"] = true,
                                ["capabilities"] = new JsonObject { ["canOrchestrate"] = true, ["canCode"] = true, ["canUseTools"] = true, ["canResearch"] = true }
                            },
                            new JsonObject
                            {
                                ["id"] = "gpt-5.5", ["label"] = "GPT-5.5", ["cli"] = "gpt-5.5",
                                ["provider"] = "codex", ["providerId"] = "codex", ["plan"] = "ChatGPT",
                                ["kind"] = "default", ["cost"] = 2, ["limit"] = 100,
                                ["enabled"] = true, ["available"] = true,
                                ["orchestratorEligible"] = true, ["workerEligible"] = true,
                                ["capabilities"] = new JsonObject { ["canOrchestrate"] = true, ["canCode"] = true, ["canUseTools"] = true, ["canResearch"] = true }
                            })
                    })
            };
            File.WriteAllText(Path.Combine(appRoot, "models.json"), modelsCatalog.ToJsonString());

            var initialNotebook = new JsonObject
            {
                ["schema"] = 2,
                ["projects"] = new JsonArray(
                    new JsonObject
                    {
                        ["schema"] = 1,
                        ["project"] = new JsonObject { ["id"] = "split", ["name"] = "Split App", ["folder"] = splitRepo },
                        ["revisions"] = new JsonArray(new JsonObject
                        {
                            ["id"] = 1, ["mode"] = "manual", ["title"] = "Build split feature",
                            ["createdAt"] = "2026-12-11T00:00:00.000Z", ["direction"] = "Build the split feature",
                            ["state"] = "open", ["closed"] = new JsonArray(), ["open"] = new JsonArray()
                        }),
                        ["tasks"] = new JsonArray()
                    },
                    new JsonObject
                    {
                        ["schema"] = 1,
                        ["project"] = new JsonObject { ["id"] = "plain", ["name"] = "Plain App", ["folder"] = plainRepo },
                        ["revisions"] = new JsonArray(new JsonObject
                        {
                            ["id"] = 1, ["mode"] = "manual", ["title"] = "Small tweak",
                            ["createdAt"] = "2026-12-11T00:00:00.000Z", ["direction"] = "Small tweak",
                            ["state"] = "open", ["closed"] = new JsonArray(), ["open"] = new JsonArray()
                        }),
                        ["tasks"] = new JsonArray()
                    })
            };
            File.WriteAllText(Path.Combine(appRoot, "fixtures", "starter-notebook.json"), initialNotebook.ToJsonString());
            Directory.CreateDirectory(dataDir);
            File.WriteAllText(Path.Combine(dataDir, "plan.json"), initialNotebook.ToJsonString());

            Phone.SavePhoneSettings(attemptsDir, new JsonObject
            {
                ["ntfy"] = new JsonObject { ["enabled"] = true, ["topic"] = "pw-split-e2e", ["serverUrl"] = "https://ntfy.sh" },
                ["telegram"] = new JsonObject { ["enabled"] = true, ["pairedChatId"] = "777", ["pairedUsername"] = "captain" }
            }, newToken: "tg-token-123");

            var sentTelegram = new List<string>();
            var sentNtfy = new List<string>();
            var spawned = new List<(int Pid, JsonObject Info)>();
            var livePids = new HashSet<int>();
            var nextPid = 5000;
            var prState = "OPEN";
            var part1Branch = "";

            EngineRoutes.PullCommand.Value = (_, _, args) =>
            {
                if (args.Length >= 4 && args[0] == "pr" && args[1] == "list")
                {
                    var stateArg = args[3];
                    if (prState == "MERGED" && stateArg == "merged" && part1Branch.Length > 0)
                    {
                        return Task.FromResult(new PrCommandResult(0, new JsonArray(new JsonObject
                        {
                            ["headRefName"] = part1Branch,
                            ["state"] = "MERGED",
                            ["mergedAt"] = "2026-12-11T12:00:00.000Z"
                        }).ToJsonString(), ""));
                    }
                    if (prState == "OPEN" && stateArg == "open" && part1Branch.Length > 0)
                    {
                        return Task.FromResult(new PrCommandResult(0, new JsonArray(new JsonObject
                        {
                            ["headRefName"] = part1Branch,
                            ["state"] = "OPEN",
                            ["mergedAt"] = null
                        }).ToJsonString(), ""));
                    }
                    return Task.FromResult(new PrCommandResult(0, "[]", ""));
                }
                return Task.FromResult(new PrCommandResult(0, "[]", ""));
            };

            const string tooBigJson = """
                {
                  "verdict": "too-big",
                  "why": "Touches core and UI.",
                  "areas": 4,
                  "files": 22,
                  "steps": 11,
                  "cases": 0,
                  "parts": [
                    { "title": "Build core", "detail": "Build core logic.", "files": ["src/core.cs"], "dependsOn": [] },
                    { "title": "Add UI", "detail": "Add UI panel.", "files": ["src/ui.cs"], "dependsOn": [0] }
                  ]
                }
                """;

            await using var engine = new CSharpEngineConnection(dataDir)
            {
                AppRootOverride = appRoot,
                RefreshModelsOverride = false,
                MonitorIntervalMs = 0,
                FetchPlansOverride = _ => Task.FromResult(new JsonArray()),
                RepositoryInspectorOverride = (req, _) => Task.FromResult(new JsonObject
                {
                    ["checkedAt"] = "2026-12-11T00:00:00.000Z",
                    ["folder"] = req["folder"]?.DeepClone(),
                    ["error"] = null
                }),
                AskModelOverride = new SplitE2ELead(tooBigJson),
                SpawnWorkerOverride = info =>
                {
                    var pid = ++nextPid;
                    livePids.Add(pid);
                    spawned.Add((pid, (JsonObject)info.DeepClone()));
                    return new JsonObject { ["pid"] = pid };
                },
                IsProcessAliveOverride = pid => livePids.Contains(pid),
                KillWorkerOverride = pid => livePids.Remove(pid),
                PhoneFetchOverride = async (req, ct) =>
                {
                    var body = req.Content is null ? "" : await req.Content.ReadAsStringAsync(ct);
                    if (req.RequestUri!.AbsolutePath.Contains("sendMessage", StringComparison.Ordinal))
                        sentTelegram.Add(JsonNode.Parse(body)!["text"]!.GetValue<string>());
                    else if (req.RequestUri.Host == "ntfy.sh")
                        sentNtfy.Add(body);
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""{"ok":true,"result":{}}""", Encoding.UTF8, "application/json")
                    };
                }
            };

            await engine.StartAsync("v1.0.0", TimeSpan.FromSeconds(5));
            await engine.WaitStartupAsync(waitModels: true, waitLegacy: true);

            Assert.Equal(200, (await engine.SendAsync("POST", "/api/orchestrator/lead", """{"id":"luna"}""")).StatusCode);
            Assert.Equal(200, (await engine.SendAsync("POST", "/api/models/roles", """{"id":"luna","roles":{"orchestrator":true,"worker":true,"verifier":false}}""")).StatusCode);
            Assert.Equal(200, (await engine.SendAsync("POST", "/api/models/roles", """{"id":"gpt-5.5","roles":{"orchestrator":false,"worker":false,"verifier":true}}""")).StatusCode);
            Assert.Equal(200, (await engine.SendAsync("POST", "/api/orchestrator/grill", """{"propose":false,"kind":"me"}""")).StatusCode);

            var planVersion = JsonNode.Parse((await engine.SendAsync("GET", "/api/plan", null)).Body)!["version"]!.GetValue<string>();
            var startReply = await engine.SendAsync("POST", "/api/orchestrator/start",
                new JsonObject { ["version"] = planVersion, ["projectId"] = "split", ["timing"] = "discretion" }.ToJsonString());
            Assert.Equal(201, startReply.StatusCode);

            var proposedJson = JsonNode.Parse((await engine.SendAsync("GET", "/api/orchestrator", null)).Body)!;
            var splitProposalId = proposedJson["projects"]!.AsArray().OfType<JsonObject>()
                .Single(p => p["id"]?.GetValue<string>() == "split")["megaTaskId"]!.GetValue<string>();

            var approveReply = await engine.SendAsync("POST", "/api/orchestrator/approve",
                new JsonObject { ["projectId"] = "split", ["megaTaskId"] = splitProposalId }.ToJsonString());
            Assert.Equal(200, approveReply.StatusCode);

            part1Branch = RunGit(splitRepo, "branch", "--show-current");
            Assert.EndsWith("-part-1", part1Branch, StringComparison.Ordinal);
            Assert.Single(spawned);

            // Complete part 1 Build with a commit, then Verify.
            CompleteWorker(spawned[0].Info, commitDir: splitRepo, relativeFile: Path.Combine("src", "core.cs"), fileText: "class Core {}\n");
            livePids.Remove(spawned[0].Pid);
            await engine.MonitorTickAsync();
            await engine.WaitMonitorBackgroundAsync();

            Assert.Equal(2, spawned.Count);
            CompleteWorker(spawned[1].Info, commitDir: null, relativeFile: null, fileText: null);
            livePids.Remove(spawned[1].Pid);
            await engine.MonitorTickAsync();
            await engine.WaitMonitorBackgroundAsync();

            // Run one more monitor tick while PR is still OPEN: PhoneNotifier baseline is ready, part 2 does NOT start.
            await engine.MonitorTickAsync();
            await engine.WaitMonitorBackgroundAsync();
            sentTelegram.Clear();
            sentNtfy.Clear();

            var beforeSnap = JsonNode.Parse((await engine.SendAsync("GET", "/api/orchestrator?readOnly=1", null)).Body)!;
            var beforeSplit = beforeSnap["projects"]!.AsArray().OfType<JsonObject>().Single(p => p["id"]?.GetValue<string>() == "split");
            var beforePlain = beforeSnap["projects"]!.AsArray().OfType<JsonObject>().Single(p => p["id"]?.GetValue<string>() == "plain");
            Assert.Equal("built", beforeSplit["goalSplit"]!["stage"]!.GetValue<string>());
            Assert.Equal("built", beforeSplit["goalSize"]!["parts"]![0]!["status"]!.GetValue<string>());
            Assert.False(beforePlain.ContainsKey("goalSize"));
            Assert.False(beforePlain.ContainsKey("goalSplit"));
            Assert.Equal(2, spawned.Count);

            // Merge part 1 onto origin/main and flip fake gh to MERGED.
            RunGit(splitRepo, "push", "origin", "HEAD:main");
            prState = "MERGED";

            await engine.MonitorTickAsync();
            await engine.WaitMonitorBackgroundAsync();
            await engine.MonitorTickAsync();
            await engine.WaitMonitorBackgroundAsync();

            var afterSnap = JsonNode.Parse((await engine.SendAsync("GET", "/api/orchestrator?readOnly=1", null)).Body)!;
            var afterSplit = afterSnap["projects"]!.AsArray().OfType<JsonObject>().Single(p => p["id"]?.GetValue<string>() == "split");
            var afterPlain = afterSnap["projects"]!.AsArray().OfType<JsonObject>().Single(p => p["id"]?.GetValue<string>() == "plain");

            // Part 2 started on refreshed origin/main branch, leaving non-split project untouched.
            Assert.Equal(3, spawned.Count);
            var expectedMsg = "Part 1 of 2 was merged: Planwharf started part 2, Add UI.";
            Assert.Equal("proposed", afterSplit["goalSplit"]!["stage"]!.GetValue<string>());
            Assert.Equal(2, afterSplit["goalSplit"]!["partNumber"]!.GetValue<int>());
            Assert.Equal(expectedMsg, afterSplit["goalSplit"]!["chainAlert"]!["text"]!.GetValue<string>());
            Assert.Equal("merged", afterSplit["goalSize"]!["parts"]![0]!["status"]!.GetValue<string>());
            Assert.False(afterPlain.ContainsKey("goalSize"));
            Assert.False(afterPlain.ContainsKey("goalSplit"));
            Assert.Equal("idle", afterPlain["status"]!.GetValue<string>());
            Assert.Equal("Small tweak", afterPlain["goal"]!.GetValue<string>());

            var part2Branch = RunGit(splitRepo, "branch", "--show-current");
            Assert.EndsWith("-part-2", part2Branch, StringComparison.Ordinal);
            Assert.Equal(RunGit(splitRepo, "rev-parse", "origin/main"), RunGit(splitRepo, "rev-parse", "HEAD"));

            var viewSplit = ProjectViews.Split(afterSplit)!;
            Assert.Equal(["merged", "building"], viewSplit.Parts.Select(part => part.Status));
            Assert.False(viewSplit.CanDoWhole);

            // WorkAlerts emits the continuation alert once without a duplicate generic alert.
            var workAlerts = WorkAlerts.Decide(beforeSnap, afterSnap, new AlertOptions());
            var alert = Assert.Single(workAlerts);
            Assert.False(alert.Done);
            Assert.Equal(expectedMsg, alert.Message);
            Assert.Empty(WorkAlerts.Decide(afterSnap, afterSnap.DeepClone(), new AlertOptions()));

            // PhoneNotifier delivered Telegram + ntfy alerts once without duplicates on repeated ticks.
            Assert.Single(sentTelegram);
            Assert.Single(sentNtfy);
            Assert.Contains(expectedMsg, sentTelegram[0], StringComparison.Ordinal);
            Assert.Contains(expectedMsg, sentNtfy[0], StringComparison.Ordinal);

            await engine.MonitorTickAsync();
            await engine.WaitMonitorBackgroundAsync();
            Assert.Single(sentTelegram);
            Assert.Single(sentNtfy);
            Assert.Equal(3, spawned.Count);
        }
        finally
        {
            EngineRoutes.PullCommand.Value = null;
            try { Directory.Delete(root, true); } catch { }
        }
    }

    sealed class SplitE2ELead(string sizeReply) : OrchestratorLeadQuestions.ILeadModelAdapter
    {
        public ValueTask<OrchestratorLeadQuestions.LeadSpokenResponse> AskModelAsync(
            OrchestratorLeadQuestions.LeadAskInvocation invocation, CancellationToken cancellationToken = default)
        {
            var answer = (invocation.AskKey ?? "").StartsWith("size:", StringComparison.Ordinal) ? sizeReply : "ok";
            return ValueTask.FromResult(new OrchestratorLeadQuestions.LeadSpokenResponse(answer));
        }
    }

    static string RunGit(string workingDir, params string[] args)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("git did not start");
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit(10000);
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"git {string.Join(" ", args)} failed ({process.ExitCode}): {stderr}");
        return stdout.Trim();
    }

    static void CompleteWorker(JsonObject info, string? commitDir, string? relativeFile, string? fileText)
    {
        if (commitDir is not null && relativeFile is not null && fileText is not null)
        {
            var fullPath = Path.Combine(commitDir, relativeFile);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            File.WriteAllText(fullPath, fileText);
            RunGit(commitDir, "add", relativeFile.Replace('\\', '/'));
            RunGit(commitDir, "commit", "-m", "implement part");
        }
        var model = (JsonObject)info["worker"]!;
        var resultPath = info["structuredResultPath"]!.GetValue<string>();
        var exitPath = info["exitPath"]!.GetValue<string>();
        Directory.CreateDirectory(Path.GetDirectoryName(resultPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(exitPath)!);
        File.WriteAllText(resultPath, new JsonObject
        {
            ["resultId"] = info["resultId"]!.GetValue<string>(),
            ["attemptId"] = info["attemptId"]!.GetValue<string>(),
            ["subTaskId"] = info["subTaskId"]!.GetValue<string>(),
            ["megaTaskId"] = info["megaTaskId"]!.GetValue<string>(),
            ["status"] = "COMPLETE",
            ["summary"] = "Implemented and checked part.",
            ["filesChanged"] = relativeFile is null ? new JsonArray() : new JsonArray(relativeFile.Replace('\\', '/')),
            ["tests"] = new JsonArray(),
            ["blockers"] = new JsonArray(),
            ["nextAction"] = "Proceed"
        }.ToJsonString());
        File.WriteAllText(exitPath, new JsonObject
        {
            ["attemptId"] = info["attemptId"]!.GetValue<string>(),
            ["provider"] = model["provider"]!.GetValue<string>(),
            ["model"] = model["cli"]!.GetValue<string>(),
            ["exitCode"] = 0
        }.ToJsonString());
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
        public string? AppRoot { get; set; }
        public string? AppVersion { get; set; }
        public int NotPortedCalls { get; private set; }
        public ProviderModels.IProviderModelsInstance? ProviderModels => Models;
        public FakeModels? Models { get; set; }
        public bool ModelsChecking { get; set; }
        public bool RefreshModelsEnabled { get; set; }
        public bool UseDiskPlan { get; set; }
        public Func<string, JsonObject>? InspectFolderOverride { get; set; }
        // Job 75a: a fixed tool check result; null checks the fixture folder for real (it has no manifests).
        public ProjectPrerequisiteReport? ToolsOverride { get; set; }
        public Func<string, IReadOnlyList<string>, JsonObject?, Task<JsonObject>>? RunCommandOverride { get; set; }
        public List<(bool WaitModels, bool WaitLegacy)> WaitStartupCalls { get; } = [];
        public int SyncAccountsCalls { get; private set; }
        public int SpawnCount { get; private set; }

        public World(Func<OrchestratorLeadQuestions.TaskPreparationRequest, CancellationToken, ValueTask<JsonObject>>? prepareTask = null)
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
                ReadPlan = async ct => UseDiskPlan
                    ? ReadDiskNotebookPlan(await NotebookFile.ReadPlanAsync(PlanFile, ct: ct).ConfigureAwait(false))
                    : (_override ?? Plan()),
                Attempts = AttemptEngine.Create(AttemptsFolder),
                PrepareTask = prepareTask,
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
                InspectFolder = folder => InspectFolderOverride?.Invoke(folder)
                    ?? new JsonObject { ["git"] = false, ["dirty"] = new JsonArray(), ["fileCount"] = 0 },
                RunCommand = (folder, args, options) => RunCommandOverride is not null
                    ? RunCommandOverride(folder, args, options)
                    : Task.FromResult(new JsonObject { ["status"] = 1, ["stdout"] = "", ["stderr"] = "not configured" }),
                SpawnWorker = _ => { SpawnCount++; return new JsonObject { ["pid"] = 1 }; },
                IsProcessAlive = _ => false,
                KillWorker = _ => true,
                CheckPrerequisites = (folder, ct) => ToolsOverride is { } tools ? Task.FromResult(tools) : ProjectPrerequisites.CheckAsync(folder, null, ct)
            });
            Orchestrator.Store["orchestratorId"] = "fixture";
        }

        public Task WaitStartupAsync(bool waitModels, bool waitLegacy, CancellationToken ct = default)
        {
            WaitStartupCalls.Add((waitModels, waitLegacy));
            return Task.CompletedTask;
        }

        public Task SyncAccountsAsync(CancellationToken ct = default)
        {
            SyncAccountsCalls++;
            return Task.CompletedTask;
        }

        static NotebookPlan ReadDiskNotebookPlan(JsonNode node)
        {
            var root = node.AsObject();
            var list = root["schema"] is JsonValue s && s.TryGetValue<int>(out var n) && n == 2 && root["projects"] is JsonArray arr
                ? arr.OfType<JsonObject>()
                : [root];
            var projects = new List<NotebookProject>();
            foreach (var item in list)
            {
                var proj = item["project"] as JsonObject;
                var revisions = (item["revisions"] as JsonArray ?? []).OfType<JsonObject>().Select(r =>
                    new NotebookRevision(
                        r["direction"]?.GetValue<string>(),
                        r["state"]?.GetValue<string>() ?? "",
                        (r["open"] as JsonArray ?? []).OfType<JsonValue>().Select(v => v.GetValue<string>()).ToList(),
                        (r["closed"] as JsonArray ?? []).OfType<JsonValue>().Select(v => v.GetValue<string>()).ToList(),
                        r["id"]?.ToString(),
                        r["title"]?.GetValue<string>(),
                        r["mode"]?.GetValue<string>())).ToList();
                var tasks = (item["tasks"] as JsonArray ?? []).OfType<JsonObject>().Select(t =>
                    new NotebookTask(
                        t["id"]!.GetValue<string>(),
                        t["title"]!.GetValue<string>(),
                        t["detail"]?.GetValue<string>() ?? "",
                        t["status"]?.GetValue<string>() ?? "",
                        t["revision_id"]?.ToString(),
                        t["executionVersion"] is JsonValue ev && ev.TryGetValue<int>(out var ver) ? ver : 1,
                        Raw: (JsonObject)t.DeepClone())).ToList();
                projects.Add(new NotebookProject(
                    proj!["id"]!.GetValue<string>(),
                    proj["name"]!.GetValue<string>(),
                    proj["folder"]?.GetValue<string>(),
                    proj["github"]?.GetValue<string>(),
                    Revisions: revisions,
                    Tasks: tasks,
                    Raw: (JsonObject)item.DeepClone()));
            }
            return new NotebookPlan(projects, (JsonObject)root.DeepClone());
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

        public Task<EngineReply> Send(string method, string path, string? body = null, CancellationToken cancellationToken = default)
            => EngineRoutes.DispatchAsync(new EngineRequest(method, path, body), this, cancellationToken);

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
        {
            NotPortedCalls++;
            return new(501, "{\"error\":\"Not ported yet: " + method + " " + path + "\"}");
        }

        public void Dispose()
        {
            _gate.Dispose();
            try { Directory.Delete(Dir, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    sealed class FakeModels : ProviderModels.IProviderModelsInstance
    {
        public int RefreshCalls { get; private set; }
        public Task<JsonObject> RefreshAsync(bool force = false, string? providerId = null)
        {
            RefreshCalls++;
            return Task.FromResult(Snapshot());
        }
        public JsonObject Snapshot() => new() { ["status"] = "current", ["checking"] = false };
        public Task InvalidateAsync(string providerId) => Task.CompletedTask;
        public void ObserveScope(string? providerId = null) { }
    }
}
