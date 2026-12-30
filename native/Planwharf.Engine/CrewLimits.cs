using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;

namespace Planwharf.Engine;

/// <summary>
/// What one command of the crew may use, with all that it starts: a share of the computer's memory, a number of processes
/// and a time. 0 is no limit. A worker's test that started itself again and again closed the owner's session (attempt-508,
/// 29 December 2026). The owner can change them, because some work really needs a lot of memory.
/// </summary>
public sealed record CrewLimits(int MemoryPercent, int Processes, int Minutes)
{
    public static readonly CrewLimits Usual = new(50, 400, 120);
    public static readonly int[] MemoryChoices = [25, 50, 75, 90, 0], ProcessChoices = [200, 400, 1000, 0], MinuteChoices = [30, 120, 480, 0];

    // Every step runs in a process of its own, which gets the environment of Planwharf.
    public const string Variable = "PLANWHARF_CREW_LIMITS";

    public static CrewLimits Current
    {
        get => Read(Environment.GetEnvironmentVariable(Variable));
        set => Environment.SetEnvironmentVariable(Variable, value.ToString());
    }

    /// <summary>A missing or unreadable text gives the usual limits, never none.</summary>
    public static CrewLimits Read(string? text)
    {
        var parts = (text ?? "").Split(',');
        int Part(int at, int usual, int most) => parts.Length == 3 && int.TryParse(parts[at], NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            && (number == 0 || number >= 1 && number <= most) ? number : usual;
        return new(Part(0, Usual.MemoryPercent, 95), Part(1, Usual.Processes, 100_000), Part(2, Usual.Minutes, 100_000));
    }

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{MemoryPercent},{Processes},{Minutes}");
}

/// <summary>One process, as the computer lists it. Start only tells two processes with the same number apart.</summary>
public sealed record CrewProcess(int Id, int Parent, long Start, string Name, long Memory);

/// <summary>A command that was stopped: which limit, and what it had reached.</summary>
public sealed record CrewStop(int Id, string Limit, string Said, string Command)
{
    public JsonObject Json(string attempt) => new()
    {
        ["event"] = "command-stopped", ["at"] = DateTime.UtcNow.ToString("o"), ["attempt"] = attempt, ["limit"] = Limit, ["said"] = Said, ["command"] = Command
    };
}

/// <summary>
/// Looks at a model's process tree every second and stops the one command that goes over a limit, not the model. The model
/// sees its command end and goes on. Systemd and Windows hold the whole tree a little above, for what grows between two looks.
/// </summary>
public sealed class CrewWatch(int root, CrewLimits limits, bool whole, Action<CrewStop> stopped) : IDisposable
{
    // The programs through which a model runs a command. The topmost one is the command, with all that it started.
    static readonly HashSet<string> Shells = new(StringComparer.OrdinalIgnoreCase) { "sh", "bash", "dash", "zsh", "fish", "ksh", "cmd.exe", "powershell.exe", "pwsh.exe", "pwsh", "bash.exe" };

    readonly CancellationTokenSource _end = new();
    readonly Dictionary<int, (long Start, DateTime Since)> _seen = [];
    readonly HashSet<int> _first = [];

    /// <summary>For the tests: a computer with this memory, in bytes.</summary>
    public long? Total { get; init; }
    public TimeSpan Every { get; init; } = TimeSpan.FromSeconds(1);
    /// <summary>For the tests: this long instead of the minutes.</summary>
    public TimeSpan? Longest { get; init; }

    /// <summary>Watches the program until it ends or this is disposed. Nothing that goes wrong here may end the step.</summary>
    public CrewWatch Begin()
    {
        _ = Task.Run(async () =>
        {
            while (!_end.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(Every, _end.Token).ConfigureAwait(false);
                    if (!Look()) return;
                }
                catch (OperationCanceledException) { return; }
                catch (Exception error) when (error is not OutOfMemoryException) { }
            }
        });
        return this;
    }

    public void Dispose() => _end.Cancel();

    bool Look()
    {
        var all = CrewProcesses.All();
        if (all.All(item => item.Id != root)) return false;
        var tree = Tree(all, root, _seen, DateTime.UtcNow).Select(item => item with { Memory = CrewProcesses.Memory(item) }).ToList();
        // When memory runs out between two looks, Linux ends a command before the model that runs it.
        if (!whole) foreach (var item in tree.Where(item => item.Id != root && !_first.Contains(item.Id) && UnderShell(tree, item)).ToList()) { _first.Add(item.Id); CrewProcesses.EndsFirst(item.Id); }
        var (total, free) = CrewProcesses.Computer();
        if (Total is { } given) (total, free) = (given, given);
        if (Judge(tree, total, free, DateTime.UtcNow) is not { } found) return true;
        var command = CrewProcesses.Command(found.Id);
        CrewProcesses.Stop(tree, found.Id);
        stopped(found with { Command = command });
        return true;
    }

