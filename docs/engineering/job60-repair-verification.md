# Job 60 repair verification

Status: PR #291 repairs integrated and verified locally on Linux (.NET 10); owner acceptance, live GitHub trial, and Windows/macOS CI remain pending. This document records observed commands and outcomes on `fix/pr-fix-in-background` without altering `docs/engineering/job60-repair-baseline.md` or earlier reports.

## Environment and starting state

- Branch / PR head: `fix/pr-fix-in-background` (`e80c82695f8867113fe9feeb011a61ab479511ca`, matching `gh pr view 291`).
- OS / Runtime: Ubuntu 26.04 x64 (`ubuntu.26.04-x64`), `.NET SDK 10.0.115` (`Microsoft.NETCore.App` / `Microsoft.AspNetCore.App` `10.0.15`), `id -u` = `1000` (non-root), default shell locale `LANG=it_IT.UTF-8`.
- Session skills check (`python3 .agents/check-updates.py`): exit `0`; upstream updates available for `affaan-m/ECC` (`security-review`, `accessibility`) and `mattpocock/skills`; none installed.

## Integrated fixes on top of `e80c826`

1. `native/Planwharf.Native.Tests/Job60ReproductionTests.cs` (ST-02): added `modelRouting = "configured"` to the synthetic Codex worker model, added `provider` and `model` fields to `exit.json`, aligned `NotebookProject` repo to `"owner/repo"`, created the worktree directory in mocked `git worktree add`, and asserted specific failure reasons in `context["fixes"][0]["text"]` for all five `Unsuccessful_worker_must_not_push_or_report_fixed` cases.
2. `native/Planwharf.Native.Tests/Job60PullRequestRoutesTests.cs` (ST-03): supplied `AttemptEngine` in `OrchestratorOptions`, wrote schema-valid notebook fixtures (`Plan.Validate`), persisted/reloaded `pullRequestFixes`, and synchronized background acceptance vs completion.
3. `native/Planwharf.Native.Tests/Job60EndToEndTests.cs` (ST-03 & ST-04): wrote schema-valid notebook fixtures, reopened `Orchestrator` before `GET /api/prs`, bounded git/worker cleanup, canonicalized `cwd` comparison with `ProjectWorkspace.LinkedWorkspace` for macOS symlink safety, and read `worker.log` with shared file access (`FileShare.ReadWrite | FileShare.Delete`) for Windows compatibility with async log draining.
4. `native/Planwharf.Engine/Orchestrator.PullRequests.cs` & `native/Planwharf.Engine.Tests/OrchestratorPullRequestsTests.cs` (ST-04): set `publicationOutcome = "failed"` before `Done("PR_FIX_FAILED", ...)` when `failing.Count > 0 && conflicts.Count == 0` and the worker changed nothing, preventing `"no-change"` from masking a failed fix in `GET /api/prs` / the panel; added `Assert.Equal("failed", ...)` in `FixPullRequestAsync_fails_when_worker_does_not_start_exits_without_result_or_changes_nothing`.

## Verified test commands (after final code edit)

| Command | Exit | Total | Passed | Failed | Skipped | Notes |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| `dotnet test native/Planwharf.Native.Tests --verbosity normal` | 0 | 448 | 448 | 0 | 0 | 58.0896 s; 0 warnings, 0 errors. All 11 reported Job 60 cases and all 17 `Job60*` cases passed. |
| `dotnet test native/Planwharf.FakeCli.Tests --verbosity normal` | 0 | 64 | 64 | 0 | 0 | 0.5720 s; 0 warnings, 0 errors. |
| `dotnet test native/Planwharf.Engine.Tests --verbosity normal` (`LANG=it_IT.UTF-8`) | 1 | 3550 | 3549 | 1 | 0 | 53.2550 s; 0 build warnings/errors. Single failure is pre-existing locale-dependent `WorktreesTests.DropRemovesACopyGitNoLongerKnowsAndABranchAlreadyGone`. |
| `LC_ALL=C dotnet test native/Planwharf.Engine.Tests --no-build --no-restore --verbosity normal` | 0 | 3550 | 3550 | 0 | 0 | 53.2155 s; 0 warnings, 0 errors. Includes all 91 PR/publication Engine tests (`OrchestratorPullRequestsTests`, `Job60PrPublicationTests`, `PrCheckTests`, `PrPanelTests`) and `ScenarioParityTests`. |
| `dotnet build native/Planwharf.Engine -c Release --no-restore && dotnet build native/Planwharf.FakeCli -c Release --no-restore` | 0 | — | — | — | — | Executed after final code edit; 0 warnings, 0 errors (AOT analyzers enabled). |

