// Port of engine/orchestrator.js: the composition root (`createOrchestrator`).
//
// This file is the Job 52 core. It owns the options, the single OrchestratorState instance, the single
// Execution bridge, the per-project isolation primitives and the lifecycle facade. Every other part of
// Job 52 lives in its own `Orchestrator.*.cs` partial file and must not edit this one.
//
// ============================================================================================
// CONTRACT: the members the other `Orchestrator.*.cs` partial files may use. These names and
// signatures are stable: do not redeclare them, call them. They are public rather than internal
// because the engine assembly grants no InternalsVisibleTo and the integration tests must see them.
// The root itself is created by `public static Orchestrator Create(OrchestratorOptions options)`.
// ============================================================================================
//
// State, store and persistence (OrchestratorState is the sole owner of orchestrator.json):
//   public OrchestratorState State                                  // the one loaded instance
//   public JsonObject Store                                         // State.Store, the one mutable store
//   public ExecutionBridge Bridge                                   // the one Execution bridge
//   public OrchestratorOptions Options                              // the injected collaborators
//   public string? Dir                                              // the engine data folder, or null
//   public string SessionId
//   public string Now()                                             // the injected clock
//   public void Persist()                                           // State.Persist(); never write the file here
//   public JsonObject EntryRow(string projectId)                    // the durable project row (shared)
//   public JsonObject RowFor(string projectId, string? megaTaskId)   // researches match, else EntryRow
//   public void Note(string projectId, string text)                 // project log line + NOTE timeline event
//   public bool NoteOnce(string projectId, string key, string text)  // one note per key and project
//   public JsonObject Inspect(string? folder)                        // containment-checked folder facts
//   public bool IsShuttingDown                                       // set by ShutdownAsync/CheckpointForUpdateAsync
//   public void BeginShutdown() / public void EndShutdown(bool previous)
//
// Team, lead and models (OrchestratorTeamModels computes; the root commits):
//   public JsonArray Roster(string? projectId = null)
//   public IReadOnlyList<JsonObject> RosterRows(string? projectId = null)
//   public TeamRosterContext RosterContext(string? projectId = null)
//   public JsonObject? LeadModel()
//   public string? LeadId()
//   public string ProjectLeadLabel(string projectId)
//   public string ProjectLeadLabel(string projectId, JsonObject? shared)
//   public JsonObject EnsureTeam(string projectId)
//   public JsonObject? TeamFor(string? projectId = null)
//   public JsonArray ModelCatalog                                    // the normalized model catalogue
//   public JsonArray ProviderDefinitions
//   public JsonArray PlansLive                                       // provider usage, refreshed on tick
//   public Task<JsonArray> RefreshPlansAsync(bool force, CancellationToken cancellationToken = default)
//
// Saving mode, chat mode and tools:
//   public string SavingModeOf(string? projectId)
//   public string StepSavingMode(string? projectId, JsonObject? sub, bool stamp)
//   public string? ProjectOfSub(JsonObject? sub)
//   public string ChatModeOf(string? projectId)
//   public JsonObject ToolsFor(string? projectId, string? modelId)
//
// Per-project isolation (one project never cancels, blocks or mutates another):
//   public string? CurrentProjectId                                  // AsyncLocal project context
//   public T WithTeam<T>(string? projectId, Func<T> work)             // enter the project context
//   public void WithTeam(string? projectId, Action work)
//   public Task<T> WithTeamAsync<T>(string? projectId, Func<Task<T>> work)
//   public Task<T> WithProjectGateAsync<T>(string? projectId, Func<Task<T>> work, CancellationToken ct = default)
//   public Task WithProjectGateAsync(string? projectId, Func<Task> work, CancellationToken ct = default)
//   public bool HoldsProjectGate(string? projectId)
//   public CancellationToken AskCancellation(string? projectId)       // per-project ask token
//   public AskToken NewAskToken(string? projectId, string? askKey = null)
//   public bool AskCurrent(AskToken token)
//   public void CancelAsk(string? projectId)                          // cancels only that project
//   public void BumpAskEpoch()                                        // every project's ask becomes stale
//   public ConcurrentDictionary<string, JsonObject> ThinkingByKey     // chat replies in flight
//   public ConcurrentDictionary<string, JsonObject> PullRequestFixes  // background fixes in flight
//
// Decisions and quota seams the bridge is built with (install a part's own logic instead of the default):
//   public void InstallBridgeHooks(OrchestratorBridgeHooks hooks)
//   public bool CoreIsLowQuota(JsonObject model)
//   public JsonObject CoreAutoSwitch()
//   public JsonObject CoreLimitFor(JsonObject? model)
//   public string CoreLimitSource(JsonObject model)
//   public string CoreLimitText(JsonObject model)
//   public void CoreNoteCredits(string? modelId, string? reason)
//   public bool IsAutoDecide(string projectId, JsonObject? projectData)
//   public static string? NormalizeSavingMode(string? value)        // savingMode.normalize, null when unknown
//   public static string Text(JsonNode? node)                       // a JSON string, or ""
//
// Checkpoint files and notebook shapes (the work lifecycle part owns the public approve/stop/resume
// surface; these are the core's, used by ShutdownAsync and CheckpointForUpdateAsync):
//   public static JsonObject CoreItemJson(NotebookProject item)
//   public static JsonObject CoreTaskJson(NotebookTask task)
//   public IReadOnlyList<int> CoreCollectPids(JsonObject row)
//   public void CoreFinishResearch(JsonObject record, string status, string? reason)
//   public JsonObject? CoreApplyCheckpoint(NotebookProject item, NotebookTask? job, JsonObject? facts, string? reason)
//   public JsonObject? CorePaintCheckpoint(JsonObject row, string? name, string? title)
//
// Views and lifecycle (public facade of this file; other parts call these, never reimplement them):
//   public Task<OrchestratorStateSnapshot> SnapshotAsync(string? projectId = null, CancellationToken ct = default)
//   public Task<OrchestratorStateSnapshot> TickAsync(string? projectId = null, CancellationToken ct = default)
//   public Task<SetFocusResult> SetFocusAsync(...)         public Task<ArchiveProjectResult> ArchiveProjectAsync(...)
//   public Task<InspectRepositoryResult> InspectRepositoryAsync(...)
//   public Task<PagedActivitySessions> ActivitySessionPageAsync(...)
//   public IReadOnlyList<JsonObject> StepOutcomes()        public IReadOnlyList<string> DocsFor(string? folder)
//   public int? PidFor(JsonObject? attempt)                public JsonObject ExecutionView(string projectId)
//   public JsonObject RestoreImported(string projectId, JsonNode? execution)
//   public Task<JsonObject> CheckpointForUpdateAsync(CancellationToken ct = default)
//   public Task ShutdownAsync(CancellationToken ct = default)
//   public void HydrateCheckpoints()
//   public Task<JsonObject> HomeAsync(JsonObject project, JsonObject snapshot, JsonNode? baseline = null)
//   public JsonObject ToolsFor(string? projectId, string? modelId)
//
// Differences from engine/orchestrator.js worth knowing (reported with this part):
//   * JavaScript has no push or alert hook in `createOrchestrator`; notifications live outside the
//     orchestrator (engine/push-email.cjs, engine/phone*.cjs). None is invented here.
//   * The per-project gate replaces the single `opts.runExclusive` queue for order serialisation; the
//     injected `RunExclusive` is still honoured where the JavaScript uses it.

using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;

namespace Planwharf.Engine;

// Everything that touches a process, a clock, the network or a provider arrives as a delegate, so tests
// inject fakes: the engine itself starts no process, opens no socket and calls no provider.
public sealed record OrchestratorOptions
{
    // The engine data folder. Without it nothing is persisted, exactly as in the JavaScript.
    public string? Dir { get; init; }
    // The notebook. `createOrchestrator` refuses to start without it.
    public Func<CancellationToken, Task<NotebookPlan>>? ReadPlan { get; init; }
    public Func<IReadOnlyList<CompletedNotebookTask>, CancellationToken, Task<NotebookPlan>>? CompleteTasks { get; init; }
    // The attempt store. `createOrchestrator` refuses to start without it.
    public AttemptEngine? Attempts { get; init; }
    public IExecutionAttempts? AttemptAdapter { get; init; }
    public SentinelSession? Sentinel { get; init; }
    public JsonArray? Models { get; init; }
    public JsonArray? Providers { get; init; }
    public string? SessionId { get; init; }
    public Func<string>? Now { get; init; }
    // Folder inspection and repository metadata: never the real filesystem in a test.
    public Func<string, JsonObject>? InspectFolder { get; init; }
    public Func<string, RepositoryInspectOptions?, CancellationToken, Task<RepositoryInfo>>? ReadRepository { get; init; }
    public int RepositoryPollMs { get; init; } = 300000;
    // Processes: liveness, stop and worker launch.
    public Func<int, bool>? IsProcessAlive { get; init; }
    public Func<int, bool>? KillWorker { get; init; }
    public Func<JsonObject, JsonObject>? SpawnWorker { get; init; }
    // Job 75a: the project tool check before any worker starts. Null runs the real check
    // (manifests in the linked folder, bounded version probes); tests inject a fake.
    public Func<string?, CancellationToken, Task<ProjectPrerequisiteReport>>? CheckPrerequisites { get; init; }
    // Job 75b: optional project test runner delegate for autonomy evaluation; null runs ProjectChecks.RunChecks.
    public Func<string, CancellationToken, Task<JsonObject?>>? RunChecks { get; init; }
    public Func<string, IReadOnlyList<string>, JsonObject?, Task<JsonObject>>? RunCommand { get; init; }
    // The lead model adapter and the calls in flight.
    public OrchestratorLeadQuestions.ILeadModelAdapter? AskModel { get; init; }
    public Action<string?>? AbortAsk { get; init; }
    public Action? AbortSupervisor { get; init; }
    // Provider usage.
    public Func<CancellationToken, Task<JsonArray>>? FetchPlans { get; init; }
    public int PlansTtlMs { get; init; } = 45000;
    // Notebook task preparation (autonomy and chat), and the work plan file setting.
    public Func<OrchestratorLeadQuestions.TaskPreparationRequest, CancellationToken, ValueTask<JsonObject>>? PrepareTask { get; init; }
    // Starts the work of a project from its goal, like applyStart in server.cjs: { ok, reason }.
    public Func<string, JsonObject, CancellationToken, ValueTask<JsonObject>>? ApplyStart { get; init; }
    public Func<bool>? KeepWorkPlan { get; init; }
    public PlanFile? WorkPlan { get; init; }
    public Func<Func<Task>, Task>? RunExclusive { get; init; }
    public bool EnforceSessionBoundary { get; init; }
    public bool Phase2 { get; init; }
    public IExecutionFiles? Files { get; init; }
    public OrchestratorLeadQuestions.IFileSystem? FileSystem { get; init; }
}

// A part that owns a bridge decision installs it here instead of editing this file.
public sealed record OrchestratorBridgeHooks
{
    public Func<JsonObject?, JsonObject, JsonObject?>? ResolveWorker { get; init; }
    public Func<JsonObject, JsonObject, bool>? WorkerEligible { get; init; }
    public Func<JsonObject?, JsonObject, JsonObject?>? ExplainNoWorker { get; init; }
    public Action<string, string>? OnRefusal { get; init; }
    public Func<JsonObject, IReadOnlyList<string>, JsonObject?>? Replacement { get; init; }
    public Func<JsonObject, bool>? IsLowQuota { get; init; }
}

// The JavaScript ask token: the key it belongs to, its number in that key, and the global epoch.
public sealed record AskToken(string Key, int Number, int Epoch);

