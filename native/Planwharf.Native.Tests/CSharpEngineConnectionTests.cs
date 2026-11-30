using System.Diagnostics;
using System.Text.Json.Nodes;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

// Lifetime, the single writer and data ownership of the in-process engine.
// Every folder here is temporary. Nothing touches the owner's notebook, an AI program or the network.
public sealed class CSharpEngineConnectionTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "pw-csharp-engine-" + Guid.NewGuid().ToString("N"));

    public CSharpEngineConnectionTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        CSharpEngineConnection.TestDispatch = null;
        try { Directory.Delete(_root, true); } catch { /* a live handle is reported by the test that held it */ }
    }

    [Fact]
    public async Task Start_takes_ownership_of_a_new_folder_and_copies_the_starter_notebook()
    {
        await using var engine = new CSharpEngineConnection(_root);
        await engine.StartAsync("test", TimeSpan.FromSeconds(5));

        Assert.True(File.Exists(engine.PlanFile));
        var plan = JsonNode.Parse(File.ReadAllText(engine.PlanFile)) as JsonObject;
        Assert.Equal(2, plan!["schema"]!.GetValue<int>());
        var owner = ReadLock(engine);
        Assert.Equal(Environment.ProcessId, owner["pid"]!.GetValue<int>());
        Assert.False(string.IsNullOrEmpty(owner["ownerId"]!.GetValue<string>()));
        Assert.Equal(Path.GetFullPath(engine.PlanFile), owner["planFile"]!.GetValue<string>());
        Assert.False(owner.ContainsKey("url"));
        Assert.NotNull(engine.Orchestrator);
    }

    [Fact]
    public async Task Start_refuses_a_live_owner_including_one_with_a_url()
    {
        var folder = Path.Combine(_root, "held");
        Directory.CreateDirectory(Path.Combine(folder, ".attempts-plan"));
        var plan = Path.Combine(folder, "plan.json");
        File.WriteAllText(plan, "{}");
        var owner = new JsonObject
        {
            ["pid"] = Environment.ProcessId,
            ["ownerId"] = "other-owner",
            ["planFile"] = Path.GetFullPath(plan),
            ["url"] = "http://127.0.0.1:9"
        };
        var lockFile = Path.Combine(folder, ".attempts-plan", "app-instance.json");
        File.WriteAllText(lockFile, owner.ToJsonString());
        var before = File.ReadAllText(lockFile);

        var engine = new CSharpEngineConnection(folder);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => engine.StartAsync("test", TimeSpan.FromSeconds(2)));

        Assert.Equal(CSharpEngineConnection.AlreadyUsingMessage, error.Message);
        Assert.Equal(before, File.ReadAllText(lockFile));
    }

    [Fact]
    public async Task Start_replaces_a_dead_owner_and_keeps_malformed_evidence()
    {
        var folder = Path.Combine(_root, "stale");
        Directory.CreateDirectory(Path.Combine(folder, ".attempts-plan"));
        var lockFile = Path.Combine(folder, ".attempts-plan", "app-instance.json");
        File.WriteAllText(lockFile, "not json");
        File.SetLastWriteTimeUtc(lockFile, DateTime.UtcNow.AddMinutes(-5));

        await using var engine = new CSharpEngineConnection(folder);
        await engine.StartAsync("test", TimeSpan.FromSeconds(5));

        Assert.True(Directory.GetFiles(Path.GetDirectoryName(lockFile)!, "app-instance.json.invalid-*").Length > 0);
        var owner = ReadLock(engine);
        Assert.NotEqual("not json", File.ReadAllText(engine.AttemptsFolder + Path.DirectorySeparatorChar + "app-instance.json"));
        Assert.Equal(Environment.ProcessId, owner["pid"]!.GetValue<int>());
    }

    [Fact]
    public async Task Writes_run_in_order_nested_work_runs_inside_and_a_failure_does_not_stick()
    {
        await using var engine = await Started();
        var order = new List<int>();
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = engine.InWriteQueueAsync(async () =>
        {
            order.Add(1);
            entered.TrySetResult();
            await hold.Task;
            await engine.InWriteQueueAsync<int>(async () => { order.Add(2); return 0; });
            order.Add(3);
            return 0;
        });
        await entered.Task;
        var second = engine.InWriteQueueAsync<int>(async () => { order.Add(4); return 0; });
        var failed = engine.InWriteQueueAsync<int>(() => Task.FromException<int>(new InvalidOperationException("disk full")));
        hold.TrySetResult();

        await first;
        await second;
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await failed);
        var after = await engine.InWriteQueueAsync<int>(() => Task.FromResult(7));

        Assert.Equal([1, 2, 3, 4], order);
        Assert.Equal(7, after);
    }

    [Fact]
    public async Task Start_refuses_a_live_planwharf_image_and_does_not_kill_it()
    {
        var folder = Path.Combine(_root, "image-owner");
        var process = StartLiveImage();
        WriteOwner(folder, process.Id, "image-owner", "http://127.0.0.1:9");
        var lockFile = Path.Combine(folder, ".attempts-plan", "app-instance.json");
        var before = File.ReadAllText(lockFile);
        try
        {
            var engine = new CSharpEngineConnection(folder);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => engine.StartAsync("test", TimeSpan.FromSeconds(3)));
            Assert.Equal(CSharpEngineConnection.AlreadyUsingMessage, error.Message);
            Assert.Equal(before, File.ReadAllText(lockFile));
            Assert.False(process.HasExited);
        }
        finally { Stop(process); }
    }

    [Fact]
    public async Task Start_replaces_a_dead_pid_and_a_live_process_that_is_not_planwharf()
    {
        var deadFolder = Path.Combine(_root, "dead");
        WriteOwner(deadFolder, ExitedPid(), "dead-owner", null);
        await using (var engine = new CSharpEngineConnection(deadFolder))
        {
            await engine.StartAsync("test", TimeSpan.FromSeconds(5));
            var owner = ReadLock(engine);
            Assert.Equal(Environment.ProcessId, owner["pid"]!.GetValue<int>());
            Assert.NotEqual("dead-owner", owner["ownerId"]!.GetValue<string>());
        }

        var folder = Path.Combine(_root, "foreign");
        var process = StartForeign();
        try
        {
            WriteOwner(folder, process.Id, "foreign-owner", "http://127.0.0.1:9");
            var lockFile = Path.Combine(folder, ".attempts-plan", "app-instance.json");
            var before = File.ReadAllText(lockFile);
            var engine = new CSharpEngineConnection(folder);
            if (OperatingSystem.IsMacOS())
            {
                var error = await Assert.ThrowsAsync<InvalidOperationException>(() => engine.StartAsync("test", TimeSpan.FromSeconds(3)));
                Assert.Equal(CSharpEngineConnection.AlreadyUsingMessage, error.Message);
                Assert.Equal(before, File.ReadAllText(lockFile));
            }
            else
            {
                await engine.StartAsync("test", TimeSpan.FromSeconds(5));
                Assert.Equal(Environment.ProcessId, ReadLock(engine)["pid"]!.GetValue<int>());
                await engine.DisposeAsync();
            }
            Assert.False(process.HasExited);
        }
        finally { Stop(process); }
    }

    [Fact]
    public async Task Cancellation_leaves_a_started_write_running_and_does_not_block_the_queue()
    {
        await using var engine = await Started();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = 0;
        CSharpEngineConnection.TestDispatch = (_, services, _) =>
            services.InWriteQueueAsync(async () =>
            {
                entered.TrySetResult();
                await release.Task;
                Interlocked.Exchange(ref finished, 1);
                return new EngineReply(200, "{}");
            });
        using var cts = new CancellationTokenSource();
        var send = engine.SendAsync("POST", "/api/orchestrator/stop", "{}", cts.Token);
        await entered.Task;
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => send);
        Assert.Equal(0, Volatile.Read(ref finished));

        using var queued = new CancellationTokenSource();
        queued.Cancel();
        var skipped = engine.InWriteQueueAsync<int>(() => Task.FromResult(1), queued.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => skipped);

        release.TrySetResult();
        var until = DateTime.UtcNow.AddSeconds(5);
        while (Volatile.Read(ref finished) == 0 && DateTime.UtcNow < until) await Task.Delay(10);
        Assert.Equal(1, Volatile.Read(ref finished));
        var next = engine.InWriteQueueAsync<int>(() => Task.FromResult(5));
        var done = await Task.WhenAny(next, Task.Delay(2000));
        Assert.Same(next, done);
        Assert.Equal(5, await next);
    }

    [Fact]
    public async Task Timeout_waits_for_an_active_write_and_a_read_times_out_without_waiting()
    {
        await using var engine = await Started();
        engine.RequestTimeout = TimeSpan.FromMilliseconds(80);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = 0;
        CSharpEngineConnection.TestDispatch = (_, services, _) =>
            services.InWriteQueueAsync(async () =>
            {
                entered.TrySetResult();
                await release.Task;
                Interlocked.Exchange(ref finished, 1);
                return new EngineReply(200, "{}");
            });
        var send = engine.SendAsync("POST", "/api/note", "{}");
        await entered.Task;
        var early = await Task.WhenAny(send, Task.Delay(200));
        Assert.NotSame(send, early);
        release.TrySetResult();
        var error = await Assert.ThrowsAsync<TimeoutException>(() => send);
        Assert.Contains("Planwharf did not answer within", error.Message);
        Assert.Equal(1, Volatile.Read(ref finished));

        var readEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CSharpEngineConnection.TestDispatch = async (_, _, _) =>
        {
            readEntered.TrySetResult();
            await Task.Delay(TimeSpan.FromSeconds(10));
            return new EngineReply(200, "{}");
        };
        var started = Stopwatch.StartNew();
        var read = engine.SendAsync("GET", "/api/orchestrator", null);
        await readEntered.Task;
        var timedOut = await Assert.ThrowsAsync<TimeoutException>(() => read);
        Assert.Contains("Planwharf did not answer within", timedOut.Message);
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task Send_maps_statuses_and_returns_a_dispatch_reply_unchanged()
    {
        await using var engine = await Started();
        var called = 0;
        CSharpEngineConnection.TestDispatch = (_, _, _) =>
        {
            called++;
            return Task.FromResult(new EngineReply(200, "{\"ok\":true}"));
        };
        var bad = await engine.SendAsync("POST", "/api/x", "{");
        Assert.Equal(0, called);
        Assert.Equal(400, bad.StatusCode);
        Assert.Equal("Request unreadable.", Field(bad, "error"));

        await AssertMapped(engine, new ArgumentException("Missing project."), 400, "error", "Missing project.");
        await AssertMapped(engine, new KeyNotFoundException("No such project."), 404, "error", "No such project.");
        await AssertMapped(engine, new EngineStatusException(409, "Confirm the resume.", "reason"), 409, "reason", "Confirm the resume.");
        await AssertMapped(engine, new EngineStatusException(413, "Request body too large."), 413, "error", "Request body too large.");
        await AssertMapped(engine, new InvalidOperationException("disk full"), 500, "error", "Failed to read or save file. No revision was added.");

        CSharpEngineConnection.TestDispatch = (_, _, _) => Task.FromException<EngineReply>(new OperationCanceledException());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.SendAsync("GET", "/api/x", null));

        const string resume = "{\"requiresConfirmation\":true}";
        CSharpEngineConnection.TestDispatch = (_, _, _) => Task.FromResult(new EngineReply(409, resume));
        var same = await engine.SendAsync("POST", "/api/orchestrator/resume", "{}");
        Assert.Equal(409, same.StatusCode);
        Assert.Equal(resume, same.Body);

        CSharpEngineConnection.TestDispatch = null;
        var missing = await engine.SendAsync("GET", "/api/not-here", null);
        Assert.Equal(404, missing.StatusCode);
        Assert.Equal("Resource unavailable.", Field(missing, "error"));

        var notPorted = await engine.SendAsync("GET", "/api/settings", null);
        Assert.Equal(501, notPorted.StatusCode);
        Assert.Contains("GET", notPorted.Body);
        Assert.Contains("/api/settings", notPorted.Body);
    }

    [Fact]
    public void Factory_csharp_returns_the_in_process_connection_for_the_resolved_folder()
    {
        var previous = EngineFactory.CSharpConnectionFactory;
        try
        {
            EngineFactory.CSharpConnectionFactory = folder => new CSharpEngineConnection(folder);
            var connection = EngineFactory.Create("csharp", _root);
            var engine = Assert.IsType<CSharpEngineConnection>(connection);
            Assert.Equal(Path.GetFullPath(_root), engine.DataFolder);
            Assert.EndsWith("plan.json", engine.PlanFile);
        }
        finally { EngineFactory.CSharpConnectionFactory = previous; }
    }

    [Fact]
    public async Task Shutdown_drains_the_write_shuts_down_then_releases_the_lock()
    {
        var engine = await Started();
        var lockFile = Path.Combine(engine.AttemptsFolder, "app-instance.json");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var write = engine.InWriteQueueAsync<int>(async () =>
        {
            entered.TrySetResult();
            await release.Task;
            return 1;
        });
        await entered.Task;
        var dispose = engine.DisposeAsync();
        await Task.Delay(50);
        Assert.False(dispose.IsCompleted);
        Assert.Equal(["stop"], engine.LifetimeTrace);
        release.TrySetResult();
        Assert.Equal(1, await write);
        await dispose;
        Assert.Equal(["stop", "drain", "shutdown", "release"], engine.LifetimeTrace);
        Assert.False(File.Exists(lockFile));
        await engine.DisposeAsync();
        Assert.Equal(["stop", "drain", "shutdown", "release"], engine.LifetimeTrace);
    }

    [Fact]
    public async Task Dispose_keeps_the_lock_when_shutdown_times_out_or_the_owner_changed()
    {
        var timed = await Started();
        var lockFile = Path.Combine(timed.AttemptsFolder, "app-instance.json");
        timed.ShutdownTimeout = TimeSpan.FromMilliseconds(40);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var write = timed.InWriteQueueAsync<int>(async () =>
        {
            entered.TrySetResult();
            await release.Task;
            return 1;
        });
        await entered.Task;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => timed.DisposeAsync().AsTask());
        Assert.Equal(CSharpEngineConnection.AlreadyUsingMessage, error.Message);
        Assert.Contains("timeout", timed.LifetimeTrace);
        Assert.DoesNotContain("release", timed.LifetimeTrace);
        Assert.True(File.Exists(lockFile));
        release.TrySetResult();
        Assert.Equal(1, await write);
        await timed.DisposeAsync();
        Assert.True(File.Exists(lockFile));

        var changed = await Started();
        var changedLock = Path.Combine(changed.AttemptsFolder, "app-instance.json");
        var owner = ReadLock(changed);
        owner["ownerId"] = "someone-else";
        File.WriteAllText(changedLock, owner.ToJsonString());
        var kept = await Assert.ThrowsAsync<InvalidOperationException>(() => changed.DisposeAsync().AsTask());
        Assert.Equal(CSharpEngineConnection.AlreadyUsingMessage, kept.Message);
        Assert.Contains("kept-lock", changed.LifetimeTrace);
        Assert.DoesNotContain("release", changed.LifetimeTrace);
        Assert.Equal("someone-else", ReadLock(changed)["ownerId"]!.GetValue<string>());

        var uncertain = await Started();
        var uncertainLock = Path.Combine(uncertain.AttemptsFolder, "app-instance.json");
        File.WriteAllText(uncertainLock, "[]");
        var blocked = await Assert.ThrowsAsync<InvalidOperationException>(() => uncertain.DisposeAsync().AsTask());
        Assert.Equal(CSharpEngineConnection.AlreadyUsingMessage, blocked.Message);
        Assert.Equal("[]", File.ReadAllText(uncertainLock));
    }

    [Fact]
    public async Task Send_before_start_reports_not_answering_and_does_not_dispatch()
    {
        var folder = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        await using var engine = new CSharpEngineConnection(folder);
        var dispatched = 0;
        CSharpEngineConnection.TestDispatch = (_, _, _) => { dispatched++; return Task.FromResult(new EngineReply(200, "{}")); };

        // No StartAsync: the engine has no orchestrator and must refuse rather than touch the folder.
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.SendAsync("GET", "/api/orchestrator", null));
        Assert.Equal(0, dispatched);
        Assert.False(File.Exists(Path.Combine(folder, ".attempts-plan", "app-instance.json")));
    }

    [Fact]
    public async Task Start_is_idempotent_and_keeps_one_owner()
    {
        await using var engine = await Started();
        var first = engine.Orchestrator;
        var owner = ReadLock(engine);
        var ownerId = owner["ownerId"]!.GetValue<string>();

        // A second StartAsync must be a no-op: no new lock, no new orchestrator, no exception.
        await engine.StartAsync("test", TimeSpan.FromSeconds(5));

        Assert.Same(first, engine.Orchestrator);
        Assert.Equal(ownerId, ReadLock(engine)["ownerId"]!.GetValue<string>());
    }

    [Fact]
    public async Task Concurrent_writers_never_overlap_and_all_complete()
    {
        await using var engine = await Started();
        var inside = 0;
        var overlap = 0;
        var completed = 0;

        async Task<int> Mutate()
        {
            return await engine.InWriteQueueAsync(async () =>
            {
                if (Interlocked.Increment(ref inside) != 1) Interlocked.Increment(ref overlap);
                await Task.Yield();
                await Task.Delay(1);
                Interlocked.Decrement(ref inside);
                Interlocked.Increment(ref completed);
                return 0;
            });
        }

        var writers = Enumerable.Range(0, 25).Select(_ => Task.Run(Mutate)).ToArray();
        await Task.WhenAll(writers);

        Assert.Equal(0, Volatile.Read(ref overlap));
        Assert.Equal(25, Volatile.Read(ref completed));
        // The single-writer gate is free again after the burst.
        Assert.Equal(99, await engine.InWriteQueueAsync(() => Task.FromResult(99)));
    }

    static JsonObject ReadLock(CSharpEngineConnection engine)
    {
        var file = Path.Combine(engine.AttemptsFolder, "app-instance.json");
        return (JsonObject)JsonNode.Parse(File.ReadAllText(file))!;
    }

    async Task<CSharpEngineConnection> Started()
    {
        var folder = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        var engine = new CSharpEngineConnection(folder);
        await engine.StartAsync("test", TimeSpan.FromSeconds(5));
        return engine;
    }

    async Task AssertMapped(CSharpEngineConnection engine, Exception error, int status, string field, string message)
    {
        CSharpEngineConnection.TestDispatch = (_, _, _) => Task.FromException<EngineReply>(error);
        var reply = await engine.SendAsync("POST", "/api/orchestrator/stop", "{}");
        Assert.Equal(status, reply.StatusCode);
        Assert.Equal(message, Field(reply, field));
        var body = (JsonObject)JsonNode.Parse(reply.Body)!;
        Assert.False(body.ContainsKey(field == "error" ? "reason" : "error"));
    }

    static string Field(EngineReply reply, string field)
    {
        var body = (JsonObject)JsonNode.Parse(reply.Body)!;
        return body[field]!.GetValue<string>();
    }

    static void WriteOwner(string folder, int pid, string ownerId, string? url)
    {
        Directory.CreateDirectory(Path.Combine(folder, ".attempts-plan"));
        var plan = Path.Combine(folder, "plan.json");
        if (!File.Exists(plan)) File.WriteAllText(plan, "{}");
        var owner = new JsonObject
        {
            ["pid"] = pid,
            ["ownerId"] = ownerId,
            ["planFile"] = Path.GetFullPath(plan)
        };
        if (url is not null) owner["url"] = url;
        File.WriteAllText(Path.Combine(folder, ".attempts-plan", "app-instance.json"), owner.ToJsonString());
    }

    Process StartLiveImage()
    {
        ProcessStartInfo info;
        if (OperatingSystem.IsWindows())
        {
            var dir = Path.Combine(_root, "image");
            Directory.CreateDirectory(dir);
            var exe = Path.Combine(dir, "Planwharf.exe");
            if (!File.Exists(exe)) File.Copy(Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe", exe);
            info = new ProcessStartInfo(exe, "/c ping -n 30 127.0.0.1")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
        }
        else if (OperatingSystem.IsMacOS() || !File.Exists("/bin/sleep"))
        {
            info = new ProcessStartInfo("/bin/sleep", "30") { UseShellExecute = false };
        }
        else
        {
            var dir = Path.Combine(_root, "node-bin");
            Directory.CreateDirectory(dir);
            var exe = Path.Combine(dir, "sleep");
            if (!File.Exists(exe))
            {
                File.Copy("/bin/sleep", exe);
                File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            }
            info = new ProcessStartInfo(exe, "30") { UseShellExecute = false };
        }
        return Process.Start(info) ?? throw new InvalidOperationException("Could not start a live owner process.");
    }

    static Process StartForeign()
    {
        var info = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe", "/c ping -n 30 127.0.0.1")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
            : new ProcessStartInfo("/bin/sleep", "30") { UseShellExecute = false };
        return Process.Start(info) ?? throw new InvalidOperationException("Could not start a foreign process.");
    }

    static int ExitedPid()
    {
        var info = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe", "/c exit 0") { CreateNoWindow = true, UseShellExecute = false }
            : new ProcessStartInfo("/bin/sh", "-c true") { UseShellExecute = false };
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start a process.");
        process.WaitForExit(5000);
        return process.Id;
    }

    static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            process.WaitForExit(5000);
        }
        catch { /* the assertion already recorded whether the connection killed it */ }
        finally { process.Dispose(); }
    }
}
