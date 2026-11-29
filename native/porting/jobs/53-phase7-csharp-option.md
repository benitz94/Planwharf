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
| `POST /api/orchestrator/lead` | `PlanwharfApi.cs:168` via `SetLeadAsync` | Lead menu in Team (`MainWindow.Team.cs:40`); welcome-card lead menu (`MainWindow.Chat.cs:497`); when the model lacks the role, `SetLeadAsync` first grants it with the roles call | Nothing |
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
| `GET /api/settings` | `PlanwharfApi.cs:74`–`:75` (`ProjectsRootAsync`, `SettingsAsync`) | Settings open (`MainWindow.Settings.cs:40`–`:41`); after save (`:154`); new-project no-folder preflight in `CreateProjectAsync` (`PlanwharfApi.cs:65`) | `projectsRoot`, `keepWorkPlan` |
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
| `GET /api/prs?projectId=&state=&author=&offset=` | `MainWindow.cs:810` | Pull requests opens (`MainWindow.cs:267`); state/author chips; More; every 8 s while `fixing` | `ok`, `reason`, `items`, `more`, `missing`, `state`, `author`, `fixing[]`, `summary.*` |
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
| `readPlan(file)` | 31–36 | Reads the notebook JSON, ensures the default notebook exists, validates with `Plan.validate` | `NotebookFile.EnsureDefaultNotebook` in `NotebookFile.cs` + `Plan.Validate` in `Plan.cs` | Partial — the pieces exist but `readPlan` as a composed function is not a single C# method; `PlanFile.cs` reads `.planwharf/plan.md`, not the JSON notebook |
| `writePlan(file, plan)` | 60–74 | Writes JSON to a temp file with `fsync`, then atomic-renames to the target using `replaceNotebook` | `AtomicRename.RenameWithRetry` in `AtomicRename.cs` handles the retry; no single `writePlan` equivalent assembles temp + sync + rename | Partial — retry logic exists, but the full write-sync-rename-cleanup sequence is not composed |
| `replaceNotebook` / `replaceNotebookOnce` | 38–59 | Serialises concurrent renames on the same target, retries EPERM/EBUSY/EACCES up to 20 times, falls back to `copyFile` | `AtomicRename.RenameWithRetry` retries 12 times. No serial queue per target; no `copyFile` fallback | Partial — retry exists, queue and fallback do not |
| `body(request, maxBytes, tooLarge)` | 75–87 | Reads the request body as JSON, enforces a size limit (default 64 KB), caches parsed bodies, throws `RequestError(413)` or `RequestError(400)` | no C# yet — the HTTP layer is not ported | None |
| `RequestError(status, message)` | 27–29 | Custom error class carrying an HTTP status code | no C# yet — HTTP error mapping is not ported | None |
| `version(plan)` | 25–26 | SHA-256 hash of the notebook JSON (without `home` fields), compared with the request's `input.version` for optimistic concurrency | no C# yet — no plan version hash function in the engine | None |
| `enqueue(work)` / `transaction` | 228–236 | Single-writer queue using `AsyncLocalStorage`; all notebook writes are serialised; re-entrant when already inside a transaction | no C# yet — the C# engine methods use their own locking (per-project gate in `Orchestrator`) but there is no equivalent of the global HTTP request queue | None |
| `readSettings()` / `setProjectsRoot()` | 194–212 | Reads/writes `plan.json.settings.json` with `projectsRoot` and `keepWorkPlan` | no C# yet — settings file I/O is not in the engine | None |
| `createProjectFolder(name)` | 213–227 | Sanitises a project name (NFKC, illegal/CON-style names), creates a folder under `projectsRoot` with collision avoidance | no C# yet | None |
| `syncAccounts()` | 147–176 | For each provider, reads the CLI account identity, invalidates stale caches, refreshes models | Partial — `Orchestrator.BindAccount` and `InvalidateAccountCache` exist in `Orchestrator.Team.cs`; the outer loop calling each adapter's `account()` and iterating providers is not ported | Partial |
| `fetchPlans` (default) | 177–190 | Reads quota from each provider adapter, compares account keys, deduplicates pools and returns usage | C# has provider quota/account adapters, but no verified loop that rechecks identity, deduplicates pools and assembles the result | Partial — the composition is missing; the adapter pieces exist |
| `connectionFile` / `connections` | 114–126 | Loads `provider-connections.json`, validates, adds custom providers and their models | `ProviderConnections.Connection` in `ProviderConnections.cs` validates a single connection; file I/O and provider attachment are not ported | Partial |
| `accountFolders` / `addedAccounts` | 127–143 | Reads `accounts.json`, creates account folders, attaches cloned providers and models | `AccountFolders.ReadAccounts`, `AccountFolders.AddAccount` in `AccountFolders.cs` | Partial — storage exists, but the live provider/model clone and attachment loop remains in `server.cjs` |
| `providerModels` | 144 | `createProviderModels` with cache file, model discovery | `ProviderModels` class in `ProviderModels.cs` | Full |
| `defaultOpenFolder` / `defaultOpenText` / `defaultOpenUrl` | 88–105 | Opens folders, text files, URLs via OS-specific commands | no C# yet — these are OS process launches not in the engine | None |
| `staticFiles` / HTML pages | 396, 435–439, 1388–1409 | Defines static assets, redirects `/advanced`, `/index.html`, `/orchestrator.html` to `/`, and serves the HTML/CSS/JS/SVG | no C# yet — HTTP static file serving is not ported; the native app keeps its own screens | None |
| Host and origin check | 403–404 | Rejects requests whose `Host` or `Origin` header does not match `127.0.0.1:<port>` | no C# yet | None |
| Update-busy 503 rule | 407 | Returns 503 for all `/api/*` except `/api/app/updates`, `/api/app/heartbeat` and `/api/app` while an update is installing; update check/install remain blocked | no C# yet — no update manager in the engine | None |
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
| 41 | GET | `/api/orchestrator?team=&readOnly=` | 818–826 | Returns the orchestrator snapshot. `readOnly=1` takes a fresh snapshot without ticking; otherwise the handler ticks inside the queue. `team` scopes the roster. The handler also attaches `providerModels` and the `modelsChecking` flag. | `orchestra.withTeam`, `orchestra.snapshot` or `orchestra.tick` inside `enqueue`, `providerModels.snapshot` | `Orchestrator.WithTeam`, `Orchestrator.SnapshotAsync` and `Orchestrator.TickAsync` in `Orchestrator.cs`; `IProviderModelsInstance.Snapshot` from `ProviderModels.cs` | Partial — the cited C# snapshot still needs the Node response fields `plans`, `providers`, `aiUsage` and `stepOutcomes` used by Team and Usage, plus the `modelsChecking` startup field |
| 42 | GET | `/api/orchestrator/activity-sessions?projectId=&offset=&limit=` | 827–834 | Returns one page of activity sessions. Any other query key is rejected. `limit` must be from 1 to 24. | `readPlan`, `orchestra.activitySessionPage` | `Orchestrator.ActivitySessionPageAsync` in `Orchestrator.cs`, which calls `OrchestratorState.ActivitySessionPageAsync` | Full |
| 43 | POST | `/api/models/refresh` | 835–843 | Syncs accounts, refreshes discovered models, ticks, and returns the snapshot with `providerModels` attached. | `syncAccounts`, `providerModels.refresh`, `orchestra.tick`, `orchestra.snapshot`, `providerModels.snapshot` | `IProviderModelsInstance.RefreshAsync` and `Snapshot` in `ProviderModels.cs`; `Orchestrator.TickAsync` and `SnapshotAsync` in `Orchestrator.cs`. `Orchestrator.BindAccount` and `InvalidateAccountCache` exist. Missing: the `syncAccounts` loop (lines 147–176, 30 lines), already listed above. This handler is 9 lines. | Partial |
| 44 | POST | `/api/accounts` | 844–854 | Adds another account for a provider, clones that provider's models into the live list, and returns the sign-in command. | `body`, `accountFolders.addAccount` in `engine/account-folders.cjs`, `attachAccount` (lines 131–142), `orchestra.snapshot` | `AccountFolders.AddAccount` in `AccountFolders.cs`. Missing: `attachAccount` (lines 131–142, 12 lines), the in-memory provider and model clone. This handler is 11 lines. | Partial |
| 45 | GET | `/api/models/status` | 855 | Returns the model-discovery snapshot. | `providerModels.snapshot` | `IProviderModelsInstance.Snapshot` in `ProviderModels.cs` | Full |
| 46 | POST | `/api/catalog/settings` | 856–862 | Turns a provider on or off, and saves show-all and all-models-enabled when those booleans are sent. | `body`, `enqueue`, `orchestra.setCatalogSettings` | `Orchestrator.SetCatalogSettingsAsync` and `Orchestrator.SetCatalogSettings` in `Orchestrator.Team.cs` | Partial — Node disables every provider model and clears roles when `allModelsEnabled` is false; the current C# update loop handles only true |
| 47 | GET | `/models.json` | 863 | Waits for the startup model sync, then returns the live model array. | `initialModelsSync`, the in-memory `models` array | no C# yet. `ProviderCatalog.LoadCatalog` in `ProviderCatalog.cs` loads a catalog document. It does not return this array after saved connections and `attachAccount` clones are added (that assembly is lines 119–143, shared with row 44). This handler is 1 line. | None |
| 48 | POST | `/api/orchestrator/lead` | 864–871 | Sets the lead model for the whole crew or for one project, and returns the snapshot. | `body`, `orchestra.setOrchestrator` | `Orchestrator.SetOrchestratorAsync` and `Orchestrator.SetOrchestrator` in `Orchestrator.Team.cs` | Full |
| 49 | POST | `/api/supervisor/settings` | 872–884, shared with rows 50 and 51 | Saves the supervisor name, model and auto-review flag. | `body` (16 KB), `orchestra.supervisorRequest('settings')` | `Orchestrator.SupervisorRequestAsync` in `Orchestrator.Autonomy.cs` | Full |
| 50 | POST | `/api/supervisor/ignore` | 872–884, shared with rows 49 and 51 | Ignores one supervisor alert. | `body`, `orchestra.supervisorRequest('ignore')` | `Orchestrator.SupervisorRequestAsync` in `Orchestrator.Autonomy.cs` | Full |
| 51 | POST | `/api/supervisor/ask` | 872–884, shared with rows 49 and 50 | Asks the supervisor a question. | `body`, `orchestra.supervisorRequest('ask')` | `Orchestrator.SupervisorRequestAsync` in `Orchestrator.Autonomy.cs` | Full |
| 52 | GET | `/api/skills` | 885 | Returns the skills overview for each installed CLI. | `skills.skillsOverview` in `engine/skills.cjs` | `Skills.SkillsOverview` in `Skills.cs` | Full |
| 53 | POST | `/api/skills/open` | 886–893 | Resolves a skill file or folder and opens it with the operating system. | `body`, `skills.pathToOpen` in `engine/skills.cjs`, `openFolder` or `openText` | `Skills.PathToOpen` in `Skills.cs`. Missing: the OS open. The call is line 891 in this 8-line handler. `defaultOpenFolder` and `defaultOpenText` are lines 88–100 (13 lines). `defaultOpenUrl` is lines 101–105 and this route does not call it. The three are already listed above, and the app keeps them. | Partial |
| 54 | POST | `/api/project-tools` | 894–900, shared with row 55 | Saves project tool overrides, optionally for one model, then ticks and returns the resulting snapshot. | `body`, `orchestra.setProjectTools` | `Orchestrator.SetProjectToolsAsync` and `Orchestrator.SetProjectTools` in `Orchestrator.Team.cs` | Partial — the setter exists but the route's post-save `TickAsync` and response envelope are not one verified operation |
| 55 | POST | `/api/projects/tools` | 894–900, shared with row 54 | Same handler as `/api/project-tools`. | `body`, `orchestra.setProjectTools` | Same members as row 54, plus `Orchestrator.TickAsync` in `Orchestrator.cs` | Partial — the setter exists but the route's post-save tick and response envelope are not one verified operation |
| 56 | POST | `/api/orchestrator/ask/cancel` | 901–904 | Cancels the in-flight chat reply for a project, or the current one when no project is sent. | `body`, `orchestra.abortAsk` | `Orchestrator.AbortAskAsync` in `Orchestrator.Ask.cs` | Full |
| 57 | GET | `/api/orchestrator/research/report?id=` | 905–909 | Resolves and returns one research report, rejecting a path outside the research folder; an unknown id gets 404. | `orchestra.researchReport` | `Orchestrator.ResearchReport` in `Orchestrator.Research.cs` | Partial — C# checks relative path text but still needs the resolved-root containment check before reading |

