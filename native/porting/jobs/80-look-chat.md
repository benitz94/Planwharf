# Job 80 (new look, section 2): Chat mode — you talk only with the lead

**Goal.** Implement section 2 of [the new look](../../docs/design/new-look/NEW-LOOK.md) using [prototype.html](../../docs/design/new-look/prototype.html) as the visual and wording reference: the owner talks only with the lead, recorded crew activity appears compactly and collapsibly between lead messages, decisions appear inline in orange boxes, a goal sheet sits on the right, and a top switch moves between Talk and Factory.

Because the full section spans four independently reviewable areas, job 80 is split into four parts (**80a**–**80d**). **Job 81** retains the full assembly-line redesign of the Factory view.

---

## Part boundaries (80a–80d and job 81)

| Part | Scope | Deferred / excluded |
|---|---|---|
| **80a** | Composer watermark (`"Write to the lead…"` / `"Scrivi al lead…"`); recorded crew activity projection (`ChatViews.Thread`) and compact indented collapsible crew groups in `MainWindow.Chat.cs`, with accurate historical speaker names, `Look.ProviderColour`, localized singular/plural counts, neutral fallbacks, expansion persistence, and `SampleState` screenshot tests. | Decision controls (**80b**), goal sidebar (**80c**), Talk/Factory view switch and explicit start button (**80d**), assembly-line Factory redesign (**job 81**). |
| **80b** | Orange inline decision boxes in the conversation with buttons for recorded choices, delegation to the lead, and custom answer where supported, backed by existing decision IDs and `AnswerDecisionAsync` (`POST /api/decisions/answer`). | Goal sidebar (**80c**), Talk/Factory navigation (**80d**), Factory redesign (**job 81**). |
| **80c** | Right-hand goal sidebar showing the goal, recorded condition outcomes (`✓`, `✗`, `?` — unknown when evidence is missing), assigned team roles with provider dots, and current progress. Informative only. | Explicit start button ("Put it in the factory") and Talk/Factory switch (**80d**), Factory redesign (**job 81**). |
| **80d** | Top `"Talk · Factory"` / `"Parla · Fabbrica"` view switch (distinct from the existing Talk/Plan execution policy), `"Put it in the factory"` / `"Mettilo in fabbrica"` start action in the goal sheet, and a minimal usable Factory destination backed by `PipelineViews` / actual pipeline state. | Full assembly-line SVG/diagram, risk-chosen review stages, and right-hand grill column (**job 81**). |
| **Job 81** | Full Factory view assembly-line redesign (`Requests → Questions → Specification → Builds ⇄ Tests → reviews → Approve → Pull request / You decide`), job chips, and right-hand grill questions. | — |

---

## Trace: snapshot production into `ChatViews.Thread` and `MainWindow.RenderThread`

Verified against `native/Planwharf.Engine/Execution.cs`, `native/Planwharf.Native/Core/EngineRoutes.cs`, `native/Planwharf.Native/Core/ChatViews.cs`, and `native/Planwharf.Native/MainWindow.Chat.cs`:

1. **Execution records (`Execution.cs`)**:
   - `Event(...)` appends to `Data.Timeline` with `id` (`"EV-..."`), `projectId`, `type`, `summary`, optional `reference`, `createdAt`, and optional `key`.
   - `Launch(...)` (`SUBTASK_STARTED`): sets `reference` to `{ megaTaskId, subTaskId, attemptId, provider, cli }`. **Note:** `SUBTASK_STARTED` does **not** carry `modelId` in `reference`.
   - `Collect(...)` (`SUBTASK_COMPLETED`, `SUBTASK_REASSIGNED`, `SUBTASK_FAILED`): saves the result into `Data.Results` with `assignedModelId`, `provider`, `cli`, `attemptId`, `resultId` (`"R-" + attemptId`), `megaTaskId`, `status`, `summary`, and sets `reference` on the timeline event to `{ megaTaskId, subTaskId, resultId }`.
   - Reassignment (`Reassign(...)`) updates `subTask["assignedModelId"]`, `proposedProvider`, and `proposedCli` in place on `Data.SubTasks`, while historical records in `Data.Results` retain the `assignedModelId` and `provider` that actually ran.

