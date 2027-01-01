using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.Text.Json.Nodes;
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

    [AvaloniaFact]
    public void Chips_show_time_and_positive_pr_numbers_and_are_focusable_buttons()
    {
        Strings.CurrentLanguage = "en";
        var route = RouteOf(FactoryRouteStatus.Ready, "low", true, false,
            Lane("builder", FactoryLaneState.Chosen, "m1", "claude"),
            Lane("reviewer-code", FactoryLaneState.Chosen, "m2", "openai"));
        var line = new FactoryAssemblyLineView(
            "dock",
            [
                ChipOf("a", "Alpha job", FactoryNodeId.Builds, FactoryChipState.InProgress, "Building alpha", "2m 15s", 73, route),
                ChipOf("b", "Beta job", FactoryNodeId.Builds, FactoryChipState.InProgress, "Building beta", "", null, route),
                ChipOf("c", "Gamma job", FactoryNodeId.Tests, FactoryChipState.InProgress, "Testing gamma", "5s", 0, route),
                ChipOf("d", "Delta job", FactoryNodeId.Requests, FactoryChipState.Inactive, "Stopped", "7s", -5, NotRecordedRoute())
            ],
            [],
            false,
            null);
        var root = Host(NewMain(), line);

        Assert.Equal("2m 15s", Id<TextBlock>(root, "FactoryJobTime-dock-a").Text);
        Assert.Equal("#73", Id<TextBlock>(root, "FactoryJobPr-dock-a").Text);
        foreach (var job in new[] { "b", "c", "d" })
        {
            Assert.DoesNotContain(
                root.GetVisualDescendants().OfType<Control>(),
                control => IdOf(control) == $"FactoryJobPr-dock-{job}");
        }

        var chips = JobChips(root);
        Assert.Equal(line.Jobs.Count, chips.Count);
        Assert.All(chips, chip =>
        {
            Assert.True(chip.Focusable);
            Assert.True(chip.MinWidth >= 24 && chip.MinHeight >= 24);
        });
        Assert.Equal(line.Jobs.Count, root.GetVisualDescendants().OfType<Button>().Count());
        foreach (var control in root.GetVisualDescendants().OfType<Control>()
                     .Where(control =>
                     {
                         var id = IdOf(control);
                         return id.StartsWith("FactoryBuilder-", StringComparison.Ordinal)
                                || id.StartsWith("FactoryReviews-", StringComparison.Ordinal)
                                || id.StartsWith("FactoryLane-", StringComparison.Ordinal);
                     }))
        {
            Assert.False(control.Focusable);
        }
        Assert.All(root.GetVisualDescendants().OfType<Ellipse>(), dot => Assert.False(dot.Focusable));

        var name = AutomationProperties.GetName(Job(root, "dock", "a"));
        Assert.Contains("Alpha job", name);
        Assert.Contains(Strings.T("Builds"), name);
        Assert.Contains("Building alpha", name);
        Assert.Contains("2m 15s", name);
        Assert.Contains("#73", name);
    }

    [AvaloniaFact]
    public void Builder_and_reviewer_rows_follow_all_lanes_order_and_ignore_future_lanes()
    {
        Strings.CurrentLanguage = "en";
        Assert.Equal(
            ["builder", "reviewer-code", "reviewer-interface", "reviewer-security"],
            PipelineBuild.AllLanes.ToArray());
        var route = RouteOf(FactoryRouteStatus.Ready, "low", true, false,
            Lane("reviewer-security", FactoryLaneState.Skipped, "", ""),
            Lane("reviewer-future", FactoryLaneState.Chosen, "mf", "claude"),
            Lane("reviewer-interface", FactoryLaneState.Chosen, "m3", "claude"),
            Lane("reviewer-code", FactoryLaneState.Chosen, "m2", "openai"),
            Lane("builder", FactoryLaneState.Chosen, "m1", "claude"));
        var line = new FactoryAssemblyLineView(
            "dock",
            [ChipOf("a", "Job A", FactoryNodeId.Reviews, FactoryChipState.InProgress, "Reviewing", "1s", null, route)],
            [],
            false,
            null);
        var root = Host(NewMain(), line);

        var builds = Id<StackPanel>(root, "FactoryStage-builds");
        var reviews = Id<StackPanel>(root, "FactoryStage-reviews");
        var builder = Id<Border>(root, "FactoryBuilder-dock-a");
        Assert.Contains(builds, builder.GetVisualAncestors());
        Assert.DoesNotContain(reviews, builder.GetVisualAncestors());
        Assert.DoesNotContain("FactoryJob-", IdOf(builder));
        Assert.Single(IdsUnder(builder), id => id.StartsWith("FactoryLane-", StringComparison.Ordinal));
        Assert.Contains("FactoryLane-dock-a-builder", IdsUnder(builder));

        var review = Id<Border>(root, "FactoryReviews-dock-a");
        Assert.Contains("factory-reviews", review.Classes);
        Assert.Contains(reviews, review.GetVisualAncestors());
        Assert.Equal(
            [
                "FactoryLane-dock-a-reviewer-code",
                "FactoryLane-dock-a-reviewer-interface",
                "FactoryLane-dock-a-reviewer-security"
            ],
            IdsUnder(review).Where(id => id.StartsWith("FactoryLane-", StringComparison.Ordinal)).ToArray());
        Assert.DoesNotContain(IdsUnder(root), id => id.Contains("reviewer-future"));
        Assert.Single(JobChips(root));
    }

    [AvaloniaFact]
    public void Chosen_lanes_show_provider_dot_provider_text_and_exact_model_labels()
    {
        Strings.CurrentLanguage = "en";
        var route = RouteOf(FactoryRouteStatus.Ready, "high", true, true,
            Lane("builder", FactoryLaneState.Chosen, "m-exact", "claude"),
            Lane("reviewer-code", FactoryLaneState.Chosen, "M-EXACT", "openai"),
            Lane("reviewer-interface", FactoryLaneState.Chosen, "missing-id", "mystery-provider"),
            Lane("reviewer-security", FactoryLaneState.Chosen, "m-exact", "grok"));
        var line = new FactoryAssemblyLineView(
            "dock",
            [ChipOf("a", "Job A", FactoryNodeId.Reviews, FactoryChipState.InProgress, "Reviewing", "1s", null, route)],
            [],
            false,
            null,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["m-exact"] = "Exact Label" });
        var root = Host(NewMain(), line);

        void Check(string laneId, string provider, string model)
        {
            var lane = Id<Border>(root, $"FactoryLane-dock-a-{laneId}");
            Assert.Contains("factory-lane-chosen", lane.Classes);
            Assert.False(lane.Focusable);
            var dot = Assert.Single(lane.GetVisualDescendants().OfType<Ellipse>());
            Assert.False(dot.Focusable);
            var fill = Assert.IsAssignableFrom<ISolidColorBrush>(dot.Fill);
            Assert.Equal(Palette.ColorOf(Look.ProviderColour(provider)), fill.Color);
            var texts = TextsOf(lane);
            Assert.Contains(provider, texts);
            Assert.Contains(model, texts);
        }

        Check("builder", "claude", "Exact Label");
        Check("reviewer-code", "openai", "M-EXACT");
        Check("reviewer-interface", "mystery-provider", "missing-id");
        Check("reviewer-security", "grok", "Exact Label");
        var neutral = Assert.IsAssignableFrom<ISolidColorBrush>(
            Assert.Single(Id<Border>(root, "FactoryLane-dock-a-reviewer-interface")
                .GetVisualDescendants().OfType<Ellipse>()).Fill);
        Assert.Equal(Palette.ColorOf(Look.ProviderColour("nothing-known")), neutral.Color);
    }

    [AvaloniaFact]
    public void Skipped_unrecorded_and_unavailable_routes_render_without_bleeding_across_jobs()
    {
        Strings.CurrentLanguage = "en";
        var ready = RouteOf(FactoryRouteStatus.Ready, "low", false, false,
            Lane("reviewer-code", FactoryLaneState.Chosen, "m2", "openai"),
            Lane("reviewer-security", FactoryLaneState.Skipped, "", ""));
        var unavailable = RouteOf(FactoryRouteStatus.Unavailable, null, null, null,
            Lane("reviewer-code", FactoryLaneState.Chosen, "m2", "claude"),
            Lane("reviewer-security", FactoryLaneState.Unknown, "", ""));
        var line = new FactoryAssemblyLineView(
            "dock",
            [
                ChipOf("a", "Job A", FactoryNodeId.Reviews, FactoryChipState.InProgress, "Reviewing", "1s", null, ready),
                ChipOf("b", "Job B", FactoryNodeId.Requests, FactoryChipState.Inactive, "Stopped", "", null, NotRecordedRoute()),
                ChipOf("c", "Job C", FactoryNodeId.Reviews, FactoryChipState.InProgress, "Reviewing", "", null, unavailable)
            ],
            [],
            false,
            null);
        var root = Host(NewMain(), line);

        var skipped = Id<Panel>(root, "FactoryLane-dock-a-reviewer-security");
        Assert.Contains("factory-lane-skipped", skipped.Classes);
        Assert.False(skipped.Focusable);
        var dashed = Assert.Single(skipped.GetVisualDescendants().OfType<Shape>());
        Assert.NotNull(dashed.StrokeDashArray);
        Assert.NotEmpty(dashed.StrokeDashArray);
        Assert.Contains(Strings.T("not needed"), TextsOf(skipped));
        Assert.Empty(skipped.GetVisualDescendants().OfType<Ellipse>());

        var b = Id<Border>(root, "FactoryReviews-dock-b");
        Assert.Contains(Strings.T("Routing not recorded"), TextsOf(b));
        Assert.DoesNotContain(Strings.T("not needed"), TextsOf(b));
        Assert.Empty(b.GetVisualDescendants().OfType<Ellipse>());
        Assert.DoesNotContain(IdsUnder(root), id => id == "FactoryBuilder-dock-b");
        Assert.DoesNotContain(IdsUnder(b), id => id.StartsWith("FactoryLane-", StringComparison.Ordinal));

        var c = Id<Border>(root, "FactoryReviews-dock-c");
        Assert.Contains(Strings.T("Routing unavailable"), TextsOf(c));
        Assert.DoesNotContain(Strings.T("not needed"), TextsOf(c));
        Assert.Contains("factory-lane-chosen", Id<Border>(c, "FactoryLane-dock-c-reviewer-code").Classes);
        var unknown = Id<Border>(c, "FactoryLane-dock-c-reviewer-security");
        Assert.Contains("factory-lane-unknown", unknown.Classes);
        Assert.Contains(Strings.T("Unknown"), TextsOf(unknown));
        Assert.Empty(unknown.GetVisualDescendants().OfType<Ellipse>());
        Assert.Single(c.GetVisualDescendants().OfType<Ellipse>());

        var a = Id<Border>(root, "FactoryReviews-dock-a");
        Assert.DoesNotContain(Strings.T("Routing unavailable"), TextsOf(a));
        Assert.DoesNotContain(Strings.T("Routing not recorded"), TextsOf(a));

        foreach (var control in root.GetVisualDescendants().OfType<Control>()
                     .Where(control => IdOf(control).StartsWith("FactoryLane-", StringComparison.Ordinal)))
        {
            Assert.False(control.Focusable);
        }
        Assert.All(root.GetVisualDescendants().OfType<Ellipse>(), dot => Assert.False(dot.Focusable));

        var ids = IdsUnder(root).Where(id => id.Length > 0).ToArray();
        Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());
    }

    [AvaloniaTheory]
    [InlineData("en", "time not reported")]
    [InlineData("it", "tempo non riportato")]
    public void Assembly_line_projection_feeds_labels_time_and_pr_into_the_rendered_line(
        string lang,
        string notReported)
    {
        Strings.CurrentLanguage = lang;
        var snapshot = new JsonObject
        {
            ["models"] = new JsonArray(
                new JsonObject { ["id"] = "m-exact", ["label"] = "Exact Label" },
                new JsonObject { ["id"] = "m-exact", ["label"] = "Duplicate Label" },
                "malformed",
                new JsonObject { ["id"] = "M-EXACT", ["label"] = "Casing Label" },
                new JsonObject { ["id"] = 5, ["label"] = "Numeric id" })
        };
        var before = snapshot.ToJsonString();
        var route = RouteOf(FactoryRouteStatus.Ready, "low", false, false,
            Lane("builder", FactoryLaneState.Chosen, "m-exact", "claude"),
            Lane("reviewer-code", FactoryLaneState.Chosen, "missing-id", "openai"));

        PipelineJobRow Row(string id, string elapsed, long? ms, int? pr) => new(
            id, "Title " + id, "building", "building", elapsed, "t", "q",
            false, null, null, false, false, true, [], null,
            new FactoryJobFacts("dock", id, "building", "", "", "", ms, route, pr, null, null, null, null, null));

        var view = new PipelineProjectView(
            "dock",
            [
                Row("none", "", null, 12),
                Row("zero", "", 0, null),
                Row("explicit", "10s", null, null),
                Row("timed", "ignored", 125000, null)
            ]);
        var line = FactoryViews.AssemblyLine(view, snapshot, lang);

        Assert.Equal(before, snapshot.ToJsonString());
        Assert.Equal("Exact Label", line.ModelLabels!["m-exact"]);
        Assert.Equal("Casing Label", line.ModelLabels["M-EXACT"]);
        Assert.Equal(2, line.ModelLabels.Count);
        Assert.Equal(notReported, line.Jobs[0].ElapsedTimeDisplay);
        Assert.Equal(notReported, line.Jobs[1].ElapsedTimeDisplay);
        Assert.Equal("10s", line.Jobs[2].ElapsedTimeDisplay);
        Assert.Equal(PipelineViews.FormatDuration(125000), line.Jobs[3].ElapsedTimeDisplay);

        var root = Host(NewMain(), line);
        Assert.Equal(notReported, Id<TextBlock>(root, "FactoryJobTime-dock-none").Text);
        Assert.Equal("#12", Id<TextBlock>(root, "FactoryJobPr-dock-none").Text);
        Assert.Equal("10s", Id<TextBlock>(root, "FactoryJobTime-dock-explicit").Text);
        Assert.Equal(PipelineViews.FormatDuration(125000), Id<TextBlock>(root, "FactoryJobTime-dock-timed").Text);
        var builder = Id<Border>(root, "FactoryBuilder-dock-none");
        Assert.Contains("Exact Label", TextsOf(builder));
        Assert.Contains("missing-id", TextsOf(Id<Border>(root, "FactoryLane-dock-none-reviewer-code")));
        Assert.Equal(line.Jobs.Count, JobChips(root).Count);
    }

    static FactoryLaneView Lane(string id, FactoryLaneState state, string model, string provider) =>
        new(id, "", state, model, provider);

    static FactoryRouteView RouteOf(
        FactoryRouteStatus status,
        string? risk,
        bool? interfaceTouched,
        bool? securityTouched,
        params FactoryLaneView[] lanes) =>
        new(status, risk, interfaceTouched, securityTouched, 2, 2, lanes);

    static FactoryJobChip ChipOf(
        string jobId,
        string title,
        FactoryNodeId node,
        FactoryChipState state,
        string plainWords,
        string elapsed,
        int? pr,
        FactoryRouteView route) =>
        new("dock", jobId, title, node, state, plainWords, elapsed, null, pr, route);

    static string[] TextsOf(Control root) =>
        root.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToArray();

    static string[] IdsUnder(Control root) =>
        root.GetVisualDescendants().OfType<Control>().Select(IdOf).Where(id => id.Length > 0).ToArray();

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

    static void AssertStacked(Panel stage, Button[] chips)
    {
        var indexes = chips.Select(chip => stage.Children.IndexOf(chip)).ToArray();
        Assert.Equal(2, indexes.Length);
        Assert.True(indexes[0] >= 0 && indexes[1] == indexes[0] + 1);
    }

    static void AssertChip(Button chip, string stateClass, string symbol, IBrush border, IBrush background)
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

    static string SymbolOf(Button chip)
    {
        var body = Assert.IsType<StackPanel>(chip.Content);
        var header = Assert.IsType<Grid>(body.Children[0]);
        return Assert.IsType<TextBlock>(header.Children[0]).Text ?? "";
    }

    static Button Job(Control root, string projectId, string jobId) =>
        Assert.Single(JobChips(root), chip => IdOf(chip) == $"FactoryJob-{projectId}-{jobId}");

    static string IdOf(Control control) => AutomationProperties.GetAutomationId(control) ?? "";

    static List<Button> JobChips(Control root) =>
        root.GetVisualDescendants().OfType<Button>()
            .Where(button => (AutomationProperties.GetAutomationId(button) ?? "")
                .StartsWith("FactoryJob-", StringComparison.Ordinal))
            .ToList();

    static T Id<T>(Control root, string id) where T : Control =>
        Assert.Single(
            root.GetVisualDescendants().OfType<T>(),
            control => AutomationProperties.GetAutomationId(control) == id);
}
