# Routes A: server.cjs lines 1–909 mapped to C# or gap

Scope: every route handler from the start of the HTTP request handler (line 397)
to line 909 (the `GET /api/orchestrator/research/report` handler, the last block
before the `POST /api/orchestrator/research/approve` handler at line 910).
Also covers the shared machinery those handlers depend on (lines 1–396).

---

## Shared machinery (lines 1–396)

These functions and patterns are used by many routes. The C# side must reproduce
them all for the engine to answer the same requests.

| Machinery | JS lines | What it does | C# equivalent | Coverage |
|---|---|---|---|---|
| `readPlan(file)` | 31–36 | Reads the notebook JSON, ensures the default notebook exists, validates with `Plan.validate` | `NotebookFile.EnsureDefaultNotebook` + `Plan.Validate` (via `PlanFile.cs` and `NotebookFile.cs`) | Partial — `readPlan` as a composed function is not a single C# method; the pieces exist |
| `writePlan(file, plan)` | 60–74 | Writes JSON to a temp file with `fsync`, then atomic-renames to the target using `replaceNotebook` | `AtomicRename.RenameWithRetry` in `AtomicRename.cs` handles the retry; no single `writePlan` equivalent assembles temp + sync + rename | Partial — retry logic exists, but the full write-sync-rename-cleanup sequence is not composed |
| `replaceNotebook` / `replaceNotebookOnce` | 38–59 | Serialises concurrent renames on the same target, retries EPERM/EBUSY/EACCES up to 20 times, falls back to `copyFile` | `AtomicRename.RenameWithRetry` retries 12 times. No serial queue per target; no `copyFile` fallback | Partial — retry exists, queue and fallback do not |
| `body(request, maxBytes, tooLarge)` | 75–87 | Reads the request body as JSON, enforces a size limit (default 64 KB), caches parsed bodies per request, throws `RequestError(413)` or `RequestError(400)` | no C# yet — the HTTP layer is not ported | None |
| `RequestError(status, message)` | 27–29 | Custom error class carrying an HTTP status code | no C# yet — HTTP error mapping is not ported | None |
| `version(plan)` | 26 | SHA-256 hash of the notebook JSON (without `home` fields) used as an ETag for optimistic concurrency | no C# yet — no plan version hash function in the engine | None |
| `enqueue(work)` / `transaction` | 228–236 | Single-writer queue using `AsyncLocalStorage`; all notebook writes are serialised; re-entrant when already inside a transaction | no C# yet — the C# engine methods use their own locking (per-project gate in `Orchestrator`) but there is no equivalent of the global HTTP request queue | None |
| `readSettings()` / `setProjectsRoot()` | 194–212 | Reads/writes `plan.json.settings.json` with `projectsRoot` and `keepWorkPlan` | no C# yet — settings file I/O is not in the engine | None |
| `createProjectFolder(name)` | 213–227 | Sanitises a project name, creates a folder under `projectsRoot` with collision avoidance | no C# yet | None |
| `syncAccounts()` | 147–176 | For each provider, reads the CLI account identity, invalidates stale caches, refreshes models | Partial — `Orchestrator.BindAccount` and `InvalidateAccountCache` exist in `Orchestrator.Team.cs`; the outer loop calling each adapter's `account()` and iterating providers is not ported | Partial |
| `fetchPlans` (default) | 177–190 | Reads quota from each provider adapter, compares account keys, returns pool usage | no C# yet — quota fetching calls adapters not ported to C# | None |
| `connectionFile` / `connections` | 114–126 | Loads `provider-connections.json`, validates, adds custom providers and their models | `ProviderConnections.Connection` in `ProviderConnections.cs` validates a single connection; file I/O and provider attachment are not ported | Partial |
| `accountFolders` / `addedAccounts` | 127–143 | Reads `accounts.json`, creates account folders, attaches cloned providers and models | `AccountFolders.ReadAccounts`, `AccountFolders.AddAccount` in `AccountFolders.cs` | Full |
| `providerModels` | 144 | `createProviderModels` with cache file, model discovery | `ProviderModels` class in `ProviderModels.cs` | Full |
| `defaultOpenFolder` / `defaultOpenText` / `defaultOpenUrl` | 88–105 | Opens folders, text files, URLs via OS-specific commands | no C# yet — these are OS process launches not in the engine | None |
| `staticFiles` / HTML pages | 396, 435–438 | Serves `chat.html`, CSS, JS, SVG; redirects `/advanced`, `/index.html`, `/orchestrator.html` to `/` | no C# yet — HTTP static file serving is not ported | None |
| Host and origin check | 403–404 | Rejects requests whose `Host` or `Origin` header does not match `127.0.0.1:<port>` | no C# yet | None |
| Update-busy 503 rule | 407 | Returns 503 for all `/api/*` except updates and heartbeat while an update is installing | no C# yet — no update manager in the engine | None |
| Initial models sync gate | 420–433 | Blocks certain routes until `initialModelsSync` and `legacyClosed` promises resolve | no C# yet — startup sequencing is in `server.cjs` only | None |

