# Job 60 repair reproduction

Status: reproduction in progress. This report records fresh observations from the PR #291 repair checkout. It does not replace the historical reports or the existing untracked repair baseline.

## Checkout

- Branch: `fix/pr-fix-in-background`.
- Local HEAD before testing: `e80c82695f8867113fe9feeb011a61ab479511ca`.
- Initial `git status --short`: only `?? docs/engineering/job60-repair-baseline.md`.

## Fresh PR evidence

`gh pr view 291 --json headRefOid,headRefName,comments,reviews` exited 0. Its head was `e80c82695f8867113fe9feeb011a61ab479511ca`, equal to local HEAD; branch was `fix/pr-fix-in-background`. It returned one issue comment and no reviews. `gh api repos/benitz94/Planwharf/pulls/291/comments` exited 0 and returned `[]`, so no subsequent review comments were present in that response.

The [owner's December 10 issue comment](https://github.com/benitz94/Planwharf/pull/291#issuecomment-7602731638) was also retrieved directly with `gh api repos/benitz94/Planwharf/issues/comments/7602731638` (exit 0). Its reported **eleven Job 60 failures** are:

- Five `Job60ReproductionTests.Unsuccessful_worker_must_not_push_or_report_fixed` data cases (`Assert.True()` failures).
- Two `Job60PullRequestRoutesTests` cases: `Get_prs_maps_the_persisted_publication_outcome_through_the_real_route` and `Post_fix_reports_acceptance_without_claiming_background_completion` (`ArgumentException` for `options` in `Orchestrator.Create`).
- Four `Job60EndToEndTests.Native_fix_publishes_only_a_completed_unstopped_worker` modes (expected HTTP 200, actual 500).

The comment reports another failure, `EngineRoutesTests.Projects_post_creates_project_with_folder_and_rolls_back_empty_dir_on_save_error`, as pre-existing on `main` when run as root. It is separate from the eleven Job 60 cases. The comment's prior Linux counts were Engine 3550 passed and Native 436 passed, 12 failed; these are the owner's results, not this run's counts.

## Environment

`dotnet --info` exited 0: SDK 10.0.115, `Microsoft.NETCore.App` and `Microsoft.AspNetCore.App` 10.0.15, Ubuntu 26.04 x64. The project's session-start skills check had already succeeded before this assigned part: upstream ECC and Matt updates were available, no local differences were reported, and no updates were installed. This part did not rerun it.

## Native suite, observed on this checkout

Command: `dotnet test native/Planwharf.Native.Tests --verbosity normal`. Exit **1** after successful NuGet restore and compilation. VSTest reported **448 total, 437 passed, 11 failed**, no skipped count. Build had zero errors and two existing `CS8619` nullability warnings in `native/Planwharf.Native/Core/CSharpEngineConnection.cs` at lines 1099 and 1101. This worker ran as UID 1000 (`id -u`); `EngineRoutesTests.Projects_post_creates_project_with_folder_and_rolls_back_empty_dir_on_save_error` **passed** here. Thus this run contains exactly the eleven owner-reported Job 60 failures, with no root-dependent twelfth failure.

Observed failed cases and stacks:

| Group | Cases | Failure and stack frame |
| --- | --- | --- |
| Worker lifecycle | `failed-result`, `malformed`, `missing`, `wrong-identity`, `nonzero` | All five: `Assert.True() Failure`, expected `True`, actual `False`, at `Job60ReproductionTests.cs:162` in `Unsuccessful_worker_must_not_push_or_report_fixed`. |
| End to end | `worker-failure`, `publish`, `reject`, `stop` | All four: `Assert.Equal() Failure`, expected HTTP `200`, actual `500`, at `Job60EndToEndTests.cs:73` in `Native_fix_publishes_only_a_completed_unstopped_worker`. |

The two route failures are included in VSTest's total of eleven; their detailed frames are captured by the focused rerun below. The route and end-to-end failures happen before their later publication and panel assertions execute. The end-to-end POST uses `EngineRoutes.DispatchAsync`; its catch handler logs the actual exception to the diary and returns a generic 500 body. The HTTP assertion alone does not establish the underlying exception.

## Focused route reproduction

Command: `dotnet test native/Planwharf.Native.Tests --no-build --no-restore --filter FullyQualifiedName~Job60PullRequestRoutesTests --verbosity minimal`. Exit **1**; **2 failed, 0 passed, 0 skipped, 2 total**. Both cases throw `System.ArgumentException: Value does not fall within the expected range. (Parameter 'options')` at `Planwharf.Engine.Orchestrator.Create(OrchestratorOptions options)` in `Orchestrator.cs:293`, called from `Job60PullRequestRoutesTests.World..ctor()` at line 72. Their test entry frames are lines 29 and 13, respectively. `Orchestrator.Create` line 293 requires `Attempts` or `AttemptAdapter`; the fixture's options set neither. No route request runs in either case.

## Engine suite

Command: `dotnet test native/Planwharf.Engine.Tests --verbosity minimal`. Exit **0** after restore and compilation; **3,550 passed, 0 failed, 0 skipped, 3,550 total**, duration 52 seconds. This is a local Linux run, not Windows/macOS CI.

## Repair handoff

- Lifecycle fixture owner: all five `Unsuccessful_worker_must_not_push_or_report_fixed` cases fail at `Assert.True(spawned)` (`Job60ReproductionTests.cs:162`). The callback that writes controlled worker evidence was never reached. Determine the actual pre-launch result from `PullRequestContext("fixture")` and make the disposable fake Git/PR/model data satisfy production's preparation and model-selection contracts. Keep the post-launch missing, malformed, nonzero, failed-result and wrong-identity assertions meaningful; this run does not demonstrate a production publication defect.
- Route fixture owner: supply an isolated `AttemptEngine` or appropriate `AttemptAdapter` in `Job60PullRequestRoutesTests.World`; then rerun both cases and inspect any later failures. The current trace establishes fixture construction failure, not route behavior.
- End-to-end fixture owner: all four modes receive HTTP 500 from POST `/api/prs/fix` at `Job60EndToEndTests.cs:73`, before worker, publication, and panel assertions. Capture the route's actual exception from the diary or a scoped diagnostic seam; the generic 500 does not identify its cause. Coordinate any shared route initialization or production correction with integration.
- Integrator: shared build and production files are outside this part's scope. Both project suites restored and compiled; the observed errors do not demonstrate a build-file blocker. Re-run the eleven cases and both full suites after repairs. Keep the root-sensitive project-creation issue distinct: it passed here as non-root, while the owner reports it also fails on `main` as root. Do not mark the full root-run suite green without resolving or separately reporting that issue.

The original untracked baseline and historical reports were not edited. No personal project was dispatched and no real remote was pushed. Owner live acceptance, Windows/macOS CI, publishing, and merge were not run in this part.
