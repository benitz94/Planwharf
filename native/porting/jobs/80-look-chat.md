# Job 80 (new look, section 2): Chat mode — you talk only with the lead

**Goal.** Implement section 2 of [the new look](../../../docs/design/new-look/NEW-LOOK.md) using [prototype.html](../../../docs/design/new-look/prototype.html) as the visual and wording reference: the owner talks only with the lead, recorded crew activity appears compactly and collapsibly between lead messages, decisions appear inline in orange boxes, a goal sheet sits on the right, and a top switch moves between Talk and Factory.

Because the full section spans four independently reviewable areas, job 80 is split into four parts (**80a**–**80d**). **Job 82** retains the full assembly-line redesign of the Factory view.

Job 81 was moved up for local models on 20 December 2026; older Factory assembly-line references now refer to job 82.

---

## Part boundaries (80a–80d and job 82)

| Part | Scope | Deferred / excluded |
|---|---|---|
| **80a** | Composer watermark (`"Write to the lead…"` / `"Scrivi al lead…"`); recorded crew activity projection (`ChatViews.Thread`) and compact indented collapsible crew groups in `MainWindow.Chat.cs`, with accurate historical speaker names, `Look.ProviderColour`, localized singular/plural counts, neutral fallbacks, expansion persistence, and `SampleState` screenshot tests. | Decision controls (**80b**), goal sidebar (**80c**), Talk/Factory view switch and explicit start button (**80d**), assembly-line Factory redesign (**job 82**). |
| **80b** | Orange inline decision boxes with recorded choices/options; when none are recorded, Yes/No and optional Accept suggestion; always a custom answer and "Let the lead decide". Reuse existing IDs and both routes: `AnswerDecisionAsync` (`POST /api/decisions/answer`) for recorded choices, fallback answers or trimmed custom answers, and `DelegateDecisionAsync` (`POST /api/decisions/delegate`) for delegation. No prose-derived choices or new IDs/endpoints. | Goal sidebar (**80c**), Talk/Factory navigation (**80d**), Factory redesign (**job 82**). |
| **80c** | Right-hand goal sidebar showing the goal, recorded condition outcomes (`✓`, `✗`, `?` — unknown when evidence is missing), assigned team roles with provider dots, and current progress. Informative only. | Explicit start button ("Put it in the factory") and Talk/Factory switch (**80d**), Factory redesign (**job 82**). |
| **80d** | Top `"Talk · Factory"` / `"Parla · Fabbrica"` view switch (distinct from the existing Talk/Plan execution policy), `"Put it in the factory"` / `"Mettilo in fabbrica"` start action in the goal sheet, and a minimal usable Factory destination backed by `PipelineViews` / actual pipeline state. | Full assembly-line SVG/diagram, risk-chosen review stages, and right-hand grill column (**job 82**). |
| **Job 82** | Full Factory view assembly-line redesign (`Requests → Questions → Specification → Builds ⇄ Tests → reviews → Approve → Pull request / You decide`), job chips, and right-hand grill questions. | — |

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
6. `80b`–`80d` and `job 82` remain deferred and unimplemented in 80a.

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

---

## Trace: where decision choices are actually recorded

Trace sources: `native/Planwharf.Engine/OrchestratorState.cs`, `Execution.cs`, `Orchestrator.Autonomy.cs`, `DecisionsInbox.cs`, `native/Planwharf.Native/Core/EngineRoutes.cs`, and `ProjectView.cs`. **Choices come only from recorded options/choices arrays; fallback Yes/No and suggestion acceptance follow the contract below, never prose parsing.** The typed record has no choices list, but its `Raw` JSON can preserve optional fields.

1. **Execution decisions (`Execution.cs`)**:
   - `ExecutionData.Decisions` wraps the stored `execution["decisions"]` array. Existing rows carry `id`, `projectId`, `megaTaskId`, `text`, `suggestion`, `breaks`, `answer`, and optional `at`, answer attribution/timestamps, and raw `choices`/`options`.
   - `Collect` invokes `CollectDecisions` on worker summaries. In this checkout, `CollectDecisions` recognizes `Needs your decision:` and skips empty/duplicate text, but an unmatched candidate throws `InvalidOperationException("item is not defined")` to preserve the JavaScript parity behavior. It does **not** currently append a decision or extract choices. Do not describe the intended legacy producer as observed native behavior, fix that engine behavior in 80b, or work around it by parsing summaries in the UI.
   - The feature consumes decisions already present in snapshots, including the autonomy producers below and isolated synthetic fixtures. An answered or auto-answered stored row is excluded from the open projection. Optional recorded arrays survive `Raw` cloning; their absence never authorizes prose parsing.
2. **Other recorded decisions (`Orchestrator.Autonomy.cs`)**:
   - `review-loop-<megaTaskId>` and `no-progress-<megaTaskId>` decisions carry `kind` (`"no-progress"`), `breaks: true`, an empty `answer`, and a `suggestion`. They still carry no options array.
