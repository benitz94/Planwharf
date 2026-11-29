'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

const notesDir = path.join(__dirname, '../native/porting/jobs/53-notes');
const expected = {
  'calls-native.md': [
    'ServerHost',
    '/api/app',
    'native.log',
    'PLANWHARF_DATA',
    'Calls with no matching route',
    'Routes the app never calls',
    '55 distinct method-and-path pairs',
  ],
  'routes-a.md': [
    '/api/app',
    '/api/settings',
    'readPlan',
    'writePlan',
    '**55 routes**',
    '**Full**',
    '**Partial**',
    '**None**',
    '`POST /api/repository/commit`',
  ],
  'routes-b.md': [
    '/api/orchestrator/research/approve',
    '/api/orchestrator/ask',
    'monitor',
    '43 routes',
    '31 Full, 10 Partial, 2 None',
    'openWatchWindow',
  ],
  'csharp-coverage.md': [
    'Native AOT',
    'must-port',
    'Visual Studio',
    'ChatMode',
    'SavingMode',
    'app-updates',
  ],
  'interface-design.md': [
    'IEngineConnection',
    'EngineFactory',
    'C# (test)',
    'Node (default)',
    'app-instance.json',
    'ResumeOrAskAsync',
    'Normalize',
  ],
  'owner-test.md': [
    'C# (test)',
    'Node (default)',
    'Round 1',
    'What to send back when something goes wrong',
    'When the test counts as passed',
    'Stop the crew',
  ],
};

function noteNames(dir) {
  return fs.readdirSync(dir).filter(n => !n.startsWith('.')).sort();
}

function read(name) {
  return fs.readFileSync(path.join(notesDir, name), 'utf8');
}

function missingMarkers(name, text) {
  return expected[name].filter(marker => !text.includes(marker));
}

function assess(dir, texts) {
  const errors = [];
  if (!fs.existsSync(dir)) return ['53-notes folder missing'];
  const names = noteNames(dir);
  const wanted = Object.keys(expected).sort();
  for (const extra of names.filter(n => !wanted.includes(n))) errors.push(`extra: ${extra}`);
  for (const missing of wanted.filter(n => !names.includes(n))) errors.push(`missing: ${missing}`);
  for (const name of wanted) {
    const file = path.join(dir, name);
    if (!fs.existsSync(file)) continue;
    const text = texts && Object.prototype.hasOwnProperty.call(texts, name)
      ? texts[name]
      : fs.readFileSync(file, 'utf8');
    if (!text || text.length < 1000) errors.push(`${name}: empty or too short`);
    if (text && !text.startsWith('#')) errors.push(`${name}: not Markdown`);
    for (const marker of missingMarkers(name, text || '')) errors.push(`${name}: missing ${marker}`);
  }
  return errors;
}

test('job 53 notes folder has exactly the six part files', () => {
  assert.deepEqual(assess(notesDir), []);
});

test('each notes file is non-empty UTF-8 Markdown with its required markers', () => {
  for (const name of Object.keys(expected)) {
    const text = read(name);
    assert.ok(text.length > 1000, `${name} is too short`);
    assert.ok(text.startsWith('#'), `${name} is not Markdown`);
    assert.deepEqual(missingMarkers(name, text), [], `${name} missing markers`);
  }
});

test('omission of a required marker is detected, including error and recovery paths', () => {
  for (const name of Object.keys(expected)) {
    const original = read(name);
    for (const marker of expected[name]) {
      const broken = original.replaceAll(marker, '');
      assert.notEqual(broken, original, `${name} must contain ${marker}`);
      const errors = assess(notesDir, { [name]: broken });
      assert.ok(errors.includes(`${name}: missing ${marker}`), `omission escaped ${name}: ${marker}`);
    }
  }
});

test('empty, extra and missing notes files fail the inventory', () => {
  const tmp = fs.mkdtempSync(path.join(require('node:os').tmpdir(), 'job53-notes-'));
  try {
    assert.deepEqual(assess(path.join(tmp, 'absent')), ['53-notes folder missing']);
    fs.writeFileSync(path.join(tmp, 'calls-native.md'), '');
    const empty = assess(tmp);
    assert.ok(empty.some(e => e.startsWith('calls-native.md: empty')));
    assert.ok(empty.includes('missing: owner-test.md'));
    fs.writeFileSync(path.join(tmp, 'stray.md'), '# extra');
    const extra = assess(tmp);
    assert.ok(extra.includes('extra: stray.md'));
  } finally {
    fs.rmSync(tmp, { recursive: true, force: true });
  }
});

test('part files do not collide: six unique names, routes-a and routes-b stay on their ranges', () => {
  const names = Object.keys(expected);
  assert.equal(new Set(names).size, 6);
  const a = read('routes-a.md');
  const b = read('routes-b.md');
  assert.ok(a.includes('to line 909'));
  assert.ok(!a.includes("POST `/api/orchestrator/research/approve`"));
  assert.ok(b.includes('lines 910–1468') || b.includes('lines 910-1468'));
  assert.ok(b.includes('/api/orchestrator/research/approve'));
});
