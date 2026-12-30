# The whole plan, in order

> **In short, for the owner.** Planwharf is now one native app with its engine in C#. Job **80**
> (Chat mode: you talk only with the lead) is nearly done: **80a, 80b and 80c are done** (#353,
> #402, #403; #410, #412; #425 (`fa42f37`)), **80d parts 1 and 2 are merged** (#431, #434; #433 added
> the Overview button), and 80d part 3 (the Talk · Factory switch and a minimal Factory page) is built
> on `planwharf/build-job-80d-part-3-from-refreshed-orig`, waiting for review and merge. Next is
> job 82, then jobs 83 to 96. Every job is in one line in
> the table [The jobs at a glance](#the-jobs-at-a-glance), with what it does and its status.

The owner only says: **"Read docs/NEXT-WORK.md and continue."** This file holds the whole plan:
Planwharf moves to one native app with its engine in C# (the plan drawn up with the owner on 12 and
13 November 2026; the details of each phase are in [native/porting/PLAN.md](../native/porting/PLAN.md)
and the porting rules in [native/porting/README.md](../native/porting/README.md)). Planwharf does the
jobs itself, one at a time, in the order below; each one is reviewed before it is merged.

## For the lead: how to continue

1. Read this file on the refreshed `origin/main` (`git fetch`, then `git show origin/main:docs/NEXT-WORK.md`):
   the copy in the folder may be older.
2. Take the **first job of the list below whose status is "To do" or "In progress"** (for a job in progress, its next part not yet done). Skip a job whose branch already
   exists on `origin` (`git branch -r`): it is done and waiting for review; say so to the owner.
3. If the folder has uncommitted changes, stop and tell the owner which files: do not start.
4. Create the job's branch (its name is in the list) from the refreshed `origin/main`, whatever branch
   the folder is on: `git fetch origin`, then `git switch -c <branch> origin/main`.
   **Except for a part of a split goal:** when Planwharf has already put the folder on a part branch
   (`planwharf/...-part-N`) for this work, stay on that branch and commit there. Planwharf marks the part
   built only from a commit on its own branch; on another branch the chain stops with `GOAL_PART_NOT_BUILT`.
5. **A job with a sheet:** plan it as its sheet says (the sheets are in `native/porting/jobs/` and in
   the sections at the end of this file): build, then a verification by another available
   model (of another company when one is free: a preference, not a requirement).
   **A job without a sheet yet:** write its sheet first, in `native/porting/jobs/`, with the shape of
   `04-briefing-refusals-autonomy.md`, then build it in the same run: the Verify step is the review,
   so do not stop for the owner after the sheet.
   **A job too big for one pull request** (it touches several separate parts of the app, or its sheet
   has more cases than one change can carry): do not build it all. Split it into parts that each stand
   alone, add each part as an entry of its own right after it (73a, 73b, ...) with its own branch, and
   build only the first part in this run.
   **Numbers follow the order.** The jobs still to do are numbered in the order they will be done. A new
   job goes at the end with the next number; when it must come earlier, the jobs still to do after it
   are renumbered, with their sheets and links.
6. In the same branch, change the job's status in the list below to **"Done, verified"**,
   so that once merged, the next reading starts from the next job.
   Also, before you start, move every entry that still says "Done, verified" and whose
   branch is merged into `main` (`gh pr list --state merged --head <branch>`) into the Done list as "Done (#N)", with its pull
   request number, here and in the progress page (`#?` → `#N`), in the same branch.
7. Commit on the branch. Do not push and do not merge: the owner pushes with `git push -u origin HEAD`
   and asks for a review.
8. Stop and ask the owner when a phase says so, when the two engines cannot be kept equal, or when a job
   needs a decision.
9. Do only the job you took. A test that already fails on `origin/main`, before your change, is not
   yours to fix: name it to the owner in your answer and in the commit message, and go on with the job
   (job 14 collects those failures).
