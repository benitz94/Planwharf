using System.Diagnostics;
using System.Text.Json.Nodes;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

// Only gh is simulated. Git, the native --job-file entry point and the provider
// process run for real. Every repository and notebook belongs to this fixture.
public sealed class Job60EndToEndTests
{
    [Theory]
    [InlineData("publish", "published")]
    [InlineData("worker-failure", "failed")]
    [InlineData("stop", "stopped")]
    [InlineData("reject", "push-refused")]
    public async Task Native_fix_publishes_only_a_completed_unstopped_worker(string mode, string expected)
    {
        using var world = new World(mode);
        Assert.Equal(1, (await world.Git(world.ProjectFolder, "diff", "--no-index", "--exit-code", "expected.txt", "actual.txt")).Status);
        var reply = await EngineRoutes.DispatchAsync(new EngineRequest("POST", "/api/prs/fix", "{\"projectId\":\"fixture\",\"number\":60}"), world);
        Assert.Equal(200, reply.StatusCode);
        Assert.True(JsonNode.Parse(reply.Body)!["started"]!.GetValue<bool>());
        await world.WaitForCompletion();
        Assert.NotNull(world.Worker);
        Assert.True(world.Worker!.HasExited);
        Assert.True(File.Exists(world.ProviderLog));
        var call = JsonNode.Parse(File.ReadLines(world.ProviderLog).First())!;
        Assert.Equal(ProjectWorkspace.LinkedWorkspace(world.Worktree!), ProjectWorkspace.LinkedWorkspace(call["cwd"]!.GetValue<string>()));
        Assert.Contains("gpt-job60-fixture", call["args"]!.ToJsonString());
        Assert.NotNull(world.WorkerInfo);
        var workerLog = World.ReadSharedText(world.WorkerInfo!["logPath"]!.GetValue<string>());
        Assert.Contains("provider-launch", workerLog);
        Assert.Contains("gpt-job60-fixture", workerLog);
        var exit = JsonNode.Parse(File.ReadAllText(world.WorkerInfo!["exitPath"]!.GetValue<string>()))!;
        Assert.Equal("codex", exit["provider"]!.GetValue<string>());
        Assert.Equal("gpt-job60-fixture", exit["model"]!.GetValue<string>());
        Assert.Equal(mode == "worker-failure" ? 17 : 0, exit["exitCode"]!.GetValue<int>());

        var remoteHead = await world.GitOk(world.Remote, "rev-parse", "refs/heads/topic/fix");
        Assert.Equal(world.BaseHead, await world.GitOk(world.Remote, "rev-parse", "refs/heads/main"));
        Assert.Equal(world.OriginalHead, await world.GitOk(world.ProjectFolder, "rev-parse", "HEAD"));
        Assert.Equal("main", await world.GitOk(world.ProjectFolder, "branch", "--show-current"));
        Assert.Equal(world.OriginalStatus, await world.GitOk(world.ProjectFolder, "status", "--porcelain"));
        Assert.Equal("owner edit", File.ReadAllText(Path.Combine(world.ProjectFolder, "personal.txt")));
        Assert.Equal("wrong", File.ReadAllText(Path.Combine(world.ProjectFolder, "actual.txt")));
        if (mode == "publish")
        {
            Assert.NotEqual(world.OriginalHead, remoteHead);
            Assert.Equal("right", await world.GitOk(world.Remote, "show", "refs/heads/topic/fix:actual.txt"));
            // Run the fixture's check against the published tree, not the worker's report.
            var checkout = Path.Combine(world.DataFolder, "published");
            await world.GitOk(world.DataFolder, "clone", "--branch", "topic/fix", world.Remote, checkout);
            Assert.Equal(0, (await world.Git(checkout, "diff", "--no-index", "--exit-code", "expected.txt", "actual.txt")).Status);
        }
        else
        {
            Assert.Equal(world.OriginalHead, remoteHead);
            Assert.True(Directory.Exists(world.Worktree));
            Assert.Equal("right", File.ReadAllText(Path.Combine(world.Worktree!, "actual.txt")));
            if (mode == "reject")
            {
                Assert.NotEqual(remoteHead, await world.GitOk(world.Worktree!, "rev-parse", "HEAD"));
                Assert.Equal("", await world.GitOk(world.Worktree!, "status", "--porcelain"));
            }
        }
        Assert.Equal(mode is "publish" or "reject" ? 1 : 0, world.Pushes);
        world.ReopenOrchestrator();
        EngineRoutes.PullCommand.Value = world.Pull;
        try
        {
            var panel = await EngineRoutes.DispatchAsync(new EngineRequest("GET", "/api/prs?projectId=fixture", null), world);
            Assert.True(panel.StatusCode == 200, $"Panel returned {panel.StatusCode}: {panel.Body}");
            var row = Assert.Single(JsonNode.Parse(panel.Body)!["items"]!.AsArray())!;
            Assert.Equal(expected, row["fixStatus"]!.GetValue<string>());
            Assert.Equal(mode == "publish", row["fixed"]!.GetValue<bool>());
            // A successful publication must not fabricate a green GitHub check.
            Assert.Equal("red", row["checks"]![0]!["state"]!.GetValue<string>());
            if (mode == "reject") Assert.Contains(world.Worktree!, row["fixText"]!.GetValue<string>());
        }
        finally { EngineRoutes.PullCommand.Value = null; }
    }

