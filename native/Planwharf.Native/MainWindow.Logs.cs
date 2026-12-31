using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Planwharf.Engine;
using Planwharf.Native.Core;

namespace Planwharf.Native;

// The Logs side panel: 10/30/60-minute range and Engine/Workers/Lead filters,
// observed commands and exit codes, and redacted Copy selection.
public sealed partial class MainWindow
{
    int logsRangeMinutes = LogsView.DefaultRangeMinutes;
    string logsSource = LogsView.DefaultSource;
    LogsResult? logsResult;
    bool logsLoading;
    string? logsError;
    string? logsLoadedProjectId;
    int logsGeneration;
    CancellationTokenSource? logsCts;
    readonly HashSet<string> logsSelectedIds = new(StringComparer.Ordinal);
    (bool Ok, string Message)? logsCopyFeedback;

    internal Func<string, Task>? LogsClipboardWriter { get; set; }

    public void ShowLogs(LogsResult result)
    {
        logsGeneration++;
        CancelLogsLoad();

        var nextRange = LogsView.NormalizeRange(result.RangeMinutes);
        var nextSource = LogsView.NormalizeSource(result.Source);
        if (!string.Equals(logsLoadedProjectId, result.ProjectId, StringComparison.Ordinal)
            || logsRangeMinutes != nextRange
            || !string.Equals(logsSource, nextSource, StringComparison.Ordinal))
        {
            logsSelectedIds.Clear();
        }

        logsRangeMinutes = nextRange;
        logsSource = nextSource;
        logsResult = result;
        logsError = result.Error;
        logsLoading = false;
        logsLoadedProjectId = result.ProjectId;
        logsCopyFeedback = null;
        sideSig = null;

        if (sideMode == "logs") Render();
    }

    void CancelLogsLoad()
    {
        var previous = logsCts;
        logsCts = null;
        if (previous == null) return;
        try { previous.Cancel(); } catch { /* already disposed */ }
        previous.Dispose();
    }

    void ResetLogsState()
    {
        logsGeneration++;
        CancelLogsLoad();
        logsResult = null;
        logsError = null;
        logsLoading = false;
        logsLoadedProjectId = null;
        logsSelectedIds.Clear();
        logsCopyFeedback = null;
        sideSig = null;
    }

    void OnLogsOpened()
    {
        logsCopyFeedback = null;
        if ((logsLoadedProjectId != null && !string.Equals(logsLoadedProjectId, projectId, StringComparison.Ordinal))
            || (logsResult != null && !string.Equals(logsResult.ProjectId, projectId, StringComparison.Ordinal)))
        {
            ResetLogsState();
        }
        if (api != null && !string.IsNullOrWhiteSpace(projectId) && !logsLoading
            && (logsResult == null || !string.Equals(logsLoadedProjectId, projectId, StringComparison.Ordinal)))
        {
            _ = LoadLogsAsync();
        }
    }

    void OnLogsProjectChanged()
    {
        ResetLogsState();
        if (sideMode == "logs" && api != null && !string.IsNullOrWhiteSpace(projectId))
            _ = LoadLogsAsync();
    }

    void SetLogsFilter(int? rangeMinutes, string? source)
    {
        var nextRange = rangeMinutes.HasValue ? LogsView.NormalizeRange(rangeMinutes.Value) : logsRangeMinutes;
        var nextSource = source != null ? LogsView.NormalizeSource(source) : logsSource;
        if (nextRange == logsRangeMinutes && string.Equals(nextSource, logsSource, StringComparison.Ordinal))
            return;

        logsGeneration++;
        CancelLogsLoad();
        logsRangeMinutes = nextRange;
        logsSource = nextSource;
        logsSelectedIds.Clear();
        logsCopyFeedback = null;
        logsError = null;
        logsResult = null;
        sideSig = null;

        if (api != null && !string.IsNullOrWhiteSpace(projectId))
            _ = LoadLogsAsync();
        else
            Render();
    }

