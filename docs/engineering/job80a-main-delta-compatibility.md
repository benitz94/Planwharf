# Job 80a compatibility against newly refreshed `origin/main`

> **Superseding Part 1 overlay notice (`attempt-305`, `MT-64310202-5477-4c11-b8ff-2b4585f865d0-ST-04`):** The `attempt-297` and `attempt-298` sections and results recorded below apply **only** to the original `adae255` overlay patch (`SHA-256 79d39287b50208771bda7b821feaadad5069698d9012451b93cd7c3a8ff07f4f`, reconstructed Git tree `485fa2bc13f070f363b296549e3bc81eeeec62b1`). During the Part 1 spec/coexistence audit, `ST-01` (`attempt-302`) demonstrated two whitespace-handling edge-case defects in `ChatViews.cs` and added two unit tests in `ChatViewsTests.cs`. Those exact edits have been carried forward into the updated [job80a-main-delta-candidate.patch](job80a-main-delta-candidate.patch) (`SHA-256 7785033db0e2dd3ca33d5255414a6ed9e5f9d0937e7ed3621369fa6045c39cc1`, reconstructed Git tree `e4c80ec58d1c8d6dc61784e021b63e762f05cf21`). See the [Part 1 spec and coexistence audit (`MT-64310202-5477-4c11-b8ff-2b4585f865d0`, `attempt-302`–`attempt-305`)](#part-1-spec-and-coexistence-audit-mt-64310202-5477-4c11-b8ff-2b4585f865d0-attempt-302attempt-305) section below for current hashes and verification results.

Attempt `attempt-297` (`ST-01`, `MT-55abbdac-da24-4123-b81a-daa438d6676d-ST-01`) checks the existing job 80a candidate overlay against newly refreshed `origin/main`. The previous audit against `5e7c410` ([job80a-final-audit.md](job80a-final-audit.md)) remains historical completed work and is not repeated or relabeled here.

> **Overlay vs. assigned-branch ancestry:** This report validates a **patch-tested candidate overlay** reconstructed on pinned `origin/main` inside an isolated disposable clone. The assigned branch was **not** merged, rebased, reset, switched, or pushed; it still descends from `92b72a4` (32 commits behind `f83b72e`).

## Candidate and repository identity

| Item | Value |
| --- | --- |
| Planning-time `origin/main` | `f9e6d51a2ec35d00eecf4be4f452a0dd9b916015` |
| Previous audited pin | `5e7c410c41e7a5e61b6ff69d85a59db74b13a4d6` |
| **Pinned `origin/main` (this run)** | `f83b72e92a358654cc10321de5c54ed110b2f028` (11 commits beyond `5e7c410`, 32 beyond `92b72a4`) |
| Assigned branch | `planwharf/complete-independent-verification-of-pla` |
| Assigned `HEAD` | `4cda4b4099b14657dda57c63066b1aadbdfa4093` |
| Merge base of `HEAD` and pinned main | `92b72a4606a909306fff2abd1369c3ce5b01373c` |
| Worktrees | Single worktree at `/home/benito/Projects/planwharf` (`4cda4b4`) |
| Starting working tree status | Clean (no staged or unstaged changes) |
| Protected 80b ref | `planwharf/prepare-job-80-s-specification-from-the-part-2` at `8a84fa6a3c9ecf3c0f62ff3ed5f0a8bac268f8cd` (unchanged) |
| Historical patch | `engineering-logs/job80a-current-verification/current-main-compatibility/attempt-290/candidate.patch` |
| Historical patch SHA-256 | `79d39287b50208771bda7b821feaadad5069698d9012451b93cd7c3a8ff07f4f` (verified before use) |
| Reproducible candidate patch | [job80a-main-delta-candidate.patch](job80a-main-delta-candidate.patch) |
| Exported patch SHA-256 | `79d39287b50208771bda7b821feaadad5069698d9012451b93cd7c3a8ff07f4f` (`git diff --cached --full-index --binary`) |
| Reconstructed candidate Git tree | `485fa2bc13f070f363b296549e3bc81eeeec62b1` |
| Product or test changes made | None (no 80a defect demonstrated) |

All six overlay file hashes match `attempt-290` byte-for-byte:

- `native/Planwharf.Native/Core/ChatViews.cs` — `9234abb46e330de45d82c0f2a66f7f877ba50c700ad35e1071fa4c18becef408`
- `native/Planwharf.Native/MainWindow.Chat.cs` — `08200a88d1983402a43243bd29659952936829c7819b5599cd7e253966cefcae`
- `native/Planwharf.Native.Tests/ChatViewsTests.cs` — `7110041074d61c195e6e3d75248e4f95676bce40824596b21ba3ff3e2b1ae222`
- `native/Planwharf.Native.Tests/ChatCrewTests.cs` — `71867b8c5a7bed092fd2721d36a90acca19a36208fcda706d75351daa6d22037`
- `native/Planwharf.Native.Tests/ChatCrewScreenshotTests.cs` — `85018ea1adcb4c6cd4c1f0ac17809afb505392e607231caa03b3d57397dbe6bb`
- `native/Planwharf.Native.Tests/ChatCrewDecisionCoexistenceTests.cs` — `dbbcb45d1fb7933e079540b10bb9b5eed48d98423e5c231b6dc31799b8d4bfc9`

The one-time refresh (`git fetch origin main`) moved `origin/main` from `f9e6d51` to `f83b72e`. Pin `f83b72e92a358654cc10321de5c54ed110b2f028` for downstream parts (`ST-02` and `ST-03`).

## Delta inspection (`5e7c410..f83b72e`)

The delta spans 11 commits (PRs #393–#396) and 26 files (`+1153/-71`):

- **Zero changes** in `native/Planwharf.Native/` (including `ChatViews.cs` and `MainWindow.Chat.cs`).
- Engine changes (12 files): `ActivityEvidence.cs`, `ActivitySessions.cs`, `Autonomy.cs`, `CheckOutcomes.cs`, `Execution.cs`, `Orchestrator.Autonomy.cs`, `Orchestrator.GoalSplitting.cs`, `Orchestrator.cs`, `ProjectChecks.cs`, `ProjectPrerequisites.cs`, `ProjectTestSuites.cs` (new), `StepOutcomes.cs`.
- Engine test changes (9 files): `AntigravityCheckEvidenceTests.cs` (new), `AutonomyTests.cs`, `CheckOutcomesTests.cs`, `ExecutionTests.cs`, `OrchestratorAutonomyTests.cs`, `OrchestratorGoalSplittingTests.cs`, `ProjectChecksTests.cs`, `ProjectTestSuitesTests.cs` (new), `SavedOutcomesTests.cs`.
- Native test changes (5 files, none of the four 80a chat crew files):
  - `CSharpEngineConnectionTests.cs` (`CSharpEngineStartDiaryTests`) and `LogsEndToEndTests.cs` now stub `ReadAccount = _ => Task.FromResult<ProviderAccounts.AccountMetadata?>(null)` so those two previously timing-out 30-second tests do not probe slow installed provider CLIs.
  - `ChatSectionScreenshotTests.cs` and `LogsScreenshotTests.cs` now write to `AppContext.BaseDirectory/docs-shots` unless `PLANWHARF_CAPTURE_DOCS=1`.
  - `EngineRoutesTests.cs` adds synchronization before cancelling concurrent update-check callers.

### Compatibility against the 80a contract

1. **Historical attribution and event projection (`ChatViews.cs`):**
   - `Execution.cs` changes `CommandEvidence` (merging `CodexCheckEvidence`/`AntigravityCheckEvidence`), `ResultCheckOutcomes` (adding `checksReadAgain = 3` for Antigravity/Codex logs with unmet checks), and appending `ownEntries` from `mega["ownRun"]` when computing `megaChecks` for `COMPLETE` megatasks.
   - `Event(...)`, `Launch(...)`, `Collect(...)`, and `Reassign(...)` record shapes are unchanged. Timeline fields (`id`, `projectId`, `type`, `summary`, `reference`, `createdAt`, `key`) and result attribution fields (`assignedModelId`, `provider`, `cli`, `attemptId`, `resultId`, `megaTaskId`, `projectId`, `status`, `summary`) are untouched.
   - `ActivitySessions.cs` caches finished-step events and technical evidence via `ReadOnce` with `DeepClone()`. `StepOutcomes.cs` caches `ReadStepOutcomes` / `SavedSummary` until file metadata changes, returning `DeepClone()` copies. Neither mutates `execution.timeline` or `execution.results`.
2. **Decision-card coexistence:**
   - `Orchestrator.Autonomy.cs`, `Orchestrator.GoalSplitting.cs`, and `Orchestrator.cs` do not change `execution.decisions` shapes or `AnswerDecisionAsync` routing.
   - `NoteOwnRun` / `ReadUnmetChecksAgain` emit project `Note(...)` entries (not `SUBTASK_*` timeline events) and set `mega["ownRun"]` / `mega["ownRunTried"]`, leaving `mega["status"]`, `mega["completedAt"]`, and existing decision controls unchanged.
   - `ProjectChecks.OwnNodeTests` and `ProjectTestSuites` exclude git-ignored copies (such as archived validation copies) when running `node --test` and `pytest`, and add `dotnet test` / `pytest` / `unittest` suite discovery. They do not alter `ChatViews.Thread` or decision controls.
3. **TeamRead, project-switch, thread-fold, draft, and focus behavior (`MainWindow.Chat.cs`):**
   - `attempt-290/candidate.patch` applied cleanly with `git apply --check --index` and zero conflicts.
   - The candidate retains `TeamRead`, full `draft`/`thinking` content in `threadSig`, `Strings.CurrentLanguage`, `CrewGroupItem` signature entries, `BringIntoViewOnFocusChange = false` focus restoration, and upstream project-switch and thread-fold handling.

No 80a defect was demonstrated, so no product or test file was edited.

## Isolation

All commands ran in a disposable standalone clone under `engineering-logs/job80a-main-delta/compatibility/attempt-297/candidate`:

- Cloned via `git clone --quiet --no-hardlinks --no-checkout`, with no `.git/objects/info/alternates`.
- `origin` and push URLs disabled to `file://<attempt>/no-remote` (nonexistent path).
- Detached `HEAD` and `refs/remotes/origin/main` both pinned to `f83b72e92a358654cc10321de5c54ed110b2f028`.
- `run.sh` clears the environment (`env -i`), uses the restricted `PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin` (excluding `~/.local/bin` and agent tool directories so real provider CLIs cannot be discovered or dispatched), sets `GIT_CEILING_DIRECTORIES`, `GIT_CONFIG_NOSYSTEM=1`, `GIT_CONFIG_GLOBAL=/dev/null`, `GIT_TERMINAL_PROMPT=0`, and isolates `HOME`, `XDG_*`, `TMPDIR`/`TMP`/`TEMP`, `PLANWHARF_DATA`, `DOTNET_CLI_HOME`, `DOTNET_BUNDLE_EXTRACT_BASE_DIR`, and `NUGET_HTTP_CACHE_PATH` under `attempt-297/state/`. `NUGET_PACKAGES` used the existing read-only cache (`~/.nuget/packages`).
- **Expected Git-discovery failure assertion:** `attempt-297/state/.git` points to `no-git`, and `run.sh` and `verify-patch.sh` assert that `git -C "$state/tmp" rev-parse --git-dir` exits nonzero (observed exit `128`).
- **Note for `ST-02`:** Because `attempt-297/state/tmp` sits physically under the repository directory, it is sufficient for the native build and focused `Chat*` tests run here, but `node scripts/engineering/ci.cjs` (`app-updates.test.cjs`) walks parent directories directly on disk for `.git` (as established in attempts 276 and 296). `ST-02` should use a physically external temp directory outside every Git repository for the full gate.

## Commands and observed results

| Command | Exit | Observed result |
| --- | ---: | --- |
| `python3 .agents/check-updates.py` | 0 | Upstream updates available for ECC (`security-review`, `accessibility`) and 21 Matt Pocock skills; no local differences; nothing installed. |
| `bash engineering-logs/job80a-main-delta/compatibility/attempt-297/setup.sh` | 0 | Verified `attempt-290/candidate.patch` SHA-256 (`79d39287…`), created standalone clone at `f83b72e`, applied patch cleanly to tree `485fa2bc13f070f363b296549e3bc81eeeec62b1`. |
| `bash engineering-logs/job80a-main-delta/compatibility/attempt-297/run.sh diff-check git diff --cached --check` | 0 | Clean; zero whitespace errors. |
| `bash engineering-logs/job80a-main-delta/compatibility/attempt-297/run.sh build dotnet build native/Planwharf.Native` | 0 | Build succeeded, 0 warnings, 0 errors (14.09 s). |
| `bash engineering-logs/job80a-main-delta/compatibility/attempt-297/run.sh focused dotnet test native/Planwharf.Native.Tests --filter "FullyQualifiedName~ChatViewsTests\|FullyQualifiedName~ChatCrewTests\|FullyQualifiedName~ChatCrewScreenshotTests\|FullyQualifiedName~ChatCrewDecisionCoexistenceTests" --results-directory "$PWD/engineering-logs/job80a-main-delta/compatibility/attempt-297/results" --logger "trx;LogFileName=focused.trx"` | 0 | 124 passed, 0 failed, 0 skipped (4 s): `ChatViewsTests` 101, `ChatCrewTests` 11, `ChatCrewScreenshotTests` 2, `ChatCrewDecisionCoexistenceTests` 10. |
| `bash engineering-logs/job80a-main-delta/compatibility/attempt-297/run.sh upstream dotnet test native/Planwharf.Native.Tests --no-build --filter "FullyQualifiedName~ProjectSwitchTests\|FullyQualifiedName~ThreadFoldsTests\|FullyQualifiedName~QuietReadsTests" --results-directory "$PWD/engineering-logs/job80a-main-delta/compatibility/attempt-297/results" --logger "trx;LogFileName=upstream.trx"` | 0 | 12 passed, 0 failed, 0 skipped (4 s): `ProjectSwitchTests` 2, `QuietReadsTests` 6, `ThreadFoldsTests` 4. |
| `bash engineering-logs/job80a-main-delta/compatibility/attempt-297/verify-patch.sh` | 0 | Fresh index replay of `docs/engineering/job80a-main-delta-candidate.patch` onto `f83b72e` reproduced exact tree `485fa2bc13f070f363b296549e3bc81eeeec62b1`, SHA-256 `79d39287…`, and temp Git-discovery exit `128`. |

## Owner checkout preservation

`owner-after-*.txt` matched `owner-before-*.txt` for branch, `HEAD`, worktrees, staged diff, protected 80b ref (`8a84fa6a3c9ecf3c0f62ff3ed5f0a8bac268f8cd`), and pinned `origin/main` (`f83b72e92a358654cc10321de5c54ed110b2f028`). The only new files in the owner checkout are this report and `docs/engineering/job80a-main-delta-candidate.patch` (plus ignored evidence under `engineering-logs/job80a-main-delta/compatibility/attempt-297/`). Historical evidence, progress documents, and `.planwharf/plan.md` were untouched.

## Not run in `ST-01`

Left for `ST-02`, `ST-03`, and the owner:

- Full `dotnet test native/Planwharf.Native.Tests`, `dotnet test native/Planwharf.Engine.Tests`, and `node scripts/engineering/ci.cjs` on the `f83b72e` candidate (and pristine baseline comparison).
- Fresh synthetic EN/IT screenshot capture and visual inspection (`docs/images/job80a/main-delta`).
- Updates to `docs/NEXT-WORK.md`, `docs/BUILT-WITH-PLANWHARF.md`, `native/porting/jobs/80a-validation.md`, `.planwharf/plan.md`, and the local commit.
- Branch integration onto `origin/main`, GitHub-hosted CI on Windows/Linux/macOS, Native AOT publish, desktop screen-reader/accessibility checks, and owner manual desktop check.
- Push, pull request, or merge.

---

## Part 1 spec and coexistence audit (`MT-64310202-5477-4c11-b8ff-2b4585f865d0`, `attempt-302`–`attempt-305`)

Branch: `planwharf/complete-independent-verification-of-pla-part-1` (base `HEAD` and `origin/main` pinned at `f83b72e92a358654cc10321de5c54ed110b2f028`; protected 80b ref `planwharf/prepare-job-80-s-specification-from-the-part-2` untouched at `8a84fa6a3c9ecf3c0f62ff3ed5f0a8bac268f8cd`; `adae255` remains `adae255f687ecaeae25e6cf8c7335d388c347403`). No merge, rebase, reset, branch switch, push, PR, or release action was performed.

> **Scope of prior `attempt-297`/`attempt-298` results:** Every result recorded in the `attempt-297` sections above and in `adae255:docs/engineering/job80a-main-delta-gate.md` (`attempt-298`: diff-check, build, focused 124/124, native-full 857/857, engine-full 4,320/4,320, engineering CI 466/466, and 8 EN/IT PNGs under `docs/images/job80a/main-delta/attempt-298/`) applies **only** to the original `79d39287b50208771bda7b821feaadad5069698d9012451b93cd7c3a8ff07f4f` / Git tree `485fa2bc13f070f363b296549e3bc81eeeec62b1` overlay. Historical failures remain preserved as originally recorded: `attempt-276` (six populated-parent JS scripts failing on both candidate and baseline: `app-updates`, `continue-after-stop`, `crew-split`, `plan-file-verify`, `plan-file`, `rehearsal-big-port`), `attempt-289` (two native 30s timeouts on `f8b2280`), and `attempt-296` (those two 30s cases on `5e7c410` with inherited `PATH`).

### Findings from `ST-01`–`ST-03`

- **`ST-01` (`attempt-302`, `ChatViews.cs` / `ChatViewsTests.cs`):** Demonstrated and fixed two whitespace-handling edge-case defects on top of the `adae255` overlay (`485fa2bc13f070f363b296549e3bc81eeeec62b1`), and added two cross-platform unit tests:
  1. Whitespace-only `EventId` values (e.g., `"   "`, `"\t"`) anchored `GroupKey` as `crew:p:   ` instead of normalizing to `""` and falling back to the idless anchor (`crew:<projectId>:<ms>:<EventType>:<index>`).
  2. Whitespace-only `projectId`, `megaTaskId`, `subTaskId`, `resultId`, and `attemptId` values were treated as non-empty in `CrewActor`, `InScope`, and result/dispatch matching instead of being trimmed and treated as absent (causing blank-id mismatches and collisions).
  - Fix carried forward in `ChatViews.cs`: added `static string Id(JsonNode? node) => S(node).Trim();`, trimmed `scopeProjectId` and ID lookups consistently across `CrewActor` / `InScope` / `resultId` / `attemptId` / `dispatch` matching, and passed `Id(e["id"])` to `CrewActivityEntry`.
  - Tests carried forward in `ChatViewsTests.cs`: `Whitespace_only_event_ids_use_the_idless_group_key_anchor` and `Whitespace_only_scope_and_link_ids_are_treated_as_absent_in_actor_resolution`.
  - Red check confirmed during `ST-04`: running both new tests against the unmodified `adae255` `ChatViews.cs` (`485fa2bc...`) exited `1` with **2 failed, 0 passed** (`Expected: "" / Actual: "   "`, and `Expected: [("Opus 5.5", "claude"), ("ChatGPT", "codex"), ("Opus 5.5", "claude")] / Actual: [("Crew member", ""), ("Grok 4.7", "grok"), ("Crew member", "")]`).
- **`ST-02` (`attempt-303`, `MainWindow.Chat.cs` / `ChatCrewTests.cs`):** Zero 80a defects demonstrated; no files modified. Confirmed `ChatCrewTests` 11/11 passed under `env -i` with restricted `PATH` in an isolated clone, and read-only checked `MainWindow.cs` line 40 (initial composer watermark) and `Strings.cs` (8 EN/IT keys).
- **`ST-03` (`attempt-304`, `ChatCrewDecisionCoexistenceTests.cs`):** Zero 80a defects demonstrated; no files modified. Verified 80b/80c/80d/81 remain deferred while existing decision controls coexist cleanly across `STOPPED`, `READY_FOR_APPROVAL`, `CHECKING`, `COMPLETE`, and `RUNNING` states, same decision ID across two projects, keyboard submission, `ScrollViewer` bounds, whitespace trimming, post-answer refresh, and preserved crew expansion/count. Confirmed `ChatCrewDecisionCoexistenceTests` 10/10 passed (observed exit `0`) under `env -i` with restricted `PATH` in an isolated clone.

### Updated candidate patch identity (`ST-04`, `attempt-305`)

The full `adae255` 6-file overlay plus `ST-01`'s exact `ChatViews.cs` and `ChatViewsTests.cs` edits were applied in an isolated disposable clone outside every Git repository (`/tmp/pw-80a-reconcile-wdaqww8c/repo`, detached `f83b72e92a358654cc10321de5c54ed110b2f028`, disabled remotes) and exported via `git diff --cached --full-index --binary`. The working-tree partial overlay edits to `ChatViews.cs` and `ChatViewsTests.cs` were then restored back to `f83b72e` via `git checkout -- ...` so the main checkout remains clean with respect to its patch-overlay design.

| Item | Value |
| --- | --- |
| Base `origin/main` | `f83b72e92a358654cc10321de5c54ed110b2f028` |
| Previous `adae255` patch SHA-256 / tree | `79d39287b50208771bda7b821feaadad5069698d9012451b93cd7c3a8ff07f4f` / `485fa2bc13f070f363b296549e3bc81eeeec62b1` |
| **Updated patch SHA-256** | `7785033db0e2dd3ca33d5255414a6ed9e5f9d0937e7ed3621369fa6045c39cc1` (`57409` bytes) |
| **Updated reconstructed Git tree** | `e4c80ec58d1c8d6dc61784e021b63e762f05cf21` (verified by fresh-index replay onto `f83b72e`) |
| What changed vs. `adae255` overlay | Only `ChatViews.cs` (`Id()` whitespace normalization) and `ChatViewsTests.cs` (2 new unit tests) |
| Protected 80b ref | `planwharf/prepare-job-80-s-specification-from-the-part-2` at `8a84fa6a3c9ecf3c0f62ff3ed5f0a8bac268f8cd` (unchanged) |

Overlay file SHA-256 hashes (reconstructed from the updated patch on `f83b72e`):

- `native/Planwharf.Native/Core/ChatViews.cs` — `867dab4099a66cd82cc932aa5376ae4a8a3b9ea7ae37f36a52cd041e8253bdea` (updated by `ST-01`)
- `native/Planwharf.Native/MainWindow.Chat.cs` — `08200a88d1983402a43243bd29659952936829c7819b5599cd7e253966cefcae` (unchanged vs. `attempt-290`/`attempt-297`)
- `native/Planwharf.Native.Tests/ChatViewsTests.cs` — `5cc6f8d4deebe05815aea7d9d28fa62afbc47cfa89d352934509dc183542474c` (updated by `ST-01`)
- `native/Planwharf.Native.Tests/ChatCrewTests.cs` — `71867b8c5a7bed092fd2721d36a90acca19a36208fcda706d75351daa6d22037` (unchanged vs. `attempt-290`/`attempt-297`)
- `native/Planwharf.Native.Tests/ChatCrewScreenshotTests.cs` — `85018ea1adcb4c6cd4c1f0ac17809afb505392e607231caa03b3d57397dbe6bb` (unchanged vs. `attempt-290`/`attempt-297`)
- `native/Planwharf.Native.Tests/ChatCrewDecisionCoexistenceTests.cs` — `dbbcb45d1fb7933e079540b10bb9b5eed48d98423e5c231b6dc31799b8d4bfc9` (unchanged vs. `attempt-290`/`attempt-297`)

### `ST-04` (`attempt-305`) isolation and observed results

All verification commands ran inside `/tmp/pw-80a-reconcile-wdaqww8c/repo` (external `mktemp -d`, detached `f83b72e`, disabled `origin` URLs set to `file:///tmp/pw-80a-reconcile-wdaqww8c/no-remote`, `git -C /tmp/pw-80a-reconcile-wdaqww8c rev-parse --git-dir` exited `128`), under `env -i` with restricted `PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin` (excluding `~/.local/bin` and agent tool dirs), `GIT_CEILING_DIRECTORIES=/tmp/pw-80a-reconcile-wdaqww8c`, `GIT_CONFIG_NOSYSTEM=1`, `GIT_CONFIG_GLOBAL=/dev/null`, `GIT_TERMINAL_PROMPT=0`, isolated `HOME`/`XDG_*`/`TMPDIR`/`TMP`/`TEMP`/`PLANWHARF_DATA`/`DOTNET_CLI_HOME`/`DOTNET_BUNDLE_EXTRACT_BASE_DIR`/`NUGET_HTTP_CACHE_PATH`, and `NUGET_PACKAGES=/home/benito/.nuget/packages`.

| Check | Exit | Observed result |
| --- | ---: | --- |
| `python3 .agents/check-updates.py` | 0 | Upstream updates available for ECC (`security-review`, `accessibility`) and 21 Matt Pocock skills; nothing installed. |
| External temp Git-discovery assertion (`git -C /tmp/pw-80a-reconcile-wdaqww8c rev-parse --git-dir`) | 128 | Expected nonzero exit confirming disposable clone root is outside every Git repository. |
| Red check: 2 new `ST-01` tests on unmodified `adae255` `ChatViews.cs` (`485fa2bc...`) | 1 | Expected failure: Failed `2`, Passed `0`, Skipped `0`, Total `2` (42 ms). |
| Patch export + fresh-index replay onto `f83b72e` | 0 | SHA-256 `7785033db0e2dd3ca33d5255414a6ed9e5f9d0937e7ed3621369fa6045c39cc1`; replay reproduced exact tree `e4c80ec58d1c8d6dc61784e021b63e762f05cf21`. |
| `git -C /tmp/pw-80a-reconcile-wdaqww8c/repo diff --cached --check` | 0 | Clean; zero whitespace errors in the staged 6-file overlay. |
| `dotnet build /tmp/pw-80a-reconcile-wdaqww8c/repo/native/Planwharf.Native` (`env -i`) | 0 | Build succeeded, `0` warnings, `0` errors (3.31 s). |
| Focused 80a tests (`ChatViewsTests\|ChatCrewTests\|ChatCrewScreenshotTests\|ChatCrewDecisionCoexistenceTests`, `env -i`) | 0 | Passed `126`, Failed `0`, Skipped `0`, Total `126` (4 s; +2 new `ChatViewsTests` cases vs. `attempt-297`/`298`). |
| Upstream chat tests (`ProjectSwitchTests\|ThreadFoldsTests\|QuietReadsTests`, `--no-build`, `env -i`) | 0 | Passed `12`, Failed `0`, Skipped `0`, Total `12` (4 s). |
| Full native suite (`dotnet test .../native/Planwharf.Native.Tests --no-build`, `env -i`) | 0 | Passed `859`, Failed `0`, Skipped `0`, Total `859` (1 m 4 s; +2 vs. `attempt-298`). |
| Full engine suite (`dotnet test .../native/Planwharf.Engine.Tests`, `env -i`) | 0 | Passed `4,320`, Failed `0`, Skipped `0`, Total `4,320` (1 m 11 s). |
| `native/Planwharf.Engine/Strings.cs` read-only check | 0 | All 8 required EN/IT pairs from `native/porting/jobs/80-look-chat.md` present (EN lines `1093`–`1100`, IT lines `1198`–`1205`). |

### Not run in Part 1 (`ST-04` / `attempt-305`)

- `ST-05` independent verification of this reconciled Part 1 overlay and report (and final `ST-04` verifier gate on `f83b72e` with updated patch `7785033d...` / tree `e4c80ec5...`).
- `node scripts/engineering/ci.cjs` on the updated `7785033d...` / `e4c80ec5...` overlay (last recorded in `attempt-298` only for `79d39287...` / `485fa2bc...`).
- Fresh EN/IT screenshot capture and visual inspection on the updated `7785033d...` / `e4c80ec5...` overlay (only `ChatViews.cs` whitespace-ID handling and `ChatViewsTests.cs` changed; last capture was `attempt-298` for `79d39287...` / `485fa2bc...`).
- Branch integration onto `origin/main`.
- GitHub-hosted CI on Windows, Linux, and macOS.
- Native AOT publish / trim checks.
- Screen-reader / assistive-technology verification.
- Owner manual desktop check.
- Push, pull request, or merge.
