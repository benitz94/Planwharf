// Native prerequisite version probes; no project scripts or installers are executed.
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Planwharf.Engine;

public sealed record PrerequisiteProbeRequest(string Executable, IReadOnlyList<string> Args,
    string WorkingDirectory, int TimeoutMs = 5000, int MaxOutputBytes = 32768)
{
    public IReadOnlyDictionary<string, string>? Environment { get; init; }
}
public sealed record PrerequisiteProbeOutcome(int? ExitCode, bool TimedOut, bool OutputTruncated,
    string Stdout, string Stderr, string? Error = null);
public delegate Task<PrerequisiteProbeOutcome> ProbeRunner(PrerequisiteProbeRequest request, CancellationToken ct);
public sealed record PrerequisiteExecutable(string Executable, IReadOnlyList<string> PrefixArgs);
public delegate PrerequisiteExecutable? ExecutableLookup(string toolKey);
public enum PrerequisiteProbeStatus { Satisfied, Missing, Incompatible, Unknown }
// Stable constraint kinds include minimum, targetFramework, global.json, semver, packageManager,
// python, rust-version, toolchain and exact. Unsupported grammar returns Unknown, never presence.
// A ProbeAsync call evaluates one project root; integration groups independent SDK pins by root.
public sealed record ToolVersionConstraint(string Kind, string Value, string? RollForward = null,
    bool? AllowPrerelease = null);
public sealed record ToolProbeResult(string ToolKey, PrerequisiteProbeStatus Status,
    string? DetectedVersion, string? Reason = null);
public sealed record OsEnvironmentInfo(string Platform, string? LinuxDistroId = null,
    string? LinuxVersionId = null, bool HasWinget = false, bool HasBrew = false, bool HasApt = false);
// GuidanceKey is technical data for the integrating localized presentation layer.
public sealed record PrerequisiteInstallGuidance(string? Command, string DownloadUrl, string GuidanceKey);

public static class ProjectPrerequisiteProbing
{
    public const int DefaultTimeoutMs = 5000, DefaultMaxOutputBytes = 32768;

