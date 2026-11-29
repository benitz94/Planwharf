'use strict';
const { spawn } = require('child_process');
const { gitEnvironment } = require('./project-workspace.cjs');

function run(folder, cmd, args) {
  return new Promise(resolve => {
    // A worker blocks every push. Repairing a pull request is an intentional push, so Git and gh
    // start from a clean Git environment, the same way the commit button does.
    const env = cmd === 'git' || cmd === 'gh' ? gitEnvironment() : process.env;
    const child = spawn(cmd, args, { cwd: folder, windowsHide: true, stdio: ['ignore', 'pipe', 'pipe'], env });
    let stdout = '', stderr = '';
    child.stdout.on('data', chunk => { stdout += chunk; });
    child.stderr.on('data', chunk => { stderr += chunk; });
    child.on('error', error => resolve({ status: 1, stdout, stderr: error.message }));
    child.on('close', code => resolve({ status: code, stdout, stderr }));
  });
}

// The same reds the panel shows: a failed check run, or an older commit status such as ci/circleci.
const RED = ['FAILURE', 'TIMED_OUT', 'CANCELLED', 'ACTION_REQUIRED', 'STARTUP_FAILURE', 'ERROR'];
// A check GitHub cancelled or could not start (no free machine, for example) did not fail on the code:
// it needs to run again, not a model.
const NOT_RUN = ['CANCELLED', 'STARTUP_FAILURE'];
const conclusionOf = check => String(check && (check.conclusion || check.state) || '').toUpperCase();
function notRunChecks(rollup) {
  return (Array.isArray(rollup) ? rollup : []).filter(check => NOT_RUN.includes(conclusionOf(check)))
    .map(check => ({ name: String(check && (check.name || check.context) || '').trim(), runId: (String(check && (check.detailsUrl || check.targetUrl) || '').match(/\/actions\/runs\/(\d+)/) || [])[1] || null }))
    .filter(check => check.name);
}
function failingNames(rollup) {
  return (Array.isArray(rollup) ? rollup : []).filter(check => RED.includes(conclusionOf(check)) && !NOT_RUN.includes(conclusionOf(check)))
    .map(check => String(check && (check.name || check.context) || '').trim()).filter(Boolean);
}

// The failing checks with the GitHub Actions job that ran each, so their logs can be read.
function failingJobs(rollup) {
  return (Array.isArray(rollup) ? rollup : []).filter(check => RED.includes(conclusionOf(check)) && !NOT_RUN.includes(conclusionOf(check)))
    .map(check => ({ name: String(check && (check.name || check.context) || '').trim(), jobId: (String(check && (check.detailsUrl || check.targetUrl) || '').match(/\/job\/(\d+)/) || [])[1] || null }))
    .filter(check => check.name);
}

// The lines of a failed log that name the failure, with the few lines after each (where test runners
// print what was expected and what came). Passing tests are left out even when their name says "fail".
const FAILURE_LINE = /\b(fail(s|ed|ure|ing)?|errors?|not ok|assert\w*|expected|exception|panic)\b|✖|##\[error\]/i;
// A fetch that lists branches named fix/failing-... is not a failure either.
const PASSING_LINE = /^\s*(passed\b|pass\b|ok \d|✔|\*?\s*\[new (branch|tag)\]|[+-]?\s*[0-9a-f]{7,}\.\.[0-9a-f]{7,}\s)/i;
function failureExcerpt(log, { maxLines = 60, maxChars = 6000 } = {}) {
  const lines = String(log || '').split(/\r?\n/).map(line => line
    // `gh run view --log-failed` starts each line with the job and step names, then a timestamp.
    .replace(/^[^\t]*\t[^\t]*\t/, '')
    .replace(/^\uFEFF?\d{4}-\d\d-\d\dT[\d:.]+Z ?/, '')
    .trimEnd());
  const keep = new Set();
  lines.forEach((line, index) => {
    if (!FAILURE_LINE.test(line) || PASSING_LINE.test(line) || /^\W*(fail|error)s?\s*[:=]?\s*0\b/i.test(line)) return;
    for (let next = index; next < Math.min(lines.length, index + 5); next += 1) keep.add(next);
  });
  const picked = [];
  let size = 0, last = -2;
  for (const index of [...keep].sort((a, b) => a - b)) {
    const line = (index > last + 1 && picked.length ? '...\n' : '') + lines[index];
    if (picked.length >= maxLines || size + line.length > maxChars) { picked.push('... (cut; read the whole log)'); break; }
    picked.push(line); size += line.length + 1; last = index;
  }
  return picked.join('\n').trim();
}

