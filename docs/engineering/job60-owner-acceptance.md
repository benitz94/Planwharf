# Job 60 owner acceptance (pending)

This procedure has not been performed. Job 60 remains **To do**. The added
automated tests have not run in attempt-5 because the .NET SDK is unavailable;
read `job60-validation.md` before treating this build as verified.

1. Run the engine, native and FakeCli suites with .NET 10. Run CI on Windows,
   Linux and macOS. Resolve failures before the live trial.
2. Use a disposable GitHub repository and a same-repository PR branch with a
   deliberately failing project test. Confirm the test really fails locally and
   on GitHub. Keep the base branch passing. Record the PR URL, head SHA, base
   SHA, local branch, `git status --porcelain`, and any existing local edits.
   Fork PRs and unknown or mismatched origin/push destinations are unsupported
   and should be refused, never redirected to another repository.
3. In the native app, link that disposable project and enable an explicit
   provider/CLI model with the Build role. Record the app version and selected
   model. Open **Pull requests** and press **Fix in the background** once.
   This action authorizes publication to that PR branch. Expect acceptance,
   followed by live preparation, model activity and publication stages.
4. On completion, refresh the panel. Expect **Planwharf published a fix to the pull request branch** (the
   `published` outcome), and a new commit on the same PR head branch. Check that commit's
   diff and run the project's check from its tree. GitHub checks may still be
   red or pending until GitHub runs them; publication alone must not show them
   as passed. Confirm the base SHA, original local branch, files and edits did
   not change. Record the eventual GitHub check results separately.
5. On another disposable failing PR, stop while the worker is still working,
   before publication. Expect **The fix was stopped**, no new remote commit,
   and retained local work when available. A stop after a push began cannot
   undo publication. Also exercise a worker failure or refusal: expect an
   honest failure/retry outcome, never a successful published fix without a
   completed worker and successful push.
6. To check recovery, use a disposable PR where publication is denied by a
   repository rule. Expect **GitHub refused the fix push; the local work is saved**, unchanged
   remote head, and the
   saved local commit plus an exact retained worktree path. Inspect that path
   and commit before any cleanup; do not delete recovery evidence first.

Collect the panel screenshots or `GET /api/prs` payloads before, during and
after; the POST acceptance response; PR/head/base identities; local check output;
and the attempt's worker input, `worker.log`, `result.json`, `exit.json` and
process record. Locate the native notebook through `ServerHost.ResolveDataFolder`
and `CSharpEngineConnection.AttemptsFolder`, not by assuming it lives in the
checkout. PR-fix records are under that notebook's `pr-fixes` directory; retained
copies are under `worktrees`. Preserve originals and redact secrets only in
copies shared for review.

Acceptance is the owner's recorded successful live trial, including the pushed
commit, passing project test, truthful panel outcome and unchanged base/local
workspace. Only then may job 60 be marked Done. This document does not authorize
an agent to push or merge the Planwharf repository.
