using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Controls.Presenters;
using Avalonia.Visuals;
using Planwharf.Engine;
using Planwharf.Native.Core;

namespace Planwharf.Native.Tests;

static class LogsFixtures
{
    public const int ShotWidth = 1920;
    public const int ShotHeight = 1080;
    public static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    public static string ResolveRealRoot(string path)
    {
        var current = Path.GetPathRoot(path) ?? "";
        foreach (var part in path[current.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            var info = new DirectoryInfo(current);
            if (info.Exists && info.LinkTarget is not null && info.ResolveLinkTarget(true) is { } target)
                current = target.FullName;
        }
        return current;
    }

    public static string FakeCliExecutablePath()
    {
        var name = OperatingSystem.IsWindows() ? "Planwharf.FakeCli.exe" : "Planwharf.FakeCli";
        return Path.Combine(AppContext.BaseDirectory, "job60-fake", name);
    }

    public static bool HasText(Control root, string text)
    {
        var blocks = FindAllTextBlocks(root).ToList();

        return blocks.Any(block =>
            string.Equals(block.Text, text, StringComparison.Ordinal)
            || (block.Text ?? "").Contains(text, StringComparison.Ordinal));
    }

    public static IEnumerable<TextBlock> FindAllTextBlocks(Control control)
    {
        // Get all visual descendants and filter for TextBlock
        var blocks = control.GetVisualDescendants().OfType<TextBlock>();
        return blocks;
    }

    public static string AllRenderedText(Control root) =>
        string.Join("\n", FindAllTextBlocks(root).Select(tb => tb.Text ?? "")
            .Where(t => t.Length > 0));

    public static string AllVisibleText(Control root)
    {
        return string.Join("\n", FindAllTextBlocks(root).Select(tb => tb.Text ?? "")
            .Where(t => t.Length > 0));
    }

    public static SectionCard LogsSection(Control root) =>
        root.GetVisualDescendants().OfType<SectionCard>().Single(card =>
            card.GetVisualDescendants().OfType<TextBlock>().Any(tb => tb.Text == "Logs"));

    public static ToggleButton FindToggle(Control root, string exactLabel) =>
        root.GetVisualDescendants().OfType<ToggleButton>().First(btn =>
            btn.GetVisualDescendants().OfType<TextBlock>().Any(block =>
                string.Equals(block.Text, exactLabel, StringComparison.Ordinal)));

    public static void PickRange(Control root, int minutes)
    {
        LogsSection(root).GetVisualDescendants().OfType<ComboBox>().Single().SelectedIndex = LogsView.RangeOptions.ToList().IndexOf(minutes);
        root.UpdateLayout();
    }

    public static Button FindLogsButton(Control root, string labelPrefix) =>
        LogsSection(root).GetVisualDescendants().OfType<Button>().First(btn =>
            btn is not ToggleButton &&
            btn.GetVisualDescendants().OfType<TextBlock>().Any(block =>
                (block.Text ?? "").StartsWith(labelPrefix, StringComparison.Ordinal)));

    public static void Click(Control root, Control control)
    {
        if (control is ToggleButton toggle)
            toggle.IsChecked = toggle.IsChecked != true;
        control.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        root.UpdateLayout();
    }

    public static async Task PumpUntilAsync(MainWindow window, Func<bool> condition, int timeoutMs = 5000)
    {
        window.UpdateLayout();
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline && !condition())
        {
            await Task.Delay(20);
            window.UpdateLayout();
        }
        window.UpdateLayout();
        if (!condition())
            throw new TimeoutException("Timed out waiting for headless UI condition.");
    }

    public sealed class IsolatedNotebookWorld : IEngineServices, IDisposable
    {
        readonly SemaphoreSlim _gate = new(1, 1);
        readonly AsyncLocal<int> _depth = new();
        readonly NotebookPlan _plan;

        public string Root { get; }
        public string DataFolder { get; }
        public string PlanFile { get; }
        public string AttemptsFolder { get; }
        public string AlphaRepo { get; }
        public string BetaRepo { get; }
        public Orchestrator Orchestrator { get; }
        public DateTimeOffset NowUtc { get; set; }
        public Func<string> Now => () => LogWireNames.FormatUtc(NowUtc);
        public TimeZoneInfo LocalZone { get; set; } = TimeZoneInfo.Utc;
        public ProviderModels.IProviderModelsInstance? ProviderModels => null;