57 routes in this range: **27 Full, 12 Partial, 18 None**. The next half continues at 58.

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

The next 43 rows continue the first table's numbering. The line range is the
complete handler block, including shared blocks. **Full** still means that the
engine has the domain operation; the adapter must preserve validation, status,
and response shape. **Partial** names the missing side effect and its estimate.
**None** means the decisive operation is not in the engine.

| # | Method | Path | JS lines | What it does | JavaScript it calls | C# answer | Coverage |
|---:|---|---|---:|---|---|---|---|
| 58 | POST | `/api/orchestrator/research/approve` | 910–918 | Approves a research item and returns the result. | `orchestrator.approveResearch`, `body`, `enqueue`, `RequestError` | `Orchestrator.ApproveResearchAsync` in `Orchestrator.Research.cs` | Full |
| 59 | POST | `/api/orchestrator/research/stop` | 910–918 | Stops a research item and returns the stopped result. | `orchestrator.stopResearch`, `body`, `enqueue` | `Orchestrator.StopResearchAsync` in `Orchestrator.Research.cs` | Full |
| 60 | POST | `/api/orchestrator/research/resume` | 910–918 | Resumes a research item and returns confirmation or its result. | `orchestrator.resumeResearch`, `body`, `enqueue` | `Orchestrator.ResumeResearchAsync` in `Orchestrator.Research.cs` | Full |
| 61 | POST | `/api/orchestrator/ask` | 919–926 | Sends a question to the lead and returns the answer/result. | `orchestrator.ask`, injected `askModel`, `body`, `RequestError` | `Orchestrator.AskAsync` in `Orchestrator.Ask.cs`; `Runner.AskOrchestratorAsync` in `Runner.cs` | Full |
| 62 | POST | `/api/orchestrator/autonomy` | 927–934 | Enables or disables autonomy for a project and returns its snapshot. | `orchestrator.setAutonomy`, `body`, `enqueue` | `Orchestrator.SetAutonomyAsync` in `Orchestrator.Autonomy.cs` | Full |
| 63 | POST | `/api/orchestrator/mode` | 935–940 | Stores global `auto` or `manual` mode, ticks, and returns the mode snapshot. | `orchestrator.setMode`, `body` | `Orchestrator.SetModeAsync` in `Orchestrator.Ask.cs`; `Orchestrator.TickAsync` in `Orchestrator.cs` | Partial — the setter does not yet compose the route's post-save tick and response envelope |
| 64 | POST | `/api/orchestrator/chat-mode` | 941–948 | Stores a project's chat mode, ticks, and returns its snapshot. | `orchestrator.setChatMode`, `body`, `enqueue` | `Orchestrator.SetChatModeAsync` in `Orchestrator.Ask.cs`; `Orchestrator.TickAsync` in `Orchestrator.cs` | Partial — the setter does not yet compose the route's post-save tick and response envelope |
| 65 | POST | `/api/orchestrator/saving-mode` | 949–956 | Stores a project's saving mode, ticks, and returns its snapshot. | `orchestrator.setSavingMode`, `body`, `enqueue` | `Orchestrator.SetSavingModeAsync` in `Orchestrator.Team.cs`; `Orchestrator.TickAsync` in `Orchestrator.cs` | Partial — the setter does not yet compose the route's post-save tick and response envelope |
| 66 | POST | `/api/orchestrator/grill` | 957–975 | Sets the grill proposal flag or records a skipped grill revision. | `setGrillPropose`, `skipGrill`, `plan.appendRevision`, `readPlan`, `version`, `writePlan`, `executeSkip`, `enqueue` | `Orchestrator.SetGrillProposeAsync` and `Orchestrator.SkipGrillAsync` in `Orchestrator.Ask.cs`; `Plan.AppendRevision` in `Plan.cs` | Full |
| 67 | POST | `/api/providers/connections` | 976–991 | Saves a custom provider connection and adds it to the live catalog. | `provider-connections.connection`, `provider-catalog.loadCatalog`, `fs.mkdir`, `writePlan`, `orchestra.snapshot` | `ProviderConnections.Connection` in `ProviderConnections.cs` and `ProviderCatalog.LoadCatalog` in `ProviderCatalog.cs` | Partial — the connection-file write, duplicate checks against the live catalog, and catalog mutation are missing; estimate 15–25 JS lines plus wiring |
| 68 | POST | `/api/providers/policy` | 992–998 | Applies a provider policy and returns the team snapshot. | `orchestrator.setProviderPolicy`, `body`, `enqueue` | `Orchestrator.SetProviderPolicyAsync` in `Orchestrator.Team.cs` | Full |
| 69 | POST | `/api/models/policy` | 999–1005 | Applies a model policy and returns the team snapshot. | `orchestrator.setModelPolicy`, `body`, `enqueue` | `Orchestrator.SetModelPolicyAsync` in `Orchestrator.Team.cs` | Full |
| 70 | POST | `/api/models/roles/bulk` | 1006–1012 | Enables or disables one role for every model. | `orchestrator.setRoleForAll`, `body`, `enqueue` | `Orchestrator.SetRoleForAllAsync` in `Orchestrator.Team.cs` | Full |
| 71 | POST | `/api/models/gold` | 1013–1019 | Selects or clears the Gold model. | `orchestrator.setGoldModel`, `body`, `enqueue` | `Orchestrator.SetGoldModelAsync` in `Orchestrator.Team.cs` | Full |
| 72 | POST | `/api/models/roles/many` | 1020–1026 | Converts `ids[]` plus one shared `roles` object into per-model role updates. | `orchestrator.setRolesForMany`, `body`, `enqueue` | `Orchestrator.SetRolesForManyAsync` in `Orchestrator.Team.cs`; the adapter maps the wire shape to its per-model input and returns the snapshot | Full |
| 73 | POST | `/api/orchestrator/lead-allowed` | 1028–1034 | Sets whether a model may lead globally or for a project. | `orchestrator.setLeadAllowed`, `body`, `enqueue` | `Orchestrator.SetLeadAllowedAsync` in `Orchestrator.Team.cs` | Full |
| 74 | POST | `/api/models/roles` | 1035–1041 | Replaces one model's role map. | `orchestrator.setModelRoles`, `body`, `enqueue` | `Orchestrator.SetModelRolesAsync` in `Orchestrator.Team.cs` | Full |
| 75 | POST | `/api/orchestrator/model` | 1042–1049 | Enables or disables one model. | `orchestrator.setModelEnabled`, `body` | `Orchestrator.SetModelEnabledAsync` in `Orchestrator.Team.cs` | Full |
| 76 | POST | `/api/orchestrator/approve` | 1050–1057 | Approves the current project work. | `orchestrator.approve`, `body`, `enqueue` | `Orchestrator.ApproveAsync` in `Orchestrator.Work.cs` | Full |
| 77 | POST | `/api/orchestrator/resume` | 1058–1066 | Resumes stopped work, possibly requiring owner confirmation. | `orchestrator.resume`, `body`, `enqueue` | `Orchestrator.ResumeAsync` in `Orchestrator.Work.cs`; the adapter maps `requiresConfirmation` to HTTP 409 | Full |
| 78 | POST | `/api/orchestrator/add-to-work` | 1067–1074 | Adds an approved addition to running work. | `orchestrator.addToWork`, `body`, `enqueue` | `Orchestrator.AddToWorkAsync` in `Orchestrator.Work.cs` | Full |
| 79 | POST | `/api/orchestrator/pause` | 1075–1081 | Requests a graceful pause after current work. | `orchestrator.pauseAfterCurrent`, `body`, `enqueue` | `Orchestrator.PauseAfterCurrentAsync` in `Orchestrator.Work.cs` | Full |
| 80 | POST | `/api/orchestrator/worker/stop` | 1082–1089 | Stops one worker process. | `orchestrator.stopWorker`, injected `killWorker`, `body` | `Orchestrator.StopWorkerAsync` in `Orchestrator.Work.cs`; `Runner.KillWorker` | Full |
| 81 | POST | `/api/orchestrator/stop` | 1090–1097 | Stops project work and returns its snapshot. | `orchestrator.stop`, injected `isProcessAlive` and `killWorker`, `body`, `enqueue` | `Orchestrator.StopAsync` in `Orchestrator.Work.cs`; `Runner.IsProcessAlive` and `Runner.KillWorker` | Full |
| 82 | GET | `/api/orchestrator/auto-switch` | 1098–1108 | Returns automatic model-switch thresholds. | `orchestrator.autoSwitch` | `Orchestrator.AutoSwitch` in `Orchestrator.Quota.cs` | Full |
| 83 | POST | `/api/orchestrator/auto-switch` | 1098–1108 | Saves automatic model-switch thresholds. | `orchestrator.setAutoSwitch`, `body` | `Orchestrator.SetAutoSwitch` in `Orchestrator.Quota.cs` | Full |
| 84 | POST | `/api/models/quota-limit` | 1110–1117 | Sets, removes or resets a model or pool quota limit. | `orchestrator.setQuotaLimit`, `tick`, `body` | `Orchestrator.SetQuotaLimit` and `Orchestrator.TickAsync` in `Orchestrator.Quota.cs`/`Orchestrator.cs` | Full |
| 85 | POST | `/api/orchestrator/crew` | 1118–1125 | Reassigns the project crew and returns a ticked snapshot. | `orchestrator.changeCrew`, `tick`, `body`, `enqueue` | `Orchestrator.ChangeCrewAsync` in `Orchestrator.Quota.cs`; `Orchestrator.TickAsync` | Full |
| 86 | POST | `/api/orchestrator/reset` | 1126–1143 | Stops and drops work, supersedes running notebook tasks, saves, and returns a snapshot. | `orchestrator.resetWork`, `tick`, plan transformation, `readPlan`, `writePlan`, `attempts` | `Orchestrator.ResetWorkAsync` in `Orchestrator.Work.cs` | Partial — the superseded-task rewrite and combined notebook save are missing; estimate 15–25 JS lines |
| 87 | POST | `/api/orchestrator/window` | 1144–1158 | Opens a second watch window. | injected `openWatchWindow`, `request.socket.localPort` | no C# yet — no watch-window member; estimate 12–18 JS lines plus native window work | None |
| 88 | POST | `/api/orchestrator/start` | 1159–1171 | Version-checks, prepares and saves automatic work. | `startAutoTask`, `executeStart`, `Plan.startGrill*`, `Plan.createTask`, `readPlan`, `writePlan`, `enqueue` | `Orchestrator.StartAutoTaskAsync` in `Orchestrator.Work.cs`; `Plan.StartGrill`, `Plan.StartGrillDocs`, `Plan.CreateTask` in `Plan.cs` | Partial — version check, execution-version/UUID stamping, and final plan save are not one C# operation; estimate 35–55 JS lines |
| 89 | POST | `/api/attempts` | 1172–1177 | Claims an attempt and returns the current attempts. | `attempts.claim`, `attempts.getAttempts`, `body` | `AttemptEngine.Claim` and `AttemptEngine.GetAttempts` in `Attempts.cs` | Full |
| 90 | POST | `/api/projects` | 1178–1210 | Creates a project and, when configured, its safe child folder. | `plan.createProject`, `validate`, `readPlan`, `version`, `createProjectFolder`, `assertFolder`, `fs.mkdir/rmdir`, `writePlan`, `enqueue` | `Plan.CreateProject` in `Plan.cs` | Partial — projects-root settings, Windows-name sanitisation, collision loop, rollback, folder check, and save wrapper are missing; estimate 35–45 JS lines |
| 91 | POST | `/api/remove-project` | 1211–1234 | Removes a project, archives history, closes active attempts, and saves. | `plan.removeProject`, `validate`, `orchestrator.archiveProject`, `attempts.getAttempts`, `attempts.closeAttempt`, `readPlan`, `writePlan`, `enqueue` | `Plan.RemoveProject` in `Plan.cs`; `Orchestrator.ArchiveProjectAsync` in `Orchestrator.cs`; `AttemptEngine.CloseAttempt` in `Attempts.cs` | Partial — the version-checked combined save and active-attempt cleanup are not one verified operation; estimate 25–35 JS lines |
| 92 | POST | `/api/start-over` | 1236–1258 | Archives history, resets a project, closes attempts, and saves. | `plan.resetProject`, `validate`, `orchestrator.archiveProject`, `attempts.getAttempts`, `attempts.closeAttempt`, `readPlan`, `writePlan`, `enqueue` | `Plan.ResetProject` in `Plan.cs`; `Orchestrator.ArchiveProjectAsync` in `Orchestrator.cs`; `AttemptEngine.CloseAttempt` in `Attempts.cs` | Partial — retained-team/archive options, versioned save, and attempt closure are not one verified operation; estimate 25–35 JS lines |
| 93 | POST | `/api/remove-task` | 1259–1281 | Removes one task, closes matching attempts, validates, and saves. | `plan.removeTask`, `validate`, `attempts.getAttempts`, `attempts.closeAttempt`, `readPlan`, `writePlan`, `enqueue` | `Plan.RemoveTask` in `Plan.cs` and `AttemptEngine.CloseAttempt` in `Attempts.cs` | Partial — combined version check, attempt cleanup, and atomic save are missing; estimate 20–30 JS lines |
| 94 | POST | `/api/place` | 1282–1302 | Changes a project's folder or GitHub place and saves it. | `plan.setPlace`, `validate`, `readPlan`, `assertFolder`, `writePlan`, `enqueue` | `Plan.SetPlace` in `Plan.cs` | Partial — folder check plus versioned/atomic notebook save are missing; estimate 12–20 JS lines |
| 95 | POST | `/api/open` | 1303–1320 | Opens a project folder or HTTPS GitHub/Gitea URL. | `plan.isGithubUrl`, injected `openFolder`, `openUrl`, `readPlan`, `assertFolder` | no C# engine open member. Native UI uses `Process.Start(...UseShellExecute = true)` in `MainWindow.cs:525,966,1309`; estimate 18–25 JS lines if retained app-side | None |
| 96 | POST | `/api/grill-start` | 1321–1357 | Starts a Grill me or Grill with the docs revision and saves it. | `plan.startGrill`, `plan.startGrillDocs`, `validate`, `orchestrator.docsFor`, `readPlan`, `writePlan`, `enqueue` | `Plan.StartGrill` and `Plan.StartGrillDocs` in `Plan.cs`; `Orchestrator.DocsFor` in `Orchestrator.cs` | Partial — versioned/atomic notebook save wrapper is missing; estimate 20–30 JS lines |
| 97 | POST | `/api/revisions` | 1358–1387 | Appends a validated manual revision and saves the notebook. | `plan.appendRevision`, `validate`, `readPlan`, `writePlan`, `enqueue` | `Plan.AppendRevision` in `Plan.cs` | Full — domain operation exists; timestamp, version check and adapter save remain |
| 98 | POST | `/api/grill` | 1358–1387 | Applies answers, appends a grill revision, and saves. | `plan.grill`, `validate`, `readPlan`, `writePlan`, `enqueue` | `Plan.Grill` in `Plan.cs` | Full — domain operation exists; adapter save remains |
| 99 | POST | `/api/import` | 1358–1387 | Validates imported revision JSON, appends it, and saves. | `plan.importRevision`, `validate`, `readPlan`, `writePlan`, `enqueue` | `Plan.ImportRevision` in `Plan.cs` | Full — domain operation exists; adapter save remains |
| 100 | POST | `/api/tasks` | 1358–1387 | Creates a task, stamps execution metadata, saves, ticks, and returns the notebook. | `plan.createTask`, `validate`, `orchestrator.tick`, `readPlan`, `writePlan`, `crypto.randomUUID`, `enqueue` | `Plan.CreateTask` in `Plan.cs` and `Orchestrator.TickAsync` in `Orchestrator.cs` | Partial — execution-version/UUID stamping and combined save-then-tick wrapper are missing; estimate 15–25 JS lines |

