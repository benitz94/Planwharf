using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace Planwharf.Native.Tests;

// Owner, 23 December 2026: a bar that the mouse can take in the chat with the lead, and a button that goes back down.
public sealed class ChatScrollTests
{
    [AvaloniaFact]
    public void The_chat_has_a_bar_to_drag_and_a_button_back_to_the_bottom()
    {
        var window = new MainWindow("v0.2.356") { Width = 1100, Height = 560 };
        window.Show();
        try
        {
            window.Show(SampleState.Finished());
            void Settle() { for (var i = 0; i < 3; i++) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); } }
            Settle();
            var button = window.GetVisualDescendants().OfType<Button>().Single(item => item.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Go to the bottom")
                || item.Content is Panel panel && panel.Children.OfType<TextBlock>().Any(text => text.Text == "Go to the bottom"));
            var scroll = ((Panel)button.Parent!).Children.OfType<ScrollViewer>().Single();
            var end = scroll.Extent.Height - scroll.Viewport.Height;
            Assert.True(end > 200, "the sample must be longer than the window: " + end);
            Assert.False(button.IsVisible);

            // The mouse takes the bar and pulls it to the top.
            var bar = scroll.GetVisualDescendants().OfType<ScrollBar>().Single(item => item.Orientation == Avalonia.Layout.Orientation.Vertical && item.TemplatedParent == scroll);
            var thumb = bar.GetVisualDescendants().OfType<Thumb>().Single();
            var at = thumb.TranslatePoint(new Point(thumb.Bounds.Width / 2, thumb.Bounds.Height / 2), window)!.Value;
            Assert.True(thumb.Bounds.Width >= 10, "the bar is " + thumb.Bounds.Width + " wide");
            window.MouseDown(at, MouseButton.Left);
            window.MouseMove(at.WithY(0));
            window.MouseUp(at.WithY(0), MouseButton.Left);
            Settle();
            Assert.True(scroll.Offset.Y < 5, "still at " + scroll.Offset.Y);
            Assert.True(button.IsVisible);

            var down = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
            window.MouseDown(down, MouseButton.Left);
            window.MouseUp(down, MouseButton.Left);
            Settle();
            Assert.True(scroll.Offset.Y > end - 5, $"at {scroll.Offset.Y} of {end}");
            Assert.False(button.IsVisible);
        }
        finally { window.Close(); }
    }
}
