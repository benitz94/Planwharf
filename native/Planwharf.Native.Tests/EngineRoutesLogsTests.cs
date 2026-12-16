using System.Text;
using System.Text.Json.Nodes;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public sealed class EngineRoutesLogsTests : IDisposable
{
    static readonly DateTimeOffset BaseNowUtc = new(2026, 12, 16, 18, 41, 21, TimeSpan.Zero);
    static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
    readonly string _tempRoot;
    readonly World _world;

    public EngineRoutesLogsTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "pw-route-logs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
        _world = new World(_tempRoot, BaseNowUtc);
    }

    public void Dispose()
    {
        _world.Dispose();
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }

    [Fact]
    public void AddLogsRoutes_is_registered_in_EngineRoutes()
    {
        Assert.True(EngineRoutes.Table.ContainsKey("GET /api/logs"));
    }

    [Fact]
    public async Task Rejects_invalid_query_parameters_missing_or_unknown_projects()
    {
        var missingProj = await EngineRoutes.DispatchAsync(new EngineRequest("GET", "/api/logs", null), _world);
        Assert.Equal(400, missingProj.StatusCode);
        Assert.Contains("Select an existing project.", missingProj.Body);

        var unknownProj = await EngineRoutes.DispatchAsync(new EngineRequest("GET", "/api/logs?projectId=nope", null), _world);
        Assert.Equal(400, unknownProj.StatusCode);
        Assert.Contains("Project not found.", unknownProj.Body);

        var badMinutes = await EngineRoutes.DispatchAsync(new EngineRequest("GET", "/api/logs?projectId=alpha&minutes=15", null), _world);
        Assert.Equal(400, badMinutes.StatusCode);
        Assert.Contains("Invalid logs time range.", badMinutes.Body);

        var emptyMinutes = await EngineRoutes.DispatchAsync(new EngineRequest("GET", "/api/logs?projectId=alpha&minutes=", null), _world);
        Assert.Equal(400, emptyMinutes.StatusCode);
        Assert.Contains("Invalid logs time range.", emptyMinutes.Body);

        var badSource = await EngineRoutes.DispatchAsync(new EngineRequest("GET", "/api/logs?projectId=alpha&source=kernel", null), _world);
        Assert.Equal(400, badSource.StatusCode);
        Assert.Contains("Invalid logs source filter.", badSource.Body);

        var extraParam = await EngineRoutes.DispatchAsync(new EngineRequest("GET", "/api/logs?projectId=alpha&path=/etc/passwd", null), _world);
        Assert.Equal(400, extraParam.StatusCode);
        Assert.Contains("Invalid logs query fields.", extraParam.Body);
    }

    [Fact]
    public async Task Returns_redacted_bounded_logs_across_engine_worker_and_lead_with_isolation()
    {
        // Engine diary
        var zone = TimeZoneInfo.CreateCustomTimeZone("PlusTwo", TimeSpan.FromHours(2), "PlusTwo", "PlusTwo");
        _world.LocalZone = zone;
        File.WriteAllText(
            Path.Combine(_world.DataFolder, "native-csharp.log"),
            "2026-12-16 20:35:00.000 Engine ready Bearer abcdef123456\n" +
            "2026-12-16 20:36:00.000 Beta only line\n",
            Utf8);

        // Worker stream + exit
        var attemptLog = Path.Combine(_world.AttemptsFolder, "logs", "attempt-1.log");
        Directory.CreateDirectory(Path.GetDirectoryName(attemptLog)!);
        File.WriteAllText(
            attemptLog,
            new JsonObject
            {
                ["type"] = "item.completed",
                ["timestamp"] = "2026-12-16T18:34:00.000Z",
                ["item"] = new JsonObject
                {
                    ["type"] = "command_execution",
                    ["command"] = "dotnet test --token sk-secret99999999",
                    ["exit_code"] = 1,
                    ["aggregated_output"] = "1 failed"
                }
            }.ToJsonString() + "\n",
            Utf8);
        var exitPath = Path.Combine(_world.AttemptsFolder, "results", "attempt-1.exit.json");
        Directory.CreateDirectory(Path.GetDirectoryName(exitPath)!);
        File.WriteAllText(exitPath, new JsonObject
        {
            ["attemptId"] = "attempt-1",
            ["exitCode"] = 1,
            ["provider"] = "codex",
            ["model"] = "gpt-6.1-sol",
            ["createdAt"] = "2026-12-16T18:34:30.000Z"
        }.ToJsonString(), Utf8);

        // Beta attempt must never leak
        var betaLog = Path.Combine(_world.AttemptsFolder, "logs", "attempt-beta.log");
        File.WriteAllText(betaLog, new JsonObject
        {
            ["type"] = "item.completed",
            ["timestamp"] = "2026-12-16T18:34:10.000Z",
            ["item"] = new JsonObject { ["type"] = "command_execution", ["command"] = "echo beta-only", ["exit_code"] = 0 }
        }.ToJsonString() + "\n", Utf8);

        File.WriteAllText(Path.Combine(_world.AttemptsFolder, "attempts.json"), new JsonObject
        {
            ["nextId"] = 3,
            ["attempts"] = new JsonArray(
                new JsonObject { ["id"] = "attempt-1", ["projectId"] = "alpha", ["megaTaskId"] = "MT-1", ["subTaskId"] = "MT-1-ST-01", ["modelId"] = "gpt-6.1-sol" },
                new JsonObject { ["id"] = "attempt-beta", ["projectId"] = "beta", ["megaTaskId"] = "MT-B", ["subTaskId"] = "MT-B-ST-01", ["modelId"] = "gpt-6.1-sol" })
        }.ToJsonString(), Utf8);

        // Lead invocation
        File.WriteAllText(Path.Combine(_world.AttemptsFolder, "invocations.jsonl"), new JsonObject
        {
            ["id"] = "inv-alpha",
            ["role"] = "orchestrator",
            ["projectId"] = "alpha",
            ["provider"] = "codex",
            ["model"] = "gpt-6-astra",
            ["endTime"] = "2026-12-16T18:35:30.000Z",
            ["status"] = "COMPLETE",
            ["processExit"] = 0
        }.ToJsonString() + "\n", Utf8);

        // All sources default 30m
        var reply = await EngineRoutes.DispatchAsync(
            new EngineRequest("GET", "/api/logs?projectId=alpha", null),
            _world);
        Assert.Equal(200, reply.StatusCode);
        Assert.DoesNotContain("abcdef123456", reply.Body);
        Assert.DoesNotContain("sk-secret99999999", reply.Body);
        Assert.DoesNotContain("Beta", reply.Body, StringComparison.OrdinalIgnoreCase);

        var parsed = LogsResult.FromJsonObject(JsonNode.Parse(reply.Body)?.AsObject());
        Assert.NotNull(parsed);
        Assert.Equal("alpha", parsed!.ProjectId);
        Assert.Equal(30, parsed.RangeMinutes);
        Assert.Equal("all", parsed.Source);
        Assert.Contains(parsed.Entries, e => e.Source == LogSourceKind.Engine && e.Scope == "engine");
        Assert.Contains(parsed.Entries, e => e.Source == LogSourceKind.Worker && e.CommandExitCode == 1);
        Assert.Contains(parsed.Entries, e => e.Source == LogSourceKind.Worker && e.ProviderExitCode == 1 && e.CommandExitCode is null);
        Assert.Contains(parsed.Entries, e => e.Source == LogSourceKind.Lead && e.ProviderExitCode == 0);

        // Filtered by source=worker and minutes=10
        var workerOnly = await EngineRoutes.DispatchAsync(
            new EngineRequest("GET", "/api/logs?projectId=alpha&minutes=10&source=worker", null),
            _world);
        Assert.Equal(200, workerOnly.StatusCode);
        var workerParsed = LogsResult.FromJsonObject(JsonNode.Parse(workerOnly.Body)?.AsObject());
        Assert.NotNull(workerParsed);
        Assert.Equal(10, workerParsed!.RangeMinutes);
        Assert.Equal("worker", workerParsed.Source);
        Assert.All(workerParsed.Entries, e => Assert.Equal(LogSourceKind.Worker, e.Source));
    }

    [Fact]
    public async Task CSharpEngineConnection_LaunchWorker_captures_receipt_timestamps_for_worker_streams()
    {
        var logPath = Path.Combine(_world.AttemptsFolder, "logs", "attempt-live.log");
        var resultPath = Path.Combine(_world.AttemptsFolder, "results", "attempt-live.txt");
        var structuredPath = Path.Combine(_world.AttemptsFolder, "results", "attempt-live.json");
        var exitPath = Path.Combine(_world.AttemptsFolder, "results", "attempt-live.exit.json");
        var repoDir = Path.Combine(_tempRoot, "alpha-repo");
        Directory.CreateDirectory(repoDir);

        var lineNoTs = new JsonObject
        {
            ["type"] = "item.completed",
            ["item"] = new JsonObject
            {
                ["type"] = "command_execution",
                ["command"] = "dotnet test --password live-secret",
                ["exit_code"] = 0,
                ["aggregated_output"] = "1 passed"
            }
        }.ToJsonString();

        var fixedReceiptUtc = new DateTimeOffset(2026, 12, 16, 18, 40, 0, TimeSpan.Zero);
        var info = new JsonObject
        {
            ["folder"] = repoDir,
            ["linkedFolder"] = repoDir,
            ["projectId"] = "alpha",
            ["megaTaskId"] = "MT-1",
            ["subTaskId"] = "MT-1-ST-01",
            ["attemptId"] = "attempt-live",
            ["resultPath"] = resultPath,
            ["structuredResultPath"] = structuredPath,
            ["exitPath"] = exitPath,
            ["logPath"] = logPath,
            ["worker"] = new JsonObject { ["id"] = "gpt-6.1-sol", ["provider"] = "codex", ["cli"] = "gpt-6.1-sol", ["label"] = "GPT-6.1 Sol" },
            ["job"] = new JsonObject { ["title"] = "Live worker", ["detail"] = "Run test" }
        };

        // Use FakeCli process printing a line without timestamp
        var scenario = Path.Combine(_tempRoot, "worker-scenario.json");
        File.WriteAllText(scenario, new JsonArray(new JsonObject
        {
            ["stdout"] = new JsonArray(lineNoTs)
        }).ToJsonString(), Utf8);

        var launched = CSharpEngineConnection.LaunchWorker(info, start =>
        {
            var name = OperatingSystem.IsWindows() ? "Planwharf.FakeCli.exe" : "Planwharf.FakeCli";
            var fake = new System.Diagnostics.ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "job60-fake", name))
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Utf8,
                StandardErrorEncoding = Utf8
            };
            fake.Environment["PLANWHARF_FAKE_SCENARIO"] = scenario;
            var proc = System.Diagnostics.Process.Start(fake)!;
            proc.StandardInput.Close();
            return proc;
        }, () => fixedReceiptUtc);

        Assert.True(launched["pid"]!.GetValue<int>() > 0);
        // Wait briefly for the async pipe drain to flush to disk
        var receiptPath = LogsReader.ReceiptPathForLog(logPath);
        for (var i = 0; i < 60 && (!File.Exists(receiptPath) || File.ReadAllText(logPath, Utf8).Length == 0); i++)
            await Task.Delay(50);

        Assert.True(File.Exists(logPath));
        Assert.True(File.Exists(receiptPath));
        Assert.DoesNotContain("live-secret", File.ReadAllText(receiptPath, Utf8));

        File.WriteAllText(Path.Combine(_world.AttemptsFolder, "attempts.json"), new JsonObject
        {
            ["nextId"] = 2,
            ["attempts"] = new JsonArray(new JsonObject
            {
                ["id"] = "attempt-live",
                ["projectId"] = "alpha",
                ["megaTaskId"] = "MT-1",
                ["subTaskId"] = "MT-1-ST-01",
                ["modelId"] = "gpt-6.1-sol"
            })
        }.ToJsonString(), Utf8);

        var reply = await EngineRoutes.DispatchAsync(
            new EngineRequest("GET", "/api/logs?projectId=alpha&source=worker", null),
            _world);
        Assert.Equal(200, reply.StatusCode);
        Assert.DoesNotContain("live-secret", reply.Body);
        var parsed = LogsResult.FromJsonObject(JsonNode.Parse(reply.Body)?.AsObject());
        Assert.NotNull(parsed);
        var entry = Assert.Single(parsed!.Entries, e => e.AttemptId == "attempt-live" && e.CommandExitCode == 0);
        Assert.Equal(TimestampProvenance.CapturedReceipt, entry.TimestampProvenance);
        Assert.Equal(fixedReceiptUtc, entry.TimestampUtc);
    }

    [Fact]
    public async Task CSharpEngineConnection_SendAsync_serves_GET_api_logs_and_rejects_bad_ranges()
    {
        var connRoot = Path.Combine(_tempRoot, "conn-data");
        var repoDir = Path.Combine(_tempRoot, "conn-repo");
        Directory.CreateDirectory(connRoot);
        Directory.CreateDirectory(repoDir);

        var notebook = new JsonObject
        {
            ["schema"] = 2,
            ["projects"] = new JsonArray(new JsonObject
            {
                ["schema"] = 1,
                ["project"] = new JsonObject { ["id"] = "alpha", ["name"] = "Alpha", ["folder"] = repoDir },
                ["revisions"] = new JsonArray(new JsonObject
                {
                    ["id"] = 1,
                    ["mode"] = "manual",
                    ["title"] = "Initial",
                    ["createdAt"] = "2026-12-16T18:00:00.000Z",
                    ["direction"] = "Initial",
                    ["state"] = "open",
                    ["closed"] = new JsonArray(),
                    ["open"] = new JsonArray()
                }),
                ["tasks"] = new JsonArray()
            })
        };
        File.WriteAllText(Path.Combine(connRoot, "plan.json"), notebook.ToJsonString(), Utf8);

        await using var conn = new CSharpEngineConnection(connRoot)
        {
            MonitorIntervalMs = 0,
            RefreshModelsOverride = false,
            DiscoverModels = _ => Task.FromResult(new JsonObject { ["ok"] = true, ["models"] = new JsonArray() })
        };
        await conn.StartAsync("0.0.0-test", TimeSpan.FromSeconds(10));

        var okReply = await conn.SendAsync("GET", "/api/logs?projectId=alpha&minutes=60&source=engine", null);
        Assert.Equal(200, okReply.StatusCode);
        var parsed = LogsResult.FromJsonObject(JsonNode.Parse(okReply.Body)?.AsObject());
        Assert.NotNull(parsed);
        Assert.Equal("alpha", parsed!.ProjectId);
        Assert.Equal(60, parsed.RangeMinutes);
        Assert.Equal("engine", parsed.Source);
        Assert.Contains(parsed.Entries, e => e.Source == LogSourceKind.Engine && e.Scope == "engine");

        var badReply = await conn.SendAsync("GET", "/api/logs?projectId=alpha&minutes=999", null);
        Assert.Equal(400, badReply.StatusCode);
        Assert.Contains("Invalid logs time range.", badReply.Body);
    }

    sealed class World : IEngineServices, IDisposable
    {
        readonly SemaphoreSlim _gate = new(1, 1);
        readonly AsyncLocal<int> _depth = new();
        readonly NotebookPlan _plan;
        readonly DateTimeOffset _nowUtc;

        public string DataFolder { get; }
        public string PlanFile { get; }
        public string AttemptsFolder { get; }
        public Orchestrator Orchestrator { get; }
        public Func<string> Now { get; }
        public TimeZoneInfo LocalZone { get; set; } = TimeZoneInfo.Local;
        public ProviderModels.IProviderModelsInstance? ProviderModels => null;

        public World(string root, DateTimeOffset nowUtc)
        {
            _nowUtc = nowUtc;
            Now = () => LogWireNames.FormatUtc(_nowUtc);
            DataFolder = Path.Combine(root, "data");
            AttemptsFolder = Path.Combine(DataFolder, ".attempts-plan");
            PlanFile = Path.Combine(DataFolder, "plan.json");
            Directory.CreateDirectory(AttemptsFolder);

            var alphaDir = Path.Combine(root, "alpha-repo");
            var betaDir = Path.Combine(root, "beta-repo");
            Directory.CreateDirectory(alphaDir);
            Directory.CreateDirectory(betaDir);

            _plan = new NotebookPlan([
                new NotebookProject("alpha", "Alpha", alphaDir),
                new NotebookProject("beta", "Beta", betaDir)
            ]);

            static JsonObject MakeProjectJson(string id, string name, string folder) => new()
            {
                ["schema"] = 1,
                ["project"] = new JsonObject { ["id"] = id, ["name"] = name, ["folder"] = folder },
                ["revisions"] = new JsonArray(new JsonObject
                {
                    ["id"] = 1,
                    ["mode"] = "manual",
                    ["title"] = "Initial",
                    ["createdAt"] = "2026-12-16T18:00:00.000Z",
                    ["direction"] = "Initial",
                    ["state"] = "open",
                    ["closed"] = new JsonArray(),
                    ["open"] = new JsonArray()
                }),
                ["tasks"] = new JsonArray()
            };

            var notebook = new JsonObject
            {
                ["schema"] = 2,
                ["projects"] = new JsonArray(
                    MakeProjectJson("alpha", "Alpha", alphaDir),
                    MakeProjectJson("beta", "Beta", betaDir))
            };
            File.WriteAllText(PlanFile, notebook.ToJsonString());

            Orchestrator = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = AttemptsFolder,
                Phase2 = true,
                SessionId = "session-logs",
                Now = Now,
                ReadPlan = _ => Task.FromResult(_plan),
                Attempts = AttemptEngine.Create(AttemptsFolder),
                Models = new JsonArray(new JsonObject
                {
                    ["id"] = "gpt-6.1-sol",
                    ["provider"] = "codex",
                    ["cli"] = "gpt-6.1-sol",
                    ["label"] = "GPT-6.1 Sol",
                    ["enabled"] = true,
                    ["available"] = true,
                    ["roles"] = new JsonObject { ["orchestrator"] = true, ["worker"] = true }
                })
            });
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
        public void Dispose() => _gate.Dispose();
    }
}
