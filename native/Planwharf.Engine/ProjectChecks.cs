// Port of engine/project-checks.cjs.
using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Planwharf.Engine;

// Planwharf runs the project's own tests before the lead judges a finished MegaTask, so the
// verdict rests on a fresh run instead of a worker's claim, and the lead spends no time or
// tokens running them. Only a recognised test entry point is run; nothing is guessed.
public static class ProjectChecks
{
    public const int TimeoutMs = 10 * 60 * 1000;
    const int MaxDepth = 4, ReaderTail = 400_000, ResultTail = 3_000;

    // Node's readdir order is unspecified. Ordinal names keep the 200-file stop the same on every disk.
    static readonly Regex TestFile = new(
        @"(^|[\\/])(test|tests|__tests__)[\\/].+\.(c?js|mjs)$|\.(test|spec)\.(c?js|mjs)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex NoTestSpecified = new("no test specified", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public sealed record CheckSpec(string Command, string[] Args, string Label);
    public sealed record CheckResult(string Label, int? ExitCode, bool TimedOut, double Seconds, string Output)
    {
        // Each suite of a run that had more than one. Empty: this result is the only run.
        public IReadOnlyList<CheckResult> Runs { get; init; } = [];
        // Suites that this computer could not run, each with its reason. They count neither as passed nor as failed.
        public IReadOnlyList<string> NotRun { get; init; } = [];
    }

    // Returns full paths. Walks no deeper than 4 and does not enter a directory once more than 200 files are already found.
    public static string[] TestFiles(string folder)
    {
        var found = new List<string>();
        Walk(folder, 0);
        return found.ToArray();

        void Walk(string dir, int depth)
        {
            if (depth > MaxDepth || found.Count > 200) return;
            FileSystemInfo[] entries;
            try { entries = new DirectoryInfo(dir).GetFileSystemInfos(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return; }
            Array.Sort(entries, static (a, b) => string.CompareOrdinal(a.Name, b.Name));
            foreach (var entry in entries)
            {
                if (entry.Name.StartsWith('.') || entry.Name == "node_modules") continue;
                var full = Path.Combine(dir, entry.Name);
                var directory = (entry.Attributes & FileAttributes.Directory) != 0 && (entry.Attributes & FileAttributes.ReparsePoint) == 0;
                if (directory) Walk(full, depth + 1);
                else if (TestFile.IsMatch(Path.GetRelativePath(folder, full))) found.Add(full);
            }
        }
    }

    // Returns the command, argument list, and label, or null when the project has no recognised tests.
    public static CheckSpec? TestCommand(string? folder)
    {
        if (string.IsNullOrEmpty(folder)) return null;
        if (TestScript(folder) is not null)
            return OperatingSystem.IsWindows()
                ? new CheckSpec(WindowsShell(), ["/d", "/s", "/c", "npm test"], "npm test")
                : new CheckSpec("npm", ["test"], "npm test");
        return TestFiles(folder).Length > 0
            ? new CheckSpec(NodeProgram(), ["--test", .. OwnNodeTests(folder)], "node --test")
            : null;
    }

    // The "test" script of the folder's own package.json, or null when it has none that tests something.
    internal static string? TestScript(string folder)
    {
        try
        {
            var text = Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(folder, "package.json")));
            // Node keeps a leading BOM and JSON.parse rejects it. System.Text.Json would skip it.
            if (text.Length > 0 && text[0] == '\uFEFF') throw new System.Text.Json.JsonException("BOM");
            if (JsonNode.Parse(text) is JsonObject package
                && package["scripts"] is JsonObject scripts
                && scripts["test"] is JsonValue test
                && test.TryGetValue<string>(out var script)
                && script.Trim().Length > 0
                && !NoTestSpecified.IsMatch(script))
                return script;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Text.Json.JsonException)
        {
            // No usable package script.
        }
        return null;
    }

    // What `node --test` looks for by itself. Newer versions also take TypeScript.
    static readonly Regex NodeTest = new(@"(?:^|/)(?:test/(?:.+/)?[^/]+|(?:[^/]+[.\-_])?test|test-[^/]+)\.[cm]?(?<kind>[jt])s$", RegexOptions.CultureInvariant);

