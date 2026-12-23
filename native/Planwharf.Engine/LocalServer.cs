using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace Planwharf.Engine;

// Turns the program that serves the local models (Magnitude) on and off, and says how it is (owner, 22 December 2026:
// a button in Planwharf instead of a command in the terminal). It keeps running when Planwharf closes, so its state is
// read from the computer each time and never remembered.
public static class LocalServer
{
    // The state words of the status answer.
    public const string On = "on", Starting = "starting", Off = "off", Missing = "missing";
    static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(3) };
    static readonly SemaphoreSlim Switch = new(1, 1);

    // Tests set these: another address, a stand-in program and another home folder.
    public static readonly AsyncLocal<(string Address, string Home)?> TestPlace = new();
    static string BaseAddress => TestPlace.Value?.Address ?? LocalModels.DefaultAddress;
    static string Home => TestPlace.Value?.Home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    static string LogFile => Path.Combine(Home, ".magnitude", "logs", "planwharf-serve.log");

    static string WindowsLauncher => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Magnitude CLI");

    public static string? Program()
    {
        var own = OperatingSystem.IsWindows() ? Path.Combine(WindowsLauncher, "magnitude.exe") : Path.Combine(Home, ".magnitude", "bin", "magnitude");
        if (File.Exists(own)) return own;
        return TestPlace.Value is null && Runner.Which("magnitude") is { Length: > 0 } found ? found : null;
    }

    public static async Task<string> StateAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var reply = await Http.GetAsync(BaseAddress + "/health", cancellationToken).ConfigureAwait(false);
            return reply.IsSuccessStatusCode ? On : Starting;
        }
        catch (HttpRequestException error) when (error.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused })
        {
            if (Servers().Count > 0) return Starting;
            return Program() is null ? Missing : Off;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            if (cancellationToken.IsCancellationRequested) throw;
            return Starting;
        }
    }

    // A local step at work: turning the models off would break it.
    public static bool Working(JsonObject store) => (store["execution"]?["subTasks"] as JsonArray ?? []).OfType<JsonObject>()
        .Any(step => (string?)step["status"] == "RUNNING" && (string?)step["provider"] == LocalModels.ProviderId);

    // Returns the state reached: "on", or "starting" when it needs longer than the wait.
    public static async Task<string> TurnOnAsync(TimeSpan wait, CancellationToken cancellationToken = default)
    {
        await Switch.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var state = await StateAsync(cancellationToken).ConfigureAwait(false);
            if (state == On) return On;
            if (state == Missing) throw new InvalidOperationException(Strings.T("Magnitude is not installed on this computer."));
            Process? started = null;
            if (state == Off)
            {
                if (HasUnit()) await Unit("start", cancellationToken).ConfigureAwait(false);
                else started = Launch(Program()!);
            }
            using (started)
            {
                var clock = Stopwatch.StartNew();
                while (clock.Elapsed < wait)
                {
                    await Task.Delay(300, cancellationToken).ConfigureAwait(false);
                    if (await StateAsync(cancellationToken).ConfigureAwait(false) == On)
                    {
                        await WaitForModelsAsync(wait - clock.Elapsed, cancellationToken).ConfigureAwait(false);
                        return On;
                    }
                    if (started is { HasExited: true } && Servers().Count == 0)
                        throw new InvalidOperationException(Strings.Format("Magnitude stopped as soon as it started: {0}", LastWords()));
                }
            }
            return Starting;
        }
        finally { Switch.Release(); }
    }

    // It answers a little before its models are listed. A server without any model is still on, so the wait is short.
    static async Task WaitForModelsAsync(TimeSpan left, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        var longest = left < TimeSpan.FromSeconds(15) ? left : TimeSpan.FromSeconds(15);
        var seen = 0;
        while (clock.Elapsed < longest)
        {
            var found = await LocalModels.DiscoverAsync(new JsonObject { ["baseUrl"] = BaseAddress }, cancellationToken).ConfigureAwait(false);
            var count = (found["models"] as JsonArray)?.Count ?? 0;
            // The same number twice: the list is no longer growing.
            if (count > 0 && count == seen) return;
            seen = count;
            await Task.Delay(300, cancellationToken).ConfigureAwait(false);
        }
    }

    public static async Task TurnOffAsync(TimeSpan wait, CancellationToken cancellationToken = default)
    {
        await Switch.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Stopped as a service first: the system would start again a server that only received a signal.
            if (HasUnit()) await Unit("stop", cancellationToken).ConfigureAwait(false);
            foreach (var id in Servers()) Ask(id);
            var clock = Stopwatch.StartNew();
            while (true)
            {
                if (await StateAsync(cancellationToken).ConfigureAwait(false) is Off or Missing) return;
                if (clock.Elapsed >= wait) break;
                await Task.Delay(300, cancellationToken).ConfigureAwait(false);
            }
            throw new InvalidOperationException(Strings.T("The local models are still on. If the Magnitude app is open, quit it there."));
        }
        finally { Switch.Release(); }
    }

    /// <summary>
    /// How the server starts outside Windows, with its program as $0 and its log as $1. The model filled the computer's
    /// memory, Linux ended it, and Planwharf with both projects at work was closed too, because the server counted as a
    /// part of Planwharf (owner, 23 December 2026). So it gets a scope of its own where systemd can give one, and it says
    /// that it is the first to end when memory runs out.
    /// </summary>
    public const string LaunchScript = """
        exec </dev/null >"$1" 2>&1
        { echo 500 >/proc/self/oom_score_adj; } 2>/dev/null
        own=; systemd-run --user --scope --quiet --collect true 2>/dev/null && own='systemd-run --user --scope --quiet --collect'
        if command -v setsid >/dev/null; then exec setsid $own "$0" serve; else exec $own "$0" serve; fi
        """;

    static Process? Launch(string program)
    {
        ProcessStartInfo start;
        if (OperatingSystem.IsWindows())
            start = new ProcessStartInfo(program, "serve") { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = Home };
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogFile)!);
            // Its own session and a log file instead of pipes, so it goes on when Planwharf closes.
            start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, WorkingDirectory = Home };
            foreach (var part in new[] { "-c", LaunchScript.ReplaceLineEndings("\n"), program, LogFile })
                start.ArgumentList.Add(part);
        }
        return Process.Start(start);
    }

    static string LastWords()
    {
        try { return File.ReadLines(LogFile).LastOrDefault(line => line.Trim().Length > 0)?.Trim() ?? ""; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return ""; }
    }

    // The "magnitude serve" programs running for this person, whoever started them: Planwharf, a terminal or the system.
    static List<int> Servers()
    {
        var found = new List<int>();
        if (OperatingSystem.IsWindows())
        {
            // Only the command-line install: the Magnitude app has the same name and is the owner's to close.
            string[] places = [WindowsLauncher, Path.Combine(Home, ".magnitude", "cli")];
            foreach (var process in Process.GetProcessesByName("magnitude"))
                using (process)
                    try
                    {
                        if (process.MainModule?.FileName is { } file && places.Any(place => file.StartsWith(place + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))) found.Add(process.Id);
                    }
                    catch (Exception error) when (error is Win32Exception or InvalidOperationException) { }
            return found;
        }
        if (!Directory.Exists("/proc")) return found;
        foreach (var folder in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(folder), out var id)) continue;
            try
            {
                var words = File.ReadAllText(folder + "/cmdline").Split('\0', StringSplitOptions.RemoveEmptyEntries);
                if (IsServer(words, Home, TestPlace.Value is null)) found.Add(id);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        return found;
    }

    // "magnitude serve", also behind an interpreter; never the shell or editor that only names it.
    public static bool IsServer(IReadOnlyList<string> words, string home, bool anyPlace)
    {
        var at = words.Count > 2 && Path.GetFileName(words[0]) is "sh" or "bash" && !words[1].StartsWith('-') ? 1 : 0;
        return words.Count == at + 2 && words[at + 1] == "serve" && Path.GetFileName(words[at]) == "magnitude"
            && (anyPlace || words[at].StartsWith(home, StringComparison.Ordinal));
    }

    static void Ask(int id)
    {
        if (OperatingSystem.IsWindows())
        {
            try { using var process = Process.GetProcessById(id); process.Kill(entireProcessTree: true); }
            catch (Exception error) when (error is ArgumentException or Win32Exception or InvalidOperationException) { }
        }
        else _ = kill(id, 15); // SIGTERM: Magnitude finishes the answer it is giving, then leaves.
    }

    [DllImport("libc", SetLastError = true)]
    static extern int kill(int id, int signal);

    // The background service Magnitude's own guide sets up on Linux.
    static bool HasUnit() => OperatingSystem.IsLinux() && TestPlace.Value is null && File.Exists(Path.Combine(Home, ".config", "systemd", "user", "magnitude.service"));

    static async Task Unit(string verb, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo("systemctl", ["--user", verb, "magnitude"]) { UseShellExecute = false, RedirectStandardError = true };
        using var process = Process.Start(start) ?? throw new Win32Exception();
        var said = await process.StandardError.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        if (process.ExitCode != 0) throw new InvalidOperationException(said.Trim());
    }
}
