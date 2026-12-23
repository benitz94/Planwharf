using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Engine.Tests;

public sealed class LocalServerTests : IDisposable
{
    readonly string _home = Directory.CreateTempSubdirectory("pw-local-server-").FullName;
    readonly int _port;

    public LocalServerTests()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        _port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        LocalServer.TestPlace.Value = ("http://127.0.0.1:" + _port, _home);
    }

    public void Dispose()
    {
        LocalServer.TestPlace.Value = null;
        Directory.Delete(_home, true);
    }

    void Install(string script)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_home, ".magnitude", "bin")).FullName;
        var file = Path.Combine(folder, "magnitude");
        File.WriteAllText(file, "#!/bin/sh\n" + script);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, (UnixFileMode)0b111_101_101);
    }

    [Fact]
    public async Task Without_Magnitude_it_says_so()
    {
        Assert.Equal(LocalServer.Missing, await LocalServer.StateAsync());
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => LocalServer.TurnOnAsync(TimeSpan.FromSeconds(1)));
        Assert.Contains("not installed", error.Message);
    }

    static string Models(string rows) => "{\"object\":\"list\",\"data\":[" + rows.Trim() + "]}";

    // A real program that answers /health, started and stopped as Magnitude is.
    [Fact]
    public async Task It_turns_on_stays_on_and_turns_off()
    {
        if (!OperatingSystem.IsLinux()) return;
        Install($"""
            mkdir -p "{_home}/web/inference/v1" && : > "{_home}/web/health"
            echo '{Models("")}' > "{_home}/web/inference/v1/models"
            (sleep 2; echo '{Models(""" {"id":"qwen"} """)}' > "{_home}/web/inference/v1/models") &
            python3 -m http.server {_port} --bind 127.0.0.1 --directory "{_home}/web" &
            child=$!
            trap 'kill $child; echo stopped > "{_home}/stopped"; exit 0' TERM
            wait $child
            """);
        Assert.Equal(LocalServer.Off, await LocalServer.StateAsync());
        try
        {
            Assert.Equal(LocalServer.On, await LocalServer.TurnOnAsync(TimeSpan.FromSeconds(20)));
            // On means its models are there too: read too early, the list was empty and they left Team (22 December 2026).
            var found = await LocalModels.DiscoverAsync(new JsonObject { ["baseUrl"] = "http://127.0.0.1:" + _port });
            Assert.Single(found["models"]!.AsArray());
            Assert.Equal(LocalServer.On, await LocalServer.StateAsync());
            Assert.Equal(LocalServer.On, await LocalServer.TurnOnAsync(TimeSpan.FromSeconds(1)));
        }
        finally { await LocalServer.TurnOffAsync(TimeSpan.FromSeconds(10)); }
        Assert.Equal(LocalServer.Off, await LocalServer.StateAsync());
        Assert.True(File.Exists(Path.Combine(_home, "stopped")));
    }

    // Owner, 23 December 2026: memory ran out, Linux ended the model and closed Planwharf with it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Memory_running_out_ends_the_server_first_and_not_Planwharf(bool systemd)
    {
        if (!OperatingSystem.IsLinux()) return;
        Install("echo \"serving $1 $(cat /proc/self/oom_score_adj)\"\n");
        // Stands in for systemd: it runs what comes after its options, or answers that it cannot.
        var tools = Directory.CreateDirectory(Path.Combine(_home, "tools")).FullName;
        var run = Path.Combine(tools, "systemd-run");
        File.WriteAllText(run, systemd ? "#!/bin/sh\n[ \"$2\" = --scope ] || exit 1\nshift 4\n[ \"$1\" = true ] || echo own scope\nexec \"$@\"\n" : "#!/bin/sh\nexit 1\n");
        File.SetUnixFileMode(run, (UnixFileMode)0b111_101_101);
        var log = Path.Combine(_home, "serve.log");
        var start = new System.Diagnostics.ProcessStartInfo("/bin/sh", ["-c", LocalServer.LaunchScript.ReplaceLineEndings("\n"), Path.Combine(_home, ".magnitude", "bin", "magnitude"), log]);
        start.Environment["PATH"] = tools + ":" + Environment.GetEnvironmentVariable("PATH");
        using var process = System.Diagnostics.Process.Start(start)!;
        await process.WaitForExitAsync();
        Assert.Equal((systemd ? "own scope\n" : "") + "serving serve 500\n", await File.ReadAllTextAsync(log));
    }

    [Fact]
    public async Task A_start_that_fails_gives_the_programs_own_words()
    {
        if (!OperatingSystem.IsLinux()) return;
        Install("echo 'port already taken' >&2\nexit 1\n");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => LocalServer.TurnOnAsync(TimeSpan.FromSeconds(10)));
        Assert.Contains("port already taken", error.Message);
    }

    [Theory]
    [InlineData(true, "/home/a/.magnitude/bin/magnitude", "serve")]
    [InlineData(true, "magnitude", "serve")]
    [InlineData(true, "/bin/sh", "/home/a/.magnitude/bin/magnitude", "serve")]
    [InlineData(false, "/home/a/.magnitude/bin/magnitude", "models", "list")]
    [InlineData(false, "nano", "magnitude", "serve")]
    [InlineData(false, "/bin/sh", "-c", "magnitude serve")]
    [InlineData(false, "/usr/bin/other", "serve")]
    public void Only_the_server_itself_is_stopped(bool server, params string[] words) =>
        Assert.Equal(server, LocalServer.IsServer(words, "/home/a", true));

    [Theory]
    [InlineData("local", "RUNNING", true)]
    [InlineData("local", "DONE", false)]
    [InlineData("claude", "RUNNING", false)]
    public void A_local_step_at_work_is_seen(string provider, string status, bool working) =>
        Assert.Equal(working, LocalServer.Working(new JsonObject { ["execution"] = new JsonObject { ["subTasks"] = new JsonArray(new JsonObject { ["provider"] = provider, ["status"] = status }) } }));

    [Theory]
    [InlineData("codex-cli 0.171.0\n", "0.171.0")]
    [InlineData("codex-cli 0.90.0", "0.162.1")]
    [InlineData("", "0.162.1")]
    public void Codex_is_asked_for_what_its_installed_version_can_run(string said, string version) =>
        Assert.Equal(version, ProviderAdapters.CodexVersion(said).ToString());
}
