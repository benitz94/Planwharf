using System.Text.Json.Nodes;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public sealed partial class EngineComparisonTests
{
    [Fact]
    public async Task Screen_setup_waits_for_model_discovery_before_comparing_repository()
    {
        var (nd, cd, nr, cr) = CreatePair("controlled-discovery");
        SeedTwoProjectNotebook(nd, nr, cd, cr);
        var app = ComparisonFixture.CreateApp(_root, readAccounts: true);
        var node = Track(ComparisonFixture.Node(nd, app));
        var csharp = Track(ComparisonFixture.CSharp(cd, app));
        var discoveryPending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDiscovery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Account synchronization precedes discovery. Hold this boundary so all fixture
        // providers are still undiscovered, then let their normal synchronous fakes run.
        csharp.ReadAccount = async _ =>
        {
            discoveryPending.TrySetResult();
            await releaseDiscovery.Task;
            return Planwharf.Engine.ProviderAccounts.UnknownAccount();
        };

        try
        {
            await Task.WhenAll(node.StartAsync("v9.9.9", TimeSpan.FromSeconds(60)),
                csharp.StartAsync("v9.9.9", TimeSpan.FromSeconds(60)));
            await discoveryPending.Task.WaitAsync(TimeSpan.FromSeconds(10));
            // Settle only Node: C# stays at the exact startup boundary that raced on Linux.
            var ready = await node.SendAsync("GET", "/api/orchestrator?x=1&team=alpha", null);
            Assert.Equal(200, ready.StatusCode);
            Assert.False(JsonNode.Parse(ready.Body)!["modelsChecking"]!.GetValue<bool>());
            Assert.True(csharp.ModelsChecking);

            const string repository = "/api/repository?projectId=alpha&refresh=1";
            var nReply = await node.SendAsync("GET", repository, null);
            var cReply = await csharp.SendAsync("GET", repository, null);
            Assert.Equal(200, nReply.StatusCode);
            Assert.Equal(200, cReply.StatusCode);
            var nModels = ModelIds(nReply);
            var cModels = ModelIds(cReply);
            Assert.Equal(19, nModels.Length);
            Assert.Equal(15, cModels.Length);
            Assert.Empty(cModels.Except(nModels));
            Assert.Equal(new[]
            {
                "antigravity:fixture-discovered", "claude:fixture-discovered",
                "codex:fixture-discovered", "grok:fixture-discovered"
            }, nModels.Except(cModels).Order(StringComparer.Ordinal));

            // Release discovery only when setup requests the route that waits for it. With the
            // previous setup, repository comparison runs first and deterministically sees 19 vs 15.
            var controlled = new DiscoveryCompletionConnection(csharp, releaseDiscovery);
            await PrepareScreenPair(node, controlled, new(nd, nr), new(cd, cr));
            Assert.False(csharp.ModelsChecking);
            Assert.Equal(nModels, ModelIds(await csharp.SendAsync("GET", repository, null)));
        }
        finally
        {
            releaseDiscovery.TrySetResult();
            await csharp.WaitStartupAsync(true, true);
        }
    }

    static string[] ModelIds(EngineReply reply) => JsonNode.Parse(reply.Body)!["snapshot"]!["models"]!
        .AsArray().Select(model => model!["id"]!.GetValue<string>()).Order(StringComparer.Ordinal).ToArray();

    sealed class DiscoveryCompletionConnection(CSharpEngineConnection inner, TaskCompletionSource release) : IEngineConnection
    {
        public Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default)
            => inner.StartAsync(version, timeout, ct);

        public Task<EngineReply> SendAsync(string method, string path, string? jsonBody, CancellationToken ct = default)
        {
            var reply = inner.SendAsync(method, path, jsonBody, ct);
            if (method == "GET" && path == "/api/orchestrator?x=1&team=alpha")
            {
                Assert.True(inner.ModelsChecking);
                Assert.False(reply.IsCompleted);
                release.TrySetResult();
            }
            return reply;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
