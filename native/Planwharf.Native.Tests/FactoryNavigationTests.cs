using System.Reflection;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;
using Path = System.IO.Path;

namespace Planwharf.Native.Tests;

public sealed class FactoryNavigationTests : IDisposable
{
    readonly string language = Strings.CurrentLanguage;
    readonly bool dark = Palette.Dark;
    readonly string ink = Palette.ColorOf(Palette.Text).ToString();
    readonly string? accent = Palette.Accents.FirstOrDefault(item =>
        Color.Parse(Palette.Dark ? item.Dark : item.Light) == Palette.ColorOf(Palette.Accent)).Key;
    readonly ThemeVariant? theme = Application.Current!.RequestedThemeVariant;
    readonly bool sectionCards = Look.SectionCards;
    readonly string preferences = Prefs.File;
    readonly string root = Directory.CreateTempSubdirectory("planwharf-factory-nav-").FullName;
    readonly Dictionary<string, string?> environment = [];
    readonly List<MainWindow> windows = [];

    public FactoryNavigationTests()
    {
        Prefs.File = Path.Combine(root, "native-window.json");
        Isolate("PLANWHARF_DATA", Path.Combine(root, "data"));
        Isolate("XDG_CONFIG_HOME", Path.Combine(root, "config"));
        foreach (var name in new[]
        {
            "PLANWHARF_CAPTURE_DOCS", "PLANWHARF_CAPTURE_JOB80A",
            "PLANWHARF_CAPTURE_JOB80B", "PLANWHARF_CAPTURE_JOB80C"
        })
        {
            Isolate(name, "0");
        }
        Look.SectionCards = true;
    }

    void Isolate(string name, string value)
    {
        environment.Add(name, Environment.GetEnvironmentVariable(name));
        Environment.SetEnvironmentVariable(name, value);
    }

    public void Dispose()
    {
        try
        {
            foreach (var window in windows) window.Close();
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            Strings.CurrentLanguage = language;
            Palette.Apply(dark, ink, accent);
            Application.Current!.RequestedThemeVariant = theme;
            Look.SectionCards = sectionCards;
            Prefs.File = preferences;
            foreach (var (name, value) in environment) Environment.SetEnvironmentVariable(name, value);

            for (var attempt = 0; Directory.Exists(root); attempt++)
            {
                try { Directory.Delete(root, true); }
                catch (IOException) when (attempt < 20) { Thread.Sleep(50); }
                catch (UnauthorizedAccessException) when (attempt < 20) { Thread.Sleep(50); }
            }
        }
    }

    string AttemptsDir(string folderName = "attempts") => Path.Combine(root, folderName);

    void WriteJob(
        string attemptsDir,
        string projectId,
        string jobId,
        string status,
        string? summary = null,
        string? awaitingOwnerReason = null,
        string risk = "low",
        long reportedTimeMs = 95_000)
    {
        var jobDir = Path.Combine(attemptsDir, "pipeline", projectId, "jobs", jobId);
        Directory.CreateDirectory(jobDir);
        var obj = new JsonObject
        {
            ["id"] = jobId,
            ["projectId"] = projectId,
            ["summary"] = summary ?? $"Pipeline task {jobId}",
            ["status"] = status,
            ["risk"] = risk,
            ["reportedTimeMs"] = reportedTimeMs
        };
        if (awaitingOwnerReason is not null) obj["awaitingOwnerReason"] = awaitingOwnerReason;
        File.WriteAllText(Path.Combine(jobDir, "job.json"), obj.ToJsonString());
    }

    static string AppPayload(string attemptsDir) =>
        new JsonObject { ["attemptsDir"] = attemptsDir }.ToJsonString();

    static JsonNode Snapshot(string chatMode = "talk")
    {
        var state = SampleState.DecisionThread();
        state["orchestratorId"] = "grok";
        state["projects"]![0]!["chatMode"] = chatMode;
        state["projects"]![1]!["chatMode"] = "plan";
        return state;
    }

    MainWindow Open(JsonNode? state, int width = 1360, int height = 900)
    {
        var window = new MainWindow("factory-nav-test")
        {
            MinWidth = 900,
            Width = width,
            Height = height,
            WindowState = WindowState.Normal
        };
        windows.Add(window);
        window.Show();
        if (state is not null) window.Show(state);
        Settle(window);
        return window;
    }

    static void Settle(MainWindow window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    static async Task UntilAsync(MainWindow window, Func<bool> condition, int timeoutMs = 4000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline && !condition())
        {
            Settle(window);
            await Task.Delay(15);
        }
        Settle(window);
        Assert.True(condition(), "Timed out waiting for expected UI state.");
    }

    static T Id<T>(Control root, string id) where T : Control => Assert.Single(
        root.GetVisualDescendants().OfType<T>(),
        control => AutomationProperties.GetAutomationId(control) == id);

    static T? TryId<T>(Control root, string id) where T : Control =>
        root.GetVisualDescendants().OfType<T>()
            .FirstOrDefault(control => AutomationProperties.GetAutomationId(control) == id);

    static string ControlText(Control control) => string.Join(" ",
        control.GetVisualDescendants().OfType<TextBlock>()
            .Select(block => block.Text)
            .Where(text => !string.IsNullOrWhiteSpace(text)));

    static string AllVisibleText(Control root) => string.Join("\n",
        root.GetVisualDescendants().OfType<TextBlock>()
            .Where(block => block.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(block.Text))
            .Select(block => block.Text));

