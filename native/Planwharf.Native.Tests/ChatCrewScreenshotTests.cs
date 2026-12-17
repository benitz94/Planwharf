using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Native.Tests;

public class ChatCrewScreenshotTests
{
    [AvaloniaFact]
    public void Crew_conversation_renders_in_both_languages_and_window_widths()
    {
        var old = Strings.CurrentLanguage;
        try
        {
            foreach (var language in new[] { "en", "it" })
            foreach (var width in new[] { 1920, 900 })
            {
                Strings.CurrentLanguage = language;
                var window = new MainWindow("test") { Width = width, Height = 1080 };
                window.Show();
                try
                {
                    window.Show(SampleState.CrewConversation());
                    window.UpdateLayout();
                    var groups = ChatCrewTests.Groups(window);
                    Assert.Equal(2, groups.Length);
                    Assert.All(groups, button =>
                    {
                        Assert.True(button.IsEffectivelyVisible && button.Bounds.Width > 0 && button.Bounds.Height > 0);
                        Assert.NotNull(AutomationProperties.GetName(button));
                        var point = button.TranslatePoint(default, window);
                        Assert.NotNull(point);
                        Assert.InRange(point.Value.X + button.Bounds.Width, 0, window.Bounds.Width + 1);
                    });
                    Assert.False(ChatCrewTests.VisibleText(window, "Built forecast"));
                    Capture(window, language, width, "collapsed");
                    ChatCrewTests.Click(groups[0]);
                    window.UpdateLayout();
                    Assert.True(ChatCrewTests.VisibleText(window, "Built forecast"));
                    Assert.True(ChatCrewTests.VisibleText(window, "Checked forecast"));
                    Capture(window, language, width, "expanded");
                }
                finally { window.Close(); }
            }
        }
        finally { Strings.CurrentLanguage = old; }
    }
    [AvaloniaFact]
    public void Narrow_window_wraps_long_recorded_activity_and_toggle_remains_operable()
    {
        var old = Strings.CurrentLanguage;
        Strings.CurrentLanguage = "en";
        var window = new MainWindow("test") { Width = 900, Height = 1080 };
        window.Show();
        try
        {
            var state = SampleState.CrewConversation();
            var longText = string.Join(" ", Enumerable.Repeat("Forecast activity", 20));
            state["execution"]!["timeline"]![0]!["summary"] = longText;
            window.Show(state);
            var group = ChatCrewTests.Groups(window)[0];
            ChatCrewTests.Click(group);
            window.UpdateLayout();
            var text = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == longText);
            Assert.Equal(Avalonia.Media.TextWrapping.Wrap, text.TextWrapping);
            Assert.True(text.Bounds.Height > 20);
            Assert.True(text.Bounds.Width > 0 && text.Bounds.Width < window.Bounds.Width);
            Assert.True(group.IsEffectivelyVisible && group.IsEnabled && group.Focusable);
            ChatCrewTests.Click(group);
            Assert.False(text.IsEffectivelyVisible);
        }
        finally { window.Close(); Strings.CurrentLanguage = old; }
    }

    static void Capture(MainWindow window, string language, int width, string state)
    {
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Environment.GetEnvironmentVariable("PLANWHARF_CAPTURE_JOB80A") != "1") return;
        var directory = Path.Combine(LookSectionTests.RepoRoot(), "docs", "images", "job80a");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"crew-{language}-{width}-{state}.png");
        if (!File.Exists(path)) frame!.Save(path);
    }

}
