using System.Text;
using System.Text.Json.Nodes;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Engine.Tests;

// Probe-only tests for slice 75a. Manifest and presentation integration adds its own cases.
public sealed class ProjectPrerequisiteProbingTests : IDisposable
{
    readonly string root = ProjectWorkspace.LinkedWorkspace(Directory.CreateTempSubdirectory("pw prerequisites é ").FullName)!;
    public void Dispose() => Directory.Delete(root, true);

    Task<ToolProbeResult> Probe(string tool, string output, ToolVersionConstraint[]? constraints = null,
        PrerequisiteProbeOutcome? outcome = null) => ProjectPrerequisiteProbing.ProbeAsync(tool, constraints ?? [], root,
            key => new(Path.Combine(root, key), []), (request, ct) => Task.FromResult(outcome ?? new(0, false, false, output, "")));

    [Theory]
    [InlineData("node", "v22.4.0", "semver", ">=20 <23", PrerequisiteProbeStatus.Satisfied)]
    [InlineData("node", "v18.0.0", "semver", ">=20", PrerequisiteProbeStatus.Incompatible)]
    [InlineData("npm", "10.8.1", "exact", "10.8.1", PrerequisiteProbeStatus.Satisfied)]
    [InlineData("npm", "10.8.2", "exact", "10.8.1", PrerequisiteProbeStatus.Incompatible)]
    [InlineData("python3", "Python 3.12.2", "python", ">=3.10, <3.13", PrerequisiteProbeStatus.Satisfied)]
    [InlineData("python3", "Python 3.9.9", "python", ">=3.10", PrerequisiteProbeStatus.Incompatible)]
    [InlineData("go", "go version go1.23.2 linux/amd64", "go", "1.22", PrerequisiteProbeStatus.Satisfied)]
    [InlineData("go", "go version go1.21.8 darwin/arm64", "toolchain", "go1.22.1", PrerequisiteProbeStatus.Incompatible)]
    [InlineData("node", "v22.1.0", "semver", "banana", PrerequisiteProbeStatus.Unknown)]
    [InlineData("node", "unparseable", "semver", ">=20", PrerequisiteProbeStatus.Unknown)]
    [InlineData("python3", "Python 3.12.1", "python", "^3.10", PrerequisiteProbeStatus.Unknown)]
    [InlineData("go", "go version go1.23rc1 linux/amd64", "go", "1.22", PrerequisiteProbeStatus.Unknown)]
    public async Task Version_constraints_are_checked(string tool, string output, string kind, string required, PrerequisiteProbeStatus expected)
        => Assert.Equal(expected, (await Probe(tool, output, [new(kind, required)])).Status);

    [Theory]
    [InlineData("22.1.0", "^22.0.0", true)]
    [InlineData("23.0.0", "^22.0.0", false)]
    [InlineData("0.2.9", "^0.2.3", true)]
    [InlineData("0.3.0", "^0.2.3", false)]
    [InlineData("0.0.4", "^0.0.3", false)]
    [InlineData("0.0.9", "^0.0", true)]
    [InlineData("0.1.0", "^0.0", false)]
    [InlineData("1.9.0", "~1", true)]
    [InlineData("1.3.0", "~1.2", false)]
    [InlineData("22.9.0", "22.x", true)]
    [InlineData("22.1.3", "22.1.*", true)]
    [InlineData("22.2.0", "22.1.*", false)]
    [InlineData("22.9.0", "20 || 22", true)]
    [InlineData("21.0.0", "20 || 22", false)]
    [InlineData("22.9.0", "20 - 22", true)]
    [InlineData("23.0.0", "20 - 22", false)]
    [InlineData("22.1.0", ">= 20 < 23", true)]
    [InlineData("22.1.0", "<=22", true)]
    [InlineData("22.1.0", ">22", false)]
    [InlineData("22.1.0", "*", true)]
    public void Semver_ranges(string version, string range, bool expected)
        => Assert.Equal(expected, ProjectPrerequisiteProbing.EvaluateConstraint("node", version, new("semver", range)));

    [Theory]
    [InlineData("3.12.9", "~=3.12", true)]
    [InlineData("3.13.0", "~=3.12.1", false)]
    [InlineData("3.12.9", "==3.12.*", true)]
    [InlineData("3.12.9", "!=3.12.*", false)]
    [InlineData("3.12.9", ">=3.10,!=3.12.9", false)]
    [InlineData("3.12.9", ">=3.10,!=3.11.*", true)]
    public void Python_specifiers(string version, string range, bool expected)
        => Assert.Equal(expected, ProjectPrerequisiteProbing.EvaluateConstraint("python3", version, new("python", range)));

    [Theory]
    [InlineData("disable", "8.0.101", false)]
    [InlineData("disable", "8.0.100", true)]
    [InlineData("patch", "8.0.101", true)]
    [InlineData("latestPatch", "8.0.200", false)]
    [InlineData("feature", "8.0.200", true)]
    [InlineData("latestFeature", "8.1.100", false)]
    [InlineData("minor", "8.1.100", true)]
    [InlineData("latestMinor", "9.0.100", false)]
    [InlineData("major", "9.0.100", true)]
    [InlineData("latestMajor", "9.0.100", true)]
    [InlineData("latestMajor", "7.0.100", false)]
    public void Global_json_roll_forward(string mode, string actual, bool expected)
        => Assert.Equal(expected, ProjectPrerequisiteProbing.EvaluateConstraint("dotnet", actual, new("global.json", "8.0.100", mode)));

    [Fact]
    public async Task Dotnet_uses_an_sdk_list_and_one_sdk_must_satisfy_all_requirements()
    {
        var sdks = string.Join(Environment.NewLine, "8.0.100 [sdk folder]", "9.0.100 [sdk folder]");
        Assert.Equal(PrerequisiteProbeStatus.Satisfied, (await Probe("dotnet", sdks, [new("minimum", "9.0")])).Status);
        Assert.Equal(PrerequisiteProbeStatus.Incompatible, (await Probe("dotnet", sdks,
            [new("minimum", "9.0"), new("global.json", "8.0.100", "disable")])).Status);
        Assert.Equal(PrerequisiteProbeStatus.Incompatible, (await Probe("dotnet", "")).Status);
        Assert.Equal(PrerequisiteProbeStatus.Unknown, (await Probe("dotnet", "not an SDK list")).Status);
    }

    [Fact]
    public async Task Missing_does_not_run_a_probe_and_lookup_alone_is_never_satisfied()
    {
        var calls = 0;
        var result = await ProjectPrerequisiteProbing.ProbeAsync("node", [new("semver", ">=22")], root,
            _ => null, (_, _) => { calls++; return Task.FromResult(new PrerequisiteProbeOutcome(0, false, false, "v22.1.0", "")); });
        Assert.Equal(PrerequisiteProbeStatus.Missing, result.Status);
        Assert.Equal(0, calls);
        Assert.Equal(PrerequisiteProbeStatus.Unknown, (await Probe("node", "")).Status);
    }

    [Fact]
    public async Task Probe_failures_cannot_be_satisfied_even_with_a_valid_version()
    {
        PrerequisiteProbeOutcome[] failures =
        [
            new(1, false, false, "v22.1.0", ""), new(0, true, false, "v22.1.0", ""),
            new(0, false, true, "v22.1.0", ""), new(0, false, false, "v22.1.0", "", "launch-error"),
            new(null, false, false, "v22.1.0", ""), new(0, false, false, "v22.1.0", new string('x', 32769))
        ];
        foreach (var failure in failures)
            Assert.Equal(PrerequisiteProbeStatus.Unknown, (await Probe("node", "", outcome: failure)).Status);
    }