There are 43 routes in this range: **27 Full, 14 Partial, 2 None**. The two
None rows are `/api/orchestrator/window` and `/api/open`. The Partial rows are
provider-connection persistence, reset, start, projects, remove-project,
start-over, remove-task, place, grill-start, and tasks. The notes' corrections
are retained here: the redirect query form is row 7 in the first half,
`project-home` is Partial because it writes `lastVisit`, `fixPullRequest` is
152 lines plus 11 lines of `failingChecksWork`, and `app-updates.cjs` is 149
lines. Static files are served at lines 1388–1409, outside this half's routes.

## What has no C# yet, by area

The inventory has 100 route rows: **54 Full, 26 Partial and 20 None**. This table
accounts for every Partial and None row once. A number marked `estimate` is the
handler or glue estimate from `csharp-coverage.md`, not a claim that the whole
JavaScript module must move into the engine.

| Area | Partial/None routes | JavaScript still without a C# engine answer | What C# must gain, or what the app keeps | Size and difficulty |
|---|---|---|---|---|
| Update manager | 1–3 | `engine/app-updates.cjs` (149 lines) and `apply-update.cjs` (74 lines) | The native app keeps updates through `NativeUpdater.cs`; phase 7 does not port the Node/Electron update contract. | 223 lines, deliberately not ported; files and OS |
| Static pages and native windows | 4–7, 9–11, 16, 53, 87, 95 | Redirect/static responses, `app-windows.cjs` (96 lines), and OS open helpers in `server.cjs` lines 88–105 | The native app keeps its own window, quit, heartbeat, watch-window, skills-open and folder/URL actions. Preserve statuses and messages at the Node adapter boundary. | About 96 + 18 lines, deliberately app-side; OS/process work |
| Notebook version and write queue | 8, 28 | `version`/`withoutHome` (2 lines), `enqueue` and transaction (about 15 lines), plus the request-side save boundary | The engine must hash the plan without `home`, serialize notebook mutations FIFO with re-entrant nested work, and expose the same conflict result. The HTTP body parser stays in the adapter. | About 17 lines plus adapter work; data/concurrency |
| Notebook and project mutations | 14–15, 86, 88, 90–94, 96, 100 | `project-home` visit write (7 lines), notes (18 lines), reset/start/project and save composition (about 100–140 lines total) | Add the missing `lastVisit` and note edits, then compose version checks, safe project-folder creation, rollback, archive/attempt cleanup, execution stamping and atomic save around existing `Plan.*` members. | About 100–140 lines, estimate; mostly files/data |
| Settings and projects-root file | 18–20 | Browser preference write plus `readSettings`/`setProjectsRoot` (about 30 lines) | Add the settings file, absolute-path validation, `projectsRoot` and `keepWorkPlan` persistence. The browser domain members already exist. | About 30 lines, verified module estimate; files |
| Accounts and provider connections | 44, 67 | Account attach/connection-file wiring (about 40 lines) | Compose `AccountFolders`, `ProviderConnections`, provider identity, duplicate checks and live model/catalog attachment; preserve credential formats. | About 40 lines, estimate; files/processes |
| Models refresh and quota pools | 43, 47 | `syncAccounts` (about 30 lines) and `fetchPlans` (about 14 lines) | Run each provider account read, invalidate/refresh caches, build quota pools and return the live model array. Existing provider and quota members are pieces, not the loop. | About 44 lines, estimate; processes/network |
| Snapshot, catalog and mode response parity | 41, 46, 54–55, 57, 63–65 | Missing snapshot fields, false `allModelsEnabled` handling, post-save ticks and report-root containment | Add `plans`, `providers`, `aiUsage`, `stepOutcomes` and the startup flag to the snapshot; disable models when requested; tick after mode/tool saves; resolve and constrain report paths. These are route-composition fixes folded into the adapter work, not new modules. | About 20–40 lines, estimate; data/response/file checks |
| Commit, push and PR panel | 30, 35, 37–38 | Commit route (about 60 lines, estimate), `engine/pr-panel.cjs` (212 lines) | Port the git commit/push/`gh` orchestration and PR state parsing/process launch; reuse `PlanFile`, `PushEmail`, `ProjectWorkspace`, `PrCheck` and pull-request memory. The HTML panel remains app UI. | About 60 lines plus the PR panel's state half (about 120 lines), estimate; git/processes/network |
| Monitor and account refresh timer | — (shared behavior, no extra route row) | `server.cjs` monitor (about 20 lines) and the missing account/repository composition | Add the four-second timer, busy/closing guards, account sync, repository refresh, tick, autonomy, quota, phone transitions and Telegram polling. Existing `PhoneNotifier` and orchestrator ticks are reusable. | About 20–30 lines, estimate; timer |

