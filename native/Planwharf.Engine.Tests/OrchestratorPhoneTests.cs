using System.Text.Json.Nodes;
using Xunit;

namespace Planwharf.Engine.Tests;

public class OrchestratorPhoneTests
{
    sealed class Lead : OrchestratorLeadQuestions.ILeadModelAdapter
    {
        public readonly List<OrchestratorLeadQuestions.LeadAskInvocation> Calls = [];
        public string? Failure;
        public ValueTask<OrchestratorLeadQuestions.LeadSpokenResponse> AskModelAsync(
            OrchestratorLeadQuestions.LeadAskInvocation invocation, CancellationToken cancellationToken = default)
        {
            Calls.Add(invocation);
            return ValueTask.FromResult(new OrchestratorLeadQuestions.LeadSpokenResponse("Answer from the crew",
                Actions: new JsonArray(new JsonObject { ["type"] = "start", ["projectId"] = "alpha" }), Failure: Failure));
        }
    }

    [Fact]
    public async Task Phone_uses_the_project_lead_exactly_and_never_applies_returned_actions()
    {
        var dir = Directory.CreateTempSubdirectory("pw-phone-lead-").FullName;
        try
        {
            var lead = new Lead();
            var spawned = 0;
            JsonObject Model(string id, string provider, string cli) => new()
            {
                ["id"] = id, ["provider"] = provider, ["cli"] = cli, ["kind"] = "premium",
                ["enabled"] = true, ["available"] = true
            };
            var orchestra = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = dir, Attempts = AttemptEngine.Create(Path.Combine(dir, "attempts")),
                Models = new JsonArray(Model("shared", "grok", "grok-4.7"), Model("own", "codex", "gpt-6.1-sol")),
                ReadPlan = _ => Task.FromResult(new NotebookPlan([new NotebookProject("alpha", "Alpha", dir, Goal: "Ship it")])),
                AskModel = lead,
                SpawnWorker = _ => { spawned++; return new JsonObject(); }
            });
            orchestra.Store["orchestratorId"] = "shared";
            orchestra.EnsureTeam("alpha");
            orchestra.Store["projectTeams"]!["alpha"]!["orchestratorId"] = "own";
            Assert.Equal("Answer from the crew", await orchestra.ReplyToPhoneAsync("alpha", "Start work?", "it"));
            var call = Assert.Single(lead.Calls);
            Assert.Equal("own", call.Model.Data["id"]!.GetValue<string>());
            Assert.Equal("codex", call.Model.Data["provider"]!.GetValue<string>());
            Assert.Equal("gpt-6.1-sol", call.Model.Data["cli"]!.GetValue<string>());
            Assert.Equal("phone:alpha", call.AskKey);
            Assert.Equal("phone", call.Purpose);
            Assert.False(call.AllowActions);
            Assert.Null(call.Folder);
            Assert.Null(call.Github);
            Assert.Equal("it", call.State["language"]!.GetValue<string>());
            Assert.DoesNotContain(dir, call.State.ToJsonString());
            Assert.Equal(0, spawned);
            Assert.Empty(orchestra.Store["execution"]!["megaTasks"]!.AsArray());