        public string[] SeededSecrets { get; } =
        [
            "sk-proj-diarysecret-11111",
            "ghp_workerSecretToken22222",
            "hunter2-url-secret",
            "lead-ask-secret-33333",
            "sk-proj-beta-isolated-44444"
        ];

        public List<string> TrackedRawFiles { get; } = [];
        public Dictionary<string, byte[]> TrackedHashes { get; } = new(StringComparer.Ordinal);

        public IsolatedNotebookWorld(DateTimeOffset nowUtc)
        {
            NowUtc = nowUtc;
            var tempBase = ResolveRealRoot(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            Root = Path.Combine(tempBase, "pw-native-logs-e2e-" + Guid.NewGuid().ToString("N"));
            DataFolder = Path.Combine(Root, "data");
            AttemptsFolder = Path.Combine(DataFolder, ".attempts-plan");
            PlanFile = Path.Combine(DataFolder, "plan.json");
            AlphaRepo = Path.Combine(Root, "weather-repo");
            BetaRepo = Path.Combine(Root, "billing-repo");

            Directory.CreateDirectory(Path.Combine(AttemptsFolder, "logs"));
            Directory.CreateDirectory(Path.Combine(AttemptsFolder, "results"));
            Directory.CreateDirectory(AlphaRepo);
            Directory.CreateDirectory(BetaRepo);

            _plan = new NotebookPlan([
                new NotebookProject("alpha", "Weather Dashboard", AlphaRepo),
                new NotebookProject("beta", "Secret Billing Service", BetaRepo)
            ]);

            var notebook = new JsonObject
            {
                ["schema"] = 2,
                ["projects"] = new JsonArray(
                    MakePlanProject("alpha", "Weather Dashboard", AlphaRepo),
                    MakePlanProject("beta", "Secret Billing Service", BetaRepo))
            };
            File.WriteAllText(PlanFile, notebook.ToJsonString(), Utf8);

            Orchestrator = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = AttemptsFolder,
                Phase2 = true,
                SessionId = "session-job79-e2e",
                Now = Now,
                ReadPlan = _ => Task.FromResult(_plan),
                Attempts = AttemptEngine.Create(AttemptsFolder),
                Models = new JsonArray(
                    new JsonObject
                    {
                        ["id"] = "gpt-6.1-sol",
                        ["provider"] = "codex",
                        ["cli"] = "gpt-6.1-sol",
                        ["label"] = "GPT-6.1 Sol",
                        ["enabled"] = true,
                        ["available"] = true,
                        ["roles"] = new JsonObject { ["worker"] = true }
                    },
                    new JsonObject
                    {
                        ["id"] = "gpt-6-astra",
                        ["provider"] = "codex",
                        ["cli"] = "gpt-6-astra",
                        ["label"] = "GPT-6 Astra",
                        ["enabled"] = true,
                        ["available"] = true,
                        ["roles"] = new JsonObject { ["orchestrator"] = true }
                    })
            });
        }

        static JsonObject MakePlanProject(string id, string name, string folder) => new()
        {
            ["schema"] = 1,
            ["project"] = new JsonObject { ["id"] = id, ["name"] = name, ["folder"] = folder },
            ["revisions"] = new JsonArray(new JsonObject
            {
                ["id"] = 1,
                ["mode"] = "manual",
                ["title"] = "Forecast dashboard",
                ["createdAt"] = "2026-12-16T17:30:00.000Z",
                ["direction"] = "Build the 7-day forecast dashboard with tests.",
                ["state"] = "open",
                ["closed"] = new JsonArray(),
                ["open"] = new JsonArray()
            }),
            ["tasks"] = new JsonArray()
        };

