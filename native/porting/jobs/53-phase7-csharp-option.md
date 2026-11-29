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

_Written by a later part of this job._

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
