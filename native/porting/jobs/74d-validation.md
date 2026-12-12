# Job 74d validation — merge-driven split continuation and announcements

Status: **Verified** on `feat/split-big-goals-continue` (from `origin/main` `840539f9c3a7a36fedff37890a71a11adac41285`, PR #299 for 74c merged at `840539f9c3a7a36fedff37890a71a11adac41285`). Parent job 74 stays `To do` in `docs/NEXT-WORK.md` until 74d is merged. Windows/macOS CI, owner live trial, push, pull request, and merge remain for the owner.

## Scope and assumptions

- **Branch PR merge detection (`PrPanel.ReadBranchPullRequestAsync`, `GoalSplitting`, `PlanFile`):** `PrPanel.ReadBranchPullRequestAsync` invokes `gh pr list` across `merged`, `closed`, and `open` via an injectable `PrCommand` (`PrPanel.SpawnRun` by default) and confirms `MERGED` only when an entry has exact `headRefName`, state `MERGED` (case-insensitive), and a non-empty valid `mergedAt` timestamp; closed PRs without `mergedAt` report `CLOSED`, and missing/failing/malformed `gh` output stays `UNKNOWN`. `GoalSplitting` provides `NextReadyPart`, `AllPartsMerged`, `PartMergedStartedMessage`, and `AllPartsMergedMessage`. `PlanFile` exposes `RunGh`, `PrepareNextPart`, and multi-part `UpdatePartStatus` (`building` -> `built` -> `merged`), retaining `Original goal:`, prior commits, and CRLF/LF line endings.
- **Orchestrator chain continuation and recovery (`Orchestrator.GoalSplitting`, `Orchestrator.Autonomy`, `Orchestrator.Work`):** `GoalSplitTickAsync` / `GoalSplitContinueProjectAsync` serialize per-project continuation across `built` -> `merged` -> `preparing` -> `prepared` -> `tasked` -> `proposed`, pause on closed-without-merge PRs (`GOAL_PART_PR_CLOSED`), owner Stop/Pause (`OWNER_STOPPED`), part failures (`PART_FAILED` / `GOAL_PART_FAILED`), or plan/preparation failures (`GOAL_SPLIT_PAUSED`), enforce `Autonomy.LIMITS.MaxMegaTasks`, deduplicate starts with `part-started:<partId>`, preserve Gold and crew across parts `1..N`, start each ready part on its branch from refreshed `origin/main`, and complete autonomy with `GOAL_REACHED` only when all saved parts are `merged`.
- **Monitor, app/phone announcements, and localization (`CSharpEngineConnection`, `EngineRoutes`, `WorkAlerts`, `Phone`, `ProjectView`, `Strings`):** `CSharpEngineConnection` runs `Orchestrator.GoalSplitTickAsync()` in `RunMonitorTickCoreAsync`, wires `OrchestratorOptions.RunCommand` (`RunCommandOverride` / `EngineRoutes.PullCommand` / `PrPanel.SpawnRun`), and passes `Orchestrator.Store` into `PhoneSnapshot(snap, store)` so `PhoneNotifier` delivers split-chain announcements (`chainAlert`) to Telegram and ntfy without startup replay or duplicate generic alerts while non-split `ProjectSnapshot` / `EngineComparisonTests` key parity stays exact. `WorkAlerts.Decide` emits custom split-chain desktop alerts, `ProjectViews.Split` maps multi-part statuses across parts `1..N`, and `ProjectViews.StopLabels`/`StopSentences` register `GOAL_PART_BUILT`, `GOAL_PART_PR_CLOSED`, `GOAL_SPLIT_PAUSED`, and `GOAL_PART_FAILED` in `Strings.Keys` with explicit Italian translations in `Strings.Italian`.
- **Assumptions:** Continuation runs in background monitor ticks alongside `AutonomyTickAsync`; `PhoneNotifier` uses `PhoneSnapshot(snap, Orchestrator.Store)` with `PhoneFetchOverride ?? EngineRoutes.PhoneFetch.Value` when set; all three `gh pr list` queries (`merged`, `closed`, `open`) must return readable JSON arrays before making a merge/closed decision.

## Commands run locally on Linux

| Command | Observed result |
| --- | --- |
| `python3 .agents/check-updates.py` | Exit 0; upstream ECC (`security-review`, `accessibility`) and listed Matt Pocock skill updates available; no local-difference warning. No updates installed. |
| `LC_ALL=C dotnet build native/Planwharf.Engine` | Build succeeded; 0 Warning(s), 0 Error(s). |
| `LC_ALL=C dotnet test native/Planwharf.Engine.Tests` | Passed: 3,713 passed, 0 failed, 0 skipped (54 s; includes `PrPanelTests`, `GoalSplittingTests`, `PlanFileTests`, `PhoneTests`, `OrchestratorGoalSplittingTests`, `OrchestratorAutonomyTests`, `OrchestratorWorkTests`, `StringsTests`, and `LiteralStringTests`). |
| `LC_ALL=C dotnet test native/Planwharf.Native.Tests` | Passed: 472 passed, 0 failed, 0 skipped (54 s; includes `WorkAlertsTests`, `GoalSplitCardTests`, `EngineRoutesTests`, `LocalizationTests`, `ProjectViewTests`, `CSharpEngineConnectionTests`, and all 20 `EngineComparisonTests`; `EngineRoutesTests | GoalSplitCardTests`: 54 passed). Clean native build emits two pre-existing baseline `CS8619` warnings in `CSharpEngineConnection.cs` lines 1133 and 1135 (`FetchPlansAsync` / `ReadClaudeQuotaWithHttpAsync`); 0 warnings in 74d changes. |
| `LC_ALL=C dotnet test native/Planwharf.FakeCli.Tests` | Passed: 64 passed, 0 failed, 0 skipped (228 ms). |
| `node scripts/engineering/ci.cjs` | Exit 0; all syntax, working/staged/PR patch checks, and Node engine/engineering test suites passed. |
| `git diff --check` | Exit 0; no whitespace errors. |

## Independent verification (ST-05 & ST-06)

Reviewed the whole 74d diff against the sheet's 74d rules (`74-split-big-goals.md`, "74b to 74d: the whole behaviour"):

- Merge evidence: `PrPanel.ReadBranchPullRequestAsync` requires exact `headRefName`, `MERGED` and a parseable `mergedAt`; the orchestrator checks `mergedAt` again. Open, missing and unreadable `gh` output wait without any state change; a closed PR without a merge pauses the chain (`GOAL_PART_PR_CLOSED`).
- Next part: `NextReadyPart` picks the lowest suggested part whose dependencies are all merged; `PrepareNextPart` switches from refreshed `origin/main` (asserted: `switch --no-track -c <branch> origin/main`). Deduplication uses `part-started:<partId>` in `goalSplit.startedKeys` and `savingNotes`; recovery after a restart is tested at every stage boundary.
- Announcements: a `Note`, then `goalSplit.chainAlert` read by `WorkAlerts.Decide` (custom message, no duplicate generic alert) and by `PhoneNotifier` (ntfy + Telegram, no replay at startup). The message text matches the sheet: "Part 1 of N was merged: Planwharf started part 2, <title>."
- Stop, failure and limits: Stop and pause-after-current, turning autonomy off, a failed or blocked part MegaTask, and any other autonomy stop all pause the chain until Resume or Let the crew do it. `LIMITS.MaxMegaTasks` is checked before preparing and again before approving. `GOAL_REACHED` is set only when `AllPartsMerged`.
- Wiring `OrchestratorOptions.RunCommand` in `CSharpEngineConnection` also sends the PR-fix commands (`Orchestrator.CreatePrCheck`) through `PrPanel.SpawnRun`. That path applies the same `GIT_*` environment cleaning for `git` and `gh` as `RunPullRequestCommand`, so job 60 behaviour does not change.
- ST-05 defect fixed: `ReadBranchPullRequestAsync` reported `CLOSED` when a part branch had both a closed pull request and a newer open replacement, so the chain paused while the owner was still working. An open pull request now wins over a closed one (still never over a confirmed merge). Regression test: `PrPanelTests.Branch_reader_waits_when_a_closed_pull_request_was_replaced_by_an_open_one`.
- ST-06 defect fixed: When autonomy was enabled and a split chain paused (`GOAL_PART_PR_CLOSED`, `GOAL_SPLIT_PAUSED`, `GOAL_PART_FAILED`, or matching `pauseReason`), calling `ResumeAsync` cleared `chainPaused` without clearing `settings["stopReason"]`, causing `GoalSplitContinueCoreAsync` to return `false` before approving part 2+. `GoalSplitUnpause` now clears the split pause `stopReason` on enabled autonomy settings (while `MaxMegaTasks` continues to be enforced before preparing and approving). Regression test: `OrchestratorGoalSplittingTests.Closed_pr_under_autonomy_resumes_via_resume_once_replacement_merges`.
- Re-ran on Linux after the final ST-06 verification fix: `Planwharf.Engine` build 0 warnings/0 errors, `Planwharf.Engine.Tests` 3,713 passed, `Planwharf.Native.Tests` 472 passed, `Planwharf.FakeCli.Tests` 64 passed, `node scripts/engineering/ci.cjs` exit 0, `git diff --check` exit 0.
- Not changed: chain announcements (`chainAlert.text`) and engine notes are English, as other engine notes are; the Italian UI shows them as they are.
- Minor note, not changed: turning autonomy off on a project whose split chain is manual also pauses that chain; Resume continues it.

## For the owner to check

- GitHub Actions CI on Windows, macOS, and Linux after push.
- Manual end-to-end live trial with real GitHub pull requests and Telegram/ntfy alerts.
- Push (`git push -u origin HEAD`), pull request, and merge (parent row `74` remains `To do` until `74d` is merged).