    static void ClickButton(MainWindow window, Button button)
    {
        if (button is ToggleButton toggle)
            toggle.IsChecked = toggle.IsChecked != true;
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);
    }

    static TextBox Composer(MainWindow window) => Assert.Single(
        window.GetVisualDescendants().OfType<TextBox>(),
        box => box.Watermark == Strings.T("Write to the lead\u2026"));

    static ChatModeBar ChatModes(MainWindow window) =>
        Assert.Single(window.GetVisualDescendants().OfType<ChatModeBar>());

    static ToggleButton OverviewButton(MainWindow window) => Assert.Single(
        window.GetVisualDescendants().OfType<ToggleButton>(),
        button => button.GetVisualDescendants().OfType<TextBlock>()
            .Any(text => text.Text == Strings.T("Overview")));

    static void SelectProject(MainWindow window, string projectId)
    {
        var list = window.GetVisualDescendants().OfType<ListBox>().First(lb =>
            lb.Items.OfType<ListBoxItem>().Any(item => item.Tag is string));
        list.SelectedItem = list.Items.OfType<ListBoxItem>().Single(item => Equals(item.Tag, projectId));
        Settle(window);
    }

    static void InBounds(Control control, Visual container)
    {
        Assert.True(control.IsEffectivelyVisible && control.Bounds.Width > 0 && control.Bounds.Height > 0);
        var point = control.TranslatePoint(default, container)!.Value;
        Assert.InRange(point.X, -1, container.Bounds.Width - control.Bounds.Width + 1);
        Assert.InRange(point.Y, -1, container.Bounds.Height - control.Bounds.Height + 1);
    }

    sealed class FakeEngineConnection : IEngineConnection
    {
        public JsonNode Snapshot;
        public Func<string, CancellationToken, Task<EngineReply>>? OnApp;
        public readonly List<(string Method, string Path, string? Body)> Calls = [];

        public FakeEngineConnection(JsonNode snapshot) => Snapshot = snapshot;

        public Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task<EngineReply> SendAsync(string method, string path, string? jsonBody, CancellationToken ct = default)
        {
            Calls.Add((method, path, jsonBody));
            if (method == "GET" && path == "/api/app" && OnApp is not null) return OnApp(path, ct);
            if (path.StartsWith("/api/orchestrator?", StringComparison.Ordinal))
                return Task.FromResult(new EngineReply(200, Snapshot.ToJsonString()));
            if (path == "/api/decisions" || path.StartsWith("/api/decisions?", StringComparison.Ordinal))
                return Task.FromResult(new EngineReply(200, "{\"decisions\":[]}"));
            return Task.FromResult(new EngineReply(200, "{}"));
        }
    }

    [AvaloniaTheory]
    [InlineData("en", "Talk", "Factory")]
    [InlineData("it", "Parla", "Fabbrica")]
    public void Switch_labels_accessibility_repeat_clicks_and_chat_mode_bar_are_distinct(
        string lang,
        string talkLabel,
        string factoryLabel)
    {
        Strings.CurrentLanguage = lang;
        var state = Snapshot(chatMode: "talk");
        var before = state.DeepClone();
        var window = Open(state);

        var navSwitch = Id<StackPanel>(window, "FactoryNavSwitch");
        var navTalk = Id<ToggleButton>(navSwitch, "FactoryNavTalk");
        var navFactory = Id<ToggleButton>(navSwitch, "FactoryNavFactory");
        var factoryView = Id<Border>(window, "FactoryView");
        var factoryScroll = Id<ScrollViewer>(factoryView, "FactoryScroll");
        var chatModeBar = ChatModes(window);

        Assert.Equal(Strings.T("Factory"), AutomationProperties.GetName(navSwitch));
        Assert.Equal(talkLabel, ControlText(navTalk));
        Assert.Equal(factoryLabel, ControlText(navFactory));
        Assert.Equal(talkLabel, AutomationProperties.GetName(navTalk));
        Assert.Equal(factoryLabel, AutomationProperties.GetName(navFactory));
        Assert.True(navTalk.Focusable);
        Assert.True(navFactory.Focusable);
        Assert.True(factoryScroll.Focusable);

        Assert.False(window.IsFactoryView);
        Assert.True(navTalk.IsChecked);
        Assert.False(navFactory.IsChecked);
        Assert.False(factoryView.IsEffectivelyVisible);
        Assert.True(chatModeBar.IsEffectivelyVisible);
        Assert.Equal(ChatModeBar.Talk, chatModeBar.Mode);
        Assert.Equal("Talk", ControlText(chatModeBar.Buttons[0]));
        Assert.Equal("Plan", ControlText(chatModeBar.Buttons[1]));

        // Repeat click on active Talk tab never unchecks both tabs.
        ClickButton(window, navTalk);
        Assert.False(window.IsFactoryView);
        Assert.True(navTalk.IsChecked);
        Assert.False(navFactory.IsChecked);

        // Switch to Factory; repeat click on Factory never unchecks both tabs.
        ClickButton(window, navFactory);
        Assert.True(window.IsFactoryView);
        Assert.False(navTalk.IsChecked);
        Assert.True(navFactory.IsChecked);
        Assert.True(factoryView.IsEffectivelyVisible);
        Assert.False(chatModeBar.IsEffectivelyVisible);

        ClickButton(window, navFactory);
        Assert.True(window.IsFactoryView);
        Assert.False(navTalk.IsChecked);
        Assert.True(navFactory.IsChecked);

        // Switch back to Talk; ChatModeBar keeps its saved Talk/Plan mode untouched.
        ClickButton(window, navTalk);
        Assert.False(window.IsFactoryView);
        Assert.True(navTalk.IsChecked);
        Assert.False(navFactory.IsChecked);
        Assert.False(factoryView.IsEffectivelyVisible);
        Assert.True(chatModeBar.IsEffectivelyVisible);
        Assert.Equal(ChatModeBar.Talk, chatModeBar.Mode);
        Assert.True(JsonNode.DeepEquals(before, state));
    }

    [AvaloniaTheory]
    [InlineData("en", "Loading factory\u2026")]
    [InlineData("it", "Caricamento della fabbrica\u2026")]
    public async Task Loading_and_empty_states_render_via_real_loader_and_ShowFactory(string lang, string loadingText)
    {
        Strings.CurrentLanguage = lang;
        var attemptsDir = AttemptsDir();
        Directory.CreateDirectory(attemptsDir);
        var state = Snapshot();
        var gate = new TaskCompletionSource<EngineReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var appCalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var engine = new FakeEngineConnection(state)
        {
            OnApp = (_, _) =>
            {
                appCalled.TrySetResult();
                return gate.Task;
            }
        };

        var window = Open(state);
        window.Connect(new PlanwharfApi(engine));
        Settle(window);

        ClickButton(window, Id<ToggleButton>(window, "FactoryNavFactory"));
        await appCalled.Task;
        Settle(window);

        var loadingState = Id<Control>(window, "FactoryStateLoading");
        Assert.True(loadingState.IsEffectivelyVisible);
        Assert.Contains(loadingText, ControlText(loadingState));
        Assert.Null(TryId<Control>(window, "FactoryStateEmpty"));
        Assert.Null(TryId<Control>(window, "FactoryStateReady"));

        gate.SetResult(new EngineReply(200, AppPayload(attemptsDir)));
        await UntilAsync(window, () => TryId<Control>(window, "FactoryStateEmpty") is not null);

        var emptyState = Id<Control>(window, "FactoryStateEmpty");
        Assert.True(emptyState.IsEffectivelyVisible);
        var emptyText = AllVisibleText(emptyState);
        Assert.Contains(Strings.Format("No pipeline jobs yet for {0}.", "weather"), emptyText);
        Assert.Contains(Strings.T("How the pipeline works"), emptyText);

        // Explicit ShowFactory updates Loading and Empty directly as well.
        window.ShowFactory(FactoryViews.Loading("weather"));
        Settle(window);
        Assert.Contains(loadingText, ControlText(Id<Control>(window, "FactoryStateLoading")));

        var emptyView = PipelineViews.ReadProjectView(attemptsDir, "weather");
        window.ShowFactory(FactoryViews.Project(emptyView));
        Settle(window);
        Assert.True(Id<Control>(window, "FactoryStateEmpty").IsEffectivelyVisible);
    }

    [AvaloniaTheory]
    [InlineData("en", "How it works", "Hide how it works")]
    [InlineData("it", "Come funziona", "Nascondi come funziona")]
    public async Task Ready_state_renders_jobs_toggles_explainer_and_remains_strictly_read_only(
        string lang,
        string showLabel,
        string hideLabel)
    {
        Strings.CurrentLanguage = lang;
        var attemptsDir = AttemptsDir();
        WriteJob(attemptsDir, "weather", "job-pr", "pull-request", summary: "Ready PR job");
        WriteJob(attemptsDir, "weather", "job-retry", "awaiting-owner",
            summary: "Merge retry job", awaitingOwnerReason: PipelineRun.ReasonMergeFailed);

        var state = Snapshot();
        var engine = new FakeEngineConnection(state)
        {
            OnApp = (_, _) => Task.FromResult(new EngineReply(200, AppPayload(attemptsDir)))
        };

        var window = Open(state);
        window.Connect(new PlanwharfApi(engine));
        engine.Calls.Clear();

        ClickButton(window, Id<ToggleButton>(window, "FactoryNavFactory"));
        await UntilAsync(window, () => TryId<Control>(window, "FactoryStateReady") is not null);

        var readyState = Id<Control>(window, "FactoryStateReady");
        var readyText = AllVisibleText(readyState);
        Assert.Contains("Ready PR job", readyText);
        Assert.Contains("Merge retry job", readyText);

        // Explainer toggles between How it works and Hide how it works.
        Assert.DoesNotContain(Strings.T("How the pipeline works"), readyText);
        var explainerBtn = Assert.Single(readyState.GetVisualDescendants().OfType<Button>(),
            b => ControlText(b) == showLabel);
        ClickButton(window, explainerBtn);

        readyState = Id<Control>(window, "FactoryStateReady");
        Assert.Contains(Strings.T("How the pipeline works"), AllVisibleText(readyState));
        var hideBtn = Assert.Single(readyState.GetVisualDescendants().OfType<Button>(),
            b => ControlText(b) == hideLabel);
        ClickButton(window, hideBtn);
        Assert.DoesNotContain(Strings.T("How the pipeline works"), AllVisibleText(Id<Control>(window, "FactoryStateReady")));

        // Read-only check: no Merge / Retry merge / Drop buttons are rendered, and zero POST calls occur.
        var forbiddenLabels = new[]
        {
            Strings.T("Merge"),
            Strings.T("Retry merge"),
            Strings.T("Drop")
        };
        var buttons = Id<Control>(window, "FactoryStateReady").GetVisualDescendants().OfType<Button>().ToArray();
        Assert.DoesNotContain(buttons, b => forbiddenLabels.Contains(ControlText(b), StringComparer.Ordinal));
        Assert.DoesNotContain(engine.Calls, c => c.Method != "GET");
    }

    [AvaloniaTheory]
    [InlineData("en", "Factory is unavailable.", "Select an existing project.", "Check again")]
    [InlineData("it", "La fabbrica non è disponibile.", "Seleziona un progetto esistente.", "Controlla di nuovo")]
    public async Task Unavailable_states_hide_raw_errors_and_retry_button_recovers(
        string lang,
        string unavailableText,
        string noProjectText,
        string retryLabel)
    {
        Strings.CurrentLanguage = lang;
        var attemptsDir = AttemptsDir();
        WriteJob(attemptsDir, "weather", "job-1", "building", summary: "Recovered job");

        var mode = 0;
        var state = Snapshot();
        var engine = new FakeEngineConnection(state)
        {
            OnApp = (_, _) => Task.FromResult(mode switch
            {
                0 => new EngineReply(500, "{\"error\":\"SECRET_STACK_TRACE_LEAK\"}"),
                1 => new EngineReply(200, "{not-valid-json"),
                2 => new EngineReply(200, "{\"attemptsDir\":\"relative/secret/path\"}"),
                _ => new EngineReply(200, AppPayload(attemptsDir))
            })
        };

        var window = Open(state);
        window.Connect(new PlanwharfApi(engine));

        ClickButton(window, Id<ToggleButton>(window, "FactoryNavFactory"));
        await UntilAsync(window, () => TryId<Control>(window, "FactoryStateUnavailable") is not null);
        Assert.Equal(unavailableText, ControlText(Id<Control>(window, "FactoryStateUnavailable")));
        Assert.DoesNotContain("SECRET_STACK_TRACE_LEAK", AllVisibleText(window));

        // Invalid JSON -> Unavailable without leaking parser error
        mode = 1;
        var refresh = Id<Button>(window, "FactoryRefresh");
        Assert.Equal(retryLabel, ControlText(refresh));
        Assert.True(refresh.IsEnabled);
        ClickButton(window, refresh);
        await UntilAsync(window, () => engine.Calls.Count(c => c.Path == "/api/app") >= 2
            && TryId<Control>(window, "FactoryStateUnavailable") is not null);
        Assert.Equal(unavailableText, ControlText(Id<Control>(window, "FactoryStateUnavailable")));

        // Relative/invalid attemptsDir -> Unavailable
        mode = 2;
        ClickButton(window, Id<Button>(window, "FactoryRefresh"));
        await UntilAsync(window, () => engine.Calls.Count(c => c.Path == "/api/app") >= 3
            && TryId<Control>(window, "FactoryStateUnavailable") is not null);
        Assert.Equal(unavailableText, ControlText(Id<Control>(window, "FactoryStateUnavailable")));
        Assert.DoesNotContain("relative/secret/path", AllVisibleText(window));

        // Check again recovers once /api/app returns a valid attemptsDir
        mode = 3;
        ClickButton(window, Id<Button>(window, "FactoryRefresh"));
        await UntilAsync(window, () => TryId<Control>(window, "FactoryStateReady") is not null);
        Assert.Contains("Recovered job", AllVisibleText(Id<Control>(window, "FactoryStateReady")));

        // No selected project -> localized "Select an existing project." and disabled refresh button
        var emptyProjects = Snapshot();
        emptyProjects["projects"] = new JsonArray();
        window.Show(emptyProjects);
        Settle(window);
        var noProjUnavailable = Id<Control>(window, "FactoryStateUnavailable");
        Assert.Equal(noProjectText, ControlText(noProjUnavailable));
        Assert.False(Id<Button>(window, "FactoryRefresh").IsEnabled);
    }

    [AvaloniaFact]
    public async Task Project_switch_and_window_close_cancel_or_ignore_stale_factory_responses()
    {
        var attemptsDir = AttemptsDir();
        WriteJob(attemptsDir, "weather", "job-weather", "building", summary: "Weather pipeline task");
        WriteJob(attemptsDir, "notes", "job-notes", "building", summary: "Notes pipeline task");

        var state = Snapshot();
        var weatherGate = new TaskCompletionSource<EngineReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var weatherStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<EngineReply>? closeGate = null;
        var closeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callIndex = 0;

        var engine = new FakeEngineConnection(state)
        {
            OnApp = (_, _) =>
            {
                var call = Interlocked.Increment(ref callIndex);
                if (call == 1)
                {
                    weatherStarted.TrySetResult();
                    return weatherGate.Task;
                }
                if (closeGate is not null)
                {
                    closeStarted.TrySetResult();
                    return closeGate.Task;
                }
                return Task.FromResult(new EngineReply(200, AppPayload(attemptsDir)));
            }
        };

        var window = Open(state);
        window.Connect(new PlanwharfApi(engine));

        // 1. Hold weather's /api/app, switch to notes, complete weather late.
        ClickButton(window, Id<ToggleButton>(window, "FactoryNavFactory"));
        await weatherStarted.Task;
        Assert.True(Id<Control>(window, "FactoryStateLoading").IsEffectivelyVisible);
        var weatherCts = (CancellationTokenSource?)typeof(MainWindow)
            .GetField("factoryCts", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(window);
        Assert.NotNull(weatherCts);
        var weatherToken = weatherCts!.Token;

        SelectProject(window, "notes");
        await UntilAsync(window, () => TryId<Control>(window, "FactoryStateReady") is { } ready
            && AllVisibleText(ready).Contains("Notes pipeline task", StringComparison.Ordinal));
        Assert.True(weatherToken.IsCancellationRequested);

        weatherGate.TrySetResult(new EngineReply(200, AppPayload(attemptsDir)));
        await Task.Delay(50);
        Settle(window);
        var currentReady = AllVisibleText(Id<Control>(window, "FactoryStateReady"));
        Assert.Contains("Notes pipeline task", currentReady);
        Assert.DoesNotContain("Weather pipeline task", currentReady);

        // 2. Switching back to weather loads weather cleanly.
        SelectProject(window, "weather");
        await UntilAsync(window, () => TryId<Control>(window, "FactoryStateReady") is { } ready
            && AllVisibleText(ready).Contains("Weather pipeline task", StringComparison.Ordinal));

        // 3. Closing window while an async load is in flight cancels cleanly and ignores late completion.
        closeGate = new TaskCompletionSource<EngineReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        ClickButton(window, Id<Button>(window, "FactoryRefresh"));
        await closeStarted.Task;
        var closeCts = (CancellationTokenSource?)typeof(MainWindow)
            .GetField("factoryCts", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(window);
        Assert.NotNull(closeCts);
        var closeToken = closeCts!.Token;
        window.Close();
        Settle(window);
        Assert.True(closeToken.IsCancellationRequested);
        closeGate.TrySetResult(new EngineReply(200, AppPayload(attemptsDir)));
        await Task.Delay(40);
        Settle(window);
    }

    [AvaloniaFact]
    public async Task Overlapping_refresh_requests_ignore_out_of_order_older_response()
    {
        var oldAttempts = AttemptsDir("attempts-old");
        var newAttempts = AttemptsDir("attempts-new");
        WriteJob(oldAttempts, "weather", "job-old", "building", summary: "Old superseded job");
        WriteJob(newAttempts, "weather", "job-new", "building", summary: "Latest refresh job");

        var firstGate = new TaskCompletionSource<EngineReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callIndex = 0;

        var state = Snapshot();
        var engine = new FakeEngineConnection(state)
        {
            OnApp = (_, _) =>
            {
                var call = Interlocked.Increment(ref callIndex);
                if (call == 1)
                {
                    firstStarted.TrySetResult();
                    return firstGate.Task;
                }
                return Task.FromResult(new EngineReply(200, AppPayload(newAttempts)));
            }
        };

        var window = Open(state);
        window.Connect(new PlanwharfApi(engine));

        ClickButton(window, Id<ToggleButton>(window, "FactoryNavFactory"));
        await firstStarted.Task;

        // Trigger a second overlapping refresh that finishes first with newAttempts.
        ClickButton(window, Id<Button>(window, "FactoryRefresh"));
        await UntilAsync(window, () => TryId<Control>(window, "FactoryStateReady") is { } ready
            && AllVisibleText(ready).Contains("Latest refresh job", StringComparison.Ordinal));

        // Now complete the older request late; it must never overwrite the newer Factory state.
        firstGate.TrySetResult(new EngineReply(200, AppPayload(oldAttempts)));
        await Task.Delay(50);
        Settle(window);
        var readyText = AllVisibleText(Id<Control>(window, "FactoryStateReady"));
        Assert.Contains("Latest refresh job", readyText);
        Assert.DoesNotContain("Old superseded job", readyText);
    }

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("it")]
    public void Talk_to_Factory_and_back_preserves_composer_ChatModeBar_Overview_GoalSidebar_and_side_panels(string lang)
    {
        Strings.CurrentLanguage = lang;
        var state = Snapshot(chatMode: "talk");
        var window = Open(state);

        var composer = Composer(window);
        composer.Text = "Unsent draft across views";
        var chatModes = ChatModes(window);
        var overview = OverviewButton(window);
        var sidebar = Id<Border>(window, "GoalSidebar");
        var sidePanel = (Border)typeof(MainWindow)
            .GetField("sidePanel", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(window)!;

        Assert.True(overview.IsEffectivelyVisible);
        Assert.True(overview.IsChecked);
        Assert.True(sidebar.IsEffectivelyVisible);
        Assert.False(sidePanel.IsEffectivelyVisible);
        Assert.Equal(ChatModeBar.Talk, chatModes.Mode);

        // Switch Talk -> Factory -> Talk with GoalSidebar active.
        ClickButton(window, Id<ToggleButton>(window, "FactoryNavFactory"));
        Assert.True(window.IsFactoryView);
        Assert.True(overview.IsEffectivelyVisible);
        Assert.True(overview.IsChecked);
        Assert.True(sidebar.IsEffectivelyVisible);

        ClickButton(window, Id<ToggleButton>(window, "FactoryNavTalk"));
        Assert.False(window.IsFactoryView);
        Assert.Same(composer, Composer(window));
        Assert.Equal("Unsent draft across views", composer.Text);
        Assert.Same(chatModes, ChatModes(window));
        Assert.Equal(ChatModeBar.Talk, chatModes.Mode);
        Assert.True(overview.IsChecked);
        Assert.True(sidebar.IsEffectivelyVisible);

        // Side panels remain open and preserve composer/ChatModeBar/Overview across Talk <-> Factory.
        foreach (var mode in new[] { "team", "logs", "settings", "decisions" })
        {
            window.OpenSide(mode);
            Settle(window);
            Assert.True(sidePanel.IsEffectivelyVisible);
            Assert.False(sidebar.IsEffectivelyVisible);
            Assert.False(overview.IsChecked);

            ClickButton(window, Id<ToggleButton>(window, "FactoryNavFactory"));
            Assert.True(window.IsFactoryView);
            Assert.True(sidePanel.IsEffectivelyVisible);
            Assert.False(sidebar.IsEffectivelyVisible);
            Assert.False(overview.IsChecked);

            ClickButton(window, Id<ToggleButton>(window, "FactoryNavTalk"));
            Assert.False(window.IsFactoryView);
            Assert.True(sidePanel.IsEffectivelyVisible);
            Assert.Equal("Unsent draft across views", Composer(window).Text);
            Assert.Equal(ChatModeBar.Talk, ChatModes(window).Mode);

            ClickButton(window, overview);
            Assert.True(overview.IsChecked);
            Assert.True(sidebar.IsEffectivelyVisible);
            Assert.False(sidePanel.IsEffectivelyVisible);
        }
    }

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("it")]
    public async Task Rebuilt_preserves_Factory_view_and_OpenDecision_opens_decisions_side_panel(string lang)
    {
        Strings.CurrentLanguage = lang;
        var attemptsDir = AttemptsDir();
        WriteJob(attemptsDir, "weather", "job-dec", "awaiting-owner", summary: "Decision required job");

        var state = Snapshot();
        var engine = new FakeEngineConnection(state)
        {
            OnApp = (_, _) => Task.FromResult(new EngineReply(200, AppPayload(attemptsDir)))
        };

        var window = Open(state);
        window.Connect(new PlanwharfApi(engine));

        // Talk view rebuilds as Talk view.
        var rebuiltTalk = window.Rebuilt();
        windows.Add(rebuiltTalk);
        rebuiltTalk.Show();
        Settle(rebuiltTalk);
        Assert.False(rebuiltTalk.IsFactoryView);
        Assert.True(Id<ToggleButton>(rebuiltTalk, "FactoryNavTalk").IsChecked);
        Assert.False(Id<ToggleButton>(rebuiltTalk, "FactoryNavFactory").IsChecked);

        // Factory view rebuilds as Factory view.
        ClickButton(window, Id<ToggleButton>(window, "FactoryNavFactory"));
        await UntilAsync(window, () => TryId<Control>(window, "FactoryStateReady") is not null);

        var rebuiltFactory = window.Rebuilt();
        windows.Add(rebuiltFactory);
        rebuiltFactory.Show();
        Settle(rebuiltFactory);
        Assert.True(rebuiltFactory.IsFactoryView);
        Assert.True(Id<Border>(rebuiltFactory, "FactoryView").IsEffectivelyVisible);
        Assert.False(Id<ToggleButton>(rebuiltFactory, "FactoryNavTalk").IsChecked);
        Assert.True(Id<ToggleButton>(rebuiltFactory, "FactoryNavFactory").IsChecked);

        await UntilAsync(rebuiltFactory, () => TryId<Control>(rebuiltFactory, "FactoryStateReady") is not null);
        var ready = Id<Control>(rebuiltFactory, "FactoryStateReady");
        var openDecisionBtn = Assert.Single(ready.GetVisualDescendants().OfType<Button>(),
            b => ControlText(b) == Strings.T("Needs you"));
        ClickButton(rebuiltFactory, openDecisionBtn);

        var sidePanel = (Border)typeof(MainWindow)
            .GetField("sidePanel", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(rebuiltFactory)!;
        var sideTitle = (TextBlock)typeof(MainWindow)
            .GetField("sideTitle", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(rebuiltFactory)!;
        Assert.True(sidePanel.IsEffectivelyVisible);
        Assert.Equal(Strings.T("Decisions"), sideTitle.Text);
    }

    [AvaloniaTheory]
    [InlineData("en", 900)]
    [InlineData("it", 900)]
    [InlineData("en", 1920)]
    [InlineData("it", 1920)]
    public async Task En_and_It_Factory_layout_and_accessibility_fit_within_bounds_without_horizontal_overflow(
        string lang,
        int width)
    {
        Strings.CurrentLanguage = lang;
        var attemptsDir = AttemptsDir();
        var longSummary = string.Join(" ", Enumerable.Repeat("Long factory task summary for clean wrapping", 5));
        WriteJob(attemptsDir, "weather", "job-wrap", "building", summary: longSummary);

        var state = Snapshot();
        var before = state.DeepClone();
        var engine = new FakeEngineConnection(state)
        {
            OnApp = (_, _) => Task.FromResult(new EngineReply(200, AppPayload(attemptsDir)))
        };

        var window = Open(state, width: width, height: 1080);
        window.Connect(new PlanwharfApi(engine));

        ClickButton(window, Id<ToggleButton>(window, "FactoryNavFactory"));
        await UntilAsync(window, () => TryId<Control>(window, "FactoryStateReady") is not null);

        // Expand workflow explainer to test dense wrapped layout too.
        var howItWorks = Assert.Single(Id<Control>(window, "FactoryStateReady").GetVisualDescendants().OfType<Button>(),
            b => ControlText(b) == Strings.T("How it works"));
        ClickButton(window, howItWorks);

        void AssertLayoutAndAccessibility()
        {
            var navSwitch = Id<StackPanel>(window, "FactoryNavSwitch");
            var overview = OverviewButton(window);
            var heading = Id<TextBlock>(window, "FactoryHeading");
            var refresh = Id<Button>(window, "FactoryRefresh");
            var scroll = Id<ScrollViewer>(window, "FactoryScroll");
            var ready = Id<Control>(window, "FactoryStateReady");

            Assert.Equal(2, AutomationProperties.GetHeadingLevel(heading));
            Assert.Equal(Strings.T("Factory"), heading.Text);
            Assert.Equal(Strings.T("Check again"), AutomationProperties.GetName(refresh));
            Assert.Equal(ScrollBarVisibility.Disabled, scroll.HorizontalScrollBarVisibility);
            Assert.True(scroll.Focusable);
            Assert.False(scroll.IsScrollChainingEnabled);

            InBounds(navSwitch, window);
            InBounds(overview, window);
            InBounds(heading, window);
            InBounds(refresh, window);
            Assert.True(ready.IsEffectivelyVisible && ready.Bounds.Width > 0);
            Assert.InRange(ready.TranslatePoint(default, window)!.Value.X, -1,
                window.Bounds.Width - ready.Bounds.Width + 1);

            var navRect = new Rect(navSwitch.TranslatePoint(default, window)!.Value, navSwitch.Bounds.Size);
            var ovRect = new Rect(overview.TranslatePoint(default, window)!.Value, overview.Bounds.Size);
            var headRect = new Rect(heading.TranslatePoint(default, window)!.Value, heading.Bounds.Size);
            var refRect = new Rect(refresh.TranslatePoint(default, window)!.Value, refresh.Bounds.Size);
            Assert.False(navRect.Intersects(ovRect.Deflate(1)), "FactoryNavSwitch overlaps OverviewButton.");
            Assert.False(headRect.Intersects(refRect.Deflate(1)), "FactoryHeading overlaps FactoryRefresh.");

            Assert.InRange(scroll.Extent.Width, 0, scroll.Viewport.Width + 1);

            var summaryBlock = Assert.Single(ready.GetVisualDescendants().OfType<TextBlock>(),
                tb => tb.Text == longSummary);
            Assert.Equal(TextWrapping.Wrap, summaryBlock.TextWrapping);
            Assert.True(summaryBlock.Bounds.Height > 20);
        }

        // 1. With GoalSidebar open.
        Assert.True(Id<Border>(window, "GoalSidebar").IsEffectivelyVisible);
        AssertLayoutAndAccessibility();

        // 2. With the widest right-side panel (logs, 440px) open, including at narrow 900x1080.
        window.OpenSide("logs");
        Settle(window);
        AssertLayoutAndAccessibility();

        Assert.True(JsonNode.DeepEquals(before, state));
    }

    // ---- Job 82 assembly-line integration through the real Factory navigation and loader ----

    static readonly string[] StageIds =
    [
        "requests", "questions", "specification", "builds", "tests",
        "reviews", "approve", "pull-request", "you-decide"
    ];

    static string IdOf(Control control) => AutomationProperties.GetAutomationId(control) ?? "";

    static Control[] Lines(Control root) => root.GetVisualDescendants().OfType<Control>()
        .Where(c => IdOf(c) == "FactoryAssemblyLine").ToArray();

    static Control[] Chips(Control root) => root.GetVisualDescendants().OfType<Control>()
        .Where(c => IdOf(c).StartsWith("FactoryJob-", StringComparison.Ordinal)).ToArray();

    static string StageOf(Control chip) => chip.GetVisualAncestors().OfType<StackPanel>()
        .Select(IdOf).First(id => id.StartsWith("FactoryStage-", StringComparison.Ordinal))["FactoryStage-".Length..];

    static void AssertNoGraph(MainWindow window)
    {
        Assert.Empty(Lines(window));
        Assert.Empty(Chips(window));
    }

    static void AssertChipStages(Control state, string projectId, params (string Job, string Stage)[] expected)
    {
        var line = Assert.Single(Lines(state));
        var chips = Chips(line);
        Assert.Equal(expected.Length, chips.Length);
        foreach (var (job, stage) in expected)
        {
            var chip = Assert.Single(chips, c => IdOf(c) == $"FactoryJob-{projectId}-{job}");
            Assert.Equal(stage, StageOf(chip));
        }
    }

    void WriteWeatherLine(string attemptsDir)
    {
        WriteJob(attemptsDir, "weather", "job-build", "building", summary: "Weather build task");
        WriteJob(attemptsDir, "weather", "job-test", "gating", summary: "Weather test task");
        WriteJob(attemptsDir, "weather", "job-review", "reviewing", summary: "Weather review task");
        WriteJob(attemptsDir, "weather", "job-ask", "waiting", summary: "Weather question task");
        WriteJob(attemptsDir, "weather", "job-merged", "merged", summary: "Weather merged task");
    }

    static void AssertWeatherLine(Control state) => AssertChipStages(state, "weather",
        ("job-build", "builds"), ("job-test", "tests"), ("job-review", "reviews"),
        ("job-ask", "questions"), ("job-merged", "pull-request"));

    static void AssertEmptyLine(MainWindow window)
    {
        var state = Id<Control>(window, "FactoryStateEmpty");
        var line = Assert.Single(Lines(window));
        Assert.Contains(state, line.GetVisualAncestors());
        Assert.Single(Lines(state));
        Assert.Empty(Chips(window));
        Assert.Equal(StageIds.Length, StageIds.Count(id => Assert.Single(
            line.GetVisualDescendants().OfType<StackPanel>(), p => IdOf(p) == "FactoryStage-" + id) is not null));
        Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(line)));
        var text = AllVisibleText(state);
        Assert.Contains(Strings.Format("No pipeline jobs yet for {0}.", "weather"), text);
        Assert.Contains(Strings.T("How the pipeline works"), text);
    }

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("it")]
    public async Task Ready_and_Empty_states_contain_exactly_one_labelled_assembly_line_with_project_chips(string lang)
    {
        Strings.CurrentLanguage = lang;
        var attemptsDir = AttemptsDir();
        WriteWeatherLine(attemptsDir);
        WriteJob(attemptsDir, "notes", "job-notes", "building", summary: "Notes build task");
        var state = Snapshot();
        var before = state.DeepClone();
        var engine = new FakeEngineConnection(state)
        {
            OnApp = (_, _) => Task.FromResult(new EngineReply(200, AppPayload(attemptsDir)))
        };
        var window = Open(state);
        window.Connect(new PlanwharfApi(engine));
        engine.Calls.Clear();

        ClickButton(window, Id<ToggleButton>(window, "FactoryNavFactory"));
        await UntilAsync(window, () => TryId<Control>(window, "FactoryStateReady") is not null);
        var ready = Id<Control>(window, "FactoryStateReady");
        var line = Assert.Single(Lines(window));
        Assert.Contains(ready, line.GetVisualAncestors());
        Assert.Equal(Strings.T("Requests, questions, specification, builds and tests, reviews chosen by risk, approve, pull request or you decide."),
            AutomationProperties.GetName(line));
        foreach (var id in StageIds) Assert.Single(line.GetVisualDescendants().OfType<StackPanel>(), p => IdOf(p) == "FactoryStage-" + id);
        AssertWeatherLine(ready);
        Assert.DoesNotContain(Chips(window), c => IdOf(c).StartsWith("FactoryJob-notes-", StringComparison.Ordinal));

        // Explainer toggle and decision access survive the integration.
        var toggle = Assert.Single(ready.GetVisualDescendants().OfType<Button>(),
            b => ControlText(b) == Strings.T("How it works"));
        ClickButton(window, toggle);
        Assert.Contains(Strings.T("How the pipeline works"), AllVisibleText(Id<Control>(window, "FactoryStateReady")));
        Assert.Single(Lines(window));
        Assert.DoesNotContain(engine.Calls, c => c.Method != "GET");

        // Switch to a project with a single job, then to one with none.
        SelectProject(window, "notes");
        await UntilAsync(window, () => TryId<Control>(window, "FactoryStateReady") is { } r
            && Chips(r).Length == 1);
        AssertChipStages(Id<Control>(window, "FactoryStateReady"), "notes", ("job-notes", "builds"));

        Directory.Delete(Path.Combine(attemptsDir, "pipeline", "notes"), true);
        SelectProject(window, "weather");
        await UntilAsync(window, () => TryId<Control>(window, "FactoryStateReady") is { } r && Chips(r).Length == 5);
        Directory.Delete(Path.Combine(attemptsDir, "pipeline", "weather"), true);
        ClickButton(window, Id<Button>(window, "FactoryRefresh"));
        await UntilAsync(window, () => TryId<Control>(window, "FactoryStateEmpty") is not null);
        Assert.Null(TryId<Control>(window, "FactoryStateReady"));
        AssertEmptyLine(window);
        Assert.True(JsonNode.DeepEquals(before, state));
    }

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("it")]
    public async Task Loading_and_unavailable_states_never_show_an_obsolete_graph_and_retry_restores_it(string lang)
    {
        Strings.CurrentLanguage = lang;
        var attemptsDir = AttemptsDir();
        WriteWeatherLine(attemptsDir);
        var mode = 0;
        TaskCompletionSource<EngineReply>? hold = null;
        var state = Snapshot();
        var engine = new FakeEngineConnection(state)
        {
            OnApp = (_, _) => hold?.Task ?? Task.FromResult(mode == 0
                ? new EngineReply(200, AppPayload(attemptsDir))
                : new EngineReply(500, "{\"error\":\"SECRET_GRAPH_LEAK\"}"))
        };
        var window = Open(state);
        window.Connect(new PlanwharfApi(engine));

        ClickButton(window, Id<ToggleButton>(window, "FactoryNavFactory"));
        await UntilAsync(window, () => TryId<Control>(window, "FactoryStateReady") is not null);
        AssertWeatherLine(Id<Control>(window, "FactoryStateReady"));

        // Held reload: loading replaces the graph.
        hold = new TaskCompletionSource<EngineReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = engine.Calls.Count(c => c.Path == "/api/app");
        ClickButton(window, Id<Button>(window, "FactoryRefresh"));
        await UntilAsync(window, () => engine.Calls.Count(c => c.Path == "/api/app") > calls);
        Assert.True(Id<Control>(window, "FactoryStateLoading").IsEffectivelyVisible);
        Assert.Null(TryId<Control>(window, "FactoryStateReady"));
        AssertNoGraph(window);

        // Unavailable answer: no graph and no raw diagnostics.
        mode = 1;
        hold.SetResult(new EngineReply(500, "{\"error\":\"SECRET_GRAPH_LEAK\"}"));
        hold = null;
        await UntilAsync(window, () => TryId<Control>(window, "FactoryStateUnavailable") is not null);
        AssertNoGraph(window);
        Assert.DoesNotContain("SECRET_GRAPH_LEAK", AllVisibleText(window));

        // Check again restores the graph.
        mode = 0;
        ClickButton(window, Id<Button>(window, "FactoryRefresh"));
        await UntilAsync(window, () => TryId<Control>(window, "FactoryStateReady") is not null);
        Assert.Null(TryId<Control>(window, "FactoryStateUnavailable"));
        AssertWeatherLine(Id<Control>(window, "FactoryStateReady"));
    }

    [AvaloniaFact]
    public async Task Late_previous_project_response_never_replaces_the_newest_project_graph()
    {
        var attemptsDir = AttemptsDir();
        WriteWeatherLine(attemptsDir);
        WriteJob(attemptsDir, "notes", "job-notes", "reviewing", summary: "Notes review task");
        var weatherGate = new TaskCompletionSource<EngineReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var weatherStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var call = 0;
        var state = Snapshot();
        var engine = new FakeEngineConnection(state)
        {
            OnApp = (_, _) =>
            {
                if (Interlocked.Increment(ref call) == 1)
                {
                    weatherStarted.TrySetResult();
                    return weatherGate.Task;
                }
                return Task.FromResult(new EngineReply(200, AppPayload(attemptsDir)));
            }
        };
        var window = Open(state);
        window.Connect(new PlanwharfApi(engine));

        ClickButton(window, Id<ToggleButton>(window, "FactoryNavFactory"));
        await weatherStarted.Task;
        AssertNoGraph(window);

        SelectProject(window, "notes");
        await UntilAsync(window, () => TryId<Control>(window, "FactoryStateReady") is not null);
        AssertChipStages(Id<Control>(window, "FactoryStateReady"), "notes", ("job-notes", "reviews"));

        weatherGate.SetResult(new EngineReply(200, AppPayload(attemptsDir)));
        await Task.Delay(60);
        Settle(window);
        AssertChipStages(Id<Control>(window, "FactoryStateReady"), "notes", ("job-notes", "reviews"));
        Assert.DoesNotContain(Chips(window), c => IdOf(c).StartsWith("FactoryJob-weather-", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task Overlapping_refreshes_keep_the_newest_graph_and_closing_the_window_ignores_late_responses()
    {
        var oldAttempts = AttemptsDir("attempts-old");
        var newAttempts = AttemptsDir("attempts-new");
        WriteJob(oldAttempts, "weather", "job-old", "building", summary: "Old graph job");
        WriteJob(newAttempts, "weather", "job-new", "gating", summary: "New graph job");
        var firstGate = new TaskCompletionSource<EngineReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lateGate = new TaskCompletionSource<EngineReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lateStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var call = 0;
        var state = Snapshot();
        var engine = new FakeEngineConnection(state)
        {
            OnApp = (_, _) =>
            {
                switch (Interlocked.Increment(ref call))
                {
                    case 1: started.TrySetResult(); return firstGate.Task;
                    case 2: return Task.FromResult(new EngineReply(200, AppPayload(newAttempts)));
                    default: lateStarted.TrySetResult(); return lateGate.Task;
                }
            }
        };
        var window = Open(state);
        window.Connect(new PlanwharfApi(engine));

        ClickButton(window, Id<ToggleButton>(window, "FactoryNavFactory"));
        await started.Task;
        ClickButton(window, Id<Button>(window, "FactoryRefresh"));
        await UntilAsync(window, () => TryId<Control>(window, "FactoryStateReady") is not null);
        AssertChipStages(Id<Control>(window, "FactoryStateReady"), "weather", ("job-new", "tests"));

        firstGate.SetResult(new EngineReply(200, AppPayload(oldAttempts)));
        await Task.Delay(60);
        Settle(window);
        AssertChipStages(Id<Control>(window, "FactoryStateReady"), "weather", ("job-new", "tests"));

        ClickButton(window, Id<Button>(window, "FactoryRefresh"));
        await lateStarted.Task;
        AssertNoGraph(window);
        window.Close();
        Settle(window);
        lateGate.SetResult(new EngineReply(200, AppPayload(oldAttempts)));
        await Task.Delay(60);
        Settle(window);
        Assert.DoesNotContain(Chips(window), c => IdOf(c) == "FactoryJob-weather-job-old");
    }

    [AvaloniaTheory]
    [InlineData("en", 900)]
    [InlineData("it", 900)]
    [InlineData("en", 1920)]
    [InlineData("it", 1920)]
    public async Task Assembly_line_scrolls_inside_itself_without_outer_page_overflow(string lang, int width)
    {
        Strings.CurrentLanguage = lang;
        var attemptsDir = AttemptsDir();
        WriteWeatherLine(attemptsDir);
        var state = Snapshot();
        var engine = new FakeEngineConnection(state)
        {
            OnApp = (_, _) => Task.FromResult(new EngineReply(200, AppPayload(attemptsDir)))
        };
        var window = Open(state, width: width, height: 1080);
        window.Connect(new PlanwharfApi(engine));
        ClickButton(window, Id<ToggleButton>(window, "FactoryNavFactory"));
        await UntilAsync(window, () => TryId<Control>(window, "FactoryStateReady") is not null);

        void Assert_()
        {
            var page = Id<ScrollViewer>(window, "FactoryScroll");
            var ready = Id<Control>(window, "FactoryStateReady");
            var graph = Assert.IsType<ScrollViewer>(Assert.Single(Lines(window)));
            Assert.Equal(ScrollBarVisibility.Disabled, page.HorizontalScrollBarVisibility);
            Assert.InRange(page.Extent.Width, 0, page.Viewport.Width + 1);
            Assert.Equal(ScrollBarVisibility.Auto, graph.HorizontalScrollBarVisibility);
            Assert.InRange(graph.Bounds.Width, 1, ready.Bounds.Width + 1);
            Assert.InRange(graph.TranslatePoint(default, window)!.Value.X, -1,
                window.Bounds.Width - graph.Bounds.Width + 1);
            if (width == 900)
                Assert.True(graph.Extent.Width > graph.Viewport.Width, "Nine stages must scroll inside the graph at 900px.");
            foreach (var chip in Chips(window)) Assert.True(chip.Bounds.Width > 0);
        }

        Assert_();
        window.OpenSide("logs");
        Settle(window);
        Assert_();
    }
}