    sealed class World : IEngineServices, IDisposable
    {
        public string DataFolder { get; } = Path.Combine(Path.GetTempPath(), "job60-e2e-" + Guid.NewGuid().ToString("N"));
        public string PlanFile => Path.Combine(DataFolder, "plan.json");
        public string AttemptsFolder => Path.Combine(DataFolder, "attempts");
        public string ProjectFolder => Path.Combine(DataFolder, "original");
        public string Remote => Path.Combine(DataFolder, "remote.git");
        public string ProviderLog => Path.Combine(DataFolder, "provider.jsonl");
        public Func<string> Now => () => DateTime.UtcNow.ToString("o");
        public ProviderModels.IProviderModelsInstance? ProviderModels => null;
        public Orchestrator Orchestrator { get; private set; }
        public Process? Worker { get; private set; }
        public JsonObject? WorkerInfo { get; private set; }
        public string? Worktree { get; private set; }
        public string BaseHead { get; }
        public string OriginalHead { get; }
        public string OriginalStatus { get; }
        public int Pushes { get; private set; }
        readonly string mode;
        readonly OrchestratorOptions options;

        public World(string mode)
        {
            this.mode = mode;
            Directory.CreateDirectory(DataFolder);
            Directory.CreateDirectory(AttemptsFolder);
            Directory.CreateDirectory(ProjectFolder);
            GitOk(DataFolder, "init", "--bare", Remote).GetAwaiter().GetResult();
            GitOk(ProjectFolder, "init", "--initial-branch=main").GetAwaiter().GetResult();
            GitOk(ProjectFolder, "config", "user.name", "Job60 fixture").GetAwaiter().GetResult();
            GitOk(ProjectFolder, "config", "user.email", "job60@example.invalid").GetAwaiter().GetResult();
            File.WriteAllText(Path.Combine(ProjectFolder, "expected.txt"), "right");
            File.WriteAllText(Path.Combine(ProjectFolder, "actual.txt"), "wrong");
            GitOk(ProjectFolder, "add", ".").GetAwaiter().GetResult();
            GitOk(ProjectFolder, "commit", "-m", "Deliberately failing fixture").GetAwaiter().GetResult();
            OriginalHead = BaseHead = GitOk(ProjectFolder, "rev-parse", "HEAD").GetAwaiter().GetResult();
            GitOk(ProjectFolder, "remote", "add", "origin", Remote).GetAwaiter().GetResult();
            GitOk(ProjectFolder, "push", "origin", "HEAD:refs/heads/main", "HEAD:refs/heads/topic/fix").GetAwaiter().GetResult();
            File.WriteAllText(Path.Combine(ProjectFolder, "personal.txt"), "owner edit");
            OriginalStatus = GitOk(ProjectFolder, "status", "--porcelain").GetAwaiter().GetResult();
            File.WriteAllText(PlanFile, new JsonObject
            {
                ["schema"] = 2, ["projects"] = new JsonArray(new JsonObject
                {
                    ["schema"] = 1,
                    ["project"] = new JsonObject { ["id"] = "fixture", ["name"] = "Fixture", ["folder"] = ProjectFolder },
                    ["revisions"] = new JsonArray(new JsonObject
                    {
                        ["id"] = 1, ["mode"] = "manual", ["title"] = "Repair",
                        ["createdAt"] = Now(), ["direction"] = "Repair the failing check",
                        ["state"] = "open", ["closed"] = new JsonArray(), ["open"] = new JsonArray()
                    }),
                    ["tasks"] = new JsonArray()
                })
            }.ToJsonString());
            Assert.True(Plan.Validate(NotebookFile.ReadPlan(PlanFile)));
            var model = new JsonObject
            {
                ["id"] = "fixture-worker", ["label"] = "Fixture worker", ["provider"] = "codex",
                ["adapter"] = "codex", ["cli"] = "gpt-job60-fixture", ["plan"] = "codex",
                ["enabled"] = true, ["available"] = true, ["cost"] = 1, ["limit"] = 100,
                ["providerCatalog"] = true, ["kind"] = "premium",
                ["capabilities"] = new JsonObject { ["canCode"] = true, ["canUseTools"] = true, ["canInspectFilesystem"] = true },
                ["roles"] = new JsonObject { ["worker"] = true }
            };
            options = new OrchestratorOptions
            {
                Dir = DataFolder, SessionId = "job60-isolated", Now = Now,
                Attempts = AttemptEngine.Create(AttemptsFolder), Models = new JsonArray(model),
                ReadPlan = _ => Task.FromResult(new NotebookPlan([new NotebookProject("fixture", "Fixture", ProjectFolder)])),
                SpawnWorker = Launch,
                IsProcessAlive = _ => Worker is { HasExited: false },
                KillWorker = _ => { if (Worker is { HasExited: false }) Worker.Kill(true); return true; },
                RunCommand = async (command, args, options) =>
                {
                    var folder = options!["cwd"]!.GetValue<string>();
                    if (mode == "stop" && WorkerInfo is not null && args.Count > 0 && args[0] == "status")
                    {
                        var stopped = await EngineRoutes.DispatchAsync(new EngineRequest("POST", "/api/prs/fix/stop", "{\"projectId\":\"fixture\",\"number\":60}"), this);
                        Assert.Equal(200, stopped.StatusCode);
                    }
                    if (command == "git" && args[0] == "push") Pushes++;
                    var result = command == "gh" ? await Pull(folder, command, [.. args]) : await Git(folder, [.. args]);
                    return new JsonObject { ["status"] = result.Status, ["stdout"] = result.Stdout, ["stderr"] = result.Stderr };
                }
            };
            Orchestrator = Orchestrator.Create(options);
        }

