# Remaining-check validation (attempt 118)

This slice resumes validation of commit
`0a61f217d5b4410498ee437ec197ef871af89d58`. The working tree was clean at
session start. The task explicitly excludes repeating the fresh timed-out
`node --test` run; no success is inferred from that earlier run.

The plan is to run the remaining local checks, retain new execution evidence
under `engineering-logs/attempt-118/`, and record observed exit codes and test
counts here. Existing source, tests and historical execution logs are preserved.

The session-start skill update check completed with exit 0. Updates are
available for ECC security-review/accessibility and several Matt Pocock skills.
No local differences were reported, and no updates were installed.

## Additional regression coverage

Added HTTP 404 cases to the existing unreadable-body and absent-body theories
in `native/Planwharf.Engine.Tests/PhoneSetupTests.cs`. Both assert that Telegram
keeps the fixed `wrong_token` diagnosis without exposing the token. No production
code change was needed.

`dotnet test native/Planwharf.Engine.Tests -c Release --nologo --verbosity quiet --filter FullyQualifiedName~PhoneSetupTests --logger 'trx;LogFileName=phone-setup.trx' --results-directory engineering-logs/attempt-118`
completed with observed exit code **0**: **21 passed, 0 failed, 0 skipped**.
The TRX counters and both new 404 case results were parsed and asserted in a
separate Python check, which also completed with exit 0.

## Offline CI

`PLANWHARF_CI_LOGS=engineering-logs/attempt-118/ci node scripts/engineering/ci.cjs`
completed with observed exit code **0**, with **464 passing checks**:

- 294 JavaScript syntax checks.
- All 164 current engine test files and all three engineering test files.
- Working-tree, staged and branch-to-base patch checks.

The runner invokes test files individually using `node <file>`. It did not
repeat the timed-out repository-wide `node --test` command. A separate Python
audit asserted the recorded process exit code, every passing line, the complete
test-file inventory and the presence of individual test logs; it passed with
exit 0. `ci-result.json` and `ci-audit.json` retain the process result and counts.

## .NET and parity results

Every command below completed with observed exit code **0**. Test runs used
`--logger 'trx;LogFileName=<suite>.trx' --results-directory engineering-logs/attempt-118`;
the exact argument arrays and elapsed times are retained in `checks.json` and
`engine-final-result.json` alongside the raw logs and TRX files.

| Command (plus the TRX arguments above for tests) | Observed result |
| --- | --- |
| `dotnet test native/Planwharf.Engine.Tests -c Release --nologo --verbosity quiet` | 4,019 passed, 0 failed, 0 skipped before the two added cases |
| `dotnet test native/Planwharf.Engine.Tests -c Release --no-build --nologo --verbosity quiet` | 4,021 passed, 0 failed, 0 skipped, including both new cases |
| `dotnet test native/Planwharf.Native.Tests -c Release --nologo --verbosity quiet` | 590 passed, 0 failed, 0 skipped |
| `dotnet test native/Planwharf.FakeCli.Tests -c Release --nologo --verbosity quiet` | 64 passed, 0 failed, 0 skipped |
| `dotnet build native/Planwharf.Engine -c Release --nologo --verbosity quiet` | Build succeeded, 0 warnings, 0 errors |
| `node native/porting/parity/record.cjs --check` | No stale fixtures |

The engine suite was repeated after the focused build added the two new cases,
so the final full-suite result includes them. All TRX totals, executed/passed
counts and zero failure/abort/timeout/skip counters were separately asserted.
The native build emitted the two previously documented CS8619 warnings in
unchanged `CSharpEngineConnection.cs` callbacks at lines 1138 and 1140.

## Reassessment

The required local checks completed successfully. The automated coverage
exercises safe Telegram error classification, recovery, pairing revocation,
poll serialization, stale background refreshes, failed saves preserving the
draft token, and English/Italian setup messages. The two additional 404 cases
pass without a production fix. No required local check remains outstanding.

The earlier timed-out `node --test` run is not reclassified as passed. Its
historical evidence was not changed. The successful current offline CI and
.NET runs above provide separate observations. Production files, personal
notebooks, dependencies and historical logs were not modified.

`git diff --check` passed with exit 0 after the final report and test edits.
No commit, push, pull request or merge was performed.

## For the owner to check:

- GitHub CI on Windows, macOS and Linux was not run here.
- Manual pairing and diagnostics with a real Telegram bot and installed provider
  CLIs were not run here; injected responses and fake CLIs do not establish live
  service compatibility.
- Push, pull request and merge remain owner actions. Independent verification
  remains the next scheduled slice.
