# Job 79 Independent Review (ST-05)

**Branch:** `planwharf/realizzare-il-job-79-su-feat-logs-view-d` (commits reviewed: `a314d60`, `83288ca`, `340912c`, `b82bf95`)  
**Verdict:** **NOT YET READY FOR WHOLE-JOB PASS** — Core engine, acquisition, route, UI, and independent acceptance flows pass on isolated data, **but** `LiteralStringTests.Every_native_source_file_uses_resources_for_presentation_literals` currently fails because 41 new `Strings.T` / `Strings.Format` keys have not yet been registered in `native/Planwharf.Engine/Strings.cs` (pending `ST-06`), and three implementation findings below require `ST-06` integration attention.

---

## 1. Review Scope & Independence

- Independently reviewed the Job 79 implementation (`ST-01` spec, `ST-02` engine model/redaction, `ST-03` acquisition/route, `ST-04` native Avalonia UI/Copy) against `AGENTS.md`, `.agents/SKILLS.md`, `native/porting/jobs/79-logs-view.md`, `.agents/skills/security-review/SKILL.md`, `.agents/skills/agent-security-hardening/SKILL.md`, and `.agents/skills/accessibility/SKILL.md`.
- Added independent acceptance, end-to-end, and screenshot tests using only isolated temporary notebooks, synthetic attempts, and `Planwharf.FakeCli`:
  - `native/Planwharf.Engine.Tests/LogsAcceptanceTests.cs`
  - `native/Planwharf.Native.Tests/LogsFixtures.cs`
  - `native/Planwharf.Native.Tests/LogsEndToEndTests.cs`
  - `native/Planwharf.Native.Tests/LogsScreenshotTests.cs`
- No production files, `Strings.cs`, `.csproj` files, personal notebooks, or historical screenshots were modified in this slice (the 4 `docs/design/new-look/sections/chat-*-after.png` files touched as a side effect of running `ChatSectionScreenshotTests` inside the full `Planwharf.Native.Tests` suite were restored with `git checkout --`).

---

## 2. Commands Run & Observed Outcomes

| Command | Outcome | Observed Result |
| --- | --- | --- |
| `python3 .agents/check-updates.py` | **PASSED** (exit 0) | Reported upstream updates for ECC (`security-review`, `accessibility`) and Matt Pocock skills; none installed. |
| `dotnet build native/Planwharf.Engine` | **PASSED** (exit 0) | 0 warnings, 0 errors (`IsAotCompatible=true`, `TreatWarningsAsErrors=true`). |
| `dotnet build native/Planwharf.Native -warnaserror` | **PASSED** (exit 0) | 0 warnings, 0 errors. |
| `dotnet test native/Planwharf.Engine.Tests --filter "FullyQualifiedName~LogsAcceptanceTests\|FullyQualifiedName~LogsTests\|FullyQualifiedName~LogRedactionTests\|FullyQualifiedName~LogsReaderTests\|FullyQualifiedName~LogsCaptureTests"` | **PASSED** (exit 0) | 32 passed, 0 failed, 0 skipped (357 ms). |
| `dotnet test native/Planwharf.Native.Tests --no-restore --filter "FullyQualifiedName~LogsEndToEndTests\|FullyQualifiedName~LogsScreenshotTests\|FullyQualifiedName~LogsViewTests\|FullyQualifiedName~LogsPanelTests\|FullyQualifiedName~EngineRoutesLogsTests"` | **PASSED** (exit 0) | 21 passed, 0 failed, 0 skipped (5 s). |
| `dotnet test native/Planwharf.Engine.Tests --no-build` | **FAILED** (exit 1) | **4,105 passed, 1 failed, 0 skipped** (total 4,106 in 1 m 4 s). Only failure: `Planwharf.Engine.Tests.LiteralStringTests.Every_native_source_file_uses_resources_for_presentation_literals` (`Planwharf.Native/MainWindow.Logs.cs: missing key Logs`). |
| `dotnet test native/Planwharf.Native.Tests --no-build` | **PASSED** (exit 0) | **743 passed, 0 failed, 0 skipped** (total 743 in 1 m 15 s). |

### Checks Not Run in ST-05
- `node scripts/engineering/ci.cjs` (deferred to `ST-06` after `Strings.cs` registration and findings resolution).
- GitHub CI cross-platform runs on Windows and macOS (and remote Linux CI).
- Manual interactive inspection by the owner on desktop builds.

---

## 3. Findings for ST-06 Integration

