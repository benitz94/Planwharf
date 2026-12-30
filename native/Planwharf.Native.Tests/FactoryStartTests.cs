using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public sealed class FactoryStartTests : IDisposable
{
    readonly string language = Strings.CurrentLanguage;
    readonly List<MainWindow> windows = [];

    public void Dispose()
    {
        foreach (var window in windows) window.Close();
        Dispatcher.UIThread.RunJobs();
        Strings.CurrentLanguage = language;
    }

    [AvaloniaTheory]
    [InlineData("en", "Put it in the factory")]
    [InlineData("it", "Mettilo in fabbrica")]
    public void Ready_goal_has_a_localized_keyboard_accessible_sidebar_start_button(string language, string label)
    {
        Strings.CurrentLanguage = language;
        var state = ReadyState();
        var before = state.DeepClone();
        var view = ProjectViews.Project(state, "weather")!;
        Assert.True(view.Action == CrewAction.LetTheCrewDoIt, $"action={view.Action}, hint={view.Hint}");
        Assert.Empty(TeamViews.Missing(state, "weather", TeamViews.GoalReady(state["projects"]![0]!.AsObject(), view.NextGoal)));
        var window = Open(state);

        var button = Assert.Single(window.GetVisualDescendants().OfType<Button>(), candidate =>
            AutomationProperties.GetAutomationId(candidate) == "GoalSidebarStart");
        Assert.Equal(label, Text(button));
        Assert.True(button.Focusable);
        Assert.True(button.MinHeight >= 44);
        Assert.Equal(label, AutomationProperties.GetName(button));
        Assert.True(button.IsEffectivelyVisible);
        Assert.True(JsonNode.DeepEquals(before, state));
    }

    [AvaloniaFact]
    public void Active_work_keeps_the_goal_sidebar_read_only_and_has_no_start_button()
    {
        var state = ReadyState();
        var project = state["projects"]![0]!.AsObject();
        project["status"] = "running";
        project["megaTask"]!["status"] = "RUNNING";
        project["subTasks"]![0]!["status"] = "RUNNING";
        state["autonomy"]!["weather"]!["enabled"] = true;
        state["autonomy"]!["weather"]!["stopReason"] = null;
        var before = state.DeepClone();
        var window = Open(state);

        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), button =>
            AutomationProperties.GetAutomationId(button) == "GoalSidebarStart");
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBox>(), box =>
            box.GetVisualAncestors().Any(ancestor => AutomationProperties.GetAutomationId(ancestor) == "GoalSidebar"));
        Assert.True(JsonNode.DeepEquals(before, state));
    }

    [AvaloniaFact]
    public void Missing_start_prerequisite_hides_the_sidebar_start_button()
    {
        var state = ReadyState();
        state["projects"]![0]!["folder"] = "";
        var window = Open(state);

        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), button =>
            AutomationProperties.GetAutomationId(button) == "GoalSidebarStart");
    }

    [AvaloniaFact]
    public async Task Sidebar_start_uses_the_existing_start_path_and_waits_for_a_fresh_read()
    {
        var state = ReadyState();
        var engine = new RecordingEngine(state);
        var window = Open(state);
        window.Connect(new PlanwharfApi(engine));
        engine.Calls.Clear();

        var button = Assert.Single(window.GetVisualDescendants().OfType<Button>(), candidate =>
            AutomationProperties.GetAutomationId(candidate) == "GoalSidebarStart");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => engine.Calls.Any(call => call.Method == "POST" && call.Path == "/api/orchestrator/autonomy"));

        Assert.Equal(
            ["/api/orchestrator/mode", "/api/orchestrator/autonomy"],
            engine.Calls.Where(call => call.Method == "POST").Select(call => call.Path));
        Assert.Contains(engine.Calls, call => call.Path.StartsWith("/api/orchestrator?", StringComparison.Ordinal)
            && call.Method == "GET");
        Assert.DoesNotContain(engine.Calls, call => call.Method == "GET" && call.Path.Contains("readOnly=1", StringComparison.Ordinal));
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), candidate =>
            AutomationProperties.GetAutomationId(candidate) == "GoalSidebarStart" && candidate.IsEnabled);

        // A second idle response is still stale. It must not clear the lock and offer a duplicate start.
        await Refresh(window);
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), candidate =>
            AutomationProperties.GetAutomationId(candidate) == "GoalSidebarStart" && candidate.IsEnabled);
    }

    static async Task Until(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 100 && !condition(); attempt++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
        Dispatcher.UIThread.RunJobs();
        Assert.True(condition());
    }

    static Task Refresh(MainWindow window) => (Task)typeof(MainWindow)
        .GetMethod("RefreshAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
        .Invoke(window, new object[] { true, false })!;

    MainWindow Open(JsonNode state)
    {
        var window = new MainWindow("factory-start-test") { Width = 1360, Height = 860 };
        windows.Add(window);
        window.Show();
        window.Show(state);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        return window;
    }

    static string Text(Button button) => button.Content switch
    {
        TextBlock text => text.Text ?? "",
        string text => text,
        _ => ""
    };

    static JsonNode ReadyState()
    {
        var state = SampleState.Finished(enabled: false);
        state["mode"] = "plan";
        state["orchestratorId"] = "grok";
        state["models"] = JsonNode.Parse("""
        [
          { "id": "grok", "label": "Grok 4.7", "providerId": "grok", "adapter": "codex", "roles": { "orchestrator": true } },
          { "id": "opus", "label": "Opus 5.5", "providerId": "codex", "adapter": "codex", "roles": { "worker": true } }
        ]
        """);
        state["providers"] = JsonNode.Parse("""
        [ { "id": "grok", "label": "Grok", "models": [ {} ] }, { "id": "codex", "label": "Codex", "models": [ {} ] } ]
        """);
        var project = state["projects"]![0]!.AsObject();
        project["folder"] = Path.Combine(Path.GetTempPath(), "planwharf-factory-start");
        project["status"] = "idle";
        project["goalStarted"] = false;
        project["chatMode"] = "plan";
        state["teamProjectId"] = "weather";
        return state;
    }

    sealed class RecordingEngine(JsonNode snapshot) : IEngineConnection
    {
        public JsonNode Snapshot = snapshot;
        public readonly List<(string Method, string Path, string? Body)> Calls = [];

        public Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task<EngineReply> SendAsync(string method, string path, string? jsonBody, CancellationToken ct = default)
        {
            Calls.Add((method, path, jsonBody));
            return Task.FromResult(new EngineReply(200,
                path.StartsWith("/api/orchestrator?", StringComparison.Ordinal) ? Snapshot.ToJsonString() : "{}"));
        }
    }
}
