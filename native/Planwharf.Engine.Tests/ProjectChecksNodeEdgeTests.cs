// Edge cases the node --test check did not lock down: this program under another path,
// a launch check that throws, a relative PATH entry, overlapping lookups, and a live
// run that fails, hangs, or runs beside another run.
using System.Diagnostics;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Engine.Tests;

public sealed class ProjectChecksNodeEdgeTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("pw-node-edge-").FullName;

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }

    string Touch(string relative)
    {
        var file = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "node");
        return file;
    }

    [Fact]
    public void Bundled_node_beats_the_bin_layout_and_an_earlier_copy_of_this_program_is_skipped()
    {
        var self = Touch("Planwharf");
        var beside = Touch("app/node/node");
        var bin = Touch("app/node/bin/node");
        var onPath = Touch("usr/bin/node");
        var starts = new[] { Path.Combine(root, "app") };
        bool Exists(string path) => path == beside || path == bin || path == onPath || path == self;

        Assert.Equal(beside, ProjectChecks.ResolveNodeProgram(self, starts, Exists, onPath, "node"));

        var selfCopy = Touch("first/node/node");
        var later = Touch("second/node/node");
        Assert.Equal(later, ProjectChecks.ResolveNodeProgram(
            selfCopy,
            [Path.Combine(root, "first"), Path.Combine(root, "second")],
            path => path == selfCopy || path == later || path == onPath,
            onPath,
            "node"));
        Assert.Equal("node", ProjectChecks.ResolveNodeProgram(self, null, _ => false, null, "node"));
        Assert.False(Path.IsPathRooted(ProjectChecks.ResolveNodeProgram(self, null, _ => false, null, "node")));
    }

    [Fact]
    public void A_path_that_is_this_program_is_skipped_when_the_spelling_differs()
    {
        var self = Touch("app/node/node");
        var real = Touch("usr/bin/node");
        var relativeDir = Path.GetRelativePath(Directory.GetCurrentDirectory(), Path.GetDirectoryName(self)!);
        var pathEnv = relativeDir + Path.PathSeparator + Path.GetDirectoryName(real);
        var found = ProjectChecks.FirstNodeOnPath(pathEnv, "node", Path.PathSeparator, self, File.Exists);
        Assert.NotNull(found);
        var chosen = found!;
        Assert.Equal(Path.GetFullPath(real), Path.GetFullPath(chosen));
        Assert.NotEqual(Path.GetFullPath(self), Path.GetFullPath(chosen));

        var dotted = Path.Combine(Path.GetDirectoryName(self)!, ".", "node");
        Assert.Equal("node", ProjectChecks.ResolveNodeProgram(self, [], File.Exists, dotted, "node"));

        var slashed = self + Path.DirectorySeparatorChar;
        var resolved = ProjectChecks.ResolveNodeProgram(slashed, [Path.Combine(root, "app")], File.Exists, real, "node");
        Assert.Equal(Path.GetFullPath(real), Path.GetFullPath(resolved));
        Assert.NotEqual(Path.GetFullPath(self), Path.GetFullPath(resolved));
    }

    [Fact]
    public void A_link_to_this_program_is_skipped_and_a_link_to_real_node_is_kept()
    {
        var self = Touch("Planwharf");
        var linkDir = Path.Combine(root, "app", "node");
        Directory.CreateDirectory(linkDir);
        var absoluteLink = Path.Combine(linkDir, "node");
        File.CreateSymbolicLink(absoluteLink, self);
        var relativeLink = Path.Combine(root, "rel", "node");
        Directory.CreateDirectory(Path.GetDirectoryName(relativeLink)!);
        File.CreateSymbolicLink(relativeLink, Path.GetRelativePath(Path.GetDirectoryName(relativeLink)!, self));
        var realTarget = Touch("lib/node-real");
        var realLink = Path.Combine(root, "bin", "node");
        Directory.CreateDirectory(Path.GetDirectoryName(realLink)!);
        File.CreateSymbolicLink(realLink, realTarget);

        Assert.Equal(Path.GetFullPath(realLink), Path.GetFullPath(ProjectChecks.ResolveNodeProgram(
            self, [Path.Combine(root, "app")], File.Exists, realLink, "node")));
        Assert.Equal(Path.GetFullPath(realLink), Path.GetFullPath(ProjectChecks.FirstNodeOnPath(
            Path.GetDirectoryName(relativeLink) + Path.PathSeparator + Path.GetDirectoryName(realLink),
            "node",
            Path.PathSeparator,
            self,
            File.Exists)!));
    }

    [Fact]
    public void A_failed_launch_check_and_a_broken_path_entry_are_skipped()
    {
        var self = Touch("trap/node");
        var real = Touch("usr/bin/node");
        var denied = Path.Combine(root, "denied");
        var pathEnv = string.Join(Path.PathSeparator,
            "bad\0dir",
            "\"\"",
            "   ",
            Path.GetDirectoryName(self)!,
            denied,
            "\"" + Path.Combine(root, "Program Files", "nodejs") + "\"",
            Path.GetDirectoryName(real)!);
        Directory.CreateDirectory(Path.Combine(root, "Program Files", "nodejs"));
        var spaced = Touch("Program Files/nodejs/node");

        var found = ProjectChecks.FirstNodeOnPath(pathEnv, "node", Path.PathSeparator, self, path =>
        {
            if (path.StartsWith(denied, StringComparison.Ordinal)) throw new UnauthorizedAccessException("denied");
            if (path.Contains("Program Files", StringComparison.Ordinal)) throw new NotSupportedException("spaced");
            return File.Exists(path);
        });
        Assert.NotNull(found);
        Assert.Equal(Path.GetFullPath(real), Path.GetFullPath(found!));

        Assert.Equal(real, ProjectChecks.ResolveNodeProgram(
            self,
            ["bad\0start", Path.Combine(root, "missing")],
            path => path == real ? true : throw new ArgumentException("no"),
            real,
            "node"));
        Assert.Equal(spaced, ProjectChecks.FirstNodeOnPath(
            "\"" + Path.GetDirectoryName(spaced) + "\"",
            "node",
            Path.PathSeparator,
            null,
            File.Exists));
    }

    [Fact]
    public void A_relative_path_entry_is_returned_as_an_absolute_program()
    {
        var relativeDir = "rel-node-bin";
        var relativeNode = Path.Combine(relativeDir, "node");
        var found = ProjectChecks.FirstNodeOnPath(relativeDir, "node", Path.PathSeparator, null, path => path == relativeNode || path == Path.GetFullPath(relativeNode));
        Assert.NotNull(found);
        Assert.True(Path.IsPathRooted(found!));
        Assert.Equal(Path.GetFullPath(relativeNode), found);
    }

    [Fact]
    public void The_file_name_match_follows_the_operating_system()
    {
        var self = Touch("self");
        var onPath = Touch("usr/bin/node");
        var upper = Path.Combine(root, "app", "node", "NODE");
        if (OperatingSystem.IsWindows())
        {
            // Windows file names ignore case: the bundled NODE is the file found at app\node\node.
            Assert.Equal(Path.Combine(root, "app", "node", "node"), ProjectChecks.ResolveNodeProgram(self, [Path.Combine(root, "app")],
                path => string.Equals(path, upper, StringComparison.OrdinalIgnoreCase) || path == onPath, onPath, "node"));
            var upperExe = Path.Combine(root, "NODE.EXE");
            Assert.Equal(upperExe, ProjectChecks.ResolveNodeProgram(Path.Combine(root, "self.exe"), [], _ => true, upperExe, "node.exe"));
        }
        else
        {
            Assert.Equal(onPath, ProjectChecks.ResolveNodeProgram(self, [Path.Combine(root, "app")], path => path == upper || path == onPath, onPath, "node"));
        }
    }

    [Fact]
    public async Task Overlapping_lookups_agree_on_the_real_program()
    {
        var self = Touch("trap/node");
        var good = Touch("bin/node");
        var pathEnv = Path.GetDirectoryName(self) + Path.PathSeparator + Path.GetDirectoryName(good);
        var tasks = Enumerable.Range(0, 24).Select(i => Task.Run(() =>
        {
            var found = ProjectChecks.FirstNodeOnPath(pathEnv, "node", Path.PathSeparator, self, path =>
            {
                if (i % 5 == 0 && path == self) throw new IOException("busy");
                return path == self || path == good;
            });
            var resolved = ProjectChecks.ResolveNodeProgram(self, [Path.Combine(root, "gone"), ""], path => path == good, found, "node");
            return (found, resolved);
        })).ToArray();
        var results = await Task.WhenAll(tasks);
        Assert.All(results, pair =>
        {
            Assert.Equal(good, pair.found);
            Assert.Equal(good, pair.resolved);
        });
    }

    [Fact(Timeout = 15000)]
    public async Task The_resolved_program_is_node_itself()
    {
        using var process = new Process();
        process.StartInfo.FileName = ProjectChecks.NodeProgram();
        process.StartInfo.ArgumentList.Add("--version");
        process.StartInfo.UseShellExecute = false;
        process.StartInfo.CreateNoWindow = true;
        process.StartInfo.RedirectStandardOutput = true;
        process.StartInfo.RedirectStandardError = true;
        Assert.True(process.Start());
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(5000))
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            Assert.Fail("The program did not exit.");
        }
        Assert.Equal(0, process.ExitCode);
        Assert.StartsWith("v", (await stdout).Trim(), StringComparison.Ordinal);
        await stderr;
    }

    [Fact(Timeout = 25000)]
    public async Task Live_node_errors_run_together_and_a_later_check_recovers()
    {
        var syntax = Folder("syntax", "bad.test.cjs", "const test = require('node:test'); test('bad', ( => {});\n");
        var exit4 = Folder("exit4", "exit4.test.cjs", "console.log('ran-inside-node'); process.exit(4);\n");
        var context = Folder("context", "context.test.cjs", """
            const test = require('node:test');
            const assert = require('node:assert');
            test('context', () => {
              assert.notStrictEqual(process.env.NODE_TEST_CONTEXT, 'keep');
              assert.strictEqual(process.env.CI, '1');
              assert.strictEqual(process.env.PW_EDGE_MARK, 'yes');
            });
            """);
        var loud = Folder("loud", "loud.test.cjs", """
            const test = require('node:test');
            test('loud', () => {
              process.stderr.write('E'.repeat(80000));
              process.stderr.write('EDGE_TAIL_OK');
            });
            """);
        var limit = new ProjectChecks.CheckOptions { TimeoutMs = 15000 };
        var marked = new ProjectChecks.CheckOptions
        {
            TimeoutMs = 15000,
            Env = new Dictionary<string, string>
            {
                ["NODE_TEST_CONTEXT"] = "keep",
                ["CI"] = "0",
                ["PW_EDGE_MARK"] = "yes"
            }
        };
        var results = await Task.WhenAll(
            ProjectChecks.RunChecks(syntax, limit),
            ProjectChecks.RunChecks(exit4, limit),
            ProjectChecks.RunChecks(context, marked),
            ProjectChecks.RunChecks(loud, limit));

        var broken = results[0]!;
        NotTheLock(broken);
        Assert.NotEqual(0, broken.ExitCode);
        Assert.Contains("SyntaxError", broken.Output, StringComparison.Ordinal);

        var exited = results[1]!;
        NotTheLock(exited);
        Assert.NotEqual(0, exited.ExitCode);
        Assert.Contains("ran-inside-node", exited.Output, StringComparison.Ordinal);

        var clean = results[2]!;
        NotTheLock(clean);
        Assert.True(clean.ExitCode == 0, clean.Output);
        Assert.Contains("context", clean.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("skipping running files", clean.Output, StringComparison.Ordinal);

        var noisy = results[3]!;
        NotTheLock(noisy);
        Assert.True(noisy.ExitCode == 0, noisy.Output);
        Assert.Contains("EDGE_TAIL_OK", noisy.Output, StringComparison.Ordinal);

        File.Delete(Path.Combine(syntax, "bad.test.cjs"));
        File.WriteAllText(Path.Combine(syntax, "ok.test.cjs"), "const test = require('node:test'); test('recovers', () => {});\n");
        var again = await ProjectChecks.RunChecks(syntax, limit);
        NotTheLock(again);
        Assert.True(again!.ExitCode == 0, again.Output);
        Assert.Contains("recovers", again.Output, StringComparison.Ordinal);
    }

    [Fact(Timeout = 20000)]
    public async Task A_hung_node_test_is_stopped_and_the_next_check_passes()
    {
        var folder = Folder("hang", "hang.test.cjs", """
            const fs = require('node:fs');
            fs.writeFileSync(process.env.PW_HANG_PID, process.pid + '\n' + process.ppid);
            setInterval(() => {}, 1000);
            """);
        var pidFile = Path.Combine(folder, "pid");
        try
        {
            var hung = await ProjectChecks.RunChecks(folder, new ProjectChecks.CheckOptions
            {
                TimeoutMs = 2500,
                Env = new Dictionary<string, string> { ["PW_HANG_PID"] = pidFile }
            });
            NotTheLock(hung, allowTimeout: true);
            Assert.True(hung!.TimedOut, hung.Output);
            Assert.NotEqual(0, hung.ExitCode ?? -1);
            Assert.True(File.Exists(pidFile), hung.Output);
        }
        finally
        {
            KillRecorded(pidFile);
        }

        File.Delete(Path.Combine(folder, "hang.test.cjs"));
        File.WriteAllText(Path.Combine(folder, "ok.test.cjs"), "const test = require('node:test'); test('after-hang', () => {});\n");
        var again = await ProjectChecks.RunChecks(folder, new ProjectChecks.CheckOptions { TimeoutMs = 15000 });
        NotTheLock(again);
        Assert.True(again!.ExitCode == 0, again.Output);
        Assert.Contains("after-hang", again.Output, StringComparison.Ordinal);
    }

    string Folder(string name, string file, string text)
    {
        var dir = Path.Combine(root, name);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, file), text);
        return dir;
    }

    static void NotTheLock(ProjectChecks.CheckResult? result, bool allowTimeout = false)
    {
        Assert.NotNull(result);
        if (!allowTimeout) Assert.False(result!.TimedOut);
        Assert.NotEqual(4, result!.ExitCode);
        Assert.DoesNotContain("already open", result.Output, StringComparison.OrdinalIgnoreCase);
    }

    static void KillRecorded(string path)
    {
        if (!File.Exists(path)) return;
        foreach (var line in File.ReadAllLines(path))
        {
            if (!int.TryParse(line.Trim(), out var pid) || pid <= 0) continue;
            try
            {
                using var process = Process.GetProcessById(pid);
                process.Kill(entireProcessTree: true);
                process.WaitForExit(2000);
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                // The process already ended, or this system cannot stop the tree.
            }
        }
    }
}
