using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Engine.Tests;

public sealed class LogsCaptureTests : IDisposable
{
    static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
    readonly string _tempRoot;
    readonly string _dataDir;
    readonly string _attemptsDir;

    public LogsCaptureTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "pw-logs-capture-" + Guid.NewGuid().ToString("N"));
        _dataDir = Path.Combine(_tempRoot, "data");
        _attemptsDir = Path.Combine(_dataDir, ".attempts-plan");
        Directory.CreateDirectory(Path.Combine(_attemptsDir, "logs"));
        Directory.CreateDirectory(Path.Combine(_attemptsDir, "results"));
    }

    public void Dispose()
    {
        ProviderAdapters.ResetBuiltIns();
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }

    [Fact]
    public void Worker_receipt_capture_preserves_upstream_timestamps_and_timestamps_unmarked_lines()
    {
        var logPath = Path.Combine(_attemptsDir, "logs", "attempt-10.log");
        var lineWithTs = new JsonObject
        {
            ["type"] = "item.completed",
            ["timestamp"] = "2026-12-16T18:20:00.000Z",
            ["item"] = new JsonObject { ["type"] = "command_execution", ["command"] = "dotnet build", ["exit_code"] = 0 }
        }.ToJsonString();
        var lineWithoutTs = new JsonObject
        {
            ["type"] = "item.completed",
            ["item"] = new JsonObject { ["type"] = "command_execution", ["command"] = "dotnet test --api-key secret987", ["exit_code"] = 1 }
        }.ToJsonString();

        File.WriteAllText(logPath, lineWithTs + "\n" + lineWithoutTs + "\n", Utf8);
        var t1 = new DateTimeOffset(2026, 12, 16, 18, 25, 0, TimeSpan.Zero);
        var t2 = new DateTimeOffset(2026, 12, 16, 18, 26, 0, TimeSpan.Zero);

        Assert.False(Runner.TryAppendWorkerLineReceipt(logPath, 1, "stdout", lineWithTs, () => t1));
        Assert.True(Runner.TryAppendWorkerLineReceipt(logPath, 2, "stdout", lineWithoutTs, () => t2));

        var receiptPath = LogsReader.ReceiptPathForLog(logPath);
        Assert.True(File.Exists(receiptPath));
        var receiptText = File.ReadAllText(receiptPath, Utf8);
        Assert.DoesNotContain("secret987", receiptText);

        File.WriteAllText(Path.Combine(_attemptsDir, "attempts.json"), new JsonObject
        {
            ["nextId"] = 2,
            ["attempts"] = new JsonArray(new JsonObject
            {
                ["id"] = "attempt-10",
                ["projectId"] = "alpha",
                ["megaTaskId"] = "MT-1",
                ["subTaskId"] = "MT-1-ST-01"
            })
        }.ToJsonString(), Utf8);

        var plan = new NotebookPlan([new NotebookProject("alpha", "Alpha", Path.Combine(_tempRoot, "alpha"))]);
        var res = LogsReader.Read(
            new LogsQuery("alpha", 30, LogSourceKind.Worker, new DateTimeOffset(2026, 12, 16, 18, 30, 0, TimeSpan.Zero)),
            new LogsSourceContext(_dataDir, _attemptsDir, plan, new JsonObject()));

        var first = Assert.Single(res.Entries, e => e.Command == "dotnet build");
        Assert.Equal(TimestampProvenance.SourceUtc, first.TimestampProvenance);
        Assert.Equal(new DateTimeOffset(2026, 12, 16, 18, 20, 0, TimeSpan.Zero), first.TimestampUtc);

        var second = Assert.Single(res.Entries, e => e.CommandExitCode == 1);
        Assert.Equal(TimestampProvenance.CapturedReceipt, second.TimestampProvenance);
        Assert.Equal(t2, second.TimestampUtc);
        Assert.DoesNotContain("secret987", second.Command);
    }

    [Fact]
    public async Task Runner_AskOrchestratorAsync_captures_redacted_lead_stream_receipts()
    {
        var repoDir = Path.Combine(_tempRoot, "alpha-repo");
        Directory.CreateDirectory(repoDir);
        var scenario = Path.Combine(_tempRoot, "lead-scenario.json");
        var claudeToolLine = new JsonObject
        {
            ["type"] = "assistant",
            ["message"] = new JsonObject
            {
                ["model"] = "claude-lead",
                ["content"] = new JsonArray(new JsonObject
                {
                    ["type"] = "tool_use",
                    ["name"] = "Bash",
                    ["input"] = new JsonObject { ["command"] = "curl -H \"Authorization: Bearer lead-secret-123\" https://example.com" }
                })
            }
        }.ToJsonString();
        var claudeResultLine = new JsonObject
        {
            ["type"] = "result",
            ["subtype"] = "success",
            ["is_error"] = false,
            ["duration_ms"] = 120,
            ["result"] = "Checked repository state."
        }.ToJsonString();
        File.WriteAllText(scenario, new JsonArray(new JsonObject
        {
            ["stdout"] = new JsonArray(claudeToolLine, claudeResultLine),
            ["exitCode"] = 0
        }).ToJsonString(), Utf8);

        var capturedAt = new DateTimeOffset(2026, 12, 16, 18, 38, 0, TimeSpan.Zero);
        var gate = new object();
        var info = new JsonObject
        {
            ["projectId"] = "alpha",
            ["question"] = "Check the repo",
            ["folder"] = repoDir,
            ["model"] = new JsonObject { ["id"] = "claude-lead", ["provider"] = "claude", ["cli"] = "claude-lead" }
        };

        var spoken = await Runner.AskOrchestratorAsync(
            info,
            processRunner: _ =>
            {
                var name = OperatingSystem.IsWindows() ? "Planwharf.FakeCli.exe" : "Planwharf.FakeCli";
                var psi = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, name))
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Utf8,
                    StandardErrorEncoding = Utf8
                };
                psi.Environment["PLANWHARF_FAKE_SCENARIO"] = scenario;
                return Process.Start(psi)!;
            },
            onLogEvent: record => Orchestrator.AppendLeadReceiptRecord(_attemptsDir, record, gate),
            utcNow: () => capturedAt);

        Assert.Equal(0, spoken.ProcessExit);
        var receiptFile = Path.Combine(_attemptsDir, "logs", "lead.receipts.jsonl");
        Assert.True(File.Exists(receiptFile));
        Assert.DoesNotContain("lead-secret-123", File.ReadAllText(receiptFile, Utf8));

        var plan = new NotebookPlan([new NotebookProject("alpha", "Alpha", repoDir)]);
        var read = LogsReader.Read(
            new LogsQuery("alpha", 30, LogSourceKind.Lead, capturedAt.AddMinutes(1)),
            new LogsSourceContext(_dataDir, _attemptsDir, plan, new JsonObject()));

        var toolEntry = Assert.Single(read.Entries, e => e.Command is not null);
        Assert.Equal(TimestampProvenance.CapturedReceipt, toolEntry.TimestampProvenance);
        Assert.Equal(EvidenceProvenance.Reported, toolEntry.EvidenceProvenance);
        Assert.Null(toolEntry.CommandExitCode);
        Assert.Contains("[REDACTED]", toolEntry.Command);
        Assert.DoesNotContain("lead-secret-123", toolEntry.Command);

        var resultEntry = Assert.Single(read.Entries, e => e.ProviderExitCode == 0);
        Assert.Equal(TimestampProvenance.CapturedReceipt, resultEntry.TimestampProvenance);
    }

    [Fact]
    public async Task Orchestrator_AskAsync_records_redacted_lead_turn_receipt_and_reads_logs()
    {
        var repoDir = Path.Combine(_tempRoot, "alpha-repo");
        Directory.CreateDirectory(repoDir);
        var now = new DateTimeOffset(2026, 12, 16, 18, 39, 0, TimeSpan.Zero);
        var plan = new NotebookPlan([
            new NotebookProject("alpha", "Alpha", repoDir),
            new NotebookProject("beta", "Beta", Path.Combine(_tempRoot, "beta-repo"))
        ]);

        var orchestrator = Orchestrator.Create(new OrchestratorOptions
        {
            Dir = _attemptsDir,
            Phase2 = true,
            Now = () => LogWireNames.FormatUtc(now),
            ReadPlan = _ => Task.FromResult(plan),
            Attempts = AttemptEngine.Create(_attemptsDir),
            Models = new JsonArray(new JsonObject
            {
                ["id"] = "gpt-6-astra",
                ["provider"] = "codex",
                ["cli"] = "gpt-6-astra",
                ["label"] = "GPT-6 Astra",
                ["enabled"] = true,
                ["available"] = true,
                ["roles"] = new JsonObject { ["orchestrator"] = true }
            }),
            AskModel = new FakeLeadAdapter()
        });
        orchestrator.Store["orchestratorId"] = "gpt-6-astra";

        var askReply = await orchestrator.AskAsync("Explain status with Bearer ask-secret-456", "alpha");
        Assert.True(askReply["ok"]!.GetValue<bool>());

        // invocations.jsonl remains metadata-only (no prompt/question/secret)
        var invText = File.ReadAllText(Path.Combine(_attemptsDir, "invocations.jsonl"), Utf8);
        Assert.DoesNotContain("ask-secret-456", invText);

        var logsAlpha = await orchestrator.ReadLogsAsync("alpha", 30, LogSourceKind.Lead, now.AddMinutes(1));
        Assert.Contains(logsAlpha.Entries, e => e.ProviderExitCode == 0 && e.Source == LogSourceKind.Lead);
        Assert.All(logsAlpha.Entries, e => Assert.DoesNotContain("ask-secret-456", e.Message));

        var logsBeta = await orchestrator.ReadLogsAsync("beta", 30, LogSourceKind.Lead, now.AddMinutes(1));
        Assert.Empty(logsBeta.Entries);
    }

    sealed class FakeLeadAdapter : OrchestratorLeadQuestions.ILeadModelAdapter
    {
        public ValueTask<OrchestratorLeadQuestions.LeadSpokenResponse> AskModelAsync(
            OrchestratorLeadQuestions.LeadAskInvocation invocation,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new OrchestratorLeadQuestions.LeadSpokenResponse(
                Answer: "All clear.",
                Thinking: "",
                Ms: 42,
                ProcessExit: 0));
    }
}
