# Job 80a main-delta full verification gate (`attempt-298`)

Attempt `attempt-298` (`MT-55abbdac-da24-4123-b81a-daa438d6676d-ST-02`) runs the full required verification gate against the exact pinned `origin/main` and candidate patch delivered by [job80a-main-delta-compatibility.md](job80a-main-delta-compatibility.md) (`attempt-297`). It does not refresh `origin/main`, reuse earlier attempt results as current execution evidence, or modify the assigned branch or protected `80b` ref.

> **Overlay vs. assigned-branch ancestry:** All builds, tests, CI checks, and screenshots ran in an independent standalone disposable clone of pinned `origin/main` (`f83b72e92a358654cc10321de5c54ed110b2f028`) with [job80a-main-delta-candidate.patch](job80a-main-delta-candidate.patch) applied. The owner checkout remains on `planwharf/complete-independent-verification-of-pla` at `4cda4b4099b14657dda57c63066b1aadbdfa4093` (merge base `92b72a4`), and the protected 80b ref remains untouched at `8a84fa6a3c9ecf3c0f62ff3ed5f0a8bac268f8cd`.

## Candidate, baseline, and isolation

| Item | Value |
| --- | --- |
| Pinned `origin/main` | `f83b72e92a358654cc10321de5c54ed110b2f028` (not refreshed) |
| Candidate patch | [job80a-main-delta-candidate.patch](job80a-main-delta-candidate.patch) |
| Candidate patch SHA-256 | `79d39287b50208771bda7b821feaadad5069698d9012451b93cd7c3a8ff07f4f` |
| Reconstructed candidate Git tree | `485fa2bc13f070f363b296549e3bc81eeeec62b1` (6 overlay files) |
| Pristine baseline Git tree | `b467da5dd7c4edcc6c4dfe66dd8454fe593b8543` (`f83b72e^{tree}`) |
| Standalone clones | `engineering-logs/job80a-main-delta/gate/attempt-298/{candidate,baseline}` (`--no-hardlinks`, no `.git/objects/info/alternates`) |
| Disabled remotes | `file://<attempt>/no-remote` (fetch and push; path does not exist) |
| Isolated state roots | `/tmp/planwharf-job80a-main-delta-gate-attempt-298-{candidate,baseline}` |
| Temp Git-discovery assertion | `git -C "$state/tmp" rev-parse --git-dir` exited **`128`** for both `candidate` and `baseline` (expected failure confirming isolation holds) |
| Restricted `PATH` (from `attempt-296`) | `/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin:/home/benito/.dotnet:/home/benito/.dotnet/tools` (excludes `~/.local/bin` and interactive agent tool dirs) |
| Owner branch / `HEAD` | `planwharf/complete-independent-verification-of-pla` / `4cda4b4099b14657dda57c63066b1aadbdfa4093` |
| Protected 80b ref | `planwharf/prepare-job-80-s-specification-from-the-part-2` / `8a84fa6a3c9ecf3c0f62ff3ed5f0a8bac268f8cd` |
| Product or test changes made | None (zero gate failures; no 80a regression demonstrated) |

`run.sh` launches each command under `env -i` with the restricted `PATH`, `LANG=C.UTF-8`, `LC_ALL=C.UTF-8`, `TZ=Europe/Rome`, `HOME`, `XDG_*`, `TMPDIR`/`TMP`/`TEMP`, `PLANWHARF_DATA`, `DOTNET_CLI_HOME`, `DOTNET_BUNDLE_EXTRACT_BASE_DIR`, `NUGET_HTTP_CACHE_PATH`, `DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1`, `DOTNET_CLI_TELEMETRY_OPTOUT=1`, `DOTNET_NOLOGO=1`, `MSBUILDDISABLENODEREUSE=1`, `GIT_CONFIG_NOSYSTEM=1`, `GIT_CONFIG_GLOBAL=/dev/null`, and `GIT_TERMINAL_PROMPT=0`. `NUGET_PACKAGES` used `/home/benito/.nuget/packages`. Exact per-command environment dumps are saved under `engineering-logs/job80a-main-delta/gate/attempt-298/logs/<label>.env`.