    [Fact]
    public async Task Probes_keep_argument_vectors_launcher_prefix_and_project_directory()
    {
        var calls = new List<PrerequisiteProbeRequest>();
        var result = await ProjectPrerequisiteProbing.ProbeAsync("python3", [new("python", ">=3.10")], root,
            _ => new(Path.Combine(root, "py.exe"), ["-3"]), (request, ct) =>
            {
                calls.Add(request);
                return Task.FromResult(new PrerequisiteProbeOutcome(0, false, false, "", "Python 3.12.1"));
            });
        Assert.Equal(PrerequisiteProbeStatus.Satisfied, result.Status);
        var call = Assert.Single(calls);
        Assert.Equal(["-3", "--version"], call.Args);
        Assert.Equal(root, call.WorkingDirectory);
        Assert.Equal(5000, call.TimeoutMs);
        Assert.Equal(32768, call.MaxOutputBytes);
    }

    [Fact]
    public async Task Cargo_constraints_require_the_actual_rustc_version()
    {
        var calls = new List<string>();
        var result = await ProjectPrerequisiteProbing.ProbeAsync("cargo", [new("rust-version", "1.80")], root,
            key => new(Path.Combine(root, key), []), (request, ct) =>
            {
                var tool = Path.GetFileName(request.Executable);
                calls.Add(tool);
                return Task.FromResult(new PrerequisiteProbeOutcome(0, false, false,
                    tool == "cargo" ? "cargo 1.85.0 (hash 2025-01-01)" : "rustc 1.79.0 (hash 2024-01-01)", ""));
            });
        Assert.Equal(PrerequisiteProbeStatus.Incompatible, result.Status);
        Assert.Equal(["cargo", "rustc"], calls);
    }

    [Theory]
    [InlineData("windows", "dotnet", "winget install --id Microsoft.DotNet.SDK.10 --exact --source winget")]
    [InlineData("windows", "node", "winget install --id OpenJS.NodeJS.LTS --exact --source winget")]
    [InlineData("windows", "npm", "winget install --id OpenJS.NodeJS.LTS --exact --source winget")]
    [InlineData("windows", "python3", "winget install --id Python.Python.3.14 --exact --source winget")]
    [InlineData("windows", "cargo", "winget install --id Rustlang.Rustup --exact --source winget")]
    [InlineData("windows", "go", "winget install --id GoLang.Go --exact --source winget")]
    [InlineData("macos", "dotnet", "brew install --cask dotnet-sdk")]
    [InlineData("macos", "node", "brew install node")]
    [InlineData("macos", "npm", "brew install node")]
    [InlineData("macos", "python3", "brew install python")]
    [InlineData("macos", "cargo", "brew install rust")]
    [InlineData("macos", "go", "brew install go")]
    [InlineData("linux", "dotnet", "sudo apt install dotnet-sdk-10.0")]
    [InlineData("linux", "node", "sudo apt install nodejs npm")]
    [InlineData("linux", "npm", "sudo apt install nodejs npm")]
    [InlineData("linux", "python3", "sudo apt install python3")]
    [InlineData("linux", "cargo", "sudo apt install cargo")]
    [InlineData("linux", "go", "sudo apt install golang-go")]
    public void Owner_install_commands_are_explicit(string platform, string tool, string expected)
    {
        var os = new OsEnvironmentInfo(platform, "ubuntu", "24.04", true, true, true);
        var guidance = ProjectPrerequisiteProbing.ResolveInstallGuidance(tool, tool == "dotnet" ? "10.0.100" : null, os);
        Assert.Equal(expected, guidance.Command);
        Assert.StartsWith("https://", guidance.DownloadUrl);
    }

    [Theory]
    [InlineData("debian", "12")]
    [InlineData("debian", "13")]
    [InlineData("ubuntu", "22.04")]
    [InlineData("ubuntu", "24.04")]
    [InlineData("ubuntu", "25.10")]
    public void Apt_guidance_requires_a_known_distro_release(string distro, string version)
        => Assert.Equal("sudo apt install dotnet-sdk-8.0", ProjectPrerequisiteProbing.ResolveInstallGuidance("dotnet", "8.0.100",
            new("linux", distro, version, HasApt: true)).Command);

    [Fact]
    public void Unsupported_platforms_and_missing_managers_never_guess_a_command()
    {
        OsEnvironmentInfo[] systems =
        [
            new("windows"), new("macos"), new("linux", "ubuntu", "24.04"),
            new("linux", "fedora", "42", HasApt: true), new("linux", "linuxmint", "22", HasApt: true),
            new("linux", "ubuntu", "unknown", HasApt: true), new("linux", null, null, HasApt: true), new("unknown")
        ];
        foreach (var os in systems)
            foreach (var tool in new[] { "dotnet", "node", "npm", "python3", "cargo", "go" })
            {
                var guidance = ProjectPrerequisiteProbing.ResolveInstallGuidance(tool, "8.0.100", os);
                Assert.Null(guidance.Command);
                Assert.Equal("vendor-download-required", guidance.GuidanceKey);
                Assert.StartsWith("https://", guidance.DownloadUrl);
            }
        var unsupported = ProjectPrerequisiteProbing.ResolveInstallGuidance("dotnet", "99.0.100; unsafe",
            new("linux", "ubuntu", "24.04", HasApt: true));
        Assert.Null(unsupported.Command);
    }

    [Fact]
    public void Os_detection_reads_data_without_running_a_shell_or_using_id_like()
    {
        var os = ProjectPrerequisiteProbing.DetectOsEnvironment("linux", key => key == "apt" ? new("apt", []) : null,
            path => "ID=ubuntu" + Environment.NewLine + "VERSION_ID=\"24.04\"" + Environment.NewLine + "ID_LIKE=debian");
        Assert.Equal(new("linux", "ubuntu", "24.04", HasApt: true), os);
        var unreadable = ProjectPrerequisiteProbing.DetectOsEnvironment("linux", _ => null, _ => throw new IOException());
        Assert.Null(unreadable.LinuxDistroId);
        Assert.False(unreadable.HasApt);
        var oversized = ProjectPrerequisiteProbing.DetectOsEnvironment("linux", _ => null, _ => new string('x', 16385));
        Assert.Null(oversized.LinuxDistroId);
    }

    [Theory]
    [InlineData("python3.exe", "python3", false)]
    [InlineData("python.exe", "python3", false)]
    [InlineData("py.exe", "python3", true)]
    [InlineData("npm.cmd", "npm", false)]
    [InlineData("npm.bat", "npm", false)]
    public void Windows_lookup_resolves_only_existing_launchers(string file, string tool, bool pyLauncher)
    {
        var expected = Path.Combine(root, file);
        var lookup = ProjectPrerequisiteProbing.LookupExecutable(tool, root, true, candidate => candidate == expected);
        Assert.NotNull(lookup);
        Assert.Equal(expected, lookup.Executable);
        Assert.Equal(pyLauncher ? new[] { "-3" } : Array.Empty<string>(), lookup.PrefixArgs);
        Assert.Null(ProjectPrerequisiteProbing.LookupExecutable(tool, root, true, _ => false));
    }

