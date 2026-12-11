using System.Text.Json.Nodes;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Native.Tests;

// Diagnostic boundary tests: no external commands, providers, or personal notebook access.
public sealed class Job60ReproductionTests
{
    [Fact]
    public async Task Failed_initial_head_read_must_prevent_preparation()
    {
        using var world = new Sandbox();
        var check = new PrCheck((_, _, args) => Task.FromResult(args[0] == "rev-parse"
            ? new PrCommandResult(128, "", "controlled HEAD read failure")
            : new PrCommandResult(0)));
        var result = await check.PrepareWorktree(world.Root, "fix/fixture", "main", ["fixture-check"], world.Worktree);
        Assert.False(result["ok"]!.GetValue<bool>());
    }

    [Fact]
    public void Runner_launch_preserves_model_folder_and_completion_paths()
    {
        using var world = new Sandbox();
        var exitPath = Path.Combine(world.Root, "exit.json");
        var structuredPath = Path.Combine(world.Root, "result.json");
        var info = new JsonObject
        {
            ["folder"] = world.Worktree, ["linkedFolder"] = world.Worktree,
            ["resultPath"] = Path.Combine(world.Root, "result.txt"),
            ["logPath"] = Path.Combine(world.Root, "worker.log"),
            ["exitPath"] = exitPath, ["structuredResultPath"] = structuredPath,
            ["attemptId"] = "fixture-attempt", ["resultId"] = "fixture-result",
            ["worker"] = new JsonObject { ["id"] = "fixture", ["provider"] = "codex", ["cli"] = "fixture-explicit-cli" },
            ["job"] = new JsonObject { ["kind"] = "build", ["title"] = "Fixture" }
        };
        var invoked = false;
        var launched = Runner.SpawnWorker(info, (command, args, start) =>
        {
            invoked = true;
            Assert.Equal("--job-file", args[0]);
            Assert.Equal(ProjectWorkspace.LinkedWorkspace(world.Worktree), start.WorkingDirectory);
            var input = JsonNode.Parse(File.ReadAllText(args[1]))!;
            Assert.Equal("codex", input["model"]!["provider"]!.GetValue<string>());
            Assert.Equal("fixture-explicit-cli", input["model"]!["cli"]!.GetValue<string>());
            Assert.Equal(exitPath, input["exitPath"]!.GetValue<string>());
            Assert.Equal(structuredPath, input["structuredResultPath"]!.GetValue<string>());
            return 6060;
        });
        Assert.True(invoked);
        Assert.Equal(6060, launched.Pid);
    }

