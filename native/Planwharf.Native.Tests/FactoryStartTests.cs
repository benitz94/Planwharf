using System.Text.Json.Nodes;
using Avalonia;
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

    [AvaloniaFact]
    public async Task Stopping_right_after_the_first_running_read_clears_the_start_lock_for_a_new_start()
    {
        var state = ReadyState();
        var engine = new RecordingEngine(state);
        var window = Open(state);
        window.Connect(new PlanwharfApi(engine));
        engine.Calls.Clear();

        // First post-start refresh returns StopTheCrew immediately (generation == snapshotRequestGeneration + 1).
        engine.OnPost = (path, _) =>
        {
            if (path == "/api/orchestrator/autonomy")
                engine.Snapshot = RunningState(enabled: true);
            return null;
        };

        SidebarStart(window).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => engine.Calls.Any(c => c.Method == "POST" && c.Path == "/api/orchestrator/autonomy")
            && ProjectViews.Project(CurrentSnapshot(window), "weather")?.Action == CrewAction.StopTheCrew);
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), candidate =>
            AutomationProperties.GetAutomationId(candidate) == "GoalSidebarStart");

        // Now stop immediately, before another poll tick arrives.
        engine.OnPost = (path, _) =>
        {
            if (path == "/api/orchestrator/autonomy")
                engine.Snapshot = ReadyState();
            return null;
        };
        FooterAction(window).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => ProjectViews.Project(CurrentSnapshot(window), "weather")?.Action == CrewAction.LetTheCrewDoIt);
        Dispatcher.UIThread.RunJobs();

        var restart = SidebarStart(window);
        Assert.True(restart.IsEnabled);
        Assert.True(FooterAction(window).IsEnabled);
    }

    [AvaloniaFact]
    public async Task Removed_project_clears_its_start_lock_without_borrowing_another_projects_action()
    {
        var state = ReadyState();
        var engine = new RecordingEngine(state);
        var window = Open(state);
        window.Connect(new PlanwharfApi(engine));
        engine.Calls.Clear();

        SidebarStart(window).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => engine.Calls.Any(c => c.Method == "POST" && c.Path == "/api/orchestrator/autonomy"));
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), candidate =>
            AutomationProperties.GetAutomationId(candidate) == "GoalSidebarStart");

        // A snapshot where "weather" vanished and only ready "notes" remains must clear weather's lock.
        var withoutWeather = ReadyState();
        var projects = withoutWeather["projects"]!.AsArray();
        var notes = projects[1]!.DeepClone();
        notes["folder"] = Path.Combine(Path.GetTempPath(), "planwharf-notes");
        notes["goal"] = "Organize notes";
        notes["goalStarted"] = false;
        notes["status"] = "idle";
        withoutWeather["projects"] = new JsonArray(notes);
        withoutWeather["teamProjectId"] = "notes";
        engine.Snapshot = withoutWeather;
        await Refresh(window);

        var locks = (Dictionary<string, long>)typeof(MainWindow)
            .GetField("startsAwaitingRead", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(window)!;
        Assert.False(locks.ContainsKey("weather"));
    }

    [AvaloniaFact]
    public async Task Rapid_double_click_sends_only_one_start_sequence()
    {
        var state = ReadyState();
        var gate = new TaskCompletionSource<EngineReply>();
        var engine = new RecordingEngine(state)
        {
            OnPost = (path, _) => path == "/api/orchestrator/mode" ? gate.Task : null
        };
        var window = Open(state);
        window.Connect(new PlanwharfApi(engine));
        engine.Calls.Clear();

        var button = SidebarStart(window);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(button.IsEnabled);
        // Simulate a programmatic click bypassing IsEnabled while the first request is in flight.
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Single(engine.Calls, c => c.Method == "POST" && c.Path == "/api/orchestrator/mode");

        gate.SetResult(new EngineReply(200, "{}"));
        await Until(() => engine.Calls.Any(c => c.Method == "POST" && c.Path == "/api/orchestrator/autonomy"));
        Assert.Single(engine.Calls, c => c.Method == "POST" && c.Path == "/api/orchestrator/mode");
        Assert.Single(engine.Calls, c => c.Method == "POST" && c.Path == "/api/orchestrator/autonomy");
    }

    [AvaloniaFact]
    public async Task Stale_button_and_hidden_sidebar_cannot_start_work()
    {
        var state = ReadyState();
        var engine = new RecordingEngine(state);
        var window = Open(state);
        window.Connect(new PlanwharfApi(engine));
        engine.Calls.Clear();

        var original = SidebarStart(window);
        window.OpenSide("team");
        Dispatcher.UIThread.RunJobs();
        Assert.False(await InvokeSidebarStart(window, original, "weather"));
        Assert.DoesNotContain(engine.Calls, c => c.Method == "POST");

        window.OpenSide(null);
        Dispatcher.UIThread.RunJobs();
        Assert.False(await InvokeSidebarStart(window, new Button(), "weather"));
        Assert.DoesNotContain(engine.Calls, c => c.Method == "POST");
    }

    [AvaloniaFact]
    public async Task Shared_eligibility_gates_hide_sidebar_start_and_disable_footer_start()
    {
        var state = ReadyState();
        // 1. modelsChecking == true
        state["modelsChecking"] = true;
        var window = Open(state);
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), b =>
            AutomationProperties.GetAutomationId(b) == "GoalSidebarStart");
        Assert.False(FooterAction(window).IsEnabled);

        // 2. TeamRead == false (team belongs to another project)
        state = ReadyState();
        state["teamProjectId"] = "notes";
        window.Show(state);
        Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), b =>
            AutomationProperties.GetAutomationId(b) == "GoalSidebarStart");
        Assert.False(FooterAction(window).IsEnabled);

        // 3. chatMode == "talk" -> CrewAction.None
        state = ReadyState();
        state["projects"]![0]!["chatMode"] = "talk";
        window.Show(state);
        Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), b =>
            AutomationProperties.GetAutomationId(b) == "GoalSidebarStart");
        Assert.False(FooterAction(window).IsEffectivelyVisible);

        // 4. savingChatPolicy blocks only the targeted project, not another project
        state = ReadyState();
        var second = state["projects"]![1]!.AsObject();
        second["folder"] = Path.Combine(Path.GetTempPath(), "planwharf-notes");
        second["goal"] = "Organize notes";
        second["goalStarted"] = false;
        second["status"] = "idle";
        second["chatMode"] = "plan";
        state["teamProjectId"] = "weather";
        window.Show(state);
        Dispatcher.UIThread.RunJobs();
        var saving = (List<string>)typeof(MainWindow)
            .GetField("savingChatPolicy", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(window)!;
        saving.Add("weather");
        window.Show(state);
        Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), b =>
            AutomationProperties.GetAutomationId(b) == "GoalSidebarStart");
        Assert.False(FooterAction(window).IsEnabled);

        var list = window.GetVisualDescendants().OfType<ListBox>().First();
        var notesState = state.DeepClone();
        notesState["teamProjectId"] = "notes";
        window.Show(notesState);
        list.SelectedItem = list.Items.OfType<ListBoxItem>().Single(item => Equals(item.Tag, "notes"));
        Dispatcher.UIThread.RunJobs();
        Assert.True(SidebarStart(window).IsEnabled);
        Assert.True(FooterAction(window).IsEnabled);

        // Clicking stale actionButton after switching away cannot start weather.
        var engine = new RecordingEngine(notesState);
        window.Connect(new PlanwharfApi(engine));
        engine.Calls.Clear();
        Assert.False(await InvokeAct(window, "weather", CrewAction.LetTheCrewDoIt));
        Assert.DoesNotContain(engine.Calls, c => c.Method == "POST");
    }

    [AvaloniaFact]
    public async Task Start_errors_and_ok_false_keep_the_start_button_retryable()
    {
        var state = ReadyState();
        state["mode"] = "auto";
        var mode = 0;
        var engine = new RecordingEngine(state)
        {
            OnPost = (path, _) =>
            {
                if (path != "/api/orchestrator/autonomy") return null;
                mode++;
                if (mode == 1) return Task.FromResult(new EngineReply(200, """{"ok":false,"reason":"Tools missing"}"""));
                if (mode == 2) return Task.FromResult(new EngineReply(500, """{"error":"Server boom"}"""));
                return null;
            }
        };
        var window = Open(state);
        window.Connect(new PlanwharfApi(engine));
        engine.Calls.Clear();

        // First attempt: HTTP 200 ok:false
        SidebarStart(window).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => mode == 1 && SidebarStart(window).IsEnabled);
        Assert.Equal("Tools missing", Hint(window).Text);
        // mode was already "auto", so /api/orchestrator/mode must not be called.
        Assert.DoesNotContain(engine.Calls, c => c.Method == "POST" && c.Path == "/api/orchestrator/mode");

        // Second attempt: HTTP 500
        SidebarStart(window).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => mode == 2 && SidebarStart(window).IsEnabled);
        Assert.Equal("Server boom", Hint(window).Text);

        // Third attempt: succeeds and locks against stale idle refresh.
        SidebarStart(window).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => mode == 3 && !window.GetVisualDescendants().OfType<Button>().Any(b =>
            AutomationProperties.GetAutomationId(b) == "GoalSidebarStart" && b.IsEnabled));
    }

    [AvaloniaFact]
    public async Task Failed_refresh_after_start_keeps_the_duplicate_start_lock()
    {
        var state = ReadyState();
        var failReads = false;
        var engine = new RecordingEngine(state)
        {
            OnGet = path => failReads && path.StartsWith("/api/orchestrator?", StringComparison.Ordinal)
                ? Task.FromResult(new EngineReply(500, """{"error":"offline"}"""))
                : null,
            OnPost = (path, _) =>
            {
                if (path == "/api/orchestrator/autonomy") failReads = true;
                return null;
            }
        };
        var window = Open(state);
        window.Connect(new PlanwharfApi(engine));
        engine.Calls.Clear();

        SidebarStart(window).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => engine.Calls.Any(c => c.Method == "POST" && c.Path == "/api/orchestrator/autonomy") && !IsBusy(window));

        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), b =>
            AutomationProperties.GetAutomationId(b) == "GoalSidebarStart" && b.IsEnabled);
        Assert.False(FooterAction(window).IsEnabled);
    }

    [AvaloniaFact]
    public async Task Suggested_goal_confirmation_and_provider_consent_preserve_guards()
    {
        // 1. Cancel suggestion dialog -> zero POSTs, button remains retryable.
        var state = SuggestedState();
        var engine = new RecordingEngine(state);
        var window = Open(state);
        window.Connect(new PlanwharfApi(engine));
        engine.Calls.Clear();

        var click = InvokeSidebarStart(window, SidebarStart(window), "weather");
        var cancelDialog = await WaitForDialog(window);
        DialogButton(cancelDialog, Strings.T("No")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(await click);
        Assert.DoesNotContain(engine.Calls, c => c.Method == "POST");
        Assert.True(SidebarStart(window).IsEnabled);

        // 2. Accept suggestion, then cancel provider consent -> only goal save runs, no policy/mode/autonomy.
        state = SuggestedState(twoConsentProviders: true);
        engine = new RecordingEngine(state)
        {
            OnPost = (path, _) =>
            {
                if (path == "/api/revisions")
                {
                    var saved = state.DeepClone();
                    saved["projects"]![0]!["goal"] = "Add hourly wind alerts";
                    engine.Snapshot = saved;
                }
                return null;
            }
        };
        window.Show(state);
        window.Connect(new PlanwharfApi(engine));
        Dispatcher.UIThread.RunJobs();
        engine.Calls.Clear();

        click = InvokeSidebarStart(window, SidebarStart(window), "weather");
        var startDialog = await WaitForDialog(window);
        DialogButton(startDialog, Strings.T("Start")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var consentDialog = await WaitForDialog(window);
        DialogButton(consentDialog, Strings.T("Cancel")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(await click);
        Assert.DoesNotContain(engine.Calls, c => c.Method == "POST" && c.Path == "/api/providers/policy");
        Assert.DoesNotContain(engine.Calls, c => c.Method == "POST" && c.Path == "/api/orchestrator/mode");
        Assert.DoesNotContain(engine.Calls, c => c.Method == "POST" && c.Path == "/api/orchestrator/autonomy");
    }

    [AvaloniaFact]
    public async Task Consent_loop_stops_when_project_becomes_ineligible_after_first_provider()
    {
        var state = SuggestedState(twoConsentProviders: true);
        var policyCalls = 0;
        MainWindow? active = null;
        var engine = new RecordingEngine(state)
        {
            OnPost = (path, _) =>
            {
                if (path != "/api/providers/policy") return null;
                policyCalls++;
                if (policyCalls == 1 && active != null)
                {
                    var saving = (List<string>)typeof(MainWindow)
                        .GetField("savingChatPolicy", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                        .GetValue(active)!;
                    saving.Add("weather");
                }
                return null;
            }
        };
        var window = Open(state);
        active = window;
        window.Connect(new PlanwharfApi(engine));
        engine.Calls.Clear();

        var click = InvokeSidebarStart(window, SidebarStart(window), "weather");
        var startDialog = await WaitForDialog(window);
        DialogButton(startDialog, Strings.T("Start")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var consentDialog = await WaitForDialog(window);
        DialogButton(consentDialog, Strings.T("Allow ") + "Grok" + Strings.T(" and ") + "Claude")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(await click);

        Assert.Equal(1, policyCalls);
        Assert.DoesNotContain(engine.Calls, c => c.Method == "POST" && c.Path == "/api/orchestrator/mode");
        Assert.DoesNotContain(engine.Calls, c => c.Method == "POST" && c.Path == "/api/orchestrator/autonomy");
    }

    [AvaloniaFact]
    public async Task Suggested_goal_happy_path_keeps_eligibility_after_save_and_consent_refresh()
    {
        var state = SuggestedState(twoConsentProviders: true);
        var current = state.DeepClone();
        var engine = new RecordingEngine(current);
        engine.OnPost = (path, _) =>
        {
            if (path == "/api/revisions")
            {
                current["projects"]![0]!["goal"] = "Add hourly wind alerts";
            }
            else if (path == "/api/providers/policy")
            {
                foreach (var model in current["models"]!.AsArray()) model!["alwaysApprove"] = true;
                foreach (var provider in current["providers"]!.AsArray()) provider!["policy"]!["alwaysApprove"] = true;
            }
            else if (path == "/api/orchestrator/mode")
            {
                current["mode"] = "auto";
            }
            else if (path == "/api/orchestrator/autonomy")
            {
                current["projects"]![0]!["status"] = "running";
                current["projects"]![0]!["megaTask"]!["status"] = "RUNNING";
                current["autonomy"]!["weather"]!["enabled"] = true;
                current["autonomy"]!["weather"]!["stopReason"] = null;
            }
            engine.Snapshot = current.DeepClone();
            return null;
        };
        var window = Open(state);
        window.Connect(new PlanwharfApi(engine));
        engine.Calls.Clear();

        var click = InvokeSidebarStart(window, SidebarStart(window), "weather");
        var startDialog = await WaitForDialog(window);
        DialogButton(startDialog, Strings.T("Start")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var consentDialog = await WaitForDialog(window);
        DialogButton(consentDialog, Strings.T("Allow ") + "Grok" + Strings.T(" and ") + "Claude")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(await click);

        Assert.Equal(
            [
                "/api/revisions",
                "/api/providers/policy",
                "/api/providers/policy",
                "/api/orchestrator/mode",
                "/api/orchestrator/autonomy"
            ],
            engine.Calls.Where(c => c.Method == "POST").Select(c => c.Path));
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), b =>
            AutomationProperties.GetAutomationId(b) == "GoalSidebarStart");
    }

    [AvaloniaFact]
    public async Task Resume_confirmation_preserves_cancel_and_project_switch_guards()
    {
        var state = ReadyState();
        var project = state["projects"]![0]!.AsObject();
        project["status"] = "stopped";
        project["canResume"] = true;
        project["megaTask"]!["status"] = "STOPPED";
        var resumeCalls = new List<string?>();
        var engine = new RecordingEngine(state)
        {
            OnPost = (path, body) =>
            {
                if (path != "/api/orchestrator/resume") return null;
                resumeCalls.Add(body);
                return resumeCalls.Count == 1
                    ? Task.FromResult(new EngineReply(409, """{"requiresConfirmation":true,"diff":{"changes":["README.md"]}}"""))
                    : Task.FromResult(new EngineReply(200, "{}"));
            }
        };
        var window = Open(state);
        window.Connect(new PlanwharfApi(engine));
        engine.Calls.Clear();

        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), b =>
            AutomationProperties.GetAutomationId(b) == "GoalSidebarStart");

        // Cancel confirmation -> confirmChanges is never sent.
        var resume = InvokeAct(window, "weather", CrewAction.Resume);
        var dialog = await WaitForDialog(window);
        DialogButton(dialog, Strings.T("No")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await resume;
        Assert.Single(resumeCalls);
        Assert.DoesNotContain("confirmChanges", resumeCalls[0] ?? "", StringComparison.Ordinal);

        // Confirm after project switch -> confirmChanges is not sent for the old project.
        resumeCalls.Clear();
        resume = InvokeAct(window, "weather", CrewAction.Resume);
        dialog = await WaitForDialog(window);
        var list = window.GetVisualDescendants().OfType<ListBox>().First();
        list.SelectedItem = list.Items.OfType<ListBoxItem>().Single(item => Equals(item.Tag, "notes"));
        Dispatcher.UIThread.RunJobs();
        DialogButton(dialog, Strings.T("Resume")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await resume;
        Assert.Single(resumeCalls);
        Assert.DoesNotContain("confirmChanges", resumeCalls[0] ?? "", StringComparison.Ordinal);
    }

    [AvaloniaTheory]
    [InlineData("en", "Put it in the factory")]
    [InlineData("it", "Mettilo in fabbrica")]
    public void Narrow_window_fits_wrapped_sidebar_start_button(string language, string label)
    {
        Strings.CurrentLanguage = language;
        var window = Open(ReadyState(), width: 900, height: 1080);
        var sidebar = Assert.Single(window.GetVisualDescendants().OfType<Border>(), b =>
            AutomationProperties.GetAutomationId(b) == "GoalSidebar");
        var button = SidebarStart(window);
        Assert.Equal(label, Text(button));
        Assert.Equal(label, AutomationProperties.GetName(button));
        Assert.True(button.MinHeight >= 44);
        Assert.True(button.Focusable);
        var point = button.TranslatePoint(default, sidebar)!.Value;
        Assert.InRange(point.X, -1, sidebar.Bounds.Width - button.Bounds.Width + 1);
        Assert.InRange(point.Y, -1, sidebar.Bounds.Height - button.Bounds.Height + 1);
    }

    static JsonNode SuggestedState(bool twoConsentProviders = false)
    {
        var state = ReadyState();
        var project = state["projects"]![0]!.AsObject();
        project["goal"] = PlanwharfApi.NoGoal;
        project["goalStarted"] = false;
        state["asks"] = new JsonArray(new JsonObject
        {
            ["projectId"] = "weather",
            ["orchestratorId"] = "grok",
            ["question"] = "What should we add next?",
            ["answer"] = "Suggested next goal: Add hourly wind alerts",
            ["at"] = DateTimeOffset.UtcNow.AddMinutes(5).ToString("o")
        });
        if (twoConsentProviders)
        {
            state["models"] = JsonNode.Parse("""
            [
              { "id": "grok", "label": "Grok 4.7", "providerId": "grok", "adapter": "grok", "roles": { "orchestrator": true, "verifier": true }, "alwaysApprove": false },
              { "id": "opus", "label": "Opus 5.5", "providerId": "claude", "adapter": "claude", "roles": { "worker": true }, "alwaysApprove": false }
            ]
            """);
            state["providers"] = JsonNode.Parse("""
            [
              { "id": "claude", "label": "Claude", "adapter": "claude", "policy": { "alwaysApprove": false }, "models": [ {} ] },
              { "id": "grok", "label": "Grok", "adapter": "grok", "policy": { "alwaysApprove": false }, "models": [ {} ] }
            ]
            """);
        }
        return state;
    }

    static async Task<ConfirmDialog> WaitForDialog(MainWindow window)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            Dispatcher.UIThread.RunJobs();
            if (window.OwnedWindows.OfType<ConfirmDialog>().FirstOrDefault() is { } dialog) return dialog;
            await Task.Delay(10);
        }
        throw new TimeoutException("Expected ConfirmDialog to open.");
    }

    static Button DialogButton(ConfirmDialog dialog, string label) =>
        Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), b => Text(b) == label);

    static Button SidebarStart(MainWindow window) => Assert.Single(window.GetVisualDescendants().OfType<Button>(), candidate =>
        AutomationProperties.GetAutomationId(candidate) == "GoalSidebarStart");

    static Button FooterAction(MainWindow window) => (Button)typeof(MainWindow)
        .GetField("actionButton", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
        .GetValue(window)!;

    static TextBlock Hint(MainWindow window) => (TextBlock)typeof(MainWindow)
        .GetField("hint", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
        .GetValue(window)!;

    static bool IsBusy(MainWindow window) => (bool)typeof(MainWindow)
        .GetField("busy", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
        .GetValue(window)!;

    static JsonNode CurrentSnapshot(MainWindow window) => (JsonNode)typeof(MainWindow)
        .GetField("snapshot", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
        .GetValue(window)!;

    static Task<bool> InvokeSidebarStart(MainWindow window, Button button, string projectId) => (Task<bool>)typeof(MainWindow)
        .GetMethod("StartFromGoalSidebarAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
        .Invoke(window, new object[] { button, projectId })!;

    static Task<bool> InvokeAct(MainWindow window, string projectId, CrewAction action) => (Task<bool>)typeof(MainWindow)
        .GetMethod("ActAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
        .Invoke(window, new object[] { projectId, action })!;

    static JsonNode RunningState(bool enabled)
    {
        var state = ReadyState();
        var project = state["projects"]![0]!.AsObject();
        project["status"] = "running";
        project["megaTask"]!["status"] = "RUNNING";
        project["subTasks"]![0]!["status"] = "RUNNING";
        state["autonomy"]!["weather"]!["enabled"] = enabled;
        state["autonomy"]!["weather"]!["stopReason"] = null;
        return state;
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

    MainWindow Open(JsonNode state, int width = 1360, int height = 860)
    {
        var window = new MainWindow("factory-start-test") { Width = width, Height = height };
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
        public Func<string, string?, Task<EngineReply>?>? OnPost;
        public Func<string, Task<EngineReply>?>? OnGet;
        public readonly List<(string Method, string Path, string? Body)> Calls = [];

        public Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task<EngineReply> SendAsync(string method, string path, string? jsonBody, CancellationToken ct = default)
        {
            Calls.Add((method, path, jsonBody));
            if (method == "POST" && OnPost?.Invoke(path, jsonBody) is { } postReply) return postReply;
            if (method == "GET" && OnGet?.Invoke(path) is { } getReply) return getReply;
            return Task.FromResult(new EngineReply(200,
                path.StartsWith("/api/orchestrator?", StringComparison.Ordinal) ? Snapshot.ToJsonString() : "{}"));
        }
    }
}