## Gate commands and observed results

Every command ran sequentially inside the isolated candidate clone with raw logs under `engineering-logs/job80a-main-delta/gate/attempt-298/logs/`, TRX under `results/`, and exit codes recorded in `exit-codes.tsv`.

| Label | Command (via `run.sh <label> ...`) | Exit | Observed result |
| --- | --- | ---: | --- |
| `setup` | `bash engineering-logs/job80a-main-delta/gate/attempt-298/setup.sh` | 0 | Verified patch SHA-256 `79d39287…`; reconstructed candidate tree `485fa2bc…` and pristine baseline tree `b467da5d…`; asserted temp Git-discovery exit `128` for both. |
| `diff-check` | `git diff --cached --check` | 0 | Zero whitespace errors in the 6-file candidate patch. |
| `build` | `dotnet build native/Planwharf.Native` | 0 | Build succeeded, 0 Warning(s), 0 Error(s), 13.89 s. |
| `focused` | `dotnet test native/Planwharf.Native.Tests --filter "FullyQualifiedName~ChatViewsTests\|FullyQualifiedName~ChatCrewTests\|FullyQualifiedName~ChatCrewScreenshotTests\|FullyQualifiedName~ChatCrewDecisionCoexistenceTests" --results-directory ".../results" --logger "trx;LogFileName=focused.trx"` | 0 | **124 passed**, 0 failed, 0 skipped (4 s): `ChatViewsTests` 101, `ChatCrewTests` 11, `ChatCrewScreenshotTests` 2, `ChatCrewDecisionCoexistenceTests` 10. |
| `native-full` | `dotnet test native/Planwharf.Native.Tests --no-build --results-directory ".../results" --logger "trx;LogFileName=native-full.trx"` | 0 | **857 passed**, 0 failed, 0 skipped (1 m 5 s). Zero timeouts. |
| `engine-full` | `dotnet test native/Planwharf.Engine.Tests --results-directory ".../results" --logger "trx;LogFileName=engine-full.trx"` | 0 | **4,320 passed**, 0 failed, 0 skipped (1 m 11 s). (Up from historical 4,279 on `5e7c410`.) |
| `ci` | `node scripts/engineering/ci.cjs` | 0 | **466 `PASS`**, **0 `FAIL`**, 0 `engineering-logs/` references (1 m 32 s). |
| `screenshots` | `env PLANWHARF_CAPTURE_JOB80A=1 PLANWHARF_CAPTURE_JOB80A_ATTEMPT=main-delta-attempt-298 ... dotnet test native/Planwharf.Native.Tests --no-build --filter "FullyQualifiedName~ChatCrewScreenshotTests" --results-directory ".../results" --logger "trx;LogFileName=screenshots.trx"` | 0 | **2 passed**, 0 failed, 0 skipped (990 ms); generated 8 PNGs inside candidate clone, copied to `docs/images/job80a/main-delta/attempt-298/`. |
| `verify-gate` | `python3 engineering-logs/job80a-main-delta/gate/attempt-298/verify-gate.py` | 0 | `VERIFY_GATE=OK`: asserted candidate/baseline trees, patch SHA-256, temp Git-discovery exit `128`, all TRX totals, CI pass/fail counts, 8 screenshot hashes/dimensions, and owner checkout preservation. |

Note on the pristine baseline clone: `baseline` was reconstructed cleanly at `f83b72e` (`b467da5d…`) and verified ready for failure comparisons, but because every check passed on the candidate (0 failures across build, focused, full native, full engine, engineering CI, whitespace check, and screenshots), no baseline failure reproduction was needed.

## Decision-control coexistence (without importing 80b)

`ChatCrewDecisionCoexistenceTests` (10/10 passed in both `focused.trx` and `native-full.trx`) confirms existing decision and work-card controls remain usable alongside both collapsed (`expanded: False`) and expanded (`expanded: True`) crew groups:

- `Existing_work_card_answers_refresh_with_crew_groups` for `CHECKING` (`"Planwharf is checking the result"`), `COMPLETE` (`"Work finished"`), `READY_FOR_APPROVAL` (`"The lead proposes this work"`), and `STOPPED` (`"Work stopped"`), each with `expanded: False` and `expanded: True` (8 cases).
- `Running_work_and_crew_groups_coexist_with_the_existing_decisions_inbox`, with `expanded: False` and `expanded: True` (2 cases).

The six-file candidate patch (`ChatViews.cs`, `MainWindow.Chat.cs`, `ChatViewsTests.cs`, `ChatCrewTests.cs`, `ChatCrewScreenshotTests.cs`, `ChatCrewDecisionCoexistenceTests.cs`) does not import the protected `80b` branch (`8a84fa6`).

## Fresh synthetic EN/IT screenshots and visual inspection

Eight fresh PNGs were captured using `ChatCrewScreenshotTests` with unique attempt ID `main-delta-attempt-298`, copied into `docs/images/job80a/main-delta/attempt-298/` (preserving all earlier captures under `docs/images/job80a/`), and checked for exact SHA-256 parity with the disposable clone originals and exact dimensions. Unrelated `docs-shots` produced by `ChatSectionScreenshotTests` and `LogsScreenshotTests` stayed inside the disposable clone (`candidate/native/Planwharf.Native.Tests/bin/Debug/net10.0/docs-shots`).

| File | Dimensions | SHA-256 |
| --- | --- | --- |
| `crew-en-1920-collapsed.png` | `1920x1080` | `5dd14fcd89c89686d9d493b7e0481498f03aef2c0f991c3939b2f9cfe0d095fe` |
| `crew-en-1920-expanded.png` | `1920x1080` | `7d5bb2aa71092a71f706742c2780588b32b6833731e20edbc74fa19423e95294` |
| `crew-en-900-collapsed.png` | `900x1080` | `9c3d57575efba7a4c4d7448107823592f916c28f033f1f868ea3ed425ec9d671` |
| `crew-en-900-expanded.png` | `900x1080` | `da84bd5ae97f0add0cdc92fd18f201b64699999040fe01594dd6969d40f8216` |
| `crew-it-1920-collapsed.png` | `1920x1080` | `e1d06fff206bfc610917aecf164bd38dcfe26ceabcaeb21ef36a567cb439f3e2` |
| `crew-it-1920-expanded.png` | `1920x1080` | `cc20b320012d61b56be79408f290acd9ff695cdbee01dfafab8ee82f7dd82eac` |
| `crew-it-900-collapsed.png` | `900x1080` | `31e9f2a0666f7c4c03dcad9639cd31a99b6150d3ae245a5a46ba582d141346b6` |
| `crew-it-900-expanded.png` | `900x1080` | `1a6aef585d112646e13f7978346e1139c5a957edfc314b94456d65530d1d6cf5` |

Visual inspection notes across all 8 images:

- **EN `1920x1080` (collapsed & expanded):** Composer watermark reads `"Write to the lead..."`. Collapsed state shows two indented crew groups with left vertical border: `"2 exchanges in the crew open ▾"` and `"1 exchange in the crew open ▾"`. Expanded state switches to `"close ▴"` and renders orange dot + **Opus 5.5** `Built forecast` (`16:45`), green dot + **GPT-6 Astra** `Checked forecast` (`16:46`), and neutral muted dot + **Crew member** `Unattributed activity` (`16:52`). Lead Markdown, Copy/Use again buttons, `"How the lead got there"` fold, `"Work finished"` card, and Talk/Plan controls remain intact.
- **IT `1920x1080` (collapsed & expanded):** Composer watermark reads `"Scrivi al lead..."`. Headers localize cleanly to `"2 scambi nella squadra apri ▾"` / `"chiudi ▴"` and `"1 scambio nella squadra apri ▾"` / `"chiudi ▴"`, with neutral fallback **Membro della squadra** (`16:52`), `Copia`, and Italian goal-confirmation text. (Synthetic fixture note: several non-80a shell/sample labels such as `"Work finished"`, `"Use again"`, `"Send"`, `"Talk"`, `"Plan"`, and `"How the lead got there"` remain in English.)
- **EN & IT `900x1080` (collapsed & expanded):** Both crew groups, expanded entries, timestamps, `"Work finished"` card, and composer watermark fit inside the chat viewport with no clipping or horizontal overflow. Pre-existing shell limitation (not 80a): at `900px` width (below production `MinWidth = 960`), the rightmost top-bar buttons (`Settings`, `Quit`) clip past the right edge.

