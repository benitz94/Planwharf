using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Planwharf.Engine;
using Planwharf.Native.Core;

namespace Planwharf.Native;

public sealed partial class MainWindow
{
    partial void AddFactoryJobChips(IReadOnlyDictionary<string, Panel> stageHosts, FactoryAssemblyLineView line)
    {
        if (stageHosts is null || line?.Jobs is null) return;

        // Add all job chips before routing evidence so stacked chips stay at consecutive indices.
        foreach (var job in line.Jobs)
        {
            if (job is null) continue;
            var hostKey = FactoryStageHostKey(job.Node);
            if (hostKey is null || !stageHosts.TryGetValue(hostKey, out var host)) continue;

            host.Children.Add(BuildFactoryJobChip(job));
        }

        foreach (var job in line.Jobs)
        {
            if (job is null) continue;
            AppendFactoryBuilderSection(stageHosts, line, job);
            AppendFactoryReviewsSection(stageHosts, line, job);
        }
    }

    Button BuildFactoryJobChip(FactoryJobChip job)
    {
        var (stateClass, symbol, borderBrush, background, accentForeground) = FactoryChipStyle(job.State);
        var capturedGen = factoryGeneration;
        var capturedProjectId = projectId ?? string.Empty;
        var targetProjectId = job.ProjectId;
        var jobId = job.JobId;
        var title = job.Title ?? string.Empty;
        var plainWords = job.PlainWords ?? string.Empty;
        var isInactive = job.State == FactoryChipState.Inactive;

        var symbolText = new TextBlock
        {
            Text = symbol,
            Foreground = accentForeground,
            FontSize = 12,
            FontWeight = FontWeight.Bold,
            VerticalAlignment = VerticalAlignment.Top
        };

        var titleText = new TextBlock
        {
            Text = title,
            Foreground = isInactive ? Palette.Muted : Palette.Text,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap
        };
        Grid.SetColumn(titleText, 1);

        var headerRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 5,
            Children = { symbolText, titleText }
        };

        var plainWordsText = new TextBlock
        {
            Text = plainWords,
            Foreground = Palette.Muted,
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap
        };