2. **Snapshot delivery (`EngineRoutes.BuildOrderedSnapshot`)**:
   - `snapshot["execution"]` is a deep clone of `Orchestrator.Store["execution"]`, so `execution.timeline`, `execution.results`, `execution.subTasks`, `execution.megaTasks`, and `execution.decisions` all reach the native snapshot.
   - `snapshot["models"]` contains model objects (`id`, `label`, `providerId`, `provider`).
   - `snapshot["projects"][]` contains per-project rows, including `dispatch` (`attemptId`, `subTaskId`, `modelId`, `provider`, `label`, `alive`, `startedAt`), `megaTask`, `subTasks`, and `results` (`PlainResultSummary` — plain summaries only; full `assignedModelId`/`provider`/`resultId` live in `snapshot["execution"]["results"]`).

3. **Thread projection and rendering (`ChatViews.Thread` → `MainWindow.RenderThread`)**:
   - `ChatViews.Thread(snapshot, projectId, modelLabel)` merges `snapshot["asks"]` (`AskItem`) and the last 60 `Shown` events from `snapshot["execution"]["timeline"]` for `projectId`, sorted by `At`.
   - `MainWindow.RenderThread(ProjectView view)` computes a `threadSig` string, places `WelcomeCard`/`StartCard` when no `AskItem` exists, interleaves `WorkCard` for `COMPLETE` work at `finishedAt`, renders each `ThreadItem`, and appends active `WorkCard`, `PrerequisitesCard`, `AlertsCard`, and `Pending` live lead reply/thinking fold.

---

## Part 80a — Exact projection contract (`ChatViews.cs`)

### Public types in `Planwharf.Native.Core`

```csharp
public sealed record CrewActivityEntry(
    DateTimeOffset At,
    string EventId,
    string EventType,
    string Kind,
    string Speaker,
    string Provider,
    string Text,
    int Count = 1);

public sealed record CrewGroupItem(
    DateTimeOffset At,
    string GroupKey,
    IReadOnlyList<CrewActivityEntry> Entries) : ThreadItem(At);
```

- Existing `ThreadItem`, `AskItem`, `EventItem`, `LocalCommand`, `CommandKind`, and `ChatViews.Event(type, summary)` signatures and behaviors remain unchanged outside this feature.
- `snapshot` is never mutated.

### Event eligibility and 60-event window

1. Filter `snapshot["execution"]?["timeline"]` to entries where `S(e["projectId"]) == projectId` and `Shown.IsMatch(S(e["type"]))`, then apply `.TakeLast(60)` (preserving existing event limit).
2. **Eligible for `CrewGroupItem`** (crew step activity):
   - `SUBTASK_STARTED`
   - `SUBTASK_COMPLETED`
   - `SUBTASK_FAILED`
   - `SUBTASK_BLOCKED`
   - `SUBTASK_REASSIGNED`
3. **Not eligible (kept as top-level `EventItem`)**:
   - All other `Shown` types (`QUOTA_STOPPED`, `LEAD_SWITCHED`, `PLAN_REVISION`, `MEGATASK_*`, `CHECKPOINT*`, `GOAL*`, `AUTONOMY`, and any future/unsupported `Shown` type).
   - Operational notices must remain notices and must never be turned into crew quotations or dialogue.

### Historical speaker and provider resolution

Never infer a historical speaker from `subTask["assignedModelId"]`, never infer from current lead selection (`snapshot["orchestratorId"]`), never parse identities from prose `summary` text, and never invent Lead-to-worker dialogue.

For each eligible `SUBTASK_*` event `e`:

