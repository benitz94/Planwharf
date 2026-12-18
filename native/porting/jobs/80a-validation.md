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