        var body = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 2,
            Children = { headerRow, plainWordsText }
        };

        var elapsed = job.ElapsedTimeDisplay;
        if (!string.IsNullOrWhiteSpace(elapsed))
        {
            var timeText = new TextBlock
            {
                Text = elapsed,
                Foreground = Palette.Muted,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap
            };
            AutomationProperties.SetAutomationId(timeText, $"FactoryJobTime-{job.ProjectId}-{job.JobId}");
            body.Children.Add(timeText);
        }

        string? prLabel = null;
        if (job.PullRequestNumber is int pr && pr > 0)
        {
            prLabel = $"#{pr}";
            var prText = new TextBlock
            {
                Text = prLabel,
                Foreground = isInactive ? Palette.Muted : Palette.Text,
                FontSize = 11,
                FontWeight = FontWeight.SemiBold
            };
            AutomationProperties.SetAutomationId(prText, $"FactoryJobPr-{job.ProjectId}-{job.JobId}");
            body.Children.Add(prText);
        }

        var riskLabel = FormatFactoryRiskLabel(job.Route?.Risk);
        if (riskLabel is not null)
        {
            body.Children.Add(new TextBlock
            {
                Text = riskLabel,
                Foreground = Palette.Muted,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap
            });
        }

        var chip = new Button
        {
            Background = background,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(Look.SectionRadius),
            Padding = new Thickness(8, 6),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
            MinWidth = 24,
            MinHeight = 44,
            Focusable = true,
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = body
        };
        chip.Resources["ButtonBackgroundPointerOver"] = isInactive ? Palette.Card : background;
        chip.Resources["ButtonBackgroundPressed"] = isInactive ? Palette.Card : Palette.Surface2;
        chip.Resources["ButtonBorderBrushPointerOver"] = Palette.Text;
        chip.Resources["ButtonBorderBrushPressed"] = borderBrush;
        chip.Resources["ButtonForegroundPointerOver"] = isInactive ? Palette.Muted : Palette.Text;
        chip.Resources["ButtonForegroundPressed"] = isInactive ? Palette.Muted : Palette.Text;
        chip.Resources["ButtonBackgroundDisabled"] = background;
        chip.Resources["ButtonBorderBrushDisabled"] = borderBrush;
        chip.Resources["ButtonForegroundDisabled"] = isInactive ? Palette.Muted : Palette.Text;
        var focusRing = new BoxShadows(new BoxShadow
        {
            OffsetX = 0,
            OffsetY = 0,
            Blur = 0,
            Spread = 2,
            Color = Palette.ColorOf(Palette.Text)
        });
        chip.Styles.Add(new Style(x => x.OfType<Button>().Class(":focus").Template().OfType<ContentPresenter>())
        {
            Setters =
            {
                new Setter(ContentPresenter.BoxShadowProperty, focusRing),
                new Setter(ContentPresenter.BorderBrushProperty, borderBrush),
                new Setter(ContentPresenter.BackgroundProperty, background)
            }
        });
        chip.Classes.Add("factory-chip");
        chip.Classes.Add(stateClass);
        AutomationProperties.SetAutomationId(chip, $"FactoryJob-{job.ProjectId}-{job.JobId}");
        AutomationProperties.SetName(chip, BuildFactoryChipName(job, title, plainWords, elapsed, prLabel, riskLabel));
        chip.Click += (_, _) =>
        {
            if (chip.GetVisualRoot() is null) return;
            if (!IsCurrentFactoryChip(capturedGen, capturedProjectId, targetProjectId)) return;
            OpenFactoryJob(targetProjectId, jobId, title, capturedGen, capturedProjectId);
        };

        return chip;
    }

    static void AppendFactoryBuilderSection(
        IReadOnlyDictionary<string, Panel> stageHosts,
        FactoryAssemblyLineView line,
        FactoryJobChip job)
    {
        if (!stageHosts.TryGetValue("builds", out var buildsHost)) return;
        if (job.Route is null || job.Route.Status == FactoryRouteStatus.NotRecorded || job.Route.Lanes is null) return;

        var builderLane = FindFactoryLane(job.Route.Lanes, "builder");
        if (builderLane is null) return;

        var headerTitle = JobHeaderTitle(job);
        var body = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 4,
            Children =
            {
                BuildEvidenceTitleText($"{Strings.T("Goal sidebar: Build")}: {headerTitle}"),
                BuildFactoryLaneRow(line, job, builderLane)
            }
        };

        var container = BuildEvidenceContainer(body, $"FactoryBuilder-{job.ProjectId}-{job.JobId}", headerTitle);
        buildsHost.Children.Add(container);
    }

    static void AppendFactoryReviewsSection(
        IReadOnlyDictionary<string, Panel> stageHosts,
        FactoryAssemblyLineView line,
        FactoryJobChip job)
    {
        if (!stageHosts.TryGetValue("reviews", out var reviewsHost)) return;

        var route = job.Route;
        var status = route?.Status ?? FactoryRouteStatus.NotRecorded;
        var headerTitle = JobHeaderTitle(job);
        var riskLabel = FormatFactoryRiskLabel(route?.Risk);

        var body = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 4,
            Children = { BuildEvidenceTitleText($"{Strings.T("Goal sidebar: Review")}: {headerTitle}") }
        };

        if (riskLabel is not null)
        {
            body.Children.Add(new TextBlock
            {
                Text = riskLabel,
                Foreground = Palette.Muted,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap
            });
        }

        if (status == FactoryRouteStatus.NotRecorded)
        {
            var notRecorded = new TextBlock
            {
                Text = Strings.T("Routing not recorded"),
                Foreground = Palette.Muted,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap
            };
            notRecorded.Classes.Add("factory-route-not-recorded");
            body.Children.Add(notRecorded);
        }
        else if (status == FactoryRouteStatus.Unavailable)
        {
            var unavailable = new TextBlock
            {
                Text = Strings.T("Routing unavailable"),
                Foreground = Palette.Warn,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap
            };
            unavailable.Classes.Add("factory-route-unavailable");
            body.Children.Add(unavailable);
            AppendReviewerLaneRows(body, line, job, route?.Lanes);
        }
        else
        {
            AppendReviewerLaneRows(body, line, job, route?.Lanes);
        }

        var name = riskLabel is null ? headerTitle : $"{headerTitle}, {riskLabel}";
        var container = BuildEvidenceContainer(body, $"FactoryReviews-{job.ProjectId}-{job.JobId}", name);
        container.Classes.Add("factory-reviews");
        reviewsHost.Children.Add(container);
    }

    static void AppendReviewerLaneRows(
        StackPanel body,
        FactoryAssemblyLineView line,
        FactoryJobChip job,
        IReadOnlyList<FactoryLaneView>? lanes)
    {
        if (lanes is null) return;

        foreach (var laneId in PipelineBuild.AllLanes)
        {
            if (string.Equals(laneId, "builder", StringComparison.Ordinal)) continue;
            var lane = FindFactoryLane(lanes, laneId);
            if (lane is not null) body.Children.Add(BuildFactoryLaneRow(line, job, lane));
        }
    }

    static Control BuildFactoryLaneRow(FactoryAssemblyLineView line, FactoryJobChip job, FactoryLaneView lane)
    {
        var rawLabel = !string.IsNullOrWhiteSpace(lane.Label) ? lane.Label : DefaultFactoryLaneLabel(lane.LaneId);
        var localizedLabel = Strings.T(rawLabel);
        var automationId = $"FactoryLane-{job.ProjectId}-{job.JobId}-{lane.LaneId}";

        if (lane.State == FactoryLaneState.Chosen)
        {
            var providerId = lane.ProviderId ?? string.Empty;
            var modelLabel = FactoryViews.ResolveModelLabel(line, lane.ModelId);

            var dot = Look.Dot(Look.ProviderColour(providerId));
            dot.IsHitTestVisible = false;
            dot.Focusable = false;

            var labelText = new TextBlock
            {
                Text = localizedLabel,
                Foreground = Palette.Text,
                FontSize = 11,
                FontWeight = FontWeight.SemiBold,
                TextWrapping = TextWrapping.Wrap
            };
            Grid.SetColumn(labelText, 1);

            var labelRow = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                Children = { dot, labelText }
            };

            var content = new StackPanel
            {
                Orientation = Orientation.Vertical,
                Spacing = 2,
                Children = { labelRow }
            };

            if (!string.IsNullOrWhiteSpace(providerId))
            {
                content.Children.Add(new TextBlock
                {
                    Text = providerId,
                    Foreground = Palette.Muted,
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap
                });
            }

            if (!string.IsNullOrWhiteSpace(modelLabel))
            {
                content.Children.Add(new TextBlock
                {
                    Text = modelLabel,
                    Foreground = Palette.Text,
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap
                });
            }

            var chosen = new Border
            {
                Background = Palette.Card,
                BorderBrush = Palette.Line,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 4),
                Focusable = false,
                Child = content
            };
            chosen.Classes.Add("factory-lane-chosen");
            AutomationProperties.SetAutomationId(chosen, automationId);

            var nameParts = new List<string> { localizedLabel };
            if (!string.IsNullOrWhiteSpace(providerId)) nameParts.Add(providerId);
            if (!string.IsNullOrWhiteSpace(modelLabel)) nameParts.Add(modelLabel);
            AutomationProperties.SetName(chosen, string.Join(", ", nameParts));
            return chosen;
        }

        if (lane.State == FactoryLaneState.Skipped)
        {
            var notNeededText = Strings.T("not needed");
            var dashed = new Rectangle
            {
                Stroke = Palette.Muted,
                StrokeThickness = 1,
                StrokeDashArray = [3, 2],
                RadiusX = 6,
                RadiusY = 6,
                IsHitTestVisible = false,
                Focusable = false
            };

            var content = BuildMutedLaneContent(localizedLabel, notNeededText);
            content.Margin = new Thickness(6, 4);

            var skipped = new Panel
            {
                Focusable = false,
                Children = { dashed, content }
            };
            skipped.Classes.Add("factory-lane-skipped");
            AutomationProperties.SetAutomationId(skipped, automationId);
            AutomationProperties.SetName(skipped, $"{localizedLabel}, {notNeededText}");
            return skipped;
        }

        var unknownText = Strings.T("Unknown");
        var unknown = new Border
        {
            Background = Palette.Surface2,
            BorderBrush = Palette.Muted,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6, 4),
            Focusable = false,
            Child = BuildMutedLaneContent(localizedLabel, unknownText)
        };
        unknown.Classes.Add("factory-lane-unknown");
        AutomationProperties.SetAutomationId(unknown, automationId);
        AutomationProperties.SetName(unknown, $"{localizedLabel}, {unknownText}");
        return unknown;
    }

    static Border BuildEvidenceContainer(Control child, string automationId, string name)
    {
        var container = new Border
        {
            Background = Palette.Surface2,
            BorderBrush = Palette.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(Look.SectionRadius),
            Padding = new Thickness(8, 6),
            Focusable = false,
            Child = child
        };
        AutomationProperties.SetAutomationId(container, automationId);
        AutomationProperties.SetName(container, name);
        return container;
    }

    static TextBlock BuildEvidenceTitleText(string text) => new()
    {
        Text = text,
        Foreground = Palette.Text,
        FontSize = 11,
        FontWeight = FontWeight.SemiBold,
        TextWrapping = TextWrapping.Wrap
    };

    static StackPanel BuildMutedLaneContent(string laneLabel, string statusText) => new()
    {
        Orientation = Orientation.Vertical,
        Spacing = 2,
        Children =
        {
            new TextBlock
            {
                Text = laneLabel,
                Foreground = Palette.Muted,
                FontSize = 11,
                FontWeight = FontWeight.SemiBold,
                TextWrapping = TextWrapping.Wrap
            },
            new TextBlock
            {
                Text = statusText,
                Foreground = Palette.Muted,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap
            }
        }
    };

    static FactoryLaneView? FindFactoryLane(IReadOnlyList<FactoryLaneView> lanes, string laneId)
    {
        foreach (var lane in lanes)
        {
            if (lane is not null && string.Equals(lane.LaneId, laneId, StringComparison.Ordinal))
            {
                return lane;
            }
        }
        return null;
    }

    static string JobHeaderTitle(FactoryJobChip job) =>
        !string.IsNullOrWhiteSpace(job.Title) ? job.Title : job.JobId ?? string.Empty;

    static string DefaultFactoryLaneLabel(string laneId) => laneId switch
    {
        "builder" => "Builder",
        "reviewer-code" => "Code",
        "reviewer-interface" => "Interface",
        "reviewer-security" => "Security",
        _ => laneId
    };

    static string? FormatFactoryRiskLabel(string? risk)
    {
        if (string.IsNullOrWhiteSpace(risk)) return null;
        return risk.Trim().ToLowerInvariant() switch
        {
            "low" => Strings.T("Low risk"),
            "medium" => Strings.T("Medium risk"),
            "high" => Strings.T("High risk"),
            _ => null
        };
    }

    static string BuildFactoryChipName(
        FactoryJobChip job,
        string title,
        string plainWords,
        string? elapsed,
        string? prLabel,
        string? riskLabel)
    {
        var titleOrId = string.IsNullOrWhiteSpace(title) ? (job.JobId ?? string.Empty) : title;
        var stageLabel = Strings.T(FactoryViews.StageLabelKey(job.Node));
        var stateLabel = FactoryChipStateLabel(job.State);
        var stateAndPlainWords = string.IsNullOrWhiteSpace(plainWords) ? stateLabel : $"{stateLabel}: {plainWords}";
        var parts = new List<string>
        {
            Strings.Format("Job {0}, {1}, {2}", titleOrId, stageLabel, stateAndPlainWords)
        };
        if (!string.IsNullOrWhiteSpace(elapsed)) parts.Add(elapsed);
        if (prLabel is not null) parts.Add(prLabel);
        if (riskLabel is not null) parts.Add(riskLabel);
        return string.Join(", ", parts);
    }

    static string FactoryChipStateLabel(FactoryChipState state) => state switch
    {
        FactoryChipState.WaitingForYou => Strings.T("Needs you"),
        FactoryChipState.InProgress => Strings.T("In progress"),
        FactoryChipState.Done => Strings.T("Goal sidebar: Done"),
        _ => Strings.T("Goal sidebar: Work stopped")
    };

    static string? FactoryStageHostKey(FactoryNodeId node) => node switch
    {
        FactoryNodeId.Requests => "requests",
        FactoryNodeId.Questions => "questions",
        FactoryNodeId.Specification => "specification",
        FactoryNodeId.Builds => "builds",
        FactoryNodeId.Tests => "tests",
        FactoryNodeId.Reviews => "reviews",
        FactoryNodeId.Approve => "approve",
        FactoryNodeId.PullRequest => "pull-request",
        FactoryNodeId.YouDecide => "you-decide",
        _ => null
    };

    static (string CssClass, string Symbol, IBrush BorderBrush, IBrush Background, IBrush SymbolBrush) FactoryChipStyle(
        FactoryChipState state) => state switch
    {
        FactoryChipState.WaitingForYou => (
            "factory-chip-waiting",
            "?",
            Palette.Warn,
            Palette.WarnSoft,
            Palette.Warn),
        FactoryChipState.InProgress => (
            "factory-chip-progress",
            "\u25CF",
            Palette.Accent,
            Palette.AccentSoft,
            Palette.Accent),
        FactoryChipState.Done => (
            "factory-chip-done",
            "\u2713",
            Palette.Good,
            Palette.GoodSoft,
            Palette.Good),
        _ => (
            "factory-chip-inactive",
            "\u2014",
            Palette.Muted,
            Palette.Surface2,
            Palette.Muted)
    };
}
