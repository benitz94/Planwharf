# Job 54 part 1 handover

Part 1 of sheet 53 is in this tree. It ports `chat-mode` and `saving-mode`, puts Node and the in-process C# engine behind one `IEngineConnection`, and adds the Settings engine choice. Node is still the default and is unchanged. Sheet parts 2 and 3 are not done. The screen-by-screen Node versus C# comparison and the platform gates belong to sheet part 3 and were not run here.

Local Native AOT verification was waived by the owner. This machine has no Visual Studio and no MSVC C++ build tools, so a Native AOT publish was not run. dotnet 10 is present. CI on Windows, macOS and Linux still has to publish. Nothing in this handover says that publish passed.

## The seam as built

`PlanwharfApi` stays the screen-facing facade. Named helpers keep their paths, bodies, status handling and return types. Transport goes through `IEngineConnection`.

The contract in `native/Planwharf.Native/Core/IEngineConnection.cs` is:

- `EngineReply(int StatusCode, string Body)` carries the HTTP-equivalent status and the response text unchanged.
- `IEngineConnection` is `IAsyncDisposable`, with `StartAsync(string version, TimeSpan timeout, CancellationToken ct = default)` and `SendAsync(string method, string path, string? jsonBody, CancellationToken ct = default)`.
- `EngineRequest(string Method, string Path, string? JsonBody)` is the in-process request. `Path` includes the query string.
- `IEngineServices` exposes `Orchestrator`, `DataFolder`, `PlanFile`, `AttemptsFolder`, `Now`, `ProviderModels` (`ProviderModels.IProviderModelsInstance?`), `InWriteQueueAsync`, and `NotPorted(method, path)`.

`EngineFactory.Create` resolves the data folder with `ServerHost.ResolveDataFolder` (explicit folder, then `PLANWHARF_DATA`, then the per-OS default). Only a trimmed `csharp` in any case selects the C# side. Missing, invalid or unreadable values select Node. The factory does not catch a start failure and does not substitute Node. `App` sets `EngineFactory.CSharpConnectionFactory` to `folder => new CSharpEngineConnection(folder)` before `Create`. If that delegate is missing, `Create("csharp")` throws and still does not return a Node connection.

`new PlanwharfApi(string address)` still works. A second constructor takes an `IEngineConnection`. Resume on 409 with `requiresConfirmation` returns the body. Project export returns raw text and is not parsed as JSON. Empty bodies stay null. POST errors use `error`, then `reason`, then `Request failed (status).`

## Node startup and shutdown

`NodeEngineConnection` wraps `ServerHost` and does not change it. `StartAsync` starts or attaches to Node, reads the address from stdout, and keeps an `HttpClient` with that base address and a 15-minute timeout. Requests use `application/json` with no charset. The starter notebook, `PLANWHARF_PLAN`, the desktop environment flags, bundled or installed Node, `native.log`, the already-running-Node message and quit-on-dispose stay in `ServerHost`. `DisposeAsync` disposes the client, then `ServerHost`, which quits that Node process and closes the log.

## C# startup and shutdown

`CSharpEngineConnection` has no listening port and starts no Node child. `StartAsync` resolves the same data folder, uses `plan.json` and `.attempts-plan`, and copies `fixtures/starter-notebook.json` only when `plan.json` is absent. It takes `.attempts-plan/app-instance.json` with an exclusive create, a new owner id, the current process id and the resolved plan path, and no URL. A live owner, including a Node owner that published a URL, is refused at once with exactly: `Planwharf is already using this data. Close the other Planwharf and try again.` A dead or malformed lock is removed only when the bytes are unchanged. Malformed evidence is kept as `app-instance.json.invalid-<guid>`.

The orchestrator is created with the real attempt, file, worker, model and inspect adapters. `RunExclusive` uses this connection's queue. Provider models load from `models.json` with no refresh and no network. `ChatMode.TalkInstruction` and `ChatMode.AdditionInstruction` are passed into `Runner.AskOrchestratorAsync`. When `GrillKind` is set, `extraPrompt` is the active grill paragraph. `SavingMode.LeadInstruction` has no parameter on `AskPrompt`; `Runner.AskPrompt` already writes the same Safe and Ultra safe sentences, so it was not injected again. `BlockedReason`, `LeadFallbackNote`, `VerifyLightNote` and `ChangedSentence` stay inside the engine.

