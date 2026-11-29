# Job 53: engine interface and switch

## One boundary, two sides

Keep `PlanwharfApi` as the screen-facing facade. Its public named helpers continue to build exactly the same paths and bodies; direct callers of `GetAsync` and `PostAsync` still work. Move its HTTP transport behind `IEngineConnection`. This HTTP-shaped seam covers paths composed outside the facade without duplicating dozens of screen-specific methods. It is an in-process request contract, not an HTTP server on the C# side. Keep query strings, JSON shapes, status codes, and raw export text; a status is needed for the resume confirmation. The Node side must preserve all existing screen behavior.

| File under `native/Planwharf.Native/Core/` | Responsibility |
|---|---|
| `IEngineConnection.cs` | Request and lifetime contract; `EngineReply` carries HTTP-equivalent status and unmodified response text. |
| `NodeEngineConnection.cs` | Own `ServerHost` and its HTTP client; retain startup, environment, address discovery, logging and quit behavior. |
| `CSharpEngineConnection.cs` | Own the in-process orchestrator, file services, queue and timer; dispatch directly to C# handlers. No listening port or Node child. |
| `PlanwharfApi.cs` | Keep all existing named helpers and their behavior; use the connection for transport. |
| `EngineFactory.cs` | Resolve the data folder and create the selected connection once at startup. |

```csharp
public sealed record EngineReply(int StatusCode, string Body);
public interface IEngineConnection : IAsyncDisposable
{
    Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default);
    Task<EngineReply> SendAsync(string method, string path, string? jsonBody,
                                CancellationToken ct = default);
}
public sealed class NodeEngineConnection : IEngineConnection
{
    public NodeEngineConnection(string dataFolder);
    public Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default);
    public Task<EngineReply> SendAsync(string method, string path, string? jsonBody, CancellationToken ct = default);
    public ValueTask DisposeAsync();
}
public sealed class CSharpEngineConnection : IEngineConnection
{
    public CSharpEngineConnection(string dataFolder);
    public Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default);
    public Task<EngineReply> SendAsync(string method, string path, string? jsonBody, CancellationToken ct = default);
    public ValueTask DisposeAsync();
}
```

`SendAsync` covers `GetAsync`, `PostAsync`, `ResumeOrAskAsync` and `ExportProjectAsync`, including every other public helper composed from them. Keep the 15-minute HTTP request timeout, exact `application/json` content type without charset, GET error behavior, POST error/reason fallback, empty replies, and the 409 `requiresConfirmation` exception to throwing. Keep export as raw text. Keep the existing facade's serialization and project-import validation. A caller cancellation cancels its wait; it must not silently roll back a mutation already committed. A deadline and cancellation use linked tokens and distinguish timeout from caller cancellation. Do not return a timeout while a mutation may continue untracked: drain or reconcile it before allowing a switch. In-process errors must be mapped to the same status and body before the facade applies the same error handling.

The Node connection starts `ServerHost.StartAsync` and sends through its discovered address. It retains `PLANWHARF_PLAN`, desktop flags, starter notebook, bundled-or-installed Node, stdout address discovery, `native.log`, and existing behavior when the launcher finds an already running Node. The C# connection constructs `Orchestrator.Create(OrchestratorOptions)` with the same plan and attempts paths and real adapters for workers, accounts, models, files, timers and operating-system actions; existing engine methods alone do not implement all routes. Its dispatcher must implement each app-used route and the server's validation, body limits, status and side effects. It calls the methods directly, for example `SnapshotAsync` for a read-only snapshot and `TickAsync` for the ordinary snapshot, rather than serializing through a socket.

Match `server.cjs`'s FIFO single-writer transaction: serialize the same mutations, timer work and callbacks, make nested transactions reentrant, and recover the queue after errors. Do not put every read or long git operation inside it: use the same boundaries as the server, including release-and-recheck patterns. Shutdown stops new requests and timer callbacks, resolves or cancels in-flight calls as the server does, drains the queue, calls `ShutdownAsync`, and only then releases ownership. A timeout cannot be implemented by abandoning a still-running write and opening a second engine.