### Finding 1 (Blocking for Whole-Job Pass — Expected `ST-06` Work): 41 Missing `Strings.cs` Keys
- **Observed failure:** `LiteralStringTests.Every_native_source_file_uses_resources_for_presentation_literals` fails on the first missing key (`Planwharf.Native/MainWindow.Logs.cs: missing key Logs`).
- **Scope:** Auditing `MainWindow.cs`, `MainWindow.Logs.cs`, `Core/LogsView.cs`, and `Core/PlanwharfApi.cs` against `native/Planwharf.Engine/Strings.cs` confirms **41 unregistered English keys**:
  - From `MainWindow.cs` & `MainWindow.Logs.cs`: `"Logs"`, `"Clear selection"`, `"Command: {0}"`, `"Engine, worker, and lead events in the selected window."`, `"Engine-wide"`, `"Loading logs\u2026"`, `"Missing evidence"`, `"Refresh"`, `"Select all"`, `"Select entry for Copy"`, `"Select log entry from {0} at {1}"`.
  - From `Core/LogsView.cs`: `"1 older record had no timestamp and is not shown in this timed range."`, `"10 min"`, `"30 min"`, `"60 min"`, `"Command exit: not recorded (reported only)"`, `"Command exit: {0}"`, `"Copied {0} log entries."`, `"Copied {0} selected log entries."`, `"Copy ({0})"`, `"Copy selected ({0})"`, `"Could not copy logs to the clipboard."`, `"Could not load logs: {0}"`, `"No log entries in the selected range."`, `"No log entries match this filter."`, `"Provider exit: {0}"`, `"Select an existing project."`, `"Show Engine logs"`, `"Show Lead logs"`, `"Show Workers logs"`, `"Show all log sources"`, `"Show logs from the last 10 minutes"`, `"Show logs from the last 30 minutes"`, `"Show logs from the last 60 minutes"`, `"Showing the newest {0} of {1} matching entries."`, `"Timestamp unavailable"`, `"Unable to load logs."`, `"Unavailable log sources: {0}"`, `"Workers"`, `"{0} older records had no timestamp and are not shown in this timed range."`.
  - From `Core/PlanwharfApi.cs`: `"Could not read logs response."`.
- **Action for `ST-06`:** Register all 41 keys in `native/Planwharf.Engine/Strings.cs` and re-run `LiteralStringTests`, `StringsTests`, and full `Planwharf.Engine.Tests`.

### Finding 2 (Medium — Stale Project Logs on Programmatic `projectId` Reassignment)
- **Locations:** `native/Planwharf.Native/MainWindow.cs:316` (`Render()`), `MainWindow.cs:1724` (`NewProjectAsync()`), and `native/Planwharf.Native/MainWindow.Logs.cs:184` (`LogsSide()`).
- **Detail:** `OnLogsProjectChanged()` is called only from `projectList.SelectionChanged` (`MainWindow.cs:91`). When `projectId` is updated directly in `NewProjectAsync()` or reassigned in `Render()` (for example if the previously selected project is removed from `snapshot`), `OnLogsProjectChanged()` does not run, leaving `logsLoadedProjectId` and `logsResult` pointing to the previous project. In `LogsSide()`, the auto-load guard requires `logsResult == null`, so it skips reloading and renders the previous project's `logsResult` under the new `projectId`.
- **Action for `ST-06`:** In `LogsSide()` (and/or wherever `projectId` is assigned), check `!string.Equals(logsLoadedProjectId, projectId, StringComparison.Ordinal)` before rendering `logsResult` so a mismatched `logsResult` is cleared and reloaded rather than displayed under another project.

### Finding 3 (Low/Medium — False Containment Warnings When `DataFolder` or `AttemptsFolder` Does Not Exist Yet)
- **Locations:** `native/Planwharf.Engine/LogsReader.cs:184-206`, `:452-456`, `:883-887`, and `:1710-1734` (`ResolveTrustedFile`).
- **Detail:** `ResolveTrustedFile` delegates root resolution to `ProjectWorkspace.LinkedWorkspace(rootFolder)`, which returns `null` when `rootFolder` does not exist on disk (`ProjectWorkspace.cs:40-50`). For a brand-new or uninitialized notebook directory before first run, `LogsReader` treats `null` as a security containment failure and adds `"Engine diary path rejected by containment check."`, `"Attempts store path rejected by containment check."`, and `"Lead invocations path rejected by containment check."` to `MissingSources` (observed in `LogsAcceptanceTests.Handles_empty_sources_missing_evidence_and_concurrent_appends_safely`).
- **Action for `ST-06`:** Return early without a containment warning when `!Directory.Exists(rootFolder)`, reserving `"rejected by containment check"` messages strictly for actual path escapes, invalid names, or unsafe reparse targets.

### Finding 4 (Low — Quoted Standalone `Bearer` Token Edge Case in `LogRedaction`)
- **Location:** `native/Planwharf.Engine/LogRedaction.cs:30-32`.
- **Detail:** `BearerAuth` (`@"\b(bearer[" + HWs + @"]+)[^\s,;""']+"`) stops at quotes. `Authorization: Bearer "secret"` is caught by `Assignment`, whereas an unprefixed `Bearer "secret"` stops before the opening quote and leaves `"secret"` unredacted.
- **Action for `ST-06`:** Support optional quoted tokens in `BearerAuth` (consistent with `Assignment` and `CliFlags`) and add a regression test in `LogRedactionTests`.

