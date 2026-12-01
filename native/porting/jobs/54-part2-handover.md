# Job 54 part 2 handover

Part 2 of sheet 53 is in this tree on branch `planwharf/on-a-new-port-54-part2-server-glue-branc` (commits `29bbd05` then `6a93460`, plus the uncommitted e2e test added during final integration). It ports the plan version hash, atomic `readPlan`/`writePlan` notebook queue, settings and project folder helpers, notebook/settings/projects/tasks/notes/start/grill/revisions routes, account sync, connections, `models.json`, catalog `allModelsEnabled: false`, research report containment, snapshot parity fields, and the 4-second `MonitorTick` loop with stop-before-drain dispose order.

Sheet part 3 is not done. `docs/NEXT-WORK.md` row 54 stays open. No push and no merge. Existing part worktrees were left untouched.

Local Native AOT publish stays waived. This machine has no Visual Studio / MSVC C++ build tools, so a Native AOT publish was not run. dotnet 10 is present. CI on Windows, macOS and Linux still has to publish. Nothing in this handover says that publish passed.

## Plan version hash and atomic notebook I/O

`NotebookFile.PlanVersion` computes a lowercase SHA-256 hex of compact JSON (`JavaScriptEncoder.UnsafeRelaxedJsonEscaping`) after stripping every `home` property (schema 1 root and schema 2 `projects[]` entries). Notes and other home-only fields therefore do not bump the version clients use for optimistic concurrency.

`NotebookFile.ReadPlan` / `ReadPlanAsync` optionally seed via `EnsureDefaultNotebook` when `appRoot` is set, read UTF-8 JSON, run `Plan.Validate`, and throw `InvalidOperationException(Strings.T("The plan file is invalid."))` on a bad notebook.

`NotebookFile.WritePlanAsync` creates an exclusive `${file}.{guid}.tmp`, writes indented 2-space JSON with `\n` endings and a trailing newline (UTF-8 without BOM), flushes, then calls `AtomicRename.ReplaceNotebookAsync`. The temp file is deleted in `finally`.

`AtomicRename.ReplaceNotebookAsync` serializes per target path (`Path.GetFullPath(to)` + `SemaphoreSlim`), retries rename up to 20 times on retryable errors with `Math.Min(250, 25 * attempt)` ms delay, and falls back to overwrite copy when renames fail (rethrows the original rename error if copy also fails).

## Settings, projects, tasks, notes, start, grill, revisions

`ServerSettings` ports `assertFolder`, `readSettings`, `setProjectsRoot`, `createProjectFolder`, and `keepWorkPlan`. Missing settings yield empty `projectsRoot` and `keepWorkPlan: false`. Absolute path and folder-existence checks return 400. Project folder creation normalizes names, avoids Windows reserved device names, and refuses after 1000 collisions (409).

`EngineRoutes.Projects.cs` registers and implements:

- `GET /api/plan` → `{ plan, version }` after legacy wait
- `GET`/`POST /api/settings`, `POST /api/settings/browser`
- `POST /api/projects`, `POST /api/place`, `POST /api/start-over`, `POST /api/remove-project`
- `POST /api/notes` (`add` / `delete` / `pin` / `relevance`, 10k char / 1k note limits)
- `POST /api/revisions`, `POST /api/grill`, `POST /api/import`, `POST /api/tasks`, `POST /api/remove-task`
- `POST /api/grill-start`, `POST /api/orchestrator/grill`, `POST /api/orchestrator/start`

Status codes and JSON shapes follow `server.cjs` (200/201/400/404/409/413). Tasks stamp `executionVersion: 2` and `task-<uuid>` ids. Version mismatches return 409 with the stale-plan message.

`EngineRoutes.cs` wires `AddProjectRoutes`, uses `NotebookFile` for notebook read/write/version, adds `modelsChecking` to snapshot replies, and waits startup / syncs accounts on orchestrator POSTs (except stop/abort), with propose also refreshing models when enabled.

## Accounts, connections, models, catalog, containment, snapshot parity

`CSharpEngineConnection.StartAsync` resolves `AppRoot`, loads `models.json`, saved `provider-connections.json`, and `accounts.json` (AttachAccount clones with `@<id>`, disabled by default). `IEngineServices` exposes `AppRoot`, `ModelsChecking`, `RefreshModelsEnabled`, `WaitStartupAsync`, `SyncAccountsAsync`, `AddAccountAsync`, `AddConnectionAsync`, and `LiveModels`.

Team routes in `EngineRoutes.Team.cs`:

- `POST /api/models/refresh`
- `GET /models.json`
- `POST /api/accounts`
- `POST /api/providers/connections` (full validation + live catalog update)
- `POST /api/catalog/settings` accepts `allModelsEnabled: false` and disables that provider’s models/roles

`Orchestrator.SetCatalogSettingsAsync` no longer requires `allModelsEnabled` to be true before writing disables. `AddCatalogProvider` updates the live catalog for runtime accounts/connections. Research reports canonicalize symlink/reparse targets and refuse escapes with `Research report points outside its isolated folder.` Work-open-plan passes `Options.KeepWorkPlan`.

Snapshot parity fields on `OrchestratorStateSnapshot` / enrichment: `plans`, `providers`, `aiUsage`, `stepOutcomes`, `leadOrder`, `leadBackups`, plus route-level `modelsChecking`.