    async Task LoadLogsAsync()
    {
        if (api == null || string.IsNullOrWhiteSpace(projectId)) return;

        var generation = ++logsGeneration;
        CancelLogsLoad();
        var cts = logsCts = new CancellationTokenSource();
        var requestedProject = projectId;
        var requestedMinutes = logsRangeMinutes;
        var requestedSource = logsSource;

        logsLoadedProjectId = requestedProject;
        logsLoading = true;
        logsError = null;
        logsCopyFeedback = null;
        sideSig = null;
        Render();

        try
        {
            var result = await api.LogsAsync(requestedProject, requestedMinutes, requestedSource, cts.Token);
            if (IsStaleLogsReply(generation, requestedProject, requestedMinutes, requestedSource)) return;
            if (!string.Equals(result.ProjectId, requestedProject, StringComparison.Ordinal)) return;

            logsResult = result;
            logsError = result.Error;
            var validIds = result.Entries.Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
            logsSelectedIds.RemoveWhere(id => !validIds.Contains(id));
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested || closed || generation != logsGeneration)
        {
            return;
        }
        catch (Exception error)
        {
            if (IsStaleLogsReply(generation, requestedProject, requestedMinutes, requestedSource)) return;
            logsResult = null;
            logsError = LogsView.SafeErrorMessage(error);
        }
        finally
        {
            if (ReferenceEquals(logsCts, cts))
            {
                logsCts = null;
                cts.Dispose();
            }
            if (!closed && generation == logsGeneration)
            {
                logsLoading = false;
                sideSig = null;
                Render();
            }
        }
    }

    bool IsStaleLogsReply(int generation, string requestedProject, int requestedMinutes, string requestedSource) =>
        closed
        || generation != logsGeneration
        || !string.Equals(projectId, requestedProject, StringComparison.Ordinal)
        || logsRangeMinutes != requestedMinutes
        || !string.Equals(logsSource, requestedSource, StringComparison.Ordinal);

    string LogsSignature()
    {
        var copy = logsCopyFeedback is { } fb ? $"{fb.Ok}:{fb.Message}" : "";
        var summary = logsResult == null
            ? "none"
            : $"{logsResult.ProjectId}|{logsResult.RangeMinutes}|{logsResult.Source}|{logsResult.TotalMatched}|{logsResult.Truncated}|{logsResult.UntimestampedCount}|{logsResult.MissingSources.Count}|{logsResult.Warnings.Count}|{logsResult.Error}|{string.Join(",", logsResult.Entries.Select(e => e.Id + ":" + e.Sequence))}";
        return $"{logsGeneration}|{logsRangeMinutes}|{logsSource}|{logsLoading}|{logsError}|{logsSelectedIds.Count}|{copy}|{summary}";
    }

    void LogsSide()
    {
        if ((logsLoadedProjectId != null && !string.Equals(logsLoadedProjectId, projectId, StringComparison.Ordinal))
            || (logsResult != null && !string.Equals(logsResult.ProjectId, projectId, StringComparison.Ordinal)))
        {
            ResetLogsState();
        }

        if (api != null && !string.IsNullOrWhiteSpace(projectId) && logsResult == null && !logsLoading && logsError == null
            && !string.Equals(logsLoadedProjectId, projectId, StringComparison.Ordinal))
        {
            _ = LoadLogsAsync();
            return;
        }

        var state = LogsView.BuildState(projectId, logsRangeMinutes, logsSource, logsResult, logsLoading, logsError);
        var validIds = state.Entries.Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
        logsSelectedIds.RemoveWhere(id => !validIds.Contains(id));

        var rowBoxes = new List<(string Id, CheckBox Box)>();
        var (copyButton, selectAllButton, clearButton, feedbackText) = BuildLogsControls(state, rowBoxes);
        BuildLogsStatus(state);
        BuildLogsEntries(state, rowBoxes, copyButton, selectAllButton, clearButton, feedbackText);
    }

