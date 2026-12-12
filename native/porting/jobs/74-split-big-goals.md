# Job 74: Planwharf splits a goal that is too big

**Goal.** Specify the whole of job 74 (owner, 11 December 2026: "if the work is big, Planwharf must
split it by itself or say: too big, I suggest...") and split it into parts that each stand alone, as
rule 5 of `docs/NEXT-WORK.md` asks. Only **74a** is built in this run. 74a is an **advisory safeguard**.
Before implementation starts, Planwharf judges the size of the proposed work. An oversized goal is
stopped with zero workers launched. Its suggested parts are saved in the project's plan file and
explained in the existing project log/timeline. A small goal works exactly as today. Automatic
execution of part 1, the card with **Do it all at once**, and continuation after a confirmed merge
are 74b, 74c and 74d.

## Port

This is a native C# behaviour, not a port of a JavaScript module: nothing in `engine/*.cjs` splits a
goal across pull requests. Rule 1 still holds: the JavaScript is not changed. No parity cases are
recorded (rule 12 does not apply; no existing ported function changes its result).

### Two different kinds of "split"

Do not confuse the following two:

| | Parallel worker split (exists) | Goal split across deliverables (job 74) |
|---|---|---|
| Unit | SubTasks of **one** MegaTask | Separate goals, each its own MegaTask, branch and pull request |
| Code | `Orchestrator.AutonomyPlanByLeadAsync` → `Autonomy.SplitPrompt`/`ParseSplit`/`FitWeights`/`SpreadParts` → `ExecutionBridge.Replan` | new `GoalSplitting.cs` + `Orchestrator.GoalSplitting.cs` |
| When | Autonomy `approve` step, just before `Bridge.Approve` | Before **any** implementation launch, manual or autonomous |
| Skipped when | Gold model or non-build SubTask; fewer than two builders; no verifier | Never skipped for those reasons (see "Gate placement") |
| Delivered | One branch, one pull request, all parts merged together | One pull request per part, merged one after the other |

`OrchestratorJobBuilding.PlanByLeadAsync` is a ported helper with no production caller (only
`OrchestratorJobBuildingTests`); the live path is `AutonomyPlanByLeadAsync`. Do not put the gate there.

### Real code paths (traced on `origin/main` 8533a13)

- **Start.** `EngineRoutes.Projects.ExecuteStartAsync` (native) → `Orchestrator.StartAutoTaskAsync`
  (`Orchestrator.Work.cs`): `Inspect`, optional grill round, `WorkOpenPlan(projectId, item, [])`, which
  calls `PlanFile.Prepare` and writes `.planwharf/plan.md` with the goal and the branch. Then the route
  creates the notebook task (`Plan.CreateTask`, `executionVersion` 2, `goldModel` if any). The
  autonomous start (`AutonomyRunStepAsync`, `start`) goes through `_options.ApplyStart` →
  `CSharpEngineConnection.ApplyStartAsync` → the same `ExecuteStartAsync`. Chat orders create the task in
  `CSharpEngineConnection.PrepareTaskAsync`; `EngineRoutes.Propose` creates one with `proposedSubTasks`.
- **Proposal.** Each tick, `OrchestratorState.DecideProject` → `ExecutionBridge.Advance` →
  `ExecutionBridge.Propose(item, job, DispatchPartsFor(item, job))` makes a MegaTask in status
  `PROPOSED`. `DispatchPartsFor` (`Orchestrator.Work.cs`) uses `proposedSubTasks` (Gold forces the
  Gold model ID on worker SubTasks) or `OrchestratorTeamModels.PickWorkers`/`DispatchPlan`.
  **Nothing runs until approval.**
- **Approval = launch.** Manual: `Orchestrator.ApproveAsync` → `WorkOpenPlan(..., subTasks)` →
  `Bridge.Approve` → `TickAsync`, which dispatches workers. Autonomous: `AutonomyRunStepAsync` step
  `approve` (from `Autonomy.NextStep`, deduplicated by `settings.approved`) →
  `AutonomyPlanByLeadAsync` (may `Replan`) or `AutonomyAssignByLeadAsync` → `Bridge.Approve`.
  Legacy (`executionVersion` 1): `ApproveAsync` sets `row.approved` and ticks.
- **Persistence.** The notebook (`NotebookFile`) holds tasks; orchestrator rows (`EntryRow(projectId)`,
  saved by `Persist()`) hold per-project state; the MegaTask store holds MegaTasks, SubTasks, results
  and the timeline (`Bridge.Event`). The project's `.planwharf/plan.md` is written only by `PlanFile`
  (`Prepare`, `WritePlan`, `TickStep`, `Finish`, `Archive`).
- **Owner-visible messaging that exists.** `Orchestrator.Note(projectId, text)` adds a line to the
  row's `log` (shown on the project) and a `NOTE` timeline event; `NoteOnce(projectId, key, text)`
  dedupes by key in `row.savingNotes`; `AutonomyStop(projectId, settings, reason)` writes
  `Project autonomy stopped: <reason>`; `ApproveAsync` returns `(false, reason)`, shown by the route.
- **Card.** `native/Planwharf.Native/Core/ProjectView.cs` and `MainWindow.WorkCard`; alerts in
  `WorkAlerts.cs`; phone in `Phone.cs`/`PushEmail.cs` through `CSharpEngineConnection`.
- **Merge monitor.** None exists. `PrPanel.cs` lists merged pull requests (`gh pr list --state merged`,
  `mergedAt`) through a fakeable `gh` command; `PrCheck.cs` and `Orchestrator.PullRequests.cs` read
  pull requests; `PlanFile.Pushed` reads the push state. 74d builds on `PrPanel`'s reader.

### Parts of job 74

| Part | What it delivers | Owner files (future) | Branch |
|---|---|---|---|
| **74a** (this run) | Size judgement before launch; suggestions saved in `plan.md` and in the row; oversized work stopped with a log/timeline message; small goals unchanged | `GoalSplitting.cs`, `PlanFile.cs`, `Orchestrator.GoalSplitting.cs`, `Orchestrator.Work.cs`, `Orchestrator.Autonomy.cs`, tests `GoalSplittingTests.cs`, `PlanFileTests.cs`, `OrchestratorGoalSplittingTests.cs` | `feat/split-big-goals-assess` |
| 74b | Part 1 runs by itself: the proposed MegaTask is replaced by one for part 1 (its title, detail, scope), on part 1's branch, Build then Verify; `plan.md` part status follows | `Orchestrator.GoalSplitting.cs`, `Execution.cs` (replan of goal), `PlanFile.cs`, tests | `feat/split-big-goals-first-part` |
| 74c | The card: one line "Too big for one pull request: split into N parts", the list, **Do it all at once** (owner override); strings in `Strings.cs` with translations | `ProjectView.cs`, `MainWindow.cs`, `EngineRoutes.Projects.cs`, `CSharpEngineConnection.cs`, `Strings.cs`, tests | `feat/split-big-goals-card` |
| 74d | Confirmed merge of part N starts part N+1 by itself; app and phone announcements; restart and stop handling of the chain | `Orchestrator.GoalSplitting.cs`, `PrPanel.cs` reader, `WorkAlerts.cs`, `Phone.cs`/`PushEmail.cs` glue, tests | `feat/split-big-goals-continue` |

Each later part depends on the earlier ones being merged. Each starts from a refreshed `origin/main`.

## What to watch

### 74a: identities

- **Goal ID.** `GoalSplitting.GoalId(goal)` = `"g-"` + the first 12 lowercase hex characters of SHA-256
  over the UTF-8 bytes of the normalized goal. Normalized means `\r\n` and `\r` become `\n`, the text is
  trimmed, and every run of white space becomes one space. The same goal gives the same ID on every
  system, whatever its line endings. An empty goal has no ID (`""`) and is never judged.
- **Part ID.** `<goalId>-p<number>`, numbers from 1, in the lead's order.
- **Part branch.** Planwharf makes it; the lead never names a branch. `GoalSplitting.PartBranch(goalBranch,
  goalId, number)` = `<goalBranch>-part-<number>` when `goalBranch` is a valid branch name. Otherwise it
  is `planwharf/<goalId>-part-<number>`. Valid means it matches `^[A-Za-z0-9][A-Za-z0-9._/-]*$` (the
  rule of `PlanFile.BranchName`), has no `..` and no `//`, does not end in `/`, `.` or `.lock`, and is at
  most 120 characters. `goalBranch` is the `## Branch` of `plan.md`, set by `PlanFile.Prepare`. In 74a
  a part branch is **planned metadata only**: nothing creates, switches or pushes it.

### 74a: `GoalSplitting.cs` (pure: no files, no processes, no clock)

```csharp
public sealed record SizeEvidence(int Areas, int Files, int Steps, int Cases, IReadOnlyList<string> Documents);
public sealed record GoalPart(int Number, string Id, string Title, string Detail,
    IReadOnlyList<string> Scope, IReadOnlyList<int> DependsOn, string Branch, string Status = "suggested");
public sealed record SizeAssessment(string GoalId, string Verdict, string Why, SizeEvidence Evidence,
    string AssessedAt, IReadOnlyList<GoalPart> Parts);
public sealed record AssessInput(string Name, string Goal, IReadOnlyList<string> Files, JsonArray Documents,
    IReadOnlyList<string> ProposedSlices, SizeEvidence Measured);
public sealed record AssessContext(string GoalId, string GoalBranch, string NowIso, SizeEvidence Measured);
public sealed record AssessResult(SizeAssessment? Assessment, string Problem) { public bool Ok => Assessment is not null; }

public static class GoalSplitting
{
    public const string Fits = "fits", TooBig = "too-big";
    public const int MinParts = 2, MaxParts = 6;
    public const int AreasThreshold = 3, FilesThreshold = 20, StepsThreshold = 10, CasesThreshold = 15;
    public const int MaxTitle = 100, MaxDetail = 600, MaxWhy = 300, MaxScope = 30, MaxPath = 200, MaxCount = 10000;
    public static string GoalId(string? goal);
    public static string PartBranch(string? goalBranch, string goalId, int number);
    public static bool ValidBranch(string? name);
    public static int CountCases(string? documentText);
    public static SizeEvidence Measure(JsonArray documents);    // the output of Autonomy.ReadDocuments
    public static string AssessPrompt(AssessInput input);
    public static AssessResult ParseAssessment(string? reply, AssessContext context);
    public static string OwnerMessage(SizeAssessment assessment, bool saved);
}
```

Keep this separate from `Autonomy.cs`: its split constants (`MAX_PARTS`, `MAX_SPLIT_PARTS`) and prompts
are for parallel workers, and must not change.

### 74a: assessment rules

- **Size evidence from named documents.** The runtime finds the documents the goal names with
  `Autonomy.NamedDocuments(goal, files)`, reads them with `Autonomy.ReadDocuments` (same limits as the
  worker split), and passes them to `Measure`. `CountCases` counts lines matching `^\s{0,3}\d{1,3}[.)]\s`
  that come after a Markdown heading (`#` to `######`) whose text contains `check`, `case`, `test` or
  `accept` (case-insensitive). Counting stops at the next heading that has none of those words.
  `Measure` returns `Cases` = the sum over the documents, `Documents` = their paths in order, and 0 for
  the other counts. A clipped document counts only what was read.
- **The question.** `AssessPrompt` names the project and goal. It lists the project files (as the split
  prompt does), the document texts, the titles of the proposed SubTasks and the measured case count.
  It states the rule: "One pull request should touch one part of the app and carry what one change can
  review". It asks for **only** this JSON object:
  `{"verdict":"fits"|"too-big","why":"...","areas":N,"files":N,"steps":N,"cases":N,"parts":[{"title":"...","detail":"...","files":["relative/path"],"dependsOn":[0]}]}`,
  where `dependsOn` holds indexes of earlier parts. It says that each part must stand alone as its own
  pull request, and that part 1 must not depend on another part. Unit tests compare the prompt's
  required sentences, not the whole text.
- **Parsing (`ParseAssessment`).** Take the text from the first `{` to the last `}` and parse it as
  JSON. Anything else is a problem. `verdict` must be exactly `fits` or `too-big`. `areas`, `files`,
  `steps` and `cases` must be integers from 0 to `MaxCount`; a missing count is a problem. Strings
  have their white space collapsed. `why` must not be empty and is clipped to `MaxWhy`. The evidence
  stored is the lead's counts, except `Cases` = max(lead, measured) and `Documents` = the measured
  paths.
- **`fits`** gives an assessment with no parts; any parts are ignored.
- **`too-big`** must pass every check below, or the reply is a problem (never a partial success):
  - The evidence reaches at least one threshold: `Areas ≥ 3`, `Files ≥ 20`, `Steps ≥ 10` or
    `Cases ≥ 15`. Without one, the problem is "too-big without evidence".
  - There are from 2 to 6 parts.
  - Each part has a non-empty title of at most `MaxTitle` characters; titles are unique
    (case-insensitive). The detail is non-empty and clipped to `MaxDetail`.
  - `files` holds 1 to `MaxScope` paths. Each path is non-empty, at most `MaxPath` characters, and
    has no NUL. It must be relative: not rooted (`Path.IsPathRooted`), not starting with `/` or `\`,
    no drive letter (`^[A-Za-z]:`), no `..` segment. Store each path with `/` separators.
  - `dependsOn` holds integer indexes of **earlier** parts only, with no duplicates. Part 1's
    `dependsOn` is empty. Store them as 1-based part numbers.
  - Planwharf adds the IDs, the branches (`PartBranch`) and `Status` `suggested`; `AssessedAt` is
    `context.NowIso`.
- **Problems** are short English reasons, for example `no JSON object`, `unknown verdict`, `missing
  count: files`, `too-big without evidence`, `needs 2 to 6 parts`, `part 2: absolute or parent path`,
  `part 3: depends on a later part`, `part 1 depends on another part`. They are not shown as success.

### 74a: `plan.md` format (`PlanFile.cs`)

A `## Parts` section is written **only for a `too-big` verdict**. It goes after `## Steps` and before
`## Rules`. A plan without it renders byte-identically to today. Exact form (two-space indent for the
fields; `Detail` on one line; no `- [ ]` anywhere, so `TickStep`'s fallback "first unchecked line"
can never tick a part):

```
## Parts

Goal: g-0123456789ab
Verdict: too-big
Assessed: 2026-12-11T12:00:00.000Z
Why: Touches the engine, the card and the phone.
Evidence: areas 4; files 23; steps 12; cases 18; documents native/porting/jobs/74-split-big-goals.md

1. Assess goal size
  Id: g-0123456789ab-p1
  Branch: feat/split-big-goals-part-1
  Scope: native/Planwharf.Engine/GoalSplitting.cs, native/Planwharf.Engine/PlanFile.cs
  Depends on: none
  Status: suggested
  Detail: Judge the size before launch and save the suggestions.
```

`Depends on` is `none` or part numbers joined by `, `. `documents` is `none` when there is none.

Interfaces to add, keeping every existing signature:

```csharp
public sealed record ParsedPlan(...)   // unchanged positional members, plus:
{ public string PartsText { get; init; } = ""; }          // raw body of "## Parts", trimmed
public sealed record PlanSpec(...)     // unchanged positional members, plus:
{ public string? PartsText { get; init; } }                // null = keep the previous one for the same goal
public static string RenderParts(SizeAssessment assessment);       // the section body above, "\n" endings
public static SizeAssessment? ParseParts(string? partsText);       // null when malformed
public bool WriteParts(string folder, string goal, SizeAssessment assessment);
```

- `Parse` fills `PartsText`. `Render` writes `## Parts` only when `PartsText` is not empty.
- `WritePlan` with the same goal and `spec.PartsText == null` keeps the previous `PartsText`
  **verbatim**, even if `ParseParts` cannot read it (rule 5: keep what you do not know). A new goal
  drops it, after archiving as today. `Finish` (which calls `WritePlan` with the same goal) therefore
  keeps it, and so does `Prepare` for the same goal.
- `WriteParts` returns false and writes nothing when `plan.md` is missing, or when its `## Goal`
  differs from `Block(goal)`. Otherwise it changes only the `## Parts` section: it replaces an
  existing one, or inserts one before `## Rules` (at the end if there is no `## Rules`). Every other
  byte stays as it was. Inserted lines use the file's line ending (`\r\n` if the file has any,
  otherwise `\n`). It never archives, never runs git and never touches another folder.
