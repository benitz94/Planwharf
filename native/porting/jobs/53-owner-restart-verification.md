# Independent check of the job 53 restart correction

A second worker read the job again, ran the tests that were already there, and
then looked only at what those tests do not cover. The correction itself held
up: rounds 2 and 9 of `53-notes/owner-test.md` and of the owner test inside
`53-phase7-csharp-option.md`, the switch notes in `53-notes/interface-design.md`
and in the sheet, and the review record all say the same thing.

## What was already covered

`engine/job53-owner-restart.test.cjs` checks that every engine change in rounds
2 and 9 names the restart, the active-engine check and the saved-work check,
that the switch notes keep the five lines in order, that a refused change does
not restart, and that the recorded review comes from grok-4.6 and agrees.
All 35 tests of the four job 53 files passed before any change was made.

## Gaps found, and what now covers them

`engine/job53-restart-edges.test.cjs` (new) covers:

- The order of the three steps inside one engine change. Presence was checked;
  order was not. A round could verify saved work and restart afterwards.
- The quoted Settings warning **Restart Planwharf to use this choice.** sits
  inside round 2's first engine change, before the real step. A plain substring
  search for “Restart Planwharf” therefore passed even with the restart step
  deleted. Both verifiers now match the step and skip that label.
- A restart or a **Press Resume** before the first engine change, where round 9
  must only be refused.
- **Press Resume** anywhere before the last saved-work check of the round.
- The failure lines: each of the four rounds must fail on continuing before the
  restart, before the active-engine check, and before the saved-work check.
- Both pass checklists, which repeat the sequence and were unchecked.
- Engine changes hiding in rounds 1 and 3 to 8, which must not change engines.
- Fail-closed paths: a missing file, a non-string, a bare round header, and a
  round truncated in the middle of a change.
- CRLF, a byte-order mark, a lone carriage return, and a copy read from disk.
- Interleaved and parallel assessments, so the shared global match pattern
  cannot leak position between copies and a failing copy cannot colour a
  passing one.

## What was fixed

- `engine/job53-owner-restart.test.cjs`: the restart step is matched past the
  quoted Settings warning, so deleting the step is now caught.
- `53-phase7-csharp-option.md`: the closing paragraph said “a job in the work
  list before before job 56”. The wrap was moved so the sentence reads once and
  the sheet gate still finds “before job 56” on one line. A doubled-word check
  over the three notes now guards that class of slip.

A leftover scratch folder `engine/.job53-sheet-LEv3LS/`, a half-written sheet
fixture from the run that was stopped, was deleted. It was test scratch, not
source.

## Tests

`node --test engine/job53-restart-edges.test.cjs engine/job53-owner-restart.test.cjs engine/job53-sheet.test.cjs engine/job53-notes.test.cjs engine/job53-handover.test.cjs`
— 49 tests, 0 failures. `git diff --check` reports no whitespace errors.
