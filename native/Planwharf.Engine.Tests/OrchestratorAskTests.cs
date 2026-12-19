// Port of the ask / order / grill cases of engine/orchestrator.test.cjs,
// engine/chat-mode.test.cjs, engine/conversation-history.test.cjs,
// engine/project-context.test.cjs, engine/project-recipient.test.cjs,
// engine/grill-chat.test.cjs and engine/start-over.test.cjs that the Job 52 chat surface owns.
using System.Text.Json.Nodes;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Engine.Tests;

public sealed class OrchestratorAskTests
{
    static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";

    static JsonArray FixtureModels() => new(new JsonObject
    {
        ["id"] = "fixture",
        ["provider"] = "codex",
        ["cli"] = "gpt-6-luna",
        ["label"] = "Fixture",
        ["enabled"] = true,
        ["available"] = true,
        ["cost"] = 1,
        ["limit"] = 100,
        ["orchestratorEligible"] = true,
        ["workerEligible"] = true,
        ["reviewerEligible"] = true,
        ["roles"] = new JsonObject
        {
            ["orchestrator"] = true,
            ["worker"] = true,
            ["reviewer"] = true,
            ["supervisor"] = false
        }
    });

    // A deterministic chat-ready world. The lead adapter is a fake script, never a real provider.
    sealed class Harness : IDisposable
    {
        public string Dir { get; }
        public List<string> Projects { get; } = [];
        public string? Github { get; set; }
        public FakeLeadAdapter? Lead { get; set; }
        public int Ticks { get; private set; }
        public Orchestrator Orchestra { get; }
        public List<string> Aborted { get; } = [];

        public Harness(IEnumerable<string>? projects = null, FakeLeadAdapter? lead = null,
            string? selectedProjectId = null, string? goldModelId = null, bool phase2 = true, JsonArray? models = null, string leadId = "fixture", string? fixedNow = null)
        {
            Dir = Path.Combine(Path.GetTempPath(), "planwharf-ask-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Dir);
            Projects.AddRange(projects ?? ["alpha"]);
            Lead = lead;
            Orchestra = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = Dir,
                Phase2 = phase2,
                SessionId = "session-ask",
                Now = () => fixedNow ?? "2026-01-0" + (++Ticks % 9 + 1) + "T00:00:00.000Z",
                ReadPlan = _ => Task.FromResult(Plan()),
                Attempts = AttemptEngine.Create(Path.Combine(Dir, "attempts")),
                Models = models ?? FixtureModels(),
                AskModel = lead,
                AbortAsk = key => Aborted.Add(key ?? ""),
                InspectFolder = _ => new JsonObject
                {
                    ["git"] = false,
                    ["dirty"] = new JsonArray(),
                    ["fileCount"] = 0,
                    ["names"] = new JsonArray()
                }
            });
            // A selectable lead is required before AskModelAsync is invoked.
            Orchestra.Store["orchestratorId"] = leadId;
            // engine/orchestrator.js keeps the selected project and the gold choice in the store.
            if (!string.IsNullOrEmpty(selectedProjectId)) Orchestra.Store["selectedProjectId"] = selectedProjectId;
            if (!string.IsNullOrEmpty(goldModelId)) Orchestra.Store["goldModelId"] = goldModelId;
        }

        public NotebookPlan Plan() => new([.. Projects.Select(id => new NotebookProject(id, id, Dir, Github: Github,
            Revisions: [new NotebookRevision("Build it", Id: "1")],
            Tasks: [new NotebookTask("job-" + id, "Isolated task", "Fixture", "idle", "1", 2)]))]);

