using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Planwharf.Engine;

namespace Planwharf.Native.Core;

// In-process engine. No listening port and no Node child. One owner of the shared data folder,
// one FIFO writer for notebook mutations, and the same plan.json / .attempts-plan paths as Node.
public sealed class CSharpEngineConnection(string dataFolder) : IEngineConnection, IEngineServices
{
    // Shown when a live owner already holds this data, including a Node owner that published a URL.
    internal const string AlreadyUsingMessage = "Planwharf is already using this data. Close the other Planwharf and try again.";

    static readonly Regex WindowsPlanwharf = new(@"node\.exe|Planwharf", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    static readonly Regex UnixPlanwharf = new(@"node|Planwharf", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    readonly object _queueGate = new();
    readonly AsyncLocal<int> _writeDepth = new();
    Task _queueTail = Task.CompletedTask;
    int _writesActive;
    int _accepting;
    int _acceptCallbacks = 1;
    int _disposeOnce;
    string? _ownerId;
    string? _lockFile;

    public string DataFolder { get; private set; } = ServerHost.ResolveDataFolder(dataFolder);
    public string PlanFile { get; private set; } = Path.Combine(ServerHost.ResolveDataFolder(dataFolder), "plan.json");
    public string AttemptsFolder { get; private set; } = Path.Combine(ServerHost.ResolveDataFolder(dataFolder), ".attempts-plan");
    public Func<string> Now { get; } = () => DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
    public Orchestrator Orchestrator => _orchestrator ?? throw NotAnswering();
    public ProviderModels.IProviderModelsInstance? ProviderModels { get; private set; }

    Orchestrator? _orchestrator;

    // Sheet part 2 starts the four-second monitor. DisposeAsync clears this first so a callback
    // that is already queued does not start new work. Part 2 must add, inside MonitorTick:
    // account sync, the plan.json.settings.json settings file, the plan version hash, repository
    // refresh, a tick while work is watching, and the autonomy and quota ticks. None of those run here.
    internal int AcceptCallbacks => Volatile.Read(ref _acceptCallbacks);

    internal void MonitorTick()
    {
        if (Volatile.Read(ref _acceptCallbacks) == 0 || Volatile.Read(ref _accepting) == 0) return;
    }

    public async Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default)
    {
        if (Volatile.Read(ref _accepting) != 0) return;
        _ = version;
        DataFolder = ServerHost.ResolveDataFolder(dataFolder);
        PlanFile = Path.Combine(DataFolder, "plan.json");
        AttemptsFolder = Path.Combine(DataFolder, ".attempts-plan");
        Directory.CreateDirectory(DataFolder);
        CopyStarterNotebook();
        if (!File.Exists(PlanFile)) throw new InvalidOperationException(Strings.T("Planwharf could not start"));
        Directory.CreateDirectory(AttemptsFolder);
        await AcquireOwnershipAsync(timeout, ct).ConfigureAwait(false);
        try
        {
            _orchestrator = CreateOrchestrator();
        }
        catch
        {
            ReleaseIfOwner();
            throw;
        }
        Volatile.Write(ref _accepting, 1);
    }

    // Same first-start copy as ServerHost: the bundled starter notebook, only when plan.json is absent.
    void CopyStarterNotebook()
    {
        if (File.Exists(PlanFile)) return;
        var app = ServerHost.FindAppFolder(AppContext.BaseDirectory);
        if (app is null) return;
        var starter = Path.Combine(app, "fixtures", "starter-notebook.json");
        if (File.Exists(starter)) File.Copy(starter, PlanFile);
    }

    async Task AcquireOwnershipAsync(TimeSpan timeout, CancellationToken ct)
    {
        var lockFile = Path.Combine(AttemptsFolder, "app-instance.json");
        var ownerId = Guid.NewGuid().ToString("D");
        var deadline = DateTime.UtcNow + (timeout < TimeSpan.Zero ? TimeSpan.Zero : timeout);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (DateTime.UtcNow >= deadline) throw new InvalidOperationException(AlreadyUsing());
            try
            {
                WriteExclusive(lockFile, LockJson(ownerId));
                _ownerId = ownerId;
                _lockFile = lockFile;
                return;
            }
            catch (IOException error) when (IsFileExists(error))
            {
                if (!await RecoverOrRefuseAsync(lockFile, timeout, deadline, ct).ConfigureAwait(false))
                    throw new InvalidOperationException(AlreadyUsing());
            }
        }
    }