        public void SeedRealisticEntries(bool includeUntimestamped = true)
        {
            // Engine diary (UTC+1 local wall clock)
            LocalZone = TimeZoneInfo.CreateCustomTimeZone("CentralPlusOne", TimeSpan.FromHours(1), "CentralPlusOne", "CentralPlusOne");
            var diaryPath = Path.Combine(DataFolder, "native-csharp.log");
            var diary1 = TimeZoneInfo.ConvertTime(NowUtc.AddMinutes(-24), LocalZone).ToString("yyyy-MM-dd HH:mm:ss.fff");
            var diaryBeta = TimeZoneInfo.ConvertTime(NowUtc.AddMinutes(-22), LocalZone).ToString("yyyy-MM-dd HH:mm:ss.fff");
            File.WriteAllText(diaryPath,
                $"{diary1} Engine connected with Authorization: Bearer {SeededSecrets[0]}\n" +
                $"{diaryBeta} Beta dispatch at {BetaRepo} {SeededSecrets[4]}\n",
                Utf8);
            TrackFileHash(diaryPath);

            // Attempt 1 (38 min ago -> visible in 60m, excluded in 10m/30m): observed failure exit 127
            var a1Log = Path.Combine(AttemptsFolder, "logs", "attempt-1.log");
            var a1Lines = new List<string>
            {
                new JsonObject
                {
                    ["type"] = "item.completed",
                    ["timestamp"] = LogWireNames.FormatUtc(NowUtc.AddMinutes(-38)),
                    ["item"] = new JsonObject
                    {
                        ["type"] = "command_execution",
                        ["command"] = "dotnet test --filter OldSuite",
                        ["exit_code"] = 127,
                        ["aggregated_output"] = "sh: dotnet: command not found"
                    }
                }.ToJsonString()
            };
            if (includeUntimestamped)
                a1Lines.Add("legacy worker output line without timestamp");
            File.WriteAllText(a1Log, string.Join("\n", a1Lines) + "\n", Utf8);
            TrackFileHash(a1Log);

            // Attempt 2 (18 min ago -> visible in 30m/60m): failed check with secret masked + provider exit 1
            var a2Log = Path.Combine(AttemptsFolder, "logs", "attempt-2.log");
            File.WriteAllText(a2Log, new JsonObject
            {
                ["type"] = "item.completed",
                ["timestamp"] = LogWireNames.FormatUtc(NowUtc.AddMinutes(-18)),
                ["item"] = new JsonObject
                {
                    ["type"] = "command_execution",
                    ["command"] = $"curl -H \"x-api-key: {SeededSecrets[1]}\" https://ci:{SeededSecrets[2]}@example.test && dotnet test --filter ForecastTests",
                    ["exit_code"] = 1,
                    ["aggregated_output"] = "1 failed: ForecastChartTests.RendersWeek"
                }
            }.ToJsonString() + "\n", Utf8);
            TrackFileHash(a2Log);
            File.WriteAllText(Path.Combine(AttemptsFolder, "results", "attempt-2.exit.json"), new JsonObject
            {
                ["attemptId"] = "attempt-2",
                ["exitCode"] = 1,
                ["provider"] = "codex",
                ["model"] = "gpt-6.1-sol",
                ["createdAt"] = LogWireNames.FormatUtc(NowUtc.AddMinutes(-17))
            }.ToJsonString(), Utf8);

            // Attempt 3 (6 min ago -> visible in 10m/30m/60m): retry passed with exit 0
            var a3Log = Path.Combine(AttemptsFolder, "logs", "attempt-3.log");
            File.WriteAllText(a3Log, new JsonObject
            {
                ["type"] = "item.completed",
                ["timestamp"] = LogWireNames.FormatUtc(NowUtc.AddMinutes(-6)),
                ["item"] = new JsonObject
                {
                    ["type"] = "command_execution",
                    ["command"] = "dotnet test native/Planwharf.Engine.Tests --configuration Release --filter \"FullyQualifiedName~LogsTests|FullyQualifiedName~LogRedactionTests\"",
                    ["exit_code"] = 0,
                    ["aggregated_output"] = "Passed! 20 passed, 0 failed"
                }
            }.ToJsonString() + "\n", Utf8);
            TrackFileHash(a3Log);
            File.WriteAllText(Path.Combine(AttemptsFolder, "results", "attempt-3.exit.json"), new JsonObject
            {
                ["attemptId"] = "attempt-3",
                ["exitCode"] = 0,
                ["provider"] = "codex",
                ["model"] = "gpt-6.1-sol",
                ["createdAt"] = LogWireNames.FormatUtc(NowUtc.AddMinutes(-5))
            }.ToJsonString(), Utf8);

            // Beta isolated attempt (3 min ago)
            var betaLog = Path.Combine(AttemptsFolder, "logs", "attempt-beta.log");
            File.WriteAllText(betaLog, new JsonObject
            {
                ["type"] = "item.completed",
                ["timestamp"] = LogWireNames.FormatUtc(NowUtc.AddMinutes(-3)),
                ["item"] = new JsonObject
                {
                    ["type"] = "command_execution",
                    ["command"] = $"echo {SeededSecrets[4]}",
                    ["exit_code"] = 0
                }
            }.ToJsonString() + "\n", Utf8);
            TrackFileHash(betaLog);

            File.WriteAllText(Path.Combine(AttemptsFolder, "attempts.json"), new JsonObject
            {
                ["nextId"] = 5,
                ["attempts"] = new JsonArray(
                    new JsonObject { ["id"] = "attempt-1", ["projectId"] = "alpha", ["megaTaskId"] = "MT-1", ["subTaskId"] = "MT-1-ST-01", ["modelId"] = "gpt-6.1-sol" },
                    new JsonObject { ["id"] = "attempt-2", ["projectId"] = "alpha", ["megaTaskId"] = "MT-1", ["subTaskId"] = "MT-1-ST-01", ["modelId"] = "gpt-6.1-sol" },
                    new JsonObject { ["id"] = "attempt-3", ["projectId"] = "alpha", ["megaTaskId"] = "MT-1", ["subTaskId"] = "MT-1-ST-01", ["modelId"] = "gpt-6.1-sol" },
                    new JsonObject { ["id"] = "attempt-beta", ["projectId"] = "beta", ["megaTaskId"] = "MT-B", ["subTaskId"] = "MT-B-ST-01", ["modelId"] = "gpt-6.1-sol" })
            }.ToJsonString(), Utf8);

            // Lead invocation + reported-only tool call receipt + asks
            File.WriteAllText(Path.Combine(AttemptsFolder, "invocations.jsonl"),
                new JsonObject
                {
                    ["id"] = "inv-alpha-1",
                    ["role"] = "orchestrator",
                    ["projectId"] = "alpha",
                    ["provider"] = "codex",
                    ["model"] = "gpt-6-astra",
                    ["endTime"] = LogWireNames.FormatUtc(NowUtc.AddMinutes(-12)),
                    ["status"] = "COMPLETE",
                    ["processExit"] = 0,
                    ["reason"] = "verify retry evidence"
                }.ToJsonString() + "\n" +
                new JsonObject
                {
                    ["id"] = "inv-beta-1",
                    ["role"] = "orchestrator",
                    ["projectId"] = "beta",
                    ["provider"] = "codex",
                    ["model"] = "gpt-6-astra",
                    ["endTime"] = LogWireNames.FormatUtc(NowUtc.AddMinutes(-11)),
                    ["status"] = "COMPLETE",
                    ["processExit"] = 0
                }.ToJsonString() + "\n",
                Utf8);

            File.WriteAllText(Path.Combine(AttemptsFolder, "logs", "lead.receipts.jsonl"),
                new JsonObject
                {
                    ["receivedAt"] = LogWireNames.FormatUtc(NowUtc.AddMinutes(-4)),
                    ["projectId"] = "alpha",
                    ["role"] = "orchestrator",
                    ["provider"] = "claude",
                    ["model"] = "claude-lead",
                    ["event"] = "lead-tool",
                    ["message"] = "Lead tool call: Bash",
                    ["command"] = "git diff --stat HEAD~1"
                }.ToJsonString() + "\n",
                Utf8);

            Orchestrator.Store["asks"] = new JsonArray(
                new JsonObject
                {
                    ["at"] = LogWireNames.FormatUtc(NowUtc.AddMinutes(-8)),
                    ["projectId"] = "alpha",
                    ["orchestratorId"] = "gpt-6-astra",
                    ["question"] = $"Check status Bearer {SeededSecrets[3]}"
                },
                new JsonObject
                {
                    ["at"] = LogWireNames.FormatUtc(NowUtc.AddMinutes(-7)),
                    ["projectId"] = "beta",
                    ["orchestratorId"] = "gpt-6-astra",
                    ["question"] = $"Beta question {SeededSecrets[4]}"
                });
        }

