using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using System.Text.Json.Nodes;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Native.Tests;

public class ChatCrewTests
{
    internal static Button[] Groups(MainWindow window) => window.GetVisualDescendants().OfType<Button>()
        .Where(b => b.Tag is string tag && tag.StartsWith("crew:", StringComparison.Ordinal)).ToArray();
    internal static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    internal static bool VisibleText(MainWindow window, string text) => window.GetVisualDescendants().OfType<TextBlock>()
        .Any(t => t.IsEffectivelyVisible && (t.Text == text || string.Concat(t.Inlines?.OfType<Avalonia.Controls.Documents.Run>().Select(r => r.Text) ?? []) == text));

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
                    window.Show(SampleState.Working());
                    var watermark = language == "en" ? "Write to the lead…" : "Scrivi al lead…";
                    Assert.Contains(window.GetVisualDescendants().OfType<TextBox>(), b => b.Watermark == watermark);
                    window.Show(SampleState.CrewConversation());
                    window.UpdateLayout();
                    Assert.Contains(window.GetVisualDescendants().OfType<TextBox>(), b => b.Watermark == watermark);
                    var groups = Groups(window);
                    Assert.Equal(2, groups.Length);
                    Assert.Contains(language == "en" ? "2 exchanges" : "2 scambi", AutomationProperties.GetName(groups[0]));
                    Assert.Contains(language == "en" ? "1 exchange" : "1 scambio", AutomationProperties.GetName(groups[1]));
                    Assert.False(VisibleText(window, "Built forecast"));
                    Assert.True(groups[0].Focusable);
                    groups[0].Focus();
                    window.KeyPressQwerty(PhysicalKey.Space, Avalonia.Input.RawInputModifiers.None);
                    window.KeyReleaseQwerty(PhysicalKey.Space, Avalonia.Input.RawInputModifiers.None);
                    window.UpdateLayout();
                    Assert.True(VisibleText(window, "Built forecast"));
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
    public void Messages_groups_finished_card_and_pending_reply_remain_in_order()
    {
        var old = Strings.CurrentLanguage;
        Strings.CurrentLanguage = "en";
        var window = new MainWindow("test") { Width = 1920, Height = 1080 };
        window.Show();
        try
        {
            var state = SampleState.CrewConversation();
            window.Show(state);
            window.UpdateLayout();
            var groups = Groups(window);
            double Y(Control c) => c.TranslatePoint(default, window)!.Value.Y;
            var question = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "How is it going?" || string.Concat(t.Inlines?.OfType<Avalonia.Controls.Documents.Run>().Select(r => r.Text) ?? []) == "How is it going?");
            var finished = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Work finished");
            Assert.True(Y(groups[0]) < Y(question) && Y(question) < Y(groups[1]) && Y(groups[1]) < Y(finished));
            Assert.True(VisibleText(window, "The forecast is ready."));
            Assert.Contains(window.GetVisualDescendants().OfType<Button>(), b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Open project folder"));
            var pending = (Dictionary<string, (string Text, DateTimeOffset Since)>)typeof(MainWindow)
                .GetField("pendingByProject", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(window)!;
            pending["weather"] = ("A pending question", DateTimeOffset.UtcNow);
            window.Show(state);
            Assert.True(VisibleText(window, "A pending question"));
            Assert.True(VisibleText(window, "Thinking…"));
            Assert.Equal(2, Groups(window).Length);
        }
        finally { window.Close(); Strings.CurrentLanguage = old; }
    }

}
