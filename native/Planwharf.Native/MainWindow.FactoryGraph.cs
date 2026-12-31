using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Path = Avalonia.Controls.Shapes.Path;

namespace Planwharf.Native;

public sealed partial class MainWindow
{
    const double FactoryStageWidth = 140;
    const double FactoryArrowGap = 36;
    const double FactoryStageHeaderHeight = 40;

    static readonly (string WireId, string LabelKey)[] FactoryStages =
    [
        ("requests", "Requests"),
        ("questions", "Questions"),
        ("specification", "Specification"),
        ("builds", "Builds"),
        ("tests", "Tests"),
        ("reviews", "Reviews chosen by risk"),
        ("approve", "Approve"),
        ("pull-request", "Pull request"),
        ("you-decide", "You decide")
    ];

    internal Control RenderFactoryAssemblyLine(FactoryAssemblyLineView line)
    {
        ArgumentNullException.ThrowIfNull(line);

        var stageHosts = new Dictionary<string, Panel>(FactoryStages.Length, StringComparer.Ordinal);
        var stagesPanel = new Grid { ColumnDefinitions = BuildFactoryColumns() };

        for (var i = 0; i < FactoryStages.Length; i++)
        {
            var (wireId, labelKey) = FactoryStages[i];
            var host = BuildFactoryStageHost(wireId, labelKey);
            Grid.SetColumn(host, i * 2);
            stagesPanel.Children.Add(host);
            stageHosts[wireId] = host;
        }

        var forwardOverlay = BuildFactoryForwardArrows();
        var branchRow = BuildFactoryDoubtBranch();
        var returnsRow = BuildFactoryReturnArrows();

        var stageArea = new Panel();
        stageArea.Children.Add(stagesPanel);
        stageArea.Children.Add(forwardOverlay);

        var layout = new StackPanel
        {
            Spacing = 6,
            Margin = new Thickness(8),
            HorizontalAlignment = HorizontalAlignment.Left,
            Children = { branchRow, stageArea, returnsRow }
        };

        var root = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Background = Palette.Background,
            Content = layout
        };
        AutomationProperties.SetAutomationId(root, "FactoryAssemblyLine");
        AutomationProperties.SetName(
            root,
            Strings.T("Requests, questions, specification, builds and tests, reviews chosen by risk, approve, pull request or you decide."));

        AddFactoryJobChips(stageHosts, line);

