# Job 80a integration validation

Part 1 of job 80. Independent verification is recorded below. Jobs 80b–80d and job 81 remain deferred as specified in [80-look-chat.md](80-look-chat.md).

## Evidence

This record covers the integration attempt on the existing part branch. Earlier worker results and raw logs remain in their original attempt locations. Commands, exit results, screenshots and limitations are recorded below after observation.

## Platform and scope

- 17 December 2026; `uname -srm`: `Linux 7.0.0-48-generic x86_64` (exit 0). The native and engine suites ran on .NET 10 (`net10.0`, VSTest 18.0.2).
- Branch: `planwharf/prepare-job-80-s-specification-from-the-part-1`; base `f8618b3ed0c896a7c14c2faf9a28795f421c66e4`. This integration worker edited only this validation record and the two progress documents. Earlier workers' source, tests, job sheet and new screenshots remain in the shared worktree.
- The job 80 sheet specifies the projection from recorded execution events and saved results, including neutral attribution when history is missing. The diff includes the lead composer and crew group implementation. Inline decision controls (80b), goal sidebar (80c), Talk/Factory navigation and explicit start (80d), and Factory assembly line (job 81) remain deferred. Existing decision routes in `MainWindow.cs` predate 80a.

## Commands observed in this integration attempt

| Command | Exit | Observed result |
| --- | ---: | --- |
| `python3 .agents/check-updates.py` | 0 | Reported upstream updates for ECC `security-review` and `accessibility` and for multiple installed Matt Pocock skills; reported no local differences. No updates installed. |
| `gh pr view 341 --json number,state,mergedAt` | 0 | `number: 341`, `state: MERGED`, `mergedAt: 2026-12-16T23:10:55Z`; supports the job 79 progress update. |
| `dotnet build native/Planwharf.Native` | 0 | Build succeeded, 0 warnings, 0 errors. |
| `dotnet test native/Planwharf.Native.Tests --filter "FullyQualifiedName~ChatViewsTests\|FullyQualifiedName~ChatCrewTests\|FullyQualifiedName~ChatCrewScreenshotTests"` | 0 | 94 passed, 0 failed, 0 skipped. |
| `dotnet test native/Planwharf.Native.Tests` | 1 | 793 passed, 7 failed, 0 skipped, 800 total. Failure detail below. |
| `dotnet test native/Planwharf.Engine.Tests` | 0 | 4,108 passed, 0 failed, 0 skipped. |
| `node scripts/engineering/ci.cjs` | 130 | Interrupted after it had begun writing to its default ignored `engineering-logs/` directory; this incomplete run is not a pass. Earlier files there may have been overwritten by this command. |
| `PLANWHARF_CI_LOGS=/home/benito/.config/Planwharf/data/.attempts-plan/logs/attempt-168-ci node scripts/engineering/ci.cjs` | 0 | Applicable offline syntax, working/staged/PR patch, engine JavaScript and engineering script checks all printed `PASS`. The rerun wrote logs to the new attempt-specific directory. |
| `git diff --check` | 0 | No whitespace errors in the working diff at the time of this check. |

At that earlier integration point, seven stale native assertions failed: two `WindowTests` searched for the old composer watermark, and five `ClearerScreensTests` expected top-level `EventItem` or its `more` control for `SUBTASK_*` events. The repair follow-up below updates those assertions to the 80a contract and reruns the full native suite.

The full native test run regenerated six tracked PNGs from earlier jobs (`docs/design/new-look/sections/chat-*-after.png` and `docs/images/job79/logs-*.png`). Their exact committed bytes were restored with `git show HEAD:<path>` and `git status --short` confirmed they are no longer modified. The new job80a captures were left intact.

## Screenshot inspection

