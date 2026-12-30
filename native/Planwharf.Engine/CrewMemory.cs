using System.Diagnostics;

namespace Planwharf.Engine;

/// <summary>
/// Keeps what the crew runs in a project from filling the computer's memory. A worker's new test started itself again and
/// again: 66 Python programs took 23 GB, Linux ended the remote desktop and the owner's whole session, and Planwharf with
/// it (owner's attempt-508, 29 December 2026).
/// </summary>
public static class CrewMemory
{
    /// <summary>
    /// How a program of the crew starts on Linux, with the program as $0, its memory and its number of tasks as $1 and $2,
    /// and then its arguments. It and all that it starts get a scope of their own, where systemd can give one: when they
    /// need more, Linux ends one of them and nothing else. In any case they are the first to end when memory runs out. Each
    /// "exec" keeps the process id, the input and the output. The prompt can hold a "$", which systemd must not read as a
    /// variable. CrewWatch stops a single command earlier and says why: this is for what grows faster than it looks.
    /// </summary>
    public const string LaunchScript = """
        { echo 500 >/proc/self/oom_score_adj; } 2>/dev/null
        memory=$1; tasks=$2; shift 2
        for more in '--expand-environment=no -p OOMPolicy=continue' '--expand-environment=no' ''; do
          own="systemd-run --user --scope --quiet --collect -p MemoryMax=$memory -p MemorySwapMax=0 -p TasksMax=$tasks $more"
          if $own true </dev/null >/dev/null 2>&1; then exec $own "$0" "$@"; fi
        done
        exec "$0" "$@"
        """;

    /// <summary>Changes the start of a program into a limited one. One that is not found stays as it is, so its start still fails.</summary>
    public static ProcessStartInfo Limit(ProcessStartInfo start)
    {
        if (!OperatingSystem.IsLinux() || start.UseShellExecute || start.Arguments.Length > 0 || Find(start.FileName) is not { } program) return start;
        var limits = CrewLimits.Current;
        string[] given = [.. start.ArgumentList];
        start.FileName = "/bin/sh";
        start.ArgumentList.Clear();
        // Tasks are threads too: one program of many threads is not many processes.
        foreach (var part in (string[])["-c", LaunchScript.ReplaceLineEndings("\n"), program, limits.MemoryPercent == 0 ? "infinity" : Math.Min(95, limits.MemoryPercent + 5) + "%",
            limits.Processes == 0 ? "infinity" : (limits.Processes * 20).ToString(System.Globalization.CultureInfo.InvariantCulture), .. given]) start.ArgumentList.Add(part);
        return start;
    }

    /// <summary>Watches a program that was started with Limit, until it ends.</summary>
    public static CrewWatch Watch(Process process, Action<CrewStop> stopped, bool whole = false)
    {
        var limits = CrewLimits.Current;
        if (OperatingSystem.IsWindows()) CrewJob.Hold(process, limits);
        return new CrewWatch(process.Id, limits, whole, stopped).Begin();
    }

    static string? Find(string name)
    {
        if (name.Contains('/')) return Path.IsPathRooted(name) && Runs(name) ? name : null;
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries)
            .Select(folder => Path.Combine(folder, name)).FirstOrDefault(path => Path.IsPathRooted(path) && Runs(path));
    }

    static bool Runs(string path) => OperatingSystem.IsLinux() && File.Exists(path)
        && (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
}