    (Button Copy, Button SelectAll, Button Clear, TextBlock Feedback) BuildLogsControls(
        LogsPanelState state,
        List<(string Id, CheckBox Box)> rowBoxes)
    {
        var section = Look.Section(
            "clock",
            Palette.Accent,
            Palette.AccentSoft,
            Strings.T("Logs"),
            Strings.T("Engine, worker, and lead events in the selected window."));

        var ranges = new ComboBox
        {
            ItemsSource = LogsView.RangeOptions.Select(LogsView.RangeText).ToList(),
            SelectedIndex = LogsView.RangeOptions.ToList().IndexOf(state.RangeMinutes),
            MinWidth = 180,
            MinHeight = 32
        };
        AutomationProperties.SetName(ranges, Strings.T("How far back the logs go"));
        ranges.SelectionChanged += (_, _) =>
        {
            if (ranges.SelectedIndex >= 0) SetLogsFilter(LogsView.RangeOptions[ranges.SelectedIndex], null);
        };
        section.Children.Add(ranges);

        var sources = new WrapPanel();
        foreach (var src in LogsView.SourceOptions)
        {
            var picked = src;
            var chip = Look.Chip(
                LogsView.SourceFilterLabel(picked),
                null,
                Palette.Accent,
                Palette.AccentSoft,
                string.Equals(state.Source, picked, StringComparison.Ordinal));
            chip.MinHeight = 28;
            AutomationProperties.SetName(chip, LogsView.SourceFilterAccessibleName(picked));
            chip.Click += (_, _) =>
            {
                chip.IsChecked = true;
                SetLogsFilter(null, picked);
            };
            sources.Children.Add(chip);
        }
        section.Children.Add(sources);

        var selectedCount = state.Entries.Count(entry => logsSelectedIds.Contains(entry.Id));
        var copyLabel = LogsView.CopyButtonLabel(state.Entries.Count, selectedCount);
        var copyButton = Look.Button(copyLabel, "copy", Look.Kind.Primary);
        copyButton.MinHeight = 32;
        copyButton.IsEnabled = state.CanCopy;
        AutomationProperties.SetName(copyButton, copyLabel);

        var selectAllButton = Look.Button(Strings.T("Select all"), null, Look.Kind.Small);
        selectAllButton.MinHeight = 28;
        selectAllButton.IsEnabled = state.CanCopy && selectedCount < state.Entries.Count;
        AutomationProperties.SetName(selectAllButton, Strings.T("Select all"));

        var clearButton = Look.Button(Strings.T("Clear selection"), null, Look.Kind.Small);
        clearButton.MinHeight = 28;
        clearButton.IsEnabled = selectedCount > 0;
        AutomationProperties.SetName(clearButton, Strings.T("Clear selection"));

        var refreshButton = Look.Button(Strings.T("Refresh"), "refresh", Look.Kind.Small);
        refreshButton.MinHeight = 28;
        refreshButton.IsEnabled = api != null && !state.Loading && !string.IsNullOrWhiteSpace(projectId);
        AutomationProperties.SetName(refreshButton, Strings.T("Refresh"));

        var feedbackText = new TextBlock
        {
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = logsCopyFeedback != null,
            Text = logsCopyFeedback?.Message ?? "",
            Foreground = logsCopyFeedback is { Ok: true } ? Palette.Accent : Palette.Danger
        };
        AutomationProperties.SetLiveSetting(feedbackText, AutomationLiveSetting.Polite);

        copyButton.Click += async (_, _) => await CopyLogsAsync(state);
        selectAllButton.Click += (_, _) =>
        {
            foreach (var entry in state.Entries) logsSelectedIds.Add(entry.Id);
            logsCopyFeedback = null;
            SyncSelectionControls(state, rowBoxes, copyButton, selectAllButton, clearButton, feedbackText);
        };
        clearButton.Click += (_, _) =>
        {
            logsSelectedIds.Clear();
            logsCopyFeedback = null;
            SyncSelectionControls(state, rowBoxes, copyButton, selectAllButton, clearButton, feedbackText);
        };
        refreshButton.Click += async (_, _) => await LoadLogsAsync();

        var actions = new WrapPanel();
        foreach (var btn in new[] { copyButton, selectAllButton, clearButton, refreshButton })
        {
            btn.Margin = new Thickness(0, 0, 6, 6);
            actions.Children.Add(btn);
        }
        section.Children.Add(actions);
        section.Children.Add(feedbackText);
        side.Children.Add(section);

        return (copyButton, selectAllButton, clearButton, feedbackText);
    }