## Reconciliation of the historical twelve JavaScript failures

In this fresh run (`attempt-298`), `node scripts/engineering/ci.cjs` passed **466/466** with **0 failures** and **0** `engineering-logs/` script paths when temporary state resolved physically outside every Git repository (`/tmp/planwharf-job80a-main-delta-gate-attempt-298-candidate/tmp`, `git rev-parse --git-dir` exited `128`).

Read-only verification of the historical `attempt-276` populated-parent probes confirms the earlier twelve failure results were six distinct scripts failing identically on **both** the candidate and the pristine baseline when temp directories resolved inside a populated parent Git repository: `app-updates.test.cjs`, `continue-after-stop.test.cjs`, `crew-split.test.cjs`, `plan-file-verify.test.cjs`, `plan-file.test.cjs`, and `rehearsal-big-port.test.cjs`. They are not active 80a regressions and were not equated with any fresh failure (none occurred).

## Skills check and explicit limitations

- Session-start check: `python3 .agents/check-updates.py` exited `0`, reporting upstream updates available for ECC (`security-review`, `accessibility`) and 21 Matt Pocock skills, with no local differences; nothing was installed.
- **Not run in `attempt-298`:**
  - Branch integration (overlay test only; assigned branch still descends from `92b72a4`).
  - GitHub-hosted CI on Windows, Linux, and macOS.
  - Native AOT publish / trim checks.
  - Screen-reader / assistive-technology verification and manual owner desktop checks.
  - Progress document updates (`.planwharf/plan.md`, `docs/NEXT-WORK.md`, `docs/BUILT-WITH-PLANWHARF.md`, `native/porting/jobs/80a-validation.md`) and local commit (left to `ST-03`).
  - Push, pull request, merge, rebase, reset, or branch switch.

---

# Part 2 (`g-59d4e9be4d06-p2`) isolated verification gate (`attempt-314`)

Attempt `attempt-314` (`MT-39cb75d1-f89c-4bc2-9dcc-ec8b21400614-ST-01`) runs the independent verification gate against the updated job 80a candidate patch exported in Part 1 (`e5451b71e9274677b7c16153b47d9dcb65ab81d3:docs/engineering/job80a-main-delta-candidate.patch`, `origin/planwharf/complete-independent-verification-of-pla-part-1`) on pinned `origin/main` (`f83b72e92a358654cc10321de5c54ed110b2f028`) inside a standalone disposable clone physically outside every Git repository. Historical `attempt-298` (`79d39287…` / `485fa2bc…`) above is preserved verbatim and untouched.

## Candidate, isolation, and branch preservation (`attempt-314`)

