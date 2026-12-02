# Job 54 part 3 handover

Job 54 (parts 1, 2, and 3 of [sheet 53](53-phase7-csharp-option.md)) is complete in this tree on
`planwharf/on-a-new-port-54-csharp-option-branch-fr` (from `origin/main` `5bcdb08`, intended review
branch `port/54-csharp-option`) and marked **Done, waiting for review** in `docs/NEXT-WORK.md` and
`docs/BUILT-WITH-PLANWHARF.md`. Nothing has been pushed or merged; platform GitHub Actions CI and
cross-platform Native AOT publish run after the owner pushes (`git push -u origin HEAD`). Parts 1 and 2
remain documented in [`54-part1-handover.md`](54-part1-handover.md) and
[`54-part2-handover.md`](54-part2-handover.md).

## Selected IEngineConnection design

`PlanwharfApi` remains the screen-facing facade; its named helpers preserve their routes, bodies,
serialization, and error handling (`ResumeOrAskAsync` returns the parsed 409 `requiresConfirmation`
body with `diff.changes`, and `ExportProjectAsync` returns raw text without JSON parsing). All
transport sits behind `IEngineConnection` in `native/Planwharf.Native/Core/IEngineConnection.cs`:

- `EngineReply(int StatusCode, string Body)` preserves HTTP-equivalent status and unmodified body text.
- `IEngineConnection : IAsyncDisposable` defines `StartAsync(string version, TimeSpan timeout, CancellationToken ct = default)`,
  `SendAsync(string method, string path, string? jsonBody, CancellationToken ct = default)`, and `DisposeAsync()`.