- `RenderParts`/`ParseParts` round-trip: `ParseParts(RenderParts(a))` equals `a` field by field.

### 74a: the orchestrator row (`row["goalSize"]`, saved by `Persist()`)

```json
{ "version": 1, "goalId": "g-0123456789ab", "taskId": "task-…", "megaTaskId": "MT-…",
  "verdict": "fits" | "too-big" | "unassessed", "assessedAt": "…", "problem": null | "…",
  "partsWritten": true | false, "parts": [ { "id": "g-…-p1", "title": "…", "branch": "…" } ] }
```

A record whose `goalId` and `taskId` both match the current goal and running task is reused:
no lead call, no new note. Any other record is stale and is replaced by a fresh judgement. An unknown
`version` counts as stale. The full suggestion lives in `plan.md`; the row keeps the verdict, the
identities and a compact list for 74c.

### 74a: the gate (`Orchestrator.GoalSplitting.cs`, partial class `Orchestrator`)

```csharp
internal sealed record GoalSizeDecision(bool Proceed, string? Message);
internal Task<GoalSizeDecision> GoalSizeGateAsync(string projectId, NotebookProject item, NotebookTask task,
    JsonObject? mega, CancellationToken cancellationToken);
```

**Gate placement.** Call it at the last point before a launch, **before** any early return that skips
the worker split:

