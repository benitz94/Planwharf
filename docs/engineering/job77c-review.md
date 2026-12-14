# Job 77c review

Verdict: **passes after one correction**. Job 77d may start from commit
`fb39dd806e6d8ce2206d817035bb4f30d4baa10e` or a later one.

## Commits

| Role | Commit |
| --- | --- |
| Reviewed: recovered job 77c | `1065b4a0e71ef81cd93f326aa61547aa6eeb85a5` |
| Its parent (review base) | `d1215ce9bc140184c9b92ca83468a6c432419976` |
| Correction made by this review | `fb39dd806e6d8ce2206d817035bb4f30d4baa10e` |

This review did not rely on the claims in [job77c-validation.md](job77c-validation.md),
which is kept unchanged. The specification is job 77c's row in
[NEXT-WORK](../NEXT-WORK.md). The local `code-review` skill's two axes are reported
separately below. The skill asks for two parallel sub-agents; this worker had none,
so one reviewer did both passes.

## Finding fixed

**A relaunched parallel step was reported as a handover (material).**
`Execution` removes a sub-task's old dispatch part and appends the new attempt at
the end. `Phone.RunningStep` took the first live part. With parallel Build steps
`ST-1` and `ST-2`, restarting `ST-1` or switching its model therefore selected
`ST-2`: Telegram said "Step handed over", and the restart or switch was never
reported.

Reproduced before the fix: both cases of
`Relaunched_parallel_step_moved_to_the_end_is_not_a_handover` failed with
"Passing the baton". Fix: the notifier passes the remembered sub-task id to
`RunningStep`, which keeps that step while it is live and otherwise takes the
first live one.

## Spec

| Requirement | Result |
| --- | --- |
| `RunningStep` carries the sub-task id; production snapshots supply it | Met. `DispatchView` serializes `subTaskId` and `alive`; launched parts always set the id |
| Handover, same-step model switch, same-step restart | Met after the fix |
| English and Italian messages | Met; label and plain text are now also asserted in `PhoneVoiceTests` |
| Parallel Build: first one ending is not a model change | Met (handover) |
| Missing or blank identifiers | Met: no handover, switch or restart is inferred, and the remembered step is kept |
| Identifier `0` | Met, as text and as a JSON number (test added) |
| First observation | Met: remembered without an alert |
| Empty polls and failed snapshots | Met: the remembered step is kept |

No scope creep was found.

## Standards

No breach of a documented rule that needs a change. No JavaScript file changed, no
dependency was added, and the tests use temporary stores and fake HTTP.

Judgement calls, left as they are:

- The porting rules ask for the same behaviour as the JavaScript engine. Job 77c
  is a deliberate native-only difference, already recorded in the validation report.
- Possible duplication: the restart sentence is an English literal in
  `CheckTransitionsNowAsync`, replaced for Italian in `SendAlertAsync`.

## Limits to know about

- Build to Verify is a different sub-task, so it is announced as a handover, as the
  specification says. The older "Verify started" alert now appears only if one
  sub-task changes role, which normal dispatch does not do.
- If a poll lands between the end of one attempt and the launch of the next while a
  parallel step is running, the notifier announces a handover to that step. The
  relaunched one is then not announced.

## Commands and observed results (Linux, 14 December 2026)

All tests are `dotnet test native/Planwharf.Engine.Tests -c Release --nologo` with
the filter shown, unless stated. No run had skipped tests.

| Code | Command or filter | Result |
| --- | --- | --- |
| `1065b4a` | `FullyQualifiedName~.PhoneTests` | 22 passed |
| `1065b4a` | `FullyQualifiedName~.PhoneVoiceTests` | 4 passed |
| New test, before the fix | `FullyQualifiedName~Relaunched_parallel` | 2 failed |
| `fb39dd8` content | `FullyQualifiedName~PhoneTests` | 31 passed |
| `fb39dd8` content | `FullyQualifiedName~PhoneVoiceTests` | 10 passed |
| `fb39dd8` content | no filter (full engine suite) | 4051 passed |
| `fb39dd8` content | `dotnet test native/Planwharf.Native.Tests -c Release --nologo` | 592 passed; two nullable warnings in `CSharpEngineConnection.cs` (1138, 1140) |
| Code fix, before the last tests | `dotnet build native/Planwharf.Engine -c Release --nologo` | 0 warnings, 0 errors |
| Staged correction | `git diff --cached --check` | passed |

`python3 .agents/check-updates.py` reported upstream updates for several installed
skills, including `code-review`. Nothing was installed.

## Not run

- Windows and macOS tests, and GitHub CI.
- Live Telegram or ntfy delivery; no real project was dispatched.
- Push, pull request and merge.

Job 77d was not started. Job 77b stays To do, dependent on job 78.
