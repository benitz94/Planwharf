# Job 74a validation

Independent verification is pending. The verifier should review the implementation and evidence, finalize only 74a's verified status if justified, and commit any corrections. The parent job and later parts remain incomplete.

74a is an advisory safeguard: it assesses before approval, saves valid suggested parts when possible, and stops an oversized goal for a bounded goal to be selected. It does not automatically execute parts or continue after a merge.

## Local evidence

On Linux, against HEAD `8533a130bb4c72d60ca9a95aea196399141a5b8b` plus the 74a changes:

- `dotnet build native/Planwharf.Engine`: exit 0; 0 warnings, 0 errors.
- `dotnet test native/Planwharf.Engine.Tests`: exit 0; 3,590 passed, 0 failed, 0 skipped.
- `dotnet test native/Planwharf.FakeCli.Tests`: exit 0; 64 passed, 0 failed, 0 skipped.
- `dotnet test native/Planwharf.Native.Tests`: exit 1; 449 passed, 1 failed, 0 skipped. `EngineComparisonTests.Work_screen_approves_the_explicit_proposal_before_dispatch` expects identical Node and C# timelines; C# adds an unassessed-goal note. This test is outside the integration worker's permitted files and needs follow-up.
- An isolated `git archive HEAD` checkout was tested with `dotnet test .validation-74a-base/native/Planwharf.Native.Tests --filter FullyQualifiedName~Work_screen_approves_the_explicit_proposal_before_dispatch`: exit 0; 1 passed. The failure is therefore a regression relative to the base, not a pre-existing failure. The temporary checkout was removed. Its build emitted two existing CS8619 warnings in `CSharpEngineConnection.cs`.
- `git diff --check` and `git diff --cached --check`: exit 0; no whitespace errors.
- Manual source inspection found the gate in manual and autonomous approval and same-goal parts retention in `PlanFile.WritePlan`; the engine suite includes persistence and fake-lead integration coverage.
- `gh pr list --state merged --head fix/pr-fix-in-background --json number,mergedAt,headRefName --limit 10`: exit 0; PR #291 merged. The job 60 owner live trial remains pending. No earlier list row remained marked Done, verified.
- `python3 .agents/check-updates.py`: exit 0; upstream ECC and Matt Pocock skill updates available; no local-difference warning. No updates installed.

Windows and macOS tests, GitHub CI, and an owner live trial were not run here. No push or merge was performed. An invalid or unavailable assessment proceeds as one piece with a note; this is the specified assumption, not a successful size judgement.