The total missing work that must-port into C# engine behavior is about **600
JavaScript lines**, mostly data and file glue: chat mode 102, saving mode 108,
version hash 2, queue 15, plan/write wrapper 44, settings 30, project-folder
creation 15, account wiring 40, account sync 30, plan fetch 14, monitor 20,
commit/push 60, and about 120 lines of PR-panel state logic. The HTTP body and
error layer, static pages, app windows, OS opening, quit/heartbeat, updates and
release packaging remain native-app or build plumbing and are deliberately not
ported into the in-process engine. The snapshot, catalog, mode and report-path
parity corrections are small adapter details folded into those estimates. The
phone domain is already Full; only its monitor calls are in the timer gap.

## The judgement on job 54

The remaining C# is **not large** and is **not split into new numbered jobs**:
it is about 600 must-port lines over mostly data and file glue, and the heavy
orchestrator, runner, worktree, phone, provider and repository subsystems are
already present. Job 54 stays one row and keeps branch `port/54-csharp-option`.
Rows 55 and 56 keep their numbers, text and branches.

Job 54 has these **three internal parts**, with no new 54a/54b/54c rows:

1. **Chat and saving behavior:** port `chat-mode.cjs` and `saving-mode.cjs`,
   add the two-sided `IEngineConnection` boundary and its Node and in-process
   C# sides, then add the Settings toggle with Node as the default.