- `ApproveAsync`, `executionVersion` 2: after the MegaTask ID checks, before `WorkOpenPlan` and
  `Bridge.Approve`. On `!Proceed`, `Persist()` and return `new(false, decision.Message)`. The MegaTask
  stays `PROPOSED`, `row.approved` stays false, and no worker starts.
- `ApproveAsync`, legacy: before `WorkOpenPlan`; same return. `mega` is null; the proposed slices come
  from `row["dispatch"]`.
- `AutonomyRunStepAsync`, step `approve`: before the failed-count bookkeeping, before
  `AutonomyPlanByLeadAsync`, and so before its Gold and fewer-than-two-builders returns. On a stop,
  call `AutonomyStop(projectId, settings, "GOAL_TOO_BIG")` and return without adding the MegaTask to
  `settings.approved`. `Autonomy.NextStep` then returns `none` (`stopped`), so later ticks do nothing.
  On a wait (`Message` null), return without changing `settings`.
- Not gated: research work (`kind` `research`), detached MegaTasks, **Fix in the background**,
  Q&A chat, and an already approved MegaTask that resumes or retries. The judgement belongs to
  the goal, and an approved MegaTask has passed the gate or predates 74a.

**Behaviour, in order.**

1. Proceed without judging when the task is research, there is no linked workspace
   (`ProjectWorkspace.LinkedWorkspace`), the goal is empty, or `LeadModel()` or `_options.AskModel` is null.
   In the last case, add `NoteOnce(projectId, "size-unjudged:" + goalId, "Planwharf could not judge the
   size of this goal (no lead model); it goes on as one piece.")`.
