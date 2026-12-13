# Job 76 implementation

This slice preserves the diagnostic worker's changes on `fix/concurrent-accounts-dispose`
at base `d62f49e`. It owns only the authorized implementation and test files;
progress updates, independent verification and the commit belong to the next slice.

## Baseline

On Linux with .NET 10, the focused predecessor regression passed once, then
failed on the first attempt of an eight-attempt bounded loop, before production
changes. The loop used `--no-build --no-restore --verbosity quiet`; its shell
`break` returned zero, but the test command itself returned 1. This is red evidence,
not a successful check. Detailed reproduction and the implementation follow below.

The read-only `python3 .agents/check-updates.py` completed with exit 0 and reported
upstream ECC and Matt Pocock skill updates. No updates were installed.

## Demonstrated cause and correction

A detailed pre-fix run exited 1 with both the account-add HTTP 500 and cleanup
failure. The route diary traced the first local route error through
`EnrichSnapshot` → `RosterRows` → `BuildRoster` → `Persist` → `SerializeStore`,
where writing a property name raised `ArgumentNullException`. The original CI
test-body exception remains unknown; this report does not reconstruct it.

Account creation already uses the native single-writer queue and atomically
appends a provider and its model clones under the engine catalog gate. The
post-add snapshot runs after that queue operation, concurrently with read routes.
`BuildRoster` initializes `accountBindings` and `accountModelRoles`, sometimes
adding top-level store properties, **before** its persistence callback acquires
the state gate. Other rosters can mutate the same JSON during serialization.
Locking persistence alone cannot protect those mutations.

The engine now owns the existing state gate across roster/lead/team initialization
and snapshot enrichment. It takes the catalog gate second so the provider and
model copies used in an operation belong to one publication. Nested calls reuse
the existing state scope and the reentrant catalog monitor. Neither new scope
crosses an await. Notebook reads happen before the synchronous snapshot scope.
The queue, account-folder allocation, catalog publication and persisted formats
remain unchanged. No source changes were needed in AccountFolders, ProviderModels
or EngineRoutes.Team.

The controlled engine regression pauses the injected clock in roster/lead work
and starts `State.Persist` on a dedicated thread. Persistence must wait for that
operation to leave the shared state boundary. Before the fix the roster and lead
cases both failed immediately; the snapshot case passed at its existing state
boundary. After the fix all three pass. The original HTTP scenario supplies the
end-to-end concurrency check, including the enrichment path outside that old
boundary.

## Failure evidence and closure

Disposal still stops callbacks and requests, waits for monitoring, drains the
writer, shuts down, then checks lock ownership. Late writer admissions are now
rejected inside the queue lock, covering a request that passed its initial
admission check before stop. Reentrant work already inside the writer may finish.

Shutdown has synchronous work before its first await. Starting it on a retained
task makes the existing shutdown deadline cover that work too. Late failures are
observed and logged. Timeout or failure retains the lock; successful late
completion never triggers a later release. The existing disposal exception type
and message remain, with the original shutdown/timeout exception attached as its
inner exception, preserving its original stack. The ownership validator and its
retry limit are unchanged.

The concurrent regression and a forced dual-failure test share one cleanup
helper. It joins requests, captures body and cleanup exceptions independently,
and rethrows the original object with ExceptionDispatchInfo or aggregates both
objects. Assertions still require six distinct folders, all six persisted
accounts and seven final models. Additional assertions parse concurrent model
views and persisted JSON, check unique model IDs and match returned folders to
persisted folders.

Tests cover successful drain/release, rejected post-stop requests/writes, write
timeout, synchronous shutdown timeout, changed ownership, invalid JSON and
missing/non-string ownership, actual shutdown persistence failure, and simultaneous
primary and cleanup failures with both stacks. A directory replacing the state
file forces the persistence failure portably, including under root. The timeout
test uses injected process liveness, never a real process or provider, and joins
the retained shutdown task in cleanup. Temporary data uses Path.Combine and the
engine's resolved AttemptsFolder/StateFile paths.

## Commands observed so far

All commands ran from the repository root on Linux (.NET SDK 10.0.116).

