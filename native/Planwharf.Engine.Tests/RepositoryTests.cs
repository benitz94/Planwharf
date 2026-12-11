using System.Text.Json.Nodes;
using Xunit;

namespace Planwharf.Engine.Tests;

public class RepositoryTests
{
    [Fact]
    public void GithubRepo_ParsesHttpsAndSshUrlsWithOrWithoutGitSuffix()
    {
        Assert.Equal("owner/project", Repository.GithubRepo("https://github.com/owner/project.git"));
        Assert.Equal("owner/project", Repository.GithubRepo("git@github.com:owner/project.git"));
        Assert.Equal("owner/project", Repository.GithubRepo("https://github.com/owner/project/"));
        Assert.Equal("owner/project", Repository.GithubRepo("https://github.com/owner/project"));
        Assert.Null(Repository.GithubRepo("https://evil.example/owner/project"));
        Assert.Null(Repository.GithubRepo(""));
        Assert.Null(Repository.GithubRepo(null));
    }

    [Fact]
    public void RepositoryAddress_GiteaInstance_ParsesBaseUrlAndPathPrefix()
    {
        var addr1 = Repository.GetRepositoryAddress("https://forge.example/git/owner/repo.git");
        Assert.NotNull(addr1);
        Assert.Equal("gitea", addr1.Provider);
        Assert.Equal("https://forge.example/git", addr1.BaseUrl);
        Assert.Equal("owner/repo", addr1.Repository);
        Assert.Equal("https://forge.example/git/owner/repo", addr1.Url);

        var addrGithub = Repository.GetRepositoryAddress("https://github.com/owner/repo");
        Assert.NotNull(addrGithub);
        Assert.Equal("github", addrGithub.Provider);

        Assert.Null(Repository.GetRepositoryAddress("https://user:pass@forge.example/a/b"));
        Assert.Null(Repository.GetRepositoryAddress("http://forge.example/a/b"));
        Assert.Null(Repository.GetRepositoryAddress("https://forge.example/a/b?token=secret"));
    }

    [Fact]
    public void CleanError_RedactsPatAndBearerTokens()
    {
        var cleaned = Repository.CleanError("ghp_secret1234567890abcdef https://name:secret@github.com and github_pat_987654321");
        Assert.DoesNotContain("ghp_secret", cleaned);
        Assert.DoesNotContain("secret@", cleaned);
        Assert.DoesNotContain("github_pat_", cleaned);
        Assert.Contains("[redacted] https://[redacted]@github.com and [redacted]", cleaned);
    }

    [Fact]
    public void Relation_AheadBehindCombinations_ReturnsDivergedAheadBehindInSync()
    {
        Assert.Equal("diverged", Repository.Relation(1, 1));
        Assert.Equal("ahead", Repository.Relation(2, 0));
        Assert.Equal("behind", Repository.Relation(0, 3));
        Assert.Equal("in-sync", Repository.Relation(0, 0));
    }

