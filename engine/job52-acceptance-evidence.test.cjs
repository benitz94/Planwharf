'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { GATES, commandCovers, classifyGates, lackingGates, commandsInSection53 } = require('./job52-acceptance-evidence.cjs');

const FINAL = '33353093948c87b55725a37c92d9a8d5b7c3b28c';
const FINAL_PATHS = [
  '.planwharf/plan.md',
  'native/Planwharf.Engine.Tests/OrchestratorWorkTests.cs',
  'native/Planwharf.Engine/Orchestrator.Ask.cs',
  'native/Planwharf.Engine/Orchestrator.Autonomy.cs',
  'native/Planwharf.Engine/Orchestrator.Research.cs',
  'native/Planwharf.Engine/Orchestrator.Work.cs',
  'native/Planwharf.Engine/OrchestratorOrderParsing.cs',
  'native/Planwharf.Engine/Strings.cs'
];

// Slim copy of the worker results that actually recorded §5.3 commands.
const RECOVERED = [
  { attemptId: 'attempt-357', command: 'dotnet build native/Planwharf.Engine -c Release', status: 'PASSED', evidence: 'Exit 0 before the final C# repair.', coversFinalCsharp: false, tree: 'e89277a1ae5c0a1b0976033b29cb35950c21640a' },
  { attemptId: 'attempt-357', command: 'dotnet test native/Planwharf.Engine.Tests -c Release --filter FullyQualifiedName~OrchestratorAskTests|OrchestratorWorkTests|OrchestratorAutonomyTests|OrchestratorTeamTests|OrchestratorQuotaTests|OrchestratorResearchTests|OrchestratorPullRequestsTests|OrchestratorTests', status: 'PASSED', evidence: '59 passed', coversFinalCsharp: false, tree: 'e89277a1ae5c0a1b0976033b29cb35950c21640a' },
  { attemptId: 'attempt-357', command: 'dotnet test native/Planwharf.Engine.Tests -c Release --no-build --filter FullyQualifiedName~ScenarioParityTests', status: 'PASSED', evidence: '144 passed before the final repair', coversFinalCsharp: false, tree: 'e89277a1ae5c0a1b0976033b29cb35950c21640a' },
  { attemptId: 'attempt-357', command: 'node --test engine/job46-sheet.test.cjs', status: 'PASSED', evidence: 'Exit 0', coversFinalCsharp: false, tree: 'e89277a1ae5c0a1b0976033b29cb35950c21640a' },
  { attemptId: 'attempt-357', command: 'node --test engine/parity.test.cjs', status: 'PASSED', evidence: '5 passed', coversFinalCsharp: false, tree: 'e89277a1ae5c0a1b0976033b29cb35950c21640a' },
  { attemptId: 'attempt-357', command: 'git diff --check', status: 'PASSED', evidence: 'Exit 0 on the pre-repair tree', coversFinalCsharp: false, tree: 'e89277a1ae5c0a1b0976033b29cb35950c21640a' },
  { attemptId: 'attempt-357', command: 'dotnet publish native/Planwharf.Engine -c Release -r win-x64 -p:PublishAot=true -p:NativeLib=Shared', status: 'FAILED', evidence: 'Exit 1; Platform linker not found (missing Visual Studio C++ desktop workload / link.exe).', coversFinalCsharp: false, tree: 'e89277a1ae5c0a1b0976033b29cb35950c21640a' },
  { attemptId: 'attempt-358', command: 'dotnet test native/Planwharf.Engine.Tests -c Release --no-build --blame-hang-timeout 180s', status: 'PASSED', evidence: 'Final full run: 3061 passed, 0 failed.', coversFinalCsharp: true, tree: FINAL },
  { attemptId: 'attempt-358', command: 'dotnet test native/Planwharf.Engine.Tests -c Release --no-build --filter FullyQualifiedName~ScenarioParityTests', status: 'PASSED', evidence: '144 passed, 0 failed.', coversFinalCsharp: true, tree: FINAL },
  { attemptId: 'attempt-358', command: 'node --test engine/job46-sheet.test.cjs engine/job44-sheet.test.cjs engine/job42-sheet.test.cjs engine/job37-sheet.test.cjs engine/job23-sheet.test.cjs', status: 'PASSED', evidence: '41 passed, 0 failed.', coversFinalCsharp: false, tree: FINAL },
  { attemptId: 'attempt-358', command: 'node native/porting/parity/record.cjs --check', status: 'PASSED', evidence: 'Exit 0, no differences.', coversFinalCsharp: false, tree: FINAL },
  { attemptId: 'attempt-358', command: 'node native/porting/parity/scenarios.cjs --check', status: 'PASSED', evidence: 'Exit 0; all listed scenario suites checked.', coversFinalCsharp: false, tree: FINAL },
  { attemptId: 'attempt-358', command: 'node --test engine/parity.test.cjs', status: 'PASSED', evidence: '5 passed, 0 failed.', coversFinalCsharp: false, tree: FINAL },
  { attemptId: 'attempt-358', command: 'dotnet build native/Planwharf.Engine -c Release --no-restore', status: 'PASSED', evidence: 'Exit 0, 0 warnings, 0 errors.', coversFinalCsharp: true, tree: FINAL },
  { attemptId: 'attempt-358', command: 'node scripts/engineering/ci.cjs', status: 'PASSED', evidence: 'Exit 0; isolated logs at engineering-logs/job52-verify-358.', coversFinalCsharp: false, tree: FINAL },
  { attemptId: 'attempt-358', command: 'git diff --check', status: 'PASSED', evidence: 'Exit 0 before plan.md closeout lines were committed.', coversFinalCsharp: false, tree: 'e89277a1ae5c0a1b0976033b29cb35950c21640a' },
  { attemptId: 'attempt-358', command: 'dotnet publish native/Planwharf.Engine -c Release -r win-x64 -p:PublishAot=true -p:NativeLib=Shared', status: 'FAILED', evidence: 'Exit 1 at Native AOT platform linking: Visual Studio Desktop Development for C++ linker is not installed on this host.', coversFinalCsharp: true, tree: FINAL }
];

