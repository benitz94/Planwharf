using System.Text.Json.Nodes;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public sealed partial class EngineComparisonTests
{
    static string DataOf(IEngineConnection engine) => engine is CSharpEngineConnection c ? c.DataFolder : ((NodeEngineConnection)engine).DataFolder;
    static void Signal(IEngineConnection engine, string name) => File.WriteAllText(Path.Combine(DataOf(engine), name), "fixture");
    static async Task WaitForFile(IEngineConnection engine, string name)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!File.Exists(Path.Combine(DataOf(engine), name))) await Task.Delay(10, deadline.Token);
    }
    static string Note(string text) => new JsonObject { ["projectId"] = "alpha", ["action"] = "add", ["text"] = text }.ToJsonString();
    static string[] SavedNotes(IEngineConnection engine) => JsonNode.Parse(File.ReadAllText(Path.Combine(DataOf(engine), "plan.json")))!
        ["projects"]![0]!["home"]!["notes"]!.AsArray().Select(note => note!["text"]!.GetValue<string>()).ToArray();

    [Fact]
    public async Task Queued_mutations_are_fifo_and_failed_writes_leave_disk_intact_then_recover()
    {
        var pair = await StartScreenPair("queue");
        var engines = new IEngineConnection[] { pair.Node, pair.CSharp };
        foreach (var engine in engines) Signal(engine, "hold-save");
        var first = engines.Select(engine => engine.SendAsync("POST", "/api/notes", Note("first"))).ToArray();
        await Task.WhenAll(engines.Select(engine => WaitForFile(engine, "save-entered")));
        var second = engines.Select(engine => engine.SendAsync("POST", "/api/notes", Note("second"))).ToArray();
        Assert.All(second, task => Assert.False(task.IsCompleted));
        foreach (var engine in engines) Signal(engine, "release-save");
        await Task.WhenAll(first.Concat(second));
        AssertRepliesMatch(await first[0], await first[1], pair.N, pair.C, "first queued note");
        AssertRepliesMatch(await second[0], await second[1], pair.N, pair.C, "second queued note");
        foreach (var engine in engines) Assert.Equal(["first", "second"], SavedNotes(engine));
        var before = engines.Select(engine => File.ReadAllBytes(Path.Combine(DataOf(engine), "plan.json"))).ToArray();
        foreach (var engine in engines) Signal(engine, "fail-save");
        var (failed, _) = await pair.Call("POST", "/api/notes", Note("must not persist"));
        Assert.Equal(500, failed.StatusCode);
        for (var i = 0; i < engines.Length; i++)
        {
            Assert.Equal(before[i], File.ReadAllBytes(Path.Combine(DataOf(engines[i]), "plan.json")));
            Assert.Empty(Directory.GetFiles(DataOf(engines[i]), "*.tmp"));
            File.Delete(Path.Combine(DataOf(engines[i]), "fail-save"));
        }
        await pair.Call("POST", "/api/notes", Note("recovered"));
        foreach (var engine in engines) Assert.Equal(["first", "second", "recovered"], SavedNotes(engine));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancellation_and_shutdown_drain_an_accepted_mutation(bool shutdown)
    {
        var pair = await StartScreenPair(shutdown ? "shutdown" : "cancel");
        var engines = new IEngineConnection[] { pair.Node, pair.CSharp };
        using var cancel = new CancellationTokenSource();
        foreach (var engine in engines) Signal(engine, "hold-save");
        var writes = engines.Select(engine => engine.SendAsync("POST", "/api/notes", Note("accepted"), cancel.Token)).ToArray();
        await Task.WhenAll(engines.Select(engine => WaitForFile(engine, "save-entered")));
        Task[] disposing = [];
        if (shutdown)
        {
            disposing = engines.Select(engine => Task.Run(async () => await engine.DisposeAsync())).ToArray();
            await Task.Delay(100);
            Assert.All(disposing, task => Assert.False(task.IsCompleted));
        }
        else
        {
            cancel.Cancel();
            foreach (var write in writes) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => write);
        }
        foreach (var engine in engines) Signal(engine, "release-save");
        if (shutdown)
        {
            await Task.WhenAll(disposing).WaitAsync(TimeSpan.FromSeconds(20));
            // The Node transport may lose its HTTP response while the server is closing.
            foreach (var write in writes) try { await write; } catch (HttpRequestException) { }
            Assert.False(File.Exists(Path.Combine(pair.CSharp.AttemptsFolder, "app-instance.json")));
            foreach (var engine in engines) Assert.Equal(["accepted"], SavedNotes(engine));
        }
        else
        {
            await pair.Call("POST", "/api/notes", Note("after cancellation"));
            foreach (var engine in engines) Assert.Equal(["accepted", "after cancellation"], SavedNotes(engine));
        }
    }
}
