# Job 76 independent verification

Verified on `fix/concurrent-accounts-dispose` at base `d62f49eadadc853fa2b85437ad05d2eb2e933a05`.
Diagnosis and implementation files were left as historical evidence. This report records a separate
inspection and the commands run for this slice. No production source was edited here.

## Environment

- Linux `benito-B650-AORUS-ELITE-AX`, kernel `7.0.0-48-generic`, Ubuntu 26.04, x86_64.
- .NET SDK `10.0.116`, host `10.0.16`, RID `ubuntu.26.04-x64`.
- `python3 .agents/check-updates.py` exited 0. Upstream ECC and Matt Pocock skill updates are available.
  None were installed.
- GitHub: PR #311 is merged. `gh pr view 311` reports state `MERGED`, merged at `2026-12-13T11:11:08Z`,
  head `fix/project-tools-truthful-checks-part-3`, merge commit `d62f49eadadc853fa2b85437ad05d2eb2e933a05`.
  That is Job 75b part 3. This slice does not repeat its implementation.

Windows, macOS, and Linux GitHub Actions were not run on this machine. Local execution is Linux only.

## Diff against the refreshed base

Tracked production and test changes, plus the untracked diagnosis, implementation, and job sheet:

- `native/Planwharf.Engine/Orchestrator.cs`
- `native/Planwharf.Engine/OrchestratorState.cs`
- `native/Planwharf.Native/Core/CSharpEngineConnection.cs`
- `native/Planwharf.Engine.Tests/OrchestratorTests.cs`
- `native/Planwharf.Native.Tests/CSharpEngineConnectionTests.cs`
- `docs/engineering/job76-diagnosis.md`
- `docs/engineering/job76-implementation.md`
- `native/porting/jobs/76-concurrent-accounts-dispose.md`

No JavaScript, dependency, or personal-notebook changes. No project file needed a warning-policy or
package change. `Planwharf.Engine` and `Planwharf.Engine.Tests` still set `TreatWarningsAsErrors`.
The native app project still does not, so its existing nullable warnings stay visible.

## What the fix changes

`WithTeamState` takes the existing state gate and then the catalog lock, and does not hold either
across an await. `Roster`, `LeadModel`, `EnsureTeam`, `SnapshotAsync`, and `EnrichSnapshot` use that
scope, so roster and lead initialization mutate the store under the same gate as `Persist` and
`SerializeStore`. Nested calls reuse the reentrant gate and the reentrant catalog lock.
`AddCatalogProvider` locks only the catalog and does not wait on the state gate, so the new order
does not invert an existing lock.

Disposal still stops admissions, waits for the monitor, drains the writer, shuts down, and only then
releases an owned lock. A writer that arrives after stop is rejected inside the queue lock. A write
already on the writer thread (`_writeDepth > 0`) still runs. Shutdown starts on `Task.Run(Func<Task>)`,
so the existing deadline also covers synchronous persistence. The task is retained and a fault is
logged. Timeout or any other closure failure keeps the lock and is attached as the inner exception of
the existing `InvalidOperationException` and "already using this data" message. Malformed or changed
ownership still fails closed after a completed shutdown.

The concurrent test uses `Path.Combine`, `Path.GetTempPath`, and the engine's `AttemptsFolder` /
`StateFile`. Account metadata is fake. Model refresh and the monitor are off. No real provider is
started. Folder comparison is ordinal and case-insensitive. The disposal failure that replaces a
state file with a directory does not depend on a read-only bit.

## Baseline without the production fix

Isolated worktree: `/tmp/job76-baseline`, detached at `d62f49eadadc853fa2b85437ad05d2eb2e933a05`.
Only the current regression tests were copied onto that tree. `Dispose_bounds_synchronous_shutdown_and_keeps_lock_after_late_completion`
was omitted there because it reads `ShutdownCompletion`, which does not exist before the fix.
Production files in that worktree were not modified.

`dotnet test native/Planwharf.Engine.Tests --filter 'FullyQualifiedName~Roster_initialization_and_persistence_share_state_ownership' --verbosity minimal`

Exit 1. `roster` and `lead` failed `Assert.NotSame` because `State.Persist` finished while
initialization was paused. `snapshot` passed. That matches a state boundary that already existed
around snapshot construction and did not exist around roster or lead initialization.

`dotnet test native/Planwharf.Native.Tests --filter 'FullyQualifiedName~Dispose_preserves_shutdown_failure_stack|FullyQualifiedName~Primary_and_cleanup_failures|FullyQualifiedName~Dispose_keeps_the_lock|FullyQualifiedName~Shutdown_drains_the_write|FullyQualifiedName~Dispose_retains_malformed' --verbosity minimal`