test('sheet commands stay the thirteen §5.3 gates', () => {
  assert.equal(GATES.length, 13);
  assert.deepEqual(GATES.map(gate => gate.id), [
    'sheet-job46', 'sheet-earlier', 'record', 'record-check', 'scenarios', 'scenarios-check',
    'parity-test', 'build', 'test', 'scenario-tests', 'aot', 'ci', 'diff-check'
  ]);
});

test('a check command does not cover the recording command', () => {
  assert.equal(commandCovers('node native/porting/parity/record.cjs --check', 'node native/porting/parity/record.cjs'), false);
  assert.equal(commandCovers('node native/porting/parity/scenarios.cjs --check', 'node native/porting/parity/scenarios.cjs'), false);
  assert.equal(commandCovers('node native/porting/parity/record.cjs --check', 'node native/porting/parity/record.cjs --check'), true);
});

test('one sheet invocation covers both sheet gates', () => {
  const command = 'node --test engine/job46-sheet.test.cjs engine/job44-sheet.test.cjs engine/job42-sheet.test.cjs engine/job37-sheet.test.cjs engine/job23-sheet.test.cjs';
  assert.equal(commandCovers(command, 'node --test engine/job46-sheet.test.cjs'), true);
  assert.equal(commandCovers(command, 'node --test engine/job44-sheet.test.cjs engine/job42-sheet.test.cjs engine/job37-sheet.test.cjs engine/job23-sheet.test.cjs'), true);
  assert.equal(commandCovers('node --test engine/job46-sheet.test.cjs', 'node --test engine/job44-sheet.test.cjs'), false);
});

test('recovered results leave only the recording gates and the final whitespace check', () => {
  const rows = classifyGates(RECOVERED, { finalCommit: FINAL, finalChangedPaths: FINAL_PATHS });
  assert.deepEqual(lackingGates(rows), ['record', 'scenarios', 'diff-check']);
  const byId = Object.fromEntries(rows.map(row => [row.id, row.disposition]));
  assert.equal(byId.ci, 'preserved');
  assert.equal(byId.aot, 'preserved');
  assert.equal(byId.build, 'recovered');
  assert.equal(byId.test, 'recovered');
  assert.equal(byId['scenario-tests'], 'recovered');
  assert.equal(byId['record-check'], 'recovered');
  assert.equal(rows.find(row => row.id === 'aot').attemptId, 'attempt-358');
  assert.match(rows.find(row => row.id === 'aot').evidence, /platform linker|C\+\+ linker/i);
  assert.match(rows.find(row => row.id === 'ci').evidence, /job52-verify-358/);
});

test('the gate list is the §5.3 fence, including an empty or truncated sheet', () => {
  const sheet = fs.readFileSync(path.join(__dirname, '../native/porting/jobs/46-phase6-orchestrator.md'), 'utf8');
  assert.deepEqual(commandsInSection53(sheet), GATES.map(gate => gate.command));
  assert.deepEqual(commandsInSection53(''), []);
  assert.deepEqual(commandsInSection53('### 5.3 Test Gates\n\n```bash\n# comment only\n```\n'), []);
  const truncated = sheet.split('node native/porting/parity/record.cjs --check')[0];
  assert.equal(commandsInSection53(truncated).includes('node native/porting/parity/record.cjs --check'), false);
});

test('stale C# results, a false AOT pass, and a missing build do not count', () => {
  const rows = classifyGates([
    { attemptId: 'attempt-357', command: 'dotnet build native/Planwharf.Engine -c Release', status: 'PASSED', evidence: 'old build', coversFinalCsharp: false, tree: 'e89277a' },
    { attemptId: 'attempt-357', command: 'dotnet test native/Planwharf.Engine.Tests -c Release', status: 'PASSED', evidence: 'old suite', coversFinalCsharp: false, tree: 'e89277a' },
    { attemptId: 'attempt-358', command: 'dotnet publish native/Planwharf.Engine -c Release -r win-x64 -p:PublishAot=true -p:NativeLib=Shared', status: 'PASSED', evidence: 'Platform linker not found', coversFinalCsharp: true, tree: FINAL }
  ], { finalCommit: FINAL, finalChangedPaths: FINAL_PATHS });
  const byId = Object.fromEntries(rows.map(row => [row.id, row.disposition]));
  assert.equal(byId.build, 'lacking');
  assert.equal(byId.test, 'lacking');
  assert.equal(byId.aot, 'lacking');
});

