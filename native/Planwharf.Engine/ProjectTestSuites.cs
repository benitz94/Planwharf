using System.Text.RegularExpressions;

namespace Planwharf.Engine;

// The C# and Python tests of a project, next to the JavaScript ones that ProjectChecks finds. Before 23 December 2026
// Planwharf's own run left them out: on Planwharf itself it ran only the retired JavaScript suite.
public static class ProjectTestSuites
{
    // A build and a whole suite take longer than a script. Planwharf's own C# tests need several minutes.
    public const int DotnetTimeoutMs = 20 * 60 * 1000;
    const int MaxDepth = 4, MaxCommandLine = 30_000;

    // NotReady: why this computer cannot run the suite. Such a run says nothing about the work, good or bad.
    public sealed record Suite(ProjectChecks.CheckSpec Spec, int TimeoutMs, IReadOnlyDictionary<string, string> Env, Func<ProjectChecks.CheckResult, string?> NotReady);

    const RegexOptions Plain = RegexOptions.CultureInvariant;
    static readonly Regex OtherPeoplesCode = new(@"(?:^|/)(?:\.[^/]+|node_modules|bin|obj|venv|env|site-packages|vendor|third_party|fixtures|testdata)/", Plain | RegexOptions.IgnoreCase);
    static readonly Regex DotnetTests = new(@"Microsoft\.NET\.Test\.Sdk|MSTest\.Sdk|<IsTestProject>\s*true", Plain | RegexOptions.IgnoreCase);
    static readonly Regex PythonTest = new(@"(?:^|/)(?:test_[^/]*|[^/]*_test)\.py$", Plain);
    static readonly Regex NeedsPytest = new(@"^\s*(?:import|from)\s+pytest\b|^(?:async\s+)?def\s+test_", Plain | RegexOptions.Multiline);
    static readonly Regex UsesUnittest = new(@"^\s*(?:import|from)\s+unittest\b", Plain | RegexOptions.Multiline);
    static readonly Regex PytestSettings = new(@"^\s*\[(?:tool\.pytest|tool:pytest|pytest)\b", Plain | RegexOptions.Multiline);
    static readonly Regex DotnetNotReady = new(@"NETSDK1045|NETSDK1100|NETSDK1147|NU1301|compatible \.NET (?:Core )?SDK was not found|No \.NET SDKs were found|You must install (?:or update )?\.NET|should be via '--project'", Plain | RegexOptions.IgnoreCase);
    static readonly Regex MissingModule = new(@"No module named '?(?<name>\w+)", Plain);
    static readonly Regex NoTestsRan = new(@"^(?:Ran 0 tests|NO TESTS RAN|no tests ran)", Plain | RegexOptions.Multiline);

    static readonly Dictionary<string, string> DotnetEnv = new()
    {
        ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1", ["DOTNET_NOLOGO"] = "1", ["DOTNET_CLI_UI_LANGUAGE"] = "en",
        // Build servers outlive the run and keep its output open.
        ["MSBUILDDISABLENODEREUSE"] = "1", ["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0"
    };
    // Nothing new may appear in the project's folder: it would be shown as work to save.
    static readonly Dictionary<string, string> PythonEnv = new() { ["PYTHONDONTWRITEBYTECODE"] = "1", ["PYTHONIOENCODING"] = "utf-8" };

    // find gives the full path of a program, or null. Tests supply it.
    public static List<Suite> Find(string? folder, Func<string, string?>? find = null)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return [];
        find ??= Program;
        var files = Files(folder);
        var suites = new List<Suite>();
        var projects = files.Where(path => path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase)).Where(path => DotnetTests.IsMatch(Read(folder, path))).ToList();
        if (projects.Count > 0 && find("dotnet") is { } dotnet)
            suites.AddRange(projects.Select(path => new Suite(new(dotnet, ["test", path, "--nologo", "-v", "q", "--logger", "console;verbosity=minimal", "-p:UseSharedCompilation=false"], "dotnet test " + path),
                DotnetTimeoutMs, DotnetEnv, result => result.ExitCode != 0 && DotnetNotReady.Match(result.Output) is { Success: true } said ? said.Value : null)));

