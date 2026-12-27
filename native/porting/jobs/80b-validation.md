# Job 80b validation

Part 3 of job 80 (docs and records), on `planwharf/complete-job-80b-part-3-docs-and-records`, based on `origin/main` at `9f11dbf` (tag `v0.2.371`). Job 80b (inline decision controls) is merged in two implementation parts. This record lists what merged, the current hashes of the captures, and what was not run. Jobs 80c–80d and job 82 remain deferred as specified in [80-look-chat.md](80-look-chat.md).

## Scope and merged PRs

Scope: Part 80b of [80-look-chat.md](80-look-chat.md) — orange inline decision boxes backed by recorded choices, fallback Yes/No and suggestion acceptance, custom answers, and delegation to the lead, with EN/IT strings, tests, and five synthetic captures under `docs/images/job80b/`.

| PR | Merge commit | Tag | Merged | Content |
| --- | --- | --- | --- | --- |
| `#410` (Part 1) | `fd46c46` | `v0.2.367` | 2026-12-25 | Inline decision projection, UI, EN/IT strings, and tests across 15 files; `git diff-tree --stat` gives 2714 insertions and 328 deletions. |
| `#412` (Part 2) | `f0d2020` (from `f29b9d9`) | `v0.2.369` | 2026-12-26 | Ported `native/Planwharf.Native.Tests/ChatDecisionScreenshotTests.cs` from `8a84fa6` and regenerated the five synthetic EN/IT captures under `docs/images/job80b/`; 6 files, 226 insertions, no deletions. |
| `#414` (follow-up) | `9f11dbf` (commit `25a1170`) | `v0.2.371` | 2026-12-27 | 5 files, 197 insertions and 20 deletions. The keyboard-test decision is removed only once it is answered. |

PR `#413` (`bf52b69`, tag `v0.2.370`) landed between Part 2 and Part 3. It is an unrelated fix (start the next part when already back on `main`).

## Current captures

SHA-256 hashes and byte sizes of `docs/images/job80b/*.png` on `origin/main` (`9f11dbf`), read directly with `sha256sum` and `ls -l`:

| File | SHA-256 | Bytes |
| --- | --- | ---: |
| `decisions-en-1920-error.png` | `885e328d9634ca4865a0c6309180b9b25528b3b03613f1614ac646e86caa1b2a` | 165784 |
| `decisions-en-1920.png` | `821ca32ef76fe3bf35957b43b3be8fb3326b8dda0513b330e89c45e7aae849f5` | 161077 |
| `decisions-en-900.png` | `a51f30d208266f470c3365c8450479516fc52b3e840def1a95f113fc7a201fdb` | 146267 |
| `decisions-it-1920.png` | `4480b5f85b503d519e1926ffa5a7e6a8750dd653bc338cedc2b155276db98659` | 161474 |
| `decisions-it-900.png` | `03234efa6f70162454e03452d5dec96846dd2bebdaad9d0e5c7b464e4f52d5cb` | 146871 |

The preserved branch `planwharf/prepare-job-80-s-specification-from-the-part-2` at `8a84fa6` remains untouched. It held older captures whose hashes are superseded by PR `#412`; do not treat them as current.

## Renumbering note

Older text on `8a84fa6` called the Factory assembly-line redesign job 81. It is now job 82: job 81 was moved up for local models on 20 December 2026.

## Part 3 docs and records checks

This part changes documentation only (`native/porting/jobs/80-look-chat.md`, `native/porting/jobs/80b-validation.md`, `docs/NEXT-WORK.md`, `docs/design/new-look/NEW-LOOK.md`). `git status --short` and `git diff --stat` confirmed exactly these four files changed, with no code/test files, Job 79 PNGs, or `docs/images/job80b/*.png` touched; `planwharf/prepare-job-80-s-specification-from-the-part-2` still resolves to `8a84fa6`.

The five `docs/images/job80b/*.png` SHA-256 hashes from a direct `sha256sum docs/images/job80b/*.png` rerun matched the table above and the hashes quoted in [80-look-chat.md](80-look-chat.md) exactly. A Markdown link sweep of the four changed files found two pre-existing broken relative links in `80-look-chat.md` (the `**Goal.**` line linking to `the new look` and `prototype.html` used `../../docs/...`, one `..` short from `native/porting/jobs/`); both were corrected to `../../../docs/...` and rechecked to resolve. No other broken links were found in the four files.

- Command: `PLANWHARF_CI_LOGS="$(mktemp -d)" node scripts/engineering/ci.cjs`
  Exit code: `0`.
  Summary: 468 `PASS` lines (syntax checks, `working-patch`/`staged-patch`/`pr-patch`, and the full `engine/*` and `scripts/engineering/*` test suites), 0 `FAIL` lines.
- Command: `git diff --check` (run separately against the three tracked modified files and, via `git add -N`, the new untracked file, then unstaged again before any commit)
  Exit code: `0` for both runs, before this paragraph's own edit; no whitespace errors reported.
  Final rerun after this paragraph was written (same method, to cover the edit itself): exit code `0` for both the three tracked files and the untracked file; no whitespace errors reported. No commit, push, or merge was made.

- Command: `git log --format="%h %ad %s" --date=short fd46c46~1..9f11dbf --first-parent`
  Exit code: `0`. Confirms the merge sequence `9f11dbf 2026-12-27`, `bf52b69 2026-12-26`, `f0d2020 2026-12-26`, `3e3c39b 2026-12-25`, `fd46c46 2026-12-25`, so the `#414` Merged value `2026-12-27` matches the merge commit date.
- Command: `git rev-parse --verify planwharf/prepare-job-80-s-specification-from-the-part-2`
  Exit code: `0`. Still resolves to `8a84fa6a3c9ecf3c0f62ff3ed5f0a8bac268f8cd`; the branch is reserved and unaltered.
- Command: `sha256sum docs/images/job80b/*.png` and `ls -l docs/images/job80b`
  Exit code: `0`. The five hashes and byte sizes in the "Current captures" table above match `origin/main` (`9f11dbf`) exactly.
- Command: `python3 .agents/check-updates.py`
  Exit code: `1`. This run returned `UNKNOWN: ecc-install.json: HTTPError: HTTP Error 403: rate limit exceeded` and `UNKNOWN: matt-pocock-install.json: HTTPError: HTTP Error 403: rate limit exceeded`; three retries gave the same result. This is a GitHub rate-limit condition on this machine, not a script defect, so it is recorded here as observed rather than as a pass.

## Not run

- Windows, macOS, and Linux GitHub CI and the owner manual desktop check cannot run locally and were not run in this docs-and-records part.
- Native AOT publish is outside this docs-only part and was not run.
- Job 79 PNGs and `docs/images/job80b/*.png` were not modified.
- No code or test files were changed.

## Deferred

- 80c — goal sidebar (next).
- 80d — Talk/Factory navigation and explicit start.
- Job 82 — Factory assembly line.