    bool UnderShell(List<CrewProcess> tree, CrewProcess item)
    {
        for (var at = item; at is not null && at.Id != root; at = tree.Find(up => up.Id == at.Parent && up.Id != at.Id)) if (Shells.Contains(at.Name)) return true;
        return false;
    }

    /// <summary>The program and all that it started, also what lost its parent since the last look.</summary>
    public static List<CrewProcess> Tree(IReadOnlyList<CrewProcess> all, int root, Dictionary<int, (long Start, DateTime Since)> seen, DateTime now)
    {
        var byParent = all.Where(item => item.Id != item.Parent).ToLookup(item => item.Parent);
        var tree = new Dictionary<int, CrewProcess>();
        var next = new Queue<CrewProcess>(all.Where(item => item.Id == root || (seen.TryGetValue(item.Id, out var known) && known.Start == item.Start)));
        while (next.TryDequeue(out var item))
            if (tree.TryAdd(item.Id, item)) foreach (var child in byParent[item.Id]) next.Enqueue(child);
        foreach (var gone in seen.Keys.Where(id => !tree.TryGetValue(id, out var item) || item.Start != seen[id].Start).ToList()) seen.Remove(gone);
        foreach (var item in tree.Values) seen.TryAdd(item.Id, (item.Start, now));
        return [.. tree.Values];
    }

    /// <summary>The command to stop now, or null.</summary>
    public CrewStop? Judge(IReadOnlyList<CrewProcess> tree, long total, long free, DateTime now)
    {
        var byId = tree.ToDictionary(item => item.Id);
        int Top(CrewProcess item)
        {
            if (whole) return root;
            int? shell = null, first = null;
            for (var at = item; at.Id != root;)
            {
                if (Shells.Contains(at.Name)) shell = at.Id;
                first = at.Id;
                if (!byId.TryGetValue(at.Parent, out var up)) break;
                at = up;
            }
            // Without a shell the model started the program itself: what it started last is the least of it to stop.
            return shell ?? first ?? 0;
        }
        var commands = tree.GroupBy(Top).Where(group => group.Key != 0).Select(group => (Id: group.Key, Memory: group.Sum(item => item.Memory), Count: group.Count(),
            // A program that the model keeps beside it, such as a tool server, is no command: only a shell has a time.
            Shell: whole || byId.TryGetValue(group.Key, out var top) && Shells.Contains(top.Name), Since: _seen.TryGetValue(group.Key, out var known) ? known.Since : now)).ToList();
        if (commands.Count == 0) return null;
        static string Size(long bytes) => bytes >= 1L << 30 ? (bytes / (double)(1L << 30)).ToString("0.#", CultureInfo.InvariantCulture) + " GB" : bytes / (1L << 20) + " MB";
        var most = total / 100 * limits.MemoryPercent;
        // The model's own program is stopped only when no command explains the memory.
        var shells = commands.Where(item => item.Shell).ToList();
        var heavy = shells.Count > 0 && shells.MaxBy(item => item.Memory) is var command && command.Memory > most / 4 ? command : commands.MaxBy(item => item.Memory);
        if (limits.MemoryPercent > 0 && total > 0 && heavy.Memory > most / 4 && tree.Sum(item => item.Memory) > most)
            return new(heavy.Id, "memory", $"it used {Size(heavy.Memory)} of memory with {heavy.Count} processes; the limit is {Size(most)}", "");
        // Two steps at once can each stay under their own limit and still fill the computer.
        if (limits.MemoryPercent > 0 && total > 0 && free < total / 25 && heavy.Memory > total / 5)
            return new(heavy.Id, "memory", $"the computer had only {Size(free)} of memory left, and it used {Size(heavy.Memory)}", "");
        var many = commands.MaxBy(item => item.Count);
        if (limits.Processes > 0 && many.Count > limits.Processes)
            return new(many.Id, "processes", $"it had {many.Count} processes; the limit is {limits.Processes}", "");
        var longest = Longest ?? TimeSpan.FromMinutes(limits.Minutes);
        var old = shells.Count > 0 ? shells.MinBy(item => item.Since) : (Id: 0, Memory: 0L, Count: 0, Shell: false, Since: now);
        if (longest > TimeSpan.Zero && now - old.Since > longest)
            return new(old.Id, "time", $"it ran for more than {Math.Max(1, (int)longest.TotalMinutes)} minutes, the limit", "");
        return null;
    }
}

