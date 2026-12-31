using System.Text.Json.Nodes;
using Xunit;

namespace Planwharf.Engine.Tests;

public class ClaudeCheckEvidenceTests
{
    static string Ran(string id, string command, string? content, bool error = false, bool background = false)
    {
        var input = new JsonObject { ["command"] = command };
        if (background) input["run_in_background"] = true;
        var use = new JsonObject { ["type"] = "assistant", ["message"] = new JsonObject { ["content"] = new JsonArray(new JsonObject
            { ["type"] = "tool_use", ["id"] = id, ["name"] = "Bash", ["input"] = input }) } }.ToJsonString();
        if (content is null) return use + "\n";
        return use + "\n" + new JsonObject { ["type"] = "user", ["message"] = new JsonObject { ["role"] = "user", ["content"] = new JsonArray(new JsonObject
            { ["type"] = "tool_result", ["content"] = content, ["is_error"] = error, ["tool_use_id"] = id }) } }.ToJsonString() + "\n";
    }

    static JsonObject Result(params string[] checks) => new()
    {
        ["attemptId"] = "attempt-243", ["status"] = "COMPLETE", ["summary"] = "Done", ["blockers"] = new JsonArray(),
        ["tests"] = new JsonArray(checks.Select(check => (JsonNode)new JsonObject { ["command"] = check, ["status"] = "PASSED", ["evidence"] = "ok" }).ToArray())
    };

    static JsonObject Classify(string log, params string[] checks) =>
        WorkerResult.ClassifyChecks(Result(checks), 0, ActivityEvidence.ClaudeCheckEvidence(log, checks));

    static string Outcome(JsonObject checks) => checks["outcome"]!.GetValue<string>();