    // Alone, `node --test` also runs the tests inside folders that git ignores. The crew's logs held whole old copies of
    // Planwharf: their tests failed, so finished work never passed and the crew went round (owner, 23 December 2026).
    // The project's own test files are then named one by one. Empty: node looks for them, as before.
    static string[] OwnNodeTests(string folder)
    {
        if (ProjectPrerequisites.IgnoredByGit(folder)?.Any(path => Path.GetFileName(path) != "node_modules") != true) return [];
        var reply = Worktrees.RunGit(new(folder, ["ls-files", "--cached", "--others", "--exclude-standard", "-z"], 10000, 8 * 1024 * 1024));
        if (reply.Status != 0) return [];
        var found = reply.Stdout.Split('\0').Distinct(StringComparer.Ordinal).Where(path => !("/" + path).Contains("/node_modules/", StringComparison.Ordinal))
            .Select(path => (Path: path, Match: NodeTest.Match(path))).Where(item => item.Match.Success && File.Exists(Path.Combine(folder, item.Path))).ToArray();
        // Only node knows if it can run TypeScript, and Windows takes no more than 32767 characters.
        return found.Any(item => item.Match.Groups["kind"].Value == "t") || found.Sum(item => item.Path.Length + 3) > 30000 ? []
            : found.Select(item => "./" + item.Path).Order(StringComparer.Ordinal).ToArray();
    }

    // JavaScript uses process.execPath, which is node. This process is Planwharf, so the same choice
    // (Environment.ProcessPath) starts a second copy. The single-instance lock waits about 3 seconds,
    // exits 4, and the JavaScript suite never runs. A bundled node beside the program wins, then node on PATH.
    public static string NodeFileName() => OperatingSystem.IsWindows() ? "node.exe" : "node";

    public static string NodeProgram()
    {
        var name = NodeFileName();
        var self = Environment.ProcessPath;
        var starts = new List<string>(2);
        AddStart(starts, AppContext.BaseDirectory);
        if (!string.IsNullOrEmpty(self)) AddStart(starts, Path.GetDirectoryName(self));
        var separator = OperatingSystem.IsWindows() ? ';' : ':';
        return ResolveNodeProgram(self, starts, File.Exists, FirstNodeOnPath(Environment.GetEnvironmentVariable("PATH"), name, separator, self, File.Exists), name);
    }

    // A path that is this program is never returned, even when it is the only file named node.
    public static string ResolveNodeProgram(string? selfPath, IEnumerable<string>? startDirectories, Func<string, bool> exists, string? pathNode, string nodeFileName)
    {
        foreach (var start in startDirectories ?? Array.Empty<string>())
        {
            if (string.IsNullOrEmpty(start)) continue;
            foreach (var relative in new[] { Path.Combine("node", nodeFileName), Path.Combine("node", "bin", nodeFileName) })
            {
                string candidate;
                try { candidate = Path.Combine(start, relative); }
                catch (ArgumentException) { continue; }
                if (IsUsableNode(candidate, selfPath, exists, nodeFileName)) return AbsoluteProgram(candidate);
            }
        }
        if (pathNode is not null && IsUsableNode(pathNode, selfPath, exists, nodeFileName)) return AbsoluteProgram(pathNode);
        return nodeFileName;
    }

    static void AddStart(List<string> starts, string? dir)
    {
        if (string.IsNullOrEmpty(dir)) return;
        if (starts.Exists(existing => SamePath(existing, dir))) return;
        starts.Add(dir);
    }

    // Quoted PATH entries are unwrapped. A missing file, this program, or a failed existence check is skipped.
    public static string? FirstNodeOnPath(string? pathEnv, string nodeFileName, char separator, string? selfPath, Func<string, bool> exists)
    {
        foreach (var dir in (pathEnv ?? "").Split(separator, StringSplitOptions.RemoveEmptyEntries))
        {
            var directory = dir.Trim().Trim('"');
            if (directory.Length == 0) continue;
            string candidate;
            try { candidate = Path.Combine(directory, nodeFileName); }
            catch (ArgumentException) { continue; }
            if (IsUsableNode(candidate, selfPath, exists, nodeFileName)) return AbsoluteProgram(candidate);
        }
        return null;
    }