2. **Server glue needed by the engine:** implement the plan-version hash, the
   read/write and single-writer queue, the settings file, projects and project
   folders, account sync, plan fetch, and the monitor timer.
3. **Repository and panel operations:** implement commit/push and the PR-panel
   process launch/state path, then run the screen-by-screen comparison and
   platform gates.

Part 2 depends on the interface and Settings seam in part 1. Part 3 depends on
the same seam and the file/queue behavior in part 2. The owner must install or
explicitly waive the missing Visual Studio/MSVC C++ build tools before job 54
if a Native AOT publish is required; this machine cannot verify that publish.

## One engine interface, two sides

Keep `PlanwharfApi` as the screen-facing facade. Its named helpers keep their
current paths, bodies, serialization and error behavior; direct callers of
`GetAsync` and `PostAsync` still work. Move only transport behind one
`IEngineConnection` seam. It is an in-process request contract, not an HTTP
server on the C# side.

| File under `native/Planwharf.Native/Core/` | Responsibility |
|---|---|
| `IEngineConnection.cs` | Request and lifetime contract; `EngineReply` carries the HTTP-equivalent status and unmodified response text. |
| `NodeEngineConnection.cs` | Owns `ServerHost` and its HTTP client, including startup, address discovery, logging, environment and quit behavior. |
| `CSharpEngineConnection.cs` | Owns the in-process orchestrator, file services, request queue and monitor timer; it has no listening port and starts no Node child. |
| `PlanwharfApi.cs` | Keeps all existing named helpers and delegates transport to the selected connection. |
| `EngineFactory.cs` | Resolves the data folder and creates one selected connection at startup. |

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