    [Fact]
    public async Task Default_runner_closes_stdin_preserves_arguments_and_captures_exit_and_both_streams()
    {
        var request = FakeRequest(new() { ["stdout"] = "version", ["stderr"] = "diagnostic", ["exitCode"] = 7 });
        request = request with { Args = ["--version", "space and é", "$(literal); & data"] };
        var outcome = await ProjectPrerequisiteProbing.DefaultProbeRunner(request);
        Assert.Equal(7, outcome.ExitCode);
        Assert.False(outcome.TimedOut);
        Assert.False(outcome.OutputTruncated);
        Assert.Null(outcome.Error);
        Assert.Equal("version", outcome.Stdout.Trim());
        Assert.Equal("diagnostic", outcome.Stderr.Trim());
        var record = JsonNode.Parse(File.ReadAllText(request.Environment!["PLANWHARF_FAKE_LOG"]))!;
        Assert.Equal(request.Args, record["args"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray());
        Assert.Equal("", record["stdin"]!.GetValue<string>());
        Assert.Equal(root, record["cwd"]!.GetValue<string>());
    }

    [Fact]
    public async Task Default_runner_kills_on_combined_byte_overflow()
    {
        var request = FakeRequest(new() { ["stdout"] = new string('x', 200), ["stderr"] = new string('y', 200) })
            with { MaxOutputBytes = 300 };
        var outcome = await ProjectPrerequisiteProbing.DefaultProbeRunner(request);
        Assert.True(outcome.OutputTruncated);
        Assert.False(outcome.TimedOut);
        Assert.True(Encoding.UTF8.GetByteCount(outcome.Stdout) + Encoding.UTF8.GetByteCount(outcome.Stderr) <= 300);
    }

    [Fact]
    public async Task Default_runner_has_a_real_deadline_and_launch_errors_are_data()
    {
        var request = FakeRequest(new() { ["pauseMs"] = 20000, ["stdout"] = "late" }) with { TimeoutMs = 100 };
        var outcome = await ProjectPrerequisiteProbing.DefaultProbeRunner(request).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(outcome.TimedOut);
        Assert.False(outcome.OutputTruncated);
        var missing = await ProjectPrerequisiteProbing.DefaultProbeRunner(new(Path.Combine(root, "absent-executable"), [], root));
        Assert.Null(missing.ExitCode);
        Assert.NotNull(missing.Error);
        var invalid = await ProjectPrerequisiteProbing.DefaultProbeRunner(request with { TimeoutMs = 0 });
        Assert.Equal("invalid-probe-budget", invalid.Error);
    }

    PrerequisiteProbeRequest FakeRequest(JsonObject answer)
    {
        var id = Guid.NewGuid().ToString("N");
        var scenario = Path.Combine(root, id + ".json");
        File.WriteAllText(scenario, new JsonArray(answer).ToJsonString());
        return new(Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "Planwharf.FakeCli.exe" : "Planwharf.FakeCli"), [], root)
        {
            Environment = new Dictionary<string, string>
            {
                ["PLANWHARF_FAKE_SCENARIO"] = scenario, ["PLANWHARF_FAKE_LOG"] = Path.Combine(root, id + ".jsonl")
            }
        };
    }

    [Theory]
    [InlineData("node", "semver", "^banana")]
    [InlineData("node", "semver", ">=20 garbage")]
    [InlineData("node", "semver", ">=20 || garbage")]
    [InlineData("node", "semver", ">=20, <23")]
    [InlineData("node", "semver", ">=20<23")]
    [InlineData("node", "semver", "22.x.3")]
    [InlineData("npm", "packageManager", "pnpm@10.1.0")]
    [InlineData("npm", "packageManager", "npm@latest")]
    [InlineData("python3", "python", ">=3.10, ???")]
    [InlineData("python3", "python", "~=3")]
    [InlineData("cargo", "toolchain", "nightly")]
    [InlineData("dotnet", "global.json", "invalid")]
    public void Unsupported_constraints_fail_closed(string tool, string kind, string required)
        => Assert.Null(ProjectPrerequisiteProbing.EvaluateConstraint(tool, "22.1.0", new(kind, required)));

    [Fact]
    public void Explicit_manifest_constraints_and_prerelease_policy()
    {
        Assert.True(ProjectPrerequisiteProbing.EvaluateConstraint("npm", "10.8.1", new("packageManager", "npm@10.8.1")));
        Assert.False(ProjectPrerequisiteProbing.EvaluateConstraint("npm", "10.8.2", new("packageManager", "npm@10.8.1")));
        Assert.True(ProjectPrerequisiteProbing.EvaluateConstraint("dotnet", "9.0.100", new("targetFramework", "net9.0")));
        Assert.False(ProjectPrerequisiteProbing.EvaluateConstraint("dotnet", "8.0.100", new("targetFramework", "net9.0")));
        Assert.False(ProjectPrerequisiteProbing.EvaluateConstraint("cargo", "1.85.0", new("toolchain", "1.80.0")));
        Assert.True(ProjectPrerequisiteProbing.EvaluateConstraint("cargo", "1.80.0", new("toolchain", "1.80.0")));
        Assert.False(ProjectPrerequisiteProbing.EvaluateConstraint("dotnet", "8.0.100-preview.1",
            new("global.json", "8.0.100", AllowPrerelease: false)));
        Assert.Null(ProjectPrerequisiteProbing.EvaluateConstraint("dotnet", "8.0.100-preview.1",
            new("global.json", "8.0.100", AllowPrerelease: true)));
        Assert.Null(ProjectPrerequisiteProbing.EvaluateConstraint("dotnet", "8.0.100",
            new("global.json", "8.0.100", "unrecognized-mode")));
        Assert.Null(ProjectPrerequisiteProbing.EvaluateConstraint("dotnet", "8.0.100-preview.1",
            new("global.json", "8.0.100", "unrecognized-mode", false)));
        Assert.False(ProjectPrerequisiteProbing.EvaluateConstraint("node", "22.1.0", new("semver", "20 22")));
    }

    [Theory]
    [InlineData("node", "v999999999999999999999.0.0")]
    [InlineData("go", "go version go99999999999999999999.0.0 linux/amd64")]
    [InlineData("dotnet", "99999999999999999.0.100 [sdk folder]")]
    public async Task Unparseable_version_without_constraints_is_unknown(string tool, string output)
        => Assert.Equal(PrerequisiteProbeStatus.Unknown, (await Probe(tool, output)).Status);

    [Fact]
    public async Task Launch_exceptions_become_unknown_and_owner_cancellation_is_preserved()
    {
        var result = await ProjectPrerequisiteProbing.ProbeAsync("node", [], root, _ => new("fake-node", []),
            (_, _) => throw new System.ComponentModel.Win32Exception());
        Assert.Equal(PrerequisiteProbeStatus.Unknown, result.Status);
        var cargo = await ProjectPrerequisiteProbing.ProbeAsync("cargo", [new("rust-version", "1.80")], root,
            key => key == "cargo" ? new("fake-cargo", []) : null,
            (_, _) => Task.FromResult(new PrerequisiteProbeOutcome(0, false, false, "cargo 1.85.0", "")));
        Assert.Equal(PrerequisiteProbeStatus.Missing, cargo.Status);
        Assert.Equal("rustc-missing", cargo.Reason);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ProjectPrerequisiteProbing.ProbeAsync("node", [], root,
            _ => throw new InvalidOperationException(), (_, _) => throw new InvalidOperationException(), cancellation.Token));
    }

    [Fact]
    public void Windows_npm_batch_launchers_use_existing_node_and_cli_without_a_shell()
    {
        var launcher = Path.Combine(root, "npm.cmd");
        var node = Path.Combine(root, "node.exe");
        var cli = Path.Combine(root, "node_modules", "npm", "bin", "npm-cli.js");
        var files = new HashSet<string>(StringComparer.Ordinal) { launcher, node, cli };
        var executable = ProjectPrerequisiteProbing.LookupExecutable("npm", root, true, files.Contains);
        Assert.NotNull(executable);
        Assert.Equal(node, executable.Executable);
        Assert.Equal([cli], executable.PrefixArgs);
        files.Remove(cli);
        executable = ProjectPrerequisiteProbing.LookupExecutable("npm", root, true, files.Contains);
        Assert.Equal(launcher, executable!.Executable);
        Assert.Empty(executable.PrefixArgs);
    }

    [Fact]
    public async Task Python_fallback_must_prove_python3_even_without_an_explicit_constraint()
        => Assert.Equal(PrerequisiteProbeStatus.Incompatible, (await Probe("python3", "Python 2.7.18")).Status);
}

// Coordinator tests: a fake project on disk, fake executable lookup and fake probes. No real tool decides.
public sealed class ProjectPrerequisitesCoordinatorTests : IDisposable
{
    readonly string root = ProjectWorkspace.LinkedWorkspace(Directory.CreateTempSubdirectory("pw prereq coord ").FullName)!;
    public void Dispose() => Directory.Delete(root, true);