---

## Route inventory (lines 397–909)

| # | Method | Path | JS lines | What it does | JS modules called | C# equivalent | Coverage |
|---|---|---|---|---|---|---|---|
| 1 | GET | `/api/app/updates` | 408 | Returns the update manager snapshot and active task count | `engine/app-updates.cjs` `updates.snapshot()` | no C# yet — no update manager in the engine; ~120 lines of JS in `app-updates.cjs` to port (process launch, download, file replace) | None |
| 2 | POST | `/api/app/updates/check` | 409–413 | Checks for a new version | `engine/app-updates.cjs` `updates.check()` | no C# yet — same update manager gap | None |
| 3 | POST | `/api/app/updates/install` | 414–419 | Installs a pending update (with confirmation when tasks are active) | `engine/app-updates.cjs` `updates.install()` | no C# yet — same update manager gap | None |
| 4 | GET | `/api/plan` | 440–443 | Returns the full notebook JSON and its version hash | `readPlan`, `version()` | no C# yet — `readPlan` pieces exist but no HTTP handler; `version()` hash not ported | None |
| 5 | GET | `/api/app` | 444 | Returns app version, planFile path, attemptsDir, pid, window status | `updates.version()`, `appWindows.status()` | no C# yet — app info endpoint combines injected functions not in the engine; ~5 lines | None |
| 6 | POST | `/api/app/heartbeat` | 445–449 | Records a heartbeat from a view (planwharf or orchestrator) and returns focus state | `appWindows.heartbeat()` | no C# yet — `appWindows` is injected by the native app, not the engine; ~3 lines | None |
| 7 | POST | `/api/app/quit` | 450–455 | Sends 200 and calls `quitApp()` via `setImmediate` | injected `quitApp` | no C# yet — quit is an injected native callback; ~3 lines | None |
| 8 | GET | `/api/project-export` | 456–466 | Exports a project as a JSON bundle with execution data, settings, sanitised | `engine/project-export.cjs` `exportProject()`, `orchestra.snapshot()`, `orchestra.executionView()` | `ProjectExport.ExportProject` in `ProjectExport.cs` — full export logic ported | Full |
| 9 | POST | `/api/project-import` | 467–485 | Imports a project bundle into the notebook with optimistic concurrency | `engine/project-export.cjs` `importProject()`, `orchestra.restoreImported()` | `ProjectExport.ImportProject` in `ProjectExport.cs`; `Orchestrator.RestoreImported` in `Orchestrator.cs` line 940 | Full |
| 10 | POST | `/api/project-home` | 486–503 | Returns project home data: git history, file tree, revision diffs, visit tracking | `engine/project-home.cjs` `projectHome()` | `ProjectHome` class in `ProjectHome.cs` — full project home logic ported | Full |
| 11 | POST | `/api/notes` | 486, 505–527 | Add, delete, pin, or toggle AI-relevance of a project note in the notebook | direct notebook mutation, `save()` | no C# yet — notes are written via `writePlan` to the notebook; the note data shape is in the notebook, but the add/delete/pin/relevance mutations are in `server.cjs` only; ~25 lines | None |
| 12 | POST | `/api/planwharf/window` | 529–532 | Opens a new Planwharf window and returns the URL | injected `openPlanWindow` | no C# yet — native window management; ~3 lines | None |
| 13 | GET | `/api/settings/browser` | 533 | Returns the selected browser preference and detected browsers | `engine/browser-settings.cjs` `readBrowserPreference()`, `detectBrowsers()` | `BrowserSettings.ReadBrowserPreference`, `BrowserSettings.DetectBrowsers` in `BrowserSettings.cs` | Full |
| 14 | POST | `/api/settings/browser` | 534–540 | Validates and saves a browser preference | `engine/browser-settings.cjs` `validateBrowser()`, `writePlan()` | `BrowserSettings.ValidateBrowser` in `BrowserSettings.cs`; file write uses `writePlan` not ported as HTTP handler | Partial — validation is Full, the file write glue is not |
| 15 | GET | `/api/settings` | 541 | Returns the settings (projectsRoot, keepWorkPlan) | `readSettings()` | no C# yet — settings file read not in the engine; ~10 lines | None |
| 16 | POST | `/api/settings` | 542–552 | Updates projectsRoot and/or keepWorkPlan | `setProjectsRoot()`, `readSettings()`, `writePlan(settingsFile)` | no C# yet — settings file write not in the engine; ~15 lines | None |
| 17 | GET | `/api/settings/phone` | 553–555 | Returns phone notification settings | `phoneNotifier.getSettings()` | `PhoneNotifier.GetSettings` in `Phone.cs` line 764 | Full |
| 18 | POST | `/api/settings/phone` | 556–561 | Updates phone notification settings | `phoneNotifier.updateSettings()` | `PhoneNotifier.UpdateSettings` in `Phone.cs` line 800 | Full |
| 19 | POST | `/api/settings/phone/ollama` | 562–564 | Probes the Ollama server for phone voice | `phoneNotifier.probeOllama()` | `PhoneNotifier.ProbeOllamaAsync` in `Phone.cs` line 1096 | Full |
| 20 | POST | `/api/settings/phone/test` | 565–573 | Sends a test phone alert | `phoneNotifier.sendAlert()` | `PhoneNotifier.SendAlertAsync` in `Phone.cs` line 832 | Full |
| 21 | GET | `/api/attempts` | 574–576 | Returns all attempt records | `attempts.getAttempts()` | `AttemptEngine.GetAttempts` in `Attempts.cs` line 54 | Full |
| 22 | POST | `/api/focus` | 577–583 | Sets the focused project | `orchestra.setFocus()` | `Orchestrator.SetFocusAsync` in `Orchestrator.cs` line 912 | Full |
| 23 | GET | `/api/execution` | 584–590 | Returns the execution view for a project | `orchestra.snapshot()`, `orchestra.executionView()` | `Orchestrator.ExecutionView` in `Orchestrator.cs` line 938 | Full |
| 24 | POST | `/api/orchestrator/propose` | 591–616 | Proposes a new MegaTask with sub-tasks | `Plan.createTask()`, `orchestra.tick()`, roster validation | `Plan.CreateTask` in `Plan.cs`; `Orchestrator.TickAsync` in `Orchestrator.cs` line 909; MegaTask proposal validation is in `server.cjs` only; ~30 lines of validation glue | Partial — Plan mutation and tick exist; the propose validation and notebook write glue do not |
| 25 | POST | `/api/orchestrator/research/propose` | 617–621 | Dispatches a research job | `orchestra.dispatchResearch()` | `Orchestrator.DispatchResearchAsync` in `Orchestrator.Research.cs` line 9 | Full |
| 26 | POST | `/api/repository/commit` | 624–735 | Commits and optionally pushes via git, creates a PR via gh | `engine/project-workspace.cjs` `linkedWorkspace()`, `engine/pr-panel.cjs` `pullRequestTitle()`, `crewSection()`, `engine/push-email.cjs`, `orchestra.rememberPullRequest()` | `ProjectWorkspace.LinkedWorkspace` in `ProjectWorkspace.cs`; `PlanFile.PullRequestTitle` in `PlanFile.cs` line 90; `PlanFile.CrewSection` in `PlanFile.cs` line 104; `Orchestrator.RememberPullRequest` in `Orchestrator.PullRequests.cs` line 8; `PushEmail.PrivateEmailRefused`, `PushEmail.GithubNoreplyAsync`, `PushEmail.UseNoreplyAsync` in `PushEmail.cs`. The git spawn, push, and PR creation via `gh` (~90 lines of `server.cjs` glue) have no C# equivalent | Partial — workspace link, PR title, crew section, PR memory, and push-email logic all exist; git spawn, push, and `gh pr create` do not |
| 27 | GET | `/api/decisions` | 736–741 | Returns the decisions inbox (open and answered) | `orchestra.decisionsInbox()` | `Orchestrator.DecisionsInboxAsync` in `Orchestrator.Autonomy.cs` line 787 | Full |
| 28 | POST | `/api/decisions/answer` | 742–746 | Answers a decision question | `orchestra.answerDecision()` | `Orchestrator.AnswerDecision` in `Orchestrator.Autonomy.cs` line 705 | Full |
| 29 | POST | `/api/decisions/delegate` | 748–752 | Delegates a decision back to the lead | `orchestra.delegateDecision()` | `Orchestrator.DelegateDecision` in `Orchestrator.Autonomy.cs` line 758 | Full |
| 30 | POST | `/api/decisions/auto` | 754–765 | Toggles auto-decide for a project or the global default | `orchestra.setDecisionAuto()`, `orchestra.setDefaultDecisionAuto()` | `Orchestrator.SetDecisionAuto` in `Orchestrator.Autonomy.cs` line 770; `Orchestrator.SetDefaultDecisionAuto` line 778 | Full |
| 31 | GET | `/api/prs` | 766–784 | Lists pull requests for a project via `gh pr list` | `engine/pr-panel.cjs` `pullRequestPanel()`, `orchestra.pullRequestContext()` | `Orchestrator.PullRequestContext` in `Orchestrator.PullRequests.cs` line 31; `pullRequestPanel` function not found in C# — no PR listing via `gh` in the engine; ~80 lines | Partial — context exists; the `gh pr list` panel does not |
| 32 | POST | `/api/prs/resolve` | 785–794 | Resolves merge conflicts on a PR branch | `engine/pr-check.cjs` `resolveConflicts()` | `PrCheck.ResolveConflicts` in `PrCheck.cs` line 162 | Full |
| 33 | POST | `/api/prs/fix/stop` | 797–801 | Stops a background PR fix | `orchestra.stopPullRequestFix()` | not found in C# Engine — `StopPullRequestFix` does not exist | None |
| 34 | POST | `/api/prs/fix` | 804–808 | Starts a background PR fix (conflicts and failing checks) | `orchestra.fixPullRequest()` | not found in C# Engine — `FixPullRequest` does not exist; depends on `askModel` and worker spawning; ~40 lines | None |
| 35 | GET | `/api/provider-status` | 809–812 | Returns the status of AI provider status pages | `engine/provider-status.cjs` `providerStatus()` | `ProviderStatus.GetProviderStatusAsync` in `ProviderStatus.cs` line 41 | Full |
| 36 | GET | `/api/repository` | 813–817 | Inspects the git repository for a project | `orchestra.inspectRepository()` | `Orchestrator.InspectRepositoryAsync` in `Orchestrator.cs` line 924 | Full |
| 37 | GET | `/api/orchestrator` | 818–826 | Returns the orchestrator snapshot (with optional team scoping and read-only mode) | `orchestra.tick()` or `orchestra.snapshot()`, `providerModels.snapshot()` | `Orchestrator.TickAsync` / `Orchestrator.SnapshotAsync` in `Orchestrator.cs` lines 902/909; `ProviderModels` snapshot exists | Full |
| 38 | GET | `/api/orchestrator/activity-sessions` | 827–833 | Returns paginated activity sessions for a project | `orchestra.activitySessionPage()` | `Orchestrator.ActivitySessionPageAsync` in `Orchestrator.cs` line 928; `OrchestratorState.ActivitySessionPageAsync` line 1863 | Full |
| 39 | POST | `/api/models/refresh` | 835–843 | Refreshes model availability from CLI discovery | `syncAccounts()`, `providerModels.refresh()`, `orchestra.tick()` | Partial — `ProviderModels` refresh logic exists; `syncAccounts` outer loop not ported; ~15 lines of glue | Partial |
| 40 | POST | `/api/accounts` | 844–854 | Adds another account for a provider | `accountFolders.addAccount()`, `attachAccount()` | `AccountFolders.AddAccount` in `AccountFolders.cs`; the in-memory provider/model attachment in `server.cjs` lines 131–142 is not in C# | Partial — account creation exists; runtime provider attachment does not |
| 41 | GET | `/api/models/status` | 855 | Returns the provider-models discovery snapshot | `providerModels.snapshot()` | `ProviderModels` snapshot method exists | Full |
| 42 | POST | `/api/catalog/settings` | 856–862 | Updates catalog settings (enable/disable provider, show-all, all-models-enabled) | `orchestra.setCatalogSettings()` | `Orchestrator.SetCatalogSettings` / `SetCatalogSettingsAsync` in `Orchestrator.Team.cs` lines 179/212 | Full |
| 43 | GET | `/models.json` | 863 | Returns the full model list after initial sync | direct `models` array | no C# yet — the model list is held in `server.cjs` memory; ~1 line but depends on the catalog setup | None |
| 44 | POST | `/api/orchestrator/lead` | 864–871 | Sets the lead model for the orchestrator or a project | `orchestra.setOrchestrator()` | `Orchestrator.SetOrchestrator` / `SetOrchestratorAsync` in `Orchestrator.Team.cs` lines 45/54 | Full |
| 45 | POST | `/api/supervisor/settings` | 872–883 | Updates Supervisor settings (name, modelId, autoReview) | `orchestra.supervisorRequest('settings')` | `Orchestrator.SupervisorRequestAsync` in `Orchestrator.Autonomy.cs` line 677 | Full |
| 46 | POST | `/api/supervisor/ignore` | 872–883 | Ignores a Supervisor alert | `orchestra.supervisorRequest('ignore')` | `Orchestrator.SupervisorRequestAsync` in `Orchestrator.Autonomy.cs` line 677 | Full |
| 47 | POST | `/api/supervisor/ask` | 872–883 | Asks the Supervisor a question | `orchestra.supervisorRequest('ask')` | `Orchestrator.SupervisorRequestAsync` in `Orchestrator.Autonomy.cs` line 677 | Full |
| 48 | GET | `/api/skills` | 885 | Returns the skills overview for all installed CLIs | `engine/skills.cjs` `skillsOverview()` | `Skills.SkillsOverview` in `Skills.cs` line 83 | Full |
| 49 | POST | `/api/skills/open` | 886–893 | Opens a skill file or folder in the OS | `engine/skills.cjs` `pathToOpen()`, `openFolder()` / `openText()` | `Skills.PathToOpen` in `Skills.cs` exists; the OS `openFolder`/`openText` calls are injected and not in the engine | Partial — path resolution is Full; OS open is not |
| 50 | POST | `/api/project-tools` | 894–899 | Sets project-level tool overrides for a model | `orchestra.setProjectTools()` | `Orchestrator.SetProjectTools` / `SetProjectToolsAsync` in `Orchestrator.Team.cs` lines 298/334 | Full |
| 51 | POST | `/api/projects/tools` | 894–899 | Alias of `/api/project-tools` | same as above | same as above | Full |
| 52 | POST | `/api/orchestrator/ask/cancel` | 901–904 | Cancels an in-flight ask (chat message) | `orchestra.abortAsk()` | `Orchestrator.AbortAskAsync` in `Orchestrator.Ask.cs` line 261 | Full |
| 53 | GET | `/api/orchestrator/research/report` | 905–909 | Returns a research report by ID | `orchestra.researchReport()` | `Orchestrator.ResearchReport` in `Orchestrator.Research.cs` line 284 | Full |
| 54 | GET | `/` (and static files) | 396, 435–438 | Serves `chat.html`, `chat.css`, `chat-ui.js`, `work-summary.js`, `icon.svg`, `ship.svg` | `fs.readFile` on static files in `__dirname` | no C# yet — HTTP static file serving not in the engine | None |
| 55 | GET | `/advanced`, `/index.html`, `/orchestrator.html` | 435–438 | Redirects old screen URLs to `/` | HTTP 302 redirect | no C# yet | None |