    [Fact]
    public void A_claude_workers_checks_are_confirmed_by_the_exits_in_its_log()
    {
        // The check names are the owner's (attempt-243, 21 December 2026).
        const string path = "PATH=/home/me/.nvm/versions/node/v22.24.0/bin:$PATH ";
        var log = Ran("a", "grep -rn nothing src", "Exit code 1", error: true)
            + Ran("b", "cd /home/me/ai/packages/brain && " + path + "npm test 2>&1", "116 pass")
            + Ran("c", path + "npm run typecheck", "")
            + Ran("d", "git diff --exit-code 'stash@{0}' fe829be -- packages/brain", "")
            // Partial messages fill the end of a real log.
            + string.Concat(Enumerable.Repeat("{\"type\":\"stream_event\",\"event\":{\"type\":\"content_block_delta\"}}\n", 3000));
        var checks = Classify(log, path + "npm test (cwd packages/brain)", path + "npm run typecheck (cwd packages/brain)",
            "git diff --exit-code 'stash@{0}' fe829be -- packages/brain (repository root)");
        Assert.Equal("passed", Outcome(checks));
        Assert.Equal(3, checks["testsObserved"]!.GetValue<int>());
        Assert.False(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Recompute(checks)));
    }

    // Owner, 29 December 2026: the finished job 80c.3 was sent back twice, because its check was written with "python" and
    // Ubuntu has only "python3", which had passed.
    const string Asked = "python .agents/check-updates.py", Passed3 = "python3 .agents/check-updates.py";
    const string Missing = "Exit code 127\n/bin/bash: line 1: python: command not found";

    static JsonObject Python(string log, string status, params string[] checks)
    {
        var result = Result(checks);
        result["tests"]![0]!["status"] = status;
        result["tests"]![0]!["evidence"] = status == "PASSED" ? "ok" : "python: command not found";
        return CheckOutcomes.Recompute(WorkerResult.ClassifyChecks(result, 0, ActivityEvidence.ClaudeCheckEvidence(log, checks)));
    }

    [Theory]
    [InlineData("PASSED")]
    [InlineData("NOT_RUN")]
    [InlineData("FAILED")]
    public void Python3_settles_a_check_written_with_python_when_python_is_missing(string status)
    {
        var (missing, passed) = (Ran("a", Asked, Missing, error: true), Ran("b", "cd /home/me/p && " + Passed3, "UPDATES AVAILABLE"));
        foreach (var log in new[] { missing + passed, passed, passed + missing })
            foreach (var checks in new[] { new[] { Asked }, new[] { Asked, Passed3 } })
            {
                var outcome = Python(log, status, checks);
                Assert.Equal("passed", Outcome(outcome));
                Assert.False(CheckOutcomes.HasUnmetRequiredChecks(outcome));
            }
    }

    [Theory]
    [InlineData(Passed3, "Exit code 1\nUNKNOWN", null, null)]
    [InlineData("python3 other.py", "ok", null, null)]
    [InlineData(Passed3 + " | tail -3", "ok", null, null)]
    // Here python is there and says that the check fails: another Python does not take that back.
    [InlineData(Passed3, "ok", Asked, "Exit code 1\nbroken")]
    public void Python3_settles_nothing_else(string first, string firstOutput, string? second, string? secondOutput)
    {
        string Log(string id, string command, string output) => Ran(id, command, output, error: output.StartsWith("Exit code", StringComparison.Ordinal));
        var one = Log("a", first, firstOutput);
        var two = second is null ? Ran("b", Asked, Missing, error: true) : Log("b", second, secondOutput!);
        foreach (var log in new[] { one + two, two + one })
            Assert.True(CheckOutcomes.HasUnmetRequiredChecks(Python(log, "NOT_RUN", Asked)), log);
    }

    [Fact]
    public void A_failed_exit_outranks_the_workers_pass()
    {
        Assert.Equal("failed", Outcome(Classify(Ran("a", "npm test", "Exit code 1\n1 failed", error: true), "npm test")));
    }

    [Fact]
    public void The_last_run_of_a_check_counts()
    {
        var fail = Ran("a", "npm test", "Exit code 1\n1 failed", error: true);
        var pass = Ran("b", "npm test", "ok");
        Assert.Equal("passed", Outcome(Classify(fail + pass, "npm test")));
        Assert.Equal("failed", Outcome(Classify(pass + fail, "npm test")));
    }

    [Fact]
    public void Commands_without_an_exit_of_their_own_confirm_nothing()
    {
        foreach (var log in new[]
        {
            "",
            Ran("a", "npm test", null),
            Ran("a", "npm test", "Command running in background with ID: b1", background: true),
            Ran("a", "npm test", "Command running in background with ID: b1"),
            Ran("a", "npm test", "<tool_use_error>Blocked</tool_use_error>", error: true),
            Ran("a", "npm test; echo EXIT=$?", "1 failed\nEXIT=1"),
            Ran("a", "npm test | tail -5", "1 failed"),
            Ran("a", "npm test || true", "1 failed"),
            Ran("a", "echo 'npm test'", "npm test"),
        })
        {
            var checks = Classify(log, "npm test");
            Assert.NotEqual("passed", Outcome(checks));
            Assert.True(CheckOutcomes.HasUnmetRequiredChecks(checks));
        }
    }

    [Theory]
    [InlineData("npm test", "npm test", CommandProof.Relation.IsCheck)]
    [InlineData("cd a/b && npm test", "npm test (cwd b)", CommandProof.Relation.IsCheck)]
    [InlineData("cd a/c && npm test", "npm test (cwd b)", CommandProof.Relation.Unrelated)]
    [InlineData("cd b && npm test", "cd a && npm test", CommandProof.Relation.Unrelated)]
    [InlineData("npm test &&\nnpm run lint", "npm test", CommandProof.Relation.ProvesPass)]
    [InlineData("npm test && npm run lint", "npm test && npm run lint > out.txt", CommandProof.Relation.IsCheck)]
    [InlineData("npm test\nnpm run lint", "npm test", CommandProof.Relation.Unclear)]
    [InlineData("npm test\nnpm run lint", "npm run lint", CommandProof.Relation.IsCheck)]
    [InlineData("npm test & wait", "npm test", CommandProof.Relation.Unrelated)]
    [InlineData("npm test -- --only a", "npm test", CommandProof.Relation.Unrelated)]
    [InlineData("echo \"a && npm test\"", "npm test", CommandProof.Relation.Unrelated)]
    [InlineData("(npm test)", "npm test", CommandProof.Relation.Unrelated)]
    public void Only_the_checks_own_exit_code_settles_it(string ran, string check, CommandProof.Relation expected) =>
        Assert.Equal(expected, CommandProof.Relate(ran, check));

    static JsonObject Entry(string command, string attempt, int? exit = null)
    {
        var entry = new JsonObject { ["command"] = command, ["attemptId"] = attempt, ["status"] = "PASSED", ["provenance"] = exit is null ? "reported" : "observed" };
        if (exit is { } code) entry["exitCode"] = code;
        return entry;
    }

    [Fact]
    public void A_later_observed_run_confirms_a_reported_pass_written_differently()
    {
        var reported = Entry("npm test (cwd packages/brain)", "attempt-243");
        Assert.Equal("passed", Outcome(CheckOutcomes.Aggregate([reported, Entry("npm test", "attempt-245", 0)])));
        Assert.NotEqual("passed", Outcome(CheckOutcomes.Aggregate([reported])));
        Assert.Equal("failed", Outcome(CheckOutcomes.Aggregate([reported, Entry("npm test", "attempt-245", 1)])));
        // An earlier attempt's run does not confirm a later claim.
        Assert.NotEqual("passed", Outcome(CheckOutcomes.Aggregate([Entry("npm test", "attempt-240", 0), reported])));
    }

    [Fact]
    public void A_reported_command_that_only_shows_something_does_not_hold_back_confirmed_tests()
    {
        // The owner's attempt-248 and attempt-249 (21 December 2026).
        JsonObject[] shown = [Entry("git branch --show-current", "attempt-248"), Entry("git rev-parse feat/life", "attempt-248"), Entry("git merge-base fix/brain feat/life", "attempt-248")];
        var checks = CheckOutcomes.Aggregate([.. shown, Entry("npm test", "attempt-249", 0)]);
        Assert.Equal("passed", Outcome(checks));
        Assert.False(CheckOutcomes.HasUnmetRequiredChecks(checks));
        // Alone they prove nothing, and a test that was only reported, or one that failed, still blocks. A look that
        // failed does not (owner, 31 December 2026).
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate(shown)));
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([Entry("npm run lint", "attempt-248"), Entry("npm test", "attempt-249", 0)])));
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([Entry("npm run lint", "attempt-248", 1), Entry("npm test", "attempt-249", 0)])));
        Assert.False(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.Aggregate([Entry("git log -5", "attempt-248", 128), Entry("npm test", "attempt-249", 0)])));
    }

    [Theory]
    [InlineData("git log -5 --oneline fix/brain", true)]
    [InlineData("PATH=/a/bin:$PATH node --version (repository root)", true)]
    [InlineData("cd packages/brain && git status --short", true)]
    [InlineData("git diff --exit-code 'stash@{0}' fe829be -- packages/brain", false)]
    [InlineData("git diff --cached --check", false)]
    [InlineData("git merge-base --is-ancestor a b", false)]
    [InlineData("git branch -D old", false)]
    [InlineData("git status && npm test", false)]
    [InlineData("cat a | grep b", false)]
    [InlineData("npm test -v", false)]
    [InlineData("npm test", false)]
    public void Only_commands_that_test_nothing_are_information(string command, bool expected) =>
        Assert.Equal(expected, CommandProof.OnlyShows(command));
}
