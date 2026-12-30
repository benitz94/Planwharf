using System.Text.Json.Nodes;
using Planwharf.Native.Core;
using Planwharf.Engine;

namespace Planwharf.Native;

// The widths of the project list, of the open panel and of the goal column.
sealed record ColumnWidths(double Projects = ColumnWidths.UsualProjects, double Panel = ColumnWidths.UsualPanel, double Goal = ColumnWidths.UsualGoal)
{
    public const double UsualProjects = 260, UsualPanel = 380, UsualGoal = 250;

    public ColumnWidths Kept() => new(Math.Clamp(Projects, 180, 500), Math.Clamp(Panel, 300, 900), Math.Clamp(Goal, 200, 600));
}

// The window's own preferences, kept on this computer: the theme, the text colour, and which
// engine to start next (Node by default, or C# for testing). Stored in native-window.json.
static class Prefs
{
    internal static string File { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create) is { Length: > 0 } root ? root
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"), "Planwharf", "native-window.json");

    public static string Theme { get; private set; } = "dark";
    public static string Ink { get; private set; } = "white";
    public static string Accent { get; private set; } = "purple";
    public static AlertOptions Alerts { get; private set; } = new();
    // How large everything is drawn (1 is the usual size), and the widths the owner gave the columns.
    public static double TextSize { get; private set; } = 1;
    public static ColumnWidths Columns { get; internal set; } = new();
    // "node" or "csharp". Missing, invalid or unreadable values read as Node.
    public static string Engine { get; private set; } = EngineChoice.Node;

    public static void Load()
    {
        // A bad file restores every preference. The app is English only: a saved language is ignored.
        Theme = "dark";
        Ink = "white";
        Accent = "purple";
        Alerts = new();
        TextSize = 1;
        Columns = new();
        Engine = EngineChoice.Node;
        CrewLimits.Current = CrewLimits.Usual;
        try
        {
            var saved = JsonNode.Parse(System.IO.File.ReadAllText(File));
            Alerts = AlertOptions.Read(saved);
            if (saved?["crewLimits"] is JsonValue kept && kept.TryGetValue<string>(out var limits)) CrewLimits.Current = CrewLimits.Read(limits);
            static double? Number(JsonNode? value) => value is JsonValue number && number.TryGetValue<double>(out var read) && double.IsFinite(read) ? read : null;
            TextSize = Math.Clamp(Number(saved?["textSize"]) ?? 1, 0.8, 1.6);
            Columns = new ColumnWidths(Number(saved?["projectsWidth"]) ?? ColumnWidths.UsualProjects, Number(saved?["panelWidth"]) ?? ColumnWidths.UsualPanel,
                Number(saved?["goalWidth"]) ?? ColumnWidths.UsualGoal).Kept();
            if (saved?["theme"]?.GetValue<string>() is "light" or "dark") Theme = saved["theme"]!.GetValue<string>();
            if (saved?["ink"]?.GetValue<string>() is { Length: > 0 } ink) Ink = ink;
            if (saved?["accent"]?.GetValue<string>() is { Length: > 0 } accent) Accent = accent;
            // Files written before the new look (no "look" field) saved green as the old default:
            // they open in the new purple once. Green stays one click away in Settings.
            if (saved?["look"] is null && Accent == "green") Accent = "purple";
            // Missing, invalid or unreadable engine becomes Node, without wiping other prefs.
            string? rawEngine = null;
            try { rawEngine = saved?["engine"] is JsonValue ev && ev.TryGetValue<string>(out var text) ? text : null; }
            catch { rawEngine = null; }
            Engine = EngineChoice.Normalize(rawEngine);
        }
        catch { /* first start, or an unreadable file: the defaults stay */ }
    }

    // Only what is given changes; the rest stays as it was. Returns false when the write did not
    // succeed, so the engine choice can report failure instead of claiming it was saved.
    // Unknown fields already on disk are kept; theme, ink, accent, alerts and engine are written.
    // Theme, ink, accent and alerts still apply in memory when the write fails (until the window
    // closes). The engine preference only updates in memory after a successful write, because a
    // failed engine save must not be announced as saved.
    public static bool Save(string? theme = null, string? ink = null, string? accent = null, AlertOptions? alerts = null, string? engine = null, CrewLimits? limits = null,
        double? textSize = null, ColumnWidths? columns = null)
    {
        if (limits != null) CrewLimits.Current = limits;
        if (alerts != null) Alerts = alerts;
        if (textSize != null) TextSize = Math.Clamp(textSize.Value, 0.8, 1.6);
        if (columns != null) Columns = columns.Kept();
        if (theme != null) Theme = theme == "light" ? "light" : "dark";
        if (ink != null) Ink = ink;
        if (accent != null) Accent = accent;
        var nextEngine = engine != null ? EngineChoice.Normalize(engine) : Engine;
        var temporary = "";
        try
        {
            // A read-only file is a lock: do not replace it. On Windows the attribute already
            // blocks the move; on Linux and macOS it does not, so the check has to be here.
            if (System.IO.File.Exists(File) && (System.IO.File.GetAttributes(File) & FileAttributes.ReadOnly) != 0) return false;
            var directory = Path.GetDirectoryName(File);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            temporary = File + "." + Guid.NewGuid().ToString("N") + ".tmp";
            // Start from any existing object so unknown fields are not dropped.
            JsonObject json;
            try
            {
                json = System.IO.File.Exists(File) && JsonNode.Parse(System.IO.File.ReadAllText(File)) is JsonObject existing
                    ? existing
                    : new JsonObject();
            }
            catch
            {
                json = new JsonObject();
            }
            json["theme"] = Theme;
            json["ink"] = Ink;
            json["accent"] = Accent;
            json["look"] = 2;
            json["alertNotification"] = Alerts.Notification;
            json["alertFlash"] = Alerts.Flash;
            json["alertSound"] = Alerts.Sound;
            json["textSize"] = TextSize;
            json["projectsWidth"] = Columns.Projects;
            json["panelWidth"] = Columns.Panel;
            json["goalWidth"] = Columns.Goal;
            json["engine"] = nextEngine;
            json["crewLimits"] = CrewLimits.Current.ToString();
            System.IO.File.WriteAllText(temporary, json.ToJsonString());
            System.IO.File.Move(temporary, File, overwrite: true);
            Engine = nextEngine;
            return true;
        }
        catch
        {
            // A failed replace must not leave a temp file. Engine stays at the last saved value.
            try { if (temporary.Length > 0) System.IO.File.Delete(temporary); } catch { /* nothing else to recover */ }
            return false;
        }
    }
}
