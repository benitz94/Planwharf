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
    public async Task Found_models_can_build_and_verify_but_never_lead()
    {
        using var server = new FakeMagnitude();
        var found = await LocalModels.DiscoverAsync(LocalModels.Provider(server.Address));
        Assert.True(found["ok"]!.GetValue<bool>());
        var model = Assert.Single(ProviderModels.CatalogEntries(found)!);
        Assert.Equal(Cli, (string?)model["cli"]);
        Assert.Equal("Qwen4 35B", (string?)model["label"]);
        var roles = ModelRoles.RoleEligibility(model);
        Assert.True(roles["worker"] && roles["verifier"]);
        Assert.False(roles["orchestrator"]);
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
        Assert.Contains("magnitude serve", (string?)models[0]["unavailableReason"]);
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
}
