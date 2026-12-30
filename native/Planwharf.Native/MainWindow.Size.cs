using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Planwharf.Engine;

namespace Planwharf.Native;

// The owner sets how large the text is and how wide each column is (owner, 30 December 2026). Both are kept.
public partial class MainWindow
{
    internal static readonly (double Size, string Label)[] TextSizes = [(0.9, "Small"), (1, "Normal size"), (1.15, "Large"), (1.3, "Very large")];
    // The chat always keeps this much, whatever the columns ask for.
    const double ChatRoom = 380;

    readonly LayoutTransformControl zoom = new();
    Grid columns = null!;

    // Everything grows together, as the zoom of a browser, so no text is cut by a box that stayed small.
    void SetUpSize(Grid grid)
    {
        columns = grid;
        zoom.Child = grid;
        Content = zoom;
        // The list of a menu opens outside the window's own drawing: it follows the same size.
        Styles.Add(new Style(x => x.OfType<ComboBox>().Template().OfType<Popup>()) { Setters = { new Setter(Popup.InheritsTransformProperty, true) } });
        grid.Children.Add(Edge(0, 1, "ProjectsEdge", width => Prefs.Columns with { Projects = width }, ColumnWidths.UsualProjects));
        grid.Children.Add(Edge(2, -1, "SideEdge",
            width => sideMode == null ? Prefs.Columns with { Goal = width } : Prefs.Columns with { Panel = width }, null));
        grid.SizeChanged += (_, _) => FitColumns();
        ApplyTextSize();
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
            var step = e.Key switch { Key.OemPlus or Key.Add => 1, Key.OemMinus or Key.Subtract => -1, Key.D0 or Key.NumPad0 => 0, _ => (int?)null };
            if (step is not { } move) return;
            e.Handled = true;
            var at = Array.FindIndex(TextSizes, size => size.Size >= Prefs.TextSize - 0.001);
            SetTextSize(move == 0 ? 1 : TextSizes[Math.Clamp((at < 0 ? TextSizes.Length - 1 : at) + move, 0, TextSizes.Length - 1)].Size);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    // The logs have long lines: they open wider, unless the owner made the panel wider still.
    double PanelWidth => sideMode == "logs" ? Math.Max(440, Prefs.Columns.Panel) : Prefs.Columns.Panel;

    internal void SetTextSize(double size)
    {
        if (Math.Abs(size - Prefs.TextSize) < 0.001) return;
        Prefs.Save(textSize: size);
        ApplyTextSize();
        sideSig = null;
        Render();
    }

    void ApplyTextSize()
    {
        zoom.LayoutTransform = Math.Abs(Prefs.TextSize - 1) < 0.001 ? null : new ScaleTransform(Prefs.TextSize, Prefs.TextSize);
        MinWidth = 900 * Math.Max(1, Prefs.TextSize);
        FitColumns();
    }

    void FitColumns()
    {
        var all = columns.Bounds.Width;
        // Before the first drawing there is no width to share.
        if (all <= 0) all = double.PositiveInfinity;
        // A column larger than usual gives way first when the window is small.
        double Fit(double wanted, double usual, double others) => Math.Max(Math.Min(wanted, usual), Math.Min(wanted, all - others - ChatRoom));
        var right = sideMode == null ? Prefs.Columns.Goal : PanelWidth;
        var left = Fit(Prefs.Columns.Projects, ColumnWidths.UsualProjects, right);
        columns.ColumnDefinitions[0].Width = new GridLength(left);
        sidePanel.Width = Fit(PanelWidth, sideMode == "logs" ? 440 : ColumnWidths.UsualPanel, left);
        goalSidebar.Width = Fit(Prefs.Columns.Goal, ColumnWidths.UsualGoal, left);
    }

    // The edge of a column, to drag with the mouse. A double click puts the usual width back.
    Border Edge(int column, int direction, string id, Func<double, ColumnWidths> write, double? usual)
    {
        var edge = new Border { Width = 8, Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.SizeWestEast),
            HorizontalAlignment = direction > 0 ? Avalonia.Layout.HorizontalAlignment.Right : Avalonia.Layout.HorizontalAlignment.Left };
        Avalonia.Automation.AutomationProperties.SetAutomationId(edge, id);
        ToolTip.SetTip(edge, Strings.T("Drag to change the width. Double-click to put it back."));
        Grid.SetColumn(edge, column);
        if (column == 0) Grid.SetRowSpan(edge, 2); else Grid.SetRow(edge, 1);
        double from = 0, width = 0;
        var dragging = false;
        void Put(double value) { Prefs.Columns = write(value).Kept(); FitColumns(); }
        void Stop() { if (!dragging) return; dragging = false; edge.Background = Brushes.Transparent; Prefs.Save(); }
        edge.PointerEntered += (_, _) => edge.Background = Palette.Line;
        edge.PointerExited += (_, _) => { if (!dragging) edge.Background = Brushes.Transparent; };
        edge.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(edge).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            if (e.ClickCount == 2) { dragging = false; Put(usual ?? (sideMode == null ? ColumnWidths.UsualGoal : ColumnWidths.UsualPanel)); Prefs.Save(); return; }
            dragging = true;
            from = e.GetPosition(columns).X;
            // From the width on screen, which can be less than the one asked for.
            width = column == 0 ? columns.ColumnDefinitions[0].Width.Value : sideMode == null ? goalSidebar.Width : sidePanel.Width;
            e.Pointer.Capture(edge);
        };
        edge.PointerMoved += (_, e) => { if (dragging) Put(width + direction * (e.GetPosition(columns).X - from)); };
        edge.PointerReleased += (_, _) => Stop();
        edge.PointerCaptureLost += (_, _) => Stop();
        return edge;
    }
}
