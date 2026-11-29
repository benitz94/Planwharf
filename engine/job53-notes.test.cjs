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

function noteText(value) {
  if (typeof value !== 'string') return null;
  return value.charCodeAt(0) === 0xfeff ? value.slice(1) : value;
}

function readNote(file) {
  try {
    if (!fs.statSync(file).isFile()) return { error: 'not a file' };
    return { text: noteText(fs.readFileSync(file, 'utf8')) };
  } catch (err) {
    return { error: err.code || 'error' };
  }
}

function assess(dir, texts) {
  const errors = [];
  let stat;
  try {
    stat = fs.statSync(dir);
  } catch (err) {
    if (err.code === 'ENOENT') return ['53-notes folder missing'];
    return [`53-notes folder unreadable (${err.code || 'error'})`];
  }
  if (!stat.isDirectory()) return ['53-notes folder is not a directory'];
  let names;
  try {
    names = noteNames(dir);
  } catch (err) {
    return [`53-notes folder unreadable (${err.code || 'error'})`];
  }
  const wanted = Object.keys(expected).sort();
  for (const extra of names.filter(n => !wanted.includes(n))) errors.push(`extra: ${extra}`);
  for (const missing of wanted.filter(n => !names.includes(n))) errors.push(`missing: ${missing}`);
  for (const name of wanted) {
    const file = path.join(dir, name);
    let text;
    if (texts && Object.prototype.hasOwnProperty.call(texts, name)) {
      text = noteText(texts[name]);
      if (text === null) {
        errors.push(`${name}: unreadable`);
        continue;
      }
    } else if (!fs.existsSync(file)) {
      continue;
    } else {
      const read = readNote(file);
      if (read.error) {
        errors.push(`${name}: unreadable (${read.error})`);
        continue;
      }
      text = read.text;
    }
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

function copyNotes(dir) {
  fs.mkdirSync(dir, { recursive: true });
  for (const name of Object.keys(expected)) {
    fs.copyFileSync(path.join(notesDir, name), path.join(dir, name));
  }
}

test('notes errors stay readable, then a repaired folder passes again', () => {
  const tmp = fs.mkdtempSync(path.join(require('node:os').tmpdir(), 'job53-notes-edge-'));
  try {
    const later = path.join(tmp, 'later');
    assert.deepEqual(assess(later), ['53-notes folder missing']);
    const asFile = path.join(tmp, 'not-a-folder');
    fs.writeFileSync(asFile, 'notes');
    assert.deepEqual(assess(asFile), ['53-notes folder is not a directory']);
    assert.doesNotThrow(() => assess(notesDir, {
      'calls-native.md': 5,
      'routes-a.md': { broken: true },
    }));
    const typed = assess(notesDir, { 'calls-native.md': 5, 'routes-a.md': { broken: true } });
    assert.ok(typed.includes('calls-native.md: unreadable'));
    assert.ok(typed.includes('routes-a.md: unreadable'));
    assert.equal(typed.some(error => error.startsWith('owner-test.md:')), false);
    assert.deepEqual(assess(notesDir, null), []);
    copyNotes(later);
    assert.deepEqual(assess(later), []);
    fs.writeFileSync(path.join(later, 'calls-native.md'), ` ${'x'.repeat(20)}`);
    fs.rmSync(path.join(later, 'owner-test.md'));
    fs.mkdirSync(path.join(later, 'owner-test.md'));
    fs.writeFileSync(path.join(later, '.hidden.md'), '# scratch');
    const damaged = assess(later);
    assert.ok(damaged.some(error => error.startsWith('calls-native.md: empty')));
    assert.ok(damaged.includes('calls-native.md: not Markdown'));
    assert.ok(damaged.includes('owner-test.md: unreadable (not a file)'));
    assert.equal(damaged.some(error => error.startsWith('extra: .hidden')), false);
    const wrongCase = path.join(tmp, 'case');
    fs.mkdirSync(wrongCase);
    for (const name of Object.keys(expected)) {
      const stored = name === 'calls-native.md' ? 'Calls-native.md' : name;
      fs.copyFileSync(path.join(notesDir, name), path.join(wrongCase, stored));
    }
    const collided = assess(wrongCase);
    assert.ok(collided.includes('missing: calls-native.md'));
    assert.ok(collided.includes('extra: Calls-native.md'));
    fs.rmSync(path.join(later, 'owner-test.md'), { recursive: true, force: true });
    copyNotes(later);
    const bom = path.join(tmp, 'bom');
    fs.mkdirSync(bom);
    for (const name of Object.keys(expected)) {
      fs.writeFileSync(path.join(bom, name), `\uFEFF${fs.readFileSync(path.join(notesDir, name), 'utf8')}`);
    }
    assert.deepEqual(assess(bom), [], 'a leading byte-order mark is still the same Markdown');
    assert.deepEqual(assess(later), [], 'restoring the six files must clear the earlier errors');
    assert.deepEqual(assess(notesDir), []);
  } finally {
    fs.rmSync(tmp, { recursive: true, force: true });
  }
});

test('concurrent notes assessments do not leak overrides or temp damage', async () => {
  const tmp = fs.mkdtempSync(path.join(require('node:os').tmpdir(), 'job53-notes-race-'));
  const broken = path.join(tmp, 'broken');
  const healthy = path.join(tmp, 'healthy');
  try {
    fs.mkdirSync(broken);
    fs.writeFileSync(path.join(broken, 'stray.md'), '# extra');
    copyNotes(healthy);
    const results = await Promise.all([
      Promise.resolve().then(() => assess(notesDir)),
      Promise.resolve().then(() => assess(notesDir, { 'owner-test.md': '' })),
      Promise.resolve().then(() => assess(broken)),
      Promise.resolve().then(() => assess(healthy)),
      Promise.resolve().then(() => assess(path.join(tmp, 'absent'))),
    ]);
    assert.deepEqual(results[0], []);
    assert.ok(results[1].some(error => error.startsWith('owner-test.md: empty')));
    assert.equal(results[1].some(error => error.startsWith('calls-native.md:')), false);
    assert.ok(results[2].includes('extra: stray.md'));
    assert.ok(results[2].includes('missing: owner-test.md'));
    assert.deepEqual(results[3], []);
    assert.deepEqual(results[4], ['53-notes folder missing']);
    assert.deepEqual(assess(notesDir), [], 'a bad override must not stick to the real folder');
    fs.rmSync(path.join(healthy, 'routes-b.md'));
    assert.ok(assess(healthy).includes('missing: routes-b.md'));
    fs.copyFileSync(path.join(notesDir, 'routes-b.md'), path.join(healthy, 'routes-b.md'));
    assert.deepEqual(assess(healthy), []);
    assert.deepEqual(assess(notesDir), []);
  } finally {
    fs.rmSync(tmp, { recursive: true, force: true });
  }
});

// Sheet checks share this existing job 53 gate.
{
const root = path.join(__dirname, '..');
const sheetPath = 'native/porting/jobs/53-phase7-csharp-option.md';
const headings = [
  'Goal',
  'How to read this sheet',
  'What the native app calls today',
  'The shared machinery of server.cjs',
  'The call inventory: server.cjs lines 397 to 909',
  'The call inventory: server.cjs lines 910 to 1468',
  'What has no C# yet, by area',
  'The judgement on job 54',
  'One engine interface, two sides',
  'The choice in Settings: Engine Node (default) or C# (test)',
  'The same data folder, and work that is running when the owner switches',
  "The owner's test (job 55)",
  'Check',
  'Files you may change',
  'Hand over',
];

function sections(text) {
  const matches = [...text.matchAll(/^## (.+)\r?$/gm)];
  return matches.map((match, index) => ({
    name: match[1],
    body: text.slice(match.index + match[0].length, matches[index + 1]?.index).trim(),
    start: match.index,
    end: matches[index + 1]?.index ?? text.length,
  }));
}

function sheetText(input) {
  if (typeof input !== 'string') return '';
  return input.replace(/^\uFEFF/, '').replace(/\r\n/g, '\n').replace(/\r/g, '\n');
}

function assessStructure(input) {
  const text = sheetText(input);
  const errors = [];
  if (!/^# Job 53\b/m.test(text)) errors.push('structure: job 53 title missing');
  const found = sections(text);
  if (JSON.stringify(found.map(section => section.name)) !== JSON.stringify(headings)) {
    errors.push('structure: expected fifteen unique headings in sheet order');
  }
  for (const name of headings) {
    const section = found.find(item => item.name === name);
    if (!section?.body) errors.push(`${name}: empty or missing section`);
    if (section?.body.includes('_Written by a later part of this job._')) {
      errors.push(`${name}: unfinished placeholder`);
    }
  }
  const last = found.at(-1);
  if (last?.name !== 'Hand over' || !last.body || /\|[^\n]*$/.test(text.trimEnd())) {
    errors.push('structure: sheet must end with substantive Hand over prose');
  }
  return errors;
}

function assessFile(file) {
  let stat;
  try {
    stat = fs.statSync(file);
  } catch (err) {
    if (err.code === 'ENOENT') return ['file: sheet missing'];
    return [`file: unreadable (${err.code || 'error'})`];
  }
  if (!stat.isFile()) return ['file: sheet is not a file'];
  try {
    return assess(fs.readFileSync(file, 'utf8'));
  } catch (err) {
    return [`file: unreadable (${err.code || 'error'})`];
  }
}

function table(body, expected, minimum, label, errors) {
  const lines = body.split(/\r?\n/).filter(line => /^\s*\|/.test(line));
  const rows = lines.map(line => line.trim().slice(1, -1).split(/(?<!\\)\|/).map(cell => cell.trim()));
  if (!rows.length || JSON.stringify(rows[0]) !== JSON.stringify(expected)) {
    errors.push(`${label}: missing table columns`);
    return [];
  }
  if (!rows[1]?.every(cell => /^:?-+:?$/.test(cell))) errors.push(`${label}: missing table separator`);
  const data = rows.slice(2);
  if (data.length < minimum) errors.push(`${label}: fewer than ${minimum} table rows`);
  lines.forEach((line, index) => {
    if (!line.trimEnd().endsWith('|') || rows[index].length !== expected.length ||
        rows[index].some(cell => !cell)) errors.push(`${label}: damaged table row ${index + 1}`);
  });
  return data;
}

const routeColumns = ['#', 'Method', 'Path', 'JS lines', 'What it does', 'JavaScript it calls',
  'C# answer', 'Coverage'];
const routeExamples = [
  ['/api/settings', '/api/settings/browser', '/api/settings/phone', '/api/settings/phone/test',
    '/api/accounts', '/api/repository/commit', '/api/models/refresh', '/api/attempts',
    '/api/orchestrator/propose', '/api/orchestrator/research/propose', '/api/prs'],
  ['/api/projects', '/api/orchestrator/chat-mode', '/api/orchestrator/saving-mode', '/api/orchestrator/ask',
    '/api/orchestrator/approve', '/api/orchestrator/start', '/api/orchestrator/stop',
    '/api/orchestrator/resume', '/api/orchestrator/research/approve',
    '/api/orchestrator/research/resume'],
];

function routePath(cell = '') {
  return cell.match(/\/(?:[^\s`?]*)/)?.[0];
}

function assessInventories(byName) {
  const errors = [];
  const read = byName[headings[1]] || '';
  for (const word of ['Full', 'Partial', 'None']) {
    if (!read.includes(`**${word}**`)) errors.push(`coverage: ${word} definition missing`);
  }
  const app = table(byName[headings[2]] || '', ['Method and path', 'C# file and line',
    'Screen or button', 'Response fields the app reads'], 55, 'app calls', errors);
  const pairs = new Set(app.map(row => row[0].match(/(?:GET|POST|PUT|DELETE)\s+[^\s`?]+/)?.[0]));
  pairs.delete(undefined);
  if (pairs.size < 55) errors.push('app calls: fewer than 55 distinct method/path pairs');
  const shared = table(byName[headings[3]] || '', ['Machinery', 'JS lines', 'What it does',
    'C# equivalent', 'Coverage'], 19, 'shared machinery', errors);
  const coverageRows = shared.map(row => row.at(-1));
  let previous = 0;
  for (const [index, minimum] of [55, 43].entries()) {
    const label = `route inventory ${index + 1}`;
    const rows = table(byName[headings[4 + index]] || '', routeColumns, minimum, label, errors);
    const paths = new Set(rows.map(row => routePath(row[2])));
    const pairsInRange = new Set();
    for (const example of routeExamples[index]) {
      if (!paths.has(example)) errors.push(`${label}: missing ${example}`);
    }
    for (const row of rows) {
      if (Number(row[0]) !== ++previous) errors.push(`${label}: route numbering must be continuous`);
      if (!/^(GET|POST|PUT|PATCH|DELETE|HEAD|OPTIONS)$/.test(row[1]) || !routePath(row[2])) {
        errors.push(`${label}: invalid method/path at row ${row[0]}`);
      }
      const pair = `${row[1]} ${row[2]}`;
      if (pairsInRange.has(pair)) errors.push(`${label}: duplicate method/path ${pair}`);
      pairsInRange.add(pair);
      const line = Number(row[3]?.match(/^\d+/)?.[0]);
      if (!(line >= (index ? 910 : 397) && line <= (index ? 1468 : 909))) {
        errors.push(`${label}: handler outside its line range at row ${row[0]}`);
      }
      if (!/\.cs\b|no C# yet|(?:same members|row\s+\d+)/i.test(row[6] || '')) {
        errors.push(`${label}: missing C# answer or named gap at row ${row[0]}`);
      }
      coverageRows.push(row.at(-1));
    }
  }
  for (const value of coverageRows) {
    if (!/^(Full|Partial|None)(?:\s+[—–-]\s+.+)?$/.test(value || '')) {
      errors.push(`coverage: invalid cell ${value}`);
    }
  }
  return errors;
}

function assess(input) {
  const text = sheetText(input);
  const byName = Object.fromEntries(sections(text).map(section => [section.name, section.body]));
  return [...assessStructure(text), ...assessInventories(byName), ...assessContent(byName)];
}

// Requirements belong to their sections: a mention elsewhere cannot fill an empty design.
const contentRequirements = {
  0: [/job 54/i, /same process|in.process/i, /no HTTP server/i, /PLAN\.md/, /README\.md/],
  2: [/ServerHost/, /PLANWHARF_DATA/, /planwharf\.cjs/, /(?:quit|shutdown|stop|dispose)/i],
  6: [/\btotal\b/i, /\b\d[\d,]*(?:\s*[–-]\s*\d+)?\s+(?:must.port\s+)?lines\b/i,
    /must.port/i, /engine/i, /(?:plumbing|HTTP)/i, /(?:app keeps|stays|remain|not port)/i,
    /(?:difficulty|easy|small|medium|hard|low)/i, /\|[^\n]*[Aa]rea[^\n]*\|/],
  7: [/\b(?:not large|is large)\b/i,
    /job 54/i, /\b600\b/, /(?:three|3)\s+(?:internal\s+)?parts/i,
    /not split|no new numbered jobs/i, /port\/54-csharp-option/, /54.*56/s,
    /chat.mode/i, /saving.mode/i, /interface/i, /Settings/, /version.*hash|hash.*version/is,
    /queue/i, /settings file/i, /projects/i, /syncAccounts|account sync/i,
    /fetchPlans|plan fetch/i, /monitor.*timer/is, /commit.*push/is, /PR panel|pr-panel/i],
  8: [/IEngineConnection/, /NodeEngineConnection/, /CSharpEngineConnection/,
    /```csharp[\s\S]*interface\s+IEngineConnection\b[\s\S]*```/,
    /EngineReply/, /StatusCode/, /\bBody\b/, /SendAsync/, /ServerHost/, /HTTP/, /in.process/i,
    /no (?:listening )?port/i, /409/, /raw.*(?:export|text)|export.*raw/is,
    /queue/i, /timer/i, /file/i, /fail.*start|start.*fail/is,
    /compar(?:e|ison)/i, /normali[sz]/i, /timestamp|clock/i, /\bIDs\b|identit/i,
    /paths/i, /ports/i, /(?:never|do not|must not) normali[sz]/i],
  9: [/Engine: Node \(default\) \/ C# \(test\)/, /Node.*default/is,
    /Advanced settings/i, /Prefs/, /native-window\.json/, /restart/i,
    /(?:once.*startup|startup.*once|start.up|at startup)/is, /active engine|running engine/i],
  10: [/(?:one|same|single|shared)\s+(?:shared\s+)?data folder/i, /PLANWHARF_DATA/,
    /ResolveDataFolder/, /plan\.json/, /attempts/i, /settings/i, /accounts/i, /worktrees/i,
    /^\s*1[.)]\s+/m, /running/i, /refus|blocked|stop.*first/is,
    /worker.*(?:exit|stop)|(?:exit|stop).*worker/is, /notebook/i, /(?:show|tell|message)/i],
  11: [/Claude/, /Codex/, /Grok/, /Gemini/, /Windows/, /install/i,
    /start/i, /answer/i, /refus/i, /stop/i, /restart/i, /Node \(default\)/,
    /(?:nothing|no work) (?:was |is )?lost|same projects|keeps every/i,
    /screenshot/i, /exact words/i, /round number/i, /before job 56/i],
  12: [/node scripts\/engineering\/ci\.cjs/, /node --test engine\/job53-sheet\.test\.cjs/,
    /dotnet build/, /dotnet test/, /native\/Planwharf\.Native/,
    /native\/Planwharf\.Engine\.Tests/, /git diff --check/, /job 53/i, /job 54/i],
  13: [/native\/Planwharf\.Native\//, /native\/Planwharf\.Engine\//,
    /native\/Planwharf\.Engine\.Tests\//, /JavaScript/i, /Electron/i, /web app/i],
  14: [/commit/i, /test/i, /\.cs\b|native\/|engine\//i, /(?:comparison|parity)/i],
};

function assessDecision(body) {
  const errors = [];
  const plain = String(body ?? '').replaceAll('*', '');
  const saysLarge = /\b(?:is|remaining C#)\s+(?:still\s+)?large\b/i.test(plain);
  const saysNotLarge = /\bnot large\b/i.test(plain);
  if (saysLarge && saysNotLarge) {
    errors.push('job 54: decision contradicts itself');
    return errors;
  }
  if (saysLarge) {
    const rows = plain.split(/\r?\n/).filter(line => /^\|\s*54[a-z]\s*\|/.test(line));
    if (rows.length < 2 || rows.some(row => !/`[^`\s]+\/[^`\s]+`/.test(row) || !/\bTo do\b/.test(row))) {
      errors.push('job 54: a large remainder needs numbered branch rows with To do');
    }
  }
  return errors;
}

function assessRounds(body) {
  const errors = [];
  const source = typeof body === 'string' ? body : '';
  const rounds = [...source.matchAll(/^(?:#{3,6}\s+|\*\*)Round\s+(\d+)\b.*$/gmi)];
  if (JSON.stringify(rounds.map(round => Number(round[1]))) !== JSON.stringify([1, 2, 3, 4, 5, 6, 7, 8, 9])) {
    errors.push('owner test: all nine rounds must appear in order');
  }
  for (const [index, round] of rounds.entries()) {
    const text = source.slice(round.index, rounds[index + 1]?.index);
    if (!/success|passed/i.test(text) || !/failure|failed/i.test(text)) {
      errors.push(`owner test: round ${round[1]} needs success and failure records`);
    }
    if (!/\[ \]|\[x\]|☐/i.test(text)) errors.push(`owner test: round ${round[1]} needs a tick box`);
  }
  if (!/\[ \]|\[x\]|☐|tick|check.?box/i.test(source)) errors.push('owner test: tick boxes or tick instruction missing');
  return errors;
}

function assessContent(byName) {
  const errors = [];
  for (const [index, checks] of Object.entries(contentRequirements)) {
    for (const check of checks) {
      const body = (byName[headings[index]] || '').replaceAll('**', '');
      if (!check.test(body)) errors.push(`${headings[index]}: missing ${check}`);
    }
  }
  errors.push(...assessDecision(byName[headings[7]] || ''), ...assessRounds(byName[headings[11]] || ''));
  const prerequisites = [7, 12].map(index => byName[headings[index]] || '').join('\n');
  if (!/Native AOT/i.test(prerequisites) || !/Visual Studio|MSVC|C\+\+ build tools/i.test(prerequisites) ||
      !/owner.*(?:install|waiv)|(?:install|waiv).*owner/is.test(prerequisites)) {
    errors.push('prerequisite: owner must install or waive missing Native AOT build tools before job 54');
  }
  return errors;
}

test('job 53 sheet exists, has fifteen finished sections and ends with Hand over', () => {
  const errors = assessFile(path.join(root, sheetPath));
  assert.equal(errors.length, 0, errors.join('\n'));
});

test('empty, null and undefined sheets fail structure assessment', () => {
  for (const value of ['', null, undefined]) assert.ok(assessStructure(value).length > 0);
});

function replaceSection(text, name, body, removeHeading = false) {
  const section = sections(text).find(item => item.name === name);
  assert.ok(section, `mutation target ${name} must exist`);
  return text.slice(0, section.start) + (removeHeading ? '' : `## ${name}\n\n${body}\n\n`) +
    text.slice(section.end);
}

// A synthetic positive control lets validator tests run even on an unfinished sheet.
// These dispatch rows are test data, never an inventory or completion claim.
function completeFixture() {
  let text = fs.readFileSync(path.join(root, sheetPath), 'utf8').replaceAll('\r\n', '\n');
  const firstRows = sections(text).find(section => section.name === headings[4]).body
    .split('\n').filter(line => /^\| \d+ \|/.test(line)).length;
  const routeRows = Array.from({ length: 43 }, (_, index) => {
    const route = routeExamples[1][index] || `/test-fixture-only/route-${index}`;
    return `| ${firstRows + index + 1} | POST | \`${route}\` | ${910 + index} | Test fixture | fixture | Fixture.cs | Full |`;
  });
  const bodies = {
    5: `| ${routeColumns.join(' | ')} |\n|${routeColumns.map(() => '---').join('|')}|\n${routeRows.join('\n')}`,
    6: `| Area | Routes | Size and difficulty | Must-port verdict |
|---|---|---|---|
| Engine | Test fixture | Small | must-port |
Total: about 600 lines of must-port engine work; HTTP plumbing stays in the app.`,
    7: `The remaining C# is not large: about 600 lines. Job 54 is not split.
Three internal parts: chat-mode and saving-mode, interface and Settings;
version hash, queue, settings file, projects, account sync, plan fetch and monitor timer;
then commit and push and the PR panel. Rows 54 to 56 keep their branches, including port/54-csharp-option.
Native AOT needs MSVC; the owner must install or waive the missing tools before job 54.`,
    8: `NodeEngineConnection owns ServerHost and HTTP. CSharpEngineConnection runs in-process,
no listening port. EngineReply keeps StatusCode and Body; SendAsync preserves 409 and raw export text.
The queue, timer and file services are owned by each side. Report failure to start.
Compare screens with normalization of timestamps, generated IDs, paths and ports.
Never normalize messages, statuses or ordering.
\`\`\`csharp
public interface IEngineConnection { }
\`\`\``,
    9: `Advanced settings: Engine: Node (default) / C# (test).
Prefs stores the choice in native-window.json. Node stays the default.
Read once at startup; restart to apply it and show the active engine.`,
    10: `One shared data folder from ResolveDataFolder and PLANWHARF_DATA.
The plan.json notebook, attempts, settings, accounts and worktrees stay shared.
1. Refuse while running work or a reply exists; show a message.
2. Workers must stop and exit before shutdown saves the notebook and releases ownership.`,
    11: `Install the release on Windows; sign in to Claude, Codex, Grok, Gemini.
Start, answer, refuse, stop and restart. Switch back to Node (default): nothing was lost.
Send a screenshot, exact words, round number. Failures become jobs before job 56.
Tick success or failure for each round.
${Array.from({ length: 9 }, (_, index) => `### Round ${index + 1}\nDo: click the test button.
Success: [ ] Expected result appeared. Failure: [ ] Copy the unexpected result.`).join('\n')}`,
    12: `Job 53: node --test engine/job53-sheet.test.cjs and git diff --check.
Job 54: node scripts/engineering/ci.cjs, screen comparison,
dotnet build native/Planwharf.Native and dotnet test native/Planwharf.Engine.Tests.`,
    13: `Job 54 may change native/Planwharf.Native/, native/Planwharf.Engine/ and
native/Planwharf.Engine.Tests/. Do not change the JavaScript engine, web app or Electron.`,
    14: 'The commit lists IEngineConnection.cs, test commands and results, and comparison evidence.\n',
  };
  for (const [index, body] of Object.entries(bodies)) text = replaceSection(text, headings[index], body);
  return text;
}

test('a complete synthetic sheet passes all checks as a positive control', () => {
  assert.deepEqual(assess(completeFixture()), []);
});

test('temporary copies reject missing, empty, truncated and duplicated sections independently', t => {
  const dir = fs.mkdtempSync(path.join(__dirname, '.job53-sheet-'));
  t.after(() => fs.rmSync(dir, { recursive: true, force: true }));
  const file = path.join(dir, 'sheet.md');
  assert.deepEqual(assessFile(file), ['file: sheet missing']);
  const fixture = completeFixture();
  const actual = fs.readFileSync(path.join(root, sheetPath), 'utf8');
  fs.writeFileSync(file, fixture);
  assert.deepEqual(assessFile(file), []);
  for (const original of [actual, fixture]) {
    for (const name of headings) {
      for (const [label, broken, message] of [
        ['removed', replaceSection(original, name, '', true), 'expected fifteen unique headings'],
        ['empty', replaceSection(original, name, ''), `${name}: empty or missing section`],
        ['placeholder', replaceSection(original, name, '_Written by a later part of this job._'), `${name}: unfinished placeholder`],
        ['duplicate', original + `\n## ${name}\n\nDuplicate.\n`, 'expected fifteen unique headings'],
      ]) {
        // An already unfinished real section is covered by the sheet gate itself.
        if (label === 'placeholder' && broken === original) continue;
        assert.ok(broken !== original, `${name}: ${label} mutation must change text`);
        fs.writeFileSync(file, broken);
        assert.ok(assessFile(file).some(error => error.includes(message)), `${name}: ${label} escaped`);
      }
    }
    const marker = '| 30 | POST |';
    const cut = original.indexOf(marker);
    assert.ok(cut > 0, 'truncate inside a real inventory table');
    fs.writeFileSync(file, original.slice(0, cut + marker.length + 10));
    assert.ok(assessFile(file).includes('Hand over: empty or missing section'), 'mid-table truncation escaped');
  }
  fs.writeFileSync(file, fixture);
  assert.deepEqual(assessFile(file), [], 'restoring the copy must restore a passing gate');
});

test('invalid coverage, lost route examples and damaged table cells fail their own checks', () => {
  const original = completeFixture();
  for (const [label, transform, expected] of [
    ['coverage word', text => text.replace('| Full |', '| Complete |'), 'coverage: invalid cell'],
    ['coverage definition', text => text.replace('**Full**', '**Finished**'), 'coverage: Full definition missing'],
    ['table columns', text => text.replace('| C# answer |', '| Answer |'), 'missing table columns'],
    ['short row', text => text.replace('| Full |', '|'), 'damaged table row'],
    ['missing area', text => text.replaceAll('/api/models/refresh', '/removed/model-refresh'), 'missing /api/models/refresh'],
    ['research area', text => text.replaceAll('/api/orchestrator/research/approve', '/removed/research'), 'missing /api/orchestrator/research/approve'],
    ['numbering', text => text.replace('| 30 | POST |', '| 300 | POST |'), 'route numbering'],
    ['route mapping', text => text.replaceAll('Fixture.cs', 'removed'), 'missing C# answer or named gap'],
    ['route floor', text => text.replace(/^\| (?:5[89]|6\d|[789]\d) \|.*\n/gm, ''), 'fewer than 43 table rows'],
  ]) {
    const broken = transform(original);
    assert.notEqual(broken, original, label);
    assert.ok(assess(broken).some(error => error.includes(expected)), `${label} escaped`);
  }
});

test('each content requirement detects omission within its own section', () => {
  const original = completeFixture();
  for (const [index, checks] of Object.entries(contentRequirements)) {
    const name = headings[index];
    const body = sections(original).find(section => section.name === name).body;
    for (const check of checks) {
      assert.ok(check.test(body), `${name}: positive fixture must cover ${check}`);
      const brokenBody = body.replace(new RegExp(check.source, `${check.flags}g`), '');
      assert.notEqual(brokenBody, body, `${name}: omission must change text`);
      const errors = assess(replaceSection(original, name, brokenBody));
      assert.ok(errors.includes(`${name}: missing ${check}`), `${name}: omission escaped ${check}`);
    }
  }
});

test('a large job 54 decision requires branch rows, and each owner round needs a result', () => {
  const large = 'The remaining C# is large.';
  assert.ok(assessDecision(large).length > 0);
  const rows = `${large}\n| 54a | 7. | First part | \`port/54a\` | To do |
| 54b | 7. | Next part | \`port/54b\` | To do |`;
  assert.deepEqual(assessDecision(rows), []);
  assert.ok(assessDecision(rows.replace('`port/54a`', 'missing')).length > 0);
  assert.ok(assessDecision(rows.replace('To do', 'Done')).length > 0);
  const owner = sections(completeFixture()).find(section => section.name === headings[11]).body;
  assert.deepEqual(assessRounds(owner), []);
  assert.ok(assessRounds(owner.replaceAll('Failure:', 'Outcome:')).length === 9);
  assert.ok(assessRounds(owner.replaceAll('[ ]', '')).some(error => error.includes('round 1 needs a tick box')));
});

test('LF, CRLF and interleaved assessments stay independent', async () => {
  const original = completeFixture();
  assert.deepEqual(assess(original.replaceAll('\n', '\r\n')), []);
  const results = await Promise.all(Array.from({ length: 20 }, (_, index) =>
    Promise.resolve().then(() => assess(index % 2 ? '' : original))));
  results.forEach((errors, index) => assert.equal(errors.length === 0, index % 2 === 0));
});

function roundBlock(number) {
  return `### Round ${number}\nSuccess: [ ] Expected result. Failure: [ ] Unexpected result.`;
}

test('sheet read errors, odd line endings and contradictory decisions fail closed', async () => {
  const original = completeFixture();
  assert.deepEqual(assess(`\uFEFF${original.replaceAll('\n', '\r')}`), []);
  for (const value of [5, {}, Buffer.from('nope')]) {
    assert.doesNotThrow(() => assess(value));
    assert.ok(assess(value).length > 0);
  }
  assert.doesNotThrow(() => assessDecision(undefined));
  assert.deepEqual(assessDecision(undefined), []);
  assert.doesNotThrow(() => assessRounds(undefined));
  assert.ok(assessRounds(undefined).includes('owner test: all nine rounds must appear in order'));
  const decision = sections(original).find(section => section.name === headings[7]).body;
  const conflicted = replaceSection(original, headings[7], `${decision}\nThe remainder is large.`);
  assert.ok(assess(conflicted).includes('job 54: decision contradicts itself'));
  assert.ok(assessRounds([2, 1, 3, 4, 5, 6, 7, 8, 9].map(roundBlock).join('\n'))
    .includes('owner test: all nine rounds must appear in order'));
  assert.ok(assessRounds([1, 2, 3, 4, 6, 7, 8, 9].map(roundBlock).join('\n'))
    .includes('owner test: all nine rounds must appear in order'));
  const swapped = original
    .replace('## Goal\n', '## __SWAP__\n')
    .replace('## Hand over\n', '## Goal\n')
    .replace('## __SWAP__\n', '## Hand over\n');
  assert.ok(assess(swapped).some(error => error.includes('expected fifteen unique headings')));
  const duplicated = original.replace('`/test-fixture-only/route-10`', '`/api/projects`');
  assert.ok(assess(duplicated).some(error => error.includes('duplicate method/path')));
  const outOfRange = original.replace('| 910 |', '| 100 |');
  assert.ok(assess(outOfRange).some(error => error.includes('outside its line range')));
  const traced = original.replace('| POST | `/api/projects`', '| TRACE | `/api/projects`');
  assert.ok(assess(traced).some(error => error.includes('invalid method/path')));
  const blankCell = original.replace('| Test fixture |', '|  |');
  assert.ok(assess(blankCell).some(error => error.includes('damaged table row')));

  const dir = fs.mkdtempSync(path.join(__dirname, '.job53-sheet-edge-'));
  try {
    assert.deepEqual(assessFile(dir), ['file: sheet is not a file']);
    const good = path.join(dir, 'good.md');
    const bad = path.join(dir, 'bad.md');
    fs.writeFileSync(good, `\uFEFF${original.replaceAll('\n', '\r')}`);
    fs.writeFileSync(bad, '');
    const results = await Promise.all([
      Promise.resolve().then(() => assessFile(good)),
      Promise.resolve().then(() => assessFile(bad)),
      Promise.resolve().then(() => assessFile(path.join(dir, 'missing.md'))),
    ]);
    assert.deepEqual(results[0], []);
    assert.ok(results[1].includes('Hand over: empty or missing section'));
    assert.deepEqual(results[2], ['file: sheet missing']);
    fs.writeFileSync(good, original.slice(0, 40));
    assert.ok(assessFile(good).length > 0);
    fs.writeFileSync(good, original);
    assert.deepEqual(assessFile(good), [], 'rewriting the copy must restore a passing sheet');
    assert.deepEqual(assessFile(bad), results[1], 'the empty copy must stay failed on its own');
    assert.deepEqual(assess(original), []);
  } finally {
    fs.rmSync(dir, { recursive: true, force: true });
  }
});

}
