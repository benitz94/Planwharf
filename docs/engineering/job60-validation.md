# Job 60 integration validation

Status: integration changes delivered; C# runtime verification unavailable;
owner acceptance pending.

The four preceding reports were supplied in the attempt-5 handoff. None
contains executed C# test assertions: each reports `dotnet: command not found`.
The historical evidence inventory is in `job60-diagnosis.md`; missing historical
PR-fix records must not be reconstructed as observed failures.

This session also found no `dotnet` on PATH. The required
`python3 .agents/check-updates.py` returned exit 1: both upstream manifests
were UNKNOWN because DNS resolution failed. No skills were updated.

Local deterministic validation must use an isolated notebook, fake GitHub
responses, a controlled worker and a disposable bare Git remote. It must not
call a paid provider or write to GitHub. Real GitHub acceptance remains a
separate owner action and job 60 remains To do until accepted.

## Integration changes and intended assertions

- `Job60EndToEndTests` enters POST `/api/prs/fix` through `EngineRoutes` and
  `IEngineServices`. Its isolated orchestrator uses the native `LaunchWorker`
  implementation and `Runner.SpawnWorker` workspace binding. Only process
  executable/environment selection is injected: a real native apphost runs
  `--job-file`, and its real Codex adapter launches the FakeCli apphost. The
  callback prepares a FakeCli scenario, not the worker's exit/result files.
  FakeCli writes the repair and correlated result; Runner writes exit evidence.
- Git is real throughout that test. The fixture check is
  `git diff --no-index --exit-code expected.txt actual.txt`: initially failing,
  then passing from a clone of the published branch. A local bare remote checks
  the target ref and file content, unchanged base and original workspace.
- The four cases cover publication, provider exit 17 with FAILED result, stop
  during result inspection before push, and a real remote rejection using
  `receive.hideRefs`. Rejection must preserve the local commit/worktree and show
  its complete path through GET `/api/prs`. Successful publication must leave
  the fake GitHub check red until GitHub supplies a new result.
- Integration reconciles lifecycle outcome names with the panel, preserves
  preparation-error worktrees and recovery paths, captures native worker output,
  rejects missing head identity, supports separate head repository/owner fields,
  and rejects a different or multiple push destination. Existing command queues
  and outcome assertions were adjusted to the changed contracts.
- The native test project copies the already-built native and FakeCli apphosts
  into separate test output directories. No package dependency was introduced.

These are source-level assertions, **not passing-test claims**. The earlier
diagnosis's historical-runtime limitations remain unchanged. No observed red or
green C# run exists from this session, and no causal claim about the owner's old
attempts can be established from the missing historical records.

## Commands attempted

Every following `dotnet` command stopped at shell exit 127 with
`dotnet: command not found`. No restore, compilation or test assertion ran.
Repeated invocations after edits had the same outcome.

```sh
dotnet test native/Planwharf.Native.Tests/Planwharf.Native.Tests.csproj --filter FullyQualifiedName~Job60ReproductionTests --no-restore --verbosity minimal
dotnet test native/Planwharf.Native.Tests/Planwharf.Native.Tests.csproj --filter FullyQualifiedName~WorkerProcessTests --verbosity minimal
dotnet test native/Planwharf.Native.Tests/Planwharf.Native.Tests.csproj --filter FullyQualifiedName~Job60EndToEndTests --verbosity minimal
dotnet test native/Planwharf.Native.Tests/Planwharf.Native.Tests.csproj --filter 'FullyQualifiedName~Job60' --verbosity minimal
dotnet test native/Planwharf.Native.Tests/Planwharf.Native.Tests.csproj --filter 'FullyQualifiedName~Job60EndToEndTests|FullyQualifiedName~WorkerProcessTests' --verbosity minimal
dotnet test native/Planwharf.Engine.Tests/Planwharf.Engine.Tests.csproj --filter 'FullyQualifiedName~PrCheckTests|FullyQualifiedName~Job60PrPublicationTests|FullyQualifiedName~OrchestratorPullRequestsTests' --verbosity minimal
dotnet test native/Planwharf.Engine.Tests/Planwharf.Engine.Tests.csproj --filter FullyQualifiedName~Job60PrPublicationTests --verbosity minimal
dotnet test native/Planwharf.Engine.Tests/Planwharf.Engine.Tests.csproj --filter 'FullyQualifiedName~PrCheckTests|FullyQualifiedName~Job60PrPublicationTests' --verbosity minimal
dotnet test native/Planwharf.Engine.Tests/Planwharf.Engine.Tests.csproj --verbosity minimal
dotnet test native/Planwharf.Native.Tests/Planwharf.Native.Tests.csproj --verbosity minimal
dotnet test native/Planwharf.FakeCli.Tests/Planwharf.FakeCli.Tests.csproj --verbosity minimal
```