### Finding 5 (Operational Note — `ChatSectionScreenshotTests` Mutates Historical `chat-*-after.png` on Full `Native.Tests` Run)
- **Location:** `native/Planwharf.Native.Tests/ChatSectionScreenshotTests.cs:91-92`.
- **Detail:** Running the full `Planwharf.Native.Tests` assembly invokes `ChatSectionScreenshotTests`, which overwrites `docs/design/new-look/sections/chat-*-after.png` with fresh renders. `ST-05` restored those 4 files via `git checkout --`; `ST-06` should verify `git status` after running `Planwharf.Native.Tests` so unrelated screenshot files are not accidentally committed.

---

## 4. Acceptance Coverage Summary

Verified independently across `LogsAcceptanceTests`, `LogsEndToEndTests`, and `LogsScreenshotTests`:
- **Connected path:** Engine diary (`DiaryLocal`), retained timeline/notes, worker streams/exits + `CSharpEngineConnection.LaunchWorker` live receipt capture (`Planwharf.FakeCli`), and lead invocations/asks/receipts (`Runner.AskOrchestratorAsync` + `Planwharf.FakeCli`) -> `GET /api/logs` (`EngineRoutes.DispatchAsync`) and real `CSharpEngineConnection` -> `PlanwharfApi.LogsAsync` -> `MainWindow` Logs panel -> `Copy` clipboard payload.
- **Time ranges & exact boundaries:** `10`, `30`, and `60` minutes tested at `cutoff - 1 tick`, `cutoff`, `now`, `now + 1 tick` across `SourceUtc`, `SourceOffset` (`+03:00`), `DiaryLocal` (custom `UTC+2` / `UTC+1`), `CapturedReceipt`, and `Missing` provenance, with CRLF/LF portability and `ScenarioParityTests.RealRootForTests` / `ResolveRealRoot`.
- **Commands, exits & retries:** Complete multi-filter commands preserved; observed `exit 0`, `exit 1`, and `exit 127` (`did not run`) distinguished from `ProviderExitCode` and reported-only `tool_use` commands (`CommandExitCode == null`, `"Command exit: not recorded (reported only)"`); multi-attempt retries preserved.
- **Redaction & immutability:** Seeded secrets (`sk-proj-*`, `ghp_*`, `x-api-key`, credentialed URLs, `Bearer`, cross-project secrets) verified absent from `LogsResult` JSON, rendered `MainWindow` controls, and clipboard payloads while SHA-256 hashes of original raw files on disk remained unchanged.
- **Async race safety, concurrency & empty states:** Stale out-of-order routed replies, project switching via project list, empty sources, and concurrent background appends during reads/refreshes all handled without stale rendering, stale copy, or exceptions.

---

## 5. Genuine 1920x1080 Headless Screenshots (`docs/images/job79/`)

Captured by `LogsScreenshotTests.Captures_1920x1080_logs_overview_and_selected_copy_screenshots_using_isolated_data` using isolated sample data and `RoutedTestConnection`:

1. **`docs/images/job79/logs-overview-1920x1080.png`**
   - **Dimensions:** `1920 x 1080`, 8-bit/color RGB PNG, non-interlaced (`218,983` bytes)
   - **SHA-256:** `4027b5f0462d5b05b0db0379f08e1019d47c5d3b0745dc66ca34a4be1eb7b67c`
   - **Visual inspection:** Verified `Logs` tab active, `10 min` / `30 min` (active) / `60 min` chips, `All` (active) / `Engine` / `Workers` / `Lead` chips, `Copy (8)` / `Select all` / `Clear selection` / `Refresh` controls, `Engine-wide` badge with redacted `Bearer [REDACTED]`, `Workers` failed command (`curl -H "x-api-key: [REDACTED]" https://[REDACTED]@example.test && dotnet test --filter ForecastTests`) with `Command exit: 1` and separate `Provider exit: 1` entry, and `Lead` entries (`gpt-6-astra`) with `Provider exit: 0` and redacted ask preview.

2. **`docs/images/job79/logs-selected-copy-1920x1080.png`**
   - **Dimensions:** `1920 x 1080`, 8-bit/color RGB PNG, non-interlaced (`221,421` bytes)
   - **SHA-256:** `f3298715cc2bccc8417d2c180515567f2a92167d5bafbf873ed4f155e8592fdb`
   - **Visual inspection:** Verified `60 min` range active, `attempt-1` (`Command did not run (exit 127)` / `Command: dotnet test --filter OldSuite` / `Command exit: 127`) and `attempt-2` provider-exit entry checked, button updated to `Copy selected (2)`, `Clear selection` enabled, and `"Copied 2 selected log entries."` feedback visibly rendered.