        var tests = files.Where(path => PythonTest.IsMatch(path)).ToList();
        if (tests.Count == 0 || Python(folder, find) is not { } python) return suites;
        var texts = tests.ToDictionary(path => path, path => Read(folder, path), StringComparer.Ordinal);
        var settings = files.Contains("pytest.ini", StringComparer.Ordinal) || new[] { "pyproject.toml", "tox.ini", "setup.cfg" }.Any(name => files.Contains(name, StringComparer.Ordinal) && PytestSettings.IsMatch(Read(folder, name)));
        string? NotReady(ProjectChecks.CheckResult result)
        {
            if (result.TimedOut) return null;
            if (result.ExitCode is 5 || NoTestsRan.IsMatch(result.Output)) return "it found no tests";
            if (result.ExitCode == 9009 || result.Output.Contains("Python was not found", StringComparison.Ordinal)) return "Python was not found";
            // A package that is not installed here. A missing module of the project itself is a real failure.
            var missing = result.ExitCode is null or 0 || result.Output.Contains("failures=", StringComparison.Ordinal) || Regex.IsMatch(result.Output, @"^FAILED ", RegexOptions.Multiline) ? null
                : MissingModule.Matches(result.Output).Select(match => match.Groups["name"].Value).FirstOrDefault(name => !files.Any(path => ("/" + path).Contains("/" + name + "/", StringComparison.Ordinal) || ("/" + path).EndsWith("/" + name + ".py", StringComparison.Ordinal)));
            return missing is null ? null : $"the Python package {missing} is not installed";
        }
        if (settings || texts.Values.Any(NeedsPytest.IsMatch))
        {
            // Named one by one, so that copies in folders that git ignores do not run. A project with its own pytest
            // settings says itself what to run.
            var named = settings || tests.Sum(path => path.Length + 3) > MaxCommandLine ? [] : tests.Select(path => "./" + path).ToArray();
            suites.Add(new(new(python, ["-m", "pytest", "-q", "-p", "no:cacheprovider", .. named], "python -m pytest"), ProjectChecks.TimeoutMs, PythonEnv, NotReady));
            return suites;
        }
        // unittest enters only folders that are packages: one run for each folder that it would not reach by itself.
        var folders = tests.Where(path => UsesUnittest.IsMatch(texts[path])).Select(Parent).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        bool Package(string dir) => dir.Length > 0 && files.Contains(dir + "/__init__.py", StringComparer.Ordinal);
        bool Reached(string dir)
        {
            for (var at = dir; Package(at); at = Parent(at)) if (folders.Contains(Parent(at), StringComparer.Ordinal)) return true;
            return false;
        }
        foreach (var dir in folders.Where(dir => !Reached(dir)))
        {
            var start = dir.Length == 0 ? "." : dir;
            var allPackages = dir.Length > 0;
            for (var at = dir; at.Length > 0 && allPackages; at = Parent(at)) allPackages = Package(at);
            var pattern = tests.Any(path => Parent(path) == dir && Path.GetFileName(path).StartsWith("test", StringComparison.Ordinal)) ? "test*.py" : "*_test.py";
            suites.Add(new(new(python, ["-m", "unittest", "discover", "-s", start, "-p", pattern, .. allPackages ? new[] { "-t", "." } : []],
                "python -m unittest discover -s " + start), ProjectChecks.TimeoutMs, PythonEnv, NotReady));
        }
        return suites;
    }

    static string Parent(string path) => path.LastIndexOf('/') is var cut and >= 0 ? path[..cut] : "";

    static string Read(string folder, string path)
    {
        try { return File.ReadAllText(Path.Combine(folder, path)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return ""; }
    }

    // The project's own files, with "/" between folders. Without git, the folders near the top.
    static List<string> Files(string folder)
    {
        var reply = Worktrees.RunGit(new(folder, ["ls-files", "--cached", "--others", "--exclude-standard", "-z"], 10000, 8 * 1024 * 1024));
        var found = new List<string>();
        if (reply.Status == 0) found.AddRange(reply.Stdout.Split('\0').Where(path => path.Length > 0 && File.Exists(Path.Combine(folder, path))));
        else Walk(folder, "", 0);
        return found.Where(path => !OtherPeoplesCode.IsMatch(path)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

        void Walk(string dir, string prefix, int depth)
        {
            if (depth > MaxDepth || found.Count > 20_000) return;
            FileSystemInfo[] entries;
            try { entries = new DirectoryInfo(dir).GetFileSystemInfos(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return; }
            foreach (var entry in entries)
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if ((entry.Attributes & FileAttributes.Directory) == 0) found.Add(prefix + entry.Name);
                else if (!OtherPeoplesCode.IsMatch(entry.Name + "/")) Walk(entry.FullName, prefix + entry.Name + "/", depth + 1);
            }
        }
    }

    // The project's own environment holds its packages.
    static string? Python(string folder, Func<string, string?> find)
    {
        foreach (var name in new[] { ".venv", "venv", "env" })
        {
            var own = OperatingSystem.IsWindows() ? Path.Combine(folder, name, "Scripts", "python.exe") : Path.Combine(folder, name, "bin", "python");
            if (File.Exists(own)) return own;
        }
        return find("python3") ?? find("python");
    }

    static string? Program(string name)
    {
        var file = OperatingSystem.IsWindows() ? name + ".exe" : name;
        if (ProjectChecks.FirstNodeOnPath(Environment.GetEnvironmentVariable("PATH"), file, Path.PathSeparator, Environment.ProcessPath, File.Exists) is { } found) return found;
        if (name != "dotnet") return null;
        // An app opened from the desktop does not always get the terminal's PATH.
        return new[] { Environment.GetEnvironmentVariable("DOTNET_ROOT") ?? "", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet"),
                OperatingSystem.IsWindows() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet") : "/usr/share/dotnet", "/usr/lib/dotnet" }
            .Where(dir => dir.Length > 0).Select(dir => Path.Combine(dir, file)).FirstOrDefault(File.Exists);
    }
}
