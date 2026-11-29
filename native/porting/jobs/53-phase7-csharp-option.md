# Job 53 (phase 7): the native app runs the C# engine

## Goal

Phase 7 adds a second engine to the native app: the C# engine runs inside the
same process, with no HTTP server on the C# side. This sheet is the plan; job 54
builds it. While it is an option (one release at least), the owner tests with the
real AI programs (job 55), and what fails becomes a job before job 56. Job 56
makes C# the default and keeps Node as the fallback for one more release.

See [native/porting/PLAN.md](../PLAN.md) phase 7 and
[native/porting/README.md](../README.md) rules 1 to 12.

## How to read this sheet

Coverage words used by every table in this sheet:

- **Full** — the C# engine already has the domain operation. The future in-process
  adapter still turns the request into that call and returns the same JSON and
  status.
- **Partial** — a concrete domain or side-effect part remains outside the verified
  C# member. The table names what is missing.
- **None** — the decisive behaviour has no C# engine equivalent.

Line numbers are `server.cjs` lines at commit `647eb9c`. The six note files
under `native/porting/jobs/53-notes/` are the evidence behind the tables:
`calls-native.md`, `routes-a.md`, `routes-b.md`, `csharp-coverage.md`,
`interface-design.md`, `owner-test.md`.

## What the native app calls today

`ServerHost` (`native/Planwharf.Native/Core/ServerHost.cs`) is the only starter.
`FindNode` (line 59) looks for `node.exe` (Windows) or `node` in `node/` and
`node/bin/` under `AppContext.BaseDirectory`, then falls back to the name `node`
on `PATH`. `StartAsync` (line 67) runs that program with one argument, the full
path of `planwharf.cjs` in the app folder, working directory the app folder, no
window, stdout and stderr redirected. `FindAppFolder` (line 49) prefers
`<exe>/app` when that folder contains `planwharf.cjs`; otherwise it walks parents
until a folder contains both `planwharf.cjs` and `server.cjs`. The data folder is
resolved by `ResolveDataFolder` (line 23): an explicit constructor argument wins,
then the environment variable `PLANWHARF_DATA` (full path, trimmed), then
`DefaultDataFolder` (line 39).

Files under `native/Planwharf.Native/` that build no `/api` path: `App.cs`,
`Program.cs`, `Prefs.cs`, `ProjectDialog.cs`, `ChatModeBar.cs`,
`SavingModeBar.cs`, `ConfirmDialog.cs`, `DesktopAlerts.cs`, `Look.cs`,
`Palette.cs`, `Core/Markdown.cs`, `Core/TextRuns.cs`, `Core/CommitMessages.cs`,
`Core/PipelineView.cs`.

