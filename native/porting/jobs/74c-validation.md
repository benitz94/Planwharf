# Job 74c validation — split card and whole-goal override

Status: **Integrated locally; independent verification pending** on `feat/split-big-goals-card` (base `origin/main` `8facd9fd72d4e98643cf62d0b9a413ef9784b4a4`, PR #298 for 74b merged at `8facd9fd72d4e98643cf62d0b9a413ef9784b4a4`). Parent job 74 remains incomplete and 74d remains `To do` in `docs/NEXT-WORK.md`. Windows/macOS CI, owner live testing, push, pull request, and merge remain for the owner.

## Scope and assumptions

- **Whole-goal override (`Orchestrator.DoWholeGoalAsync`, `PlanFile.RestoreWholeGoal`, `ExecutionBridge.CancelForWholeGoal`):** Bound to `projectId`, assessment `goalId`, and current `taskId`. Persists `row["goalSize"]["override"] = "whole"` and `wholeStage` recovery (`restoring` → `creating` → `ready`), marks saved parts `dropped` while keeping `## Parts` history in `.planwharf/plan.md`, cancels the unstarted part proposal with `GOAL_WHOLE`, restores the original goal and crew/Gold assignments, and launches through ordinary `ApproveAsync` with eligibility and quota checks intact. Active, attempted, or completed parts and dirty source files are refused without stashing, switching branches, or discarding work.
- **Native card and transport (`ProjectViews.Split`, `MainWindow.WorkCard`, `PlanwharfApi.DoWholeGoalAsync`, `EngineRoutes`):** Renders `"Too big for one pull request: split into N parts"`, each part's title, status, and branch, and **Do it all at once** (accessible button, disabled while busy) when part 1 is an unstarted proposal. Preserves dropped/built history across restarts and suppresses stale assessments for other goals.
- **Localization (`Strings.cs`):** All new card, status, and engine refusal strings are registered in `Strings.Keys` with explicit Italian translations via `Strings.T(key, "it")`. The native app's default runtime language remains English.
- **Independent verification:** Pending until the separately assigned verifier inspects the committed diff against `native/porting/jobs/74-split-big-goals.md`, reruns checks, and records its own verification evidence.

## Integration fixes applied

- **Snapshot key parity (`native/Planwharf.Native/Core/EngineRoutes.cs`):** Initial integration run of `Planwharf.Native.Tests` failed 15 `EngineComparisonTests` cases because `EngineRoutes` emitted `"goalSize": null` and `"goalSplit": null` on every project snapshot, breaking Node-vs-C# snapshot key parity. Updated `EngineRoutes` to emit `goalSize` only when `verdict == "too-big"` and `goalSplit` only when present as a `JsonObject`.
- **Idempotent retry snapshot (`native/Planwharf.Engine/Orchestrator.GoalSplitting.cs`, `OrchestratorGoalSplittingTests.cs`):** `DoWholeGoalCoreAsync` previously returned `Snapshot: null` when `proposal["approvedMegaTaskId"] == id`, which would trigger `WorkReply` (`"The work snapshot is missing."`) on an HTTP retry. Captured the `TickAsync` snapshot for the idempotent return and asserted `Assert.NotNull(again.Snapshot)` in `Whole_override_restores_goal_and_crew_keeps_history_and_retries_after_restart`.

## Commands run locally on Linux

| Command | Observed result |
| --- | --- |
| `LC_ALL=C dotnet build native/Planwharf.Engine` | Passed; 0 warnings, 0 errors. |
| `LC_ALL=C dotnet test native/Planwharf.Engine.Tests --no-build` | Passed: 3,643 passed, 0 failed, 0 skipped (includes `GoalSplittingTests`, `PlanFileTests`, `ExecutionTests`, `OrchestratorGoalSplittingTests`, `StringsTests`, and `LiteralStringTests`). |
| `LC_ALL=C dotnet test native/Planwharf.Native.Tests` | Passed: 460 passed, 0 failed, 0 skipped (includes `GoalSplitCardTests`, `EngineRoutesTests`, `ProjectViewTests`, `WindowTests`, `LocalizationTests`, and all `EngineComparisonTests`). Pre-existing baseline warnings: `CS8619` at unchanged `native/Planwharf.Native/Core/CSharpEngineConnection.cs` lines 1099 and 1101. |
| `LC_ALL=C dotnet test native/Planwharf.FakeCli.Tests` | Passed: 64 passed, 0 failed, 0 skipped. |
| `node scripts/engineering/ci.cjs` | Passed; exit 0 across JavaScript syntax checks, patch checks, and all Node engine/engineering test suites. |
| `git diff --check` | Passed; exit 0, no whitespace errors. |

## Limitations and not run locally

- **Independent verification:** Not yet performed; assigned to the next verification step.
- **GitHub Actions CI (Windows, macOS, Linux):** Not run locally.
- **Live owner testing, push, pull request, and merge:** Not run.
- **Skill update check:** Startup checker reported available upstream ECC and Matt Pocock skill updates with no local-difference warning; no updates were installed.