Inspected all eight new synthetic captures in `docs/images/job80a/`: `crew-{en,it}-{1920,900}-{collapsed,expanded}.png`. At both widths the first crew group sits after the first lead answer, the second follows the next lead exchange, and the finished-work card remains below it. The collapsed headers show two and one exchanges with English singular/plural or Italian `scambi`/`scambio`; expanded views show Opus 5.5 with an orange dot and GPT-6 Astra with a green dot, recorded summaries and times. The composer reads `Write to the lead...` in English and `Scrivi al lead...` in Italian. The 900 px captures keep the group controls visible, but the existing top navigation extends beyond the right edge. The Italian captures retain English synthetic conversation content and some existing product labels; the new group count and composer strings are localized.

## Limits

- Decision-card coexistence was not separately exercised in the new crew UI tests. The independent verifier should check it.
- Windows and macOS CI, Native AOT publish, owner manual desktop check, push and merge were not run in this Linux session.

## Repair follow-up (19 December 2026)

The seven stale assertions are repaired in `WindowTests.cs` and `ClearerScreensTests.cs`. The chat renderer now treats every non-empty provider ID already validated by `ChatViews` as recorded provider evidence, so catalog-defined custom providers use `Look.ProviderColour` instead of the neutral fallback. `ChatCrewTests` covers that custom-provider colour in the rendered UI; unknown attribution remains neutral.

| Command | Observed result |
| --- | --- |
| `dotnet test native/Planwharf.Native.Tests --no-restore --filter "FullyQualifiedName~ChatViewsTests\|FullyQualifiedName~ChatCrewTests\|FullyQualifiedName~ChatCrewScreenshotTests\|FullyQualifiedName~ChatBoxTests\|FullyQualifiedName~ClearerScreensTests"` | 135 passed, 0 failed, 0 skipped |
| `dotnet test native/Planwharf.Native.Tests --no-restore` | 801 passed, 0 failed, 0 skipped |
| `dotnet test native/Planwharf.Engine.Tests --no-restore` | 4,108 passed, 0 failed, 0 skipped |
| `dotnet build native/Planwharf.Native --no-restore` | Succeeded with 0 warnings and 0 errors |
| `PLANWHARF_CI_LOGS=/tmp/planwharf-attempt-182-ci node scripts/engineering/ci.cjs` | Completed with all reported syntax, patch and engine checks marked `PASS`; logs were isolated under `/tmp` |
| `git diff --check` | No whitespace errors |

The worktree contains only the four intended source/test files and this validation-record update. Windows/macOS CI, Native AOT publish and an owner desktop check were not run in this Linux session.

## Reconciliation after independent verification and merges (24 December 2026)

This Part 3 (`g-59d4e9be4d06-p3`) reconciliation appends the independent Part 2 verification gate (`attempt-314`) and configured final verifier verdict (`attempt-321`) alongside the merged pull request history. The earlier integration record (17 December 2026) and repair follow-up (19 December 2026) above are preserved verbatim, including prior failures, commands, and limitations.

Reports:

- Part 2 isolated verification gate (`attempt-314`): [job80a-main-delta-gate.md](../../../docs/engineering/job80a-main-delta-gate.md)
- Configured independent final verifier (`attempt-321`): [job80a-configured-verifier.md](../../../docs/engineering/job80a-configured-verifier.md)
- Job 80 contract: [80-look-chat.md](80-look-chat.md)

### Independent Part 2 gate (`attempt-314`) and final verifier (`attempt-321`)

**Verdict: unqualified pass specifically for the updated six-file overlay on pinned `origin/main` `f83b72e`.** Both reports record zero failures, zero warnings, zero timeouts, zero `engineering-logs/` script path leaks, and exact hash/dimension parity across all eight fresh EN/IT screenshots. This verdict applies only to the isolated overlay below and is not a fresh run against merged `main`.

