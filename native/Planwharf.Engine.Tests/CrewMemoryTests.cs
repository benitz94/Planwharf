using System.Diagnostics;
using Xunit;

namespace Planwharf.Engine.Tests;

// Owner, 29 December 2026: a worker's test started 66 copies of Python and the whole session of the computer was closed.
public sealed class CrewMemoryTests : IDisposable
{
    readonly string _folder = Directory.CreateTempSubdirectory("planwharf-memory-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    string Script(string name, string body)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, "#!/bin/sh\n" + body);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, (UnixFileMode)0b111_101_101);
        return path;
    }

    [Theory]
    [InlineData("new", "--expand-environment=no -p OOMPolicy=continue ")]
    [InlineData("no policy", "--expand-environment=no ")]
    [InlineData("old", "")]
    [InlineData("none", null)]
    public async Task A_program_of_the_crew_is_limited_and_otherwise_starts_as_before(string systemd, string? more)
    {
        if (!OperatingSystem.IsLinux()) return;
        // Stands in for systemd: it refuses the options it does not know, says which ones it got, and runs the program.
        Script("systemd-run", systemd == "none" ? "exit 1\n" : $$"""
            got=
            while :; do case "$1" in -p) got="$got$1 $2 "; shift 2;; -*) got="$got$1 "; shift;; *) break;; esac; done
            case "{{systemd}}:$got" in old:*expand*|"no policy":*OOMPolicy*) exit 1;; esac
            [ "$1" = true ] || echo "$got"
            exec "$@"
            """);
        var program = Script("program", "echo \"$$ $(cat /proc/self/oom_score_adj)\"\nprintf '<%s>' \"$@\"\ncat\nexit 7\n");
        var start = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true };
        foreach (var part in new[] { "-p", "two words", "$HOME `date` 'x' \"y\"\nz", "" }) start.ArgumentList.Add(part);
        start.Environment["PATH"] = _folder + ":" + Environment.GetEnvironmentVariable("PATH");
        using var process = Process.Start(CrewMemory.Limit(start))!;
        await process.StandardInput.WriteAsync("prompt");
        process.StandardInput.Close();
        var said = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.Equal((more is null ? "" : "--user --scope --quiet --collect -p MemoryMax=55% -p MemorySwapMax=0 -p TasksMax=8000 " + more + "\n")
            + process.Id + " 500\n<-p><two words><$HOME `date` 'x' \"y\"\nz><>prompt", said);
        Assert.Equal(7, process.ExitCode);
    }

    [Fact]
    public void A_program_that_is_not_there_still_fails_to_start()
    {
        foreach (var name in new[] { "planwharf-no-such-program", Path.Combine(_folder, "missing") })
        {
            var start = new ProcessStartInfo(name) { UseShellExecute = false };
            Assert.Equal(name, CrewMemory.Limit(start).FileName);
            Assert.Throws<System.ComponentModel.Win32Exception>(() => Process.Start(start));
        }
    }

    // Every place that starts a model or the project's tests uses the limit.
    [Fact]
    public void The_worker_the_lead_and_the_projects_tests_are_limited()
    {
        var engine = new DirectoryInfo(AppContext.BaseDirectory);
        while (engine != null && !Directory.Exists(Path.Combine(engine.FullName, "Planwharf.Engine"))) engine = engine.Parent;
        string Read(string file) => File.ReadAllText(Path.Combine(engine!.FullName, "Planwharf.Engine", file));
        Assert.DoesNotContain("processRunner(psi) : Process.Start(psi)", Read("Runner.cs"));
        Assert.Equal(2, Read("Runner.cs").Split("Process.Start(CrewMemory.Limit(psi))").Length - 1);
        Assert.Contains("CrewMemory.Watch(child", Read("Runner.cs"));
        foreach (var file in new[] { "ProjectChecks.cs", "AcceptanceGate.cs" })
        {
            Assert.Contains("CrewMemory.Limit(process.StartInfo)", Read(file));
            Assert.Contains("CrewMemory.Watch(process", Read(file));
        }
    }
}
