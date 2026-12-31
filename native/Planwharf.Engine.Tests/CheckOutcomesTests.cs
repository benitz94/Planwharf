using System.Text.Json.Nodes;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Engine.Tests;

public class CheckOutcomesTests
{
    static JsonObject Evidence(string command = "dotnet test", int? exit = null, string provenance = "observed",
        string status = "PASSED", string? attempt = null) => new()
    {
        ["command"] = command, ["exitCode"] = exit, ["provenance"] = provenance,
        ["status"] = status, ["attemptId"] = attempt
    };

    // Owner's log, 20 December 2026: a Codex worker writes plain output, not JSON.
    [Theory]
    [InlineData(" succeeded in 44ms:", 0, CheckOutcomes.Passed)]
    [InlineData(" exited 1 in 120ms:", 1, CheckOutcomes.Failed)]
    public void A_codex_worker_plain_command_reports_its_exit_code_as_observed(string status, int code, string expected)
    {
        const string command = "PATH=\"$HOME/.nvm/versions/node/v22.24.0/bin:$PATH\" node --test test/grounding.test.ts";
        var tail = string.Join("\n",
            "codex",
            "I will run the tests.",
            "exec",
            "/bin/bash -lc '" + command + "' in /home/me/project/packages/brain",
            status,
            "TAP version 13",
            "ok 1 - grounding",
            "",
            "codex",
            "Done.");
        var entries = CheckOutcomes.ExtractCommands(ActivityEvidence.TechnicalEvidence(tail, new JsonObject { ["adapter"] = "codex" }));
        var ran = Assert.Single(entries.OfType<JsonObject>(), entry => entry["exitCode"] is not null);
        Assert.Equal("observed", ran["provenance"]!.GetValue<string>());
        Assert.Equal(code, ran["exitCode"]!.GetValue<int>());
        Assert.Equal(command, ran["command"]!.GetValue<string>());
        Assert.Equal(expected, CheckOutcomes.Aggregate([ran])["outcome"]!.GetValue<string>());
    }

    static JsonObject CodexOutcome(string log, params (string Command, string Evidence)[] claims)
    {
        var result = new JsonObject
        {
            ["attemptId"] = "attempt-261", ["status"] = "COMPLETE", ["summary"] = "Independent verification complete.", ["blockers"] = new JsonArray(),
            ["tests"] = new JsonArray(claims.Select(claim => (JsonNode?)new JsonObject { ["command"] = claim.Command, ["status"] = "PASSED", ["evidence"] = claim.Evidence }).ToArray())
        };
        // As the engine reads it: the end of the log, then the named checks from the whole of it.
        var technical = ActivityEvidence.TechnicalEvidence(log, new JsonObject { ["adapter"] = "codex" });
        foreach (var entry in ActivityEvidence.CodexCheckEvidence(log, claims.Select(claim => claim.Command))["entries"]!.AsArray())
            technical["entries"]!.AsArray().Add(entry!.DeepClone());
        return WorkerResult.ClassifyChecks(result, 0, technical);
    }

    static JsonObject Ran(JsonObject outcome, string command) =>
        Assert.Single(outcome["commands"]!.AsArray().OfType<JsonObject>(), entry => entry["command"]!.GetValue<string>() == command);

    static string Exec(string command) => "exec\n/bin/bash -lc '" + command + "' in /home/me/First_project/prova-qwen-2\n";

    const string EngineSuite = "dotnet test native/Planwharf.Engine.Tests";
    const string EnginePassed = "Passed!  - Failed: 0, Passed: 4591, Skipped: 0, Total: 4591";
    const string EngineFailed = "Failed!  - Failed: 1";

    [Fact]
    public void A_codex_check_that_succeeds_after_progress_settles_its_earlier_failure()
    {
        var log = Exec(EngineSuite) + " exited 1 in 2s:\n" + EngineFailed + "\n\n" +
            Exec(EngineSuite) + "codex\nThe tests are still running.\n\n" +
            " succeeded in 30s:\n" + EnginePassed + "\n\ncodex\nAll tests passed.\n";

        var outcome = CodexOutcome(log, (EngineSuite, "4,591 tests passed."));

        Assert.False(CheckOutcomes.HasUnmetRequiredChecks(outcome));
        var latest = Ran(outcome, EngineSuite);
        Assert.Equal(CheckOutcomes.Observed, latest["provenance"]!.GetValue<string>());
        Assert.Equal(0, latest["exitCode"]!.GetValue<int>());
        Assert.Equal(EnginePassed, latest["rawEvidence"]!["output"]!.GetValue<string>());
        var entries = outcome["entries"]!.AsArray().OfType<JsonObject>();
        Assert.Contains(entries, entry => entry["exitCode"]?.GetValue<int>() == 1);
        Assert.Contains(entries, entry => entry["rawEvidence"]?["runs"] is JsonArray { Count: 2 });
        Assert.Collection(CheckOutcomes.Runs(outcome, EngineSuite),
            first => { Assert.Equal(1, first.Exit); Assert.Equal(EngineFailed, first.Output); },
            second => { Assert.Equal(0, second.Exit); Assert.Equal(EnginePassed, second.Output); });
    }

