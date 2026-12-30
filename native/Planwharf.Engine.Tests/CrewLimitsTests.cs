using System.Diagnostics;
using Xunit;

namespace Planwharf.Engine.Tests;

// Owner, 30 December 2026: no command of the crew may block the computer, and what stopped it must be said.
public sealed class CrewLimitsTests
{
    const long Gb = 1L << 30;
    static readonly DateTime Now = new(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("25,1000,480", "25,1000,480")]
    [InlineData("0,0,0", "0,0,0")]
    [InlineData(null, "50,400,120")]
    [InlineData("", "50,400,120")]
    [InlineData("99,-3,x", "50,400,120")]
    [InlineData("50,400", "50,400,120")]
    public void Limits_that_cannot_be_read_are_the_usual_ones_and_never_none(string? text, string read) => Assert.Equal(read, CrewLimits.Read(text).ToString());

    static CrewProcess P(int id, int parent, string name, long memory = 0, long start = 1) => new(id, parent, start, name, memory);

    static CrewStop? Judge(CrewLimits limits, List<CrewProcess> all, long free = 20 * Gb, TimeSpan? later = null, bool whole = false)
    {
        using var watch = new CrewWatch(1, limits, whole, _ => { });
        var seen = (Dictionary<int, (long, DateTime)>)typeof(CrewWatch).GetField("_seen", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(watch)!;
        return watch.Judge(CrewWatch.Tree(all, 1, seen, Now), 30 * Gb, free, Now + (later ?? TimeSpan.Zero));
    }

    // The owner's case, small: a model, its tool server, a quiet command, and a test that starts itself 66 times.
    static List<CrewProcess> Runaway()
    {
        var all = new List<CrewProcess> { P(1, 9, "claude", Gb), P(2, 1, "node", Gb / 2), P(3, 1, "bash"), P(4, 3, "dotnet", Gb), P(5, 1, "bash"), P(900, 9, "firefox", 9 * Gb) };
        for (var at = 0; at < 66; at++) all.Add(P(10 + at, at == 0 ? 5 : 9 + at, "python3.12", 352L << 20));
        return all;
    }

    [Fact]
    public void The_command_over_a_limit_is_stopped_and_not_the_model_or_another_command()
    {
        var memory = Judge(CrewLimits.Usual, Runaway())!;
        Assert.Equal((5, "memory"), (memory.Id, memory.Limit));
        Assert.Equal("it used 22.7 GB of memory with 67 processes; the limit is 15 GB", memory.Said);
        var processes = Judge(new CrewLimits(90, 50, 0), Runaway())!;
        Assert.Equal((5, "processes", "it had 67 processes; the limit is 50"), (processes.Id, processes.Limit, processes.Said));
        Assert.Null(Judge(new CrewLimits(90, 100, 120), Runaway()));
        Assert.Null(Judge(new CrewLimits(0, 0, 0), Runaway(), free: 0, later: TimeSpan.FromDays(9)));
        // Two steps, each under its own limit, that fill the computer together.
        Assert.Equal((5, "memory"), Judge(new CrewLimits(90, 100, 120), Runaway(), free: Gb) is { } full ? (full.Id, full.Limit) : default);
    }

    [Fact]
    public void Only_a_command_has_a_time_and_a_test_of_the_project_is_stopped_whole()
    {
        var quiet = new List<CrewProcess> { P(1, 9, "claude"), P(2, 1, "node"), P(3, 1, "bash"), P(4, 3, "sleep") };
        var late = Judge(CrewLimits.Usual, quiet, later: TimeSpan.FromMinutes(121))!;
        Assert.Equal((3, "time", "it ran for more than 120 minutes, the limit"), (late.Id, late.Limit, late.Said));
        Assert.Null(Judge(CrewLimits.Usual, quiet, later: TimeSpan.FromMinutes(119)));
        Assert.Null(Judge(CrewLimits.Usual, quiet.Take(2).ToList(), later: TimeSpan.FromDays(1)));
        Assert.Equal(1, Judge(CrewLimits.Usual, Runaway(), whole: true)!.Id);
    }

    [Fact]
    public void What_lost_its_parent_stays_in_the_tree_and_a_reused_number_does_not()
    {
        var seen = new Dictionary<int, (long Start, DateTime Since)>();
        CrewWatch.Tree([P(1, 9, "claude"), P(2, 1, "bash"), P(3, 2, "server"), P(4, 2, "old")], 1, seen, Now);
        var tree = CrewWatch.Tree([P(1, 9, "claude"), P(3, 0, "server"), P(4, 0, "stranger", start: 7)], 1, seen, Now);
        Assert.Equal([1, 3], tree.Select(item => item.Id).Order());
    }

    // Real, small commands: a model that starts one, tells how it ended and goes on.
    [Theory]
    [InlineData("processes", "for i in 1 2 3 4 5 6 7 8 9; do sleep 20 & done; wait")]
    [InlineData("memory", "head -c 90000000 /dev/zero | tail | sleep 20")]
    [InlineData("time", "sleep 20")]
    [InlineData("", "sleep 1; exit 5")]
    public async Task A_real_command_over_a_limit_ends_and_its_model_goes_on(string limit, string command)
    {
        if (OperatingSystem.IsWindows()) return;
        var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        // A shell of its own for the command, so that the first one stands for the model.
        foreach (var part in new[] { "-c", "/bin/sh -c '" + command + "; exit $?'; echo \"ended $?\"; sleep 0.3; echo model", "x" }) start.ArgumentList.Add(part);
        using var model = Process.Start(start)!;
        var stops = new List<CrewStop>();
        using var watch = new CrewWatch(model.Id, new CrewLimits(limit == "memory" ? 50 : 0, limit == "processes" ? 6 : 0, 0), false, stops.Add)
            { Total = 100_000_000, Every = TimeSpan.FromMilliseconds(100), Longest = limit == "time" ? TimeSpan.FromMilliseconds(500) : null }.Begin();
        var clock = Stopwatch.StartNew();
        var said = await model.StandardOutput.ReadToEndAsync();
        await model.WaitForExitAsync();
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), "waited " + clock.Elapsed);
        Assert.Equal(limit.Length > 0 ? "ended 137\nmodel\n" : "ended 5\nmodel\n", said);
        if (limit.Length == 0) { Assert.Empty(stops); return; }
        var stop = Assert.Single(stops);
        Assert.Equal(limit, stop.Limit);
        if (OperatingSystem.IsLinux()) Assert.Contains("sleep 20", stop.Command);
    }

    // On Windows a job holds the whole tree: the third process is refused.
    [Fact]
    public async Task On_Windows_a_job_refuses_more_processes_than_the_limit()
    {
        if (!OperatingSystem.IsWindows()) return;
        // The limit has a tenth and ten more, for what Windows itself starts beside a console.
        var start = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        using var shell = Process.Start(start)!;
        Assert.True(CrewJob.Hold(shell, new CrewLimits(50, 1, 0)));
        for (var at = 0; at < 30; at++) await shell.StandardInput.WriteLineAsync("start /b ping -n 4 127.0.0.1 >nul");
        await shell.StandardInput.WriteLineAsync("exit");
        var most = 0;
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(3)) { most = Math.Max(most, Runner.WindowsProcesses().Count(item => item.Name.Equals("ping.exe", StringComparison.OrdinalIgnoreCase))); await Task.Delay(50); }
        Assert.InRange(most, 1, 11);
    }
}