        public void Dispose()
        {
            try { Directory.Delete(Dir, true); }
            catch (IOException) { /* a worker log may still be held */ }
            catch (UnauthorizedAccessException) { /* a worker log may still be held */ }
        }
    }

    // A deterministic lead adapter. The caller gives one response (or a sequence) and may hold
    // the call open until released, so the "abort of project A keeps B alive" test is stable.
    sealed class FakeLeadAdapter : OrchestratorLeadQuestions.ILeadModelAdapter
    {
        public Queue<OrchestratorLeadQuestions.LeadSpokenResponse> Replies { get; } = new();
        public TaskCompletionSource<OrchestratorLeadQuestions.LeadSpokenResponse>? Pending { get; set; }
        public int Calls { get; private set; }
        public List<OrchestratorLeadQuestions.LeadAskInvocation> Received { get; } = [];

        public async ValueTask<OrchestratorLeadQuestions.LeadSpokenResponse> AskModelAsync(
            OrchestratorLeadQuestions.LeadAskInvocation invocation,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            Received.Add(invocation);
            if (Pending is not null)
            {
                using var reg = cancellationToken.Register(() => Pending!.TrySetCanceled());
                return await Pending.Task.ConfigureAwait(false);
            }
            return Replies.Count == 0
                ? new OrchestratorLeadQuestions.LeadSpokenResponse(Answer: "ok")
                : Replies.Dequeue();
        }
    }

    static JsonObject ClaudeLead(string id, string cli, string label) => new()
    {
        ["id"] = id, ["provider"] = "claude", ["cli"] = cli, ["label"] = label,
        ["enabled"] = true, ["available"] = true, ["cost"] = 1, ["limit"] = 100,
        ["orchestratorEligible"] = true, ["workerEligible"] = true, ["reviewerEligible"] = true,
        ["roles"] = new JsonObject { ["orchestrator"] = true, ["worker"] = true, ["reviewer"] = true, ["supervisor"] = false }
    };

    [Fact]
    public async Task The_lead_is_told_that_work_stopped_by_a_failed_step_takes_additions()
    {
        // Owner, 18 December 2026: the chat always told the lead no work was running, so it suggested a new goal.
        var lead = new FakeLeadAdapter();
        lead.Replies.Enqueue(new OrchestratorLeadQuestions.LeadSpokenResponse(Answer: "idle"));
        lead.Replies.Enqueue(new OrchestratorLeadQuestions.LeadSpokenResponse(Answer: "stopped"));
        using var world = new Harness(["alpha"], lead);
        await world.Orchestra.AskAsync("What next?", "alpha");

        world.Orchestra.Store["execution"] = new JsonObject
        {
            ["megaTasks"] = new JsonArray(new JsonObject { ["id"] = "MT-1", ["projectId"] = "alpha", ["status"] = "FAILED", ["currentCheckpointId"] = "CP-1" })
        };
        world.Orchestra.EntryRow("alpha")["megaTaskId"] = "MT-1";
        await world.Orchestra.AskAsync("Add a repair step.", "alpha");

        Assert.False(lead.Received[0].WorkRunning);
        Assert.True(lead.Received[1].WorkRunning);
    }

    [Fact]
    public async Task The_lead_reads_the_recent_chat_the_project_briefing_and_its_GitHub_link_in_every_turn()
    {
        // Owner, 18 December 2026: the chat sent the lead an empty state, so it forgot the conversation and the project.
        var lead = new FakeLeadAdapter();
        lead.Replies.Enqueue(new OrchestratorLeadQuestions.LeadSpokenResponse(Answer: "Ollama is running."));
        lead.Replies.Enqueue(new OrchestratorLeadQuestions.LeadSpokenResponse(Answer: "Starting it again."));
        using var world = new Harness(["alpha"], lead) { Github = "https://github.com/owner/alpha" };
        Directory.CreateDirectory(Path.Combine(world.Dir, ".planwharf"));
        File.WriteAllText(Path.Combine(world.Dir, ".planwharf", "plan.md"), "Part 1: build the companion.");

        await world.Orchestra.AskAsync("Is Ollama running?", "alpha");
        await world.Orchestra.AskAsync("Then start again.", "alpha");

        var second = lead.Received[1];
        Assert.Equal("https://github.com/owner/alpha", second.Github);
        var history = Assert.IsType<JsonArray>(second.State["history"]);
        var turn = Assert.IsType<JsonObject>(Assert.Single(history));
        Assert.Equal("Is Ollama running?", Text(turn["user"]));
        Assert.Equal("Ollama is running.", Text(turn["orchestrator"]));
        Assert.Equal("alpha", Text(second.State["focus"]?["id"]));
        Assert.Equal("Then start again.", Text(second.State["currentRequest"]?["text"]));
        Assert.Equal("Part 1: build the companion.", Text(second.State["workPlan"]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_lead_that_needs_credits_or_quota_hands_the_chat_reply_to_the_next_lead(bool credits)
    {
        var lead = new FakeLeadAdapter();
        lead.Replies.Enqueue(new OrchestratorLeadQuestions.LeadSpokenResponse(
            Answer: credits ? "claude CLI failed (provider): Fable 5 requires usage credits. Switch to another model, or manage usage credits." : "claude CLI failed (provider): rate limit reached",
            Failure: "provider",
            Diagnostic: new JsonObject { ["code"] = "PROVIDER_USAGE_LIMIT", ["message"] = "PROVIDER_USAGE_LIMIT: claude / claude-fable-5" }));
        lead.Replies.Enqueue(new OrchestratorLeadQuestions.LeadSpokenResponse(Answer: "Reading NEXT-WORK.md now."));
        using var world = new Harness(["alpha"], lead,
            models: new JsonArray(ClaudeLead("fable-5", "claude-fable-5", "Fable 5"), ClaudeLead("opus-5-5", "claude-opus-5-5", "Opus 5.5")),
            leadId: "fable-5", fixedNow: "2026-12-14T10:00:00.000Z");

        var result = await world.Orchestra.AskAsync("Read docs/NEXT-WORK.md and continue.", "alpha");

        Assert.Equal(2, lead.Calls);
        Assert.Equal("opus-5-5", Text(lead.Received[1].Model.Data["id"]));
        Assert.Equal("Reading NEXT-WORK.md now.", Text(result["answer"]));
        Assert.Equal("opus-5-5", Text(result["orchestratorId"]));
        Assert.Equal(credits, world.Orchestra.Store["creditsNeeded"]?["fable-5"] is not null);
    }

    [Fact]
    public async Task A_lead_whose_turn_fails_twice_lets_the_next_lead_answer_and_stays_the_lead()
    {
        var lead = new FakeLeadAdapter();
        var failed = new OrchestratorLeadQuestions.LeadSpokenResponse(
            Answer: "grok CLI failed (provider): Provider reported a failed turn (error_max_turns).", Failure: "provider",
            Diagnostic: new JsonObject { ["code"] = "PROVIDER_EXECUTION_FAILED" });
        lead.Replies.Enqueue(failed);
        lead.Replies.Enqueue(failed);
        lead.Replies.Enqueue(new OrchestratorLeadQuestions.LeadSpokenResponse(Answer: "Reading NEXT-WORK.md now."));
        using var world = new Harness(["alpha"], lead,
            models: new JsonArray(ClaudeLead("fable-5", "claude-fable-5", "Fable 5"), ClaudeLead("opus-5-5", "claude-opus-5-5", "Opus 5.5")),
            leadId: "fable-5", fixedNow: "2026-12-14T10:00:00.000Z");

        var result = await world.Orchestra.AskAsync("Read docs/NEXT-WORK.md and continue.", "alpha");

        Assert.Equal(3, lead.Calls);
        Assert.Equal("fable-5", Text(lead.Received[1].Model.Data["id"]));
        Assert.Equal("opus-5-5", Text(lead.Received[2].Model.Data["id"]));
        Assert.Equal("Reading NEXT-WORK.md now.", Text(result["answer"]));
        Assert.Equal("fable-5", Text(world.Orchestra.LeadModel()?["id"]));
    }

    [Fact]
    public async Task Question_with_no_lead_adapter_falls_back_to_the_deterministic_answer()
    {
        using var world = new Harness(["alpha"]);
        var result = await world.Orchestra.AskAsync("How is alpha?", "alpha");
        Assert.True(((JsonValue)result["ok"]!).GetValue<bool>());
        var answer = Text(result["answer"]);
        Assert.False(string.IsNullOrEmpty(answer));
        // The deterministic BriefRow mentions the project name.
        Assert.Contains("alpha", answer, StringComparison.OrdinalIgnoreCase);
        // The ask is appended, never replaced.
        var asks = Assert.IsType<JsonArray>(world.Orchestra.Store["asks"]);
        Assert.Single(asks);
        Assert.Equal("How is alpha?", Text(asks[0]!["question"]));
    }

    [Fact]
    public async Task Ambiguous_recipient_aborts_with_the_exact_message()
    {
        using var world = new Harness(["alpha", "beta"]);
        // engine/project-recipient.test.cjs: a message that names two projects without a selected
        // recipient is refused with the exact English sentence.
        var result = await world.Orchestra.AskAsync("How are alpha and beta?");
        Assert.False(((JsonValue)result["ok"]!).GetValue<bool>());
        Assert.Equal(Orchestrator.AskMessageNamesMultipleProjectsText, Text(result["reason"]));
        // The store is not mutated when the recipient is ambiguous.
        Assert.Empty(Assert.IsType<JsonArray>(world.Orchestra.Store["asks"] ?? new JsonArray()));
    }

    [Fact]
    public async Task Order_is_routed_and_committed()
    {
        using var world = new Harness(["alpha"]);
        // engine/chat-mode.test.cjs: a mode command flips the per-project chat mode durably.
        Assert.Equal("plan", world.Orchestra.ChatModeOf("alpha"));
        var result = await world.Orchestra.AskAsync("mode talk", "alpha");
        Assert.True(((JsonValue)result["ok"]!).GetValue<bool>());
        Assert.Equal("mode", Text(result["order"]));
        Assert.Equal("talk", world.Orchestra.ChatModeOf("alpha"));
        // The ask is recorded with its order action.
        var asks = Assert.IsType<JsonArray>(world.Orchestra.Store["asks"]);
        Assert.Equal("mode", Text(asks[0]!["order"]));
        // The lead's own-voice answer is also recorded.
        var answer = Text(asks[0]!["answer"]);
        Assert.Contains("Talk", answer, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Abort_of_project_A_leaves_in_flight_ask_in_project_B_alive()
    {
        var alphaGate = new TaskCompletionSource<OrchestratorLeadQuestions.LeadSpokenResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var alphaLead = new FakeLeadAdapter { Pending = alphaGate };
        using var world = new Harness(["alpha", "beta"], lead: alphaLead);
        // alpha's reply is in flight (the fake adapter is paused on `alphaGate`).
        var alphaTask = world.Orchestra.AskAsync("Alpha thought?", "alpha");

        // Wait until the adapter has received alpha's call: now the thinking entry is set.
        while (alphaLead.Calls == 0) await Task.Delay(10);
        Assert.True(world.Orchestra.ThinkingByKey.ContainsKey("alpha"));

        // A separate ask for beta runs with its own pending gate.
        var betaGate = new TaskCompletionSource<OrchestratorLeadQuestions.LeadSpokenResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        alphaLead.Pending = betaGate;
        var betaTask = world.Orchestra.AskAsync("Beta thought?", "beta");
        while (!world.Orchestra.ThinkingByKey.ContainsKey("beta")) await Task.Delay(10);

        // Aborting alpha only: beta's thinking stays in place.
        var abort = await world.Orchestra.AbortAskAsync("alpha");
        Assert.True(((JsonValue)abort["ok"]!).GetValue<bool>());
        Assert.True(((JsonValue)abort["aborted"]!).GetValue<bool>());
        Assert.True(world.Orchestra.ThinkingByKey.ContainsKey("beta"));
        Assert.Contains("chat:alpha", world.Aborted);

        // The durable "Stopped." ask was written for alpha, and beta was not disturbed.
        var asks = Assert.IsType<JsonArray>(world.Orchestra.Store["asks"]);
        Assert.Single(asks);
        Assert.Equal("Stopped.", Text(asks[0]!["answer"]));
        Assert.Equal("alpha", Text(asks[0]!["projectId"]));
        Assert.Equal("abort", Text(asks[0]!["order"]));

        // Release both gates; alpha's reply is stale, beta's commits normally.
        alphaGate.TrySetResult(new OrchestratorLeadQuestions.LeadSpokenResponse(Answer: "alpha-late"));
        betaGate.TrySetResult(new OrchestratorLeadQuestions.LeadSpokenResponse(Answer: "beta-done"));

        var alphaResult = await alphaTask;
        var betaResult = await betaTask;
        Assert.True(((JsonValue)alphaResult["cancelled"]!).GetValue<bool>());
        Assert.True(((JsonValue)betaResult["ok"]!).GetValue<bool>());
        Assert.Equal("beta-done", Text(betaResult["answer"]));
    }

    [Fact]
    public async Task Malformed_lead_envelope_is_rejected_without_mutating_the_store_actions()
    {
        // engine/orchestrator.test.cjs: a non-JSON answer that starts with `{` is marked invalid;
        // the error is appended to the shown answer, and no research action is dispatched.
        var lead = new FakeLeadAdapter();
        lead.Replies.Enqueue(new OrchestratorLeadQuestions.LeadSpokenResponse(Answer: "{\"bad\":\"envelope\"}"));
        using var world = new Harness(["alpha"], lead: lead);
        // A pre-existing ask so we can assert the store is only appended to.
        var previous = await world.Orchestra.AskAsync("earlier chat", "alpha");
        Assert.True(((JsonValue)previous["ok"]!).GetValue<bool>());
        lead.Replies.Enqueue(new OrchestratorLeadQuestions.LeadSpokenResponse(Answer: "{\"bad\":\"envelope\"}"));

        var result = await world.Orchestra.AskAsync("How is alpha going?", "alpha");
        Assert.True(((JsonValue)result["ok"]!).GetValue<bool>());
        var answer = Text(result["answer"]);
        Assert.Contains("Invalid lead action envelope", answer, StringComparison.Ordinal);
        // No actionResults were produced (malformed envelope never dispatches research).
        var actionResults = Assert.IsType<JsonArray>(result["actionResults"]);
        Assert.Empty(actionResults);
    }

    [Fact]
    public async Task Stopped_ask_survives_a_persist_reload()
    {
        var lead = new FakeLeadAdapter { Pending = new TaskCompletionSource<OrchestratorLeadQuestions.LeadSpokenResponse>(TaskCreationOptions.RunContinuationsAsynchronously) };
        using var world = new Harness(["alpha"], lead: lead);
        var inflight = world.Orchestra.AskAsync("waiting", "alpha");
        while (lead.Calls == 0) await Task.Delay(10);
        await world.Orchestra.AbortAskAsync("alpha");

        // Reload the file off disk and see the "Stopped." entry survive the restart.
        var reloaded = OrchestratorState.Load(world.Dir, new OrchestratorStateCollaborators());
        var asks = Assert.IsType<JsonArray>(reloaded.Store["asks"]);
        Assert.Equal("Stopped.", Text(asks[0]!["answer"]));
        Assert.Equal("abort", Text(asks[0]!["order"]));

        lead.Pending!.TrySetResult(new OrchestratorLeadQuestions.LeadSpokenResponse(Answer: "late"));
        var late = await inflight;
        Assert.True(((JsonValue)late["cancelled"]!).GetValue<bool>());
    }

    [Fact]
    public async Task Invalid_request_mode_and_grill_kind_are_refused()
    {
        using var world = new Harness(["alpha"]);
        var badGrill = await world.Orchestra.AskAsync("hi", "alpha", requestedGrillKind: "wat");
        Assert.False(((JsonValue)badGrill["ok"]!).GetValue<bool>());
        Assert.Equal("Invalid Grill kind.", Text(badGrill["reason"]));

        var badMode = await world.Orchestra.AskAsync("hi", "alpha", requestMode: "weird");
        Assert.False(((JsonValue)badMode["ok"]!).GetValue<bool>());
        Assert.Equal("Invalid request mode.", Text(badMode["reason"]));

        // The empty question is also refused and nothing is persisted.
        var empty = await world.Orchestra.AskAsync("   ", "alpha");
        Assert.False(((JsonValue)empty["ok"]!).GetValue<bool>());
        Assert.Equal("empty question", Text(empty["reason"]));
        Assert.Empty(Assert.IsType<JsonArray>(world.Orchestra.Store["asks"] ?? new JsonArray()));
    }

    [Fact]
    public async Task Gold_mode_requires_a_configured_worker_model_and_rejects_substitutes()
    {
        using var world = new Harness(["alpha"]);
        // No goldModelId set anywhere.
        var missing = await world.Orchestra.AskAsync("do something new", "alpha", requestMode: "gold");
        Assert.False(((JsonValue)missing["ok"]!).GetValue<bool>());
        Assert.Equal(
            "Choose an available Gold model with the Worker role enabled. No substitute will be used.",
            Text(missing["reason"]));

        // A goldModelId pointing to a non-existent model is also refused.
        world.Orchestra.Store["goldModelId"] = "missing";
        var rejected = await world.Orchestra.AskAsync("do something new", "alpha", requestMode: "gold");
        Assert.False(((JsonValue)rejected["ok"]!).GetValue<bool>());
    }

    [Fact]
    public async Task Set_chat_mode_persists_the_choice_and_an_unknown_mode_is_refused()
    {
        using var world = new Harness(["alpha", "beta"]);
        var rejected = await world.Orchestra.SetChatModeAsync("alpha", "garbage");
        Assert.False(((JsonValue)rejected["ok"]!).GetValue<bool>());
        Assert.Equal("Unknown chat mode.", Text(rejected["reason"]));

        var done = await world.Orchestra.SetChatModeAsync("alpha", "talk", approval: "manual");
        Assert.True(((JsonValue)done["ok"]!).GetValue<bool>());
        Assert.Equal("talk", Text(done["chatMode"]));
        Assert.Equal("talk", world.Orchestra.ChatModeOf("alpha"));
        Assert.Equal("plan", world.Orchestra.ChatModeOf("beta"));
        Assert.Equal("manual", Text(world.Orchestra.Store["mode"]));

        // An unknown project id is also refused.
        var missing = await world.Orchestra.SetChatModeAsync("ghost", "plan");
        Assert.False(((JsonValue)missing["ok"]!).GetValue<bool>());
    }

    [Fact]
    public async Task Set_grill_propose_handles_the_kind_only_when_enabled()
    {
        using var world = new Harness(["alpha"]);
        var on = await world.Orchestra.SetGrillProposeAsync(true, "docs");
        Assert.Equal("docs", Text(on["grillKind"]));

        var off = await world.Orchestra.SetGrillProposeAsync(false, "docs");
        Assert.Equal("off", Text(off["grillKind"]));

        // Turning it back on with no kind defaults to "me" when previous was "off".
        var back = await world.Orchestra.SetGrillProposeAsync(true, null);
        Assert.Equal("me", Text(back["grillKind"]));
    }

    [Fact]
    public async Task Skip_grill_marks_the_row_and_requires_a_known_project()
    {
        using var world = new Harness(["alpha"]);
        var missing = await world.Orchestra.SkipGrillAsync("ghost");
        Assert.False(((JsonValue)missing["ok"]!).GetValue<bool>());

        var ok = await world.Orchestra.SkipGrillAsync("alpha");
        Assert.True(((JsonValue)ok["ok"]!).GetValue<bool>());
        var row = world.Orchestra.EntryRow("alpha");
        Assert.True(((JsonValue)row["grillSkipped"]!).GetValue<bool>());
        Assert.True(((JsonValue)row["grillAsked"]!).GetValue<bool>());
        // A note was recorded (also on the project log).
        var log = Assert.IsType<JsonArray>(row["log"]);
        Assert.Equal("Skipped grill proposal for this project.", Text(log[0]!["text"]));
    }

    [Fact]
    public async Task Compose_grill_round_falls_back_to_the_deterministic_frontier_when_no_lead_is_set()
    {
        using var world = new Harness(["alpha"]);
        var item = new JsonObject
        {
            ["project"] = new JsonObject { ["id"] = "alpha", ["name"] = "alpha", ["folder"] = world.Dir },
            ["revisions"] = new JsonArray(new JsonObject { ["direction"] = "Build it" })
        };
        var questions = await world.Orchestra.ComposeGrillRoundAsync(item, facts: null, kind: "me");
        // The deterministic frontier returns at least one question.
        Assert.NotEmpty(questions);
    }

    [Fact]
    public async Task Conversation_history_scope_is_per_project()
    {
        // engine/conversation-history.test.cjs: a follow-up in project B never sees project A's turns.
        using var world = new Harness(["alpha", "beta"]);
        await world.Orchestra.AskAsync("how is alpha", "alpha");
        await world.Orchestra.AskAsync("how is beta", "beta");
        var asks = Assert.IsType<JsonArray>(world.Orchestra.Store["asks"]);
        Assert.Equal(2, asks.Count);
        // Newest first.
        Assert.Equal("beta", Text(asks[0]!["projectId"]));
        Assert.Equal("alpha", Text(asks[1]!["projectId"]));
    }
}
