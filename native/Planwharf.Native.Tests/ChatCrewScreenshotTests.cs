using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Native.Tests;

public class ChatCrewScreenshotTests
{
    const int FrameHeight = 1080;

    // The production minimum is 960. Exercise the layout below that minimum in headless tests.
    static MainWindow OpenAtWidth(int width)
    {
        var window = new MainWindow("test") { MinWidth = width, Width = width, Height = FrameHeight };
        window.Show();
        return window;
    }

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
                var window = OpenAtWidth(width);
                try
                {
                    window.Show(SampleState.CrewConversation());
                    window.UpdateLayout();
                    var groups = ChatCrewTests.Groups(window);
                    Assert.Equal(2, groups.Length);
                    var chat = groups[0].GetVisualAncestors().OfType<ScrollViewer>().First();
                    var viewport = Assert.Single(chat.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ScrollContentPresenter>());
                    var composer = Assert.Single(window.GetVisualDescendants().OfType<TextBox>(),
                        box => box.Watermark == Strings.T("Write to the lead…"));
                    AssertInBounds(composer, window);
                    Assert.All(groups, button => AssertInBounds(button, viewport));
                    Assert.False(ChatCrewTests.VisibleText(window, "Built forecast"));
                    Assert.False(ChatCrewTests.VisibleText(window, "Unattributed activity"));
                    Capture(window, language, width, "collapsed");
                    foreach (var group in groups) ChatCrewTests.Click(group);
                    window.UpdateLayout();
                    Assert.All(groups, button => AssertInBounds(button, viewport));
                    foreach (var summary in new[] { "Built forecast", "Checked forecast", "Unattributed activity" })
                        AssertInBounds(Assert.Single(chat.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == summary), viewport);
                    AssertInBounds(composer, window);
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
        var window = OpenAtWidth(900);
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

    static void AssertInBounds(Control control, Visual container)
    {
        Assert.True(control.IsEffectivelyVisible && control.Bounds.Width > 0 && control.Bounds.Height > 0);
        var point = control.TranslatePoint(default, container)!.Value;
        Assert.InRange(point.X, -1, container.Bounds.Width - control.Bounds.Width + 1);
        Assert.InRange(point.Y, -1, container.Bounds.Height - control.Bounds.Height + 1);
    }

    static void Capture(MainWindow window, string language, int width, string state)
    {
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        Assert.Equal(new PixelSize(width, FrameHeight), frame.PixelSize);
        if (Environment.GetEnvironmentVariable("PLANWHARF_CAPTURE_JOB80A") != "1") return;
        var attempt = Environment.GetEnvironmentVariable("PLANWHARF_CAPTURE_JOB80A_ATTEMPT");
        Assert.Matches(@"\A[a-zA-Z0-9][a-zA-Z0-9_-]*\z", attempt ?? "");
        var directory = Path.Combine(LookSectionTests.RepoRoot(), "docs", "images", "job80a", attempt!);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"crew-{language}-{width}-{state}.png");
        using var output = new FileStream(path, FileMode.CreateNew);
        frame.Save(output);
    }

}
