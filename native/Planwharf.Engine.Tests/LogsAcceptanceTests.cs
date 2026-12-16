using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Engine.Tests;

public sealed class LogsAcceptanceTests : IDisposable
{
    static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
    static readonly DateTimeOffset BaseNowUtc = new(2026, 12, 16, 19, 0, 0, TimeSpan.Zero);
    readonly string _root;
    readonly string _dataDir;
    readonly string _attemptsDir;
    readonly string _alphaRepo;
    readonly string _betaRepo;

    public LogsAcceptanceTests()
    {
        var tempBase = ScenarioParityTests.RealRootForTests(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        _root = Path.Combine(tempBase, "pw-logs-accept-" + Guid.NewGuid().ToString("N"));
        _dataDir = Path.Combine(_root, "data");
        _attemptsDir = Path.Combine(_dataDir, ".attempts-plan");
        _alphaRepo = Path.Combine(_root, "alpha-repo");
        _betaRepo = Path.Combine(_root, "beta-repo");
        Directory.CreateDirectory(Path.Combine(_attemptsDir, "logs"));
        Directory.CreateDirectory(Path.Combine(_attemptsDir, "results"));
        Directory.CreateDirectory(_alphaRepo);
        Directory.CreateDirectory(_betaRepo);
    }

    public void Dispose()
    {
        ProviderAdapters.ResetBuiltIns();
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    NotebookPlan CreatePlan() => new([
        new NotebookProject("alpha", "Alpha App", _alphaRepo),
        new NotebookProject("beta", "Beta Isolated", _betaRepo)
    ]);

    static Process StartFakeCli(string scenarioPath)
    {
        var name = OperatingSystem.IsWindows() ? "Planwharf.FakeCli.exe" : "Planwharf.FakeCli";
        var exe = Path.Combine(AppContext.BaseDirectory, name);
        var psi = new ProcessStartInfo(exe)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Utf8,
            StandardErrorEncoding = Utf8
        };
        psi.Environment["PLANWHARF_FAKE_SCENARIO"] = scenarioPath;
        return Process.Start(psi)!;
    }

    [Theory]
    [InlineData(10)]
    [InlineData(30)]
    [InlineData(60)]
    public async Task Enforces_exact_time_boundaries_across_10_30_60_minutes_and_mixed_provenance(int rangeMinutes)
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("AcceptPlusTwo", TimeSpan.FromHours(2), "AcceptPlusTwo", "AcceptPlusTwo");
        var cutoff = BaseNowUtc - TimeSpan.FromMinutes(rangeMinutes);

        // Diary lines use local wall-clock (UTC+2) and CRLF to verify portable newline handling.
        var diaryPath = Path.Combine(_dataDir, "native-csharp.log");
        var diaryContent = string.Join("\r\n",
            $"{TimeZoneInfo.ConvertTime(cutoff.AddSeconds(-1), zone):yyyy-MM-dd HH:mm:ss.fff} Before cutoff diary",
            $"{TimeZoneInfo.ConvertTime(cutoff, zone):yyyy-MM-dd HH:mm:ss.fff} Exact cutoff diary",
            $"{TimeZoneInfo.ConvertTime(BaseNowUtc, zone):yyyy-MM-dd HH:mm:ss.fff} Exact now diary",
            $"{TimeZoneInfo.ConvertTime(BaseNowUtc.AddSeconds(1), zone):yyyy-MM-dd HH:mm:ss.fff} Future diary") + "\r\n";
        File.WriteAllText(diaryPath, diaryContent, Utf8);

        // Worker attempt with exact boundary ticks across SourceUtc and SourceOffset (+03:00), plus untimestamped line.
        var attemptLog = Path.Combine(_attemptsDir, "logs", "attempt-boundary.log");
        var lines = new[]
        {
            new JsonObject { ["type"] = "item.completed", ["timestamp"] = cutoff.AddTicks(-1).ToString("O"), ["item"] = new JsonObject { ["type"] = "command_execution", ["command"] = "echo before-tick", ["exit_code"] = 0 } }.ToJsonString(),
            new JsonObject { ["type"] = "item.completed", ["timestamp"] = cutoff.ToOffset(TimeSpan.FromHours(3)).ToString("O"), ["item"] = new JsonObject { ["type"] = "command_execution", ["command"] = "echo exact-cutoff-offset", ["exit_code"] = 0 } }.ToJsonString(),
            new JsonObject { ["type"] = "item.completed", ["timestamp"] = LogWireNames.FormatUtc(BaseNowUtc), ["item"] = new JsonObject { ["type"] = "command_execution", ["command"] = "echo exact-now-utc", ["exit_code"] = 0 } }.ToJsonString(),
            new JsonObject { ["type"] = "item.completed", ["timestamp"] = BaseNowUtc.AddTicks(1).ToString("O"), ["item"] = new JsonObject { ["type"] = "command_execution", ["command"] = "echo future-tick", ["exit_code"] = 0 } }.ToJsonString(),
            "historical line without any timestamp"
        };
        File.WriteAllText(attemptLog, string.Join("\r\n", lines) + "\r\n", Utf8);

        File.WriteAllText(Path.Combine(_attemptsDir, "attempts.json"), new JsonObject
        {
            ["nextId"] = 2,
            ["attempts"] = new JsonArray(new JsonObject
            {
                ["id"] = "attempt-boundary",
                ["projectId"] = "alpha",
                ["megaTaskId"] = "MT-1",
                ["subTaskId"] = "MT-1-ST-01"
            })
        }.ToJsonString(), Utf8);

        var orchestrator = Orchestrator.Create(new OrchestratorOptions
        {
            Dir = _attemptsDir,
            Phase2 = true,
            Now = () => LogWireNames.FormatUtc(BaseNowUtc),
            ReadPlan = _ => Task.FromResult(CreatePlan()),
            Attempts = AttemptEngine.Create(_attemptsDir)
        });

        var result = await orchestrator.ReadLogsAsync("alpha", rangeMinutes, null, BaseNowUtc, zone, _dataDir, _attemptsDir);

        Assert.Null(result.Error);
        Assert.Equal(cutoff, result.WindowStartUtc);
        Assert.Equal(BaseNowUtc, result.WindowEndUtc);
        Assert.Equal(1, result.UntimestampedCount);
        Assert.Equal(2, result.FutureExcludedCount); // future diary + future-tick

        Assert.Contains(result.Entries, e => e.Message.Contains("Exact cutoff diary", StringComparison.Ordinal));
        Assert.Contains(result.Entries, e => e.Message.Contains("Exact now diary", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Entries, e => e.Message.Contains("Before cutoff diary", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Entries, e => e.Message.Contains("Future diary", StringComparison.Ordinal));

        Assert.Contains(result.Entries, e => e.Command == "echo exact-cutoff-offset" && e.TimestampProvenance == TimestampProvenance.SourceOffset);
        Assert.Contains(result.Entries, e => e.Command == "echo exact-now-utc" && e.TimestampProvenance == TimestampProvenance.SourceUtc);
        Assert.DoesNotContain(result.Entries, e => e.Command == "echo before-tick");
        Assert.DoesNotContain(result.Entries, e => e.Command == "echo future-tick");
    }

    [Fact]
    public async Task Covers_retries_observed_vs_reported_vs_provider_exits_and_immutable_redaction()
    {
        var secrets = new[]
        {
            "sk-proj-diarysecret99999",
            "ghp_workerSecretToken123456",
            "hunter2-url-pass",
            "lead-bearer-secret-777",
            "beta-cross-project-secret"
        };

        var diaryPath = Path.Combine(_dataDir, "native-csharp.log");
        File.WriteAllText(diaryPath,
            $"2026-12-16 18:45:00.000 Engine boot token={secrets[0]}\n" +
            $"2026-12-16 18:46:00.000 Beta work at {_betaRepo} {secrets[4]}\n",
            Utf8);
        var diaryHashBefore = SHA256.HashData(File.ReadAllBytes(diaryPath));

        // Attempt 1 (failed command exit 127 + provider exit 1)
        var attempt1Log = Path.Combine(_attemptsDir, "logs", "attempt-1.log");
        File.WriteAllText(attempt1Log, new JsonObject
        {
            ["type"] = "item.completed",
            ["timestamp"] = "2026-12-16T18:47:00.000Z",
            ["item"] = new JsonObject
            {
                ["type"] = "command_execution",
                ["command"] = $"curl -H \"Authorization: Bearer {secrets[1]}\" https://ci:{secrets[2]}@example.test/run && missing-test-runner",
                ["exit_code"] = 127,
                ["aggregated_output"] = "sh: missing-test-runner: not found"
            }
        }.ToJsonString() + "\n", Utf8);
        var attempt1HashBefore = SHA256.HashData(File.ReadAllBytes(attempt1Log));
        File.WriteAllText(Path.Combine(_attemptsDir, "results", "attempt-1.exit.json"), new JsonObject
        {
            ["attemptId"] = "attempt-1",
            ["exitCode"] = 1,
            ["provider"] = "codex",
            ["model"] = "gpt-6.1-sol",
            ["createdAt"] = "2026-12-16T18:47:30.000Z"
        }.ToJsonString(), Utf8);

        // Attempt 2 (retry: reported tool_use only, provider exited 0 -> CommandExitCode must stay null)
        var attempt2Log = Path.Combine(_attemptsDir, "logs", "attempt-2.log");
        var claudeReported = new JsonObject
        {
            ["type"] = "assistant",
            ["timestamp"] = "2026-12-16T18:49:00.000Z",
            ["message"] = new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject
                {
                    ["type"] = "tool_use",
                    ["name"] = "Bash",
                    ["input"] = new JsonObject { ["command"] = "dotnet test --filter ReportedOnly" }
                })
            }
        }.ToJsonString();
        File.WriteAllText(attempt2Log, claudeReported + "\n", Utf8);
        File.WriteAllText(Path.Combine(_attemptsDir, "results", "attempt-2.exit.json"), new JsonObject
        {
            ["attemptId"] = "attempt-2",
            ["exitCode"] = 0,
            ["provider"] = "claude",
            ["model"] = "claude-sonnet",
            ["createdAt"] = "2026-12-16T18:49:20.000Z"
        }.ToJsonString(), Utf8);

        // Attempt 3 (retry: observed command exit 0)
        var attempt3Log = Path.Combine(_attemptsDir, "logs", "attempt-3.log");
        File.WriteAllText(attempt3Log, new JsonObject
        {
            ["type"] = "item.completed",
            ["timestamp"] = "2026-12-16T18:51:00.000Z",
            ["item"] = new JsonObject
            {
                ["type"] = "command_execution",
                ["command"] = "dotnet test --filter LogsAcceptanceTests",
                ["exit_code"] = 0,
                ["aggregated_output"] = "Passed!"
            }
        }.ToJsonString() + "\n", Utf8);

        // Cross-project beta attempt (must stay isolated)
        File.WriteAllText(Path.Combine(_attemptsDir, "logs", "attempt-beta.log"), new JsonObject
        {
            ["type"] = "item.completed",
            ["timestamp"] = "2026-12-16T18:52:00.000Z",
            ["item"] = new JsonObject { ["type"] = "command_execution", ["command"] = $"echo {secrets[4]}", ["exit_code"] = 0 }
        }.ToJsonString() + "\n", Utf8);

        File.WriteAllText(Path.Combine(_attemptsDir, "attempts.json"), new JsonObject
        {
            ["nextId"] = 5,
            ["attempts"] = new JsonArray(
                new JsonObject { ["id"] = "attempt-1", ["projectId"] = "alpha", ["megaTaskId"] = "MT-1", ["subTaskId"] = "MT-1-ST-01" },
                new JsonObject { ["id"] = "attempt-2", ["projectId"] = "alpha", ["megaTaskId"] = "MT-1", ["subTaskId"] = "MT-1-ST-01" },
                new JsonObject { ["id"] = "attempt-3", ["projectId"] = "alpha", ["megaTaskId"] = "MT-1", ["subTaskId"] = "MT-1-ST-01" },
                new JsonObject { ["id"] = "attempt-beta", ["projectId"] = "beta", ["megaTaskId"] = "MT-B", ["subTaskId"] = "MT-B-ST-01" })
        }.ToJsonString(), Utf8);

        // FakeCli Lead turn capturing a secret-bearing command without upstream timestamp
        var leadScenario = Path.Combine(_root, "lead-scenario.json");
        var leadToolLine = new JsonObject
        {
            ["type"] = "assistant",
            ["message"] = new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject
                {
                    ["type"] = "tool_use",
                    ["name"] = "Bash",
                    ["input"] = new JsonObject { ["command"] = $"git fetch --token {secrets[3]}" }
                })
            }
        }.ToJsonString();
        var leadDoneLine = new JsonObject
        {
            ["type"] = "result",
            ["subtype"] = "success",
            ["is_error"] = false,
            ["duration_ms"] = 85,
            ["result"] = "Lead review complete."
        }.ToJsonString();
        File.WriteAllText(leadScenario, new JsonArray(new JsonObject
        {
            ["stdout"] = new JsonArray(leadToolLine, leadDoneLine),
            ["exitCode"] = 0
        }).ToJsonString(), Utf8);

        var gate = new object();
        var leadTime = new DateTimeOffset(2026, 12, 16, 18, 55, 0, TimeSpan.Zero);
        var leadReply = await Runner.AskOrchestratorAsync(
            new JsonObject
            {
                ["projectId"] = "alpha",
                ["question"] = "Review retries",
                ["folder"] = _alphaRepo,
                ["model"] = new JsonObject { ["id"] = "claude-lead", ["provider"] = "claude", ["cli"] = "claude-lead" }
            },
            processRunner: _ => StartFakeCli(leadScenario),
            onLogEvent: rec => Orchestrator.AppendLeadReceiptRecord(_attemptsDir, rec, gate),
            utcNow: () => leadTime);
        Assert.Equal(0, leadReply.ProcessExit);

        var orchestrator = Orchestrator.Create(new OrchestratorOptions
        {
            Dir = _attemptsDir,
            Phase2 = true,
            Now = () => LogWireNames.FormatUtc(BaseNowUtc),
            ReadPlan = _ => Task.FromResult(CreatePlan()),
            Attempts = AttemptEngine.Create(_attemptsDir)
        });

        var result = await orchestrator.ReadLogsAsync("alpha", 30, null, BaseNowUtc, TimeZoneInfo.Utc, _dataDir, _attemptsDir);
        Assert.Null(result.Error);

        var jsonPayload = result.ToJsonString();
        var copiedText = Logs.FormatCopyText(result.Entries);
        foreach (var secret in secrets)
        {
            Assert.DoesNotContain(secret, jsonPayload, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, copiedText, StringComparison.Ordinal);
        }

        // Original raw evidence files must remain bit-for-bit untouched.
        Assert.Equal(diaryHashBefore, SHA256.HashData(File.ReadAllBytes(diaryPath)));
        Assert.Equal(attempt1HashBefore, SHA256.HashData(File.ReadAllBytes(attempt1Log)));

        var failedAttempt = Assert.Single(result.Entries, e => e.AttemptId == "attempt-1" && e.CommandExitCode == 127);
        Assert.Equal(CheckOutcomes.DidNotRun, failedAttempt.CheckOutcome);
        Assert.Equal(EvidenceProvenance.Observed, failedAttempt.EvidenceProvenance);

        var reportedAttempt = Assert.Single(result.Entries, e => e.AttemptId == "attempt-2" && e.Command == "dotnet test --filter ReportedOnly");
        Assert.Null(reportedAttempt.CommandExitCode);
        Assert.Equal(EvidenceProvenance.Reported, reportedAttempt.EvidenceProvenance);
        Assert.Contains("Command exit: not recorded (reported only)", copiedText, StringComparison.Ordinal);

        var reportedExit = Assert.Single(result.Entries, e => e.Id == "wrk-exit-attempt-2");
        Assert.Equal(0, reportedExit.ProviderExitCode);
        Assert.Null(reportedExit.CommandExitCode);

        var passedRetry = Assert.Single(result.Entries, e => e.AttemptId == "attempt-3" && e.CommandExitCode == 0);
        Assert.Equal(CheckOutcomes.Passed, passedRetry.CheckOutcome);

        Assert.Contains(result.Entries, e => e.Source == LogSourceKind.Lead && e.TimestampProvenance == TimestampProvenance.CapturedReceipt);
    }

    [Fact]
    public async Task Handles_empty_sources_missing_evidence_and_concurrent_appends_safely()
    {
        var orchestrator = Orchestrator.Create(new OrchestratorOptions
        {
            Dir = _attemptsDir,
            Phase2 = true,
            Now = () => LogWireNames.FormatUtc(BaseNowUtc),
            ReadPlan = _ => Task.FromResult(CreatePlan()),
            Attempts = AttemptEngine.Create(_attemptsDir)
        });

        // 1. Empty existing folders yield clean empty LogsResult without missing-source errors.
        var emptyResult = await orchestrator.ReadLogsAsync("alpha", 30, null, BaseNowUtc, TimeZoneInfo.Utc, _dataDir, _attemptsDir);
        Assert.Null(emptyResult.Error);
        Assert.Empty(emptyResult.Entries);
        Assert.Empty(emptyResult.MissingSources);

        // 2. Concurrent worker/lead appends while reading must never throw or leak secrets.
        var workerLog = Path.Combine(_attemptsDir, "logs", "attempt-concurrent.log");
        File.WriteAllText(Path.Combine(_attemptsDir, "attempts.json"), new JsonObject
        {
            ["nextId"] = 2,
            ["attempts"] = new JsonArray(new JsonObject { ["id"] = "attempt-concurrent", ["projectId"] = "alpha" })
        }.ToJsonString(), Utf8);

        var writeGate = new object();
        var writer = Task.Run(() =>
        {
            for (var i = 1; i <= 25; i++)
            {
                var line = new JsonObject
                {
                    ["type"] = "item.completed",
                    ["item"] = new JsonObject
                    {
                        ["type"] = "command_execution",
                        ["command"] = $"echo step-{i} --token conc-secret-{i}",
                        ["exit_code"] = 0
                    }
                }.ToJsonString();
                lock (writeGate)
                {
                    File.AppendAllText(workerLog, line + "\n", Utf8);
                    Runner.TryAppendWorkerLineReceipt(workerLog, i, "stdout", line, () => BaseNowUtc.AddSeconds(-30 + i));
                }

                Orchestrator.AppendLeadReceiptRecord(_attemptsDir, new JsonObject
                {
                    ["receivedAt"] = LogWireNames.FormatUtc(BaseNowUtc.AddSeconds(-30 + i)),
                    ["projectId"] = "alpha",
                    ["role"] = "orchestrator",
                    ["event"] = "lead-concurrent",
                    ["message"] = $"Lead beat {i} Bearer lead-conc-{i}"
                }, writeGate);
            }
        });

        for (var r = 0; r < 10; r++)
        {
            var snap = await orchestrator.ReadLogsAsync("alpha", 10, null, BaseNowUtc, TimeZoneInfo.Utc, _dataDir, _attemptsDir);
            Assert.Null(snap.Error);
            var text = Logs.FormatCopyText(snap.Entries);
            Assert.DoesNotContain("conc-secret-", text, StringComparison.Ordinal);
            Assert.DoesNotContain("lead-conc-", text, StringComparison.Ordinal);
        }

        await writer;
        var finalSnap = await orchestrator.ReadLogsAsync("alpha", 10, null, BaseNowUtc, TimeZoneInfo.Utc, _dataDir, _attemptsDir);
        Assert.Equal(25, finalSnap.Entries.Count(e => e.Source == LogSourceKind.Worker));
        Assert.Equal(25, finalSnap.Entries.Count(e => e.Source == LogSourceKind.Lead));

        // 3. Non-existent root directories on an uninitialized notebook return empty cleanly without false containment warnings.
        var missingRoot = Path.Combine(_root, "does-not-exist");
        var missingRootResult = await orchestrator.ReadLogsAsync("alpha", 30, null, BaseNowUtc, TimeZoneInfo.Utc, missingRoot, Path.Combine(missingRoot, ".attempts-plan"));
        Assert.Null(missingRootResult.Error);
        Assert.Empty(missingRootResult.Entries);
        Assert.Empty(missingRootResult.MissingSources);
    }
}