    // Returns true when the caller should try the exclusive create again.
    // A live owner, including one with a URL, is refused here. Dead and stale malformed locks are removed
    // only when their bytes are still the bytes we read. Invalid evidence is kept beside the lock.
    async Task<bool> RecoverOrRefuseAsync(string lockFile, TimeSpan timeout, DateTime deadline, CancellationToken ct)
    {
        string raw;
        try { raw = File.ReadAllText(lockFile); }
        catch (FileNotFoundException) { return true; }
        catch { throw new InvalidOperationException(AlreadyUsing()); }

        JsonObject? existing = null;
        var malformed = false;
        try
        {
            existing = JsonNode.Parse(raw) as JsonObject;
            if (existing is null || !TryPid(existing["pid"], out _) || existing["planFile"] is not JsonValue plan || plan.GetValueKind() != System.Text.Json.JsonValueKind.String)
                malformed = true;
        }
        catch (System.Text.Json.JsonException) { malformed = true; }

        if (malformed || existing is null)
        {
            var staleAfter = TimeSpan.FromMilliseconds(Math.Min(1000, Math.Max(0, timeout.TotalMilliseconds / 2)));
            DateTime written;
            try { written = File.GetLastWriteTimeUtc(lockFile); }
            catch (FileNotFoundException) { return true; }
            if (DateTime.UtcNow - written > staleAfter)
            {
                PreserveInvalid(lockFile, raw);
                RemoveUnchanged(lockFile, raw);
                return true;
            }
            var pause = deadline - DateTime.UtcNow;
            if (pause <= TimeSpan.Zero) return false;
            await Task.Delay(pause < TimeSpan.FromMilliseconds(100) ? pause : TimeSpan.FromMilliseconds(100), ct).ConfigureAwait(false);
            return true;
        }

        if (!TryPid(existing["pid"], out var pid)) return false;
        bool alive;
        try { alive = Runner.IsProcessAlive(pid); }
        catch { return false; }
        if (alive && !PidIsPlanwharf(pid)) alive = false;
        if (!alive)
        {
            RemoveUnchanged(lockFile, raw);
            return true;
        }
        // Live owner. Do not attach, do not read its URL, do not delete the lock, do not kill the process.
        return false;
    }

    static void PreserveInvalid(string lockFile, string raw)
    {
        var evidence = lockFile + ".invalid-" + Guid.NewGuid().ToString("D");
        try { WriteExclusive(evidence, raw); }
        catch (IOException error) when (IsFileExists(error)) { }
    }

    static void RemoveUnchanged(string lockFile, string raw)
    {
        try
        {
            if (File.ReadAllText(lockFile) != raw) return;
            File.Delete(lockFile);
        }
        catch (FileNotFoundException) { }
    }