3. **Pipeline questions (`pipelineJobs[*]["questions"]`, `OrchestratorState.DecisionsFromStore`)**: each question stores `text`, optional `suggestion`, `breaks`, and `answer`, along with its existing question ID and any optional recorded `choices`/`options`. `DecisionsFromStore` deep-clones the question into `Raw`, projects its existing route ID as `pipeline:<jobId>:<qId>`, and enriches it with `projectId`, `projectName`, `workId`, `workTitle`, `isPipeline`, and `stepStarted`. Unknown fields survive the clone. This is the existing engine ID convention, not permission for the UI to generate IDs.
4. **`DecisionRecord` and the open set (`OrchestratorState.cs`)**:
   - `DecisionRecord` holds only `Id`, `Text`, `ProjectId`, `Suggestion`, `Breaks`, `Answer`, and `Raw` (`JsonObject?`) — **no `Choices` collection.** Optional `options`/`choices` must be read from `Raw`, not a nonexistent typed property.
   - `OpenDecisionsOf(projectId, megaTaskId, execution)` returns only decisions where `projectId` and `megaTaskId` match the project's current mega-task **and `answer` is empty** (already project-scoped; cancelled mega-tasks yield none). `Raw` is a deep clone of the recorded decision JSON.
5. **Two distinct snapshot surfaces (`EngineRoutes.cs`, `ProjectView.cs`)**:
   - `EngineRoutes.BuildOrderedSnapshot` exposes each open decision's cloned `Raw` JSON at `snapshot["projects"][i]["openDecisions"]`, built from `proj.OpenDecisions.Select(d => d.Raw)`. These are execution decisions for that project's current mega-task, including optional raw choices/options when recorded. The snapshot also includes cloned `execution.decisions` and `decisionsInbox`; `GET /api/decisions` exposes the inbox API. `OpenDecisionsOf` does not merge pipeline questions into the per-project collection.
   - `DecisionsFromStore` populates `snapshot["decisionsInbox"]` from execution decisions **and** pipeline questions, separated into open/answered records, with a legacy inbox fallback when both backing collections are empty. `DecisionsInbox.cs` provides the inbox API projection; it is not another choices store. The Decisions side panel keeps this broader cross-project view.
   - `WorkView.OpenDecisions` keeps the compatible `(Id, Text, Suggestion)` tuple projection used by existing callers. It loses raw choices and timestamps, so the thread must read the richer matching project row. Do not silently add inbox-only pipeline questions to the thread in this part.
6. **Existing action semantics (`Orchestrator.Autonomy.cs`, `Execution.cs`)**: answer/delegate handlers route `pipeline:` IDs through the existing pipeline helpers; execution IDs go through the bridge. `AnswerDecision` saves the trimmed value (`accepted` resolves to the recorded suggestion); `DelegateDecision` saves the recorded suggestion or its existing `yes` default with lead attribution. The inline UI invokes these APIs and never writes store JSON or simulates a lead answer itself.

**Choice sources.** Preserve recorded `options`/`choices` and a non-blank `Suggestion`. With usable recorded choices, show those choice buttons; otherwise offer Yes/No and optional Accept suggestion. Display the suggestion whenever present. A `kind` marker is not required, and `kind`, punctuation, and question wording never create options.

---

## Part 80b — Exact projection contract (`ChatViews.cs`)

### Public type in `Planwharf.Native.Core`

```csharp
public sealed record DecisionThreadItem(
    DateTimeOffset At,
    string DecisionId,
    string ProjectId,
    string Text,
    string Suggestion,
    bool Breaks,
    IReadOnlyList<string> Choices) : ThreadItem(At);
```

- `DecisionThreadItem` is the thread's decision item (equivalent to `DecisionItem`; the existing inbox type need not be renamed). `DecisionId` is the stored ID, never a new UI-generated ID.
- A `ChatDecisionItem` with `Id`, `ProjectId`, `Text`, `Suggestion`, `Breaks`, `At`, and `Choices` is an equivalent interface; retaining the existing `DecisionThreadItem`/`DecisionId` names is compatible. A structured helper in `ProjectView.cs` may expose those raw fields and recorded-choice extraction while keeping `WorkView.OpenDecisions` compatible.
- `Choices` contains normalized, explicitly recorded answer values only. It is empty when no usable raw options are recorded. The renderer offers standard Yes/No and optional suggestion acceptance only when `Choices` is empty.
- Existing `ThreadItem`, `AskItem`, `EventItem`, `CrewActivityEntry`, `CrewGroupItem`, `LocalCommand`, and `ChatViews.Event` signatures remain unchanged. `snapshot` is never mutated (every read is a value/deep read).

### Which raw fields feed each field

Read open decisions only from the matching project row: `Rows(snapshot["projects"]).FirstOrDefault(p => S(p["id"]) == projectId)?["openDecisions"]`. `OpenDecisionsOf` filters the current mega-task, project and answered records upstream. Also defensively skip raw rows whose non-empty `projectId` differs, whose `answer` is non-blank, or whose `id` or `text` is blank. An omitted raw `projectId` inherits the selected row's project. Do not fall back to another project's decisions or scan all execution decisions when the selected row has none.

If the selected row's `megaTask.status == "CANCELLED"`, project no inline decisions even if a stale or synthetic `openDecisions` array still contains entries.

