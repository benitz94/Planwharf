using System.Text.Json.Nodes;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Engine.Tests;

// Job 74a: the size gate in the real approval paths, with a fake lead and fake workers.
public sealed class OrchestratorGoalSplittingTests
{
    const string Gold = "claude:claude-opus-5-5";
    const string FitsReply = """{"verdict":"fits","why":"One page.","areas":1,"files":1,"steps":1,"cases":0,"parts":[]}""";
    const string TooBigReply = """
        {"verdict":"too-big","why":"Engine, card and phone.","areas":4,"files":23,"steps":12,"cases":18,"parts":[
        {"title":"Assess the size","detail":"Judge before launch.","files":["engine/size.cs"],"dependsOn":[]},
        {"title":"Show the card","detail":"One line and a list.","files":["app/card.cs"],"dependsOn":[0]}]}
        """;

    static string Text(JsonNode? node) => Orchestrator.Text(node);

    sealed class FakeLead : OrchestratorLeadQuestions.ILeadModelAdapter
    {
        public List<OrchestratorLeadQuestions.LeadAskInvocation> SizeCalls { get; } = [];
        public string? WorkerSplit { get; set; }
        public Func<Task>? OnCrew { get; set; }
        public List<string> SplitQuestions { get; } = [];
        public Func<CancellationToken, Task<OrchestratorLeadQuestions.LeadSpokenResponse>> Reply { get; set; }
            = _ => Task.FromResult(Say(FitsReply));
        public static OrchestratorLeadQuestions.LeadSpokenResponse Say(string text) => new(text);
        public void Answer(string text) => Reply = _ => Task.FromResult(Say(text));

        public async ValueTask<OrchestratorLeadQuestions.LeadSpokenResponse> AskModelAsync(
            OrchestratorLeadQuestions.LeadAskInvocation invocation, CancellationToken cancellationToken = default)
        {
            // Other lead questions (the worker split, the crew choice) get an unusable answer unless a test sets one.
            if ((invocation.AskKey ?? "").StartsWith("auto:", StringComparison.Ordinal) && WorkerSplit is not null)
            {
                SplitQuestions.Add(invocation.Question);
                return Say(WorkerSplit);
            }
            if (OnCrew is not null && (invocation.AskKey ?? "").StartsWith("auto:", StringComparison.Ordinal)) await OnCrew();
            if (!(invocation.AskKey ?? "").StartsWith("size:", StringComparison.Ordinal)) return Say("no");
            SizeCalls.Add(invocation);
            return await Reply(cancellationToken);
        }
    }

    // 74b: a git that keeps its branch and head in memory. Nothing touches a real repository or remote.
    sealed class FakeGit : IPlanGit
    {
        public const string Base = "aaaaaaa1111111111111111111111111111111aa";
        public string Current = "main";
        public string Head = Base;
        public readonly HashSet<string> Branches = new(StringComparer.Ordinal) { "main" };
        public readonly List<string> Calls = [];
        public bool FailSwitch, FailMergeBase;
        // What the main branch on GitHub holds after a merge; a branch without commits of its own can go forward to it.
        public string? Newest;
        public string Dirty = "";
        public string PrState = "MISSING";
        public string? PrBranch;
        public readonly Dictionary<string, string> Refs = new(StringComparer.Ordinal);
        public string? MergedAt = "2026-01-02T00:00:00Z";
        public PlanGitResult RunGh(string folder, IReadOnlyList<string> args, int timeoutMs = 20000)
        {
            if (PrState == "UNKNOWN") return new(false);
            return new(true, PrState == "MISSING" ? "[]" : new JsonArray(new JsonObject
            {
                ["headRefName"] = PrBranch ?? Current, ["state"] = PrState,
                ["mergedAt"] = PrState == "MERGED" ? MergedAt : null
            }).ToJsonString());
        }

        public PlanGitResult Run(string folder, IReadOnlyList<string> args, int timeoutMs = 20000)
        {
            var command = string.Join(" ", args);
            lock (Calls) Calls.Add(command);
            if (command.StartsWith("show-ref --verify --quiet refs/heads/", StringComparison.Ordinal))
                return new(Branches.Contains(command["show-ref --verify --quiet refs/heads/".Length..]));
            if (command.StartsWith("switch --no-track -c ", StringComparison.Ordinal) || command.StartsWith("switch -c ", StringComparison.Ordinal))
            {
                if (FailSwitch) return new(false, Stderr: "fixture switch failure");
                var name = args[args[1] == "--no-track" ? 3 : 2];
                Branches.Add(name);
                Current = name;
                return new(true);
            }
            if (command.StartsWith("rev-parse --verify --quiet refs/", StringComparison.Ordinal))
                return Refs.TryGetValue(args[3], out var tip) ? new(true, tip) : new(false);
            if (command == "merge --ff-only origin/main" && Newest is not null) { Head = Newest; return new(true); }
            if (args.Count == 2 && args[0] == "switch" && Branches.Contains(args[1])) { Current = args[1]; return new(true); }
            return command switch
            {
                "rev-parse --is-inside-work-tree" => new(true, "true"),
                "status --porcelain" or "status --porcelain --untracked-files=all" => new(true, Dirty),
                "fetch origin" => new(true),
                "symbolic-ref --short refs/remotes/origin/HEAD" => new(true, "origin/main"),
                "rev-parse origin/main" => new(true, Base),
                "merge-base HEAD origin/main" => FailMergeBase ? new(false) : new(true, Base),
                "merge-base --is-ancestor " + Base + " HEAD" => new(true),
                "branch --show-current" => new(true, Current),
                "rev-parse HEAD" => new(true, Head),
                "rev-parse --short=7 HEAD" => new(true, Head[..7]),
                _ => new(false)
            };
        }
    }

    sealed class Fixture : IDisposable
    {
        readonly string _dir;
        public readonly Dictionary<string, (string Goal, NotebookTask Task)> Projects = new(StringComparer.Ordinal);
        public readonly FakeLead Lead = new();
        public readonly List<JsonObject> Spawned = [];
        public Orchestrator Root;
        readonly JsonArray _models;
        readonly bool _withLead;
        // 74b: with canSplit the fixture can create the part task and prepare branches (fake git).
        readonly bool _canSplit;
        public readonly FakeGit Git = new();
        public readonly List<OrchestratorLeadQuestions.TaskPreparationRequest> Prepared = [];
        public readonly HashSet<int> Finished = [];
        public bool FailPrepare, BlockEligibility, TickDuringPrepare;
        public Func<Task>? BeforePrepare;
        public bool LoseReply;
        // The exit code of Planwharf's own test run; null: the folder has no tests.
        public int? OwnRun;
        public int OwnRuns;
        public TaskCompletionSource? OwnRunEnds;
        // A second suite of the same run, with its exit code.
        public int? SecondSuite;
        // 74d: when set, the engine's own command runner answers gh (as CSharpEngineConnection wires it).
        public Func<string, IReadOnlyList<string>, JsonObject?, Task<JsonObject>>? RunCommand;

        public Fixture(bool oneModel = false, bool withLead = true, bool canSplit = false, params string[] projects)
        {
            _canSplit = canSplit;
            _dir = Path.Combine(ScenarioParityTests.RealRootForTests(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar)),
                "planwharf-size-" + Guid.NewGuid().ToString("N"));
            _withLead = withLead;
            _models = new JsonArray(Model(Gold, "claude", "claude-opus-5-5"));
            if (!oneModel) _models.Add((JsonNode)Model("codex:gpt-6-luna", "codex", "gpt-6-luna"));
            foreach (var id in projects.Length > 0 ? projects : ["a"])
            {
                Directory.CreateDirectory(Folder(id));
                Projects[id] = ("Build a page", Job("job-" + id));
            }
            Root = Open();
        }

        static JsonObject Model(string id, string provider, string cli) => new()
        {
            ["id"] = id, ["provider"] = provider, ["cli"] = cli, ["label"] = id, ["plan"] = provider,
            ["enabled"] = true, ["available"] = true, ["cost"] = 1, ["limit"] = 100, ["remaining"] = 100,
            ["workerEligible"] = true, ["orchestratorEligible"] = true,
            ["capabilities"] = new JsonObject { ["canCode"] = true, ["canUseTools"] = true },
            ["roles"] = new JsonObject { ["orchestrator"] = true, ["worker"] = true, ["verifier"] = true }
        };

        public static NotebookTask Job(string id, JsonObject? raw = null) =>
            new(id, "Create index.html", Detail: "Create index.html", Status: "running", RevisionId: "1",
                ExecutionVersion: 2, Raw: raw, Source: "chat");

        public string Folder(string id = "a") => Path.Combine(_dir, id);
        public string PlanText(string id = "a") => PlanFile.Read(Folder(id));

        public Orchestrator Open()
        {
            var root = Orchestrator.Create(Options());
            root.InstallBridgeHooks(new OrchestratorBridgeHooks { WorkerEligible = (_, _) => !BlockEligibility });
            root.Store["orchestratorId"] = Gold;
            return root;
        }

        OrchestratorOptions Options() => new()
        {
            Dir = Path.Combine(_dir, "data"), Phase2 = true,
            Attempts = AttemptEngine.Create(Path.Combine(_dir, "attempts")),
            Models = (JsonArray)_models.DeepClone(),
            AskModel = _withLead ? Lead : null,
            ReadPlan = _ => Task.FromResult(new NotebookPlan([.. Projects.Select(pair => new NotebookProject(
                pair.Key, pair.Key, Folder(pair.Key), Revisions: [new NotebookRevision(pair.Value.Goal, Id: "1")],
                Tasks: [pair.Value.Task]))])),
            Now = () => "2026-01-01T00:00:00.000Z", IsProcessAlive = pid => !Finished.Contains(pid), KillWorker = _ => true,
            PrepareTask = _canSplit ? PrepareAsync : null,
            WorkPlan = _canSplit ? new PlanFile(Git) : null,
            RunChecks = async (_, _) =>
            {
                if (OwnRun is null) return null;
                OwnRuns++;
                if (OwnRunEnds is { } ends) await ends.Task;
                JsonObject Suite(string label, int? exit) => new() { ["label"] = label, ["exitCode"] = exit, ["timedOut"] = false, ["seconds"] = 1, ["output"] = "170 pass" };
                if (SecondSuite is null) return Suite("npm test", OwnRun);
                var both = Suite("npm test + python -m pytest", OwnRun == 0 ? SecondSuite : OwnRun);
                both["runs"] = new JsonArray(Suite("npm test", OwnRun), Suite("python -m pytest", SecondSuite));
                return both;
            },
            RunCommand = RunCommand is null ? null : (command, args, options) => RunCommand(command, args, options),
            SpawnWorker = info => { Spawned.Add(info); return new JsonObject { ["pid"] = 4000 + Spawned.Count }; },
            InspectFolder = _ => new JsonObject { ["git"] = false, ["dirty"] = new JsonArray(), ["fileCount"] = 0, ["names"] = new JsonArray() }
        };

        // As Start does: write plan.md for the goal, then let a tick propose the MegaTask.
        public async Task<string> ProposeAsync(string id = "a")
        {
            Root.Store["grillPropose"] = false;
            var started = await Root.StartAutoTaskAsync(id);
            Assert.True(started.Ok, started.Reason);
            await Root.TickAsync(id);
            var mega = Root.Bridge.Find(id, Projects[id].Task.Id);
            Assert.True(mega is not null, Text(Root.EntryRow(id)["doing"]));
            return Text(mega!["id"]);
        }

        // As CSharpEngineConnection.PrepareTaskAsync: a new running chat task replaces the running one.
        async ValueTask<JsonObject> PrepareAsync(OrchestratorLeadQuestions.TaskPreparationRequest request, CancellationToken _)
        {
            Prepared.Add(request);
            if (BeforePrepare is not null) await BeforePrepare();
            if (FailPrepare) return new JsonObject { ["ok"] = false, ["reason"] = "fixture refused" };
            var raw = new JsonObject { ["kind"] = "implementation", ["revision_id"] = 1 };
            if (request.GoldModel is not null) raw["goldModel"] = request.GoldModel.DeepClone();
            var task = new NotebookTask("chat-part-" + Prepared.Count, request.Question.Split('\n')[0], Detail: request.Question,
                Status: "running", RevisionId: "1", ExecutionVersion: 2, Raw: raw, Source: "chat");
            Projects[request.ProjectId] = (Projects[request.ProjectId].Goal, task);
            if (TickDuringPrepare)
            {
                Root.PrepareForNewTask(request.ProjectId);
                await Root.TickAsync(request.ProjectId);
            }
            // The task was written, but the caller never hears so (a crash or a lost reply).
            if (LoseReply) return new JsonObject { ["ok"] = false, ["reason"] = "reply lost" };
            return new JsonObject { ["ok"] = true, ["task"] = new JsonObject { ["id"] = task.Id } };
        }