test('a full suite without a build of the final sources stays lacking', () => {
  const rows = classifyGates([
    { attemptId: 'attempt-358', command: 'dotnet test native/Planwharf.Engine.Tests -c Release --no-build', status: 'PASSED', evidence: '3061 passed', coversFinalCsharp: true, tree: FINAL }
  ], { finalCommit: FINAL, finalChangedPaths: FINAL_PATHS });
  assert.equal(rows.find(row => row.id === 'test').disposition, 'lacking');
  assert.equal(rows.find(row => row.id === 'build').disposition, 'lacking');
});

test('a changed sheet or JavaScript file invalidates recovered parity and the fresh JavaScript result', () => {
  const rows = classifyGates(RECOVERED, { finalCommit: FINAL, finalChangedPaths: [...FINAL_PATHS, 'engine/orchestrator.js', 'native/porting/jobs/46-phase6-orchestrator.md'] });
  const byId = Object.fromEntries(rows.map(row => [row.id, row.disposition]));
  assert.equal(byId['sheet-job46'], 'lacking');
  assert.equal(byId['record-check'], 'lacking');
  assert.equal(byId.ci, 'lacking');
  assert.equal(byId.aot, 'preserved');
});

test('malformed and empty worker results leave every gate lacking', () => {
  const rows = classifyGates([null, {}, { command: '', status: 'PASSED' }, { command: 'git diff --check', status: 'FAILED', evidence: 'trailing whitespace', tree: FINAL }], { finalCommit: FINAL, finalChangedPaths: FINAL_PATHS });
  assert.equal(lackingGates(rows).length, GATES.length);
});

test('whitespace evidence has to name the final commit', () => {
  const almost = RECOVERED.map(result => result.command === 'git diff --check' && result.attemptId === 'attempt-358'
    ? { ...result, tree: 'working-tree-before-commit' }
    : result);
  assert.equal(lackingGates(classifyGates(almost, { finalCommit: FINAL, finalChangedPaths: FINAL_PATHS })).includes('diff-check'), true);
  const bound = [...almost, { attemptId: 'attempt-359', command: 'git diff --check', status: 'PASSED', evidence: 'Exit 0 on 3335309', tree: FINAL }];
  assert.equal(classifyGates(bound, { finalCommit: FINAL, finalChangedPaths: FINAL_PATHS }).find(row => row.id === 'diff-check').disposition, 'recovered');
});

test('the three reruns observed on the final tree clear the remaining gates', () => {
  const closed = [...RECOVERED,
    { attemptId: 'attempt-359', command: 'node native/porting/parity/record.cjs', status: 'PASSED', evidence: 'Exit 0. Line-ending-only writes were restored; content diff empty.', tree: FINAL },
    { attemptId: 'attempt-359', command: 'node native/porting/parity/scenarios.cjs', status: 'PASSED', evidence: 'Exit 0. 13 suites and no scenario file changes.', tree: FINAL },
    { attemptId: 'attempt-359', command: 'git diff --check', status: 'PASSED', evidence: 'Exit 0 on the clean tree at 3335309.', tree: FINAL }
  ];
  assert.deepEqual(lackingGates(classifyGates(closed, { finalCommit: FINAL, finalChangedPaths: FINAL_PATHS })), []);
});

test('the progress page records every gate and keeps the JavaScript result and linker exception', () => {
  const progress = fs.readFileSync(path.join(__dirname, '../docs/BUILT-WITH-PLANWHARF.md'), 'utf8');
  const section = progress.split('## Job 52 composition root, waiting for review')[1].split('## Job 51 port complete')[0];
  for (const gate of GATES) assert.ok(section.includes(gate.command), gate.id);
  assert.match(section, /engineering-logs\/job52-verify-358/);
  assert.match(section, /Not re-run/);
  assert.match(section, /Visual Studio Desktop Development for C\+\+ linker is not installed/);
  assert.match(section, /No toolchain was installed/);
  assert.match(section, /3061 passed, 0 failed/);
  assert.match(section, /13 suites, no scenario file changes/);
  assert.doesNotMatch(section, /Native AOT publish (passed|succeeded)/i);
});

const PUBLISH = 'dotnet publish native/Planwharf.Engine -c Release -r win-x64 -p:PublishAot=true -p:NativeLib=Shared';
const OPTIONS = { finalCommit: FINAL, finalChangedPaths: FINAL_PATHS };

function gateRow(results, id, options = OPTIONS) {
  return classifyGates(results, options).find(row => row.id === id);
}