2. `goalId = GoalId(latest revision Direction)`. If `row.goalSize` matches the goal ID and task ID,
   reuse its verdict. `fits` or `unassessed` → Proceed. `too-big` → Stop with the same
   `OwnerMessage`; the note is deduped by `NoteOnce` key `goal-too-big:<goalId>`.
3. **One judgement at a time per project.** An in-memory set of project IDs being judged makes a
   second caller return `new(false, null)` (wait: no launch, no lead call, no note). The set is not
   persisted: after a restart, a project with no matching record is judged again, once.
4. Ask the lead with `_options.AskModel.AskModelAsync(new LeadAskInvocation(Question: AssessPrompt(...),
   Model: lead, ProjectId, AskKey: "size:" + projectId, Folder, Github: null, State:
   AutonomyBuildState(...), AllowActions: false))`. Use the same lead and refusal recording as
   `AutonomyPlanByLeadAsync`. Take at most **two** rounds; the second repeats the question with the
   problem, like the split retry. A lead `Failure` ends the rounds.
5. `OperationCanceledException` propagates: nothing is recorded or written, and nothing launches.
6. **Stale check after the await.** Read the notebook again (`Options.ReadPlan`). The result is
   dropped when any of these changed: the latest goal's ID, the running task's ID, or the MegaTask
   (now missing, no longer `PROPOSED`, or a different ID). Nothing is written to `plan.md` or the
   row, and the gate returns `new(false, null)`. The next tick judges the current goal.
7. No usable reply after the rounds → record `unassessed` with the problem, and add
   `NoteOnce(projectId, "size-unjudged:" + goalId, "Planwharf could not judge the size of this goal
   (<problem>); it goes on as one piece.")`. Proceed. This is the **assumption**: a broken or missing
   judgement does not block ordinary work, and it is never shown as a judgement.
8. `fits` → record it; Proceed; no note; `plan.md` is not touched.
9. `too-big` → `planFile.WriteParts(folder, goal, assessment)`. The folder is this project's linked
   workspace, never another one. Record `too-big` with `partsWritten`. Add the note
   `NoteOnce(projectId, "goal-too-big:" + goalId, OwnerMessage(assessment, partsWritten))`. Stop.

**`OwnerMessage`** (English; 74c moves the card text into `Strings.cs` with translations). It is
clipped to 1 900 characters at a part boundary:

```
Too big for one pull request: Planwharf suggests N parts. Nothing was started.
1. <title> (branch <branch>)
2. <title> (branch <branch>), after 1
...
The parts are saved in .planwharf/plan.md. To go on, start a goal for one part, for example: "<part 1 title>: <part 1 detail>".
```

When `saved` is false, the line about `plan.md` reads `The parts could not be saved in
.planwharf/plan.md.`

