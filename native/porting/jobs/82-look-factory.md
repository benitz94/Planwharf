# Job 82 (new look, section 3): the Factory assembly line

**Goal.** Implement section 3 of [the new look](../../../docs/design/new-look/NEW-LOOK.md): a project-scoped assembly line with live job chips, the reviews actually chosen by risk, and answerable grill questions on the right. Use [the prototype](../../../docs/design/new-look/prototype.html) (`.fac`, its SVG, `.fside`, `.q`, `.chips`, `.in`) for composition and wording, and native `Palette.*` brushes for colours. Follow the concise delivery structure of [job 04](04-briefing-refusals-autonomy.md) and the projection, interaction and evidence discipline of [job 80](80-look-chat.md).

**Status.** Part 1 is the specification only. All APIs and behavior described as **proposed** or **required** below belong to parts 2–5; the source trace describes inspected code, not executed tests. No implementation build, code test or screenshot capture is claimed by this part.

## PR #436 prerequisite gate

Read-only observation on **30 December 2026, 14:02 UTC**: [PR #436](https://github.com/benitz94/Planwharf/pull/436) is **OPEN**, **MERGEABLE**, **CLEAN**, with `mergedAt: null`, base branch `main`, and head `planwharf/build-job-80d-part-3-from-refreshed-orig` at **`c89906ddc5e6888a8e473f7ade19a344c6c0a51f`**. `gh pr view 436` reported all four checks **COMPLETED / SUCCESS**: `build (windows-latest, win-x64)`, `build (ubuntu-latest, linux-x64)`, `offline`, `windows-launcher`. The [Native app run](https://github.com/benitz94/Planwharf/actions/runs/52753868001) records PR base **`5e04880a159c49259487d53e9cf343bea2b73683`**, not the inspected `origin/main` **`4dc1bde998923c22fceb246eea552cd4101ab6b3`**. These checks do not prove the combined result on `4dc1bde`.

- Part 1 stays on **`feat/look-factory-part-1`**, based on `4dc1bde`. Write and commit this sheet now; do not wait for, merge, or push #436. `MainWindow.Factory.cs` is absent from inspected `origin/main`; inspect its PR version read-only with `git show`, never copy the old branch wholesale over newer main changes.
- **Before implementation parts 2–5 begin**, #436 must be merged into `origin/main`. Recheck its merged state, refresh origin, and verify that the merged baseline contains its Factory navigation and destination. Record the actual merge/base commits in the later validation record. An open clean PR does not satisfy this gate.
- For an unsplit job, the parent branch is `feat/look-factory`, created from refreshed `origin/main` after that gate. For a Planwharf split goal, stay on the assigned part branch, including `feat/look-factory-part-N`; do not switch to the parent branch. This explicit split-goal rule takes precedence over the generic branch instruction in [NEXT-WORK](../../../docs/NEXT-WORK.md), rules 1–10. Each later part has its own reviewable commit/PR; this sheet does not authorize pushing or merging.

## Part boundaries

| Part | Deliverable | Completion boundary |
|---|---|---|
| **1** | This specification, source trace, proposed types, EN/IT table, acceptance and test matrix. | Only `native/porting/jobs/82-look-factory.md` changes; documentation checks and local commit. |
| **2** | Contained file inputs, pure Factory projection, additive types and EN/IT strings, projection/localization tests. | No assembly-line renderer or answer controls yet. Preserve existing pipeline consumers. |
| **3** | Assembly-line renderer, dynamic review lanes, stacked clickable job chips and minimal Talk handoff; UI/navigation tests. | Keep 80d navigation, loading/error states and stale-load protection. |
| **4** | Right-hand grill panel, shared 80b action guards extended to inbox questions, question/summary UI tests. | Address the narrow pipeline answer/delegate gaps below with engine regressions before claiming durable answers. |
| **5** | Synthetic EN/IT wide/narrow captures, visual inspection, validation record and progress documentation. | Record only observed results; update NEXT-WORK/new-look status after preceding parts are integrated and verified. |

Excluded: **job 83 Home**, **job 84 mascot**, **job 90 Repairs**, new chat services, routing/scheduling policy changes, broad engine rewrites and unrelated fixes. An arrow in this view does not implement a new engine transition. Part 1 changes no progress page, prototype, image or code file.

## Before you start

Read [AGENTS.md](../../../AGENTS.md), [porting rules](../README.md), NEXT-WORK rules 1–10 and entries 80/80d/82, new-look sections 1–3, prototype Factory markup, job 04 and job 80 completely. Read the source files in the trace below and the merged #436 diff before implementing a later part. Preserve personal notebook data, other workers' changes and historical raw evidence. Validate with isolated notebooks, fixed fixtures and fake APIs/providers; inspection or screenshots must not dispatch projects.

## Verified codebase trace

### Current projections and contained reads

Sources: [PipelineView.cs](../../Planwharf.Native/Core/PipelineView.cs), [FactoryView.cs](../../Planwharf.Native/Core/FactoryView.cs), [Palette.cs](../../Planwharf.Native/Palette.cs), [Look.cs](../../Planwharf.Native/Look.cs).

- `PipelineStageNames.All` has **seven** entries: `Request`, `Questions`, `Spec and tests`, `Build ⇄ Review`, `Checks`, `Pull request`, `Merged`. `BuildStageStrip` combines build/gating/reviewing and uses index-based completed/active/future stages. This is not section 3's graph. Keep it compatible for other callers; the Factory graph is an additive projection, not a renaming of the shared seven stages.
- `PipelineViews.ReadProjectView(attemptsRoot, projectId, settings)` resolves `attemptsRoot/pipeline/<projectId>/jobs/<jobId>` using `Path.Combine`. It validates rooted attempts paths, `AcceptanceGate.SafeId(projectId)`, `PipelineBuild.SafeJobId(jobId)`, lexical containment (`IsPathInside`, Windows case-insensitive comparison), and final symlink targets (`IsLinkTargetContained`) for pipeline/project/jobs/job directories. It skips mismatched `job.json.projectId` and unusable job files; directories are sorted by job ID, ordinal-ignore-case.
- Exact current file inputs: project-level **`schedule.json`** via `PipelineRun.LoadSchedule` after a containment check; per-job **`job.json`**, **`intake.json`**, **`revisions/1/acceptance.json`**, **`routing.json`**, **`pull-request.json`**, **`merge.json`**, **`revisions/1/spec.json`** falling back to **`spec.json`**. Stage JSON reads use `TryLoadContainedJson`, checking every intermediate directory and final file against the job container before `TryLoadJson`. Do not call the public unrestricted `TryLoadJson(path)` directly for new Factory paths.
- `PipelineJobRow` exposes status as `Stage`, title, elapsed/tokens/quota display, decision/action flags, summary-only `StageDetails`, and optional seven-stage `Strip`. It does **not** expose raw risk flags, chosen/skipped lanes, questions, PR number or concurrency cap. `PipelineProjectView` has `ProjectId`, `Jobs`, `Explainer`. Add typed data at this read boundary; do not parse `StageDetails.Summary` or localized display strings back into structure.
- `FactoryViews.Project(PipelineProjectView)` produces `FactoryProjectState` and `FactoryJobItem`. Current `IsDone` includes **merged, dropped, completed**; it must not be used as the new green-chip predicate. Only `merged` is green under this sheet. `FactoryLoader` validates project IDs, calls `/api/app` for an absolute `attemptsDir`, validates containment, and calls the injected reader. Its incrementing sequence and `IsSuperseded` checks after the API read and file read prevent older loads winning; cancellation propagates and errors become `Unavailable`.
- `Palette.Apply` supplies dark/light brushes and optional accent overrides. `Look.ProviderColour` supports recorded providers and a neutral unknown fallback. `Look.Badge` is a noninteractive border; a clickable chip needs a native focusable button. Reuse `Look.Card`, `Look.Button`, `Look.Section`; `Section` tints only its heading unless the caller also sets the actual outer border/fill.

### Engine records and routing

Sources: [PipelineIntake.cs](../../Planwharf.Engine/PipelineIntake.cs), [PipelineBuild.cs](../../Planwharf.Engine/PipelineBuild.cs), [PipelineRun.cs](../../Planwharf.Engine/PipelineRun.cs).

- `job.json` starts with `summary`, then `id`, `projectId`, `status`, `source`; intake stores `leadModelId`, `leadProvider`, `risk`, `riskReason`, boolean `touchesInterface`/`touchesSecurity`, worth/rejection/scope fields, `questions`, revision/snapshot/manifest/base fields, drift, `reportedTimeMs`, `tokens`, `quota`. Build/run add `awaitingOwnerReason`, `awaitingOwnerLane`, task/round/return fields, worktree/branch and error fields. `summary` is the chip title, with job ID fallback.
- Intake questions are in **`job.json.questions`**, initially `{ id, text, answer }`; `IntakeQuestion` has no typed suggestion/options. Optional raw `suggestion`, `breaks`, `options`/`choices`, attribution and timestamps can exist in store snapshots and must survive projection. Intake actually writes **`waiting`**, **`rejected`**, **`withdrawn`** as well as requested table statuses; handle those explicitly below. There is no required `questions.json` file.
- Native intake writes **`spec.md`**, proposed **`acceptance.json`**, then on approval freezes **`revisions/<revision>/spec.md`**, **`acceptance.json`**, **`approval.json`**, and root approval/manifest records. Acceptance schema: `summary`, `schema: 1`, `jobId`, `specRevision`, `baseCommit`, `checks[]` (`id`, purpose, executable/arguments/workingDirectory, timeout/expected exit/result, shell/trust/assertion/hash fields). Approval carries revision, hash, base, approvedBy/At, shellChecks. The current view's legacy `spec.json` lookups do not prove such a JSON spec is produced by intake; do not require a fabricated spec file or execute checks from a view.
- `ValidRisks = ["low", "medium", "high"]`; `ValidateRiskAndParts` rejects absent/invalid risk and non-boolean touch flags with `invalid risk`. `AllLanes = ["builder", "reviewer-code", "reviewer-interface", "reviewer-security"]`. `RequiredLanes` always includes builder/code; interface/security depend on their respective flags. Risk picks the table row/model, not a hard-coded review count.
- `RouteJob` writes **`routing.json`**: `summary`, `jobId`, `risk`, `touchesInterface`, `touchesSecurity`, `maxReviewRounds`, `maxGateReturns`, **`chosen`** (`lane -> { providerId, modelId, weight }`), **`skippedLanes`** (lane strings), **`dropped`** (`lane -> [{ providerId, modelId, reason }]`), **`rowsUsed`** (`[{ risk, lane, candidates: [{ providerId, modelId, weight }] }]`). Default round/return limits are **2**, not the older strip's display fallback 3. Routing is frozen once the first builder starts, but engine quota-switch/extra-round paths can update recorded choices/limits; reread recorded values. The view never calls `RouteJob`, switches models or writes the snapshot.
- `pull-request.json` is `{ summary, url, number, headBranch, headSha }`, or JSON **null** for `ready-local` (no linked repository). Do not rely solely on the older strip's `job.json.pullRequestNumber`. `merge.json` is `{ summary, jobId, pullRequestNumber, sha, method, mergedAt }`. Neither an open PR nor passing tests means merged.
- `schedule.json` is `{ summary, schema, projectId, updatedAt, running: [{ jobId, modelId, providerId, status, startedAt, worktreePath }], waiting: [{ jobId, reason, summary, modelId, createdAt }] }`. **Verified gap:** `ScheduleRecord`/writer do not persist a concurrency cap. `PipelineRunSettings.MaxConcurrentJobs` is separate. A missing cap must stay unknown; do not infer 3 from the prototype, running count, or waiting slots. An optional recorded `maxConcurrentJobs` can be read under the proposed contract below without changing the engine schema/writer.

### Inbox and existing decision routes: verified gaps

Sources: [OrchestratorState.cs](../../Planwharf.Engine/OrchestratorState.cs), [Orchestrator.Autonomy.cs](../../Planwharf.Engine/Orchestrator.Autonomy.cs), [MainWindow.Chat.cs](../../Planwharf.Native/MainWindow.Chat.cs), [MainWindow.cs](../../Planwharf.Native/MainWindow.cs).

- `DecisionsFromStore` merges execution decisions and `Store.pipelineJobs[*].questions`, deep-cloning each question into `Raw`, replacing its ID with **`pipeline:<jobId>:<qId>`**, and adding `projectId`, `projectName`, `workId` (job ID), `workTitle`, `isPipeline: true`, `stepStarted`. It preserves optional raw options/choices. It sorts breaking questions first, then descending answeredAt/at (with job updatedAt/createdAt/clock fallbacks), and separates answered/open. A legacy `decisionsInbox` fallback applies only when both backing collections are empty.
- The Factory question source is **`snapshot.decisionsInbox.open`**, not the selected row's `openDecisions` (execution/current-work only) and not filesystem `questions` used as an alternate action store. No new IDs are minted. `DecisionRecord` has `Id`, `Text`, `ProjectId`, `Suggestion`, `Breaks`, `Answer`, `Raw`, **no typed Choices property**.
- `AnswerDecision`/`DelegateDecision` route `pipeline:` IDs directly to `AutonomyAnswerPipelineDecision`/`AutonomyDelegatePipelineDecision`. Both split the ID into three parts and find jobs **by job ID only**, without checking the supplied `projectId`; both mutate the question in memory and return `ok: true`. Neither helper nor these pipeline early-return branches calls **`Persist()`**, resumes intake, or saves `job.json` through `PipelineIntake.AnswerQuestion`.
- Pipeline answer currently stores the original answer when `answer.Trim()` is nonempty, otherwise `yes`; it **does not resolve `accepted`** to the suggestion and does not reliably trim stored text. Pipeline delegation stores a truthy suggestion or `yes` and `answeredBy = "Decided by <leadLabel>"`, with no answered timestamp/persistence call in this path. Execution decision behavior must not be presented as proof of pipeline behavior.
- **Required part-4 integration gate:** isolated engine tests must prove project/job/question matching, trimmed answer storage, exact `accepted` suggestion resolution, appropriate delegation attribution/default, rejection without mutation, and persistence/reload of the pipeline store. Make only the narrow helper/entrypoint corrections and `Persist()` integration needed for these routes. Record separately whether disk-intake resumption exists; do not claim writing the store advances file-based jobs. The UI always uses the existing routes, never patches store/files or substitutes a suggestion/delegation locally. If more engine work is needed, record it as an explicit dependency before enabling/claiming complete actions; no unrelated engine rewrite is authorized.
- Job 80b already supplies `decisionPending`, `decisionDraft`, `decisionError`, `decisionCompleted`, retry focus, `RunDecisionActionAsync`, queued read-only refresh and generation guards. **Gap:** `ProtectCompletedDecisions`/`ConfirmCompletedDecisions` currently inspect only project-row `openDecisions`, not inbox pipeline questions. Extend equivalent protection to `decisionsInbox.open`; blindly reusing those methods would let stale questions reappear or clear their completion marker too soon.

### PR #436 destination baseline (read-only, not yet on inspected main)

`git show planwharf/build-job-80d-part-3-from-refreshed-orig:native/Planwharf.Native/MainWindow.Factory.cs` and the two-dot diff of `Core/FactoryView.cs`/`MainWindow.cs` show:

- `MainWindow.Factory.cs` adds `viewMode` (`talk`/`factory`), `OpenTalk()`/`OpenFactory()`, focusable `FactoryNavTalk`/`FactoryNavFactory` toggles, loading/empty/ready/unavailable states, Check again and the existing pipeline panel/explainer. It does not add the new assembly line or grill column.
- `OpenTalk` reveals `middle` and hides the Factory; `OpenFactory` reverses visibility, updates toggles and starts a load when necessary. These are **view navigation**, distinct from Talk/Plan execution policy. Opening/clicking a chip must never start work or change execution policy.
- `OnFactoryProjectChanged` increments generation, cancels/disposes the prior load and clears loaded project/state/signature. `LoadFactoryAsync` captures generation/project/token, checks closed/current project/loaded project/superseded-load result before painting. Preserve this alongside `FactoryLoader`'s sequence guard, including API replacement, closing and removed-project cases.
- `FactoryProjectState` gains optional `PipelineView` and `FactoryViews.Project` retains it. `FactoryPipeline` reuses `RenderPipelinePanel` with mutation actions disabled and decision navigation opening the Decisions side panel. `FitFactoryContent` wraps TextBlocks/horizontal StackPanels, disables horizontal scrolling and recursively fits panels/decorators/content controls. Retain its no-clipping behavior for fallback content; it is not the final responsive graph algorithm.
- MainWindow integrates Factory with Connect, window recreation, project selection/removal/creation and Render. The two-dot diff also includes reversals of newer unrelated main fixes because #436's base is older. Recheck the **merged** baseline; preserve main's current cross-project action messages and check-outcome behavior rather than replaying that diff.

## Contract: assembly-line stage graph

The Factory has stable node IDs **`requests`, `questions`, `specification`, `builds`, `tests`, `reviews`, `approve`, `pull-request`, `you-decide`**. These are proposed view IDs, not engine statuses. Lay them out in this logical left-to-right order, allowing wrapping at narrow widths. Reviews is a container with dynamic lane rows. Pull request and You decide are two terminal branches of Approve; merged jobs remain at Pull request with a Done label, rather than inventing a tenth stage.

Solid arrows: Requests → Questions → Specification → Builds → Tests → Reviews → Approve; **Approve → Pull request (`ok`)**, **Approve → You decide (`doubt`)**. Show Questions' hint **“unclear? asks you”**. Dashed, labelled return arrows: **Tests → Builds** (“tests failed: back to the builder”), **Reviews → Builds** (“changes: the same builder corrects”). Builds ⇄ Tests expresses the test loop, separately from the review loop. Draw arrows beneath controls with noninteractive native geometry and expose an equivalent readable graph description. Do not copy the prototype SVG as an inaccessible bitmap or infer success from arrows.

The graph is a read-only explanation of engine evidence, not a new approve-model or gate. There is no `approve` engine status: post-review `syncing` is projected there, with actual wording. Pre-build spec approval remains at Specification. Returning to Builds is shown only when recorded status/counters show it; never animate an invented run or assert unrecorded past stages passed.

### Status-to-node/chip/plain-text mapping (required projection)

Normalize status by trim + invariant lowercase without changing source. **P** = in progress (accent); **W** = waits for you (warn); **D** = done (good); **N** = neutral inactive. The text below is a translation key/template unless explicitly raw detail. The graph node and chip state are separate: paused work need not move to a fake later engine stage.

| `job.json.status` | Node | Chip | Plain text |
|---|---|---|---|
| `queued` | Requests | P | Queued for intake |
| `intake` | Requests | P | Evaluating request |
| `waiting` (actual intake), `waiting-questions`, `questions` | Questions | W | Awaiting answers to questions |
| `specifying` | Specification | P | Specifying tasks and acceptance tests |
| `awaiting-approval` | Specification | W | Spec and tests ready for approval |
| `approved` | Builds | P | Approved, waiting to build; use `Approved, waiting to build ({0})` for recorded schedule reason |
| `routing` | Builds | P | Routing builder and reviewer |
| `building` | Builds | P | Building task {0} of {1}; optionally recorded builder model, never a fabricated one |
| `gating` | Tests | P | Acceptance gate is checking task {0} of {1} |
| `reviewing` | Reviews | P | Reviewing task {0} of {1}; show actual lane/model when recorded, otherwise no invented current lane |
| `syncing` | Approve | P | Syncing changes with main (includes post-sync gate; no separate persisted status proves its phase) |
| `ready-local` | You decide | W | Needs you: merge locally or push; show Checks passed on local branch plus the recorded no-repository reason |
| `opening-pr` | Pull request | P | Opening pull request; recorded push error is detail, never a successful PR |
| `pull-request` | Pull request | W by default | Pull request #{0} open / Pull request open; Needs you: merge pull request |
| `merging` | Pull request | P | Merging pull request into main |
| `merged` | Pull request | D | Merged into main |
| `awaiting-owner` | See reason table | W | Needs you, with reason-specific text below |
| `dropped` | Requests | N | Job dropped; no active connector/checkmark |
| `stopped` | Requests | N | Job stopped; no active connector/checkmark |
| `rejected` | Requests | N | Request rejected; recorded rejection reason as detail |
| `withdrawn` | Requests | N | Request withdrawn |
| `unknown`, empty, unrecognized (including legacy `completed`) | Requests | N | Unknown; include non-blank raw status as secondary text, never imply done |

Only explicit `PipelineRunSettings.MergeLowRisk == true` **and** valid recorded `risk == low` allow a `pull-request` chip to be P rather than W. Unknown settings stay W; missing routing does not imply an auto-merge policy. Scheduled `cap`, quota/model-busy/collision reasons are recorded waiting detail on `approved`, not evidence of an owner question; keep P as queued work without a running animation.

### `awaiting-owner` reasons

Match exact normalized known reasons first, then compatibility aliases, then the generic row. These rows cover all assignments in the inspected Build/Run code, including open-ended forge errors. All chips are **W**; You decide is the escalation branch, with the originating stage named in detail when known.

| `awaitingOwnerReason` | Node | Plain text |
|---|---|---|
| `invalid risk` | You decide | Needs you: {0}, reason = Invalid risk or part flags |
| `no-row` | You decide | Needs you: {0}, reason = No routing row for {0} (recorded awaitingOwnerLane or Unknown) |
| `no eligible model` | You decide | Needs you: {0}, reason = No eligible model for {0} (recorded lane or Unknown) |
| `branch-name` | You decide | Needs you: {0}, reason = Invalid job branch name |
| `builder-quota` | Builds | Needs you: builder quota exhausted |
| `reviewer-quota` | Reviews | Needs you: reviewer quota exhausted |
| `gate-not-ported` | You decide | Needs you: {0}, reason = Acceptance gate unavailable (can arise before review or after sync) |
| `gate-returns` | Tests | Needs you: acceptance gate failed repeatedly |
| `review-rounds` | Reviews | Needs you: review rounds limit reached |
| `merge conflict` | You decide | Needs you: {0}, reason = Conflict with main |
| `post-sync gate failed` | You decide | Needs you: {0}, reason = Checks failed after syncing with main |
| `no linked GitHub repository` (normally accompanies `ready-local`) | You decide | Needs you: merge locally or push |
| `unexpected-pr` | You decide | Needs you: {0}, reason = An unexpected pull request already exists |
| `Failed to open PR` or arbitrary `openPrErr` | You decide | Needs you: {0}, known fallback = Could not open pull request; otherwise preserve recorded reason |
| `merge-failed` | Pull request | Needs you: merge failed ({0}); recorded mergeError or reason, with no automatic retry |
| `dirty-worktree` | You decide | Needs you: {0}, reason = Work folder has unsaved changes; do not label it merged from a leftover merge record |
| Legacy reason containing `question` | Questions | Needs you: answer author questions |
| Legacy reason containing `spec` or `approval` | Specification | Needs you: approve spec and tests |
| Legacy `quota` / `unread-quota` | You decide | Needs you: {0}, recorded reason; never falsely call it reviewer quota |
| Missing, unknown or future reason | You decide | Needs you / Needs you: {0}, preserving non-blank raw reason as detail |

`wrong-head`, `not-mergeable`, `cleanup-failed`, `routing-missing`, `routing-unreadable`, `reviewer-lane-missing`, `reviewer-model-missing`, `model-busy`, `cap`, `invalid-cap`, `worktree-collision`, `branch-collision` are observed return/schedule reasons, **not all persisted awaitingOwnerReason assignments**. If supplied as such by a future/synthetic record, use the generic W/You decide fallback. Do not guess stages by broad `Contains("merge")`/`Contains("quota")` checks.

## Contract: dynamic risk-chosen review lanes

Read `routing.json` through the contained reader. The **builder** belongs at Builds, and the three reviewer lanes belong inside Reviews in `AllLanes` order. Do not choose models in the UI or derive lanes from words such as “security” in a title.

| Lane | Required when a coherent routing snapshot exists | Rendering |
|---|---|---|
| `builder` | Always | Recorded `chosen.builder` model/provider beside Builds; not a fourth review |
| `reviewer-code` | Always | Code, chosen model/provider |
| `reviewer-interface` | `touchesInterface == true` | Interface, chosen model/provider; otherwise dashed/muted “not needed” |
| `reviewer-security` | `touchesSecurity == true` | Security, chosen model/provider; otherwise dashed/muted “not needed” |

- Validate `jobId` against the containing job when present; `risk` must be low/medium/high and touch flags genuine booleans. A coherent snapshot has required chosen lanes and optional lanes consistently listed in `skippedLanes` when false. Display exactly those recorded chosen providers/models, using `Look.ProviderColour(providerId)` dots and readable provider text. Resolve display labels through the snapshot model catalog by exact model ID if available; otherwise show the ID. Never substitute the live lead/team choice, guessed provider or the old strip's `Gemini` fallback.
- Render lanes recorded in `skippedLanes` with dashed border, muted text and **“not needed”**, with no model, progress spinner or passed tick. A skipped lane is not a successful review. Conflicting evidence (e.g. true touch flag and skipped lane, false flag and chosen lane, code/builder skipped, absent required chosen entry) produces an **Unknown** route/lane with a localized unavailable cue, not an apparently active or safely skipped lane. Unknown/future lane names are ignored as unsupported, not rendered as required reviews. Do not coerce strings like `"false"` to booleans.
- If missing before routing: **Routing not recorded**, no claimed chosen models or unnecessary lanes. If unreadable/malformed/inconsistent after routing: **Routing unavailable**, neutral unknown rows, while the job's independently known stage/chip still renders. Neither case may crash, suppress the job, infer one/three reviews solely from risk, or assert “not needed” from missing flags. Valid independent lanes may remain visible if their evidence is unambiguous; never mark an invalid lane chosen/skipped.
- Risk controls engine table selection; both flags independently control the lane set. Even low risk with both flags true has three reviews. Show per-job risk/route information with job ID/title labels inside Reviews when jobs differ; a shared graph must not borrow job A's roster/model for B or suggest a union of reviews was assigned to every job. Each job has exactly one actionable stage chip; supporting lane rows are not duplicate job chips.
- `dropped` lists rejected **candidates**, not skipped lanes or dropped jobs; keep candidate reasons in optional diagnostics/details, not as active assignments. Preserve `rowsUsed`, `maxReviewRounds`, `maxGateReturns` and unknown source fields. Recorded round/return counts may annotate the dashed loops; missing counters stay unreported, never inferred from the number of refreshes. Projection/rendering never freezes, repairs or writes any snapshot/file.

## Contract: job chips and metadata

| Meaning | Foreground/border | Fill | Non-colour cue |
|---|---|---|---|
| Waits for you | `Palette.Warn` (orange) | `Palette.WarnSoft` | `?` + Needs you + reason |
| In progress or queued | `Palette.Accent` (purple by default) | `Palette.AccentSoft` | `●` + In progress + actual stage text; only known running work may animate |
| Done, strictly `status == merged` | `Palette.Good` (green) | `Palette.GoodSoft` | `✓` + Merged into main |
| Dropped/stopped/rejected/withdrawn/unknown | `Palette.Muted` / `Palette.Line` | `Palette.Surface2` | `—` or `?` + explicit status; inactive, no success tick or running animation |

Use the **full brush contract** above, completing the truncated goal's `Palette.Accen` as `Palette.Accent` / `Palette.AccentSoft`. UI code must use `Palette.*`, **never prototype hex literals `#f59f00` / `#40c057`**. Dark/light themes, custom text ink and accent overrides must remain supported: an owner-selected green accent still means In progress when accompanied by its label/symbol, not merged. Provider dots use `Look.ProviderColour` and are visually distinct from status cues. Assert brush roles in tests, not one theme's numerical RGB values.

Use rounded native buttons with wrapping title, stage/state text and metadata; tooltip/accessibility name exposes the full text if visual truncation is needed. A `Look.Badge` alone is not a clickable control. Stack/wrap several chips per node in deterministic source job order with gaps and automatic stage height; do not overlap fixed SVG rectangles. Every visible job appears once, including inactive/unknown jobs. Empty stages remain quiet and labelled.

Metadata comes from evidence: `reportedTimeMs` through `PipelineViews.FormatDuration`, otherwise **time not reported**; question count from eligible open inbox questions matching `(projectId, jobId)`; PR number from contained `pull-request.json.number`, falling back to matching `merge.json.pullRequestNumber`, then a valid legacy `job.json.pullRequestNumber`. Accept only positive integers and matching job IDs where provided; do not parse `summary`/URL. Show `#N` only when recorded. Use singular/plural question keys, no fake zero for unreadable/unavailable inbox data. Unknown task count/round/model stays unreported; task/round prose is used only when its structured inputs exist, otherwise use new generic Building/Testing/Reviewing job strings below. Reported time is not wall-clock elapsed time and must not silently tick upward.

## Contract: clickable chip → Talk handoff

**Required new UI handoff**, not an existing per-job chat API:

1. Capture the chip's `(projectId, jobId, title)` when rendering. Before activation verify it is attached, still belongs to the rendered current project/load generation, and the owning project still exists in the current snapshot. A detached/stale A chip must not navigate B or resurrect a removed project.
2. Keep the owning project selected; if a deliberate programmatic entry opens a different existing project, run the same selection path as the project list (`KeepTeam`, select/use project team, invalidate thread/side state, notify project change). Never directly assign a new project ID while retaining another project's rows, drafts or team. A click on a current Factory chip normally needs no project change.
3. Store only an in-window **proposed** `FactoryChatTarget(ProjectId, JobId, Title)` context and call **`OpenTalk()`** from merged #436. Invalidate the thread signature. Do not call `SetChatModeAsync`, start work, submit a message or create an ask/session/decision. The existing project-level lead chat remains the chat surface; there is no `/jobs/<id>/chat` endpoint to invoke.
4. In `MainWindow.Chat.cs`, render a small **Viewing factory job: {0}** context marker (`title · jobId`) above the existing thread content. If an existing rendered item has an exact structured association with that job (e.g. a recorded `workId`/reference), bring that item into view and highlight it once. Otherwise scroll/focus the context marker itself; do not associate text by title search, fabricate timeline entries, or claim historical chat exists. This explicit marker is the minimum handoff even when ordinary thread projection has no per-job items.
5. Scope the target by project; clear it when switching to another project or dismissing it, and reject late scroll/highlight callbacks using project/target/generation checks. Include context in render invalidation and preserve the composer's unsent text and decision drafts. Focus the target once on intentional navigation, without submitting or automatically rewriting the input; routine refreshes preserve focus/scroll. Switching Talk/Factory alone remains read-only. Expose a localized Close action on the context marker.

## Contract: right-hand grill questions panel (`.fside`)

### Projection and answer values

- Read **only** `snapshot.decisionsInbox.open` for the selected project, retaining the engine's recorded order (breaking first as delivered). Require an exact matching non-blank `projectId`; a global inbox row with missing project ID does **not** inherit the current project. Skip a non-blank `answer`, blank/non-string `id` or `text`, malformed row, non-`pipeline:` ID, missing job/question ID segment, or a present `workId` inconsistent with the ID's job segment. Use the existing complete decision ID verbatim. Missing/false `isPipeline` does not override a valid `pipeline:` ID; ordinary execution decisions stay in their existing surfaces. Do not manufacture cards from titles or file questions when the inbox is empty.
- Copy text/suggestion/breaks/optional timestamp, original decision/project/job IDs and normalized choices into immutable values. Whitespace-only suggestion becomes empty; otherwise preserve its recorded text. Group under recorded job title (fall back to matching job summary/ID), preserving question order within each job and first job occurrence. Questions may precede a readable file job; show a job-ID-labelled group rather than dropping a valid inbox decision. An unavailable inbox is distinct from a confirmed empty array.
- **Recorded options, then choices:** examine `options` first. For a JSON array take **strings only**, trim, discard blanks and deduplicate ordinal-ignore-case, preserving first spelling/order. Use it if any usable strings remain; otherwise try `choices` the same way. Ignore nulls/numbers/booleans/objects/nested arrays and malformed arrays. Never split prose, suggestions, commas, slashes, newlines or “or”; `kind` cannot manufacture choices.
- With explicit normalized choices, show exactly one answer button per value and send that exact value; omit fallback Yes/No/Accept suggestion. Without explicit choices, offer localized **Yes**, **No** with wire values **`yes`**, **`no`**, and **Accept suggestion** with wire value **`accepted`** only when a non-blank suggestion exists. Always show **Suggestion: {0}** when present, including with explicit choices. Never translate recorded question/option/suggestion text.
- Every card always includes **Or write your answer** + **Send** (send trimmed custom text; blank text sends nothing) and **Let the lead decide**. Use **`api.AnswerDecisionAsync(pid, did, value)`** / **`api.DelegateDecisionAsync(pid, did)`**, existing `POST /api/decisions/answer` (`projectId, decisionId, answer`) / `POST /api/decisions/delegate` (`projectId, decisionId`). No new endpoint, ID or direct file/store write. Engine owns sentinel resolution, saved answers and attribution; the part-4 integration gate applies.

### 80b-parity action and refresh guards

Reuse/extract the existing 80b behavior with one state owner for a `(ProjectId, DecisionId)` tuple across Talk, Factory and re-rendered cards. Do not introduce a Factory-only lock that permits duplicate requests from another surface. Existing Decisions side-panel routing must remain compatible; any shared handler change must retain its captured IDs and attachment guards.

1. Save draft edits immediately, without rebuilding the card for each keystroke. Capture `pid`/`did` at render time. Before initiating an action require an attached/enabled control and current project. Acquire the pair's pending lock **synchronously before the first await**; competing answer/delegate/Send actions return without another request. Disable **all** that pair's controls, including input. Other pairs remain usable.
2. Reconstructed cards restore pending/draft/error state. A refresh that omits then reintroduces the question cannot clear it, re-enable controls, or submit anything. Keep errors as localized status keys plus detail, so language changes repaint correctly.
3. HTTP 400/500, transport failure or `{ ok: false }` is a failed save/delegation. Clear pending, retain the exact untrimmed draft and store **Could not save your answer. Try again.** with useful retry detail even while another project is open or the old card is detached. Invalidate/re-render the **current replacement** card, re-enable controls and restore retry focus only when appropriate. An old detached control is never the sole source of truth.
4. After confirmed success clear pending/draft/error for that pair, hide the card with a completion marker, invalidate Factory/thread signatures, and queue `RefreshAsync(readOnly: true, queueAfterCurrent: true)`. Only a newer read started after the save, inspecting **unfiltered inbox data**, may confirm removal and release the marker. A pre-save read released later must not resurrect the question or its cleared state. Extend generation protection to both snapshot inbox and separately loaded Decisions payloads; a missing project-row execution decision is not confirmation for a pipeline question.
5. A read/refresh failure after successful POST is a refresh problem, not an answer failure; retain completion protection, report read failure separately and never auto-resend. Missing/unavailable inbox data is not removal confirmation. Clone before filtering any caller-supplied snapshot; no mutation of original arrays to hide answered items.
6. On A → B → A while A is pending, restore A's disabled controls/draft. Completion/failure while on B updates A's stored state only; B's cards, drafts, errors and focus remain untouched even if IDs collide. Direct control writes additionally require `GetVisualRoot() != null`, matching captured project and a current generation. Project switches and window closure do not turn an old continuation into a new request.
7. The render signature includes language, project, job/decision IDs, full question and suggestion text, timestamp, breaks, **ordered complete option values**, pending state and **full** error status/detail, not lengths alone. Use unambiguous length-prefixed/structured encoding. Include stage/route/summary/context data in Factory invalidation. Equal-length edits must repaint. Preserve active input caret, focus and scroll across necessary refreshes without continuously following new activity.

### Renderer, summary and empty states

Use native `.q` equivalents through `Look.Section`/`Look.Card`: actual **Warn** border and **WarnSoft** fill even in plain section mode, a localized Grill questions heading, job label and recorded question. `breaks` adds **Could break something** with `Palette.Danger`/`DangerSoft`; it does not replace the orange card meaning. Wrap options/delegate with `WrapPanel`; custom answer uses a shrinking `Grid("*,Auto")` so Send stays visible. Suggestion/error/long choices wrap. A real error uses text and an appropriate live announcement, not colour alone. Disable answer controls when disconnected, retaining the draft for reconnection.

The footer shows the selected project's **{0} job / {0} jobs** (all projected jobs including inactive ones), optional **Maximum {0} jobs at once** only for a valid positive integer `schedule.json.maxConcurrentJobs`, otherwise **Concurrency limit not recorded**, plus **Click a job chip to open it in Talk.** Current schedule files have no cap; this optional read is a proposed tolerant extension, not an instruction to rewrite them. A present mismatched schedule projectId or malformed cap yields unknown; do not use the running count as the cap or promise worktree isolation from a picture alone.

With a confirmed empty inbox show **No open grill questions.**; with unavailable/malformed inbox show **Grill questions are unavailable.** and allow Check again. Loading/unavailable jobs retain #436 state messages; an empty job queue still shows the labelled graph/explanation and any valid open inbox questions. No question card or chip creates work during rendering/refresh.

## Proposed pure projection types and immutability

**These declarations do not exist on inspected main.** Add them in `Core/FactoryView.cs`, with optional additive input fields in `Core/PipelineView.cs`; equivalent naming is acceptable only if all fields/semantics and compatibility are preserved. Keep Avalonia controls/brushes, file I/O and API actions out of the pure projection.

```csharp
public enum FactoryNodeId
{
    Requests, Questions, Specification, Builds, Tests,
    Reviews, Approve, PullRequest, YouDecide
}
public enum FactoryChipState { WaitingForYou, InProgress, Done, Inactive }
public enum FactoryLaneState { Chosen, Skipped, Unknown }
public enum FactoryRouteStatus { NotRecorded, Ready, Unavailable }

public sealed record FactoryLaneView(
    string LaneId, string Label, FactoryLaneState State,
    string ModelId, string ProviderId);
public sealed record FactoryRouteView(
    FactoryRouteStatus Status, string? Risk,
    bool? TouchesInterface, bool? TouchesSecurity,
    int? MaxReviewRounds, int? MaxGateReturns,
    IReadOnlyList<FactoryLaneView> Lanes);

// Detached typed input, created only by the contained PipelineViews reader.
public sealed record FactoryJobFacts(
    string ProjectId, string JobId, string Status,
    string AwaitingOwnerReason, string AwaitingOwnerLane,
    string Risk, long? ReportedTimeMs, FactoryRouteView Route,
    int? PullRequestNumber, int? TaskIndex, int? TaskCount,
    int? CurrentRound, int? ReviewReturns, int? GateReturns);

public sealed record FactoryJobChip(
    string ProjectId, string JobId, string Title,
    FactoryNodeId Node, FactoryChipState State, string PlainWords,
    string ElapsedTimeDisplay, int? OpenQuestionCount,
    int? PullRequestNumber, FactoryRouteView Route);
public sealed record FactoryQuestionView(
    string ProjectId, string JobId, string DecisionId, string JobTitle,
    string Text, string Suggestion, bool Breaks,
    DateTimeOffset? At, IReadOnlyList<string> Choices);
public sealed record FactoryAssemblyLineView(
    string ProjectId, IReadOnlyList<FactoryJobChip> Jobs,
    IReadOnlyList<FactoryQuestionView> Questions,
    bool QuestionsAvailable, int? MaxConcurrentJobs);
public sealed record FactoryChatTarget(
    string ProjectId, string JobId, string Title);
```

Required proposed entry point on `FactoryViews`:

```csharp
public static FactoryAssemblyLineView AssemblyLine(
    PipelineProjectView view, JsonNode? snapshot, string language);
```

- Add `FactoryJobFacts? FactoryFacts = null` to the end of `PipelineJobRow`, and `int? RecordedMaxConcurrentJobs = null` to the end of `PipelineProjectView`, or equivalent optional properties preserving existing constructors. The contained reader fills facts/route/PR/task counters and validates optional schedule cap. Do not expose mutable input JSON through these new types. Keep `ReadProjectView`, old stage strip, `FactoryViews.Project`, and #436's `FactoryProjectState.PipelineView` usable. Reader facts retain raw risk/lane IDs and reported milliseconds; `AssemblyLine` localizes lane/risk labels and missing-time wording afresh for its language rather than retaining stale labels from a previous language.
- `AssemblyLine` is a data-only function of typed view, snapshot and explicit language. Read only the matching inbox rows/model labels; return detached immutable collections (read-only copies, not a mutable source list cast as `IReadOnlyList`). Format with the requested language/culture; do not change global language, read a wall clock, access disk/network or call the API. Equal input yields equal values/order. Invalid optional nodes/JSON types give explicit unknowns, not exceptions.
- Use facts' exact raw status/reason for the mapping and recorded `NeedsYourDecision`/settings for the explicit low-risk PR policy; plain localized stage strings never drive decisions. With missing additive facts, preserve compatible raw `Stage`/existing elapsed text and neutral unknown route/metadata; no inference from the seven-stage display.
- Required future status text falls back to generic Building/Testing/Reviewing job when task count/index is absent. If the record says `reviewing` but has no current reviewer lane, expose the chosen roster rather than claim a specific model is currently reviewing. Current per-task counters (`currentRound_<taskId>`, `reviewReturns_<taskId>`, `gateReturns_<taskId>`, `task_<taskId>_status`) may populate fields when actually available; unknown is distinct from zero. Never clamp a recorded over-limit round down to make the view look healthy.
- Full snapshot JSON and every input file byte/hash must remain unchanged after read/projection/render, success/error refresh filtering and empty/unavailable cases. New contained reads use the same directory/file symlink checks and project matching, including any optional metadata; extending projection is not permission to traverse a `manifestPath`, run tests, or read outside the resolved attempts container.

## Responsive layout and accessibility

- **1920×1080:** assembly line takes the flexible main width and `.fside` is a readable right column (roughly 240–320 effective pixels as space allows). Adapt #436's 920 content cap to use available Factory width. **900×1080:** stack grill below the diagram or wrap the diagram into labelled ordered rows, based on the actual available content width (left project rail and open side panels count). Use native controls at readable size rather than shrinking an entire 920-unit SVG to illegibility. No horizontal clipping/overlap, hidden Send controls or inaccessible off-screen question text; vertical scrolling is allowed. Wrapped connectors retain source/target labels and the two return loops.
- Stage/card heights grow for multiple chips and long EN/IT text. Preserve navigation/header/side-panel usability, fallback fitting and scroll offsets. Assert actual arranged/captured size, not only requested Width/Height; account for window minimums. Test with the Decisions side panel open as well as closed.
- Chips/actions are native `Button`s, keyboard focusable, Enter/Space operable, with visible focus and a logical graph → question/options → custom field/Send order. Retain the Talk/Factory toggle semantics. Provide at least 24×24 effective-pixel hit areas, aiming for 44×44 for native primary actions. Do not make decorative arrows or lane dots extra tab stops.
- Proposed stable automation IDs: `FactoryAssemblyLine`, `FactoryStage-<node-id>`, `FactoryJob-<projectId>-<jobId>`, `FactoryReviews-<projectId>-<jobId>`, `FactoryQuestions`, `FactoryQuestion-<decisionId>`, and per-card `-option-<index>`, `-delegate`, `-answer`, `-send`, `-error`; retain #436's `FactoryView`, `FactoryNavTalk`, `FactoryNavFactory`, `FactoryScroll` and state IDs. IDs derive from captured identities, independent of translation/order changes (option index follows normalized recorded order). No duplicate IDs within one surface.
- Set `AutomationProperties.AutomationId` and localized **Name** on actual controls. Chip Name includes job title/ID, stage, state and available metadata, e.g. **Job {0}, {1}, {2}** with title/ID, stage, status; question Name includes recorded question and job context; option Name uses recorded option text, inputs have names independent of watermark. Set `AutomationProperties.LiveSetting = Polite` on status/error/summary updates; announce newly waiting questions once, not every poll. Decorative graph is accompanied by a readable localized description.
- Preserve focus by `(projectId, jobId)` or `(projectId, decisionId, action)` and textbox caret during reconstruction; a removed card moves focus to the next sensible question/heading without submitting. Retry restores focus only if the user has not moved it elsewhere. Project changes never steal focus from B on A's completion. Intentionally clicking a chip focuses its Talk target once. Use readable `Palette.Text`/semantic brush pairs, non-colour labels/symbols and provider names; test contrast/focus in both themes and with accent override, including a green accent.

## EN/IT `Strings.cs` contract

Source: [Strings.cs](../../Planwharf.Engine/Strings.cs). These tables distinguish **verified current keys** from **proposed additions**. Reuse existing `Keys` entries and `Italian` mappings exactly; add a key once only, with matching placeholder indices in both languages. `English` is built with `Keys.ToDictionary`, so duplicate registration fails initialization. Existing scoped `Factory navigation: Talk/Factory` keys strip their prefix for English; avoid introducing a second Talk/Factory navigation vocabulary. Display text never changes node/lane/provider/model/decision IDs or `yes`/`no`/`accepted` wire values.

### Verified existing keys to reuse

| Existing English key | Verified Italian value (or noted fallback) |
|---|---|
| `Factory navigation: Talk` / `Factory navigation: Factory` | Parla / Fabbrica (English displays Talk / Factory) |
| `Factory` | Fabbrica |
| `Loading factory…` | Caricamento della fabbrica… |
| `Factory is unavailable.` | La fabbrica non è disponibile. |
| `Select an existing project.` | Seleziona un progetto esistente. |
| `Check again` | Controlla di nuovo |
| `No pipeline jobs yet.` | Nessuna attività in pipeline per ora. |
| `No pipeline jobs yet for {0}.` | Nessuna attività in pipeline per {0}. |
| `Questions` | Domande |
| `Pull request` | Pull request (unchanged English fallback; already the same Italian term) |
| `Merged` / `Merged into main` | Integrata / Integrata in main |
| `In progress` / `Unknown` | In corso / Sconosciuto |
| `Needs you` / `Needs your decision` | Serve il tuo intervento / Serve una tua decisione |
| `time not reported` | tempo non riportato |
| `Queued for intake` | In coda per l’accettazione |
| `Evaluating request` | Valutazione della richiesta |
| `Awaiting answers to questions` | In attesa di risposte alle domande |
| `Specifying tasks and acceptance tests` | Definizione di attività e test di accettazione |
| `Spec and tests ready for approval` | Specifica e test pronti per l’approvazione |
| `Approved, waiting to build` | Approvato, in attesa di costruzione |
| `Approved, waiting to build ({0})` | Approvato, in attesa di costruzione ({0}) |
| `Routing builder and reviewer` | Assegnazione di costruttore e revisore |
| `Building task {0} of {1}` | Costruzione dell’attività {0} di {1} |
| `Reviewing task {0} of {1}` | Revisione dell’attività {0} di {1} |
| `Acceptance gate is checking task {0} of {1}` | Il controllo di accettazione sta verificando l’attività {0} di {1} |
| `Syncing changes with main` | Sincronizzazione delle modifiche con main |
| `Checks passed on local branch` | Controlli superati sul branch locale |
| `Opening pull request` | Apertura della pull request |
| `Pull request open` / `Pull request #{0} open` | Pull request aperta / Pull request #{0} aperta |
| `Merging pull request into main` | Merge della pull request in main |
| `Job dropped` / `Job stopped` | Attività scartata / Attività interrotta |
| `round {0} of {1}` | giro {0} di {1} |
| `Needs you: merge locally or push` | Serve il tuo intervento: esegui il merge in locale o fai push |
| `Needs you: answer author questions` | Serve il tuo intervento: rispondi alle domande dell’autore |
| `Needs you: approve spec and tests` | Serve il tuo intervento: approva specifica e test |
| `Needs you: merge pull request` | Serve il tuo intervento: esegui il merge della pull request |
| `Needs you: review rounds limit reached` | Serve il tuo intervento: raggiunto il limite di giri di revisione |
| `Needs you: reviewer quota exhausted` | Serve il tuo intervento: quota del revisore esaurita |
| `Needs you: builder quota exhausted` | Serve il tuo intervento: quota del costruttore esaurita |
| `Needs you: acceptance gate failed repeatedly` | Serve il tuo intervento: il controllo di accettazione è fallito ripetutamente |
| `Needs you: merge failed ({0})` | Serve il tuo intervento: merge non riuscito ({0}) |
| `Needs you: {0}` | Serve il tuo intervento: {0} |
| `Yes` / `No` | Sì / No (`No` uses unchanged fallback); wire `yes` / `no` |
| `Accept suggestion` | Accetta suggerimento; wire `accepted` |
| `Suggestion: {0}` | Suggerimento: {0} |
| `Let the lead decide` | Lascia decidere al lead |
| `Or write your answer` | Oppure scrivi la tua risposta |
| `Send` | Invia |
| `Could break something` | Potrebbe rompere qualcosa |
| `Could not save your answer. Try again.` | Non è stato possibile salvare la risposta. Riprova. |
| `Close` | Current fallback is **Close**; add Italian **Chiudi** only, without re-registering the English key |

### New keys required in part 2

| New English key | Required Italian |
|---|---|
| `Requests` | Richieste |
| `Specification` | Specifica |
| `Builds` | Costruisce |
| `Tests` | Test |
| `Reviews chosen by risk` | Revisioni in base al rischio |
| `Approve` | Approva |
| `You decide` | Decidi tu |
| `Code` | Codice |
| `Interface` | Interfaccia |
| `Security` | Sicurezza |
| `not needed` | non serve |
| `Low risk` / `Medium risk` / `High risk` | Rischio basso / Rischio medio / Rischio alto |
| `unclear? asks you` | non chiaro? ti chiede |
| `tests failed: back to the builder` | test falliti: torna al costruttore |
| `changes: the same builder corrects` | modifiche: lo stesso costruttore corregge |
| `ok` / `doubt` | ok / dubbio |
| `Requests, questions, specification, builds and tests, reviews chosen by risk, approve, pull request or you decide.` | Richieste, domande, specifica, costruzione e test, revisioni in base al rischio, approvazione, pull request oppure decidi tu. |
| `Routing not recorded` | Assegnazioni non registrate |
| `Routing unavailable` | Assegnazioni non disponibili |
| `Building job` / `Testing job` / `Reviewing job` | Costruzione dell’attività / Test dell’attività / Revisione dell’attività |
| `Grill questions` | Domande di chiarimento |
| `No open grill questions.` | Nessuna domanda di chiarimento in attesa. |
| `Grill questions are unavailable.` | Le domande di chiarimento non sono disponibili. |
| `{0} question` / `{0} questions` | {0} domanda / {0} domande |
| `{0} job` / `{0} jobs` | {0} attività / {0} attività |
| `Maximum {0} jobs at once` | Massimo {0} attività insieme |
| `Concurrency limit not recorded` | Limite di attività contemporanee non registrato |
| `Click a job chip to open it in Talk.` | Clicca un riquadro per aprire l’attività in Parla. |
| `Viewing factory job: {0}` | Attività della fabbrica aperta: {0} |
| `Job {0}, {1}, {2}` | Attività {0}, {1}, {2} |
| `Request rejected` / `Request withdrawn` | Richiesta rifiutata / Richiesta ritirata |
| `Invalid risk or part flags` | Rischio o indicatori delle parti non validi |
| `No routing row for {0}` | Nessuna assegnazione configurata per {0} |
| `No eligible model for {0}` | Nessun modello idoneo per {0} |
| `Invalid job branch name` | Nome del ramo dell’attività non valido |
| `Acceptance gate unavailable` | Controllo di accettazione non disponibile |
| `Conflict with main` | Conflitto con main |
| `Checks failed after syncing with main` | Controlli non superati dopo la sincronizzazione con main |
| `An unexpected pull request already exists` | Esiste già una pull request inattesa |
| `Could not open pull request` | Non è stato possibile aprire la pull request |
| `Work folder has unsaved changes` | La cartella di lavoro contiene modifiche non salvate |

Format known reason keys before inserting them into `Needs you: {0}`; translate known lane/risk labels with explicit mappings while leaving their wire IDs intact. Unknown recorded reasons, model IDs, titles and answers remain faithful data. For question/job counts choose the singular only at 1; unavailable counts omit the count. `Job {0}, {1}, {2}` placeholders mean title/ID, localized node, and localized state/plain words. Additional explanatory copy introduced during implementation also needs EN/IT registration/tests. Update the table if the merged prerequisite already added a key; never duplicate it.

## What to watch

The seven-stage strip, final Factory graph and engine state machine serve different callers: keep their interfaces compatible. Do not equate `IsDone`, passing checks, an open PR, a skipped reviewer or a missing file with merged success. Scope every route, draft, completion marker, render and navigation callback to its originating project. Missing evidence is an explicit unknown; historical user text and logs retain their original bytes/language. The prerequisite and pipeline action integration gates must be recorded before later work is called verified.

## Check: acceptance criteria

1. The source/gate record is accurate for its stated observation, and later parts use the merged #436 baseline on their assigned branches. Part 1 is only this sheet and records documentation checks only.
2. The graph exposes all nine nodes, forward arrows, Questions hint, separately labelled dashed test/review returns, ok/doubt branches, and exactly one correctly placed/state-labelled chip per job. Every status/reason row above is covered, including terminal/unknown and actual intake aliases.
3. Review lanes/model/provider labels come from each job's coherent routing snapshot, honor both touch flags and skippedLanes, and handle absent/malformed/conflicting evidence without mutation or fabricated assignments.
4. Chip colour/symbol/text and metadata obey the contract across both themes and accent overrides. Several chips fit one stage. Chip activation opens the correct project's Talk context through OpenTalk, once, without work dispatch, fake messages, execution-mode changes or cross-project leakage.
5. Factory questions are only eligible project-scoped inbox pipeline questions. Recorded choices and fallback wire values are exact, suggestions always show, and custom/delegate always work through the existing routes after their narrow engine integration gate passes.
6. Held/failing/stale/out-of-order requests, re-rendering, detached controls and A/B switches preserve per-pair locks/drafts/errors/completion state. Snapshot/file inputs stay unchanged; confirmed saved answers survive a store reload. File-based job advancement is reported separately from store-answer success.
7. Controls and complete headings fit at actual 1920×1080 and 900×1080 in EN/IT, including long content and open side panels; keyboard/automation/focus/non-colour cues work. Gated captures and a truthful validation record prove the delivered view, not the prototype.

## Concrete test matrix (required for parts 2–5, not run by part 1)

Use the existing xUnit/headless Avalonia/fake API patterns; no new dependencies. Suggested new test classes below are **proposed**, not current files. Extend existing `FactoryViewTests`, `PipelineViewTests`, `PipelineStripTests`, `FactoryStartTests`, `ChatDecisionTests`, `StringsTests`, `LocalizationTests` and `LiteralStringTests` where their behavior changes. Name any additional test classes and actual filters in the later validation record.

| Area / proposed test owner | Concrete inputs/actions | Required observable assertions |
|---|---|---|
| Projection: `FactoryAssemblyLineTests` | One job for **each** table status, mixed casing/whitespace, every awaiting-owner reason, absent/unknown reason/status, waiting/rejected/withdrawn/completed | Correct node, W/P/D/N, full localized text; only merged green; no broad merge/quota misclassification; no drops/unknowns hidden |
| PR policy/metadata | Low/medium/high/missing risk × explicit mergeLowRisk true/false/unknown; approved with cap/quota/busy/collision schedule reason; ready-local with null PR; PR 12; matching merge fallback; conflicting/invalid fields | Only explicit low-risk auto policy changes open PR to P; ready-local W; no fabricated PR/count/time; positive recorded PR source precedence; scheduled queue does not pretend a question exists |
| Routing | All four combinations of boolean flags across low/medium/high; exact chosen provider/model IDs; skipped optional lanes; dropped candidates; changed snapshot choices/limits | Builder outside Reviews; code always required; correct interface/security rows, dashed “not needed”; no candidate-as-assignee; correct Look.ProviderColour/neutral fallback; no risk-only review count |
| Routing failures | Missing file, invalid JSON/root type, denied read via injected reader, invalid boolean/risk, missing chosen, conflicting skipped/flag, mismatched jobId, unknown provider/lane | Job remains visible; not-recorded vs unavailable/unknown explicit; no invented model/current lane, false success, mutation or exception |
| Containment | Isolated attempts roots, traversal IDs, sibling-prefix path, outside directory/file symlinks, in-container links, bad schedule projectId, unreadable/malformed files | Existing containment and symlink protection covers **every new file**; wrong-project jobs omitted; no external bytes read; before/after hashes and snapshot deep-equality unchanged |
| Timing/counts | reportedTimeMs fixed/missing; valid/absent task/counter fields; no inbox vs empty inbox; valid/missing/malformed/zero/negative optional schedule cap | Stable reported time, not live elapsed; unknown distinct from zero; no guessed rounds, cap 3 or task totals; footer counts all shown jobs |
| Graph UI: `FactoryAssemblyLineUiTests` | Several jobs at Builds/Questions, one merged, one stopped; variable routes; graph empty; loading/unavailable/retry; close/project/API switch during held load | All labelled nodes/arrows/loops, unique stacked chips, correct brushes/text and state IDs; generation/cancellation prevents stale painting; no render-triggered mutation requests |
| Chip → Talk | Click/Enter/Space each chip; same project; explicit different-project entry; stale detached chip after A→B; removed project; job with no matching chat event; repeated refresh after navigation | OpenTalk selected, owning project and context marker exact; one intentional focus/scroll; exact structured match only; no ask/start/policy endpoint calls; drafts retained; no fake conversation/job endpoint |
| Inbox projection: `FactoryQuestionTests` | A/B pipeline/execution decisions, wrong/blank projectId, answered row, blank/non-string id/text, invalid ID segments, inconsistent workId, missing job files, absent/malformed inbox | Only eligible A pipeline questions; IDs unchanged; available vs empty distinguished; question count per matching job; input snapshot deep-equal |
| Choices | `options: [" Italian ", "Numeric", "italian", null, 7]` plus suggestion | Exactly Italian/Numeric; first casing/order retained; suggestion visible; no fallback buttons |
| Choices fallback | Empty or invalid options, `choices: ["Compact", "Detailed"]`; non-string-only arrays | Use usable choices; otherwise fallback Yes/No, optional Accept suggestion; malformed values never stringify |
| Prose and sentinel | Suggestion `Keep both, or ask later`; text `Italian or numeric? yes/no?` without arrays; explicit `options: ["yes", "YES", "no"]` | Suggestion stays whole; no prose options; explicit yes/no appear once; exact `accepted`/`yes`/`no` wires independent of EN/IT, no extra fallback alongside explicit choices |
| Routes and blank custom | Click each option/fallback/delegate; Send `"  Keep both  "`; whitespace-only custom; run same cases in EN/IT | Exact route/body/IDs/count, custom wire `Keep both`; blank sends zero; delegate never emulated by answer; draft retains original spacing on failure |
| Duplicate/pending guards: `FactoryQuestionUiTests` | Hold API response; repeatedly click same and competing choice/Send/delegate; invoke another card/surface; omit/reintroduce pending card via refresh | Exactly one POST per pair, every control disabled, other pair usable, pending/draft intact across reconstruction; refresh sends zero mutation requests |
| Failures and retries | Separate answer/delegate HTTP 400/500, transport failure, ok:false; detach card or switch to B before failure; retry | Localized inline retryable error with full detail, exact draft, re-enabled replacement card; retry one POST; B unchanged; detached handlers cannot initiate stale actions |
| Stale reads/completion | Controlled pre-save GET resolves after success and newer read; stale separately loaded Decisions payload; newer read lacks inbox/project; refresh fails after saved POST | No resurrection/erased draft/error, marker survives unavailable reads, only newer unfiltered inbox confirms removal; refresh failure never resubmits; use response controls, not timing-only sleeps |
| Project isolation | A→B→A pending/failure/success, colliding IDs across projects, card reconstruction/language/theme switch | Pair state independent; A controls/draft/error restored; B focus/state untouched; current card receives completion after original detached |
| Render invalidation/focus | Equal-length changes to text/suggestion/option/error; reorder options; language change; type then refresh; finish while user focused elsewhere | Full-content signature repaints; caret/focus/scroll retained, no keystroke reconstruction or forced focus to old project |
| Pipeline integration: engine tests | Duplicate job IDs in different projects, missing question/wrong project, accepted suggestion, trimmed custom/blank input, delegate with/without suggestion; recreate store after answer/delegate | Wrong-project/rejected call changes nothing; sentinel stores full suggestion, not `accepted`; documented blank/default behavior; correct attribution and Persist/reload evidence. Do not infer file-intake resume from a green API response |
| Strings and accessibility | All table keys EN/IT, same placeholder sets, duplicate-key initialization, stable wire values; actual automation IDs/Names/LiveSetting and keyboard controls | Catalog resolves expected strings; no stored text translation; unique stable IDs, input programmatic name, visible focus, non-colour cues, no extra arrow tab stops |
| Responsive/visual: `FactoryScreenshotTests` | Actual 1920×1080 and 900×1080 EN/IT; dark/light and green accent assertions; long Italian heading/options/error; side panel open | No clip/overlap, readable stage/loop labels, complete question/control viewport bounds, wrapped options and visible Send; correct semantic brush roles despite override |

Cross-platform tests build all expected/generated paths with **`Path.Combine` and existing helpers**, never manually written separators. Resolve temporary roots with `ScenarioParityTests.RealRootForTests` where relevant (macOS `/var` may be a symlink); do not assume case-sensitive names, LF endings or a read-only file remaining unwritable under root. Simulate denied reads with injected failures rather than chmod assumptions. Guard unsupported Windows/Linux/macOS symlink/platform operations with `OperatingSystem.IsWindows()` and friends in both implementation and tests and record any skip. Future CI/owner checks are not local execution evidence.

### Sample state and screenshot gate (part 5)

Add a **proposed** `SampleState.FactoryAssemblyLine()` fixture and isolated contained pipeline files with fixed IDs/timestamps; cover an orange two-question job, two purple build/test jobs, mixed chosen/skipped reviews and a merged green job with PR number, plus a separate retryable error state. Use real snapshot/inbox shapes. Keep existing sample methods unchanged and never attach a personal notebook, start providers or run a real pipeline.

Save only under **`docs/images/job82/`**: `factory-en-1920.png`, `factory-en-900.png`, `factory-it-1920.png`, `factory-it-900.png`, and `factory-en-1920-error.png`. Gate **all writes** behind **`PLANWHARF_CAPTURE_JOB82=1`**; ordinary runs assert layout/bounds without overwriting evidence. Run normally first, then capture with the variable scoped only to `FactoryScreenshotTests`, inspect all five PNGs, record SHA-256 hashes, run normally again, and compare hashes: unchanged captures are required. Assert actual captured pixel dimensions as well as arranged control/window dimensions; a requested width overridden by a minimum is not a narrow screenshot.

Check headings and each answer/custom/Send control against the **captured viewport**, not just `IsVisible`. For longer fixture lists take deliberate scrolled supplemental captures (same folder/gate), name them in the validation record and record offsets; a clipped question card does not pass. Save/restore language, Palette and section mode between tests. Preserve pre-existing/concurrent PNG edits; restore only proven test-caused out-of-scope writes to their pre-run bytes. The exact pixels are synthetic evidence, not a claim that the prototype's hard-coded models ran.

## Validation commands

**Part 1:** run a failing-on-broken-target check of every relative Markdown link, verify the documented existing/new key classification against `Strings.cs`, check contract coverage against the status/reason tables, then stage only this file, run `git diff --cached --check`, `git diff --check` and `git status --short`. Inspect staged paths and commit only this file on `feat/look-factory-part-1`. Do not claim code tests/builds/screenshots ran. The inline documentation checks can run without adding another file.

**Parts 2–5 after the prerequisite gate:** the following are required future commands, not receipts. Run each independently, with isolated state/fake providers, and replace proposed filters only with the implemented test class names recorded in the handover.

```sh
dotnet build native/Planwharf.Native
dotnet test native/Planwharf.Native.Tests --filter "FullyQualifiedName~FactoryAssemblyLineTests|FullyQualifiedName~FactoryQuestionTests|FullyQualifiedName~PipelineViewTests|FullyQualifiedName~PipelineStripTests"
dotnet test native/Planwharf.Native.Tests --filter "FullyQualifiedName~FactoryAssemblyLineUiTests|FullyQualifiedName~FactoryQuestionUiTests|FullyQualifiedName~FactoryViewTests|FullyQualifiedName~FactoryStartTests|FullyQualifiedName~ChatDecisionTests"
dotnet test native/Planwharf.Native.Tests --filter "FullyQualifiedName~FactoryScreenshotTests"
PLANWHARF_CAPTURE_JOB82=1 dotnet test native/Planwharf.Native.Tests --filter "FullyQualifiedName~FactoryScreenshotTests"
dotnet test native/Planwharf.Native.Tests --filter "FullyQualifiedName~FactoryScreenshotTests"
dotnet test native/Planwharf.Native.Tests
dotnet test native/Planwharf.Engine.Tests --filter "FullyQualifiedName~Pipeline|FullyQualifiedName~Autonomy|FullyQualifiedName~StringsTests|FullyQualifiedName~LiteralStringTests"
dotnet test native/Planwharf.Engine.Tests
node scripts/engineering/ci.cjs
git diff --check
git status --short
```

For engineering CI, first set `PLANWHARF_CI_LOGS` to a new isolated attempt log directory using the current shell; retain raw logs. On Windows set/clear capture environment variables with the shell's equivalent. Before/after the second ordinary screenshot run, compute/compare the saved SHA-256 manifest; any changed PNG fails the gate. The test filters must execute a nonzero number of intended tests; a filter matching none is not evidence. Record pass/fail/skip counts, platform, actual commands/exit codes, screenshot visual inspection and limitations in proposed `native/porting/jobs/82-validation.md` during part 5. Do not overwrite historical logs or imply unrun CI passed.

## Files you may change

**Part 1: only `native/porting/jobs/82-look-factory.md`.** The broader slice folder allowance does not authorize edits to the prototype, NEW-LOOK or screenshots in this documentation-only part.

For later separately assigned parts, the intended narrow implementation seams are:

| Part | Intended files (subject to that part's assigned scope) |
|---|---|
| 2 | `native/Planwharf.Native/Core/FactoryView.cs`, `Core/PipelineView.cs`; `native/Planwharf.Engine/Strings.cs`; corresponding native projection/localization and engine strings tests |
| 3 | `native/Planwharf.Native/MainWindow.Factory.cs`, minimal navigation/context changes in `MainWindow.Chat.cs` / `MainWindow.cs`; assembly-line/navigation UI tests |
| 4 | Factory question UI/shared guarded actions in those MainWindow files; `Core/FactoryView.cs` if needed; narrowly `native/Planwharf.Engine/Orchestrator.Autonomy.cs` and matching engine tests for the explicit pipeline integration gate; question/projection/UI regression tests |
| 5 | `native/Planwharf.Native.Tests/SampleState.cs`, `native/Planwharf.Native.Tests/FactoryScreenshotTests.cs`, `docs/images/job82/`, `native/porting/jobs/82-validation.md`, this sheet, `docs/NEXT-WORK.md`, `docs/design/new-look/NEW-LOOK.md` and the existing progress page `docs/BUILT-WITH-PLANWHARF.md` where status actually changes |

These are future seams, not permission for this worker to edit them. No dependency/package changes, personal data edits, new engine endpoints, Home/mascot/Repairs files, automatic push/merge or unrelated source rewrites.

## Hand over

Part 1 hands over a local commit on **`feat/look-factory-part-1`** containing this file only. Report the exact PR observation, documentation commands/results, commit, and that no application builds/tests/captures ran. PR #436 merging and combined-baseline validation remain **for the owner/later parts to check**, not blockers to finishing this sheet. Do not switch branches, rebase, push or merge as part of this handover.

Parts 2–5 each report their assigned branch/commit, changed files, actual checks with raw evidence, deferred/out-of-scope failures and remaining gates. Part 5 updates job 82 to verified only after all implementation parts and their independent Verify step pass; reconcile merged 80/80d statuses with real PR numbers then, preserving prior evidence. Include current capture hashes and visual/platform limitations. Completion of this sheet is not completion of the Factory implementation.