test('the latest result for a gate replaces an earlier pass or failure', () => {
  assert.equal(gateRow(RECOVERED, 'parity-test').attemptId, 'attempt-358');
  const failedAfter = [...RECOVERED, {
    attemptId: 'attempt-360', command: 'node --test engine/parity.test.cjs', status: 'FAILED',
    evidence: 'vector drift on the final tree', tree: FINAL
  }, {
    attemptId: 'attempt-360', command: 'node scripts/engineering/ci.cjs', status: 'FAILED',
    evidence: 'a later engine test failed', tree: FINAL
  }, {
    attemptId: 'attempt-360', command: 'git diff --check', status: 'FAILED',
    evidence: 'trailing whitespace', tree: FINAL
  }, {
    attemptId: 'attempt-360', command: PUBLISH, status: 'FAILED',
    evidence: 'CS1002 compile error on the final sources', coversFinalCsharp: true, tree: FINAL
  }];
  const failed = classifyGates(failedAfter, OPTIONS);
  const failedById = Object.fromEntries(failed.map(row => [row.id, row.disposition]));
  assert.equal(failedById['parity-test'], 'lacking');
  assert.equal(failedById.ci, 'lacking');
  assert.equal(failedById['diff-check'], 'lacking');
  assert.equal(failedById.aot, 'lacking');
  const recoveredAfter = [...failedAfter, {
    attemptId: 'attempt-361', command: 'node --test engine/parity.test.cjs', status: 'PASSED',
    evidence: '5 passed after the drift repair', tree: FINAL
  }, {
    attemptId: 'attempt-361', command: 'node scripts/engineering/ci.cjs', status: 'PASSED',
    evidence: 'Exit 0 after the repair. Logs remain in engineering-logs/job52-verify-358.', tree: FINAL
  }, {
    attemptId: 'attempt-361', command: 'git diff --check', status: 'PASSED',
    evidence: 'Exit 0 after the whitespace repair', tree: FINAL
  }, {
    attemptId: 'attempt-361', command: PUBLISH, status: 'FAILED',
    evidence: 'link.exe is still missing from the Desktop Development for C++ workload', coversFinalCsharp: true, tree: FINAL
  }];
  const again = classifyGates(recoveredAfter, OPTIONS);
  assert.equal(again.find(row => row.id === 'parity-test').disposition, 'recovered');
  assert.equal(again.find(row => row.id === 'parity-test').attemptId, 'attempt-361');
  assert.equal(again.find(row => row.id === 'ci').disposition, 'preserved');
  assert.equal(again.find(row => row.id === 'diff-check').disposition, 'recovered');
  assert.equal(again.find(row => row.id === 'aot').disposition, 'preserved');
  assert.equal(again.find(row => row.id === 'aot').attemptId, 'attempt-361');
});

test('a scenario run or a suite does not count without the latest final build', () => {
  const scenarioOnly = [{
    attemptId: 'attempt-358',
    command: 'dotnet test native/Planwharf.Engine.Tests -c Release --no-build --filter FullyQualifiedName~ScenarioParityTests',
    status: 'PASSED', evidence: '144 passed', coversFinalCsharp: true, tree: FINAL
  }];
  assert.equal(gateRow(scenarioOnly, 'scenario-tests').disposition, 'lacking');
  assert.equal(gateRow(scenarioOnly, 'test').disposition, 'lacking');
  const builtThenBroken = [
    { attemptId: 'attempt-358', command: 'dotnet build native/Planwharf.Engine -c Release', status: 'PASSED', evidence: 'exit 0', coversFinalCsharp: true, tree: FINAL },
    { attemptId: 'attempt-358', command: 'dotnet test native/Planwharf.Engine.Tests -c Release', status: 'PASSED', evidence: '3061 passed', coversFinalCsharp: true, tree: FINAL },
    { attemptId: 'attempt-360', command: 'dotnet build native/Planwharf.Engine -c Release', status: 'FAILED', evidence: 'CS1002', coversFinalCsharp: true, tree: FINAL }
  ];
  assert.equal(gateRow(builtThenBroken, 'build').disposition, 'lacking');
  assert.equal(gateRow(builtThenBroken, 'test').disposition, 'lacking');
  const rebuilt = [...builtThenBroken, {
    attemptId: 'attempt-361', command: 'dotnet build native/Planwharf.Engine -c Release --no-restore', status: 'PASSED',
    evidence: 'exit 0 after the repair', coversFinalCsharp: true, tree: FINAL
  }];
  assert.equal(gateRow(rebuilt, 'build').attemptId, 'attempt-361');
  assert.equal(gateRow(rebuilt, 'test').disposition, 'recovered');
  assert.equal(gateRow(rebuilt, 'scenario-tests').disposition, 'lacking');
});

test('only the latest final-source publish can preserve the linker exception', () => {
  const oldLinker = [{
    attemptId: 'attempt-357', command: PUBLISH, status: 'FAILED',
    evidence: 'Platform linker not found (link.exe)', coversFinalCsharp: false, tree: 'e89277a1ae5c0a1b0976033b29cb35950c21640a'
  }];
  assert.equal(gateRow(oldLinker, 'aot').disposition, 'lacking');
  const compileError = [{
    attemptId: 'attempt-358', command: PUBLISH, status: 'FAILED',
    evidence: 'IL2026 trim warning treated as an error', coversFinalCsharp: true, tree: FINAL
  }];
  assert.equal(gateRow(compileError, 'aot').disposition, 'lacking');
  const cleanPass = [{
    attemptId: 'attempt-362', command: PUBLISH, status: 'PASSED',
    evidence: 'Exit 0. Shared native library published.', coversFinalCsharp: true, tree: FINAL
  }];
  const passed = gateRow(cleanPass, 'aot');
  assert.equal(passed.disposition, 'recovered');
  assert.equal(passed.attemptId, 'attempt-362');
  const falsePass = [{
    attemptId: 'attempt-362', command: PUBLISH, status: 'PASSED',
    evidence: 'Exit 0, but the platform linker was not found', coversFinalCsharp: true, tree: FINAL
  }];
  assert.equal(gateRow(falsePass, 'aot').disposition, 'lacking');
});