- `dotnet test native/Planwharf.Native.Tests --filter 'FullyQualifiedName~Concurrent_accounts_add_with_models_json_and_orchestrator_snapshot_preserves_every_account' --no-build --no-restore --logger 'console;verbosity=detailed'`: exit 0 once, then the same command in a bounded loop exited 1 with both failures before the fix.
- `dotnet test native/Planwharf.Engine.Tests --filter 'FullyQualifiedName~Roster_initialization_and_persistence_share_state_ownership' --no-restore --verbosity normal`: exit 1, two failed / one passed before production changes; no compiler warnings/errors.
- The same engine filter with `--verbosity quiet`: exit 0, three passed after the fix.
- `dotnet test native/Planwharf.Native.Tests --filter 'FullyQualifiedName~Dispose_preserves_shutdown_failure_stack|FullyQualifiedName~Primary_and_cleanup_failures|FullyQualifiedName~Dispose_keeps_the_lock|FullyQualifiedName~Shutdown_drains_the_write' --no-restore --verbosity quiet`: exit 1, four failed before disposal changes. An earlier version of this test invocation was terminated because the new admission assertion waited on a deliberately blocked writer; the assertion was corrected before the recorded red run.
- The same native filter plus `|FullyQualifiedName~Dispose_retains_malformed`: exit 0, eight passed after disposal changes.
- `dotnet test native/Planwharf.Native.Tests --filter 'FullyQualifiedName~Dispose_bounds_synchronous|FullyQualifiedName~Concurrent_accounts_add|FullyQualifiedName~Primary_and_cleanup_failures' --no-restore --verbosity quiet`: exit 0, three passed after adding bounded synchronous shutdown coverage and stronger account assertions.
- `for attempt in $(seq 1 12); do dotnet test native/Planwharf.Native.Tests --filter 'FullyQualifiedName~Concurrent_accounts_add_with_models_json_and_orchestrator_snapshot_preserves_every_account' --no-build --no-restore --verbosity quiet || exit $?; done`: exit 0, all 12 passed after the race correction (before the final added JSON assertions).

Native compilation reported two existing CS8619 nullable task warnings in quota
reading (original lines 1136/1138). Those unrelated statements were not changed.
Final suite results and the handoff will be appended after execution.

## Final suite results

- `dotnet test native/Planwharf.Native.Tests --no-restore --verbosity quiet`: exit 0,
  564 passed, zero failed/skipped (56 seconds).
- `dotnet test native/Planwharf.Engine.Tests --no-restore --verbosity quiet`: exit 0,
  4,008 passed, zero failed/skipped (57 seconds), including the focused state,
  orchestrator, account-folder and provider-model tests.
- `git diff --check`: exit 0. No temporary debug instrumentation was introduced.

The statements responsible for the two native nullability warnings were checked
with `git show HEAD:native/Planwharf.Native/Core/CSharpEngineConnection.cs`; they
are present unchanged on the recorded base.

- The bounded 12-run command above was repeated after the final JSON assertions:
  exit 0, all 12 passed again.
- `dotnet build native/Planwharf.Engine -c Release --no-restore --verbosity quiet`:
  exit 0, zero warnings/errors.
- `dotnet build native/Planwharf.Native -c Release --no-restore --verbosity quiet`:
  exit 0, two pre-existing CS8619 warnings and zero errors.

## Handoff and limits

Implementation status: COMPLETE for this slice. No JavaScript, dependency,
shared configuration, personal notebook or historical evidence changes were made.
No real provider was launched by the new tests. No commit, push or merge was made.
The diagnosis and job-sheet files from the previous worker were preserved.

Assumption: preserve the existing disposal message/type as a product contract;
attach the underlying error rather than replacing that contract. The historical
CI body error is not recoverable from the supplied diagnosis; the locally
demonstrated error is the one fixed and tested here.

The next worker must independently inspect this diff, rerun the regressions and
the required suites (including FakeCli.Tests, not run in this slice), verify
red-capability independently, update Job 75b/PR #311 and Job 76 progress, and make
the authorized commit. This report is implementation evidence, not independent
verification of its own changes. Windows/macOS CI and GitHub workflow execution
were not run locally; those remain platform checks for the owner.