        // A fake worker ends with a valid structured result and exit evidence, as a real one writes them.
        public void Complete(JsonObject info, string status = "COMPLETE", JsonArray? tests = null, string? logContent = null)
        {
            var model = (JsonObject)info["worker"]!;
            Directory.CreateDirectory(Path.GetDirectoryName(Text(info["structuredResultPath"]))!);
            Directory.CreateDirectory(Path.GetDirectoryName(Text(info["exitPath"]))!);
            if (logContent is not null && Text(info["logPath"]) is { Length: > 0 } logPath)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
                File.WriteAllText(logPath, logContent);
            }
            File.WriteAllText(Text(info["structuredResultPath"]), new JsonObject
            {
                ["resultId"] = Text(info["resultId"]), ["attemptId"] = Text(info["attemptId"]),
                ["subTaskId"] = Text(info["subTaskId"]), ["megaTaskId"] = Text(info["megaTaskId"]),
                ["status"] = status, ["summary"] = "Fixture worker finished.", ["filesChanged"] = new JsonArray(),
                ["tests"] = (JsonArray?)tests?.DeepClone() ?? new JsonArray(), ["blockers"] = new JsonArray(), ["nextAction"] = "Review the fixture."
            }.ToJsonString());
            File.WriteAllText(Text(info["exitPath"]), new JsonObject
            {
                ["attemptId"] = Text(info["attemptId"]), ["provider"] = Text(model["provider"]),
                ["model"] = Text(model["cli"]), ["exitCode"] = status == "COMPLETE" ? 0 : 1
            }.ToJsonString());
            Finished.Add(Spawned.IndexOf(info) + 4001);
        }

        public JsonObject? Split(string id = "a") => Root.EntryRow(id)["goalSplit"] as JsonObject;
        public SizeAssessment SavedParts(string id = "a") => PlanFile.ParseParts(PlanFile.Parse(PlanText(id)).PartsText)!;
        public int Events(string type, string megaId, string id = "a") => (Root.Store["execution"]?["timeline"] as JsonArray ?? [])
            .OfType<JsonObject>().Count(e => Text(e["type"]) == type && Text(e["projectId"]) == id && Text(e["megaTaskId"] ?? e["reference"]?["megaTaskId"]) == megaId);

        public string Status(string megaId, string id = "a") => Text(Root.Bridge.Target(id, megaId)["status"]);
        public JsonObject? Size(string id = "a") => Root.EntryRow(id)["goalSize"] as JsonObject;
        public List<JsonObject> Subs(string megaId) => [.. (Root.Store["execution"]?["subTasks"] as JsonArray ?? [])
            .OfType<JsonObject>().Where(sub => Text(sub["megaTaskId"]) == megaId)];
        public int Notes(string start, string id = "a") => (Root.EntryRow(id)["log"] as JsonArray ?? []).OfType<JsonObject>()
            .Count(line => Text(line["text"]).StartsWith(start, StringComparison.Ordinal));

        public async Task<JsonObject> EnableAutonomyAsync(string id = "a")
        {
            Root.Store["mode"] = "auto";
            Assert.True((await Root.SetAutonomyAsync(id, true))["ok"]!.GetValue<bool>());
            var settings = (JsonObject)Root.Store["autonomy"]![id]!;
            settings["started"] = true;
            return settings;
        }

        public void Dispose()
        {
            try { Directory.Delete(_dir, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    static void AssertHeld(Fixture f, string megaId)
    {
        Assert.Empty(f.Spawned);
        Assert.Equal("READY_FOR_APPROVAL", f.Status(megaId));
    }

    [Fact]
    public async Task A_small_goal_is_approved_as_before()
    {
        using var without = new Fixture(withLead: false);
        var plainId = await without.ProposeAsync();
        Assert.True((await without.Root.ApproveAsync("a", plainId)).Ok);

        using var f = new Fixture();
        var megaId = await f.ProposeAsync();
        var approved = await f.Root.ApproveAsync("a", megaId);

        Assert.True(approved.Ok, approved.Reason);
        Assert.Single(f.Lead.SizeCalls);
        Assert.NotEmpty(f.Spawned);
        Assert.Equal(without.Spawned.Count, f.Spawned.Count);
        Assert.Equal(without.Subs(plainId).Count, f.Subs(megaId).Count);
        Assert.Equal("fits", Text(f.Size()?["verdict"]));
        Assert.Equal("", PlanFile.Parse(f.PlanText()).PartsText);
        Assert.Equal(1, without.Notes("Planwharf could not judge the size of this goal (no lead model)"));
    }

    // Owner, 1 January 2027: after Let the crew do it the card named a Build and a Verify that the lead then replaced.
    [Theory]
    [InlineData(FitsReply, 1)]
    [InlineData(TooBigReply, 2)]
    public async Task The_window_hears_each_step_until_the_crew_starts(string reply, int parts)
    {
        using var f = new Fixture(canSplit: true);
        async Task<JsonObject?> Ready() => (await f.Root.SnapshotAsync()).Projects.Single().GettingReady;
        JsonObject? atSize = null, atCrew = null;
        f.Lead.Reply = async _ => { atSize = await Ready(); return FakeLead.Say(reply); };
        f.Lead.OnCrew = async () => atCrew ??= await Ready();
        await f.ProposeAsync();
        Assert.Null(await Ready());
        await f.EnableAutonomyAsync();

        await f.Root.AutonomyTickAsync();

        static string[] Steps(JsonObject? ready) => [.. ((JsonArray)ready!["steps"]!).Select(step => Text(step!["step"]) + (step["seconds"] is null ? " now" : " done"))];
        Assert.Equal(["size now"], Steps(atSize));
        Assert.Equal(Gold, Text(atSize!["lead"]));
        Assert.Equal(["size done", "crew now"], Steps(atCrew));
        Assert.Equal(parts, (int)atCrew!["steps"]![0]!["parts"]!);
        Assert.Null(await Ready());
        await f.Root.TickAsync("a");
        Assert.NotEmpty(f.Spawned);
    }

    // 74a stops below remain for an unsafe split (74b): here the fixture cannot create a part task or a branch,
    // so part 1 cannot start and nothing starts. The successful split is covered by the 74b tests further down.
    [Fact]
    public async Task An_oversized_goal_starts_nothing_and_saves_the_suggested_parts()
    {
        using var f = new Fixture();
        f.Lead.Answer(TooBigReply);
        var megaId = await f.ProposeAsync();

        var result = await f.Root.ApproveAsync("a", megaId);

        Assert.False(result.Ok);
        Assert.StartsWith("Too big for one pull request", result.Reason);
        AssertHeld(f, megaId);
        var saved = PlanFile.ParseParts(PlanFile.Parse(f.PlanText()).PartsText);
        Assert.Equal(["Assess the size", "Show the card"], saved!.Parts.Select(part => part.Title));
        var record = f.Size()!;
        Assert.Equal("too-big", Text(record["verdict"]));
        Assert.Equal(GoalSplitting.GoalId("Build a page"), Text(record["goalId"]));
        Assert.Equal("job-a", Text(record["taskId"]));
        Assert.True(record["partsWritten"]!.GetValue<bool>());
        Assert.Equal(1, f.Notes("Too big for one pull request"));

        // Approving again repeats the answer without a question, a second note or a rewrite.
        var plan = f.PlanText();
        var again = await f.Root.ApproveAsync("a", megaId);
        Assert.Equal(result.Reason, again.Reason);
        Assert.Single(f.Lead.SizeCalls);
        Assert.Equal(1, f.Notes("Too big for one pull request"));
        Assert.Equal(plan, f.PlanText());
        AssertHeld(f, megaId);
    }

    [Fact]
    public async Task Autonomy_stops_on_an_oversized_goal_and_later_ticks_do_nothing()
    {
        using var f = new Fixture();
        f.Lead.Answer(TooBigReply);
        var megaId = await f.ProposeAsync();
        var settings = await f.EnableAutonomyAsync();

        await f.Root.AutonomyTickAsync();
        await f.Root.AutonomyTickAsync();
        await f.Root.TickAsync("a");

        Assert.Equal("GOAL_TOO_BIG", Text(settings["stopReason"]));
        Assert.DoesNotContain((settings["approved"] as JsonArray ?? []), node => Text(node) == megaId);
        Assert.Single(f.Lead.SizeCalls);
        AssertHeld(f, megaId);
    }

    [Theory]
    [InlineData(TooBigReply, false)]
    [InlineData(FitsReply, true)]
    public async Task One_builder_does_not_bypass_the_gate(string reply, bool launches)
    {
        using var f = new Fixture(oneModel: true);
        f.Lead.Answer(reply);
        var megaId = await f.ProposeAsync();
        var settings = await f.EnableAutonomyAsync();

        await f.Root.AutonomyTickAsync();
        await f.Root.TickAsync("a");

        Assert.Single(f.Lead.SizeCalls);
        Assert.Equal(launches ? "RUNNING" : "READY_FOR_APPROVAL", f.Status(megaId));
        Assert.Equal(launches, f.Spawned.Count > 0);
        Assert.Equal(launches ? "" : "GOAL_TOO_BIG", Text(settings["stopReason"]));
    }

    [Theory]
    [InlineData(TooBigReply, false)]
    [InlineData(FitsReply, true)]
    public async Task A_gold_job_is_judged_and_keeps_exactly_its_model(string reply, bool launches)
    {
        using var f = new Fixture();
        f.Lead.Answer(reply);
        f.Projects["a"] = ("Build a page", Fixture.Job("job-a", new JsonObject
        {
            ["goldModel"] = new JsonObject { ["id"] = Gold, ["provider"] = "claude", ["cli"] = "claude-opus-5-5" }
        }));
        var megaId = await f.ProposeAsync();
        var before = f.Subs(megaId).Select(sub => Text(sub["assignedModelId"])).ToList();
        await f.EnableAutonomyAsync();

        await f.Root.AutonomyTickAsync();
        await f.Root.TickAsync("a");

        var call = Assert.Single(f.Lead.SizeCalls);
        Assert.Equal(Text(f.Root.LeadModel()?["id"]), Text(call.Model?.Data["id"]));
        Assert.Equal(before, f.Subs(megaId).Select(sub => Text(sub["assignedModelId"])));
        Assert.Contains(Gold, before);
        Assert.Equal(launches, f.Spawned.Count > 0);
        Assert.Equal(launches ? "RUNNING" : "READY_FOR_APPROVAL", f.Status(megaId));
    }

    [Theory]
    [InlineData("no-json", 2)]
    [InlineData("no-evidence", 2)]
    [InlineData("throws", 2)]
    [InlineData("provider-timeout", 2)]
    [InlineData("failure", 1)]
    public async Task An_unusable_judgement_is_never_a_fit_and_the_work_goes_on(string kind, int calls)
    {
        using var f = new Fixture();
        f.Lead.Reply = _ => kind switch
        {
            "no-json" => Task.FromResult(FakeLead.Say("It looks fine to me.")),
            "no-evidence" => Task.FromResult(FakeLead.Say(
                """{"verdict":"too-big","why":"Big.","areas":1,"files":1,"steps":1,"cases":0,"parts":[]}""")),
            "throws" => throw new InvalidOperationException("offline"),
            "provider-timeout" => throw new TaskCanceledException("timed out"),
            _ => Task.FromResult(new OrchestratorLeadQuestions.LeadSpokenResponse("", Failure: "process"))
        };
        var megaId = await f.ProposeAsync();

        var result = await f.Root.ApproveAsync("a", megaId);

        Assert.True(result.Ok, result.Reason);
        Assert.Equal(calls, f.Lead.SizeCalls.Count);
        Assert.NotEmpty(f.Spawned);
        Assert.Equal("unassessed", Text(f.Size()?["verdict"]));
        Assert.NotEqual("", Text(f.Size()?["problem"]));
        Assert.Equal(1, f.Notes("Planwharf could not judge the size of this goal ("));
        Assert.Equal("", PlanFile.Parse(f.PlanText()).PartsText);
    }

    [Theory]
    [InlineData("goal")]
    [InlineData("task")]
    [InlineData("reset")]
    public async Task A_judgement_of_changed_work_is_dropped(string change)
    {
        using var f = new Fixture();
        var megaId = await f.ProposeAsync();
        var plan = f.PlanText();
        f.Lead.Reply = async _ =>
        {
            if (change == "goal") f.Projects["a"] = ("Build something else", f.Projects["a"].Task);
            else if (change == "task") f.Projects["a"] = ("Build a page", Fixture.Job("job-next"));
            // Called from inside the approval, so it enters the same project gate.
            else Assert.True((await f.Root.ResetWorkAsync("a")).Ok);
            return FakeLead.Say(TooBigReply);
        };

        var result = await f.Root.ApproveAsync("a", megaId);

        Assert.False(result.Ok);
        Assert.DoesNotContain("Too big", result.Reason);
        Assert.Empty(f.Spawned);
        Assert.Null(f.Size());
        Assert.Equal(plan, f.PlanText());
        Assert.Equal(0, f.Notes("Too big"));

        if (change != "goal") return;
        f.Lead.Answer(FitsReply);
        Assert.True((await f.Root.ApproveAsync("a", megaId)).Ok);
        Assert.Contains("Build something else", f.Lead.SizeCalls[^1].Question);
        Assert.Equal(GoalSplitting.GoalId("Build something else"), Text(f.Size()?["goalId"]));
    }

    [Fact]
    public async Task Concurrent_approvals_and_ticks_ask_once_and_launch_nothing()
    {
        using var f = new Fixture();
        var answer = new TaskCompletionSource<OrchestratorLeadQuestions.LeadSpokenResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Lead.Reply = _ => { asked.TrySetResult(); return answer.Task; };
        var megaId = await f.ProposeAsync();
        var settings = await f.EnableAutonomyAsync();

        var first = f.Root.ApproveAsync("a", megaId);
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var second = f.Root.ApproveAsync("a", megaId);
        await f.Root.AutonomyTickAsync().WaitAsync(TimeSpan.FromSeconds(30));

        // The tick waits: nothing launched, nothing recorded as approved or stopped.
        AssertHeld(f, megaId);
        Assert.Equal("", Text(settings["stopReason"]));
        Assert.DoesNotContain((settings["approved"] as JsonArray ?? []), node => Text(node) == megaId);

        answer.SetResult(FakeLead.Say(TooBigReply));
        Assert.False((await first.WaitAsync(TimeSpan.FromSeconds(30))).Ok);
        Assert.False((await second.WaitAsync(TimeSpan.FromSeconds(30))).Ok);
        Assert.Single(f.Lead.SizeCalls);
        Assert.Equal(1, f.Notes("Too big for one pull request"));
        AssertHeld(f, megaId);
    }

    [Theory]
    [InlineData("same", 1)]
    [InlineData("none", 2)]
    [InlineData("newer-version", 2)]
    public async Task A_restart_keeps_a_matching_record_and_otherwise_judges_once(string record, int calls)
    {
        using var f = new Fixture();
        f.Lead.Answer(TooBigReply);
        var megaId = await f.ProposeAsync();
        var first = await f.Root.ApproveAsync("a", megaId);
        if (record == "none") f.Root.EntryRow("a").Remove("goalSize");
        if (record == "newer-version") f.Size()!["version"] = 2;
        f.Root.Persist();

        f.Root = f.Open();
        var second = await f.Root.ApproveAsync("a", megaId);
        var third = await f.Root.ApproveAsync("a", megaId);

        Assert.False(second.Ok);
        Assert.Equal(first.Reason, second.Reason);
        Assert.Equal(second.Reason, third.Reason);
        Assert.Equal(calls, f.Lead.SizeCalls.Count);
        AssertHeld(f, megaId);
    }

    [Fact]
    public async Task Cancelling_during_the_question_records_and_launches_nothing()
    {
        using var f = new Fixture();
        using var cancel = new CancellationTokenSource();
        f.Lead.Reply = _ => { cancel.Cancel(); throw new OperationCanceledException(cancel.Token); };
        var megaId = await f.ProposeAsync();
        var plan = f.PlanText();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Root.ApproveAsync("a", megaId, cancellationToken: cancel.Token));

        Assert.Single(f.Lead.SizeCalls);
        Assert.Null(f.Size());
        Assert.Equal(plan, f.PlanText());
        AssertHeld(f, megaId);

        // The project is not left "being judged".
        f.Lead.Answer(FitsReply);
        Assert.True((await f.Root.ApproveAsync("a", megaId)).Ok);
    }

    [Fact]
    public async Task One_project_never_writes_or_blocks_another()
    {
        using var f = new Fixture(projects: ["a", "b"]);
        var a = await f.ProposeAsync("a");
        var b = await f.ProposeAsync("b");
        var otherPlan = f.PlanText("b");
        f.Lead.Answer(TooBigReply);

        Assert.False((await f.Root.ApproveAsync("a", a)).Ok);

        Assert.NotEqual("", PlanFile.Parse(f.PlanText("a")).PartsText);
        Assert.Equal(otherPlan, f.PlanText("b"));
        Assert.Null(f.Size("b"));
        f.Lead.Answer(FitsReply);
        var other = await f.Root.ApproveAsync("b", b);
        Assert.True(other.Ok, other.Reason);
        Assert.Equal("b", f.Lead.SizeCalls[^1].ProjectId);
    }

    [Fact]
    public async Task Parts_that_cannot_be_saved_are_reported_and_another_goals_plan_is_kept()
    {
        using var f = new Fixture();
        f.Lead.Answer(TooBigReply);
        var megaId = await f.ProposeAsync();
        var other = PlanFile.Render(new PlanSpec("A different goal", Branch: "feat/other"));
        File.WriteAllText(PlanFile.PlanPath(f.Folder()), other);

        var result = await f.Root.ApproveAsync("a", megaId);

        Assert.Contains("could not be saved", result.Reason);
        Assert.DoesNotContain("feat/other", result.Reason);
        Assert.False(f.Size()!["partsWritten"]!.GetValue<bool>());
        Assert.Equal(other, f.PlanText());
        AssertHeld(f, megaId);
    }

    [Fact]
    public async Task A_document_the_goal_names_in_a_subfolder_is_part_of_the_question()
    {
        using var f = new Fixture();
        var sheets = Path.Combine(f.Folder(), "porting", "jobs");
        Directory.CreateDirectory(sheets);
        File.WriteAllText(Path.Combine(sheets, "74-split.md"), "# Job 74\n\n## Check\n\n1. First case\n2. Second case\n");
        f.Projects["a"] = ("Take job 74", f.Projects["a"].Task);
        var megaId = await f.ProposeAsync();

        Assert.True((await f.Root.ApproveAsync("a", megaId)).Ok);

        var question = Assert.Single(f.Lead.SizeCalls).Question;
        Assert.Contains("porting/jobs/74-split.md", question);
        Assert.Contains("Measured cases: 2", question);
        Assert.Contains(f.Subs(megaId)[0]["title"]!.GetValue<string>(), question);
    }

    [Fact]
    public async Task Research_detached_and_already_approved_work_is_not_judged()
    {
        using var f = new Fixture();
        f.Lead.Answer(TooBigReply);
        var megaId = await f.ProposeAsync();

        f.Root.Bridge.Target("a", megaId)["detached"] = true;
        await f.Root.ApproveAsync("a", megaId);
        Assert.Empty(f.Lead.SizeCalls);
        Assert.Equal("RUNNING", f.Status(megaId));

        f.Root.Bridge.Target("a", megaId)["detached"] = false;
        await f.Root.ApproveAsync("a", megaId);
        Assert.Empty(f.Lead.SizeCalls);

        using var research = new Fixture();
        research.Lead.Answer(TooBigReply);
        research.Projects["a"] = ("Compare libraries", Fixture.Job("job-a", new JsonObject { ["kind"] = "research" }));
        await research.Root.TickAsync("a");
        var found = research.Root.Bridge.Find("a", "job-a");
        Assert.NotNull(found);
        await research.Root.ApproveAsync("a", Text(found!["id"]));
        Assert.Empty(research.Lead.SizeCalls);
        Assert.Null(research.Size());
    }

    [Fact]
    public async Task An_older_job_without_a_megatask_is_judged_too()
    {
        using var f = new Fixture();
        f.Lead.Answer(TooBigReply);
        f.Projects["a"] = ("Build a page", new NotebookTask("job-a", "Create index.html", Status: "running"));
        // Phase2 off is the legacy path: approval sets the row, with no MegaTask.
        var root = Orchestrator.Create(new OrchestratorOptions
        {
            Dir = Path.Combine(f.Folder(), "..", "legacy"), AskModel = f.Lead, Models = (JsonArray)f.Root.ModelCatalog.DeepClone(),
            Attempts = AttemptEngine.Create(Path.Combine(f.Folder(), "..", "legacy-attempts")),
            ReadPlan = f.Root.Options.ReadPlan, Now = () => "2026-01-01T00:00:00.000Z",
            IsProcessAlive = _ => false, KillWorker = _ => false,
            SpawnWorker = info => { f.Spawned.Add(info); return new JsonObject { ["pid"] = 1 }; }
        });
        root.Store["orchestratorId"] = Gold;

        var result = await root.ApproveAsync("a");

        Assert.False(result.Ok);
        Assert.StartsWith("Too big for one pull request", result.Reason);
        Assert.NotEqual(true, root.EntryRow("a")["approved"]?.GetValue<bool>());
        Assert.Empty(f.Spawned);
    }

    [Fact]
    public async Task Paused_or_stopped_autonomy_during_assessment_launches_nothing_and_heading_goals_keep_their_branch()
    {
        using var pausedFixture = new Fixture();
        var megaId = await pausedFixture.ProposeAsync();
        var plan = pausedFixture.PlanText();
        pausedFixture.Lead.Reply = _ =>
        {
            pausedFixture.Root.Bridge.Target("a", megaId)["status"] = "PAUSED";
            return Task.FromResult(FakeLead.Say(TooBigReply));
        };
        var paused = await pausedFixture.Root.ApproveAsync("a", megaId);
        Assert.False(paused.Ok);
        Assert.DoesNotContain("Too big", paused.Reason);
        Assert.Null(pausedFixture.Size());
        Assert.Equal(plan, pausedFixture.PlanText());
        Assert.Empty(pausedFixture.Spawned);

        using var autonomyFixture = new Fixture();
        var autoMega = await autonomyFixture.ProposeAsync();
        var settings = await autonomyFixture.EnableAutonomyAsync();
        autonomyFixture.Lead.Reply = async _ =>
        {
            await autonomyFixture.Root.SetAutonomyAsync("a", false);
            return FakeLead.Say(FitsReply);
        };
        await autonomyFixture.Root.AutonomyTickAsync();
        Assert.Empty(autonomyFixture.Spawned);
        Assert.Equal("READY_FOR_APPROVAL", autonomyFixture.Status(autoMega));
        Assert.Equal("", Text(settings["stopReason"]));

        using var headingFixture = new Fixture();
        headingFixture.Projects["a"] = ("# Ship goal", Fixture.Job("job-a"));
        headingFixture.Lead.Answer(TooBigReply);
        var headedMega = await headingFixture.ProposeAsync();
        new PlanFile().WritePlan(headingFixture.Folder(), new("# Ship goal", Branch: "feat/headed"));
        var result = await headingFixture.Root.ApproveAsync("a", headedMega);
        Assert.False(result.Ok);
        var parts = PlanFile.ParseParts(PlanFile.Parse(headingFixture.PlanText()).PartsText);
        Assert.NotNull(parts);
        Assert.Equal("feat/headed-part-1", parts.Parts[0].Branch);
    }

    // ==================== 74b: part 1 runs by itself ====================

    static string Build(Fixture f, string megaId) => Text(f.Subs(megaId).First(sub => !Text(sub["title"]).StartsWith("Verify", StringComparison.Ordinal))["id"]);

    async Task<(string Original, string Part)> SplitByApprovalAsync(Fixture f, string id = "a")
    {
        f.Lead.Answer(TooBigReply);
        var original = await f.ProposeAsync(id);
        var result = await f.Root.ApproveAsync(id, original);
        Assert.True(result.Ok, result.Reason);
        Assert.NotNull(result.MegaTaskId);
        Assert.NotEqual(original, result.MegaTaskId);
        return (original, result.MegaTaskId!);
    }

    [Fact]
    public async Task An_approved_oversized_goal_runs_part_one_on_its_branch_build_then_verify()
    {
        using var f = new Fixture(canSplit: true);
        var (original, part) = await SplitByApprovalAsync(f);
        Assert.Equal(1, f.Notes("Too big for one pull request: split into 2 parts"));
        Assert.Equal(0, f.Notes("Too big for one pull request: Planwharf suggests"));
        var parentBuilders = f.Subs(original).Select(sub => (Text(sub["title"]).StartsWith("Verify", StringComparison.Ordinal), Text(sub["assignedModelId"]))).ToList();

        // The whole-goal proposal is cancelled once, kept as history, and never ran.
        Assert.Equal("CANCELLED", f.Status(original));
        Assert.Equal("GOAL_SPLIT", Text(f.Root.Bridge.Target("a", original)["cancelledReason"]));
        Assert.Equal(1, f.Events("MEGATASK_CANCELLED", original));
        Assert.All(f.Subs(original), sub => Assert.Empty((JsonArray)sub["attemptIds"]!));

        // The notebook task, the proposal and plan.md are part 1's, on part 1's branch.
        var task = f.Projects["a"].Task;
        Assert.Equal("Assess the size", task.Title);
        Assert.Contains("Scope: engine/size.cs", task.Detail);
        var mega = f.Root.Bridge.Target("a", part);
        Assert.Equal(task.Id, Text(mega["taskId"]));
        Assert.Equal("RUNNING", Text(mega["status"]));
        var saved = f.SavedParts();
        Assert.Equal(GoalSplitting.GoalId("Build a page"), saved.GoalId);
        Assert.Equal("building", saved.Parts[0].Status);
        Assert.Equal("suggested", saved.Parts[1].Status);
        var plan = PlanFile.Parse(f.PlanText());
        Assert.Equal(GoalSplitting.PartGoal(saved.Parts[0]), plan.Goal);
        Assert.Equal(saved.Parts[0].Branch, plan.Branch);
        Assert.Equal(saved.Parts[0].Branch, f.Git.Current);
        Assert.Equal(1, f.Git.Calls.Count(call => call.StartsWith("switch --no-track -c " + saved.Parts[0].Branch, StringComparison.Ordinal)));

        // Same crew and roles; every build step is held to part 1's scope.
        var subs = f.Subs(part);
        Assert.Equal(parentBuilders.Select(pair => pair.Item2).Distinct().Order(), subs.Select(sub => Text(sub["assignedModelId"])).Distinct().Order());
        var build = subs.Single(sub => !Text(sub["title"]).StartsWith("Verify", StringComparison.Ordinal));
        Assert.Equal("Assess the size", Text(build["title"]));
        Assert.Equal(["engine/size.cs"], ((JsonArray)build["scope"]!).Select(Text));
        var verify = Assert.Single(subs, sub => Text(sub["title"]).StartsWith(OrchestratorJobBuilding.VerifySliceTitle, StringComparison.Ordinal));
        Assert.Equal(parentBuilders.First(pair => pair.Item1).Item2, Text(verify["assignedModelId"]));

        // Build first; Verify only after it; built only after both, with the real commit.
        var first = Assert.Single(f.Spawned);
        Assert.Equal(Text(build["id"]), Text(first["subTaskId"]));
        f.Git.Head = "bbbbbbb2222222222222222222222222222222bb";
        f.Complete(first);
        await f.Root.TickAsync("a");
        Assert.Equal(2, f.Spawned.Count);
        Assert.Equal(Text(verify["id"]), Text(f.Spawned[1]["subTaskId"]));
        Assert.Equal("building", f.SavedParts().Parts[0].Status);
        f.Complete(f.Spawned[1]);
        await f.Root.TickAsync("a");
        await f.Root.TickAsync("a");
        Assert.Equal("COMPLETE", f.Status(part));
        var done = f.SavedParts();
        Assert.Equal("built", done.Parts[0].Status);
        Assert.Equal(f.Git.Head[..7], done.Parts[0].Commit);
        Assert.Equal("suggested", done.Parts[1].Status);
        Assert.Equal("built", Text(f.Split()?["stage"]));

        // One judgement, one part task; nothing for part 2.
        Assert.Single(f.Lead.SizeCalls);
        Assert.Single(f.Prepared);
        Assert.Equal(2, f.Spawned.Count);
    }

    [Fact]
    public async Task The_cancelled_id_names_its_replacement_and_nothing_splits_or_launches_twice()
    {
        using var f = new Fixture(canSplit: true);
        var (original, part) = await SplitByApprovalAsync(f);
        var spawned = f.Spawned.Count;

        var old = await f.Root.ApproveAsync("a", original);
        var again = await f.Root.ApproveAsync("a", part);
        await f.Root.TickAsync("a");

        Assert.False(old.Ok);
        Assert.Contains(part, old.Reason);
        Assert.Equal(part, old.MegaTaskId);
        Assert.False(again.Ok);
        Assert.Equal(spawned, f.Spawned.Count);
        Assert.Single(f.Prepared);
        Assert.Single(f.Lead.SizeCalls);
        Assert.Equal(1, f.Events("MEGATASK_CANCELLED", original));
        Assert.Equal(1, f.Events("MEGATASK_APPROVED", part));
        Assert.Equal(1, f.Git.Calls.Count(call => call.StartsWith("switch --no-track -c ", StringComparison.Ordinal) && call.Contains("-part-1")));
    }

    [Fact]
    public async Task A_branch_that_cannot_be_prepared_starts_nothing_and_may_be_tried_again()
    {
        using var f = new Fixture(canSplit: true);
        f.Lead.Answer(TooBigReply);
        var original = await f.ProposeAsync();
        f.Git.FailSwitch = true;

        var failed = await f.Root.ApproveAsync("a", original);

        Assert.False(failed.Ok);
        Assert.StartsWith("Too big for one pull request", failed.Reason);
        Assert.Contains("Part 1 could not start", failed.Reason);
        AssertHeld(f, original);
        Assert.Empty(f.Prepared);
        Assert.Null(f.Split());
        Assert.Equal("suggested", f.SavedParts().Parts[0].Status);
        Assert.Equal(0, f.Events("MEGATASK_CANCELLED", original));

        f.Git.FailSwitch = false;
        var retried = await f.Root.ApproveAsync("a", original);
        Assert.True(retried.Ok, retried.Reason);
        Assert.Single(f.Lead.SizeCalls);
        Assert.Equal("CANCELLED", f.Status(original));
        Assert.Single(f.Spawned);
    }

    [Fact]
    public async Task A_failure_after_cancelling_resumes_after_a_restart_without_a_second_split()
    {
        using var f = new Fixture(canSplit: true);
        f.Lead.Answer(TooBigReply);
        var original = await f.ProposeAsync();
        f.FailPrepare = true;

        var failed = await f.Root.ApproveAsync("a", original);

        Assert.False(failed.Ok);
        Assert.Contains("fixture refused", failed.Reason);
        Assert.Empty(f.Spawned);
        Assert.Equal("CANCELLED", f.Status(original));
        Assert.Equal("cancelled", Text(f.Split()?["stage"]));
        await f.Root.TickAsync("a");
        Assert.Empty(f.Spawned);

        f.Root.Persist();
        f.Root = f.Open();
        f.FailPrepare = false;
        var resumed = await f.Root.ApproveAsync("a", original);

        Assert.True(resumed.Ok, resumed.Reason);
        Assert.Single(f.Spawned);
        Assert.Equal(2, f.Prepared.Count);
        Assert.Single(f.Lead.SizeCalls);
        Assert.Equal(1, f.Events("MEGATASK_CANCELLED", original));
        Assert.Equal(1, f.Git.Calls.Count(call => call.StartsWith("switch --no-track -c ", StringComparison.Ordinal) && call.Contains("-part-1")));
        Assert.Equal("proposed", Text(f.Split()?["stage"]));
    }

    [Fact]
    public async Task A_part_goal_is_not_judged_again_but_still_passes_the_normal_approval_checks()
    {
        using var f = new Fixture(canSplit: true);
        f.Lead.Answer(TooBigReply);
        var original = await f.ProposeAsync();
        // The part branch exists after the split, so opening it reads its merge base: refuse that once.
        f.Git.FailMergeBase = true;

        var refused = await f.Root.ApproveAsync("a", original);

        Assert.False(refused.Ok);
        Assert.Empty(f.Spawned);
        var part = Text(f.Split()?["replacementMegaTaskId"]);
        Assert.Equal("READY_FOR_APPROVAL", f.Status(part));
        Assert.Equal(part, Text(f.Root.Bridge.Find("a", f.Projects["a"].Task.Id)?["id"]));

        f.Git.FailMergeBase = false;
        var approved = await f.Root.ApproveAsync("a", part);
        Assert.True(approved.Ok, approved.Reason);
        Assert.Single(f.Lead.SizeCalls);
        Assert.Equal("RUNNING", f.Status(part));
        Assert.Single(f.Spawned);
    }

    [Fact]
    public async Task Gold_with_one_builder_keeps_exactly_its_model_through_the_split()
    {
        using var f = new Fixture(oneModel: true, canSplit: true);
        f.Projects["a"] = ("Build a page", Fixture.Job("job-a", new JsonObject
        {
            ["goldModel"] = new JsonObject { ["id"] = Gold, ["provider"] = "claude", ["cli"] = "claude-opus-5-5" }
        }));
        var (_, part) = await SplitByApprovalAsync(f);

        Assert.Equal(Gold, Text(Assert.Single(f.Prepared).GoldModel?["id"]));
        Assert.All(f.Subs(part), sub =>
        {
            Assert.Equal(Gold, Text(sub["assignedModelId"]));
            Assert.Equal(Gold, Text(sub["goldModel"]?["id"]));
        });
        Assert.Equal("claude", Text(Assert.Single(f.Spawned)["worker"]?["provider"]));
    }

    [Fact]
    public async Task Autonomy_runs_part_one_instead_of_stopping_and_stops_once_it_is_built()
    {
        using var f = new Fixture(canSplit: true);
        f.Lead.Answer(TooBigReply);
        var original = await f.ProposeAsync();
        var settings = await f.EnableAutonomyAsync();

        await f.Root.AutonomyTickAsync();
        await f.Root.AutonomyTickAsync();
        await f.Root.TickAsync("a");

        Assert.Equal("", Text(settings["stopReason"]));
        var part = Text(f.Split()?["replacementMegaTaskId"]);
        Assert.Equal("RUNNING", f.Status(part));
        Assert.Equal("CANCELLED", f.Status(original));
        var approved = (settings["approved"] as JsonArray ?? []).Select(Text).ToList();
        Assert.Contains(part, approved);
        Assert.Single(f.Spawned);
        Assert.Equal("autonomy", Text(f.Root.Bridge.Target("a", part)["approvedBy"]));

        f.Git.Head = "ccccccc3333333333333333333333333333333cc";
        f.Complete(f.Spawned[0]);
        await f.Root.TickAsync("a");
        f.Complete(f.Spawned[1]);
        await f.Root.TickAsync("a");
        await f.Root.AutonomyTickAsync();
        await f.Root.AutonomyTickAsync();

        Assert.Equal("GOAL_PART_BUILT", Text(settings["stopReason"]));
        Assert.Equal("built", f.SavedParts().Parts[0].Status);
        Assert.Equal("suggested", f.SavedParts().Parts[1].Status);
        Assert.Single(f.Prepared);
        Assert.Equal(2, f.Spawned.Count);
    }

    [Fact]
    public async Task Part_one_finishing_without_a_commit_is_not_marked_built()
    {
        using var f = new Fixture(canSplit: true);
        var (_, part) = await SplitByApprovalAsync(f);
        f.Complete(f.Spawned[0]);
        await f.Root.TickAsync("a");
        f.Complete(f.Spawned[1]);
        await f.Root.TickAsync("a");
        await f.Root.TickAsync("a");

        Assert.Equal("COMPLETE", f.Status(part));
        Assert.Equal("building", f.SavedParts().Parts[0].Status);
        Assert.Equal("proposed", Text(f.Split()?["stage"]));
        Assert.Equal(1, f.Notes("Part 1 finished, but no new commit was found"));
    }

    [Fact]
    public async Task A_failed_part_is_never_marked_built_or_split_again()
    {
        using var f = new Fixture(canSplit: true);
        var (_, part) = await SplitByApprovalAsync(f);
        f.Git.Head = "ddddddd4444444444444444444444444444444dd";
        f.Complete(f.Spawned[0], "FAILED");
        await f.Root.TickAsync("a");
        await f.Root.TickAsync("a");

        Assert.NotEqual("COMPLETE", f.Status(part));
        Assert.Single(f.Spawned);
        Assert.Equal("building", f.SavedParts().Parts[0].Status);
        Assert.Single(f.Prepared);
        Assert.Single(f.Lead.SizeCalls);
    }

    [Fact]
    public async Task Another_task_for_a_split_goal_is_held_until_the_goal_is_started_again()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        var spawned = f.Spawned.Count;
        f.Projects["a"] = ("Build a page", Fixture.Job("job-next"));
        await f.Root.TickAsync("a");
        var next = Text(f.Root.Bridge.Find("a", "job-next")?["id"]);

        var held = await f.Root.ApproveAsync("a", next);

        Assert.False(held.Ok);
        Assert.Contains("already split", held.Reason);
        Assert.Single(f.Lead.SizeCalls);
        Assert.Single(f.Prepared);
        Assert.Equal(spawned, f.Spawned.Count);
        Assert.Equal("READY_FOR_APPROVAL", f.Status(next));

        // Reset by the owner (once no worker is alive) ends the split; the goal is judged anew.
        for (var index = 0; index < f.Spawned.Count; index++) f.Finished.Add(4001 + index);
        var reset = await f.Root.ResetWorkAsync("a");
        Assert.True(reset.Ok, reset.Reason);
        Assert.Null(f.Split());
    }

    [Fact]
    public async Task The_leads_new_proposal_finishes_a_part_that_stopped_without_a_second_split()
    {
        // Owner, 12 December 2026: job 75 part 1 stopped on a blocked worker; the lead proposed to finish it with one
        // worker, and Approve answered only "This goal was already split", forever.
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        f.Complete(f.Spawned[0], "BLOCKED");
        await f.Root.TickAsync("a");
        await f.Root.TickAsync("a");
        var spawned = f.Spawned.Count;
        f.Projects["a"] = ("Build a page", Fixture.Job("job-finish"));
        await f.Root.TickAsync("a");
        var finish = Text(f.Root.Bridge.Find("a", "job-finish")?["id"]);

        var started = await f.Root.ApproveAsync("a", finish);

        Assert.True(started.Ok, started.Reason);
        Assert.Equal(spawned + 1, f.Spawned.Count);
        Assert.Single(f.Lead.SizeCalls);
        Assert.Single(f.Prepared);
        Assert.Equal("job-finish", Text(f.Split()?["partTaskId"]));
        Assert.Equal(finish, Text(f.Split()?["replacementMegaTaskId"]));
    }

    // Owner's Nakama, 31 December 2026: part 1 finished, the lead proposed to check the saved work, and Approve answered
    // only "This goal was already split", so the other parts never started.
    [Theory]
    [InlineData("built", false)]
    [InlineData("built", true)]
    [InlineData("not committed", true)]
    [InlineData("not committed", false)]
    public async Task The_lead_can_check_a_finished_part_and_the_next_part_starts_after_its_merge(string first, bool newCommit)
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        var part = f.SavedParts().Parts[0];
        if (first == "built") await BuildPartAsync(f);
        else
        {
            f.Git.Dirty = "?? src/new.cs";
            await FinishWorkersAsync(f);
            Assert.Equal("proposed", Text(f.Split()?["stage"]));
            f.Git.Dirty = "";
            f.Git.Head = "bbbbbbb2222222222222222222222222222222bb";
        }
        var check = await ProposeNextAsync(f, "job-check");

        var started = await f.Root.ApproveAsync("a", check);

        Assert.True(started.Ok, started.Reason);
        Assert.Equal("RUNNING", f.Status(check));
        Assert.Equal(part.Branch, f.Git.Current);
        Assert.Equal(part.Id, Text(f.Split()?["partId"]));
        Assert.Single(f.Lead.SizeCalls);
        Assert.Single(f.Prepared);

        if (newCommit) f.Git.Head = "ccccccc3333333333333333333333333333333cc";
        await FinishWorkersAsync(f);
        Assert.Equal("built", Text(f.Split()?["stage"]));
        Assert.Equal(newCommit ? "ccccccc" : "bbbbbbb", f.SavedParts().Parts[0].Commit);

        f.Git.PrState = "MERGED";
        await f.Root.GoalSplitTickAsync();
        Assert.Equal("merged", f.SavedParts().Parts[0].Status);
        Assert.Equal("RUNNING", f.Status(Text(f.Split()?["replacementMegaTaskId"])));
        Assert.Equal(f.SavedParts().Parts[1].Id, Text(f.Split()?["partId"]));
        Assert.Single(f.Lead.SizeCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_proposal_nobody_approved_does_not_hold_the_next_part_once_the_part_is_merged(bool restart)
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        await BuildPartAsync(f);
        var check = await ProposeNextAsync(f, "job-check");
        await f.Root.GoalSplitTickAsync();
        Assert.Equal("READY_FOR_APPROVAL", f.Status(check));
        if (restart) { f.Root.Persist(); f.Root = f.Open(); }

        f.Git.PrState = "MERGED";
        await f.Root.GoalSplitTickAsync();

        Assert.Equal(f.SavedParts().Parts[1].Id, Text(f.Split()?["partId"]));
        Assert.Equal("RUNNING", f.Status(Text(f.Split()?["replacementMegaTaskId"])));
        Assert.Equal(1, f.Notes("The proposal"));
    }

    [Fact]
    public async Task A_held_proposal_is_marked_and_starting_the_goal_again_judges_it_anew()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        var next = await ProposeNextAsync(f, "job-next");
        var held = await f.Root.ApproveAsync("a", next);
        Assert.False(held.Ok);
        Assert.Contains("Press Start the goal again", held.Reason);
        Assert.Equal(next, Text(f.Split()?["heldMegaTaskId"]));

        for (var index = 0; index < f.Spawned.Count; index++) f.Finished.Add(4001 + index);
        Assert.True((await f.Root.StartAutoTaskAsync("a", new JsonObject { ["timing"] = "discretion", ["grillContext"] = "Again." })).Ok);
        Assert.Null(f.Split());
        f.Projects["a"] = ("Build a page", Fixture.Job("job-again"));
        await f.Root.TickAsync("a");
        f.Lead.Answer(FitsReply);
        var again = await f.Root.ApproveAsync("a", Text(f.Root.Bridge.Find("a", "job-again")?["id"]));
        Assert.True(again.Ok, again.Reason);
        Assert.Equal(2, f.Lead.SizeCalls.Count);
    }

    // As the chat does: the lead's proposal is a new running task that replaces the one before it.
    static async Task<string> ProposeNextAsync(Fixture f, string id)
    {
        f.Projects["a"] = ("Build a page", Fixture.Job(id));
        f.Root.PrepareForNewTask("a");
        await f.Root.TickAsync("a");
        return Text(f.Root.Bridge.Find("a", id)?["id"]);
    }

    static async Task FinishWorkersAsync(Fixture f)
    {
        for (var i = 0; i < 4; i++)
        {
            foreach (var worker in f.Spawned.Where(w => !f.Finished.Contains(f.Spawned.IndexOf(w) + 4001)).ToList()) f.Complete(worker);
            await f.Root.TickAsync("a");
        }
    }

    [Fact]
    public async Task Resume_with_no_choice_takes_the_current_works_checkpoint_when_older_ones_wait()
    {
        // Owner, 13 December 2026: an older stopped part kept its checkpoint, so Resume on the current work answered
        // only "Choose an explicit MegaTask and checkpoint for this project."
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        f.Complete(f.Spawned[0], "BLOCKED");
        await f.Root.TickAsync("a");
        await f.Root.TickAsync("a");
        f.Projects["a"] = ("Build a page", Fixture.Job("job-finish"));
        await f.Root.TickAsync("a");
        var finish = Text(f.Root.Bridge.Find("a", "job-finish")?["id"]);
        Assert.True((await f.Root.ApproveAsync("a", finish)).Ok);
        f.Complete(f.Spawned[^1], "BLOCKED");
        await f.Root.TickAsync("a");
        await f.Root.TickAsync("a");

        // 29 December 2026: a test moved the folder to another branch while the work was stopped. Resume goes back.
        var workBranch = PlanFile.Parse(f.PlanText()).Branch;
        Assert.NotEqual("", workBranch);
        f.Git.Branches.Add("planwharf/build-alpha");
        f.Git.Current = "planwharf/build-alpha";

        // As the app's Resume button: no MegaTask and no checkpoint named. The folder changed since the stop, so the
        // first answer asks to confirm, about the current work; the confirmed one resumes it.
        var asked = await f.Root.ResumeAsync("a");
        Assert.False(asked.Ok);
        Assert.Equal(finish, Text(asked.Details?["megaTaskId"]));
        Assert.Equal(workBranch, f.Git.Current);
        var resumed = await f.Root.ResumeAsync("a", new JsonObject { ["confirmChanges"] = true });

        Assert.True(resumed.Ok, resumed.Reason);
        Assert.Equal(finish, resumed.MegaTaskId);
    }

    // Owner, 1 January 2027: the crew waited for a pull request; after the merge, Resume gave it the code from before.
    [Fact]
    public async Task Resume_takes_work_with_nothing_saved_to_the_newest_main_without_asking()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        f.Complete(f.Spawned[0], "BLOCKED");
        await f.Root.TickAsync("a");
        await f.Root.TickAsync("a");
        f.Git.Newest = "bbbbbbb2222222222222222222222222222222bb";

        var resumed = await f.Root.ResumeAsync("a");

        Assert.True(resumed.Ok, resumed.Reason);
        Assert.Equal(f.Git.Newest, f.Git.Head);
        Assert.Contains("origin/main bbbbbbb", f.PlanText());
        Assert.Contains("moved it to the newest main, bbbbbbb.", f.Root.Store.ToJsonString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Resume_turns_the_crew_back_on_for_work_the_crew_started(bool byCrew)
    {
        // Port of crewAgainAfterResume (2026-11-25): job 45 was stopped with Stop the crew and resumed; the crew
        // stayed off, so the first partial step ended the work instead of going back to the lead.
        using var f = new Fixture();
        f.Lead.Answer(FitsReply);
        var megaId = await f.ProposeAsync();
        if (byCrew)
        {
            await f.EnableAutonomyAsync();
            await f.Root.AutonomyTickAsync();
        }
        else Assert.True((await f.Root.ApproveAsync("a", megaId)).Ok);
        await f.Root.TickAsync("a");
        Assert.Equal("RUNNING", f.Status(megaId));
        Assert.Equal(byCrew ? "autonomy" : "owner", Text(f.Root.Bridge.Target("a", megaId)["approvedBy"]));
        f.Root.Store["mode"] = "auto";
        Assert.True((await f.Root.SetAutonomyAsync("a", false))["ok"]!.GetValue<bool>());
        f.Complete(f.Spawned[^1], "BLOCKED");
        await f.Root.TickAsync("a");
        await f.Root.TickAsync("a");

        var resumed = await f.Root.ResumeAsync("a", new JsonObject { ["confirmChanges"] = true });

        Assert.True(resumed.Ok, resumed.Reason);
        var settings = f.Root.Store["autonomy"]?["a"] as JsonObject;
        Assert.Equal(byCrew, settings?["enabled"]?.GetValue<bool>() == true);
        Assert.Equal(byCrew ? 1 : 0, f.Notes("Resumed work the crew started"));
        if (byCrew)
        {
            Assert.True(settings!["started"]!.GetValue<bool>());
            Assert.Contains(megaId, (settings["approved"] as JsonArray ?? []).Select(Text));
        }
    }

    [Fact]
    public async Task Splitting_one_project_leaves_another_untouched()
    {
        using var f = new Fixture(canSplit: true, projects: ["a", "b"]);
        f.Lead.Answer(FitsReply);
        var other = await f.ProposeAsync("b");
        var otherPlan = f.PlanText("b");
        var (_, part) = await SplitByApprovalAsync(f, "a");

        Assert.Null(f.Split("b"));
        Assert.Equal(otherPlan, f.PlanText("b"));
        Assert.Equal("READY_FOR_APPROVAL", f.Status(other, "b"));
        Assert.Equal("Create index.html", f.Projects["b"].Task.Title);
        Assert.All(f.Prepared, request => Assert.Equal("a", request.ProjectId));
        Assert.Throws<InvalidOperationException>(() => f.Root.Bridge.Target("b", part));
    }

    [Fact]
    public async Task Concurrent_approvals_and_autonomy_during_the_split_make_one_part_and_one_launch()
    {
        using var f = new Fixture(canSplit: true);
        f.Lead.Answer(TooBigReply);
        var original = await f.ProposeAsync();
        var settings = await f.EnableAutonomyAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.BeforePrepare = () => { entered.TrySetResult(); return release.Task; };

        var first = f.Root.ApproveAsync("a", original);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var second = f.Root.ApproveAsync("a", original);
        var tick = f.Root.AutonomyTickAsync();
        release.SetResult();
        var results = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(30));
        await tick.WaitAsync(TimeSpan.FromSeconds(30));
        await f.Root.TickAsync("a");

        Assert.Single(results, result => result.Ok);
        var part = Text(f.Split()?["replacementMegaTaskId"]);
        Assert.Equal("RUNNING", f.Status(part));
        Assert.Single(f.Prepared);
        Assert.Single(f.Spawned);
        Assert.Single(f.Lead.SizeCalls);
        Assert.Equal(1, f.Events("MEGATASK_CANCELLED", original));
        Assert.Equal(1, f.Events("MEGATASK_APPROVED", part));
        Assert.Equal("", Text(settings["stopReason"]));
    }

    // Owner's Nakama, 31 December 2026: the lead was not told the files of the part, and every step whose files were not
    // among them silently got the part's files in place of its own. Four finished steps were blocked for changing
    // exactly the file they were asked to change.
    [Fact]
    public async Task The_lead_knows_the_files_of_the_part_and_each_step_keeps_the_files_it_was_given()
    {
        using var f = new Fixture(canSplit: true);
        f.Lead.Answer(TooBigReply);
        f.Lead.WorkerSplit = """
            {"why":"Two builders.","verify":"codex:gpt-6-luna","parts":[
            {"title":"Engine","detail":"Size code.","files":["engine/size.cs","app/card.cs"],"dependsOn":[],"size":"normal","model":"claude:claude-opus-5-5"},
            {"title":"Elsewhere","detail":"Out of scope.","files":["app/other.cs"],"dependsOn":[],"size":"normal","model":"codex:gpt-6-luna"}]}
            """;
        await f.ProposeAsync();
        await f.EnableAutonomyAsync();

        await f.Root.AutonomyTickAsync();
        await f.Root.AutonomyTickAsync();

        var part = Text(f.Split()?["replacementMegaTaskId"]);
        Assert.Equal("RUNNING", f.Status(part));
        var question = Assert.Single(f.Lead.SplitQuestions);
        Assert.Contains("Assess the size: Judge before launch.", question);
        Assert.Contains("The files planned for this part: engine/size.cs.", question);
        var builds = f.Subs(part).Where(sub => !Text(sub["title"]).StartsWith("Verify", StringComparison.Ordinal)).ToList();
        Assert.Equal(["Engine", "Elsewhere"], builds.Select(sub => Text(sub["title"])));
        Assert.Equal(["engine/size.cs", "app/card.cs"], ((JsonArray)builds[0]["scope"]!).Select(Text));
        Assert.Equal(["app/other.cs"], ((JsonArray)builds[1]["scope"]!).Select(Text));
        Assert.Contains(f.Root.Store["execution"]!["timeline"]!.AsArray().OfType<JsonObject>(), e =>
            e.ToJsonString().Contains("also changes files that were not planned for it: app/card.cs, app/other.cs."));
        Assert.Single(f.Subs(part), sub => Text(sub["title"]).StartsWith("Verify", StringComparison.Ordinal));
    }

    // Owner's log, 31 December 2026: a plan with a mistake was asked again from the beginning, and the lead studied the
    // project for seven more minutes. It sees its own plan now and corrects it.
    [Fact]
    public async Task A_split_that_cannot_be_used_goes_back_to_the_lead_to_correct()
    {
        using var f = new Fixture(canSplit: true);
        f.Lead.Answer(TooBigReply);
        f.Lead.WorkerSplit = """{"why":"One.","verify":"codex:gpt-6-luna","parts":[{"title":"My plan","detail":"No files named."}]}""";
        await f.ProposeAsync();
        await f.EnableAutonomyAsync();

        await f.Root.AutonomyTickAsync();
        await f.Root.AutonomyTickAsync();

        // The third question is the choice of the crew, for the one step that is left.
        Assert.Equal(3, f.Lead.SplitQuestions.Count);
        Assert.DoesNotContain("Your previous reply", f.Lead.SplitQuestions[2]);
        Assert.DoesNotContain("do not read the project again", f.Lead.SplitQuestions[0]);
        Assert.Contains("a part broke a rule", f.Lead.SplitQuestions[1]);
        Assert.Contains("No files named.", f.Lead.SplitQuestions[1]);
        Assert.Contains("do not read the project again", f.Lead.SplitQuestions[1]);
    }

    [Fact]
    public async Task A_size_reply_that_cannot_be_used_goes_back_to_the_lead_to_correct()
    {
        using var f = new Fixture(canSplit: true);
        f.Lead.Answer("""{"verdict":"perhaps","why":"My reasons."}""");
        await f.ProposeAsync();
        await f.EnableAutonomyAsync();

        await f.Root.AutonomyTickAsync();

        Assert.Equal(2, f.Lead.SizeCalls.Count);
        Assert.Contains("(unknown verdict)", f.Lead.SizeCalls[1].Question);
        Assert.Contains("My reasons.", f.Lead.SizeCalls[1].Question);
        Assert.Contains("do not read the project again", f.Lead.SizeCalls[1].Question);
    }

    [Fact]
    public async Task A_part_task_made_before_a_lost_reply_is_adopted_not_made_again()
    {
        using var f = new Fixture(canSplit: true);
        f.Lead.Answer(TooBigReply);
        var original = await f.ProposeAsync();
        f.LoseReply = true;

        Assert.False((await f.Root.ApproveAsync("a", original)).Ok);
        f.Root.Persist();
        f.Root = f.Open();
        f.LoseReply = false;
        // The tick proposes the part from the task it finds; the owner approves that proposal.
        await f.Root.TickAsync("a");
        var part = Text(f.Root.Bridge.Find("a", f.Projects["a"].Task.Id)?["id"]);
        var approved = await f.Root.ApproveAsync("a", part);

        Assert.True(approved.Ok, approved.Reason);
        Assert.Single(f.Prepared);
        Assert.Single(f.Lead.SizeCalls);
        Assert.Equal("proposed", Text(f.Split()?["stage"]));
        Assert.Equal(part, Text(f.Split()?["replacementMegaTaskId"]));
        Assert.Equal(["engine/size.cs"], ((JsonArray)f.Subs(part)[0]["scope"]!).Select(Text));
        Assert.Equal(1, f.Events("MEGATASK_CANCELLED", original));
    }

    [Fact]
    public async Task Gold_with_separate_verifier_keeps_gold_for_build_and_verifier_for_verify()
    {
        using var f = new Fixture(canSplit: true);
        const string goldBuilder = "codex:gpt-6-luna";
        f.Projects["a"] = ("Build a page", Fixture.Job("job-a", new JsonObject
        {
            ["goldModel"] = new JsonObject { ["id"] = goldBuilder, ["provider"] = "codex", ["cli"] = "gpt-6-luna" },
            ["proposedSubTasks"] = new JsonArray(
                new JsonObject { ["title"] = "Build whole goal", ["detail"] = "Build it.", ["assignedModelId"] = goldBuilder },
                new JsonObject { ["title"] = OrchestratorJobBuilding.VerifySliceTitle, ["detail"] = OrchestratorJobBuilding.VerifySliceTitle, ["assignedModelId"] = Gold, ["dependsOn"] = new JsonArray(0) })
        }));

        var (_, part) = await SplitByApprovalAsync(f);

        Assert.Equal(goldBuilder, Text(Assert.Single(f.Prepared).GoldModel?["id"]));
        var subs = f.Subs(part);
        var build = Assert.Single(subs, sub => !Text(sub["title"]).StartsWith("Verify", StringComparison.Ordinal));
        var verify = Assert.Single(subs, sub => Text(sub["title"]).StartsWith(OrchestratorJobBuilding.VerifySliceTitle, StringComparison.Ordinal));
        Assert.Equal(goldBuilder, Text(build["assignedModelId"]));
        Assert.Equal(goldBuilder, Text(build["goldModel"]?["id"]));
        Assert.Equal(Gold, Text(verify["assignedModelId"]));
        Assert.Equal("codex", Text(Assert.Single(f.Spawned)["worker"]?["provider"]));
    }
    static async Task<(string Original, string Part, string Task)> UnstartedPartAsync(Fixture f)
    {
        f.Lead.Answer(TooBigReply);
        var original = await f.ProposeAsync();
        f.Git.FailMergeBase = true;
        Assert.False((await f.Root.ApproveAsync("a", original)).Ok);
        f.Git.FailMergeBase = false;
        var part = Text(f.Split()?["replacementMegaTaskId"]);
        Assert.Equal("READY_FOR_APPROVAL", f.Status(part));
        Assert.Empty(f.Spawned);
        return (original, part, f.Projects["a"].Task.Id);
    }

    [Fact]
    public async Task Whole_override_restores_goal_and_crew_keeps_history_and_retries_after_restart()
    {
        using var f = new Fixture(canSplit: true);
        var (original, part, task) = await UnstartedPartAsync(f);
        var branch = f.Git.Current;
        var goalId = f.SavedParts().GoalId;
        var beforeParts = f.SavedParts();
        var result = await f.Root.DoWholeGoalAsync("a", goalId, task);
        Assert.True(result.Ok, result.Reason);
        var whole = result.MegaTaskId!;
        Assert.NotEqual(original, whole);
        Assert.NotEqual(part, whole);
        Assert.Equal("CANCELLED", f.Status(part));
        Assert.Equal("GOAL_WHOLE", Text(f.Root.Bridge.Target("a", part)["cancelledReason"]));
        Assert.Equal("Build a page", f.Projects["a"].Task.Detail);
        Assert.Equal("Build a page", PlanFile.Parse(f.PlanText()).Goal);
        Assert.Equal(branch, f.Git.Current);
        Assert.Equal("whole", Text(f.Size()?["override"]));
        Assert.All(f.SavedParts().Parts, saved => Assert.Equal("dropped", saved.Status));
        Assert.Equal(beforeParts.Parts.Select(p => (p.Id, p.Title, p.Detail, p.Branch)),
            f.SavedParts().Parts.Select(p => (p.Id, p.Title, p.Detail, p.Branch)));
        Assert.Equal(f.Subs(original).Select(sub => Text(sub["assignedModelId"])), f.Subs(whole).Select(sub => Text(sub["assignedModelId"])));
        Assert.Equal(f.Subs(original).Select(sub => Text(sub["title"])), f.Subs(whole).Select(sub => Text(sub["title"])));
        Assert.Single(f.Spawned);
        Assert.Single(f.Lead.SizeCalls);
        f.Root.Persist();
        f.Root = f.Open();
        var again = await f.Root.DoWholeGoalAsync("a", goalId, task);
        Assert.True(again.Ok, again.Reason);
        Assert.NotNull(again.Snapshot);
        Assert.Equal(whole, again.MegaTaskId);
        Assert.Single(f.Spawned);
        Assert.Equal(2, f.Prepared.Count);
        Assert.Equal(1, f.Events("MEGATASK_CANCELLED", part));
        Assert.Equal(1, f.Events("MEGATASK_APPROVED", whole));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Whole_override_refuses_active_or_completed_parts_without_changing_evidence(bool completed)
    {
        using var f = new Fixture(canSplit: true);
        var (_, part) = await SplitByApprovalAsync(f);
        if (completed)
        {
            f.Git.Head = "bbbbbbb2222222222222222222222222222222bb";
            f.Complete(f.Spawned[0]);
            await f.Root.TickAsync("a");
            f.Complete(f.Spawned[1]);
            await f.Root.TickAsync("a");
        }
        var plan = f.PlanText();
        var saved = f.Size()!.ToJsonString();
        var state = f.Root.Bridge.Target("a", part).ToJsonString();
        var result = await f.Root.DoWholeGoalAsync("a", f.SavedParts().GoalId, f.Projects["a"].Task.Id);
        Assert.False(result.Ok);
        Assert.Contains("Stop and review", result.Reason);
        Assert.Equal(plan, f.PlanText());
        Assert.Equal(saved, f.Size()!.ToJsonString());
        Assert.Equal(state, f.Root.Bridge.Target("a", part).ToJsonString());
        Assert.Single(f.Prepared);
    }

    [Fact]
    public async Task Whole_override_rejects_stale_and_cross_project_identities_without_writes()
    {
        using var f = new Fixture(canSplit: true, projects: ["a", "b"]);
        var (_, _, task) = await UnstartedPartAsync(f);
        await f.ProposeAsync("b");
        var first = f.PlanText();
        var other = f.PlanText("b");
        var saved = f.Size()!.ToJsonString();
        var goalId = f.SavedParts().GoalId;
        Assert.False((await f.Root.DoWholeGoalAsync("b", goalId, task)).Ok);
        Assert.False((await f.Root.DoWholeGoalAsync("a", goalId, "old-task")).Ok);
        Assert.False((await f.Root.DoWholeGoalAsync("a", "g-other", task)).Ok);
        f.Projects["a"] = ("A different goal", f.Projects["a"].Task);
        Assert.False((await f.Root.DoWholeGoalAsync("a", goalId, task)).Ok);
        Assert.Equal(first, f.PlanText());
        Assert.Equal(other, f.PlanText("b"));
        Assert.Equal(saved, f.Size()!.ToJsonString());
        Assert.Empty(f.Spawned);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Whole_override_recovers_task_creation_failure_or_lost_reply_after_restart(bool lostReply)
    {
        using var f = new Fixture(canSplit: true);
        var (_, _, task) = await UnstartedPartAsync(f);
        var goalId = f.SavedParts().GoalId;
        f.FailPrepare = !lostReply;
        f.LoseReply = lostReply;
        Assert.False((await f.Root.DoWholeGoalAsync("a", goalId, task)).Ok);
        Assert.Empty(f.Spawned);
        f.Root.Persist();
        f.Root = f.Open();
        f.FailPrepare = false;
        f.LoseReply = false;
        var result = await f.Root.DoWholeGoalAsync("a", goalId, task);
        Assert.True(result.Ok, result.Reason);
        Assert.Single(f.Spawned);
        Assert.Equal(lostReply ? 2 : 3, f.Prepared.Count);
    }

    [Fact]
    public async Task Whole_override_serializes_duplicate_requests_and_autonomy()
    {
        using var f = new Fixture(canSplit: true);
        var (_, _, task) = await UnstartedPartAsync(f);
        var goalId = f.SavedParts().GoalId;
        await f.EnableAutonomyAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.BeforePrepare = () => { entered.TrySetResult(); return release.Task; };
        var first = f.Root.DoWholeGoalAsync("a", goalId, task);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var second = f.Root.DoWholeGoalAsync("a", goalId, task);
        await f.Root.AutonomyTickAsync().WaitAsync(TimeSpan.FromSeconds(10));
        release.SetResult();
        var results = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.All(results, result => Assert.True(result.Ok, result.Reason));
        Assert.Equal(results[0].MegaTaskId, results[1].MegaTaskId);
        Assert.Single(f.Spawned);
        Assert.Equal(2, f.Prepared.Count);
    }

    [Fact]
    public async Task Whole_override_preserves_gold_and_a_separate_verifier()
    {
        using var f = new Fixture(canSplit: true);
        const string builder = "codex:gpt-6-luna";
        f.Projects["a"] = ("Build a page", Fixture.Job("job-a", new JsonObject
        {
            ["goldModel"] = new JsonObject { ["id"] = builder, ["provider"] = "codex", ["cli"] = "gpt-6-luna" },
            ["proposedSubTasks"] = new JsonArray(
                new JsonObject { ["title"] = "Build whole goal", ["assignedModelId"] = builder },
                new JsonObject { ["title"] = OrchestratorJobBuilding.VerifySliceTitle, ["assignedModelId"] = Gold, ["dependsOn"] = new JsonArray(0) })
        }));
        var (_, _, task) = await UnstartedPartAsync(f);
        f.TickDuringPrepare = true;
        var result = await f.Root.DoWholeGoalAsync("a", f.SavedParts().GoalId, task);
        Assert.True(result.Ok, result.Reason);
        var subs = f.Subs(result.MegaTaskId!);
        Assert.Equal(builder, Text(subs[0]["assignedModelId"]));
        Assert.Equal(Gold, Text(subs[1]["assignedModelId"]));
        Assert.Equal(builder, Text(subs[0]["goldModel"]?["id"]));
        Assert.Equal(Text(subs[0]["id"]), Text(Assert.Single((JsonArray)subs[1]["dependencies"]!)));
        Assert.Single(f.Spawned);
        f.Complete(f.Spawned[0]);
        await f.Root.TickAsync("a");
        Assert.Equal(2, f.Spawned.Count);
        Assert.Equal(Text(subs[1]["id"]), Text(f.Spawned[1]["subTaskId"]));
    }

    [Fact]
    public async Task Whole_override_retries_after_dirty_source_is_saved_without_stashing_or_switching()
    {
        using var f = new Fixture(canSplit: true);
        var (_, part, task) = await UnstartedPartAsync(f);
        var plan = f.PlanText();
        var goalId = f.SavedParts().GoalId;
        var source = Path.Combine(f.Folder(), "unsaved.cs");
        File.WriteAllText(source, "owner edits");
        f.Git.Dirty = " M unsaved.cs";
        var calls = f.Git.Calls.Count;
        var result = await f.Root.DoWholeGoalAsync("a", goalId, task);
        Assert.False(result.Ok);
        Assert.Contains("local changes", result.Reason);
        Assert.Null(f.Size()?["override"]);
        Assert.Null(f.Size()?["wholeStage"]);
        Assert.Equal(plan, f.PlanText());
        Assert.Equal("READY_FOR_APPROVAL", f.Status(part));
        Assert.Equal("owner edits", File.ReadAllText(source));
        Assert.DoesNotContain(f.Git.Calls.Skip(calls), call => call.StartsWith("stash", StringComparison.Ordinal) || call.StartsWith("switch", StringComparison.Ordinal));
        f.Git.Dirty = "";
        Assert.True((await f.Root.DoWholeGoalAsync("a", goalId, task)).Ok);
        Assert.Equal("owner edits", File.ReadAllText(source));
    }

    [Fact]
    public async Task Whole_override_cancellation_after_task_creation_recovers_without_duplicate_task()
    {
        using var f = new Fixture(canSplit: true);
        var (_, _, task) = await UnstartedPartAsync(f);
        var goalId = f.SavedParts().GoalId;
        using var stop = new CancellationTokenSource();
        f.BeforePrepare = () => { stop.Cancel(); return Task.CompletedTask; };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Root.DoWholeGoalAsync("a", goalId, task, stop.Token));
        Assert.Empty(f.Spawned);
        f.BeforePrepare = null;
        f.Root.Persist();
        f.Root = f.Open();
        var result = await f.Root.DoWholeGoalAsync("a", goalId, task);
        Assert.True(result.Ok, result.Reason);
        Assert.Equal(2, f.Prepared.Count);
        Assert.Single(f.Spawned);
    }

    [Fact]
    public async Task Whole_override_recovers_a_split_cancelled_before_part_task_creation()
    {
        using var f = new Fixture(canSplit: true);
        f.Lead.Answer(TooBigReply);
        var original = await f.ProposeAsync();
        f.FailPrepare = true;
        Assert.False((await f.Root.ApproveAsync("a", original)).Ok);
        Assert.Equal("cancelled", Text(f.Split()?["stage"]));
        f.FailPrepare = false;
        var result = await f.Root.DoWholeGoalAsync("a", f.SavedParts().GoalId, f.Projects["a"].Task.Id);
        Assert.True(result.Ok, result.Reason);
        Assert.Single(f.Spawned);
        Assert.Equal(1, f.Events("MEGATASK_CANCELLED", original));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Whole_override_retains_eligibility_and_quota_checks(bool quota)
    {
        using var f = new Fixture(canSplit: true);
        var (_, _, task) = await UnstartedPartAsync(f);
        f.BlockEligibility = !quota;
        if (quota) f.Root.InstallBridgeHooks(new OrchestratorBridgeHooks
        {
            ResolveWorker = (_, _) => null,
            ExplainNoWorker = (_, _) => new JsonObject { ["waiting"] = true, ["message"] = "Waiting for crew quota." }
        });
        var blocked = await f.Root.DoWholeGoalAsync("a", f.SavedParts().GoalId, task);
        Assert.Equal(!quota, !blocked.Ok);
        Assert.Empty(f.Spawned);
        Assert.Equal("whole", Text(f.Size()?["override"]));
        if (!quota)
        {
            f.BlockEligibility = false;
            var whole = Text(f.Root.Bridge.Find("a", Text(f.Size()?["wholeTaskId"]))?["id"]);
            var approved = await f.Root.ApproveAsync("a", whole);
            Assert.True(approved.Ok, approved.Reason);
            Assert.Single(f.Spawned);
        }
    }

    [Fact]
    public async Task Dirty_refusal_leaves_part_one_approvable_and_restart_clears_stale_override()
    {
        using var f = new Fixture(canSplit: true);
        var (_, part, task) = await UnstartedPartAsync(f);
        var goalId = f.SavedParts().GoalId;
        f.Git.Dirty = " M unsaved.cs";
        Assert.False((await f.Root.DoWholeGoalAsync("a", goalId, task)).Ok);
        Assert.Null(f.Size()?["override"]);
        f.Git.Dirty = "";
        var partApproved = await f.Root.ApproveAsync("a", part);
        Assert.True(partApproved.Ok, partApproved.Reason);
        Assert.Single(f.Spawned);
        f.Finished.Add(4001);
        Assert.True((await f.Root.ResetWorkAsync("a")).Ok);
        Assert.Null(f.Size());
        Assert.Null(f.Split());
    }

    [Fact]
    public async Task Whole_override_preserves_typed_goldModel_and_works_before_part_creation()
    {
        using var f = new Fixture(canSplit: true);
        const string goldBuilder = "codex:gpt-6-luna";
        var raw = new JsonObject
        {
            ["proposedSubTasks"] = new JsonArray(
                new JsonObject { ["title"] = "Build whole goal", ["assignedModelId"] = Gold },
                new JsonObject { ["title"] = OrchestratorJobBuilding.VerifySliceTitle, ["assignedModelId"] = Gold, ["dependsOn"] = new JsonArray(0) })
        };
        f.Projects["a"] = ("Build a page", new NotebookTask("job-a", "Create index.html", Detail: "Create index.html",
            Status: "running", RevisionId: "1", ExecutionVersion: 2, Raw: raw, Source: "chat",
            GoldModel: new ModelCandidate(goldBuilder, Label: goldBuilder, Provider: "codex")));
        f.Lead.Answer(TooBigReply);
        var original = await f.ProposeAsync();
        f.Git.FailSwitch = true;
        Assert.False((await f.Root.ApproveAsync("a", original)).Ok);
        f.Git.FailSwitch = false;
        Assert.Null(f.Split());

        var result = await f.Root.DoWholeGoalAsync("a", f.SavedParts().GoalId, f.Projects["a"].Task.Id);
        Assert.True(result.Ok, result.Reason);
        Assert.Equal(goldBuilder, Text(f.Prepared.Single().GoldModel?["id"]));
        var subs = f.Subs(result.MegaTaskId!);
        Assert.Equal(goldBuilder, Text(subs[0]["assignedModelId"]));
        Assert.Equal(goldBuilder, Text(subs[0]["goldModel"]?["id"]));
        Assert.Equal(Gold, Text(subs[1]["assignedModelId"]));
        Assert.Equal("CANCELLED", f.Status(original));
        Assert.Equal("GOAL_WHOLE", Text(f.Root.Bridge.Target("a", original)["cancelledReason"]));
    }

    [Fact]
    public async Task Whole_override_does_not_exempt_a_later_different_goal_from_assessment()
    {
        using var f = new Fixture(canSplit: true);
        var (_, _, task) = await UnstartedPartAsync(f);
        var goalId = f.SavedParts().GoalId;
        Assert.True((await f.Root.DoWholeGoalAsync("a", goalId, task)).Ok);
        var old = f.Size()!.ToJsonString();
        f.Projects["a"] = ("A different goal", Fixture.Job("new-goal-task"));
        await f.Root.TickAsync("a");
        var next = Text(f.Root.Bridge.Find("a", "new-goal-task")?["id"]);
        Assert.False((await f.Root.DoWholeGoalAsync("a", goalId, task)).Ok);
        Assert.Equal(old, f.Size()!.ToJsonString());
        f.Lead.Answer(FitsReply);
        await f.Root.ApproveAsync("a", next);
        Assert.Equal(2, f.Lead.SizeCalls.Count);
        Assert.NotEqual(goalId, Text(f.Size()?["goalId"]));
        Assert.Null(f.Size()?["override"]);
    }

    async Task BuildPartAsync(Fixture f)
    {
        f.Git.Head = f.Git.Head.StartsWith("b", StringComparison.Ordinal)
            ? "ccccccc3333333333333333333333333333333cc" : "bbbbbbb2222222222222222222222222222222bb";
        for (var i = 0; i < 10; i++)
        {
            foreach (var worker in f.Spawned.Where(w => !f.Finished.Contains(f.Spawned.IndexOf(w) + 4001)).ToList())
                f.Complete(worker);
            await f.Root.TickAsync("a");
            if (Text(f.Split()?["stage"]) == "built") return;
        }
        Assert.Equal("built", Text(f.Split()?["stage"]));
    }

    [Theory]
    [InlineData("MISSING")]
    [InlineData("OPEN")]
    [InlineData("UNKNOWN")]
    [InlineData("MERGED")]
    public async Task Only_confirmed_merge_advances_even_after_restart(string state)
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        await BuildPartAsync(f);
        f.Git.PrState = state;
        f.Git.MergedAt = null;
        f.Root.Persist();
        f.Root = f.Open();
        await f.Root.GoalSplitTickAsync();
        Assert.Equal("built", Text(f.Split()?["stage"]));
        Assert.Single(f.Prepared);
        Assert.Equal("suggested", f.SavedParts().Parts[1].Status);
    }

    [Fact]
    public async Task Closed_unmerged_pr_pauses_and_announces_once()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        await BuildPartAsync(f);
        var settings = await f.EnableAutonomyAsync();
        f.Git.PrState = "CLOSED";
        await f.Root.GoalSplitTickAsync();
        await f.Root.GoalSplitTickAsync();
        Assert.True((bool)f.Split()!["chainPaused"]!);
        Assert.Equal("PR_CLOSED", Text(f.Split()?["pauseReason"]));
        Assert.Equal("needs_owner", Text(f.Split()?["chainAlert"]?["type"]));
        Assert.Equal("GOAL_PART_PR_CLOSED", Text(settings["stopReason"]));
        Assert.Single(f.Prepared);
        Assert.Equal(1, f.Notes("The part pull request was closed"));
    }

    [Fact]
    public async Task Merge_starts_next_branch_preserves_crew_and_announces_once_across_restart()
    {
        using var f = new Fixture(canSplit: true);
        var (_, first) = await SplitByApprovalAsync(f);
        await BuildPartAsync(f);
        var next = f.SavedParts().Parts[1];
        f.Git.PrState = "MERGED";
        await f.Root.GoalSplitTickAsync();
        Assert.Equal("proposed", Text(f.Split()?["stage"]));
        Assert.Equal("merged", f.SavedParts().Parts[0].Status);
        Assert.Equal("building", f.SavedParts().Parts[1].Status);
        Assert.Equal(next.Branch, f.Git.Current);
        Assert.Contains("switch --no-track -c " + next.Branch + " origin/main", f.Git.Calls);
        var second = Text(f.Split()?["replacementMegaTaskId"]);
        Assert.Equal("RUNNING", f.Status(second));
        Assert.Equal(f.Subs(first).Select(sub => Text(sub["assignedModelId"])), f.Subs(second).Select(sub => Text(sub["assignedModelId"])));
        Assert.Equal("Part 1 of 2 was merged: Planwharf started part 2, Show the card.", Text(f.Split()?["chainAlert"]?["text"]));
        Assert.Contains((JsonArray)f.Split()!["startedKeys"]!, key => Text(key) == "part-started:" + next.Id);
        f.Root.Persist(); f.Root = f.Open();
        await f.Root.GoalSplitTickAsync();
        Assert.Equal(2, f.Prepared.Count);
        Assert.Equal(1, f.Events("MEGATASK_APPROVED", second));
        Assert.Equal(1, f.Notes("Part 1 of 2 was merged"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Owner_stop_holds_a_merged_part_until_resume(bool graceful)
    {
        using var f = new Fixture(canSplit: true);
        var (_, first) = await SplitByApprovalAsync(f);
        await BuildPartAsync(f);
        var stopped = graceful ? await f.Root.PauseAfterCurrentAsync("a", first) : await f.Root.StopAsync("a", first);
        Assert.True(stopped.Ok, stopped.Reason);
        f.Git.PrState = "MERGED";
        await f.Root.GoalSplitTickAsync();
        Assert.Single(f.Prepared);
        Assert.Equal("OWNER_STOPPED", Text(f.Split()?["pauseReason"]));
        Assert.True((await f.Root.ResumeAsync("a")).Ok);
        Assert.Equal(2, f.Prepared.Count);
    }

    [Fact]
    public async Task Failed_part_pauses_even_when_its_pr_is_merged()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        f.Complete(f.Spawned[0], "FAILED");
        await f.Root.TickAsync("a");
        f.Git.PrState = "MERGED";
        await f.Root.GoalSplitTickAsync();
        Assert.True((bool)f.Split()!["chainPaused"]!);
        Assert.Equal("PART_FAILED", Text(f.Split()?["pauseReason"]));
        Assert.Single(f.Prepared);
    }

    [Fact]
    public async Task Autonomy_limit_holds_next_part_and_final_merge_alone_completes_goal()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        await BuildPartAsync(f);
        var settings = await f.EnableAutonomyAsync();
        settings["approved"] = new JsonArray(Enumerable.Range(0, Autonomy.LIMITS.MaxMegaTasks).Select(i => (JsonNode?)JsonValue.Create("old-" + i)).ToArray());
        f.Git.PrState = "MERGED";
        await f.Root.GoalSplitTickAsync();
        Assert.Equal("MEGATASK_LIMIT", Text(settings["stopReason"]));
        Assert.Single(f.Prepared);
        settings = await f.EnableAutonomyAsync();
        await f.Root.GoalSplitTickAsync();
        await f.Root.TickAsync("a");
        Assert.Equal(2, f.Prepared.Count);
        await BuildPartAsync(f);
        Assert.NotEqual("GOAL_REACHED", Text(settings["stopReason"]));
        await f.Root.GoalSplitTickAsync();
        Assert.Equal("GOAL_REACHED", Text(settings["stopReason"]));
        Assert.Equal("complete", Text(f.Split()?["stage"]));
        Assert.All(f.SavedParts().Parts, p => Assert.Equal("merged", p.Status));
        Assert.True((bool)f.Split()!["chainAlert"]!["done"]!);
    }

    [Theory]
    [InlineData("merged")]
    [InlineData("preparing")]
    [InlineData("prepared")]
    [InlineData("lost-reply")]
    [InlineData("tasked")]
    [InlineData("proposed")]
    public async Task Restart_recovers_each_continuation_boundary_without_duplicate_tasks(string boundary)
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        await BuildPartAsync(f);
        f.Git.PrState = "MERGED";
        using var cancel = new CancellationTokenSource();
        if (boundary == "merged")
        {
            Assert.True(new PlanFile(f.Git).UpdatePartStatus(f.Folder(), "Build a page", Text(f.Split()?["partId"]), "merged"));
            f.Split()!["stage"] = "merged";
        }
        else
        {
            f.Git.FailSwitch = boundary == "preparing";
            f.FailPrepare = boundary == "prepared";
            f.LoseReply = boundary == "lost-reply";
            if (boundary == "tasked") f.BeforePrepare = () => { cancel.Cancel(); return Task.CompletedTask; };
            if (boundary == "tasked")
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Root.GoalSplitTickAsync(cancel.Token));
            else await f.Root.GoalSplitTickAsync();
            if (boundary == "proposed") f.Split()!.Remove("startedKeys");
        }
        var tasksMade = f.Prepared.Count;
        f.Root.Persist(); f.Root = f.Open();
        f.Git.FailSwitch = f.FailPrepare = f.LoseReply = false;
        f.BeforePrepare = null;
        if (f.Split()?["chainPaused"]?.GetValue<bool>() == true)
            Assert.True((await f.Root.ResumeAsync("a")).Ok);
        await f.Root.GoalSplitTickAsync();
        await f.Root.GoalSplitTickAsync();
        var second = Text(f.Split()?["replacementMegaTaskId"]);
        Assert.Equal("RUNNING", f.Status(second));
        Assert.Equal(boundary == "prepared" ? 3 : 2, f.Prepared.Count);
        Assert.Equal(1, f.Events("MEGATASK_APPROVED", second));
        Assert.Equal(1, f.Notes("Part 1 of 2 was merged"));
        Assert.Single((JsonArray)f.Split()!["startedKeys"]!);
        if (boundary is "lost-reply" or "tasked" or "proposed") Assert.Equal(tasksMade, f.Prepared.Count);
    }

    [Fact]
    public async Task Dependency_dag_waits_for_both_predecessors_and_does_not_finish_early()
    {
        using var f = new Fixture(canSplit: true);
        f.Lead.Answer("""
            {"verdict":"too-big","why":"Three areas.","areas":3,"files":23,"steps":12,"cases":18,"parts":[
            {"title":"Engine","detail":"Engine work.","files":["engine.cs"],"dependsOn":[]},
            {"title":"Card","detail":"Card work.","files":["card.cs"],"dependsOn":[]},
            {"title":"Phone","detail":"Phone work.","files":["phone.cs"],"dependsOn":[0,1]}]}
            """);
        var original = await f.ProposeAsync();
        Assert.True((await f.Root.ApproveAsync("a", original)).Ok);
        await BuildPartAsync(f);
        f.Git.PrState = "MERGED";
        await f.Root.GoalSplitTickAsync();
        Assert.Equal(2, (int)f.Split()!["partNumber"]!);
        Assert.Equal("suggested", f.SavedParts().Parts[2].Status);
        await BuildPartAsync(f);
        f.Git.PrState = "OPEN";
        await f.Root.GoalSplitTickAsync();
        Assert.Equal(2, f.Prepared.Count);
        f.Git.PrState = "MERGED";
        await f.Root.GoalSplitTickAsync();
        Assert.Equal(3, (int)f.Split()!["partNumber"]!);
        Assert.Equal(["merged", "merged", "building"], f.SavedParts().Parts.Select(p => p.Status));
        Assert.Equal("Part 2 of 3 was merged: Planwharf started part 3, Phone.", Text(f.Split()?["chainAlert"]?["text"]));
    }

    [Fact]
    public async Task No_ready_part_with_unmerged_dependencies_pauses_instead_of_goal_reached()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        await BuildPartAsync(f);
        var settings = await f.EnableAutonomyAsync();
        var text = f.PlanText().Replace("Status: suggested", "Status: building", StringComparison.Ordinal);
        Assert.NotEqual(f.PlanText(), text);
        File.WriteAllText(PlanFile.PlanPath(f.Folder()), text);
        f.Git.PrState = "MERGED";
        await f.Root.GoalSplitTickAsync();
        Assert.True((bool)f.Split()!["chainPaused"]!);
        Assert.NotEqual("GOAL_REACHED", Text(settings["stopReason"]));
        Assert.Single(f.Prepared);
    }

    [Fact]
    public async Task Gold_and_separate_verifier_survive_merge_continuation()
    {
        using var f = new Fixture(canSplit: true);
        const string builder = "codex:gpt-6-luna";
        f.Projects["a"] = ("Build a page", Fixture.Job("job-a", new JsonObject
        {
            ["goldModel"] = new JsonObject { ["id"] = builder, ["provider"] = "codex", ["cli"] = "gpt-6-luna" },
            ["proposedSubTasks"] = new JsonArray(
                new JsonObject { ["title"] = "Build whole goal", ["assignedModelId"] = builder },
                new JsonObject { ["title"] = OrchestratorJobBuilding.VerifySliceTitle, ["assignedModelId"] = Gold, ["dependsOn"] = new JsonArray(0) })
        }));
        await SplitByApprovalAsync(f);
        await BuildPartAsync(f);
        f.Git.PrState = "MERGED";
        f.TickDuringPrepare = true;
        await f.Root.GoalSplitTickAsync();
        Assert.Equal(builder, Text(f.Prepared[1].GoldModel?["id"]));
        var subs = f.Subs(Text(f.Split()?["replacementMegaTaskId"]));
        Assert.Equal(builder, Text(subs[0]["assignedModelId"]));
        Assert.Equal(Gold, Text(subs[1]["assignedModelId"]));
        Assert.Equal(["app/card.cs"], ((JsonArray)subs[0]["scope"]!).Select(Text));
    }

    // Owner's job 80c, 28 December 2026: part 1 ended with its files not committed, so the chain paused. The owner then
    // committed, pushed and merged it, and part 2 never started.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_part_committed_after_it_finished_goes_on_once_merged(bool restart)
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        var settings = await f.EnableAutonomyAsync();
        f.Git.Dirty = "?? src/new.cs";
        for (var i = 0; i < 2; i++)
        {
            foreach (var worker in f.Spawned.Where(w => !f.Finished.Contains(f.Spawned.IndexOf(w) + 4001)).ToList()) f.Complete(worker);
            await f.Root.TickAsync("a");
        }
        await f.Root.AutonomyTickAsync();
        Assert.Equal("GOAL_PART_NOT_BUILT", Text(settings["stopReason"]));
        await f.Root.GoalSplitTickAsync();
        Assert.Equal("proposed", Text(f.Split()?["stage"]));
        Assert.True(f.Split()!["chainPaused"]!.GetValue<bool>());

        f.Git.Dirty = "";
        f.Git.Head = "ccccccc3333333333333333333333333333333cc";
        if (restart) { f.Root.Persist(); f.Root = f.Open(); }
        await f.Root.GoalSplitTickAsync();
        Assert.Equal("built", Text(f.Split()?["stage"]));
        Assert.Single(f.Prepared);

        f.Git.PrState = "MERGED";
        await f.Root.GoalSplitTickAsync();
        await f.Root.AutonomyTickAsync();
        await f.Root.TickAsync("a");
        Assert.Equal(2, f.Prepared.Count);
        Assert.Equal("RUNNING", f.Status(Text(f.Split()?["replacementMegaTaskId"])));
    }

    // 28 December 2026: the owner's project did nothing for 39 minutes, and no record said why.
    [Fact]
    public async Task Automatic_work_that_does_not_go_on_says_in_the_diary_where_it_is()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        await f.EnableAutonomyAsync();
        await f.Root.AutonomyTickAsync();
        Assert.StartsWith("next step: ", f.Root.AutonomyDiary["a:step"]);
        Assert.False(f.Root.AutonomyDiary.ContainsKey("a:slow"));

        var release = new TaskCompletionSource();
        var before = Orchestrator.AutonomySlowMs;
        try
        {
            Orchestrator.AutonomySlowMs = 0;
            var other = f.Root.WithProjectGateAsync("a", () => release.Task);
            var waiting = f.Root.AutonomyTickAsync();
            await f.Root.AutonomyTickAsync();
            Assert.Equal("not finished for a long time, at: waiting for another order of this project", f.Root.AutonomyDiary["a:slow"]);
            release.SetResult();
            await other;
            await waiting;
        }
        finally { release.TrySetResult(); Orchestrator.AutonomySlowMs = before; }
    }

    // 28 and 29 December 2026: the monitor starts both ticks together. The one of the split parts was always at the owner's
    // project first, and the automatic work skipped its turn every time without a word: Let the crew do it did nothing.
    [Fact]
    public async Task Automatic_work_waits_for_the_tick_of_the_split_parts_instead_of_skipping_its_turn()
    {
        using var f = new Fixture(canSplit: true);
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.RunCommand = async (_, _, _) =>
        {
            asked.TrySetResult();
            await answer.Task;
            return new JsonObject { ["exitCode"] = 0, ["stdout"] = "[]", ["stderr"] = "" };
        };
        f.Root = f.Open();
        await SplitByApprovalAsync(f);
        await BuildPartAsync(f);
        await f.EnableAutonomyAsync();

        var parts = f.Root.GoalSplitTickAsync();
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(20));
        var automatic = f.Root.AutonomyTickAsync();
        answer.SetResult();
        await parts;
        await automatic;

        Assert.StartsWith("next step: ", f.Root.AutonomyDiary.GetValueOrDefault("a:step", "(skipped)"));
        Assert.Equal("GOAL_PART_BUILT", Text(f.Root.Store["autonomy"]!["a"]!["stopReason"]));
    }

    [Fact]
    public async Task Automatic_work_turned_off_while_it_waits_does_not_start()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        await f.EnableAutonomyAsync();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var other = f.Root.WithProjectGateAsync("a", () => release.Task);
        var automatic = f.Root.AutonomyTickAsync();
        f.Root.Store["autonomy"]!["a"] = new JsonObject { ["enabled"] = false };
        release.SetResult();
        await other;
        await automatic;
        Assert.False(f.Root.AutonomyDiary.ContainsKey("a:step"));
    }

    [Fact]
    public async Task Autonomy_waiting_for_merge_continues_from_its_own_tick()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        var settings = await f.EnableAutonomyAsync();
        await BuildPartAsync(f);
        await f.Root.AutonomyTickAsync();
        Assert.Equal("GOAL_PART_BUILT", Text(settings["stopReason"]));
        f.Git.PrState = "MERGED";
        await f.Root.AutonomyTickAsync();
        await f.Root.TickAsync("a");
        Assert.Equal(2, f.Prepared.Count);
        Assert.Equal("", Text(settings["stopReason"]));
        Assert.Equal("RUNNING", f.Status(Text(f.Split()?["replacementMegaTaskId"])));
    }

    [Fact]
    public async Task Disabling_autonomy_holds_merge_until_owner_enables_it()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        await BuildPartAsync(f);
        await f.EnableAutonomyAsync();
        await f.Root.SetAutonomyAsync("a", false);
        f.Git.PrState = "MERGED";
        await f.Root.GoalSplitTickAsync();
        Assert.Single(f.Prepared);
        Assert.Equal("OWNER_STOPPED", Text(f.Split()?["pauseReason"]));
        await f.EnableAutonomyAsync();
        await f.Root.GoalSplitTickAsync();
        Assert.Equal(2, f.Prepared.Count);
    }

    [Fact]
    public async Task Concurrent_monitors_create_and_approve_one_next_part()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        await BuildPartAsync(f);
        f.Git.PrState = "MERGED";
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.BeforePrepare = () => { entered.TrySetResult(); return release.Task; };
        var first = f.Root.GoalSplitTickAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var second = f.Root.GoalSplitTickAsync();
        release.SetResult();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(2, f.Prepared.Count);
        Assert.Equal(1, f.Events("MEGATASK_APPROVED", Text(f.Split()?["replacementMegaTaskId"])));
        Assert.Equal(1, f.Notes("Part 1 of 2 was merged"));
    }

    [Fact]
    public async Task An_unrelated_task_with_the_same_goal_cannot_trigger_continuation()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        await BuildPartAsync(f);
        f.Projects["a"] = ("Build a page", Fixture.Job("unrelated"));
        f.Git.PrState = "MERGED";
        await f.Root.GoalSplitTickAsync();
        Assert.Single(f.Prepared);
        Assert.Equal("built", Text(f.Split()?["stage"]));
    }

    [Fact]
    public async Task Refused_approval_can_resume_without_recreating_the_next_part()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        await BuildPartAsync(f);
        f.Git.PrState = "MERGED";
        f.BlockEligibility = true;
        await f.Root.GoalSplitTickAsync();
        Assert.True((bool)f.Split()!["chainPaused"]!);
        Assert.Equal(2, f.Prepared.Count);
        f.BlockEligibility = false;
        var resumed = await f.Root.ResumeAsync("a");
        Assert.True(resumed.Ok, resumed.Reason);
        Assert.False((bool)f.Split()!["chainPaused"]!);
        Assert.Equal("RUNNING", f.Status(Text(f.Split()?["replacementMegaTaskId"])));
        Assert.Equal(2, f.Prepared.Count);
    }

    // The engine's command runner (OrchestratorOptions.RunCommand) answers gh when it is set; a merged
    // entry without a mergedAt stamp is never a merge.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Merge_is_read_through_the_engine_command_runner(bool stamped)
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        await BuildPartAsync(f);
        var branch = Text(f.Split()?["branch"]);
        var calls = new List<(string Command, string Args, string Cwd)>();
        f.RunCommand = (command, args, options) =>
        {
            calls.Add((command, string.Join(" ", args), Text(options?["cwd"])));
            var state = args[args.ToList().IndexOf("--state") + 1];
            var list = state == "merged"
                ? new JsonArray(new JsonObject { ["headRefName"] = branch, ["state"] = "MERGED", ["mergedAt"] = stamped ? "2026-01-02T00:00:00Z" : "" })
                : new JsonArray();
            return Task.FromResult(new JsonObject { ["status"] = 0, ["stdout"] = list.ToJsonString(), ["stderr"] = "" });
        };
        f.Git.PrState = stamped ? "MISSING" : "MERGED";
        f.Root.Persist(); f.Root = f.Open();
        await f.Root.GoalSplitTickAsync();
        Assert.Contains(calls, call => call.Command == "gh" && call.Args.StartsWith("pr list --state merged", StringComparison.Ordinal) && call.Cwd == f.Folder());
        Assert.Equal(stamped ? "proposed" : "built", Text(f.Split()?["stage"]));
        Assert.Equal(stamped ? 2 : 1, f.Prepared.Count);
        Assert.Equal(stamped ? "merged" : "built", f.SavedParts().Parts[0].Status);
    }

    [Fact]
    public async Task Closed_pr_pauses_without_autonomy_and_resume_continues_once_a_replacement_merges()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        await BuildPartAsync(f);
        f.Git.PrState = "CLOSED";
        await f.Root.GoalSplitTickAsync();
        Assert.True((bool)f.Split()!["chainPaused"]!);
        Assert.Equal("PR_CLOSED", Text(f.Split()?["pauseReason"]));
        Assert.Equal("built", f.SavedParts().Parts[0].Status);
        f.Git.PrState = "MERGED";
        await f.Root.GoalSplitTickAsync();
        Assert.Single(f.Prepared);
        var resumed = await f.Root.ResumeAsync("a");
        Assert.True(resumed.Ok, resumed.Reason);
        Assert.Equal(2, f.Prepared.Count);
        Assert.False((bool)f.Split()!["chainPaused"]!);
        Assert.Equal("RUNNING", f.Status(Text(f.Split()?["replacementMegaTaskId"])));
    }

    // Owner, 30 December 2026: every turn put the same checks together again and wrote the same 9 MB several times.
    [Fact]
    public async Task A_turn_where_nothing_changed_writes_nothing_and_a_changed_check_is_still_seen()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        f.Complete(f.Spawned[0], "COMPLETE", CheckTestsArray("dotnet test", "PASSED", "ok"), ObservedCommandLog("dotnet test", 0));
        for (var i = 0; i < 3; i++) await f.Root.TickAsync("a");
        var file = f.Root.State.StateFile!;
        var old = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        f.Root.Persist();
        var before = File.ReadAllText(file);
        File.SetLastWriteTimeUtc(file, old);
        f.Root.Persist();
        Assert.NotEqual(old, File.GetLastWriteTimeUtc(file)); // something else touched it: written
        var written = File.GetLastWriteTimeUtc(file);
        await Task.Delay(20);
        f.Root.Persist();
        Assert.Equal(written, File.GetLastWriteTimeUtc(file));
        Assert.Equal(before, File.ReadAllText(file));
        f.Root.Store["mode"] = "auto";
        f.Root.Persist();
        Assert.NotEqual(before, File.ReadAllText(file));

        var mega = f.Root.Store["execution"]!["megaTasks"]!.AsArray().OfType<JsonObject>().Last();
        var result = f.Root.Store["execution"]!["results"]!.AsArray().OfType<JsonObject>().Last();
        for (var i = 0; i < 3; i++) f.Root.Bridge.Paint(mega);
        Assert.NotEqual("failed", Text(mega["checkOutcomes"]?["outcome"]));
        result["checkOutcomes"]!["entries"]!.AsArray().Add((JsonNode)new JsonObject { ["command"] = "npm test", ["outcome"] = "failed",
            ["provenance"] = "observed", ["exitCode"] = 1, ["required"] = true, ["runtime"] = true, ["attemptId"] = result["attemptId"]!.DeepClone() });
        f.Root.Bridge.Paint(mega);
        Assert.Equal("failed", Text(mega["checkOutcomes"]?["outcome"]));
    }

    [Fact]
    public async Task A_failed_part_goes_back_to_be_corrected_twice_and_then_stops_once()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        var settings = await f.EnableAutonomyAsync();
        var mega = Text(f.Split()?["replacementMegaTaskId"]);
        for (var round = 1; round <= 2; round++)
        {
            f.Complete(f.Spawned[^1], "FAILED");
            await f.Root.TickAsync("a");
            await f.Root.GoalSplitTickAsync();
            await f.Root.AutonomyTickAsync();
            Assert.Equal(round + 1, f.Spawned.Count);
            Assert.Equal(mega, Text(f.Spawned[^1]["megaTaskId"]));
            Assert.Equal(Text(f.Spawned[0]["subTaskId"]), Text(f.Spawned[^1]["subTaskId"]));
            Assert.Contains("Correct now what it found", f.Spawned[^1].ToJsonString());
            Assert.Contains("Fixture worker finished.", f.Spawned[^1].ToJsonString());
            Assert.Equal("", Text(settings["stopReason"]));
            Assert.Equal(1, f.Notes($"A step found mistakes in this part. The crew corrects them (try {round} of 2)"));
            Assert.Equal(0, f.Notes("The split part failed or is blocked"));
        }
        f.Complete(f.Spawned[^1], "FAILED");
        await f.Root.TickAsync("a");
        await f.Root.AutonomyTickAsync();
        Assert.Equal(3, f.Spawned.Count);
        await f.Root.AutonomyTickAsync();
        Assert.Equal("GOAL_PART_FAILED", Text(settings["stopReason"]));
        Assert.Equal("PART_FAILED", Text(f.Split()?["pauseReason"]));
        Assert.Equal(1, f.Notes("The split part failed or is blocked"));
        Assert.Equal("needs_owner", Text(f.Split()?["chainAlert"]?["type"]));
        f.Git.PrState = "MERGED";
        await f.Root.GoalSplitTickAsync();
        Assert.Single(f.Prepared);
        Assert.NotEqual("built", Text(f.Split()?["stage"]));
    }

    [Fact]
    public async Task Autonomy_limit_is_checked_again_before_approving_the_next_part()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        await BuildPartAsync(f);
        var settings = await f.EnableAutonomyAsync();
        f.Git.PrState = "MERGED";
        f.BeforePrepare = () =>
        {
            settings["approved"] = new JsonArray(Enumerable.Range(0, Autonomy.LIMITS.MaxMegaTasks).Select(i => (JsonNode?)JsonValue.Create("old-" + i)).ToArray());
            return Task.CompletedTask;
        };
        await f.Root.GoalSplitTickAsync();
        var second = Text(f.Split()?["replacementMegaTaskId"]);
        Assert.Equal(2, f.Prepared.Count);
        Assert.Equal("MEGATASK_LIMIT", Text(settings["stopReason"]));
        Assert.Equal("READY_FOR_APPROVAL", f.Status(second));
        Assert.Equal(0, f.Events("MEGATASK_APPROVED", second));
        f.BeforePrepare = null;
        settings = await f.EnableAutonomyAsync();
        await f.Root.GoalSplitTickAsync();
        Assert.Equal(2, f.Prepared.Count);
        Assert.Equal(1, f.Events("MEGATASK_APPROVED", second));
        Assert.Contains((JsonArray)settings["approved"]!, id => Text(id) == second);
    }

    [Fact]
    public async Task A_restart_while_built_and_waiting_starts_the_next_part_once_after_the_merge()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        await BuildPartAsync(f);
        f.Git.PrState = "OPEN";
        await f.Root.GoalSplitTickAsync();
        f.Root.Persist(); f.Root = f.Open();
        Assert.Equal("built", Text(f.Split()?["stage"]));
        f.Git.PrState = "MERGED";
        await f.Root.GoalSplitTickAsync();
        f.Root.Persist(); f.Root = f.Open();
        await f.Root.GoalSplitTickAsync();
        Assert.Equal(2, f.Prepared.Count);
        Assert.Equal(1, f.Events("MEGATASK_APPROVED", Text(f.Split()?["replacementMegaTaskId"])));
        Assert.Equal(1, f.Notes("Part 1 of 2 was merged"));
    }

    [Fact]
    public async Task A_failed_part_is_not_corrected_on_another_branch_nor_when_the_owner_is_needed()
    {
        foreach (var needsOwner in new[] { false, true })
        {
            using var f = new Fixture(canSplit: true);
            await SplitByApprovalAsync(f);
            var settings = await f.EnableAutonomyAsync();
            f.Complete(f.Spawned[0], "FAILED");
            await f.Root.TickAsync("a");
            if (needsOwner) f.Root.Store["execution"]!["results"]![0]!["blockers"] = new JsonArray("Needs the owner: a key");
            else { f.Git.Current = "something-else"; f.Git.Dirty = " M notes.txt"; } // unsaved files keep the folder there
            await f.Root.AutonomyTickAsync();
            Assert.Single(f.Spawned);
            Assert.Equal("GOAL_PART_FAILED", Text(settings["stopReason"]));
            Assert.Equal(needsOwner ? 0 : 1, f.Notes("The part could not go back to the crew for its corrections"));
        }
    }

    // The part the owner's update finds already stopped: Let the crew do it sends it back too, and it can be built.
    [Fact]
    public async Task A_part_that_stopped_before_is_corrected_after_let_the_crew_do_it()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        f.Complete(f.Spawned[0], "FAILED");
        await f.Root.TickAsync("a");
        await f.Root.GoalSplitTickAsync();
        Assert.Equal("PART_FAILED", Text(f.Split()?["pauseReason"]));
        Assert.Single(f.Spawned);
        await f.EnableAutonomyAsync();
        await f.Root.AutonomyTickAsync();
        Assert.Equal(2, f.Spawned.Count);
        await BuildPartAsync(f);
        Assert.Single(f.Prepared);
    }

    // Owner's Nakama, 31 December 2026: the steps of a part had failed, Let the crew do it said "Crew working", and nothing
    // ever started again. The part goes back to the crew once; when it fails again, the stop is said again.
    [Fact]
    public async Task Let_the_crew_do_it_starts_a_failed_part_again()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        await f.EnableAutonomyAsync();
        async Task FailAsync()
        {
            for (var i = 0; i < 6 && (bool?)f.Split()!["chainPaused"] != true; i++)
            {
                f.Complete(f.Spawned[^1], "FAILED");
                await f.Root.TickAsync("a");
                await f.Root.AutonomyTickAsync();
            }
            Assert.Equal("PART_FAILED", Text(f.Split()?["pauseReason"]));
        }
        await FailAsync();
        for (var press = 0; press < 2; press++)
        {
            var before = f.Spawned.Count;
            var settings = await f.EnableAutonomyAsync();
            await f.Root.AutonomyTickAsync();
            await f.Root.AutonomyTickAsync();
            Assert.Equal(before + 1, f.Spawned.Count);
            Assert.Equal("", Text(settings["stopReason"]));
            await FailAsync();
            Assert.Equal("GOAL_PART_FAILED", Text(settings["stopReason"]));
        }
        Assert.Equal(2, f.Notes("The failed steps start again"));
    }

    // Review of pull request 461: work that failed while the crew was on started again although nobody had asked.
    [Fact]
    public async Task Failed_work_starts_again_only_when_the_owner_asks()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        var settings = await f.EnableAutonomyAsync();
        // The same work without its split record: a job that was never divided.
        f.Root.EntryRow("a").Remove("goalSplit");
        for (var i = 0; i < 6 && f.Status(Text(f.Root.EntryRow("a")["megaTaskId"])) != "FAILED"; i++) { f.Complete(f.Spawned[^1], "FAILED"); await f.Root.TickAsync("a"); }
        var before = f.Spawned.Count;
        for (var i = 0; i < 4; i++) await f.Root.AutonomyTickAsync();
        Assert.Equal(before, f.Spawned.Count);
        Assert.Equal("WORK_FAILED", Text(settings["stopReason"]));

        await f.EnableAutonomyAsync();
        await f.Root.AutonomyTickAsync();
        Assert.Equal(before + 1, f.Spawned.Count);
    }

    [Fact]
    public async Task A_failed_part_does_not_start_again_outside_its_branch()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        await f.EnableAutonomyAsync();
        for (var i = 0; i < 3; i++) { f.Complete(f.Spawned[^1], "FAILED"); await f.Root.TickAsync("a"); await f.Root.AutonomyTickAsync(); }
        var mega = f.Root.Store["execution"]!["megaTasks"]!.AsArray().OfType<JsonObject>().Single(m => Text(m["id"]) == Text(f.Split()?["replacementMegaTaskId"]));
        mega["fixRounds"] = 2;
        var before = f.Spawned.Count;
        var settings = await f.EnableAutonomyAsync();
        f.Git.Current = ""; // A commit checked out by hand: git names no branch.
        await f.Root.AutonomyTickAsync();
        Assert.Equal(before, f.Spawned.Count);
        Assert.Equal("GOAL_PART_FAILED", Text(settings["stopReason"]));
        Assert.Equal(2, (int)mega["fixRounds"]!);
    }

    // When it cannot start again, the project says that it stopped, and why.
    [Fact]
    public async Task A_failed_part_that_cannot_start_again_is_not_shown_as_working()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        await f.EnableAutonomyAsync();
        for (var i = 0; i < 3; i++) { f.Complete(f.Spawned[^1], "FAILED"); await f.Root.TickAsync("a"); await f.Root.AutonomyTickAsync(); }
        var settings = await f.EnableAutonomyAsync();
        f.Git.Current = "somewhere-else";
        f.Git.Dirty = " M engine/size.cs";
        await f.Root.AutonomyTickAsync();
        Assert.Equal("GOAL_PART_FAILED", Text(settings["stopReason"]));
        Assert.Equal(1, f.Notes("The failed work could not start again"));
    }

    async Task<Fixture> StoppedWorkAsync()
    {
        var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        f.Finished.Add(4001);
        Assert.True((await f.Root.StopAsync("a")).Ok);
        return f;
    }

    static async Task<ProjectSnapshot> SeenAsync(Fixture f) => (await f.Root.SnapshotAsync()).Projects.First(project => project.Id == "a");

    // Paused work without its saved point showed neither Resume nor Drop this work, and Let the crew do it
    // started nothing (owner, 31 December 2026).
    [Fact]
    public async Task Stopped_work_that_lost_its_saved_point_gets_it_back()
    {
        using var f = await StoppedWorkAsync();
        f.Root.EntryRow("a")["checkpoint"] = null;
        await f.Root.TickAsync("a");
        var seen = await SeenAsync(f);
        Assert.Equal("checkpointed", seen.Status);
        Assert.True(seen.CanResume);
    }

    // The app was restarted for an update, then a step was added to the stopped work: it stopped again at once.
    [Fact]
    public async Task A_step_added_to_stopped_work_after_a_restart_starts_it()
    {
        using var f = await StoppedWorkAsync();
        f.Root = f.Open();
        await f.Root.TickAsync("a");
        var before = f.Spawned.Count;
        var added = await f.Root.AddToWorkAsync("a", new JsonObject { ["addition"] = "Keep the unsaved edits" });
        Assert.True(added.Ok, added.Reason);
        Assert.Equal("watching", (await SeenAsync(f)).Status);
        Assert.True(f.Spawned.Count > before);
    }

    // Let the crew do it after a failed part clears the pause; the same failure does not pause it again.
    [Fact]
    public async Task Let_the_crew_do_it_after_a_failed_part_clears_the_pause_without_repausing()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        var settings = await f.EnableAutonomyAsync();
        var mega = Text(f.Split()?["replacementMegaTaskId"]);
        for (var i = 0; i < 3; i++)
        {
            f.Complete(f.Spawned[^1], "FAILED");
            await f.Root.TickAsync("a");
            await f.Root.AutonomyTickAsync();
        }
        Assert.True((bool)f.Split()!["chainPaused"]!);
        settings = await f.EnableAutonomyAsync();
        await f.Root.TickAsync("a");
        await f.Root.AutonomyTickAsync();
        await f.Root.GoalSplitTickAsync();
        Assert.False((bool)f.Split()!["chainPaused"]!);
        Assert.NotEqual("GOAL_PART_FAILED", Text(settings["stopReason"]));
        Assert.Equal("RUNNING", f.Status(mega));
        Assert.Equal(1, f.Notes("The split part failed or is blocked"));
        Assert.NotEqual("built", Text(f.Split()?["stage"]));
    }

    // Owner, 18 December 2026 (AI_COMPANION_3D): every Let the crew do it stopped again with CHECKS_UNMET after 1-4 seconds.
    [Fact]
    public async Task Let_the_crew_do_it_after_unmet_checks_clears_the_pause_without_repausing()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        var settings = await f.EnableAutonomyAsync();
        f.Git.Head = "bbbbbbb2222222222222222222222222222222bb";
        var mega = Text(f.Split()?["replacementMegaTaskId"]);
        for (var i = 0; i < 10 && f.Spawned.Count > 0; i++)
        {
            var pending = f.Spawned.Where(w => !f.Finished.Contains(f.Spawned.IndexOf(w) + 4001)).ToList();
            if (pending.Count == 0) break;
            foreach (var worker in pending)
                f.Complete(worker, "COMPLETE", CheckTestsArray("dotnet test", "FAILED", "1 failed"), ObservedCommandLog("dotnet test", 1));
            await f.Root.TickAsync("a");
        }
        await f.Root.GoalSplitTickAsync();
        Assert.Equal("CHECKS_UNMET", Text(settings["stopReason"]));

        // The owner agrees a new goal with the lead and presses Let the crew do it.
        f.Projects["a"] = ("Fix the failed checks and run them again", f.Projects["a"].Item2);
        Assert.True((await f.Root.SetAutonomyAsync("a", true))["ok"]!.GetValue<bool>());
        settings = (JsonObject)f.Root.Store["autonomy"]!["a"]!;
        await f.Root.TickAsync("a");
        await f.Root.AutonomyTickAsync();
        await f.Root.GoalSplitTickAsync();

        // The fixture has no start seam: reaching it proves the new goal was started, not the old part re-checked.
        Assert.Equal("START_UNAVAILABLE", Text(settings["stopReason"]));
        Assert.Equal(mega, Text(f.Split()?["uncheckedMegaTaskId"]));
        Assert.Equal(1, f.Notes("Part 1 finished, but required checks are unmet"));
    }

    // Owner, 23 December 2026 (AI_COMPANION_3D): the update could read the checks, but nothing read finished work again.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Finished_work_stopped_for_unread_checks_goes_on_after_a_start_that_reads_them(int exitCode)
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        await f.EnableAutonomyAsync();
        f.Git.Head = "bbbbbbb2222222222222222222222222222222bb";
        for (var i = 0; i < 10; i++)
        {
            var pending = f.Spawned.Where(w => !f.Finished.Contains(f.Spawned.IndexOf(w) + 4001)).ToList();
            if (pending.Count == 0) break;
            foreach (var worker in pending) f.Complete(worker, "COMPLETE", CheckTestsArray("dotnet test", "PASSED", "ok"));
            await f.Root.TickAsync("a");
        }
        await f.Root.GoalSplitTickAsync();
        Assert.Equal("CHECKS_UNMET", Text(f.Split()?["pauseReason"]));

        foreach (var result in f.Root.Store["execution"]!["results"]!.AsArray().OfType<JsonObject>())
        {
            result.Remove("checkOutcomes");
            var log = Text(result["logPath"]);
            Directory.CreateDirectory(Path.GetDirectoryName(log)!);
            File.WriteAllText(log, (Text(result["provider"]) != "claude" ? ObservedCommandLog("dotnet test", exitCode)
                : """{"type":"assistant","message":{"content":[{"type":"tool_use","id":"t","name":"Bash","input":{"command":"dotnet test"}}]}}""" + "\n"
                    + (exitCode == 0 ? """{"type":"user","message":{"content":[{"type":"tool_result","tool_use_id":"t","content":"ok","is_error":false}]}}"""
                        : """{"type":"user","message":{"content":[{"type":"tool_result","tool_use_id":"t","content":"Exit code 1","is_error":true}]}}""")) + "\n");
        }
        f.Root.Persist();
        f.Root = f.Open();
        await f.Root.GoalSplitTickAsync();

        Assert.Equal(exitCode == 0 ? "built" : "proposed", Text(f.Split()?["stage"]));
        Assert.Equal(exitCode != 0, (bool)f.Split()!["chainPaused"]!);
        Assert.Equal(exitCode == 0 ? 1 : 0, f.Notes("The checks of the finished work were read again"));
    }

    // Owner, 26 December 2026 (AI_COMPANION_3D): the part was merged and the folder was back on main before the update
    // could read its checks. The part never counted as built, so the next one never started.
    [Theory]
    [InlineData("refs/heads/", true)]
    [InlineData("refs/remotes/origin/", true)]
    [InlineData("", false)]
    public async Task A_merged_part_is_known_from_its_own_branch_when_the_folder_is_back_on_main(string kept, bool goesOn)
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        f.Git.Head = "bbbbbbb2222222222222222222222222222222bb";
        var branch = Text(f.Split()?["branch"]);
        for (var i = 0; i < 10; i++)
        {
            var pending = f.Spawned.Where(w => !f.Finished.Contains(f.Spawned.IndexOf(w) + 4001)).ToList();
            if (pending.Count == 0) break;
            foreach (var worker in pending) f.Complete(worker, "COMPLETE", CheckTestsArray("dotnet test", "PASSED", "ok"), ObservedCommandLog("dotnet test", 0));
            if (f.Spawned.Count > 1) { f.Git.Current = "main"; f.Git.PrBranch = branch; f.Git.PrState = "MERGED"; }
            await f.Root.TickAsync("a");
        }
        f.Git.Head = "ccccccc3333333333333333333333333333333cc";
        // A branch that holds nothing beyond its base is no proof of work.
        f.Git.Refs[(kept.Length > 0 ? kept : "refs/heads/") + branch] = goesOn ? "bbbbbbb2222222222222222222222222222222bb" : FakeGit.Base;
        await f.Root.GoalSplitTickAsync();
        await f.Root.GoalSplitTickAsync();

        Assert.Equal(goesOn ? 2 : 1, (int)f.Split()!["partNumber"]!);
        Assert.Equal(goesOn ? 1 : 0, f.Notes("Part 1 of 2 was merged"));
        if (goesOn) Assert.Equal("merged", f.SavedParts().Parts[0].Status);
    }

    // Owner, 23 December 2026: every test had passed and the part stopped, because of how the worker wrote it.
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(0, true)]
    [InlineData(0, false, 0)]
    [InlineData(0, false, 1)]
    public async Task Planwharfs_own_test_run_decides_for_a_part_whose_checks_are_only_reported(int exitCode, bool stoppedBefore, int? second = null)
    {
        using var f = new Fixture(canSplit: true);
        f.SecondSuite = second;
        var passed = exitCode == 0 && (second ?? 0) == 0;
        await SplitByApprovalAsync(f);
        await f.EnableAutonomyAsync();
        f.Git.Head = "bbbbbbb2222222222222222222222222222222bb";
        if (!stoppedBefore) f.OwnRun = exitCode;
        for (var i = 0; i < 10; i++)
        {
            var pending = f.Spawned.Where(w => !f.Finished.Contains(f.Spawned.IndexOf(w) + 4001)).ToList();
            if (pending.Count == 0) break;
            foreach (var worker in pending) f.Complete(worker, "COMPLETE", CheckTestsArray("dotnet test", "PASSED", "the timed out case passes now"));
            await f.Root.TickAsync("a");
        }
        await f.Root.GoalSplitTickAsync();
        if (stoppedBefore)
        {
            // Stopped by a version that did not run the tests.
            Assert.Equal("CHECKS_UNMET", Text(f.Split()?["pauseReason"]));
            foreach (var mega in f.Root.Store["execution"]!["megaTasks"]!.AsArray().OfType<JsonObject>()) mega.Remove("ownRunTried");
            f.OwnRun = exitCode;
            f.Root.Persist();
            f.Root = f.Open();
        }
        await f.Root.GoalSplitTickAsync();
        await f.Root.GoalSplitTickAsync();

        Assert.Equal(1, f.OwnRuns);
        Assert.Equal(passed ? "built" : "proposed", Text(f.Split()?["stage"]));
        Assert.Equal(passed ? "" : "CHECKS_UNMET", Text(f.Split()?["pauseReason"]));
        if (second is not null) Assert.Equal(1, f.Notes("Planwharf ran python -m pytest: " + (second == 0 ? "passed" : "failed, exit 1")));
        Assert.Equal(1, f.Notes("Planwharf ran npm test: " + (exitCode == 0 ? "passed" : "failed, exit 1")));
    }

    // Owner's project Planwharf, 31 December 2026: "Planwharf runs the project's tests now", and seven seconds later the
    // part was stopped for unmet checks while those tests were still running.
    [Fact]
    public async Task A_part_is_not_stopped_while_Planwharf_runs_its_tests()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        await f.EnableAutonomyAsync();
        f.Git.Head = "bbbbbbb2222222222222222222222222222222bb";
        f.OwnRun = 0;
        f.OwnRunEnds = new(TaskCreationOptions.RunContinuationsAsynchronously);
        for (var i = 0; i < 10; i++)
        {
            var pending = f.Spawned.Where(w => !f.Finished.Contains(f.Spawned.IndexOf(w) + 4001)).ToList();
            if (pending.Count == 0) break;
            foreach (var worker in pending) f.Complete(worker, "COMPLETE", CheckTestsArray("dotnet test", "PASSED", "the timed out case passes now"));
            await f.Root.TickAsync("a");
        }
        var running = f.Root.GoalSplitTickAsync();
        for (var i = 0; i < 200 && f.OwnRuns == 0; i++) await Task.Delay(10);
        Assert.Equal(1, f.OwnRuns);
        await f.Root.TickAsync("a");
        Assert.Equal("", Text(f.Split()?["pauseReason"]));

        f.OwnRunEnds.SetResult();
        await running;
        await f.Root.GoalSplitTickAsync();
        Assert.Equal(1, f.OwnRuns);
        Assert.Equal("built", Text(f.Split()?["stage"]));
        Assert.Equal("", Text(f.Split()?["pauseReason"]));
    }

    // A preparation error pauses the chain before any task or approval; Resume continues it once.
    [Fact]
    public async Task Preparation_error_pauses_the_chain_until_resume()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        await BuildPartAsync(f);
        f.Git.PrState = "MERGED";
        f.Git.FailSwitch = true;
        await f.Root.GoalSplitTickAsync();
        await f.Root.GoalSplitTickAsync();
        Assert.True((bool)f.Split()!["chainPaused"]!);
        Assert.Equal("PREPARE_FAILED", Text(f.Split()?["pauseReason"]));
        Assert.Equal("preparing", Text(f.Split()?["stage"]));
        Assert.Single(f.Prepared);
        Assert.Equal(1, f.Notes("The next part could not start"));
        Assert.Equal(0, f.Notes("Part 1 of 2 was merged"));
        f.Git.FailSwitch = false;
        await f.Root.GoalSplitTickAsync();
        Assert.Equal("preparing", Text(f.Split()?["stage"]));
        Assert.True((await f.Root.ResumeAsync("a")).Ok);
        await f.Root.GoalSplitTickAsync();
        Assert.Equal(2, f.Prepared.Count);
        Assert.Equal("RUNNING", f.Status(Text(f.Split()?["replacementMegaTaskId"])));
        Assert.Equal(1, f.Notes("Part 1 of 2 was merged"));
    }

    // A failing gh command through the engine runner is unreadable: the part waits, unpaused.
    [Fact]
    public async Task Failing_gh_through_the_engine_runner_waits_without_pausing()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        await BuildPartAsync(f);
        f.RunCommand = (_, _, _) => Task.FromResult(new JsonObject { ["status"] = 1, ["stdout"] = "", ["stderr"] = "gh: not logged in" });
        f.Root.Persist(); f.Root = f.Open();
        await f.Root.GoalSplitTickAsync();
        Assert.Equal("built", Text(f.Split()?["stage"]));
        Assert.NotEqual(true, f.Split()?["chainPaused"]?.GetValue<bool>());
        Assert.Single(f.Prepared);
        Assert.Equal("built", f.SavedParts().Parts[0].Status);
    }

    [Fact]
    public async Task Resuming_a_failed_part_completes_and_advances_to_the_next_part()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        f.Complete(f.Spawned[0], "FAILED");
        await f.Root.TickAsync("a");
        await f.Root.GoalSplitTickAsync();
        Assert.True((bool)f.Split()!["chainPaused"]!);
        Assert.Equal("PART_FAILED", Text(f.Split()?["pauseReason"]));
        var resumed = await f.Root.ResumeAsync("a", new JsonObject
        {
            ["checkpointId"] = Text(f.Root.EntryRow("a")["checkpoint"]?["id"]),
            ["confirmChanges"] = true
        });
        Assert.True(resumed.Ok, resumed.Reason);
        Assert.False((bool)f.Split()!["chainPaused"]!);
        await BuildPartAsync(f);
        Assert.Equal("built", Text(f.Split()?["stage"]));
        f.Git.PrState = "MERGED";
        await f.Root.GoalSplitTickAsync();
        Assert.Equal(2, f.Prepared.Count);
        Assert.Equal("merged", f.SavedParts().Parts[0].Status);
        Assert.Equal("building", f.SavedParts().Parts[1].Status);
    }

    [Fact]
    public async Task Enabling_autonomy_directly_at_built_stage_continues_chain_without_restarting()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        await BuildPartAsync(f);
        f.Root.Store["mode"] = "auto";
        Assert.True((await f.Root.SetAutonomyAsync("a", true))["ok"]!.GetValue<bool>());
        Assert.True((await f.Root.SetAutonomyAsync("a", false))["ok"]!.GetValue<bool>());
        f.Git.PrState = "MERGED";
        Assert.True((await f.Root.SetAutonomyAsync("a", true))["ok"]!.GetValue<bool>());
        await f.Root.AutonomyTickAsync();
        await f.Root.AutonomyTickAsync();
        Assert.Equal(2, f.Prepared.Count);
        Assert.Equal("RUNNING", f.Status(Text(f.Split()?["replacementMegaTaskId"])));
        Assert.Equal(1, f.Notes("Part 1 of 2 was merged"));
    }

    [Fact]
    public async Task Autonomy_tick_recovers_unstarted_part_two_proposal_with_limit_and_alerts()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        await BuildPartAsync(f);
        var settings = await f.EnableAutonomyAsync();
        f.Git.PrState = "MERGED";
        f.BeforePrepare = () =>
        {
            settings["approved"] = new JsonArray(Enumerable.Range(0, Autonomy.LIMITS.MaxMegaTasks).Select(i => (JsonNode?)JsonValue.Create("old-" + i)).ToArray());
            return Task.CompletedTask;
        };
        await f.Root.GoalSplitTickAsync();
        var second = Text(f.Split()?["replacementMegaTaskId"]);
        Assert.Equal("MEGATASK_LIMIT", Text(settings["stopReason"]));
        Assert.Equal("READY_FOR_APPROVAL", f.Status(second));
        f.BeforePrepare = null;
        Assert.True((await f.Root.SetAutonomyAsync("a", true))["ok"]!.GetValue<bool>());
        await f.Root.AutonomyTickAsync();
        Assert.Equal("RUNNING", f.Status(second));
        Assert.Equal(2, f.Prepared.Count);
        Assert.Contains((JsonArray)f.Split()!["startedKeys"]!, key => Text(key) == "part-started:" + f.SavedParts().Parts[1].Id);
        Assert.Equal("Part 1 of 2 was merged: Planwharf started part 2, Show the card.", Text(f.Split()?["chainAlert"]?["text"]));
        Assert.Equal(1, f.Notes("Part 1 of 2 was merged"));
    }

    [Fact]
    public async Task Closed_pr_under_autonomy_resumes_via_resume_once_replacement_merges()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        var settings = await f.EnableAutonomyAsync();
        await BuildPartAsync(f);
        await f.Root.AutonomyTickAsync();
        Assert.Equal("GOAL_PART_BUILT", Text(settings["stopReason"]));

        f.Git.PrState = "CLOSED";
        await f.Root.GoalSplitTickAsync();
        Assert.True((bool)f.Split()!["chainPaused"]!);
        Assert.Equal("GOAL_PART_PR_CLOSED", Text(settings["stopReason"]));

        f.Git.PrState = "MERGED";
        var resumed = await f.Root.ResumeAsync("a");
        Assert.True(resumed.Ok, resumed.Reason);
        Assert.False((bool)f.Split()!["chainPaused"]!);
        Assert.Equal(2, f.Prepared.Count);
        var second = Text(f.Split()?["replacementMegaTaskId"]);
        Assert.Equal("RUNNING", f.Status(second));
        Assert.Equal(1, f.Events("MEGATASK_APPROVED", second));
        Assert.Null(settings["stopReason"]);
        Assert.Contains((JsonArray)f.Split()!["startedKeys"]!, key => Text(key) == "part-started:" + f.SavedParts().Parts[1].Id);
        Assert.Equal(1, f.Notes("Part 1 of 2 was merged"));
    }

    static string ObservedCommandLog(string command, int exitCode, string status = "completed") =>
        new JsonObject
        {
            ["type"] = "item.completed",
            ["item"] = new JsonObject
            {
                ["type"] = "command_execution",
                ["command"] = command,
                ["exit_code"] = exitCode,
                ["status"] = status
            }
        }.ToJsonString() + "\n";

    static JsonArray CheckTestsArray(string command, string status, string evidence) =>
        new(new JsonObject { ["command"] = command, ["status"] = status, ["evidence"] = evidence });

    [Theory]
    [InlineData("failed")]
    [InlineData("timed-out")]
    [InlineData("unknown-reported")]
    [InlineData("did-not-run")]
    public async Task Unmet_required_checks_prevent_part_from_being_marked_built_or_reaching_goal(string kind)
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        var settings = await f.EnableAutonomyAsync();
        f.Git.Head = "bbbbbbb2222222222222222222222222222222bb";

        var (tests, logContent) = kind switch
        {
            "failed" => (CheckTestsArray("dotnet test", "FAILED", "1 failed"), ObservedCommandLog("dotnet test", 1)),
            "timed-out" => (CheckTestsArray("dotnet test", "FAILED", "Command timed out after 30s"), null),
            "unknown-reported" => (CheckTestsArray("dotnet test", "PASSED", "Claimed pass without stream execution"), null),
            "did-not-run" => (CheckTestsArray("dotnet test", "NOT_RUN", "exit code 127"), ObservedCommandLog("dotnet test", 127)),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

        for (var i = 0; i < 10 && f.Spawned.Count > 0; i++)
        {
            var pending = f.Spawned.Where(w => !f.Finished.Contains(f.Spawned.IndexOf(w) + 4001)).ToList();
            if (pending.Count == 0) break;
            foreach (var worker in pending)
                f.Complete(worker, "COMPLETE", tests, logContent);
            await f.Root.TickAsync("a");
        }
        await f.Root.GoalSplitTickAsync();

        Assert.Equal("proposed", Text(f.Split()?["stage"]));
        Assert.Equal("building", f.SavedParts().Parts[0].Status);
        Assert.True((bool)f.Split()!["chainPaused"]!);
        Assert.Equal("CHECKS_UNMET", Text(f.Split()?["pauseReason"]));
        Assert.Equal("CHECKS_UNMET", Text(settings["stopReason"]));
        Assert.NotEqual("GOAL_REACHED", Text(settings["stopReason"]));
        Assert.Contains("dotnet test", Text(f.Split()?["chainAlert"]?["text"]));
    }

    [Fact]
    public async Task GoalSplitContinue_blocks_goal_reached_when_all_parts_merged_but_latest_megatask_has_unmet_checks()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        await BuildPartAsync(f);
        var settings = await f.EnableAutonomyAsync();
        f.Git.PrState = "MERGED";
        await f.Root.GoalSplitTickAsync();
        await f.Root.TickAsync("a");
        Assert.Equal(2, f.Prepared.Count);
        await BuildPartAsync(f);

        var latestMegaId = Text(f.Split()?["replacementMegaTaskId"]);
        var latestResult = (f.Root.Store["execution"]?["results"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .Last(r => Text(r["megaTaskId"]) == latestMegaId);
        latestResult["tests"] = CheckTestsArray("dotnet test", "PASSED", "Reported only");
        latestResult.Remove("checkOutcomes");

        await f.Root.GoalSplitTickAsync();

        Assert.NotEqual("complete", Text(f.Split()?["stage"]));
        Assert.True((bool)f.Split()!["chainPaused"]!);
        Assert.Equal("CHECKS_UNMET", Text(f.Split()?["pauseReason"]));
        Assert.Equal("CHECKS_UNMET", Text(settings["stopReason"]));
        Assert.NotEqual("GOAL_REACHED", Text(settings["stopReason"]));
    }

    [Fact]
    public async Task Observed_passing_checks_mark_part_built_and_reach_goal()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        var settings = await f.EnableAutonomyAsync();

        async Task BuildWithObservedPassAsync(string head)
        {
            f.Git.Head = head;
            for (var i = 0; i < 10; i++)
            {
                foreach (var worker in f.Spawned.Where(w => !f.Finished.Contains(f.Spawned.IndexOf(w) + 4001)).ToList())
                    f.Complete(worker, "COMPLETE",
                        CheckTestsArray("dotnet test", "PASSED", "10 passed"),
                        ObservedCommandLog("dotnet test", 0));
                await f.Root.TickAsync("a");
                if (Text(f.Split()?["stage"]) == "built") return;
            }
            Assert.Equal("built", Text(f.Split()?["stage"]));
        }

        await BuildWithObservedPassAsync("bbbbbbb2222222222222222222222222222222bb");
        f.Git.PrState = "MERGED";
        await f.Root.GoalSplitTickAsync();
        await f.Root.TickAsync("a");
        Assert.Equal(2, f.Prepared.Count);

        await BuildWithObservedPassAsync("ccccccc3333333333333333333333333333333cc");
        await f.Root.GoalSplitTickAsync();

        Assert.Equal("complete", Text(f.Split()?["stage"]));
        Assert.Equal("GOAL_REACHED", Text(settings["stopReason"]));
    }

    [Fact]
    public async Task Zero_runtime_check_doc_only_work_marks_part_built_and_reaches_goal()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        var settings = await f.EnableAutonomyAsync();

        await BuildPartAsync(f);
        Assert.Equal("built", Text(f.Split()?["stage"]));

        f.Git.PrState = "MERGED";
        await f.Root.GoalSplitTickAsync();
        await f.Root.TickAsync("a");
        Assert.Equal(2, f.Prepared.Count);

        await BuildPartAsync(f);
        await f.Root.GoalSplitTickAsync();

        Assert.Equal("complete", Text(f.Split()?["stage"]));
        Assert.Equal("GOAL_REACHED", Text(settings["stopReason"]));
    }

    [Fact]
    public async Task Synthetic_zero_entry_unknown_checks_on_megatask_still_block_goal_splitting()
    {
        using var f = new Fixture(canSplit: true);
        await SplitByApprovalAsync(f);
        var settings = await f.EnableAutonomyAsync();
        f.Git.Head = "bbbbbbb2222222222222222222222222222222bb";

        for (var i = 0; i < 10 && f.Spawned.Count > 0; i++)
        {
            var pending = f.Spawned.Where(w => !f.Finished.Contains(f.Spawned.IndexOf(w) + 4001)).ToList();
            if (pending.Count == 0) break;
            foreach (var worker in pending)
                f.Complete(worker, "COMPLETE");
            await f.Root.TickAsync("a");
        }

        // Remove raw results and attach a synthetic unknown checkOutcomes with requiredChecks > 0 and empty entries.
        var megaId = Text(f.Split()?["replacementMegaTaskId"]);
        var results = (JsonArray)f.Root.Store["execution"]!["results"]!;
        for (var i = results.Count - 1; i >= 0; i--)
            if (results[i] is JsonObject r && Text(r["megaTaskId"]) == megaId) results.RemoveAt(i);
        var mega = f.Root.Bridge.Target("a", megaId);
        mega["checkOutcomes"] = new JsonObject
        {
            ["outcome"] = CheckOutcomes.Unknown,
            ["requiredChecks"] = 2,
            ["runtimeChecks"] = 2,
            ["entries"] = new JsonArray()
        };

        await f.Root.GoalSplitTickAsync();

        Assert.Equal("proposed", Text(f.Split()?["stage"]));
        Assert.True((bool)f.Split()!["chainPaused"]!);
        Assert.Equal("CHECKS_UNMET", Text(f.Split()?["pauseReason"]));
        Assert.Equal("CHECKS_UNMET", Text(settings["stopReason"]));
    }
}