1. **Scope check for linked records**:
   - Collect `projectMegaIds`: IDs of `snapshot["execution"]?["megaTasks"]` where `S(m["projectId"]) == projectId`.
   - When resolving a record in `execution["results"]`:
     - If `reference["megaTaskId"]` is non-empty, `result["megaTaskId"]` must equal it (when `result["megaTaskId"]` is non-empty).
     - If `projectMegaIds` is non-empty and `result["megaTaskId"]` is non-empty, `result["megaTaskId"]` must be in `projectMegaIds` (prevents cross-project links).
     - If `result["projectId"]` is present and non-empty, it must equal `projectId`.
2. **Result-linked resolution** (`reference["resultId"]` non-empty):
   - Find `result` in `snapshot["execution"]?["results"]` matching `S(r["resultId"]) == S(e["reference"]?["resultId"])` and passing the scope check.
   - `modelId = S(result?["assignedModelId"])`
   - `provider = S(result?["provider"])` (if empty and `modelId` is non-empty, look up `modelId` in `snapshot["models"]` and read `providerId` then `provider`).
3. **Attempt-linked resolution** (when `resultId` is absent or unresolved, and `reference["attemptId"]` is non-empty):
   - First check `snapshot["execution"]?["results"]` (passing the scope check) where `S(r["attemptId"]) == S(e["reference"]?["attemptId"])`.
   - Otherwise check `dispatch` on the matching project row in `snapshot["projects"]` (where `S(p["id"]) == projectId`) for `S(d["attemptId"]) == S(e["reference"]?["attemptId"])` -> read `modelId` and `provider` (and `label` if `modelLabel(modelId)` is empty).
   - Otherwise read `provider = S(e["reference"]?["provider"])`.
4. **Speaker and neutral fallbacks**:
   - Resolve `speaker`:
     1. `modelLabel(modelId)` if `modelId` is non-empty and `modelLabel(modelId)` is non-empty;
     2. `modelId` if non-empty;
     3. `dispatchLabel` (only from a matching `attemptId` dispatch entry) if non-empty;
     4. Provider display name if `provider` is a known provider (`codex`/`openai`/`chatgpt` → `"ChatGPT"`, `claude`/`anthropic`/`claude code` → `"Claude"`, `antigravity`/`gemini`/`google` → `"Gemini"`, `grok`/`xai` → `"Grok"`, or matching `label` in `snapshot["providers"]`) if non-empty;
     5. Neutral fallback: `Strings.T("Crew member")`.
   - Resolve `Provider`: normalized non-empty provider string if known/authoritative, else `""` (renderer must use neutral muted styling when `Provider` is empty or unrecognized).
   - Resolve `(Kind, Text)` using `ChatViews.Event(S(e["type"]), S(e["summary"]))` (faithful recorded summary; skip entry if `Text.Length == 0`).

### Timestamps, tie ordering, grouping boundaries, and `GroupKey`

1. **Timestamps & tie ordering**:
   - Parse `At` with `T(S(e["createdAt"]))` (`DateTimeOffset.MinValue` when missing or invalid).
   - Preserve `AskItem` order and `timeline` order. When sorting merged items by `At`, `OrderBy(item => item.At)` is stable: `AskItem`s appear before `timeline` items at equal `At`, and `timeline` items preserve their recorded sequence at equal `At`.
2. **Contiguous grouping & boundaries**:
   - Group only **contiguous** eligible `CrewActivityEntry` items (in chronological timeline order) into a `CrewGroupItem`.
   - Break the current group whenever any of the following occurs:
     - An `AskItem` (user/lead message) sits at or between entries (i.e. `ask.At` falls strictly between `prev.At` and `next.At`, or at a boundary).
     - A non-eligible `EventItem` appears in the timeline sequence.
     - A finished-work boundary (`finishedAt`): if the project's `megaTask` (from `row["megaTask"]` or `execution["megaTasks"]`) has `status == "COMPLETE"` and a valid `completedAt`, do not merge an entry with `At <= completedAt` and an entry with `At > completedAt` into the same group.
