using System.Text.Json.Nodes;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

// The engine seam: PlanwharfApi keeps every helper's path, body, status handling and return type,
// now sending through an IEngineConnection instead of its own HttpClient. These tests use a fake
// connection that records what the facade sent and returns a scripted reply, so the facade's
// contract is checked without a real server. EngineFactory's preference and no-fallback rule too.
public sealed class EngineConnectionTests
{
    // Records every request and answers with a scripted reply.
    sealed class FakeConnection : IEngineConnection
    {
        public readonly List<(string Method, string Path, string? Body)> Calls = new();
        public Func<string, string, string?, EngineReply> Reply = (_, _, _) => new EngineReply(200, "{}");
        public int Starts;
        public bool Disposed;

        public Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default) { Starts++; return Task.CompletedTask; }

        public Task<EngineReply> SendAsync(string method, string path, string? jsonBody, CancellationToken ct = default)
        {
            Calls.Add((method, path, jsonBody));
            return Task.FromResult(Reply(method, path, jsonBody));
        }

        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }

    [Fact]
    public void Facade_sends_the_same_paths_and_bodies()
    {
        var fake = new FakeConnection();
        var api = new PlanwharfApi(fake);

        _ = api.SnapshotAsync(readOnly: false);
        _ = api.SnapshotAsync(readOnly: true, team: "p1");
        _ = api.SetChatModeAsync("p1", "talk");
        _ = api.StopAsync("p1");
        _ = api.AskAsync("p1", "hi");

        Assert.Equal(("GET", "/api/orchestrator?x=1", (string?)null), fake.Calls[0]);
        Assert.Equal(("GET", "/api/orchestrator?readOnly=1&team=p1", (string?)null), fake.Calls[1]);
        Assert.Equal(("POST", "/api/orchestrator/chat-mode", "{\"projectId\":\"p1\",\"mode\":\"talk\"}"), fake.Calls[2]);
        Assert.Equal(("POST", "/api/orchestrator/stop", "{\"projectId\":\"p1\"}"), fake.Calls[3]);
        Assert.Equal(("POST", "/api/orchestrator/ask", "{\"projectId\":\"p1\",\"question\":\"hi\"}"), fake.Calls[4]);
    }

    [Fact]
    public async Task Resume_returns_the_409_confirmation_instead_of_throwing()
    {
        var fake = new FakeConnection
        {
            Reply = (_, _, body) => JsonNode.Parse(body!)?["confirmChanges"]?.GetValue<bool>() == true
                ? new EngineReply(200, "{\"projects\":[]}")
                : new EngineReply(409, "{\"ok\":false,\"requiresConfirmation\":true,\"diff\":{\"changes\":[\"HEAD changed from a to b\"]}}")
        };
        var api = new PlanwharfApi(fake);

        var asked = await api.ResumeOrAskAsync("p1", confirmChanges: false);
        Assert.True(asked?["requiresConfirmation"]?.GetValue<bool>());
        Assert.Equal("HEAD changed from a to b", asked?["diff"]?["changes"]?[0]?.GetValue<string>());

        var resumed = await api.ResumeOrAskAsync("p1", confirmChanges: true);
        Assert.NotNull(resumed?["projects"]);

        Assert.Equal("{\"projectId\":\"p1\"}", fake.Calls[0].Body);
        Assert.Equal("{\"projectId\":\"p1\",\"confirmChanges\":true}", fake.Calls[1].Body);
    }

    [Fact]
    public async Task Resume_still_throws_a_real_error()
    {
        var fake = new FakeConnection { Reply = (_, _, _) => new EngineReply(500, "{\"error\":\"boom\"}") };
        var api = new PlanwharfApi(fake);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => api.ResumeOrAskAsync("p1", false));
        Assert.Equal("boom", error.Message);
    }

    [Fact]
    public async Task Export_returns_raw_text_and_never_parses_it()
    {
        var fake = new FakeConnection { Reply = (_, _, _) => new EngineReply(200, "RAW-NOT-JSON-{broken") };
        var api = new PlanwharfApi(fake);
        var text = await api.ExportProjectAsync("p1");
        Assert.Equal("RAW-NOT-JSON-{broken", text);
        Assert.Equal(("GET", "/api/project-export?projectId=p1", (string?)null), fake.Calls[0]);
    }

    [Fact]
    public async Task Export_throws_on_a_non_success_status()
    {
        var fake = new FakeConnection { Reply = (_, _, _) => new EngineReply(404, "") };
        var api = new PlanwharfApi(fake);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => api.ExportProjectAsync("p1"));
        Assert.Equal("Request failed (404).", error.Message);
    }

    [Fact]
    public async Task Post_error_text_falls_back_error_then_reason_then_status()
    {
        var api1 = new PlanwharfApi(new FakeConnection { Reply = (_, _, _) => new EngineReply(400, "{\"error\":\"first\",\"reason\":\"second\"}") });
        Assert.Equal("first", (await Assert.ThrowsAsync<InvalidOperationException>(() => api1.StopAsync("p1"))).Message);

        var api2 = new PlanwharfApi(new FakeConnection { Reply = (_, _, _) => new EngineReply(400, "{\"reason\":\"second\"}") });
        Assert.Equal("second", (await Assert.ThrowsAsync<InvalidOperationException>(() => api2.StopAsync("p1"))).Message);

        var api3 = new PlanwharfApi(new FakeConnection { Reply = (_, _, _) => new EngineReply(503, "{}") });
        Assert.Equal("Request failed (503).", (await Assert.ThrowsAsync<InvalidOperationException>(() => api3.StopAsync("p1"))).Message);
    }

    [Fact]
    public async Task Get_error_surfaces_the_status_like_the_old_transport()
    {
        // GetStringAsync used to throw on a non-success status with the number in the message; a GET
        // keeps that, surfacing the status (the pull-request panel shows it) rather than body text.
        var api = new PlanwharfApi(new FakeConnection { Reply = (_, _, _) => new EngineReply(500, "{\"error\":\"unavailable\"}") });
        Assert.Equal("Request failed (500).", (await Assert.ThrowsAsync<InvalidOperationException>(() => api.SettingsAsync())).Message);

        var api2 = new PlanwharfApi(new FakeConnection { Reply = (_, _, _) => new EngineReply(502, "") });
        Assert.Equal("Request failed (502).", (await Assert.ThrowsAsync<InvalidOperationException>(() => api2.SettingsAsync())).Message);
    }

    [Fact]
    public async Task Empty_body_returns_null()
    {
        var api = new PlanwharfApi(new FakeConnection { Reply = (_, _, _) => new EngineReply(200, "") });
        Assert.Null(await api.StopAsync("p1"));

        var api2 = new PlanwharfApi(new FakeConnection { Reply = (_, _, _) => new EngineReply(200, "   ") });
        Assert.Null(await api2.StopAsync("p1"));
    }

    [Fact]
    public async Task Get_success_returns_the_parsed_json()
    {
        var api = new PlanwharfApi(new FakeConnection { Reply = (_, _, _) => new EngineReply(200, "{\"version\":\"7\"}") });
        var settings = await api.SettingsAsync();
        Assert.Equal("7", settings["version"]?.GetValue<string>());
    }

    [Theory]
    [InlineData("csharp", EngineFactory.CSharp)]
    [InlineData("CSharp", EngineFactory.CSharp)]
    [InlineData("  csharp  ", EngineFactory.CSharp)]
    [InlineData("node", EngineFactory.Node)]
    [InlineData("", EngineFactory.Node)]
    [InlineData(null, EngineFactory.Node)]
    [InlineData("python", EngineFactory.Node)]
    public void Factory_normalises_the_preference(string? preference, string expected) =>
        Assert.Equal(expected, EngineFactory.Normalize(preference));

    [Fact]
    public void Factory_creates_node_for_a_missing_or_invalid_preference()
    {
        var folder = Path.Combine(Path.GetTempPath(), "pw-engine-" + Guid.NewGuid().ToString("N"));
        Assert.IsType<NodeEngineConnection>(EngineFactory.Create(null, folder));
        Assert.IsType<NodeEngineConnection>(EngineFactory.Create("", folder));
        Assert.IsType<NodeEngineConnection>(EngineFactory.Create("whatever", folder));
    }

    [Fact]
    public void Factory_uses_the_wired_csharp_side_for_csharp()
    {
        var previous = EngineFactory.CSharpConnectionFactory;
        try
        {
            var built = new FakeConnection();
            string? seenFolder = null;
            var folder = Path.Combine(Path.GetTempPath(), "pw-engine-" + Guid.NewGuid().ToString("N"));
            EngineFactory.CSharpConnectionFactory = f => { seenFolder = f; return built; };

            var connection = EngineFactory.Create("csharp", folder);

            Assert.Same(built, connection);
            Assert.Equal(Path.GetFullPath(folder), seenFolder);
        }
        finally { EngineFactory.CSharpConnectionFactory = previous; }
    }

    [Fact]
    public void Factory_throws_for_csharp_when_it_is_not_wired_and_never_falls_back_to_node()
    {
        var previous = EngineFactory.CSharpConnectionFactory;
        try
        {
            EngineFactory.CSharpConnectionFactory = null;
            var folder = Path.Combine(Path.GetTempPath(), "pw-engine-" + Guid.NewGuid().ToString("N"));
            Assert.Throws<InvalidOperationException>(() => EngineFactory.Create("csharp", folder));
        }
        finally { EngineFactory.CSharpConnectionFactory = previous; }
    }

    [Fact]
    public async Task Factory_does_not_swallow_a_csharp_start_failure()
    {
        var previous = EngineFactory.CSharpConnectionFactory;
        try
        {
            EngineFactory.CSharpConnectionFactory = _ => new FailingStartConnection();
            var folder = Path.Combine(Path.GetTempPath(), "pw-engine-" + Guid.NewGuid().ToString("N"));

            var connection = EngineFactory.Create("csharp", folder);

            // The selected C# side is returned, not a silent Node fallback, and its start failure surfaces.
            Assert.IsType<FailingStartConnection>(connection);
            await Assert.ThrowsAsync<InvalidOperationException>(() => connection.StartAsync("v0.0.1", TimeSpan.FromSeconds(1)));
        }
        finally { EngineFactory.CSharpConnectionFactory = previous; }
    }

    sealed class FailingStartConnection : IEngineConnection
    {
        public Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default) =>
            throw new InvalidOperationException("C# engine could not start");
        public Task<EngineReply> SendAsync(string method, string path, string? jsonBody, CancellationToken ct = default) =>
            throw new InvalidOperationException("not started");
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
