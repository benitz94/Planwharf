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
        public Func<CancellationToken, Task<OrchestratorLeadQuestions.LeadSpokenResponse>> Reply { get; set; }
            = _ => Task.FromResult(Say(FitsReply));
        public static OrchestratorLeadQuestions.LeadSpokenResponse Say(string text) => new(text);
        public void Answer(string text) => Reply = _ => Task.FromResult(Say(text));

        public async ValueTask<OrchestratorLeadQuestions.LeadSpokenResponse> AskModelAsync(
            OrchestratorLeadQuestions.LeadAskInvocation invocation, CancellationToken cancellationToken = default)
        {
            // Other lead questions (the worker split, the crew choice) get an unusable answer.
            if (!(invocation.AskKey ?? "").StartsWith("size:", StringComparison.Ordinal)) return Say("no");
            SizeCalls.Add(invocation);
            return await Reply(cancellationToken);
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

        public Fixture(bool oneModel = false, bool withLead = true, params string[] projects)
        {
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
            Now = () => "2026-01-01T00:00:00.000Z", IsProcessAlive = _ => true, KillWorker = _ => true,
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
}
