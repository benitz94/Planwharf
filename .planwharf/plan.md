# Work plan

## Goal

Close Job 52's remaining acceptance gap on the existing branch `planwharf/take-job-52-on-a-new-port-52-composition` (the sheet name `port/52-composition-root` was not created). Recover the fresh failed `node --test` run, name both failures, and fix their causes without weakening checks. Keep that run as evidence, validate the fixes on their own, and leave independent verification to the next slice. Update progress and this work plan, and commit locally. Keep the Native AOT linker exception documented. Do not push, merge, or publish, and do not touch existing worktrees.

## Base

origin/main 7a82bd0

## Branch

planwharf/take-job-52-on-a-new-port-52-composition

## Steps

- [x] Build (Grok Build Business)
- [ ] Verify (claude-sonnet-4-6)

## Rules

No push or merge. Files outside the goal are not touched.

## Done

Goal: Take Job 52 on a new `port/52-composition-root` branch from refreshed `origin/main` (7a82bd0), first turning the Job 51 row into "Done (#250)" in `docs/NEXT-WORK.md` and the progress page, then implement `native/Planwharf.Engine/Orchestrator.cs` as the composition root wiring the five orchestrator parts with the Execution bridge and ProjectHome under the sheet-46 invariants, with `OrchestratorTests.cs` integration tests, pure and scenario parity plus raised floors, and the temporary shims retired. Have another available model verify it independently, run the full §5.3 acceptance gates, keep the Native AOT blocker documented, update progress and the work plan, and commit locally without pushing or merging, preserving existing worktrees.
Summary: Recovered §5.3 worker results against final commit 33353093948c87b55725a37c92d9a8d5b7c3b28c. Eleven gates already had valid evidence, including the preserved fresh JavaScript result (attempt-358, engineering-logs/job52-verify-358, 447 logs) and the documented Native AOT linker exception. Re-ran only record.cjs, scenarios.cjs, and git diff --check; all exited 0. Added classifier tests, updated progress, and committed locally as 3f842608e3359fb191fa71d8d60a87ac31dbd154. No push, merge, or worktree change. Verified Job 52 §5.3 evidence against commit 33353093948c87b55725a37c92d9a8d5b7c3b28c. The thirteen sheet gates match the progress table, the fresh JavaScript logs remain at engineering-logs/job52-verify-358 (447 files), and the Native AOT linker exception was not re-run. Existing classifier tests passed (12). New tests exposed that an earlier pass hid a later failure, a scenario run counted without a final Release build, and a bad worker list threw. The classifier now keeps the latest matching result, requires the latest final build for suite and scenario gates, accepts quoted and equals-form filters, and treats non-lists as no evidence. All 18 tests passed. Committed locally as 8bc32bccfe085064f8e5d9cdeb4af60c81838809. No push, merge, or worktree change. The fresh project check at 2026-11-28T18:53:31Z failed: `node --test`, exit 1, 154.1 s, 840 passed, 2 failed, 842 tests. The lead's surviving tail is `engineering-logs/job52-fresh-failed-run-tail.txt` and does not name the failures. A push-guard replay with the same counts named `engine/provider-transport.test.cjs` and `engine/push-email.test.cjs`. A closed stdin on Windows (EOF) was marking a finished provider run as failed, and the noreply setup push could fail once under suite load; a named rejection is still a failure. Native AOT was not re-run. After the fix, push-guard `node --test` passed 844 and failed 0. Independent verification is still open.
Branch: planwharf/take-job-52-on-a-new-port-52-composition
Pushed: no
