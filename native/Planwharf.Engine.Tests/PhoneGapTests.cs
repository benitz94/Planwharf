using System.Net;
using System.Text.Json.Nodes;
using Xunit;

namespace Planwharf.Engine.Tests;

public class PhoneGapTests
{
    sealed class Lead : OrchestratorLeadQuestions.ILeadModelAdapter
    {
        public readonly List<OrchestratorLeadQuestions.LeadAskInvocation> Calls = [];
        public async ValueTask<OrchestratorLeadQuestions.LeadSpokenResponse> AskModelAsync(
            OrchestratorLeadQuestions.LeadAskInvocation invocation, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls.Add(invocation);
            await Task.Delay(30, cancellationToken);
            return new OrchestratorLeadQuestions.LeadSpokenResponse("Answer from the crew");
        }
    }

    static Orchestrator Orchestra(string dir, Lead lead, params NotebookProject[] projects)
    {
        JsonObject Model(string id, string provider, string cli) => new()
        {
            ["id"] = id, ["provider"] = provider, ["cli"] = cli, ["kind"] = "premium",
            ["enabled"] = true, ["available"] = true
        };
        return Orchestrator.Create(new OrchestratorOptions
        {
            Dir = dir, Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
            Models = new JsonArray(Model("shared", "grok", "grok-4.7"), Model("own", "codex", "gpt-6.1-sol")),
            ReadPlan = _ => Task.FromResult(new NotebookPlan(projects)),
            AskModel = lead,
            SpawnWorker = _ => throw new InvalidOperationException("Phone must not dispatch work.")
        });
    }