`SendAsync` calls `EngineRoutes.DispatchAsync` and returns that reply. Caller cancellation and the 15-minute deadline are separate. A timeout does not cancel a mutation that has started. An active write is drained before the timeout is reported. Long reads stay outside the writer.

`InWriteQueueAsync` is a FIFO single writer, re-entrant for nested work. A failed write opens the gate again.

`DisposeAsync` stops new requests and `MonitorTick` callbacks, drains the queue, calls `Orchestrator.ShutdownAsync`, waits, then releases the lock only if the owner id still matches. A drain timeout, a changed owner or an unreadable lock throws and leaves the lock in place. It does not delete a live lock and does not kill an unrelated process.

`MonitorTick` returns immediately. The four-second monitor, the settings file, the plan version hash and account sync are not implemented. Sheet part 2 starts that timer and, inside `MonitorTick`, adds account sync, `plan.json.settings.json`, the plan version hash, repository refresh, a tick while work is watching, and the autonomy and quota ticks. It must stop the timer before drain.

In-process failures map to 400, 404, 409, 413 or 500 with an `error` or `reason` field. A route that sheet parts 2 and 3 still own returns 501 and `{"error":"<method> <path> is not available in the C# engine yet."}`. That is a refusal, not a pretended success.

## Prefs, labels and the restart rule

The preference is `engine` in `native-window.json`, `node` or `csharp`. `Prefs.Load` and `Prefs.Save` keep theme, ink, accent, alerts and unknown fields. A missing, invalid or unreadable value reads as `node`. `Save` returns false when the write fails. The in-memory engine value changes only after a successful write, so a failed save is not announced as saved.

The choice sits in the closed-by-default Advanced settings section. The exact labels are:

- `Engine: Node (default) / C# (test)`
- `Engine`
- `Node (default)`
- `C# (test)`
- `C# is being tested. Some things may not work as expected.`
- `Restart Planwharf to use this choice.`

The running engine is shown as `Running now: {label}`. When the saved next start differs, the section also shows `Next start: {label}`. The test warning is shown when C# is selected or is the engine that is running.

Choosing an engine does not restyle the window and does not reconnect. It saves the next start only and shows the restart sentence. It does not say the running engine changed and it does not say a restart happened. `App` reads `Prefs.Engine` once after `Prefs.Load`, creates one connection, and passes `PlanwharfApi` to `MainWindow.Connect`. The same connection is disposed on shutdown and on process exit. If the selected side fails to start, the error is shown, the saved preference is kept, and Node is not started instead. `App.ActiveEngine` is the side this process started.

While work or a reply is running, the change is refused with exactly: `Work or a reply is still running. Stop the work or wait for the reply, then change the engine.` The check uses a fresh snapshot, `ChatMode.WorkInFlight` on each project, running research, `modelsChecking`, an in-flight chat reply, and other background work (`busy` or a git operation). Nothing is stopped, killed, transferred or resumed. There is no confirm-stop-and-switch. The snapshot is read again immediately before the save.

## Routes answered in process

Notebook, work, chat and project routes in `EngineRoutes.cs`:

`POST /api/focus`, `GET /api/decisions`, `POST /api/decisions/answer`, `POST /api/decisions/delegate`, `POST /api/decisions/auto`, `GET /api/orchestrator`, `POST /api/orchestrator/ask`, `POST /api/orchestrator/ask/cancel`, `GET /api/execution`, `GET /api/orchestrator/activity-sessions`, `GET /api/repository`, `POST /api/orchestrator/chat-mode`, `POST /api/orchestrator/saving-mode`, `POST /api/orchestrator/autonomy`, `POST /api/orchestrator/mode`, `POST /api/orchestrator/stop`, `POST /api/orchestrator/resume`, `POST /api/orchestrator/approve`, `POST /api/orchestrator/reset`, `POST /api/orchestrator/add-to-work`, `POST /api/orchestrator/pause`, `POST /api/orchestrator/worker/stop`, `POST /api/orchestrator/crew`, `POST /api/orchestrator/propose`, `POST /api/orchestrator/research/propose`, `GET /api/project-export` (raw text), `POST /api/project-import`, `POST /api/project-home`.

Team, model, provider, phone and skills routes in `EngineRoutes.Team.cs`:

`GET /api/settings/browser`, `GET /api/attempts`, `POST /api/attempts`, `GET /api/provider-status`, `GET /api/models/status` (only when a provider-model cache is wired), `GET /api/skills`, `GET /api/orchestrator/auto-switch`, `POST /api/orchestrator/auto-switch`, `POST /api/catalog/settings` (only when it does not turn every model off), `POST /api/orchestrator/lead`, `POST /api/providers/policy`, `POST /api/models/roles/many`, `POST /api/orchestrator/lead-allowed`, `POST /api/models/roles`, `POST /api/models/quota-limit`, `POST /api/project-tools`, `POST /api/projects/tools`, `POST /api/supervisor/settings`, `POST /api/supervisor/ignore`, `POST /api/supervisor/ask`, `GET /api/settings/phone`, `POST /api/settings/phone`, `POST /api/settings/phone/ollama`, `POST /api/settings/phone/test` (502 when the probe reports failure), `POST /api/prs/resolve`, `GET /api/orchestrator/research/report`.

Known gaps inside routes that do answer, left as gaps rather than invented fields:

- `GET /api/orchestrator` does not add `plans`, `providers`, `aiUsage`, `stepOutcomes` or `modelsChecking`. Those fields stay absent.
- `POST /api/catalog/settings` with `allModelsEnabled: false` returns the 501 not-ported reply. Turning every model off is not in `SetCatalogSettings`, and a partial save is not written.
- `GET /api/models/status` returns the 501 reply when `ProviderModels` is null.
- `GET /api/orchestrator/research/report` uses the engine's `ResearchReport` path check. The JavaScript realpath sentence `Research report points outside its isolated folder.` is not a separate call here.

## Routes left to sheet parts 2 and 3

These return the 501 not-ported reply. They are not faked.

Sheet part 2 (plan version hash, settings file, projects and project folders, account sync, plan fetch, monitor timer), plus the connection file:

`GET /api/plan`, `POST /api/orchestrator/start`, `POST /api/revisions`, `POST /api/grill`, `POST /api/import`, `POST /api/tasks`, `POST /api/grill-start`, `POST /api/remove-task`, `GET /api/settings`, `POST /api/settings`, `POST /api/settings/browser`, `POST /api/projects`, `POST /api/start-over`, `POST /api/remove-project`, `POST /api/notes`, `POST /api/place`, `POST /api/models/refresh`, `GET /models.json`, `POST /api/accounts`, `POST /api/providers/connections`.

Sheet part 3 (commit and push, the PR panel, updates) and the app plumbing the sheet leaves out of the in-process engine (windows, quit, heartbeat, static pages, OS open):

`POST /api/repository/commit`, `GET /api/prs`, `POST /api/prs/fix`, `POST /api/prs/fix/stop`, `GET /api/app/updates`, `POST /api/app/updates/check`, `POST /api/app/updates/install`, `GET /api/app`, `POST /api/app/heartbeat`, `POST /api/app/quit`, `POST /api/planwharf/window`, `POST /api/orchestrator/window`, `POST /api/open`, `POST /api/skills/open`, `GET /`, `GET /advanced`, `GET /index.html`, `GET /orchestrator.html`, `GET /chat.css`, `GET /chat-ui.js`, `GET /work-summary.js`, `GET /icon.svg`, `GET /ship.svg`.

An unknown method or path returns 404 `Resource unavailable.` It is not treated as not-yet-ported.

## Chat mode and saving mode

`native/Planwharf.Engine/ChatMode.cs` is the port of `engine/chat-mode.cjs`. The first line is `// Port of engine/chat-mode.cjs.` One public static class. Visible modes are talk and plan. Pipeline is reserved. The default is plan. `Order` returns `action`, then `mode`, then `chatMode` only when the JavaScript sets it, in that order. Instruction sentences match the JavaScript, including the spaces that join them. Italian and accented commands use `RegexOptions.ECMAScript` so `\b` stays ASCII, and the lookbehind after `à` is kept. `ToLowerInvariant` replaces the JavaScript locale lower case. For these English and Italian strings the results match. `WorkInFlight` treats JSON true as the only true `canStop`, and treats a dispatch `alive` value with JavaScript-like truthiness.

