# Job 74b validation — first bounded part

Status: **Verified** on `feat/split-big-goals-first-part` (base `origin/main` `60c46e50a6b0a7018e8c3dabee3bf84eb1d44402`, PR #295 for 74a merged at `48eb3de65412a37d6c5a6e043213aa29a67acbcd`). Windows/macOS CI, owner live tests, push, pull request, and merge remain for the owner.

## Scope and assumptions

- The first saved part replaces an unstarted whole-goal proposal. It retains the original goal, assessment, other suggested parts, and model assignments (including Gold on workers and separate Verifier models).
- Build precedes the normal Verify slice; parallel worker planning within part 1 remains constrained to part 1's scope.
- The first part's completion records `built` with its actual commit SHA only after Build and Verify finish; the parent goal remains open, and repeated splitting or duplicate launches are prevented across concurrent approvals, ticks, and restarts.
- The part's own goal is not assessed for size again. Parts 2 onward, the split card/override, and merge-driven continuation remain incomplete for 74c/74d.
- No live provider, personal notebook, push, pull request, or merge was used for these checks.

## Independent verification findings and updates

- **Localization audit fix (`Execution.cs`, `PlanFile.cs`, `Strings.cs`):** Replaced the three new exception string literals in `ExecutionBridge.CancelForGoalSplit` and `PlanFile.ChangePart` with `Strings.T(...)` and registered those keys in `Strings.Keys`, resolving the 4 `LiteralStringTests.Every_native_source_file_uses_resources_for_presentation_literals` violations from the integration commit (`18b8a34`).
- **Additional regression test (`OrchestratorGoalSplittingTests.cs`):** Added `Gold_with_separate_verifier_keeps_gold_for_build_and_verifier_for_verify` to verify that a Gold builder assignment and a distinct Verifier assignment are both preserved on part 1's proposal.

## Commands run locally on Linux

| Command | Observed result |
| --- | --- |
| `python3 .agents/check-updates.py` | Exit 0; upstream ECC (`security-review`, `accessibility`) and listed Matt Pocock skill updates available; no local-difference warning. No updates installed. |
| `LC_ALL=C dotnet build native/Planwharf.Engine` | Passed; 0 warnings, 0 errors. |
| `LC_ALL=C dotnet test native/Planwharf.Engine.Tests --no-restore --filter FullyQualifiedName~OrchestratorGoalSplittingTests` | Passed: 41 tests, 0 failed, 0 skipped. |
| `LC_ALL=C dotnet test native/Planwharf.Engine.Tests --no-restore` | Passed: 3,621 passed, 0 failed, 0 skipped (including `LiteralStringTests`, `StringsTests`, `GoalSplittingTests`, `PlanFileTests`, `ExecutionTests`, `OrchestratorGoalSplittingTests`, `WorktreesTests`, `EngineComparisonTests`, and `SwitchComparisonTests`). Note: under the host's default `it_IT.UTF-8` locale in an earlier pre-fix run, pre-existing `WorktreesTests.DropRemovesACopyGitNoLongerKnowsAndABranchAlreadyGone` failed because git emitted localized Italian stderr (`"fatal: non è un repository Git"` instead of `"not a git repository"`). |
| `LC_ALL=C dotnet test native/Planwharf.Native.Tests --no-restore` | Passed: 451 passed, 0 failed, 0 skipped. Build emitted two pre-existing CS8619 warnings in unchanged `native/Planwharf.Native/Core/CSharpEngineConnection.cs`. |
| `LC_ALL=C dotnet test native/Planwharf.FakeCli.Tests --no-restore` | Passed: 64 passed, 0 failed, 0 skipped. |
| `node scripts/engineering/ci.cjs` | Passed; exit 0 across JavaScript syntax and engine/engineering tests. |
| `git diff --check` | Passed; no whitespace errors. |

## For the owner to check

- GitHub Actions CI on Windows, macOS, and Linux after push.
- Any manual/live owner trial.
- Push, pull request, and merge.
