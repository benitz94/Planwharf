using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public sealed class AppShortcutTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "pw-shortcut-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    [Fact]
    public void Linux_start_adds_Planwharf_to_the_app_list_with_its_icon_and_follows_a_moved_folder()
    {
        var data = Path.Combine(_root, "share");
        var app = Path.Combine(_root, "Scaricati", "Planwharf-native-linux-x64-v1");
        Directory.CreateDirectory(Path.Combine(app, "app"));
        File.WriteAllText(Path.Combine(app, "app", "icon.svg"), "<svg/>");
        var exe = Path.Combine(app, "Planwharf");

        Assert.True(AppShortcut.EnsureLinux(data, exe, app));
        var entry = File.ReadAllText(Path.Combine(data, "applications", "planwharf.desktop"));
        Assert.Contains("Name=Planwharf\n", entry);
        Assert.Contains("Exec=" + AppShortcut.DesktopQuote(exe) + "\n", entry);
        Assert.Contains("Icon=" + Path.Combine(data, "icons", "hicolor", "scalable", "apps", "planwharf.svg") + "\n", entry);
        Assert.Equal("<svg/>", File.ReadAllText(Path.Combine(data, "icons", "hicolor", "scalable", "apps", "planwharf.svg")));

        // A second start with nothing changed writes nothing.
        Assert.False(AppShortcut.EnsureLinux(data, exe, app));

        // The folder moved: the entry follows it.
        var moved = Path.Combine(_root, "apps", "Planwharf");
        Directory.CreateDirectory(Path.Combine(moved, "app"));
        File.WriteAllText(Path.Combine(moved, "app", "icon.svg"), "<svg/>");
        Assert.True(AppShortcut.EnsureLinux(data, Path.Combine(moved, "Planwharf"), moved));
        Assert.Contains("Exec=" + AppShortcut.DesktopQuote(Path.Combine(moved, "Planwharf")) + "\n", File.ReadAllText(Path.Combine(data, "applications", "planwharf.desktop")));
    }

    [Fact]
    public void A_path_with_spaces_is_quoted_for_the_app_entry()
    {
        Assert.Equal("/home/b/Planwharf/Planwharf", AppShortcut.DesktopQuote("/home/b/Planwharf/Planwharf"));
        Assert.Equal("\"/home/b/My Apps/Planwharf\"", AppShortcut.DesktopQuote("/home/b/My Apps/Planwharf"));
        Assert.Equal("\"/home/b/a\\$b \\\"c\\\"/100%%/Planwharf\"", AppShortcut.DesktopQuote("/home/b/a$b \"c\"/100%/Planwharf"));
    }
}