Exit 1. Four failed and four passed. The four passes are the malformed-ownership cases. Failures:

- `Shutdown_drains_the_write_shuts_down_then_releases_the_lock`: after a completed dispose, a late
  write did not throw. The fix rejects that admission.
- `Dispose_preserves_shutdown_failure_stack_and_retains_lock`: disposal threw the existing
  "already using this data" exception from baseline `DisposeAsync` with no inner persistence exception.
- `Primary_and_cleanup_failures_keep_both_original_stacks`: the helper kept both the primary
  `InvalidDataException` and the disposal `InvalidOperationException`. The cleanup object had no
  inner exception, so the persistence-stack assertion failed.
- `Dispose_keeps_the_lock_when_shutdown_times_out_or_the_owner_changed`: `InnerException` was null
  rather than `TimeoutException`.

Eight runs of `Concurrent_accounts_add_with_models_json_and_orchestrator_snapshot_preserves_every_account`
with `--no-build --no-restore --verbosity minimal`: 7 passed, 1 failed. Attempt 4 threw
`AggregateException` with both failures. The body was account-add HTTP 500,
`{"error":"Failed to read or save file. No revision was added."}`, and the route diary line was
`IndexOutOfRangeException` at `OrchestratorState.SerializeStore` line 1142, called from `Persist`
and `BuildRoster` line 373, reached through `Roster` / `EnrichSnapshot` / `SnapshotAsync`. The
cleanup exception was `InvalidOperationException: Planwharf is already using this data...` at
baseline `DisposeAsync` line 1679, with its own stack. The diagnosis recorded `ArgumentNullException`
and `ArgumentOutOfRangeException` at that same `SerializeStore` line. This run's exception type
differs; the stack and the concurrent mutation of the store during serialization are the same
demonstrated cause. The hidden historical CI body error is still not in the Linux logs.

An earlier command without `cd /tmp/job76-baseline` ran the engine filter on the fixed tree by
mistake: exit 0, 3 passed in 809 ms. It is not baseline evidence. The isolated rerun above is.

## Fixed tree

Commands ran from the repository root, sequentially where they share output directories.
The engine ownership filter was also run once by mistake before the baseline `cd`; that run
passed 3 tests in 809 ms and is the same result as the intentional rerun below.

`dotnet test native/Planwharf.Engine.Tests --filter 'FullyQualifiedName~Roster_initialization_and_persistence_share_state_ownership' --verbosity quiet`

Exit 0. 3 passed, 811 ms.

`dotnet test native/Planwharf.Native.Tests --filter 'FullyQualifiedName~Concurrent_accounts_add_with_models_json_and_orchestrator_snapshot_preserves_every_account|FullyQualifiedName~Dispose_preserves_shutdown_failure_stack|FullyQualifiedName~Primary_and_cleanup_failures|FullyQualifiedName~Dispose_keeps_the_lock|FullyQualifiedName~Shutdown_drains_the_write|FullyQualifiedName~Dispose_retains_malformed|FullyQualifiedName~Dispose_bounds_synchronous' --verbosity quiet`

Exit 0. 10 passed, 419 ms. That includes six distinct accounts, unique model ids, both failure
stacks, lock retention, bounded synchronous shutdown, and the late-write rejection.

Twelve repeats, each `dotnet test native/Planwharf.Native.Tests --filter 'FullyQualifiedName~Concurrent_accounts_add_with_models_json_and_orchestrator_snapshot_preserves_every_account' --no-build --no-restore --verbosity quiet`: 12 passed.

`dotnet test native/Planwharf.Native.Tests --verbosity quiet`: exit 0, 564 passed, 0 failed, 1 m 5 s.

`dotnet test native/Planwharf.Engine.Tests --verbosity quiet`: exit 1, 4007 passed, 1 failed, 57 s.
The failure is `WorktreesTests.DropRemovesACopyGitNoLongerKnowsAndABranchAlreadyGone`. It expects
the English substring `not a git repository`. This machine's Git printed
`fatal: non è un repository Git (né lo è a...`. The same filter on the isolated base worktree,
whose production sources are `d62f49e`, failed the same assertion at the same test line. Job 76
does not change worktree cleanup. This failure is pre-existing.

`dotnet test native/Planwharf.FakeCli.Tests --verbosity quiet`: exit 0, 64 passed, 228 ms.

`dotnet build native/Planwharf.Engine -c Release -t:Rebuild --verbosity minimal`: exit 0, 0 warnings, 0 errors.

`dotnet build native/Planwharf.Native -c Release -t:Rebuild --verbosity minimal`: exit 0, 2 warnings, 0 errors.
Both are pre-existing CS8619 at `CSharpEngineConnection.cs` lines 1136 and 1138 (`Task<JsonObject>`
assigned to `Task<JsonObject?>` in quota reading). `git blame` on `HEAD` shows those lines unchanged
since 3 December 2026. The native project still does not treat warnings as errors. No warning was
suppressed.