test('near-miss commands do not cover a §5.3 gate', () => {
  const cases = [
    ['node native/porting/parity/scenarios.cjs --check --self-test', 'node native/porting/parity/scenarios.cjs --check'],
    ['git diff --check e89277a HEAD', 'git diff --check'],
    ['git diff --check', 'git diff --check e89277a HEAD'],
    ['dotnet build native/Planwharf.Engine -c Debug', 'dotnet build native/Planwharf.Engine -c Release'],
    ['dotnet build native/Planwharf.Engine -c Release --verbosity quiet', 'dotnet build native/Planwharf.Engine -c Release'],
    ['dotnet build native/Planwharf.Engine.Tests -c Release', 'dotnet build native/Planwharf.Engine -c Release'],
    ['dotnet test native/Planwharf.Engine.Tests -c Debug', 'dotnet test native/Planwharf.Engine.Tests -c Release'],
    ['dotnet test native/Planwharf.Engine.Tests -c Release --filter ScenarioParityTests', 'dotnet test native/Planwharf.Engine.Tests -c Release'],
    ['dotnet test native/Planwharf.Engine.Tests -c Release', 'dotnet test native/Planwharf.Engine.Tests -c Release --filter ScenarioParityTests'],
    ['dotnet test native/Other.Tests -c Release --filter ScenarioParityTests', 'dotnet test native/Planwharf.Engine.Tests -c Release --filter ScenarioParityTests'],
    ['dotnet publish native/Planwharf.Engine -c Release -r win-x64 -p:PublishAot=true', PUBLISH],
    ['GIT DIFF --CHECK', 'git diff --check']
  ];
  for (const [result, gate] of cases) assert.equal(commandCovers(result, gate), false, result);
  assert.equal(commandCovers('git diff --check \r\n', 'git diff --check'), true);
  assert.equal(commandCovers('dotnet build native/Planwharf.Engine -c Release --no-restore', 'dotnet build native/Planwharf.Engine -c Release'), true);
  assert.equal(commandCovers('dotnet test native/Planwharf.Engine.Tests -c Release --filter=ScenarioParityTests', 'dotnet test native/Planwharf.Engine.Tests -c Release --filter ScenarioParityTests'), true);
  assert.equal(commandCovers('dotnet test native/Planwharf.Engine.Tests -c Release --filter "FullyQualifiedName~ScenarioParityTests"', 'dotnet test native/Planwharf.Engine.Tests -c Release --filter ScenarioParityTests'), true);
});

test('bad worker lists and bad path lists do not throw or count as clean inputs', () => {
  assert.equal(lackingGates(classifyGates()).length, GATES.length);
  assert.equal(lackingGates(classifyGates(null, null)).length, GATES.length);
  assert.equal(lackingGates(classifyGates('not-a-list', OPTIONS)).length, GATES.length);
  assert.equal(lackingGates(classifyGates({ command: 'git diff --check' }, OPTIONS)).length, GATES.length);
  const badPaths = classifyGates(RECOVERED, { finalCommit: FINAL, finalChangedPaths: 'engine/orchestrator.js' });
  const byId = Object.fromEntries(badPaths.map(row => [row.id, row.disposition]));
  assert.equal(byId.ci, 'lacking');
  assert.equal(byId['parity-test'], 'lacking');
  assert.equal(byId['sheet-job46'], 'lacking');
  assert.equal(byId.aot, 'preserved');
  assert.equal(byId.build, 'recovered');
  const messyPaths = [...FINAL_PATHS, null, 1, 'docs/NEXT-WORK.md'];
  assert.equal(gateRow(RECOVERED, 'ci', { finalCommit: FINAL, finalChangedPaths: messyPaths }).disposition, 'preserved');
  assert.equal(commandsInSection53(null).length, 0);
  assert.deepEqual(commandsInSection53('### 5.3 Test Gates\r\n```bash\r\nnode --test engine/job46-sheet.test.cjs\r\n\r\n# note\r\n```\r\n```bash\r\necho hijack\r\n```\r\n'), ['node --test engine/job46-sheet.test.cjs']);
});

test('parallel classifications keep each input set and do not change it', async () => {
  const { Worker } = require('node:worker_threads');
  const snapshot = JSON.stringify(RECOVERED);
  const script = `
    const { classifyGates, lackingGates } = require(${JSON.stringify(path.join(__dirname, 'job52-acceptance-evidence.cjs'))});
    const { workerData, parentPort } = require('node:worker_threads');
    const before = JSON.stringify(workerData.results);
    const rows = classifyGates(workerData.results, workerData.options);
    parentPort.postMessage({
      same: JSON.stringify(workerData.results) === before,
      lacking: lackingGates(rows),
      ci: rows.find(row => row.id === 'ci').disposition,
      aot: rows.find(row => row.id === 'aot').disposition
    });
  `;
  function run(finalChangedPaths) {
    return new Promise((resolve, reject) => {
      const worker = new Worker(script, {
        eval: true,
        workerData: { results: JSON.parse(snapshot), options: { finalCommit: FINAL, finalChangedPaths } }
      });
      worker.once('message', resolve);
      worker.once('error', reject);
    });
  }
  const changed = [...FINAL_PATHS, 'engine/orchestrator.js'];
  const results = await Promise.all([
    run(FINAL_PATHS), run(changed), run(FINAL_PATHS), run(changed),
    run(FINAL_PATHS), run(changed), run(FINAL_PATHS), run(changed)
  ]);
  assert.equal(JSON.stringify(RECOVERED), snapshot);
  for (const [index, result] of results.entries()) {
    assert.equal(result.same, true);
    assert.equal(result.aot, 'preserved');
    if (index % 2 === 0) {
      assert.deepEqual(result.lacking, ['record', 'scenarios', 'diff-check']);
      assert.equal(result.ci, 'preserved');
    } else {
      assert.ok(result.lacking.includes('ci'));
      assert.ok(result.lacking.includes('record-check'));
      assert.equal(result.ci, 'lacking');
    }
  }
});