        void TrackFileHash(string path)
        {
            TrackedRawFiles.Add(path);
            TrackedHashes[path] = SHA256.HashData(File.ReadAllBytes(path));
        }

        public bool AllRawFilesUnchanged() =>
            TrackedRawFiles.All(path => SHA256.HashData(File.ReadAllBytes(path)).SequenceEqual(TrackedHashes[path]));

        public JsonNode CreateUiSnapshot()
        {
            var baseSnap = SampleState.Working().AsObject();
            baseSnap["projects"] = new JsonArray(
                new JsonObject
                {
                    ["id"] = "alpha",
                    ["name"] = "Weather Dashboard",
                    ["label"] = "Working",
                    ["status"] = "running",
                    ["folder"] = AlphaRepo,
                    ["goal"] = "Add a 7-day forecast page with charts and tests.",
                    ["megaTaskId"] = "MT-1",
                    ["megaTask"] = new JsonObject
                    {
                        ["id"] = "MT-1",
                        ["title"] = "Add a 7-day forecast page with charts and tests.",
                        ["status"] = "RUNNING",
                        ["approvedAt"] = LogWireNames.FormatUtc(NowUtc.AddMinutes(-20))
                    },
                    ["subTasks"] = new JsonArray(
                        new JsonObject { ["id"] = "MT-1-ST-01", ["title"] = "Build forecast charts and tests", ["status"] = "RUNNING", ["assignedModelId"] = "gpt-6.1-sol" })
                },
                new JsonObject
                {
                    ["id"] = "beta",
                    ["name"] = "Secret Billing Service",
                    ["label"] = "Ready",
                    ["status"] = "idle",
                    ["folder"] = BetaRepo,
                    ["goal"] = ""
                });
            baseSnap["models"] = new JsonArray(
                new JsonObject { ["id"] = "gpt-6.1-sol", ["label"] = "GPT-6.1 Sol", ["enabled"] = true, ["roles"] = new JsonObject { ["worker"] = true } },
                new JsonObject { ["id"] = "gpt-6-astra", ["label"] = "GPT-6 Astra", ["enabled"] = true, ["roles"] = new JsonObject { ["orchestrator"] = true } });
            baseSnap["orchestratorId"] = "gpt-6-astra";
            return baseSnap;
        }