    static bool IsUsableNode(string candidate, string? selfPath, Func<string, bool> exists, string nodeFileName)
    {
        string name;
        try { name = Path.GetFileName(candidate); }
        catch (ArgumentException) { return false; }
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!name.Equals(nodeFileName, comparison)) return false;
        if (SamePath(candidate, selfPath)) return false;
        try { return exists(candidate); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    // A relative PATH entry is resolved from this process, not from the project folder the child runs in.
    // The bare file name is left as-is so the system can still search PATH.
    static string AbsoluteProgram(string candidate)
    {
        try { return Normalize(candidate); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return candidate; }
    }

    static string Normalize(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root) || full.Length <= root.Length) return full;
        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    // A link to this program is this program. A link to the real node binary is not.
    static bool SamePath(string candidate, string? selfPath)
    {
        if (string.IsNullOrEmpty(selfPath)) return false;
        try
        {
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (PathsEqual(candidate, selfPath, comparison)) return true;
            var candidateTarget = FinalTarget(candidate);
            if (candidateTarget is not null && PathsEqual(candidateTarget, selfPath, comparison)) return true;
            var selfTarget = FinalTarget(selfPath);
            return selfTarget is not null && (PathsEqual(candidate, selfTarget, comparison)
                || (candidateTarget is not null && PathsEqual(candidateTarget, selfTarget, comparison)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    static bool PathsEqual(string left, string right, StringComparison comparison)
        => string.Equals(Normalize(left), Normalize(right), comparison);

    static string? FinalTarget(string path)
    {
        var info = File.ResolveLinkTarget(path, returnFinalTarget: true);
        return info?.FullName;
    }

    // An empty ComSpec is missing. A shell path with spaces is kept and is not a joined command line.
    internal static string WindowsShell()
    {
        var comSpec = Environment.GetEnvironmentVariable("ComSpec");
        return string.IsNullOrEmpty(comSpec) ? "cmd.exe" : comSpec;
    }

    // `node --test` reports a failure where it happened, often long before the end: with the end alone nobody could tell
    // which test failed. The first failures then come before a shorter end.
    public static string FailureTail(string? text)
    {
        var whole = Tail(text);
        var lines = (text ?? "").Split('\n');
        var failed = Enumerable.Range(0, lines.Length).Where(at => NotOk.IsMatch(lines[at])).Take(3).ToList();
        if (failed.Count == 0 || failed.All(at => whole.Contains(lines[at], StringComparison.Ordinal))) return whole;
        var room = ResultTail * 2 / 3 / failed.Count;
        // What the test wrote stands above its line, and the reason below it.
        var parts = failed.Select(at => Tail(string.Join('\n', lines[Math.Max(0, at - 14)..at]), room / 2) + "\n"
            + string.Join('\n', lines[at..Math.Min(lines.Length, at + 14)]) is var part && part.Length > room ? part[..room] + "..." : part);
        return string.Join("\n", parts) + "\n" + Tail(text, ResultTail / 3 - 100);
    }

    static readonly Regex NotOk = new(@"^\s*not ok \d+(?!.*# (?:TODO|SKIP))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // The reader keeps 400000 characters and the result keeps 3000. A cut value starts with "...".
    public static string Tail(string? text, int chars = ResultTail)
    {
        var value = string.IsNullOrEmpty(text) ? "" : text;
        return value.Length > chars ? "..." + value[^(chars)..] : value;
    }

    public sealed class CheckOptions
    {
        public IReadOnlyDictionary<string, string>? Env { get; init; }
        public int? TimeoutMs { get; init; }
        // Milliseconds, the same clock as Date.now. Tests pass a fixed clock. The default reads the system clock.
        public Func<long>? Now { get; init; }
        // Finds dotnet and python. Tests supply it.
        public Func<string, string?>? FindProgram { get; init; }
        // How many suites run side by side. By default as many as the processor carries: one for each four threads, at most four.
        public int? AtOnce { get; init; }
        // Told when a suite begins (no result yet) and when it ends.
        public Action<string, CheckResult?>? Heard { get; init; }
    }

    public sealed class CheckRequest
    {
        public required string Command { get; init; }
        public required string[] Args { get; init; }
        public required string WorkingDirectory { get; init; }
        public required IReadOnlyDictionary<string, string> Environment { get; init; }
        public required int TimeoutMs { get; init; }
    }

    // The starter owns the child. Tests supply one and do not launch npm. Output, Close, and Error are already set.
    public sealed class CheckEvents
    {
        public Action<string> Output { get; set; } = static _ => { };
        public Action<int?> Close { get; set; } = static _ => { };
        public Action<string> Error { get; set; } = static _ => { };
        public Action Kill { get; set; } = static () => { };
    }

    public delegate void CheckStarter(CheckRequest request, CheckEvents events);

    public static bool HasTests(string? folder) => TestCommand(folder) is not null || ProjectTestSuites.Find(folder).Count > 0;

    // Runs every suite of the project and puts the results together: passed when all passed.
    // Null when no tests are found, or when this computer can run none of them.
    public static async Task<CheckResult?> RunChecks(string? folder, CheckOptions? options = null, CheckStarter? starter = null)
    {
        if (string.IsNullOrEmpty(folder)) return null;
        var runs = new List<CheckResult>();
        var notRun = new List<string>();
        var unsteady = new List<string>();
        var suites = ProjectTestSuites.Find(folder, options?.FindProgram);
        var jobs = new List<(ProjectTestSuites.Suite? Suite, CheckSpec Spec, int TimeoutMs, string At, CheckOptions? How)>();
        // Test files that all belong to inner packages run there, with the script and the settings of each package.
        var inner = suites.Where(suite => suite.Dir.Length > 0).Select(suite => Path.GetFullPath(Path.Combine(folder, suite.Dir)) + Path.DirectorySeparatorChar).ToList();
        if (TestCommand(folder) is { } script && (inner.Count == 0 || TestScript(folder) is not null ||
            !TestFiles(folder).All(path => inner.Any(dir => Path.GetFullPath(path).StartsWith(dir, StringComparison.Ordinal)))))
            jobs.Add((null, script, TimeoutMs, folder, options));
        foreach (var suite in suites)
        {
            var env = new Dictionary<string, string>(suite.Env);
            foreach (var pair in options?.Env ?? new Dictionary<string, string>()) env[pair.Key] = pair.Value;
            jobs.Add((suite, suite.Spec, suite.TimeoutMs, suite.Dir.Length == 0 ? folder : Path.GetFullPath(Path.Combine(folder, suite.Dir)),
                new CheckOptions { Env = env, TimeoutMs = options?.TimeoutMs, Now = options?.Now }));
        }

        // The suites run side by side: one after another, those of Planwharf took more than four minutes (owner, 1 January 2027).
        var atOnce = Math.Min(jobs.Count, options?.AtOnce ?? Math.Clamp(Environment.ProcessorCount / 4, 1, 4));
        using var places = new SemaphoreSlim(Math.Max(1, atOnce));
        async Task<CheckResult> Place(CheckSpec spec, int timeoutMs, string at, CheckOptions? how, bool tell = true)
        {
            await places.WaitAsync().ConfigureAwait(false);
            try
            {
                if (tell) options?.Heard?.Invoke(spec.Label, null);
                var result = await RunOne(spec, timeoutMs, at, how, starter).ConfigureAwait(false);
                if (tell) options?.Heard?.Invoke(spec.Label, result);
                return result;
            }
            finally { places.Release(); }
        }
        // Two builds at the same time would write the same files: the C# projects are built one by one, and only then tested.
        var builds = jobs.Where(job => job.Suite?.Build is not null).ToList();
        async Task<HashSet<string>> BuildAll()
        {
            var built = new HashSet<string>(StringComparer.Ordinal);
            foreach (var job in builds)
                if (await Place(job.Suite!.Build!, job.TimeoutMs, job.At, job.How, tell: false).ConfigureAwait(false) is { TimedOut: false, ExitCode: 0 }) built.Add(job.Spec.Label);
            return built;
        }
        var building = atOnce > 1 && builds.Count > 1 ? BuildAll() : null;
        var first = await Task.WhenAll(jobs.Select(async job =>
        {
            if (building is null || job.Suite?.Build is null) return await Place(job.Spec, job.TimeoutMs, job.At, job.How).ConfigureAwait(false);
            // One that does not build runs alone below, and says why.
            return (await building.ConfigureAwait(false)).Contains(job.Spec.Label)
                ? await Place(job.Spec with { Args = [.. job.Spec.Args, "--no-build"] }, job.TimeoutMs, job.At, job.How).ConfigureAwait(false) : null;
        })).ConfigureAwait(false);

        for (var index = 0; index < jobs.Count; index++)
        {
            var (suite, spec, timeoutMs, at, how) = jobs[index];
            var result = first[index] ?? await Place(spec, timeoutMs, at, how).ConfigureAwait(false);
            // Among thousands of tests one can fail by chance on a busy computer, and that would send finished work back.
            // A suite that ran and failed runs once more, alone; it is said when only the second run passed.
            // One that had company may also have been too slow because of it.
            var company = atOnce > 1 && first[index] is not null;
            if (result.ExitCode != 0 && suite?.NotReady(result) is null && (result.TimedOut ? company : result.ExitCode > 0 && (suite is not null || company)))
            {
                var again = await Place(spec, timeoutMs, at, how).ConfigureAwait(false);
                if (again is { TimedOut: false, ExitCode: 0 }) unsteady.Add($"{result.Label} {(result.TimedOut ? "took too long" : "failed")} the first time and passed the second. The first run ended with:\n{Tail(result.Output, ResultTail / 3)}");
                result = again with { Seconds = Math.Round(result.Seconds + again.Seconds, 1) };
            }
            if (suite?.NotReady(result) is { } reason) notRun.Add($"{result.Label} ({reason})");
            else runs.Add(result);
        }
        if (runs.Count == 0) return null;
        var skipped = notRun.Count == 0 ? "" : "\nNot run on this computer, so not confirmed: " + string.Join("; ", notRun) + ".";
        skipped += string.Concat(unsteady.Select(text => "\n" + text));
        if (runs.Count == 1) return runs[0] with { Output = runs[0].Output + skipped, NotRun = notRun };
        var bad = runs.Where(run => run.ExitCode != 0 || run.TimedOut).ToList();
        // What failed comes last, where a cut leaves it.
        var output = string.Join("\n", runs.Except(bad).Select(run => run.Label + ": passed")
            .Concat(bad.Select(run => $"== {run.Label}: {(run.TimedOut ? "timed out" : run.ExitCode is { } code ? "exit " + code : "did not start")}\n{Tail(run.Output, ResultTail * 3 / Math.Max(3, bad.Count))}")));
        return new CheckResult(string.Join(" + ", runs.Select(run => run.Label)), bad.Count > 0 ? bad[0].ExitCode : 0, bad.Any(run => run.TimedOut),
            Math.Round(runs.Sum(run => run.Seconds), 1), output + skipped) { Runs = runs, NotRun = notRun };
    }

    static Task<CheckResult> RunOne(CheckSpec spec, int usualTimeoutMs, string folder, CheckOptions? options, CheckStarter? starter)
    {
        starter ??= DefaultStarter;
        var now = options?.Now ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        var started = now();
        var timeoutMs = options?.TimeoutMs ?? usualTimeoutMs;
        if (timeoutMs < 0) timeoutMs = 0;
        var environment = ChildEnvironment(options?.Env);
        var request = new CheckRequest
        {
            Command = spec.Command,
            Args = spec.Args,
            WorkingDirectory = folder,
            Environment = environment,
            TimeoutMs = timeoutMs
        };
        var gate = new object();
        var output = "";
        var timedOut = false;
        var done = false;
        var cancel = new CancellationTokenSource();
        var completion = new TaskCompletionSource<CheckResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var events = new CheckEvents();

        void Add(string chunk)
        {
            lock (gate) output = Tail(output + chunk, ReaderTail);
        }
        void Finish(int? exitCode)
        {
            string snapshot;
            bool timed;
            lock (gate)
            {
                if (done) return;
                done = true;
                snapshot = exitCode == 0 ? Tail(output) : FailureTail(output);
                timed = timedOut;
            }
            try { cancel.Cancel(); } catch (ObjectDisposedException) { }
            var seconds = Math.Floor((now() - started) / 100.0 + 0.5) / 10.0;
            completion.TrySetResult(new CheckResult(spec.Label, exitCode, timed, seconds, snapshot));
        }

        events.Output = Add;
        events.Close = Finish;
        events.Error = message => { Add("\n" + message); Finish(null); };
        starter(request, events);
        var arm = false;
        lock (gate) arm = !done;
        if (arm)
        {
            _ = Task.Run(async () =>
            {
                try { await Task.Delay(timeoutMs, cancel.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                OnTimeout();
            });
        }
        return completion.Task;

        void OnTimeout()
        {
            Action kill;
            lock (gate)
            {
                if (done) return;
                timedOut = true;
                kill = events.Kill;
            }
            try { kill(); }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception or IOException) { }
        }
    }

    // A parent test runner's context would turn the child run into its subtest, which exits 0.
    static Dictionary<string, string> ChildEnvironment(IReadOnlyDictionary<string, string>? overlay)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var env = new Dictionary<string, string>(comparer);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string key) env[key] = entry.Value as string ?? "";
        }
        if (overlay is not null)
        {
            foreach (var pair in overlay) env[pair.Key] = pair.Value;
        }
        env["CI"] = "1";
        env.Remove("NODE_TEST_CONTEXT");
        return env;
    }

    static void DefaultStarter(CheckRequest request, CheckEvents events)
    {
        var process = new Process();
        process.StartInfo.FileName = request.Command;
        process.StartInfo.WorkingDirectory = request.WorkingDirectory;
        process.StartInfo.UseShellExecute = false;
        process.StartInfo.CreateNoWindow = true;
        process.StartInfo.RedirectStandardInput = true;
        process.StartInfo.StandardInputEncoding = new System.Text.UTF8Encoding(false);
        process.StartInfo.RedirectStandardOutput = true;
        process.StartInfo.RedirectStandardError = true;
        process.StartInfo.Environment.Clear();
        foreach (var pair in request.Environment) process.StartInfo.Environment[pair.Key] = pair.Value;
        foreach (var arg in request.Args) process.StartInfo.ArgumentList.Add(arg);
        process.EnableRaisingEvents = true;
        try
        {
            CrewMemory.Limit(process.StartInfo);
            if (!process.Start()) throw Error("spawn failed");
        }
        catch (Exception error) when (error is Win32Exception or IOException or InvalidOperationException)
        {
            events.Error(error.Message);
            process.Dispose();
            return;
        }
        CrewMemory.Watch(process, stop => events.Output("\nPlanwharf stopped it: " + stop.Said + ".\n"), whole: true);
        try { process.StandardInput.Close(); } catch (Exception error) when (error is IOException or InvalidOperationException) { }
        var stdout = Pump(process.StandardOutput.BaseStream, events.Output);
        var stderr = Pump(process.StandardError.BaseStream, events.Output);
        var closed = 0;
        void OnExit(object? sender, EventArgs args)
        {
            if (Interlocked.Exchange(ref closed, 1) != 0) return;
            // A program that the tests left running keeps the output open: the exit code is known, so it does not wait for it.
            try { Task.WaitAll([stdout, stderr], 10_000); } catch (Exception error) when (error is AggregateException or ObjectDisposedException) { }
            try { events.Close(process.ExitCode); }
            finally { process.Dispose(); }
        }
        events.Kill = () => KillChild(process);
        process.Exited += OnExit;
        // Exited can fire before the handler is attached when the child is already gone.
        if (process.HasExited) OnExit(null, EventArgs.Empty);
    }

    static async Task Pump(Stream stream, Action<string> onOutput)
    {
        var buffer = new byte[8192];
        try
        {
            while (true)
            {
                var read = await stream.ReadAsync(buffer).ConfigureAwait(false);
                if (read == 0) return;
                onOutput(Encoding.UTF8.GetString(buffer, 0, read));
            }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The pipe closed because the child exited or was killed.
        }
    }

    // The child and everything it started: `dotnet test` works in programs of its own. A failed kill is a race with exit.
    static void KillChild(Process process)
    {
        try
        {
            if (process.HasExited) return;
            if (!OperatingSystem.IsWindows())
            {
                process.Kill(entireProcessTree: true);
                return;
            }
            var info = new ProcessStartInfo("taskkill")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            info.ArgumentList.Add("/PID");
            info.ArgumentList.Add(process.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            info.ArgumentList.Add("/T");
            info.ArgumentList.Add("/F");
            using var killer = Process.Start(info);
            if (killer is null) return;
            var discardOut = killer.StandardOutput.ReadToEndAsync();
            var discardErr = killer.StandardError.ReadToEndAsync();
            killer.WaitForExit();
            Task.WaitAll(discardOut, discardErr);
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or IOException or AggregateException)
        {
            // The child already exited, or taskkill could not run.
        }
    }

    static InvalidOperationException Error(string message) => new(message);
}