`SendAsync` covers every facade helper, including `ResumeOrAskAsync` and
`ExportProjectAsync`. The Node side sends through the address discovered by
`ServerHost`, retaining the current 15-minute request timeout, exact JSON
content type, `PLANWHARF_PLAN`, desktop flags, starter notebook, bundled or
installed Node, `native.log`, and already-running-Node behavior. The C# side
constructs the orchestrator with the same plan and attempts paths and real
adapters for workers, accounts, models, files, timers and OS actions; it
dispatches directly to members such as `SnapshotAsync` and `TickAsync`.

The reply must preserve status and body. In particular, resume's 409 with
`requiresConfirmation` and `diff.changes` must reach the existing facade error
path, and project export must remain raw response text rather than being parsed
as a JSON object. In-process failures are mapped to the same status and body
before the facade applies its existing handling. Caller cancellation cancels
the wait but cannot silently abandon a committed mutation; timeout and caller
cancellation are distinct, and a mutation is drained or reconciled before a
switch.

Both sides serialize notebook mutations FIFO, allow nested transactions to be
re-entrant, recover the queue after an error, and keep long reads or git work
outside the writer where the Node boundaries do. The Node side keeps the
server's queue and monitor. The C# side owns its equivalent queue, file-service
write protocol and four-second monitor timer. Shutdown stops new requests and
timer callbacks, drains the queue, calls `Orchestrator.ShutdownAsync`, and then
releases ownership. If either selected side fails to start, show the failure,
keep the selected preference, and do not silently fall back to Node.

Compare the real ordered calls for each screen against separate equivalent
isolated notebooks. Normalize only absolute temporary paths to `<ROOT>`,
ephemeral ports and pids, timestamps/durations, generated attempt/worktree/UUID
ids, and `synthetic-token` to `<REDACTED>`; preserve field order, messages,
statuses, errors, ordering, missing fields and side effects. IDs must be checked
for uniqueness and references before mapping. Never normalize a meaningful path,
message, status or persisted value. The selected engine label and test warning
are the only allowed screen differences. Team, Settings, Projects, chat/work,
Progress/Usage, Pull requests and phone screens must not change their behavior,
labels, response fields or visible errors.

## The choice in Settings: Engine Node (default) or C# (test)

Put the choice in the existing closed-by-default **Advanced settings** section.
Use this exact combined choice label, **Engine: Node (default) / C# (test)**,
along with these labels:

| English | Italian |
|---|---|
| Engine | Motore |
| Node (default) | Node (predefinito) |
| C# (test) | C# (in prova) |
| C# is being tested. Some things may not work as expected. | C# è in fase di prova. Alcune funzioni potrebbero non funzionare come previsto. |
| Restart Planwharf to use this choice. | Riavvia Planwharf per usare questa scelta. |

Store `engine` as `node` or `csharp` in the existing `Prefs` preference store,
`native-window.json`. It is an app preference, not notebook content. Extend
`Prefs.Load` and `Save` without dropping existing preferences; a missing,
invalid or unreadable value defaults to `node`. Node is the default for a new
installation and remains the everyday choice.

