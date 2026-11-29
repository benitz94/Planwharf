'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

// Job 53 handover. Jobs 54–56 stay pending here; update this gate in the same
// change that moves one of them off "To do". Do not require a pull-request number.
const root = path.join(__dirname, '..');
const planPath = path.join(root, 'native/porting/PLAN.md');
const workPath = path.join(root, 'docs/NEXT-WORK.md');

const sheetDone = 'Sheet done: job 53 (#?); pending: jobs 54 (C# as an option), 55 (owner\'s test), 56 (C# the default)';
const stillTodo = 'To do: jobs 53 (sheet), 54 (C# as an option), 55 (owner\'s test), 56 (C# the default)';

function textOf(value) {
  if (typeof value !== 'string') return '';
  return value.replace(/^\uFEFF/, '').replace(/\r\n/g, '\n').replace(/\r/g, '\n');
}

function phaseStatus(input, phase) {
  const line = textOf(input).split('\n').find(row => row.startsWith('|') && row.includes(`**${phase}.`));
  if (!line) return null;
  const cells = line.split('|').slice(1, -1).map(cell => cell.trim());
  return cells.at(-1) ?? '';
}

function workRow(input, job) {
  const line = textOf(input).split('\n').find(row => new RegExp(`^\\|\\s*${job}\\s*\\|`).test(row));
  if (!line) return null;
  const cells = line.split('|').slice(1, -1).map(cell => cell.trim());
  return { branch: cells.at(-2) ?? '', status: cells.at(-1) ?? '' };
}

function assessPhase(status) {
  const errors = [];
  if (status == null || status === '') {
    errors.push('phase 7 status missing');
    return errors;
  }
  const clauses = status.split(';').map(part => part.trim()).filter(Boolean);
  if (!clauses.some(part => /^Sheet done: job 53\b/.test(part))) errors.push('job 53 must be Sheet done');
  if (clauses.some(part => /^To do: jobs? 53\b/.test(part))) errors.push('job 53 is still to do');
  const pending = clauses.find(part => /^pending:/i.test(part)) || '';
  if (!pending) errors.push('jobs 54, 55 and 56 must stay pending');
  else if (/\bdone\b/i.test(pending)) errors.push('pending clause must not mark a job done');
  for (const job of [54, 55, 56]) {
    if (pending && !new RegExp(`\\b${job}\\b`).test(pending)) errors.push(`job ${job} is not pending`);
    if (clauses.some(part => /^(?:Done|Sheet done)\b/.test(part) && new RegExp(`\\b${job}\\b`).test(part))) {
      errors.push(`job ${job} must not be done`);
    }
  }
  return errors;
}

function assessWork(input) {
  const errors = [];
  const sheet = workRow(input, 53);
  if (!sheet) errors.push('work list row 53 missing');
  else {
    if (!/^Sheet done\b/.test(sheet.status)) errors.push('work list job 53 must be Sheet done');
    if (sheet.branch !== '`port/53-sheet`') errors.push('work list job 53 branch must be port/53-sheet');
  }
  for (const job of [54, 55, 56]) {
    const row = workRow(input, job);
    if (!row) errors.push(`work list row ${job} missing`);
    else if (row.status !== 'To do') errors.push(`work list job ${job} must stay To do`);
  }
  return errors;
}

function assess(plan, work) {
  return [...assessPhase(phaseStatus(plan, 7)), ...assessWork(work)];
}

function planWith(status) {
  return [
    '| Phase | What | Status |',
    '|---|---|---|',
    '| **6. Orchestrator** | The file. | Done: jobs 46 to 52 (#244 to #251) |',
    `| **7. The native app runs the C# engine** | The window calls the engine. | ${status} |`,
    '| **8. Removal, in one go** | Delete them together. | To do |',
  ].join('\n');
}

function workWith(statuses) {
  return [53, 54, 55, 56].filter(job => statuses[job] != null).map(job => {
    const branch = job === 55 ? '—' : job === 53 ? '`port/53-sheet`' : `\`port/${job}-later\``;
    return `| ${job} | 7. | Work for ${job} | ${branch} | ${statuses[job]} |`;
  }).join('\n');
}

const goodWork = () => workWith({ 53: 'Sheet done (#?)', 54: 'To do', 55: 'To do', 56: 'To do' });

test('phase 7 marks job 53 Sheet done and leaves jobs 54 to 56 pending', () => {
  const plan = fs.readFileSync(planPath, 'utf8');
  const work = fs.readFileSync(workPath, 'utf8');
  assert.deepEqual(assess(plan, work), []);
  assert.match(phaseStatus(plan, 6), /^Done: jobs 46 to 52/);
  assert.match(phaseStatus(plan, 4), /real-program test in phase 7/);
  assert.equal(phaseStatus(plan, 8), 'To do');
  assert.equal(workRow(work, 54).status, 'To do');
  assert.equal(workRow(work, 55).status, 'To do');
  assert.equal(workRow(work, 56).status, 'To do');
});