| Method and path | C# file and line | Screen or button | Response fields the app reads |
|---|---|---|---|
| `GET /api/orchestrator?readOnly=1` or `?x=1`, optional `&team=` | `PlanwharfApi.cs:29` (`SnapshotAsync`) | Every 2 s from `MainWindow.cs:220`; `?x=1` every fifth tick and on connect (`MainWindow.cs:224`); every 900 ms while a chat reply is pending (`MainWindow.Chat.cs:224`); after almost every button via `DoAsync` (`MainWindow.cs:1434`) | The whole JSON object (snapshot). See Snapshot fields in `calls-native.md` |
| `POST /api/app/quit` | `ServerHost.cs:118` or `:124` | Window shutdown, process exit, dispose (`App.cs:48`, `:50`) | Nothing (swallowed) |
| `POST /api/orchestrator/ask` | `PlanwharfApi.cs:33` (`AskAsync`) | Send button and Enter (`MainWindow.cs:166`, `:173`) | Nothing from this response; reply arrives on snapshot `asks` |
| `POST /api/orchestrator/chat-mode` | `PlanwharfApi.cs:36` (`SetChatModeAsync`) | Chat mode bar (`MainWindow.cs:147`) | Nothing |
| `POST /api/orchestrator/autonomy` | `PlanwharfApi.cs:38` (`SetAutonomyAsync`) | Let the crew do it (`MainWindow.cs:1485`); Stop the crew (`MainWindow.cs:1488`); Stop now (`MainWindow.Chat.cs:157`); Update now (`MainWindow.Settings.cs:527`) | Stop-now path reads `projects[].id`, `canStop` |
| `POST /api/orchestrator/stop` | `PlanwharfApi.cs:39` (`StopAsync`) | After stop-now autonomy post if `canStop` (`MainWindow.Chat.cs:163`); Stop the crew (`MainWindow.cs:1489`); Stop work (`MainWindow.cs:1500`); Update now (`MainWindow.Settings.cs:528`) | Nothing |
| `POST /api/orchestrator/mode` | `PlanwharfApi.cs:34` (`SetModeAsync`) | Let the crew do it when `mode` is not `auto` (`MainWindow.cs:1484`); Settings toggle (`MainWindow.Settings.cs:248`) | Nothing |
| `POST /api/orchestrator/approve` | `PlanwharfApi.cs:56` (`ApproveAsync`) | Approve and start (`MainWindow.cs:1491`) | Nothing |
| `POST /api/orchestrator/resume` | `PlanwharfApi.cs:47` (`ResumeOrAskAsync`) | Resume (`MainWindow.cs:1495`); second call after owner confirms (`MainWindow.cs:1498`) | `requiresConfirmation`, `diff.changes` (409 is not an error); second call reads nothing |
| `POST /api/orchestrator/reset` | `PlanwharfApi.cs:55` (`DropWorkAsync`) | Drop stopped work (`MainWindow.cs:1465`) | Nothing |
| `POST /api/orchestrator/add-to-work` | `PlanwharfApi.cs:195` (`AddToWorkAsync`) | Add to this work (`MainWindow.Chat.cs:411`) | Nothing |
| `POST /api/orchestrator/crew` | `PlanwharfApi.cs:184` (`ChangeStepModelAsync`) | Step model menu (`MainWindow.cs:1441`) | Nothing |
| `POST /api/supervisor/ignore` | `PlanwharfApi.cs:191` (`IgnoreAlertAsync`) | Ignore on a supervisor alert (`MainWindow.cs:419`) | Nothing |
| `POST /api/providers/policy` | `PlanwharfApi.cs:95` (`SetWorksUnaskedAsync`) | Before the lead answers (`MainWindow.Chat.cs:202`); Team chip (`MainWindow.Team.cs:101`) | Nothing |
| `GET /api/plan` (for save-goal) | `PlanwharfApi.cs:200` inside `SaveGoalAsync` | Let the crew do it (`MainWindow.cs:1481`); Use my message as the goal (`MainWindow.Chat.cs:299`) | `version` only |
| `POST /api/revisions` | `PlanwharfApi.cs:201` | Same two buttons, after the GET | Nothing |
| `POST /api/models/roles` (bench) | `PlanwharfApi.cs:89` via `BenchAsync` | Bench this model (`MainWindow.Chat.cs:183`, `MainWindow.Team.cs:248`) | Nothing |
| `POST /api/orchestrator/saving-mode` | `PlanwharfApi.cs:37` (`SetSavingModeAsync`) | Saving bar (`MainWindow.Team.cs:26`) | Nothing |
| `POST /api/orchestrator/lead` | `PlanwharfApi.cs:168` via `SetLeadAsync` | Lead menu in Team (`MainWindow.Team.cs:40`); welcome-card lead menu (`MainWindow.Chat.cs:497`) | Nothing |
| `POST /api/orchestrator/lead-allowed` | `PlanwharfApi.cs:173` (`SetLeadAllowedAsync`) | Lead chip (`MainWindow.Team.cs:238`) | Nothing |
| `POST /api/models/roles` (build/verify) | `PlanwharfApi.cs:176` via `SetRolesAsync` | Build chip and Verify chip (`MainWindow.Team.cs:241`, `:361`) | Nothing |
| `POST /api/models/roles/many` | `PlanwharfApi.cs:180` (`SetRolesForManyAsync`) | All and None under Find models (`MainWindow.Team.cs:169`) | Nothing |
| `POST /api/catalog/settings` | `PlanwharfApi.cs:93` (`SetProviderEnabledAsync`) | On / Off on an AI tool (`MainWindow.Team.cs:97`) | Nothing |
| `POST /api/accounts` | `PlanwharfApi.cs:97` (`AddAccountAsync`) | Add another account (`MainWindow.Team.cs:103`) | `signInCommand` |
| `POST /api/models/refresh` | `PlanwharfApi.cs:96` (`RefreshModelsAsync`) | Look for models again (`MainWindow.Team.cs:119`) | Nothing |
| `POST /api/providers/connections` | `PlanwharfApi.cs:108` via `AddConnectionAsync` | Connect on the API form (`MainWindow.Team.cs:212`) | Nothing |
| `POST /api/projects/tools` | `PlanwharfApi.cs:113`–`:114` via `SetToolsAsync` | Settings advanced Tools toggles (`MainWindow.Settings.cs:237`); Team Limit and tools with `modelId` (`MainWindow.Team.cs:261`); Turn on {tool} (`MainWindow.Chat.cs:422`) | Nothing |
| `POST /api/models/quota-limit` | `PlanwharfApi.cs:125`–`:131` | Limit editor: Save, No limit, Reset for a model (`MainWindow.Team.cs:302`, `:305`, `:317`) or the company (`:298`, `:311`, `:323`); No limit chip (`:350`) | Nothing |
| `GET /api/orchestrator/auto-switch` | `PlanwharfApi.cs:121` (`AutoSwitchAsync`) | Settings opens (`MainWindow.Settings.cs:42`); Check for updates; Read again | `enabled`, `thresholdPercent`, `fiveHourPercent`, `weeklyPercent` |
| `POST /api/orchestrator/auto-switch` | `PlanwharfApi.cs:123` (`SetAutoSwitchAsync`) | Switch (`MainWindow.Settings.cs:279`); Save (`MainWindow.Settings.cs:286`) | Same four fields |
| `GET /api/settings` | `PlanwharfApi.cs:74`–`:75` (`ProjectsRootAsync`, `SettingsAsync`) | Settings open (`MainWindow.Settings.cs:40`–`:41`); after save (`:154`) | `projectsRoot`, `keepWorkPlan` |
| `POST /api/settings` | `PlanwharfApi.cs:76`–`:77` (`SetProjectsRootAsync`, `SetKeepWorkPlanAsync`) | Save under New projects (`MainWindow.Settings.cs:154`); Keep the work plan switch (`:162`) | `projectsRoot` save GETs again; `keepWorkPlan` save reads `keepWorkPlan` |
| `GET /api/skills` | `PlanwharfApi.cs:143` (`SkillsAsync`) | Settings open (`MainWindow.Settings.cs:43`); Read again | `programs` array |
| `POST /api/skills/open` | `PlanwharfApi.cs:144` (`OpenSkillsAsync`) | Open skills folder, Edit instructions, Open settings file (`MainWindow.Settings.cs:315`) | `path` |
| `POST /api/decisions/auto` | `PlanwharfApi.cs:139`–`:141` (`SetDecisionAutoAsync`, `SetDefaultDecisionAutoAsync`) | Decisions panel toggle (`MainWindow.cs:1084`); Settings advanced toggle (`MainWindow.Settings.cs:264`) | Nothing |
| `GET /api/plan` (for projects) | `PlanwharfApi.cs:58` via `PlanVersionAsync` | Before create, set place, import, start over, remove | `version` only |
| `POST /api/projects` | `PlanwharfApi.cs:69` via `CreateProjectAsync` | New project (`MainWindow.cs:1450`) | `plan.projects` last item `project.id` |
| `POST /api/place` | `PlanwharfApi.cs:85` via `SetPlaceAsync` | Save on This project (`MainWindow.Settings.cs:133`) | Nothing |
| `GET /api/project-export?projectId=` | `PlanwharfApi.cs:147` (`ExportProjectAsync`) | Save project file (`MainWindow.Settings.cs:573`) | Raw response text |
| `POST /api/project-import` | `PlanwharfApi.cs:153` via `ImportProjectAsync` | Open a project file (`MainWindow.Settings.cs:592`) | `projectId`, `continue` |
| `POST /api/start-over` | `PlanwharfApi.cs:158` (`StartOverAsync`) | Start over (`MainWindow.Settings.cs:337`) | Nothing |
| `POST /api/remove-project` | `PlanwharfApi.cs:159` (`RemoveProjectAsync`) | Remove project (`MainWindow.Settings.cs:345`) | Nothing |
| `GET /api/decisions` | `PlanwharfApi.cs:133` (`DecisionsAsync`) | Decisions opens (`MainWindow.cs:268`); after answer or delegate | `openCount`, `open`, `answered` with item fields |
| `POST /api/decisions/answer` | `PlanwharfApi.cs:135` (`AnswerDecisionAsync`) | Yes, No, Send, Change answer (`MainWindow.cs:1178`, `:1270`, `:718`) | Nothing |
| `POST /api/decisions/delegate` | `PlanwharfApi.cs:137` (`DelegateDecisionAsync`) | Let the lead decide (`MainWindow.cs:1196`, `:725`) | Nothing |
| `GET /api/prs?projectId=&state=&author=&offset=` | `MainWindow.cs:810` | Pull requests opens (`MainWindow.cs:267`); state/author chips; More; every 8 s while `fixing` | `ok`, `reason`, `items`, `more`, `missing`, `state`, `author`, `summary.*` |
| `POST /api/prs/fix` | `MainWindow.cs:869` | Fix in the background (`MainWindow.cs:972`) | Nothing |
| `POST /api/prs/fix/stop` | `MainWindow.cs:857` | Stop the fix (`MainWindow.cs:979`) | Nothing |
| `GET /api/provider-status` | `MainWindow.cs:780` | Usage opens (`MainWindow.cs:266`) | `status` array: `up`, `name`, `note` |
| `GET /api/repository?projectId=` optional `&refresh=1` | `PlanwharfApi.cs:188` (`RepositoryAsync`) | Work card (`MainWindow.cs:341`); Files (`MainWindow.cs:265`); Settings (`MainWindow.Settings.cs:46`); Check again (`MainWindow.cs:1397`) | `repository`: `local.git`, `local.uncommitted`, `local.changes`, `comparison.ahead`, `local.exists`, `local.branch`, `checkedAt`, `local.originRepository` |
| `POST /api/repository/commit` | `PlanwharfApi.cs:190` (`CommitAsync`) | Commit, Commit and push, Push N commits (`MainWindow.cs:687`, `:998`) | `pushed`, `commit`, `branch`, `prUrl` |
| `GET /api/settings/phone` | `PlanwharfApi.cs:116` (`PhoneSettingsAsync`) | Settings open (`MainWindow.Settings.cs:45`) | `ntfy.*`, `telegram.*`, `ollama.*` |
| `POST /api/settings/phone` | `PlanwharfApi.cs:117` (`SetPhoneSettingsAsync`) | Save Phone settings (`MainWindow.Settings.cs:480`); Unpair; New code | Same fields as GET |
| `POST /api/settings/phone/ollama` | `PlanwharfApi.cs:119` (`ProbeOllamaAsync`) | Test local model (`MainWindow.Settings.cs:490`) | `ok`, `installed` |
| `POST /api/settings/phone/test` | `PlanwharfApi.cs:118` (`TestPhoneAlertAsync`) | Send test alert (`MainWindow.Settings.cs:499`) | `result.ntfy`, `result.telegram`, each `ok` |
| `GET /api/app/updates` | `PlanwharfApi.cs:161` (`UpdatesAsync(false)`) | Settings open (`MainWindow.Settings.cs:44`) | `state`, `updateFailed`, `reason`, `available`, `latestVersion`, `currentVersion`, `releaseUrl` |
| `POST /api/app/updates/check` | `PlanwharfApi.cs:161` (`UpdatesAsync(true)`) | Check for updates (`MainWindow.Settings.cs:362`) | Same fields as GET |

