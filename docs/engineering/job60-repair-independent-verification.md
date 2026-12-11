# Job 60 independent verification

Status: COMPLETE for ST-05 local verification; owner acceptance remains pending.

This separate ST-05 report preserves the baseline and prior execution evidence.
The reported regression inventory is five unsuccessful-worker cases, two route
cases failing construction, and four end-to-end cases returning HTTP 500.
The root-dependent project-creation failure is separate from those eleven cases.

Validation uses disposable test fixtures; no personal projects, remote publication,
branch changes, or commits are authorized by this verification.

## Independent observations

- Local HEAD remains `e80c82695f8867113fe9feeb011a61ab479511ca` on
  `fix/pr-fix-in-background`. No source changes were needed by this verifier.
- The baseline SHA-256 before and after verification is
  `774373a11c8ae2f29d0b641189d4d68dce6194120dcf17f22191b251540836bd`.
  Historical reports remain unchanged. The corrected eleven-case inventory is
  recorded separately rather than rewriting the original baseline.
- The repaired worker fixtures assert launch, absence of push, failed outcome,
  and the specific reason for each of the five controlled failures.
- Route fixtures supply `AttemptEngine`, validate their notebook, and test
  acceptance before background completion and persisted panel state.
- End-to-end cases launch native/FakeCli children with explicit Codex model
  identity, check published tree contents against the failing fixture, preserve
  base/original workspace, and retain recovery work for unsuccessful outcomes.
  Panel results are checked after reopening the orchestrator.
- Clarification to the reproduction handoff: the original end-to-end assertion
  at line 73 was the final **GET /api/prs**, not the initial POST. Source at HEAD
  and the repaired test agree with ST-03's later diagnosis. Invalid notebook
  data caused that final panel read to fail; earlier worker assertions ran.
- The one-line production change records `failed` when a completed worker
  changes nothing while checks still fail. The strengthened Engine assertion
  exercises this outcome; its full-suite execution passed.
- Job 60 remains `In review (#291); owner live trial pending` in NEXT-WORK.
  BUILT-WITH-PLANWHARF contains the #291 row with qualified observed results.

## Independently executed checks

Environment: Linux, .NET SDK `10.0.115`, UID `1000`. Although
`LANG=it_IT.UTF-8`, this verifier's inherited `LC_ALL=C.UTF-8` takes precedence.
This differs from the integrator's effective Italian locale.

| Command | Exit | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: | ---: |
| `dotnet test native/Planwharf.Native.Tests --verbosity normal` | 0 | 448 | 0 | 0 |
| `dotnet test native/Planwharf.Engine.Tests --verbosity normal` | 0 | 3550 | 0 | 0 |
| `dotnet test native/Planwharf.FakeCli.Tests --verbosity normal` | 0 | 64 | 0 | 0 |
| `LC_ALL=it_IT.UTF-8 dotnet test native/Planwharf.Engine.Tests --no-build --no-restore --filter FullyQualifiedName~DropRemovesACopyGitNoLongerKnowsAndABranchAlreadyGone --verbosity normal` | 1 | 0 | 1 | 0 |

The three full suites restored and compiled successfully with zero build
warnings/errors. Their test durations were 1.0163 minutes, 53.6045 seconds and
0.5574 seconds respectively. Restore worked with the available package cache;
this does not claim a cache-empty download was tested. No permission restriction
blocked worker restore or execution.

The Native log explicitly records all five `Unsuccessful_worker` outcomes
(`missing`, `malformed`, `nonzero`, `failed-result`, `wrong-identity`), both route
cases, and all four end-to-end modes (`publish`, `worker-failure`, `stop`,
`reject`) as Passed. All six additional Job60 reproduction controls passed too.
Raw stdout/stderr is retained separately in `.planwharf/verification-attempt-12/`:
`native.log`, `engine-default.log`, `fakecli.log`, and `engine-italian.log`.

`python3 .agents/check-updates.py` exited 0: upstream ECC accessibility/security
and Matt skill changes are available; no local differences were reported and
no updates were installed. `git diff --check` passed.

## Separate existing limitations

The focused Italian-locale run reproduced the English-substring assertion
failure in `WorktreesTests.DropRemovesACopyGitNoLongerKnowsAndABranchAlreadyGone`.
Git emits Italian text rather than `not a git repository`. A byte comparison
confirmed that entire test file is unchanged from local `origin/main`.
Accordingly, the Engine pass above is qualified by its effective C.UTF-8 locale;
this is not an all-locales pass.

`EngineRoutesTests.Projects_post_creates_project_with_folder_and_rolls_back_empty_dir_on_save_error`
passed as UID 1000. A source comparison confirmed that method is unchanged from
local `origin/main`. Its Unix permission-based save failure can be bypassed by
root, matching the owner's separate review report. Root execution was not run
here and no root-suite pass is claimed. Neither issue is a Job 60 regression.

## For the owner to check:

- Cross-platform GitHub CI, including Windows and macOS; no CI run is claimed here.
- Root-user behavior and the separately reproduced locale-sensitive test.
- The live GitHub trial in `job60-owner-acceptance.md` before accepting Job 60.
- Review and publish the preserved working changes when ready; this worker did
  not push, merge, or publish.