    public static async Task<PrerequisiteProbeOutcome> DefaultProbeRunner(PrerequisiteProbeRequest request,
        CancellationToken ct = default)
    {
        if (request.TimeoutMs is <= 0 or > DefaultTimeoutMs || request.MaxOutputBytes is <= 0 or > DefaultMaxOutputBytes)
            return new(null, false, false, "", "", "invalid-probe-budget");
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo(request.Executable)
        {
            WorkingDirectory = request.WorkingDirectory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var arg in request.Args) process.StartInfo.ArgumentList.Add(arg);
        if (request.Environment is not null)
            foreach (var pair in request.Environment) process.StartInfo.Environment[pair.Key] = pair.Value;
        // Version commands must never install a toolchain as a side effect of project metadata.
        process.StartInfo.Environment["GOTOOLCHAIN"] = "local";
        process.StartInfo.Environment["RUSTUP_AUTO_INSTALL"] = "0";
        process.StartInfo.Environment["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1";
        process.StartInfo.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        process.StartInfo.Environment["DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE"] = "true";
        process.StartInfo.Environment["DOTNET_NOLOGO"] = "1";
        process.StartInfo.Environment["npm_config_ignore_scripts"] = "true";
        process.StartInfo.Environment["npm_config_update_notifier"] = "false";
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(request.TimeoutMs);
        var truncated = 0;
        var timedOut = false;
        var total = 0;
        using var stdout = new MemoryStream();
        using var stderr = new MemoryStream();
        string? failure = null;
        try
        {
            if (!process.Start()) return new(null, false, false, "", "", "launch-failed");
            process.StandardInput.Close();
            var readers = Task.WhenAll(Read(process.StandardOutput.BaseStream, stdout),
                Read(process.StandardError.BaseStream, stderr));
            try
            {
                await Task.WhenAll(process.WaitForExitAsync(deadline.Token), readers).WaitAsync(deadline.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { timedOut = !ct.IsCancellationRequested && truncated == 0; Kill(); }
            finally
            {
                // Cancellation also bounds pipe reads when a descendant keeps an inherited pipe open.
                deadline.Cancel();
                try { await readers.ConfigureAwait(false); }
                catch (Exception error) when (error is IOException or ObjectDisposedException or OperationCanceledException)
                { failure = error is OperationCanceledException ? null : "pipe-failed"; }
            }
            ct.ThrowIfCancellationRequested();
            return new(process.HasExited ? process.ExitCode : null,
                timedOut,
                truncated != 0, Encoding.UTF8.GetString(stdout.ToArray()), Encoding.UTF8.GetString(stderr.ToArray()), failure);
        }
        catch (Exception error) when (error is Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
        {
            Kill();
            return new(null, false, truncated != 0, "", "", "launch-or-read-failed");
        }

        async Task Read(Stream source, MemoryStream target)
        {
            var buffer = new byte[4096];
            while (true)
            {
                var count = await source.ReadAsync(buffer, deadline.Token).ConfigureAwait(false);
                if (count == 0) return;
                var end = Interlocked.Add(ref total, count);
                var keep = Math.Clamp(request.MaxOutputBytes - (end - count), 0, count);
                target.Write(buffer, 0, keep);
                if (end > request.MaxOutputBytes)
                {
                    Interlocked.Exchange(ref truncated, 1);
                    Kill();
                    deadline.Cancel();
                    return;
                }
            }
        }
        void Kill()
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception error) when (error is Win32Exception or InvalidOperationException or NotSupportedException) { }
        }
    }

    public static PrerequisiteExecutable? DefaultExecutableLookup(string toolKey) => LookupExecutable(toolKey,
        Environment.GetEnvironmentVariable("PATH") ?? "", OperatingSystem.IsWindows(), File.Exists);

    // An explicit PATH and existence seam lets tests resolve Windows launchers on any host.
    public static PrerequisiteExecutable? LookupExecutable(string toolKey, string path, bool windows, Func<string, bool> exists)
    {
        var names = toolKey == "python3" && windows ? new[] { "python3", "python", "py" } : new[] { toolKey };
        if (!Regex.IsMatch(toolKey, "^[a-z0-9-]+$", RegexOptions.CultureInvariant)) return null;
        foreach (var name in names)
            foreach (var directory in path.Split(windows ? ';' : ':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!Path.IsPathFullyQualified(directory.Trim('"'))) continue;
                foreach (var suffix in windows ? new[] { ".exe", ".cmd", ".bat" } : new[] { "" })
                {
                    try
                    {
                        var candidate = Path.Combine(directory.Trim('"'), name + suffix);
                        if (!exists(candidate)) continue;
                        // npm normally ships as a batch launcher on Windows. Resolve its installed
                        // CLI and node directly; batch files are never converted to shell commands.
                        if (windows && toolKey == "npm" && suffix is ".cmd" or ".bat")
                        {
                            var cli = Path.Combine(directory.Trim('"'), "node_modules", "npm", "bin", "npm-cli.js");
                            var localNode = Path.Combine(directory.Trim('"'), "node.exe");
                            var node = exists(localNode) ? new PrerequisiteExecutable(localNode, [])
                                : LookupExecutable("node", path, windows, exists);
                            if (exists(cli) && node is not null && Path.GetExtension(node.Executable).Equals(".exe", StringComparison.OrdinalIgnoreCase))
                                return new(node.Executable, [cli]);
                        }
                        return new(candidate, name == "py" ? new[] { "-3" } : Array.Empty<string>());
                    }
                    catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException) { }
                }
            }
        return null;
    }

    public static async Task<ToolProbeResult> ProbeAsync(string toolKey, IReadOnlyList<ToolVersionConstraint> constraints,
        string workingDirectory, ExecutableLookup? lookup = null, ProbeRunner? runner = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lookup ??= DefaultExecutableLookup;
        runner ??= DefaultProbeRunner;
        if (toolKey is not ("dotnet" or "node" or "npm" or "python3" or "cargo" or "go"))
            return new(toolKey, PrerequisiteProbeStatus.Unknown, null, "unsupported-tool");
        PrerequisiteExecutable? executable;
        try { executable = lookup(toolKey); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        { return new(toolKey, PrerequisiteProbeStatus.Unknown, null, "lookup-failed"); }
        if (executable is null) return new(toolKey, PrerequisiteProbeStatus.Missing, null, "executable-missing");
        var args = toolKey switch
        {
            "dotnet" => new[] { "--list-sdks" }, "go" => new[] { "version" }, _ => new[] { "--version" }
        };
        var outcome = await Run(executable, args).ConfigureAwait(false);
        if (!Usable(outcome)) return new(toolKey, PrerequisiteProbeStatus.Unknown, null, "probe-failed");
        if (toolKey == "dotnet") return EvaluateDotnet(outcome.Stdout, constraints);
        var version = ExtractVersion(toolKey, outcome.Stdout, outcome.Stderr);
        if (version is null) return new(toolKey, PrerequisiteProbeStatus.Unknown, null, "invalid-version");
        // Windows' python fallback must still prove that it is Python 3.
        if (toolKey == "python3" && TryVersion(version, out var python, out _) && python.Major < 3)
            return new(toolKey, PrerequisiteProbeStatus.Incompatible, version, "python3-required");
        // Cargo's version does not prove which rustc the project will use.
        if (toolKey == "cargo" && constraints.Count > 0)
        {
            PrerequisiteExecutable? rustc;
            try { rustc = lookup("rustc"); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            { return new(toolKey, PrerequisiteProbeStatus.Unknown, version, "rustc-lookup-failed"); }
            if (rustc is null) return new(toolKey, PrerequisiteProbeStatus.Missing, version, "rustc-missing");
            var rust = await Run(rustc, ["--version"]).ConfigureAwait(false);
            if (!Usable(rust)) return new(toolKey, PrerequisiteProbeStatus.Unknown, version, "rustc-probe-failed");
            version = ExtractVersion("rustc", rust.Stdout, rust.Stderr);
            if (version is null) return new(toolKey, PrerequisiteProbeStatus.Unknown, null, "invalid-rustc-version");
        }
        var matches = constraints.Select(c => EvaluateConstraint(toolKey, version, c)).ToArray();
        var status = matches.Any(m => m is null) ? PrerequisiteProbeStatus.Unknown
            : matches.Any(m => m == false) ? PrerequisiteProbeStatus.Incompatible : PrerequisiteProbeStatus.Satisfied;
        return new(toolKey, status, version, status == PrerequisiteProbeStatus.Satisfied ? null : "version-constraint");

        async Task<PrerequisiteProbeOutcome> Run(PrerequisiteExecutable found, IReadOnlyList<string> arguments)
        {
            ct.ThrowIfCancellationRequested();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(DefaultTimeoutMs);
            try
            {
                return await runner(new(found.Executable, found.PrefixArgs.Concat(arguments).ToArray(), workingDirectory), timeout.Token)
                    .WaitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new(null, true, false, "", ""); }
            catch (Exception error) when (error is IOException or Win32Exception or InvalidOperationException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            { return new(null, false, false, "", "", "probe-error"); }
        }
    }

    static bool Usable(PrerequisiteProbeOutcome outcome) => outcome.ExitCode == 0 && !outcome.TimedOut
        && !outcome.OutputTruncated && outcome.Error is null
        && Encoding.UTF8.GetByteCount(outcome.Stdout) + Encoding.UTF8.GetByteCount(outcome.Stderr) <= DefaultMaxOutputBytes;

    static string? ExtractVersion(string tool, string stdout, string stderr)
    {
        var text = tool == "python3" && string.IsNullOrWhiteSpace(stdout) ? stderr.Trim() : stdout.Trim();
        var pattern = tool switch
        {
            "python3" => @"^Python ([0-9]+\.[0-9]+\.[0-9]+)$",
            "cargo" => @"^cargo ([0-9]+\.[0-9]+\.[0-9]+)(?: \([^\r\n]+\))?$",
            "rustc" => @"^rustc ([0-9]+\.[0-9]+\.[0-9]+)(?: \([^\r\n]+\))?$",
            "go" => @"^go version go([0-9]+\.[0-9]+(?:\.[0-9]+)?) [a-z0-9]+/[a-z0-9]+$",
            _ => @"^v?([0-9]+\.[0-9]+\.[0-9]+)$"
        };
        var match = Regex.Match(text, pattern, RegexOptions.CultureInvariant);
        return match.Success && TryVersion(match.Groups[1].Value, out _, out _) ? match.Groups[1].Value : null;
    }

    static ToolProbeResult EvaluateDotnet(string output, IReadOnlyList<ToolVersionConstraint> constraints)
    {
        var versions = new List<string>();
        foreach (var line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var match = Regex.Match(line.Trim(), @"^([0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?) \[[^\r\n]+\]$", RegexOptions.CultureInvariant);
            if (!match.Success) return new("dotnet", PrerequisiteProbeStatus.Unknown, null, "invalid-sdk-list");
            var sdk = match.Groups[1].Value;
            if (!TryVersion(sdk.Split('-')[0], out _, out var count) || count != 3
                || sdk.Contains("..", StringComparison.Ordinal))
                return new("dotnet", PrerequisiteProbeStatus.Unknown, null, "invalid-sdk-version");
            versions.Add(sdk);
        }
        if (versions.Count == 0) return new("dotnet", PrerequisiteProbeStatus.Incompatible, null, "sdk-missing");
        // All constraints for this project root must be satisfied by the same SDK.
        var candidates = versions.Select(v => constraints.Select(c => EvaluateConstraint("dotnet", v, c)).ToArray()).ToArray();
        var status = candidates.Any(r => r.All(m => m == true)) ? PrerequisiteProbeStatus.Satisfied
            : candidates.Any(r => r.Any(m => m is null)) ? PrerequisiteProbeStatus.Unknown : PrerequisiteProbeStatus.Incompatible;
        return new("dotnet", status, string.Join(", ", versions), status == PrerequisiteProbeStatus.Satisfied ? null : "sdk-constraint");
    }

    // null means unsupported/malformed; false is a parsed but incompatible version.
    public static bool? EvaluateConstraint(string toolKey, string detectedVersion, ToolVersionConstraint constraint)
    {
        if (constraint.Value.Length > 1024) return null;
        if (constraint.Kind == "global.json") return toolKey == "dotnet" ? GlobalJsonCompatible(detectedVersion, constraint) : null;
        if (!TryVersion(detectedVersion, out var version, out _)) return null;
        var value = constraint.Value.Trim();
        if (constraint.Kind is "minimum" or "rust-version" or "go" or "toolchain")
        {
            value = value.StartsWith("go", StringComparison.Ordinal) ? value[2..] : value;
            if (!TryVersion(value, out var minimum, out _)) return null;
            return constraint.Kind == "toolchain" && toolKey == "cargo" ? version == minimum : version >= minimum;
        }
        if (constraint.Kind == "packageManager")
        {
            if (toolKey != "npm" || !value.StartsWith("npm@", StringComparison.Ordinal)) return null;
            return TryVersion(value[4..], out var manager, out var parts) && parts == 3 ? version == manager : null;
        }
        if (constraint.Kind == "targetFramework")
        {
            if (toolKey != "dotnet" || !Regex.IsMatch(value, @"^net[0-9]+\.[0-9]+$", RegexOptions.CultureInvariant)) return null;
            return TryVersion(value[3..], out var framework, out _) ? version >= framework : null;
        }
        if (constraint.Kind == "exact")
            return TryVersion(value, out var exact, out _) ? version == exact : null;
        if (constraint.Kind == "python") return PythonRange(version, value);
        if (constraint.Kind == "semver" && toolKey is "node" or "npm") return SemverRange(version, value);
        return null;
    }

    static bool TryVersion(string text, out Version version, out int components)
    {
        version = new Version(0, 0, 0);
        components = 0;
        if (!Regex.IsMatch(text, @"^[0-9]+(?:\.[0-9]+){0,2}$", RegexOptions.CultureInvariant)) return false;
        var parts = text.Split('.');
        var values = new int[3];
        for (var i = 0; i < parts.Length; i++)
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out values[i])) return false;
        components = parts.Length;
        version = new(values[0], values[1], values[2]);
        return true;
    }

    static bool? GlobalJsonCompatible(string detected, ToolVersionConstraint constraint)
    {
        var requested = constraint.Value;
        var mode = constraint.RollForward ?? "patch";
        if (mode is not ("disable" or "patch" or "latestPatch" or "feature" or "latestFeature" or "minor" or "latestMinor" or "major" or "latestMajor")) return null;
        // Stable SDKs can be evaluated against stable pins. Pre-release pin semantics remain unknown.
        if (!TryVersion(requested, out var pin, out var pinParts) || pinParts != 3) return null;
        if (detected.Contains('-'))
        {
            // Do not infer release ordering by stripping the pre-release suffix.
            return constraint.AllowPrerelease == false ? false : null;
        }
        if (!TryVersion(detected, out var actual, out var actualParts) || actualParts != 3) return null;
        if (actual < pin) return false;
        return mode switch
        {
            "disable" => actual == pin,
            "patch" or "latestPatch" => actual.Major == pin.Major && actual.Minor == pin.Minor && actual.Build / 100 == pin.Build / 100,
            "feature" or "latestFeature" => actual.Major == pin.Major && actual.Minor == pin.Minor,
            "minor" or "latestMinor" => actual.Major == pin.Major,
            _ => true
        };
    }

    static bool? PythonRange(Version version, string range)
    {
        if (range.Length == 0) return null;
        var results = new List<bool?>();
        foreach (var term in range.Split(','))
        {
            var match = Regex.Match(term.Trim(), @"^(~=|===|==|!=|>=|<=|>|<)\s*([0-9]+(?:\.[0-9]+){0,2})(\.\*)?$", RegexOptions.CultureInvariant);
            if (!match.Success || !TryVersion(match.Groups[2].Value, out var target, out var count)) return null;
            var op = match.Groups[1].Value;
            if (match.Groups[3].Success)
            {
                if (op is not ("==" or "!=") || count == 3) return null;
                var equal = version.Major == target.Major && (count == 1 || version.Minor == target.Minor);
                results.Add(op == "==" ? equal : !equal);
            }
            else if (op == "~=")
            {
                if (count < 2) return null;
                results.Add(version >= target && version.Major == target.Major && (count == 2 || version.Minor == target.Minor));
            }
            else results.Add(Compare(version, target, op));
        }
        return results.Any(r => r is null) ? null : results.All(r => r == true);
    }

    static bool? Compare(Version actual, Version target, string op) => op switch
    {
        "=" or "==" => actual == target, "!=" => actual != target, ">" => actual > target,
        ">=" => actual >= target, "<" => actual < target, "<=" => actual <= target, _ => null
    };

    static bool? SemverRange(Version version, string range)
    {
        var alternatives = new List<bool?>();
        foreach (var alternative in range.Split("||", StringSplitOptions.None))
        {
            var term = alternative.Trim();
            if (term is "" or "*" or "x" or "X") { alternatives.Add(true); continue; }
            var hyphen = Regex.Match(term, @"^([0-9]+(?:\.[0-9]+){0,2}) +-[ ]+([0-9]+(?:\.[0-9]+){0,2})$", RegexOptions.CultureInvariant);
            if (hyphen.Success)
            {
                if (!TryVersion(hyphen.Groups[1].Value, out var low, out _)
                    || !TryVersion(hyphen.Groups[2].Value, out var high, out var count)) return null;
                var upper = count == 3 ? high : Next(high, count);
                if (upper is null) return null;
                alternatives.Add(version >= low && (count == 3 ? version <= upper : version < upper));
                continue;
            }
            var tokens = Regex.Matches(term, @"(?:>=|<=|>|<|=|~|\^)?\s*v?(?:[0-9]+|[xX*])(?:\.(?:[0-9]+|[xX*])){0,2}", RegexOptions.CultureInvariant);
            if (tokens.Count == 0) return null;
            var cursor = 0;
            var comparisons = new List<bool?>();
            foreach (Match token in tokens)
            {
                if (!string.IsNullOrWhiteSpace(term[cursor..token.Index]) && cursor != token.Index) return null;
                // Adjacent comparators without whitespace are outside the npm range grammar.
                if (cursor > 0 && token.Index == cursor && !char.IsWhiteSpace(token.Value[0])) return null;
                cursor = token.Index + token.Length;
                comparisons.Add(SemverTerm(version, token.Value));
            }
            if (!string.IsNullOrWhiteSpace(term[cursor..])) return null;
            alternatives.Add(comparisons.Any(c => c is null) ? null : comparisons.All(c => c == true));
        }
        return alternatives.Any(c => c is null) ? null : alternatives.Any(c => c == true);
    }

    static bool? SemverTerm(Version actual, string term)
    {
        var match = Regex.Match(term, @"^(>=|<=|>|<|=|~|\^)?\s*v?(.+)$", RegexOptions.CultureInvariant);
        if (!match.Success) return null;
        var op = match.Groups[1].Value;
        var parts = match.Groups[2].Value.Split('.');
        var wildcard = Array.FindIndex(parts, p => p is "*" or "x" or "X");
        if (wildcard >= 0)
        {
            if (parts.Skip(wildcard).Any(p => p is not ("*" or "x" or "X"))) return null;
            parts = parts.Take(wildcard).ToArray();
        }
        if (parts.Length == 0) return op is "" or "=" ? true : null;
        if (!TryVersion(string.Join('.', parts), out var target, out var count)) return null;
        if (op is "^" or "~")
        {
            var component = op == "~" ? (count == 1 ? 1 : 2)
                : target.Major > 0 || count == 1 ? 1 : target.Minor > 0 || count == 2 ? 2 : 3;
            var upper = Next(target, component);
            return upper is null ? null : actual >= target && actual < upper;
        }
        if (count < 3)
        {
            var upper = Next(target, count);
            if (upper is null) return null;
            return op switch
            {
                "" or "=" => actual >= target && actual < upper,
                ">" => actual >= upper, "<=" => actual < upper,
                _ => Compare(actual, target, op)
            };
        }
        return Compare(actual, target, op.Length == 0 ? "=" : op);
    }

    static Version? Next(Version version, int component)
    {
        var value = component == 1 ? version.Major : component == 2 ? version.Minor : version.Build;
        if (value == int.MaxValue) return null;
        return component switch
        {
            1 => new(version.Major + 1, 0, 0), 2 => new(version.Major, version.Minor + 1, 0),
            _ => new(version.Major, version.Minor, version.Build + 1)
        };
    }

    public static OsEnvironmentInfo DefaultOsEnvironment() => DetectOsEnvironment(
        OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : OperatingSystem.IsLinux() ? "linux" : "unknown",
        DefaultExecutableLookup, ReadOsRelease);

    static string ReadOsRelease(string path)
    {
        using var stream = File.OpenRead(path);
        var buffer = new byte[16385];
        var size = 0;
        while (size < buffer.Length)
        {
            var count = stream.Read(buffer, size, buffer.Length - size);
            if (count == 0) break;
            size += count;
        }
        return size > 16384 ? "" : Encoding.UTF8.GetString(buffer, 0, size);
    }

    public static OsEnvironmentInfo DetectOsEnvironment(string platform, ExecutableLookup lookup, Func<string, string> readText)
    {
        string? distro = null, version = null;
        if (platform == "linux")
        {
            try
            {
                var release = readText(Path.Combine(Path.DirectorySeparatorChar.ToString(), "etc", "os-release"));
                if (release.Length <= 16384)
                    foreach (var line in release.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                    {
                        var pair = line.Split('=', 2);
                        if (pair.Length != 2) continue;
                        var value = pair[1].Trim().Trim('"', '\'');
                        if (!Regex.IsMatch(value, @"^[a-zA-Z0-9._-]+$", RegexOptions.CultureInvariant)) continue;
                        if (pair[0] == "ID") distro = value;
                        if (pair[0] == "VERSION_ID") version = value;
                    }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException) { }
        }
        return new(platform, distro, version, platform == "windows" && Found("winget"),
            platform == "macos" && Found("brew"), platform == "linux" && Found("apt"));

        bool Found(string key)
        {
            try { return lookup(key) is not null; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
        }
    }

    public static PrerequisiteInstallGuidance ResolveInstallGuidance(string toolKey, string? requiredConstraint, OsEnvironmentInfo os)
    {
        var url = toolKey switch
        {
            "dotnet" => "https://dotnet.microsoft.com/download/dotnet",
            "node" or "npm" => "https://nodejs.org/en/download",
            "python3" => "https://www.python.org/downloads/", "cargo" => "https://www.rust-lang.org/tools/install",
            "go" => "https://go.dev/dl/", _ => ""
        };
        if (url.Length == 0) return new(null, url, "unsupported-tool");
        var sdk = Regex.Match(string.IsNullOrWhiteSpace(requiredConstraint) ? "10.0" : requiredConstraint, @"^(?:>=\s*|net)?(8|9|10)\.0(?:\.[0-9]+)?$", RegexOptions.CultureInvariant);
        string? command = null;
        if (os.Platform == "windows" && os.HasWinget)
        {
            var id = toolKey switch
            {
                "dotnet" when sdk.Success => "Microsoft.DotNet.SDK." + sdk.Groups[1].Value,
                "node" or "npm" => "OpenJS.NodeJS.LTS", "python3" => "Python.Python.3.14",
                "cargo" => "Rustlang.Rustup", "go" => "GoLang.Go", _ => null
            };
            if (id is not null) command = "winget install --id " + id + " --exact --source winget";
        }
        if (os.Platform == "macos" && os.HasBrew)
            command = toolKey switch
            {
                "dotnet" => "brew install --cask dotnet-sdk", "node" or "npm" => "brew install node",
                "python3" => "brew install python", "cargo" => "brew install rust", "go" => "brew install go", _ => null
            };
        // Exact distro IDs and known releases only: ID_LIKE does not prove package availability.
        var knownLinux = os.LinuxDistroId == "debian" && os.LinuxVersionId is "12" or "13"
            || os.LinuxDistroId == "ubuntu" && os.LinuxVersionId is "22.04" or "24.04" or "25.10";
        if (os.Platform == "linux" && os.HasApt && knownLinux)
        {
            var package = toolKey switch
            {
                "dotnet" when sdk.Success => "dotnet-sdk-" + sdk.Groups[1].Value + ".0",
                "node" or "npm" => "nodejs npm", "python3" => "python3", "cargo" => "cargo", "go" => "golang-go", _ => null
            };
            if (package is not null) command = "sudo apt install " + package;
        }
        // Package-manager defaults may differ from a project pin; the owner must check again.
        return new(command, url, command is null ? "vendor-download-required"
            : toolKey == "dotnet" && os.Platform == "linux" ? "configure-vendor-repository-then-install-and-check"
            : "install-then-check-again");
    }

}
