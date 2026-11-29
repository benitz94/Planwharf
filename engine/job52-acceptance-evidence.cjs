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
    const gateFilter = filterToken(gate);
    const resultFilter = filterToken(result);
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

function filterToken(command) {
  const raw = (command.match(/--filter(?:=|\s+)(\S+)/) || [])[1] || '';
  if ((raw.startsWith('"') && raw.endsWith('"')) || (raw.startsWith("'") && raw.endsWith("'"))) return raw.slice(1, -1);
  return raw;
}

// True when this result was run on the final sources, or those sources did not change the gate's inputs.
// coversFinalSources is explicit: a matching commit id alone cannot hide a later edit.
function seesFinalSources(result, kind, finalChangedPaths) {
  if (result && result.coversFinalSources === true) return true;
  return inputsUnchanged(kind, finalChangedPaths);
}

function inputsUnchanged(kind, finalChangedPaths) {
  // A non-list is not evidence that the inputs were left alone.
  if (!Array.isArray(finalChangedPaths)) return false;
  const paths = finalChangedPaths.filter(file => typeof file === 'string');
  if (kind === 'sheet') return !paths.some(file => file.endsWith('.md') && file.includes('native/porting/jobs/'));
  if (kind === 'parity' || kind === 'javascript') return !paths.some(file => /\.(cjs|js|mjs)$/.test(file));
  return false;
}

function resultList(value) {
  return Array.isArray(value) ? value.filter(result => result && typeof result === 'object' && !Array.isArray(result)) : [];
}

function lastOf(items) {
  return items.length ? items[items.length - 1] : null;
}

function take(row, result, disposition) {
  row.disposition = disposition;
  row.attemptId = result.attemptId || null;
  row.evidence = result.evidence || '';
}

// Returns one row per gate. disposition is recovered, preserved, or lacking.
// The latest matching result wins, so an earlier pass cannot hide a later failure.
function classifyGates(results, options) {
  const source = resultList(results);
  const requestedPaths = options && Object.prototype.hasOwnProperty.call(options, 'finalChangedPaths')
    ? options.finalChangedPaths
    : [];
  const finalChangedPaths = Array.isArray(requestedPaths) ? requestedPaths : null;
  const finalCommit = options && options.finalCommit || '';
  const buildGate = 'dotnet build native/Planwharf.Engine -c Release';
  const finalBuilds = source.filter(result => result.coversFinalCsharp && commandCovers(result.command, buildGate));
  const lastBuild = lastOf(finalBuilds);
  const built = !!(lastBuild && lastBuild.status === 'PASSED');
  const rows = [];
  for (const gate of GATES) {
    const matches = source.filter(result => commandCovers(result.command, gate.command));
    const row = { id: gate.id, command: gate.command, kind: gate.kind, disposition: 'lacking', attemptId: null, evidence: '' };
    if (gate.kind === 'aot') {
      const latest = lastOf(matches.filter(result => result.coversFinalCsharp));
      const evidence = latest && latest.evidence || '';
      if (latest && latest.status === 'PASSED' && !LINKER.test(evidence)) take(row, latest, 'recovered');
      else if (latest && latest.status === 'FAILED' && LINKER.test(evidence)) take(row, latest, 'preserved');
    } else if (gate.kind === 'javascript') {
      const latest = lastOf(matches);
      // A run marked on the final sources counts after JavaScript changed. An older pass does not.
      if (latest && latest.status === 'PASSED' && seesFinalSources(latest, 'javascript', finalChangedPaths)) {
        take(row, latest, latest.coversFinalSources === true ? 'recovered' : 'preserved');
      }
    } else if (gate.kind === 'whitespace') {
      const latest = lastOf(matches.filter(result => result.tree === finalCommit));
      if (latest && latest.status === 'PASSED') take(row, latest, 'recovered');
    } else if (gate.kind === 'csharp') {
      const latest = lastOf(matches.filter(result => result.coversFinalCsharp));
      // Suite and scenario results are valid only with the latest Release build of the same sources.
      if (latest && latest.status === 'PASSED' && (gate.id === 'build' || built)) take(row, latest, 'recovered');
    } else {
      const latest = lastOf(matches);
      if (latest && latest.status === 'PASSED' && seesFinalSources(latest, gate.kind, finalChangedPaths)) take(row, latest, 'recovered');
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

module.exports = { GATES, LINKER, normalize, commandCovers, inputsUnchanged, seesFinalSources, classifyGates, lackingGates, commandsInSection53 };