| Item | Value |
| --- | --- |
| Pinned `origin/main` | `f83b72e92a358654cc10321de5c54ed110b2f028` (not refreshed) |
| Candidate patch source | `e5451b71e9274677b7c16153b47d9dcb65ab81d3:docs/engineering/job80a-main-delta-candidate.patch` |
| Candidate patch SHA-256 | `7785033db0e2dd3ca33d5255414a6ed9e5f9d0937e7ed3621369fa6045c39cc1` |
| Reconstructed candidate Git tree | `e4c80ec58d1c8d6dc61784e021b63e762f05cf21` (6 overlay files) |
| External temp root | `/tmp/pw-80a-p2-hKnhTk` (`mktemp -d /tmp/pw-80a-p2-XXXXXX`) |
| Standalone clone | `/tmp/pw-80a-p2-hKnhTk/candidate` (`--no-hardlinks`, no `.git/objects/info/alternates`) |
| Disabled remote | `file:///tmp/pw-80a-p2-hKnhTk/no-remote` (fetch and push; nonexistent path) |
| Isolated state root | `/tmp/pw-80a-p2-hKnhTk/state` (`home`, `config`, `data`, `cache`, `runtime`, `tmp`, `dotnet`, `bundle`, `notebook`, `nuget-http`) |
| Temp Git-discovery assertions | `git -C /tmp/pw-80a-p2-hKnhTk rev-parse --git-dir` exited **`128`**; `git -C /tmp/pw-80a-p2-hKnhTk/state/tmp rev-parse --git-dir` exited **`128`** (`engineering-logs/job80a-main-delta/gate/attempt-314/logs/{tmp-root-git,state-tmp-git,*-temp-git}.log`) |
| Restricted `PATH` | `/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin` |
| `NUGET_PACKAGES` | `/home/benito/.nuget/packages` (existing read-only cache) |
| Current owner branch / `HEAD` | `planwharf/run-the-configured-independent-final-ver` / `5de70f1d71f934df1a7c34b2f68b9cb65fbb356f` |
| Protected 80b ref | `planwharf/prepare-job-80-s-specification-from-the-part-2` / `8a84fa6a3c9ecf3c0f62ff3ed5f0a8bac268f8cd` (unchanged) |
| Tracked `docs/images/job80a/` | Untouched (`git status --short docs/images/job80a` clean) |
| Product or test changes made | None (zero gate failures; no baseline fallback run needed) |

`engineering-logs/job80a-main-delta/gate/attempt-314/run.sh` runs each command under `env -i` with `PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin`, `LANG=C.UTF-8`, `LC_ALL=C.UTF-8`, `TZ=Europe/Rome`, `GIT_CONFIG_NOSYSTEM=1`, `GIT_CONFIG_GLOBAL=/dev/null`, `GIT_TERMINAL_PROMPT=0`, `NUGET_PACKAGES=/home/benito/.nuget/packages`, `DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1`, `DOTNET_CLI_TELEMETRY_OPTOUT=1`, `DOTNET_NOLOGO=1`, `MSBUILDDISABLENODEREUSE=1`, and isolated `HOME`, `XDG_CONFIG_HOME`, `XDG_DATA_HOME`, `XDG_CACHE_HOME`, `XDG_RUNTIME_DIR`, `TMPDIR`, `TMP`, `TEMP`, `PLANWHARF_DATA`, `DOTNET_CLI_HOME`, `DOTNET_BUNDLE_EXTRACT_BASE_DIR`, and `NUGET_HTTP_CACHE_PATH` under `/tmp/pw-80a-p2-hKnhTk/state`. Exact per-command environment dumps and stdout/stderr logs are saved in `engineering-logs/job80a-main-delta/gate/attempt-314/logs/<label>.env` and `logs/<label>.log`, and exit codes are recorded in `engineering-logs/job80a-main-delta/gate/attempt-314/exit-codes.tsv`.

## Gate commands and observed results (`attempt-314`)

