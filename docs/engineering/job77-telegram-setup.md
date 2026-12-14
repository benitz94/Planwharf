# Job 77: Telegram setup

Implemented on `fix/settings-and-phone-steps`, based on refreshed `origin/main`
`7e45b582b9c45a4b2b41f5d5eeef475c62e036c2`.
Job 77a is recorded as Done (#314). Section style and model display names remain
To do in rows 77b and 77d; step handovers are recorded in
[job 77c validation](job77c-validation.md).

## Behavior and assumptions

- This change targets the native C# app. The retired Node/Electron UI is unchanged.
- Telegram has three numbered steps: paste the token, turn it on, send the code.
  **Save and check connection** saves the token and enabled state together before
  checking. It also retains the existing ntfy settings. A blank token input keeps
  the saved token; a successful save clears the masked input.
- The setup uses the existing saved Phone language (`en` or `it`), with English
  as the default. It does not change the app-wide language policy.
- The connection check uses the same notifier and command gate as background
  polling. The status exposes fixed codes, never Telegram's raw error text or token.
  It distinguishes wrong token (401/404), Conflict (409), no pairing message yet,
  connected, disabled, missing token, not checked and unavailable.
- The open Settings panel reads the latest background status during its ordinary
  refresh. Only the status text changes, preserving unsaved input. A result for a
  replaced token or code is discarded. Poll diagnostics stay in memory.

## Observed validation on Linux

- `dotnet test native/Planwharf.Engine.Tests -c Release --filter FullyQualifiedName~PhoneSetupTests --nologo`
  passed: 9 tests. Covers error classification, recovery, pairing, token replacement
  during a poll, disabled/missing token, and the shared polling gate.
- `dotnet test native/Planwharf.Native.Tests -c Release --filter FullyQualifiedName~Phone --nologo`
  passed: 26 tests. Covers each setup status in English and Italian, step order,
  save/check ordering, repeated clicks, blank-token retention, background status
  without losing a draft, and reading the live notifier through the facade.
- `dotnet test native/Planwharf.Engine.Tests -c Release --no-build --nologo`
  passed: 4,009 tests, zero failures or skips.
- `dotnet test native/Planwharf.Native.Tests -c Release --no-build --nologo`
  passed: 584 tests, zero failures or skips.
- The native screenshot test rendered the actual Settings panel from sample data.
  The [saved Phone screenshot](../images/phone-settings.png) was visually inspected;
  its PNG dimensions were checked as 1280 × 1100 (274,773 bytes).
- `git diff --check` passed.
- `python3 .agents/check-updates.py` completed. Upstream updates are available in
  both skill collections, including security-review and accessibility; no local
  differences were reported. No skills were updated.

Native compilation reported two CS8619 warnings in unchanged code in
`CSharpEngineConnection.cs` (lines 1138 and 1140).

## For the owner to check:

- GitHub CI on Windows, macOS and Linux.
- A manual pairing and diagnostic check with a real Telegram bot. Automated setup
  tests used injected Telegram responses, not a live bot or personal notebook.
- Push, pull request and merge, when desired. This job creates a local commit only.
