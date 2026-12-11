# Job 74a validation

74a is verified locally on Linux. The parent job (74) and subsequent deliverables (`74b`–`74d`) remain incomplete (`To do` in `docs/NEXT-WORK.md`).

74a is an advisory safeguard: it assesses goal size before manual and autonomous approval, saves valid suggested parts to `.planwharf/plan.md` and `row["goalSize"]` when possible, and stops an oversized goal for a bounded goal to be selected. It does not automatically execute part 1 (`74b`), render the split card/override (`74c`), or continue after a merge (`74d`).

## Independent verification corrections

- **Native engine comparison regression resolved (`ComparisonFixture.cs`, `EngineComparisonTests.Work.cs`):** `ComparisonFixture.FixtureLead` previously answered every ask with chat text, causing `GoalSizeGateAsync` during `/api/orchestrator/approve` to record `unassessed` and emit a `NOTE` timeline event (`Node=4` vs `C#=5`). Updated `FixtureLead` to answer `"size:"` questions with a `"fits"` JSON verdict and updated `Work_screen_approves_the_explicit_proposal_before_dispatch` to assert the single C# Job 74a lead invocation (`aiUsage.orchestrator` / `aiUsage.recent`) while verifying identical `timeline`, `megaTasks`, `subTasks`, `projects`, and `.planwharf/plan.md` parity with Node.
- **Edge-case repairs (`GoalSplitting.cs`, `PlanFile.cs`, `Orchestrator.GoalSplitting.cs`):**
  - `GoalSplitting.ValidScope` now rejects `\n` and `\r` so scope paths cannot split `RenderParts`/`ParseParts` lines.
  - `PlanFile.ParseParts` now checks `..` by path segment (`Split('/').Contains("..")`) and rejects NUL to match `GoalSplitting.ValidScope` on filenames such as `native/foo..bar.cs`.
  - `PlanFile.WriteParts` now keeps a single trailing newline when replacing an existing `## Parts` section at EOF without a following `## Rules` section.
  - `Orchestrator.GoalSplitting` (`GoalSizeAskAsync`) now compares `plan.Goal == PlanFile.Block(goal)` when resolving the goal branch so Markdown heading goals (`# ...`) retain their `## Branch`.
- **Expanded portable tests (`GoalSplittingTests.cs`, `PlanFileTests.cs`, `OrchestratorGoalSplittingTests.cs`):** added coverage for `ValidBranch` edge cases, 4-space indented code items in `CountCases`, `fits` ignoring `parts`, 3-part measured-threshold parsing, rejected empty titles/files/newline paths/later dependencies, full `ParseParts(RenderParts)` field round-trip, `WriteParts` without `## Rules`, `TickStep` by title/role/fallback preserving `## Parts`, paused/stopped autonomy during assessment, and heading-goal branch preservation.

## Local evidence

On Linux, against refreshed `origin/main` (`8533a130bb4c72d60ca9a95aea196399141a5b8b`) plus the verified 74a changes:

- `dotnet build native/Planwharf.Engine --no-restore`: exit 0; 0 warnings, 0 errors.
- `LC_ALL=C dotnet test native/Planwharf.Engine.Tests --no-restore`: exit 0; 3,593 passed, 0 failed, 0 skipped (including all 60 tests in `GoalSplittingTests`, `PlanFileTests`, and `OrchestratorGoalSplittingTests`). Under the host's default `it_IT.UTF-8` locale before the final test additions, 1 pre-existing locale-dependent test failed (`WorktreesTests.DropRemovesACopyGitNoLongerKnowsAndABranchAlreadyGone`, expecting English git stderr `"not a git repository"`).
- `dotnet test native/Planwharf.Native.Tests --no-restore`: exit 0; 450 passed, 0 failed, 0 skipped (including `EngineComparisonTests.Work_screen_approves_the_explicit_proposal_before_dispatch`).
- `dotnet test native/Planwharf.FakeCli.Tests --no-restore`: exit 0; 64 passed, 0 failed, 0 skipped.
- `node scripts/engineering/ci.cjs`: exit 0; syntax checks, patch checks, and all Node engine/engineering test scripts passed.
- `git diff --check` and `git diff --cached --check`: exit 0; no whitespace errors.
- `python3 .agents/check-updates.py`: exited 1 (`UNKNOWN`, GitHub API HTTP 403 rate limit exceeded); skill update check unavailable, no updates installed.

## Not run locally (for the owner / CI)

- GitHub Actions CI on Windows, macOS, and Linux after push/PR.
- Owner live trial (including the pending job 60 live GitHub trial).
- Push and merge remain for the owner.