| Item | Recorded value |
| --- | --- |
| Pinned `origin/main` | `f83b72e92a358654cc10321de5c54ed110b2f028` (`f83b72e`) |
| Patch source | `e5451b71e9274677b7c16153b47d9dcb65ab81d3:docs/engineering/job80a-main-delta-candidate.patch` |
| Patch SHA-256 | `7785033db0e2dd3ca33d5255414a6ed9e5f9d0937e7ed3621369fa6045c39cc1` |
| Reconstructed candidate Git tree | `e4c80ec58d1c8d6dc61784e021b63e762f05cf21` |
| Six overlay files | `ChatViews.cs`, `MainWindow.Chat.cs`, `ChatViewsTests.cs`, `ChatCrewTests.cs`, `ChatCrewScreenshotTests.cs`, `ChatCrewDecisionCoexistenceTests.cs` |
| Isolation | Standalone `--no-hardlinks` clone at `/tmp/pw-80a-p2-hKnhTk/candidate`, disabled remote `file:///tmp/pw-80a-p2-hKnhTk/no-remote`, isolated state under `/tmp/pw-80a-p2-hKnhTk/state`, temp Git-discovery exit `128`, `env -i` with restricted `PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin` |
| Raw evidence location | `engineering-logs/job80a-main-delta/gate/attempt-314/` (git-ignored) |

Results observed in `attempt-314` and independently checked against raw logs, TRX files, `.env` files, and screenshots in `attempt-321` (not rerun during this Part 3 documentation reconciliation):

| Check | Exit | Observed result |
| --- | ---: | --- |
| `git diff --cached --check` (reconstructed candidate tree) | 0 | Zero whitespace errors |
| `dotnet build native/Planwharf.Native` | 0 | Build succeeded, `0` warnings, `0` errors (`00:00:17.16`) |
| Focused 80a tests (`focused.trx`) | 0 | **126/126** passed, `0` failed, `0` skipped (`4 s`): `ChatViewsTests` `103`, `ChatCrewTests` `11`, `ChatCrewScreenshotTests` `2`, `ChatCrewDecisionCoexistenceTests` `10` |
| Full native suite (`native-full.trx`) | 0 | **859/859** passed, `0` failed, `0` skipped (`1 m 6 s`), zero timeouts |
| Full engine suite (`engine-full.trx`) | 0 | **4,320/4,320** passed, `0` failed, `0` skipped (`1 m 11 s`) |
| Engineering CI (`node scripts/engineering/ci.cjs`) | 0 | **466 `PASS`**, **`0` `FAIL`**, `0` `engineering-logs/` script paths |
| `Strings.cs` EN/IT pairs on `f83b72e` | — | All 8 required pairs verified in `attempt-321` (EN lines `1093`–`1100`, IT lines `1198`–`1205`) |

The ten `ChatCrewDecisionCoexistenceTests` cases verify that existing work cards (`CHECKING`, `COMPLETE`, `READY_FOR_APPROVAL`, `STOPPED`) and the existing decisions inbox coexist with both collapsed and expanded crew groups without importing job 80b. Compared with the earlier `attempt-298` patch, only `ChatViews.cs` (adding `Id(...)` trimming and cross-project scope guards for whitespace-only IDs) and `ChatViewsTests.cs` (adding two whitespace-ID tests) changed; the other four overlay files were byte-for-byte unchanged.

Eight fresh synthetic EN/IT captures generated by `ChatCrewScreenshotTests` (`PLANWHARF_CAPTURE_JOB80A=1`, `PLANWHARF_CAPTURE_JOB80A_ATTEMPT=main-delta-attempt-314`) were stored under `engineering-logs/job80a-main-delta/gate/attempt-314/screenshots/` with verified SHA-256 parity and pixel dimensions (`8/8`), and visually inspected in both `attempt-314` and `attempt-321`:

| File | Dimensions | SHA-256 |
| --- | --- | --- |
| `crew-en-1920-collapsed.png` | `1920x1080` | `e8e5d1ecd437b84cac7939467df493e538c6d6af45c65a2610d35b4311b7916c` |
| `crew-en-1920-expanded.png` | `1920x1080` | `121b90b694128539c7a09b9c805f2b6e75ff618013115e7b13d1e9d1890bbac0` |
| `crew-en-900-collapsed.png` | `900x1080` | `58eaf92b4e7bba0f2f7f22e53a9f6535b6e0116bda7843362d263d83e6909dd3` |
| `crew-en-900-expanded.png` | `900x1080` | `ddef998b05a74591434fe83c63ee475ced42bf31dc70de04b71c40cbcf55c88c` |
| `crew-it-1920-collapsed.png` | `1920x1080` | `fe9c389679850a45167deaee49b33da8c594b7e5ee616c865dbda772d9878ebc` |
| `crew-it-1920-expanded.png` | `1920x1080` | `8a077272cef3782c483a12fa3faae567c2ddbe95e42b4328787d4065865f88dd` |
| `crew-it-900-collapsed.png` | `900x1080` | `3250f16e6f7a97258ccbd228736d0cde02e8a5dc71f0b6e71ba5c8696ecfe155` |
| `crew-it-900-expanded.png` | `900x1080` | `4d6b032f9e2417bcd446c2321b774c03214a0cf61331a17c8957701705c5fe8f` |

Tracked captures under `docs/images/job80a/` were left untouched by `attempt-314` and `attempt-321`.

### Distinction from earlier qualified verdicts and audits

- **`attempt-289` (23 December 2026, qualified verdict):** Tested isolated trial merge `f11f876d2502306efd22ba6ef536fe67b76a6462` (`f8b2280` + `e157515`). Build, focused `123/123`, engine `4,267/4,267`, CI `466/466`, screenshots `8/8`, and `git diff --check` passed, but full native exited `1` (`853` passed, `2` timed out: `LogsEndToEndTests.Real_CSharpEngineConnection_serves_logs_into_MainWindow` and `CSharpEngineStartDiaryTests.A_program_that_never_answers_does_not_hold_the_first_screen_and_the_diary_names_it`, both reproducing alone on the pristine `f8b2280` base). That historical qualified verdict stands as recorded and is distinct from `attempt-321`.
- **`attempt-296` (subsequent isolated final audit on `5e7c410` overlay, reconciling `attempt-291`):** Focused `124/124`, engine `4,279/4,279`, CI `466/466`, and full native `857/857` under the restricted `PATH` (its first run under an inherited interactive `PATH` reproduced the two timeouts on both candidate and pristine baseline). It also accounted for the twelve historical JavaScript failure results as six identical scripts failing once in each of two contaminated validation copies (not 80a regressions). It did not alter `attempt-289`'s qualified verdict.
- **`attempt-298` (earlier `f83b72e` main-delta gate):** Tested the previous six-file patch (`SHA-256 79d39287b50208771bda7b821feaadad5069698d9012451b93cd7c3a8ff07f4f`, tree `485fa2bc13f070f363b296549e3bc81eeeec62b1`): focused `124/124`, native `857/857`, engine `4,320/4,320`, CI `466/466`, and 8 screenshots under `docs/images/job80a/main-delta/attempt-298/`. `attempt-314` and `attempt-321` supersede it as the final verdict after the `ST-01` whitespace-ID fixes and two added tests.

### Preserved limitations and checks outside the gate's scope

