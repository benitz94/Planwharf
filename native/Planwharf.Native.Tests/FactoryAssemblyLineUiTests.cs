using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public sealed class FactoryAssemblyLineUiTests : IDisposable
{
    static readonly string[] StageWireIds =
    [
        "requests",
        "questions",
        "specification",
        "builds",
        "tests",
        "reviews",
        "approve",
        "pull-request",
        "you-decide"
    ];

    static readonly string[] SolidArrowIds =
    [
        "FactoryArrow-requests-questions",
        "FactoryArrow-questions-specification",
        "FactoryArrow-specification-builds",
        "FactoryArrow-builds-tests",
        "FactoryArrow-tests-reviews",
        "FactoryArrow-reviews-approve",
        "FactoryArrow-approve-pull-request",
        "FactoryArrow-approve-you-decide"
    ];

    readonly string language = Strings.CurrentLanguage;
    readonly bool dark = Palette.Dark;
    readonly string ink = Palette.ColorOf(Palette.Text).ToString();
    readonly string? accent = Palette.Accents.FirstOrDefault(item =>
        Color.Parse(Palette.Dark ? item.Dark : item.Light) == Palette.ColorOf(Palette.Accent)).Key;
    readonly ThemeVariant? theme = Application.Current!.RequestedThemeVariant;
    readonly List<Window> windows = [];

    public void Dispose()
    {
        try
        {
            foreach (var window in windows) window.Close();
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            Strings.CurrentLanguage = language;
            Palette.Apply(dark, ink, accent);
            Application.Current!.RequestedThemeVariant = theme;
        }
    }

    [AvaloniaFact]
    public void Null_line_throws_and_leaves_the_factory_page_closed()
    {
        var window = NewMain();
        Assert.False(window.IsFactoryView);
        var error = Assert.Throws<ArgumentNullException>(() => window.RenderFactoryAssemblyLine(null!));
        Assert.Equal("line", error.ParamName);
        Assert.False(window.IsFactoryView);
    }

    [AvaloniaFact]
    public void Stages_arrows_chips_and_colours_follow_the_projected_line()
    {
        var window = NewMain();
        var populated = Host(window, SampleLine());
        Assert.False(window.IsFactoryView);
        AssertStages(populated);
        AssertArrows(populated);
        AssertChips(populated);

        var empty = Host(window, EmptyLine());
        Assert.False(window.IsFactoryView);
        AssertStages(empty);
        Assert.Empty(JobChips(empty));

        Palette.Apply(Palette.Dark, null, "green");
        try
        {
            var recoloured = Host(window, SampleLine());
            Assert.False(window.IsFactoryView);
            var progress = Job(recoloured, "dock", "build-a");
            var done = Job(recoloured, "dock", "pr");
            Assert.Same(Palette.Accent, progress.BorderBrush);
            Assert.Same(Palette.Good, done.BorderBrush);
            Assert.NotSame(progress.BorderBrush, done.BorderBrush);
        }
        finally
        {
            Palette.Apply(dark, ink, accent);
        }
    }

    MainWindow NewMain()
    {
        var window = new MainWindow("assembly-line-ui");
        windows.Add(window);
        return window;
    }

    Control Host(MainWindow owner, FactoryAssemblyLineView line)
    {
        Assert.False(owner.IsFactoryView);
        var control = owner.RenderFactoryAssemblyLine(line);
        Assert.False(owner.IsFactoryView);
        var host = new Window { Width = 1800, Height = 720, Content = control };
        windows.Add(host);
        host.Show();
        Dispatcher.UIThread.RunJobs();
        host.UpdateLayout();
        Assert.Equal("FactoryAssemblyLine", AutomationProperties.GetAutomationId(control));
        return control;
    }

    static FactoryAssemblyLineView SampleLine() => new(
        "dock",
        [
            Chip("build-a", "First build", FactoryNodeId.Builds, FactoryChipState.InProgress, "Building the first"),
            Chip("build-b", "Second build", FactoryNodeId.Builds, FactoryChipState.InProgress, "Building the second"),
            Chip("ask", "Open question", FactoryNodeId.Questions, FactoryChipState.WaitingForYou, "Needs an answer"),
            Chip("pr", "Opened pull request", FactoryNodeId.PullRequest, FactoryChipState.Done, "Ready to merge"),
            Chip("stopped", "Stopped job", FactoryNodeId.Requests, FactoryChipState.Inactive, "Stopped"),
            Chip("unknown", "Unknown job", FactoryNodeId.Requests, FactoryChipState.Inactive, "Unknown status")
        ],
        [],
        false,
        null);

    static FactoryAssemblyLineView EmptyLine() => new("dock", [], [], false, null);

    static FactoryRouteView NotRecordedRoute() => new(
        FactoryRouteStatus.NotRecorded,
        null,
        null,
        null,
        null,
        null,
        []);

    static FactoryJobChip Chip(
        string jobId,
        string title,
        FactoryNodeId node,
        FactoryChipState state,
        string plainWords) =>
        new("dock", jobId, title, node, state, plainWords, "", null, null, NotRecordedRoute());

    static void AssertStages(Control root)
    {
        var hosts = StageWireIds.Select(id => Id<StackPanel>(root, "FactoryStage-" + id)).ToArray();
        var panel = Assert.IsAssignableFrom<Panel>(hosts[0].Parent);
        Assert.Equal(hosts, panel.Children.Cast<Control>().ToArray());

        var questions = Id<StackPanel>(root, "FactoryStage-questions");
        var hint = Id<TextBlock>(questions, "FactoryQuestionsHint");
        Assert.Same(questions, hint.Parent);
        Assert.Equal(Strings.T("unclear? asks you"), hint.Text);
        Assert.Single(
            root.GetVisualDescendants().OfType<TextBlock>(),
            block => AutomationProperties.GetAutomationId(block) == "FactoryQuestionsHint");
    }

    static void AssertArrows(Control root)
    {
        Assert.Equal(8, SolidArrowIds.Length);
        foreach (var id in SolidArrowIds)
        {
            var panel = Id<Panel>(root, id);
            Assert.Contains("factory-arrow-solid", panel.Classes);
            var shape = Assert.Single(panel.GetVisualDescendants().OfType<Shape>());
            Assert.NotNull(shape.StrokeDashArray);
            Assert.Empty(shape.StrokeDashArray);
        }

        Assert.Equal(Strings.T("ok"), Label(Id<Panel>(root, "FactoryArrow-approve-pull-request")));
        Assert.Equal(Strings.T("doubt"), Label(Id<Panel>(root, "FactoryArrow-approve-you-decide")));
        AssertDashed(root, "FactoryReturn-tests-builds", Strings.T("tests failed: back to the builder"));
        AssertDashed(root, "FactoryReturn-reviews-builds", Strings.T("changes: the same builder corrects"));
    }

    static void AssertDashed(Control root, string id, string text)
    {
        var panel = Id<Panel>(root, id);
        Assert.Contains("factory-arrow-dashed", panel.Classes);
        var shape = Assert.Single(panel.GetVisualDescendants().OfType<Shape>());
        Assert.NotNull(shape.StrokeDashArray);
        Assert.NotEmpty(shape.StrokeDashArray);
        Assert.Equal(text, Label(panel));
    }

    static string Label(Control panel) =>
        Assert.Single(
            panel.GetVisualDescendants().OfType<TextBlock>(),
            block => !string.IsNullOrWhiteSpace(block.Text)).Text!;

    static void AssertChips(Control root)
    {
        var chips = JobChips(root);
        Assert.Equal(6, chips.Count);

        var builds = Id<StackPanel>(root, "FactoryStage-builds");
        var questions = Id<StackPanel>(root, "FactoryStage-questions");
        var pull = Id<StackPanel>(root, "FactoryStage-pull-request");
        var requests = Id<StackPanel>(root, "FactoryStage-requests");
        var onBuilds = chips.Where(chip => ReferenceEquals(chip.Parent, builds)).ToArray();
        var onRequests = chips.Where(chip => ReferenceEquals(chip.Parent, requests)).ToArray();
        Assert.Equal(["FactoryJob-dock-build-a", "FactoryJob-dock-build-b"], onBuilds.Select(IdOf).ToArray());
        Assert.Equal(["FactoryJob-dock-stopped", "FactoryJob-dock-unknown"], onRequests.Select(IdOf).ToArray());
        AssertStacked(builds, onBuilds);
        Assert.Same(questions, Job(root, "dock", "ask").Parent);
        Assert.Same(pull, Job(root, "dock", "pr").Parent);

        AssertChip(Job(root, "dock", "ask"), "factory-chip-waiting", "?", Palette.Warn, Palette.WarnSoft);
        AssertChip(Job(root, "dock", "build-a"), "factory-chip-progress", "\u25CF", Palette.Accent, Palette.AccentSoft);
        AssertChip(Job(root, "dock", "build-b"), "factory-chip-progress", "\u25CF", Palette.Accent, Palette.AccentSoft);
        AssertChip(Job(root, "dock", "pr"), "factory-chip-done", "\u2713", Palette.Good, Palette.GoodSoft);
        AssertChip(Job(root, "dock", "stopped"), "factory-chip-inactive", "\u2014", Palette.Muted, Palette.Surface2);
        AssertChip(Job(root, "dock", "unknown"), "factory-chip-inactive", "\u2014", Palette.Muted, Palette.Surface2);
    }

    static void AssertStacked(Panel stage, Border[] chips)
    {
        var indexes = chips.Select(chip => stage.Children.IndexOf(chip)).ToArray();
        Assert.Equal(2, indexes.Length);
        Assert.True(indexes[0] >= 0 && indexes[1] == indexes[0] + 1);
    }

    static void AssertChip(Border chip, string stateClass, string symbol, IBrush border, IBrush background)
    {
        Assert.Contains("factory-chip", chip.Classes);
        Assert.Contains(stateClass, chip.Classes);
        foreach (var other in new[]
        {
            "factory-chip-waiting", "factory-chip-progress", "factory-chip-done", "factory-chip-inactive"
        })
        {
            if (other != stateClass) Assert.DoesNotContain(other, chip.Classes);
        }

        Assert.Equal(symbol, SymbolOf(chip));
        Assert.Same(border, chip.BorderBrush);
        Assert.Same(background, chip.Background);
    }

    static string SymbolOf(Border chip)
    {
        var body = Assert.IsType<StackPanel>(chip.Child);
        var header = Assert.IsType<Grid>(body.Children[0]);
        return Assert.IsType<TextBlock>(header.Children[0]).Text ?? "";
    }

    static Border Job(Control root, string projectId, string jobId) =>
        Assert.Single(JobChips(root), chip => IdOf(chip) == $"FactoryJob-{projectId}-{jobId}");

    static string IdOf(Control control) => AutomationProperties.GetAutomationId(control) ?? "";

    static List<Border> JobChips(Control root) =>
        root.GetVisualDescendants().OfType<Border>()
            .Where(border => (AutomationProperties.GetAutomationId(border) ?? "")
                .StartsWith("FactoryJob-", StringComparison.Ordinal))
            .ToList();

    static T Id<T>(Control root, string id) where T : Control =>
        Assert.Single(
            root.GetVisualDescendants().OfType<T>(),
            control => AutomationProperties.GetAutomationId(control) == id);
}
