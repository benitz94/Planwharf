using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Planwharf.Native.Core;

namespace Planwharf.Native;

public sealed class App : Application
{
    public static string Version => "v" + (typeof(App).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.0.0");

    // The engine that this process actually started. The saved Prefs.Engine is the next-start choice
    // and can differ until the owner restarts.
    public static string ActiveEngine { get; private set; } = EngineChoice.CSharp;

    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        Prefs.Load();
        ApplyLook();
    }

    // The light or dark theme, and the text colour, chosen in Settings.
    public void ApplyLook()
    {
        Palette.Apply(Prefs.Theme != "light", Prefs.Ink, Prefs.Accent);
        RequestedThemeVariant = Palette.Dark ? ThemeVariant.Dark : ThemeVariant.Light;
        Resources["ContentControlThemeFontFamily"] = Look.Type;
        // Planwharf's main colour instead of the system blue for selections and switches.
        var accent = Palette.ColorOf(Palette.Accent);
        Resources["SystemAccentColor"] = Palette.Dark ? Palette.Mix(accent, Avalonia.Media.Colors.Black, 0.35) : accent;
    }

    // A new look: the window is drawn again with it, on the same project and panel, with the same server.
    public static void Restyle(MainWindow old)
    {
        if (Current is App app) app.ApplyLook();
        else Palette.Apply(Prefs.Theme != "light", Prefs.Ink, Prefs.Accent);
        var fresh = old.Rebuilt();
        if (Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.MainWindow = fresh;
        fresh.Show();
        old.Close();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // One connection for the whole process: the C# engine, in this process. Node is no longer
            // shipped (job 56); a start failure stays visible.
            EngineFactory.CSharpConnectionFactory ??= folder => new CSharpEngineConnection(folder);
            IEngineConnection? connection = null;
            var window = new MainWindow(Version);
            desktop.MainWindow = window;
            desktop.ShutdownRequested += async (_, _) =>
            {
                if (connection != null) await connection.DisposeAsync();
                connection = null;
            };
            // Also when the system ends the app (logout, shutdown, a kill signal): the engine must not stay behind.
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                var live = connection;
                connection = null;
                live?.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(15));
            };
            _ = StartAsync(window, started => connection = started);
        }
        base.OnFrameworkInitializationCompleted();
    }

    static async Task StartAsync(MainWindow window, Action<IEngineConnection> remember)
    {
        IEngineConnection? connection = null;
        try
        {
            connection = EngineFactory.Create(EngineFactory.CSharp);
            remember(connection);
            ActiveEngine = EngineChoice.CSharp;
            var starting = connection.StartAsync(Version, TimeSpan.FromSeconds(60));
            // A start that never ends must not leave the window on "Starting Planwharf" with nothing to read.
            if (await Task.WhenAny(starting, Task.Delay(TimeSpan.FromSeconds(90))) != starting)
                window.ShowError(Planwharf.Engine.Strings.T("The engine has not started after 90 seconds. Its diary is native-csharp.log in the Planwharf data folder."));
            await starting;
            window.Connect(new PlanwharfApi(connection));
        }
        catch (Exception error)
        {
            // Show the error; there is no other engine to fall back to.
            window.ShowError(error.Message);
        }
    }
}