- **Narrow-screen navigation (`900x1080`, below production `MinWidth = 960`):** Crew groups, expanded rows, timestamps, the `"Work finished"` card, and the composer watermark fit inside the chat viewport without clipping or horizontal overflow, while the pre-existing rightmost top-bar buttons (`Settings`, `Quit`) clip past the right edge.
- **Existing Italian shell/fixture labels:** New 80a strings localize cleanly (`"Scrivi al lead…"`, `"2 scambi nella squadra"`, `"1 scambio nella squadra"`, `"apri"`/`"chiudi"`, `"Membro della squadra"`), along with `Copia` and goal-confirmation text. Pre-existing non-80a labels (`Work finished`, `Use again`, `Send`, `Talk`, `Plan`, `How the lead got there`) and synthetic conversation content remain English in `SampleState`.
- **Outside the `attempt-314` / `attempt-321` gate's scope:**
  - Replay or fresh verification against `origin/main` `5de70f1` (PRs #397–#399, including `MainWindow.Chat.cs` `AtBottom` extraction) or later merged `main` (`ce231a6`, `0c8db2d`).
  - PR #400's `offline` `pr-patch` check, which flagged unified-diff blank-context lines inside the committed `.patch` file (whereas `git diff --cached --check` on the applied source tree passed with exit `0`).
  - GitHub-hosted CI runs on Windows, Linux, and macOS (recorded separately per merged PR below).
  - Native AOT publish / trim checks.
  - Screen-reader / assistive-technology checks and manual owner desktop verification.
  - Branch integration, push, pull request, or merge.

### Merged pull request history (separate from the pinned overlay gate)

GitHub pull request records (`gh pr view`) report the following merged commits and check sets. Each PR passed its reported checks, though the check sets differ:

| PR | Merge commit | Merged at (UTC) | Scope | Reported GitHub checks (all `SUCCESS`) |
| --- | --- | --- | --- | --- |
| `#353` | `c1a413e` (`c1a413eefd35f21c884959384a71772329f62adf`) | `2026-12-19T15:15:07Z` | Original 80a implementation (lead composer, collapsible recorded crew activity, strings, tests, synthetic captures, job sheet, initial validation record) | `build (windows-latest, win-x64)`, `build (ubuntu-latest, linux-x64)`, `build (macos-latest, osx-arm64)`, `offline`, `windows-launcher` |
| `#402` | `ce231a6` (`ce231a6ca16681f15702006b6600256469bb628c`) | `2026-12-24T11:44:20Z` | Six-file chat corrections and tests (`ChatViews.cs`, `MainWindow.Chat.cs`, `ChatViewsTests.cs`, `ChatCrewTests.cs`, `ChatCrewScreenshotTests.cs`, `ChatCrewDecisionCoexistenceTests.cs`) | `build (windows-latest, win-x64)`, `build (ubuntu-latest, linux-x64)`, `offline`, `windows-launcher` (no `macos-latest` check in the rollup) |
| `#403` | `0c8db2d` (`0c8db2d30fc36b86593f857e1932004a617acc70`) | `2026-12-24T12:01:02Z` | Independent verification reports (`job80a-main-delta-gate.md`, `job80a-configured-verifier.md`) | `offline`, `windows-launcher` (no `Native app` build jobs in the rollup) |

The recorded build, product tests, and screenshot captures for `attempt-314` / `attempt-321` used the pinned `f83b72e` overlay. Part 3 verified the documentation against the existing evidence and the merged PR records. Product checks on merged `main` (`ce231a6` or `0c8db2d`) are outside the scope of this reconciliation.

### Status and preserved branch

- **Job 80a is complete** (original implementation merged in `#353`, six-file chat corrections and tests merged in `#402`, independent verification reports merged in `#403`, unqualified pass recorded on the pinned `f83b72e` overlay in `attempt-314` / `attempt-321`).
- **Parent job 80 remains open:** **80b** (inline decision controls) is next, followed by **80c** (goal sidebar) and **80d** (Talk/Factory navigation and explicit start).
- **Historical Factory numbering:** the Factory assembly-line view referred to as **job 81** in the original header above and in [80-look-chat.md](80-look-chat.md) is now **job 82** (job 81 was moved up on 20 December 2026 and completed).
- **Preserved 80b branch:** `planwharf/prepare-job-80-s-specification-from-the-part-2` remains untouched at `8a84fa6` (`8a84fa6a3c9ecf3c0f62ff3ed5f0a8bac268f8cd`) for preservation and assessment when continuing 80b.

Session-start skills check in this reconciliation: `python3 .agents/check-updates.py` exited `0`, reporting upstream updates available for ECC (`security-review`, `accessibility`) and 21 Matt Pocock skills; no updates were installed.