    void SyncSelectionControls(
        LogsPanelState state,
        List<(string Id, CheckBox Box)> rowBoxes,
        Button copyButton,
        Button selectAllButton,
        Button clearButton,
        TextBlock feedbackText)
    {
        foreach (var (id, box) in rowBoxes)
        {
            var wanted = logsSelectedIds.Contains(id);
            if (box.IsChecked != wanted) box.IsChecked = wanted;
        }

        var selectedCount = state.Entries.Count(entry => logsSelectedIds.Contains(entry.Id));
        var label = LogsView.CopyButtonLabel(state.Entries.Count, selectedCount);
        copyButton.Content = Look.Label(label, "copy");
        AutomationProperties.SetName(copyButton, label);
        copyButton.IsEnabled = state.CanCopy;
        selectAllButton.IsEnabled = state.CanCopy && selectedCount < state.Entries.Count;
        clearButton.IsEnabled = selectedCount > 0;
        feedbackText.IsVisible = false;
        feedbackText.Text = "";
        sideSig = LogsSignature();
    }

    void BuildLogsStatus(LogsPanelState state)
    {
        if (state.Error != null)
        {
            side.Children.Add(new Border
            {
                Background = Palette.DangerSoft,
                BorderBrush = Palette.Danger,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12),
                Child = Line(state.Error, Palette.Danger, 14)
            });
            return;
        }

        if (state.Loading)
        {
            side.Children.Add(Look.Card(Line(Strings.T("Loading logs\u2026"), Palette.Muted, 14), padding: 12));
            return;
        }

        if (state.Notices.Count > 0)
        {
            var noticeSection = Look.Section("alert", Palette.Warn, Palette.WarnSoft, Strings.T("Missing evidence"));
            foreach (var notice in state.Notices)
                noticeSection.Children.Add(Line(notice, Palette.Warn, 13));
            side.Children.Add(noticeSection);
        }

