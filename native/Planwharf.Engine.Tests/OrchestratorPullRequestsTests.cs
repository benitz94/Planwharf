using System.Diagnostics;
using System.Text.Json.Nodes;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Engine.Tests;

public sealed class OrchestratorPullRequestsTests
{
    static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";

    static JsonObject Model(
        string id,
        string label,
        string provider = "codex",
        string kind = "premium",
        bool enabled = true,
        bool available = true,
        bool workerRole = true,
        string? cli = null) => new()
    {
        ["id"] = id,
        ["label"] = label,
        ["provider"] = provider,
        ["adapter"] = provider,
        ["cli"] = cli ?? id,
        ["plan"] = provider,
        ["enabled"] = enabled,
        ["available"] = available,
        ["cost"] = 1,
        ["limit"] = 100,
        ["providerCatalog"] = true,
        ["kind"] = kind,
        ["policy"] = new JsonObject { ["alwaysApprove"] = true },
        ["capabilities"] = new JsonObject { ["canCode"] = true, ["canUseTools"] = true, ["canInspectFilesystem"] = true },
        ["roles"] = new JsonObject { ["orchestrator"] = true, ["worker"] = workerRole, ["verifier"] = true }
    };

    static async Task<JsonObject> SettleAsync(Orchestrator orchestra, string projectId, int timeoutMs = 15000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            var context = orchestra.PullRequestContext(projectId);
            if ((context["fixing"] as JsonArray)?.Count == 0) return context;
            await Task.Delay(25);
        }
        throw new TimeoutException($"Pull request fix for '{projectId}' did not finish within {timeoutMs}ms.");
    }

    static IReadOnlyList<JsonObject> TimelineEvents(Orchestrator orchestra, string projectId)
        => (orchestra.Store["execution"]?["timeline"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .Where(item => Text(item["projectId"]) == projectId)
            .ToList();

    static JsonObject OpenPrView(
        string branch = "feat/x",
        string baseBranch = "main",
        string mergeable = "MERGEABLE",
        JsonArray? checks = null) => new()
    {
        ["headRepository"] = "owner/repo",
        ["headRefName"] = branch,
        ["baseRefName"] = baseBranch,
        ["mergeable"] = mergeable,
        ["state"] = "OPEN",
        ["statusCheckRollup"] = checks ?? new JsonArray()
    };

    static JsonObject CmdOk(string stdout = "", string stderr = "")
        => new() { ["status"] = 0, ["stdout"] = stdout, ["stderr"] = stderr };

    static JsonObject CmdFail(string stderr = "failed", int status = 1)
        => new() { ["status"] = status, ["stdout"] = "", ["stderr"] = stderr };

    static void CompleteWorker(JsonObject info, string status = "COMPLETE", int exitCode = 0)
    {
        var resultPath = Text(info["structuredResultPath"]);
        var exitPath = Text(info["exitPath"]);
        var model = (JsonObject)info["worker"]!;
        Directory.CreateDirectory(Path.GetDirectoryName(resultPath)!);
        File.WriteAllText(resultPath, new JsonObject
        {
            ["resultId"] = Text(info["resultId"]), ["attemptId"] = Text(info["attemptId"]),
            ["subTaskId"] = Text(info["subTaskId"]), ["megaTaskId"] = Text(info["megaTaskId"]),
            ["status"] = status, ["summary"] = "Fixture worker completed.",
            ["filesChanged"] = new JsonArray(), ["tests"] = new JsonArray(),
            ["blockers"] = new JsonArray(), ["nextAction"] = "Review the fixture."
        }.ToJsonString());
        File.WriteAllText(exitPath, new JsonObject
        {
            ["attemptId"] = Text(info["attemptId"]), ["provider"] = Text(model["provider"]),
            ["model"] = Text(model["cli"]), ["exitCode"] = exitCode
        }.ToJsonString());
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("malformed")]
    [InlineData("nonzero")]
    [InlineData("failed")]
    [InlineData("wrong-attempt")]
    [InlineData("wrong-provider")]
    [InlineData("wrong-model")]
    [InlineData("wrong-result")]
    public async Task Worker_completion_must_be_validated_before_publication(string outcome)
    {
        var pushes = 0;
        using var world = new Harness(
            spawnWorker: info =>
            {
                var exitPath = Text(info["exitPath"]);
                var resultPath = Text(info["structuredResultPath"]);
                Directory.CreateDirectory(Path.GetDirectoryName(exitPath)!);
                if (outcome != "missing")
                {
                    var worker = (JsonObject)info["worker"]!;
                    var exit = new JsonObject
                    {
                        ["attemptId"] = outcome == "wrong-attempt" ? "another" : Text(info["attemptId"]),
                        ["provider"] = outcome == "wrong-provider" ? "another" : Text(worker["provider"]),
                        ["model"] = outcome == "wrong-model" ? "another" : Text(worker["cli"]),
                        ["exitCode"] = outcome == "nonzero" ? 1 : 0
                    };
                    File.WriteAllText(exitPath, outcome == "malformed" ? "{" : exit.ToJsonString());
                    var result = new JsonObject
                    {
                        ["resultId"] = outcome == "wrong-result" ? "another" : Text(info["resultId"]),
                        ["attemptId"] = Text(info["attemptId"]),
                        ["subTaskId"] = Text(info["subTaskId"]),
                        ["megaTaskId"] = Text(info["megaTaskId"]),
                        ["status"] = outcome == "failed" ? "FAILED" : "COMPLETE",
                        ["summary"] = "Fixture worker finished.",
                        ["filesChanged"] = new JsonArray(), ["tests"] = new JsonArray(),
                        ["blockers"] = new JsonArray(), ["nextAction"] = "Review the fixture."
                    };
                    File.WriteAllText(resultPath, result.ToJsonString());
                }
                return new JsonObject { ["pid"] = 321 };
            },
            isProcessAlive: _ => false,
            runCommand: (cmd, args, _) =>
            {
                if (cmd == "gh" && args.Count > 1 && args[0] == "pr" && args[1] == "view")
                    return Task.FromResult(CmdOk(OpenPrView(checks: new JsonArray(
                        new JsonObject { ["name"] = "ci", ["conclusion"] = "FAILURE" })).ToJsonString()));
                if (cmd == "git" && args.Contains("push")) Interlocked.Increment(ref pushes);
                if (cmd == "git" && args.Contains("rev-parse")) return Task.FromResult(CmdOk("advanced\n"));
                return Task.FromResult(CmdOk());
            });

        Assert.True((await world.Orchestra.FixPullRequestAsync("alpha", 60))["started"]!.GetValue<bool>());
        var context = await SettleAsync(world.Orchestra, "alpha");
        Assert.Equal(0, pushes);
        Assert.Equal("failed", Text(context["fixes"]![0]!["result"]));
        var reason = Text(context["fixes"]![0]!["text"]);
        Assert.Contains(outcome switch
        {
            "missing" => "missing worker exit record",
            "malformed" => "malformed worker exit record",
            "nonzero" => "nonzero worker exit",
            "failed" => "worker result FAILED",
            _ => "uncorrelated or invalid worker completion"
        }, reason);
    }

    [Fact]
    public async Task Stop_during_result_inspection_blocks_later_push()
    {
        var checking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pushes = 0;
        var headReads = 0;
        using var world = new Harness(
            spawnWorker: info =>
            {
                CompleteWorker(info);
                return new JsonObject { ["pid"] = 332 };
            },
            isProcessAlive: _ => false,
            runCommand: async (cmd, args, _) =>
            {
                if (cmd == "gh" && args.Count > 1 && args[0] == "pr" && args[1] == "view")
                    return CmdOk(OpenPrView(checks: new JsonArray(
                        new JsonObject { ["name"] = "ci", ["conclusion"] = "FAILURE" })).ToJsonString());
                if (cmd == "git" && args.FirstOrDefault() == "status")
                {
                    checking.TrySetResult();
                    await release.Task;
                    return CmdOk();
                }
                if (cmd == "git" && args.FirstOrDefault() == "push") Interlocked.Increment(ref pushes);
                if (cmd == "git" && args.FirstOrDefault() == "rev-parse")
                    return CmdOk(Interlocked.Increment(ref headReads) == 1 ? "before\n" : "after\n");
                return CmdOk();
            });

        Assert.True((await world.Orchestra.FixPullRequestAsync("alpha", 61))["started"]!.GetValue<bool>());
        await checking.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(world.Orchestra.StopPullRequestFix("alpha", 61)["ok"]!.GetValue<bool>());
        release.TrySetResult();
        var context = await SettleAsync(world.Orchestra, "alpha");
        Assert.Equal(0, pushes);
        Assert.Equal("stopped", Text(context["fixes"]![0]!["result"]));
    }

    sealed class Harness : IDisposable
    {
        public ProjectPrerequisiteReport Tools = new(null, ProjectPrerequisiteState.Ready, [], [], "linux", "2026-01-01T00:00:00.000Z");
        public readonly List<string?> ToolChecks = [];
        public string Dir { get; } = Path.Combine(Path.GetTempPath(), "planwharf-pr-" + Guid.NewGuid().ToString("N"));
        public string ProjectFolder { get; }
        public Orchestrator Orchestra { get; }

        public Harness(
            JsonArray? models = null,
            Func<CancellationToken, Task<NotebookPlan>>? readPlan = null,
            Func<string, IReadOnlyList<string>, JsonObject?, Task<JsonObject>>? runCommand = null,
            Func<JsonObject, JsonObject>? spawnWorker = null,
            Func<int, bool>? isProcessAlive = null,
            Func<int, bool>? killWorker = null,
            Func<CancellationToken, Task<JsonArray>>? fetchPlans = null,
            Func<string>? now = null,
            bool omitDir = false)
        {
            ProjectFolder = Path.Combine(Dir, "project");
            Directory.CreateDirectory(ProjectFolder);
            Orchestra = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = omitDir ? null : Dir,
                SessionId = "session-pr",
                // Job 75a: the fake worktree is not on disk; the tools check is a seam here.
                CheckPrerequisites = (folder, _) => { lock (ToolChecks) ToolChecks.Add(folder); return Task.FromResult(Tools); },
                Now = now ?? (() => "2026-01-01T00:00:00.000Z"),
                ReadPlan = readPlan ?? (_ => Task.FromResult(new NotebookPlan([
                    new NotebookProject("alpha", "Alpha", ProjectFolder, "owner/repo")
                ]))),
                Attempts = AttemptEngine.Create(Path.Combine(Dir, "attempts")),
                Models = models ?? new JsonArray(Model("builder", "Builder", "codex", "premium", cli: "gpt-builder")),
                RunCommand = runCommand is null ? null : (cmd, args, opts) =>
                    cmd == "git" && args.Count > 1 && args[0] == "remote" && args[1] == "get-url"
                        ? Task.FromResult(CmdOk("https://github.com/owner/repo.git"))
                        : runCommand(cmd, args, opts),
                SpawnWorker = spawnWorker,
                IsProcessAlive = isProcessAlive,
                KillWorker = killWorker,
                FetchPlans = fetchPlans,
                PlansTtlMs = 0
            });
        }

        public void Dispose()
        {
            try { Directory.Delete(Dir, true); } catch { }
        }
    }

    [Fact]
    public void RememberPullRequest_attaches_to_the_current_work_and_survives_reload()
    {
        using var world = new Harness();
        var mega = new JsonObject
        {
            ["id"] = "mega-1", ["projectId"] = "alpha", ["title"] = "Current goal",
            ["createdAt"] = "2026-01-01T00:00:00.000Z"
        };
        ((JsonArray)world.Orchestra.Store["execution"]!["megaTasks"]!).Add(mega);

        var result = world.Orchestra.RememberPullRequest("alpha", 13, "https://github.com/owner/repo/pull/13");

        Assert.True(result["ok"]?.GetValue<bool>());
        Assert.Equal(13, mega["pullRequest"]?.GetValue<int>());
        Assert.Equal("https://github.com/owner/repo/pull/13", Text(mega["pullRequestUrl"]));
        world.Orchestra.Persist();

        var reloadedOrchestra = Orchestrator.Create(new OrchestratorOptions
        {
            Dir = world.Dir,
            SessionId = "session-pr",
            CheckPrerequisites = (folder, _) => Task.FromResult(world.Tools),
            Now = () => "2026-01-01T00:00:00.000Z",
            ReadPlan = _ => Task.FromResult(new NotebookPlan([
                new NotebookProject("alpha", "Alpha", world.ProjectFolder, "owner/repo")
            ])),
            Attempts = AttemptEngine.Create(Path.Combine(world.Dir, "attempts-reload")),
            Models = new JsonArray(new JsonObject { ["id"] = "builder", ["enabled"] = true, ["available"] = true })
        });

        var context = reloadedOrchestra.PullRequestContext("alpha");
        Assert.Equal(13, context["works"]![0]!["number"]?.GetValue<int>());
        Assert.Equal("Current goal", Text(context["works"]![0]!["goal"]));
    }

    [Fact]
    public void FailingChecksWork_formats_excerpts_missing_logs_and_non_github_jobs()
    {
        using var world = new Harness();
        var fix = new JsonObject
        {
            ["failing"] = new JsonArray("build (macos-latest, osx-arm64)", "offline", "ci/circleci"),
            ["logs"] = new JsonArray(
                new JsonObject { ["name"] = "build (macos-latest, osx-arm64)", ["jobId"] = "42", ["excerpt"] = "Expected: \"/var/folders\"\nActual:   \"/private/var/folders\"" },
                new JsonObject { ["name"] = "offline", ["jobId"] = "43", ["excerpt"] = "" },
                new JsonObject { ["name"] = "ci/circleci", ["jobId"] = null, ["excerpt"] = "" })
        };

        var detail = world.Orchestra.FailingChecksWork(5, fix);

        Assert.Contains("These checks fail on the pull request: build (macos-latest, osx-arm64), offline, ci/circleci.", detail);
        Assert.Contains("Planwharf read the log of build (macos-latest, osx-arm64). The lines that name the failure:\n```\nExpected: \"/var/folders\"\nActual:   \"/private/var/folders\"\n```\nThe whole log: `gh run view --job 42 --log-failed`.", detail);
        Assert.Contains("Planwharf could not read the log of offline: try `gh run view --job 43 --log-failed`.", detail);
        Assert.Contains("ci/circleci is not a GitHub Actions job: read it with `gh pr checks 5`.", detail);
        Assert.Contains("another operating system", detail);
        Assert.DoesNotContain("`gh run view --log-failed`", detail);
    }

    [Fact]
    public async Task FixPullRequestAsync_validates_inputs_and_releases_lock_when_folder_is_missing()
    {
        using var noDir = new Harness(omitDir: true, spawnWorker: _ => new JsonObject { ["pid"] = 1 });
        var noDirResult = await noDir.Orchestra.FixPullRequestAsync("alpha", 1);
        Assert.False(noDirResult["ok"]!.GetValue<bool>());
        Assert.Equal("Background fixes need the engine data folder.", Text(noDirResult["reason"]));

        using var noSpawn = new Harness(spawnWorker: null);
        var noSpawnResult = await noSpawn.Orchestra.FixPullRequestAsync("alpha", 1);
        Assert.False(noSpawnResult["ok"]!.GetValue<bool>());
        Assert.Equal("Background fixes need the engine data folder.", Text(noSpawnResult["reason"]));

        var folder = "";
        using var world = new Harness(
            readPlan: _ => Task.FromResult(new NotebookPlan([
                new NotebookProject("alpha", "Alpha", folder, "owner/repo")
            ])),
            spawnWorker: _ => new JsonObject { ["pid"] = 1 },
            runCommand: (cmd, _, _) => Task.FromResult(cmd == "gh" ? CmdFail("not open") : CmdOk()));

        Assert.Equal("Pull request number required.", Text((await world.Orchestra.FixPullRequestAsync("alpha", 0))["reason"]));
        Assert.Equal("Pull request number required.", Text((await world.Orchestra.FixPullRequestAsync("alpha", -3))["reason"]));
        Assert.Equal("Unusual project id.", Text((await world.Orchestra.FixPullRequestAsync("bad/id", 1))["reason"]));
        Assert.Equal("Unusual project id.", Text((await world.Orchestra.FixPullRequestAsync("", 1))["reason"]));
        Assert.Equal("Unusual project id.", Text((await world.Orchestra.FixPullRequestAsync(new string('a', 101), 1))["reason"]));

        var missingFolder = await world.Orchestra.FixPullRequestAsync("alpha", 4);
        Assert.False(missingFolder["ok"]!.GetValue<bool>());
        Assert.Equal("Project folder required.", Text(missingFolder["reason"]));

        folder = world.ProjectFolder;
        var retry = await world.Orchestra.FixPullRequestAsync("alpha", 4);
        Assert.True(retry["started"]?.GetValue<bool>());
        await SettleAsync(world.Orchestra, "alpha");
    }

    [Fact]
    public async Task FixPullRequestAsync_enforces_per_project_lock_runs_other_projects_and_clears_lock_on_read_error()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ghSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var throwOnRead = false;
        var reads = 0;

        using var world = new Harness(
            readPlan: _ =>
            {
                Interlocked.Increment(ref reads);
                if (throwOnRead) throw new InvalidOperationException("notebook busy");
                return Task.FromResult(new NotebookPlan([
                    new NotebookProject("alpha", "Alpha", Path.GetTempPath(), "owner/repo"),
                    new NotebookProject("beta", "Beta", Path.GetTempPath(), "owner/repo")
                ]));
            },
            spawnWorker: _ => new JsonObject { ["pid"] = 1 },
            runCommand: async (cmd, args, opts) =>
            {
                if (cmd == "gh" && args.Count >= 3 && args[2] == "1")
                {
                    ghSeen.TrySetResult();
                    await gate.Task;
                    return CmdOk(new JsonObject { ["state"] = "CLOSED", ["headRefName"] = "feat/x", ["baseRefName"] = "main" }.ToJsonString());
                }
                return CmdOk(new JsonObject { ["state"] = "CLOSED", ["headRefName"] = "feat/x", ["baseRefName"] = "main" }.ToJsonString());
            });

        var startAlpha1 = await world.Orchestra.FixPullRequestAsync("alpha", 1);
        Assert.True(startAlpha1["ok"]!.GetValue<bool>());
        Assert.True(startAlpha1["started"]!.GetValue<bool>());
        await ghSeen.Task;

        var sameAlpha1 = await world.Orchestra.FixPullRequestAsync("alpha", 1);
        Assert.True(sameAlpha1["ok"]!.GetValue<bool>());
        Assert.False(sameAlpha1["started"]!.GetValue<bool>());
        Assert.Equal("#1 is already being fixed.", Text(sameAlpha1["reason"]));

        var otherAlpha2 = await world.Orchestra.FixPullRequestAsync("alpha", 2);
        Assert.False(otherAlpha2["ok"]!.GetValue<bool>());
        Assert.Equal("A fix is already running.", Text(otherAlpha2["reason"]));

        var beta5 = await world.Orchestra.FixPullRequestAsync("beta", 5);
        Assert.True(beta5["started"]!.GetValue<bool>());

        var fixingAlpha = world.Orchestra.PullRequestContext("alpha")["fixing"] as JsonArray;
        Assert.Single(fixingAlpha!);
        Assert.Equal(1, fixingAlpha![0]!["number"]!.GetValue<int>());

        gate.TrySetResult();
        var settledAlpha = await SettleAsync(world.Orchestra, "alpha");
        await SettleAsync(world.Orchestra, "beta");
        Assert.Contains("not open", Text(settledAlpha["fixes"]![0]!["text"]));

        throwOnRead = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => world.Orchestra.FixPullRequestAsync("alpha", 3));
        throwOnRead = false;

        var retryAfterError = await world.Orchestra.FixPullRequestAsync("alpha", 3);
        Assert.True(retryAfterError["started"]!.GetValue<bool>());
        await SettleAsync(world.Orchestra, "alpha");
    }

    [Fact]
    public async Task FixPullRequestAsync_reruns_cancelled_checks_without_calling_worker_and_reports_refused_reruns()
    {
        var rerunIds = new List<string>();
        var spawned = new List<string>();
        var allowRerun = true;

        using var world = new Harness(
            spawnWorker: info => { spawned.Add(Text(info["worker"]?["id"])); return new JsonObject { ["pid"] = 77 }; },
            isProcessAlive: _ => false,
            runCommand: (cmd, args, _) =>
            {
                if (cmd == "gh" && args.Count > 1 && args[0] == "pr" && args[1] == "view")
                {
                    return Task.FromResult(CmdOk(OpenPrView(checks: new JsonArray(new JsonObject
                    {
                        ["name"] = "build (macos-latest, osx-x64)",
                        ["conclusion"] = "CANCELLED",
                        ["detailsUrl"] = "https://github.com/o/r/actions/runs/45276104247/job/138048197786"
                    })).ToJsonString()));
                }
                if (cmd == "gh" && args.Count >= 3 && args[0] == "run" && args[1] == "rerun")
                {
                    rerunIds.Add(args[2]);
                    return Task.FromResult(allowRerun ? CmdOk() : CmdFail("forbidden"));
                }
                if (cmd == "git" && args.Count > 0 && args[0] == "rev-parse")
                    return Task.FromResult(CmdOk("abc\n"));
                return Task.FromResult(CmdOk());
            });

        Assert.True((await world.Orchestra.FixPullRequestAsync("alpha", 218))["started"]!.GetValue<bool>());
        var ctx = await SettleAsync(world.Orchestra, "alpha");
        Assert.Equal(["45276104247"], rerunIds);
        Assert.Empty(spawned);
        var completed = TimelineEvents(world.Orchestra, "alpha").Last(e => Text(e["type"]) is "PR_FIX_COMPLETED" or "PR_FIX_FAILED");
        Assert.Equal("PR_FIX_COMPLETED", Text(completed["type"]));
        Assert.Contains("Ran again the check GitHub had cancelled (no free machine, not a fault in the code): build (macos-latest, osx-x64). Nothing in the code needed changing.", Text(completed["summary"]));
        Assert.Equal("no-change", Text(ctx["fixes"]![0]!["result"]));

        allowRerun = false;
        Assert.True((await world.Orchestra.FixPullRequestAsync("alpha", 219))["started"]!.GetValue<bool>());
        await SettleAsync(world.Orchestra, "alpha");
        var startedEvents = TimelineEvents(world.Orchestra, "alpha").Where(e => Text(e["type"]) == "PR_FIX_STARTED").ToList();
        Assert.Contains(startedEvents, e => Text(e["summary"]).Contains("running it again was refused: use Re-run failed jobs on GitHub.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task FixPullRequestAsync_checks_the_pull_request_worktree_tools_and_spawns_nothing_when_missing()
    {
        var spawned = 0;
        using var world = new Harness(
            models: new JsonArray(Model("gpt-6-luna", "GPT-6 Luna", "codex", "light")),
            spawnWorker: info => { spawned++; return new JsonObject { ["pid"] = 0 }; },
            isProcessAlive: _ => false,
            runCommand: (cmd, args, _) =>
            {
                if (cmd == "gh" && args.Count > 1 && args[0] == "pr" && args[1] == "view")
                    return Task.FromResult(CmdOk(OpenPrView(checks: new JsonArray(new JsonObject
                    {
                        ["context"] = "ci/circleci",
                        ["state"] = "FAILURE"
                    })).ToJsonString()));
                if (cmd == "git" && args.Count > 0 && args[0] == "rev-parse")
                    return Task.FromResult(CmdOk("abc\n"));
                return Task.FromResult(CmdOk());
            });
        var tool = new PrerequisiteToolReport("dotnet", PrerequisiteProbeStatus.Missing, ["App/App.csproj"], "net10.0", null,
            "executable-missing", new PrerequisiteInstallGuidance("sudo apt install dotnet-sdk-10.0", "https://dotnet.microsoft.com/download/dotnet", "install-then-check-again"));
        world.Tools = new ProjectPrerequisiteReport(null, ProjectPrerequisiteState.Blocked, [tool], [], "linux", "2026-01-01T00:00:00.000Z");

        Assert.True((await world.Orchestra.FixPullRequestAsync("alpha", 10))["started"]!.GetValue<bool>());
        var blocked = await SettleAsync(world.Orchestra, "alpha");
        Assert.Equal(0, spawned);
        Assert.Contains("dotnet is missing", Text(blocked["fixes"]![0]!["text"]));
        Assert.Equal("failed", Text(blocked["fixes"]![0]!["result"]));
        // The check ran on the pull request's own worktree, not on the project folder.
        Assert.Contains(world.ToolChecks, folder => folder is not null && folder.Contains("worktrees", StringComparison.Ordinal));
        Assert.DoesNotContain(world.ToolChecks, folder => folder == world.ProjectFolder);
    }

    [Fact]
    public async Task FixPullRequestAsync_fails_when_worker_does_not_start_exits_without_result_or_changes_nothing()
    {
        var spawnMode = "no-pid";
        var alive = false;

        using var world = new Harness(
            models: new JsonArray(Model("gpt-6-luna", "GPT-6 Luna", "codex", "light")),
            spawnWorker: info =>
            {
                if (spawnMode == "no-pid") return new JsonObject { ["pid"] = 0 };
                if (spawnMode == "write-exit")
                {
                    CompleteWorker(info);
                }
                return new JsonObject { ["pid"] = 9 };
            },
            isProcessAlive: _ => alive,
            runCommand: (cmd, args, _) =>
            {
                if (cmd == "gh" && args.Count > 1 && args[0] == "pr" && args[1] == "view")
                {
                    return Task.FromResult(CmdOk(OpenPrView(checks: new JsonArray(new JsonObject
                    {
                        ["context"] = "ci/circleci",
                        ["state"] = "FAILURE"
                    })).ToJsonString()));
                }
                if (cmd == "git" && args.Count > 0 && args[0] == "rev-parse")
                    return Task.FromResult(CmdOk("abc\n"));
                return Task.FromResult(CmdOk());
            });

        Assert.True((await world.Orchestra.FixPullRequestAsync("alpha", 10))["started"]!.GetValue<bool>());
        var noPid = await SettleAsync(world.Orchestra, "alpha");
        Assert.Equal("Pull request #10 was not fixed: GPT-6 Luna did not start.", Text(noPid["fixes"]![0]!["text"]));

        spawnMode = "no-exit";
        alive = false;
        Assert.True((await world.Orchestra.FixPullRequestAsync("alpha", 11))["started"]!.GetValue<bool>());
        var stoppedEarly = await SettleAsync(world.Orchestra, "alpha");
        Assert.Contains("missing worker exit record", Text(stoppedEarly["fixes"]![1]!["text"]));

        spawnMode = "write-exit";
        Assert.True((await world.Orchestra.FixPullRequestAsync("alpha", 12))["started"]!.GetValue<bool>());
        var unchanged = await SettleAsync(world.Orchestra, "alpha");
        Assert.Equal("failed", Text(unchanged["fixes"]![2]!["result"]));
        Assert.Equal("Pull request #12 was not fixed: GPT-6 Luna changed nothing, and ci/circleci still fails.", Text(unchanged["fixes"]![2]!["text"]));
    }

    [Fact]
    public async Task FixPullRequestAsync_falls_back_on_refusal_records_credits_and_explains_left_out_models()
    {
        var launched = new List<string>();
        var head = "abc";
        var models = new JsonArray(
            Model("fable", "Fable 5.2", "claude", "premium", cli: "claude-fable-5-2"),
            Model("astra", "GPT-6 Astra", "codex", "premium", cli: "gpt-6-astra"));

        using var fallbackWorld = new Harness(
            models: (JsonArray)models.DeepClone(),
            fetchPlans: _ => Task.FromResult(new JsonArray()),
            spawnWorker: info =>
            {
                var id = Text(info["worker"]?["id"]);
                launched.Add(id);
                var logPath = Text(info["logPath"]);
                var exitPath = Text(info["exitPath"]);
                Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
                File.WriteAllText(logPath, id == "fable"
                    ? "claude CLI failed (provider): Fable 5.2 requires usage credits. Switch to another model, or manage usage credits at https://claude.ai/settings/usage, to continue.\n"
                    : "resolved\n");
                CompleteWorker(info, id == "fable" ? "FAILED" : "COMPLETE", id == "fable" ? 1 : 0);
                if (id != "fable") head = "def";
                return new JsonObject { ["pid"] = 4000 + launched.Count };
            },
            isProcessAlive: _ => false,
            runCommand: (cmd, args, _) =>
            {
                if (cmd == "gh" && args.Count > 1 && args[0] == "pr" && args[1] == "view")
                    return Task.FromResult(CmdOk(OpenPrView(checks: new JsonArray(new JsonObject { ["name"] = "ci", ["conclusion"] = "FAILURE" })).ToJsonString()));
                if (cmd == "git" && args.Count > 0 && args[0] == "rev-parse")
                    return Task.FromResult(CmdOk(head + "\n"));
                return Task.FromResult(CmdOk());
            });

        Assert.True((await fallbackWorld.Orchestra.FixPullRequestAsync("alpha", 196))["started"]!.GetValue<bool>());
        await SettleAsync(fallbackWorld.Orchestra, "alpha");

        Assert.Equal(["fable", "astra"], launched);
        var events = TimelineEvents(fallbackWorld.Orchestra, "alpha");
        Assert.Contains(events, e => Text(e["summary"]).Contains("Fable 5.2 refused the work", StringComparison.Ordinal));
        var end = events.Last(e => Text(e["type"]) is "PR_FIX_COMPLETED" or "PR_FIX_FAILED");
        Assert.Equal("PR_FIX_COMPLETED", Text(end["type"]));
        Assert.Contains("GPT-6 Astra fixed pull request #196", Text(end["summary"]));
        Assert.True(fallbackWorld.Orchestra.Store["creditsNeeded"]?["fable"] is JsonObject);
        Assert.NotNull(ProviderRefusal.ActiveRefusal(fallbackWorld.Orchestra.Store, "fable", DateTimeOffset.Parse("2026-01-01T00:00:00.000Z").ToUnixTimeMilliseconds()));

        var leftOutLaunched = new List<string>();
        using var blockedWorld = new Harness(
            models: (JsonArray)models.DeepClone(),
            fetchPlans: _ => Task.FromResult(new JsonArray(new JsonObject
            {
                ["id"] = "codex",
                ["label"] = "ChatGPT",
                ["readable"] = true,
                ["leftPct"] = 10,
                ["windows"] = new JsonArray(new JsonObject { ["name"] = "5 hours", ["leftPct"] = 10 })
            })),
            spawnWorker: info =>
            {
                leftOutLaunched.Add(Text(info["worker"]?["id"]));
                var logPath = Text(info["logPath"]);
                var exitPath = Text(info["exitPath"]);
                Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
                File.WriteAllText(logPath, "claude CLI failed (provider): Fable 5.2 requires usage credits.\n");
                CompleteWorker(info, "FAILED", 1);
                return new JsonObject { ["pid"] = 4100 };
            },
            isProcessAlive: _ => false,
            runCommand: (cmd, args, _) =>
            {
                if (cmd == "gh" && args.Count > 1 && args[0] == "pr" && args[1] == "view")
                    return Task.FromResult(CmdOk(OpenPrView(checks: new JsonArray(new JsonObject { ["name"] = "ci", ["conclusion"] = "FAILURE" })).ToJsonString()));
                if (cmd == "git" && args.Count > 0 && args[0] == "rev-parse")
                    return Task.FromResult(CmdOk("abc\n"));
                return Task.FromResult(CmdOk());
            });

        await blockedWorld.Orchestra.TickAsync("alpha");
        Assert.True((await blockedWorld.Orchestra.FixPullRequestAsync("alpha", 197))["started"]!.GetValue<bool>());
        await SettleAsync(blockedWorld.Orchestra, "alpha");

        Assert.Equal(["fable"], leftOutLaunched);
        var failed = TimelineEvents(blockedWorld.Orchestra, "alpha").Last(e => Text(e["type"]) is "PR_FIX_COMPLETED" or "PR_FIX_FAILED");
        Assert.Equal("PR_FIX_FAILED", Text(failed["type"]));
        Assert.Contains("Fable 5.2 refused the work, and no other model with the Build role can take it (GPT-6 Astra: under its limit (10% left)). Nothing was pushed.", Text(failed["summary"]));
    }

    [Fact]
    public async Task FixPullRequestAsync_obeys_saving_mode_and_captures_mode_at_click()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ghSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var launched = new List<string>();
        var fable = Model("fable", "Claude Fable", "codex", "premium", cli: "gpt-6-fable");
        fable["plan"] = "flag";
        var haiku = Model("haiku", "Claude Haiku", "codex", "light", cli: "gpt-6-haiku");
        haiku["plan"] = "light";

        using var world = new Harness(
            models: new JsonArray(fable, haiku),
            fetchPlans: _ => Task.FromResult(new JsonArray(
                new JsonObject { ["id"] = "flag", ["readable"] = true, ["leftPct"] = 90 },
                new JsonObject { ["id"] = "light", ["readable"] = true, ["leftPct"] = 80 })),
            spawnWorker: info =>
            {
                launched.Add(Text(info["worker"]?["id"]));
                var exitPath = Text(info["exitPath"]);
                Directory.CreateDirectory(Path.GetDirectoryName(exitPath)!);
                File.WriteAllText(exitPath, "{}");
                return new JsonObject { ["pid"] = 900 };
            },
            isProcessAlive: _ => false,
            runCommand: async (cmd, args, _) =>
            {
                if (cmd == "gh" && args.Count > 1 && args[0] == "pr" && args[1] == "view")
                {
                    if (args.Count > 2 && args[2] == "4")
                    {
                        ghSeen.TrySetResult();
                        await gate.Task;
                    }
                    return CmdOk(OpenPrView(checks: new JsonArray(new JsonObject { ["name"] = "ci", ["conclusion"] = "FAILURE" })).ToJsonString());
                }
                if (cmd == "git" && args.Count > 0 && args[0] == "rev-parse")
                    return CmdOk("abc\n");
                return CmdOk();
            });

        world.Orchestra.SetSavingMode("alpha", "normal");
        var pending = world.Orchestra.FixPullRequestAsync("alpha", 4);
        await ghSeen.Task;
        world.Orchestra.SetSavingMode("alpha", "ultra-safe");
        gate.TrySetResult();

        Assert.True((await pending)["started"]!.GetValue<bool>());
        await SettleAsync(world.Orchestra, "alpha");
        Assert.Equal(["fable"], launched);
        Assert.Contains(TimelineEvents(world.Orchestra, "alpha"), e => Text(e["summary"]).Contains("Claude Fable is fixing pull request #4", StringComparison.Ordinal));

        var blockedFable = Model("fable", "Claude Fable", "codex", "premium", cli: "gpt-6-fable");
        blockedFable["plan"] = "flag";
        using var blockedOnly = new Harness(
            models: new JsonArray(blockedFable),
            fetchPlans: _ => Task.FromResult(new JsonArray(new JsonObject { ["id"] = "flag", ["readable"] = true, ["leftPct"] = 90 })),
            spawnWorker: _ => { Assert.Fail("Worker should not start when saving mode leaves no model."); return new JsonObject { ["pid"] = 1 }; },
            isProcessAlive: _ => false,
            runCommand: (cmd, args, _) =>
            {
                if (cmd == "gh") return Task.FromResult(CmdOk(OpenPrView(checks: new JsonArray(new JsonObject { ["name"] = "ci", ["conclusion"] = "FAILURE" })).ToJsonString()));
                if (cmd == "git" && args.Count > 0 && args[0] == "rev-parse") return Task.FromResult(CmdOk("abc\n"));
                return Task.FromResult(CmdOk());
            });
        blockedOnly.Orchestra.SetSavingMode("alpha", "ultra-safe");
        Assert.True((await blockedOnly.Orchestra.FixPullRequestAsync("alpha", 7))["started"]!.GetValue<bool>());
        await SettleAsync(blockedOnly.Orchestra, "alpha");
        var blockedEvent = TimelineEvents(blockedOnly.Orchestra, "alpha").Last(e => Text(e["type"]) == "PR_FIX_FAILED");
        Assert.Contains("Ultra safe allows no model", Text(blockedEvent["summary"]));
        Assert.Contains("leaves out Claude Fable", Text(blockedEvent["summary"]));
    }

    [Fact]
    public async Task StopPullRequestFix_while_the_worker_starts_ends_it_once_it_has_a_process()
    {
        var killed = new List<int>();
        Orchestrator? orchestra = null;
        using var world = new Harness(
            models: new JsonArray(Model("astra", "GPT-6 Astra", "codex", "premium", cli: "gpt-6-astra")),
            spawnWorker: info =>
            {
                var logPath = Text(info["logPath"]);
                Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
                File.WriteAllText(logPath, "working\n");
                // The owner presses Stop before the process id is known.
                Assert.True(orchestra!.StopPullRequestFix("alpha", 7)["ok"]!.GetValue<bool>());
                return new JsonObject { ["pid"] = 5151 };
            },
            isProcessAlive: pid => !killed.Contains(pid),
            killWorker: pid => { killed.Add(pid); return true; },
            runCommand: (cmd, args, _) =>
            {
                if (cmd == "gh")
                    return Task.FromResult(CmdOk(OpenPrView(checks: new JsonArray(new JsonObject { ["name"] = "ci", ["conclusion"] = "FAILURE" })).ToJsonString()));
                if (cmd == "git" && args.Count > 0 && args[0] == "rev-parse")
                    return Task.FromResult(CmdOk("abc\n"));
                return Task.FromResult(CmdOk());
            });
        orchestra = world.Orchestra;
        Assert.True((await world.Orchestra.FixPullRequestAsync("alpha", 7))["started"]!.GetValue<bool>());
        var settled = await SettleAsync(world.Orchestra, "alpha");
        Assert.Empty((settled["fixing"] as JsonArray)!);
        Assert.Equal([5151], killed);
    }

    [Fact]
    public async Task StopPullRequestFix_kills_worker_sets_stopping_stage_and_skips_finish()
    {
        var alive = new HashSet<int>();
        var killed = new List<int>();
        var finishCalls = 0;

        using var world = new Harness(
            models: new JsonArray(Model("astra", "GPT-6 Astra", "codex", "premium", cli: "gpt-6-astra")),
            spawnWorker: info =>
            {
                var logPath = Text(info["logPath"]);
                Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
                File.WriteAllText(logPath, "working\n");
                alive.Add(4242);
                return new JsonObject { ["pid"] = 4242 };
            },
            isProcessAlive: pid => alive.Contains(pid),
            killWorker: pid => { killed.Add(pid); alive.Remove(pid); return true; },
            runCommand: (cmd, args, _) =>
            {
                if (cmd == "gh")
                    return Task.FromResult(CmdOk(OpenPrView(checks: new JsonArray(new JsonObject { ["name"] = "ci", ["conclusion"] = "FAILURE" })).ToJsonString()));
                if (cmd == "git" && args.Count > 0 && args[0] == "push")
                    Interlocked.Increment(ref finishCalls);
                if (cmd == "git" && args.Count > 0 && args[0] == "rev-parse")
                    return Task.FromResult(CmdOk("abc\n"));
                return Task.FromResult(CmdOk());
            });

        Assert.False(world.Orchestra.StopPullRequestFix("alpha", 99)["ok"]!.GetValue<bool>());
        Assert.Equal("No fix of #99 is running.", Text(world.Orchestra.StopPullRequestFix("alpha", 99)["reason"]));

        Assert.True((await world.Orchestra.FixPullRequestAsync("alpha", 7))["started"]!.GetValue<bool>());
        var deadline = Environment.TickCount64 + 10000;
        while (Environment.TickCount64 < deadline)
        {
            var fixing = world.Orchestra.PullRequestContext("alpha")["fixing"] as JsonArray;
            if (fixing is { Count: > 0 } && !string.IsNullOrEmpty(Text(fixing[0]!["model"]))) break;
            await Task.Delay(25);
        }

        var stopResult = world.Orchestra.StopPullRequestFix("alpha", 7);
        Assert.True(stopResult["ok"]!.GetValue<bool>());
        // Stop can land while the worker is starting (a slow CI machine did): it is then ended right after it starts.
        for (var waited = 0; killed.Count == 0 && waited < 5000; waited += 10) await Task.Delay(10);
        Assert.Equal([4242], killed);

        var settled = await SettleAsync(world.Orchestra, "alpha");
        Assert.Empty((settled["fixing"] as JsonArray)!);
        Assert.Equal(0, finishCalls);
        var failed = TimelineEvents(world.Orchestra, "alpha").Last(e => Text(e["type"]) is "PR_FIX_COMPLETED" or "PR_FIX_FAILED");
        Assert.Equal("PR_FIX_FAILED", Text(failed["type"]));
        Assert.Equal("Pull request #7: you stopped the fix. Nothing was pushed.", Text(failed["summary"]));

        Assert.True((await world.Orchestra.FixPullRequestAsync("alpha", 7))["started"]!.GetValue<bool>());
        world.Orchestra.StopPullRequestFix("alpha", 7);
        await SettleAsync(world.Orchestra, "alpha");
    }

    static string RunGit(string cwd, params string[] args)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = cwd,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        foreach (var key in start.Environment.Keys.Cast<string>().Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GIT_AUTHOR_NAME"] = "t";
        start.Environment["GIT_AUTHOR_EMAIL"] = "t@t";
        start.Environment["GIT_COMMITTER_NAME"] = "t";
        start.Environment["GIT_COMMITTER_EMAIL"] = "t@t";
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args)} failed: {stderr}");
        return stdout.Trim();
    }

    static async Task<PrCommandResult> RunRealGitCommandAsync(string folder, string command, string[] arguments)
    {
        var start = new ProcessStartInfo(command)
        {
            WorkingDirectory = folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var arg in arguments) start.ArgumentList.Add(arg);
        foreach (var key in start.Environment.Keys.Cast<string>().Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return new PrCommandResult(process.ExitCode, await stdout, await stderr);
    }

    static (string Remote, string Folder) CreateGitPair(string root, string name)
    {
        var remote = Path.Combine(root, name + "-remote.git");
        var folder = Path.Combine(root, name + "-folder");
        Directory.CreateDirectory(root);
        RunGit(root, "init", "-q", "--bare", "-b", "main", remote);
        RunGit(root, "clone", "-q", remote, folder);
        RunGit(folder, "config", "user.name", "t");
        RunGit(folder, "config", "user.email", "t@t");
        File.WriteAllText(Path.Combine(folder, "notes.md"), "one\n");
        RunGit(folder, "add", ".");
        RunGit(folder, "commit", "-q", "-m", "start");
        RunGit(folder, "push", "-q", "origin", "main");
        RunGit(folder, "switch", "-q", "-c", "feat/x");
        File.WriteAllText(Path.Combine(folder, "notes.md"), "one\nfrom branch\n");
        RunGit(folder, "commit", "-q", "-am", "branch");
        RunGit(folder, "push", "-q", "origin", "feat/x");
        RunGit(folder, "switch", "-q", "main");
        return (remote, folder);
    }

    [Fact]
    public async Task FixPullRequestAsync_keeps_local_commit_on_push_refusal_cleans_other_worktrees_and_bridges_null_runCommand()
    {
        var root = Path.Combine(Path.GetTempPath(), "planwharf-pr-git-" + Guid.NewGuid().ToString("N"));
        try
        {
            var (leftRemote, leftFolder) = CreateGitPair(root, "left");
            var (rightRemote, rightFolder) = CreateGitPair(root, "right");
            var leftTipBefore = RunGit(leftRemote, "rev-parse", "feat/x");
            var rightTipBefore = RunGit(rightRemote, "rev-parse", "feat/x");

            var otherClone = Path.Combine(root, "other-clone");
            RunGit(root, "clone", "-q", leftRemote, otherClone);
            RunGit(otherClone, "config", "user.name", "other");
            RunGit(otherClone, "config", "user.email", "other@t");
            RunGit(otherClone, "switch", "-q", "feat/x");

            var worktreesByProject = new Dictionary<string, string>(StringComparer.Ordinal);
            var dir = Path.Combine(root, "data");
            var orchestra = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir,
                SessionId = "session-git",
                Now = () => "2026-01-01T00:00:00.000Z",
                ReadPlan = _ => Task.FromResult(new NotebookPlan([
                    new NotebookProject("left", "Left", leftFolder, "owner/left"),
                    new NotebookProject("right", "Right", rightFolder, "owner/right")
                ])),
                Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                Models = new JsonArray(Model("gpt-6-luna", "GPT-6 Luna", "codex", "light", cli: "gpt-6-luna")),
                RunCommand = async (cmd, args, opts) =>
                {
                    var cwd = Text(opts?["cwd"]);
                    if (cmd == "gh")
                    {
                        var view = OpenPrView(checks: new JsonArray(new JsonObject { ["name"] = "ci", ["conclusion"] = "FAILURE" }));
                        view["headRepository"] = cwd == leftFolder ? leftRemote : rightRemote;
                        return CmdOk(view.ToJsonString());
                    }
                    var real = await RunRealGitCommandAsync(cwd, cmd, [.. args]);
                    return new JsonObject { ["status"] = real.Status, ["stdout"] = real.Stdout, ["stderr"] = real.Stderr };
                },
                SpawnWorker = info =>
                {
                    var projectId = Text(info["projectId"]);
                    var worktree = Text(info["folder"]);
                    lock (worktreesByProject) worktreesByProject[projectId] = worktree;
                    File.WriteAllText(Path.Combine(worktree, "fixed.md"), projectId + "\n");
                    RunGit(worktree, "add", "fixed.md");
                    RunGit(worktree, "commit", "-q", "-m", "local fix " + projectId);
                    if (projectId == "left")
                    {
                        // Advance remote branch right before FinishFix pushes, forcing a non-fast-forward refusal.
                        File.WriteAllText(Path.Combine(otherClone, "race.md"), "raced\n");
                        RunGit(otherClone, "add", "race.md");
                        RunGit(otherClone, "commit", "-q", "-am", "race");
                        RunGit(otherClone, "push", "-q", "origin", "feat/x");
                    }
                    CompleteWorker(info);
                    return new JsonObject { ["pid"] = 11 };
                },
                IsProcessAlive = _ => false
            });

            var startResults = await Task.WhenAll(
                orchestra.FixPullRequestAsync("left", 8),
                orchestra.FixPullRequestAsync("right", 5));
            Assert.True(startResults[0]["started"]!.GetValue<bool>());
            Assert.True(startResults[1]["started"]!.GetValue<bool>());

            var leftSettled = await SettleAsync(orchestra, "left", 30000);
            var rightSettled = await SettleAsync(orchestra, "right", 30000);

            var leftFix = leftSettled["fixes"]![0]!;
            Assert.Equal("push-refused", Text(leftFix["result"]));
            Assert.Contains("push was refused", Text(leftFix["text"]));
            Assert.Contains("The commit is saved locally.", Text(leftFix["text"]));
            Assert.NotEqual(leftTipBefore, RunGit(leftRemote, "rev-parse", "feat/x"));

            var rightFix = rightSettled["fixes"]![0]!;
            Assert.Equal("published", Text(rightFix["result"]));
            Assert.NotEqual(rightTipBefore, RunGit(rightRemote, "rev-parse", "feat/x"));
            Assert.Equal("right", RunGit(rightRemote, "show", "feat/x:fixed.md"));

            var leftWorktree = worktreesByProject["left"];
            var rightWorktree = worktreesByProject["right"];
            Assert.True(Directory.Exists(leftWorktree));
            Assert.Equal("left\n", File.ReadAllText(Path.Combine(leftWorktree, "fixed.md")));
            Assert.False(Directory.Exists(rightWorktree));

            // Null RunCommand falls back to `new PrCheck()`, failing cleanly in a non-PR repo.
            using var defaultPrWorld = new Harness(runCommand: null, spawnWorker: _ => new JsonObject { ["pid"] = 1 });
            Assert.True((await defaultPrWorld.Orchestra.FixPullRequestAsync("alpha", 999))["started"]!.GetValue<bool>());
            var defaultSettled = await SettleAsync(defaultPrWorld.Orchestra, "alpha", 15000);
            Assert.Equal("failed", Text(defaultSettled["fixes"]![0]!["result"]));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public async Task FixPullRequestAsync_handles_clean_merge_conflicts_prompt_normal_quota_empty_and_three_refusal_cap()
    {
        var head = "abc";
        var spawnedClean = 0;
        using var cleanWorld = new Harness(
            spawnWorker: _ => { Interlocked.Increment(ref spawnedClean); return new JsonObject { ["pid"] = 1 }; },
            runCommand: (cmd, args, _) =>
            {
                if (cmd == "gh") return Task.FromResult(CmdOk(OpenPrView().ToJsonString()));
                if (cmd == "git" && args.Count > 0 && args[0] == "rev-parse")
                {
                    var current = head;
                    head = "def";
                    return Task.FromResult(CmdOk(current + "\n"));
                }
                return Task.FromResult(CmdOk());
            });

        Assert.True((await cleanWorld.Orchestra.FixPullRequestAsync("alpha", 31))["started"]!.GetValue<bool>());
        var cleanSettled = await SettleAsync(cleanWorld.Orchestra, "alpha");
        Assert.Equal(0, spawnedClean);
        Assert.Equal("Pull request #31: merged main and pushed to feat/x.", Text(cleanSettled["fixes"]![0]!["text"]));

        using var emptyNormal = new Harness(
            models: new JsonArray(),
            spawnWorker: _ => new JsonObject { ["pid"] = 1 },
            runCommand: (cmd, args, _) =>
            {
                if (cmd == "gh") return Task.FromResult(CmdOk(OpenPrView(checks: new JsonArray(new JsonObject { ["name"] = "ci", ["conclusion"] = "FAILURE" })).ToJsonString()));
                if (cmd == "git" && args.Count > 0 && args[0] == "rev-parse") return Task.FromResult(CmdOk("abc\n"));
                return Task.FromResult(CmdOk());
            });
        Assert.True((await emptyNormal.Orchestra.FixPullRequestAsync("alpha", 32))["started"]!.GetValue<bool>());
        var emptySettled = await SettleAsync(emptyNormal.Orchestra, "alpha");
        Assert.Equal("Pull request #32 was not fixed: no model with the Build role in this project is above its quota limit.", Text(emptySettled["fixes"]![0]!["text"]));

        var refusalAttempts = new List<string>();
        var conflictDetail = "";
        using var capWorld = new Harness(
            models: new JsonArray(
                Model("m1", "M1", "codex", "premium", cli: "gpt-6-m1"),
                Model("m2", "M2", "codex", "premium", cli: "gpt-6-m2"),
                Model("m3", "M3", "codex", "premium", cli: "gpt-6-m3"),
                Model("m4", "M4", "codex", "premium", cli: "gpt-6-m4")),
            spawnWorker: info =>
            {
                refusalAttempts.Add(Text(info["worker"]?["id"]));
                conflictDetail = Text(info["job"]?["detail"]);
                var logPath = Text(info["logPath"]);
                var exitPath = Text(info["exitPath"]);
                Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
                File.WriteAllText(logPath, "rate limit reached\n");
                Directory.CreateDirectory(Path.GetDirectoryName(exitPath)!);
                File.WriteAllText(exitPath, "{}");
                return new JsonObject { ["pid"] = 500 + refusalAttempts.Count };
            },
            isProcessAlive: _ => false,
            runCommand: (cmd, args, _) =>
            {
                if (cmd == "gh") return Task.FromResult(CmdOk(OpenPrView().ToJsonString()));
                if (cmd == "git" && args.Count > 0 && args[0] == "merge") return Task.FromResult(CmdFail("conflict"));
                if (cmd == "git" && args.Count > 0 && args[0] == "diff") return Task.FromResult(CmdOk("notes.md\n"));
                if (cmd == "git" && args.Count > 0 && args[0] == "rev-parse") return Task.FromResult(CmdOk("abc\n"));
                return Task.FromResult(CmdOk());
            });

        Assert.True((await capWorld.Orchestra.FixPullRequestAsync("alpha", 33))["started"]!.GetValue<bool>());
        await SettleAsync(capWorld.Orchestra, "alpha");
        Assert.Equal(3, refusalAttempts.Count);
        Assert.Contains("The merge of origin/main into this branch stopped on conflicts in: notes.md.", conflictDetail);
    }

    [Fact]
    public async Task PullRequestContext_reports_live_activity_from_worker_log_while_fix_is_running()
    {
        var workerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishWorker = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exitPathSeen = "";

        using var world = new Harness(
            spawnWorker: info =>
            {
                var logPath = Text(info["logPath"]);
                exitPathSeen = Text(info["exitPath"]);
                Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
                File.WriteAllText(
                    logPath,
                    "{\"item\":{\"type\":\"command_execution\",\"command\":\"dotnet test Planwharf.Engine.Tests\",\"status\":\"in_progress\"}}\n");
                workerStarted.TrySetResult();
                return new JsonObject { ["pid"] = 701 };
            },
            isProcessAlive: _ => !finishWorker.Task.IsCompleted,
            runCommand: (cmd, args, _) =>
            {
                if (cmd == "gh")
                {
                    return Task.FromResult(CmdOk(OpenPrView(
                        checks: new JsonArray(new JsonObject { ["name"] = "ci", ["conclusion"] = "FAILURE" })).ToJsonString()));
                }
                if (cmd == "git" && args.Count > 0 && args[0] == "rev-parse") return Task.FromResult(CmdOk("abc\n"));
                return Task.FromResult(CmdOk());
            });

        Assert.True((await world.Orchestra.FixPullRequestAsync("alpha", 40))["started"]!.GetValue<bool>());
        await workerStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        string activity = "";
        var deadline = Environment.TickCount64 + 5000;
        while (Environment.TickCount64 < deadline)
        {
            var fixing = (world.Orchestra.PullRequestContext("alpha")["fixing"] as JsonArray)!;
            if (fixing.Count == 1)
            {
                activity = Text(fixing[0]!["activity"]);
                if (!string.IsNullOrEmpty(activity)) break;
            }
            await Task.Delay(20);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(exitPathSeen)!);
        File.WriteAllText(exitPathSeen, "{}");
        finishWorker.TrySetResult();
        await SettleAsync(world.Orchestra, "alpha");

        Assert.False(string.IsNullOrEmpty(activity));
        Assert.Contains("test", activity, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task StopPullRequestFix_requested_while_ReadPlan_is_pending_skips_PrepareFix()
    {
        var readPlanStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var planTcs = new TaskCompletionSource<NotebookPlan>(TaskCreationOptions.RunContinuationsAsynchronously);
        var commandCount = 0;

        using var world = new Harness(
            readPlan: _ =>
            {
                readPlanStarted.TrySetResult();
                return planTcs.Task;
            },
            spawnWorker: _ => new JsonObject { ["pid"] = 1 },
            runCommand: (cmd, _, _) =>
            {
                Interlocked.Increment(ref commandCount);
                return Task.FromResult(CmdOk(cmd == "gh" ? OpenPrView().ToJsonString() : ""));
            });

        var fixTask = world.Orchestra.FixPullRequestAsync("alpha", 41);
        await readPlanStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var stopReply = world.Orchestra.StopPullRequestFix("alpha", 41);
        Assert.True(stopReply["ok"]?.GetValue<bool>());

        planTcs.SetResult(new NotebookPlan([new NotebookProject("alpha", "Alpha", world.ProjectFolder, "owner/repo")]));
        var startReply = await fixTask;
        Assert.True(startReply["started"]?.GetValue<bool>());

        var settled = await SettleAsync(world.Orchestra, "alpha");
        Assert.Equal(0, Volatile.Read(ref commandCount));
        Assert.Equal("stopped", Text(settled["fixes"]![0]!["result"]));
        Assert.Equal("Pull request #41: you stopped the fix. Nothing was pushed.", Text(settled["fixes"]![0]!["text"]));
    }

    [Fact]
    public async Task RememberPullRequest_concurrent_with_background_fix_and_context_polls_preserves_state()
    {
        var spawnCount = 0;
        using var world = new Harness(
            spawnWorker: info =>
            {
                Interlocked.Increment(ref spawnCount);
                var logPath = Text(info["logPath"]);
                Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
                File.WriteAllText(logPath, "{\"item\":{\"type\":\"agent_message\",\"text\":\"Fixing ci failure\"}}\n");
                CompleteWorker(info);
                return new JsonObject { ["pid"] = 808 };
            },
            isProcessAlive: _ => false,
            runCommand: (cmd, args, _) =>
            {
                if (cmd == "gh")
                {
                    return Task.FromResult(CmdOk(OpenPrView(
                        checks: new JsonArray(new JsonObject { ["name"] = "ci", ["conclusion"] = "FAILURE" })).ToJsonString()));
                }
                if (cmd == "git" && args.Count > 0 && args[0] == "rev-parse")
                    return Task.FromResult(CmdOk(Volatile.Read(ref spawnCount) == 0 ? "abc\n" : "def\n"));
                return Task.FromResult(CmdOk());
            });

        ((JsonArray)world.Orchestra.Store["execution"]!["megaTasks"]!).Add(new JsonObject
        {
            ["id"] = "mega-concurrent",
            ["projectId"] = "alpha",
            ["title"] = "Concurrent PR goal",
            ["createdAt"] = "2026-01-01T00:00:00.000Z"
        });

        Assert.True((await world.Orchestra.FixPullRequestAsync("alpha", 42))["started"]!.GetValue<bool>());

        var tasks = new List<Task>();
        for (var i = 0; i < 8; i++)
        {
            var prNum = 100 + i;
            tasks.Add(Task.Run(() =>
            {
                for (var iter = 0; iter < 15; iter++)
                {
                    var remembered = world.Orchestra.RememberPullRequest("alpha", prNum, $"https://github.com/owner/repo/pull/{prNum}");
                    Assert.True(remembered["ok"]?.GetValue<bool>());
                    _ = world.Orchestra.PullRequestContext("alpha");
                }
            }));
        }
        await Task.WhenAll(tasks);

        var settled = await SettleAsync(world.Orchestra, "alpha");
        Assert.Equal("published", Text(settled["fixes"]![0]!["result"]));
        Assert.Single((settled["works"] as JsonArray)!);
    }
}