| `DecisionThreadItem` field | Source | Fallback |
|---|---|---|
| `DecisionId` | `S(d["id"])` | skip the row if empty |
| `ProjectId` | `projectId` (the requested project) | — |
| `Text` | `S(d["text"])` | skip the row if empty |
| `Suggestion` | `S(d["suggestion"])`, preserving non-blank recorded text | `""` when missing or whitespace-only |
| `Breaks` | `B(d["breaks"])` | `false` |
| `Choices` | see **Recorded choices** below | `[]` (empty) |
| `At` | parsed `d["at"]` | deterministic append-after-thread placement when missing or unparsable; never minimum-time/prepend placement |

### Recorded choices and standard answers

Compute `Choices` from raw recorded data only; **never tokenise, split, or pattern-match `Text`, `Suggestion`, or other prose into options**:

1. Read `d["options"]` before `d["choices"]`. For each `JsonArray`, retain string elements only, trim whitespace, discard empty values, and deduplicate with `StringComparer.OrdinalIgnoreCase`, preserving the first spelling and recorded order. Use the first array with usable strings after normalization. Ignore nulls, numbers, booleans, nested objects and malformed fields rather than stringifying them. Empty or unusable `options` falls back to usable `choices`.
2. When `Choices.Count > 0`, render one button per recorded option and send that exact normalized value through `AnswerDecisionAsync`. Do not add fallback Yes/No or suggestion-acceptance buttons in this case. Recorded choices remain user-authored text, never product translation keys.
3. When `Choices.Count == 0`, offer localized **Yes** and **No**, sending stable wire values `"yes"` and `"no"`. Also offer **Accept suggestion** when `Suggestion` is non-empty, sending `"accepted"`; `Execution.AnswerDecision` resolves that sentinel to `decision["suggestion"]`. Never send the visible label as the answer. A `kind` marker is not required for these fallback actions.
4. Always display `Strings.Format("Suggestion: {0}", decision.Suggestion)` for a non-blank suggestion, even with explicit choices. Never split the suggestion on commas, slashes, newlines or "or". With no choices/suggestion, the box still offers Yes, No, "Let the lead decide", and custom answer + Send. Delegate and custom answer are present in every case.

### Placement, ordering, and crew-group boundaries

- Merge decisions with parseable `at` into the chronological thread before grouping crew events. At equal timestamps, preserve asks first, then recorded timeline order, then recorded open-decision order. Append decisions with missing/unparseable `at` after current thread items in recorded open-decision order. Represent that append placement explicitly or with a stable ordering sentinel; never invent a timestamp from the refresh clock or prepend undated decisions at `DateTimeOffset.MinValue`.
- The existing last-60-events limit applies to timeline events, not open decisions. Every eligible open decision in the selected project row remains actionable even when its timestamp predates that event window.
- A `DecisionThreadItem` is **not** a `CrewEvent`, so in the grouping loop it hits the `item is not CrewEvent` branch, which calls `Flush()` and appends the item. **A decision therefore breaks the current crew group**, exactly as an `AskItem` or operational `EventItem` does. Decisions never merge into a crew group and never collapse with any other item.
- The snapshot is never mutated; the projection only reads.

---

## Part 80b — Renderer, routes & interaction contract (`MainWindow.Chat.cs`, `MainWindow.cs`, `Strings.cs`)

### 1. Routes and reuse (no new IDs, no new routes)

- Recorded choice, fallback suggestion acceptance, fallback Yes/No, and custom answer all go through `api.AnswerDecisionAsync(projectId, decisionId, answer)` (`POST /api/decisions/answer`), using the existing request fields `{ projectId, decisionId, answer }`. Submit the exact normalized recorded option, `"accepted"`, `"yes"`/`"no"`, or trimmed custom text respectively. `Execution.AnswerDecision` owns resolution of `"accepted"` to the stored suggestion.
- **"Let the lead decide"** goes through `api.DelegateDecisionAsync(projectId, decisionId)` (`POST /api/decisions/delegate`) with `{ projectId, decisionId }`. Do not send a fabricated answer to emulate delegation; the engine owns lead attribution and defaults.
- The inline box reuses the **existing `DecisionId`** from the snapshot and the existing two endpoints. It must **not** mint new decision IDs and must **not** add new routes. The answer/delegate logic mirrors the already-hardened `OpenDecisionCard` handlers in `MainWindow.cs` (capture ids locally, re-enable on failure, guard `GetVisualRoot()`), and should share one private helper where practical.

### 2. One decision, one place (de-duplication)

The earlier work-card `DecisionBox(work.OpenDecisions)` placement duplicates the thread decisions. In the **conversation view** a decision must appear exactly once. Required final state:

