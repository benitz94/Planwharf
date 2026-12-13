# Job 77a validation

Linux, 13 December 2026; .NET SDK `10.0.116`. The checkout was clean on
`fix/settings-and-phone-no-ollama` at `8c34f6b`. `git fetch origin main` completed
and confirmed `origin/main` at `8c34f6b4002994c960fff9391023946e8111b4e7`.
No personal notebook, live Telegram bot or real provider was used.

## Observed checks

- `python3 .agents/check-updates.py`: exit 0. Upstream changes were reported for
  ECC security-review/accessibility and several Matt Pocock skills. No local
  differences were reported. No updates were installed.
- `dotnet test native/Planwharf.Engine.Tests --verbosity quiet --logger 'trx;LogFileName=job77a-engine.trx' --results-directory engineering-logs/job77a`:
  passed **3,985**, failed 0, skipped 0.
- `dotnet test native/Planwharf.Native.Tests --verbosity quiet --logger 'trx;LogFileName=job77a-native.trx' --results-directory engineering-logs/job77a`:
  passed **566**, failed 0, skipped 0. The build emitted two existing CS8619
  nullability warnings in unchanged `CSharpEngineConnection` callbacks.
- `dotnet test native/Planwharf.FakeCli.Tests --verbosity quiet --logger 'trx;LogFileName=job77a-fakecli.trx' --results-directory engineering-logs/job77a`:
  passed **64**, failed 0, skipped 0.
- `dotnet build native/Planwharf.Engine --verbosity quiet`: succeeded, zero
  warnings and errors.
- `node --test engine/parity.test.cjs`: passed **5**, failed 0.
- `node native/porting/parity/record.cjs --check`: exit 0, no stale fixtures.
- The retired `phone-ollama.json` fixture was compared with its original Git
  bytes and is identical. The archived JavaScript implementation was unchanged.
- `git diff --check`: exit 0.

The focused checks also passed before the full suite: 23 crew/transport tests,
the native Telegram polling integration test, the Phone settings headless test,
and the 20 native engine comparison tests. Earlier iterations caught and fixed
test-fixture and implementation errors; the final counts above are actual
passing executions, not inferred outcomes.

The native headless test writes
`native/Planwharf.Native.Tests/bin/Debug/net10.0/phone-settings.png`.
The image was opened and inspected: Phone shows ntfy, Telegram pairing, Save and
Send test alert, with no local-model controls.

## What the tests exercise

Legacy settings remain inert, hidden from the settings API and unaffected by
attempts to enable a local model. Tests preserve the token, pairing code, paired
chat, update offset, notification settings, language and historical memory bytes.
The removed probe route returns 404 without a network request. The remaining
settings still compare with Node after explicitly asserting the intended
absence of `ollama`.

Questions use the named project's exact lead or the single project's lead.
Ambiguous recipients, unknown commands, bare confirmations and unpaired chats
do not call a model. Engine and native integration tests assert the model ID,
provider, project, offset persistence and zero worker dispatches. Provider errors
and empty answers have English/Italian feedback, without raw provider errors.
Returned actions are ignored. Encoded answers fit Telegram's size limit, and
unpairing, disabling Telegram or replacing the token during a reply prevents
delivery. Launch tests inspect restricted CLI arguments; the API test exercises
the real advisory tool rejection boundary with a malicious fake provider reply.

## Owner follow-up

- GitHub CI on Windows, macOS and Linux was not run here.
- Try pairing, `/status`, `/ask <project>: <question>` and a plain question with
  one project against the installed real AI CLIs and a real Telegram bot.
  No live provider/Telegram compatibility is claimed by the fake tests.
- Antigravity and custom CLI adapters have no bounded Phone reply transport;
  they return a visible failure without substitution. Existing commands work.
- The remaining job 77 work (section style, numbered setup, visible polling
  errors, step handovers and Team display names) remains separate from 77a.
- Push, pull request and merge are owner actions; none was performed here.

Raw TRX evidence is retained under the ignored `engineering-logs/job77a/` folder.
The repository report summarizes that evidence; it does not replace raw logs.