3. **Duplicate consecutive summaries within a group**:
   - If the new `CrewActivityEntry` has the exact same `(Kind, Speaker, Provider, Text)` as the last entry in the open group, collapse them into the last entry by incrementing `Count` and updating `At = entry.At` (mirroring `EventItem` collapsing).
4. **Group timestamp & stable `GroupKey`**:
   - `CrewGroupItem.At` = `Entries[0].At` (start of the contiguous group).
   - `CrewGroupItem.GroupKey` = anchored on the first entry in the group so appended activity does not change the key:
     - When `Entries[0].EventId` is non-empty: `$"crew:{projectId}:{Entries[0].EventId}"`.
     - When `Entries[0].EventId` is empty: `$"crew:{projectId}:{Entries[0].At.ToUnixTimeMilliseconds()}:{Entries[0].EventType}:{firstEntryTimelineIndex}"`.

---

## Part 80a — Renderer & UI contract (`MainWindow.Chat.cs`, `MainWindow.cs`, `Strings.cs`)

### 1. Composer watermark

- Initial `input.Watermark` in `MainWindow.cs` and replacement `input.Watermark` in `MainWindow.Chat.cs` (`RenderFooter`) must both use `Strings.T("Write to the lead\u2026")` regardless of `TeamViews.GoalStarted(row)` or work state.

### 2. Collapsible crew activity groups

- **State & persistence**:
  - Store expansion state in `MainWindow` as `readonly Dictionary<string, bool> crewGroupExpanded = new(StringComparer.Ordinal);` keyed by `CrewGroupItem.GroupKey` (which is already scoped by `projectId`).
  - Default state when not yet toggled by the user: collapsed (`false`).
  - Because `GroupKey` is project-scoped and anchored on the group's first entry, expansion state persists across `RenderThread` refreshes, newly appended activity in the same group, and switching away from and back to a project.
- **Layout & styling** (matching `prototype.html` `.crew` / `.hd` / `.c`):
  - Indented on the left (`Margin = new Thickness(40, 0, 0, 0)` or responsive equivalent that remains usable on narrow windows) with a left border (`BorderBrush = Palette.Line`, `BorderThickness = new Thickness(2, 0, 0, 0)`, `Padding = new Thickness(12, 2, 0, 2)`).
  - One-line collapsible header:
    - Count text: `Strings.Format(group.Entries.Count == 1 ? "{0} exchange in the crew" : "{0} exchanges in the crew", group.Entries.Count)`.
    - Toggle button: `Strings.T(expanded ? "close" : "open")` + `" " + (expanded ? "▴" : "▾")` (or accessible button containing both).
  - Expanded entries (`.c`):
    - Compact rows with a small speaker indicator dot/badge using `Look.ProviderColour(entry.Provider)` when `entry.Provider.Length > 0`, or neutral `Palette.Muted` when `entry.Provider.Length == 0` or unknown.
    - Speaker label (`entry.Speaker`), faithful summary (`entry.Text` + `(×{entry.Count})` when `entry.Count > 1`), and optional timestamp.
- **Accessibility & interaction**:
  - The toggle control must be a keyboard-operable `Button` (`Focusable = true`).
  - Set `AutomationProperties.Name` to include the header count and current state (e.g., `$"{headerText}, {(expanded ? Strings.T("expanded") : Strings.T("collapsed"))}"`).
  - Toggling updates `crewGroupExpanded[group.GroupKey]`, shows/hides the entries container (or re-renders cleanly), updates `AutomationProperties.Name` and button text, and preserves focus on the toggle button without scrolling the thread unexpectedly (`atBottom` auto-scroll must not fire on a local toggle).
- **Render signature (`threadSig`)**:
  - `threadSig` in `MainWindow.Chat.cs` must include for each `CrewGroupItem`: `GroupKey`, `Entries.Count`, and for each entry its `At.ToUnixTimeMilliseconds()`, `Speaker`, `Provider`, `Kind`, `Text` (not just length, so equal-length text changes re-render), `Count`, plus `Strings.CurrentLanguage` (so language switches re-render).