## MonitorTick and dispose order

After `StartAsync`, a `PeriodicTimer` fires every `MonitorIntervalMs` (default 4000). `MonitorTickAsync` coalesces overlapping ticks, awaits initial models sync, syncs accounts, refreshes repositories, snapshots, and ticks inside the write queue when any project or research is `watching`. Autonomy, quota, and phone notifier ticks run afterward; non-cancellation errors are swallowed so the loop never crashes the process.

`DisposeAsync` order (recorded on `LifetimeTrace`): clear accept callbacks → stop/dispose monitor timer and await in-flight monitor → drain write queue → `Orchestrator.ShutdownAsync` → release `app-instance.json` only when shutdown completed cleanly. A timeout or uncertain failure leaves the lock in place.

## Cross-file reconciliation in this slice

Strings already catalogued from earlier integration (`The plan file is invalid.`, `Invalid projects folder settings.`, and prior keys). Route failures that mirror `server.cjs` keep literal messages via `RouteFailure` / `ServerSettingsException` helpers so `LiteralStringTests` stays green. One end-to-end test was added: `Part2_routes_end_to_end_through_SendAsync_and_snapshot_parity` exercises settings, plan version, notes, revisions, tasks, snapshot parity fields, `models.json`, and `allModelsEnabled: false` through a live `CSharpEngineConnection.SendAsync`.

## Files added or changed (vs `origin/main` `2bb64f5`)

Engine:

- `native/Planwharf.Engine/AtomicRename.cs`
- `native/Planwharf.Engine/NotebookFile.cs`
- `native/Planwharf.Engine/ServerSettings.cs` (new)
- `native/Planwharf.Engine/Orchestrator.cs`
- `native/Planwharf.Engine/OrchestratorState.cs`
- `native/Planwharf.Engine/Orchestrator.Team.cs`
- `native/Planwharf.Engine/Orchestrator.Research.cs`
- `native/Planwharf.Engine/Orchestrator.Work.cs`
- `native/Planwharf.Engine/Strings.cs`

Native:

- `native/Planwharf.Native/Core/IEngineConnection.cs`
- `native/Planwharf.Native/Core/CSharpEngineConnection.cs`
- `native/Planwharf.Native/Core/EngineRoutes.cs`
- `native/Planwharf.Native/Core/EngineRoutes.Projects.cs` (new)
- `native/Planwharf.Native/Core/EngineRoutes.Team.cs`

Tests:

- `native/Planwharf.Engine.Tests/AtomicRenameTests.cs`
- `native/Planwharf.Engine.Tests/NotebookFileTests.cs`
- `native/Planwharf.Engine.Tests/ServerSettingsTests.cs`
- `native/Planwharf.Engine.Tests/OrchestratorTests.cs`
- `native/Planwharf.Engine.Tests/OrchestratorTeamTests.cs`
- `native/Planwharf.Engine.Tests/OrchestratorResearchTests.cs`
- `native/Planwharf.Engine.Tests/OrchestratorWorkTests.cs`
- `native/Planwharf.Native.Tests/CSharpEngineConnectionTests.cs`
- `native/Planwharf.Native.Tests/EngineRoutesTests.cs`
- `native/Planwharf.Native.Tests/EngineRoutesTeamTests.cs`

Handover:

- `native/porting/jobs/54-part2-handover.md` (this file)

## Command results

Final verification re-run after the e2e test and this handover (Italian `dotnet` host; pass/fail counts are authoritative). All eight commands exited 0:

`dotnet build native/Planwharf.Engine --nologo` exited 0. 0 warnings, 0 errors (~1.5 s).

`dotnet build native/Planwharf.Native --nologo` exited 0. 0 warnings, 0 errors (~1.8 s).

`dotnet test native/Planwharf.Engine.Tests --nologo` exited 0. 0 failed, 3393 passed, 3393 total (~1 m 51 s).

`dotnet test native/Planwharf.Native.Tests --nologo` exited 0. 0 failed, 350 passed, 350 total (~41 s). Includes the new `Part2_routes_end_to_end_through_SendAsync_and_snapshot_parity` case (349 → 350).

`dotnet test native/Planwharf.FakeCli.Tests --nologo` exited 0. 0 failed, 64 passed, 64 total (~576 ms).

`node --test engine/job53-sheet.test.cjs` exited 0. 9 passed, 0 failed (~1.8 s).

`node --test engine/parity.test.cjs` exited 0. 5 passed, 0 failed (~2.3 s).

`git diff --check origin/main` exited 0. Git may print LF→CRLF autocrlf notes on dirty files; those are warnings, not whitespace errors.

## What remains for part 3

- Commit the remaining working-tree e2e test (and this handover) on the work branch; push and open/update the PR when the owner asks. Part branches 123–125 and their worktrees stay until that is intentional.
- Sheet part 3 routes still return 501: commit/push, PR panel fetch/fix, app updates, window/static/open/quit/heartbeat plumbing.
- Screen-by-screen Node versus C# comparison and platform gates.
- Job 55 owner click-only Windows test with real AI programs after the sheet is complete.
- CI Native AOT publish on Windows/macOS/Linux (local AOT remains waived here).

`docs/NEXT-WORK.md` job 54 is still not Done.