- Remove duplicate `DecisionBox(work.OpenDecisions)` / `DecisionBox(decisions)` rendering from **both `WorkCard` and `CheckingCard`** in `MainWindow.cs`, including completed/checking work. The inline `DecisionThreadItem` box is the single conversation surface for answering an open decision at its recorded time.
- Preserve `WorkCard` status guidance, next-action explanations, completion/checking summaries, and all non-decision controls; removing the duplicate decision controls must not remove the guidance that work awaits an answer.
- `DecisionCard`/`DecisionBox` (the helper itself) may be kept only if another non-conversation caller needs it; otherwise remove it with its callers. Either way, **no decision renders twice** in the conversation.
- The **Decisions side panel** (`OpenDecisionCard` / `AnsweredDecisionCard`, the cross-project inbox opened from the Decisions tab) is a separate surface and is **unchanged** by 80b. The side panel and the inline box both drive the same ids and routes, so answering in one clears it from the other after refresh.
- Apply the same explicit-choice versus fallback rule throughout the inline conversation. The Decisions side panel retains its existing behavior.

### 3. Renderer (`MainWindow.Chat.cs` `RenderThread` and a new `DecisionThreadCard`)

- Add a switch arm in `RenderThread`'s item loop: `DecisionThreadItem decision => DecisionThreadCard(decision)`.
- `DecisionThreadCard` builds an **orange** inline box using the same palette as the prototype and the existing card: `Look.Section("check", Palette.Warn, Palette.WarnSoft, decision.Text, decision.Suggestion.Length > 0 ? Strings.Format("Suggestion: {0}", decision.Suggestion) : null)`.
  - Set the card's actual outer `BorderBrush = Palette.Warn` and `Background = Palette.WarnSoft`; passing these brushes to `Look.Section` alone only styles the heading. Keep the orange boundary/fill visible in both card and plain section modes, respecting the existing palette and spacing.
  - Heading line: `Strings.T("Lead asks for your decision")` in `Palette.Warn`, semibold. Give the box a localized `AutomationProperties.Name` that identifies the question; retain the shared `Needs your decision` key for existing callers.
  - When `decision.Breaks`, add the recorded "could break something" cue (`Strings.T("Could break something")`, `Palette.Danger`/`DangerSoft`), as `OpenDecisionCard` does.
  - **Choice buttons**: when recorded choices exist, one `Look.Button` per normalized option, in recorded order, posting that exact value. Otherwise render localized Yes/No (`"yes"`/`"no"`) and, for a non-blank suggestion, `Strings.T("Accept suggestion")` posting `"accepted"`. Display `Suggestion: {0}` whenever the suggestion is non-empty, independently of which buttons are offered. Do not translate recorded option text or add fallback buttons beside explicit choices.
  - **"Let the lead decide"** button (`Strings.T("Let the lead decide")`) → delegate route.
  - **Custom answer**: a `TextBox` with watermark `Strings.T("Or write your answer")` and a `Strings.T("Send")` button; Send posts the trimmed text via the answer route, and does nothing when the text is blank.
  - Buttons sit in a `WrapPanel` (choices + "Let the lead decide") so they wrap on narrow windows; the custom row is a `Grid("*,Auto")` so the box shrinks and Send stays visible.

### 4. Interaction rules (per box)

Capture `var pid = decision.ProjectId; var did = decision.DecisionId;` **at build time** and use them in every request (never read the live `projectId` to choose a request target after awaiting). State belongs to the `(projectId, decisionId)` pair, independently of the current control instance.

- **Durable window state.** Keep `pendingDecisions`, `decisionDrafts`, and `decisionErrors` in `MainWindow`, keyed by `(ProjectId, DecisionId)` (a tuple avoids delimiter collisions); one state record per pair is equivalent. Save draft edits as they happen so a refresh or project switch cannot lose unsent input. Error state uses a localized key/status so a language change renders the current language.
- **One request at a time.** Acquire the pair's pending guard synchronously before the first await. If already pending, return for every action, including a different choice, delegate, or Send. Disable **all** controls in the card before calling the API. Distinct decisions remain independently usable. Blank custom input is ignored before acquiring the guard or calling the API, and leaves its draft unchanged.
- **Pending survives re-render.** Every newly rendered card restores controls from the pair's state. A stale snapshot, including one temporarily omitting the decision, cannot clear pending/error/draft state. If the card reappears while pending, all its controls remain disabled; no refresh triggers a request.
- **Failed save or delegation.** Treat HTTP 400/500, transport failure, or a rejected API response as failure; do not swallow a rejected request as success. Clear pending, retain the exact draft, and store the localized retryable error **even when another project is selected or the original card is detached**. When the originating project is visible, invalidate/re-render the current card to show `Strings.T("Could not save your answer. Try again.")` with useful failure detail and re-enable controls. Retrying uses the same routes/IDs and guard; clear the prior error when the new request starts.
- **Success.** Clear the pair's pending/error/draft state only after confirmed save/delegation, set `threadSig = null`, and request a queued read-only refresh (`RefreshAsync(readOnly: true, queueAfterCurrent: true)`). A refresh failure after a confirmed save is not evidence that the save failed; never automatically resend it.
- **Stale refresh after completion.** Protect successful decisions from older/out-of-order `RefreshAsync` snapshots as well as pending ones. Use request-generation ordering or a per-pair completion marker until an authoritative post-save snapshot confirms removal; the specific mechanism is internal. A pre-save response arriving after success must never resurrect the card or its enabled controls, restore cleared drafts/errors, or erase another pair's state. Queueing a refresh alone is insufficient if an older response can still repaint a resolved decision. Failed refreshes retain the completion protection and expose a refresh problem separately from a save failure.
- **Project switch while pending.** Background continuations always update the captured pair's stored state. Direct control writes additionally require attachment (`GetVisualRoot() != null`) and `this.projectId == pid`; a detached card must not prevent the currently rendered replacement from receiving updated state. Project B never inherits project A's pending, draft or error, even if they reuse a decision ID. Switching back while pending restores disabled controls and the draft; switching back after failure restores the error/draft and enables retry. Success in A never clears a draft or card in B.
- **`threadSig`.** Include each decision's project ID, decision ID, timestamp, full text, full suggestion, breaks flag, ordered choice values, pending state and error content/status, plus `Strings.CurrentLanguage`. Equal-length text/error/option changes must invalidate rendering; error length alone is insufficient. Use unambiguous encoding for choice lists. A changed `openDecisions` row invalidates the thread so new and answered cards appear/disappear. Draft storage is authoritative across reconstruction; local typing should not rebuild the card on each keystroke or steal focus.