| Label | Command | Exit | Observed result & raw evidence |
| --- | --- | ---: | --- |
| `setup` / `diff-check` | `git apply --index`, `git write-tree`, `git diff --cached --check` | 0 | Verified patch SHA-256 `7785033d…`, reconstructed exact tree `e4c80ec58d1c8d6dc61784e021b63e762f05cf21`, asserted temp Git-discovery exit `128`, and passed `git diff --cached --check` with zero whitespace errors. |
| `build` | `dotnet build native/Planwharf.Native` | 0 | Build succeeded, `0` Warning(s), `0` Error(s), `00:00:17.16`. Log: `engineering-logs/job80a-main-delta/gate/attempt-314/logs/build.log` (`.env`: `logs/build.env`). |
| `focused` | `dotnet test native/Planwharf.Native.Tests --filter "FullyQualifiedName~ChatViewsTests\|FullyQualifiedName~ChatCrewTests\|FullyQualifiedName~ChatCrewScreenshotTests\|FullyQualifiedName~ChatCrewDecisionCoexistenceTests" --results-directory "/home/benito/Projects/planwharf/engineering-logs/job80a-main-delta/gate/attempt-314/results" --logger "trx;LogFileName=focused.trx"` (with `PLANWHARF_CAPTURE_JOB80A=1`, `PLANWHARF_CAPTURE_JOB80A_ATTEMPT=main-delta-attempt-314`) | 0 | **126 passed**, `0` failed, `0` skipped, total `126` (`4 s`): `ChatViewsTests` `103` (+2 new `ST-01` whitespace-ID tests), `ChatCrewTests` `11`, `ChatCrewScreenshotTests` `2`, `ChatCrewDecisionCoexistenceTests` `10`. Captured 8 fresh EN/IT PNGs under `/tmp/pw-80a-p2-hKnhTk/candidate/docs/images/job80a/main-delta-attempt-314/`. Evidence: `logs/focused.log`, `logs/focused.env`, `results/focused.trx`. |
| `native-full` | `dotnet test native/Planwharf.Native.Tests --no-build --results-directory "/home/benito/Projects/planwharf/engineering-logs/job80a-main-delta/gate/attempt-314/results" --logger "trx;LogFileName=native-full.trx"` | 0 | **859 passed**, `0` failed, `0` skipped, total `859` (`1 m 6 s`; +2 vs. `attempt-298`). Zero timeouts. Evidence: `logs/native-full.log`, `logs/native-full.env`, `results/native-full.trx`. |
| `engine-full` | `dotnet test native/Planwharf.Engine.Tests --results-directory "/home/benito/Projects/planwharf/engineering-logs/job80a-main-delta/gate/attempt-314/results" --logger "trx;LogFileName=engine-full.trx"` | 0 | **4,320 passed**, `0` failed, `0` skipped, total `4,320` (`1 m 11 s`). Evidence: `logs/engine-full.log`, `logs/engine-full.env`, `results/engine-full.trx`. |
| `ci` | `PLANWHARF_CI_LOGS=/home/benito/Projects/planwharf/engineering-logs/job80a-main-delta/gate/attempt-314/ci-logs node scripts/engineering/ci.cjs` | 0 | **466 PASS**, `0` FAIL, `0` `engineering-logs/` script paths (`00:27:08`–`00:28:42`). Evidence: `logs/ci.log`, `logs/ci.env`, `ci-logs/`. |

## Fresh synthetic EN/IT screenshots (`attempt-314`)

All 8 PNGs generated by `ChatCrewScreenshotTests` (`PLANWHARF_CAPTURE_JOB80A=1`, `PLANWHARF_CAPTURE_JOB80A_ATTEMPT=main-delta-attempt-314`) were copied from `/tmp/pw-80a-p2-hKnhTk/candidate/docs/images/job80a/main-delta-attempt-314/` to `engineering-logs/job80a-main-delta/gate/attempt-314/screenshots/` with byte-for-byte SHA-256 parity and dimension verification recorded in `engineering-logs/job80a-main-delta/gate/attempt-314/screenshots.sha256` and `screenshots-manifest.tsv`. Tracked `docs/images/job80a/` was left untouched.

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

All 8 images were visually inspected via `read_file`:

