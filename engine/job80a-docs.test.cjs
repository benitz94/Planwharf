'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

const root = path.resolve(__dirname, '..');
const validation = path.join('native', 'porting', 'jobs', '80a-validation.md');
const plan = path.join('docs', 'NEXT-WORK.md');
const progress = path.join('docs', 'BUILT-WITH-PLANWHARF.md');
const design = path.join('docs', 'design', 'new-look', 'NEW-LOOK.md');
const gate = path.join('docs', 'engineering', 'job80a-main-delta-gate.md');
const verifier = path.join('docs', 'engineering', 'job80a-configured-verifier.md');
const read = file => fs.readFileSync(path.join(root, file), 'utf8');

test('job 80a is listed once as completed in both views of the work plan', () => {
  const markdown = read(plan);
  const rows = markdown.match(/^\| 80a \|[^\r\n]+/gm);
  const entries = markdown.match(/^- \*\*80a — [^\r\n]+/gm);
  assert.equal(rows?.length, 1);
  assert.equal(entries?.length, 1);
  assert.match(rows[0], /\| Done \(#353, #402, #403\) \|$/);
  assert.match(entries[0], /^- \*\*80a — Done \(#353, #402, #403\)\./);
});

test('job 80a validation carries the final gate identity and the dated result totals', () => {
  const record = read(validation);
  const gateReport = read(gate);
  const finalReport = read(verifier);
  const identity = /\| (?:Pinned `origin\/main`|Candidate patch SHA-256|Reconstructed candidate Git tree) \| `([a-f0-9]+)`/g;
  const finalIdentities = [...gateReport.split('isolated verification gate (`attempt-314`)')[1].matchAll(identity)];
  assert.equal(finalIdentities.length, 3);
  for (const [, value] of finalIdentities) {
    assert.ok(finalReport.includes(value), `Final verifier is missing ${value}`);
    assert.ok(record.includes(value), `Validation record is missing ${value}`);
  }
  assert.match(record, /Unqualified pass[^\n]*six-file overlay[^\n]*`f83b72e`/i);
  assert.match(record, /126\/126[^\n]*ChatCrewDecisionCoexistenceTests` `10`/);
  assert.match(record, /859\/859/);
  assert.match(record, /4,320\/4,320/);
  assert.match(record, /466 `PASS`[^\n]*`0` `FAIL`/);
  assert.match(record, /Eight fresh synthetic EN\/IT captures/);
});

test('job 80a documents link to the evidence relevant to their readers', () => {
  const expectedLinks = [
    [validation, [gate, verifier]],
    [plan, [validation, gate, verifier]],
    [progress, [validation, gate, verifier]],
    [design, [validation, verifier]],
  ];
  for (const [file, targets] of expectedLinks) {
    const destinations = [...read(file).matchAll(/\[[^\]\n]+\]\(([^)#:\s]+)(?:#[^)]*)?\)/g)]
      .map(([, target]) => path.normalize(path.join(path.dirname(file), target)));
    for (const target of targets) {
      assert.ok(destinations.includes(target), `${file} should link to ${target}`);
      assert.ok(fs.existsSync(path.join(root, target)), `Missing evidence file ${target}`);
    }
  }
});
