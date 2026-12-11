# Job 60 repair baseline

This report records fresh inspection and reproduction for PR #291 on
`fix/pr-fix-in-background`. It does not replace the historical Job 60 reports.
Only observed command results count as current verification.

## Scope and method

- Read the project instructions, work plan, Job 60 reports, and the
  `diagnosing-bugs` skill before diagnosis.
- Preserve the checkout, personal notebooks, and earlier raw evidence.
- Use the full Engine and Native test projects as the reproduction loops.
- Keep owner acceptance pending until the owner performs the live trial.

## Fresh observations

Inspected on 2026-12-10 on Linux with .NET SDK 10.0.115. At the start of this
slice, `git branch --show-current` returned `fix/pr-fix-in-background`,
`git rev-parse HEAD` returned `e80c82695f8867113fe9feeb011a61ab479511ca`,
and `git status --short` returned no entries. These identify only the local
checkout. A fresh PR head SHA could not be retrieved, so equivalence with the
remote PR head is **unknown**.

### PR feedback and skill updates

The existing `gh` CLI was tried against `benitz94/Planwharf`:

| Command | Exit | Observed result |
| --- | ---: | --- |
| `gh pr view 291 --repo benitz94/Planwharf --json number,title,url,headRefOid,headRefName,baseRefName,state,comments,reviews` | 1 | `error connecting to api.github.com` |
| `gh api repos/benitz94/Planwharf/issues/291/comments --paginate` | 1 | `error connecting to api.github.com` |
| `gh api repos/benitz94/Planwharf/pulls/291/comments --paginate` | 1 | `error connecting to api.github.com` |
| `gh api repos/benitz94/Planwharf/pulls/291/reviews --paginate` | 1 | `error connecting to api.github.com` |

An initial `gh pr view` invocation also included unsupported `baseRefOid` and
exited 1 with an unknown-field error; the corrected invocation above reached
the connection failure. No issue comment, review comment, review, metadata or
fresh head SHA was obtained. No claim about the precise PR feedback or the
reported eleven failures can be made from GitHub in this environment.

`python3 .agents/check-updates.py` exited 1. Both ECC and Matt Pocock manifests
were `UNKNOWN` because DNS resolution returned `[Errno -3] Temporary failure
in name resolution`. Available upstream changes and local differences remain
unknown; no update was installed.

### Runtime reproduction

| Command | Exit | Observed result |
| --- | ---: | --- |
| `dotnet test native/Planwharf.Native.Tests` | 1 | Before restore, `System.IO.IOException: Read-only file system : '/home/benito/.dotnet'` during CLI first-time setup. |
| `DOTNET_CLI_HOME=/tmp/planwharf-job60-dotnet XDG_RUNTIME_DIR=/tmp TMPDIR=/tmp DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 dotnet test native/Planwharf.Native.Tests` | 1 | Stopped after `Determining projects to restore...`; no tests listed. |
| `DOTNET_CLI_HOME=/tmp/planwharf-job60-dotnet XDG_RUNTIME_DIR=/tmp TMPDIR=/tmp DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 dotnet test native/Planwharf.Engine.Tests` | 1 | Stopped after `Determining projects to restore...`; no tests listed. |
| `DOTNET_CLI_HOME=/tmp/planwharf-job60-dotnet XDG_RUNTIME_DIR=/tmp TMPDIR=/tmp MSBUILDDISABLENODEREUSE=1 dotnet test native/Planwharf.Native.Tests -m:1 /nodeReuse:false --verbosity normal` | 1 | Restore ended with 12 errors: `NU1301: Unable to load the service index for source https://api.nuget.org/v3/index.json` and `Permission denied (api.nuget.org:443)` for Native and Native.Tests, plus `NU1900` vulnerability-data errors treated as errors for Engine and FakeCli. No test case ran. |

The first-run workaround wrote SDK state under `/tmp`; it did not alter a
project file. `dotnet --info` exited 0 and identified SDK 10.0.115. An explicit
`dotnet restore native/Planwharf.Native.Tests/Planwharf.Native.Tests.csproj
--verbosity normal` exited 1 during restore with zero MSBuild diagnostics. A
single-node attempt exposed the NuGet connection error above. No NuGet package
cache existed at `/home/benito/.nuget/packages` when inspected. A `--no-restore`
test invocation exited 0 with no test summary and absent assets; it is **not**
evidence that any test ran or passed.

No current Job 60 failing case name, assertion, or stack trace was produced.
The eleven reported cases therefore **cannot be reconciled with runtime
failures yet**. They must be run after packages are available.

### Eleven-case source inventory and ownership

The historical `job60-diagnosis.md` report identified eleven cases in
`Job60ReproductionTests.cs` but explicitly recorded that it could not execute
them. Current source inspection confirms the same test names and case counts:

| Cases | Test and intended check | Repair ownership |
| ---: | --- | --- |
| 4 | `Failed_git_inspection_must_prevent_publication`: `status`, `diff`, `grep`, `rev-parse` command failures must prevent a push. | Engine `PrCheck.FinishFix` command-result handling; native test fixture invokes it. |
| 1 | `Failed_initial_head_read_must_prevent_preparation`: failed HEAD read must prevent worktree preparation. | Engine `PrCheck.PrepareWorktree`; native test fixture invokes it. |
| 5 | `Unsuccessful_worker_must_not_push_or_report_fixed`: missing completion, malformed exit, nonzero exit, failed result, wrong attempt identity. | Engine orchestration, Runner completion and panel outcome; native fixture supplies fake worker/command evidence. |
| 1 | `Runner_launch_preserves_model_folder_and_completion_paths`: positive launch-boundary control. | Engine Runner contract; native fixture assertion. |

The name “eleven failing tests” is the task's report, **not** an observed count.
The older diagnosis predicted ten red cases and one passing control from source
inspection. Current source still needs execution before asserting either count.
The native `Job60EndToEndTests` separately cover publication, worker failure,
stop, and rejected push through the native route and FakeCli with a disposable
local Git remote. Their actual runtime status is likewise unknown.

Native ownership includes route-to-orchestrator wiring, child process launch,
fixture portability and end-to-end GET panel assertions. Engine ownership
includes PR identity and branch validation, Git command failure handling,
worker completion correlation, publication, retained recovery worktrees and
panel outcome state. The Native.Tests project file contains a
`CopyJob60Processes` build target for native and FakeCli outputs; both test
projects reference `Microsoft.NET.Test.Sdk` and xUnit packages. **No shared
build-file defect was demonstrated.** The integrator should assess build-file
changes only after restore and test execution are possible.

## Handoff

Retrieve PR #291 metadata, issue comments, review comments and reviews when
the GitHub API is reachable, then compare its fresh `headRefOid` with local
HEAD. Restore the .NET dependencies in a permitted environment and run both
full test commands. Capture case names, assertions, stack traces and exit codes
before repairing the eleven-case inventory. Do not mark the historical
predictions as current failures or owner acceptance as complete.
