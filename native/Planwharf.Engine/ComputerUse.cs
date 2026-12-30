using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Planwharf.Engine;

/// <summary>A graphics card, as its own program reports it. Memory in bytes.</summary>
public sealed record GraphicsCard(string Name, long Used, long Total, int Busy, int Degrees);

/// <summary>A model that Ollama holds in memory, and how much of it is in the graphics card.</summary>
public sealed record LoadedModel(string Name, long Size, long InCard);

/// <summary>
/// How hard this computer works now, for the Usage panel (owner, 30 December 2026). Everything is read on this computer and
/// stays here. What cannot be read is null or empty, never a guess.
/// </summary>
public sealed record ComputerUse(long MemoryUsed, long MemoryTotal, int? Processor, IReadOnlyList<GraphicsCard> Cards, IReadOnlyList<LoadedModel> Models)
{
    static readonly Lock Gate = new();
    static (long Busy, long All)? _before;

    public static async Task<ComputerUse> ReadAsync(CancellationToken cancellationToken = default)
    {
        var cards = CardsAsync(cancellationToken);
        var models = Ollama.LoadedAsync(cancellationToken);
        var (total, free) = Memory();
        return new(total - free, total, ProcessorNow(), await cards.ConfigureAwait(false), await models.ConfigureAwait(false));
    }

    static (long Total, long Free) Memory()
    {
        if (!OperatingSystem.IsWindows()) return OperatingSystem.IsLinux() ? CrewProcesses.Computer() : (0, 0);
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref status) ? ((long)status.Total, (long)status.Free) : (0, 0);
    }

    // The share of the time since the last reading, or null at the first one.
    static int? ProcessorNow()
    {
        (long Busy, long All) now;
        try
        {
            if (OperatingSystem.IsLinux()) now = ProcessorTimes(File.ReadLines("/proc/stat").First());
            else if (OperatingSystem.IsWindows() && GetSystemTimes(out var idle, out var kernel, out var user)) now = (kernel + user - idle, kernel + user);
            else return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException or InvalidOperationException) { return null; }
        lock (Gate)
        {
            var before = _before;
            _before = now;
            return before is { } old && now.All > old.All ? (int)Math.Clamp(100 * (now.Busy - old.Busy) / (now.All - old.All), 0, 100) : null;
        }
    }

    /// <summary>"cpu  user nice system idle iowait irq softirq steal …": waiting for the disk is not work.</summary>
    public static (long Busy, long All) ProcessorTimes(string line)
    {
        var times = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Take(8).Select(text => long.Parse(text, CultureInfo.InvariantCulture)).ToArray();
        var all = times.Sum();
        return (all - times[3] - (times.Length > 4 ? times[4] : 0), all);
    }

    static async Task<IReadOnlyList<GraphicsCard>> CardsAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("nvidia-smi",
                ["--query-gpu=name,memory.used,memory.total,utilization.gpu,temperature.gpu", "--format=csv,noheader,nounits"])
            { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true });
            if (process is null) return [];
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                var errors = process.StandardError.ReadToEndAsync(limit.Token);
                var text = await process.StandardOutput.ReadToEndAsync(limit.Token).ConfigureAwait(false);
                await errors.ConfigureAwait(false);
                await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
                return process.ExitCode == 0 ? ReadCards(text) : [];
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(); } catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                return [];
            }
        }
        // A computer without this program has no card it can tell about.
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) { return []; }
    }

    /// <summary>One card for each line: "name, used MiB, total MiB, busy %, degrees". A value it does not report is "[N/A]".</summary>
    public static IReadOnlyList<GraphicsCard> ReadCards(string text)
    {
        var cards = new List<GraphicsCard>();
        foreach (var line in text.Split('\n'))
        {
            var parts = line.Split(',').Select(part => part.Trim()).ToArray();
            if (parts.Length != 5 || Number(parts[1]) is not { } used || Number(parts[2]) is not (> 0 and var total)) continue;
            cards.Add(new(parts[0], used << 20, total << 20, (int)(Number(parts[3]) ?? -1), (int)(Number(parts[4]) ?? -1)));
        }
        return cards;
        static long? Number(string part) => long.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatus
    {
        public uint Length, Load;
        public ulong Total, Free, TotalPage, FreePage, TotalVirtual, FreeVirtual, FreeExtended;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
}
