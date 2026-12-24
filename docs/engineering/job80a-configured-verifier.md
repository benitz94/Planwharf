# Job 80a configured final verifier (attempt-289)

23 December 2026, Europe/Rome. Worker: `codex:gpt-6-sol`. This is the verdict for `MT-308f896b-8d58-43b5-85e1-f7997ced2bab-ST-04`; earlier gate reports remain historical evidence.

## Verdict

**Verification completed with a qualified result.** On the isolated trial merge `f11f876d2502306efd22ba6ef536fe67b76a6462` of pinned `origin/main` `f8b2280a9435cb0044c8a0672781eb159183b0c1` and local candidate `e157515f23b8b87a62249ce450da966e9d276f36`, the focused 80a suite passed 123/123. The native build passed with zero warnings and errors; the engine suite passed 4,267/4,267; engineering CI passed 466/466; the 80a screenshot hashes passed 8/8; and `git diff --check` passed.

The full native suite in this verifier run returned **exit 1: 853 passed, 2 timed out**. Both timeout tests failed again when run alone on the trial merge and also failed alone on a pristine `f8b2280` clone under the same isolated configuration. They are not 80a regressions, but this attempt is **not a clean full-suite pass**. Attempt-280's earlier 855/855 full native pass remains a separate observed result.

| Failed test on both trial merge and pristine base | Symptom |
| --- | --- |
| `LogsEndToEndTests.Real_CSharpEngineConnection_serves_logs_into_MainWindow` | Headless UI condition timed out after 30 seconds. |
| `CSharpEngineStartDiaryTests.A_program_that_never_answers_does_not_hold_the_first_screen_and_the_diary_names_it` | First snapshot waited about 30 seconds. |

## Independent review

The projection, crew UI and decision coexistence were checked against [the 80a contract](../../native/porting/jobs/80-look-chat.md) and [validation record](../../native/porting/jobs/80a-validation.md). No concrete 80a defect or repository-standard breach was found. All eight [synthetic captures](../images/job80a/attempt-279/) were visually inspected: collapse, expansion, recorded names and colours, neutral fallback, localized crew counts and composer text match the contract. The 900 px test-host override clips top navigation, and some older Italian chrome remains English, as already documented in the design note.

The owner checkout stayed on its original branch and remained free of runtime test changes. Checks ran in standalone clones with independent `.git` directories and isolated home, XDG, notebook, temp and .NET state; temporary folders were confirmed outside every Git repository. The protected 80b ref stayed at `8a84fa6a3c9ecf3c0f62ff3ed5f0a8bac268f8cd`. No push, reset, rebase or merge was performed in the owner checkout.

## Current upstream drift

Remote `main`, fetched only into the disposable baseline clone, was `5e7c410c41e7a5e61b6ff69d85a59db74b13a4d6`: eight commits after the pinned `f8b2280` base. A read-only merge-tree check against `e157515` reports one content conflict in `MainWindow.Chat.cs`, the same draft/thinking plus `TeamRead` resolution documented in [attempt-280](job80a-current-verification.md). `MainWindow.Chat.cs` itself is unchanged between the pinned base and current main, while `MainWindow.cs` and engine routes have changed. The new main was **not integrated or tested** with this candidate. Local `e157515` still descends from `92b72a4`, not from the current main.

## Evidence and remaining checks

Raw command lines, exit codes, logs, TRX files, screenshot manifest checks and the detailed receipt are under the git-ignored `engineering-logs/job80a-current-verification/final-verifier/attempt-289/` and `/tmp/planwharf-verifier-attempt-286/state/attempt-289*/`. Historical raw files were not rewritten. Current-main integration, other-system CI, Native AOT, desktop screen-reader checks and the owner's desktop check were not run here. Job 80 and parts 80b–80d remain incomplete.

## Later note

