// Tests for StepOutcomes.cs.
using System.Text.Json.Nodes;
using Xunit;

namespace Planwharf.Engine.Tests;

public class StepOutcomesTests : IDisposable
{
    private readonly string _testDir;

    public StepOutcomesTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "pw_outcomes_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_testDir))
                Directory.Delete(_testDir, true);
        }
        catch { }
    }

    [Fact]
    public void StripPathsAndCode_RemovesFileExtensionsCodeBlocksAndBraces()
    {
        var raw = "Check file D:\\test\\file.cs and `{ key: val }` in ```code block```";
        var stripped = StepOutcomes.StripPathsAndCode(raw);
        Assert.DoesNotContain("D:\\test\\file.cs", stripped);
        Assert.DoesNotContain("code block", stripped);
    }

    [Fact]
    public void ResolveModelMeta_ExtractsCompanyAndTierClasses()
    {
        var meta1 = StepOutcomes.ResolveModelMeta(new JsonObject { ["id"] = "claude-3-5-sonnet", ["provider"] = "claude" });
        Assert.Equal("claude", meta1.Company);
        Assert.Equal("mid", meta1.Class);

        var meta2 = StepOutcomes.ResolveModelMeta(new JsonObject { ["id"] = "claude-3-opus", ["provider"] = "claude" });
        Assert.Equal("flagship", meta2.Class);
    }

    [Fact]
    public void AppendStepOutcome_AtomicAppendWithRetriesUnderConcurrency()
    {
        var record = new JsonObject
        {
            ["model"] = "claude-sonnet",
            ["role"] = "Build",
            ["accepted"] = true,
            ["fixed"] = 0
        };

        var res = StepOutcomes.AppendStepOutcome(_testDir, record);
        Assert.NotNull(res);

        var outcomes = StepOutcomes.ReadStepOutcomes(_testDir);
        Assert.Single(outcomes);
        Assert.Equal("claude-sonnet", outcomes[0]["model"]?.GetValue<string>());
    }

    [Fact]
    public void ReadStepOutcomes_CorruptedLines_SkipsInvalidAndLoadsValid()
    {
        var file = StepOutcomes.OutcomesFile(_testDir);
        File.WriteAllText(file, "corrupt json line\n{\"model\":\"gpt-4\",\"role\":\"Build\"}\n");

        var outcomes = StepOutcomes.ReadStepOutcomes(_testDir);
        Assert.Single(outcomes);
        Assert.Equal("gpt-4", outcomes[0]["model"]?.GetValue<string>());
    }

    [Fact]
    public void OutcomesSummary_AggregatesTotalsSuccessRatesAndDurationAverages()
    {
        var records = new List<JsonObject>
        {
            new JsonObject { ["model"] = "m1", ["accepted"] = true, ["fixed"] = 0 },
            new JsonObject { ["model"] = "m1", ["accepted"] = false, ["fixed"] = 1, ["fixedByVerify"] = true },
            new JsonObject { ["model"] = "m2", ["accepted"] = true, ["fixed"] = 0 }
        };

        var summary = StepOutcomes.OutcomesSummary(records);
        Assert.Equal(2, summary.Count);
        var m1 = summary.First(s => s["model"]?.GetValue<string>() == "m1");
        Assert.Equal(2, m1["steps"]?.GetValue<int>());
        Assert.Equal(1, m1["accepted"]?.GetValue<int>());
        Assert.Equal(1, m1["fixed"]?.GetValue<int>());

        var text = StepOutcomes.SummaryText(m1);
        Assert.Equal("2 steps \u00b7 1 accepted as they were \u00b7 1 fixed by Verify", text);
    }

    [Fact]
    public async Task AppendStepOutcome_ConcurrentAppends_PreservesAllRecordsWithoutCorruption()
    {
        var tasks = new List<Task>();
        for (int i = 0; i < 5; i++)
        {
            int idx = i;
            tasks.Add(Task.Run(() =>
            {
                var record = new JsonObject
                {
                    ["model"] = $"model-{idx}",
                    ["role"] = "Build",
                    ["accepted"] = true,
                    ["fixed"] = 0
                };
                StepOutcomes.AppendStepOutcome(_testDir, record);
            }));
        }

        await Task.WhenAll(tasks);

        var outcomes = StepOutcomes.ReadStepOutcomes(_testDir);
        Assert.Equal(5, outcomes.Count);
    }

    [Fact]
    public void OutcomesSummary_EmptyList_ReturnsEmpty()
    {
        var summary = StepOutcomes.OutcomesSummary(new List<JsonObject>());
        Assert.Empty(summary);
    }

    [Fact]
    public void StripPathsAndCode_NullOrEmpty_ReturnsOriginal()
    {
        Assert.Null(StepOutcomes.StripPathsAndCode(null));
        Assert.Equal("", StepOutcomes.StripPathsAndCode(""));
    }

    private static JsonObject Report() => new()
    {
        ["model"] = "codex:gpt-6.1-sol",
        ["tests"] = new JsonArray(
            new JsonObject { ["command"] = "dotnet test", ["status"] = "PASSED" },
            new JsonObject { ["command"] = "dotnet build", ["status"] = "PASSED" })
    };

    private static JsonObject Command(string command = "dotnet test", int? exit = null,
        string status = "PASSED", string? attempt = "attempt-1") => new()
    {
        ["command"] = command, ["exitCode"] = exit, ["status"] = status,
        ["provenance"] = CheckOutcomes.Observed, ["attemptId"] = attempt
    };

    [Fact]
    public void StepOutcomeRecord_CheckCountsRemainSeparateFromWorkerReports()
    {
        var source = Report();
        var checks = CheckOutcomes.Aggregate([Command(exit: 0), Command("dotnet build", 127)]);
        var sourceBefore = source.ToJsonString();
        var checksBefore = checks.ToJsonString();

        var record = StepOutcomes.StepOutcomeRecord(source, checks)!;

        Assert.Equal(2, record["testsReported"]!.GetValue<int>());
        Assert.Equal(2, record["testsPassed"]!.GetValue<int>());
        Assert.Equal(2, record["tests"]!["reported"]!.GetValue<int>());
        Assert.Equal(2, record["tests"]!["passed"]!.GetValue<int>());
        Assert.Equal(2, record["testsObserved"]!.GetValue<int>());
        Assert.Equal(1, record["observedPassed"]!.GetValue<int>());
        Assert.Equal(1, record["observedDidNotRun"]!.GetValue<int>());
        Assert.Equal(CheckOutcomes.DidNotRun, record["effectiveOutcome"]!.GetValue<string>());
        Assert.Equal(sourceBefore, source.ToJsonString());
        Assert.Equal(checksBefore, checks.ToJsonString());
    }

    [Theory]
    [InlineData("NOT_RUN", CheckOutcomes.DidNotRun)]
    [InlineData("command not found", CheckOutcomes.DidNotRun)]
    [InlineData("not executed", CheckOutcomes.DidNotRun)]
    [InlineData("timed out", CheckOutcomes.TimedOut)]
    public void StepOutcomeRecord_NegativeEvidenceOutranksReportedPassed(string signal, string expected)
    {
        var evidence = Command(exit: 0);
        evidence["output"] = "COMPLETE. PASSED. " + signal;
        var record = StepOutcomes.StepOutcomeRecord(Report(), CheckOutcomes.Aggregate([evidence]))!;

        Assert.Equal(2, record["testsPassed"]!.GetValue<int>());
        Assert.Equal(0, record["observedPassed"]!.GetValue<int>());
        Assert.Equal(expected, record["effectiveOutcome"]!.GetValue<string>());
    }

    [Fact]
    public void StepOutcomeRecord_ReportedOnlyContradictionCannotBecomeObservedPass()
    {
        var contradiction = Command(status: "NOT_RUN");
        contradiction["provenance"] = CheckOutcomes.Reported;
        var checks = CheckOutcomes.Aggregate([Command(exit: 0), contradiction]);
        var record = StepOutcomes.StepOutcomeRecord(Report(), checks)!;

        Assert.Equal(2, record["testsPassed"]!.GetValue<int>());
        Assert.Equal(0, record["testsObserved"]!.GetValue<int>());
        Assert.Equal(0, record["observedPassed"]!.GetValue<int>());
        Assert.Equal(CheckOutcomes.DidNotRun, record["effectiveOutcome"]!.GetValue<string>());
    }

    [Fact]
    public void StepOutcomeRecord_MissingCommandExitNeverUsesProviderExitOrWorkerPassed()
    {
        var evidence = Command();
        evidence["providerExitCode"] = 0;
        var source = Report();
        source["observedExecutions"] = new JsonArray(evidence);
        var record = StepOutcomes.StepOutcomeRecord(source)!;

        Assert.Equal(2, record["testsReported"]!.GetValue<int>());
        Assert.Equal(0, record["testsObserved"]!.GetValue<int>());
        Assert.Equal(0, record["observedPassed"]!.GetValue<int>());
        Assert.Equal(CheckOutcomes.Unknown, record["effectiveOutcome"]!.GetValue<string>());
        Assert.Equal(CheckOutcomes.Reported, record["checkOutcomes"]!["entries"]![0]!["provenance"]!.GetValue<string>());
    }

    [Fact]
    public void StepOutcomeRecord_AllObservedStateCountersAreRecomputed()
    {
        var timeout = Command("timeout");
        timeout["timedOut"] = true;
        var record = StepOutcomes.StepOutcomeRecord(Report(), CheckOutcomes.Aggregate([
            Command("pass", 0), Command("fail", 1), Command("missing", 127), timeout,
            Command("skip", status: "SKIPPED"), Command("unknown", status: "COMPLETE")]))!;

        Assert.Equal(4, record["testsObserved"]!.GetValue<int>());
        Assert.Equal(1, record["observedPassed"]!.GetValue<int>());
        Assert.Equal(1, record["observedFailed"]!.GetValue<int>());
        Assert.Equal(1, record["observedDidNotRun"]!.GetValue<int>());
        Assert.Equal(1, record["observedTimedOut"]!.GetValue<int>());
        Assert.Equal(0, record["observedSkipped"]!.GetValue<int>());
        Assert.Equal(0, record["observedUnknown"]!.GetValue<int>());
    }

    [Fact]
    public void AppendStepOutcome_ReloadRecomputesCountsAndPreservesRetryHistory()
    {
        var first = Command(exit: 127);
        first["logPath"] = Path.Combine(_testDir, "attempt-1.log");
        first["output"] = "original evidence" + Environment.NewLine;
        var failed = StepOutcomes.StepOutcomeRecord(Report(), CheckOutcomes.Aggregate([first]))!;
        Assert.NotNull(StepOutcomes.AppendStepOutcome(_testDir, failed));
        var restoredFailure = Assert.Single(StepOutcomes.ReadStepOutcomes(_testDir));
        Assert.Equal(CheckOutcomes.DidNotRun, restoredFailure["effectiveOutcome"]!.GetValue<string>());
        Assert.Equal(0, restoredFailure["observedPassed"]!.GetValue<int>());

        var evidence = restoredFailure["checkOutcomes"]!["entries"]!.AsArray().OfType<JsonObject>().ToList();
        evidence.Add(Command(exit: 0, attempt: "attempt-2"));
        var checks = CheckOutcomes.Aggregate(evidence);
        var record = StepOutcomes.StepOutcomeRecord(Report(), checks)!;
        var appended = StepOutcomes.AppendStepOutcome(_testDir, record)!;
        var rows = StepOutcomes.ReadStepOutcomes(_testDir);
        Assert.Equal(2, rows.Count);
        Assert.Equal(failed.ToJsonString(), rows[0].ToJsonString());
        var reloaded = rows[1];

        Assert.Equal(appended.ToJsonString(), reloaded.ToJsonString());
        Assert.Equal(1, reloaded["testsObserved"]!.GetValue<int>());
        Assert.Equal(1, reloaded["observedPassed"]!.GetValue<int>());
        Assert.Equal(0, reloaded["observedDidNotRun"]!.GetValue<int>());
        Assert.Equal(CheckOutcomes.Passed, reloaded["effectiveOutcome"]!.GetValue<string>());
        Assert.Equal(2, reloaded["checkOutcomes"]!["entries"]!.AsArray().Count);
        Assert.Equal(first["logPath"]!.GetValue<string>(),
            reloaded["checkOutcomes"]!["entries"]![0]!["rawEvidence"]!["logPath"]!.GetValue<string>());
        Assert.Equal(first["output"]!.GetValue<string>(),
            reloaded["checkOutcomes"]!["entries"]![0]!["rawEvidence"]!["output"]!.GetValue<string>());

        reloaded["observedPassed"] = 100;
        reloaded["testsObserved"] = 100;
        reloaded["effectiveOutcome"] = CheckOutcomes.Failed;
        reloaded["checkOutcomes"]!["observed"]!["passed"] = 100;
        reloaded["checkOutcomes"]!["entries"]![0]!["outcome"] = CheckOutcomes.Passed;
        File.WriteAllText(StepOutcomes.OutcomesFile(_testDir), reloaded.ToJsonString() + Environment.NewLine);
        var recomputed = Assert.Single(StepOutcomes.ReadStepOutcomes(_testDir));
        Assert.Equal(appended.ToJsonString(), recomputed.ToJsonString());
        Assert.Equal(recomputed.ToJsonString(), StepOutcomes.StepOutcomeRecord(recomputed)!.ToJsonString());
    }

    [Fact]
    public void AppendStepOutcome_LegacyPassedReportsRoundTripWithoutObservedFields()
    {
        var legacy = StepOutcomes.StepOutcomeRecord(Report())!;
        Assert.False(legacy.ContainsKey("testsObserved"));
        Assert.False(legacy.ContainsKey("observedPassed"));
        Assert.False(legacy.ContainsKey("effectiveOutcome"));
        var appended = StepOutcomes.AppendStepOutcome(_testDir, legacy)!;
        var reloaded = Assert.Single(StepOutcomes.ReadStepOutcomes(_testDir));
        Assert.Equal(legacy.ToJsonString(), appended.ToJsonString());
        Assert.Equal(legacy.ToJsonString(), reloaded.ToJsonString());

        var explicitChecks = StepOutcomes.StepOutcomeRecord(reloaded, null)!;
        Assert.Equal(2, explicitChecks["testsPassed"]!.GetValue<int>());
        Assert.Equal(0, explicitChecks["testsObserved"]!.GetValue<int>());
        Assert.Equal(0, explicitChecks["observedPassed"]!.GetValue<int>());
        Assert.Equal(CheckOutcomes.Unknown, explicitChecks["effectiveOutcome"]!.GetValue<string>());
    }

    [Fact]
    public void ReadStepOutcomes_CountsWithoutEvidenceCannotFabricateObservedPasses()
    {
        var source = Report();
        source["testsObserved"] = 5;
        source["observedPassed"] = 5;
        source["effectiveOutcome"] = CheckOutcomes.Passed;
        File.WriteAllText(StepOutcomes.OutcomesFile(_testDir), source.ToJsonString() + Environment.NewLine);
        var record = Assert.Single(StepOutcomes.ReadStepOutcomes(_testDir));
        Assert.Equal(2, record["testsPassed"]!.GetValue<int>());
        Assert.Equal(0, record["observedPassed"]!.GetValue<int>());
        Assert.Equal(0, record["testsObserved"]!.GetValue<int>());
        Assert.Equal(CheckOutcomes.Unknown, record["effectiveOutcome"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(0, CheckOutcomes.Passed, 1, 0, 0)]
    [InlineData(1, CheckOutcomes.Failed, 0, 1, 0)]
    [InlineData(127, CheckOutcomes.DidNotRun, 0, 0, 1)]
    public void AppendStepOutcome_ObservedExecutionInputsRoundTrip(int exit, string outcome,
        int passed, int failed, int didNotRun)
    {
        var input = Report();
        input["observedExecutions"] = new JsonArray(Command(exit: exit));
        var appended = StepOutcomes.AppendStepOutcome(_testDir, input)!;
        var restored = Assert.Single(StepOutcomes.ReadStepOutcomes(_testDir));

        Assert.Equal(appended.ToJsonString(), restored.ToJsonString());
        Assert.Equal(2, restored["testsPassed"]!.GetValue<int>());
        Assert.Equal(1, restored["testsObserved"]!.GetValue<int>());
        Assert.Equal(passed, restored["observedPassed"]!.GetValue<int>());
        Assert.Equal(failed, restored["observedFailed"]!.GetValue<int>());
        Assert.Equal(didNotRun, restored["observedDidNotRun"]!.GetValue<int>());
        Assert.Equal(outcome, restored["effectiveOutcome"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("first", "first", null)]
    [InlineData(null, null, 0)]
    [InlineData("first", "second", null)]
    public void StepOutcomeRecord_UnidentifiedOrReportedRetryCannotClearFailure(
        string? firstAttempt, string? nextAttempt, int? retryExit)
    {
        var checks = CheckOutcomes.Aggregate([
            Command(exit: 127, attempt: firstAttempt), Command(exit: retryExit, attempt: nextAttempt)]);
        var appended = StepOutcomes.AppendStepOutcome(_testDir, StepOutcomes.StepOutcomeRecord(Report(), checks)!)!;
        var restored = Assert.Single(StepOutcomes.ReadStepOutcomes(_testDir));

        Assert.Equal(appended.ToJsonString(), restored.ToJsonString());
        Assert.Equal(0, restored["observedPassed"]!.GetValue<int>());
        Assert.Equal(CheckOutcomes.DidNotRun, restored["effectiveOutcome"]!.GetValue<string>());
        Assert.Equal(2, restored["checkOutcomes"]!["entries"]!.AsArray().Count);
    }

    [Fact]
    public void StepOutcomeRecord_MissingOrMalformedRetainedEvidenceRemainsUnknown()
    {
        var source = Report();
        source["observedPassed"] = 4;
        Assert.Equal(0, StepOutcomes.StepOutcomeRecord(source)!["observedPassed"]!.GetValue<int>());

        source["checkOutcomes"] = new JsonObject
        {
            ["outcome"] = CheckOutcomes.Passed, ["testsObserved"] = 4,
            ["observed"] = new JsonObject { ["passed"] = 4 }
        };
        var missing = StepOutcomes.StepOutcomeRecord(source)!;
        Assert.Equal(0, missing["testsObserved"]!.GetValue<int>());
        Assert.Equal(CheckOutcomes.Unknown, missing["effectiveOutcome"]!.GetValue<string>());

        source["checkOutcomes"] = CheckOutcomes.Aggregate([Command(exit: 0)]);
        source["checkOutcomes"]!["entries"]!.AsArray().Add((JsonNode?)null);
        var malformed = StepOutcomes.StepOutcomeRecord(source)!;
        Assert.Equal(1, malformed["observedPassed"]!.GetValue<int>());
        Assert.Equal(CheckOutcomes.Unknown, malformed["effectiveOutcome"]!.GetValue<string>());
        Assert.Equal(2, malformed["checkOutcomes"]!["entries"]!.AsArray().Count);
    }
}
