using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace Planwharf.Engine.Tests;

// The models of the owner's own computer, against a fake Magnitude.
public class LocalModelsTests
{
    const string Cli = "local:qwen4-35b-a3b-q4_k_m:7a4c23ce37d6";

    sealed class FakeMagnitude : IDisposable
    {
        readonly HttpListener _listener = new();
        public string Address { get; }
        public string Body { get; set; } = Models(65536);
        public static string Models(int context) => $$$"""{"object":"list","data":[{"id":"{{{Cli}}}","name":"Qwen4 35B","context_length":262144,"top_provider":{"context_length":{{{context}}}}}]}""";
        public FakeMagnitude()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            Address = "http://127.0.0.1:" + ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            _listener.Prefixes.Add(Address + "/");
            _listener.Start();
            _ = Task.Run(async () =>
            {
                while (_listener.IsListening)
                {
                    HttpListenerContext call;
                    try { call = await _listener.GetContextAsync(); } catch { return; }
                    var found = call.Request.Url!.AbsolutePath == "/inference/v1/models";
                    call.Response.StatusCode = found ? 200 : 404;
                    if (found) await call.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(Body));
                    call.Response.Close();
                }
            });
        }
        public void Dispose() => _listener.Close();
    }

    static JsonObject Model(string address = LocalModels.DefaultAddress) => new()
    {
        ["id"] = "local:" + Cli, ["providerId"] = "local", ["provider"] = "local", ["adapter"] = "claude", ["cli"] = Cli, ["label"] = "Qwen4 35B",
        ["providerConfig"] = new JsonObject { ["baseUrl"] = address }, ["policy"] = new JsonObject { ["alwaysApprove"] = true }
    };

    [Theory]
    [InlineData("https://api.example.com")]
    [InlineData("http://192.168.1.20:10100")]
    [InlineData("http://user:pass@127.0.0.1:10100")]
    [InlineData("http://127.0.0.1:10100/other")]
    [InlineData("not an address")]
    public void Only_this_computer_is_accepted(string address) =>
        Assert.Throws<InvalidOperationException>(() => LocalModels.CheckedAddress(address));

    [Fact]
    public async Task An_empty_list_is_a_server_not_ready_yet_and_not_models_that_are_gone()
    {
        using var server = new FakeMagnitude { Body = """{"object":"list","data":[]}""" };
        var found = await LocalModels.DiscoverAsync(new JsonObject { ["baseUrl"] = server.Address });
        Assert.False(found["ok"]!.GetValue<bool>());
        Assert.True(found["offline"]!.GetValue<bool>());
        Assert.Contains("not ready yet", found["reason"]!.GetValue<string>());
    }

    [Fact]
    public void The_connection_needs_no_model_list_and_keeps_its_own_ID()
    {
        var provider = ProviderConnections.Connection(JsonNode.Parse("""{"id":"local","label":"Local","adapter":"local","baseUrl":"http://127.0.0.1:10100/"}"""));
        Assert.Equal("claude", (string?)provider["adapter"]);
        Assert.Equal("http://127.0.0.1:10100", (string?)provider["baseUrl"]);
        Assert.True(LocalModels.Is(provider));
        Assert.False(provider["policy"]!["alwaysApprove"]!.GetValue<bool>());
        Assert.Throws<InvalidOperationException>(() => ProviderConnections.Connection(JsonNode.Parse("""{"id":"other","label":"Local","adapter":"local"}""")));
        Assert.Throws<InvalidOperationException>(() => ProviderConnections.Connection(JsonNode.Parse("""{"id":"local","label":"X","adapter":"api","baseUrl":"https://api.example.com","modelIds":["m"],"toolsEnabled":true}""")));
    }

    [Fact]
    public async Task Found_models_can_take_every_role()
    {
        using var server = new FakeMagnitude();
        var found = await LocalModels.DiscoverAsync(LocalModels.Provider(server.Address));
        Assert.True(found["ok"]!.GetValue<bool>());
        var model = Assert.Single(ProviderModels.CatalogEntries(found)!);
        Assert.Equal(Cli, (string?)model["cli"]);
        Assert.Equal("Qwen4 35B", (string?)model["label"]);
        var roles = ModelRoles.RoleEligibility(model);
        Assert.True(roles["worker"] && roles["verifier"] && roles["orchestrator"]);
    }

    [Fact]
    public async Task A_model_saved_as_unable_to_lead_can_lead_after_the_next_look()
    {
        using var server = new FakeMagnitude();
        var saved = Model(server.Address);
        saved["orchestratorEligible"] = false;
        saved["capabilities"] = new JsonObject { ["canOrchestrate"] = false };
        var models = new List<JsonObject> { saved };
        var catalog = ProviderModels.CreateProviderModels(models, new ProviderModels.ProviderModelsOptions { Providers = [LocalModels.Provider(server.Address)], Discover = provider => LocalModels.DiscoverAsync(provider!) });
        await catalog.RefreshAsync(true);
        Assert.True(ModelRoles.RoleEligibility(Assert.Single(models))["orchestrator"]);
    }

    // When the lead is out of quota, a local model takes over only with the Lead role.
    [Theory]
    [InlineData(false, null)]
    [InlineData(true, "local:" + Cli)]
    public void A_local_model_takes_over_as_lead_only_when_the_owner_gave_it_the_role(bool role, string? next)
    {
        var local = Model();
        local["enabled"] = true; local["available"] = true; local["orchestratorEligible"] = true; local["quotaPoolId"] = "Local";
        var company = JsonNode.Parse("""{"id":"gpt","providerId":"codex","provider":"codex","adapter":"codex","cli":"gpt-5.5","enabled":true,"available":true,"orchestratorEligible":true,"quotaPoolId":"ChatGPT"}""");
        var store = new JsonObject
        {
            ["orchestratorId"] = "gpt",
            ["modelRoles"] = new JsonObject { ["gpt"] = new JsonObject { ["orchestrator"] = true }, ["local:" + Cli] = new JsonObject { ["orchestrator"] = role, ["worker"] = true } }
        };
        var context = new TeamRosterContext
        {
            Store = store, Models = new JsonArray(company, local), ProviderDefinitions = new JsonArray(),
            PlansLive = new JsonArray(JsonNode.Parse("""{"id":"ChatGPT","readable":true,"leftPct":0,"exhausted":true}""")), Now = () => "2026-12-22T10:00:00.000Z"
        };
        Assert.Equal(next, (string?)OrchestratorTeamModels.SelectLead(context)?["id"]);
    }

    [Fact]
    public async Task A_local_lead_is_asked_on_this_computer_and_says_when_the_server_is_off()
    {
        var server = new FakeMagnitude();
        var info = new JsonObject { ["question"] = "Hello", ["model"] = Model(server.Address) };
        System.Diagnostics.ProcessStartInfo? seen = null;
        await Runner.AskOrchestratorAsync(info, processRunner: start => { seen = start; throw new InvalidOperationException("stop here"); });
        Assert.Equal(server.Address + "/inference/anthropic", seen!.Environment["ANTHROPIC_BASE_URL"]);
        Assert.Equal("65536", seen.Environment["CLAUDE_CODE_MAX_CONTEXT_TOKENS"]);

        server.Dispose();
        seen = null;
        var off = await Runner.AskOrchestratorAsync(info, processRunner: start => { seen = start; throw new InvalidOperationException("stop here"); });
        Assert.Null(seen);
        Assert.Contains("Turn them on in Team", off.Answer);
    }

    [Fact]
    public async Task A_server_that_is_off_makes_its_models_unavailable_and_says_what_to_start()
    {
        var server = new FakeMagnitude();
        var providers = new List<JsonObject> { LocalModels.Provider(server.Address) };
        var models = new List<JsonObject>();
        var catalog = ProviderModels.CreateProviderModels(models, new ProviderModels.ProviderModelsOptions { Providers = providers, Discover = provider => LocalModels.DiscoverAsync(provider!) });
        await catalog.RefreshAsync(true);
        Assert.True(Assert.Single(models)["available"]!.GetValue<bool>());
        Assert.False(models[0]["enabled"]!.GetValue<bool>());

        server.Dispose();
        await catalog.RefreshAsync(true);
        Assert.False(models[0]["available"]!.GetValue<bool>());
        Assert.Contains("Turn them on in Team", (string?)models[0]["unavailableReason"]);
    }

    [Fact]
    public async Task Before_a_step_the_server_the_model_and_its_context_are_checked()
    {
        using var server = new FakeMagnitude();
        Assert.Equal((null, 65536), await LocalModels.ReadyAsync(Model(server.Address)));

        server.Body = FakeMagnitude.Models(32768);
        Assert.Contains($"magnitude models context {Cli} 65536", (await LocalModels.ReadyAsync(Model(server.Address))).Problem);

        server.Body = """{"data":[]}""";
        Assert.Contains("no longer has the model", (await LocalModels.ReadyAsync(Model(server.Address))).Problem);
    }

    [Fact]
    public void The_worker_talks_only_to_the_local_server()
    {
        var env = new Dictionary<string, string> { ["ANTHROPIC_API_KEY"] = "synthetic", ["CLAUDE_CODE_OAUTH_TOKEN"] = "synthetic", ["ANTHROPIC_BASE_URL"] = "https://api.example.com" };
        LocalModels.Apply(env, Model(), 65536);
        Assert.Equal("http://127.0.0.1:10100/inference/anthropic", env["ANTHROPIC_BASE_URL"]);
        Assert.Equal("", env["ANTHROPIC_API_KEY"]);
        Assert.Equal("", env["CLAUDE_CODE_OAUTH_TOKEN"]);
        Assert.Equal(Cli, env["ANTHROPIC_DEFAULT_HAIKU_MODEL"]);
        Assert.Equal("65536", env["CLAUDE_CODE_MAX_CONTEXT_TOKENS"]);
        Assert.Contains("local-claude", env["CLAUDE_CONFIG_DIR"]);
    }

    [Fact]
    public void The_exact_local_model_ID_is_accepted_by_the_Claude_adapter()
    {
        Assert.Null(ModelRouting.ModelRouteError(Model()));
        var spec = ProviderRuntime.LaunchSpec(Model(), Path.GetTempPath(), "work");
        Assert.Equal(Cli, spec.Args[spec.Args.ToList().IndexOf("--model") + 1]);
        var company = Model();
        company["providerId"] = "claude"; company["provider"] = "claude";
        Assert.NotNull(ModelRouting.ModelRouteError(company));
    }

    static JsonArray Builders(string localTier) => (JsonArray)JsonNode.Parse("""
        [{"id":"astra","provider":"codex","tier":"premium","left":90},{"id":"sonnet","provider":"claude","tier":"default","left":90},
         {"id":"haiku","provider":"claude","tier":"light","left":90},{"id":"qwen","provider":"local","tier":"TIER"}]
        """.Replace("TIER", localTier))!;

    static string[] Given(string localTier, params (string Size, string Model)[] parts)
    {
        var builders = Builders(localTier);
        var asked = new JsonArray(parts.Select((part, i) => (JsonNode)new JsonObject { ["title"] = "p" + i, ["size"] = part.Size, ["model"] = part.Model }).ToArray());
        var weighed = Autonomy.FitWeights(asked, builders);
        return Autonomy.SpreadParts((JsonArray)weighed["parts"]!, builders)["parts"]!.AsArray().Select(part => (string)part!["model"]!).ToArray();
    }

    // "L+" is a light part done well, "N-" a normal one the check had to fix.
    [Theory]
    [InlineData("", "light", true)]
    [InlineData("L+ L+", "light", true)]
    [InlineData("L+ L+ L+", "default", true)]
    [InlineData("L+ L+ L+ N+ N+ N+", "premium", true)]
    [InlineData("L+ L+ L+ L+ L+ L+", "default", true)]
    [InlineData("L+ L+ L+ N- N-", "light", true)]
    [InlineData("L+ L+ L+ N- N- L+ L+ L+", "light", true)]
    [InlineData("L+ L+ L+ N- N- L+ L+ L+ L+ L+ L+", "default", true)]
    [InlineData("L- L-", "light", false)]
    [InlineData("L- L- L+ L+ L+ L+ L+ L+", "light", true)]
    [InlineData("H- H- H-", "light", true)]
    public void It_learns_from_its_own_results_what_to_give_it(string history, string tier, bool first)
    {
        var rows = history.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(step => StepOutcomes.StepOutcomeRecord(new JsonObject
        {
            ["model"] = "local:q", ["role"] = "Build", ["size"] = step[0] switch { 'L' => "light", 'H' => "heavy", _ => "normal" }, ["accepted"] = step[1] == '+'
        })!).ToList();
        // Nothing of this counts: another model, a check, a change of model.
        rows.Add(StepOutcomes.StepOutcomeRecord(new JsonObject { ["model"] = "local:other", ["role"] = "Build", ["size"] = "light", ["accepted"] = false })!);
        rows.Add(StepOutcomes.StepOutcomeRecord(new JsonObject { ["model"] = "local:q", ["role"] = "Verify", ["size"] = "light", ["accepted"] = false })!);
        rows.Add(StepOutcomes.StepOutcomeRecord(new JsonObject { ["model"] = "local:q", ["role"] = "Build", ["size"] = "light", ["switch"] = true })!);
        Assert.Equal((tier, first), LocalModels.Learned(rows, "local:q"));
    }

    [Fact]
    public void A_fix_in_another_models_part_is_not_its_mistake()
    {
        var row = StepOutcomes.StepOutcomeRecord(new JsonObject { ["model"] = "local:q", ["role"] = "Build", ["size"] = "light", ["accepted"] = false, ["fixed"] = 2, ["ownFixed"] = 0 })!;
        Assert.Equal("default", LocalModels.Learned([row, row, row], "local:q").Tier);
    }

    [Fact]
    public void One_that_fails_small_parts_no_longer_builds_first()
    {
        var builders = Builders("light");
        builders[3]!["first"] = false;
        var parts = new JsonArray(new JsonObject { ["title"] = "p", ["size"] = "light", ["model"] = "haiku" });
        Assert.Equal("haiku", (string?)Autonomy.FitWeights(parts, builders)["parts"]![0]!["model"]);
    }

    // Free work first: every small part goes to the local model, and the harder ones stay with the companies.
    [Fact]
    public void A_light_local_model_takes_every_light_part_and_nothing_harder() =>
        Assert.Equal(["qwen", "qwen", "qwen", "sonnet", "astra"], Given("light", ("light", "haiku"), ("light", "astra"), ("light", "qwen"), ("normal", "sonnet"), ("heavy", "astra")));

    [Fact]
    public void A_local_model_that_earned_more_takes_the_harder_parts_too() =>
        Assert.Equal(["qwen", "qwen", "astra"], Given("default", ("light", "haiku"), ("normal", "sonnet"), ("heavy", "astra")));

    [Fact]
    public void The_load_is_never_spread_onto_a_local_model_that_is_too_light() =>
        Assert.DoesNotContain("qwen", Given("light", ("normal", "sonnet"), ("normal", "sonnet"), ("normal", "sonnet"), ("normal", "sonnet")));

    [Fact]
    public void A_local_model_counts_as_light_and_the_lead_is_told_it_is_free()
    {
        Assert.Equal(2, OrchestratorTeamModels.LeadTier(Model()));
        string Prompt(JsonArray builders) => Autonomy.SplitPrompt(new JsonObject { ["name"] = "p", ["goal"] = "g", ["builders"] = builders, ["verifiers"] = new JsonArray() });
        Assert.Contains("qwen (, provider local, light, on this computer: no quota used)", Prompt(Builders("light")));
        Assert.Contains("costs nothing", Prompt(Builders("light")));
        Assert.DoesNotContain("costs nothing", Prompt(new JsonArray(Builders("light")[0]!.DeepClone())));
    }
}