    void Write(string relative, string text)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    // Versions the fake computer has; a tool absent from the map is missing.
    static readonly Dictionary<string, string> AllTools = new(StringComparer.Ordinal)
    {
        ["dotnet"] = "10.0.100 [/usr/share/dotnet/sdk]",
        ["node"] = "v22.4.0",
        ["npm"] = "10.8.1",
        ["python3"] = "Python 3.12.2",
        ["cargo"] = "cargo 1.82.0 (8f40fc59f 2024-08-21)",
        ["rustc"] = "rustc 1.82.0 (f6e511eec 2024-10-15)",
        ["go"] = "go version go1.23.2 linux/amd64",
    };

    sealed class Fake(Dictionary<string, string> tools)
    {
        public readonly List<PrerequisiteProbeRequest> Probes = [];
        public ProjectPrerequisiteSeams Seams(string platform = "linux", string? distro = "ubuntu", string? version = "24.04") => new()
        {
            Lookup = key => tools.ContainsKey(key) ? new PrerequisiteExecutable("/fake/bin/" + key, []) : null,
            Runner = (request, ct) =>
            {
                lock (Probes) Probes.Add(request);
                var key = Path.GetFileName(request.Executable);
                return Task.FromResult(new PrerequisiteProbeOutcome(0, false, false, tools[key], ""));
            },
            Os = () => new OsEnvironmentInfo(platform, distro, version, HasApt: platform == "linux",
                HasWinget: platform == "windows", HasBrew: platform == "macos"),
            Now = () => "2026-12-12T00:00:00.000Z"
        };
    }