`git diff --check` was exit 0 before the progress documents. It is run again on the commit diff.

## Outcome

Job 76 is Done, verified for the checks this machine can run. The reproduced cause is concurrent
roster initialization mutating the orchestrator store while `SerializeStore` enumerates it. The fix
holds the state gate across that initialization and keeps the original shutdown or timeout exception
without releasing an uncertain lock.

`DispatchResearchAsync` still calls `ResearchModel`, which calls `BuildRoster`, outside
`WithTeamState`. Several team setters still mutate role or catalog JSON and call `Persist` outside
that scope. Those paths are not the reproduced account-add and snapshot interleaving, and this
slice does not widen the fix. `SnapshotAsync` now runs `RefreshResearch`, including its file reads,
inside both gates. The work stays synchronous.

Not run here: Windows CI, macOS CI, and the Linux GitHub Actions run. No push and no merge.

`.planwharf/plan.md` is updated locally with these completed steps. It is gitignored
(`.gitignore` ignores `.planwharf/`, after `e8ee949` took the work plan out of the repository),
so this commit does not add it. The tracked progress is `docs/NEXT-WORK.md` and
`docs/BUILT-WITH-PLANWHARF.md`.

`git diff --check` after these progress edits: exit 0.

## Second independent pass

This pass reviewed `2615edfe8fc45212c1edd7384b1b7b1a61290523` against
`d62f49eadadc853fa2b85437ad05d2eb2e933a05` and repeated the Linux checks.
It did not edit production code and did not rebuild the isolated baseline
worktree. The branch has no upstream. `origin/main` is still `d62f49e`.
This branch is not pushed and not merged.

The diff is the eleven files listed above. No JavaScript, package, or
notebook file changed. `WithTeamState` takes the state gate and then the
catalog lock. Catalog publication (`AddCatalogProvider`, `SyncCatalogModels`,
and the catalog snapshots) takes only the catalog lock, so the new order
does not invert an existing lock. Nested roster and lead calls reuse the
reentrant gate and the reentrant catalog lock. Neither gate is held across
an await. `RefreshResearch` still reads logs synchronously; on the snapshot
path that read now also sits inside the catalog lock.

Disposal still sets stop before draining, rejects a new writer inside the
queue lock, and lets a write already on the writer thread finish.
`ShutdownAsync` runs on a retained task, so the existing deadline covers
its synchronous persistence and process check. Timeout or any other closure
failure keeps the lock and is the inner exception of the existing
"already using this data" exception. A shutdown that finishes after that
timeout does not release the lock. Malformed or changed ownership still
fails closed after a completed shutdown. The cleanup helper keeps a body
exception and a disposal exception as separate objects, with their stacks.

`ResearchModel` and several team setters still call roster or `Persist`
outside `WithTeamState`. That is not the account-add path reproduced here.

Commands from the repository root, exit codes as observed:

- `python3 .agents/check-updates.py`: 0. Upstream skill updates are available. None were installed.
- Engine ownership filter: 0. 3 passed, 816 ms.
- Native concurrent and disposal filter (10 tests): 0. 10 passed, 420 ms.
- Twelve `--no-build` repeats of the concurrent-account test: 0 each.
- `dotnet test native/Planwharf.Native.Tests --verbosity quiet`: 0. 564 passed, 1 m 33 s.
- `dotnet test native/Planwharf.FakeCli.Tests --verbosity quiet`: 0. 64 passed, 229 ms.
- `dotnet test native/Planwharf.Engine.Tests --verbosity quiet`: 1. 4007 passed, 1 failed, 58 s.
  The failure is `WorktreesTests.DropRemovesACopyGitNoLongerKnowsAndABranchAlreadyGone`.
  A direct rerun reports `Assert.Contains` looking for `not a git repository` in
  `fatal: non è un repository Git (né lo è a...`. `WorktreesTests.cs` has no diff
  against `d62f49e`.
- `dotnet build native/Planwharf.Engine -c Release -t:Rebuild --verbosity minimal`: 0. 0 warnings, 0 errors.
- `dotnet build native/Planwharf.Native -c Release -t:Rebuild --verbosity minimal`: 0. 2 warnings, 0 errors.
  Both are CS8619 at `CSharpEngineConnection.cs` lines 1136 and 1138. `git blame` dates those
  lines to 3 December 2026. This commit does not touch them.
- `git diff --check d62f49eadadc853fa2b85437ad05d2eb2e933a05..HEAD`: 0.

Not run in this pass: the isolated red baseline, and Windows, macOS, and Linux GitHub Actions.
