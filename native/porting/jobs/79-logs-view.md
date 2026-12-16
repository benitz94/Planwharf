# Job 79: Logs you can copy

**Goal.** Specify the native C# Logs view for Planwharf (`engine`, `workers`, and `lead`), with `10` / `30` / `60`-minute ranges, observed commands and exit codes, secret masking, and **Copy** selection semantics. This sheet authorizes the planned implementation slices (`ST-02` through `ST-06`); it does not mark job 79 implemented or verified.

## Repository and branch state

Rechecked before authoring this sheet:
- Workspace: `/home/benito/Projects/planwharf`, single git worktree, clean working tree at slice start.
- Current branch and HEAD: `planwharf/realizzare-il-job-79-su-feat-logs-view-d` at `35d3a32f990472114ce3322b973ccdda0d818862` (PR #339 merged, `feat/look-sections-chat`).
- Refreshed `origin/main`: `9d7651aa0762bd881614d9155ed554fa9bb0bfcb` (PR #340 merged, `fix/step-count-resets-daily`).
- `feat/logs-view` status: neither local `feat/logs-view` nor `remotes/origin/feat/logs-view` exists.
- **Managed branch vs requested delivery branch:** Per `docs/NEXT-WORK.md` rule 4, all slices of this MegaTask stay on the notebook-managed branch `planwharf/realizzare-il-job-79-su-feat-logs-view-d` and commit their scoped files there without switching branches or resetting existing work. The requested `feat/logs-view` delivery branch in `docs/NEXT-WORK.md` maps to the final integrated state on this managed branch for owner review/PR creation (no worker pushes, merges, or resets).
- Startup skill check (`python3 .agents/check-updates.py`): upstream changes reported for ECC (`security-review`, `accessibility`) and Matt Pocock skills; no local differences; no skill updates authorized.
- Scope boundary: native C# (`Planwharf.Engine` and `Planwharf.Native`) only. Jobs 80–94, legacy web UI, and Electron/`server.cjs` changes are excluded. All documentation and product text must be English.

## Port

This is a native C# feature, not a new JavaScript module port. Because `ST-03` (acquisition/transport) and `ST-04` (native UI) run in parallel after `ST-02` (pure engine model/redaction), file ownership and contracts are strictly partitioned:

| Owner | Owned files | Responsibility |
| --- | --- | --- |
| `ST-01` (this sheet) | `native/porting/jobs/79-logs-view.md` | Specification, shared contract, ownership, acceptance & screenshot plan. |
| `ST-02` (engine model & redaction) | `native/Planwharf.Engine/LogEntry.cs`, `Logs.cs`, `LogRedaction.cs`; `native/Planwharf.Engine.Tests/LogsTests.cs`, `LogRedactionTests.cs` | Normalized log entry contract, AOT-safe JSON serialization, deterministic 10/30/60m filtering/ordering, Copy text formatting, and secret redaction before truncation. |
| `ST-03` (acquisition & route) | `native/Planwharf.Engine/LogsReader.cs`, `Orchestrator.Logs.cs`, `Runner.cs`, `Execution.cs`, `Orchestrator.Ask.cs`, `Orchestrator.Work.cs`; `native/Planwharf.Native/Core/CSharpEngineConnection.cs`, `IEngineConnection.cs`, `EngineRoutes.cs`, `EngineRoutes.Logs.cs`; `native/Planwharf.Engine.Tests/LogsReaderTests.cs`, `LogsCaptureTests.cs`; `native/Planwharf.Native.Tests/EngineRoutesLogsTests.cs` | Read retained engine diary, project events/timeline, worker attempts/streams/exits, and lead invocations/asks; add minimal timestamped receipt capture for future worker/lead streams without mutating raw logs; expose `GET /api/logs`. |
| `ST-04` (native UI & Copy) | `native/Planwharf.Native/MainWindow.cs`, `MainWindow.Logs.cs`, `Core/LogsView.cs`, `Core/PlanwharfApi.cs`; `native/Planwharf.Native.Tests/LogsViewTests.cs`, `LogsPanelTests.cs` | Reachable **Logs** panel (`Look.Section`), 10/30/60m and source filters, command/exit display, selection + **Copy**, loading/empty/missing-evidence/truncated/error states, async stale-reply protection, keyboard accessibility. |
| `ST-05` (independent review & screenshots) | `native/Planwharf.Engine.Tests/LogsAcceptanceTests.cs`; `native/Planwharf.Native.Tests/LogsEndToEndTests.cs`, `LogsScreenshotTests.cs`, `LogsFixtures.cs`; `docs/images/job79/`; `native/porting/jobs/79-independent-review.md` | Independent end-to-end acceptance tests, genuine 1920x1080 PNG screenshots with isolated sample data, and review findings report. |
| `ST-06` (integration & registers) | `native/Planwharf.Engine/Strings.cs`; `*.csproj` if needed; `native/porting/jobs/79-validation.md`, `native/porting/PLAN.md`, `docs/NEXT-WORK.md`, `docs/BUILT-WITH-PLANWHARF.md`, `.planwharf/plan.md`, `engineering-logs/job79/` | Register new `Strings.T` keys, resolve `ST-05` findings, run full builds/tests/CI checks, save fresh validation evidence, update registers (recording 78/78d merged via #339; job 79 PR `#?`). |

Rules for parallel safety:
- `ST-02`, `ST-03`, and `ST-04` must not modify `Strings.cs`, `Look.cs`, `.csproj` files, progress registers, or `ActivityEvents`/`ActivityEvidence` parity behavior.
- `ST-04` wraps every new UI literal in `Strings.T(...)` or `Strings.Format(...)` (to pass `LiteralStringTests` once integrated) and hands the exact key list to `ST-06` for registration in `Strings.cs`.
- `ST-04` uses existing `Look.Icons` keys (`"clock"`, `"file"`, `"copy"`, `"check"`, `"alert"`, `"refresh"`) because `Look.cs` does not have a `"logs"` icon and is outside `ST-04`'s scope.

## Shared contract

### 1. Pure engine types (`Planwharf.Engine`, Native AOT-safe)

Use `System.Text.Json.Nodes` (`JsonObject`/`JsonArray`/`JsonValue`) for JSON conversion (no reflection, zero warnings under `IsAotCompatible` and `TreatWarningsAsErrors`, no new NuGet packages).

- **`LogsLimits`** (constants):
  - `MaxReadBytesPerFile = 2 * 1024 * 1024` (2 MiB per file tail read, newline-aligned when tailed)
  - `MaxLineBytes = 64 * 1024` (64 KiB max raw source line; oversized lines become bounded omission/truncation entries rather than crashing)
  - `MaxMessageChars = 4_096`
  - `MaxCommandChars = 8_192` (preserves full commands such as `dotnet test --filter ...`; truncated only beyond 8,192 chars with explicit marker)
  - `MaxOutputChars = 2_048` (optional bounded command output excerpt when attached)
  - `MaxEntriesReturned = 500` (keep newest 500 matching entries within the window; mark `Truncated = true`)
  - `MaxResponseBytes = 512 * 1024` (512 KiB bounded JSON payload; trim oldest entries if serialized JSON exceeds cap and mark `Truncated = true`)
- **`LogSourceKind`** enum (wire strings `"engine"`, `"worker"`, `"lead"`):
  - `Engine`: engine diary (`native-csharp.log`), retained project `execution.timeline` and `row["log"]` notes/lifecycle events.
  - `Worker`: worker attempt records (`attempts.json`, `execution.subTasks`/`results`, `dispatch`/`workerHistory`), `Runner` worker stream (`logs/<attemptId>.log` + receipt sidecar), `exit.json`, `CheckOutcomes` command records.
  - `Lead`: lead/supervisor invocations (`invocations.jsonl` with `role` `"orchestrator"` or `"supervisor"`), retained `asks` records, and captured lead stream/command/diagnostic events.
- **`TimestampProvenance`** enum (wire strings):
  - `SourceUtc` (`"source-utc"`): explicit ISO-8601 `Z` timestamp recorded in the source record.
  - `SourceOffset` (`"source-offset"`): explicit ISO-8601 timestamp with numeric offset recorded in the source record.
  - `DiaryLocal` (`"diary-local"`): offset-less wall-clock timestamp (`yyyy-MM-dd HH:mm:ss.fff`) from `native-csharp.log`, interpreted with injected `TimeZoneInfo` (default `TimeZoneInfo.Local`).
  - `CapturedReceipt` (`"captured-receipt"`): UTC receipt timestamp recorded when a live worker or lead stream line lacked an upstream timestamp.
  - `Missing` (`"missing"`): historical or malformed entry with no recorded timestamp (`TimestampUtc == null`).
- **`EvidenceProvenance`** enum (wire strings):
  - `Observed` (`"observed"`): directly observed command execution with recorded exit code or launch/timeout failure (`CheckOutcomes.Observed`).
  - `Reported` (`"reported"`): provider stream tool call or model/worker claim without an observed command exit (`CheckOutcomes.Reported`).
  - `Metadata` (`"metadata"`): lifecycle/process/invocation metadata (e.g., `providerExitCode` from `exit.json` or `invocations.jsonl`, diary line, timeline event).
  - `Missing` (`"missing"`): expected execution evidence unavailable or unreadable.
- **`LogEntry`** sealed record:
  - `string Id` (deterministic non-empty ID per source record)
  - `LogSourceKind Source`
  - `string Scope` (`"project"` or `"engine"` — `"engine"` only for engine-wide diary lines with no `ProjectId`)
  - `string? ProjectId`
  - `string? JobId`
  - `string? MegaTaskId`
  - `string? SubTaskId`
  - `string? AttemptId`
  - `string? Actor` (human-readable role/model/source label, e.g., `"Engine"`, `"Worker · GPT-6.1 Sol"`, `"Lead · GPT-6 Astra"`)
  - `string? Provider`
  - `string? Model`
  - `DateTimeOffset? TimestampUtc`
  - `string? TimestampRaw`
  - `TimestampProvenance TimestampProvenance`
  - `string Message` (redacted, bounded)
  - `string? Command` (redacted, complete up to `MaxCommandChars`)
  - `int? CommandExitCode` (actual observed shell/check command exit code ONLY; `null` when unavailable)
  - `int? ProviderExitCode` (provider CLI process exit code ONLY; never copied into `CommandExitCode`)
  - `string? CheckOutcome` (`CheckOutcomes` constant when command/check classification applies, e.g., `"passed"`, `"failed"`, `"did not run"`, `"timed out"`, `"skipped"`, `"unknown"`, or `null`)
  - `EvidenceProvenance EvidenceProvenance`
  - `bool Truncated`
  - `long Sequence` (monotonic read/capture tie-breaker within source)
- **`LogsQuery`** sealed record: `string ProjectId`, `int RangeMinutes` (`10` | `30` | `60`), `LogSourceKind? SourceFilter` (`null` = all), `DateTimeOffset NowUtc`, `TimeZoneInfo? LocalZone = null`.
- **`LogsResult`** sealed record: `string ProjectId`, `string ProjectName`, `int RangeMinutes`, `string Source`, `DateTimeOffset WindowStartUtc`, `DateTimeOffset WindowEndUtc`, `IReadOnlyList<LogEntry> Entries`, `int TotalMatched`, `bool Truncated`, `int UntimestampedCount`, `int FutureExcludedCount`, `int MalformedCount`, `IReadOnlyList<string> MissingSources`, `IReadOnlyList<string> Warnings`, `string? Error = null`.

### 2. HTTP-shaped route contract (`GET /api/logs`)

Registered in `EngineRoutes.cs` via `AddLogsRoutes` (implemented in `EngineRoutes.Logs.cs`):
- **Request:** `GET /api/logs?projectId=<id>&minutes=<10|30|60>&source=<all|engine|worker|lead>`
  - `projectId`: required; must match a project in `plan.json`. Missing/unknown `projectId` returns `400` (`"Select an existing project."` or `"Project not found."`).
  - `minutes`: optional, defaults to `30`; must be `"10"`, `"30"`, or `"60"`. Any other value returns `400` (`"Invalid logs time range."`).
  - `source`: optional, defaults to `"all"`; must be `"all"`, `"engine"`, `"worker"`, or `"lead"`. Any other value returns `400` (`"Invalid logs source filter."`).
  - Unknown query parameters return `400` (`"Invalid logs query fields."`).
  - No path, file, or arbitrary directory parameter is accepted.
- **Response (`200 OK`, JSON):**
  ```json
  {
    "ok": true,
    "projectId": "planwharf",
    "projectName": "Planwharf",
    "rangeMinutes": 30,
    "source": "all",
    "windowStartUtc": "2026-12-16T18:11:21.000Z",
    "windowEndUtc": "2026-12-16T18:41:21.000Z",
    "totalMatched": 4,
    "truncated": false,
    "untimestampedCount": 0,
    "futureExcludedCount": 0,
    "malformedCount": 0,
    "missingSources": [],
    "warnings": [],
    "entries": [
      {
        "id": "eng-1",
        "source": "worker",
        "scope": "project",
        "projectId": "planwharf",
        "jobId": "task-1",
        "megaTaskId": "MT-1",
        "subTaskId": "MT-1-ST-01",
        "attemptId": "attempt-12",
        "actor": "Worker · GPT-6.1 Sol",
        "provider": "codex",
        "model": "gpt-6.1-sol",
        "timestampUtc": "2026-12-16T18:35:00.000Z",
        "timestampRaw": "2026-12-16T18:35:00.000Z",
        "timestampProvenance": "source-utc",
        "message": "Command failed (exit 1)",
        "command": "dotnet test native/Planwharf.Engine.Tests --filter LogsTests",
        "commandExitCode": 1,
        "providerExitCode": null,
        "checkOutcome": "failed",
        "evidenceProvenance": "observed",
        "truncated": false,
        "sequence": 12
      }
    ]
  }
  ```

### 3. UI presentation keys (`Strings.T` / `Strings.Format`)

`ST-04` uses these exact English strings via `Strings.T` / `Strings.Format`, and `ST-06` registers every new key in `native/Planwharf.Engine/Strings.cs`:
- `"Logs"` (panel tab and side-panel title)
- `"Last 10 minutes"`, `"Last 30 minutes"`, `"Last 60 minutes"` (range buttons/chips, or `"10 min"`, `"30 min"`, `"60 min"` with accessible names `"Show logs from the last 10 minutes"`, `"Show logs from the last 30 minutes"`, `"Show logs from the last 60 minutes"`)
- `"All"`, `"Engine"`, `"Workers"`, `"Lead"` (source filter controls)
- `"Engine-wide"` (badge for `scope == "engine"` entries)
- `"Copy"`, `"Copy ({0})"`, `"Copy selected ({0})"`, `"Select all"`, `"Clear selection"`, `"Refresh"`
- `"Copied {0} log entries."`, `"Copied {0} selected log entries."`, `"Could not copy logs to the clipboard."`
- `"Loading logs\u2026"`, `"No log entries in the selected range."`, `"No log entries match this filter."`
- `"Showing the newest {0} of {1} matching entries."` (truncated banner)
- `"Command exit: {0}"`, `"Command exit: not recorded (reported only)"`, `"Provider exit: {0}"`, `"Command: {0}"`
- `"Could not load logs: {0}"`

## What to watch

### Acceptance criteria

1. **Source coverage:** A project's **Logs** view surfaces real entries from **Engine** (`native-csharp.log`, retained `execution.timeline` events, and `projects[id].log`), **Workers** (active/historical attempts in `attempts.json`, `dispatch`/`workerHistory`, `Runner` worker stream `logs/<attemptId>.log` + receipt sidecar, `results/<attemptId>.exit.json`, and `CheckOutcomes` command records), and **Lead** (`invocations.jsonl` rows with `role` `"orchestrator"` or `"supervisor"`, retained `asks` records, and captured lead stream/diagnostic records).
2. **Time ranges (`10` / `30` / `60` minutes):** Filtering by 10, 30, or 60 minutes uses an injected `NowUtc` clock and returns every retained entry in `[NowUtc - range, NowUtc]` within disclosed bounds (never capped to `row["log"]`'s 12-item preview, `PanelViews.Progress`'s 15-item slice, or `ActivityEvidence`'s 20-entry cap).
3. **Observed commands and exit codes:** Complete commands (up to `MaxCommandChars`, except secret masking) and actual `CommandExitCode` values appear clearly (e.g., explaining `"Tests did not run"` via exit `127` or `"command not found"`). `ProviderExitCode` is labelled separately and never shown as `CommandExitCode`; reported tool calls or model claims without observed command exit show `"Command exit: not recorded (reported only)"`.
4. **Secret masking:** Every externally displayed, returned, or copied string (`Message`, `Command`, `Actor`, `Error`, formatted Copy text) passes through `LogRedaction` **before** any truncation. Original raw files on disk remain unchanged.
5. **Copy button:** Selecting zero entries copies all currently filtered visible entries; selecting one or more entries copies only the selected entries in chronological order. Clipboard receives only redacted text, with explicit English success or failure feedback.
6. **Isolation & async safety:** Switching projects never shows or copies another project's entries; out-of-order async responses with a stale generation or mismatched project/range are discarded.
7. **Screenshots & verification:** All engine, acquisition, UI, and independent acceptance tests pass on isolated sample data, and genuine headless `1920x1080` PNG screenshots are captured in `docs/images/job79/` and verified by `ST-05` / `ST-06`.

### Source coverage & minimal timestamped capture (`ST-03`)

- **Engine diary (`Diary.cs`, `CSharpEngineConnection.cs`):** `CSharpEngineConnection.Log` writes `DateTime.Now` (`yyyy-MM-dd HH:mm:ss.fff`, local wall-clock without offset) to `<DataFolder>/native-csharp.log`, rotating by delete above `2_000_000` bytes. Parse each timestamped line using the injected `LocalZone` (`TimestampProvenance.DiaryLocal`). Continuation lines without a timestamp prefix attach to the preceding entry if bounded or become `TimestampProvenance.Missing`; never fabricate timestamps.
- **Retained project events (`Orchestrator.cs`, `OrchestratorState.cs`, `Execution.cs`):** Read all matching `projectId` entries from `execution.timeline` (`createdAt`, `type`, `summary`, `reference`) and `projects[projectId].log` (`at`, `text`), deduplicating overlapping `NOTE` entries that `Orchestrator.Note` writes to both.
- **Worker attempts & streams (`Attempts.cs`, `Runner.cs`, `Execution.cs`, `ActivitySessions.cs`, `ActivityEvidence.cs`):** Enumerate attempts for `projectId` from `attempts.json`, `execution.subTasks`, `execution.results`, `projects[projectId].dispatch`, and `workerHistory`. Resolve `logPath`, `exitPath`, and `structuredResultPath` strictly from those trusted records under `DataFolder` / `AttemptsFolder` (`ProjectWorkspace`-style containment; reject traversal/reparse escapes).
  - Do **not** alter `logs/<attemptId>.log` raw format (`ActivityEvidence`, `Activity`, and `StructuredFinal` depend on it).
  - Where `CSharpEngineConnection.LaunchWorker` drains worker stdout/stderr lines that lack an upstream `"timestamp"` or `"at"`, write a minimal JSONL receipt sidecar alongside it (`logs/<attemptId>.receipts.jsonl`, storing `{ "seq", "stream", "receivedAt", "line" }` or line-number + UTC `receivedAt`). When `LogsReader` merges `logs/<attemptId>.log` with its receipt sidecar, lines with an upstream timestamp keep `SourceUtc`/`SourceOffset`, lines matched to a receipt record get `CapturedReceipt`, and older un-timestamped historical files keep `TimestampUtc = null` and `TimestampProvenance.Missing`.
- **Lead invocations (`Invocations.cs`, `Orchestrator.cs`, `Orchestrator.Ask.cs`, `Runner.cs`, `CSharpEngineConnection.cs`):**
  - Read `invocations.jsonl` entries (`role` `"orchestrator"` or `"supervisor"`, matching `projectId`) and retained `asks` records (`projectId`, `createdAt`, `orchestratorId`, `diagnostic`, `failure`, `error` — never expose unredacted prompts/secrets).
  - Add minimal timestamped capture for future `Runner.AskOrchestratorAsync` / `Orchestrator.Ask.cs` calls (e.g., `logs/lead-<projectId-or-global>.receipts.jsonl` or `LedgerLeadAdapter` bounded redacted event capture recording `receivedAt`, `projectId`, `model`, `provider`, tool/command notices, diagnostics, and `processExit`), leaving `invocations.jsonl`'s metadata-only invariant untouched (`Invocations.cs:11`).

### Project isolation

- Require a valid `projectId` existing in `plan.json`. Never accept file paths from API callers.
- Worker attempts, `execution.timeline`, `row["log"]`, `workerHistory`, `asks`, and `invocations.jsonl` rows must match `projectId` exactly; rows belonging to other projects are strictly excluded.
- Engine-wide `native-csharp.log` diary lines carry no structured `projectId` (`Scope = "engine"`, `ProjectId = null`). Include engine-wide lines **only** when they do not reference any other known project's `projectId`, project name, or linked folder path (and always pass through `LogRedaction`). Mark them `"Engine-wide"` in the UI and Copy output so they are never mistaken for project-scoped worker output.

### Timestamp provenance, boundaries & ordering

- **No invented timestamps:** Never infer an event timestamp from `File.GetLastWriteTimeUtc`, file creation time, or `DateTimeOffset.UtcNow` at read time.
- **Exact window boundaries:** `WindowStartUtc = NowUtc - TimeSpan.FromMinutes(RangeMinutes)`, `WindowEndUtc = NowUtc`.
  - An entry with non-null `TimestampUtc` is included iff `WindowStartUtc <= TimestampUtc && TimestampUtc <= WindowEndUtc` (comparing UTC instants across any source offset).
  - Exact boundary `ts == WindowStartUtc` is **included**; `ts == WindowStartUtc.AddTicks(-1)` is **excluded**.
  - Exact `ts == WindowEndUtc` is **included**; future entries (`ts > WindowEndUtc`) are **excluded** and counted in `FutureExcludedCount`.
  - Entries with `TimestampProvenance.Missing` (`TimestampUtc == null`) are excluded from the timed window and counted in `UntimestampedCount` (surfaced in `Warnings`, e.g., `"12 older records had no timestamp and are not shown in this timed range."`).
- **Deterministic ordering:** Sort matched entries chronologically ascending (`TimestampUtc` ascending), breaking ties deterministically by `Source` rank (`Engine`, `Worker`, `Lead`), then `Sequence` ascending, then `AttemptId` ordinal, then `Id` ordinal. If `TotalMatched > MaxEntriesReturned`, retain the newest `MaxEntriesReturned` entries (preserving ascending order among the retained slice) and set `Truncated = true`.

### Command preservation, exit codes & CheckOutcomes

- Preserve complete commands up to `MaxCommandChars` (`8192`) so multi-filter test invocations remain legible; wrap or scroll horizontally in the UI rather than cropping at 260 characters.
- Reuse `CheckOutcomes.Classify` / `CheckOutcomes.NegativeControl` semantics for command records without modifying `CheckOutcomes.cs` behavior or turning a provider exit into a command exit:
  - `CommandExitCode`: set only from an observed command execution record (`codex` `command_execution.exit_code`, `grok` `tool_result.exit_code`, or equivalent observed command exit).
  - `ProviderExitCode`: set only from provider process exit (`exit.json`, `invocations.jsonl` `processExit`, `AskOrchestratorResult.ProcessExit`).
  - `claude` `tool_use` / `antigravity` `step_update` command calls without a recorded command `exit_code` keep `CommandExitCode = null`, `EvidenceProvenance = Reported`, and display `"Command exit: not recorded (reported only)"`.
  - Commands with `exit 127` or matching `CheckOutcomes.NegativeControl` (`command not found`, `not_run`, `timed out`) surface their `CheckOutcomes` state (`did not run`, `timed out`, `failed`).

### Redaction (`LogRedaction`)

- **Do not modify `ActivityEvents.Sanitize` or `ActivityEvidence.Redact`** (both have parity JSON contracts and HTML-escape `<`/`>`).
- `LogRedaction.Redact` preserves `<` and `>` as literal characters (for readable shell commands and plain-text clipboard Copy), normalizes CRLF to LF, strips ANSI CSI/OSC sequences and control chars (`0x00–0x08`, `0x0B–0x0C`, `0x0E–0x1F`, `0x7F`), and redacts **before** truncation:
  1. Multiline private keys (`-----BEGIN ... PRIVATE KEY-----` through `-----END ... PRIVATE KEY-----` or end-of-text if truncated), replaced with `[REDACTED PRIVATE KEY]`.
  2. Bearer / Basic auth headers (`Bearer <token>`, `Basic <token>`, ASCII case-insensitive).
  3. Assignments (`api_key`, `api-key`, `access_token`, `access_key`, `refresh_token`, `token`, `password`, `passwd`, `secret`, `client_secret`, `authorization`, `cookie`, `x-api-key`, JSON `"key": "val"` and `KEY=val` / `KEY: val`, quoted or unquoted).
  4. Secret CLI flags (`--api-key`, `--api_key`, `--access-token`, `--refresh-token`, `--token`, `--password`, `--passwd`, `--secret`, `--client-secret`, `--auth-token` with `=` or whitespace value).
  5. Credential-bearing URLs (`http(s)://user:pass@host` and `http(s)://token@host`, replacing credentials before `@` with `[REDACTED]@`).
  6. Known provider tokens (`sk-...`, `sk-proj-...`, `sk-ant-...`, `gh[pousr]_...`, `github_pat_...`, `xai-...`, `AIza...`, `AKIA...`/`ASIA...`, JWT `eyJ...`, Telegram bot tokens `\d{6,12}:[A-Za-z0-9_-]{30,}`).
  7. Long standalone high-entropy base64url/encoded blobs (`>= 48` chars on their own line) while avoiding false positives on ordinary prose (`"no tokens used"`, `"keyboard"`, `"public key"`).
- **Safe truncation:** `LogRedaction.RedactAndBound` redacts first, then trims by UTF-16 length without splitting a surrogate pair (`char.IsHighSurrogate` check) and appends `" [truncated]"` (setting `truncated = true`).

### UI panel, Copy selection semantics, error states & accessibility (`ST-04`)

- **Navigation & layout:** Add `("logs", Strings.T("Logs"), "clock")` (or `"file"`) to `MainWindow.Panels` (keep side panel width generous or readable for logs, e.g., existing `sidePanel` or widen cleanly when `sideMode == "logs"` if needed without breaking existing panel tests — verify existing `WindowTests` / `LookSectionTests`!). Build contents in `MainWindow.Logs.cs` using `Look.Section` cards (`Look.SectionCards = true`), `Look.Chip` / `Look.Button`, and existing `Palette` tokens.
- **Controls:**
  - Time range selector: `10 min`, `30 min` (default), `60 min` (`Look.Chip` toggle group with explicit accessible names and keyboard focus).
  - Source filter: `All` (default), `Engine`, `Workers`, `Lead`.
  - Entry list: each entry renders timestamp (formatted with `Strings.Culture` or `"Timestamp unavailable"`), source/actor badge (`Engine`, `Workers`, `Lead`, plus `"Engine-wide"` when `Scope == "engine"`), message, wrapped/scrollable complete command (when present), `Command exit: N` or `Command exit: not recorded (reported only)`, and `Provider exit: N` (when present, clearly distinct).
  - Selection & **Copy**: each entry row has an accessible selection toggle/checkbox (`Select` / `IsChecked`). Clicking **Select all** selects all currently visible entries; **Clear selection** clears `SelectedIds`. When `SelectedIds` is non-empty, **Copy** copies only the selected visible entries; when `SelectedIds` is empty, **Copy** copies all currently visible entries. When visible entries are empty, **Copy** is disabled. Switching project or range clears `SelectedIds` and updates generation state before rendering or copying.
  - Clipboard call: `Clipboard?.SetTextAsync(formattedText)` wrapped in `try/catch`; show `"Copied {N} log entries."` / `"Copied {N} selected log entries."` on success, or `"Could not copy logs to the clipboard."` in `Palette.Danger` when `Clipboard == null` or throws.
  - **States:** Loading (`"Loading logs\u2026"`), Empty (`"No log entries in the selected range."` / `"No log entries match this filter."`), Missing-evidence warnings (`MissingSources` / `UntimestampedCount` shown in an inline `Look.Section` or `Palette.Warn` notice), Truncated banner (`"Showing the newest {0} of {1} matching entries."`), and Error (`"Could not load logs: {0}"` without raw paths or stack traces).
  - **Async race safety:** Increment `_logsGeneration` on every project switch, range/source change, or manual refresh; drop any returning response whose generation or `(projectId, minutes, source)` no longer matches the active UI state.

## Comparison

Job 79 is a native C#-only feature; no JavaScript module or parity JSON file is added or modified. Existing `ActivityEvents.Sanitize`, `ActivityEvidence.TechnicalEvidence`, `ActivitySessions`, and `CheckOutcomes` parity behavior must remain unchanged.

## Before you start

Read `AGENTS.md`, `.agents/SKILLS.md`, `native/porting/README.md`, and this sheet. Apply `.agents/skills/security-review/SKILL.md`, `.agents/skills/agent-security-hardening/SKILL.md`, and `.agents/skills/accessibility/SKILL.md` in the corresponding slices.

**Assumptions decided without interview (autonomous mode):**
- Default range on opening the Logs panel is `30` minutes (`10`, `30`, and `60` minutes are one click apart).
- Default ordering is chronological ascending (oldest to newest in the window) so pasted traces read top-to-bottom as a causal sequence, with newest-first trimming only when `MaxEntriesReturned` (`500`) is exceeded.
- Empty selection defaults **Copy** to all currently visible filtered entries (with explicit count on the button), while selecting one or more entries restricts **Copy** to the chosen subset.
- Future stream timestamp capture uses sidecar `.receipts.jsonl` files rather than altering `logs/<attemptId>.log` line formats, preserving backward compatibility with `ActivityEvidence` and `StructuredFinal`.

## Check

### Acceptance tests & 1920x1080 screenshots (for `ST-02`–`ST-06`)

All tests must be portable across Windows, Linux, and macOS (`Path.Combine`, `ScenarioParityTests.RealRootForTests`, injected `NowUtc` and `TimeZoneInfo`, no real AI tools, no personal notebooks, no newline/case-sensitivity assumptions):
- `ST-02`: `dotnet build native/Planwharf.Engine` and `dotnet test native/Planwharf.Engine.Tests --filter "FullyQualifiedName~LogsTests|FullyQualifiedName~LogRedactionTests"` — time boundaries (`cutoff`, `cutoff - 1ms`, `now`, `now + 1ms`, offsets), missing/malformed timestamps, ordering, `CheckOutcomes` integration, all secret classes & redact-before-truncate boundary tests, `FormatCopyText`.
- `ST-03`: `dotnet test native/Planwharf.Engine.Tests --filter "FullyQualifiedName~LogsReaderTests|FullyQualifiedName~LogsCaptureTests"` and `dotnet test native/Planwharf.Native.Tests --filter EngineRoutesLogsTests` — real `Diary` / `timeline` / `attempts` / `Runner` / `invocations.jsonl` / `asks` acquisition, cross-project exclusion, missing/rotating/partial files, receipt timestamp capture & provenance, `GET /api/logs` validation and bounded output.
- `ST-04`: `dotnet test native/Planwharf.Native.Tests --filter "FullyQualifiedName~LogsViewTests|FullyQualifiedName~LogsPanelTests"` — `10`/`30`/`60` min and source filters, Copy selected vs Copy all visible, clipboard null/failure feedback, empty/loading/missing-evidence/truncated/error states, stale out-of-order response rejection, keyboard focus/accessibility names.
- `ST-05`: `LogsAcceptanceTests`, `LogsEndToEndTests`, and `LogsScreenshotTests` using an isolated temporary notebook and synthetic fixtures (`LogsFixtures.cs`):
  - Capture genuine headless Avalonia `1920x1080` PNG screenshots in `docs/images/job79/` (e.g., `logs-overview-1920x1080.png` showing Engine, Worker, and Lead entries with observed command + exit code, range/source controls, and Copy button; plus `logs-selected-copy-1920x1080.png` or `logs-filtered-1920x1080.png`), verify PNG header, exact `1920x1080` dimensions, non-zero content, and record SHA-256 hashes and inspection notes in `native/porting/jobs/79-independent-review.md`.
- `ST-06`: Full `dotnet build native/Planwharf.Engine`, `dotnet build native/Planwharf.Native`, `dotnet test native/Planwharf.Engine.Tests`, `dotnet test native/Planwharf.Native.Tests`, `node scripts/engineering/ci.cjs`, plus `LiteralStringTests`/`StringsTests`/`LocalizationTests`, saving results in `native/porting/jobs/79-validation.md` and `engineering-logs/job79/`.

### Commands executed while preparing this sheet (`ST-01`)

- `python3 .agents/check-updates.py` (exit 0; upstream ECC and Matt updates reported; no local differences; nothing installed).
- `git status -sb`, `git branch -a`, `git worktree list`, `git rev-parse HEAD origin/main`, `git log --oneline -n 5 HEAD`, `git log --oneline -n 5 origin/main` (clean single worktree; `HEAD` `35d3a32`; `origin/main` `9d7651a`; no `feat/logs-view` branch).
- Inspected `Diary.cs`, `Runner.cs`, `Activity.cs`, `ActivityEvents.cs`, `ActivityEvidence.cs`, `ActivitySessions.cs`, `CheckOutcomes.cs`, `Attempts.cs`, `Invocations.cs`, `Execution.cs`, `Orchestrator.cs`, `Orchestrator.Ask.cs`, `Orchestrator.Work.cs`, `OrchestratorState.cs`, `Strings.cs`, `EngineRoutes.cs`, `CSharpEngineConnection.cs`, `IEngineConnection.cs`, `PlanwharfApi.cs`, `PanelViews.cs`, `MainWindow.cs`, `Look.cs`, `Program.cs`, `ChatSectionScreenshotTests.cs`, `LookSectionTests.cs`, `StringsTests.cs`, `LiteralStringTests.cs`.
- No application build or test suite was executed for this documentation-only slice.

## Files you may change

For this slice (`ST-01`), only `native/porting/jobs/79-logs-view.md`. Subsequent slices (`ST-02` through `ST-06`) may modify only the files assigned in the **Port** table above.

## Hand over

This sheet is ready for `ST-02` (pure engine contract & redaction), followed by parallel `ST-03` (acquisition & `GET /api/logs`) and `ST-04` (native Logs panel & Copy), then `ST-05` (independent acceptance tests & 1920x1080 screenshots) and `ST-06` (integration, `Strings.cs`, registers, and validation). Commit only `native/porting/jobs/79-logs-view.md` on `planwharf/realizzare-il-job-79-su-feat-logs-view-d`; no push or merge.