    void MixedProject()
    {
        Write("App/App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        Write("web/package.json", "{\"engines\":{\"node\":\">=20\"},\"scripts\":{\"test\":\"npm run unit\"}}");
        Write("py/pyproject.toml", "[project]\nname = \"x\"\nrequires-python = \">=3.10\"\n");
        Write("rs/Cargo.toml", "[package]\nname = \"x\"\nversion = \"0.1.0\"\nrust-version = \"1.70\"\n");
        Write("go/go.mod", "module example.com/x\n\ngo 1.22\n");
    }

    [Fact]
    public async Task Empty_project_is_ready_and_probes_nothing()
    {
        var fake = new Fake(AllTools);
        var report = await ProjectPrerequisites.CheckAsync(root, fake.Seams());
        Assert.True(report.Ready);
        Assert.Empty(report.Tools);
        Assert.Empty(fake.Probes);
        Assert.Equal("All project tools are ready.", ProjectPrerequisites.Message(report));
    }

    [Fact]
    public async Task Mixed_project_with_every_tool_is_ready_and_probes_each_root_with_argument_vectors()
    {
        MixedProject();
        var fake = new Fake(AllTools);
        var report = await ProjectPrerequisites.CheckAsync(root, fake.Seams());
        Assert.True(report.Ready, ProjectPrerequisites.Message(report));
        Assert.Equal(new[] { "cargo", "dotnet", "go", "node", "npm", "python3" }, report.Tools.Select(t => t.ToolKey).Order());
        Assert.Contains(fake.Probes, p => p.Executable == "/fake/bin/dotnet" && p.Args.SequenceEqual(["--list-sdks"])
            && p.WorkingDirectory == Path.Combine(root, "App"));
        Assert.Contains(fake.Probes, p => p.Executable == "/fake/bin/go" && p.Args.SequenceEqual(["version"]));
        Assert.Contains(fake.Probes, p => p.Executable == "/fake/bin/rustc");
    }

    [Fact]
    public async Task Every_missing_tool_of_a_mixed_project_is_named_once_with_its_manifest()
    {
        MixedProject();
        Write("web/nested/package.json", "{\"scripts\":{\"build\":\"npm run x\"}}");
        var fake = new Fake(new Dictionary<string, string>(StringComparer.Ordinal));
        var report = await ProjectPrerequisites.CheckAsync(root, fake.Seams());
        Assert.Equal(ProjectPrerequisiteState.Blocked, report.State);
        Assert.All(report.Problems, p => Assert.Equal(PrerequisiteProbeStatus.Missing, p.Status));
        Assert.Equal(6, report.Problems.Count);
        var node = report.Problems.Single(p => p.ToolKey == "node");
        Assert.Equal(2, node.Manifests.Count);
        Assert.Contains(Path.Combine("web", "nested", "package.json"), node.Manifests);
        Assert.Empty(fake.Probes);
        var message = ProjectPrerequisites.Message(report);
        foreach (var tool in new[] { "dotnet", "node", "npm", "python3", "cargo", "go" })
            Assert.Contains(tool + " is missing", message);
        Assert.Contains(Path.Combine("App", "App.csproj"), message);
        Assert.Contains("Check again", message);
    }

    [Fact]
    public async Task Only_the_missing_stack_blocks_and_a_compatible_tool_clears_it()
    {
        Write("go.mod", "module x\n\ngo 1.22\n");
        var tools = new Dictionary<string, string>(StringComparer.Ordinal);
        var blocked = await ProjectPrerequisites.CheckAsync(root, new Fake(tools).Seams());
        Assert.Equal(ProjectPrerequisiteState.Blocked, blocked.State);
        Assert.Equal("sudo apt install golang-go", blocked.Problems.Single().Guidance.Command);
        tools["go"] = AllTools["go"];
        var ready = await ProjectPrerequisites.CheckAsync(root, new Fake(tools).Seams());
        Assert.True(ready.Ready);
    }

    [Fact]
    public async Task Old_sdk_and_global_json_pin_block_with_detected_version()
    {
        Write("global.json", "{\"sdk\":{\"version\":\"9.0.100\",\"rollForward\":\"latestFeature\"}}");
        Write("src/A/A.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net9.0</TargetFramework></PropertyGroup></Project>");
        var tools = new Dictionary<string, string>(StringComparer.Ordinal) { ["dotnet"] = "8.0.400 [/sdk]" };
        var report = await ProjectPrerequisites.CheckAsync(root, new Fake(tools).Seams("windows", null, null));
        var dotnet = report.Problems.Single();
        Assert.Equal(PrerequisiteProbeStatus.Incompatible, dotnet.Status);
        Assert.Equal("8.0.400", dotnet.Detected);
        Assert.Contains("SDK 9.0.100", dotnet.Required);
        Assert.Equal("winget install --id Microsoft.DotNet.SDK.9 --exact --source winget", dotnet.Guidance.Command);
        Assert.Contains("does not match", ProjectPrerequisites.ToolLine(dotnet));
        tools["dotnet"] = "9.0.300 [/sdk]";
        Assert.True((await ProjectPrerequisites.CheckAsync(root, new Fake(tools).Seams())).Ready);
    }

    [Fact]
    public async Task Malformed_and_unsupported_manifests_are_unknown_never_ready()
    {
        Write("package.json", "{ not json");
        var report = await ProjectPrerequisites.CheckAsync(root, new Fake(AllTools).Seams());
        Assert.Equal(ProjectPrerequisiteState.Unknown, report.State);
        Assert.False(report.Ready);
        Assert.Contains("could not read", ProjectPrerequisites.Message(report));

        File.Delete(Path.Combine(root, "package.json"));
        Write("package.json", "{\"packageManager\":\"pnpm@9.1.0\"}");
        var pnpm = await ProjectPrerequisites.CheckAsync(root, new Fake(AllTools).Seams());
        Assert.False(pnpm.Ready);
        Assert.Contains(pnpm.Problems, p => p.ToolKey == "pnpm" && p.Status == PrerequisiteProbeStatus.Unknown);
    }

    [Fact]
    public async Task Probe_failure_and_missing_workspace_are_unknown()
    {
        Write("go.mod", "module x\n\ngo 1.22\n");
        var seams = new Fake(AllTools).Seams() with
        {
            Runner = (request, ct) => Task.FromResult(new PrerequisiteProbeOutcome(null, true, false, "", ""))
        };
        var report = await ProjectPrerequisites.CheckAsync(root, seams);
        Assert.Equal(ProjectPrerequisiteState.Unknown, report.State);
        Assert.Equal("probe-failed", report.Problems.Single().Reason);

        var gone = await ProjectPrerequisites.CheckAsync(Path.Combine(root, "missing"), new Fake(AllTools).Seams());
        Assert.Equal(ProjectPrerequisiteState.Unknown, gone.State);
        Assert.Contains("Relink", ProjectPrerequisites.Message(gone));
    }

    // Owner, 23 December 2026: the crew's logs, which git ignores, held whole copies of the project.
    [Theory]
    [InlineData(true, ProjectPrerequisiteState.Ready)]
    [InlineData(false, ProjectPrerequisiteState.Unknown)]
    public async Task Folders_git_ignores_are_not_part_of_the_project(bool ignored, ProjectPrerequisiteState expected)
    {
        const string project = "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>";
        Write("App/App.csproj", project);
        for (var i = 0; i < 20; i++) Write($"engineering-logs/caff\u00e8 {i}/App/App.csproj", project);
        Write(".gitignore", ignored ? "engineering-logs/\n" : "other/\n");
        Assert.Equal(0, Worktrees.RunGit(new(root, ["init", "-q"], 10000, null)).Status);
        var report = await ProjectPrerequisites.CheckAsync(root, new Fake(AllTools).Seams());
        Assert.Equal(expected, report.State);
        if (ignored) Assert.Equal("App/App.csproj", Assert.Single(Assert.Single(report.Tools).Manifests).Replace('\\', '/'));
        else Assert.Equal("too-many-roots", report.Problems.Single().Reason);
    }

    [Fact]
    public async Task Bounded_scan_does_not_stop_the_work()
    {
        // Owner, 13 December 2026: Planwharf's own folder was "too big to check completely" and no work could start.
        // The scan stops at its budget; the tools it found decide, and the stop stays recorded.
        Write("global.json", """{"sdk":{"version":"10.0.100"}}""");
        for (var i = 0; i < 12; i++) Write($"d{i}/f.txt", "x");
        var report = await ProjectPrerequisites.CheckAsync(root, new Fake(AllTools).Seams() with { MaxEntries = 5 });
        Assert.Equal(ProjectPrerequisiteState.Ready, report.State);
        Assert.Contains(report.Issues, i => i.Kind == DiscoveryIssueKind.EntryBudgetExceeded);
    }

    [Theory]
    [InlineData("^3.10", ">=3.10,<4.0")]
    [InlineData("~3.10", ">=3.10,<3.11")]
    [InlineData("^0.2", ">=0.2,<0.3")]
    [InlineData(">=3.9", ">=3.9")]
    [InlineData("^banana", null)]
    public void Poetry_constraints_become_pep_440(string poetry, string? expected)
        => Assert.Equal(expected, ProjectPrerequisites.PoetryToPep440(poetry));

    [Fact]
    public async Task Poetry_caret_python_is_checked()
    {
        Write("pyproject.toml", "[tool.poetry.dependencies]\npython = \"^3.13\"\n");
        var report = await ProjectPrerequisites.CheckAsync(root, new Fake(AllTools).Seams());
        Assert.Equal(PrerequisiteProbeStatus.Incompatible, report.Problems.Single().Status);
    }

    [Fact]
    public async Task Json_and_Italian_message_carry_copyable_command_and_no_install_is_run()
    {
        Write("Cargo.toml", "[package]\nname = \"x\"\nversion = \"0.1.0\"\n");
        var fake = new Fake(new Dictionary<string, string>(StringComparer.Ordinal));
        var report = await ProjectPrerequisites.CheckAsync(root, fake.Seams("macos", null, null));
        var json = ProjectPrerequisites.ToJson(report);
        Assert.Equal("blocked", json["state"]!.GetValue<string>());
        var problem = json["problems"]![0]!;
        Assert.Equal("brew install rust", problem["installCommand"]!.GetValue<string>());
        Assert.Equal("missing", problem["status"]!.GetValue<string>());
        Assert.Empty(fake.Probes);
        var italian = ProjectPrerequisites.Message(report, "it");
        Assert.Contains("Manca cargo", italian);
        Assert.Contains("Controlla di nuovo", italian);
    }

    sealed class DelegatingFs(IPrerequisiteFileSystem inner) : IPrerequisiteFileSystem
    {
        public Func<string, IReadOnlyList<PrerequisiteEntry>>? OnEnumerate { get; init; }
        public Func<string, byte[]>? OnRead { get; init; }
        public Func<string, bool>? OnReparse { get; init; }
        public bool DirectoryExists(string path) => inner.DirectoryExists(path);
        public IReadOnlyList<PrerequisiteEntry> EnumerateEntries(string directoryPath)
            => OnEnumerate is not null ? OnEnumerate(directoryPath) : inner.EnumerateEntries(directoryPath);
        public byte[] ReadAllBytes(string filePath)
            => OnRead is not null ? OnRead(filePath) : inner.ReadAllBytes(filePath);
        public bool IsReparsePoint(string path)
            => OnReparse is not null ? OnReparse(path) : inner.IsReparsePoint(path);
        public string? CanonicalPath(string path) => inner.CanonicalPath(path);
    }

    [Fact]
    public async Task Excluded_directories_and_reparse_points_are_skipped_without_blocking()
    {
        foreach (var dirName in new[] { ".git", ".planwharf", "node_modules", "bin", "obj", "target", "venv", ".venv" })
            Write(Path.Combine(dirName, "package.json"), "{ invalid");
        Write(Path.Combine("linked", "Cargo.toml"), "[package]\nname = \"x\"\n");
        var linkedDir = Path.Combine(root, "linked");
        var inner = DefaultPrerequisiteFileSystem.Instance;
        var fs = new DelegatingFs(inner)
        {
            OnEnumerate = dir => inner.EnumerateEntries(dir)
                .Select(e => e.FullPath == linkedDir ? e with { IsReparsePoint = true } : e)
                .ToArray(),
            OnReparse = path => path == linkedDir || inner.IsReparsePoint(path)
        };
        var report = await ProjectPrerequisites.CheckAsync(root, new Fake(new Dictionary<string, string>()).Seams() with { FileSystem = fs });
        Assert.True(report.Ready, ProjectPrerequisites.Message(report));
        Assert.Empty(report.Tools);
    }

    [Fact]
    public async Task Unreadable_nested_manifest_or_directory_is_unknown_and_not_hidden_by_valid_sibling()
    {
        Write("valid/go.mod", "module x\n\ngo 1.22\n");
        Write("secret/package.json", "{\"engines\":{\"node\":\">=20\"}}");
        var secretManifest = Path.Combine(root, "secret", "package.json");
        var inner = DefaultPrerequisiteFileSystem.Instance;
        var unreadableFile = new DelegatingFs(inner)
        {
            OnRead = path => path == secretManifest ? throw new UnauthorizedAccessException("denied") : inner.ReadAllBytes(path)
        };
        var fileReport = await ProjectPrerequisites.CheckAsync(root, new Fake(AllTools).Seams() with { FileSystem = unreadableFile });
        Assert.Equal(ProjectPrerequisiteState.Unknown, fileReport.State);
        Assert.False(fileReport.Ready);
        Assert.Contains(fileReport.Issues, issue => issue.Kind == DiscoveryIssueKind.UnreadableManifest
            && issue.RelativePath == Path.Combine("secret", "package.json"));

        var secretDir = Path.Combine(root, "secret");
        var unreadableDir = new DelegatingFs(inner)
        {
            OnEnumerate = dir => dir == secretDir ? throw new UnauthorizedAccessException("denied") : inner.EnumerateEntries(dir)
        };
        var dirReport = await ProjectPrerequisites.CheckAsync(root, new Fake(AllTools).Seams() with { FileSystem = unreadableDir });
        Assert.Equal(ProjectPrerequisiteState.Unknown, dirReport.State);
        Assert.Contains(dirReport.Issues, issue => issue.Kind == DiscoveryIssueKind.UnreadableDirectory && issue.RelativePath == "secret");
    }

    [Fact]
    public async Task Requirements_txt_and_package_without_test_script_are_discovered_accurately()
    {
        Write("requirements.txt", "pytest==8.0.0\n");
        var pyOnly = await ProjectPrerequisites.CheckAsync(root, new Fake(new Dictionary<string, string>()).Seams());
        Assert.Equal(ProjectPrerequisiteState.Blocked, pyOnly.State);
        Assert.Equal("python3", Assert.Single(pyOnly.Problems).ToolKey);
        Assert.True((await ProjectPrerequisites.CheckAsync(root, new Fake(AllTools).Seams())).Ready);

        Write("pyproject.toml", "[project]\nname = \"x\"\nrequires-python = \">=3.13\"\n");
        var bothPy = await ProjectPrerequisites.CheckAsync(root, new Fake(AllTools).Seams());
        Assert.Equal(PrerequisiteProbeStatus.Incompatible, Assert.Single(bothPy.Problems).Status);

        File.Delete(Path.Combine(root, "requirements.txt"));
        File.Delete(Path.Combine(root, "pyproject.toml"));
        Write("package.json", "{\"name\":\"app\",\"scripts\":{\"build\":\"node build.js\"}}");
        var discovery = ProjectPrerequisiteDiscovery.Discover(root);
        Assert.False(discovery.HasRecognizedJsTestScript);
        var nodeOnly = await ProjectPrerequisites.CheckAsync(root, new Fake(new Dictionary<string, string>()).Seams());
        Assert.Equal("node", Assert.Single(nodeOnly.Problems).ToolKey);
    }

    [Fact]
    public async Task Depth_budget_exceeded_is_recorded_without_stopping_the_work()
    {
        Write("a/b/c/go.mod", "module x\n\ngo 1.22\n");
        var report = await ProjectPrerequisites.CheckAsync(root, new Fake(AllTools).Seams() with { MaxDepth = 1 });
        Assert.Equal(ProjectPrerequisiteState.Ready, report.State);
        Assert.Contains(report.Issues, i => i.Kind == DiscoveryIssueKind.DepthBudgetExceeded);
    }

    [Fact]
    public async Task Too_many_roots_per_tool_is_unknown_and_worst_root_wins()
    {
        for (var i = 0; i <= ProjectPrerequisites.MaxRootsPerTool; i++)
            Write($"svc{i:D2}/go.mod", $"module example.com/svc{i}\n\ngo 1.22\n");
        var many = await ProjectPrerequisites.CheckAsync(root, new Fake(AllTools).Seams());
        Assert.Equal(ProjectPrerequisiteState.Unknown, many.State);
        Assert.Equal("too-many-roots", Assert.Single(many.Problems).Reason);

        var twoRoots = ProjectWorkspace.LinkedWorkspace(Directory.CreateTempSubdirectory("pw-multi-").FullName)!;
        try
        {
            Directory.CreateDirectory(Path.Combine(twoRoots, "A"));
            Directory.CreateDirectory(Path.Combine(twoRoots, "B"));
            File.WriteAllText(Path.Combine(twoRoots, "A", "A.csproj"),
                "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>");
            File.WriteAllText(Path.Combine(twoRoots, "B", "B.csproj"),
                "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
            var tools = new Dictionary<string, string>(StringComparer.Ordinal) { ["dotnet"] = "8.0.400 [/sdk]" };
            var report = await ProjectPrerequisites.CheckAsync(twoRoots, new Fake(tools).Seams());
            Assert.Equal(ProjectPrerequisiteState.Blocked, report.State);
            Assert.Equal(PrerequisiteProbeStatus.Incompatible, Assert.Single(report.Problems).Status);
        }
        finally { try { Directory.Delete(twoRoots, true); } catch (IOException) { } }
    }

    [Fact]
    public async Task Go_toolchain_and_rust_toolchain_constraints_are_enforced_and_os_errors_degrade_safely()
    {
        Write("go.mod", "module x\n\ngo 1.22\ntoolchain go1.23.0\n");
        Write("Cargo.toml", "[package]\nname = \"x\"\nversion = \"0.1.0\"\n");
        Write("rust-toolchain.toml", "[toolchain]\nchannel = \"1.85.0\"\n");
        var tools = new Dictionary<string, string>(AllTools, StringComparer.Ordinal)
        {
            ["go"] = "go version go1.22.5 linux/amd64",
            ["rustc"] = "rustc 1.82.0 (f6e511eec 2024-10-15)"
        };
        var seams = new Fake(tools).Seams() with { Os = () => throw new IOException("os-release unreadable") };
        var report = await ProjectPrerequisites.CheckAsync(root, seams);
        Assert.Equal("unknown", report.Platform);
        Assert.Equal(ProjectPrerequisiteState.Blocked, report.State);
        Assert.Contains(report.Problems, p => p.ToolKey == "go" && p.Status == PrerequisiteProbeStatus.Incompatible && p.Guidance.Command is null);
        Assert.Contains(report.Problems, p => p.ToolKey == "cargo" && p.Status == PrerequisiteProbeStatus.Incompatible && p.Guidance.DownloadUrl.StartsWith("https://"));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ProjectPrerequisites.CheckAsync(root, new Fake(AllTools).Seams(), cts.Token));
    }
}

// Job 75a part 2: the shared launch guard. A fake tool check decides; workers are counted, never real.
public sealed class OrchestratorPrerequisiteGuardTests : IDisposable
{
    readonly string dir = ProjectWorkspace.LinkedWorkspace(Directory.CreateTempSubdirectory("pw-guard-").FullName)!;
    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    ProjectPrerequisiteReport tools = Ready;
    Func<string?, CancellationToken, Task<ProjectPrerequisiteReport>>? checkOverride;
    OrchestratorLeadQuestions.ILeadModelAdapter? askModel;
    readonly List<string?> checks = [];
    readonly List<JsonObject> spawned = [];