## Choice and startup

In `App.OnFrameworkInitializationCompleted`, after `Prefs.Load`, one `EngineFactory` resolves the folder via `ServerHost.ResolveDataFolder`, creates the selected connection and starts it before passing a `PlanwharfApi` built from it to `MainWindow.Connect`. Dispose that single connection on shutdown, including the existing process-exit path. A test constructs either connection with its own temporary data folder and injected fake providers, clock, processes and network; it must not use the owner's notebook. The choice takes effect only on a full app restart, not a window restyle. After each engine change, restart Planwharf, confirm the active engine, and verify saved work before continuing or resuming. There is no fallback to Node if C# fails: show the error and keep the selected preference, so a failed test is visible and the owner can choose Node on the next start.

Place the choice inside the existing closed-by-default **Advanced settings** section. Proposed exact labels:

| English | Italian |
|---|---|
| Engine | Motore |
| Node (default) | Node (predefinito) |
| C# (test) | C# (in prova) |
| C# is being tested. Some things may not work as expected. | C# è in fase di prova. Alcune funzioni potrebbero non funzionare come previsto. |
| Restart Planwharf to use this choice. | Riavvia Planwharf per usare questa scelta. |

The current app explicitly ignores a saved language and is English-only; Italian strings above are the specified translations for a future language-enabled screen, not a claim that a language switch exists today. Display the plain warning when C# is selected or active. Show the active engine separately when the saved next-start choice differs.

Store `engine` as `node` or `csharp` in `Prefs`' `native-window.json`, because it selects the local app implementation before the engine opens the notebook; it is not notebook content. Extend `Prefs.Load` and `Save` to preserve existing preferences and default missing, invalid or unreadable values to `node`. Save using its temporary-file replace; unlike today's silent preference failure, report failure and do not announce a saved choice or restart until persistence succeeds. An explicit restart action closes the app cleanly and starts it again; if relaunch fails, keep the saved choice and tell the owner to open Planwharf again.

## One notebook and one owner

Both sides use the same resolved path: an explicit test folder first, then `PLANWHARF_DATA`, otherwise `%APPDATA%\Planwharf\data` on Windows, `~/Library/Application Support/Planwharf/data` on macOS, and the application-data directory (normally `~/.config/Planwharf/data`) on Linux. The existing resolver's Linux fallback is `~/.config` if application data is empty. Do not copy or migrate a notebook merely to switch.

| Shared data | Meaning on both sides |
|---|---|
| `plan.json` and `plan.json.settings.json` | Notebook, projects, chat and work; projects root and keep-work-plan settings. Preserve unknown fields and version/conflict rules. |
| `.attempts-plan/` | Attempts, execution state, results, checkpoints, history, logs and worktrees, with the same names and meanings; keep historical raw evidence intact. |
| `.attempts-plan/accounts.json`, `accounts/`, `provider-connections.json`, `provider-model-catalogs.json` | Account references and folders, provider connections and model cache; preserve their existing formats and credential handling. |
| `native.log` and other existing logs; project folders and worktrees referenced by the notebook | Append or retain the same evidence and reference the same files; project folders can be outside the data folder. |

Use the existing `server.cjs` write protocol for plan and settings: uniquely named sibling temporary file created exclusively, complete UTF-8 JSON plus newline, flush and close, then replace; serialize replacements for each target and retry `EPERM`, `EBUSY` and `EACCES` up to 20 times with the existing delays. The existing Node code falls back to copying over the destination after retries, which is **not atomic**. Preserve that behavior for parity while recording this limitation; the design cannot claim the fallback is atomic or safely change Node in this sheet. Other files keep their own existing formats and write protocols. No engine may read or write the notebook as its owner until it has acquired ownership.

Use the existing `.attempts-plan/app-instance.json` protocol, not a second independent lock: exclusive create, a unique owner ID, current PID and resolved plan path, and release only if the owner ID still matches. A C# owner holds it for its full lifetime without a URL. Existing Node sees a live owner without a URL and times out rather than opening the data; C# must likewise refuse an existing live owner, including a Node owner with a URL. Follow the existing unchanged-lock check for recovery of dead or malformed owners, preserving invalid evidence, and fail closed when identity or liveness is uncertain. An already running Node is still reused for ordinary Node startup as today; C# startup must not attach to it or terminate someone else's instance. Show: “Planwharf is already using this data. Close the other Planwharf and try again.”

