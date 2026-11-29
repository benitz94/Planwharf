'use strict';
// Fix in the background tells the model what failed: Planwharf reads the log of each red check and puts
// the lines that name the failure in the work. A model run with no terminal cannot use `gh run view`
// without a job id, so the old advice gave it only the names of the checks.
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const pr = require('./pr-check.cjs');
const { createOrchestrator } = require('./orchestrator.js');
const { createAttemptEngine } = require('./attempts.js');
const { gitEnvironment } = require('./project-workspace.cjs');

const step = (line, stamp = '2026-11-29T08:14:29.7338550Z') => `build (macos-latest, osx-arm64)\tRun tests\t${stamp} ${line}`;
const macLog = [
  step(' * [new branch]      fix/failing-tests                        -> origin/fix/failing-tests'),
  step('  Passed Planwharf.Native.Tests.PullPanelWindowTests.A_failed_fix_is_shown [214 ms]'),
  step('  Failed Planwharf.Engine.Tests.OrchestratorTests.Inspection_refuses_a_folder [10 ms]'),
  step('  Error Message:'),
  step('   Assert.Equal() Failure: Strings differ'),
  step('Expected: "/var/folders/q2/p1t6"'),
  step('Actual:   "/private/var/folders/q2"'),
  step('  Stack Trace:'),
  step('     at OrchestratorTests.cs:line 473'),
  step('unrelated line one'),
  step('unrelated line two'),
  step('unrelated line three'),
  step('unrelated line four'),
  step('unrelated line five'),
  step('Failed!  - Failed:     2, Passed:  3059')
].join('\n');

test('the excerpt keeps the failure and what was expected, and leaves out passing tests and branch names', () => {
  const excerpt = pr.failureExcerpt(macLog);
  assert.match(excerpt, /Failed Planwharf\.Engine\.Tests\.OrchestratorTests\.Inspection_refuses_a_folder/);
  assert.match(excerpt, /Expected: "\/var\/folders\/q2\/p1t6"/);
  assert.match(excerpt, /Actual: {3}"\/private\/var\/folders\/q2"/);
  assert.match(excerpt, /Failed!  - Failed: {5}2/);
  assert.doesNotMatch(excerpt, /A_failed_fix_is_shown/);
  assert.doesNotMatch(excerpt, /new branch/);
  assert.equal(pr.failureExcerpt('ℹ fail 0\n# fail 0\nErrors: 0'), '', 'a count of zero failures is not a failure');
  assert.doesNotMatch(excerpt, /2026-11-29T/, 'timestamps and step names are stripped');
  assert.doesNotMatch(excerpt, /Run tests/);
  assert.match(excerpt, /\.\.\.\nFailed!/, 'a gap between kept lines is marked');
  const long = pr.failureExcerpt(Array.from({ length: 500 }, (_, i) => `not ok ${i} - case ${i}`).join('\n'), { maxLines: 10 });
  assert.equal(long.split('\n').length, 11);
  assert.match(long, /cut; read the whole log/);
  assert.equal(pr.failureExcerpt('all good\nnothing here'), '');
});

test('the failing checks keep the job that ran them', () => {
  assert.deepEqual(pr.failingJobs([
    { name: 'offline', conclusion: 'FAILURE', detailsUrl: 'https://github.com/o/r/actions/runs/1/job/22' },
    { context: 'ci/circleci', state: 'ERROR', targetUrl: 'https://circleci.com/x' },
    { name: 'mac', conclusion: 'CANCELLED', detailsUrl: 'https://github.com/o/r/actions/runs/1/job/23' },
    { name: 'linux', conclusion: 'SUCCESS', detailsUrl: 'https://github.com/o/r/actions/runs/1/job/24' }
  ]), [{ name: 'offline', jobId: '22' }, { name: 'ci/circleci', jobId: null }]);
});