test('the old to-do line, a closed phase, and a finished later job all fail', () => {
  const work = goodWork();
  assert.deepEqual(assess(planWith(sheetDone), work), []);
  assert.ok(assess(planWith(stillTodo), work).includes('job 53 must be Sheet done'));
  assert.ok(assess(planWith(stillTodo), work).includes('job 53 is still to do'));
  const closed = 'Done: jobs 53 (sheet), 54 (C# as an option), 55 (owner\'s test), 56 (C# the default)';
  const closedErrors = assess(planWith(closed), work);
  assert.ok(closedErrors.includes('job 53 must be Sheet done'));
  assert.ok(closedErrors.includes('job 54 must not be done'));
  assert.ok(closedErrors.includes('job 55 must not be done'));
  assert.ok(closedErrors.includes('job 56 must not be done'));
  const dropped = 'Sheet done: job 53 (#?); pending: jobs 55 (owner\'s test), 56 (C# the default)';
  assert.ok(assess(planWith(dropped), work).includes('job 54 is not pending'));
  const earlyDone = 'Sheet done: job 53 (#?); Done: job 54 (#1); pending: jobs 55 (owner\'s test), 56 (C# the default)';
  assert.ok(assess(planWith(earlyDone), work).includes('job 54 must not be done'));
  assert.ok(assess(planWith(earlyDone), work).includes('job 55 is not pending') === false);
  const marked = 'Sheet done: job 53 (#?); pending: jobs 54 is done, 55 (owner\'s test), 56 (C# the default)';
  assert.ok(assess(planWith(marked), work).includes('pending clause must not mark a job done'));
  const work54 = workWith({ 53: 'Sheet done (#?)', 54: 'Done (#1)', 55: 'To do', 56: 'To do' });
  assert.ok(assess(planWith(sheetDone), work54).includes('work list job 54 must stay To do'));
  const work53 = workWith({ 53: 'To do', 54: 'To do', 55: 'To do', 56: 'To do' });
  assert.ok(assess(planWith(sheetDone), work53).includes('work list job 53 must be Sheet done'));
  const branch = work.replace('`port/53-sheet`', '`port/53-other`');
  assert.ok(assess(planWith(sheetDone), branch).includes('work list job 53 branch must be port/53-sheet'));
  assert.equal(assess(planWith(earlyDone), work).includes('job 55 is not pending'), false);
});

test('blank plans, odd line endings and a repaired status stay independent', async () => {
  const work = goodWork();
  assert.ok(assess('', work).includes('phase 7 status missing'));
  assert.ok(assess(planWith(sheetDone), '').includes('work list row 53 missing'));
  assert.ok(assess(planWith(sheetDone), 'not a table').includes('work list row 53 missing'));
  for (const value of [null, undefined, 5, {}]) {
    assert.doesNotThrow(() => assess(value, value));
    assert.ok(assess(value, work).includes('phase 7 status missing'));
  }
  const crWork = work.replaceAll('\n', '\r\n');
  assert.deepEqual(assess(`\uFEFF${planWith(sheetDone).replaceAll('\n', '\r')}`, crWork), []);
  const broken = planWith(stillTodo);
  assert.ok(assess(broken, work).length > 0);
  assert.deepEqual(assess(broken.replace(stillTodo, sheetDone), work), []);
  const missingRow = workWith({ 53: 'Sheet done (#?)', 54: 'To do', 56: 'To do' });
  assert.ok(assess(planWith(sheetDone), missingRow).includes('work list row 55 missing'));
  const results = await Promise.all([
    Promise.resolve().then(() => assess(planWith(sheetDone), work)),
    Promise.resolve().then(() => assess(planWith(stillTodo), work)),
    Promise.resolve().then(() => assess(planWith(sheetDone), workWith({
      53: 'Sheet done (#?)', 54: 'To do', 55: 'Done', 56: 'To do',
    }))),
  ]);
  assert.deepEqual(results[0], []);
  assert.ok(results[1].includes('job 53 must be Sheet done'));
  assert.ok(results[2].includes('work list job 55 must stay To do'));
  assert.equal(results[2].includes('work list job 54 must stay To do'), false);
  assert.deepEqual(assess(planWith(sheetDone), work), []);
  assert.deepEqual(assess(fs.readFileSync(planPath, 'utf8'), fs.readFileSync(workPath, 'utf8')), []);
});