On switching from Node, finish the clean shutdown and wait for the actual owner to exit and its matching lock to disappear before the restart can acquire it. `ServerHost.DisposeAsync` currently can attach to an existing owner and does not wait for that owner's process; a quit reply or launcher exit alone is not proof. Track and verify the lock's owner PID and owner ID, wait for that owner to exit and ownership to be released, and fail closed on timeout, changed ownership, or uncertain identity. Never delete a live lock or kill an unrelated process. If shutdown fails, do not start C# against that folder; show the owner the above message. Restarting C# to Node likewise drains and releases ownership before the new launcher opens it.

## Switching while work is active

Owner-visible restart sequence, which rounds 2 and 9 of the owner test follow. The shutdown and lock steps below happen during that restart. They are not a live engine swap in the open window.

While work or a reply is running, refuse the change. Do not restart, and do not change the active engine.
After Stop has saved the work, choosing an engine saves the next start only. It does not change the engine that is running.
After each engine change, restart Planwharf, confirm the active engine, and verify saved work before continuing or resuming.
Resume is not automatic. The owner presses Resume only after that check.
A confirm-stop-and-switch while work is running is not this rule. Cancel it. The active engine stays unchanged. Do not restart.

Refuse the change while any project has running work, research, a spawned worker or other active background work, or while a chat request is in flight. Show: “Work or a reply is still running. Stop the work or wait for the reply, then change the engine.” Do not automatically stop, kill, transfer or resume anything. A worker remains with its original engine until the owner uses the normal Stop action and it has actually exited; a pending question remains recorded and unanswered for the other engine; an in-flight chat completes or is cancelled through the existing chat action before a switch. Recheck all projects and processes immediately before saving the choice and quiesce new dispatch, timers and incoming requests through shutdown, so a stale screen snapshot cannot start work during the transition. If the check or shutdown is uncertain, refuse the switch. This avoids pretending that two implementations can adopt a live worker or an unfinished reply.

Stopped work is not automatically resumed. After each engine change, restart Planwharf, confirm the active engine, and verify saved work before continuing or resuming. The owner may use the existing Resume action only after that check, including the existing confirmation if files or plan changed. Safe resume requires a durably saved stopped checkpoint and complete notebook and attempt records, no old worker still running or able to write, all queued writes finished, matching project and worktree identities and accessible files, and the existing plan/version and file-change checks passing or the owner explicitly confirming changes where the normal flow permits. An unanswered question and its identity, context and answer state must survive intact; never invent an answer. If any prerequisite is missing, keep work stopped and explain the failure.

## Comparison

For each screen, run its real ordered calls and payloads against Node and C# in separately created equivalent isolated notebooks, with deterministic fake clock, IDs, providers, worker and network adapters. Compare status, exact response text or JSON structure and values, errors, visible messages, ordering, side effects, saved files and subsequent reads, including raw export, empty bodies, 409 resume confirmation, invalid inputs and busy/update behavior. Exercise startup, polling, queue ordering, concurrent requests, cancellation, timeouts, shutdown and switch in both directions. Include failed writes, stale and live ownership, a discovered Node owner, pending questions, chat, worker exit and interrupted restart. Run without touching personal projects or real providers.

Normalize only fields known to be nondeterministic: substitute a fixed clock or compare corresponding timestamps with a consistent mapping; map ephemeral ports, temporary root paths and generated IDs consistently across responses, references and files. Normalize separators only where the platform requires it, never erase meaningful path differences. Compare IDs for uniqueness and referential integrity before mapping. Do not normalize messages, statuses, ordering, error reasons, persisted content, missing fields, or side effects. Allowed differences are only the selected engine label, the test warning and transport-specific address or process diagnostics that no screen contract consumes. Any other difference is a parity failure or an explicitly documented, approved exception.