const CURRENT = '3e28720f2465d247ee7d66d93c6575ad04f047df';
// Files that differ from the §5.3 evidence commit 3335309 through 3e28720.
const SINCE_FINAL = [
  '.planwharf/plan.md',
  'docs/BUILT-WITH-PLANWHARF.md',
  'docs/NEXT-WORK.md',
  'engine/job52-acceptance-evidence.cjs',
  'engine/job52-acceptance-evidence.test.cjs',
  'engine/provider-transport.test.cjs',
  'engine/push-email.test.cjs',
  'engine/runner-stdin.test.cjs',
  'engine/runner.cjs',
  'native/porting/PLAN.md'
];
const CURRENT_OPTIONS = { finalCommit: CURRENT, finalChangedPaths: SINCE_FINAL };

test('3335309 evidence does not cover the runner.cjs change, and the fresh suite is not the CI gate', () => {
  const stale = classifyGates(RECOVERED, CURRENT_OPTIONS);
  const lacking = lackingGates(stale);
  for (const id of ['record', 'record-check', 'scenarios', 'scenarios-check', 'parity-test', 'ci', 'diff-check']) {
    assert.ok(lacking.includes(id), id);
  }
  for (const id of ['sheet-job46', 'sheet-earlier', 'build', 'test', 'scenario-tests']) {
    assert.equal(lacking.includes(id), false, id);
  }
  assert.equal(stale.find(row => row.id === 'aot').disposition, 'preserved');
  assert.equal(commandCovers('node --test', 'node scripts/engineering/ci.cjs'), false);
  assert.equal(commandCovers('node --test', 'node --test engine/parity.test.cjs'), false);
});

test('only an explicit final-source pass clears a gate after runner.cjs changed', () => {
  const failed = [...RECOVERED, {
    attemptId: 'attempt-365', command: 'node --test engine/parity.test.cjs', status: 'FAILED',
    evidence: 'vector drift', coversFinalSources: true, tree: CURRENT
  }];
  assert.equal(gateRow(failed, 'parity-test', CURRENT_OPTIONS).disposition, 'lacking');
  const passed = [...failed, {
    attemptId: 'attempt-365', command: 'node --test engine/parity.test.cjs', status: 'PASSED',
    evidence: '5 passed on 3e28720', coversFinalSources: true, tree: CURRENT
  }, {
    attemptId: 'attempt-365', command: 'node scripts/engineering/ci.cjs', status: 'PASSED',
    evidence: 'not run; this fixture must not be produced from node --test', tree: CURRENT
  }];
  assert.equal(gateRow(passed, 'parity-test', CURRENT_OPTIONS).disposition, 'recovered');
  assert.equal(gateRow(passed, 'parity-test', CURRENT_OPTIONS).attemptId, 'attempt-365');
  assert.equal(gateRow(passed, 'ci', CURRENT_OPTIONS).disposition, 'lacking');
  const flaggedCi = [...passed, {
    attemptId: 'attempt-365', command: 'node scripts/engineering/ci.cjs', status: 'PASSED',
    evidence: 'Exit 0 on the final sources', coversFinalSources: true, tree: CURRENT
  }];
  assert.equal(gateRow(flaggedCi, 'ci', CURRENT_OPTIONS).disposition, 'recovered');
});

test('coversFinalSources does not bypass the build, the linker, or the commit-bound whitespace check', () => {
  const flagged = [
    { attemptId: 'attempt-365', command: 'dotnet test native/Planwharf.Engine.Tests -c Release', status: 'PASSED', evidence: 'suite', coversFinalSources: true, tree: CURRENT },
    { attemptId: 'attempt-365', command: PUBLISH, status: 'PASSED', evidence: 'Exit 0. Shared native library published.', coversFinalSources: true, tree: CURRENT },
    { attemptId: 'attempt-365', command: 'git diff --check', status: 'PASSED', evidence: 'exit 0', coversFinalSources: true, tree: 'other' },
    { attemptId: 'attempt-365', command: 'node native/porting/parity/record.cjs --check', status: 'PASSED', evidence: 'exit 0', coversFinalSources: 'true', tree: CURRENT }
  ];
  const rows = classifyGates(flagged, CURRENT_OPTIONS);
  const byId = Object.fromEntries(rows.map(row => [row.id, row.disposition]));
  assert.equal(byId.test, 'lacking');
  assert.equal(byId.aot, 'lacking');
  assert.equal(byId['diff-check'], 'lacking');
  assert.equal(byId['record-check'], 'lacking');
});

