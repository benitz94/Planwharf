'use strict';
// Independent verification of the job 53 restart correction. The companion file
// job53-owner-restart.test.cjs checks that the sequence is present in rounds 2
// and 9. This file checks the edges that presence alone cannot catch: the order
// of the three steps inside one engine change, a refused change that quietly
// restarts, a Resume pressed outside any change, the failure lines, the pass
// checklists, and engine changes hiding in a round that never mentions them.
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const os = require('node:os');

const root = path.join(__dirname, '..');
const OWNER = 'native/porting/jobs/53-notes/owner-test.md';
const SHEET = 'native/porting/jobs/53-phase7-csharp-option.md';
const DESIGN = 'native/porting/jobs/53-notes/interface-design.md';
const OWNER_HEADING = "The owner's test (job 55)";

const SEQUENCE = 'After each engine change, restart Planwharf, confirm the active engine, and verify saved work before continuing or resuming.';
const CHANGE = /Choose \*\*(?:C# \(test\)|Node \(default\))\*\*(?: again)?/g;
// The owner-visible order of one engine change. Presence is not enough: a round
// that verifies saved work and then restarts has lost the point of the check.
// The restart step must be the instruction, not the quoted Settings warning
// "Restart Planwharf to use this choice." — that line is only a screen label and
// it sits before the real step, so a plain substring search would read the order
// of the round wrongly.
const RESTART = /Restart Planwharf(?! to use this choice)/;
const STEPS = [
  ['Restart Planwharf', RESTART],
  ['Confirm the active engine', /Confirm the active engine/],
  ['Verify saved work', /Verify saved work/],
];
const FAILURE_CHECKS = ['before the restart', 'active-engine check', 'saved-work check'];

function textOf(value) {
  if (typeof value !== 'string') return '';
  return value.replace(/^﻿/, '').replace(/\r\n/g, '\n').replace(/\r/g, '\n');
}

function readRepo(rel) {
  return textOf(fs.readFileSync(path.join(root, rel), 'utf8'));
}

function section(source, heading) {
  const text = textOf(source);
  const marks = [...text.matchAll(/^## (.+)$/gm)];
  const found = marks.find(mark => mark[1] === heading);
  if (!found) return '';
  const next = marks.find(mark => mark.index > found.index);
  return text.slice(found.index + found[0].length, next ? next.index : undefined).trim();
}

function roundText(source, number) {
  const text = textOf(source);
  const start = text.search(new RegExp(`(?:^|\\n)(?:#{2,6} |\\*\\*)?Round ${number}\\b`));
  if (start < 0) return '';
  const rest = text.slice(start);
  const next = rest.slice(1).search(/\n(?:#{2,6} |\*\*)?Round \d+\b/);
  return (next < 0 ? rest : rest.slice(0, next + 1)).trim();
}

function changeSpans(body) {
  const text = textOf(body);
  const marks = [...text.matchAll(CHANGE)];
  return marks.map((mark, index) => ({
    index: index + 1,
    at: mark.index,
    text: text.slice(mark.index, marks[index + 1] ? marks[index + 1].index : text.length),
  }));
}

// Everything before the first engine change. In round 9 that is the refusal:
// the owner tries Node while work runs, is refused, and must not restart.
function refusalSpan(body) {
  const text = textOf(body);
  const marks = [...text.matchAll(CHANGE)];
  return marks.length ? text.slice(0, marks[0].index) : text;
}

function assessEdges(label, round, { resume }) {
  const errors = [];
  const body = textOf(round);
  if (!body) return [`${label}: round missing`];
  const spans = changeSpans(body);
  for (const span of spans) {
    const at = STEPS.map(([, pattern]) => span.text.search(pattern));
    for (const [index, [name]] of STEPS.entries()) {
      if (at[index] < 0) errors.push(`${label}: change ${span.index} missing ${name}`);
    }
    if (at.every(value => value >= 0)) {
      for (let i = 1; i < at.length; i += 1) {
        if (at[i] < at[i - 1]) {
          errors.push(`${label}: change ${span.index} has ${STEPS[i][0]} before ${STEPS[i - 1][0]}`);
        }
      }
    }
  }
  const refusal = refusalSpan(body);
  if (spans.length && RESTART.test(refusal)) {
    errors.push(`${label}: restart ordered before the first engine change`);
  }
  if (spans.length && refusal.includes('Press **Resume**')) {
    errors.push(`${label}: Resume pressed before the first engine change`);
  }
  const pressed = body.indexOf('Press **Resume**');
  const verified = body.lastIndexOf('Verify saved work');
  if (resume) {
    if (pressed < 0) errors.push(`${label}: missing Press Resume after the last saved-work check`);
    else if (verified < 0 || pressed < verified) errors.push(`${label}: Resume before the last saved-work check`);
  } else if (pressed >= 0) {
    errors.push(`${label}: Resume is not part of this round`);
  }
  const failureAt = body.search(/Failure/);
  const failure = failureAt < 0 ? '' : body.slice(failureAt);
  if (!failure) errors.push(`${label}: no failure line`);
  for (const check of FAILURE_CHECKS) {
    if (failure && !failure.includes(check)) {
      errors.push(`${label}: failure line omits ${check}`);
    }
  }
  return errors;
}

function flat(source) {
  return textOf(source).replace(/\s+/g, ' ');
}

test('every engine change in the real rounds 2 and 9 restarts, confirms, then verifies', () => {
  const owner = readRepo(OWNER);
  const sheetOwner = section(readRepo(SHEET), OWNER_HEADING);
  assert.notEqual(sheetOwner, '', 'the sheet must still carry the owner test');
  const errors = [
    ...assessEdges('owner-test round 2', roundText(owner, 2), { resume: false }),
    ...assessEdges('owner-test round 9', roundText(owner, 9), { resume: true }),
    ...assessEdges('sheet round 2', roundText(sheetOwner, 2), { resume: false }),
    ...assessEdges('sheet round 9', roundText(sheetOwner, 9), { resume: true }),
  ];
  assert.deepEqual(errors, [], errors.join('\n'));
});

test('engine changes live only in rounds 2 and 9, and both files count the same', () => {
  const owner = readRepo(OWNER);
  const sheetOwner = section(readRepo(SHEET), OWNER_HEADING);
  for (const [label, source] of [['owner-test', owner], ['sheet', sheetOwner]]) {
    for (const number of [1, 3, 4, 5, 6, 7, 8]) {
      const body = roundText(source, number);
      assert.notEqual(body, '', `${label} round ${number} missing`);
      assert.deepEqual(
        changeSpans(body).map(span => span.text.slice(0, 40)),
        [],
        `${label} round ${number} changes the engine without the restart sequence`,
      );
      assert.equal(body.includes(SEQUENCE), false, `${label} round ${number} should not claim the sequence`);
    }
  }
  for (const number of [2, 9]) {
    assert.equal(
      changeSpans(roundText(owner, number)).length,
      changeSpans(roundText(sheetOwner, number)).length,
      `round ${number} has a different number of engine changes in the two files`,
    );
  }
});

test('both pass checklists still require the restart sequence', () => {
  const owner = readRepo(OWNER);
  const tail = owner.slice(owner.indexOf('When the test counts as passed'));
  assert.ok(tail.length > 200, 'the owner test must keep its pass checklist');
  assert.ok(tail.includes(SEQUENCE), 'the owner pass checklist dropped the restart sequence');
  assert.ok(
    flat(readRepo(SHEET)).includes(`Passing also requires the owner-visible restart sequence: ${flat(SEQUENCE).replace('After', 'after')}`),
    'the sheet pass paragraph dropped the restart sequence',
  );
});

// Rewrite one engine change inside a round, so a negative control can be built
// from the real prose instead of a fixture that only looks like it.
function mutateSpan(body, changeIndex, change) {
  const text = textOf(body);
  const spans = changeSpans(text);
  const span = spans[changeIndex - 1];
  assert.ok(span, `change ${changeIndex} must exist to mutate`);
  const after = text.slice(span.at + span.text.length);
  const mutated = text.slice(0, span.at) + change(span.text) + after;
  assert.notEqual(mutated, text, 'a negative control must change the text');
  return mutated;
}

test('a change that verifies before it restarts is caught in the real rounds', () => {
  const round = roundText(readRepo(OWNER), 2);
  const late = mutateSpan(round, 1, span => `${span.replace(RESTART, 'Open Planwharf')}\nRestart Planwharf.\n`);
  const errors = assessEdges('owner-test round 2', late, { resume: false });
  assert.ok(
    errors.includes('owner-test round 2: change 1 has Confirm the active engine before Restart Planwharf'),
    errors.join('\n'),
  );
  const dropped = mutateSpan(round, 1, span => span.replace(new RegExp(RESTART.source, 'g'), 'Open the same window'));
  assert.ok(
    assessEdges('owner-test round 2', dropped, { resume: false })
      .includes('owner-test round 2: change 1 missing Restart Planwharf'),
  );
  // Only the mutated change is blamed; the other two stay clean.
  assert.deepEqual(
    assessEdges('owner-test round 2', dropped, { resume: false })
      .filter(error => /change [23]/.test(error)),
    [],
  );
});

test('a refused change that restarts, or presses Resume, fails round 9', () => {
  const round = roundText(readRepo(OWNER), 9);
  assert.deepEqual(assessEdges('round 9', round, { resume: true }), []);
  const restarted = round.replace(
    'Do not restart. The choice must not stick.',
    'Restart Planwharf now. The choice must not stick.',
  );
  assert.notEqual(restarted, round);
  assert.ok(
    assessEdges('round 9', restarted, { resume: true })
      .includes('round 9: restart ordered before the first engine change'),
  );
  const resumed = round.replace(
    'Press **Stop the crew**.',
    'Press **Resume**. Press **Stop the crew**.',
  );
  assert.notEqual(resumed, round);
  const errors = assessEdges('round 9', resumed, { resume: true });
  assert.ok(errors.includes('round 9: Resume pressed before the first engine change'), errors.join('\n'));
});

test('Resume after the last check, a stray Resume in round 2, and a weakened failure line', () => {
  const owner = readRepo(OWNER);
  const round9 = roundText(owner, 9);
  const early = round9.replace(
    'Verify saved work before continuing or resuming. Only then Press **Resume**.',
    'Press **Resume**. Verify saved work before continuing or resuming.',
  );
  assert.notEqual(early, round9);
  assert.ok(
    assessEdges('round 9', early, { resume: true }).includes('round 9: Resume before the last saved-work check'),
  );
  const noResume = round9.replaceAll('Press **Resume**', 'Press the button');
  assert.ok(
    assessEdges('round 9', noResume, { resume: true })
      .includes('round 9: missing Press Resume after the last saved-work check'),
  );
  const round2 = roundText(owner, 2);
  assert.ok(
    assessEdges('round 2', `${round2}\nPress **Resume**.`, { resume: false })
      .includes('round 2: Resume is not part of this round'),
  );
  for (const check of FAILURE_CHECKS) {
    const weakened = round9.replace(new RegExp(`\\s*,?\\s*${check.replace(/[-]/g, '[-]')}`), '');
    assert.notEqual(weakened, round9, `failure mutation for ${check} must change the text`);
    assert.ok(
      assessEdges('round 9', weakened, { resume: true }).some(error => error.includes(`failure line omits ${check}`)),
      `a failure line without ${check} escaped`,
    );
  }
});

test('the interface note never applies a chosen engine inside the open window', () => {
  const design = section(readRepo(DESIGN), 'Switching while work is active');
  assert.notEqual(design, '', 'the switching section must exist');
  assert.ok(design.includes(SEQUENCE));
  assert.ok(design.includes('Do not restart, and do not change the active engine.'));
  assert.equal(/live engine swap in the open window(?!\.)/.test(design), false);
  const startup = section(readRepo(DESIGN), 'Choice and startup');
  assert.ok(startup.includes('only on a full app restart'), 'startup must keep the restart-only rule');
  assert.ok(startup.includes(SEQUENCE), 'startup must carry the owner-visible sequence');
});

test('the companion verifier also anchors the restart step past the Settings label', () => {
  const source = readRepo('engine/job53-owner-restart.test.cjs');
  assert.match(source, /Restart Planwharf\(\?! to use this choice\)/);
  assert.equal(/span\.includes\(need\)/.test(source), false);
});

test('the three job 53 notes carry no doubled word across a wrapped line', () => {
  const doubled = [];
  for (const rel of [OWNER, SHEET, DESIGN]) {
    const words = textOf(readRepo(rel)).replace(/`[^`]*`/g, ' ');
    for (const match of words.matchAll(/\b([A-Za-z]{2,})\s+\1\b/g)) {
      // "that that" and the like read badly in a click-only test; none is wanted.
      doubled.push(`${rel}: ${match[1]} ${match[1]}`);
    }
  }
  assert.deepEqual(doubled, [], doubled.join('\n'));
});

test('phrases the sheet gate matches on one line are not split by the hard wrap', () => {
  // The sheet is wrapped at about 78 columns and job53-sheet.test.cjs matches
  // several phrases with single-line regexes. Re-wrapping a paragraph can break
  // that gate while the prose stays correct, so name the phrases here and fail
  // with a message that says what happened.
  const sheet = readRepo(SHEET);
  const owner = section(sheet, OWNER_HEADING);
  for (const phrase of ['before job 56', 'exact on-screen words', 'Node (default)', SEQUENCE]) {
    assert.ok(
      owner.includes(phrase) || sheet.includes(phrase),
      `the sheet must keep "${phrase}" on one line; a re-wrap split it`,
    );
  }
});

test('unreadable, empty and non-string notes fail closed instead of passing', () => {
  assert.throws(() => readRepo('native/porting/jobs/53-notes/no-such-note.md'), { code: 'ENOENT' });
  for (const value of [null, undefined, 5, '', {}, []]) {
    assert.deepEqual(assessEdges('owner-test round 2', value, { resume: false }), ['owner-test round 2: round missing']);
  }
  // A round header with nothing under it must not count as a passing round.
  assert.ok(
    assessEdges('round 2', '## Round 2\nChoose **C# (test)**.', { resume: false }).length >= 3,
    'a bare engine change must report every missing step',
  );
});

test('a round truncated mid-sequence loses the steps that were cut', () => {
  const round = roundText(readRepo(OWNER), 9);
  const cutAt = round.indexOf('Confirm the active engine is **Node (default)**');
  assert.ok(cutAt > 0, 'round 9 must still confirm the active engine after the first restart');
  const errors = assessEdges('round 9', round.slice(0, cutAt), { resume: true });
  assert.ok(errors.includes('round 9: change 1 missing Confirm the active engine'), errors.join('\n'));
  assert.ok(errors.includes('round 9: change 1 missing Verify saved work'));
  assert.ok(errors.includes('round 9: missing Press Resume after the last saved-work check'));
  assert.ok(errors.includes('round 9: no failure line'));
});

test('CRLF, a byte-order mark and a copy on disk read the same as the repo file', t => {
  const owner = readRepo(OWNER);
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'job53-restart-'));
  t.after(() => fs.rmSync(dir, { recursive: true, force: true }));
  const file = path.join(dir, 'owner-test.md');
  const crlf = `﻿${owner.replace(/\n/g, '\r\n')}`;
  fs.writeFileSync(file, crlf, 'utf8');
  const copy = textOf(fs.readFileSync(file, 'utf8'));
  assert.equal(copy, owner, 'CRLF and the mark must normalise back to the repo text');
  for (const [number, resume] of [[2, false], [9, true]]) {
    assert.deepEqual(assessEdges(`copy round ${number}`, roundText(copy, number), { resume }), []);
  }
  // A lone carriage return, as a careless editor can leave behind, also reads.
  fs.writeFileSync(file, owner.replace(/\n/g, '\r'), 'utf8');
  assert.deepEqual(
    assessEdges('cr round 9', roundText(textOf(fs.readFileSync(file, 'utf8')), 9), { resume: true }),
    [],
  );
});

test('interleaved and parallel assessments stay independent of each other', async () => {
  const owner = readRepo(OWNER);
  const good = roundText(owner, 9);
  const broken = good.replace('Do not restart. The choice must not stick.', 'Restart Planwharf now.');
  assert.notEqual(broken, good);
  // changeSpans shares one global regex; matchAll must not leak lastIndex between
  // calls, and a failing copy must not colour the next good copy.
  for (let pass = 0; pass < 25; pass += 1) {
    assert.equal(changeSpans(good).length, 2, `pass ${pass}: good copy lost a change`);
    assert.deepEqual(assessEdges('good', good, { resume: true }), [], `pass ${pass}: good copy failed`);
    assert.equal(changeSpans(broken).length, 2, `pass ${pass}: broken copy lost a change`);
    assert.deepEqual(
      assessEdges('broken', broken, { resume: true }),
      ['broken: restart ordered before the first engine change'],
      `pass ${pass}: broken copy drifted`,
    );
  }
  const results = await Promise.all(
    Array.from({ length: 40 }, (unused, index) => Promise.resolve().then(() => (
      assessEdges('parallel', index % 2 ? broken : good, { resume: true })
    ))),
  );
  for (const [index, errors] of results.entries()) {
    assert.deepEqual(
      errors,
      index % 2 ? ['parallel: restart ordered before the first engine change'] : [],
      `parallel copy ${index} drifted`,
    );
  }
});