    sealed class LeadAdapter(Func<OrchestratorLeadQuestions.LeadAskInvocation, ValueTask<OrchestratorLeadQuestions.LeadSpokenResponse>> onAsk)
        : OrchestratorLeadQuestions.ILeadModelAdapter
    {
        public ValueTask<OrchestratorLeadQuestions.LeadSpokenResponse> AskModelAsync(
            OrchestratorLeadQuestions.LeadAskInvocation invocation, CancellationToken cancellationToken = default)
            => onAsk(invocation);
    }

    static readonly ProjectPrerequisiteReport Ready = new(null, ProjectPrerequisiteState.Ready, [], [], "linux", "t");
    static readonly ProjectPrerequisiteReport Missing = new(null, ProjectPrerequisiteState.Blocked,
        [new PrerequisiteToolReport("dotnet", PrerequisiteProbeStatus.Missing, ["App/App.csproj"], "net10.0", null, "executable-missing",
            new PrerequisiteInstallGuidance("sudo apt install dotnet-sdk-10.0", "https://dotnet.microsoft.com/download/dotnet", "install-then-check-again"))],
        [], "linux", "t");
    static readonly ProjectPrerequisiteReport Unknown = new(null, ProjectPrerequisiteState.Unknown, [],
        [new DiscoveryIssue(DiscoveryIssueKind.MalformedManifest, "package.json", "invalid_json")], "linux", "t");

    static JsonObject Model(string id, string provider) => new()
    {
        ["id"] = id, ["provider"] = provider, ["cli"] = id, ["label"] = id, ["plan"] = provider,
        ["enabled"] = true, ["available"] = true, ["cost"] = 1, ["limit"] = 100, ["remaining"] = 100,
        ["workerEligible"] = true, ["capabilities"] = new JsonObject { ["canCode"] = true, ["canUseTools"] = true },
        ["roles"] = new JsonObject { ["worker"] = true, ["verifier"] = true }
    };

