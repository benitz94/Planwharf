'use strict';
// The plan checks of job 78 live here, not in the native app tests, so a change to the plan
// runs only the quick offline check and not the builds on every system.
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

const root = path.resolve(__dirname, '..');
const read = rel => fs.readFileSync(path.join(root, rel), 'utf8');

test('jobs 77c and 77d are marked done in the plan', () => {
  const plan = read('docs/NEXT-WORK.md');
  assert.match(plan, /### Where we are \(/);
  assert.ok(plan.includes('77c and 77d (#319)'));
  for (const job of ['77c', '77d']) {
    const lines = plan.split('\n').filter(line => line.startsWith(`- **${job} — `));
    assert.equal(lines.length, 1, job);
    assert.ok(lines[0].includes('Done (#319)'), job);
    assert.ok(!lines[0].includes('Done locally'), job);
  }
});

test('the job 78 sheet splits the job into four parts and the plan names their branches', () => {
  const sheet = read('native/porting/jobs/78-look-sections.md');
  for (const part of ['78a', '78b', '78c', '78d', 'Look.Section', 'SectionCards']) assert.ok(sheet.includes(part), part);
  const plan = read('docs/NEXT-WORK.md');
  for (const text of ['Done (#319)', 'feat/look-sections-settings', 'feat/look-sections-decisions', 'feat/look-sections-chat'])
    assert.ok(plan.includes(text), text);
});
