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
    static async Task Stopped(string reply, string[] blockers, int stalls, Func<Orchestrator, Lead, JsonObject, Task<string>, Task> check)
    {
        var dir = Path.Combine(ScenarioParityTests.RealRootForTests(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar)), "planwharf-owner-needs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var lead = new Lead(reply);
            var prepared = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var root = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir, SessionId = "auto-session", Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")), AskModel = lead,
                Models = new JsonArray(Obj("""{"id":"claude:lead","provider":"claude","cli":"claude-opus","label":"Lead","plan":"claude","enabled":true,"available":true,"capabilities":{"supervisorEligible":true},"roles":{"orchestrator":true}}""")),
                ReadPlan = _ => Task.FromResult(new NotebookPlan([new NotebookProject("a", "A", dir, Revisions: [new NotebookRevision("Build")])])),
                Now = () => "2026-12-29T10:00:00.000Z", IsProcessAlive = _ => false, KillWorker = _ => false, SpawnWorker = _ => new JsonObject(),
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
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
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
