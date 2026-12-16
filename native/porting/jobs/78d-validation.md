# Job 78d validation record

Status: done and independently verified on Linux.

## Provenance

- Branch: `feat/look-sections-chat`
- Source SHA: `9c0a55531454f6b46d19e566a2570b6b5f9362da`
- `origin/main` at branch creation: `9c0a55531454f6b46d19e566a2570b6b5f9362da`
- Base commit: merge of PR #331, which merged 78c.
- Baseline working tree: clean at the start of this slice.
- Platform observed here: Linux, .NET 10, Avalonia headless tests.
- The independent verifier fixed a decision refresh overlap in `MainWindow.cs`.
  No push or merge was performed.

## Acceptance boundary

78d is accepted only when the welcome, start, work and thread-decision chat
cards use the shared 78a section appearance while retaining their existing
words, controls, actions and state-dependent behavior. The acceptance covers
the proposed, running, stopped, finished and checking work states; direct and
nested thread decisions; optional explanation wrapping; narrow widths; and
light/dark rendering in the independent verification pass.

The before/after screenshot check must use fresh headless renders and observable
layout/word assertions. It must not compare saved PNG bytes across machines.

## Reproducible fixtures

`native/Planwharf.Native.Tests/ChatSectionFixtures.cs` uses `SampleState` and
mutates only in-memory JSON snapshots:

| Fixture | State used for the baseline |
|---|---|
| `Welcome()` | No projects, empty asks/timeline, two enabled synthetic models. |
| `Start()` | `SampleState.Working()` with work/dispatch/results removed; one idle Plan project, a synthetic folder, empty goal and missing-prerequisite shortcut. |
| `Work()` | `SampleState.Finished()` with asks/timeline emptied, a selected synthetic lead, explicit Build/Verify roles, and plain summary: “Built the 7-day forecast page and charts.” |
| `ThreadDecision()` | `Work()` changed to `READY_FOR_APPROVAL` with one open Celsius-default decision and suggestion. |
| `Repository()` | Fake local Git metadata for `weather`/`MT-1`; no real repository or service is contacted. |

`ChatSectionScreenshotTests` creates a 1360×1100 `MainWindow`, calls its public
`Show`/`ShowRepo` APIs, updates layout, asserts visible words, and captures the
rendered frame. The baseline intentionally leaves `Look.SectionCards` enabled:
the current four chat controls are direct `Border`/panel renderers and do not
call `Look.Section`, so `SectionCards=false` is not a faithful old-chat
baseline.

## Commands and observed results

| Command | Result |
|---|---|
| `git branch --show-current` | `feat/look-sections-chat` |
| `git status --short --branch` | Clean: `## feat/look-sections-chat` |
| `git rev-parse HEAD` | `9c0a55531454f6b46d19e566a2570b6b5f9362da` |
| `git merge-base HEAD origin/main` | `9c0a55531454f6b46d19e566a2570b6b5f9362da` |
| `python .agents/check-updates.py` | Not available: `python: command not found`. |
| `python3 .agents/check-updates.py` | Passed read-only check; reported ECC and Matt Pocock upstream updates. No updates installed. |
| `dotnet test native/Planwharf.Native.Tests --filter 'FullyQualifiedName~LookSection|FullyQualifiedName~ChatViews' --no-restore` | Passed: 71/71. This was the pre-change native baseline. |
| `dotnet build native/Planwharf.Native.Tests --no-restore` | Passed: 0 warnings, 0 errors. |
| `dotnet test native/Planwharf.Native.Tests --filter FullyQualifiedName~ChatSectionScreenshotTests --no-restore` | Baseline run passed: 1/1; the current after-capture run is recorded below. |

Windows/macOS CI and independent verification were not run by the builder.

## Baseline images

All four files were captured by the passing focused test before any 78d
production edit. They are 1360×1100, 8-bit RGB PNGs:

| Fixture | Image | SHA-256 |
|---|---|---|
| Welcome | `docs/design/new-look/sections/chat-welcome-before.png` | `5ae07cdb0369d74c7e9e6b07afec5b189aeb13b95083a98759f9018122259670` |
| Start | `docs/design/new-look/sections/chat-start-before.png` | `acadc8af71c5d826a56c9a4e7c1a0c647131ab8adde6dd2783e8fa28f2606bdf` |
| Work | `docs/design/new-look/sections/chat-work-before.png` | `8f24aa42ccd848883788801293266748557cf9683ab92579ed28f1d8d754f29e` |
| Thread decision | `docs/design/new-look/sections/chat-decision-before.png` | `8a949603e87c4a0281fd1376e4222e4968881b3fcda76cbe8731677f1be93944` |