**Gold and one builder.** The gate never changes models. It does not read the roster and does not
care how many builders there are. It does not touch `goldModel` or the SubTasks'
`assignedModelId`: a Gold MegaTask that fits is approved with exactly the Gold model ID it had. The
judgement is a lead question, asked of the lead model as for the worker split. When no lead is
available, step 1 applies; another model is **not** used instead. Roles, quota and approval checks
stay where they are: the gate only adds a refusal before them.

**The other project's plan.** Every write goes through this project's linked workspace and checks
that the goal in `plan.md` is this goal (`WriteParts`). The `WithWorkContextAsync` and
`WithTeamAsync` project contexts stay as they are.

### 74b to 74d: the whole behaviour (specified now, built later)

- **74b, part 1 runs by itself.** On `too-big` with suggestions saved, the gate no longer stops.
  The proposed MegaTask is cancelled with a `MEGATASK_CANCELLED` event naming the split. The notebook
  task's title and detail become part 1's, with its scope. A new proposal follows the normal path
  (`DispatchPartsFor` → `Propose`): Build SubTasks, then the usual Verify slice
  (`OrchestratorJobBuilding.VerifySliceTitle`). The worker split inside part 1 still applies.
  `PlanFile` creates part 1's branch from the refreshed base via `Prepare` with
  `PlanPrepareOptions.Branch`. Part 1's `Status` becomes `building`, then `built` with the commit when
  the MegaTask completes. Autonomy approves part 1 as one MegaTask, instead of stopping with
  `GOAL_TOO_BIG`. A part's own goal is never judged again (its ID is recorded as a part); this is
  the guard against splitting forever.
- **74c, the card and the override.** The work card shows one line, "Too big for one pull request:
  split into N parts", the list with each part's status and branch, and **Do it all at once**. The
  override records `row.goalSize.override = "whole"` for that goal ID (it survives a restart). It
  sets the part statuses to `dropped`, keeps the `## Parts` text as history, restores the original
  goal and launches it as one piece through the normal approval. Text goes into `Strings.cs` with its
  translations (`StringsTests`, `LiteralStringTests`, `LocalizationTests`).