Private copies were left in place. `Orchestrator.Ask.cs` still has `AskNormalizeChatMode`, `AskChatModeLabel`, `AskSuggestedGoalRegex`, `AskStripSuggestedRegex`, `AskAdditionRegex`, `AskStripAdditionRegex`, `AskCollapseBlanksRegex` and `AskStripTalkCues`. `OrchestratorLeadQuestions.cs` still has `SuggestedGoalRegex` and `StripSuggestedGoalRegex`.

`native/Planwharf.Engine/SavingMode.cs` is the port of `engine/saving-mode.cjs`. Modes are normal, safe and ultra-safe. Labels are the English and Italian tables as written. Normalisation trims the JavaScript whitespace set, lower-cases, turns each underscore run into one hyphen, then collapses any whitespace run to one space. `Order` returns `action` then `savingMode`. The 80-unit title cut is a UTF-16 cut, the same as `String.slice`. An explicit null argument to `BlockedReason` throws the JavaScript destructure error. An explicit null `leftOut` or `underLimit` throws the JavaScript length error. A missing argument and a missing property still use the JavaScript defaults.

`ModelRouting.PersistedSavingMode`, `ModelClass`, `AllowsSavingMode`, `SavingModeLabel` and `SavingModeError` delegate to `SavingMode`. The public signatures are unchanged. `OrchestratorOrderParsing.cs` still has its own order patterns. Other orchestrator and runner files still call `ModelRouting.PersistedSavingMode`, which now reaches `SavingMode`.

## Deferred test cases

These JavaScript cases need the server, the orchestrator, the phone or the runner. The C# tests cover the module-alone part of the same names. They were not dropped.

Chat mode, still outside this module: the ask-prompt assertions in "Talk forbids a crew goal and drops one the lead still wrote"; the whole of "each project defaults to Plan, Talk and Plan are saved, and Auto is refused"; "Talk drops a crew goal and both start controls; Plan keeps them"; "chat orders stay on the same position as the switch"; "phone /status names the mode of each project"; "state file recovers from corrupt or reserved chatModes on startup"; "server /api/orchestrator/chat-mode endpoint validates inputs and changes mode"; "orchestrator setChatMode edge cases"; the running and idle ask-prompt assertions in "addition marker parsing, stripping, and the running-work prompt".

Saving mode, still outside this module: the Safe-verify pick-worker case; every case in `saving-mode-pr.test.cjs`, `saving-mode-race.test.cjs`, `saving-mode-recover.test.cjs`, `saving-mode-switch.test.cjs` and `saving-mode-run.test.cjs`; and the lead-tier, pick-worker, quota, role, briefing, phone and runner cases in `saving-modes.test.cjs`.

## Comparison cases

`native/porting/parity/cases.cjs` now has modules `chat-mode` (125 cases) and `saving-mode` (163 cases). `required.json` floors are 125 and 163. Recorded files are `chat-mode.json` and `saving-mode.json`. `ParityTests.Ports` wires every export as `chat-mode/<jsName>` and `saving-mode/<jsName>`.

Chat mode: normalize 10, persisted 8, talkInstruction 1, additionInstruction 1, suggestedGoal 13, withoutSuggestion 6, addition 11, withoutAddition 5, workInFlight 23, order 40, label 7.

Saving mode: normalize 23, persisted 8, teamWeight 12, modelClass 20, allowedClasses 8, allows 14, order 25, label 13, blockedReason 13, leadFallbackNote 6, verifyLightNote 5, leadInstruction 6, changedSentence 10.

A title of 79 "a" plus U+1F600 cannot be stored in the parity JSON because the JavaScript cut leaves a lone surrogate. `SavingMode.Slice` uses the same UTF-16 cut, and `SavingModeTests` asserts it. The stored non-ASCII cut is 79 "a" plus "éYZ"; both sides keep 79 "a" plus "é".

## What remains

Sheet part 2: the plan version hash, the settings file, projects and project folders, account sync, plan fetch, and the four-second monitor on `MonitorTick` (account sync, settings file, plan version hash, repository refresh, a tick while work is watching, autonomy and quota). Stop that timer before drain. The routes listed above for part 2 stay on the 501 reply until then.

Sheet part 3: commit and push, the PR-panel process launch and state, then the screen-by-screen Node versus C# comparison and the platform gates. Those comparisons and gates were not run here. `POST /api/prs/resolve` is already answered in process. `GET /api/prs` and the fix routes are not.

