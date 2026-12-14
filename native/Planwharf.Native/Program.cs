using System.Globalization;
using Avalonia;
using Planwharf.Native.Core;

namespace Planwharf.Native;

static class Program
{
    // An update finishes before any window opens: the new copy replaces the installed folder, then starts it.
    [STAThread]
    public static void Main(string[] args)
    {
        if (FinishUpdate(args) is int code)
        {
            Environment.ExitCode = code;
            return;
        }
        if (RunWorker(args) is int worked)
        {
            Environment.ExitCode = worked;
            return;
        }
        if (CrewStep(Environment.GetEnvironmentVariable(Planwharf.Engine.Runner.CrewStepVariable)) is int refused)
        {
            Environment.ExitCode = refused;
            return;
        }
        // Only one Planwharf on the owner's computer, whoever starts the second one (owner, 14 December 2026:
        // "a second Planwharf must never open"). The lock is held until this process ends.
        instanceLock = SingleInstance(InstanceLockPath(), TimeSpan.FromSeconds(3));
        if (instanceLock is null)
        {
            Console.Error.WriteLine("Planwharf is already open on this computer, so a second one does not open.");
            Environment.ExitCode = 4;
            return;
        }
        try { NativeUpdater.CleanStages(NativeUpdater.InstallFolder); }
        catch (IOException) { /* a stage still in use is removed on the next start */ }
        catch (UnauthorizedAccessException) { }
        // In the background: a slow PowerShell on Windows must not hold the window back.
        _ = Task.Run(AppShortcut.Ensure);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Null when this is a normal start. Otherwise the process only finishes an update and must not open a window.
    public static int? FinishUpdate(string[] args)
    {
        if (args.Length == 0 || args[0] != NativeUpdater.FinishFlag) return null;
        if (args.Length != 3 || string.IsNullOrWhiteSpace(args[1]) || !int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out var pid))
            return 2;
        return NativeUpdater.Finish(args[1], pid);
    }

    // The C# engine starts each model step as this program with "--job-file <file>" (Runner.SpawnWorker). That
    // process runs the step and must not open a window: it used to open a second Planwharf that refused the data
    // folder, and the step never ran (owner, 5 December 2026). Null when this is not a step.
    public static int? RunWorker(string[] args, TextWriter? output = null, TextWriter? errors = null)
    {
        if (args.Length == 0 || args[0] != "--job-file") return null;
        // Runner.Run reads the arguments after the program and script names, as runner.cjs does from process.argv.
        try { return Planwharf.Engine.Runner.Run(["planwharf", "runner", .. args], output, errors); }
        catch (Exception error)
        {
            (errors ?? Console.Error).WriteLine(error.Message);
            return 1;
        }
    }

    // A crew step that starts the app (to check a screen) gets a reason and no window: the owner saw an empty
    // Planwharf open on their screen while the crew worked (13 December 2026). Screens are checked with the headless
    // screenshot tests. Null when this is not a crew step.
    public static int? CrewStep(string? value, TextWriter? errors = null)
    {
        if (value != "1") return null;
        (errors ?? Console.Error).WriteLine("Planwharf was started from a crew step, so it does not open a window on the owner's screen. Check screens with the headless screenshot tests instead.");
        return 3;
    }

    static FileStream? instanceLock;

    public static string InstanceLockPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "Planwharf", "app.lock");

    // The open lock file when this is the only Planwharf; null when another one holds it. A short wait lets a
    // Planwharf that is closing (an update restart) let go first.
    public static FileStream? SingleInstance(string path, TimeSpan wait)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var deadline = DateTime.UtcNow + wait;
        while (true)
        {
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (DateTime.UtcNow < deadline) { Thread.Sleep(200); }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
}
