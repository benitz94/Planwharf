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
