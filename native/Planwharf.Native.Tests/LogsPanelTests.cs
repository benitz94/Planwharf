using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public class LogsPanelTests
{
    public LogsPanelTests()
    {
        Look.SectionCards = true;
        if (!Palette.Dark) Palette.Apply(true, null);
    }

    static LogEntry MakeEntry(
        string id,
        LogSourceKind source,
        DateTimeOffset ts,
        string message,
        string scope = "project",
        string? projectId = "weather",
        string? actor = null,
        string? command = null,
        int? commandExit = null,
        int? providerExit = null,
        string? checkOutcome = null,
        EvidenceProvenance evProv = EvidenceProvenance.Observed,
        long sequence = 1) =>
        new(
            Id: id,
            Source: source,
            Scope: scope,
            ProjectId: projectId,
            JobId: "job-1",
            MegaTaskId: "MT-1",
            SubTaskId: "MT-1-ST-01",
            AttemptId: source == LogSourceKind.Worker ? "attempt-12" : null,
            Actor: actor,
            Provider: source == LogSourceKind.Engine ? null : "codex",
            Model: source == LogSourceKind.Engine ? null : "gpt-6.1-sol",
            TimestampUtc: ts,
            TimestampRaw: ts.ToString("O"),
            TimestampProvenance: TimestampProvenance.SourceUtc,
            Message: message,
            Command: command,
            CommandExitCode: commandExit,
            ProviderExitCode: providerExit,
            CheckOutcome: checkOutcome,
            EvidenceProvenance: evProv,
            Truncated: false,
            Sequence: sequence);

    static bool HasText(MainWindow window, string text) =>
        window.GetVisualDescendants().OfType<TextBlock>().Any(block =>
            string.Equals(block.Text, text, StringComparison.Ordinal)
            || (block.Text ?? "").Contains(text, StringComparison.Ordinal));

    static SectionCard LogsSection(MainWindow window) =>
        window.GetVisualDescendants().OfType<SectionCard>().Single(card =>
            card.GetVisualDescendants().OfType<TextBlock>().Any(tb => tb.Text == "Logs"));

    static Button FindLogsButton(MainWindow window, string labelPrefix) =>
        LogsSection(window).GetVisualDescendants().OfType<Button>().First(btn =>
            btn is not ToggleButton &&
            btn.GetVisualDescendants().OfType<TextBlock>().Any(block =>
                (block.Text ?? "").StartsWith(labelPrefix, StringComparison.Ordinal)));

    static ToggleButton FindToggle(Control root, string exactLabel) =>
        root.GetVisualDescendants().OfType<ToggleButton>().First(btn =>
            btn.GetVisualDescendants().OfType<TextBlock>().Any(block =>
                string.Equals(block.Text, exactLabel, StringComparison.Ordinal)));

    static void Click(MainWindow window, Control control)
    {
        if (control is ToggleButton toggle)
            toggle.IsChecked = toggle.IsChecked != true;
        control.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.UpdateLayout();
    }

    static async Task PumpUntilAsync(MainWindow window, Func<bool> condition, int timeoutMs = 4000)
    {
        window.UpdateLayout();
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline && !condition())
        {
            await Task.Delay(20);
            window.UpdateLayout();
        }
        window.UpdateLayout();
        Assert.True(condition(), "Timed out waiting for async UI condition.");
    }

    [AvaloniaFact]
    public void Logs_panel_is_reachable_uses_LookSection_and_renders_entries_commands_and_exits()
    {
        var window = new MainWindow("test") { Width = 1440, Height = 960 };
        window.Show();
        try
        {
            window.Show(SampleState.Working());
            var logsTab = FindToggle(window, "Logs");
            Click(window, logsTab);
            Assert.True(logsTab.IsChecked);

            var now = new DateTimeOffset(2026, 12, 16, 18, 40, 0, TimeSpan.Zero);
            var longCommand = "dotnet test native/Planwharf.Engine.Tests --configuration Release --no-build --filter \"FullyQualifiedName~LogsTests|FullyQualifiedName~LogRedactionTests|FullyQualifiedName~CheckOutcomesTests|FullyQualifiedName~ActivityEvidenceTests\" --logger \"trx;LogFileName=results.trx\" --token sk-proj-supersecret99999";

            var result = new LogsResult(
                ProjectId: "weather",
                ProjectName: "Weather",
                RangeMinutes: 30,
                Source: "all",
                WindowStartUtc: now.AddMinutes(-30),
                WindowEndUtc: now,
                Entries:
                [
                    MakeEntry("eng-1", LogSourceKind.Engine, now.AddMinutes(-15), "Engine started watch loop", scope: "engine", projectId: null, actor: "Engine", evProv: EvidenceProvenance.Metadata, sequence: 1),
                    MakeEntry("wrk-1", LogSourceKind.Worker, now.AddMinutes(-10), "Unit tests failed with Bearer sk-proj-worker12345", actor: "Worker · GPT-6.1 Sol", command: longCommand, commandExit: 1, providerExit: 0, checkOutcome: CheckOutcomes.Failed, evProv: EvidenceProvenance.Observed, sequence: 2),
                    MakeEntry("lead-1", LogSourceKind.Lead, now.AddMinutes(-5), "Lead requested check", actor: "Lead · GPT-6 Astra", command: "npm test", commandExit: null, providerExit: 0, checkOutcome: CheckOutcomes.Reported, evProv: EvidenceProvenance.Reported, sequence: 3),
                ],
                TotalMatched: 3,
                Truncated: false,
                UntimestampedCount: 0,
                FutureExcludedCount: 0,
                MalformedCount: 0,
                MissingSources: [],
                Warnings: []);

            window.ShowLogs(result);
            window.UpdateLayout();

            var logsSection = Assert.Single(window.GetVisualDescendants().OfType<SectionCard>(), card =>
                card.GetVisualDescendants().OfType<TextBlock>().Any(tb => tb.Text == "Logs"));
            Assert.True(logsSection.IsCard);

            Assert.True(HasText(window, "Engine-wide"));
            Assert.True(HasText(window, "Workers"));
            Assert.True(HasText(window, "Lead"));
            Assert.True(HasText(window, "Command exit: 1"));
            Assert.True(HasText(window, "Command exit: not recorded (reported only)"));
            Assert.True(HasText(window, "Provider exit: 0"));
            Assert.DoesNotContain("sk-proj-supersecret99999", string.Join("\n", window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text)), StringComparison.Ordinal);
            Assert.DoesNotContain("sk-proj-worker12345", string.Join("\n", window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text)), StringComparison.Ordinal);

            var commandBlock = Assert.Single(window.GetVisualDescendants().OfType<SelectableTextBlock>(), tb =>
                (tb.Text ?? "").Contains("FullyQualifiedName~ActivityEvidenceTests", StringComparison.Ordinal));
            Assert.Equal(TextWrapping.Wrap, commandBlock.TextWrapping);
            Assert.Contains("results.trx", commandBlock.Text!, StringComparison.Ordinal);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Range_and_source_filters_query_10_30_60_and_all_engine_worker_lead()
    {
        var conn = new GatedLogsConnection();
        var window = new MainWindow("test") { Width = 1440, Height = 960 };
        window.Show();
        try
        {
            window.Connect(new PlanwharfApi(conn));
            await PumpUntilAsync(window, () => HasText(window, "Weather"));

            window.OpenSide("logs");
            await PumpUntilAsync(window, () => conn.LogQueries.Count == 1);
            Assert.Contains("minutes=30&source=all", conn.LogQueries[0], StringComparison.Ordinal);

            LogsFixtures.PickRange(window, 30);
            Assert.Single(conn.LogQueries);

            LogsFixtures.PickRange(window, 10);
            await PumpUntilAsync(window, () => conn.LogQueries.Count == 2);
            Assert.Contains("minutes=10&source=all", conn.LogQueries[1], StringComparison.Ordinal);

            LogsFixtures.PickRange(window, 60);
            await PumpUntilAsync(window, () => conn.LogQueries.Count == 3);
            Assert.Contains("minutes=60&source=all", conn.LogQueries[2], StringComparison.Ordinal);

            Click(window, FindToggle(LogsSection(window), "Engine"));
            await PumpUntilAsync(window, () => conn.LogQueries.Count == 4);
            Assert.Contains("minutes=60&source=engine", conn.LogQueries[3], StringComparison.Ordinal);

            Click(window, FindToggle(LogsSection(window), "Workers"));
            await PumpUntilAsync(window, () => conn.LogQueries.Count == 5);
            Assert.Contains("minutes=60&source=worker", conn.LogQueries[4], StringComparison.Ordinal);

            Click(window, FindToggle(LogsSection(window), "Lead"));
            await PumpUntilAsync(window, () => conn.LogQueries.Count == 6);
            Assert.Contains("minutes=60&source=lead", conn.LogQueries[5], StringComparison.Ordinal);

            Click(window, FindToggle(LogsSection(window), "All"));
            await PumpUntilAsync(window, () => conn.LogQueries.Count == 7);
            Assert.Contains("minutes=60&source=all", conn.LogQueries[6], StringComparison.Ordinal);

            LogsFixtures.PickRange(window, 1440);
            await PumpUntilAsync(window, () => conn.LogQueries.Count == 8);
            Assert.Contains("minutes=1440&source=all", conn.LogQueries[7], StringComparison.Ordinal);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Copy_button_copies_all_or_selected_entries_and_reports_clipboard_success_and_failure()
    {
        var window = new MainWindow("test") { Width = 1440, Height = 960 };
        window.Show();
        try
        {
            window.Show(SampleState.Working());
            window.OpenSide("logs");
            var now = new DateTimeOffset(2026, 12, 16, 18, 40, 0, TimeSpan.Zero);

            window.ShowLogs(new LogsResult(
                "weather", "Weather", 30, "all", now.AddMinutes(-30), now,
                [
                    MakeEntry("e1", LogSourceKind.Engine, now.AddMinutes(-20), "Engine ready", scope: "engine", projectId: null, actor: "Engine", sequence: 1),
                    MakeEntry("e2", LogSourceKind.Worker, now.AddMinutes(-10), "Secret token=dontleak999", actor: "Worker · GPT-6.1 Sol", command: "dotnet test", commandExit: 0, sequence: 2),
                    MakeEntry("e3", LogSourceKind.Lead, now.AddMinutes(-5), "Lead summary", actor: "Lead · GPT-6 Astra", sequence: 3),
                ],
                3, false, 0, 0, 0, [], []));
            window.UpdateLayout();

            string? copied = null;
            window.LogsClipboardWriter = text => { copied = text; return Task.CompletedTask; };

            var copyAll = FindLogsButton(window, "Copy (3)");
            Click(window, copyAll);
            await PumpUntilAsync(window, () => copied != null && HasText(window, "Copied 3 log entries."));
            Assert.Contains("Engine ready", copied!, StringComparison.Ordinal);
            Assert.Contains("dotnet test", copied!, StringComparison.Ordinal);
            Assert.Contains("Lead summary", copied!, StringComparison.Ordinal);
            Assert.DoesNotContain("dontleak999", copied!, StringComparison.Ordinal);

            var boxes = window.GetVisualDescendants().OfType<CheckBox>().ToList();
            Assert.Equal(3, boxes.Count);

            // Selecting rows preserves the checkbox control instances (does not destroy focus) and updates Copy label.
            boxes[2].IsChecked = true;
            boxes[0].IsChecked = true;
            window.UpdateLayout();
            Assert.Same(boxes[0], window.GetVisualDescendants().OfType<CheckBox>().First());

            copied = null;
            var copySelected = FindLogsButton(window, "Copy selected (2)");
            Click(window, copySelected);
            await PumpUntilAsync(window, () => copied != null && HasText(window, "Copied 2 selected log entries."));
            Assert.Contains("Engine ready", copied!, StringComparison.Ordinal);
            Assert.DoesNotContain("dotnet test", copied!, StringComparison.Ordinal);
            Assert.Contains("Lead summary", copied!, StringComparison.Ordinal);
            Assert.True(copied!.IndexOf("Engine ready", StringComparison.Ordinal) < copied.IndexOf("Lead summary", StringComparison.Ordinal));

            Click(window, FindLogsButton(window, "Select all"));
            Assert.All(window.GetVisualDescendants().OfType<CheckBox>(), cb => Assert.True(cb.IsChecked == true));
            Assert.True(HasText(window, "Copy selected (3)"));

            Click(window, FindLogsButton(window, "Clear selection"));
            Assert.All(window.GetVisualDescendants().OfType<CheckBox>(), cb => Assert.False(cb.IsChecked == true));
            Assert.True(HasText(window, "Copy (3)"));

            // Clipboard failure path
            window.LogsClipboardWriter = _ => throw new InvalidOperationException("clipboard locked");
            Click(window, FindLogsButton(window, "Copy (3)"));
            await PumpUntilAsync(window, () => HasText(window, "Could not copy logs to the clipboard."));
            var feedback = window.GetVisualDescendants().OfType<TextBlock>().Single(tb => tb.Text == "Could not copy logs to the clipboard.");
            Assert.Same(Palette.Danger, feedback.Foreground);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Logs_panel_renders_loading_empty_missing_evidence_truncated_and_error_states()
    {
        var conn = new GatedLogsConnection(autoCompleteLogs: false);
        var window = new MainWindow("test") { Width = 1440, Height = 960 };
        window.Show();
        try
        {
            window.Connect(new PlanwharfApi(conn));
            await PumpUntilAsync(window, () => HasText(window, "Weather"));

            window.OpenSide("logs");
            await PumpUntilAsync(window, () => conn.PendingLogsCount == 1);
            Assert.True(HasText(window, "Loading logs\u2026"));
            Assert.False(FindLogsButton(window, "Copy").IsEnabled);

            var now = new DateTimeOffset(2026, 12, 16, 18, 40, 0, TimeSpan.Zero);
            conn.CompleteNextLog(new EngineReply(200, new LogsResult(
                "weather", "Weather", 30, "all", now.AddMinutes(-30), now,
                [], 0, false, 0, 0, 0, [], []).ToJsonString()));
            await PumpUntilAsync(window, () => HasText(window, "No log entries in the selected range."));
            Assert.False(FindLogsButton(window, "Copy").IsEnabled);

            Click(window, FindToggle(LogsSection(window), "Workers"));
            await PumpUntilAsync(window, () => conn.PendingLogsCount == 1);
            conn.CompleteNextLog(new EngineReply(200, new LogsResult(
                "weather", "Weather", 30, "worker", now.AddMinutes(-30), now,
                [], 0, false, 0, 0, 0, [], []).ToJsonString()));
            await PumpUntilAsync(window, () => HasText(window, "No log entries match this filter."));

            window.ShowLogs(new LogsResult(
                "weather", "Weather", 60, "all", now.AddMinutes(-60), now,
                [MakeEntry("e1", LogSourceKind.Engine, now.AddMinutes(-2), "Recent entry", actor: "Engine")],
                TotalMatched: 500, Truncated: true, UntimestampedCount: 2, FutureExcludedCount: 0, MalformedCount: 0,
                MissingSources: ["Worker receipts"], Warnings: []));
            window.UpdateLayout();
            Assert.True(HasText(window, "Missing evidence"));
            Assert.True(HasText(window, "Unavailable log sources: Worker receipts"));
            Assert.True(HasText(window, "2 older records had no timestamp and are not shown in this timed range."));
            Assert.True(HasText(window, "Showing the newest 1 of 500 matching entries."));

            Click(window, FindLogsButton(window, "Refresh"));
            await PumpUntilAsync(window, () => conn.PendingLogsCount == 1);
            conn.CompleteNextLog(new EngineReply(500, """{"ok":false,"error":"Failed reading /home/alice/secret/file.log"}"""));
            await PumpUntilAsync(window, () => HasText(window, "Could not load logs:"));
            Assert.False(HasText(window, "/home/alice"));
            Assert.False(FindLogsButton(window, "Copy").IsEnabled);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Stale_async_responses_and_project_switch_never_render_or_copy_stale_data()
    {
        var conn = new GatedLogsConnection(autoCompleteLogs: false, honorCancellation: false);
        var window = new MainWindow("test") { Width = 1440, Height = 960 };
        window.Show();
        try
        {
            var twoProjects = JsonNode.Parse(SampleState.Working().ToJsonString())!;
            var second = twoProjects["projects"]![0]!.DeepClone()!;
            second["id"] = "notes";
            second["name"] = "Recipe notes";
            twoProjects["projects"]!.AsArray().Add(second);

            conn.SnapshotJson = twoProjects.ToJsonString();
            window.Connect(new PlanwharfApi(conn));
            await PumpUntilAsync(window, () => HasText(window, "Recipe notes"));

            window.OpenSide("logs");
            await PumpUntilAsync(window, () => conn.PendingLogsCount == 1);
            var staleWeather = conn.TakeNextPending();

            // Switch to 10 min before weather 30m resolves, then switch project to "notes".
            LogsFixtures.PickRange(window, 10);
            await PumpUntilAsync(window, () => conn.PendingLogsCount == 1);
            var staleRange = conn.TakeNextPending();
            Assert.True(staleWeather.Token.IsCancellationRequested);

            var projectList = window.GetVisualDescendants().OfType<ListBox>().First();
            projectList.SelectedIndex = 1; // "notes"
            window.UpdateLayout();
            await PumpUntilAsync(window, () => conn.PendingLogsCount == 1);
            var notesReq = conn.TakeNextPending();
            Assert.True(staleRange.Token.IsCancellationRequested);
            Assert.Contains("projectId=notes", notesReq.Path, StringComparison.Ordinal);

            var now = new DateTimeOffset(2026, 12, 16, 18, 40, 0, TimeSpan.Zero);
            notesReq.Reply.SetResult(new EngineReply(200, new LogsResult(
                "notes", "Recipe notes", 10, "all", now.AddMinutes(-10), now,
                [MakeEntry("notes-1", LogSourceKind.Lead, now.AddMinutes(-1), "Fresh notes log", projectId: "notes", actor: "Lead · GPT-6 Astra")],
                1, false, 0, 0, 0, [], []).ToJsonString()));
            await PumpUntilAsync(window, () => HasText(window, "Fresh notes log"));

            // Now deliver both earlier stale responses out of order.
            staleRange.Reply.SetResult(new EngineReply(200, new LogsResult(
                "weather", "Weather", 10, "all", now.AddMinutes(-10), now,
                [MakeEntry("weather-10", LogSourceKind.Worker, now.AddMinutes(-2), "STALE 10M WEATHER", projectId: "weather", actor: "Worker")],
                1, false, 0, 0, 0, [], []).ToJsonString()));
            staleWeather.Reply.SetResult(new EngineReply(200, new LogsResult(
                "weather", "Weather", 30, "all", now.AddMinutes(-30), now,
                [MakeEntry("weather-30", LogSourceKind.Worker, now.AddMinutes(-2), "STALE 30M WEATHER", projectId: "weather", actor: "Worker")],
                1, false, 0, 0, 0, [], []).ToJsonString()));
            await Task.Delay(80);
            window.UpdateLayout();

            Assert.True(HasText(window, "Fresh notes log"));
            Assert.False(HasText(window, "STALE 10M WEATHER"));
            Assert.False(HasText(window, "STALE 30M WEATHER"));

            string? copied = null;
            window.LogsClipboardWriter = text => { copied = text; return Task.CompletedTask; };
            Click(window, FindLogsButton(window, "Copy (1)"));
            await PumpUntilAsync(window, () => copied != null);
            Assert.Contains("Fresh notes log", copied!, StringComparison.Ordinal);
            Assert.DoesNotContain("STALE", copied!, StringComparison.Ordinal);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Programmatic_project_reassignment_in_render_clears_previous_logs_and_loads_new_project()
    {
        var conn = new GatedLogsConnection(autoCompleteLogs: false);
        var window = new MainWindow("test") { Width = 1440, Height = 960 };
        window.Show();
        try
        {
            var twoProjects = JsonNode.Parse(SampleState.Working().ToJsonString())!;
            var second = twoProjects["projects"]![0]!.DeepClone()!;
            second["id"] = "notes";
            second["name"] = "Recipe notes";
            twoProjects["projects"]!.AsArray().Add(second);

            conn.SnapshotJson = twoProjects.ToJsonString();
            window.Connect(new PlanwharfApi(conn));
            await PumpUntilAsync(window, () => HasText(window, "Recipe notes"));

            window.OpenSide("logs");
            await PumpUntilAsync(window, () => conn.PendingLogsCount == 1);
            var weatherReq = conn.TakeNextPending();
            Assert.Contains("projectId=weather", weatherReq.Path, StringComparison.Ordinal);

            var now = new DateTimeOffset(2026, 12, 16, 18, 40, 0, TimeSpan.Zero);
            weatherReq.Reply.SetResult(new EngineReply(200, new LogsResult(
                "weather", "Weather", 30, "all", now.AddMinutes(-30), now,
                [MakeEntry("weather-1", LogSourceKind.Worker, now.AddMinutes(-2), "Weather only secret log", projectId: "weather", actor: "Worker")],
                1, false, 0, 0, 0, [], []).ToJsonString()));
            await PumpUntilAsync(window, () => HasText(window, "Weather only secret log"));

            // Remove "weather" from snapshot so Render() reassigns projectId programmatically to "notes".
            var notesOnly = JsonNode.Parse(twoProjects.ToJsonString())!;
            notesOnly["projects"]!.AsArray().RemoveAt(0);
            window.Show(notesOnly.AsObject());
            window.UpdateLayout();

            Assert.False(HasText(window, "Weather only secret log"));
            await PumpUntilAsync(window, () => conn.PendingLogsCount == 1);
            var notesReq = conn.TakeNextPending();
            Assert.Contains("projectId=notes", notesReq.Path, StringComparison.Ordinal);
            Assert.True(HasText(window, "Loading logs\u2026"));

            notesReq.Reply.SetResult(new EngineReply(200, new LogsResult(
                "notes", "Recipe notes", 30, "all", now.AddMinutes(-30), now,
                [MakeEntry("notes-2", LogSourceKind.Lead, now.AddMinutes(-1), "Reassigned notes log", projectId: "notes", actor: "Lead")],
                1, false, 0, 0, 0, [], []).ToJsonString()));
            await PumpUntilAsync(window, () => HasText(window, "Reassigned notes log"));
            Assert.False(HasText(window, "Weather only secret log"));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Logs_controls_have_accessible_names_keyboard_focus_and_target_sizes()
    {
        var window = new MainWindow("test") { Width = 1440, Height = 960 };
        window.Show();
        try
        {
            window.Show(SampleState.Working());
            window.OpenSide("logs");
            var now = new DateTimeOffset(2026, 12, 16, 18, 40, 0, TimeSpan.Zero);
            window.ShowLogs(new LogsResult(
                "weather", "Weather", 30, "all", now.AddMinutes(-30), now,
                [MakeEntry("e1", LogSourceKind.Worker, now.AddMinutes(-2), "Check passed", command: "dotnet test", commandExit: 0)],
                1, false, 0, 0, 0, [], []));
            window.UpdateLayout();

            var logsSection = Assert.Single(window.GetVisualDescendants().OfType<SectionCard>(), card =>
                card.GetVisualDescendants().OfType<TextBlock>().Any(tb => tb.Text == "Logs"));

            var chips = logsSection.GetVisualDescendants().OfType<ToggleButton>().ToList();
            Assert.Equal(4, chips.Count); // the sources
            var range = Assert.Single(logsSection.GetVisualDescendants().OfType<ComboBox>());
            Assert.Equal(7, range.ItemCount);
            Assert.True(range.Focusable);
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(range)));
            Assert.True(range.Bounds.Height >= 24);
            Assert.All(chips, chip =>
            {
                Assert.True(chip.Focusable);
                Assert.True(chip.IsTabStop);
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(chip)));
                Assert.True(chip.Bounds.Height >= 24, $"Chip height {chip.Bounds.Height} < 24");
            });

            var buttons = logsSection.GetVisualDescendants().OfType<Button>().Where(b => b is not ToggleButton).ToList();
            Assert.Equal(4, buttons.Count); // Copy, Select all, Clear selection, Refresh
            Assert.All(buttons, btn =>
            {
                Assert.True(btn.Focusable);
                Assert.True(btn.IsTabStop);
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(btn)));
                Assert.True(btn.Bounds.Height >= 24, $"Button height {btn.Bounds.Height} < 24");
            });

            var entryCheckBox = Assert.Single(window.GetVisualDescendants().OfType<CheckBox>());
            Assert.True(entryCheckBox.Focusable);
            Assert.True(entryCheckBox.IsTabStop);
            Assert.Contains("Workers", AutomationProperties.GetName(entryCheckBox) ?? "", StringComparison.Ordinal);
            Assert.True(entryCheckBox.Bounds.Height >= 24);
            Assert.True(entryCheckBox.Bounds.Width >= 24);

            var liveText = logsSection.GetVisualDescendants().OfType<TextBlock>()
                .Single(tb => AutomationProperties.GetLiveSetting(tb) == AutomationLiveSetting.Polite);
            Assert.NotNull(liveText);
        }
        finally { window.Close(); }
    }

    sealed class GatedLogsConnection : IEngineConnection
    {
        readonly bool autoCompleteLogs;
        readonly bool honorCancellation;
        readonly Queue<(string Path, TaskCompletionSource<EngineReply> Reply, CancellationToken Token)> pending = new();
        readonly object gate = new();

        public GatedLogsConnection(bool autoCompleteLogs = true, bool honorCancellation = true)
        {
            this.autoCompleteLogs = autoCompleteLogs;
            this.honorCancellation = honorCancellation;
        }

        public string SnapshotJson { get; set; } = SampleState.Working().ToJsonString();
        public List<string> LogQueries { get; } = [];
        public int PendingLogsCount { get { lock (gate) return pending.Count; } }

        public Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default) => Task.CompletedTask;

        public Task<EngineReply> SendAsync(string method, string path, string? jsonBody, CancellationToken ct = default)
        {
            if (path.StartsWith("/api/logs", StringComparison.Ordinal))
            {
                lock (gate) LogQueries.Add(path);
                if (autoCompleteLogs)
                {
                    var now = DateTimeOffset.UtcNow;
                    return Task.FromResult(new EngineReply(200, new LogsResult(
                        "weather", "Weather", 30, "all", now.AddMinutes(-30), now,
                        [], 0, false, 0, 0, 0, [], []).ToJsonString()));
                }

                var tcs = new TaskCompletionSource<EngineReply>(TaskCreationOptions.RunContinuationsAsynchronously);
                if (honorCancellation)
                    ct.Register(() => tcs.TrySetCanceled(ct));
                lock (gate) pending.Enqueue((path, tcs, ct));
                return tcs.Task;
            }

            if (path.StartsWith("/api/orchestrator", StringComparison.Ordinal))
                return Task.FromResult(new EngineReply(200, SnapshotJson));

            return Task.FromResult(new EngineReply(200, "{}"));
        }

        public (string Path, TaskCompletionSource<EngineReply> Reply, CancellationToken Token) TakeNextPending()
        {
            lock (gate) return pending.Dequeue();
        }

        public void CompleteNextLog(EngineReply reply)
        {
            var next = TakeNextPending();
            next.Reply.TrySetResult(reply);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
