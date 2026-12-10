# Job 60 independent verification

Verification slice complete; native runtime proof and owner acceptance remain
pending. No C# compilation or assertion executed in this session: `dotnet` is
not installed on PATH. This is not a claim that job 60 passes its acceptance test.

## Independent findings and changes

1. `PrCheck.NormalizeRepositoryUrl` discarded the server identity. An origin of
   `https://github.com/owner/repo.git` and a push URL of
   `https://different-host.invalid/owner/repo.git` compared equal. Added a
   regression asserting rejection before fetch and a separate authority check
   between fetch and push URLs. SSH scp-style and URI authorities are handled;
   local paths retain the existing repository-path comparison. This was found
   through source inspection, not an observed C# failure. The new test was
   attempted before and after the change but could not start.
2. The historical `pr-check.json` recordings request the old `gh pr view` fields
   and omit publication outcomes and retained paths. `Replay_PrCheck_Scenarios`
   still replayed them verbatim against the changed C# contract. Added an
   explicitly named adapter on a deep clone: request head repository metadata,
   provide remote validation exchanges, and expect the new outcome/recovery
   fields. Historical recordings remain unchanged. Actual retained paths are
   normalized with the existing parity helper. This adjustment is also unrun.

Inspected the native POST test, worker-launch wiring, lifecycle completion and
publication gates, Git preparation/finalization, and panel outcome assertions.
The existing end-to-end source covers success, provider failure, stop before
publication, and rejected publication through native/FakeCli children and a
disposable Git remote. Its assertions check the published content, original
folder/base preservation, and final GET panel data without inventing green
GitHub checks. These are intended assertions, not observed passing behavior.

The historical attempt inventory in `job60-diagnosis.md` reports no prior PR-fix
records. That absence prevents independent confirmation of the owner's past
failure causes. This slice stayed within the checkout and did not search other
personal notebooks or modify historical evidence.

## Observed checks

- `git diff --check`: passed after edits.
- The Python disposable Git protocol probe in `job60-validation.md`: passed,
  with its temporary directory placed inside this checkout. Output:
  `PASS: failing check repaired; exact PR ref/content published; base/source unchanged; rejected commit retained`.
  This probe executes Git only; it does not execute the C# implementation.
- `python3 .agents/check-updates.py`: exit 1; both manifests UNKNOWN because
  DNS resolution failed. No upstream or local-difference conclusion is possible.
- Focused native Job60, engine Job60PrPublicationTests, and
  Replay_PrCheck_Scenarios test commands: shell exit 127, `dotnet: command not found`.
- Full Engine, Native, and FakeCli `dotnet test` commands: same exit 127.
  No restore, compilation, tests or UI execution occurred.

Assumption: the requested background repair authorizes application publication
only to the supported PR head branch. This verification session publishes
nothing to GitHub and makes no paid provider calls. No plan completion box was
changed.

## For the owner to check:

- Run .NET 10 focused and full suites, including the updated parity replay and
  new hostname regression. Compilation and native/FakeCli launch remain unproven.
- Run Windows, macOS and Linux CI.
- Follow `job60-owner-acceptance.md` on a deliberately failing GitHub PR; retain
  worker/exit/result evidence, pushed branch SHA, and final panel outcome.
  Keep job 60 unaccepted until that live trial succeeds.