- **Preserved behavior**:
  - Lead Markdown (`RichBlocks`), Copy / Use again buttons, pending replies, streaming thinking notes, draft text, `StartCard` / `WelcomeCard`, `WorkCard` placement at `finishedAt`, decisions, approvals, stop/resume, repository actions, and the current Talk/Plan policy remain intact.

### 3. Required `Strings.cs` English and Italian keys (80a)

| English key | Italian translation |
|---|---|
| `"Write to the lead\u2026"` | `"Scrivi al lead\u2026"` |
| `"{0} exchange in the crew"` | `"{0} scambio nella squadra"` |
| `"{0} exchanges in the crew"` | `"{0} scambi nella squadra"` |
| `"open"` | `"apri"` |
| `"close"` | `"chiudi"` |
| `"Crew member"` | `"Membro della squadra"` |
| `"expanded"` | `"espanso"` |
| `"collapsed"` | `"compresso"` |

---

## Acceptance criteria (job 80a)

1. The composer watermark reads `"Write to the lead…"` in English and `"Scrivi al lead…"` in Italian before work starts, during work, and after work finishes.
2. Recorded `SUBTASK_*` timeline events between lead messages or operational notices project into contiguous `CrewGroupItem`s with accurate historical `Speaker` and `Provider` resolved from `execution.results` / `attemptId` (never from current `subTask.assignedModelId` or prose parsing).
3. Missing or unknown attribution renders with `"Crew member"` / `"Membro della squadra"` and neutral colour (no guessed provider).
4. Operational notices (`MEGATASK_*`, `PLAN_REVISION`, `QUOTA_STOPPED`, `AUTONOMY`, `LEAD_SWITCHED`, `CHECKPOINT*`, `GOAL*`) remain top-level `EventItem`s and break crew groups.
5. Groups are compact, indented, collapsible with a keyboard-operable button, localized singular/plural count, and persistent expand/collapse state across refresh, appended activity, and project switching.
6. `80b`–`80d` and `job 81` remain deferred and unimplemented in 80a.

---

## Required test coverage

- **Projection (`ChatViewsTests.cs`)**:
  - Missing `resultId` / missing `attemptId` / absent roster entries → neutral `"Crew member"` and empty `Provider`.
  - Historical speaker preserved after `subTask.assignedModelId` reassignment.
  - `SUBTASK_STARTED` without `modelId` resolves via `attemptId` in `results` or `dispatch`, or falls back to `reference.provider` / neutral.
  - Unknown providers do not fabricate a known provider.
  - Duplicate consecutive summaries collapse `(×N)` without distorting group count.
  - Equal timestamps and invalid timestamps sort deterministically.
  - Multiple projects isolate `resultId`/`megaTaskId` lookups and `GroupKey`s.
  - Group boundaries split on `AskItem`, non-eligible `EventItem`, and `finishedAt`.
- **UI & Screenshots (`SampleState.cs`, `ChatCrewTests.cs`, `ChatCrewScreenshotTests.cs`)**:
  - Composer watermark before and after work (EN/IT).
  - Collapsed and expanded crew groups, singular/plural counts, multiple groups separated by lead messages, provider colours and neutral fallback, keyboard toggling and accessible name/state, expansion persistence across refresh and project switching, appended activity, equal-length content updates, unchanged attribution after reassignment, and preservation of lead messages, pending replies, and `WorkCard` placement.
  - Fresh `SampleState` screenshots at `1920x1080` (expanded & collapsed, EN & IT) and a narrow window check saved only under `docs/images/job80a/`.

---

## Validation commands

```sh
dotnet build native/Planwharf.Native
dotnet test native/Planwharf.Native.Tests --filter "FullyQualifiedName~ChatViewsTests|FullyQualifiedName~ChatCrewTests|FullyQualifiedName~ChatCrewScreenshotTests"
dotnet test native/Planwharf.Native.Tests
dotnet test native/Planwharf.Engine.Tests
git diff --check
```