    Orchestrator Create(string kind = "implementation", List<(string, JsonObject)>? starts = null) => Orchestrator.Create(new OrchestratorOptions
    {
        Dir = dir, Phase2 = true, SessionId = "guard", Attempts = AttemptEngine.Create(Path.Combine(dir, ".attempts")),
        Models = new JsonArray(Model("gpt-6-luna", "codex"), Model("claude-fable-5-2", "claude")),
        ReadPlan = _ => Task.FromResult(new NotebookPlan([new NotebookProject("a", "A", dir,
            Revisions: [new NotebookRevision("Build a page", Id: "1")],
            Tasks: starts is not null ? null : [new NotebookTask("job", "Create index.html", Detail: "Create index.html", Status: "running",
                ExecutionVersion: 2, Source: "chat", Raw: new JsonObject { ["kind"] = kind })])])),
        Now = () => "2026-01-01T00:00:00.000Z", IsProcessAlive = _ => false, KillWorker = _ => false,
        SpawnWorker = info => { lock (spawned) spawned.Add(info); return new JsonObject { ["pid"] = 4242 }; },
        InspectFolder = _ => new JsonObject { ["git"] = false, ["dirty"] = new JsonArray(), ["fileCount"] = 0, ["names"] = new JsonArray() },
        CheckPrerequisites = (folder, ct) =>
        {
            lock (checks) checks.Add(folder);
            return checkOverride is not null ? checkOverride(folder, ct) : Task.FromResult(tools);
        },
        AskModel = askModel,
        ApplyStart = starts is null ? null : (projectId, options, _) => { starts.Add((projectId, options)); return ValueTask.FromResult(new JsonObject { ["ok"] = true }); },
        PrepareTask = (_, _) => ValueTask.FromResult(new JsonObject { ["ok"] = true })
    });

    static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";

    async Task<(Orchestrator Root, string MegaId)> Proposed()
    {
        var root = Create();
        await root.TickAsync("a");
        var mega = root.Bridge.Find("a", "job");
        Assert.True(mega is not null, Text(root.EntryRow("a")["doing"]));
        return (root, Text(mega!["id"]));
    }

    [Fact]
    public async Task Approval_with_missing_tools_spawns_nothing_keeps_the_proposal_and_check_again_does_not_launch()
    {
        var (root, megaId) = await Proposed();
        tools = Missing;
        var refused = await root.ApproveAsync("a", megaId);
        Assert.False(refused.Ok);
        Assert.Contains("dotnet is missing", refused.Reason);
        Assert.Contains("Nothing was started", refused.Reason);
        Assert.Equal("blocked", Text(refused.Details?["prerequisites"]?["state"]));
        Assert.Equal("READY_FOR_APPROVAL", Text(root.Bridge.Target("a", megaId)["status"]));
        Assert.Equal("sudo apt install dotnet-sdk-10.0", Text(root.EntryRow("a")["prerequisites"]?["problems"]?[0]?["installCommand"]));
        Assert.Contains(dir, checks);
        Assert.Empty(spawned);
        // The next start of Planwharf does not repeat what this one found (owner, 23 December 2026).
        Assert.Null(Create().EntryRow("a")["prerequisites"]);

        // Check again after the owner installed the tool: the block clears, nothing starts by itself.
        tools = Ready;
        var again = await root.CheckPrerequisitesAgainAsync("a");
        Assert.True(again["ready"]!.GetValue<bool>());
        Assert.Null(root.EntryRow("a")["prerequisites"]);
        Assert.Equal("READY_FOR_APPROVAL", Text(root.Bridge.Target("a", megaId)["status"]));
        Assert.Empty(spawned);

        // The same proposal is then approved once and the crew starts.
        var approved = await root.ApproveAsync("a", megaId);
        Assert.True(approved.Ok, approved.Reason);
        // The approval's own tick dispatches; each step starts once.
        Assert.NotEmpty(spawned);
        Assert.Equal(spawned.Count, spawned.Select(s => Text(s["subTaskId"])).Distinct().Count());
    }

    [Fact]
    public async Task Unknown_tools_block_like_missing_ones_and_chat_approval_says_why()
    {
        var (root, megaId) = await Proposed();
        tools = Unknown;
        var refused = await root.ApproveAsync("a", megaId);
        Assert.False(refused.Ok);
        Assert.Contains("could not read package.json", refused.Reason);
        var chat = await root.AskAsync("approve", "a");
        Assert.Contains("could not approve", Text(chat["answer"]));
        Assert.Equal("READY_FOR_APPROVAL", Text(root.Bridge.Target("a", megaId)["status"]));
        Assert.Empty(spawned);
    }