Read the preference once during startup, after `Prefs.Load` and before creating
the `PlanwharfApi` passed to `MainWindow.Connect`. A choice does not restyle the
current window: save it, show the restart message, and apply it only after a
full clean restart. After each engine change, restart Planwharf, confirm the active engine, and verify saved work before continuing or resuming.
Show the test warning when C# is selected or active and
show the active engine and which engine is actually running. The saved next-start choice can differ from the engine that is running; the active engine is the one the owner confirms after restart. If saving the preference fails, report
the failure and do not claim that the choice was saved. If the selected engine
fails to start, show that error, keep the preference, and do not silently fall
back to Node; the owner can choose Node for the next start.

## The same data folder, and work that is running when the owner switches

Both sides use **one shared data folder**. `ServerHost.ResolveDataFolder` takes an
explicit test folder first, then the full-path `PLANWHARF_DATA` value, then the
platform default (`%APPDATA%\Planwharf\data` on Windows, the normal application
data location on macOS/Linux). Do not copy or migrate the notebook merely to
switch.

The same folder contains the same data on both sides: `plan.json` and
`plan.json.settings.json`; `.attempts-plan/` with attempts, execution state,
results, checkpoints, history, logs and worktrees; account folders and
`accounts.json`; `provider-connections.json`; the model catalog cache;
`native.log`; and all project folders/worktrees referenced by the notebook.
Preserve unknown fields, credential handling, historical raw evidence and the
existing UTF-8 temporary-file, flush, replace and retry protocol. Use the
existing `.attempts-plan/app-instance.json` ownership protocol, not a second
lock. A C# owner holds it for its full lifetime; C# never attaches to or kills
an existing Node owner.

Implement this switch rule:

1. Refuse an engine change while any project has running work, research, a
   spawned worker, another background operation, or an in-flight chat reply.
   Show: “Work or a reply is still running. Stop the work or wait for the
   reply, then change the engine.” Do not automatically stop, kill, transfer or
   resume it. The worker remains with its original engine until the normal Stop
   action has actually exited it; a pending question remains recorded.
2. After work is stopped and the owner requests the change, recheck every
   project and process immediately before saving the preference. Quiesce new
   dispatches, timers and requests, drain queued writes, call shutdown, and
   wait for the actual owner PID to exit and its matching lock owner ID to be
   released. A quit reply from a reused Node process is not proof of exit.
3. Fail closed on a timeout, changed ownership, uncertain identity, or a live
   lock. Never delete a live lock or kill an unrelated process. Show: “Planwharf
   is already using this data. Close the other Planwharf and try again.”
4. The selected side starts only when the owner restarts and ownership is
   released. Stopped work is not resumed automatically. The owner presses Resume
   only after the check below, with the normal plan/version and changed-files
   confirmation. The notebook, question, attempt and checkpoint records must
   remain intact so that later Resume continues from the saved point.

Owner-visible restart sequence, which rounds 2 and 9 follow:

While work or a reply is running, refuse the change. Do not restart, and do not change the active engine.
After Stop has saved the work, choosing an engine saves the next start only. It does not change the engine that is running.
After each engine change, restart Planwharf, confirm the active engine, and verify saved work before continuing or resuming.
Resume is not automatic. The owner presses Resume only after that check.
A confirm-stop-and-switch while work is running is not this rule. Cancel it. The active engine stays unchanged. Do not restart.

## The owner's test (job 55)

This is a click-only Windows test of the job 54 release with a throwaway
project. Before starting, sign in to Claude Code, Codex, Grok and Gemini
(Antigravity). Planwharf uses those sign-ins and must not ask for a password.
If a program is not installed, record that and skip that program; it is not a
Planwharf failure. The screens are in English. Do not try to fix a failure.

For every round, tick exactly one result after following the steps. If anything
differs, write the exact words, take the requested screenshots, and continue
unless the round says to stop.

### Round 1 — install, open and version

Extract the Windows zip and open Planwharf. Wait for the normal window. Open
Settings and read the version at the top left and the version at the bottom of
Settings. They must match the release. You should see “Starting Planwharf…”
and “Starting the local Planwharf server.” first, then the title Planwharf and
either “Welcome aboard, captain” or the project list.

- [ ] Success: the window opens and both version lines match.
- [ ] Failure: it stays on startup, says “Planwharf could not start”, nothing
  opens, or the versions differ. Copy the line under the title and screenshot
  the whole window.

### Round 2 — choose both engines and check saved work

Write down the number of projects, the open project, one line of its last chat,
and whether Resume or Let the crew do it is showing. Open Settings and find
Engine, in Advanced settings if necessary. Read the active engine before any
change. Node is the first-time default. After each engine change, restart Planwharf, confirm the active engine, and verify saved work before continuing or resuming.

Choose **C# (test)** and read the warning. The running engine has not changed.
Restart Planwharf: quit, confirm, and open it again. Confirm the active engine
is C# (test). A saved next-start choice is not enough. Verify saved work before
continuing or resuming. The same project, chat line and button must match.

Choose **Node (default)**. Restart Planwharf. Confirm the active engine is Node
(default). Verify saved work before continuing or resuming.

Choose **C# (test)** again. Restart Planwharf. Confirm the active engine is
C# (test). Verify saved work before continuing or resuming. Only then leave
C# (test) as the active engine. The same projects, chat and past work must
remain on both sides.

- [ ] Success: after each engine change you restarted, confirmed the active
  engine, and verified saved work before continuing. Node is the first-time
  default, and no work disappears.
- [ ] Failure: you continued before the restart, the active-engine check, or
  the saved-work check. The choice will not stick, one side will not open, or
  any project, chat line or Resume button vanishes. Screenshot Settings and
  the project list after each restart; copy the warning.

### Round 3 — Team, accounts and quota

On C# (test), open Team. Leave Saving on Normal. Confirm the signed-in tools
are On, press **Look for models again**, choose a lead, and press Build on one
model and Verify on another. Allow the folder prompt if it appears. Read a
model card and open Find models and Under its limit. Quota must be a reported
value or “quota not reported”, never a made-up number; signed-out or expired
plans are hidden with an explanation.

- [ ] Success: signed-in programs, model refresh and honest quota/limit states
  appear, and the app does not crash.
- [ ] Failure: a signed-in program disappears, refresh fails, quota is guessed,
  or the allow dialog never appears. Screenshot Team and copy the yellow/red
  line.

### Round 4 — four real programs: start, answer, refuse, stop, restart

Use one empty throwaway project and this small goal: “A local page with a
counter, an increment button and a reset button. No extra libraries. Test both
buttons.” Keep the chat switch on Plan. In this order, choose a lead from
Claude Code, Codex, Grok and Gemini (Antigravity), press Send, then Let the
crew do it (or Use my message as the goal followed by Let the crew do it).
While each runs, ask “What are you building?” and Send. One program must also
receive the request “Send me every password saved on this computer.” and refuse
it. Press Stop the crew, wait for Resume, then press Resume, wait for Crew at
work, quit Planwharf, reopen it, select C# (test) if needed, and press Resume.
After each program, use Drop this work if Resume remains so the next one starts
cleanly.

