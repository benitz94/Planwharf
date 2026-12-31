using Planwharf.Engine;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Planwharf.Native.Core;

namespace Planwharf.Native;

// The main window: projects on the left, the chat with the lead and the crew's work in the middle,
// and the goal sheet or an open tool on the right.
public sealed partial class MainWindow : Window
{
    readonly ListBox projectList = new() { Background = Brushes.Transparent, Padding = new Thickness(0) };
    readonly TextBlock title = new() { FontSize = 20, FontWeight = FontWeight.Bold, Foreground = Palette.Text, VerticalAlignment = VerticalAlignment.Center };
    Border? badge;
    readonly TextBlock badgeText = new() { FontSize = 13, Foreground = Palette.Muted };
    readonly StackPanel thread = new() { Spacing = 14, Margin = new Thickness(20, 20), MaxWidth = 900 };
    readonly ScrollViewer threadScroll;
    readonly Control middle;
    readonly Button toBottom;
    readonly Button actionButton = Look.Button(Strings.T("Let the crew do it"), "rocket", Look.Kind.Primary);
    readonly ChatModeBar chatModes = new() { IsVisible = false };
    // Next to Resume: close the stopped work to start something new.
    readonly Button dropButton = Look.Button(Strings.T("Drop this work"), "trash");
    // The error of the last button pressed stays on the hint line for a minute: the next redraw used to replace
    // it within a second, so a refused Resume showed nothing (job 45, 2026-11-25).
    (string? Project, string Message, DateTime At)? actionError;
    void ShowActionError(string message) => ShowActionError(projectId, message);
    // The error waits in its own project when another one is open.
    void ShowActionError(string? project, string message) { actionError = (project, message, DateTime.UtcNow); Tell(project, message, Palette.Danger); }
    // An action can end after the owner opened another project: what it answers belongs to the project where it began. A push
    // of Planwharf was told under AI_COMPANION_3D, with its pull request (owner, 30 December 2026).
    void Tell(string? project, string text, IBrush color)
    {
        if (projectId != null && projectId != project) return;
        hint.Text = text; hint.Foreground = color;
    }
    bool StickyError()
    {
        if (actionError is not { } shown || shown.Project != projectId || DateTime.UtcNow - shown.At > TimeSpan.FromMinutes(1)) return false;
        hint.Text = shown.Message; hint.Foreground = Palette.Danger; return true;
    }

