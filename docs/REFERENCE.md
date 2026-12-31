# Planwharf technical reference

Details for advanced users and contributors. For what Planwharf is and how to install it, see the [README](../README.md); for how to use it, the [user guide](USER-GUIDE.md); for the code, [native/README.md](../native/README.md).

## Your data

Projects, settings and results are in your user folder, never in the app folder: `%APPDATA%\Planwharf\data` on Windows, `~/.config/Planwharf/data` on Linux. `PLANWHARF_DATA` selects another folder, for a separate try. Use one Planwharf at a time on the same data.

| Path | What it holds |
|---|---|
| `plan.json` | The projects: goal, plan revisions, notes and tasks |
| `.attempts-plan/` | The crew's state, results, checkpoints and raw logs of every attempt |
| `native-csharp.log` | The engine's own log, in local time |

Keep them together in a backup, with the project folders. Forced termination or a power loss cannot guarantee that the last operation was saved.

Provider passwords and tokens are not copied into these files: each AI tool keeps its own sign-in, and an API connection stores only the **name** of the environment variable that holds the key.

## Project folders and Git

Workers run in the project folder. A missing folder blocks the start, and the chat says so. Planwharf resolves the folder and refuses to start a worker outside it. This is a check on where work starts, not an operating-system sandbox for the AI tools.

Git evidence is unavailable for inherited parent repositories, external Git worktrees, shared object stores, or redirected Git metadata. Work can still start there; Planwharf only says less about what changed.

Repository checks update comparison data and dedicated `refs/planwharf/inspection/*` refs only. They never pull, merge, switch branches, push or overwrite the working files. The comparison with GitHub uses the existing `gh` sign-in, so private repositories need an account that can read them (`gh auth status`, `gh auth login`).

For a private Gitea repository, set `PLANWHARF_GITEA_TOKEN_<HOST>`, for example `PLANWHARF_GITEA_TOKEN_FORGE_EXAMPLE_COM` for `https://forge.example.com`; or set `PLANWHARF_GITEA_ORIGIN` to the exact HTTPS address and `PLANWHARF_GITEA_TOKEN` to its token. A generic token is never sent without a matching address.

## AI tools and models

Planwharf works with Codex, Grok, Antigravity and Claude Code, with direct APIs, with other command-line tools you configure, and with models on this computer. Setup is in [external providers](EXTERNAL-PROVIDERS.md).

Each tool must be installed and signed in for the same user that opens Planwharf. They are looked for on `PATH` (`codex`, `claude`, `grok`, `agy`) and in their usual folders; `PLANWHARF_CODEX`, `PLANWHARF_CLAUDE`, `PLANWHARF_GROK` or `PLANWHARF_ANTIGRAVITY` can point to the program's full path.

**Look for models again** asks each signed-in tool for its catalog. It adds new models with no role, and removes from the lists the ones a successful answer no longer names; saved roles and past results keep their exact IDs. A failed check keeps the last good list and says so. A model in a catalog is not a promise that your account may use it.

Each model keeps its exact provider and model ID from the choice to the result. A worker's result must name the same identity, be valid against its schema and come with a clean exit; otherwise the step is not done.

## How a job runs

A **goal** becomes one or more **MegaTasks**, each with **SubTasks** (the steps you see). A build job is a **Build** step, or several in parallel, then a **Verify** step, preferably by another company. When a step has more than one allowed model, the lead picks within your roles, the saving mode and the quota limits. How the crew goes on by itself, and when it stops, is in [project autonomy](PROJECT-AUTONOMY.md).

Planwharf's own checks need no model. They watch for blocked or failed work, repeated unsuccessful results, a process that stopped without a result, a completion that conflicts with live work, and ten minutes without progress. Each appears as a **Something needs a look** card, and while the crew works by itself the lead is told too.

**Stop** ends the workers' process trees and saves a checkpoint. **Resume** checks that the work is the same, asks when the folder or the plan changed, and makes fresh attempts for the unfinished steps. It does not restore a model's own memory of the conversation. Checkpoints do not expire. After a restart no work starts by itself.

Prompts travel on standard input or in a file kept outside the project folder, never in the command line.

## Quota

Quota readings come from each provider and are shared by every model of the same plan. Planwharf shows what is **left**, for the 5-hour and the weekly window, and never invents a missing number.

A model at or under its limit starts no new step, and hands over the one it is doing. The general limit is in **Settings → Advanced settings → Model switch** (35% left on both windows at the start); a company or a single model can have its own in **Team**, or none.

## Usage and costs

**Usage** lists the calls, time and tokens of the lead and the crew. A value the provider does not report shows "not reported". Planwharf does not estimate money.

## Releases

Each merge into `main` publishes the next version for Windows and Linux. The app checks the latest release, and **Settings → Updates → Update now** downloads it, checks it against the digest GitHub publishes, saves running work and restarts.

## License

Planwharf is free software under the **GNU General Public License version 3 only (GPL-3.0-only)**: see [LICENSE](../LICENSE), [COPYRIGHT](../COPYRIGHT) and [licensing details](LICENSING-PROPOSAL.md). Contributions need the [Individual CLA](../CLA.md) or the [Entity CLA](../CLA-ENTITY.md); see [CONTRIBUTING.md](../CONTRIBUTING.md). Notices for other people's work are in [third-party acknowledgments](THIRD-PARTY-NOTICES.md).
