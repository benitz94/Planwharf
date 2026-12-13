# Job 77a: Phone replies use the project's crew

Base: refreshed `origin/main`, `8c34f6b` (#312). Branch:
`fix/settings-and-phone-no-ollama`. Commit only; no push or merge.

## Scope and assumptions

This is the first bounded part of job 77. Remove the native Phone local-reply
switch, model field, probe button, API route and `PhoneOllama` implementation.
Telegram questions use the selected project's existing lead, with its explicit
provider and model configuration. Do not select an arbitrary project or substitute
a provider when its lead is unavailable. Existing deterministic status, stop,
resume, language and decision commands keep their authorization boundaries.
Questions must not dispatch work or interpret model output as an instruction.

Old `ollama` settings are inert migration data. Preserve pairing, token, offset,
language and notification settings, and leave historical chat-memory files alone.
Preserve the archived JavaScript implementation as historical porting evidence;
document and test the intentional native divergence in the parity suite.

## Acceptance

- Phone settings and saves expose no local-model controls or configuration.
- Legacy settings cannot enable local replies; Phone never contacts a local
  model or loads/saves local chat memory.
- A paired owner can ask the project's configured lead. Ambiguous projects,
  missing leads and failed replies produce useful English/Italian feedback.
- Unpaired chats cannot call models. Commands and bare confirmations do not
  consume model calls. Replies are escaped for Telegram HTML.
- Automated engine and native tests cover migration, routing, failure and
  command boundaries; parity records the intentional changes explicitly.
- Record job 76 as Done (#312), without rewriting its raw execution evidence.

## Remaining parts of job 77

Job 77 still owns the common section style from job 78, numbered Telegram setup,
visible poll errors, step-identity-aware handovers and matching Team display
names, with message and screenshot coverage. They are outside 77a.

## Validation

Use isolated temporary notebooks, fake Telegram and fake model replies. Run the
engine and native suites and parity checks locally. Real Telegram/provider use,
owner UI checks and GitHub Windows/macOS/Linux CI remain owner follow-up.

## Reply routing and transport decisions

Use `/ask <project>: <question>` for several projects, and plain questions for a
single project. Unknown commands and bare confirmations never call a model.
Facts include only the selected project's sanitized name, goal, status, step,
activity and lead label. No conversation memory is persisted.

The native connection calls `Orchestrator.ReplyToPhoneAsync`, separate from the
order parser and action dispatcher. The exact configured lead is resolved under
the state/catalog gate, cloned, then called outside the gate. Returned actions
are ignored. Phone replies have a 45-second process deadline, HTML encoding and
a 700-character plain-text cap. Pairing, enabled state and token are rechecked
before delivering a reply after an asynchronous model call.

Claude and Grok launches disable tools; Codex uses a read-only sandbox with shell,
MCP, apps and multi-agent use disabled; API jobs use the existing advisory mode
that advertises no tools and rejects returned tool calls. Other adapters,
including Antigravity, fail visibly without substitution. Actual installed CLI
compatibility is an owner check, separate from the tested argument contracts.
The argument choices were checked against the primary references:
[Claude CLI](https://code.claude.com/docs/en/cli-reference),
[Grok CLI](https://docs.grok.com/build/cli/reference),
[Grok permissions](https://docs.grok.com/build/features/permissions), and
[Codex configuration](https://developers.openai.com/codex/config-reference/).

The archived activation/handover diagnostics remain unchanged and outside the
app's runtime reply path. `retired/phone-ollama.json` preserves the old pure parity
results. Native screen comparison tests assert the missing settings property and
404 probe route explicitly, while continuing to compare the remaining settings.

## Delivery evidence

Implemented on the requested branch. The [validation report](../../../docs/engineering/job77a-validation.md)
records the executed local checks and owner follow-up. Job 76 is recorded as Done
(#312). This slice commits only; independent verification follows separately.