    [Fact]
    public void A_codex_check_that_exits_nonzero_after_progress_is_an_observed_failure()
    {
        var log = Exec(EngineSuite) + "codex\nThe tests are still running.\n\n" +
            " exited 1 in 30s:\n" + EngineFailed + "\n\ncodex\nAll tests passed.\n";

        var outcome = CodexOutcome(log, (EngineSuite, "All tests passed."));

        var failed = Ran(outcome, EngineSuite);
        Assert.Equal(CheckOutcomes.Observed, failed["provenance"]!.GetValue<string>());
        Assert.Equal(1, failed["exitCode"]!.GetValue<int>());
        Assert.Equal(CheckOutcomes.Failed, failed["outcome"]!.GetValue<string>());
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(outcome));
    }

    [Theory]
    [InlineData("")]
    [InlineData("tokens used\n123\n succeeded in 30s:\n")]
    public void A_codex_rerun_without_a_completion_in_its_log_keeps_the_earlier_failure(string boundary)
    {
        var log = Exec(EngineSuite) + " exited 1 in 2s:\n" + EngineFailed + "\n\n" +
            Exec(EngineSuite) + "codex\nI saw all tests pass.\n" + boundary + EnginePassed + "\n";

        var outcome = CodexOutcome(log, (EngineSuite, "All tests passed, exit 0."));

        Assert.Equal(CheckOutcomes.Failed, Ran(outcome, EngineSuite)["outcome"]!.GetValue<string>());
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(outcome));
        Assert.Equal(1, Assert.Single(CheckOutcomes.Runs(outcome, EngineSuite)).Exit);
    }

    [Fact]
    public void An_unrelated_codex_command_after_progress_cannot_settle_a_failed_check()
    {
        const string status = "git status --short";
        var log = Exec(EngineSuite) + " exited 1 in 2s:\n" + EngineFailed + "\n\n" +
            Exec(EngineSuite) + "codex\nI will also check the working tree.\n" +
            Exec(status) + " succeeded in 2ms:\n M a.cs\n";

        var outcome = CodexOutcome(log, (EngineSuite, "All tests passed."), (status, "One changed file."));

        Assert.Equal(0, Ran(outcome, status)["exitCode"]!.GetValue<int>());
        Assert.Equal(CheckOutcomes.Failed, Ran(outcome, EngineSuite)["outcome"]!.GetValue<string>());
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(outcome));
        Assert.Equal(1, Assert.Single(CheckOutcomes.Runs(outcome, EngineSuite)).Exit);
    }

    [Fact]
    public void Overlapping_codex_commands_complete_in_order_after_progress()
    {
        const string build = "dotnet build", status = "git status --short";
        var log = Exec(EngineSuite) + Exec(build) + "thinking\nWaiting for the tests.\n" +
            " exited 1 in 3s:\n" + EngineFailed + "\n\n" + Exec(status) +
            " succeeded in 5s:\nBuild succeeded.\n succeeded in 5ms:\n M a.cs\n\ncodex\nDone.\n";

        var outcome = CodexOutcome(log, (EngineSuite, "One test failed."), (build, "Built."), (status, "One changed file."));

        Assert.Equal(1, Ran(outcome, EngineSuite)["exitCode"]!.GetValue<int>());
        Assert.Equal("Build succeeded.", Ran(outcome, build)["rawEvidence"]!["output"]!.GetValue<string>());
        Assert.Equal(" M a.cs", Ran(outcome, status)["rawEvidence"]!["output"]!.GetValue<string>());
    }

    // The owner's attempt-261, 22 December 2026, in the order of its log: Codex started commands before the last one ended.
    [Fact]
    public void Commands_that_overlap_keep_their_own_exit_code_and_a_refused_input_is_not_a_failed_test()
    {
        const string app = "python3 spese.py", suite = "python3 -m unittest test_spese -v";
        var log = "codex\nControllo.\n" + Exec(suite) + " succeeded in 257ms:\nRan 49 tests in 0.321s\n\nOK\n\ncodex\nControllo anche i comandi.\n" +
            Exec(app) + " succeeded in 0ms:\nTotale generale: 39.40\n\n" +
            Exec(app + " tmp-verify/latin1.csv") + Exec(app + " --mese 2026-11 tmp-verify/multi.csv") +
            " exited 1 in 0ms:\nErrore: impossibile leggere tmp-verify/latin1.csv\n\n succeeded in 0ms:\nTotale generale: 1.00\n\n" +
            Exec(app + " tmp-verify/multi.csv") + Exec(app + " --mese 2026-13 tmp-verify/multi.csv") + " succeeded in 0ms:\nTotale generale: 21.25\n\n" +
            Exec(app + " --mese 2026-12 tmp-verify/multi.csv") + " exited 1 in 0ms:\nErrore: mese non valido\n\n" +
            Exec(app + " --mese 2025-06 tmp-verify/multi.csv") + " succeeded in 0ms:\nTotale generale: 15.25\n\n succeeded in 0ms:\nTotale generale: 0.00\n\n" +
            "exec\n/bin/bash -lc \"cat > /r/attempt-261.json <<'J'\n{\n}\nJ\" in /home/me/First_project\n succeeded in 0ms:\n\ncodex\n**COMPLETE.**\ntokens used\n45.547\n";
        var outcome = CodexOutcome(log, (suite, "Ran 49 tests in 0.321s; OK; exit 0."), (app, "Total 39.40, exit 0."),
            (app + " tmp-verify/multi.csv", "Total 21.25, exit 0."), (app + " --mese 2026-12 tmp-verify/multi.csv", "Total 15.25, exit 0."),
            (app + " --mese 2026-11 tmp-verify/multi.csv", "Total 1.00, exit 0."), (app + " --mese 2025-06 tmp-verify/multi.csv", "Total 0.00, exit 0."),
            (app + " --mese 2026-13 tmp-verify/multi.csv", "Expected exit 1; clear invalid month and AAAA-MM format message."),
            (app + " tmp-verify/latin1.csv", "Expected exit 1; clear unreadable encoding and UTF-8 message."));

        Assert.Contains("1.00", Ran(outcome, app + " --mese 2026-11 tmp-verify/multi.csv")["rawEvidence"]!["output"]!.GetValue<string>());
        Assert.Equal(0, Ran(outcome, app + " --mese 2026-12 tmp-verify/multi.csv")["exitCode"]!.GetValue<int>());
        Assert.Equal(1, Ran(outcome, app + " --mese 2026-13 tmp-verify/multi.csv")["exitCode"]!.GetValue<int>());
        Assert.Null(CheckOutcomes.FormatUnmetSummary(outcome));
        Assert.Null(CheckOutcomes.FormatUnmetSummary(CheckOutcomes.Deserialize(CheckOutcomes.Serialize(outcome))));
    }

    // The owner's attempt-345, 24 December 2026: the final check ran a script written on several lines, which Codex shows
    // with pieces in different quotes, and it read as a check that nobody saw.
    [Fact]
    public void A_codex_command_on_several_lines_is_read_with_its_exit_code()
    {
        const string script = "python3 - <<'PY'\nimport re\n\nassert re.findall(r'^\\| 80 \\|$', 'x in /docs')\nprint(f\"{1}\")\nPY";
        const string shown = "\"python3 - <<'PY'\nimport re\n\nassert re.findall(r'\"'^'\"\\\\| 80 \\\\|\"'$'\"', 'x in /docs')\nprint(f\\\"{1}\\\")\nPY\"";
        string Log(string status) => "exec\n/bin/bash -lc " + shown + " in /home/me/project\n " + status + " in 0ms:\nChecked.\n\nexec\n/bin/bash -lc 'git status --short' in /home/me/project\n succeeded in 0ms:\n M a.md\n\ncodex\nDone.\n";

        var passed = CodexOutcome(Log("succeeded"), (script, "Exit 0. Checked."), ("git status --short", "One file."));
        Assert.Equal(CheckOutcomes.Observed, Ran(passed, script)["provenance"]!.GetValue<string>());
        Assert.Contains("M a.md", Ran(passed, "git status --short")["rawEvidence"]!["output"]!.GetValue<string>());
        Assert.Null(CheckOutcomes.FormatUnmetSummary(passed));

        var failed = CodexOutcome(Log("exited 1"), (script, "Exit 0. Checked."));
        Assert.Equal(CheckOutcomes.Failed, Ran(failed, script)["outcome"]!.GetValue<string>());
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(failed));

        // A first try that the worker rewrote, and does not name, is not a check.
        Assert.False(CheckOutcomes.HasUnmetRequiredChecks(CodexOutcome(Log("exited 1"), ("git status --short", "One file."))));
    }

    [Theory]
    [InlineData("/bin/bash -lc \"python3 -c \\\"print('a \"'`b` c'\"')\\\"\"", "python3 -c \"print('a `b` c')\"")]
    [InlineData("/bin/bash -lc 'npm test' extra", "/bin/bash -lc 'npm test' extra")]
    [InlineData("/bin/bash -lc \"echo $HOME\"", "echo $HOME")]
    public void A_shell_command_is_unwrapped_only_when_it_can_be_read_exactly(string shown, string command) =>
        Assert.Equal(command, ActivityEvidence.UnwrapShell(shown));

    // The owner's attempts 335 and 344, 24 December 2026: a worker mistyped its own check of a document and wrote it again.
    [Theory]
    [InlineData("python3 -c \"assert 'x' in open('a.md').read()\"", 1, "AssertionError", true, false)]
    [InlineData("/bin/bash -lc \"python3 -c \\\"print('a \"'`b`'\"')\\\"\"", 1, "/bin/bash: line 1: b: command not found", true, false)]
    // Without a final check that really passed, and for what the project holds, a failure still stops the work.
    [InlineData("python3 -c \"assert 'x' in open('a.md').read()\"", 1, "AssertionError", false, true)]
    [InlineData("python3 -c \"import subprocess; subprocess.run(['npm', 'test'], check=True)\"", 1, "failed", true, true)]
    [InlineData("python3 check.py", 1, "failed", true, true)]
    [InlineData("npm test", 1, "failed", true, true)]
    public void A_builders_mistyped_script_is_settled_by_the_final_check(string command, int exit, string output, bool verified, bool unmet)
    {
        var entries = new List<JsonObject>
        {
            new() { ["command"] = command, ["attemptId"] = "attempt-335", ["provenance"] = "observed", ["exitCode"] = exit, ["output"] = output },
            new() { ["command"] = "node --test docs.test.cjs", ["attemptId"] = "attempt-345", ["provenance"] = "observed", ["exitCode"] = verified ? 0 : 1, ["output"] = "done", [CheckOutcomes.Verification] = true }
        };
        if (!verified) entries.Add(new() { ["command"] = "node --test docs.test.cjs", ["attemptId"] = "attempt-346", ["provenance"] = "observed", ["exitCode"] = 0, ["output"] = "done" });
        Assert.Equal(unmet, CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate(entries)));
    }

    const string Licences = "python3 - <<'PY'\nfrom pathlib import Path\nnote = Path('docs/Tev1.md').read_bytes()\nassert note.count(b'approval') == 1\nassert b'MIT' in note\nPY";

    // Owner, 28 December 2026: 253 tests passed, and a check of licence texts typed on the spot stopped the work.
    [Theory]
    [InlineData(Licences, "verified", false)]
    [InlineData(Licences, "own run", false)]
    [InlineData(Licences, "corrected", false)]
    [InlineData("/bin/bash -lc \"python3 - <<'PY'\nassert 1 == 2\nPY\"", "verified", false)]
    // Nothing settled it, another script passed, or it is more than one typed script.
    [InlineData(Licences, "nothing", true)]
    [InlineData(Licences, "another script", true)]
    [InlineData(Licences + "\nnpm test", "verified", true)]
    [InlineData(Licences + "\nnpm test\nPY", "verified", true)]
    [InlineData("python3 - <<'PY'\nimport subprocess\nsubprocess.run(['npm', 'test'], check=True)\nPY", "verified", true)]
    public void A_script_typed_below_the_command_is_no_test_of_the_project(string command, string then, bool unmet)
    {
        JsonObject Ran(string text, string attempt, int exit) => new() { ["command"] = text, ["attemptId"] = attempt, ["provenance"] = "observed", ["exitCode"] = exit, ["output"] = exit == 0 ? "done" : "AssertionError" };
        var entries = new List<JsonObject> { Ran(command, "attempt-1", 1) };
        var last = Ran("npm test", "attempt-2", 0);
        if (then == "verified") last[CheckOutcomes.Verification] = true;
        if (then == "own run") last[CheckOutcomes.OwnRun] = true;
        if (then == "corrected") entries.Add(Ran(Licences.Replace("== 1", "== 2"), "attempt-1", 0));
        if (then == "another script") entries.Add(Ran("python3 - <<'PY'\nprint('a line')\nprint('one more')\nprint('the last')\nPY", "attempt-1", 0));
        entries.Add(last);
        Assert.Equal(unmet, CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate(entries)));
    }

    // Owner's attempt-362, 25 December 2026: the verifier listed what was not its job, after every suite had passed.
    [Theory]
    [InlineData("Windows/macOS CI, Native AOT publish, manual desktop inspection, and job 80b parts 2/3", "Not run in this Linux Part 1 verification subtask; left for the owner, GitHub Actions CI, and Job 80b Parts 2 and 3.", false)]
    [InlineData("npm run cerebellum-bench", "Not run: lasciata al proprietario", false)]
    [InlineData("npm run cerebellum-bench", "Not run: Ollama is not installed", true)]
    [InlineData("npm run cerebellum-bench", "Not run: no time left to finish", true)]
    [InlineData("npm test", "Not run; left for the owner", true)]
    [InlineData("the whole test suite", "Not run; left for a later part", true)]
    public void What_is_left_for_the_owner_or_a_later_part_does_not_stop_finished_work(string named, string evidence, bool unmet)
    {
        var said = new JsonObject { ["command"] = named, ["status"] = "NOT_RUN", ["evidence"] = evidence, ["attemptId"] = "attempt-2", ["provenance"] = CheckOutcomes.Reported };
        var ran = new JsonObject { ["command"] = "node --test", ["exitCode"] = 0, ["attemptId"] = "attempt-2", ["provenance"] = CheckOutcomes.Observed };
        Assert.Equal(unmet, CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([(JsonObject)ran.DeepClone(), (JsonObject)said.DeepClone()])));
        // Alone it proves nothing.
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([said])));
    }

    // Owner, 24 December 2026: git ends with 1 for every new file here, and with 3 when it finds bad spaces.
    [Theory]
    [InlineData("git diff --no-index --check -- /dev/null packages/brain/test/new.test.ts", 1, "", true)]
    [InlineData("/bin/bash -lc 'git diff --no-index --check -- /dev/null new.ts'", 1, null, true)]
    [InlineData("cd packages/brain && git diff --check --no-index /dev/null new.ts", 1, "Exit code 1", true)]
    [InlineData("git diff --no-index --check -- /dev/null new.ts", 3, "new.ts:1: trailing whitespace.\n+bad  ", false)]
    [InlineData("git diff --no-index --check -- /dev/null new.ts", 1, "new.ts:1: trailing whitespace.\n+bad  ", false)]
    [InlineData("git diff --no-index --check -- /dev/null gone.ts", 1, "error: Could not access 'gone.ts'", false)]
    [InlineData("git diff --no-index --check --exit-code -- a.txt b.txt", 1, "", false)]
    [InlineData("git diff --no-index -- a.txt b.txt", 1, "", false)]
    [InlineData("git diff --check", 1, "", false)]
    [InlineData("npm test && git diff --no-index --check -- /dev/null new.ts", 1, "", false)]
    public void A_new_file_without_bad_spaces_passes_its_check(string command, int exit, string? output, bool passed)
    {
        var outcomes = CheckOutcomes.Aggregate([new JsonObject
        {
            ["command"] = command, ["exitCode"] = exit, ["output"] = output, ["provenance"] = CheckOutcomes.Observed, ["attemptId"] = "attempt-1"
        }]);
        Assert.Equal(passed ? CheckOutcomes.Passed : CheckOutcomes.Failed, outcomes["outcome"]!.GetValue<string>());
        Assert.Equal(!passed, CheckOutcomes.HasUnmetRequiredChecks(outcomes));
    }

    [Fact]
    public void Showing_a_report_that_says_not_run_is_not_a_check_that_did_not_run()
    {
        JsonObject Entry(int exit) => new() { ["command"] = "python3 -m json.tool /r/results/attempt-335.json", ["attemptId"] = "attempt-335", ["provenance"] = "observed", ["exitCode"] = exit, ["output"] = "The suites were not run in this step." };
        Assert.Equal(CheckOutcomes.Passed, CheckOutcomes.Classify(Entry(0))["outcome"]!.GetValue<string>());
        Assert.NotEqual(CheckOutcomes.Passed, CheckOutcomes.Classify(Entry(1))["outcome"]!.GetValue<string>());
    }

    [Theory]
    // The code must be the one that was seen, and a run of tests is right only with exit 0.
    [InlineData("python3 app.py bad.csv", 2, "Expected exit 1; refused.")]
    [InlineData("python3 app.py bad.csv", 1, "Refused, exit 1.")]
    [InlineData("python3 -m unittest test_app", 1, "Expected exit 1; one test fails.")]
    [InlineData("npm run test:unit", 1, "Expected exit 1")]
    [InlineData("python3 tests/test_app.py", 1, "Expected exit 1")]
    [InlineData("node --test", 1, "Expected exit 1")]
    [InlineData("python3 app.py bad.csv; true", 1, "Expected exit 1")]
    public void A_failure_that_is_not_on_purpose_still_counts(string command, int exit, string evidence)
    {
        var outcome = CodexOutcome(Exec(command) + " exited " + exit + " in 5ms:\nno\n\ncodex\nDone.\n", (command, evidence));
        Assert.Equal(CheckOutcomes.Failed, outcome["outcome"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("python tools/check.py", "python3 tools/check.py", 0, false)]
    [InlineData("cd a && python -m unittest", "cd a && python3 -m unittest", 0, false)]
    [InlineData("python tools/check.py", "python3 tools/check.py", 1, true)]
    [InlineData("python tools/check.py", "python3 tools/other.py", 0, true)]
    [InlineData("npm test", "python3 tools/check.py", 0, true)]
    public void A_missing_python_is_settled_by_the_same_command_with_python3(string first, string second, int exit, bool unmet)
    {
        JsonObject Entry(string command, int code, string output) => new() { ["command"] = command, ["attemptId"] = "attempt-9", ["provenance"] = "observed", ["exitCode"] = code, ["output"] = output };
        var outcome = CheckOutcomes.Aggregate([Entry(first, 127, "bash: python: command not found"), Entry(second, exit, "")]);
        Assert.Equal(unmet, CheckOutcomes.HasUnmetRequiredChecks(outcome));
    }

    [Fact]
    public void A_command_with_no_end_line_does_not_take_the_exit_code_of_the_next()
    {
        var outcome = CodexOutcome(Exec("npm run dev") + "\ncodex\nNow the tests.\n" + Exec("npm test") + " exited 1 in 5ms:\nnot ok 1\n\ncodex\nDone.\n", ("npm test", "ok"));
        Assert.Equal(CheckOutcomes.Failed, Ran(outcome, "npm test")["outcome"]!.GetValue<string>());
    }

    [Fact]
    public void Saved_plain_text_entries_beside_a_ran_command_are_dropped_on_recompute()
    {
        // Owner's job 80b, 21 December 2026: 30 plain-text blocks saved before the extraction fix still blocked the crew.
        JsonObject Plain(string attempt) => new() { ["attemptId"] = attempt, ["protocol"] = "plain", ["provenance"] = "reported", ["output"] = "-        Title = " };
        var stored = new JsonObject
        {
            ["entries"] = new JsonArray(
                CheckOutcomes.Classify(Plain("attempt-224")),
                CheckOutcomes.Classify(new JsonObject { ["attemptId"] = "attempt-224", ["command"] = "npm test", ["exitCode"] = 0, ["provenance"] = "observed" }))
        };
        var recomputed = CheckOutcomes.Recompute(stored);
        Assert.Null(CheckOutcomes.FormatUnmetSummary(recomputed));
        Assert.Single(recomputed["entries"]!.AsArray());

        // With no command in that attempt, the text stays and still cannot pass.
        var onlyText = CheckOutcomes.Recompute(new JsonObject { ["entries"] = new JsonArray(CheckOutcomes.Classify(Plain("attempt-9"))) });
        Assert.NotNull(CheckOutcomes.FormatUnmetSummary(onlyText));
    }

    [Fact]
    public void Plain_text_around_a_ran_command_is_not_an_unnamed_check()
    {
        // Owner, 20 December 2026: a Codex worker's notes and diff became 30 "(unnamed check)" entries and CHECKS_UNMET.
        var tail = string.Join("\n",
            "codex",
            "I will update the window.",
            "file update",
            "-        Title = \"old\";",
            "+        Title = \"new\";",
            "exec",
            "/bin/bash -lc 'npm test' in /home/me/project",
            " succeeded in 44ms:",
            "ok 1 - window",
            "",
            "codex",
            "Done.");
        var entries = CheckOutcomes.ExtractCommands(ActivityEvidence.TechnicalEvidence(tail, new JsonObject { ["adapter"] = "codex" }));
        var ran = Assert.Single(entries.OfType<JsonObject>());
        Assert.Equal("npm test", ran["command"]!.GetValue<string>());
        Assert.Null(CheckOutcomes.FormatUnmetSummary(CheckOutcomes.Aggregate(entries.OfType<JsonObject>())));
    }

    const string ReportPath = "/home/me/.config/Planwharf/data/.attempts-plan/results/attempt-253.json";
    const string Quotes = "/bin/bash: -c: line 1: unexpected EOF while looking for matching `\"'";

    // Owner's attempt-253, 22 December 2026: 29 tests passed, yet the lead sent the work back twice. "make" and a
    // python one-liner were not recognized in their shell wrapper, and a slip while writing the report was a failed test.
    [Fact]
    public void Finished_work_is_not_held_back_by_its_shell_wrapper_or_by_a_slip_in_writing_the_report()
    {
        const string folder = " in /home/me/First_project/prova-qwen";
        var tail = string.Join("\n",
            "exec", "/bin/bash -lc make" + folder, " succeeded in 0ms:", "Ran 29 tests in 0.008s", "OK",
            "exec", "/bin/bash -lc \"python3 -c 'import csv; p=\\\"out.csv\\\"; assert p'\"" + folder, " succeeded in 0ms:", "[]",
            "exec", "/bin/bash -lc \"python3 -c 'import json; p=Path(\\\"" + ReportPath + "\\\"); p.write_text(\\\"l'output\\\")'\"" + folder, " exited 2 in 0ms:", Quotes,
            "codex", "Done.");
        var evidence = CheckOutcomes.ExtractCommands(ActivityEvidence.TechnicalEvidence(tail, new JsonObject { ["adapter"] = "codex" }), new JsonObject { ["attemptId"] = "attempt-253" }).OfType<JsonObject>().ToList();
        Assert.Equal(3, evidence.Count);
        evidence.Add(Evidence("make", provenance: "reported", attempt: "attempt-253"));
        evidence.Add(Evidence("python3 -c 'import csv; p=\"out.csv\"; assert p'", provenance: "reported", attempt: "attempt-253"));
        Assert.Null(CheckOutcomes.FormatUnmetSummary(CheckOutcomes.Aggregate(evidence)));
    }

    [Theory]
    // Writing the report of this attempt went wrong: not a test.
    [InlineData("python3 -c 'import json; open(\"" + ReportPath + "\",\"w\").write(x)'", "NameError: x", false)]
    [InlineData("python3 -c 'write(\"" + ReportPath + "\", \"l'output\")", Quotes, false)]
    // These still count: a test, a test beside the report, a test started by the script, another file.
    [InlineData("npm test", "1 failing", true)]
    [InlineData("npm test", Quotes, true)]
    [InlineData("npm test && python3 -c 'open(\"" + ReportPath + "\",\"w\")'", "1 failing", true)]
    [InlineData("python3 -c 'import subprocess; subprocess.run(t, check=True); open(\"" + ReportPath + "\",\"w\")'", "1 failing", true)]
    [InlineData("python3 -c 'open(\"results/attempt-9.json\")'", "FileNotFoundError", true)]
    public void Only_a_slip_in_writing_its_own_report_is_not_a_failed_check(string command, string output, bool blocks)
    {
        var failed = Evidence(command, exit: 1, status: "FAILED", attempt: "attempt-253");
        failed["output"] = output;
        var outcomes = CheckOutcomes.Aggregate([Evidence("make", exit: 0, attempt: "attempt-253"), failed]);
        Assert.Equal(blocks, CheckOutcomes.HasUnmetRequiredChecks(outcomes));
        Assert.Equal(blocks ? CheckOutcomes.Failed : CheckOutcomes.Passed, outcomes["outcome"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("/bin/bash -lc 'npm test'", "npm test")]
    [InlineData("/bin/bash -lc make", "make")]
    [InlineData("/bin/bash -lc \"node -e 'say(\\\"hi\\\")'\"", "node -e 'say(\"hi\")'")]
    [InlineData("/bin/bash -lc \"a\" \"b\"", "/bin/bash -lc \"a\" \"b\"")]
    [InlineData("bash -lc 'echo '\\''hi'\\'''", "echo 'hi'")]
    [InlineData("npm test", "npm test")]
    public void A_shell_wrapper_is_removed_from_a_ran_command(string ran, string command) =>
        Assert.Equal(command, ActivityEvidence.UnwrapShell(ran));

    [Theory]
    [InlineData(0, CheckOutcomes.Passed)]
    [InlineData(127, CheckOutcomes.DidNotRun)]
    [InlineData(1, CheckOutcomes.Failed)]
    [InlineData(-1, CheckOutcomes.Failed)]
    public void Recorded_command_exit_classifies_observed_outcome(int exit, string expected)
    {
        var result = CheckOutcomes.Classify(Evidence(exit: exit));
        Assert.Equal(expected, result["outcome"]!.GetValue<string>());
        Assert.Equal("observed", result["provenance"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("NOT_RUN", CheckOutcomes.DidNotRun)]
    [InlineData("command not found", CheckOutcomes.DidNotRun)]
    [InlineData("command_not_found", CheckOutcomes.DidNotRun)]
    [InlineData("ENOENT", CheckOutcomes.DidNotRun)]
    [InlineData("launch failure", CheckOutcomes.DidNotRun)]
    [InlineData("not executed", CheckOutcomes.DidNotRun)]
    [InlineData("exit code 127", CheckOutcomes.DidNotRun)]
    [InlineData("exit_code: 127", CheckOutcomes.DidNotRun)]
    [InlineData("\"exitCode\": 127", CheckOutcomes.DidNotRun)]
    [InlineData("sh: tool: not found", CheckOutcomes.DidNotRun)]
    [InlineData("spawn failed", CheckOutcomes.DidNotRun)]
    [InlineData("tool is not recognized as a name of a cmdlet", CheckOutcomes.DidNotRun)]
    [InlineData("timed out", CheckOutcomes.TimedOut)]
    [InlineData("Error: Timeout of 2000ms exceeded", CheckOutcomes.TimedOut)]
    [InlineData("connect ETIMEDOUT 127.0.0.1:11434", CheckOutcomes.TimedOut)]
    [InlineData("the run exceeded the 600s timeout", CheckOutcomes.TimedOut)]
    public void Negative_signals_outrank_passed_and_zero_exit(string signal, string expected)
    {
        var raw = Evidence(exit: 0);
        raw["output"] = "COMPLETE. PASSED. " + signal;
        raw["providerExitCode"] = 0;
        Assert.Equal(expected, CheckOutcomes.Classify(raw)["outcome"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("SUMI_MODEL=qwen3:4b-instruct timeout 600s node scripts/persona-audition.ts exited 0")]
    [InlineData("execFileSync(process.execPath, args, { timeout: 5000 })")]
    [InlineData("audition S1-S8 run with a 600 s timeout: exit 0")]
    public void The_timeout_command_and_a_timeout_setting_are_not_a_timeout(string words)
    {
        // AI_COMPANION_3D, 18 December 2026: the goal asked for `timeout 600s node …`, every check exited 0,
        // and the card said "Tests timed out".
        Assert.Null(CheckOutcomes.NegativeControl(words));
        var raw = Evidence(exit: 0);
        raw["output"] = words;
        Assert.Equal(CheckOutcomes.Passed, CheckOutcomes.Classify(raw)["outcome"]!.GetValue<string>());
    }

    [Fact]
    public void A_pass_that_tells_of_an_earlier_timeout_is_not_one_and_still_needs_an_observed_exit()
    {
        // The owner's attempt-296, 23 December 2026: the same finished work was checked again and again.
        var raw = Evidence(status: "PASSED");
        raw["evidence"] = "Exit 0; both previously timed out cases passed in 1 second with restricted PATH.";
        Assert.Equal(CheckOutcomes.Passed, CheckOutcomes.Classify(raw)["outcome"]!.GetValue<string>());
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([raw])));
        var ran = Evidence(exit: 0);
        Assert.False(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([ran, raw])));

        foreach (var words in new[] { "timed out after 30 s", "Exit 124; timed out", "Exit 0.5; timed out" })
        {
            raw["evidence"] = words;
            Assert.Equal(CheckOutcomes.TimedOut, CheckOutcomes.Classify(raw)["outcome"]!.GetValue<string>());
        }
        raw["evidence"] = "Exit 0; ok";
        raw["output"] = "the run timed out";
        Assert.Equal(CheckOutcomes.TimedOut, CheckOutcomes.Classify(raw)["outcome"]!.GetValue<string>());
    }

    [Fact]
    public void Planwharfs_own_run_settles_what_was_only_said_and_not_what_failed()
    {
        JsonObject Own(int exit) => (JsonObject)CheckOutcomes.NormalizeCheckResult(new ProjectChecks.CheckResult("npm test", exit, false, 1, "ok 3 - says timed out"))["entries"]![0]!.DeepClone();
        JsonObject Said(string status, string evidence) { var raw = Evidence("dotnet test", status: status); raw["evidence"] = evidence; return raw; }
        bool Unmet(params JsonObject[] entries) => CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate(entries));

        var worded = Evidence("node a.js", 0);
        worded["output"] = "the old run timed out";
        foreach (var said in new[] { Said("PASSED", "ok"), Said("PASSED", "one timed out case passes now"), Said("passed; the slow suite was not run again", ""), worded })
        {
            Assert.True(Unmet(said));
            Assert.False(Unmet(said, Own(0)));
            Assert.True(Unmet(said, Own(1)));
            // Only a run made after the work counts.
            Assert.True(Unmet(Own(0), said));
            Assert.Single(CheckOutcomes.SetAside(CheckOutcomes.Aggregate([said, Own(0)])));
        }
        foreach (var bad in new[] { Said("FAILED", "2 failed"), Said("2 tests failed", ""), Said("NOT_RUN", ""), Evidence("dotnet test", 1), Evidence("dotnet test", 127) })
            Assert.True(Unmet(bad, Own(0)));
    }

    [Theory]
    [InlineData("timeout")]
    [InlineData("TIMEOUT")]
    public void A_status_that_is_only_timeout_still_reports_one(string status)
        => Assert.Equal(CheckOutcomes.TimedOut, CheckOutcomes.NegativeControl(status));

    [Theory]
    [InlineData("summary", "Did not repeat the fresh timed-out repository-wide node --test run.")]
    [InlineData("blockers", "GitHub CI not run here; the owner checks it.")]
    [InlineData("status", "passed; the slow suite was not run again")]
    public void The_workers_own_words_do_not_overrule_an_observed_exit(string key, string words)
    {
        // Job 77a, 13 December 2026: dotnet test exited 0, observed, and the card said "Tests did not run".
        var raw = Evidence(exit: 0);
        raw["output"] = "Passed!  - Failed: 0, Passed: 4031";
        raw[key] = words;
        Assert.Equal(CheckOutcomes.Passed, CheckOutcomes.Classify(raw)["outcome"]!.GetValue<string>());
        var reported = Evidence();
        reported[key] = words;
        Assert.NotEqual(CheckOutcomes.Passed, CheckOutcomes.Classify(reported)["outcome"]!.GetValue<string>());
    }

    [Fact]
    public void Missing_command_exit_is_reported_even_when_provider_exited_zero()
    {
        var raw = Evidence();
        raw["providerExitCode"] = 0;
        Assert.Equal("reported", CheckOutcomes.Classify(raw)["provenance"]!.GetValue<string>());
        raw["exitCode"] = "0";
        Assert.Equal("reported", CheckOutcomes.Classify(raw)["provenance"]!.GetValue<string>());
        raw["exitCode"] = 0.5;
        Assert.Equal("reported", CheckOutcomes.Classify(raw)["provenance"]!.GetValue<string>());
    }

    [Fact]
    public void Rollup_keeps_mixed_commands_and_counts_reported_passes_separately()
    {
        var result = CheckOutcomes.Aggregate([
            Evidence("build", 0), Evidence("test", 127), Evidence("lint", status: "PASSED")]);
        Assert.Equal(CheckOutcomes.DidNotRun, result["outcome"]!.GetValue<string>());
        Assert.Equal(3, result["commands"]!.AsArray().Count);
        Assert.Equal(2, result["testsObserved"]!.GetValue<int>());
        Assert.Equal(1, result["observed"]!["passed"]!.GetValue<int>());
        Assert.Equal(1, result["reported"]!["passed"]!.GetValue<int>());
    }

    [Fact]
    public void Passed_requires_all_required_runtime_checks_to_have_observed_passes()
    {
        Assert.Equal(CheckOutcomes.Unknown, CheckOutcomes.Aggregate([])["outcome"]!.GetValue<string>());
        Assert.Equal(CheckOutcomes.Unknown, CheckOutcomes.Aggregate([Evidence()])["outcome"]!.GetValue<string>());
        Assert.Equal(CheckOutcomes.Passed, CheckOutcomes.Aggregate([Evidence(exit: 0)])["outcome"]!.GetValue<string>());
        Assert.Equal(CheckOutcomes.Unknown, CheckOutcomes.Aggregate([Evidence("build", 0), Evidence("test")])["outcome"]!.GetValue<string>());
        var optional = Evidence("optional", 1);
        optional["required"] = false;
        Assert.Equal(CheckOutcomes.Passed, CheckOutcomes.Aggregate([Evidence(exit: 0), optional])["outcome"]!.GetValue<string>());
        var staticCheck = Evidence(exit: 0);
        staticCheck["runtime"] = false;
        Assert.Equal(CheckOutcomes.Unknown, CheckOutcomes.Aggregate([staticCheck])["outcome"]!.GetValue<string>());
    }

    [Fact]
    public void Identified_retry_recovers_and_preserves_every_attempt()
    {
        var result = CheckOutcomes.Aggregate([
            Evidence(" dotnet test ", 127, attempt: "attempt-z"),
            Evidence("dotnet test", 0, attempt: "attempt-a")]);
        Assert.Equal(CheckOutcomes.Passed, result["outcome"]!.GetValue<string>());
        Assert.Equal(2, result["entries"]!.AsArray().Count);
        Assert.Single(result["commands"]!.AsArray());
        Assert.Equal("attempt-a", result["commands"]![0]!["attemptId"]!.GetValue<string>());
        Assert.Equal(CheckOutcomes.DidNotRun, result["entries"]![0]!["outcome"]!.GetValue<string>());
        Assert.Equal(CheckOutcomes.Passed, CheckOutcomes.Deserialize(CheckOutcomes.Serialize(result))["outcome"]!.GetValue<string>());
    }

    // The commands and words of the owner's attempt-277, 23 December 2026.
    [Theory]
    [InlineData("rg -n \"Current clarification|ST-03\" .planwharf/plan.md")]
    [InlineData("test ! -e results/attempt-277.json")]
    public void What_a_file_says_is_not_the_outcome_of_reading_it(string command)
    {
        JsonObject Run(string text, int exit) => CheckOutcomes.Classify(new JsonObject
        {
            ["command"] = text, ["exitCode"] = exit, ["provenance"] = CheckOutcomes.Observed, ["attemptId"] = "attempt-277",
            ["output"] = "47:The checked step labelled `Final independent verifier (not run)` records the earlier check"
        });
        Assert.Equal(CheckOutcomes.Passed, Run(command, 0)["outcome"]!.GetValue<string>());
        Assert.NotEqual(CheckOutcomes.Passed, Run(command, 1)["outcome"]!.GetValue<string>());
        Assert.Equal(CheckOutcomes.DidNotRun, Run("npm test", 0)["outcome"]!.GetValue<string>());
        Assert.Equal(CheckOutcomes.DidNotRun, Run(command + " && npm test", 0)["outcome"]!.GetValue<string>());
    }

    [Fact]
    public void What_a_builder_says_did_not_run_is_settled_by_the_independent_check()
    {
        JsonObject Said() => new()
        {
            ["command"] = "(worker report summary)", ["status"] = "NOT_RUN", ["provenance"] = CheckOutcomes.Reported, ["attemptId"] = "attempt-277",
            ["evidence"] = "appended the current checked-but-not-run clarification"
        };
        JsonObject Check(int exit) => Verifying(new JsonObject
        {
            ["command"] = "npm run check", ["exitCode"] = exit, ["provenance"] = CheckOutcomes.Observed, ["attemptId"] = "attempt-278"
        });
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([Said()])));
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([Said(), Check(1)])));
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([Check(0), Said()])));
        Assert.False(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([Said(), Check(0)])));
    }

    // The owner's attempts 385, 389 and 392, 27 December 2026: 26 of 26 tests passed and the work was sent back twice.
    [Fact]
    public void A_passed_test_named_after_a_timeout_a_retry_with_the_right_node_and_an_empty_search_do_not_hold_work_back()
    {
        const string tests = "node --test --test-timeout=10000 test/mind.test.ts";
        JsonObject Ran(string command, int exit, string output)
        {
            var entry = Evidence(command, exit, attempt: "attempt-389");
            entry["output"] = output;
            return entry;
        }
        bool Unmet(params JsonObject[] entries) => CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate(entries));

        foreach (var line in new[] { "✔ Mind ignores late aborted or timed-out provider results (31.3ms)", "# Subtest: a timed-out provider\nok 26 - a timed-out provider",
            "  Passed Some.Tests.Provider_that_timed out [3 ms]", "tests/test_a.py::test_x[timed out] PASSED [ 50%]", "test_a (t.A) timed out ... ok" })
        {
            Assert.False(Unmet(Ran(tests, 0, line + "\nℹ tests 26\nℹ pass 26\nℹ fail 0")), line);
            Assert.True(Unmet(Ran(tests, 0, line + "\nthe run timed out")), line);
        }
        Assert.True(Unmet(Ran(tests, 0, "passed 3, timed out 1")));
        Assert.True(Unmet(Ran(tests, 0, "✖ timed out")));

        var wrongNode = Ran(tests, 1, "code: 'ERR_UNKNOWN_FILE_EXTENSION'\nNode.js v22.22.1");
        var right = Ran("/home/o/.nvm/versions/node/v22.24.0/bin/" + tests, 0, "ℹ pass 26");
        JsonObject Copy(JsonObject entry) => (JsonObject)entry.DeepClone();
        Assert.False(Unmet(Copy(wrongNode), Copy(right)));
        Assert.True(Unmet(Copy(right), Copy(wrongNode)));
        Assert.True(Unmet(Copy(wrongNode), Ran("/usr/bin/node --test --test-timeout=10000 test/other.test.ts", 0, "")));

        var passed = Ran("npm test", 0, "");
        Assert.False(Unmet(Ran("rg -l 'R-attempt-392|attempt-392' .planwharf", 1, ""), Copy(passed)));
        Assert.True(Unmet(Ran("grep -q ready out.txt", 1, ""), Copy(passed)));
        Assert.False(Unmet(Ran("rg -l x missing", 2, "missing: No such file"), Copy(passed)));
        // Alone it proves nothing either.
        Assert.Equal(CheckOutcomes.Unknown, CheckOutcomes.Aggregate([Ran("rg -l x", 1, "")])["outcome"]!.GetValue<string>());
    }

    // Owner's attempt-498, 29 December 2026: the final check swapped two digits of a commit in a "git diff", every test
    // had passed, and the part stopped as "Tests failed".
    [Theory]
    [InlineData("git diff a3d74f96d5f40e637e6f539cff62990fc538d480 -- native/Planwharf.Engine/Strings.cs", 128, "fatal: bad object a3d74f96d5f40e637e6f539cff62990fc538d480", false)]
    [InlineData("/bin/bash -lc 'git status --short && git log -3 mian'", 128, "fatal: ambiguous argument 'mian': unknown revision or path not in the working tree.", false)]
    [InlineData("git diff abc..def", 128, "fatal: Invalid revision range abc..def", false)]
    // A search that found nothing, as this worker's tool writes it.
    [InlineData("grep -rn TODO src", 1, "", false)]
    // Git was asked a question, something else ran too, or git failed for another reason.
    [InlineData("git diff --check a3d74f9", 128, "fatal: bad object a3d74f9", true)]
    [InlineData("npm test && git show abc", 128, "fatal: bad object abc", true)]
    [InlineData("git status", 128, "fatal: not a git repository", false)]
    [InlineData("node show.js", 128, "fatal: bad object abc", true)]
    [InlineData("grep -rn TODO missing", 2, "grep: missing: No such file or directory", false)]
    [InlineData("npm test", 1, "", true)]
    public void A_mistyped_commit_and_an_empty_search_are_no_failed_tests(string command, int exit, string output, bool unmet)
    {
        foreach (var before in new[] { "", $"Command exited with code {exit}.\n\nCommand output:\n", $"Duration: 16s\nCommand exited with code {exit}.\n\nCommand output:\n" })
        {
            JsonObject Ran(string text, int code, string said) => new() { ["command"] = text, ["attemptId"] = "attempt-498", ["provenance"] = "observed", ["exitCode"] = code, ["output"] = said };
            var tests = Ran("dotnet test", 0, "Passed!");
            Assert.Equal(unmet, CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([tests, Ran(command, exit, before + output)])));
            // Alone it proves nothing.
            Assert.True(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([Ran(command, exit, before + output)])));
        }
    }

    // Owner's Nakama, attempt 611, 31 December 2026: the commit was made, and only the "git diff" after it, with its words
    // in the wrong order, ended with 128. Finished work read as "Work done, but a check did not pass".
    const string Committed = "[feat/readme 1f2e3d4] Update the README\n 1 file changed, 2 insertions(+)\n";
    const string WrongOrder = "fatal: eb7c09c..HEAD: no such path in the working tree.\nUse 'git <command> -- <path>...' to specify paths that do not exist locally.";
    [Theory]
    [InlineData("git add README.md && git commit -m \"Update the README\" && git status -sb && git log -1 --oneline && git diff README.md eb7c09c..HEAD && echo done", 128, Committed + "## feat/readme\n" + WrongOrder, false)]
    [InlineData("/bin/bash -lc 'git add README.md && git commit -m \"Update\" && git diff README.md eb7c09c..HEAD'", 128, Committed + WrongOrder, false)]
    [InlineData("cd /p && git add -A && git commit -m \"$(cat <<'EOF'\nSay \"hello\" (again)\nEOF\n)\" && git diff README.md eb7c09c..HEAD | head", 128, Committed + WrongOrder, false)]
    [InlineData("git status -sb && git diff README.md eb7c09c..HEAD", 128, "## main\n" + WrongOrder, false)]
    [InlineData("git log --onelin", 128, "fatal: unrecognized argument: --onelin", false)]
    // The commit was not made, or git does not say that it was.
    [InlineData("git add README.md && git commit -m x && git status -sb", 1, "On branch main\nnothing to commit, working tree clean", true)]
    [InlineData("git commit -m x && git status", 1, "husky - pre-commit hook exited with code 1", true)]
    [InlineData("git add nope && git commit -m x && git status", 128, "fatal: pathspec 'nope' did not match any files", true)]
    [InlineData("git diff README.md eb7c09c..HEAD && git add -A && git commit -m x", 128, WrongOrder, true)]
    [InlineData("git commit -m one && git commit -m two && git status", 1, Committed + "nothing to commit, working tree clean", true)]
    // After the commit something else than reading could fail.
    [InlineData("git commit -m x && git push", 1, Committed + "error: failed to push some refs", true)]
    [InlineData("git commit -m x && npm test", 1, Committed + "1 failing", true)]
    [InlineData("git commit -m x && git diff --check HEAD~1", 2, Committed + "a.txt:1: trailing whitespace.", true)]
    // A test before it, whose failure the ";" hides.
    [InlineData("npm test; git commit -m x && git diff README.md eb7c09c..HEAD", 128, "1 failing\n" + Committed + WrongOrder, true)]
    public void Reading_git_again_after_a_commit_is_no_failed_test_but_a_commit_that_fails_is_a_problem(string command, int exit, string output, bool unmet)
    {
        foreach (var before in new[] { "", $"Exit code {exit}\n", $"Command exited with code {exit}.\n\nCommand output:\n" })
        {
            Assert.Equal(unmet, CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([Seen("npm test", 0, "ok"), Seen(command, exit, before + output)])));
            // Alone it proves nothing.
            Assert.True(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([Seen(command, exit, before + output)])));
        }
    }

    // Owner's Nakama, attempt 658, 31 December 2026: a look at a folder that is not there read as "Tests failed". Attempt 611
    // was a "git diff" with its words in the wrong order. Looking around never makes finished work fail.
    [Theory]
    [InlineData("ls -la .github/workflows", 2, "ls: cannot access '.github/workflows': No such file or directory", false)]
    [InlineData("/bin/bash -lc 'ls -la .github/workflows'", 2, "ls: cannot access '.github/workflows': No such file or directory", false)]
    [InlineData("cd /p/Nakama && ls -la .github/workflows 2>/dev/null | head -20", 2, "", false)]
    [InlineData("git diff README.md eb7c09c..HEAD", 128, WrongOrder, false)]
    [InlineData("git --no-pager diff README.md eb7c09c..HEAD; ls .github", 2, WrongOrder, false)]
    [InlineData("cat docs/missing.md", 1, "cat: docs/missing.md: No such file or directory", false)]
    [InlineData("grep -rn \"npm test > out\" missing", 2, "grep: missing: No such file or directory", false)]
    [InlineData("find .github -name '*.yml'", 1, "find: '.github': No such file or directory", false)]
    [InlineData("git status", 128, "fatal: not a git repository", false)]
    [InlineData("git log -3 -- gone.txt", 128, "fatal: something else", false)]
    // A real check, alone or beside the look.
    [InlineData("npm test", 1, "1 failing", true)]
    [InlineData("ls src && npm test", 1, "1 failing", true)]
    [InlineData("npm test | tail -5", 1, "1 failing", true)]
    [InlineData("npm run build; ls dist", 2, "ls: cannot access 'dist'", true)]
    [InlineData("cat $(npm test)", 1, "", true)]
    [InlineData("find test -name '*.sh' -exec sh {} +", 1, "", true)]
    [InlineData("npx eslint .", 1, "2 problems", true)]
    // A question that the exit code answers.
    [InlineData("grep -q ready out.txt", 1, "", true)]
    [InlineData("test -f dist/app.js", 1, "", true)]
    [InlineData("git diff --check", 2, "a.txt:1: trailing whitespace.", true)]
    [InlineData("git diff --exit-code -- package-lock.json", 1, "", true)]
    // These change something.
    [InlineData("cat a.txt > b.txt", 1, "b.txt: Permission denied", true)]
    [InlineData("sed -i s/a/b/ gone.txt", 2, "sed: can't read gone.txt", true)]
    public void Looking_around_never_fails_finished_work_but_a_check_does(string command, int exit, string output, bool unmet)
    {
        foreach (var before in new[] { "", $"Exit code {exit}\n", $"Command exited with code {exit}.\n\nCommand output:\n" })
        {
            var checks = CheckOutcomes.Aggregate([Seen("npm test -- all", 0, "ok"), Seen(command, exit, before + output)]);
            Assert.Equal(unmet, CheckOutcomes.HasUnmetRequiredChecks(checks));
            Assert.Equal(unmet, CheckOutcomes.FormatUnmetSummary(checks) is not null);
            // Also when the worker lists it among its tests, as failed or as not run.
            foreach (var status in new[] { "FAILED", "NOT_RUN" })
                Assert.Equal(unmet, CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([Seen("npm test -- all", 0, "ok"), Seen(command, exit, before + output), Says(command, status, output)])));
            // Alone it proves nothing: work without any check that passed is still not proven.
            Assert.True(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([Seen(command, exit, before + output)])));
        }
    }

    // The saved record of a work that this stopped is read again with the new rule.
    [Fact]
    public void Work_already_stopped_by_a_look_around_is_fine_after_the_update()
    {
        var saved = CheckOutcomes.Aggregate([Seen("npm test", 0, "ok", "attempt-658"), Seen("ls -la .github/workflows", 2, "No such file or directory", "attempt-658")]);
        saved["outcome"] = "failed";
        saved["commands"]!.AsArray().OfType<JsonObject>().Single(row => (string?)row["command"] == "ls -la .github/workflows")["required"] = true;
        Assert.False(CheckOutcomes.HasUnmetRequiredChecks(saved));
        Assert.Empty(CheckOutcomes.UnresolvedRequiredCommands(saved));
    }

    static JsonObject Seen(string command, int exit, string output, string attempt = "a") => new() { ["command"] = command, ["attemptId"] = attempt, ["provenance"] = "observed", ["exitCode"] = exit, ["output"] = output };
    static JsonObject Says(string command, string status, string evidence, string attempt = "a") => new() { ["command"] = command, ["attemptId"] = attempt, ["provenance"] = "reported", ["status"] = status, ["evidence"] = evidence };

    // Owner, 30 December 2026: a search with rg stopped the work as "Tests did not run".
    [Theory]
    [InlineData("rg -n 'old_name' src", 127, "/bin/bash: line 1: rg: command not found", false)]
    [InlineData("rg -n 'old_name' src", 127, "Command exited with code 127.\n\nCommand output:\n/bin/bash: line 1: rg: command not found", false)]
    [InlineData("rg -n 'old_name' src", 1, "Exit code 1", false)]
    [InlineData("rg -n 'old_name' src", 2, "Exit code 2\nrg: src: No such file or directory", false)]
    [InlineData("npm test", 127, "/bin/bash: line 1: npm: command not found", true)]
    [InlineData("rg -n x src && npm test", 127, "/bin/bash: line 1: rg: command not found", true)]
    public void A_search_that_is_not_installed_or_finds_nothing_is_no_test_that_did_not_run(string command, int exit, string output, bool unmet)
    {
        Assert.Equal(unmet, CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([Seen("npm run lint", 0, "ok"), Seen(command, exit, output)])));
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([Seen(command, exit, output)])));
    }

    // Owner, 30 December 2026: a test started with a variable that turns its guard on ends with 2 on purpose.
    const string Guarded = "FUMO_GUARD=1 python3 -B exp/test_adapter.py", Plain = "python3 -B exp/test_adapter.py";
    [Theory]
    [InlineData(2, "refused: it is already running, the tests did not run", true, false)]
    [InlineData(2, "refused", true, false)]
    // The code is not the one it says, or it is one that only says that something broke.
    [InlineData(1, "AssertionError", true, true)]
    [InlineData(127, "python3: command not found", true, true)]
    // A test that only ever fails cannot call its failure expected.
    [InlineData(2, "refused", false, true)]
    public void A_test_ends_as_expected_only_when_the_same_test_also_passes_without_the_variable(int exit, string output, bool normalPasses, bool unmet)
    {
        var entries = new List<JsonObject> { Seen("npm run lint", 0, "ok"), Seen(Guarded, exit, output), Says(Guarded, "PASSED", "Expected exit 2: the guard refused and the tests did not run") };
        entries.Add(normalPasses ? Seen(Plain, 0, "OK") : Seen("python3 -B exp/other.py", 0, "OK"));
        var checks = CheckOutcomes.Aggregate(entries);
        Assert.Equal(unmet, CheckOutcomes.HasUnmetRequiredChecks(checks));
        Assert.Equal(unmet, CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Recompute(checks)));
        var guarded = checks["commands"]!.AsArray().OfType<JsonObject>().Single(item => (string?)item["command"] == Guarded);
        Assert.Equal(unmet ? null : 2, (int?)guarded["expectedExit"]);
        // Said to be expected, but never seen to run: no proof.
        entries.RemoveAt(1);
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate(entries)));
    }

    // Owner, 30 December 2026: the card must tell every run of a check, with its code, its time and what it printed.
    [Fact]
    public void Every_run_of_a_check_is_told_once_in_order_from_the_log()
    {
        string Row(string id, int exit, string said) => new JsonObject { ["type"] = "assistant", ["message"] = new JsonObject { ["content"] = new JsonArray(new JsonObject
                { ["type"] = "tool_use", ["id"] = id, ["name"] = "Bash", ["input"] = new JsonObject { ["command"] = Plain } }) } }.ToJsonString() + "\n"
            + new JsonObject { ["type"] = "user", ["message"] = new JsonObject { ["content"] = new JsonArray(new JsonObject
                { ["type"] = "tool_result", ["tool_use_id"] = id, ["is_error"] = exit != 0, ["content"] = exit == 0 ? said : "Exit code " + exit + "\n" + said }) } }.ToJsonString() + "\n";
        var log = Row("a", 2, "no such file") + Row("b", 0, "OK") + Row("c", 1, "AssertionError: 3 != 4");
        var technical = ActivityEvidence.ClaudeCheckEvidence(log, [Plain], line => line.Contains("no such file") ? "2026-12-30T11:07:00.000Z" : line.Contains("3 != 4") ? "2026-12-30T11:09:00.000Z" : null);
        var checks = WorkerResult.ClassifyChecks(new JsonObject { ["attemptId"] = "attempt-7", ["status"] = "COMPLETE", ["tests"] = new JsonArray(new JsonObject { ["command"] = Plain, ["status"] = "FAILED", ["evidence"] = "x" }) }, 0, technical);
        Assert.Equal(new CheckOutcomes.CheckRun[]
        {
            new("attempt-7", "2026-12-30T11:07:00.000Z", 2, CheckOutcomes.Failed, "no such file"),
            new("attempt-7", null, 0, CheckOutcomes.Passed, "OK"),
            new("attempt-7", "2026-12-30T11:09:00.000Z", 1, CheckOutcomes.Failed, "AssertionError: 3 != 4")
        }, CheckOutcomes.Runs(CheckOutcomes.Recompute(checks), Plain));
        // Without the whole log, the same run read twice is told once, and another attempt is another run.
        Assert.Equal([1, 0], CheckOutcomes.Runs(CheckOutcomes.Aggregate([Seen(Plain, 1, "Exit code 1\nlong\nbad"), Seen(Plain, 1, "bad"), Seen(Plain, 0, "OK", "b")]), Plain).Select(run => run.Exit ?? -1));
    }

    [Fact]
    public void A_failing_suite_cannot_be_called_expected()
    {
        foreach (var command in new[] { "npm test", "CI=1 npm test", "env CI=1 dotnet test native" })
            Assert.True(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([Seen("npm run lint", 0, "ok"), Seen(command, 1, "3 failed"), Says(command, "PASSED", "Expected exit 1")])));
        // The normal run failed too, after the one that passed.
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([Seen(Plain, 0, "OK"), Seen(Guarded, 2, "refused"), Says(Guarded, "PASSED", "Expected exit 2"), Seen(Plain, 1, "failed")])));
    }

    // Owner, 27 December 2026: a mistyped folder of Planwharf and a summary that spoke of a timeout held good work back.
    [Fact]
    public void Looking_in_Planwharfs_own_folder_and_words_about_a_timeout_do_not_hold_verified_work_back()
    {
        const string look = "test -d /home/o/.config/Planwharf/data/.attempts-planwharf/results && echo ready";
        var tests = Evidence("npm test", 0, attempt: "a");
        JsonObject Work(string command) => CheckOutcomes.Aggregate([Evidence(command, 1, attempt: "a"), (JsonObject)tests.DeepClone()]);
        Assert.False(CheckOutcomes.HasUnmetRequiredChecks(Work(look)));
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(Work("test -d dist && echo ready")));
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(Work("node --test /home/o/.config/Planwharf/data/x.test.js")));

        JsonObject said = new()
        {
            ["command"] = "(worker report summary)", ["provenance"] = CheckOutcomes.Reported, ["attemptId"] = "a", ["evidence"] = "mind.test.ts timed out before the fix"
        };
        JsonObject Check(int exit) => Verifying(Evidence("npm test", exit, attempt: "b"));
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([said, Check(1)])));
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([Check(0), said])));
        Assert.False(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([said, Check(0)])));
    }

    static JsonObject Verifying(JsonObject entry) { entry[CheckOutcomes.Verification] = true; return entry; }

    // The owner's attempts 254 to 257, 22 December 2026: the work was good and was sent back twice.
    [Fact]
    public void A_check_that_failed_was_fixed_and_passed_again_and_a_builders_words_do_not_hold_verified_work_back()
    {
        const string tests = "PYTHONDONTWRITEBYTECODE=1 python3 -m unittest discover -s prova-qwen-2 -p 'test_*.py'";
        const string run = "PYTHONDONTWRITEBYTECODE=1 python3 prova-qwen-2/spese.py prova-qwen-2/spese.csv";
        var first = CheckOutcomes.Aggregate([
            Evidence("python3 /p/prova-qwen-2/spese.py /p/prova-qwen-2/spese.csv", 0, attempt: "attempt-254"),
            Evidence("python3 -m unittest discover -s /p/prova-qwen-2 -p 'test_*.py'", null, "reported", attempt: "attempt-254"),
            Evidence("python3 /p/prova-qwen-2/spese.py /tmp/nonexistent-xyz.csv", null, "reported", attempt: "attempt-254"),
            Verifying(Evidence("ls -la prova-qwen-2 && cat prova-qwen-2/spese.py", 0, attempt: "attempt-255")),
            Verifying(Evidence(tests, 0, attempt: "attempt-255")),
            Verifying(Evidence(tests, 1, attempt: "attempt-255")),
            Verifying(Evidence(tests, 0, attempt: "attempt-255")),
            Verifying(Evidence(run, 0, attempt: "attempt-255")),
            Verifying(Evidence(tests, null, "reported", attempt: "attempt-255"))]);
        Assert.Equal(CheckOutcomes.Passed, first["outcome"]!.GetValue<string>());
        Assert.False(CheckOutcomes.HasUnmetRequiredChecks(first));
        Assert.False(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Deserialize(CheckOutcomes.Serialize(first))));
        Assert.Contains(first["entries"]!.AsArray(), entry => entry!["outcome"]!.GetValue<string>() == CheckOutcomes.Failed);

        var second = CheckOutcomes.Aggregate([
            Evidence(tests, null, "reported", attempt: "attempt-256"),
            Evidence("python3 prova-qwen-2/spese.py prova-qwen-2/spese.csv", null, "reported", attempt: "attempt-256"),
            Evidence("python3 -c \"import subprocess,sys; print('check passed')\"", null, "reported", attempt: "attempt-256"),
            Verifying(Evidence("find . -name AGENTS.md -print", 0, attempt: "attempt-257")),
            Verifying(Evidence(tests, 0, attempt: "attempt-257")),
            Verifying(Evidence(run, 0, attempt: "attempt-257"))]);
        Assert.False(CheckOutcomes.HasUnmetRequiredChecks(second));
    }

    // The owner's attempts 262 and 263, 22 December 2026: the verifier's own new tests found a defect, it fixed it, ran
    // the whole suite and reported the first failure honestly. The work was sent back for that failure.
    [Fact]
    public void A_failed_part_of_the_tests_is_settled_by_a_later_run_of_all_of_them()
    {
        const string part = "python3 -B -m unittest test_spese.IndependentCategoryVerificationTests -v", all = "python3 -B -m unittest test_spese -v";
        var said = Verifying(Evidence(part, null, "reported", attempt: "attempt-263"));
        said["status"] = "FAILED";
        said["evidence"] = "Before fix: four tests ran; Unicode case-insensitive matching failed. The final full suite passed after the fix.";
        JsonObject[] work = [
            Evidence("python3 -m unittest test_spese -v", null, "reported", attempt: "attempt-262"),
            Verifying(Evidence("cat spese.py", 0, attempt: "attempt-263")),
            Verifying(Evidence(part, 1, attempt: "attempt-263")),
            Verifying(Evidence(all, 0, attempt: "attempt-263")),
            Verifying(Evidence(all, null, "reported", attempt: "attempt-263")),
            said];
        var outcome = CheckOutcomes.Aggregate(work.Select(entry => (JsonObject)entry.DeepClone()));
        Assert.Equal(CheckOutcomes.Passed, outcome["outcome"]!.GetValue<string>());
        Assert.Null(CheckOutcomes.FormatUnmetSummary(CheckOutcomes.Deserialize(CheckOutcomes.Serialize(outcome))));
        Assert.Contains(outcome["entries"]!.AsArray(), entry => entry!["outcome"]!.GetValue<string>() == CheckOutcomes.Failed);

        // The whole run came first, or failed, or a failure was only told and never seen: still held back.
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([Evidence(all, 0, attempt: "a"), Evidence(part, 1, attempt: "a")])));
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([Evidence(part, 1, attempt: "a"), Evidence(all, 1, attempt: "a")])));
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([Evidence(all, 0, attempt: "attempt-263"), said])));
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([
            Evidence(part, 1, attempt: "a"), Evidence(all, 0, attempt: "a"), Evidence(part, 1, attempt: "b")])));
    }

    [Theory]
    [InlineData("python3 -m unittest test_a -v", "python3 -B -m unittest test_a.One.test_x", true)]
    [InlineData("pytest tests", "pytest tests/test_a.py::test_x -q", true)]
    [InlineData("cd native && dotnet test Engine.Tests", "dotnet test Engine.Tests --filter Name~X", true)]
    [InlineData("npm test", "npm test", true)]
    [InlineData("dotnet build App && dotnet test Engine.Tests && dotnet test Native.Tests", "dotnet test Native.Tests --filter \"Name~X|Name~Y\" --no-restore -v normal", true)]
    [InlineData("dotnet test native/Native.Tests/Native.Tests.csproj", "dotnet test native/Native.Tests --filter \"FullyQualifiedName~X\"", true)]
    [InlineData("dotnet test native/Native.Tests/Other.csproj", "dotnet test native/Native.Tests --filter Name~X", false)]
    [InlineData("dotnet test native/Engine.Tests/Engine.Tests.csproj", "dotnet test native/Native.Tests --filter Name~X", false)]
    [InlineData("dotnet test Native.Tests; echo done", "dotnet test Native.Tests --filter Name~X", false)]
    [InlineData("dotnet build App && dotnet test Engine.Tests", "dotnet test Native.Tests --filter Name~X", false)]
    [InlineData("cd a && npm test && cd ../b && npm run lint", "cd b && npm test", false)]
    [InlineData("python3 -m unittest test_a.One", "python3 -m unittest test_a", false)]
    [InlineData("python3 -m unittest test_a", "python3 -m unittest test_ab", false)]
    [InlineData("pytest a.py", "pytest a.py b.py", false)]
    [InlineData("go test", "go test ./...", false)]
    [InlineData("dotnet test Engine.Tests", "dotnet test Engine.Tests -c Release", false)]
    [InlineData("python3 app.py", "python3 app.py bad.csv", false)]
    [InlineData("python3 app data", "python3 app data.x", false)]
    [InlineData("npm test | tail", "npm test", false)]
    [InlineData("cd a && npm test", "cd b && npm test", false)]
    public void Only_a_run_that_holds_the_same_tests_covers_a_part(string all, string part, bool covers) =>
        Assert.Equal(covers, CommandProof.Covers(all, part));

    [Fact]
    public void Work_is_still_held_back_when_its_check_proves_nothing()
    {
        var claim = Evidence("npm test", null, "reported", attempt: "build");
        // Not an independent check, a check that only read files, one that failed, one with a claim of its own.
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([claim, Evidence("npm run lint", 0, attempt: "other")])));
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([claim, Verifying(Evidence("cat a.js && rg todo src", 0, attempt: "verify"))])));
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([claim, Verifying(Evidence("npm run lint", 0, attempt: "verify")), Verifying(Evidence("node t.js", 1, attempt: "verify"))])));
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([claim, Verifying(Evidence("npm run lint", 0, attempt: "verify")), Verifying(Evidence("node t.js", null, "reported", attempt: "verify"))])));
        // A builder's failure stays until that command passes, and so does work built after the check.
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([Evidence("npm test", 1, attempt: "build"), Verifying(Evidence("npm run lint", 0, attempt: "verify"))])));
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([Verifying(Evidence("npm run lint", 0, attempt: "verify")), claim])));
        // The last run is the one that counts, and words after a failure change nothing.
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([Evidence("npm test", 0, attempt: "a"), Evidence("npm test", 1, attempt: "a")])));
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([Evidence("npm test", 1, attempt: "a"), Evidence("npm test", null, "reported", attempt: "a")])));
    }

    [Theory]
    [InlineData(null, null, 0)]
    [InlineData("first", "second", null)]
    public void Same_attempt_anonymous_or_reported_pass_cannot_clear_failure(string? first, string? second, int? exit)
    {
        var result = CheckOutcomes.Aggregate([Evidence(exit: 127, attempt: first), Evidence(exit: exit, attempt: second)]);
        Assert.Equal(CheckOutcomes.DidNotRun, result["outcome"]!.GetValue<string>());
    }

    [Fact]
    public void Persistence_recomputes_derived_fields_and_preserves_immutable_references()
    {
        var raw = Evidence(exit: 1, attempt: "attempt-1");
        raw["logPath"] = Path.Combine("evidence", "attempt-1.log");
        raw["output"] = "original\r\nraw output\n";
        var result = CheckOutcomes.Aggregate([raw]);
        var serialized = CheckOutcomes.Serialize(result);
        result["outcome"] = "passed";
        result["entries"]![0]!["outcome"] = "passed";
        result["commands"]![0]!["outcome"] = "passed";
        Assert.Equal(serialized, CheckOutcomes.Serialize(result));
        Assert.Equal(serialized, CheckOutcomes.Serialize(CheckOutcomes.Deserialize(serialized)));
        Assert.Equal(raw["output"]!.GetValue<string>(), result["entries"]![0]!["rawEvidence"]!["output"]!.GetValue<string>());
        Assert.Equal(raw["logPath"]!.GetValue<string>(), result["entries"]![0]!["rawEvidence"]!["logPath"]!.GetValue<string>());
    }

    [Fact]
    public void Technical_extraction_does_not_mutate_parity_contract_and_downgrades_missing_exit()
    {
        var technical = ActivityEvidence.TechnicalEvidence("""
            {"type":"item.completed","item":{"type":"command_execution","command":"dotnet build","exit_code":0}}
            {"type":"item.completed","item":{"type":"command_execution","command":"dotnet test"}}
            COMPLETE. PASSED.
            """, new JsonObject { ["adapter"] = "codex" });
        var original = technical.ToJsonString();
        var commands = CheckOutcomes.ExtractCommands(technical, new JsonObject { ["attemptId"] = "attempt-1" });
        Assert.Equal(original, technical.ToJsonString());
        Assert.Equal("observed", commands[0]!["provenance"]!.GetValue<string>());
        Assert.Equal("reported", commands[1]!["provenance"]!.GetValue<string>());
        Assert.Equal(2, commands.Count); // the trailing "COMPLETE. PASSED." text is not a check next to real commands
        Assert.Equal(CheckOutcomes.Unknown, CheckOutcomes.Aggregate(commands.OfType<JsonObject>())["outcome"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("PASSED", CheckOutcomes.Passed)]
    [InlineData("FAILED", CheckOutcomes.Failed)]
    [InlineData("NOT_RUN", CheckOutcomes.DidNotRun)]
    [InlineData("TIMED_OUT", CheckOutcomes.TimedOut)]
    [InlineData("SKIPPED", CheckOutcomes.Skipped)]
    [InlineData("COMPLETE", CheckOutcomes.Unknown)]
    [InlineData(null, CheckOutcomes.Unknown)]
    public void Canonical_states_are_stable(string? state, string expected)
    {
        Assert.Equal(expected, CheckOutcomes.CanonicalState(state));
    }

    [Theory]
    [InlineData("FAILED", CheckOutcomes.Failed)]
    [InlineData("SKIPPED", CheckOutcomes.Skipped)]
    [InlineData("TIMED_OUT", CheckOutcomes.TimedOut)]
    [InlineData("COMPLETE", CheckOutcomes.Unknown)]
    public void Reported_states_roll_up_without_observed_counts(string status, string expected)
    {
        var result = CheckOutcomes.Aggregate([Evidence(status: status)]);
        Assert.Equal(expected, result["outcome"]!.GetValue<string>());
        Assert.Equal(0, result["testsObserved"]!.GetValue<int>());
        Assert.Equal(1, result["testsReported"]!.GetValue<int>());
    }

    [Fact]
    public void Contradicted_pass_is_not_counted_as_an_observed_pass()
    {
        var result = CheckOutcomes.Aggregate([
            Evidence(exit: 0, attempt: "first"),
            Evidence(status: "NOT_RUN", provenance: "reported", attempt: "first")]);
        Assert.Equal(CheckOutcomes.DidNotRun, result["outcome"]!.GetValue<string>());
        Assert.Equal(0, result["observed"]!["passed"]!.GetValue<int>());
        Assert.Equal(2, result["entries"]!.AsArray().Count);
    }

    [Fact]
    public void Retry_failure_after_recovery_is_retained_and_prevents_pass()
    {
        var result = CheckOutcomes.Aggregate([
            Evidence(exit: 127, attempt: "first"), Evidence(exit: 0, attempt: "second"),
            Evidence(exit: 1, attempt: "third")]);
        Assert.Equal(CheckOutcomes.Failed, result["outcome"]!.GetValue<string>());
        Assert.Equal(3, result["entries"]!.AsArray().Count);
    }

    [Fact]
    public void Same_command_with_distinct_case_or_quoted_whitespace_is_not_a_retry()
    {
        var result = CheckOutcomes.Aggregate([
            Evidence("tool 'A  B'", 1, attempt: "first"),
            Evidence("tool 'A B'", 0, attempt: "second"),
            Evidence("tool 'a  b'", 0, attempt: "second")]);
        Assert.Equal(3, result["commands"]!.AsArray().Count);
        Assert.Equal(CheckOutcomes.Failed, result["outcome"]!.GetValue<string>());
    }

    [Fact]
    public void Anonymous_output_cannot_supersede_a_failed_command()
    {
        var result = CheckOutcomes.Aggregate([
            Evidence("dotnet test", 1, attempt: "first"), Evidence("", 0, attempt: "second")]);
        Assert.Equal(2, result["commands"]!.AsArray().Count);
        Assert.Equal(CheckOutcomes.Failed, result["outcome"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("timedOut", CheckOutcomes.TimedOut)]
    [InlineData("launchFailed", CheckOutcomes.DidNotRun)]
    public void Runtime_failure_flags_do_not_need_a_command_exit(string flag, string expected)
    {
        var raw = Evidence();
        raw[flag] = true;
        var result = CheckOutcomes.Classify(raw);
        Assert.Equal(expected, result["outcome"]!.GetValue<string>());
        Assert.Equal("observed", result["provenance"]!.GetValue<string>());
    }

    [Fact]
    public void Serialization_is_independent_of_raw_property_order_and_does_not_mutate_inputs()
    {
        var raw = Evidence(exit: 0);
        var before = raw.ToJsonString();
        var reversed = new JsonObject(raw.Reverse().Select(pair => new KeyValuePair<string, JsonNode?>(pair.Key, pair.Value?.DeepClone())));
        Assert.Equal(CheckOutcomes.Serialize(CheckOutcomes.Aggregate([raw])), CheckOutcomes.Serialize(CheckOutcomes.Aggregate([reversed])));
        Assert.Equal(before, raw.ToJsonString());
    }

    [Fact]
    public void Malformed_and_legacy_evidence_never_fabricate_a_pass()
    {
        var mixed = CheckOutcomes.Aggregate([Evidence(exit: 0)]);
        mixed["entries"]!.AsArray().Add((JsonNode?)null);
        Assert.Equal(CheckOutcomes.Unknown, CheckOutcomes.Recompute(mixed)["outcome"]!.GetValue<string>());
        var legacy = CheckOutcomes.Deserialize("""{"outcome":"passed","entries":[{"command":"test","status":"PASSED"}]}""");
        Assert.Equal(CheckOutcomes.Unknown, legacy["outcome"]!.GetValue<string>());
        Assert.Equal(0, legacy["observed"]!["passed"]!.GetValue<int>());
        Assert.Throws<System.Text.Json.JsonException>(() => CheckOutcomes.Deserialize("[]"));
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => CheckOutcomes.Deserialize("{"));
        var corruptRaw = CheckOutcomes.Aggregate([Evidence(exit: 0)]);
        corruptRaw["entries"]![0]!["rawEvidence"] = null;
        Assert.Equal(CheckOutcomes.Unknown, CheckOutcomes.Recompute(corruptRaw)["outcome"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("claude", """{"type":"assistant","message":{"content":[{"type":"tool_use","name":"Bash","input":{"command":"dotnet test"}}]}}""")]
    [InlineData("antigravity", """{"step_update":{"step_type":"tool","state":"DONE","tool_name":"run_command","tool_info":{"parameters":{"CommandLine":"dotnet test"}}}}""")]
    [InlineData("codex", """{"type":"item.completed","item":{"type":"command_execution","command":"dotnet test"}}""")]
    [InlineData("codex", "PASSED")]
    public void Streams_without_recorded_exits_remain_reported(string adapter, string tail)
    {
        var entries = CheckOutcomes.ExtractCommands(ActivityEvidence.TechnicalEvidence(tail, new JsonObject { ["adapter"] = adapter }));
        Assert.Single(entries);
        Assert.Equal("reported", entries[0]!["provenance"]!.GetValue<string>());
        Assert.NotEqual(CheckOutcomes.Passed, CheckOutcomes.Aggregate(entries.OfType<JsonObject>())["outcome"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(0, CheckOutcomes.Passed)]
    [InlineData(1, CheckOutcomes.Failed)]
    public void An_antigravity_command_reports_its_exit_code_as_observed(int code, string expected)
    {
        var tail = "{\"event\":\"step_update\",\"step_update\":{\"step_index\":4,\"state\":\"DONE\",\"step_type\":\"tool\",\"tool_name\":\"run_command\",\"tool_info\":{\"name\":\"run_command\",\"parameters\":{\"CommandLine\":\"npm test\"},\"output\":\"Command exited with code " + code + ".\\n\\nCommand output:\\nok\\r\\n\"}}}";
        var entries = CheckOutcomes.ExtractCommands(ActivityEvidence.TechnicalEvidence(tail, new JsonObject { ["adapter"] = "antigravity" }));
        var entry = Assert.IsType<JsonObject>(Assert.Single(entries));
        Assert.Equal("observed", entry["provenance"]!.GetValue<string>());
        Assert.Equal(code, entry["exitCode"]!.GetValue<int>());
        Assert.Equal(expected, CheckOutcomes.Aggregate(entries.OfType<JsonObject>())["outcome"]!.GetValue<string>());
    }

    [Fact]
    public void Persisted_retry_history_recovers_after_reload_without_duplicating_evidence()
    {
        // A private fixture under the test output directory, never a personal notebook.
        var directory = Path.Combine(AppContext.BaseDirectory, "check-outcomes-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "checks.json");
            var first = CheckOutcomes.Aggregate([Evidence(exit: 127, attempt: "attempt-1")]);
            File.WriteAllText(path, CheckOutcomes.Serialize(first));
            var restored = CheckOutcomes.Deserialize(File.ReadAllText(path));
            var evidence = restored["entries"]!.AsArray().OfType<JsonObject>().ToList();
            evidence.Add(Evidence(exit: 0, attempt: "attempt-2"));
            var retry = CheckOutcomes.Aggregate(evidence);
            File.WriteAllText(path, CheckOutcomes.Serialize(retry));
            var recovered = CheckOutcomes.Deserialize(File.ReadAllText(path));
            Assert.Equal(CheckOutcomes.Passed, recovered["outcome"]!.GetValue<string>());
            Assert.Equal(2, recovered["entries"]!.AsArray().Count);
            Assert.Equal(1, recovered["testsObserved"]!.GetValue<int>());
            Assert.Equal(CheckOutcomes.DidNotRun, recovered["entries"]![0]!["outcome"]!.GetValue<string>());
            Assert.Equal(File.ReadAllText(path), CheckOutcomes.Serialize(CheckOutcomes.Recompute(recovered)));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Numeric_exit_codes_have_identical_meaning_before_and_after_json_reload()
    {
        foreach (var exit in new JsonNode?[] { JsonValue.Create(0L), JsonValue.Create(127L), JsonValue.Create(0.0),
            JsonValue.Create(1.5), JsonValue.Create(long.MaxValue), JsonValue.Create("0"), null })
        {
            var raw = Evidence();
            raw["exitCode"] = exit;
            var before = CheckOutcomes.Classify(raw);
            var after = CheckOutcomes.Classify(JsonNode.Parse(raw.ToJsonString())!.AsObject());
            Assert.Equal(before.ToJsonString(), after.ToJsonString());
        }
        var integer = Evidence();
        integer["exitCode"] = 0L;
        Assert.Equal("observed", CheckOutcomes.Classify(integer)["provenance"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(127, null, null, false)]
    [InlineData(null, "command not found", null, false)]
    [InlineData(null, null, "NOT_RUN", false)]
    [InlineData(null, null, null, true)]
    public void Did_not_run_edge_states_block_completion_and_recompute_deterministically(
        int? exit, string? output, string? status, bool launchFailed)
    {
        var raw = Evidence("dotnet test", exit: exit, status: status ?? "");
        if (output is not null) raw["output"] = output;
        if (launchFailed) raw["launchFailed"] = true;

        var aggregated = CheckOutcomes.Aggregate([raw]);
        Assert.Equal(CheckOutcomes.DidNotRun, aggregated["outcome"]!.GetValue<string>());
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(aggregated));
        Assert.Single(CheckOutcomes.UnresolvedRequiredCommands(aggregated));

        var roundTripped = CheckOutcomes.Recompute(CheckOutcomes.Deserialize(CheckOutcomes.Serialize(aggregated)));
        Assert.Equal(CheckOutcomes.Serialize(aggregated), CheckOutcomes.Serialize(roundTripped));
    }

    [Fact]
    public void Failed_and_timed_out_required_checks_block_completion_and_recompute_deterministically()
    {
        var failed = CheckOutcomes.Aggregate([Evidence("dotnet test", exit: 1, status: "FAILED")]);
        Assert.Equal(CheckOutcomes.Failed, failed["outcome"]!.GetValue<string>());
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(failed));
        Assert.Single(CheckOutcomes.UnresolvedRequiredCommands(failed));
        Assert.Equal(CheckOutcomes.Serialize(failed),
            CheckOutcomes.Serialize(CheckOutcomes.Recompute(CheckOutcomes.Deserialize(CheckOutcomes.Serialize(failed)))));

        var timedOutRaw = Evidence("dotnet test", exit: null, status: "TIMED_OUT");
        timedOutRaw["timedOut"] = true;
        var timedOut = CheckOutcomes.Aggregate([timedOutRaw]);
        Assert.Equal(CheckOutcomes.TimedOut, timedOut["outcome"]!.GetValue<string>());
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(timedOut));
        Assert.Single(CheckOutcomes.UnresolvedRequiredCommands(timedOut));
        Assert.Equal(CheckOutcomes.Serialize(timedOut),
            CheckOutcomes.Serialize(CheckOutcomes.Recompute(CheckOutcomes.Deserialize(CheckOutcomes.Serialize(timedOut)))));
    }

    [Fact]
    public void Reported_only_pass_and_unknown_required_checks_block_completion()
    {
        var reportedOnly = CheckOutcomes.Aggregate([Evidence("dotnet test", exit: null, provenance: "reported", status: "PASSED")]);
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(reportedOnly));
        Assert.Equal(0, reportedOnly["testsObserved"]!.GetValue<int>());
        Assert.True(reportedOnly["testsReported"]!.GetValue<int>() >= 1);
        Assert.Single(CheckOutcomes.UnresolvedRequiredCommands(reportedOnly));
        Assert.Equal(CheckOutcomes.Serialize(reportedOnly),
            CheckOutcomes.Serialize(CheckOutcomes.Recompute(CheckOutcomes.Deserialize(CheckOutcomes.Serialize(reportedOnly)))));

        var unknown = CheckOutcomes.Aggregate([Evidence("dotnet test", exit: null, provenance: "reported", status: "COMPLETE")]);
        Assert.Equal(CheckOutcomes.Unknown, unknown["outcome"]!.GetValue<string>());
        Assert.NotEqual(CheckOutcomes.Passed, reportedOnly["outcome"]!.GetValue<string>());
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(unknown));
        Assert.Single(CheckOutcomes.UnresolvedRequiredCommands(unknown));
        Assert.Equal(CheckOutcomes.Serialize(unknown),
            CheckOutcomes.Serialize(CheckOutcomes.Recompute(CheckOutcomes.Deserialize(CheckOutcomes.Serialize(unknown)))));
    }

    [Fact]
    public void Zero_runtime_checks_skipped_and_observed_passed_do_not_block_completion()
    {
        var zeroRuntime = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["outcome"] = CheckOutcomes.Unknown,
            ["runtimeChecks"] = 0,
            ["requiredChecks"] = 0,
            ["testsObserved"] = 0,
            ["testsReported"] = 0,
            ["entries"] = new JsonArray(),
            ["commands"] = new JsonArray()
        };
        Assert.False(CheckOutcomes.HasUnmetRequiredChecks(zeroRuntime));
        Assert.Empty(CheckOutcomes.UnresolvedRequiredCommands(zeroRuntime));
        var zeroRuntimeSerialized = CheckOutcomes.Serialize(zeroRuntime);
        var zeroRuntimeAgain = CheckOutcomes.Deserialize(zeroRuntimeSerialized);
        Assert.Equal(0, zeroRuntimeAgain["runtimeChecks"]!.GetValue<int>());
        Assert.Equal(0, zeroRuntimeAgain["requiredChecks"]!.GetValue<int>());
        Assert.False(CheckOutcomes.HasUnmetRequiredChecks(zeroRuntimeAgain));
        Assert.Equal(zeroRuntimeSerialized, CheckOutcomes.Serialize(CheckOutcomes.Recompute(zeroRuntimeAgain)));

        var skipped = CheckOutcomes.Aggregate([Evidence("dotnet test", exit: null, provenance: "reported", status: "SKIPPED")]);
        Assert.Equal(CheckOutcomes.Skipped, skipped["outcome"]!.GetValue<string>());
        Assert.False(CheckOutcomes.HasUnmetRequiredChecks(skipped));
        Assert.Empty(CheckOutcomes.UnresolvedRequiredCommands(skipped));
        Assert.Equal(CheckOutcomes.Serialize(skipped),
            CheckOutcomes.Serialize(CheckOutcomes.Recompute(CheckOutcomes.Deserialize(CheckOutcomes.Serialize(skipped)))));

        var observedPass = CheckOutcomes.Aggregate([Evidence("dotnet test", exit: 0, provenance: "observed", status: "PASSED")]);
        Assert.Equal(CheckOutcomes.Passed, observedPass["outcome"]!.GetValue<string>());
        Assert.Equal("observed", observedPass["commands"]![0]!["provenance"]!.GetValue<string>());
        Assert.False(CheckOutcomes.HasUnmetRequiredChecks(observedPass));
        Assert.Empty(CheckOutcomes.UnresolvedRequiredCommands(observedPass));
        Assert.Equal(CheckOutcomes.Serialize(observedPass),
            CheckOutcomes.Serialize(CheckOutcomes.Recompute(CheckOutcomes.Deserialize(CheckOutcomes.Serialize(observedPass)))));
    }
}