- `EngineRequest(string Method, string Path, string? JsonBody)` and `IEngineServices` back in-process dispatch.
- `EngineFactory.Create` resolves the data folder via `ServerHost.ResolveDataFolder` and creates either
  `NodeEngineConnection` or `CSharpEngineConnection` (`App.cs` registers the C# factory before `Create`).
  Startup failures throw without silently falling back to Node.

## Node and C# startup and shutdown behavior

- **Node (`NodeEngineConnection.cs` / `ServerHost.cs`):** Wraps `ServerHost` unchanged: discovers bundled
  or `PATH` Node, starts `planwharf.cjs` with `PLANWHARF_PLAN`, desktop flags, starter notebook fallback,
  stdout address discovery, and `native.log`, and keeps the `HttpClient` 15-minute request timeout and
  `application/json` content type. `DisposeAsync` calls `ServerHost.DisposeAsync` (posting `/api/app/quit`
  and stopping the owned Node process) **before** disposing `HttpClient`, keeping accepted HTTP writes
  connected while Node drains shutdown.
- **C# (`CSharpEngineConnection.cs`):** Starts no listening port and no Node child. `StartAsync` resolves
  `DataFolder`, `PlanFile` (`plan.json`), and `AttemptsFolder` (`.attempts-plan`), copies
  `fixtures/starter-notebook.json` only when `plan.json` is absent, and acquires
  `.attempts-plan/app-instance.json` via exclusive create (`pid`, `ownerId`, `planFile`, no URL). Live
  owners (including a Node owner with a URL) are refused with
  `Planwharf is already using this data. Close the other Planwharf and try again.`; dead or stale
  malformed locks are removed only when bytes remain unchanged (keeping malformed evidence as
  `app-instance.json.invalid-<guid>`). It builds `Orchestrator` with real adapters, `ProviderModels`,
  `PhoneNotifier`, and a four-second `PeriodicTimer` monitor.
- **Queue and shutdown:** `InWriteQueueAsync` serializes notebook writes FIFO with re-entrant nesting
  and error recovery; long reads and git commit/push stay outside the writer. Caller cancellation cancels
  waiting without abandoning an already-started mutation. `DisposeAsync` stops new requests/callbacks and
  the monitor timer, awaits any active monitor tick, drains the write queue, calls
  `Orchestrator.ShutdownAsync`, and deletes `app-instance.json` only if `ownerId` still matches. Any
  timeout or uncertain state fails closed and leaves the lock in place.

## Prefs setting and restart rule

- `Prefs` (`native/Planwharf.Native/Prefs.cs`) stores `engine` as `node` or `csharp` in
  `native-window.json`, preserving `theme`, `ink`, `accent`, `alerts`, and unknown fields. Missing,
  invalid, or unreadable values default to `node`. Failed saves return `false` without updating in-memory
  `Prefs.Engine` or announcing a save.
- `MainWindow.Settings.cs` and `EngineChoice.cs` render the choice in closed-by-default **Advanced settings**
  using the exact sheet labels: `Engine: Node (default) / C# (test)`, `Engine`, `Node (default)`,
  `C# (test)`, `C# is being tested. Some things may not work as expected.`, and
  `Restart Planwharf to use this choice.`, plus `Running now: {0}` and `Next start: {0}` when saved and
  active differ.
- `App.cs` reads `Prefs.Engine` once after `Prefs.Load` before creating `PlanwharfApi` and sets
  `App.ActiveEngine`. Choosing an engine only saves the next-start choice and does not restyle or
  reconnect the open window; after each engine change, the owner restarts Planwharf, confirms the active
  engine, and verifies saved work before continuing or pressing Resume.

## Shared data folder and active-work switch evidence

- Both sides use the same `ServerHost.ResolveDataFolder` precedence (explicit folder -> `PLANWHARF_DATA` ->
  OS app-data default) and share `plan.json`, `plan.json.settings.json`, `.attempts-plan/` (attempts,
  execution state, results, checkpoints, history, logs, worktrees), `accounts.json`,
  `provider-connections.json`, `provider-model-catalogs.json`, `native.log`, and project folders/worktrees
  with no copy or migration.
- `EngineChoice.CanChange` / `IsWorkOrReplyRunning` refuses an engine switch while any project has live
  work (`ChatMode.WorkInFlight`), live/watching/needs-approval research or live research PID, `modelsChecking`,
  an in-flight chat reply, or other background work (or a non-object malformed snapshot), showing:
  `Work or a reply is still running. Stop the work or wait for the reply, then change the engine.`
  `MainWindow.Settings.cs` rechecks a fresh snapshot immediately before saving.
- `SwitchComparisonTests.Shared_data_survives_both_directions_and_only_explicit_resume_starts_work`
  exercises both `node -> csharp -> node` and `csharp -> node -> csharp` over shared data: notes, chat
  history, settings, `plan.json`, `plan.json.settings.json`, and historical raw log/result bytes remain
  intact across switches; active running work refuses the switch; restarting never auto-dispatches or
  auto-resumes; only explicit Stop followed by restart and explicit Resume continues from the checkpoint.

## Route and app-call mappings changed

Part 3 removed all remaining `501` placeholders across `EngineRoutes*.cs` and fixed parity mismatches
discovered during Node-vs-C# comparison:

- **Repository commit/push (`EngineRoutes.Repository.cs`):** `POST /api/repository/commit` validates
  project/message/push, blocks while `watching`, refuses non-branch/HEAD and `main`/default branch
  pushes, runs `git add -A` / `git commit` / `git push -u origin HEAD` outside the notebook write queue,
  applies `PushEmail` GH007 noreply repair, opens or reuses a PR via `gh`, and records it with
  `Orchestrator.RememberPullRequest`.
- **Pull requests (`EngineRoutes.PullRequests.cs`, `PrPanel.cs`, `Orchestrator.PullRequests.cs`):**
  `GET /api/prs` -> `PrPanel.PullRequestPanelAsync` (full port of `engine/pr-panel.cjs`, 60 pure parity
  cases in `pr-panel.json`); `POST /api/prs/fix` -> `Orchestrator.FixPullRequestAsync`;
  `POST /api/prs/fix/stop` -> `Orchestrator.StopPullRequestFix` (existing `POST /api/prs/resolve` stays
  mapped in `EngineRoutes.Team.cs`).
- **App, OS open, updates, redirects, static assets (`EngineRoutes.App.cs`):** `POST /api/open`,
  `POST /api/skills/open`, `GET /api/app`, `POST /api/app/heartbeat`, `POST /api/app/quit` (409 when no
  quit callback), `POST /api/planwharf/window`, `POST /api/orchestrator/window`, `GET /api/app/updates`,
  `POST /api/app/updates/check`, `POST /api/app/updates/install`, `GET /`, `GET /advanced`,
  `GET /index.html`, `GET /orchestrator.html`, `GET /chat.css`, `GET /chat-ui.js`,
  `GET /work-summary.js`, `GET /icon.svg`, and `GET /ship.svg`.
- **Team & snapshot/work-plan parity (`EngineRoutes.Team.cs`, `EngineRoutes.cs`, `EngineRoutes.Projects.cs`,
  `PlanFile.cs`, `ProjectExport.cs`, `ProviderModels.cs`, `Execution.cs`, `Orchestrator*.cs`):** Added
  `POST /api/models/policy`, `POST /api/models/roles/bulk`, `POST /api/models/gold`, and
  `POST /api/orchestrator/model`; fixed export `settings` from live roster, real repository reader and
  ordered metadata, team-vs-project scoping, chat reply snapshots, work/checkpoint/activity/result
  projections, `approvedBy` retention, lead-switch events, Supervisor observation/key parity, ordered tool
  flags, work-plan writer wiring and byte-for-byte `.planwharf/plan.md` formatting, and UTF-8 BOM-free
  `provider-model-catalogs.json` writes.

## Screen comparison and normalization rules

- **Suite (`native/Planwharf.Native.Tests/`):** `ComparisonFixture.cs`, `EngineComparisonTests.cs`,
  `EngineComparisonTests.Screens.cs`, `EngineComparisonTests.Work.cs`, `EngineComparisonTests.Recovery.cs`,
  `EngineComparisonTests.Integrity.cs`, and `SwitchComparisonTests.cs` (21 test cases total) run real
  `NodeEngineConnection` and `CSharpEngineConnection` instances on separate isolated temporary notebooks
  and git repos.
- **Coverage:** Startup and `.attempts-plan/app-instance.json` contention/release; Settings, browser,
  skills, and app/updates; Team, catalog, accounts, connections, quota limits, auto-switch, and exact
  provider percentages (`0`, `49`, `50`, `100`); Projects create/place/focus/notes/home/export/start-over/
  remove/import; Chat replies, Talk/Plan/saving/approval modes, autonomy, decisions, reset; 409 changed
  Living Plan resume through both transport and `PlanwharfApi.ResumeOrAskAsync`, `add-to-work`, `crew`,
  `stop`, `approve` (including byte-for-byte work-plan parity); Progress/Usage/repository commit/PRs/phone
  with `synthetic-token` redaction; 32+ invalid-input 4xx routes preserving status, message, and
  unchanged notebook; FIFO write ordering, failed-write disk integrity & recovery, caller cancellation vs
  shutdown queue draining; and bidirectional `SwitchComparisonTests`.
- **Normalization (`SideNormalizer` + `CheckIdentities`):** Before any normalization, `CheckIdentities`
  verifies uniqueness of row IDs and referential integrity across `megaTasks`, `subTasks`, `dependencies`,
  and `results`. `SideNormalizer` normalizes **only**: temporary root paths -> `<ROOT>`, tracked ephemeral
  server ports -> `<PORT>`, positive `pid` values -> `<PID>`, ISO/date timestamps -> `<TS>`, duration
  fields (`ms`, `durationMs`, `elapsedMs`, `medianMergeMs`) -> `<DURATION>`, generated UUID and prefixed
  IDs (`task-`, `chat-`, `MT-`, `EV-`, `S-`, `D-`, `R-`, `ask-`, `attempt-`, `worktree-`, `wt-`,
  `decision-`, `research-`, `chk-`, `cp-`, `acc-`) -> deterministic ordered placeholders, tracked derived
  plan versions / short commit hashes, and `synthetic-token` -> `<REDACTED>`. JSON property order,
  missing fields, array order, messages, HTTP statuses, error fields, configured URLs/ports, and
  persisted settings are compared verbatim.

## Files changed or added

Part 3 changes relative to `origin/main` (`5bcdb08`):

- **`native/Planwharf.Engine/`:** `Execution.cs`, `Orchestrator.cs`, `Orchestrator.Ask.cs`,
  `Orchestrator.Autonomy.cs`, `Orchestrator.PullRequests.cs`, `Orchestrator.Team.cs`,
  `Orchestrator.Work.cs`, `OrchestratorState.cs`, `OrchestratorTeamModels.cs`, `PlanFile.cs`,
  `PrPanel.cs` (added), `ProjectExport.cs`, `ProviderModels.cs`, `Supervisor.cs`.
- **`native/Planwharf.Native/`:** `Core/CSharpEngineConnection.cs`, `Core/EngineRoutes.cs`,
  `Core/EngineRoutes.App.cs` (added), `Core/EngineRoutes.Projects.cs`,
  `Core/EngineRoutes.PullRequests.cs` (added), `Core/EngineRoutes.Repository.cs` (added),
  `Core/EngineRoutes.Team.cs`, `Core/IEngineConnection.cs`, `Core/NodeEngineConnection.cs`,
  `Core/ServerHost.cs`.
- **`native/Planwharf.Engine.Tests/`:** `ExecutionTests.cs`, `OrchestratorPullRequestsTests.cs`,
  `OrchestratorStateTests.cs`, `OrchestratorTests.cs`, `ParityTests.cs`, `PlanFileTests.cs`,
  `PrPanelTests.cs` (added).
- **`native/Planwharf.Native.Tests/`:** `ComparisonFixture.cs` (added),
  `CSharpEngineConnectionTests.cs`, `EngineComparisonTests.cs` (added),
  `EngineComparisonTests.Integrity.cs` (added), `EngineComparisonTests.Recovery.cs` (added),
  `EngineComparisonTests.Screens.cs` (added), `EngineComparisonTests.Work.cs` (added),
  `EngineRoutesRepositoryTests.cs` (added), `EngineRoutesTests.cs`, `SwitchComparisonTests.cs` (added).
- **`native/porting/parity/`:** `cases.cjs`, `pr-panel.json` (added), `required.json`, `scenarios.cjs`,
  `scenarios/execution.json`.
- **Docs:** `docs/NEXT-WORK.md`, `docs/BUILT-WITH-PLANWHARF.md`, `native/porting/PLAN.md`,
  `native/porting/jobs/54-part3-handover.md`.

Earlier Job 54 parts 1 & 2 (`#257`, `#258`, already on `origin/main` `5bcdb08`) added/modified under
`native/Planwharf.Engine/`: `AtomicRename.cs`, `ChatMode.cs`, `ModelRouting.cs`, `NotebookFile.cs`,
`Orchestrator.cs`, `Orchestrator.Research.cs`, `Orchestrator.Team.cs`, `Orchestrator.Work.cs`,
`OrchestratorState.cs`, `SavingMode.cs`, `ServerSettings.cs`, `Strings.cs`; and under
`native/Planwharf.Native/`: `App.cs`, `MainWindow.Settings.cs`, `Prefs.cs`,
`Core/CSharpEngineConnection.cs`, `Core/EngineChoice.cs`, `Core/EngineFactory.cs`,
`Core/EngineRoutes.cs`, `Core/EngineRoutes.Projects.cs`, `Core/EngineRoutes.Team.cs`,
`Core/IEngineConnection.cs`, `Core/NodeEngineConnection.cs`, `Core/PlanwharfApi.cs`.

## Observed verification results

Local .NET builds and suites verified on the completed C# implementation (before final doc-only edits):

| Command | Observed result |
|---|---|
| `dotnet build native/Planwharf.Engine -c Release` | Exit 0; 0 warnings, 0 errors (0.99s) |
| `dotnet build native/Planwharf.Native` | Exit 0; 0 warnings, 0 errors (1.16s) |
| `dotnet test native/Planwharf.Engine.Tests` | Exit 0; 3,504 passed, 0 failed, 0 skipped (2m 11s) |
| `dotnet test native/Planwharf.Native.Tests` | Exit 0; 403 passed, 0 failed, 0 skipped (1m 11s) |
| `dotnet test native/Planwharf.FakeCli.Tests` | Exit 0; 64 passed, 0 failed, 0 skipped (542ms) |

JavaScript sheet, parity, CI, and whitespace gates verified after the final doc edits are recorded in
the commit/final-gate pass (ST-03).

## Native AOT waiver and next step

- **Native AOT publish:** Explicitly **waived** locally and **not run** because Visual Studio / MSVC C++
  build tools (`link.exe`) are absent on this Windows machine. Cross-platform GitHub Actions CI and Native
  AOT publishes on Windows, macOS, and Linux run after the owner pushes (`git push -u origin HEAD`) for
  PR review.
- **Next step (Job 55):** Once Job 54 is pushed, CI-green, and merged, the owner installs the Job 54
  release on Windows, selects **C# (test)** in Settings, and runs the click-only real-program test from
  [sheet 53](53-phase7-csharp-option.md) against Claude Code, Codex, Grok, and Gemini (start, answer,
  refuse, stop, restart). Any failures become numbered jobs before Job 56 makes C# the sole engine.
