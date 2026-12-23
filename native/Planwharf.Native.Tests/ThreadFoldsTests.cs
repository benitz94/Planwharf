using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Xunit;

namespace Planwharf.Native.Tests;

// Owner, 22 December 2026: "Steps and results" closed by itself, because the conversation is drawn again at every change.
public sealed class ThreadFoldsTests
{
    static Button Head(MainWindow window, string text) => window.GetLogicalDescendants().OfType<TextBlock>().First(block => block.Text == text)
        .GetLogicalAncestors().OfType<Button>().First();
    static bool IsOpen(MainWindow window, string text) => Head(window, text).GetLogicalDescendants().OfType<TextBlock>().Any(block => block.Text == "▼");

    [AvaloniaTheory]
    [InlineData(true, "Steps and results", false)]
    [InlineData(false, "Instructions", false)]
    [InlineData(false, "What GPT-6 Astra is doing", true)]
    [InlineData(false, "How the lead got there", false)]
    public void A_section_stays_as_the_owner_left_it(bool finished, string section, bool openAtFirst)
    {
        var state = finished ? SampleState.Finished() : SampleState.Working();
        var window = new MainWindow("v0.0.1") { Width = 1920, Height = 1080 };
        window.Show();
        try
        {
            window.Show(state); Dispatcher.UIThread.RunJobs();
            Assert.Equal(openAtFirst, IsOpen(window, section));
            var before = Head(window, section);
            before.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            // Something changes, so the conversation is drawn again.
            var next = state.DeepClone();
            next["projects"]![0]!["goal"] = "Another goal";
            window.Show(next); Dispatcher.UIThread.RunJobs();
            Assert.NotSame(before, Head(window, section));
            Assert.Equal(!openAtFirst, IsOpen(window, section));
        }
        finally { window.Close(); }
    }
}