`git diff --check` passed. Parsing
`native/Planwharf.Native.Tests/Planwharf.Native.Tests.csproj` with Python's
`xml.etree.ElementTree` passed. These establish patch/XML hygiene only.

No outside-scope runtime failures were observed because the suites never
started. In particular, scenario parity fixtures outside this slice may need
review for the intentionally changed result contracts; their status is unknown.
Windows/macOS execution and GitHub Linux CI were unavailable. See
`job60-owner-acceptance.md` for the pending live trial. No project push or merge
was performed and the work plan was not marked Done.

## Disposable Git protocol probe

Observed in attempt-5: exit 0, with output
`PASS: failing check repaired; exact PR ref/content published; base/source unchanged; rejected commit retained`.

This independent probe checks the Git operations used by the fixture. It does
not execute C#, launch a native worker or prove panel behavior. Run exactly:

`python3 -c 'from pathlib import Path; exec(Path("docs/engineering/job60-validation.md").read_text().split("```python\n", 1)[1].split("```", 1)[0])'`

```python
import os
import subprocess
import tempfile
from pathlib import Path

env = {k: v for k, v in os.environ.items() if not k.upper().startswith("GIT_")}
env.update(GIT_CONFIG_NOSYSTEM="1", GIT_CONFIG_GLOBAL=os.devnull, GIT_TERMINAL_PROMPT="0")
with tempfile.TemporaryDirectory(prefix="job60-git-probe-") as temporary:
    root = Path(temporary)
    source, remote, tree = (root / name for name in ("source", "remote.git", "tree"))
    source.mkdir()
    def git(folder, *args, expected=0):
        result = subprocess.run(["git", *map(str, args)], cwd=folder, env=env,
                                text=True, capture_output=True)
        assert result.returncode == expected, (args, result.stderr, result.returncode)
        return result.stdout.strip()
    git(root, "init", "--bare", remote)
    git(source, "init", "--initial-branch=main")
    git(source, "config", "user.name", "Job60 fixture")
    git(source, "config", "user.email", "job60@example.invalid")
    (source / "expected.txt").write_text("right")
    (source / "actual.txt").write_text("wrong")
    git(source, "add", ".")
    git(source, "commit", "-m", "Failing fixture")
    before = git(source, "rev-parse", "HEAD")
    git(source, "remote", "add", "origin", remote)
    git(source, "push", "origin", "HEAD:refs/heads/main", "HEAD:refs/heads/topic/fix")
    git(source, "worktree", "add", "--detach", tree, "HEAD")
    git(tree, "diff", "--no-index", "--exit-code", "expected.txt", "actual.txt", expected=1)
    (tree / "actual.txt").write_text("right")
    git(tree, "diff", "--no-index", "--exit-code", "expected.txt", "actual.txt")
    git(tree, "commit", "-am", "Repair fixture")
    git(tree, "push", "origin", "HEAD:refs/heads/topic/fix")
    published = git(remote, "rev-parse", "refs/heads/topic/fix")
    assert published != before
    assert git(remote, "show", "refs/heads/topic/fix:actual.txt") == "right"
    assert git(remote, "rev-parse", "refs/heads/main") == before
    assert git(source, "rev-parse", "HEAD") == before
    assert (source / "actual.txt").read_text() == "wrong"
    git(remote, "config", "receive.hideRefs", "refs/heads/topic/fix")
    (tree / "recovery.txt").write_text("retained")
    git(tree, "add", ".")
    git(tree, "commit", "-m", "Retained publication")
    git(tree, "push", "origin", "HEAD:refs/heads/topic/fix", expected=1)
    assert git(remote, "rev-parse", "refs/heads/topic/fix") == published
    assert git(tree, "rev-parse", "HEAD") != published
    assert git(tree, "show", "HEAD:recovery.txt") == "retained"
print("PASS: failing check repaired; exact PR ref/content published; base/source unchanged; rejected commit retained")
```