// Read the log of each failing check (four at most) so the model is told what failed, not only its name.
async function readFailingLogs(folder, jobs, runCommand = run) {
  const out = [];
  for (const job of (jobs || []).slice(0, 4)) {
    if (!job.jobId) { out.push({ name: job.name, jobId: null, excerpt: '' }); continue; }
    const read = await runCommand(folder, 'gh', ['run', 'view', '--job', job.jobId, '--log-failed']);
    out.push({ name: job.name, jobId: job.jobId, excerpt: read.status === 0 ? failureExcerpt(read.stdout) : '' });
  }
  return out;
}

async function listPrs(folder) {
  const listed = await run(folder, 'gh', ['pr', 'list', '--state', 'open', '--json', 'number,title,mergeable,headRefName,statusCheckRollup,url']);
  if (listed.status !== 0) return { ok: false, reason: (listed.stderr || 'Could not read pull requests.').trim().split(/\r?\n/)[0] };
  let prs;
  try { prs = JSON.parse(listed.stdout || '[]'); } catch { return { ok: false, reason: 'Pull request list was not readable.' }; }
  return { ok: true, prs: prs.map(pr => ({
    number: pr.number,
    title: pr.title,
    branch: pr.headRefName,
    url: pr.url,
    conflicts: pr.mergeable === 'CONFLICTING',
    failing: failingNames(pr.statusCheckRollup)
  })) };
}

// Merge the default branch into a conflicting pull request and push when it merges cleanly.
async function resolveConflicts(folder, number, runCommand = run) {
  const view = await runCommand(folder, 'gh', ['pr', 'view', String(number), '--json', 'headRefName,baseRefName,mergeable']);
  if (view.status !== 0) return { ok: false, reason: 'Pull request not found.' };
  let pr;
  try { pr = JSON.parse(view.stdout); } catch { return { ok: false, reason: 'Pull request was not readable.' }; }
  if (!pr || typeof pr !== 'object') return { ok: false, reason: 'Pull request was not readable.' };
  if (pr.mergeable !== 'CONFLICTING') return { ok: true, changed: false, reason: 'No conflicts.' };
  const checkout = await runCommand(folder, 'gh', ['pr', 'checkout', String(number)]);
  if (checkout.status !== 0) return { ok: false, reason: 'Could not check out the pull request.' };
  await runCommand(folder, 'git', ['fetch', 'origin', pr.baseRefName]);
  const merged = await runCommand(folder, 'git', ['merge', 'origin/' + pr.baseRefName, '--no-edit']);
  if (merged.status !== 0) {
    await runCommand(folder, 'git', ['merge', '--abort']);
    const files = (await runCommand(folder, 'git', ['diff', '--name-only', '--diff-filter=U'])).stdout.split(/\r?\n/).filter(Boolean);
    return { ok: false, reason: 'Conflicts need a decision.', files };
  }
  const pushed = await runCommand(folder, 'git', ['push']);
  return pushed.status === 0
    ? { ok: true, changed: true, reason: 'Merged the base branch and pushed.' }
    : { ok: false, reason: 'Merged, but the push failed. The commit is saved locally.' };
}

// Fixing a pull request in the background, the way a reviewer does: in a copy of the folder of its own (a
// git worktree on the pull request's branch), never in the owner's folder, and pushed to the same branch,
// so the same pull request updates. The engine merges the base branch; a model fixes what is left.
async function prepareFix(folder, number, worktree, runCommand = run) {
  const view = await runCommand(folder, 'gh', ['pr', 'view', String(number), '--json', 'headRefName,baseRefName,mergeable,statusCheckRollup,state']);
  if (view.status !== 0) return { ok: false, reason: 'Pull request not found.' };
  let pr;
  try { pr = JSON.parse(view.stdout); } catch { return { ok: false, reason: 'Pull request was not readable.' }; }
  if (!pr || typeof pr !== 'object') return { ok: false, reason: 'Pull request was not readable.' };
  if (pr.state && String(pr.state).toUpperCase() !== 'OPEN') return { ok: false, reason: 'The pull request is not open.' };
  const branch = pr.headRefName, base = pr.baseRefName || 'main';
  if (!/^[A-Za-z0-9][A-Za-z0-9._/-]*$/.test(branch || '') || !/^[A-Za-z0-9][A-Za-z0-9._/-]*$/.test(base)) return { ok: false, reason: 'The pull request branch has an unusual name.' };
  const failing = failingNames(pr.statusCheckRollup);
  const notRun = notRunChecks(pr.statusCheckRollup);
  const prepared = await prepareWorktree(folder, { branch, base, failing }, worktree, runCommand);
  if (!prepared || !prepared.ok) return prepared;
  const logs = failing.length ? await readFailingLogs(folder, failingJobs(pr.statusCheckRollup), runCommand) : [];
  return { ...prepared, notRun, logs };
}