        public void ReopenOrchestrator()
        {
            Assert.Empty(Orchestrator.PullRequestContext("fixture")["fixing"]!.AsArray());
            Orchestrator = Orchestrator.Create(options);
        }

        JsonObject Launch(JsonObject info)
        {
            WorkerInfo = (JsonObject)info.DeepClone();
            Worktree = info["folder"]!.GetValue<string>();
            var result = new JsonObject
            {
                ["status"] = mode == "worker-failure" ? "FAILED" : "COMPLETE",
                ["summary"] = "Deterministic fixture repair", ["filesChanged"] = new JsonArray("actual.txt"),
                ["tests"] = new JsonArray(), ["blockers"] = new JsonArray(), ["nextAction"] = "Inspect publication"
            };
            foreach (var key in new[] { "resultId", "attemptId", "subTaskId", "megaTaskId" }) result[key] = info[key]!.DeepClone();
            var scenario = Path.Combine(DataFolder, "scenario.json");
            File.WriteAllText(scenario, new JsonArray(new JsonObject
            {
                ["files"] = new JsonObject { [Path.Combine(Worktree, "actual.txt")] = "right", [info["structuredResultPath"]!.GetValue<string>()] = result.ToJsonString() },
                ["exitCode"] = mode == "worker-failure" ? 17 : 0
            }).ToJsonString());
            if (mode == "reject") GitOk(Remote, "config", "receive.hideRefs", "refs/heads/topic/fix").GetAwaiter().GetResult();
            return CSharpEngineConnection.LaunchWorker(info, start =>
            {
                var native = Path.Combine(AppContext.BaseDirectory, "job60-native", OperatingSystem.IsWindows() ? "Planwharf.exe" : "Planwharf");
                var fake = Path.Combine(AppContext.BaseDirectory, "job60-fake", OperatingSystem.IsWindows() ? "Planwharf.FakeCli.exe" : "Planwharf.FakeCli");
                Assert.True(File.Exists(native), native);
                Assert.True(File.Exists(fake), fake);
                start.FileName = native;
                start.UseShellExecute = false;
                start.Environment["PLANWHARF_CODEX"] = fake;
                start.Environment["PLANWHARF_FAKE_SCENARIO"] = scenario;
                start.Environment["PLANWHARF_FAKE_LOG"] = ProviderLog;
                var process = Process.Start(start)!;
                Worker = Process.GetProcessById(process.Id);
                return process;
            });
        }