### 5. Layout and accessibility

- Orange box: `Palette.Warn` border / `Palette.WarnSoft` fill, inline in the thread, matching the role of `prototype.html`'s `.dec` styling. Use the native theme brushes (`#f5a623` / `#2e2312` in the current dark palette), not hard-coded prototype hex values. Breaks and errors also have readable text cues.
- Every button is a keyboard-operable `Look.Button` (`Focusable = true`). Set `AutomationProperties.Name` on each: each choice button = its visible label; "Let the lead decide"; the text box and Send = `Strings.T("Or write your answer")` / `Strings.T("Send")`.
- Narrow window: choice + delegate buttons wrap (`WrapPanel`); the custom-answer `Grid` keeps Send visible while the text box shrinks. No horizontal clipping at the 900 px narrow width used by 80a screenshots.
- The text box is keyboard-focusable with a programmatic name independent of its watermark. Tab order follows the visible actions then the custom field/Send; buttons activate by keyboard, with a visible focus indication. Restore focus sensibly after a retryable failure without unexpected thread scrolling. Long choice/suggestion/error text wraps within bounds. Accessibility checks inspect the actual automation names, enabled states and focusability in EN and IT.

### 6. Required `Strings.cs` English and Italian keys (80b)

Required keys (register in `Keys` and the `Italian` map if missing; preserve existing registrations):

| English key | Italian translation | Status |
|---|---|---|
| `"Accept suggestion"` | `"Accetta suggerimento"` | fallback acceptance label; sends `accepted` |
| `"Lead asks for your decision"` | `"Il lead chiede una tua decisione"` | inline lead context |
| `"Could not save your answer. Try again."` | `"Non è stato possibile salvare la risposta. Riprova."` | 80b inline error |

Shared product strings must also resolve in both languages; reuse existing keys rather than creating variants:

| English key | Italian translation | Status |
|---|---|---|
| `"Needs your decision"` | `"Serve una tua decisione"` | shared |
| `"Let the lead decide"` | `"Lascia decidere al lead"` | shared |
| `"Or write your answer"` | `"Oppure scrivi la tua risposta"` | shared |
| `"Send"` | `"Invia"` | shared |
| `"Suggestion: {0}"` | `"Suggerimento: {0}"` | shared |
| `"Could break something"` | `"Potrebbe rompere qualcosa"` | shared |
| `"Yes"` | `"Sì"` | stable wire value `yes` |
| `"No"` | `"No"` | stable wire value `no` |

(Final Italian wording may be tuned to match sibling strings; the keys and their presence in both maps are the contract.)

---

## Acceptance criteria (job 80b)

1. Each open decision for the current project appears **once**, inline in chronological conversation order inside an **orange** (`Palette.Warn`/`WarnSoft`) box; undated/unparseable decisions append after current thread items. `Breaks` adds a `Palette.Danger` warning badge. The work-card duplicate is gone and status guidance remains.
2. Choice buttons come only from raw `options` then `choices`, trimmed and case-insensitively deduplicated preserving order. Explicit choices send their exact normalized values and exclude fallback buttons. Without explicit choices, Yes/No send `"yes"`/`"no"` and optional Accept suggestion sends `"accepted"`. A non-empty suggestion is always displayed. No choices are parsed from prose or inferred from `kind`.
3. Every box offers **"Let the lead decide"** (delegate route) and a **custom answer** field with Send (answer route), using the existing decision ids and the two existing routes — no new ids or routes.
4. A duplicate press while a request is in flight sends nothing (exactly one request). A failed save shows a localized inline error, keeps the typed text, and re-enables the controls for retry.
5. A stale refresh while pending does not re-enable controls, erase local state or resend; a response arriving after success cannot resurrect a resolved decision. Project switching isolates requests and `(ProjectId, DecisionId)` state; returning restores pending controls or the retryable error/draft, including a failure received while away.
6. Decisions from other projects never appear; answered decisions disappear after refresh; the snapshot is never mutated.
7. English and Italian render correctly; buttons are keyboard-operable with `AutomationProperties.Name` values; the box stays usable at the narrow width.
8. `80c`, `80d`, and `job 82` remain deferred and unimplemented in 80b.