The owner's job 55 test is next after the sheet is complete: a click-only Windows test of the job 54 release with a throwaway project and the real AI programs (Claude, Codex, Grok, Gemini: start, answer, refuse, stop, restart). This part does not replace that test.

`docs/NEXT-WORK.md` job 54 stays "To do". Part 1 does not mark the row done, because parts 2 and 3 and the comparison are still open. No test required that row to change.

`native/porting/PLAN.md` now says 70 of 74 modules. The previous line was 68 of 72. `chat-mode` and `saving-mode` were named in phase 2 and were outside that 68, so both numbers grow by two. `app-windows`, `apply-update`, `package-release` and `app-updates` stay unported. Phase 2 names the two ports. Phase 7 says part 1 is in and parts 2 and 3, job 55 and job 56 remain. The count was not a fresh audit of every older module.

## Files changed so the parts fit

The earlier slices were already together on commit `0826423`, including the `CSharpConnectionFactory` assignment in `App.cs` and the null `BlockedReason` behaviour that matches the JavaScript. This integration changed two more source lines so the new team routes satisfy the literal-string check: `EngineRoutes.Team.cs` throws `Strings.T("Phone settings were not an object.")`, and that sentence is in the `Strings` catalog. The message text is unchanged. The same commit removes a trailing blank line at the end of `CSharpEngineConnection.cs`, which `git diff --check` rejects. No test was weakened or deleted. No not-yet-ported route was made to look successful.

## Command results

`dotnet build native/Planwharf.Native --nologo` exited 0. 0 warnings, 0 errors. About 1.19 seconds. An earlier build of the same project, before the phone-settings string change, also exited 0 in about 1.20 seconds.

`dotnet build native/Planwharf.Engine --nologo` exited 0. 0 warnings, 0 errors. About 0.97 seconds.

`dotnet test native/Planwharf.Engine.Tests --nologo` was run twice. The first run exited 1: 1 failed, 3366 passed, 3367 total, about 1 minute 53 seconds. The failure was `LiteralStringTests.Every_native_source_file_uses_resources_for_presentation_literals` on `EngineRoutes.Team.cs`: `Phone settings were not an object.` The throw now uses `Strings.T` and the catalog lists that sentence. The second run exited 0: 0 failed, 3367 passed, 3367 total, about 1 minute 51 seconds.

`dotnet test native/Planwharf.Native.Tests --nologo` exited 0. 0 failed, 297 passed, 297 total, about 34 seconds.

`dotnet test native/Planwharf.FakeCli.Tests --nologo` exited 0. 0 failed, 64 passed, 64 total, about 996 milliseconds.

`node --test engine/job53-sheet.test.cjs engine/job53-notes.test.cjs engine/job53-owner-restart.test.cjs` exited 0. 32 passed, 0 failed, about 2159 milliseconds.

`node --test engine/parity.test.cjs` exited 0. 5 passed, 0 failed, about 1700 milliseconds.

`git diff --check origin/main` first exited 2: `native/Planwharf.Native/Core/CSharpEngineConnection.cs:599: new blank line at EOF.` After that extra newline was removed, the same command exited 0. Git also printed that it will replace LF with CRLF in `Strings.cs`, `PLAN.md` and `CSharpEngineConnection.cs`. Those lines are warnings, not whitespace errors.

`node scripts/engineering/ci.cjs` exited 1 after about 441 seconds. The only `FAIL` line was `pr-patch`, with the same blank line at the end of `CSharpEngineConnection.cs`. That check compares the merge base with `HEAD`, so it still saw the newline that was in `0826423`. Every syntax check passed. Every engine test in that run passed, including `working-patch` and `staged-patch`. This commit removes the extra newline. The run does not say that a Native AOT publish passed. No publish was run.

## Independent check of the engine switch

The independent check ran after the command results above. This commit records that evidence. Those commands were not run again.

The check confirmed the part-1 baseline, then added 12 tests and one fix in `EngineChoice`.

`IsWorkOrReplyRunning` read a research `pid` with `JsonValue.TryGetValue<double>`. That read returns false for an integer-backed value. A research row whose only running signal is a live pid, with no running status and no `alive` flag, was treated as idle, so the engine change was allowed. The first new case failed on that row (`status` idle, pid 7): the change was expected to be refused, and it was not. Production still feeds a parsed JSON snapshot, where the double read works, so the window was not affected. The read now accepts a positive double, then a positive long, then a positive int. A string pid still does not count. No other code was rewritten.