public sealed partial class Orchestrator
{
    readonly OrchestratorOptions _options;
    readonly OrchestratorState _state;
    readonly ExecutionBridge _bridge;
    readonly string? _dir;
    readonly string _sessionId;
    readonly Func<string> _now;
    readonly JsonArray _models;
    readonly JsonArray _providerDefinitions;
    readonly InvocationLedger? _ledger;
    readonly object _ledgerLock = new();
    readonly Dictionary<string, string> _activeLeadInvocations = new(StringComparer.Ordinal);
    readonly Dictionary<string, Task> _repositoryPending = new(StringComparer.Ordinal);
    // Which refresh owns each pending entry (its start signal), so an old one never removes a newer one.
    readonly Dictionary<string, (Task Signal, CancellationToken Token)> _repositoryOwners = new(StringComparer.Ordinal);
    readonly object _repositoryLock = new();
    readonly object _catalogGate = new();

    // Per-project isolation. A project's context, ask token and gate are its own: cancelling or
    // serialising one project never reaches another, and different projects run fully in parallel.
    readonly AsyncLocal<string?> _currentProject = new();
    readonly AsyncLocal<GateHolder?> _heldGates = new();
    readonly ConcurrentDictionary<string, CancellationTokenSource> _projectAskCts = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, SemaphoreSlim> _projectGates = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, int> _askTokens = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, JsonObject> _thinkingByKey = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, JsonObject> _pullRequestFixes = new(StringComparer.Ordinal);
    int _askEpoch;
    int _shuttingDown;

    JsonArray _plansLive = PlanUsage.EmptyPlans();
    long _plansAtMs;
    Task<JsonArray>? _plansInflight;
    OrchestratorBridgeHooks _hooks = new();

    sealed class GateHolder
    {
        public required string ProjectId { get; init; }
        public GateHolder? Next { get; init; }
    }

    public OrchestratorOptions Options => _options;
    public OrchestratorState State => _state;
    public JsonObject Store => _state.Store;
    public ExecutionBridge Bridge => _bridge;
    public string? Dir => _dir;
    public string SessionId => _sessionId;
    public string Now() => _now();
    public InvocationLedger? Ledger => _ledger;
    public JsonArray ModelCatalog => _models;
    public JsonArray ProviderDefinitions => _providerDefinitions;

    public JsonArray SnapshotModelCatalog()
    {
        lock (_catalogGate) return (JsonArray)_models.DeepClone();
    }

    public JsonArray SnapshotProviderDefinitions()
    {
        lock (_catalogGate) return (JsonArray)_providerDefinitions.DeepClone();
    }

    public void SyncCatalogModels(IEnumerable<JsonObject> models)
    {
        ArgumentNullException.ThrowIfNull(models);
        lock (_catalogGate)
        {
            var known = new HashSet<string>(
                _models.OfType<JsonObject>().Select(m => Text(m["id"])),
                StringComparer.Ordinal);
            var byId = _models.OfType<JsonObject>().GroupBy(m => Text(m["id"]), StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            foreach (var model in models)
            {
                var id = Text(model["id"]);
                if (string.IsNullOrEmpty(id)) continue;
                if (known.Add(id)) { _models.Add((JsonNode)model.DeepClone()); continue; }
                // In Node the orchestrator and model discovery share the same model objects, so what discovery
                // finds (not installed, unavailable and why) shows at once. Here they are copies: bring the
                // fields discovery owns across, in the catalog's key order, and keep the orchestrator's own.
                if (byId.TryGetValue(id, out var mine) && !ReferenceEquals(mine, model)) MergeDiscovery(mine, model);
            }
        }
    }
    static readonly HashSet<string> DiscoveryFields = new(StringComparer.Ordinal)
    {
        "available", "notInstalled", "availabilityVerified", "availabilityCheckedAt", "availabilityWarning", "unavailableReason",
        "catalogExcluded", "capabilities", "label", "orchestratorEligible", "workerEligible"
    };
    static void MergeDiscovery(JsonObject mine, JsonObject catalog)
    {
        var own = mine.ToList();
        var merged = new List<KeyValuePair<string, JsonNode?>>();
        foreach (var (key, value) in catalog)
        {
            var take = DiscoveryFields.Contains(key) || !mine.ContainsKey(key);
            merged.Add(new(key, take ? value?.DeepClone() : mine[key]?.DeepClone()));
        }
        foreach (var (key, value) in own)
            if (!catalog.ContainsKey(key)) merged.Add(new(key, value?.DeepClone()));
        mine.Clear();
        foreach (var (key, value) in merged) mine[key] = value;
    }
    public JsonArray PlansLive => _plansLive;
    public ConcurrentDictionary<string, JsonObject> ThinkingByKey => _thinkingByKey;
    public ConcurrentDictionary<string, JsonObject> PullRequestFixes => _pullRequestFixes;
    public bool IsShuttingDown => Volatile.Read(ref _shuttingDown) != 0;

    public void BeginShutdown() => Volatile.Write(ref _shuttingDown, 1);
    public void EndShutdown(bool previous) => Volatile.Write(ref _shuttingDown, previous ? 1 : 0);
    public void InstallBridgeHooks(OrchestratorBridgeHooks hooks) => _hooks = hooks;

    public static Orchestrator Create(OrchestratorOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.ReadPlan is null) throw new ArgumentException(null, nameof(options));
        if (options.Attempts is null && options.AttemptAdapter is null) throw new ArgumentException(null, nameof(options));
        return new Orchestrator(options);
    }

    Orchestrator(OrchestratorOptions options)
    {
        _dir = string.IsNullOrWhiteSpace(options.Dir) ? null : options.Dir;
        _now = options.Now ?? (() => DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture));
        _sessionId = string.IsNullOrWhiteSpace(options.SessionId) ? Guid.NewGuid().ToString() : options.SessionId!;
        _ledger = !string.IsNullOrEmpty(_dir) ? Invocations.CreateInvocationLedger(_dir, _now) : null;
        _options = WrapOptions(options);

        // loadCatalog(opts.providers ? { schema: 3, providers } : opts.models || [])
        var catalog = ProviderCatalog.LoadCatalog(options.Providers is null
            ? options.Models?.DeepClone() ?? new JsonArray()
            : new JsonObject { ["schema"] = 3, ["providers"] = options.Providers.DeepClone() });
        // With providers the catalogue models are the fallback; without them, the given models are used
        // as they are. Both readings of the JavaScript collapse to "the given models, else the catalogue".
        _models = Clone(options.Models) ?? Rows(catalog.Models);
        _providerDefinitions = Clone(options.Providers) ?? Rows(catalog.Providers);