10. A test that compares a path under the temporary folder compares it resolved
    (`ScenarioParityTests.RealRootForTests(path)` in C#, `fs.realpathSync` in JavaScript): on macOS
    `/var` is a link to `/private/var`, and the engine returns resolved paths.

## The list

Jobs are numbered in order; the porting jobs 01 to 04 come first. Each entry says its number, its
status, what it does, and in brackets its phase and branch.

### Where we are (30 December 2026)

- **Done:** jobs 01 to 60, 72, 74 (with 74a to 74d), 75 (with 75a and 75b; 75b part 3 is #311), 76, 77, 77a, 77c and 77d (#319), 78a (#324), 77b (#326), 78b (#327), 78c (#331), 78d (#339; with it job 78 is done), 79 (#341), 80a (#353 original implementation, #402 chat corrections and tests, #403 independent verification reports), 80b (#410, #412), 80c (#425, merge `fa42f37`), 80d parts 1 and 2 (#431 `382a5cd`, #434 `5e04880`), the Overview button (#433 `8be9a54`), and 81 (#371 to #373 and #375).
- **In progress:** job 80, split into 80a–80d. 80a is done and independently verified (unqualified pass on the isolated `f83b72e` six-file overlay in [the Part 2 gate](engineering/job80a-main-delta-gate.md) and [the final verifier](engineering/job80a-configured-verifier.md), with #353, #402 and #403 merged into `main`); 80b is done (#410, #412), 80c is done (#425, merge `fa42f37`); 80d parts 1 and 2 are merged (#431 `382a5cd`, #434 `5e04880`), and 80d part 3 (top Talk · Factory switch, minimal Factory destination, headless EN/IT tests) is built on `planwharf/build-job-80d-part-3-from-refreshed-orig` and awaits its pull request and merge. The branch `planwharf/prepare-job-80-s-specification-from-the-part-2` at `8a84fa6` is preserved untouched.
- **Next, in this order:** merge 80d part 3, then 82 (the factory view) to 96. Job 87 (macOS) is dropped: the owner decided on 21 December 2026 that there is no macOS version. Job 81 was moved up on 20 December 2026; the jobs after it moved down by one. The chat sheet `80-look-chat.md` now uses job 82; only the historical `80a-validation.md` still calls the factory view job 81. Job 79 (logs you can copy) was moved up on 16 December 2026, at the owner's request; the jobs after it moved down by one.
- The numbers 61 to 71 and 73 are not used any more: those jobs were renumbered 74 to 86 on 11 December.
- Keep this box up to date with every merged job, in the same branch as the job.

### The jobs at a glance

Still to do, in this order:

| # | What | Status |
|---|---|---|
| 80 | Chat mode: you talk only with the lead | In progress (80a–80c done; 80d #431, #434 merged, part 3 awaits merge) |
| 80d | Talk/Factory navigation and explicit start | Built (#431, #434 merged; part 3 awaits merge) |
| 82 | The factory view | To do (next) |
| 83 | Home: one tile per project | To do |
| 84 | The mascot, a separate desktop app | To do |
| 85 | The whole-work summary (#282) has no length limit | To do |
| 86 | Three things the owner met on Windows | To do |
| 88 | Linux finds every AI tool | To do |
| 89 | Parallel workers not stopped for files they must create | To do |
| 90 | The Repairs section for broken pull requests | To do |
| 91 | Remove the web app, Electron and the JavaScript engine, after a check | To do |
| 92 | Benchmarks | To do |
| 93 | Models chosen by results | To do |
| 94 | "Nothing to do, limit reached." when all the quota is used | To do |
| 95 | Unrun checks said in one short line | To do |
| 96 | Workers can see and use the app on screen, with Freefall | To do |

<details>
<summary>The jobs already done</summary>

| # | What | Status |
|---|---|---|
| — | Foundations: .NET 10, projects, porting rules | Done (#61, #79) |
| — | Fake AI programs (job 03) | Done (#86) |
| — | Module-by-module comparison with the JavaScript | Done (#81) |
| — | Modules with no dependencies (jobs 01, 02, 04) | Done (#64, #74, #90) |
| — | Windows and Linux ARM | Done (#80) |
| 05 | The work plan file, and checks before the crew starts | Done (#97) |
| 06 | The Push button pushes the branch where it belongs | Done (#101) |
| 07 | Remove the Review role | Done (#104) |
| 08 | An estimate of the time left for the work | Done (#110) |
| 09 | The native app updates itself | Done (#114) |
| 10 | Tools chosen per model | Done (#118) |
| 11 | An alert on the computer when work ends | Done (#118) |
| 12 | Alerts and commands on the phone | Done (#118) |
| 13 | The logo follows the main colour | Done (#121) |
| 14 | Review the commit "16 failing test files" | Done (#122) |
| 15 | Each parallel worker in its own copy of the folder | Done (#124) |
| 16 | Several accounts per company; expired plans | Done (#133) |
| 17 | The app in English and Italian | Done (#132) |
| 18 | Planwharf's own MCP tools for workers | Sheet done (#138) |
| 19 | Acceptance tests and the gate | Sheet done (#140) |
| 20 | Pipeline, part 1 | Sheet done (#142) |
| 21 | Pipeline, part 2 | Sheet done (#144) |
| 22 | Pipeline, part 3 | Sheet done (#146) |
| 23 | Sheet for the rest of phase 2 | Done (#147) |
| 24 | Port the rest of phase 2 | Done (#158) |
| 25 | Planwharf's own MCP tools for workers | Done (#172) |
| 26 | Acceptance tests and the gate | Done (#179) |
| 27 | Three chat modes, one click apart | Done (#186) |
| 28 | Pull requests | Done (#193) |
| 29 | Saving modes | Done (#196) |
| 30 | Add to this work | Done (#200) |
| 31 | Clearer screens | Done (#202) |
| 32 | Build pipeline part 1 | Done (#203) |
| 33 | Build pipeline part 2 | Done (#204) |
| 34 | Build pipeline part 3 | Done (#206) |
| 35 | Sandbox sheet | Done (#207) |
| 36 | Step outcomes | Done (#208) |
| 37 | Sheet for phase 3, first level | Done (#209) |
| 38 | The pipeline you can see | Done (#211) |
| 39 | One inbox for decisions | Done (#212) |
| 40 | Port phase 3, first level | Done (#213) |
| 41 | Comparison with the JavaScript for jobs 24 and 40 | Done (#217) |
| 42 | Sheet for phase 4, processes and providers | Sheet done (#219) |
| 43 | Port phase 4, processes and providers | Done (#233) |
| 44 | Sheet for phase 5, execution | Sheet done (#236) |
| 45 | Port phase 5, execution | Done (#241) |
| 46 | Sheets for the orchestrator | Sheet done (#244) |
| 47 | Port order parsing | Done (#245) |
| 48 | Port team models | Done (#246) |
| 49 | Port job building | Done (#247) |
| 50 | Port lead questions | Done (#248) |
| 51 | Port orchestrator state | Done (#250) |
| 52 | Port the composition root | Done (#251) |
| 53 | Sheet for phase 7, the native app on the C# engine | Sheet done (#256) |
| 54 | The native app runs the C# engine (phase 7) | Done (#257, #258, #260) |
| 55 | Stop: the owner's test | Done (#266–#279) |
| 56 | The C# engine becomes the only engine | Done (#281) |
| 57 | Files panel paths and the Commit button | Done (#285) |
| 58 | Telegram shows the Build and Verify lines again | Done (#284) |
| 59 | The app adds itself to the system app list | Done (#286) |
| 60 | Fix in the background works end to end | Done (#291) |
| 72 | Commit works on a new computer with no setup | Done (#290) |
| 74 | Planwharf splits a goal that is too big, in every project | Done (#295, #298, #299, #300) |
| 74a | Advisory size assessment before approval | Done (#295) |
| 74b | Start the first bounded part through Build and Verify | Done (#298) |
| 74c | Show the split card and owner override | Done (#299) |
| 74d | Continue after confirmed merge and announce progress | Done (#300) |
| 75 | Project tools checked; "Tests passed" only for tests that ran | Done (#303–#311) |
| 75a | Check project tools before any work starts | Done (#303) |
| 75b | Make build/test outcomes truthful | Done (#305, #308, #311) |
| 76 | A test that failed once on Linux | Done (#312) |
| 77 | Telegram setup that works first time | Done (#315) |
| 77a | Phone: no local model; Telegram asks the lead | Done (#314) |
| 77b | Phone settings use the section card | Done (#326) |
| 77c | Distinguish a step handover from a model switch | Done (#319) |
| 77d | Telegram uses Team's display names | Done (#319) |
| 78a | The shared section card | Done (#324) |
| 78b | Settings sections use the card | Done (#327) |
| 78c | Decisions groups use the card | Done (#331) |
| 78 | Clear sections everywhere (split into 78a to 78d) | Done (#324, #327, #331, #339) |
| 78d | The chat's cards use the same section style | Done (#339) |
| 79 | Logs you can copy | Done (#341) |
| 80a | Lead composer and recorded collapsible crew activity | Done (#353, #402, #403) |
| 80b | Inline decision controls | Done (#410, #412) |
| 80c | Goal sidebar | Done (#425, merge `fa42f37`) |
| 81 | Models on the owner's computer, with no quota | Done (#371, #372, #373, #375) |
| 87 | macOS: the app in the Mac app list | Dropped: no macOS version |

</details>

The full description of each job, with its branch, is in the two lists below.

### Still to do, in this order: the details

- **80 — In progress.** **Chat mode: you talk only with the lead**, section 2 of [the new look](design/new-look/NEW-LOOK.md) and [job 80 sheet](../native/porting/jobs/80-look-chat.md). Job 80 is split into four independently reviewable parts (80a, 80b and 80c are done; 80d is built, with part 3 awaiting merge); the parent remains incomplete until 80d part 3 merges, before job 82 (the factory view). *(New look)*
- **80d — Built; part 3 awaits merge.** Talk/Factory navigation and the explicit "Put it in the factory" action with a minimal Factory destination. Part 1 merged as #431 (`382a5cd`: EN/IT Factory keys, project-scoped path containment, read-only `FactoryViews`/`FactoryLoader`); #433 (`8be9a54`) added the Overview / Riepilogo button; part 2 merged as #434 (`5e04880`: the guarded "Put it in the factory" / "Mettilo in fabbrica" button). Part 3 is on `planwharf/build-job-80d-part-3-from-refreshed-orig` (no pull request yet): the top "Talk · Factory" / "Parla · Fabbrica" switch, separate from the composer's Talk/Plan, and a minimal Factory page (`MainWindow.Factory.cs`) with loading, empty, ready and unavailable states and stale-load and project-switch guards, with headless EN/IT tests (`FactoryNavigationTests.cs`). The assembly-line redesign stays in job 82. *(New look · part 4)*
- **82 — To do (next).** **The factory view**, section 3: the assembly line Requests → Questions → Specification → Builds ⇄ Tests → reviews by risk → Approve → Pull request / You decide, jobs as chips (orange waits for you, purple in progress, green done), the grill questions on the right *(New look · branch `feat/look-factory`)*
- **83 — To do.** **Home**, section 4: a tile per project, the one waiting for the owner first with an orange border, "New project" last, the companies' quotas at the bottom *(New look · branch `feat/look-home`)*
- **84 — To do.** **The mascot, a separate desktop app**, section 5. Write the sheet first (`native/porting/jobs/84-mascot.md`): the app (Avalonia, transparent always-on-top window, tray), the event folder or port every source writes to, the `planwharf-pet` command, the "Connect" button that writes Claude Code hooks and Codex `notify` after asking, the states and their priority, the walk, the character folders, the build in the release. Sheet only; the owner has it reviewed *(New look · branch `feat/mascot-sheet`)*
- **85 — To do.** The whole-work summary (#282) has no length limit: cut it at about 600 characters, at the end of a sentence *(Fixes · branch `fix/summary-length`)*
- **86 — To do.** Three things the owner met on Windows: the xAI status page "did not answer"; a goal the owner dropped is not offered again (`ProjectView.cs`); a new project starts with no builders in its team *(Fixes · branch `fix/owner-small-issues`)*
- **88 — To do.** **Linux finds every AI tool.** `ProviderRuntime.Executable` pins `~/.grok/bin/grok.exe` and `~/.gemini/bin/agy.exe` on every system, so on Linux and macOS Grok and Antigravity are found only through `PATH`, and an app opened from the app list may not have the installers' folders (`~/.grok/bin`, `~/.local/bin`) in its `PATH`. Look in the installers' own folders with the right name per system, and show in Team which file was found or why none was. A test per tool and system *(Fixes · branch `fix/linux-tool-paths`)*
- **89 — To do.** **A parallel worker is not stopped for files it was meant to create, or for a sibling's files** (owner, 12 December 2026, job 75 part 1: two of three Build workers ended "Stopped: changed files outside its scope" for `ProjectPrerequisiteDiscovery.cs`, the new file the first one was building; the work fell back to one worker). Read that attempt's logs and find which rule fired: the step's scope missing a file it had to create, or `Execution.cs` counting files left in the shared folder by a sibling that ended BLOCKED (only COMPLETE siblings are "owned"). Fix it so that a new file named by the step's own goal is in its scope, and a running or stopped sibling's files never stop another worker; a real change outside the scope still stops it. Tests with two parallel fake workers in one folder *(Fixes · branch `fix/scope-stops-parallel-workers`)*
- **90 — To do.** **The Repairs section: a broken pull request is repaired where you can see it** (owner, 11–12 December 2026: "Fix in the background" is the wrong idea; you could not tell if it worked, who was fixing it or how far it was, and a fix is needed to go on with the work). Replace "Fix in the background" with a **Repairs** section of its own beside the other panels, with a dot while a repair runs; the Pull requests list gets back into the app (its tab was dropped by mistake on 29 November) with a **Repair this pull request** button. Each repair is a card with the pull request, what broke (system, test, message), the models repairing and checking, its steps live and a plain result ("Repaired, checks green: you can merge" or "Not repaired, because…"); the main crew keeps working meanwhile; the phone says started and repaired or not. The steps are those a reviewer takes: read the GitHub failure; sort it (a flaky or cancelled check → run the check again with no code change; conflicts → merge `main` and resolve; a test written for one system → fix the test; a real bug → fix the code); try the fix locally on the failing test; push to the pull request's own branch; wait for GitHub. **Three brakes:** the same failure twice (same test, same message) stops the repair; at most 3 rounds in all; a round that would push nothing new does not push. Each stop says what was tried, with the history of attempts on the card. Reuse what works from job 60 (reading the failure, the pull request's branch, the push). **Done only after a live trial:** a real pull request with a deliberate failure, repaired end to end on GitHub, besides the tests with fake `gh` and `git` *(Fixes · branch `feat/repairs-section`)*
- **91 — To do.** **Stop first:** a full comparison of the native app with the web app and Electron, in the code and on screen (pictures of both with sample data), and the list of what the native app still lacks, with a proposal; the owner decides. Then the web app, Electron, the JavaScript engine and `server.cjs` are deleted together *(8. Removal)*
- **92 — To do.** **Benchmarks**, repeated on small, medium and large tasks: reliability, defects, time and quota, Planwharf against each AI tool alone; no saving claimed that the numbers do not show *(After the port)*
- **93 — To do.** **Models chosen by results**: the step outcomes of job 36 and the benchmarks rank the models per kind of work, once there are enough examples; the owner's roles and limits still decide *(After the port)*
- **94 — To do.** **Say "Nothing to do, limit reached." when the whole team is out of quota** (owner, 14 December 2026). When every model that could build, verify or lead has reached its quota limit, the chat and the work card say so in one plain line, with the time the first limit resets, instead of an empty or confusing state (for example "Approve and start" with nobody to do the work). No extra model calls. Tests for all-at-limit, one model left, and a reset time; a 1920x1080 screenshot in the pull request *(Fixes · branch `fix/limit-reached`)*
- **95 — To do.** **Unrun checks said in one short line** (owner, 16 December 2026: the work card listed three whole `dotnet test --filter ...` commands in yellow after "Tests did not run", a wall of text he could not read). The work card and its notes say one plain line, for example "3 required checks did not run, so their result is not known.", and the exact commands are under "more", whole. The same for "reported but not observed" and "could not be confirmed". No change to how checks are classified. Tests for one and several checks; a 1920x1080 screenshot in the pull request *(Fixes · branch `fix/short-check-line`)*
- **96 — To do.** **Workers can see and use the app on screen, with Freefall** (owner, 20 December 2026). Today the owner checks every screen change himself with screenshots. [Freefall](https://github.com/walidboulanouar/freefall) (MIT, version 0.3.0; Linux and Windows in preview) lets a model see the screen and use mouse and keyboard, and serves MCP (`freefall mcp`). The owner tried it on his Linux computer on 20 December 2026: the offline demo, then `ollama:qwen2.5vl:7b` on the real screen in dry run, with nothing sent outside the computer. Write the sheet first (`native/porting/jobs/96-freefall.md`): Freefall as an optional MCP tool for Verify workers on UI steps (open Planwharf, click, look, report what is broken), local models by default and a hosted model only after the owner agrees, dry run unless the step allows clicks, the port it uses (8765 was taken on the owner's computer), and what happens when Freefall is not installed. No code copied from Freefall. Sheet only; the owner has it reviewed *(After the port · branch `feat/freefall-sheet`)*

### Done

<details>
<summary>Open the details of the jobs already done</summary>

- **0. Foundations — Done (#61, #79).** .NET 10, engine and test projects, porting rules, README
- **1a. Test bench — Done (#86).** Fake AI programs (job 03)
- **1b. Test bench — Done (#81).** Module-by-module comparison with the JavaScript
- **2. Modules with no dependencies — Done (#64, #74, #90).** Jobs 01, 02, 04: skills, worker results, structured final, model roles and policy, accounts, browser settings, activity events, refusals, diagnostics, briefing, project history, evidence, autonomy
- **ARM builds — Done (#80).** Windows and Linux ARM
- **05 — Done (#97).** The work plan file, and checks before the crew starts (sheet below) *(Before the porting goes on · branch `fix/plan-file`)*
- **06 — Done (#101).** The Push button pushes the branch where it belongs (sheet below) *(Before the porting goes on · branch `fix/push-button`)*
- **07 — Done (#104).** Remove the Review role (sheet below) *(Before the porting goes on · branch `fix/remove-review`)*
- **08 — Done (#110).** An estimate of the time left for the work (sheet below) *(Before the porting goes on · branch `fix/time-left`)*
- **09 — Done (#114).** The native app updates itself (sheet below) *(Before the porting goes on · branch `feat/native-update`)*
- **10 — Done (#118).** Tools chosen per model (sheet below) *(Before the porting goes on · branch `feat/tools-per-model`)*
- **11 — Done (#118).** An alert on the computer when work ends (sheet below) *(Before the porting goes on · branch `feat/pc-alert`)*
- **12 — Done (#118).** Alerts and commands on the phone (sheet below) *(Before the porting goes on · branch `feat/phone`)*
- **13 — Done (#121).** The logo follows the main colour; the work plan file can be kept in git (sheet below) *(Before the porting goes on · branch `fix/logo-plan-option`)*
- **14 — Done (#122).** Review the commit "16 failing test files" (sheet below) *(Before the porting goes on · branch `fix/failing-tests`)*
- **15 — Done (#124).** Each parallel worker in its own copy of the folder (git worktree) (sheet below) *(Before the porting goes on · branch `feat/worktrees`)*
- **16 — Done (#133).** More than one account per company, and plans that expired or are signed out (sheet below) *(Before the porting goes on · branch `feat/accounts`)*
- **17 — Done (#132).** The native app in English and Italian, with the language chosen in Settings (sheet below) *(Before the porting goes on · branch `feat/languages`)*
- **18 — Sheet done (#138).** Planwharf's own MCP tools for workers: `ask`, `progress`, `finish` (checked at once), `decision`, `handoff`; the JSON file stays for programs without MCP. [Sheet](../native/porting/jobs/18-mcp-protocol.md) written from [the design](DESIGN-PIPELINE.md); implementation waits for review *(Protocol and pipeline · branch `feat/mcp-protocol`)*
- **19 — Sheet done (#140).** Acceptance tests and the gate: the engine runs the checks itself, before review and before a work counts as done; a branch cannot change its own checks. [Sheet](../native/porting/jobs/19-gate.md) written from [the design](DESIGN-PIPELINE.md); implementation waits for review *(Protocol and pipeline · branch `feat/gate`)*
- **20 — Sheet done (#142).** Pipeline, part 1: the queue (GitHub issues labelled `planwharf` and a local list, each an option), intake with questions, spec with acceptance tests, job state in files. [Sheet](../native/porting/jobs/20-pipeline-intake.md) written from [the design](DESIGN-PIPELINE.md); implementation waits for review *(Protocol and pipeline · branch `feat/pipeline-intake`)*
- **21 — Sheet done (#144).** Pipeline, part 2: routing by risk and parts touched, build and review in pairs per task with rounds, gate, a pull request per job. [Sheet](../native/porting/jobs/21-pipeline-build.md) written from [the design](DESIGN-PIPELINE.md); implementation waits for review *(Protocol and pipeline · branch `feat/pipeline-build`)*
- **22 — Sheet done (#146).** Pipeline, part 3: several jobs at once in their worktrees within the quota, the pipeline view in the native app (stages, time, quota per job), and the merge option (you merge by default; optionally Planwharf merges low-risk pull requests that pass every check). [Sheet](../native/porting/jobs/22-pipeline-run.md) written from [the design](DESIGN-PIPELINE.md); implementation waits for review *(Protocol and pipeline · branch `feat/pipeline-run`)*
- **23 — Done (#147).** Sheet for the rest of phase 2: `plan.js`, `quota.js`, `models.js`, `sentinel.js`, `invocations`, `notebook-file`, `project-checks`, `project-workspace`. [Sheet](../native/porting/jobs/23-phase2-rest.md); the port is job 24 and waits for review *(2. Modules with no dependencies · branch `port/23-sheet`)*
- **24 — Done (#158).** Port them, as sheet 23 says *(2. · branch `port/24-phase2-rest`)*
- **25 — Done (#172).** Build Planwharf's own MCP tools for workers, as `native/porting/jobs/18-mcp-protocol.md` says (the sheet of job 18) *(Protocol and pipeline · branch `feat/mcp-build`)*
- **26 — Done (#179).** Build the acceptance tests and the gate, as `native/porting/jobs/19-gate.md` says (the sheet of job 19) *(Protocol and pipeline · branch `feat/gate-build`)*
- **27 — Done (#186).** Three chat modes, one click apart: **Talk** (only talk with the lead, to think ideas through), **Plan** (the lead shapes a goal for the crew; you start it) and **Auto** (the crew starts by itself). Sheet below; the switch makes room for a fourth position, Pipeline, added by job 34 *Note:* Auto removed afterwards, Talk and Plan remain *(Native app · branch `feat/chat-modes`)*
- **28 — Done (#193).** **Pull requests**, a panel like Team, Progress and Usage in place of the Check PRs button: the open pull requests with their checks and conflicts, the history of merged and closed ones to analyse, and Fix in the background per pull request. Sheet below *(Native app · branch `feat/pr-panel`)*
- **29 — Done (#196).** **Saving modes**, per project: **Normal** (as today: Planwharf picks the models), **Safe** (no flagship models of the AI companies: only their mid and light models) and **Ultra safe** (light models only), for the lead and the crew. Sheet below *(Native app and engine · branch `feat/saving-modes`)*
- **30 — Done (#200).** **Add to this work**: while the crew works, an addition agreed in the chat becomes one more step of the running work, before Verify, instead of waiting for the next goal. Sheet below *(Native app and engine · branch `feat/add-to-work`)*
- **31 — Done (#202).** **Clearer screens**: Work finished says first what was done, whether it works and what to do now; steps and events in plain words, the technical text in the details; larger, higher-contrast text; Team and Settings with everyday and advanced parts; new screenshots and a README that shows the app right after the diagram. Sheet below *(Native app · branch `feat/clearer-screens`)*
- **32 — Done (#203).** Build pipeline part 1: queue, intake, spec, job state, as `native/porting/jobs/20-pipeline-intake.md` says (the sheet of job 20) *(Protocol and pipeline · branch `feat/pipeline-intake-build`)*
- **33 — Done (#204).** Build pipeline part 2: routing, build and review in pairs, a pull request per job, as `native/porting/jobs/21-pipeline-build.md` says (the sheet of job 21) *(Protocol and pipeline · branch `feat/pipeline-build-build`)*
- **34 — Done (#206).** Build pipeline part 3: several jobs at once, the pipeline view, the merge option, as `native/porting/jobs/22-pipeline-run.md` says (the sheet of job 22); and switching between Chat and Pipeline as [the design](DESIGN-PIPELINE.md#switching-between-the-two) says: the Pipeline position of the switch, Send to the pipeline, Take it to the chat, both running at once. Tests: switch back and forth with work running in each, and after a restart *(Protocol and pipeline · branch `feat/pipeline-run-build`)*
- **35 — Done (#207).** **Sandbox sheet**: how each worker runs isolated on Linux, macOS and Windows (what it can read and write, the network, the commands that need the owner's OK), built on what the AI tools already offer. Sheet only; the build is a job of its own after review. Sheet below *(Safety · branch `docs/sandbox-sheet`)*
- **36 — Done (#208).** **Step outcomes**: for every finished step, keep the model, the kind of work, its size, whether Verify accepted it or had to fix it, the tests, the time and the quota used, as the base for choosing models by results later. Sheet below *(Engine · branch `feat/step-outcomes`)*
- **37 — Done (#209).** Write the sheet: `attempts`, `claims`, `project-export`, `execution-next`, `provider-catalog`, `provider-policy`, `model-routing`, `claude`, `claude-usage`, `repository`, `supervisor`, `activity`, `activity-sessions`, `provider-runtime`, and the modules added after the plan: `time-left`, `plan-status`, `provider-status`, `push-email`, `temp-cleanup`, `account-folders`, `phone-voice`, `phone-activation` (split in two jobs if it is too large) *(3. First level · branch `port/37-sheet`)*
- **38 — Done (#211).** **The pipeline you can see**: each pipeline job drawn as a strip of its stages, the current one lit and said in plain words, review rounds as a loop, the owner's steps marked; and one picture of how the pipeline works. Sheet below *(Native app · branch `feat/pipeline-drawn`)*
- **39 — Done (#212).** **One inbox for decisions**: every decision waiting for the owner, from every project and pipeline job, in one place, with an **Auto** choice that lets the lead decide. Sheet below *(Native app and engine · branch `feat/decisions-inbox`)*
- **40 — Done (#213).** Port them, as sheet 37 says *(3. · branch `port/40-phase3`)*
- **41 — Done (#217).** **Comparison with the JavaScript for jobs 24 and 40**: record the comparison cases the sheets 23 and 37 asked for and the ports left out, fix the C# where it differs, and make CI refuse a port without them. Sheet below *(2 and 3. · branch `port/41-parity`)*
- **42 — Sheet done (#219).** Write the sheet: `runner` (start and stop the AI programs, read their output, close process trees on Windows), `provider-models`, `external-adapters`, `api-agent`, `provider-adapters`, `provider-connections`, `antigravity`, `planUsage`, and the modules added after the plan: `worktrees`, `plan-file`, `pr-check`, `phone`, `phone-ollama`, `phone-handover`, `phone-handover-live`, `phone-activation-check`; the tests use the fake AI programs of job 03. [Sheet](../native/porting/jobs/42-phase4-processes-providers.md); the port is job 43 and waits for review *(4. Processes and providers · branch `port/42-sheet`)*
- **43 — Done (#233).** Port them, as sheet 42 says. The six modules with side effects are compared with the scenario recorder the owner approved (see the decision in the sheet). The owner's test with the real AI programs moved to phase 7: until then the app runs the Node engine, so these C# modules cannot be tried with real programs (owner, 24 November 2026) *(4. · branch `port/43-phase4`)*
- **44 — Sheet done (#236).** Write the sheet: `execution.cjs`, `project-home`, and a proposal for splitting the orchestrator by concern (team and models, job building, the lead's questions, state, order parsing). [Sheet](../native/porting/jobs/44-phase5-execution.md); the port is job 45 and waits for review *(5. Execution · branch `port/44-sheet`)*
- **45 — Done (#241).** Port them, as sheet 44 says. Then **stop**: the owner approves the orchestrator split *(5. · branch `port/45-phase5`)*
- **46 — Sheet done (#244).** Write the sheets for the orchestrator, one per part of the approved split *(6. Orchestrator · branch `port/46-sheets`)*
- **47 — Done (#245).** Port order parsing, command interpretation, intent classification, and order routing as OrchestratorOrderParsing.cs (sheet 46e) *(6. Orchestrator · branch `port/47-order-parsing`)*
- **48 — Done (#246).** Port model roles, policy, routing, saving modes, quota tracking and crew reassignment as OrchestratorTeamModels.cs (sheet 46a) *(6. · branch `port/48-team-models`)*
- **49 — Done (#247).** Port job kinds, slice counts, plan generation, auto task starts, and work plan lines as OrchestratorJobBuilding.cs (sheet 46b) *(6. · branch `port/49-job-building`)*
- **50 — Done (#248).** Port lead questioning, prompt generation, grill questionnaire parsing, lead envelopes, and advisory review as OrchestratorLeadQuestions.cs (sheet 46c) *(6. · branch `port/50-lead-questions`)*
- **51 — Done (#250).** Port orchestrator state (load and save of orchestrator.json, atomic rename, tick transitions, checkpoints, research and multi-project state) as OrchestratorState.cs (sheet 46d) *(6. · branch `port/51-orchestrator-state`)*
- **52 — Done (#251).** Master composition root: wire the five orchestrator parts together *(6. · branch `planwharf/take-job-52-on-a-new-port-52-composition`)*
- **53 — Sheet done (#256).** Write the sheet. List every call the native app makes to `server.cjs` (`PlanwharfApi.cs`, `ServerHost.cs` and any other address it calls) and, for each, the C# engine function that answers it or the `server.cjs` code that still has no C# (settings, projects, accounts, commit and push, models refresh, phone, and so on). Then: one engine interface in the app with two sides, today's Node over HTTP and the C# engine in the same process; a choice in Settings, "Engine: Node (default) / C# (test)"; the same data folder for both, so switching back and forth keeps every project, chat and work; what happens to work that is running when the owner switches; and the owner's test of job 55 written for someone who is not a programmer (what to click, what should happen, what to send back when it does not). If the C# for the `server.cjs` code is large, split job 54 in several jobs in this list. [Sheet](../native/porting/jobs/53-phase7-csharp-option.md). Sheet only *(7. The native app runs the C# engine · branch `port/53-sheet`)*
- **54 — Done (#257, #258, #260).** Build it, as sheet 53 says: the interface, the Node side with no change in behaviour, the C# side, the choice in Settings with Node as the default. The tests run every screen's calls against both sides and compare the answers; CI green on Windows, macOS and Linux *(7. · branch `port/54-csharp-option`)*
- **55 — Done.** **Stop: the owner's test.** The owner installs the release with job 54, chooses "C# (test)" and follows the test of sheet 53 with the real AI programs (Claude, Codex, Grok, Gemini: start, answer, refuse, stop, restart) on Windows; this is the real-program test the phase 4 sheet asked for. Each thing that fails becomes a job in this list, before job 56, and is fixed; then the owner tries again *Note:* fixes #266–#279; the small, medium and large crew tests passed on Windows (9 December 2026) *(7.)*
- **56 — Done (#281).** As soon as the owner's test passes, the C# engine becomes the only engine: the Settings choice goes, and Node and `server.cjs` leave the zip in the same release, with no release that keeps Node as a fallback (owner, 30 November 2026; the way back is the previous release). They are deleted from the repository in phase 8 *(7. · branch `port/56-csharp-default`)*
- **57 — Done (#285).** The Files panel lost the first letter of each path (`git status --porcelain` trimmed), and Commit / Commit and push were only in the closed "Steps and results" fold: the commit box is now also under the Files list *(7. Fixes · branch `fix/porcelain-and-files-commit`)*
- **58 — Done (#284).** Telegram lost the 🔨 Build and 🔍 Verify lines on the C# engine: the phone snapshot carried each sub-task's model only inside `raw` *(7. Fixes · branch `fix/phone-crew-models`)*
- **59 — Done (#286).** The app puts itself in the system app list on every start (Linux `.desktop` entry with icon, Windows Start menu shortcut, program icon); releases build only win-x64, linux-x64 and osx-arm64, without re-running the tests per system; the Electron app, web ZIP, ARM and Intel Mac builds are dropped (owner, 10 December 2026) *(7. Fixes · branch `feat/self-install-and-fewer-builds`)*
- **60 — Done (#291).** **Fix in the background works end to end.** The owner pressed it several times and it never worked. Read the logs of past fix attempts in the attempts folder and find why they failed. Follow the whole C# path (`POST /api/prs/fix` → `Orchestrator.FixPullRequestAsync`): the model starts, works on the pull request's own branch, commits and pushes, and the panel shows the real outcome. A test for each broken point (fake `gh` and `git`), and one whole test: a pull request with a red test ends with a pushed commit on its branch. Then the owner tries it on a pull request with a deliberate failure *Note:* replaced by job 90 (the owner found the idea wrong) *(Fixes · branch `fix/pr-fix-in-background`)*
- **72 — Done (#290).** **Commit works on a new computer with no setup** (owner, 10 December 2026, first commit on Linux: "git commit failed: unknown author identity"). Before a commit, when git has no `user.name` or `user.email`, Planwharf sets the missing ones globally from the GitHub account (`gh api user`: the login and its private noreply address) and says so in one line; without a GitHub sign-in it says to run `gh auth login`, never git's raw message. Still to do in a later job: the same check before the crew starts, and a small name/email form when `gh` is missing *(Fixes · branch `fix/git-identity`)*
- **74 — Done (#295, #298, #299, #300).** **Planwharf splits a goal that is too big, in every project** (owner, 11 December 2026: "if the work is big, Planwharf must split it by itself or say: too big, I suggest..."; job 75's sheet (then numbered 73) touched seven parts of the app for one pull request). After the lead plans a goal, Planwharf judges its size: the parts of the app it touches, the files, the steps. A goal too big for one pull request is split by the lead into parts that each stand alone; the card says one line ("Too big for one pull request: split into 3 parts") and lists them, with **Do it all at once** to undo the split. The parts are kept in the project's plan file (`.planwharf/plan.md`), each with its own branch. The crew builds part 1 (Build, then Verify); when its pull request is merged, Planwharf starts the next part by itself, and says so in the app and on the phone. A small goal works as today. Tests with a fake lead that plans a big goal and a small one, the plan file after a split, the next part starting after a fake merge, and Do it all at once *(Fixes · branch `feat/split-big-goals`)*
- **74a — Done (#295).** Advisory size assessment before approval; save independently deliverable suggestions and stop oversized work for a bounded goal to be selected. [Sheet](../native/porting/jobs/74-split-big-goals.md); [validation](../native/porting/jobs/74a-validation.md) *(Fixes · branch `feat/split-big-goals-assess`)*
- **74b — Done (#298).** Start the first bounded part through Build and Verify. [Validation](../native/porting/jobs/74b-validation.md) *(Fixes · branch `feat/split-big-goals-first-part`)*
- **74c — Done (#299).** Show the split card and owner override. [Validation](../native/porting/jobs/74c-validation.md) *(Fixes · branch `feat/split-big-goals-card`)*
- **74d — Done (#300).** Continue after confirmed merge and announce progress. [Validation](../native/porting/jobs/74d-validation.md) *(Fixes · branch `feat/split-big-goals-continue`)*
- **75 — Done (#303, #305, #308; 75b part 3 #311).** **The project's tools are checked before the crew starts, and "Tests passed" needs tests that ran** (owner, 10 December 2026: job 60 ran on the new Linux PC without the .NET SDK; every model reported `dotnet: command not found`, yet the card said "Tests passed and verification confirmed the goal", and 11 of its new tests fail, #291). (1) Before the crew starts, read what the project needs from its own files (`*.csproj`/`global.json` → `dotnet` of that version, `package.json` → `node`/`npm`, `pyproject.toml`/`requirements.txt` → `python3`, `Cargo.toml` → `cargo`, `go.mod` → `go`) and check each is installed, with the other pre-start checks. A missing one stops the start with one line and the install command for this system (e.g. `sudo apt install -y dotnet-sdk-10.0`), a Copy button and Check again. (2) A step whose report says a test or build command could not run (exit 127, "command not found", "not executed") is not "passed": the card says "Tests did not run" in orange, and the goal is not marked reached. Tests with fake projects and fake tool lookups for each kind *(Fixes · branch `fix/project-tools-build`)*
- **75a — Done (#303).** Check project tools before any work starts: deterministically discover `*.csproj`/`global.json`, `package.json`, `pyproject.toml`/`requirements.txt`, `Cargo.toml`, and `go.mod`; run bounded version probes through injected seams; share the launch guard across start, chat, approval, resume, and PR-fix routes, excluding research; show missing or unknown prerequisites with OS install guidance, **Copy**, and **Check again**. Built: `ProjectPrerequisites` combines discovery and probing per project root; one guard in `Orchestrator` (start, approval, resume, chat orders, autonomous start and approval, split-part approval, `FixPullRequestAsync` on the pull request's worktree, and `Execution` before `SpawnWorker`) refuses missing or unknown tools with zero worker launches and keeps the proposal and its approval; `POST /api/orchestrator/prerequisites/check` (**Check again**) only checks; the native card shows the install command with **Copy**. [Sheet](../native/porting/jobs/75-project-tools-check.md) *(Fixes · branch `fix/project-tools-prereqs`)*
- **75b — Done (#305, #308, #311).** Make build/test outcomes truthful: derive effective outcomes from `ActivityEvidence`, `Execution`, `WorkerResult`, `StructuredFinal`, `StepOutcomes`, and `AcceptanceGate`; treat provider streams without recorded execution as reported, not observed; block `GOAL_REACHED`, `Autonomy.CleanFinish`, and lead `done` when required checks are unmet; show **Tests did not run** in `Palette.Warn` orange instead of a fallback **Tests passed** across `ProjectView`, `MainWindow`, `WorkDetails`, `ChatViews`, and `WorkAlerts`. [Sheet](../native/porting/jobs/75-project-tools-check.md) *Note:* split into 3 parts by Planwharf. *(Fixes · branch `fix/project-tools-truthful-checks`)*
- **76 — Done (#312).** `CSharpEngineConnectionTests.Concurrent_accounts_add_with_models_json_and_orchestrator_snapshot_preserves_every_account` failed once on Linux CI with "Planwharf is already using this data" from `DisposeAsync`: dispose fails closed ("uncertain") and, through `await using`, hides the test's first error. Find the first error and fix the race; never hide an error under dispose. [Sheet](../native/porting/jobs/76-concurrent-accounts-dispose.md); [verification](engineering/job76-verification.md) *Note:* verified *(Fixes · branch `fix/concurrent-accounts-dispose`)*
- **77 — Done (#315).** **Telegram setup that works first time.** Three numbered steps: paste the bot token, turn Telegram on, send the code to the bot. One **Save and check connection** button saves the token and switch together. A status under the steps reports a wrong token, Telegram Conflict, or no message yet, in English and Italian; background status refresh preserves unsaved input. Automated tests for each message and a sample-data [Phone screenshot](images/phone-settings.png). Local replies are job 77a; section style, handovers and display names are separate later rows below *Note:* [validation](engineering/job77-telegram-setup.md), owner checks pending *(Fixes · branch `fix/settings-and-phone-steps`)*
- **77a — Done (#314).** Remove native Phone local-model replies, controls and probe. Telegram questions use the project's exact crew lead with bounded reply transports; keep commands, pairing and old data. [Sheet](../native/porting/jobs/77a-phone-no-ollama.md); [validation](engineering/job77a-validation.md) *(Fixes · branch `fix/settings-and-phone-no-ollama`)*
- **77b — Done (#326).** Apply job 78a's shared section card to the Phone block of Settings, with before and after screenshots. No feature changes. [Sheet](../native/porting/jobs/77b-phone-section-style.md) *(Fixes · branch `fix/phone-section-style`)*
- **77c — Done (#319).** **Distinguish a step handover from a model switch.** Put the sub-task id in `RunningStep`: a different step gets a handover alert in English and Italian; "switched" means the same step changed model, and "restarted" means the same step restarted. With parallel Build steps, the first one ending must not read as a model change. Test each transition and the parallel case *(Fixes · branch `fix/phone-step-handovers`)*
- **77d — Done (#319).** **Telegram uses Team's display names.** Find why `CrewOfProject` does not match `assignedModelId` with the snapshot's models and shows ids such as `gpt-6.1-sol` or `luna` instead of names such as `GPT-6.1 Sol Business`. Show the same names as Team, with tests *(Fixes · branch `fix/phone-model-display-names`)*
- **78a — Done (#324).** **The shared section card.** One card in `Look.Section`: title, an optional one-line explanation, padding 16, inner spacing 8, a 16px gap and a 1px line, in the new look's colours. Team, Progress, Usage, Files and the Pull requests "Last 30 days" block already use `Look.Section`, so they pick it up. No feature changes. Before and after screenshot tests of each of those panels. [Sheet](../native/porting/jobs/78-look-sections.md) *(New look · branch `feat/look-sections`)*
- **78b — Done (#327).** **Settings sections use the card** from 78a. Phone stays job 77b. Before and after screenshot of Settings. No feature changes *(New look · branch `feat/look-sections-settings`)*
- **78c — Done (#331).** **Decisions groups use the card** from 78a: the open group and the answered group. Each decision stays its own card inside the group. Before and after screenshot. No feature changes *(New look · branch `feat/look-sections-decisions`)*
- **78 — Done (#324, #327, #331, #339) (78a to 78d).** **Clear sections everywhere** (owner, 10 December 2026: "you can't tell where each section starts and ends", across the whole app, not only Settings). One section style in `Look.cs`: a card with its title, an optional one-line explanation, the same padding and spacing, and a clear gap or line between sections, in the new look's colours ([the new look](design/new-look/NEW-LOOK.md)). Use it in every side panel (Team, Progress, Usage, Files, Decisions, Pull requests, Settings) and in the chat's cards, so they all look the same. No feature changes. Screenshot tests of each panel, before and after, in the pull request *Note:* [Sheet](../native/porting/jobs/78-look-sections.md). 78a is on this branch *(New look · branch `feat/look-sections`)*
- **78d — Done (#339).** **The chat's cards use the same section style** (welcome, start, the work card, a decision in the thread): title, optional one-line explanation, the same padding and gap. Before and after screenshots. No feature changes [Validation](../native/porting/jobs/78d-validation.md). *(New look · branch `feat/look-sections-chat`)*
- **79 — Done (#341).** **Logs you can copy** (owner, 16 December 2026: moved up so a doubt about a work can be settled with the logs, not screenshots): a Logs view that shows what Planwharf did in the last 10 minutes, 30 minutes or 1 hour (engine, workers and lead, with times, including each check a worker ran, its command and its exit code, so "Tests did not run" can be explained), and a **Copy** button that copies the chosen part so the owner can paste it to whoever is helping. Nothing secret in it: tokens and keys are masked. Tests for each time range, the masking and the Copy button; 1920x1080 screenshots in `docs/images/job79/`. [Sheet](../native/porting/jobs/79-logs-view.md); [independent review](../native/porting/jobs/79-independent-review.md); [validation](../native/porting/jobs/79-validation.md) *Note:* merged as #341; Windows/macOS CI, Native AOT publish, and manual desktop check were not run in the earlier local validation *(Fixes · branch `feat/logs-view`)*
- **80a — Done (#353, #402, #403).** **Lead composer and recorded collapsible crew activity** (part 1 of job 80): changed the composer to `"Write to the lead…"` / `"Scrivi al lead…"` and displays recorded crew activity as compact, indented, collapsible groups between lead messages, with historically linked speaker names, provider colours, localized counts, and a neutral fallback when attribution is missing. [Sheet](../native/porting/jobs/80-look-chat.md); [validation](../native/porting/jobs/80a-validation.md); [Part 2 gate](engineering/job80a-main-delta-gate.md); [final verifier](engineering/job80a-configured-verifier.md); synthetic screenshots in `docs/images/job80a/`. *Note:* the independent verdict (`attempt-314` gate and `attempt-321` final verifier) recorded an unqualified pass specifically on the isolated `f83b72e` six-file overlay; separately, #353 (`c1a413e`) merged the original implementation, #402 (`ce231a6`) merged the six-file chat corrections and tests, and #403 (`0c8db2d`) merged the independent verification reports, each passing its GitHub checks *(New look · part 1 · branches `planwharf/prepare-job-80-s-specification-from-the-part-1`, `fix/job80a-chat-crew-actors`, `planwharf/run-the-configured-independent-final-ver`)*
- **80b — Done (#410, #412).** **Inline decision controls** (part 2 of job 80): orange inline decision boxes backed by recorded choices, with fallback Yes/No and suggestion acceptance, custom answers, and delegation to the lead. [Sheet](../native/porting/jobs/80-look-chat.md); [validation](../native/porting/jobs/80b-validation.md); synthetic screenshots in `docs/images/job80b/`. Part 1 merged as PR #410 (`fd46c46`), and Part 2 as PR #412 (`f0d2020`); PR #414 (`9f11dbf`, `25a1170`) followed up on `ChatDecisionTests.cs`. The branch at `8a84fa6` remains untouched. *(New look · part 2)*
- **80c — Done (#425, merge `fa42f37`).** **Read-only goal sidebar** (part 3 of job 80): shows the goal, condition outcomes, assigned team roles and provider dots, and current progress. [Sheet](../native/porting/jobs/80-look-chat.md); [80c validation](../native/porting/jobs/80c-validation.md); synthetic EN/IT captures at 1920×1080 and 900×1080 in [docs/images/job80c/](images/job80c/). The merged sidebar implementation is distinct from 80c.3, which records screenshots and validation evidence only. 80d Talk/Factory navigation and explicit start remains next; the full Factory assembly line remains job 82. *(New look · part 3)*
- **81 — Done (#371, #372, #373, #375).** **Models on the owner's computer, with no quota** (owner, 20 to 22 December 2026): the models served by Magnitude, not Ollama as first planned, are a "Local" company in Team with no quota bars, for every role, with an on/off button. Only one local step runs at a time. They start with light parts, and Planwharf learns from the results how hard the next ones can be. Not done: the comparison with a company worker on the same step, which is part of job 92
- **87 — Dropped.** macOS app bundle: there is no macOS version (owner, 21 December 2026, #365)

</details>


Every phase ends with the review done, CI green on Windows, macOS and Linux, and the comparison showing
no difference for its modules. Until phase 7 Planwharf keeps running on the Node engine.

Rules for every job:

- A new branch from the refreshed `origin/main`; never commit or push to `main` (a push to `main`
  makes a release).
- Do not change modules already ported to C# (`model-policy`, `model-roles`, `provider-accounts`,
  `structured-final`, `activity-events`, `skills`, `worker-result`, `browser-settings`,
  `atomic-rename`, `provider-refusal`, `provider-diagnostics`, `briefing`, `project-history`,
  `activity-evidence`, `autonomy`) unless the job says so; if one must change, record its comparison
  cases again and change the C# in the same branch (porting rule 12).
- The web app and Electron get no new features (they are being retired). A change there is allowed
  only where the job says so, to keep them working.
- A sheet's own test checks the sheet only. It never requires the plan to say "Done, waiting for review", a
  `#?` in the progress page, the branch to be on top of the latest `main`, or the absence of files that a later job adds: those are true only on the
  sheet's branch, and the test then fails on every later pull request.
- Tests that do not depend on the computer (porting rule 11), and the full engine CI green:
  `node scripts/engineering/ci.cjs`.
- English in code, comments, tests and commit messages.
- A test that checks a document (this plan, a sheet, the progress page) is a JavaScript test in `engine/`,
  not a native app test: a change that touches only documents then runs the quick offline check and does
  not start the builds on Windows, macOS and Linux.
- A new engine module gets its phase in [native/porting/PLAN.md](../native/porting/PLAN.md) in the same branch,
  so the port does not leave it behind.
- Update [BUILT-WITH-PLANWHARF.md](BUILT-WITH-PLANWHARF.md) in the same branch: the job's entry (pull
  request number left as `#?`), and the progress numbers when modules are ported.

---

## Job 05. The work plan file, and checks before the crew starts

**Why.** The crew must not depend on a model remembering the plan. Three things went wrong:
a worker created its branch from the job 04 branch although the plan said `origin/main`; after a work
finished, the chat offered the same goal again with "Let the crew do it" turned on; and nothing stopped
the crew from starting in a folder with uncommitted changes of another job.

**What to build** (engine first, then the native app; the web app only as noted):

1. **The plan file.** When work starts (`startAutoTask` and `approve` in `engine/orchestrator.js`),
   the engine writes `.planwharf/plan.md` in the project folder. It is kept out of git without
   touching the project's `.gitignore`: add `/.planwharf/` to `.git/info/exclude` when it is not
   there. The file says, in this order:
   - the goal (the text the user approved);
   - the base: the remote default branch and its commit at start (for example `origin/main 8f4029e`);
   - the work branch (see point 2);
   - the steps, one per line with a check box: `- [ ] Build (Grok 4.7 Business)`;
   - the rules: no push or merge, files outside the goal are not touched;
   - a "Done" section, empty at start.
   One file per project; a new goal replaces the old file, and the old one is kept as
   `.planwharf/done/<date>-<short goal>.md`.
2. **The engine creates the branch, not the worker.** Before the first step: `git fetch`, then
   `git switch -c <branch> origin/<default>`. The branch name comes from the lead's plan when it names
   one (for example `port/04-briefing-refusals-autonomy`), else `planwharf/<short-goal>`. When the
   branch already exists (a work resumed), switch to it and check that it contains the base commit.
3. **Checks before the crew starts.** Do not start, and say why in the chat in one sentence with what
   to do, when:
   - the folder has uncommitted changes ("Commit or stash the changes in the folder first: …, then
     press Let the crew do it again.");
   - the remote cannot be read (offline): start anyway on the current commit, and say so in the plan
     file and in the chat;
   - the folder is not a git repository: no branch, no check, as today.
4. **The file follows the work.** When a step ends verified, the engine ticks its box and adds the
   commit (or "not committed"). When the work ends, the "Done" section gets the summary, the branch,
   and whether it was pushed.
5. **The lead reads the file.** Every question to the lead in that project includes the plan file
   (in the briefing, `engine/briefing.cjs` is ported: add it in `orchestrator.js` where the briefing is
   built, not in `briefing.cjs`). The lead's instructions say: read the plan file; never suggest again a
   goal that is in "Done"; after a stop, continue from the first step not ticked.
6. **No finished goal offered again.** In the native app (`TeamViews.GoalReady`, `MainWindow.Chat.cs`)
   and, as a fix, in the web app (`chat-ui.js`, the "Nothing has started yet" card): a "Suggested next
   goal" from a lead reply older than the start of the last work is not offered.
7. **Show it.** The native app's Progress panel gets a "Work plan" line that opens the file.

**Tests.** A new `engine/plan-file.test.cjs` with a real temporary git repository and a bare remote:
the file is written with base, branch and steps; `.git/info/exclude` gets the line once; the branch is
created from `origin/main` even when the folder was on another branch; a dirty folder blocks the start
with the message; an existing branch is reused; a step done ticks its box; a finished goal goes to
"Done" and to `done/`. Native: a test for point 6.

---

## Job 06. The Push button pushes the branch where it belongs

**Why.** The crew's branch was created from `origin/main` and kept it as its upstream, so the Push
button failed: "The upstream branch of your current branch does not match the name of your current
branch". Git then suggests `git push origin HEAD:main`, which would push to `main` and make a release.

**What to build.** In `server.cjs`, route `/api/repository/commit` with `push`:

1. Push the current branch to a branch of the same name: `git push -u origin HEAD`, which also fixes
   the upstream for later pushes.
2. Never push the remote default branch from the button: when the current branch is `main` (or the
   default branch), refuse with "This is main: Planwharf does not push it. Push it yourself if you
   mean to." The native app shows the message as it shows a push error today.
3. Never show git's own advice in the error (it suggests `HEAD:main`): show the first line of git's
   error and "Push failed. The commit is saved; nothing was sent."

**Tests.** In `engine/commit-push.test.cjs`, with a bare remote: a branch whose upstream is
`origin/main` is pushed to its own name and gets that upstream; on `main` the push is refused and the
remote's `main` is unchanged.

---

## Job 07. Remove the Review role

**Why.** Review never runs in normal work (only when a chat message is classified as an audit), and
the Team panel shows it as if it did. The owner decided to remove it.

**What to build:**

1. `server.cjs`: a chat message always makes an implementation task (remove the audit
   classification). The proposal route keeps accepting `audit`, for work saved before.
2. Native app: remove the Review chip of each model, Review from "All / None", and "Review is
   optional" from the Team text; a model counts as benched when it has none of lead, Build and Verify
   (`TeamView.cs`, `MainWindow.Team.cs`); `ModelsFor` and `ToolsNeedingOk` no longer look at Review.
   Old work with an AUDIT step still shows "Review".
3. Web app, to keep it consistent (allowed: it removes a control that does nothing): the same
   removals in `chat-ui.js`.
4. Do not change `engine/model-roles.cjs` (ported): the role stays in the engine, unused; it goes when
   the orchestrator is ported.

**Tests.** Native `TeamViewTests`: a model with only `reviewer` is on the bench, no Review chip; engine:
a chat message with "review" makes an implementation task.

---

---

## Job 08. An estimate of the time left

**Why.** The owner wants to know, while the crew works, about how long is left before the work ends,
to decide whether to wait, stop for the night, or move models.

**What to build:**

1. **Remember how long steps take.** When a step ends (`collect` in `engine/execution.cjs`), the engine
   appends one line to `step-times.jsonl` in its data folder: role (Build, Verify), model id, size or
   weight of the part when known, number of files changed, minutes from start to end, and whether it
   ended done or failed. Keep the last 500 lines. No prompt, path or project name in it.
2. **Estimate.** A new `engine/time-left.cjs`, data only (it will be ported, so no files or clock inside:
   the caller passes the history, the steps and the current time):
   - a step waiting: the median of the past steps of the same role and model, else of the same role,
     else 20 minutes for Build and 10 for Verify;
   - a step working: that median minus the minutes already spent, never under 2 minutes; past the
     median, "longer than usual";
   - steps that run at the same time count once (the longest); steps in sequence add up;
   - the result: minutes left, the expected end time, and how sure it is ("rough" with fewer than 5 past
     steps of that role, else "based on N past steps").
3. **Show it.** The engine adds `timeLeft` to the work in the snapshot. The native app shows it in the
   chat under "The crew is working" and in Progress: "About 25 minutes left (ends around 17:40) ·
   rough". Hidden when no step is running or waiting. The web app does not get it (frozen).
4. Do not change modules already ported to C#.

**Tests.** `engine/time-left.test.cjs`: no history (defaults), history of the same model, a working step
past its median, parallel steps counted once, sequence added. The history file: a line per step, cut at
500 lines. Native: the line shown and hidden.

---

## Job 09. The native app updates itself

**Why.** Today "Update available" opens the releases page and the owner downloads the zip by hand.

**Start from** `docs/drafts/NativeUpdater.cs`, a draft that is not built yet: it finds the latest
release, downloads `Planwharf-native-<rid>-<tag>.zip`, checks its SHA-256 against the digest GitHub
publishes, unpacks it next to the installed folder in `.planwharf-update-<tag>`, and starts the new
copy with `--finish-update <installed folder> <pid>`; the new copy waits for the old one to close,
copies itself over the installed folder, starts it again and removes the staging folders.

**What to build:**

1. Move the draft to `native/Planwharf.Native/Core/NativeUpdater.cs` and make it build with no warning.
2. `Program.cs`: handle `--finish-update` before the window opens.
3. Settings → Updates: "Update now" when a newer release exists, with progress and a clear error that
   leaves the installed app as it was (bad digest, no write access, offline).
4. Before quitting for the update, the engine saves a checkpoint of running work (the same as Stop the
   crew); after the restart the owner presses Resume. Refuse the update while a step is running
   unless the owner confirms.
5. Projects and settings are in another folder and are never touched.

**Tests.** Native tests with a local fake release (a zip and its digest served from a temporary folder):
digest wrong → nothing changes; finish step copies over a folder with spaces and non-ASCII names;
staging folders are cleaned. Runs on Windows, macOS and Linux (rule 11).

---

## Job 10. Tools chosen per model

**Why.** The tools (MCP, Browser, Hooks, Memory) are set per project for every model at once. The owner
wants them per model: for example Browser for one model only.

**What to build:**

1. The engine keeps, per project, the tools of each model: `store.projectTools[projectId]` becomes
   `{ default: {mcp, browser, hooks, memory}, models: { <modelId>: {...} } }`. A saved project of the old
   shape reads as `default` and is saved again in the new shape.
2. A worker or the lead gets the tools of its own model, else the project default (where the tools
   reach the launch today: `engine/claude.cjs`, `engine/provider-runtime.cjs`, `engine/runner.cjs`).
3. `POST /api/projects/tools` accepts an optional `modelId`.
4. Native Team panel: each model card gets a "Tools" fold with the four boxes and "Same as the project".
   The web app does not get it (frozen); it keeps working with the default.

**Tests.** Engine: old shape migrated; a model with its own tools launches with them, another with the
default; the lead gets its own. Native: the fold reads and saves.

---

## Job 11. An alert on the computer when work ends

**What to build** (native app only): when a work ends (done, failed, or stopped waiting for the owner),
a system notification ("Planwharf: <goal> is done" / "needs you"), the taskbar icon flashes until the
window is opened, and a short sound. Settings → Look gets "Alerts: notification, flash, sound", each on
or off, all on by default. Windows, macOS and Linux, with what each system offers; no NuGet package if
the base library or Avalonia covers it.

**Tests.** The decision of when to alert (done, failed, needs you; not on every step) as a pure function
with tests; the system calls stay thin.

---

## Job 12. Alerts and commands on the phone

**What to build:** two channels, each optional, set in Settings → Phone:

1. **ntfy** (no account): the owner picks a private topic name; Planwharf posts to `https://ntfy.sh/<topic>`
   when work ends, fails, or needs the owner. The owner installs the ntfy app and subscribes.
2. **Telegram bot**: the owner creates a bot with BotFather and pastes its token; Planwharf keeps it in
   the system's secure store when there is one, else in a file readable only by the user, never in the
   project. Planwharf answers only the chat that sends the start code shown in Settings. Messages: the
   same alerts, plus the estimate of job 08. Commands: `/status` (each project: working, steps, time
   left), `/stop <project>` (Stop the crew, after "yes"), `/resume <project>`.
3. The engine runs the channels (they must work with the window closed but Planwharf running).
   Never send prompts, code, file names or paths: only project name, goal title, status and times.

**Tests.** Engine tests with a fake HTTP server for ntfy and Telegram: what is sent, nothing private in
it, a message from another chat is ignored, `/stop` asks for "yes".

---

## Job 13. The logo follows the main colour; the plan file can be kept in git

1. The native logo (the compass, `Look.cs`) takes the main colour chosen in Settings → Look instead of
   staying green. Test: the logo's colour after changing the main colour.
2. Settings gets "Keep the work plan in git" (off by default). When on, the engine of job 05 does not
   add `/.planwharf/` to `.git/info/exclude` and removes the line it added; the plan file is committed
   with the work. Test in `engine/plan-file.test.cjs`.

   Planwharf marks new exclusion rules so that it can remove only its own. Older unmarked rules and
   project or global ignores remain untouched; if one still ignores the plan, the user must adjust it
   before git can include the plan. Turning the option off does not untrack an already tracked file.

---

## Job 14. Review the commit "16 failing test files"

The commit `02a4c80` on `fix/failing-tests-review` fixes engine tests that failed on the owner's Windows
computer, but it changes `server.cjs`, Electron and engine files together.

1. Run `node --test` on refreshed `origin/main` and list what fails, with the reason.
2. Take from `02a4c80` only what fixes a failure that still happens, one fix per commit, with the
   reason in the message. A change to the program (not to a test) needs its reason written in the
   pull request. Electron: only if a test of it fails.
3. Do not take the rest. Full engine CI green.

---

## Job 15. Each parallel worker in its own copy of the folder

**Why.** Parallel parts share one project folder today and are kept apart only by the files each part
may change: a worker that steps outside its files overwrites another's work. With a git worktree per
part, each worker has its own folder and branch, and the parts are joined at the end.

**What to build:**

1. When a work has two or more parts that run at the same time, the engine creates one worktree per part
   from the work branch (job 05): branch `<work branch>--part-<n>`, folder outside the project folder,
   in Planwharf's data folder (`worktrees/<project>/<part>`), so the project folder is not cluttered.
   A work with one part, and every Verify step, runs in the project folder as today.
2. The worker of a part runs in its worktree; its scope check (`scopeCheck` in `engine/execution.cjs`)
   still applies there.
3. When the parts are done, the engine merges each part branch into the work branch, in order, with
   `git merge --no-ff`. On a conflict it stops the merge (`git merge --abort`), and the integration part
   (or a new one when there is none) gets the conflict to resolve: which branches, which files.
4. The worktrees and part branches are removed when the work is complete; kept when it fails, so the
   owner can look, and removed by "Drop this work". On start, worktrees of works that no longer exist
   are cleaned (`git worktree prune`).
5. A folder that is not a git repository runs as today, all parts in the one folder.

**Tests.** `engine/worktrees.test.cjs` with a real repository: two parts get two worktrees on their own
branches; their commits are merged into the work branch; a conflict is handed to the integration part
and leaves the work branch clean; worktrees are removed at the end and kept on failure; a non-git
folder runs as today. Paths with spaces and non-ASCII names (Windows).

---

## Job 16. More than one account per company, and plans that expired

**Why.** The owner may have two subscriptions of one company (two Claude accounts) and wants the second
used before switching company. And a plan can expire while its program stays installed and signed in:
today its models stay in the list and a worker fails later with an unclear error.

**What to build:**

1. **Plan status.** For each account, the engine keeps a status: active, expired, or not signed in. It is
   read with the quota (`engine/claude-usage.cjs`, `engine/planUsage.js`, the Antigravity usage) and from
   a refusal that says the subscription or plan is not active. Each program says it differently: handle
   each one on its own, from real messages recorded in `native/porting/fakes/` (job 03), and keep
   "unknown" when a program does not say.
2. **Models of an expired or signed-out account** are never assigned and are hidden in the Team panel,
   with one line at the bottom: "4 models hidden: Claude plan expired. Renew it or sign in again, then
   look for models again." Looking for models again reads the status again.
3. **Several accounts of one company**, where the program allows a separate settings folder
   (Claude Code: `CLAUDE_CONFIG_DIR`; Codex: `CODEX_HOME`). Settings → AI tools → "Add another account":
   Planwharf makes the folder and shows the exact sign-in command to run with it. Each account has its own
   quota, limit (the company limit of #103 applies to each account) and status. Where the program has a
   single account, the button is not shown.
4. **Switching:** when an account is under its limit, a step moves first to the same model on another
   account of the same company with room, then to another company, as the quota switch does today.
5. No credential, token or email is read or stored: only the settings folder path and what the usage
   call returns (porting rule, `engine/provider-accounts.cjs` keeps this rule).

**Tests.** Plan status from recorded expired, signed-out and active answers of each program; hidden models
and the line; two Claude accounts with their own quota and a switch to the second before another company;
nothing private stored.

---

## Job 17. The native app in English and Italian

**Why.** The app is in English. The owner wants an Italian version too, chosen in Settings; English stays
the default.

**What to build** (native app only; the web app and Electron are frozen):

1. **One place for the words.** `native/Planwharf.Native/Strings.cs`: every text the native app shows
   (buttons, titles, hints, explanations, tooltips, dialogs, errors written by the app) gets a key, with
   its English and its Italian text, in two dictionaries. No reflection and no NuGet package (Native
   AOT): plain C# dictionaries, and a `T("key")` lookup, with placeholders like `{0}` for numbers and
   names. Every text written in the app's code today moves there; the English text stays exactly as it is.
2. **The Italian text.** Natural Italian, short as the English, with the same capital letters, the
   product names unchanged (Planwharf, Lead, Build, Verify, Team, Push and the names of the AI programs and
   models stay as they are, since the engine and the docs use them).
3. **Settings → Look → Language:** English, Italiano. Saved in `native-window.json` with the theme and the
   colours (`Prefs.cs`); the window is built again at once, as for the theme. English when nothing is saved.
4. **Dates and times** follow the chosen language (days and months in Italian).
5. **Texts that come from the engine** (statuses, reasons, the lead's and the crew's answers) stay as the
   engine writes them in this job. List in the pull request the engine sentences the owner sees most, for
   a later job.
6. Local chat commands already understand Italian ("apri team", "mostra impostazioni"): keep them, in
   both languages.

**Tests.** The two dictionaries have the same keys and the same placeholders; no key is empty; the
window draws in Italian (a headless picture like the existing ones) with no text cut off; the language is
saved and read again; a test that fails when the app's code shows a literal English sentence instead of a
key (a scan of the UI files for text given straight to `Text =`, `Content =`, tooltips and dialogs).

## Job 27. Three chat modes, one click apart

**Why.** The chat does three different things today, and switching between them takes a trip to
Settings or a typed order: thinking an idea through with the lead, shaping a goal for the crew, and
letting the crew go on by itself. The owner wants to pick one with one click, in the chat.

**What.**

1. Above the chat box, a three-way switch, per project, saved, with a one-line hint under it:
   - **Talk:** only a conversation with the lead, to think ideas through. The lead does not suggest goals
     for the crew, and no "Use as the goal" or "Let the crew do it" is offered. Nothing starts.
   - **Plan** (the default, today's behaviour): the lead shapes a goal for the crew; you press **Let the
     crew do it**.
   - **Auto:** the crew starts the goal by itself, and goes on with the next one within the limits of
     [project autonomy](PROJECT-AUTONOMY.md). It is today's automatic mode with the project's autonomy on,
     in one click; it lasts the session, as autonomy does now.
2. Switching never stops running work. Leave room for a fourth position, **Pipeline**, that job 34 adds
   ([switching between the two](DESIGN-PIPELINE.md#switching-between-the-two)); until then it is not shown. Moving to **Talk** or **Plan** while the crew works ends Auto
   after the current goal; **Stop the crew** stays the way to stop at once.
3. The chat orders still work (`mode auto`, `mode manual`), and `mode talk` / `modalità chat` and
   `mode plan` select the other two; the lead's answer and the switch always agree.
4. The phone bot's `/status` says the mode of each project.
5. English and Italian for every new text (the presentation-literal guard of job 17 must pass); the user
   guide and [the chat view](CHAT-VIEW.md) describe the three modes.

**Tests.** Engine: in Talk the lead's prompt forbids goal suggestions and an answer that still carries one
creates no proposal; Plan behaves as today; Auto approves and starts a proposal by itself and stops at the
autonomy limits; the mode is saved per project and read again after a restart (Auto returns as Plan, since
autonomy lasts one session); switching during running work does not stop it. Native: the switch shows the
saved mode, and each click calls the engine once.

## Job 28. The Pull requests panel

**Why.** Check PRs is a button that answers once in a dialog. The owner wants the project's pull requests
where the other panels are, with their history, to see how the work went and what keeps failing.

**What.**

1. **Pull requests** in the top bar, next to Team, Progress, Usage, Files and Settings, opens a side
   panel; it replaces the Check PRs button.
2. **Open:** each open pull request with its number, title, branch, when it was opened and last updated,
   its checks (each one green, red or running, by name), whether it has conflicts, and **Open on GitHub**.
   A pull request with conflicts or red checks has **Fix in the background** (as Check PRs does now, one
   pull request at a time) and shows the fix while it runs, then its result.
3. **History:** the merged and closed pull requests of the project, newest first, 30 at a time with
   **Show more**: number, title, merged or closed, when, how long from opened to merged, and whether
   Planwharf fixed it in the background.
4. **What Planwharf knows of its own:** for a pull request opened by the Push button, the work behind it
   (its goal, its time, the lead and the models of its steps), from the work record. The engine keeps the
   pull request number on the work when it opens it.
5. **To analyse:** at the top, for the last 30 days: pull requests merged, the median time to merge, how
   many needed a fix, and the checks that failed most often.
6. **Filters:** open, merged, closed; opened by Planwharf or by others.
7. Everything comes from `gh` (no token kept by Planwharf); without `gh` the panel says what to install,
   and the rest of the app works as before. English and Italian for every text.

**Tests.** Engine: the list and the history read from a fake `gh` (opened, merged, closed, with and without
checks), paging, the numbers of the summary, the link from a pull request to its work, no `gh`. Native: the
panel draws the three states, the fix shows while it runs, and the filters change the list.

## Job 29. Saving modes: Normal, Safe, Ultra safe

**Status.** Done (#196).

**Why.** The owner wants to spend fewer tokens and less quota when the work allows it, with one choice,
instead of changing the roles of every model in Team.

**What.**

1. A choice per project, saved, in Team at the top (and in the chat orders `mode normal`, `mode safe`,
   `mode ultra safe`, `modalità sicura`, `modalità ultra sicura`):
   - **Normal** (the default, today's behaviour): Planwharf picks the models as it does now (light parts
     to light models, a strong model for Verify, the lead by ranking).
   - **Safe:** no **flagship** model of any company, for the lead and the crew: only mid and light models.
   - **Ultra safe:** only light models, for the lead and the crew.
2. The class of a model is its place in its company's line-up, the same one Planwharf already uses to rank
   the leads (`leadTier` in `engine/orchestrator.js`):
   - **Flagship (high):** each company's top model, for example Claude Fable and Opus, GPT-6 Astra, Grok 4.7,
     Gemini Pro; a model Team weighs premium.
   - **Mid:** Claude Sonnet, GPT-6.1 Sol and Terra, the companies' default models.
   - **Light (low):** Claude Haiku, Gemini Flash, GPT mini, nano or Luna, the light ones.
   The effort of a run ("(High)", "medium", "low" in a variant's name) does not change the class: Gemini 3.8
   Flash (High) is a light model. A weight the owner sets in Team takes precedence.
3. The mode limits every choice: the proposal, the lead's split and crew choice, every switch and
   replacement (quota, refusal, no result), the lead hand-over and the background fix of a pull request.
   The quota limits still hold inside it.
4. Nobody allowed: the step does not start (or the work stops with a checkpoint), and the chat says which
   models the mode leaves out and which are under their limit, as for the quota limits. The lead, with no
   model allowed, keeps the best one of the lowest class available and says so, so the chat never goes
   silent.
5. Verify in Safe uses a default model; in Ultra safe a light one verifies (the "strong model for Verify"
   rule gives way to the mode, and the chat says so once).
6. The mode shows next to the project name, in the Crew at work card, and in the phone messages and
   `/status`. Changing it never stops running work: it applies from the next step.
7. English and Italian for every new text; the user guide describes the three modes.

**Tests.** Engine: in each mode the proposal, the split, a quota switch, a refusal replacement and the lead
hand-over pick only allowed classes; flagship, mid and light are classed as `leadTier` ranks them, an effort variant keeps its model's class, and a weight set in Team wins; nobody
allowed stops the work with the reasons; the mode is saved per project and read again after a restart;
changing it during running work does not stop it. Native: the choice shows the saved mode and each click
calls the engine once.

## Job 30. Add to the running work

**Why.** While the crew works, the owner can talk with the lead, but an addition only becomes a "Suggested
next goal" that waits until the work ends: the crew at work never gets it. The owner wants to add it to the
running work.

**What.**

1. While a work runs (not in Talk), the lead's answer about something to add ends with one line that
   starts exactly with "Addition to this work:" and the addition in one or two sentences, instead of a
   suggested next goal. Under that answer the chat shows **Add to this work** (and the phone does not
   start anything by itself).
2. **Add to this work** appends one Build step to the running work, before Verify, with the addition as
   its detail and the files it may change when the lead names them. It follows every rule of the other
   steps: the project's team and roles, the quota limits and the saving mode (job 29), the lead's choice
   of model. It starts as soon as a model is free; a step already running on the same files goes first.
3. Verify checks the whole work, the addition included. If Verify already started, it is run again after
   the new step, on the same branch.
4. The work plan (`.planwharf/plan.md`), the Crew at work card, the time left and the phone messages show
   the new step; the chat says "Added to this work: …" with the model.
5. A stopped work takes the addition too and resumes from its checkpoint with the new step; a finished
   work does not (the addition is a new goal, as today).
6. English and Italian for every new text; the user guide says how to add to a running work.

**Tests.** Engine: an addition during running work adds one step before Verify and starts it on an allowed
model; Verify already running runs again after it; two steps on the same files run one after the other; a
stopped work resumes with the addition; a finished work turns it into a new goal; Talk never offers it.
Native: the button shows only under an addition while work runs, and one click calls the engine once.

## Job 31. Clearer screens

**Status.** Done (#202).

**Why.** The look of Planwharf works (the dark theme, the mint green, the panels, the Crew at work card); the
way it speaks does not always: some screens read like a report for a developer, not news for the captain.
Nothing here changes the identity of the app: it changes the order of what is shown, and the words.

**What.**

1. **Work finished**, first. At the top, three lines and nothing else:
   - **What was done**, in one or two plain sentences written by the lead from the results (not the raw
     worker reports);
   - **Does it work**: the tests and the Verify verdict, in one line (green, or what failed);
   - **What to do now**: try it, Push, answer a decision, or fix a failed check, with the button for it.
   Below, closed by default and opened with one click: the steps and their models, what each worker reported,
   tests, files changed, git state, time and usage ("What this work used").
2. **Steps and events in plain words.** Each step shows one short line the lead writes for it ("Opus is building
   the weather page"); the instruction given to the worker stays in the step's details. The event list joins
   repeated lines, shows one short line per event, and keeps the long text behind "more".
3. **Readable text.** Slightly larger body text and higher contrast for secondary text (events, side panels),
   in both themes; no text under the size the app uses for its body.
4. **Team:** one short sentence per role and a simpler model card (name, quota, role buttons); the limit, the
   tools and the account details open on demand. **Settings:** everyday settings first (folders, language, look,
   phone, updates); advanced ones (MCP, hooks, memory, browser, permissions) in a section closed by default,
   each with one plain sentence that says what it is for.
5. **Status in a few words.** The same set of icons everywhere for working, waiting, needs you, done, failed;
   short reassuring progress lines; a decision that needs the owner stands out. The sea voice stays in the
   messages (the phone, the alerts), not as decoration.
6. **New screenshots and the README.** New pictures of today's app on a sample project with sample data (the
   headless pictures the native tests already make), with the version they show. In the README the **diagram
   stays first**, then **one large screenshot of the app**, then the rest; the Team, Usage and Settings pictures
   one under the other (not side by side), each readable on a phone.
7. English and Italian for every new text; the user guide follows the new screens.

**Tests.** Native: Work finished shows the three lines first and the details closed; a step shows its plain line
and keeps the worker instruction in its details; repeated events are joined; Settings shows the advanced
section closed; text sizes and contrast stay above the minimum in both themes; the screenshots are made from
sample data and contain no real paths. Engine: the lead's plain summary and step lines are produced and kept
short, with a fallback when the lead gives none.

## Job 35. The sandbox sheet

**Why.** Workers start inside the project folder, but that is a check on where they start, not an
operating-system barrier: a model that decides to can read or delete files outside the project, read
credentials, or run a dangerous command. The owner wants each worker isolated, with risky commands asking
first, and no way around it.

**What the sheet covers** (a sheet only, in `native/porting/jobs/35-sandbox.md`; the build is a later job
after the owner's review):

1. What a worker may do: read and write in its worktree; read the project's own toolchain; the network
   only when the work needs it; nothing in the owner's home, other projects, or credential stores.
2. How, on each system: Linux (bubblewrap or namespaces), macOS (sandbox-exec profiles), Windows
   (AppContainer or a low-rights user), and what each AI tool already enforces (Codex's sandbox modes, Claude
   Code's permission modes, Grok and Antigravity), so Planwharf uses one consistent level whatever the tool.
3. Commands that need the owner's OK (deleting outside the worktree, installing system packages, network
   to unknown hosts), how the request reaches the owner (chat, phone) and what happens with no answer.
4. What stays allowed today so nothing breaks (tests, builds, git on the worktree), how to measure the cost,
   and how the owner turns it off per project if a tool cannot work inside it.
5. Tests the build will need, on the three systems, including a worker that tries to escape.

## Job 36. Step outcomes

**Why.** Choosing models by real results needs data first. Planwharf already keeps the time of each step;
it does not keep how the step went.

**What.** For every finished step, one line in an outcomes file in Planwharf's data folder: the model, its
company and class, the role, the kind and size of the work, whether Verify accepted the step as it was or had
to fix it (and how much), the tests reported and passed, a refusal or a switch, the time and the quota used.
Nothing about the code itself, no file names or paths. **Usage** shows a small summary per model (steps,
accepted as they were, fixed by Verify). Nothing is chosen from it yet: that waits for enough examples and
the benchmarks, after the port.

**Tests.** One line per finished step with every field; a step that was switched or refused is recorded as
such; no path or code in the file; the summary counts match the lines.

## Job 37. Phase 3 first-level porting specification sheet

**Why.** Phase 3 transitions the first level of Planwharf's engine core from JavaScript to C#, building on
the zero-dependency modules ported in Phase 2. The twenty-three modules cover task claims and attempts,
project export and resumption, provider catalogs and routing, execution supervision and activity reporting,
git repository inspection, quota status, time estimation, and the phone interface. A comprehensive specification
sheet is required before the port begins to lock down module mappings, parity cases, Native AOT constraints,
and concurrency boundaries.

**What.** A detailed specification sheet in `native/porting/jobs/37-phase3-first-level.md` detailing:
1. Module mappings for all 23 modules (`attempts`, `claims`, `project-export`, `execution-next`, `provider-catalog`,
   `provider-policy`, `model-routing`, `claude`, `claude-usage`, `repository`, `supervisor`, `activity`,
   `activity-sessions`, `provider-runtime`, `time-left`, `plan-status`, `provider-status`, `push-email`,
   `temp-cleanup`, `account-folders`, `phone-voice`, `phone-activation`, `step-outcomes`) from Node.js/CJS to
   `Planwharf.Engine` C# classes.
2. Test coverage requirements and target test files in `native/Planwharf.Engine.Tests/`.
3. Parity comparison cases for pure data functions joining `native/porting/parity/cases.cjs` and integration
   test requirements for disk-, process-, and network-dependent subsystems.
4. Execution watch-points covering Native AOT zero-reflection serialization, process argument vectors, atomic
   file operations, dead-PID lock reclaims, and platform-specific behaviors on Windows, Linux, and macOS.
The build itself is Job 40 (`port/40-phase3`) following review.

**Tests.** Verification checks: `node native/porting/parity/record.cjs`, `node engine/parity.test.cjs`,
`dotnet build native/Planwharf.Engine`, and `dotnet test native/Planwharf.Engine.Tests`.

## Job 38. The pipeline you can see

**Why.** The pipeline view of job 34 lists the jobs with their stage written as a word. The owner must see the
flow without knowing the words.

**What.**

1. **The stages as a strip**, the same for every job: Request → Questions → Spec and tests → Build ⇄ Review →
   Checks → Pull request → Merged. Done stages are ticked, the current one is lit and says what is happening
   in plain words ("Gemini is reviewing task 2 of 3"), the next ones are grey. A round back from Review to
   Build shows as the loop arrow with its count ("round 2 of 3"); a stage waiting for the owner is marked
   "Needs you" and opens the decision.
2. **One picture of how it works**: in the panel when the queue is empty and behind a "How it works" link
   otherwise, and in the user guide. The same strip with one plain sentence per stage, and where the owner
   steps in (answers the questions, approves the spec, merges the pull request).
3. The strip is drawn by the app from the job files, never by a model, so it costs no tokens.

**Tests.** The strip shows the right stage for each job status, the loop count after a review round, "Needs
you" for a stage waiting for the owner, and the picture when the queue is empty; English and Italian.

## Job 39. One inbox for decisions

**Status.** Done (#212).

**Why.** Decisions only the owner can make appear under their own project. With several projects, or the
pipeline running several jobs, the owner must look in each one. And sometimes the owner prefers the lead to
choose.

**What.**

1. **Decisions** in the top bar, next to Pull requests, with the number waiting: every open decision of every
   project and pipeline job, newest first, each with its project, the work it belongs to, the question in
   plain words, the suggestion, whether a wrong choice could break something, and the buttons to answer (as
   under the work today). Answered ones move to "Answered", with who answered and when.
2. **Auto**, per project (and a general default in Settings): the lead decides each new decision itself. It
   chooses, writes one line saying why, and the work goes on; the inbox shows it as "Decided by <lead>" with
   the reason, and the owner can change the answer until the step that needs it starts. A decision marked
   "could break something" is decided by the lead too, but it is listed first and highlighted, and the phone
   says so, so the owner can look.
3. **One click per decision** to let the lead decide only that one ("Let the lead decide"), whatever the
   project setting.
4. The phone: "/decisions" lists the open ones; each alert that needs the owner carries the same two choices
   (the suggestion, or let the lead decide).
5. English and Italian; the user guide describes the inbox and Auto.

**Tests.** Engine: decisions from two projects and a pipeline job appear in one list; Auto answers with the
lead's choice and reason and the work goes on; a breaking decision under Auto is answered and highlighted;
"Let the lead decide" on one decision; changing an answer before the step starts; the answered list. Native:
the count in the top bar, the buttons, the Auto switch. Phone: /decisions and the two choices.

## Job 40. First-level engine port (phase 3)

**Status.** Done (#213).

**Why.** Phase 3 transitions the first level of Planwharf's engine core from JavaScript to C#,
following the architecture and invariants specified in Job 37 (`native/porting/jobs/37-phase3-first-level.md`).

**What.**

1. Ported twenty-three Phase 3 engine modules to C# in `native/Planwharf.Engine`:
   `Attempts`, `Claims`, `ProjectExport`, `ExecutionNext`, `ProviderCatalog`, `ProviderPolicy`,
   `ModelRouting`, `Claude`, `ClaudeUsage`, `Repository`, `Supervisor`, `Activity`,
   `ActivitySessions`, `ProviderRuntime`, `TimeLeft`, `PlanStatus`, `ProviderStatus`, `PushEmail`,
   `TempCleanup`, `AccountFolders`, `PhoneVoice`, `PhoneActivation`, and `StepOutcomes`.
2. Ported test coverage into `native/Planwharf.Engine.Tests`: 23 test suites exercising all invariants,
   concurrency controls, error handling, filesystem locks, and recovery paths.
3. Native AOT compliance: zero compiler warnings under Native AOT analyzers (`PublishAot=true`, `TreatWarningsAsErrors=true`).
4. Parity verification: all parity invariant tests pass (`node engine/parity.test.cjs`), and all C# test suites pass.

**Tests.** `dotnet build native/Planwharf.Engine -c Release`, `dotnet test native/Planwharf.Engine.Tests -c Release`, and `node engine/parity.test.cjs`.

## Job 41. Comparison with the JavaScript for jobs 24 and 40

**Why.** The comparison cases (the same inputs given to the JavaScript and to the C# port, with the same
results expected) are how we know the C# engine behaves exactly like the JavaScript one. There are 247 of
them, for the 11 modules of the first jobs. Sheet 23 asked for cases for `plan`, `quota` and `models`; sheet 37
marked about sixteen of its modules "Parity JSON" (`project-export`, `execution-next`, `provider-catalog`,
`provider-policy`, `model-routing`, `claude`, `claude-usage`, `repository`, `activity`, `provider-runtime`,
`time-left`, `plan-status`, `push-email`, `phone-voice`, and the parity parts of `supervisor`,
`activity-sessions`, `step-outcomes`). Jobs 24 and 40 ported the modules with their own tests, but recorded no
comparison case. Without them, the differences would show only when the app switches to the C# engine
(phase 7).

**What.**

1. For every module above, cases in `native/porting/parity/cases.cjs` as the sheets say (fixed times, no
   clock, no network), recorded with `node native/porting/parity/record.cjs` into
   `native/porting/parity/<module>.json`, and wired in `ParityTests` so the C# port must return the same.
   Cover the ordinary cases, the edges the sheets name, and the error results.
2. Where the C# differs, fix the C# (the JavaScript stays the specification). A difference that cannot be
   removed is named in the sheet and asked to the owner, never hidden by changing the case.
3. **A guard, so it cannot happen again:** `native/porting/parity/required.json` lists every ported module that
   must have comparison cases, with the least number of cases; a check in CI fails when a listed module has no
   `<module>.json`, fewer cases, or no wiring in `ParityTests`. From now on a port job adds its modules to that
   list in the same pull request, and Verify checks it.
4. Update the progress page: the number of comparison cases and the modules they cover.

**Tests.** The new parity JSON files and `ParityTests` pass on Windows, macOS and Linux; the guard fails on a
listed module with no file, too few cases, or no wiring (tested with a temporary copy).
