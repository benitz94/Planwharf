using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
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

public sealed class FactoryChipNavigationTests : IDisposable
{
    readonly string language = Strings.CurrentLanguage;
    readonly bool dark = Palette.Dark;
    readonly string ink = Palette.ColorOf(Palette.Text).ToString();
    readonly string? accent = Palette.Accents.FirstOrDefault(item =>
        Color.Parse(Palette.Dark ? item.Dark : item.Light) == Palette.ColorOf(Palette.Accent)).Key;
    readonly ThemeVariant? theme = Application.Current!.RequestedThemeVariant;
    readonly bool sectionCards = Look.SectionCards;
    readonly string preferences = Prefs.File;
    readonly string root = Directory.CreateTempSubdirectory("planwharf-factory-chip-nav-").FullName;
    readonly Dictionary<string, string?> environment = [];
    readonly List<Window> windows = [];

    public FactoryChipNavigationTests()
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

    static void WriteJob(
        string attemptsDir,
        string projectId,
        string jobId,
        string status,
        string? summary = null,
        string? awaitingOwnerReason = null,
        string risk = "low",
        long reportedTimeMs = 95_000,
        int? prNumber = null)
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
        if (prNumber is int pr) obj["prNumber"] = pr;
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
        var window = new MainWindow("factory-chip-nav-test")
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
        Dispatcher.UIThread.RunJobs();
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

    static string IdOf(Control control) => AutomationProperties.GetAutomationId(control) ?? "";

    static T Id<T>(Control root, string id) where T : Control => Assert.Single(
        root.GetVisualDescendants().OfType<T>(),
        control => IdOf(control) == id);

    static T? TryId<T>(Control root, string id) where T : Control =>
        root.GetVisualDescendants().OfType<T>()
            .FirstOrDefault(control => IdOf(control) == id);

    static string ControlText(Control control) => string.Join(" ",
        control.GetVisualDescendants().OfType<TextBlock>()
            .Select(block => block.Text)
            .Where(text => !string.IsNullOrWhiteSpace(text)));