---

## Coverage summary

**55 routes** in this range (lines 1–909).

| Coverage | Count | Routes |
|---|---|---|
| **Full** | 30 | #8 project-export, #9 project-import, #10 project-home, #13 settings/browser GET, #17–20 phone settings/ollama/test, #21 attempts, #22 focus, #23 execution, #25 research/propose, #27–30 decisions (all four), #32 prs/resolve, #35 provider-status, #36 repository, #37 orchestrator GET, #38 activity-sessions, #41 models/status, #42 catalog/settings, #44 orchestrator/lead, #45–47 supervisor/*, #48 skills, #50–51 project-tools, #52 ask/cancel, #53 research/report |
| **Partial** | 7 | #14 settings/browser POST (validation yes, file write no), #24 orchestrator/propose (plan mutation yes, validation glue no), #26 repository/commit (workspace link + PR title yes, git spawn/push/PR create no), #31 prs GET (context yes, gh panel no), #39 models/refresh (refresh yes, syncAccounts loop no), #40 accounts (creation yes, runtime attach no), #49 skills/open (path yes, OS open no) |
| **None** | 18 | #1–3 updates (all three), #4 plan, #5 app, #6 heartbeat, #7 quit, #11 notes, #12 planwharf/window, #15–16 settings GET/POST, #33 prs/fix/stop, #34 prs/fix, #43 models.json, #54 static files, #55 redirects |

