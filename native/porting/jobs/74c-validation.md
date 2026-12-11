# Job 74c validation — split card and whole-goal override

Status: **Verified** on `feat/split-big-goals-card` (base `origin/main` `8facd9fd72d4e98643cf62d0b9a413ef9784b4a4`, PR #298 for 74b merged at `8facd9fd72d4e98643cf62d0b9a413ef9784b4a4`). Parent job 74 remains incomplete and 74d remains `To do` in `docs/NEXT-WORK.md`. Windows/macOS CI, owner live testing, push, pull request, and merge remain for the owner.

## Scope and assumptions

- **Whole-goal override (`Orchestrator.DoWholeGoalAsync`, `PlanFile.RestoreWholeGoal`, `ExecutionBridge.CancelForWholeGoal`):** Bound to `projectId`, assessment `goalId`, and current `taskId`. Validates unstarted/unattempted/uncompleted proposal preconditions and restores `## Goal` and `dropped` part statuses in `.planwharf/plan.md` (preserving `## Parts` history) before persisting `row["goalSize"]["override"] = "whole"` and `wholeStage` recovery (`restoring` → `creating` → `ready`), cancels the unstarted part proposal with `GOAL_WHOLE`, creates and adopts the restored whole-goal task retaining crew and Gold assignments, and launches through ordinary `ApproveAsync` with eligibility and quota checks intact. Active, attempted, or completed parts and dirty source files are refused without stashing, switching branches, or discarding work, and dirty-worktree refusals leave the card override and part-1 approval usable. `StartAutoTaskAsync` and `ResetWorkAsync` clear stale `goalSize` alongside `goalSplit`.
- **Native card and transport (`ProjectViews.Split`, `MainWindow.WorkCard`/`CheckingCard`, `PlanwharfApi.DoWholeGoalAsync`, `EngineRoutes`):** Renders `"Too big for one pull request: split into N parts"`, each part's title, status, and branch, and **Do it all at once** (accessible button, disabled while busy with footer locking and immediate snapshot rendering) when the proposal is unstarted (including pre-split `partsWritten` proposals). Preserves dropped/built history across restarts and suppresses stale assessments for different goals or mismatched `megaTask.taskId`.
- **Localization (`Strings.cs`):** All new card, status, and engine refusal strings are registered in `Strings.Keys` with explicit Italian translations via `Strings.T(key, "it")`. The native app's default runtime language remains English.

## Integration fixes applied

- **Snapshot key parity (`native/Planwharf.Native/Core/EngineRoutes.cs`):** Initial integration run of `Planwharf.Native.Tests` failed 15 `EngineComparisonTests` cases because `EngineRoutes` emitted `"goalSize": null` and `"goalSplit": null` on every project snapshot, breaking Node-vs-C# snapshot key parity. Updated `EngineRoutes` to emit `goalSize` only when `verdict == "too-big"` and `goalSplit` only when present as a `JsonObject`.
- **Idempotent retry snapshot (`native/Planwharf.Engine/Orchestrator.GoalSplitting.cs`, `OrchestratorGoalSplittingTests.cs`):** `DoWholeGoalCoreAsync` previously returned `Snapshot: null` when `proposal["approvedMegaTaskId"] == id`, which would trigger `WorkReply` (`"The work snapshot is missing."`) on an HTTP retry. Captured the `TickAsync` snapshot for the idempotent return and asserted `Assert.NotNull(again.Snapshot)` in `Whole_override_restores_goal_and_crew_keeps_history_and_retries_after_restart`.

## Independent verification findings and updates

- **Atomic override persistence before plan restoration (`Orchestrator.GoalSplitting.cs`):** Previously, `DoWholeGoalCoreAsync` persisted `row["goalSize"]["override"] = "whole"` and `wholeStage = "restoring"` before calling `PlanFile.RestoreWholeGoal`, so a dirty-worktree or plan refusal prematurely turned all UI part statuses to `dropped`, hid **Do it all at once**, and left `GoalSizeGateAsync`/`Autonomy` returning `wait` on part 1. Moved `RestoreWholeGoal` and full execution/result precondition checks ahead of persisting `override = "whole"`.
- **Gold preservation and stale assessment cleanup (`Orchestrator.GoalSplitting.cs`, `Orchestrator.Work.cs`):** Normalized `wholeGold` across `JsonObject`, string, and `NotebookTask.GoldModel` sources via `WholeGoalGold`; cleared stale `goalSize` alongside `goalSplit` in `StartAutoTaskAsync` and `ResetWorkAsync` so restarting or dropping work does not carry an old `override = "whole"` card onto a new task for the same goal.
- **UI/view parity and checking state (`ProjectView.cs`, `MainWindow.cs`):** Added `megaTask.taskId` matching, `detached` check, and pre-split `partsWritten` support in `ProjectViews.Split`; extracted `SplitPanel` so `CheckingCard` keeps split history visible without prematurely showing `"Work finished"` while the lead checks completed work; updated `Do it all at once` click handling to lock footer actions with `Render()` and apply the returned snapshot immediately.
- **Additional regression tests (`OrchestratorGoalSplittingTests.cs`, `EngineRoutesTests.cs`, `GoalSplitCardTests.cs`):** Added tests covering dirty-refusal non-persistence and part-1 approvability/reset cleanup, pre-split override with typed `GoldModel`, end-to-end `POST /api/orchestrator/goal-split/whole` route success and idempotent retry, `ProjectViews.Split` `megaTask.taskId` / `detached` / `partsWritten` rules, headless Avalonia accessible button click/double-submit/refusal-recovery/override flow, and `CheckingCard` split history preservation.

## Commands run locally on Linux

| Command | Observed result |
| --- | --- |
| `python3 .agents/check-updates.py` | Exit 0; upstream ECC (`security-review`, `accessibility`) and listed Matt Pocock skill updates available; no local-difference warning. No updates installed. |
| `LC_ALL=C dotnet build native/Planwharf.Engine` | Passed; 0 warnings, 0 errors. |
| `LC_ALL=C dotnet test native/Planwharf.Engine.Tests` | Passed: 3,645 passed, 0 failed, 0 skipped (53 s; includes `GoalSplittingTests`, `PlanFileTests`, `ExecutionTests`, `OrchestratorGoalSplittingTests`, `StringsTests`, and `LiteralStringTests`). |
| `LC_ALL=C dotnet test native/Planwharf.Native.Tests` | Passed: 463 passed, 0 failed, 0 skipped (55 s; includes `GoalSplitCardTests`, `EngineRoutesTests`, `ProjectViewTests`, `WindowTests`, `LocalizationTests`, and all `EngineComparisonTests`). Clean native build emits two pre-existing baseline `CS8619` warnings at unchanged `native/Planwharf.Native/Core/CSharpEngineConnection.cs` lines 1099 and 1101. |
| `LC_ALL=C dotnet test native/Planwharf.FakeCli.Tests` | Passed: 64 passed, 0 failed, 0 skipped (226 ms). |
| `node scripts/engineering/ci.cjs` | Passed; exit 0 across syntax, patch, and all Node engine/engineering test suites. |
| `git diff --check` | Passed; exit 0, no whitespace errors. |

## For the owner to check

- GitHub Actions CI on Windows, macOS, and Linux after push.
- Any manual/live owner trial.
- Push, pull request, and merge.