/// <summary>What the computer says of its processes, on Linux, Windows and the rest.</summary>
static class CrewProcesses
{
    public static List<CrewProcess> All()
    {
        var found = new List<CrewProcess>();
        if (OperatingSystem.IsWindows())
        {
            foreach (var (id, parent, name) in Runner.WindowsProcesses()) found.Add(new((int)id, (int)parent, 0, name, 0));
            return found;
        }
        if (!OperatingSystem.IsLinux())
        {
            using var ps = Process.Start(new ProcessStartInfo("ps", ["-A", "-o", "pid=,ppid=,rss=,comm="]) { RedirectStandardOutput = true, UseShellExecute = false })!;
            foreach (var line in ps.StandardOutput.ReadToEnd().Split('\n'))
                if (line.Split((char[]?)null, 4, StringSplitOptions.RemoveEmptyEntries) is [var id, var parent, var size, var name])
                    found.Add(new(int.Parse(id, CultureInfo.InvariantCulture), int.Parse(parent, CultureInfo.InvariantCulture), 0, Path.GetFileName(name.Trim()), long.Parse(size, CultureInfo.InvariantCulture) * 1024));
            return found;
        }
        foreach (var folder in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(folder), NumberStyles.None, CultureInfo.InvariantCulture, out var id)) continue;
            try
            {
                // "12 (a name) S 1 …": the name can hold spaces and brackets.
                var text = File.ReadAllText(folder + "/stat");
                int from = text.IndexOf('('), to = text.LastIndexOf(')');
                var rest = text[(to + 2)..].Split(' ');
                if (rest[0] is not ("Z" or "X")) found.Add(new(id, int.Parse(rest[1], CultureInfo.InvariantCulture), long.Parse(rest[19], CultureInfo.InvariantCulture), text[(from + 1)..to], 0));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        return found;
    }

    /// <summary>The memory of its own, also when it was moved to the disk. What it shares with others is not counted.</summary>
    public static long Memory(CrewProcess item)
    {
        try
        {
            if (OperatingSystem.IsWindows()) { using var process = Process.GetProcessById(item.Id); return process.PrivateMemorySize64; }
            if (!OperatingSystem.IsLinux()) return item.Memory;
            long sum = 0;
            foreach (var line in File.ReadLines($"/proc/{item.Id}/status"))
                if (line.StartsWith("RssAnon:", StringComparison.Ordinal) || line.StartsWith("VmSwap:", StringComparison.Ordinal) || line.StartsWith("RssShmem:", StringComparison.Ordinal))
                    sum += long.Parse(line[(line.IndexOf(':') + 1)..^2].Trim(), CultureInfo.InvariantCulture) * 1024;
            return sum;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return 0; }
    }

    public static (long Total, long Free) Computer()
    {
        if (!OperatingSystem.IsLinux())
        {
            var memory = GC.GetGCMemoryInfo();
            return (memory.TotalAvailableMemoryBytes, memory.TotalAvailableMemoryBytes);
        }
        long total = 0, free = 0;
        foreach (var line in File.ReadLines("/proc/meminfo"))
        {
            long Value() => long.Parse(line[(line.IndexOf(':') + 1)..^2].Trim(), CultureInfo.InvariantCulture) * 1024;
            if (line.StartsWith("MemTotal:", StringComparison.Ordinal)) total = Value();
            if (line.StartsWith("MemAvailable:", StringComparison.Ordinal)) { free = Value(); break; }
        }
        return (total, free);
    }

    public static void EndsFirst(int id)
    {
        if (!OperatingSystem.IsLinux()) return;
        try { File.WriteAllText($"/proc/{id}/oom_score_adj", "900"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    public static string Command(int id)
    {
        try
        {
            var text = OperatingSystem.IsLinux() ? File.ReadAllText($"/proc/{id}/cmdline").Replace('\0', ' ').Trim() : "";
            return ActivityEvidence.Redact(text.Length > 600 ? text[..600] : text);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return ""; }
    }

    /// <summary>Ends the command and all that it started. Paused first, so that nothing new starts meanwhile.</summary>
    public static void Stop(IReadOnlyList<CrewProcess> tree, int top)
    {
        if (OperatingSystem.IsWindows()) { Runner.StopProcessTreeWin32((uint)top); return; }
        var byParent = tree.ToLookup(item => item.Parent);
        var ids = new List<int> { top };
        for (var at = 0; at < ids.Count; at++) foreach (var child in byParent[ids[at]]) if (!ids.Contains(child.Id)) ids.Add(child.Id);
        foreach (var id in ids.Where(id => id > 1)) Runner.SignalProcess(id, OperatingSystem.IsLinux() ? 19 : 17);
        // What started between the look and the pause.
        var late = All().ToLookup(item => item.Parent);
        for (var at = 0; at < ids.Count; at++) foreach (var child in late[ids[at]]) if (!ids.Contains(child.Id)) ids.Add(child.Id);
        foreach (var id in ids.Where(id => id > 1 && id != Environment.ProcessId)) Runner.SignalProcess(id, 9);
    }
}