            lead.Failure = "provider";
            Assert.Null(await orchestra.ReplyToPhoneAsync("alpha", "Ready?", "en"));
            lead.Calls.Clear();
            orchestra.Store["enabled"] = new JsonObject { ["own"] = false };
            orchestra.Store["projectTeams"]!["alpha"]!["orchestratorId"] = "missing";
            Assert.Null(await orchestra.ReplyToPhoneAsync("alpha", "Ready?", "en"));
            Assert.Null(await orchestra.ReplyToPhoneAsync("unknown", "Ready?", "en"));
            Assert.Null(await orchestra.ReplyToPhoneAsync("alpha", new string('x', 4097), "en"));
            Assert.Empty(lead.Calls);
            Assert.Equal("missing", orchestra.Store["projectTeams"]!["alpha"]!["orchestratorId"]!.GetValue<string>());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData("claude", "claude-opus-4-1")]
    [InlineData("grok", "grok-4.7")]
    [InlineData("codex", "gpt-6.1-sol")]
    public void Phone_launch_uses_a_bounded_transport_even_when_the_crew_model_allows_tools(string provider, string cli)
    {
        var dir = Directory.CreateTempSubdirectory("pw-phone-spec-").FullName;
        try
        {
            var model = JsonNode.Parse("""{"provider":"codex","cli":"exact-model","policy":{"alwaysApprove":true},"tools":{"mcp":true}}""")!.AsObject();
            model["provider"] = provider;
            model["cli"] = cli;
            var before = model.ToJsonString();
            var info = new JsonObject { ["model"] = model, ["purpose"] = "phone", ["folder"] = dir, ["question"] = "Ready?", ["state"] = new JsonObject() };
            Assert.Equal("", Runner.AskCwd(info));
            var spec = Runner.AskSpec(info, dir, Runner.AskPrompt(info));
            Assert.Equal(cli, spec.Model);
            Assert.Equal(before, model.ToJsonString());
            Assert.DoesNotContain("--always-approve", spec.Args);
            Assert.DoesNotContain("--dangerously-bypass-approvals-and-sandbox", spec.Args);
            Assert.DoesNotContain("bypassPermissions", spec.Args);
            if (provider == "codex")
            {
                Assert.Contains("read-only", spec.Args);
                Assert.Contains("features.shell_tool=false", spec.Args);
                Assert.Contains("mcp_servers={}", spec.Args);
            }
            else
            {
                Assert.Contains("--tools", spec.Args);
                Assert.Contains("", spec.Args);
                Assert.Contains("*", spec.Args);
                Assert.Contains("dontAsk", spec.Args);
            }
            if (spec.PromptFile is not null) Directory.Delete(Path.GetDirectoryName(spec.PromptFile)!, true);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Phone_rejects_an_adapter_without_a_bounded_transport()
    {
        var info = JsonNode.Parse("""{"purpose":"phone","model":{"provider":"antigravity","cli":"exact-model"}}""")!.AsObject();
        var error = Assert.Throws<InvalidOperationException>(() => Runner.AskSpec(info, ".", "Question"));
        Assert.Contains("No fallback was used", error.Message);
    }
    [Fact]
    public async Task Phone_api_envelope_omits_tools_and_rejects_a_model_tool_call()
    {
        var dir = Directory.CreateTempSubdirectory("pw-phone-api-").FullName;
        ProviderAdapters.ResetBuiltIns();
        try
        {
            var env = new Dictionary<string, string> { ["FIXTURE_KEY"] = "synthetic-provider-secret" };
            ExternalAdapters.RegisterExternalAdapters((id, adapter) =>
            {
                if (id == "api") ProviderAdapters.RegisterAdapter(id, adapter);
            }, new ExternalAdapters.Dependencies(env, _ => null,
                (_, _) => throw new InvalidOperationException("Unexpected catalog call"),
                () => new ExternalAdapters.ApiHostLaunch(Path.Combine(dir, "fake-api-host"), ["--api-agent"]), _ => { }));
            var model = JsonNode.Parse("""
                {"provider":"fixture-provider","adapter":"api","cli":"exact-api-model",
                 "policy":{"alwaysApprove":true},
                 "providerConfig":{"baseUrl":"https://example.invalid/v1","authEnv":"FIXTURE_KEY"}}
                """)!.AsObject();
            var info = new JsonObject { ["purpose"] = "phone", ["model"] = model };
            var spec = Runner.AskSpec(info, dir, "Question");
            var job = JsonNode.Parse(spec.Stdin!)!.AsObject();
            Assert.Equal("exact-api-model", spec.Model);
            Assert.True(job["advisory"]!.GetValue<bool>());
            Assert.False(job["alwaysApprove"]!.GetValue<bool>());
            Assert.DoesNotContain("synthetic-provider-secret", spec.Stdin);
            var calls = 0;
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => ApiAgent.RunAgentAsync(job,
                new ApiAgent.Dependencies
                {
                    Folder = dir, Environment = env,
                    Http = (req, _) =>
                    {
                        calls++;
                        Assert.False(req.Body.ContainsKey("tools"));
                        return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                        {
                            Content = new System.Net.Http.StringContent("""
                                {"model":"exact-api-model","choices":[{"message":{"role":"assistant","tool_calls":[
                                  {"id":"one","function":{"name":"write_file","arguments":"{\"path\":\"must-not-exist.txt\",\"content\":\"bad\"}"}}]}}]}
                                """)
                        });
                    }
                }));
            Assert.Contains("PERMISSION_DENIED", error.Message);
            Assert.Equal(1, calls);
            Assert.False(File.Exists(Path.Combine(dir, "must-not-exist.txt")));
        }
        finally { ProviderAdapters.ResetBuiltIns(); Directory.Delete(dir, true); }
    }

}
