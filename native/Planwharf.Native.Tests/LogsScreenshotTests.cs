using System.Buffers.Binary;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public class LogsScreenshotTests
{
    static readonly DateTimeOffset BaseNowUtc = new(2026, 12, 16, 19, 10, 0, TimeSpan.Zero);
    static readonly byte[] PngSignature = [137, 80, 78, 71, 13, 10, 26, 10];

    public LogsScreenshotTests()
    {
        Look.SectionCards = true;
        if (!Palette.Dark) Palette.Apply(true, null);
    }

    [AvaloniaFact]
    public async Task Captures_1920x1080_logs_overview_and_selected_copy_screenshots_using_isolated_data()
    {
        // The pictures in docs change only when asked: a test run must not leave changed files in the project.
        var outputDir = Environment.GetEnvironmentVariable("PLANWHARF_CAPTURE_DOCS") == "1"
            ? Path.Combine(LookSectionTests.RepoRoot(), "docs", "images", "job79")
            : Path.Combine(AppContext.BaseDirectory, "docs-shots");
        Directory.CreateDirectory(outputDir);

        using var world = new LogsFixtures.IsolatedNotebookWorld(BaseNowUtc);
        world.SeedRealisticEntries(includeUntimestamped: false);
        var conn = new LogsFixtures.RoutedTestConnection(world);

        var window = new MainWindow("v0.2.297-job79")
        {
            Width = LogsFixtures.ShotWidth,
            Height = LogsFixtures.ShotHeight
        };
        window.Show();
        try
        {
            string? copiedPayload = null;
            window.LogsClipboardWriter = text =>
            {
                copiedPayload = text;
                return Task.CompletedTask;
            };

            window.Connect(new PlanwharfApi(conn));
            await LogsFixtures.PumpUntilAsync(window, () => LogsFixtures.HasText(window, "Weather Dashboard"));

            window.OpenSide("logs");
            await LogsFixtures.PumpUntilAsync(window, () =>
                LogsFixtures.HasText(window, "Engine-wide")
                && LogsFixtures.HasText(window, "ForecastTests")
                && LogsFixtures.HasText(window, "git diff --stat HEAD~1"));
            window.UpdateLayout();

            var renderedOverview = LogsFixtures.AllRenderedText(window);
            foreach (var secret in world.SeededSecrets)
                Assert.DoesNotContain(secret, renderedOverview, StringComparison.Ordinal);

            var overviewPath = Path.Combine(outputDir, "logs-overview-1920x1080.png");
            SaveAndVerifyPng1920x1080(window, overviewPath);

            // Second 1920x1080 screenshot: switch to 60 min (brings in exit-127 failure), select 2 entries, and Copy selected.
            LogsFixtures.Click(window, LogsFixtures.FindToggle(LogsFixtures.LogsSection(window), "60 min"));
            await LogsFixtures.PumpUntilAsync(window, () => LogsFixtures.HasText(window, "Command exit: 127"));

            var checkboxes = window.GetVisualDescendants().OfType<CheckBox>().ToList();
            Assert.True(checkboxes.Count >= 4);
            checkboxes[0].IsChecked = true; // attempt-1 (exit 127)
            checkboxes[3].IsChecked = true; // retry passing command or lead entry
            window.UpdateLayout();

            LogsFixtures.Click(window, LogsFixtures.FindLogsButton(window, "Copy selected (2)"));
            await LogsFixtures.PumpUntilAsync(window, () => copiedPayload != null && LogsFixtures.HasText(window, "Copied 2 selected log entries."));
            foreach (var secret in world.SeededSecrets)
                Assert.DoesNotContain(secret, copiedPayload!, StringComparison.Ordinal);

            var selectedPath = Path.Combine(outputDir, "logs-selected-copy-1920x1080.png");
            SaveAndVerifyPng1920x1080(window, selectedPath);

            Assert.False(File.ReadAllBytes(overviewPath).AsSpan().SequenceEqual(File.ReadAllBytes(selectedPath)));
            Assert.True(world.AllRawFilesUnchanged());
        }
        finally
        {
            window.Close();
        }
    }

    static void SaveAndVerifyPng1920x1080(MainWindow window, string outputPath)
    {
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        frame!.Save(outputPath);

        var bytes = File.ReadAllBytes(outputPath);
        Assert.True(bytes.Length > 20_000, $"Screenshot unexpectedly small: {bytes.Length} bytes");
        Assert.Equal(PngSignature, bytes[..8]);

        var width = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16, 4));
        var height = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20, 4));
        Assert.Equal(LogsFixtures.ShotWidth, width);
        Assert.Equal(LogsFixtures.ShotHeight, height);
    }
}