        foreach (var message in new[] { state.TruncatedMessage, LogsView.ShownMessage(state.Entries.Count) }.OfType<string>())
        {
            side.Children.Add(new Border
            {
                Background = Palette.Surface2,
                BorderBrush = Palette.Line,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 8),
                Child = Line(message, Palette.Muted, 13)
            });
        }

        if (state.EmptyMessage != null)
        {
            side.Children.Add(Look.Card(Line(state.EmptyMessage, Palette.Muted, 14), padding: 14));
        }
    }

    void BuildLogsEntries(
        LogsPanelState state,
        List<(string Id, CheckBox Box)> rowBoxes,
        Button copyButton,
        Button selectAllButton,
        Button clearButton,
        TextBlock feedbackText)
    {
        if (state.Error != null || state.Loading || state.Entries.Count == 0) return;

        var list = new StackPanel { Spacing = 8 };
        foreach (var row in state.Entries.TakeLast(LogsView.MaxShownEntries))
            list.Children.Add(LogEntryCard(row, state, rowBoxes, copyButton, selectAllButton, clearButton, feedbackText));
        side.Children.Add(list);
    }

    Control LogEntryCard(
        LogEntryRow row,
        LogsPanelState state,
        List<(string Id, CheckBox Box)> rowBoxes,
        Button copyButton,
        Button selectAllButton,
        Button clearButton,
        TextBlock feedbackText)
    {
        var card = new StackPanel { Spacing = 6 };
        var (sourceColor, sourceSoft) = row.Source switch
        {
            LogSourceKind.Worker => (Palette.Build, Palette.BuildSoft),
            LogSourceKind.Lead => (Palette.Lead, Palette.LeadSoft),
            _ => (Palette.Muted, Palette.Surface2)
        };

        var checkBox = new CheckBox
        {
            IsChecked = logsSelectedIds.Contains(row.Id),
            MinWidth = 28,
            MinHeight = 28,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0)
        };
        AutomationProperties.SetName(
            checkBox,
            Strings.Format("Select log entry from {0} at {1}", row.SourceLabel, row.TimestampText));
        ToolTip.SetTip(checkBox, Strings.T("Select entry for Copy"));
        checkBox.IsCheckedChanged += (_, _) =>
        {
            if (checkBox.IsChecked == true) logsSelectedIds.Add(row.Id);
            else logsSelectedIds.Remove(row.Id);
            logsCopyFeedback = null;
            SyncSelectionControls(state, rowBoxes, copyButton, selectAllButton, clearButton, feedbackText);
        };
        rowBoxes.Add((row.Id, checkBox));

        var meta = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        meta.Children.Add(Look.Badge(row.SourceLabel, sourceColor, sourceSoft).With(b => b.Margin = new Thickness(0, 0, 6, 2)));
        if (row.IsEngineWide)
            meta.Children.Add(Look.Badge(Strings.T("Engine-wide"), Palette.Warn, Palette.WarnSoft).With(b => b.Margin = new Thickness(0, 0, 6, 2)));
        meta.Children.Add(new TextBlock
        {
            Text = row.TimestampText,
            FontSize = 13,
            Foreground = Palette.Muted,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 2)
        });

        var header = new DockPanel { Children = { checkBox, meta } };
        DockPanel.SetDock(checkBox, Dock.Left);
        card.Children.Add(header);

        var actorParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(row.ActorLabel)) actorParts.Add(row.ActorLabel);
        if (!string.IsNullOrWhiteSpace(row.AttemptId)) actorParts.Add(row.AttemptId);
        if (actorParts.Count > 0)
            card.Children.Add(Line(string.Join(", ", actorParts), Palette.Muted, 12));

        if (!string.IsNullOrWhiteSpace(row.Message))
            card.Children.Add(Line(row.Message, Palette.Text, 14));

        if (!string.IsNullOrWhiteSpace(row.Command))
        {
            card.Children.Add(new Border
            {
                Background = Palette.Background,
                BorderBrush = Palette.Line,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 6),
                Child = new SelectableTextBlock
                {
                    Text = Strings.Format("Command: {0}", row.Command),
                    FontFamily = new FontFamily("Consolas, Menlo, Monaco, monospace"),
                    FontSize = 13,
                    Foreground = Palette.Text,
                    TextWrapping = TextWrapping.Wrap
                }
            });
        }

        if (row.CommandExitText != null || row.ProviderExitText != null)
        {
            var exits = new WrapPanel();
            if (row.CommandExitText != null)
            {
                var (exitColor, exitSoft) = row.IsCommandFailure
                    ? (Palette.Danger, Palette.DangerSoft)
                    : row.IsCommandSuccess
                        ? (Palette.Good, Palette.GoodSoft)
                        : (Palette.Warn, Palette.WarnSoft);
                exits.Children.Add(Look.Badge(row.CommandExitText, exitColor, exitSoft).With(b => b.Margin = new Thickness(0, 0, 6, 2)));
            }
            if (row.ProviderExitText != null)
                exits.Children.Add(Look.Badge(row.ProviderExitText, Palette.Muted, Palette.Surface2).With(b => b.Margin = new Thickness(0, 0, 6, 2)));
            card.Children.Add(exits);
        }

        if (!string.IsNullOrWhiteSpace(row.Output))
        {
            card.Children.Add(new SelectableTextBlock
            {
                Text = row.Output,
                FontSize = 13,
                Foreground = Palette.Muted,
                TextWrapping = TextWrapping.Wrap
            });
        }

        return Look.Card(card, padding: 12);
    }

    async Task CopyLogsAsync(LogsPanelState state)
    {
        var generation = logsGeneration;
        var currentProject = projectId;
        var project = snapshot is not null && currentProject is not null ? ProjectViews.Project(snapshot, currentProject) : null;
        var payload = LogsView.BuildCopyPayload(state.Entries, logsSelectedIds, out var copiedCount, out var usedSelection, project?.Name,
            project is null ? "" : LogsView.ProjectState(project, App.Version));
        if (copiedCount == 0 || string.IsNullOrEmpty(payload)) return;

        bool ok;
        try
        {
            if (LogsClipboardWriter != null)
            {
                await LogsClipboardWriter(payload);
                ok = true;
            }
            else if (Clipboard != null)
            {
                await Clipboard.SetTextAsync(payload);
                ok = true;
            }
            else
            {
                ok = false;
            }
        }
        catch
        {
            ok = false;
        }

        if (closed || generation != logsGeneration || !string.Equals(projectId, currentProject, StringComparison.Ordinal))
            return;

        logsCopyFeedback = (ok, LogsView.CopyFeedbackMessage(ok, copiedCount, usedSelection));
        sideSig = null;
        Render();
    }
}