test('commandCovers handles very long file paths and commands without truncation', () => {
  const longPath = 'a'.repeat(500) + '/b'.repeat(100) + '.cjs';
  const command = `node --test ${longPath}`;
  const gate = `node --test ${longPath}`;
  assert.equal(commandCovers(command, gate), true);
  assert.equal(commandCovers(command, `node --test other.cjs`), false);
});

test('commandCovers handles mixed whitespace correctly (tabs, multiple spaces, newlines)', () => {
  const cases = [
    ['node\t--test\tfile.cjs', 'node --test file.cjs', true],
    ['node  --test  file.cjs', 'node --test file.cjs', true],
    ['node\n--test\nfile.cjs', 'node --test file.cjs', true],
    ['node  \t  --test  \r\n  file.cjs', 'node --test file.cjs', true],
    ['git diff --check', 'git  diff  --check', true],
    ['dotnet build native/Planwharf.Engine -c Release \t\n', 'dotnet build native/Planwharf.Engine -c Release', true]
  ];
  for (const [result, gate, expected] of cases) {
    assert.equal(commandCovers(result, gate), expected, `commandCovers(${JSON.stringify(result)}, ${JSON.stringify(gate)}) should be ${expected}`);
  }
});

test('commandsInSection53 handles various line ending combinations', () => {
  const sheet = '### 5.3 Test Gates\r\n```bash\r\nnode --test file1.cjs\r\nnode --test file2.cjs\r\n```\r\n';
  const commands = commandsInSection53(sheet);
  assert.equal(commands.length, 2);
  assert.equal(commands[0], 'node --test file1.cjs');
  assert.equal(commands[1], 'node --test file2.cjs');

  const mixedSheet = '### 5.3 Test Gates\n```bash\nnode --test file1.cjs\r\nnode --test file2.cjs\n```\n';
  const mixed = commandsInSection53(mixedSheet);
  assert.equal(mixed.length, 2);
});

test('commandsInSection53 handles malformed markdown sections gracefully', () => {
  const cases = [
    ['no section at all', []],
    ['### 5.3 Test Gates\n# no fence', []],
    ['### 5.3 Test Gates\n```bash\nno closing fence', ['no closing fence']],  // No closing fence means content continues to EOF
    ['### 5.3 Test Gates\n```\nwrong fence type\n```', []],  // Wrong fence type, so no bash fence found
    ['### 5.3 Test Gates\n```bash\n\n\n```', []],  // Only whitespace and blank lines
    ['### 5.3 Test Gates\n```bash\n# only comments\n# more comments\n```', []],
    ['### 5.3 Test Gates\n```bash\nnode --test file.cjs\n```\nmore text after', ['node --test file.cjs']],
    ['### 5.3 Test Gates\n```bash\nnode --test file.cjs\n```\n\n### 5.4 Something Else\n```bash\nnode --test other.cjs\n```', ['node --test file.cjs']]
  ];
  for (const [sheet, expected] of cases) {
    const result = commandsInSection53(sheet);
    assert.deepEqual(result, expected, `commandsInSection53 for ${JSON.stringify(sheet.slice(0, 50))}...`);
  }
});

test('classifyGates handles extremely large result sets without performance degradation', () => {
  const largeResults = [];
  for (let i = 0; i < 1000; i++) {
    largeResults.push({
      attemptId: `attempt-${i}`,
      command: 'git diff --check',
      status: i % 2 === 0 ? 'PASSED' : 'FAILED',
      evidence: `attempt ${i}`,
      tree: FINAL
    });
  }
  // The loop goes i = 0..999, so last i is 999 (odd), so last status is FAILED
  const start = Date.now();
  const rows = classifyGates(largeResults, { finalCommit: FINAL, finalChangedPaths: FINAL_PATHS });
  const elapsed = Date.now() - start;
  assert.ok(elapsed < 1000, `classifyGates should complete large sets quickly, took ${elapsed}ms`);
  assert.equal(rows.length, 13, 'should return all 13 gates');
  const diffCheckRow = rows.find(row => row.id === 'diff-check');
  assert.ok(diffCheckRow, 'diff-check row should exist');
  assert.equal(diffCheckRow.disposition, 'lacking', 'last result (attempt-999, i%2=1) was FAILED, so not recovered');
  assert.equal(diffCheckRow.attemptId, null, 'no passed whitespace result was found, so attemptId stays null');
});

test('classifyGates preserves state across concurrent threads', async () => {
  const { Worker } = require('node:worker_threads');
  const snapshot = JSON.stringify(RECOVERED);
  const script = `
    const { classifyGates } = require(${JSON.stringify(path.join(__dirname, 'job52-acceptance-evidence.cjs'))});
    const { workerData, parentPort } = require('node:worker_threads');
    const before = JSON.stringify(workerData.results);
    for (let i = 0; i < 100; i++) {
      classifyGates(workerData.results, workerData.options);
    }
    parentPort.postMessage({ same: JSON.stringify(workerData.results) === before });
  `;
  function run() {
    return new Promise((resolve, reject) => {
      const worker = new Worker(script, {
        eval: true,
        workerData: { results: JSON.parse(snapshot), options: { finalCommit: FINAL, finalChangedPaths: FINAL_PATHS } }
      });
      worker.once('message', resolve);
      worker.once('error', reject);
    });
  }
  const results = await Promise.all([run(), run(), run()]);
  for (const result of results) {
    assert.equal(result.same, true, 'input array must not be modified by classifyGates');
  }
});

