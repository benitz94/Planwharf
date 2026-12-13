# Independent verification (attempt 119)

Checked commit `0a61f217d5b4410498ee437ec197ef871af89d58` plus the uncommitted
phone-setup cases from attempt 118. The repository-wide `node --test` run was
not repeated. New execution evidence is under `engineering-logs/attempt-119/`.

## What the earlier cases missed

Telegram can return a wrong token or a conflict with an error note that is not
plain text. Reading that note threw away the HTTP status, so the setup screen
said Telegram was unavailable. A not-found response that looks like a successful
pairing was also untested, as were recovery after those failures, a waiting
poll, and a corrupt settings file.

On this machine Git speaks Italian. Dropping a part whose branch was already
gone stopped, because cleanup looked for the English words "not found". The
same check lived in the C# app and the JavaScript engine. Both now look at
whether the branch is still listed.

## Observed checks

| Check | Exit | Result |
| --- | --- | --- |
| Phone setup, before the status fix | 1 | 29 passed, 2 failed |
| Phone setup, after the status fix | 0 | 31 passed |
| Engine suite, before the cleanup fix | 1 | 4,030 passed, 1 failed |
| Worktree drop test, after the cleanup fix | 0 | 1 passed |
| Engine suite, final | 0 | 4,031 passed, 0 failed, 0 skipped |
| Native suite | 0 | 590 passed. The two existing CS8619 warnings remain in unchanged callbacks |
| FakeCli suite | 0 | 64 passed |
| Engine build | 0 | 0 warnings, 0 errors |
| `node native/porting/parity/record.cjs --check` | 0 | No stale fixtures |
| `node engine/worktrees.test.cjs` in the Italian locale | 0 | 31 passed |
| `node scripts/engineering/ci.cjs` on the final tree | 0 | 464 passes, 0 failures |
| `git diff --check` | 0 | No whitespace errors |

The offline CI run invokes each test file on its own. It does not run
repository-wide `node --test`.

## For the owner to check:

- GitHub CI on Windows, macOS and Linux was not run here.
- Manual pairing with a real Telegram bot was not run here.
- Push, pull request and merge were not done here. No commit was made.
