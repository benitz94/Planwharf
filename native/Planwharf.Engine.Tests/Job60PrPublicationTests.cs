using System.Text.Json.Nodes;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Engine.Tests;

public sealed class Job60PrPublicationTests
{
    [Fact]
    public async Task Same_repository_path_on_another_push_host_is_rejected_before_fetch()
    {
        var fetched = false;
        var check = new PrCheck((_, command, args) =>
        {
            if (args[0] == "fetch") fetched = true;
            var reply = command == "gh"
                ? new PrCommandResult(0, "{\"state\":\"OPEN\",\"headRefName\":\"topic/fix\",\"baseRefName\":\"main\",\"headRepository\":\"owner/repo\"}")
                : args[0] == "remote"
                    ? new PrCommandResult(0, args.Contains("--push")
                        ? "https://different-host.invalid/owner/repo.git"
                        : "https://github.com/owner/repo.git")
                    : new PrCommandResult(1, Stderr: "No commands after remote validation are expected.");
            return Task.FromResult(reply);
        });

        var result = await check.PrepareFix("project", 60, "unused");

        Assert.False(result["ok"]!.GetValue<bool>());
        Assert.False(fetched);
        Assert.Contains("destination", result["reason"]!.GetValue<string>());
    }

    [Fact]
    public async Task Different_push_url_is_rejected_before_fetch()
    {
        var fake = new FakeGit();
        fake.Reply(stdout: "{\"state\":\"OPEN\",\"headRefName\":\"feature/fix\",\"baseRefName\":\"main\",\"headRepository\":\"owner/repo\"}");
        fake.Reply(stdout: "https://github.com/owner/repo.git");
        fake.Reply(stdout: "https://github.com/other/repo.git");
        var result = await new PrCheck(fake.Run).PrepareFix("project", 60, "unused");
        Assert.False(result["ok"]!.GetValue<bool>());
        Assert.DoesNotContain(fake.Calls, call => call.Arguments.Contains("fetch"));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"headRepository\":{\"name\":\"repo\"},\"headRepositoryOwner\":{\"login\":\"fork\"}}")]
    public async Task Missing_or_fork_head_identity_cannot_fall_back_to_origin(string metadata)
    {
        var pr = JsonNode.Parse(metadata)!.AsObject();
        pr["headRefName"] = "topic/fix";
        pr["baseRefName"] = "main";
        pr["state"] = "OPEN";
        var fetched = false;
        var check = new PrCheck((_, command, args) =>
        {
            if (args[0] == "fetch") fetched = true;
            return Task.FromResult(new PrCommandResult(0,
                command == "gh" ? pr.ToJsonString() : "https://github.com/original/repo.git"));
        });
        var result = await check.PrepareFix("project", 60, "unused");
        Assert.False(result["ok"]!.GetValue<bool>());
        Assert.False(fetched);
    }

    sealed class FakeGit
    {
        public readonly List<(string Folder, string Command, string[] Arguments)> Calls = [];
        readonly Queue<PrCommandResult> replies = new();

        public void Reply(int status = 0, string stdout = "", string stderr = "") => replies.Enqueue(new(status, stdout, stderr));

        public Task<PrCommandResult> Run(string folder, string command, string[] arguments)
        {
            Calls.Add((folder, command, arguments));
            Assert.NotEmpty(replies);
            return Task.FromResult(replies.Dequeue());
        }
    }

    static JsonObject Fix(string branch = "feature/fix", string before = "before", params string[] conflicts)
    {
        var files = new JsonArray();
        foreach (var conflict in conflicts) files.Add(conflict);
        return new JsonObject { ["branch"] = branch, ["before"] = before, ["conflicts"] = files };
    }

    [Fact]
    public async Task Failed_initial_head_read_is_not_a_prepared_fix()
    {
        var fake = new FakeGit();
        fake.Reply(); // fetch
        fake.Reply(); // worktree add
        fake.Reply(1, stderr: "HEAD unavailable");

        var result = await new PrCheck(fake.Run).PrepareWorktree("project", "feature/fix", "main", [], "worktree");

        Assert.Equal("false", result["ok"]?.ToString());
        Assert.Equal("true", result["kept"]?.ToString());
        Assert.Contains("HEAD", result["reason"]?.ToString());
        Assert.DoesNotContain(fake.Calls, call => call.Arguments.Contains("merge"));
    }

    [Fact]
    public async Task Failed_conflict_inspection_keeps_worktree_and_never_publishes()
    {
        var fake = new FakeGit();
        fake.Reply(); // unresolved diff
        fake.Reply(2, stderr: "git diff unavailable");

        var result = await new PrCheck(fake.Run).FinishFix("project", "worktree", Fix(conflicts: ["file.cs"]), 60);

        Assert.Equal("false", result["ok"]?.ToString());
        Assert.Equal("true", result["kept"]?.ToString());
        Assert.DoesNotContain(fake.Calls, call => call.Arguments.Contains("push"));
    }

    [Fact]
    public async Task Marker_inspection_error_is_not_treated_as_no_markers()
    {
        var fake = new FakeGit();
        fake.Reply(); // no unresolved files
        fake.Reply(2, stderr: "grep unavailable");

        var result = await new PrCheck(fake.Run).FinishFix("project", "worktree", Fix(), 60);

        Assert.Equal("false", result["ok"]?.ToString());
        Assert.Equal("true", result["kept"]?.ToString());
        Assert.DoesNotContain(fake.Calls, call => call.Arguments.Contains("push"));
    }

    [Fact]
    public async Task Fork_repository_is_rejected_before_fetching_or_publishing_to_origin()
    {
        var fake = new FakeGit();
        fake.Reply(stdout: "{\"state\":\"OPEN\",\"headRefName\":\"feature/fix\",\"baseRefName\":\"main\",\"headRepository\":\"fork/repo\"}");
        fake.Reply(stdout: "https://github.com/original/repo.git\n");

        var result = await new PrCheck(fake.Run).PrepareFix("project", 60, "worktree");

        Assert.Equal("false", result["ok"]?.ToString());
        Assert.Contains("unsupported repository", result["reason"]?.ToString());
        Assert.DoesNotContain(fake.Calls, call => call.Arguments.Contains("fetch"));
    }

    [Fact]
    public async Task Successful_fix_publishes_only_the_validated_head_branch()
    {
        var fake = new FakeGit();
        fake.Reply(); // unresolved diff
        fake.Reply(1); // no conflict markers
        fake.Reply(stdout: "git"); // git dir
        fake.Reply(stdout: " M changed.cs\n"); // status
        fake.Reply(); // add
        fake.Reply(); // commit
        fake.Reply(stdout: "after\n"); // HEAD
        fake.Reply(); // push

        var result = await new PrCheck(fake.Run).FinishFix("project", "worktree", Fix(before: "before"), 60);

        Assert.Equal("true", result["ok"]?.ToString());
        Assert.Equal("true", result["changed"]?.ToString());
        Assert.Equal(["push", "origin", "HEAD:refs/heads/feature/fix"], fake.Calls[^1].Arguments);
    }
}
