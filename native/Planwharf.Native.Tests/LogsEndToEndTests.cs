using System.Diagnostics;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public class LogsEndToEndTests
{
    static readonly DateTimeOffset BaseNowUtc = new(2026, 12, 16, 19, 10, 0, TimeSpan.Zero);

    public LogsEndToEndTests()
    {
        Look.SectionCards = true;
        if (!Palette.Dark) Palette.Apply(true, null);
    }

    [AvaloniaFact]
    public async Task Connected_route_to_panel_to_clipboard_filters_ranges_sources_redacts_and_preserves_raw_files()
    {
        using var world = new LogsFixtures.IsolatedNotebookWorld(BaseNowUtc);
        world.SeedRealisticEntries(includeUntimestamped: true);

        // Also run a real fake worker CLI process via CSharpEngineConnection.LaunchWorker
        // so live receipt capture flows end-to-end into the connected Logs panel.
        var liveLog = Path.Combine(world.AttemptsFolder, "logs", "attempt-live.log");
        var liveResult = Path.Combine(world.AttemptsFolder, "results", "attempt-live.txt");
        var liveStruct = Path.Combine(world.AttemptsFolder, "results", "attempt-live.json");
        var liveExit = Path.Combine(world.AttemptsFolder, "results", "attempt-live.exit.json");
        var liveScenario = Path.Combine(world.Root, "live-worker.json");
        var liveLine = new JsonObject
        {
            ["type"] = "item.completed",
            ["item"] = new JsonObject
            {
                ["type"] = "command_execution",
                ["command"] = "dotnet test --filter LiveReceipt --token sk-proj-liveworker888",
                ["exit_code"] = 0,
                ["aggregated_output"] = "Live check passed"
            }
        }.ToJsonString();
        File.WriteAllText(liveScenario, new JsonArray(new JsonObject { ["stdout"] = new JsonArray(liveLine) }).ToJsonString(), LogsFixtures.Utf8);

        var launchInfo = new JsonObject
        {
            ["folder"] = world.AlphaRepo,
            ["linkedFolder"] = world.AlphaRepo,
            ["projectId"] = "alpha",
            ["megaTaskId"] = "MT-1",
            ["subTaskId"] = "MT-1-ST-01",
            ["attemptId"] = "attempt-live",
            ["resultPath"] = liveResult,
            ["structuredResultPath"] = liveStruct,
            ["exitPath"] = liveExit,
            ["logPath"] = liveLog,
            ["worker"] = new JsonObject { ["id"] = "gpt-6.1-sol", ["provider"] = "codex", ["cli"] = "gpt-6.1-sol", ["label"] = "GPT-6.1 Sol" },
            ["job"] = new JsonObject { ["title"] = "Live worker", ["detail"] = "Run live test" }
        };

        CSharpEngineConnection.LaunchWorker(launchInfo, _ =>
        {
            var psi = new ProcessStartInfo(LogsFixtures.FakeCliExecutablePath())
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = LogsFixtures.Utf8,
                StandardErrorEncoding = LogsFixtures.Utf8
            };
            psi.Environment["PLANWHARF_FAKE_SCENARIO"] = liveScenario;
            var p = Process.Start(psi)!;
            p.StandardInput.Close();
            return p;
        }, () => BaseNowUtc.AddMinutes(-2));

        var liveReceiptPath = LogsReader.ReceiptPathForLog(liveLog);
        for (var i = 0; i < 60 && (!File.Exists(liveReceiptPath) || File.ReadAllText(liveLog, LogsFixtures.Utf8).Length == 0); i++)
            await Task.Delay(50);
        Assert.True(File.Exists(liveReceiptPath));

        var attemptsJson = JsonNode.Parse(File.ReadAllText(Path.Combine(world.AttemptsFolder, "attempts.json"), LogsFixtures.Utf8))!.AsObject();
        attemptsJson["attempts"]!.AsArray().Add((JsonNode)new JsonObject
        {
            ["id"] = "attempt-live",
            ["projectId"] = "alpha",
            ["megaTaskId"] = "MT-1",
            ["subTaskId"] = "MT-1-ST-01",
            ["modelId"] = "gpt-6.1-sol"
        });
        File.WriteAllText(Path.Combine(world.AttemptsFolder, "attempts.json"), attemptsJson.ToJsonString(), LogsFixtures.Utf8);

        var conn = new LogsFixtures.RoutedTestConnection(world);
        var window = new MainWindow("e2e-test") { Width = 1440, Height = 960 };
        window.Show();
        try
        {
            string? copied = null;
            window.LogsClipboardWriter = text => { copied = text; return Task.CompletedTask; };
            window.Connect(new PlanwharfApi(conn));
            await LogsFixtures.PumpUntilAsync(window, () => LogsFixtures.HasText(window, "Weather Dashboard"));

            window.OpenSide("logs");
            await LogsFixtures.PumpUntilAsync(window, () => LogsFixtures.HasText(window, "LiveReceipt"));

            // Default 30m shows Engine-wide, Worker (18m, 6m, 2m), and Lead (12m, 8m, 4m),
            // while excluding 38m-old attempt-1 and all beta secrets.
            var rendered30 = LogsFixtures.AllRenderedText(window);
            Assert.Contains("Engine-wide", rendered30, StringComparison.Ordinal);
            Assert.Contains("ForecastTests", rendered30, StringComparison.Ordinal);
            Assert.Contains("FullyQualifiedName~LogRedactionTests", rendered30, StringComparison.Ordinal);
            Assert.Contains("Command exit: 0", rendered30, StringComparison.Ordinal);
            Assert.Contains("Command exit: 1", rendered30, StringComparison.Ordinal);
            Assert.Contains("Command exit: not recorded (reported only)", rendered30, StringComparison.Ordinal);
            Assert.Contains("Provider exit: 0", rendered30, StringComparison.Ordinal);
            Assert.Contains("Provider exit: 1", rendered30, StringComparison.Ordinal);
            Assert.Contains("1 older record had no timestamp", rendered30, StringComparison.Ordinal);
            Assert.DoesNotContain("OldSuite", rendered30, StringComparison.Ordinal);
            Assert.DoesNotContain("sk-proj-liveworker888", rendered30, StringComparison.Ordinal);
            foreach (var secret in world.SeededSecrets)
                Assert.DoesNotContain(secret, rendered30, StringComparison.Ordinal);

            // Switch to 60 min -> 38m-old exit-127 failure appears
            LogsFixtures.Click(window, LogsFixtures.FindToggle(LogsFixtures.LogsSection(window), "60 min"));
            await LogsFixtures.PumpUntilAsync(window, () => LogsFixtures.HasText(window, "Command exit: 127"));
            Assert.True(LogsFixtures.HasText(window, "OldSuite"));

            // Switch to 10 min -> wait for load completion, then verify 24m engine diary & 18m failure drop out while 6m/2m/4m remain
            LogsFixtures.Click(window, LogsFixtures.FindToggle(LogsFixtures.LogsSection(window), "10 min"));
            await LogsFixtures.PumpUntilAsync(window, () => !LogsFixtures.HasText(window, "Loading logs\u2026") && !LogsFixtures.HasText(window, "ForecastTests"));
            Assert.True(LogsFixtures.HasText(window, "LiveReceipt"));
            Assert.True(LogsFixtures.HasText(window, "git diff --stat HEAD~1"));

            // Filter source -> Lead only -> verify Copy all and Copy selected
            LogsFixtures.Click(window, LogsFixtures.FindToggle(LogsFixtures.LogsSection(window), "Lead"));
            await LogsFixtures.PumpUntilAsync(window, () => !LogsFixtures.HasText(window, "Loading logs\u2026") && !LogsFixtures.HasText(window, "LiveReceipt"));
            Assert.True(LogsFixtures.HasText(window, "git diff --stat HEAD~1"));

            copied = null;
            LogsFixtures.Click(window, LogsFixtures.FindLogsButton(window, "Copy ("));
            await LogsFixtures.PumpUntilAsync(window, () => copied != null && LogsFixtures.HasText(window, "Copied "));
            Assert.Contains("git diff --stat HEAD~1", copied!, StringComparison.Ordinal);
            Assert.Contains("Command exit: not recorded (reported only)", copied!, StringComparison.Ordinal);
            Assert.DoesNotContain("LiveReceipt", copied!, StringComparison.Ordinal);
            Assert.DoesNotContain("sk-proj-liveworker888", copied!, StringComparison.Ordinal);
            foreach (var secret in world.SeededSecrets)
                Assert.DoesNotContain(secret, copied!, StringComparison.Ordinal);

            Assert.True(world.AllRawFilesUnchanged());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Project_switching_and_stale_routed_responses_never_leak_previous_project_or_copy_stale_entries()
    {
        using var world = new LogsFixtures.IsolatedNotebookWorld(BaseNowUtc);
        world.SeedRealisticEntries(includeUntimestamped: false);

        var gateAlpha = new TaskCompletionSource<EngineReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var holdAlpha = true;
        var conn = new LogsFixtures.RoutedTestConnection(world, async path =>
        {
            if (holdAlpha && path.Contains("projectId=alpha", StringComparison.Ordinal))
                return await gateAlpha.Task.ConfigureAwait(false);
            return await EngineRoutes.DispatchAsync(new EngineRequest("GET", path, null), world).ConfigureAwait(false);
        });

        var window = new MainWindow("e2e-test") { Width = 1440, Height = 960 };
        window.Show();
        try
        {
            window.Connect(new PlanwharfApi(conn));
            await LogsFixtures.PumpUntilAsync(window, () => LogsFixtures.HasText(window, "Secret Billing Service"));

            window.OpenSide("logs");
            await LogsFixtures.PumpUntilAsync(window, () => conn.Requests.Any(r => r.Path.Contains("projectId=alpha", StringComparison.Ordinal)));
            Assert.True(LogsFixtures.HasText(window, "Loading logs\u2026"));

            // Switch project to beta while alpha request is still in flight
            var projectList = window.GetVisualDescendants().OfType<ListBox>().First();
            projectList.SelectedIndex = 1;
            window.UpdateLayout();
            await LogsFixtures.PumpUntilAsync(window, () => LogsFixtures.HasText(window, "Beta dispatch") || LogsFixtures.HasText(window, "inv-beta") || LogsFixtures.HasText(window, "Beta question"));

            // Now release stale alpha reply; it must be dropped completely
            holdAlpha = false;
            var realAlphaReply = await EngineRoutes.DispatchAsync(new EngineRequest("GET", "/api/logs?projectId=alpha&minutes=30&source=all", null), world);
            gateAlpha.TrySetResult(realAlphaReply);
            await Task.Delay(80);
            window.UpdateLayout();

            var rendered = LogsFixtures.AllRenderedText(window);
            Assert.DoesNotContain("ForecastTests", rendered, StringComparison.Ordinal);
            Assert.DoesNotContain("sk-proj-beta-isolated-44444", rendered, StringComparison.Ordinal);

            string? copied = null;
            window.LogsClipboardWriter = text => { copied = text; return Task.CompletedTask; };
            LogsFixtures.Click(window, LogsFixtures.FindLogsButton(window, "Copy ("));
            await LogsFixtures.PumpUntilAsync(window, () => copied != null);
            Assert.DoesNotContain("ForecastTests", copied!, StringComparison.Ordinal);
            Assert.DoesNotContain("sk-proj-beta-isolated-44444", copied!, StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Empty_notebook_renders_empty_state_and_concurrent_appends_appear_on_refresh_without_secret_leaks()
    {
        using var world = new LogsFixtures.IsolatedNotebookWorld(BaseNowUtc);
        var conn = new LogsFixtures.RoutedTestConnection(world);
        var window = new MainWindow("e2e-test") { Width = 1440, Height = 960 };
        window.Show();
        try
        {
            window.Connect(new PlanwharfApi(conn));
            await LogsFixtures.PumpUntilAsync(window, () => LogsFixtures.HasText(window, "Weather Dashboard"));

            window.OpenSide("logs");
            await LogsFixtures.PumpUntilAsync(window, () => LogsFixtures.HasText(window, "No log entries in the selected range."));
            Assert.False(LogsFixtures.FindLogsButton(window, "Copy").IsEnabled);

            // Append concurrent lead receipts while refreshing
            var gate = new object();
            var writer = Task.Run(() =>
            {
                for (var i = 1; i <= 10; i++)
                {
                    Orchestrator.AppendLeadReceiptRecord(world.AttemptsFolder, new JsonObject
                    {
                        ["receivedAt"] = LogWireNames.FormatUtc(BaseNowUtc.AddSeconds(-20 + i)),
                        ["projectId"] = "alpha",
                        ["role"] = "orchestrator",
                        ["event"] = "lead-live",
                        ["message"] = $"Concurrent step {i} token=conc-e2e-secret-{i}"
                    }, gate);
                }
            });
            await writer;

            LogsFixtures.Click(window, LogsFixtures.FindLogsButton(window, "Refresh"));
            await LogsFixtures.PumpUntilAsync(window, () => LogsFixtures.HasText(window, "Concurrent step 10"));

            var rendered = LogsFixtures.AllRenderedText(window);
            Assert.DoesNotContain("conc-e2e-secret-", rendered, StringComparison.Ordinal);
            Assert.Contains("[REDACTED]", rendered, StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Real_CSharpEngineConnection_serves_logs_into_MainWindow()
    {
        using var world = new LogsFixtures.IsolatedNotebookWorld(BaseNowUtc);
        await using var conn = new CSharpEngineConnection(world.DataFolder)
        {
            MonitorIntervalMs = 0,
            RefreshModelsOverride = false,
            // The programs installed on this computer are not asked: a slow one made this test fail there.
            ReadAccount = _ => Task.FromResult<ProviderAccounts.AccountMetadata?>(null),
            DiscoverModels = _ => Task.FromResult(new JsonObject { ["ok"] = true, ["models"] = new JsonArray() })
        };
        await conn.StartAsync("0.0.0-e2e", TimeSpan.FromSeconds(10));

        var window = new MainWindow("e2e-test") { Width = 1440, Height = 960 };
        window.Show();
        try
        {
            window.Connect(new PlanwharfApi(conn));
            await LogsFixtures.PumpUntilAsync(window, () => LogsFixtures.HasText(window, "Weather Dashboard"));

            window.OpenSide("logs");
            await LogsFixtures.PumpUntilAsync(window, () => LogsFixtures.HasText(window, "Engine-wide"));
            Assert.True(LogsFixtures.FindLogsButton(window, "Copy").IsEnabled);
        }
        finally
        {
            window.Close();
        }
    }
}