    static void ClickButton(MainWindow window, Button button)
    {
        if (button is ToggleButton toggle)
            toggle.IsChecked = toggle.IsChecked != true;
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);
    }

    static void Key(MainWindow window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, modifiers);
        window.KeyReleaseQwerty(key, modifiers);
        Settle(window);
    }

    static TextBox Composer(MainWindow window) => Assert.Single(
        window.GetVisualDescendants().OfType<TextBox>(),
        box => box.Watermark == Strings.T("Write to the lead\u2026"));

    static void SelectProject(MainWindow window, string projectId)
    {
        var list = window.GetVisualDescendants().OfType<ListBox>().First(lb =>
            lb.Items.OfType<ListBoxItem>().Any(item => item.Tag is string));
        list.SelectedItem = list.Items.OfType<ListBoxItem>().Single(item => Equals(item.Tag, projectId));
        Settle(window);
    }

    static string SelectedProjectId(MainWindow window)
    {
        var list = window.GetVisualDescendants().OfType<ListBox>().First(lb =>
            lb.Items.OfType<ListBoxItem>().Any(item => item.Tag is string));
        return Assert.IsType<string>(Assert.IsType<ListBoxItem>(list.SelectedItem).Tag);
    }

    static string ChipSymbol(Button chip)
    {
        var body = Assert.IsType<StackPanel>(chip.Content);
        var header = Assert.IsType<Grid>(body.Children[0]);
        return Assert.IsType<TextBlock>(header.Children[0]).Text ?? "";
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

    async Task<(MainWindow Window, FakeEngineConnection Engine)> OpenLoadedFactoryAsync(
        string lang,
        Action<string> seedJobs,
        Func<JsonNode>? buildState = null)
    {
        Strings.CurrentLanguage = lang;
        var attemptsDir = AttemptsDir();
        Directory.CreateDirectory(attemptsDir);
        seedJobs(attemptsDir);

        var state = buildState?.Invoke() ?? Snapshot();
        var engine = new FakeEngineConnection(state)
        {
            OnApp = (_, _) => Task.FromResult(new EngineReply(200, AppPayload(attemptsDir)))
        };

        var window = Open(state);
        window.Connect(new PlanwharfApi(engine));
        await UntilAsync(window, () => engine.Calls.Any(c => c.Path.StartsWith("/api/orchestrator?", StringComparison.Ordinal)));
        engine.Calls.Clear();

        ClickButton(window, Id<ToggleButton>(window, "FactoryNavFactory"));
        await UntilAsync(window, () => TryId<Control>(window, "FactoryStateReady") is not null
            || TryId<Control>(window, "FactoryStateEmpty") is not null);
        return (window, engine);
    }

    [AvaloniaTheory]
    [InlineData("en", "Viewing factory job: Build chart · job-1", "Close")]
    [InlineData("it", "Attività della fabbrica aperta: Build chart · job-1", "Chiudi")]
    public async Task Clicking_job_chip_opens_Talk_with_localized_banner_and_keeps_owning_project(
        string lang,
        string expectedBanner,
        string expectedCloseLabel)
    {
        var (window, engine) = await OpenLoadedFactoryAsync(lang, dir =>
            WriteJob(dir, "weather", "job-1", "building", summary: "Build chart"));
        engine.Calls.Clear();

        var chip = Id<Button>(window, "FactoryJob-weather-job-1");
        ClickButton(window, chip);

        Assert.False(window.IsFactoryView);
        Assert.True(Id<ToggleButton>(window, "FactoryNavTalk").IsChecked);
        Assert.False(Id<ToggleButton>(window, "FactoryNavFactory").IsChecked);
        Assert.Equal("weather", SelectedProjectId(window));
        Assert.Equal(new FactoryChatTarget("weather", "job-1", "Build chart"), window.ActiveFactoryChatTarget);

        var banner = Id<Border>(window, "FactoryChatContext");
        Assert.True(banner.IsEffectivelyVisible);
        Assert.Equal(expectedBanner, AutomationProperties.GetName(banner));
        Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(banner));
        Assert.Contains(expectedBanner, ControlText(banner));

        var thread = Assert.IsType<StackPanel>(banner.Parent);
        Assert.Same(banner, thread.Children[0]);

        var closeBtn = Id<Button>(banner, "FactoryChatContextClose");
        Assert.Equal(expectedCloseLabel, ControlText(closeBtn));
        Assert.Equal(expectedCloseLabel, AutomationProperties.GetName(closeBtn));
        Assert.True(closeBtn.Focusable);
        Assert.True(closeBtn.MinWidth >= 24 && closeBtn.MinHeight >= 24);
    }

    [AvaloniaTheory]
    [InlineData("en", "Job Build chart, ")]
    [InlineData("it", "Attività Build chart, ")]
    public async Task Keyboard_accessibility_Enter_and_Space_open_Talk_and_non_chip_elements_stay_non_focusable(
        string lang,
        string expectedNamePrefix)
    {
        var (window, _) = await OpenLoadedFactoryAsync(lang, dir =>
        {
            WriteJob(dir, "weather", "job-1", "reviewing", summary: "Build chart", prNumber: 42);
        });

        var ready = Id<Control>(window, "FactoryStateReady");
        var chip = Id<Button>(ready, "FactoryJob-weather-job-1");
        Assert.True(chip.Focusable);
        Assert.True(chip.MinWidth >= 24 && chip.MinHeight >= 24);
        var accessibleName = AutomationProperties.GetName(chip) ?? "";
        Assert.StartsWith(expectedNamePrefix, accessibleName, StringComparison.Ordinal);

        // Lane rows, provider dots, and decorative arrows remain non-focusable.
        var nonFocusableControls = ready.GetVisualDescendants().OfType<Control>()
            .Where(c =>
            {
                var id = IdOf(c);
                return id.StartsWith("FactoryLane-", StringComparison.Ordinal)
                    || id.StartsWith("FactoryBuilder-", StringComparison.Ordinal)
                    || id.StartsWith("FactoryReviews-", StringComparison.Ordinal)
                    || id.StartsWith("FactoryArrow-", StringComparison.Ordinal)
                    || id.StartsWith("FactoryReturn-", StringComparison.Ordinal);
            })
            .ToArray();
        Assert.NotEmpty(nonFocusableControls);
        Assert.All(nonFocusableControls, c => Assert.False(c.Focusable));
        Assert.All(ready.GetVisualDescendants().OfType<Ellipse>(), dot => Assert.False(dot.Focusable));

        // Enter activates the focused chip.
        Assert.True(chip.Focus());
        Key(window, PhysicalKey.Enter);
        Assert.False(window.IsFactoryView);
        Assert.NotNull(TryId<Border>(window, "FactoryChatContext"));

        // Dismiss, return to Factory, and verify Space also activates the chip.
        ClickButton(window, Id<Button>(window, "FactoryChatContextClose"));
        Assert.Null(TryId<Border>(window, "FactoryChatContext"));
        ClickButton(window, Id<ToggleButton>(window, "FactoryNavFactory"));
        Assert.True(window.IsFactoryView);

        var chipAgain = Id<Button>(window, "FactoryJob-weather-job-1");
        Assert.True(chipAgain.Focus());
        Key(window, PhysicalKey.Space);
        Assert.False(window.IsFactoryView);
        Assert.NotNull(TryId<Border>(window, "FactoryChatContext"));
    }

    [AvaloniaFact]
    public async Task Dismissing_banner_hides_it_and_plain_tab_toggles_create_no_banner_or_mutations()
    {
        var (window, engine) = await OpenLoadedFactoryAsync("en", dir =>
            WriteJob(dir, "weather", "job-1", "building", summary: "Build chart"));
        engine.Calls.Clear();

        // Toggle Factory -> Talk without clicking any chip: no banner and zero mutations.
        ClickButton(window, Id<ToggleButton>(window, "FactoryNavTalk"));
        Assert.False(window.IsFactoryView);
        Assert.Null(window.ActiveFactoryChatTarget);
        Assert.Null(TryId<Border>(window, "FactoryChatContext"));

        // Type unsent composer text, switch to Factory, click chip, then dismiss banner.
        Composer(window).Text = "Unsent composer message";
        ClickButton(window, Id<ToggleButton>(window, "FactoryNavFactory"));
        ClickButton(window, Id<Button>(window, "FactoryJob-weather-job-1"));
        Assert.NotNull(TryId<Border>(window, "FactoryChatContext"));

        ClickButton(window, Id<Button>(window, "FactoryChatContextClose"));
        Assert.Null(window.ActiveFactoryChatTarget);
        Assert.Null(TryId<Border>(window, "FactoryChatContext"));
        Assert.False(window.IsFactoryView);
        Assert.Equal("weather", SelectedProjectId(window));
        Assert.Equal("Unsent composer message", Composer(window).Text);

        // Zero mutation/dispatch/policy calls across toggles, chip click, and dismissal.
        var forbiddenPaths = new[]
        {
            "/api/orchestrator/ask",
            "/api/orchestrator/start",
            "/api/orchestrator/chat-mode",
            "/api/orchestrator/approve",
            "/api/orchestrator/resume",
            "/api/decisions/answer",
            "/api/decisions/delegate"
        };
        Assert.DoesNotContain(engine.Calls, c => c.Method != "GET");
        Assert.DoesNotContain(engine.Calls, c => forbiddenPaths.Any(p => c.Path.StartsWith(p, StringComparison.Ordinal)));
    }

    [AvaloniaFact]
    public async Task Chip_navigation_and_dismissal_preserve_unsent_composer_and_decision_drafts()
    {
        var (window, _) = await OpenLoadedFactoryAsync("en", dir =>
            WriteJob(dir, "weather", "job-1", "building", summary: "Build chart"));

        // Start in Talk, enter unsent composer text and a decision draft.
        ClickButton(window, Id<ToggleButton>(window, "FactoryNavTalk"));
        var composer = Composer(window);
        composer.Text = "Unsent composer note";
        var draftBox = Assert.Single(
            window.GetVisualDescendants().OfType<TextBox>(),
            box => Equals(box.Tag, ("weather", "dec-options", "draft")));
        draftBox.Text = "Unsent decision draft";

        // Navigate via Factory chip -> Talk with banner.
        ClickButton(window, Id<ToggleButton>(window, "FactoryNavFactory"));
        ClickButton(window, Id<Button>(window, "FactoryJob-weather-job-1"));

        Assert.False(window.IsFactoryView);
        Assert.NotNull(TryId<Border>(window, "FactoryChatContext"));
        Assert.Equal("Unsent composer note", Composer(window).Text);
        var restoredDraftBox = Assert.Single(
            window.GetVisualDescendants().OfType<TextBox>(),
            box => Equals(box.Tag, ("weather", "dec-options", "draft")));
        Assert.Equal("Unsent decision draft", restoredDraftBox.Text);

        // Dismiss banner and verify both drafts remain intact.
        ClickButton(window, Id<Button>(window, "FactoryChatContextClose"));
        Assert.Null(TryId<Border>(window, "FactoryChatContext"));
        Assert.Equal("Unsent composer note", Composer(window).Text);
        var afterDismissDraftBox = Assert.Single(
            window.GetVisualDescendants().OfType<TextBox>(),
            box => Equals(box.Tag, ("weather", "dec-options", "draft")));
        Assert.Equal("Unsent decision draft", afterDismissDraftBox.Text);
    }

    [AvaloniaFact]
    public async Task Unmatched_job_shows_banner_without_fabricated_items_and_refresh_does_not_steal_focus()
    {
        JsonNode EmptyThreadSnapshot()
        {
            var state = Snapshot();
            state["asks"] = new JsonArray();
            state["execution"] = new JsonObject { ["timeline"] = new JsonArray() };
            var weather = state["projects"]![0]!.AsObject();
            weather["status"] = "idle";
            weather["label"] = "Ready";
            weather["goal"] = "";
            weather.Remove("megaTaskId");
            weather.Remove("megaTask");
            weather.Remove("subTasks");
            weather.Remove("results");
            weather.Remove("openDecisions");
            weather.Remove("checkOutcomes");
            return state;
        }

        var (window, engine) = await OpenLoadedFactoryAsync("en", dir =>
            WriteJob(dir, "weather", "job-unmatched", "building", summary: "Unmatched background job"),
            EmptyThreadSnapshot);

        ClickButton(window, Id<Button>(window, "FactoryJob-weather-job-unmatched"));

        var banner = Id<Border>(window, "FactoryChatContext");
        Assert.Contains("Viewing factory job: Unmatched background job · job-unmatched", ControlText(banner));

        var thread = Assert.IsType<StackPanel>(banner.Parent);
        // Only the viewing banner and the StartCard are present; no fabricated thread item for job-unmatched.
        Assert.Equal(2, thread.Children.Count);
        var startCard = Assert.IsType<SectionCard>(thread.Children[1]);
        Assert.Single(thread.GetVisualDescendants().OfType<SectionCard>());
        Assert.DoesNotContain("job-unmatched", ControlText(startCard));

        // One-shot navigation focused the Close button; move focus to composer and refresh identically.
        var closeBtn = Id<Button>(banner, "FactoryChatContextClose");
        Assert.Same(closeBtn, window.FocusManager!.GetFocusedElement());

        var composer = Composer(window);
        Assert.True(composer.Focus());
        Settle(window);
        Assert.Same(composer, window.FocusManager!.GetFocusedElement());

        window.Show(engine.Snapshot.DeepClone());
        await window.TimedReadAsync();
        Settle(window);

        Assert.Same(composer, window.FocusManager!.GetFocusedElement());
        Assert.NotNull(TryId<Border>(window, "FactoryChatContext"));
    }

    [AvaloniaFact]
    public async Task Exact_pipeline_decision_id_is_highlighted_and_prose_mention_is_not()
    {
        JsonNode StructuredDecisionSnapshot()
        {
            var state = Snapshot();
            state["asks"] = new JsonArray(JsonNode.Parse("""
                {
                  "at": "2026-11-11T15:50:00Z",
                  "projectId": "weather",
                  "orchestratorId": "grok",
                  "question": "What happened with Build forecast widget?",
                  "answer": "I mentioned Build forecast widget in prose only."
                }
                """));
            state["projects"]![0]!["openDecisions"] = new JsonArray(
                JsonNode.Parse("""
                    {
                      "id": "pipeline:job-target:q1",
                      "projectId": "weather",
                      "at": "2026-11-11T15:56:00Z",
                      "text": "Approve pipeline step?"
                    }
                    """),
                JsonNode.Parse("""
                    {
                      "id": "dec-prose",
                      "projectId": "weather",
                      "at": "2026-11-11T15:57:00Z",
                      "text": "General note about Build forecast widget"
                    }
                    """));
            return state;
        }

        var (window, _) = await OpenLoadedFactoryAsync("en", dir =>
            WriteJob(dir, "weather", "job-target", "waiting", summary: "Build forecast widget"),
            StructuredDecisionSnapshot);

        ClickButton(window, Id<Button>(window, "FactoryJob-weather-job-target"));

        var banner = Id<Border>(window, "FactoryChatContext");
        var thread = Assert.IsType<StackPanel>(banner.Parent);
        var cards = thread.GetVisualDescendants().OfType<SectionCard>().ToArray();

        var matchedCard = Assert.Single(cards, card => ControlText(card).Contains("Approve pipeline step?", StringComparison.Ordinal));
        var proseCard = Assert.Single(cards, card => ControlText(card).Contains("General note about Build forecast widget", StringComparison.Ordinal));

        Assert.Same(Palette.Accent, matchedCard.BorderBrush);
        Assert.Same(Palette.Warn, proseCard.BorderBrush);
        // Keyboard focus lands on a real control (Close), not on the unfocusable card or a decision action.
        Assert.Same(Id<Button>(banner, "FactoryChatContextClose"), window.FocusManager!.GetFocusedElement());
        Assert.All(
            thread.GetVisualDescendants().OfType<Border>()
                .Where(b => ControlText(b).Contains("I mentioned Build forecast widget in prose only.", StringComparison.Ordinal)),
            b => Assert.NotSame(Palette.Accent, b.BorderBrush));
    }

    [AvaloniaFact]
    public async Task Stale_detached_chip_after_project_switch_does_nothing()
    {
        var (window, _) = await OpenLoadedFactoryAsync("en", dir =>
        {
            WriteJob(dir, "weather", "job-weather", "building", summary: "Weather job");
            WriteJob(dir, "notes", "job-notes", "building", summary: "Notes job");
        });

        var staleChip = Id<Button>(window, "FactoryJob-weather-job-weather");

        SelectProject(window, "notes");
        await UntilAsync(window, () => TryId<Button>(window, "FactoryJob-notes-job-notes") is not null);
        ClickButton(window, Id<Button>(window, "FactoryJob-notes-job-notes"));
        Assert.Equal("notes", SelectedProjectId(window));
        Assert.Contains("Notes job · job-notes", ControlText(Id<Border>(window, "FactoryChatContext")));

        Assert.Null(staleChip.GetVisualRoot());
        staleChip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);

        Assert.Equal("notes", SelectedProjectId(window));
        Assert.False(window.IsFactoryView);
        Assert.Equal(new FactoryChatTarget("notes", "job-notes", "Notes job"), window.ActiveFactoryChatTarget);
        Assert.Contains("Notes job · job-notes", ControlText(Id<Border>(window, "FactoryChatContext")));
    }

    [AvaloniaFact]
    public async Task Removed_project_chip_and_OpenFactoryJob_do_not_resurrect_project_or_throw()
    {
        var (window, engine) = await OpenLoadedFactoryAsync("en", dir =>
        {
            WriteJob(dir, "weather", "job-weather", "building", summary: "Weather job");
            WriteJob(dir, "notes", "job-notes", "building", summary: "Notes job");
        });

        var removedChip = Id<Button>(window, "FactoryJob-weather-job-weather");

        // Remove project "weather" from snapshot and refresh UI.
        var withoutWeather = Snapshot();
        withoutWeather["projects"]!.AsArray().RemoveAt(0);
        engine.Snapshot = withoutWeather;
        window.Show(withoutWeather);
        Settle(window);

        removedChip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);

        Assert.False(window.OpenFactoryJob("weather", "job-weather", "Weather job"));
        Settle(window);

        var projectTags = window.GetVisualDescendants().OfType<ListBox>()
            .First(lb => lb.Items.OfType<ListBoxItem>().Any(item => item.Tag is string))
            .Items.OfType<ListBoxItem>()
            .Select(item => item.Tag as string)
            .ToArray();
        Assert.DoesNotContain("weather", projectTags);
        Assert.Null(window.ActiveFactoryChatTarget);
    }

    [AvaloniaFact]
    public async Task Cross_project_OpenFactoryJob_and_project_switch_scope_and_clear_banners()
    {
        var (window, _) = await OpenLoadedFactoryAsync("en", dir =>
            WriteJob(dir, "weather", "job-a", "building", summary: "Alpha job"));

        // Open A's job banner via chip.
        ClickButton(window, Id<Button>(window, "FactoryJob-weather-job-a"));
        Assert.Contains("Alpha job · job-a", ControlText(Id<Border>(window, "FactoryChatContext")));

        // Explicit cross-project OpenFactoryJob switches to project B without leaking A's banner.
        Assert.True(window.OpenFactoryJob("notes", "job-b", "Beta job"));
        Settle(window);

        Assert.Equal("notes", SelectedProjectId(window));
        Assert.False(window.IsFactoryView);
        Assert.Equal(new FactoryChatTarget("notes", "job-b", "Beta job"), window.ActiveFactoryChatTarget);
        var bBanner = Id<Border>(window, "FactoryChatContext");
        Assert.Contains("Viewing factory job: Beta job · job-b", ControlText(bBanner));
        Assert.DoesNotContain("Alpha job", ControlText(bBanner));

        // Switching B -> A clears B's banner and shows no leaked A banner.
        SelectProject(window, "weather");
        Assert.Equal("weather", SelectedProjectId(window));
        Assert.Null(window.ActiveFactoryChatTarget);
        Assert.Null(TryId<Border>(window, "FactoryChatContext"));

        // Equal-length title change ("Alpha" -> "Bravo") repaints FactoryChatContext immediately.
        Assert.True(window.OpenFactoryJob("weather", "job-1", "Alpha"));
        Settle(window);
        Assert.Contains("Viewing factory job: Alpha · job-1", ControlText(Id<Border>(window, "FactoryChatContext")));

        Assert.True(window.OpenFactoryJob("weather", "job-1", "Bravo"));
        Settle(window);
        Assert.Contains("Viewing factory job: Bravo · job-1", ControlText(Id<Border>(window, "FactoryChatContext")));
    }

    [AvaloniaFact]
    public async Task Light_theme_with_green_accent_keeps_chip_palette_roles_and_symbols()
    {
        Palette.Apply(false, "#18181B", "green");
        Application.Current!.RequestedThemeVariant = ThemeVariant.Light;

        var (window, _) = await OpenLoadedFactoryAsync("en", dir =>
        {
            WriteJob(dir, "weather", "job-wait", "waiting", summary: "Waiting job");
            WriteJob(dir, "weather", "job-prog", "building", summary: "Building job");
            WriteJob(dir, "weather", "job-done", "merged", summary: "Done job");
            WriteJob(dir, "weather", "job-stop", "stopped", summary: "Stopped job");
        });

        void AssertChipRole(string jobId, string symbol, IBrush expectedBorder, IBrush expectedBackground)
        {
            var chip = Id<Button>(window, $"FactoryJob-weather-{jobId}");
            Assert.Equal(symbol, ChipSymbol(chip));
            Assert.Same(expectedBorder, chip.BorderBrush);
            Assert.Same(expectedBackground, chip.Background);
        }

        AssertChipRole("job-wait", "?", Palette.Warn, Palette.WarnSoft);
        AssertChipRole("job-prog", "\u25CF", Palette.Accent, Palette.AccentSoft);
        AssertChipRole("job-done", "\u2713", Palette.Good, Palette.GoodSoft);
        AssertChipRole("job-stop", "\u2014", Palette.Muted, Palette.Surface2);

        ClickButton(window, Id<Button>(window, "FactoryJob-weather-job-prog"));
        var banner = Id<Border>(window, "FactoryChatContext");
        Assert.Same(Palette.Accent, banner.BorderBrush);
        Assert.Same(Palette.AccentSoft, banner.Background);
    }
}
