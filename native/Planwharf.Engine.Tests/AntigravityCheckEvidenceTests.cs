using System.Text;
using System.Text.Json.Nodes;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Engine.Tests;

public class AntigravityCheckEvidenceTests
{
    static string Ran(string command, string output, string state = "DONE") => new JsonObject
    {
        ["event"] = "step_update",
        ["step_update"] = new JsonObject
        {
            ["state"] = state, ["step_type"] = "tool", ["tool_name"] = "run_command",
            ["tool_info"] = new JsonObject { ["name"] = "run_command", ["parameters"] = new JsonObject { ["CommandLine"] = command }, ["output"] = output }
        }
    }.ToJsonString() + "\n";

    static JsonObject Classify(string log, params string[] checks) => WorkerResult.ClassifyChecks(new JsonObject
    {
        ["attemptId"] = "attempt-288", ["status"] = "COMPLETE", ["summary"] = "Done", ["blockers"] = new JsonArray(),
        ["tests"] = new JsonArray(checks.Select(check => (JsonNode)new JsonObject { ["command"] = check, ["status"] = "PASSED", ["evidence"] = "ok" }).ToArray())
    }, 0, ActivityEvidence.AntigravityCheckEvidence(log, checks));

    static string Outcome(JsonObject checks) => checks["outcome"]!.GetValue<string>();

    [Fact]
    public void The_checks_an_antigravity_worker_ran_are_confirmed_wherever_they_are_in_its_log()
    {
        const string path = "PATH=\"$HOME/.nvm/versions/node/v22.24.0/bin:$PATH\" ";
        var log = Ran("cd packages/brain && " + path + "npm test", "Command exited with code 0.\n\nCommand output:\n 170 pass")
            + Ran(path + "npm --prefix packages/brain run typecheck", "Command exited with code 0.\n")
            + string.Concat(Enumerable.Repeat("{\"event\":\"step_update\",\"step_update\":{\"step_type\":\"text\",\"text\":\"word\"}}\n", 3000));
        var checks = Classify(log, "cd packages/brain && " + path + "npm test", path + "npm --prefix packages/brain run typecheck");
        Assert.Equal("passed", Outcome(checks));
        Assert.Equal(2, checks["testsObserved"]!.GetValue<int>());
        Assert.False(CheckOutcomes.HasUnmetRequiredChecks(checks));
    }

    // Owner's attempt-353, 24 December 2026: the log cuts a command at 512 characters.
    [Fact]
    public void A_long_check_is_known_by_its_beginning_unless_another_one_begins_the_same_way()
    {
        var check = "node -e \"" + new string('a', 600) + "\"";
        var cut = check[..512] + "…";
        Assert.False(CheckOutcomes.HasUnmetRequiredChecks(Classify(Ran(cut, "Command exited with code 0.\n"), check)));
        Assert.Equal("failed", Outcome(Classify(Ran(cut, "Command exited with code 1.\n"), check)));
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(Classify(Ran(cut, "Command exited with code 0.\n"), check, check + " again")));
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(Classify(Ran("node -e…", "Command exited with code 0.\n"), "node -e 1")));
    }

    [Fact]
    public void The_owners_verification_settles_what_the_worker_before_it_only_reported()
    {
        const string path = "PATH=\"$HOME/.nvm/versions/node/v22.24.0/bin:$PATH\" ";
        string[] verified = [path + "npm --prefix packages/brain run typecheck", path + "node --test packages/brain/test/provider.test.ts",
            path + "node --test packages/brain/test/cerebellum.test.ts", path + "npm --prefix packages/brain test", "git diff --check", "git status --short"];
        var log = string.Concat(verified.Select(command => Ran(command,
            // Its longest output, the whole suite, began with a notice.
            (command.EndsWith("brain test", StringComparison.Ordinal) ? "The tool's output was truncated due to being too long. You can find the full output in a file at file:///home/me/output.txt.\n\nHere is a preview with the middle of the output truncated:\n" : "")
            + "Command exited with code 0.\n\nCommand output:\n ok\r\n")));
        string[] built = [path + "node --test test/provider.test.ts", path + "node --test test/cerebellum.test.ts", path + "npm test"];
        var entries = built.Select(command => new JsonObject { ["command"] = command, ["attemptId"] = "attempt-287", ["status"] = "PASSED", ["provenance"] = "reported" }).ToList();
        foreach (var entry in Classify(log, verified)["entries"]!.AsArray().OfType<JsonObject>())
        {
            (entry["rawEvidence"] as JsonObject ?? entry)[CheckOutcomes.Verification] = true;
            entries.Add(entry);
        }
        var checks = CheckOutcomes.Aggregate(entries);
        Assert.Null(CheckOutcomes.FormatUnmetSummary(checks));
        Assert.False(CheckOutcomes.HasUnmetRequiredChecks(checks));
    }

    // The three ways in the owner's logs (23 December 2026): 1013 plain, 241 with the notice, 187 with a duration.
    [Theory]
    [InlineData("")]
    [InlineData("Duration: 3s\n")]
    [InlineData("Duration: 1m20s\n")]
    [InlineData("The tool's output was truncated due to being too long. You can find the full output in a file at file:///home/me/.gemini/antigravity-cli/brain/74c0/.system_generated/steps/37/output.txt.\n\nHere is a preview with the middle of the output truncated:\n")]
    [InlineData("The tool's output was truncated due to being too long. You can find the full output in a file at file:///home/me/output.txt.\n\nHere is a preview with the middle of the output truncated:\nDuration: 12s\n")]
    public void An_exit_is_read_after_the_notices_before_it(string before)
    {
        foreach (var (code, outcome) in new[] { (0, "passed"), (1, "failed") })
        {
            var log = Ran("npm test", before + $"Command exited with code {code}.\n\nCommand output:\n\r\n> test\r\n");
            Assert.Equal(outcome, Outcome(Classify(log, "npm test")));
            var tail = ActivityEvidence.TechnicalEvidence(log, new JsonObject { ["adapter"] = "antigravity", ["provider"] = "antigravity" });
            Assert.Equal(code, tail["entries"]![0]!["exitCode"]!.GetValue<int>());
        }
    }

    [Fact]
    public void An_exit_printed_by_the_command_itself_is_not_its_exit()
    {
        Assert.Equal("unknown", Outcome(Classify(Ran("npm test", "log of another run:\nCommand exited with code 0.\n"), "npm test")));
    }

    [Fact]
    public void A_failed_exit_outranks_the_workers_pass_and_the_last_run_counts()
    {
        var pass = Ran("npm test", "Command exited with code 0.\n");
        var fail = Ran("npm test", "Command exited with code 1.\n\nCommand output:\n 1 failed");
        Assert.Equal("failed", Outcome(Classify(pass + fail, "npm test")));
        Assert.Equal("passed", Outcome(Classify(fail + pass, "npm test")));
    }

    [Fact]
    public void A_command_with_no_exit_or_still_running_or_another_one_confirms_nothing()
    {
        Assert.Equal("unknown", Outcome(Classify(Ran("npm test", "ok") + Ran("npm test", "Command exited with code 0.", "ACTIVE")
            + Ran("cat notes.txt", "Command exited with code 0."), "npm test")));
    }
}
