# Review of the job 53 restart correction

Reviewer model: grok-4.6. The author of the correction was grok-4.7. The reviewer read the files and did not edit them.

## First pass

Model: grok-4.6
Verdict: changes

- `native/porting/jobs/53-notes/owner-test.md`: Round 9 treated a confirm-stop-and-switch prompt as the same rule. That path accepted a change while work was running. The interface note and the sheet require a refusal while work is running, no automatic stop, no restart, and an unchanged active engine.
- `native/porting/jobs/53-phase7-csharp-option.md`: Round 9’s failure line omitted the active-engine check. It failed only if the tester continued or pressed Resume before the restart or the saved-work check. The owner test also fails when that happens before the active-engine check.

Those two mismatches were corrected before the second pass. A confirm-stop-and-switch while work is running is now a refusal in the owner test, the interface note, and the sheet. The sheet round 9 failure line names the restart, the active-engine check, and the saved-work check.

## Second pass

Model: grok-4.6
Verdict: agree

The two earlier mismatches are gone. Round 9 in the owner test treats a confirm-stop-and-switch while work is running as a different case from the restart-after-change rule. The sheet round 9 failure line names the restart, the active-engine check, and the saved-work check. The three documents describe the same sequence.

Restart sequence in rounds 2 and 9:

> After each engine change, restart Planwharf, confirm the active engine, and verify saved work before continuing or resuming.

Round 9 also states the refused-change case:

> A refused change is not an engine change: do not restart for it. A confirm-stop-and-switch while work is running is not this rule. Cancel it. The active engine stays unchanged. Do not restart.

Restart sequence in the switch notes (`interface-design.md` and the sheet):

> While work or a reply is running, refuse the change. Do not restart, and do not change the active engine.
> After Stop has saved the work, choosing an engine saves the next start only. It does not change the engine that is running.
> After each engine change, restart Planwharf, confirm the active engine, and verify saved work before continuing or resuming.
> Resume is not automatic. The owner presses Resume only after that check.
> A confirm-stop-and-switch while work is running is not this rule. Cancel it. The active engine stays unchanged. Do not restart.
