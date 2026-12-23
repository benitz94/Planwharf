using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.Text.Json.Nodes;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public class ChatCrewTests
{
    internal static Button[] Groups(MainWindow window) => window.GetVisualDescendants().OfType<Button>()
        .Where(b => b.Tag is string tag && tag.StartsWith("crew:", StringComparison.Ordinal)).ToArray();
    internal static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    internal static bool VisibleText(MainWindow window, string text) => window.GetVisualDescendants().OfType<TextBlock>()
        .Any(t => t.IsEffectivelyVisible && (t.Text == text || string.Concat(t.Inlines?.OfType<Avalonia.Controls.Documents.Run>().Select(r => r.Text) ?? []) == text));

    static TextBox Composer(MainWindow window) => Assert.Single(window.GetVisualDescendants().OfType<TextBox>(),
        box => box.Watermark == Strings.T("Write to the lead…"));

    static void PressSpace(MainWindow window)
    {
        window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
    }

    [AvaloniaFact]
    public void Reading_the_active_team_updates_the_thread_and_preserves_crew_expansion_and_draft()
    {
        var old = Strings.CurrentLanguage;
        Strings.CurrentLanguage = "en";
        var window = new MainWindow("test") { Width = 1920, Height = 1080 };
        window.Show();
        try
        {
            var state = SampleState.CrewConversation();
            state["asks"]!.AsArray().Clear();
            state["selectedOrchestratorId"] = null;
            state["orchestratorId"] = null;
            state["teamProjectId"] = "notes";
            window.Show(state);
            Assert.False(VisibleText(window, "Welcome aboard, captain"));
            Click(Assert.Single(Groups(window)));
            Assert.True(VisibleText(window, "Built forecast"));
            Composer(window).Text = "Keep this unsent draft";

            var activeTeam = state.DeepClone();
            activeTeam["teamProjectId"] = "weather";
            window.Show(activeTeam);
            Assert.True(VisibleText(window, "Welcome aboard, captain"));
            Assert.True(VisibleText(window, "Built forecast"));
            Assert.Equal("Keep this unsent draft", Composer(window).Text);
        }
        finally { window.Close(); Strings.CurrentLanguage = old; }
    }

    [AvaloniaFact]
    public void Composer_and_groups_are_localized_and_toggle_with_keyboard()
    {
        var old = Strings.CurrentLanguage;
        try
        {
            foreach (var language in new[] { "en", "it" })
            {
                Strings.CurrentLanguage = language;
                var window = new MainWindow("test") { Width = 1920, Height = 1080 };
                window.Show();
                try
                {
                    var watermark = language == "en" ? "Write to the lead…" : "Scrivi al lead…";
                    Assert.Equal(watermark, Composer(window).Watermark);
                    window.Show(SampleState.Working());
                    Assert.Equal(watermark, Composer(window).Watermark);
                    window.Show(SampleState.CrewConversation());
                    window.UpdateLayout();
                    Assert.Equal(watermark, Composer(window).Watermark);
                    var groups = Groups(window);
                    Assert.Equal(2, groups.Length);
                    Assert.Equal(language == "en" ? "2 exchanges in the crew, collapsed" : "2 scambi nella squadra, compresso",
                        AutomationProperties.GetName(groups[0]));
                    Assert.Equal(language == "en" ? "1 exchange in the crew, collapsed" : "1 scambio nella squadra, compresso",
                        AutomationProperties.GetName(groups[1]));
                    Assert.False(VisibleText(window, "Built forecast"));
                    Assert.True(groups[0].Focusable);
                    Assert.True(groups[0].Focus());
                    PressSpace(window);
                    window.UpdateLayout();
                    Assert.True(VisibleText(window, "Built forecast"));
                    Assert.True(groups[0].IsFocused);
                    Assert.Contains(language == "en" ? "expanded" : "espanso", AutomationProperties.GetName(groups[0]));
                    Assert.True(VisibleText(window, "Opus 5.5"));
                    Assert.True(VisibleText(window, "GPT-6 Astra"));
                    Click(groups[1]);
                    Assert.True(VisibleText(window, language == "en" ? "Crew member" : "Membro della squadra"));
                }
                finally { window.Close(); }
            }
        }
        finally { Strings.CurrentLanguage = old; }
    }

    [AvaloniaFact]
    public void Toggling_and_refreshing_an_in_view_group_keep_focus_and_scroll()
    {
        var old = Strings.CurrentLanguage;
        Strings.CurrentLanguage = "en";
        var window = new MainWindow("test") { Width = 1360, Height = 750 };
        window.Show();
        try
        {
            var state = SampleState.CrewConversation();
            for (var index = 0; index < 12; index++)
                state["asks"]!.AsArray().Add(new JsonObject
                {
                    ["at"] = new DateTimeOffset(2026, 11, 11, 16, index, 0, TimeSpan.Zero).ToString("O"),
                    ["projectId"] = "weather",
                    ["question"] = $"Follow-up {index + 1}",
                    ["answer"] = "The forecast is ready."
                });
            window.Show(state);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var group = Groups(window)[0];
            var scroll = group.GetVisualAncestors().OfType<ScrollViewer>().First();
            scroll.Offset = new Vector(0, 80);
            window.UpdateLayout();
            Assert.True(group.Focus());
            window.UpdateLayout();
            Assert.Equal(80, scroll.Offset.Y, 1);
            var before = group.TranslatePoint(default, scroll)!.Value.Y;
            Assert.InRange(before, 0, scroll.Viewport.Height - group.Bounds.Height);

            PressSpace(window);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.True(group.IsFocused);
            Assert.True(VisibleText(window, "Built forecast"));
            Assert.Equal(80, scroll.Offset.Y, 1);
            Assert.InRange(group.TranslatePoint(default, scroll)!.Value.Y, before - 1, before + 1);

            var fresh = state.DeepClone();
            fresh["execution"]!["timeline"]![0]!["summary"] = "Fixed forecast";
            window.Show(fresh);
            var next = fresh.DeepClone();
            next["execution"]!["timeline"]![0]!["summary"] = "Saved forecast";
            window.Show(next);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var refreshed = Groups(window)[0];
            Assert.NotSame(group, refreshed);
            Assert.Equal(group.Tag, refreshed.Tag);
            Assert.True(refreshed.IsFocused);
            Assert.InRange(refreshed.TranslatePoint(default, scroll)!.Value.Y, before - 1, before + 1);
            Assert.True(VisibleText(window, "Saved forecast"));

            PressSpace(window);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.True(refreshed.IsFocused);
            Assert.False(VisibleText(window, "Saved forecast"));
            Assert.Equal(80, scroll.Offset.Y, 1);
        }
        finally { window.Close(); Strings.CurrentLanguage = old; }
    }

    [AvaloniaFact]
    public void Expanding_a_group_near_the_bottom_does_not_follow_the_end_of_the_thread()
    {
        var window = new MainWindow("test") { Width = 1360, Height = 560 };
        window.Show();
        try
        {
            window.Show(SampleState.CrewConversation());
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var group = Groups(window)[1];
            var scroll = group.GetVisualAncestors().OfType<ScrollViewer>().First();
            var end = scroll.Extent.Height - scroll.Viewport.Height;
            Assert.True(end > 60);
            scroll.Offset = new Vector(0, end - 60);
            window.UpdateLayout();
            Assert.True(group.Focus());
            var offset = scroll.Offset.Y;
            Assert.InRange(end - offset, 40, 100);
            Assert.InRange(group.TranslatePoint(default, scroll)!.Value.Y, 0, scroll.Viewport.Height - group.Bounds.Height);

            PressSpace(window);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.True(group.IsFocused);
            Assert.True(VisibleText(window, "Unattributed activity"));
            Assert.True(scroll.Extent.Height - scroll.Viewport.Height > end);
            Assert.InRange(scroll.Offset.Y, offset - 1, offset + 1);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Refresh_keeps_expansion_and_updates_same_length_content_and_attribution()
    {
        var old = Strings.CurrentLanguage;
        Strings.CurrentLanguage = "en";
        var window = new MainWindow("test") { Width = 1920, Height = 1080 };
        window.Show();
        try
        {
            var state = SampleState.CrewConversation();
            window.Show(state);
            Click(Groups(window)[0]);
            state["projects"]![0]!["subTasks"]![0]!["assignedModelId"] = "astra";
            state["execution"]!["timeline"]![0]!["summary"] = "Fixed forecast";
            window.Show(state);
            window.UpdateLayout();
            Assert.True(VisibleText(window, "Fixed forecast"));
            Assert.False(VisibleText(window, "Built forecast"));
            Assert.True(VisibleText(window, "Opus 5.5"));
            Assert.Contains("expanded", AutomationProperties.GetName(Groups(window)[0]));
            state["execution"]!["timeline"]!.AsArray().Insert(2, System.Text.Json.Nodes.JsonNode.Parse("""
                { "id": "e4", "projectId": "weather", "type": "SUBTASK_COMPLETED", "createdAt": "2026-11-11T15:47:00Z", "summary": "Added activity", "reference": { "megaTaskId": "MT-1", "resultId": "r2" } }
                """));
            window.Show(state);
            window.UpdateLayout();
            Assert.True(VisibleText(window, "Added activity"));
            Assert.Contains("3 exchanges", AutomationProperties.GetName(Groups(window)[0]));
        }
        finally { window.Close(); Strings.CurrentLanguage = old; }
    }

    [AvaloniaFact]
    public void Recorded_providers_use_their_colours_and_unknown_is_neutral()
    {
        var old = Strings.CurrentLanguage;
        Strings.CurrentLanguage = "en";
        var window = new MainWindow("test") { Width = 1920, Height = 1080 };
        window.Show();
        try
        {
            window.Show(SampleState.CrewConversation());
            foreach (var group in Groups(window)) Click(group);
            window.UpdateLayout();
            IBrush Dot(string speaker)
            {
                var label = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.IsEffectivelyVisible && t.Text == speaker);
                var row = Assert.IsType<DockPanel>(label.Parent);
                return Assert.Single(row.Children.OfType<Avalonia.Controls.Shapes.Ellipse>()).Fill!;
            }
            Assert.Equal(Palette.ColorOf(Look.ProviderColour("claude")), Palette.ColorOf(Dot("Opus 5.5")));
            Assert.Equal(Palette.ColorOf(Look.ProviderColour("codex")), Palette.ColorOf(Dot("GPT-6 Astra")));
            Assert.Equal(Palette.ColorOf(Palette.Muted), Palette.ColorOf(Dot("Crew member")));
        }
        finally { window.Close(); Strings.CurrentLanguage = old; }
    }

    [AvaloniaFact]
    public void Catalog_provider_uses_provider_colour_instead_of_neutral_fallback()
    {
        var old = Strings.CurrentLanguage;
        Strings.CurrentLanguage = "en";
        var window = new MainWindow("test") { Width = 1920, Height = 1080 };
        window.Show();
        try
        {
            var state = SampleState.CrewConversation();
            state["providers"] = new JsonArray(JsonNode.Parse("""{ "id": "custom", "label": "Recorded provider" }""")!);
            state["execution"]!["results"]![0]!["provider"] = "custom";
            window.Show(state);
            Click(Groups(window)[0]);
            window.UpdateLayout();

            var label = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.IsEffectivelyVisible && t.Text == "Opus 5.5");
            var row = Assert.IsType<DockPanel>(label.Parent);
            var dot = Assert.Single(row.Children.OfType<Avalonia.Controls.Shapes.Ellipse>());
            Assert.Equal(Palette.ColorOf(Look.ProviderColour("custom")), Palette.ColorOf(dot.Fill!));
            Assert.NotEqual(Palette.ColorOf(Palette.Muted), Palette.ColorOf(dot.Fill!));
        }
        finally { window.Close(); Strings.CurrentLanguage = old; }
    }
    [AvaloniaFact]
    public void Start_composer_and_project_switch_preserve_the_expanded_group()
    {
        var old = Strings.CurrentLanguage;
        try
        {
            foreach (var language in new[] { "en", "it" })
            {
                Strings.CurrentLanguage = language;
                var window = new MainWindow("test") { Width = 1920, Height = 1080 };
                window.Show();
                try
                {
                    window.Show(ChatSectionFixtures.Start());
                    Assert.Contains(window.GetVisualDescendants().OfType<TextBox>(), b => b.Watermark == (language == "en" ? "Write to the lead…" : "Scrivi al lead…"));
                    var state = SampleState.CrewConversation();
                    window.Show(state);
                    Click(Groups(window)[0]);
                    var list = window.GetVisualDescendants().OfType<ListBox>().First();
                    list.SelectedItem = list.Items.OfType<ListBoxItem>().Single(i => Equals(i.Tag, "notes"));
                    window.Show(state);
                    Assert.Empty(Groups(window));
                    list.SelectedItem = list.Items.OfType<ListBoxItem>().Single(i => Equals(i.Tag, "weather"));
                    window.Show(state);
                    Assert.True(VisibleText(window, "Built forecast"));
                    Assert.Contains(language == "en" ? "expanded" : "espanso", AutomationProperties.GetName(Groups(window)[0]));
                }
                finally { window.Close(); }
            }
        }
        finally { Strings.CurrentLanguage = old; }
    }

    [AvaloniaFact]
    public async Task Messages_groups_finished_card_and_pending_reply_remain_in_order()
    {
        var old = Strings.CurrentLanguage;
        Strings.CurrentLanguage = "en";
        var window = new MainWindow("test") { Width = 1920, Height = 1080 };
        window.Show();
        try
        {
            var state = SampleState.CrewConversation();
            state["execution"]!["timeline"]!.AsArray().Add(JsonNode.Parse("""
                { "id": "after-work", "projectId": "weather", "type": "SUBTASK_COMPLETED", "createdAt": "2026-11-11T16:01:00Z", "summary": "Recorded follow-up" }
                """));
            window.Show(state);
            window.UpdateLayout();
            var groups = Groups(window);
            Assert.Equal(3, groups.Length);
            double Y(Control c) => c.TranslatePoint(default, window)!.Value.Y;
            var question = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "How is it going?" || string.Concat(t.Inlines?.OfType<Avalonia.Controls.Documents.Run>().Select(r => r.Text) ?? []) == "How is it going?");
            var finished = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Work finished");
            Assert.True(Y(groups[0]) < Y(question) && Y(question) < Y(groups[1]) && Y(groups[1]) < Y(finished) && Y(finished) < Y(groups[2]));
            Assert.True(VisibleText(window, "The forecast is ready."));
            var runs = window.GetVisualDescendants().OfType<SelectableTextBlock>()
                .SelectMany(block => block.Inlines?.OfType<Run>() ?? []).ToArray();
            Assert.Contains(runs, run => run.Text == "24 files" && run.FontWeight == FontWeight.Bold);
            Assert.Contains(runs, run => run.Text == "src/api.js" && run.Background == Palette.Surface2);
            var copies = window.GetVisualDescendants().OfType<Button>().Where(b => Equals(ToolTip.GetTip(b), "Copy this reply"));
            var copy = copies.First();
            Click(copy);
            Assert.Equal(state["asks"]![0]!["answer"]!.GetValue<string>(), await window.Clipboard!.TryGetTextAsync());
            var again = window.GetVisualDescendants().OfType<Button>()
                .First(b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Use again"));
            Click(again);
            var composer = Composer(window);
            Assert.Equal(state["asks"]![0]!["question"]!.GetValue<string>(), composer.Text);
            composer.Text = "Keep this unsent draft";
            Assert.Contains(window.GetVisualDescendants().OfType<Button>(), b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Open project folder"));
            var pending = (Dictionary<string, (string Text, DateTimeOffset Since)>)typeof(MainWindow)
                .GetField("pendingByProject", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(window)!;
            pending["weather"] = ("A pending question", DateTimeOffset.UtcNow);
            window.Show(state);
            Assert.True(VisibleText(window, "A pending question"));
            Assert.True(VisibleText(window, "Thinking…"));
            Assert.Equal(3, Groups(window).Length);
            Assert.Equal("Keep this unsent draft", composer.Text);
        }
        finally { window.Close(); Strings.CurrentLanguage = old; }
    }

    [AvaloniaTheory]
    [InlineData("draft")]
    [InlineData("thinking")]
    public void Pending_lead_content_renders_equal_length_updates(string field)
    {
        var old = Strings.CurrentLanguage;
        Strings.CurrentLanguage = "en";
        var state = SampleState.CrewConversation();
        state["orchestratorId"] = "grok";
        var reply = new PendingReply(state);
        var window = new MainWindow("test") { Width = 1920, Height = 1080 };
        window.Show();
        try
        {
            window.Connect(new PlanwharfApi(reply));
            window.Show(state);
            Click(Groups(window)[0]);
            var composer = Composer(window);
            composer.Text = "A live question";
            Assert.True(composer.Focus());
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Assert.Equal("A live question", reply.Question);
            Assert.True(VisibleText(window, "Thinking…"));

            var first = state.DeepClone();
            first["thinkingByProject"] = new JsonObject { ["weather"] = new JsonObject { [field] = "Reading file A" } };
            window.Show(first);
            Assert.True(VisibleText(window, "Reading file A"));
            var updated = first.DeepClone();
            updated["thinkingByProject"]!["weather"]![field] = "Reading file B";
            window.Show(updated);
            Assert.True(VisibleText(window, "Reading file B"));
            Assert.False(VisibleText(window, "Reading file A"));
            Assert.True(VisibleText(window, "Built forecast"));
        }
        finally
        {
            window.Close();
            reply.Finish.TrySetResult(new EngineReply(200, "{}"));
            Strings.CurrentLanguage = old;
        }
    }

    sealed class PendingReply(JsonNode state) : IEngineConnection
    {
        public string? Question { get; private set; }
        public TaskCompletionSource<EngineReply> Finish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public Task<EngineReply> SendAsync(string method, string path, string? jsonBody, CancellationToken ct = default)
        {
            if (method == "POST" && path == "/api/orchestrator/ask")
            {
                Question = JsonNode.Parse(jsonBody!)!["question"]!.GetValue<string>();
                return Finish.Task;
            }
            return Task.FromResult(new EngineReply(200, path.StartsWith("/api/orchestrator?", StringComparison.Ordinal)
                ? state.ToJsonString() : "{}"));
        }
    }
}