test('preparing a fix reads the log of each failing check by its job', async () => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'pw-pr-logs-'));
  const calls = [];
  const run = async (_cwd, cmd, args) => {
    calls.push([cmd, ...args].join(' '));
    if (cmd === 'gh' && args[0] === 'pr') return { status: 0, stdout: JSON.stringify({ state: 'OPEN', headRefName: 'feat/x', baseRefName: 'main', statusCheckRollup: [
      { name: 'build (macos-latest, osx-arm64)', conclusion: 'FAILURE', detailsUrl: 'https://github.com/o/r/actions/runs/7/job/42' },
      { name: 'offline', conclusion: 'FAILURE', detailsUrl: 'https://github.com/o/r/actions/runs/7/job/43' },
      { context: 'ci/circleci', state: 'FAILURE' }] }) };
    if (cmd === 'gh' && args.join(' ') === 'run view --job 42 --log-failed') return { status: 0, stdout: macLog };
    if (cmd === 'gh') return { status: 1, stdout: '', stderr: 'HTTP 404' };
    return { status: 0, stdout: 'abc\n', stderr: '' };
  };
  const fix = await pr.prepareFix(path.join(root, 'project'), 5, path.join(root, 'copy'), run);
  assert.equal(fix.ok, true, fix.reason);
  assert.deepEqual(fix.failing, ['build (macos-latest, osx-arm64)', 'offline', 'ci/circleci']);
  assert.equal(fix.logs.length, 3);
  assert.equal(fix.logs[0].jobId, '42');
  assert.match(fix.logs[0].excerpt, /private\/var/);
  assert.deepEqual(fix.logs[1], { name: 'offline', jobId: '43', excerpt: '' }, 'a log that cannot be read leaves the job to read by hand');
  assert.deepEqual(fix.logs[2], { name: 'ci/circleci', jobId: null, excerpt: '' });
  assert.ok(calls.includes('gh run view --job 42 --log-failed'));
  assert.ok(!calls.some(call => call === 'gh run view --log-failed'));
});

test('the model is given the failing lines and a command that works with no terminal', async () => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'pw-pr-logs-work-'));
  const dir = path.join(root, 'data'), folder = path.join(root, 'project');
  fs.mkdirSync(folder, { recursive: true });
  // The worker may only start in a real worktree of the linked folder.
  const git = (cwd, ...args) => {
    const out = require('node:child_process').spawnSync('git', args, { cwd, encoding: 'utf8', env: { ...gitEnvironment(), GIT_AUTHOR_NAME: 't', GIT_AUTHOR_EMAIL: 't@t', GIT_COMMITTER_NAME: 't', GIT_COMMITTER_EMAIL: 't@t' } });
    assert.equal(out.status, 0, out.stderr);
  };
  git(folder, 'init', '-q', '-b', 'main');
  fs.writeFileSync(path.join(folder, 'notes.md'), 'one\n');
  git(folder, 'add', '.'); git(folder, 'commit', '-q', '-m', 'start');
  const model = { id: 'gpt-6-luna', label: 'GPT-6 Luna', provider: 'codex', adapter: 'codex', cli: 'gpt-6-luna', plan: 'codex', enabled: true, available: true, cost: 1, limit: 100, kind: 'light',
    capabilities: { canCode: true, canUseTools: true }, roles: { orchestrator: true, worker: true, verifier: true } };
  const launches = [];
  const orchestra = createOrchestrator({
    dir, readPlan: async () => ({ schema: 2, projects: [{ schema: 1, project: { id: 'biblioteca', name: 'biblioteca', folder }, revisions: [], tasks: [] }] }),
    attempts: createAttemptEngine({ dir }), fetchPlans: null, models: [model],
    spawnWorker: info => { launches.push(info); return { pid: 9 }; }, isProcessAlive: () => false
  });
  const saved = { prepareFix: pr.prepareFix, finishFix: pr.finishFix, removeWorktree: pr.removeWorktree };
  pr.prepareFix = async (_folder, _number, worktree) => (git(folder, 'worktree', 'add', '-q', '--detach', worktree), { ok: true, branch: 'feat/x', base: 'main', before: 'abc', conflicts: [], failing: ['build (macos-latest, osx-arm64)', 'offline', 'ci/circleci'], notRun: [],
    logs: [{ name: 'build (macos-latest, osx-arm64)', jobId: '42', excerpt: pr.failureExcerpt(macLog) }, { name: 'offline', jobId: '43', excerpt: '' }, { name: 'ci/circleci', jobId: null, excerpt: '' }] });
  pr.finishFix = async () => ({ ok: false, reason: 'stopped here' });
  pr.removeWorktree = async () => {};
  try {
    assert.equal((await orchestra.fixPullRequest('biblioteca', 5)).started, true);
    const deadline = Date.now() + 20000;
    while (Date.now() < deadline && orchestra.pullRequestContext('biblioteca').fixing.length) await new Promise(resolve => setTimeout(resolve, 50));
    assert.equal(launches.length, 1, JSON.stringify(orchestra.pullRequestContext('biblioteca').fixes));
    const detail = launches[0].job.detail;
    assert.match(detail, /Planwharf read the log of build \(macos-latest, osx-arm64\)/);
    assert.match(detail, /Actual: {3}"\/private\/var\/folders\/q2"/);
    assert.match(detail, /gh run view --job 42 --log-failed/);
    assert.match(detail, /could not read the log of offline: try `gh run view --job 43 --log-failed`/);
    assert.match(detail, /ci\/circleci is not a GitHub Actions job: read it with `gh pr checks 5`/);
    assert.match(detail, /another operating system/);
    assert.doesNotMatch(detail, /`gh run view --log-failed`/);
  } finally { Object.assign(pr, saved); }
});