    [Fact]
    public async Task Inspector_counts_commits_on_no_remote_without_a_linked_github_repository()
    {
        // Owner, 11 December 2026: a project with no linked GitHub repository never showed Push for the crew's commits.
        var tempDir = Path.Combine(Path.GetTempPath(), "pw-repo-unpushed-" + Guid.NewGuid().ToString("N"));
        var work = Path.Combine(tempDir, "work");
        var remote = Path.Combine(tempDir, "remote.git");
        Directory.CreateDirectory(work);
        async Task GitAsync(string folder, params string[] args)
        {
            var result = await Repository.DefaultExecuteAsync("git", new[] { "-C", folder }.Concat(args).ToArray());
            Assert.True(result.Ok, result.Error);
        }
        async Task CommitAsync(string name)
        {
            File.WriteAllText(Path.Combine(work, name), name);
            await GitAsync(work, "add", name);
            await GitAsync(work, "-c", "user.name=Planwharf Test", "-c", "user.email=test@example.invalid",
                "-c", "commit.gpgsign=false", "-c", "core.hooksPath=" + Path.Combine(tempDir, "no-hooks"), "commit", "-m", name);
        }

        try
        {
            await GitAsync(tempDir, "init", "--bare", "--initial-branch=main", remote);
            await GitAsync(work, "init", "--initial-branch=main");
            await CommitAsync("first.txt");
            await GitAsync(work, "remote", "add", "origin", remote);
            await GitAsync(work, "push", "origin", "main");
            await GitAsync(work, "switch", "-c", "planwharf/job");
            await CommitAsync("second.txt");
            await CommitAsync("third.txt");

            var inspector = Repository.CreateRepositoryInspector();
            var result = await inspector(new JsonObject { ["folder"] = work }, true);
            Assert.Equal(2, result["local"]!["unpushed"]!.GetValue<int>());
            Assert.Equal("No repository linked.", result["remote"]!["error"]!.GetValue<string>());
        }
        finally
        {
            foreach (var file in Directory.EnumerateFiles(tempDir, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task CreateRepositoryInspector_PreservesPorcelainLeadingSpacesAndSkipsEmptyLines()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "pw-repo-status-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(tempDir, ".git"));
        File.WriteAllText(Path.Combine(tempDir, ".git", "config"), "[core]\n\trepositoryformatversion = 0\n");
        var canonical = ProjectWorkspace.LinkedWorkspace(tempDir)!;
        try
        {
            var inspector = Repository.CreateRepositoryInspector(execute: (cmd, args, opt) =>
                Task.FromResult(args.Contains("--show-toplevel")
                    ? new RepoExecResult(true, canonical, null)
                    : args.Contains("--porcelain")
                        ? new RepoExecResult(true, " M docs/a.md\r\n\r\n?? new.txt\r\n", null)
                        : new RepoExecResult(true, "", null)));

            var result = await inspector(new JsonObject { ["folder"] = canonical }, true);

            Assert.Equal(new[] { " M docs/a.md", "?? new.txt" },
                result["local"]!["changes"]!.AsArray().Select(line => line!.GetValue<string>()).ToArray());
            Assert.Equal(2, result["local"]!["uncommitted"]!.GetValue<int>());
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task DefaultExecuteAsync_AndInspector_PreservePorcelainInRealRepository()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "pw-repo-status-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(tempDir, "docs"));
        async Task<RepoExecResult> GitAsync(params string[] args)
        {
            var result = await Repository.DefaultExecuteAsync("git", new[] { "-C", tempDir }.Concat(args).ToArray());
            Assert.True(result.Ok, result.Error);
            return result;
        }

        try
        {
            await GitAsync("init", "--initial-branch=main");
            var trackedFile = Path.Combine(tempDir, "docs", "a.md");
            File.WriteAllText(trackedFile, "Original\n");
            await GitAsync("add", "docs/a.md");
            await GitAsync("-c", "user.name=Planwharf Test", "-c", "user.email=test@example.invalid",
                "-c", "commit.gpgsign=false", "-c", "core.hooksPath=" + Path.Combine(tempDir, "no-hooks"),
                "commit", "-m", "Test fixture");
            File.WriteAllText(trackedFile, "Modified\n");
            File.WriteAllText(Path.Combine(tempDir, "new.txt"), "Untracked\n");

            var status = await GitAsync("status", "--porcelain");
            Assert.Equal(" M docs/a.md\n?? new.txt", status.Stdout.Replace("\r\n", "\n"));

            var inspector = Repository.CreateRepositoryInspector();
            var result = await inspector(new JsonObject { ["folder"] = tempDir }, true);
            Assert.Equal(new[] { " M docs/a.md", "?? new.txt" },
                result["local"]!["changes"]!.AsArray().Select(line => line!.GetValue<string>()).ToArray());
            Assert.Equal(2, result["local"]!["uncommitted"]!.GetValue<int>());
            Assert.Equal("main", result["local"]!["branch"]!.GetValue<string>());
        }
        finally
        {
            foreach (var file in Directory.EnumerateFiles(tempDir, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task CreateRepositoryInspector_TrimsScalarOutputsWhilePreservingPorcelainPrefixesAndEmptyStatus()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "pw-repo-scalar-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(tempDir, ".git"));
        File.WriteAllText(Path.Combine(tempDir, ".git", "config"), "[core]\n\trepositoryformatversion = 0\n");
        var canonical = ProjectWorkspace.LinkedWorkspace(tempDir)!;
        var porcelainStdout = "\n M docs/a.md\r\n\r\n D docs/old.md\r\nA  added.txt\r\n?? new.txt\r\n";
        try
        {
            var inspector = Repository.CreateRepositoryInspector(execute: (cmd, args, opt) =>
            {
                if (cmd == "gh")
                {
                    if (args.Contains("api") && args.Any(a => a.StartsWith("repos/owner/repo/branches/")))
                        return Task.FromResult(new RepoExecResult(true, " abcdef1234567890abcdef1234567890abcdef12 \r\n", null));
                    return Task.FromResult(new RepoExecResult(true, "\n {\"private\":false,\"default_branch\":\"main\"} \r\n", null));
                }
                if (args.Contains("--show-toplevel"))
                    return Task.FromResult(new RepoExecResult(true, $" {canonical} \r\n", null));
                if (args.Contains("symbolic-ref"))
                    return Task.FromResult(new RepoExecResult(true, " main \n", null));
                if (args.Contains("--verify"))
                    return Task.FromResult(new RepoExecResult(true, " abcdef1234567890abcdef1234567890abcdef12 \n", null));
                if (args.Contains("--porcelain"))
                    return Task.FromResult(new RepoExecResult(true, porcelainStdout, null));
                if (args.Contains("get-url"))
                    return Task.FromResult(new RepoExecResult(true, " https://github.com/owner/repo.git \n", null));
                if (args.Contains("--is-shallow-repository"))
                    return Task.FromResult(new RepoExecResult(true, " false \n", null));
                if (args.Contains("merge-base"))
                    return Task.FromResult(new RepoExecResult(true, " base123 \n", null));
                if (args.Contains("rev-list"))
                    return Task.FromResult(new RepoExecResult(true, " 1\t0 \n", null));
                return Task.FromResult(new RepoExecResult(true, "", null));
            });

            var result = await inspector(new JsonObject { ["folder"] = canonical, ["github"] = "https://github.com/owner/repo" }, true);

            Assert.Equal("main", result["local"]!["branch"]!.GetValue<string>());
            Assert.Equal("owner/repo", result["local"]!["originRepository"]!.GetValue<string>());
            Assert.False(result["local"]!["shallow"]!.GetValue<bool>());
            Assert.Equal(new[] { " M docs/a.md", " D docs/old.md", "A  added.txt", "?? new.txt" },
                result["local"]!["changes"]!.AsArray().Select(line => line!.GetValue<string>()).ToArray());
            Assert.Equal(4, result["local"]!["uncommitted"]!.GetValue<int>());
            Assert.Equal("ahead", result["comparison"]!["status"]!.GetValue<string>());
            Assert.Equal(1, result["comparison"]!["ahead"]!.GetValue<int>());
            Assert.Equal("base123", result["comparison"]!["mergeBase"]!.GetValue<string>());

            porcelainStdout = "\r\n\r\n";
            var clean = await inspector(new JsonObject { ["folder"] = canonical, ["github"] = "https://github.com/owner/repo" }, true);
            Assert.Empty(clean["local"]!["changes"]!.AsArray());
            Assert.Equal(0, clean["local"]!["uncommitted"]!.GetValue<int>());
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task CreateRepositoryInspector_CachesResultsUntilTtlExpires()
    {
        int executeCalls = 0;
        var inspector = Repository.CreateRepositoryInspector(
            execute: (cmd, args, opt) =>
            {
                executeCalls++;
                if (cmd == "gh")
                {
                    return Task.FromResult(new RepoExecResult(true, "{\"private\":true,\"default_branch\":\"main\"}", null));
                }
                return Task.FromResult(new RepoExecResult(true, "", null));
            },
            ttlMs: 60000
        );

        var project = new JsonObject
        {
            ["folder"] = null,
            ["github"] = "https://github.com/owner/project"
        };

        var res1 = await inspector(project, false);
        Assert.Equal("github", res1["remote"]?["provider"]?.ToString());
        var callsAfterFirst = executeCalls;
        Assert.True(callsAfterFirst > 0);

        var res2 = await inspector(project, false);
        Assert.Equal(callsAfterFirst, executeCalls);

        var res3 = await inspector(project, true);
        Assert.True(executeCalls > callsAfterFirst);
    }

    [Fact]
    public async Task CreateRepositoryInspector_DivergedHistory_DetectsCommitCountsViaMergeBase()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "pw-repo-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var gitDir = Path.Combine(tempDir, ".git");
        Directory.CreateDirectory(gitDir);
        File.WriteAllText(Path.Combine(gitDir, "config"), "[core]\n\trepositoryformatversion = 0\n");
        var canonical = ProjectWorkspace.LinkedWorkspace(tempDir)!;
        try
        {
            var inspector = Repository.CreateRepositoryInspector(
                execute: (cmd, args, opt) =>
                {
                    if (cmd == "gh")
                    {
                        if (args.Contains("api") && args.Any(a => a.StartsWith("repos/owner/repo/branches/")))
                            return Task.FromResult(new RepoExecResult(true, "abcdef1234567890abcdef1234567890abcdef12", null));
                        return Task.FromResult(new RepoExecResult(true, "{\"private\":false,\"default_branch\":\"main\"}", null));
                    }
                    if (cmd == "git")
                    {
                        if (args.Contains("--show-toplevel"))
                            return Task.FromResult(new RepoExecResult(true, canonical, null));
                        if (args.Contains("rev-list"))
                            return Task.FromResult(new RepoExecResult(true, "2\t1", null));
                        if (args.Contains("merge-base"))
                            return Task.FromResult(new RepoExecResult(true, "base123", null));
                        if (args.Contains("rev-parse"))
                            return Task.FromResult(new RepoExecResult(true, "abcdef1234567890abcdef1234567890abcdef12", null));
                        return Task.FromResult(new RepoExecResult(true, "", null));
                    }
                    return Task.FromResult(new RepoExecResult(true, "", null));
                }
            );

            var project = new JsonObject
            {
                ["folder"] = canonical,
                ["github"] = "https://github.com/owner/repo"
            };

            var res = await inspector(project, true);
            var comp = res["comparison"] as JsonObject;
            Assert.NotNull(comp);
            Assert.Equal("diverged", comp["status"]?.ToString());
            Assert.Equal(2, comp["ahead"]?.GetValue<int>());
            Assert.Equal(1, comp["behind"]?.GetValue<int>());
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }
}
