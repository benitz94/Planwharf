using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Planwharf.Engine;

public sealed class ServerSettingsException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

public sealed record ServerSettingsData(string ProjectsRoot, bool KeepWorkPlan);

public static partial class ServerSettings
{
    private static ServerSettingsException Fail(int status, string message) => new(status, message);

    [GeneratedRegex(@"[<>:""/\\|?*\x00-\x1f]")]
    private static partial Regex InvalidFolderChars();

    [GeneratedRegex(@"^(con|prn|aux|nul|com[0-9]|lpt[0-9])(?:\.|$)", RegexOptions.IgnoreCase)]
    private static partial Regex ReservedWindowsName();

    public static string SettingsFilePath(string planFile) => $"{planFile}.settings.json";

    public static Task AssertFolderAsync(string? folder)
    {
        if (string.IsNullOrEmpty(folder))
            return Task.CompletedTask;

        if (!Directory.Exists(folder))
            throw Fail(400, "Folder not found.");

        return Task.CompletedTask;
    }

    public static async Task<ServerSettingsData> ReadSettingsAsync(string planFile, CancellationToken ct = default)
    {
        var settingsFile = SettingsFilePath(planFile);
        string raw;
        try
        {
            raw = await File.ReadAllTextAsync(settingsFile, Encoding.UTF8, ct);
        }
        catch (FileNotFoundException)
        {
            return new ServerSettingsData("", false);
        }

        var node = JsonNode.Parse(raw);
        if (node is not JsonObject obj || obj["projectsRoot"] is not JsonValue rootVal || !rootVal.TryGetValue<string>(out var projectsRoot))
            throw new InvalidOperationException(Strings.T("Invalid projects folder settings."));

        var keepWorkPlan = obj["keepWorkPlan"] is JsonValue keepVal && keepVal.TryGetValue<bool>(out var keep) && keep;
        return new ServerSettingsData(projectsRoot, keepWorkPlan);
    }

    public static bool ReadKeepWorkPlan(string planFile)
    {
        try
        {
            var raw = File.ReadAllText(SettingsFilePath(planFile), Encoding.UTF8);
            var node = JsonNode.Parse(raw);
            return node is JsonObject obj
                && obj["keepWorkPlan"] is JsonValue keepVal
                && keepVal.TryGetValue<bool>(out var keep)
                && keep;
        }
        catch
        {
            return false;
        }
    }

    public static async Task<ServerSettingsData> SetProjectsRootAsync(
        string planFile,
        string? value,
        Func<string, JsonNode, CancellationToken, Task> writePlan,
        CancellationToken ct = default)
    {
        if (value is null || value.Length > 500)
            throw Fail(400, "Invalid projects folder.");

        var folder = value.Trim();
        if (folder.Length > 0 && !Path.IsPathFullyQualified(folder))
            throw Fail(400, "Use an absolute projects folder path.");

        await AssertFolderAsync(folder);

        var current = await ReadSettingsAsync(planFile, ct);
        var updatedRoot = folder.Length > 0 ? CanonicalDirectory(folder) : "";
        var updated = new ServerSettingsData(updatedRoot, current.KeepWorkPlan);

        var json = new JsonObject
        {
            ["projectsRoot"] = updated.ProjectsRoot,
            ["keepWorkPlan"] = updated.KeepWorkPlan,
        };
        await writePlan(SettingsFilePath(planFile), json, ct);
        return updated;
    }

    public static async Task<string> CreateProjectFolderAsync(string planFile, string name, CancellationToken ct = default)
    {
        var settings = await ReadSettingsAsync(planFile, ct);
        if (string.IsNullOrEmpty(settings.ProjectsRoot))
            throw Fail(400, "Choose a projects folder first.");

        await AssertFolderAsync(settings.ProjectsRoot);

        var leaf = InvalidFolderChars()
            .Replace(name.Normalize(NormalizationForm.FormKC), "-")
            .Trim();
        if (leaf.Length > 100)
            leaf = leaf[..100];
        leaf = leaf.TrimEnd('.', ' ');

        if (string.IsNullOrEmpty(leaf) || leaf is "." or "..")
            throw Fail(400, "Choose a valid project name.");

        if (ReservedWindowsName().IsMatch(leaf))
            leaf = "Project-" + leaf;

        var resolvedRoot = CanonicalDirectory(settings.ProjectsRoot);
        for (var n = 1; n <= 1000; n++)
        {
            var candidateName = n == 1 ? leaf : $"{leaf}-{n}";
            var folder = Path.Combine(resolvedRoot, candidateName);
            if (Path.GetDirectoryName(folder) != resolvedRoot)
                throw Fail(400, "Invalid project folder.");

            try
            {
                CreateExclusiveDirectory(folder);
                return folder;
            }
            catch (IOException) when (Directory.Exists(folder) || File.Exists(folder))
            {
                // Another caller already claimed this name; try the next suffix.
            }
        }

        throw Fail(409, "Too many folders with this project name.");
    }

    // Node path.resolve strips a trailing separator except on a drive or UNC root.
    static string CanonicalDirectory(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full);
        if (root is not null && full.Equals(root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            return root;
        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    // fs.mkdir is exclusive: a second creator must see EEXIST and pick the next name.
    // Node's fs.mkdir fails when the folder exists. .NET has no exclusive mkdir, and on Linux and macOS a
    // rename onto an existing empty folder replaces it, so two creators could both get the same folder.
    // Creators in this process take turns here; another process cannot use this data folder at the same
    // time (the app-instance lock).
    static readonly object CreateGate = new();
    static void CreateExclusiveDirectory(string folder)
    {
        lock (CreateGate)
        {
            if (Directory.Exists(folder) || File.Exists(folder))
                throw new IOException();
            Directory.CreateDirectory(folder);
        }
    }
}
