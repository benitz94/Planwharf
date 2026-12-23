using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Text.Json.Nodes;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

// Lifetime, the single writer and data ownership of the in-process engine.
// Every folder here is temporary. Nothing touches the owner's notebook, an AI program or the network.
public sealed partial class CSharpEngineConnectionTests : IDisposable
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

        var notPorted = engine.NotPorted("GET", "/api/example");
        Assert.Equal(501, notPorted.StatusCode);
        Assert.Contains("GET", notPorted.Body);
        Assert.Contains("/api/example", notPorted.Body);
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
        Assert.False(dispose.IsCompleted);
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.SendAsync("GET", "/models.json", null));
        // Monitor wait finishes before the write queue drain.
        Assert.Equal(["stop", "monitor"], engine.LifetimeTrace);
        release.TrySetResult();
        Assert.Equal(1, await write);
        await dispose;
        Assert.Equal(["stop", "monitor", "drain", "shutdown", "release"], engine.LifetimeTrace);
        Assert.False(File.Exists(lockFile));
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.InWriteQueueAsync(() => Task.FromResult(2)));
        await engine.DisposeAsync();
        Assert.Equal(["stop", "monitor", "drain", "shutdown", "release"], engine.LifetimeTrace);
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
        Assert.IsType<TimeoutException>(error.InnerException);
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

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"ownerId\":17}")]
    public async Task Dispose_retains_malformed_ownership_evidence(string raw)
    {
        var engine = await Started();
        await engine.WaitStartupAsync(waitModels: true, waitLegacy: true);
        var lockFile = Path.Combine(engine.AttemptsFolder, "app-instance.json");
        File.WriteAllText(lockFile, raw);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => engine.DisposeAsync().AsTask());

        Assert.Equal(CSharpEngineConnection.AlreadyUsingMessage, error.Message);
        Assert.Equal(raw, File.ReadAllText(lockFile));
        Assert.Contains("shutdown", engine.LifetimeTrace);
        Assert.Contains("kept-lock", engine.LifetimeTrace);
        Assert.DoesNotContain("release", engine.LifetimeTrace);
    }

    [Fact]
    public async Task Dispose_preserves_shutdown_failure_stack_and_retains_lock()
    {
        var engine = await Started();
        await engine.WaitStartupAsync(waitModels: true, waitLegacy: true);
        MakeShutdownPersistenceFail(engine);
        var lockFile = Path.Combine(engine.AttemptsFolder, "app-instance.json");
        var originalLock = File.ReadAllText(lockFile);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => engine.DisposeAsync().AsTask());

        Assert.Equal(CSharpEngineConnection.AlreadyUsingMessage, error.Message);
        Assert.True(error.InnerException is IOException or UnauthorizedAccessException, error.ToString());
        Assert.Contains(nameof(OrchestratorState.Persist), error.InnerException!.StackTrace);
        Assert.Contains(nameof(Orchestrator.ShutdownAsync), error.InnerException.StackTrace);
        Assert.Equal(originalLock, File.ReadAllText(lockFile));
        Assert.Contains("uncertain", engine.LifetimeTrace);
        Assert.DoesNotContain("release", engine.LifetimeTrace);
    }

    [Fact]
    public async Task Primary_and_cleanup_failures_keep_both_original_stacks()
    {
        var engine = await Started();
        await engine.WaitStartupAsync(waitModels: true, waitLegacy: true);
        MakeShutdownPersistenceFail(engine);
        var primary = new InvalidDataException("primary request failed");

        var error = await Assert.ThrowsAsync<AggregateException>(() => WithEngineCleanupAsync(engine, () => FailPrimary(primary)));

        Assert.Collection(error.InnerExceptions,
            body =>
            {
                Assert.Same(primary, body);
                Assert.Contains(nameof(FailPrimary), body.StackTrace);
            },
            cleanup =>
            {
                Assert.IsType<InvalidOperationException>(cleanup);
                Assert.Contains(nameof(CSharpEngineConnection.DisposeAsync), cleanup.StackTrace);
                Assert.Contains(nameof(OrchestratorState.Persist), cleanup.InnerException!.StackTrace);
            });
        Assert.True(File.Exists(Path.Combine(engine.AttemptsFolder, "app-instance.json")));
    }

    static Task FailPrimary(Exception error) => throw error;

    [Fact]
    public async Task Dispose_bounds_synchronous_shutdown_and_keeps_lock_after_late_completion()
    {
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var engine = new CSharpEngineConnection(Path.Combine(_root, "blocked-shutdown"))
        {
            AppRootOverride = CreateAppRoot(new JsonObject { ["schema"] = 3, ["providers"] = new JsonArray() }),
            RefreshModelsOverride = false,
            MonitorIntervalMs = 0,
            ShutdownTimeout = TimeSpan.FromMilliseconds(100),
            IsProcessAliveOverride = _ =>
            {
                entered.TrySetResult();
                if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("Shutdown was not released.");
                return false;
            }
        };
        await engine.StartAsync("test", TimeSpan.FromSeconds(5));
        await engine.WaitStartupAsync(waitModels: true, waitLegacy: true);
        ((JsonArray)engine.Orchestrator.Store["researches"]!).Add(new JsonObject
        {
            ["id"] = "finished-research", ["status"] = "complete", ["pid"] = 17
        });
        var lockFile = Path.Combine(engine.AttemptsFolder, "app-instance.json");
        var originalLock = File.ReadAllText(lockFile);
        var dispose = engine.DisposeAsync().AsTask();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => dispose.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.IsType<TimeoutException>(error.InnerException);
            Assert.False(engine.ShutdownCompletion.IsCompleted);
            Assert.Equal(originalLock, File.ReadAllText(lockFile));
            Assert.DoesNotContain("release", engine.LifetimeTrace);
        }
        finally
        {
            release.Set();
            await engine.ShutdownCompletion.WaitAsync(TimeSpan.FromSeconds(5));
            // Observe disposal even if an earlier assertion failed.
            try { await dispose; }
            catch (InvalidOperationException) when (dispose.IsFaulted) { _ = dispose.Exception; }
        }
        await engine.DisposeAsync();
        Assert.Equal(originalLock, File.ReadAllText(lockFile));
    }

    static void MakeShutdownPersistenceFail(CSharpEngineConnection engine)
    {
        // A directory cannot be replaced by the state file, even when CI runs as root.
        var stateFile = engine.Orchestrator.State.StateFile!;
        File.Delete(stateFile);
        Directory.CreateDirectory(stateFile);
    }

    static async Task WithEngineCleanupAsync(CSharpEngineConnection engine, Func<Task> body)
    {
        Exception? bodyError = null;
        Exception? cleanupError = null;
        try { await body(); }
        catch (Exception error) { bodyError = error; }
        try { await engine.DisposeAsync(); }
        catch (Exception error) { cleanupError = error; }
        if (bodyError is not null && cleanupError is not null)
            throw new AggregateException("Test body and engine cleanup both failed", bodyError, cleanupError);
        if (bodyError is not null) ExceptionDispatchInfo.Capture(bodyError).Throw();
        if (cleanupError is not null) ExceptionDispatchInfo.Capture(cleanupError).Throw();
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

    [Fact]
    public async Task Start_sets_app_root_and_loads_models_connections_and_accounts()
    {
        var appRoot = CreateAppRoot(
            new JsonObject
            {
                ["schema"] = 3,
                ["providers"] = new JsonArray(
                    new JsonObject
                    {
                        ["id"] = "codex",
                        ["label"] = "ChatGPT",
                        ["adapter"] = "codex",
                        ["quotaPoolId"] = "ChatGPT",
                        ["enabled"] = true,
                        ["models"] = new JsonArray(
                            new JsonObject { ["id"] = "gpt-5.5", ["label"] = "GPT-5.5", ["cli"] = "gpt-5.5", ["enabled"] = true })
                    },
                    new JsonObject
                    {
                        ["id"] = "grok",
                        ["label"] = "Grok",
                        ["adapter"] = "grok",
                        ["quotaPoolId"] = "Grok",
                        ["enabled"] = true,
                        ["models"] = new JsonArray(
                            new JsonObject { ["id"] = "grok-4", ["label"] = "Grok 4", ["cli"] = "grok-4", ["enabled"] = true })
                    })
            });
        var data = Path.Combine(_root, "catalogs");
        var attempts = Path.Combine(data, ".attempts-plan");
        Directory.CreateDirectory(attempts);

        var connection = new JsonObject
        {
            ["id"] = "deepseek",
            ["label"] = "DeepSeek",
            ["adapter"] = "api",
            ["baseUrl"] = "https://api.deepseek.com/v1",
            ["authEnv"] = "DEEPSEEK_API_KEY",
            ["apiProtocol"] = "openai",
            ["modelIds"] = new JsonArray("deepseek-chat"),
            ["toolsEnabled"] = true
        };
        await File.WriteAllTextAsync(Path.Combine(attempts, "provider-connections.json"), new JsonArray(connection).ToJsonString());

        var accountsFile = Path.Combine(attempts, "accounts.json");
        var accountsRoot = Path.Combine(attempts, "accounts");
        var account = AccountFolders.AddAccount(accountsFile, accountsRoot, "codex", "codex");

        await using var engine = new CSharpEngineConnection(data)
        {
            AppRootOverride = appRoot,
            RefreshModelsOverride = false
        };
        await engine.StartAsync("test", TimeSpan.FromSeconds(5));

        Assert.Equal(appRoot, engine.AppRoot);
        Assert.False(engine.RefreshModelsEnabled);
        var providerIds = engine.Orchestrator.ProviderDefinitions.OfType<JsonObject>().Select(p => p["id"]!.GetValue<string>()).ToList();
        Assert.Contains("codex", providerIds);
        Assert.Contains("grok", providerIds);
        Assert.Contains("deepseek", providerIds);
        var clonedId = "codex@" + account.Id;
        Assert.Contains(clonedId, providerIds);

        var clonedProvider = engine.Orchestrator.ProviderDefinitions.OfType<JsonObject>().First(p => p["id"]!.GetValue<string>() == clonedId);
        Assert.Equal("codex", clonedProvider["companyId"]!.GetValue<string>());
        Assert.Equal("ChatGPT@" + account.Id, clonedProvider["quotaPoolId"]!.GetValue<string>());
        Assert.Equal(account.Folder, clonedProvider["settingsFolder"]!.GetValue<string>());
        Assert.Equal("ChatGPT account 2", clonedProvider["label"]!.GetValue<string>());

        var clonedModel = engine.LiveModels.OfType<JsonObject>().First(m => m["id"]!.GetValue<string>() == "gpt-5.5@" + account.Id);
        Assert.Equal(clonedId, clonedModel["providerId"]!.GetValue<string>());
        Assert.Equal("codex", clonedModel["companyId"]!.GetValue<string>());
        Assert.Equal("ChatGPT", clonedModel["companyPoolId"]!.GetValue<string>());
        Assert.Equal("ChatGPT@" + account.Id, clonedModel["quotaPoolId"]!.GetValue<string>());
        Assert.Equal(account.Folder, clonedModel["settingsFolder"]!.GetValue<string>());
        Assert.False(clonedModel["enabled"]!.GetValue<bool>());
        Assert.Empty(clonedModel["roles"]!.AsObject());
        Assert.Contains(engine.LiveModels.OfType<JsonObject>(), m => m["id"]!.GetValue<string>() == "deepseek:deepseek-chat");
    }

    [Fact]
    public async Task Start_rejects_invalid_or_duplicate_connections_and_releases_lock()
    {
        var appRoot = CreateAppRoot(new JsonObject
        {
            ["schema"] = 3,
            ["providers"] = new JsonArray(new JsonObject
            {
                ["id"] = "codex",
                ["label"] = "ChatGPT",
                ["adapter"] = "codex",
                ["quotaPoolId"] = "ChatGPT",
                ["models"] = new JsonArray(new JsonObject { ["id"] = "gpt-5.5", ["label"] = "GPT-5.5", ["cli"] = "gpt-5.5" })
            })
        });

        var nonArray = Path.Combine(_root, "conn-non-array");
        Directory.CreateDirectory(Path.Combine(nonArray, ".attempts-plan"));
        await File.WriteAllTextAsync(Path.Combine(nonArray, ".attempts-plan", "provider-connections.json"), "{}");
        var e1 = new CSharpEngineConnection(nonArray) { AppRootOverride = appRoot, RefreshModelsOverride = false };
        var err1 = await Assert.ThrowsAsync<InvalidOperationException>(() => e1.StartAsync("test", TimeSpan.FromSeconds(5)));
        Assert.Equal("Invalid provider connections file.", err1.Message);
        Assert.False(File.Exists(Path.Combine(nonArray, ".attempts-plan", "app-instance.json")));

        var duplicateProvider = Path.Combine(_root, "conn-dup-provider");
        Directory.CreateDirectory(Path.Combine(duplicateProvider, ".attempts-plan"));
        var dupConn = new JsonObject
        {
            ["id"] = "codex",
            ["label"] = "Duplicate",
            ["adapter"] = "api",
            ["baseUrl"] = "https://api.example.com/v1",
            ["apiProtocol"] = "openai",
            ["modelIds"] = new JsonArray("other-model"),
            ["toolsEnabled"] = true
        };
        await File.WriteAllTextAsync(Path.Combine(duplicateProvider, ".attempts-plan", "provider-connections.json"), new JsonArray(dupConn).ToJsonString());
        var e2 = new CSharpEngineConnection(duplicateProvider) { AppRootOverride = appRoot, RefreshModelsOverride = false };
        var err2 = await Assert.ThrowsAsync<InvalidOperationException>(() => e2.StartAsync("test", TimeSpan.FromSeconds(5)));
        Assert.Contains("Duplicate saved provider connection: codex", err2.Message);
        Assert.False(File.Exists(Path.Combine(duplicateProvider, ".attempts-plan", "app-instance.json")));

        var appWithCollidingModel = CreateAppRoot(new JsonObject
        {
            ["schema"] = 3,
            ["providers"] = new JsonArray(new JsonObject
            {
                ["id"] = "existing-prov",
                ["label"] = "Existing",
                ["adapter"] = "api",
                ["quotaPoolId"] = "existing",
                ["models"] = new JsonArray(new JsonObject { ["id"] = "custom:m1", ["label"] = "m1", ["cli"] = "m1" })
            })
        });
        var duplicateModel = Path.Combine(_root, "conn-dup-model");
        Directory.CreateDirectory(Path.Combine(duplicateModel, ".attempts-plan"));
        var dupModelConn = new JsonObject
        {
            ["id"] = "custom",
            ["label"] = "Custom",
            ["adapter"] = "api",
            ["baseUrl"] = "https://api.example.com/v1",
            ["apiProtocol"] = "openai",
            ["modelIds"] = new JsonArray("m1"),
            ["toolsEnabled"] = true
        };
        await File.WriteAllTextAsync(Path.Combine(duplicateModel, ".attempts-plan", "provider-connections.json"), new JsonArray(dupModelConn).ToJsonString());
        var eDupModel = new CSharpEngineConnection(duplicateModel) { AppRootOverride = appWithCollidingModel, RefreshModelsOverride = false };
        var errDupModel = await Assert.ThrowsAsync<InvalidOperationException>(() => eDupModel.StartAsync("test", TimeSpan.FromSeconds(5)));
        Assert.Contains("Duplicate saved model connection: custom:m1", errDupModel.Message);
        Assert.False(File.Exists(Path.Combine(duplicateModel, ".attempts-plan", "app-instance.json")));

        var missingTool = Path.Combine(_root, "acct-missing-tool");
        Directory.CreateDirectory(Path.Combine(missingTool, ".attempts-plan"));
        AccountFolders.AddAccount(
            Path.Combine(missingTool, ".attempts-plan", "accounts.json"),
            Path.Combine(missingTool, ".attempts-plan", "accounts"),
            "claude",
            "claude");
        var e3 = new CSharpEngineConnection(missingTool) { AppRootOverride = appRoot, RefreshModelsOverride = false };
        var err3 = await Assert.ThrowsAsync<InvalidOperationException>(() => e3.StartAsync("test", TimeSpan.FromSeconds(5)));
        Assert.Equal("Account has no configured AI tool.", err3.Message);
        Assert.False(File.Exists(Path.Combine(missingTool, ".attempts-plan", "app-instance.json")));
    }

    [Fact]
    public async Task Startup_closes_legacy_running_tasks_and_tracks_initial_models_sync()
    {
        var appRoot = CreateAppRoot(new JsonObject
        {
            ["schema"] = 3,
            ["providers"] = new JsonArray(new JsonObject
            {
                ["id"] = "codex",
                ["label"] = "ChatGPT",
                ["adapter"] = "codex",
                ["quotaPoolId"] = "ChatGPT",
                ["enabled"] = true,
                ["models"] = new JsonArray(new JsonObject { ["id"] = "gpt-5.5", ["label"] = "GPT-5.5", ["cli"] = "gpt-5.5", ["enabled"] = true })
            })
        });
        var data = Path.Combine(_root, "startup-tasks");
        Directory.CreateDirectory(data);
        var plan = new JsonObject
        {
            ["schema"] = 2,
            ["projects"] = new JsonArray(
                CreateProjectJson("alpha", "Alpha", new JsonArray(new JsonObject
                {
                    ["id"] = "legacy-1",
                    ["projectId"] = "alpha",
                    ["revision_id"] = 1,
                    ["title"] = "Legacy task",
                    ["detail"] = "Old v1",
                    ["status"] = "running",
                    ["executionVersion"] = 1
                })),
                CreateProjectJson("beta", "Beta", new JsonArray(new JsonObject
                {
                    ["id"] = "v2-1",
                    ["projectId"] = "beta",
                    ["revision_id"] = 1,
                    ["title"] = "Phase2 task",
                    ["detail"] = "Keep v2",
                    ["status"] = "running",
                    ["executionVersion"] = 2
                })))
        };
        await File.WriteAllTextAsync(Path.Combine(data, "plan.json"), plan.ToJsonString());

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var discoveryEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var engine = new CSharpEngineConnection(data)
        {
            AppRootOverride = appRoot,
            ReadAccount = _ => Task.FromResult<ProviderAccounts.AccountMetadata?>(new ProviderAccounts.AccountMetadata("k1", "normal", "test", "2026-12-01T00:00:00.000Z")),
            DiscoverModels = async _ =>
            {
                discoveryEntered.TrySetResult();
                await gate.Task;
                return new JsonObject
                {
                    ["ok"] = true,
                    ["models"] = new JsonArray(
                        new JsonObject { ["cli"] = "gpt-5.5", ["label"] = "GPT-5.5" },
                        new JsonObject { ["cli"] = "gpt-6-new", ["label"] = "GPT-6 New" })
                };
            }
        };

        await engine.StartAsync("test", TimeSpan.FromSeconds(5));
        Assert.True(engine.RefreshModelsEnabled);
        await discoveryEntered.Task;
        Assert.True(engine.ModelsChecking);

        gate.TrySetResult();
        await engine.WaitStartupAsync(waitModels: true, waitLegacy: true);
        Assert.False(engine.ModelsChecking);

        var saved = JsonNode.Parse(await File.ReadAllTextAsync(engine.PlanFile))!.AsObject();
        var alphaTask = saved["projects"]![0]!["tasks"]![0]!.AsObject();
        var betaTask = saved["projects"]![1]!["tasks"]![0]!.AsObject();
        Assert.Equal("superseded", alphaTask["status"]!.GetValue<string>());
        Assert.Equal(CSharpEngineConnection.LegacyReason, alphaTask["supersededReason"]!.GetValue<string>());
        Assert.Equal("running", betaTask["status"]!.GetValue<string>());
        Assert.Contains(engine.LiveModels.OfType<JsonObject>(), m => m["id"]!.GetValue<string>() == "codex:gpt-6-new");

        // Failure in discovery still clears ModelsChecking in finally.
        var failFolder = Path.Combine(_root, "startup-fail");
        await using var failing = new CSharpEngineConnection(failFolder)
        {
            AppRootOverride = appRoot,
            ReadAccount = _ => Task.FromResult<ProviderAccounts.AccountMetadata?>(ProviderAccounts.UnknownAccount()),
            DiscoverModels = _ => Task.FromException<JsonObject>(new InvalidOperationException("boom"))
        };
        await failing.StartAsync("test", TimeSpan.FromSeconds(5));
        await failing.WaitStartupAsync(waitModels: true, waitLegacy: true);
        Assert.False(failing.ModelsChecking);
    }

    [Fact]
    public async Task SyncAccounts_coalesces_concurrent_calls_and_invalidates_changed_accounts()
    {
        var appRoot = CreateAppRoot(new JsonObject
        {
            ["schema"] = 3,
            ["providers"] = new JsonArray(new JsonObject
            {
                ["id"] = "codex",
                ["label"] = "ChatGPT",
                ["adapter"] = "codex",
                ["quotaPoolId"] = "ChatGPT",
                ["enabled"] = true,
                ["models"] = new JsonArray(new JsonObject { ["id"] = "gpt-5.5", ["label"] = "GPT-5.5", ["cli"] = "gpt-5.5", ["enabled"] = true })
            })
        });
        var data = Path.Combine(_root, "sync-accounts");
        var currentKey = "acct-1";
        var syncReads = 0;
        var discoverCalls = 0;
        TaskCompletionSource? gate = null;

        await using var engine = new CSharpEngineConnection(data)
        {
            AppRootOverride = appRoot,
            ReadAccount = async _ =>
            {
                Interlocked.Increment(ref syncReads);
                if (gate is not null) await gate.Task;
                return new ProviderAccounts.AccountMetadata(currentKey, "normal", "test", "2026-12-01T00:00:00.000Z");
            },
            DiscoverModels = _ =>
            {
                Interlocked.Increment(ref discoverCalls);
                return Task.FromResult(new JsonObject
                {
                    ["ok"] = true,
                    ["models"] = new JsonArray(new JsonObject { ["cli"] = "gpt-5.5", ["label"] = "GPT-5.5" })
                });
            }
        };

        await engine.StartAsync("test", TimeSpan.FromSeconds(5));
        await engine.WaitStartupAsync(waitModels: true, waitLegacy: true);
        Assert.Equal("acct-1", engine.Orchestrator.Store["lastAccountKeys"]!["codex"]!.GetValue<string>());

        currentKey = "acct-2";
        Volatile.Write(ref syncReads, 0);
        Volatile.Write(ref discoverCalls, 0);
        gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Make discovery fail during account switch so the invalidated available=false state stays observable.
        var failAfterInvalidation = false;
        engine.DiscoverModels = _ =>
        {
            Interlocked.Increment(ref discoverCalls);
            return failAfterInvalidation
                ? Task.FromResult(new JsonObject { ["ok"] = false, ["reason"] = "login check failed" })
                : Task.FromResult(new JsonObject { ["ok"] = true, ["models"] = new JsonArray() });
        };
        failAfterInvalidation = true;

        var s1 = engine.SyncAccountsAsync();
        var s2 = engine.SyncAccountsAsync();
        gate.TrySetResult();
        await Task.WhenAll(s1, s2);

        Assert.True(Volatile.Read(ref syncReads) == 1, $"Expected syncReads=1, actual={syncReads}");
        Assert.True(Volatile.Read(ref discoverCalls) == 1, $"Expected discoverCalls=1, actual={discoverCalls}");
        Assert.Equal("acct-2", engine.Orchestrator.Store["lastAccountKeys"]!["codex"]!.GetValue<string>());
        var provider = engine.Orchestrator.ProviderDefinitions.OfType<JsonObject>().Single();
        Assert.Equal("acct-2", provider["account"]!["key"]!.GetValue<string>());
        var model = engine.LiveModels.OfType<JsonObject>().Single();
        Assert.False(model["available"]!.GetValue<bool>());
    }

    [Fact]
    public async Task AddAccount_and_AddConnection_update_live_catalog_and_reject_invalid_inputs()
    {
        var appRoot = CreateAppRoot(new JsonObject
        {
            ["schema"] = 3,
            ["providers"] = new JsonArray(
                new JsonObject
                {
                    ["id"] = "codex",
                    ["label"] = "ChatGPT",
                    ["adapter"] = "codex",
                    ["quotaPoolId"] = "ChatGPT",
                    ["enabled"] = true,
                    ["models"] = new JsonArray(new JsonObject { ["id"] = "gpt-5.5", ["label"] = "GPT-5.5", ["cli"] = "gpt-5.5", ["enabled"] = true })
                },
                new JsonObject
                {
                    ["id"] = "grok",
                    ["label"] = "Grok",
                    ["adapter"] = "grok",
                    ["quotaPoolId"] = "Grok",
                    ["enabled"] = true,
                    ["models"] = new JsonArray(new JsonObject { ["id"] = "grok-4", ["label"] = "Grok 4", ["cli"] = "grok-4", ["enabled"] = true })
                },
                new JsonObject
                {
                    ["id"] = "other",
                    ["label"] = "Other",
                    ["adapter"] = "api",
                    ["quotaPoolId"] = "Other",
                    ["enabled"] = true,
                    ["models"] = new JsonArray(new JsonObject { ["id"] = "taken:m1", ["label"] = "M1", ["cli"] = "m1", ["enabled"] = true })
                })
        });
        var data = Path.Combine(_root, "runtime-catalog");
        await using var engine = new CSharpEngineConnection(data)
        {
            AppRootOverride = appRoot,
            RefreshModelsOverride = false
        };
        await engine.StartAsync("test", TimeSpan.FromSeconds(5));

        var badAccount = await Assert.ThrowsAsync<EngineStatusException>(() => engine.AddAccountAsync("grok"));
        Assert.Equal(400, badAccount.StatusCode);
        Assert.Equal("This AI tool does not support another account.", badAccount.Message);

        var added = await engine.AddAccountAsync("codex");
        Assert.Equal("codex", added["providerId"]!.GetValue<string>());
        Assert.True(Directory.Exists(added["folder"]!.GetValue<string>()));
        Assert.Contains("codex login", added["signInCommand"]!.GetValue<string>());

        var persistedAccounts = AccountFolders.ReadAccounts(
            Path.Combine(engine.AttemptsFolder, "accounts.json"),
            Path.Combine(engine.AttemptsFolder, "accounts"));
        var savedAcc = Assert.Single(persistedAccounts);
        var accountProviderId = "codex@" + savedAcc.Id;
        Assert.Contains(engine.Orchestrator.ProviderDefinitions.OfType<JsonObject>(), p => p["id"]!.GetValue<string>() == accountProviderId);
        var clonedModel = engine.LiveModels.OfType<JsonObject>().First(m => m["id"]!.GetValue<string>() == "gpt-5.5@" + savedAcc.Id);
        Assert.False(clonedModel["enabled"]!.GetValue<bool>());
        Assert.Empty(clonedModel["roles"]!.AsObject());
        Assert.Contains(engine.ProviderModels!.Snapshot()["providers"]!.AsArray().OfType<JsonObject>(), p => p["providerId"]!.GetValue<string>() == accountProviderId);

        var nestedAccount = await Assert.ThrowsAsync<EngineStatusException>(() => engine.AddAccountAsync(accountProviderId));
        Assert.Equal(400, nestedAccount.StatusCode);

        var connInput = new JsonObject
        {
            ["id"] = "deepseek",
            ["label"] = "DeepSeek",
            ["adapter"] = "api",
            ["baseUrl"] = "https://api.deepseek.com/v1",
            ["authEnv"] = "DEEPSEEK_API_KEY",
            ["apiProtocol"] = "openai",
            ["modelIds"] = new JsonArray("deepseek-chat"),
            ["toolsEnabled"] = true
        };
        var conn = await engine.AddConnectionAsync(connInput);
        Assert.Equal("deepseek", conn["id"]!.GetValue<string>());
        Assert.Contains(engine.Orchestrator.ProviderDefinitions.OfType<JsonObject>(), p => p["id"]!.GetValue<string>() == "deepseek");
        Assert.Contains(engine.LiveModels.OfType<JsonObject>(), m => m["id"]!.GetValue<string>() == "deepseek:deepseek-chat");
        Assert.Contains(engine.ProviderModels.Snapshot()["providers"]!.AsArray().OfType<JsonObject>(), p => p["providerId"]!.GetValue<string>() == "deepseek");
        var savedConns = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(engine.AttemptsFolder, "provider-connections.json")))!.AsArray();
        Assert.Single(savedConns);

        var dupProviderErr = await Assert.ThrowsAsync<EngineStatusException>(() => engine.AddConnectionAsync(connInput));
        Assert.Equal(400, dupProviderErr.StatusCode);
        Assert.Equal("Provider ID already exists. Use a new connection ID.", dupProviderErr.Message);

        var dupModelConn = new JsonObject
        {
            ["id"] = "taken",
            ["label"] = "Taken",
            ["adapter"] = "api",
            ["baseUrl"] = "https://api.example.com/v1",
            ["apiProtocol"] = "openai",
            ["modelIds"] = new JsonArray("m1"),
            ["toolsEnabled"] = true
        };
        var takenErr = await Assert.ThrowsAsync<EngineStatusException>(() => engine.AddConnectionAsync(dupModelConn));
        Assert.Equal(400, takenErr.StatusCode);
        Assert.Equal("Model ID already exists.", takenErr.Message);
    }

    // Owner, 23 December 2026: after "Turn on" only one of seven local models was left in Team, without the one at work.
    [Fact]
    public async Task Local_models_that_the_server_lists_later_come_in_and_keep_their_role()
    {
        var appRoot = CreateAppRoot(new JsonObject { ["schema"] = 3, ["providers"] = new JsonArray() });
        await using var engine = new CSharpEngineConnection(Path.Combine(_root, "local-later"))
        {
            AppRootOverride = appRoot, RefreshModelsOverride = false,
            DiscoverModels = provider => Planwharf.Engine.LocalModels.DiscoverAsync(provider!)
        };
        await engine.StartAsync("test", TimeSpan.FromSeconds(5));
        var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        var address = "http://127.0.0.1:" + ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        const string small = "{\"id\":\"small\"}", large = "{\"id\":\"large\"}";
        var list = small + "," + large;
        using var server = new System.Net.HttpListener();
        server.Prefixes.Add(address + "/");
        server.Start();
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    var call = await server.GetContextAsync();
                    await call.Response.OutputStream.WriteAsync(System.Text.Encoding.UTF8.GetBytes("{\"data\":[" + Volatile.Read(ref list) + "]}"));
                    call.Response.Close();
                }
            }
            catch (Exception) { /* the test closed the server */ }
        });
        Planwharf.Engine.LocalServer.TestPlace.Value = (address, _root);
        try
        {
            await engine.AddConnectionAsync(new JsonObject { ["id"] = "local", ["label"] = "Local", ["adapter"] = "local", ["baseUrl"] = address });
            await engine.ProviderModels!.RefreshAsync(true, "local");
            JsonObject Large() => engine.Orchestrator.Roster().OfType<JsonObject>().Single(model => (string?)model["id"] == "local:large");
            async Task<bool> Changed() => JsonNode.Parse((await engine.SendAsync("GET", "/api/local-models", null)).Body)!["changed"]!.GetValue<bool>();
            Assert.Equal(200, (await engine.SendAsync("POST", "/api/models/roles", "{\"id\":\"local:large\",\"roles\":{\"worker\":true}}")).StatusCode);
            Assert.False(await Changed());

            Volatile.Write(ref list, small);
            Assert.True(await Changed());
            Assert.False(Large()["available"]!.GetValue<bool>());

            Volatile.Write(ref list, small + "," + large);
            Assert.True(await Changed());
            Assert.True(Large()["available"]!.GetValue<bool>());
            Assert.True(Large()["roles"]!["worker"]!.GetValue<bool>());
            Assert.False(await Changed());
        }
        finally { Planwharf.Engine.LocalServer.TestPlace.Value = null; }
    }

    // Job 81: a local server that is off saves nothing; once it answers, its models come in on the bench, without a role.
    [Fact]
    public async Task Local_models_connect_only_when_their_server_answers_and_start_on_the_bench()
    {
        var appRoot = CreateAppRoot(new JsonObject { ["schema"] = 3, ["providers"] = new JsonArray() });
        await using var engine = new CSharpEngineConnection(Path.Combine(_root, "local-models"))
        {
            AppRootOverride = appRoot, RefreshModelsOverride = false,
            DiscoverModels = provider => Planwharf.Engine.LocalModels.DiscoverAsync(provider!)
        };
        await engine.StartAsync("test", TimeSpan.FromSeconds(5));
        var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        var address = "http://127.0.0.1:" + ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        var input = new JsonObject { ["id"] = "local", ["label"] = "Local", ["adapter"] = "local", ["baseUrl"] = address };
        var off = await Assert.ThrowsAsync<EngineStatusException>(() => engine.AddConnectionAsync(input));
        Assert.Contains("Turn them on in Team", off.Message);
        Assert.False(File.Exists(Path.Combine(engine.AttemptsFolder, "provider-connections.json")));

        using var server = new System.Net.HttpListener();
        server.Prefixes.Add(address + "/");
        server.Start();
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    var call = await server.GetContextAsync();
                    await call.Response.OutputStream.WriteAsync("""{"data":[{"id":"local:qwen:1","name":"Qwen4 35B","context_length":65536}]}"""u8.ToArray());
                    call.Response.Close();
                }
            }
            catch (Exception) { /* the test closed the server */ }
        });
        await engine.AddConnectionAsync(input);
        await engine.ProviderModels!.RefreshAsync(true, "local");
        var model = Assert.Single(engine.Orchestrator.Roster().OfType<JsonObject>(), m => (string?)m["id"] == "local:local:qwen:1");
        Assert.True(model["available"]!.GetValue<bool>());
        Assert.All(model["roles"]!.AsObject(), role => Assert.False(role.Value!.GetValue<bool>()));
        Assert.True(model["roleEligibility"]!["orchestrator"]!.GetValue<bool>());
        var api = await engine.Orchestrator.SnapshotAsync();
        Assert.DoesNotContain("local:local:qwen:1", api.LeadBackups);
        Assert.DoesNotContain("local:local:qwen:1", api.LeadBackupsAtLimit);
        Assert.True(model["roleEligibility"]!["worker"]!.GetValue<bool>());
        // The owner can choose it as lead, as the lead menu does.
        Assert.True(engine.Orchestrator.SetModelRoles("local:local:qwen:1", new JsonObject { ["orchestrator"] = true })["ok"]!.GetValue<bool>());
        Assert.True(engine.Orchestrator.SetOrchestrator("local:local:qwen:1")["ok"]!.GetValue<bool>());
        Assert.Equal("local:local:qwen:1", (string?)engine.Orchestrator.LeadModel()?["id"]);
        var pool = Assert.Single(await engine.FetchPlansAsync(), p => (string?)p!["id"] == "Local");
        Assert.False(pool!["readable"]!.GetValue<bool>());
        Assert.Null(pool["planStatus"]);
        Assert.Equal(address, (string?)engine.Orchestrator.ModelCatalog.OfType<JsonObject>().Single(m => (string?)m["id"] == "local:local:qwen:1")["providerConfig"]!["baseUrl"]);
        server.Close();
    }

    [Fact]
    public async Task Orchestrator_options_wire_ReadPlan_CompleteTasks_and_KeepWorkPlan()
    {
        var appRoot = CreateAppRoot(new JsonObject
        {
            ["schema"] = 3,
            ["providers"] = new JsonArray(new JsonObject
            {
                ["id"] = "codex",
                ["label"] = "ChatGPT",
                ["adapter"] = "codex",
                ["quotaPoolId"] = "ChatGPT",
                ["enabled"] = true,
                ["models"] = new JsonArray(new JsonObject { ["id"] = "gpt-5.5", ["label"] = "GPT-5.5", ["cli"] = "gpt-5.5", ["enabled"] = true })
            })
        });
        var data = Path.Combine(_root, "orch-plan-ops");
        Directory.CreateDirectory(data);
        var projFolder = Path.Combine(_root, "proj-alpha");
        Directory.CreateDirectory(projFolder);
        var planJson = new JsonObject
        {
            ["schema"] = 2,
            ["projects"] = new JsonArray(
                CreateProjectJson("alpha", "Alpha", new JsonArray(new JsonObject
                {
                    ["id"] = "task-1",
                    ["projectId"] = "alpha",
                    ["revision_id"] = 1,
                    ["title"] = "Build feature",
                    ["detail"] = "Detail",
                    ["status"] = "running",
                    ["executionVersion"] = 2
                }), projFolder))
        };
        await File.WriteAllTextAsync(Path.Combine(data, "plan.json"), planJson.ToJsonString());

        await using var engine = new CSharpEngineConnection(data) { AppRootOverride = appRoot, RefreshModelsOverride = false };
        await engine.StartAsync("test", TimeSpan.FromSeconds(5));
        await engine.WaitStartupAsync(waitModels: true, waitLegacy: true);

        Assert.False(engine.Orchestrator.Options.KeepWorkPlan!());
        await File.WriteAllTextAsync(engine.PlanFile + ".settings.json", """{"projectsRoot":"","keepWorkPlan":true}""");
        Assert.True(engine.Orchestrator.Options.KeepWorkPlan!());

        var read = await engine.Orchestrator.Options.ReadPlan!(CancellationToken.None);
        var alpha = Assert.Single(read.Projects);
        Assert.Equal("Build Alpha", alpha.Goal);
        Assert.Equal("1", alpha.Revisions![0].Id);
        var task = Assert.Single(alpha.Tasks!);
        Assert.Equal("1", task.RevisionId);

        var fp = OrchestratorState.JobFingerprint(task);
        var unchanged = await engine.Orchestrator.Options.CompleteTasks!(
            [new CompletedNotebookTask("alpha", "task-1", "wrong-fp", "att-0", "mt-0")],
            CancellationToken.None);
        Assert.Equal("running", unchanged.Projects[0].Tasks![0].Status);

        var completed = await engine.Orchestrator.Options.CompleteTasks!(
            [new CompletedNotebookTask("alpha", "task-1", fp, "att-1", "mt-1")],
            CancellationToken.None);
        Assert.Equal("complete", completed.Projects[0].Tasks![0].Status);

        var saved = JsonNode.Parse(await File.ReadAllTextAsync(engine.PlanFile))!.AsObject();
        var savedTask = saved["projects"]![0]!["tasks"]![0]!.AsObject();
        Assert.Equal("complete", savedTask["status"]!.GetValue<string>());
        Assert.Equal("att-1", savedTask["attemptId"]!.GetValue<string>());
        Assert.Equal("mt-1", savedTask["megaTaskId"]!.GetValue<string>());
        Assert.False(string.IsNullOrEmpty(savedTask["completedAt"]!.GetValue<string>()));
    }

    [Fact]
    public async Task FetchPlans_dedupes_quota_pools_and_falls_back_when_account_mismatches()
    {
        var appRoot = CreateAppRoot(new JsonObject
        {
            ["schema"] = 3,
            ["providers"] = new JsonArray(
                new JsonObject
                {
                    ["id"] = "codex",
                    ["label"] = "ChatGPT",
                    ["adapter"] = "codex",
                    ["quotaPoolId"] = "SharedPool",
                    ["enabled"] = true,
                    ["models"] = new JsonArray(new JsonObject { ["id"] = "gpt-5.5", ["label"] = "GPT-5.5", ["cli"] = "gpt-5.5", ["enabled"] = true })
                },
                new JsonObject
                {
                    ["id"] = "grok",
                    ["label"] = "Grok",
                    ["adapter"] = "grok",
                    ["quotaPoolId"] = "SharedPool",
                    ["enabled"] = true,
                    ["models"] = new JsonArray(new JsonObject { ["id"] = "grok-4", ["label"] = "Grok 4", ["cli"] = "grok-4", ["enabled"] = true })
                })
        });
        var data = Path.Combine(_root, "fetch-plans");

        var accountKey = "acct-stable";
        await using var engine = new CSharpEngineConnection(data)
        {
            AppRootOverride = appRoot,
            RefreshModelsOverride = false,
            MonitorIntervalMs = 0,
            ReadAccount = provider =>
            {
                var id = provider["id"]!.GetValue<string>();
                return Task.FromResult<ProviderAccounts.AccountMetadata?>(
                    new ProviderAccounts.AccountMetadata(accountKey + ":" + id, "normal", "test", "2026-12-01T00:00:00.000Z"));
            }
        };
        await engine.StartAsync("test", TimeSpan.FromSeconds(5));
        await engine.WaitStartupAsync(waitModels: true, waitLegacy: true);
        await engine.SyncAccountsAsync();

        var plans = await engine.FetchPlansAsync();
        // codex and grok share SharedPool, so FetchPlans emits one row for that pool.
        var plan = Assert.Single(plans.OfType<JsonObject>());
        Assert.Equal("SharedPool", plan["id"]!.GetValue<string>());
        Assert.True(plan.ContainsKey("label"));
        Assert.Equal("acct-stable:codex", plan["accountKey"]!.GetValue<string>());
        Assert.True(plan.ContainsKey("readable"));

        // Account identity changed after the stored account key: force unreadable fallback.
        accountKey = "acct-changed";
        var mismatched = Assert.Single((await engine.FetchPlansAsync()).OfType<JsonObject>());
        Assert.False(mismatched["readable"]!.GetValue<bool>());
        Assert.False(mismatched["exhausted"]!.GetValue<bool>());
        Assert.Null(mismatched["leftPct"]);
        Assert.Equal("SharedPool", mismatched["id"]!.GetValue<string>());
        Assert.False(string.IsNullOrEmpty(mismatched["label"]!.GetValue<string>()));
        Assert.Equal("acct-stable:codex", mismatched["accountKey"]!.GetValue<string>());
    }

    [Fact]
    public async Task PrepareTask_creates_chat_task_supersedes_running_and_rejects_missing_project()
    {
        var appRoot = CreateAppRoot(new JsonObject
        {
            ["schema"] = 3,
            ["providers"] = new JsonArray(new JsonObject
            {
                ["id"] = "codex",
                ["label"] = "ChatGPT",
                ["adapter"] = "codex",
                ["quotaPoolId"] = "ChatGPT",
                ["enabled"] = true,
                ["models"] = new JsonArray(new JsonObject { ["id"] = "gpt-5.5", ["label"] = "GPT-5.5", ["cli"] = "gpt-5.5", ["enabled"] = true })
            })
        });
        var data = Path.Combine(_root, "prepare-task");
        Directory.CreateDirectory(data);
        var projFolder = Path.Combine(_root, "proj-prepare");
        Directory.CreateDirectory(projFolder);
        var planJson = new JsonObject
        {
            ["schema"] = 2,
            ["projects"] = new JsonArray(
                CreateProjectJson("alpha", "Alpha", new JsonArray(new JsonObject
                {
                    ["id"] = "task-old",
                    ["projectId"] = "alpha",
                    ["revision_id"] = 1,
                    ["title"] = "Old work",
                    ["detail"] = "Running already",
                    ["status"] = "running",
                    ["executionVersion"] = 2
                }), projFolder))
        };
        await File.WriteAllTextAsync(Path.Combine(data, "plan.json"), planJson.ToJsonString());

        await using var engine = new CSharpEngineConnection(data)
        {
            AppRootOverride = appRoot,
            RefreshModelsOverride = false,
            MonitorIntervalMs = 0
        };
        await engine.StartAsync("test", TimeSpan.FromSeconds(5));
        await engine.WaitStartupAsync(waitModels: true, waitLegacy: true);

        var missing = await engine.Orchestrator.Options.PrepareTask!(
            new OrchestratorLeadQuestions.TaskPreparationRequest("missing", "Do a thing", () => true),
            CancellationToken.None);
        Assert.False(missing["ok"]!.GetValue<bool>());
        Assert.Equal("Selected project no longer exists.", missing["reason"]!.GetValue<string>());

        var cancelled = await engine.Orchestrator.Options.PrepareTask!(
            new OrchestratorLeadQuestions.TaskPreparationRequest("alpha", "Cancelled work", () => false),
            CancellationToken.None);
        Assert.False(cancelled["ok"]!.GetValue<bool>());
        Assert.Equal("Request cancelled before creating the task.", cancelled["reason"]!.GetValue<string>());

        var prepared = await engine.Orchestrator.Options.PrepareTask!(
            new OrchestratorLeadQuestions.TaskPreparationRequest(
                "alpha",
                "Build the dashboard\nwith charts",
                () => true,
                new JsonObject { ["id"] = "gpt-5.5", ["label"] = "GPT-5.5", ["provider"] = "codex" }),
            CancellationToken.None);
        Assert.True(prepared["ok"]!.GetValue<bool>());
        var task = prepared["task"]!.AsObject();
        Assert.StartsWith("chat-", task["id"]!.GetValue<string>());
        Assert.Equal("Build the dashboard", task["title"]!.GetValue<string>());
        Assert.Equal("Build the dashboard\nwith charts", task["detail"]!.GetValue<string>());
        Assert.Equal(2, task["executionVersion"]!.GetValue<int>());
        Assert.Equal("implementation", task["kind"]!.GetValue<string>());
        Assert.Equal("chat", task["source"]!.GetValue<string>());
        Assert.Equal("discretion", task["timing"]!.GetValue<string>());
        Assert.Equal("running", task["status"]!.GetValue<string>());
        Assert.Equal("gpt-5.5", task["goldModel"]!["id"]!.GetValue<string>());

        var saved = JsonNode.Parse(await File.ReadAllTextAsync(engine.PlanFile))!.AsObject();
        var tasks = saved["projects"]![0]!["tasks"]!.AsArray().OfType<JsonObject>().ToList();
        Assert.Equal(2, tasks.Count);
        Assert.Equal("superseded", tasks[0]["status"]!.GetValue<string>());
        Assert.Equal("running", tasks[1]["status"]!.GetValue<string>());
        Assert.StartsWith("chat-", tasks[1]["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task MonitorTick_awaits_startup_syncs_accounts_and_skips_when_not_watching()
    {
        var appRoot = CreateAppRoot(new JsonObject
        {
            ["schema"] = 3,
            ["providers"] = new JsonArray(new JsonObject
            {
                ["id"] = "codex",
                ["label"] = "ChatGPT",
                ["adapter"] = "codex",
                ["quotaPoolId"] = "ChatGPT",
                ["enabled"] = true,
                ["models"] = new JsonArray(new JsonObject { ["id"] = "gpt-5.5", ["label"] = "GPT-5.5", ["cli"] = "gpt-5.5", ["enabled"] = true })
            })
        });
        var data = Path.Combine(_root, "monitor-tick");
        var syncReads = 0;
        await using var engine = new CSharpEngineConnection(data)
        {
            AppRootOverride = appRoot,
            MonitorIntervalMs = 0,
            ReadAccount = _ =>
            {
                Interlocked.Increment(ref syncReads);
                return Task.FromResult<ProviderAccounts.AccountMetadata?>(
                    new ProviderAccounts.AccountMetadata("k-monitor", "normal", "test", "2026-12-01T00:00:00.000Z"));
            },
            DiscoverModels = _ => Task.FromResult(new JsonObject
            {
                ["ok"] = true,
                ["models"] = new JsonArray(new JsonObject { ["cli"] = "gpt-5.5", ["label"] = "GPT-5.5" })
            })
        };
        await engine.StartAsync("test", TimeSpan.FromSeconds(5));
        await engine.WaitStartupAsync(waitModels: true, waitLegacy: true);
        var afterStartup = Volatile.Read(ref syncReads);

        await engine.MonitorTickAsync();
        Assert.True(Volatile.Read(ref syncReads) > afterStartup);

        // Overlapping ticks are coalesced: a second call while the first holds _monitoring is a no-op.
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.ReadAccount = async _ =>
        {
            await gate.Task;
            return new ProviderAccounts.AccountMetadata("k-monitor", "normal", "test", "2026-12-01T00:00:00.000Z");
        };
        var first = engine.MonitorTickAsync();
        await Task.Delay(20);
        var second = engine.MonitorTickAsync();
        Assert.True(second.IsCompleted);
        gate.TrySetResult();
        await first;
    }

    [Fact]
    public async Task Dispose_stops_callbacks_then_waits_monitor_before_drain()
    {
        var engine = await Started();
        engine.MonitorIntervalMs = 0;
        Assert.Equal(1, engine.AcceptCallbacks);

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var write = engine.InWriteQueueAsync(async () =>
        {
            entered.TrySetResult();
            await release.Task;
            return 1;
        });
        await entered.Task;

        var dispose = engine.DisposeAsync().AsTask();
        await Task.Delay(40);
        Assert.False(dispose.IsCompleted);
        Assert.Equal(0, engine.AcceptCallbacks);
        Assert.Equal(["stop", "monitor"], engine.LifetimeTrace);

        release.TrySetResult();
        Assert.Equal(1, await write);
        await dispose;
        Assert.Equal(["stop", "monitor", "drain", "shutdown", "release"], engine.LifetimeTrace);
    }

    [Fact]
    public async Task Part2_routes_end_to_end_through_SendAsync_and_snapshot_parity()
    {
        var appRoot = CreateAppRoot(new JsonObject
        {
            ["schema"] = 3,
            ["providers"] = new JsonArray(new JsonObject
            {
                ["id"] = "codex",
                ["label"] = "ChatGPT",
                ["adapter"] = "codex",
                ["quotaPoolId"] = "ChatGPT",
                ["enabled"] = true,
                ["models"] = new JsonArray(new JsonObject
                {
                    ["id"] = "gpt-5.5",
                    ["label"] = "GPT-5.5",
                    ["cli"] = "gpt-5.5",
                    ["enabled"] = true,
                    ["roles"] = new JsonObject { ["worker"] = true, ["orchestrator"] = true }
                })
            })
        });
        var data = Path.Combine(_root, "part2-e2e");
        await using var engine = new CSharpEngineConnection(data)
        {
            AppRootOverride = appRoot,
            MonitorIntervalMs = 0,
            RefreshModelsOverride = false,
            DiscoverModels = _ => Task.FromResult(new JsonObject
            {
                ["ok"] = true,
                ["models"] = new JsonArray(new JsonObject { ["cli"] = "gpt-5.5", ["label"] = "GPT-5.5" })
            })
        };
        await engine.StartAsync("test", TimeSpan.FromSeconds(5));
        await engine.WaitStartupAsync(waitModels: true, waitLegacy: true);

        var settings = await engine.SendAsync("GET", "/api/settings", null);
        Assert.Equal(200, settings.StatusCode);
        Assert.Equal("", Field(settings, "projectsRoot"));
        Assert.False(JsonNode.Parse(settings.Body)!["keepWorkPlan"]!.GetValue<bool>());

        var projectsRoot = Path.Combine(data, "projects");
        Directory.CreateDirectory(projectsRoot);
        var savedSettings = await engine.SendAsync("POST", "/api/settings",
            new JsonObject { ["projectsRoot"] = projectsRoot, ["keepWorkPlan"] = true }.ToJsonString());
        Assert.Equal(200, savedSettings.StatusCode);
        Assert.Equal(Path.GetFullPath(projectsRoot), Field(savedSettings, "projectsRoot"));
        Assert.True(JsonNode.Parse(savedSettings.Body)!["keepWorkPlan"]!.GetValue<bool>());

        var planReply = await engine.SendAsync("GET", "/api/plan", null);
        Assert.Equal(200, planReply.StatusCode);
        var planJson = JsonNode.Parse(planReply.Body)!.AsObject();
        var plan = planJson["plan"]!.AsObject();
        var version = planJson["version"]!.GetValue<string>();
        Assert.Equal(NotebookFile.PlanVersion(plan), version);
        var projectId = plan["projects"]![0]!["project"]!["id"]!.GetValue<string>();

        var notes = await engine.SendAsync("POST", "/api/notes",
            new JsonObject { ["projectId"] = projectId, ["action"] = "add", ["text"] = "e2e note" }.ToJsonString());
        Assert.Equal(200, notes.StatusCode);
        Assert.Single(JsonNode.Parse(notes.Body)!["notes"]!.AsArray());

        var revision = await engine.SendAsync("POST", "/api/revisions", new JsonObject
        {
            ["version"] = version,
            ["projectId"] = projectId,
            ["draft"] = new JsonObject
            {
                ["title"] = "E2E",
                ["direction"] = "Ship part 2",
                ["state"] = "Ready",
                ["closed"] = new JsonArray(),
                ["open"] = new JsonArray()
            }
        }.ToJsonString());
        Assert.Equal(201, revision.StatusCode);
        version = JsonNode.Parse(revision.Body)!["version"]!.GetValue<string>();

        var task = await engine.SendAsync("POST", "/api/tasks", new JsonObject
        {
            ["version"] = version,
            ["projectId"] = projectId,
            ["task"] = new JsonObject
            {
                ["title"] = "Wire routes",
                ["detail"] = "End-to-end glue",
                ["revision_id"] = 2,
                ["timing"] = "discretion"
            }
        }.ToJsonString());
        Assert.True(task.StatusCode == 201, task.Body);
        Assert.Equal(201, task.StatusCode);
        var taskPlan = JsonNode.Parse(task.Body)!["plan"]!.AsObject();
        var created = taskPlan["projects"]![0]!["tasks"]!.AsArray().OfType<JsonObject>().Last();
        Assert.Equal(2, created["executionVersion"]!.GetValue<int>());
        Assert.StartsWith("task-", created["id"]!.GetValue<string>());

        var snapshot = await engine.SendAsync("GET", "/api/orchestrator", null);
        Assert.Equal(200, snapshot.StatusCode);
        var snap = JsonNode.Parse(snapshot.Body)!.AsObject();
        Assert.False(snap["modelsChecking"]!.GetValue<bool>());
        Assert.True(snap.ContainsKey("plans"));
        Assert.True(snap.ContainsKey("providers"));
        Assert.True(snap.ContainsKey("aiUsage"));
        Assert.True(snap.ContainsKey("stepOutcomes"));
        Assert.True(snap.ContainsKey("leadOrder"));
        Assert.True(snap.ContainsKey("leadBackups"));

        var models = await engine.SendAsync("GET", "/models.json", null);
        Assert.Equal(200, models.StatusCode);
        Assert.NotEmpty(JsonNode.Parse(models.Body)!.AsArray());

        var off = await engine.SendAsync("POST", "/api/catalog/settings",
            """{"providerId":"codex","allModelsEnabled":false}""");
        Assert.Equal(200, off.StatusCode);
        Assert.False(engine.Orchestrator.Store["enabled"]!["gpt-5.5"]!.GetValue<bool>());
    }

    [Fact]
    public async Task PrepareTask_refuses_a_project_with_a_live_worker()
    {
        var appRoot = CreateAppRoot(new JsonObject
        {
            ["schema"] = 3,
            ["providers"] = new JsonArray(new JsonObject
            {
                ["id"] = "codex",
                ["label"] = "ChatGPT",
                ["adapter"] = "codex",
                ["quotaPoolId"] = "ChatGPT",
                ["enabled"] = true,
                ["models"] = new JsonArray(new JsonObject { ["id"] = "gpt-5.5", ["label"] = "GPT-5.5", ["cli"] = "gpt-5.5", ["enabled"] = true })
            })
        });
        var data = Path.Combine(_root, "prepare-alive");
        Directory.CreateDirectory(data);
        var projFolder = Path.Combine(_root, "proj-alive");
        Directory.CreateDirectory(projFolder);
        await File.WriteAllTextAsync(Path.Combine(data, "plan.json"), new JsonObject
        {
            ["schema"] = 2,
            ["projects"] = new JsonArray(CreateProjectJson("alpha", "Alpha", new JsonArray(), projFolder))
        }.ToJsonString());

        await using var engine = new CSharpEngineConnection(data)
        {
            AppRootOverride = appRoot,
            RefreshModelsOverride = false,
            MonitorIntervalMs = 0
        };
        await engine.StartAsync("test", TimeSpan.FromSeconds(5));
        await engine.WaitStartupAsync(waitModels: true, waitLegacy: true);

        var row = engine.Orchestrator.EntryRow("alpha");
        row["status"] = "watching";
        row["workerPid"] = Environment.ProcessId;
        row["dispatch"] = new JsonArray(new JsonObject { ["pid"] = Environment.ProcessId, ["alive"] = true });

        var refused = await engine.Orchestrator.Options.PrepareTask!(
            new OrchestratorLeadQuestions.TaskPreparationRequest("alpha", "More work", () => true),
            CancellationToken.None);
        Assert.False(refused["ok"]!.GetValue<bool>());
        Assert.Equal("This project has active workers. Stop its current job before preparing a new task.", refused["reason"]!.GetValue<string>());
        var tasks = JsonNode.Parse(await File.ReadAllTextAsync(engine.PlanFile))!["projects"]![0]!["tasks"]!.AsArray();
        Assert.Empty(tasks);
    }

    [Fact]
    public async Task MonitorTick_recovers_after_a_plan_read_error_so_the_next_tick_can_run()
    {
        var appRoot = CreateAppRoot(new JsonObject
        {
            ["schema"] = 3,
            ["providers"] = new JsonArray(new JsonObject
            {
                ["id"] = "codex",
                ["label"] = "ChatGPT",
                ["adapter"] = "codex",
                ["quotaPoolId"] = "ChatGPT",
                ["enabled"] = true,
                ["models"] = new JsonArray(new JsonObject { ["id"] = "gpt-5.5", ["label"] = "GPT-5.5", ["cli"] = "gpt-5.5", ["enabled"] = true })
            })
        });
        var data = Path.Combine(_root, "monitor-recover");
        await using var engine = new CSharpEngineConnection(data)
        {
            AppRootOverride = appRoot,
            MonitorIntervalMs = 0,
            ReadAccount = _ => Task.FromResult<ProviderAccounts.AccountMetadata?>(
                new ProviderAccounts.AccountMetadata("k-recover", "normal", "test", "2026-12-01T00:00:00.000Z")),
            DiscoverModels = _ => Task.FromResult(new JsonObject
            {
                ["ok"] = true,
                ["models"] = new JsonArray(new JsonObject { ["cli"] = "gpt-5.5", ["label"] = "GPT-5.5" })
            })
        };
        await engine.StartAsync("test", TimeSpan.FromSeconds(5));
        await engine.WaitStartupAsync(waitModels: true, waitLegacy: true);

        await WriteWhileTheEngineMayReadAsync(engine.PlanFile, "{not json");
        await engine.MonitorTickAsync();
        await WriteWhileTheEngineMayReadAsync(engine.PlanFile, new JsonObject
        {
            ["schema"] = 2,
            ["projects"] = new JsonArray(CreateProjectJson("alpha", "Alpha", new JsonArray(), data))
        }.ToJsonString());
        await engine.MonitorTickAsync();
    }

    // The engine reads plan.json in the background (startup work, the monitor). On Windows a write while it reads fails
    // "being used by another process" (Windows ARM release, 4 December 2026); the engine's own writes rename a new file
    // into place, so only a test writing the file directly needs to try again.
    static async Task WriteWhileTheEngineMayReadAsync(string file, string text)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { File.WriteAllText(file, text); return; }
            catch (IOException) when (attempt < 50) { await Task.Delay(20); }
        }
    }

    [Fact]
    public async Task Part3_routes_end_to_end_and_app_version_through_SendAsync()
    {
        var appRoot = CreateAppRoot(new JsonObject { ["schema"] = 3, ["providers"] = new JsonArray() });
        await File.WriteAllTextAsync(Path.Combine(appRoot, "chat.html"), "<html>ok</html>");
        await File.WriteAllTextAsync(Path.Combine(appRoot, "chat.css"), "body{margin:0}");
        var data = Path.Combine(_root, "part3-e2e");
        var projFolder = Path.Combine(_root, "part3-proj");
        Directory.CreateDirectory(data);
        Directory.CreateDirectory(projFolder);
        await File.WriteAllTextAsync(Path.Combine(data, "plan.json"), new JsonObject
        {
            ["schema"] = 2,
            ["projects"] = new JsonArray(CreateProjectJson("alpha", "Alpha", new JsonArray(), projFolder))
        }.ToJsonString());

        await using var engine = new CSharpEngineConnection(data)
        {
            AppRootOverride = appRoot,
            RefreshModelsOverride = false,
            MonitorIntervalMs = 0
        };
        await engine.StartAsync("v2.3.4", TimeSpan.FromSeconds(5));
        await engine.WaitStartupAsync(waitModels: true, waitLegacy: true);

        Assert.Equal("v2.3.4", engine.AppVersion);

        var appReply = await engine.SendAsync("GET", "/api/app", null);
        Assert.Equal(200, appReply.StatusCode);
        var appJson = JsonNode.Parse(appReply.Body)!.AsObject();
        Assert.Equal("v2.3.4", appJson["version"]!.GetValue<string>());
        Assert.Equal(Path.GetFullPath(engine.PlanFile), appJson["planFile"]!.GetValue<string>());
        Assert.Equal(Path.GetFullPath(engine.AttemptsFolder), appJson["attemptsDir"]!.GetValue<string>());
        Assert.Equal(Environment.ProcessId, appJson["pid"]!.GetValue<int>());

        var redirect = await engine.SendAsync("GET", "/advanced", null);
        Assert.Equal(302, redirect.StatusCode);
        Assert.Equal("/", redirect.Headers!["Location"]);

        var html = await engine.SendAsync("GET", "/", null);
        Assert.Equal(200, html.StatusCode);
        Assert.Equal("<html>ok</html>", html.Body);
        Assert.Equal("text/html; charset=utf-8", html.Headers!["Content-Type"]);

        var css = await engine.SendAsync("GET", "/chat.css", null);
        Assert.Equal(200, css.StatusCode);
        Assert.Equal("text/css; charset=utf-8", css.Headers!["Content-Type"]);

        var opened = new List<(string Kind, string Target)>();
        EngineRoutes.OpenTarget.Value = (k, t) => opened.Add((k, t));
        EngineRoutes.SkillsHome.Value = data;
        EngineRoutes.PullCommand.Value = (_, _, _) => Task.FromResult(new PrCommandResult(0, "[]", ""));
        EngineRoutes.UpdateCheck.Value = _ => Task.FromResult<NativeRelease?>(
            new NativeRelease("v2.4.0", "https://github.com/benitz94/Planwharf/releases/tag/v2.4.0", "z.zip", "https://github.com/benitz94/Planwharf/releases/download/v2.4.0/z.zip", new string('a', 64)));
        EngineRoutes.CommitGitCommand.Value = (args, _) => Task.FromResult(args[0] switch
        {
            "rev-parse" when args[1] == "--is-inside-work-tree" => new ProcessResult(0, "true\n", ""),
            "rev-parse" when args[1] == "--abbrev-ref" => new ProcessResult(0, "feat/part3\n", ""),
            "config" => new ProcessResult(0, "Captain\n", ""),
            "status" => new ProcessResult(0, " M a.txt\n", ""),
            "add" => new ProcessResult(0, "", ""),
            "commit" => new ProcessResult(0, "", ""),
            "rev-parse" when args[1] == "--short" => new ProcessResult(0, "123abcd\n", ""),
            _ => new ProcessResult(1, "", "err")
        });
        try
        {
            var openReply = await engine.SendAsync("POST", "/api/open", """{"projectId":"alpha","target":"folder"}""");
            Assert.Equal(200, openReply.StatusCode);
            Assert.Equal(("folder", projFolder), Assert.Single(opened));

            var prs = await engine.SendAsync("GET", "/api/prs?projectId=alpha", null);
            Assert.Equal(200, prs.StatusCode);
            Assert.True(JsonNode.Parse(prs.Body)!["ok"]!.GetValue<bool>());

            var stopFix = await engine.SendAsync("POST", "/api/prs/fix/stop", """{"projectId":"alpha","number":5}""");
            Assert.Equal(409, stopFix.StatusCode);

            var check = await engine.SendAsync("POST", "/api/app/updates/check", "{}");
            Assert.Equal(200, check.StatusCode);
            var checkJson = JsonNode.Parse(check.Body)!.AsObject();
            Assert.Equal("available", checkJson["state"]!.GetValue<string>());
            Assert.Equal("v2.3.4", checkJson["currentVersion"]!.GetValue<string>());
            Assert.Equal("v2.4.0", checkJson["latestVersion"]!.GetValue<string>());

            var commit = await engine.SendAsync("POST", "/api/repository/commit", """{"projectId":"alpha","message":"E2E part 3","push":false}""");
            Assert.Equal(200, commit.StatusCode);
            Assert.Equal("123abcd", JsonNode.Parse(commit.Body)!["commit"]!.GetValue<string>());

            Assert.DoesNotContain(
                EngineRoutes.Table.Values,
                handler => handler.Method.Name.Contains("NotPorted", StringComparison.Ordinal));
        }
        finally
        {
            EngineRoutes.OpenTarget.Value = null;
            EngineRoutes.SkillsHome.Value = null;
            EngineRoutes.PullCommand.Value = null;
            EngineRoutes.UpdateCheck.Value = null;
            EngineRoutes.CommitGitCommand.Value = null;
        }
    }

    [Fact]
    public async Task InWriteQueueAsync_cancelling_queued_waiter_while_active_writer_runs_unblocks_third_writer()
    {
        await using var engine = await Started();
        var writer1Entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseWriter1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writer3Ran = false;

        var writer1 = engine.InWriteQueueAsync(async () =>
        {
            writer1Entered.TrySetResult();
            await releaseWriter1.Task.ConfigureAwait(false);
            return 1;
        });
        await writer1Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        using var cts2 = new CancellationTokenSource();
        var writer2 = engine.InWriteQueueAsync(() => Task.FromResult(2), cts2.Token);
        var writer3 = engine.InWriteQueueAsync(() =>
        {
            writer3Ran = true;
            return Task.FromResult(3);
        });

        // Cancel writer 2 while writer 1 still owns the queue (hits !previous.IsCompleted ContinueWith branch).
        cts2.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => writer2).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(writer3Ran);

        releaseWriter1.SetResult();
        Assert.Equal(1, await writer1.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(3, await writer3.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(writer3Ran);
    }

    [Fact]
    public async Task StartAsync_fails_closed_on_malformed_lock_and_when_starter_notebook_is_missing()
    {
        var corruptDir = Path.Combine(_root, "corrupt-lock-" + Guid.NewGuid().ToString("N"));
        var corruptAttempts = Path.Combine(corruptDir, ".attempts-plan");
        Directory.CreateDirectory(corruptAttempts);
        var starterRoot = CreateAppRoot(new JsonObject { ["schema"] = 3, ["providers"] = new JsonArray() });
        File.Copy(Path.Combine(starterRoot, "fixtures", "starter-notebook.json"), Path.Combine(corruptDir, "plan.json"));
        var lockPath = Path.Combine(corruptAttempts, "app-instance.json");
        File.WriteAllText(lockPath, "{not-valid-json");
        File.SetLastWriteTimeUtc(lockPath, DateTime.UtcNow.AddSeconds(2));

        await using (var engineCorrupt = new CSharpEngineConnection(corruptDir)
        {
            AppRootOverride = starterRoot,
            RefreshModelsOverride = false
        })
        {
            await Assert.ThrowsAnyAsync<Exception>(() => engineCorrupt.StartAsync("test", TimeSpan.FromMilliseconds(50)));
            Assert.False(Directory.EnumerateFiles(corruptAttempts, "*.invalid-*").Any());
        }

        var missingDir = Path.Combine(_root, "missing-plan-" + Guid.NewGuid().ToString("N"));
        var emptyAppRoot = Path.Combine(_root, "empty-app-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(missingDir);
        Directory.CreateDirectory(emptyAppRoot);

        await using var engineMissing = new CSharpEngineConnection(missingDir)
        {
            AppRootOverride = emptyAppRoot,
            RefreshModelsOverride = false
        };
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => engineMissing.StartAsync("test", TimeSpan.FromSeconds(2)));
        Assert.Contains("Planwharf could not start", ex.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(missingDir, ".attempts-plan", "app-instance.json")));
    }

    [Fact]
    public async Task CompleteTasks_and_PrepareTask_route_notebook_writes_through_SaveNotebookAsync()
    {
        var appRoot = CreateAppRoot(new JsonObject
        {
            ["schema"] = 3,
            ["providers"] = new JsonArray(new JsonObject
            {
                ["id"] = "codex",
                ["label"] = "ChatGPT",
                ["adapter"] = "codex",
                ["enabled"] = true,
                ["models"] = new JsonArray(new JsonObject { ["id"] = "gpt-5.5", ["label"] = "GPT-5.5", ["cli"] = "gpt-5.5", ["enabled"] = true })
            })
        });
        var data = Path.Combine(_root, "save-seam-" + Guid.NewGuid().ToString("N"));
        var runningTask = new JsonObject
        {
            ["id"] = "task-run",
            ["projectId"] = "alpha",
            ["revision_id"] = 1,
            ["title"] = "Running work",
            ["detail"] = "Detail",
            ["status"] = "running",
            ["executionVersion"] = 2
        };
        Directory.CreateDirectory(data);
        File.WriteAllText(
            Path.Combine(data, "plan.json"),
            new JsonObject
            {
                ["schema"] = 2,
                ["projects"] = new JsonArray(CreateProjectJson("alpha", "Alpha", new JsonArray(runningTask)))
            }.ToJsonString());

        await using var engine = new CSharpEngineConnection(data)
        {
            AppRootOverride = appRoot,
            RefreshModelsOverride = false,
            MonitorIntervalMs = 0
        };
        await engine.StartAsync("test", TimeSpan.FromSeconds(5));
        await engine.WaitStartupAsync(waitModels: true, waitLegacy: true);

        var saveHooks = 0;
        engine.BeforeNotebookSave = _ =>
        {
            Interlocked.Increment(ref saveHooks);
            throw new IOException("simulated save failure");
        };

        await Assert.ThrowsAsync<IOException>(() => engine.Orchestrator.Options.PrepareTask!(
            new OrchestratorLeadQuestions.TaskPreparationRequest("alpha", "Fail save", () => true),
            CancellationToken.None).AsTask());

        var planBefore = await engine.Orchestrator.Options.ReadPlan!(CancellationToken.None);
        var fp = OrchestratorState.JobFingerprint(planBefore.Projects[0].Tasks![0]);
        await Assert.ThrowsAsync<IOException>(() => engine.Orchestrator.Options.CompleteTasks!(
            [new CompletedNotebookTask("alpha", "task-run", fp, "att-1", "mt-1")],
            CancellationToken.None));

        Assert.Equal(2, Volatile.Read(ref saveHooks));

        // Queue recovers after failed writes.
        engine.BeforeNotebookSave = null;
        var prepared = await engine.Orchestrator.Options.PrepareTask!(
            new OrchestratorLeadQuestions.TaskPreparationRequest("alpha", "Succeeded after recovery", () => true),
            CancellationToken.None);
        Assert.True(prepared["ok"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Concurrent_accounts_add_with_models_json_and_orchestrator_snapshot_preserves_every_account()
    {
        var appRoot = CreateAppRoot(new JsonObject
        {
            ["schema"] = 3,
            ["providers"] = new JsonArray(new JsonObject
            {
                ["id"] = "claude",
                ["label"] = "Claude Code",
                ["adapter"] = "claude",
                ["quotaPoolId"] = "Claude",
                ["enabled"] = true,
                ["models"] = new JsonArray(new JsonObject { ["id"] = "claude-sonnet", ["label"] = "Claude Sonnet", ["cli"] = "claude-sonnet", ["enabled"] = true })
            })
        });
        var data = Path.Combine(_root, "conc-accounts-" + Guid.NewGuid().ToString("N"));
        var engine = new CSharpEngineConnection(data)
        {
            AppRootOverride = appRoot,
            RefreshModelsOverride = false,
            MonitorIntervalMs = 0,
            RequestTimeout = TimeSpan.FromSeconds(10),
            ShutdownTimeout = TimeSpan.FromSeconds(10),
            ReadAccount = _ => Task.FromResult<ProviderAccounts.AccountMetadata?>(
                new ProviderAccounts.AccountMetadata("fake-account", "normal", "test", "2026-12-01T00:00:00.000Z"))
        };
        await WithEngineCleanupAsync(engine, async () =>
        {
            await engine.StartAsync("test", TimeSpan.FromSeconds(5));
            await engine.WaitStartupAsync(waitModels: true, waitLegacy: true);
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var addTasks = Enumerable.Range(0, 6)
                .Select(_ => Task.Run(async () =>
                {
                    await start.Task;
                    return await engine.SendAsync("POST", "/api/accounts", """{"providerId":"claude"}""");
                })).ToArray();
            var readTasks = Enumerable.Range(0, 12)
                .Select(i => Task.Run(async () =>
                {
                    await start.Task;
                    return await engine.SendAsync("GET", i % 2 == 0 ? "/models.json" : "/api/orchestrator?readOnly=1", null);
                })).ToArray();
            start.TrySetResult();
            var requests = addTasks.Concat(readTasks).ToArray();
            try { await Task.WhenAll(requests); }
            catch
            {
                var failures = requests.Where(task => task.IsFaulted)
                    .SelectMany(task => task.Exception!.InnerExceptions).ToArray();
                if (failures.Length > 0) throw new AggregateException("Concurrent requests failed", failures);
                throw;
            }

            var addReplies = addTasks.Select(task => task.Result).ToArray();
            var readReplies = readTasks.Select(task => task.Result).ToArray();
            var logFile = Path.Combine(data, "native-csharp.log");
            // The engine can still be writing its log: on Windows a plain read is then refused.
            string[] LogLines()
            {
                using var log = new StreamReader(new FileStream(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                return log.ReadToEnd().Split('\n');
            }
            var routeFailures = File.Exists(logFile)
                ? LogLines().Where(line => line.Contains("route ", StringComparison.Ordinal)
                    && line.Contains(" failed:", StringComparison.Ordinal)).Take(1).ToArray()
                : [];
            for (var i = 0; i < addReplies.Length; i++)
                Assert.True(addReplies[i].StatusCode == 200,
                    $"Account add {i} returned {addReplies[i].StatusCode}: " + addReplies[i].Body
                    + Environment.NewLine + string.Join(Environment.NewLine, routeFailures));
            for (var i = 0; i < readReplies.Length; i++)
            {
                Assert.True(readReplies[i].StatusCode == 200,
                    $"Read {i} ({(i % 2 == 0 ? "models.json" : "orchestrator snapshot")}) returned {readReplies[i].StatusCode}: "
                    + readReplies[i].Body + Environment.NewLine + string.Join(Environment.NewLine, routeFailures));
                var json = JsonNode.Parse(readReplies[i].Body)!;
                var models = i % 2 == 0 ? json.AsArray() : json["models"]!.AsArray();
                Assert.Equal(models.Count, models.Select(model => model!["id"]!.GetValue<string>()).Distinct(StringComparer.Ordinal).Count());
            }

            var createdFolders = addReplies
                .Select(reply => JsonNode.Parse(reply.Body)!["folder"]!.GetValue<string>())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            Assert.Equal(6, createdFolders.Count);

            var accountsFile = Path.Combine(engine.AttemptsFolder, "accounts.json");
            var accountsRoot = Path.Combine(engine.AttemptsFolder, "accounts");
            var persistedAccounts = AccountFolders.ReadAccounts(accountsFile, accountsRoot);
            Assert.Equal(6, persistedAccounts.Count);
            Assert.True(createdFolders.SetEquals(persistedAccounts.Select(account => account.Folder)));
            Assert.All(persistedAccounts, account => Assert.True(Directory.Exists(account.Folder)));
            Assert.Equal(6, JsonNode.Parse(File.ReadAllText(accountsFile))!.AsArray().Count);

            var finalModels = await engine.SendAsync("GET", "/models.json", null);
            Assert.Equal(200, finalModels.StatusCode);
            var modelArray = JsonNode.Parse(finalModels.Body)!.AsArray();
            Assert.Equal(7, modelArray.Count);
            Assert.Equal(7, modelArray.Select(model => model!["id"]!.GetValue<string>()).Distinct(StringComparer.Ordinal).Count());
            var finalSnapshot = await engine.SendAsync("GET", "/api/orchestrator?readOnly=1", null);
            Assert.Equal(200, finalSnapshot.StatusCode);
            Assert.Equal(7, JsonNode.Parse(finalSnapshot.Body)!["models"]!.AsArray().Count);
        });
        Assert.IsType<JsonObject>(JsonNode.Parse(File.ReadAllText(engine.Orchestrator.State.StateFile!)));
    }

    [Fact]
    public void Phone_snapshot_keeps_each_step_model_so_telegram_shows_build_and_verify()
    {
        static PlainSubTask Sub(string id, string title, string status, string model) => new(id, title, status, null,
            new JsonObject { ["id"] = id, ["title"] = title, ["status"] = status, ["assignedModelId"] = model });
        var snap = new OrchestratorStateSnapshot
        {
            Models = [new ModelInfo("gpt", "GPT Builder"), new ModelInfo("sonnet", "Claude Sonnet")],
            Projects = [new ProjectSnapshot
            {
                Id = "p1",
                LeadLabel = "Lead Opus",
                SubTasks = [Sub("s1", "Build the list", "COMPLETE", "gpt"), Sub("s2", "Verify the work independently", "RUNNING", "sonnet")]
            }]
        };

        var json = CSharpEngineConnection.PhoneSnapshot(snap)!;
        var crew = Phone.CrewOfProject(json["projects"]![0], json["models"])!;

        Assert.Equal("GPT Builder", crew["build"]![0]!["name"]!.GetValue<string>());
        Assert.Equal("✅", crew["build"]![0]!["state"]!.GetValue<string>());
        Assert.Equal("Claude Sonnet", crew["verify"]![0]!["name"]!.GetValue<string>());
        Assert.Equal("⚙️", crew["verify"]![0]!["state"]!.GetValue<string>());
    }

    static JsonObject ReadLock(CSharpEngineConnection engine)
    {
        var file = Path.Combine(engine.AttemptsFolder, "app-instance.json");
        return (JsonObject)JsonNode.Parse(File.ReadAllText(file))!;
    }

    async Task<CSharpEngineConnection> Started()
    {
        var folder = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        var engine = new CSharpEngineConnection(folder) { RefreshModelsOverride = false };
        await engine.StartAsync("test", TimeSpan.FromSeconds(5));
        return engine;
    }

    string CreateAppRoot(JsonObject catalog)
    {
        var root = Path.Combine(_root, "app-" + Guid.NewGuid().ToString("N"));
        var fixtures = Path.Combine(root, "fixtures");
        Directory.CreateDirectory(fixtures);
        File.WriteAllText(Path.Combine(root, "models.json"), catalog.ToJsonString());
        File.WriteAllText(Path.Combine(fixtures, "starter-notebook.json"), new JsonObject
        {
            ["schema"] = 2,
            ["projects"] = new JsonArray(CreateProjectJson("alpha", "Alpha", new JsonArray()))
        }.ToJsonString());
        return root;
    }

    static JsonObject CreateProjectJson(string id, string name, JsonArray tasks, string? folder = null)
    {
        var proj = new JsonObject { ["id"] = id, ["name"] = name };
        if (folder is not null) proj["folder"] = folder;
        return new JsonObject
        {
            ["schema"] = 1,
            ["project"] = proj,
            ["revisions"] = new JsonArray(new JsonObject
            {
                ["id"] = 1,
                ["mode"] = "manual",
                ["title"] = "Start",
                ["createdAt"] = "2026-12-01T00:00:00.000Z",
                ["direction"] = "Build " + name,
                ["state"] = "Ready",
                ["closed"] = new JsonArray(),
                ["open"] = new JsonArray()
            }),
            ["tasks"] = tasks
        };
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

public sealed class CSharpEngineStartDiaryTests
{
    [Fact]
    public async Task A_program_that_never_answers_does_not_hold_the_first_screen_and_the_diary_names_it()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pw-diary-" + Guid.NewGuid().ToString("N"));
        var (accounts, models) = (CSharpEngineConnection.AccountSyncLimit, CSharpEngineConnection.ModelSyncLimit);
        CSharpEngineConnection.ModelSyncLimit = TimeSpan.FromMilliseconds(300);
        var never = new TaskCompletionSource<System.Text.Json.Nodes.JsonObject>();
        var connection = new CSharpEngineConnection(dir)
        {
            DiscoverModels = _ => never.Task, MonitorIntervalMs = 0,
            // The programs installed on this computer are not asked: a slow one made this test fail there.
            ReadAccount = _ => Task.FromResult<ProviderAccounts.AccountMetadata?>(null)
        };
        try
        {
            await connection.StartAsync("v0.0.1", TimeSpan.FromSeconds(10));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var reply = await connection.SendAsync("GET", "/api/orchestrator", null);
            Assert.Equal(200, reply.StatusCode);
            Assert.True(clock.ElapsedMilliseconds < 10000, "the first snapshot waited " + clock.ElapsedMilliseconds + " ms");
            // The engine may be writing the diary right now: on Windows read it the way a viewer would, sharing it.
            string diary;
            using (var stream = new FileStream(Path.Combine(dir, "native-csharp.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream)) diary = reader.ReadToEnd();
            Assert.Contains("lock taken after", diary);
            Assert.Contains("accepting requests after", diary);
            Assert.Contains("request GET /api/orchestrator", diary);
        }
        finally
        {
            never.TrySetResult(new System.Text.Json.Nodes.JsonObject { ["ok"] = false });
            (CSharpEngineConnection.AccountSyncLimit, CSharpEngineConnection.ModelSyncLimit) = (accounts, models);
            await connection.DisposeAsync();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
