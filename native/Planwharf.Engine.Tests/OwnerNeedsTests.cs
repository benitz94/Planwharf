using System.Text.Json.Nodes;
using Xunit;

namespace Planwharf.Engine.Tests;

// AI_COMPANION_3D, 28 and 29 December 2026: attempts 463 and 465 stopped because the compilers were missing and the owner
// had to allow things. Planwharf called it no progress, showed the first request only and proposed other models.
public class OwnerNeedsTests
{
    static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";
    static JsonObject Obj(string json) => JsonNode.Parse(json)!.AsObject();

    static readonly string[] Blockers =
    [
        "Needs the owner: confirm that native/voice may be changed.",
        "- **needs the owner:** install the compilers: sudo apt install cmake g++-13",
        "The CUDA part is not built."
    ];

    sealed class Lead(string reply) : OrchestratorLeadQuestions.ILeadModelAdapter
    {
        public List<string> Asked { get; } = [];
        public ValueTask<OrchestratorLeadQuestions.LeadSpokenResponse> AskModelAsync(OrchestratorLeadQuestions.LeadAskInvocation invocation, CancellationToken cancellationToken = default)
        {
            Asked.Add(invocation.Question);
            return ValueTask.FromResult(new OrchestratorLeadQuestions.LeadSpokenResponse(reply));
        }
    }