test('classifyGates does not throw on results with circular references', () => {
  const result1 = { attemptId: 'a1', command: 'git diff --check', status: 'PASSED', tree: FINAL };
  const result2 = { attemptId: 'a2', command: 'git diff --check', status: 'PASSED', tree: FINAL };
  result1.self = result1;
  result2.circular = result1;
  // The function should not throw an error, even with circular references.
  // It may produce lacking results since circular properties will cause seesFinalSources to be evaluated correctly
  let rows;
  assert.doesNotThrow(() => {
    rows = classifyGates([result1, result2], CURRENT_OPTIONS);
  });
  assert.ok(rows, 'rows should be returned');
  assert.ok(rows.find(row => row.id === 'diff-check'), 'diff-check row should exist');
});

test('commandCovers handles dotnet filter tokens with and without quotes', () => {
  // Filter tokens can be quoted or unquoted. The function extracts the token
  // but only validates the outer quotes, not the inner structure.
  const cases = [
    ['dotnet test native/Planwharf.Engine.Tests -c Release --filter "FullyQualifiedName~ScenarioParityTests"', 'dotnet test native/Planwharf.Engine.Tests -c Release --filter FullyQualifiedName~ScenarioParityTests', true],
    ["dotnet test native/Planwharf.Engine.Tests -c Release --filter 'FullyQualifiedName~ScenarioParityTests'", 'dotnet test native/Planwharf.Engine.Tests -c Release --filter FullyQualifiedName~ScenarioParityTests', true],
    ['dotnet test native/Planwharf.Engine.Tests -c Release --filter=FullyQualifiedName~ScenarioParityTests', 'dotnet test native/Planwharf.Engine.Tests -c Release --filter FullyQualifiedName~ScenarioParityTests', true],
    ['dotnet test native/Planwharf.Engine.Tests -c Release --filter="FullyQualifiedName~ScenarioParityTests"', 'dotnet test native/Planwharf.Engine.Tests -c Release --filter FullyQualifiedName~ScenarioParityTests', true]
  ];
  for (const [result, gate, expected] of cases) {
    assert.equal(commandCovers(result, gate), expected, `commandCovers filter handling`);
  }
});

test('commandsInSection53 preserves command order and skips only comments', () => {
  const sheet = `### 5.3 Test Gates\n\`\`\`bash\n# Initial comment\nnode --test file1.cjs\n# Middle comment\nnode --test file2.cjs\n  # Indented comment\nnode --test file3.cjs\n# Final comment\n\`\`\`\n`;
  const commands = commandsInSection53(sheet);
  assert.deepEqual(commands, ['node --test file1.cjs', 'node --test file2.cjs', 'node --test file3.cjs']);
});

test('classifyGates correctly handles results with missing or empty optional fields', () => {
  const incomplete = [
    { command: 'git diff --check', status: 'PASSED', tree: FINAL },
    { attemptId: 'a1', command: 'git diff --check', status: 'PASSED' },
    { attemptId: 'a2', command: 'git diff --check', tree: FINAL },
    { attemptId: 'a3', status: 'PASSED', tree: FINAL },
    { attemptId: 'a4', command: '', status: 'PASSED', tree: FINAL }
  ];
  const rows = classifyGates(incomplete, CURRENT_OPTIONS);
  assert.equal(rows.find(row => row.id === 'diff-check').disposition, 'lacking');
});

test('commandCovers rejects case-sensitive mismatches except for file paths on Windows', () => {
  assert.equal(commandCovers('GIT diff --check', 'git diff --check'), false);
  assert.equal(commandCovers('NODE --test file.cjs', 'node --test file.cjs'), false);
  assert.equal(commandCovers('DOTNET build', 'dotnet build'), false);
  assert.equal(commandCovers('node --test File.cjs', 'node --test file.cjs'), false);
});

test('commandsInSection53 stops at the first closing fence, even with nested fences', () => {
  const sheet = '### 5.3 Test Gates\n```bash\nnode --test file.cjs\n```\n\n```bash\necho should not parse\n```';
  const commands = commandsInSection53(sheet);
  assert.deepEqual(commands, ['node --test file.cjs']);
});

test('classifyGates with mixed disposition results keeps the latest status', () => {
  const mixed = [
    { attemptId: 'a1', command: 'git diff --check', status: 'PASSED', evidence: 'first', tree: FINAL },
    { attemptId: 'a2', command: 'git diff --check', status: 'FAILED', evidence: 'second', tree: FINAL },
    { attemptId: 'a3', command: 'git diff --check', status: 'PASSED', evidence: 'third', tree: FINAL }
  ];
  const rows = classifyGates(mixed, { finalCommit: FINAL, finalChangedPaths: FINAL_PATHS });
  const diffCheckRow = rows.find(row => row.id === 'diff-check');
  // The last result was PASSED, so it should be recovered
  assert.equal(diffCheckRow.disposition, 'recovered');
  assert.equal(diffCheckRow.attemptId, 'a3', 'should use latest result from the input array');
  assert.equal(diffCheckRow.evidence, 'third');
});
