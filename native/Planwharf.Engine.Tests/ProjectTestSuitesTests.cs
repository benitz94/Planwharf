using System.Text.Json.Nodes;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Engine.Tests;

// Owner, 23 December 2026: Planwharf's own run knew only JavaScript and stopped at the first suite.
public sealed class ProjectTestSuitesTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("pw-suites-").FullName;
    const string TestProject = """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.11.1" /></ItemGroup></Project>""";

    public void Dispose()
    {
        // Git's object files are read-only, and Windows does not delete those.
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(root, true);
    }

    void Write(string path, string text = "")
    {
        var full = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    static string? Installed(string name) => name is "dotnet" or "python3" ? "/tools/" + name : null;

    string[] Labels(Func<string, string?>? find = null) => ProjectTestSuites.Find(root, find ?? Installed).Select(suite => suite.Spec.Label).ToArray();

    Task<ProjectChecks.CheckResult?> Run(Func<string, (int? Exit, string Output)> answer) => ProjectChecks.RunChecks(root,
        new ProjectChecks.CheckOptions { FindProgram = Installed }, (request, events) =>
        {
            var (exit, output) = answer(string.Join(" ", request.Args));
            events.Output(output);
            events.Close(exit);
        });

    [Fact]
    public void Every_CSharp_test_project_is_found_and_not_the_programs_or_other_peoples_code()
    {
        Write("app/App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        Write("app.tests/App.Tests.csproj", TestProject);
        Write("lib.tests/Lib.Tests.fsproj", TestProject);
        Write("node_modules/x/X.Tests.csproj", TestProject);
        Write("vendor/y/Y.Tests.csproj", TestProject);
        Write(".old/Z.Tests.csproj", TestProject);
        Assert.Equal(["dotnet test app.tests/App.Tests.csproj", "dotnet test lib.tests/Lib.Tests.fsproj"], Labels());
        Assert.Empty(Labels(_ => null));
    }

    // Owner, 1 January 2027: one after another they took more than four minutes.
    [Fact]
    public async Task Suites_run_side_by_side_after_one_build_each_and_a_failure_is_run_again_alone()
    {
        Write("a.tests/A.Tests.csproj", TestProject);
        Write("b.tests/B.Tests.csproj", TestProject);
        Write("c.tests/C.Tests.csproj", TestProject);
        var (running, most, building, failures) = (0, 0, 0, 0);
        var calls = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var heard = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var together = new TaskCompletionSource();
        var result = await ProjectChecks.RunChecks(root, new ProjectChecks.CheckOptions
        {
            FindProgram = Installed, AtOnce = 2, Heard = (label, ended) => heard.Enqueue(label + (ended is null ? " begins" : " ended " + ended.ExitCode))
        }, (request, events) => _ = Task.Run(async () =>
        {
            var line = request.Args[0] + " " + request.Args[1][0] + (request.Args.Contains("--no-build") ? " ready" : "");
            calls.Enqueue(line);
            if (request.Args[0] == "build")
            {
                Assert.Equal(1, Interlocked.Increment(ref building));
                await Task.Delay(5);
                Interlocked.Decrement(ref building);
                // C does not build: its own run says why.
                events.Close(request.Args[1][0] == 'c' ? 1 : 0);
                return;
            }
            var now = Interlocked.Increment(ref running);
            lock (together) most = Math.Max(most, now);
            if (now == 2) together.TrySetResult();
            if (line.EndsWith("ready", StringComparison.Ordinal)) await together.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Interlocked.Decrement(ref running);
            events.Output(line);
            events.Close(line == "test b ready" ? 1 + 0 * Interlocked.Increment(ref failures) : 0);
        }));

        Assert.Equal(2, most);
        Assert.Equal(["build a", "build b", "build c"], calls.Take(3));
        Assert.Equal(["test a ready", "test b ready"], calls.Skip(3).Take(2).Order());
        Assert.Equal(["test b", "test c"], calls.Skip(5));
        Assert.Equal(0, result!.ExitCode);
        Assert.Equal(3, result.Runs.Count);
        Assert.Contains("B.Tests.csproj failed the first time and passed the second", result.Output);
        Assert.Contains("dotnet test b.tests/B.Tests.csproj ended 1", heard);
        Assert.Equal("dotnet test c.tests/C.Tests.csproj ended 0", heard.Last());
        Assert.DoesNotContain(heard, line => line.Contains("build", StringComparison.Ordinal));
    }

    [Fact]
    public void Copies_in_folders_that_git_ignores_are_not_run()
    {
        Assert.Equal(0, Worktrees.RunGit(new(root, ["init", "-q"], 10000, 100000)).Status);
        Write(".gitignore", "logs/\n");
        Write("tests/test_a.py", "import pytest\n");
        Write("logs/old/tests/test_a.py", "import pytest\n");
        Write("logs/old/Old.Tests.csproj", TestProject);
        var suite = Assert.Single(ProjectTestSuites.Find(root, Installed));
        Assert.Equal(["-m", "pytest", "-q", "-p", "no:cacheprovider", "./tests/test_a.py"], suite.Spec.Args);
    }

    [Fact]
    public void Python_runs_with_pytest_or_unittest_as_the_tests_are_written()
    {
        Write("tool/test_tool.py", "import unittest\nclass A(unittest.TestCase):\n    def test_a(self): pass\n");
        Write("pkg/__init__.py");
        Write("pkg/tests/__init__.py");
        Write("pkg/tests/test_p.py", "from unittest import TestCase\n");
        var suites = ProjectTestSuites.Find(root, Installed);
        Assert.Equal(2, suites.Count);
        Assert.Equal(["-m", "unittest", "discover", "-s", "pkg/tests", "-p", "test*.py", "-t", "."], suites[0].Spec.Args);
        Assert.Equal(["-m", "unittest", "discover", "-s", "tool", "-p", "test*.py"], suites[1].Spec.Args);

        Write("tests/test_b.py", "def test_b():\n    assert True\n");
        Assert.Equal(["python -m pytest"], Labels());
        // The project's own settings say what to run.
        Write("pyproject.toml", "[tool.pytest.ini_options]\ntestpaths = ['tests']\n");
        Assert.Equal(["-m", "pytest", "-q", "-p", "no:cacheprovider"], Assert.Single(ProjectTestSuites.Find(root, Installed)).Spec.Args);
        // The project's own environment comes first.
        var own = OperatingSystem.IsWindows() ? ".venv/Scripts/python.exe" : ".venv/bin/python";
        Write(own);
        Assert.Equal(Path.GetFullPath(Path.Combine(root, own)), Path.GetFullPath(Assert.Single(ProjectTestSuites.Find(root, Installed)).Spec.Command));
    }

    // Owner's AI_COMPANION_3D, 26 December 2026: its tests are in packages/brain and were never run here.
    [Fact]
    public async Task The_npm_tests_of_inner_packages_run_in_their_own_folder()
    {
        const string tested = """{"scripts":{"test":"node --test"}}""";
        static string? WithNode(string name) => name == "node" ? "/tools/bin/node" : null;
        Write("packages/brain/package.json", tested);
        Write("packages/brain/test/a.test.js");
        Write("packages/body/package.json", tested);
        Write("apps/desktop/package.json", """{"scripts":{"start":"node start.mjs"}}""");
        Write("examples/one/package.json", tested);
        Write("node_modules/x/package.json", tested);
        Assert.True(ProjectChecks.HasTests(root));
        Assert.Equal(["cd packages/body && npm test", "cd packages/brain && npm test"], Labels(WithNode));
        Directory.Delete(Path.Combine(root, "node_modules"), true);
        var places = new List<string>();
        async Task<ProjectChecks.CheckResult?> Answer(int exit, string output)
        {
            places.Clear();
            return await ProjectChecks.RunChecks(root, new ProjectChecks.CheckOptions { FindProgram = WithNode }, (request, events) =>
            {
                if (request.WorkingDirectory != root) Assert.StartsWith(Path.GetDirectoryName("/tools/bin/node") + Path.PathSeparator, request.Environment["PATH"]);
                places.Add(Path.GetRelativePath(root, request.WorkingDirectory).Replace('\\', '/'));
                events.Output(output);
                events.Close(exit);
            });
        }
        var good = await Answer(0, "ok");
        Assert.Equal(["packages/body", "packages/brain"], places);
        Assert.Equal(0, good!.ExitCode);
        Assert.Equal(1, (await Answer(1, "not ok 1 - a"))!.ExitCode);
        Assert.Null(await Answer(1, "TypeError [ERR_UNKNOWN_FILE_EXTENSION]: Unknown file extension \".ts\" for /a/b.test.ts"));
        const string missing = "Error [ERR_MODULE_NOT_FOUND]: Cannot find package 'three' imported from /a/b.js";
        // It asks for no package, so nothing is left to install.
        Assert.Equal(1, (await Answer(1, missing))!.ExitCode);
        foreach (var name in new[] { "brain", "body" }) Write($"packages/{name}/package.json", """{"scripts":{"test":"node --test"},"devDependencies":{"three":"1"}}""");
        Assert.Null(await Answer(1, missing));
        Directory.CreateDirectory(Path.Combine(root, "node_modules"));
        Assert.Equal(1, (await Answer(1, missing))!.ExitCode);

        // Test files outside the packages still run as before.
        Write("test/top.test.js");
        await Answer(0, "ok");
        Assert.Equal([".", "packages/body", "packages/brain"], places);
        // The project's own script says itself what to run.
        Write("package.json", tested);
        Assert.Empty(Labels(WithNode));
    }

    [Fact]
    public void TypeScript_tests_use_an_installed_Node_that_runs_them()
    {
        if (OperatingSystem.IsWindows()) return;
        string Node(string dir, string says)
        {
            Write(dir + "/node", $"#!/bin/sh\necho {says}\n");
            var path = Path.Combine(root, dir, "node");
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return path;
        }
        var (system, old, good) = (Node(".n/system", ""), Node(".n/old", ""), Node(".n/good", "strip"));
        Write("packages/brain/package.json", """{"scripts":{"test":"node --test \"test/**/*.test.ts\""}}""");
        string Used(string own) => Assert.Single(ProjectTestSuites.Find(root, name => name == "node" ? own : null, () => [old, good])).Env["PATH"].Split(Path.PathSeparator)[0];
        Assert.Equal(Path.GetDirectoryName(good), Used(system));
        Write("packages/brain/package.json", """{"scripts":{"test":"node --test"}}""");
        Assert.Equal(Path.GetDirectoryName(system), Used(system));
        Write("packages/brain/test/a.test.ts");
        Assert.Equal(Path.GetDirectoryName(good), Used(system));
    }

    [Fact]
    public async Task All_suites_run_and_one_that_fails_makes_the_run_fail()
    {
        Write("test/a.test.js");
        Write("a.tests/A.Tests.csproj", TestProject);
        Write("tests/test_a.py", "import pytest\n");
        var good = await Run(_ => (0, "ok"));
        Assert.Equal("node --test + dotnet test a.tests/A.Tests.csproj + python -m pytest", good!.Label);
        Assert.Equal(0, good.ExitCode);
        Assert.Equal(3, good.Runs.Count);
        Assert.False(CheckOutcomes.HasUnmetRequiredChecks(CheckOutcomes.NormalizeCheckResult(good)));

        var bad = await Run(args => args.StartsWith("test ", StringComparison.Ordinal) ? (1, "Expected 4, got 5") : (0, "ok"));
        Assert.Equal(1, bad!.ExitCode);
        Assert.Contains("== dotnet test a.tests/A.Tests.csproj: exit 1\nExpected 4, got 5", bad.Output);
        var outcomes = CheckOutcomes.NormalizeCheckResult(bad);
        Assert.True(CheckOutcomes.HasUnmetRequiredChecks(outcomes));
        Assert.Equal(["passed", "failed", "passed"], outcomes["commands"]!.AsArray().Select(command => command!["outcome"]!.GetValue<string>()));
    }

    [Theory]
    [InlineData(2, "E   ModuleNotFoundError: No module named 'torch'", true)]
    [InlineData(1, "/usr/bin/python3: No module named pytest", true)]
    [InlineData(5, "no tests ran in 0.01s", true)]
    [InlineData(2, "E   ModuleNotFoundError: No module named 'game'", false)]
    [InlineData(1, "FAILED tests/test_a.py::test_x\nNo module named 'torch'", false)]
    [InlineData(1, "FAILED tests/test_a.py::test_x - assert 1 == 2", false)]
    public async Task A_suite_whose_tools_are_missing_here_counts_neither_as_passed_nor_as_failed(int exit, string output, bool skipped)
    {
        Write("test/a.test.js");
        Write("game/core.py");
        Write("tests/test_a.py", "import pytest\n");
        var result = await Run(args => args.Contains("pytest", StringComparison.Ordinal) ? (exit, output) : (0, "ok"));
        Assert.Equal(skipped ? 0 : exit, result!.ExitCode);
        Assert.Equal(skipped ? 1 : 0, result.NotRun.Count);
        Assert.Equal(skipped, result.Output.Contains("Not run on this computer", StringComparison.Ordinal));
        if (!skipped) return;
        // The lead judges work of which a suite could not run.
        var checks = new JsonObject { ["label"] = "node --test", ["exitCode"] = 0, ["timedOut"] = false, ["output"] = "ok" };
        var results = new JsonArray { new JsonObject { ["status"] = "COMPLETE" }, new JsonObject { ["status"] = "COMPLETE" } };
        Assert.True(Autonomy.CleanFinish(results, checks));
        checks["notRun"] = new JsonArray(result.NotRun.Select(text => (JsonNode)text).ToArray());
        Assert.False(Autonomy.CleanFinish(results, checks));
        // Alone, it is as if the project had no tests that Planwharf can run.
        File.Delete(Path.Combine(root, "test", "a.test.js"));
        Assert.Null(await Run(_ => (exit, output)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(9)]
    public async Task A_suite_that_fails_runs_once_more(int failures)
    {
        Write("a.tests/A.Tests.csproj", TestProject);
        var runs = 0;
        var result = await Run(_ => ++runs <= failures ? (1, "Slow_test [FAIL]") : (0, "ok"));
        Assert.Equal(2, runs);
        Assert.Equal(failures == 1 ? 0 : 1, result!.ExitCode);
        Assert.Contains("Slow_test [FAIL]", result.Output);
        Assert.Equal(failures == 1, result.Output.Contains("failed the first time and passed the second", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_failure_long_before_the_end_of_the_output_is_named()
    {
        Write("test/a.test.js");
        var end = string.Concat(Enumerable.Range(1, 5000).Select(number => $"ok {number} - fine\n"));
        var text = "# Error: expected 4, got 5\nnot ok 166 - engine/start.test.cjs\n  error: 'test failed'\n" + end + "# fail 1\n";
        var result = await Run(_ => (1, text));
        Assert.Contains("not ok 166 - engine/start.test.cjs", result!.Output);
        Assert.Contains("expected 4, got 5", result.Output);
        Assert.EndsWith("# fail 1\n", result.Output);
        Assert.True(result.Output.Length <= 3000);
        Assert.DoesNotContain("not ok", (await Run(_ => (0, text)))!.Output);
    }

    [Theory]
    [InlineData("error NETSDK1045: The current .NET SDK does not support targeting .NET 11.0", true)]
    [InlineData("error CS1002: ; expected", false)]
    public async Task A_missing_SDK_is_not_a_failure_and_a_build_error_is(string output, bool skipped)
    {
        Write("a.tests/A.Tests.csproj", TestProject);
        var result = await Run(_ => (1, output));
        if (skipped) Assert.Null(result);
        else Assert.Equal(1, result!.ExitCode);
    }
}
