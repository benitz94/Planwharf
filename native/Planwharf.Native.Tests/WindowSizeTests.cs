using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Xunit;

namespace Planwharf.Native.Tests;

public class WindowSizeTests : IDisposable
{
    readonly string _before = Prefs.File;
    readonly string _folder = Directory.CreateTempSubdirectory("planwharf-size-").FullName;

    public WindowSizeTests() { Prefs.File = Path.Combine(_folder, "native-window.json"); Prefs.Load(); }

    public void Dispose()
    {
        Prefs.File = Path.Combine(_folder, "none.json");
        Prefs.Load();
        Prefs.File = _before;
        Directory.Delete(_folder, true);
    }

    static MainWindow Open(int width = 1920)
    {
        var window = new MainWindow("v0.0.1") { Width = width, Height = 1000 };
        window.Show();
        window.Show(SampleState.Working());
        window.UpdateLayout();
        return window;
    }

    static T Named<T>(MainWindow window, string id) where T : Control =>
        Assert.Single(window.GetVisualDescendants().OfType<T>(), item => AutomationProperties.GetAutomationId(item) == id);

    static double Projects(MainWindow window) => Named<Border>(window, "ProjectsEdge").FindAncestorOfType<Grid>()!.ColumnDefinitions[0].ActualWidth;

    static void Drag(MainWindow window, string id, double by)
    {
        var edge = Named<Border>(window, id);
        var from = edge.TranslatePoint(new Point(4, 300), window)!.Value;
        window.MouseMove(from);
        window.MouseDown(from, MouseButton.Left);
        window.MouseMove(from + new Point(by / 2, 0));
        window.UpdateLayout();
        window.MouseMove(from + new Point(by, 0));
        window.MouseUp(from + new Point(by, 0), MouseButton.Left);
        window.UpdateLayout();
    }

    [AvaloniaFact]
    public void The_columns_are_dragged_with_the_mouse_and_the_widths_are_kept()
    {
        var window = Open();
        try
        {
            Drag(window, "ProjectsEdge", 90);
            Assert.Equal(350, Projects(window), 1);
            Drag(window, "SideEdge", -70);
            Assert.Equal(320, Named<Border>(window, "GoalSidebar").Bounds.Width, 1);
            // Pulled too far, the list of projects stays readable.
            Drag(window, "ProjectsEdge", -900);
            Assert.Equal(180, Projects(window), 1);
        }
        finally { window.Close(); }

        Prefs.Load();
        Assert.Equal(new ColumnWidths(180, 380, 320), Prefs.Columns);
        window = Open();
        try { Assert.Equal(180, Projects(window), 1); }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void A_small_window_gives_the_chat_its_room_back()
    {
        Prefs.Save(columns: new ColumnWidths(500, 900, 600));
        var window = Open(1100);
        try
        {
            Assert.InRange(Projects(window), 200, 261);
            Assert.InRange(Named<Border>(window, "GoalSidebar").Bounds.Width, 249, 461);
            window.OpenSide("usage");
            window.UpdateLayout();
            Assert.True(window.GetVisualDescendants().OfType<TextBox>().First(box => box.IsEffectivelyVisible).Bounds.Width > 100);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void The_text_size_is_chosen_in_settings_or_with_the_keyboard_and_is_kept()
    {
        var window = Open();
        try
        {
            double Shown() => window.GetVisualDescendants().OfType<TextBlock>().First(text => text.Text == "Planwharf").GetTransformedBounds()!.Value.Transform.M22;
            Assert.Equal(1, Shown(), 3);
            window.KeyPressQwerty(PhysicalKey.Equal, RawInputModifiers.Control);
            window.UpdateLayout();
            Assert.Equal(1.15, Prefs.TextSize);
            Assert.Equal(1.15, Shown(), 3);
            window.SetTextSize(1.3);
            window.UpdateLayout();
            Assert.Equal(1.3, Shown(), 3);
            // Dragging follows the mouse with large text too.
            Drag(window, "ProjectsEdge", 130);
            Assert.Equal(360, Projects(window), 1);
            Prefs.Load();
            Assert.Equal(1.3, Prefs.TextSize);
            window.KeyPressQwerty(PhysicalKey.Digit0, RawInputModifiers.Control);
            Assert.Equal(1, Prefs.TextSize);
        }
        finally { window.Close(); }
    }

    [Fact]
    public void A_file_with_values_that_make_no_sense_opens_at_the_usual_size()
    {
        File.WriteAllText(Prefs.File, """{"textSize":"huge","projectsWidth":-5,"panelWidth":true,"goalWidth":99999,"theme":"light"}""");
        Prefs.Load();
        Assert.Equal(1, Prefs.TextSize);
        Assert.Equal(new ColumnWidths(180, 380, 600), Prefs.Columns);
        Assert.Equal("light", Prefs.Theme);
    }
}
