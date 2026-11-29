# Notes for job 53 — what the C# engine already offers, and what phase 7 still needs

**Worker:** ST-04 (C#-side inventory). **Scope:** this file only. No code, no docs, no git push.
These are notes for the sheet writer (ST-07), not the sheet. Decisive claims are verified against
the sources named; where a claim could not be confirmed the row says `not confirmed`.

This note works from the **C# side**: it takes stock of what `native/Planwharf.Engine/` can already
do, and then lists the things `server.cjs` does for which there is no C# at all. Two sister workers
map the route side (`routes-a.md`, `routes-b.md`) and the app-call side (`calls-native.md`); where this
note names a route it is only to anchor a gap, not to duplicate their inventories.

## Assumptions (autonomous mode, no interview)

1. "Public entry point" = a `public` type or member of a file under `native/Planwharf.Engine/`. Many
   modules are static classes of pure functions; a few are stateful engines created once per store
   (`AttemptEngine`, `ClaimEngine`, `SentinelEngine`, `Worktrees`, `Supervisor`, the `Orchestrator`
   partial class). The table names the type and its headline members, not every overload.
2. "Must port" means: **must the ported C# engine answer this for the native app to work with the C#
   engine selected, or can `native/Planwharf.Native/` keep doing it itself?** Phase 7's decision (PLAN.md)
   is that the native app runs the engine *inside itself* and there is **no HTTP server in C#**. So any
   `server.cjs` behaviour that is HTTP plumbing, window management or a browser launch is **not** ported
   — the app already owns the window and the process. What must be ported is the *data, file and
   git/provider work* the app cannot do without the engine.
3. Sizes in "lines of JavaScript" are the `wc -l` of the source module (verified), or, for inline
   `server.cjs` glue, an estimate of the handler's own lines (stated as an estimate).

---

## 1. What the C# engine already offers

68 of 72 engine modules are ported (PLAN.md), ~11,500 of ~14,000 JavaScript lines (82%). The 87 `.cs`
files in `native/Planwharf.Engine/` total 44,484 lines. Grouped by area, the public entry points:

### Notebook and plan

| File.cs | Type / headline members | Answers |
|---|---|---|
| `Plan.cs` | `Plan` (static): `Example`, `Validate`, `ValidateProject`, `AppendRevision`, `SetPlace`, `RemoveTask`, `RemoveProject`, `Import`, `GrillFrontier`, `StarterFrontier`, `DocsFrontier`, `IsGithubUrl`, `IsFolderPath` | The notebook schema, every plan edit, validation, the frontier builders |
| `PlanFile.cs` | records `PlanStep`/`PlanSpec`/`ParsedPlan`/`PlanPrepareOptions`; `PlanPath`, `Read`, `BranchName`, `NamedBranch`, `PullRequestTitle`, `CrewSection`, `StepLabel`, `DirtyMessage`, `ShortGoal`, `IsNoise` | Parsing `.planwharf/plan.md`, branch names, PR title/body fragments |
| `PlanStatus.cs` | `PlanStatus` (static): `StatusFrom`, `MergePlans`, `WithStatus`, `BlockedStatus`, `ProviderError`, `ProviderKey` | Per-project status rollup for the screens |
| `NotebookFile.cs` | `NotebookFile` (static): `EnsureDefaultNotebook`, `Resolve`, `Join` | Creating/resolving the default `plan.json` |
| `AtomicRename.cs` | atomic temp-write + rename (ported; the `EPERM/EBUSY/EACCES` retry) | Byte-safe notebook replace |
| `ProjectHistory.cs` | `ProjectHistory` (static): `TryRead`, `SummarizeTimeline`, `CheckpointDiff` | The project timeline and checkpoint diffs |
| `ProjectChecks.cs` | `ProjectChecks` (static) | Project validation checks |

### Orchestrator (phase 6, split across 13 files, put back as one partial class)

| File.cs | Role | Headline members |
|---|---|---|
| `Orchestrator.cs` + `OrchestratorState.cs` | Core state machine, snapshot, tick | `SnapshotAsync`, `TickAsync`, `ShutdownAsync`, `CheckpointForUpdateAsync`, `WithProjectGateAsync` |
| `Orchestrator.Work.cs` | Running work | start/stop/resume/pause, `AddToWork`, `FinishCancelledAsync` |
| `Orchestrator.Ask.cs` | Lead chat | `AbortAskAsync`, grill/propose |
| `Orchestrator.Team.cs` + `OrchestratorTeamModels.cs` | Crew & models | `EnsureTeam`, `Roster`, `ChangeCrewAsync`, `ReassignCrewAsync`, `SetModelRoles`, `SetGoldModel`, `SetModelWeight`, `SetModelEnabled` |
| `Orchestrator.Autonomy.cs` | Autonomy | `SetOrchestratorAsync`, `SetModeAsync`, autonomy tick |
| `Orchestrator.Quota.cs` | Quota watch | `AutoSwitch`, `SetAutoSwitch`, `SetQuotaLimit`, `LimitFor`, `quotaWatchTick` |
| `Orchestrator.Research.cs` | Research | propose/approve/stop/resume, `ResearchReport` |
| `Orchestrator.PullRequests.cs` | PR memory | `RememberPullRequest`, `PullRequestContext` |
| `OrchestratorJobBuilding.cs`, `OrchestratorLeadQuestions.cs`, `OrchestratorOrderParsing.cs` | Job building, lead Q&A, order parsing | pure helpers |

The orchestrator surface is wide and fully ported; the `Set*`/`Set*Async` pairs answer every Team,
Models, Autonomy and Catalog setting the screens change.

### Models and providers

| File.cs | Type | Answers |
|---|---|---|
| `Models.cs` | `Models` (static, port of `models.js`) | The model list shape |
| `ModelRoles.cs` / `ModelPolicy.cs` / `ModelRouting.cs` | static | Roles, policy, routing + `PersistedSavingMode` |
| `ProviderModels.cs` | `ProviderModels` + `IProviderModelsInstance` + `ProviderModelsOptions` | Per-provider model discovery, the catalog cache (`provider-model-catalogs.json`), `refresh`/`invalidate`/`observeScope` |
| `ProviderCatalog.cs` | `ProviderCatalog` + `CatalogResult` | Loading `models.json` into a catalog |
| `ProviderConnections.cs` | `ProviderConnections` (static) | The provider connection file format |
| `ProviderAdapters.cs` | `ProviderAdapters` + `AdapterDefinition` | Per-CLI adapter: `executable`, `environment`, `execute` (the `providers.cjs` wrapper folds in here) |
| `ProviderAccounts.cs` | `ProviderAccounts` + `AccountMetadata`: `unknownAccount`, `accountLabel` | Account identity on disk |
| `ProviderPolicy.cs`, `ProviderRefusal.cs`, `ProviderDiagnostics.cs`, `ProviderRuntime.cs`, `ProviderStatus.cs` | static/records | Policy, refusal parsing, diagnostics, `LaunchSpecResult`, the status page |
| `Antigravity.cs`, `ApiAgent.cs`, `ExternalAdapters.cs`, `Claude.cs`, `ClaudeUsage.cs` | static | Provider-specific adapters and Claude usage reads |

### Accounts and quota

| File.cs | Type | Answers |
|---|---|---|
| `AccountFolders.cs` | `AccountFolders` + `AccountFolderRecord` | The `.attempts-*` account folders |
| `Quota.cs` | `Quota` (static, port of `quota.js`) | Quota math |
| `PlanUsage.cs` | `PlanUsage` + `Request`/`Response` | Usage reporting (`planUsage.js`) |

### Execution and workers

| File.cs | Type | Answers |
|---|---|---|
| `Execution.cs` | `ExecutionData` (stateful bridge) | The execution bridge over a store |
| `ExecutionNext.cs` | `ExecutionNext` (static) | What runs next |
| `WorkerResult.cs` | `WorkerResult` (static) | Reading a worker's result |
| `StepOutcomes.cs` | `StepOutcomes` (static) | Step outcome log |
| `Runner.cs` | `Runner` (static) | Start/stop AI programs, read what they write, close process trees (ported phase 4); takes `talkInstruction`/`additionInstruction` as **injected delegates** |
| `Worktrees.cs` | `Worktrees` (stateful) | Parallel parts in their own git worktree |
| `Supervisor.cs` | `Supervisor` (stateful) | Supervisor loop |
| `WorkerMcp.cs`, `WorkerMcpLaunch.cs`, `WorkerMcpServer.cs` | static | Planwharf's own MCP server for a worker (job 25) |
| `ProjectWorkspace.cs` | `ProjectWorkspace` + `WorkerJob`/`WorkerLaunch`: `LinkedWorkspace`, `GitEnvironment`, `RequireWorkerWorkspace`, `SafeGitWorkspace`, `Within` | Resolving a worker's workspace safely |

### Repository and pull requests

| File.cs | Type | Answers |
|---|---|---|
| `Repository.cs` | `Repository` (static) + `RepositoryAddress`/`RepoExecResult`: `GithubRepo`, `GetRepositoryAddress`, `GiteaToken`, `CleanError`, `Relation`, `DefaultExecuteAsync`, `CreateRepositoryInspector` | Reading repo state via bounded `git` child processes |
| `PrCheck.cs` | `PrCommandResult` + conflict resolution | `pr-check.cjs` (resolve conflicts) |

### Project home and workspace

| File.cs | Type | Answers |
|---|---|---|
| `ProjectHome.cs` | `ProjectHomeFiles`/`IProjectHomeFiles`/`IProjectHomeGit`: `GetProjectHomeAsync`, `LocalGitAsync`, `CompareAsync` | The project-home panel (files + local git) |
| `ProjectExport.cs` | `ProjectExport` (static): `ExportProject`, `ImportProject`, `RemapExecution`, `ContinueFrom`, `Sanitize` | Project export/import (the data transform) |

### Activity and progress

| File.cs | Type | Answers |
|---|---|---|
| `Activity.cs`, `ActivityEvents.cs`, `ActivityEvidence.cs`, `ActivitySessions.cs` | static | The activity feed, events, evidence, grouped sessions |
| `TimeLeft.cs` | `TimeEstimate` | Time-left estimates |
| `Invocations.cs` | `Invocations` (static) | Invocation accounting |

### Phone

| File.cs | Type | Answers |
|---|---|---|
| `Phone.cs` | `Phone` (static) | Phone notifier core (`phone.cjs`, 1,412 lines) |
| `PhoneVoice.cs` | `PhoneVoice` (static) | Voice replies |
| `PhoneActivation.cs` / `PhoneActivationCheck.cs` | `ActivationAssessment` / options | Activation-word checks |
| `PhoneHandover.cs` / `PhoneHandoverLive.cs` | `HandoverPlanResult` / `LivePoller` | Handover planning and live polling |
| `PhoneOllama.cs` | `OllamaSettings` | The local Ollama voice option |

### Pipeline, gate and MCP

| File.cs | Type | Answers |
|---|---|---|
| `PipelineIntake.cs`, `PipelineBuild.cs`, `PipelineRun.cs` | static | The three pipeline stages (jobs 32–34) |
| `AcceptanceGate.cs` | `AcceptanceGate` (static) | The acceptance gate (job 26, sheet 19) |
| `DecisionsInbox.cs` | `DecisionItem` + inbox | The decisions inbox (job 39) |
| `WorkerMcp*.cs` | see Execution | MCP protocol (job 25, sheet 18) |

### Settings, briefing, autonomy and the rest

| File.cs | Type | Answers |
|---|---|---|
| `BrowserSettings.cs` | `BrowserSettings` (static) | Browser detection/preference |
| `Briefing.cs`, `Autonomy.cs`, `Sentinel.cs`, `StructuredFinal.cs` | static / `SentinelEngine` | Briefing text, autonomy rules, sentinel, structured-final parsing |
| `PushEmail.cs` | `ProcessResult` | Push-email notifications |
| `TempCleanup.cs` | `TempCleanup` (static) | Temp cleanup |
| `Strings.cs`, `PlainLines.cs` | static helpers | Shared string/line helpers (engine-internal) |
| `Attempts.cs` | `AttemptEngine` + `IAttemptIo` | The attempts store (`attempts.js`) |
| `Claims.cs` | `ClaimEngine` | The claims store (`claims.js`) |

**No updates module in C#.** `app-updates.cjs` is **not** ported — the native app has its own updater,
`native/Planwharf.Native/Core/NativeUpdater.cs` (`NativeRelease`, `NativeUpdater`, GitHub release
checks, `--finish-update`, staging). PLAN.md confirms `app-updates` is a phase-8 question, not a phase-7
port.

---

## 2. What `server.cjs` does for which there is no C# at all

Each row verified against `server.cjs` and the engine. "Must port?" answers the phase-7 question:
with no HTTP server in C#, does the ported engine have to answer this, or can `native/Planwharf.Native/`
keep doing it? The two kinds of answer:

- **Port into the engine** — it is data, a file format, a git/provider call or a timer the engine
  already drives. The C# engine must provide it so the screen gets the same answer.
- **App keeps it** — it is HTTP plumbing, a window, a browser launch or an OS "open" action. The
  native window already owns these; there is nothing for the engine to answer.

### 2a. Modules not ported at all (true `no C# yet`)

| Module | Lines | What it does | Porting means | Difficulty | Must port into the engine? |
|---|---|---|---|---|---|
| `engine/chat-mode.cjs` | 102 | Talk / Plan / Auto mode: `normalize`, `persisted`, `talkInstruction`, `additionInstruction`, `suggestedGoal`, `addition`, `order`, `label` — the prompt text the lead reads | Pure functions + the exact instruction strings | data only | **Yes.** `Runner.cs` takes `talkInstruction`/`additionInstruction` as *injected delegates*; today Node feeds them from this module. In-process C# must supply them, so `ChatMode.cs` is required (rule 4: text copied character for character) |
| `engine/saving-mode.cjs` | 108 | Normal / Safe / Ultra-safe: `teamWeight`, `modelClass`, `allowedClasses`, `allows`, `blockedReason`, `leadFallbackNote`, `verifyLightNote`, `leadInstruction`, `changedSentence` | Pure functions + exact text | data only | **Yes.** Same reason; the orchestrator's `SetSavingMode` is ported but these text/weight producers are not (`ModelRouting.PersistedSavingMode` exists; the rest does not) |
| `engine/pr-panel.cjs` | 212 | `pullRequestPanel`: open/refresh a pull request from the PR panel; `spawnRun`, `checkState`, the `PAGE`/`INSTALL` HTML | A `gh`/git **process launch** + state parsing (the HTML is for the web panel only) | processes + network | **Partial.** The state-parsing logic should port; the `gh` launch is a process the app or `Runner`-style host can run. Reached by `/api/prs`, `/api/prs/fix`. `PrCheck.cs` (conflict resolve) is already ported |
| `engine/providers.cjs` | 12 | Thin wrapper: `executable`, `providerEnvironment`, `launchSpec` over `provider-adapters` + `model-routing` | — | data only | **No (already covered).** Folded into `ProviderAdapters.cs` / `ProviderRuntime.cs` / `Runner.cs` (verified: those three contain the members) |
| `engine/app-updates.cjs` | 149 | The web/Electron update manager: `createUpdateManager`, `digest`, `newer`, `checkout`, `verifyLocal`, `unpack` | A download + unpack + restart | network + files + OS | **No.** The native app updates itself via `NativeUpdater.cs`. `/api/app/updates*` is served by this manager only for the Node/Electron path; PLAN.md defers `app-updates` to phase 8 |
| `engine/apply-update.cjs` | 74 | Applies an unpacked update over the install | File move + restart | files + OS | **No.** Native path is `NativeUpdater.cs` (`--finish-update`, staging) |
| `engine/app-windows.cjs` | 96 | `createAppWindows`: launches/focuses browser windows for the web/Electron shell, heartbeat, `closeAll` | Spawning a browser, OS focus (PowerShell `AppActivate` on Windows) | OS + processes | **No.** The native app *is* the window. `appWindows`, `openWatchWindow`, `openPlanWindow` are injected into `createServer` by `planwharf.cjs` only for the browser shell |
| `engine/package-release.cjs` | 22 | Release packaging helper | build script | files | **No.** Release tooling, not an engine screen |

### 2b. `server.cjs` glue that is not in any module (inline in `createServer`)

These live in `server.cjs` itself, not in `engine/*.cjs`, so they have no C# counterpart. Line ranges
and sizes verified by reading the file.

| Glue | `server.cjs` | ~lines | What it does | Porting means | Difficulty | Must port into the engine? |
|---|---|---|---|---|---|---|
| Plan **version hash** | `version` + `withoutHome`, lines 25–26 | ~2 | `sha256` of the plan JSON (stripping `home`) for the optimistic-concurrency check every write route uses (`'The plan has changed. Reload…'`) | A pure function (watch rule 8: JS `JSON.stringify` key order) | data only | **Yes.** Not ported (verified: no `Sha256`/`withoutHome` in the engine). Every write route needs it to match |
| `readPlan` / `writePlan` wrappers | 31–74 | ~44 | `ensureDefaultNotebook` + validate on read; temp-write + `handle.sync()` + `replaceNotebook` (the 20-try `EPERM/EBUSY/EACCES` retry, then `copyFile` fallback) on write | File format + atomic replace | files | **Partly already.** `NotebookFile.EnsureDefaultNotebook`, `Plan.Validate` and `AtomicRename.cs` exist; the **serialized per-file replace queue** (`notebookReplaces` map) and the fsync-then-rename wrapper are glue to re-create in C# |
| `body()` + `RequestError` | 27–29, 75–87 | ~15 | 64 KB (and 4 MB for import) body limit, `413 'Revision too large.'`, `400 'Request unreadable.'` | HTTP request parsing | data (HTTP) | **No.** HTTP plumbing; with no C# server the app's in-process interface replaces it. The *limit values and messages* may be reused if the interface stays HTTP-shaped |
| Request **queue / single-writer transaction** | `enqueue`, `queue`, `transaction` (AsyncLocalStorage), 191, 228–234 | ~15 | Serializes every notebook write so two edits never race; reentrancy via the async-local flag | An in-process serializer (one writer at a time) | data / concurrency | **Yes (as behaviour).** Not a module, but the C# side must guarantee the same single-writer ordering around `plan.json`. This is the heart of the two-sided-interface design (sister note `interface-design.md`) |
| **Settings file** | `settingsFile`, `readSettings`, `setProjectsRoot`, keepWorkPlan read, 193–212, 252 | ~30 | Reads/writes `plan.json.settings.json` (`projectsRoot`, `keepWorkPlan`); validates an absolute path; `writePlan`-style atomic write | File format + path validation | files | **Yes.** No `SettingsFile.cs` exists (verified). Needed for the Settings and Projects screens |
| **Project folder creation** | `createProjectFolder`, 213–227; `/api/projects` 1178 | ~15 | NFKC-normalises the name, strips illegal/`CON`-style names, `mkdir` with a `-2`…`-1000` suffix on collision | A pure name sanitiser + `mkdir` | files + OS | **Yes.** No C# equivalent; `/api/projects` cannot be answered without it |
| **Account attach / connection file** | `attachAccount`, connection-file read, pool building, 116–187 | ~40 | Reads the provider-connections file, attaches account identity + quota pool per provider | Reading the connection/account files + composing pools | files | **Mostly already.** `ProviderConnections.cs`, `ProviderAccounts.cs`, `AccountFolders.cs` hold the formats; the **per-provider wiring loop** is glue to re-create |
| `syncAccounts` | 147–176 | ~30 | For each provider, read the current CLI account, detect a change, invalidate the model cache, refresh | Calls the adapter `account()` (a process/network read) + cache invalidation | processes + files | **Yes.** Not ported as a unit; uses ported pieces (`ProviderModels.refresh/invalidate`, `orchestra.bindAccount`) but the loop itself is glue |
| `fetchPlans` | 177–190 | ~14 | For each quota pool, read the adapter quota, re-check the account key, build pool rows | Adapter `quota()` reads (process/network) | processes + network | **Yes.** Not ported as a unit; feeds the Usage/Team quota rows |
| **Monitor timer** | `server.on('listening')` setInterval, 1426–1446 | ~20 | Every `monitorIntervalMs` (default 4000): `syncAccounts`, `refreshRepositories`, `tick`, `autonomyTick`, `quotaWatchTick`, phone `checkTransitions`/`pollUpdates` | A timer driving already-ported engine methods | timer | **Yes (as behaviour).** The methods it calls are ported; the recurring driver is not. In-process C# must run an equivalent loop |
| **Commit + push + open PR** | `/api/repository/commit` inline, 624–~733 | ~60 est. | Git commit, git push (`'Push failed. The commit is saved…'`), then `gh pr create` with a title from `PlanFile.pullRequestTitle` and a body from `PlanFile.crewSection` | A **git call** + a `gh` **process/network** call | git + processes + network | **Yes/Partial.** `Repository.cs` reads repo state and `PlanFile.cs` builds the title/body, but the commit/push/`gh` orchestration in the handler is not ported |
| **OS "open" actions** | `defaultOpenFolder` / `defaultOpenText` / `defaultOpenUrl`, 88–105; used by `/api/open`, `/api/skills/open` | ~18 | `explorer`/`open`/`xdg-open`, `notepad`/`open -t`, `cmd start`/`open`/`xdg-open` | OS shell-out per platform | OS | **No.** The native app can open folders/files/URLs itself; `Skills.pathToOpen` (the *which path* logic) is already ported in `Skills.cs` |
| **Quit / heartbeat contract** | `/api/app/quit`, `/api/app/heartbeat`, `quitApp`, 444–453 | ~10 | Reports version/pid/views; heartbeat drives `appWindows`; quit calls the injected `quitApp` | App lifecycle | OS | **No.** Lifecycle belongs to the native app; there is no window for the engine to count |

### 2c. Routes that are already fully answered (no gap)

For completeness: the plan-editing routes `/api/revisions`, `/api/grill`, `/api/import`, `/api/tasks`,
`/api/place`, `/api/start-over`, `/api/remove-task`, `/api/remove-project`, `/api/grill-start`, and
`/api/project-export` / `/api/project-import` all run ported `Plan.cs` / `ProjectExport.cs` functions
(`AppendRevision`, `GrillFrontier`, `Import`, `SetPlace`, `RemoveTask`, `RemoveProject`,
`ExportProject`, `ImportProject`). Their only non-data parts are the shared glue above (version check,
`writePlan`, `assertFolder`) and, for `/api/open`, the OS open action. The phone routes
(`/api/settings/phone*`) run the ported `Phone.cs` / `PhoneVoice.cs` / `PhoneActivation*.cs` /
`PhoneOllama.cs`; only the monitor timer that polls them is glue.

---

## 3. What the tests and the comparison already guarantee

### `native/Planwharf.Engine.Tests/`

- **91 test files**, **1,188 test methods** (`[Fact]` / `[Theory]`, counted by grep). These are the
  per-module ports (rule 3): each ports the JavaScript test cases that exercise that module alone.
- They run with `dotnet test native/Planwharf.Engine.Tests` (xUnit, the only allowed test dependency).

### `native/porting/parity/`

- **`cases.cjs`** (1,696 lines) lists the inputs given to each ported pure function (from its tests
  plus edge cases). `node native/porting/parity/record.cjs` runs them through the **JavaScript** and
  writes `<module>.json`.
- **47 recorded module files** holding **1,309 data-only comparison cases** (counted across the arrays).
  `ParityTests` (C#) reads the same files, calls the C# function with the same inputs, and must produce
  the same JSON / text / error message (rule 12). (PLAN.md still quotes the phase-1 figure of 247; the
  count has since grown to 1,309.)
- **`scenarios.cjs`** + **`scenarios/`** (12 suites: `api-agent`, `execution`,
  `orchestrator-job-building`, `orchestrator-lead-questions`, `orchestrator-state`,
  `orchestrator-team-models`, `phone-activation-check`, `pr-check`, `project-home`,
  `provider-adapters`, `provider-models`, `worktrees`; 36 recorded cases total). These run the
  **side-effect** modules (processes, git, files) inside a VM sandbox that denies any filesystem access
  outside a fixture and normalises paths/tokens, so the recordings are machine-independent (rule 11).
- `engine/parity.test.cjs` re-records from the JavaScript and fails if a result changed without the
  files being re-written, so a later JS change cannot leave its C# port behind.

### How a C#-side test could compare both engines on a whole screen

The module comparison above proves *functions* equal, not *screens*. For phase 7 the sheet wants a test
that takes a screen's sequence of calls and runs it against **both engines**, comparing the answers:

1. Build both sides of the engine interface directly (no HTTP, no child process) — the Node side over
   its HTTP client against a `server.cjs` started on a temp data folder, and the C# side in-process on
   a **copy** of the same folder (one side per folder; never share live data — see §4 of
   `interface-design.md`).
2. Replay a fixed list of calls per screen (startup, Team, Settings, Projects, a small work, PRs,
   Progress/Usage) and capture each JSON answer.
3. **Normalise before comparing:** absolute paths → `<ROOT>`, the port/pid, timestamps and durations,
   generated ids (attempt/worktree/uuid), and any `synthetic-token` → `<REDACTED>` — exactly what
   `scenarios.cjs` already normalises. Field order and every user-visible string must match byte for
   byte after that.
4. **Allowed differences:** only the normalised fields above. A different message, status code or field
   name is a failure.

This is new test scaffolding for job 54, not something that exists today; the normalisation rules and
the sandbox are reusable from `parity/scenarios.cjs`.

### Native AOT build state on this computer — **blocked (confirmed), documented**

- `dotnet --version` → **10.0.404** (present).
- The engine project (`native/Planwharf.Engine/Planwharf.Engine.csproj`) sets `IsAotCompatible=true`,
  `TreatWarningsAsErrors=true`, `net10.0` (rule 6). So the AOT **analyzers** run on every normal build;
  what is missing is only the final native **publish**.
- **No Visual Studio / MSVC C++ toolchain is installed:** both `C:\Program Files\Microsoft Visual
  Studio` and the x86 path are absent. The `link.exe` on PATH is `/usr/bin/link.exe` (the MSYS/Git
  coreutils `link`), **not** the MSVC linker. A `dotnet publish … -p:PublishAot=true` for `win-x64`
  therefore cannot link on this machine — the same documented blocker the phase-4 sheet records
  ("the historical 0045080 publish failed because the Windows C++ platform linker was absent",
  `42-phase4-processes-providers.md:570`).
- Per the job, this is recorded, not fixed; nothing was installed. CI on the GitHub Windows/macOS/Linux
  runners is where the AOT publish actually runs. On this computer, managed `dotnet build` / `dotnet
  test` work; the native publish does not.

---

## 4. Summary table — gaps by area

Lines are the JavaScript still to port into the **engine** (0 where the native app keeps it or it is
already ported). Difficulty is the heaviest kind of work involved.

| Area | Lines of JS with no C# | Difficulty | Must port into the engine? |
|---|---|---|---|
| Chat mode (`chat-mode.cjs`) | 102 | data only | **Yes** |
| Saving mode (`saving-mode.cjs`) | 108 | data only | **Yes** |
| Plan version hash (`server.cjs`) | ~2 | data only | **Yes** |
| Request queue / single-writer (`server.cjs`) | ~15 | concurrency | **Yes** (as behaviour) |
| `readPlan`/`writePlan` wrapper + replace queue (`server.cjs`) | ~44 | files | **Yes** (partly: atomic rename ported) |
| Settings file + projects root + keep-work-plan (`server.cjs`) | ~30 | files | **Yes** |
| Project folder creation / `/api/projects` (`server.cjs`) | ~15 | files + OS | **Yes** |
| Account attach / connection-file wiring (`server.cjs`) | ~40 | files | **Yes** (formats ported; loop is glue) |
| `syncAccounts` (`server.cjs`) | ~30 | processes + files | **Yes** |
| `fetchPlans` quota pools (`server.cjs`) | ~14 | processes + network | **Yes** |
| Monitor timer (`server.cjs`) | ~20 | timer | **Yes** (as behaviour) |
| Commit + push + open PR (`/api/repository/commit`) | ~60 est. | git + processes + network | **Yes / Partial** |
| Pull-request panel (`pr-panel.cjs`) | 212 | processes + network | **Partial** (state logic yes; `gh` launch is a process) |
| HTTP server + `body()`/`RequestError` (`server.cjs`) | ~60 | HTTP | **No** (replaced by the in-process interface) |
| App windows / watch / plan windows (`app-windows.cjs`) | 96 | OS + processes | **No** (native owns the window) |
| OS open folder / text / URL (`server.cjs`) | ~18 | OS | **No** (native opens them; `Skills.pathToOpen` ported) |
| Quit / heartbeat lifecycle (`server.cjs`) | ~10 | OS | **No** (native lifecycle) |
| App updates (`app-updates.cjs` + `apply-update.cjs`) | 223 | network + files + OS | **No** (native `NativeUpdater.cs`; phase 8) |
| Release packaging (`package-release.cjs`) | 22 | files | **No** (build tooling) |
| `providers.cjs` wrapper | 12 | data only | **No** (already folded into adapters/runtime/runner) |

**Totals that bear on splitting job 54.** Must-port-into-the-engine work is roughly
**102 + 108 + 2 + 15 + 44 + 30 + 15 + 40 + 30 + 14 + 20 + 60 + ~120 (half of pr-panel's state logic) ≈
600 lines**, and it is small and **data/files-heavy**, not a new subsystem — every heavy subsystem
(orchestrator, runner, worktrees, phone, providers, repository, project-home, execution, pipeline,
gate, MCP) is already ported. The genuinely new modules are only `ChatMode.cs` and `SavingMode.cs`
(210 lines of pure functions); everything else is re-creating `server.cjs`'s own glue (the version
hash, the write queue, the settings file, `syncAccounts`/`fetchPlans`, the monitor timer, the
commit/push orchestration) as the C# side of one engine interface.

**Recommendation to ST-07:** the remaining C# is **not** large. Job 54 can likely stay close to whole,
or split at most into a thin two- or three-way cut (a: `ChatMode.cs`/`SavingMode.cs` + the two-sided
interface and the Settings toggle; b: the `server.cjs` glue — version hash, write queue, settings file,
projects, `syncAccounts`/`fetchPlans`, monitor timer; c: commit/push + the PR panel's process launch).
Each keeps Node as the default and leaves the app working. The final split is ST-07's call from all six
notes; this note supplies the sizes and the must-port judgement.

### Where I could not confirm

- The `~60` lines for the `/api/repository/commit` handler and the "half of pr-panel's state logic" are
  **estimates** of inline handler size, not a `wc -l` of a module — marked as estimates above.
- Whether the commit/push orchestration should live in the engine or in `native/Planwharf.Native/` is a
  design choice for `interface-design.md` (ST-05) and ST-07, not confirmed here; this note only states
  that it is not ported today.