        public Task<T> InWriteQueueAsync<T>(Func<Task<T>> work, CancellationToken ct = default) => work();
        public EngineReply NotPorted(string method, string path) => new(501, "{}");
        public Task<PrCommandResult> Pull(string folder, string command, string[] args)
        {
            var pr = new JsonObject
            {
                ["number"] = 60, ["title"] = "Deliberately failing fixture", ["headRefName"] = "topic/fix",
                ["headRepository"] = Remote, ["baseRefName"] = "main", ["state"] = "OPEN", ["mergeable"] = "MERGEABLE",
                ["statusCheckRollup"] = new JsonArray(new JsonObject { ["name"] = "fixture-check", ["conclusion"] = "FAILURE" })
            };
            var value = args[0] == "run" ? "[]" : args[1] == "view" ? pr.ToJsonString()
                : args.Contains("open") ? new JsonArray(pr).ToJsonString() : "[]";
            return Task.FromResult(new PrCommandResult(0, value));
        }

        public async Task<PrCommandResult> Git(string folder, params string[] args)
        {
            var start = new ProcessStartInfo("git") { WorkingDirectory = folder, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray()) start.Environment.Remove(key);
            start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            start.Environment["GIT_TERMINAL_PROMPT"] = "0";
            foreach (var arg in args) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                process.Kill(true);
                if (!process.WaitForExit(5000)) throw new TimeoutException("Fixture git process did not stop.");
                throw;
            }
            return new(process.ExitCode, await output, await errors);
        }
        public async Task<string> GitOk(string folder, params string[] args)
        {
            var result = await Git(folder, args);
            Assert.True(result.Status == 0, result.Stderr);
            return result.Stdout.Trim();
        }
        public async Task WaitForCompletion()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (Orchestrator.PullRequestContext("fixture")["fixing"]!.AsArray().Count > 0) await Task.Delay(20, timeout.Token);
            if (Worker is not null) await Worker.WaitForExitAsync(timeout.Token);
            if (WorkerInfo is not null)
            {
                var logPath = WorkerInfo["logPath"]!.GetValue<string>();
                while (!ReadSharedText(logPath).Contains("provider-launch", StringComparison.Ordinal))
                    await Task.Delay(20, timeout.Token);
            }
        }
        public static string ReadSharedText(string path)
        {
            try
            {
                if (!File.Exists(path)) return "";
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            }
            catch (IOException) { return ""; }
        }
        public void Dispose()
        {
            if (Worker is { HasExited: false })
            {
                Worker.Kill(true);
                if (!Worker.WaitForExit(5000)) throw new TimeoutException("Fixture native worker did not stop.");
            }
            Worker?.Dispose();
            try { Directory.Delete(DataFolder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
