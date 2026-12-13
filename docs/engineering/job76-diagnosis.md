# Job 76 diagnosis: concurrent accounts and masked disposal failure

## Evidence boundary

The original test used `await using`. If an assertion or request failed, `DisposeAsync` could throw while the test scope unwound, replacing that first exception in xUnit's report. The historical Linux logs therefore establish the disposal symptom, **not the original test-body exception**. No historical log was edited or rewritten.

I inspected failed Native app workflows and their Linux jobs through the existing `gh` login, including failures earlier and later than the job-row description. The earliest matching failure found in the inspected December 2–12 workflow window is:

| Run | Commit | Linux job | Observed test result |
| --- | --- | --- | --- |
| [47145794843](https://github.com/benitz94/Planwharf/actions/runs/47145794843) (2026-12-03) | `f60cd608c77b9c64a22f1be656b1f4b6516c80cb` | `144393329046` | `DisposeAsync` threw `InvalidOperationException: Planwharf is already using this data. Close the other Planwharf and try again.` at then-line 1561; the test's first error is absent. |
| [47149904184](https://github.com/benitz94/Planwharf/actions/runs/47149904184) (2026-12-03) | `94401cc7b3a91baa35925e089a6f0897016916c5` | `144408158666` | Same masked disposal failure. |
| [47345228946](https://github.com/benitz94/Planwharf/actions/runs/47345228946) (2026-12-04) | `6a015d6f63268c90e5a029b51a9f0cdb364dd2f1` | `145083038898` | Same masked disposal failure at then-line 1564. |

Command used for the raw job log, substituting each job ID: `gh api repos/benitz94/Planwharf/actions/jobs/144393329046/logs`. The test passed in the December 2 Linux job `143545964153` of run `46905370629`, and passed in later failed workflow `49016265796`'s Linux job `150767015321`; a workflow failure alone is not evidence that this test failed.

## Local reproduction on the refreshed base

Base: `d62f49eadadc853fa2b85437ad05d2eb2e933a05`, branch `fix/concurrent-accounts-dispose`; local .NET SDK `10.0.116` on Linux. Only this test file and the Job 76 sheet were changed before reproduction. The test creates a unique temporary data folder and fake `models.json` catalog, supplies fake account metadata, disables model refresh and monitor ticks, bounds request and shutdown waits at 10 seconds, and starts no real provider. A completion gate releases six account adds and twelve reads together. All launched tasks are joined before assertions. The test captures its body failure and disposal failure separately and throws an aggregate containing both original exception objects and their stacks when both occur.

Focused command:

```sh
dotnet test native/Planwharf.Native.Tests --filter 'FullyQualifiedName~Concurrent_accounts_add_with_models_json_and_orchestrator_snapshot_preserves_every_account' --no-build --no-restore --logger 'console;verbosity=detailed'
```

The original test passed once locally before editing. With failure capture and the completion gate, one bounded 12-run series passed 8 and failed 4. After adding fake account metadata and awaiting startup synchronization before releasing the requests, another bounded 12-run series passed 6 and failed 6. The final focused command failed on attempt 4 of 8. This is a red-capable, fast reproduction, but it remains probabilistic; the completion gate synchronizes request start, not the exact internal mutation point. A later worker should make the interleaving deterministic if a suitable seam can be found.

The **first locally exposed test-body failure** was an orchestrator snapshot read, index 9 of 12, returning HTTP 500 with `{"error":"Failed to read or save file. No revision was added."}`; no cleanup error occurred on that run. A later run exposed both a body failure (six account-add replies returned 500) and the original cleanup message. The two xUnit inner stacks pointed independently to the reply assertion and `CSharpEngineConnection.DisposeAsync` line 1679. The product route diary in the temporary test folder gave the underlying first route exception:

```text
GET /api/orchestrator?readOnly=1 failed: ArgumentNullException: Value cannot be null. (Parameter 'propertyName')
  at OrchestratorState.SerializeStore() (OrchestratorState.cs:1142)
  at OrchestratorState.Persist() (OrchestratorState.cs:1108)
  at OrchestratorTeamModels.BuildRoster(...) (OrchestratorTeamModels.cs:373)
  at Orchestrator.EnrichSnapshot(...) (Orchestrator.cs:1132)
```

Another local run returned an account-add HTTP 500; its first diary failure was `ArgumentOutOfRangeException` at `OrchestratorTeamModels.BuildRoster` line 363, called by the account route's post-add snapshot. These are actual local exceptions and stacks, not a reconstruction of the hidden CI body exception. The historical CI body failure is still unknown.

## Ranked hypotheses for implementation

1. **Shared orchestrator JSON state is mutated while a roster or persistence path reads it.** `BuildRoster` writes `accountBindings` and `accountModelRoles` and invokes `Persist`; `SerializeStore` enumerates `_store` under `OrchestratorState`'s gate, while roster construction happens outside that gate. Prediction: owning the same state gate across roster mutation and persistence/snapshot should remove both observed JSON exceptions without changing account counts. This is strongly suggested by the stacks, but no controlled lock comparison has proved it yet.
2. **Catalog publication races with snapshots.** Account attachment updates orchestrator catalogs and live lists; snapshots clone portions of them. Prediction: a catalog-only synchronized copy would remove a failure whose stack lies in catalog enumeration. The observed `SerializeStore` and roster stacks make this less likely as the whole cause.
3. **Initial account synchronization races with account creation.** Prediction: waiting for startup synchronization before launching requests would make the test green. It did not: 6 of 12 runs still failed after this wait, so startup overlap is not necessary for the reproduced failure.

Disposal currently catches shutdown exceptions as `uncertain` and replaces them with `AlreadyUsingMessage`. That protects the lock but discards the underlying exception. The next worker must keep that fail-closed ownership behavior while preserving the original shutdown exception and its stack. Do not release a lock after timeout, changed or malformed ownership, or uncertain shutdown.

## Handover

The failing regression is `CSharpEngineConnectionTests.Concurrent_accounts_add_with_models_json_and_orchestrator_snapshot_preserves_every_account`. It still checks six distinct returned folders, six persisted accounts, and seven final models. The production race and disposal behavior are unchanged in this phase. Reproduce the red result before editing production code, then isolate the shared-state interleaving and verify red-to-green independently. Windows and macOS CI were not run locally.
