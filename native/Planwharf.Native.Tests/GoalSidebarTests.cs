using System.Reflection;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;
using Path = System.IO.Path;

namespace Planwharf.Native.Tests;

public sealed class GoalSidebarTests : IDisposable
{
    readonly string language = Strings.CurrentLanguage;
    readonly bool dark = Palette.Dark;
    readonly string ink = Palette.ColorOf(Palette.Text).ToString();
    readonly string? accent = Palette.Accents.FirstOrDefault(item =>
        Color.Parse(Palette.Dark ? item.Dark : item.Light) == Palette.ColorOf(Palette.Accent)).Key;
    readonly ThemeVariant? theme = Application.Current!.RequestedThemeVariant;
    readonly bool sectionCards = Look.SectionCards;
    readonly string preferences = Prefs.File;
    readonly string directory = Path.Combine(Path.GetTempPath(), "planwharf-sidebar-" + Guid.NewGuid().ToString("N"));
    readonly Dictionary<string, string?> environment = [];
    readonly List<MainWindow> windows = [];

    public GoalSidebarTests()
    {
        Directory.CreateDirectory(directory);
        Prefs.File = Path.Combine(directory, "native-window.json");
        Isolate("PLANWHARF_DATA", Path.Combine(directory, "data"));
        Isolate("XDG_CONFIG_HOME", Path.Combine(directory, "config"));
        foreach (var name in new[] { "PLANWHARF_CAPTURE_DOCS", "PLANWHARF_CAPTURE_JOB80A",
            "PLANWHARF_CAPTURE_JOB80B", "PLANWHARF_CAPTURE_JOB80C" }) Isolate(name, "0");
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
            Directory.Delete(directory, recursive: true);
        }
    }

    MainWindow Open(JsonNode state, int width = 1920, int height = 1080)
    {
        var window = new MainWindow("sidebar-test") { MinWidth = 900, Width = width, Height = height,
            WindowState = WindowState.Normal };
        windows.Add(window);
        window.Show();
        window.Show(state);
        Settle(window);
        Assert.Equal(width, window.Bounds.Width, 1);
        Assert.Equal(height, window.Bounds.Height, 1);
        return window;
    }

    static void Settle(MainWindow window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    static T Id<T>(Control root, string id) where T : Control => Assert.Single(
        root.GetVisualDescendants().OfType<T>(), control => AutomationProperties.GetAutomationId(control) == id);
    static Border Sidebar(MainWindow window) => Id<Border>(window, "GoalSidebar");
    static T Side<T>(MainWindow window, string suffix) where T : Control => Id<T>(Sidebar(window), "GoalSidebar" + suffix);
    static string? Text(MainWindow window, string suffix) => Side<TextBlock>(window, suffix).Text;
    static TextBox Composer(MainWindow window) => Assert.Single(window.GetVisualDescendants().OfType<TextBox>(),
        box => box.Watermark == Strings.T("Write to the lead…"));
    static JsonNode Row(JsonNode state) => state["projects"]![0]!;

    // Extend unchanged chat samples locally; no real notebook or provider is involved.
    static JsonNode Snapshot()
    {
        var state = SampleState.DecisionThread();
        state["orchestratorId"] = "grok";
        state["models"] = JsonNode.Parse("""
        [ { "id":"grok", "label":"Grok 4.7", "providerId":"grok", "roles":{"orchestrator":true} },
          { "id":"opus", "label":"Opus 5.5", "providerId":"claude", "roles":{"worker":true} },
          { "id":"astra", "label":"GPT-6 Astra", "providerId":"codex", "roles":{"verifier":true} },
          { "id":"local", "label":"Local reviewer", "providerId":"unlisted", "roles":{} } ]
        """);
        var row = Row(state);
        row["goal"] = "Keep forecasts clear";
        row["status"] = "running";
        row["megaTask"]!["status"] = "RUNNING";
        row["subTasks"]![1]!["status"] = "RUNNING";
        row["subTasks"]!.AsArray().Add(new JsonObject
        {
            ["id"] = "review", ["title"] = "Review the changes", ["type"] = "AUDIT",
            ["status"] = "COMPLETE", ["assignedModelId"] = "local"
        });
        row["checkOutcomes"] = Checks();
        return state;
    }

    static JsonObject Checks(int firstExit = 0) => CheckOutcomes.Aggregate(
    [
        new JsonObject { ["command"] = "forecast checks", ["provenance"] = CheckOutcomes.Observed, ["exitCode"] = firstExit },
        new JsonObject { ["command"] = "cache checks", ["provenance"] = CheckOutcomes.Observed, ["exitCode"] = 1 },
        new JsonObject { ["command"] = "display checks", ["provenance"] = CheckOutcomes.Reported, ["status"] = "PASSED" }
    ]);

    [AvaloniaTheory]
    [InlineData("en", true)]
    [InlineData("it", true)]
    [InlineData("en", false)]
    [InlineData("it", false)]
    public void Recorded_goal_outcomes_members_and_progress_are_read_only_and_accessible(string lang, bool isDark)
    {
        Strings.CurrentLanguage = lang;
        Palette.Apply(isDark, null);
        Application.Current!.RequestedThemeVariant = isDark ? ThemeVariant.Dark : ThemeVariant.Light;
        var state = Snapshot();
        var before = state.DeepClone();
        var window = Open(state);
        Assert.True(Sidebar(window).IsEffectivelyVisible);
        Assert.Equal("Keep forecasts clear", Text(window, "Goal"));
        Assert.Equal(lang == "en" ? "Goal" : "Obiettivo", Text(window, "GoalHeading"));
        Assert.Equal(lang == "en" ? "Team" : "Squadra", Text(window, "TeamHeading"));
        Assert.Equal(lang == "en" ? "Progress" : "A che punto", Text(window, "ProgressHeading"));
        foreach (var heading in new[] { "GoalHeading", "TeamHeading", "ProgressHeading" })
            Assert.Equal(2, AutomationProperties.GetHeadingLevel(Side<TextBlock>(window, heading)));
        var statuses = lang == "en" ? new[] { "Passed", "Failed", "Unknown" }
            : new[] { "Superato", "Non superato", "Sconosciuto" };
        var labels = new[] { "forecast checks", "cache checks", "display checks" };
        var glyphs = new[] { "✓", "✗", "?" };
        var brushes = new[] { Palette.Good, Palette.Danger, Palette.Warn };
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(glyphs[i], Text(window, $"Condition{i}Glyph"));
            Assert.Equal(labels[i], Text(window, $"Condition{i}Label"));
            Assert.Equal($"{labels[i]}: {statuses[i]}", AutomationProperties.GetName(Side<Border>(window, $"Condition{i}")));
            Assert.Same(brushes[i], Side<TextBlock>(window, $"Condition{i}Glyph").Foreground);
            Assert.Equal(AccessibilityView.Raw,
                AutomationProperties.GetAccessibilityView(Side<TextBlock>(window, $"Condition{i}Glyph")));
            Assert.Equal($"{labels[i]}: {statuses[i]}",
                AutomationProperties.GetName(Side<TextBlock>(window, $"Condition{i}Label")));
        }
        var roles = lang == "en" ? new[] { "Lead", "Build", "Verify", "Review" }
            : new[] { "Lead", "Costruisce", "Controlla", "Revisione" };
        var names = new[] { "Grok 4.7", "Opus 5.5", "GPT-6 Astra", "Local reviewer" };
        var providers = new[] { "grok", "claude", "codex", "unlisted" };
        var providerNames = new[] { "Grok", "Claude", "ChatGPT", "" };
        for (var i = 0; i < names.Length; i++)
        {
            Assert.Equal($"{names[i]} · {roles[i]}", Text(window, $"Member{i}Label"));
            Assert.Equal(Palette.ColorOf(Look.ProviderColour(providers[i])),
                Palette.ColorOf(Side<Ellipse>(window, $"Member{i}Provider").Fill!));
            Assert.Equal(AccessibilityView.Raw,
                AutomationProperties.GetAccessibilityView(Side<Ellipse>(window, $"Member{i}Provider")));
            if (providerNames[i].Length > 0)
                Assert.Equal($"{names[i]} · {roles[i]} · {providerNames[i]}",
                    AutomationProperties.GetName(Side<TextBlock>(window, $"Member{i}Label")));
        }
        Assert.Equal(Palette.ColorOf(Look.ProviderColour("")),
            Palette.ColorOf(Side<Ellipse>(window, "Member3Provider").Fill!));
        Assert.Equal("●", Text(window, "StageVerifyGlyph"));
        Assert.Equal(lang == "en" ? "Verify: In progress" : "Controlla: In corso",
            AutomationProperties.GetName(Side<Grid>(window, "StageVerify")));
        Assert.Equal("✓", Text(window, "StageBuildGlyph"));
        Assert.Equal("○", Text(window, "StageDoneGlyph"));
        var stages = new[] { "Goal", "Build", "Review", "Verify", "Done" };
        var stageNames = lang == "en" ? new[] { "Goal", "Build", "Review", "Verify", "Done" }
            : new[] { "Obiettivo", "Costruisce", "Revisione", "Controlla", "Fatto" };
        for (var i = 0; i < stages.Length; i++)
        {
            var status = i == 3 ? (lang == "en" ? "In progress" : "In corso")
                : i == 4 ? (lang == "en" ? "Not started" : "Non iniziato")
                : (lang == "en" ? "Completed" : "Completato");
            Assert.Equal($"{stageNames[i]}: {status}",
                AutomationProperties.GetName(Side<Grid>(window, "Stage" + stages[i])));
            Assert.Equal(status, Text(window, "Stage" + stages[i] + "Status"));
        }
        Assert.Empty(Sidebar(window).GetVisualDescendants().OfType<TextBox>());
        Assert.Empty(Sidebar(window).GetVisualDescendants().OfType<Button>());
        Assert.True(JsonNode.DeepEquals(before, state));
    }

    static SectionCard Decision(MainWindow window) => Assert.Single(window.GetVisualDescendants().OfType<SectionCard>(),
        card => card.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Which city should appear first on the home screen?"));

    static ScrollViewer Thread(MainWindow window) => ChatCrewTests.Groups(window)[0]
        .GetVisualAncestors().OfType<ScrollViewer>().First();

    static bool SideText(MainWindow window, string text) => Sidebar(window).GetVisualDescendants()
        .OfType<TextBlock>().Any(block => block.Text == text);

    static void WithoutWork(JsonNode state)
    {
        var row = Row(state).AsObject();
        foreach (var key in new[] { "megaTask", "megaTaskId", "subTasks", "results", "checkOutcomes" }) row.Remove(key);
        row["status"] = "idle";
    }

    [AvaloniaTheory]
    [InlineData("en", "")]
    [InlineData("it", "")]
    [InlineData("en", "   ")]
    [InlineData("it", "   ")]
    [InlineData("en", PlanwharfApi.NoGoal)]
    [InlineData("it", PlanwharfApi.NoGoal)]
    public void Missing_goal_team_and_conditions_have_localized_empty_states(string lang, string goal)
    {
        Strings.CurrentLanguage = lang;
        var state = Snapshot();
        WithoutWork(state);
        Row(state)["goal"] = goal;
        state["orchestratorId"] = null;
        state["selectedOrchestratorId"] = null;
        var before = state.DeepClone();
        var window = Open(state);
        Assert.Equal(lang == "en" ? "No goal recorded" : "Nessun obiettivo registrato", Text(window, "Goal"));
        Assert.True(SideText(window, lang == "en" ? "No conditions recorded" : "Nessuna condizione registrata"));
        Assert.True(SideText(window, lang == "en" ? "No team assigned" : "Nessuna squadra assegnata"));
        foreach (var stage in new[] { "Goal", "Build", "Verify", "Done" })
        {
            Assert.Equal("○", Text(window, "Stage" + stage + "Glyph"));
            Assert.Equal(lang == "en" ? "Not started" : "Non iniziato", Text(window, "Stage" + stage + "Status"));
        }
        Assert.True(JsonNode.DeepEquals(before, state));
    }

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("it")]
    public void Finishing_steps_without_evidence_does_not_claim_verified_or_done(string lang)
    {
        Strings.CurrentLanguage = lang;
        var state = Snapshot();
        Row(state).AsObject().Remove("checkOutcomes");
        Row(state)["megaTask"]!["status"] = "COMPLETE";
        Row(state)["status"] = "complete";
        Row(state)["subTasks"]![1]!["status"] = "COMPLETE";
        var before = state.DeepClone();
        var window = Open(state);
        Assert.True(SideText(window, Strings.T("No conditions recorded")));
        Assert.Equal("●", Text(window, "StageVerifyGlyph"));
        Assert.Equal("○", Text(window, "StageDoneGlyph"));
        Assert.Equal(lang == "en" ? "Verify: Current stage" : "Controlla: Fase attuale",
            AutomationProperties.GetName(Side<Grid>(window, "StageVerify")));
        Assert.Equal(Strings.T("Finished: check the result"), Text(window, "WorkStatus"));
        Assert.True(JsonNode.DeepEquals(before, state));

        var observed = state.DeepClone();
        Row(observed)["checkOutcomes"] = CheckOutcomes.Aggregate([new JsonObject
        {
            ["command"] = "forecast checks", ["provenance"] = CheckOutcomes.Observed, ["exitCode"] = 0
        }]);
        var observedBefore = observed.DeepClone();
        window.Show(observed);
        Settle(window);
        Assert.Equal("✓", Text(window, "StageVerifyGlyph"));
        Assert.Equal("✓", Text(window, "StageDoneGlyph"));
        Assert.True(JsonNode.DeepEquals(observedBefore, observed));
    }

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("it")]
    public void Missing_model_identity_and_stale_provider_use_neutral_fallbacks(string lang)
    {
        Strings.CurrentLanguage = lang;
        var state = Snapshot();
        var step = Row(state)["subTasks"]![0]!;
        step["assignedModelId"] = "retired-model";
        step["provider"] = "claude";
        step["takeover"] = new JsonObject { ["fromModelId"] = "opus" };
        var before = state.DeepClone();
        var window = Open(state);
        Assert.Equal("retired-model · " + (lang == "en" ? "Build" : "Costruisce"), Text(window, "Member1Label"));
        Assert.Equal(Palette.ColorOf(Look.ProviderColour("")), Palette.ColorOf(Side<Ellipse>(window, "Member1Provider").Fill!));
        Assert.NotEqual(Palette.ColorOf(Look.ProviderColour("claude")), Palette.ColorOf(Side<Ellipse>(window, "Member1Provider").Fill!));
        Assert.DoesNotContain("Claude", AutomationProperties.GetName(Side<TextBlock>(window, "Member1Label")) ?? "");
        Assert.True(JsonNode.DeepEquals(before, state));

        var catalogued = state.DeepClone();
        catalogued["providers"] = new JsonArray(new JsonObject { ["id"] = "custom", ["label"] = "Recorded local lab" });
        catalogued["models"]!.AsArray().Add(new JsonObject
        {
            ["id"] = "retired-model", ["label"] = "Recovered model", ["providerId"] = "custom"
        });
        var cataloguedBefore = catalogued.DeepClone();
        window.Show(catalogued);
        Settle(window);
        Assert.Equal("Recovered model · " + Strings.T("Goal sidebar: Build"), Text(window, "Member1Label"));
        Assert.Contains("Recorded local lab", AutomationProperties.GetName(Side<TextBlock>(window, "Member1Label")));
        Assert.Equal(Palette.ColorOf(Look.ProviderColour("custom")), Palette.ColorOf(Side<Ellipse>(window, "Member1Provider").Fill!));
        Assert.True(JsonNode.DeepEquals(cataloguedBefore, catalogued));
    }

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("it")]
    public async Task Delayed_scoped_team_never_borrows_the_previous_projects_lead(string lang)
    {
        Strings.CurrentLanguage = lang;
        var state = Snapshot();
        WithoutWork(state);
        state["teamProjectId"] = "notes";
        state["orchestratorId"] = "local";
        Row(state)["orchestratorId"] = "local";
        var before = state.DeepClone();
        var window = Open(state);
        Assert.Equal("Keep forecasts clear", Text(window, "Goal"));
        Assert.True(SideText(window, lang == "en" ? "Reading this project's team…" : "Lettura della squadra del progetto…"));
        Assert.False(SideText(window, "Local reviewer · Lead"));
        Assert.False(SideText(window, Strings.T("No team assigned")));
        Assert.True(JsonNode.DeepEquals(before, state));

        var engine = new RecordingEngine(state);
        window.Connect(new PlanwharfApi(engine));
        await Refresh(window);
        var held = new TaskCompletionSource<EngineReply>();
        engine.NextSnapshot = held;
        var refreshing = Refresh(window);
        try
        {
            Assert.False(refreshing.IsCompleted);
            Assert.Equal("/api/orchestrator?readOnly=1&team=weather", engine.Calls.Last().Path);
            Assert.False(SideText(window, "Local reviewer · Lead"));
            var arrived = state.DeepClone();
            arrived["teamProjectId"] = "weather";
            arrived["orchestratorId"] = "grok";
            Row(arrived)["orchestratorId"] = "grok";
            var arrivedBefore = arrived.DeepClone();
            engine.Snapshot = arrived;
            held.SetResult(new EngineReply(200, arrived.ToJsonString()));
            await refreshing;
            Settle(window);
            Assert.Equal("Grok 4.7 · Lead", Text(window, "Member0Label"));
            Assert.False(SideText(window, Strings.T("Reading this project's team…")));
            Assert.False(SideText(window, "Local reviewer · Lead"));
            Assert.True(JsonNode.DeepEquals(arrivedBefore, arrived));
            Assert.All(engine.Calls, call => Assert.Equal("GET", call.Method));
        }
        finally { held.TrySetResult(new EngineReply(200, state.ToJsonString())); }
    }

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("it")]
    public void Equal_length_updates_reassignment_and_language_refresh_preserve_conversation_state(string lang)
    {
        Strings.CurrentLanguage = lang;
        var state = Snapshot();
        var window = Open(state, height: 750);
        ChatCrewTests.Click(ChatCrewTests.Groups(window)[0]);
        Settle(window);
        Assert.True(ChatCrewTests.VisibleText(window, "Built forecast"));
        var draft = Assert.Single(Decision(window).GetVisualDescendants().OfType<TextBox>());
        draft.Text = "  Keep Rome first  ";
        var composer = Composer(window);
        composer.Text = "Unsent message";
        Assert.True(composer.Focus());
        var scroll = Thread(window);
        Assert.True(scroll.Extent.Height > scroll.Viewport.Height + 200);
        scroll.Offset = new Vector(0, 100);
        Settle(window);
        var offset = scroll.Offset;

        void Preserved()
        {
            Settle(window);
            Assert.Same(composer, Composer(window));
            Assert.Same(composer, window.FocusManager!.GetFocusedElement());
            Assert.Equal("Unsent message", composer.Text);
            Assert.Equal("  Keep Rome first  ", Assert.Single(Decision(window).GetVisualDescendants().OfType<TextBox>()).Text);
            Assert.True(ChatCrewTests.VisibleText(window, "Built forecast"));
            Assert.Contains(Strings.T("expanded"), AutomationProperties.GetName(ChatCrewTests.Groups(window)[0]), StringComparison.OrdinalIgnoreCase);
            Assert.InRange(Math.Abs(scroll.Offset.Y - offset.Y), 0, 1);
        }

        var changed = state.DeepClone();
        Row(changed)["goal"] = "Keep forecasts clean";
        Assert.Equal(Row(state)["goal"]!.GetValue<string>().Length, Row(changed)["goal"]!.GetValue<string>().Length);
        window.Show(changed);
        Assert.Equal("Keep forecasts clean", Text(window, "Goal"));
        Preserved();
        Row(changed)["checkOutcomes"] = Checks(1);
        window.Show(changed.DeepClone());
        Assert.Equal("✗", Text(window, "Condition0Glyph"));
        Assert.Equal(Strings.Format("{0}: {1}", "forecast checks", Strings.T("Failed")),
            AutomationProperties.GetName(Side<Border>(window, "Condition0")));
        Preserved();
        Row(changed)["subTasks"]![0]!["assignedModelId"] = "local";
        window.Show(changed.DeepClone());
        Assert.DoesNotContain(Sidebar(window).GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains("Opus 5.5", StringComparison.Ordinal) == true);
        Assert.Equal("Local reviewer · " + Strings.T("Goal sidebar: Build") + ", " + Strings.T("Goal sidebar: Review"), Text(window, "Member1Label"));
        Preserved();
        Strings.CurrentLanguage = lang == "en" ? "it" : "en";
        window.Show(changed.DeepClone());
        Assert.Equal(Strings.T("Goal"), Text(window, "GoalHeading"));
        Assert.Equal(Strings.T("Goal sidebar: Team"), Text(window, "TeamHeading"));
        Assert.Contains(Strings.T("Failed"), AutomationProperties.GetName(Side<Border>(window, "Condition0")));
        Preserved();
    }

    [AvaloniaTheory]
    [InlineData("en", false)]
    [InlineData("it", false)]
    [InlineData("en", true)]
    [InlineData("it", true)]
    public void Sidebar_content_refresh_keeps_the_focused_editor_and_existing_thread_controls(string lang, bool decisionFocus)
    {
        Strings.CurrentLanguage = lang;
        var state = Snapshot();
        var window = Open(state, height: 750);
        var crew = ChatCrewTests.Groups(window)[0];
        ChatCrewTests.Click(crew);
        var card = Decision(window);
        var answer = Assert.Single(card.GetVisualDescendants().OfType<TextBox>());
        var composer = Composer(window);
        answer.Text = "  Keep Rome first  ";
        composer.Text = "Unsent composer draft";
        var editor = decisionFocus ? answer : composer;
        editor.BringIntoView();
        Settle(window);
        Assert.True(editor.Focus());
        editor.CaretIndex = 7;
        editor.SelectionStart = 2;
        editor.SelectionEnd = 7;
        var scroll = Thread(window);
        var offset = scroll.Offset;

        foreach (var update in new[] { "goal", "condition", "member" })
        {
            var changed = state.DeepClone();
            if (update == "goal") Row(changed)["goal"] = "Keep forecasts clean";
            if (update == "condition")
            {
                Row(changed)["checkOutcomes"] = CheckOutcomes.Aggregate(
                [
                    new JsonObject { ["command"] = "forecast review", ["provenance"] = CheckOutcomes.Observed, ["exitCode"] = 0 },
                    new JsonObject { ["command"] = "cache checks", ["provenance"] = CheckOutcomes.Observed, ["exitCode"] = 1 },
                    new JsonObject { ["command"] = "display checks", ["provenance"] = CheckOutcomes.Reported, ["status"] = "PASSED" }
                ]);
            }
            if (update == "member") changed["models"]![3]!["label"] = "Local assessor";
            var before = changed.DeepClone();
            window.Show(changed);
            Settle(window);
            Assert.Equal(update == "goal" ? "Keep forecasts clean" : "Keep forecasts clear", Text(window, "Goal"));
            if (update == "condition") Assert.Equal("forecast review", Text(window, "Condition0Label"));
            if (update == "member") Assert.Equal("Local assessor · " + Strings.T("Goal sidebar: Review"), Text(window, "Member3Label"));
            Assert.Same(composer, Composer(window));
            var currentAnswer = Assert.Single(Decision(window).GetVisualDescendants().OfType<TextBox>());
            var currentEditor = decisionFocus ? currentAnswer : composer;
            // Renaming an assigned member also changes the work card; goal/evidence-only
            // updates must retain the existing thread controls and selection exactly.
            if (update != "member")
            {
                Assert.Same(card, Decision(window));
                Assert.Same(answer, currentAnswer);
                Assert.Same(crew, ChatCrewTests.Groups(window)[0]);
                Assert.Equal(2, currentEditor.SelectionStart);
                Assert.Equal(7, currentEditor.SelectionEnd);
            }
            Assert.Same(currentEditor, window.FocusManager!.GetFocusedElement());
            Assert.Equal(7, currentEditor.CaretIndex);
            Assert.Equal("  Keep Rome first  ", currentAnswer.Text);
            Assert.Equal("Unsent composer draft", composer.Text);
            Assert.True(ChatCrewTests.VisibleText(window, "Built forecast"));
            Assert.InRange(Math.Abs(scroll.Offset.Y - offset.Y), 0, 1);
            Assert.True(JsonNode.DeepEquals(before, changed));
        }
    }

    static void Select(MainWindow window, string project)
    {
        var list = window.GetVisualDescendants().OfType<ListBox>().First();
        list.SelectedItem = list.Items.OfType<ListBoxItem>().Single(item => Equals(item.Tag, project));
        Settle(window);
    }

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("it")]
    public void Switching_projects_cancelling_work_and_removing_selection_do_not_leak_sidebar_data(string lang)
    {
        Strings.CurrentLanguage = lang;
        var state = Snapshot();
        state["projects"]![1]!["goal"] = "Organize recipes";
        state["projects"]![1]!["orchestratorId"] = "local";
        var before = state.DeepClone();
        var window = Open(state);
        Select(window, "notes");
        Assert.Equal("Organize recipes", Text(window, "Goal"));
        Assert.Equal("Local reviewer · Lead", Text(window, "Member0Label"));
        Assert.DoesNotContain(Sidebar(window).GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "forecast checks");
        Assert.Equal("○", Text(window, "StageVerifyGlyph"));
        Select(window, "weather");
        Assert.Equal("Keep forecasts clear", Text(window, "Goal"));
        Assert.Equal("✓", Text(window, "Condition0Glyph"));
        Assert.Equal("Grok 4.7 · Lead", Text(window, "Member0Label"));
        Assert.True(JsonNode.DeepEquals(before, state));

        var cancelled = state.DeepClone();
        Row(cancelled)["megaTask"]!["status"] = "CANCELLED";
        Row(cancelled)["status"] = "watching";
        window.Show(cancelled);
        Assert.Equal(Strings.T("Work cancelled"), Text(window, "WorkStatus"));
        Assert.DoesNotContain(Sidebar(window).GetVisualDescendants().OfType<Border>(), control =>
            AutomationProperties.GetAutomationId(control)?.StartsWith("GoalSidebarCondition", StringComparison.Ordinal) == true);
        Assert.Equal("○", Text(window, "StageVerifyGlyph"));
        Assert.DoesNotContain(Sidebar(window).GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains("Opus", StringComparison.Ordinal) == true);
        var empty = state.DeepClone();
        empty["projects"] = new JsonArray();
        window.Show(empty);
        Assert.False(Sidebar(window).IsEffectivelyVisible);
        window.Show(state.DeepClone());
        Assert.True(Sidebar(window).IsEffectivelyVisible);
        Assert.Equal("Keep forecasts clear", Text(window, "Goal"));
    }

    [AvaloniaTheory]
    [InlineData("en", 900)]
    [InlineData("it", 900)]
    [InlineData("en", 1920)]
    [InlineData("it", 1920)]
    public void Existing_side_tools_take_precedence_and_closing_them_restores_the_current_goal(string lang, int width)
    {
        Strings.CurrentLanguage = lang;
        var state = Snapshot();
        var window = Open(state, width);
        var composer = Composer(window);
        composer.Text = "Keep my draft";
        var toolPanel = (Border)typeof(MainWindow).GetField("sidePanel", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        foreach (var mode in new[] { "logs", "team", "decisions", "settings" })
        {
            window.OpenSide(mode);
            Settle(window);
            Assert.False(Sidebar(window).IsEffectivelyVisible);
            Assert.True(toolPanel.IsEffectivelyVisible);
            InBounds(toolPanel, window);
            var point = toolPanel.TranslatePoint(default, window)!.Value;
            Assert.InRange(point.X + toolPanel.Bounds.Width, window.Bounds.Width - 1, window.Bounds.Width + 1);
            var changed = state.DeepClone();
            Row(changed)["goal"] = "Goal while viewing " + mode;
            window.Show(changed);
            window.OpenSide(null);
            Settle(window);
            Assert.True(Sidebar(window).IsEffectivelyVisible);
            Assert.False(toolPanel.IsEffectivelyVisible);
            Assert.Equal("Goal while viewing " + mode, Text(window, "Goal"));
            Assert.Same(composer, Composer(window));
            Assert.Equal("Keep my draft", composer.Text);
        }
    }

    // Owner, 30 December 2026: "long and useless" was the crew's text of the goal, with its files and commits.
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_goal_is_shown_in_plain_words_and_the_crews_text_on_request(bool said)
    {
        const string goal = "Build job 80d part 2 (`g-615dd82b4c24-p2`) from refreshed `origin/main` (`f3d12c8`): add the localized, accessible button in `native/Planwharf.Native/MainWindow.cs`, `native/Planwharf.Native/MainWindow.Chat.cs` and their tests.";
        var state = Snapshot();
        Row(state)["goal"] = goal;
        JsonObject Ask(string project, string answer) => new() { ["projectId"] = project, ["question"] = "Go on", ["answer"] = answer, ["at"] = "2026-12-30T10:00:00Z" };
        state["asks"] = new JsonArray(
            Ask("weather", "In plain words: Another goal\nSuggested next goal: Something else"),
            Ask("notes", "In plain words: Another project\nSuggested next goal: " + goal),
            Ask("weather", "Here is the plan.\n\n" + (said ? "**In plain words:** We are adding a button that starts the work.\n" : "") + "Suggested next goal: " + goal));
        var window = Open(state);
        var shown = Side<TextBlock>(window, "Goal");
        Assert.Equal(said ? "We are adding a button that starts the work." : goal, shown.Text);
        if (!said) Assert.True(shown.TextLayout.TextLines.Count <= 3);
        bool Whole() => Sidebar(window).GetVisualDescendants().OfType<TextBlock>().Any(text => text != shown && text.Text == goal && text.IsEffectivelyVisible);
        Assert.False(Whole());
        var open = Sidebar(window).GetVisualDescendants().OfType<Button>().Single(button => button.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Full goal"));
        open.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.True(Whole());
        // It stays open when the sidebar is drawn again.
        Row(state)["checkOutcomes"] = Checks(1);
        window.Show(state.DeepClone());
        Settle(window);
        shown = Side<TextBlock>(window, "Goal");
        Assert.True(Whole());
    }

    // Owner, 30 December 2026: once a panel was open, nothing said how to see the goal sidebar again.
    [AvaloniaTheory]
    [InlineData("en", "Overview", 900)]
    [InlineData("it", "Riepilogo", 1920)]
    public void Overview_brings_the_goal_sidebar_back_from_any_panel(string lang, string label, int width)
    {
        Strings.CurrentLanguage = lang;
        var state = Snapshot();
        var window = Open(state, width);
        ToggleButton Overview() => window.GetVisualDescendants().OfType<ToggleButton>().Single(button =>
            button.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == label));
        void Click() { Overview().IsChecked = !Overview().IsChecked; Overview().RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); Settle(window); }
        Assert.True(Overview().IsChecked);
        InBounds(Overview(), window);
        foreach (var mode in new[] { "team", "logs", "settings" })
        {
            window.OpenSide(mode);
            Settle(window);
            Assert.False(Overview().IsChecked);
            Click();
            Assert.True(Overview().IsChecked);
            Assert.True(Sidebar(window).IsEffectivelyVisible);
        }
        // It shows the overview and never hides it.
        Click();
        Assert.True(Overview().IsChecked);
        Assert.True(Sidebar(window).IsEffectivelyVisible);
        // With no project there is nothing to show.
        var empty = state.DeepClone();
        empty["projects"] = new JsonArray();
        window.Show(empty);
        Settle(window);
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<ToggleButton>(), button => button.IsEffectivelyVisible
            && button.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == label));
    }

    sealed class RecordingEngine(JsonNode snapshot) : IEngineConnection
    {
        public JsonNode Snapshot = snapshot;
        public TaskCompletionSource<EngineReply>? NextSnapshot;
        public readonly List<(string Method, string Path, string? Body)> Calls = [];
        public Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public Task<EngineReply> SendAsync(string method, string path, string? jsonBody, CancellationToken ct = default)
        {
            Calls.Add((method, path, jsonBody));
            if (path.StartsWith("/api/orchestrator?", StringComparison.Ordinal) && NextSnapshot is { } held)
            {
                NextSnapshot = null;
                return held.Task;
            }
            return Task.FromResult(new EngineReply(200, path.StartsWith("/api/orchestrator?", StringComparison.Ordinal)
                ? Snapshot.ToJsonString() : "{}"));
        }
    }

    static Task Refresh(MainWindow window) => (Task)typeof(MainWindow)
        .GetMethod("RefreshAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
        .Invoke(window, new object[] { true, false })!;

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("it")]
    public async Task Engine_refreshes_only_read_and_rendering_never_requests_an_action_or_mutates_snapshots(string lang)
    {
        Strings.CurrentLanguage = lang;
        var state = Snapshot();
        var engine = new RecordingEngine(state);
        var original = state.DeepClone();
        var window = Open(state);
        Assert.True(JsonNode.DeepEquals(original, state));
        window.Connect(new PlanwharfApi(engine));
        engine.Calls.Clear(); // Connect performs its own initial read; exercise explicit read-only refreshes below.
        await Refresh(window);
        Assert.Contains(engine.Calls, call => call.Path == "/api/orchestrator?readOnly=1&team=weather");
        foreach (var goal in new[] { "Updated sidebar goal", "Another sidebar goal" })
        {
            var changed = state.DeepClone();
            Row(changed)["goal"] = goal;
            Row(changed)["checkOutcomes"] = Checks(1);
            var before = changed.DeepClone();
            engine.Snapshot = changed;
            await Refresh(window);
            Settle(window);
            Assert.Equal(goal, Text(window, "Goal"));
            Assert.Equal("✗", Text(window, "Condition0Glyph"));
            Assert.True(JsonNode.DeepEquals(before, changed));
            var requests = engine.Calls.Count;
            window.Show(changed.DeepClone());
            Settle(window);
            Assert.Equal(requests, engine.Calls.Count);
        }
        Assert.NotEmpty(engine.Calls);
        Assert.All(engine.Calls, call =>
        {
            Assert.Equal("GET", call.Method);
            Assert.Null(call.Body);
        });
        Assert.All(engine.Calls.Where(call => call.Path.StartsWith("/api/orchestrator?", StringComparison.Ordinal)),
            call => Assert.Equal("/api/orchestrator?readOnly=1&team=weather", call.Path));
        Assert.Empty(Sidebar(window).GetVisualDescendants().OfType<Button>());
        Assert.Empty(Sidebar(window).GetVisualDescendants().OfType<TextBox>());
    }

    static void InBounds(Control control, Visual container)
    {
        Assert.True(control.IsEffectivelyVisible && control.Bounds.Width > 0 && control.Bounds.Height > 0);
        var point = control.TranslatePoint(default, container)!.Value;
        Assert.InRange(point.X, -1, container.Bounds.Width - control.Bounds.Width + 1);
        Assert.InRange(point.Y, -1, container.Bounds.Height - control.Bounds.Height + 1);
    }

    [AvaloniaTheory]
    [InlineData("en", 900)]
    [InlineData("it", 900)]
    [InlineData("en", 1920)]
    [InlineData("it", 1920)]
    public void Review_and_verify_model_selectors_fit_their_cards_without_overlapping_badges(string lang, int width)
    {
        Strings.CurrentLanguage = lang;
        var state = Snapshot();
        Row(state)["subTasks"]![1]!["status"] = "PENDING";
        Row(state)["subTasks"]![2]!["status"] = "PENDING";
        var before = state.DeepClone();
        var window = Open(state, width);
        Assert.True(Sidebar(window).IsEffectivelyVisible);
        var chat = Thread(window);
        var viewport = Assert.Single(chat.GetVisualDescendants().OfType<ScrollContentPresenter>(), p => p.TemplatedParent == chat);
        var selectors = chat.GetVisualDescendants().OfType<ComboBox>().ToArray();
        Assert.Equal(2, selectors.Length);
        static Border StepCard(ComboBox menu) => menu.GetVisualAncestors().OfType<Border>()
            .First(border => border.CornerRadius.TopLeft == 12);
        foreach (var role in new[] { "Review", "Verify" })
        {
            // Require both role-specific controls: an empty selector query must fail.
            var menu = Assert.Single(selectors, candidate => StepCard(candidate).GetVisualDescendants()
                .OfType<TextBlock>().Any(text => text.Text == Strings.T(role)));
            var card = StepCard(menu);
            menu.BringIntoView();
            Settle(window);
            InBounds(menu, card);
            InBounds(menu, viewport);
            var menuRect = new Rect(menu.TranslatePoint(default, window)!.Value, menu.Bounds.Size);
            var outsideText = card.GetVisualDescendants().OfType<TextBlock>()
                .Where(text => text.IsEffectivelyVisible && text.Text is { Length: > 0 }
                    && text.FindAncestorOfType<ComboBox>() == null).ToArray();
            Assert.NotEmpty(outsideText);
            foreach (var text in outsideText)
            {
                var bounds = new Rect(text.TranslatePoint(default, window)!.Value, text.Bounds.Size);
                Assert.False(bounds.Intersects(menuRect.Deflate(1)),
                    $"{role} selector {menuRect} overlaps '{text.Text}' at {bounds}.");
            }
        }
        Assert.True(JsonNode.DeepEquals(before, state));
    }

    [AvaloniaTheory]
    [InlineData("en", 900)]
    [InlineData("it", 900)]
    [InlineData("en", 1920)]
    [InlineData("it", 1920)]
    public void Long_content_wraps_at_actual_window_width_and_scrolls_independently_to_reachable_progress(string lang, int width)
    {
        Strings.CurrentLanguage = lang;
        var state = Snapshot();
        Row(state)["goal"] = string.Join(" ", Enumerable.Repeat("Readable forecast goal", 12));
        Row(state)["checkOutcomes"] = CheckOutcomes.Aggregate(Enumerable.Range(0, 24).Select(index => new JsonObject
        {
            ["command"] = $"condition {index}: " + string.Join(" ", Enumerable.Repeat("forecast cache coverage", 5)),
            ["provenance"] = CheckOutcomes.Observed, ["exitCode"] = index % 2
        }));
        state["models"]![1]!["label"] = string.Join(" ", Enumerable.Repeat("Long recorded member name", 5));
        var window = Open(state, width, 750);
        Assert.Equal(width, window.Bounds.Width, 1);
        var sidebar = Sidebar(window);
        InBounds(sidebar, window);
        Assert.Equal(250, sidebar.Bounds.Width, 1);
        var composer = Composer(window);
        InBounds(composer, window);
        var chat = Thread(window);
        var sidebarPoint = sidebar.TranslatePoint(default, window)!.Value;
        var composerPoint = composer.TranslatePoint(default, window)!.Value;
        Assert.True(composerPoint.X + composer.Bounds.Width <= sidebarPoint.X + 1);
        Assert.True(composer.Bounds.Width > 150);
        var scroll = Side<ScrollViewer>(window, "Scroll");
        var viewport = Assert.Single(scroll.GetVisualDescendants().OfType<ScrollContentPresenter>());
        Assert.False(scroll.IsScrollChainingEnabled);
        Assert.Equal(ScrollBarVisibility.Disabled, scroll.HorizontalScrollBarVisibility);
        Assert.True(scroll.Focusable);
        Assert.Equal(Strings.T("Goal"), AutomationProperties.GetName(scroll));
        Assert.True(scroll.Extent.Height > scroll.Viewport.Height + 400);
        Assert.InRange(scroll.Extent.Width, 0, scroll.Viewport.Width + 1);
        Assert.Equal(TextWrapping.Wrap, Side<TextBlock>(window, "Goal").TextWrapping);
        Assert.True(Side<TextBlock>(window, "Goal").Bounds.Height > 40);
        Assert.True(Side<TextBlock>(window, "Condition0Label").Bounds.Height > 20);
        Assert.True(Side<TextBlock>(window, "Member1Label").Bounds.Height > 40);
        InBounds(Side<TextBlock>(window, "GoalHeading"), viewport);

        chat.Offset = new Vector(0, 100);
        Settle(window);
        var chatOffset = chat.Offset;
        Assert.True(chatOffset.Y > 0);
        Assert.True(scroll.Focus());
        window.KeyPressQwerty(PhysicalKey.PageDown, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.PageDown, RawInputModifiers.None);
        Settle(window);
        Assert.True(scroll.Offset.Y > 0);
        Assert.Equal(chatOffset, chat.Offset);
        foreach (var suffix in new[] { "Condition23", "Member1", "ProgressHeading", "StageDone" })
        {
            var target = Id<Control>(sidebar, "GoalSidebar" + suffix);
            target.BringIntoView();
            Settle(window);
            InBounds(target, viewport);
            Assert.Equal(chatOffset, chat.Offset);
        }
        var sideOffset = scroll.Offset;
        window.KeyPressQwerty(PhysicalKey.PageUp, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.PageUp, RawInputModifiers.None);
        Settle(window);
        Assert.True(scroll.Offset.Y < sideOffset.Y);
        Assert.Equal(chatOffset, chat.Offset);

        scroll.Offset = new Vector(0, 200);
        Settle(window);
        sideOffset = scroll.Offset;
        var refreshed = state.DeepClone();
        Row(refreshed)["goal"] = Row(state)["goal"]!.GetValue<string>().Replace("Readable", "Detailed", StringComparison.Ordinal);
        var before = refreshed.DeepClone();
        window.Show(refreshed);
        Settle(window);
        Assert.InRange(Math.Abs(scroll.Offset.Y - sideOffset.Y), 0, 1);
        Assert.Equal(chatOffset, chat.Offset);
        Assert.True(JsonNode.DeepEquals(before, refreshed));
        sideOffset = scroll.Offset;
        chat.Offset = new Vector(0, 0);
        Settle(window);
        Assert.Equal(0, chat.Offset.Y);
        Assert.Equal(sideOffset, scroll.Offset);
        chat.ScrollToEnd();
        Settle(window);
        Assert.True(chat.Offset.Y > 0);
        Assert.Equal(sideOffset, scroll.Offset);
        InBounds(composer, window);

        Select(window, "notes");
        Assert.Equal(0, scroll.Offset.Y);
        Select(window, "weather");
        Assert.Equal(0, scroll.Offset.Y);
    }
}