- **74d, continuation after a confirmed merge.** A part counts as merged only when `gh` shows a
  pull request whose `headRefName` is the part's branch, with state `MERGED` and a `mergedAt`
  (`PrPanel`'s reader, fake `gh` in tests). A push, a closed pull request or a ticked step is not
  enough. Then the next part whose dependencies are all merged starts on a branch from the refreshed
  base. The event is deduplicated by the key `part-started:<partId>`, kept in the row, so restarts
  and repeated ticks start it once. The app gets a `Note` and a `WorkAlerts` alert; the phone gets a
  message through the existing phone/push channels: "Part 1 of N was merged: Planwharf started part
  2, <title>." A pull request closed without merge, a failed part or the owner's **Stop** pauses the
  chain with a message, and nothing more starts until the owner continues. Autonomy limits
  (`LIMITS.MaxMegaTasks`) still apply. After the last part merges, the original goal counts as
  reached only if every part is merged.

### 74b: implemented first-part contracts and coverage

- `PlanFile.PrepareFirstPart(folder, parentGoal, partId)` requires the saved assessment and first part to match the current plan. It calls `Prepare` with the part branch, keeps the parent goal and all suggested parts as metadata, and records the part as `building`. A stale goal, unsafe transition, unavailable refreshed base or write failure refuses preparation. `UpdatePartStatus` is idempotent for a matching transition and accepts `built` only with the actual completion commit after Build and Verify; it does not mark the parent goal done.
- `ExecutionBridge.CancelForGoalSplit(projectId, megaTaskId, expectedTaskId, detail)` cancels only the matching unstarted proposal. It retains history, writes one keyed `MEGATASK_CANCELLED` event, and leaves creation of the distinct replacement to `Propose`. It rejects foreign, stale, approved, attempted and already cancelled proposals.
- `Orchestrator.GoalSplitting` persists the conversion stages and routes approval to the replacement MegaTask. The notebook task receives part 1's title, detail and scope. Dispatch uses the bounded scope, retains the assigned model IDs and provider/CLI metadata, and schedules Build before the ordinary Verify slice. The recorded part identity bypasses another size assessment while ordinary approval and eligibility checks still apply. Repeated approval or ticks resume the saved stage instead of launching another split. Unsafe saving or preparation stops before any worker launch.
- Portable tests in `GoalSplittingTests`, `PlanFileTests`, `ExecutionTests` and `OrchestratorGoalSplittingTests` cover saved identity, legacy and CRLF plans, preparation and status failures, cancellation retries and isolation, manual and autonomous conversion, model assignments including Gold, Build-before-Verify order, restart and concurrent calls. The exact integration results and remaining limits are in [74b validation](74b-validation.md).

### 74c: implemented card and whole-goal override contracts and coverage

- `Orchestrator.DoWholeGoalAsync(projectId, goalId, taskId, cancellationToken)` requires matching `projectId`, `goalId` (`row.goalSize.goalId`), and current `taskId` (parent or part 1 task). It refuses active, attempted, or completed parts (`Stop and review...`) and dirty source worktrees without stashing, switching branches, or discarding work. `PlanFile.RestoreWholeGoal(folder, goal)` validates and restores `## Goal` and marks saved parts `dropped` (preserving `## Parts` history) before persisting `row.goalSize.override = "whole"` and `wholeStage` recovery (`restoring` → `creating` → `ready`), so dirty-worktree or plan refusals leave the card override and part-1 approval intact. It then calls `ExecutionBridge.CancelForWholeGoal` (`GOAL_WHOLE`) on the unstarted part proposal, creates and adopts the restored whole-goal task retaining the original crew and Gold model, and executes through ordinary `ApproveAsync` (including eligibility and quota checks). `StartAutoTaskAsync` and `ResetWorkAsync` clear stale `goalSize` alongside `goalSplit`. Retries, concurrent calls, cancellation, and restarts are idempotent and return a current snapshot; stale identities, foreign projects, and later different goals are unaffected.
- `EngineRoutes` (`POST /api/orchestrator/goal-split/whole`) validates strict `{projectId, goalId, taskId}` JSON payloads, serializes through the write queue, and emits `goalSize` (when `verdict == "too-big"`) and `goalSplit` (when present) in orchestrator/repository snapshots without altering non-split Node-parity snapshots. `PlanwharfApi.DoWholeGoalAsync(projectId, goalId, taskId)` exposes the typed client call.
- `ProjectViews.Split(row)` and `MainWindow.WorkCard`/`CheckingCard` render `"Too big for one pull request: split into {0} parts"`, every part's `"Part {0}: {1} · {2} · branch {3}"`, and **Do it all at once** (with accessible name, pending-click disablement, and immediate snapshot application) when the proposal is unstarted (including pre-split `partsWritten` proposals), while keeping dropped/built part history visible across restarts and suppressing stale assessments when the goal or `megaTask.taskId` differs. All new presentation strings and engine messages live in `Strings.cs` with English catalog entries and explicit Italian translations (`Strings.T(key, "it")`); the native UI remains English-only by default.
- Portable tests in `OrchestratorGoalSplittingTests`, `PlanFileTests`, `ExecutionTests`, `StringsTests`, `EngineRoutesTests`, `GoalSplitCardTests`, and `LocalizationTests` cover whole-goal restoration, dropped history, crew/Gold retention, eligibility/quota, restart/retry/cancellation/concurrent calls, active/completed/dirty refusals, stale and cross-project isolation, route validation/execution and snapshot persistence, headless Avalonia card/checking-card rendering and button/refusal state, and Italian catalog entries. The exact validation and independent verification results are in [74c validation](74c-validation.md).

### 74d: implemented continuation, announcements, and chain recovery contracts and coverage

- `PrPanel.ReadBranchPullRequestAsync(folder, branch, run)` queries `gh` (`merged`, `closed`, `open` pull request lists) through an injectable `PrCommand` (`PrPanel.SpawnRun` by default) and reports `MERGED` only when an entry has exact `headRefName`, state `MERGED` (case-insensitive), and a valid non-empty `mergedAt` timestamp; closed PRs without `mergedAt` report `CLOSED`, and missing/unreadable `gh` output stays `UNKNOWN` (never merged and never closed-without-merge).
- `GoalSplitting.NextReadyPart`, `GoalSplitting.AllPartsMerged`, `GoalSplitting.PartMergedStartedMessage`, and `GoalSplitting.AllPartsMergedMessage` provide pure dependency-DAG selection, whole-goal completion gating, and deterministic announcements. `PlanFile.PrepareNextPart` and `PlanFile.UpdatePartStatus` extend branch preparation and atomic `building` -> `built` -> `merged` status transitions across parts `1..N`, preserving `Original goal:`, prior commits, and line endings.
- `Orchestrator.GoalSplitting`, `Orchestrator.Autonomy`, and `Orchestrator.Work` implement `GoalSplitTickAsync` / `GoalSplitContinueProjectAsync` serialized per project: open/missing/unreadable PRs wait, closed-without-merge PRs pause the chain (`GOAL_PART_PR_CLOSED`), confirmed merges mark the part `merged`, advance the next ready part onto a branch from refreshed `origin/main` across restart boundaries without duplicating tasks (`part-started:<partId>`), preserve Gold and crew, enforce `Autonomy.LIMITS.MaxMegaTasks`, pause on owner Stop / Pause / part failure (`OWNER_STOPPED`, `PART_FAILED`, `GOAL_PART_FAILED`), and stop autonomy with `GOAL_REACHED` only when all saved parts are `merged`.
- `CSharpEngineConnection` schedules `Orchestrator.GoalSplitTickAsync()` in `RunMonitorTickCoreAsync`, wires `OrchestratorOptions.RunCommand` through `RunCommandOverride` / `EngineRoutes.PullCommand` / `PrPanel.SpawnRun`, and supplies `Orchestrator.Store` to `PhoneSnapshot` so `PhoneNotifier` delivers split-chain announcements (`chainAlert`) to Telegram and ntfy without startup replay or duplicate generic alerts. `WorkAlerts` emits custom split-chain desktop alerts, `ProjectViews.Split` maps multi-part statuses (`merged`, `built`, `building`, `suggested`) across parts `1..N`, `ProjectViews.StopLabels`/`StopSentences` localize `GOAL_PART_BUILT`, `GOAL_PART_PR_CLOSED`, `GOAL_SPLIT_PAUSED`, and `GOAL_PART_FAILED` in `Strings.cs`, and `EngineRoutes` preserves exact non-split Node-parity snapshots.
- Portable tests in `PrPanelTests`, `GoalSplittingTests`, `PlanFileTests`, `OrchestratorGoalSplittingTests`, `WorkAlertsTests`, `PhoneTests`, `StringsTests`, `LocalizationTests`, `EngineRoutesTests`, and `GoalSplitCardTests` cover strict fake-`gh` states, dependency DAGs, multi-part plan lifecycle, restart recovery, stop/failure pauses, autonomy limits, Telegram/ntfy/`WorkAlerts` deduplication, localized labels, and end-to-end continuation into `MainWindow` with non-split project isolation. Verified on `feat/split-big-goals-continue` (`origin/main` `840539f`): `Planwharf.Engine` build 0 warnings/0 errors, `Planwharf.Engine.Tests` 3,713 passed, `Planwharf.Native.Tests` 472 passed (including 20 `EngineComparisonTests` and 54 `EngineRoutesTests`/`GoalSplitCardTests`), `Planwharf.FakeCli.Tests` 64 passed, `node scripts/engineering/ci.cjs` exit 0, and `git diff --check` exit 0; exact validation results are in [74d validation](74d-validation.md).

Parent job 74 stays `To do` until `74d` is merged.

## Comparison

No parity cases: nothing is ported, and no ported function changes its result. `Autonomy.NamedDocuments`
and `ReadDocuments` are called as they are. If a worker finds that one must change, it stops and
reports this; it must not change them without recording comparison cases (rule 12).

## Before you start

Read `AGENTS.md`, `.agents/SKILLS.md`, `native/porting/README.md` and this sheet. Read
`Orchestrator.Work.cs` (`ApproveAsync`, `StartAutoTaskAsync`, `WorkOpenPlan`, `DispatchPartsFor`),
`Orchestrator.Autonomy.cs` (`AutonomyRunStepAsync`, `AutonomyPlanByLeadAsync`), `PlanFile.cs`,
`Autonomy.cs` (`NamedDocuments`, `ReadDocuments`, `ParseSplit`) and their tests
(`OrchestratorWorkTests`, `OrchestratorAutonomyTests`, `PlanFileTests`) for the fakes to reuse
(fake `AskModel`, fake `IPlanGit`, isolated notebooks).

**Assumptions decided without interview.**

- The gate sits at approval, not at start: only then are the proposed slices known, and approval
  is where work launches.
- A missing or broken judgement lets the work go on as one piece, with a note, and is recorded as
  `unassessed`. It is never stored as `fits`. Blocking all work when the lead fails would be worse
  than today, and 74a only advises.
- The thresholds (3 areas, 20 files, 10 steps, 15 cases) only check that a `too-big` verdict
  agrees with the evidence; the lead's verdict decides. A lead that says `fits` is not overruled.
- In 74a, the owner's way forward after a stop is to start a goal for one part (the message
  quotes one). A changed goal has a new ID and is judged again. The override is 74c.