55 distinct method-and-path pairs from the running app. `GET /api/plan` and
`POST /api/models/roles` each appear as two rows because the call sites and
bodies differ.

## The shared machinery of server.cjs

These functions and patterns in `server.cjs` lines 1–396 are used by many
routes. The C# side must reproduce them all for the engine to answer the same
requests.

| Machinery | JS lines | What it does | C# equivalent | Coverage |
|---|---|---|---|---|
| `readPlan(file)` | 31–36 | Reads the notebook JSON, ensures the default notebook exists, validates with `Plan.validate` | `NotebookFile.EnsureDefaultNotebook` in `NotebookFile.cs` + `Plan.Validate` in `Plan.cs` (via `PlanFile.cs` and `NotebookFile.cs`) | Partial — the pieces exist but `readPlan` as a composed function is not a single C# method |
| `writePlan(file, plan)` | 60–74 | Writes JSON to a temp file with `fsync`, then atomic-renames to the target using `replaceNotebook` | `AtomicRename.RenameWithRetry` in `AtomicRename.cs` handles the retry; no single `writePlan` equivalent assembles temp + sync + rename | Partial — retry logic exists, but the full write-sync-rename-cleanup sequence is not composed |
| `replaceNotebook` / `replaceNotebookOnce` | 38–59 | Serialises concurrent renames on the same target, retries EPERM/EBUSY/EACCES up to 20 times, falls back to `copyFile` | `AtomicRename.RenameWithRetry` retries 12 times. No serial queue per target; no `copyFile` fallback | Partial — retry exists, queue and fallback do not |
| `body(request, maxBytes, tooLarge)` | 75–87 | Reads the request body as JSON, enforces a size limit (default 64 KB), caches parsed bodies, throws `RequestError(413)` or `RequestError(400)` | no C# yet — the HTTP layer is not ported | None |
| `RequestError(status, message)` | 27–29 | Custom error class carrying an HTTP status code | no C# yet — HTTP error mapping is not ported | None |
| `version(plan)` | 25–26 | SHA-256 hash of the notebook JSON (without `home` fields) used as an ETag for optimistic concurrency | no C# yet — no plan version hash function in the engine | None |
| `enqueue(work)` / `transaction` | 228–236 | Single-writer queue using `AsyncLocalStorage`; all notebook writes are serialised; re-entrant when already inside a transaction | no C# yet — the C# engine methods use their own locking (per-project gate in `Orchestrator`) but there is no equivalent of the global HTTP request queue | None |
| `readSettings()` / `setProjectsRoot()` | 194–212 | Reads/writes `plan.json.settings.json` with `projectsRoot` and `keepWorkPlan` | no C# yet — settings file I/O is not in the engine | None |
| `createProjectFolder(name)` | 213–227 | Sanitises a project name (NFKC, illegal/CON-style names), creates a folder under `projectsRoot` with collision avoidance | no C# yet | None |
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

