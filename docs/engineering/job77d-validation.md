# Job 77d validation: Telegram uses Team's display names

Cause: the phone snapshot carried the stored state's models and leads. Display
names with account suffixes (such as ` Business`) come only from the Team roster.

Change: the phone snapshot now takes model names from the roster and each
project's lead label from the same call Team uses. Stored models the roster no
longer lists keep their name; unknown ids stay as ids; blank assignments stay
empty; without a roster the stored names are used.

## Observed on Linux, 14 December 2026

- `dotnet build native/Planwharf.Native.Tests --no-incremental`: 0 warnings, 0
  errors (two older nullability warnings in `CSharpEngineConnection.cs` fixed).
- `dotnet test native/Planwharf.Native.Tests --filter "FullyQualifiedName~Phone|FullyQualifiedName~Telegram"`:
  40 passed, 0 failed.
- `dotnet test native/Planwharf.Native.Tests`: 599 passed, 0 failed.
- With the phone temporarily wired to the old snapshot, the four `Telegram_`
  alert cases in the new tests failed.
- `git diff --check`: no output.

Not run: the Engine and FakeCli test projects (no code there changed), Windows
and macOS CI, and a real Telegram message.
