using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace Planwharf.Native.Tests;

public class RenameProjectTests
{
    static IEnumerable<string> Texts(Visual root) => root.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text ?? "");

    [AvaloniaFact]
    public void The_right_button_on_a_project_offers_to_rename_it_and_the_menu_stays_open_while_the_crew_works()
    {
        var window = new MainWindow("test") { Width = 1400, Height = 900 };
        window.Show();
        window.Show(SampleState.Working()); window.UpdateLayout();
        try
        {
            var list = window.GetVisualDescendants().OfType<ListBox>().First();
            var row = list.GetVisualDescendants().OfType<ListBoxItem>().Last();
            var at = row.TranslatePoint(new Point(40, 15), window)!.Value;
            window.MouseDown(at, MouseButton.Right); window.MouseUp(at, MouseButton.Right);
            Dispatcher.UIThread.RunJobs();
            var menu = list.ContextMenu!;
            Assert.True(menu.IsOpen);
            Assert.Equal(0, list.SelectedIndex);
            Assert.Equal("Rename project…", Assert.IsType<MenuItem>(Assert.Single(menu.Items)).Header);
            window.Show(SampleState.Finished()); Dispatcher.UIThread.RunJobs();
            Assert.True(menu.IsOpen);
            menu.Close();

            // Under the last project there is nothing to rename.
            var empty = list.TranslatePoint(new Point(40, list.Bounds.Height - 20), window)!.Value;
            window.MouseDown(empty, MouseButton.Right); window.MouseUp(empty, MouseButton.Right);
            Dispatcher.UIThread.RunJobs();
            Assert.False(menu.IsOpen);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task The_new_name_is_saved_and_an_empty_one_is_not()
    {
        var owner = new Window(); owner.Show();
        var dialog = new RenameDialog("https://github.com/you/my-website");
        var answer = dialog.ShowDialog<string?>(owner);
        Dispatcher.UIThread.RunJobs(); dialog.UpdateLayout();
        var name = dialog.GetVisualDescendants().OfType<TextBox>().Single();
        Assert.Equal("https://github.com/you/my-website", name.SelectedText);
        name.Text = "  ";
        dialog.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.False(answer.IsCompleted);
        Assert.Contains("Enter a name.", Texts(dialog));
        name.Text = " My website ";
        if (Environment.GetEnvironmentVariable("PLANWHARF_RENAME_SHOT") is { Length: > 0 } shot) { dialog.UpdateLayout(); dialog.CaptureRenderedFrame()!.Save(shot); }
        dialog.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.Equal("My website", await answer);
        owner.Close();
    }
}
