'use strict';
// Classifies Job 52 §5.3 gate evidence recovered from worker results.
// A result counts against the final changes only when the gate's inputs are
// unchanged by that commit, or the result ran on the C# sources that commit contains.
const LINKER = /platform linker|link\.exe|Desktop Development for C\+\+/i;

const GATES = [
  { id: 'sheet-job46', command: 'node --test engine/job46-sheet.test.cjs', kind: 'sheet' },
  { id: 'sheet-earlier', command: 'node --test engine/job44-sheet.test.cjs engine/job42-sheet.test.cjs engine/job37-sheet.test.cjs engine/job23-sheet.test.cjs', kind: 'sheet' },
  { id: 'record', command: 'node native/porting/parity/record.cjs', kind: 'parity' },
  { id: 'record-check', command: 'node native/porting/parity/record.cjs --check', kind: 'parity' },
  { id: 'scenarios', command: 'node native/porting/parity/scenarios.cjs', kind: 'parity' },
  { id: 'scenarios-check', command: 'node native/porting/parity/scenarios.cjs --check', kind: 'parity' },
  { id: 'parity-test', command: 'node --test engine/parity.test.cjs', kind: 'parity' },
  { id: 'build', command: 'dotnet build native/Planwharf.Engine -c Release', kind: 'csharp' },
  { id: 'test', command: 'dotnet test native/Planwharf.Engine.Tests -c Release', kind: 'csharp' },
  { id: 'scenario-tests', command: 'dotnet test native/Planwharf.Engine.Tests -c Release --filter ScenarioParityTests', kind: 'csharp' },
  { id: 'aot', command: 'dotnet publish native/Planwharf.Engine -c Release -r win-x64 -p:PublishAot=true -p:NativeLib=Shared', kind: 'aot' },
  { id: 'ci', command: 'node scripts/engineering/ci.cjs', kind: 'javascript' },
  { id: 'diff-check', command: 'git diff --check', kind: 'whitespace' }
];

function normalize(command) {
  return String(command || '').replace(/\s+/g, ' ').trim();
}

function nodeTestFiles(command) {
  const text = normalize(command);
  if (!text.startsWith('node --test ')) return null;
  return text.slice('node --test '.length).split(' ').filter(Boolean);
}

// True when a worker command is the gate, or a documented equivalent of it.
function commandCovers(resultCommand, gateCommand) {
  const result = normalize(resultCommand);
  const gate = normalize(gateCommand);
  if (!result || !gate) return false;
  if (result === gate) return true;
  const gateFiles = nodeTestFiles(gate);
  const resultFiles = nodeTestFiles(result);
  if (gateFiles && resultFiles) return gateFiles.every(file => resultFiles.includes(file));
  if (gate.startsWith('dotnet build ') && result.startsWith('dotnet build ')) {
    return normalize(result.replace(/ --no-restore\b/g, '')) === gate;
  }
  if (gate.startsWith('dotnet test ') && result.startsWith('dotnet test ')) {
    const gateFilter = (gate.match(/--filter\s+(\S+)/) || [])[1] || '';
    const resultFilter = (result.match(/--filter\s+(\S+)/) || [])[1] || '';
    if (gateFilter) {
      const same = resultFilter === gateFilter || resultFilter === `FullyQualifiedName~${gateFilter}`;
      if (!same) return false;
    } else if (resultFilter) return false;
    const gateProject = gate.split(' ')[2];
    const resultProject = result.split(' ')[2];
    return gateProject === resultProject && / -c Release\b/.test(gate) && / -c Release\b/.test(result);
  }
  if (gate.startsWith('dotnet publish ') || gate.startsWith('node native/porting/parity/')) return false;
  return false;
}

function inputsUnchanged(kind, finalChangedPaths) {
  const paths = finalChangedPaths || [];
  if (kind === 'sheet') return !paths.some(file => file.endsWith('.md') && file.includes('native/porting/jobs/'));
  if (kind === 'parity' || kind === 'javascript') return !paths.some(file => /\.(cjs|js|mjs)$/.test(file));
  return false;
}

// Returns one row per gate. disposition is recovered, preserved, or lacking.
function classifyGates(results, options) {
  const finalChangedPaths = options && options.finalChangedPaths || [];
  const finalCommit = options && options.finalCommit || '';
  const rows = [];
  for (const gate of GATES) {
    const matches = (results || []).filter(result => result && commandCovers(result.command, gate.command));
    const row = { id: gate.id, command: gate.command, kind: gate.kind, disposition: 'lacking', attemptId: null, evidence: '' };
    if (gate.kind === 'aot') {
      const preserved = matches.find(result => result.coversFinalCsharp && result.status === 'FAILED' && LINKER.test(result.evidence || ''));
      if (preserved) {
        row.disposition = 'preserved';
        row.attemptId = preserved.attemptId;
        row.evidence = preserved.evidence;
      }
    } else if (gate.kind === 'javascript') {
      const fresh = matches.find(result => result.status === 'PASSED' && inputsUnchanged('javascript', finalChangedPaths));
      if (fresh) {
        row.disposition = 'preserved';
        row.attemptId = fresh.attemptId;
        row.evidence = fresh.evidence;
      }
    } else if (gate.kind === 'whitespace') {
      const bound = matches.find(result => result.status === 'PASSED' && result.tree === finalCommit);
      if (bound) {
        row.disposition = 'recovered';
        row.attemptId = bound.attemptId;
        row.evidence = bound.evidence;
      }
    } else if (gate.kind === 'csharp') {
      const current = matches.find(result => result.status === 'PASSED' && result.coversFinalCsharp);
      const built = (results || []).some(result => result && result.status === 'PASSED' && result.coversFinalCsharp && commandCovers(result.command, 'dotnet build native/Planwharf.Engine -c Release'));
      // The full suite gate is valid only together with a Release build of the same final sources.
      if (current && (gate.id !== 'test' || built)) {
        row.disposition = 'recovered';
        row.attemptId = current.attemptId;
        row.evidence = current.evidence;
      }
    } else if (inputsUnchanged(gate.kind, finalChangedPaths)) {
      const passed = matches.find(result => result.status === 'PASSED');
      if (passed) {
        row.disposition = 'recovered';
        row.attemptId = passed.attemptId;
        row.evidence = passed.evidence;
      }
    }
    rows.push(row);
  }
  return rows;
}

function lackingGates(rows) {
  return rows.filter(row => row.disposition === 'lacking').map(row => row.id);
}

// Commands inside the §5.3 fence, in order, ignoring comments and blank lines.
function commandsInSection53(sheetText) {
  const section = String(sheetText || '').split('### 5.3 Test Gates')[1] || '';
  const fence = section.split('```bash')[1] || '';
  const body = fence.split('```')[0] || '';
  return body.split(/\r?\n/).map(line => line.trim()).filter(line => line && !line.startsWith('#'));
}

module.exports = { GATES, LINKER, normalize, commandCovers, inputsUnchanged, classifyGates, lackingGates, commandsInSection53 };
