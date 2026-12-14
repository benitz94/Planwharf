# Job 77c validation

Implemented on fix/phone-step-handovers, from refreshed origin/main
06a7864.

## Behavior

- RunningStep now carries the active sub-task id.
- A changed sub-task is reported as a handover, including Build-to-Verify and
  parallel Build transitions.
- A model change is reported as switched only when the sub-task id is stable.
- A new attempt is reported as restarted only when the sub-task id and model
  are stable.
- Legacy snapshots without both sub-task ids do not infer a switch or restart.
  A blank id counts as missing. An id such as `0` is a real id.
- The first look at a project remembers its step and does not alert. A later
  change still does. A poll with no running step, or a snapshot that fails,
  keeps that step, so the next real change still reports handover, switched,
  or restarted.
- Handover labels and plain alert text are available in English and Italian.
  An Italian restart uses the Italian sentence.
- This is a native-only Phone change; the retired JavaScript engine remains
  unchanged, so JavaScript parity cases for the new native transition are
  deferred rather than changing the JavaScript specification.

## Observed validation on Linux

- dotnet test native/Planwharf.Engine.Tests -c Release --filter FullyQualifiedName~PhoneTests --nologo
  passed: 28 tests, zero failures or skips.
- dotnet test native/Planwharf.Engine.Tests -c Release --nologo passed: 4,042
  tests, zero failures or skips.
- dotnet test native/Planwharf.Native.Tests -c Release --nologo passed: 592
  tests, zero failures or skips. The build reported two existing nullable
  warnings in CSharpEngineConnection.cs (lines 1138 and 1140).
- git diff --check passed.

## For the owner to check:

- GitHub CI on Windows, macOS and Linux.
- Push, pull request and merge, when desired.

## Recovery evidence — 14 December 2026, attempt-122

This section records the recovery run separately. The preceding implementation
description and validation results were recovered verbatim from the stash;
their full-suite claims were not rerun or independently verified in this slice.

### Provenance and recovery

- Assigned branch: `planwharf/after-committing-and-reviewing-the-exist`.
- Clean starting HEAD and recovery commit parent:
  `d1215ce9bc140184c9b92ca83468a6c432419976`, also the locally recorded
  `origin/main`. This recovery did not fetch or switch branches.
- Inspected `git show --no-patch --format=raw`, `git stash list`, the complete
  tracked diff against the first parent, and the third parent's tree and report.
- Source stash: `357a2d7e7be3a0aeb4482235b1a375140d72169a`, with subject
  `On fix/phone-step-handovers: Planwharf set these aside to start planwharf/after-committing-and-reviewing-the-exist`.
- First parent is the starting HEAD. Second parent
  `7c587db1c43bd06d9c40cd723a37086838886493` is the index snapshot, whose tree
  matches the first parent. Third parent
  `11649ceedd3e67a88b4d3709bb3a2268a324fd03` contains only this report, at blob
  `841254e3255084ec6dccab6e2de854fb4c7d14dc`.
- Recovered all six scoped files from those objects. Byte comparisons against
  their source blobs passed before adding this recovery section. The five
  tracked source files remain identical to the stash. This report preserves
  its historical content as an unchanged prefix.
- Restored tests in additions of 165, 178 and 153 lines, checking each working
  part before continuing. No job 77d implementation was added. Job 77b remains
  To do, dependent on job 78. Independent job 77c review is the next slice.
- The stash was retained; no pop, drop, reset, push or merge was performed.

### Observed checks in this recovery

- `python3 .agents/check-updates.py` completed with exit 0: upstream updates
  available for ECC security-review/accessibility and several Matt skills;
  no local differences reported. No updates installed.
- `dotnet test native/Planwharf.Engine.Tests -c Release --filter FullyQualifiedName~PhoneTests --nologo`
  passed after each test addition: 24, then 26, then 28 tests; zero failures or
  skips in every run. The recovered tests use isolated temporary stores and
  injected HTTP transports; no live Telegram or personal projects were used.
- `git diff --check` passed after recovery.

### Checks not run in this slice

- Full engine and native test suites, a separate PhoneVoiceTests run,
  independent review, live Telegram, and Windows/macOS tests were not run.
- GitHub CI on Windows, macOS and Linux, owner manual checks, publication and
  merging remain for later steps or the owner. The recovery does not claim
  final independent verification.
