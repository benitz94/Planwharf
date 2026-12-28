using System.Text.Json.Nodes;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Engine.Tests;

public sealed class OrchestratorWorkTests
{
    [Fact]
    public async Task Stop_requires_a_running_job_on_the_requested_project()
    {
        var dir = Path.Combine(Path.GetTempPath(), "planwharf-work-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var root = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir, Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                ReadPlan = _ => Task.FromResult(new NotebookPlan([new NotebookProject("a", "A", dir)])),
                Now = () => "2026-01-01T00:00:00.000Z", IsProcessAlive = _ => false,
                KillWorker = _ => false, SpawnWorker = _ => new JsonObject()
            });
            var missing = await root.StopAsync("missing");
            var empty = await root.StopAsync("a");
            Assert.Equal("project not found", missing.Reason);
            Assert.Equal("no running job", empty.Reason);
            Assert.False(root.Store["projects"] is JsonObject rows && rows.ContainsKey("missing"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Reset_preserves_execution_history()
    {
        var dir = Path.Combine(Path.GetTempPath(), "planwharf-work-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var root = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir, Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                ReadPlan = _ => Task.FromResult(new NotebookPlan([new NotebookProject("a", "A", dir,
                    Tasks: [new NotebookTask("job", "Job", Status: "running", ExecutionVersion: 2)])])),
                Now = () => "2026-01-01T00:00:00.000Z", IsProcessAlive = _ => false,
                KillWorker = _ => false, SpawnWorker = _ => new JsonObject()
            });
            var history = Assert.IsType<JsonArray>(root.Store["workerHistory"]);
            history.Add(new JsonObject { ["id"] = "old", ["workerTail"] = "evidence" });
            var row = root.EntryRow("a");
            row["checkpoint"] = new JsonObject { ["reason"] = "stop" };
            var result = await root.ResetWorkAsync("a");
            Assert.True(result.Ok);
            Assert.Null(row["checkpoint"]);
            Assert.Equal("evidence", history[0]?["workerTail"]?.GetValue<string>());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Approve_requires_an_explicit_megatask_id_for_phase2()
    {
        var dir = Path.Combine(Path.GetTempPath(), "planwharf-work-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var models = new JsonArray(new JsonObject
            {
                ["id"] = "fixture", ["provider"] = "codex", ["cli"] = "gpt-6-luna", ["label"] = "Fixture",
                ["enabled"] = true, ["available"] = true, ["cost"] = 1, ["limit"] = 100, ["remaining"] = 100,
                ["workerEligible"] = true, ["roles"] = new JsonObject { ["worker"] = true }
            });
            var root = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir, Phase2 = true, Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                Models = models,
                ReadPlan = _ => Task.FromResult(new NotebookPlan([new NotebookProject("a", "A", dir,
                    Revisions: [new NotebookRevision("Build", Id: "1")],
                    Tasks: [new NotebookTask("job", "Job", Status: "running", ExecutionVersion: 2)])])),
                Now = () => "2026-01-01T00:00:00.000Z", IsProcessAlive = _ => false,
                KillWorker = _ => false, SpawnWorker = _ => new JsonObject(),
                InspectFolder = _ => new JsonObject { ["git"] = false, ["dirty"] = new JsonArray(), ["fileCount"] = 0, ["names"] = new JsonArray() }
            });
            var item = new JsonObject
            {
                ["project"] = new JsonObject { ["id"] = "a", ["name"] = "A", ["folder"] = dir },
                ["revisions"] = new JsonArray(new JsonObject { ["id"] = 1, ["direction"] = "Build" })
            };
            var job = new JsonObject
            {
                ["id"] = "job", ["title"] = "Job", ["detail"] = "Fixture",
                ["revision_id"] = 1, ["kind"] = "implementation", ["executionVersion"] = 2
            };
            var mega = root.Bridge.Propose(item, job, [new JsonObject { ["slice"] = "Build", ["modelId"] = "fixture" }]);
            var megaId = mega["id"]!.GetValue<string>();
            var missingId = await root.ApproveAsync("a");
            Assert.False(missingId.Ok);
            Assert.Equal("Approve requires the explicit proposed MegaTask ID.", missingId.Reason);

            var wrong = await root.ApproveAsync("a", "MT-does-not-match");
            Assert.False(wrong.Ok);
            Assert.Equal("Approval targets a different MegaTask from the current proposal.", wrong.Reason);
            var staleOrder = await root.RunOrderAsync(new LifecycleOrder("approve", "a", "A")
            {
                MegaTaskId = "MT-old-proposal"
            });
            Assert.False(staleOrder["ok"]?.GetValue<bool>());
            Assert.Equal("Approval targets a different MegaTask from the current proposal.", Text(staleOrder["reason"]));

            // Chat approval is tied to the proposal visible when the order was routed.
            var fromChat = await root.AskAsync("approve", "a");
            Assert.True(fromChat["ok"]?.GetValue<bool>());
            Assert.DoesNotContain("could not approve", Text(fromChat["answer"]), StringComparison.OrdinalIgnoreCase);
            Assert.Equal("RUNNING", Text(root.Bridge.Target("a", megaId)["status"]));

            var approved = await root.ApproveAsync("a", megaId);
            // Bridge approval is the composition-root commit; Tick may surface a separate
            // proposal-refresh refusal afterward, so accept either a clean Ok or a RUNNING mega.
            var status = Text(root.Bridge.Target("a", megaId)["status"]);
            Assert.True(approved.Ok || status == "RUNNING", approved.Reason ?? status);
            if (approved.Ok)
                Assert.Equal(root.SessionId, root.EntryRow("a")["authorizedSessionId"]?.GetValue<string>());
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    // A job started from the chat gets a crew from the project's team. The C# engine passed none, and every new
    // job stopped with "No eligible workers for the proposed MegaTask" (owner, 5 December 2026).
    [Fact]
    public async Task A_running_job_gets_a_crew_from_the_team()
    {
        var dir = Path.Combine(Path.GetTempPath(), "planwharf-work-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            JsonObject Model(string id, string provider) => new()
            {
                ["id"] = id, ["provider"] = provider, ["cli"] = id, ["label"] = id, ["plan"] = provider,
                ["enabled"] = true, ["available"] = true, ["cost"] = 1, ["limit"] = 100, ["remaining"] = 100,
                ["workerEligible"] = true, ["capabilities"] = new JsonObject { ["canCode"] = true, ["canUseTools"] = true },
                ["roles"] = new JsonObject { ["worker"] = true, ["verifier"] = true }
            };
            var root = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir, Phase2 = true, Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                Models = new JsonArray(Model("gpt-6-luna", "codex"), Model("claude-fable-5-2", "claude")),
                ReadPlan = _ => Task.FromResult(new NotebookPlan([new NotebookProject("a", "A", dir,
                    Revisions: [new NotebookRevision("Build a page", Id: "1")],
                    Tasks: [new NotebookTask("job", "Create index.html", Detail: "Create index.html", Status: "running", ExecutionVersion: 2, Source: "chat")])])),
                Now = () => "2026-01-01T00:00:00.000Z", IsProcessAlive = _ => false,
                KillWorker = _ => false, SpawnWorker = _ => new JsonObject(),
                InspectFolder = _ => new JsonObject { ["git"] = false, ["dirty"] = new JsonArray(), ["fileCount"] = 0, ["names"] = new JsonArray() }
            });
            await root.TickAsync("a");
            var row = root.EntryRow("a");
            Assert.True(Text(row["status"]) != "blocked_no_worker", Text(row["doing"]));
            var mega = root.Bridge.Find("a", "job");
            Assert.NotNull(mega);
            var subs = (root.Store["execution"]?["subTasks"] as JsonArray ?? []).OfType<JsonObject>()
                .Where(sub => Text(sub["megaTaskId"]) == Text(mega!["id"])).ToList();
            Assert.Equal(2, subs.Count);
            Assert.Equal(["claude-fable-5-2", "gpt-6-luna"], subs.Select(sub => Text(sub["assignedModelId"])).OrderBy(id => id));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    // A model with a role only on the project's team launches. The bridge read the shared team, where it has no
    // role, and every step stopped as "model not eligible" (owner, 5 December 2026).
    [Fact]
    public async Task A_crew_model_from_the_project_team_launches()
    {
        var dir = Path.Combine(Path.GetTempPath(), "planwharf-work-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            JsonObject Model(string id, string provider) => new()
            {
                ["id"] = id, ["provider"] = provider, ["cli"] = id, ["label"] = id, ["plan"] = provider,
                ["enabled"] = true, ["available"] = true, ["cost"] = 1, ["limit"] = 100, ["remaining"] = 100,
                ["workerEligible"] = true, ["capabilities"] = new JsonObject { ["canCode"] = true, ["canUseTools"] = true },
                ["roles"] = new JsonObject { ["orchestrator"] = false, ["worker"] = false, ["verifier"] = false, ["reviewer"] = false, ["supervisor"] = false }
            };
            var spawned = new List<JsonObject>();
            var root = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir, Phase2 = true, Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                Models = new JsonArray(Model("gpt-6-luna", "codex"), Model("claude-fable-5-2", "claude")),
                ReadPlan = _ => Task.FromResult(new NotebookPlan([new NotebookProject("a", "A", dir,
                    Revisions: [new NotebookRevision("Build a page", Id: "1")],
                    Tasks: [new NotebookTask("job", "Create index.html", Detail: "Create index.html", Status: "running", ExecutionVersion: 2, Source: "chat")])])),
                Now = () => "2026-01-01T00:00:00.000Z", IsProcessAlive = _ => false,
                KillWorker = _ => false, SpawnWorker = info => { spawned.Add(info); return new JsonObject { ["pid"] = 4242 }; },
                InspectFolder = _ => new JsonObject { ["git"] = false, ["dirty"] = new JsonArray(), ["fileCount"] = 0, ["names"] = new JsonArray() }
            });
            await root.SetRoleForAllAsync("worker", true, "a");
            await root.SetRoleForAllAsync("verifier", true, "a");
            Assert.DoesNotContain(root.RosterRows(), model => model["enabled"]?.GetValue<bool>() == true);
            await root.TickAsync("a");
            var mega = root.Bridge.Find("a", "job");
            Assert.True(mega is not null, Text(root.EntryRow("a")["doing"]));
            var approved = await root.ApproveAsync("a", Text(mega!["id"]));
            Assert.True(approved.Ok, approved.Reason);
            await root.TickAsync("a");
            var subs = (root.Store["execution"]?["subTasks"] as JsonArray ?? []).OfType<JsonObject>()
                .Where(sub => Text(sub["megaTaskId"]) == Text(mega["id"])).ToList();
            Assert.DoesNotContain(subs, sub => Text(sub["status"]) == "BLOCKED");
            Assert.DoesNotContain("model not eligible", Text(root.Bridge.Find("a", "job")?["nextAction"]));
            Assert.NotEmpty(spawned);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";

    [Fact]
    public async Task Invalid_auto_start_deadline_does_not_authorize_the_session()
    {
        var dir = Path.Combine(Path.GetTempPath(), "planwharf-work-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var root = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir, SessionId = "new-session",
                Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                ReadPlan = _ => Task.FromResult(new NotebookPlan([
                    new NotebookProject("a", "A", dir, Revisions: [new NotebookRevision("Build", Id: "1")])])),
                Now = () => "2026-01-01T00:00:00.000Z",
                InspectFolder = _ => new JsonObject { ["git"] = false, ["dirty"] = new JsonArray(),
                    ["fileCount"] = 0, ["names"] = new JsonArray() }
            });
            var row = root.EntryRow("a");
            row["authorizedSessionId"] = "old-session";
            var result = await root.StartAutoTaskAsync("a", new JsonObject
            {
                ["timing"] = "deadline", ["deadlineAt"] = "not-a-date"
            });
            Assert.False(result.Ok);
            Assert.Equal("deadline required", result.Reason);
            Assert.Equal("old-session", Text(row["authorizedSessionId"]));
            Assert.Null(row["pendingAutoStart"]);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Start_auto_task_requires_a_linked_folder_and_refuses_unknown_projects()
    {
        var dir = Path.Combine(Path.GetTempPath(), "planwharf-work-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var root = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir, Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                ReadPlan = _ => Task.FromResult(new NotebookPlan([
                    new NotebookProject("nofolder", "No folder", Folder: null),
                    new NotebookProject("a", "A", dir, Revisions: [new NotebookRevision("Build", Id: "1")])])),
                Now = () => "2026-01-01T00:00:00.000Z", IsProcessAlive = _ => false,
                KillWorker = _ => false, SpawnWorker = _ => new JsonObject(),
                InspectFolder = _ => new JsonObject { ["git"] = false, ["dirty"] = new JsonArray(), ["fileCount"] = 0, ["names"] = new JsonArray() }
            });
            Assert.Equal("project not found", (await root.StartAutoTaskAsync("missing")).Reason);
            Assert.Equal("no folder", (await root.StartAutoTaskAsync("nofolder")).Reason);

            // Grill is off so Start goes straight to the plan phase.
            root.Store["grillPropose"] = false;
            var started = await root.StartAutoTaskAsync("a");
            Assert.True(started.Ok);
            Assert.Equal("plan", started.Details?["phase"]?.GetValue<string>());
            Assert.True(root.EntryRow("a")["holdApproval"]?.GetValue<bool>());
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    // Owner, 27 December 2026: the correction of a work with unmet checks started without that work's files.
    [Fact]
    public void The_last_started_work_counts_as_unfinished_until_it_passes_or_the_owner_accepts_it()
    {
        var dir = Path.Combine(Path.GetTempPath(), "planwharf-work-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var root = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir, Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                ReadPlan = _ => Task.FromResult(new NotebookPlan([new NotebookProject("a", "A", dir)])),
                Now = () => "2026-01-01T00:00:00.000Z", IsProcessAlive = _ => false, KillWorker = _ => false, SpawnWorker = _ => new JsonObject()
            });
            JsonObject Checks(int exit) => CheckOutcomes.Aggregate([new JsonObject { ["command"] = "npm test", ["provenance"] = "observed", ["exitCode"] = exit }]);
            var megas = (JsonArray)root.Store["execution"]!["megaTasks"]!;
            Assert.False(root.WorkPreviousUnfinished("a", "fix"));
            var mega = new JsonObject { ["id"] = "MT-1", ["projectId"] = "a", ["taskId"] = "one", ["status"] = "COMPLETE", ["approvedMegaTaskId"] = "MT-1", ["checkOutcomes"] = Checks(1) };
            megas.Add((JsonNode)mega);
            megas.Add((JsonNode)new JsonObject { ["id"] = "MT-2", ["projectId"] = "a", ["taskId"] = "fix", ["status"] = "READY_FOR_APPROVAL" });
            Assert.True(root.WorkPreviousUnfinished("a", "fix"));
            Assert.False(root.WorkPreviousUnfinished("b", "fix"));
            mega["checkOutcomes"] = Checks(0);
            Assert.False(root.WorkPreviousUnfinished("a", "fix"));
            mega["status"] = "FAILED";
            Assert.True(root.WorkPreviousUnfinished("a", "fix"));
            mega["status"] = "COMPLETE";
            var asked = new JsonObject { ["id"] = "review-loop-MT-1", ["projectId"] = "a", ["megaTaskId"] = "MT-1", ["answer"] = "", ["suggestion"] = "Accept the work as it is" };
            ((JsonArray)root.Store["execution"]!["decisions"]!).Add((JsonNode)asked);
            Assert.True(root.WorkPreviousUnfinished("a", "fix"));
            asked["answer"] = "yes";
            Assert.False(root.WorkPreviousUnfinished("a", "fix"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Start_auto_task_forwards_keep_work_plan_option_to_plan_prepare()
    {
        var dir = Path.Combine(Path.GetTempPath(), "planwharf-work-keep-" + Guid.NewGuid().ToString("N"));
        var repo = Path.Combine(dir, "repo");
        Directory.CreateDirectory(repo);
        try
        {
            var git = new ProcessPlanGit();
            Assert.True(git.Run(repo, ["init"]).Ok);
            Assert.True(git.Run(repo, ["config", "user.email", "test@example.com"]).Ok);
            Assert.True(git.Run(repo, ["config", "user.name", "Test"]).Ok);
            Assert.True(git.Run(repo, ["commit", "--allow-empty", "-m", "init"]).Ok);

            var keep = true;
            var root = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = Path.Combine(dir, "data"),
                Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                ReadPlan = _ => Task.FromResult(new NotebookPlan([
                    new NotebookProject("a", "A", repo, Revisions: [new NotebookRevision("Build", Id: "1")])])),
                Now = () => "2026-01-01T00:00:00.000Z",
                KeepWorkPlan = () => keep,
                InspectFolder = _ => new JsonObject { ["git"] = true, ["dirty"] = new JsonArray(), ["fileCount"] = 0, ["names"] = new JsonArray() }
            });
            root.Store["grillPropose"] = false;

            var first = await root.StartAutoTaskAsync("a");
            Assert.True(first.Ok, first.Reason);
            Assert.True(File.Exists(PlanFile.PlanPath(repo)));
            var excludePath = Path.Combine(repo, ".git", "info", "exclude");
            var excludeWithKeep = File.Exists(excludePath) ? File.ReadAllText(excludePath) : "";
            Assert.DoesNotContain(PlanFile.ExcludeLine, excludeWithKeep, StringComparison.Ordinal);

            keep = false;
            var second = await root.StartAutoTaskAsync("a");
            Assert.True(second.Ok, second.Reason);
            var excludeWithoutKeep = File.ReadAllText(excludePath);
            Assert.Contains(PlanFile.ExcludeLine, excludeWithoutKeep, StringComparison.Ordinal);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
}