- The `OwnerMessage` stays English in 74a, like the other `Note` texts; 74c localizes the card.
- Branch names come from Planwharf, never from the lead.

## Check

### 74a acceptance cases (portable)

Every case uses `Directory.CreateTempSubdirectory`, `Path.Combine`, a fake `AskModel`, a fake
`IPlanGit` and an isolated notebook and orchestrator store. No real provider, `gh`, git remote or
personal project is used. Paths are resolved as rule 10 says. Do not compare whole files that a
checkout could rewrite with other line endings; build the CRLF inputs in the test.

`GoalSplittingTests.cs`:

1. `GoalId` is stable for the same goal with `\n`, `\r\n`, extra spaces and leading/trailing white
   space. It differs for different goals. It matches `^g-[0-9a-f]{12}$`, and is `""` for an empty goal.
2. `PartBranch`: a valid goal branch gives `<branch>-part-2`. An invalid one (`..`, `//`, a trailing
   `/` or `.lock`, a space, more than 120 characters with the suffix) gives
   `planwharf/<goalId>-part-2`. `ValidBranch` agrees with these.
3. `CountCases` counts the numbered items under "Check"/"Acceptance cases" headings, ignores numbered
   items under other headings, and handles `\r\n`. `Measure` sums over documents and lists their paths.
4. `ParseAssessment` `fits`: one assessment with no parts, the evidence copied, and `Cases` =
   max(lead, measured).
5. `ParseAssessment` `too-big` with 3 valid parts: the IDs, branches, 1-based dependencies, `suggested`
   status, `/` separators and `AssessedAt` from the context are right.