    [Theory]
    [InlineData("status")]
    [InlineData("diff")]
    [InlineData("grep")]
    [InlineData("rev-parse")]
    public async Task Failed_git_inspection_must_prevent_publication(string failedCommand)
    {
        using var world = new Sandbox();
        var pushed = false;
        var check = new PrCheck((folder, command, args) =>
        {
            if (args[0] == "push") pushed = true;
            if (args[0] == failedCommand)
                return Task.FromResult(new PrCommandResult(128, "", "controlled inspection failure"));
            var output = args[0] == "rev-parse" ? (args[1] == "HEAD" ? "changed-head" : ".git") : "";
            return Task.FromResult(new PrCommandResult(args[0] == "grep" ? 1 : 0, output));
        });
        var result = await check.FinishFix(world.Root, world.Worktree,
            new JsonObject { ["before"] = "original-head", ["branch"] = "fix/fixture" }, 60);

        Assert.False(pushed);
        Assert.False(result["ok"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("malformed")]
    [InlineData("nonzero")]
    [InlineData("failed-result")]
    [InlineData("wrong-identity")]
    public async Task Unsuccessful_worker_must_not_push_or_report_fixed(string outcome)
    {
        using var world = new Sandbox();
        var spawned = false;
        var pushed = false;
        var model = new JsonObject
        {
            ["id"] = "fixture-worker", ["label"] = "Fixture worker", ["provider"] = "codex",
            ["adapter"] = "codex", ["cli"] = "fixture-explicit-cli", ["modelRouting"] = "configured", ["plan"] = "codex",
            ["enabled"] = true, ["available"] = true, ["cost"] = 1, ["limit"] = 100,
            ["providerCatalog"] = true, ["kind"] = "premium",
            ["policy"] = new JsonObject { ["alwaysApprove"] = true },
            ["capabilities"] = new JsonObject { ["canCode"] = true, ["canUseTools"] = true, ["canInspectFilesystem"] = true },
            ["roles"] = new JsonObject { ["orchestrator"] = true, ["worker"] = true, ["verifier"] = true }
        };
        var orchestra = Orchestrator.Create(new OrchestratorOptions
        {
            Dir = world.Root, SessionId = "job60-isolated",
            Attempts = AttemptEngine.Create(Path.Combine(world.Root, "attempts")),
            Models = new JsonArray(model),
            ReadPlan = _ => Task.FromResult(new NotebookPlan([
                new NotebookProject("fixture", "Fixture", world.Worktree, "owner/repo")
            ])),
            IsProcessAlive = _ => false,
            SpawnWorker = info =>
            {
                spawned = true;
                Assert.Equal("codex", info["worker"]!["provider"]!.GetValue<string>());
                Assert.Equal("fixture-explicit-cli", info["worker"]!["cli"]!.GetValue<string>());
                Assert.StartsWith(Path.Combine(world.Root, "worktrees"), info["folder"]!.GetValue<string>());
                var result = new JsonObject
                {
                    ["resultId"] = info["resultId"]!.DeepClone(),
                    ["attemptId"] = info["attemptId"]!.DeepClone(),
                    ["subTaskId"] = info["subTaskId"]!.DeepClone(),
                    ["megaTaskId"] = info["megaTaskId"]!.DeepClone(),
                    ["status"] = outcome == "failed-result" ? "FAILED" : "COMPLETE",
                    ["summary"] = "Controlled worker result", ["filesChanged"] = new JsonArray(),
                    ["tests"] = new JsonArray(), ["blockers"] = new JsonArray(), ["nextAction"] = "None"
                };
                if (outcome == "wrong-identity") result["attemptId"] = "different-attempt";
                if (outcome != "missing")
                {
                    File.WriteAllText(info["structuredResultPath"]!.GetValue<string>(), result.ToJsonString());
                    var exit = new JsonObject
                    {
                        ["attemptId"] = info["attemptId"]!.DeepClone(),
                        ["provider"] = info["worker"]!["provider"]!.DeepClone(),
                        ["model"] = info["worker"]!["cli"]!.DeepClone(),
                        ["exitCode"] = outcome == "nonzero" ? 17 : 0
                    };
                    File.WriteAllText(info["exitPath"]!.GetValue<string>(), outcome == "malformed" ? "{" : exit.ToJsonString());
                }
                return new JsonObject { ["pid"] = 6060 };
            },
            RunCommand = (command, args, _) =>
            {
                var stdout = "";
                var status = 0;
                if (command == "gh") stdout = new JsonObject
                {
                    ["headRepository"] = "owner/repo", ["headRefName"] = "fix/fixture", ["baseRefName"] = "main", ["state"] = "OPEN",
                    ["mergeable"] = "MERGEABLE", ["statusCheckRollup"] = new JsonArray(
                        new JsonObject { ["name"] = "fixture-check", ["conclusion"] = "FAILURE" })
                }.ToJsonString();
                else if (args[0] == "worktree" && args.Count >= 4 && args[1] == "add") Directory.CreateDirectory(args[3]);
                else if (args[0] == "remote") stdout = "https://github.com/owner/repo.git";
                else if (args[0] == "rev-parse") stdout = args[1] == "HEAD" ? (spawned ? "changed-head" : "original-head") : ".git";
                else if (args[0] == "grep") status = 1;
                else if (args[0] == "push") pushed = true;
                return Task.FromResult(new JsonObject { ["status"] = status, ["stdout"] = stdout, ["stderr"] = "" });
            }
        });

        Assert.True((await orchestra.FixPullRequestAsync("fixture", 60))["started"]!.GetValue<bool>());
        var deadline = Environment.TickCount64 + 10000;
        while (orchestra.PullRequestContext("fixture")["fixing"]!.AsArray().Count > 0 && Environment.TickCount64 < deadline)
            await Task.Delay(10);
        var context = orchestra.PullRequestContext("fixture");
        Assert.Empty(context["fixing"]!.AsArray());
        Assert.True(spawned);
        Assert.False(pushed);
        Assert.Equal("failed", context["fixes"]![0]!["result"]!.GetValue<string>());
        var text = context["fixes"]![0]!["text"]!.GetValue<string>();
        Assert.Contains(outcome switch
        {
            "missing" => "missing worker exit record",
            "malformed" => "malformed worker exit record",
            "nonzero" => "nonzero worker exit (17)",
            "failed-result" => "worker result FAILED: Controlled worker result",
            "wrong-identity" => "an uncorrelated or invalid worker completion",
            _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null)
        }, text);
    }

    sealed class Sandbox : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "job60-" + Guid.NewGuid().ToString("N"));
        public string Worktree => Path.Combine(Root, "worktree");
        public Sandbox() => Directory.CreateDirectory(Worktree);
        public void Dispose() => Directory.Delete(Root, true);
    }
}