- **EN `1920x1080` (collapsed & expanded):** Composer watermark reads `"Write to the lead..."`. Collapsed state shows two indented crew groups with left vertical border: `"2 exchanges in the crew open ▾"` and `"1 exchange in the crew open ▾"`. Expanded state switches to `"close ▴"` and renders orange dot + **Opus 5.5** `Built forecast` (`16:45`), green dot + **GPT-6 Astra** `Checked forecast` (`16:46`), and neutral muted dot + **Crew member** `Unattributed activity` (`16:52`), while `"How the lead got there"`, `Copy`/`Use again`, `"Work finished"` card, and `Talk`/`Plan` controls remain intact.
- **IT `1920x1080` (collapsed & expanded):** Composer watermark reads `"Scrivi al lead..."`, buttons localize to `Copia`, sidebar timestamp shows `gio, dic 24 · 00:24`, crew headers localize to `"2 scambi nella squadra apri ▾"` / `"chiudi ▴"` and `"1 scambio nella squadra apri ▾"` / `"chiudi ▴"`, neutral fallback renders as **Membro della squadra** (`16:52`), and the goal-confirmation line reads `"I test sono stati superati e la verifica ha confermato l'obiettivo."` (non-80a fixture labels such as `Work finished`, `Use again`, `Send`, `Talk`, `Plan`, and `How the lead got there` remain English in `SampleState`).
- **EN & IT `900x1080` (collapsed & expanded):** Crew groups, expanded rows, timestamps, `"Work finished"` card, and composer watermark fit inside the chat viewport with no clipping or horizontal overflow. Pre-existing shell behavior at `900px` (below production `MinWidth = 960`): rightmost top-bar buttons (`Settings`, `Quit`) clip past the right edge of the top bar.

## PR #400 and upstream `origin/main` (`5de70f1`) drift context

- **PR #400 (`e5451b7`) `offline` check context:** In `scripts/engineering/ci.cjs:35`, `pr-patch` executes `git diff --check <diffBase> HEAD ...` against PR-changed files, including the committed `docs/engineering/job80a-main-delta-candidate.patch`. Because unified diff context lines inside a `.patch` file represent blank lines as `+ ` (a `+` diff-add prefix followed by a single space), `git diff --check` flags trailing whitespace on those `.patch` lines when checking the PR diff itself (`windows-launcher` succeeded). Note that when `candidate.patch` is applied to the target source tree in `attempt-314`, `git diff --cached --check` on the reconstructed candidate tree exits `0` with zero whitespace errors.
- **Upstream `origin/main` drift (`f83b72e..5de70f1`, NOT tested here):** Since pinned `f83b72e`, PRs #397 (`f8aa32a`), #398 (`6c71619`), and #399 (`5de70f1`) merged into `origin/main`. Specifically, `native/Planwharf.Native/MainWindow.Chat.cs` changed on lines `277` and `353–358` (extracting `AtBottom => threadScroll.Offset.Y + threadScroll.Viewport.Height >= threadScroll.Extent.Height - 120;`), adjacent to the hunks in `docs/engineering/job80a-main-delta-candidate.patch` (patch lines `948–993` targeting `263–360` on `f83b72e`). **The `7785033d…` overlay was NOT replay-tested or integrated against `5de70f1` in `attempt-314`.**

## Skills check and not-run checks (`attempt-314`)

- **Session-start skills check:** `python3 .agents/check-updates.py` exited `0`, reporting upstream updates available for `affaan-m/ECC` (`security-review`, `accessibility`) and 21 `mattpocock/skills` skills; nothing was installed.
- **Not run in `attempt-314`:**
  - Replay or verification of `7785033d…` against `origin/main` `5de70f1` (PR #397–#399).
  - Recording the final independent verifier verdict in `docs/engineering/job80a-configured-verifier.md` (assigned to `ST-02`).
  - Branch integration onto `origin/main`, push, pull request, or merge.
  - GitHub-hosted CI on Windows, Linux, and macOS.
  - Native AOT publish / trim checks.
  - Screen-reader / assistive-technology checks and manual owner desktop checks.
  - Reconciliation of `native/porting/jobs/80a-validation.md`, `docs/NEXT-WORK.md`, `docs/BUILT-WITH-PLANWHARF.md`, and `docs/design/new-look/NEW-LOOK.md` (Part 3).