### Confirmation of the eleven owner-reported Job 60 cases

All eleven cases listed in PR #291 comment `#issuecomment-7602731638` executed and passed in the final `dotnet test native/Planwharf.Native.Tests --verbosity normal` run:

1. `Job60ReproductionTests.Unsuccessful_worker_must_not_push_or_report_fixed(outcome: "missing")` — Passed (10 ms)
2. `Job60ReproductionTests.Unsuccessful_worker_must_not_push_or_report_fixed(outcome: "malformed")` — Passed (11 ms)
3. `Job60ReproductionTests.Unsuccessful_worker_must_not_push_or_report_fixed(outcome: "nonzero")` — Passed (10 ms)
4. `Job60ReproductionTests.Unsuccessful_worker_must_not_push_or_report_fixed(outcome: "failed-result")` — Passed (13 ms)
5. `Job60ReproductionTests.Unsuccessful_worker_must_not_push_or_report_fixed(outcome: "wrong-identity")` — Passed (11 ms)
6. `Job60PullRequestRoutesTests.Get_prs_maps_the_persisted_publication_outcome_through_the_real_route` — Passed (3 ms)
7. `Job60PullRequestRoutesTests.Post_fix_reports_acceptance_without_claiming_background_completion` — Passed (21 ms)
8. `Job60EndToEndTests.Native_fix_publishes_only_a_completed_unstopped_worker(mode: "publish", expected: "published")` — Passed (3 s)
9. `Job60EndToEndTests.Native_fix_publishes_only_a_completed_unstopped_worker(mode: "worker-failure", expected: "failed")` — Passed (3 s)
10. `Job60EndToEndTests.Native_fix_publishes_only_a_completed_unstopped_worker(mode: "stop", expected: "stopped")` — Passed (3 s)
11. `Job60EndToEndTests.Native_fix_publishes_only_a_completed_unstopped_worker(mode: "reject", expected: "push-refused")` — Passed (3 s)

## Unrelated / pre-existing failures and remaining limitations

- **Pre-existing root-sensitive failure (`EngineRoutesTests.Projects_post_creates_project_with_folder_and_rolls_back_empty_dir_on_save_error`)**: Passed in this non-root environment (`id -u` = `1000`, 4 ms). Per PR #291 comment `#issuecomment-7602731638`, this test pre-exists as failing on `main` when tests run as `root` (directory `0555` permissions do not block `root` writes). Not a Job 60 regression; left unchanged.
- **Pre-existing locale-sensitive failure (`WorktreesTests.DropRemovesACopyGitNoLongerKnowsAndABranchAlreadyGone`)**: Failed under `LANG=it_IT.UTF-8` because `git` emitted `"fatal: non è un repository Git"` while the pre-existing `origin/main` test asserts `"not a git repository"`. Passes under `LC_ALL=C`. Left unchanged outside Job 60 scope.
- **Unrun checks / pending items**: Windows and macOS GitHub Actions CI, root-user execution of `Planwharf.Native.Tests`, and the owner's live GitHub trial (`docs/engineering/job60-owner-acceptance.md`) were not executed here. Job 60 remains open (`In review (#291); owner live trial pending`) until the owner performs the live trial. No push, merge, reset, or real remote publication occurred.
