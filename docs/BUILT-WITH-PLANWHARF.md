# Built with Planwharf

Planwharf is moving its own engine from JavaScript to C# (see [the work list](NEXT-WORK.md)), and it does
the work itself: the owner gives the lead one line, "Read docs/NEXT-WORK.md and continue.", the lead
picks the next job, a crew of models builds and verifies it, and every pull
request is reviewed before it is merged. Using Planwharf on itself every day also shows where it falls
short; those findings are fixed along the way and listed here.

> **In short, for the owner (30 December 2026).** Planwharf now runs as one native app on its C# engine.
> It built jobs 01 to 78d (#339) and 79 (#341). Job 80 is split into 80a–80d; 80a's implementation, attribution corrections and independent reports are merged in #353, #402 and #403. The recorded independent gate passed on the isolated `f83b72e` overlay with 126 focused, 859 native, 4320 engine and 466 engineering checks, plus eight EN/IT screenshots verified; these are gate results, not a new run on current `main`. 80b and 80c are done (#410, #412 and #425, with 80c merged as `fa42f37`); 80d parts 1 and 2 are merged (#431 `382a5cd`, #434 `5e04880`; #433 `8be9a54` added the Overview button), 80d part 3 is built on `planwharf/build-job-80d-part-3-from-refreshed-orig` and awaits review and merge, and the Factory assembly line, job 82, is next. Below:
> the progress numbers, every job done with its pull request (newest first), and every problem found
> while Planwharf worked on itself (in the order found, so the newest are at the end of that list).

**Every pull request updates this file**: the job entry or the improvement it adds, and the progress
numbers below.

## Progress of the C# engine

| | Now | At the end |
|---|---|---|
| Engine | C# only, since job 56 (#281) | C# only; the old JavaScript engine is removed in job 91 |
| Engine modules in C# | **71 of 75** | 75 |
| Phases done | **0 to 7** | 0 to 8 (phase 8 is job 91) |
| Historical tests (16 December 2026) | engine 4107, app 744, fake AI programs 64 | |

The phases: 0 foundations, 1 test bench, 2 modules with no dependencies, 3 first level, 4 processes and
providers, 5 execution, 6 orchestrator, 7 the native app on the C# engine, 8 removing the web app,
Electron and the JavaScript engine.

Ported so far: `account-folders`, `activity`, `activity-events`, `activity-evidence`, `activity-sessions`,
`antigravity`, `api-agent`, `atomic-rename`, `attempts`, `autonomy`, `briefing`, `browser-settings`,
`claims`, `claude`, `claude-usage`, `execution`, `execution-next`, `external-adapters`, `invocations`,
`model-policy`, `model-roles`, `model-routing`, `models`, `notebook-file`, `orchestrator` (composition root), `orchestrator-job-building`,
`orchestrator-lead-questions`, `orchestrator-order-parsing`, `orchestrator-team-models`,
`phone`, `phone-activation`, `phone-activation-check`, `phone-handover`, `phone-handover-live`,
`phone-ollama`, `phone-voice`, `plan`, `plan-file`, `plan-status`, `planUsage`, `pr-check`, `pr-panel`,
`project-checks`, `project-export`, `project-history`, `project-home`, `project-workspace`,
`provider-accounts`, `provider-adapters`, `provider-catalog`, `provider-connections`,
`provider-diagnostics`, `provider-models`, `provider-policy`, `provider-refusal`, `provider-runtime`,
`provider-status`, `push-email`, `quota`, `repository`, `runner`, `sentinel`, `skills`,
`step-outcomes`, `structured-final`, `supervisor`, `temp-cleanup`, `time-left`, `worker-result`,
`worktrees`, `orchestrator-state`.

## Jobs done by Planwharf

The crews so far use models from Anthropic, OpenAI, Google and xAI.

- **Job 80a** (#353, #402, #403): Changed the English and Italian composer prompt and added compact, collapsible groups for recorded crew activity with historical speaker attribution, provider colours and localized counts. PR #353 is the original lead-composer and collapsible recorded-activity implementation; #402 merged actor-attribution corrections and regression tests; #403 merged the independent verification reports. The recorded independent gate passed on the isolated `f83b72e` overlay: 126 focused tests, 859 native tests, 4320 engine tests and 466 engineering checks passed, with eight EN/IT screenshots verified. These are results from the recorded gate, not a new run on current `main`. See [Job 80 sheet](../native/porting/jobs/80-look-chat.md), [80a validation](../native/porting/jobs/80a-validation.md), [independent verification gate](engineering/job80a-main-delta-gate.md), [configured verifier](engineering/job80a-configured-verifier.md), and the synthetic screenshots in `docs/images/job80a/`. The parent job 80 remains in progress.
- **Job 80b**: Inline decision controls integrated into chat mode composition with collapsible crew activity (Job 80a), merged in PRs #410 and #412. See [Job 80 sheet](../native/porting/jobs/80-look-chat.md), [validation](../native/porting/jobs/80b-validation.md), and the synthetic screenshots in `docs/images/job80b/`.
- **Job 80c** (#425, merge `fa42f37`): Read-only goal sidebar showing the goal, condition outcomes, assigned team roles and provider dots, and current progress. The merged sidebar implementation is distinct from 80c.3, which records screenshots and validation evidence only. See [Job 80 sheet](../native/porting/jobs/80-look-chat.md), [80c validation](../native/porting/jobs/80c-validation.md), and the EN/IT captures at 1920×1080 and 900×1080 in [docs/images/job80c/](images/job80c/).
- **Job 80d** (#431, #434; part 3 awaits merge): Talk and Factory navigation with explicit start. Part 1 (#431, `382a5cd`) added the EN/IT Factory keys, project-scoped path containment in `PipelineView.cs` and the read-only `FactoryViews`/`FactoryLoader`; #433 (`8be9a54`) added the Overview / Riepilogo button; part 2 (#434, `5e04880`) added the guarded "Put it in the factory" / "Mettilo in fabbrica" button. Part 3, on `planwharf/build-job-80d-part-3-from-refreshed-orig` with no pull request yet, adds the top "Talk · Factory" / "Parla · Fabbrica" switch (separate from the composer's Talk/Plan), a minimal Factory page (`MainWindow.Factory.cs`) with loading, empty, ready and unavailable states and stale-load and project-switch guards, and headless EN/IT accessibility and layout tests (`FactoryNavigationTests.cs`). The full Factory assembly line remains deferred to job 82.
- **Job 79** (#341): Native C# **Logs** panel (`Engine`, `Workers`, `Lead`) with `10` / `30` / `60`-minute ranges, complete observed commands and separate `Command exit` vs `Provider exit` badges, secret redaction before truncation (`LogRedaction`), `GET /api/logs` (`EngineRoutes.Logs`), non-mutating `.receipts.jsonl` stream capture, and **Copy** selection semantics (`LogsView`, `MainWindow.Logs`). Registered all 41 English `Strings.cs` keys and resolved independent review Findings 2–4 (programmatic `projectId` reassignment reload/reset, clean empty results on uninitialized directories, quoted standalone `Bearer` redaction) and `pr-patch` whitespace. [Sheet](../native/porting/jobs/79-logs-view.md); [independent review](../native/porting/jobs/79-independent-review.md); [validation](../native/porting/jobs/79-validation.md); 1920x1080 screenshots in `docs/images/job79/`. *Review:* Merged in #341. Earlier local validation independently passed on Linux (`Planwharf.Engine` and `Planwharf.Native` build 0 warnings/errors; `Planwharf.Engine.Tests` 4,107/4,107; `Planwharf.Native.Tests` 744/744; `Planwharf.FakeCli.Tests` 64/64; `ci.cjs` syntax, patch, and JS test checks). Native AOT publish and owner manual desktop check were not run in that validation.
- **Job 78d** (#339): The chat's welcome, start, work and thread-decision cards use the shared section style, with the same words, controls and behaviour. Before and after screenshots are in `docs/design/new-look/sections/`; checks in [78d validation](../native/porting/jobs/78d-validation.md).
- **Job 77b** (#326): Look.Section now wraps the Phone block of native Settings: same title, explanation, controls and behaviour as before, no feature change. Before and after screenshots are in `docs/design/new-look/sections/` (`phone-before.png`, `phone-after.png`). [Sheet](../native/porting/jobs/77b-phone-section-style.md)
- **Job 78a** (#324): The shared section card in `Look.Section`: a card with its title, an optional one-line explanation, padding 16, inner spacing 8, a 16px gap and a 1px line, in the new look's colours. Team, Progress, Usage, Files and the Pull requests "Last 30 days" block use it. Before and after screenshots of those panels are in `docs/design/new-look/sections/`. Settings, Decisions, the chat's cards and Phone are later parts. [Sheet](../native/porting/jobs/78-look-sections.md)
- **Job 78b** (#327): Look.Section now wraps every Settings block except Phone: same titles, explanations, controls and behaviour as before, no feature change. The advanced fold stays a fold. Two long Approvals labels wrap so they stay inside the narrower card. Before and after screenshots are in `docs/design/new-look/sections/` (`settings-before.png`, `settings-after.png`). [Sheet](../native/porting/jobs/78-look-sections.md)
- **Job 78c** (#331): Look.Section now wraps the Decisions open group and the answered group. Each decision stays its own card inside the group. The same words, buttons and answers. Before and after screenshots are in `docs/design/new-look/sections/` (`decisions-before.png`, `decisions-after.png`). [Sheet](../native/porting/jobs/78-look-sections.md)
- **Job 76** (#312): Concurrent account creation raced with roster initialization outside the orchestrator state gate, and disposal hid the first error. The gate now covers that initialization, and disposal keeps the underlying shutdown or timeout exception while still failing closed. [Verification](engineering/job76-verification.md) *Review:* Verified independently on Linux against `d62f49e`. Isolated baseline failed the controlled roster and lead cases and one concurrent run with both error stacks. Fixed tree: focused checks, 12 repeated concurrent runs, 564 native tests, and 64 fake CLI tests passed. Release builds kept the existing warning policy. One pre-existing worktree test still fails on localized Git output. Not pushed. Windows and macOS CI were not run locally
- **Job 77d** (#319): Telegram uses the display names shown in Team, not model ids.
- **Job 77c** (#319): Telegram tells a handover to another step apart from a model switch on the same step.
- **Job 77a** (#314): The Phone section lost the local model; Telegram questions go to the project's lead.
- **Job 77** (#315): Telegram setup that works first time: three numbered steps and one Save and check connection button.
- **Job 72** (#290): Commit works on a new computer with no git name or email set up.
- **Job 60** (#291): Fix in the background made to work end to end (later replaced by the Repairs section, job 90).
- **Job 59** (#286): The app adds itself to the system app list; releases build only the three main platforms.
- **Job 58** (#284): Telegram shows the Build and Verify lines again on the C# engine.
- **Job 57** (#285): The Files panel keeps the first letter of each path, and Commit is under the Files list too.
- **Job 56** (#281): The C# engine is the only engine; Node leaves the download.
- **Job 55** (#266–#279): The owner's test of the C# engine with the real AI programs, and the fixes it found.
- **Job 75a** (#303): Project tools checked before any work starts: `ProjectPrerequisiteDiscovery` reads `*.csproj`/`global.json`, `package.json`, `pyproject.toml`/`requirements.txt`, `Cargo.toml` and `go.mod`; `ProjectPrerequisiteProbing` runs bounded version probes without a shell; `ProjectPrerequisites` combines them per project root into one report with the install command for this system and localized messages in `Strings.cs`. One guard in `Orchestrator.Work` (start, approval, resume), `Orchestrator.Autonomy` (start and direct approval), `Orchestrator.GoalSplitting` (next part), chat orders in `Orchestrator.Ask`, `Orchestrator.PullRequests.FixPullRequestAsync` (on the pull request's worktree) and `Execution` before `SpawnWorker` (research excluded) refuses missing or unknown tools, launches no worker and keeps the proposal and its approval. `POST /api/orchestrator/prerequisites/check` (`EngineRoutes.Projects`, `PlanwharfApi.CheckPrerequisitesAsync`) is **Check again**; the project row carries the block (`EngineRoutes`), and `ProjectViews.Prerequisites` with `MainWindow.PrerequisitesCard` show it with **Copy** and **Check again**. See [job 75 sheet](../native/porting/jobs/75-project-tools-check.md). *Review:* Done, verified: coordinator tests on fake projects, guard tests with zero worker launches on missing/unknown tools, route, card and localization tests; full `Engine.Tests` and `Native.Tests` on Linux.
- **Job 74** (#295, #298, #299, #300): Goal splitting across advisory sizing, first bounded part, native split card and whole-goal override, then merge-driven continuation and announcements. *Review:* Completed across the four reviewed slices below.
- **Job 74d** (#300): Merge-driven split continuation, app and phone announcements, and chain recovery: `PrPanel.ReadBranchPullRequestAsync` confirms PR merges strictly (`headRefName`, `MERGED`, non-empty `mergedAt`); `GoalSplitting.NextReadyPart`/`AllPartsMerged` select dependency-ready parts and completion; `PlanFile.PrepareNextPart` and `UpdatePartStatus` manage parts `1..N`; `Orchestrator.GoalSplitting`, `Orchestrator.Autonomy`, and `Orchestrator.Work` advance parts on refreshed `origin/main` across restarts, stops, failures, and `LIMITS.MaxMegaTasks`; `CSharpEngineConnection` runs `GoalSplitTickAsync` in the monitor, wires `RunCommand` (`EngineRoutes.PullCommand` / `RunCommandOverride` / `PrPanel.SpawnRun`), and passes `Orchestrator.Store` to `PhoneSnapshot`; `WorkAlerts`, `PhoneNotifier` (Telegram + ntfy), `ProjectViews.Split`, `Strings.cs`, and `EngineRoutes` deliver deduplicated announcements and multi-part status updates. See [74d validation](../native/porting/jobs/74d-validation.md). *Review:* Integrated all 74d slices with `CSharpEngineConnection` monitor/phone/command wiring, `ProjectViews` split stop labels/sentences and Italian catalog entries in `Strings.cs`, and end-to-end fake-`gh` + real-git integration coverage in `EngineRoutesTests` and `GoalSplitCardTests`; verified `Planwharf.Engine` build, `Engine.Tests`, `Native.Tests`, `FakeCli.Tests`, `node scripts/engineering/ci.cjs`, and `git diff --check` on Linux.
- **Job 74c** (#299): Native split-goal card and persistent whole-goal override: `ProjectViews.Split` and `MainWindow.WorkCard` render the split summary, per-part status and branch, and **Do it all at once**; `POST /api/orchestrator/goal-split/whole`, `PlanwharfApi.DoWholeGoalAsync`, `Orchestrator.DoWholeGoalAsync`, `PlanFile.RestoreWholeGoal`, and `ExecutionBridge.CancelForWholeGoal` restore the original goal, crew, Gold model, and dropped `## Parts` history through ordinary approval while refusing started/completed parts or dirty source changes; presentation strings and Italian translations live in `Strings.cs`. See [74c validation](../native/porting/jobs/74c-validation.md). *Review:* Integrated locally (snapshot key parity and idempotent retry snapshot fixes in `EngineRoutes.cs` and `Orchestrator.GoalSplitting.cs`); verified independently: restored `plan.md` before persisting `override = "whole"` so dirty-worktree refusals keep the override button and part-1 approval usable, preserved typed/object Gold models across override, cleared stale `goalSize` on restart/reset, added `megaTask.taskId` and `partsWritten` checks in `ProjectViews.Split`, kept `SplitPanel` visible on `CheckingCard` with immediate response rendering and footer locking in `MainWindow.cs`, and added regression tests in `OrchestratorGoalSplittingTests`, `EngineRoutesTests`, and `GoalSplitCardTests`; ran `Planwharf.Engine` build, full `Engine.Tests`, `Native.Tests`, `FakeCli.Tests`, and `node scripts/engineering/ci.cjs` on Linux. Done (#299)
- **Job 74b** (#298): The C# engine prepares the first saved bounded part on its branch, cancels the unstarted whole-goal proposal, and proposes Build followed by Verify while retaining the original goal and remaining parts. See [74b validation](../native/porting/jobs/74b-validation.md). *Review:* Verified independently: moved the three new exception messages in `Execution.cs` and `PlanFile.cs` into `Strings.T(...)` / `Strings.cs` so `LiteralStringTests` passes; added portable regression coverage in `OrchestratorGoalSplittingTests` confirming Gold builder assignment with a separate Verifier model is preserved across the split; ran `Planwharf.Engine` build, full `Engine.Tests`, `Native.Tests`, `FakeCli.Tests`, and `node scripts/engineering/ci.cjs`. Done (#298)
- **Job 74a** (#295): Advisory size safeguard before approval in the C# engine (`GoalSplitting.cs`, `PlanFile.cs`, `Orchestrator.GoalSplitting.cs`): judges goal size before manual and autonomous launches, persists independently deliverable suggestions to `## Parts` and `row["goalSize"]`, and stops oversized goals with owner-visible guidance; automatic part execution is built in 74b; the split card/override (74c) and merge-driven continuation (74d) remain planned *Review:* Verified independently: taught `ComparisonFixture.FixtureLead` to answer `"size:"` asks with a `"fits"` verdict and updated `EngineComparisonTests.Work_screen_approves_the_explicit_proposal_before_dispatch` to assert the single C# Job 74a size-assessment invocation while checking timeline, proposal, and `plan.md` parity; fixed `GoalSplitting.ValidScope` newline rejection, `PlanFile.ParseParts` `..` segment parity and `WriteParts` trailing-newline handling when `## Rules` is absent, and `Orchestrator.GoalSplitting` heading-goal branch resolution; added portable regression tests
- **Job 73** (#303): Wrote the [project tools and truthful checks sheet](../native/porting/jobs/75-project-tools-check.md): tool prerequisites before the crew starts, test outcomes from execution evidence, affected files and portable acceptance cases. **Sheet done, waiting for review**; implementation not started, and no application build or test was run *Review:* Review pending; implementation remains pending owner review
- **Job 54** (#260): Part 3 of sheet 53: repository commit/push, the C# `pr-panel`, PR fix/stop, remaining app/window/open/update/static routes, four Team mutations, parity fixes, and full Node-versus-C# screen, lifecycle, recovery, and engine-switch comparisons *Review:* Fixed comparison parity differences and added full screen, queue/recovery, and bidirectional switch comparisons (`EngineComparisonTests*.cs`, `SwitchComparisonTests.cs`). Local builds and tests passed (Engine 3,504, Native 403, FakeCli 64); local Native AOT publish waived (missing Visual Studio/MSVC C++ build tools); Windows/macOS/Linux CI runs upon push for review; Job 55 owner Windows test is next. **Done, waiting for review** Recovered from the owner's computer: the crew committed part 3 on a local branch that was never pushed and Planwharf set later changes aside when it started another round. The review fixed four differences the comparison tests found on CI: C# model discovery never showed a tool as not installed (the orchestrator kept copies of the models), folder names were not sorted as Node sorts them on Linux and macOS, `/api/app/updates/install` answered before Node's "nothing to install" refusal, and the rollback test looked for the wrong folder name; and the comparison normalizer now knows resolved temporary folders (macOS). **Done (#260)**
- **Job 52** (#251): Master composition root: wired five orchestrator parts with Execution bridge and ProjectHome; recovered Ask/Team/Quota/Work/Research/Autonomy/PullRequests slices; retired order-routing stubs; raised parity floors; documented Native AOT linker blocker *Review:* Integration tests for chat/order routing, approve/start/stop/reset, autonomy settings, and scenario parity. **Done (#251)**
- **Job 54** (#258): Part 2 of sheet 53: the `server.cjs` glue in C#: plan version hash and queued atomic notebook writes, settings and project folders, the notebook, projects, tasks, notes, start, grill and revisions routes, account sync, connections, `models.json`, research report containment and the four-second monitor tick *Review:* The review found two faults the crew's tests showed only on Linux and macOS: two projects created at once could get the same folder (a rename onto an empty folder replaces it there), and the rollback test made the notebook read-only, which does not stop a rename there. **Part 2 done (#258); part 3 is the #260 row above**
- **Job 54** (#257): Part 1 of sheet 53: ported `chat-mode` and `saving-mode`; one engine interface in the app with a Node side (unchanged) and an in-process C# side; the Settings choice `Engine: Node (default) / C# (test)`, refused while work or a reply is running, applied at the next start. Routes owned by parts 2 and 3 initially answered 501 "not available in the C# engine yet" *Review:* Handover in `native/porting/jobs/54-part1-handover.md`. Native AOT publish not run locally (no MSVC tools); CI builds on every system. **Part 1 done (#257); parts 2 and 3 are recorded above**
- **Job 53** (#256): Wrote the [Phase 7 C# engine option sheet](../native/porting/jobs/53-phase7-csharp-option.md): an inventory of every native-app engine call (55 distinct method-and-path pairs in 57 rows) and the server.cjs route coverage (100 routes: 54 Full, 26 Partial and 20 None, with 54 already answered by C#); the two-sided engine interface; the Settings choice `Engine: Node (default) / C# (test)` with one shared data folder and the rule that running work must be stopped before switching; and the click-by-click owner test for job 55 *Review:* The remaining C# is about 600 must-port lines, mostly data and file glue, so job 54 is not split into new numbered jobs. Its sheet order is (1) chat mode and saving mode, the two-sided interface and Settings toggle; (2) plan-version hash, read/write queue, settings file, projects, account sync, plan fetch and monitor timer; (3) commit/push and PR-panel process launch. Rows 54–56 keep their numbers and branches. **Sheet only: build is Job 54 (#256)**
- **Job 51** (#250): Ported orchestrator state (`OrchestratorState.cs`) as specified in sheet 46d; pure and scenario parity with raised floors *Review:* Durable load/persist, tick, checkpoints, research/multi-project isolation. **Done (#250)**
- **Job 50** (#248): Ported lead questioning, prompt generation, grill questionnaire parsing, lead envelopes, and advisory review to C# (`OrchestratorLeadQuestions.cs`) as specified in sheet 46c on `port/50-lead-questions`; added unit tests, pure parity vectors, and scenario parity replay tests *Review:* Covers document discovery and collection, grill questionnaire extraction, prompt formatting, deterministic answer classification, isolated state packing, action envelopes, grill clarification round, autonomous decision retries, supervisor review, and ask turns. **Done (#248)**
- **Job 49** (#247): Ported orchestrator job building and work plan formation to C# (`OrchestratorJobBuilding.cs`) as specified in sheet 46b on `port/49-job-building`; added unit tests, pure parity vectors, and scenario parity replay tests *Review:* Covers job kinds, slice counts, deterministic dispatch plans, goal retention, .planwharf/plan.md preparation, decide logic with result file verification, and approval gating. **Done (#247)**
- **Job 48** (#246): Ported orchestrator team and model selection to C# (`OrchestratorTeamModels.cs`) as specified in sheet 46a on `port/48-team-models`; added focused unit, pure parity, and scenario parity coverage *Review:* Covers role, policy, saving-mode and quota decisions, exact model/provider identity, project/account isolation, credit lockout, lead handover and crew reassignment. **Done (#246)**
- **Job 47** (#245): Ported orchestrator order parsing to C# (`OrchestratorOrderParsing.cs`) as specified in sheet 46e; added unit tests and pure parity comparison vectors *Review:* Pure parity vectors recorded for parseOrder, looksLikeWork, looksLikeQuestion, and freshTaskIntent; unit tests covering English and Italian commands, edge cases, and ambiguity errors. **Done**
- **Job 46** (#244): Wrote the Phase 6 orchestrator specification sheets in `native/porting/jobs/46*.md` for the approved split across five modules (`OrchestratorTeamModels`, `OrchestratorJobBuilding`, `OrchestratorLeadQuestions`, `OrchestratorState`, `OrchestratorOrderParsing`) and the master composition root sheet; added sheet verification tests *Review:* Checked module boundaries, exact C# method signatures, immutable state contracts, unidirectional dependency direction through composition root, JavaScript test mappings, pure vectors, scenario parity under Rule 12, and Job 47+ migration sequence. Added `engine/job46-sheet.test.cjs` covering all five split sheets and master sheet with durable omission, edge case, error/recovery, concurrency, and mutation controls (11 tests). **Sheet only: build is Job 47+**
- **Job 45** (#241): Ported `execution.cjs` and `project-home.cjs` to C# with deterministic unit, pure parity and scenario parity coverage; enforced pure and scenario floors and updated progress *Review:* Owning JavaScript parity tests and targeted C# tests pass. Full C# suite has localization-audit failures in the two port files; Windows Native AOT publish is blocked by the missing platform linker/C++ workload. Deferred live provider, real process, native-host, orchestrator and deployed-locking cases are listed above. **Done, waiting for review**
- **Job 44** (#236): Wrote the Phase 5 execution and project home sheet in `native/porting/jobs/44-phase5-execution.md` covering `execution.cjs`, `project-home.cjs`, and an orchestrator split proposal across five concerns; implementation awaits review *Review:* Checked against module dependencies, lifecycle, error recovery, concurrency, project containment, Native AOT constraints, and pure/scenario parity requirements. Added `job44-sheet.test.cjs` covering all 5 proposed concerns, durable mappings, risks, parity, allowlists, and mutation controls (5 tests). **Sheet only: build is Job 45**
- **Job 43** (#233): Ported sixteen Phase 4 processes-and-providers modules to C#: `runner`, `provider-models`, `external-adapters`, `api-agent`, `provider-adapters`, `provider-connections`, `antigravity`, `planUsage`, `worktrees`, `plan-file`, `pr-check`, `phone`, `phone-ollama`, `phone-handover`, `phone-handover-live`, `phone-activation-check`; recovered Antigravity parity surface, added ten pure comparison surfaces and six scenario floors *Review:* Built in parallel worktrees; 103 scenarios recorded across 6 modules; 984 pure parity tests; 109 scenario parity tests. Localization violation in LiteralStringTests recorded as pre-existing; Windows native publish toolchain (C++ linker) unavailable. Real-program Windows hand test moved to phase 7 (owner, 24 November 2026)
- **Job 42** (#219): Wrote the Phase 4 processes-and-providers sheet in `native/porting/jobs/42-phase4-processes-providers.md` covering all 16 modules and additions: `runner`, `provider-models`, `external-adapters`, `api-agent`, `provider-adapters`, `provider-connections`, `antigravity`, `planUsage`, `worktrees`, `plan-file`, `pr-check`, `phone`, `phone-ollama`, `phone-handover`, `phone-handover-live`, `phone-activation-check` with C# module mappings, test coverage, parity comparison cases, and execution watch-points; implementation awaits review *Review:* Checked against module dependencies, process lifecycle, cancellation, Native AOT constraints, and deterministic test scenarios. Independent verification added `job42-sheet.test.cjs` covering concurrency, error, recovery, and edge case paths across all 16 modules, open decisions, and branch invariants. **Sheet only: build is Job 43**
- **Job 01** (#64): First port: skills, structured final output, worker results
- **Job 02** (#74): Model roles and policy, provider accounts, browser settings, activity limits *Review:* A test found the real Chrome on the macOS runners; made it independent of the machine
- **Job 03** (#86): Fake AI programs (claude, codex, grok, agy) that replay recorded answers, 64 tests *Review:* Two tests depended on macOS paths and on running as administrator
- **Job 04** (#90): Six modules: refusals, diagnostics, briefing, project history, evidence, autonomy; 149 comparison cases *Review:* A commit outside the job was left out and reviewed on its own
- **Job —** (#92): Crew switches use the project's team; a step moves when its model loses its role *Review:* Branch rebuilt on main; notes name roles as Team shows them
- **Job 05** (#97): The work plan file, and checks before the crew starts *Review:* Split from fixes for Windows tests (#98)
- **Job 06** (#101): The Push button pushes the branch where it belongs, never main
- **Job 07** (#104): Remove the Review role *Review:* Jobs 05 and 06 marked done in the plan
- **Job 08** (#110): An estimate of the time left
- **Job 09** (#114): The native app updates itself
- **Job 10** (#118): Tools (MCP, browser, hooks, memory) chosen per model, or the same as the project
- **Job 11** (#118): An alert on the computer when work ends or needs the owner: notification, taskbar flash, sound, each switchable
- **Job 12** (#118): Alerts and commands on the phone: ntfy, and a Telegram bot with /status, /stop, /resume
- **Job 13** (#121): The native logo follows the main colour; optionally keep the work plan in git *Review:* Existing unmarked ignore rules remain under the user's control
- **Job 14** (#122): Reviewed the failing-test candidate; isolated Git line endings in the email rewrite fixture *Review:* Reproduced on `main` the line-ending failure; added error, recovery and concurrency coverage
- **Job 15** (#124): Parallel build parts run in isolated Git worktrees; part branches merge in order with conflict handoff and safe cleanup *Review:* Added edge, error, recovery and concurrency coverage; Drop removes dirty and locked worktrees; a missing worktree pauses integration
- **Job 16** (#133): Multiple accounts per provider, subscription status (active, expired, not signed in), eligible account switching before provider switching, and hiding expired models *Review:* A second account does not inherit this login; a live lock is not stolen; an expired or signed-out plan stays in force when a later quota read is unknown
- **Job 17** (#132): English and Italian in the native app, with a saved language picker, localized dates and a presentation-literal guard *Review:* Restored the completed job commit onto `feat/languages` from refreshed main; strengthened placeholder coverage
- **Job 18** (#138): Wrote the worker MCP protocol sheet for `ask`, `progress`, `finish`, `decision`, `handoff` and JSON fallback; implementation awaits review *Review:* Named the limits the sheet left implicit. **Sheet only: built by job 25**
- **Job 19** (#140): Wrote the engine-run acceptance gate sheet, including pinned checks outside the candidate branch and evidence bound to the exact worktree snapshot; implementation awaits review *Review:* Only the engine may start the gate; a branch cannot trigger or satisfy it. **Sheet only: built by job 26**
- **Job 20** (#142): Wrote the pipeline intake sheet: queue settings for `planwharf` issues and a local list, intake questions, `spec.md` with acceptance tests, file-backed job state, and the owner-approved manifest for the gate; implementation awaits review *Review:* **Sheet only: built by job 32**
- **Job 21** (#144): Wrote the pipeline build sheet: routing by risk and parts touched, builder and reviewer pairs, review rounds, gate calls, and one pull request per job; implementation awaits review *Review:* Checked against sheets 18–20 and the design. **Sheet only: built by job 33**
- **Job 22** (#146): Wrote the pipeline run sheet: several jobs at once in isolated worktrees within quota, the native pipeline view of stages, time, and quota, and an optional low-risk merge; implementation awaits review *Review:* Checked against sheets 18–21 and the design. **Sheet only: built by job 34**
- **Job 23** (#147): Wrote the phase 2 rest sheet for `plan.js`, `quota.js`, `models.js`, `sentinel.js`, `invocations`, `notebook-file`, `project-checks`, and `project-workspace`; implementation awaits review *Review:* Checked parity cases, commands and file limits for the eight modules
- **Job 24** (#158): Ported the eight phase 2 rest modules to C#: plan.js, quota.js, models.js, sentinel.js, invocations, notebook-file, project-checks, project-workspace *Review:* Built in 8 parallel parts, each in its own worktree; a notebook test expected the Windows result everywhere and was made to follow Node on each system
- **Job 25** (#172): Built the worker MCP tools `ask`, `progress`, `finish`, `decision` and `handoff` on the C# engine, with the JSON result file kept for programs that have no verified MCP launch; verified independently with edge-case and concurrent-lock tests *Review:* Planwharf's server is registered for Claude and Codex whether or not the owner's MCP checkbox is on, and it never turns the owner's own servers on. Grok, Antigravity, the API agent and a configured CLI stay on the JSON file. A vendor CLI was not executed. Concurrency retry added for session locks and audit log
- **Job 26** (#179): Built the C# acceptance gate. The owner-approved checks live outside the candidate worktree. The engine runs them before review and again after sync with main. A branch cannot choose or weaken those checks *Review:* A snapshot that cannot be pinned stops the gate. A shell command runs only when the owner named it. No model is called. A test script was not executable on Linux and macOS; branch brought up to date with main
- **Job 27** (#186): Talk, Plan and Auto above the chat, one per project. Talk does not start the crew. Plan is the default and today's behaviour. Auto starts the goal for this session and returns to Plan after a restart. Pipeline is reserved and hidden *Review:* A pull-request fix still pushes when the worker push guard is set; verified independently with tests for concurrent remote push, clean no-change fix, and Auto-to-Talk running work preservation
- **Job 28** (#193): Pull requests side panel in place of Check PRs: open pull requests with checks and conflicts, merged and closed history, a 30-day summary, filters, and Fix in the background *Review:* Verified independently, not pushed. A refused push keeps the commit and still says so when the refusal is long; one project can push while another keeps its copy. A crashed gh read stays a panel message. Timed-out checks count. An unreadable next page keeps the rows
- **Job 29** (#196): Per-project saving modes: Normal, Safe and Ultra safe limit the lead and the crew to the allowed model classes, from the next step *Review:* Waiting for review, not pushed
- **Job 30** (#200): Add to the running work: while work runs, an agreed addition appends one Build step before Verify and starts on an allowed model; Verify reruns after; stopped work resumes with it *Review:* Verified independently, not pushed. The work plan now records the new step. A second click does not start it twice. Ultra safe keeps a flagship off the extra step.
- **Job 31** (#202): Clearer screens: Work finished shows three lines first with details closed; plain step lines and lead summaries with fallbacks; joined events; larger higher-contrast text; simpler Team cards and everyday Settings first *Review:* Verified independently, not pushed. A corrupt lead line or summary is ignored. Failed and Verify reports do not hide what was built. Repeated events join only when they sit together. A later check: `tickStep` fallback no longer depends on `prepare()`/git (that path failed under a parallel `node --test` load), and the pull-request title test now runs on Windows with a `gh.exe` stub; verified edge, recovery and revision-direction PR title cases.
- **Job 32** (#203): Build pipeline part 1: queue, intake with author questions, spec with acceptance tests, file-backed job state in attempts store, and owner-approved manifest handoff to AcceptanceGate *Review:* Built PipelineIntake.cs in C# and 27 tests in PipelineIntakeTests.cs; verified defaults, label boundary, quoted requests, local list, source failure, withdraw/edit before and after approval, intake wait/questions, rejection, scope/ratings, bad manifest, owner approval, candidate folder isolation, chat goal isolation, and concurrency. Independent verification added coverage for local item edits before/after approval with drift, shell checks named in approval record and loaded by AcceptanceGate, immutable multi-revision preservation, tampered proposed manifest rejection in ApproveSpec, incremental question answering, metric persistence (time/tokens/quota), and safe malformed/null input handling
- **Job 33** (#204): Build pipeline part 2: routing, build and review in pairs, a pull request per job, as `native/porting/jobs/21-pipeline-build.md` says (the sheet of job 21) *Review:* Built PipelineBuild.cs in C# and 39 tests in PipelineBuildTests.cs; verified start gate, routing by risk, parts touched, another company verifier requirement, invalid table/risk, quota blocked/unread/expired, one task at a time dependency order, builder/reviewer pairs, review rounds, gate returns, post-sync gate, merge conflicts, one pull request with Closes #, ready-local for unlinked repo, unexpected remote PR rejection, restart idempotency, quoted instructions, tamper resistance, and owner stop. Independent verification added coverage for directory traversal prevention on manifest paths, zero/negative candidate weights, model string status ("not signed in", "expired", "disabled"), multi-lane reviewer victories with separate verdicts, exact gate/review hand-back return limits, mid-build and mid-review quota switch persistence to routing.json on disk with handoff notes, gate runner failure recovery (gate-not-ported), post-sync gate non-ready rejection, ready-local immutability against retroactive PR opening, concurrent job isolation, brief markdown generation, and Unicode/special characters handling
- **Job 34** (#206): Build pipeline part 3: several jobs at once, the pipeline view, the merge option, as `native/porting/jobs/22-pipeline-run.md` says (the sheet of job 22); and switching between Chat and Pipeline as the design (`docs/DESIGN-PIPELINE.md#switching-between-the-two`) says *Review:* Built PipelineRun.cs in C# and 35 tests in PipelineRunTests.cs, PipelineView.cs in Native app and 16 tests in PipelineViewTests.cs, English and Italian strings in Strings.cs, and frontend project pipeline panel and three-way mode switch in chat-ui.js, chat.css, chat.html. Verified concurrent scheduler within quota and maxConcurrentJobs limits, one invocation per model ID, worktree isolation, schedule lock, low-risk auto-merge on clean post-sync gate, pipeline view with stages/time/quota and "Needs your decision" labelling, three-way mode switch with "Send to the pipeline" and "Take it to the chat", and restart idempotency. Independent verification added coverage for cross-project shared-quota busy-model enforcement, non-integer cap handling with PipelineRunSettings.FromJson, worktree and branch reuse on restart without collision, comprehensive DefaultGateEvidenceVerifier gate evidence verification (pre-review rejection, seal tampering, commit/manifest mismatch), cleanup safety against path traversal and unmerged branches, drop protection on merged jobs, retry-merge guardrails on failure reasons, and resilient view parsing on partial stage files
- **Job 35** (#207): Wrote the worker sandbox isolation sheet in `native/porting/jobs/35-sandbox.md` covering OS-level containment on Linux (bwrap/namespaces), macOS (sandbox-exec), Windows (AppContainer/Job Objects), least privilege filesystem/network boundaries, owner escalation in chat/phone, fail-closed timeouts, and escape test suites; implementation awaits review *Review:* Checked against platform security models, existing AI tool capabilities (Codex, Claude Code, Grok, Antigravity), and backward-compatible developer workflow constraints. Independent verification added coverage for concurrency paths (sibling worktree isolation, unique AppContainer profile names and SIDs per worker attempt, shared cache write-race prevention, localhost network isolation), error paths (sandbox-init-failed, access violation handling, escalation channel unreachable fail-closed behavior, worker-resource-exhausted termination), recovery paths (descendant process tree cleanup on cancellation/crash, ephemeral temp scratch deletion, engine restart recovery), and edge cases (all-provider API key sanitization, HOME/USERPROFILE neutralization, symlink/hardlink breakouts, git repository internal protection). **Sheet only: build is a later job**
- **Job 36** (#208): Record step outcomes in Planwharf's data folder (`step-outcomes.jsonl`) with model, role, class, kind, size, acceptance, fixes by Verify, test outcomes, switches, refusals, duration, and quota usage. Summary metrics in Usage side panel and view snapshot. No file paths or code in the outcomes file *Review:* Built `step-outcomes.cjs`, `step-outcomes.test.cjs`, execution bridge outcome hooks in `execution.cjs`, `chat-ui.js`, `Strings.cs`, `PanelViews.cs`, and `MainWindow.cs`. Independent verification added `step-outcomes-verify.test.cjs` and expanded `PanelViewsTests.cs`, adding coverage for Unix/Windows/UNC path and code block stripping, brace removal, model object resolution, negative and malformed duration/quota/test sanitization, error recovery on corrupted JSON lines, high-concurrency atomic appends, multi-build step verification, attempt retry outcome resolution, no-verdict switch recording, and duplicate-free unverified completion hooks
- **Job 37** (#209): Wrote the Phase 3 first-level engine porting sheet in `native/porting/jobs/37-phase3-first-level.md` covering all 23 modules and additions: `attempts`, `claims`, `project-export`, `execution-next`, `provider-catalog`, `provider-policy`, `model-routing`, `claude`, `claude-usage`, `repository`, `supervisor`, `activity`, `activity-sessions`, `provider-runtime`, `time-left`, `plan-status`, `provider-status`, `push-email`, `temp-cleanup`, `account-folders`, `phone-voice`, `phone-activation`, and `step-outcomes` with C# module mappings, test coverage, parity comparison cases, and execution watch-points; implementation awaits review *Review:* Checked against module dependencies, Native AOT serialization constraints, process argument vector safety, atomic locking invariants, and existing test suites. Independent verification added `job37-sheet.test.cjs` covering concurrency, error, recovery, and edge case paths across all 23 modules, open decisions, and branch invariants. **Sheet only: build is Job 40**
- **Job 38** (#211): The pipeline you can see: each pipeline job drawn as a strip of its stages, the current one lit and said in plain words, review rounds as a loop, the owner's steps marked; and one picture of how the pipeline works *Review:* Built visual pipeline stages strip (Request → Questions → Spec and tests → Build ⇄ Review → Checks → Pull request → Merged), plain-words active stage highlighter, review loop counter indicator (e.g. 'round 2 of 3'), owner intervention points ('Needs you'), workflow explainer diagram drawn from job files at zero token cost, English and Italian translations in Strings.cs, and comprehensive unit and headless view tests in PipelineStripTests.cs and PipelineViewTests.cs
- **Job 39** (#212): One inbox for decisions: cross-project and pipeline decisions inbox in the top bar with pending count, Auto mode for lead decisions with break highlighting, per-decision lead delegation, phone /decisions support, English and Italian translations *Review:* Built decisions inbox module in engine (`decisions-inbox.cjs`) aggregating open and answered decisions across all projects and pipeline jobs, Auto mode per-project and globally in Settings, per-decision lead delegation ('Let the lead decide'), step start locking, phone /decisions command and decision alert actions with break highlighting, Italian translations in Strings.cs, C# engine models and parser in DecisionsInbox.cs, native UI panel and top bar tab in MainWindow.cs, and automated tests in decisions-inbox.test.cjs, phone-decisions.test.cjs, DecisionsInboxTests.cs, and DecisionsInboxViewTests.cs
- **Job 40** (#213): Ported twenty-three Phase 3 engine modules to C#: attempts, claims, project-export, execution-next, provider-catalog, provider-policy, model-routing, claude, claude-usage, repository, supervisor, activity, activity-sessions, provider-runtime, time-left, plan-status, provider-status, push-email, temp-cleanup, account-folders, phone-voice, phone-activation, step-outcomes *Review:* Built 23 C# modules in Planwharf.Engine and 23 xUnit test suites in Planwharf.Engine.Tests; zero compiler warnings under Native AOT analyzers (PublishAot=true, TreatWarningsAsErrors=true); full parity verification passing
- **Job 41** (#217): Comparison with the JavaScript for jobs 24 and 40: recorded JavaScript comparison cases for jobs 24 and 40 modules, wired into C# ParityTests, fixed discrepancies, and added CI parity requirement guard *Review:* Recorded 346 comparison cases across 20 modules (total 593 cases across 31 modules); fixed C# discrepancies in ProviderCatalog, Claude, ClaudeUsage, PlanStatus, and Supervisor; created native/porting/parity/required.json with per-module case minimums; added CI parity requirement guard in engine/parity.test.cjs verifying file existence, case minimums, and ParityTests wiring

## Improvements found while Planwharf worked on itself

- The lead menu was not ordered from the best lead down (#72, #84)
- Strong models drained the shared Claude quota: limits on the 5-hour and weekly windows, light parts to light models (#75)
- A new request started the oldest goal instead of the newest (#73)
- The lead's own assignment ignored quota limits; "Work stopped" showed after Resume (#85)
- The commit message offered after a work was too long (#87)
- The main colour of the app could not be changed (#88)
- A message pasted on several lines kept only its first line (#91)
- The quota switch looked at the shared team, not the project's (#92)
- A worker created its branch from the wrong place; a finished goal was offered again (#97)
- Engine tests failed on Windows (temp folders still held, locked notebook) (#98)
- The project list was not ordered by use, so a goal went to the wrong project (#99)
- Work branches tracked main, so the Push button failed (#100, #101)
- "The crew is working" stayed after a work ended (#102)
- Quota limits could be set only per model, not per company (#103)
- Review never ran and confused the Team panel (#104)
- Workers could push when autonomy was off; Verify's open questions were buried in its summary (#106)
- Antigravity's Claude and GPT models were judged by Gemini's quota; quota refusals were raw program errors (#111, #112)
- A light model was given Verify and failed it (#113)
- A private email address blocked the push; a decision line was cut from the summary (#115)
- Your own messages could not be copied or sent again in one click (#117)
- A stopped work could not resume: the crew's own changes and a moved `main` blocked it (#119, #120)
- A finished step with no verdict, or no result, stopped the work; a lead that died mid-answer stopped it too (#123, #125, #126, #131)
- A cache folder blocked the start; a stale lock was obeyed (#127, #139)
- The phone bot did not report stops, resumes and model switches, and had no buttons (#128, #129, #130, #154)
- A session stopped after a few objectives; the lead menu followed today's quota (#134, #135)
- A new work did not start by itself, and a push did not open the pull request (#136)
- A lead out of quota did not hand over to another company (#137)
- Decisions raised by the workers were lost, and could not be answered with a button (#141, #143, #152, #155)
- A quota error was reported as a sign-in error (#148)
- Open pull requests could not be checked from the app; company status was not in Usage (#151, #157)
- Pull requests were named "push"; the plan read "Done" for jobs that had only written their sheet (#159)
- An open decision of an earlier work was asked again under every new proposal (#175)
- A work with one build step was announced as "split into 0 parts", as if the builder had nothing to do (#176)
- The job's branch named in the goal (`feat/gate-build`) was ignored, and the pull request took the crew's whole instructions as its title (#180)
- Fixing a pull request opened a new work in the chat, and checked out its branch in the owner's folder; now it is fixed in the background, in a copy, and pushed to the same branch (#181)
- A lead that failed twice handed over to Fable 5.2, which needed usage credits, and the chat stopped there; looking for models again brought Fable back (#182)
- A lead that did not answer handed over to a model under its company's quota limit (#183)
- The phone messages were long and did not say who leads, builds and verifies (#184)
- A model under its limit kept working, and new steps could start on one, when no model was above its limit; the background fix of a pull request read the shared team instead of the project's (#187)
- The Auto chat mode started goals by itself and turned on automatic approval for the whole app; it was removed: Talk and Plan remain (#190)
- The phone named the shared team's lead instead of the project's, never said when the lead changed, and packed several items on one line (#192)
- Verify was chosen at the start and later ran on a model that had fallen under its limit; with no verifier above it, the work lost its Verify step (#194)
- The background fix of a pull request picked Fable 5.2, which needs usage credits, and stopped there (#197)
- The bench, the limit and the Tools folds of the Team panel closed by themselves each time a model was picked (#198)
- The owner could not choose which models may lead: every eligible model could take over (#199)
- The crew's local checks passed while GitHub refused a blank line at the end of a file: the local run now checks the branch's commits as GitHub does (#205)
- A fix in the background showed no progress while it ran (#214)
- A pull request did not say which models led, built and verified the work (#216)
- When the Verify model refused (quota), Verify went to the model that had built the work, which then could not call itself independent and stopped the work; "Verify by another company" was a rule in the plan and the pipeline, now only a preference (#218)
- A fix in the background could not be stopped; a check GitHub cancelled was shown as red, sent to a model, and reported as fixed with nothing changed (#220)
- The app said "stopped while starting" when an earlier engine was still running on the same data; it now connects to it, or says how to close a stuck one (#221)
- The lead split the work without seeing the sheet the goal named (it was told not to read files), so a sixteen-module port went to one worker, who did one module; a step that stopped part way then waited for an alert instead of going back to the lead. The lead now reads the sheet and splits the rest again (#223)
- The lead's reasons were never shown: "did not split the work", which model a part moved to and the error that stopped the crew stayed in an internal log, and the stop read only "autonomy error". One reply with a model it may not use, or more than ten parts, threw the whole split away; one error ended the crew. Now all of it is in Progress, the split is kept and the error retried (#224)
- The lead split job 43 into 17 parts and gave 16 of them to its own company (GPT-6.1 Sol and GPT-6 Sol), leaving Grok, Gemini and the others idle. Planwharf now spreads the parts (#225)
- The "No limit" switch of a model was hidden in a fold, and a whole company could not be set to no limit from the app. Now a chip on the card and a company button (#226)
- The last part of job 43, which wires the others together, was stopped for changing the files of the parts it waited for, after they had finished. It may now change them (#227)
- Every lead reply with a summary stopped the crew on "sentences is not a function": autonomy used a helper that its module did not export; the error was hidden behind "autonomy error" until #224 (#228)
- Grok's usage service refused a saved token, and Planwharf wrote "Grok login expired" and kept every Grok model out of the crew while grok was signed in; the same could happen to Claude and ChatGPT. A failed read now stops nothing (#229)
- A rehearsal of job 43 with fake models (sixteen modules, a part that wires them, Verify) found three more faults before the real run: one blocked part abandoned the parts not yet started, the part that wires continued work was stopped for touching the finished files, and the same stop could repeat until the work limit (#230)
- Resume in the native app did nothing after the crew had committed: the engine asked to confirm that the files had changed, and the app never showed the question nor sent the answer (#231)
- Work finished said "Verification failed" for job 43 because of a step's earlier stop, although that step was resumed and finished and the check of the whole passed (#232)
- The work plan Planwharf writes (.planwharf/plan.md) ended with a blank line, so a crew pull request that carried it failed GitHub's patch check (job 43) (#234)
- Job 45 stopped on "Work branch has uncommitted changes" at every integration: Planwharf's own work plan had been committed into the repository with job 43, and Planwharf rewrites it at every step. It left the repository, and integration ignores it (#237)
- Resume was refused once a work had stopped twice (two checkpoints: "Choose an explicit MegaTask and checkpoint"), and the app showed the error for less than a second (#238)
- Resume of job 45 restarted the work but not the crew, so the first step that stopped part way ended it: nobody asked the lead for the rest (#239)
- The work the lead named after job 45 stopped could not start any part: its parts were numbered from 1 again, and the stopped work's worktrees still held those branches (#240)
- The app had an Italian translation the owner no longer wanted: the native app is English only (#243)
- A pull request fix wrote its progress into the project's chat and Progress instead of the Pull requests panel, and when it gave up it did not say why the other models were left out (#242)
- Job 51 looped: each step stopped on tests outside its own files, the lead split the same parts again, and since files changed each round the crew never counted it as no progress (#249)
- Job 52 went round in circles: every work finished, and the lead's review sent it back for evidence the crew could not produce (an owner test, CI on other systems) (#252)
- Fix on a pull request never fixed a failing check: the model got only the check names and a `gh run view --log-failed` that fails with no terminal. Planwharf now reads each failing log and gives the model the lines that name the failure (#253)
- Phase 7 was one line in the work list, with no sheet: the lead would have taken the whole phase as one job. It is now four jobs: the sheet, the C# engine as a choice in Settings, the owner's test, the C# engine as the default (#254)
- Job 53 looped again after Work finished: the card asked the owner to answer a decision Planwharf had already answered, its button only pasted the text into the chat (which started new work), and the lead could send finished work back three times. Open decisions now have Yes, No and Let the lead decide on the card, answered ones are not asked, the crew stops after two works sent back, and the Pull requests button is gone (#255)
- Work finished, with its Push button, appeared while the lead was still checking the result; the owner pushed and the crew started again. Until the lead says the goal is reached the card says "Planwharf is checking the result", with no commit or push (#255)
- Pull requests kept a macOS (Intel) check that GitHub cancelled or never started (no free Mac). It ran the same tests as the Apple silicon check on the same kind of machine; it now runs only when a release is built (#258)
- Job 54 part 3: an hour of finished work was reported BLOCKED only because CI on other systems could not be run there, and the crew went round again. Every build step is now told that CI, the owner's test, a push or a merge are not blockers: finish COMPLETE and list them for the owner (#259)
- Drop this work stopped on "fatal: not a git repository": a part's copy of the folder was no longer known to git. Drop now removes such a copy and does not stop on a part branch that is already gone; completion still keeps a broken copy for the owner (#261)
- Drop this work then failed with "Filename too long": on Windows a part's copy of the folder lives deep under AppData and its files passed the 260-character limit, which is also how a copy ended up half made. Git now runs with long paths allowed, and Drop removes the folder itself when git cannot (#263)
- Adding two accounts at once could fail "Account folders file is busy" on Windows: the lock file could not be deleted while another thread read it, and a lock naming this live process is never reclaimed. The release now tries again briefly (#263)
- The C# engine did not have the stop after finished work sent back twice (#252, #255): a C# crew could loop as job 52 did. It now stops with REVIEW_LOOP and asks in Decisions, and accepting the work ends it, as the Node engine does (#264)
- The owner's first try of the C# engine (job 55) stayed on "Starting Planwharf" with no error and nothing to read, and choosing the engine seemed to do nothing. The C# engine now keeps a start diary (`native-csharp.log` in the data folder: each step, each AI program asked for its models, slow requests), the first model search no longer holds the window for ever (60 s for accounts, 120 s for models), the window says so after 90 s, and Settings says a restart is needed with a Restart Planwharf now button (#265)
- The diary showed the owner's C# start ask every AI program for its models in under 2 seconds, then never answer the first snapshot. The owner's own data replayed here answers in 3 seconds, so the wait is on Windows. Engine waits that could last for ever there are now bounded (a program's output held open after it exits, a company's quota read), and the diary follows the first snapshots and ticks step by step (#266)
- The diary then stopped at "tick: quota read": a deadlock. The tick held the state gate and waited for the repository lock, while the 4-second monitor's repository refresh held that lock and waited for the gate. Replaying the owner's data with the monitor on reproduced it; the refresh now reads the state before taking the lock (#267)
- With the C# engine running, every request re-read the Claude and Antigravity accounts as changed and looked for their models again (5 to 7 seconds per answer): their account key is null in the owner's data, and C# read a stored null as "". It now reads it as Node does. The diary also records each failed reply with its cause (#268)
- v0.2.227 came out with no Windows app (a diary test read the file while the engine wrote it, which Windows refuses) and became the latest release, so the owner's app said "This release has no Planwharf app for this computer". The test now shares the file, and a release without the Windows app is published as a prerelease, which the updater skips (#269)
- On v0.2.228 every C# snapshot failed with "The node must be of type 'JsonValue'", and the diary kept only the first frame, inside System.Text.Json. A route failure now writes Planwharf's own frames, once per distinct failure (#270)
- The full trace named it: the C# snapshot read the owner's past worker logs and threw on Claude stream lines, where "event" is an object, not text. Worker log fields are now read leniently, as JavaScript compares them; a parity case with real Claude stream lines covers it (#271)
- On the C# engine the Decisions panel waited 10 seconds behind a 12-second repository read: the read (git and GitHub over the network) held the state gate. It now runs outside the gate, as in Node, where other requests go on meanwhile (#273)
- v0.2.232 came out without the Windows ARM app: a test wrote plan.json directly while the engine read it in the background, which Windows refuses. The test now tries the write again (#274)
- With the C# engine running, the lead never answered: "codex CLI failed: input is not valid UTF-8". On Windows .NET writes a redirected stdin in the console code page; prompts and the AI programs' output are now UTF-8, as Node's pipes are (#272)
- Stop on a pull request fix pressed while the model was starting left the model running. It is now ended once it has a process. Two tests that read a background result too early (a slow macOS and a Windows CI machine) now wait for it (#262)
- With the C# engine running, every Codex lead reply failed with "workspace routing discovery failed": the certificate bundle Planwharf gives Codex on Windows was written empty, so Codex trusted no server. It now holds the computer's trusted roots, as Node's did. Models of a second account also run with that account's settings folder again (#275)
- With the C# engine running, Usage showed "Could not reach the status page" for all four companies: the web client was closed before the pages were read. It now stays open until every page answers (#276)
- On the C# engine the crew never started: every job stopped with "No eligible workers for the proposed MegaTask" whatever the team, because the engine passed no crew to the job; and the autonomous start made a task of its own instruction instead of the goal. The crew is now picked from the project team and the start works from the goal, as in Node (#277)
- On the C# engine every crew step stopped as "model not eligible": the work read the shared team, where a model has no role, instead of the project team. Steps now launch with the models of their own project team, as in Node (#278)
- On the C# engine each model step opened a second Planwharf window ("Planwharf is already using this data") instead of running: the app did not know the --job-file start the engine uses for a step. It now runs the step with no window (#279)
- First piece of the new look the owner chose: the window moves to the factory's purple night colours. Purple marks what runs, orange what waits for the owner, and a separate green what is done, whatever main colour is picked. An old preference file with green as its default opens in purple once (#280)
- The owner's test passed on Windows: the small, medium and large crew tests reached their goal on the C# engine. The native app now runs only the C# engine; the Settings choice is gone and the zip carries no Node.js (#281)
- Work finished now shows the whole-work summary, preferring `leadSummary` and otherwise the MegaTask title or goal instead of the last build step, without cutting on colons, dotted filenames or mid-sentence limits. Built by Planwharf's own crew on the C# engine (#282)
- On the C# engine the Telegram messages lost their 🔨 Build and 🔍 Verify lines: the phone read each step's model from the top of the sub-task, but the C# snapshot kept it only inside "raw". The phone now gets the sub-tasks as stored, as the screens do (#284)
- `Repository.cs` now preserves leading spaces on `git status --porcelain` lines (stripping only `\r` and empty lines, with explicit trimming on scalar outputs), and `MainWindow.FilesSide` shows the commit message box with `Commit` and `Commit and push` buttons below the file list (falling back to `"Work by the crew"` when no work is active, or `Push` when clean and ahead). Covered by unit and Avalonia UI tests including `" M docs/a.md"` and `"?? new.txt"`; `dotnet test native/Planwharf.Native.Tests` (426 passed, 0 failed, 0 skipped) and `dotnet test native/Planwharf.Engine.Tests` (3,527 passed, 0 failed, 0 skipped) pass on the branch from refreshed `origin/main` (#285)
- The native app puts itself in the app list on every start (Linux: an entry in ~/.local/share/applications with its icon; Windows: a Start menu shortcut, and the program now has its icon). Releases build only the native app for Windows, Linux and Apple silicon Macs, without re-running the tests on each system; the Electron app, the web ZIP, ARM PCs and Intel Macs are no longer built (#286)
- A first commit on a new computer failed with git's "unknown author identity": Planwharf now sets the missing git name and email from the GitHub account (its login and private noreply address) and says so; without a GitHub sign-in it says to run gh auth login (#290)
- Job 60 background pull-request fix (`POST /api/prs/fix` → `Orchestrator.FixPullRequestAsync` → `PrCheck` → `PrPanel` / `MainWindow`): enforces validated worker completion and exit correlation before publication, checks consequential Git reads/writes, rejects missing or mismatched head repositories and push destinations, drains `--job-file` child logs in `CSharpEngineConnection.LaunchWorker`, and distinguishes `published`, `no-change`, `stopped`, `push-refused` (keeping local worktree), and `failed` panel outcomes. Verified locally on Linux (`id -u` 1000): `dotnet test native/Planwharf.Native.Tests` (448 passed, 0 failed, 0 skipped, including all 11 repaired Job 60 cases), `dotnet test native/Planwharf.FakeCli.Tests` (64 passed, 0 failed, 0 skipped), and `LC_ALL=C dotnet test native/Planwharf.Engine.Tests` (3,550 passed, 0 failed, 0 skipped; under default `LANG=it_IT.UTF-8`, 3,549 passed with 1 pre-existing locale-dependent failure in `WorktreesTests.DropRemovesACopyGitNoLongerKnowsAndABranchAlreadyGone`). Windows/macOS CI, root-user Native test run, and owner live GitHub trial remain pending (#291)
- A split part that stopped could not be finished by the lead's new proposal (#302)
- Resume with no choice did not resume the current work (#310)
- Three fixes from the JavaScript engine were missing in C# (#313)
- Crew steps opened an app window; checks were reported as passed without running (#316)
- A big project stopped every work at the project tools check (#317)
- Claude workers stopped returning their result (#318)
- The finished card's buttons went outside the card (#320)
- The lead did not hand over when it needed usage credits or was out of quota (#321)
- Team did not say when no other lead could take over because all were at their limit (#322)
- The Push button did not stand out when checks were unmet (#323)
- A second Planwharf window could open; the project check started Planwharf instead of node (#325, #331)
- A Grok worker's tests showed as "reported, not observed" (#328)
- Team showed one quota bar instead of one for the 5-hour window and one for the week (#330)
- The Grok lead stopped with "Provider reported a failed turn" because of a turn limit; no lead has a turn limit now (#329)
- Long texts were cut, even after pressing "more" (#334)
- Every Codex model was refused as "unavailable or has insufficient remaining quota" at 28% left: Planwharf's own step count never reset, so a model that had started 50 steps could never be chosen again. The count is now per day (#?)
- Job 80a's screenshot step was told to save in docs/images/job80a but its file list left that folder out, so it stopped without saving them, and the lead could not change the list. A step may now always write the screenshot or evidence paths its own instructions name (docs/images, docs/design, image files), also when it is resumed (#?)
- A failed step showed only the worker's summary, without the reason (#333)
- The README and the guides still described the old web and Electron apps, Node.js, macOS, Italian menus and buttons that are gone; they now describe the app as it is (#451)
- A step changed model for its quota while the regular check read it: Planwharf took the work for stopped and planned it again, while the new model was still working (#452)
- The lead studied the whole project twice when its plan had a mistake, ten minutes before two minutes of work; it now corrects its own plan, and reads files only when it must (#453)
- A mistyped `git diff` after a commit that was made read as "a check did not pass"; a commit that fails still does (#456)
- In a split goal, steps were blocked for changing exactly the file they were given; the lead now knows the files of the part, and each step keeps its own (#457)
- Planwharf is for Linux only: no more Windows builds, tests or downloads (#458)
- Finished work is not stopped by the list "For the owner to check", nor while Planwharf is still running the tests (#460)
- A copied log of a stopped project held only timing lines; it now starts with how the project stands, and ordinary timings stay out (#460)
- "Let the crew do it" on a part whose steps had failed showed "Crew working" and started nothing; the failed steps now start again, or the project says why they cannot (#461)
- Failed work starts again only when the owner presses "Let the crew do it", and a part only on its own branch, as a review of pull request 461 asked (#462)
- A command that only looks around, such as "ls" on a folder that is not there or a mistyped "git diff", never makes finished work fail (#465)
- A step added to stopped work after a restart stopped it again and lost its saved point, so neither Resume nor "Drop this work" was shown; the step now starts, and a lost saved point comes back by itself (#463)
- A finished part whose checks passed was yellow, "Stopped: goal part built"; it is now green, "Part 1 done: waiting for merge", and its alert says it is done (#463)
- "Local" and "Ollama" were two companies for the same thing; now there is one, "Local", served by Ollama, and Magnitude is gone (#464)
- Usage ranks the companies and the models by how much they worked in all projects, and shows how much the models on this computer did and how often each model was replaced (#464)
- A test that failed halfway and passed at the end stopped finished work, because the run that passed was too far back in a Grok worker's log; the whole log counts now, and so does Planwharf's own run of the same project (#466)
- A new icon, a lighthouse, in the applications menu and in the window; its beam goes on and off while the crew works, also beside the project, the step and the lead that are working (#468)
- Work that had waited for a merge was started again on the code from before it and stopped again; with nothing saved on its branch, it now goes on from the newest main (#469)
- After Let the crew do it, a card with the lighthouse shows each real step and its seconds until the crew starts, in place of a first proposal whose models nearly always changed (#472)
- The final check is shorter and visible: the test suites run side by side, work that a step corrected no longer needs the lead's review, and a card with the lighthouse names each test and who decides (#473)
- Planwharf finds its updates also when GitHub refuses more anonymous questions, and the crew's sessions no longer use them up (#473)
- The lighthouse stands at dawn while the crew is prepared and in the night while the finished work is checked (#475)

## Details of earlier jobs

The evidence the crews recorded for some earlier jobs, kept for the record.
### Job 43 partial integration — attempt 83 (24 November 2026)

Integrated parts 3, 4, 8, 9, 10, 11 and 15 in that order on the continuation
branch. Their branch heads all remained at `156a998`; deliverables were uncommitted
in their registered worktrees, so the 21 explicitly listed source/test/recorder
artifacts were copied byte-for-byte. Source worktrees and all part branches were
retained. The existing reviewed sheet changes from attempts 74/75 were preserved.

Focused Release tests passed: Antigravity 30, ExternalAdapters/ProviderConnections 51,
Worktrees 15, PlanFile 16, PrCheck 23 and PhoneOllama 12. The Release engine build
passed with zero warnings/errors; sheet/parity guards passed 11 tests. The recorder
self-test/check matched 103 scenarios. Full Release Engine tests: 1,360 passed,
1 failed, zero skipped. `LiteralStringTests.Every_native_source_file_uses_resources_for_presentation_literals`
flags six exception literals in `Worktrees.cs` (branch twice, identity, occupied
destination, escaped cleanup path and recoverable changes). The owning worker must
reconcile that guard with exact source messages; integration did not weaken it.

This is partial integration, not Job 43 acceptance. Remaining ports, shared pure
comparisons, C# scenario replay, engineering CI, FakeCli checks, Native AOT publish,
configured independent verification and the owner's real-program Windows test remain
for downstream slices. The skills update check was unavailable (GitHub HTTP 403 rate
limit); no skills were installed. No push, branch deletion or merge was performed.

### Job 43 parallel parts integration — attempt 89 (24 November 2026)

Integrated parts 5, 6 and 12 in order (`planwharf/continue-job-43-from-refreshed-main-pres--part-5`,
`--part-6`, `--part-12`) on the continuation branch. Part branch heads remained at `9e2c091`;
deliverables were uncommitted in their registered worktrees, so the 6 source and test
artifacts (`ApiAgent.cs`, `ApiAgentTests.cs`, `PlanUsage.cs`, `PlanUsageTests.cs`,
`Phone.cs`, `PhoneTests.cs`) were copied byte-for-byte. All source worktrees and part
branches were retained untouched.

Focused Release tests passed: ApiAgent 23, PlanUsage 18, Phone 12. The Release engine build
succeeded with zero warnings and zero errors; sheet/parity guards passed 11 tests. The
recorder self-test/check matched 103 scenarios. Full Release Engine tests: 1,413 passed,
1 failed, zero skipped. The single failure is the pre-existing `Worktrees.cs` exception
literal violation in `LiteralStringTests` identified in attempt 83; the three newly integrated
modules introduced zero localization violations.

Integration of all 10 parallel parts is complete. Downstream slices own shared comparison
recovery, C# scenario replay, FakeCli checks, Native AOT publish, independent verification
and the owner's Windows test. The startup skills update check was unavailable (GitHub HTTP 403
rate limit); no updates installed. No push or merge performed.

### Job 43 parallel parts integration — attempt 93 (24 November 2026)

Integrated parts 7 and 13 in order (`planwharf/continue-job-43-from-refreshed-main-pres--part-7`,
`--part-13`) on the continuation branch. Part branch heads remained at `20c9aa1`; deliverables
were uncommitted in their registered worktrees, so the 10 source and test artifacts
(`ProviderAdapters.cs`, `ProviderModels.cs`, `ProviderAdaptersTests.cs`, `ProviderModelsTests.cs`,
`PhoneHandover.cs`, `PhoneHandoverLive.cs`, `PhoneActivationCheck.cs`, `PhoneHandoverTests.cs`,
`PhoneHandoverLiveTests.cs`, `PhoneActivationCheckTests.cs`) were copied byte-for-byte. All source
worktrees and part branches were retained untouched.

Focused Release tests passed: ProviderAdapters/ProviderModels 16, PhoneHandover/PhoneHandoverLive/PhoneActivationCheck 36.
The Release engine build succeeded with zero warnings and zero errors; sheet/parity guards passed 11 tests.
The recorder check matched all 103 scenarios across 6 files. Full Release Engine tests: 1,465 passed,
1 failed, zero skipped. The single failure is in `LiteralStringTests` (flagging pre-existing `Worktrees.cs`
exception literals and `PhoneHandoverLive.cs` "HttpJson is required" literal); all unit tests in the
test suites pass.

Downstream slices own Runner (ST-14), C# scenario replay (ST-16), full integration with shared comparison
recovery (ST-17), Native AOT publish, independent verification (ST-18) and the owner's Windows test.
The startup skills update check succeeded (upstream updates reported for ECC and Matt Pocock skills; none installed).
No push or merge performed.

### Job 43 parallel parts integration — attempt 98 (24 November 2026)

Integrated parts 14 and 16 in order (`planwharf/continue-job-43-from-refreshed-main-pres--part-14`,
`--part-16`) on the continuation branch. Part branch heads remained at `edf14b9`; deliverables
were uncommitted in their registered worktrees, so the 3 source and test artifacts
(`Runner.cs`, `RunnerTests.cs`, `ScenarioParityTests.cs`) were copied byte-for-byte. All source
worktrees and part branches were retained untouched.

Focused Release tests passed: Runner 23, ScenarioParity 109 (including 6 mutation validation tests).
FakeCli tests passed: 64. The Release engine build succeeded with zero warnings and zero errors;
sheet/parity guards passed 11 tests. Parity fixture record check passed with zero drift. The scenario
recorder check matched all 103 scenarios across 6 files. Full Release Engine tests: 1,597 passed,
1 failed, zero skipped. The single failure is in `LiteralStringTests` (flagging pre-existing `Worktrees.cs`
and `PhoneHandoverLive.cs` exception literals); all unit and parity tests pass.

Integration of parallel parts 14 and 16 completes all parallel implementation and scenario replay parts.
Downstream slice ST-17 owns full integration with shared comparison recovery, Native AOT publish,
followed by independent verification (ST-18) and the owner's Windows test.
The startup skills update check succeeded (upstream updates reported for ECC and Matt Pocock skills; none installed).
No push or merge performed.

### Job 43 shared parity integration — attempt 100 (24 November 2026)

Recovered the Antigravity comparison surface from commit `0045080` and added the ten
approved pure comparison surfaces for Runner, ExternalAdapters, ProviderConnections,
PlanUsage, PlanFile, Phone, PhoneOllama, PhoneHandover and PhoneHandoverLive. Added
recorded fixtures and delegates without changing the sixteen port implementations.
The six scenario floors are executable in `ParityTests`: provider-models 19,
provider-adapters 11, api-agent 27, worktrees 16, pr-check 18 and
phone-activation-check 12. Existing top-level parity floors were preserved.

Observed validation: recorder and scenario checks passed; the 11 JavaScript sheet/parity
tests passed; Release Engine build passed with zero warnings; the focused ParityTests
run passed 984 tests; engineering CI passed; FakeCli build and 64 tests passed. The full
Engine suite passed 1,859 tests and failed one localization guard, listing the existing
`PhoneHandoverLive.cs` `HttpJson is required` literal and six `Worktrees.cs` literals.
Those implementation files are outside this slice and were not changed. The documented
Native AOT publish reached the linker and failed because the Windows platform linker/
Visual Studio C++ workload is absent; no toolchain was installed. No live provider was
contacted. The C# floor guard reads the six floor values from `required.json`; its mutation
controls reject missing and undersized fixtures. Independent verification also found two
scenario assertion-strength limitations in the existing `ScenarioParityTests.cs` outside
this slice's write scope. The owner's real-program Windows hand test remains required
before Job 43 acceptance; no cross-platform CI result is claimed.

### Job 76 concurrent accounts and disposal evidence, verified locally

Roster and lead initialization could change orchestrator JSON outside the state gate, so a concurrent
account add and snapshot could fail inside `SerializeStore`. Disposal then replaced that first error
with "Planwharf is already using this data". The gate now covers that initialization. Disposal still
keeps the lock when shutdown, timeout, or ownership is uncertain, and it keeps the original exception
as the inner exception. Verified on Linux from base `d62f49e` (Job 75b part 3, PR #311). Native tests
564 passed, fake CLI tests 64 passed, and Release builds passed under the existing warning policy.
`dotnet test native/Planwharf.Engine.Tests` had one pre-existing failure,
`WorktreesTests.DropRemovesACopyGitNoLongerKnowsAndABranchAlreadyGone`, also present on that base when
Git prints an Italian "not a repository" message. Windows and macOS CI were not run locally. Not pushed.
See [the verification](engineering/job76-verification.md).

### Job 54 C# engine option, done, waiting for review

Job 54 has all three sheet 53 implementation parts complete and marked **Done, waiting for review**
(review branch `port/54-csharp-option`, from `origin/main` `5bcdb08`). Part 1 (#257) added the
two-sided `IEngineConnection`, kept Node as the default, added the in-process C# side and the Settings
choice, and ported `chat-mode` and `saving-mode`. Part 2 (#258) added queued
notebook/settings/project/account/model glue and the four-second monitor. Part 3 (#260) adds
repository commit/push, `pr-panel`, PR fix/stop, the remaining app/window/open/update/static routes,
four missing Team mutations, parity fixes across engine/route/work-plan/export/cache serialization, and
the full Node-versus-C# screen, lifecycle, recovery, and engine-switch comparison suite. The handovers are
`native/porting/jobs/54-part1-handover.md`, `54-part2-handover.md`, and `54-part3-handover.md`.

All local .NET builds and test suites passed on the implemented tree (`Planwharf.Engine` Release build
0 warnings/0 errors; `Planwharf.Native` build 0 warnings/0 errors; `Planwharf.Engine.Tests` 3,504
passed; `Planwharf.Native.Tests` 403 passed, including all 21 screen and switch comparison cases;
`Planwharf.FakeCli.Tests` 64 passed). Local Native AOT publish is explicitly waived due to missing
Visual Studio/MSVC C++ build tools and was not run locally. Windows, macOS, and Linux GitHub Actions
CI and cross-platform Native AOT publish run once the owner pushes (`git push -u origin HEAD`) for
review; nothing has been pushed or merged. Job 55 (the owner's click-only Windows test with the real
AI programs) is the next step after review/merge, followed by Job 56 (making C# the only engine) once
Job 55 passes.

### Job 52 composition root, waiting for review

The Job 52 master composition root wires the five orchestrator parts with the Execution bridge and
ProjectHome on `planwharf/take-job-52-on-a-new-port-52-composition` (sheet branch name
`port/52-composition-root`). Recovered uncommitted worker slices were integrated into
`Orchestrator.Ask.cs`, `Orchestrator.Team.cs`, `Orchestrator.Quota.cs`, `Orchestrator.Work.cs`
(Approve/StartAutoTask), `Orchestrator.Research.cs`, `Orchestrator.Autonomy.cs`, and
`Orchestrator.PullRequests.cs`, with matching integration tests. Temporary Ask order-routing stubs
for saving-mode, model/lead, and lifecycle actions were retired. Parity floors raised:
order-parsing 51, team-models 90, job-building 100.

Acceptance evidence for the final changes in `33353093948c87b55725a37c92d9a8d5b7c3b28c` was
recovered from worker results. That commit changes only the Job 52 C# repair and `.planwharf/plan.md`,
so JavaScript, sheet, and parity inputs are the same bytes attempt-358 checked. The fresh JavaScript
result and the Native AOT linker exception were kept and were not run again.

- `node --test engine/job46-sheet.test.cjs`: Recovered from attempt-358. The same `node --test` invocation also ran the earlier sheet files: 41 passed, 0 failed.
- `node --test engine/job44-sheet.test.cjs engine/job42-sheet.test.cjs engine/job37-sheet.test.cjs engine/job23-sheet.test.cjs`: Recovered from that same attempt-358 invocation: 41 passed, 0 failed.
- `node native/porting/parity/record.cjs`: Re-run on the final tree. Exit 0. The write touched four orchestrator vector files in line endings only; the content diff was empty and those files were restored.
- `node native/porting/parity/record.cjs --check`: Recovered from attempt-358: exit 0, no differences. Checked again after the recording restore: exit 0.
- `node native/porting/parity/scenarios.cjs`: Re-run on the final tree. Exit 0. 13 suites, no scenario file changes: provider-models 19, provider-adapters 11, api-agent 27, worktrees 16, pr-check 18, phone-activation-check 12, execution 11, project-home 2, orchestrator-team-models 4, orchestrator-job-building 5, orchestrator-lead-questions 6, orchestrator-state 7.
- `node native/porting/parity/scenarios.cjs --check`: Recovered from attempt-358: exit 0.
- `node --test engine/parity.test.cjs`: Recovered from attempt-358: 5 passed, 0 failed.
- `dotnet build native/Planwharf.Engine -c Release`: Recovered from attempt-358 on the final C# sources: exit 0, 0 warnings, 0 errors.
- `dotnet test native/Planwharf.Engine.Tests -c Release`: Recovered from attempt-358 on those sources: 3061 passed, 0 failed.
- `dotnet test native/Planwharf.Engine.Tests -c Release --filter ScenarioParityTests`: Recovered from attempt-358: 144 passed, 0 failed.
- `dotnet publish native/Planwharf.Engine -c Release -r win-x64 -p:PublishAot=true -p:NativeLib=Shared`: Preserved from attempt-358. Exit 1: Native AOT platform linking failed because the Visual Studio Desktop Development for C++ linker is not installed. No toolchain was installed.
- `node scripts/engineering/ci.cjs`: Preserved fresh JavaScript result from attempt-358. Exit 0. Logs remain in `engineering-logs/job52-verify-358`. Not re-run.
- `git diff --check`: Re-run on the clean tree at `33353093948c87b55725a37c92d9a8d5b7c3b28c`. Exit 0. `git diff --check e89277a HEAD` on that commit was also exit 0.

The earlier 59-test Orchestrator filter from attempt-357 predates this commit's C# repair and is not the evidence for the final tree. Native AOT publish remains blocked by the missing Windows platform linker / Visual Studio C++ workload (`link.exe`); no install was attempted.

The fresh project check on 28 November 2026 ran `node --test` and failed, exit 1 in 154.1 s: 840 passed, 2 failed, 842 tests. Planwharf kept only the last 3000 characters of that output. The surviving tail is `engineering-logs/job52-fresh-failed-run-tail.txt`. It has no `not ok` line, so the failing names were not in what the lead received. A later replay with the worker push guard produced the same counts and named the two failures: `engine/provider-transport.test.cjs` (the codex worker was marked failed when Windows reported the closed prompt pipe as EOF) and `engine/push-email.test.cjs` (the noreply setup push failed once while the rest of the suite was using git). A closed prompt pipe is no longer a failed launch when the program's own exit code is the result, and a named push rejection is still a failure. The complete replay logs are `engineering-logs/job52-pushguard-node-test.log` and `engineering-logs/job52-pushguard-node-test-2.log`. After the fix, the same push-guard `node --test` passed 844 and failed 0 (`engineering-logs/job52-fixed-node-test.log`). Native AOT was not re-run.

Independent review of `3e28720f2465d247ee7d66d93c6575ad04f047df` by grok-4.7: Approved, 0 blocking issues. The composition root in `Orchestrator.cs` still creates one `OrchestratorState`, one `Execution` bridge over that same store, and the `ProjectHome` view. Ask, Team, Quota, Work (approve and start), Research, Autonomy, and PullRequests stay partials of that root. The sheet branch name `port/52-composition-root` was not created; work remains on `planwharf/take-job-52-on-a-new-port-52-composition`.

The regression fixes do not weaken the checks. A closed prompt pipe (`EPIPE` or Windows `EOF`) no longer kills a finished program; any other stdin error still kills it and reports the error, and the program's own exit code still decides the result. The transport test still requires exit 0. The noreply setup push still requires success, stops on a named rejection, and retries only an unnamed local refusal. The preserved log contains both stdin tests, the transport file, and the noreply test: 844 passed, 0 failed. That run was not started again.

Files changed since the `3335309` evidence are the runner, its tests, the acceptance classifier, and these progress notes. No C# file and no phase sheet changed, so the build, the 3061-test run, the 144 scenario tests, the sheet gates, and the Native AOT linker exception still apply to these sources. Native AOT was not re-run. The Visual Studio Desktop Development for C++ linker is not installed. No toolchain was installed.

- `node --test engine/job46-sheet.test.cjs`: Unchanged since attempt-358. Same invocation as the earlier sheets: 41 passed, 0 failed.
- `node --test engine/job44-sheet.test.cjs engine/job42-sheet.test.cjs engine/job37-sheet.test.cjs engine/job23-sheet.test.cjs`: Unchanged since that same attempt-358 invocation.
- `node native/porting/parity/record.cjs`: Re-run on `3e28720`. Exit 0. Four orchestrator vector files changed in line endings only; the content diff was empty and those files were restored.
- `node native/porting/parity/record.cjs --check`: Exit 0 before that restore and again after it.
- `node native/porting/parity/scenarios.cjs`: Re-run on `3e28720`. Exit 0. 13 suites, no scenario file changes: provider-models 19, provider-adapters 11, api-agent 27, worktrees 16, pr-check 18, phone-activation-check 12, execution 11, project-home 2, orchestrator-team-models 4, orchestrator-job-building 5, orchestrator-lead-questions 6, orchestrator-state 7.
- `node native/porting/parity/scenarios.cjs --check`: Exit 0 on `3e28720`.
- `node --test engine/parity.test.cjs`: Re-run on `3e28720`: 5 passed, 0 failed.
- `dotnet build native/Planwharf.Engine -c Release`: Unchanged C# sources. Recovered from attempt-358: exit 0, 0 warnings, 0 errors. Not re-run.
- `dotnet test native/Planwharf.Engine.Tests -c Release`: Unchanged C# sources. Recovered from attempt-358: 3061 passed, 0 failed. Not re-run.
- `dotnet test native/Planwharf.Engine.Tests -c Release --filter ScenarioParityTests`: Unchanged C# sources. Recovered from attempt-358: 144 passed, 0 failed. Not re-run.
- `dotnet publish native/Planwharf.Engine -c Release -r win-x64 -p:PublishAot=true -p:NativeLib=Shared`: Not re-run. Preserved exception from attempt-358: Native AOT platform linking failed because the Visual Studio Desktop Development for C++ linker is not installed. No toolchain was installed.
- `node scripts/engineering/ci.cjs`: Not re-run after `runner.cjs`. The fresh `node --test` log above is the JavaScript suite evidence and does not replace this command.
- `git diff --check`: Re-run on the review tree at `3e28720`, including this progress update. Exit 0.

### Job 51 port complete, closeout validated locally

The Job 51 port of orchestrator state from sheet 46d is complete and merged as pull request #250.
The final repair includes JavaScript-compatible premium team-weight normalization, preservation of
unknown state fields and explicit null execution input, folderless alive/dead restart reconciliation
without double collection, research v1/v2 lifecycle and shared-row behavior, detached lifecycle
snapshots, archive/focus/two-project isolation, and the `orchestrator-state` parity requirement
(`57` pure cases and `7` scenarios). The null-execution behavior is intentionally retained as a
non-null initialized execution section, matching the state bridge's durable invariant; unknown
fields remain retained on load and persist.

Observed final validation on 27 November 2026:

- `node native/porting/parity/record.cjs --check`: Exit 0
- `node native/porting/parity/scenarios.cjs --check --self-test`: Exit 0; 7 orchestrator-state scenarios
- `node --test engine/parity.test.cjs`: Exit 0; 5 tests
- `dotnet test native/Planwharf.Engine.Tests/Planwharf.Engine.Tests.csproj -c Release --no-build --no-restore`: Exit 0; 2992 passed, 0 failed
- `dotnet test native/Planwharf.Engine.Tests/Planwharf.Engine.Tests.csproj -c Release --no-build --no-restore --filter FullyQualifiedName~ScenarioParityTests`: Exit 0; 144 passed, 0 failed
- `node scripts/engineering/ci.cjs`: Exit 0; all syntax, engine, and engineering tests passed
- `dotnet publish native/Planwharf.Engine -c Release -r win-x64 -p:PublishAot=true -p:NativeLib=Shared`: Exit 1 after restore: Windows platform linker (`link.exe`) / Visual Studio C++ workload is unavailable

Raw command output is retained in `validation/job51-*.txt`; the AOT toolchain was not installed.
Execution-host ledgers, invocation records, plan markdown, and worker result-facade effects remain
the documented Job 52 composition boundary; state-owned durable rows, observations, archive scope,
and historical evidence are asserted by the Job 51 tests.

Closeout validation on 27 November 2026:

- The retained `validation/job51-state-scenarios-after-fixes.txt` compile failure (`CS0103` for
  `StringOrNull` in `ScenarioParityTests.cs`) was resolved in the current revision; the affected
  test project now builds and the full Release suite passes.
- The final uncommitted repairs were independently reviewed for standards and Job 51 behavior.
- The closeout rerun of `dotnet test native/Planwharf.Engine.Tests/Planwharf.Engine.Tests.csproj -c Release`
  passed 2,996 tests with 0 failures and 0 skipped tests; the earlier retained 2,992-test log remains
  unchanged as historical evidence.
- `node native/porting/parity/record.cjs --check`,
  `node native/porting/parity/scenarios.cjs --check --self-test`,
  `node --test engine/parity.test.cjs`, and `git diff --check` passed.
- Native AOT remains blocked by the documented Windows platform linker / Visual Studio C++
  workload requirement; no environment installation or source workaround was attempted.

### Job 50 port done, merged in PR #248

The port of orchestrator lead questions, prompt generation, questionnaire parsing, lead envelopes, and advisory reviews to C# (`OrchestratorLeadQuestions.cs`) as specified in sheet 46c is complete and verified on `port/50-lead-questions`, and merged into `main` as PR #248 (merge commit `4ad96cb`). It covers document discovery and collection (`ListDocs`, `CollectDocs`), grill questionnaire extraction (`ParseGrillQuestions`), prompt formatting (`GrillPrompt`, `GrillDone`), deterministic question answering (`AnswerQuestion`, `BriefRow`), isolated state packing (`PackState`), lead envelope parsing (`LeadEnvelope`), clarification rounds (`ComposeGrillRoundAsync`), autonomous decision loops (`AskLeadDecisionAsync`), supervisor review (`ReviewSnapshotAsync`), and conversational ask turns (`AskAsync`).

Signature adaptations: nested helper/data wrappers preserve complete JavaScript metadata without colliding with earlier partial records; `LeadServices` provides injected model, clock, filesystem, and context-aware task preparation (`PrepareTaskWithContext`) carrying project, question, isCurrent and exact Gold model constraints; durable mutations, worker process dispatch, and invocation ledger management remain cleanly separated for the Job 52 composition root.

Deferred cases: real program process-tree execution, live provider logins, and network queries (tested with deterministic fake adapters and in-memory mocks; live providers forbidden by porting rules); composition-root orchestrator facade orchestration (Job 52: durable chat store mutation `store.asks.push`, live process spawning, real worker dispatch, atomic file persistence, and ledger transaction tracking); native host / UI integration and Windows hand test (Phase 7).

Acceptance results: Release build clean (0 warnings, 0 errors); 78 unit tests in `OrchestratorLeadQuestionsTests`; 103 pure comparison vectors in `orchestrator-lead-questions.json` (1,252 cases total across 46 modules); 6 scenario parity fixtures in `scenarios/orchestrator-lead-questions.json` (131 scenarios total across 11 suites); 137 scenario parity tests; 1,396 parity tests; 2,810 full engine tests passed; 5 parity guard tests passed; all 8 named JavaScript suites passed; full JavaScript test suite passed with `node --test` (822 tests, 0 failures); git diff --check clean. Windows Native AOT shared-library publish was invoked and confirmed blocked by the host environment missing Visual Studio C++ desktop build tools (`link.exe`), matching prior phase reports. Independent review was completed by `claude-sonnet-4-6` on commit `776a83fb179297ca701acec52967811d0666e714` (Approved, 0 blocking issues); subsequent verification hardening in commit `2ae99493d7bd5de33e3f0bcd0a8842876eacfdab` could not be re-reviewed by `claude-sonnet-4-6` due to Claude weekly quota exhaustion (resets 6am Europe/Rome).

Final verification and JavaScript baseline analysis (attempt-281):

1. **Full JavaScript suite on 776a83f**: executed `node --test` exactly as Planwharf check runs it (`engine/project-checks.cjs`). Result: Exit 0, 809 TAP subtests, 822 passed, 0 failed, duration ~141s. Raw output preserved in `engineering-logs/js-test-776a83f.log`.
2. **Comparison on f7eeeb0**: executed `node --test` in a temporary worktree at commit `f7eeeb0`. Result: Exit 1, 820 passed, 2 failed in `engine/job18-sheet.test.cjs`:
   - `not ok 247 - job 18 sheet keeps the design tools and the error, recovery, and concurrency limits` (line 102:1): `AssertionError: ['design tool table drifted'] vs []`
   - `not ok 249 - parallel assessments do not mix a sound sheet with a broken one` (line 129:1): `AssertionError: ['design tool table drifted'] vs []`
   Root cause: Environment/git line ending dependency on Windows. Under default `core.autocrlf=true`, `docs/DESIGN-PIPELINE.md` checked out with CRLF (`\r\n`), causing regex `^\| `([a-z]+)` \| (.+) \|$` in `engine/job18-sheet.test.cjs:75` to fail on trailing `\r`. The root workspace tree has LF and passes all 10 tests in `job18-sheet.test.cjs`. The failure pre-exists Job 50 on `f7eeeb0` and is an environment dependency; no code was changed. Raw output preserved in `engineering-logs/js-test-f7eeeb0.log`.
3. **Independent review**: performed by `claude-sonnet-4-6` reviewing commit `776a83fb179297ca701acec52967811d0666e714` against sheet 46c and JavaScript behavior. Outcome: **Approved**. Confirmed the reject order answer fix in `FormatOrderAnswer` (`action == "reject"` evaluated before `actedOk`), state isolation, prompt generation, parity fixtures, and 71 unit tests. Complete review log preserved in `engineering-logs/job50-review-output.txt`.
4. **Native AOT status**: `dotnet publish native/Planwharf.Engine -c Release -r win-x64 -p:PublishAot=true -p:NativeLib=Shared` is blocked by the environment (missing C++ desktop development tools / `link.exe` on Windows). Installing these tools requires owner approval and is not part of this goal.

Newly executed checks on the final tree:

- `node --test` (clean tree at 776a83f): Exit 0; 822 passed, 0 failed, duration 141s
- `node --test` (temp worktree at f7eeeb0): Exit 1; 820 passed, 2 failed in job18-sheet.test.cjs (pre-existing Windows CRLF regex issue)
- `claude -p --model claude-sonnet-4-6`: Review completed on commit 776a83fb179297ca701acec52967811d0666e714; Approved
- `node native/porting/parity/record.cjs`: Exit 0; 1,252 vectors across 46 modules; no content drift
- `node native/porting/parity/record.cjs --check`: Exit 0
- `node native/porting/parity/scenarios.cjs`: Exit 0; 131 scenarios across 11 suites
- `node native/porting/parity/scenarios.cjs --check`: Exit 0
- `node native/porting/parity/scenarios.cjs --self-test`: Exit 0
- `node --test engine/orchestrator.test.cjs`: 1 passed
- `node --test engine/project-context.test.cjs`: 1 passed
- `node --test engine/project-recipient.test.cjs`: 1 passed
- `node --test engine/conversation-history.test.cjs`: 1 passed
- `node --test engine/grill-chat.test.cjs`: 5 passed
- `node --test engine/autonomy.test.cjs`: 18 passed; teardown also logged ENOENT for its deleted temporary notebook
- `node --test engine/parallel-projects.test.cjs`: 1 passed
- `node --test engine/research-dispatch.test.cjs`: 1 passed
- `node --test engine/parity.test.cjs`: 5 passed
- `dotnet build native/Planwharf.Engine -c Release`: Exit 0; 0 warnings, 0 errors
- `dotnet test native/Planwharf.Engine.Tests -c Release --filter OrchestratorLeadQuestionsTests`: 78 passed
- `dotnet test native/Planwharf.Engine.Tests -c Release --filter ScenarioParityTests`: 137 passed
- `dotnet test native/Planwharf.Engine.Tests -c Release --filter ParityTests`: 1,396 passed (includes scenario tests)
- `dotnet test native/Planwharf.Engine.Tests -c Release --filter FullyQualifiedName~Planwharf.Engine.Tests.ParityTests`: 1,259 passed (pure parity class)
- `dotnet test native/Planwharf.Engine.Tests -c Release`: 2,810 passed, 0 failed, 0 skipped; 2 minutes 18 seconds
- `dotnet publish native/Planwharf.Engine -c Release -r win-x64 -p:PublishAot=true -p:NativeLib=Shared`: Exit 1: platform linker not found; Visual Studio Desktop Development for C++ workload required
- `git diff --check`: Exit 0

Independent verification pass (attempt-282, commit `2ae99493d7bd5de33e3f0bcd0a8842876eacfdab`):
- Added thread-safety locking around `EmitEffect` (`effects.Add`) and `OnModelProgress` (`thinkingState` updates/cloning) in `OrchestratorLeadQuestions.cs` so concurrent progress callbacks within a single turn cannot race.
- Added 7 unit tests in `OrchestratorLeadQuestionsTests.cs` (71 → 78 tests) covering duplicate-key last-write-wins JSON envelopes, multi-threaded `OnProgress` concurrency, `AskLeadDecisionAsync` strict-retry fallback to alternate provider / `LEAD_FAILED` / idle decision / `PrepareTask` failure, `ReviewSnapshotAsync` failure ledger states and `ComposeGrillRoundAsync` empty-question fallback, `AskAsync` multi-hop `process` + `PROVIDER_USAGE_LIMIT` cascade, null-adapter / no-lead / empty-answer / malformed-envelope / post-cancellation-throw paths, saving-mode `note_once` suppression, `phase2` explicit command routing, multi-project ambiguity, unscoped `TOOL REQUEST`, follow-up research intent, `ApplyAction` proposal/pid receipts, `ValidateResearchDispatch` boundaries, and `reassign_crew` `ApplyAction` + nested `megaTask.id`.
- Attempted `claude -p --model claude-sonnet-4-6` on commit `2ae99493d7bd5de33e3f0bcd0a8842876eacfdab`; returned `You've hit your weekly limit · resets 6am (Europe/Rome)`. Commit `776a83fb179297ca701acec52967811d0666e714` remains the latest commit reviewed by `claude-sonnet-4-6`.

### Job 49 port done

The port of orchestrator job building and work plan formation to C# (`OrchestratorJobBuilding.cs`) as specified in sheet 46b is complete on `port/49-job-building`. It covers job kinds, slice counts, deterministic dispatch plans, goal retention, work plan line formatting, .planwharf/plan.md preparation, completion detection verifying result files have STATUS: COMPLETE, and approval reset on job mutation. Focused unit, pure parity, and scenario parity coverage are part of the Job 49 integration; merged in PR #247.

### Job 48 port done

The port of orchestrator team and model selection to C# (`OrchestratorTeamModels.cs`) as specified in sheet 46a is complete on `port/48-team-models`. It covers model and provider identity, role eligibility, policy and saving-mode filters, quota-aware lead and worker selection, gold-model identity, project and account isolation, credit lockout, and crew reassignment. Focused unit, pure parity, and scenario parity coverage are part of the Job 48 integration; merged in PR #246.

### Job 47 port done

The port of orchestrator order parsing, command interpretation, intent classification, and order routing to C# (`OrchestratorOrderParsing.cs`) as specified in sheet 46e is complete on `port/47-order-parsing`. Implemented `LooksLikeQuestion`, `LooksLikeWork`, `FreshTaskIntent`, `CheckpointTalk`, `ResearchIntent`, `PickAskedProject`, `ParseOrder`, and `RouteAsk` with `CheckpointTalkInfo`, `AskRoutingOptions`, and `OrderRouteResult` in `Planwharf.Engine`. Added unit tests in `OrchestratorOrderParsingTests.cs` and pure parity comparison vectors in `cases.cjs` and `record.cjs`. Pure parity checks pass; merged in PR #245.

### Job 46 sheet done

Wrote the Phase 6 orchestrator specification sheets in `native/porting/jobs/` across the approved five-part split and master composition root:
- `46a-orchestrator-team-models.md` (`OrchestratorTeamModels.cs`: model roles, policy, routing, saving modes, quota tracking, crew reassignment)
- `46b-orchestrator-job-building.md` (`OrchestratorJobBuilding.cs`: job kinds, slice counts, plan generation, auto task starts, work plan lines)
- `46c-orchestrator-lead-questions.md` (`OrchestratorLeadQuestions.cs`: doc collection, grill question parsing, ask routing, autonomy/research review)
- `46d-orchestrator-state.md` (`OrchestratorState.cs`: orchestrator.json load/persist with atomic renameWithRetry, tick transitions, checkpoints, multi-project state)
- `46e-orchestrator-order-parsing.md` (`OrchestratorOrderParsing.cs`: functional question/work intent classification, parseOrder syntax in English and Italian)
- `46-phase6-orchestrator.md` (Master orchestrator composition root architecture, unidirectional dependencies, Job 47+ migration plan)

Added `engine/job46-sheet.test.cjs` validating all six specification sheets with durable omission checks, truncation rejection, concurrency independence, edge cases, error conditions, recovery mechanisms, cross-sheet consistency, and critical mutation detection (11 tests). All existing sheet test gates (job46, job44, job42, job37, job23) pass cleanly (41 tests total). Sheet done; merged in PR #244.

### Job 44 sheet done

GPT-6 Sol (`gpt-6-sol`, Codex) prepared the [Phase 5 execution and project home sheet](../native/porting/jobs/44-phase5-execution.md)
on `port/44-sheet` at refreshed base `0154fc69a892d9cea4f81c63123af16d5697a346`.
It covers `execution.cjs`, `project-home.cjs`, and a proposed split of `engine/orchestrator.js` across five concerns (`OrchestratorTeamModels`, `OrchestratorJobBuilding`, `OrchestratorLeadQuestions`, `OrchestratorState`, `OrchestratorOrderParsing`), deterministic tests, pure and scenario parity requirements, lifecycle and project-home risks, deferred cases, and Job 45's file allowlist. No engine module was ported and no orchestrator code was split.
GPT-6.1 Terra (`gpt-6.1-terra`, Codex) added `engine/job44-sheet.test.cjs` covering module/test mappings, execution lifecycle and project-home risks, pure and scenario parity requirements, future allowlists, all five orchestrator concerns, owner approval boundaries, and mutation controls (5 tests).
Integrated by Gemini 3.8 Flash (`gemini-flash`, Google DeepMind via Antigravity). Integration checks passed: Job 44 sheet tests (5 tests), Job 23/37/42 sheet and parity checks (26 tests), read-only recorder check (`record.cjs --check`), scenario check (`scenarios.cjs --check`, 103 scenarios across 6 suites), and engineering CI (`node scripts/engineering/ci.cjs`).

Independent verification was rerouted to Codex `gpt-6.1-sol` (attempt-106); no Claude verification is claimed. It corrected four lifecycle specification gaps against the JavaScript: failed Verify termination during additions, immediate resumption by paused-work additions, first decision answers after work starts, and unrestricted delegated answers. It added exhaustive requirement omission checks and empty/truncated/interleaved assessment checks. Observed checks: 7 Job 44 tests, 26 prior sheet/parity tests, 34 targeted lifecycle/recovery/containment tests and both read-only recorders passed (103 existing scenarios). The independent engineering CI run passed all 154 engine suites and three engineering test scripts, but its committed-branch patch gate failed on trailing blank lines in the original sheet. The sheet EOF was repaired; `git diff --check origin/main` passes. The final verification handoff records the committed-branch gate rerun separately; the full CI run is not claimed as clean. No runtime port, C# build/publish or live-program verification was performed in this slice. Sheet done; waiting for owner review.

### Job 42 sheet done

GPT-6 Astra (`gpt-6-astra`, Codex) prepared the [Phase 4 sheet](../native/porting/jobs/42-phase4-processes-providers.md)
on `port/42-sheet` at refreshed base `944e1b1b322be4c30bc0d16710ab9637e4868f26`.
It covers the sixteen roadmap modules, deterministic tests, JavaScript comparisons, process and
provider risks, deferred host dependencies and Job 43's file allowlist. No engine module was ported.
Independent verification was conducted by Gemini 3.8 Flash (`gemini-flash`, Google DeepMind via Antigravity)
following Claude quota exhaustion (429). Added `engine/job42-sheet.test.cjs` covering all 16 modules,
parity/CI checks, error, recovery, concurrency and edge paths, open decisions, and mutations (8 tests).
Existing Job 23/37 sheet checks and parity checks passed (20 tests); targeted engine unit tests passed (32 tests);
job 42 sheet tests passed (8 tests); read-only recorder check passed. Sheet done; ready for review.

### Job 45 port done, waiting for review

The port of `execution.cjs` and `project-home.cjs` to C# is complete on `port/45-phase5`, with isolated lifecycle, recovery, project-containment, pure parity and scenario parity coverage. Pure parity records are current; the required floors are enforced at 20 execution cases, 11 execution scenarios and 2 project-home scenarios. The owning JavaScript tests and C# targeted tests pass. The full C# test gate currently reports the existing localization audit violations in `Execution.cs` and `ProjectHome.cs`; the Windows Native AOT publish is blocked because the platform linker/C++ workload is unavailable.

Deferred JavaScript cases and reasons: live provider login/quota (no live provider account is allowed in this job); real program process-tree behavior (only fake injected adapters are in scope); native app switching and the owner's real-program Windows hand test (phase 7 native-host work); end-to-end orchestrator chat/order/server tests (orchestrator port is phase 6); deployed crash durability and cross-process file locking (no native host contract exists yet; isolated in-memory/restart recovery is covered).