    [Fact]
    public async Task Phone_refuses_a_blocked_lead_without_substituting_another_model()
    {
        var dir = Directory.CreateTempSubdirectory("pw-phone-gap-lead-").FullName;
        try
        {
            var lead = new Lead();
            var orchestra = Orchestra(dir, lead, new NotebookProject("alpha", "Alpha", dir, Goal: "Ship it"));
            orchestra.Store["orchestratorId"] = "shared";
            orchestra.EnsureTeam("alpha");
            var team = orchestra.Store["projectTeams"]!["alpha"]!.AsObject();
            team["orchestratorId"] = "own";
            team["notLead"] = new JsonArray("own");
            Assert.Null(await orchestra.ReplyToPhoneAsync("alpha", "Ready?", "en"));
            team["notLead"] = new JsonArray();
            team["orchestratorId"] = null;
            Assert.Null(await orchestra.ReplyToPhoneAsync("alpha", "Ready?", "en"));
            Assert.Empty(lead.Calls);
            Assert.Empty(orchestra.Store["execution"]!["megaTasks"]!.AsArray());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Phone_bounds_questions_and_sanitizes_only_the_selected_project()
    {
        var dir = Directory.CreateTempSubdirectory("pw-phone-gap-facts-").FullName;
        try
        {
            var lead = new Lead();
            var goal = "See C:\\Users\\secret-path\\plan.md token=abc123 " + dir;
            var orchestra = Orchestra(dir, lead,
                new NotebookProject("alpha", "Alpha", dir, Goal: goal),
                new NotebookProject("beta", "Beta", dir, Goal: "Other secret-path"));
            orchestra.Store["orchestratorId"] = "shared";
            orchestra.EnsureTeam("alpha");
            orchestra.Store["projectTeams"]!["alpha"]!["orchestratorId"] = "own";
            orchestra.EnsureTeam("beta");
            Assert.Null(await orchestra.ReplyToPhoneAsync("alpha", "   ", "en"));
            Assert.Null(await orchestra.ReplyToPhoneAsync("alpha", new string('x', 4097), "en"));
            var answer = await orchestra.ReplyToPhoneAsync("alpha", new string('q', 4096), "french");
            Assert.Equal("Answer from the crew", answer);
            var call = Assert.Single(lead.Calls);
            Assert.Equal("own", call.Model.Data["id"]!.GetValue<string>());
            Assert.Equal("en", call.State["language"]!.GetValue<string>());
            var facts = call.State["project"]!.AsObject();
            Assert.Equal("alpha", facts["id"]!.GetValue<string>());
            Assert.DoesNotContain("secret-path", facts.ToJsonString());
            Assert.DoesNotContain(dir, facts.ToJsonString());
            Assert.DoesNotContain("abc123", facts.ToJsonString());
            Assert.Contains("[path]", facts["goal"]!.GetValue<string>());
            Assert.Contains("[redacted]", facts["goal"]!.GetValue<string>());
            Assert.DoesNotContain("Other secret-path", call.State.ToJsonString());
            Assert.False(call.AllowActions);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Concurrent_phone_questions_keep_each_project_lead()
    {
        var dir = Directory.CreateTempSubdirectory("pw-phone-gap-race-").FullName;
        try
        {
            var lead = new Lead();
            var orchestra = Orchestra(dir, lead,
                new NotebookProject("alpha", "Alpha", dir),
                new NotebookProject("beta", "Beta", dir));
            orchestra.Store["orchestratorId"] = "shared";
            orchestra.EnsureTeam("alpha");
            orchestra.Store["projectTeams"]!["alpha"]!["orchestratorId"] = "own";
            orchestra.EnsureTeam("beta");
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                orchestra.ReplyToPhoneAsync("beta", "Stop?", "en", cancelled.Token));
            var both = await Task.WhenAll(
                orchestra.ReplyToPhoneAsync("alpha", "Alpha?", "en"),
                orchestra.ReplyToPhoneAsync("beta", "Beta?", "en"));
            Assert.All(both, answer => Assert.Equal("Answer from the crew", answer));
            Assert.Equal(2, lead.Calls.Count);
            Assert.Contains(lead.Calls, call => call.ProjectId == "alpha" && call.Model.Data["id"]!.GetValue<string>() == "own");
            Assert.Contains(lead.Calls, call => call.ProjectId == "beta" && call.Model.Data["id"]!.GetValue<string>() == "shared");
        }
        finally { Directory.Delete(dir, true); }
    }

    sealed class World : IDisposable
    {
        public readonly string Dir = Directory.CreateTempSubdirectory("pw-phone-gap-bot-").FullName;
        public readonly List<string> Sent = [];
        public readonly List<string> Questions = [];
        public readonly JsonArray Projects = new(
            new JsonObject { ["id"] = "alpha", ["name"] = "Alpha" },
            new JsonObject { ["id"] = "alpine", ["name"] = "Alpine" });
        public bool FailSend;
        public Func<Task>? BeforeAnswer;
        public string? Reply = "Crew answer";
        public PhoneNotifier Make()
        {
            Phone.SavePhoneSettings(Dir, new JsonObject
            {
                ["telegram"] = new JsonObject { ["enabled"] = true, ["pairedChatId"] = "owner" },
                ["language"] = "en"
            }, newToken: "synthetic-token");
            return Phone.CreatePhoneNotifier(new PhoneNotifierOptions
            {
                StoreDir = Dir,
                GetSnapshot = () => Task.FromResult<JsonObject?>(new JsonObject { ["projects"] = Projects.DeepClone() }),
                AskCrew = async (_, question, _) =>
                {
                    Questions.Add(question);
                    if (BeforeAnswer is not null) await BeforeAnswer();
                    return Reply;
                },
                Fetch = FetchAsync
            });
        }
        public Task<HttpResponseMessage> FetchAsync(HttpRequestMessage req, CancellationToken ct)
        {
            if (FailSend) throw new HttpRequestException("synthetic-provider-secret");
            return ReadAsync(req, ct);
        }
        async Task<HttpResponseMessage> ReadAsync(HttpRequestMessage req, CancellationToken ct)
        {
            if (req.Content is not null)
            {
                var body = JsonNode.Parse(await req.Content.ReadAsStringAsync(ct));
                if (body?["text"] is JsonValue text) Sent.Add(text.GetValue<string>());
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"ok\":true}") };
        }
        public void Dispose() { if (Directory.Exists(Dir)) Directory.Delete(Dir, true); }
    }

    static JsonObject Message(string text) => new()
    {
        ["chat"] = new JsonObject { ["id"] = "owner" },
        ["text"] = text
    };

    [Fact]
    public async Task Ambiguous_projects_missing_crew_and_a_pending_stop_do_not_call_a_model()
    {
        using var world = new World();
        var notifier = world.Make();
        await notifier.ProcessTelegramMessageAsync(Message("/ask al: Ready?"));
        await notifier.ProcessTelegramMessageAsync(Message("/ask ALPHA: Ready?"));
        Assert.Equal("Ready?", Assert.Single(world.Questions));
        var quiet = Phone.CreatePhoneNotifier(new PhoneNotifierOptions
        {
            StoreDir = world.Dir,
            GetSnapshot = () => Task.FromResult<JsonObject?>(new JsonObject
            {
                ["projects"] = new JsonArray(new JsonObject { ["id"] = "alpha", ["name"] = "Alpha" })
            }),
            Fetch = world.FetchAsync
        });
        await quiet.ProcessTelegramMessageAsync(Message("How is the crew?"));
        Assert.Contains("could not answer", world.Sent[^1]);
        await notifier.ProcessTelegramMessageAsync(Message("/stop Alpha"));
        await notifier.ProcessTelegramMessageAsync(Message("How is the crew now?"));
        Assert.Single(world.Questions);
        Assert.Contains("Stop cancelled", world.Sent[^1]);
        world.Projects.Add(new JsonObject { ["id"] = "alpha-copy", ["name"] = "Alpha" });
        await notifier.ProcessTelegramMessageAsync(Message("/ask Alpha: Which copy?"));
        Assert.Single(world.Questions);
        Assert.Contains("/ask", world.Sent[^1]);
    }

    [Fact]
    public async Task Replies_redact_secrets_survive_a_failed_send_and_ignore_corrupt_settings()
    {
        using var world = new World();
        var notifier = world.Make();
        world.Reply = "synthetic-token <ok> " + new string('a', 682) + "😀TAIL";
        await notifier.ProcessTelegramMessageAsync(Message("/ask alpha: Ready?"));
        var sent = Assert.Single(world.Sent);
        Assert.DoesNotContain("synthetic-token", sent);
        Assert.Contains("[redacted]", sent);
        Assert.Contains("&lt;ok&gt;", sent);
        Assert.DoesNotContain("TAIL", sent);
        Assert.DoesNotContain("\uD83D", sent);

        world.FailSend = true;
        world.Reply = "second answer synthetic-provider-secret";
        await notifier.ProcessTelegramMessageAsync(Message("/ask alpha: Again?"));
        world.FailSend = false;
        await notifier.ProcessTelegramMessageAsync(Message("/details"));
        Assert.DoesNotContain("synthetic-provider-secret", string.Join("\n", world.Sent));
        Assert.Equal(2, world.Questions.Count);

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        world.BeforeAnswer = () => { entered.SetResult(); return release.Task; };
        world.Reply = "after corruption";
        var pending = notifier.ProcessTelegramMessageAsync(Message("/ask alpha: Still there?"));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        File.WriteAllText(Path.Combine(world.Dir, "phone-settings.json"), "{not json");
        release.SetResult();
        await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(3, world.Questions.Count);
        Assert.DoesNotContain("after corruption", string.Join("\n", world.Sent));

        Phone.SavePhoneSettings(world.Dir, new JsonObject
        {
            ["telegram"] = new JsonObject { ["enabled"] = true, ["pairedChatId"] = "owner" }
        });
        world.BeforeAnswer = null;
        world.Reply = "recovered";
        await notifier.ProcessTelegramMessageAsync(Message("/ask alpha: Back?"));
        Assert.Contains("recovered", world.Sent[^1]);
    }

    [Fact]
    public async Task A_failed_poll_keeps_its_place_and_overlapping_polls_answer_each_update_once()
    {
        using var world = new World();
        world.Make();
        var fail = true;
        var notifier = Phone.CreatePhoneNotifier(new PhoneNotifierOptions
        {
            StoreDir = world.Dir,
            GetSnapshot = () => Task.FromResult<JsonObject?>(new JsonObject
            {
                ["projects"] = new JsonArray(new JsonObject { ["id"] = "alpha", ["name"] = "Alpha" })
            }),
            AskCrew = (_, question, _) => { world.Questions.Add(question); return Task.FromResult<string?>("once"); },
            Fetch = (req, ct) =>
            {
                if (req.RequestUri!.AbsolutePath.EndsWith("/getUpdates", StringComparison.Ordinal))
                {
                    if (fail) { fail = false; throw new HttpRequestException("telegram down"); }
                    var body = req.RequestUri.Query.Contains("offset=0", StringComparison.Ordinal)
                        ? """{"ok":true,"result":[{"update_id":4,"message":{"chat":{"id":"owner"},"text":"How is the crew?"}}]}"""
                        : """{"ok":true,"result":[{"update_id":5,"message":{"chat":{"id":"owner"},"text":"And now?"}}]}""";
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
                }
                return world.FetchAsync(req, ct);
            }
        });
        await notifier.PollUpdatesAsync();
        Assert.Empty(world.Questions);
        Assert.Equal(0, Phone.LoadPhoneSettings(world.Dir)["telegram"]!["updateOffset"]!.GetValue<double>());
        await Task.WhenAll(notifier.PollUpdatesAsync(), notifier.PollUpdatesAsync());
        Assert.Equal(["How is the crew?", "And now?"], world.Questions);
        Assert.Equal(2, world.Sent.Count(text => text == "once"));
        Assert.Equal(6, Phone.LoadPhoneSettings(world.Dir)["telegram"]!["updateOffset"]!.GetValue<double>());
    }

    [Fact]
    public async Task Phone_facts_redact_a_secret_cut_off_at_the_limit()
    {
        var dir = Directory.CreateTempSubdirectory("pw-phone-gap-cut-").FullName;
        try
        {
            var lead = new Lead();
            var goal = "token=supersecret " + new string('a', 481) + "😀tail";
            var orchestra = Orchestra(dir, lead, new NotebookProject("alpha", "Alpha", dir, Goal: goal));
            orchestra.Store["orchestratorId"] = "own";
            orchestra.EnsureTeam("alpha");
            var answer = await orchestra.ReplyToPhoneAsync("alpha", "Ready?", "en");
            Assert.Equal("Answer from the crew", answer);
            var state = Assert.Single(lead.Calls).State;
            var serialized = state.ToJsonString();
            Assert.DoesNotContain("supersecret", serialized);
            Assert.Contains("[redacted]", state["project"]!["goal"]!.GetValue<string>());
            Assert.DoesNotContain("\uD83D", serialized);
            Assert.DoesNotContain("\\uD83D", serialized);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task A_rejected_poll_and_a_stranger_do_not_move_the_crew_or_the_place()
    {
        using var world = new World();
        world.Make();
        var stage = 0;
        var notifier = Phone.CreatePhoneNotifier(new PhoneNotifierOptions
        {
            StoreDir = world.Dir,
            GetSnapshot = () => Task.FromResult<JsonObject?>(new JsonObject
            {
                ["projects"] = new JsonArray(new JsonObject { ["id"] = "alpha", ["name"] = "Alpha" })
            }),
            AskCrew = (_, question, _) => { world.Questions.Add(question); return Task.FromResult<string?>("owner answer"); },
            Fetch = (req, ct) =>
            {
                if (req.RequestUri!.AbsolutePath.EndsWith("/getUpdates", StringComparison.Ordinal))
                {
                    var body = stage++ == 0
                        ? """{"ok":false,"description":"unauthorized"}"""
                        : """
                        {"ok":true,"result":[
                          {"update_id":7,"message":{"chat":{"id":"stranger"},"text":"synthetic-token steal this"}},
                          {"update_id":8,"message":{"chat":{"id":"owner"},"text":"How is the crew?"}}
                        ]}
                        """;
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
                }
                return world.FetchAsync(req, ct);
            }
        });
        await notifier.PollUpdatesAsync();
        Assert.Empty(world.Questions);
        Assert.Equal(0, Phone.LoadPhoneSettings(world.Dir)["telegram"]!["updateOffset"]!.GetValue<double>());
        await notifier.PollUpdatesAsync();
        Assert.Equal(["How is the crew?"], world.Questions);
        Assert.Equal("owner answer", Assert.Single(world.Sent));
        Assert.DoesNotContain("synthetic-token", world.Sent[0]);
        Assert.Equal(9, Phone.LoadPhoneSettings(world.Dir)["telegram"]!["updateOffset"]!.GetValue<double>());
        await notifier.ProcessTelegramMessageAsync(Message("/details"));
        Assert.DoesNotContain("unauthorized", string.Join("\n", world.Sent));
        Assert.DoesNotContain("steal", string.Join("\n", world.Sent));
    }
}