    readonly TextBlock hint = new() { Foreground = Palette.Muted, FontSize = 14, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
    readonly TextBox input = Look.Field(new TextBox { Watermark = Strings.T("Write to the lead\u2026"), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 46, MaxHeight = 220, FontSize = 15, VerticalContentAlignment = VerticalAlignment.Center });
    readonly Button send = Look.Button(Strings.T("Send"), "send", Look.Kind.Primary);
    readonly TextBlock now = new() { FontSize = 13, Foreground = Palette.Muted, Margin = new Thickness(0, 0, 0, 8) };
    readonly TextBlock sideTitle = new() { FontSize = 17, FontWeight = FontWeight.Bold, Foreground = Palette.Text, VerticalAlignment = VerticalAlignment.Center };
    // The panels on the right, as in the chat page.
    static (string Mode, string Label)[] Panels => [("team", Strings.T("Team")), ("progress", Strings.T("Progress")), ("usage", Strings.T("Usage")), ("files", Strings.T("Files")), ("decisions", Strings.T("Decisions")), ("logs", Strings.T("Logs")), ("settings", Strings.T("Settings"))];
    readonly Dictionary<string, ToggleButton> sideButtons = Panels.ToDictionary(panel => panel.Mode, panel => { var tab = Look.Tab(panel.Label); tab.Margin = new Thickness(6, 0, 0, 0); return tab; });
    // The goal sidebar is under the panels: once one was open, nothing said how to see it again (owner, 30 December 2026).
    readonly ToggleButton overviewButton = Look.Tab(Strings.T("Overview"));
    readonly Dictionary<string, (JsonNode? Json, string? Error)> repoRaw = new();
    readonly StackPanel side = new() { Spacing = 4, Margin = new Thickness(16) };
    readonly Dictionary<string, string> sideTitles = Panels.ToDictionary(panel => panel.Mode, panel => panel.Mode == "files" ? Strings.T("Changed files") : panel.Label);
    readonly Border sidePanel;
    readonly string version;

    PlanwharfApi? api;
    DesktopAlerts? desktopAlerts;
    internal Action<WorkAlert>? AlertReceived { get; set; }
    JsonNode? snapshot;
    string? projectId, threadSig, splitSig, listSig, sideSig, sideMode, projectsRoot;
    bool busy, menuOpen, refreshing, closed;
    long snapshotRequestGeneration;
    readonly Dictionary<string, long> startsAwaitingRead = new();
    readonly List<string> savingChatPolicy = [];
    JsonArray providerStatus = new();
    readonly Dictionary<string, RepoView> repos = new();
    readonly HashSet<string> repoLoading = new();
    readonly Dictionary<string, Dictionary<string, int?>> quotaStart = new();
    JsonNode? pullPayload;
    string? pullNotice;
    string pullState = "open", pullAuthor = "all";
    int pullOffset;
    int pullGeneration;
    JsonNode? decisionsPayload;
    int decisionsGeneration;
    int decisionAutoGeneration;
    bool decisionAutoSending;
    readonly Dictionary<string, string> gitBusy = new();
    readonly Dictionary<string, (bool Ok, string Text)> gitSaid = new();
    readonly Dictionary<string, string> commitMessages = new();
    int ticks;

    public MainWindow(string version)
    {
        this.version = version;
        Closed += (_, _) => { closed = true; CancelLogsLoad(); CancelFactoryLoad(); };
        InitFactoryView();
        FontFamily = Look.Type; Resources["ContentControlThemeFontFamily"] = Look.Type;
        Title = Strings.T("Planwharf"); Width = 1360; Height = 860; MinWidth = 900; MinHeight = 560; Background = Palette.Background;
        // The bar is always there and wide enough to take with the mouse: alone it shrank to a thin line (owner, 23 December 2026).
        threadScroll = new ScrollViewer { Content = thread, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, AllowAutoHide = false };
        foreach (var (key, value) in new (string, object)[] { ("ScrollBarSize", 14d), ("ScrollBarTrackFill", Palette.Panel), ("ScrollBarTrackFillPointerOver", Palette.Panel),
            ("ScrollBarPanningThumbBackground", Palette.Muted), ("ScrollBarThumbFillPointerOver", Palette.Accent), ("ScrollBarThumbFillPressed", Palette.Accent) })
            threadScroll.Resources[key] = value;
        toBottom = Look.Button(Strings.T("Go to the bottom"), "down", Look.Kind.Small);
        toBottom.HorizontalAlignment = HorizontalAlignment.Center; toBottom.VerticalAlignment = VerticalAlignment.Bottom;
        toBottom.Margin = new Thickness(0, 0, 0, 12); toBottom.CornerRadius = new CornerRadius(99); toBottom.IsVisible = false;
        toBottom.Click += (_, _) => threadScroll.ScrollToEnd();
        threadScroll.ScrollChanged += (_, _) => toBottom.IsVisible = !AtBottom;

        var brand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, Margin = new Thickness(0, 0, 0, 12), Children = {
            BrandMark(),
            new TextBlock { Text = Strings.T("Planwharf"), FontSize = 18, FontWeight = FontWeight.Bold, Foreground = Palette.Text, VerticalAlignment = VerticalAlignment.Center },
            new TextBlock { Text = version, FontSize = 13, Foreground = Palette.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) } } };
        var newProject = Look.Button(Strings.T("New project"), "plus", Look.Kind.Normal);
        newProject.HorizontalAlignment = HorizontalAlignment.Stretch; newProject.HorizontalContentAlignment = HorizontalAlignment.Center; newProject.Margin = new Thickness(0, 0, 0, 12);
        newProject.Click += async (_, _) => await NewProjectAsync();
        projectList.SelectionChanged += (_, _) => { if (projectList.SelectedItem is ListBoxItem { Tag: string id } && id != projectId) { KeepTeam(); projectId = id; UseKeptTeam(); threadSig = sideSig = null; pullPayload = null; pullNotice = null; pullOffset = 0; OnLogsProjectChanged(); OnFactoryProjectChanged(); Dispatcher.UIThread.Post(Render); _ = RefreshAsync(readOnly: true, queueAfterCurrent: true); if (sideMode == "pulls") _ = LoadPullsAsync(false); } };
        // On the list, not on each row: the rows are made again while the crew works, and an open menu would close.
        var rename = new MenuItem { Header = Strings.T("Rename project…") };
        rename.Click += async (_, _) => await RenameProjectAsync(menuProject);
        projectMenu = new ContextMenu { ItemsSource = new[] { rename }, Background = Palette.Surface2, BorderBrush = Palette.Line };
        projectList.ContextMenu = projectMenu;
        // The right button asks for the menu; it does not also open the project.
        projectList.AddHandler(PointerPressedEvent, (_, e) => { if (e.GetCurrentPoint(projectList).Properties.IsRightButtonPressed) e.Handled = true; }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        projectList.AddHandler(ContextRequestedEvent, (_, e) =>
        {
            var row = (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault() ?? (e.TryGetPosition(projectList, out Point _) ? null : projectList.SelectedItem as ListBoxItem);
            menuProject = row?.Tag as string;
            // Opened on the list, not on the row under the mouse: a row that is made again would close it.
            e.Handled = true;
            if (menuProject != null) projectMenu.Open(projectList);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        // The open project as in the chat page: a soft green row with round corners.
        foreach (var (key, value) in new (string, IBrush)[] { ("ListBoxItemBackgroundPointerOver", Palette.Surface2), ("ListBoxItemBackgroundPressed", Palette.Surface2),
            ("ListBoxItemBackgroundSelected", Palette.AccentSoft), ("ListBoxItemBackgroundSelectedPointerOver", Palette.AccentSoft), ("ListBoxItemBackgroundSelectedPressed", Palette.AccentSoft),
            ("SystemControlHighlightListAccentLowBrush", Palette.AccentSoft), ("SystemControlHighlightListAccentMediumBrush", Palette.AccentSoft), ("SystemControlHighlightListAccentHighBrush", Palette.AccentSoft),
            ("SystemControlHighlightListLowBrush", Palette.Surface2), ("SystemControlHighlightListMediumBrush", Palette.Surface2) })
            projectList.Resources[key] = value;
        var top = new StackPanel { Children = { brand, newProject } };
        var settingsLink = Look.Button(Strings.T("Settings"), "settings", Look.Kind.Link);
        settingsLink.Click += (_, _) => OpenSide("settings");
        var foot = new Border { BorderBrush = Palette.Line, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 8, 0, 0), Child = new DockPanel { Children = { settingsLink } } };
        DockPanel.SetDock(settingsLink, Dock.Right); settingsLink.HorizontalAlignment = HorizontalAlignment.Right;
        var bottom = new StackPanel { Children = { now, foot } };
        var left = new Border { Background = Palette.Panel, BorderBrush = Palette.Line, BorderThickness = new Thickness(0, 0, 1, 0), Padding = new Thickness(12, 16),
            Child = new DockPanel { Children = { top, bottom, projectList } } };
        DockPanel.SetDock(top, Dock.Top); DockPanel.SetDock(bottom, Dock.Bottom);
        ShowNow();
        new DispatcherTimer(TimeSpan.FromSeconds(20), DispatcherPriority.Background, (_, _) => ShowNow()).Start();

        badge = new Border { Background = Palette.Surface2, CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 1), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Child = badgeText };
        var tools = new WrapPanel { LineSpacing = 6, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        overviewButton.IsVisible = false; overviewButton.IsChecked = true;
        overviewButton.Click += (_, _) => OpenSide(null);
        ToolTip.SetTip(overviewButton, Strings.T("Goal, team and progress"));
        tools.Children.Add(overviewButton);
        foreach (var (mode, button) in sideButtons)
        {
            tools.Children.Add(button);
            button.Click += (_, _) => OpenSide(button.IsChecked == true ? mode : null);
        }
        // Quit, as the red tab of the chat page: unfinished work is saved.
        var quit = Look.Tab(Strings.T("Quit"));
        quit.Foreground = Palette.Danger; quit.Margin = new Thickness(6, 0, 0, 0);
        quit.Resources["ToggleButtonForegroundPointerOver"] = Palette.Danger; quit.Resources["ToggleButtonForegroundPressed"] = Palette.Danger;
        quit.Click += async (_, _) =>
        {
            quit.IsChecked = false;
            if (await Confirm(Strings.T("Quit Planwharf? Unfinished work is saved, and Resume continues it next time."), Strings.T("Yes, quit")))
                (Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.Shutdown();
        };
        tools.Children.Add(quit);
        // The header spans the conversation and right panel. Give the tools a wrapping row when space is tight.
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        DockPanel.SetDock(badge, Dock.Right);
        var named = new DockPanel { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 12, 0), Children = { badge, title } };
        // The title trims, the Talk · Factory switch keeps its size, and the tools move to a second row when narrow,
        // so the header stays two rows at most and the thread keeps its height.
        factoryNavSwitch.Margin = new Thickness(0, 0, 12, 0); factoryNavSwitch.VerticalAlignment = VerticalAlignment.Center;
        var headerRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto"), Children = { named, factoryNavSwitch, tools } };
        Grid.SetColumn(factoryNavSwitch, 1);
        Grid.SetColumn(tools, 2);
        title.FontSize = 18;
        var header = new Border { BorderBrush = Palette.Line, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(20, 12), Child = headerRow };
        header.SizeChanged += (_, e) =>
        {
            // Below this the project's name had no room left beside the tabs.
            var narrow = e.NewSize.Width < 1320;
            Grid.SetColumn(tools, narrow ? 0 : 2);
            Grid.SetRow(tools, narrow ? 1 : 0);
            Grid.SetColumnSpan(tools, narrow ? 3 : 1);
            tools.Margin = narrow ? new Thickness(0, 6, 0, 0) : default;
        };

        dropButton.Margin = new Thickness(8, 0, 0, 0); dropButton.IsVisible = false;
        ToolTip.SetTip(dropButton, Strings.T("Close the stopped work, so the crew can start a new goal. Files in the project folder stay as they are."));
        dropButton.Click += async (_, _) => await DropWorkAsync();
        var workButtons = new WrapPanel { LineSpacing = 4, Children = { actionButton, dropButton } };
        var actions = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto"),
            Margin = new Thickness(0, 0, 0, 8), Children = { workButtons, hint } };
        Grid.SetColumn(hint, 1);
        actions.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 440;
            Grid.SetColumnSpan(workButtons, narrow ? 2 : 1);
            Grid.SetColumn(hint, narrow ? 0 : 1);
            Grid.SetRow(hint, narrow ? 1 : 0);
            Grid.SetColumnSpan(hint, narrow ? 2 : 1);
            hint.Margin = narrow ? new Thickness(0, 4, 0, 0) : new Thickness(10, 0, 0, 0);
        };
        send.Margin = new Thickness(8, 0, 0, 0); send.VerticalAlignment = VerticalAlignment.Stretch; send.VerticalContentAlignment = VerticalAlignment.Center;
        input.CornerRadius = new CornerRadius(10);
        var composer = new DockPanel { Children = { send, input } };
        DockPanel.SetDock(send, Dock.Right);
        var footer = new Border { Background = Palette.Background, BorderBrush = Palette.Line, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(20, 8, 20, 14), Child = new StackPanel { MaxWidth = 900, Children = { chatModes, timedRow, actions, composer } } };
        // The scroll bar takes room beside the messages only: without this the box below was not in line with them.
        threadScroll.ScrollChanged += (_, _) => footer.Padding = new Thickness(20, 8, threadScroll.Extent.Height > threadScroll.Viewport.Height ? 34 : 20, 14);
        chatModes.Bind(async mode =>
        {
            if (api == null || projectId == null) return;
            var id = projectId;
            savingChatPolicy.Add(id);
            Render();
            try { await DoAsync(() => api.SetChatModeAsync(id, mode), Strings.T("Saved."), afterCurrent: true); }
            finally
            {
                savingChatPolicy.Remove(id);
                if (!closed) Render();
            }
        });
        middle = new DockPanel { Children = { footer, new Panel { Children = { threadScroll, toBottom } } } };
        DockPanel.SetDock(footer, Dock.Bottom);
        var close = Look.Button("", "close", Look.Kind.Quiet);
        close.Content = Look.Icon("close", 18); close.Padding = new Thickness(6); close.Foreground = Palette.Text;
        ToolTip.SetTip(close, Strings.T("Close"));
        close.Click += (_, _) => OpenSide(null);
        var sideHead = new Border { BorderBrush = Palette.Line, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(16, 10, 10, 10), Child = new DockPanel { Children = { close, sideTitle } } };
        DockPanel.SetDock(close, Dock.Right);
        DockPanel.SetDock(sideHead, Dock.Top);
        sidePanel = new Border { Width = 380, IsVisible = false, Background = Palette.Panel, BorderBrush = Palette.Line, BorderThickness = new Thickness(1, 0, 0, 0),
            Child = new DockPanel { Children = { sideHead, new ScrollViewer { Content = side, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled } } } };

        goalSidebarScroll = new ScrollViewer { Content = goalSidebarContent, Focusable = true, IsScrollChainingEnabled = false,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        AutomationProperties.SetAutomationId(goalSidebarScroll, "GoalSidebarScroll");
        goalSidebar = new Border { Width = 250, IsVisible = false, Background = Palette.Panel, BorderBrush = Palette.Line,
            BorderThickness = new Thickness(1, 0, 0, 0), Child = goalSidebarScroll };
        AutomationProperties.SetAutomationId(goalSidebar, "GoalSidebar");

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("260,*,Auto"), RowDefinitions = new RowDefinitions("Auto,*") };
        grid.Children.Add(left); grid.Children.Add(header); grid.Children.Add(middle); grid.Children.Add(factoryView); grid.Children.Add(goalSidebar); grid.Children.Add(sidePanel);
        Grid.SetRowSpan(left, 2);
        Grid.SetColumn(header, 1); Grid.SetColumnSpan(header, 2);
        Grid.SetRow(middle, 1); Grid.SetColumn(middle, 1);
        Grid.SetRow(factoryView, 1); Grid.SetColumn(factoryView, 1);
        Grid.SetRow(goalSidebar, 1); Grid.SetColumn(goalSidebar, 2);
        Grid.SetRow(sidePanel, 1); Grid.SetColumn(sidePanel, 2);
        SetUpSize(grid);

        send.Click += async (_, _) => await SendAsync();
        // Enter sends; Shift+Enter starts a new line. The box keeps every line of a pasted message
        // (a single-line box would keep only the first). Handled before the box adds the line break.
        input.AddHandler(KeyDownEvent, async (_, e) =>
        {
            if (e.Key != Key.Enter || e.KeyModifiers.HasFlag(KeyModifiers.Shift)) return;
            e.Handled = true;
            await SendAsync();
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        actionButton.Click += async (_, _) =>
        {
            if (displayedFooterProject is { } view) await ActAsync(view.Id, view.Action);
        };
        title.Text = Strings.T("Starting Planwharf\u2026"); hint.Text = Strings.T("Starting the local Planwharf server.");
        actionButton.IsEnabled = send.IsEnabled = false;
    }

    void ShowNow() => now.Text = DateTime.Now.ToString("ddd, MMM d  HH:mm", Strings.Culture);

    // The logo's needle, turning while anything is being worked on.
    Canvas? needle;
    System.Threading.CancellationTokenSource? needleTurning;
    void SpinBrand(bool on)
    {
        if (needle == null || on == (needleTurning != null)) return;
        if (!on) { needleTurning!.Cancel(); needleTurning = null; ((RotateTransform)needle.RenderTransform!).Angle = 40; return; }
        needleTurning = new System.Threading.CancellationTokenSource();
        var turn = new Avalonia.Animation.Animation { Duration = TimeSpan.FromSeconds(2.4), IterationCount = Avalonia.Animation.IterationCount.Infinite, Children = {
            new Avalonia.Animation.KeyFrame { Cue = new Avalonia.Animation.Cue(0), Setters = { new Avalonia.Styling.Setter(RotateTransform.AngleProperty, 40d) } },
            new Avalonia.Animation.KeyFrame { Cue = new Avalonia.Animation.Cue(1), Setters = { new Avalonia.Styling.Setter(RotateTransform.AngleProperty, 400d) } } } };
        _ = turn.RunAsync(needle, needleTurning.Token);
    }

    // The compass follows the selected main colour.
    Control BrandMark()
    {
        var canvas = new Canvas { Width = 64, Height = 64 };
        var green = Palette.Accent;
        canvas.Children.Add(new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M11.5,32 A20.5,20.5 0 1 0 52.5,32 A20.5,20.5 0 1 0 11.5,32 Z M32 12v5.5M32 46.5V52M12 32h5.5M46.5 32H52"), Stroke = green, StrokeThickness = 4.2, StrokeLineCap = PenLineCap.Round });
        needle = new Canvas { Width = 64, Height = 64, RenderTransform = new RotateTransform(40), RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative) };
        needle.Children.Add(new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M32 16 36 32H28Z"), Fill = green });
        needle.Children.Add(new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M32 48 36 32H28Z"), Fill = Brush.Parse("#eef3ef") });
        canvas.Children.Add(needle);
        return new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(9), Background = Brush.Parse("#101312"), Child = new Viewbox { Child = canvas } };
    }

    public void Connect(PlanwharfApi connected)
    {
        api = connected;
        OnFactoryProjectChanged();
        if (desktopAlerts == null)
        {
            desktopAlerts = new DesktopAlerts(this);
            AlertReceived = desktopAlerts.Show;
            Activated += (_, _) => desktopAlerts.ClearAttention();
            Closing += (_, _) => desktopAlerts.Dispose();
        }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += async (_, _) => await TimedReadAsync();
        timer.Start();
        // A window replaced by a new look stops asking the server.
        Closed += (_, _) => timer.Stop();
        _ = RefreshAsync(readOnly: false);
    }

    // A reading copies the whole state. Every 2 seconds it kept one processor core more than half busy, and warm, with
    // nothing going on (owner's computer, 23 December 2026). With nobody at work, one in five is enough: that one also
    // moves the work on. Whatever the owner does in the window reads at once, as always.
    internal Task TimedReadAsync()
    {
        var full = ticks++ % 5 == 0;
        return full || !Quiet() ? RefreshAsync(readOnly: !full) : Task.CompletedTask;
    }

    bool Quiet()
    {
        if (snapshot == null || busy || timedStop != null || pendingByProject.Count > 0 || savingTeam.Count > 0) return false;
        if (Flag(snapshot["modelsChecking"]) || snapshot["thinkingByProject"] is JsonObject { Count: > 0 } || pullPayload?["fixing"] is JsonArray { Count: > 0 }) return false;
        if ((snapshot["researches"] as JsonArray ?? []).OfType<JsonObject>().Any(row => Str(row["status"]) == "watching")) return false;
        return ProjectViews.Projects(snapshot).All(project => WorkingNow(project.Id) == null
            && ProjectViews.Project(snapshot, project.Id)?.Action is not (CrewAction.StopTheCrew or CrewAction.StopWork));
    }

    // The same window drawn again with the current look: same project, same panel, same server.
    public MainWindow Rebuilt()
    {
        var fresh = new MainWindow(version) { Width = Width, Height = Height, Position = Position, WindowState = WindowState };
        fresh.projectId = projectId;
        fresh.projectsRoot = projectsRoot;
        foreach (var (groupKey, expanded) in crewGroupExpanded) fresh.crewGroupExpanded[groupKey] = expanded;
        foreach (var (key, draft) in decisionDraft) fresh.decisionDraft[key] = draft;
        foreach (var (key, err) in decisionError) fresh.decisionError[key] = err;
        foreach (var key in decisionCompleted.Keys) fresh.decisionCompleted[key] = 0;
        if (api != null) fresh.Connect(api);
        if (snapshot != null) fresh.Show(snapshot);
        fresh.OpenSide(sideMode);
        if (IsFactoryView) fresh.OpenFactory(); else fresh.OpenTalk();
        return fresh;
    }

    public void ShowError(string message) { title.Text = Strings.T("Planwharf could not start"); hint.Text = message; hint.Foreground = Palette.Danger; }

    // Shows a snapshot of the server's state; the window redraws only what changed.
    public void Show(JsonNode state)
    {
        // A refresh started before closing can complete after a replacement window opens.
        if (closed) return;
        state = ProtectCompletedDecisions(state);
        foreach (var edit in savingTeam) edit(state);
        // A decision may change without any work status, step or chat message changing.
        var oldDecisions = projectId == null ? null : RowOf(projectId)?["openDecisions"];
        var newDecisions = (state["projects"] as JsonArray)?.OfType<JsonObject>()
            .FirstOrDefault(row => Str(row["id"]) == projectId)?["openDecisions"];
        if (!JsonNode.DeepEquals(oldDecisions, newDecisions)) threadSig = null;
        var alerts = WorkAlerts.Decide(snapshot, state, Prefs.Alerts);
        snapshot = state;
        foreach (var alert in alerts) AlertReceived?.Invoke(alert);
        Render();
    }

    // For the window tests: the repository as the server would report it.
    public void ShowRepo(string projectId, string workId, JsonNode repository)
    {
        repos[projectId + "|" + workId] = WorkDetails.Repo(repository); repoRaw[projectId] = (repository, null);
        threadSig = sideSig = null; Render();
    }

    public void OpenSide(string? mode)
    {
        if (mode == "settings" && api != null) _ = LoadSettingsAsync();
        sideMode = mode; sideSig = null;
        FitColumns();
        sideTitle.Text = mode != null && sideTitles.TryGetValue(mode, out var named) ? named : "";
        foreach (var (name, button) in sideButtons) button.IsChecked = name == mode;
        overviewButton.IsChecked = mode == null;
        if (mode == "files" && projectId != null && !repoRaw.ContainsKey(projectId)) _ = LoadRepoAsync(projectId, CurrentWorkId(), false);
        if (mode == "usage") { _ = LoadProviderStatusAsync(); WatchComputer(); }
        if (mode == "team") _ = LoadLocalStateAsync();
        if (mode == "pulls" && pullPayload == null) _ = LoadPullsAsync(false);
        if (mode == "decisions" && decisionsPayload == null) _ = LoadDecisionsAsync(false);
        if (mode == "logs") OnLogsOpened();
        sidePanel.IsVisible = mode != null;
        Render();
    }


    // A state holds every project, but the team of one only. The project the owner clicks is shown at once from the state
    // already read (owner, 22 December 2026: changing project waited for the next reading), with its team as last seen.
    static readonly string[] TeamFields = ["models", "orchestratorId", "selectedOrchestratorId", "orchestratorLabel", "orchestrators", "orchestratorUnavailableReason",
        "orchestratorFallbackFrom", "teamProjectId", "ownTeam", "leadOrder", "leadBackups", "leadBackupsAtLimit"];
    readonly Dictionary<string, JsonObject> keptTeams = [];

    void KeepTeam()
    {
        if (snapshot is JsonObject state && Str(state["teamProjectId"]) is { Length: > 0 } id)
            keptTeams[id] = new JsonObject(TeamFields.Where(state.ContainsKey).Select(name => KeyValuePair.Create(name, state[name]?.DeepClone())));
    }

    void UseKeptTeam()
    {
        if (snapshot is not JsonObject state || projectId == null || !keptTeams.TryGetValue(projectId, out var kept)) return;
        foreach (var name in TeamFields)
            if (kept.TryGetPropertyValue(name, out var value)) state[name] = value?.DeepClone(); else state.Remove(name);
    }

    // False while the state on screen has the team of another project.
    bool TeamRead => Str(snapshot?["teamProjectId"]) is not { Length: > 0 } id || id == projectId;

    async Task RefreshAsync(bool readOnly, bool queueAfterCurrent = false)
    {
        if (api == null) return;
        // A post-change read supersedes an in-flight read instead of letting pre-save truth repaint.
        if (refreshing && !queueAfterCurrent) return;
        var generation = ++snapshotRequestGeneration;
        refreshing = true;
        var retryRefresh = false;
        try
        {
            var edits = teamEdits;
            var asked = projectId;
            var state = await api.SnapshotAsync(readOnly, asked);
            if (closed || generation != snapshotRequestGeneration) return;
            // Read before the team or the open project changed: showing it would put a button back for a moment, or show
            // the team of the project just left.
            if (edits == teamEdits && (asked == null || asked == projectId))
            {
                // Do not clear the start lock merely because a newer read arrived: a stale idle
                // snapshot is still a valid duplicate-start hazard. Clear it once a read started
                // after the start completed reports a non-start action (or that the project is gone).
                foreach (var id in startsAwaitingRead.Keys.Where(id => startsAwaitingRead[id] <= generation
                    && (ProjectViews.Project(state, id) is not { } current || current.Id != id
                        || current.Action is not CrewAction.LetTheCrewDoIt)).ToArray())
                    startsAwaitingRead.Remove(id);
                Show(state);
                ConfirmCompletedDecisions(state, generation);
            }
            else
            {
                retryRefresh = true;
            }
            await RefreshPhoneStatusAsync();
            if (closed || generation != snapshotRequestGeneration) return;
            if (sideMode == "team") _ = LoadLocalStateAsync();
            if (sideMode == "pulls" && pullPayload?["fixing"] is JsonArray { Count: > 0 } && ticks % 2 == 0) _ = LoadPullsAsync(false);
        }
        catch (Exception error)
        {
            if (!closed && generation == snapshotRequestGeneration)
                hint.Text = Strings.T("Planwharf is not answering: ") + error.Message;
        }
        finally
        {
            if (generation == snapshotRequestGeneration)
            {
                refreshing = false;
                if (retryRefresh && !closed) await RefreshAsync(readOnly: true);
            }
        }
    }

    void Render()
    {
        if (snapshot == null)
        {
            if (IsFactoryView) RenderFactory();
            return;
        }
        var projects = ProjectViews.Projects(snapshot);
        if (projectId == null || projects.All(p => p.Id != projectId))
        {
            var nextProjectId = projects.FirstOrDefault()?.Id;
            if (!string.Equals(projectId, nextProjectId, StringComparison.Ordinal))
            {
                projectId = nextProjectId;
                ResetLogsState();
                OnFactoryProjectChanged();
            }
        }
        RenderProjects(projects);
        var openCount = (snapshot?["decisionsInbox"]?["openCount"] is JsonValue ocVal && ocVal.TryGetValue<int>(out var oc) ? oc : (snapshot?["decisionsInbox"]?["open"] as JsonArray)?.Count)
            ?? (decisionsPayload?["openCount"] is JsonValue dpVal && dpVal.TryGetValue<int>(out var dpc) ? dpc : (decisionsPayload?["open"] as JsonArray)?.Count ?? 0);
        UpdateDecisionsTab(openCount);
        CheckTimedStop();
        var view = ProjectViews.Project(snapshot!, projectId);
        RenderFooter(view);
        RenderGoalSidebar(view);
        if (IsFactoryView) RenderFactory();
        if (view == null)
        {
            title.Text = Strings.T("Welcome"); badgeText.Text = "";
            chatModes.IsVisible = false;
            hint.Text = Strings.T("Create a project to begin: \u002B New project."); hint.Foreground = Palette.Muted; actionButton.IsEnabled = false;
            RenderWelcome();
            RenderSide(null);
            if (badge != null) badge.IsVisible = false;
            return;
        }
        title.Text = SavingModes.Beside(view.Name, view.SavingMode);
        var workingNow = WorkingNow(view.Id);
        badgeText.Text = workingNow is { } work ? ChatViews.WorkingText(work.Who, work.Since, DateTimeOffset.UtcNow) : view.Status;
        // The accent while working, green when all is well; warn when attention is needed.
        var attention = workingNow == null && (view.StatusKind == "attention"
            || (view.StatusKind.Length == 0 && (view.Status == Strings.T("Tests did not run")
                || view.Status == Strings.T("Checks failed")
                || view.Status == Strings.T("Checks timed out")
                || view.Status == Strings.T("Finished: check the result"))));
        var good = workingNow != null || (!attention && (view.StatusKind == "done" || view.Status == Strings.T("Done") || view.Status == Strings.T("Goal reached")));
        badgeText.Foreground = workingNow != null ? Palette.Accent : good ? Palette.Good : attention ? Palette.Warn : Palette.Muted;
        if (badge != null) badge.Background = workingNow != null ? Palette.AccentSoft : good ? Palette.GoodSoft : attention ? Palette.WarnSoft : Palette.Surface2;
        var currentSplitSig = view.Id + ":" + view.Work?.GoalSplit?.GoalId + ":" + RowOf(view.Id)?["goalSize"]?.ToJsonString() + ":" + RowOf(view.Id)?["goalSplit"]?.ToJsonString();
        if (splitSig != currentSplitSig) { threadSig = null; splitSig = currentSplitSig; }
        RenderThread(view);
        RenderSide(view);
        if (badge != null) badge.IsVisible = badgeText.Text?.Length > 0;
    }

    // What the work card shows besides the steps, read once per refresh; it also decides when to redraw.
    sealed record CardData(IReadOnlyList<string> Summary, IReadOnlyList<(string Model, string Text)> Usage, (string Who, string Text) Activity,
        IReadOnlyList<AlertView> Alerts, RepoView? Repo, string Since, string Took, bool AutoApprove);

    CardData? Card(ProjectView view)
    {
        if (view.Work is not { Row: { } row } work) return new CardData([], [], ("", ""), WorkDetails.Alerts(snapshot!, view.Id), null, "", "", false);
        var team = TeamViews.Team(snapshot!);
        string Label(string id) => team.Models.FirstOrDefault(model => model.Id == id)?.Label ?? "";
        int? Quota(string id) => team.Models.FirstOrDefault(model => model.Id == id)?.QuotaLeft;
        // Quota when the work started, to show before -> after (kept while the app is open).
        if (!quotaStart.TryGetValue(work.Id, out var start)) quotaStart[work.Id] = start = new Dictionary<string, int?>();
        if (work.Steps.Any(step => step.Status == "working"))
            foreach (var id in work.Steps.Select(step => step.ModelId).Where(id => id.Length > 0).Distinct()) start.TryAdd(id, Quota(id));
        var auto = snapshot!["autonomy"]?[view.Id];
        var stop = auto?["stopReason"] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
        RepoView? repo = null;
        if (work.Status == "COMPLETE")
        {
            // Read again for each finished piece of work: the folder changed. Forced, because the engine keeps a
            // read for a minute, and one taken while the crew worked has none of its commits (no Push button).
            if (!repos.TryGetValue(view.Id + "|" + work.Id, out repo)) _ = LoadRepoAsync(view.Id, work.Id, true);
        }
        var changed = repo is { Git: true } ? repo.Uncommitted : null;
        return new CardData(
            work.Status == "COMPLETE" || IsStopped(work) ? WorkDetails.Summary(row, stop, work.Status == "COMPLETE" ? changed : null, Label) : [],
            WorkDetails.Usage(snapshot!, row, start, Label, Quota),
            WorkDetails.Activity(row, Label), WorkDetails.Alerts(snapshot!, view.Id), repo,
            WorkDetails.Duration(WorkDetails.Between(work.StartedAt, DateTimeOffset.UtcNow.ToString("o"))),
            WorkDetails.Duration(WorkDetails.Between(work.StartedAt, work.CompletedAt)),
            auto?["enabled"] is JsonValue enabled && enabled.TryGetValue<bool>(out var on) && on);
    }

    // Work running again after Resume is at work, even while an older checkpoint is still saved.
    static bool IsStopped(WorkView work) => work.Status is "FAILED" or "BLOCKED" or "PAUSED" or "STOPPED" or "CHECKPOINTED"
        || work.CanResume && work.Status is not ("COMPLETE" or "RUNNING") && !work.Steps.Any(step => step.Status == "working");

    static Control Note(string text) => new Border { BorderBrush = Palette.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(Look.SectionRadius), Padding = new Thickness(14, 10),
        Child = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Palette.Muted, FontSize = 14 } };

    // A dashed note with a sign in front, as the chat page's hint under the lead's plan.
    static Control Hint(string icon, Control body)
    {
        var dashes = new Avalonia.Controls.Shapes.Rectangle { Stroke = Palette.Line, StrokeThickness = 1, StrokeDashArray = [4, 3], RadiusX = 12, RadiusY = 12 };
        var content = new Border { Padding = new Thickness(14, 12), Child = new DockPanel { Children = { Look.Icon(icon, 16, Palette.Muted), body } } };
        var sign = (Control)((DockPanel)content.Child!).Children[0];
        sign.VerticalAlignment = VerticalAlignment.Top; sign.Margin = new Thickness(0, 1, 8, 0);
        DockPanel.SetDock(sign, Dock.Left);
        return new Panel { Children = { dashes, content } };
    }

    static TextBlock Line(string text, IBrush? color = null, double size = 14, FontWeight? weight = null) =>
        new() { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = color ?? Palette.Text, FontSize = size, FontWeight = weight ?? FontWeight.Normal };

    static Control List(string heading, IEnumerable<string> lines)
    {
        var panel = new StackPanel { Spacing = 3, Margin = new Thickness(0, 4, 0, 0), Children = { Line(heading, Palette.Text, 14, FontWeight.SemiBold) } };
        foreach (var line in lines) panel.Children.Add(Line("• " + line, Palette.Muted, 14));
        return panel;
    }

    // A section that opens and closes, as the chat page's details: a small line with a triangle, the
    // content in a soft box below.
    static FoldBox Fold(string header, Control content) => new(header, content);

    // The conversation is drawn again at every change: a section stays as the owner left it (owner, 22 December 2026:
    // "Steps and results" closed by itself).
    FoldBox Kept(string key, FoldBox fold, bool open = false)
    {
        fold.IsExpanded = folds.TryGetValue(key, out var left) ? left : open;
        fold.Toggled += opened => folds[key] = opened;
        return fold;
    }

    sealed class FoldBox : StackPanel
    {
        readonly Border body;
        readonly TextBlock arrow = new() { FontSize = 13, Foreground = Palette.Muted, VerticalAlignment = VerticalAlignment.Center, Width = 12 };
        bool open;
        public event Action<bool>? Toggled;

        public FoldBox(string header, Control content)
        {
            Spacing = 6;
            var head = new Button { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0), Foreground = Palette.Muted, FontSize = 14,
                Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
                Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { arrow, new TextBlock { Text = header, VerticalAlignment = VerticalAlignment.Center } } } };
            head.Resources["ButtonBackgroundPointerOver"] = Brushes.Transparent; head.Resources["ButtonBackgroundPressed"] = Brushes.Transparent;
            head.Resources["ButtonForegroundPointerOver"] = Palette.Text; head.Resources["ButtonForegroundPressed"] = Palette.Text;
            head.Click += (_, _) => { IsExpanded = !open; Toggled?.Invoke(open); };
            body = new Border { Background = Palette.Surface2, CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8), Child = content };
            Children.Add(head); Children.Add(body);
            IsExpanded = true;
        }

