using System.Text.Json.Nodes;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public class LogsViewTests
{
    static LogEntry MakeEntry(
        string id,
        LogSourceKind source = LogSourceKind.Worker,
        string scope = "project",
        string? projectId = "proj-1",
        string? actor = "Worker · GPT-6.1 Sol",
        DateTimeOffset? ts = null,
        TimestampProvenance tsProv = TimestampProvenance.SourceUtc,
        string message = "Step finished",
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
            Provider: "codex",
            Model: "gpt-6.1-sol",
            TimestampUtc: ts,
            TimestampRaw: ts?.ToString("O"),
            TimestampProvenance: tsProv,
            Message: message,
            Command: command,
            CommandExitCode: commandExit,
            ProviderExitCode: providerExit,
            CheckOutcome: checkOutcome,
            EvidenceProvenance: evProv,
            Truncated: false,
            Sequence: sequence);

    [Fact]
    public void NormalizeRange_and_NormalizeSource_default_safely()
    {
        Assert.Equal(10, LogsView.NormalizeRange(10));
        Assert.Equal(30, LogsView.NormalizeRange(30));
        Assert.Equal(60, LogsView.NormalizeRange(60));
        Assert.Equal(1440, LogsView.NormalizeRange(1440));
        Assert.Equal("Last 24 hours", LogsView.RangeText(1440));
        Assert.Equal("Last hour", LogsView.RangeText(60));
        Assert.Null(LogsView.ShownMessage(500));
        Assert.Contains("Copy takes all 501", LogsView.ShownMessage(501));
        Assert.Equal(30, LogsView.NormalizeRange(15));
        Assert.Equal(30, LogsView.NormalizeRange(-5));

        Assert.Equal("all", LogsView.NormalizeSource(null));
        Assert.Equal("all", LogsView.NormalizeSource("unknown"));
        Assert.Equal("engine", LogsView.NormalizeSource("ENGINE"));
        Assert.Equal("worker", LogsView.NormalizeSource("workers"));
        Assert.Equal("worker", LogsView.NormalizeSource("worker"));
        Assert.Equal("lead", LogsView.NormalizeSource("Lead"));
    }

    [Fact]
    public void ToRow_redacts_secrets_and_separates_command_and_provider_exits()
    {
        var ts = new DateTimeOffset(2026, 12, 16, 18, 35, 0, TimeSpan.Zero);
        var reported = MakeEntry(
            id: "rep-1",
            ts: ts,
            message: "Authorization: Bearer sk-proj-secret123456 failed",
            command: "curl -H \"x-api-key: mysecret\" https://alice:hunter2@example.com/api && dotnet test --filter \"FullyQualifiedName~LogsTests\"",
            commandExit: 99, // Must be dropped by NormalizeEntry when EvidenceProvenance is Reported.
            providerExit: 0,
            evProv: EvidenceProvenance.Reported);

        var row = LogsView.ToRow(reported, TimeZoneInfo.Utc);
        Assert.DoesNotContain("sk-proj-secret123456", row.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("mysecret", row.Command!, StringComparison.Ordinal);
        Assert.DoesNotContain("alice:hunter2", row.Command!, StringComparison.Ordinal);
        Assert.Contains("dotnet test --filter \"FullyQualifiedName~LogsTests\"", row.Command!, StringComparison.Ordinal);
        Assert.Equal("Command exit: not recorded (reported only)", row.CommandExitText);
        Assert.Equal("Provider exit: 0", row.ProviderExitText);
        Assert.True(row.IsReportedOnly);
        Assert.False(row.IsCommandFailure);

        var failed = MakeEntry(
            id: "obs-127",
            ts: ts,
            message: "Tests did not run",
            command: "dotnet test",
            commandExit: 127,
            checkOutcome: CheckOutcomes.DidNotRun,
            evProv: EvidenceProvenance.Observed);
        var failedRow = LogsView.ToRow(failed, TimeZoneInfo.Utc);
        Assert.Equal("Command exit: 127", failedRow.CommandExitText);
        Assert.True(failedRow.IsCommandFailure);
        Assert.False(failedRow.IsCommandSuccess);

        var engineWide = MakeEntry(
            id: "eng-1",
            source: LogSourceKind.Engine,
            scope: "engine",
            projectId: null,
            actor: "Engine",
            ts: null,
            tsProv: TimestampProvenance.Missing,
            evProv: EvidenceProvenance.Metadata);
        var engineRow = LogsView.ToRow(engineWide, TimeZoneInfo.Utc);
        Assert.True(engineRow.IsEngineWide);
        Assert.Equal("Timestamp unavailable", engineRow.TimestampText);
    }

    [Fact]
    public void BuildState_handles_loading_empty_notices_truncation_and_safe_errors()
    {
        var loading = LogsView.BuildState("proj-1", 30, "all", null, loading: true, error: null);
        Assert.True(loading.Loading);
        Assert.False(loading.CanCopy);

        var emptyAll = new LogsResult("proj-1", "Demo", 10, "all", DateTimeOffset.UtcNow.AddMinutes(-10), DateTimeOffset.UtcNow, [], 0, false, 0, 0, 0, [], []);
        var emptyAllState = LogsView.BuildState("proj-1", 10, "all", emptyAll, loading: false, error: null);
        Assert.Equal("No log entries in the selected range.", emptyAllState.EmptyMessage);
        Assert.False(emptyAllState.CanCopy);

        var emptyFiltered = emptyAll with { Source = "worker" };
        var emptyFilteredState = LogsView.BuildState("proj-1", 10, "worker", emptyFiltered, loading: false, error: null);
        Assert.Equal("No log entries match this filter.", emptyFilteredState.EmptyMessage);

        var truncatedEntries = new[] { MakeEntry("e1", ts: DateTimeOffset.UtcNow) };
        var withWarnings = new LogsResult(
            "proj-1", "Demo", 60, "all", DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow,
            truncatedEntries, TotalMatched: 750, Truncated: true, UntimestampedCount: 3, FutureExcludedCount: 1, MalformedCount: 0,
            MissingSources: ["Engine diary"], Warnings: []);
        var noticeState = LogsView.BuildState("proj-1", 60, "all", withWarnings, loading: false, error: null);
        Assert.True(noticeState.CanCopy);
        Assert.Equal("Showing the newest 1 of 750 matching entries.", noticeState.TruncatedMessage);
        Assert.Contains(noticeState.Notices, n => n.Contains("Unavailable log sources: Engine diary", StringComparison.Ordinal));
        Assert.Contains(noticeState.Notices, n => n.Contains("3 older records had no timestamp", StringComparison.Ordinal));

        var ex = new InvalidOperationException("Read failed at /home/alice/secret/native-csharp.log with token sk-proj-abc123456\n   at Stack.Trace()");
        var safeMsg = LogsView.SafeErrorMessage(ex);
        Assert.DoesNotContain("/home/alice", safeMsg, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-proj-abc123456", safeMsg, StringComparison.Ordinal);
        Assert.DoesNotContain("Stack.Trace", safeMsg, StringComparison.Ordinal);
        Assert.Contains("[path]", safeMsg, StringComparison.Ordinal);

        var otherProjectResult = new LogsResult(
            "proj-other", "Other", 30, "all", DateTimeOffset.UtcNow.AddMinutes(-30), DateTimeOffset.UtcNow,
            [MakeEntry("other-1", projectId: "proj-other", ts: DateTimeOffset.UtcNow, message: "Other project secret")],
            TotalMatched: 1, Truncated: false, UntimestampedCount: 0, FutureExcludedCount: 0, MalformedCount: 0,
            MissingSources: ["Other missing"], Warnings: ["Other warning"], Error: "Other error");
        var mismatchedState = LogsView.BuildState("proj-1", 30, "all", otherProjectResult, loading: false, error: null);
        Assert.Empty(mismatchedState.Entries);
        Assert.Empty(mismatchedState.Notices);
        Assert.Null(mismatchedState.Error);
        Assert.False(mismatchedState.CanCopy);
    }

    [Fact]
    public void BuildCopyPayload_respects_empty_and_non_empty_selection_and_redacts()
    {
        var baseTime = new DateTimeOffset(2026, 12, 16, 18, 0, 0, TimeSpan.Zero);
        var rows = new[]
        {
            LogsView.ToRow(MakeEntry("e1", LogSourceKind.Engine, actor: "Engine", ts: baseTime.AddMinutes(1), message: "Started"), TimeZoneInfo.Utc),
            LogsView.ToRow(MakeEntry("e2", LogSourceKind.Worker, ts: baseTime.AddMinutes(2), message: "token=secret_value_12345", command: "echo <ok>", commandExit: 0), TimeZoneInfo.Utc),
            LogsView.ToRow(MakeEntry("e3", LogSourceKind.Lead, actor: "Lead · GPT-6 Astra", ts: baseTime.AddMinutes(3), message: "Verified"), TimeZoneInfo.Utc),
        };

        var allText = LogsView.BuildCopyPayload(rows, Array.Empty<string>(), out var allCount, out var allSelected);
        Assert.Equal(3, allCount);
        Assert.False(allSelected);
        Assert.Contains("Started", allText, StringComparison.Ordinal);
        Assert.Contains("echo <ok>", allText, StringComparison.Ordinal);
        Assert.Contains("Verified", allText, StringComparison.Ordinal);
        Assert.DoesNotContain("secret_value_12345", allText, StringComparison.Ordinal);
        Assert.Equal("Copy (3)", LogsView.CopyButtonLabel(3, 0));
        Assert.Equal("Copied 3 log entries.", LogsView.CopyFeedbackMessage(true, 3, false));

        var partialText = LogsView.BuildCopyPayload(rows, ["e3", "e1", "stale-id"], out var partialCount, out var partialSelected);
        Assert.Equal(2, partialCount);
        Assert.True(partialSelected);
        Assert.Contains("Started", partialText, StringComparison.Ordinal);
        Assert.DoesNotContain("echo <ok>", partialText, StringComparison.Ordinal);
        Assert.Contains("Verified", partialText, StringComparison.Ordinal);
        Assert.True(partialText.IndexOf("Started", StringComparison.Ordinal) < partialText.IndexOf("Verified", StringComparison.Ordinal));
        Assert.Equal("Copy selected (2)", LogsView.CopyButtonLabel(3, 2));
        Assert.Equal("Copied 2 selected log entries.", LogsView.CopyFeedbackMessage(true, 2, true));
        Assert.Equal("Could not copy logs to the clipboard.", LogsView.CopyFeedbackMessage(false, 2, true));
    }

    [Fact]
    public void Copied_logs_start_with_the_project_they_belong_to()
    {
        // Owner, 18 December 2026: pasted logs did not say which project they came from.
        var row = LogsView.ToRow(MakeEntry("e1", LogSourceKind.Engine, actor: "Engine",
            ts: new DateTimeOffset(2026, 12, 18, 14, 53, 26, TimeSpan.Zero), message: "NOTE: Project autonomy stopped: CHECKS_UNMET"), TimeZoneInfo.Utc);

        var text = LogsView.BuildCopyPayload([row], Array.Empty<string>(), out _, out _, "AI_COMPANION_3D");

        Assert.StartsWith("Project: AI_COMPANION_3D\n\n[2026-12-18 14:53:26 UTC]", text, StringComparison.Ordinal);
    }

    // Owner's Nakama, 31 December 2026: everything stood still, and the copied log did not say why.
    [Fact]
    public void Copied_logs_say_how_the_project_stands_now()
    {
        var row = LogsView.ToRow(MakeEntry("e1", LogSourceKind.Engine, actor: "Engine", ts: new DateTimeOffset(2026, 12, 31, 17, 0, 0, TimeSpan.Zero), message: "Quiet"), TimeZoneInfo.Utc);
        var work = new WorkView("Keep the checks", "RUNNING", 0, 1, [new WorkStep("s1", "Build", "Gemini", "blocked", "g", "Keep status checks")], [])
            { Waiting = "The local model is busy.", NextAction = "Finish the blocked step" };
        var project = new ProjectView("p", "Nakama", "Stopped", [new ChatMessage(false, "Lead", "One step\nis blocked.", default)], work, CrewAction.Resume, "Resume", "Press Resume.", null, "m");

        var text = LogsView.BuildCopyPayload([row], Array.Empty<string>(), out _, out _, "Nakama", LogsView.ProjectState(project, "v0.2.412"));

        Assert.StartsWith("Project: Nakama\nPlanwharf v0.2.412\nNow: Stopped\nButton: Resume\nHint: Press Resume.\nWork: Keep the checks (RUNNING, 0/1)\n"
            + "Next: Finish the blocked step\nWaiting: The local model is busy.\n- blocked: Keep status checks (Build, Gemini)\nLast message: Lead: One step is blocked.\n\n[2026-12-31 17:00:00 UTC]", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PlanwharfApi_LogsAsync_encodes_query_parses_result_and_redacts_errors()
    {
        var now = new DateTimeOffset(2026, 12, 16, 18, 30, 0, TimeSpan.Zero);
        var expected = new LogsResult(
            "proj 1",
            "Project One",
            10,
            "worker",
            now.AddMinutes(-10),
            now,
            [MakeEntry("w1", projectId: "proj 1", ts: now.AddMinutes(-2), message: "Passed", command: "dotnet test", commandExit: 0)],
            TotalMatched: 1,
            Truncated: false,
            UntimestampedCount: 0,
            FutureExcludedCount: 0,
            MalformedCount: 0,
            MissingSources: [],
            Warnings: []);

        var conn = new FakeLogsConnection(_ => new EngineReply(200, expected.ToJsonString()));
        var api = new PlanwharfApi(conn);
        var result = await api.LogsAsync("proj 1", 10, "worker");

        Assert.Equal(("GET", "/api/logs?projectId=proj%201&minutes=10&source=worker"), conn.Requests.Single());
        Assert.Equal("proj 1", result.ProjectId);
        Assert.Single(result.Entries);
        Assert.Equal("w1", result.Entries[0].Id);

        var errConn = new FakeLogsConnection(_ => new EngineReply(400, new JsonObject
        {
            ["ok"] = false,
            ["error"] = "Invalid token=supersecret123"
        }.ToJsonString()));
        var errApi = new PlanwharfApi(errConn);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => errApi.LogsAsync("proj 1", 30, "all"));
        Assert.DoesNotContain("supersecret123", ex.Message, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", ex.Message, StringComparison.Ordinal);
    }

    sealed class FakeLogsConnection : IEngineConnection
    {
        readonly Func<string, EngineReply> handler;
        public List<(string Method, string Path)> Requests { get; } = [];

        public FakeLogsConnection(Func<string, EngineReply> handler) => this.handler = handler;
        public Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default) => Task.CompletedTask;

        public Task<EngineReply> SendAsync(string method, string path, string? jsonBody, CancellationToken ct = default)
        {
            Requests.Add((method, path));
            return Task.FromResult(handler(path));
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