---

## Required test coverage (80b)

- **Projection (`ChatViewsTests.cs`)**:
  - Suggestion-only decision → intact `Suggestion`, empty raw `Choices`; UI offers Yes/No plus Accept suggestion, whose wire value is `"accepted"`.
  - Recorded options array (synthetic `options`/`choices`) → normalized non-blank string values, case-insensitively deduplicated preserving first spelling/order; malformed values ignored. Valid `options` takes precedence; empty/invalid `options` falls back to usable `choices`.
  - Recorded options and suggestion coexist in projection; the suggestion remains visible but acceptance/Yes/No are fallback-only actions. An embedded comma/slash/newline or "or" in a suggestion is never parsed into options.
  - `kind` values `yes-no`, `boolean`, `no-progress`, or absent do not invent raw `Choices`; standard Yes/No are fallback renderer actions.
  - No recorded choices → `Choices` empty; whitespace-only suggestion becomes empty.
  - Choices are never inferred from text (a decision whose text contains "yes", "no", "?", or option-like prose, with no recorded suggestion/options → empty `Choices`).
  - Project isolation: project B's decision never appears in A, even if a malformed A row contains B's `projectId`; a missing raw project ID inherits A. No selected project row means no thread decisions. Inbox-only pipeline decisions stay in the side panel.
  - Answered raw rows are skipped defensively, including those accidentally present in `openDecisions`.
  - A selected project with `megaTask.status == "CANCELLED"` has no inline decisions even when its stale `openDecisions` array is populated.
  - Ordering against `AskItem`s and crew groups; a decision breaks the surrounding crew group. Equal timestamps preserve asks, timeline order, then recorded open-decision order.
  - Missing/invalid `at` → deterministic placement after all current thread items, in recorded decision order; empty/whitespace `id` or `text` rows skipped; missing/malformed decision collections are safe.
  - Snapshot unchanged after projection (deep-equal before/after).
- **UI (`ChatDecisionTests.cs`; headless Avalonia + fake API/engine, following `ChatCrewTests.cs`, `DecisionsSectionTests.cs`, `DecisionsSectionEdgeTests.cs`)**:
  - Assert the actual decision card border/fill against `Palette.Warn`/`Palette.WarnSoft`, including plain section mode; the breaks cue does not replace the orange card with a red card.
  - Explicit choices render one button per normalized recorded value, without fallback Yes/No or Accept suggestion, while retaining visible suggestion text. With no choices, Yes/No appear and Accept suggestion appears only with a non-empty suggestion. Delegate + custom answer remain available in all cases. Text mentioning unrecorded alternatives creates no buttons.
  - Assert exact route, original project/decision ID, answer value and request count for each recorded option, fallback suggestion acceptance (`"accepted"`), Yes/No (`"yes"`/`"no"`), delegate and custom Send. Assert engine resolution of `"accepted"` to the stored suggestion using isolated state. Custom input `"  Keep both  "` sends `"Keep both"`; empty/whitespace-only input sends zero requests.
  - Hold a fake API request unresolved; press the same action and competing actions repeatedly. Exactly one request is sent, all controls for that pair stay disabled, and another decision remains usable.
  - Fail answer and delegate separately with HTTP 400 and 500, and exercise transport rejection → localized inline error, exact draft preserved, controls re-enabled; explicit retry sends one new request and success removes the answered decision after refresh.
  - Force a thread reconstruction with an older snapshot while pending, including temporarily omitted/reappearing cards; controls stay disabled and drafts survive. Refresh alone sends zero answer/delegate requests.
  - Release a pre-save slow `GET /api/orchestrator` after successful answer/delegation and after a newer refresh: no resolved card resurrection, enabled stale controls, or restored cleared draft/error. Also keep a pending/error draft intact when another stale snapshot arrives. This requires controlled response ordering, not a delay-only assertion.
  - Switch A → B → A before completion; restore A's disabled controls/draft. Complete or fail A while B is selected, then return: B remains untouched; A shows saved removal or retryable error/draft respectively. Repeat using the same decision ID in both projects.
  - Detach the original card through refresh before completion; the current card receives the final state. A read refresh failing after successful save does not automatically resubmit an answer.
  - EN/IT visible labels and `AutomationProperties.Name` on every input/action; assert keyboard focusability and enabled states. Long options, suggestions, custom text and error text fit at narrow width.
  - Equal-length text/option/error changes and language changes re-render. Typing does not lose focus or scroll the thread unexpectedly.
  - Update `ChatWorkSectionTests.cs`, `ClearerScreensTests.cs`, and `ChatSectionScreenshotTests.cs` to assert one inline occurrence in active, complete and checking work, no nested WorkCard/CheckingCard duplicate, and unchanged Decisions side-panel behavior. Preserve 78d summary/checking behavior and 80a crew grouping.
