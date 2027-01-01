using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Planwharf.Native.Core;

namespace Planwharf.Native;

public sealed partial class MainWindow
{
    partial void AddFactoryJobChips(IReadOnlyDictionary<string, Panel> stageHosts, FactoryAssemblyLineView line)
    {
        if (stageHosts is null || line?.Jobs is null) return;

        foreach (var job in line.Jobs)
        {
            if (job is null) continue;
            var hostKey = FactoryStageHostKey(job.Node);
            if (hostKey is null || !stageHosts.TryGetValue(hostKey, out var host)) continue;

            host.Children.Add(BuildFactoryJobChip(job));
        }
    }

    static Border BuildFactoryJobChip(FactoryJobChip job)
    {
        var (stateClass, symbol, borderBrush, background, accentForeground) = FactoryChipStyle(job.State);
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

        var chip = new Border
        {
            Background = background,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(Look.SectionRadius),
            Padding = new Thickness(8, 6),
            Focusable = false,
            Child = body
        };
        chip.Classes.Add("factory-chip");
        chip.Classes.Add(stateClass);
        AutomationProperties.SetAutomationId(chip, $"FactoryJob-{job.ProjectId}-{job.JobId}");
        AutomationProperties.SetName(chip, string.IsNullOrEmpty(plainWords) ? title : $"{title}: {plainWords}");

        return chip;
    }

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
