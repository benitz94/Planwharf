namespace Planwharf.Engine;

// The C# engine's start diary (native-csharp.log), written by the app's engine connection. Engine code writes the
// steps that can block: external commands that take long or whose output never closes, and the first ticks.
public static class Diary
{
    public static Action<string>? Write { get; set; }
    public static void Log(string text)
    {
        try { Write?.Invoke(text); } catch { /* the diary never breaks the engine */ }
    }

    // After a program exits, its output closes unless a program it started keeps it open (on Windows a background
    // git or credential helper can). Wait a little for the rest of the output, then go on without it.
    public static readonly TimeSpan OutputGrace = TimeSpan.FromSeconds(3);
    public static bool Settled(string what, params Task[] reads)
    {
        try { if (Task.WaitAll(reads, OutputGrace)) return true; } catch { return true; }
        Log($"{what}: the program exited but its output stayed open; going on without it");
        return false;
    }
}