The attempt-289 verdict above stands as recorded. A later patch-overlay gate on `origin/main` `5e7c410` (attempts 290–291) is in [job80a-refreshed-main-gate.md](job80a-refreshed-main-gate.md); the configured verifier has not yet been re-run on it.

## Subsequent isolated final audit (attempt-296)

The [final audit](job80a-final-audit.md) independently reconstructed the exact `5e7c410` patch overlay and reconciled attempt-291's receipts. Its focused suite passed 124/124, engine 4,279/4,279, JavaScript CI 466/466, and the full native suite 857/857 after restricting the validation `PATH` to the same entries used by attempt-291. The first native run under an inherited interactive `PATH` reproduced the two attempt-289 timeouts on both candidate and pristine baseline; the failed logs remain preserved. The twelve historical JavaScript failure results are six identical scripts failing once in each of two contaminated validation copies. This later audit does not change attempt-289's recorded qualified verdict.

---

## Independent final verifier verdict — Part 2 (`g-59d4e9be4d06-p2`, `attempt-321`)

24 December 2026, Europe/Rome. Verifier worker: `MT-39cb75d1-f89c-4bc2-9dcc-ec8b21400614-ST-02` (`attempt-321`). This section records the independent final verifier verdict over the Part 2 isolated gate run ([job80a-main-delta-gate.md](job80a-main-delta-gate.md), `attempt-314`). The historical `attempt-289` and `attempt-296` sections above are preserved verbatim from `adae255f687ecaeae25e6cf8c7335d388c347403:docs/engineering/job80a-configured-verifier.md`.

### Verdict

**Unqualified pass on the pinned `f83b72e` isolated overlay gate (`attempt-314`).** Every required check in `attempt-314` exited `0` with zero failures, zero warnings, zero timeouts, zero `engineering-logs/` script path leaks, and exact hash/dimension parity across all eight fresh EN/IT screenshots. This verdict applies strictly to the updated 6-file overlay (`SHA-256 7785033db0e2dd3ca33d5255414a6ed9e5f9d0937e7ed3621369fa6045c39cc1`, reconstructed Git tree `e4c80ec58d1c8d6dc61784e021b63e762f05cf21`) applied to pinned `origin/main` `f83b72e92a358654cc10321de5c54ed110b2f028`. It does **not** certify integration onto current `origin/main` `5de70f1` or PR #400's `offline` check.

### Patch, tree, and branch identity

| Item | Verified value |
| --- | --- |
| Pinned `origin/main` | `f83b72e92a358654cc10321de5c54ed110b2f028` |
| Patch source | `e5451b71e9274677b7c16153b47d9dcb65ab81d3:docs/engineering/job80a-main-delta-candidate.patch` |
| Patch SHA-256 (git object & `attempt-314/candidate.patch`) | `7785033db0e2dd3ca33d5255414a6ed9e5f9d0937e7ed3621369fa6045c39cc1` |
| Reconstructed candidate Git tree | `e4c80ec58d1c8d6dc61784e021b63e762f05cf21` |
| Verifier checkout branch / `HEAD` | `planwharf/run-the-configured-independent-final-ver` / `5de70f1d71f934df1a7c34b2f68b9cb65fbb356f` |
| Protected 80b ref | `planwharf/prepare-job-80-s-specification-from-the-part-2` / `8a84fa6a3c9ecf3c0f62ff3ed5f0a8bac268f8cd` (unchanged) |

### Independent raw-evidence verification (`engineering-logs/job80a-main-delta/gate/attempt-314/`)

