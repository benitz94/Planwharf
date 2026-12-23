using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

// Owner's computer, 23 December 2026: Planwharf used more than half a processor core with nobody at work.
public sealed class QuietReadsTests
{
    sealed class CountingEngine(JsonNode state) : IEngineConnection
    {
        public readonly List<string> Reads = [];
        public Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default) => Task.CompletedTask;
        public Task<EngineReply> SendAsync(string method, string path, string? body, CancellationToken ct = default)
        {
            if (!path.StartsWith("/api/orchestrator?", StringComparison.Ordinal)) return Task.FromResult(new EngineReply(200, "{}"));
            Reads.Add(path);
            return Task.FromResult(new EngineReply(200, state.ToJsonString()));
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [AvaloniaTheory]
    [InlineData("quiet", 2)]
    [InlineData("crew at work", 10)]
    [InlineData("crew mode on", 10)]
    [InlineData("other project at work", 10)]
    [InlineData("lead answering", 10)]
    [InlineData("models checked", 10)]
    public async Task With_nobody_at_work_the_state_is_read_less_often(string what, int expected)
    {
        var state = what is "crew at work" or "other project at work" ? SampleState.Working() : SampleState.Finished();
        if (what == "crew mode on") state["autonomy"] = new JsonObject { ["weather"] = new JsonObject { ["enabled"] = true, ["running"] = true } };
        // The project at work is not the first one, which is the one open.
        if (what == "other project at work") { var first = state["projects"]![0]!; state["projects"]!.AsArray().RemoveAt(0); state["projects"]!.AsArray().Add(first); }
        if (what == "lead answering") state["thinkingByProject"] = new JsonObject { ["notes"] = new JsonObject { ["draft"] = "Well" } };
        if (what == "models checked") state["modelsChecking"] = true;
        var engine = new CountingEngine(state);
        var window = new MainWindow("v0.0.1") { Width = 1200, Height = 800 };
        window.Show();
        try
        {
            window.Connect(new PlanwharfApi(engine));
            Dispatcher.UIThread.RunJobs();
            engine.Reads.Clear();
            for (var i = 0; i < 10; i++) { await window.TimedReadAsync(); Dispatcher.UIThread.RunJobs(); }
            Assert.Equal(expected, engine.Reads.Count);
            // The readings that move the work on are as many as before.
            Assert.Equal(2, engine.Reads.Count(path => !path.Contains("readOnly")));
        }
        finally { window.Close(); }
    }
}
