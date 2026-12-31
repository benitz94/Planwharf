using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Engine.Tests;

// The models of the owner's own computer served by Ollama, against a fake one that answers as Ollama does.
public class OllamaTests
{
    internal sealed class FakeOllama : IDisposable
    {
        readonly HttpListener _listener = new();
        public string Address { get; }
        public List<string> Calls { get; } = [];
        public JsonArray Installed { get; } = [];
        public long InCard = 100;
        public string? CreateError;

        public FakeOllama()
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
                    var body = await new StreamReader(call.Request.InputStream).ReadToEndAsync();
                    var (status, text) = Answer(call.Request.Url!.AbsolutePath, body.Length > 0 ? JsonNode.Parse(body)!.AsObject() : []);
                    call.Response.StatusCode = status;
                    await call.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(text));
                    call.Response.Close();
                }
            });
        }

        public void Add(string name, string more = "", string changed = "2026-12-23T18:00:00Z") =>
            Installed.Add(JsonNode.Parse($$"""{"name":"{{name}}","modified_at":"{{changed}}"{{more}}}"""));

        (int, string) Answer(string path, JsonObject body)
        {
            var model = (string?)body["model"] ?? "";
            if (path is not ("/api/tags" or "/api/show" or "/api/ps")) Calls.Add(path + " " + body.ToJsonString());
            switch (path)
            {
                case "/api/tags": return (200, new JsonObject { ["models"] = Installed.DeepClone() }.ToJsonString());
                case "/api/show":
                    var tools = model.Contains("draw") ? "\"vision\"" : "\"completion\",\"tools\"";
                    return (200, $$$"""{"capabilities":[{{{tools}}}],"model_info":{"general.architecture":"x","x.context_length":{{{(model.Contains("short") ? 8192 : 262144)}}}}}""");
                case "/api/create":
                    if (CreateError is not null) return (400, new JsonObject { ["error"] = CreateError }.ToJsonString());
                    Add(model, changed: "2026-12-23T19:00:00+01:00");
                    return (200, """{"status":"success"}""");
                case "/api/generate": return (200, """{"done":true}""");
                case "/api/ps": return (200, $$"""{"models":[{"name":"planwharf-qwen3.5:9b","size":100,"size_vram":{{InCard}},"context_length":65536}]}""");
                default: return (404, "{}");
            }
        }

        public void Dispose() => _listener.Close();
    }

    [Fact]
    public async Task The_computer_shows_what_is_loaded_and_what_does_not_fit()
    {
        using var ollama = new FakeOllama { InCard = 60 };
        Ollama.TestAddress.Value = ollama.Address;
        try
        {
            var use = await ComputerUse.ReadAsync();
            Assert.Equal([new LoadedModel("qwen3.5:9b", 100, 60)], use.Models);
            if (OperatingSystem.IsLinux() || OperatingSystem.IsWindows())
            {
                Assert.InRange(use.MemoryUsed, 1, use.MemoryTotal);
                await Task.Delay(300);
                Assert.InRange((await ComputerUse.ReadAsync()).Processor ?? -1, 0, 100);
            }
            ollama.Dispose();
            Assert.Empty((await ComputerUse.ReadAsync()).Models);
        }
        finally { Ollama.TestAddress.Value = null; }
    }

    [Fact]
    public void Graphics_cards_and_processor_times_are_read_as_they_are_reported()
    {
        Assert.Equal([new GraphicsCard("NVIDIA GeForce RTX 4080", 15100L << 20, 16376L << 20, 97, 64), new GraphicsCard("Old card", 100L << 20, 2048L << 20, -1, -1)],
            ComputerUse.ReadCards("NVIDIA GeForce RTX 4080, 15100, 16376, 97, 64\r\nOld card, 100, 2048, [N/A], [N/A]\nBroken, [N/A], [N/A], 1, 2\n\n"));
        Assert.Empty(ComputerUse.ReadCards("NVIDIA-SMI has failed because it couldn't communicate with the NVIDIA driver."));
        Assert.Equal((40L, 100L), ComputerUse.ProcessorTimes("cpu  30 0 10 50 10 0 0 0 7 0"));
    }

    static JsonObject Model(string address) => new()
    {
        ["id"] = "ollama:planwharf-qwen3.5:9b", ["providerId"] = "ollama", ["provider"] = "ollama", ["adapter"] = "claude", ["cli"] = "planwharf-qwen3.5:9b", ["label"] = "qwen3.5:9b",
        ["providerConfig"] = new JsonObject { ["baseUrl"] = address }
    };

    // Models without tools or room cannot work; the ones that run on Ollama's servers would send the project there.
    [Fact]
    public async Task Only_models_that_can_work_on_this_computer_are_offered()
    {
        using var server = new FakeOllama();
        server.Add("qwen3.5:9b");
        server.Add("planwharf-qwen3.5:9b");
        server.Add("hf.co/someone/Model:Q4");
        server.Add("draw:7b");
        server.Add("short:3b");
        server.Add("gpt-oss:20b-cloud");
        server.Add("far:1b", ""","remote_host":"https://ollama.com:443" """);
        var found = await LocalModels.DiscoverAsync(LocalModels.Provider(server.Address));
        Assert.Equal(["planwharf-qwen3.5:9b qwen3.5:9b", "planwharf-hf.co-someone-Model:Q4 hf.co/someone/Model:Q4"],
            found["models"]!.AsArray().Select(row => (string?)row!["cli"] + " " + (string?)row["label"]));
        Assert.Empty(server.Calls);
    }

    [Fact]
    public async Task Without_a_model_that_can_work_or_with_Ollama_closed_it_says_what_to_do()
    {
        var server = new FakeOllama();
        server.Add("draw:7b");
        var provider = LocalModels.Provider(server.Address);
        Assert.Contains("Download one", (string?)(await LocalModels.DiscoverAsync(provider))["reason"]);
        server.Dispose();
        Assert.Contains("does not answer", (string?)(await LocalModels.DiscoverAsync(provider))["reason"]);
        Assert.Contains("does not answer", (await LocalModels.ReadyAsync(Model(server.Address))).Problem);
    }

    // Ollama's own 4,096 tokens are not enough to build: Planwharf's copy has room, and is made once.
    [Fact]
    public async Task Before_a_step_the_model_gets_room_and_is_loaded()
    {
        using var server = new FakeOllama();
        server.Add("qwen3.5:9b");
        Assert.Equal((null, 65536), await LocalModels.ReadyAsync(Model(server.Address)));
        Assert.Equal("""/api/create {"model":"planwharf-qwen3.5:9b","from":"qwen3.5:9b","parameters":{"num_ctx":65536},"stream":false}""", server.Calls[0]);
        Assert.StartsWith("/api/generate", server.Calls[1]);
        server.Calls.Clear();
        Assert.Null((await LocalModels.ReadyAsync(Model(server.Address))).Problem);
        Assert.DoesNotContain(server.Calls, call => call.StartsWith("/api/create"));
        // A newer download of the model: the copy is made again.
        server.Installed[0]!["modified_at"] = "2026-12-24T10:00:00Z";
        await LocalModels.ReadyAsync(Model(server.Address));
        Assert.Contains(server.Calls, call => call.StartsWith("/api/create"));
    }

    // Owner, 23 December 2026: a model that ran over into the computer's memory filled it, and Planwharf was closed.
    [Fact]
    public async Task A_model_that_does_not_fit_in_the_graphics_card_is_unloaded_and_not_used()
    {
        using var server = new FakeOllama { InCard = 60 };
        server.Add("qwen3.5:9b");
        Assert.Contains("does not fit", (await LocalModels.ReadyAsync(Model(server.Address))).Problem);
        Assert.Contains("\"keep_alive\":0", server.Calls[^1]);
    }

    [Fact]
    public async Task A_removed_model_and_a_refusal_are_said_in_Ollamas_words()
    {
        using var server = new FakeOllama { CreateError = "disk is full" };
        Assert.Contains("no longer has", (await LocalModels.ReadyAsync(Model(server.Address))).Problem);
        server.Add("qwen3.5:9b");
        Assert.Contains("disk is full", (await LocalModels.ReadyAsync(Model(server.Address))).Problem);
    }

    [Fact]
    public void The_worker_talks_only_to_Ollama_on_this_computer_and_has_no_quota()
    {
        var env = new Dictionary<string, string>();
        LocalModels.Apply(env, Model(Ollama.DefaultAddress), 65536);
        Assert.Equal("http://127.0.0.1:11434", env["ANTHROPIC_BASE_URL"]);
        Assert.Equal("planwharf-qwen3.5:9b", env["ANTHROPIC_MODEL"]);
        Assert.Equal("", env["ANTHROPIC_API_KEY"]);
        Assert.True(LocalModels.Is(Model(Ollama.DefaultAddress)));
        Assert.Null(ModelRouting.ModelRouteError(Model(Ollama.DefaultAddress)));
        Assert.False(LocalModels.MayTakeOver(Model(Ollama.DefaultAddress)));
        var made = ProviderConnections.Connection(new JsonObject { ["id"] = "ollama", ["label"] = "Ollama", ["adapter"] = "local", ["baseUrl"] = Ollama.DefaultAddress });
        Assert.Equal("ollama claude Local", (string?)made["id"] + " " + (string?)made["adapter"] + " " + (string?)made["label"]);
        Assert.Throws<InvalidOperationException>(() => ProviderConnections.Connection(new JsonObject { ["id"] = "ollama", ["label"] = "Ollama", ["adapter"] = "local", ["baseUrl"] = "https://ollama.com" }));
    }
}
