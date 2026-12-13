# Job 77a retry validation

This retry resumes the implementation slice at commit `324088a` on
`fix/settings-and-phone-no-ollama`. Its parent is the requested base, `8c34f6b`.
The working tree was clean at session start.

The previous handoff reports that result validation rejected three paths which
the implementation deliberately deleted or moved. The retry will list existing
delivery files in its structured result and describe removals separately. It
will not restore retired runtime code to satisfy a file-existence check.

## Scope

Preserve the implementation and historical evidence, rerun the available local
checks, and record their observed results here. Job 77a covers removal of local
Phone replies and routing questions to the project's exact crew lead. Remaining
job 77 UI and polling work stays separate. Independent verification is a later
slice.

## Checks

- `python3 .agents/check-updates.py`: passed, exit 0. Updates are available for
  ECC security-review/accessibility and several Matt Pocock skills. No local
  differences were reported; no updates were installed.
- `dotnet test native/Planwharf.Engine.Tests --verbosity quiet --logger 'trx;LogFileName=job77a-retry-engine.trx' --results-directory engineering-logs/job77a`:
  passed 3,985, failed 0, skipped 0.
- `dotnet test native/Planwharf.FakeCli.Tests --verbosity quiet --logger 'trx;LogFileName=job77a-retry-fakecli.trx' --results-directory engineering-logs/job77a`:
  passed 64, failed 0, skipped 0.
- `dotnet build native/Planwharf.Engine --verbosity quiet`: passed, zero warnings
  and errors.
- `node --test engine/parity.test.cjs`: passed 5, failed 0.
- `node native/porting/parity/record.cjs --check`: passed, exit 0.
- A Python assertion check confirmed the branch and base, job 76's table entry
  as Done (#312), the three intended removals, byte-identical retired parity,
  and unchanged JavaScript. Its first run used an incorrect Markdown heading
  assumption and failed; the corrected table-row check passed.
- `dotnet test native/Planwharf.Native.Tests --verbosity quiet --logger 'trx;LogFileName=job77a-retry-native.trx' --results-directory engineering-logs/job77a`:
  passed 566, failed 0, skipped 0. The build emitted two CS8619 nullability
  warnings in unchanged callbacks at `CSharpEngineConnection.cs:1137,1139`.
- `git diff --check`: passed, exit 0.

New TRX files use the `job77a-retry-` prefix in `engineering-logs/job77a/` so the
original execution evidence is preserved. All three suite counts were also
checked by parsing the new TRX files. The regenerated headless Phone settings
image was opened and inspected: notification and pairing controls remain,
with Save and Send test alert, and no local-model controls.

## Outcome

No additional implementation changes were required for this retry. Existing
automated coverage passed for owner pairing, exact project/model routing,
ignored model actions, failed replies, in-flight revocation, legacy settings and
memory preservation, removed probe routes, and headless Settings rendering.
The provider tests exercise restricted launch arguments and fake API replies;
they do not prove installed CLI compatibility or operating-system isolation.

The implementation remains in `324088a`; this retry adds only its own validation
report. The new structured result lists existing delivery files, with the two
deleted C# files and moved parity source described in the summary instead.
Independent verification remains the next slice. No push or merge was performed.

## For the owner to check

GitHub CI on Windows, macOS and Linux, live Telegram and installed provider CLI
compatibility are not run here. Push, pull request and merge remain owner
actions. No personal notebook or live bot is used for validation.