        public Task<T> InWriteQueueAsync<T>(Func<Task<T>> work, CancellationToken ct = default)
        {
            if (_depth.Value > 0) return work();
            return RunQueued(work, ct);
        }

        async Task<T> RunQueued<T>(Func<Task<T>> work, CancellationToken ct)
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            _depth.Value = 1;
            try { return await work().ConfigureAwait(false); }
            finally { _depth.Value = 0; _gate.Release(); }
        }

        public EngineReply NotPorted(string method, string path) => new(501, "{\"error\":\"not ported\"}");

        public void Dispose()
        {
            _gate.Dispose();
            try { Directory.Delete(Root, recursive: true); } catch { }
        }
    }

    public sealed class RoutedTestConnection : IEngineConnection
    {
        readonly IsolatedNotebookWorld _world;
        readonly Func<string, Task<EngineReply>>? _logsInterceptor;

        public RoutedTestConnection(IsolatedNotebookWorld world, Func<string, Task<EngineReply>>? logsInterceptor = null)
        {
            _world = world;
            _logsInterceptor = logsInterceptor;
        }

        public List<(string Method, string Path)> Requests { get; } = [];

        public Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default) => Task.CompletedTask;

        public async Task<EngineReply> SendAsync(string method, string path, string? jsonBody, CancellationToken ct = default)
        {
            Requests.Add((method, path));
            if (path.StartsWith("/api/logs", StringComparison.Ordinal))
            {
                if (_logsInterceptor is not null)
                    return await _logsInterceptor(path).ConfigureAwait(false);
                return await EngineRoutes.DispatchAsync(new EngineRequest(method, path, jsonBody), _world, ct).ConfigureAwait(false);
            }
            if (path.StartsWith("/api/orchestrator", StringComparison.Ordinal))
                return new EngineReply(200, _world.CreateUiSnapshot().ToJsonString());
            return new EngineReply(200, "{}");
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