- **`exit-codes.tsv`:** All 5 recorded gate steps (`build`, `focused`, `native-full`, `engine-full`, `ci`) exited `0`.
- **Environment & isolation (`logs/*.env`, `logs/tmp-root-git.log`, `logs/state-tmp-git.log`):** All 5 `.env` files confirm `pin=f83b72e92a358654cc10321de5c54ed110b2f028`, `tree=e4c80ec58d1c8d6dc61784e021b63e762f05cf21`, `temp_git_discovery_exit=128`, restricted `PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin`, `exit=0`, and isolated state under `/tmp/pw-80a-p2-hKnhTk/state`. Both `tmp-root-git.log` and `state-tmp-git.log` confirm Git discovery stopped at the mount boundary (no enclosing repository).
- **Build (`logs/build.log`):** `Build succeeded.`, `0 Warning(s)`, `0 Error(s)`, `00:00:17.16`.
- **TRX totals (`results/*.trx`):**
  - `focused.trx`: `total=126`, `executed=126`, `passed=126`, `failed=0`, `notExecuted=0` (`ChatViewsTests`: `103`, `ChatCrewTests`: `11`, `ChatCrewScreenshotTests`: `2`, `ChatCrewDecisionCoexistenceTests`: `10`).
  - `native-full.trx`: `total=859`, `executed=859`, `passed=859`, `failed=0`, `notExecuted=0` (`1 m 6 s`).
  - `engine-full.trx`: `total=4320`, `executed=4320`, `passed=4320`, `failed=0`, `notExecuted=0` (`1 m 11 s`).
- **Engineering CI (`logs/ci.log`):** `PASS=466`, `FAIL=0`, `engineering-logs/` references `=0`.
- **Screenshots (`screenshots/`, `screenshots.sha256`, `screenshots-manifest.tsv`):** All 8 PNGs matched their recorded SHA-256 digests and pixel dimensions (`match=True` for 8/8).

### Independent screenshot visual inspection (`attempt-314/screenshots/`)

All 8 fresh PNGs were visually inspected via `read_file`:

- **`crew-en-1920-collapsed.png` (`1920x1080`, `e8e5d1ec…`) & `crew-en-1920-expanded.png` (`1920x1080`, `121b90b6…`):** Composer reads `"Write to the lead…"`. Collapsed state renders two indented crew groups with left vertical border (`"2 exchanges in the crew open ▾"` and `"1 exchange in the crew open ▾"`). Expanded state switches to `"close ▴"` with orange dot **Opus 5.5** `Built forecast` (`16:45`), green dot **GPT-6 Astra** `Checked forecast` (`16:46`), and neutral muted dot **Crew member** `Unattributed activity` (`16:52`). `"How the lead got there"`, `Copy`/`Use again`, `"Work finished"` card, and `Talk`/`Plan` controls remain intact.
- **`crew-it-1920-collapsed.png` (`1920x1080`, `fe9c3896…`) & `crew-it-1920-expanded.png` (`1920x1080`, `8a077272…`):** Composer reads `"Scrivi al lead…"`, buttons localize to `Copia`, sidebar timestamp shows `gio, dic 24 · 00:24`, headers localize to `"2 scambi nella squadra apri ▾"` / `"chiudi ▴"` and `"1 scambio nella squadra apri ▾"` / `"chiudi ▴"`, neutral fallback renders as **Membro della squadra** (`16:52`), and the goal-confirmation line reads `"I test sono stati superati e la verifica ha confermato l'obiettivo."` Non-80a sample/shell labels (`Work finished`, `Use again`, `Send`, `Talk`, `Plan`, `How the lead got there`) remain English in the synthetic fixture.
- **`crew-en-900-collapsed.png` (`58eaf92b…`), `crew-en-900-expanded.png` (`ddef998b…`), `crew-it-900-collapsed.png` (`3250f16e…`), `crew-it-900-expanded.png` (`4d6b032f…`) (`900x1080`):** Crew groups, expanded rows, timestamps, `"Work finished"` card, and composer watermark fit cleanly inside the chat viewport without clipping or horizontal overflow. Pre-existing shell behavior at `900px` (below production `MinWidth = 960`): rightmost top-bar buttons (`Settings`, `Quit`) clip past the right edge.

### Independent code and specification audit

