# Job 79 validation record

Status: integrated on Linux; **pending independent verification (`ST-07`)**, owner manual check, and cross-platform GitHub CI.

## Provenance

- Managed branch: `planwharf/realizzare-il-job-79-su-feat-logs-view-d`
- Requested delivery branch (for owner PR/review): `feat/logs-view`
- Base commit: `35d3a32f990472114ce3322b973ccdda0d818862` (PR #339 merged, job 78d `feat/look-sections-chat`)
- Refreshed `origin/main` observed: `9d7651aa0762bd881614d9155ed554fa9bb0bfcb` (PR #340 merged; managed branch not rebased or reset)
- Dependency slice commits on managed branch:
  - `a314d60` (`ST-01`): `native/porting/jobs/79-logs-view.md`
  - `83288ca` (`ST-02`): `LogEntry.cs`, `Logs.cs`, `LogRedaction.cs`, `LogsTests.cs`, `LogRedactionTests.cs`
  - `340912c` (`ST-04`): `MainWindow.cs`, `MainWindow.Logs.cs`, `LogsView.cs`, `PlanwharfApi.cs`, `LogsViewTests.cs`, `LogsPanelTests.cs`
  - `b82bf95` (`ST-03`): `LogsReader.cs`, `Orchestrator.Logs.cs`, `Runner.cs`, `Orchestrator.Ask.cs`, `CSharpEngineConnection.cs`, `IEngineConnection.cs`, `EngineRoutes.cs`, `EngineRoutes.Logs.cs`, `LogsReaderTests.cs`, `LogsCaptureTests.cs`, `EngineRoutesLogsTests.cs`
  - `9c4eba3` (`ST-05`): `LogsAcceptanceTests.cs`, `LogsFixtures.cs`, `LogsEndToEndTests.cs`, `LogsScreenshotTests.cs`, `docs/images/job79/*.png`, `native/porting/jobs/79-independent-review.md`
- Platform observed here: Linux, .NET 10, Avalonia headless XUnit, Node.js.
- No push, pull request, or merge was performed (`PR #?`).

## Post-review integration changes (`ST-06`)

- **Resolved `ST-05` Finding 1 (41 missing `Strings.cs` keys):** Registered all 41 English presentation keys used by `MainWindow.cs`, `MainWindow.Logs.cs`, `Core/LogsView.cs`, and `Core/PlanwharfApi.cs` in `native/Planwharf.Engine/Strings.cs`. `LiteralStringTests.Every_native_source_file_uses_resources_for_presentation_literals` and the full `Planwharf.Engine.Tests` suite now pass (4,106/4,106).
- **Project files:** Inspected `Planwharf.Engine.csproj`, `Planwharf.Native.csproj`, `Planwharf.Engine.Tests.csproj`, and `Planwharf.Native.Tests.csproj`. All four use SDK-style implicit includes and required no changes or new dependencies.
- **Preserved historical & review files:** Kept `docs/design/new-look/sections/chat-*-after.png` (from 78d), `docs/images/job79/*.png` (from `ST-05`), and `native/porting/jobs/79-independent-review.md` unchanged; archived fresh `ST-06` logs and post-`Strings.cs` 1920x1080 screenshot copies in `engineering-logs/job79/`.

## Remaining items outside `ST-06` scope (for `ST-07` / Verify)

Because `ST-06` scope is restricted to `Strings.cs`, `.csproj` files, registers, `79-validation.md`, and `engineering-logs/job79`, the following findings from `native/porting/jobs/79-independent-review.md` and `ci.cjs` remain for `ST-07` (Verify):

1. **`ST-05` Finding 2 (`MainWindow.cs`, `MainWindow.Logs.cs`):** Programmatic `projectId` reassignment outside `projectList.SelectionChanged` can leave `logsLoadedProjectId` / `logsResult` stale in `LogsSide()`.
2. **`ST-05` Finding 3 (`LogsReader.cs`):** Non-existent `DataFolder` or `AttemptsFolder` on an uninitialized notebook triggers `"rejected by containment check"` warnings instead of returning empty cleanly.
3. **`ST-05` Finding 4 (`LogRedaction.cs`, `LogRedactionTests.cs`):** Standalone unprefixed `Bearer "secret"` with quotes leaves `"secret"` unredacted.
4. **`ci.cjs` `pr-patch` failure (`native/porting/jobs/79-independent-review.md:3`):** Commit `9c4eba3` left two trailing spaces on line 3 (`**Branch:** ...`), causing `git diff --check <merge-base> HEAD` to exit 1.

## Commands and observed results (`ST-06`)

| Command | Exit | Observed result | Evidence log |
|---|---|---|---|
| `python3 .agents/check-updates.py` | 0 | Read-only check passed; upstream ECC and Matt Pocock skill updates available; none installed. | — |
| `gh pr list --state merged --limit 10 --json number,title,headRefName,mergedAt` | 0 | Confirmed PR #339 (`feat/look-sections-chat`, job 78d) merged `2026-12-16T15:58:23Z`, and PR #340 merged `2026-12-16T18:11:39Z`. | — |
| `dotnet build native/Planwharf.Engine -warnaserror` | 0 | 0 warnings, 0 errors (`IsAotCompatible=true`). | `engineering-logs/job79/build-engine.log` |
| `dotnet build native/Planwharf.Native -warnaserror` | 0 | 0 warnings, 0 errors. | `engineering-logs/job79/build-native.log` |
| `dotnet test native/Planwharf.Engine.Tests --filter "FullyQualifiedName~LiteralStringTests\|FullyQualifiedName~StringsTests"` | 0 | Passed: 10, Failed: 0, Skipped: 0 (224 ms). | — |
| `dotnet test native/Planwharf.Engine.Tests` | 0 | Passed: 4,106, Failed: 0, Skipped: 0 (1 m 5 s). | `engineering-logs/job79/engine-tests.log` |
| `dotnet test native/Planwharf.Native.Tests` | 0 | Passed: 743, Failed: 0, Skipped: 0 (1 m 13 s). Includes `LogsViewTests`, `LogsPanelTests`, `EngineRoutesLogsTests`, `LogsEndToEndTests`, and `LogsScreenshotTests`. | `engineering-logs/job79/native-tests.log` |
| `dotnet test native/Planwharf.FakeCli.Tests` | 0 | Passed: 64, Failed: 0, Skipped: 0 (229 ms). | `engineering-logs/job79/fakecli-tests.log` |
| `PLANWHARF_CI_LOGS=engineering-logs/job79 node scripts/engineering/ci.cjs` | 1 | Passed: 465, Failed: 1 (`pr-patch`: `native/porting/jobs/79-independent-review.md:3: trailing whitespace`). All syntax checks, `working-patch`, `staged-patch`, `engine/*.test.cjs`, and `scripts/engineering/*.test.cjs` passed. | `engineering-logs/job79/ci-cjs.log` |

## 1920x1080 Screenshot inspection

`LogsScreenshotTests.Captures_1920x1080_logs_overview_and_selected_copy_screenshots_using_isolated_data` passed during the full `Planwharf.Native.Tests` run after registering all 41 `Strings.cs` keys. Both rendered PNGs were visually inspected and archived in `engineering-logs/job79/` before restoring `docs/images/job79/` (to avoid modifying files outside `ST-06` scope):

- `engineering-logs/job79/logs-overview-1920x1080.png`: `1920 x 1080`, 8-bit/color RGB PNG, SHA-256 `50f018779b64cbbc932295b4058951b9138f81dcba0999d010c8f7010470968e`. Verified `Logs` tab active, `10 min` / `30 min` (active) / `60 min` chips, `All` (active) / `Engine` / `Workers` / `Lead` chips, `Copy (8)`, `Engine-wide` badge with redacted `Bearer [REDACTED]`, `Workers` failed command with `Command exit: 1`, separate `Provider exit: 1`, and `Lead` entries with `Provider exit: 0`.
- `engineering-logs/job79/logs-selected-copy-1920x1080.png`: `1920 x 1080`, 8-bit/color RGB PNG, SHA-256 `94681708bc607e1a62abc521024b8c0bbf9b27a1495f6ea9d29f40b466f8ecb0`. Verified `60 min` range active, two selected rows (`attempt-1` with `Command exit: 127` and `attempt-2` provider exit), `Copy selected (2)`, `Clear selection` enabled, and `"Copied 2 selected log entries."` rendered.
- Tracked `ST-05` screenshots in `docs/images/job79/` retain SHA-256 `4027b5f0462d5b05b0db0379f08e1019d47c5d3b0745dc66ca34a4be1eb7b67c` (`logs-overview-1920x1080.png`) and `f3298715cc2bccc8417d2c180515567f2a92167d5bafbf873ed4f155e8592fdb` (`logs-selected-copy-1920x1080.png`).

## Limitations and checks not run

- Final independent verification (`ST-07`) after `Strings.cs` registration and remaining findings (`ST-05` Findings 2–4 and `79-independent-review.md:3` whitespace) has not run yet.
- Windows and macOS GitHub CI runs (and remote Linux CI) were not executed locally.
- Native AOT `dotnet publish` was not executed locally.
- Manual desktop interactive inspection by the owner was not run.
- No push, pull request, or merge was executed.