        return root;
    }

    partial void AddFactoryJobChips(IReadOnlyDictionary<string, Panel> stageHosts, FactoryAssemblyLineView line);

    static ColumnDefinitions BuildFactoryColumns()
    {
        var cols = new ColumnDefinitions();
        for (var i = 0; i < FactoryStages.Length; i++)
        {
            if (i > 0) cols.Add(new ColumnDefinition(FactoryArrowGap, GridUnitType.Pixel));
            cols.Add(new ColumnDefinition(FactoryStageWidth, GridUnitType.Pixel));
        }
        return cols;
    }

    static StackPanel BuildFactoryStageHost(string wireId, string labelKey)
    {
        var label = Strings.T(labelKey);
        var host = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Top
        };
        AutomationProperties.SetAutomationId(host, $"FactoryStage-{wireId}");
        AutomationProperties.SetName(host, label);

        var header = new Border
        {
            Background = Palette.Card,
            BorderBrush = Palette.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(Look.SectionRadius),
            Padding = new Thickness(8, 6),
            MinHeight = FactoryStageHeaderHeight,
            Child = new TextBlock
            {
                Text = label,
                Foreground = Palette.Text,
                FontSize = 13,
                FontWeight = FontWeight.SemiBold,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        host.Children.Add(header);

        if (wireId == "questions")
        {
            var hint = new TextBlock
            {
                Text = Strings.T("unclear? asks you"),
                Foreground = Palette.Muted,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap
            };
            AutomationProperties.SetAutomationId(hint, "FactoryQuestionsHint");
            host.Children.Add(hint);
        }

        return host;
    }

    static Grid BuildFactoryForwardArrows()
    {
        var overlay = new Grid
        {
            ColumnDefinitions = BuildFactoryColumns(),
            IsHitTestVisible = false,
            Focusable = false,
            VerticalAlignment = VerticalAlignment.Top
        };

        for (var i = 0; i < 6; i++)
        {
            var id = $"FactoryArrow-{FactoryStages[i].WireId}-{FactoryStages[i + 1].WireId}";
            var arrow = BuildSolidArrowPanel(id, label: null);
            Grid.SetColumn(arrow, i * 2 + 1);
            overlay.Children.Add(arrow);
        }

        var okArrow = BuildSolidArrowPanel("FactoryArrow-approve-pull-request", Strings.T("ok"));
        Grid.SetColumn(okArrow, 6 * 2 + 1);
        overlay.Children.Add(okArrow);

        return overlay;
    }

    static Grid BuildFactoryDoubtBranch()
    {
        var row = new Grid
        {
            ColumnDefinitions = BuildFactoryColumns(),
            IsHitTestVisible = false,
            Focusable = false
        };

        // Spans from Approve (col 12) over Pull request to You decide (col 16).
        const double spanWidth = FactoryStageWidth * 3 + FactoryArrowGap * 2;
        var xStart = FactoryStageWidth * 0.5;
        var xEnd = spanWidth - FactoryStageWidth * 0.5;
        var data = FormattableString.Invariant(
            $"M {xStart:0.#},26 L {xStart:0.#},8 L {xEnd:0.#},8 L {xEnd:0.#},26 M {xEnd - 5:0.#},21 L {xEnd:0.#},26 L {xEnd + 5:0.#},21");

        var panel = CreateArrowPanel("FactoryArrow-approve-you-decide", solid: true);
        panel.Width = spanWidth;

        var label = CreateArrowLabel(Strings.T("doubt"));
        label.HorizontalAlignment = HorizontalAlignment.Center;
        panel.Children.Add(label);
        panel.Children.Add(CreateArrowPath(data, solid: true, width: spanWidth, height: 28));

        Grid.SetColumn(panel, 6 * 2);
        Grid.SetColumnSpan(panel, 5);
        row.Children.Add(panel);
        return row;
    }

    static Grid BuildFactoryReturnArrows()
    {
        var row = new Grid
        {
            ColumnDefinitions = BuildFactoryColumns(),
            RowDefinitions = new RowDefinitions("Auto,Auto"),
            RowSpacing = 4,
            IsHitTestVisible = false,
            Focusable = false
        };

        // Builds is col 6, Tests is col 8, Reviews is col 10.
        var testsReturn = BuildDashedReturnPanel(
            "FactoryReturn-tests-builds",
            spanStages: 2,
            Strings.T("tests failed: back to the builder"));
        Grid.SetColumn(testsReturn, 3 * 2);
        Grid.SetColumnSpan(testsReturn, 3);
        Grid.SetRow(testsReturn, 0);
        row.Children.Add(testsReturn);

        var reviewsReturn = BuildDashedReturnPanel(
            "FactoryReturn-reviews-builds",
            spanStages: 3,
            Strings.T("changes: the same builder corrects"));
        Grid.SetColumn(reviewsReturn, 3 * 2);
        Grid.SetColumnSpan(reviewsReturn, 5);
        Grid.SetRow(reviewsReturn, 1);
        row.Children.Add(reviewsReturn);

        return row;
    }

    static StackPanel BuildSolidArrowPanel(string automationId, string? label)
    {
        var panel = CreateArrowPanel(automationId, solid: true);
        panel.VerticalAlignment = VerticalAlignment.Top;
        panel.Height = FactoryStageHeaderHeight;

        const double xEnd = FactoryArrowGap - 2;
        if (label is not null)
        {
            var text = CreateArrowLabel(label);
            text.HorizontalAlignment = HorizontalAlignment.Center;
            panel.Children.Add(text);

            const double midY = 8;
            var data = FormattableString.Invariant(
                $"M 2,{midY:0.#} L {xEnd:0.#},{midY:0.#} M {xEnd - 5:0.#},{midY - 4:0.#} L {xEnd:0.#},{midY:0.#} L {xEnd - 5:0.#},{midY + 4:0.#}");
            panel.Children.Add(CreateArrowPath(data, solid: true, width: FactoryArrowGap, height: 16));
        }
        else
        {
            const double midY = FactoryStageHeaderHeight * 0.5;
            var data = FormattableString.Invariant(
                $"M 2,{midY:0.#} L {xEnd:0.#},{midY:0.#} M {xEnd - 5:0.#},{midY - 4:0.#} L {xEnd:0.#},{midY:0.#} L {xEnd - 5:0.#},{midY + 4:0.#}");
            panel.Children.Add(CreateArrowPath(data, solid: true, width: FactoryArrowGap, height: FactoryStageHeaderHeight));
        }

        return panel;
    }

    static StackPanel BuildDashedReturnPanel(string automationId, int spanStages, string text)
    {
        var spanWidth = FactoryStageWidth * spanStages + FactoryArrowGap * (spanStages - 1);
        var xStart = spanWidth - FactoryStageWidth * 0.5;
        var xEnd = FactoryStageWidth * 0.5;
        var data = FormattableString.Invariant(
            $"M {xStart:0.#},2 L {xStart:0.#},16 L {xEnd:0.#},16 L {xEnd:0.#},2 M {xEnd - 5:0.#},7 L {xEnd:0.#},2 L {xEnd + 5:0.#},7");

        var panel = CreateArrowPanel(automationId, solid: false);
        panel.Width = spanWidth;
        panel.Children.Add(CreateArrowPath(data, solid: false, width: spanWidth, height: 18));

        var label = CreateArrowLabel(text);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.TextWrapping = TextWrapping.Wrap;
        panel.Children.Add(label);

        return panel;
    }

    static StackPanel CreateArrowPanel(string automationId, bool solid)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 2,
            IsHitTestVisible = false,
            Focusable = false
        };
        panel.Classes.Add("factory-arrow");
        panel.Classes.Add(solid ? "factory-arrow-solid" : "factory-arrow-dashed");
        AutomationProperties.SetAutomationId(panel, automationId);
        return panel;
    }

    static Path CreateArrowPath(string data, bool solid, double width, double height) =>
        new()
        {
            Data = Geometry.Parse(data),
            Stroke = Palette.Line,
            StrokeThickness = 1.5,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            StrokeDashArray = solid ? [] : [4, 3],
            Width = width,
            Height = height,
            IsHitTestVisible = false,
            Focusable = false
        };

    static TextBlock CreateArrowLabel(string text) =>
        new()
        {
            Text = text,
            Foreground = Palette.Muted,
            FontSize = 11,
            IsHitTestVisible = false,
            Focusable = false
        };
}
