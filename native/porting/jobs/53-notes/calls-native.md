# Inventory A: every call the native app makes to the Node engine

Inspection of `native/Planwharf.Native/` and `native/Planwharf.Native.Tests/` against `server.cjs` and `planwharf.cjs`. One row is one HTTP method and path. Query strings and body shapes sit in that row. The same path from several buttons is still one row, and every button is named.

The line in the C# column is the line that contains the route string. The trigger column names the screen line that reaches it. Response fields are only the names the C# reads. A field the route can return, and that no C# reads, is not listed.

Strings sent through `Strings.T` are the current language. The English source is quoted below.

Files under `native/Planwharf.Native/` that were read and that build no `/api` path: `App.cs` (it only starts `ServerHost`), `Program.cs`, `Prefs.cs`, `ProjectDialog.cs`, `ChatModeBar.cs`, `SavingModeBar.cs`, `ConfirmDialog.cs`, `DesktopAlerts.cs`, `Look.cs`, `Palette.cs`, `Core/Markdown.cs`, `Core/TextRuns.cs`, `Core/CommitMessages.cs`. `Core/PipelineView.cs` reads job files from disk and does not call the engine. See Pipeline.

## How the engine process is started and stopped

`ServerHost` (`native/Planwharf.Native/Core/ServerHost.cs`) is the only starter. `App.OnFrameworkInitializationCompleted` (`App.cs:45`) builds one host and `App.StartAsync` (`App.cs:58`) waits up to 60 seconds for an address, then `MainWindow.Connect` gets a `PlanwharfApi` pointed at that address.

Node. `FindNode` (`ServerHost.cs:59-65`) looks for `node.exe` (Windows) or `node` in `node/` and `node/bin/` under `AppContext.BaseDirectory`, then falls back to the name `node` on `PATH`. `StartAsync` (`ServerHost.cs:77-78`) runs that program with one argument, the full path of `planwharf.cjs` in the app folder, working directory the app folder, no window, stdout and stderr redirected. If the process cannot start, the owner sees `Node.js could not start (…)`. Install Node.js 18 or newer (`ServerHost.cs:105`).

App folder. `FindAppFolder` (`ServerHost.cs:49-56`) prefers `<exe>/app` when that folder contains `planwharf.cjs`. Otherwise it walks parents until a folder contains both `planwharf.cjs` and `server.cjs`. Missing files: the owner sees `Planwharf's app files were not found next to the program` (`ServerHost.cs:70`).

Data folder. `ResolveDataFolder` (`ServerHost.cs:23-28`): an explicit constructor argument wins; else the environment variable `PLANWHARF_DATA` (full path, trimmed); else `DefaultDataFolder` (`ServerHost.cs:39-46`).

| System | Folder |
| --- | --- |
| macOS | `~/Library/Application Support/Planwharf/data` |
| Windows | `%APPDATA%\Planwharf\data` (`SpecialFolder.ApplicationData`, created if needed) |
| Linux, and any system where that folder path is empty | `~/.config/Planwharf/data` |

The notebook is `<data>/plan.json`. On a first start, if `plan.json` is missing and `<app>/fixtures/starter-notebook.json` exists, that file is copied (`ServerHost.cs:72-75`). The folder is created before launch (`ServerHost.cs:71`).

Address. The child prints a line of its own. `ReadAddress` (`ServerHost.cs:13` and `:34`) matches `http://127.0.0.1:<port>` or `Planwharf already running: http://127.0.0.1:<port>`. A fresh start prints the URL alone on the second line of one `console.log` (`planwharf.cjs:349`). Both stdout and the exit handler (`ServerHost.cs:89-102`) can set the address. The app does not choose the port. `planwharf.cjs` uses `PORT` or 4173 (`planwharf.cjs:29`). Unless `PORT` was set explicitly, and unless the port is 0, it tries each port from that start through start plus 20 while the error is `EADDRINUSE` (`planwharf.cjs:142-149`), bound to `127.0.0.1` (`planwharf.cjs:161`). The native process inherits the environment, so a `PORT` already set outside is passed through. `ServerHost` itself does not set `PORT`.

`native.log`. `LogFile` is `<data>/native.log` (`ServerHost.cs:19`). `StartAsync` appends every stdout and stderr line (`ServerHost.cs:86-90`), shared read/write/delete, auto-flush. The file stays open until dispose, and dispose closes it last because Windows locks an open file (`ServerHost.cs:113`, `:127`).

Stop. `DisposeAsync` (`ServerHost.cs:114-128`). If the child is still running, `POST {address}/api/app/quit` with body `{}`, timeout 5 seconds, then wait 10 seconds, then kill the process tree and wait 5 more seconds. If the child has already exited but an address was learned (the already-running case), the same quit POST is sent to that address. Every failure of the quit POST is swallowed. `App.cs:48` calls dispose on shutdown. `App.cs:50` also calls it on `ProcessExit` and waits up to 15 seconds, so logout or a kill signal still asks the engine to quit.

Environment passed to the child (`ServerHost.cs:79-82`): `PLANWHARF_NO_WINDOW=1`, `PLANWHARF_DESKTOP=1`, `PLANWHARF_DESKTOP_VERSION` set to the native version (`App.Version`), `PLANWHARF_PLAN` set to the `plan.json` path. `PLANWHARF_DATA` is read by the native app only. It is not copied into the child. The attempts folder is derived by `planwharf.cjs` as `<data>/.attempts-plan` next to `plan.json` (`planwharf.cjs:18-19`).

## An engine already running on the same data

The native app does not probe ports. The Node launcher does, and the app reads what it prints.

