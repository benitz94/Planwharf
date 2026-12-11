# Job 60: evidence and reproduction handoff

Inspected on 2026-12-10, branch `fix/pr-fix-in-background`, starting HEAD
`dbee2cfb2ea5f2cdc926b95d94e4aaa46a465281`. This slice changes only this report
and `native/Planwharf.Native.Tests/Job60ReproductionTests.cs`. Production code,
the work plan, original evidence and personal projects were not changed.

**Runtime reproduction is unavailable in this worker environment.** The focused
test command was attempted after each test-file edit and returned shell exit 127:
`/bin/bash: line 1: dotnet: command not found`. No C# test was compiled or executed.
Consequently this report establishes source observations and executable test
intent, not a confirmed historical cause or an observed red/green test result.
The diagnosing-bugs feedback-loop gate remains unmet; integration must run these
tests before treating the candidates below as experimentally confirmed.

## Historical evidence, read-only

Location follows `ServerHost.ResolveDataFolder`, which prefers an explicit
folder, then `PLANWHARF_DATA`, then `DefaultDataFolder`. On this Linux session
`PLANWHARF_DATA` and `XDG_CONFIG_HOME` are unset. `DefaultDataFolder` uses
ApplicationData with a home `.config` fallback. The available notebook is
`/home/benito/.config/Planwharf/data/plan.json`; its selected project's `planwharf`
entry points to `/home/benito/Projects/planwharf`.
`CSharpEngineConnection.AttemptsFolder` is `Path.Combine(DataFolder, ".attempts-plan")`;
its engine initialization supplies that folder as `OrchestratorOptions.Dir`.
No app connection was started to discover this; the resolver and initialization
were read, and the resolved files were inspected directly.

Evidence inventory under `/home/benito/.config/Planwharf/data/.attempts-plan`:

| Record | Observed evidence |
| --- | --- |
| `orchestrator.json` | `pullRequestFixes` is `[]`; `execution.timeline` contains no events whose type starts with `PR_FIX`. |
| `pr-fixes` | Directory does not exist. No historical PR worker logs, exit files, structured results or worker input files are available there. |
| `attempts.json` | Exactly one record, `attempt-1`, project `planwharf`, this slice's subtask ID, status `active`. It is not a past PR-fix attempt. |
| `logs/worker-input-5f754512-492b-47d1-9e2c-e90a858bb8b0.json` | Current slice input: attempt `attempt-1`, checkout folder, `results/attempt-1.exit.json` and `results/attempt-1.json` completion paths. |
| `logs/attempt-1.log` | Empty at inspection (0 bytes). |
| `results/attempt-1.txt` | Present, 17 bytes; no `PR_FIX_FAILED` or `PR_FIX_COMPLETED` markers. |
| `results/attempt-1.exit.json.process.json` | Process record present, PID 43858; a process record is not a completion record. |
| `results/attempt-1.exit.json`, `results/attempt-1.json` | Absent at inspection. This slice will write its own structured result afterward. |

The owner's prior failed clicks are reported in `docs/NEXT-WORK.md`, job 60
(table row 60), but their raw execution evidence is unavailable in this notebook.
Do not attribute those historical failures to a particular provider, exit code,
push rejection or launch error. No alternative personal notebook was launched.

Required startup check: `python3 .agents/check-updates.py` returned exit 1,
`UNKNOWN` for both ECC and Matt manifests because DNS resolution failed.
Neither upstream freshness nor local differences could be established.
`GLOSSARY.md` is absent; the documentation file search found no ADR files.
Required job 28 and job 60 requirements and `.planwharf/plan.md` were read.

## Reproduction command and fixtures

Run from the checkout root with the repository's .NET 10 SDK and restored packages:

```sh
dotnet test native/Planwharf.Native.Tests/Planwharf.Native.Tests.csproj --filter FullyQualifiedName~Job60ReproductionTests --no-restore --verbosity minimal
```

This command was attempted four times here; every attempt stopped before
compilation because `dotnet` is missing. Package restore, Linux test execution,
Windows/macOS execution and a live GitHub acceptance run were not performed.
Assertions express required safe behavior; they have not been inverted to make
the faulty baseline pass. Do not edit this test file in parallel repair slices;
integration owns any reconciliation after those slices finish.

| Test | Boundary and expected verdict on the inspected source (not executed) |
| --- | --- |
| `Failed_git_inspection_must_prevent_publication` (4 cases) | Calls real `PrCheck.FinishFix` with failed `status`, conflict `diff`, marker `grep`, or `rev-parse`; asserts no push and failure. Source predicts a push and failing assertion in each case. |
| `Failed_initial_head_read_must_prevent_preparation` | Calls real `PrepareWorktree` with failed HEAD read; source predicts `ok: true` and a failing assertion. |
| `Unsuccessful_worker_must_not_push_or_report_fixed` (5 cases) | Calls real `FixPullRequestAsync`, then waits for real context completion. Fake worker leaves no completion, malformed exit, nonzero exit, FAILED result, or mismatched attempt identity; fake Git reports an advanced HEAD. Asserts no push and final `failed`. Source predicts publication and a failing assertion. |
| `Runner_launch_preserves_model_folder_and_completion_paths` | Calls real `Runner.SpawnWorker` with an intercepted launcher. Reads its actual generated job file and checks provider, CLI, cwd and completion paths. Positive boundary control; source predicts pass. |

