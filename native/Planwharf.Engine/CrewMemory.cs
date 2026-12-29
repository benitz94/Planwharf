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
    /// How a program of the crew starts on Linux, with the program as $0 and its arguments after it. It and all that it
    /// starts get a scope of their own with at most half of the memory, where systemd can give one: when they need more,
    /// Linux ends one of them and nothing else. In any case they are the first to end when memory runs out. Each "exec"
    /// keeps the process id, the input and the output. The prompt can hold a "$", which systemd must not read as a variable.
    /// </summary>
    public const string LaunchScript = """
        { echo 500 >/proc/self/oom_score_adj; } 2>/dev/null
        for more in '--expand-environment=no -p OOMPolicy=continue' '--expand-environment=no' ''; do
          own="systemd-run --user --scope --quiet --collect -p MemoryMax=50% -p MemorySwapMax=1G $more"
          if $own true </dev/null >/dev/null 2>&1; then exec $own "$0" "$@"; fi
        done
        exec "$0" "$@"
        """;

    /// <summary>Changes the start of a program into a limited one. One that is not found stays as it is, so its start still fails.</summary>
    public static ProcessStartInfo Limit(ProcessStartInfo start)
    {
        if (!OperatingSystem.IsLinux() || start.UseShellExecute || start.Arguments.Length > 0 || Find(start.FileName) is not { } program) return start;
        string[] given = [.. start.ArgumentList];
        start.FileName = "/bin/sh";
        start.ArgumentList.Clear();
        foreach (var part in (string[])["-c", LaunchScript.ReplaceLineEndings("\n"), program, .. given]) start.ArgumentList.Add(part);
        return start;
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