Diffing `adae255:docs/engineering/job80a-main-delta-candidate.patch` (`79d39287…`) against `e5451b7:docs/engineering/job80a-main-delta-candidate.patch` (`7785033d…`) confirms only `ChatViews.cs` and `ChatViewsTests.cs` changed; the other 4 overlay files (`MainWindow.Chat.cs`, `ChatCrewTests.cs`, `ChatCrewScreenshotTests.cs`, `ChatCrewDecisionCoexistenceTests.cs`) are byte-for-byte unchanged.

- **`ST-01` whitespace-ID fixes (`native/Planwharf.Native/Core/ChatViews.cs`):** Adds `static string Id(JsonNode? node) => S(node).Trim();` and normalizes `projectId`, `megaTaskId`, `subTaskId`, `resultId`, `attemptId`, `m["id"]`, `m["projectId"]`, `record["projectId"]`, `record["megaTaskId"]`, `record["subTaskId"]`, `r["resultId"]`, `r["attemptId"]`, `p["id"]`, `d["attemptId"]`, and event `e["id"]`. Filters `projectMegaIds` to non-empty IDs and guards cross-project `megas.Any(...)` with `linkedMega.Length == 0 || ...`. Matches [80-look-chat.md](../../native/porting/jobs/80-look-chat.md) and Part 1's audit in `e5451b7:docs/engineering/job80a-main-delta-compatibility.md`.
- **`ST-01` unit tests (`native/Planwharf.Native.Tests/ChatViewsTests.cs`):** Adds `Whitespace_only_event_ids_use_the_idless_group_key_anchor` and `Whitespace_only_scope_and_link_ids_are_treated_as_absent_in_actor_resolution` (raising `ChatViewsTests` from `101` to `103` and `native-full` from `857` to `859`).
- **Required `Strings.cs` EN/IT pairs (`git show f83b72e:native/Planwharf.Engine/Strings.cs`):** All 8 pairs from [80-look-chat.md](../../native/porting/jobs/80-look-chat.md) are present: EN lines `1093`–`1100`, IT lines `1198`–`1205`.

### Upstream drift (`f83b72e..5de70f1`) and PR #400 context (read-only)

- **`origin/main` drift (NOT replay-tested or integrated):** Since pinned `f83b72e`, `origin/main` advanced to `5de70f1` via PRs #397 (`f8aa32a`, `fix/commit-button-in-view`), #398 (`6c71619`, `feat/chat-scroll`), and #399 (`5de70f1`, `fix/ask-for-missing-result`). In `native/Planwharf.Native/MainWindow.Chat.cs`, PR #398 modifies lines `277` and `353`–`358` (extracting `AtBottom => threadScroll.Offset.Y + threadScroll.Viewport.Height >= threadScroll.Extent.Height - 120;`), adjacent to overlay hunks at patch lines `948`–`993`. **`5de70f1` was NOT replay-tested or integrated here.**
- **PR #400 (`e5451b71e9274677b7c16153b47d9dcb65ab81d3`, state `OPEN`):** `gh pr view 400` reports `windows-launcher` = `SUCCESS` and `offline` = `FAILURE`. The committed `docs/engineering/job80a-main-delta-candidate.patch` contains standard unified-diff blank-context lines (single trailing space `" "`), which appear as `+ ` lines in PR #400's diff and cause `pr-patch` (`git diff --check`) to flag trailing whitespace. When applied to `f83b72e`, `git diff --cached --check` on the candidate source tree itself exits `0`.

### Not-run checks

- Replay, verification, or branch integration onto `origin/main` `5de70f1` (PR #397–#399).
- GitHub-hosted CI on Windows, Linux, and macOS.
- Native AOT publish / trim checks.
- Screen-reader / assistive-technology verification.
- Owner manual desktop check.
- Reconciliation of `docs/NEXT-WORK.md`, `native/porting/jobs/80a-validation.md`, `docs/BUILT-WITH-PLANWHARF.md`, and `docs/design/new-look/NEW-LOOK.md` (Part 3).
- Push, pull request, or merge.