    // One work of project "a" that ended with a blocked step, as the engine records it.
    static async Task Stopped(string reply, string[] blockers, int stalls, Func<Orchestrator, Lead, JsonObject, Task<string>, Task> check,
        Action<string>? project = null, string goal = "Build")
    {
        var dir = Path.Combine(ScenarioParityTests.RealRootForTests(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar)), "planwharf-owner-needs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var folder = project is null ? dir : Path.Combine(dir, "project");
            Directory.CreateDirectory(folder);
            project?.Invoke(folder);
            var lead = new Lead(reply);
            var prepared = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var root = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir, SessionId = "auto-session", Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")), AskModel = lead,
                Models = new JsonArray(Obj("""{"id":"claude:lead","provider":"claude","cli":"claude-opus","label":"Lead","plan":"claude","enabled":true,"available":true,"capabilities":{"supervisorEligible":true},"roles":{"orchestrator":true}}""")),
                ReadPlan = _ => Task.FromResult(new NotebookPlan([new NotebookProject("a", "A", folder, Revisions: [new NotebookRevision(goal)])])),
                Now = () => "2026-12-29T10:00:00.000Z", WorkPlan = project is null ? null : new PlanFile(null), IsProcessAlive = _ => false, KillWorker = _ => false, SpawnWorker = _ => new JsonObject(),
                PrepareTask = (request, _) => { prepared.TrySetResult(request.Question); return ValueTask.FromResult(new JsonObject { ["ok"] = true }); }
            });
            root.Store["orchestratorId"] = "claude:lead";
            root.Store["mode"] = "auto";
            Assert.True((await root.SetAutonomyAsync("a", true))["ok"]!.GetValue<bool>());
            var settings = (JsonObject)root.Store["autonomy"]!["a"]!;
            settings["started"] = true;
            settings["stalls"] = stalls;
            var execution = (JsonObject)root.Store["execution"]!;
            var mega = new JsonObject { ["id"] = "MT-1", ["projectId"] = "a", ["taskId"] = "t", ["title"] = "Build the voice", ["goal"] = "Build the voice", ["status"] = "PAUSED" };
            ((JsonArray)execution["megaTasks"]!).Add((JsonNode)mega);
            ((JsonArray)execution["subTasks"]!).Add((JsonNode)new JsonObject { ["id"] = "ST-1", ["megaTaskId"] = "MT-1", ["title"] = "Build", ["status"] = "BLOCKED" });
            ((JsonArray)execution["results"]!).Add((JsonNode)new JsonObject
            {
                ["resultId"] = "R-1", ["megaTaskId"] = "MT-1", ["subTaskId"] = "ST-1", ["status"] = "BLOCKED", ["summary"] = "Could not build.",
                ["filesChanged"] = new JsonArray(), ["tests"] = new JsonArray(), ["blockers"] = new JsonArray(blockers.Select(b => (JsonNode?)JsonValue.Create(b)).ToArray())
            });
            var row = root.EntryRow("a");
            row["status"] = "checkpointed"; row["megaTaskId"] = "MT-1"; row["megaTask"] = mega.DeepClone();
            row["checkpoint"] = new JsonObject { ["id"] = "CP-1", ["reason"] = "blocked worker" };
            await root.AutonomyTickAsync();
            await check(root, lead, (JsonObject)root.Store["autonomy"]!["a"]!, prepared.Task);
        }
        finally
        {
            // Git keeps its objects read-only, and Windows does not delete a read-only file. Only the project has them:
            // the engine may still be saving its own state in the folder above.
            if (project != null) foreach (var file in Directory.EnumerateFiles(Path.Combine(dir, "project"), "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            try { Directory.Delete(dir, true); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    static JsonObject Card(Orchestrator root) => Assert.Single(((JsonArray)root.Store["execution"]!["decisions"]!).OfType<JsonObject>());

    [Fact]
    public Task Requests_for_the_owner_are_asked_together_at_once_and_no_model_is_tried() => Stopped("{}", Blockers, 0, async (root, lead, settings, prepared) =>
    {
        Assert.Empty(lead.Asked);
        Assert.Equal("NEEDS_OWNER", Text(settings["stopReason"]));
        var card = Card(root);
        Assert.Contains("1. confirm that native/voice may be changed.", Text(card["text"]));
        Assert.Contains("2. install the compilers: sudo apt install cmake g++-13", Text(card["text"]));
        Assert.DoesNotContain("no progress", Text(card["text"]));
        Assert.DoesNotContain("other models", Text(card["suggestion"]));

        // The lead cannot answer for the owner.
        Assert.False(root.DelegateDecision("a", Text(card["id"]))["ok"]!.GetValue<bool>());
        Assert.Equal("", Text(card["answer"]));

        Assert.True(root.AnswerDecision("a", Text(card["id"]), "Yes. The tools are in ~/Attrezzi/fumo")["ok"]!.GetValue<bool>());
        var question = await prepared.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains("sudo apt install cmake g++-13", question);
        Assert.Contains("~/Attrezzi/fumo", question);
        Assert.Null(root.Store["autonomy"]!["a"]!["stopReason"]);
    });

    [Fact]
    public Task The_lead_can_name_the_requests_the_worker_did_not_mark() =>
        Stopped("""{"done":false,"next":null,"ownerNeeds":["Install cmake: sudo apt install cmake","Allow the change of native/voice"],"assumptions":[]}""",
            ["cmake is missing."], 0, (root, lead, settings, prepared) =>
        {
            Assert.Contains("ownerNeeds", Assert.Single(lead.Asked));
            Assert.Equal("NEEDS_OWNER", Text(settings["stopReason"]));
            Assert.Contains("1. Install cmake: sudo apt install cmake\n2. Allow the change of native/voice", Text(Card(root)["text"]));
            Assert.False(prepared.IsCompleted);
            return Task.CompletedTask;
        });

    [Fact]
    public Task No_progress_shows_every_blocker_not_only_the_first() => Stopped("{}", ["The files are not confirmed.", "cmake is missing."], 1, (root, _, settings, _) =>
    {
        Assert.Equal("NO_PROGRESS", Text(settings["stopReason"]));
        Assert.Contains("- The files are not confirmed.\n- cmake is missing.", Text(Card(root)["text"]));
        return Task.CompletedTask;
    });

    static void Git(string folder, params string[] args) =>
        Assert.True(new ProcessPlanGit().Run(folder, ["-c", "user.name=t", "-c", "user.email=t@example.com", .. args]) is { Ok: true } done, string.Join(" ", args));

    // The work's branch started from main with the roadmap below, and changed its end. Then the owner corrects main.
    static Action<string> Roadmap(string? corrected, string file = "docs/roadmap.md") => folder =>
    {
        var remote = folder + "-remote"; var owner = folder + "-owner";
        Directory.CreateDirectory(remote); Directory.CreateDirectory(owner);
        void Write(string root, string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, path))!); File.WriteAllText(Path.Combine(root, path), text); }
        const string old = "# Plan\n\nCheck: 322 tensors\n\nOther\n\nState: open\n";
        Git(remote, "init", "-q", "--bare", "-b", "main");
        Git(folder, "init", "-q", "-b", "main"); Git(folder, "remote", "add", "origin", remote);
        Write(folder, "docs/roadmap.md", old); Write(folder, "docs/other-notes.md", "a\n");
        Git(folder, "add", "-A"); Git(folder, "commit", "-q", "-m", "start"); Git(folder, "push", "-q", "origin", "main");
        Git(folder, "switch", "-q", "-c", "planwharf/work");
        Write(folder, "docs/roadmap.md", old.Replace("State: open", "State: half")); Git(folder, "commit", "-q", "-am", "work");
        if (corrected is null) return;
        Git(owner, "clone", "-q", remote, ".");
        Write(owner, file, corrected); Git(owner, "add", "-A"); Git(owner, "commit", "-q", "-m", "correct"); Git(owner, "push", "-q", "origin", "main");
    };

    // AI_COMPANION_3D, 30 December 2026, attempt 550: main said 286 tensors, the crew went on with the 322 of its old copy.
    [Fact]
    public Task A_roadmap_corrected_on_main_is_read_again_before_the_next_try() => Stopped("{}", ["The file has 286 tensors, not 322."], 1, (root, lead, settings, _) =>
    {
        var question = lead.Asked[0];
        Assert.Contains("-Check: 322 tensors\n+Check: 286 tensors", question);
        Assert.Contains("The version on main wins", question);
        Assert.NotEqual("NO_PROGRESS", Text(settings["stopReason"]));
        Assert.Equal(0, settings["stalls"]!.GetValue<int>());
        Assert.Contains("docs/roadmap.md", root.Store["execution"]!["timeline"]!.ToJsonString());
        // Every worker of the work gets it too, and the folder is left as it was.
        var item = new JsonObject { ["project"] = new JsonObject { ["id"] = "a" }, ["revisions"] = new JsonArray() };
        Assert.Contains("+Check: 286 tensors", root.Bridge.Options.OwnerRequest!(item));
        return Task.CompletedTask;
    }, Roadmap("# Plan\n\nCheck: 286 tensors\n\nOther\n\nState: open\n"), "Complete step 3 of docs/roadmap.md");

    [Fact]
    public Task A_change_on_main_to_a_file_the_plan_does_not_name_gives_no_new_chance() => Stopped("{}", ["Same error."], 1, (root, lead, settings, _) =>
    {
        Assert.Empty(lead.Asked);
        Assert.Equal("NO_PROGRESS", Text(settings["stopReason"]));
        Assert.Null(root.EntryRow("a")["planSources"]);
        return Task.CompletedTask;
    }, Roadmap("b\n", "docs/other-notes.md"), "Complete step 3 of docs/roadmap.md");

    [Fact]
    public Task Main_that_did_not_move_changes_nothing() => Stopped("{}", ["Same error."], 1, (root, _, settings, _) =>
    {
        Assert.Equal("NO_PROGRESS", Text(settings["stopReason"]));
        Assert.Null(root.EntryRow("a")["planSources"]);
        return Task.CompletedTask;
    }, Roadmap(null), "Complete step 3 of docs/roadmap.md");

    [Fact]
    public Task Main_corrected_while_the_work_waits_for_the_owner_is_read_when_the_owner_answers() => Stopped("{}", ["Same error."], 1, async (root, _, settings, prepared) =>
    {
        Assert.Equal("NO_PROGRESS", Text(settings["stopReason"]));
        var folder = (await root.Options.ReadPlan!(default)).Projects![0].Folder!;
        var owner = folder + "-owner";
        Git(owner, "clone", "-q", folder + "-remote", ".");
        File.WriteAllText(Path.Combine(owner, "docs", "roadmap.md"), "# Plan\n\nCheck: 286 tensors\n");
        Git(owner, "commit", "-q", "-am", "correct"); Git(owner, "push", "-q", "origin", "main");
        Assert.True(root.AnswerDecision("a", Text(Card(root)["id"]), "Continue")["ok"]!.GetValue<bool>());
        await prepared.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Contains("+Check: 286 tensors", root.EntryRow("a")["planSources"]!.ToJsonString().Replace("\\u002B", "+"));
    }, Roadmap(null), "Complete step 3 of docs/roadmap.md");

    [Fact]
    public void The_same_correction_is_news_only_once()
    {
        var found = new PlanSources.Found("c1", [new("docs/roadmap.md", "b1", "+new")]);
        var saved = PlanSources.Save(found);
        Assert.Equal(["docs/roadmap.md"], PlanSources.News(null, found));
        Assert.Empty(PlanSources.News(saved, found with { Commit = "c2" }));
        Assert.Single(PlanSources.News(saved, new("c3", [new("docs/roadmap.md", "b2", "+newer")])));
        Assert.Equal("", PlanSources.Tell(null));
    }

    [Fact]
    public void Later_workers_get_the_owners_answers_and_the_places_named_in_the_chat()
    {
        var decisions = new JsonArray(
            Obj("""{"id":"owner-needs-1","projectId":"a","text":"Allow native/voice?","suggestion":"Yes to everything","answer":"yes","answeredBy":"owner"}"""),
            Obj("""{"id":"no-progress-1","projectId":"a","text":"How should it continue?","answer":"cmake is in ~/Attrezzi/fumo/bin","answeredBy":"owner"}"""),
            Obj("""{"id":"d-lead","projectId":"a","text":"Which colour?","answer":"Blue","answeredBy":"Decided by Lead"}"""),
            Obj("""{"id":"review-loop-1","projectId":"a","text":"Loop","answer":"Accept the work as it is","answeredBy":"owner"}"""),
            Obj("""{"id":"d-open","projectId":"a","text":"Still open","answer":""}"""),
            Obj("""{"id":"d-b","projectId":"b","text":"Other project","answer":"/opt/secret","answeredBy":"owner"}"""));
        var asks = new JsonArray(
            Obj("""{"projectId":"a","question":"How is it going?"}"""),
            Obj("""{"projectId":"a","question":"Gli attrezzi sono in ~/Attrezzi/fumo, usali"}"""),
            Obj("""{"projectId":"b","question":"Use /opt/other"}"""));
        var text = OwnerNeeds.Answers(decisions, asks, "a");
        Assert.Contains("Asked: Allow native/voice?\nThe owner answered: yes (Yes to everything)", text);
        Assert.Contains("The owner answered: cmake is in ~/Attrezzi/fumo/bin", text);
        Assert.Contains("The owner wrote to the lead: Gli attrezzi sono in ~/Attrezzi/fumo, usali", text);
        foreach (var other in new[] { "Blue", "Loop", "Still open", "secret", "/opt/other", "How is it going" }) Assert.DoesNotContain(other, text);
        Assert.Equal("", OwnerNeeds.Answers(decisions, asks, "c"));
        // The latest answer may be long instructions: later work gets all of it, and the older ones stay short.
        var long1 = string.Concat(Enumerable.Repeat("Read the report and compare every row. ", 120)) + "THE LAST LINE";
        JsonObject Said(string id) => new() { ["id"] = id, ["projectId"] = "z", ["answeredBy"] = "owner", ["text"] = "What now?", ["answer"] = long1 };
        Assert.EndsWith("THE LAST LINE", OwnerNeeds.Answers([Said("1")], null, "z").Split("\n>>>")[0]);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(OwnerNeeds.Answers([Said("1"), Said("2")], null, "z"), "THE LAST LINE"));
        Assert.Equal("", OwnerNeeds.Answers(null, null, "a"));
    }

    [Theory]
    [InlineData("""["Needs the owner: a","Needs the owner: A","needs the owner: b"]""", "BLOCKED", "a|b")]
    [InlineData("""["The step needs the owner: maybe"]""", "BLOCKED", "")]
    [InlineData("""["Needs the owner: a"]""", "COMPLETE", "")]
    [InlineData("""["Needs the owner:"]""", "FAILED", "")]
    public void Only_a_marked_request_of_an_unfinished_step_counts(string blockers, string status, string expected) =>
        Assert.Equal(expected, string.Join("|", OwnerNeeds.In([new JsonObject { ["status"] = status, ["blockers"] = JsonNode.Parse(blockers) }])));
}