        // OrchestratorState owns orchestrator.json: loaded once here, kept, and never read or written
        // from this class. Every store mutation of every part goes through this one instance.
        _state = OrchestratorState.Load(_dir, new OrchestratorStateCollaborators(
            Now: _now,
            SessionId: _sessionId,
            IsProcessAlive: options.IsProcessAlive is null ? null : text => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid) && options.IsProcessAlive(pid),
            KillWorker: options.KillWorker,
            ReadPlan: options.ReadPlan,
            InspectRepository: options.ReadRepository ?? DefaultReadRepositoryAsync,
            RestoreUnavailableModels: RestoreUnavailableModels,
            RefreshPlans: (force, token) => RefreshPlansAsync(force, token),
            RefreshRepositoryMetadata: (plan, projectId) => RefreshRepositoryMetadata(plan, projectId),
            IsShuttingDown: () => IsShuttingDown,
            Attempts: options.Attempts,
            AttemptAdapter: options.AttemptAdapter,
            CompleteTasks: options.CompleteTasks,
            EnforceSessionBoundary: options.EnforceSessionBoundary,
            DispatchParts: DispatchPartsFor,
            Phase2: options.Phase2));

        // What an earlier start said about the tools is not known to be true now, and every launch checks them again. Kept,
        // the card went on showing a problem that an update had solved (owner, 23 December 2026).
        foreach (var row in (_state.Store["projects"] as JsonObject ?? []).Select(pair => pair.Value).OfType<JsonObject>()) row.Remove("prerequisites");

        // The bridge shares the durable rows of the store: `store.researches` match, else the project row.
        // One copy of each row, no second store, no split brain.
        _bridge = Execution.CreateExecutionBridge(new ExecutionOptions
        {
            Store = _state.Store,
            Attempts = options.Attempts ?? AttemptEngine.Create(_dir ?? Path.GetTempPath()),
            AttemptAdapter = options.AttemptAdapter,
            Directory = _dir ?? "",
            SessionId = _sessionId,
            RowFor = RowFor,
            Inspect = folder => Inspect(folder),
            Models = () => RosterRows(),
            ProjectModels = projectId => RosterRows(projectId),
            Now = _now,
            Persist = Persist,
            // leadId: () => leadModel()?.id || null
            LeadId = () => LeadModel() is JsonObject lead && Text(lead["id"]) is { Length: > 0 } id ? id : null,
            SpawnWorker = _options.SpawnWorker,
            PrerequisiteBlock = (projectId, folder) => PrerequisiteBlockForDispatch(projectId, folder),
            IsProcessAlive = options.IsProcessAlive,
            KillWorker = options.KillWorker,
            IsAutoDecide = (projectId, item) => IsAutoDecide(projectId, item?["project"] as JsonObject),
            LeadLabel = projectId => ProjectLeadLabel(projectId, LeadModel()),
            ResolveWorker = (worker, sub) => _hooks.ResolveWorker is not null ? _hooks.ResolveWorker(worker, sub) : CoreResolveWorker(worker, sub),
            WorkerEligible = (worker, sub) => _hooks.WorkerEligible is not null ? _hooks.WorkerEligible(worker, sub) : CoreWorkerEligible(worker, sub),
            ExplainNoWorker = (worker, sub) => _hooks.ExplainNoWorker?.Invoke(worker, sub),
            OnRefusal = (modelId, reason) => { if (_hooks.OnRefusal is not null) _hooks.OnRefusal(modelId, reason); else CoreOnRefusal(modelId, reason); },
            Replacement = (sub, exclude) => _hooks.Replacement is not null ? _hooks.Replacement(sub, exclude) : CoreReplacement(sub, exclude),
            FreezeSavingMode = (projectId, sub) => StepSavingMode(projectId, sub, true),
            Files = options.Files ?? new ExecutionFiles(),
            Plan = options.WorkPlan,
            OwnerRequest = AskedFor,
            OwnerAnswers = OwnerAnswersFor,
            Alone = work => _state.WithStore(work, "a change of the steps")
        });
        // The state reuses this very bridge; it refuses a bridge over a different store or row.
        _state.AttachExecutionBridge(_bridge);
    }

    static JsonArray? Clone(JsonArray? value) => value is null ? null : (JsonArray)value.DeepClone();
    static JsonArray Rows(IReadOnlyList<JsonObject> items) => new(items.Select(item => (JsonNode?)item.DeepClone()).ToArray());
    public static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";
    static bool Truthy(JsonNode? node) => Execution.Truthy(node);

    Task<RepositoryInfo> DefaultReadRepositoryAsync(string folder, RepositoryInspectOptions? options, CancellationToken cancellationToken)
        => Task.FromResult(new RepositoryInfo(CheckedAt: _now(), Folder: ProjectWorkspace.LinkedWorkspace(folder)));

    // A model left out after a failed call is tried again after a few minutes.
    void RestoreUnavailableModels()
    {
        if (!DateTimeOffset.TryParse(_now(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var now)) return;
        foreach (var model in _models.OfType<JsonObject>())
        {
            if (!ModelPolicy.AvailableAgain(model, now.ToUnixTimeMilliseconds())) continue;
            model["available"] = true;
            model["unavailableReason"] = null;
            model["unavailableAt"] = null;
        }
    }

    // OrchestratorState is the sole author of orchestrator.json.
    public void Persist() => _state.Persist();

    public JsonObject EntryRow(string projectId) => _state.EntryRow(projectId);

    // rowFor: (id, megaTaskId) => store.researches.find(record => record.megaTaskId === megaTaskId) || entry(id)
    public JsonObject RowFor(string projectId, string? megaTaskId) => _state.RowFor(projectId, megaTaskId);

    // A note is also written to the project's timeline, so the owner sees it in Progress.
    public void Note(string projectId, string text)
    {
        var row = EntryRow(projectId);
        var line = new JsonObject { ["at"] = _now(), ["text"] = text };
        var log = new JsonArray(line);
        foreach (var existing in (row["log"] as JsonArray ?? []).Take(11)) log.Add(existing?.DeepClone());
        row["log"] = log;
        if (string.IsNullOrEmpty(projectId) || Store["execution"]?["timeline"] is not JsonArray) return;
        try { _bridge.Event(projectId, "NOTE", text.Length > 2000 ? text[..2000] : text, new JsonObject()); }
        catch (InvalidOperationException) { /* the note stays in the project log */ }
    }

    public bool NoteOnce(string projectId, string key, string text)
    {
        if (string.IsNullOrEmpty(projectId) || string.IsNullOrEmpty(text)) return false;
        var row = EntryRow(projectId);
        if (row["savingNotes"] is not JsonObject notes) { notes = new JsonObject(); row["savingNotes"] = notes; }
        if (Truthy(notes[key])) return false;
        notes[key] = true;
        Note(projectId, text);
        return true;
    }

    // Folder inspection stays inside the linked project folder: outside it there are no facts, only the
    // JavaScript's error.
    public JsonObject Inspect(string? folder)
    {
        var canonical = ProjectWorkspace.LinkedWorkspace(folder);
        if (canonical is null) return new JsonObject { ["error"] = "Relink a real local project folder before inspection." };
        var facts = _options.InspectFolder is null ? OrchestratorState.DefaultInspectJson(canonical) : _options.InspectFolder(canonical);
        var copy = facts.Parent is null ? facts : (JsonObject)facts.DeepClone();
        copy["folder"] = canonical;
        return copy;
    }

    // ---------------------------------------------------------------------------------------------
    // Per-project isolation: context, ask tokens, gates.
    // ---------------------------------------------------------------------------------------------

    public string? CurrentProjectId => _currentProject.Value;

    // inTeam(projectId, fn): the project whose team, saving mode and chat mode apply to this flow.
    public T WithTeam<T>(string? projectId, Func<T> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (string.IsNullOrEmpty(projectId)) return work();
        var previous = _currentProject.Value;
        _currentProject.Value = projectId;
        try { return work(); }
        finally { _currentProject.Value = previous; }
    }

    public void WithTeam(string? projectId, Action work)
    {
        ArgumentNullException.ThrowIfNull(work);
        WithTeam(projectId, () => { work(); return true; });
    }

    public async Task<T> WithTeamAsync<T>(string? projectId, Func<Task<T>> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (string.IsNullOrEmpty(projectId)) return await work().ConfigureAwait(false);
        var previous = _currentProject.Value;
        _currentProject.Value = projectId;
        try { return await work().ConfigureAwait(false); }
        finally { _currentProject.Value = previous; }
    }

    // Orders of one project run one after another; different projects run at the same time. The work is
    // given as a callback because an AsyncLocal set inside an async method does not flow back to its
    // caller: the gate is recorded here, where the callback runs, so re-entering the same project's gate
    // inside its own order returns straight away instead of deadlocking.
    public async Task<T> WithProjectGateAsync<T>(string? projectId, Func<Task<T>> work, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (string.IsNullOrEmpty(projectId) || HoldsProjectGate(projectId)) return await work().ConfigureAwait(false);
        var gate = _projectGates.GetOrAdd(projectId, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var previous = _heldGates.Value;
        _heldGates.Value = new GateHolder { ProjectId = projectId, Next = previous };
        try { return await work().ConfigureAwait(false); }
        finally
        {
            _heldGates.Value = previous;
            gate.Release();
        }
    }

    public async Task WithProjectGateAsync(string? projectId, Func<Task> work, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        await WithProjectGateAsync(projectId, async () => { await work().ConfigureAwait(false); return true; }, cancellationToken).ConfigureAwait(false);
    }

    public bool HoldsProjectGate(string? projectId)
    {
        for (var held = _heldGates.Value; held is not null; held = held.Next)
            if (string.Equals(held.ProjectId, projectId, StringComparison.Ordinal)) return true;
        return false;
    }

    static string AskKeyOf(string? projectId, string? askKey)
        => string.IsNullOrEmpty(askKey) ? "chat:" + (projectId ?? "") : askKey;

    // Chat replies in flight, one per project: asking in one project never cancels another.
    public AskToken NewAskToken(string? projectId, string? askKey = null)
    {
        var key = AskKeyOf(projectId, askKey);
        var number = _askTokens.AddOrUpdate(key, 1, static (_, value) => value + 1);
        return new AskToken(key, number, Volatile.Read(ref _askEpoch));
    }

    public bool AskCurrent(AskToken token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return token.Epoch == Volatile.Read(ref _askEpoch)
            && _askTokens.TryGetValue(token.Key, out var number) && number == token.Number;
    }

    public CancellationToken AskCancellation(string? projectId)
        => _projectAskCts.GetOrAdd(projectId ?? "", static _ => new CancellationTokenSource()).Token;

    // Stopping or cancelling one project leaves every other project's token, gate and row untouched.
    public void CancelAsk(string? projectId)
    {
        var key = projectId ?? "";
        if (_projectAskCts.TryRemove(key, out var source))
        {
            try { source.Cancel(); } catch (ObjectDisposedException) { /* already finished */ }
            source.Dispose();
        }
        _askTokens.AddOrUpdate(AskKeyOf(projectId, null), 1, static (_, value) => value + 1);
        _thinkingByKey.TryRemove(key, out _);
        _options.AbortAsk?.Invoke(AskKeyOf(projectId, null));
    }

    // Shutdown and the update checkpoint make every ask of every project stale at once.
    public void BumpAskEpoch()
    {
        Interlocked.Increment(ref _askEpoch);
        _thinkingByKey.Clear();
        foreach (var key in _projectAskCts.Keys.ToList())
        {
            if (!_projectAskCts.TryRemove(key, out var source)) continue;
            try { source.Cancel(); } catch (ObjectDisposedException) { /* already finished */ }
            source.Dispose();
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Team, lead, saving mode and chat mode. OrchestratorTeamModels computes; the root commits.
    // ---------------------------------------------------------------------------------------------

    public TeamRosterContext RosterContext(string? projectId = null)
    {
        var scope = string.IsNullOrEmpty(projectId) ? CurrentProjectId : projectId;
        return new TeamRosterContext
        {
            Models = SnapshotModelCatalog(),
            Store = Store,
            ProviderDefinitions = SnapshotProviderDefinitions(),
            PlansLive = _plansLive,
            CurrentProjectId = () => scope ?? "",
            Now = _now,
            Persist = Persist,
            ExecutionBridge = _bridge
        };
    }

    // Order is always state, then catalog. State snapshots already own the first gate
    // when they call the roster collaborator; neither gate is held across an await.
    T WithTeamState<T>(Func<T> work, [System.Runtime.CompilerServices.CallerMemberName] string holder = "") => _state.WithStore(() =>
    {
        lock (_catalogGate) return work();
    }, holder);

    public JsonArray Roster(string? projectId = null)
        => WithTeamState(() => OrchestratorTeamModels.BuildRoster(RosterContext(projectId)));
    public IReadOnlyList<JsonObject> RosterRows(string? projectId = null) => [.. Roster(projectId).OfType<JsonObject>()];

    public JsonObject? TeamFor(string? projectId = null)
    {
        var scope = string.IsNullOrEmpty(projectId) ? CurrentProjectId : projectId;
        return string.IsNullOrEmpty(scope) ? null : (Store["projectTeams"] as JsonObject)?[scope] as JsonObject;
    }

    public string? LeadId()
    {
        var team = TeamFor();
        var id = Text((team ?? Store)["orchestratorId"]);
        return string.IsNullOrEmpty(id) ? null : id;
    }

    /// <summary>Reads several things of a team in one turn: asked one by one, each waited for the work of the others.</summary>
    public T ReadTogether<T>(string? projectId, Func<T> read) => WithTeam(projectId, () => WithTeamState(read));

    public JsonObject? LeadModel() => WithTeamState(() => OrchestratorTeamModels.SelectLead(RosterContext()));

    public string ProjectLeadLabel(string projectId) => ProjectLeadLabel(projectId, LeadModel());

    public string ProjectLeadLabel(string projectId, JsonObject? shared) => ProjectLeadLabel(projectId, shared, () => RosterRows());

    /// <summary>The lead's name of a project, from a team already read: a screen with many projects reads it once, and only if a project has its own lead.</summary>
    public string ProjectLeadLabel(string projectId, JsonObject? shared, Func<IReadOnlyList<JsonObject>> team)
    {
        var teams = Store["projectTeams"] as JsonObject;
        var own = teams is not null && teams.ContainsKey(projectId) ? Text((teams[projectId] as JsonObject)?["orchestratorId"]) : "";
        var model = string.IsNullOrEmpty(own) ? shared : team().FirstOrDefault(item => Text(item["id"]) == own);
        if (model is null) return OrchestratorState.OrchestratorDefaultName;
        var label = Text(model["label"]);
        return string.IsNullOrEmpty(label) ? Text(model["id"]) : label;
    }

    // A new project team starts as a copy of the shared team.
    public JsonObject EnsureTeam(string projectId)
        => WithTeamState(() => EnsureTeamCore(projectId));

    JsonObject EnsureTeamCore(string projectId)
    {
        if (Store["projectTeams"] is not JsonObject teams) { teams = new JsonObject(); Store["projectTeams"] = teams; }
        if (teams[projectId] is JsonObject existing) return existing;
        var roles = new JsonObject();
        foreach (var item in OrchestratorTeamModels.BuildRoster(RosterContext() with { CurrentProjectId = static () => "" }).OfType<JsonObject>())
        {
            var scope = Text(item["accountScope"]);
            roles[(string.IsNullOrEmpty(scope) ? "-" : scope) + "|" + Text(item["id"])] = item["roles"]?.DeepClone() ?? new JsonObject();
        }
        var team = new JsonObject
        {
            ["orchestratorId"] = Store["orchestratorId"]?.DeepClone(),
            ["roles"] = roles,
            ["notLead"] = Store["notLead"]?.DeepClone() ?? new JsonArray()
        };
        teams[projectId] = team;
        return team;
    }

    public string SavingModeOf(string? projectId)
        => ModelRouting.PersistedSavingMode(string.IsNullOrEmpty(projectId) ? null : Text((Store["savingModes"] as JsonObject)?[projectId]));

    public string? ProjectOfSub(JsonObject? sub)
    {
        if (!string.IsNullOrEmpty(CurrentProjectId)) return CurrentProjectId;
        var megaTaskId = Text(sub?["megaTaskId"]);
        if (string.IsNullOrEmpty(megaTaskId)) return null;
        var mega = (Store["execution"]?["megaTasks"] as JsonArray)?.OfType<JsonObject>()
            .FirstOrDefault(item => Text(item["id"]) == megaTaskId);
        var projectId = Text(mega?["projectId"]);
        return string.IsNullOrEmpty(projectId) ? null : projectId;
    }

    // The mode a step started with. A new step takes the mode saved now; a running step keeps its own.
    public string StepSavingMode(string? projectId, JsonObject? sub, bool stamp)
    {
        var id = string.IsNullOrEmpty(projectId) ? ProjectOfSub(sub) : projectId;
        var current = SavingModeOf(id);
        var subId = Text(sub?["id"]);
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(subId)) return current;
        var row = EntryRow(id);
        var saved = NormalizeSavingMode(Text((row["stepModes"] as JsonObject)?[subId]));
        if (saved is not null) return saved;
        if (!stamp) return current;
        if (row["stepModes"] is not JsonObject stepModes) { stepModes = new JsonObject(); row["stepModes"] = stepModes; }
        stepModes[subId] = current;
        Persist();
        return current;
    }

    public string ChatModeOf(string? projectId)
    {
        var saved = string.IsNullOrEmpty(projectId) ? "" : Text((Store["chatModes"] as JsonObject)?[projectId]);
        return saved is "talk" or "plan" ? saved : "plan";
    }

    public JsonObject ToolsFor(string? projectId, string? modelId)
    {
        var settings = (Store["projectTools"] as JsonObject)?[projectId ?? ""] as JsonObject;
        var models = settings?["models"] as JsonObject;
        var chosen = modelId is not null && models?[modelId] is JsonObject own ? own : settings?["default"] as JsonObject;
        var flags = new JsonObject();
        foreach (var name in Claude.ToolNames) flags[name] = chosen?[name]?.GetValueKind() == System.Text.Json.JsonValueKind.True;
        return flags;
    }

    public bool IsAutoDecide(string projectId, JsonObject? projectData)
    {
        if (projectData?["autoDecide"]?.GetValueKind() is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False)
            return Truthy(projectData["autoDecide"]);
        if ((Store["autoDecide"] as JsonObject)?[projectId]?.GetValueKind() is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False)
            return Truthy((Store["autoDecide"] as JsonObject)![projectId]);
        return Truthy(Store["defaultAutoDecide"]);
    }

    // savingMode.normalize: an unknown mode is not a mode, so a step keeps the project's current one.
    public static string? NormalizeSavingMode(string? value)
    {
        var mode = (value ?? "").Trim().ToLowerInvariant().Replace('_', '-');
        while (mode.Contains("  ", StringComparison.Ordinal)) mode = mode.Replace("  ", " ", StringComparison.Ordinal);
        return mode switch
        {
            "normal" or "normale" => "normal",
            "safe" or "sicura" or "sicuro" => "safe",
            "ultra-safe" or "ultra safe" or "ultrasafe" or "ultra sicura" or "ultra sicuro" => "ultra-safe",
            _ => null
        };
    }

    static string VerifyLightNote(string mode)
        => ModelRouting.SavingModeLabel(mode) + " uses a light model to verify. The usual strong model for Verify gives way to this mode.";

    // ---------------------------------------------------------------------------------------------
    // Provider usage and the quota limits the roster and the bridge read.
    // ---------------------------------------------------------------------------------------------

    public Task<JsonArray> RefreshPlansAsync(bool force, CancellationToken cancellationToken = default)
    {
        if (_options.FetchPlans is null) return Task.FromResult(_plansLive);
        var age = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - _plansAtMs;
        if (!force && _plansAtMs != 0 && age < _options.PlansTtlMs) return Task.FromResult(_plansLive);
        var inflight = _plansInflight;
        if (inflight is not null) return inflight;
        _plansInflight = FetchPlansCoreAsync(cancellationToken);
        return _plansInflight;
    }

    async Task<JsonArray> FetchPlansCoreAsync(CancellationToken cancellationToken)
    {
        try
        {
            var list = await _options.FetchPlans!(cancellationToken).ConfigureAwait(false);
            if (list is null || list.Count == 0) throw new InvalidOperationException(null);
            _plansLive = PlanStatus.MergePlans(_plansLive, list);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // Previous percentages cannot verify a current limit: the pools become unreadable, not stale.
            var previous = _plansLive.Count > 0 ? _plansLive : PlanUsage.EmptyPlans();
            var reset = new JsonArray();
            foreach (var pool in previous.OfType<JsonObject>())
            {
                var copy = (JsonObject)pool.DeepClone();
                copy["readable"] = false;
                copy["leftPct"] = null;
                copy["pct"] = null;
                copy["exhausted"] = false;
                copy["windows"] = new JsonArray();
                copy["reason"] = "Provider usage refresh failed; previous percentages cannot verify a current limit.";
                reset.Add((JsonNode)copy);
            }
            _plansLive = reset;
        }
        finally
        {
            _plansAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            _plansInflight = null;
        }
        return _plansLive;
    }

    public JsonObject CoreAutoSwitch()
    {
        var saved = Store["autoSwitch"] as JsonObject;
        var defaults = ModelPolicy.AutoSwitchDefault();
        var legacyRaw = Num(saved?["thresholdPercent"]);
        var legacy = legacyRaw is not null && legacyRaw != 20 && Num(saved?["fiveHourPercent"]) is null ? legacyRaw : null;
        var fiveHour = Num(saved?["fiveHourPercent"]) ?? legacy ?? Num(defaults["fiveHourPercent"]) ?? 0;
        var weekly = Num(saved?["weeklyPercent"]) ?? legacy ?? Num(defaults["weeklyPercent"]) ?? 0;
        return new JsonObject
        {
            ["enabled"] = saved?["enabled"]?.GetValueKind() != System.Text.Json.JsonValueKind.False,
            ["fiveHourPercent"] = fiveHour,
            ["weeklyPercent"] = weekly,
            ["thresholdPercent"] = Math.Max(fiveHour, weekly)
        };
    }

    // A model's limit: its own, else its company's (its quota pool), else the general one.
    public JsonObject CoreLimitFor(JsonObject? model)
    {
        var own = model is null ? null : (Store["quotaLimits"] as JsonObject)?[Text(model["id"])] as JsonObject;
        var pool = model is null ? "" : Text(model["quotaPoolId"]) is { Length: > 0 } p ? p : Text(model["plan"]);
        var companyPool = model is null ? "" : Text(model["companyPoolId"]) is { Length: > 0 } c ? c : pool;
        var company = string.IsNullOrEmpty(companyPool) ? null : (Store["poolLimits"] as JsonObject)?[companyPool] as JsonObject;
        var general = CoreAutoSwitch();
        if (own?["none"]?.GetValueKind() == System.Text.Json.JsonValueKind.True
            || (own is null && company?["none"]?.GetValueKind() == System.Text.Json.JsonValueKind.True))
            return ModelPolicy.QuotaLimit(new JsonObject { ["none"] = true });
        double Pick(string key) => Num(own?[key]) ?? Num(company?[key]) ?? Num(general[key]) ?? 0;
        return ModelPolicy.QuotaLimit(new JsonObject { ["fiveHourPercent"] = Pick("fiveHourPercent"), ["weeklyPercent"] = Pick("weeklyPercent") });
    }

    public string CoreLimitSource(JsonObject model)
    {
        ArgumentNullException.ThrowIfNull(model);
        if ((Store["quotaLimits"] as JsonObject)?[Text(model["id"])] is not null) return "model";
        var pool = Text(model["companyPoolId"]) is { Length: > 0 } c ? c : Text(model["quotaPoolId"]) is { Length: > 0 } q ? q : Text(model["plan"]);
        return !string.IsNullOrEmpty(pool) && (Store["poolLimits"] as JsonObject)?[pool] is not null ? "company" : "general";
    }

    public string CoreLimitText(JsonObject model)
    {
        var limit = CoreLimitFor(model);
        if (limit["none"]?.GetValueKind() == System.Text.Json.JsonValueKind.True) return "no limit";
        var fiveHour = Num(limit["fiveHourPercent"]) ?? 0;
        var weekly = Num(limit["weeklyPercent"]) ?? 0;
        return fiveHour == weekly
            ? FormattableString.Invariant($"{fiveHour}%")
            : FormattableString.Invariant($"{fiveHour}% on 5 hours, {weekly}% on the week");
    }

    public bool CoreIsLowQuota(JsonObject model)
    {
        if (_hooks.IsLowQuota is not null) return _hooks.IsLowQuota(model);
        return Truthy(CoreAutoSwitch()["enabled"]) && ModelPolicy.LowQuota(model, _plansLive, CoreLimitForNode);
    }

    JsonNode? CoreLimitForNode(JsonObject model) => CoreLimitFor(model);

    static double? Num(JsonNode? node) => node?.GetValueKind() == System.Text.Json.JsonValueKind.Number
        && double.TryParse(node.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
        && double.IsFinite(value) ? value : null;

    // ---------------------------------------------------------------------------------------------
    // The bridge's own decisions. A part may install its own through InstallBridgeHooks; these are the
    // JavaScript's defaults, so the bridge behaves the same before any part is loaded.
    // ---------------------------------------------------------------------------------------------

    static JsonObject? JobOf(JsonObject? sub, string mode)
    {
        if (sub is null) return null;
        if (mode == "normal") return sub;
        var job = (JsonObject)sub.DeepClone();
        job["savingMode"] = mode;
        return job;
    }

    static bool CanDo(JsonObject candidate, string capability)
        => candidate["capabilities"]?[capability]?.GetValueKind() != System.Text.Json.JsonValueKind.False;

    static bool HasQuotaRoom(JsonObject candidate)
        => Truthy(candidate["providerCatalog"]) || (Num(candidate["remaining"]) ?? 0) >= (Num(candidate["cost"]) ?? 0);

    JsonObject? CoreResolveWorker(JsonObject? worker, JsonObject sub)
    {
        var projectId = ProjectOfSub(sub);
        var mode = StepSavingMode(projectId, sub, false);
        bool InMode(JsonObject candidate) => OrchestratorTeamModels.AllowedBySavingMode(mode, candidate);
        var job = JobOf(sub, mode);
        var role = ModelRoles.AssignmentRole(sub);

        // Ultra safe verifies with a light model. Say so once, including when a later slice starts
        // after the mode changed.
        JsonObject? Finish(JsonObject? model)
        {
            if (model is not null && mode == "ultra-safe" && role == "verifier" && projectId is not null)
                NoteOnce(projectId, "verify-light:" + mode, VerifyLightNote(mode));
            return model;
        }

        // A Gold step never switches. If the mode leaves that model out, it does not start.
        if (sub["goldModel"] is not null && role == "worker") return worker is not null && InMode(worker) ? worker : null;
        if (Text(sub["type"]) == "RESEARCH") return worker is not null && InMode(worker) ? worker : null;

        var roster = Roster(projectId);
        var resolved = worker is not null && InMode(worker)
            ? ModelPolicy.ResolveUsageFallback(worker, roster, _plansLive, candidate => InMode(candidate)
                && ModelRoles.PermitsAssignment(candidate, job)
                && candidate["providerEnabled"]?.GetValueKind() != System.Text.Json.JsonValueKind.False
                && (Text(sub["type"]) == "AUDIT" || CanDo(candidate, "canCode"))
                && HasQuotaRoom(candidate))
            : null;
        if (resolved is not null && InMode(resolved))
        {
            var settings = CoreAutoSwitch();
            if (!Truthy(settings["enabled"]) || !ModelPolicy.LowQuota(resolved, _plansLive, CoreLimitForNode)) return Finish(resolved);
            // Starting a step on a model already under the switch threshold: take one above it, or wait.
            var running = new JsonArray(new JsonObject { ["subTaskId"] = Text(sub["id"]), ["modelId"] = Text(resolved["id"]) });
            var better = ModelPolicy.QuotaSwitches(running, roster, _plansLive, CoreLimitForNode, true,
                (candidate, _) => InMode(candidate) && ModelRoles.PermitsAssignment(candidate, job)
                    && (Text(sub["type"]) == "AUDIT" || CanDo(candidate, "canCode"))
                    && !Truthy(ModelPolicy.UsagePolicy(candidate, _plansLive)["blocked"]),
                InMode).OfType<JsonObject>().FirstOrDefault();
            // Nobody above the limit: the step does not start, and explainNoWorker says it waits for quota.
            if (better is null) return null;
            var toId = Text(better["toModelId"]);
            return Finish(roster.OfType<JsonObject>().FirstOrDefault(model => Text(model["id"]) == toId));
        }
        // Quota not read yet: wait for it rather than switch model on a guess.
        if (worker is not null && InMode(worker) && Text(ModelPolicy.UsagePolicy(worker, _plansLive)["state"]) == "unread") return null;
        // The assigned model is disabled, outside the saving mode, or out of quota with no fallback set.
        var skip = new JsonArray();
        if (worker is not null) skip.Add((JsonNode?)JsonValue.Create(Text(worker["id"])));
        else if (Text(sub["assignedModelId"]) is { Length: > 0 } assigned) skip.Add((JsonNode?)JsonValue.Create(assigned));
        var options = new JsonObject
        {
            ["job"] = job?.Parent is null ? job : job.DeepClone(),
            ["usage"] = Store["usage"]?.DeepClone() ?? new JsonObject(),
            ["skip"] = skip,
            ["plans"] = _plansLive.DeepClone(),
            ["savingMode"] = mode
        };
        var picked = OrchestratorTeamModels.PickWorker(roster, options, CoreIsLowQuota);
        if (picked is null) return Finish(null);
        var pickedId = Text(picked["id"]);
        return Finish(roster.OfType<JsonObject>().FirstOrDefault(model => Text(model["id"]) == pickedId));
    }

    bool CoreWorkerEligible(JsonObject worker, JsonObject sub)
    {
        var mode = StepSavingMode(ProjectOfSub(sub), sub, false);
        var job = JobOf(sub, mode);
        var role = ModelRoles.AssignmentRole(sub);
        var type = Text(sub["type"]);
        return OrchestratorTeamModels.AllowedBySavingMode(mode, worker)
            && ModelRoles.PermitsAssignment(worker, job)
            && (role == "reviewer" || (type == "RESEARCH" ? CanDo(worker, "canResearch") : CanDo(worker, "canCode")))
            && worker["providerEnabled"]?.GetValueKind() != System.Text.Json.JsonValueKind.False
            && !Truthy(ModelPolicy.UsagePolicy(worker, _plansLive)["blocked"])
            && !PlanUsage.PlanExhausted(_plansLive, Text(worker["quotaPoolId"]) is { Length: > 0 } pool ? pool : Text(worker["plan"]))
            && HasQuotaRoom(worker);
    }

    void CoreOnRefusal(string modelId, string reason)
    {
        var model = Roster().OfType<JsonObject>().FirstOrDefault(item => Text(item["id"]) == modelId);
        CoreNoteCredits(modelId, reason);
        var noted = PlanStatus.NotePlanRefusal(_plansLive, model, reason);
        if (!string.IsNullOrEmpty(noted.Status))
        {
            _plansLive = noted.Plans;
            ProviderRefusal.RecordRefusal(Store, modelId, "Plan " + noted.Status + ".", _now());
        }
        else ProviderRefusal.RecordRefusal(Store, modelId, reason, _now());
        Persist();
    }

    static readonly System.Text.RegularExpressions.Regex CreditsNeededPattern = new(
        "requires usage credits|purchase (?:more )?(?:usage )?credits|manage usage credits",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.ECMAScript
        | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    public void CoreNoteCredits(string? modelId, string? reason)
    {
        if (string.IsNullOrEmpty(modelId) || !CreditsNeededPattern.IsMatch(reason ?? "")) return;
        if (Store["creditsNeeded"] is not JsonObject credits) { credits = new JsonObject(); Store["creditsNeeded"] = credits; }
        credits[modelId] = new JsonObject { ["at"] = _now() };
    }

    // Verify checks the work best with other eyes: a company that did not build comes first, then the
    // other models, and a model that built a step of the same work only when nobody else is available.
    JsonObject? CoreReplacement(JsonObject sub, IReadOnlyList<string> exclude)
    {
        var mode = StepSavingMode(ProjectOfSub(sub), sub, false);
        var job = JobOf(sub, mode);
        var list = Roster(ProjectOfSub(sub)).OfType<JsonObject>().ToList();
        var megaTaskId = Text(sub["megaTaskId"]);
        if (ModelRoles.AssignmentRole(sub) == "verifier" && !string.IsNullOrEmpty(megaTaskId))
        {
            var built = (Store["execution"]?["subTasks"] as JsonArray ?? []).OfType<JsonObject>()
                .Where(other => Text(other["megaTaskId"]) == megaTaskId && Text(other["id"]) != Text(sub["id"])
                    && ModelRoles.AssignmentRole(other) != "verifier")
                .SelectMany(other => new[] { Text(other["assignedModelId"]), Text(other["fallbackFrom"]) })
                .Where(id => !string.IsNullOrEmpty(id)).ToList();
            string CompanyOf(JsonObject model) => Text(model["companyId"]) is { Length: > 0 } company ? company
                : Text(model["providerId"]) is { Length: > 0 } provider ? provider : Text(model["provider"]);
            var companies = built.Select(id => list.FirstOrDefault(item => Text(item["id"]) == id))
                .Where(model => model is not null).Select(model => CompanyOf(model!))
                .Where(name => !string.IsNullOrEmpty(name)).ToHashSet(StringComparer.Ordinal);
            int Rank(JsonObject model) => built.Contains(Text(model["id"]), StringComparer.Ordinal) ? 2
                : companies.Contains(CompanyOf(model)) ? 1 : 0;
            list = [.. list.OrderBy(Rank)];
        }
        var options = new JsonObject
        {
            ["job"] = job?.Parent is null ? job : job.DeepClone(),
            ["usage"] = Store["usage"]?.DeepClone() ?? new JsonObject(),
            ["skip"] = new JsonArray((exclude ?? []).Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()),
            ["plans"] = _plansLive.DeepClone(),
            ["savingMode"] = mode
        };
        return OrchestratorTeamModels.PickWorker(new JsonArray(list.Select(item => (JsonNode?)item.DeepClone()).ToArray()), options, CoreIsLowQuota);
    }

    // ---------------------------------------------------------------------------------------------
    // The lifecycle facade. Each method delegates to the part that owns the logic.
    // ---------------------------------------------------------------------------------------------

    OrchestratorOptions WrapOptions(OrchestratorOptions options)
    {
        if (_ledger is null) return options;
        var innerAsk = options.AskModel;
        var innerAbort = options.AbortAsk;
        var innerSpawn = options.SpawnWorker;
        return options with
        {
            AskModel = innerAsk is null ? null : new LedgerLeadAdapter(this, innerAsk),
            AbortAsk = innerAbort is null && innerAsk is null ? null : key =>
            {
                lock (_ledgerLock)
                {
                    foreach (var pair in _activeLeadInvocations.ToList())
                    {
                        if (!string.IsNullOrEmpty(key) && pair.Key != key) continue;
                        _ledger.Finish(pair.Value, "BLOCKED");
                        _activeLeadInvocations.Remove(pair.Key);
                    }
                }
                innerAbort?.Invoke(key);
            },
            SpawnWorker = innerSpawn is null ? null : info =>
            {
                ArgumentNullException.ThrowIfNull(info);
                var worker = info["worker"] as JsonObject;
                var provider = worker?["providerId"]?.DeepClone() ?? worker?["provider"]?.DeepClone();
                string id;
                lock (_ledgerLock)
                {
                    id = _ledger.Start(new JsonObject
                    {
                        ["role"] = "worker",
                        ["projectId"] = info["projectId"]?.DeepClone(),
                        ["megaTaskId"] = info["megaTaskId"]?.DeepClone(),
                        ["subTaskId"] = info["subTaskId"]?.DeepClone(),
                        ["attemptId"] = info["attemptId"]?.DeepClone(),
                        ["provider"] = provider,
                        ["model"] = worker?["cli"]?.DeepClone(),
                        ["modelId"] = worker?["id"]?.DeepClone(),
                        ["accountKey"] = worker?["accountKey"]?.DeepClone(),
                        ["accountType"] = worker?["accountType"]?.DeepClone(),
                        ["reason"] = Text(info["job"]?["kind"]) == "research" ? "approved research" : "approved work"
                    });
                }
                try
                {
                    var receipt = innerSpawn(info);
                    lock (_ledgerLock)
                    {
                        _ledger.Update(id, new JsonObject
                        {
                            ["pid"] = receipt?["pid"]?.DeepClone(),
                            ["exitPath"] = info["exitPath"]?.DeepClone(),
                            ["resultPath"] = info["resultPath"]?.DeepClone()
                        });
                        if (!Truthy(receipt?["pid"])) _ledger.Finish(id, "FAILED");
                    }
                    return receipt!;
                }
                catch
                {
                    lock (_ledgerLock) _ledger.Finish(id, "FAILED");
                    throw;
                }
            }
        };
    }

    sealed class LedgerLeadAdapter(Orchestrator owner, OrchestratorLeadQuestions.ILeadModelAdapter inner)
        : OrchestratorLeadQuestions.ILeadModelAdapter
    {
        public async ValueTask<OrchestratorLeadQuestions.LeadSpokenResponse> AskModelAsync(
            OrchestratorLeadQuestions.LeadAskInvocation invocation,
            CancellationToken cancellationToken = default)
        {
            var isSupervisor = invocation.Purpose == "supervisor";
            var modelData = invocation.Model.Data;
            var provider = modelData["providerId"]?.DeepClone() ?? modelData["provider"]?.DeepClone();
            var megaTaskId = isSupervisor
                ? invocation.State["facts"]?["megaTaskId"]?.DeepClone()
                : invocation.State["executionHandoff"]?["megaTask"]?["id"]?.DeepClone();
            var key = !string.IsNullOrEmpty(invocation.AskKey)
                ? invocation.AskKey
                : "chat:" + (invocation.ProjectId ?? "");
            string id;
            lock (owner._ledgerLock)
            {
                id = owner._ledger!.Start(new JsonObject
                {
                    ["role"] = isSupervisor ? "supervisor" : "orchestrator",
                    ["projectId"] = invocation.ProjectId,
                    ["megaTaskId"] = megaTaskId,
                    ["provider"] = provider,
                    ["model"] = modelData["cli"]?.DeepClone(),
                    ["modelId"] = modelData["id"]?.DeepClone(),
                    ["accountKey"] = modelData["accountKey"]?.DeepClone(),
                    ["accountType"] = modelData["accountType"]?.DeepClone(),
                    ["reason"] = isSupervisor
                        ? "Supervisor advisory question"
                        : (invocation.AllowActions == false ? "clarification" : "user reasoning request")
                });
                if (!isSupervisor) owner._activeLeadInvocations[key] = id;
            }
            try
            {
                var result = await inner.AskModelAsync(invocation, cancellationToken).ConfigureAwait(false);
                lock (owner._ledgerLock)
                {
                    owner._ledger.Finish(
                        id,
                        !string.IsNullOrEmpty(result.Failure) ? "FAILED" : "COMPLETE",
                        result.ProcessExit is { } exit ? JsonValue.Create(exit) : null,
                        result.Tokens);
                }
                return result;
            }
            catch
            {
                lock (owner._ledgerLock) owner._ledger.Finish(id, "FAILED");
                throw;
            }
            finally
            {
                if (!isSupervisor)
                {
                    lock (owner._ledgerLock)
                    {
                        if (owner._activeLeadInvocations.TryGetValue(key, out var activeId) && activeId == id)
                            owner._activeLeadInvocations.Remove(key);
                    }
                }
            }
        }
    }

    // snapshot: async projectId => { refreshResearch(); return snapshot(await opts.readPlan(), projectId); }
    public async Task<OrchestratorStateSnapshot> SnapshotAsync(string? projectId = null, CancellationToken cancellationToken = default)
    {
        var plan = await _options.ReadPlan!(cancellationToken).ConfigureAwait(false);
        return WithTeamState(() =>
        {
            _state.RefreshResearch();
            return EnrichSnapshot(_state.Snapshot(plan, projectId));
        });
    }

    public async Task<OrchestratorStateSnapshot> TickAsync(string? projectId = null, CancellationToken cancellationToken = default)
        => EnrichSnapshot(await _state.TickAsync(projectId, cancellationToken).ConfigureAwait(false));

    public JsonObject AiUsage() => AiUsageView(global::Planwharf.Engine.StepOutcomes.SavedSummary(_dir));

    OrchestratorStateSnapshot EnrichSnapshot(OrchestratorStateSnapshot snapshot)
        => WithTeamState(() => EnrichSnapshotCore(snapshot));

    OrchestratorStateSnapshot EnrichSnapshotCore(OrchestratorStateSnapshot snapshot)
    {
        // A project's data filter does not enter its team scope. Only WithTeam does, as in Node.
        var scope = CurrentProjectId;
        // Where a slow reading spends the time in which everything else waits, for the diary.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        return WithTeam(scope, () =>
        {
            var plansLive = _plansLive;
            var plans = plansLive.OfType<JsonObject>().Select(item => (JsonObject)item.DeepClone()).ToArray();
            var rosterRows = RosterRows();
            var catalogModels = SnapshotModelCatalog();
            var providerDefs = SnapshotProviderDefinitions().OfType<JsonObject>().ToList();
            var planObjs = plansLive.OfType<JsonObject>().ToList();

            var providers = ProviderCatalog.ProviderViews(providerDefs, rosterRows, planObjs, Store);
            foreach (var provider in providers)
            {
                var providerId = Text(provider["id"]);
                var definition = providerDefs.FirstOrDefault(item => Text(item["id"]) == providerId) ?? provider;
                var (policy, source) = ProviderPolicy.GetPolicyAndSource(definition, catalogModels, Store);
                var effective = new JsonObject
                {
                    ["minRemainingPercent"] = policy["minRemainingPercent"]?.DeepClone(),
                    ["warningRemainingPercent"] = policy["warningRemainingPercent"]?.DeepClone(),
                    ["fallbackModelId"] = null,
                    ["alwaysApprove"] = policy["alwaysApprove"]?.DeepClone()
                };
                provider["policy"] = policy;
                provider["policySource"] = source;
                provider["usagePolicy"] = ModelPolicy.UsagePolicy(new JsonObject
                {
                    ["policy"] = effective,
                    ["quotaPoolId"] = provider["quotaPoolId"]?.DeepClone()
                }, plansLive);
            }

            var lead = LeadModel();
            var currentLeadId = lead is not null && Text(lead["id"]) is { Length: > 0 } lid
                ? lid
                : (snapshot.OrchestratorId ?? "");

            var orderCandidates = new JsonArray(rosterRows
                .Where(item =>
                {
                    var id = Text(item["id"]);
                    return (LeadAllowed(id) || (!string.IsNullOrEmpty(currentLeadId) && id == currentLeadId))
                        && OrchestratorTeamModels.CanOrchestrate(WithOrchestratorRole(item));
                })
                .Select(item => (JsonNode)item.DeepClone())
                .ToArray());
            var leadOrder = OrchestratorTeamModels.LeadQuality(orderCandidates)
                .OfType<JsonObject>()
                .Select(item => Text(item["id"]))
                .Where(id => !string.IsNullOrEmpty(id))
                .ToArray();

            var backupCandidates = new JsonArray(rosterRows
                .Where(item =>
                {
                    var id = Text(item["id"]);
                    return (string.IsNullOrEmpty(currentLeadId) || id != currentLeadId)
                        && LeadUsable(item, plansLive)
                        && !CoreIsLowQuota(item);
                })
                .Select(item => (JsonNode)item.DeepClone())
                .ToArray());
            var leadBackups = OrchestratorTeamModels.LeadRanking(backupCandidates, plansLive)
                .OfType<JsonObject>()
                .Select(item => Text(item["id"]))
                .Where(id => !string.IsNullOrEmpty(id))
                .Take(5)
                .ToArray();

            // Models that could lead but are out of quota now: Team says why nobody can take over.
            var leadBackupsAtLimit = rosterRows
                .Where(item =>
                {
                    var id = Text(item["id"]);
                    return !string.IsNullOrEmpty(id) && id != currentLeadId && !leadBackups.Contains(id)
                        && LeadAllowed(id) && LocalModels.MayTakeOver(item) && ModelRoles.RoleEligibility(item)["orchestrator"]
                        && !Truthy(item["creditsNeeded"]) && !Truthy(item["neverUsable"])
                        && (!LeadUsable(item, plansLive) || CoreIsLowQuota(item))
                        && OrchestratorTeamModels.CanOrchestrate(WithOrchestratorRole(WithoutQuota(item)));
                })
                .Select(item => Text(item["id"]))
                .ToArray();

            var teamRead = clock.ElapsedMilliseconds;
            var stepOutcomesSummary = global::Planwharf.Engine.StepOutcomes.SavedSummary(_dir);
            var stepsRead = clock.ElapsedMilliseconds;
            var aiUsage = AiUsageView(stepOutcomesSummary);
            if (clock.ElapsedMilliseconds > 500)
                Diary.Log($"slow team: models {teamRead} ms, past steps {stepsRead - teamRead} ms, AI usage {clock.ElapsedMilliseconds - stepsRead} ms");

            return snapshot with
            {
                Projects = _gettingReady.IsEmpty ? snapshot.Projects : [.. snapshot.Projects.Select(project => project with { GettingReady = GettingReadyView(project.Id) })],
                TeamProjectId = string.IsNullOrEmpty(scope) ? null : scope,
                OwnTeam = TeamFor(scope) is not null,
                Plans = plans,
                Providers = providers,
                StepOutcomes = stepOutcomesSummary,
                AiUsage = aiUsage,
                LeadOrder = leadOrder,
                LeadBackups = leadBackups,
                LeadBackupsAtLimit = leadBackupsAtLimit
            };
        });
    }

    JsonObject AiUsageView(IReadOnlyList<JsonObject> stepOutcomesSummary)
    {
        JsonObject aiUsage;
        if (_ledger is not null)
        {
            Func<JsonNode?, bool>? isAlive = _options.IsProcessAlive is null
                ? null
                : pidNode => pidNode is JsonValue v && (
                    (v.TryGetValue<int>(out var pidInt) && _options.IsProcessAlive(pidInt)) ||
                    (v.TryGetValue<long>(out var pidLong) && pidLong >= int.MinValue && pidLong <= int.MaxValue && _options.IsProcessAlive((int)pidLong)));
            var reconcileSnap = new JsonObject { ["execution"] = Store["execution"]?.DeepClone() };
            var catalog = SnapshotModelCatalog().OfType<JsonObject>().ToList();
            lock (_ledgerLock)
            {
                _ledger.Reconcile(reconcileSnap, isAlive);
                aiUsage = _ledger.View();
                aiUsage["ranking"] = ModelRanking.Build(_ledger.Calls, reconcileSnap["execution"]?["timeline"] as JsonArray, catalog);
            }
        }
        else
        {
            aiUsage = OrchestratorStateSnapshot.DefaultAiUsage();
        }
        if (!aiUsage.ContainsKey("supervisors")) aiUsage["supervisors"] = new JsonArray();
        aiUsage["stepOutcomes"] = new JsonArray(stepOutcomesSummary.Select(item => (JsonNode)item.DeepClone()).ToArray());
        return aiUsage;
    }

    static JsonObject WithOrchestratorRole(JsonObject model)
    {
        var candidate = (JsonObject)model.DeepClone();
        var roles = candidate["roles"] is JsonObject existing ? (JsonObject)existing.DeepClone() : new JsonObject();
        roles["orchestrator"] = true;
        candidate["roles"] = roles;
        return candidate;
    }

    bool LeadAllowed(string id)
    {
        var target = TeamFor() ?? Store;
        return !(target["notLead"] as JsonArray ?? []).Any(item => Text(item) == id);
    }

    // The model as if its quota were fine: a refusal for quota or credits no longer marks it unavailable.
    JsonObject WithoutQuota(JsonObject model)
    {
        var copy = (JsonObject)model.DeepClone();
        if ((Store["refusals"] as JsonObject)?.ContainsKey(Text(model["id"])) == true) copy["available"] = true;
        copy.Remove("lowQuota");
        return copy;
    }

    bool LeadUsable(JsonObject model, JsonArray plansLive)
    {
        var id = Text(model["id"]);
        if (!LeadAllowed(id) || !LocalModels.MayTakeOver(model)) return false;
        if (!ModelRoles.RoleEligibility(model)["orchestrator"]) return false;
        if (!OrchestratorTeamModels.CanOrchestrate(WithOrchestratorRole(model))) return false;
        if (Truthy(ModelPolicy.UsagePolicy(model, plansLive)["blocked"])) return false;
        var pool = Text(model["quotaPoolId"]) is { Length: > 0 } q ? q : Text(model["plan"]);
        if (PlanUsage.PlanExhausted(plansLive, pool)) return false;
        if (DateTimeOffset.TryParse(Text(_now()), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var now))
        {
            var refusal = (Store["refusals"] as JsonObject)?[id];
            if (DateTimeOffset.TryParse(Text(refusal?["until"]), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var until) && until > now)
                return false;
        }
        return true;
    }

    public async Task RefreshRepositoriesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var plan = await _options.ReadPlan!(cancellationToken).ConfigureAwait(false);
        var tasks = LaunchRepositoryRefreshes(plan, null, cancellationToken);
        if (tasks.Count > 0) await Task.WhenAll(tasks).WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    void RefreshRepositoryMetadata(NotebookPlan plan, string? projectId)
        => _ = LaunchRepositoryRefreshes(plan, projectId, CancellationToken.None);

    IReadOnlyList<Task> LaunchRepositoryRefreshes(NotebookPlan plan, string? projectId, CancellationToken cancellationToken)
    {
        var tasks = new List<Task>();
        foreach (var item in (plan.Projects ?? []).Where(p => (string.IsNullOrEmpty(projectId) || p.Id == projectId) && !string.IsNullOrEmpty(p.Github)))
        {
            Task work;
            // Read the state (its gate) before taking the repository lock, never inside it. The tick holds the state
            // gate and then takes this lock; a refresh from the monitor that held this lock and waited for the gate
            // stopped both for ever (the owner's first C# start, 3 December 2026).
            var checkedText = _state.RepositoryCheckedAt(item.Id);
            lock (_repositoryLock)
            {
                // A refresh that already ended, or whose caller cancelled it, is not shared: a new one starts (a slow
                // CI Mac reused a cancelled one and failed the next caller).
                if (_repositoryPending.TryGetValue(item.Id, out var existing) && !existing.IsCompleted
                    && !(_repositoryOwners.TryGetValue(item.Id, out var running) && running.Token.IsCancellationRequested))
                {
                    tasks.Add(existing);
                    continue;
                }
                if (!string.IsNullOrEmpty(checkedText)
                    && DateTimeOffset.TryParse(checkedText, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var checkedAt)
                    && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - checkedAt.ToUnixTimeMilliseconds() < _options.RepositoryPollMs)
                {
                    continue;
                }
                var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                // The tick starts refreshes while it holds the state gate. Without this the refresh would carry the
                // tick's "inside the gate" mark (an AsyncLocal) and later write the row while the tick reads it
                // ("Collection was modified", Linux ARM CI). Started without the tick's context, it waits for the gate.
                var flow = ExecutionContext.SuppressFlow();
                try { work = RefreshOneRepositoryAsync(item, ready.Task, cancellationToken); }
                finally { flow.Undo(); }
                _repositoryPending[item.Id] = work;
                _repositoryOwners[item.Id] = (ready.Task, cancellationToken);
                ready.SetResult();
            }
            tasks.Add(work);
        }
        return tasks;
    }

    async Task RefreshOneRepositoryAsync(NotebookProject item, Task startSignal, CancellationToken cancellationToken)
    {
        await startSignal.ConfigureAwait(false);
        try
        {
            var readRepository = _options.ReadRepository ?? DefaultReadRepositoryAsync;
            var folder = item.Folder ?? "";
            var repository = await readRepository(folder, null, cancellationToken).ConfigureAwait(false);
            if (IsShuttingDown) return;
            var repoJson = OrchestratorState.RepositoryToJson(repository);
            var facts = !string.IsNullOrEmpty(item.Folder) ? Inspect(item.Folder) : null;
            _state.CommitRepositoryRefresh(item.Id, repoJson, facts, persist: true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            if (IsShuttingDown) return;
            var errorRepo = new JsonObject
            {
                ["folder"] = string.IsNullOrEmpty(item.Folder) ? null : item.Folder,
                ["github"] = item.Github,
                ["checkedAt"] = _now(),
                ["error"] = "Repository refresh failed.",
                ["comparison"] = new JsonObject { ["status"] = "unknown", ["ahead"] = null, ["behind"] = null }
            };
            _state.CommitRepositoryRefresh(item.Id, errorRepo, null, persist: false);
        }
        finally
        {
            lock (_repositoryLock)
            {
                if (_repositoryOwners.TryGetValue(item.Id, out var owner) && ReferenceEquals(owner.Signal, startSignal))
                {
                    _repositoryPending.Remove(item.Id);
                    _repositoryOwners.Remove(item.Id);
                }
            }
        }
    }

    public void PrepareForNewTask(string projectId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        var row = EntryRow(projectId);
        var megaTaskId = Text(row["megaTaskId"]);
        if (!string.IsNullOrEmpty(megaTaskId))
        {
            var mega = _bridge.Target(projectId, megaTaskId);
            if (Text(mega["status"]) != "COMPLETE")
            {
                mega["status"] = "CANCELLED";
                _bridge.Event(projectId, "MEGATASK_CANCELLED",
                    $"Superseded {Text(mega["title"])} with a new work request.",
                    new JsonObject { ["megaTaskId"] = mega["id"]?.DeepClone() });
            }
        }
        var checkpointPath = Text(row["checkpoint"]?["path"]);
        if (!string.IsNullOrEmpty(checkpointPath) && File.Exists(checkpointPath))
        {
            var historyDir = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(checkpointPath)!, "history"));
            var safeProjectId = Path.GetFileName(projectId);
            var archive = Path.GetFullPath(Path.Combine(historyDir, $"{safeProjectId}-{Guid.NewGuid():D}.json"));
            if (ProjectWorkspace.Within(historyDir, archive))
            {
                Directory.CreateDirectory(historyDir);
                File.Copy(checkpointPath, archive, overwrite: false);
            }
        }
        var dispatch = row["dispatch"] as JsonArray;
        if (dispatch is not null && dispatch.OfType<JsonObject>().Any(part =>
            Truthy(part["pid"]) || Truthy(part["startedAt"]) || Truthy(part["resultPath"])))
        {
            if (Store["workerHistory"] is not JsonArray history)
            {
                history = new JsonArray();
                Store["workerHistory"] = history;
            }
            var archivedDispatch = new JsonArray();
            foreach (var part in dispatch)
            {
                if (part is JsonObject partObj)
                {
                    var copy = (JsonObject)partObj.DeepClone();
                    copy["alive"] = false;
                    archivedDispatch.Add((JsonNode)copy);
                }
                else
                {
                    archivedDispatch.Add(part?.DeepClone());
                }
            }
            history.Add((JsonNode)new JsonObject
            {
                ["id"] = projectId,
                ["name"] = projectId,
                ["jobTitle"] = row["jobTitle"]?.DeepClone(),
                ["attemptId"] = row["attemptId"]?.DeepClone(),
                ["status"] = "checkpointed",
                ["dispatch"] = archivedDispatch,
                ["workerTail"] = Text(row["workerTail"]),
                ["sessionId"] = Truthy(row["authorizedSessionId"]) ? row["authorizedSessionId"]!.DeepClone() : null
            });
        }
        var active = _options.Attempts?.GetActiveAttempt(new JsonObject { ["projectId"] = projectId }) as JsonObject;
        if (active is not null)
        {
            CoreCloseAttempt(Text(active["id"]), "Superseded by a new chat request; existing execution evidence preserved.");
        }
        row["approved"] = false;
        row["holdApproval"] = true;
        row["authorizedSessionId"] = _sessionId;
        row["resumeRequested"] = false;
        row["checkpoint"] = null;
        row["dispatch"] = new JsonArray();
        row["plan"] = new JsonArray();
        row["tried"] = new JsonArray();
        row["jobId"] = null;
        row["jobFingerprint"] = null;
        row["attemptId"] = null;
        row["modelId"] = null;
        row["workerPid"] = null;
        row["workerAlive"] = false;
        row["workerLog"] = null;
        row["resultPath"] = null;
        row["workerTail"] = "";
        row["status"] = "needs_approval";
        Persist();
    }

    public Task<SetFocusResult> SetFocusAsync(string projectId, CancellationToken cancellationToken = default)
        => _state.SetFocusAsync(projectId, cancellationToken);

    public async Task<ArchiveProjectResult> ArchiveProjectAsync(string projectId, string reason,
        ArchiveProjectOptions? options = null, CancellationToken cancellationToken = default)
    {
        var result = await _state.ArchiveProjectAsync(projectId, reason, options, cancellationToken).ConfigureAwait(false);
        // Only the archived project loses its reply in flight and its ask token.
        if (result.Ok && !string.IsNullOrEmpty(projectId)) CancelAsk(projectId);
        return result;
    }

    public Task<InspectRepositoryResult> InspectRepositoryAsync(string projectId,
        RepositoryInspectOptions? options = null, CancellationToken cancellationToken = default)
        => _state.InspectRepositoryAsync(projectId, options, cancellationToken);

    public Task<PagedActivitySessions> ActivitySessionPageAsync(string projectId, int offset = 0,
        int limit = ActivitySessions.SessionLimit, CancellationToken cancellationToken = default)
        => _state.ActivitySessionPageAsync(projectId, offset, limit, cancellationToken);

    public IReadOnlyList<JsonObject> StepOutcomes()
        => string.IsNullOrEmpty(_dir) ? [] : global::Planwharf.Engine.StepOutcomes.ReadStepOutcomes(_dir);

    public IReadOnlyList<string> DocsFor(string? folder)
        => OrchestratorLeadQuestions.CollectDocs(new OrchestratorLeadQuestions.Facts(Inspect(folder)));

    public JsonObject ExecutionView(string projectId) => _bridge.View(projectId);

    public JsonObject RestoreImported(string projectId, JsonNode? execution)
    {
        _bridge.Restore(projectId, execution as JsonObject ?? new JsonObject());
        return new JsonObject { ["ok"] = true, ["execution"] = _bridge.View(projectId) };
    }

    public void HydrateCheckpoints() => _state.HydrateCheckpoints();

    // The home view: the root passes state views and inspection data, never orchestrator internals.
    public Task<JsonObject> HomeAsync(JsonObject project, JsonObject snapshot, JsonNode? baseline = null)
        => ProjectHome.GetProjectHomeAsync(project, snapshot, baseline, new ProjectHomeOptions
        {
            Now = _now,
            Inspect = folder => Inspect(folder)
        });

    public int? PidFor(JsonObject? attempt)
    {
        var attemptId = Text(attempt?["id"]);
        if (string.IsNullOrEmpty(attemptId)) return null;
        if (Store["projects"] is JsonObject projects)
        {
            foreach (var (_, value) in projects)
            {
                if (value is not JsonObject row || Text(row["attemptId"]) != attemptId) continue;
                var pid = (int?)Num(row["workerPid"]);
                return pid is null or 0 ? null : pid;
            }
        }
        var research = (Store["researches"] as JsonArray ?? []).OfType<JsonObject>()
            .FirstOrDefault(record => Text(record["attemptId"]) == attemptId);
        if (research is null) return null;
        var researchPid = (int?)Num(research["pid"]);
        return researchPid is null or 0 ? null : researchPid;
    }

    // ---------------------------------------------------------------------------------------------
    // Shutdown and the checkpoint taken before an application update.
    // ---------------------------------------------------------------------------------------------

    public async Task<JsonObject> CheckpointForUpdateAsync(CancellationToken cancellationToken = default)
    {
        var previous = IsShuttingDown;
        BeginShutdown();
        BumpAskEpoch();
        _options.AbortAsk?.Invoke(null);
        try
        {
            var plan = await _options.ReadPlan!(cancellationToken).ConfigureAwait(false);
            var failures = new List<string>();
            foreach (var item in plan.Projects ?? [])
            {
                foreach (var job in (item.Tasks ?? []).Where(task => task.Status == "running"))
                {
                    var row = EntryRow(item.Id);
                    row["approved"] = false; row["holdApproval"] = true; row["resumeRequested"] = false;
                    try
                    {
                        var mega = job.ExecutionVersion == 2 ? _bridge.Find(item.Id, job.Id) : null;
                        if (mega is not null) _bridge.CheckpointForUpdate(CoreItemJson(item), CoreTaskJson(job), Text(mega["id"]));
                        else
                        {
                            foreach (var pid in CoreCollectPids(row))
                            {
                                var stopped = _options.KillWorker?.Invoke(pid);
                                if (_options.IsProcessAlive?.Invoke(pid) == true || (stopped != true && _options.IsProcessAlive is null))
                                    throw new InvalidOperationException(WorkerNotStopped + pid.ToString(CultureInfo.InvariantCulture));
                            }
                            CoreApplyCheckpoint(item, job, row["facts"] as JsonObject, "application update");
                        }
                    }
                    catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException)
                    {
                        failures.Add(item.Id + "/" + job.Id + ": " + error.Message);
                    }
                }
            }
            foreach (var record in (Store["researches"] as JsonArray ?? []).OfType<JsonObject>()
                .Where(row => Text(row["status"]) is "watching" or "needs_approval").ToList())
            {
                try
                {
                    if ((int?)Num(record["executionVersion"]) == 2)
                    {
                        _bridge.CheckpointForUpdate(ResearchItemJson(record),
                            record["job"]?.DeepClone() as JsonObject ?? new JsonObject(), Text(record["megaTaskId"]));
                    }
                    else
                    {
                        var pid = (int?)Num(record["pid"]) ?? 0;
                        if (Truthy(record["alive"]) && (_options.KillWorker?.Invoke(pid) != true || _options.IsProcessAlive?.Invoke(pid) == true))
                            throw new InvalidOperationException(ResearchNotStopped + pid.ToString(CultureInfo.InvariantCulture));
                        record["alive"] = false;
                        CoreFinishResearch(record, "checkpointed", "Application update; research evidence preserved.");
                    }
                }
                catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException)
                {
                    failures.Add(Text(record["id"]) + ": " + error.Message);
                }
            }
            Persist();
            if (failures.Count > 0) throw new InvalidOperationException(CheckpointFailed + string.Join("; ", failures));
            return new JsonObject { ["ok"] = true };
        }
        finally { EndShutdown(previous); }
    }

    // Internal engine errors, worded exactly as the JavaScript throws them. They are collected into the
    // aggregate reason, never shown as a label, so they are not presentation resources.
    const string WorkerNotStopped = "Worker process could not be stopped: ";
    const string ResearchNotStopped = "Research worker could not be stopped: ";
    const string CheckpointFailed = "Checkpoint failed: ";

    static JsonObject ResearchItemJson(JsonObject record) => new()
    {
        ["project"] = new JsonObject
        {
            ["id"] = Text(record["projectId"]),
            ["name"] = Text(record["projectName"]),
            ["folder"] = record["sourceFolder"]?.DeepClone()
        }
    };

    public async Task ShutdownAsync(CancellationToken cancellationToken = default)
    {
        BeginShutdown();
        BumpAskEpoch();
        _options.AbortAsk?.Invoke(null);
        _options.AbortSupervisor?.Invoke();
        _state.RefreshResearch();
        foreach (var record in (Store["researches"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(item => Text(item["status"]) == "watching").ToList())
        {
            if ((int?)Num(record["executionVersion"]) == 2)
            {
                _bridge.Stop(ResearchItemJson(record),
                    record["job"]?.DeepClone() as JsonObject ?? new JsonObject(), Text(record["megaTaskId"]));
                continue;
            }
            var stopped = !Truthy(record["alive"])
                || (_options.KillWorker is not null && _options.KillWorker((int?)Num(record["pid"]) ?? 0));
            if (stopped)
            {
                record["alive"] = false;
                CoreFinishResearch(record, "checkpointed", "Notebook shutdown; research evidence preserved.");
            }
            else record["reason"] = "Notebook shutdown could not stop the research process; inspect its PID before resuming.";
        }
        var watching = (Store["projects"] as JsonObject ?? [])
            .Where(pair => Text((pair.Value as JsonObject)?["status"]) == "watching").ToList();
        if (watching.Count == 0) { Persist(); return; }
        NotebookPlan plan;
        try { plan = await _options.ReadPlan!(cancellationToken).ConfigureAwait(false); }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // Preserve the last known job even when the notebook becomes unreadable during shutdown.
            plan = new NotebookPlan([.. watching.Select(pair =>
            {
                var row = (JsonObject)pair.Value!;
                return new NotebookProject(pair.Key, pair.Key, Tasks: [new NotebookTask(
                    Text(row["jobId"]), Text(row["jobTitle"]), Text(row["jobDetail"]),
                    "running", Text(row["jobRevisionId"]))]);
            })]);
        }
        foreach (var item in plan.Projects ?? [])
        {
            var row = EntryRow(item.Id);
            var job = (item.Tasks ?? []).FirstOrDefault(task => task.Status == "running");
            if (job is null || Text(row["status"]) != "watching") continue;
            if (job.ExecutionVersion == 2) _bridge.Stop(CoreItemJson(item), CoreTaskJson(job), Text(row["megaTaskId"]));
            else CoreApplyCheckpoint(item, job, row["facts"] as JsonObject, "shutdown");
        }
        Persist();
    }

    // ---------------------------------------------------------------------------------------------
    // Checkpoint files and the notebook shapes the bridge takes. The work lifecycle part owns the
    // public approve/stop/resume surface; these are the core's own, used only by ShutdownAsync and
    // CheckpointForUpdateAsync, and are part of the contract so no part writes them a second time.
    // ---------------------------------------------------------------------------------------------

    public static JsonObject CoreItemJson(NotebookProject item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Raw is JsonObject raw) return (JsonObject)raw.DeepClone();
        return new JsonObject
        {
            ["project"] = new JsonObject { ["id"] = item.Id, ["name"] = item.Name, ["folder"] = item.Folder, ["github"] = item.Github },
            ["revisions"] = new JsonArray(),
            ["tasks"] = new JsonArray((item.Tasks ?? []).Select(task => (JsonNode?)CoreTaskJson(task)).ToArray())
        };
    }

    public static JsonObject CoreTaskJson(NotebookTask task)
    {
        ArgumentNullException.ThrowIfNull(task);
        var raw = task.Raw is JsonObject source ? (JsonObject)source.DeepClone() : new JsonObject();
        raw["id"] = task.Id; raw["title"] = task.Title; raw["detail"] = task.Detail;
        raw["status"] = task.Status; raw["executionVersion"] = task.ExecutionVersion;
        if (!raw.ContainsKey("revision_id")) raw["revision_id"] = task.RevisionId;
        if (!raw.ContainsKey("deadlineAt")) raw["deadlineAt"] = task.DeadlineAt;
        return raw;
    }

    public IReadOnlyList<int> CoreCollectPids(JsonObject row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var parts = (row["dispatch"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        var pids = parts.Where(part => !Truthy(part["stoppedByUser"]))
            .Select(part => (int?)Num(part["pid"])).Where(pid => pid is not null).Select(pid => pid!.Value).ToList();
        var workerPid = (int?)Num(row["workerPid"]) ?? 0;
        var stoppedPid = parts.Any(part => Truthy(part["stoppedByUser"]) && (int?)Num(part["pid"]) == workerPid);
        if (workerPid != 0 && !stoppedPid && !pids.Contains(workerPid)) pids.Add(workerPid);
        return pids;
    }

    void CoreKillDispatch(JsonObject row)
    {
        foreach (var pid in CoreCollectPids(row))
        {
            try { _options.KillWorker?.Invoke(pid); }
            catch (InvalidOperationException) { /* the checkpoint is written anyway */ }
        }
        foreach (var part in (row["dispatch"] as JsonArray ?? []).OfType<JsonObject>())
        {
            part["pid"] = null;
            part["alive"] = false;
        }
        row["workerPid"] = null;
        row["workerAlive"] = false;
    }

    public void CoreFinishResearch(JsonObject record, string status, string? reason)
    {
        ArgumentNullException.ThrowIfNull(record);
        record["status"] = status;
        record["reason"] = reason ?? "";
        record["updatedAt"] = _now();
        var attemptId = Text(record["attemptId"]);
        if (!string.IsNullOrEmpty(attemptId)) CoreCloseAttempt(attemptId, reason ?? status);
    }

    void CoreCloseAttempt(string attemptId, string reason)
    {
        var input = new JsonObject { ["attemptId"] = attemptId, ["reason"] = reason };
        try
        {
            if (_options.AttemptAdapter is not null) _options.AttemptAdapter.CloseAttempt(input);
            else _options.Attempts?.CloseAttempt(input);
        }
        catch (InvalidOperationException) { /* the checkpoint keeps the evidence */ }
    }

    JsonObject CoreWriteCheckpoint(NotebookProject item, NotebookTask? job, JsonObject? facts, string? reason)
    {
        var id = item.Id;
        var row = EntryRow(id);
        var why = string.IsNullOrEmpty(reason) ? "deadline" : reason;
        CoreKillDispatch(row);
        var payload = new JsonObject
        {
            ["at"] = _now(),
            ["projectId"] = id,
            ["jobId"] = job?.Id,
            ["jobFingerprint"] = job is null ? null : OrchestratorState.JobFingerprint(job),
            ["jobTitle"] = job?.Title,
            ["detail"] = job?.Detail,
            ["facts"] = (facts ?? row["facts"] as JsonObject)?.DeepClone(),
            ["plan"] = row["plan"]?.DeepClone() ?? new JsonArray(),
            ["dispatch"] = row["dispatch"]?.DeepClone() ?? new JsonArray(),
            ["reason"] = why,
            ["deadlineAt"] = job?.DeadlineAt
        };
        string? file = null;
        if (!string.IsNullOrEmpty(_dir))
        {
            file = Path.Combine(_dir, "checkpoints", id + ".json");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temporary = file + "." + Guid.NewGuid().ToString() + ".tmp";
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                var options = new System.Text.Json.JsonSerializerOptions(OrchestratorState.JsonSerializationOptions) { WriteIndented = true };
                var bytes = System.Text.Encoding.UTF8.GetBytes(payload.ToJsonString(options) + "\n");
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
            AtomicRename.RenameWithRetry(temporary, file);
        }
        var saved = (JsonObject)payload.DeepClone();
        saved["path"] = file;
        row["checkpoint"] = saved;
        var live = CoreLiveAttempt(id, job);
        if (live is not null) CoreCloseAttempt(Text(live["id"]), why);
        row["attemptId"] = null;
        row["modelId"] = null;
        row["approved"] = false;
        row["resumeRequested"] = false;
        row["watchingSince"] = null;
        var talk = OrchestratorOrderParsing.CheckpointTalk(why);
        row["workerActivity"] = talk.Activity;
        Note(id, talk.Note);
        return saved;
    }

    JsonObject? CoreLiveAttempt(string projectId, NotebookTask? job)
    {
        if (_options.Attempts is null) return null;
        return _options.Attempts.GetActiveAttempt(new JsonObject { ["projectId"] = projectId, ["taskId"] = job?.Id }) as JsonObject
            ?? _options.Attempts.GetActiveAttempt(new JsonObject { ["projectId"] = projectId }) as JsonObject;
    }

    public JsonObject? CoreApplyCheckpoint(NotebookProject item, NotebookTask? job, JsonObject? facts, string? reason)
    {
        ArgumentNullException.ThrowIfNull(item);
        var row = EntryRow(item.Id);
        CoreWriteCheckpoint(item, job, facts, reason);
        return CorePaintCheckpoint(row, item.Name, job?.Title);
    }

    public JsonObject? CorePaintCheckpoint(JsonObject row, string? name, string? title)
    {
        ArgumentNullException.ThrowIfNull(row);
        var checkpoint = row["checkpoint"] as JsonObject;
        var talk = OrchestratorOrderParsing.CheckpointTalk(Text(checkpoint?["reason"]));
        var jobTitle = !string.IsNullOrEmpty(title) ? title
            : Text(checkpoint?["jobTitle"]) is { Length: > 0 } saved ? saved
            : Text(row["jobTitle"]) is { Length: > 0 } current ? current : "job";
        row["status"] = "checkpointed";
        row["doing"] = talk.FormatDoing(string.IsNullOrEmpty(name) ? "project" : name, jobTitle);
        row["waitingFor"] = "Resume from checkpoint";
        row["next"] = "Press Resume to continue from the checkpoint.";
        row["orchestratorDoing"] = talk.Orch;
        row["workerAlive"] = false;
        row["workerActivity"] = talk.Activity;
        row["workerLabel"] = null;
        row["watchingSince"] = null;
        return checkpoint;
    }
}
