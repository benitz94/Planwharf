using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

// Owner, 22 December 2026: a button in Team answered after seconds. It now changes at the click and is saved behind it.
public sealed class TeamAtOnceTests
{
    // An engine whose saves wait until the test lets them go.
    sealed class SlowEngine(JsonNode state) : IEngineConnection
    {
        public readonly List<string> Saves = [];
        public readonly Queue<TaskCompletionSource<EngineReply>> Waiting = new();
        public JsonNode State = state;
        public bool Local;
        public int Looks;
        public Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default) => Task.CompletedTask;
        public Task<EngineReply> SendAsync(string method, string path, string? body, CancellationToken ct = default)
        {
            if (path == "/api/local-models") return Task.FromResult(new EngineReply(200, "{\"on\":" + (Local ? "true" : "false") + "}"));
            if (path == "/api/models/refresh") { Looks++; return Task.FromResult(new EngineReply(200, State.ToJsonString())); }
            if (path.StartsWith("/api/orchestrator?", StringComparison.Ordinal)) return Task.FromResult(new EngineReply(200, State.ToJsonString()));
            if (path != "/api/models/roles") return Task.FromResult(new EngineReply(200, "{}"));
            Saves.Add(body!);
            var wait = new TaskCompletionSource<EngineReply>();
            Waiting.Enqueue(wait);
            return wait.Task;
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    static JsonObject Model(JsonNode state, string id) => state["models"]!.AsArray().OfType<JsonObject>().First(model => (string?)model["id"] == id);

    static JsonNode State()
    {
        var state = SampleState.Working();
        state["models"]!.AsArray().Insert(0, JsonNode.Parse("""
            {"id":"m1","label":"First model","plan":"Local","providerId":"ollama","provider":"ollama","adapter":"claude","enabled":true,"available":true,
             "roles":{"worker":true,"verifier":false},"roleEligibility":{"orchestrator":false,"worker":true,"verifier":true}}
            """));
        state["providers"] = new JsonArray(JsonNode.Parse("""{"id":"ollama","label":"Local","adapter":"claude","enabled":true,"models":[{}]}"""));
        return state;
    }

    // The chip on the card of the first model.
    static ToggleButton Chip(MainWindow window, string text)
    {
        var name = window.GetLogicalDescendants().OfType<TextBlock>().First(block => block.Text == "First model");
        return name.GetLogicalAncestors().OfType<Control>().Select(up => up.GetLogicalDescendants().OfType<ToggleButton>()
            .FirstOrDefault(chip => chip.GetLogicalDescendants().OfType<TextBlock>().Any(block => block.Text == text))).First(chip => chip != null)!;
    }

    static void Click(ToggleButton chip) { chip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs(); }
    static async Task Settle() { for (var i = 0; i < 20; i++) { await Task.Delay(5); Dispatcher.UIThread.RunJobs(); } }

    static async Task<MainWindow> Open(SlowEngine engine)
    {
        var window = new MainWindow("v0.0.1") { Width = 1920, Height = 1080 };
        window.Show();
        window.Connect(new PlanwharfApi(engine));
        await Settle();
        window.OpenSide("team");
        await Settle();
        return window;
    }

    [AvaloniaFact]
    public async Task A_role_changes_at_the_click_and_saves_go_in_order()
    {
        var engine = new SlowEngine(State());
        var window = await Open(engine);
        try
        {
            Assert.False(Chip(window, "Verify").IsChecked);
            Click(Chip(window, "Verify"));
            Assert.True(Chip(window, "Verify").IsChecked);
            // A reading that does not have the change yet leaves the button as the owner put it.
            window.Show(engine.State.DeepClone());
            Assert.True(Chip(window, "Verify").IsChecked);

            Click(Chip(window, "Build"));
            Assert.False(Chip(window, "Build").IsChecked);
            Assert.Single(engine.Saves);
            Model(engine.State, "m1")["roles"]!["verifier"] = true;
            engine.Waiting.Dequeue().SetResult(new EngineReply(200, "{}"));
            await Settle();
            Assert.Equal(2, engine.Saves.Count);
            Assert.Contains("worker", engine.Saves[1]);
            Assert.False(Chip(window, "Build").IsChecked);
            Model(engine.State, "m1")["roles"]!["worker"] = false;
            engine.Waiting.Dequeue().SetResult(new EngineReply(200, "{}"));
            await Settle();
            Assert.True(Chip(window, "Verify").IsChecked);
            Assert.False(Chip(window, "Build").IsChecked);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task A_refused_change_goes_back()
    {
        var engine = new SlowEngine(State());
        var window = await Open(engine);
        try
        {
            Click(Chip(window, "Verify"));
            Assert.True(Chip(window, "Verify").IsChecked);
            engine.Waiting.Dequeue().SetResult(new EngineReply(400, """{"error":"Refused for the test."}"""));
            await Settle();
            Assert.False(Chip(window, "Verify").IsChecked);
        }
        finally { window.Close(); }
    }

    // Owner, 23 December 2026: with a green dot and "not available now", a model that was only turned off looked on.
    [AvaloniaFact]
    public async Task A_local_model_says_off_while_Ollama_is_closed_and_is_looked_for_when_it_opens()
    {
        var state = State();
        Model(state, "m1")["available"] = false;
        Model(state, "m1")["unavailableReason"] = "Ollama does not answer.";
        var engine = new SlowEngine(state);
        var window = await Open(engine);
        List<string> Card() => window.GetLogicalDescendants().OfType<TextBlock>().First(block => block.Text == "First model")
            .GetLogicalAncestors().OfType<StackPanel>().First(up => up.GetLogicalDescendants().OfType<ToggleButton>().Any())
            .GetLogicalDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToList();
        try
        {
            Assert.Contains(Card(), text => text.EndsWith("Off", StringComparison.Ordinal));
            Assert.DoesNotContain(Card(), text => text.Contains("not available now"));
            engine.Local = true;
            Model(engine.State, "m1")["available"] = true;
            window.OpenSide("team");
            window.OpenSide("usage");
            window.OpenSide("team");
            await Settle();
            Assert.Equal(1, engine.Looks);
            Assert.Contains(Card(), text => text.EndsWith("on this computer, no quota", StringComparison.Ordinal));
        }
        finally { window.Close(); }
    }
}