---

## Shared machinery with no C# equivalent

1. **HTTP server, request queue, `enqueue`/`transaction`** — the single-writer serialisation of all notebook writes. The C# engine uses per-project gates in `Orchestrator`, but the global HTTP queue is not ported.
2. **`body()` request parsing** with size limits and caching — HTTP request handling is not in the engine.
3. **`version(plan)`** — the SHA-256 plan version hash used for optimistic concurrency (409 responses). No equivalent in C#.
4. **`RequestError`** — HTTP status-carrying error class. The engine throws `InvalidOperationException` instead.
5. **`readSettings()` / `setProjectsRoot()` / `createProjectFolder()`** — the settings file (`plan.json.settings.json`) I/O and project folder creation.
6. **`syncAccounts()` outer loop** — iterates all providers, calls each adapter's `account()`, refreshes on identity change. The inner pieces (`BindAccount`, `InvalidateAccountCache`) exist.
7. **`fetchPlans` default** — reads quota from each provider adapter. No C# equivalent.
8. **`defaultOpenFolder` / `defaultOpenText` / `defaultOpenUrl`** — OS-specific process launches for folders, text files, and URLs.
9. **Update manager** (`engine/app-updates.cjs`) — check, download, install updates. No C# equivalent.
10. **`appWindows`** — injected window management (heartbeat, focus, status). No C# equivalent.
11. **Static file serving and HTML page redirects** — the HTTP layer.
12. **Host/origin validation** — HTTP security check.
13. **Update-busy 503 rule** — rejects API calls during update installation.
14. **Startup sequencing gates** (`initialModelsSync`, `legacyClosed`) — route blocking during startup.

