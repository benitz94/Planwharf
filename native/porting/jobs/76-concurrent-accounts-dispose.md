# Job 76: concurrent accounts and disposal failure evidence

**Goal.** Find the first failure behind the Linux CI `Concurrent_accounts_add_with_models_json_and_orchestrator_snapshot_preserves_every_account` failure, fix its demonstrated race, and preserve both primary and cleanup failures. Keep disposal fail closed when shutdown or lock ownership is uncertain. This is a native C# bug; no JavaScript behavior changes.

## Scope

1. Inspect the original Linux CI run and its commit, then reproduce the failure with isolated temporary data, fake account metadata, and no real providers. Record the first test-body failure and any disposal failure separately, with stacks. Observe every launched task even if another fails.
2. Trace the reproduced failure through account creation, `models.json` reads, orchestrator snapshots and persistence, and shutdown. Fix only the demonstrated cause. Preserve existing file formats and API contracts.
3. Add portable regression tests for the race and disposal safeguards. Use controlled interleavings where possible, bounded waits and cleanup, `Path.Combine` and existing resolved-path helpers. Run focused tests before and after the fix.

## Acceptance cases

- Concurrent creation persists six distinct accounts in unique folders; concurrent `models.json` reads and orchestrator snapshots remain valid; the final catalog has seven models.
- A test-body error remains visible if `DisposeAsync` also fails, and both errors retain their original stacks.
- Successful disposal stops admissions, drains writes, completes shutdown and releases the owned lock.
- Shutdown failure, timeout, malformed ownership data, or changed ownership retains the lock and exposes the underlying failure and stack.
- Every test task is awaited or observed after failure, and cleanup is bounded. Tests pass on Windows, Linux and macOS without real provider launches.

## What to watch

- An `await using` cleanup exception can replace the original test exception. Capture body and cleanup outcomes independently while diagnosing.
- A single CI failure and repeated green local runs do not establish the cause. Record evidence and unresolved hypotheses plainly.
- Preserve historical CI logs and personal notebook data. Test only in isolated temporary data.
- Keep lock ownership and shutdown order explicit; releasing a lock after uncertain closure weakens the safeguard.

## Before you start

Read `AGENTS.md`, `.agents/SKILLS.md`, `docs/NEXT-WORK.md`, `native/porting/README.md`, and the diagnosing-bugs skill. Inspect the test, implementation, and exact CI run/commit before attributing the failure.

## Check

Run the focused concurrent-account and disposal tests, a bounded repeat of the original scenario, the affected native and engine test suites, and Release builds under existing warning policies. Record actual commands, exit codes, and any checks that could not run. Independent verification repeats the key checks and reviews the diff against the refreshed base.

## Files you may change

The diagnosis phase may edit only this sheet, `docs/engineering/job76-diagnosis.md`, and `native/Planwharf.Native.Tests/CSharpEngineConnectionTests.cs`. The implementation phase may edit the implicated C# engine/native source and corresponding tests, plus `docs/engineering/job76-implementation.md`. The verification phase owns `docs/engineering/job76-verification.md`, progress documents, and any strictly necessary shared project configuration. Do not edit JavaScript, add dependencies, or touch personal notebooks.

## Hand over

First hand over the sheet, exact CI identifiers, a failure-preserving reproduction command, and a failing regression, or state explicitly why reproduction was unavailable. The next worker implements the demonstrated fix. A separate verifier runs the checks, records remaining limits, updates progress including Job 75b PR #311, and commits on `fix/concurrent-accounts-dispose` without pushing or merging.

## Verification

Status: Done, verified on Linux against base `d62f49eadadc853fa2b85437ad05d2eb2e933a05`. Details and commands are in `docs/engineering/job76-verification.md`. Job 75b part 3 is merged as PR #311 at that commit. Windows, macOS, and Linux GitHub Actions were not run locally. No push and no merge.

An isolated copy of the base, with these regression tests and without the production fix, failed the roster and lead ownership cases, four disposal checks, and 1 of 8 concurrent-account runs. That failing run kept both the account-add HTTP 500 (`IndexOutOfRangeException` in `SerializeStore`, reached through `BuildRoster`) and the disposal `InvalidOperationException`. On the fixed tree the ownership cases, 10 focused disposal and concurrent tests, and 12 repeated concurrent runs passed. Native tests: 564 passed. Fake CLI tests: 64 passed. Release engine build: 0 warnings. Release native build: the two pre-existing CS8619 quota warnings only.

`dotnet test native/Planwharf.Engine.Tests` exited 1: 4007 passed and `WorktreesTests.DropRemovesACopyGitNoLongerKnowsAndABranchAlreadyGone` failed. The same test fails on the refreshed base because this machine's Git message is Italian (`non è un repository Git`) rather than `not a git repository`. It is outside this job.
