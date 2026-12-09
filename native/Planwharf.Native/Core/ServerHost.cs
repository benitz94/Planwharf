using Planwharf.Engine;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Planwharf.Native.Core;

// Starts the same local Planwharf server the web and desktop versions use, and stops it on exit.
// The engine is not changed: the window only talks to http://127.0.0.1:<port>/.
public sealed class ServerHost : IAsyncDisposable
{
    // The address the engine prints, also when one is already running on this data ("Planwharf already
    // running: http://…", for example after an update or a window closed without Quit): the app connects to it.
    static readonly Regex AddressLine = new(@"^(?:Planwharf already running: )?(http://127\.0\.0\.1:\d+)\s*$", RegexOptions.Multiline);

    Process? process;
    StreamWriter? log;
    public string? Address { get; private set; }
    public string DataFolder { get; }
    public string LogFile => Path.Combine(DataFolder, "native.log");
    internal string? AppRootOverride { get; set; }

    // An explicit folder wins. PLANWHARF_DATA is the isolated notebook for a validation launch,
    // so that launch does not open the installed app's data folder or its Telegram listener.
    public static string ResolveDataFolder(string? dataFolder = null)
    {
        if (!string.IsNullOrWhiteSpace(dataFolder)) return Path.GetFullPath(dataFolder);
        var isolated = Environment.GetEnvironmentVariable("PLANWHARF_DATA");
        if (!string.IsNullOrWhiteSpace(isolated)) return Path.GetFullPath(isolated.Trim());
        return DefaultDataFolder();
    }

    public ServerHost(string? dataFolder = null) => DataFolder = ResolveDataFolder(dataFolder);

    // The server prints its address on a line of its own once it listens.
    public static string? ReadAddress(string output) => AddressLine.Match(output) is { Success: true } match ? match.Groups[1].Value : null;

    // Same data folder as the desktop app, so projects are shared: %APPDATA%\Planwharf\data, ~/.config/Planwharf/data,
    // ~/Library/Application Support/Planwharf/data. Use one Planwharf at a time.
    // GetFolderPath answers "" when the folder does not exist yet (a new user on Linux has no ~/.config): create it.
    public static string DefaultDataFolder()
    {
        // On a Mac, where the desktop app keeps its data, so both see the same projects.
        if (OperatingSystem.IsMacOS()) return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "Planwharf", "data");
        var root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create);
        if (string.IsNullOrEmpty(root)) root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        return Path.Combine(root, "Planwharf", "data");
    }

    // The app files ship in "app" next to the executable; a development build finds them up the folder tree.
    public static string? FindAppFolder(string start)
    {
        var bundled = Path.Combine(start, "app");
        // A release has no Node files since job 56: its app folder is known by models.json.
        if (File.Exists(Path.Combine(bundled, "planwharf.cjs")) || File.Exists(Path.Combine(bundled, "models.json"))) return bundled;
        for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "planwharf.cjs")) && File.Exists(Path.Combine(dir.FullName, "server.cjs"))) return dir.FullName;
        return null;
    }

    // Node ships in "node" next to the executable; otherwise the one installed on the computer.
    public static string FindNode(string start)
    {
        var name = OperatingSystem.IsWindows() ? "node.exe" : "node";
        foreach (var candidate in new[] { Path.Combine(start, "node", name), Path.Combine(start, "node", "bin", name) })
            if (File.Exists(candidate)) return candidate;
        return name;
    }

    public async Task<string> StartAsync(string version, TimeSpan timeout, CancellationToken cancel = default)
    {
        var baseDir = AppContext.BaseDirectory;
        var app = AppRootOverride ?? FindAppFolder(baseDir) ?? throw new InvalidOperationException(Strings.T("Planwharf\u0027s app files were not found next to the program."));
        Directory.CreateDirectory(DataFolder);
        var plan = Path.Combine(DataFolder, "plan.json");
        // A first start gets the same starter notebook as the other versions.
        var starter = Path.Combine(app, "fixtures", "starter-notebook.json");
        if (!File.Exists(plan) && File.Exists(starter)) File.Copy(starter, plan);

        var info = new ProcessStartInfo(FindNode(baseDir)) { WorkingDirectory = app, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        info.ArgumentList.Add(Path.Combine(app, "planwharf.cjs"));
        info.Environment["PLANWHARF_NO_WINDOW"] = "1";
        info.Environment["PLANWHARF_DESKTOP"] = "1";
        info.Environment["PLANWHARF_DESKTOP_VERSION"] = version;
        info.Environment["PLANWHARF_PLAN"] = plan;

        var found = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var output = new System.Text.StringBuilder();
        log = new StreamWriter(new FileStream(LogFile, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { AutoFlush = true };
        var writer = log;
        process = new Process { StartInfo = info, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => { if (e.Data == null) return; lock (output) { writer.WriteLine(e.Data); output.AppendLine(e.Data); if (ReadAddress(output.ToString()) is { } address) found.TrySetResult(address); } };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (output) writer.WriteLine(e.Data); };
        // A launcher that found an engine already running prints its address and ends: read all it said first.
        process.Exited += (_, _) =>
        {
            try { process?.WaitForExit(); } catch { /* already gone */ }
            lock (output)
            {
                if (ReadAddress(output.ToString()) is { } running) found.TrySetResult(running);
                // An earlier engine still holds this data but does not answer: say what to do, not only where the log is.
                else if (output.ToString().Contains("is not responding", StringComparison.Ordinal))
                    found.TrySetException(new InvalidOperationException(Strings.T("An earlier Planwharf is stuck and still holds your data. Close it: in Task Manager, Details, end node.exe (Planwharf's engine), then open Planwharf again.")));
                else found.TrySetException(new InvalidOperationException(Strings.Format("Planwharf stopped while starting. See {0}.", LogFile)));
            }
        };
        try { process.Start(); }
        catch (Exception error) { throw new InvalidOperationException(Strings.Format("Node.js could not start ({0}). Install Node.js 18 or newer.", error.Message), error); }
        process.BeginOutputReadLine(); process.BeginErrorReadLine();
        var finished = await Task.WhenAny(found.Task, Task.Delay(timeout, cancel));
        if (finished != found.Task) throw new TimeoutException(Strings.Format("Planwharf did not start within {0:0} seconds. See {1}.", timeout.TotalSeconds, LogFile));
        return Address = await found.Task;
    }

    // Quit as the other versions do: the server saves unfinished work, then stops.
    // The log is closed last: Windows keeps an open file locked.
    public async ValueTask DisposeAsync()
    {
        if (process is { HasExited: false })
        {
            try { using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) }; await http.PostAsync(Address + "/api/app/quit", new StringContent("{}", System.Text.Encoding.UTF8, "application/json")); } catch { }
            if (!process.WaitForExit(10000)) try { process.Kill(entireProcessTree: true); process.WaitForExit(5000); } catch { }
        }
        else if (Address != null)
        {
            // Connected to an engine that was already running: it is asked to quit too, so it does not stay behind.
            try { using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) }; await http.PostAsync(Address + "/api/app/quit", new StringContent("{}", System.Text.Encoding.UTF8, "application/json")); } catch { }
        }
        process?.Dispose(); process = null;
        lock (this) { log?.Dispose(); log = null; }
    }
}
