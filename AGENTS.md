# Planwharf contributor instructions

Use English for current documentation, product messages, code comments, and commit messages. Discussions with the owner may use Italian.

Preserve personal notebook data, existing workspace changes, and historical raw execution evidence. Do not translate user-authored project content or rewrite historical logs as though translated text were original evidence.

Use isolated notebooks and attempts for validation. Repository inspection must not dispatch personal projects or automatically push, merge, reset, or overwrite their source files.

Do not report work as done, tested, or verified without having run the command and seen its result. Applies to every model and provider. State what was not run. A check that cannot fail is not evidence.

Tests run on Windows, Linux and macOS in CI, and most crews test on only one of them. Write tests that hold on all three: build expected paths with `Path.Combine` and the code's own helpers, never with `/` or `\\` written by hand; do not assume case-sensitive file names, `\n` line endings or a writable read-only file (CI may run as root); guard code that only works on one system with `OperatingSystem.IsWindows()` and friends, in the code and in its test. If a pull request check fails, the Pull requests panel's **Fix in the background** hands it to the crew.

Keep provider/model IDs explicit. The lead has full tool access for inspection and coordination; workers implement jobs. Never silently substitute another provider or fabricate model access, quotas, or completion evidence.


## Installed coding-agent skills

This project has local Matt Pocock skills in `.agents/skills`. Consult the names
in `.agents/matt-pocock-install.json` and read the relevant skill's `SKILL.md`
before applying it. Preserve user-invoked skill boundaries; planning, TDD and
review workflows come from Matt's collection when enabled.

Selected ECC skills are listed with their intended use in `.agents/ecc-README.md`.
Read and apply relevant `.agents/skills/<name>/SKILL.md` guidance for the current
task, including supporting references when needed. These skills apply to coding
agents regardless of model/provider; do not assume the host discovers them
without reading this project's instructions.

Preserve existing project rules, assigned roles, dependency policies and user
authorization. Examples do not authorize new dependencies, commits, publishing,
services, device commands or other side effects. Adapt guidance to the existing
stack and supported runtime versions. Do not load another project's skill set.

These skills are for agents working on this repository. The Planwharf app does not
deliver skills to the models it runs.


## Portable skills and session-start update check

After the required project documentation reads, at the start of each working
session, read `.agents/README.md` and inspect `.agents/SKILLS.md`. Run
`python3 .agents/check-updates.py` from the project root (on Windows: `python`
or `py -3`). Linux and macOS often have no `python`: where these instructions or
a goal say `python`, `python3` is the same check. Report available upstream changes
and local differences briefly. If Python, network access, or GitHub is
unavailable, report the check as unavailable; never claim the skills are current.
The check is read-only. Do not install updates or overwrite local adaptations
without user authorization. Do not re-run it for every message in one session.

Skills in `.agents/skills/` are available to every agent/provider working on
this checkout. Read the relevant `SKILL.md` before using a skill, including its
supporting references when needed. Availability does not override explicit
user invocation requirements, project rules, permissions, or host controls.
Keep `.agents/`, this file, and the agent instruction entry points in version
control, including source manifests and third-party license notices. An agent
that does not load repository instructions must be explicitly directed to
`AGENTS.md` and `.agents/SKILLS.md` in its initial task prompt.