- **Strings (`StringsTests.cs`, `LocalizationTests.cs`, `LiteralStringTests.cs`)**: required keys resolve in EN/IT without duplicate registrations, placeholders remain compatible, and `yes`/`no`/`accepted` wire values stay stable regardless of visible language. Product translations never rewrite stored decision/option text.
- **Screenshots (`SampleState.cs`, `ChatDecisionScreenshotTests.cs`)**:
  - `SampleState.DecisionThread()` adds synthetic lead messages, recorded crew events and open decisions: one with multiple explicit options/choices plus suggestion and `breaks: true`, one suggestion-only decision, and one without recorded choices/suggestion. Use the real `openDecisions` snapshot shape and fixed timestamps/IDs. Leave existing `Finished`, `Working`, and `CrewConversation` behavior intact; never load a personal notebook or dispatch real providers.
  - Fresh PNGs of the conversation with orange inline decision boxes at `1920x1080` and `900x1080`, in EN and IT, plus one capture of the inline error state after a failed save (`decisions-en-1920.png`, `decisions-en-900.png`, `decisions-it-1920.png`, `decisions-it-900.png`, `decisions-en-1920-error.png`). Saved **only** under `docs/images/job80b/`.
  - Gate screenshot overwrites behind `PLANWHARF_CAPTURE_JOB80B=1`, following `ChatCrewScreenshotTests`; normal test runs should verify layout/bounds without replacing earlier evidence. Run the capture test with that variable set only for `ChatDecisionScreenshotTests`. Visually inspect each newly captured PNG for orange border/fill, readable text, wrapped buttons, visible custom Send, and preserved retry draft/error. Record any scroll position used to expose all cards; a PNG of a clipped card is not sufficient coverage.
  - Run the screenshot tests without the capture variable first, capture the five PNGs, then run normally again and compare image hashes: normal execution must leave the captures unchanged. Use `Path.Combine` for generated paths and save/restore `Strings.CurrentLanguage` in each language-changing test.
  - Assert actual rendered/captured width and height, including 900×1080, rather than relying on a requested `Width = 900` that a window minimum may override. Include viewport bounds assertions for complete question headings and controls; visibility flags alone do not prove a scrolled card is inside the captured viewport.

### Concrete answer cases for implementation tests

| Recorded fields (all other metadata fixed) | Expected answers offered by the card | Additional assertion |
|---|---|---|
| `options: [" Italian ", "Numeric", "italian", null, 7]`, `suggestion: "Keep both"` | `Italian`, `Numeric` | Case-insensitive dedup retains `Italian`; suggestion remains visible; no fallback buttons. |
| `options: []`, `choices: ["Compact", "Detailed"]` | `Compact`, `Detailed` | Empty preferred array does not discard the recorded fallback; no fallback Yes/No. |
| `suggestion: "Keep both, or ask later"` | Accept suggestion plus Yes, No | Wire values are `accepted`, `yes`, `no`; engine resolves `accepted` to the complete suggestion. |
| `text: "Italian or numeric? yes/no?"`, no arrays/suggestion | Yes, No | No Italian/Numeric buttons are inferred; custom/delegate remain available. |
| `options: ["yes", "YES", "no"]`, `suggestion: "yes"` | One recorded-choice control per value `yes`, `no` | No fallback acceptance/standard controls; recorded casing/order of first occurrence survives. |
| `answer: "already saved"` | No inline card | Defensive answered filtering applies even to malformed open snapshots. |

Tests must use isolated state and meaningful assertions on observable controls/requests, not permanently passing checks or snapshots accepted without inspection. Build expected filesystem paths with `Path.Combine` and existing helpers; support Windows, Linux and macOS without assumptions about separators, casing or line endings.

---

## Validation commands (80b)

```sh
dotnet build native/Planwharf.Native
dotnet test native/Planwharf.Native.Tests --filter "FullyQualifiedName~ChatViewsTests"
dotnet test native/Planwharf.Native.Tests --filter "FullyQualifiedName~ChatDecisionTests|FullyQualifiedName~ChatDecisionScreenshotTests|FullyQualifiedName~ChatCrewTests|FullyQualifiedName~ChatWorkSectionTests|FullyQualifiedName~ClearerScreensTests|FullyQualifiedName~ChatSectionScreenshotTests|FullyQualifiedName~Decisions"
PLANWHARF_CAPTURE_JOB80B=1 dotnet test native/Planwharf.Native.Tests --filter "FullyQualifiedName~ChatDecisionScreenshotTests"
dotnet test native/Planwharf.Native.Tests
dotnet test native/Planwharf.Engine.Tests --filter "FullyQualifiedName~StringsTests"
dotnet test native/Planwharf.Engine.Tests
PLANWHARF_CI_LOGS="$(mktemp -d)" node scripts/engineering/ci.cjs
git diff --check
git status --short
```

The engineering command above uses a fresh Linux/macOS temporary log directory; on Windows set `PLANWHARF_CI_LOGS` to an isolated attempt directory with the shell's equivalent. Keep its raw execution logs as evidence. Run build/tests with isolated notebooks and fake providers; never start personal projects during validation.

Before tests, record workspace status and preserve existing dirty bytes. If tests regenerate PNGs outside `docs/images/job80b/`, restore **only test-caused changes** to their pre-run bytes (committed bytes only when initially clean). Preserve concurrent workers' changes and pre-existing PNG edits. Re-run `git diff --check` and `git status --short` afterward.

