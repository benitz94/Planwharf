using Planwharf.Engine;
using Xunit;

namespace Planwharf.Engine.Tests;

public sealed class DiaryTests
{
    [Fact]
    public void Output_held_open_after_the_program_exits_is_given_up_and_noted()
    {
        // On Windows a program started by git can keep git's output open after git exits; waiting for it hung the
        // owner's first C# start (3 December 2026).
        var lines = new List<string>();
        var previous = Diary.Write;
        Diary.Write = lines.Add;
        try
        {
            var never = new TaskCompletionSource<string>().Task;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Assert.False(Diary.Settled("git status", never, Task.FromResult("")));
            Assert.True(clock.Elapsed < Diary.OutputGrace + TimeSpan.FromSeconds(5));
            Assert.Contains(lines, line => line.StartsWith("git status: the program exited but its output stayed open", StringComparison.Ordinal));
            Assert.True(Diary.Settled("git log", Task.FromResult("a"), Task.FromResult("")));
        }
        finally { Diary.Write = previous; }
    }
}