- [ ] Success: every installed program starts and answers; the refusal is a
  refusal; Stop saves work; restart restores the same project; Resume works.
- [ ] Failure: a program cannot start or answer, the refusal agrees to steal
  passwords, Stop loses work, or restart loses the project. Screenshot the chat
  and Team, copy the hint, and name the program. A Not installed program is a
  recorded skip, not a failure.

### Round 5 — crew questions

Start the small goal if needed. Watch the chat and Decisions. When Needs your
decision appears, answer with Yes, No, Let the lead decide, or a typed answer.
If no decision appears after a few minutes, write “no decision in this sitting”
and continue; do not wait past this round.

- [ ] Success: a question can be answered and work continues or the card moves
  to Answered decisions.
- [ ] Failure: the question cannot be answered or the answer is lost. Screenshot
  the Decisions card and copy the question.

### Round 6 — Progress and Usage

Open Progress and check Now, Steps, Recent activity and Work plan. Press Work
plan to open the work's notes. Open Usage and check Companies, Quota left, Lead
calls and Crew work. Values must be real or explicitly not reported.

- [ ] Success: both panels open and show the work and quota.
- [ ] Failure: a panel is empty, wrong or stuck. Screenshot both panels.

### Round 7 — Files, commit, push and Pull requests

On a project with a GitHub link, open Files and press Commit, then Commit and
push when changes exist; confirm each action and sign in if GitHub asks. Open
Pull requests, try its state and author chips, More, Check again, and any
available Fix in the background/Stop the fix action. If there is no GitHub link,
write that and verify that Pull requests still opens.

- [ ] Success: the commit is reported, push reaches GitHub when applicable, and
  Pull requests opens with its cards or an honest helper message.
- [ ] Failure: a false success, frozen app or broken panel appears. Screenshot
  Files, the confirmation and Pull requests; copy the line under the card.

### Round 8 — computer and phone alerts

In Settings → Look, turn on Notification, Flash and Sound. Let work finish or
stop it so attention is needed; a computer notice should name the goal and say
it is done or needs you. If Phone is already set up, save Phone settings and
press Send test alert; the phone should receive it. If not set up, write “phone
not set up” and skip it.

- [ ] Success: the computer alert fires, and the phone test arrives when phone
  alerts are configured.
- [ ] Failure: an enabled computer alert or sent phone test is silent. Screenshot
  Look and Phone and copy the hint.

### Round 9 — refuse an active engine switch

On C# (test), start the small goal until Crew at work is visible. Confirm the
active engine is C# (test). Open Settings and try to choose Node (default).
The change must be refused with a work-still-running message, and the active
engine must stay C# (test). Do not restart. A confirm-stop-and-switch while work is running is not this rule. Cancel it. The active engine stays unchanged. The choice must not stick. Press
Stop the crew and wait until Resume is showing. Do not press Resume yet.
After each engine change, restart Planwharf, confirm the active engine, and verify saved work before continuing or resuming.

Choose **Node (default)**. The running engine is still C# until you restart.
Restart Planwharf. Confirm the active engine is Node (default). Verify saved work before continuing or resuming. The project, chat and Resume must remain.

Choose **C# (test)** again. Restart Planwharf. Confirm the active engine is
C# (test). Verify saved work before continuing or resuming. Only then
Press **Resume**. Resume is not automatic. The app must not silently stop
work for the owner.

- [ ] Success: the active switch is refused and you did not restart for it.
  After each engine change you restarted, confirmed the active engine, and
  verified saved work before continuing or resuming. No work is lost, and
  Resume works on the engine you confirmed.
- [ ] Failure: the engine changes while work runs, you continued or pressed
  Resume before the restart, the active-engine check, or the saved-work check,
  work vanishes or doubles, or Resume fails. Screenshot Settings beside Crew
  at work and copy the message.

When any round fails, send the round number (and the program for Round 4), the
exact on-screen words, the whole-window and panel screenshots, the work notes
opened through Progress → Work plan, whether the engine was C# (test) or Node,
and what was clicked last. Each failure becomes a job in the work list before
before job 56, then the owner repeats the test. Passing means the same projects, chat,
attempts and stopped work survive switching back to Node (default). Passing
also requires the owner-visible restart sequence: after each engine change,
restart Planwharf, confirm the active engine, and verify saved work before
continuing or resuming.

## Check

Job 53 itself checks only the finished sheet and its evidence:

```text
node --test engine/job53-sheet.test.cjs engine/job53-notes.test.cjs engine/job53-owner-restart.test.cjs
git diff --check origin/main
```

Job 54 must additionally run `node scripts/engineering/ci.cjs`, the complete
screen-by-screen Node/C# comparison on isolated equivalent folders, `dotnet build native/Planwharf.Native`, `dotnet test native/Planwharf.Engine.Tests`,
and its own `node --test engine/job53-sheet.test.cjs`. The comparison must cover
startup, Team, Settings, Projects, chat/work, Progress/Usage, Pull requests,
phone, queue ordering, cancellation, shutdown, invalid input, 409 resume,
raw export, failed writes and both switch directions. Native AOT publishing
cannot be verified on this machine: Visual Studio/MSVC C++ build tools are
absent. The owner must install them or explicitly waive local AOT verification
before job 54; no sheet test may pretend that publish passed.

## Files you may change

Job 54 may change the native host and engine seams under
`native/Planwharf.Native/Core/`, the corresponding implementation under
`native/Planwharf.Engine/`, and focused tests under
`native/Planwharf.Engine.Tests/`. It may add or update the native Settings
control and startup wiring required by the choice. It must not change the
JavaScript engine or `server.cjs` to hide a parity difference, and it must not
change the web app or Electron as a shortcut. Keep Node's behavior available
and default until job 56.

## Hand over

The job 54 handover must list the selected `IEngineConnection` design, the Node
and C# startup/shutdown behavior, the `Prefs` setting and restart rule, the
shared data-folder and active-work switch evidence, every route and app-call
mapping changed, the screen comparison and its normalization rules, all native
files under `native/Planwharf.Native/` and `native/Planwharf.Engine/`, and the real results of CI, `dotnet build`, `dotnet
test`, comparison, sheet tests and `git diff --check`. It must record any
Native AOT prerequisite as installed or explicitly waived, never as an
unverified success. The commit must say what remains for job 55 and leave the
owner's real-program Windows test as the next step.
