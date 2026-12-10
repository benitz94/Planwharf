using System.Diagnostics;

namespace Planwharf.Native.Core;

// Planwharf puts itself in the system's app list on every normal start, so the owner opens it like any other app
// instead of from the folder it was unzipped to (owner, 10 December 2026). The entry points at the program where it
// runs now: an update replaces the same folder, and a moved folder is picked up on the next start.
// Linux: an entry in ~/.local/share/applications. Windows: a Start menu shortcut. macOS: not yet (it needs a .app).
public static class AppShortcut
{
    public static void Ensure()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe) || !Path.GetFileNameWithoutExtension(exe).Equals("Planwharf", StringComparison.OrdinalIgnoreCase)) return;
            if (OperatingSystem.IsLinux()) EnsureLinux(LinuxDataHome(), exe, NativeUpdater.InstallFolder);
            else if (OperatingSystem.IsWindows()) EnsureWindows(exe);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // The app works without its entry; it is tried again on the next start.
        }
    }

    public static string LinuxDataHome()
    {
        var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        return !string.IsNullOrWhiteSpace(xdg) && Path.IsPathRooted(xdg)
            ? xdg
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
    }

    // Writes the app entry and its icon. Returns true when something was written.
    public static bool EnsureLinux(string dataHome, string exe, string appFolder)
    {
        var wrote = false;
        var iconSource = Path.Combine(appFolder, "app", "icon.svg");
        var icon = "planwharf";
        if (File.Exists(iconSource))
        {
            var iconTarget = Path.Combine(dataHome, "icons", "hicolor", "scalable", "apps", "planwharf.svg");
            if (!File.Exists(iconTarget) || !File.ReadAllBytes(iconTarget).AsSpan().SequenceEqual(File.ReadAllBytes(iconSource)))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(iconTarget)!);
                File.Copy(iconSource, iconTarget, true);
                wrote = true;
            }
            icon = iconTarget;
        }
        var entry = Path.Combine(dataHome, "applications", "planwharf.desktop");
        var text = LinuxEntry(exe, icon);
        if (!File.Exists(entry) || File.ReadAllText(entry) != text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(entry)!);
            var temp = entry + ".tmp";
            File.WriteAllText(temp, text);
            File.Move(temp, entry, true);
            wrote = true;
        }
        return wrote;
    }

    public static string LinuxEntry(string exe, string icon) =>
        "[Desktop Entry]\n" +
        "Type=Application\n" +
        "Name=Planwharf\n" +
        "Comment=A crew of AI models builds what you ask\n" +
        "Exec=" + DesktopQuote(exe) + "\n" +
        "Icon=" + icon + "\n" +
        "Terminal=false\n" +
        "Categories=Development;\n" +
        "StartupWMClass=Planwharf\n";

    // The Exec key's quoting rules: a path with spaces or special characters goes in double quotes, with ", `, $
    // and \ escaped by a backslash.
    public static string DesktopQuote(string path)
    {
        if (path.All(c => char.IsLetterOrDigit(c) || "/._-+".Contains(c))) return path;
        var escaped = path.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("`", "\\`").Replace("$", "\\$");
        return "\"" + escaped.Replace("%", "%%") + "\"";
    }

    static void EnsureWindows(string exe)
    {
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        if (string.IsNullOrEmpty(programs)) return;
        var link = Path.Combine(programs, "Planwharf.lnk");
        // The shortcut's target is remembered beside the program: a new folder makes a new shortcut.
        var marker = Path.Combine(Path.GetDirectoryName(exe)!, ".planwharf-shortcut");
        if (File.Exists(link) && File.Exists(marker) && File.ReadAllText(marker) == exe + "\n" + link) return;
        static string Ps(string value) => "'" + value.Replace("'", "''") + "'";
        var script = "$s=(New-Object -ComObject WScript.Shell).CreateShortcut(" + Ps(link) + ");" +
                     "$s.TargetPath=" + Ps(exe) + ";$s.WorkingDirectory=" + Ps(Path.GetDirectoryName(exe)!) + ";" +
                     "$s.IconLocation=" + Ps(exe + ",0") + ";$s.Save()";
        var psi = new ProcessStartInfo("powershell.exe") { CreateNoWindow = true, UseShellExecute = false };
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-Command", script }) psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi);
        if (process is null || !process.WaitForExit(15000) || process.ExitCode != 0 || !File.Exists(link)) return;
        File.WriteAllText(marker, exe + "\n" + link);
    }
}