    static void WriteExclusive(string path, string text)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var bytes = Utf8.GetBytes(text);
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush(true);
    }

    string LockJson(string ownerId)
    {
        // A C# owner has no URL. Key order matches the launcher's JSON.stringify insertion order.
        var record = new JsonObject
        {
            ["pid"] = Environment.ProcessId,
            ["ownerId"] = ownerId,
            ["planFile"] = Path.GetFullPath(PlanFile)
        };
        return record.ToJsonString();
    }

    static string AlreadyUsing() => Strings.T(AlreadyUsingMessage);

    static bool TryPid(JsonNode? node, out int pid)
    {
        pid = 0;
        return node is JsonValue value && value.TryGetValue<int>(out pid) && pid > 0;
    }

    static bool IsFileExists(IOException error)
    {
        var code = error.HResult & 0xFFFF;
        return code is 80 or 183 or 17;
    }

    // This process is the C# engine (in production its image is Planwharf; a test host is not renamed).
    // Any other pid uses the same image test as planwharf.cjs: node.exe or Planwharf on Windows,
    // node or Planwharf on Linux. macOS has no /proc, so an unreadable image stays "alive owner".
    static bool PidIsPlanwharf(int pid)
    {
        if (pid == Environment.ProcessId) return true;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var start = new ProcessStartInfo("tasklist", ["/FI", "PID eq " + pid.ToString(CultureInfo.InvariantCulture), "/FO", "CSV", "/NH"])
                {
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var process = Process.Start(start);
                if (process is null) return true;
                var output = process.StandardOutput.ReadToEnd();
                process.WaitForExit(3000);
                return WindowsPlanwharf.IsMatch(output);
            }
            var id = pid.ToString(CultureInfo.InvariantCulture);
            var command = File.ReadAllText("/proc/" + id + "/cmdline");
            var image = File.ResolveLinkTarget("/proc/" + id + "/exe", returnFinalTarget: false)?.FullName ?? "";
            return UnixPlanwharf.IsMatch(command + " " + image);
        }
        catch { return true; }
    }

    Orchestrator CreateOrchestrator()
    {
        var attempts = AttemptEngine.Create(AttemptsFolder);
        Orchestrator? created = null;
        var sentinel = Sentinel.CreateSentinel(new SentinelEngine(), new SentinelHooks
        {
            IsAlive = attempt =>
            {
                var pid = created?.PidFor(attempt);
                return pid is > 0 && Runner.IsProcessAlive(pid.Value);
            }
        });
        created = Orchestrator.Create(new OrchestratorOptions
        {
            Dir = AttemptsFolder,
            ReadPlan = ReadPlanAsync,
            Attempts = attempts,
            Sentinel = sentinel,
            Phase2 = true,
            EnforceSessionBoundary = true,
            Now = Now,
            Files = new ExecutionFiles(),
            RunExclusive = work => InWriteQueueAsync(async () => { await work().ConfigureAwait(false); return 0; }),
            IsProcessAlive = Runner.IsProcessAlive,
            KillWorker = Runner.KillWorker,
            SpawnWorker = LaunchWorker,
            InspectFolder = OrchestratorState.DefaultInspectJson,
            AskModel = new PromptedLead(),
            AbortAsk = key => { Runner.AbortAsk(key); },
            AbortSupervisor = () => { Runner.AbortSupervisor(); },
            Providers = LoadProviders()
        });
        ProviderModels = CreateModels(created.ProviderDefinitions);
        return created;
    }

    static JsonObject LaunchWorker(JsonObject info)
    {
        var launched = Runner.SpawnWorker(info);
        return new JsonObject { ["pid"] = launched.Pid, ["logPath"] = launched.LogPath, ["inputPath"] = launched.InputPath };
    }

    JsonArray? LoadProviders()
    {
        var app = ServerHost.FindAppFolder(AppContext.BaseDirectory);
        if (app is null) return null;
        var modelsFile = Path.Combine(app, "models.json");
        if (!File.Exists(modelsFile)) return null;
        if (JsonNode.Parse(File.ReadAllText(modelsFile)) is not JsonObject catalog) return null;
        return catalog["providers"] as JsonArray;
    }

    Planwharf.Engine.ProviderModels.IProviderModelsInstance CreateModels(JsonArray providers)
    {
        var models = new List<JsonObject>();
        var copies = new List<JsonObject>();
        foreach (var provider in providers.OfType<JsonObject>())
        {
            copies.Add((JsonObject)provider.DeepClone());
            if (provider["models"] is not JsonArray rows) continue;
            foreach (var row in rows.OfType<JsonObject>()) models.Add((JsonObject)row.DeepClone());
        }
        return Planwharf.Engine.ProviderModels.CreateProviderModels(models, new Planwharf.Engine.ProviderModels.ProviderModelsOptions
        {
            Providers = copies,
            CacheFile = Path.Combine(AttemptsFolder, "provider-model-catalogs.json")
        });
    }

    async Task<NotebookPlan> ReadPlanAsync(CancellationToken ct)
    {
        var text = await File.ReadAllTextAsync(PlanFile, ct).ConfigureAwait(false);
        if (JsonNode.Parse(text) is not JsonObject root || !Plan.Validate(root))
            throw new InvalidOperationException(Strings.T("The plan file is invalid."));
        return NotebookFrom(root);
    }

    static NotebookPlan NotebookFrom(JsonObject root)
    {
        var projects = new List<NotebookProject>();
        if (root["schema"] is JsonValue schema && schema.TryGetValue<int>(out var number) && number == 2 && root["projects"] is JsonArray list)
        {
            foreach (var item in list.OfType<JsonObject>()) projects.Add(ProjectFrom(item));
        }
        else projects.Add(ProjectFrom(root));
        return new NotebookPlan(projects, (JsonObject)root.DeepClone());
    }

    static NotebookProject ProjectFrom(JsonObject item)
    {
        var project = item["project"] as JsonObject;
        var tasks = new List<NotebookTask>();
        if (item["tasks"] is JsonArray rows)
        {
            foreach (var node in rows.OfType<JsonObject>())
            {
                tasks.Add(new NotebookTask(
                    Text(node["id"]),
                    Text(node["title"]),
                    Text(node["detail"]),
                    Text(node["status"]),
                    TextOrNull(node["revision_id"]),
                    node["executionVersion"] is JsonValue version && version.TryGetValue<int>(out var execution) ? execution : 1,
                    Raw: (JsonObject)node.DeepClone()));
            }
        }
        return new NotebookProject(
            Text(project?["id"]),
            Text(project?["name"]),
            TextOrNull(project?["folder"]),
            TextOrNull(project?["github"]),
            Tasks: tasks,
            Raw: (JsonObject)item.DeepClone());
    }

    static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";
    static string? TextOrNull(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    // FIFO single writer, matching server.cjs enqueue. Nested work from the writer runs immediately.
    // A failure still opens the gate, so the next mutation is not stuck behind it.
    // Cancellation abandons only a writer that has not started. A started mutation runs to completion.
    public async Task<T> InWriteQueueAsync<T>(Func<Task<T>> work, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (_writeDepth.Value > 0) return await work().ConfigureAwait(false);

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task previous;
        lock (_queueGate)
        {
            previous = _queueTail;
            _queueTail = gate.Task;
        }
        try
        {
            await previous.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (!previous.IsCompleted)
                _ = previous.ContinueWith(_ => gate.TrySetResult(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            else gate.TrySetResult();
            throw;
        }
        if (ct.IsCancellationRequested)
        {
            gate.TrySetResult();
            throw new OperationCanceledException(ct);
        }

        Interlocked.Increment(ref _writesActive);
        _writeDepth.Value = 1;
        try
        {
            return await work().ConfigureAwait(false);
        }
        finally
        {
            _writeDepth.Value = 0;
            Interlocked.Decrement(ref _writesActive);
            gate.TrySetResult();
        }
    }

    // Tests substitute a dispatcher. Production leaves this null and calls EngineRoutes.DispatchAsync.
    internal static Func<EngineRequest, IEngineServices, CancellationToken, Task<EngineReply>>? TestDispatch { get; set; }
    internal TimeSpan RequestTimeout { get; set; } = TimeSpan.FromMinutes(15);
    internal TimeSpan ShutdownTimeout { get; set; } = TimeSpan.FromSeconds(30);
    internal List<string> LifetimeTrace { get; } = [];

    public async Task<EngineReply> SendAsync(string method, string path, string? jsonBody, CancellationToken ct = default)
    {
        if (Volatile.Read(ref _accepting) == 0 || _orchestrator is null) throw NotAnswering();
        ct.ThrowIfCancellationRequested();
        if (jsonBody is not null)
        {
            try { JsonNode.Parse(jsonBody); }
            catch (System.Text.Json.JsonException) { return ErrorReply(400, Strings.T("Request unreadable.")); }
        }
        var request = new EngineRequest(method, path, jsonBody);
        // Dispatch keeps the caller's token. The deadline is a second token, linked only for the wait,
        // so a timeout does not cancel a notebook mutation that has already started.
        var dispatch = TestDispatch is not null
            ? TestDispatch(request, this, ct)
            : EngineRoutes.DispatchAsync(request, this, ct);
        var timeout = RequestTimeout < TimeSpan.Zero ? TimeSpan.Zero : RequestTimeout;
        using var deadline = new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
        if (timeout == TimeSpan.Zero) deadline.Cancel();
        else deadline.CancelAfter(timeout);
        var delay = Task.Delay(Timeout.InfiniteTimeSpan, linked.Token);
        try
        {
            try { await Task.WhenAny(dispatch, delay).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            if (dispatch.IsCompleted) return await FinishDispatch(dispatch).ConfigureAwait(false);
            if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
            // The deadline won. A mutation still inside the writer is drained before the timeout is answered.
            if (Volatile.Read(ref _writesActive) > 0)
            {
                try { await dispatch.ConfigureAwait(false); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch { /* reconciled: the mutation finished or failed; the caller still hears the timeout */ }
            }
            throw new TimeoutException(Strings.Format("Planwharf did not answer within {0:0} seconds.", timeout.TotalSeconds));
        }
        finally
        {
            try { deadline.Cancel(); }
            catch (ObjectDisposedException) { }
        }
    }

    static async Task<EngineReply> FinishDispatch(Task<EngineReply> dispatch)
    {
        try { return await dispatch.ConfigureAwait(false); }
        catch (OperationCanceledException) { throw; }
        catch (TimeoutException) { throw; }
        catch (Exception error) { return MapFailure(error); }
    }

    public EngineReply NotPorted(string method, string path) =>
        ErrorReply(501, Strings.Format("{0} {1} is not available in the C# engine yet.", method, path));

    static EngineReply MapFailure(Exception error)
    {
        if (error is EngineStatusException status)
            return status.ResponseBody is not null
                ? new EngineReply(status.StatusCode, status.ResponseBody)
                : ErrorReply(status.StatusCode, status.Message, status.Field);
        if (error is System.Text.Json.JsonException or ArgumentException or FormatException)
            return ErrorReply(400, error.Message);
        if (error is KeyNotFoundException or FileNotFoundException or DirectoryNotFoundException)
            return ErrorReply(404, error.Message);
        return ErrorReply(500, Strings.T("Failed to read or save file. No revision was added."));
    }

    static EngineReply ErrorReply(int status, string message, string field = "error")
    {
        var body = new JsonObject { [field] = message };
        return new EngineReply(status, body.ToJsonString());
    }

    static InvalidOperationException NotAnswering() => new(Strings.T("Planwharf is not answering: "));

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposeOnce, 1) != 0) return;
        Volatile.Write(ref _acceptCallbacks, 0);
        Volatile.Write(ref _accepting, 0);
        Note("stop");
        Task tail;
        lock (_queueGate) tail = _queueTail;
        var closed = false;
        try
        {
            await tail.WaitAsync(ShutdownTimeout).ConfigureAwait(false);
            Note("drain");
            if (_orchestrator is not null)
            {
                await _orchestrator.ShutdownAsync().WaitAsync(ShutdownTimeout).ConfigureAwait(false);
                Note("shutdown");
            }
            closed = true;
        }
        catch (TimeoutException) { Note("timeout"); }
        catch (Exception) { Note("uncertain"); }
        if (!closed)
        {
            // Fail closed: a write or shutdown may still be in progress. Leave the lock.
            throw new InvalidOperationException(AlreadyUsing());
        }
        if (!ReleaseIfOwner())
        {
            Note("kept-lock");
            throw new InvalidOperationException(AlreadyUsing());
        }
        Note("release");
    }

    bool ReleaseIfOwner()
    {
        if (_lockFile is null || _ownerId is null) return true;
        try
        {
            var raw = File.ReadAllText(_lockFile);
            if (JsonNode.Parse(raw) is not JsonObject record) return false;
            if (record["ownerId"]?.GetValue<string>() != _ownerId) return false;
            File.Delete(_lockFile);
            return !File.Exists(_lockFile);
        }
        catch (FileNotFoundException) { return true; }
        catch { return false; }
    }

    void Note(string step)
    {
        lock (LifetimeTrace) LifetimeTrace.Add(step);
    }

    // ChatMode.TalkInstruction and AdditionInstruction are the hooks Runner.AskPrompt already takes.
    // SavingMode.LeadInstruction has no parameter there: Runner.AskPrompt writes the same sentences
    // from the focus saving mode. BlockedReason, LeadFallbackNote, VerifyLightNote and ChangedSentence
    // are produced inside the engine, not injected through OrchestratorOptions.
    sealed class PromptedLead : OrchestratorLeadQuestions.ILeadModelAdapter
    {
        public async ValueTask<OrchestratorLeadQuestions.LeadSpokenResponse> AskModelAsync(
            OrchestratorLeadQuestions.LeadAskInvocation invocation, CancellationToken cancellationToken = default)
        {
            var info = new JsonObject
            {
                ["question"] = invocation.Question,
                ["model"] = invocation.Model.Data.DeepClone(),
                ["projectId"] = invocation.ProjectId,
                ["askKey"] = invocation.AskKey,
                ["folder"] = invocation.Folder,
                ["github"] = invocation.Github,
                ["state"] = invocation.State.DeepClone(),
                ["chatMode"] = invocation.ChatMode,
                ["workRunning"] = invocation.WorkRunning,
                ["purpose"] = invocation.Purpose,
                ["allowActions"] = invocation.AllowActions
            };
            if (!string.IsNullOrEmpty(invocation.GrillKind))
            {
                info["grillKind"] = invocation.GrillKind;
                info["extraPrompt"] = Strings.T("ACTIVE GRILL ME SESSION:") + "\n" + Strings.T("Conduct the interview in this chat. Use the selected project goal, existing decisions and prior answers. Inspect available project facts with your lead tools. Ask the currently answerable frontier, one decision per question, each with your recommended answer, then wait for the user. Do not create implementation tasks, modify project source or dispatch workers. Only an explicit Start or approval after clarification may prepare execution.");
            }
            // ChatMode.TalkInstruction and ChatMode.AdditionInstruction are passed in below.
            // SavingMode.LeadInstruction has no parameter on AskPrompt: that method already writes the
            // same Safe and Ultra safe sentences from state.focus.savingMode. BlockedReason,
            // LeadFallbackNote, VerifyLightNote and ChangedSentence are engine notes, not this call.
            var spoken = await Runner.AskOrchestratorAsync(info, talkInstruction: ChatMode.TalkInstruction, additionInstruction: ChatMode.AdditionInstruction).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return new OrchestratorLeadQuestions.LeadSpokenResponse(
                spoken.Answer, spoken.Thinking, spoken.Ms, Failure: spoken.Failure, Diagnostic: spoken.Diagnostic,
                ProcessExit: spoken.ProcessExit, Tokens: spoken.Tokens, Error: spoken.Error);
        }
    }
}

// A failure the in-process dispatcher can throw so SendAsync maps it to the HTTP status and body
// the facade already understands. Field is "error" or "reason". ResponseBody, when set, is returned unchanged.
public sealed class EngineStatusException : Exception
{
    public int StatusCode { get; }
    public string Field { get; }
    public string? ResponseBody { get; }

    public EngineStatusException(int statusCode, string message, string field = "error", string? responseBody = null)
        : base(message)
    {
        StatusCode = statusCode;
        Field = field == "reason" ? "reason" : "error";
        ResponseBody = responseBody;
    }
}

