using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Engine.Tests;

public sealed class LogsTests
{
    static readonly DateTimeOffset BaseNowUtc = new(2026, 12, 16, 18, 41, 21, TimeSpan.Zero);

    static LogEntry MakeEntry(
        string id,
        LogSourceKind source = LogSourceKind.Worker,
        DateTimeOffset? tsUtc = null,
        TimestampProvenance tsProv = TimestampProvenance.SourceUtc,
        string scope = "project",
        string? projectId = "planwharf",
        string message = "step log",
        string? command = null,
        int? commandExit = null,
        int? providerExit = null,
        string? checkOutcome = null,
        EvidenceProvenance evProv = EvidenceProvenance.Metadata,
        long sequence = 1,
        string? attemptId = "attempt-1",
        string? actor = null,
        string? output = null) =>
        new(
            Id: id,
            Source: source,
            Scope: scope,
            ProjectId: projectId,
            JobId: "task-1",
            MegaTaskId: "MT-1",
            SubTaskId: "MT-1-ST-01",
            AttemptId: attemptId,
            Actor: actor ?? source.ToString(),
            Provider: "codex",
            Model: "gpt-6.1-sol",
            TimestampUtc: tsUtc,
            TimestampRaw: tsUtc?.ToString("O", CultureInfo.InvariantCulture),
            TimestampProvenance: tsProv,
            Message: message,
            Command: command,
            CommandExitCode: commandExit,
            ProviderExitCode: providerExit,
            CheckOutcome: checkOutcome,
            EvidenceProvenance: evProv,
            Truncated: false,
            Sequence: sequence,
            Output: output);

    [Fact]
    public void Limits_match_shared_contract()
    {
        Assert.Equal(2 * 1024 * 1024, LogsLimits.MaxReadBytesPerFile);
        Assert.Equal(64 * 1024, LogsLimits.MaxLineBytes);
        Assert.Equal(4_096, LogsLimits.MaxMessageChars);
        Assert.Equal(8_192, LogsLimits.MaxCommandChars);
        Assert.Equal(2_048, LogsLimits.MaxOutputChars);
        Assert.Equal(500, LogsLimits.MaxEntriesReturned);
        Assert.Equal(512 * 1024, LogsLimits.MaxResponseBytes);
    }