6. Problems (each gives `Ok == false` with a non-empty `Problem`): no JSON; invalid JSON; unknown
   verdict; a missing or negative count; a count over `MaxCount`; `too-big` under every threshold;
   1 part; 7 parts; an empty title; a duplicate title; no files; an absolute path, a `C:\` path, a
   `\\server` path; a `..` segment; NUL; more than `MaxScope` files; a dependency on a later or the
   same part; part 1 with a dependency; a duplicate dependency; a non-integer index.
7. Text bounds: an over-long detail and `why` are clipped, and an over-long title is a problem.
8. `AssessPrompt` holds the goal, the document paths, the proposed slice titles, the measured
   cases and the JSON shape sentence. `OwnerMessage` holds "Too big for one pull request", "Nothing
   was started", every part's title and branch, and the `plan.md` sentence matching `saved`. It is at
   most 1 900 characters for 6 long parts.

`PlanFileTests.cs` (extend):

9. A legacy plan with no `## Parts` goes through `Parse` → `Render` and `WritePlan` with the same goal
   exactly as before (byte-compare with today's expected output).
10. `WriteParts` on a plan with steps, ticked steps with commits, and a `## Done` text inserts
    `## Parts` before `## Rules`. Everything else is byte-identical, and `ParseParts` gives the
    assessment back. A second `WriteParts` replaces the section and leaves one section.
11. CRLF: on a `\r\n` plan, `WriteParts` keeps `\r\n` in the other sections and uses it for the new
    lines; `Parse` reads `PartsText` from both forms.
12. `WriteParts` returns false and leaves the file byte-identical when `plan.md` is missing, or when
    its goal differs.
13. `WritePlan` with the same goal (new steps, `PartsText` null) keeps `## Parts` verbatim, even when
    malformed. `TickStep` (by title, by role, and the fallback) never changes a `## Parts` line.
    `Finish` keeps the section. A new goal archives the old plan, with its parts, in
    `.planwharf/done/` and drops `## Parts`.

`OrchestratorGoalSplittingTests.cs` (fake lead, fake execution, isolated notebooks):

14. **Small goal.** The lead says `fits`, and `ApproveAsync` approves as today. Count SubTasks and
    dispatches against the same test without the gate (fake `AskModel` absent → step 1).
    `plan.md` has no `## Parts`, and `row.goalSize.verdict` is `fits`.
15. **Oversized goal, manual.** `ApproveAsync` returns `Ok == false` with the owner message. Zero
    workers are dispatched (fake execution count 0), and the MegaTask stays `PROPOSED`.
    `plan.md` holds the suggested parts; the row holds `too-big`, the goal ID, the task ID and
    `partsWritten: true`. The log has exactly one note.
16. **Oversized goal, autonomy.** The `approve` step stops with `GOAL_TOO_BIG`; `Bridge.Approve` is
    not called and `settings.approved` lacks the MegaTask. Later `AutonomyTickAsync` calls make no
    lead call and no launch.
17. **One builder.** With a roster of one builder (the worker split's "fewer than two models"
    return), an oversized goal still stops with zero launches, and a small one proceeds.
18. **Gold.** A task with `goldModel` `{id: "claude:claude-opus-5-5"}`: oversized → stop with zero
    launches. Small → approved with every worker SubTask's `assignedModelId` exactly the Gold ID. The
    size question goes to the lead model; no model is put in the place of another.
19. **Invalid or missing judgement.** A reply with no JSON twice, a `too-big` without evidence twice,
    an `AskModel` that throws, a lead `Failure`: two rounds at most (one for a `Failure`). The row
    says `unassessed` with the problem, there is one "could not judge" note, and the work proceeds as
    in case 14. It is never recorded as `fits`.
20. **Stale goal.** While the fake lead is answering, the test changes the goal (new revision), or
    replaces the running task, or stops the MegaTask (`StopAsync`). The result is dropped: `plan.md`
    and `row.goalSize` are unchanged and nothing launches. The next call judges the new goal.
21. **Duplicate ticks.** Two concurrent `ApproveAsync` calls, or an autonomy tick during a manual
    approval, cause one lead call. The other caller waits without launching. A repeated approval
    after a stop makes no lead call and no second note, and `plan.md` is byte-identical.
22. **Restart.** A new `Orchestrator` over the saved store and notebook keeps the stop with no lead
    call. A store without `goalSize` (or with `version` 2) judges once again.
23. **Cancellation.** A cancelled token during the lead call records nothing and launches nothing.
24. **Another project.** Two projects with different folders: an oversized judgement for project A
    writes only A's `plan.md`; B's stays byte-identical, and B's approval is not affected.
25. **Not gated.** A research job, a detached MegaTask and the resume of an approved MegaTask make no
    size call.

**Commands for the build workers (not run for this sheet):**

```
dotnet build native/Planwharf.Engine
dotnet test native/Planwharf.Engine.Tests --filter "FullyQualifiedName~GoalSplitting|FullyQualifiedName~PlanFileTests"
dotnet test native/Planwharf.Engine.Tests
git diff --check
```

All must pass with no warning (the engine treats warnings as errors).

**Commands actually run while writing this sheet:** `git status --short --branch`, `git rev-parse HEAD`
(`8533a130bb4c72d60ca9a95aea196399141a5b8b`), `git branch --show-current`
(`planwharf/take-job-74-from-refreshed-origin-main-s`), `git worktree list`, reads of the documents
and source files named above, `python3 .agents/check-updates.py`, and `git diff --check`. The skill
check reported upstream updates for ECC (`security-review`, `accessibility`) and the listed Matt
Pocock skills; it reported no local-difference warning. No build or test was run for this
documentation slice, and no skill updates were installed.

## Files you may change

- **This sheet's slice:** only this file.
- **74a assessment worker:** `native/Planwharf.Engine/GoalSplitting.cs`, `native/Planwharf.Engine/PlanFile.cs`,
  `native/Planwharf.Engine.Tests/GoalSplittingTests.cs`, `native/Planwharf.Engine.Tests/PlanFileTests.cs`.
- **74a runtime worker:** `native/Planwharf.Engine/Orchestrator.GoalSplitting.cs`,
  `native/Planwharf.Engine/Orchestrator.Work.cs`, `native/Planwharf.Engine/Orchestrator.Autonomy.cs`,
  `native/Planwharf.Engine.Tests/OrchestratorGoalSplittingTests.cs`; `OrchestratorJobBuilding.cs`
  only if a test seam is strictly needed.
- **74a integration:** project files only if strictly needed, `native/porting/jobs/74a-validation.md`,
  `docs/NEXT-WORK.md`, `docs/BUILT-WITH-PLANWHARF.md`, `docs/PROJECT-AUTONOMY.md`, `.planwharf/plan.md`.

Not the JavaScript, not the native UI (74c), not `Strings.cs` (74c), not `Execution.cs` (74b), not
`PrPanel.cs`, `Phone.cs` or `WorkAlerts.cs` (74d), and no new dependency.

## Hand over

Integration records in `docs/NEXT-WORK.md` four rows right after 74: 74a
`feat/split-big-goals-assess` (built in this run, **verification pending** until the Verify step's
evidence exists), and 74b `feat/split-big-goals-first-part`, 74c `feat/split-big-goals-card`
and 74d `feat/split-big-goals-continue`, all "To do". Row 74 stays incomplete until 74d is
merged. 74a is described as an advisory safeguard, not automatic splitting. Commit on the
existing work branch; do not push or merge.