The baseline files were regenerated in an isolated worktree at the recorded
source SHA after the original capture test had overwritten the untracked files
during builder checks. They use the pre-78d chat renderers. The synthetic
folder text differs between baseline (`/home/sample/weather`) and after
(`Path.GetTempPath()` plus `sample-weather`); this is fixture text, not a chat
behavior change. All four before/after pairs were visually inspected.

## Builder implementation evidence

| Command | Result |
|---|---|
| `dotnet test native/Planwharf.Native.Tests --filter 'FullyQualifiedName~ChatSectionScreenshotTests|FullyQualifiedName~ChatOnboardingSectionTests|FullyQualifiedName~ChatWorkSectionTests|FullyQualifiedName~LookSection|FullyQualifiedName~ChatViews|FullyQualifiedName~Decisions' --no-restore` | Passed: 140/140. |
| `dotnet test native/Planwharf.Native.Tests --filter FullyQualifiedName~ChatSectionScreenshotTests --no-restore` | Passed: 1/1; fresh after captures written without replacing before files. |
| `dotnet test native/Planwharf.Native.Tests --no-restore` | Passed: 721/721. |
| `dotnet build native/Planwharf.Native --no-restore` | Passed: 0 warnings, 0 errors. |

### After image hashes

| Fixture | Image | SHA-256 |
|---|---|---|
| Welcome | `docs/design/new-look/sections/chat-welcome-after.png` | `399616d98571aaa781cfd405c4cf9ccda490f46726b05fef6b3cc360c91ed4cd` |
| Start | `docs/design/new-look/sections/chat-start-after.png` | `748348c1d370f03b1dfcab40a1dde46188b88a7a663ed208ccf8f561c158f0ee` |
| Work | `docs/design/new-look/sections/chat-work-after.png` | `98afe2bbaf451cf0ec096466361c6ee085d8ba004483d5406389f7f3511a79f5` |
| Thread decision | `docs/design/new-look/sections/chat-decision-after.png` | `9cbe9efb31c45459b348908168b8dba3e516f2518904a956e6b532c3a775c501` |

These are hashes from the verifier's full-suite run, which rendered fresh after
images. The screenshot footer contains the current time, so later runs can
change the hashes without a layout change. Tests assert words and geometry, not
PNG byte equality.

## Independent verification

The verifier inspected every before/after pair at 1360×1100. Welcome, start,
finished work and nested decision retain their visible words and controls; the
after images show the same card edge, tile, padding and gap. The tests also
exercise proposed, running, stopped, finished and checking work; direct and
nested decisions; optional explanation wrapping; 380/460/760-pixel narrow
layouts; and light and dark palettes. The decision tests cover Yes, No, custom
answer, delegation, busy controls, failed saves, blank answers and refresh.

The verifier added a regression test for a decision saved during an older
snapshot read. It failed before the fix: the older read could leave the saved
decision visible. The test now passes with both a stale successful read and a
failed older read. Decision saves queue one fresh read after the older one.

| Command | Observed result |
|---|---|
| `python3 .agents/check-updates.py` | Passed read-only check; upstream ECC and Matt Pocock changes available; no updates installed. |
| `dotnet test native/Planwharf.Native.Tests --filter 'FullyQualifiedName~ChatSectionScreenshotTests\|FullyQualifiedName~ChatOnboardingSectionTests\|FullyQualifiedName~ChatWorkSectionTests\|FullyQualifiedName~LookSection\|FullyQualifiedName~ChatViews\|FullyQualifiedName~Decisions' --no-restore` | Passed: 140/140 before the verifier's new test. |
| `dotnet test native/Planwharf.Native.Tests --filter FullyQualifiedName~Answer_saved_during_an_older_snapshot_read_still_removes_the_decision --no-restore` | Failed before the fix: 1/1; passed after the fix and recovery case: 2/2. |
| `dotnet test native/Planwharf.Native.Tests --filter FullyQualifiedName~ChatWorkSectionTests --no-restore` | Passed: 32/32 after the fix. |
| `dotnet test native/Planwharf.Native.Tests --no-restore` | Passed: 723/723, 0 skipped; refreshed the four after captures. |
| `dotnet build native/Planwharf.Native --no-restore` | Passed: 0 warnings, 0 errors. |
| `sha256sum docs/design/new-look/sections/chat-{welcome,start,work,decision}-{before,after}.png` | Produced the eight hashes recorded above. |

Windows/macOS CI, owner manual checks, push, pull request and merge were not
run here. At verification, `origin/main` had advanced to `4684cd7`; this branch
remained based on `9c0a555` and was not rebased.