    [Fact]
    public void Timestamp_parsing_tracks_provenance_and_never_invents_missing_times()
    {
        var (utc, utcProv) = Logs.ParseSourceTimestamp("2026-12-16T18:35:00.000Z");
        Assert.Equal(TimestampProvenance.SourceUtc, utcProv);
        Assert.Equal(new DateTimeOffset(2026, 12, 16, 18, 35, 0, TimeSpan.Zero), utc);

        var (offsetTs, offsetProv) = Logs.ParseSourceTimestamp("2026-12-16T20:35:00+02:00");
        Assert.Equal(TimestampProvenance.SourceOffset, offsetProv);
        Assert.Equal(utc, offsetTs);

        // Offset-less structured timestamps and malformed strings must stay Missing.
        foreach (var bad in new string?[] { null, "", "   ", "2026-12-16T18:35:00", "2026-12-16 18:35:00", "not-a-timestamp", "2026-13-45T00:00:00Z" })
        {
            var (missingTs, missingProv) = Logs.ParseSourceTimestamp(bad);
            Assert.Null(missingTs);
            Assert.Equal(TimestampProvenance.Missing, missingProv);
        }

        // Diary wall-clock timestamp uses injected TimeZoneInfo (with DST transition safety).
        var transitionStart = TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 29);
        var transitionEnd = TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 3, 0, 0), 10, 25);
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            new DateTime(2020, 1, 1), new DateTime(2030, 12, 31), TimeSpan.FromHours(1), transitionStart, transitionEnd);
        var zone = TimeZoneInfo.CreateCustomTimeZone("TestZone", TimeSpan.FromHours(1), "Test Standard", "Test Daylight", "Test Daylight", [rule]);

        var (diaryWinter, diaryProv) = Logs.ParseDiaryTimestamp("2026-12-16 19:35:00.250", zone);
        Assert.Equal(TimestampProvenance.DiaryLocal, diaryProv);
        Assert.Equal(new DateTimeOffset(2026, 12, 16, 18, 35, 0, 250, TimeSpan.Zero), diaryWinter);

        // Spring-forward invalid wall time (02:30 on 2026-03-29) must not throw.
        var (dstInvalid, dstProv) = Logs.ParseDiaryTimestamp("2026-03-29 02:30:00.000", zone);
        Assert.Equal(TimestampProvenance.DiaryLocal, dstProv);
        Assert.NotNull(dstInvalid);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(30)]
    [InlineData(60)]
    public void Time_window_boundaries_are_exact_for_10_30_and_60_minutes(int minutes)
    {
        var cutoff = BaseNowUtc - TimeSpan.FromMinutes(minutes);
        var entries = new[]
        {
            MakeEntry("before-tick", tsUtc: cutoff.AddTicks(-1)),
            MakeEntry("before-ms", tsUtc: cutoff.AddMilliseconds(-1)),
            MakeEntry("exact-cutoff", tsUtc: cutoff),
            MakeEntry("offset-cutoff", tsUtc: cutoff.ToOffset(TimeSpan.FromHours(2)), tsProv: TimestampProvenance.SourceOffset),
            MakeEntry("inside", tsUtc: BaseNowUtc.AddMinutes(-1)),
            MakeEntry("exact-now", tsUtc: BaseNowUtc),
            MakeEntry("future-tick", tsUtc: BaseNowUtc.AddTicks(1)),
            MakeEntry("future-ms", tsUtc: BaseNowUtc.AddMilliseconds(1)),
            MakeEntry("missing-ts", tsUtc: null, tsProv: TimestampProvenance.Missing)
        };

        var result = Logs.Query(new LogsQuery("planwharf", minutes, null, BaseNowUtc), entries, "Planwharf");

        Assert.Null(result.Error);
        Assert.Equal(cutoff, result.WindowStartUtc);
        Assert.Equal(BaseNowUtc, result.WindowEndUtc);
        Assert.Equal(["exact-cutoff", "offset-cutoff", "inside", "exact-now"], result.Entries.Select(e => e.Id));
        Assert.Equal(4, result.TotalMatched);
        Assert.Equal(1, result.UntimestampedCount);
        Assert.Equal(2, result.FutureExcludedCount);
        Assert.Contains("1 older record had no timestamp", Assert.Single(result.Warnings));
    }

    [Fact]
    public void Ordering_is_deterministic_and_isolates_projects_and_sources()
    {
        var ts = BaseNowUtc.AddMinutes(-5);
        var entries = new[]
        {
            MakeEntry("lead-1", source: LogSourceKind.Lead, tsUtc: ts, sequence: 1),
            MakeEntry("worker-b", source: LogSourceKind.Worker, tsUtc: ts, sequence: 2, attemptId: "attempt-b"),
            MakeEntry("worker-a2", source: LogSourceKind.Worker, tsUtc: ts, sequence: 2, attemptId: "attempt-a", idSuffix: null),
            MakeEntry("worker-a1", source: LogSourceKind.Worker, tsUtc: ts, sequence: 1, attemptId: "attempt-a"),
            MakeEntry("engine-wide", source: LogSourceKind.Engine, tsUtc: ts, scope: "engine", projectId: null, sequence: 9),
            MakeEntry("other-project", source: LogSourceKind.Worker, tsUtc: ts, projectId: "other-project", sequence: 1),
            MakeEntry("other-missing", source: LogSourceKind.Worker, tsUtc: null, tsProv: TimestampProvenance.Missing, projectId: "other-project"),
            MakeEntry("bad-engine-scope", source: LogSourceKind.Engine, tsUtc: ts, scope: "engine", projectId: "other-project")
        };

        var all = Logs.Query(new LogsQuery("planwharf", 10, null, BaseNowUtc), entries, "Planwharf");
        Assert.Equal(["engine-wide", "worker-a1", "worker-a2", "worker-b", "lead-1"], all.Entries.Select(e => e.Id));
        Assert.Equal(0, all.UntimestampedCount);

        var workersOnly = Logs.Query(new LogsQuery("planwharf", 10, LogSourceKind.Worker, BaseNowUtc), entries, "Planwharf");
        Assert.Equal(["worker-a1", "worker-a2", "worker-b"], workersOnly.Entries.Select(e => e.Id));
        Assert.Equal("worker", workersOnly.Source);
    }

    static LogEntry MakeEntry(
        string id,
        LogSourceKind source,
        DateTimeOffset tsUtc,
        long sequence,
        string attemptId,
        string? idSuffix) =>
        MakeEntry(id, source: source, tsUtc: tsUtc, sequence: sequence, attemptId: attemptId);

    [Fact]
    public void CheckOutcomes_classification_never_promotes_provider_exit_to_command_exit()
    {
        var passed = Logs.ClassifyCommand("dotnet test", observedCommandExitCode: 0, providerExitCode: 0);
        Assert.Equal(CheckOutcomes.Passed, passed.CheckOutcome);
        Assert.Equal(EvidenceProvenance.Observed, passed.EvidenceProvenance);
        Assert.Equal(0, passed.CommandExitCode);

        var missingTool = Logs.ClassifyCommand("missing-tool", observedCommandExitCode: 127);
        Assert.Equal(CheckOutcomes.DidNotRun, missingTool.CheckOutcome);
        Assert.Equal(EvidenceProvenance.Observed, missingTool.EvidenceProvenance);
        Assert.Equal(127, missingTool.CommandExitCode);

        var disguisedNotFound = Logs.ClassifyCommand("tool", observedCommandExitCode: 0, output: "sh: tool: not found");
        Assert.Equal(CheckOutcomes.DidNotRun, disguisedNotFound.CheckOutcome);
        Assert.Equal(EvidenceProvenance.Observed, disguisedNotFound.EvidenceProvenance);

        var reportedOnly = Logs.ClassifyCommand("dotnet test", observedCommandExitCode: null, providerExitCode: 0, reportedStatus: "PASSED");
        Assert.Equal(CheckOutcomes.Passed, reportedOnly.CheckOutcome);
        Assert.Equal(EvidenceProvenance.Reported, reportedOnly.EvidenceProvenance);
        Assert.Null(reportedOnly.CommandExitCode);
    }

    [Fact]
    public void Preserves_long_commands_redacts_secrets_and_enforces_entry_and_byte_bounds()
    {
        var longCommand = "dotnet test native/Planwharf.Engine.Tests --filter " + string.Join("|", Enumerable.Range(1, 150).Select(i => $"Suite{i}")) + " --token sk-secret12345678";
        Assert.True(longCommand.Length > 1000 && longCommand.Length < LogsLimits.MaxCommandChars);

        var original = new List<LogEntry>
        {
            MakeEntry(
                "cmd-1",
                tsUtc: BaseNowUtc.AddMinutes(-2),
                message: "Bearer fake-msg-secret <keep>",
                command: longCommand,
                commandExit: 1,
                providerExit: 0,
                checkOutcome: CheckOutcomes.Failed,
                evProv: EvidenceProvenance.Observed,
                actor: "Worker · Bearer actor-secret",
                output: "Authorization: Bearer out-secret")
        };

        var result = Logs.Query(new LogsQuery("planwharf", 10, null, BaseNowUtc), original, "Proj sk-proj-fake12345678");
        var entry = Assert.Single(result.Entries);

        // Input object and list remain untouched.
        Assert.Contains("sk-secret12345678", original[0].Command);
        Assert.Contains("fake-msg-secret", original[0].Message);

        Assert.DoesNotContain("sk-secret12345678", entry.Command);
        Assert.Contains("--filter Suite1|Suite2", entry.Command);
        Assert.Contains("<keep>", entry.Message);
        Assert.DoesNotContain("fake-msg-secret", entry.Message);
        Assert.DoesNotContain("actor-secret", entry.Actor);
        Assert.DoesNotContain("out-secret", entry.Output);
        Assert.DoesNotContain("sk-proj-fake12345678", result.ProjectName);

        // MaxEntriesReturned cap keeps newest entries in ascending order.
        var many = Enumerable.Range(1, 10)
            .Select(i => MakeEntry($"e-{i}", tsUtc: BaseNowUtc.AddSeconds(-20 + i), sequence: i))
            .ToList();
        var cappedEntries = Logs.Query(new LogsQuery("planwharf", 10, null, BaseNowUtc), many, maxEntries: 4);
        Assert.True(cappedEntries.Truncated);
        Assert.Equal(10, cappedEntries.TotalMatched);
        Assert.Equal(["e-7", "e-8", "e-9", "e-10"], cappedEntries.Entries.Select(e => e.Id));

        // A long range keeps what an hour's limit would cut (owner, 29 December 2026: up to 24 hours).
        var day = Enumerable.Range(1, 1200)
            .Select(i => MakeEntry($"d-{i}", tsUtc: BaseNowUtc.AddMinutes(-1200 + i), sequence: i))
            .ToList();
        var wholeDay = Logs.Query(new LogsQuery("planwharf", 1440, null, BaseNowUtc), day);
        Assert.Null(wholeDay.Error);
        Assert.False(wholeDay.Truncated);
        Assert.Equal(1200, wholeDay.Entries.Count);

        // MaxResponseBytes trims oldest entries until JSON payload fits.
        var byteCapped = Logs.Query(
            new LogsQuery("planwharf", 10, null, BaseNowUtc),
            many.Select(e => e with { Message = new string('m', 400) }),
            maxEntries: 10,
            maxResponseBytes: 2500);
        Assert.True(byteCapped.Truncated);
        Assert.True(byteCapped.Entries.Count < 10);
        Assert.True(Encoding.UTF8.GetByteCount(byteCapped.ToJsonString()) <= 2500);
        Assert.Equal("e-10", byteCapped.Entries[^1].Id);
    }

    [Fact]
    public void Copy_selection_and_formatting_preserve_chronological_order_and_redact_all_fields()
    {
        var e1 = MakeEntry("e1", source: LogSourceKind.Engine, scope: "engine", projectId: null, tsUtc: BaseNowUtc.AddMinutes(-8),
            message: "Started <engine> Bearer secret1", actor: "Engine");
        var e2 = MakeEntry("e2", source: LogSourceKind.Worker, tsUtc: BaseNowUtc.AddMinutes(-5),
            message: "Reported tool call", command: "dotnet test --token secret2", commandExit: null, providerExit: 0,
            evProv: EvidenceProvenance.Reported, actor: "Worker · GPT-6.1 Sol");
        var e3 = MakeEntry("e3", source: LogSourceKind.Lead, tsUtc: BaseNowUtc.AddMinutes(-1),
            message: "Observed failure", command: "npm test", commandExit: 1, providerExit: 0,
            checkOutcome: CheckOutcomes.Failed, evProv: EvidenceProvenance.Observed, actor: "Lead · GPT-6 Astra");

        var visible = new[] { e1, e2, e3 };

        // Empty selection copies all visible entries in chronological order.
        var allCopied = Logs.FormatCopyText(visible, Array.Empty<string>());
        Assert.Contains("[Engine-wide]", allCopied);
        Assert.Contains("Started <engine> Bearer [REDACTED]", allCopied);
        Assert.Contains("Command exit: not recorded (reported only)", allCopied);
        Assert.Contains("Provider exit: 0", allCopied);
        Assert.Contains("Command exit: 1", allCopied);
        Assert.DoesNotContain("secret1", allCopied);
        Assert.DoesNotContain("secret2", allCopied);
        Assert.DoesNotContain("&lt;", allCopied);

        // Non-empty selection copies only chosen entries in chronological order regardless of set order.
        var subset = Logs.SelectEntriesForCopy(visible, new[] { "e3", "e1" });
        Assert.Equal(["e1", "e3"], subset.Select(e => e.Id));
        var subsetText = Logs.FormatCopyText(visible, new[] { "e3", "e1" });
        Assert.Contains("Started <engine>", subsetText);
        Assert.Contains("Observed failure", subsetText);
        Assert.DoesNotContain("Reported tool call", subsetText);
    }

    [Fact]
    public void Json_round_trip_is_aot_compatible_and_handles_invalid_queries()
    {
        var entries = new[]
        {
            MakeEntry("e1", tsUtc: BaseNowUtc.AddMinutes(-2), command: "dotnet test", commandExit: 0,
                checkOutcome: CheckOutcomes.Passed, evProv: EvidenceProvenance.Observed)
        };
        var result = Logs.Query(new LogsQuery("planwharf", 30, null, BaseNowUtc), entries, "Planwharf");
        var json = result.ToJsonString();
        var parsedObj = JsonNode.Parse(json)!.AsObject();
        Assert.True(parsedObj["ok"]!.GetValue<bool>());

        var roundTripped = LogsResult.FromJsonObject(parsedObj);
        Assert.NotNull(roundTripped);
        Assert.Equal(result.ProjectId, roundTripped!.ProjectId);
        Assert.Equal(result.RangeMinutes, roundTripped.RangeMinutes);
        Assert.Equal(result.WindowStartUtc, roundTripped.WindowStartUtc);
        Assert.Equal(result.WindowEndUtc, roundTripped.WindowEndUtc);
        var rtEntry = Assert.Single(roundTripped.Entries);
        Assert.Equal("e1", rtEntry.Id);
        Assert.Equal(0, rtEntry.CommandExitCode);
        Assert.Equal(EvidenceProvenance.Observed, rtEntry.EvidenceProvenance);

        var badRange = Logs.Query(new LogsQuery("planwharf", 15, null, BaseNowUtc), entries);
        Assert.Equal("Invalid logs time range.", badRange.Error);
        var badProject = Logs.Query(new LogsQuery("", 30, null, BaseNowUtc), entries);
        Assert.Equal("Select an existing project.", badProject.Error);
    }
}