Fixtures use unique temporary roots, `Path.Combine`, fake `PrCommand` and
`OrchestratorOptions.RunCommand` delegates, and controlled JSON files. They invoke
no real provider, GitHub command or push. No path separator or line-ending
assumption is needed. The Runner control uses a linked folder equal to its worker
folder; it does **not** prove registration of an external PR worktree or execution
of the default native child launcher. Integration must cover both with a real
disposable local repository and FakeCli. The lifecycle tests intentionally use
an advanced HEAD despite failed completion: they isolate the authorization-to-push
decision rather than simulate a successful model repair.

## C# request and state trace

1. `EngineRoutes.PullRequests.cs`: `POST /api/prs/fix` parses project/number and
   awaits `Orchestrator.FixPullRequestAsync`; HTTP 200 means request accepted
   (`ok`, `started`), not worker completion. Rejected starts return 409.
2. `Orchestrator.PullRequests.cs`: registers a per-project active fix, reads the
   linked project, schedules `WithTeamAsync`/`RunPullRequestFixAsync`, and prepares
   `Dir/worktrees/<project>/pr-<number>/<fix-id>` through `PrCheck.PrepareFix`.
3. `PrepareFix` reads `gh pr view`, fetches origin head/base refs, adds a detached
   worktree from origin/head, merges base, reads failing jobs/logs. Model selection
   filters roster policy/roles/quota/saving mode. `BuildPullRequestWorkerInfo`
   copies the complete explicit model into `worker`; the worker must commit but
   must not push. Planwharf owns publication.
4. `CSharpEngineConnection` wires `SpawnWorker = SpawnWorkerOverride ?? LaunchWorker`.
   `LaunchWorker` calls `Runner.SpawnWorker`. Runner checks workspace binding,
   writes the job file and starts the native process with `--job-file`.
   `ProjectWorkspace.RegisteredWorktree` checks actual Git worktree registration
   and expected data-root/project/mega/subtask path. This safety boundary must stay.
5. Worker output lives under `Dir/pr-fixes/<project>/<fix-id>/<retry>/` as
   `worker.log`, `result.json`, `exit.json`; text evidence uses
   `Dir/pr-fixes/<fix-id>-<retry>.result`. The shallow text path lets the workspace
   validator recover the same data root. Runner writes a process sidecar first,
   validates structured identity/status and writes an exit record on completion.
6. PR lifecycle waits for exit-file existence, process death, stop or 90-minute
   timeout, examines refusal text, and calls `FinishFix`. That method inspects
   conflicts/changes, commits if needed, compares HEAD and pushes
   `origin HEAD:refs/heads/<headRefName>` without force. Rejected pushes set `kept`;
   lifecycle retains the worktree and adds its path to the outcome note.
7. `Done` persists `pullRequestFixes` and timeline success/failure, then cleanup
   removes live state and, unless kept, the worktree. `GET /api/prs` joins
   `PullRequestContext` with `PrPanel.PullRequestPanelAsync` and fake/live `gh` data.
   `PrPanel.Decorate` maps persisted `fixed` to `fixStatus: fixed` and live entries
   to `running`/`fixProgress`. `PanelViews.Row` maps model/stage/activity;
   `MainWindow.FixPullAsync` refreshes after acceptance, polls while fixing, and
   renders success/failure. False lifecycle success therefore reaches the panel.

## Ranked candidates and falsifiable predictions

These are source-derived candidates, pending the red run required by the
diagnosing-bugs skill. They are not explanations proved against historical logs.

1. **Unchecked completion authorizes publication.** The wait returns no typed
   outcome; lifecycle does not validate `result.json` or parse exit status before
   `FinishFix`. Its missing-exit check runs only *after* publication and only when
   nothing changed. Prediction: an advanced HEAD plus any controlled failed
   completion in the lifecycle theory still causes a push. Requiring correlated
   COMPLETE plus exit 0 before finalization should make those cases pass.
2. **Failed Git inspections become empty successful observations.** Initial HEAD,
   conflict diff, git-dir, status and final HEAD reads use stdout without checking
   status; marker grep errors other than its normal no-match status are ignored.
   Prediction: the four `FinishFix` cases push despite a controlled read error,
   and failed initial HEAD preparation returns success. Checking each command's
   result should prevent publication/preparation in exactly those cases.