The 12 cases:

- `Send_before_start_reports_not_answering_and_does_not_dispatch`: `SendAsync` before `StartAsync` throws and does not dispatch or create `app-instance.json`.
- `Start_is_idempotent_and_keeps_one_owner`: a second `StartAsync` keeps the same orchestrator and owner id.
- `Concurrent_writers_never_overlap_and_all_complete`: 25 writers never overlap, and the single-writer gate accepts another write afterward.
- `Each_live_research_signal_refuses` (six rows): `running`, `needs_approval`, `watching`, an idle row with pid 7, an idle row with `alive`, and a done row. The first five refuse. The done row allows the change.
- `Other_background_work_refuses_even_with_no_snapshot`: the background flag refuses even when the snapshot is null.
- `No_snapshot_and_no_background_work_allows_the_change`: a null snapshot with no flag allows the next-start change.
- `Engine_preference_survives_a_theme_only_save`: saving only the theme keeps `engine` as `csharp`.

That check's results, left as recorded:

`dotnet build native/Planwharf.Native --nologo` exited 0. 0 warnings, 0 errors.

`dotnet build native/Planwharf.Engine --nologo` exited 0. 0 warnings, 0 errors.

`dotnet test native/Planwharf.Engine.Tests --nologo` exited 0. 0 failed, 3367 passed, 3367 total, about 1 minute 48 seconds.

`dotnet test native/Planwharf.Native.Tests --nologo` exited 0 after the 12 cases and the pid fix. 0 failed, 309 passed, 309 total, about 35 seconds. The same command before those edits had 297 passed.

`dotnet test native/Planwharf.Native.Tests --filter CSharpEngineConnectionTests|EngineChoiceTests` failed once before the fix: `Each_live_research_signal_refuses` with status idle and pid 7 expected true and got false. After the fix the same filter exited 0. 0 failed, 41 passed.

`node --test engine/job53-sheet.test.cjs engine/job53-notes.test.cjs engine/job53-owner-restart.test.cjs` exited 0. 32 passed, 0 failed.

`node --test engine/parity.test.cjs` exited 0. 5 passed, 0 failed.

`git diff --check` exited 0. The only git notes were that LF will be replaced by CRLF in the three changed files.

### Second check (attempt-412)

A second independent check reviewed the commit above and went after the shapes the 12 cases did not cover: a snapshot parsed from JSON (as the engine sends it), zero, negative, NaN, string and null pids, upper-case status words, a non-boolean `alive`, and malformed snapshots.

One fix. A snapshot that is not a JSON object (an array or a bare string) made `IsWorkOrReplyRunning` throw `InvalidOperationException` inside the Settings engine choice. It now refuses the change instead, because such a snapshot cannot show that the work is idle. A null snapshot still allows the change, as before.

13 cases were added to `EngineChoiceTests`: `Parsed_research_rows_read_the_pid_and_status_safely` (11 rows), `In_memory_long_pid_and_non_positive_pids` and `Malformed_snapshot_shapes_do_not_throw`. The last one failed before the fix with the exception above.

`dotnet test native/Planwharf.Native.Tests --filter FullyQualifiedName~EngineChoiceTests|FullyQualifiedName~CSharpEngineConnectionTests` exited 0 after the fix. 0 failed, 54 passed.

`dotnet test native/Planwharf.Native.Tests --nologo` exited 0. 0 failed, 322 passed, 322 total, about 36 seconds. Engine.Tests and the node tests were not rerun; this check changed only `EngineChoice` and its tests.

Sheet parts 2 and 3 were not started. Nothing was pushed or merged. `docs/NEXT-WORK.md` job 54 stays "To do". The owner's job 55 Windows test stays the next step after the sheet is complete. Local Native AOT verification stays waived.

## Native AOT

Local Native AOT verification is waived by the owner. This machine has no Visual Studio and no MSVC C++ build tools. dotnet 10 is present. The publish stays with CI on Windows, macOS and Linux. This document does not say that publish passed.

The screen-by-screen Node versus C# comparison and the platform gates belong to sheet part 3 and were not run here.
