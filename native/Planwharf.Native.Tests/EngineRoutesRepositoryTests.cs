using System.Text.Json.Nodes;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public sealed class EngineRoutesRepositoryTests
{
    [Fact]
    public void AddRepositoryRoutes_registers_the_commit_handler()
    {
        var table = new Dictionary<string, EngineRoutes.RouteHandler>(StringComparer.Ordinal);
        EngineRoutes.AddRepositoryRoutes(table);
        Assert.True(table.ContainsKey("POST /api/repository/commit"));
        Assert.Equal(EngineRoutes.RepositoryCommit, table["POST /api/repository/commit"]);
    }

    [Fact]
    public async Task Commit_rejects_extra_keys_missing_fields_and_an_empty_message()
    {
        using var world = new World();
        Assert.Equal(400, (await Commit(world, """{"projectId":"p","message":"ok","extra":1}""")).StatusCode);
        Assert.Contains("Invalid data.", (await Commit(world, """{"projectId":"p","message":"ok","extra":1}""")).Body, StringComparison.Ordinal);
        Assert.Contains("Invalid data.", (await Commit(world, """{"projectId":"p"}""")).Body, StringComparison.Ordinal);
        Assert.Contains("Invalid data.", (await Commit(world, """{"message":"ok"}""")).Body, StringComparison.Ordinal);
        Assert.Contains("Invalid data.", (await Commit(world, """{"projectId":1,"message":"ok"}""")).Body, StringComparison.Ordinal);
        var empty = await Commit(world, """{"projectId":"p","message":"   "}""");
        Assert.Equal(400, empty.StatusCode);
        Assert.Contains("Write a commit message.", empty.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Commit_is_missing_until_the_project_is_in_the_notebook()
    {
        using var world = new World();
        var missing = await Commit(world, """{"projectId":"other","message":"x"}""");
        Assert.Equal(404, missing.StatusCode);
        Assert.Contains("Project not found.", missing.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Commit_refuses_while_the_crew_is_watching()
    {
        using var world = new World();
        world.Orchestrator.EntryRow("p")["status"] = "watching";
        var reply = await Commit(world, """{"projectId":"p","message":"Too soon"}""");
        Assert.Equal(409, reply.StatusCode);
        Assert.Contains("The crew is still working on this project. Commit when it has finished.", reply.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Commit_refuses_when_the_project_folder_is_not_available()
    {
        using var world = new World();
        world.WriteNotebook(folder: Path.Combine(world.Dir, "missing-folder"));
        var reply = await Commit(world, """{"projectId":"p","message":"x"}""");
        Assert.Equal(400, reply.StatusCode);
        Assert.Contains("The project folder is not available.", reply.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Commit_saves_a_change_without_pushing()
    {
        using var world = new World();
        var git = new ScriptedGit();
        git.On(["rev-parse", "--is-inside-work-tree"], 0, "true\n");
        git.On(["rev-parse", "--abbrev-ref", "HEAD"], 0, "topic\n");
        git.On(["status", "--porcelain"], 0, " M check.py\n");
        git.On(["add", "-A"], 0, "");
        git.On(["commit", "-m", "Add the folder check"], 0, "");
        git.On(["rev-parse", "--short", "HEAD"], 0, "abc1234\n");
        EngineRoutes.CommitGitCommand.Value = git.Run;
        try
        {
            var reply = await Commit(world, """{"projectId":"p","message":"Add the folder check","push":false}""");
            Assert.Equal(200, reply.StatusCode);
            var body = JsonNode.Parse(reply.Body)!.AsObject();
            Assert.True(body["ok"]!.GetValue<bool>());
            Assert.Equal("abc1234", body["commit"]!.GetValue<string>());
            Assert.Equal("topic", body["branch"]!.GetValue<string>());
            Assert.False(body["pushed"]!.GetValue<bool>());
            Assert.Contains(git.Calls, call => call.Args.SequenceEqual(new[] { "commit", "-m", "Add the folder check" }) && !call.Push);
        }
        finally { EngineRoutes.CommitGitCommand.Value = null; }
    }

    [Fact]
    public async Task Commit_refuses_when_there_is_nothing_to_commit()
    {
        using var world = new World();
        var git = new ScriptedGit();
        git.On(["rev-parse", "--is-inside-work-tree"], 0, "true\n");
        git.On(["rev-parse", "--abbrev-ref", "HEAD"], 0, "topic\n");
        git.On(["status", "--porcelain"], 0, "\n");
        EngineRoutes.CommitGitCommand.Value = git.Run;
        try
        {
            var reply = await Commit(world, """{"projectId":"p","message":"Nothing","push":false}""");
            Assert.Equal(400, reply.StatusCode);
            Assert.Contains("Nothing to commit: the project folder has no changes.", reply.Body, StringComparison.Ordinal);
            Assert.DoesNotContain(git.Calls, call => call.Args[0] == "add");
        }
        finally { EngineRoutes.CommitGitCommand.Value = null; }
    }

    [Fact]
    public async Task Commit_refuses_a_folder_that_is_not_git()
    {
        using var world = new World();
        var git = new ScriptedGit();
        git.On(["rev-parse", "--is-inside-work-tree"], 128, "", "fatal: not a git repository");
        EngineRoutes.CommitGitCommand.Value = git.Run;
        try
        {
            var reply = await Commit(world, """{"projectId":"p","message":"x","push":false}""");
            Assert.Equal(400, reply.StatusCode);
            Assert.Contains("This project folder is not a git repository.", reply.Body, StringComparison.Ordinal);
        }
        finally { EngineRoutes.CommitGitCommand.Value = null; }
    }

    [Fact]
    public async Task Push_from_main_is_refused_after_the_commit_is_saved()
    {
        using var world = new World();
        var git = TopicGit("main");
        EngineRoutes.CommitGitCommand.Value = git.Run;
        try
        {
            var reply = await Commit(world, """{"projectId":"p","message":"Do not publish main","push":true}""");
            Assert.Equal(400, reply.StatusCode);
            Assert.Equal("This is main: Planwharf does not push it. Push it yourself if you mean to.", ErrorOf(reply));
            Assert.Contains(git.Calls, call => call.Args.SequenceEqual(new[] { "commit", "-m", "Do not publish main" }));
            Assert.DoesNotContain(git.Calls, call => call.Args[0] == "push");
        }
        finally { EngineRoutes.CommitGitCommand.Value = null; }
    }

    [Fact]
    public async Task Push_of_the_remote_default_branch_is_refused_when_it_is_not_named_main()
    {
        using var world = new World();
        var git = TopicGit("trunk");
        git.On(["ls-remote", "--symref", "origin", "HEAD"], 0, "ref: refs/heads/trunk\tHEAD\n");
        EngineRoutes.CommitGitCommand.Value = git.Run;
        try
        {
            var reply = await Commit(world, """{"projectId":"p","message":"Do not publish the default","push":true}""");
            Assert.Equal(400, reply.StatusCode);
            Assert.Equal("This is main: Planwharf does not push it. Push it yourself if you mean to.", ErrorOf(reply));
        }
        finally { EngineRoutes.CommitGitCommand.Value = null; }
    }

    [Fact]
    public async Task Push_on_detached_HEAD_is_refused()
    {
        using var world = new World();
        var git = TopicGit("HEAD");
        EngineRoutes.CommitGitCommand.Value = git.Run;
        try
        {
            var reply = await Commit(world, """{"projectId":"p","message":"Detached commit","push":true}""");
            Assert.Equal(400, reply.StatusCode);
            Assert.Contains("not pushed: the folder is not on a branch", ErrorOf(reply), StringComparison.Ordinal);
            Assert.StartsWith("Committed abc1234, but", ErrorOf(reply), StringComparison.Ordinal);
        }
        finally { EngineRoutes.CommitGitCommand.Value = null; }
    }

    [Fact]
    public async Task Failed_push_hides_advice_and_keeps_the_saved_commit()
    {
        using var world = new World();
        var git = TopicGit();
        git.On(["ls-remote", "--symref", "origin", "HEAD"], 0, "ref: refs/heads/main\tHEAD\n");
        git.On(["push", "-u", "origin", "HEAD"], 1, "To https://github.com/owner/repo.git\n", "hint: git push origin HEAD:main\nfatal: rejected by the remote\n");
        EngineRoutes.CommitGitCommand.Value = git.Run;
        try
        {
            var reply = await Commit(world, """{"projectId":"p","message":"Will fail","push":true}""");
            Assert.Equal(400, reply.StatusCode);
            Assert.Equal("fatal: rejected by the remote\nPush failed. The commit is saved; nothing was sent.", ErrorOf(reply));
            Assert.DoesNotContain("HEAD:main", ErrorOf(reply), StringComparison.Ordinal);
        }
        finally { EngineRoutes.CommitGitCommand.Value = null; }
    }

    [Fact]
    public async Task Non_fast_forward_push_failure_says_the_branch_is_behind()
    {
        using var world = new World();
        var git = TopicGit();
        git.On(["ls-remote", "--symref", "origin", "HEAD"], 0, "ref: refs/heads/main\tHEAD\n");
        git.On(["push", "-u", "origin", "HEAD"], 1, "To https://example.com/repo.git\n", "! [rejected] non-fast-forward\nhint: Updates were rejected because the tip of your current branch is behind\n");
        EngineRoutes.CommitGitCommand.Value = git.Run;
        try
        {
            var reply = await Commit(world, """{"projectId":"p","message":"Mine","push":true}""");
            Assert.Equal(400, reply.StatusCode);
            var error = ErrorOf(reply);
            Assert.Contains("rejected", error, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("behind", error, StringComparison.Ordinal);
            Assert.Contains("Push failed. The commit is saved; nothing was sent.", error, StringComparison.Ordinal);
            Assert.DoesNotContain("hint:", error, StringComparison.OrdinalIgnoreCase);
            Assert.False(error.StartsWith("To ", StringComparison.Ordinal));
        }
        finally { EngineRoutes.CommitGitCommand.Value = null; }
    }

    [Fact]
    public async Task Private_email_refusal_rewrites_unpushed_commits_and_retries_the_push()
    {
        using var world = new World();
        var git = TopicGit();
        git.On(["ls-remote", "--symref", "origin", "HEAD"], 0, "ref: refs/heads/main\tHEAD\n");
        git.FailFirstPush = "remote: error: GH007: Your push would contain a private email address\n";
        git.On(["config", "user.email", "12345+octocat@users.noreply.github.com"], 0, "");
        git.On(["rev-list", "--reverse", "HEAD", "--not", "--remotes"], 0, "");
        var gh = new ScriptedGh();
        gh.On(["api", "user", "--jq", "\"\\(.id)+\\(.login)@users.noreply.github.com\""], 0, "12345+octocat@users.noreply.github.com\n");
        gh.On(["pr", "view", "--json", "url,number"], 1, "");
        gh.OnCreate("https://github.com/owner/repo/pull/7\n");
        EngineRoutes.CommitGitCommand.Value = git.Run;
        EngineRoutes.CommitGhCommand.Value = gh.Run;
        try
        {
            var reply = await Commit(world, """{"projectId":"p","message":"Fix email","push":true}""");
            Assert.Equal(200, reply.StatusCode);
            var body = JsonNode.Parse(reply.Body)!.AsObject();
            Assert.True(body["pushed"]!.GetValue<bool>());
            Assert.Equal(2, git.PushCount);
            Assert.Contains(git.Calls, call => call.Args.SequenceEqual(new[] { "config", "user.email", "12345+octocat@users.noreply.github.com" }) && !call.Push);
        }
        finally
        {
            EngineRoutes.CommitGitCommand.Value = null;
            EngineRoutes.CommitGhCommand.Value = null;
        }
    }

    [Fact]
    public async Task Push_reuses_an_existing_pull_request()
    {
        using var world = new World();
        world.AttachWork();
        var git = TopicGit();
        git.On(["ls-remote", "--symref", "origin", "HEAD"], 0, "ref: refs/heads/main\tHEAD\n");
        git.On(["push", "-u", "origin", "HEAD"], 0, "", push: true);
        var gh = new ScriptedGh();
        gh.On(["pr", "view", "--json", "url,number"], 0, """{"url":"https://github.com/owner/repo/pull/13","number":13}""" + "\n");
        EngineRoutes.CommitGitCommand.Value = git.Run;
        EngineRoutes.CommitGhCommand.Value = gh.Run;
        try
        {
            var reply = await Commit(world, """{"projectId":"p","message":"More work","push":true}""");
            Assert.Equal(200, reply.StatusCode);
            var body = JsonNode.Parse(reply.Body)!.AsObject();
            Assert.True(body["pushed"]!.GetValue<bool>());
            Assert.Equal("https://github.com/owner/repo/pull/13", body["prUrl"]!.GetValue<string>());
            Assert.Equal(13, body["prNumber"]!.GetValue<int>());
            Assert.DoesNotContain(gh.Calls, call => call.Count > 0 && call[0] == "pr" && call[1] == "create");
            var mega = (world.Orchestrator.Store["execution"]!["megaTasks"] as JsonArray)![0]!.AsObject();
            Assert.Equal(13, mega["pullRequest"]!.GetValue<int>());
            Assert.Equal("https://github.com/owner/repo/pull/13", mega["pullRequestUrl"]!.GetValue<string>());
        }
        finally
        {
            EngineRoutes.CommitGitCommand.Value = null;
            EngineRoutes.CommitGhCommand.Value = null;
        }
    }

    [Fact]
    public async Task Push_creates_a_pull_request_named_after_the_work_and_remembers_it()
    {
        using var world = new World();
        world.WriteNotebook(direction: "Implement job 42 on `feat/topic` from `origin/main`");
        world.AttachWork();
        var git = TopicGit(dirty: false);
        git.On(["ls-remote", "--symref", "origin", "HEAD"], 0, "ref: refs/heads/main\tHEAD\n");
        git.On(["push", "-u", "origin", "HEAD"], 0, "", push: true);
        var gh = new ScriptedGh();
        gh.On(["pr", "view", "--json", "url,number"], 1, "");
        gh.OnCreate("https://github.com/owner/repo/pull/7\n");
        EngineRoutes.CommitGitCommand.Value = git.Run;
        EngineRoutes.CommitGhCommand.Value = gh.Run;
        try
        {
            var reply = await Commit(world, """{"projectId":"p","message":"push","push":true}""");
            Assert.Equal(200, reply.StatusCode);
            var body = JsonNode.Parse(reply.Body)!.AsObject();
            Assert.True(body["pushed"]!.GetValue<bool>());
            Assert.True(body["commit"] is null || body["commit"]!.GetValueKind() == System.Text.Json.JsonValueKind.Null);
            Assert.Equal("https://github.com/owner/repo/pull/7", body["prUrl"]!.GetValue<string>());
            Assert.Equal(7, body["prNumber"]!.GetValue<int>());
            var created = gh.Calls.First(call => call.Count > 1 && call[0] == "pr" && call[1] == "create").ToList();
            var title = created[created.IndexOf("--title") + 1];
            Assert.Equal("Implement job 42", title);
            Assert.NotEqual("push", title);
            var prBody = created[created.IndexOf("--body") + 1];
            Assert.Contains("Opened by Planwharf from the push button.", prBody, StringComparison.Ordinal);
            var mega = (world.Orchestrator.Store["execution"]!["megaTasks"] as JsonArray)![0]!.AsObject();
            Assert.Equal(7, mega["pullRequest"]!.GetValue<int>());
        }
        finally
        {
            EngineRoutes.CommitGitCommand.Value = null;
            EngineRoutes.CommitGhCommand.Value = null;
        }
    }

    [Fact]
    public async Task Commit_surfaces_git_add_and_git_commit_failures()
    {
        using var world = new World();
        var addFail = new ScriptedGit();
        addFail.On(["rev-parse", "--is-inside-work-tree"], 0, "true\n");
        addFail.On(["rev-parse", "--abbrev-ref", "HEAD"], 0, "topic\n");
        addFail.On(["status", "--porcelain"], 0, " M check.py\n");
        addFail.On(["add", "-A"], 1, "", "fatal: pathspec error");
        EngineRoutes.CommitGitCommand.Value = addFail.Run;
        try
        {
            var reply = await Commit(world, """{"projectId":"p","message":"Fail add"}""");
            Assert.Equal(400, reply.StatusCode);
            Assert.Equal("git add failed: fatal: pathspec error", ErrorOf(reply));
        }
        finally { EngineRoutes.CommitGitCommand.Value = null; }

        var commitFail = new ScriptedGit();
        commitFail.On(["rev-parse", "--is-inside-work-tree"], 0, "true\n");
        commitFail.On(["rev-parse", "--abbrev-ref", "HEAD"], 0, "topic\n");
        commitFail.On(["status", "--porcelain"], 0, " M check.py\n");
        commitFail.On(["add", "-A"], 0, "");
        commitFail.OnPrefix("commit", 1, "", new string('x', 600));
        EngineRoutes.CommitGitCommand.Value = commitFail.Run;
        try
        {
            var reply = await Commit(world, """{"projectId":"p","message":"Fail commit"}""");
            Assert.Equal(400, reply.StatusCode);
            Assert.Equal("git commit failed: " + new string('x', 500), ErrorOf(reply));
        }
        finally { EngineRoutes.CommitGitCommand.Value = null; }
    }

    [Fact]
    public async Task Commit_on_a_new_computer_sets_the_git_author_from_GitHub_and_says_so()
    {
        using var world = new World();
        var git = new ScriptedGit();
        git.On(["config", "user.name"], 1, "");
        git.On(["config", "user.email"], 1, "");
        git.On(["rev-parse", "--is-inside-work-tree"], 0, "true\n");
        git.On(["rev-parse", "--abbrev-ref", "HEAD"], 0, "topic\n");
        git.On(["status", "--porcelain"], 0, " M check.py\n");
        git.On(["rev-parse", "--short", "HEAD"], 0, "abc1234\n");
        var gh = new ScriptedGh();
        gh.On(["api", "user", "--jq", ".login"], 0, "octocat\n");
        gh.On(["api", "user", "--jq", "\"\\(.id)+\\(.login)@users.noreply.github.com\""], 0, "12345+octocat@users.noreply.github.com\n");
        EngineRoutes.CommitGitCommand.Value = git.Run;
        EngineRoutes.CommitGhCommand.Value = gh.Run;
        try
        {
            var reply = await Commit(world, """{"projectId":"p","message":"First commit here"}""");
            Assert.Equal(200, reply.StatusCode);
            var body = JsonNode.Parse(reply.Body)!.AsObject();
            Assert.Equal("abc1234", body["commit"]!.GetValue<string>());
            Assert.Contains("octocat", body["note"]!.GetValue<string>());
            var calls = git.Calls.Select(call => string.Join(' ', call.Args)).ToList();
            var setName = calls.IndexOf("config --global user.name octocat");
            var setEmail = calls.IndexOf("config --global user.email 12345+octocat@users.noreply.github.com");
            var commit = calls.FindIndex(call => call.StartsWith("commit ", StringComparison.Ordinal));
            Assert.True(setName >= 0 && setEmail >= 0 && setName < commit && setEmail < commit);
        }
        finally
        {
            EngineRoutes.CommitGitCommand.Value = null;
            EngineRoutes.CommitGhCommand.Value = null;
        }
    }

    [Fact]
    public async Task Commit_keeps_an_author_already_set_and_explains_when_GitHub_is_not_signed_in()
    {
        using var world = new World();
        var git = new ScriptedGit();
        git.On(["config", "user.email"], 1, "");
        git.On(["rev-parse", "--is-inside-work-tree"], 0, "true\n");
        git.On(["rev-parse", "--abbrev-ref", "HEAD"], 0, "topic\n");
        git.On(["status", "--porcelain"], 0, " M check.py\n");
        var gh = new ScriptedGh();
        gh.On(["api", "user", "--jq", ".login"], 1, "", "To get started with GitHub CLI, please run:  gh auth login");
        EngineRoutes.CommitGitCommand.Value = git.Run;
        EngineRoutes.CommitGhCommand.Value = gh.Run;
        try
        {
            var reply = await Commit(world, """{"projectId":"p","message":"No GitHub"}""");
            Assert.Equal(400, reply.StatusCode);
            Assert.Equal("Git does not know who you are on this computer, so it cannot commit. Sign in to GitHub with: gh auth login. Then press Commit again.", ErrorOf(reply));
            Assert.DoesNotContain(git.Calls, call => call.Args.Count > 0 && call.Args[0] is "commit" or "add");
            Assert.DoesNotContain(git.Calls, call => call.Args.Contains("--global"));
        }
        finally
        {
            EngineRoutes.CommitGitCommand.Value = null;
            EngineRoutes.CommitGhCommand.Value = null;
        }

        // Name and email both set: nothing is asked of GitHub and nothing is changed.
        var known = new ScriptedGit();
        known.On(["rev-parse", "--is-inside-work-tree"], 0, "true\n");
        known.On(["rev-parse", "--abbrev-ref", "HEAD"], 0, "topic\n");
        known.On(["status", "--porcelain"], 0, " M check.py\n");
        var noGh = new ScriptedGh();
        EngineRoutes.CommitGitCommand.Value = known.Run;
        EngineRoutes.CommitGhCommand.Value = noGh.Run;
        try
        {
            var reply = await Commit(world, """{"projectId":"p","message":"Known author"}""");
            Assert.Equal(200, reply.StatusCode);
            Assert.Null(JsonNode.Parse(reply.Body)!["note"]);
            Assert.Empty(noGh.Calls);
            Assert.DoesNotContain(known.Calls, call => call.Args.Contains("--global"));
        }
        finally
        {
            EngineRoutes.CommitGitCommand.Value = null;
            EngineRoutes.CommitGhCommand.Value = null;
        }
    }

    [Fact]
    public async Task Push_on_detached_HEAD_without_new_changes_says_nothing_new()
    {
        using var world = new World();
        var git = TopicGit("HEAD", dirty: false);
        EngineRoutes.CommitGitCommand.Value = git.Run;
        try
        {
            var reply = await Commit(world, """{"projectId":"p","message":"push","push":true}""");
            Assert.Equal(400, reply.StatusCode);
            Assert.Equal("Nothing new to commit, and not pushed: the folder is not on a branch.", ErrorOf(reply));
        }
        finally { EngineRoutes.CommitGitCommand.Value = null; }
    }

    [Fact]
    public async Task Private_email_refusal_reports_missing_noreply_and_rewrite_failure()
    {
        using var world = new World();
        var git = TopicGit();
        git.On(["ls-remote", "--symref", "origin", "HEAD"], 0, "ref: refs/heads/main\tHEAD\n");
        git.FailFirstPush = "remote: error: GH007: Your push would contain a private email address\n";
        var ghMissing = new ScriptedGh();
        ghMissing.On(["api", "user", "--jq", "\"\\(.id)+\\(.login)@users.noreply.github.com\""], 1, "", "not signed in");
        EngineRoutes.CommitGitCommand.Value = git.Run;
        EngineRoutes.CommitGhCommand.Value = ghMissing.Run;
        try
        {
            var reply = await Commit(world, """{"projectId":"p","message":"Fix email","push":true}""");
            Assert.Equal(400, reply.StatusCode);
            Assert.Equal("GitHub refused a private email address in the commits. " + PushEmail.HowTo, ErrorOf(reply));
        }
        finally
        {
            EngineRoutes.CommitGitCommand.Value = null;
            EngineRoutes.CommitGhCommand.Value = null;
        }

        var gitFailConfig = TopicGit();
        gitFailConfig.On(["ls-remote", "--symref", "origin", "HEAD"], 0, "ref: refs/heads/main\tHEAD\n");
        gitFailConfig.FailFirstPush = "remote: error: GH007: Your push would contain a private email address\n";
        gitFailConfig.On(["config", "user.email", "12345+octocat@users.noreply.github.com"], 1, "", "locked");
        var ghOk = new ScriptedGh();
        ghOk.On(["api", "user", "--jq", "\"\\(.id)+\\(.login)@users.noreply.github.com\""], 0, "12345+octocat@users.noreply.github.com\n");
        EngineRoutes.CommitGitCommand.Value = gitFailConfig.Run;
        EngineRoutes.CommitGhCommand.Value = ghOk.Run;
        try
        {
            var reply = await Commit(world, """{"projectId":"p","message":"Fix email","push":true}""");
            Assert.Equal(400, reply.StatusCode);
            Assert.Equal("Could not set the GitHub noreply email for this project. " + PushEmail.HowTo, ErrorOf(reply));
        }
        finally
        {
            EngineRoutes.CommitGitCommand.Value = null;
            EngineRoutes.CommitGhCommand.Value = null;
        }
    }

    [Fact]
    public async Task Push_creates_a_pull_request_with_commit_title_done_bullets_crew_and_custom_base()
    {
        using var world = new World();
        world.AttachWorkWithResults();
        var git = TopicGit("feat/custom");
        git.On(["ls-remote", "--symref", "origin", "HEAD"], 0, "ref: refs/heads/trunk\tHEAD\n");
        git.On(["push", "-u", "origin", "HEAD"], 0, "", push: true);
        var gh = new ScriptedGh();
        gh.On(["pr", "view", "--json", "url,number"], 1, "");
        gh.OnCreate("https://github.com/owner/repo/pull/21\n");
        EngineRoutes.CommitGitCommand.Value = git.Run;
        EngineRoutes.CommitGhCommand.Value = gh.Run;
        try
        {
            var reply = await Commit(world, """{"projectId":"p","message":"Add custom base support\nMore details","push":true}""");
            Assert.Equal(200, reply.StatusCode);
            Assert.Equal("""{"ok":true,"commit":"abc1234","branch":"feat/custom","pushed":true,"prUrl":"https://github.com/owner/repo/pull/21","prNumber":21}""", reply.Body);
            var created = gh.Calls.First(call => call.Count > 1 && call[0] == "pr" && call[1] == "create").ToList();
            Assert.Equal("trunk", created[created.IndexOf("--base") + 1]);
            Assert.Equal("feat/custom", created[created.IndexOf("--head") + 1]);
            Assert.Equal("Add custom base support", created[created.IndexOf("--title") + 1]);
            var prBody = created[created.IndexOf("--body") + 1];
            Assert.Contains("## Goal\n\nImplement job 42 on `feat/topic` from `origin/main`", prBody, StringComparison.Ordinal);
            Assert.Contains("## What was done\n\n- Built the feature Second line", prBody, StringComparison.Ordinal);
            Assert.DoesNotContain("Switched model", prBody, StringComparison.Ordinal);
            Assert.Contains("## Crew", prBody, StringComparison.Ordinal);
            Assert.Contains("- Lead: Fixture", prBody, StringComparison.Ordinal);
            Assert.Contains("- Build: Fixture (Step one)", prBody, StringComparison.Ordinal);
            Assert.Contains("Opened by Planwharf from the push button.", prBody, StringComparison.Ordinal);
        }
        finally
        {
            EngineRoutes.CommitGitCommand.Value = null;
            EngineRoutes.CommitGhCommand.Value = null;
        }
    }

    [Fact]
    public async Task Commit_without_push_runs_real_git_in_the_project_folder()
    {
        using var world = new World();
        RunGit(world.Dir, "init", "-q", "-b", "main");
        RunGit(world.Dir, "config", "user.name", "Fixture");
        RunGit(world.Dir, "config", "user.email", "fixture@example.invalid");
        await File.WriteAllTextAsync(Path.Combine(world.Dir, "README.md"), "start\n");
        RunGit(world.Dir, "add", "-A");
        RunGit(world.Dir, "commit", "-q", "-m", "start");
        RunGit(world.Dir, "switch", "-q", "-c", "topic");
        await File.WriteAllTextAsync(Path.Combine(world.Dir, "hello.txt"), "hello\n");

        var reply = await Commit(world, """{"projectId":"p","message":"Real git commit","push":false}""");
        Assert.Equal(200, reply.StatusCode);
        var body = JsonNode.Parse(reply.Body)!.AsObject();
        Assert.True(body["ok"]!.GetValue<bool>());
        Assert.False(string.IsNullOrWhiteSpace(body["commit"]?.GetValue<string>()));
        Assert.Equal("topic", body["branch"]!.GetValue<string>());
        Assert.False(body["pushed"]!.GetValue<bool>());
        Assert.Equal("Real git commit", RunGit(world.Dir, "log", "-1", "--format=%s").Trim());
        Assert.Equal("", RunGit(world.Dir, "status", "--porcelain").Trim());
    }

    [Fact]
    public async Task Slow_push_does_not_block_concurrent_notes_write_queue()
    {
        using var world = new World();
        world.AttachWork();
        var git = TopicGit();
        git.On(["ls-remote", "--symref", "origin", "HEAD"], 0, "ref: refs/heads/main\tHEAD\n");
        var pushStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePush = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gh = new ScriptedGh();
        gh.On(["pr", "view", "--json", "url,number"], 1, "");
        gh.OnCreate("https://github.com/owner/repo/pull/51\n");

        EngineRoutes.CommitGitCommand.Value = async (args, push) =>
        {
            if (args.Count > 0 && args[0] == "push")
            {
                pushStarted.TrySetResult();
                await releasePush.Task.ConfigureAwait(false);
                return new ProcessResult(0, "", "");
            }
            return await git.Run(args, push).ConfigureAwait(false);
        };
        EngineRoutes.CommitGhCommand.Value = gh.Run;

        try
        {
            var commitTask = Commit(world, """{"projectId":"p","message":"Slow push","push":true}""");
            await pushStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var noteReply = await EngineRoutes.DispatchAsync(
                new EngineRequest("POST", "/api/notes", """{"projectId":"p","action":"add","text":"Note during slow push"}"""),
                world).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(200, noteReply.StatusCode);

            releasePush.TrySetResult();
            var commitReply = await commitTask.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(200, commitReply.StatusCode);
            Assert.Equal(51, JsonNode.Parse(commitReply.Body)!["prNumber"]!.GetValue<int>());
        }
        finally
        {
            releasePush.TrySetResult();
            EngineRoutes.CommitGitCommand.Value = null;
            EngineRoutes.CommitGhCommand.Value = null;
        }
    }

    [Fact]
    public async Task Push_when_gh_pr_create_fails_returns_200_with_empty_prUrl_and_no_remembered_pr()
    {
        using var world = new World();
        world.AttachWork();
        var git = TopicGit();
        git.On(["ls-remote", "--symref", "origin", "HEAD"], 0, "ref: refs/heads/main\tHEAD\n");
        git.On(["push", "-u", "origin", "HEAD"], 0, "", push: true);
        var gh = new ScriptedGh();
        gh.On(["pr", "view", "--json", "url,number"], 1, "");
        EngineRoutes.CommitGitCommand.Value = git.Run;
        EngineRoutes.CommitGhCommand.Value = gh.Run;

        try
        {
            var reply = await Commit(world, """{"projectId":"p","message":"Pushed without PR","push":true}""");
            Assert.Equal(200, reply.StatusCode);
            var body = JsonNode.Parse(reply.Body)!.AsObject();
            Assert.True(body["ok"]!.GetValue<bool>());
            Assert.True(body["pushed"]!.GetValue<bool>());
            Assert.Equal("", body["prUrl"]!.GetValue<string>());
            Assert.True(body["prNumber"] is null || body["prNumber"]!.GetValueKind() == System.Text.Json.JsonValueKind.Null);

            var context = world.Orchestrator.PullRequestContext("p");
            Assert.Empty((context["works"] as JsonArray)!);
        }
        finally
        {
            EngineRoutes.CommitGitCommand.Value = null;
            EngineRoutes.CommitGhCommand.Value = null;
        }
    }

    [Fact]
    public async Task Push_GH007_retry_push_failure_returns_formatted_push_error_without_opening_pr()
    {
        using var world = new World();
        var git = TopicGit();
        git.On(["ls-remote", "--symref", "origin", "HEAD"], 0, "ref: refs/heads/main\tHEAD\n");
        git.FailFirstPush = "remote: error: GH007: Your push would contain a private email address\n";
        git.On(["config", "user.email", "12345+octocat@users.noreply.github.com"], 0, "");
        git.On(["rev-list", "--reverse", "HEAD", "--not", "--remotes"], 0, "");
        git.On(["push", "-u", "origin", "HEAD"], 1, "", "! [rejected] topic -> topic (non-fast-forward)\n", push: true);
        var gh = new ScriptedGh();
        gh.On(["api", "user", "--jq", "\"\\(.id)+\\(.login)@users.noreply.github.com\""], 0, "12345+octocat@users.noreply.github.com\n");
        EngineRoutes.CommitGitCommand.Value = git.Run;
        EngineRoutes.CommitGhCommand.Value = gh.Run;

        try
        {
            var reply = await Commit(world, """{"projectId":"p","message":"Retry fails","push":true}""");
            Assert.Equal(400, reply.StatusCode);
            var error = ErrorOf(reply);
            Assert.Contains("rejected", error, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Push failed. The commit is saved; nothing was sent.", error, StringComparison.Ordinal);
            Assert.Equal(2, git.PushCount);
            Assert.DoesNotContain(gh.Calls, call => call.Count > 1 && call[0] == "pr" && call[1] == "create");
        }
        finally
        {
            EngineRoutes.CommitGitCommand.Value = null;
            EngineRoutes.CommitGhCommand.Value = null;
        }
    }

    [Fact]
    public async Task Push_with_empty_megaTasks_opens_pr_from_revision_direction_without_crashing()
    {
        using var world = new World();
        world.WriteNotebook(direction: "Ship empty megaTasks fallback\nExtra line");
        var git = TopicGit(dirty: false);
        git.On(["ls-remote", "--symref", "origin", "HEAD"], 0, "ref: refs/heads/main\tHEAD\n");
        git.On(["push", "-u", "origin", "HEAD"], 0, "", push: true);
        var gh = new ScriptedGh();
        gh.On(["pr", "view", "--json", "url,number"], 1, "");
        gh.OnCreate("https://github.com/owner/repo/pull/62\n");
        EngineRoutes.CommitGitCommand.Value = git.Run;
        EngineRoutes.CommitGhCommand.Value = gh.Run;

        try
        {
            var reply = await Commit(world, """{"projectId":"p","message":"push","push":true}""");
            Assert.Equal(200, reply.StatusCode);
            var body = JsonNode.Parse(reply.Body)!.AsObject();
            Assert.True(body["pushed"]!.GetValue<bool>());
            Assert.Equal("https://github.com/owner/repo/pull/62", body["prUrl"]!.GetValue<string>());
            Assert.Equal(62, body["prNumber"]!.GetValue<int>());

            var created = gh.Calls.First(call => call.Count > 1 && call[0] == "pr" && call[1] == "create").ToList();
            Assert.Equal("Ship empty megaTasks fallback", created[created.IndexOf("--title") + 1]);
            Assert.Contains("## Goal\n\nShip empty megaTasks fallback", created[created.IndexOf("--body") + 1], StringComparison.Ordinal);
        }
        finally
        {
            EngineRoutes.CommitGitCommand.Value = null;
            EngineRoutes.CommitGhCommand.Value = null;
        }
    }

    static string RunGit(string folder, params string[] args)
    {
        var start = new System.Diagnostics.ProcessStartInfo("git")
        {
            WorkingDirectory = folder,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = System.Diagnostics.Process.Start(start)!;
        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"git {string.Join(' ', args)} failed: {stderr}");
        return stdout;
    }

    static Task<EngineReply> Commit(World world, string body)
        => EngineRoutes.RepositoryCommit(
            new EngineRequest("POST", "/api/repository/commit", body),
            world,
            QueryMap.Parse(""),
            CancellationToken.None);

    static string ErrorOf(EngineReply reply)
        => JsonNode.Parse(reply.Body)?["error"]?.GetValue<string>() ?? reply.Body;

    static ScriptedGit TopicGit(string branch = "topic", bool dirty = true, string sha = "abc1234")
    {
        var git = new ScriptedGit();
        git.On(["rev-parse", "--is-inside-work-tree"], 0, "true\n");
        git.On(["rev-parse", "--abbrev-ref", "HEAD"], 0, branch + "\n");
        git.On(["status", "--porcelain"], 0, dirty ? " M check.py\n" : "");
        if (dirty)
        {
            git.On(["add", "-A"], 0, "");
            git.OnPrefix("commit", 0, "");
            git.On(["rev-parse", "--short", "HEAD"], 0, sha + "\n");
        }
        return git;
    }

    sealed class ScriptedGit
    {
        readonly List<(string[] Args, int Status, string Stdout, string Stderr, bool? Push)> _scripts = [];
        readonly List<(string Prefix, int Status, string Stdout, string Stderr)> _prefixes = [];
        public List<(IReadOnlyList<string> Args, bool Push)> Calls { get; } = [];
        public int PushCount { get; private set; }
        public string? FailFirstPush { get; set; }

        public void On(string[] args, int status, string stdout, string stderr = "", bool? push = null)
            => _scripts.Add((args, status, stdout, stderr, push));

        public void OnPrefix(string prefix, int status, string stdout, string stderr = "")
            => _prefixes.Add((prefix, status, stdout, stderr));

        public Task<ProcessResult> Run(IReadOnlyList<string> args, bool push)
        {
            Calls.Add((args.ToArray(), push));
            if (args.Count > 0 && args[0] == "push")
            {
                PushCount++;
                if (PushCount == 1 && FailFirstPush is not null)
                    return Task.FromResult(new ProcessResult(1, "", FailFirstPush));
            }
            foreach (var script in _scripts)
                if (script.Args.SequenceEqual(args) && (script.Push is null || script.Push == push))
                    return Task.FromResult(new ProcessResult(script.Status, script.Stdout, script.Stderr));
            foreach (var prefix in _prefixes)
                if (args.Count > 0 && args[0] == prefix.Prefix)
                    return Task.FromResult(new ProcessResult(prefix.Status, prefix.Stdout, prefix.Stderr));
            // git already knows who commits, unless a test scripts the config reads.
            if (args.Count == 2 && args[0] == "config" && args[1] is "user.name" or "user.email")
                return Task.FromResult(new ProcessResult(0, args[1] == "user.name" ? "Captain\n" : "captain@example.com\n", ""));
            return Task.FromResult(new ProcessResult(0, "", ""));
        }
    }

    sealed class ScriptedGh
    {
        readonly List<(string[] Args, int Status, string Stdout, string Stderr)> _scripts = [];
        string? _createUrl;
        public List<IReadOnlyList<string>> Calls { get; } = [];

        public void On(string[] args, int status, string stdout, string stderr = "")
            => _scripts.Add((args, status, stdout, stderr));

        public void OnCreate(string url) => _createUrl = url;

        public Task<ProcessResult> Run(IReadOnlyList<string> args)
        {
            Calls.Add(args.ToArray());
            foreach (var script in _scripts)
                if (script.Args.SequenceEqual(args))
                    return Task.FromResult(new ProcessResult(script.Status, script.Stdout, script.Stderr));
            if (_createUrl is not null && args.Count > 1 && args[0] == "pr" && args[1] == "create")
                return Task.FromResult(new ProcessResult(0, _createUrl, ""));
            return Task.FromResult(new ProcessResult(1, "", "unexpected gh " + string.Join(' ', args)));
        }
    }

    sealed class World : IEngineServices, IDisposable
    {
        readonly SemaphoreSlim _gate = new(1, 1);
        readonly AsyncLocal<int> _depth = new();
        NotebookPlan _plan;
        public string Dir { get; }
        public Orchestrator Orchestrator { get; }
        public string DataFolder => Dir;
        public string PlanFile { get; }
        public string AttemptsFolder { get; }
        public Func<string> Now { get; } = () => "2026-01-01T00:00:00.000Z";
        public ProviderModels.IProviderModelsInstance? ProviderModels => null;

        public World()
        {
            Dir = Path.Combine(Path.GetTempPath(), "planwharf-repo-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Dir);
            PlanFile = Path.Combine(Dir, "plan.json");
            AttemptsFolder = Path.Combine(Dir, ".attempts-plan");
            Directory.CreateDirectory(AttemptsFolder);
            _plan = new NotebookPlan([new NotebookProject("p", "Project", Dir)]);
            Orchestrator = Orchestrator.Create(new OrchestratorOptions
            {
                Dir = Dir,
                Phase2 = true,
                SessionId = "session-repo",
                Now = Now,
                ReadPlan = _ => Task.FromResult(_plan),
                Attempts = AttemptEngine.Create(AttemptsFolder),
                Models = new JsonArray(new JsonObject
                {
                    ["id"] = "fixture",
                    ["provider"] = "codex",
                    ["cli"] = "gpt-6-luna",
                    ["label"] = "Fixture",
                    ["kind"] = "default",
                    ["enabled"] = true,
                    ["available"] = true,
                    ["roles"] = new JsonObject { ["orchestrator"] = true, ["worker"] = true, ["reviewer"] = true }
                }),
                InspectFolder = _ => new JsonObject { ["git"] = false, ["dirty"] = new JsonArray(), ["fileCount"] = 0 },
                SpawnWorker = _ => new JsonObject { ["pid"] = 1 },
                IsProcessAlive = _ => false,
                KillWorker = _ => true
            });
            Orchestrator.Store["orchestratorId"] = "fixture";
            Orchestrator.Store["models"] = new JsonArray(new JsonObject
            {
                ["id"] = "fixture",
                ["provider"] = "codex",
                ["cli"] = "gpt-6-luna",
                ["label"] = "Fixture",
                ["kind"] = "default",
                ["enabled"] = true,
                ["available"] = true,
                ["roles"] = new JsonObject { ["orchestrator"] = true, ["worker"] = true, ["reviewer"] = true }
            });
            WriteNotebook();
        }

        public void AttachWork()
        {
            Orchestrator.Store["execution"] = new JsonObject
            {
                ["megaTasks"] = new JsonArray(new JsonObject
                {
                    ["id"] = "mega-1",
                    ["projectId"] = "p",
                    ["createdAt"] = "2026-01-01T00:00:00.000Z",
                    ["title"] = "Implement job 42 on `feat/topic` from `origin/main`"
                }),
                ["subTasks"] = new JsonArray(),
                ["results"] = new JsonArray()
            };
        }

        public void AttachWorkWithResults()
        {
            var mega = new JsonObject
            {
                ["id"] = "mega-1",
                ["projectId"] = "p",
                ["createdAt"] = "2026-01-01T00:00:00.000Z",
                ["title"] = "Implement job 42 on `feat/topic` from `origin/main`"
            };
            var sub = new JsonObject
            {
                ["id"] = "sub-1",
                ["megaTaskId"] = "mega-1",
                ["title"] = "Step one",
                ["assignedModelId"] = "fixture",
                ["status"] = "DONE"
            };
            var row = Orchestrator.EntryRow("p");
            row["megaTaskId"] = "mega-1";
            row["megaTask"] = mega.DeepClone();
            row["subTasks"] = new JsonArray(sub.DeepClone());
            Orchestrator.Store["execution"] = new JsonObject
            {
                ["megaTasks"] = new JsonArray(mega),
                ["subTasks"] = new JsonArray(sub),
                ["results"] = new JsonArray(
                    new JsonObject
                    {
                        ["megaTaskId"] = "mega-1",
                        ["subTaskId"] = "sub-1",
                        ["attemptId"] = "a-1",
                        ["modelId"] = "fixture",
                        ["status"] = "DONE",
                        ["summary"] = "Built the feature\nSecond line"
                    },
                    new JsonObject
                    {
                        ["megaTaskId"] = "mega-1",
                        ["subTaskId"] = "sub-1",
                        ["attemptId"] = "a-2",
                        ["modelId"] = "fixture",
                        ["status"] = "BLOCKED",
                        ["modelChange"] = true,
                        ["summary"] = "Switched model"
                    })
            };
        }

        public void WriteNotebook(string id = "p", string? folder = null, string? direction = null)
        {
            folder ??= Dir;
            var project = new JsonObject
            {
                ["schema"] = 1,
                ["project"] = new JsonObject { ["id"] = id, ["name"] = "Project", ["folder"] = folder },
                ["revisions"] = new JsonArray(new JsonObject
                {
                    ["id"] = 1,
                    ["mode"] = "manual",
                    ["title"] = "Build it",
                    ["createdAt"] = "2026-01-01T00:00:00.000Z",
                    ["direction"] = direction ?? "Build it",
                    ["state"] = "open",
                    ["closed"] = new JsonArray(),
                    ["open"] = new JsonArray()
                }),
                ["tasks"] = new JsonArray()
            };
            File.WriteAllText(PlanFile, new JsonObject { ["schema"] = 2, ["projects"] = new JsonArray(project) }.ToJsonString());
            _plan = new NotebookPlan([
                new NotebookProject(id, "Project", folder, Revisions: [new NotebookRevision(direction ?? "Build it", Id: "1")])
            ]);
        }

        public Task<T> InWriteQueueAsync<T>(Func<Task<T>> work, CancellationToken ct = default)
        {
            if (_depth.Value > 0) return work();
            return RunQueued(work, ct);
        }

        async Task<T> RunQueued<T>(Func<Task<T>> work, CancellationToken ct)
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            _depth.Value = 1;
            try { return await work().ConfigureAwait(false); }
            finally { _depth.Value = 0; _gate.Release(); }
        }

        public EngineReply NotPorted(string method, string path)
            => new(501, "{\"error\":\"Not ported yet: " + method + " " + path + "\"}");

        public void Dispose()
        {
            _gate.Dispose();
            EngineRoutes.CommitGitCommand.Value = null;
            EngineRoutes.CommitGhCommand.Value = null;
            try { Directory.Delete(Dir, true); } catch { /* temp folder */ }
        }
    }
}
