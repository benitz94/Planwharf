# Linux engine comparison validation

Validation record for fixing the two Linux `EngineComparisonTests` catalog mismatch failures (`Settings_tools_phone_and_screen_errors_match_with_fixed_external_services` and `Invalid_screen_inputs_preserve_status_messages_and_notebook`) on branch `planwharf/fix-the-two-linux-engine-comparison-fail` from `origin/main` (`25a256cc93554dddf449d542f830292ace3519f4`).

## Branch and preserved state

- Branch: `planwharf/fix-the-two-linux-engine-comparison-fail` (base `25a256cc93554dddf449d542f830292ace3519f4`).
- Preserved local 80b branch: `planwharf/prepare-job-80-s-specification-from-the-part-2` at `8a84fa6a3c9ecf3c0f62ff3ed5f0a8bac268f8cd` (untouched; not merged or cherry-picked).
- Skills check: session-start `check-updates.py` already reported upstream updates with no local differences; no skill updates were installed.

## Platform and runtime

- OS / Kernel (`uname -srm`): `Linux 7.0.0-48-generic x86_64` (Ubuntu 26.04, RID `ubuntu.26.04-x64`).
- .NET SDK / Runtime (`dotnet --info`): SDK `10.0.116`, Runtime `10.0.16`, VSTest `18.0.2 (x64)`.
- Node.js (`node --version`): `v22.22.1`.

## Fix review and regression verification

- **Root cause**: `StartAsync` begins initial model discovery asynchronously (`initialModelsSync` in `server.cjs` and `_initialModelsSync` in `native/Planwharf.Native/Core/CSharpEngineConnection.cs`). Neither engine's `GET /api/repository?projectId=alpha&refresh=1` handler awaits `initialModelsSync`. `StartScreenPair` previously called `GET /api/repository?projectId=alpha&refresh=1` right after `StartAsync`, racing against C# discovery completion (Node settled at 19 models with `modelsChecking=false` while C# still had 15 built-in models with `ModelsChecking=true`, missing `antigravity:fixture-discovered`, `claude:fixture-discovered`, `codex:fixture-discovered`, and `grok:fixture-discovered`).
- **Correction**: `PrepareScreenPair` in `native/Planwharf.Native.Tests/EngineComparisonTests.Screens.cs` now calls `GET /api/orchestrator?x=1&team=alpha` (a non-`readOnly` route that awaits `initialModelsSync` on both Node and C#) before calling `GET /api/repository?projectId=alpha&refresh=1`, matching `Team_routes_match_between_node_and_csharp`.
- **Strictness check**: Full JSON comparison (`AssertJsonEquivalent`) remains strict; no assertions were weakened, no models filtered, no normalization broadened, no sleeps or retry-until-equal loops added, no JavaScript reference or CI coverage modified, and no dependencies added.
- **Regression evidence**: `Screen_setup_waits_for_model_discovery_before_comparing_repository` in `native/Planwharf.Native.Tests/EngineComparisonTests.Discovery.cs` (with optional `readAccounts` fake support in `native/Planwharf.Native.Tests/ComparisonFixture.cs`) pauses C# at account sync before discovery (`ModelsChecking == true`), keeps Node settled (`modelsChecking == false`), reproduces the exact Node=19 vs C#=15 mismatch and the four missing `*:fixture-discovered` IDs on `/api/repository?projectId=alpha&refresh=1`, and then releases discovery only when `PrepareScreenPair` issues the pending `GET /api/orchestrator?x=1&team=alpha` request. Preserved `attempt-235` mutation evidence (`engineering-logs/linux-engine-comparison/attempt-235/without-readiness-request.diff` and `regression-final-without-fix.log`) confirms exit 1 with the exact `$.snapshot.models: array length mismatch Node=19 vs C#=15` failure when the readiness request is removed.

## Commands and observed results (attempt-237)

All checks ran in isolated temporary notebooks and attempt state. Raw logs are preserved in `engineering-logs/linux-engine-comparison/attempt-237/` (and copied `attempt-235` evidence in `engineering-logs/linux-engine-comparison/attempt-235/`).

| Command | Exit | Observed result | Raw log |
| --- | ---: | --- | --- |
| `dotnet test native/Planwharf.Native.Tests --filter 'FullyQualifiedName~Screen_setup_waits_for_model_discovery_before_comparing_repository\|FullyQualifiedName~Settings_tools_phone_and_screen_errors_match_with_fixed_external_services\|FullyQualifiedName~Invalid_screen_inputs_preserve_status_messages_and_notebook' --logger 'console;verbosity=normal'` | 0 | 3 passed, 0 failed, 0 skipped (1.4857 s) | `engineering-logs/linux-engine-comparison/attempt-237/focused.log` |
| `dotnet test native/Planwharf.Native.Tests --no-build --filter FullyQualifiedName~EngineComparisonTests --logger 'console;verbosity=normal'` | 0 | 21 passed, 0 failed, 0 skipped (11.5850 s) | `engineering-logs/linux-engine-comparison/attempt-237/engine-comparison.log` |
| `dotnet test native/Planwharf.Native.Tests --no-build --logger 'console;verbosity=normal'` | 0 | 806 passed, 0 failed, 0 skipped (1.3485 min) | `engineering-logs/linux-engine-comparison/attempt-237/native-tests.log` |
| `dotnet test native/Planwharf.Engine.Tests --logger 'console;verbosity=normal'` | 0 | 4,135 passed, 0 failed, 0 skipped (1.0826 min) | `engineering-logs/linux-engine-comparison/attempt-237/engine-tests.log` |
| `dotnet test native/Planwharf.FakeCli.Tests --logger 'console;verbosity=normal'` | 0 | 64 passed, 0 failed, 0 skipped (0.6339 s) | `engineering-logs/linux-engine-comparison/attempt-237/fakecli-tests.log` |
| `dotnet build native/Planwharf.Engine` | 0 | Succeeded, 0 warnings, 0 errors (0.56 s) | `engineering-logs/linux-engine-comparison/attempt-237/engine-build.log` |
| `PLANWHARF_CI_LOGS=/home/benito/Projects/planwharf/engineering-logs/linux-engine-comparison/attempt-237/ci node scripts/engineering/ci.cjs` | 0 | 466 `PASS`, 0 `FAIL`, 0 `SKIP` (includes `working-patch`, `staged-patch`, `pr-patch`, syntax checks, and all JS engine/engineering tests) | `engineering-logs/linux-engine-comparison/attempt-237/ci.log` |
| `git diff --check` | 0 | No whitespace errors | — |

The full `Planwharf.Native.Tests` run regenerated six existing tracked screenshot PNGs (`docs/design/new-look/sections/chat-*-after.png` and `docs/images/job79/logs-*.png`); their exact committed bytes were restored from `HEAD` via `git show HEAD:<path>`.

## Platform limitations

- Validated on Linux x64 only (`Ubuntu 26.04`, `Linux 7.0.0-48-generic x86_64`).
- Windows passed in the referenced historical run, which does **not** verify this patch on Windows; Windows validation was not run in this Linux session.
- macOS validation was not run in this Linux session (note also commit `6db7812` on `main` removed macOS CI/release builds).
- No push, pull request, or merge was performed.
