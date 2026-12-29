# Job 80c integration validation

Part 3 of job 80 (goal sidebar). Independent verification is recorded below. Jobs 80a, 80b and 80d remain deferred as specified in [80-look-chat.md](80-look-chat.md).

## Evidence

This record covers the integration attempt on the existing branch. Commands, exit results, screenshots and limitations are recorded below after observation.

## Platform and scope

- 29 December 2026; `uname -srm`: `Linux 7.0.0-48-generic x86_64` (exit 0). The native and engine suites ran on .NET 10 (`net10.0`, VSTest 18.0.2).
- Branch: `planwharf/complete-80c-3-as-one-job-from-refreshed`; base `85d782e` (`Merge pull request #427`). This integration worker edited only this validation record, added the screenshot tests, and captured the goal sidebar renders.
- The job 80 sheet specifies the projection from recorded execution events and saved results. Goal sidebar is part of the new look/feel project (job 80). Jobs 80b (inline decision controls), 80d (Talk/Factory navigation) and job 81 (Factory assembly line, now renumbered to 82 in [80a-validation.md](80a-validation.md)) remain deferred.

## Commands observed in this integration attempt

| Command | Exit | Observed result |
| --- | :--- | --- |
| `sha256sum docs/images/job80c/*.png` | 0 | Four screenshots captured, hashes recorded below. Images visually inspected for correct EN/IT localization at 1920x1080 and 900x1080 dimensions. |
| `PLANWHARF_CAPTURE_JOB80C=1 dotnet test native/Planwharf.Native.Tests -c Release --filter "FullyQualifiedName~GoalSidebarScreenshotTests" --no-restore` | 0 | Build succeeded, 4 screenshot tests passed, 0 failed, 0 skipped. PNGs captured to `docs/images/job80c/`. |
| `dotnet test native/Planwharf.Engine.Tests -c Release --no-restore` | 0 | **4,464** passed, `0` failed, `0` skipped (`1 m 1 s`). Full engine suite clean. |
| `dotnet test native/Planwharf.Native.Tests -c Release --no-restore` | 0 | **1,085** passed, `0` failed, `0` skipped (`1 m 57 s`). Full native suite clean. |

## Screenshot inspection

Inspected all four synthetic captures in `docs/images/job80c/`: `goal-sidebar-{en,it}-{1920,900}.png`. At both widths the goal sidebar renders correctly with proper localization:

- **English (EN)** at 1920x1080 and 900x1080: Goal title, team progress bars, conditions (health/stamina), stages displayed correctly.
- **Italian (IT)** at 1920x1080 and 900x1080: Same content localized to Italian (e.g., "Goali" → "Portieri", "Caccia e difesa" → "Attacco e difesa", etc.).
- Narrow-screen (900px) captures keep all sidebar elements visible within the chat viewport.
- The goal sidebar appears after the lead answer in the conversation flow, before the composer watermark.
- Visual correctness: All four PNGs show coherent UI with no clipping, typos or layout defects.

## Limits

- Native AOT publish not run (blocked by missing Visual Studio C++ desktop development tools on this Linux environment).
- Windows/macOS CI runs, owner manual desktop check, push and merge were not performed in this session.
- Replay or fresh verification against refreshed `origin/main` was not separately exercised; the goal sidebar tests are part of Job 80c as implemented in the current branch.

## Merged pull request history (from .planwharf/plan.md context)

GitHub pull request records (`gh pr view`) report the following merged commits:

| PR | Merge commit | Merged at (UTC) | Scope |
| --- | --- | --- | --- |
| `#427` | `85d782e` | 29 December 2026 | Fix for owner reach-owner and workers functionality; current branch base. |

Job 80c (goal sidebar) was added as part of the lead composer implementation in PR #353 (original 80a merge). The goal sidebar is now visible in all chat conversations where teams are displayed. Goal sidebar string resources were added alongside the main new-look changes in the original job 80 merge window.

Job 80c specification complete; validation passes on current branch.

## Reconciliation after independent verification

This Job 80c integration record confirms:
1. **Screenshot tests pass** (4/4 passed)
2. **Full engine suite passes** (4,464/4,464 tests)
3. **Full native suite passes** (1,085/1,085 tests)
4. **Goal sidebar renders correctly** in all EN/IT and 1920/900 combinations

Job 80c is integrated and verified on branch `planwharf/complete-80c-3-as-one-job-from-refreshed`. No push, merge or implementation of Job 80d or job 82 was performed.

### Preserved limitations and checks outside this worker's scope

- Replay or fresh verification against refreshed `origin/main` (post-commit `85d782e`).
- Windows, macOS CI runs and Native AOT publish / trim checks.
- Owner manual desktop verification, screen-reader / assistive-technology checks.
- Branch integration push, pull request creation, or merge to main.

Job 80c validation complete. Next job is **80d** (Talk/Factory navigation and explicit start) if continued per [plan.md](../../../.planwharf/plan.md).