`planwharf.cjs` `acquireApp` (`planwharf.cjs:240-292`) locks `<attempts>/app-instance.json`. If a live Planwharf pid already owns this `plan.json`, the launcher `GET`s `{url}/api/app` (this GET is inside Node, not in C#) and checks `pid`, `planFile` and `attemptsDir`. On a match it prints `Planwharf already running: {url}` and exits (`planwharf.cjs:297-304`). Because `PLANWHARF_NO_WINDOW` is `1`, it does not `POST /api/planwharf/window`. `ServerHost` treats that printed line as the address and later quits that engine on dispose (`ServerHost.cs:121-124`).

If the lock exists but `/api/app` does not answer, the launcher throws text containing `is not responding` (`planwharf.cjs:292`). `ServerHost.cs:99-100` shows the owner: an earlier Planwharf is stuck, close `node.exe` in Task Manager, then open Planwharf again. Any other early exit shows `Planwharf stopped while starting. See {native.log}` (`ServerHost.cs:101`). If neither an address nor an exit arrives within 60 seconds, the owner sees `Planwharf did not start within 60 seconds. See {native.log}` (`ServerHost.cs:108`, timeout from `App.cs:58`). The process may have printed other lines. The timeout is the missing address, not an empty log.

## Polling

After `Connect` (`MainWindow.cs:219-224`) a UI timer fires every 2 seconds and calls `RefreshAsync`. `ticks` starts at 0 (`MainWindow.cs:71`). The tick uses `readOnly: ticks++ % 5 != 0`, so a tick whose counter is a multiple of 5 is the full read (`?x=1`) and the other four are read-only. The first timer tick is therefore a full read, then four read-only ticks, then a full read about every 10 seconds. The call on connect is an extra full read and does not increment `ticks` (`MainWindow.cs:224`). `RefreshAsync` (`MainWindow.cs:274-285`) skips if a refresh is already running. A failure sets the hint to `Planwharf is not answering: ` plus the exception message. The owner sees it. The timer stops when that window closes (`MainWindow.cs:223`). A 20-second timer (`MainWindow.cs:104`) only redraws the clock. It does not call the engine.

While a chat message is in flight, a second timer every 900 ms calls the same refresh, always read-only (`MainWindow.Chat.cs:221-225`). It stops when no project is waiting.

When the Pull requests panel is open and the last payload has a non-empty `fixing` array, every fourth 2-second tick (about every 8 seconds) reloads pull requests (`MainWindow.cs:281`).

The engine's own monitor (`server.cjs:112`, `monitorIntervalMs`, default 4000) is inside the Node process. The app does not call it.

There is no heartbeat from this app. `POST /api/app/heartbeat` is sent by `chat-ui.js`, not by `Planwharf.Native`.

## Where the app needs a separate HTTP process

`PlanwharfApi` (`PlanwharfApi.cs:11`) is one `HttpClient` whose base address is the printed URL. Timeout is 15 minutes. No call passes a cancellation token. Closing the window does not cancel an in-flight ask. It posts quit, which shuts the process. The app never calls `POST /api/orchestrator/ask/cancel`.

Posts from `PlanwharfApi` use `Content-Type: application/json` with no charset (`PlanwharfApi.cs:17-19`). A non-success status throws `InvalidOperationException` with `error`, else `reason`, else `Request failed (status)` (`PlanwharfApi.cs:23`). `GET` uses `GetStringAsync`, which throws on a non-success status and does not read `error` or `reason`.

The quit POST is a second client, 5-second timeout, body `{}`, and its content type includes a charset (`ServerHost.cs:118` and `:124`). The quit route does not check the content type (`server.cjs:450-454`). Success body `{ ok: true }` is not read. Failures are swallowed.

`ResumeOrAskAsync` (`PlanwharfApi.cs:43-52`) is the exception to the throw rule: HTTP 409 with `requiresConfirmation` true is returned to the caller so the owner can be asked.

Things the app cannot do as a library call, because they happen in the child:

- The listen port, the lock file, and the `Planwharf already running` line.
- `PLANWHARF_NO_WINDOW`, `PLANWHARF_DESKTOP`, `PLANWHARF_DESKTOP_VERSION`, `PLANWHARF_PLAN`.
- The 15-minute HTTP timeout and the 5-second quit timeout.
- Windows the engine opens: skills open a folder or a text file (`openFolder` / `openText` in the skills route). A commit or push can open a GitHub sign-in window. The hint says so (`MainWindow.cs:993`). With `PLANWHARF_NO_WINDOW=1` the launcher does not open the Planwharf window (`planwharf.cjs:348`). The phone listener, Telegram polling and Ollama probe run inside the engine after the settings posts. The app only sees their JSON.
- Update download is not the engine. `NativeUpdater` fetches `https://api.github.com/repos/.../releases/latest` and a GitHub asset URL (`NativeUpdater.cs:90` and `:107`). It does not call `POST /api/app/updates/install`.

## Startup and the snapshot

| Method and path | C# line | Trigger | Request fields | Response fields the app reads | Failure |
| --- | --- | --- | --- | --- | --- |
| `GET /api/orchestrator?readOnly=1` or `GET /api/orchestrator?x=1`, and `&team=` plus the escaped project id when a project is selected (`PlanwharfApi.cs:29`) | `PlanwharfApi.cs:29`, called as `SnapshotAsync` | Every 2 seconds from `MainWindow.cs:220`. Read-only on four ticks out of five. `?x=1` on every fifth tick and on the first connect (`MainWindow.cs:224`). Also every 900 ms while a chat reply is pending (`MainWindow.Chat.cs:224`). Also after almost every button, because `DoAsync` (`MainWindow.cs:1434`) refreshes with `?x=1`. | No body. `readOnly=1` is a quick read. `x=1` is the full read (the server runs a tick). `team` is the selected project id, or omitted when none is selected. | The whole JSON object is stored as the snapshot (`MainWindow.cs:247`). Fields actually read are listed under Snapshot fields. `WorkAlerts.Decide` (`WorkAlerts.cs:23`) compares the new snapshot with the previous one and may show a desktop alert. | Shown. Hint text `Planwharf is not answering: ` plus the message (`MainWindow.cs:283`). |
| `POST /api/app/quit` | `ServerHost.cs:118` if this app started the process and it is still running. `ServerHost.cs:124` if this app attached to an engine that was already running. | Once, when the window shuts down, the process exits, or dispose runs (`App.cs:48` and `:50`). | `{}` | Nothing. | Swallowed (`catch` on both lines). If the child does not exit within 10 seconds it is killed. |

`GET /api/app` is not called by the app. It is called by the Node launcher (see above) and by a test (see Test-only calls).

## Chat and work

| Method and path | C# line | Trigger | Request fields | Response fields the app reads | Failure |
| --- | --- | --- | --- | --- | --- |
| `POST /api/orchestrator/ask` | `PlanwharfApi.cs:33` | Send button and Enter (`MainWindow.cs:166` and `:173`) call `SendAsync` (`MainWindow.Chat.cs:227`). Once per message. | `projectId`, `question`, `chatSessionId`. The session is `chat-` plus 8 hex characters, created once per project for this window (`MainWindow.Chat.cs:217`). The overload without `chatSessionId` (`PlanwharfApi.cs:32`) has no caller. | Nothing from this response. The reply, thinking text and tool request arrive later on the snapshot (`asks`). | Shown in the hint (`MainWindow.Chat.cs:228`). |
| `POST /api/orchestrator/chat-mode` | `PlanwharfApi.cs:36` | Chat mode bar, one click (`MainWindow.cs:147`). | `projectId`, `mode`. The bar sends `talk` or `plan` (`ChatModeBar.cs:14-15`). | Nothing. The next snapshot's project `chatMode` is what the screen shows. | Shown by `DoAsync` (`MainWindow.cs:1432`). |
| `POST /api/orchestrator/autonomy` | `PlanwharfApi.cs:38` | Let the crew do it sends `enabled: true` (`MainWindow.cs:1485`). Stop the crew sends `false` (`MainWindow.cs:1488`). Stop now and a timed stop (`StopProjectAsync`, `MainWindow.Chat.cs:152`) send `false` only when autonomy is on and `stopReason` is empty (`MainWindow.Chat.cs:157-161`). Otherwise they skip this post. Update now sends `false` for each project that must be checkpointed (`MainWindow.Settings.cs:527`). | `projectId`, `enabled` (bool). | Only the Stop-now path reads it: `projects` (array), each `id`, `canStop` (`MainWindow.Chat.cs:162-163`). The other callers ignore the body. | Shown by `DoAsync`, except Update now, which swallows every failure of this post (`MainWindow.Settings.cs:527`), and except the local check that does not call when nothing is running (`MainWindow.Chat.cs:158`). |
| `POST /api/orchestrator/stop` | `PlanwharfApi.cs:39` | After the Stop-now autonomy post, if that project's `canStop` is true (`MainWindow.Chat.cs:163`). If autonomy was skipped, the same `canStop` is read from the snapshot row. Stop the crew always tries it and swallows a failure (`MainWindow.cs:1489`). Stop work (`MainWindow.cs:1500`). Update now, per project (`MainWindow.Settings.cs:528`). | `projectId` only. The route also allows `megaTaskId`. The app does not send it. | Nothing. | Shown, except Stop the crew (`catch` with comment `nothing running`, `MainWindow.cs:1489`) and Update now when the exception is `InvalidOperationException` and the message contains `no running` or `nothing to stop` (`MainWindow.Settings.cs:529` and `:544-545`). Any other update-stop error is shown. |
| `POST /api/orchestrator/mode` | `PlanwharfApi.cs:34` | Let the crew do it, only when the snapshot `mode` is not already `auto` (`MainWindow.cs:1484`). Settings toggle `Let the lead start approved work by itself` (`MainWindow.Settings.cs:248`). | `mode`: `auto` or `manual`. | Nothing. The screen reads snapshot `mode` afterwards. | Shown by `DoAsync`, or by the main-button `catch` (`MainWindow.cs:1503`). |
| `POST /api/orchestrator/approve` | `PlanwharfApi.cs:56` | Approve and start, once (`MainWindow.cs:1491`). | `projectId`, `megaTaskId` (from the project row `megaTaskId`). | Nothing. | Shown (`MainWindow.cs:1503`). |
| `POST /api/orchestrator/resume` | `PlanwharfApi.cs:47` | Resume, up to twice (`MainWindow.cs:1495` then `:1498`). `ResumeAsync` (`PlanwharfApi.cs:40`) is the same path with only `projectId` and has no caller. The first Resume uses `ResumeOrAskAsync` with `confirmChanges` false, which sends the same body. | First: `projectId`. Second, only after the owner confirms: `projectId`, `confirmChanges: true`. | `requiresConfirmation` (bool). When true, `diff.changes` (array of strings, first five shown) (`MainWindow.cs:1423` and `:1496`). A 409 with that flag is not an error. | Any other non-success is shown (`PlanwharfApi.cs:51`, `MainWindow.cs:1503`). If the owner declines the confirm dialog, the second call is not sent. |
| `POST /api/orchestrator/reset` | `PlanwharfApi.cs:55` | Drop stopped work, after a confirm (`MainWindow.cs:1465`). | `projectId`. | Nothing. | Shown by `DoAsync`. |
| `POST /api/orchestrator/add-to-work` | `PlanwharfApi.cs:195` | Add to this work, on a lead reply, once (`MainWindow.Chat.cs:411`). | `projectId`, `addition` (text taken from the reply, not typed again). The overload with only `projectId` (`PlanwharfApi.cs:195`, `addition == null`) has no UI caller. | Nothing. | Shown by `DoAsync`. |
| `POST /api/orchestrator/crew` | `PlanwharfApi.cs:184` | Step model menu, once (`MainWindow.cs:1441`). A working step asks first. | `projectId`, `assignments`: one entry, step id to model id. | Nothing. The route can return `message`. The app does not read it. | Shown by `DoAsync`. |
| `POST /api/supervisor/ignore` | `PlanwharfApi.cs:191` | Ignore on a supervisor alert (`MainWindow.cs:419`). | `projectId`, `alertId`. | Nothing. Alerts are read from the snapshot (`supervisor.projects[].alerts`). | Shown by `DoAsync`. |
| `POST /api/providers/policy` | `PlanwharfApi.cs:95` | Before the lead answers, if that tool still needs an OK (`MainWindow.Chat.cs:202`, `EnsureOkAsync`). Also the Team chip Works without asking (`MainWindow.Team.cs:101`). Once per tool. | `id` (provider id), `policy.alwaysApprove` (bool). The chat path only sends `true`. Team sends the opposite of the current value. | Nothing. The screen reads snapshot `providers[].policy.alwaysApprove` and `models[].alwaysApprove`. | Shown. The chat path shows it before the ask (`MainWindow.Chat.cs:215`). Team uses `DoAsync`. |
| `GET /api/plan` | `PlanwharfApi.cs:200` inside `SaveGoalAsync`. The same GET is also `PlanwharfApi.cs:58` for other saves. See Projects. | Let the crew do it, only when the chat suggested a goal and the owner confirmed (`MainWindow.cs:1481`). Also Use my message as the goal (`MainWindow.Chat.cs:299`). Once, immediately before `POST /api/revisions`. | No body. | `version` (string) only. The `plan` object is not read. | Shown. The main button uses `MainWindow.cs:1503`. Use my message as the goal uses `DoAsync`. |
| `POST /api/revisions` | `PlanwharfApi.cs:201` | Same two buttons, immediately after the GET. | `version` from the GET. `projectId`. `draft.title` is the translation of `Goal from the chat`. `draft.direction` is the goal text. `draft.state` is the translation of `Not started.` `draft.closed` and `draft.open` are empty arrays. | Nothing. | Shown the same way as the GET. |
| `POST /api/models/roles` | `PlanwharfApi.cs:176` via `BenchAsync` (`PlanwharfApi.cs:89`) | Bench this model, from the chat command (`MainWindow.Chat.cs:183`) and from the Team chip (`MainWindow.Team.cs:248`). | `projectId`, `id` (model id), `roles`: `orchestrator`, `worker`, `verifier`, `reviewer`, `supervisor`, each `false`. | Nothing. | Shown by `DoAsync`. |

The work card also answers a decision inline. Those two posts are the same paths as the Decisions panel and are listed once, under Decisions. The inline lines are `MainWindow.cs:718` (answer) and `MainWindow.cs:725` (delegate).

## Team and models

Opening Team does not call a team route. It reads the latest snapshot. These posts run on a click, then `DoAsync` refreshes with `GET /api/orchestrator?x=1`.

| Method and path | C# line | Trigger | Request fields | Response fields the app reads | Failure |
| --- | --- | --- | --- | --- | --- |
| `POST /api/orchestrator/saving-mode` | `PlanwharfApi.cs:37` | Saving bar at the top of Team, one click (`MainWindow.Team.cs:26`). | `projectId`, `mode`: `normal`, `safe`, or `ultra-safe` (`SavingModes.cs:8-11`). | Nothing. The title reads project `savingMode` from the next snapshot. | Shown by `DoAsync`. |
| `POST /api/orchestrator/lead` | `PlanwharfApi.cs:168` | Lead menu in Team (`MainWindow.Team.cs:40`). Also the welcome-card lead menu (`MainWindow.Chat.cs:497`). | `id` (model id), `projectId`. Both callers pass a project id. The body with only `id` (`PlanwharfApi.cs:168`, `projectId == null`) has no caller. Before this post, `SetLeadAsync` posts `POST /api/models/roles` with `roles.orchestrator: true` when its third argument is false (`PlanwharfApi.cs:167`). Both callers pass `TeamModel.Lead`. That flag is true only when the model's id is already the current lead (`TeamView.cs:81`). It is not `roles.orchestrator`. The Team menu runs only when the chosen id is not the current lead, so that click always sends the roles post first. The welcome card can re-select the current lead and then sends only this lead post. The parameter is named `hasRole`. The comment says the lead needs the orchestrator role. The value passed is the current-lead flag, not the role. | Nothing. The screen reads snapshot `selectedOrchestratorId`, else `orchestratorId`. | Shown by `DoAsync`. |
| `POST /api/orchestrator/lead-allowed` | `PlanwharfApi.cs:173` | Lead chip on a model card (`MainWindow.Team.cs:238`). | `id`, `allowed` (bool), `projectId`. The body without `projectId` has no caller. | Nothing. The screen reads `models[].leadAllowed`. | Shown by `DoAsync`. |
| `POST /api/models/roles` | `PlanwharfApi.cs:176` | Build chip and Verify chip (`MainWindow.Team.cs:241-242` and `:361`). Bench is the same path and is listed under Chat. | `id`, `projectId`, `roles`: one key, `worker` or `verifier`, set to the opposite of the chip. | Nothing. The screen reads `models[].roles.worker`, `roles.verifier`, and `roleEligibility` for those names plus `orchestrator`. `roles.reviewer` is not shown. The comment in `TeamView.cs:85` says review is not a role. | Shown by `DoAsync`. |
| `POST /api/models/roles/many` | `PlanwharfApi.cs:180` | All and None under Find models (`MainWindow.Team.cs:169`). | `ids` (the models currently shown), `roles` with one key `worker` or `verifier` and a bool, `projectId`. The body without `projectId` has no caller. | Nothing. | Shown by `DoAsync`. |
| `POST /api/catalog/settings` | `PlanwharfApi.cs:93` | On / Off on an AI tool (`MainWindow.Team.cs:97`). | `providerId`, `enabled` (bool). The route also accepts `showAll` and `allModelsEnabled`. The app sends neither. | Nothing. The screen reads `providers[].enabled` and `models[].providerEnabled`. | Shown by `DoAsync`. |
| `POST /api/accounts` | `PlanwharfApi.cs:97` | Add another account, only when the tool id equals its adapter and the adapter is `claude` or `codex` (`MainWindow.Team.cs:103-108`). | `providerId`. | `signInCommand` only (`MainWindow.Team.cs:109`). Shown as selectable text. `folder` and `snapshot` are not read. | Shown by `DoAsync`. |
| `POST /api/models/refresh` | `PlanwharfApi.cs:96` | Look for models again (`MainWindow.Team.cs:119`). | Empty object `{}`. | Nothing. The model list comes from the next snapshot. | Shown by `DoAsync`. |
| `POST /api/providers/connections` | `PlanwharfApi.cs:108` | Connect, on the API connection form (`MainWindow.Team.cs:212`). | `id` (derived from the label: lower case, non-letters become `-`, at most 60 characters, prefixed with `api-` when it does not start with a letter, `PlanwharfApi.cs:102-105`), `label`, `adapter` always `api`, `baseUrl`, `apiProtocol` `openai` or `anthropic` (`MainWindow.Team.cs:212`), `modelIds` (comma-separated box), `toolsEnabled` (checkbox). `authEnv` only when the environment-variable box is not blank. | Nothing. A failure message has the prefix `API_CONFIGURATION_INVALID:` stripped before it is shown (`MainWindow.Team.cs:216`). | Shown on the form, not only in the hint. |
| `POST /api/projects/tools` | `PlanwharfApi.cs:113` and `:114` | Settings, advanced Tools toggles, no model id (`MainWindow.Settings.cs:237`). Team, Limit and tools, with the model id (`MainWindow.Team.cs:261`). Chat, Turn on {tool} for {lead} (`MainWindow.Chat.cs:422`). | `projectId`, `tools`: one of `mcp`, `browser`, `hooks`, `memory` to a bool (`MainWindow.Settings.cs:20-25`, `ModelToolsView.cs:7`). `modelId` on the Team and chat calls. The chat sends `modelId` only when the ask has one. The settings call omits it. | Nothing from the POST. The screen reads snapshot `projectTools[projectId]` (`MainWindow.Settings.cs:227`) and `projectToolSettings[projectId].models[modelId]`, else `.default`, else the flat `projectTools` (`ModelToolsView.cs:11-16`). | Shown by `DoAsync`. Turning MCP on asks first and does not post if the owner says no. |
| `POST /api/models/quota-limit` | `PlanwharfApi.cs:125`, `:126`, `:127`, `:129`, `:130`, `:131` | Limit editor on a model card. Save for this model (`MainWindow.Team.cs:302`). No limit for this model (`:305`). Reset this model (`:317`). Save for the company (`:298`). No limit for the company (`:311`). Reset the company (`:323`). The No limit chip picks one of reset-company, reset-model, or no-limit (`:350`). | Per model: `id`, plus either `fiveHourPercent` and `weeklyPercent`, or `none: true`, or `reset: true`. Per company: `pool` instead of `id`, and the same three shapes. | Nothing. The screen reads `models[].quotaLimit` (`none`, `custom`, `source`, `pool`, `fiveHourPercent`, `weeklyPercent`), `quotaWindows.fiveHour`, `quotaWindows.weekly`, `lowQuota`. | Shown by `DoAsync`. |
| `GET /api/orchestrator/auto-switch` | `PlanwharfApi.cs:121` | Every time Settings opens (`MainWindow.Settings.cs:42`), and again on Check for updates and Read again because those reload settings. | No body. | `enabled` (missing counts as on), `thresholdPercent` (default 35 if missing), `fiveHourPercent` (falls back to the threshold), `weeklyPercent` (same) (`MainWindow.Settings.cs:271-275`). If the GET throws, the Model switch section is hidden (`MainWindow.Settings.cs:42`). | Swallowed on load. A later save failure is shown. |
| `POST /api/orchestrator/auto-switch` | `PlanwharfApi.cs:123` | The switch (`MainWindow.Settings.cs:279`) sends only `enabled`. Save (`:286`) sends `enabled: true` plus the two percents. | `enabled`. With both numbers: also `fiveHourPercent`, `weeklyPercent`. The app never sends `thresholdPercent`. | The same four fields as the GET. The returned object replaces `autoSwitch`. | Shown by `DoAsync`. |

## Settings, other than phone and updates

Settings loads when the panel opens (`MainWindow.cs:261`, `LoadSettingsAsync` at `MainWindow.Settings.cs:37`). Each load is independent and a failure of one does not blank the others.

| Method and path | C# line | Trigger | Request fields | Response fields the app reads | Failure |
| --- | --- | --- | --- | --- | --- |
| `GET /api/settings` | `PlanwharfApi.cs:74` and `:75` | On open: `ProjectsRootAsync` (`MainWindow.Settings.cs:40`) and `SettingsAsync` (`:41`). Again after Save on the new-projects folder (`:154`). | No body. | `projectsRoot` (string, empty if missing) (`PlanwharfApi.cs:74`). `keepWorkPlan` (bool) (`MainWindow.Settings.cs:158`). Other keys are not read. The whole object is kept so a later save can compare `keepWorkPlan`. | Swallowed on open (`:40-41`). The folder shows empty and the switch shows off. A save failure is shown. |
| `POST /api/settings` | `PlanwharfApi.cs:77` and `:76` | Save under New projects (`MainWindow.Settings.cs:154`): `projectsRoot`. The Keep the work plan in git switch (`:162`): `keepWorkPlan`. | One of the two fields, not both. | The projects-root save ignores the POST body and GETs `projectsRoot` again. The keep-plan save stores the POST body and then reads `keepWorkPlan`. | Shown by `DoAsync`. |
| `GET /api/skills` | `PlanwharfApi.cs:143` | On open (`MainWindow.Settings.cs:43`). Read again (`:324`) reloads settings, including this GET. | No body. | `programs` (array). Each program: `label`, `cli`, `skillsFolder`, `instructions`, `settingsExist`, `skills` (array of `name`, `source`, `description`). | Swallowed. The section is omitted when `programs` is empty or the GET failed (`MainWindow.Settings.cs:43` sets an empty array). |
| `POST /api/skills/open` | `PlanwharfApi.cs:144` | Open skills folder, Edit instructions, or Open settings file (`MainWindow.Settings.cs:315`). | `cli` (the program's `cli`), `what`: `skills`, `instructions`, or `settings`. | `path`. The hint says `Opened ` plus that path. The engine opens the folder or file. The app does not. | Shown by `DoAsync`. |
| `POST /api/decisions/auto` | `PlanwharfApi.cs:141` and `:139` | Settings, advanced, `Let the lead decide new decisions by default` (`MainWindow.Settings.cs:264`): body `defaultEnabled`. Decisions panel toggle (`MainWindow.cs:1084`): body `projectId`, `enabled`. | One shape or the other, never both. | Nothing from the POST. The toggles read snapshot `defaultAutoDecide` and `autoDecide[projectId]`. | The settings toggle is shown by `DoAsync`. The panel toggle shows the message and does not use `DoAsync` (`MainWindow.cs:1087`). |

Look, language, and the three alert switches (notification, flash, sound) are `Prefs` on this computer. They do not call the engine. `WorkAlerts.Read` (`WorkAlerts.cs:8`) reads `alertNotification`, `alertFlash`, `alertSound` from that local JSON, not from a response.

## Projects

| Method and path | C# line | Trigger | Request fields | Response fields the app reads | Failure |
| --- | --- | --- | --- | --- | --- |
| `GET /api/plan` | `PlanwharfApi.cs:58` | Immediately before each of these posts: create (`PlanwharfApi.cs:69`), set place (`:85`), import (`:153`), start over (`:158`), remove (`:159`). Save-goal uses the direct GET at `:200`, listed under Chat (Let the crew do it, and Use my message as the goal). | No body. | `version` only. | Shown by the button that started the save. Create shows the hint (`MainWindow.cs:1455`). |
| `POST /api/projects` | `PlanwharfApi.cs:69` | New project, after the dialog (`MainWindow.cs:1450`). Once. If the folder is empty and `projectsRoot` is empty, the app throws locally and does not post (`PlanwharfApi.cs:66-67`). | `version`. `project.name`. `project.direction` is the constant `Not set yet: tell the lead in the chat what to build.` (`PlanwharfApi.cs:61`). `project.folder` only when the owner typed one. `createFolder` is true when the folder was left empty. | `plan.projects`, last item, `project.id` (`PlanwharfApi.cs:70`). That id becomes the selected project. | Shown in the hint (`MainWindow.cs:1455`). |
| `POST /api/place` | `PlanwharfApi.cs:85` | Save on This project (`MainWindow.Settings.cs:133`). | `version`. `project.id`, `project.folder`. `project.github` only when the link box is not empty. An empty link omits `github` (the server treats that as removing it, per the comment at `PlanwharfApi.cs:81`). | Nothing. The screen reads project `folder` and `github` from the next snapshot. `SetFolderAsync` (`PlanwharfApi.cs:79`) is the same POST without `github` and is called only from a test. | Shown by `DoAsync`. |
| `GET /api/project-export?projectId=` | `PlanwharfApi.cs:147` | Save project file (`MainWindow.Settings.cs:573`). The id is escaped. | No body. | The raw response text. It is written to the file the owner picked. No field is parsed. | Shown in the hint (`MainWindow.Settings.cs:580`). A non-success GET throws before any field is read. |
| `POST /api/project-import` | `PlanwharfApi.cs:153` | Open a project file (`MainWindow.Settings.cs:592`). The app refuses a file larger than 4 MB before posting (`:590`). A file that is not JSON throws locally (`PlanwharfApi.cs:152`). | `version`, `bundle` (the parsed JSON). The route also allows `folder` and `github`. The app sends neither. | `projectId`. `continue`: true when it is an object, or a bool true (`PlanwharfApi.cs:155`). The hint then says to press Resume, or only to check the folder. | Shown in the hint (`MainWindow.Settings.cs:598`). |
| `POST /api/start-over` | `PlanwharfApi.cs:158` | Start over, after a confirm (`MainWindow.Settings.cs:337`). | `version`, `projectId`. | Nothing. | Shown by `DoAsync`. |
| `POST /api/remove-project` | `PlanwharfApi.cs:159` | Remove project, after a confirm (`MainWindow.Settings.cs:345`). | `version`, `projectId`. | Nothing. The app then clears the selected project. The hint says the folder is untouched. | Shown by `DoAsync`. |

## Decisions

The Decisions panel also uses the snapshot key `decisionsInbox` when no GET has returned yet (`MainWindow.cs:1058`). The GET replaces that.

| Method and path | C# line | Trigger | Request fields | Response fields the app reads | Failure |
| --- | --- | --- | --- | --- | --- |
| `GET /api/decisions` | `PlanwharfApi.cs:133` | Opening Decisions, if nothing is loaded yet (`MainWindow.cs:268`). Again after an answer or a delegate while the panel is open (`MainWindow.cs:1180`, `:1198`, `:1272`). Not on the 2-second timer. The `force` argument of `LoadDecisionsAsync` is unused. | No body. | Parsed by `DecisionsInboxView.FromJson` (`native/Planwharf.Engine/DecisionsInbox.cs:64-89`): `openCount`, `open`, `answered`. Each item: `id`, `projectId`, `projectName`, `workId`, `workTitle`, `isPipeline`, `text`, `suggestion`, `breaks`, `at`, `answer`, `answeredAt`, `answeredBy`, `autoReason`, `stepStarted`. The tab badge uses `openCount`, else the length of `open` (`MainWindow.cs:293` and `:758`). | Swallowed (`MainWindow.cs:771`). The panel keeps the snapshot inbox. |
| `POST /api/decisions/answer` | `PlanwharfApi.cs:135` via `AnswerDecisionAsync`, and the direct `PostAsync` at `MainWindow.cs:718`. | Decisions panel: Yes, No, Send, and Change answer (`MainWindow.cs:1178` and `:1270`). Work-card decision: Yes, No, Send (`MainWindow.cs:718`). | `projectId`, `decisionId`, `answer`. Yes sends `yes`. No sends `no`. Send and Change answer send the typed text. | Nothing. | Shown in the hint. Buttons are re-enabled. Not swallowed. |
| `POST /api/decisions/delegate` | `PlanwharfApi.cs:137` and the direct post at `MainWindow.cs:725`. | Let the lead decide, on the panel (`MainWindow.cs:1196`) and on the work card (`MainWindow.cs:725`). | `projectId`, `decisionId`. | Nothing. | Shown in the hint. Buttons are re-enabled. |

## Pull requests

| Method and path | C# line | Trigger | Request fields | Response fields the app reads | Failure |
| --- | --- | --- | --- | --- | --- |
| `GET /api/prs?projectId=&state=&author=&offset=` | `MainWindow.cs:810` | Opening Pull requests (`MainWindow.cs:267`). A state chip (`open`, `merged`, `closed`) or an author chip (`all`, `planwharf`, `others`) (`MainWindow.cs:885-894`). More (`MainWindow.cs:907`) sends the next `offset`. While `fixing` is non-empty, about every 8 seconds (`MainWindow.cs:281`). Defaults: `state=open`, `author=all`, `offset=0` (`MainWindow.cs:64`). All four values are escaped. | No body. | `ok`, `reason`, `items`, `more`, `missing`, `state`, `author`, `summary.merged`, `summary.medianMergeMs`, `summary.neededFix`, `summary.failedChecks[].name`, `summary.failedChecks[].count` (`PanelViews.cs:185-195`). Each item (`PanelViews.cs:154-166`): `number`, `title`, `branch`, `url`, `state`, `openedAt`, `updatedAt`, `mergedAt`, `closedAt`, `durationMs`, `conflicts`, `checks[].name`, `checks[].state`, `byPlanwharf`, `canFix`, `fixStatus`, `fixText`, `fixProgress.model`, `fixProgress.startedAt`, `fixProgress.stage`, `fixProgress.activity`, `work.goal`, `work.startedAt`, `work.completedAt`, `work.lead`, `work.steps[].title`, `work.steps[].model`. A later page's `items` are appended. A bad later page keeps the rows already shown and sets a notice (`MainWindow.cs:813`). | A failed first page is shown as the panel message (`MainWindow.cs:832-836`). A failed later page is a notice. The rows stay. |
| `POST /api/prs/fix` | `MainWindow.cs:869` | Fix in the background (`MainWindow.cs:972`). | `projectId`, `number` (int). | Nothing. The panel reloads with the GET. | Shown in the hint (`MainWindow.cs:873`). |
| `POST /api/prs/fix/stop` | `MainWindow.cs:857` | Stop the fix, after a confirm (`MainWindow.cs:979`). | `projectId`, `number`. | Nothing. The panel reloads. | Shown in the hint (`MainWindow.cs:861`). |

`POST /api/prs/resolve` is never called.

## Progress, Usage, and files

Progress is the snapshot. It does not have its own route. `PanelViews.Progress` (`PanelViews.cs:49`) reads the selected project's `subTasks` (or `megaTask.subTasks`): `status`, `title`, `assignedModelId`, `modelId`. Timeline: `execution.timeline[]` with `projectId`, `type`, `createdAt`, `summary`, skipping types that start with `PR_FIX_`. Also `next`, `folder`, `timeLeft` (`minutes`, `endsAt`, `sure`, `longerThanUsual` in `ChatViews.cs:61-75`). The Work plan button opens `<folder>/.planwharf/plan.md` with the shell (`MainWindow.cs:1307`). That is not an HTTP call.

| Method and path | C# line | Trigger | Request fields | Response fields the app reads | Failure |
| --- | --- | --- | --- | --- | --- |
| `GET /api/provider-status` | `MainWindow.cs:780` | Opening Usage (`MainWindow.cs:266`). Once per open, not on the timer. | No body. | `status` (array). Each item: `up` (bool), `name`, `note` (`MainWindow.cs:781` and `:1346-1347`). | Swallowed (`MainWindow.cs:785`). The section stays on the last reading, or says it is checking. |
| `GET /api/repository?projectId=` and, when refresh is true, `&refresh=1` | `PlanwharfApi.cs:188` | The work card, once per project and work, without `refresh` (`MainWindow.cs:341`). Opening Files, if not cached (`MainWindow.cs:265`). Opening Settings, if not cached (`MainWindow.Settings.cs:46`), so the GitHub box can be prefilled. Check again and the post-commit reload send `refresh=1` (`MainWindow.cs:1397` and `:1008`). | No body. `projectId` is escaped. | The app keeps only the `repository` property (`PlanwharfApi.cs:188`). From that: `local.git`, `local.uncommitted`, `local.changes`, `comparison.ahead` (`WorkDetails.cs:124-127`). Files panel also reads `local.exists`, `local.branch`, `checkedAt` (`PanelViews.cs:123-132`). Settings reads `local.originRepository` to offer a GitHub link (`MainWindow.Settings.cs:56`). | Shown as the repo error on the card and in the Files panel (`MainWindow.cs:1016`). Not a dialog. |
| `POST /api/repository/commit` | `PlanwharfApi.cs:190` | Commit, Commit and push, and Push N commits (`MainWindow.cs:687` and `:998`). After a confirm. | `projectId`, `message`, `push` (bool). A push with nothing to commit sends `message` `push`. The app never sends a force flag. | `pushed` (bool), `commit`, `branch`, `prUrl` (`MainWindow.cs:999-1002`). | Shown in the hint and on the card (`MainWindow.cs:1005-1007`). |

Usage numbers other than company status come from the snapshot, not from this GET: `plans[]` (`id`, `label`, `readable`, `reason`, `leftPct`, `windows[].name`, `windows[].leftPct`, `windows[].resetAt`), `aiUsage.orchestrator` and `aiUsage.workers` (`model`, `calls`, `durationMs`, `outputTokens`), `stepOutcomes` or `aiUsage.stepOutcomes` (`model`, `steps`, `accepted`, `fixed`) (`PanelViews.cs:87-112`). The work card also reads `aiUsage.recent` (`megaTaskId`, `modelId`, `durationMs`, `tokens.input`, `tokens.output`, `tokens.cachedInput`) (`WorkDetails.cs:83-93`).

## Pipeline

No HTTP call. `PipelineViews.ReadProjectView` (`PipelineView.cs:128`) reads `<attempts>/pipeline/<projectId>/jobs` from disk. Nothing in `MainWindow` or the other native files calls `ReadProjectView`. The current window has no Pipeline panel that talks to `server.cjs`. If a pipeline job's questions show up, they show through `GET /api/decisions` (`isPipeline` on an item), which is listed under Decisions.

## Phone

| Method and path | C# line | Trigger | Request fields | Response fields the app reads | Failure |
| --- | --- | --- | --- | --- | --- |
| `GET /api/settings/phone` | `PlanwharfApi.cs:116` | Settings open (`MainWindow.Settings.cs:45`). | No body. | `ntfy.enabled`, `ntfy.topic`. `telegram.enabled`, `telegram.tokenConfigured`, `telegram.tokenPreview`, `telegram.paired`, `telegram.pairedUsername`, `telegram.pairedChatId`, `telegram.startCode`. `ollama.enabled` (missing counts as on), `ollama.model` (`MainWindow.Settings.cs:398-447`). | Swallowed. The section shows empty switches (`MainWindow.Settings.cs:45`). |
| `POST /api/settings/phone` | `PlanwharfApi.cs:117` | Save Phone settings (`MainWindow.Settings.cs:480`). Unpair (`:421`). New code (`:437`). | Save: `ntfy.enabled`, `ntfy.topic`, `telegram.enabled`, `ollama.enabled`, `ollama.model` (blank becomes `qwen2.5:3b`), and `telegramToken` only when a new token was pasted. Unpair: `telegram.unpair: true`. New code: `telegram.resetStartCode: true`. | The returned object is stored as `phone` and the same fields as the GET are read. | Shown by `DoAsync`. |
| `POST /api/settings/phone/ollama` | `PlanwharfApi.cs:119` | Test local model (`MainWindow.Settings.cs:490`). | Empty object `{}`. | `ok`, `installed`. Both must be true or the app throws a fixed sentence. The success hint uses the saved `ollama.model`, not a field of this response. | Shown by `DoAsync`. |
| `POST /api/settings/phone/test` | `PlanwharfApi.cs:118` | Send test alert (`MainWindow.Settings.cs:499`). | Empty object `{}`. | `result.ntfy` and `result.telegram`, and each `ok`. If both channels are missing, a fixed sentence. If either `ok` is false, another fixed sentence. | Shown by `DoAsync`. |

## Updates

The check goes to the engine. The download does not. `NativeUpdater` talks to GitHub. See the process section.

| Method and path | C# line | Trigger | Request fields | Response fields the app reads | Failure |
| --- | --- | --- | --- | --- | --- |
| `GET /api/app/updates` | `PlanwharfApi.cs:161` (`UpdatesAsync(false)`) | Settings open (`MainWindow.Settings.cs:44`). | No body. | `state`, `updateFailed`, `reason`, `available`, `latestVersion`, `currentVersion`, `releaseUrl` (`MainWindow.Settings.cs:363-382`). | Swallowed (`MainWindow.Settings.cs:44`). The comment says an offline check must not interrupt work. |
| `POST /api/app/updates/check` | `PlanwharfApi.cs:161` (`UpdatesAsync(true)`) | Check for updates / Check again (`MainWindow.Settings.cs:362`). | Empty object `{}`. | The same fields as the GET. | Swallowed the same way. The button has already set a local `state` of `checking`. |

`POST /api/app/updates/install` is never called. Update now (`MainWindow.Settings.cs:380`) runs `NativeUpdater.RunAsync`. Before it replaces the app it posts `POST /api/orchestrator/autonomy` and `POST /api/orchestrator/stop`, listed under Chat. Which projects: snapshot `projects[].id` where `canStop` is true or a `subTasks[].status` is `RUNNING` (`NativeUpdater.cs:239-247`). Those two fields are read from the snapshot, not from the updates route.

## Snapshot fields

`GET /api/orchestrator` is the body of the window. These are the names the C# reads. They are grouped by the screen that uses them. A name used on several screens is written once, on the first screen.

Top level, every refresh: `projects`, `asks`, `models`, `autonomy`, `execution`, `mode`, `modelsChecking`, `decisionsInbox`, `defaultAutoDecide`, `autoDecide`, `thinkingByProject`, `projectTools`, `projectToolSettings`, `providers`, `plans`, `selectedOrchestratorId`, `orchestratorId`, `leadBackups`, `leadOrder`, `aiUsage`, `stepOutcomes`, `supervisor`.

Chat and the project list (`ProjectView.cs`, `ChatViews.cs`, `MainWindow.Chat.cs`):

- Project: `id`, `name`, `savingMode`, `status`, `label`, `goal`, `goalStarted`, `chatMode`, `folder`, `github`, `megaTaskId`, `canStop`, `canResume`, `next`, `timeLeft`.
- `megaTask`: `id`, `title`, `status`, `nextAction`, `approvedAt`, `createdAt`, `completedAt`. Status `CANCELLED` hides the card.
- `subTasks`: `id`, `type`, `title`, `detail`, `plainLine`, `assignedModelId`, `status`, `waitingFor`, `takeover.fromModelId`, `fallbackFrom`.
- `results`: `summary`, `modelChange`, `subTaskId`, `status`, `testsReported`.
- `plain.summary`, `plain.summaryFrom`. `openDecisions[]`: `id`, `text`, `suggestion`.
- `dispatch[]`: `alive`, `modelId`, `label`, `startedAt`, `activitySession.events[].friendly`. Also `workerTail`, `workerLabel`.
- `asks[]`: `projectId`, `at`, `question`, `answer`, `orchestratorId`, `ms`, `thinking`, `toolRequest`. `diagnostic` is read only as "is this an object" (`ChatViews.cs:110`).
- `autonomy[projectId]`: `enabled`, `stopReason`.
- `thinkingByProject[projectId]`: `draft`, `thinking` (`MainWindow.Chat.cs:248-310`).
- `execution.megaTasks[]`: `projectId`, `createdAt`, `approvedAt`, `completedAt` (sorts the project list, `ProjectView.cs:108`).
- `execution.timeline[]`: `projectId`, `type`, `summary`, `createdAt`. The thread keeps types matching `ChatViews.cs:79`.
- `models[]` for a label: `id`, `label`. `modelsChecking` disables Let the crew do it (`MainWindow.Chat.cs:113`).

Desktop alert when work ends (`WorkAlerts.cs:27-50`): project `id`, `megaTask.id`, `megaTask.title`, `megaTask.status`, `goal`, `name`, and `autonomy[id].stopReason`. `GOAL_REACHED` raises "done". Any other non-empty `stopReason` raises "needs you" (`WorkAlerts.cs:47`). With an empty stop reason, status `COMPLETE` raises "done", and `FAILED`, `BLOCKED`, `PAUSED`, `READY_FOR_APPROVAL` raise "needs you". Other statuses raise nothing.

Team (`TeamView.cs:64-116`): model `id`, `label`, `plan`, `provider`, `providerId`, `quotaPoolId`, `roles` (`worker`, `verifier`; bench also treats `orchestrator` as a role), `roleEligibility` for `orchestrator`, `worker`, `verifier`, `available`, `unavailableReason`, `unavailableAt`, `enabled`, `leadAllowed`, `adapter`, `providerEnabled`, `alwaysApprove`, `quotaWindows.fiveHour`, `quotaWindows.weekly`, `lowQuota`, `quotaLimit.none`, `quotaLimit.custom`, `quotaLimit.source`, `quotaLimit.pool`, `quotaLimit.fiveHourPercent`, `quotaLimit.weeklyPercent`, `weight`, `catalogExcluded`, `neverUsable`, `planStatus`. Provider: `id`, `label`, `enabled`, `models` (the count), `policy.alwaysApprove`, `adapter`, `installed`, `installHint`. Plan row used for the percent: `id`, `readable`, `leftPct`. Also `leadBackups`, `leadOrder`, `selectedOrchestratorId`, `orchestratorId`.

Progress (`PanelViews.cs:49-65`): the project fields above, plus `subTasks[].modelId` when `assignedModelId` is empty, and `megaTask.subTasks` when `subTasks` is missing. Timeline types that start with `PR_FIX_` are skipped.

Usage (`PanelViews.cs:87-112` and `WorkDetails.cs:83-93`): `plans[].id`, `label`, `readable`, `reason`, `leftPct`, `windows[].name`, `windows[].leftPct`, `windows[].resetAt`. `aiUsage.orchestrator` and `aiUsage.workers`: `model`, `calls`, `durationMs`, `outputTokens`. `stepOutcomes` or, if that is missing, `aiUsage.stepOutcomes`: `model`, `steps`, `accepted`, `fixed`. `aiUsage.recent`: `megaTaskId`, `modelId`, `durationMs`, `tokens.input`, `tokens.output`, `tokens.cachedInput`.

Supervisor alerts (`WorkDetails.cs:117-120`): `supervisor.projects[].projectId`, `alerts[].active`, `alerts[].ignored`, `alerts[].id`, `alerts[].title`, `alerts[].message`. An alert with `active` false or `ignored` true is hidden.

Tools (`ModelToolsView.cs:11-18`): `projectToolSettings[projectId].models[modelId]` and `.default`, else `projectTools[projectId]`, keys `mcp`, `browser`, `hooks`, `memory`.

Decisions badge when the GET has not returned (`MainWindow.cs:293`): `decisionsInbox.openCount`, else `decisionsInbox.open`. The panel reads the same shape as `GET /api/decisions` when it falls back to the snapshot (`MainWindow.cs:1058`). Also `autoDecide[projectId]` and `defaultAutoDecide`.

## Test-only calls

`GET /api/app` is the only path the running app never requests and a test does. `ServerHostTests.cs:22` reads `version`. `ServerHostTests.cs:24` calls it again after dispose and expects a failure. The Node launcher also calls this path, as described above. The native window does not.

`POST /api/projects/tools` with `tools: null` is sent only by `ModelToolsServerTests.cs:35` and `:36`. Line 34 of that test sends an empty dictionary and a model id that is not on the team. The window always sends a dictionary of bools for a tool the owner toggled.

`SetFolderAsync` (`PlanwharfApi.cs:79`) is called from `TeamServerTests.cs:37` and not from the window. It is `POST /api/place` without `github`, which the window also sends when the GitHub box is empty.

Every other `PlanwharfApi` call in `native/Planwharf.Native.Tests/` uses a path the window also uses. `ResumeAsync` (`PlanwharfApi.cs:40`) has no caller in the app or in the tests. `AskAsync` without `chatSessionId` has no caller. `SetLeadAsync`, `SetLeadAllowedAsync`, `SetRolesAsync` and `SetRolesForManyAsync` with a null project id have no caller.

`PullPanelLoadTests.cs` compares a path to `/api/prs` inside a fake handler. It does not open a real engine.

## Calls with no matching route

None. Every path string in `native/Planwharf.Native/` is a route in `server.cjs`.

## Routes the app never calls

Confirmed in `server.cjs`. The native window does not request these. The web UI or the Node launcher may.

- `GET /` serves the static file `chat.html` (`server.cjs:396`, handler `:1388`). The same map holds `/chat.css`, `/chat-ui.js`, `/work-summary.js`, `/icon.svg`, `/ship.svg`.
- `GET /advanced`, `GET /index.html`, `GET /orchestrator.html`, and `GET /` when the query has `watch`, `view`, or `window`, redirect to `/` (`server.cjs:435-438`).
- `GET /api/app` (launcher and tests only).
- `POST /api/app/heartbeat` (`chat-ui.js` only).
- `POST /api/app/updates/install`.
- `POST /api/project-home`, `POST /api/notes`.
- `POST /api/planwharf/window` (the launcher calls it only when a window is allowed; the native app sets `PLANWHARF_NO_WINDOW=1`).
- `GET /api/settings/browser`, `POST /api/settings/browser`.
- `GET /api/attempts`, `POST /api/attempts`, `POST /api/focus`, `GET /api/execution`.
- `POST /api/orchestrator/propose`, `POST /api/orchestrator/research/propose`.
- `POST /api/orchestrator/research/approve`, `POST /api/orchestrator/research/stop`, `POST /api/orchestrator/research/resume`, `GET /api/orchestrator/research/report`.
- `POST /api/orchestrator/ask/cancel`, `POST /api/orchestrator/grill`, `POST /api/orchestrator/pause`, `POST /api/orchestrator/worker/stop`, `POST /api/orchestrator/model`, `POST /api/orchestrator/window`, `POST /api/orchestrator/start`.
- `GET /api/orchestrator/activity-sessions`.
- `POST /api/supervisor/settings`, `POST /api/supervisor/ask`. The app does call `POST /api/supervisor/ignore`.
- `GET /api/models/status`, `GET /models.json`.
- `POST /api/models/policy`, `POST /api/models/roles/bulk`, `POST /api/models/gold`.
- `POST /api/project-tools` (the same handler as `POST /api/projects/tools`, which the app does call).
- `POST /api/prs/resolve`.
- `POST /api/remove-task`, `POST /api/open`, `POST /api/grill-start`, `POST /api/grill`, `POST /api/import`, `POST /api/tasks`.

## Count

55 distinct method-and-path pairs from the running app. `GET /api/plan` and `POST /api/models/roles` are each written as two rows because the call sites and bodies differ. Adding the test-only `GET /api/app` makes 56.

Query variants that are not separate paths: `readOnly=1` versus `x=1` and optional `team` on the snapshot; optional `refresh=1` on the repository; `projectId`, `state`, `author` and `offset` on pull requests; `projectId` on export.

No path in the app is missing from `server.cjs`. The longest gap for a C# engine is not a missing route string. It is the routes above that the app never calls, plus the process behaviour (port, lock, quit, phone listener, windows the engine opens) that is not a route the window requests.

## Assumptions

One row is one method and path. Two rows for `GET /api/plan` and two for `POST /api/models/roles` are the only splits, because the call sites and bodies differ. Response names are only names the C# reads. `GET /api/app` is not a window call. The count of 55 is the window's method-and-path pairs. The lead menu passes `TeamModel.Lead`, not the orchestrator role, as stated in that row.