    [Fact]
    public async Task Dispatch_checks_again_before_spawn_and_waits_until_check_again()
    {
        var (root, megaId) = await Proposed();
        // An approval that did not come through ApproveAsync (autonomy, a restart): the dispatch is the last guard.
        tools = Missing;
        root.Bridge.Approve("a", megaId, JsonValue.Create("autonomy-setting"));
        await root.TickAsync("a");
        Assert.Empty(spawned);
        var subs = (root.Store["execution"]?["subTasks"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(sub => Text(sub["megaTaskId"]) == megaId).ToList();
        Assert.Contains(subs, sub => Text(sub["status"]) == "PENDING" && Text(sub["waitingFor"]).Contains("dotnet is missing"));
        Assert.DoesNotContain(subs, sub => Text(sub["status"]) is "RUNNING" or "BLOCKED" or "FAILED");
        Assert.DoesNotContain(subs, sub => sub["attemptIds"] is JsonArray { Count: > 0 });
        // A second tick reuses the recent result: still nothing.
        await root.TickAsync("a");
        Assert.Empty(spawned);

        tools = Ready;
        await root.CheckPrerequisitesAgainAsync("a");
        await root.TickAsync("a");
        Assert.NotEmpty(spawned);
        Assert.Equal(spawned.Count, spawned.Select(s => Text(s["subTaskId"])).Distinct().Count());
    }

    [Fact]
    public async Task Tool_removed_after_a_passing_start_blocks_resume_and_approval()
    {
        var (root, megaId) = await Proposed();
        Assert.True((await root.CheckPrerequisitesAgainAsync("a"))["ready"]!.GetValue<bool>());
        tools = Missing;
        var resumed = await root.ResumeAsync("a");
        Assert.False(resumed.Ok);
        Assert.Contains("dotnet is missing", resumed.Reason);
        var order = await root.RunOrderAsync(new LifecycleOrder("approve", "a", "A") { MegaTaskId = megaId });
        Assert.False(order["ok"]!.GetValue<bool>());
        Assert.Equal("READY_FOR_APPROVAL", Text(root.Bridge.Target("a", megaId)["status"]));
        Assert.Empty(spawned);
    }

    [Fact]
    public async Task Research_approval_and_resume_are_not_held_by_project_tools()
    {
        var root = Create(kind: "research");
        tools = Missing;
        await root.TickAsync("a");
        var mega = root.Bridge.Find("a", "job");
        var approved = await root.ApproveAsync("a", mega is null ? null : Text(mega["id"]));
        Assert.Null(approved.Details?["prerequisites"]);
        Assert.DoesNotContain("dotnet is missing", approved.Reason ?? "");
        var resumed = await root.ResumeAsync("a");
        Assert.DoesNotContain("dotnet is missing", resumed.Reason ?? "");
    }

    [Fact]
    public async Task Start_refuses_before_saving_anything()
    {
        var root = Create(starts: []);
        tools = Missing;
        var started = await root.StartAutoTaskAsync("a");
        Assert.False(started.Ok);
        Assert.Contains("dotnet is missing", started.Reason);
        Assert.Null(root.EntryRow("a")["pendingAutoStart"]);
        Assert.Null(root.EntryRow("a")["authorizedSessionId"]);
        var chat = await root.RunOrderAsync(new LifecycleOrder("start", "a", "A"));
        Assert.False(chat["ok"]!.GetValue<bool>());
        Assert.Empty(spawned);
    }

    [Fact]
    public async Task Autonomy_holds_start_without_spending_it_until_tools_are_ready()
    {
        var starts = new List<(string, JsonObject)>();
        var root = Create(starts: starts);
        root.Store["mode"] = "auto";
        Assert.True((await root.SetAutonomyAsync("a", true))["ok"]!.GetValue<bool>());
        tools = Missing;
        await root.AutonomyTickAsync();
        Assert.Empty(starts);
        Assert.NotEqual(true, root.Store["autonomy"]?["a"]?["started"]?.GetValue<bool>());
        Assert.Null(Text(root.Store["autonomy"]?["a"]?["stopReason"]) is { Length: > 0 } stop ? stop : null);
        tools = Ready;
        await root.CheckPrerequisitesAgainAsync("a");
        await root.AutonomyTickAsync();
        Assert.Single(starts);
        Assert.Empty(spawned);
    }

    [Fact]
    public async Task Autonomy_holds_direct_approval_and_blocks_tool_removed_after_start()
    {
        var (root, megaId) = await Proposed();
        root.Store["mode"] = "auto";
        Assert.True((await root.SetAutonomyAsync("a", true))["ok"]!.GetValue<bool>());
        // Simulate a real passing check with WorkspaceRoot populated, then remove the tool before approval.
        tools = Ready with { WorkspaceRoot = dir };
        Assert.True((await root.CheckPrerequisitesAgainAsync("a"))["ready"]!.GetValue<bool>());
        tools = Missing with { WorkspaceRoot = dir };

        await root.AutonomyTickAsync();
        Assert.Equal("READY_FOR_APPROVAL", Text(root.Bridge.Target("a", megaId)["status"]));
        Assert.Empty(spawned);

        // Even if the tool disappears right before worker dispatch after approval, Execution blocks SpawnWorker.
        tools = Ready with { WorkspaceRoot = dir };
        await root.CheckPrerequisitesAgainAsync("a");
        tools = Missing with { WorkspaceRoot = dir };
        var refused = await root.ApproveAsync("a", megaId);
        Assert.False(refused.Ok);
        Assert.Empty(spawned);

        // Once the owner restores the tool and presses Check again, autonomy approves, then if the tool
        // disappears right before dispatch, Execution still blocks SpawnWorker until restored again.
        tools = Ready with { WorkspaceRoot = dir };
        await root.CheckPrerequisitesAgainAsync("a");
        await root.AutonomyTickAsync();
        Assert.NotEqual("READY_FOR_APPROVAL", Text(root.Bridge.Target("a", megaId)["status"]));

        tools = Missing with { WorkspaceRoot = dir };
        await root.TickAsync("a");
        Assert.Empty(spawned);

        tools = Ready with { WorkspaceRoot = dir };
        await root.CheckPrerequisitesAgainAsync("a");
        await root.TickAsync("a");
        Assert.NotEmpty(spawned);
    }

    [Fact]
    public async Task Autonomy_approves_research_even_when_build_tools_are_missing()
    {
        var root = Create(kind: "research");
        tools = Ready;
        await root.TickAsync("a");
        var mega = root.Bridge.Find("a", "job");
        Assert.NotNull(mega);
        var megaId = Text(mega!["id"]);
        root.Store["mode"] = "auto";
        Assert.True((await root.SetAutonomyAsync("a", true))["ok"]!.GetValue<bool>());
        tools = Missing;
        await root.AutonomyTickAsync();
        Assert.NotEqual("READY_FOR_APPROVAL", Text(root.Bridge.Target("a", megaId)["status"]));
    }

    [Fact]
    public async Task Autonomy_holds_approval_if_tool_disappears_during_lead_planning_and_recovers_after_check_again()
    {
        var askCalls = 0;
        askModel = new LeadAdapter(invocation =>
        {
            askCalls++;
            if (invocation.Question.Contains("Answer with only this JSON", StringComparison.Ordinal))
                return ValueTask.FromResult(new OrchestratorLeadQuestions.LeadSpokenResponse("{\"verdict\":\"fits\",\"why\":\"small\"}"));
            // Tool disappears while the lead is planning/assigning the proposal on the first attempt.
            if (askCalls <= 2) tools = Missing with { WorkspaceRoot = dir };
            return ValueTask.FromResult(new OrchestratorLeadQuestions.LeadSpokenResponse("not json"));
        });
        var (root, megaId) = await Proposed();
        root.Store["mode"] = "auto";
        root.Store["orchestratorId"] = "gpt-6-luna";
        Assert.True((await root.SetAutonomyAsync("a", true))["ok"]!.GetValue<bool>());
        tools = Ready with { WorkspaceRoot = dir };

        await root.AutonomyTickAsync();
        Assert.True(askCalls >= 2);
        // Proposal stayed unapproved and settings.approved was not spent.
        Assert.Equal("READY_FOR_APPROVAL", Text(root.Bridge.Target("a", megaId)["status"]));
        Assert.Empty((root.Store["autonomy"]?["a"]?["approved"] as JsonArray) ?? []);
        Assert.Empty(spawned);

        tools = Ready with { WorkspaceRoot = dir };
        Assert.True((await root.CheckPrerequisitesAgainAsync("a"))["ready"]!.GetValue<bool>());
        await root.AutonomyTickAsync();
        Assert.NotEqual("READY_FOR_APPROVAL", Text(root.Bridge.Target("a", megaId)["status"]));
        await root.TickAsync("a");
        Assert.NotEmpty(spawned);
    }

    [Fact]
    public async Task Dispatch_recovery_clears_waiting_for_and_stale_next_action_once_tools_return()
    {
        var (root, megaId) = await Proposed();
        tools = Missing with { WorkspaceRoot = dir };
        root.Bridge.Approve("a", megaId, JsonValue.Create("autonomy-setting"));
        await root.TickAsync("a");
        Assert.Empty(spawned);
        var mega = root.Bridge.Target("a", megaId);
        Assert.Contains("dotnet is missing", Text(mega["nextAction"]));

        tools = Ready with { WorkspaceRoot = dir };
        await root.CheckPrerequisitesAgainAsync("a");
        await root.TickAsync("a");
        Assert.NotEmpty(spawned);
        Assert.DoesNotContain("dotnet is missing", Text(mega["nextAction"]));
        var subs = (root.Store["execution"]?["subTasks"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(sub => Text(sub["megaTaskId"]) == megaId).ToList();
        Assert.All(subs, sub => Assert.Equal("", Text(sub["waitingFor"])));
    }

    [Fact]
    public async Task Check_exception_becomes_unknown_block_add_to_work_is_guarded_and_concurrent_checks_serialize()
    {
        var (root, megaId) = await Proposed();
        checkOverride = (_, _) => throw new InvalidOperationException("probe boom");
        var refused = await root.ApproveAsync("a", megaId);
        Assert.False(refused.Ok);
        Assert.Equal("unknown", Text(refused.Details?["prerequisites"]?["state"]));
        Assert.Equal("unknown", Text(root.EntryRow("a")["prerequisites"]?["state"]));
        Assert.Empty(spawned);

        checkOverride = null;
        tools = Ready with { WorkspaceRoot = dir };
        var checkTask = root.CheckPrerequisitesAgainAsync("a");
        var approveTask = root.ApproveAsync("a", megaId);
        await Task.WhenAll(checkTask, approveTask);
        Assert.True((await checkTask)["ready"]!.GetValue<bool>());
        Assert.True((await approveTask).Ok, (await approveTask).Reason);
        var afterFirstApprove = spawned.Count;
        Assert.True(afterFirstApprove > 0);

        // Even while work is running, AddToWork cannot spawn a new step if tools disappear.
        tools = Missing with { WorkspaceRoot = dir };
        var added = await root.AddToWorkAsync("a", new JsonObject { ["addition"] = "Also fix tests" });
        Assert.True(added.Ok, added.Reason);
        Assert.Equal(afterFirstApprove, spawned.Count);
        Assert.Equal("blocked", Text(root.EntryRow("a")["prerequisites"]?["state"]));
    }
}
