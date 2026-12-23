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

    [Fact]
    public void The_owners_verification_settles_what_the_worker_before_it_only_reported()
    {
        const string path = "PATH=\"$HOME/.nvm/versions/node/v22.24.0/bin:$PATH\" ";
        string[] verified = [path + "npm --prefix packages/brain run typecheck", path + "node --test packages/brain/test/provider.test.ts",
            path + "node --test packages/brain/test/cerebellum.test.ts", path + "npm --prefix packages/brain test", "git diff --check"];
        var log = string.Concat(verified.Select(command => Ran(command, "Command exited with code 0.\n\nCommand output:\n ok\r\n")));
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