Validation receipts belong in [80b-validation.md](80b-validation.md): record only commands actually run, their exit codes, test pass/fail/skip counts, screenshot inspection, and platform limitations. The commands above preserve the implementation validation contract; listing them does not mean they were rerun for Part 3. Part 3 changes documentation and records only; its final engineering CI and whitespace receipts are recorded separately. No push or merge is part of local validation.

## Part 80b — Merged delivery and current captures

Part 1 merged in [PR #410](https://github.com/benitz94/Planwharf/pull/410) (`fd46c46`), delivering inline decision projection, UI, EN/IT strings, and tests. Part 2 merged in [PR #412](https://github.com/benitz94/Planwharf/pull/412) (`f0d2020`), porting `ChatDecisionScreenshotTests.cs` and regenerating the five synthetic captures under `docs/images/job80b/`. [PR #414](https://github.com/benitz94/Planwharf/pull/414) (`9f11dbf`, follow-up commit `25a1170`) subsequently adjusted `ChatDecisionTests.cs` so its keyboard test removes a decision only after it is answered. See the [80b validation record](80b-validation.md) for merged delivery details and Part 3 checks.

The SHA-256 hashes below identify the regenerated PNGs on `origin/main` (`9f11dbf`), read directly from the current files. The preserved branch `planwharf/prepare-job-80-s-specification-from-the-part-2` remains untouched at `8a84fa6`; its older capture hashes are superseded by PR #412. Historical rerun notes remain on that branch and are not current implementation or validation status.

| Capture under `docs/images/job80b/` | Current SHA-256 |
|---|---|
| `decisions-en-1920-error.png` | `885e328d9634ca4865a0c6309180b9b25528b3b03613f1614ac646e86caa1b2a` |
| `decisions-en-1920.png` | `821ca32ef76fe3bf35957b43b3be8fb3326b8dda0513b330e89c45e7aae849f5` |
| `decisions-en-900.png` | `a51f30d208266f470c3365c8450479516fc52b3e840def1a95f113fc7a201fdb` |
| `decisions-it-1920.png` | `4480b5f85b503d519e1926ffa5a7e6a8750dd653bc338cedc2b155276db98659` |
| `decisions-it-900.png` | `03234efa6f70162454e03452d5dec96846dd2bebdaad9d0e5c7b464e4f52d5cb` |

---

## Part 80c — Merged delivery

Part 3 is merged in [PR #425](https://github.com/benitz94/Planwharf/pull/425) (`fa42f37`). It
delivers the read-only right-hand goal sidebar: the goal, condition outcomes, assigned team
roles with provider dots, and current progress. See the [80c validation record](80c-validation.md)
and the four EN/IT captures at 1920×1080 and 900×1080 in
[`docs/images/job80c/`](../../../docs/images/job80c/).
The merged sidebar implementation is distinct from 80c.3, which records screenshots and
validation evidence only.

## Part 80d — Merged parts and part 3 status

- **PR #431** (`382a5cd`, tag `v0.2.388`, merged on `origin/main`) — 80d part 1:
  EN/IT Factory keys including `"Factory navigation: Talk"` and
  `"Factory navigation: Factory"`, project-scoped path containment in
  `PipelineView.cs`, and read-only `FactoryViews`/`FactoryLoader` in
  `FactoryView.cs`.
- **PR #433** (`8be9a54`, tag `v0.2.390`, merged on `origin/main`) — the
  `"Overview"` / `"Riepilogo"` button in `MainWindow` and the goal sidebar,
  which returns to the goal sidebar from any right-side panel.
- **PR #434** (`5e04880`, tag `v0.2.391`, merged on `origin/main`) — 80d part 2:
  the guarded `"Put it in the factory"` / `"Mettilo in fabbrica"` start button
  in the goal sidebar, with the shared start-eligibility and guard logic in
  `MainWindow`, `MainWindow.Chat` and `MainWindow.GoalSidebar`, plus
  `FactoryStartTests.cs`.
- **80d part 3** — implemented on branch
  `planwharf/build-job-80d-part-3-from-refreshed-orig`, pending PR review and
  merge; **no PR number exists yet for part 3**. It delivers the top
  `"Talk · Factory"` / `"Parla · Fabbrica"` view switch (distinct from the
  existing Talk/Plan execution policy), the minimal usable Factory
  destination (`MainWindow.Factory`) backed by `FactoryLoader`/`FactoryViews`
  and `PipelineViews` for the loading, empty, ready and unavailable states
  with stale-load and project-switch guards, and the headless EN/IT
  accessibility and layout tests (`FactoryNavigationTests.cs`).
- **Job 82** — deferred: full assembly-line Factory redesign.

## Current status after 80d

- **80c** — done via PR #425 (`fa42f37`): read-only goal sidebar.
- **80d** — parts 1–2 merged via PR #431 (`382a5cd`) and PR #434 (`5e04880`),
  part 3 on `planwharf/build-job-80d-part-3-from-refreshed-orig` pending PR
  review and merge; the Factory assembly line in section 3 is job 82.
- **Job 82** — next: full assembly-line Factory redesign (risk-chosen review
  stages and the right-hand grill column stay deferred until then).