---

## Three heaviest gaps in this range

### 1. `POST /api/repository/commit` — git commit, push, and PR creation (lines 624–735, ~110 lines)

This route spawns `git` and `gh` as child processes to commit changes, push the branch, handle
GitHub's private-email refusal (the `push-email.cjs` module), and create a pull request with a
title and body derived from the work. The C# engine has `ProjectWorkspace.LinkedWorkspace`,
`PlanFile.PullRequestTitle`, `PlanFile.CrewSection`, and `Orchestrator.RememberPullRequest`,
but the core git/gh process spawning is not ported (the push-email logic IS ported in `PushEmail.cs`). This is the
largest single handler in the range and the one that most directly affects the owner's workflow
(the "Commit and push" button).

### 2. Update manager routes (lines 408–419, plus `engine/app-updates.cjs` ~120 lines)

Three routes (`GET /api/app/updates`, `POST /api/app/updates/check`, `POST /api/app/updates/install`)
depend on `engine/app-updates.cjs`, which checks a release server, downloads an archive, extracts it,
and replaces the running app after checkpointing all work. None of this is in the C# engine. The native
app (`NativeUpdater.cs`) has its own update path, so the gap may be filled by the native side rather
than the engine, but the routes themselves still need an answer.

### 3. PR fix and stop routes (lines 797–808, plus orchestrator background fix logic)

`POST /api/prs/fix` and `POST /api/prs/fix/stop` launch and cancel a background model-driven fix
for a pull request's conflicts and failing checks. These call `orchestra.fixPullRequest()` and
`orchestra.stopPullRequestFix()`, neither of which exists in the C# engine. The fix logic depends
on `askModel`, worker spawning, and the `PullRequestFixes` concurrent dictionary — all of which
are in the orchestrator's runtime, not the ported state. Estimated ~40 lines of JS in the
orchestrator plus the `pr-check.cjs` repair functions.