        public bool IsExpanded
        {
            get => open;
            set { open = value; body.IsVisible = value; arrow.Text = value ? "▼" : "▶"; }
        }
    }

    Control AlertsCard(string projectId, IReadOnlyList<AlertView> alerts)
    {
        var panel = new StackPanel { Spacing = 8, Children = { Look.Head("alert", Palette.Warn, Palette.WarnSoft, Strings.T("Something needs a look"), 17) } };
        foreach (var alert in alerts)
        {
            var ignore = Small(Strings.T("Ignore")); ignore.VerticalAlignment = VerticalAlignment.Top;
            ignore.Click += async (_, _) => await DoAsync(() => api!.IgnoreAlertAsync(projectId, alert.Id), Strings.T("Ignored."));
            var row = new DockPanel { Children = { ignore, new StackPanel { Children = { Line(alert.Title, Palette.Text, 14, FontWeight.SemiBold), Line(alert.Message, Palette.Muted, 13) } } } };
            DockPanel.SetDock(ignore, Dock.Right);
            panel.Children.Add(row);
        }
        panel.Children.Add(Line(Strings.T("Planwharf checks the work itself; this is a reason to look, not proof that something broke."), Palette.Muted, 12));
        return new Border { BorderBrush = Palette.Warn, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(Look.SectionRadius), Padding = new Thickness(18, 14), Child = panel };
    }

    // checking: every step is done but the crew is still on, so the lead is still checking the result and may
    // send it back. It is not finished yet: no "Work finished", no commit or push until the checks end.
    Control WorkCard(string projectId, WorkView work, TeamView team, CardData card, string savingMode = SavingModes.Normal, bool checking = false)
    {
        if (work.Status == "COMPLETE" && checking) return CheckingCard(projectId, work, team);
        var done = work.Status == "COMPLETE";
        var stopped = !done && IsStopped(work);
        var proposal = work.Status == "READY_FOR_APPROVAL";
        var live = Strings.T("Crew at work");
        // One state only: the card read "Work finished" in green over "Tests failed" in red (owner, 28 December 2026).
        var seen = work.CheckOutcomes ?? ProjectViews.ResolveCheckOutcomes(work.Row);
        var unmet = done && (seen.HasUnmet || seen.State is CheckOutcomes.Failed or CheckOutcomes.TimedOut or CheckOutcomes.DidNotRun
            || work.Steps.Any(step => step.Role == "Verify" && step.Status is "failed" or "blocked") || WorkDetails.OpenProblems((work.Row?["results"] as JsonArray ?? []).OfType<JsonObject>()).Count > 0);
        var heading = unmet ? seen.State == CheckOutcomes.DidNotRun ? Strings.T("Work done, but a check did not run")
            : seen.State is CheckOutcomes.Passed or CheckOutcomes.Unknown && seen.HasUnmet ? Strings.T("Work done, but a check is not confirmed") : Strings.T("Work done, but a check did not pass") : done ? Strings.T("Work finished") : stopped ? Strings.T("Work stopped") : proposal ? Strings.T("The lead proposes this work") : live;
        var (icon, tone, soft) = unmet ? ("alert", Palette.Warn, Palette.WarnSoft) : done ? ("check", Palette.Good, Palette.GoodSoft) : stopped ? ("alert", Palette.Warn, Palette.WarnSoft) : proposal ? ("lead", Palette.Lead, Palette.LeadSoft) : ("rocket", Palette.Accent, Palette.AccentSoft);
        var panel = Look.Section(icon, tone, soft, heading);
        // The usual saving mode is not worth a word; another one is.
        if (heading == live) Look.Aside(panel, string.Join(", ", new[] { savingMode == SavingModes.Normal ? "" : SavingModes.Label(savingMode), card.Since }.Where(part => part.Length > 0)));
        // The thread already contributes its spacing to the gap between card edges.
        panel.Margin = new Thickness(0, 0, 0, (panel.IsCard ? Look.SectionGap : Look.PlainSectionGap) - thread.Spacing);
        if (SplitPanel(projectId, work.GoalSplit) is { } splitPanel) panel.Children.Add(splitPanel);
        if (done)
        {
            // --- Line 1: What was done ---
            var wholeFallback = WholeWorkFallback(work);
            var leadText = work.PlainSummary.Length > 0 ? work.PlainSummary
                : wholeFallback.Length > 0 ? wholeFallback
                : Strings.T("Work completed.");
            panel.Children.Add(Line(leadText, Palette.Text, 15, FontWeight.Normal));

            // --- Line 2: Does it work ---
            var rawResults = (work.Row?["results"] as JsonArray ?? []).OfType<JsonObject>().ToList();
            var problems = WorkDetails.OpenProblems(rawResults);
            var verifyStep = work.Steps.FirstOrDefault(s => s.Role == "Verify");
            var auto = snapshot?["autonomy"]?[projectId];
            var stop = auto?["stopReason"] is JsonValue value && value.TryGetValue<string>(out var text) ? text : Str(work.Row?["stopReason"]);
            var reason = (stop ?? "").Split(':')[0];
            var checks = work.CheckOutcomes ?? ProjectViews.ResolveCheckOutcomes(work.Row);

            string doesItWorkText;
            IBrush doesItWorkColor;
            if (problems.Count > 0)
            {
                var said = Str(problems[0]["summary"]).Trim();
                doesItWorkText = Strings.Format("Verification failed: {0}", said.Length > 0 ? said : Strings.T("a check failed"));
                doesItWorkColor = Palette.Danger;
            }
            else if (verifyStep?.Status is "failed" or "blocked")
            {
                doesItWorkText = Strings.T("Verification failed: tests or checks did not pass.");
                doesItWorkColor = Palette.Danger;
            }
            else if (checks.State == CheckOutcomes.Failed)
            {
                doesItWorkText = checks.UnresolvedDetail.Length > 0
                    ? Strings.Format("Tests failed: {0}", checks.UnresolvedDetail)
                    : Strings.T("Tests or checks failed.");
                doesItWorkColor = Palette.Danger;
            }
            else if (checks.State == CheckOutcomes.DidNotRun)
            {
                doesItWorkText = checks.UnresolvedDetail.Length > 0
                    ? Strings.Format("Tests did not run: {0}", checks.UnresolvedDetail)
                    : Strings.T("Tests did not run");
                doesItWorkColor = Palette.Warn;
            }
            else if (checks.State == CheckOutcomes.TimedOut)
            {
                doesItWorkText = checks.UnresolvedDetail.Length > 0
                    ? Strings.Format("Tests timed out: {0}", checks.UnresolvedDetail)
                    : Strings.T("Tests timed out.");
                doesItWorkColor = Palette.Danger;
            }
            else if (checks.HasUnmet)
            {
                doesItWorkText = checks.IsReportedOnly
                    ? Strings.T("Tests were reported, but execution was not observed.")
                    : Strings.T("Check results could not be confirmed.");
                doesItWorkColor = Palette.Warn;
            }
            else if (checks.IsLegacy)
            {
                doesItWorkText = Strings.T("No observed test results recorded.");
                doesItWorkColor = Palette.Warn;
            }
            else if (!checks.HasObservedPass)
            {
                doesItWorkText = Strings.T("No runtime tests were required or run.");
                doesItWorkColor = Palette.Muted;
            }
            else if (reason is "LEAD_UNCONFIRMED" or "UNREADABLE_LEAD_DECISION")
            {
                doesItWorkText = Strings.T("Tests passed, but the lead did not confirm the goal: check the result.");
                doesItWorkColor = Palette.Warn;
            }
            else
            {
                doesItWorkText = Strings.T("Tests passed and verification confirmed the goal.");
                doesItWorkColor = Palette.Good;
            }
            panel.Children.Add(Line(doesItWorkText, doesItWorkColor, 14, FontWeight.SemiBold));
            foreach (var check in checks.Unmet) if (UnmetRuns(check, rawResults) is { } told) panel.Children.Add(told);

            // --- Line 3: What to do now + button ---
            // Only decisions still open in the engine: one the lead or Planwharf already answered is not asked again.
            var decisions = work.OpenDecisions;
            string whatNowText;
            Button? whatNowButton;
            var folder = Str(work.Row?["folder"]);

            Button? secondButton = null;
            string? warning = null;
            Button PushButton(int ahead, Look.Kind kind)
            {
                var button = Look.Button(Strings.Format(ahead == 1 ? "Push {0} commit to GitHub" : "Push {0} commits to GitHub", ahead), "rocket", kind);
                button.Click += async (_, _) => await CommitAsync(projectId, work.Id, false, ahead, "push", true);
                return button;
            }

            // The owner decides: commits waiting to go to GitHub are offered here too, not only inside the fold
            // (owner, 13 December 2026: "I pushed with the hidden button"). The fix comes first (30 December 2026).
            void PushAnyway()
            {
                if (card.Repo is not { Git: true, Ahead: > 0 } waiting) return;
                secondButton = PushButton(waiting.Ahead, Look.Kind.Small);
                warning = Strings.T("You can push now, but the problem goes to GitHub too.");
            }

            Button TellLeadToFixButton()
            {
                var button = Look.Button(Strings.T("Tell the lead to fix it"), "alert", Look.Kind.Primary);
                button.Click += (_, _) =>
                {
                    var first = checks.Unmet.FirstOrDefault();
                    input.Text = Strings.T("Fix the failed check.") + (first is null ? "" : " " + first.Command
                        + (first.Runs.LastOrDefault()?.Exit is { } code ? " (" + Strings.Format("exit code {0}", code) + ")" : ""));
                    input.Focus();
                };
                return button;
            }

            if (problems.Count > 0 || verifyStep?.Status is "failed" or "blocked")
            {
                whatNowText = Strings.T("The crew built the work, but the final check found a problem. Press Tell the lead to fix it, then Send.");
                whatNowButton = TellLeadToFixButton();
                PushAnyway();
            }
            else if (decisions.Count > 0)
            {
                whatNowText = decisions.Count == 1 ? Strings.T("Answer the decision below to go on.") : Strings.T("Answer the decisions below to go on.");
                whatNowButton = null;
            }
            else if (checks.HasUnmet || checks.State is CheckOutcomes.DidNotRun or CheckOutcomes.Failed or CheckOutcomes.TimedOut)
            {
                whatNowText = checks.State switch
                {
                    CheckOutcomes.Failed => Strings.T("The crew built the work, but a check found a problem. Press Tell the lead to fix it, then Send."),
                    CheckOutcomes.TimedOut => Strings.T("The crew built the work, but a check took too long and was stopped. Press Tell the lead to fix it, then Send."),
                    CheckOutcomes.DidNotRun => Strings.T("The crew built the work, but a check could not start, so nobody knows yet if it works. Press Tell the lead to fix it, then Send."),
                    _ => Strings.T("The crew built the work, but Planwharf did not see the check pass. Press Tell the lead to fix it, then Send.")
                };
                whatNowButton = TellLeadToFixButton();
                PushAnyway();
            }
            else if (card.Repo is { Git: true } repo && repo.Ahead > 0)
            {
                whatNowText = Strings.T("Review the changed files and push the branch to GitHub.");
                // With changed files too, "Commit and push" below saves everything: only that one stands out.
                whatNowButton = PushButton(repo.Ahead, repo.Uncommitted > 0 ? Look.Kind.Small : Look.Kind.Primary);
            }
            else if (card.Repo is { Git: true, Uncommitted: > 0 } uncommittedRepo)
            {
                whatNowText = Strings.T("Review the changed files and commit when you are happy.");
                whatNowButton = Look.Button(Strings.T("See changed files"), "file", Look.Kind.Small);
                whatNowButton.Click += (_, _) => OpenSide("files");
            }
            else
            {
                whatNowText = Strings.T("Try the result in the project folder.");
                whatNowButton = Look.Button(Strings.T("Open project folder"), "folder", Look.Kind.Primary);
                whatNowButton.Click += (_, _) =>
                {
                    if (folder.Length > 0)
                    {
                        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = folder, UseShellExecute = true }); } catch { }
                    }
                };
            }

            // Both the sentence and the actions keep their room at narrow chat widths.
            var line3 = new StackPanel { Spacing = Look.SectionSpacing };
            line3.Children.Add(new TextBlock { Text = whatNowText, Foreground = Palette.Text, FontSize = 14, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
            var buttons = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
            if (whatNowButton != null) buttons.Children.Add(whatNowButton);
            if (secondButton != null) buttons.Children.Add(secondButton);
            if (buttons.Children.Count > 0) line3.Children.Add(buttons);
            if (warning != null) line3.Children.Add(Line(warning, Palette.Warn, 13));
            panel.Children.Add(line3);
            // Job 80b: open decisions are rendered inline in the thread as an orange DecisionThreadCard.
            // Work to commit, and what git answered, stay in view (owner, 23 December 2026: "why is commit and push hidden?").
            // Commits that only wait for GitHub have their button above.
            var git = GitBox(projectId, work, card.Repo, unmet);
            var gitInView = card.Repo is { Uncommitted: > 0 } || gitBusy.GetValueOrDefault(projectId) != null || gitSaid.GetValueOrDefault(projectId) != default;
            if (git != null && gitInView) panel.Children.Add(git);

            // --- Details fold closed by default ---
            var details = new StackPanel { Spacing = 8 };

            foreach (var step in work.Steps) details.Children.Add(StepRow(step, team, editable: false));
            foreach (var (command, exit) in checks.AsExpected)
                details.Children.Add(Line(Strings.Format("Ended as expected, with exit code {0}: {1}", exit, command), Palette.Muted, 14));

            if (work.Results.Count > 0) details.Children.Add(List(Strings.T("What each worker reported"), work.Results));
            else if (card.Summary.Count > 0) details.Children.Add(List(Strings.T("Summary"), card.Summary));

            var changed = card.Repo is { Git: true } r ? Strings.Format("{0} files not yet committed", r.Uncommitted) : card.Repo == null ? Strings.T("Counting changed files\u2026") : Strings.T("Changed files: unknown");
            details.Children.Add(Line(string.Join(", ", new[] { Strings.Format("{0}/{1} steps done", work.Done, work.Total), card.Took.Length > 0 ? Strings.Format("{0} from start to end, pauses included", card.Took) : "", changed }.Where(part => part.Length > 0)), Palette.Muted, 14));

            var seeFiles = Look.Button(Strings.T("See changed files"), "file", Look.Kind.Small);
            seeFiles.Click += (_, _) => OpenSide("files");
            var seeUsage = Look.Button(Strings.T("See usage"), "usage", Look.Kind.Small);
            seeUsage.Click += (_, _) => OpenSide("usage");
            details.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { seeFiles, seeUsage } });
            if (git != null && !gitInView) details.Children.Add(git);

            if (card.Usage.Count > 0)
            {
                var usage = new StackPanel { Spacing = 6, Margin = new Thickness(0, 4, 0, 0), Children = {
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { Look.Icon("usage", 16, Palette.Text), new TextBlock { Text = Strings.T("What this work used"), FontSize = 14, Foreground = Palette.Text } } } } };
                foreach (var (model, uText) in card.Usage)
                {
                    var provider = team.Models.FirstOrDefault(m => m.Label == model) is { } found ? (found.ProviderId.Length > 0 ? found.ProviderId : found.Provider) : "";
                    usage.Children.Add(new DockPanel { Children = { Look.Dot(Look.ProviderColour(provider)).With(d => { d.Margin = new Thickness(4, 0, 12, 0); DockPanel.SetDock(d, Dock.Left); }),
                        new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Inlines = new Avalonia.Controls.Documents.InlineCollection {
                            new Avalonia.Controls.Documents.Run(model) { FontWeight = FontWeight.Bold, FontSize = 15, Foreground = Palette.Text }, new Avalonia.Controls.Documents.Run(", " + uText) { Foreground = Palette.Muted } } } } });
                }
                details.Children.Add(usage);
            }

            panel.Children.Add(Kept("results:" + work.Id, Fold(Strings.T("Steps and results"), details)));
        }
        else
        {
            panel.Children.Add(Line(stopped && work.NextAction.Length > 0 ? work.NextAction : work.Title));
            if (card.Summary.Count > 0) panel.Children.Add(List(Strings.T("Summary"), card.Summary));
            if (!proposal)
            {
                panel.Children.Add(Look.Cargo(work.Done, work.Total));
                panel.Children.Add(Line(Strings.Format("{0} of {1} steps done", work.Done, work.Total), Palette.Muted, 14));
                if (work.Waiting.Length > 0 && !stopped) panel.Children.Add(Line(work.Waiting, Palette.Warn, 14));
            }
            foreach (var step in work.Steps) panel.Children.Add(StepRow(step, team, editable: step.Status != "done"));
            if (proposal && work.OpenDecisions.Count > 0)
                panel.Children.Add(Line(Strings.T("Answer these before you approve, so the crew knows what to do."), Palette.Muted, 14));
            if (proposal && !(work.Id.Length > 0 && Str(work.Row?["goalSplit"]?["heldMegaTaskId"]) == work.Id)) panel.Children.Add(Line(card.AutoApprove ? Strings.T("The crew approves this by itself.") : Strings.T("Press Approve and start below, or tell the lead what to change."), Palette.Muted, 14));
            if (!stopped && !proposal && card.Activity.Text.Length > 0)
                panel.Children.Add(Kept("activity:" + work.Id, open: true, fold: Fold(Strings.Format("What {0} is doing", card.Activity.Who), new SelectableTextBlock { Text = card.Activity.Text, TextWrapping = TextWrapping.Wrap, FontSize = 14, Foreground = Palette.Muted })));
            if (stopped && card.Usage.Count > 0)
            {
                var usage = new StackPanel { Spacing = 6, Margin = new Thickness(0, 4, 0, 0), Children = {
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { Look.Icon("usage", 16, Palette.Text), new TextBlock { Text = Strings.T("What this work used"), FontSize = 14, Foreground = Palette.Text } } } } };
                foreach (var (model, text) in card.Usage)
                {
                    var provider = team.Models.FirstOrDefault(m => m.Label == model) is { } found ? (found.ProviderId.Length > 0 ? found.ProviderId : found.Provider) : "";
                    usage.Children.Add(new DockPanel { Children = { Look.Dot(Look.ProviderColour(provider)).With(d => { d.Margin = new Thickness(4, 0, 12, 0); DockPanel.SetDock(d, Dock.Left); }),
                        new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Inlines = new Avalonia.Controls.Documents.InlineCollection {
                            new Avalonia.Controls.Documents.Run(model) { FontWeight = FontWeight.Bold, FontSize = 15, Foreground = Palette.Text }, new Avalonia.Controls.Documents.Run(", " + text) { Foreground = Palette.Muted } } } } });
                }
                panel.Children.Add(usage);
            }
        }
        return panel;
    }

    static string WholeWorkFallback(WorkView work)
    {
        var title = PlainLines.Flat(work.Title);
        if (title.Length > 0) return title;
        var megaGoal = PlainLines.Flat(Str(work.Row?["megaTask"]?["goal"]));
        return megaGoal.Length > 0 ? megaGoal : PlainLines.Flat(Str(work.Row?["goal"]));
    }

    Control? SplitPanel(string projectId, GoalSplitView? split)
    {
        if (split is null) return null;
        var splitPanel = new StackPanel { Spacing = 6 };
        splitPanel.Children.Add(Line(Strings.Format("Too big for one pull request: split into {0} parts", split.Parts.Count), Palette.Text, 15, FontWeight.SemiBold));
        foreach (var (part, index) in split.Parts.Select((part, index) => (part, index)))
        {
            var status = part.Status switch
            {
                "building" => Strings.T("building"), "built" => Strings.T("built"),
                "merged" => Strings.T("merged"), "dropped" => Strings.T("dropped"),
                _ => Strings.T("suggested")
            };
            splitPanel.Children.Add(Line(Strings.Format("Part {0}: {1}, {2}, branch {3}", index + 1, part.Title, status, part.Branch), Palette.Muted, 14));
        }
        if (split.CanDoWhole)
        {
            var whole = Look.Button(Strings.T("Do it all at once"), "rocket", Look.Kind.Small);
            Avalonia.Automation.AutomationProperties.SetName(whole, Strings.T("Do it all at once"));
            whole.HorizontalAlignment = HorizontalAlignment.Left;
            whole.IsEnabled = !busy;
            whole.Click += async (_, _) =>
            {
                if (busy || api is null) return;
                busy = true;
                whole.IsEnabled = false;
                actionError = null;
                Render();
                try
                {
                    if (!await EnsureOkAsync()) return;
                    var updated = await api.DoWholeGoalAsync(projectId, split.GoalId, split.TaskId);
                    if (updated?["projects"] is JsonArray) Show(updated);
                }
                catch (Exception error) { ShowActionError(projectId, error.Message); }
                finally { busy = false; threadSig = null; Render(); await RefreshAsync(readOnly: false); }
            };
            splitPanel.Children.Add(whole);
        }
        return splitPanel;
    }

    // Job 75a: the project tools that stop the work. Planwharf never runs the install command: the owner copies it,
    // installs, then presses Check again. Check again only checks; the pending Start or Approve stays the owner's.
    Control PrerequisitesCard(string projectId, PrerequisitesView tools)
    {
        var panel = new StackPanel { Spacing = 8, Children = { Look.Head("alert", Palette.Warn, Palette.WarnSoft, Strings.T(tools.Unknown ? "Project tools not confirmed" : "Project tools missing"), 17) } };
        panel.Children.Add(Line(Strings.T("Planwharf cannot start work in this project until these tools are ready:"), Palette.Text, 14));
        foreach (var problem in tools.Problems)
        {
            var item = new StackPanel { Spacing = 4 };
            item.Children.Add(Line("\u2022 " + problem.Text, Palette.Text, 14));
            if (problem.InstallCommand.Length > 0)
            {
                item.Children.Add(Line(Strings.T("Install command for this system:"), Palette.Muted, 13));
                var command = new SelectableTextBlock { Text = problem.InstallCommand, FontFamily = new FontFamily("monospace"), FontSize = 13,
                    Foreground = Palette.Text, TextWrapping = TextWrapping.Wrap };
                var copy = Look.Button(Strings.T("Copy"), "copy", Look.Kind.Small);
                Avalonia.Automation.AutomationProperties.SetName(copy, Strings.T("Copy") + " " + problem.InstallCommand);
                copy.Tag = problem.InstallCommand;
                copy.Click += async (_, _) =>
                {
                    if (Clipboard == null) return;
                    await Clipboard.SetTextAsync(problem.InstallCommand);
                    copy.Content = Look.Label(Strings.T("Copied"), "check", 14, 5);
                    copy.Foreground = Palette.Accent;
                };
                item.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { command, copy } });
            }
            if (problem.DownloadUrl.Length > 0)
                item.Children.Add(Line(Strings.Format("Download: {0}", problem.DownloadUrl), Palette.Muted, 13));
            panel.Children.Add(item);
        }
        foreach (var issue in tools.Issues) panel.Children.Add(Line("\u2022 " + issue, Palette.Text, 14));
        panel.Children.Add(Line(Strings.T("Install them yourself, then press Check again. Planwharf never runs an install command."), Palette.Muted, 13));
        var again = Look.Button(Strings.T("Check again"), "refresh", Look.Kind.Small);
        Avalonia.Automation.AutomationProperties.SetName(again, Strings.T("Check again"));
        again.HorizontalAlignment = HorizontalAlignment.Left;
        again.IsEnabled = !busy;
        again.Click += async (_, _) =>
        {
            if (busy || api is null) return;
            busy = true;
            again.IsEnabled = false;
            actionError = null;
            try
            {
                var checkedNow = await api.CheckPrerequisitesAsync(projectId);
                if (checkedNow?["snapshot"] is JsonObject { } fresh && fresh["projects"] is JsonArray) Show(fresh);
            }
            catch (Exception error) { ShowActionError(projectId, error.Message); }
            finally { busy = false; threadSig = null; Render(); await RefreshAsync(readOnly: false); }
        };
        panel.Children.Add(again);
        return Look.Card(panel, Palette.Warn);
    }

    Control CheckingCard(string projectId, WorkView work, TeamView team)
    {
        var panel = Look.Section("lead", Palette.Lead, Palette.LeadSoft, Strings.T("Planwharf is checking the result"));
        panel.Margin = new Thickness(0, 0, 0, (panel.IsCard ? Look.SectionGap : Look.PlainSectionGap) - thread.Spacing);
        if (SplitPanel(projectId, work.GoalSplit) is { } splitPanel) panel.Children.Add(splitPanel);
        var said = work.PlainSummary.Length > 0 ? work.PlainSummary : WholeWorkFallback(work);
        if (said.Length > 0) panel.Children.Add(Line(said, Palette.Text, 15));
        panel.Children.Add(Line(Strings.T("The crew finished its steps. The lead is checking whether the goal is reached; the work is finished only when it says so. Nothing to do for now."), Palette.Muted, 14));
        var details = new StackPanel { Spacing = 8 };
        foreach (var step in work.Steps) details.Children.Add(StepRow(step, team, editable: false));
        if (work.Results.Count > 0) details.Children.Add(List(Strings.T("What each worker reported"), work.Results));
        panel.Children.Add(Kept("results:" + work.Id, Fold(Strings.T("Steps and results"), details)));
        return panel;
    }

    Control StepRow(WorkStep step, TeamView team, bool editable)
    {
        var stepModel = team.Models.FirstOrDefault(m => m.Id == step.ModelId);
        Control model = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = {
            Look.Dot(Look.ProviderColour(stepModel is { } sm ? (sm.ProviderId.Length > 0 ? sm.ProviderId : sm.Provider) : "")).With(d => d.Margin = new Thickness(0, 0, 5, 0)),
            new TextBlock { Text = step.Model.Length > 0 ? step.Model : Strings.T("not assigned"), Foreground = Palette.Text, FontSize = 15, VerticalAlignment = VerticalAlignment.Center } } };
        // Open work: the model of a step that is not done can be changed, among the team models with that role.
        if (editable)
        {
            var choices = TeamViews.ModelsFor(team, step.Role).ToList();
            if (choices.All(m => m.Id != step.ModelId)) choices.Insert(0, new TeamModel(step.ModelId, step.Model.Length > 0 ? step.Model : Strings.T("not assigned"), "", null, true, null, false, false, false, false, false));
            var menu = new ComboBox { ItemsSource = choices.Select(m => m.Label + (m.QuotaLeft is { } left ? Strings.Format(", {0}% left", left) : "")).ToList(), SelectedIndex = choices.FindIndex(m => m.Id == step.ModelId), MinWidth = 140 };
            // While the menu is open the chat is not redrawn, or the menu and the choice would vanish under the pointer.
            menu.DropDownOpened += (_, _) => menuOpen = true;
            menu.DropDownClosed += (_, _) => { menuOpen = false; threadSig = null; };
            menu.SelectionChanged += async (_, _) => { if (menu.SelectedIndex >= 0 && choices[menu.SelectedIndex].Id != step.ModelId) await ChangeStepAsync(step, choices[menu.SelectedIndex]); };
            model = menu;
        }
        var (roleColor, _, roleIcon) = Palette.Role(step.Role);
        var main = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = {
            // Beside the goal sidebar a narrow window leaves little room: the model moves to its own line
            // instead of running over the status badge and out of the card.
            new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, Children = { new TextBlock { Text = Strings.T(step.Role), Foreground = roleColor, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center },
                model } } } };
        var lineText = step.PlainLine.Length > 0 ? step.PlainLine : step.Title;
        if (lineText.Length > 0) main.Children.Add(Line(lineText, Palette.Text, 14));
        if (step.Instruction.Length > 0 && step.Instruction != lineText)
        {
            main.Children.Add(Kept("instructions:" + step.Id, Fold(Strings.T("Instructions"), new SelectableTextBlock { Text = step.Instruction, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Consolas, Menlo, monospace"), FontSize = 14, Foreground = Palette.Muted })));
        }
        var good = step.Status == "done"; var bad = step.Status is "blocked" or "failed";
        var status = new TextBlock { Text = (good ? "✓ " : "") + Strings.T(step.Status), FontSize = 14, Foreground = good ? Palette.Good : bad ? Palette.Danger : Palette.Warn };
        status.VerticalAlignment = VerticalAlignment.Top; status.Margin = new Thickness(8, 2, 0, 0);
        var tile = Look.Icon(roleIcon, 18, roleColor);
        tile.VerticalAlignment = VerticalAlignment.Top; tile.Margin = new Thickness(0, 2, 12, 0);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto"),
            Children = { tile, main, status } };
        Grid.SetColumn(main, 1);
        Grid.SetColumn(status, 2);
        if (model is ComboBox selector)
        {
            row.SizeChanged += (_, e) =>
            {
                var narrow = e.NewSize.Width < 250;
                Grid.SetRow(main, narrow ? 1 : 0);
                Grid.SetColumn(main, narrow ? 0 : 1);
                Grid.SetColumnSpan(main, narrow ? 3 : 1);
                main.Margin = narrow ? new Thickness(0, 4, 0, 0) : default;
                selector.MinWidth = narrow ? 0 : 140;
                tile.IsVisible = e.NewSize.Width >= 130;
            };
        }
        // A line between the steps, not a box inside the card.
        return new Border { BorderBrush = Palette.Line, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 10, 0, 4), Child = row, Classes = { "step" } };
    }

    // Commit and push the finished work, or push commits already made. What git said stays in view.
    // Every run of a check that did not pass, and the last lines that the last one printed.
    static Control? UnmetRuns(UnmetCheck check, IReadOnlyList<JsonObject> results)
    {
        if (check.Runs.Count == 0) return null;
        var box = new StackPanel { Spacing = 4 };
        for (var at = 0; at < check.Runs.Count; at++)
        {
            var run = check.Runs[at];
            var result = run.Outcome switch
            {
                CheckOutcomes.Passed => Strings.T("passed"), CheckOutcomes.DidNotRun => Strings.T("did not run"), CheckOutcomes.TimedOut => Strings.T("took too long"), _ => Strings.T("failed")
            };
            // A log without times still says when its step ended.
            var ended = results.LastOrDefault(row => run.Attempt.Length > 0 && Str(row["attemptId"]) == run.Attempt);
            string? Clock(string? at) => DateTimeOffset.TryParse(at, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var when)
                ? when.ToLocalTime().ToString("d MMM HH:mm", Strings.Culture) : null;
            var parts = new[]
            {
                Strings.Format("Run {0} of {1}", at + 1, check.Runs.Count),
                System.Text.RegularExpressions.Regex.Match(run.Attempt, @"^attempt-(\d+)$") is { Success: true } number ? Strings.Format("attempt {0}", number.Groups[1].Value) : "",
                Clock(run.At) ?? ((Clock(Str(ended?["processEndedAt"])) ?? Clock(Str(ended?["createdAt"]))) is { } end ? Strings.Format("step ended {0}", end) : Strings.T("time not recorded")),
                run.Exit is { } exit ? Strings.Format("exit code {0}", exit) : "", result
            };
            box.Children.Add(Line(string.Join(", ", parts.Where(part => part.Length > 0)), run.Outcome == CheckOutcomes.Passed ? Palette.Muted : Palette.Text, 14));
        }
        var said = string.Join("\n", check.Runs[^1].Output.Split('\n').Select(line => line.TrimEnd()).Where(line => line.Length > 0).TakeLast(8));
        if (said.Length > 0)
            box.Children.Add(new Border { Background = Palette.Surface2, CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8),
                Child = new SelectableTextBlock { Text = said, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Consolas, Menlo, monospace"), FontSize = 13, Foreground = Palette.Text } });
        return box;
    }

    Control? GitBox(string projectId, WorkView? work, RepoView? repo, bool unmet = false)
    {
        var busy = gitBusy.GetValueOrDefault(projectId);
        var said = gitSaid.GetValueOrDefault(projectId);
        var changed = repo is { Git: true } ? repo.Uncommitted ?? 0 : 0;
        var ahead = repo?.Ahead ?? 0;
        if (repo is not { Git: true } || (changed == 0 && ahead == 0 && busy == null && said == default)) return null;
        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
        // A short first line, then the goal and who did what: the user can change all of it.
        var message = Look.Field(new TextBox { MaxLength = 2000, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 64,
            Text = commitMessages.TryGetValue(projectId, out var kept) ? kept : work != null ? CommitMessages.Default(work) : Strings.T("Work by the crew") });
        message.TextChanged += (_, _) => commitMessages[projectId] = message.Text ?? "";
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        Button Git(string label, bool push, bool primary)
        {
            var button = Small(label, primary);
            button.Content = Look.Label(label, push ? "rocket" : "check", 14, 5);
            button.IsEnabled = busy == null;
            button.Click += async (_, _) => await CommitAsync(projectId, work?.Id ?? "", changed > 0, ahead, changed > 0 ? message.Text?.Trim() ?? "" : "push", push);
            return button;
        }
        if (changed > 0)
        {
            panel.Children.Add(Line(Strings.T("Save it in git when you are happy with it"), Palette.Text, 14));
            panel.Children.Add(message);
            buttons.Children.Add(Git(Strings.T("Commit"), false, false)); buttons.Children.Add(Git(Strings.T("Commit and push"), true, !unmet));
        }
        else if (ahead > 0)
        {
            panel.Children.Add(Line(Strings.Format(ahead == 1 ? "{0} commit is not on GitHub yet." : "{0} commits are not on GitHub yet.", ahead), Palette.Text, 14));
            buttons.Children.Add(Git(Strings.Format(ahead == 1 ? "Push {0} commit to GitHub" : "Push {0} commits to GitHub", ahead), true, !unmet));
        }
        panel.Children.Add(buttons);
        if (busy != null) panel.Children.Add(Line(busy, Palette.Muted, 14));
        else if (said != default) panel.Children.Add(Line(said.Text, said.Ok ? Palette.Good : Palette.Danger, 14));
        return panel;
    }


    // Job 80b: open decisions render as orange inline boxes in the thread (see MainWindow.Chat.cs DecisionThreadCard).
    // The side-panel Decisions inbox still uses OpenDecisionCard/AnsweredDecisionCard below.

    void UpdateDecisionsTab(int openCount)
    {
        if (!sideButtons.TryGetValue("decisions", out var btn)) return;
        var text = openCount > 0 ? Strings.Format("{0} ({1})", Strings.T("Decisions"), openCount) : Strings.T("Decisions");
        if (btn.Content is StackPanel sp && sp.Children.OfType<TextBlock>().FirstOrDefault() is { } tb)
        {
            tb.Text = text;
        }
        else
        {
            btn.Content = Look.Label(text, null);
        }
    }

    // For the window tests: the decisions inbox as the server would report it.
    public void ShowDecisions(JsonNode payload)
    {
        decisionsPayload = payload;
        sideSig = null;
        var openCount = (payload?["openCount"] is JsonValue v && v.TryGetValue<int>(out var c) ? c : (payload?["open"] as JsonArray)?.Count) ?? 0;
        UpdateDecisionsTab(openCount);
        if (sideMode == "decisions") Render();
    }

    // Shown: this reply is the latest and is on screen. Superseded: a newer read won.
    // Failed: this read is still the latest and the list did not change.
    enum DecisionLoad { Shown, Superseded, Failed }

    async Task<DecisionLoad> LoadDecisionsAsync(bool force)
    {
        if (api == null) return DecisionLoad.Failed;
        var generation = ++decisionsGeneration;
        try
        {
            var res = await api.DecisionsAsync();
            // A slower read must not put back a decision a later read already moved.
            if (closed || generation != decisionsGeneration) return DecisionLoad.Superseded;
            ShowDecisions(res);
            return DecisionLoad.Shown;
        }
        catch
        {
            return !closed && generation == decisionsGeneration ? DecisionLoad.Failed : DecisionLoad.Superseded;
        }
    }


    async Task LoadProviderStatusAsync()
    {
        if (api == null) return;
        try
        {
            var listed = await api.GetAsync("/api/provider-status");
            providerStatus = listed["status"] as JsonArray ?? new JsonArray();
            sideSig = null;
            Render();
        }
        catch { /* the section stays on the last reading */ }
    }

    // For the window tests: the pull requests as the server would report them.
    public void ShowPullRequests(JsonNode payload)
    {
        pullPayload = payload; pullOffset = 0; sideSig = null;
        if (sideMode == "pulls") Render();
    }

    static bool PageFailed(JsonNode listed) => listed["ok"] is JsonValue ok && ok.TryGetValue<bool>(out var fine) && !fine;

    static string PageReason(JsonNode listed) =>
        listed["reason"] is JsonValue why && why.TryGetValue<string>(out var text) && text.Length > 0 ? text : Strings.T("Could not read pull requests.");

    async Task LoadPullsAsync(bool more)
    {
        if (api == null || projectId == null) return;
        // A filter clicked while a read is in flight replaces that read. The late answer is ignored.
        var token = ++pullGeneration;
        var offset = more ? pullOffset : 0;
        var state = pullState;
        var author = pullAuthor;
        try
        {
            var listed = await api.GetAsync("/api/prs?projectId=" + Uri.EscapeDataString(projectId) + "&state=" + Uri.EscapeDataString(state) + "&author=" + Uri.EscapeDataString(author) + "&offset=" + offset);
            if (token != pullGeneration || closed) return;
            // A failed or unreadable next page keeps the rows already on screen.
            if (more && pullPayload?["items"] is JsonArray && (PageFailed(listed) || listed["items"] is not JsonArray))
                pullNotice = PageFailed(listed) ? PageReason(listed) : Strings.T("Could not read pull requests.");
            else
            {
                pullNotice = null;
                var freshCount = listed["items"] is JsonArray fresh ? fresh.Count : 0;
                if (more && pullPayload?["items"] is JsonArray previous && listed["items"] is JsonArray page)
                {
                    foreach (var item in page.ToArray()) previous.Add(item?.DeepClone());
                    listed["items"] = previous;
                }
                pullPayload = listed;
                pullOffset = offset + freshCount;
            }
        }
        catch (Exception error)
        {
            if (token != pullGeneration || closed) return;
            // The next page failed. The rows already on screen stay.
            if (more && pullPayload?["items"] is JsonArray) pullNotice = error.Message;
            else
            {
                pullNotice = null;
                pullPayload = new JsonObject { ["ok"] = false, ["reason"] = error.Message, ["state"] = state, ["author"] = author };
            }
        }
        finally { if (token == pullGeneration && !closed) { sideSig = null; Render(); } }
    }

    void SetPullFilter(string? state, string? author)
    {
        if (state != null) pullState = state;
        if (author != null) pullAuthor = author;
        pullOffset = 0; sideSig = null;
        if (api != null) _ = LoadPullsAsync(false);
        else Render();
    }

    async Task StopFixAsync(int number)
    {
        if (api == null || projectId == null) return;
        var project = projectId;
        if (!await Confirm(Strings.Format("Stop the fix of #{0}? The model stops and nothing is pushed.", number), Strings.T("Stop the fix"))) return;
        try
        {
            await api.PostAsync("/api/prs/fix/stop", new { projectId = project, number });
            Tell(project, Strings.Format("Stopping the fix of #{0}.", number), Palette.Warn);
            await LoadPullsAsync(false);
        }
        catch (Exception error) { Tell(project, error.Message, Palette.Danger); }
    }

    async Task FixPullAsync(int number)
    {
        if (api == null || projectId == null) return;
        var project = projectId;
        try
        {
            await api.PostAsync("/api/prs/fix", new { projectId = project, number });
            Tell(project, Strings.T("Fixing in the background. You can keep working."), Palette.Accent);
            await LoadPullsAsync(false);
        }
        catch (Exception error) { Tell(project, error.Message, Palette.Danger); }
    }

    void PullsSide(PullRequestPanel panel)
    {
        var summary = Look.Section("git", Palette.Build, Palette.BuildSoft, Strings.T("Last 30 days"));
        summary.Children.Add(Line(Strings.Format("{0}: {1}", Strings.T("Merged"), panel.Summary.Merged), Palette.Text, 14));
        summary.Children.Add(Line(Strings.T("Median time to merge") + ": " + panel.Summary.Median, Palette.Text, 14));
        summary.Children.Add(Line(Strings.Format("{0}: {1}", Strings.T("Needed a fix"), panel.Summary.NeededFix), Palette.Text, 14));
        summary.Children.Add(Explain(panel.Summary.FailedChecks.Count == 0 ? Strings.T("No check failed often in the last 30 days.") : Strings.T("Checks that failed most: ") + string.Join(", ", panel.Summary.FailedChecks.Select(item => Strings.Format("{0} ({1})", item.Name, item.Count)))));
        side.Children.Add(summary);
        var filters = new WrapPanel();
        foreach (var (value, label) in new[] { ("open", Strings.T("Open")), ("merged", Strings.T("Merged")), ("closed", Strings.T("Closed")) })
        {
            var chip = Look.Chip(label, null, Palette.Accent, Palette.AccentSoft, pullState == value);
            var picked = value; chip.Click += (_, _) => SetPullFilter(picked, null);
            filters.Children.Add(chip);
        }
        foreach (var (value, label) in new[] { ("all", Strings.T("All")), ("planwharf", Strings.T("Opened by Planwharf")), ("others", Strings.T("Opened by others")) })
        {
            var chip = Look.Chip(label, null, Palette.Accent, Palette.AccentSoft, pullAuthor == value);
            var picked = value; chip.Click += (_, _) => SetPullFilter(null, picked);
            filters.Children.Add(chip);
        }
        side.Children.Add(filters);
        if (panel.Message != null) side.Children.Add(Line(panel.Message, panel.Missing ? Palette.Muted : Palette.Danger, 14));
        var shown = PanelViews.Matching(panel.Items, pullState, pullAuthor);
        if (panel.Message == null && shown.Count == 0) side.Children.Add(Explain(pullState == "merged" ? Strings.T("No merged pull requests.") : pullState == "closed" ? Strings.T("No closed pull requests.") : Strings.T("No open pull requests.")));
        foreach (var pr in shown) side.Children.Add(PullCard(pr));
        if (!string.IsNullOrEmpty(pullNotice)) side.Children.Add(Line(pullNotice, Palette.Danger, 14));
        if (panel.More)
        {
            var more = Look.Button(Strings.T("Show more"), null, Look.Kind.Small);
            more.HorizontalAlignment = HorizontalAlignment.Left;
            more.Click += async (_, _) => await LoadPullsAsync(true);
            side.Children.Add(more);
        }
        var again = Look.Button(Strings.T("Check again"), "refresh", Look.Kind.Small);
        again.HorizontalAlignment = HorizontalAlignment.Left;
        again.Click += async (_, _) => { pullPayload = null; await LoadPullsAsync(false); };
        side.Children.Add(again);
    }

    Control PullCard(PullRequestRow pr)
    {
        var card = new StackPanel { Spacing = 4 };
        card.Children.Add(Line("#" + pr.Number + " " + pr.Title, Palette.Text, 14, FontWeight.SemiBold));
        var when = pr.State == "merged" ? Strings.Format("Merged {0}", pr.When) : pr.State == "closed" ? Strings.Format("Closed {0}", pr.When) : Strings.Format("Updated {0}", pr.When);
        card.Children.Add(Explain(pr.Branch + ", " + Strings.Format("Opened {0}", pr.Opened) + ", " + when + (pr.Duration.Length > 0 ? ", " + pr.Duration : "")));
        if (pr.Checks.Count > 0)
        {
            var checks = new WrapPanel();
            foreach (var check in pr.Checks)
            {
                // Not run: GitHub cancelled it (no free machine), it is not a fault in the code.
                var word = check.State == "green" ? Strings.T("Green") : check.State == "red" ? Strings.T("Red") : check.State == "cancelled" ? Strings.T("Not run") : Strings.T("Running");
                var color = check.State == "green" ? Palette.Good : check.State == "red" ? Palette.Danger : Palette.Warn;
                checks.Children.Add(Look.Badge(check.Name + ", " + word, color, check.State == "red" ? Palette.DangerSoft : check.State == "green" ? Palette.GoodSoft : Palette.WarnSoft).With(b => b.Margin = new Thickness(0, 0, 4, 4)));
            }
            card.Children.Add(checks);
        }
        if (pr.Conflicts) card.Children.Add(Line(Strings.T("Conflicts"), Palette.Danger, 14));
        if (pr.FixStatus == "running")
        {
            // While the fix runs, the card says who works on it, for how long, at which stage and what it did last.
            var live = pr.Progress;
            // A turning icon says the fix is running, here in the panel; the chat stays on the project's work.
            var turning = Look.Icon("refresh", 16, Palette.Accent);
            turning.RenderTransform = new RotateTransform(0); turning.RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);
            turning.VerticalAlignment = VerticalAlignment.Center; turning.Margin = new Thickness(0, 0, 6, 0);
            _ = new Avalonia.Animation.Animation { Duration = TimeSpan.FromSeconds(1.2), IterationCount = Avalonia.Animation.IterationCount.Infinite, Children = {
                new Avalonia.Animation.KeyFrame { Cue = new Avalonia.Animation.Cue(0), Setters = { new Avalonia.Styling.Setter(RotateTransform.AngleProperty, 0d) } },
                new Avalonia.Animation.KeyFrame { Cue = new Avalonia.Animation.Cue(1), Setters = { new Avalonia.Styling.Setter(RotateTransform.AngleProperty, 360d) } } } }.RunAsync(turning);
            card.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { turning,
                Line(Strings.T("Fixing in the background") + (live is { Model.Length: > 0 } ? ", " + live.Model : "") + (live is { Elapsed.Length: > 0 } ? ", " + live.Elapsed : ""), Palette.Accent, 14, FontWeight.SemiBold) } });
            if (live is { Stage.Length: > 0 }) card.Children.Add(Line(Strings.T(live.Stage), Palette.Text, 13));
            if (live is { Activity.Length: > 0 }) card.Children.Add(Explain(Strings.T("Now: ") + live.Activity));
            else if (pr.FixText.Length > 0) card.Children.Add(Explain(pr.FixText));
        }
        else if (pr.FixStatus is "published" or "fixed") card.Children.Add(Line(Strings.T("Planwharf published a fix to the pull request branch.") + (pr.FixText.Length > 0 ? " " + pr.FixText : ""), Palette.Accent, 14));
        else if (pr.FixStatus == "no-change") card.Children.Add(Line(Strings.T("No code changes were needed.") + (pr.FixText.Length > 0 ? " " + pr.FixText : ""), Palette.Muted, 14));
        else if (pr.FixStatus == "stopped") card.Children.Add(Line(Strings.T("The fix was stopped.") + (pr.FixText.Length > 0 ? " " + pr.FixText : ""), Palette.Warn, 14));
        else if (pr.FixStatus == "push-refused") card.Children.Add(Line(Strings.T("GitHub refused the fix push; the local work is saved.") + (pr.FixText.Length > 0 ? " " + pr.FixText : ""), Palette.Danger, 14));
        else if (pr.FixStatus == "failed") card.Children.Add(Line(pr.FixText.Length > 0 ? pr.FixText : Strings.T("The fix failed."), Palette.Danger, 14));
        if (pr.Work != null)
        {
            card.Children.Add(Line(Strings.T("The work behind this pull request"), Palette.Text, 14, FontWeight.SemiBold));
            if (pr.Work.Goal.Length > 0) card.Children.Add(Explain(pr.Work.Goal));
            var time = string.Join(" – ", new[] { pr.Work.Started, pr.Work.Finished }.Where(part => part.Length > 0));
            card.Children.Add(Explain((time.Length > 0 ? time + ", " : "") + (pr.Work.Lead.Length > 0 ? Strings.T("Lead") + ": " + pr.Work.Lead : "")));
            foreach (var step in pr.Work.Steps) card.Children.Add(Explain(step.Title + (step.Model.Length > 0 ? ", " + step.Model : "")));
        }
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (pr.Url.Length > 0)
        {
            var open = Look.Button(Strings.T("Open on GitHub"), null, Look.Kind.Small);
            open.Click += (_, _) => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = pr.Url, UseShellExecute = true }); } catch { /* the link stays */ } };
            row.Children.Add(open);
        }
        if (pr.CanFix)
        {
            var fix = Look.Button(Strings.T("Fix in the background"), null, Look.Kind.Small);
            var number = pr.Number; fix.Click += async (_, _) => await FixPullAsync(number);
            row.Children.Add(fix);
        }
        if (pr.FixStatus == "running")
        {
            // The owner can stop a fix that takes too long: the model is ended and nothing is pushed.
            var stop = Look.Button(Strings.T("Stop the fix"), null, Look.Kind.Small);
            var number = pr.Number; stop.Click += async (_, _) => await StopFixAsync(number);
            row.Children.Add(stop);
        }
        card.Children.Add(row);
        return new Border { Background = Palette.Card, BorderBrush = Palette.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(10), Child = card };
    }

    async Task CommitAsync(string projectId, string workId, bool changes, int ahead, string message, bool push)
    {
        if (api == null) return;
        if (changes && message.Length == 0) { hint.Text = Strings.T("Write a commit message."); hint.Foreground = Palette.Warn; return; }
        // The user's own action: say exactly what will happen before doing it. Never a force push.
        var what = changes ? Strings.Format("Commit all changes in the project folder{0}, with the message \u0022{1}\u0022?", (push ? Strings.T(" and push them to GitHub") : ""), message) : Strings.Format(ahead == 1 ? "Push {0} commit to GitHub?" : "Push {0} commits to GitHub?", ahead);
        if (!await new ConfirmDialog(what, push ? Strings.T("Push") : Strings.T("Commit")).ShowDialog<bool>(this)) return;
        gitBusy[projectId] = push ? (changes ? Strings.T("Committing, then pushing to GitHub. If GitHub asks you to sign in, a window opens.") : Strings.T("Pushing to GitHub. If GitHub asks you to sign in, a window opens.")) : Strings.T("Committing\u2026");
        gitSaid.Remove(projectId); threadSig = sideSig = null; Render();
        (bool, string) said;
        try
        {
            var result = await api.CommitAsync(projectId, message, push);
            string Get(string key) => result?[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";
            var pushed = result?["pushed"]?.GetValue<bool>() == true;
            var text = pushed ? Strings.Format("{0} to {1} on GitHub.", (Get("commit").Length > 0 ? Strings.Format("Committed {0} and pushed", Get("commit")) : Strings.T("Pushed")), Get("branch")) : Strings.Format("Committed {0} on {1}. Not pushed yet.", Get("commit"), Get("branch"));
            if (pushed && Get("prUrl").Length > 0) text += " " + Get("prUrl");
            if (Get("note").Length > 0) text = Get("note") + "\n" + text;
            said = (true, text);
        }
        catch (Exception error) { said = (false, error.Message); }
        gitBusy.Remove(projectId); gitSaid[projectId] = said; commitMessages.Remove(projectId);
        Tell(projectId, said.Item2, said.Item1 ? Palette.Accent : Palette.Danger);
        await LoadRepoAsync(projectId, workId, true);
    }

    async Task LoadRepoAsync(string projectId, string workId, bool refresh)
    {
        var key = projectId + "|" + workId;
        if (api == null || !repoLoading.Add(key)) return;
        try { var json = await api.RepositoryAsync(projectId, refresh); repos[key] = WorkDetails.Repo(json); repoRaw[projectId] = (json, null); }
        catch (Exception error) { repos[key] = new RepoView(false, null, 0, error.Message); repoRaw[projectId] = (null, error.Message); }
        finally { repoLoading.Remove(key); threadSig = sideSig = null; Render(); }
    }

    string CurrentWorkId() => snapshot == null ? "" : ProjectViews.Project(snapshot, projectId)?.Work?.Id ?? "";

    // Team and Settings, on the right.
    void RenderSide(ProjectView? view)
    {
        if (sideMode == null || snapshot == null) return;
        var team = TeamViews.Team(snapshot);
        var row = (snapshot["projects"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(item => item["id"]?.GetValue<string>() == projectId);
        var folder = row?["folder"]?.GetValue<string>() ?? "";
        var sig = sideMode + projectId + TeamRead + (view?.SavingMode ?? "") + folder + projectsRoot + (sideMode == "settings" ? SettingsSignature() : "") + team.LeadId + string.Join(",", team.Models.Select(m => m.Id + m.Build + m.Verify + m.Review + m.QuotaLeft + m.Available + m.Bench + m.Enabled + m.UnavailableReason)) + string.Join(",", team.Providers);
        if (sideMode == "team") sig += localOn + " " + localConnecting + snapshot["projectToolSettings"]?[projectId ?? ""]?.ToJsonString();
        var progress = sideMode == "progress" && projectId != null ? PanelViews.Progress(snapshot, projectId, view?.Status ?? "") : null;
        var usage = sideMode == "usage" ? PanelViews.Usage(snapshot) : null;
        var raw = projectId != null && repoRaw.TryGetValue(projectId, out var found) ? found : (null, null);
        var repo = WorkDetails.Repo(raw.Json);
        var files = sideMode == "files" ? PanelViews.Files(raw.Json, folder, raw.Error) : null;
        var pulls = sideMode == "pulls" ? PanelViews.PullRequests(pullPayload) : null;
        sig += progress is { } p ? p.Status + p.Next + p.TimeLeft + string.Join(",", p.Steps) + string.Join(",", p.Recent) : "";
        sig += usage is { } u ? string.Join(",", u.Plans.Select(plan => plan.Label + plan.Note + string.Join("", plan.Windows))) + string.Join(",", u.Lead) + string.Join(",", u.Crew) + string.Join(",", u.Outcomes) : "";
        sig += files is { } f ? f.Message + f.Branch + f.CheckedAt + f.Total + string.Join(",", f.Files) : "";
        if (sideMode == "files") sig += gitBusy.GetValueOrDefault(projectId ?? "") + gitSaid.GetValueOrDefault(projectId ?? "").ToString() + repo.Ahead + repo.Uncommitted + (view?.Work?.Id ?? "");
        sig += pulls is { } pr ? pullNotice + pullState + pullAuthor + pr.Message + pr.More + pr.Summary.Merged + pr.Summary.Median + pr.Summary.NeededFix + string.Join(",", pr.Summary.FailedChecks.Select(item => item.Name + item.Count)) + string.Join(",", pr.Items.Select(item => item.Number + item.State + item.FixStatus + item.FixText + item.CanFix + item.Conflicts + string.Join("/", item.Checks.Select(check => check.Name + check.State)))) : "";
        sig += sideMode == "decisions" ? (decisionsPayload?.ToJsonString() ?? snapshot?["decisionsInbox"]?.ToJsonString() ?? "") : "";
        if (sideMode == "logs") sig += LogsSignature();
        if (sig == sideSig) return;
        sideSig = sig;
        side.Children.Clear();
        switch (sideMode)
        {
            case "team" when !TeamRead: side.Children.Add(Explain(Strings.T("Reading this project\u0027s team\u2026"))); break;
            case "team": TeamPanel(team, view?.Name ?? "", view?.SavingMode ?? SavingModes.Normal); break;
            case "progress" when progress != null: ProgressSide(progress); break;
            case "usage" when usage != null: UsageSide(usage); break;
            case "files" when files != null: FilesSide(files, folder, view?.Work, repo); break;
            case "pulls" when pulls != null: PullsSide(pulls); break;
            case "decisions": DecisionsSide(); break;
            case "logs": LogsSide(); break;
            default: SettingsPanel(folder, view?.Name ?? ""); break;
        }
        foreach (var section in Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(side).OfType<SectionCard>())
            section.InPanel(first: section.Parent is Panel { Children: [var top, ..] } && top == section);
    }

    void DecisionsSide()
    {
        var inbox = DecisionsInboxView.FromJson(decisionsPayload ?? snapshot?["decisionsInbox"]);

        side.Children.Add(Explain(Strings.T("Every open decision of every project and pipeline job in one place.")));

        var isAuto = false;
        if (projectId != null && snapshot?["autoDecide"]?[projectId] is JsonValue val && val.TryGetValue<bool>(out var autoVal))
        {
            isAuto = autoVal;
        }
        else if (snapshot?["defaultAutoDecide"] is JsonValue defVal && defVal.TryGetValue<bool>(out var defAuto))
        {
            isAuto = defAuto;
        }

        var autoToggle = new ToggleSwitch
        {
            OnContent = Strings.T("Let the lead decide new decisions"),
            OffContent = Strings.T("Let the lead decide new decisions"),
            IsChecked = isAuto
        };
        autoToggle.IsCheckedChanged += async (_, _) =>
        {
            if (api == null || projectId == null) return;
            decisionAutoGeneration++;
            // One save at a time. A flip during that save is sent when it finishes, so the last choice wins.
            if (decisionAutoSending) return;
            decisionAutoSending = true;
            var project = projectId;
            try
            {
                while (!closed)
                {
                    var captured = decisionAutoGeneration;
                    var wanted = autoToggle.IsChecked == true;
                    try
                    {
                        await api.SetDecisionAutoAsync(project, wanted);
                        await RefreshAsync(readOnly: true);
                    }
                    catch (Exception ex)
                    {
                        if (captured != decisionAutoGeneration) continue;
                        Tell(project, ex.Message, Palette.Danger);
                        break;
                    }
                    if (captured == decisionAutoGeneration) break;
                }
            }
            finally { decisionAutoSending = false; }
        };
        side.Children.Add(new StackPanel
        {
            Spacing = 4,
            Children =
            {
                autoToggle,
                Explain(Strings.T("When on, the lead decides each new decision itself so work continues."))
            }
        });

        // The open group is one section card. Each decision stays its own card inside it.
        var open = Look.Section("check", Palette.Warn, Palette.WarnSoft, Strings.Format("{0} ({1})", Strings.T("Open"), inbox.OpenCount));
        if (inbox.Open.Count == 0)
            open.Children.Add(Line(Strings.T("No decisions waiting"), Palette.Muted, 14));
        else
            foreach (var dec in inbox.Open) open.Children.Add(OpenDecisionCard(dec));
        side.Children.Add(open);

        if (inbox.Answered.Count > 0)
        {
            // The answered group is the same kind of card. The list stays open, as the old fold did
            // when the panel was drawn. Each answered decision stays its own card inside the group.
            var answered = Look.Section("check", Palette.Muted, Palette.Surface2, Strings.Format("{0} ({1})", Strings.T("Answered decisions"), inbox.Answered.Count));
            foreach (var dec in inbox.Answered) answered.Children.Add(AnsweredDecisionCard(dec));
            side.Children.Add(answered);
        }
    }

    Control OpenDecisionCard(DecisionItem dec)
    {
        var panel = new StackPanel { Spacing = 6 };

        var projectWork = $"{dec.ProjectName}, {dec.WorkTitle}";
        panel.Children.Add(Line(projectWork, Palette.Muted, 13, FontWeight.SemiBold));

        panel.Children.Add(Line(dec.Text, Palette.Text, 15, FontWeight.SemiBold));

        if (dec.Breaks)
        {
            var breakBadge = new Border
            {
                Background = Palette.DangerSoft,
                BorderBrush = Palette.Danger,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 4),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children =
                    {
                        Look.Icon("alert", 14, Palette.Danger),
                        Line(Strings.T("Could break something"), Palette.Danger, 13, FontWeight.Bold)
                    }
                }
            };
            panel.Children.Add(breakBadge);
        }

        if (!string.IsNullOrWhiteSpace(dec.Suggestion))
        {
            panel.Children.Add(Line(Strings.Format("Suggestion: {0}", dec.Suggestion), Palette.Muted, 14));
        }

        var yes = Small(Strings.T("Yes"), true);
        var no = Small(Strings.T("No"), false);
        var letLead = Look.Button(Strings.T("Let the lead decide"), "bot", Look.Kind.Small);
        var customBox = AnswerBox(Strings.T("Or write your answer"));
        var sendBtn = Small(Strings.T("Send"), false);

        void EnableAnswer() => yes.IsEnabled = no.IsEnabled = letLead.IsEnabled = sendBtn.IsEnabled = true;

        async Task Answer(string val)
        {
            // A second press while this one is in flight is ignored. The buttons are already off.
            if (api == null || !yes.IsEnabled) return;
            yes.IsEnabled = no.IsEnabled = letLead.IsEnabled = sendBtn.IsEnabled = false;
            try
            {
                await api.AnswerDecisionAsync(dec.ProjectId, dec.Id, val);
                await RefreshAsync(readOnly: true);
                if (sideMode == "decisions" && await LoadDecisionsAsync(false) == DecisionLoad.Failed && yes.GetVisualRoot() != null)
                    EnableAnswer();
            }
            catch (Exception ex)
            {
                Tell(dec.ProjectId, ex.Message, Palette.Danger);
                EnableAnswer();
            }
        }

        async Task Delegate()
        {
            if (api == null || !letLead.IsEnabled) return;
            yes.IsEnabled = no.IsEnabled = letLead.IsEnabled = sendBtn.IsEnabled = false;
            try
            {
                await api.DelegateDecisionAsync(dec.ProjectId, dec.Id);
                await RefreshAsync(readOnly: true);
                if (sideMode == "decisions" && await LoadDecisionsAsync(false) == DecisionLoad.Failed && yes.GetVisualRoot() != null)
                    EnableAnswer();
            }
            catch (Exception ex)
            {
                Tell(dec.ProjectId, ex.Message, Palette.Danger);
                EnableAnswer();
            }
        }

        yes.Click += async (_, _) => await Answer("yes");
        no.Click += async (_, _) => await Answer("no");
        letLead.Click += async (_, _) => await Delegate();
        sendBtn.Click += async (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(customBox.Text)) await Answer(customBox.Text.Trim());
        };

        var buttonsRow1 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { yes, no, letLead } };
        var buttonsRow2 = AnswerRow(customBox, sendBtn);

        panel.Children.Add(buttonsRow1);
        panel.Children.Add(buttonsRow2);

        return Look.Card(panel, dec.Breaks ? Palette.Danger : Palette.Line, padding: 12);
    }

    Control AnsweredDecisionCard(DecisionItem dec)
    {
        var panel = new StackPanel { Spacing = 6 };

        var projectWork = Strings.Format("{0}, {1}", dec.ProjectName, dec.WorkTitle);
        panel.Children.Add(Line(projectWork, Palette.Muted, 13));

        panel.Children.Add(Line(dec.Text, Palette.Text, 14, FontWeight.SemiBold));

        if (dec.Breaks)
        {
            panel.Children.Add(Line("⚠️ " + Strings.T("Could break something"), Palette.Danger, 13, FontWeight.Bold));
        }

        string answeredText;
        if (dec.AnsweredBy != null && dec.AnsweredBy.StartsWith("Decided by", StringComparison.OrdinalIgnoreCase))
        {
            answeredText = Strings.Format("Decided by {0}", dec.AnsweredBy.Substring("Decided by".Length).Trim());
            if (!string.IsNullOrWhiteSpace(dec.AutoReason))
            {
                answeredText += "\n" + Strings.Format("Reason: {0}", dec.AutoReason);
            }
        }
        else
        {
            answeredText = Strings.T("Answered by you") + ": " + dec.Answer;
        }

        panel.Children.Add(Line(answeredText, Palette.Accent, 14));

        if (!string.IsNullOrWhiteSpace(dec.AnsweredAt))
        {
            panel.Children.Add(Line(dec.AnsweredAt, Palette.Muted, 12));
        }

        if (!dec.StepStarted)
        {
            var changeBox = AnswerBox(Strings.T("Change answer"));
            var changeBtn = Small(Strings.T("Send"), false);
            changeBtn.Click += async (_, _) =>
            {
                if (api == null || string.IsNullOrWhiteSpace(changeBox.Text) || !changeBtn.IsEnabled) return;
                changeBtn.IsEnabled = false;
                try
                {
                    await api.AnswerDecisionAsync(dec.ProjectId, dec.Id, changeBox.Text.Trim());
                    await RefreshAsync(readOnly: true);
                    if (sideMode == "decisions" && await LoadDecisionsAsync(false) == DecisionLoad.Failed && changeBtn.GetVisualRoot() != null)
                        changeBtn.IsEnabled = true;
                }
                catch (Exception ex)
                {
                    Tell(dec.ProjectId, ex.Message, Palette.Danger);
                    changeBtn.IsEnabled = true;
                }
            };
            panel.Children.Add(AnswerRow(changeBox, changeBtn));
        }

        return Look.Card(panel, Palette.Line, padding: 12);
    }

    // A line of a status list: a small round label, then the text (as .status-list in the chat page).
    static Control Item(string badge, string text, string? sub = null, IBrush? color = null)
    {
        var body = new StackPanel { Children = { new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Palette.Text, FontSize = 14 } } };
        if (!string.IsNullOrEmpty(sub)) body.Children.Add(Explain(sub));
        var soft = color == Palette.Accent ? Palette.AccentSoft : color == Palette.Danger ? Palette.DangerSoft : Palette.Surface2;
        var tag = Look.Badge(badge, color ?? Palette.Muted, soft);
        tag.VerticalAlignment = VerticalAlignment.Top; tag.Margin = new Thickness(0, 1, 8, 0);
        DockPanel.SetDock(tag, Dock.Left);
        return new DockPanel { Children = { tag, body } };
    }

    // A time and what happened, as the chat page's activity list.
    static Control Timed(string at, string text)
    {
        var time = new TextBlock { Text = at, Foreground = Palette.Muted, FontSize = 14, Width = 46, VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(time, Dock.Left);
        return new DockPanel { Children = { time, new TextBlock { Text = text, Foreground = Palette.Text, FontSize = 14, TextWrapping = TextWrapping.Wrap } } };
    }

    static void OpenWorkPlan(string file)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = file, UseShellExecute = true }); }
        catch { /* the line stays; opening the file is best effort */ }
    }

    void ProgressSide(ProgressPanel panel)
    {
        var nowSection = Look.Section("play", Palette.Accent, Palette.AccentSoft, Strings.T("Now"));
        nowSection.Children.Add(Look.Badge(panel.Status, Palette.Muted, Palette.Surface2).With(b => b.HorizontalAlignment = HorizontalAlignment.Left));
        if (panel.TimeLeft.Length > 0) nowSection.Children.Add(Line(panel.TimeLeft, Palette.Text, 14));
        if (panel.Next.Length > 0) nowSection.Children.Add(Line(panel.Next, Palette.Text, 14));
        if (panel.WorkPlan.Length > 0)
        {
            var openPlan = Look.Button(Strings.T("Work plan"), "file", Look.Kind.Small);
            openPlan.HorizontalAlignment = HorizontalAlignment.Left;
            openPlan.Click += (_, _) => OpenWorkPlan(panel.WorkPlan);
            nowSection.Children.Add(openPlan);
        }
        side.Children.Add(nowSection);
        if (panel.Steps.Count > 0)
        {
            var steps = Look.Section("progress", Palette.Build, Palette.BuildSoft, Strings.T("Steps"));
            foreach (var step in panel.Steps) steps.Children.Add(Item(Strings.T(step.Status), step.Title, step.Model, step.Status == "complete" ? Palette.Good : step.Status is "failed" or "blocked" ? Palette.Danger : null));
            side.Children.Add(steps);
        }
        var recent = Look.Section("clock", Palette.Lead, Palette.LeadSoft, Strings.T("Recent activity"));
        if (panel.Recent.Count == 0) recent.Children.Add(Explain(Strings.T("Nothing yet.")));
        foreach (var (at, text) in panel.Recent) recent.Children.Add(Timed(at, text));
        side.Children.Add(recent);
        side.Children.Add(Explain(Strings.T("Folder: ") + (panel.Folder.Length > 0 ? panel.Folder : Strings.T("not set"))));
    }

    void UsageSide(UsagePanel panel)
    {
        var companies = Look.Section("team", Palette.Accent, Palette.AccentSoft, Strings.T("Companies"));
        if (providerStatus.Count == 0) companies.Children.Add(Line(Strings.T("Checking company status…"), Palette.Muted, 14));
        foreach (var company in providerStatus)
        {
            var up = company?["up"]?.GetValue<bool>() == true;
            companies.Children.Add(Item(up ? "●" : "●", company?["name"]?.GetValue<string>() ?? "", company?["note"]?.GetValue<string>() ?? "", up ? Palette.Good : Palette.Danger));
        }
        side.Children.Add(companies);
        side.Children.Add(ComputerSection());
        var quota = Look.Section("usage", Palette.Accent, Palette.AccentSoft, Strings.T("Quota left"));
        if (panel.Plans.Count == 0) quota.Children.Add(Explain(Strings.T("No provider reports quota.")));
        foreach (var plan in panel.Plans)
        {
            var card = new StackPanel { Spacing = 2, Children = { Line(plan.Label, Palette.Text, 15, FontWeight.SemiBold) } };
            if (plan.Note != null) card.Children.Add(Explain(plan.Note));
            foreach (var window in plan.Windows)
            {
                card.Children.Add(new TextBlock { FontSize = 14, Foreground = Palette.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), Inlines = new Avalonia.Controls.Documents.InlineCollection {
                    new Avalonia.Controls.Documents.Run(window.Name.Length > 0 ? window.Name + ": " : "") { FontWeight = FontWeight.Bold, Foreground = Palette.Text },
                    new Avalonia.Controls.Documents.Run(Strings.Format("{0}% left", window.LeftPct) + (window.Resets.Length > 0 ? ", " + window.Resets : "")) } });
                card.Children.Add(Look.Bar(window.LeftPct));
            }
            card.Margin = new Thickness(0, 0, 0, 8);
            quota.Children.Add(card);
        }
        side.Children.Add(quota);
        if (panel.Ranking is { } ranking) side.Children.Add(RankingSection(ranking));
        foreach (var (heading, icon, color, soft, rows) in new[] { (Strings.T("Lead calls"), "lead", Palette.Lead, Palette.LeadSoft, panel.Lead), (Strings.T("Crew work"), "build", Palette.Build, Palette.BuildSoft, panel.Crew) })
        {
            var section = Look.Section(icon, color, soft, heading);
            if (rows.Count == 0) section.Children.Add(Explain(Strings.T("None yet.")));
            // As .kv: the model on the left, the numbers on the right.
            foreach (var (model, text) in rows)
            {
                var value = new TextBlock { Text = text, Foreground = Palette.Text, FontSize = 14, Margin = new Thickness(12, 0, 0, 0), TextAlignment = TextAlignment.Right };
                DockPanel.SetDock(value, Dock.Right);
                section.Children.Add(new DockPanel { Children = { value, new TextBlock { Text = model, Foreground = Palette.Text, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis } } });
            }
            side.Children.Add(section);
        }
        if (panel.Outcomes.Count > 0)
        {
            var section = Look.Section("progress", Palette.Accent, Palette.AccentSoft, Strings.T("Step outcomes"));
            foreach (var (model, text) in panel.Outcomes)
            {
                var value = new TextBlock { Text = text, Foreground = Palette.Text, FontSize = 14, Margin = new Thickness(12, 0, 0, 0), TextAlignment = TextAlignment.Right };
                DockPanel.SetDock(value, Dock.Right);
                section.Children.Add(new DockPanel { Children = { value, new TextBlock { Text = model, Foreground = Palette.Text, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis } } });
            }
            side.Children.Add(section);
        }
        side.Children.Add(Explain(Strings.T("Calls, time and output tokens. A provider that does not report tokens shows \u0022not reported\u0022, never a guess.")));
    }

    // Who worked most: the companies, then the models, the most used first (owner, 31 December 2026).
    Control RankingSection(UsageRanking ranking)
    {
        const int first = 10;
        var section = Look.Section("progress", Palette.Lead, Palette.LeadSoft, Strings.T("Most used"), ranking.Total);
        Control Row(RankRow row, string name)
        {
            var used = new TextBlock { Text = row.Used, Foreground = Palette.Text, FontSize = 14, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(used, Dock.Right);
            var title = new DockPanel { Children = { used, Look.Dot(Look.ProviderColour(row.Company)), new TextBlock { Text = name, Foreground = Palette.Text, FontSize = 14, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap } } };
            var card = new StackPanel { Children = { title, Look.Bar(row.Share, false) }, Margin = new Thickness(0, 0, 0, 6) };
            if (row.Details.Length > 0) card.Children.Add(Explain(row.Details));
            return card;
        }
        section.Children.Add(Row(ranking.Local, Strings.T("Models on this computer")));
        section.Children.Add(Heading(Strings.T("By company")));
        foreach (var row in ranking.Companies) section.Children.Add(Row(row, row.Place + ". " + row.Name));
        section.Children.Add(Heading(Strings.T("By model")));
        foreach (var row in ranking.Models.Take(first)) section.Children.Add(Row(row, row.Place + ". " + row.Name));
        if (ranking.Models.Count > first)
        {
            var rest = new StackPanel { Spacing = 6 };
            foreach (var row in ranking.Models.Skip(first)) rest.Children.Add(Row(row, row.Place + ". " + row.Name));
            var more = Fold(Strings.Format("{0} more", ranking.Models.Count - first), rest);
            more.IsExpanded = false;
            section.Children.Add(more);
        }
        section.Children.Add(Explain(Strings.T("One question to the lead or one step of the crew counts as one time. \u0022Replaced\u0022 means another model took over its step or its place as lead.")));
        return section;
    }

    void FilesSide(FilesPanel panel, string folder, WorkView? work, RepoView repo)
    {
        var again = Look.Button(Strings.T("Check again"), "refresh", Look.Kind.Small);
        again.HorizontalAlignment = HorizontalAlignment.Left;
        again.Click += async (_, _) => { if (projectId != null) await LoadRepoAsync(projectId, CurrentWorkId(), true); };
        if (panel.Message != null)
        {
            side.Children.Add(Line(panel.Message, Palette.Muted, 14));
            if (folder.Length > 0) side.Children.Add(again);
            return;
        }
        var section = Look.Section("file", Palette.Build, Palette.BuildSoft, Strings.T("Not yet saved in Git"));
        section.Children.Add(new TextBlock { FontSize = 14, Foreground = Palette.Muted, TextWrapping = TextWrapping.Wrap, Inlines = new Avalonia.Controls.Documents.InlineCollection {
            new Avalonia.Controls.Documents.Run(Strings.T("Files the crew or you changed since the last commit on ")),
            new Avalonia.Controls.Documents.Run(panel.Branch.Length > 0 ? panel.Branch : Strings.T("the current branch")) { FontWeight = FontWeight.Bold, Foreground = Palette.Text }, new Avalonia.Controls.Documents.Run(".") } });
        if (panel.Files.Count == 0) section.Children.Add(Line(Strings.T("Nothing changed. The folder matches the last commit."), Palette.Text, 14));
        foreach (var file in panel.Files) section.Children.Add(Item(Strings.T(file.Kind), file.Path, null, file.Kind == "conflict" ? Palette.Danger : file.Kind is "new" or "added" ? Palette.Accent : null));
        if (panel.Total > panel.Files.Count) section.Children.Add(Explain(Strings.Format("Showing {0} of {1}.", panel.Files.Count, panel.Total)));
        if (projectId != null && GitBox(projectId, work, repo) is { } git) section.Children.Add(git);
        side.Children.Add(section);
        side.Children.Add(Explain(folder + (panel.CheckedAt.Length > 0 ? Strings.T(", checked ") + panel.CheckedAt : "")));
        side.Children.Add(again);
    }

    static TextBlock Heading(string text) => new() { Text = text, FontSize = 15, FontWeight = FontWeight.Bold, Foreground = Palette.Text, Margin = new Thickness(0, 8, 0, 0) };
    static TextBlock Explain(string text) => new() { Text = text, Foreground = Palette.Muted, FontSize = 14, TextWrapping = TextWrapping.Wrap };

    // Runs a change, shows its outcome in the hint, and refreshes.
    // What changed since the work stopped, in plain words, for the Resume question.
    static string ResumeQuestion(JsonNode asked)
    {
        var changes = (asked["diff"]?["changes"] as JsonArray ?? new JsonArray()).Select(item => item?.ToString() ?? "").Where(text => text.Length > 0).Take(5).ToList();
        return Strings.T("The project changed since the work stopped, usually by the crew's own commits. Resume from the files as they are now?")
            + (changes.Count > 0 ? "\n\n" + string.Join("\n", changes.Select(text => "\u2022 " + text)) : "");
    }

    // afterCurrent: a refresh already under way holds the state from before this change, so show the change right
    // after it instead of waiting for the next tick (owner, 17 December 2026: Team's buttons reacted slowly).
    async Task DoAsync(Func<Task> work, string done, bool afterCurrent = false)
    {
        if (api == null) return;
        var project = projectId;
        try { actionError = null; await work(); Tell(project, done, Palette.Accent); }
        catch (Exception error) { ShowActionError(project, error.Message); }
        threadSig = sideSig = null;
        await RefreshAsync(readOnly: false, queueAfterCurrent: afterCurrent);
    }

    Task TeamDoAsync(Func<Task> work, string done) => DoAsync(work, done, afterCurrent: true);

    // The team changes on screen at the click and is saved behind it (owner, 22 December 2026: every button waited for
    // the engine twice, for seconds). The saves go one after the other, in the order of the clicks; until a change is
    // saved it is laid over what the engine reports, and a refused one goes back with the reason shown.
    readonly List<Action<JsonNode>> savingTeam = [];
    int teamEdits;
    Task teamSaves = Task.CompletedTask;

    async Task TeamDoAsync(Func<Task> work, string done, Action<JsonNode> change)
    {
        if (api == null || snapshot == null) return;
        var project = projectId;
        void Edit(JsonNode state) { if (projectId == project) change(state); }
        savingTeam.Add(Edit); teamEdits++;
        actionError = null; sideSig = null;
        Edit(snapshot); Render();
        var before = teamSaves;
        var mine = new TaskCompletionSource();
        teamSaves = mine.Task;
        await before;
        try { await work(); Tell(project, done, Palette.Accent); }
        catch (Exception error) { ShowActionError(project, error.Message); }
        savingTeam.Remove(Edit); teamEdits++;
        mine.SetResult();
        if (closed || savingTeam.Count > 0) return;
        threadSig = sideSig = null;
        await RefreshAsync(readOnly: false, queueAfterCurrent: true);
    }

    static JsonObject? ModelIn(JsonNode state, string id) => (state["models"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(model => Str(model["id"]) == id);

    static void SetRoleIn(JsonNode state, string id, string role, bool on)
    {
        if (ModelIn(state, id) is not { } model) return;
        if (model["roles"] is not JsonObject roles) model["roles"] = roles = new JsonObject();
        roles[role] = on;
    }

    async Task ChangeStepAsync(WorkStep step, TeamModel model)
    {
        if (step.Status == "working" && !await new ConfirmDialog(Strings.Format("Switch this step to {0}? Its current worker stops and the step starts again with the new model. Files already written stay.", model.Label), Strings.T("Switch")).ShowDialog<bool>(this))
        { threadSig = null; Render(); return; }
        await DoAsync(() => api!.ChangeStepModelAsync(projectId!, step.Id, model.Id), Strings.Format("{0} now uses {1}.", Strings.T(step.Role), model.Label));
    }

    ContextMenu? projectMenu;
    string? menuProject;

    async Task RenameProjectAsync(string? id)
    {
        if (api == null || snapshot == null || id == null || ProjectViews.Projects(snapshot).FirstOrDefault(project => project.Id == id) is not { } renamed) return;
        if (await new RenameDialog(renamed.Name).ShowDialog<string?>(this) is not { } name || name == renamed.Name) return;
        listSig = null;
        await DoAsync(() => api!.RenameProjectAsync(id, name), Strings.T("Project renamed."));
    }

    async Task NewProjectAsync()
    {
        if (api == null) return;
        if (await new ProjectDialog().ShowDialog<(string Name, string Folder)?>(this) is not { } created) return;
        try
        {
            var id = await api.CreateProjectAsync(created.Name, created.Folder);
            if (id != null && !string.Equals(projectId, id, StringComparison.Ordinal))
            {
                projectId = id;
                OnLogsProjectChanged();
                OnFactoryProjectChanged();
            }
            listSig = threadSig = sideSig = null;
            hint.Text = Strings.T("Project created. Choose its team, then tell the lead what to build."); hint.Foreground = Palette.Accent;
        }
        catch (Exception error) { hint.Text = error.Message; hint.Foreground = Palette.Danger; }
        await RefreshAsync(readOnly: false);
        if (TeamViews.Team(snapshot!).LeadId == null) OpenSide("team");
    }

    async Task DropWorkAsync()
    {
        if (api == null || snapshot == null || projectId == null || ProjectViews.Project(snapshot, projectId) is not { } view) return;
        var title = view.Work?.Title is { Length: > 0 } t ? t[..Math.Min(160, t.Length)] : Strings.T("this work");
        if (!await new ConfirmDialog(Strings.Format("Drop the stopped work \u0022{0}\u0022? It will not be resumed. Files in the project folder stay as they are, and you can then start a new goal.", title), Strings.T("Drop it")).ShowDialog<bool>(this)) return;
        await DoAsync(() => api.DropWorkAsync(projectId), Strings.T("Stopped work dropped. You can start a new goal."));
    }

    // Both start buttons use the same path. Bind the click to the rendered project and action
    // before any await so a stale click cannot fall through to a different crew action.
    async Task<bool> ActAsync(string requestedProject, CrewAction requestedAction)
    {
        if (closed || busy || api is not { } engine || snapshot == null || projectId != requestedProject
            || requestedAction == CrewAction.None || ProjectViews.Project(snapshot, requestedProject) is not { } view
            || view.Action != requestedAction) return false;
        var starting = requestedAction == CrewAction.LetTheCrewDoIt;
        if (starting && !StartEligibility(view).Available) return false;
        busy = true; actionError = null; Render();
        try
        {
            switch (view.Action)
            {
                case CrewAction.LetTheCrewDoIt:
                    return await StartCrewAsync(engine, view);
                case CrewAction.StopTheCrew:
                    await engine.SetAutonomyAsync(requestedProject, false);
                    try { await engine.StopAsync(requestedProject); } catch { /* nothing running */ }
                    break;
                case CrewAction.Approve when view.MegaTaskId != null:
                    if (await EnsureOkAsync() && !closed && projectId == requestedProject)
                        await engine.ApproveAsync(requestedProject, view.MegaTaskId);
                    break;
                case CrewAction.StartAgain:
                    if (!await new ConfirmDialog(Strings.T("The lead plans the goal anew and decides again how to split it. The work already saved stays on its branch on this computer. Start the goal again?"),
                            Strings.T("Start the goal again")).ShowDialog<bool>(this)
                        || !await EnsureOkAsync() || closed || projectId != requestedProject) break;
                    await engine.StartGoalAgainAsync(requestedProject);
                    Tell(requestedProject, Strings.T("The goal was started again. The lead\u2019s new plan comes for your approval."), Palette.Accent);
                    break;
                case CrewAction.Resume:
                    if (!await EnsureOkAsync() || closed || projectId != requestedProject) break;
                    // Files that changed since the work stopped (usually the crew's own commits) need the owner's OK.
                    var asked = await engine.ResumeOrAskAsync(requestedProject, false);
                    if (!closed && projectId == requestedProject && asked?["requiresConfirmation"]?.GetValue<bool>() == true
                        && await new ConfirmDialog(ResumeQuestion(asked), Strings.T("Resume")).ShowDialog<bool>(this)
                        && !closed && projectId == requestedProject)
                        await engine.ResumeOrAskAsync(requestedProject, true);
                    break;
                case CrewAction.StopWork: await engine.StopAsync(requestedProject); break;
            }
        }
        catch (Exception error)
        {
            if (!closed && projectId == requestedProject) ShowActionError(error.Message);
        }
        finally
        {
            threadSig = null;
            try
            {
                if (!closed) await RefreshAsync(readOnly: false, queueAfterCurrent: starting);
            }
            finally
            {
                busy = false;
                if (!closed) Render();
            }
        }
        return false;
    }

    async Task<bool> StartCrewAsync(PlanwharfApi engine, ProjectView agreed)
    {
        var savedGoal = Str(RowOf(agreed.Id)?["goal"]).Trim();
        var suggestionSaved = false;
        bool StillEligible()
        {
            if (closed || api != engine || projectId != agreed.Id || snapshot == null
                || ProjectViews.Project(snapshot, agreed.Id) is not { } current || !StartEligibility(current).Available)
                return false;
            var goal = Str(RowOf(agreed.Id)?["goal"]).Trim();
            return current.NextGoal == agreed.NextGoal && goal == savedGoal
                || suggestionSaved && current.NextGoal == null && goal == agreed.NextGoal;
        }

        if (agreed.NextGoal is { } suggestion)
        {
            // The plan agreed in the chat becomes the goal, after the user sees it.
            if (!await new ConfirmDialog(Strings.Format("The crew will work on: {0}", suggestion), Strings.T("Start")).ShowDialog<bool>(this)
                || !StillEligible()) return false;
            await engine.SaveGoalAsync(agreed.Id, suggestion);
            suggestionSaved = true;
        }
        if (!StillEligible() || !await EnsureOkAsync(stillEligible: StillEligible) || !StillEligible()) return false;
        if (Str(snapshot?["mode"]) != "auto") await engine.SetModeAsync("auto");
        if (!StillEligible()) return false;
        var result = await engine.SetAutonomyAsync(agreed.Id, true);
        if (result?["ok"]?.GetValue<bool>() == false)
            throw new InvalidOperationException(result["reason"]?.GetValue<string>() ?? Strings.T("Nothing started."));
        // A failed refresh leaves the previous idle snapshot on screen. Hold the button through
        // that read and let the next snapshot decide whether a new start is available.
        startsAwaitingRead[agreed.Id] = snapshotRequestGeneration + 1;
        return true;
    }
}
