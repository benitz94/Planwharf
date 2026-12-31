using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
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
    internal const string LegacyReason = "This work was saved by an older version of Planwharf and cannot continue. Start it again with Let the crew do it: files in the project folder stay as they are.";

    static readonly Regex WindowsPlanwharf = new(@"node\.exe|Planwharf", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    static readonly Regex UnixPlanwharf = new(@"node|Planwharf", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
    static readonly JsonSerializerOptions CamelJson = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    readonly object _queueGate = new();
    readonly object _syncLock = new();
    readonly object _catalogLock = new();
    readonly object _monitorLock = new();
    readonly AsyncLocal<int> _writeDepth = new();
    Task _queueTail = Task.CompletedTask;
    Task _legacyClosed = Task.CompletedTask;
    Task _initialModelsSync = Task.CompletedTask;
    Task? _accountSync;
    int _writesActive;
    int _accepting;
    int _acceptCallbacks = 1;
    int _disposeOnce;
    int _modelsChecking;
    int _monitoring;
    bool _defaultModelsLoaded;
    string? _ownerId;
    string? _lockFile;

    readonly ThreadSafeJsonList _providers = new();
    readonly ThreadSafeJsonList _models = new();
    readonly List<JsonObject> _connections = [];
    readonly List<AccountFolderRecord> _addedAccounts = [];
    static readonly HttpClient ClaudeQuotaHttp = new() { Timeout = TimeSpan.FromSeconds(10) };
    static readonly HttpClient PhoneHttp = new();
    readonly Dictionary<string, ProviderAccounts.AccountMetadata> _accountStates = new(StringComparer.Ordinal);
    readonly Dictionary<string, Func<Task<JsonObject>>> _claudeQuotaReaders = new(StringComparer.Ordinal);
    readonly Func<JsonObject, bool, Task<JsonObject>> _inspectRepository = Repository.CreateRepositoryInspector();

    public string DataFolder { get; private set; } = ServerHost.ResolveDataFolder(dataFolder);
    public string PlanFile { get; private set; } = Path.Combine(ServerHost.ResolveDataFolder(dataFolder), "plan.json");
    public string AttemptsFolder { get; private set; } = Path.Combine(ServerHost.ResolveDataFolder(dataFolder), ".attempts-plan");
    public string? AppRoot { get; private set; } = ServerHost.FindAppFolder(AppContext.BaseDirectory);
    public string? AppVersion { get; private set; }
    public bool ModelsChecking => Volatile.Read(ref _modelsChecking) != 0;
    public bool RefreshModelsEnabled => RefreshModelsOverride ?? _defaultModelsLoaded;
    public JsonArray LiveModels => Orchestrator.ModelCatalog;
    public JsonArray SnapshotLiveModels() => Orchestrator.SnapshotModelCatalog();
    public Func<string> Now { get; } = () => DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
    public Orchestrator Orchestrator => _orchestrator ?? throw NotAnswering();
    public ProviderModels.IProviderModelsInstance? ProviderModels { get; private set; }

    Orchestrator? _orchestrator;
    PhoneNotifier? _phoneNotifier;
    PeriodicTimer? _monitorTimer;
    CancellationTokenSource? _monitorCts;
    Task _monitorLoop = Task.CompletedTask;
    Task? _activeMonitorTick;
    Task _monitorBackground = Task.CompletedTask;

    internal int AcceptCallbacks => Volatile.Read(ref _acceptCallbacks);
    internal Func<JsonObject, Task<ProviderAccounts.AccountMetadata?>>? ReadAccount { get; set; }
    internal int MonitorIntervalMs { get; set; } = 4000;
    internal bool? RefreshModelsOverride { get; set; }
    internal Func<JsonObject?, Task<JsonObject>>? DiscoverModels { get; set; }
    internal Func<CancellationToken, Task<JsonArray>>? FetchPlansOverride { get; set; }
    internal OrchestratorLeadQuestions.ILeadModelAdapter? AskModelOverride { get; set; }
    internal Func<JsonObject, JsonObject>? SpawnWorkerOverride { get; set; }
    // Job 75a: tests decide the project tool check; null checks the real computer.
    internal Func<string?, CancellationToken, Task<ProjectPrerequisiteReport>>? CheckPrerequisitesOverride { get; set; }
    internal Func<int, bool>? IsProcessAliveOverride { get; set; }
    internal Func<int, bool>? KillWorkerOverride { get; set; }
    internal Func<JsonObject, Task>? BeforeNotebookSave { get; set; }
    internal Func<JsonObject, bool, Task<JsonObject>>? RepositoryInspectorOverride { get; set; }
    internal Func<string, IReadOnlyList<string>, JsonObject?, Task<JsonObject>>? RunCommandOverride { get; set; }
    internal Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? PhoneFetchOverride { get; set; }

    public async Task SaveNotebookAsync(JsonObject notebook, CancellationToken ct = default)
    {
        if (BeforeNotebookSave is not null) await BeforeNotebookSave(notebook).ConfigureAwait(false);
        await NotebookFile.WritePlanAsync(PlanFile, notebook, _writeDepth.Value > 0 ? CancellationToken.None : ct).ConfigureAwait(false);
    }
    internal string? AppRootOverride { get; set; }
    internal bool Phase2 { get; set; } = true;
    internal PhoneNotifier? PhoneNotifier => _phoneNotifier;
    PhoneNotifier? IEngineServices.PhoneNotifier => _phoneNotifier;

    internal void MonitorTick() => _ = MonitorTickAsync();
    internal Task WaitMonitorBackgroundAsync() => Volatile.Read(ref _monitorBackground);

    public async Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default)
    {
        if (Volatile.Read(ref _accepting) != 0) return;
        AppRoot = AppRootOverride ?? ServerHost.FindAppFolder(AppContext.BaseDirectory);
        DataFolder = ServerHost.ResolveDataFolder(dataFolder);
        PlanFile = Path.Combine(DataFolder, "plan.json");
        AttemptsFolder = Path.Combine(DataFolder, ".attempts-plan");
        Directory.CreateDirectory(DataFolder);
        _logFile = Path.Combine(DataFolder, "native-csharp.log");
        Planwharf.Engine.Diary.Write = Log;
        var clock = Stopwatch.StartNew();
        Log($"start {version} data={DataFolder} app={AppRoot ?? "(none)"}");
        try
        {
            CopyStarterNotebook();
            if (!File.Exists(PlanFile)) throw new InvalidOperationException(Strings.T("Planwharf could not start"));
            Directory.CreateDirectory(AttemptsFolder);
            await AcquireOwnershipAsync(timeout, ct).ConfigureAwait(false);
            Log($"lock taken after {clock.ElapsedMilliseconds} ms");
            try
            {
                _orchestrator = CreateOrchestrator();
                Log($"orchestrator ready after {clock.ElapsedMilliseconds} ms");
                _phoneNotifier = CreatePhoneNotifier();
            }
            catch
            {
                ReleaseIfOwner();
                throw;
            }
        }
        catch (Exception error)
        {
            Log($"start failed after {clock.ElapsedMilliseconds} ms: {error.GetType().Name}: {error.Message}");
            throw;
        }
        AppVersion = string.IsNullOrEmpty(version) ? null : version;
        Volatile.Write(ref _accepting, 1);
        LaunchStartupTasks();
        StartMonitorLoop();
        Log($"accepting requests after {clock.ElapsedMilliseconds} ms");
    }

    // Same first-start copy as ServerHost: the bundled starter notebook, only when plan.json is absent.
    void CopyStarterNotebook()
    {
        if (File.Exists(PlanFile)) return;
        var app = AppRoot;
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
        var (providers, models) = LoadInitialCatalogs();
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
            CompleteTasks = CompleteTasksAsync,
            KeepWorkPlan = () => ServerSettings.ReadKeepWorkPlan(PlanFile),
            WorkPlan = new PlanFile(null),
            PrepareTask = PrepareTaskAsync,
            ApplyStart = ApplyStartAsync,
            FetchPlans = FetchPlansOverride ?? FetchPlansAsync,
            Attempts = attempts,
            Sentinel = sentinel,
            Phase2 = Phase2,
            EnforceSessionBoundary = true,
            Now = Now,
            Files = new ExecutionFiles(),
            RunExclusive = work => InWriteQueueAsync(async () => { await work().ConfigureAwait(false); return 0; }),
            IsProcessAlive = IsProcessAliveOverride ?? Runner.IsProcessAlive,
            KillWorker = KillWorkerOverride ?? Runner.KillWorker,
            SpawnWorker = SpawnWorkerOverride ?? LaunchWorker,
            CheckPrerequisites = CheckPrerequisitesOverride,
            RunCommand = RunCommandAsync,
            InspectFolder = OrchestratorState.DefaultInspectJson,
            ReadRepository = ReadRepositoryAsync,
            AskModel = AskModelOverride ?? new PromptedLead(AttemptsFolder, () =>
            {
                var (ts, _) = Logs.ParseSourceTimestamp(Now());
                return ts ?? DateTimeOffset.UtcNow;
            }),
            AbortAsk = key => { Runner.AbortAsk(key); },
            AbortSupervisor = () => { Runner.AbortSupervisor(); },
            Providers = ToJsonArray(providers),
            Models = ToJsonArray(models)
        });

        lock (_catalogLock)
        {
            _providers.Clear();
            _models.Clear();
            foreach (var p in created.ProviderDefinitions.OfType<JsonObject>())
                _providers.Add(p);
            foreach (var m in created.ModelCatalog.OfType<JsonObject>())
                _models.Add(m);
        }

        var innerModels = Planwharf.Engine.ProviderModels.CreateProviderModels(_models, new Planwharf.Engine.ProviderModels.ProviderModelsOptions
        {
            Providers = _providers,
            CacheFile = Path.Combine(AttemptsFolder, "provider-model-catalogs.json"),
            Discover = DiscoverModels is not null
                ? provider => DiscoverModels(provider)
                : async provider =>
                {
                    var id = Text(provider?["id"]);
                    var clock = Stopwatch.StartNew();
                    Log($"models: asking {id}");
                    var found = await DiscoverProviderModelsAsync(provider).ConfigureAwait(false);
                    Log($"models: {id} answered in {clock.ElapsedMilliseconds} ms, ok={found["ok"]?.ToString()} {Text(found["reason"])}");
                    return found;
                },
            // As server.cjs: real discovery looks for each tool's program, so a tool that is not installed is
            // shown as not installed; injected discovery (tests) does not.
            FindExecutable = DiscoverModels is not null ? null : adapter => Planwharf.Engine.ProviderRuntime.Executable(adapter) != null
        });
        ProviderModels = new SyncedProviderModels(innerModels, SyncDiscoveredModels);
        return created;
    }

    async Task<RepositoryInfo> ReadRepositoryAsync(string folder, RepositoryInspectOptions? options, CancellationToken ct)
    {
        var notebook = await ReadPlanAsync(ct).ConfigureAwait(false);
        var project = notebook.Projects.FirstOrDefault(item => item.Folder == folder);
        var raw = await (RepositoryInspectorOverride ?? _inspectRepository)(new JsonObject { ["folder"] = folder, ["github"] = project?.Github },
            options?.Force == true).ConfigureAwait(false);
        return new RepositoryInfo(Text(raw["checkedAt"]), Text(raw["folder"]), project?.Github,
            raw["local"] as JsonObject, raw["remote"] as JsonObject, raw["comparison"] as JsonObject,
            raw["error"] is null ? null : Text(raw["error"]));
    }

    async Task<JsonObject> RunCommandAsync(string command, IReadOnlyList<string> args, JsonObject? options)
    {
        if (RunCommandOverride is { } runOverride)
            return await runOverride(command, args, options).ConfigureAwait(false);
        var folder = Text(options?["cwd"]);
        var result = command == "gh" && EngineRoutes.PullCommand.Value is { } pull
            ? await pull(folder, command, [.. args]).ConfigureAwait(false)
            : await PrPanel.SpawnRun(folder, command, [.. args]).ConfigureAwait(false);
        return new JsonObject
        {
            ["status"] = result.Status,
            ["stdout"] = result.Stdout,
            ["stderr"] = result.Stderr
        };
    }

    // The phone names models and leads as Team does: from the roster, which adds the display names and account
    // suffixes the stored state does not have.
    internal async Task<JsonObject?> PhoneSnapshotAsync()
    {
        var snap = await Orchestrator.SnapshotAsync().ConfigureAwait(false);
        var roster = Orchestrator.Roster();
        var lead = Orchestrator.LeadModel();
        var team = new Lazy<IReadOnlyList<JsonObject>>(() => Orchestrator.RosterRows());
        var json = PhoneSnapshot(snap, Orchestrator.Store, roster, id => Orchestrator.ProjectLeadLabel(id, lead, () => team.Value));
        // A setting left on by an earlier run of the app does nothing: only the orchestrator knows if it is this one's.
        foreach (var row in (json?["projects"] as JsonArray ?? []).OfType<JsonObject>())
            if (row["autonomy"] is JsonObject autonomy) autonomy["active"] = Orchestrator.AutonomyActive(Text(row["id"]));
        return json;
    }

    // The snapshot the phone reads. Each sub-task goes as it is stored, as the screens get it, because the phone's
    // crew lines read the step's model (assignedModelId) from there; the plain record keeps it only inside "raw".
    // When store is supplied, include goalSize (only for too-big) and goalSplit without mutating ProjectSnapshot.
    internal static JsonObject? PhoneSnapshot(OrchestratorStateSnapshot snap, JsonObject? store = null,
        JsonArray? roster = null, Func<string, string>? leadLabel = null)
    {
        if (JsonSerializer.SerializeToNode(snap, CamelJson) is not JsonObject json) return null;
        var hasRoster = roster is { Count: > 0 };
        if (hasRoster)
        {
            // Stored models the roster no longer lists keep the name they had.
            var known = roster!.OfType<JsonObject>().Select(m => Text(m["id"])).ToHashSet(StringComparer.Ordinal);
            var stored = (json["models"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Where(m => !known.Contains(Text(m["id"])));
            json["models"] = new JsonArray(roster!.OfType<JsonObject>().Concat(stored).Select(m => m.DeepClone()).ToArray());
        }
        var storeProjects = store?["projects"] as JsonObject;
        if (json["projects"] is JsonArray rows)
        {
            for (var i = 0; i < rows.Count && i < snap.Projects.Count; i++)
            {
                if (rows[i] is not JsonObject row) continue;
                if (hasRoster && leadLabel is not null && snap.Projects[i].Id is { Length: > 0 } leadProject)
                    row["leadLabel"] = leadLabel(leadProject);
                row["subTasks"] = new JsonArray(snap.Projects[i].SubTasks
                    .Select(sub => sub.Raw?.DeepClone() ?? JsonSerializer.SerializeToNode(sub, CamelJson))
                    .ToArray());
                if (snap.Projects[i].Id is { Length: > 0 } projectId && storeProjects?[projectId] is JsonObject storedRow)
                {
                    if (storedRow["goalSize"] is JsonObject goalSize && Text(goalSize["verdict"]) == GoalSplitting.TooBig)
                        row["goalSize"] = goalSize.DeepClone();
                    // The typed record keeps only the path; the phone needs the reason to tell a snag from a stop.
                    if (storedRow["checkpoint"] is JsonObject checkpoint)
                        row["checkpoint"] = new JsonObject { ["reason"] = checkpoint["reason"]?.DeepClone() };
                    if (storedRow["goalSplit"] is JsonObject goalSplit)
                        row["goalSplit"] = goalSplit.DeepClone();
                }
                // The phone tells "Verify complete" from "Done" by Planwharf's final check (autonomy's stop reason).
                if (snap.Projects[i].Id is { Length: > 0 } autonomyProject && store?["autonomy"]?[autonomyProject] is JsonObject autonomy)
                    row["autonomy"] = new JsonObject { ["enabled"] = autonomy["enabled"]?.DeepClone(), ["stopReason"] = autonomy["stopReason"]?.DeepClone() };
            }
        }
        return json;
    }

    PhoneNotifier CreatePhoneNotifier() => new(new PhoneNotifierOptions
    {
        StoreDir = AttemptsFolder,
        AskCrew = (projectId, question, language) => Orchestrator.ReplyToPhoneAsync(projectId, question, language),
        Fetch = (req, ct) =>
            (PhoneFetchOverride ?? EngineRoutes.PhoneFetch.Value)?.Invoke(req, ct)
            ?? PhoneHttp.SendAsync(req, ct),
        GetSnapshot = PhoneSnapshotAsync,
        OnStopProject = projectId => InWriteQueueAsync(async () =>
        {
            await Orchestrator.StopAsync(projectId).ConfigureAwait(false);
            return 0;
        }),
        OnResumeProject = projectId => InWriteQueueAsync(async () =>
        {
            await Orchestrator.ResumeAsync(projectId).ConfigureAwait(false);
            return 0;
        }),
        OnAnswerDecision = (projectId, decisionId, answer) =>
            InWriteQueueAsync(() => Task.FromResult<JsonObject?>(Orchestrator.AnswerDecision(projectId, decisionId, answer))),
        OnDelegateDecision = (projectId, decisionId) =>
            InWriteQueueAsync(() => Task.FromResult<JsonObject?>(Orchestrator.DelegateDecision(projectId, decisionId))),
        GetDecisions = async () => await Orchestrator.DecisionsInboxAsync().ConfigureAwait(false)
    });

    static JsonObject LaunchWorker(JsonObject info)
        => LaunchWorker(info, start => Process.Start(start)!);

    internal static JsonObject LaunchWorker(JsonObject info,
        Func<ProcessStartInfo, Process> startProcess,
        Func<DateTimeOffset>? utcNow = null)
    {
        var launched = Runner.SpawnWorker(info, (command, args, start) =>
        {
            start.FileName = Environment.ProcessPath ?? "dotnet";
            start.UseShellExecute = false;
            start.RedirectStandardOutput = true;
            start.RedirectStandardError = true;
            start.StandardOutputEncoding = Utf8;
            start.StandardErrorEncoding = Utf8;
            foreach (var arg in args) start.ArgumentList.Add(arg);
            if (info["env"] is JsonObject environment)
                foreach (var (key, value) in environment)
                    if (value is not null) start.Environment[key] = value.ToString();
            var process = startProcess(start);
            var pid = process.Id;
            var logPath = Text(info["logPath"]);
            var logGate = new object();
            var lineSeq = 0;
            async Task Drain(StreamReader stream, string streamName)
            {
                while (await stream.ReadLineAsync().ConfigureAwait(false) is { } line)
                {
                    if (logPath.Length == 0) continue;
                    // Keep draining even if a log cannot be written; a full pipe must not stop the worker.
                    try
                    {
                        lock (logGate)
                        {
                            File.AppendAllText(logPath, line + Environment.NewLine, Utf8);
                            Runner.TryAppendWorkerLineReceipt(logPath, ++lineSeq, streamName, line, utcNow);
                        }
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.WhenAll(Drain(process.StandardOutput, "stdout"), Drain(process.StandardError, "stderr"),
                        process.WaitForExitAsync()).ConfigureAwait(false);
                }
                finally { process.Dispose(); }
            });
            return pid;
        });
        return new JsonObject { ["pid"] = launched.Pid, ["logPath"] = launched.LogPath, ["inputPath"] = launched.InputPath };
    }

    static async Task<JsonObject> DiscoverProviderModelsAsync(JsonObject? provider)
    {
        if (provider is null) return new JsonObject { ["ok"] = false, ["reason"] = "Provider does not support model discovery." };
        var adapterId = Text(provider["adapter"]) is { Length: > 0 } a ? a : Text(provider["id"]);
        if (LocalModels.Is(provider)) return await LocalModels.DiscoverAsync(provider).ConfigureAwait(false);
        if (adapterId == "claude")
            return await DiscoverClaudeModelsAsync(provider).ConfigureAwait(false);
        var adapter = ProviderAdapters.AdapterFor(provider);
        if (adapter?.DiscoverAsync is not null)
            return await adapter.DiscoverAsync(provider, CancellationToken.None).ConfigureAwait(false);
        return new JsonObject { ["ok"] = false, ["reason"] = "Provider does not support model discovery." };
    }

    static async Task<JsonObject> DiscoverClaudeModelsAsync(JsonObject provider)
    {
        var command = ProviderRuntime.Executable("claude");
        if (string.IsNullOrEmpty(command))
            return new JsonObject { ["ok"] = false, ["reason"] = "Claude Code executable not found. Install Claude Code and run claude auth login." };

        IDictionary<string, string>? env = provider["settingsFolder"] is not null
            ? ProviderRuntime.AccountEnvironment("claude", provider)
            : null;

        var authenticated = false;
        try
        {
            var authStart = CreateClaudeProcessStartInfo(command, ["auth", "status"], Directory.GetCurrentDirectory(), env, redirectStdin: false);
            using var authProc = Process.Start(authStart);
            if (authProc is not null)
            {
                using var authCts = new CancellationTokenSource(10000);
                var stdoutTask = authProc.StandardOutput.ReadToEndAsync(authCts.Token);
                var stderrTask = authProc.StandardError.ReadToEndAsync(authCts.Token);
                try
                {
                    await authProc.WaitForExitAsync(authCts.Token).ConfigureAwait(false);
                    var stdout = await stdoutTask.ConfigureAwait(false);
                    _ = await stderrTask.ConfigureAwait(false);
                    if (authProc.ExitCode == 0 && JsonNode.Parse(stdout) is JsonObject authJson)
                        authenticated = authJson["loggedIn"]?.GetValue<bool>() == true;
                }
                catch
                {
                    try { authProc.Kill(entireProcessTree: true); } catch { }
                }
            }
        }
        catch { authenticated = false; }

        if (!authenticated)
            return new JsonObject { ["ok"] = false, ["reason"] = "Claude Code authentication unavailable. Run claude auth login, then refresh models." };

        var tempDir = Path.Combine(Path.GetTempPath(), "pw-claude-models-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var args = new List<string> { "-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose" };
            args.AddRange(Claude.IsolatedArgs);
            var start = CreateClaudeProcessStartInfo(command, args, tempDir, env, redirectStdin: true);
            using var child = Process.Start(start);
            if (child is null)
                return new JsonObject { ["ok"] = false, ["reason"] = "Claude Code model discovery could not start." };

            await child.StandardInput.WriteAsync("{\"type\":\"control_request\",\"request_id\":\"planwharf-models\",\"request\":{\"subtype\":\"initialize\"}}\n").ConfigureAwait(false);
            child.StandardInput.Close();

            using var cts = new CancellationTokenSource(20000);
            var stderrDrain = child.StandardError.ReadToEndAsync(CancellationToken.None);
            var sb = new StringBuilder();
            var overflow = false;
            var buffer = new char[4096];
            try
            {
                while (true)
                {
                    var read = await child.StandardOutput.ReadAsync(buffer.AsMemory(0, buffer.Length), cts.Token).ConfigureAwait(false);
                    if (read == 0) break;
                    sb.Append(buffer, 0, read);
                    if (Utf8.GetByteCount(sb.ToString()) > 1024 * 1024)
                    {
                        overflow = true;
                        try { child.Kill(entireProcessTree: true); } catch { }
                        break;
                    }
                }
                await child.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                _ = await stderrDrain.ConfigureAwait(false);
            }
            catch
            {
                try { child.Kill(entireProcessTree: true); } catch { }
                return new JsonObject { ["ok"] = false, ["reason"] = "Claude Code model discovery failed or its control protocol changed. No substitute was selected." };
            }

            if (!overflow && child.ExitCode == 0)
            {
                foreach (var line in sb.ToString().Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries))
                {
                    try
                    {
                        if (JsonNode.Parse(line) is JsonObject row
                            && Text(row["type"]) == "control_response"
                            && Text(row["response"]?["request_id"]) == "planwharf-models"
                            && Text(row["response"]?["subtype"]) == "success")
                        {
                            var (ok, reason, models) = Claude.ParseModels(row["response"]?["response"]?["models"] as JsonArray);
                            if (!ok) return new JsonObject { ["ok"] = false, ["reason"] = reason };
                            var arr = new JsonArray();
                            if (models is not null)
                                foreach (var m in models) arr.Add((JsonNode)m.DeepClone());
                            return new JsonObject { ["ok"] = true, ["models"] = arr };
                        }
                    }
                    catch { }
                }
            }
            return new JsonObject { ["ok"] = false, ["reason"] = "Claude Code model discovery failed or its control protocol changed. No substitute was selected." };
        }
        catch
        {
            return new JsonObject { ["ok"] = false, ["reason"] = "Claude Code model discovery could not start." };
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    static ProcessStartInfo CreateClaudeProcessStartInfo(
        string command,
        IEnumerable<string> args,
        string workingDirectory,
        IDictionary<string, string>? env,
        bool redirectStdin)
    {
        var start = new ProcessStartInfo(command)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardInput = redirectStdin,
            StandardInputEncoding = redirectStdin ? new UTF8Encoding(false) : null,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        if (env is not null)
        {
            foreach (var kv in env)
                start.Environment[kv.Key] = kv.Value;
        }
        return start;
    }

    (List<JsonObject> Providers, List<JsonObject> Models) LoadInitialCatalogs()
    {
        CatalogResult baseCatalog;
        var modelsFile = AppRoot is null ? null : Path.Combine(AppRoot, "models.json");
        if (modelsFile is not null && File.Exists(modelsFile))
        {
            var catalogNode = JsonNode.Parse(File.ReadAllText(modelsFile, Utf8));
            baseCatalog = ProviderCatalog.LoadCatalog(catalogNode);
            _defaultModelsLoaded = true;
        }
        else
        {
            baseCatalog = ProviderCatalog.LoadCatalog(new JsonArray());
            _defaultModelsLoaded = false;
        }

        var providers = new List<JsonObject>(baseCatalog.Providers);
        var models = new List<JsonObject>(baseCatalog.Models);

        var connectionFile = Path.Combine(AttemptsFolder, "provider-connections.json");
        _connections.Clear();
        if (File.Exists(connectionFile))
        {
            var parsedConnections = JsonNode.Parse(File.ReadAllText(connectionFile, Utf8));
            if (parsedConnections is not JsonArray connArray)
                throw Fail("Invalid provider connections file.");
            foreach (var saved in connArray)
            {
                // The models of Magnitude, which Planwharf no longer uses. The next save leaves the row out.
                if (Text(saved?["id"]) == LocalModels.RetiredId) continue;
                var provider = ProviderConnections.Connection(saved);
                var providerId = Text(provider["id"]);
                if (providers.Any(item => Text(item["id"]) == providerId))
                    throw Fail("Duplicate saved provider connection: " + providerId);
                var extra = ProviderCatalog.LoadCatalog(new JsonObject
                {
                    ["schema"] = 3,
                    ["providers"] = new JsonArray((JsonNode)provider.DeepClone())
                });
                foreach (var extraModel in extra.Models)
                {
                    var modelId = Text(extraModel["id"]);
                    if (models.Any(existing => Text(existing["id"]) == modelId))
                        throw Fail("Duplicate saved model connection: " + modelId);
                }
                _connections.Add((JsonObject)saved!.DeepClone());
                providers.AddRange(extra.Providers);
                models.AddRange(extra.Models);
            }
        }

        var accountsFile = Path.Combine(AttemptsFolder, "accounts.json");
        var accountsRoot = Path.Combine(AttemptsFolder, "accounts");
        _addedAccounts.Clear();
        _addedAccounts.AddRange(AccountFolders.ReadAccounts(accountsFile, accountsRoot));
        foreach (var row in _addedAccounts)
        {
            var (provider, clones) = BuildAccountAttachment(row, providers, models);
            providers.Add(provider);
            models.AddRange(clones);
        }

        return (providers, models);
    }

    (JsonObject Provider, List<JsonObject> Clones) BuildAccountAttachment(
        AccountFolderRecord row,
        IReadOnlyList<JsonObject> providers,
        IReadOnlyList<JsonObject> models)
    {
        var baseProvider = providers.FirstOrDefault(p => Text(p["id"]) == row.ProviderId && Text(p["adapter"]) == row.Adapter)
            ?? throw Fail("Account has no configured AI tool.");
        var sameProviderAccounts = _addedAccounts.Where(item => item.ProviderId == row.ProviderId).ToList();
        var accountIndex = sameProviderAccounts.FindIndex(item => item.Id == row.Id);
        var accountNumber = (accountIndex >= 0 ? accountIndex : sameProviderAccounts.Count) + 2;

        var baseId = Text(baseProvider["id"]);
        var baseLabel = Text(baseProvider["label"]);
        var basePoolId = Text(baseProvider["quotaPoolId"]);
        var id = row.ProviderId + "@" + row.Id;
        var poolId = basePoolId + "@" + row.Id;

        var provider = (JsonObject)baseProvider.DeepClone();
        provider["id"] = id;
        provider["companyId"] = baseId;
        provider["label"] = $"{baseLabel} account {accountNumber}";
        provider["quotaPoolId"] = poolId;
        provider["settingsFolder"] = row.Folder;
        provider["account"] = AccountToJson(ProviderAccounts.UnknownAccount());
        var providerModelsArray = new JsonArray();

        var clones = new List<JsonObject>();
        foreach (var model in models)
        {
            var modelProvider = Text(model["providerId"]) is { Length: > 0 } pid ? pid : Text(model["provider"]);
            if (modelProvider != baseId) continue;
            var clone = (JsonObject)model.DeepClone();
            clone["id"] = $"{Text(model["id"])}@{row.Id}";
            clone["providerId"] = id;
            clone["provider"] = id;
            clone["companyId"] = baseId;
            clone["companyPoolId"] = basePoolId;
            clone["quotaPoolId"] = poolId;
            clone["plan"] = poolId;
            clone["settingsFolder"] = row.Folder;
            clone["enabled"] = false;
            clone["roles"] = new JsonObject();
            clone["label"] = $"{Text(model["label"])} (account {accountNumber})";
            clones.Add(clone);
            providerModelsArray.Add((JsonNode)clone.DeepClone());
        }
        provider["models"] = providerModelsArray;
        return (provider, clones);
    }

    static JsonArray ToJsonArray(IEnumerable<JsonObject> items)
        => new(items.Select(item => (JsonNode)item.DeepClone()).ToArray());

    void AppendLiveCatalogEntries(int modelCount)
    {
        var liveProvider = (JsonObject)Orchestrator.ProviderDefinitions[^1]!;
        var liveModels = new List<JsonObject>(modelCount);
        var start = Orchestrator.ModelCatalog.Count - modelCount;
        for (var i = start; i < Orchestrator.ModelCatalog.Count; i++)
            liveModels.Add((JsonObject)Orchestrator.ModelCatalog[i]!);
        _providers.Add(liveProvider);
        _models.AddRange(liveModels);
    }

    void SyncDiscoveredModels()
    {
        if (_orchestrator is null) return;
        lock (_catalogLock)
        {
            _orchestrator.SyncCatalogModels(_models);
        }
    }

    public Task WaitStartupAsync(bool waitModels, bool waitLegacy, CancellationToken ct = default)
    {
        if (!waitModels && !waitLegacy) return Task.CompletedTask;
        return WaitStartupCoreAsync(waitModels, waitLegacy, ct);
    }

    async Task WaitStartupCoreAsync(bool waitModels, bool waitLegacy, CancellationToken ct)
    {
        if (waitLegacy)
            await _legacyClosed.WaitAsync(ct).ConfigureAwait(false);
        if (waitModels)
            await _initialModelsSync.WaitAsync(ct).ConfigureAwait(false);
    }

    public Task SyncAccountsAsync(CancellationToken ct = default)
    {
        if (ReadAccount is null && (!RefreshModelsEnabled || DiscoverModels is not null))
            return Task.CompletedTask;

        Task sync;
        lock (_syncLock)
        {
            if (_accountSync is null || _accountSync.IsCompleted)
                _accountSync = RunSyncAccountsCoreAsync();
            sync = _accountSync;
        }
        return sync.WaitAsync(ct);
    }

    async Task RunSyncAccountsCoreAsync()
    {
        try
        {
            List<JsonObject> providerSnapshot;
            lock (_catalogLock) providerSnapshot = [.. _providers];

            foreach (var provider in providerSnapshot)
            {
                ProviderAccounts.AccountMetadata? account = null;
                var accountClock = Stopwatch.StartNew();
                try
                {
                    account = ReadAccount is not null
                        ? await ReadAccount(provider).ConfigureAwait(false)
                        : ProviderAdapters.AdapterFor(provider)?.Account?.Invoke(provider);
                }
                catch { account = null; }
                account ??= ProviderAccounts.UnknownAccount();

                var providerId = Text(provider["id"]);
                if (accountClock.ElapsedMilliseconds > 3000) Log($"accounts: {providerId} took {accountClock.ElapsedMilliseconds} ms");
                _accountStates.TryGetValue(providerId, out var previous);
                provider["account"] = AccountToJson(account);
                ProviderModels?.ObserveScope(providerId);

                // Do not commit the new account identity before its stale access cache
                // has been durably invalidated. Failed writes must be retried on restart.
                var changedOnDisk = Orchestrator.BindAccount(providerId, account.Key, commit: false);
                if (changedOnDisk || (previous is not null && !string.Equals(previous.Key, account.Key, StringComparison.Ordinal)))
                {
                    Log($"accounts: {providerId} account changed{(changedOnDisk ? " (saved)" : "")}; looking for its models again");
                    if (ProviderModels is not null)
                        await ProviderModels.InvalidateAsync(providerId).ConfigureAwait(false);

                    List<JsonObject> modelSnapshot;
                    lock (_catalogLock) modelSnapshot = [.. _models];
                    foreach (var model in modelSnapshot.Where(m => Text(m["providerId"]) == providerId))
                    {
                        model["available"] = false;
                        model["unavailableReason"] = "CLI account changed. Access must be verified for the current login.";
                    }

                    Orchestrator.InvalidateAccountCache(providerId);
                    if ((previous is not null || !RefreshModelsEnabled) && ProviderModels is not null)
                        await ProviderModels.RefreshAsync(true, providerId).ConfigureAwait(false);
                }

                Orchestrator.BindAccount(providerId, account.Key);
                _accountStates[providerId] = account;
            }
        }
        finally
        {
            lock (_syncLock) _accountSync = null;
        }
    }

    public Task<JsonObject> AddAccountAsync(string providerId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        _ = Orchestrator;

        return InWriteQueueAsync(() =>
        {
            string adapter;
            JsonArray existingArray;
            lock (_catalogLock)
            {
                var baseProvider = _providers.FirstOrDefault(p => Text(p["id"]) == providerId);
                adapter = Text(baseProvider?["adapter"]);
                if (baseProvider is null || adapter is not ("claude" or "codex") || Text(baseProvider["id"]) != adapter)
                    throw StatusError(400, "This AI tool does not support another account.");

                existingArray = new JsonArray(_addedAccounts.Select(item => (JsonNode)new JsonObject
                {
                    ["id"] = item.Id,
                    ["adapter"] = item.Adapter,
                    ["providerId"] = item.ProviderId,
                    ["folder"] = item.Folder
                }).ToArray());
            }

            var accountsFile = Path.Combine(AttemptsFolder, "accounts.json");
            var accountsRoot = Path.Combine(AttemptsFolder, "accounts");
            var row = AccountFolders.AddAccount(accountsFile, accountsRoot, adapter, providerId, existingArray);
            var record = new AccountFolderRecord(row.Id, row.Adapter, row.ProviderId, row.Folder);

            lock (_catalogLock)
            {
                _addedAccounts.Add(record);
                var (newProvider, clones) = BuildAccountAttachment(record, _providers, _models);
                Orchestrator.AddCatalogProvider(newProvider, clones);
                AppendLiveCatalogEntries(clones.Count);
            }
            ProviderModels?.ObserveScope(row.ProviderId + "@" + row.Id);

            return Task.FromResult(new JsonObject
            {
                ["providerId"] = row.ProviderId,
                ["folder"] = row.Folder,
                ["signInCommand"] = row.SignInCommand
            });
        }, ct);
    }

    public async Task<JsonObject> AddConnectionAsync(JsonObject input, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        _ = Orchestrator;

        JsonObject provider;
        try { provider = ProviderConnections.Connection(input); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw StatusError(400, ex.Message);
        }

        var providerId = Text(provider["id"]);
        // Nothing is saved while the local server is off: the owner reads what to start.
        if (LocalModels.Is(provider) && await LocalModels.DiscoverAsync(provider, ct).ConfigureAwait(false) is { } local && local["ok"]?.GetValue<bool>() != true)
            throw StatusError(400, Text(local["reason"]));
        return await InWriteQueueAsync(async () =>
        {
            CatalogResult extra;
            lock (_catalogLock)
            {
                if (_providers.Any(item => Text(item["id"]) == providerId))
                    throw StatusError(400, "Provider ID already exists. Use a new connection ID.");
                extra = ProviderCatalog.LoadCatalog(new JsonObject
                {
                    ["schema"] = 3,
                    ["providers"] = new JsonArray((JsonNode)provider.DeepClone())
                });
                if (extra.Models.Any(model => _models.Any(existing => Text(existing["id"]) == Text(model["id"]))))
                    throw StatusError(400, "Model ID already exists.");
            }

            Directory.CreateDirectory(AttemptsFolder);
            var connectionsArray = new JsonArray();
            lock (_catalogLock)
            {
                foreach (var saved in _connections)
                    connectionsArray.Add((JsonNode)saved.DeepClone());
            }
            connectionsArray.Add((JsonNode)input.DeepClone());
            await NotebookFile.WritePlanAsync(Path.Combine(AttemptsFolder, "provider-connections.json"), connectionsArray, ct).ConfigureAwait(false);

            lock (_catalogLock)
            {
                _connections.Add((JsonObject)input.DeepClone());
                Orchestrator.AddCatalogProvider(extra.Providers[0], extra.Models);
                AppendLiveCatalogEntries(extra.Models.Count);
            }
            ProviderModels?.ObserveScope(providerId);
            return (JsonObject)extra.Providers[0].DeepClone();
        }, ct).ConfigureAwait(false);
    }

    async Task<NotebookPlan> ReadPlanAsync(CancellationToken ct)
    {
        var root = await NotebookFile.ReadPlanAsync(PlanFile, AppRoot, ct).ConfigureAwait(false) as JsonObject
            ?? throw new InvalidOperationException(Strings.T("The plan file is invalid."));
        return NotebookFrom(root);
    }

    Task<NotebookPlan> CompleteTasksAsync(IReadOnlyList<CompletedNotebookTask> completions, CancellationToken ct)
        => InWriteQueueAsync(async () =>
        {
            var current = await NotebookFile.ReadPlanAsync(PlanFile, AppRoot, ct).ConfigureAwait(false) as JsonObject
                ?? throw new InvalidOperationException(Strings.T("The plan file is invalid."));
            var changed = false;
            foreach (var item in ProjectsOf(current))
            {
                var projectId = Text(item["project"]?["id"]);
                if (item["tasks"] is not JsonArray tasks) continue;
                foreach (var taskObj in tasks.OfType<JsonObject>())
                {
                    var taskId = Text(taskObj["id"]);
                    var completion = completions.FirstOrDefault(r => r.ProjectId == projectId && r.TaskId == taskId);
                    if (completion is null || Text(taskObj["status"]) != "running") continue;
                    if (OrchestratorState.JobFingerprint(TaskFrom(taskObj)) != completion.Fingerprint) continue;
                    changed = true;
                    taskObj["status"] = "complete";
                    taskObj["completedAt"] = Now();
                    taskObj["attemptId"] = completion.AttemptId;
                    if (!string.IsNullOrEmpty(completion.MegaTaskId))
                        taskObj["megaTaskId"] = completion.MegaTaskId;
                }
            }
            if (changed)
            {
                if (!Plan.Validate(current))
                    throw Fail("Completed tasks failed notebook validation.");
                await SaveNotebookAsync(current, ct).ConfigureAwait(false);
            }
            return NotebookFrom(current);
        }, ct);

    // The autonomous start: the same work as the start route, from the goal of the project.
    async ValueTask<JsonObject> ApplyStartAsync(string projectId, JsonObject options, CancellationToken ct)
        => await InWriteQueueAsync(async () =>
        {
            try
            {
                var current = await NotebookFile.ReadPlanAsync(PlanFile, AppRoot, ct).ConfigureAwait(false) as JsonObject
                    ?? throw new InvalidOperationException(Strings.T("The plan file is invalid."));
                var (_, body) = await EngineRoutes.ExecuteStartAsync(this, current, projectId, options, ct).ConfigureAwait(false);
                return body;
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                return new JsonObject { ["ok"] = false, ["reason"] = error.Message };
            }
        }, ct);

    async ValueTask<JsonObject> PrepareTaskAsync(OrchestratorLeadQuestions.TaskPreparationRequest request, CancellationToken ct)
        => await InWriteQueueAsync(async () =>
        {
            var current = await NotebookFile.ReadPlanAsync(PlanFile, AppRoot, ct).ConfigureAwait(false) as JsonObject
                ?? throw new InvalidOperationException(Strings.T("The plan file is invalid."));
            var item = ProjectsOf(current).FirstOrDefault(p => Text(p["project"]?["id"]) == request.ProjectId);
            if (item is null)
                return new JsonObject { ["ok"] = false, ["reason"] = "Selected project no longer exists." };

            var snapshot = await Orchestrator.SnapshotAsync(request.ProjectId, ct).ConfigureAwait(false);
            var live = snapshot.Projects.FirstOrDefault(row => row.Id == request.ProjectId);
            if (live is not null && live.WorkerAlive)
                return new JsonObject { ["ok"] = false, ["reason"] = "This project has active workers. Stop its current job before preparing a new task." };
            if (!request.IsCurrent())
                return new JsonObject { ["ok"] = false, ["reason"] = "Request cancelled before creating the task." };

            var revisions = item["revisions"] as JsonArray;
            var latestRevision = revisions?.LastOrDefault() as JsonObject;
            var firstLine = (request.Question ?? "").Split('\n')[0];
            var title = firstLine.Length > 120 ? firstLine[..120] : firstLine;
            var task = new JsonObject
            {
                ["id"] = "chat-" + Guid.NewGuid().ToString("D"),
                ["projectId"] = request.ProjectId,
                ["revision_id"] = latestRevision?["id"]?.DeepClone(),
                ["title"] = title,
                ["detail"] = request.Question,
                ["status"] = "running"
            };
            if (Phase2) task["executionVersion"] = 2;
            task["source"] = "chat";
            if (request.GoldModel is not null) task["goldModel"] = request.GoldModel.DeepClone();
            task["createdAt"] = Now();
            task["timing"] = "discretion";
            task["kind"] = "implementation";

            if (item["tasks"] is not JsonArray tasks)
            {
                tasks = new JsonArray();
                item["tasks"] = tasks;
            }
            foreach (var existing in tasks.OfType<JsonObject>())
            {
                if (Text(existing["status"]) == "running")
                    existing["status"] = "superseded";
            }
            tasks.Add((JsonNode)task);

            if (!Plan.Validate(current))
                return new JsonObject { ["ok"] = false, ["reason"] = "New task failed notebook validation." };

            await SaveNotebookAsync(current, ct).ConfigureAwait(false);
            Orchestrator.PrepareForNewTask(request.ProjectId);
            var ticked = await Orchestrator.TickAsync(request.ProjectId, ct).ConfigureAwait(false);
            return new JsonObject
            {
                ["ok"] = true,
                ["task"] = task.DeepClone(),
                ["snapshot"] = JsonSerializer.SerializeToNode(ticked, CamelJson)
            };
        }, ct).ConfigureAwait(false);

    internal async Task<JsonArray> FetchPlansAsync(CancellationToken ct = default)
    {
        List<JsonObject> providerSnapshot;
        lock (_catalogLock) providerSnapshot = [.. _providers];

        var seenPools = new HashSet<string>(StringComparer.Ordinal);
        var pools = new JsonArray();
        foreach (var provider in providerSnapshot)
        {
            var poolId = Text(provider["quotaPoolId"]);
            if (!seenPools.Add(poolId)) continue;

            var accountNode = provider["account"] as JsonObject;
            var expectedAccount = NonEmptyOrNull(accountNode?["key"]);

            JsonObject? quota = null;
            var quotaClock = Stopwatch.StartNew();
            try
            {
                var adapterId = Text(provider["adapter"]) is { Length: > 0 } a ? a : Text(provider["id"]);
                Task<JsonObject?>? reading = null;
                if (LocalModels.Is(provider)) quota = LocalModels.Quota();
                else if (adapterId == "claude" && ProviderAdapters.FetchImpl is null)
                    reading = ReadClaudeQuotaWithHttpAsync(provider, ct)!;
                else if (ProviderAdapters.AdapterFor(provider) is { } adapter)
                    reading = adapter.QuotaAsync(provider, ct)!;
                // Every tick waits for this: a company that never answers must not stop the engine. The quota of
                // that company is then shown as not readable, as when it answers with an error.
                if (reading is not null)
                {
                    if (await Task.WhenAny(reading, Task.Delay(QuotaReadLimit, ct)).ConfigureAwait(false) == reading)
                        quota = await reading.ConfigureAwait(false);
                    else Log($"quota: {Text(provider["id"])} gave no answer in {QuotaReadLimit.TotalSeconds:0} s");
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { quota = null; }
            if (quotaClock.ElapsedMilliseconds > 3000) Log($"quota: {Text(provider["id"])} took {quotaClock.ElapsedMilliseconds} ms");

            if (accountNode is not null)
            {
                ProviderAccounts.AccountMetadata? current = null;
                try
                {
                    current = ReadAccount is not null
                        ? await ReadAccount(provider).ConfigureAwait(false)
                        : ProviderAdapters.AdapterFor(provider)?.Account?.Invoke(provider);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch { current = null; }

                var currentKey = string.IsNullOrEmpty(current?.Key) ? null : current!.Key;
                if (!string.Equals(expectedAccount, currentKey, StringComparison.Ordinal))
                    quota = null;
            }

            var entry = quota is not null
                ? (JsonObject)quota.DeepClone()
                : new JsonObject
                {
                    ["readable"] = false,
                    ["exhausted"] = false,
                    ["leftPct"] = null
                };
            entry["id"] = poolId;
            entry["label"] = ProviderAccounts.AccountLabel(Text(provider["label"]), AccountFromJson(accountNode));
            entry["accountKey"] = expectedAccount;
            pools.Add((JsonNode)entry);
        }
        return pools;
    }

    async Task<JsonObject> ReadClaudeQuotaWithHttpAsync(JsonObject provider, CancellationToken ct)
    {
        var key = Text(provider["settingsFolder"]);
        Func<Task<JsonObject>> reader;
        lock (_claudeQuotaReaders)
        {
            if (!_claudeQuotaReaders.TryGetValue(key, out reader!))
            {
                var env = key.Length > 0 ? ProviderRuntime.AccountEnvironment("claude", provider) : null;
                reader = ClaudeUsage.CreateClaudeUsageReader(
                    readAuth: env is not null ? () => ClaudeUsage.ReadClaudeAuthAsync(env) : null,
                    fetchImpl: (_, req) => ClaudeQuotaHttp.SendAsync(req, ct));
                _claudeQuotaReaders[key] = reader;
            }
        }
        return await reader().ConfigureAwait(false);
    }

    static IEnumerable<JsonObject> ProjectsOf(JsonObject root)
    {
        if (root["schema"] is JsonValue schema && schema.TryGetValue<int>(out var number) && number == 2 && root["projects"] is JsonArray list)
        {
            foreach (var item in list.OfType<JsonObject>()) yield return item;
            yield break;
        }
        yield return root;
    }

    static NotebookPlan NotebookFrom(JsonObject root)
    {
        var projects = new List<NotebookProject>();
        foreach (var item in ProjectsOf(root)) projects.Add(ProjectFrom(item));
        return new NotebookPlan(projects, (JsonObject)root.DeepClone());
    }

    static NotebookProject ProjectFrom(JsonObject item)
    {
        var project = item["project"] as JsonObject;
        var revisions = new List<NotebookRevision>();
        if (item["revisions"] is JsonArray revRows)
        {
            foreach (var rev in revRows.OfType<JsonObject>())
            {
                revisions.Add(new NotebookRevision(
                    Direction: TextOrNull(rev["direction"]),
                    State: Text(rev["state"]),
                    Open: (rev["open"] as JsonArray)?.Select(Text).ToArray() ?? [],
                    Closed: (rev["closed"] as JsonArray)?.Select(Text).ToArray() ?? [],
                    Id: IdTextOrNull(rev["id"]),
                    Title: TextOrNull(rev["title"]),
                    Mode: TextOrNull(rev["mode"])));
            }
        }
        var tasks = new List<NotebookTask>();
        if (item["tasks"] is JsonArray rows)
        {
            foreach (var node in rows.OfType<JsonObject>()) tasks.Add(TaskFrom(node));
        }
        var latest = revisions.LastOrDefault();
        return new NotebookProject(
            Text(project?["id"]),
            Text(project?["name"]),
            TextOrNull(project?["folder"]),
            TextOrNull(project?["github"]),
            Revisions: revisions,
            Tasks: tasks,
            Goal: latest?.Direction ?? "",
            StateArt: latest?.State ?? "",
            Open: latest?.Open ?? [],
            Raw: (JsonObject)item.DeepClone());
    }

    static NotebookTask TaskFrom(JsonObject node)
    {
        var gold = node["goldModel"] is JsonObject gm
            ? new ModelCandidate(Text(gm["id"]), Text(gm["label"]), TextOrNull(gm["provider"]))
            : null;
        return new NotebookTask(
            Text(node["id"]),
            Text(node["title"]),
            Text(node["detail"]),
            Text(node["status"]),
            IdTextOrNull(node["revision_id"]),
            node["executionVersion"] is JsonValue version && version.TryGetValue<int>(out var execution) ? execution : 1,
            Timing: Text(node["timing"]) is { Length: > 0 } timing ? timing : "discretion",
            DeadlineAt: TextOrNull(node["deadlineAt"]),
            MegaTaskId: TextOrNull(node["megaTaskId"]),
            Raw: (JsonObject)node.DeepClone(),
            Source: TextOrNull(node["source"]),
            GoldModel: gold);
    }

    static JsonObject AccountToJson(ProviderAccounts.AccountMetadata account) => new()
    {
        ["key"] = account.Key,
        ["type"] = account.Type,
        ["source"] = account.Source,
        ["checkedAt"] = account.CheckedAt
    };

    static ProviderAccounts.AccountMetadata? AccountFromJson(JsonObject? node) => node is null
        ? null
        : new ProviderAccounts.AccountMetadata(
            NonEmptyOrNull(node["key"]),
            Text(node["type"]) is { Length: > 0 } t ? t : "unread",
            Text(node["source"]),
            TextOrNull(node["checkedAt"]));

    static string? IdTextOrNull(JsonNode? node)
    {
        if (node is not JsonValue value) return null;
        if (value.TryGetValue<string>(out var text)) return text;
        if (value.TryGetValue<long>(out var number)) return number.ToString(CultureInfo.InvariantCulture);
        return null;
    }

    static string? NonEmptyOrNull(JsonNode? node)
        => node is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0 ? text : null;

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
            // A request admitted before stop may reach the writer after its drain snapshot.
            // Only already-running (reentrant) writes may continue after disposal starts.
            if (Volatile.Read(ref _disposeOnce) != 0) throw NotAnswering();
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
    // Retain the task even after a timeout: tests can join it and late failures are observed.
    internal Task ShutdownCompletion { get; private set; } = Task.CompletedTask;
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
        var requestClock = Stopwatch.StartNew();
        var logThis = Interlocked.Increment(ref _requestsLogged) <= 20;
        if (logThis) Log($"request {method} {path}");
        _ = dispatch.ContinueWith(done =>
        {
            var failed = done.IsCompletedSuccessfully && done.Result.StatusCode >= 500;
            if (logThis || failed || requestClock.ElapsedMilliseconds > 5000)
                Log($"request {method} {path} answered in {requestClock.ElapsedMilliseconds} ms ({done.Status}"
                    + (done.IsCompletedSuccessfully ? $", {done.Result.StatusCode}" : "") + ")"
                    + (failed ? ": " + (done.Result.Body.Length > 300 ? done.Result.Body[..300] : done.Result.Body) : "")
                    + (done.Exception is { } error ? ": " + error.GetBaseException().Message : ""));
        }, TaskScheduler.Default);
        try
        {
            Task? winner = null;
            try { winner = await Task.WhenAny(dispatch, delay).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            if (winner == dispatch) return await FinishDispatch(dispatch).ConfigureAwait(false);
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
    static InvalidOperationException Fail(string message) => new(message);
    static EngineStatusException StatusError(int status, string message) => new(status, message);

    void LaunchStartupTasks()
    {
        _legacyClosed = Phase2 ? CloseLegacyTasksAsync() : Task.CompletedTask;
        Interlocked.Exchange(ref _modelsChecking, 1);
        _initialModelsSync = RunInitialModelsSyncAsync();
    }

    async Task CloseLegacyTasksAsync()
    {
        Log("old tasks: closing");
        try
        {
            await InWriteQueueAsync(async () =>
            {
                var current = await NotebookFile.ReadPlanAsync(PlanFile, AppRoot, CancellationToken.None).ConfigureAwait(false) as JsonObject;
                if (current is null) return 0;
                var changed = false;
                foreach (var project in ProjectsOf(current))
                {
                    if (project["tasks"] is not JsonArray tasks) continue;
                    foreach (var task in tasks.OfType<JsonObject>())
                    {
                        var version = task["executionVersion"] is JsonValue value && value.TryGetValue<int>(out var execution) ? execution : 1;
                        if (Text(task["status"]) == "running" && version != 2)
                        {
                            task["status"] = "superseded";
                            task["supersededReason"] = LegacyReason;
                            changed = true;
                        }
                    }
                }
                if (changed)
                    await SaveNotebookAsync(current, CancellationToken.None).ConfigureAwait(false);
                return 0;
            }).ConfigureAwait(false);
            Log("old tasks: closed");
        }
        catch (FileNotFoundException) { /* missing notebook is expected on a fresh folder */ }
        catch (DirectoryNotFoundException) { /* missing notebook folder is expected on a fresh folder */ }
        catch (Exception error)
        {
            Log("old tasks: failed: " + error.Message);
            Console.Error.WriteLine("Closing old work failed: " + error.Message);
        }
    }

    // The first screen waits for this. A program that never answers must not keep the app on "Starting
    // Planwharf" for ever: past these limits the start goes on with what is known, and the diary says so.
    internal static TimeSpan AccountSyncLimit { get; set; } = TimeSpan.FromSeconds(60);
    internal static TimeSpan QuotaReadLimit { get; set; } = TimeSpan.FromSeconds(30);
    internal static TimeSpan ModelSyncLimit { get; set; } = TimeSpan.FromSeconds(120);

    async Task RunInitialModelsSyncAsync()
    {
        var clock = Stopwatch.StartNew();
        try
        {
            Log("accounts: reading");
            if (!await Within(SyncAccountsAsync(), AccountSyncLimit).ConfigureAwait(false))
                Log($"accounts: still not read after {clock.ElapsedMilliseconds} ms; going on without waiting");
            else Log($"accounts: read in {clock.ElapsedMilliseconds} ms");
            if (RefreshModelsEnabled && ProviderModels is not null)
            {
                var models = Stopwatch.StartNew();
                Log("models: looking for models");
                if (!await Within(ProviderModels.RefreshAsync(true), ModelSyncLimit).ConfigureAwait(false))
                    Log($"models: still looking after {models.ElapsedMilliseconds} ms; going on without waiting");
                else Log($"models: done in {models.ElapsedMilliseconds} ms");
            }
        }
        catch (Exception error)
        {
            Log("models: failed: " + error.Message);
            Console.Error.WriteLine("Initial model discovery failed: " + error.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _modelsChecking, 0);
        }
    }

    void StartMonitorLoop()
    {
        if (MonitorIntervalMs <= 0) return;
        _monitorCts = new CancellationTokenSource();
        _monitorTimer = new PeriodicTimer(TimeSpan.FromMilliseconds(MonitorIntervalMs));
        _monitorLoop = RunMonitorLoopAsync(_monitorTimer, _monitorCts.Token);
    }

    async Task RunMonitorLoopAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (Volatile.Read(ref _acceptCallbacks) == 0 || Volatile.Read(ref _accepting) == 0) break;
                await MonitorTickAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { /* stopped on DisposeAsync */ }
    }

    internal Task MonitorTickAsync()
    {
        if (Volatile.Read(ref _acceptCallbacks) == 0 || Volatile.Read(ref _accepting) == 0
            || Interlocked.Exchange(ref _monitoring, 1) != 0)
            return Task.CompletedTask;

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_monitorLock) _activeMonitorTick = gate.Task;
        return RunMonitorTickCoreAsync(gate);
    }

    async Task RunMonitorTickCoreAsync(TaskCompletionSource gate)
    {
        try
        {
            await _initialModelsSync.ConfigureAwait(false);
            if (Volatile.Read(ref _acceptCallbacks) == 0 || Volatile.Read(ref _accepting) == 0) return;
            await SyncAccountsAsync().ConfigureAwait(false);
            if (Volatile.Read(ref _acceptCallbacks) == 0 || Volatile.Read(ref _accepting) == 0) return;
            await Orchestrator.RefreshRepositoriesAsync().ConfigureAwait(false);
            if (Volatile.Read(ref _acceptCallbacks) == 0 || Volatile.Read(ref _accepting) == 0) return;
            var state = await Orchestrator.SnapshotAsync().ConfigureAwait(false);
            if (Volatile.Read(ref _acceptCallbacks) == 0 || Volatile.Read(ref _accepting) == 0) return;
            if (IsWatching(state))
            {
                await InWriteQueueAsync(() =>
                {
                    if (Volatile.Read(ref _acceptCallbacks) == 0 || Volatile.Read(ref _accepting) == 0)
                        return Orchestrator.SnapshotAsync();
                    return Orchestrator.TickAsync();
                }).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            BackgroundFailed("Execution monitoring failed: ", error);
        }
        finally
        {
            Interlocked.Exchange(ref _monitoring, 0);
        }

        try
        {
            if (Volatile.Read(ref _acceptCallbacks) != 0 && Volatile.Read(ref _accepting) != 0)
            {
                var background = new List<Task>
                {
                    ObserveBackgroundAsync(() => Orchestrator.AutonomyTickAsync(), "Project autonomy failed: "),
                    ObserveBackgroundAsync(() => Orchestrator.GoalSplitTickAsync(), "Split goal continuation failed: "),
                    ObserveBackgroundAsync(() => Orchestrator.QuotaWatchTickAsync(), "Automatic model switch failed: ")
                };
                if (_phoneNotifier is not null)
                {
                    background.Add(ObserveBackgroundAsync(() => _phoneNotifier.CheckTransitionsAsync(), "Phone alert transitions failed: "));
                    background.Add(ObserveBackgroundAsync(() => _phoneNotifier.PollUpdatesAsync(), "Telegram bot polling failed: "));
                }
                Volatile.Write(ref _monitorBackground, Task.WhenAll(background));
            }
        }
        finally
        {
            lock (_monitorLock)
            {
                if (ReferenceEquals(_activeMonitorTick, gate.Task))
                    _activeMonitorTick = null;
            }
            gate.TrySetResult();
        }
    }

    static bool IsWatching(OrchestratorStateSnapshot state)
        => state.Projects.Any(row => row.Status == "watching")
            || state.Researches.Any(row => row.Status == "watching");

    static async Task ObserveBackgroundAsync(Func<Task> work, string prefix)
    {
        try { await work().ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        catch (Exception error) { BackgroundFailed(prefix, error); }
    }

    // The window has no console to read: these errors go to the diary, each one once until it changes.
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> BackgroundErrors = new(StringComparer.Ordinal);
    internal static bool BackgroundFailed(string prefix, Exception error)
    {
        Console.Error.WriteLine(prefix + error.Message);
        var text = error.GetType().Name + ": " + error.Message;
        if (BackgroundErrors.TryGetValue(prefix, out var before) && before == text) return false;
        BackgroundErrors[prefix] = text;
        Planwharf.Engine.Diary.Log(prefix + text);
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposeOnce, 1) != 0) return;
        Volatile.Write(ref _acceptCallbacks, 0);
        Volatile.Write(ref _accepting, 0);
        try { _monitorCts?.Cancel(); } catch (ObjectDisposedException) { }
        _monitorTimer?.Dispose();
        _monitorTimer = null;
        Note("stop");

        Task? inFlightMonitor;
        lock (_monitorLock) inFlightMonitor = _activeMonitorTick;
        var monitorLoop = _monitorLoop;

        var closed = false;
        Exception? closureError = null;
        try
        {
            if (inFlightMonitor is not null)
                await inFlightMonitor.WaitAsync(ShutdownTimeout).ConfigureAwait(false);
            try { await monitorLoop.WaitAsync(ShutdownTimeout).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            Note("monitor");
            Task tail;
            lock (_queueGate) tail = _queueTail;
            // The last write may have failed (its caller already got the error): it has still ended, so the writer
            // is drained. Only a write that has not ended keeps the lock.
            if (await Task.WhenAny(tail, Task.Delay(ShutdownTimeout)).ConfigureAwait(false) != tail) throw new TimeoutException();
            Note("drain");
            if (_orchestrator is not null)
            {
                // Shutdown has synchronous persistence before its first await. Start it on a
                // task so a blocked state gate or filesystem operation is also bounded.
                ShutdownCompletion = Task.Run(() => _orchestrator.ShutdownAsync());
                _ = ShutdownCompletion.ContinueWith(done => Log("shutdown failed: " + done.Exception),
                    CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                await ShutdownCompletion.WaitAsync(ShutdownTimeout).ConfigureAwait(false);
                Note("shutdown");
            }
            closed = true;
        }
        catch (TimeoutException error) { closureError = error; Note("timeout"); }
        catch (Exception error) { closureError = error; Note("uncertain"); }
        finally
        {
            _monitorCts?.Dispose();
            _monitorCts = null;
        }
        if (!closed)
        {
            // Fail closed: a write or shutdown may still be in progress. Leave the lock.
            throw new InvalidOperationException(AlreadyUsing(), closureError);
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
        // On Windows another program (an antivirus scan, a file viewer) can hold the lock file for a moment, so a read
        // fails or a deleted file still shows until it lets go (Windows CI). Try again for about two seconds before
        // keeping the lock.
        for (var attempt = 0; attempt < 40; attempt++)
        {
            try
            {
                var raw = File.ReadAllText(_lockFile);
                if (JsonNode.Parse(raw) is not JsonObject record) return false;
                if (record["ownerId"] is not JsonValue owner || !owner.TryGetValue<string>(out var id) || id != _ownerId) return false;
                File.Delete(_lockFile);
                if (!File.Exists(_lockFile)) return true;
            }
            catch (FileNotFoundException) { return true; }
            catch (DirectoryNotFoundException) { return true; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.Text.Json.JsonException) { return false; }
            Thread.Sleep(50);
        }
        return false;
    }

    void Note(string step)
    {
        lock (LifetimeTrace) LifetimeTrace.Add(step);
    }

    // A diary of the start and of slow requests, in the data folder: the C# engine stayed on "Starting Planwharf"
    // on the owner's computer with no error and nothing to read (3 December 2026).
    readonly object _logLock = new();
    string? _logFile;
    int _requestsLogged;
    internal void Log(string text)
    {
        var file = _logFile;
        if (file is null) return;
        try
        {
            lock (_logLock)
            {
                var info = new FileInfo(file);
                if (info.Exists && info.Length > 2_000_000) File.Delete(file);
                File.AppendAllText(file, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + " " + text + Environment.NewLine);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static async Task<bool> Within(Task work, TimeSpan limit)
    {
        var finished = await Task.WhenAny(work, Task.Delay(limit)).ConfigureAwait(false);
        if (finished != work) return false;
        await work.ConfigureAwait(false);
        return true;
    }

    sealed class SyncedProviderModels(
        ProviderModels.IProviderModelsInstance inner,
        Action syncModels) : ProviderModels.IProviderModelsInstance
    {
        public async Task<JsonObject> RefreshAsync(bool force = false, string? providerId = null)
        {
            var result = await inner.RefreshAsync(force, providerId).ConfigureAwait(false);
            syncModels();
            return result;
        }

        public JsonObject Snapshot() => inner.Snapshot();
        public Task InvalidateAsync(string providerId) => inner.InvalidateAsync(providerId);
        public void ObserveScope(string? providerId = null) => inner.ObserveScope(providerId);
    }

    sealed class ThreadSafeJsonList : IList<JsonObject>, IReadOnlyList<JsonObject>
    {
        readonly object _gate = new();
        readonly List<JsonObject> _items = [];

        public int Count { get { lock (_gate) return _items.Count; } }
        public bool IsReadOnly => false;

        public JsonObject this[int index]
        {
            get { lock (_gate) return _items[index]; }
            set { lock (_gate) _items[index] = value; }
        }

        public void Add(JsonObject item) { lock (_gate) _items.Add(item); }
        public void AddRange(IEnumerable<JsonObject> items) { lock (_gate) _items.AddRange(items); }
        public void Clear() { lock (_gate) _items.Clear(); }
        public bool Contains(JsonObject item) { lock (_gate) return _items.Contains(item); }
        public void CopyTo(JsonObject[] array, int arrayIndex) { lock (_gate) _items.CopyTo(array, arrayIndex); }
        public int IndexOf(JsonObject item) { lock (_gate) return _items.IndexOf(item); }
        public void Insert(int index, JsonObject item) { lock (_gate) _items.Insert(index, item); }
        public bool Remove(JsonObject item) { lock (_gate) return _items.Remove(item); }
        public void RemoveAt(int index) { lock (_gate) _items.RemoveAt(index); }

        public IEnumerator<JsonObject> GetEnumerator()
        {
            JsonObject[] snapshot;
            lock (_gate) snapshot = [.. _items];
            return ((IEnumerable<JsonObject>)snapshot).GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    // ChatMode.TalkInstruction and AdditionInstruction are the hooks Runner.AskPrompt already takes.
    // SavingMode.LeadInstruction has no parameter there: Runner.AskPrompt writes the same sentences
    // from the focus saving mode. BlockedReason, LeadFallbackNote, VerifyLightNote and ChangedSentence
    // are produced inside the engine, not injected through OrchestratorOptions.
    sealed class PromptedLead(string? attemptsFolder = null, Func<DateTimeOffset>? utcNow = null)
        : OrchestratorLeadQuestions.ILeadModelAdapter
    {
        readonly object _receiptGate = new();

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
            Action<JsonObject>? onLogEvent = string.IsNullOrWhiteSpace(attemptsFolder)
                ? null
                : record => Orchestrator.AppendLeadReceiptRecord(attemptsFolder, record, _receiptGate);
            var spoken = await Runner.AskOrchestratorAsync(
                info,
                talkInstruction: ChatMode.TalkInstruction,
                additionInstruction: ChatMode.AdditionInstruction,
                onLogEvent: onLogEvent,
                utcNow: utcNow).ConfigureAwait(false);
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
