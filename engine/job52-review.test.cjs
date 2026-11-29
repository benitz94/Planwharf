'use strict';
// Independent review locks for Job 52 at 3e28720. These read the current sources. The 844-pass log stays in
// engineering-logs/, which git ignores, so a fresh checkout cannot read it.
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

const root = path.join(__dirname, '..');
function read(relative) {
  return fs.readFileSync(path.join(root, relative), 'utf8');
}

test('a closed prompt pipe is ignored and any other stdin error still fails the worker', () => {
  const runner = read('engine/runner.cjs');
  const guard = runner.slice(runner.indexOf('function writePrompt'), runner.indexOf('function abortAsk'));
  assert.match(guard, /error\.code === 'EPIPE' \|\| error\.code === 'EOF'/);
  assert.match(guard, /child\.kill\(\)/);
  assert.match(guard, /onError\(error\)/);
  assert.doesNotMatch(guard, /error\.code === 'EPIPE' \|\| error\.code === 'EOF'[\s\S]*return;[\s\S]*return;/);
  const other = guard.split("error.code === 'EOF'")[1];
  assert.match(other, /failed = true/);
  assert.match(other, /child\.kill\(\)/);
});

test('the transport and noreply checks still require success', () => {
  const transport = read('engine/provider-transport.test.cjs');
  assert.match(transport, /assert\.equal\(worker\.status, 0,/);
  assert.match(transport, /assert\.equal\(worker\.error, undefined\)/);
  const push = read('engine/push-email.test.cjs');
  assert.match(push, /GH007\|hook declined\|rejected\|non-fast-forward\|failed to push/);
  assert.match(push, /if \(firstPush\.status === 0 \|\| named\) break;/);
  assert.match(push, /assert\.equal\(firstPush\.status, 0, 'the first commit has the noreply address/);
  assert.equal((push.match(/for \(let attempt = 0; attempt < 5/g) || []).length, 1);
});

test('the composition root still has one state, the execution bridge, and project home', () => {
  const source = read('native/Planwharf.Engine/Orchestrator.cs');
  assert.match(source, /public static Orchestrator Create\(OrchestratorOptions options\)/);
  assert.match(source, /OrchestratorState\.Load\(/);
  assert.match(source, /Execution\.CreateExecutionBridge\(/);
  assert.match(source, /_state\.AttachExecutionBridge\(_bridge\)/);
  assert.match(source, /ProjectHome\.GetProjectHomeAsync\(/);
  const work = read('native/Planwharf.Engine/Orchestrator.Work.cs');
  assert.match(work, /ApproveAsync\(/);
  assert.match(work, /StartAutoTaskAsync\(/);
  for (const name of ['Orchestrator.Ask.cs', 'Orchestrator.Team.cs', 'Orchestrator.Quota.cs', 'Orchestrator.Research.cs', 'Orchestrator.Autonomy.cs', 'Orchestrator.PullRequests.cs']) {
    assert.equal(fs.existsSync(path.join(root, 'native/Planwharf.Engine', name)), true, name);
  }
});

test('the progress notes record the review, the branch deviation, and the linker exception', () => {
  const progress = read('docs/BUILT-WITH-PLANWHARF.md');
  const section = progress.split('## Job 52 composition root, waiting for review')[1].split('## Job 51 port complete')[0];
  assert.match(section, /Independent review of `3e28720f2465d247ee7d66d93c6575ad04f047df` by grok-4\.7: Approved, 0 blocking issues/);
  assert.match(section, /port\/52-composition-root/);
  assert.match(section, /planwharf\/take-job-52-on-a-new-port-52-composition/);
  assert.match(section, /does not replace this command/);
  assert.match(section, /844 passed, 0 failed/);
  assert.match(section, /No toolchain was installed/);
  assert.doesNotMatch(section, /Native AOT publish (passed|succeeded)/i);
  const next = read('docs/NEXT-WORK.md');
  assert.match(next, /Independent review by grok-4\.7 at `3e28720`/);
  assert.match(next, /port\/52-composition-root/);
  assert.match(read('native/porting/PLAN.md'), /independent review by grok-4\.7 at `3e28720`/);
});
