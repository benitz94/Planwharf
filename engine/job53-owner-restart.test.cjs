'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

const root = path.join(__dirname, '..');
const ownerPath = 'native/porting/jobs/53-notes/owner-test.md';
const designPath = 'native/porting/jobs/53-notes/interface-design.md';
const sheetPath = 'native/porting/jobs/53-phase7-csharp-option.md';
const switchHeading = 'The same data folder, and work that is running when the owner switches';
const ownerHeading = "The owner's test (job 55)";

const SEQUENCE = 'After each engine change, restart Planwharf, confirm the active engine, and verify saved work before continuing or resuming.';
const SWITCH_LINES = [
  'While work or a reply is running, refuse the change. Do not restart, and do not change the active engine.',
  'After Stop has saved the work, choosing an engine saves the next start only. It does not change the engine that is running.',
  SEQUENCE,
  'Resume is not automatic. The owner presses Resume only after that check.',
];
const CHANGE = /Choose \*\*(?:C# \(test\)|Node \(default\))\*\*(?: again)?/g;
const STEP = ['Restart Planwharf', 'Confirm the active engine', 'Verify saved work'];
// "Restart Planwharf to use this choice." is the quoted Settings warning that
// round 2 reads before it restarts, not the restart step itself. Match the step
// so deleting it cannot be covered by that label.
const STEP_PATTERN = {
  'Restart Planwharf': /Restart Planwharf(?! to use this choice)/,
  'Confirm the active engine': /Confirm the active engine/,
  'Verify saved work': /Verify saved work/,
};

function textOf(value) {
  if (typeof value !== 'string') return '';
  return value.replace(/^\uFEFF/, '').replace(/\r\n/g, '\n').replace(/\r/g, '\n');
}

function readRepo(rel) {
  return textOf(fs.readFileSync(path.join(root, rel), 'utf8'));
}

function section(text, heading) {
  const source = textOf(text);
  const matches = [...source.matchAll(/^## (.+)$/gm)];
  const found = matches.find(match => match[1] === heading);
  if (!found) return '';
  const next = matches.find(match => match.index > found.index);
  return source.slice(found.index + found[0].length, next?.index).trim();
}

function roundText(source, number) {
  const text = textOf(source);
  const start = text.search(new RegExp(`(?:^|\\n)(?:#{2,6} |\\*\\*)?Round ${number}\\b`));
  if (start < 0) return '';
  const rest = text.slice(start);
  const next = rest.slice(1).search(/\n(?:#{2,6} |\*\*)?Round \d+\b/);
  return (next < 0 ? rest : rest.slice(0, next + 1)).trim();
}

function assessRound(label, round, choices, resume) {
  const errors = [];
  const body = textOf(round);
  if (!body) return [`${label}: round missing`];
  if (!body.includes(SEQUENCE)) errors.push(`${label}: missing restart sequence`);
  const marks = [...body.matchAll(CHANGE)];
  if (marks.length !== choices) {
    errors.push(`${label}: expected ${choices} engine changes, found ${marks.length}`);
  }
  if (label.endsWith('round 9')) {
    const refused = body.indexOf('Do not restart');
    const first = marks[0]?.index ?? body.length;
    if (refused < 0 || refused > first) errors.push(`${label}: refused change must say do not restart before the next choice`);
  }
  for (const [index, mark] of marks.entries()) {
    const span = body.slice(mark.index, marks[index + 1]?.index ?? body.length);
    for (const need of STEP) {
      if (span.search(STEP_PATTERN[need]) < 0) errors.push(`${label}: change ${index + 1} missing ${need}`);
    }
    const verifyAt = span.indexOf('Verify saved work');
    const resumeAt = span.indexOf('Press **Resume**');
    if (resumeAt !== -1 && (verifyAt === -1 || resumeAt < verifyAt)) {
      errors.push(`${label}: Resume before saved work is verified`);
    }
  }
  const pressed = body.includes('Press **Resume**');
  if (resume && !pressed) errors.push(`${label}: missing Press Resume after the saved-work check`);
  if (!resume && pressed) errors.push(`${label}: Resume is not part of this round`);
  return errors;
}

function assessSwitch(label, source) {
  const errors = [];
  const body = textOf(source);
  let previous = -1;
  for (const line of SWITCH_LINES) {
    const at = body.indexOf(line);
    if (at < 0) errors.push(`${label}: missing switch line: ${line}`);
    else if (at < previous) errors.push(`${label}: switch line out of order: ${line}`);
    if (at >= 0) previous = at;
  }
  if (/without (?:a |an )?restart/i.test(body) || /same window without/i.test(body)) {
    errors.push(`${label}: switch text applies the engine without a restart`);
  }
  return errors;
}

function assessPair(owner, sheet, design) {
  const ownerText = textOf(owner);
  const sheetText = textOf(sheet);
  const designText = textOf(design);
  const sheetOwner = section(sheetText, ownerHeading);
  const errors = [
    ...assessRound('owner-test round 2', roundText(ownerText, 2), 3, false),
    ...assessRound('owner-test round 9', roundText(ownerText, 9), 2, true),
    ...assessRound('sheet round 2', roundText(sheetOwner, 2), 3, false),
    ...assessRound('sheet round 9', roundText(sheetOwner, 9), 2, true),
    ...assessSwitch('interface-design', section(designText, 'Switching while work is active') || designText),
    ...assessSwitch('sheet switch', section(sheetText, switchHeading)),
  ];
  for (const number of [2, 9]) {
    const left = roundText(ownerText, number).includes(SEQUENCE);
    const right = roundText(sheetOwner, number).includes(SEQUENCE);
    if (left !== right) errors.push('owner-test and sheet rounds disagree on the restart sequence');
  }
  return errors;
}

function goodRound(number, choices, resume) {
  const names = ['C# (test)', 'Node (default)', 'C# (test)'];
  const steps = names.slice(0, choices).map((name, index) => {
    const again = index > 0 && name === 'C# (test)' ? ' again' : '';
    return [
      `Choose **${name}**${again}.`,
      'Restart Planwharf.',
      'Confirm the active engine.',
      'Verify saved work before continuing or resuming.',
      resume && index === choices - 1 ? 'Press **Resume**.' : 'Do not press Resume yet.',
    ].join('\n');
  });
  const refused = number === 9
    ? 'Try Node while work runs. Do not restart. The active engine stays C# (test).'
    : '';
  return `### Round ${number}\n${SEQUENCE}\n${refused}\n${steps.join('\n')}\n`;
}

function goodBundle() {
  const owner = `# Owner test\n${goodRound(2, 3, false)}\n${goodRound(9, 2, true)}\n`;
  const design = `## Switching while work is active\n${SWITCH_LINES.join('\n')}\n`;
  const sheet = `## ${switchHeading}\n${SWITCH_LINES.join('\n')}\n## ${ownerHeading}\n${goodRound(2, 3, false)}\n${goodRound(9, 2, true)}\n`;
  return { owner, design, sheet };
}

test('job 53 rounds 2 and 9 and the switch notes share one restart sequence', () => {
  const errors = assessPair(readRepo(ownerPath), readRepo(sheetPath), readRepo(designPath));
  assert.deepEqual(errors, [], errors.join('\n'));
});

test('a complete restart sequence passes, and dropping one step fails that change only', () => {
  const bundle = goodBundle();
  assert.deepEqual(assessPair(bundle.owner, bundle.sheet, bundle.design), []);
  const dropped = bundle.owner.replace('Restart Planwharf.', 'Open the same window.');
  const errors = assessPair(dropped, bundle.sheet, bundle.design);
  assert.ok(errors.some(error => error.includes('owner-test round 2: change 1 missing Restart Planwharf')));
  assert.equal(errors.some(error => error.startsWith('sheet ')), false);
});

test('Resume before the saved-work check fails, including a refused change that restarts', () => {
  const bundle = goodBundle();
  const early = bundle.owner.replace(
    'Verify saved work before continuing or resuming.\nPress **Resume**.',
    'Press **Resume**.\nVerify saved work before continuing or resuming.',
  );
  assert.ok(assessPair(early, bundle.sheet, bundle.design)
    .includes('owner-test round 9: Resume before saved work is verified'));
  const restartedRefusal = bundle.owner.replace('Do not restart.', 'Restart Planwharf now.');
  assert.ok(assessPair(restartedRefusal, bundle.sheet, bundle.design)
    .includes('owner-test round 9: refused change must say do not restart before the next choice'));
  assert.ok(assessRound('owner-test round 2', goodRound(2, 3, true), 3, false)
    .includes('owner-test round 2: Resume is not part of this round'));
});

test('switch lines out of order, an immediate engine, and a missing sheet round fail closed', () => {
  const bundle = goodBundle();
  const reversed = bundle.design.replace(SWITCH_LINES[2], '').replace(
    SWITCH_LINES[0],
    `${SWITCH_LINES[2]}\n${SWITCH_LINES[0]}`,
  );
  assert.ok(assessPair(bundle.owner, bundle.sheet, reversed)
    .some(error => error.includes('interface-design: switch line out of order')));
  const immediate = `${bundle.design}\nThe choice applies in the same window without a restart.\n`;
  assert.ok(assessPair(bundle.owner, bundle.sheet, immediate)
    .includes('interface-design: switch text applies the engine without a restart'));
  const cut = bundle.sheet.replace(goodRound(9, 2, true), '### Round 9\nSwitch and press Resume.\n');
  const errors = assessPair(bundle.owner, cut, bundle.design);
  assert.ok(errors.includes('sheet round 9: missing restart sequence'));
  assert.ok(errors.includes('owner-test and sheet rounds disagree on the restart sequence'));
  assert.deepEqual(assessPair('', '', ''), [
    'owner-test round 2: round missing',
    'owner-test round 9: round missing',
    'sheet round 2: round missing',
    'sheet round 9: round missing',
    'interface-design: missing switch line: While work or a reply is running, refuse the change. Do not restart, and do not change the active engine.',
    'interface-design: missing switch line: After Stop has saved the work, choosing an engine saves the next start only. It does not change the engine that is running.',
    `interface-design: missing switch line: ${SEQUENCE}`,
    'interface-design: missing switch line: Resume is not automatic. The owner presses Resume only after that check.',
    'sheet switch: missing switch line: While work or a reply is running, refuse the change. Do not restart, and do not change the active engine.',
    'sheet switch: missing switch line: After Stop has saved the work, choosing an engine saves the next start only. It does not change the engine that is running.',
    `sheet switch: missing switch line: ${SEQUENCE}`,
    'sheet switch: missing switch line: Resume is not automatic. The owner presses Resume only after that check.',
  ]);
});

test('a confirm-stop-and-switch while work runs stays a refusal in every copy', () => {
  const refusal = 'A confirm-stop-and-switch while work is running is not this rule.';
  const owner9 = roundText(readRepo(ownerPath), 9);
  const sheet9 = roundText(section(readRepo(sheetPath), ownerHeading), 9);
  const design = section(readRepo(designPath), 'Switching while work is active');
  const sheetSwitch = section(readRepo(sheetPath), switchHeading);
  for (const [label, body] of [['owner-test', owner9], ['sheet round', sheet9], ['design', design], ['sheet switch', sheetSwitch]]) {
    assert.ok(body.includes(refusal), `${label} still treats stop-and-switch as allowed`);
  }
  assert.equal(owner9.includes('that is the same rule'), false);
  const failure = sheet9.slice(sheet9.indexOf('Failure'));
  assert.ok(failure.includes('active-engine check'));
  const dropped = owner9.replaceAll(refusal, 'A confirm-stop-and-switch is the same rule.');
  assert.equal(dropped.includes(refusal), false);
});

test('the recorded review comes from grok-4.6 and agrees after the refusal fix', () => {
  const review = readRepo('native/porting/jobs/53-owner-restart-review.md');
  assert.match(review, /Reviewer model: grok-4\.6/);
  assert.match(review, /Verdict: changes/);
  assert.match(review, /Verdict: agree/);
  assert.equal(/Reviewer model: grok-4\.7/.test(review), false);
  const dropped = review.replace('Verdict: agree', 'Verdict: pending');
  assert.equal(/Verdict: agree/.test(dropped), false);
});

test('a byte-order mark, blank overrides and round 4 do not satisfy rounds 2 and 9', () => {
  const bundle = goodBundle();
  assert.deepEqual(assessPair(`\uFEFF${bundle.owner}`, bundle.sheet, bundle.design), []);
  const decoy = bundle.owner
    .replace('# Owner test\n', '# Owner test\n## Round 4\nRestart Planwharf. Confirm the active engine. Verify saved work.\n')
    .replace(goodRound(2, 3, false), '### Round 2\nLook at the open window.\n');
  const decoyErrors = assessPair(decoy, bundle.sheet, bundle.design);
  assert.ok(decoyErrors.includes('owner-test round 2: missing restart sequence'));
  assert.equal(decoyErrors.some(error => error.includes('round 4')), false);
  assert.deepEqual(assessPair(null, undefined, 5).slice(0, 2), [
    'owner-test round 2: round missing',
    'owner-test round 9: round missing',
  ]);
});