## The call inventory: server.cjs lines 397 to 909

Every handler from the request callback (line 397) through `GET /api/orchestrator/research/report` (lines 905–909). One row is one method and one path. A shared `if` stays one block, and each path in it has its own row. Query keys are the ones the handler reads. C# files are under `native/Planwharf.Engine/` unless a cell names `native/Planwharf.Native/`. A Partial or None cell names the missing JavaScript and its size. A size already listed in the shared-machinery table is not a second copy.

| # | Method | Path | JS lines | What it does | JavaScript it calls | C# answer | Coverage |
|---|---|---|---|---|---|---|---|
| 1 | GET | `/api/app/updates` | 408 | Returns the update snapshot and how many tasks are still active. | Injected `updates.snapshot()` and `updateActiveCount`. The manager is `createUpdateManager` in `engine/app-updates.cjs`. | no C# yet. `NativeUpdater.CheckAsync`, `DownloadAsync` and `RunAsync` in `native/Planwharf.Native/Core/NativeUpdater.cs` update the native app and do not answer this route. Missing: `engine/app-updates.cjs`, 149 lines, shared with rows 2 and 3. This handler is 1 line. | None |
| 2 | POST | `/api/app/updates/check` | 409–413 | Checks for a newer release and returns that snapshot plus the active-task count. Rejects a body that is not an empty object. | `body`, `updates.check()` from `engine/app-updates.cjs`, `updateActiveCount` | no C# yet. Same 149-line `engine/app-updates.cjs` as row 1, not a second copy. This handler is 5 lines. | None |
| 3 | POST | `/api/app/updates/install` | 414–419 | Installs a pending update, or returns 409 when tasks are still running and the owner has not confirmed. | `body`, `enqueue`, `updates.install()` from `engine/app-updates.cjs` | no C# yet. Same 149-line module as row 1. This handler is 6 lines. | None |
| 4 | GET | `/advanced` | 435–439, shared with rows 5–7 | Redirects the old screen address to `/`. | `response.writeHead(302)` | no C# yet. The block is 5 lines and only sends a redirect. Phase 7 has no HTTP server in C#, so this is not engine work. | None |
| 5 | GET | `/index.html` | 435–439, shared with rows 4, 6 and 7 | Redirects the old screen address to `/`. | Same 302 as row 4 | no C# yet. Same 5-line block as row 4. | None |
| 6 | GET | `/orchestrator.html` | 435–439, shared with rows 4, 5 and 7 | Redirects the old screen address to `/`. | Same 302 as row 4 | no C# yet. Same 5-line block as row 4. | None |
| 7 | GET | `/` with query key `watch`, `view` or `window` | 435–439, shared with rows 4–6 | Redirects to `/` when any of those query keys is present. The values are not read. | Same 302 as row 4 | no C# yet. Same 5-line block as row 4. `routes-a.md` does not list this path. | None |
| 8 | GET | `/api/plan` | 440–443 | Returns the notebook and its version hash. | `readPlan`, `version` | no C# yet. `NotebookFile.EnsureDefaultNotebook` and `Plan.Validate` read a notebook. Nothing computes the `version` hash. The hash is the shared function at lines 25–26 (2 lines), already listed above. This handler is 4 lines. | None |
| 9 | GET | `/api/app` | 444 | Returns the app version, notebook path, attempts folder, process id and open views. | Injected `updates.version()` and `appWindows.status()` (`engine/app-windows.cjs` when the shell supplies it) | no C# yet. This handler is 1 line. Window status stays with the native app (`engine/app-windows.cjs` is 96 lines and is not an engine port). | None |
| 10 | POST | `/api/app/heartbeat` | 445–449 | Records a view heartbeat (`planwharf` or `orchestrator`) and returns focus. | `body`, injected `appWindows.heartbeat()` | no C# yet. This handler is 5 lines. The native app is the window, so this is not engine work. | None |
| 11 | POST | `/api/app/quit` | 450–455 | Answers 200 and then calls the injected quit. Returns 409 when no quit callback was given. | Injected `quitApp` | no C# yet. This handler is 6 lines. Process exit stays with the native app. | None |
| 12 | GET | `/api/project-export?projectId=` | 456–466 | Exports one project as a JSON download, including execution data and the current model settings. | `readPlan`, `orchestra.snapshot`, `orchestra.executionView`, `exportProject` in `engine/project-export.cjs` | `ProjectExport.ExportProject` in `ProjectExport.cs` | Full |
| 13 | POST | `/api/project-import` | 467–485 | Imports a project bundle when the version matches, checks the folder, saves the notebook and restores execution. | `body` (4 MB limit), `enqueue`, `readPlan`, `version`, `importProject` in `engine/project-export.cjs`, `assertFolder` (lines 106–111), `Plan.validate`, `save`, `orchestra.restoreImported` | `ProjectExport.ImportProject` in `ProjectExport.cs`; `Orchestrator.RestoreImported` in `Orchestrator.cs`; `Plan.Validate` in `Plan.cs`. The version check is the shared hash, not a second gap. | Full |
| 14 | POST | `/api/project-home` | 486–528, shared with row 15 | Returns the project home (git, files, revision diff, visit baseline). When `visit` is true, also stores `lastVisit` on the notebook. | `body` (1 MB), `readPlan`, `projectHome` in `engine/project-home.cjs`, `orchestra.snapshot`, `enqueue`, `save` | `ProjectHome.GetProjectHomeAsync` in `ProjectHome.cs` reads `lastVisit` and does not write it. `Orchestrator.HomeAsync` in `Orchestrator.cs` calls that method. Missing: the visit write at lines 496–502 (7 lines). | Partial |
| 15 | POST | `/api/notes` | 486–528, shared with row 14 | Adds, deletes, pins or sets the AI flag on a project note, then saves the notebook. | `body` (64 KB), `enqueue`, `readPlan`, `save`, `crypto.randomUUID` | no C# yet. The note fields live on the notebook. The add, delete, pin and relevance changes are only lines 509–526 (18 lines). | None |
| 16 | POST | `/api/planwharf/window` | 529–532 | Builds the local page URL and asks the host to open a Planwharf window. | Injected `openPlanWindow` | no C# yet. This handler is 4 lines. The native app is the window, so this is not engine work. | None |
| 17 | GET | `/api/settings/browser` | 533 | Returns the saved browser choice and the browsers found on this computer. | `readBrowserPreference`, `detectBrowsers` in `engine/browser-settings.cjs` | `BrowserSettings.ReadBrowserPreference` and `BrowserSettings.DetectBrowsers` in `BrowserSettings.cs` | Full |
| 18 | POST | `/api/settings/browser` | 534–540 | Checks the browser choice and writes `planFile.browser.json`. | `body`, `validateBrowser` in `engine/browser-settings.cjs`, `enqueue`, `writePlan`, `detectBrowsers` | `BrowserSettings.ValidateBrowser` in `BrowserSettings.cs`. Missing: the one write of `planFile.browser.json` (line 538). The write sequence is shared `writePlan` (lines 60–74), already listed above. | Partial |
| 19 | GET | `/api/settings` | 541 | Returns `projectsRoot` and `keepWorkPlan`. | `readSettings` | no C# yet. This handler is 1 line. The missing read is shared `readSettings` (lines 194–212, 19 lines with `setProjectsRoot`), already listed above. | None |
| 20 | POST | `/api/settings` | 542–552 | Updates `projectsRoot`, `keepWorkPlan`, or both, and returns the saved settings. | `body`, `enqueue`, `setProjectsRoot`, `readSettings`, `writePlan` | no C# yet. This handler is 11 lines. The missing file work is the same shared settings pair at lines 194–212. | None |
| 21 | GET | `/api/settings/phone` | 553–555 | Returns the phone notification settings. | `phoneNotifier.getSettings()` from `engine/phone.cjs` | `PhoneNotifier.GetSettings` in `Phone.cs` | Full |
| 22 | POST | `/api/settings/phone` | 556–561 | Saves phone notification settings, including a replacement Telegram token when one is sent. | `body`, `phoneNotifier.updateSettings()` from `engine/phone.cjs` | `PhoneNotifier.UpdateSettings` in `Phone.cs` | Full |
| 23 | POST | `/api/settings/phone/ollama` | 562–564 | Asks the local Ollama server whether phone voice can use it. | `phoneNotifier.probeOllama()` from `engine/phone.cjs` | `PhoneNotifier.ProbeOllamaAsync` in `Phone.cs` | Full |
| 24 | POST | `/api/settings/phone/test` | 565–573 | Sends a test phone alert and returns 502 when the send reports failure. | `phoneNotifier.sendAlert()` from `engine/phone.cjs` | `PhoneNotifier.SendAlertAsync` in `Phone.cs` | Full |
| 25 | GET | `/api/attempts` | 574–576 | Returns the attempt records. | `attempts.getAttempts()` from `engine/attempts.js` | `AttemptEngine.GetAttempts` in `Attempts.cs` | Full |
| 26 | POST | `/api/focus` | 577–583 | Sets the focused project. The body may contain only `projectId`. | `body`, `enqueue`, `orchestra.setFocus` | `Orchestrator.SetFocusAsync` in `Orchestrator.cs` | Full |
| 27 | GET | `/api/execution?projectId=` | 584–590 | Returns the execution view after refreshing that project's snapshot. Unknown projects get 404. | `readPlan`, `enqueue`, `orchestra.snapshot`, `orchestra.executionView` | `Orchestrator.SnapshotAsync` and `Orchestrator.ExecutionView` in `Orchestrator.cs` | Full |
| 28 | POST | `/api/orchestrator/propose` | 591–616 | Checks a MegaTask proposal against that project's roster, writes it onto the notebook and ticks. | `body` (1 MB), `enqueue`, `readPlan`, `orchestra.withTeam`, `orchestra.snapshot`, `Plan.createTask` in `plan.js`, `save`, `orchestra.tick` | `Plan.CreateTask` in `Plan.cs` and `Orchestrator.TickAsync` in `Orchestrator.cs`. `Orchestrator.WithTeam` exists. Missing: the proposal checks and the `proposedSubTasks` write in this handler (26 lines, 591–616). | Partial |
| 29 | POST | `/api/orchestrator/research/propose` | 617–622 | Dispatches a research job and returns 201. | `body`, `enqueue`, `orchestra.dispatchResearch` | `Orchestrator.DispatchResearchAsync` in `Orchestrator.Research.cs` | Full |
| 30 | POST | `/api/repository/commit` | 624–735 | Commits the project folder when it has changes, and on push also publishes the branch and opens or reuses a pull request. Refuses a push of the default branch. | `body`, `readPlan`, `orchestra.snapshot`, `linkedWorkspace` in `engine/project-workspace.cjs`, `spawn('git')`, `spawn('gh')`, `privateEmailRefused`, `githubNoreply` and `useNoreply` in `engine/push-email.cjs`, `pullRequestTitle` and `crewSection` in `engine/plan-file.cjs`, `orchestra.rememberPullRequest` | `ProjectWorkspace.LinkedWorkspace` in `ProjectWorkspace.cs`; `PlanFile.PullRequestTitle` and `PlanFile.CrewSection` in `PlanFile.cs`; `PushEmail.PrivateEmailRefused`, `PushEmail.GithubNoreplyAsync` and `PushEmail.UseNoreplyAsync` in `PushEmail.cs`; `Orchestrator.RememberPullRequest` in `Orchestrator.PullRequests.cs`. Missing: the git commit, git push and `gh pr view` / `gh pr create` sequence in this handler (112 lines, 624–735). | Partial |
| 31 | GET | `/api/decisions` | 736–741 | Returns the open and answered decisions. | `orchestra.decisionsInbox` | `Orchestrator.DecisionsInboxAsync` in `Orchestrator.Autonomy.cs` | Full |
| 32 | POST | `/api/decisions/answer` | 742–747 | Records the owner's answer to one decision. | `body`, `orchestra.answerDecision` | `Orchestrator.AnswerDecision` in `Orchestrator.Autonomy.cs` | Full |
| 33 | POST | `/api/decisions/delegate` | 748–753 | Hands one decision back to the lead. | `body`, `orchestra.delegateDecision` | `Orchestrator.DelegateDecision` in `Orchestrator.Autonomy.cs` | Full |
| 34 | POST | `/api/decisions/auto` | 754–765 | Turns auto-decide on or off for one project, or changes the default when `defaultEnabled` is sent instead. | `body`, `orchestra.setDecisionAuto`, `orchestra.setDefaultDecisionAuto` | `Orchestrator.SetDecisionAuto` and `Orchestrator.SetDefaultDecisionAuto` in `Orchestrator.Autonomy.cs` | Full |
| 35 | GET | `/api/prs?projectId=&state=&author=&offset=` | 766–784 | Lists pull requests for the project folder. `state` defaults to `open`, `author` to `all`, `offset` to 0. A project with no folder returns a message, not an error status. | `readPlan`, `orchestra.pullRequestContext`, `pullRequestPanel` in `engine/pr-panel.cjs` | `Orchestrator.PullRequestContext` in `Orchestrator.PullRequests.cs`. Missing: `pullRequestPanel` and the rest of `engine/pr-panel.cjs` (212 lines). This handler is 19 lines. | Partial |
| 36 | POST | `/api/prs/resolve` | 785–795 | Resolves merge conflicts on one pull request. Returns 409 when the resolve reports failure. | `body`, `readPlan`, `resolveConflicts` in `engine/pr-check.cjs` | `PrCheck.ResolveConflicts` in `PrCheck.cs` | Full |
| 37 | POST | `/api/prs/fix/stop` | 797–802 | Stops a background pull-request fix. Returns 409 when no matching fix is running. | `body`, `orchestra.stopPullRequestFix` | no C# yet. No `StopPullRequestFix` member. Missing: `stopPullRequestFix` in `engine/orchestrator.js` lines 4825–4832 (8 lines). This handler is 6 lines. | None |
| 38 | POST | `/api/prs/fix` | 804–808 | Starts a background fix for one pull request's conflicts and failing checks. Returns 409 when the start is refused. | `body`, `orchestra.fixPullRequest` | no C# yet. No `FixPullRequest` member. Missing: `failingChecksWork` (lines 4661–4671, 11 lines) and `fixPullRequest` (lines 4672–4823, 152 lines) in `engine/orchestrator.js`, 163 lines together. This handler is 5 lines. | None |
| 39 | GET | `/api/provider-status` | 809–812 | Returns the status of the AI providers' public status pages. | `providerStatus` in `engine/provider-status.cjs` | `ProviderStatus.GetProviderStatusAsync` in `ProviderStatus.cs` | Full |
| 40 | GET | `/api/repository?projectId=&refresh=` | 813–817 | Reads the git repository for the project. `refresh=1` forces a new read. | `orchestra.inspectRepository` | `Orchestrator.InspectRepositoryAsync` in `Orchestrator.cs` | Full |
| 41 | GET | `/api/orchestrator?team=&readOnly=` | 818–826 | Returns the orchestrator snapshot. `readOnly=1` uses the last snapshot; otherwise the handler ticks inside the queue. `team` scopes the roster. The handler also attaches `providerModels` and the `modelsChecking` flag. | `orchestra.withTeam`, `orchestra.snapshot` or `orchestra.tick` inside `enqueue`, `providerModels.snapshot` | `Orchestrator.WithTeam`, `Orchestrator.SnapshotAsync` and `Orchestrator.TickAsync` in `Orchestrator.cs`; `IProviderModelsInstance.Snapshot` from `ProviderModels.CreateProviderModels` in `ProviderModels.cs`. The `modelsChecking` flag is the startup gate already listed above. | Full |
| 42 | GET | `/api/orchestrator/activity-sessions?projectId=&offset=&limit=` | 827–834 | Returns one page of activity sessions. Any other query key is rejected. `limit` must be from 1 to 24. | `readPlan`, `orchestra.activitySessionPage` | `Orchestrator.ActivitySessionPageAsync` in `Orchestrator.cs`, which calls `OrchestratorState.ActivitySessionPageAsync` | Full |
| 43 | POST | `/api/models/refresh` | 835–843 | Syncs accounts, refreshes discovered models, ticks, and returns the snapshot with `providerModels` attached. | `syncAccounts`, `providerModels.refresh`, `orchestra.tick`, `orchestra.snapshot`, `providerModels.snapshot` | `IProviderModelsInstance.RefreshAsync` and `Snapshot` in `ProviderModels.cs`; `Orchestrator.TickAsync` and `SnapshotAsync` in `Orchestrator.cs`. `Orchestrator.BindAccount` and `InvalidateAccountCache` exist. Missing: the `syncAccounts` loop (lines 147–176, 30 lines), already listed above. This handler is 9 lines. | Partial |
| 44 | POST | `/api/accounts` | 844–854 | Adds another account for a provider, clones that provider's models into the live list, and returns the sign-in command. | `body`, `accountFolders.addAccount` in `engine/account-folders.cjs`, `attachAccount` (lines 131–142), `orchestra.snapshot` | `AccountFolders.AddAccount` in `AccountFolders.cs`. Missing: `attachAccount` (lines 131–142, 12 lines), the in-memory provider and model clone. This handler is 11 lines. | Partial |
| 45 | GET | `/api/models/status` | 855 | Returns the model-discovery snapshot. | `providerModels.snapshot` | `IProviderModelsInstance.Snapshot` in `ProviderModels.cs` | Full |
| 46 | POST | `/api/catalog/settings` | 856–862 | Turns a provider on or off, and saves show-all and all-models-enabled when those booleans are sent. | `body`, `enqueue`, `orchestra.setCatalogSettings` | `Orchestrator.SetCatalogSettingsAsync` and `Orchestrator.SetCatalogSettings` in `Orchestrator.Team.cs` | Full |
| 47 | GET | `/models.json` | 863 | Waits for the startup model sync, then returns the live model array. | `initialModelsSync`, the in-memory `models` array | no C# yet. `ProviderCatalog.LoadCatalog` in `ProviderCatalog.cs` loads a catalog document. It does not return this array after saved connections and `attachAccount` clones are added (that assembly is lines 119–143, shared with row 44). This handler is 1 line. | None |
| 48 | POST | `/api/orchestrator/lead` | 864–871 | Sets the lead model for the whole crew or for one project, and returns the snapshot. | `body`, `orchestra.setOrchestrator` | `Orchestrator.SetOrchestratorAsync` and `Orchestrator.SetOrchestrator` in `Orchestrator.Team.cs` | Full |
| 49 | POST | `/api/supervisor/settings` | 872–884, shared with rows 50 and 51 | Saves the supervisor name, model and auto-review flag. | `body` (16 KB), `orchestra.supervisorRequest('settings')` | `Orchestrator.SupervisorRequestAsync` in `Orchestrator.Autonomy.cs` | Full |
| 50 | POST | `/api/supervisor/ignore` | 872–884, shared with rows 49 and 51 | Ignores one supervisor alert. | `body`, `orchestra.supervisorRequest('ignore')` | `Orchestrator.SupervisorRequestAsync` in `Orchestrator.Autonomy.cs` | Full |
| 51 | POST | `/api/supervisor/ask` | 872–884, shared with rows 49 and 50 | Asks the supervisor a question. | `body`, `orchestra.supervisorRequest('ask')` | `Orchestrator.SupervisorRequestAsync` in `Orchestrator.Autonomy.cs` | Full |
| 52 | GET | `/api/skills` | 885 | Returns the skills overview for each installed CLI. | `skills.skillsOverview` in `engine/skills.cjs` | `Skills.SkillsOverview` in `Skills.cs` | Full |
| 53 | POST | `/api/skills/open` | 886–893 | Resolves a skill file or folder and opens it with the operating system. | `body`, `skills.pathToOpen` in `engine/skills.cjs`, `openFolder` or `openText` | `Skills.PathToOpen` in `Skills.cs`. Missing: the OS open. The call is line 891 in this 8-line handler. `defaultOpenFolder` and `defaultOpenText` are lines 88–100 (13 lines). `defaultOpenUrl` is lines 101–105 and this route does not call it. The three are already listed above, and the app keeps them. | Partial |
| 54 | POST | `/api/project-tools` | 894–900, shared with row 55 | Saves project tool overrides, optionally for one model. | `body`, `orchestra.setProjectTools` | `Orchestrator.SetProjectToolsAsync` and `Orchestrator.SetProjectTools` in `Orchestrator.Team.cs` | Full |
| 55 | POST | `/api/projects/tools` | 894–900, shared with row 54 | Same handler as `/api/project-tools`. | `body`, `orchestra.setProjectTools` | Same members as row 54 | Full |
| 56 | POST | `/api/orchestrator/ask/cancel` | 901–904 | Cancels the in-flight chat reply for a project, or the current one when no project is sent. | `body`, `orchestra.abortAsk` | `Orchestrator.AbortAskAsync` in `Orchestrator.Ask.cs` | Full |
| 57 | GET | `/api/orchestrator/research/report?id=` | 905–909 | Returns one research report. An unknown id gets 404. | `orchestra.researchReport` | `Orchestrator.ResearchReport` in `Orchestrator.Research.cs` | Full |