async function prepareWorktree(folder, { branch, base, failing = [] }, worktree, runCommand = run) {
  const fetched = await runCommand(folder, 'git', ['fetch', 'origin', `+refs/heads/${branch}:refs/remotes/origin/${branch}`, `+refs/heads/${base}:refs/remotes/origin/${base}`]);
  if (fetched.status !== 0) return { ok: false, reason: 'Could not fetch the pull request branch.' };
  require('node:fs').mkdirSync(require('node:path').dirname(worktree), { recursive: true });
  const added = await runCommand(folder, 'git', ['worktree', 'add', '--detach', worktree, 'origin/' + branch]);
  if (added.status !== 0) return { ok: false, reason: 'Could not make a copy of the folder for the fix.' };
  const before = (await runCommand(worktree, 'git', ['rev-parse', 'HEAD'])).stdout.trim();
  const merged = await runCommand(worktree, 'git', ['merge', 'origin/' + base, '--no-edit']);
  const conflicts = merged.status === 0 ? [] : (await runCommand(worktree, 'git', ['diff', '--name-only', '--diff-filter=U'])).stdout.split(/\r?\n/).filter(Boolean);
  if (merged.status !== 0 && !conflicts.length) { await removeWorktree(folder, worktree); return { ok: false, reason: 'The base branch could not be merged.' }; }
  return { ok: true, branch, base, before, conflicts, failing };
}

// After the model: nothing left unmerged, no conflict markers, everything committed; then the push.
async function finishFix(folder, worktree, fix, number) {
  const unmerged = (await run(worktree, 'git', ['diff', '--name-only', '--diff-filter=U'])).stdout.split(/\r?\n/).filter(Boolean);
  if (unmerged.length) return { ok: false, reason: 'Conflicts are still open in: ' + unmerged.join(', ') + '.' };
  const markers = await run(worktree, 'git', ['grep', '-l', '-E', '^(<<<<<<< |>>>>>>> )', '--', ...(fix.conflicts.length ? fix.conflicts : ['.'])]);
  if (markers.status === 0 && markers.stdout.trim()) return { ok: false, reason: 'Conflict markers are left in: ' + markers.stdout.trim().split(/\r?\n/).join(', ') + '.' };
  const fs = require('node:fs'), path = require('node:path');
  const gitDir = (await run(worktree, 'git', ['rev-parse', '--git-dir'])).stdout.trim();
  if (gitDir && fs.existsSync(path.resolve(worktree, gitDir, 'MERGE_HEAD'))) {
    await run(worktree, 'git', ['add', '-A']);
    const committed = await run(worktree, 'git', ['commit', '--no-edit']);
    if (committed.status !== 0) return { ok: false, reason: 'The merge could not be committed.' };
  }
  if ((await run(worktree, 'git', ['status', '--porcelain'])).stdout.trim()) {
    await run(worktree, 'git', ['add', '-A']);
    const committed = await run(worktree, 'git', ['commit', '-m', `Fix pull request #${number}`]);
    if (committed.status !== 0) return { ok: false, reason: 'The fix could not be committed.' };
  }
  const head = (await run(worktree, 'git', ['rev-parse', 'HEAD'])).stdout.trim();
  if (head === fix.before) return { ok: true, changed: false, reason: 'Nothing needed changing.' };
  // Never a force push: if someone pushed to the branch meanwhile, the push is refused and nothing is lost.
  // The commit stays in this copy. The caller must not delete it.
  const pushed = await run(worktree, 'git', ['push', 'origin', 'HEAD:refs/heads/' + fix.branch]);
  if (pushed.status !== 0) {
    const why = (pushed.stderr || '').trim().split(/\r?\n/).filter(Boolean).slice(-1)[0] || 'the remote refused it';
    return { ok: false, kept: true, reason: 'The push was refused: ' + why + ' The commit is saved locally.' };
  }
  return { ok: true, changed: true, reason: 'Pushed to ' + fix.branch + '.' };
}

async function removeWorktree(folder, worktree) {
  await run(folder, 'git', ['worktree', 'remove', '--force', worktree]);
  await run(folder, 'git', ['worktree', 'prune']);
}

// Run again the checks GitHub cancelled, once per workflow run: only the jobs that did not pass.
async function rerunNotRun(folder, notRun, runCommand = run) {
  const runs = [...new Set((notRun || []).map(check => check.runId).filter(Boolean))];
  const done = [];
  for (const runId of runs) {
    const result = await runCommand(folder, 'gh', ['run', 'rerun', runId, '--failed']);
    if (result.status === 0) done.push(runId);
  }
  return { asked: runs.length, rerun: done.length };
}

module.exports = { failingJobs, failureExcerpt, readFailingLogs, listPrs, resolveConflicts, prepareFix, prepareWorktree, finishFix, removeWorktree, rerunNotRun, notRunChecks, failingNames };