3. **Remote identity is underspecified.** `PrepareFix` requests only branch/base
   names, state, checks and mergeability, then assumes origin is the PR head's
   repository. Prediction: fork/incorrect-origin fixtures cannot establish the
   correct publish target from this metadata alone. This is not yet a runtime
   regression fixture in this slice; the Git owner must add one before repair.
4. **Outcome vocabulary collapses distinct results.** `Done` maps completion to
   `fixed`; the no-worker no-change/rerun path can be completion without any pushed
   fix. Prediction: panel fixtures for no-change, rerun-only and push success
   currently share successful-fix state. The panel owner should reproduce this
   through the actual route mapping before changing presentation.

The inspected source already checks fetch/worktree-add failures, copies explicit
provider/CLI values, uses a detached worktree, blocks worker push through ordinary
runner policy, and keeps work after a rejected push. Preserve these behaviors.
Their presence does not prove that the installed app used this exact code or that
the native launcher successfully started a PR worker during the missing attempts.

## Repair ownership and boundary contracts

| Owner | Required repairs and validation |
| --- | --- |
| ST-02 lifecycle/native launch | Run the unsuccessful-completion tests first. Introduce a typed/structured completion gate before committing or pushing; correlate attempt/result/subtask/mega identities. Require valid COMPLETE and successful process exit. Distinguish missing, malformed, nonzero, refused, stopped and timed-out work. End workers on stop/timeout; do not let an exhausted refusal retry fall through to publication. Preserve explicit enabled Worker provider/CLI selection and workspace validation. Prove actual native child launch with FakeCli, not only a callback that writes success. |
| ST-03 Git operations | Run failed-read tests first. Check each consequential read/write command, including staging, commit, HEAD and conflict inspection. Treat grep exit 1 as no matches; other errors fail. Establish supported PR head repository/branch identity and refreshed starting commit. Publish only the validated PR head branch, with no force push; reject unsupported forks or mappings explicitly. Add command-failure, fork/wrong-target, commit-failure, concurrent-update and push-rejection tests. |
| ST-04 route/panel | Preserve acceptance versus completion semantics. Render running model/stage and final published/no-change/worker-failed/stopped/push-refused outcomes from actual context. A pushed fix does not mean GitHub checks passed. Preserve history, filters, pagination, Strings and completion refresh behavior. Add route and headless mapping tests. |
| ST-05 integration | Execute these unrun tests and record observed baseline failures before repairs are accepted. Reconcile contracts, test native POST through real launch with FakeCli, and prove a deliberately failing fixture check becomes passing with the commit on the same PR branch in a disposable local remote. Prove base branch and original folder unchanged; cover refusal/stop/rejected-push and final GET. Own shared configuration and owner acceptance documentation. |

Recommended shared contracts (semantic requirements; field names may be agreed
by the repair owners without modifying this reproduction file):

- **Prepared fix:** validated repository identity and head branch, original/refreshed
  head SHA, worktree path, base branch and initial failure/conflict details. Any
  failed preparation command is an error, never a clean starting state.
- **Worker completion:** current identity, explicit provider/model, exit code,
  validated structured status and reason. A process sidecar, log message, file
  existence or changed HEAD alone is not permission to publish.
- **Publication:** an explicit outcome such as published/no-change/failed/stopped,
  plus reason, branch and before/after commit when known. A rejected push must
  retain recovery work and expose its exact location. An absent/failed HEAD read
  cannot mean no-change or success. Preserve recoverable commits on post-work
  inspection errors as well as push rejection.
- **Cancellation:** check stop before entering publication; pass a cancellation
  contract into the Git boundary so a stop during inspection/commit cannot fall
  through to a later push. Report a stop truthfully if publication already began;
  do not promise an in-flight remote push was undone. No force/reset workaround.
- **Panel state:** acceptance and live progress are separate from persisted final
  outcome. Persist publication failure and retained path before removing live state;
  GET after completion must expose that final outcome. Keep GitHub check state
  independent from whether a fix commit was published.

Assumptions: background-fix approval authorizes Planwharf publication solely to the
selected PR's existing supported head branch; ordinary workers remain unable to
push. Unknown repository mappings fail explicitly. No real GitHub write, model
call, project push/merge or plan update was attempted in this diagnostic slice.

## Validation and handoff limits

`git diff --check` passed after the initial report and after the final additions.
The report was decoded as UTF-8 and its runtime-unavailability caveat checked.
Those checks validate patch hygiene only. They are not test or compilation proof.
The delivered C# file contains eleven cases (five lifecycle failures, four Git
inspection failures, one preparation failure and one launch boundary control).
No observed C# failure output exists yet; do not describe the predicted assertions
above as reproduced failures. Baseline red output is the first required action
for the next slice with an SDK.

For the owner/integration to check: SDK restore/build and focused tests, complete
engine/native/FakeCli suites, Windows/macOS/Linux CI, and deliberate-failure PR
acceptance on GitHub. Job 60 must remain unaccepted until that acceptance occurs.