57 routes in this range: 31 Full, 8 Partial, 18 None. The next half continues at 58.

Path strings in this range that are not rows: the startup gate at lines 423–433 names `POST /api/orchestrator/approve`, `POST /api/orchestrator/resume`, `POST /api/orchestrator/add-to-work`, `POST /api/orchestrator/start`, `POST /api/orchestrator/ask`, `POST /api/orchestrator/research/approve` and `POST /api/orchestrator/research/resume`. Their handlers start at lines 1050, 1058, 1067, 1159, 919, 910 and 910. The same gate also names `/api/orchestrator/propose` and `/api/orchestrator/lead`, which are rows 28 and 48. Line 407 names `/api/app/updates`, `/api/app/heartbeat` and `/api/app` only as the update-busy exceptions (rows 1, 10 and 9). The 503 rule and the gate are shared machinery, not extra routes.

`routes-a.md` differs from `server.cjs` here:

- It lists a `GET /` static-file route at lines 396 and 435–438. Line 396 is the `staticFiles` map, before the request handler. The redirect handler is lines 435–439 (the notes stop before the closing brace) and only sends a 302. It does not read a file. The handler that serves `chat.html`, `chat.css`, `chat-ui.js`, `work-summary.js`, `icon.svg` and `ship.svg` is at line 1388, outside this half.
- It does not list `GET /` when the query has `watch`, `view` or `window`. That is the same 302, row 7. The handler also ignores a query key `x` on `GET /api/orchestrator`. The app sends `x=1`. Row 41 names only `team` and `readOnly`.
- It marks `POST /api/project-home` Full. `ProjectHome.GetProjectHomeAsync` does not write `lastVisit`. That write is lines 496–502, so row 14 is Partial.
- It sizes `fixPullRequest` at about 40 lines. In `engine/orchestrator.js` the function is lines 4672–4823 (152 lines), and `failingChecksWork` just above it is lines 4661–4671 (11 lines).
- It sizes `engine/app-updates.cjs` at about 120 lines. The file is 149 lines.
- It stops several blocks a line early: research propose is 617–622, decision answer is 742–747, decision delegate is 748–753, pull-request resolve is 785–795, fix stop is 797–802, activity sessions are 827–834, the supervisor block is 872–884, and the project-tools block is 894–900. Notes share the block at 486–528, not a separate range starting at 505.
- Its coverage totals say 30 Full and 18 None. The rows it names are 32 Full, 7 Partial and 16 None (55 rows). This table's 31 Full is that 32 minus project-home, which moves to Partial (8). The 18 None is those 16, minus the static-file row and minus the one combined redirect row, plus the four redirect rows (rows 4–7).

## The call inventory: server.cjs lines 910 to 1468

_Written by a later part of this job._

## What has no C# yet, by area

_Written by a later part of this job._

## The judgement on job 54

_Written by a later part of this job._

## One engine interface, two sides

_Written by a later part of this job._

## The choice in Settings: Engine Node (default) or C# (test)

_Written by a later part of this job._

## The same data folder, and work that is running when the owner switches

_Written by a later part of this job._

## The owner's test (job 55)

_Written by a later part of this job._

## Check

_Written by a later part of this job._

## Files you may change

_Written by a later part of this job._

## Hand over

_Written by a later part of this job._
