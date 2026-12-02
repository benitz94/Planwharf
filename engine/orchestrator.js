'use strict';

const fs = require('node:fs');
const autonomy = require('./autonomy.cjs');
const plainLines = require('./plain-lines.cjs');
const chatMode = require('./chat-mode.cjs');
const savingMode = require('./saving-mode.cjs');
const path = require('node:path');
const crypto = require('node:crypto');
const { AsyncLocalStorage } = require('node:async_hooks');
const Plan = require('../plan.js');
const { planExhausted, emptyPlans } = require('./planUsage.js');
const { createRepositoryInspector } = require('./repository.cjs');
const { modelRouteError, savingModeError } = require('./model-routing.cjs');
const { createExecutionBridge, readStepTimes } = require('./execution.cjs');
const decisionsInboxModule = require('./decisions-inbox.cjs');
const worktrees = require('./worktrees.cjs');
const { estimate: estimateTimeLeft } = require('./time-left.cjs');
const stepOutcomes = require('./step-outcomes.cjs');
const { renameWithRetry } = require('./atomic-rename.cjs');
const refusals = require('./provider-refusal.cjs');
const projectChecks = require('./project-checks.cjs');
const { linkedWorkspace, requireWorkerWorkspace, within, safeGitWorkspace, gitEnvironment } = require('./project-workspace.cjs');
const { executionNext, homeNext } = require('./execution-next.cjs');
const { loadCatalog, providerViews } = require('./provider-catalog.cjs');
const { adapterFor } = require('./provider-adapters.cjs');
const { diagnoseProvider } = require('./provider-diagnostics.cjs');
const { createInvocationLedger } = require('./invocations.cjs');
const { compactState, recentContext } = require('./briefing.cjs');
const planFile = require('./plan-file.cjs');
const Quota = require('../quota.js');
const { validatePolicy, migratePolicy, usagePolicy, resolveUsageFallback, AUTO_SWITCH_DEFAULT, lowQuota, quotaLeft, quotaLimit, quotaWindows, quotaSwitches, availableAgain } = require('./model-policy.cjs');
const { validateProviderPolicy, providerPolicyFor } = require('./provider-policy.cjs');
const { TOOL_NAMES } = require('./claude.cjs');
const { TOOL_REQUEST } = require('./runner.cjs');
const { ROLE_IDS, VERIFY_SLICE, isVerifySlice, withModelRoles, roleEligibility, permitsAssignment, assignmentRole } = require('./model-roles.cjs');
const { assignmentSession, projectActivitySessions, pagedProjectActivitySessions, readRecordedTail, SESSION_LIMIT } = require('./activity-sessions.cjs');

const LABELS = {
  waiting_on_you: 'Waiting on you',
  propose_grill: 'Grill first',
  idle: 'Idle',
  blocked_no_folder: 'Needs a folder',
  blocked_no_worker: 'No eligible worker',
  needs_approval: 'Plan ready',
  watching: 'Watching',
  complete: 'Evidence complete',
  failed: 'Stopped',
  checkpointed: 'Paused'
};

const PIPELINE_STEPS = [
  { id: 'check', label: 'Check' },
  { id: 'grill', label: 'Grill' },
  { id: 'plan', label: 'Plan' },
  { id: 'approve', label: 'Approve' },
  { id: 'assign', label: 'Assign' },
  { id: 'watch', label: 'Watch' }
];

function stepOf(row) {
  if (!row) return 'idle';
  switch (row.status) {
    case 'blocked_no_folder': return 'check';
    case 'propose_grill':
    case 'waiting_on_you': return 'grill';
    case 'idle': return row.pendingAutoStart ? 'plan' : 'idle';
    case 'needs_approval': return 'approve';
    case 'blocked_no_worker': return 'assign';
    case 'watching':
    case 'checkpointed':
    case 'failed': return 'watch';
    case 'complete': return 'done';
    default: return row.status || 'idle';
  }
}

function pipelineOf(row) {
  const step = stepOf(row);
  const order = PIPELINE_STEPS.map(item => item.id);
  const nowIndex = step === 'done' ? order.length : order.indexOf(step);
  return PIPELINE_STEPS.map((item, i) => {
    let state = 'todo';
    if (step === 'idle') state = 'todo';
    else if (step === 'done' || (nowIndex >= 0 && i < nowIndex)) state = 'done';
    else if (i === nowIndex) state = 'now';
    if (item.id === 'grill' && row && row.grillSkipped && state !== 'now') {
      state = nowIndex > i ? 'skip' : 'todo';
    }
    return { id: item.id, label: item.label, state };
  });
}

const ORCH_NAME = 'Orchestrator';

function orchestratorDoing(row) {
  if (!row) return 'Idle.';
  const n = Array.isArray(row.dispatch) && row.dispatch.length ? row.dispatch.length : (row.workerLabel ? 1 : 0);
  if (row.status === 'watching') {
    const alive = Array.isArray(row.dispatch)
      ? row.dispatch.filter(part => part && part.alive).length
      : (row.workerAlive ? 1 : 0);
    const files = row.facts && Number.isFinite(row.facts.fileCount) ? row.facts.fileCount : null;
    const folder = files == null ? 'project folder' : `${files} files in the project folder`;
    if (/Hit an error/i.test(row.workerActivity || '')) {
      return `Worker looks unhealthy. Monitoring for recovery; I will switch models if it stalls or dies.`;
    }
    return `Monitoring ${n} worker${n === 1 ? '' : 's'} (${alive} alive). Watching process, worker log, and ${folder}.`;
  }
  if (row.status === 'needs_approval') {
    return n > 1
      ? `Split the job into ${n} slices across available workers. Waiting for Approve.`
      : 'Picked a worker. Waiting for Approve.';
  }
  if (row.status === 'propose_grill' || row.status === 'waiting_on_you') return 'Holding assign until grill is closed.';
  if (row.status === 'complete') return 'Verified STATUS: COMPLETE and folder output.';
  if (row.status === 'failed') return 'Stopped monitoring. No remaining worker, or every slice failed.';
  if (row.status === 'checkpointed') return checkpointTalk(row.checkpoint && row.checkpoint.reason).orch;
  if (row.status === 'blocked_no_folder') return 'Cannot inspect: no local folder.';
  if (row.status === 'blocked_no_worker') return 'No eligible worker. Turn a model on, or wait until its provider usage resets.';
  if (row.status === 'idle') return 'Reading the notebook. No job to split.';
  return LABELS[row.status] || 'Idle.';
}

function crewOf(row, leadLabel, execution = {}) {
  const crew = [{
    role: 'Orchestrator',
    name: leadLabel || (row && row.orchestratorLabel) || ORCH_NAME,
    doing: (row && row.orchestratorDoing) || orchestratorDoing(row)
  }];
  const liveWorkers = row && row.status !== 'idle' && row.status !== 'propose_grill' && row.status !== 'waiting_on_you' && row.status !== 'blocked_no_folder';
  const dispatch = liveWorkers && Array.isArray(row.dispatch) ? row.dispatch : [];
  if (dispatch.length) {
    dispatch.forEach(part => {
      const sub = (execution.subTasks || row.subTasks || []).find(sub => sub.id === part.subTaskId && (!part.megaTaskId || sub.megaTaskId === part.megaTaskId));
      const retainedRole = part.activitySession?.role;
      const role = retainedRole === 'reviewer' || (!retainedRole && assignmentRole(sub || part) === 'reviewer') ? 'Reviewer' : 'Worker';
      let doing = part.slice || 'On the plan';
      if (part.historicalAssignment) {
        crew.push({ role, name: part.label || part.modelId, doing: `${part.assignmentJobTitle || 'Historical assignment'}: ${part.activity || 'Original activity is not retained.'}` });
        return;
      }
      if (row.status === 'needs_approval') doing = `${part.slice || 'Whole job'}. Waiting for Approve.`;
      if (row.status === 'watching') doing = part.activity || row.workerActivity
        || `${part.slice || 'Whole job'}. ${part.pid ? `Process ${part.pid}${part.alive ? ' running' : ' stopped'}.` : 'Claimed.'}`;
      if (row.status === 'complete') doing = 'Evidence complete.';
      if (row.status === 'checkpointed') doing = checkpointTalk(row.checkpoint && row.checkpoint.reason).orch;
      if (row.status === 'blocked_no_worker') doing = 'No remaining provider usage.';
      crew.push({ role, name: part.label || part.modelId, doing });
    });
  } else if (row && row.workerLabel && !String(row.workerLabel).includes(' + ')) {
    crew.push({
      role: 'Worker',
      name: row.workerLabel,
      doing: row.status === 'watching'
        ? (row.workerActivity
          || (row.workerPid
            ? `Process ${row.workerPid}${row.workerAlive ? ' running' : ' stopped'}.`
            : 'Claimed.'))
        : row.status === 'needs_approval'
          ? 'Picked. Waiting for Approve.'
          : (row.waitingFor || '')
    });
  } else if (!(row && row.workerLabel)) {
    crew.push({
      role: 'Worker',
      name: 'None yet',
      doing: row && (row.status === 'propose_grill' || row.status === 'waiting_on_you')
        ? 'Not assigned until grill is closed.'
        : 'Not assigned yet.'
    });
  }
  return crew;
}

function clone(value) {
  return JSON.parse(JSON.stringify(value));
}

function notebookProjects(plan) {
  if (!plan) return [];
  return plan.schema === 2 ? plan.projects : [plan];
}

function normalizeModels(models) {
  return (Array.isArray(models) ? models : []).filter(item => item && typeof item.id === 'string').map(item => {
    // Legacy roster-only fixtures have no route. Real configured routes must be valid.
    const routeError = item.provider !== undefined || item.cli !== undefined ? modelRouteError(item) : null;
    return {
      ...item,
      id: item.id,
      label: typeof item.label === 'string' && item.label.trim() ? item.label : item.id,
      enabled: item.enabled === true && (item.providerCatalog || item.available !== false && !routeError),
      available: item.available !== false && !routeError,
      unavailableReason: item.unavailableReason || routeError || null,
      // Listed by the AI tool but impossible to run this way (Codex's internal review model): never usable,
      // unlike a model that is out of quota or failed a moment ago.
      neverUsable: item.catalogExcluded === true || (item.available !== false && Boolean(routeError)),
      availabilityVerified: item.availabilityVerified,
      availabilityWarning: item.availabilityWarning || null,
      provider: item.provider,
      modelRouting: item.modelRouting,
      plan: typeof item.plan === 'string' && item.plan.trim() ? item.plan : 'Unnamed plan',
      kind: item.kind === 'premium' || item.kind === 'local' ? item.kind : 'default',
      cost: Number.isFinite(item.cost) && item.cost >= 0 ? item.cost : 1,
      limit: Number.isFinite(item.limit) && item.limit > 0 ? item.limit : 50,
      cli: typeof item.cli === 'string' && item.cli.trim() ? item.cli : undefined
    };
  });
}

function usedOf(usage, id) {
  const row = usage && usage[id];
  return row && Number.isFinite(row.used) ? row.used : 0;
}

function usageOf(item) {
  const used = item && Number.isFinite(item.used) ? item.used : 0;
  const limit = item && Number.isFinite(item.limit) && item.limit > 0 ? item.limit : 0;
  const remaining = item && Number.isFinite(item.remaining) ? item.remaining : Math.max(0, limit - used);
  const pct = limit ? Math.min(100, Math.round((used * 100) / limit)) : 0;
  const leftPct = limit ? Math.max(0, 100 - pct) : 100;
  return { used, limit, remaining, pct, leftPct };
}

// The order in which models take over as lead: a stronger tier first, then more quota left; a model
// whose quota is not reported comes after those with known quota in its tier. The catalog gives the tier
// (premium, default, local); Claude Code lists no tier, so a Claude model's tier comes from its family.
const LEAD_TIERS = { premium: 0, default: 1, local: 2 };
// Claude's families are known by name, whatever category the catalog gives them; other models by their category.
const CLAUDE_FAMILIES = [[/fable/i, 0, 0], [/opus/i, 0, 1], [/sonnet/i, 1, 2], [/haiku/i, 2, 3]];
const modelName = model => String(model?.label || model?.cli || model?.id || '');
// Small fast models are light whatever category the catalog gives them (Gemini Flash, GPT mini or Luna…).
const LIGHT_NAMES = /\b(?:flash|mini|lite|nano|luna)\b/i;
function leadTier(model) {
  const known = CLAUDE_FAMILIES.find(([pattern]) => pattern.test(modelName(model)));
  if (known) return known[1];
  if (model && LEAD_TIERS[model.kind] !== undefined && model.kind !== 'default') return LEAD_TIERS[model.kind];
  if (LIGHT_NAMES.test(modelName(model))) return 2;
  return 1;
}
// Verify checks the whole work and fixes it: a light model is given it only when no stronger one can.
// The class is the one saving mode uses, so a Team weight wins over the lineup rank.
const verifyClass = model => savingMode.modelClass(model, Number.isInteger(model?.leadTier) ? model.leadTier : leadTier(model));
const ableToVerify = list => { const strong = (list || []).filter(model => verifyClass(model) !== 'light'); return strong.length ? strong : list; };
// "claude-opus-4-6-thinking" is Opus 4.6: dashes between digits are a version, and a Claude family is
// known by its name whatever else the catalog writes around it.
const plainName = model => modelName(model).replace(/(\d)-(\d)/g, '$1.$2');
// "Grok 4.7 Business" and "Grok 4.6 Business" are one family; the newer version leads it.
function familyOf(model) {
  const claude = CLAUDE_FAMILIES.find(([pattern]) => pattern.test(modelName(model)));
  if (claude) return 'claude ' + claude[0].source;
  return plainName(model).toLowerCase().replace(/\d+(\.\d+)*/g, ' ').replace(/[\s-]+/g, ' ').trim();
}
const versionOf = model => (plainName(model).match(/\d+(?:\.\d+)*/) || ['0'])[0].split('.').map(Number);
function newer(a, b) {
  const x = versionOf(a), y = versionOf(b);
  for (let i = 0; i < Math.max(x.length, y.length); i++) if ((x[i] || 0) !== (y[i] || 0)) return (y[i] || 0) - (x[i] || 0);
  return 0;
}
const claudeOrder = model => CLAUDE_FAMILIES.find(([pattern]) => pattern.test(modelName(model)))?.[2] ?? 9;
// Best lead first, for the hand-over: stronger kind; within one family the newer version; then known
// quota before unknown, more quota first; at equal quota Fable before Opus.
function leadRanking(list, plans = []) {
  return [...(list || [])].map(model => ({ model, tier: leadTier(model), left: quotaLeft(model, plans), family: familyOf(model) }))
    .sort((a, b) => (a.tier - b.tier) || (a.family === b.family ? newer(a.model, b.model) : 0)
      || ((a.left === null) - (b.left === null)) || ((b.left ?? 0) - (a.left ?? 0)) || (claudeOrder(a.model) - claudeOrder(b.model)))
    .map(item => item.model);
}
// The lead menu: by quality only, whatever the quota today. Stronger kind; Fable, Opus, Sonnet, Haiku in
// that order; within a family the newer version; otherwise the catalog's order.
function leadQuality(list) {
  return [...(list || [])].map((model, index) => ({ model, index, tier: leadTier(model), family: familyOf(model) }))
    .sort((a, b) => (a.tier - b.tier) || (claudeOrder(a.model) - claudeOrder(b.model))
      || (a.family === b.family ? newer(a.model, b.model) : 0) || (a.index - b.index))
    .map(item => item.model);
}

function canOrchestrate(item) {
  return Boolean(item && item.roles?.orchestrator !== false && item.enabled && item.available !== false && item.providerEnabled !== false && item.capabilities?.canUseTools !== false && item.capabilities?.canInspectFilesystem !== false && (item.orchestratorEligible ?? (item.kind === 'premium' || item.kind === 'default')));
}

function jobKind(job) {
  const text = `${job && job.title ? job.title : ''} ${job && job.detail ? job.detail : ''}`.toLowerCase();
  if (/\b(hard|difficult|escalat\w*|premium|complex)\b/.test(text)) return 'hard';
  if (/\b(implement|code|fix|bug|test|build|write)\b/.test(text)) return 'build';
  return 'inspect';
}

// Normal, or no mode, keeps today's pool. Safe and Ultra safe drop the classes they forbid.
function allowedBySavingMode(mode, item) {
  if (!mode || savingMode.persisted(mode) === 'normal') return true;
  const tier = Number.isInteger(item?.leadTier) ? item.leadTier : leadTier(item);
  return savingMode.allows(mode, item, tier);
}

function pickWorker(models, options) {
  const opts = options && typeof options === 'object' ? options : {};
  const usage = opts.usage || {};
  const plans = Array.isArray(opts.plans) ? opts.plans : [];
  const kind = jobKind(opts.job);
  const skip = new Set(Array.isArray(opts.skip) ? opts.skip.filter(Boolean) : []);
  const pool = normalizeModels(models)
    .map((item, index) => ({ ...item, index }))
    .filter(item => item.enabled && item.available !== false && permitsAssignment(item, opts.job) && (assignmentRole(opts.job) === 'reviewer' ? true : opts.job?.kind === 'research' ? item.capabilities?.canResearch !== false : jobKind(opts.job) === 'build' ? item.capabilities?.canCode !== false : true) && item.providerEnabled !== false && !skip.has(item.id) && !usagePolicy(item, plans).blocked && (item.providerCatalog || usedOf(usage, item.id) + item.cost <= item.limit) && !planExhausted(plans, item.quotaPoolId || item.plan) && allowedBySavingMode(opts.savingMode, item));
  if (!pool.length) return null;
  // A model under its quota limit is never given work: with nobody above the limit, nobody is picked and the
  // step waits for quota (see explainNoWorker).
  const fit = typeof opts.low === 'function' ? pool.filter(item => !opts.low(item)) : pool;
  if (!fit.length) return null;
  const chosen = (assignmentRole(opts.job) === 'verifier' ? ableToVerify(fit) : fit)[0];
  chosen.why = `${kind} job · ${chosen.label} on ${chosen.plan}; user catalog order`;
  return chosen;
}

function sliceCount(job, facts, eligible) {
  const kind = jobKind(job);
  const dirty = facts && Array.isArray(facts.dirty) ? facts.dirty.length : 0;
  const pool = Number.isFinite(eligible) && eligible > 0 ? eligible : 1;
  if (pool <= 1) return 1;
  if (kind === 'hard') return Math.min(2, pool);
  if (kind === 'build') return Math.min(2, pool);
  if (dirty >= 4) return Math.min(2, pool);
  return 1;
}

function pickWorkers(models, options) {
  const opts = options && typeof options === 'object' ? options : {};
  const skip = new Set(Array.isArray(opts.skip) ? opts.skip.filter(Boolean) : []);
  const baseUsage = opts.usage || {};
  const eligible = normalizeModels(models).filter(item => (
    item.enabled && item.available !== false && permitsAssignment(item, opts.job) && (assignmentRole(opts.job) === 'reviewer' ? true : opts.job?.kind === 'research' ? item.capabilities?.canResearch !== false : jobKind(opts.job) === 'build' ? item.capabilities?.canCode !== false : true) && item.providerEnabled !== false && !skip.has(item.id) && !usagePolicy(item, opts.plans || []).blocked && (item.providerCatalog || usedOf(baseUsage, item.id) + item.cost <= item.limit) && !planExhausted(opts.plans, item.quotaPoolId || item.plan) && allowedBySavingMode(opts.savingMode, item)
  )).length;
  const building = assignmentRole(opts.job) === 'worker' && opts.job?.kind !== 'research';
  // The verifier also fixes code, so it needs the same coding capability as the builder.
  const verifyJob = building ? { ...opts.job, kind: 'verify', title: VERIFY_SLICE, detail: 'Run the tests and fix what fails.' } : null;
  // Approved building work always gets the independent verify slice when the team has a second model,
  // whatever language the goal is written in ("leggi task.md e fallo" ran with no verifier on 2026-11-08).
  const want = Math.max(1, Number(opts.count) || (building ? 2 : sliceCount(opts.job, opts.facts, eligible)));
  const workers = [];
  const usage = { ...baseUsage };
  let pool = Array.isArray(models) ? models.slice() : [];
  for (let i = 0; i < want; i++) {
    const verifying = building && i > 0;
    const provider = workers[0] && (workers[0].providerId || workers[0].provider);
    const ordered = verifying ? [...pool.filter(item => item && (item.providerId || item.provider) !== provider), ...pool.filter(item => item && (item.providerId || item.provider) === provider)] : pool;
    // Verify is part of every build: with no verifier above its limit now, the step is still planned on the
    // best one, and it waits for quota when its turn comes instead of leaving the work unchecked.
    const chosen = pickWorker(ordered, { ...opts, usage, ...(verifying ? { job: verifyJob } : {}) })
      || (verifying && typeof opts.low === 'function' ? pickWorker(ordered, { ...opts, usage, job: verifyJob, low: undefined }) : null);
    if (!chosen) break;
    workers.push(chosen);
    pool = pool.filter(item => item && item.id !== chosen.id);
    usage[chosen.id] = { used: usedOf(usage, chosen.id) + chosen.cost };
  }
  return workers;
}

function dispatchPlan(workers, job, facts) {
  const list = Array.isArray(workers) ? workers.filter(Boolean) : [];
  if (!list.length) return [];
  const dirty = facts && Array.isArray(facts.dirty) ? facts.dirty.length : 0;
  const slices = assignmentRole(job) === 'reviewer'
    ? ['Review the approved scope and report findings.', 'Review correctness and edge cases; report findings.', 'Review tests and verification evidence; report findings.']
    : list.length === 1
    ? ['Whole job']
    // Build, then an independent check by a second model. A separate inspection slice cost
    // minutes in the 2026-11-03 benchmark and its result was redone by the next slice.
    : [
      dirty ? 'Implement the whole job in the project folder, starting from the uncommitted changes, with automated tests. Run the tests before you finish.'
        : 'Implement the whole job in the project folder, with automated tests. Run the tests before you finish.',
      VERIFY_SLICE + ': read the requirements and run the tests, then go straight to what the tests do not cover (edge cases, error, recovery and concurrency paths), add tests for it and fix what fails. Do not rewrite code that works. If you find something you must not decide or fix yourself, write one line: "Needs your decision: <plain words a non-programmer understands> | suggestion: <what you recommend> | breaks: yes" only if the wrong choice could lose work or break the app, otherwise "breaks: no".'
    ];
  return list.map((worker, index) => ({
    modelId: worker.id,
    label: worker.label || worker.id,
    slice: slices[index] || `Parallel slice ${index + 1}`,
    why: worker.why || '',
    pid: null,
    logPath: null,
    resultPath: null,
    alive: false,
    activity: ''
  }));
}

function isDocName(name) {
  const value = String(name || '').replace(/\\/g, '/');
  const base = value.split('/').pop();
  if (/^docs\/.+\.md$/i.test(value)) return true;
  return /^(readme(\.md)?|agents\.md|claude\.md|skill\.md|contributing\.md)$/i.test(base);
}

function listDocs(folder) {
  const found = [];
  if (!folder || typeof folder !== 'string') return found;
  try {
    for (const name of fs.readdirSync(folder)) {
      if (name === '.' || name === '..') continue;
      if (isDocName(name)) found.push(name);
    }
    const docsDir = path.join(folder, 'docs');
    try {
      if (within(folder, fs.realpathSync(docsDir)) && fs.statSync(docsDir).isDirectory()) {
        for (const name of fs.readdirSync(docsDir)) {
          if (/\.md$/i.test(name)) found.push('docs/' + name);
        }
      }
    } catch (_) {}
  } catch (_) {}
  return found.slice(0, 12);
}

function collectDocs(facts) {
  if (facts && Array.isArray(facts.docs) && facts.docs.length) {
    return facts.docs.map(name => String(name).trim()).filter(Boolean).slice(0, 12);
  }
  const names = facts && Array.isArray(facts.names) ? facts.names : [];
  return names.filter(isDocName).slice(0, 12);
}

function parseGrillQuestions(text) {
  if (typeof text !== 'string' || !text.trim()) return [];
  const raw = text.trim();
  const jsonMatch = raw.match(/\[[\s\S]*\]/);
  if (jsonMatch) {
    try {
      const parsed = JSON.parse(jsonMatch[0]);
      if (Array.isArray(parsed)) {
        return parsed.map(item => {
          if (typeof item === 'string') return item.trim();
          if (item && typeof item === 'object') {
            const title = String(item.title || item.question || '').trim();
            const body = String(item.body || '').trim();
            const recommend = String(item.recommend || item.recommended || '').trim();
            const line = [title, body].filter(Boolean).join(': ');
            return recommend ? `${line} Recommended: ${recommend}` : line;
          }
          return '';
        }).filter(Boolean).slice(0, 8);
      }
    } catch (_) {}
  }
  const lines = raw.split(/\r?\n/).map(line => line.replace(/^\s*(?:\d+[.)]|[-*]|❓\s*\*\*Q\d+\*\*\s*[-—–]?)\s*/i, '').replace(/\*\*/g, '').trim()).filter(Boolean);
  return lines.filter(line => /recommended:/i.test(line) || /\?/.test(line)).slice(0, 8);
}

function grillPrompt(item, facts, docs) {
  const latest = item.revisions.at(-1);
  return [
    'You are interviewing the user about this Planwharf project before any planning.',
    'Ask only what blocks a good plan: the open decisions at the frontier, in one round. Word each question so yes accepts your recommended answer.',
    `Project: ${item.project.name}`,
    latest && latest.direction ? `Goal: ${latest.direction}` : '',
    item.project.folder ? `Folder: ${item.project.folder}` : '',
    facts && facts.lastCommit ? `Latest commit: ${facts.lastCommit}` : '',
    facts && Array.isArray(facts.names) && facts.names.length ? `Top files: ${facts.names.slice(0, 12).join(', ')}` : '',
    docs && docs.length ? `Docs: ${docs.join(', ')}` : '',
    'Return ONLY a JSON array of 3 to 6 strings.',
    'Each string is one frontier question about THIS project, with "Recommended: ..." in the same string.',
    'Do not ask for facts listed above. Do not implement.'
  ].filter(Boolean).join('\n\n');
}

function grillDone(item) {
  return (item && Array.isArray(item.revisions) ? item.revisions : []).some(revision => (
    revision
    && (revision.mode === 'grill' || revision.title === 'Grill me' || revision.title === 'Grill with the docs')
  ));
}

function clip(text, n) {
  const value = String(text || '').replace(/\s+/g, ' ').trim();
  if (value.length <= n) return value;
  return value.slice(0, n - 1) + '…';
}

function tailLog(file, maxChars) {
  if (typeof file !== 'string' || !file.trim()) return '';
  try {
    const raw = fs.readFileSync(file, 'utf8');
    return raw.slice(-Math.max(200, maxChars || 1600)).replace(/\r/g, '').trim();
  } catch (_) {
    return '';
  }
}

function lastActivity(tail) {
  if (/[{}]|"event"|"step_update"/.test(String(tail || ''))) return activityMessages(tail).at(-1) || '';
  const lines = String(tail || '').split('\n').map(line => line.trim()).filter(Boolean);
  if (!lines.length) return '';
  return clip(lines[lines.length - 1], 180);
}

const { interpretActivity, activityMessages } = require('./activity.cjs');

function pickAskedProject(snap, projectId, question) {
  const rows = snap && Array.isArray(snap.projects) ? snap.projects : [];
  if (!rows.length) return null;
  if (typeof projectId === 'string' && projectId.trim()) {
    return rows.find(row => row.id === projectId) || null;
  }
  const q = String(question || '').toLowerCase();
  const named = rows.find(row => q.includes(String(row.name || '').toLowerCase()) || q.includes(String(row.id || '').toLowerCase()));
  if (named) return named;
  return rows.length === 1 ? rows[0] : null;
}

function packState(snap, row) {
  const facts = row && row.facts ? row.facts : null;
  const checkpoint = row && row.checkpoint ? {
    reason: row.checkpoint.reason || null,
    at: row.checkpoint.at || null,
    path: row.checkpoint.path || null,
    jobTitle: row.checkpoint.jobTitle || null,
    plan: Array.isArray(row.checkpoint.plan) ? row.checkpoint.plan.slice(0, 12) : []
  } : null;
  return {
    orchestrator: (snap && snap.orchestratorLabel) || ORCH_NAME,
    orchestratorId: snap && snap.orchestratorId,
    executionHandoff: row && snap?.execution ? {
      megaTasks: snap.execution.megaTasks.filter(mega => mega.projectId === row.id),
      subTasks: snap.execution.subTasks.filter(sub => snap.execution.megaTasks.some(mega => mega.projectId === row.id && mega.id === sub.megaTaskId)),
      results: snap.execution.results.filter(result => snap.execution.megaTasks.some(mega => mega.projectId === row.id && mega.id === result.megaTaskId)),
      checkpoints: snap.execution.checkpoints.filter(cp => cp.projectId === row.id),
      repository: row.facts, notes: row.notes || []
    } : null,
    researches: snap && Array.isArray(snap.researches) ? snap.researches.filter(research => !row || research.projectId === row.id) : [],
    mode: snap && snap.mode,
    grill: {
      propose: snap && snap.grillPropose !== false,
      kind: snap && snap.grillKind ? snap.grillKind : (snap && snap.grillPropose === false ? 'off' : 'me')
    },
    focus: row ? {
      id: row.id,
      name: row.name,
      folder: linkedWorkspace(row.folder),
      github: row.github || null,
      repository: row.repository || null,
      status: row.status,
      label: row.label,
      goal: row.goal || '',
      state: row.stateArt || '',
      open: Array.isArray(row.open) ? row.open.slice(0, 12) : [],
      analysis: row.analysis || '',
      job: row.jobTitle || null,
      plan: Array.isArray(row.plan) ? row.plan.slice(0, 16) : [],
      checkpoint,
      orchestratorDoing: row.orchestratorDoing || '',
      waitingFor: row.waitingFor || '',
      next: row.next || '',
      files: facts && facts.fileCount,
      git: facts ? Boolean(facts.git) : null,
      lastCommit: facts && facts.lastCommit || '',
      dirty: facts && Array.isArray(facts.dirty) ? facts.dirty.slice(0, 12) : [],
      ...(row.savingMode && row.savingMode !== 'normal' ? { savingMode: row.savingMode } : {}),
      workers: (row.dispatch || []).map(part => ({
        id: part.modelId,
        name: part.label,
        slice: part.slice,
        pid: part.pid || null,
        alive: Boolean(part.alive),
        activity: part.activity || '',
        log: lastActivity(part.logPath ? tailLog(part.logPath) : '')
      })),
      monitoring: row.monitoring || null,
      lastLog: lastActivity(row.workerTail)
    } : null,
    others: (snap && Array.isArray(snap.projects) ? snap.projects : [])
      .filter(() => !row)
      .map(item => ({ id: item.id, name: item.name, folder: item.folder || null, github: item.github || null, repository: item.repository || null, status: item.status, job: item.jobTitle || null })),
    fleet: (snap && Array.isArray(snap.fleet) ? snap.fleet : []).map(item => ({
      id: item.id,
      label: item.label,
      role: item.role,
      plan: item.plan,
      exhausted: Boolean(item.exhausted),
      enabled: item.enabled,
      roles: item.roles,
      roleEligibility: item.roleEligibility,
      lead: Boolean(item.lead)
    })),
    plans: (snap && Array.isArray(snap.plans) ? snap.plans : []).map(item => ({
      id: item.id,
      label: item.label,
      readable: Boolean(item.readable),
      exhausted: Boolean(item.exhausted),
      pct: item.pct,
      leftPct: item.leftPct,
      windows: item.windows || []
    }))
  };
}

function briefRow(row, lead) {
  if (!row) return 'No project.';
  const who = lead || ORCH_NAME;
  const bits = [
    `Speaking as ${who}. ${row.name} is ${row.label}.`,
    row.orchestratorDoing || '',
    row.jobTitle ? `Job: ${row.jobTitle}.` : 'No running job.',
  ];
  const parts = Array.isArray(row.dispatch) ? row.dispatch : [];
  if (parts.length) {
    parts.forEach((part, index) => {
      bits.push(`Worker ${index + 1} ${part.label || part.modelId}: ${part.slice || 'slice'}. ${part.activity || (part.pid ? `Process ${part.pid}${part.alive ? ' alive' : ' stopped'}` : 'Not started.')}`);
    });
  } else {
    bits.push(row.workerLabel ? `Worker: ${row.workerLabel}.` : 'No worker assigned.');
  }
  if (row.monitoring) {
    bits.push(`I am monitoring processes, worker logs, and the project folder: ${row.monitoring.alive}/${row.monitoring.workers} alive, ${Number.isFinite(row.monitoring.folderFiles) ? row.monitoring.folderFiles + ' files' : 'file count unavailable'}.`);
  }
  if (row.waitingFor) bits.push(`Waiting for: ${row.waitingFor}.`);
  if (row.next) bits.push(`Next: ${row.next}`);
  const last = lastActivity(row.workerTail);
  if (last) bits.push(`Last worker output: ${last}`);
  return bits.map(item => String(item || '').trim()).filter(Boolean).join(' ');
}

function answerQuestion(question, snap, projectId) {
  const q = String(question || '').trim();
  if (!q) return { ok: false, reason: 'empty question', answer: '', projectId: null };
  const lead = (snap && snap.orchestratorLabel) || ORCH_NAME;
  const rows = snap && Array.isArray(snap.projects) ? snap.projects : [];
  const all = /\b(all projects|tutti|fleet|ogni progetto)\b/i.test(q);
  if (all && rows.length) {
    return { ok: true, answer: rows.map(row => briefRow(row, lead)).join('\n'), projectId: null };
  }
  const row = pickAskedProject(snap, projectId, q);

  if (!row) return { ok: true, answer: `${lead}: no projects in the notebook.`, projectId: null };
  const ql = q.toLowerCase();
  const workerHit = (row.dispatch || []).find(part => {
    const label = String(part.label || '').toLowerCase();
    const id = String(part.modelId || '').toLowerCase();
    return (label && ql.includes(label)) || (id && ql.includes(id));
  });
  if (workerHit) {
    return {
      ok: true,
      projectId: row.id,
      answer: `${lead} on ${row.name}: ${workerHit.label || workerHit.modelId} has slice "${workerHit.slice || 'whole job'}". ${workerHit.activity || 'No interpreted activity yet.'} Process ${workerHit.pid || 'none'} is ${workerHit.alive ? 'alive' : 'stopped'}.`
    };
  }
  if (/\b(split|spacchett|slice|why two|perch[eé]|quanti worker)\b/i.test(q)) {
    const parts = row.dispatch || [];
    return {
      ok: true,
      projectId: row.id,
      answer: parts.length > 1
        ? `${lead} split ${row.name} into ${parts.length} slices: ${parts.map(part => `${part.label} — ${part.slice}`).join('; ')}.`
        : `${lead} did not split ${row.name}. One worker on the whole job.`
    };
  }
  if (/\b(quota|remaining|residu|left|utilizzo|usage|percent)\b/i.test(q)) {
    const plans = snap && Array.isArray(snap.plans) ? snap.plans : [];
    const list = plans.length
      ? plans.map(item => {
        if (!item.readable) return `${item.label}: ${item.reason || 'not readable'}`;
        const windows = Array.isArray(item.windows) && item.windows.length
          ? item.windows.map(win => `${win.name} ${win.pct}% used (${win.leftPct}% left)`).join(', ')
          : `${item.pct}% used (${item.leftPct}% left)`;
        return item.exhausted ? `${item.label}: exhausted (${windows})` : `${item.label}: ${windows}`;
      })
      : (snap && Array.isArray(snap.models) ? snap.models : []).map(item => {
        const used = usageOf(item);
        return `${item.label}: ${used.pct}% used (${used.leftPct}% left)`;
      });
    return {
      ok: true,
      projectId: row.id,
      answer: list.length ? `${lead} usage: ${list.join('; ')}.` : `${lead}: no plans loaded.`
    };
  }
  if (/\b(monitor|vivo|alive|stall|watch|controll)\b/i.test(q)) {
    return {
      ok: true,
      projectId: row.id,
      answer: `${lead}: ${row.orchestratorDoing || 'not monitoring a run.'} ${row.monitoring ? `${row.monitoring.alive}/${row.monitoring.workers} processes alive, ${Number.isFinite(row.monitoring.folderFiles) ? row.monitoring.folderFiles + ' files' : 'file count unavailable'}.` : ''} Waiting for: ${row.waitingFor || 'nothing named'}.`
    };
  }
  if (/\b(next|prossimo|waiting|aspet)\b/i.test(q)) {
    return { ok: true, projectId: row.id, answer: `${lead} on ${row.name}: waiting for ${row.waitingFor || 'nothing'}. Next: ${row.next || 'nothing queued.'}` };
  }
  if (/\b(log|output|detto|said)\b/i.test(q)) {
    const last = lastActivity(row.workerTail);
    return { ok: true, projectId: row.id, answer: last ? `${lead} last worker output on ${row.name}: ${last}` : `${lead}: no worker log yet on ${row.name}.` };
  }
  return { ok: true, projectId: row.id, answer: briefRow(row, lead) };
}

function looksLikeQuestion(question) {
  const t = String(question || '').trim();
  if (/\?$/.test(t)) return true;
  return /^(how |what |why |who |where |when |which |quanto |quale |come sta|come mai|che (ne |sta |fa )|chi |perch|status\b|quota\b|how far)/i.test(t);
}

function looksLikeWork(question) {
  const t = String(question || '').trim();
  if (/^(do it|fallo|procedi|smista|go)$/i.test(t)) return true;
  return /\b(implement(?:a|are)?|smista|dispatch|assign(?:a)? |metti i worker|dai il lavoro|do the (?:job|task|work)|fai (?:il |la )(?:job|task|lavoro)|fallo(?: fare)?|lavora(?:ci)?(?: su)?|procedi|esegui|costruisci|continua(?:re)?|continue\b|go ahead|vai avanti|fix (?:the |this )|sistema )\b/i.test(t);
}
function freshTaskIntent(question) {
  return /^(?:please\s+|per favore\s+)?(?:(?:vorrei|voglio|puoi|can you)\s+(?:fare\s+|fai\s+|an?\s+)?)?(?:implement(?:a|are)?|build|fix|sistema|esegui|fai|audit|review|analizza|controlla|verifica)\b/i.test(String(question || '').trim());
}

function checkpointTalk(reason) {
  const why = reason || 'deadline';
  if (why === 'application update') {
    return { activity: 'Paused for an application update. Checkpoint saved.',
      note: 'Paused for an application update. Checkpoint saved. Press Resume after restart.',
      orch: 'Saved unfinished work before updating.',
      doing: (name, title) => `Paused ${name}: ${title}. Update checkpoint saved.` };
  }
  if (why === 'stop' || why === 'shutdown') {
    return {
      activity: 'Stopped. Checkpoint saved.',
      note: 'Stopped. Checkpoint saved. Press Resume to continue.',
      orch: 'Stopped. Checkpoint saved.',
      doing: (name, title) => `Stopped ${name} · ${title}. Checkpoint saved.`
    };
  }
  if (why === 'deadline') {
    return {
      activity: 'Deadline reached. Checkpoint saved.',
      note: 'Deadline reached. Checkpoint saved. Resume next session.',
      orch: 'Paused at deadline. Checkpoint saved.',
      doing: (name, title) => `Deadline reached on ${name} · ${title}. Checkpoint saved.`
    };
  }
  return {
    activity: 'Job ended without completing. Checkpoint saved.',
    note: `Job ended (${why}). Checkpoint saved. Press Resume to continue.`,
    orch: 'Job ended without completing. Checkpoint saved.',
    doing: (name, title) => `${name} · ${title} ended without completing (${why}). Checkpoint saved.`
  };
}

function parseOrder(question, snap, projectId) {
  const q = String(question || '').trim();
  if (!q) return null;
  const ql = q.toLowerCase();
  const row = pickAskedProject(snap, projectId, q);
  const commandText = ql.replace(/[.!]+$/, '').trim();
  const projectCommand = verbs => {
    const match = commandText.match(new RegExp(`^(?:${verbs})(?:\\s+(.+))?$`, 'i'));
    if (!match) return false;
    const target = (match[1] || '').replace(/^on\s+/, '');
    return !target || Boolean(row && [row.id, row.name].some(name => String(name || '').toLowerCase() === target));
  };
  const models = snap && Array.isArray(snap.models) ? snap.models : [];
  const named = models.find(item => {
    const label = String(item.label || '').toLowerCase();
    const id = String(item.id || '').toLowerCase();
    return (label.length > 2 && ql.includes(label)) || (id && ql.includes(id));
  });
  const off = /\b(off|disable|spegni|disattiva|turn off)\b/i.test(q);
  const on = /\b(on|enable|accendi|attiva|turn on)\b/i.test(q);
  if (named && off && !on) return { action: 'model', id: named.id, enabled: false, label: named.label };
  if (named && on && !off) return { action: 'model', id: named.id, enabled: true, label: named.label };
  if (named && /\b(orchestrator|as lead|use as|usa come)\b/i.test(ql)) {
    return { action: 'lead', id: named.id, label: named.label };
  }
  if (projectCommand('stop|ferma|kill|arresta')) {
    return { action: 'stop', projectId: row && row.id, name: row && row.name };
  }
  if (projectCommand('resume|riprendi')) {
    return { action: 'resume', projectId: row && row.id, name: row && row.name };
  }
  if (projectCommand('approve run|approva|approve')) {
    return { action: 'approve', projectId: row && row.id, name: row && row.name };
  }
  if (projectCommand('auto start|avvia|start')) {
    return { action: 'start', projectId: row && row.id, name: row && row.name };
  }
  const savingOrder = savingMode.order(q);
  if (savingOrder) return { ...savingOrder, projectId: row && row.id || projectId || null };
  const chosen = chatMode.order(q);
  if (!chosen) return null;
  return { ...chosen, projectId: row && row.id || projectId || null };
}

function researchIntent(question, history = []) {
  const q = String(question || '').trim();
  if (/^(research|investigate|cerca|ricerca|indaga)\b/i.test(q)) return true;
  if (/\b(fai|fa|manda|assegna|chiedi|vorrei|voglio|puoi|can you|please|have|ask|assign|delegate|send|avvia)\b[\s\S]*\b(research|researching|ricerca|ricerche|cercare|cerca|investiga|indaga|investigate)\b/i.test(q)) return true;
  return /^(fallo|procedi|vai|do it|go ahead|yes|s[iì])(?:[.!\s]|$)/i.test(q)
    && history.length > 0 && /\b(research|ricerca|ricerche|cercare|investigat\w*)\b/i.test(history[0].question + ' ' + history[0].answer);
}

function leadEnvelope(answer, actions) {
  if (actions !== undefined) return { answer, actions };
  const text = String(answer || '').trim();
  const raw = text.replace(/^```(?:json)?\s*/i, '').replace(/\s*```$/, '');
  if (!raw.startsWith('{')) return { answer: text, actions: [] };
  try {
    const parsed = JSON.parse(raw);
    if (!parsed || typeof parsed.answer !== 'string' || !Array.isArray(parsed.actions) || Object.keys(parsed).some(key => !['answer', 'actions'].includes(key))) {
      return { answer: text, actions: [], error: 'Invalid lead action envelope; no workers were dispatched.' };
    }
    return parsed;
  } catch (_) { return { answer: text, actions: [], error: 'Unreadable lead action envelope; no workers were dispatched.' }; }
}

function fleetOf(models, projects, leadId, plans) {
  const list = Array.isArray(models) ? models : [];
  const rows = Array.isArray(projects) ? projects : [];
  return list.map(item => {
    const assignments = [];
    rows.forEach(row => {
      const parts = Array.isArray(row.dispatch) ? row.dispatch : [];
      const hits = parts.filter(part => part && part.modelId === item.id);
      if (hits.length) {
        hits.forEach(part => {
          assignments.push({
            projectId: row.id,
            project: row.name,
            taskTitle: part.assignmentJobTitle || (part.historicalAssignment ? 'Historical assignment title not retained' : row.jobTitle) || '',
            attemptId: part.attemptId || null,
            historicalAssignment: Boolean(part.historicalAssignment),
            status: part.assignmentStatus || row.status,
            slice: part.slice || '',
            pid: part.pid || null,
            alive: Boolean(part.alive),
            activity: part.activity || (part.historicalAssignment ? 'Original activity is not retained for this historical assignment.' : row.workerActivity || '')
          });
        });
      } else if (row.modelId === item.id) {
        assignments.push({
          projectId: row.id,
          project: row.name,
          status: row.status,
          slice: '',
          pid: row.workerPid || null,
          alive: Boolean(row.workerAlive),
          activity: row.workerActivity || ''
        });
      }
    });
    const working = assignments.some(job => job.status === 'watching');
    const state = working ? 'working' : item.available === false ? 'unavailable' : item.providerEnabled === false ? 'provider-disabled' : !item.enabled ? 'restricted' : assignments.length ? 'assigned' : 'idle';
    const eligible = canOrchestrate(item);
    const lead = Boolean(leadId && item.id === leadId);
    const exhausted = planExhausted(plans, item.plan);
    return {
      id: item.id,
      label: item.label,
      plan: item.plan || '',
      providerId: item.providerId || item.provider,
      quotaPoolId: item.quotaPoolId || item.plan,
      orchestratorEligible: item.orchestratorEligible ?? (item.kind === 'premium' || item.kind === 'default'),
      workerEligible: item.workerEligible !== false,
      reviewerEligible: item.reviewerEligible !== false,
      supervisorEligible: roleEligibility(item).supervisor,
      roles: item.roles || withModelRoles(item).roles,
      roleEligibility: item.roleEligibility || roleEligibility(item),
      providerEnabled: item.providerEnabled !== false,
      kind: item.kind,
      enabled: Boolean(item.enabled),
      available: item.available !== false,
      unavailableReason: item.unavailableReason || null,
      catalogExcluded: item.catalogExcluded === true,
      neverUsable: item.neverUsable === true || item.catalogExcluded === true,
      availabilityVerified: item.availabilityVerified === true,
      availabilityCheckedAt: item.availabilityCheckedAt || null,
      availabilityWarning: item.availabilityWarning || null,
      accountType: item.accountType || 'unread',
      accountKey: item.accountKey || null,
      provider: item.provider || null,
      cli: item.cli || null,
      exhausted,
      role: lead ? 'Lead' : item.roles ? ROLE_IDS.filter(role => item.roles[role]).map(role => role[0].toUpperCase() + role.slice(1)).join(' / ') || 'No allowed roles' : (eligible ? 'Eligible' : 'Worker'),
      eligible,
      lead,
      state: exhausted && !working ? 'exhausted' : state,
      busy: working,
      assignments
    };
  });
}

function collectInterventions(projects) {
  const items = [];
  (projects || []).forEach(row => {
    (row.log || []).forEach(line => {
      const text = String((line && line.text) || '');
      if (/Switched from|No remaining worker|worker failed|stalled|\bstall\b|no verdict|Checkpoint saved/i.test(text)) {
        items.push({ at: line.at, projectId: row.id, project: row.name, text });
      }
    });
  });
  return items.sort((a, b) => String(b.at || '').localeCompare(String(a.at || ''))).slice(0, 12);
}

function analysisOf(row) {
  if (!row) return '';
  const bits = [];
  if (row.orchestratorDoing) bits.push(row.orchestratorDoing);
  if (row.workerActivity && row.workerActivity !== row.orchestratorDoing) bits.push(row.workerActivity);
  if (/Hit an error/i.test(row.workerActivity || '')) {
    bits.push('This worker looks inefficient or unhealthy. I will switch if it stalls or dies.');
  }
  if (Array.isArray(row.tried) && row.tried.length) bits.push(`Already tried: ${row.tried.join(', ')}.`);
  if (row.waitingFor) bits.push(`Waiting for: ${row.waitingFor}.`);
  return bits.join(' ');
}

function resultStatus(file) {
  if (!file) return 'MISSING';
  try {
    const raw = fs.readFileSync(file, 'utf8');
    if (/(^|\n)\s*STATUS:\s*COMPLETE\b/i.test(raw)) return 'COMPLETE';
    if (/(^|\n)\s*STATUS:\s*FAILED\b/i.test(raw)) return 'FAILED';
    if (/(^|\n)\s*STATUS:\s*BLOCKED\b/i.test(raw)) return 'BLOCKED';
    if (/(^|\n)\s*STATUS:\s*WATCHING\b/i.test(raw)) return 'WATCHING';
    return 'OTHER';
  } catch (_) {
    return 'MISSING';
  }
}

function logStat(file) {
  if (!file) return '0|0';
  try {
    const st = fs.statSync(file);
    return `${st.size}|${Math.floor(st.mtimeMs)}`;
  } catch (_) {
    return '0|0';
  }
}

function progressKey(facts, logPath, dispatch) {
  const fileCount = facts && Number.isFinite(facts.fileCount) ? facts.fileCount : 0;
  const names = facts && Array.isArray(facts.names) ? facts.names.join(',') : '';
  const dirty = facts && Array.isArray(facts.dirty) ? facts.dirty.length : 0;
  const logs = Array.isArray(dispatch) && dispatch.length
    ? dispatch.map(part => logStat(part && part.logPath)).join(';')
    : logStat(logPath);
  return `${fileCount}|${names}|${dirty}|${logs}`;
}

function runGit(folder, args) {
  try {
    const { spawnSync } = require('node:child_process');
    const result = spawnSync('git', ['--no-optional-locks', '-C', folder, ...args], {
      encoding: 'utf8',
      env: gitEnvironment(),
      timeout: 4000,
      windowsHide: true,
      maxBuffer: 65536
    });
    if (result.error || result.status !== 0) return '';
    const output = String(result.stdout || '');
    return args[0] === 'status' ? output.replace(/\r?\n$/, '') : output.trim();
  } catch (_) {
    return '';
  }
}

function defaultInspect(folder) {
  if (!folder || typeof folder !== 'string') return { error: 'no folder' };
  try {
    const st = fs.statSync(folder);
    if (!st.isDirectory()) return { error: 'not a directory', folder };
    const names = fs.readdirSync(folder).filter(name => name !== '.' && name !== '..');
    const gitDir = path.join(folder, '.git');
    const git = Boolean(safeGitWorkspace(folder)) && linkedWorkspace(runGit(folder, ['rev-parse', '--show-toplevel'])) === folder;
    let head = '';
    if (git) {
      try { head = fs.readFileSync(path.join(gitDir, 'HEAD'), 'utf8').trim(); } catch (_) {}
    }
    const branch = git ? (runGit(folder, ['rev-parse', '--abbrev-ref', 'HEAD']) || '') : '';
    const lastCommit = git ? runGit(folder, ['log', '-1', '--format=%h %s']) : '';
    const lastSubject = git ? runGit(folder, ['log', '-1', '--format=%s']) : '';
    const recent = git ? runGit(folder, ['log', '-5', '--oneline']).split(/\r?\n/).filter(Boolean).slice(0, 5) : [];
    const dirty = git ? runGit(folder, ['status', '--ignore-submodules=all', '--porcelain', '--no-renames']).split(/\r?\n/).filter(Boolean).slice(0, 20) : [];
    const diffStat = git ? runGit(folder, ['diff', '--ignore-submodules=all', '--submodule=short', '--no-ext-diff', '--no-textconv', '--no-renames', '--stat', 'HEAD']) : '';
    const docs = listDocs(folder);
    return {
      folder,
      fileCount: names.length,
      names: names.slice(0, 24),
      docs,
      git,
      head,
      branch,
      lastCommit,
      commitId: git ? runGit(folder, ['rev-parse', '--verify', 'HEAD']) || null : null,
      lastSubject,
      recent,
      dirty,
      diffStat: clip(diffStat, 400)
    };
  } catch (_) {
    return { error: 'folder not found', folder };
  }
}

function jobFromFacts(revision, facts) {
  const goal = revision && typeof revision.direction === 'string' ? revision.direction.trim() : '';
  const subject = (facts && facts.lastSubject) || 'latest repo changes';
  // The work is named after the goal agreed with the user; only without a goal does it continue from the repo.
  const title = clip(goal, 120) || clip(`Continue: ${subject}`, 120) || 'Continue from the repo';
  const dirty = facts && Array.isArray(facts.dirty) ? facts.dirty.slice(0, 12) : [];
  const recent = facts && Array.isArray(facts.recent) ? facts.recent.slice(0, 5) : [];
  const detail = [
    goal ? `Goal: ${clip(goal, 4000)}` : '',
    facts && facts.lastCommit ? `Latest commit: ${facts.lastCommit}` : (facts && facts.git ? 'Git present.' : 'No git history.'),
    recent.length ? `Recent:\n${recent.join('\n')}` : '',
    dirty.length ? `Uncommitted:\n${dirty.join('\n')}` : 'Working tree clean.',
    goal ? 'Work toward the goal. Read only what that needs.' : 'Read the repo, take the latest changes, and proceed with the notebook plan.'
  ].filter(Boolean).join('\n\n');
  return { title, detail };
}

function planLines(item, facts, shown, active, extras) {
  const extra = extras && typeof extras === 'object' ? extras : {};
  const latest = item.revisions.at(-1);
  const goal = latest && latest.direction ? clip(latest.direction, 180) : '';
  const lines = [`Stay inside ${item.project.folder}.`];
  if (goal) lines.push(`Notebook goal: ${goal}`);
  if (facts && facts.git) {
    lines.push(`Latest git: ${facts.lastCommit || facts.head || 'present'}${facts.branch ? ` on ${facts.branch}` : ''}.`);
    if (facts.dirty && facts.dirty.length) lines.push(`Uncommitted: ${facts.dirty.length} path(s). Read those changes.`);
    else lines.push('Working tree clean. Proceed from the latest commit.');
  } else {
    lines.push(`Read-only inspect (${facts && facts.fileCount ? facts.fileCount : 0} top-level names).`);
  }
  lines.push('Proceed with the plan from those changes.');
  const dispatch = Array.isArray(extra.dispatch) ? extra.dispatch : [];
  if (dispatch.length > 1) {
    lines.push(`Split into ${dispatch.length} slices for parallel workers.`);
    dispatch.forEach((part, index) => {
      lines.push(`Slice ${index + 1}: ${part.label || part.modelId} — ${part.slice}.`);
    });
  } else {
    lines.push(`${active ? 'Assigned' : 'Pick'} ${shown.label || shown.id}${shown.why ? ` (${shown.why})` : ''}.`);
  }
  const job = extra.job || (item.tasks || []).find(task => task.status === 'running');
  if (job && job.timing === 'deadline' && job.deadlineAt) {
    lines.push(`Finish by ${job.deadlineAt}. At that time the orchestrator delivers the output or writes a checkpoint.`);
  } else {
    lines.push('Timing is at the worker’s discretion.');
  }
  if (extra.checkpoint && extra.checkpoint.path) {
    lines.push(`Resume from checkpoint ${extra.checkpoint.path}.`);
  }
  lines.push('Watch the worker process, the result file (STATUS: COMPLETE), and the project folder.');
  return lines;
}

function emptyEntry() {
  return {
    status: 'idle',
    doing: '',
    plan: [],
    facts: null,
    jobId: null,
    jobTitle: null,
    attemptId: null,
    modelId: null,
    approved: false,
    waitingFor: '',
    next: '',
    workerLabel: null,
    resultPath: null,
    watchingSince: null,
    holdApproval: false,
    grillSkipped: false,
    docs: [],
    log: [],
    pendingAutoStart: null,
    checkpoint: null,
    dispatch: [],
    resumeRequested: false,
    deadlineHonored: false,
    workerPid: null,
    workerLog: null,
    workerAlive: false,
    tried: [],
    progressAt: null,
    progressKey: null,
    workerTail: '',
    workerActivity: ''
  };
}

function jobFingerprint(job) {
  return crypto.createHash('sha256').update(JSON.stringify([job.id, job.title, job.detail, job.revision_id || null, ...(job.goldModel ? [job.goldModel] : [])])).digest('hex');
}
function checkpointMatches(checkpoint, job) {
  if (!checkpoint || !job) return false;
  if (checkpoint.jobId && checkpoint.jobId !== job.id) return false;
  if (checkpoint.jobFingerprint) return checkpoint.jobFingerprint === jobFingerprint(job);
  if (checkpoint.jobTitle && checkpoint.jobTitle !== job.title) return false;
  if (typeof checkpoint.detail === 'string' && checkpoint.detail !== job.detail) return false;
  return true;
}

// A refusal for quota, said as a person would: what happened and when the model is tried again, in local
// time, instead of the program's raw error (AGY_ERROR: {"short_error":...}).
function refusalSentence(refused, today = new Date()) {
  const raw = String(refused?.reason || '');
  const short = /"short_error"\s*:\s*"([^"]+)"/.exec(raw)?.[1] || raw.replace(/^[A-Z_]+_ERROR:\s*/, '');
  const detail = short.replace(/\s+/g, ' ').trim().slice(0, 100);
  const until = new Date(refused?.until || '');
  const pad = value => String(value).padStart(2, '0');
  const when = Number.isNaN(until.getTime()) ? '' : until.toDateString() === today.toDateString()
    ? ` Tried again at ${pad(until.getHours())}:${pad(until.getMinutes())}.` : ` Tried again on ${until.getFullYear()}-${pad(until.getMonth() + 1)}-${pad(until.getDate())} at ${pad(until.getHours())}:${pad(until.getMinutes())}.`;
  return `Quota used up${detail ? ` (${detail})` : ''}.${when}`;
}
// A step's summary as the chat shows it: at most 600 characters, but the lines that ask the owner to
// decide ("Needs your decision: …") are always kept whole, even past the cut.
// A decision belongs to the work that raised it: it is asked under that work only, and never under a
// later proposal, or after its work was dropped.
function openDecisionsOf(projectId, row, execution) {
  const megaTaskId = row?.megaTaskId;
  if (!megaTaskId) return [];
  const mega = (execution.megaTasks || []).find(item => item.id === megaTaskId);
  if (mega?.status === 'CANCELLED') return [];
  return (execution.decisions || []).filter(decision => decision.projectId === projectId && decision.megaTaskId === megaTaskId && !decision.answer);
}
function clipSummary(value) {
  const full = String(value || '');
  if (full.length <= 600) return full;
  const decisions = full.split(/\r?\n/).filter(line => /needs your decision:/i.test(line)).map(line => line.trim());
  const body = full.slice(0, 600).replace(/\s*\S*$/, '').replace(/\n[^\n]*needs your deci[^\n]*$/i, '') + '…';
  return [body, ...decisions.filter(line => !body.includes(line))].join('\n');
}
function createOrchestrator(options) {
  const opts = options && typeof options === 'object' ? { ...options } : {};
  if (typeof opts.readPlan !== 'function') throw new Error('orchestrator requires readPlan');
  if (!opts.attempts) throw new Error('orchestrator requires attempts');
  const attempts = opts.attempts;
  const sentinel = opts.sentinel || null;
  const catalog = loadCatalog(opts.providers ? { schema: 3, providers: opts.providers } : opts.models || []);
  const models = opts.providers ? opts.models || catalog.models : Array.isArray(opts.models) ? opts.models : catalog.models;
  const providerDefinitions = opts.providers || catalog.providers;
  const sessionId = opts.sessionId || crypto.randomUUID();
  const inspectFolder = typeof opts.inspectFolder === 'function' ? opts.inspectFolder : defaultInspect;
  const inspect = folder => { const canonical = linkedWorkspace(folder); return canonical ? { ...inspectFolder(canonical), folder: canonical } : { error: 'Relink a real local project folder before inspection.' }; };
  const repositoryPending = new Map();
  const inspectRepositorySource = typeof opts.readRepository === 'function' ? opts.readRepository : createRepositoryInspector();
  const readRepository = (project, options) => inspectRepositorySource({ ...project, folder: linkedWorkspace(project.folder) }, options);
  const now = typeof opts.now === 'function' ? opts.now : () => new Date().toISOString();
  const dir = typeof opts.dir === 'string' && opts.dir.trim() ? opts.dir : null;
  const stateFile = dir ? path.join(dir, 'orchestrator.json') : null;
  const ledger = dir ? createInvocationLedger(dir) : null;
  const supervisor = require('./supervisor.cjs').createSupervisor({ dir, now, review: reviewSnapshot });
  const autonomyActive = projectId => { const settings = store.autonomy?.[projectId]; return Boolean(settings?.enabled && settings.sessionId === sessionId && store.mode === 'auto'); };
  const askProvider = opts.askModel, launchWorker = opts.spawnWorker, abortProvider = opts.abortAsk;
  // Lead calls in flight, one per key (same keys as the runner): each project's chat and autonomy run apart.
  const activeLeadInvocations = new Map();
  const askKeyOf = info => typeof info?.askKey === 'string' && info.askKey ? info.askKey : 'chat:' + (info?.projectId || '');
  if (typeof abortProvider === 'function' && ledger) opts.abortAsk = key => {
    for (const [name, id] of activeLeadInvocations) if (!key || name === key) { ledger.finish(id, 'BLOCKED'); activeLeadInvocations.delete(name); }
    return abortProvider(key);
  };
  if (typeof askProvider === 'function' && ledger) opts.askModel = async info => {
    const id = ledger.start({ role: 'orchestrator', projectId: info.projectId, megaTaskId: info.state?.executionHandoff?.megaTask?.id,
      provider: info.model.providerId || info.model.provider, model: info.model.cli, modelId: info.model.id, accountKey: info.model.accountKey, accountType: info.model.accountType, reason: info.allowActions === false ? 'clarification' : 'user reasoning request' });
    const key = askKeyOf(info);
    activeLeadInvocations.set(key, id);
    try {
      const result = await options.askModel(info);
      ledger.finish(id, result?.failure ? 'FAILED' : 'COMPLETE', result?.processExit, result?.tokens);
      return result;
    } catch (error) { ledger.finish(id, 'FAILED'); throw error; }
    finally { if (activeLeadInvocations.get(key) === id) activeLeadInvocations.delete(key); }
  };
  // Resolve a complete model override, otherwise the project's default.
  const toolFlags = chosen => Object.fromEntries(TOOL_NAMES.map(name => [name, chosen?.[name] === true]));
  const plainTools = value => value && typeof value === 'object' && !Array.isArray(value) ? value : null;
  const toolSettings = value => ({ default: toolFlags(plainTools(value?.default) || value),
    models: Object.fromEntries(Object.entries(plainTools(value?.models) || {}).filter(([, tools]) => plainTools(tools)).map(([id, tools]) => [id, toolFlags(tools)])) });
  const toolsFor = (projectId, modelId) => {
    const settings = toolSettings(store.projectTools?.[projectId]);
    return Object.hasOwn(settings.models, modelId) ? settings.models[modelId] : settings.default;
  };
  if (typeof opts.askModel === 'function') { const withLedger = opts.askModel; opts.askModel = info => withLedger(info?.model ? { ...info, model: { ...info.model, tools: toolsFor(info.projectId, info.model.id) } } : info); }
  if (typeof launchWorker === 'function') opts.spawnWorker = info => {
    info = { ...info, ...requireWorkerWorkspace(info) };
    info = { ...info, worker: { ...info.worker, tools: toolsFor(info.projectId, info.worker.id) } };
    // Workers never push, with or without autonomy: the owner pushes with the Push button.
    info = { ...info, env: { ...info.env, ...autonomy.pushGuardEnvironment() } };
    if (!ledger) return launchWorker(info);
    const id = ledger.start({ role: 'worker', projectId: info.projectId, megaTaskId: info.megaTaskId, subTaskId: info.subTaskId, attemptId: info.attemptId,
      provider: info.worker.providerId || info.worker.provider, model: info.worker.cli, modelId: info.worker.id, accountKey: info.worker.accountKey, accountType: info.worker.accountType, reason: info.job?.kind === 'research' ? 'approved research' : 'approved work' });
    try { const receipt = options.spawnWorker(info); ledger.update(id, { pid: receipt?.pid, exitPath: info.exitPath, resultPath: info.resultPath }); if (!receipt?.pid) ledger.finish(id, 'FAILED'); return receipt; }
    catch (error) { ledger.finish(id, 'FAILED'); throw error; }
  };

  let store = { autonomy: {}, chatModes: {}, savingModes: {}, modelWeights: {}, mode: 'manual', grillPropose: false, grillKind: 'off', usage: {}, enabled: {}, providerEnabled: {}, catalogVisibility: {}, modelPolicies: {}, providerPolicies: {}, projects: {}, asks: [], orchestratorId: null, pullRequestFixes: [] };
  // Chat replies in flight, one per project: asking in one project never cancels another.
  let thinkingByKey = {};
  const askTokens = new Map();
  let askEpoch = 0;
  const newAskToken = key => { const n = (askTokens.get(key) || 0) + 1; askTokens.set(key, n); return { key, n, epoch: askEpoch }; };
  const askCurrent = token => token.epoch === askEpoch && askTokens.get(token.key) === token.n;
  // The reply in flight for a project; with no project, the selected project's or else the newest one.
  const liveThinking = projectId => thinkingByKey[projectId || store.selectedProjectId || '']
    || (projectId ? null : Object.values(thinkingByKey).sort((a, b) => String(b.startedAt).localeCompare(String(a.startedAt)))[0])
    || null;
  let plansLive = emptyPlans();
  let plansAt = 0;
  let plansInflight = null;
  const loadPlans = typeof opts.fetchPlans === 'function' ? opts.fetchPlans : null;
  const plansTtl = Number.isFinite(opts.plansTtl) && opts.plansTtl >= 0 ? opts.plansTtl : 45000;
  if (stateFile) {
    try {
      const parsed = JSON.parse(fs.readFileSync(stateFile, 'utf8'));
      if (parsed && typeof parsed === 'object') {
        store = {
          autonomy: parsed.autonomy && typeof parsed.autonomy === 'object' ? parsed.autonomy : {},
          autoSwitch: parsed.autoSwitch && typeof parsed.autoSwitch === 'object' ? parsed.autoSwitch : undefined,
          quotaLimits: parsed.quotaLimits && typeof parsed.quotaLimits === 'object' ? parsed.quotaLimits : {},
          creditsNeeded: parsed.creditsNeeded && typeof parsed.creditsNeeded === 'object' ? parsed.creditsNeeded : {},
          poolLimits: parsed.poolLimits && typeof parsed.poolLimits === 'object' ? parsed.poolLimits : {},
          notLead: Array.isArray(parsed.notLead) ? parsed.notLead.filter(item => typeof item === 'string') : [],
          chatModes: parsed.chatModes && typeof parsed.chatModes === 'object' && !Array.isArray(parsed.chatModes) ? parsed.chatModes : {},
          savingModes: parsed.savingModes && typeof parsed.savingModes === 'object' && !Array.isArray(parsed.savingModes) ? parsed.savingModes : {},
          modelWeights: parsed.modelWeights && typeof parsed.modelWeights === 'object' && !Array.isArray(parsed.modelWeights) ? parsed.modelWeights : {},
          mode: parsed.mode === 'auto' ? 'auto' : 'manual',
          // The clarification interview was removed: it stays off whatever an older state file says.
          grillPropose: false,
          grillKind: 'off',
          usage: parsed.usage && typeof parsed.usage === 'object' ? parsed.usage : {},
          enabled: parsed.enabled && typeof parsed.enabled === 'object' ? parsed.enabled : {},
          providerEnabled: parsed.providerEnabled || {},
          catalogVisibility: parsed.catalogVisibility || {},
          modelPolicies: parsed.modelPolicies || {},
          providerPolicies: parsed.providerPolicies || {},
          modelRoles: parsed.modelRoles || {},
          accountModelRoles: parsed.accountModelRoles || {},
          projectTeams: parsed.projectTeams && typeof parsed.projectTeams === 'object' && !Array.isArray(parsed.projectTeams)
            ? Object.fromEntries(Object.entries(parsed.projectTeams).filter(([, team]) => team && typeof team === 'object' && team.roles && typeof team.roles === 'object')
              .map(([id, team]) => [id, { orchestratorId: typeof team.orchestratorId === 'string' ? team.orchestratorId : null, roles: team.roles, ...(Array.isArray(team.notLead) ? { notLead: team.notLead.filter(item => typeof item === 'string') } : {}) }]))
            : {},
          accountBindings: parsed.accountBindings || {},
          lastAccountKeys: parsed.lastAccountKeys || {},
          projects: parsed.projects && typeof parsed.projects === 'object'
            ? Object.fromEntries(Object.entries(parsed.projects).map(([id, row]) => [
              id,
              row && typeof row === 'object' ? { ...emptyEntry(), ...row } : emptyEntry()
            ]))
            : {},
          asks: Array.isArray(parsed.asks) ? parsed.asks : [],
          researches: Array.isArray(parsed.researches) ? parsed.researches : [],
          workerHistory: Array.isArray(parsed.workerHistory) ? parsed.workerHistory : [],
          archivedProjects: parsed.archivedProjects && typeof parsed.archivedProjects === 'object' ? parsed.archivedProjects : {},
          projectArchive: Array.isArray(parsed.projectArchive) ? parsed.projectArchive : [],
          projectTools: parsed.projectTools && typeof parsed.projectTools === 'object' && !Array.isArray(parsed.projectTools) ? parsed.projectTools : {},
          execution: parsed.execution,
          pullRequestFixes: Array.isArray(parsed.pullRequestFixes) ? parsed.pullRequestFixes.filter(item => item && typeof item.projectId === 'string' && Number.isInteger(item.number)) : [],
          briefingBaselines: parsed.briefingBaselines || {},
          selectedProjectId: parsed.selectedProjectId || null,
          sessions: Array.isArray(parsed.sessions) ? parsed.sessions : [],
          goldModelId: typeof parsed.goldModelId === 'string' ? parsed.goldModelId : null,
          orchestratorId: typeof parsed.orchestratorId === 'string' && parsed.orchestratorId.trim() ? parsed.orchestratorId : null
        };
      }
    } catch (_) {}
  }
  store.projectTools = Object.fromEntries(Object.entries(store.projectTools || {}).map(([id, tools]) => [id, toolSettings(tools)]));
  store.providerPolicies ||= {};
  store.modelPolicies ||= {};
  store.modelRoles ||= {};
  // Each project may have its own team (lead and roles). Without one it uses the shared team.
  store.projectTeams ||= {};
  const teamScope = new AsyncLocalStorage();
  const teamFor = (projectId = teamScope.getStore()) => projectId && Object.hasOwn(store.projectTeams, projectId) ? store.projectTeams[projectId] : null;
  const inTeam = (projectId, fn) => typeof projectId === 'string' && projectId ? teamScope.run(projectId, fn) : fn();
  const teamKey = (scope, id) => (scope || '-') + '|' + id;
  const leadId = () => { const team = teamFor(); return team ? team.orchestratorId || null : store.orchestratorId || null; };
  // Which models may lead: every one the owner has not switched off with the Lead button in Team. The menu
  // and every hand-over (quota, refusal, a lead that does not answer) choose only among them.
  const notLead = () => { const team = teamFor(); const list = team ? team.notLead : store.notLead; return Array.isArray(list) ? list : []; };
  const leadAllowed = id => !notLead().includes(id);
  function savingModeOf(projectId) {
    return savingMode.persisted(projectId ? store.savingModes?.[projectId] : null);
  }
  function projectOfSub(sub) {
    return teamScope.getStore()
      || (store.execution?.megaTasks || []).find(mega => mega && mega.id === sub?.megaTaskId)?.projectId
      || null;
  }
  // The mode a step started with. A new step takes the mode saved now; a running step keeps its own.
  function stepSavingMode(projectId, sub, stamp) {
    const id = projectId || projectOfSub(sub);
    const current = savingModeOf(id);
    if (!id || !sub?.id) return current;
    const row = entry(id);
    const saved = savingMode.normalize(row.stepModes?.[sub.id]);
    if (saved) return saved;
    if (!stamp) return current;
    row.stepModes = { ...(row.stepModes || {}), [sub.id]: current };
    persist();
    return current;
  }
  function noteOnce(projectId, key, text) {
    if (!projectId || !text) return false;
    const row = entry(projectId);
    row.savingNotes = row.savingNotes && typeof row.savingNotes === 'object' ? row.savingNotes : {};
    if (row.savingNotes[key]) return false;
    row.savingNotes[key] = true;
    note(projectId, text);
    return true;
  }
  function pickSaving(projectId, job) {
    const sub = job && job.id && job.megaTaskId ? job : null;
    return sub ? stepSavingMode(projectId, sub, false) : savingModeOf(projectId || teamScope.getStore());
  }
  function ensureTeam(projectId) {
    if (!teamFor(projectId)) {
      // A new project team starts as a copy of the shared team.
      const list = teamScope.exit(() => roster());
      store.projectTeams[projectId] = { orchestratorId: store.orchestratorId || null, roles: Object.fromEntries(list.map(item => [teamKey(item.accountScope, item.id), { ...item.roles }])), notLead: [...(store.notLead || [])] };
    }
    return store.projectTeams[projectId];
  }
  store.accountModelRoles ||= {};
  store.accountBindings ||= {};
  store.lastAccountKeys ||= {};
  store.briefingBaselines ||= {};
  if (!Array.isArray(store.asks)) store.asks = [];
  if (!Array.isArray(store.researches)) store.researches = [];
  if (!Array.isArray(store.workerHistory)) store.workerHistory = [];
  if (!Array.isArray(store.sessions)) store.sessions = [];
  const knownSessions = new Map(store.sessions.map(session => [session.id, session]));
  const historicalSessions = [...store.asks, ...store.researches, ...Object.values(store.projects).flatMap(row => row.dispatch || []), ...store.workerHistory.flatMap(row => row.dispatch || [])];
  for (const record of historicalSessions) if (record.sessionId && !knownSessions.has(record.sessionId)) knownSessions.set(record.sessionId, { id: record.sessionId, startedAt: record.startedAt || record.at || null });
  store.sessions = [...knownSessions.values()];
  store.sessions.push({ id: sessionId, startedAt: now() });
  let startupProjects = null;
  function rememberStartup(plan) {
    if (!startupProjects) startupProjects = new Map(notebookProjects(plan).map(item => [item.project.id, new Set((item.tasks || []).filter(task => task.status === 'running').map(task => task.id))]));
  }

  function persist() {
    if (!stateFile) return;
    fs.mkdirSync(path.dirname(stateFile), { recursive: true });
    const temporary = stateFile + '.' + crypto.randomUUID() + '.tmp';
    fs.writeFileSync(temporary, JSON.stringify(store) + '\n', { encoding: 'utf8', flag: 'wx' });
    renameWithRetry(temporary, stateFile);
  }
  // A background fix of one pull request at a time, and the record kept after it finishes.
  const prFixes = new Map();
  store.pullRequestFixes ||= [];

  const bridge = createExecutionBridge({ store, attempts, dir, rowFor: (id, megaTaskId) => store.researches.find(record => record.megaTaskId === megaTaskId) || entry(id), inspect, spawnWorker: opts.spawnWorker,
    isProcessAlive: opts.isProcessAlive, killWorker: opts.killWorker, models: roster,
    isAutoDecide: (projId, item) => decisionsInboxModule.isAutoDecide(projId, store, item?.project),
    leadLabel: projId => projectLeadLabel(projId, leadModel()),
    explainNoWorker: (worker, sub) => explainNoWorker(worker, sub),
    freezeSavingMode: (projectId, sub) => stepSavingMode(projectId, sub, true),
    resolveWorker: (worker, sub) => {
      const mode = stepSavingMode(projectOfSub(sub), sub, false);
      const inMode = candidate => allowedBySavingMode(mode, candidate);
      const job = mode === 'normal' ? sub : { ...sub, savingMode: mode };
      // Ultra safe verifies with a light model. Say so once, including when a later slice starts after the mode changed.
      const finish = model => {
        if (model && mode === 'ultra-safe' && assignmentRole(sub) === 'verifier') noteOnce(projectOfSub(sub), 'verify-light:' + mode, savingMode.verifyLightNote(mode));
        return model;
      };
      // A Gold step never switches. If the mode leaves that model out, it does not start.
      if (sub?.goldModel && assignmentRole(sub) === 'worker') return worker && inMode(worker) ? worker : null;
      if (sub?.type === 'RESEARCH') return worker && inMode(worker) ? worker : null;
      const resolved = worker && inMode(worker) ? resolveUsageFallback(worker, roster(), plansLive, candidate => inMode(candidate) && permitsAssignment(candidate, job) && candidate.providerEnabled !== false && (sub?.type === 'AUDIT' || candidate.capabilities?.canCode !== false) && (candidate.providerCatalog || candidate.remaining >= candidate.cost)) : null;
      if (resolved && inMode(resolved)) {
        // Starting a step on a model already under the switch threshold: take one above it, or wait for quota.
        const settings = autoSwitch();
        if (!settings.enabled || !lowQuota(resolved, plansLive, limitFor)) return finish(resolved);
        const better = quotaSwitches({ running: [{ subTaskId: sub?.id, modelId: resolved.id }], models: roster(), plans: plansLive, thresholdPercent: limitFor,
          eligible: candidate => inMode(candidate) && permitsAssignment(candidate, job) && (sub?.type === 'AUDIT' || candidate.capabilities?.canCode !== false) && !usagePolicy(candidate, plansLive).blocked,
          allowed: inMode })[0];
        // Nobody above the limit: the step does not start, and explainNoWorker says it waits for quota.
        return better ? finish(roster().find(model => model.id === better.toModelId) || null) : null;
      }
      // Quota not read yet: wait for it rather than switch model on a guess.
      if (worker && inMode(worker) && usagePolicy(worker, plansLive).state === 'unread') return null;
      // The assigned model is disabled, outside the saving mode, or ran out of quota with no fallback set.
      const picked = pickWorker(roster(), { job, usage: store.usage, skip: worker ? [worker.id] : [sub?.assignedModelId], plans: plansLive, low: isLow, savingMode: mode });
      return finish(picked ? roster().find(model => model.id === picked.id) || null : null);
    },
    workerEligible: (worker, sub) => {
      const mode = stepSavingMode(projectOfSub(sub), sub, false);
      const job = mode === 'normal' ? sub : { ...sub, savingMode: mode };
      return allowedBySavingMode(mode, worker) && permitsAssignment(worker, job) && (assignmentRole(sub) === 'reviewer' ? true : sub?.type === 'RESEARCH' ? worker.capabilities?.canResearch !== false : worker.capabilities?.canCode !== false) && worker.providerEnabled !== false && !usagePolicy(worker, plansLive).blocked && !planExhausted(plansLive, worker.quotaPoolId || worker.plan) && (worker.providerCatalog || worker.remaining >= worker.cost);
    },
    onRefusal: (modelId, reason) => {
      const model = roster().find(item => item.id === modelId);
      noteCredits(modelId, reason);
      const noted = require('./plan-status.cjs').notePlanRefusal(plansLive, model, reason);
      if (noted.status) {
        plansLive = noted.plans;
        refusals.recordRefusal(store, modelId, `Plan ${noted.status}.`, now());
      } else refusals.recordRefusal(store, modelId, reason, now());
      persist();
    },
    replacement: (sub, exclude) => {
      const mode = stepSavingMode(projectOfSub(sub), sub, false);
      const job = mode === 'normal' ? sub : { ...sub, savingMode: mode };
      // Verify checks the work best with other eyes: a company that did not build comes first, then the other
      // models, and a model that built a step of the same work only when nobody else is available. Another
      // company is a preference, never a rule.
      let list = roster(), skip = [...(exclude || [])];
      if (assignmentRole(sub) === 'verifier' && sub?.megaTaskId) {
        const built = (store.execution.subTasks || []).filter(other => other && other.megaTaskId === sub.megaTaskId && other.id !== sub.id && assignmentRole(other) !== 'verifier')
          .flatMap(other => [other.assignedModelId, other.fallbackFrom]).filter(Boolean);
        const companies = new Set(built.map(id => { const model = list.find(item => item.id === id); return model && (model.companyId || model.providerId || model.provider); }).filter(Boolean));
        const companyOf = model => model.companyId || model.providerId || model.provider;
        const rank = model => built.includes(model.id) ? 2 : companies.has(companyOf(model)) ? 1 : 0;
        list = [...list].sort((a, b) => rank(a) - rank(b));
      }
      return pickWorker(list, { job, usage: store.usage, skip, plans: plansLive, low: isLow, savingMode: mode });
    },
    now, persist, sessionId, leadId: () => leadModel()?.id || null });

  function entry(id) {
    if (!store.projects[id]) store.projects[id] = emptyEntry();
    return store.projects[id];
  }

  // Tools checkboxes for one project. Only the known names are kept; anything else is refused.
  async function setProjectTools(projectId, tools, modelId) {
    if (typeof projectId !== 'string' || !projectId || ['__proto__', 'constructor', 'prototype'].includes(projectId)) return { ok: false, reason: 'Project not found.' };
    if (!notebookProjects(await opts.readPlan()).some(item => item.project.id === projectId)) return { ok: false, reason: 'Project not found.' };
    if (modelId !== undefined && (typeof modelId !== 'string' || !modelId || !roster().some(model => model.id === modelId))) return { ok: false, reason: 'Model not found.' };
    // null removes an override; omitted modelId still edits the project default.
    if (!(modelId !== undefined && tools === null) && (!tools || typeof tools !== 'object' || Array.isArray(tools) || Object.entries(tools).some(([name, value]) => !TOOL_NAMES.includes(name) || typeof value !== 'boolean'))) return { ok: false, reason: 'Invalid tools.' };
    store.projectTools ||= {};
    const settings = toolSettings(store.projectTools[projectId]);
    if (modelId === undefined) settings.default = { ...settings.default, ...tools };
    else if (tools === null) delete settings.models[modelId];
    else Object.defineProperty(settings.models, modelId, { value: { ...toolsFor(projectId, modelId), ...tools }, enumerable: true, configurable: true, writable: true });
    store.projectTools[projectId] = settings;
    note(projectId, 'Tools' + (modelId ? ' for ' + modelId : '') + ': ' + (TOOL_NAMES.filter(name => toolsFor(projectId, modelId)[name]).join(', ') || 'none') + '.');
    persist();
    return { ok: true, tools: toolsFor(projectId, modelId), snapshot: await tick() };
  }

  // Start over and Remove leave nothing of a project live, and lose nothing: its chat, lead state,
  // autonomy, research and run history move to store.projectArchive with the time and the reason.
  // A project made later with the same name therefore starts clean. Running work must be stopped first.
  async function archiveProject(projectId, reason, { keepTeam = false, notebook = null } = {}) {
    if (typeof projectId !== 'string' || !projectId) return { ok: false, reason: 'Project not found.' };
    const row = snapshot(await opts.readPlan(), projectId).projects.find(item => item.id === projectId);
    if (row && ((row.dispatch || []).some(part => part?.alive) || store.researches.some(record => record.projectId === projectId && record.status === 'watching'))) return { ok: false, reason: 'Stop the work on this project first.' };
    const mine = item => item && item.projectId === projectId;
    const ex = store.execution || {};
    const list = key => Array.isArray(ex[key]) ? ex[key] : [];
    const megaIds = new Set(list('megaTasks').filter(mine).map(mega => mega.id));
    const ofMega = item => item && megaIds.has(item.megaTaskId);
    const record = { projectId, reason, at: now(), notebook,
      state: { project: store.projects[projectId] || null, autonomy: store.autonomy[projectId] || null, team: store.projectTeams?.[projectId] || null, tools: store.projectTools?.[projectId] || null,
        briefingBaseline: store.briefingBaselines?.[projectId] || null, asks: store.asks.filter(mine), researches: store.researches.filter(mine),
        workerHistory: store.workerHistory.filter(item => item.id === projectId),
        execution: { megaTasks: list('megaTasks').filter(mine), subTasks: list('subTasks').filter(ofMega), results: list('results').filter(ofMega), checkpoints: list('checkpoints').filter(mine), timeline: list('timeline').filter(mine) } } };
    store.projectArchive = [...(store.projectArchive || []), record];
    delete store.projects[projectId]; delete store.autonomy[projectId]; if (store.briefingBaselines) delete store.briefingBaselines[projectId];
    if (!keepTeam && store.projectTeams) delete store.projectTeams[projectId];
    if (!keepTeam && store.projectTools) delete store.projectTools[projectId];
    store.asks = store.asks.filter(item => !mine(item)); store.researches = store.researches.filter(item => !mine(item));
    store.workerHistory = store.workerHistory.filter(item => item.id !== projectId);
    for (const [key, keep] of [['megaTasks', item => !mine(item)], ['subTasks', item => !ofMega(item)], ['results', item => !ofMega(item)], ['checkpoints', item => !mine(item)], ['timeline', item => !mine(item)]]) if (Array.isArray(ex[key])) ex[key] = ex[key].filter(keep);
    delete thinkingByKey[projectId];
    persist();
    return { ok: true, archived: { at: record.at, reason, asks: record.state.asks.length, megaTasks: record.state.execution.megaTasks.length } };
  }

  // A note is also written to the project's timeline, so the owner sees it in Progress: why the lead
  // did not split the work, why the crew stopped, which error it met.
  function note(id, text) {
    const row = entry(id);
    const line = { at: now(), text };
    row.log = [line, ...(Array.isArray(row.log) ? row.log : [])].slice(0, 12);
    try { if (id && store.execution && Array.isArray(store.execution.timeline)) bridge.event(id, 'NOTE', String(text).slice(0, 2000), {}); } catch { /* the note stays in the log */ }
  }

  // The goal the user approved, plus the crew steps, written before anyone starts.
  function planSteps(subs) {
    const models = roster();
    return (subs || []).filter(Boolean).map(sub => ({
      role: sub.type === 'AUDIT' ? 'Review' : sub.type === 'RESEARCH' ? 'Research' : /^Verify the work independently/.test(String(sub.title || sub.slice || '')) ? 'Verify' : 'Build',
      model: models.find(model => model.id === (sub.assignedModelId || sub.modelId))?.label || sub.label || sub.assignedModelId || sub.modelId || 'unassigned',
      title: sub.title || sub.slice || ''
    }));
  }
  function openWorkPlan(projectId, item, steps) {
    const folder = linkedWorkspace(item?.project?.folder);
    if (!folder) return { ok: true };
    const goal = String(item.revisions?.at(-1)?.direction || '').trim();
    let prepared;
    try { prepared = planFile.prepare(folder, { goal, steps: steps || [], keepWorkPlan: opts.keepWorkPlan?.() === true }); }
    catch (error) { return { ok: false, reason: error.message }; }
    if (!prepared.ok) {
      note(projectId, prepared.reason);
      try { bridge.event(projectId, 'AUTONOMY', prepared.reason); } catch { /* the reason is returned to the chat */ }
      return prepared;
    }
    if (safeGitWorkspace(folder)) {
      try { worktrees.git(folder, ['worktree', 'prune']); }
      catch (error) { return { ok: false, reason: `Git worktree cleanup failed: ${error.message}` }; }
      try { worktrees.sweepOrphans({ dir, liveMegaIds: (store.execution.megaTasks || []).map(mega => mega.id) }); }
      catch (error) { return { ok: false, reason: `Git worktree cleanup failed: ${error.message}` }; }
    }
    if (prepared.chat) {
      note(projectId, prepared.chat);
      try { bridge.event(projectId, 'AUTONOMY', prepared.chat); } catch { /* the note stays on the project */ }
    }
    return prepared;
  }
  function attachWorkPlan(folder, state) {
    const text = folder ? planFile.read(folder) : '';
    if (!text) return state || {};
    return Object.assign({}, state, { workPlanPath: '.planwharf/plan.md', workPlan: text.slice(0, 12000) });
  }

  function resultPathFor(attemptId) {
    if (!dir) return '';
    return path.join(dir, 'results', `${attemptId}.txt`);
  }

  function writeWatchFile(file, body) {
    if (!file) return;
    fs.mkdirSync(path.dirname(file), { recursive: true });
    fs.writeFileSync(file, body, 'utf8');
  }

  function collectPids(row) {
    const pids = Array.isArray(row.dispatch)
      ? row.dispatch.filter(part => part && !part.stoppedByUser).map(part => part.pid).filter(pid => Number.isInteger(pid))
      : [];
    const stoppedPid = (row.dispatch || []).some(part => part && part.stoppedByUser && part.pid === row.workerPid);
    if (row.workerPid && !stoppedPid && !pids.includes(row.workerPid)) pids.push(row.workerPid);
    return pids;
  }

  function killDispatch(row) {
    collectPids(row).forEach(pid => {
      if (typeof opts.killWorker === 'function') {
        try { opts.killWorker(pid); } catch (_) {}
      } else {
        try { process.kill(pid); } catch (_) {}
      }
    });
    if (Array.isArray(row.dispatch)) {
      row.dispatch.forEach(part => {
        if (!part) return;
        part.pid = null;
        part.alive = false;
      });
    }
    row.workerPid = null;
    row.workerAlive = false;
  }

  function checkpointFile(id) {
    return dir ? path.join(dir, 'checkpoints', `${id}.json`) : null;
  }

  function readCheckpointFile(id) {
    const file = checkpointFile(id);
    if (!file) return null;
    try {
      const parsed = JSON.parse(fs.readFileSync(file, 'utf8'));
      if (!parsed || typeof parsed !== 'object') return null;
      return { ...parsed, path: file, projectId: parsed.projectId || id };
    } catch (_) {
      return null;
    }
  }

  function paintCheckpoint(row, name, title) {
    const talk = checkpointTalk(row.checkpoint && row.checkpoint.reason);
    const jobTitle = title || (row.checkpoint && row.checkpoint.jobTitle) || row.jobTitle || 'job';
    row.status = 'checkpointed';
    row.doing = talk.doing(name || 'project', jobTitle);
    row.waitingFor = 'Resume from checkpoint';
    row.next = 'Press Resume to continue from the checkpoint.';
    row.orchestratorDoing = talk.orch;
    row.workerAlive = false;
    row.workerActivity = talk.activity;
    row.workerLabel = null;
    row.watchingSince = null;
    return row.checkpoint;
  }

  function hydrateCheckpoints() {
    if (!dir) return;
    const folder = path.join(dir, 'checkpoints');
    let names = [];
    try { names = fs.readdirSync(folder); } catch (_) { names = []; }
    const ids = new Set(Object.keys(store.projects || {}));
    names.forEach(name => {
      if (name.endsWith('.json')) ids.add(name.slice(0, -5));
    });
    let restored = false;
    ids.forEach(id => {
      const row = entry(id);
      const disk = readCheckpointFile(id);
      if (!row.checkpoint && disk) {
        row.checkpoint = disk;
        restored = true;
      } else if (row.checkpoint && disk && !row.checkpoint.path) {
        row.checkpoint.path = disk.path;
        restored = true;
      }
      if (row.checkpoint && !row.resumeRequested && row.status !== 'watching' && row.status !== 'complete' && row.status !== 'needs_approval') {
        paintCheckpoint(row, id, row.checkpoint.jobTitle);
        restored = true;
      }
    });
    if (restored) persist();
  }

  hydrateCheckpoints();

  function liveAttempt(id, job) {
    return attempts.getActiveAttempt({ projectId: id, taskId: job && job.id })
      || attempts.getActiveAttempt({ projectId: id });
  }

  function holdSavedCheckpoint(item, job) {
    const id = item.project.id;
    const row = entry(id);
    if (!row.checkpoint) {
      const disk = readCheckpointFile(id);
      if (disk && checkpointMatches(disk, job)) row.checkpoint = disk;
    }
    if (row.checkpoint && !checkpointMatches(row.checkpoint, job)) row.checkpoint = null;
    if (!row.checkpoint || row.resumeRequested) return false;
    if (liveAttempt(id, job)) return false;
    paintCheckpoint(row, item.project.name, (job && job.title) || row.checkpoint.jobTitle);
    return true;
  }

  function writeCheckpoint(id, item, job, facts, reason) {
    const row = entry(id);
    const why = reason || 'deadline';
    killDispatch(row);
    const payload = {
      at: now(),
      projectId: id,
      jobId: job && job.id,
      jobFingerprint: job ? jobFingerprint(job) : null,
      jobTitle: job && job.title,
      detail: job && job.detail,
      facts: facts || row.facts,
      plan: clone(row.plan || []),
      dispatch: clone(row.dispatch || []),
      reason: why,
      deadlineAt: job && job.deadlineAt || null
    };
    const file = checkpointFile(id);
    if (file) {
      fs.mkdirSync(path.dirname(file), { recursive: true });
      const temporary = file + '.' + crypto.randomUUID() + '.tmp';
      const fd = fs.openSync(temporary, 'wx');
      try { fs.writeFileSync(fd, JSON.stringify(payload, null, 2) + '\n', 'utf8'); fs.fsyncSync(fd); } finally { fs.closeSync(fd); }
      renameWithRetry(temporary, file);
    }
    row.checkpoint = { ...payload, path: file };
    const live = attempts.getActiveAttempt({ projectId: id, taskId: job && job.id })
      || attempts.getActiveAttempt({ projectId: id });
    if (live && typeof attempts.closeAttempt === 'function') {
      attempts.closeAttempt({ attemptId: live.id, reason: why });
    }
    row.attemptId = null;
    row.modelId = null;
    row.approved = false;
    row.resumeRequested = false;
    row.watchingSince = null;
    const talk = checkpointTalk(why);
    row.workerActivity = talk.activity;
    note(id, talk.note);
    return row.checkpoint;
  }

  function applyCheckpoint(id, item, job, facts, reason) {
    const row = entry(id);
    writeCheckpoint(id, item, job, facts, reason);
    return paintCheckpoint(row, item.project.name, (job && job.title) || 'job');
  }

  function markProgress(row, facts) {
    const key = progressKey(facts, row.workerLog, row.dispatch);
    const at = now();
    if (row.progressKey !== key) {
      row.progressKey = key;
      row.progressAt = at;
    } else if (!row.progressAt) {
      row.progressAt = at;
    }
    return key;
  }

  function refreshActivity(row, facts) {
    const parts = Array.isArray(row.dispatch) ? row.dispatch : [];
    parts.forEach(part => {
      if (!part) return;
      if (part.stoppedByUser) { part.alive = false; part.activity = 'Stopped by you. Resume the project to continue this slice.'; return; }
      part.alive = Boolean(part.pid) && typeof opts.isProcessAlive === 'function'
        ? Boolean(opts.isProcessAlive(part.pid))
        : Boolean(part.pid && row.workerAlive);
      const tail = tailLog(part.logPath);
      part.activity = interpretActivity(tail, facts, part.alive);
    });
    row.workerLog = (parts[0] && parts[0].logPath) || row.workerLog;
    row.workerPid = (parts[0] && parts[0].pid) || row.workerPid;
    row.workerAlive = parts.length
      ? parts.some(part => part.alive)
      : (Boolean(row.workerPid) && typeof opts.isProcessAlive === 'function'
        ? Boolean(opts.isProcessAlive(row.workerPid))
        : Boolean(row.workerPid));
    const tails = parts.map(part => tailLog(part.logPath)).filter(Boolean);
    row.workerTail = tails.join('\n---\n') || tailLog(row.workerLog);
    row.workerActivity = parts.map(part => part.activity).filter(Boolean).join(' · ')
      || interpretActivity(row.workerTail, facts, row.workerAlive);
    const files = facts && Number.isFinite(facts.fileCount) ? facts.fileCount : 0;
    row.monitoring = {
      workers: parts.length || (row.workerPid ? 1 : 0),
      alive: parts.filter(part => part.alive).length || (row.workerAlive ? 1 : 0),
      logMoving: Boolean(row.progressAt && row.progressKey && !String(row.progressKey).endsWith('|0|0')),
      folderFiles: files,
      lastProgress: row.progressAt || null
    };
    row.orchestratorDoing = orchestratorDoing(row);
    return row.workerActivity;
  }

  function launchAssigned(item, job, facts, chosen) {
    const id = item.project.id;
    const row = entry(id);
    const assigned = row.dispatch?.length ? row.dispatch.map(part => roster().find(model => model.id === part.modelId)) : [chosen];
    if (assigned.some((model, index) => !model?.enabled || model.available === false || !permitsAssignment(model, isVerifySlice(row.dispatch?.[index]?.slice) ? { kind: 'verify' } : job))) {
      row.status = 'blocked_no_worker'; row.next = 'Review the assigned models: their enabled roles do not permit this work.';
      return false;
    }
    const claimed = attempts.claim({
      taskId: job.id,
      projectId: id,
      modelId: chosen.id,
      candidates: roster()
    });
    if (!claimed || !claimed.ok) {
      row.status = 'blocked_no_worker';
      row.doing = `Could not assign a worker: ${claimed && claimed.reason ? claimed.reason : 'claim failed'}.`;
      row.waitingFor = 'A successful claim';
      row.next = claimed && claimed.reason ? claimed.reason : 'Claim failed.';
      row.workerLabel = null;
      return false;
    }
    row.attemptId = claimed.attempt.id;
    row.modelId = claimed.attempt.modelId;
    if (!Array.isArray(row.dispatch) || !row.dispatch.length) {
      row.dispatch = dispatchPlan([chosen], job, facts);
    }
    row.workerLabel = row.dispatch.map(part => part.label).join(' + ');
    const file = resultPathFor(claimed.attempt.id);
    row.resultPath = file || null;
    if (file) {
      attempts.attachResult({ attemptId: claimed.attempt.id, resultPath: file });
      const names = (facts.names || []).join(', ');
      writeWatchFile(file, [
        `PROJECT: ${item.project.name}`,
        `JOB: ${job.title}`,
        `WORKER: ${row.workerLabel}`,
        row.dispatch.length > 1 ? `SLICES:\n${row.dispatch.map((part, index) => `${index + 1}. ${part.label} — ${part.slice}`).join('\n')}` : '',
        job.timing === 'deadline' && job.deadlineAt ? `DEADLINE: ${job.deadlineAt}` : 'TIMING: discretion',
        row.checkpoint && row.checkpoint.path ? `CHECKPOINT: ${row.checkpoint.path}` : '',
        `FOLDER: ${item.project.folder}`,
        `GIT: ${facts.git ? facts.lastCommit || facts.head || 'yes' : 'no'}`,
        facts.branch ? `BRANCH: ${facts.branch}` : '',
        facts.dirty && facts.dirty.length ? `DIRTY: ${facts.dirty.length}` : 'DIRTY: 0',
        `FILES: ${facts.fileCount}`,
        names ? `TOP: ${names}` : '',
        'STATUS: WATCHING',
        ''
      ].filter(Boolean).join('\n'));
    }
    row.dispatch.forEach((part, index) => {
      const model = roster().find(itemModel => itemModel.id === part.modelId);
      if (model) {
        if (!store.usage[model.id]) store.usage[model.id] = { used: 0 };
        if (index > 0 || model.id !== chosen.id) store.usage[model.id].used += model.cost;
        else if (index === 0) store.usage[model.id].used += model.cost;
      }
      part.resultPath = index === 0 ? file : (dir ? path.join(dir, 'results', `${claimed.attempt.id}-s${index + 1}.txt`) : null);
      part.logPath = dir ? path.join(dir, 'logs', `${claimed.attempt.id}-s${index + 1}.log`) : null;
      if (index === 0 && dir) part.logPath = path.join(dir, 'logs', `${claimed.attempt.id}.log`);
      if (part.resultPath && index > 0) {
        writeWatchFile(part.resultPath, [
          `PROJECT: ${item.project.name}`,
          `JOB: ${job.title}`,
          `SLICE: ${part.slice}`,
          `WORKER: ${part.label}`,
          'STATUS: WATCHING',
          ''
        ].join('\n'));
      }
    });
    note(id, `Assigned ${row.workerLabel} to ${job.title} (${row.dispatch.length} slice${row.dispatch.length === 1 ? '' : 's'}). Watching for COMPLETE.`);
    row.watchingSince = now();
    row.progressAt = now();
    row.workerTail = '';
    row.workerActivity = 'Assigned. Waiting for the first worker output.';
    if (typeof opts.spawnWorker === 'function') {
      try {
        for (let index = 0; index < row.dispatch.length; index++) {
          const part = row.dispatch[index];
          const launched = opts.spawnWorker({
            projectId: item.project.id,
            linkedFolder: item.project.folder,
            folder: item.project.folder,
            resultPath: part.resultPath,
            job: {
              kind: job.kind || '',
              title: job.title,
              detail: [
                job.detail,
                `Slice: ${part.slice}`,
                row.checkpoint && row.checkpoint.path
                  ? `Resume from checkpoint ${row.checkpoint.path} (${row.checkpoint.reason || 'saved'} at ${row.checkpoint.at || 'unknown'}).${Array.isArray(row.checkpoint.plan) && row.checkpoint.plan.length ? `\n${row.checkpoint.plan.join('\n')}` : ''}`
                  : ''
              ].filter(Boolean).join('\n\n')
            },
            worker: roster().find(model => model.id === part.modelId) || { id: part.modelId, label: part.label },
            attemptId: `${claimed.attempt.id}-s${index + 1}`,
            logPath: part.logPath,
            slice: part.slice
          });
          if (!launched || !Number.isInteger(launched.pid) || launched.pid <= 0) throw new Error('worker did not start');
          part.pid = launched.pid;
          part.sessionId = sessionId;
          part.startedAt = now();
          part.logPath = launched.logPath || part.logPath;
          part.alive = true;
          note(id, `Started ${part.label} process ${launched.pid} on slice: ${part.slice}`);
        }
        row.workerPid = row.dispatch[0].pid;
        row.workerLog = row.dispatch[0].logPath;
      } catch (error) {
        row.workerPid = null;
        row.workerLog = null;
        if (file) {
          const raw = fs.existsSync(file) ? fs.readFileSync(file, 'utf8') : '';
          writeWatchFile(file, (raw.replace(/(^|\n)\s*STATUS:\s*\S+/i, '$1STATUS: FAILED') || `STATUS: FAILED\n`) + `REASON: ${error.message || 'worker did not start'}\n`);
        }
        note(id, `Worker failed to start: ${error.message || 'worker did not start'}.`);
        return false;
      }
    }
    row.progressKey = progressKey(facts, row.workerLog, row.dispatch);
    return true;
  }

  function failover(item, job, facts, reason) {
    const id = item.project.id;
    const row = entry(id);
    const fromId = row.modelId;
    const fromLabel = row.workerLabel || fromId || 'worker';
    killDispatch(row);
    const live = attempts.getActiveAttempt({ projectId: id, taskId: job.id })
      || attempts.getActiveAttempt({ projectId: id });
    if (live && typeof attempts.closeAttempt === 'function') {
      attempts.closeAttempt({ attemptId: live.id, reason: reason || 'stalled' });
    }
    const usedIds = [fromId, ...((row.dispatch || []).map(part => part && part.modelId))].filter(Boolean);
    row.tried = Array.from(new Set([...(row.tried || []), ...usedIds]));
    row.workerPid = null;
    row.workerAlive = false;
    row.attemptId = null;
    const next = pickWorker(roster(), { job, usage: store.usage, facts, skip: row.tried, plans: plansLive, low: isLow, savingMode: savingModeOf(id) });
    if (!next) {
      note(id, `Stopped. No remaining worker after ${reason || 'stall'}.`);
      applyCheckpoint(id, item, job, facts, reason || 'failed');
      return false;
    }
    const replacements = pickWorkers(roster(), { job, usage: store.usage, facts, skip: row.tried, plans: plansLive, low: isLow, savingMode: savingModeOf(id) });
    const nextCrew = replacements.length ? replacements : [next];
    row.dispatch = dispatchPlan(nextCrew, job, facts);
    row.plan = planLines(item, facts, nextCrew[0] || next, false, { dispatch: row.dispatch, job, checkpoint: row.checkpoint });
    const lead = nextCrew[0] || next;
    const ok = launchAssigned(item, job, facts, lead);
    if (ok) note(id, `Switched from ${fromLabel} to ${lead.label || lead.id}: ${reason || 'stall'}.`);
    return ok;
  }

  // A lead whose quota reaches the switch threshold, or runs out, hands over for real to the next lead in
  // the ranking, and the chat says so: a crew is never left without a lead. With no better candidate the
  // lead keeps working rather than stop.
  // Any model able to lead counts, not only one with the lead role (in a team only the chosen lead has it);
  // a model on the bench (no role at all) is left out, as the user chose.
  function leadUsable(model) {
    return Boolean(model) && leadAllowed(model.id) && roleEligibility(model).orchestrator !== false && canOrchestrate({ ...model, roles: { ...model.roles, orchestrator: true } })
      && !usagePolicy(model, plansLive).blocked && !planExhausted(plansLive, model.quotaPoolId || model.plan)
      && !refusals.activeRefusal(store, model.id, Date.parse(now()));
  }
  function switchLead(from, to, why) {
    // The new lead gets the lead role in this team, as choosing it in Team would do.
    const team = teamFor(), roles = { ...to.roles, orchestrator: true };
    if (team) { team.roles[teamKey(to.accountScope, to.id)] = roles; team.orchestratorId = to.id; }
    else { store.modelRoles[to.id] = roles; if (to.accountScope && store.accountModelRoles[to.accountScope]) store.accountModelRoles[to.accountScope][to.id] = { ...roles }; store.orchestratorId = to.id; }
    // The chat of every project led by this lead says so: this project, or all those on the shared team.
    const scoped = teamScope.getStore();
    const projects = team || scoped ? [scoped].filter(Boolean) : Object.keys(store.projects || {}).filter(id => !Object.hasOwn(store.projectTeams, id));
    const text = `Planwharf switched the lead: ${from.label || from.id} → ${to.label || to.id}. Why: ${why}`;
    for (const projectId of projects) { note(projectId, text); try { bridge.event(projectId, 'LEAD_SWITCHED', text); } catch { /* the note keeps it */ } }
    persist();
  }
  // Leads above their quota limit first; one under its limit only when nobody else can lead.
  function roomyLeads(list) {
    const roomy = list.filter(model => !isLow(model));
    return roomy.length ? roomy : list;
  }
  function projectLeadLabel(projectId, shared) {
    const own = Object.hasOwn(store.projectTeams || {}, projectId) ? store.projectTeams[projectId]?.orchestratorId : null;
    const model = own ? roster().find(item => item.id === own) : shared;
    return model ? (model.label || model.id) : ORCH_NAME;
  }
  function lowestClassLead(list) {
    const usable = (list || []).filter(leadUsable);
    if (!usable.length) return null;
    // Class follows the Team weight. The lineup rank only picks the best model inside that class.
    const rankOf = model => ({ flagship: 0, mid: 1, light: 2 })[savingMode.modelClass(model, Number.isInteger(model.leadTier) ? model.leadTier : leadTier(model))] ?? 1;
    const worst = Math.max(...usable.map(rankOf));
    return leadRanking(usable.filter(model => rankOf(model) === worst), plansLive)[0] || null;
  }
  // Safe and Ultra safe hand the lead to the best model they allow. With none left, the best of the
  // lowest class that can still answer stays, and the chat says so once.
  function constrainLead(picked) {
    const projectId = teamScope.getStore();
    const mode = savingModeOf(projectId);
    if (mode === 'normal' || !picked) return picked;
    const list = roster();
    // A model with Orchestrator turned off in Team is not a lead the mode can hand the chat to.
    const mayLead = model => canOrchestrate(model) && leadUsable(model);
    const allowed = list.filter(model => model.id !== picked.id && mayLead(model) && allowedBySavingMode(mode, model));
    if (allowedBySavingMode(mode, picked) && canOrchestrate(picked)) {
      if (!isLow(picked)) return picked;
      const better = leadRanking(roomyLeads(allowed), plansLive)[0];
      if (!better) return picked;
      switchLead(picked, better, `${picked.label || picked.id} is under its limit, and ${savingMode.label(mode)} keeps the other classes out.`);
      return better;
    }
    const next = leadRanking(roomyLeads(allowed), plansLive)[0];
    if (next) {
      switchLead(picked, next, `${picked.label || picked.id} is outside ${savingMode.label(mode)}.`);
      return next;
    }
    // Nobody the mode allows can lead. Keep the best of the lowest class that can still answer.
    const fallback = lowestClassLead(list.filter(model => canOrchestrate(model) || model.id === picked.id)) || picked;
    if (fallback.id !== picked.id) switchLead(picked, fallback, savingMode.leadFallbackNote(mode, fallback));
    const fresh = noteOnce(projectId, 'lead-fallback:' + mode, savingMode.leadFallbackNote(mode, fallback));
    if (fresh) persist();
    return { ...fallback, outsideSavingMode: true, savingFallbackFresh: fresh };
  }
  function nextAllowedLead(exclude, { credits = false, company = null } = {}) {
    const mode = savingModeOf(teamScope.getStore());
    const base = roster().filter(model => !exclude.has(model.id) && leadUsable(model) && (mode === 'normal' || canOrchestrate(model)));
    const allowed = base.filter(model => allowedBySavingMode(mode, model));
    if (!allowed.length) return lowestClassLead(base);
    const roomy = roomyLeads(allowed);
    const pool = credits || !company ? roomy : (roomy.filter(model => (model.providerId || model.provider) !== company).length ? roomy.filter(model => (model.providerId || model.provider) !== company) : roomy);
    return leadRanking(pool, plansLive)[0] || null;
  }
  function leadModel() {
    return constrainLead(selectLead());
  }
  function selectLead() {
    const list = roster();
    if (leadId()) {
      const picked = list.find(item => item.id === leadId());
      const settings = autoSwitch();
      const low = isLow;
      // Only quota decides: a lead at the threshold or out of quota (read for sure), or refused for credits
      // or quota. A lead that is unavailable or misnamed is never replaced silently, and an unreadable
      // quota decides nothing (both have their own tests).
      const outOfQuota = picked && picked.available !== false && (low(picked) || planExhausted(plansLive, picked.quotaPoolId || picked.plan)
        || usagePolicy(picked, plansLive).state === 'limit' || refusals.activeRefusal(store, picked.id, Date.parse(now())));
      if (outOfQuota) {
        const next = leadRanking(list.filter(item => item.id !== picked.id && leadUsable(item) && !low(item)), plansLive)[0];
        if (next) {
          const left = quotaLeft(picked, plansLive);
          const why = refusals.activeRefusal(store, picked.id, Date.parse(now())) ? `${picked.label || picked.id} refused the work (credits or quota).`
            : left !== null ? `quota of ${picked.label || picked.id} is at ${left}% (switch at ${limitText(picked)}).` : `${picked.label || picked.id} cannot lead now.`;
          switchLead(picked, next, why);
          return next;
        }
      }
      // A signed-out plan is said in Team and does not erase the choice: a machine with no login
      // (the checks) would otherwise have no lead. A quota block still drops it.
      const policy = picked ? usagePolicy(picked, plansLive) : null;
      const signedOut = policy && (policy.state === 'expired' || policy.state === 'not signed in');
      if (picked && canOrchestrate(picked) && (signedOut || !policy.blocked) && !planExhausted(plansLive, picked.quotaPoolId || picked.plan)) return picked;
      const fallback = resolveUsageFallback(picked, list, plansLive, canOrchestrate);
      if (fallback && fallback.id !== picked.id) return { ...fallback, fallbackFrom: picked.id };
      // A lead whose provider just refused work (credits, quota) hands over to another provider.
      if (picked && refusals.activeRefusal(store, picked.id, Date.parse(now()))) {
        const provider = picked.providerId || picked.provider;
        const other = list.find(item => (item.providerId || item.provider) !== provider && canOrchestrate(item) && !usagePolicy(item, plansLive).blocked && !planExhausted(plansLive, item.quotaPoolId || item.plan));
        if (other) return { ...other, fallbackFrom: picked.id };
      }
    }
    return null;
  }

  // "Requires usage credits": the model is outside the plan, not out of quota for a while.
  const CREDITS_NEEDED = /requires usage credits|purchase (?:more )?(?:usage )?credits|manage usage credits/i;
  function noteCredits(modelId, reason) {
    if (!modelId || !CREDITS_NEEDED.test(String(reason || ''))) return;
    store.creditsNeeded = store.creditsNeeded && typeof store.creditsNeeded === 'object' ? store.creditsNeeded : {};
    store.creditsNeeded[modelId] = { at: now() };
  }
  function clearCreditsNeeded() { store.creditsNeeded = {}; persist(); }
  // A model that needs usage credits stays out for a day: a new model list does not bring it back, so the
  // lead is not handed to it again and again. After a day it is tried once more.
  const CREDITS_DAY = 24 * 60 * 60 * 1000;
  function creditsMarked(modelId) {
    const at = Date.parse(store.creditsNeeded?.[modelId]?.at || '');
    return Number.isFinite(at) && Date.parse(now()) - at < CREDITS_DAY;
  }
  function roster() {
    const team = teamFor();
    return normalizeModels(models).map(item => {
      const legacyEnabled = store.enabled[item.id] ?? item.enabled;
      const provider = providerDefinitions.find(p => p.id === (item.providerId || item.provider));
      const account = provider?.account;
      const scope = provider?.settingsFolder ? provider.id : account?.key ? provider.id + ':' + account.key : null;
      const emptyRoles = () => Object.fromEntries(ROLE_IDS.map(role => [role, false]));
      const legacy = store.modelRoles[item.id] || item.roles || (legacyEnabled ? {} : emptyRoles());
      if (scope && !store.accountModelRoles[scope]) {
        const first = !store.accountBindings[provider.id];
        store.accountBindings[provider.id] ||= scope;
        store.accountModelRoles[scope] = Object.fromEntries(models.filter(model => model.providerId === provider.id || model.provider === provider.id).map(model => [model.id,
          first ? withModelRoles(model, store.modelRoles[model.id] || model.roles || ((store.enabled[model.id] ?? model.enabled) ? {} : emptyRoles())).roles : emptyRoles()]));
        persist();
      }
      const permissions = team ? team.roles[teamKey(scope, item.id)] || emptyRoles()
        : scope ? store.accountModelRoles[scope][item.id] || emptyRoles()
        : provider && store.accountBindings[provider.id] ? emptyRoles() : legacy;
      item.accountKey = account?.key || null;
      item.accountType = account?.type || 'unread';
      item.accountScope = scope;
      item.settingsFolder = provider?.settingsFolder || null;
      item.planStatus = plansLive.find(plan => plan.id === (item.quotaPoolId || item.plan))?.planStatus || 'unknown';
      item.label = require('./provider-accounts.cjs').accountLabel(item.label, account);
      item.providerEnabled = provider ? (store.providerEnabled[provider.id] ?? provider.enabled) : true;
      item.policy = validatePolicy({ alwaysApprove: item.alwaysApprove ?? false, ...migratePolicy(item.policy || {}), ...migratePolicy(store.modelPolicies[item.id] || {}) });
      if (provider) {
        const shared = providerPolicyFor(provider, models, store).policy;
        item.policy = { minRemainingPercent: shared.minRemainingPercent, warningRemainingPercent: shared.warningRemainingPercent, fallbackModelId: null, alwaysApprove: shared.alwaysApprove };
        item.fallbackProviderId = shared.fallbackProviderId;
        item.policyScope = provider.id;
      }
      item.alwaysApprove = item.policy.alwaysApprove;
      item.usagePolicy = usagePolicy(item, plansLive);
      // What is left on each window, the model's limit (its own or the general one), and whether it is under it.
      item.quotaWindows = quotaWindows(item, plansLive);
      item.quotaLimit = { ...limitFor(item), custom: Boolean(store.quotaLimits && store.quotaLimits[item.id]), source: limitSource(item), pool: item.quotaPoolId || item.plan || null };
      item.lowQuota = isLow(item);
      // Light, default or premium: the line-up class, unless Team set a weight for this model.
      const rankedTier = leadTier(item);
      const ranked = ['premium', 'default', 'light'][rankedTier] || 'default';
      const override = savingMode.teamWeight(store.modelWeights?.[item.id]);
      item.leadTier = rankedTier;
      item.weight = override || ranked;
      item.weightSource = override ? 'team' : 'lineup';
      item.modelClass = savingMode.modelClass(item, rankedTier);
      const used = usedOf(store.usage, item.id);
      const resolved = withModelRoles({ ...item, used, remaining: Math.max(0, item.limit - used) }, permissions);
      resolved.enabled = ROLE_IDS.some(role => resolved.roles[role]);
      const refused = refusals.activeRefusal(store, item.id, Date.parse(now()));
      if (refused) Object.assign(resolved, { available: false, unavailableReason: refusalSentence(refused) });
      // A model the plan no longer includes ("requires usage credits") is not a quota that comes back in a
      // few hours: it is left out of the lead and the crew until Look for models again checks it.
      resolved.leadAllowed = leadAllowed(item.id);
      if (creditsMarked(item.id)) Object.assign(resolved, { available: false, neverUsable: true, creditsNeeded: true,
        unavailableReason: 'Needs usage credits: your plan no longer includes this model. Buy credits, or leave it out; Look for models again checks it again.' });
      return resolved;
    });
  }

  function researchModel(modelId) {
    const worker = roster().find(model => model.id === modelId);
    if (!worker) throw new Error('Requested research model is not in the roster: ' + modelId);
    const mode = savingModeOf(teamScope.getStore());
    if (!allowedBySavingMode(mode, worker)) throw new Error(savingModeError(worker, mode, worker.leadTier));
    if (!permitsAssignment(worker, { kind: 'research' })) throw new Error('The requested model is not enabled for the Worker role: ' + modelId);
    if (!worker.enabled || worker.available === false) throw new Error('Requested research model is disabled or unavailable: ' + modelId);
    if (!adapterFor(worker)?.sourceProtectedResearch) throw new Error('Source-protected research is not supported by the requested adapter: ' + worker.provider);
    const routeError = modelRouteError(worker);
    if (routeError) throw new Error(routeError);
    if (usagePolicy(worker, plansLive).blocked) throw new Error(usagePolicy(worker, plansLive).reason);
    if (planExhausted(plansLive, worker.plan) || worker.remaining < worker.cost) throw new Error('Requested research model has no remaining usage: ' + modelId);
    return worker;
  }

  function finishResearch(record, status, reason) {
    record.status = status;
    record.reason = reason || '';
    record.updatedAt = now();
    if (record.attemptId) attempts.closeAttempt({ attemptId: record.attemptId, reason: reason || status });
  }

  function refreshResearch() {
    for (const record of store.researches) {
      if (record.executionVersion === 2) {
        record.alive = (record.dispatch || []).some(part => part.alive);
        const part = (record.dispatch || []).at(-1);
        record.pid = part?.pid || null; record.folder = part?.folder || null; record.sessionId = part?.sessionId || record.sessionId;
        record.logPath = part?.logPath || null; record.workerTail = part ? tailLog(part.logPath) : '';
        const result = store.execution.results.filter(result => result.megaTaskId === record.megaTaskId).at(-1);
        record.reportPath = result?.reportPath || null; record.reportAvailable = Boolean(record.reportPath && fs.existsSync(record.reportPath));
        record.activity = result?.summary || record.doing || 'Awaiting MegaTask approval.';
        continue;
      }
      record.alive = Boolean(record.pid) && typeof opts.isProcessAlive === 'function' ? Boolean(opts.isProcessAlive(record.pid)) : Boolean(record.pid && record.status === 'watching');
      const tail = tailLog(record.logPath);
      if (tail !== record.workerTail) record.updatedAt = now();
      record.workerTail = tail;
      record.activity = interpretActivity(record.workerTail, null, record.alive);
      record.reportAvailable = false;
      try { record.reportAvailable = fs.statSync(record.reportPath).isFile() && fs.statSync(record.reportPath).size > 0; } catch (_) {}
      if (record.status !== 'watching') continue;
      const status = resultStatus(record.resultPath);
      let exitedSuccessfully = false;
      try { exitedSuccessfully = /(^|\n)\s*EXIT:\s*0\s*(?:\n|$)/i.test(fs.readFileSync(record.resultPath, 'utf8')); } catch (_) {}
      if (status === 'COMPLETE' && exitedSuccessfully) finishResearch(record, record.reportAvailable ? 'complete' : 'failed', record.reportAvailable ? 'Report and successful provider exit recorded.' : 'Provider exited successfully without the required report.md.');
      else if (status === 'FAILED') finishResearch(record, 'failed', 'Research provider or runner failed; inspect the log and result evidence.');
      else if (record.pid && typeof opts.isProcessAlive === 'function' && !record.alive) finishResearch(record, 'failed', 'Research process exited without successful completion evidence.');
    }
  }

  function launchResearch(record) {
    if (shuttingDown) throw new Error('The notebook is shutting down.');
    if (!dir || typeof opts.spawnWorker !== 'function') throw new Error('Research worker launcher or attempt storage is unavailable.');
    const worker = researchModel(record.modelId);
    const claim = attempts.claim({ taskId: record.id, projectId: 'research:' + record.id, modelId: worker.id, candidates: roster() });
    if (!claim.ok) throw new Error(claim.reason || 'Research attempt claim failed.');
    record.attemptId = claim.attempt.id;
    record.folder = path.join(dir, 'research', record.id, record.attemptId);
    record.reportPath = path.join(record.folder, 'report.md');
    record.resultPath = path.join(record.folder, 'result.txt');
    record.logPath = path.join(record.folder, 'worker.log');
    fs.mkdirSync(record.folder, { recursive: true });
    writeWatchFile(record.resultPath, 'STATUS: WATCHING\n');
    attempts.attachResult({ attemptId: record.attemptId, resultPath: record.resultPath });
    record.status = 'watching';
    record.sessionId = sessionId;
    record.startedAt = now();
    record.reason = '';
    record.workerLabel = worker.label || worker.id;
    record.provider = worker.provider;
    record.cli = worker.cli;
    record.updatedAt = now();
    try {
      const launched = opts.spawnWorker({ projectId: record.projectId, folder: record.folder, resultPath: record.resultPath, logPath: record.logPath, attemptId: record.attemptId, worker,
        job: { kind: 'research', title: record.title, detail: [record.detail,
          record.sourceFolder ? 'Read-only source folder: ' + record.sourceFolder : '',
          record.github ? 'Source GitHub repository: ' + record.github : '',
          record.attempts && record.attempts.length ? 'Previous isolated evidence folders (read to continue): ' + record.attempts.map(attempt => attempt.folder).join(', ') : '',
          'Write findings and citations to report.md in this isolated folder. Linked project source must remain unchanged.'
        ].filter(Boolean).join('\n\n') }, slice: 'Research only; report.md; no source changes' });
      if (!launched || !Number.isInteger(launched.pid) || launched.pid <= 0) throw new Error('Research worker did not return a process ID.');
      record.pid = launched.pid;
      record.logPath = launched.logPath || record.logPath;
      record.alive = true;
      record.reportAvailable = false;
      if (!store.usage[worker.id]) store.usage[worker.id] = { used: 0 };
      store.usage[worker.id].used += worker.cost;
    } catch (error) { finishResearch(record, 'failed', error.message); throw error; }
  }

  // Lead action from the chat: change the models of remaining steps; Planwharf checks every choice.
  async function reassignCrew(action, row, by = 'lead') {
    try {
      if (!action || typeof action !== 'object' || Object.keys(action).some(key => !['type', 'projectId', 'assignments', 'why'].includes(key))) throw new Error('Invalid crew change.');
      if (!row || action.projectId !== row.id) throw new Error('The crew change targets a different project from the selected one.');
      const megaTaskId = row.megaTaskId || row.megaTask?.id;
      if (!megaTaskId) throw new Error('This project has no proposed or stopped work.');
      await refreshPlans(false);
      const mega = bridge.reassignRemaining(row.id, megaTaskId, action.assignments, typeof action.why === 'string' ? action.why.slice(0, 300) : '', by);
      if (mega.status === 'READY_FOR_APPROVAL') return { ok: true, text: 'Crew changed. Approve the work to start it.' };
      // Work that still reads RUNNING launches its pending steps on the next pass.
      if (mega.status === 'RUNNING') { await tick(row.id); return { ok: true, text: 'Crew changed; the remaining steps start with the new models.' }; }
      const resumed = await resume(row.id, { megaTaskId });
      if (resumed?.ok) return { ok: true, text: 'Crew changed and the work resumed.' };
      return { ok: true, text: 'Crew changed. Press Resume to continue' + (resumed?.requiresConfirmation ? ' and confirm the changes made since the checkpoint.' : resumed?.reason ? ': ' + resumed.reason : '.') };
    } catch (error) { return { ok: false, reason: error.message }; }
  }

  // The user's own crew change from a work card: the same checks as the lead's.
  async function changeCrew(projectId, assignments) {
    if (typeof projectId === 'string' && projectId && teamScope.getStore() !== projectId) return inTeam(projectId, () => changeCrew(projectId, assignments));
    const row = entry(projectId);
    return reassignCrew({ type: 'reassign_crew', projectId, assignments }, { id: projectId, megaTaskId: row.megaTaskId }, 'user');
  }

  async function dispatchResearch(action, stillAuthorized = () => true, goldModel = null) {
    try {
      if (!action || typeof action !== 'object' || Object.keys(action).some(key => !['type', 'projectId', 'modelId', 'title', 'detail'].includes(key)) || action.type !== 'dispatch_research') throw new Error('Invalid research dispatch action.');
      for (const key of ['projectId', 'modelId', 'title', 'detail']) if (typeof action[key] !== 'string' || !action[key].trim()) throw new Error('Research action requires ' + key + '.');
      if (action.title.length > 200 || action.detail.length > 12000) throw new Error('Research instructions are too large (title 200, detail 12000 characters).');
      const plan = await opts.readPlan();
      const project = notebookProjects(plan).find(item => item.project.id === action.projectId);
      if (!project) throw new Error('Research project not found: ' + action.projectId);
      await refreshPlans(false);
      researchModel(action.modelId);
      if (!dir || typeof opts.spawnWorker !== 'function') throw new Error('Research worker launcher or attempt storage is unavailable.');
      const duplicate = store.researches.find(record => record.status === 'watching' && record.projectId === action.projectId && record.modelId === action.modelId && record.title === action.title && record.detail === action.detail);
      if (!stillAuthorized()) throw new Error('Research request was cancelled before worker launch.');
      if (duplicate) return { ok: true, duplicate: true, research: clone(duplicate) };
      const record = { id: 'research-' + crypto.randomUUID(), projectId: action.projectId, projectName: project.project.name, modelId: action.modelId,
        title: action.title, detail: action.detail, sourceFolder: project.project.folder || null, github: project.project.github || null, createdAt: now(), attempts: [] };
      store.researches.push(record);
      if (opts.phase2) {
        Object.assign(record, { executionVersion: 2, job: { id: record.id, title: record.title, detail: record.detail, revision_id: project.revisions.at(-1).id, kind: 'research', detached: true, ...(goldModel ? { goldModel } : {}) },
          status: 'needs_approval', workerLabel: researchModel(action.modelId).label, provider: researchModel(action.modelId).provider, cli: researchModel(action.modelId).cli, sessionId, startedAt: null });
        const mega = bridge.propose(project, record.job, [{ modelId: action.modelId, slice: action.title, detail: action.detail, type: 'RESEARCH', dependsOn: [] }]);
        record.megaTaskId = mega.id; bridge.paint(mega); persist();
        return { ok: true, proposal: true, research: clone(record), snapshot: snapshot(plan) };
      }
      try { launchResearch(record); record.attempts.push({ attemptId: record.attemptId, folder: record.folder }); }
      catch (error) { finishResearch(record, 'failed', error.message); throw error; }
      finally { persist(); }
      return { ok: true, research: clone(record) };
    } catch (error) { return { ok: false, reason: error.message }; }
  }

  async function stopResearch(id, request = {}) {
    const record = store.researches.find(item => item.id === id);
    if (!record) return { ok: false, reason: 'Research job not found.' };
    if (record.executionVersion === 2) {
      if (request.projectId !== record.projectId || request.megaTaskId !== record.megaTaskId) return { ok: false, reason: 'Research target project and MegaTask must be explicit.' };
      const plan = await opts.readPlan(), item = notebookProjects(plan).find(item => item.project.id === request.projectId);
      if (!item) return { ok: false, reason: 'Research project no longer exists.' };
      try { bridge.stop(item, record.job, record.megaTaskId); return { ok: true, research: clone(record), snapshot: await tick() }; }
      catch (error) { return { ok: false, reason: error.message }; }
    }
    refreshResearch();
    if (record.status === 'watching') {
      if (record.alive && (typeof opts.killWorker !== 'function' || !opts.killWorker(record.pid))) return { ok: false, reason: 'Could not stop the research process.' };
      record.alive = false;
      finishResearch(record, 'checkpointed', 'Research stopped; existing evidence preserved.');
      persist();
    }
    return { ok: true, research: clone(record), snapshot: await tick() };
  }

  async function resumeResearch(id, request = {}) {
    const record = store.researches.find(item => item.id === id);
    if (!record) return { ok: false, reason: 'Research job not found.' };
    if (record.executionVersion === 2) {
      if (request.projectId !== record.projectId || request.megaTaskId !== record.megaTaskId) return { ok: false, reason: 'Research target project and MegaTask must be explicit.' };
      const plan = await opts.readPlan(), item = notebookProjects(plan).find(item => item.project.id === request.projectId);
      if (!item) return { ok: false, reason: 'Research project no longer exists.' };
      try { const resumed = bridge.resume(item, record.job, request); return resumed.ok ? { ...resumed, research: clone(record), snapshot: await tick() } : resumed; }
      catch (error) { return { ok: false, reason: error.message }; }
    }
    refreshResearch();
    if (!['checkpointed', 'failed'].includes(record.status)) return { ok: false, reason: 'Only stopped or failed research can resume.' };
    try { launchResearch(record); record.attempts.push({ attemptId: record.attemptId, folder: record.folder }); persist(); return { ok: true, research: clone(record), snapshot: await tick() }; }
    catch (error) { persist(); return { ok: false, reason: error.message }; }
  }

  function researchReport(id) {
    const record = store.researches.find(item => item.id === id);
    if (!record) return { ok: false, reason: 'Research job not found.' };
    refreshResearch();
    const root = path.resolve(dir, 'research', record.executionVersion === 2 ? record.megaTaskId : record.id);
    const reportPath = path.resolve(record.reportPath || root);
    if (!reportPath.startsWith(root + path.sep)) return { ok: false, reason: 'Invalid research report path.' };
    try {
      const canonicalRoot = fs.realpathSync(root);
      const canonicalReport = fs.realpathSync(reportPath);
      if (!canonicalReport.startsWith(canonicalRoot + path.sep)) return { ok: false, reason: 'Research report points outside its isolated folder.' };
      return { ok: true, id, status: record.status, report: fs.readFileSync(canonicalReport, 'utf8') };
    }
    catch (_) { return { ok: false, reason: 'Research report is not available yet.' }; }
  }

  function refreshPhase2Research(plan, schedule, projectId) {
    for (const record of store.researches.filter(record => record.executionVersion === 2 && (!projectId || record.projectId === projectId))) {
      const item = notebookProjects(plan).find(item => item.project.id === record.projectId);
      if (item) bridge.advance(item, record.job, [], schedule);
    }
  }

  async function approveResearch(id, request) {
    const record = store.researches.find(record => record.id === id && record.projectId === request.projectId && record.megaTaskId === request.megaTaskId);
    if (!record || record.executionVersion !== 2) return { ok: false, reason: 'Research proposal does not belong to this project and MegaTask.' };
    const plan = await opts.readPlan();
    if (!notebookProjects(plan).some(item => item.project.id === record.projectId)) return { ok: false, reason: 'Research project no longer exists.' };
    try { bridge.approve(record.projectId, record.megaTaskId); return { ok: true, snapshot: await tick() }; }
    catch (error) { return { ok: false, reason: error.message }; }
  }

  function snapshot(plan, projectId) {
    rememberStartup(plan);
    const projects = notebookProjects(plan);
    for (const item of projects.filter(item => !projectId || item.project.id === projectId)) {
      bridge.observe(item);
      const legacy = entry(item.project.id);
      if (opts.phase2 && !legacy.megaTaskId && legacy.status === 'watching' && (legacy.dispatch || []).some(part => part.pid)) {
        const parts = legacy.dispatch;
        for (const part of parts) part.alive = Boolean(part.pid && opts.isProcessAlive?.(part.pid));
        if (!parts.some(part => part.alive)) {
          const complete = parts.every(part => { try { const raw = fs.readFileSync(part.resultPath, 'utf8'); return resultStatus(part.resultPath) === 'COMPLETE' && /^EXIT:\s*0\s*$/m.test(raw); } catch { return false; } });
          legacy.status = complete ? 'complete' : 'failed'; legacy.workerAlive = false; legacy.holdApproval = true;
          legacy.doing = complete ? 'Historical completion and successful provider exit recorded.' : 'Historical worker ended without validated completion. Review the saved attempt before preparing new work.';
          const active = legacy.attemptId && attempts.getResult(legacy.attemptId);
          if (active?.status === 'active' && active.projectId === item.project.id) attempts.closeAttempt({ attemptId: active.id, reason: complete ? 'legacy completion' : 'technical failure: dead legacy worker without validated completion' });
          persist();
        }
      }
      const job = (item.tasks || []).find(task => task.executionVersion === 2 && task.status === 'running');
      if (job && bridge.find(item.project.id, job.id)) bridge.advance(item, job, [], false);
    }
    const lead = leadModel();
    refreshPhase2Research(plan, false, projectId);
    refreshResearch();
    const view = {
      updatedAt: now(),
      sessionId,
      selectedProjectId: store.selectedProjectId || null,
      execution: clone(store.execution),
      sessions: clone(store.sessions),
      workerHistory: clone(store.workerHistory),
      mode: store.mode === 'auto' ? 'auto' : 'manual',
      autoDecide: clone(store.autoDecide || {}),
      defaultAutoDecide: Boolean(store.defaultAutoDecide),
      decisionsInbox: decisionsInboxModule.collectDecisions({ projects, execution: store.execution, pipelineJobs: store.pipelineJobs || [], settings: { autoDecide: store.autoDecide, defaultAutoDecide: store.defaultAutoDecide } }),
      autonomy: clone(store.autonomy),
      grillPropose: store.grillPropose !== false,
      grillKind: store.grillPropose === false ? 'off' : (store.grillKind === 'docs' ? 'docs' : 'me'),
      models: roster(),
      researches: clone(store.researches),
      asks: clone(store.asks || []),
      thinking: clone(liveThinking(projectId)),
      thinkingByProject: clone(thinkingByKey),
      projectTools: Object.fromEntries((projectId ? [projectId] : Object.keys(store.projectTools || {})).map(id => [id, toolsFor(id)])),
      projectToolSettings: Object.fromEntries((projectId ? [projectId] : Object.keys(store.projectTools || {})).map(id => [id, toolSettings(store.projectTools?.[id])])),
      asking: Object.keys(thinkingByKey).length > 0,
      orchestratorId: lead ? lead.id : null,
      selectedOrchestratorId: leadId(),
      teamProjectId: teamScope.getStore() || null,
      ownTeam: Boolean(teamFor()),
      goldModelId: store.goldModelId || null,
      orchestratorUnavailableReason: leadId() && !lead ? 'Selected orchestrator is unavailable or blocked by its usage policy. Choose an eligible model or configure an explicit fallback.' : null,
      orchestratorLabel: lead ? lead.label : ORCH_NAME,
      orchestrators: roster().filter(canOrchestrate).map(item => ({ id: item.id, label: item.label, providerId: item.providerId || item.provider, plan: item.plan })),
      projects: projects.map(item => {
        const row = entry(item.project.id);
        const latest = item.revisions.at(-1);
        const docs = Array.isArray(row.docs) && row.docs.length ? row.docs : collectDocs(row.facts);
        const docsInspected = Boolean(row.facts && (!row.facts.folder || row.facts.folder === item.project.folder));
        const docsAvailability = docs.length ? 'available' : !item.project.folder && !item.project.github ? 'unlinked' : docsInspected && !item.project.github ? 'none' : 'unknown';
        const terminal = ['complete', 'failed', 'checkpointed'].includes(row.status);
        // Stored process flags are historical evidence, not current liveness.
        const dispatch = clone(row.dispatch || []).map((part, index) => {
          if (!part) return part;
          const alive = Boolean(part.pid) && typeof opts.isProcessAlive === 'function'
            ? Boolean(opts.isProcessAlive(part.pid)) : Boolean(part.pid && part.alive);
          const sub = row.subTasks?.find(sub => sub.id === part.subTaskId);
          const result = store.execution.results.find(result => result.attemptId === part.attemptId);
          const assignmentMega = store.execution.megaTasks.find(mega => mega.id === (part.megaTaskId || result?.megaTaskId));
          const historicalAssignment = Boolean(assignmentMega && assignmentMega.id !== row.megaTaskId);
          let diagnostic = null;
          try { diagnostic = JSON.parse(fs.readFileSync(part.resultPath + '.diagnostic.json', 'utf8')); } catch {}
          const activitySession = index < SESSION_LIMIT ? assignmentSession({
            projectId: item.project.id, row, part: { ...part, megaTaskId: assignmentMega?.id || part.megaTaskId, observedAlive: !terminal && !historicalAssignment && alive }, execution: store.execution, historical: historicalAssignment,
            tail: readRecordedTail(part.logPath, dir), index
          }) : null;
          return { ...part, diagnostic, activitySession, historicalAssignment,
            assignmentJobTitle: assignmentMega?.title || null,
            assignmentStatus: historicalAssignment ? ({ COMPLETE: 'complete', FAILED: 'failed', BLOCKED: 'blocked' }[result?.status] || 'historical') : row.status,
            ...(historicalAssignment ? { activity: result?.summary || 'Original activity is not retained for this historical assignment.' } : {}),
            observedAlive: alive, recordedSubTaskStatus: sub?.status || null, validatedResultStatus: result?.status || null, alive: !terminal && !historicalAssignment && !part.stoppedByUser && alive };
        });
        const workerAlive = !terminal && (dispatch.length ? dispatch.some(part => part && part.alive)
          : (Boolean(row.workerPid) && typeof opts.isProcessAlive === 'function'
            ? Boolean(opts.isProcessAlive(row.workerPid)) : Boolean(row.workerPid && row.workerAlive)));
        return {
          id: item.project.id,
          name: item.project.name,
          folder: item.project.folder || null,
          github: item.project.github || null,
          repository: row.repository && row.repository.folder === (item.project.folder || null) && row.repository.github === (item.project.github || null) ? clone(row.repository) : null,
          goal: latest && latest.direction ? latest.direction : '',
          // The crew already worked on this goal (a job was made from it): it is not a plan ready to start.
          goalStarted: Boolean(latest && (item.tasks || []).some(task => task && task.revision_id === latest.id)),
          chatMode: chatModeOf(item.project.id),
          savingMode: savingModeOf(item.project.id),
          notes: clone(item.home?.notes || []),
          stateArt: latest && latest.state ? latest.state : '',
          open: clone((latest && latest.open) || []),
          status: row.status,
          label: opts.phase2 && !row.megaTaskId && row.status === 'complete' ? 'Legacy completion recorded' : LABELS[row.status] || row.status,
          doing: opts.phase2 && !row.megaTaskId && row.status === 'complete' ? 'Historical completion recorded. This run predates structured Phase 2 results.' : row.doing,
          plan: clone(row.plan || []),
          facts: row.facts ? clone(row.facts) : null,
          goldModel: (item.tasks || []).find(task => task.id === row.jobId)?.goldModel || null,
          jobTitle: row.jobTitle,
          jobId: row.jobId,
          attemptId: row.attemptId,
          megaTaskId: row.megaTaskId || null,
          megaTask: row.megaTask || null,
          subTasks: (row.subTasks || []).map(sub => ({ ...sub, plainLine: plainLines.stepLine(sub).line })),
          plain: plainLines.forWork(row.megaTask, row.subTasks, row.megaTaskId ? store.execution.results.filter(result => result.megaTaskId === row.megaTaskId) : []),
          results: row.megaTaskId ? store.execution.results.filter(result => result.megaTaskId === row.megaTaskId).map(result => ({ subTaskId: result.subTaskId, ...(result.assignedModelId ? { modelId: result.assignedModelId } : {}), status: result.status, summary: clipSummary(result.summary), testsReported: Array.isArray(result.tests) ? result.tests.length : 0, ...(result.modelChange ? { modelChange: true } : {}) })) : [],
          checkpointId: row.checkpoint?.id || null,
          resumableCheckpoints: bridge.view(item.project.id).checkpoints.filter(cp => ['PAUSED', 'FAILED'].includes(bridge.target(item.project.id, cp.megaTaskId).status)),
          modelId: row.modelId,
          workerLabel: row.workerLabel || null,
          waitingFor: row.waitingFor || '',
          openDecisions: openDecisionsOf(item.project.id, row, store.execution),
          next: homeNext(item, row, store.execution),
          step: stepOf(row),
          pipeline: pipelineOf(row),
          // A project with a team of its own has its own lead: the crew and the phone name that one.
          leadLabel: projectLeadLabel(item.project.id, lead),
          crew: crewOf({ ...row, dispatch, orchestratorDoing: orchestratorDoing(row), orchestratorLabel: projectLeadLabel(item.project.id, lead) }, projectLeadLabel(item.project.id, lead), store.execution),
          resultPath: row.resultPath || null,
          watchingSince: row.watchingSince || null,
          approved: Boolean(row.approved),
          sessionId: row.authorizedSessionId || null,
          canStart: true,
          // Work running again after Resume is not "stopped": its checkpoint stays on disk, but there is nothing to resume.
          canResume: Boolean(row.status !== 'complete' && row.checkpoint && String(row.megaTask?.status || '').toUpperCase() !== 'RUNNING' && !(row.dispatch || []).some(part => part && part.alive)
            && (item.tasks || []).some(task => task.status === 'running' && checkpointMatches(row.checkpoint, task))),
          canStop: Boolean(
            row.status === 'watching'
            && (item.tasks || []).some(task => task.status === 'running')
          ),
          pendingAutoStart: Boolean(row.pendingAutoStart),
          dispatch,
          activitySessionPagination: { available: true, total: pagedProjectActivitySessions({ projectId: item.project.id, row, history: store.workerHistory, execution: store.execution, offset: Number.MAX_SAFE_INTEGER }).total, pageSize: SESSION_LIMIT },
          activitySessions: projectActivitySessions({ projectId: item.project.id, row, current: dispatch.map(part => part?.activitySession),
            history: store.workerHistory, execution: store.execution, readTail: file => readRecordedTail(file, dir) }),
          checkpoint: row.checkpoint ? clone(row.checkpoint) : null,
          timing: ((item.tasks || []).find(task => task.status === 'running') || {}).timing || (row.pendingAutoStart && row.pendingAutoStart.timing) || null,
          deadlineAt: ((item.tasks || []).find(task => task.status === 'running') || {}).deadlineAt || (row.pendingAutoStart && row.pendingAutoStart.deadlineAt) || null,
          // Unknown linked projects can request explicit inspection; this is not a claim that docs exist.
          canGrillDocs: docsAvailability === 'available' || docsAvailability === 'unknown',
          docsAvailability,
          docs: clone(docs),
          grillSkipped: Boolean(row.grillSkipped),
          log: clone(row.log || []),
          workerPid: row.workerPid || null,
          workerAlive,
          workerLog: row.workerLog || null,
          workerTail: row.workerTail || '',
          workerActivity: row.workerActivity || '',
          orchestratorDoing: orchestratorDoing(row),
          orchestratorId: lead ? lead.id : null,
          orchestratorLabel: lead ? lead.label : ORCH_NAME,
          monitoring: row.monitoring ? { ...clone(row.monitoring), alive: dispatch.length ? dispatch.filter(part => part && part.alive).length : (workerAlive ? 1 : 0) } : null,
          progressAt: row.progressAt || null,
          tried: clone(row.tried || [])
        };
      })
    };
    const stepHistory = readStepTimes(dir);
    view.projects.forEach(row => {
      const mode = row.chatMode === 'talk' ? 'talk' : 'plan';
      const last = (store.asks || []).find(ask => ask && ask.projectId === row.id && typeof ask.answer === 'string' && !ask.diagnostic);
      const isRunning = chatMode.workInFlight(row);
      const addition = chatMode.addition(last && last.answer);
      const suggested = chatMode.suggestedGoal(last && last.answer);
      row.addition = mode === 'talk' ? null : (isRunning ? addition : null);
      row.crewGoal = mode === 'talk' ? null : (isRunning ? (suggested || null) : (suggested || addition));
      row.offerUseGoal = mode === 'plan' && Boolean(row.crewGoal);
      row.offerStart = mode === 'plan';
      row.analysis = analysisOf(row);
      const started = new Map((row.dispatch || []).filter(Boolean).map(part => [part.subTaskId, part.startedAt]));
      row.timeLeft = estimateTimeLeft({
        history: stepHistory, now: now(),
        steps: (row.subTasks || []).map(sub => ({
          id: sub.id,
          role: sub.type === 'AUDIT' ? 'Review' : sub.type === 'RESEARCH' ? 'Research' : /^Verify the work independently/.test(String(sub.title || '')) ? 'Verify' : 'Build',
          model: sub.assignedModelId || sub.modelId || '',
          status: sub.status,
          startedAt: started.get(sub.id) || null,
          dependencies: sub.dependencies || [],
          size: sub.size
        }))
      });
    });
    view.orchestratorFallbackFrom = lead?.fallbackFrom || null;
    for (const research of view.researches) {
      try { research.diagnostic = JSON.parse(fs.readFileSync(research.resultPath + '.diagnostic.json', 'utf8')); } catch {}
    }
    view.modelPolicySupported = true;
    view.usageAlerts = [];
    view.providerPolicySupported = true;
    view.plans = clone(plansLive);
    view.providers = providerViews(providerDefinitions, view.models, plansLive, store).map(provider => {
      const configured = providerPolicyFor(providerDefinitions.find(item => item.id === provider.id), models, store);
      const effective = { minRemainingPercent: configured.policy.minRemainingPercent, warningRemainingPercent: configured.policy.warningRemainingPercent, fallbackModelId: null, alwaysApprove: configured.policy.alwaysApprove };
      return { ...provider, policy: configured.policy, policySource: configured.source, usagePolicy: usagePolicy({ policy: effective, quotaPoolId: provider.quotaPoolId }, plansLive) };
    });
    // Who takes over as lead if the current one runs low, in order (Team shows it).
    // Every model that can lead now, best first: the lead menu follows this order.
    // The menu is by importance, not by today's quota. A model that is out of quota stays in its
    // place; Planwharf picks the first one that can actually lead when the work starts.
    view.leadOrder = leadQuality(roster().filter(item => (leadAllowed(item.id) || item.id === view.orchestratorId) && canOrchestrate({ ...item, roles: { ...item.roles, orchestrator: true } }))).map(item => item.id);
    view.leadBackups = leadRanking(roster().filter(item => item.id !== view.orchestratorId && leadUsable(item) && !isLow(item)), plansLive).slice(0, 5).map(item => item.id);
    view.usageAlerts = view.providers.filter(provider => ['warning', 'limit', 'unread'].includes(provider.usagePolicy.state)).map(provider => ({ providerId: provider.id, label: provider.label, ...provider.usagePolicy }));
    const researchRows = store.researches.map(record => ({ id: record.projectId, name: record.projectName, status: record.status,
      dispatch: [{ modelId: record.modelId, pid: record.pid, alive: record.alive, slice: 'Research: ' + record.title, activity: record.activity }] }));
    view.fleet = fleetOf(view.models, view.projects.concat(researchRows), view.orchestratorId, plansLive);
    view.interventions = collectInterventions(view.projects);
    ledger?.reconcile(view, opts.isProcessAlive);
    view.aiUsage = ledger?.view() || { orchestrator: [], workers: [], recent: [] };
    const stepOutcomesList = dir ? stepOutcomes.readStepOutcomes(dir) : [];
    view.stepOutcomes = stepOutcomes.outcomesSummary(stepOutcomesList);
    view.aiUsage.stepOutcomes = view.stepOutcomes;
    view.supervisor = supervisor.observe(view);
    return view;
  }

  async function reviewSnapshot({ projectId, modelId, question, facts, history }) {
    const model = roster().find(model => model.id === modelId);
    if (!model || !model.enabled || model.available === false || model.providerEnabled === false || model.roles?.supervisor !== true
      || usagePolicy(model, plansLive).blocked || planExhausted(plansLive, model.quotaPoolId || model.plan)
      || !model.providerCatalog && model.remaining < model.cost
      || !require('./supervisor.cjs').supported(model)) throw new Error('The selected Supervisor is unavailable, not permitted, or blocked by quota. No fallback was used.');
    if (typeof askProvider !== 'function') throw new Error('The model transport is unavailable. Live evidence remains available.');
    const invocation = ledger?.start({ role: 'supervisor', projectId, megaTaskId: facts.megaTaskId, provider: model.providerId || model.provider, model: model.cli, modelId, accountKey: model.accountKey, accountType: model.accountType, reason: 'Supervisor advisory question' });
    try {
      store.usage[model.id] = { used: usedOf(store.usage, model.id) + model.cost };
      persist();
      const result = await askProvider({ purpose: 'supervisor', allowActions: false, question, projectId, model, folder: null,
        state: { facts, history } });
      ledger?.finish(invocation, result?.failure ? 'FAILED' : 'COMPLETE', result?.processExit, result?.tokens);
      return { ...(typeof result === 'string' ? { answer: result } : result), provider: model.providerId || model.provider, model: model.cli };
    } catch (error) { ledger?.finish(invocation, 'FAILED'); throw error; }
  }

  async function supervisorRequest(action, input) {
    const snap = snapshot(await opts.readPlan());
    if (action === 'settings') return supervisor.settings(input, snap);
    if (action === 'ignore') { supervisor.ignore(input.projectId, input.alertId); return supervisor.view(snap); }
    if (action === 'ask') { await supervisor.ask(snap, input.projectId, input.question); return snapshot(await opts.readPlan()).supervisor; }
    throw new Error('Unsupported Supervisor action.');
  }

  function bindAccount(providerId, key, { commit = true } = {}) {
    const previous = store.lastAccountKeys[providerId];
    const changed = previous !== undefined && previous !== key;
    if (commit && previous !== key) { store.lastAccountKeys[providerId] = key; persist(); }
    return changed;
  }

  function invalidateAccountCache(providerId) {
    const provider = providerDefinitions.find(provider => provider.id === providerId);
    if (!provider) return;
    plansAt = 0;
    plansLive = plansLive.map(pool => pool.id !== provider.quotaPoolId ? pool : {
      id: pool.id, label: require('./provider-accounts.cjs').accountLabel(provider.label, provider.account),
      readable: false, exhausted: false, pct: null, leftPct: null, windows: [], reason: 'CLI account changed; remaining quota must be refreshed.'
    });
  }

  async function refreshPlans(force) {
    if (!loadPlans) return plansLive;
    const age = Date.now() - plansAt;
    if (!force && plansAt && age < plansTtl) return plansLive;
    if (plansInflight) return plansInflight;
    plansInflight = Promise.resolve()
      .then(() => loadPlans())
      .then(list => {
        if (!Array.isArray(list) || !list.length) throw new Error('Provider usage response is unreadable.');
        plansLive = require('./plan-status.cjs').mergePlans(plansLive, list);
        plansAt = Date.now();
        plansInflight = null;
        return plansLive;
      })
      .catch(() => {
        plansInflight = null;
        plansLive = (plansLive.length ? plansLive : emptyPlans()).map(pool => ({ ...pool, readable: false, leftPct: null, pct: null, exhausted: false, windows: [], reason: 'Provider usage refresh failed; previous percentages cannot verify a current limit.' }));
        plansAt = Date.now();
        return plansLive;
      });
    return plansInflight;
  }

  function decide(item) {
    const id = item.project.id;
    const row = entry(id);
    const latest = item.revisions.at(-1);
    const job = (item.tasks || []).find(task => task.status === 'running') || null;
    if (job?.executionVersion === 2 && (!(latest?.open || []).length || job.source === 'chat')) {
      row.jobId = job.id; row.jobFingerprint = jobFingerprint(job); row.jobTitle = job.title; row.jobDetail = job.detail; row.jobRevisionId = job.revision_id;
      try {
        const existing = bridge.find(id, job.id);
        // Unapproved or paused work has no reason to inspect its source on every poll.
        const facts = existing && existing.status !== 'RUNNING' && row.facts?.folder === linkedWorkspace(item.project.folder) ? row.facts : inspect(item.project.folder); row.facts = facts;
        const parts = job.proposedSubTasks?.length ? job.proposedSubTasks.map(sub => ({ ...sub, modelId: job.goldModel && assignmentRole(sub) === 'worker' ? job.goldModel.id : sub.assignedModelId, slice: sub.title }))
          : dispatchPlan(pickWorkers(roster(), { job, usage: store.usage, facts, plans: plansLive, low: isLow, savingMode: savingModeOf(id) }), job, facts);
        return bridge.advance(item, job, parts);
      } catch (error) { row.status = 'blocked_no_worker'; row.doing = error.message; row.next = error.message; return row; }
    }
    const recordedFiles = (row.dispatch || []).map(part => part && part.resultPath).filter(Boolean);
    if (!recordedFiles.length && row.resultPath) recordedFiles.push(row.resultPath);
    if (job && row.jobId === job.id && row.jobFingerprint === jobFingerprint(job)
      && !(row.dispatch || []).some(part => part && part.stoppedByUser)
      && recordedFiles.length && recordedFiles.every(file => resultStatus(file) === 'COMPLETE')) {
      row.status = 'complete';
      row.doing = `Evidence complete for ${job.title} on ${item.project.name}.`;
      row.waitingFor = 'Nothing. Evidence is complete.';
      row.next = 'Read the result, or add a new job.';
      row.workerActivity = 'Evidence complete.';
      row.orchestratorDoing = 'Verified STATUS: COMPLETE and folder output.';
    }
    // A completed assignment must never be dispatched again on a later poll.
    const completedJob = job || (item.tasks || []).find(task => task.id === row.jobId && task.status === 'complete');
    if (row.status === 'complete' && completedJob && row.jobId === completedJob.id
      && (!row.jobFingerprint || row.jobFingerprint === jobFingerprint(completedJob))) {
      settleCompletedAttempt(row, id, completedJob);
      return row;
    }
    const open = job && job.source === 'chat' ? [] : latest && Array.isArray(latest.open) ? latest.open : [];
    const stallMs = Number.isFinite(opts.stallMs) && opts.stallMs >= 0 ? opts.stallMs : 90 * 1000;
    const worker = pickWorker(roster(), { job, usage: store.usage, facts: row.facts, skip: row.tried, plans: plansLive, low: isLow, savingMode: savingModeOf(id) });

    if (job && row.jobId && (row.jobId !== job.id || (row.jobFingerprint && row.jobFingerprint !== jobFingerprint(job)))) {
      row.approved = false;
      row.holdApproval = false;
      row.attemptId = null;
      row.modelId = null;
      row.plan = [];
      row.dispatch = [];
      row.tried = [];
      row.resumeRequested = false;
      note(id, 'Job changed. Approval reset.');
    }
    row.jobId = job ? job.id : null;
    row.jobFingerprint = job ? jobFingerprint(job) : null;
    row.jobTitle = job ? job.title : null;
    row.jobDetail = job ? job.detail : null;
    row.jobRevisionId = job ? job.revision_id : null;
    const ongoing = (row.dispatch || []).some(part => part && !part.stoppedByUser && part.pid && typeof opts.isProcessAlive === 'function' && opts.isProcessAlive(part.pid));
    if (opts.enforceSessionBoundary && startupProjects?.get(id)?.has(job?.id) && row.authorizedSessionId !== sessionId && !ongoing) {
      if (row.status === 'complete') return row;
      row.approved = false;
      row.holdApproval = true;
    }

    if (job && holdSavedCheckpoint(item, job)) return row;

    if (!job) {
      const leftover = attempts.getActiveAttempt({ projectId: id });
      if (leftover && leftover.status === 'active' && typeof attempts.closeAttempt === 'function') {
        attempts.closeAttempt({ attemptId: leftover.id, reason: 'no running job' });
        note(id, 'Closed a leftover claim. No running job on this project.');
      }
      row.workerPid = null;
      row.workerLog = null;
      row.workerAlive = false;
      row.tried = [];
      row.progressAt = null;
      row.progressKey = null;
      row.workerTail = '';
      row.workerActivity = '';
    }

    if (!job && row.pendingAutoStart && store.grillPropose !== false && !row.grillSkipped && !grillDone(item)) {
      let docs = [];
      if (item.project.folder) {
        const facts = inspect(item.project.folder);
        if (facts && !facts.error) {
          row.facts = facts;
          docs = collectDocs(facts);
        } else {
          row.facts = facts || null;
        }
      } else {
        row.facts = null;
      }
      row.docs = docs;
      row.status = 'propose_grill';
      row.doing = docs.length
        ? `Auto start on ${item.project.name} proposes grill first. Grill me, or Grill with the docs (${docs.join(', ')}). Skip if you will not rely on it.`
        : `Auto start on ${item.project.name} proposes grill first. Grill me, or set a folder to Grill with the docs. Skip if you will not rely on it.`;
      row.waitingFor = 'Grill me, Grill with the docs, or skip';
      row.next = docs.length ? 'Grill with the docs, or Grill me.' : 'Grill me. Set a folder to grill with the docs.';
      row.workerLabel = null;
      row.attemptId = null;
      row.watchingSince = null;
      row.dispatch = [];
      row.approved = false;
      row.holdApproval = false;
      return row;
    }
    if (!job) {
      row.status = 'idle';
      row.doing = row.pendingAutoStart
        ? `Auto start is waiting to plan ${item.project.name}.`
        : `No job on ${item.project.name}. Tell the lead what to build, or let the crew do it.`;
      row.waitingFor = 'Auto start';
      row.next = 'Tell the lead what to build, or let the crew do it.';
      row.workerLabel = null;
      row.attemptId = null;
      row.watchingSince = null;
      row.facts = null;
      row.docs = [];
      row.dispatch = [];
      row.approved = false;
      row.holdApproval = false;
      return row;
    }
    if (!item.project.folder) {
      row.status = 'blocked_no_folder';
      row.doing = `${item.project.name} has a job (${job.title}) but no local folder. Set place so the orchestrator can inspect the repo.`;
      row.waitingFor = 'A local folder';
      row.next = 'Set place with a folder on this PC.';
      row.workerLabel = null;
      return row;
    }
    const facts = inspect(item.project.folder);
    row.facts = facts;
    const workers = pickWorkers(roster(), { job, usage: store.usage, facts, plans: plansLive, low: isLow, savingMode: savingModeOf(id) });
    if (savingModeOf(id) === 'ultra-safe' && workers.length > 1) noteOnce(id, 'verify-light:ultra-safe', savingMode.verifyLightNote('ultra-safe'));
    if (facts && facts.error) {
      row.status = 'blocked_no_folder';
      row.doing = `Cannot inspect ${item.project.name}: ${facts.error}.`;
      row.waitingFor = 'A readable folder';
      row.next = `Fix the folder: ${facts.error}.`;
      row.workerLabel = null;
      return row;
    }
    if (!worker) {
      row.status = 'blocked_no_worker';
      row.doing = 'No eligible worker. Turn a model on, or wait until ChatGPT, Grok, or Gemini usage resets.';
      row.waitingFor = 'An enabled model whose provider still has usage';
      row.next = 'Turn a model on, or wait until a plan limit resets.';
      row.workerLabel = null;
      return row;
    }
    const active = attempts.getActiveAttempt({ projectId: id, taskId: job.id })
      || attempts.getActiveAttempt({ projectId: id });
    const assigned = active ? roster().find(itemModel => itemModel.id === active.modelId) : null;
    const shown = assigned || worker;
    const keepDispatch = Array.isArray(row.dispatch) && row.dispatch.some(part => part && (part.pid || part.resultPath));
    if (!keepDispatch) {
      row.dispatch = dispatchPlan(workers.length ? workers : (worker ? [worker] : []), job, facts);
    }
    row.plan = planLines(item, facts, shown, Boolean(active), { dispatch: row.dispatch, job, checkpoint: row.checkpoint });
    if (store.mode === 'auto' && !row.holdApproval) row.approved = true;

    const deadlineDue = job.timing === 'deadline' && job.deadlineAt && Date.parse(now()) >= Date.parse(job.deadlineAt) && !row.deadlineHonored;
    if (!row.approved) {
      row.status = 'needs_approval';
      const who = row.dispatch.length > 1
        ? row.dispatch.map(part => part.label).join(' + ')
        : (worker.label || worker.id);
      row.doing = `Execution plan ready for ${item.project.name} · ${job.title}. Approve to assign ${who}${worker.why ? ` (${worker.why})` : ''}.`;
      row.waitingFor = 'Your Approve run';
      row.next = `Approve to assign ${who}.`;
      row.workerLabel = who;
      row.watchingSince = null;
      return row;
    }
    if (deadlineDue && !active) {
      applyCheckpoint(id, item, job, facts, 'deadline');
      row.workerLabel = null;
      return row;
    }

    if (!active) {
      if (!launchAssigned(item, job, facts, worker)) return row;
    } else {
      row.attemptId = active.id;
      row.modelId = active.modelId;
      row.workerLabel = (assigned && (assigned.label || assigned.id)) || active.modelId;
      row.resultPath = active.resultPath || row.resultPath || resultPathFor(active.id) || null;
      if (!row.watchingSince) row.watchingSince = now();
    }

    const watching = attempts.getActiveAttempt({ projectId: id, taskId: job.id })
      || attempts.getActiveAttempt({ projectId: id });
    const pausedSlices = (row.dispatch || []).some(part => part && part.stoppedByUser);
    const sentinelTick = !pausedSlices && watching && sentinel && typeof sentinel.tick === 'function' ? sentinel.tick(watching) : null;
    const sliceFiles = (row.dispatch || []).map(part => part && part.resultPath).filter(Boolean);
    const allSlicesDone = sliceFiles.length
      ? sliceFiles.every(file => resultStatus(file) === 'COMPLETE')
      : resultStatus(row.resultPath) === 'COMPLETE';
    if (pausedSlices && (row.dispatch || []).every(part => part.stoppedByUser || resultStatus(part.resultPath) === 'COMPLETE')) {
      applyCheckpoint(id, item, job, facts, 'stop');
      return row;
    }
    if (allSlicesDone || (sentinelTick && sentinelTick.complete && sliceFiles.length <= 1)) {
      row.status = 'complete';
      row.doing = `Evidence complete for ${job.title} on ${item.project.name}.`;
      row.waitingFor = 'Nothing. Evidence is complete.';
      row.next = 'Read the result, or add a new job.';
      row.workerActivity = 'Evidence complete.';
      row.orchestratorDoing = 'Verified STATUS: COMPLETE and folder output.';
      settleCompletedAttempt(row, id, job);
      note(id, sliceFiles.length > 1 ? 'All worker slices reported STATUS: COMPLETE.' : 'Sentinel saw STATUS: COMPLETE.');
      return row;
    }
    const modelName = (roster().find(itemModel => itemModel.id === row.modelId) || {}).label || row.modelId || (worker && worker.label);
    if (deadlineDue) {
      applyCheckpoint(id, item, job, facts, 'deadline');
      row.workerLabel = modelName;
      return row;
    }
    row.workerAlive = Boolean(row.workerPid) && typeof opts.isProcessAlive === 'function'
      ? Boolean(opts.isProcessAlive(row.workerPid))
      : Boolean(row.workerPid);
    markProgress(row, facts);
    refreshActivity(row, facts);
    const sliceResults = (row.dispatch || []).map(part => part && part.resultPath).filter(Boolean);
    const failedFile = (sliceResults.length ? sliceResults : [row.resultPath]).some(file => resultStatus(file) === 'FAILED');
    const progressAge = row.progressAt ? Date.parse(now()) - Date.parse(row.progressAt) : 0;
    const stalled = Number.isFinite(progressAge) && progressAge >= stallMs;
    const dead = Array.isArray(row.dispatch) && row.dispatch.length
      ? row.dispatch.some(part => (
        part && part.pid
        && typeof opts.isProcessAlive === 'function'
        && !opts.isProcessAlive(part.pid)
        && resultStatus(part.resultPath) !== 'COMPLETE'
      ))
      : Boolean(row.workerPid) && typeof opts.isProcessAlive === 'function' && !row.workerAlive;
    const noVerdict = Boolean(sentinelTick && sentinelTick.closed);
    if (!pausedSlices && (failedFile || dead || stalled || noVerdict)) {
      const reason = failedFile ? 'worker failed' : (dead || noVerdict ? 'no verdict' : 'stall');
      if (failover(item, job, facts, reason)) {
        row.workerAlive = Boolean(row.workerPid) && typeof opts.isProcessAlive === 'function'
          ? Boolean(opts.isProcessAlive(row.workerPid))
          : Boolean(row.workerPid);
        markProgress(row, facts);
        refreshActivity(row, facts);
      } else {
        if (row.status !== 'checkpointed') applyCheckpoint(id, item, job, facts, reason);
        return row;
      }
    }
    row.status = 'watching';
    const gitBit = facts.git ? ` git ${facts.head || 'yes'}` : '';
    const crew = row.dispatch.length > 1 ? ` Dispatch: ${row.dispatch.map(part => part.label).join(' + ')}.` : '';
    const proc = row.workerPid
      ? ` Worker process ${row.workerPid}${row.workerAlive ? ' is running' : ' stopped'}.`
      : '';
    const activity = row.workerActivity ? ` ${row.workerActivity}` : '';
    row.orchestratorDoing = orchestratorDoing(row);
    row.doing = `${row.orchestratorDoing} ${modelName} on ${item.project.name} · ${job.title}.${proc}${activity} Inspected ${facts.fileCount} top-level names${gitBit}.${crew}`;
    row.waitingFor = row.workerActivity || (row.workerAlive
      ? 'Worker process, result file, project files'
      : 'A result file with STATUS: COMPLETE');
    row.next = row.workerAlive
      ? 'Keep watching the worker. Stall switches to the next model.'
      : (row.workerPid ? 'Worker process stopped. Switching if another model remains.' : 'Keep watching.');
    row.workerLabel = row.dispatch.length > 1 ? row.dispatch.map(part => part.label).join(' + ') : modelName;
    return row;
  }

  let shuttingDown = false;
  function settleCompletedAttempt(row, projectId, job) {
    row.workerAlive = false;
    for (const part of row.dispatch || []) if (part) part.alive = false;
    row.monitoring = { ...row.monitoring, alive: 0 };
    const files = (row.dispatch || []).map(part => part && part.resultPath).filter(Boolean);
    if (!files.length && row.resultPath) files.push(row.resultPath);
    // Historical UI state alone is insufficient evidence to close a claim.
    if (!files.length || !files.every(file => resultStatus(file) === 'COMPLETE')) return;
    const active = attempts.getActiveAttempt({ projectId, taskId: job.id });
    if (active && active.id === row.attemptId) attempts.closeAttempt({ attemptId: active.id, reason: 'complete' });
  }

  function refreshRepositoryMetadata(plan, projectId) {
    // Refresh metadata and inspection refs without merging or overwriting source files.
    for (const item of notebookProjects(plan).filter(item => (!projectId || item.project.id === projectId) && item.project.github)) {
      const row = entry(item.project.id);
      const checked = Date.parse(row.repository?.checkedAt || '');
      if (repositoryPending.has(item.project.id) || Number.isFinite(checked) && Date.now() - checked < (opts.repositoryPollMs ?? 300000)) continue;
      const work = Promise.resolve().then(() => readRepository(item.project)).then(repository => {
        if (shuttingDown) return;
        row.repository = repository;
        if (item.project.folder) row.facts = inspect(item.project.folder);
        persist();
      }).catch(error => {
        row.repository = { folder: item.project.folder || null, github: item.project.github, checkedAt: now(), error: 'Repository refresh failed.', comparison: { status: 'unknown', ahead: null, behind: null } };
      }).finally(() => repositoryPending.delete(item.project.id));
      repositoryPending.set(item.project.id, work);
    }
  }

  async function tick(projectId) {
    // A model left out after a failed call is tried again after a few minutes.
    for (const model of models) if (availableAgain(model, Date.parse(now()))) Object.assign(model, { available: true, unavailableReason: null, unavailableAt: null });
    await refreshPlans(false);
    let plan = await opts.readPlan();
    rememberStartup(plan);
    refreshRepositoryMetadata(plan, projectId);
    if (!shuttingDown) for (const item of notebookProjects(plan).filter(item => !projectId || item.project.id === projectId)) inTeam(item.project.id, () => decide(item));
    refreshPhase2Research(plan, !shuttingDown, projectId);
    refreshResearch();
    if (typeof opts.completeTasks === 'function') {
      const completed = notebookProjects(plan).filter(item => !projectId || item.project.id === projectId).flatMap(item => {
        const row = entry(item.project.id);
        const job = (item.tasks || []).find(task => task.status === 'running' && task.id === row.jobId);
        const files = (row.dispatch || []).map(part => part && part.resultPath).filter(Boolean);
        if (!files.length && row.resultPath) files.push(row.resultPath);
        return row.status === 'complete' && job && row.jobFingerprint === jobFingerprint(job)
          && (job.executionVersion === 2 ? bridge.find(item.project.id, job.id)?.status === 'COMPLETE' : files.length && files.every(file => resultStatus(file) === 'COMPLETE'))
          ? [{ projectId: item.project.id, taskId: job.id, fingerprint: row.jobFingerprint, attemptId: row.attemptId, megaTaskId: row.megaTaskId || null }] : [];
      });
      if (completed.length) plan = await opts.completeTasks(completed);
    }
    persist();
    return snapshot(plan, projectId);
  }

  async function setMode(mode) {
    store.mode = mode === 'auto' ? 'auto' : 'manual';
    persist();
    return tick();
  }

  // One project, one switch: Talk or Plan. Switching never touches running work.
  async function setChatMode(projectId, mode, options = {}) {
    const next = chatMode.normalize(mode);
    if (!next) return { ok: false, reason: 'Unknown chat mode.' };
    const plan = await opts.readPlan();
    if (!notebookProjects(plan).some(item => item.project.id === projectId)) return { ok: false, reason: 'project not found' };
    store.chatModes[projectId] = next;
    if (options.approval === 'manual') store.mode = 'manual';
    if (options.approval === 'auto') store.mode = 'auto';
    note(projectId, 'Chat mode is now ' + chatMode.label(next) + '.');
    persist();
    return { ok: true, chatMode: next, snapshot: await tick(projectId) };
  }

  // Authority lasts one session: a restart must never resume it silently.
  for (const settings of Object.values(store.autonomy)) {
    if (settings?.enabled && settings.sessionId !== sessionId) settings.enabled = false;
  }
  // Talk and Plan are saved; anything else (a former Auto, the reserved Pipeline) reads as Plan.
  store.chatModes = store.chatModes && typeof store.chatModes === 'object' && !Array.isArray(store.chatModes) ? store.chatModes : {};
  for (const [id, mode] of Object.entries(store.chatModes)) store.chatModes[id] = chatMode.persisted(mode);
  function chatModeOf(projectId) {
    const saved = projectId ? store.chatModes[projectId] : null;
    return saved === 'talk' || saved === 'plan' ? saved : chatMode.DEFAULT;
  }
  // One project, one saving mode. Changing it never stops work that is already running.
  async function setSavingMode(projectId, mode) {
    const next = savingMode.normalize(mode);
    if (!next) return { ok: false, reason: 'Unknown saving mode.' };
    const plan = await opts.readPlan();
    if (!notebookProjects(plan).some(item => item.project.id === projectId)) return { ok: false, reason: 'project not found' };
    store.savingModes ||= {};
    store.savingModes[projectId] = next;
    note(projectId, savingMode.changedSentence(next, 'en'));
    persist();
    return { ok: true, savingMode: next, snapshot: await tick(projectId) };
  }
  async function setModelWeight(modelId, weight) {
    const clearing = weight == null || weight === '' || weight === 'lineup';
    const next = clearing ? null : savingMode.teamWeight(weight);
    if (!clearing && !next) return { ok: false, reason: 'Unknown model weight.' };
    if (!roster().some(model => model.id === modelId)) return { ok: false, reason: 'Model not found.' };
    store.modelWeights ||= {};
    if (!next) delete store.modelWeights[modelId];
    else store.modelWeights[modelId] = next;
    persist();
    return { ok: true, modelId, weight: next };
  }
  store.savingModes = store.savingModes && typeof store.savingModes === 'object' && !Array.isArray(store.savingModes) ? store.savingModes : {};
  let savingRepaired = false;
  for (const [id, mode] of Object.entries(store.savingModes)) {
    const next = savingMode.persisted(mode);
    if (store.savingModes[id] !== next) savingRepaired = true;
    store.savingModes[id] = next;
  }
  store.modelWeights = store.modelWeights && typeof store.modelWeights === 'object' && !Array.isArray(store.modelWeights) ? store.modelWeights : {};
  for (const [id, weight] of Object.entries(store.modelWeights)) {
    const next = savingMode.teamWeight(weight);
    if (next) {
      if (store.modelWeights[id] !== next) savingRepaired = true;
      store.modelWeights[id] = next;
    } else {
      delete store.modelWeights[id];
      savingRepaired = true;
    }
  }
  // A damaged mode or weight is dropped before the next crash can save it back.
  if (savingRepaired) persist();
  async function setAutonomy(projectId, enabled) {
    const plan = await opts.readPlan();
    if (!notebookProjects(plan).some(item => item.project.id === projectId)) return { ok: false, reason: 'project not found' };
    store.autonomy[projectId] = enabled ? autonomy.createSettings(sessionId, now()) : { enabled: false };
    note(projectId, enabled ? 'Project autonomy enabled for this session.' : 'Project autonomy disabled.');
    persist();
    return { ok: true, snapshot: await tick(projectId) };
  }

  function stopAutonomy(projectId, settings, reason) {
    settings.stopReason = reason;
    note(projectId, 'Project autonomy stopped: ' + reason);
    persist();
  }
  async function askLeadDecision(projectId, item, settings, question, evalMegaTaskId = null) {
    if (typeof opts.askModel !== 'function') { stopAutonomy(projectId, settings, 'NO_LEAD_AVAILABLE'); return; }
    // One retry with a lead from another provider: a refusal, a timeout or an unreadable reply
    // from one model must not end autonomy while another eligible lead exists.
    let decision = null, failure = null, strictAgain = null;
    const tried = new Set();
    for (let round = 0; round < 3 && !decision; round += 1) {
      // An unreadable reply is asked again once, of the same lead, asking for the JSON object alone.
      let lead = strictAgain || leadModel();
      const ask = strictAgain ? autonomy.strictDecisionPrompt(question) : question;
      strictAgain = null;
      if (lead && tried.has(lead.id) && ask === question) {
        const used = new Set([...tried].map(id => roster().find(model => model.id === id)).filter(Boolean).map(model => model.providerId || model.provider));
        lead = roster().find(model => !tried.has(model.id) && !used.has(model.providerId || model.provider) && canOrchestrate(model) && !usagePolicy(model, plansLive).blocked && !planExhausted(plansLive, model.quotaPoolId || model.plan)) || null;
      }
      if (!lead) break;
      tried.add(lead.id);
      let spoken;
      try {
        spoken = await opts.askModel({ question: ask, model: lead, projectId, askKey: 'auto:' + projectId, folder: linkedWorkspace(item.project.folder), allowActions: false, state: attachWorkPlan(linkedWorkspace(item.project.folder), { name: item.project.name, goal: item.revisions.at(-1)?.direction, folder: item.project.folder }) });
      } catch (error) { failure = 'LEAD_FAILED: ' + error.message; continue; }
      const text = spoken && typeof spoken === 'object' ? spoken.answer : spoken;
      const refused = spoken?.failure ? refusals.refusalReason(text) : null;
      if (refused) { refusals.recordRefusal(store, lead.id, refused, now()); noteCredits(lead.id, text); note(projectId, `Lead ${lead.label || lead.id} refused work: ${refused}`); }
      decision = spoken?.failure ? null : autonomy.parseDecision(text);
      if (!decision) {
        failure = 'LEAD_UNCONFIRMED';
        note(projectId, `Lead ${lead.label || lead.id} gave no readable decision${spoken?.failure ? ' (' + spoken.failure + ')' : ''}.`);
        if (!spoken?.failure && ask === question) strictAgain = lead;
      }
    }
    if (!decision) { stopAutonomy(projectId, settings, failure || 'NO_LEAD_AVAILABLE'); return; }
    if (decision.summary && evalMegaTaskId) {
      try {
        const mega = bridge.target(projectId, evalMegaTaskId);
        if (mega) mega.leadSummary = decision.summary;
      } catch { /* ignore */ }
    }
    if (decision.assumptions.length) { settings.assumptions = [...settings.assumptions, ...decision.assumptions].slice(-50); note(projectId, 'Lead assumptions: ' + decision.assumptions.join('; ')); }
    if (decision.done) { stopAutonomy(projectId, settings, 'GOAL_REACHED'); return; }
    if (!decision.next) { persist(); return; }
    // Finished work the lead sends back again and again is a loop (job 52 on 2026-11-28: each round finished,
    // the review named more "acceptance evidence"; job 53 on 2026-11-29 the same). After two finished works in a
    // row judged not done, the crew stops and asks the owner in Decisions; the answer starts it again.
    let finished = false;
    try { finished = Boolean(evalMegaTaskId) && String(bridge.target(projectId, evalMegaTaskId)?.status || '').toUpperCase() === 'COMPLETE'; } catch { finished = false; }
    settings.reviewRounds = finished ? (settings.reviewRounds || 0) + 1 : 0;
    if (settings.reviewRounds >= 2) {
      const decisions = store.execution && Array.isArray(store.execution.decisions) ? store.execution.decisions : null;
      if (decisions) decisions.push({ id: 'review-loop-' + evalMegaTaskId, kind: 'no-progress', projectId, megaTaskId: evalMegaTaskId, breaks: true, at: now(), answer: '',
        text: `The crew finished two works in a row and the lead sent each back as not done. It now asks: ${String(decision.next).slice(0, 400)} Accept the work as it is, or say what is really missing.`,
        suggestion: 'Accept the work as it is' });
      note(projectId, 'The lead sent finished work back twice in a row. Planwharf stopped and asks you in Decisions.');
      return stopAutonomy(projectId, settings, 'REVIEW_LOOP');
    }
    if (settings.approved.length >= autonomy.LIMITS.maxMegaTasks) { stopAutonomy(projectId, settings, 'MEGATASK_LIMIT'); return; }
    const prepared = typeof opts.prepareTask === 'function' ? await opts.prepareTask(projectId, decision.next, () => autonomyActive(projectId)) : { ok: false, reason: 'task preparation is unavailable' };
    if (!prepared?.ok) note(projectId, 'Autonomous next step was not prepared: ' + (prepared?.reason || 'unknown reason'));
    persist();
  }
  // The lead chooses the crew for a multi-slice MegaTask. Any failure keeps the proposal as it is.
  // The files of a project, for the lead to split the work by: git's list, or the top-level names.
  function projectFiles(folder) {
    const where = linkedWorkspace(folder);
    if (!where) return [];
    try {
      const listed = require('node:child_process').spawnSync('git', ['ls-files', '-z'], { cwd: where, encoding: 'utf8', windowsHide: true, timeout: 10000, maxBuffer: 16 * 1024 * 1024 });
      if (listed.status === 0) return listed.stdout.split('\0').filter(Boolean);
    } catch { /* not a git folder */ }
    // Not a git folder: its files a few levels down, without hidden folders and installed packages.
    const found = [];
    const walk = (relative, depth) => {
      let entries;
      try { entries = fs.readdirSync(path.join(where, relative), { withFileTypes: true }); } catch { return; }
      for (const entry of entries) {
        if (found.length >= 2000) return;
        if (entry.name.startsWith('.') || entry.name === 'node_modules') continue;
        const name = relative ? relative + '/' + entry.name : entry.name;
        if (entry.isDirectory()) { if (depth < 4) walk(name, depth + 1); else found.push(name + '/'); }
        else found.push(name);
      }
    };
    walk('', 0);
    return found;
  }
  // Before the work starts, the lead may split it into parts that run at the same time, each limited to
  // its files and given a model by its weight, then one check of the whole. A reply that breaks a rule
  // keeps the usual plan, and the lead then only picks the crew.
  async function planByLead(projectId, item, megaTaskId) {
    let mega;
    try { mega = bridge.paint(bridge.target(projectId, megaTaskId)); } catch { return false; }
    const lead = leadModel();
    const subs = mega.subTasks || [];
    if (!lead || typeof opts.askModel !== 'function' || !subs.length) return false;
    if (subs.some(sub => sub.type !== 'IMPLEMENTATION' || sub.goldModel)) { note(projectId, 'The work is not split: it has a Gold model or a step that is not a build.'); return false; }
    const usable = model => model.enabled && model.available !== false && model.providerEnabled !== false && model.capabilities?.canCode !== false && !usagePolicy(model, plansLive).blocked && !planExhausted(plansLive, model.quotaPoolId || model.plan);
    const tierName = model => ['premium', 'default', 'light'][leadTier(model)] || 'default';
    const describe = model => ({ id: model.id, label: model.label || model.id, provider: model.providerId || model.provider, tier: tierName(model), left: quotaLeft(model, plansLive) ?? undefined });
    // A model at or under the switch threshold would be moved off its part right away: the lead is not
    // offered it, unless no other model has the role.
    const settings = autoSwitch();
    const roomy = list => settings.enabled ? list.filter(model => !lowQuota(model, plansLive, limitFor)) : list;
    const mode = savingModeOf(projectId);
    const inMode = model => allowedBySavingMode(mode, model);
    const builders = roomy(roster().filter(model => usable(model) && inMode(model) && permitsAssignment(model, { type: 'IMPLEMENTATION', title: 'Implement', ...(mode === 'normal' ? {} : { savingMode: mode }) })));
    const verifiers = ableToVerify(roomy(roster().filter(model => usable(model) && inMode(model) && permitsAssignment(model, { type: 'IMPLEMENTATION', title: VERIFY_SLICE, ...(mode === 'normal' ? {} : { savingMode: mode }) }))));
    if (mode === 'ultra-safe' && verifiers.length) noteOnce(projectId, 'verify-light:' + mode, savingMode.verifyLightNote(mode));
    // With a single model that can build there is no crew to split the work among: no lead call.
    if (builders.length < 2 || !verifiers.length) { note(projectId, `The work is not split: ${builders.length < 2 ? 'fewer than two models can build now (roles, saving mode, quota limits)' : 'no model can verify now'}.`); return false; }
    const said = (store.asks || []).find(ask => ask && ask.projectId === projectId && !ask.diagnostic && typeof ask.answer === 'string' && ask.answer.trim())?.answer || '';
    // The lead sizes the work by what the goal points to: the sheets and plans it names are in the
    // question, and the project folder is open to the lead to read the rest.
    const goal = item.revisions.at(-1)?.direction || mega.goal;
    const files = projectFiles(item.project.folder);
    const folder = linkedWorkspace(item.project.folder);
    const documents = folder ? autonomy.readDocuments(folder, autonomy.namedDocuments([goal, mega.goal, mega.title, ...subs.map(sub => sub.detail || '')].filter(Boolean).join('\n'), files), file => fs.readFileSync(file, 'utf8')) : [];
    const question = autonomy.splitPrompt({ name: item.project.name, goal, builders: builders.map(describe), verifiers: verifiers.map(describe), files, said, documents });
    // An unusable reply is asked again once, saying what was wrong, before the work keeps one build step.
    const allowedIds = { builders: builders.map(model => model.id), verifiers: verifiers.map(model => model.id) };
    let split = null, problem = '';
    for (let round = 0; round < 2 && !split; round += 1) {
      const ask = round === 0 ? question : `${question}\n\nYour previous reply could not be used (${problem}). Reply with only the JSON object: every part needs a title, a detail, files (paths relative to the project folder, never absolute or with ..), dependsOn with indexes of earlier parts only, a size and a model.`;
      let spoken;
      try { spoken = await opts.askModel({ question: ask, model: lead, projectId, askKey: 'auto:' + projectId, folder, allowActions: false, state: attachWorkPlan(folder, { name: item.project.name }) }); }
      catch (error) { problem = 'the lead call failed: ' + error.message; continue; }
      const text = spoken && typeof spoken === 'object' ? spoken.answer : spoken;
      if (spoken?.failure) {
        const refused = refusals.refusalReason(text);
        if (refused) { refusals.recordRefusal(store, lead.id, refused, now()); noteCredits(lead.id, text); }
        problem = 'the lead could not answer: ' + String(spoken.failure).slice(0, 200);
        break;
      }
      split = autonomy.parseSplit(text, allowedIds);
      if (!split) problem = /"parts"\s*:/.test(String(text || '')) ? 'a part broke a rule' : 'no JSON object with parts';
    }
    if (!split) { note(projectId, `The lead did not split the work in a usable way (${problem}); it keeps one build step.`); return false; }
    // Light parts on light models: the strong ones and their quota stay for the heavy work.
    const weighed = autonomy.fitWeights(split.parts, builders.map(describe));
    // Then no model and no company takes more than its share while others have room.
    const spread = autonomy.spreadParts(weighed.parts, builders.map(describe));
    const fitted = { parts: spread.parts, moved: [...weighed.moved.filter(move => !spread.moved.some(other => other.title === move.title)), ...spread.moved.map(move => ({ ...move, from: weighed.moved.find(other => other.title === move.title)?.from ?? move.from }))] };
    split.parts = fitted.parts;
    const label = id => roster().find(model => model.id === id)?.label || id;
    for (const move of fitted.moved) note(projectId, move.spread && move.from ? `Planwharf moved "${move.title}" from ${label(move.from)} to ${label(move.to)}: spreading the parts over models and companies.` : move.from ? `Planwharf moved "${move.title}" from ${label(move.from)} to ${label(move.to)}: ${move.size} part.` : `Planwharf gave "${move.title}" to ${label(move.to)}: the lead named a model that may not build it.`);
    // The chat says it too, in the line that announces the split.
    if (fitted.moved.length) split.why = `${split.why || ''} Planwharf gave lighter models the lighter parts: ${fitted.moved.map(move => `"${move.title}" to ${label(move.to)}`).join(', ')}.`.trim();
    // The check of the whole uses the same instructions as the usual verify step.
    const check = dispatchPlan([{ id: 'build' }, { id: 'check' }], { title: mega.title }, {})[1].slice;
    const several = split.parts.length > 1;
    const parts = [...split.parts.map(part => ({ modelId: part.model, slice: part.title, detail: part.detail, dependsOn: part.dependsOn, size: part.size, ...(part.line ? { leadLine: part.line } : {}), ...(several ? { scope: part.files } : {}) })),
      { modelId: split.verify, slice: check, detail: check, dependsOn: split.parts.map((_, index) => index) }];
    try { bridge.replan(projectId, megaTaskId, parts, split.why); return true; }
    catch (error) { note(projectId, 'The lead split was refused: ' + error.message); return false; }
  }

  async function assignByLead(projectId, item, megaTaskId) {
    let subs;
    try { subs = bridge.paint(bridge.target(projectId, megaTaskId)).subTasks || []; } catch { return; }
    const lead = leadModel();
    if (subs.length < 2 || !lead || typeof opts.askModel !== 'function') return;
    const usable = model => model.enabled && model.available !== false && model.providerEnabled !== false && model.capabilities?.canCode !== false && !usagePolicy(model, plansLive).blocked && !planExhausted(plansLive, model.quotaPoolId || model.plan);
    // A model under its quota limit would be moved off at once: it is offered only when no other model can take the step.
    const roomy = list => list.filter(model => !isLow(model));
    const mode = savingModeOf(projectId);
    const candidates = subs.map(sub => {
      const job = mode === 'normal' ? sub : { ...sub, savingMode: mode };
      const list = roomy(roster().filter(model => usable(model) && allowedBySavingMode(mode, model) && permitsAssignment(model, job)));
      return assignmentRole(sub) === 'verifier' ? ableToVerify(list) : list;
    });
    if (mode === 'ultra-safe' && subs.some(sub => assignmentRole(sub) === 'verifier') && candidates.some(list => list.length)) noteOnce(projectId, 'verify-light:' + mode, savingMode.verifyLightNote(mode));
    // With one allowed model per slice the user's roles already decide the crew: no lead call.
    if (candidates.some(list => !list.length) || candidates.every(list => list.length === 1)) return;
    // The lead's last answer in this project's chat, where it may have proposed the crew.
    const said = (store.asks || []).find(ask => ask && ask.projectId === projectId && !ask.diagnostic && typeof ask.answer === 'string' && ask.answer.trim())?.answer || '';
    const question = autonomy.assignmentPrompt({ name: item.project.name, said, goal: item.revisions.at(-1)?.direction, slices: subs.map(sub => sub.title), candidates: candidates.map(list => list.map(model => ({ id: model.id, label: model.label || model.id, provider: model.providerId || model.provider }))) });
    let spoken;
    try { spoken = await opts.askModel({ question, model: lead, projectId, askKey: 'auto:' + projectId, folder: linkedWorkspace(item.project.folder), allowActions: false, state: attachWorkPlan(linkedWorkspace(item.project.folder), { name: item.project.name }) }); } catch { return; }
    if (spoken?.failure) { const refused = refusals.refusalReason(spoken.answer); if (refused) { refusals.recordRefusal(store, lead.id, refused, now()); noteCredits(lead.id, spoken.answer); } note(projectId, 'Lead crew choice failed; keeping the proposed crew.'); return; }
    const choice = autonomy.parseAssignment(spoken && typeof spoken === 'object' ? spoken.answer : spoken, subs.length, candidates.map(list => list.map(model => model.id)));
    if (!choice) { note(projectId, 'Lead crew choice was unreadable; keeping the proposed crew.'); return; }
    try { bridge.reassign(projectId, megaTaskId, choice.assign, choice.why); } catch (error) { note(projectId, 'Lead crew choice was refused: ' + error.message); }
  }
  async function runAutonomyStep(row, view) {
    const projectId = row.id, settings = store.autonomy[projectId];
    const alerts = view.supervisor?.projects?.find(entry => entry.projectId === projectId)?.alerts || [];
    const step = autonomy.nextStep({ mode: store.mode, sessionId, settings, row, alerts, now: Date.parse(now()) });
    if (step.type === 'none') return;
    if (step.type === 'limit') return stopAutonomy(projectId, settings, step.reason);
    const exclusive = opts.runExclusive || (work => work());
    const plan = await opts.readPlan();
    const item = notebookProjects(plan).find(entry => entry.project.id === projectId);
    if (!item) return;
    if (step.type === 'start') {
      settings.started = true; persist();
      if (typeof opts.applyStart !== 'function') return stopAutonomy(projectId, settings, 'START_UNAVAILABLE');
      const started = await opts.applyStart(projectId, { timing: 'discretion', grillContext: 'Autonomous mode: no user interview. Decide open questions yourself and report your assumptions.' });
      if (!started?.ok) stopAutonomy(projectId, settings, 'START_FAILED: ' + (started?.reason || 'unknown reason'));
      return;
    }
    if (step.type === 'approve') {
      // A failed or blocked attempt is not progress. It does not use up the session cap, and three
      // in a row stop the session instead of burning it on the same closed gate.
      const failed = ['worker failure', 'blocked worker'].includes(row.checkpoint?.reason);
      if (failed) {
        settings.failed = (settings.failed || 0) + 1;
        if (settings.failed >= 3) {
          persist();
          note(projectId, 'Stopped. The same work failed three times. Planwharf will not keep retrying it.');
          return stopAutonomy(projectId, settings, 'REPEATED_FAILURE');
        }
      } else settings.failed = 0;
      if (!failed) settings.approved.push(step.megaTaskId);
      persist();
      // The lead splits the work if that helps; otherwise it only picks the crew of the usual plan.
      if (!(await planByLead(projectId, item, step.megaTaskId))) await assignByLead(projectId, item, step.megaTaskId);
      const approved = await exclusive(() => approve(projectId, step.megaTaskId, { actor: 'autonomy-setting' }));
      if (!approved?.ok) stopAutonomy(projectId, settings, 'APPROVAL_REFUSED: ' + (approved?.reason || 'unknown reason'));
      return;
    }
    const goal = item.revisions.at(-1)?.direction;
    if (step.type === 'continue') return continueAfterStop(projectId, item, settings, view, row, step.megaTaskId, goal);
    if (step.type === 'evaluate') {
      settings.evaluated.push(step.megaTaskId); persist();
      const results = (view.execution?.results || []).filter(result => result.megaTaskId === step.megaTaskId);
      const folder = linkedWorkspace(item.project.folder);
      let checks = null;
      try { checks = folder ? await projectChecks.runChecks(folder, { env: autonomy.pushGuardEnvironment() }) : null; } catch { checks = null; }
      if (checks) note(projectId, `Planwharf ran ${checks.label}: ${checks.timedOut ? 'timed out' : checks.exitCode === 0 ? 'passed' : 'failed, exit ' + checks.exitCode} in ${checks.seconds} s.`);
      // Clear evidence needs no lead call: two or more slices (build, then an independent check) all
      // complete without blockers, and a fresh passing test run. Anything less goes to the lead.
      if (autonomy.cleanFinish(results, checks)) {
        note(projectId, 'Goal accepted without a lead call: every slice finished without blockers and the fresh test run passed.');
        return stopAutonomy(projectId, settings, 'GOAL_REACHED');
      }
      return askLeadDecision(projectId, item, settings, autonomy.evaluationPrompt({ name: item.project.name, goal, results, checks }), step.megaTaskId);
    }
    settings.nudgedKeys.push(step.alert.key); settings.nudgeTimes = [...settings.nudgeTimes, now()].slice(-20); persist();
    note(projectId, 'Supervisor nudged the lead: ' + step.alert.title);
    return askLeadDecision(projectId, item, settings, autonomy.nudgePrompt({ name: item.project.name, goal, alert: step.alert }));
  }
  // Work that stopped part way goes back to the lead, which names the rest; the new work is split again.
  // A round with no file changed is no progress: after two in a row the crew stops and asks the owner
  // in Decisions what to do, instead of trying the same thing again.
  async function continueAfterStop(projectId, item, settings, view, row, megaTaskId, goal) {
    const before = { continued: settings.continued, stalls: settings.stalls };
    settings.continued = [...(settings.continued || []), megaTaskId].slice(-50);
    const results = (view.execution?.results || []).filter(result => result.megaTaskId === megaTaskId);
    const changed = results.some(result => Array.isArray(result.filesChanged) && result.filesChanged.length);
    // A round where no step finished is no progress either, whatever files changed (job 51: six steps, none
    // finished, round after round, each stopping on tests outside its own files).
    const finishedOne = results.some(result => result.status === 'COMPLETE');
    // The same step stopped for the same reason as last time is no progress, whatever other files changed.
    const subs = (view.execution?.subTasks || []).filter(sub => sub.megaTaskId === megaTaskId);
    const stop = results.filter(result => result.status !== 'COMPLETE').map(result => `${subs.find(sub => sub.id === result.subTaskId)?.title || ''}: ${String((result.blockers || [])[0] || result.summary || '').replace(/\(.*\)/g, '').slice(0, 200)}`).sort().join(' | ');
    const repeated = Boolean(stop) && stop === settings.lastStop;
    before.lastStop = settings.lastStop;
    settings.lastStop = stop;
    settings.stalls = changed && finishedOne && !repeated ? 0 : (settings.stalls || 0) + 1;
    persist();
    // An error on the way leaves the stop as it was, so the next try hears about it again.
    try { return await continueWith(); }
    catch (error) { settings.continued = before.continued; settings.stalls = before.stalls; settings.lastStop = before.lastStop; persist(); throw error; }
    async function continueWith() {
      const reason = row.checkpoint?.reason === 'worker failure' ? 'a step failed' : 'a step stopped blocked or part way';
      if (settings.stalls >= 2) {
        const blocker = results.flatMap(result => result.blockers || []).map(String).find(Boolean) || results.at(-1)?.summary || 'no result was recorded';
        const decisions = store.execution && Array.isArray(store.execution.decisions) ? store.execution.decisions : null;
        if (decisions) decisions.push({ id: 'no-progress-' + megaTaskId, kind: 'no-progress', projectId, megaTaskId, breaks: true, at: now(), answer: '',
          text: `The crew made no progress twice in a row (no step finished, no file changed, or the same step stopped for the same reason). Last blocker: ${String(blocker).slice(0, 400)} How should it continue?`,
          suggestion: 'Continue: split the remaining work into smaller parts and try other models' });
        note(projectId, 'The crew made no progress twice in a row. Planwharf stopped and asks you in Decisions how to continue.');
        return stopAutonomy(projectId, settings, 'NO_PROGRESS');
      }
      note(projectId, `The work stopped before the goal was met (${reason}). The lead names the rest and the crew continues.`);
      return askLeadDecision(projectId, item, settings, autonomy.continuePrompt({ name: item.project.name, goal, results, reason }), megaTaskId);
    }
  }
  // Each project takes its own steps: a lead decision for one project (which can outlast several
  // monitoring intervals) never holds up another. A project still busy with its last step is skipped.
  const autonomyBusy = new Set();
  // Why a step has no model to start on: waiting for quota (it starts by itself later) or a problem the user must fix.
  function explainNoWorker(worker, sub) {
    const title = sub?.title ? `"${String(sub.title).slice(0, 80)}"` : 'this step';
    const role = { worker: 'Build', verifier: 'Verify', reviewer: 'Review' }[assignmentRole(sub)] || 'Build';
    // A Gold step uses exactly the model the user chose: it never waits for, or switches to, another one.
    const mode = stepSavingMode(projectOfSub(sub), sub, false);
    const projectId = projectOfSub(sub);
    if (sub?.goldModel && assignmentRole(sub) === 'worker') {
      if (mode !== 'normal' && worker && !allowedBySavingMode(mode, worker)) {
        const message = `Stopped: ${savingMode.label(mode)} leaves out the Gold model ${worker.label || worker.id} on ${title}. A Gold step never switches model. Change the saving mode, or turn Gold off.`;
        noteOnce(projectId, 'gold:' + (sub.id || '') + ':' + mode, message);
        return { waiting: false, message };
      }
      return { waiting: false, message: `The Gold model ${worker?.label || sub.goldModel.id || sub.assignedModelId} cannot take ${title}: it is disabled or under its quota threshold, and a Gold step never switches model. Wait for its quota, or turn Gold off.` };
    }
    const job = mode === 'normal' ? sub : { ...sub, savingMode: mode };
    const crew = roster().filter(model => model.enabled && model.available !== false && model.providerEnabled !== false && permitsAssignment(model, sub) && (sub?.type === 'AUDIT' || model.capabilities?.canCode !== false));
    const allowed = crew.filter(model => allowedBySavingMode(mode, model) && permitsAssignment(model, job));
    if (!allowed.length) {
      if (mode !== 'normal' && crew.length) {
        const leftOut = crew.filter(model => !allowedBySavingMode(mode, model)).map(model => model.label || model.id);
        const underLimit = crew.filter(model => allowedBySavingMode(mode, model) && (isLow(model) || usagePolicy(model, plansLive).blocked)).map(model => model.label || model.id);
        const message = savingMode.blockedReason({ mode, title: sub?.title, role, leftOut, underLimit });
        noteOnce(projectId, 'blocked:' + (sub?.id || '') + ':' + mode, message);
        return { waiting: false, message };
      }
      return { waiting: false, message: `No model in your crew can take ${title}: give a model the ${role} role in Team, or choose one in the step's menu.` };
    }
    const settings = autoSwitch();
    const unread = allowed.filter(model => quotaLeft(model, plansLive) === null && usagePolicy(model, plansLive).state === 'unread');
    const low = allowed.filter(model => lowQuota(model, plansLive, limitFor) || usagePolicy(model, plansLive).blocked);
    if (low.length + unread.length < allowed.length) return { waiting: false, message: `Could not start ${title} on ${worker?.label || sub?.assignedModelId || 'its model'}. Choose another model in the step's menu.` };
    const resetOf = model => {
      const plan = plansLive.find(item => item && item.id === (model.quotaPoolId || model.plan));
      const times = [plan?.resetAt, ...(plan?.windows || []).map(window => window?.resetAt)].map(value => Date.parse(value)).filter(value => Number.isFinite(value) && value > Date.now());
      if (!times.length) return '';
      const at = new Date(Math.min(...times));
      return at - Date.now() < 86400000 ? `, back at ${at.toISOString().slice(11, 16)} UTC` : `, back on ${at.toISOString().slice(0, 10)}`;
    };
    const parts = allowed.map(model => { const left = quotaLeft(model, plansLive); return `${model.label || model.id} ${left === null ? 'quota not read yet' : left + '% left'}${resetOf(model)}`; });
    const leftOut = mode === 'normal' ? [] : crew.filter(model => !allowedBySavingMode(mode, model)).map(model => model.label || model.id);
    const aside = leftOut.length ? ` ${savingMode.label(mode)} leaves out ${leftOut.join(', ')}.` : '';
    return { waiting: true, message: `Waiting for quota: ${parts.join('; ')}.${aside} The step starts by itself as soon as a model of your crew has quota above its limit, or when you add one in Team.` };
  }

  // The general quota limit: 35% left on the 5-hour window and on the weekly one, unless the user set
  // other values. An old saved single threshold (other than the former 20% default) applies to both.
  function autoSwitch() {
    const saved = store.autoSwitch && typeof store.autoSwitch === 'object' ? store.autoSwitch : {};
    const legacy = Number.isFinite(saved.thresholdPercent) && saved.thresholdPercent !== 20 && !Number.isFinite(saved.fiveHourPercent) ? saved.thresholdPercent : null;
    const fiveHourPercent = Number.isFinite(saved.fiveHourPercent) ? saved.fiveHourPercent : legacy ?? AUTO_SWITCH_DEFAULT.fiveHourPercent;
    const weeklyPercent = Number.isFinite(saved.weeklyPercent) ? saved.weeklyPercent : legacy ?? AUTO_SWITCH_DEFAULT.weeklyPercent;
    return { enabled: saved.enabled !== false, fiveHourPercent, weeklyPercent, thresholdPercent: Math.max(fiveHourPercent, weeklyPercent) };
  }
  function setAutoSwitch(input = {}) {
    const current = autoSwitch();
    const next = { enabled: current.enabled, fiveHourPercent: current.fiveHourPercent, weeklyPercent: current.weeklyPercent };
    if (typeof input.enabled === 'boolean') next.enabled = input.enabled;
    for (const [key, targets] of [['thresholdPercent', ['fiveHourPercent', 'weeklyPercent']], ['fiveHourPercent', ['fiveHourPercent']], ['weeklyPercent', ['weeklyPercent']]]) {
      if (input[key] === undefined) continue;
      const value = Number(input[key]);
      if (!Number.isFinite(value) || value < 0 || value > 90) return { ok: false, reason: 'The threshold must be between 0 and 90.' };
      for (const target of targets) next[target] = Math.round(value);
    }
    store.autoSwitch = next; persist();
    return { ok: true, autoSwitch: autoSwitch() };
  }
  // Each model follows the general limit unless the user gave it its own, or no limit at all.
  // A model's limit: its own, else its company's (its quota pool, such as claude or chatgpt), else the general one.
  function limitFor(model) {
    const own = store.quotaLimits && model ? store.quotaLimits[model.id] : null;
    const pool = model ? model.quotaPoolId || model.plan : null;
    const companyPool = model?.companyPoolId || pool;
    const company = store.poolLimits && companyPool ? store.poolLimits[companyPool] : null;
    const general = autoSwitch();
    if (own?.none === true || !own && company?.none === true) return quotaLimit({ none: true });
    const pick = key => Number.isFinite(own?.[key]) ? own[key] : Number.isFinite(company?.[key]) ? company[key] : general[key];
    return quotaLimit({ fiveHourPercent: pick('fiveHourPercent'), weeklyPercent: pick('weeklyPercent') });
  }
  function limitSource(model) {
    if (store.quotaLimits && store.quotaLimits[model.id]) return 'model';
    const pool = model.companyPoolId || model.quotaPoolId || model.plan;
    return store.poolLimits && pool && store.poolLimits[pool] ? 'company' : 'general';
  }
  function limitText(model) {
    const limit = limitFor(model);
    return limit.none ? 'no limit' : limit.fiveHourPercent === limit.weeklyPercent ? `${limit.fiveHourPercent}%` : `${limit.fiveHourPercent}% on 5 hours, ${limit.weeklyPercent}% on the week`;
  }
  function isLow(model) { return autoSwitch().enabled && lowQuota(model, plansLive, limitFor); }
  // input.pool sets the limit of a whole company (every model of that quota pool); otherwise of model id.
  function setQuotaLimit(id, input = {}) {
    const pool = typeof input.pool === 'string' ? input.pool : null;
    if (pool ? !roster().some(model => (model.quotaPoolId || model.plan) === pool) : !roster().some(model => model.id === id)) return { ok: false, reason: pool ? 'Unknown company.' : 'Unknown model.' };
    const key = pool ? 'poolLimits' : 'quotaLimits', name = pool || id;
    store[key] = store[key] && typeof store[key] === 'object' ? store[key] : {};
    if (input.reset === true) delete store[key][name];
    else if (input.none === true) store[key][name] = { none: true };
    else {
      const own = {};
      for (const field of ['fiveHourPercent', 'weeklyPercent']) {
        if (input[field] === undefined) continue;
        const value = Number(input[field]);
        if (!Number.isFinite(value) || value < 0 || value > 90) return { ok: false, reason: 'The threshold must be between 0 and 90.' };
        own[field] = Math.round(value);
      }
      if (!Object.keys(own).length) return { ok: false, reason: 'Give a threshold, no limit, or reset.' };
      store[key][name] = own;
    }
    persist();
    return { ok: true };
  }
  // While steps work, a model whose quota runs low hands its step to another model with the same role.
  let quotaWatchRunning = false;
  const quotaSwitchedAt = new Map();
  // Same order as a quota switch: another company first, quota that is read before quota that is not, then the most left above the limit.
  function bestAboveQuota(step, models) {
    const mode = stepSavingMode(projectOfSub(step.sub), step.sub, false);
    const fits = candidate => allowedBySavingMode(mode, candidate) && permitsAssignment(candidate, step.sub) && (step.sub.type === 'AUDIT' || candidate.capabilities?.canCode !== false) && !usagePolicy(candidate, plansLive).blocked;
    return models
      .filter(model => model.id !== step.modelId && model.enabled && model.available !== false && model.providerEnabled !== false && fits(model))
      .map(model => ({ model, left: quotaLeft(model, plansLive) }))
      .filter(item => !lowQuota(item.model, plansLive, limitFor))
      .map(item => ({ ...item, shared: (step.avoidProviders || []).includes(item.model.providerId || item.model.provider) }))
      .sort((a, b) => (a.shared - b.shared) || ((a.left === null) - (b.left === null)) || ((b.left ?? 0) - (a.left ?? 0)))[0]?.model || null;
  }
  async function quotaWatchTick() {
    const settings = autoSwitch();
    if (!settings.enabled || quotaWatchRunning || shuttingDown) return;
    quotaWatchRunning = true;
    try {
      const view = snapshot(await opts.readPlan());
      const busy = view.projects.filter(row => String(row.megaTask?.status || '').toUpperCase() === 'RUNNING' && (row.subTasks || []).some(sub => sub.status === 'RUNNING' || sub.status === 'PENDING'));
      if (!busy.length) return;
      await refreshPlans(false);
      for (const row of busy) {
        // Roles belong to this project's team. The shared team is a different crew.
        await inTeam(row.id, async () => {
          const models = roster();
          const running = (row.subTasks || []).filter(sub => sub.status === 'RUNNING' && sub.type !== 'RESEARCH' && !sub.goldModel && Date.now() - (quotaSwitchedAt.get(sub.id) || 0) > 10 * 60000)
            .map(sub => ({ subTaskId: sub.id, modelId: sub.assignedModelId, sub,
              // The companies of the work's other steps: the switch avoids them when it can.
              avoidProviders: (row.subTasks || []).filter(other => other.id !== sub.id).map(other => { const used = models.find(model => model.id === other.assignedModelId); return used?.providerId || used?.provider || other.provider; }).filter(Boolean) }));
          const eligible = (candidate, step) => {
            const mode = stepSavingMode(row.id, step.sub, false);
            const job = mode === 'normal' ? step.sub : { ...step.sub, savingMode: mode };
            return allowedBySavingMode(mode, candidate) && permitsAssignment(candidate, job) && (step.sub.type === 'AUDIT' || candidate.capabilities?.canCode !== false) && !usagePolicy(candidate, plansLive).blocked;
          };
          const switches = quotaSwitches({ running, models, plans: plansLive, thresholdPercent: limitFor, eligible });
          // A step still waiting its turn (Verify, usually) moves too, so it never starts on a model under its
          // limit and the card shows who will really do it. With nobody above the limit it stays and waits.
          const waiting = (row.subTasks || []).filter(sub => sub.status === 'PENDING' && sub.type !== 'RESEARCH' && !sub.goldModel && Date.now() - (quotaSwitchedAt.get(sub.id) || 0) > 10 * 60000)
            .map(sub => ({ subTaskId: sub.id, modelId: sub.assignedModelId, sub,
              avoidProviders: (row.subTasks || []).filter(other => other.id !== sub.id).map(other => { const used = models.find(model => model.id === other.assignedModelId); return used?.providerId || used?.provider || other.provider; }).filter(Boolean) }));
          const waitingSwitches = quotaSwitches({ running: waiting, models, plans: plansLive, thresholdPercent: limitFor,
            eligible: (candidate, step) => eligible(candidate, step) && (assignmentRole(step.sub) !== 'verifier' || ableToVerify([candidate]).length > 0) });
          const switched = new Set(switches.map(change => change.subTaskId));
          // A step on a model under its limit that nobody can take over: the work stops, and the chat says why
          // each other model cannot take the step, so the owner can check it.
          const stuck = [];
          for (const step of running) {
            if (switched.has(step.subTaskId)) continue;
            const current = models.find(model => model.id === step.modelId);
            if (!current || !isLow(current)) continue;
            const role = { worker: 'Build', verifier: 'Verify', reviewer: 'Review' }[assignmentRole(step.sub)] || 'Build';
            const stepMode = stepSavingMode(row.id, step.sub, false);
            const others = models.filter(model => model.id !== current.id && model.enabled && model.available !== false && model.providerEnabled !== false);
            const why = others.map(model => {
              const policy = usagePolicy(model, plansLive);
              const reason = !allowedBySavingMode(stepMode, model) ? `left out by ${savingMode.label(stepMode)}` : !permitsAssignment(model, step.sub) ? `no ${role} role in this project` : policy.blocked ? (policy.reason || 'its quota rule blocks it')
                : isLow(model) ? 'under its limit' : !eligible(model, step) ? 'cannot do this step' : '';
              return reason ? `${model.label || model.id}: ${reason}` : '';
            }).filter(Boolean).slice(0, 8);
            stuck.push(`${current.label || current.id} is under its quota limit on ${role} and no other model can take the step${why.length ? ' (' + why.join('; ') + ')' : ''}`);
          }
          if (stuck.length) {
            const text = `Stopped: ${stuck.join('. ')}. Resume when quota is back, or give the role to a model above its limit in Team.`;
            try { bridge.event(row.id, 'QUOTA_STOPPED', text, { megaTaskId: row.megaTaskId }); } catch { /* the note keeps it */ }
            note(row.id, text);
            await stop(row.id, row.megaTaskId);
            return;
          }
          // The user removed this model from the step's role in Team. Quota can still be fine; the step still moves.
          const lostRole = [];
          for (const step of running) {
            if (switched.has(step.subTaskId)) continue;
            const current = models.find(model => model.id === step.modelId);
            if (current && permitsAssignment(current, step.sub)) continue;
            const best = bestAboveQuota(step, models);
            if (best) lostRole.push({ subTaskId: step.subTaskId, fromModelId: step.modelId, toModelId: best.id, sub: step.sub });
          }
          const apply = (change, why) => {
            quotaSwitchedAt.set(change.subTaskId, Date.now());
            const from = models.find(model => model.id === change.fromModelId), to = models.find(model => model.id === change.toModelId);
            try {
              bridge.reassignRemaining(row.id, row.megaTaskId, { [change.subTaskId]: change.toModelId }, why, 'auto');
              note(row.id, `Switched ${from?.label || change.fromModelId} to ${to?.label || change.toModelId}: ${why}`);
            } catch (error) { note(row.id, 'Automatic model switch failed: ' + error.message); }
          };
          for (const change of switches) {
            const from = models.find(model => model.id === change.fromModelId);
            apply(change, `Quota of ${from?.label || change.fromModelId} is at ${change.leftPercent}% (switch at ${limitText(from)}).`);
          }
          for (const change of waitingSwitches) {
            const from = models.find(model => model.id === change.fromModelId);
            apply(change, `Quota of ${from?.label || change.fromModelId} is at ${change.leftPercent}% (switch at ${limitText(from)}), before this step starts.`);
          }
          for (const change of lostRole) {
            const from = models.find(model => model.id === change.fromModelId);
            apply(change, `${from?.label || change.fromModelId} no longer has the ${{ worker: 'Build', verifier: 'Verify', reviewer: 'Review' }[assignmentRole(change.sub)] || 'Build'} role in this project's team.`);
          }
        });
      }
      persist();
    } finally { quotaWatchRunning = false; }
  }

  async function autonomyTick() {
    if (shuttingDown || !Object.values(store.autonomy).some(settings => settings?.enabled)) return;
    const view = snapshot(await opts.readPlan());
    const steps = [];
    for (const row of view.projects) {
      if (!store.autonomy[row.id]?.enabled || store.autonomy[row.id].preparing || autonomyBusy.has(row.id)) continue;
      autonomyBusy.add(row.id);
      steps.push((async () => {
        try { await inTeam(row.id, () => runAutonomyStep(row, view)); if (store.autonomy[row.id]?.errors) { store.autonomy[row.id].errors = 0; persist(); } }
        catch (error) {
          // One error does not end the crew: it is shown and the step is tried again. Three in a row stop it.
          const settings = store.autonomy[row.id];
          settings.errors = (settings.errors || 0) + 1;
          if (settings.errors >= 3) stopAutonomy(row.id, settings, 'AUTONOMY_ERROR: ' + error.message);
          else { note(row.id, `Planwharf met an error and tries again: ${error.message}`); persist(); }
        }
        finally { autonomyBusy.delete(row.id); }
      })());
    }
    await Promise.all(steps);
  }

  async function setGrillPropose(enabled, kind) {
    store.grillPropose = enabled !== false;
    if (!store.grillPropose) store.grillKind = 'off';
    else if (kind === 'docs' || kind === 'me') store.grillKind = kind;
    else if (store.grillKind === 'off' || !store.grillKind) store.grillKind = 'me';
    persist();
    return tick();
  }

  async function skipGrill(projectId) {
    if (typeof projectId !== 'string' || !projectId.trim()) return { ok: false, reason: 'project not found' };
    const plan = await opts.readPlan();
    const item = notebookProjects(plan).find(row => row.project.id === projectId);
    if (!item) return { ok: false, reason: 'project not found' };
    const row = entry(projectId);
    row.grillSkipped = true;
    row.grillAsked = true;
    note(projectId, 'Skipped grill proposal for this project.');
    persist();
    return { ok: true, snapshot: await tick() };
  }

  function docsFor(folder) {
    return collectDocs(inspect(folder));
  }

  async function runOrder(order) {
    if (!order || !order.action) return { ok: false, reason: 'invalid order' };
    if (order.action === 'quota') { await refreshPlans(); return { ok: true, snapshot: snapshot(await opts.readPlan()) }; }
    if (order.action === 'state') return { ok: true, snapshot: snapshot(await opts.readPlan()) };
    if (order.action === 'endGrill') return { ok: true, snapshot: snapshot(await opts.readPlan(), order.projectId) };
    if (order.action === 'model') return setModelEnabled(order.id, order.enabled);
    if (order.action === 'lead') return setOrchestrator(order.id);
    if (order.action === 'reject') return { ok: false, reason: 'Pipeline is not available.' };
    if (order.action === 'saving-mode') {
      if (!order.projectId) return { ok: false, reason: 'project not found' };
      return setSavingMode(order.projectId, order.savingMode);
    }
    if (order.action === 'mode') {
      if (order.chatMode && order.projectId) {
        const set = await setChatMode(order.projectId, order.chatMode, { approval: order.mode === 'auto' ? 'auto' : order.mode === 'manual' ? 'manual' : null });
        return set.ok ? set : { ok: false, reason: set.reason, snapshot: await tick() };
      }
      const snapshot = await setMode(order.mode === 'auto' ? 'auto' : 'manual');
      return { ok: true, snapshot };
    }
    if (order.action === 'grillPropose') {
      const snapshot = await setGrillPropose(order.enabled, order.kind);
      return { ok: true, snapshot };
    }
    if (!order.projectId) return { ok: false, reason: 'project not found' };
    if (order.action === 'stop') return stop(order.projectId);
    if (order.action === 'resume') return resume(order.projectId);
    if (order.action === 'approve') return approve(order.projectId, order.megaTaskId);
    if (order.action === 'skip') {
      if (typeof opts.applySkip === 'function') return opts.applySkip(order.projectId);
      return skipGrill(order.projectId);
    }
    if (order.action === 'start') {
      if (typeof opts.applyStart === 'function') return opts.applyStart(order.projectId, { timing: 'discretion', ...(order.goldModel ? { goldModel: order.goldModel } : {}), ...(order.grillContext ? { grillContext: order.grillContext } : {}) });
      const prepared = await startAutoTask(order.projectId, { timing: 'discretion', ...(order.goldModel ? { goldModel: order.goldModel } : {}), ...(order.grillContext ? { grillContext: order.grillContext } : {}) });
      return { ...prepared, snapshot: prepared.snapshot || await tick() };
    }
    if (order.action === 'watching') {
      return { ok: true, snapshot: await tick() };
    }
    return { ok: false, reason: 'unknown order' };
  }

  async function finishCancelled(chatKey) {
    if (chatKey !== undefined) delete thinkingByKey[chatKey];
    return {
      ok: true,
      cancelled: true,
      asks: clone(store.asks || []),
      snapshot: await tick()
    };
  }

  // Stops the chat reply in one project; the lead keeps working for every other project.
  // Without a project, every chat reply in flight stops (autonomy decisions keep going).
  async function abortAsk(projectId) {
    const keys = typeof projectId === 'string' && projectId ? [projectId] : Object.keys(thinkingByKey);
    let aborted = false;
    for (const chatKey of keys) {
      newAskToken(chatKey);
      const live = thinkingByKey[chatKey] || null;
      delete thinkingByKey[chatKey];
      if (typeof opts.abortAsk === 'function') {
        try { opts.abortAsk('chat:' + chatKey); } catch (_) {}
      }
      if (live) aborted = true;
      recordStopped(live);
    }
    return { ok: true, aborted, asks: clone(store.asks || []), snapshot: await tick() };
  }
  function recordStopped(live) {
    if (live && live.question) {
      const lead = leadModel();
      const started = live.startedAt ? Date.parse(live.startedAt) : NaN;
      const item = {
        at: now(),
        question: live.question,
        answer: 'Stopped.',
        thinking: live.thinking || null,
        ms: Number.isFinite(live.ms) ? live.ms : (Number.isFinite(started) ? Date.now() - started : null),
        projectId: live.projectId || null,
        chatSessionId: live.chatSessionId || null,
        sessionId,
        orchestratorId: lead ? lead.id : null,
        order: 'abort'
      };
      store.asks = [item, ...(Array.isArray(store.asks) ? store.asks : [])];
      persist();
    }
  }

  async function ask(question, projectId, chatSessionId, requestMode = 'default', requestedGrillKind = null) {
    if (typeof projectId === 'string' && projectId && teamScope.getStore() !== projectId) return inTeam(projectId, () => ask(question, projectId, chatSessionId, requestMode, requestedGrillKind));
    if (requestedGrillKind !== null && !['me', 'docs'].includes(requestedGrillKind)) return { ok: false, reason: 'Invalid Grill kind.' };
    if (!['default', 'gold'].includes(requestMode)) return { ok: false, reason: 'Invalid request mode.' };
    const selectedGold = requestMode === 'gold' ? roster().find(model => model.id === store.goldModelId) : null;
    if (requestMode === 'gold' && (!selectedGold || !selectedGold.enabled || selectedGold.available === false || selectedGold.providerEnabled === false || !permitsAssignment(selectedGold, {}))) return { ok: false, reason: 'Choose an available Gold model with the Worker role enabled. No substitute will be used.' };
    const goldModel = selectedGold ? { id: selectedGold.id, provider: selectedGold.providerId || selectedGold.provider, cli: selectedGold.cli } : null;
    const q = String(question || '').trim();
    if (!q) return { ok: false, reason: 'empty question' };
    if (Buffer.byteLength(q, 'utf8') > 1024 * 1024) return { ok: false, reason: 'message too long (maximum 1 MiB)' };
    const chatKey = projectId || store.selectedProjectId || '';
    const token = newAskToken(chatKey);
    const askedAt = Date.now();
    await refreshPlans(false);
    let snap = snapshot(await opts.readPlan(), projectId || store.selectedProjectId);
    if (projectId === undefined && store.selectedProjectId) projectId = store.selectedProjectId;
    if (projectId !== undefined && !(snap.projects || []).some(row => row.id === projectId)) return { ok: false, reason: 'Selected project no longer exists. Select a project before sending.' };
    const mentionedProjects = (snap.projects || []).filter(row => [row.id, row.name].some(name => name && q.toLowerCase().includes(name.toLowerCase())));
    const explicitlyNamedCommand = mentionedProjects.find(row => [row.id, row.name].some(name => {
      const escaped = name.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
      return new RegExp(`^(?:start|stop|resume|approve(?: run)?|avvia|ferma|riprendi|approva)\\s+${escaped}[.!?]*$`, 'i').test(q);
    }));
    if (opts.phase2 && explicitlyNamedCommand && !projectId) projectId = explicitlyNamedCommand.id;
    if (projectId && mentionedProjects.some(row => row.id !== projectId)) return { ok: false, reason: 'Message names a different project from the selected recipient. Select the intended project before sending.' };
    if (!projectId && mentionedProjects.length > 1) return { ok: false, reason: 'Message names multiple projects. Select the intended recipient.' };
    if (!askCurrent(token)) return finishCancelled(chatKey);
    const contextProjectId = projectId || (mentionedProjects.length === 1 ? mentionedProjects[0].id : null);
    // Project and chat are independent boundaries; a reused chat ID never grants
    // access to another project's discussion or legacy unscoped records.
    const conversation = store.asks.filter(item =>
      (!contextProjectId || item.projectId === contextProjectId)
      && (!chatSessionId || item.chatSessionId === chatSessionId && (contextProjectId || item.projectId == null)));
    const typedGrill = /^grill me[.!?]*$/i.test(q) ? 'me' : /^grill with (?:the )?docs[.!?]*$/i.test(q) ? 'docs' : null;
    const previousGrill = conversation.find(turn => turn.projectId === projectId)?.grillKind || null;
    const requestedGrill = requestedGrillKind || typedGrill;
    const preliminaryOrder = requestedGrill ? null : /^(?:stop|finish|end) grill(?:ing)?[.!?]*$/i.test(q) ? { action: 'endGrill', projectId } : parseOrder(q, snap, projectId);
    const grillKind = requestedGrill || (!preliminaryOrder ? previousGrill : null);
    if (grillKind && !pickAskedProject(snap, projectId, q)) return { ok: false, reason: 'Select the project before starting Grill.' };
    const researchRequested = !grillKind && researchIntent(q, conversation);
    if (researchRequested && !pickAskedProject(snap, projectId, q)) return { ok: false, reason: 'Select a project or name it explicitly before dispatching research.' };
    const statusKind = /^(?:quota(?: remaining)?|remaining quota|how much quota is left\??|provider status|model status)$/i.test(q) ? 'quota'
      : /^(?:status|current (?:process )?state|current checkpoint(?: identity)?|selected project)$/i.test(q) ? 'state' : null;
    const order = grillKind || researchRequested ? null : statusKind ? { action: statusKind, projectId } : preliminaryOrder;
    if (order && ['start', 'stop', 'resume', 'approve', 'skip', 'watching'].includes(order.action) && !order.projectId) return { ok: false, reason: 'Select a project or name it explicitly before issuing a command.' };
    if (goldModel && order && order.action !== 'start') return { ok: false, reason: 'Gold applies to new work requests or Start. Use Default to approve or resume the existing task; its saved model constraint stays active.' };
    if (order) order.goldModel = goldModel;
    if (order?.action === 'start' && previousGrill) order.grillContext = conversation.filter(turn => turn.projectId === projectId && turn.grillKind).slice(0, 12).reverse().map(turn => `User: ${turn.question}
Orchestrator: ${turn.answer}`).join('\n\n').slice(-24000);
    if (order?.action === 'approve') order.megaTaskId = snap.projects.find(row => row.id === order.projectId)?.megaTaskId;
    let currentTask = null;
    const talking = chatModeOf(projectId || contextProjectId) === 'talk';
    // Talk thinks an idea through. A message there does not become a task.
    if (!talking && !order && !grillKind && !researchRequested && freshTaskIntent(q) && typeof opts.prepareTask === 'function') {
      const target = pickAskedProject(snap, projectId, q);
      if (!target) return { ok: false, reason: 'Select the project for this new task.' };
      const prepared = await opts.prepareTask(target.id, q, () => askCurrent(token), goldModel);
      if (!prepared.ok) return prepared;
      currentTask = prepared.task;
      snap = prepared.snapshot;
    }
    let answer;
    let diagnostic = null;
    let invokedLead = null;
    let thinking = '';
    let ms = null;
    const actionResults = [];
    if (order) {
      const acted = await runOrder(order);
      snap = acted.snapshot || await tick(order.projectId);
      const who = (snap && snap.orchestratorLabel) || ORCH_NAME;
      if (acted.ok && order.action === 'quota') {
        answer = (snap.plans || []).map(pool => `${pool.label || pool.id}: ${Quota.describe(pool).text}${(pool.resetAt || pool.windows?.find(win => win.leftPct === pool.leftPct)?.resetAt) ? '; resets ' + (pool.resetAt || pool.windows.find(win => win.leftPct === pool.leftPct).resetAt) : ''}`).join('\n') || 'REMAINING UNREAD';
      } else if (acted.ok && order.action === 'state') {
        const selected = snap.projects.find(row => row.id === order.projectId);
        answer = selected ? `${selected.name}: ${selected.status}. ${selected.next || ''}${selected.checkpoint ? ' Checkpoint: ' + (selected.checkpoint.id || selected.checkpoint.path || 'saved') : ''}` : 'No project selected.';
      } else if (acted.ok && order.action === 'model') {
        answer = `${who}: ${order.label || order.id} is now ${order.enabled ? 'on' : 'off'}.`;
      } else if (acted.ok && order.action === 'lead') {
        answer = `${who}: orchestrator lead is now ${order.label || order.id}.`;
      } else if (acted.ok && order.action === 'saving-mode') {
        const lang = /modalit/i.test(q) ? 'it' : 'en';
        answer = `${who}: ${savingMode.changedSentence(order.savingMode, lang)}`;
      } else if (acted.ok && order.action === 'mode') {
        answer = `${who}: mode is now ${chatMode.label(order.chatMode || (order.mode === 'auto' ? 'auto' : 'plan'))}.`;
      } else if (acted.ok && order.action === 'endGrill') {
        answer = 'Grill session ended. Use Grill me to begin a new conversation.';
      } else if (acted.ok && order.action === 'grillPropose') {
        const kind = order.kind === 'docs' ? 'Grill with the docs' : (order.kind === 'me' ? 'Grill me' : 'Grill');
        answer = `${who}: ${kind} is now ${order.enabled ? 'on' : 'off'}. The orchestrator skips grill when both are off.`;
      } else if (acted.ok && order.action === 'start') {
        const phase = acted.phase === 'grill'
          ? 'Grill first, then workers can start'
          : (acted.phase === 'plan' ? 'Plan ready. Approve to assign workers' : 'started');
        answer = `${who}: ${phase} on ${order.name || order.projectId}. I dispatch; I do not do the job.`;
      } else if (acted.ok && order.action === 'approve') {
        const rowNow = (snap.projects || []).find(item => item.id === order.projectId);
        const crew = rowNow && Array.isArray(rowNow.dispatch) && rowNow.dispatch.length
          ? rowNow.dispatch.map(part => part.label).join(' + ')
          : (rowNow && rowNow.workerLabel) || 'workers';
        answer = `${who}: assigned ${crew} on ${order.name || order.projectId}. I dispatch; I do not do the job.`;
      } else if (acted.ok && order.action === 'watching') {
        const rowNow = (snap.projects || []).find(item => item.id === order.projectId);
        const crew = rowNow && Array.isArray(rowNow.dispatch) && rowNow.dispatch.length
          ? rowNow.dispatch.map(part => part.label).join(' + ')
          : (rowNow && rowNow.workerLabel) || 'workers';
        answer = `${who}: ${order.name || order.projectId} is already with ${crew}. I dispatch; I do not do the job.`;
      } else if (acted.ok && order.action === 'skip') {
        answer = `${who}: skipped grill on ${order.name || order.projectId}.`;
      } else if (acted.ok) {
        answer = `${who}: ${order.action} on ${order.name || order.projectId}.`;
      } else if (order.action === 'reject') {
        answer = `${who}: Pipeline is not available.`;
      } else {
        answer = `${who}: could not ${order.action}: ${acted.reason || 'failed'}.`;
      }
    } else {
      const row = pickAskedProject(snap, projectId, q);
      if (row) {
        const inspected = await inspectRepository(row.id);
        if (!askCurrent(token)) return finishCancelled(chatKey);
        if (inspected.ok) {
          snap = inspected.snapshot;
          Object.assign(row, snap.projects.find(item => item.id === row.id));
        }
      }
      const fallback = answerQuestion(q, snap, projectId);
      const lead = leadModel();
      const history = recentContext(conversation || []);
      if (grillKind && typeof opts.askModel !== 'function') {
        answer = 'An orchestrator model connection is required for Grill me. Select an available lead and retry.';
      } else if (typeof opts.askModel === 'function' && !lead) {
        answer = 'Pick an orchestrator model first (GPT-6 Astra, Grok 4.7, …). I coordinate workers; I do not do the job.';
      } else if (typeof opts.askModel === 'function' && lead) {
        if (!askCurrent(token)) return finishCancelled(chatKey);
        const started = Date.now();
        thinkingByKey[chatKey] = {
          question: q,
          projectId: contextProjectId,
          chatSessionId: chatSessionId || null,
          lead: lead.label,
          thinking: '',
          draft: '',
          startedAt: now(),
          ms: 0
        };
        try {
          invokedLead = lead;
          const askThis = model => opts.askModel({
            question: q,
            model,
            chatMode: chatModeOf((row && row.id) || projectId),
            workRunning: chatMode.workInFlight(row),
            ...(grillKind ? { grillKind, allowActions: false } : {}),
            projectId: (row && row.id) || fallback.projectId,
            folder: linkedWorkspace(row && row.folder),
            github: row && row.github || null,
            state: attachWorkPlan(linkedWorkspace(row && row.folder), Object.assign({}, compactState(packState(snap, row), store.briefingBaselines[row?.id]), { history, contextArchive: contextProjectId ? null : stateFile, earlierTurns: Math.max(0, (conversation || []).length - history.length), currentRequest: { projectId: row?.id || null, text: q, taskId: currentTask?.id || null, requestMode, goldModel, grillKind } })),
            onProgress: part => {
              if (!part || typeof part !== 'object') return;
              thinkingByKey[chatKey] = {
                question: q,
                projectId: contextProjectId,
                chatSessionId: chatSessionId || null,
                lead: lead.label,
                thinking: typeof part.thinking === 'string' ? part.thinking : (thinkingByKey[chatKey] && thinkingByKey[chatKey].thinking) || '',
                draft: typeof part.answer === 'string' ? (/^\s*(\{|```)/.test(part.answer) ? '' : part.answer) : (thinkingByKey[chatKey] && thinkingByKey[chatKey].draft) || '',
                startedAt: thinkingByKey[chatKey] && thinkingByKey[chatKey].startedAt,
                ms: Number.isFinite(part.ms) ? part.ms : Date.now() - started
              };
            }
          });
          let spoken = await askThis(lead);
          // Only a dead CLI retries. A protocol change or an unrecognized model is a real answer
          // about the provider: it is classified and kept, never replaced.
          // A provider that closes the turn as failed is the same miss as a dead CLI: retry once, then hand over.
          const died = spoken => spoken?.failure === 'process' || (spoken?.failure === 'provider' && spoken?.diagnostic?.code === 'PROVIDER_EXECUTION_FAILED');
          const outOfQuota = spoken => spoken?.diagnostic?.code === 'PROVIDER_USAGE_LIMIT';
          // A lead out of quota, or outside the plan ("requires usage credits"), hands over at once; the
          // next lead may be refused too, so the hand-over goes on down the list, each lead tried once.
          const needsCredits = spoken => Boolean(spoken?.failure) && CREDITS_NEEDED.test(String(spoken.answer || spoken.error || ''));
          let refusedLead = lead;
          const triedLeads = new Set([lead.id]);
          let handedOver = false;
          const handOver = async () => {
          while ((needsCredits(spoken) || outOfQuota(spoken)) && askCurrent(token) && triedLeads.size <= 5) {
            const credits = needsCredits(spoken);
            if (credits) { noteCredits(refusedLead.id, spoken.answer || spoken.error); persist(); }
            const company = refusedLead.providerId || refusedLead.provider;
            // The quota limits hold for the lead too: a model under its limit is taken only when no other can lead.
            // Quota is shared by a company, so another company first; missing credits are the model's own.
            // The saving mode limits the list. With nobody allowed, the lowest class that can still answer is kept.
            const next = nextAllowedLead(triedLeads, { credits, company });
            if (!next) break;
            switchLead(refusedLead, next, (refusedLead.label || refusedLead.id) + (credits ? ' needs usage credits.' : ' is out of quota.'));
            triedLeads.add(next.id);
            invokedLead = next; refusedLead = next; handedOver = true;
            spoken = await askThis(next);
          }
          };
          await handOver();
          if (handedOver) {
            // The hand-over answered (or ran out of leads): nothing else to retry here.
          } else if (died(spoken) && askCurrent(token)) {
            note((row && row.id) || projectId, (lead.label || lead.id) + ' failed to answer (' + spoken.failure + '). Retrying once.');
            spoken = await askThis(lead);
            if (died(spoken) && askCurrent(token)) {
              const next = nextAllowedLead(new Set([lead.id]));
              if (next) {
                switchLead(lead, next, (lead.label || lead.id) + ' failed to answer twice (' + spoken.failure + ').');
                invokedLead = next; refusedLead = next; triedLeads.add(next.id);
                spoken = await askThis(next);
                // The next lead may need usage credits or be out of quota too: go on down the list.
                await handOver();
              }
            }
          }
          const unpacked = spoken && typeof spoken === 'object' && !Array.isArray(spoken)
            ? {
              answer: typeof spoken.answer === 'string' ? spoken.answer.trim() : '',
              thinking: typeof spoken.thinking === 'string' ? spoken.thinking.trim() : '',
              ms: Number.isFinite(spoken.ms) ? spoken.ms : Date.now() - started
            }
            : {
              answer: typeof spoken === 'string' ? spoken.trim() : '',
              thinking: '',
              ms: Date.now() - started
            };
          if (row) store.briefingBaselines[row.id] = { head: row.facts?.lastCommit || '', dirty: (row.facts?.dirty || []).slice(0, 12) };
          thinking = unpacked.thinking;
          ms = unpacked.ms;
          diagnostic = spoken?.diagnostic || null;
          if (diagnostic?.code === 'PROVIDER_MODEL_UNAVAILABLE') {
            const rejected = models.find(model => model.id === lead.id);
            if (rejected) { rejected.available = false; rejected.unavailableReason = diagnostic.message; rejected.unavailableAt = now(); }
          }
          const envelope = spoken?.failure ? { answer: unpacked.answer, actions: [] } : leadEnvelope(unpacked.answer, spoken && typeof spoken === 'object' ? spoken.actions : undefined);
          if (envelope.answer) answer = envelope.answer;
          else answer = `${lead.label} returned no answer. The provider CLI in the project folder produced nothing.`;
          if (envelope.error) answer += '\n\n' + envelope.error;
          // A goal line in Talk is not a proposal: it is removed and nothing is started from it.
          if (chatModeOf((row && row.id) || projectId) === 'talk') {
            if (chatMode.suggestedGoal(answer)) answer = chatMode.withoutSuggestion(answer);
            if (chatMode.addition(answer)) answer = chatMode.withoutAddition(answer);
            envelope.actions = [];
          }
          const modeNow = savingModeOf((row && row.id) || projectId);
          if (modeNow !== 'normal' && invokedLead && !allowedBySavingMode(modeNow, invokedLead)) {
            const fallbackText = savingMode.leadFallbackNote(modeNow, invokedLead);
            if (noteOnce((row && row.id) || projectId, 'lead-answer:' + modeNow, fallbackText) && answer && !answer.includes(fallbackText)) answer += '\n\n' + fallbackText;
          }
          // Crew changes are allowed in any message; research still needs the user's explicit request.
          if (Array.isArray(envelope.actions) && envelope.actions.length <= 3) {
            for (const action of envelope.actions.filter(item => item?.type === 'reassign_crew')) {
              const receipt = await reassignCrew(action, row);
              actionResults.push(receipt);
              answer += receipt.ok ? '\n\n' + receipt.text : '\n\nCrew not changed: ' + receipt.reason;
            }
            envelope.actions = envelope.actions.filter(item => item?.type !== 'reassign_crew');
          }
          if (!Array.isArray(envelope.actions) || envelope.actions.length > 3) {
            answer += '\n\nInvalid lead actions; no workers were dispatched.';
          } else if (envelope.actions.length && !researchRequested) {
            answer += '\n\nResearch was not dispatched: this message did not authorize research work.';
            actionResults.push({ ok: false, reason: 'No research work authorization in the current message.' });
          } else {
            for (const action of envelope.actions) {
              if (!askCurrent(token)) return finishCancelled(chatKey);
              const mentioned = roster().filter(model => [model.label, model.cli].some(name => typeof name === 'string' && q.toLowerCase().includes(name.toLowerCase())));
              const requested = mentioned.length > 1 ? mentioned.filter(model => model.id !== lead.id) : mentioned;
              const receipt = goldModel && action?.modelId !== goldModel.id
                ? { ok: false, reason: 'Gold model requires the exact worker ' + goldModel.id + '. No model was substituted.' }
                : requested.length === 1 && action && action.modelId !== requested[0].id
                ? { ok: false, reason: 'The action chose a different model from the requested worker: ' + requested[0].id + '. No model was substituted.' }
                : action && row && action.projectId !== row.id
                  ? { ok: false, reason: 'Research action targets a different project from the selected recipient.' }
                  : await dispatchResearch(action, () => askCurrent(token), goldModel);
              actionResults.push(receipt);
              answer += receipt.ok
                ? receipt.proposal ? `\n\nResearch MegaTask ${receipt.research.megaTaskId} proposed for ${receipt.research.projectName}. Review the objective and approve this MegaTask before any worker starts.` : `\n\nNotebook: ${receipt.duplicate ? 'already running' : 'started'} ${receipt.research.workerLabel} (${receipt.research.provider}/${receipt.research.cli}), process ${receipt.research.pid}, for research "${receipt.research.title}". Source files are protected; findings will be saved to report.md.`
                : '\n\nResearch was not dispatched: ' + receipt.reason;
            }
          }
        } catch (error) {
          if (!askCurrent(token)) return finishCancelled(chatKey);
          ms = Date.now() - started;
          diagnostic = diagnoseProvider(lead, error?.message || 'CLI error');
          answer = diagnostic ? diagnostic.message : error.message;
        }
        delete thinkingByKey[chatKey];
        if (!askCurrent(token)) return finishCancelled(chatKey);
      } else {
        answer = fallback.answer;
      }
    }
    if (!askCurrent(token)) return finishCancelled(chatKey);
    if (!Number.isFinite(ms)) ms = Date.now() - askedAt;
    if (currentTask) answer += `\n\nNew task prepared from this message: ${currentTask.title}. Approve this task to assign workers. No previous checkpoint was resumed.`;
    const row = pickAskedProject(snap, projectId, q);
    const lead = invokedLead || leadModel();
    const item = {
      at: now(),
      question: q,
      answer,
      diagnostic,
      thinking: thinking || null,
      ms: Number.isFinite(ms) ? ms : null,
      projectId: (row && row.id) || null,
      sessionId,
      chatSessionId: chatSessionId || null,
      requestMode, goldModel, grillKind,
      orchestratorId: lead ? lead.id : null,
      order: order ? order.action : null
    };
    if (actionResults.length) item.actionResults = clone(actionResults);
    // "TOOL REQUEST: browser" at the end of a reply becomes a button for the user; the line itself is not shown.
    const toolAsked = typeof item.answer === 'string' && item.projectId ? item.answer.match(TOOL_REQUEST) : null;
    if (toolAsked) {
      item.answer = item.answer.replace(TOOL_REQUEST, '').trim();
      if (!toolsFor(item.projectId, lead?.id)[toolAsked[1].toLowerCase()]) item.toolRequest = toolAsked[1].toLowerCase();
    }
    store.asks = [item, ...(Array.isArray(store.asks) ? store.asks : [])];
    persist();
    refreshResearch();
    snap = snapshot(await opts.readPlan(), projectId);
    return {
      ok: true,
      question: q,
      answer,
      thinking: item.thinking,
      ms: item.ms,
      projectId: item.projectId,
      at: item.at,
      orchestratorId: item.orchestratorId,
      asks: clone(store.asks),
      snapshot: snap,
      order: order ? order.action : null,
      actionResults
    };
  }

  // The Lead button of a model in Team: whether it may lead this project (the menu and every hand-over).
  async function setLeadAllowed(id, allowed, projectId) {
    if (typeof id !== 'string' || !id.trim() || typeof allowed !== 'boolean') return { ok: false, reason: 'invalid data' };
    const apply = async () => {
      if (!roster().some(item => item.id === id)) return { ok: false, reason: 'model not present' };
      if (!allowed && leadId() === id) return { ok: false, reason: 'This model is the lead now: choose another lead first.' };
      const team = teamFor();
      const list = new Set(notLead());
      if (allowed) list.delete(id); else list.add(id);
      if (team) team.notLead = [...list]; else store.notLead = [...list];
      persist();
      return { ok: true, snapshot: await tick() };
    };
    if (projectId) { ensureTeam(projectId); return inTeam(projectId, apply); }
    return apply();
  }
  async function setOrchestrator(id, projectId) {
    if (projectId) {
      ensureTeam(projectId);
      return inTeam(projectId, async () => {
        const team = teamFor();
        if (typeof id !== 'string' || !id.trim()) team.orchestratorId = null;
        else {
          const found = roster().find(item => item.id === id);
          if (!found) return { ok: false, reason: 'model not present' };
          if (!canOrchestrate(found)) return { ok: false, reason: 'model not eligible' };
          team.orchestratorId = found.id;
        }
        persist();
        return { ok: true, snapshot: await tick() };
      });
    }
    if (typeof id !== 'string' || !id.trim()) {
      store.orchestratorId = null;
      persist();
      return { ok: true, snapshot: await tick() };
    }
    const found = roster().find(item => item.id === id);
    if (!found) return { ok: false, reason: 'model not present' };
    if (!canOrchestrate(found)) return { ok: false, reason: 'model not eligible' };
    store.orchestratorId = found.id;
    persist();
    return { ok: true, snapshot: await tick() };
  }

  async function setModelEnabled(id, enabled) {
    if (typeof id !== 'string' || !id.trim()) return { ok: false, reason: 'invalid data' };
    const model = roster().find(item => item.id === id);
    if (!model) return { ok: false, reason: 'model not present' };
    if (enabled && !model.available && !model.providerCatalog) return { ok: false, reason: model.unavailableReason || 'model unavailable' };
    store.enabled[id] = Boolean(enabled);
    store.modelRoles[id] = Object.fromEntries(ROLE_IDS.map(role => [role, Boolean(enabled && roleEligibility(model)[role] && (role !== 'supervisor' || model.roles.supervisor))]));
    if (model.accountScope) store.accountModelRoles[model.accountScope][id] = { ...store.modelRoles[id] };
    persist();
    return { ok: true, snapshot: await tick() };
  }

  async function setGoldModel(id) {
    const model = roster().find(model => model.id === id);
    if (id !== null && (!model || !roleEligibility(model).worker)) return { ok: false, reason: 'Choose a configured model compatible with the Worker role.' };
    store.goldModelId = id; persist();
    return { ok: true, snapshot: snapshot(await opts.readPlan()) };
  }

  async function setRoleForAll(role, enabled) {
    if (!ROLE_IDS.includes(role) || typeof enabled !== 'boolean') return { ok: false, reason: 'Invalid bulk role settings.' };
    for (const model of roster()) {
      store.modelRoles[model.id] = { ...model.roles, [role]: enabled && roleEligibility(model)[role] };
      if (model.accountScope) store.accountModelRoles[model.accountScope][model.id] = { ...store.modelRoles[model.id] };
    }
    if (role === 'orchestrator' && !enabled) store.orchestratorId = null;
    persist();
    return { ok: true, snapshot: snapshot(await opts.readPlan()) };
  }

  // The same roles for several models at once (Team's "all" and "none" on the models shown). A role a
  // model cannot take is skipped for that model, not refused for all.
  async function setRolesForMany(ids, roles, projectId) {
    if (!Array.isArray(ids) || !ids.length || ids.some(id => typeof id !== 'string')) return { ok: false, reason: 'Choose at least one model.' };
    if (!roles || typeof roles !== 'object' || Array.isArray(roles) || !Object.keys(roles).length || Object.entries(roles).some(([role, enabled]) => !ROLE_IDS.includes(role) || typeof enabled !== 'boolean')) return { ok: false, reason: 'Invalid role settings.' };
    let changed = 0, last = null;
    for (const id of ids) {
      const model = roster().find(item => item.id === id);
      if (!model) continue;
      const eligibility = roleEligibility(model);
      const fit = Object.fromEntries(Object.entries(roles).filter(([role, enabled]) => !enabled || eligibility[role]));
      if (!Object.keys(fit).length) continue;
      last = await setModelRoles(id, fit, projectId);
      if (last?.ok) changed += 1;
    }
    return { ok: true, changed, snapshot: last?.snapshot || snapshot(await opts.readPlan()) };
  }

  async function setModelRoles(id, roles, projectId) {
    if (projectId) {
      ensureTeam(projectId);
      return inTeam(projectId, async () => {
        const team = teamFor();
        const model = roster().find(model => model.id === id);
        if (!model) return { ok: false, reason: 'Model not present.' };
        if (!roles || typeof roles !== 'object' || Array.isArray(roles) || !Object.keys(roles).length || Object.entries(roles).some(([role, enabled]) => !ROLE_IDS.includes(role) || typeof enabled !== 'boolean')) return { ok: false, reason: 'Invalid model role settings.' };
        const eligibility = roleEligibility(model);
        for (const [role, enabled] of Object.entries(roles)) if (enabled && !eligibility[role]) return { ok: false, reason: `This model is not compatible with the ${role} role.` };
        const key = teamKey(model.accountScope, id);
        team.roles[key] = { ...model.roles, ...roles };
        if (team.orchestratorId === id && !withModelRoles(model, team.roles[key]).roles.orchestrator) team.orchestratorId = null;
        persist();
        return { ok: true, snapshot: snapshot(await opts.readPlan()) };
      });
    }
    const model = roster().find(model => model.id === id);
    if (!model) return { ok: false, reason: 'Model not present.' };
    if (!roles || typeof roles !== 'object' || Array.isArray(roles) || !Object.keys(roles).length || Object.entries(roles).some(([role, enabled]) => !ROLE_IDS.includes(role) || typeof enabled !== 'boolean')) return { ok: false, reason: 'Roles must contain Orchestrator, Worker, Reviewer or Supervisor boolean flags.' };
    const eligibility = roleEligibility(model);
    for (const [role, enabled] of Object.entries(roles)) if (enabled && !eligibility[role]) return { ok: false, reason: `This model is not compatible with the ${role} role.` };
    store.modelRoles[id] = { ...model.roles, ...roles };
    if (model.accountScope) store.accountModelRoles[model.accountScope][id] = { ...store.modelRoles[id] };
    if (store.orchestratorId === id && !withModelRoles(model, store.modelRoles[id]).roles.orchestrator) store.orchestratorId = null;
    persist();
    return { ok: true, snapshot: snapshot(await opts.readPlan()) };
  }

  async function setProviderPolicy(id, input) {
    const provider = providerDefinitions.find(provider => provider.id === id);
    if (!provider) return { ok: false, reason: 'Provider not present.' };
    try {
      if (!input || typeof input !== 'object' || Array.isArray(input)) throw new Error('Invalid provider policy.');
      const policy = validateProviderPolicy({ ...providerPolicyFor(provider, models, store).policy, ...migratePolicy(input) });
      if (policy.fallbackProviderId && policy.fallbackProviderId !== '@automatic' && (policy.fallbackProviderId === id || !providerDefinitions.some(provider => provider.id === policy.fallbackProviderId))) throw new Error('Fallback must refer to another configured provider.');
      store.providerPolicies[id] = policy;
      persist();
      return { ok: true, snapshot: snapshot(await opts.readPlan()) };
    } catch (error) { return { ok: false, reason: error.message }; }
  }

  async function setModelPolicy(id, input) {
    const model = roster().find(model => model.id === id);
    if (!model) return { ok: false, reason: 'Model not present.' };
    try {
      validatePolicy(input);
      const policy = validatePolicy({ ...model.policy, ...migratePolicy(input) });
      if (policy.fallbackModelId && (policy.fallbackModelId === id || !models.some(model => model.id === policy.fallbackModelId))) throw new Error('Fallback must refer to another configured model.');
      store.modelPolicies[id] = policy;
      persist();
      return { ok: true, snapshot: snapshot(await opts.readPlan()) };
    } catch (error) { return { ok: false, reason: error.message }; }
  }

  async function setCatalogSettings(input) {
    const provider = providerDefinitions.find(p => p.id === input.providerId);
    if (!provider) return { ok: false, reason: 'Provider not present.' };
    if (typeof input.enabled === 'boolean') store.providerEnabled[provider.id] = input.enabled;
    if (typeof input.showAll === 'boolean') store.catalogVisibility[provider.id] = input.showAll;
    if (typeof input.allModelsEnabled === 'boolean') for (const model of roster().filter(m => (m.providerId || m.provider) === provider.id)) {
      store.enabled[model.id] = input.allModelsEnabled;
      store.modelRoles[model.id] = Object.fromEntries(ROLE_IDS.map(role => [role, Boolean(input.allModelsEnabled && roleEligibility(model)[role] && (role !== 'supervisor' || model.roles.supervisor))]));
      if (model.accountScope) store.accountModelRoles[model.accountScope][model.id] = { ...store.modelRoles[model.id] };
    }
    persist(); return { ok: true, snapshot: snapshot(await opts.readPlan()) };
  }

  async function approve(projectId, megaTaskId, policy = null) {
    if (typeof projectId === 'string' && projectId && teamScope.getStore() !== projectId) return inTeam(projectId, () => approve(projectId, megaTaskId, policy));
    if (typeof projectId !== 'string' || !projectId.trim()) return { ok: false, reason: 'invalid data' };
    const plan = await opts.readPlan();
    const item = notebookProjects(plan).find(row => row.project.id === projectId);
    if (!item) return { ok: false, reason: 'project not found' };
    const latest = item.revisions.at(-1);
    if (latest.open && latest.open.length && !(item.tasks || []).some(task => task.status === 'running' && task.source === 'chat')) return { ok: false, reason: 'open questions remain' };
    if (!(item.tasks || []).some(task => task.status === 'running')) return { ok: false, reason: 'no running job' };
    const job = item.tasks.find(task => task.status === 'running');
    if (job.kind !== 'research' && !linkedWorkspace(item.project.folder)) return { ok: false, reason: 'Relink a real local project folder before approval.' };
    const row = entry(projectId);
    if (opts.phase2 && job.executionVersion !== 2) return { ok: false, reason: 'This work was saved by an older version of Planwharf and cannot continue. Start it again with Let the crew do it.' };
    if (megaTaskId && job.executionVersion !== 2) return { ok: false, reason: 'The legacy job has no matching MegaTask approval target.' };
    if (job.executionVersion === 2) {
      decide(item);
      const mega = bridge.find(projectId, job.id);
      if (!mega) return { ok: false, reason: 'No MegaTask proposal is available.' };
      if (typeof megaTaskId !== 'string') return { ok: false, reason: 'Approve requires the explicit proposed MegaTask ID.' };
      if (megaTaskId && megaTaskId !== mega.id) return { ok: false, reason: 'Approval targets a different MegaTask from the current proposal.' };
      if (job.kind !== 'research' && !mega.detached) {
        const opened = openWorkPlan(projectId, item, planSteps(entry(projectId).subTasks));
        if (!opened.ok) { persist(); return { ok: false, reason: opened.reason }; }
      }
      try { bridge.approve(projectId, megaTaskId, policy); } catch (error) { return { ok: false, reason: error.message }; }
      row.authorizedSessionId = sessionId;
      return { ok: true, megaTaskId: mega.id, snapshot: await tick(projectId) };
    }
    if (job.kind !== 'research') {
      const opened = openWorkPlan(projectId, item, planSteps(row.dispatch));
      if (!opened.ok) { persist(); return { ok: false, reason: opened.reason }; }
    }
    row.approved = true;
    row.authorizedSessionId = sessionId;
    row.holdApproval = false;
    note(projectId, 'User approved the execution plan. Passing the job to the worker.');
    persist();
    const view = await tick(projectId);
    return { ok: true, snapshot: view };
  }

  function readTiming(input) {
    const src = input && typeof input === 'object' ? input : {};
    if (src.timing === 'deadline') {
      if (typeof src.deadlineAt !== 'string' || !Number.isFinite(Date.parse(src.deadlineAt))) {
        return { ok: false, reason: 'deadline required' };
      }
      return { ok: true, timing: 'deadline', deadlineAt: new Date(src.deadlineAt).toISOString() };
    }
    return { ok: true, timing: 'discretion', deadlineAt: null };
  }

  async function composeGrillRound(item, facts, kind) {
    const latest = item.revisions.at(-1);
    const docs = kind === 'docs' ? collectDocs(facts) : [];
    const lead = leadModel();
    if (typeof opts.askModel === 'function' && lead) {
      try {
        const spoken = await opts.askModel({
          question: grillPrompt(item, facts, docs),
          model: lead,
          clarificationKind: kind,
          projectId: item.project.id,
          folder: item.project.folder || null,
          state: attachWorkPlan(linkedWorkspace(item.project.folder), { name: item.project.name, goal: latest && latest.direction, folder: item.project.folder, docs }),
          allowActions: false
        });
        const text = spoken && typeof spoken === 'object' && !Array.isArray(spoken) ? spoken.answer : spoken;
        const parsed = parseGrillQuestions(leadEnvelope(text).answer);
        if (parsed.length) return parsed;
      } catch (_) {
        // The deterministic frontier below is the fallback.
      }
    }
    return Plan.grillFrontier({
      name: item.project.name,
      goal: latest && latest.direction,
      folder: item.project.folder,
      docs
    });
  }

  function releaseRunningJob(id, item, facts) {
    const job = (item.tasks || []).find(task => task.status === 'running');
    if (!job) return false;
    const row = entry(id);
    if (job.executionVersion === 2) {
      const mega = bridge.find(id, job.id);
      if (mega?.status === 'RUNNING') bridge.stop(item, job, mega.id);
      if (mega && mega.status !== 'COMPLETE') { mega.status = 'CANCELLED'; bridge.event(id, 'MEGATASK_CANCELLED', `Replaced ${mega.title} with a new Start request.`, { megaTaskId: mega.id }); }
      Object.assign(row, { jobId: null, attemptId: null, megaTaskId: null, megaTask: null, subTasks: [], dispatch: [], approved: false });
      persist(); return true;
    }
    const livePids = Array.isArray(row.dispatch) && row.dispatch.some(part => part && part.pid);
    if (row.status === 'watching' || livePids) {
      writeCheckpoint(id, item, job, facts && !facts.error ? facts : row.facts, 'stop');
    } else {
      killDispatch(row);
      const live = attempts.getActiveAttempt({ projectId: id, taskId: job.id })
        || attempts.getActiveAttempt({ projectId: id });
      if (live && typeof attempts.closeAttempt === 'function') {
        attempts.closeAttempt({ attemptId: live.id, reason: 'restart' });
      }
    }
    row.jobId = null;
    row.attemptId = null;
    row.modelId = null;
    row.approved = false;
    row.holdApproval = false;
    row.resumeRequested = false;
    row.watchingSince = null;
    return true;
  }

  async function startAutoTask(projectId, options) {
    if (typeof projectId === 'string' && projectId && teamScope.getStore() !== projectId) return inTeam(projectId, () => startAutoTask(projectId, options));
    if (typeof projectId !== 'string' || !projectId.trim()) return { ok: false, reason: 'project not found' };
    const plan = await opts.readPlan();
    const item = notebookProjects(plan).find(row => row.project.id === projectId);
    if (!item) return { ok: false, reason: 'project not found' };
    if (!item.project.folder) return { ok: false, reason: 'no folder' };
    const row = entry(projectId);
    row.authorizedSessionId = sessionId;
    const source = options && options.timing ? options : (row.pendingAutoStart || options);
    const timing = readTiming(source);
    if (!timing.ok) return timing;
    const facts = inspect(item.project.folder);
    if (facts && facts.error) return { ok: false, reason: facts.error };
    const clearJob = releaseRunningJob(projectId, item, facts);
    const latest = item.revisions.at(-1);
    const continuing = Boolean(row.pendingAutoStart);
    const goldModel = source?.goldModel || row.pendingAutoStart?.goldModel || null;
    row.pendingAutoStart = { timing: timing.timing, deadlineAt: timing.deadlineAt, ...(goldModel ? { goldModel } : {}) };
    row.facts = facts;
    if (!continuing) row.grillAsked = false;
    const open = latest && Array.isArray(latest.open) ? latest.open : [];
    const genericOpen = Plan.isGenericFrontier(open);
    const liveOpen = open.length && !genericOpen;
    const sessionGrill = store.grillPropose !== false && store.grillKind !== 'off' && !row.grillSkipped && !source?.grillContext;
    if (false && liveOpen && !source?.grillContext) { // open questions no longer hold the start
      note(projectId, 'Auto start: waiting on Grill me answers.');
      persist();
      await tick(projectId);
      return { ok: true, phase: 'grill', job: null, facts, clearJob };
    }
    if (sessionGrill && !row.grillAsked) {
      const docs = collectDocs(facts);
      const wanted = store.grillKind === 'docs' || store.grillKind === 'me' ? store.grillKind : null;
      if (wanted === 'docs' && !docs.length) return { ok: false, reason: 'No docs in the folder to grill with' };
      const kind = wanted === 'me' ? 'me' : (wanted === 'docs' || docs.length ? 'docs' : 'me');
      let questions;
      try { questions = await composeGrillRound(item, facts, kind); } catch (error) {
        row.pendingAutoStart = null;
        note(projectId, 'Clarification interview unavailable: ' + error.message);
        persist();
        return { ok: false, reason: error.message };
      }
      row.grillAsked = true;
      note(projectId, `Auto start: clarification interview (${kind}).`);
      persist();
      await tick(projectId);
      return {
        ok: true,
        phase: 'grill',
        job: null,
        facts,
        questions,
        title: kind === 'docs' ? 'Grill with the docs' : 'Grill me',
        kind,
        replace: genericOpen,
        clearJob
      };
    }
    const opened = openWorkPlan(projectId, item, []);
    if (!opened.ok) {
      row.pendingAutoStart = null;
      persist();
      return { ok: false, reason: opened.reason };
    }
    const job = jobFromFacts(latest, facts);
    row.jobId = null;
    row.holdApproval = true;
    row.approved = false;
    row.pendingAutoStart = null;
    note(projectId, 'Read the repo and latest changes. Plan ready for approval.');
    persist();
    const payload = { title: job.title, detail: source?.grillContext ? job.detail + '\n\nGrill discussion for this task:\n' + source.grillContext : job.detail, ...(source?.grillContext ? { source: 'chat' } : {}), revision_id: latest.id, timing: timing.timing, ...(goldModel ? { goldModel } : {}) };
    if (timing.timing === 'deadline') payload.deadlineAt = timing.deadlineAt;
    return { ok: true, phase: 'plan', job: payload, facts, clearJob };
  }

  // Work the crew started ("Let the crew do it") goes on with the crew after Resume: when a step then stops
  // part way, the lead names the rest and the crew continues, as before the stop. Without it, a resumed
  // job 45 stopped for good on the first partial step (2026-11-25).
  function crewAgainAfterResume(projectId, megaTaskId) {
    const mega = (store.execution?.megaTasks || []).find(item => item && item.id === megaTaskId);
    if (!mega || autonomyActive(projectId) && !store.autonomy[projectId].stopReason) return;
    const byCrew = mega.approvedBy === 'autonomy' || (store.execution?.timeline || []).some(event => event && event.type === 'MEGATASK_APPROVED'
      && event.reference?.megaTaskId === megaTaskId && /by the project autonomy setting/.test(event.summary || ''));
    if (!byCrew) return;
    const previous = store.autonomy[projectId] || {};
    store.autonomy[projectId] = { ...autonomy.createSettings(sessionId, now()), started: true,
      approved: [...new Set([...(previous.approved || []), megaTaskId])], continued: previous.continued || [], evaluated: previous.evaluated || [] };
    note(projectId, store.mode === 'auto' ? 'Resumed work the crew started: the crew carries on with it.' : 'Resumed work the crew started. Press Let the crew do it so the crew carries on when a step stops part way.');
    persist();
  }
  async function resume(projectId, request = {}) {
    if (typeof projectId === 'string' && projectId && teamScope.getStore() !== projectId) return inTeam(projectId, () => resume(projectId, request));
    if (typeof projectId !== 'string' || !projectId.trim()) return { ok: false, reason: 'invalid data' };
    const plan = await opts.readPlan();
    const item = notebookProjects(plan).find(row => row.project.id === projectId);
    if (!item) return { ok: false, reason: 'project not found' };
    const sourceJob = (item.tasks || []).find(task => task.status === 'running') || (item.tasks || []).at(-1);
    if (sourceJob?.kind !== 'research' && !linkedWorkspace(item.project.folder)) return { ok: false, reason: 'Relink a real local project folder before Resume.' };
    if (!(item.tasks || []).some(task => task.status === 'running')) return { ok: false, reason: 'no running job' };
    const row = entry(projectId);
    const job = item.tasks.find(task => task.status === 'running');
    if ((request.megaTaskId || request.checkpointId) && job.executionVersion !== 2) return { ok: false, reason: 'The explicit checkpoint does not belong to this legacy job.' };
    if (job.executionVersion === 2) {
      try {
        const resumed = bridge.resume(item, job, request);
        if (!resumed.ok) return resumed;
        crewAgainAfterResume(projectId, resumed.megaTaskId);
        return { ...resumed, snapshot: await tick(projectId) };
      } catch (error) { return { ok: false, reason: error.message }; }
    }
    if (!row.checkpoint) {
      const disk = readCheckpointFile(projectId);
      if (disk) row.checkpoint = disk;
    }
    if (!row.checkpoint) return { ok: false, reason: 'no checkpoint' };
    if (!item.tasks.some(task => task.status === 'running' && checkpointMatches(row.checkpoint, task))) return { ok: false, reason: 'checkpoint belongs to a different job' };
    killDispatch(row);
    row.dispatch = [];
    row.tried = [];
    row.attemptId = null;
    row.modelId = null;
    row.workerLog = null;
    row.resumeRequested = true;
    row.authorizedSessionId = sessionId;
    if (row.checkpoint.reason === 'deadline') row.deadlineHonored = true;
    row.approved = true;
    row.holdApproval = false;
    note(projectId, 'Resuming from checkpoint.');
    persist();
    return { ok: true, snapshot: await tick(projectId) };
  }

  async function addToWork(projectId, request = {}) {
    if (typeof projectId === 'string' && projectId && teamScope.getStore() !== projectId) return inTeam(projectId, () => addToWork(projectId, request));
    if (typeof projectId !== 'string' || !projectId.trim()) return { ok: false, reason: 'invalid data' };
    const plan = await opts.readPlan();
    const item = notebookProjects(plan).find(row => row.project.id === projectId);
    if (!item) return { ok: false, reason: 'project not found' };
    if (chatModeOf(projectId) === 'talk') return { ok: false, reason: 'Talk mode does not allow additions.' };
    const row = entry(projectId);
    const job = (item.tasks || []).find(task => task.status === 'running');
    if (!job) return { ok: false, reason: 'no running job' };
    const megaTaskId = row.megaTaskId || bridge.find(projectId, job.id)?.id;
    if (!megaTaskId) return { ok: false, reason: 'no active work' };
    const mega = bridge.target(projectId, megaTaskId);
    if (!mega || mega.status === 'COMPLETE') return { ok: false, reason: 'work is already complete' };
    if (mega.status !== 'RUNNING' && mega.status !== 'PAUSED') return { ok: false, reason: 'no running work' };
    const last = (store.asks || []).find(ask => ask && ask.projectId === projectId && typeof ask.answer === 'string' && !ask.diagnostic);
    const additionText = typeof request === 'string' ? request : request?.addition || request?.detail || chatMode.addition(last?.answer);
    if (!additionText || !additionText.trim()) return { ok: false, reason: 'addition required' };
    try {
      const added = bridge.appendAddition(item, job, mega.id, {
        ...(typeof request === 'object' ? request : {}),
        addition: additionText.trim()
      });
      if (!added.ok) return added;
      const model = roster().find(m => m.id === added.subTask.assignedModelId);
      const modelLabel = model?.label || added.subTask.assignedModelId;
      note(projectId, `Added to this work: ${added.subTask.detail} (${modelLabel}).`);
      const offered = last && chatMode.addition(last.answer);
      if (offered && (offered === additionText.trim() || String(additionText).includes(offered))) {
        last.answer = chatMode.withoutAddition(last.answer);
      }
      row.authorizedSessionId = sessionId;
      row.approved = true;
      row.holdApproval = false;
      row.addition = null;
      if (row.status === 'checkpointed') {
        row.status = 'watching';
        row.checkpoint = null;
      }
      persist();
      return { ok: true, subTask: added.subTask, snapshot: await tick(projectId) };
    } catch (error) {
      return { ok: false, reason: error.message };
    }
  }

  function prepareForNewTask(projectId) {
    const row = entry(projectId);
    if (row.megaTaskId) {
      const mega = bridge.target(projectId, row.megaTaskId);
      if (mega.status !== 'COMPLETE') { mega.status = 'CANCELLED'; bridge.event(projectId, 'MEGATASK_CANCELLED', `Superseded ${mega.title} with a new work request.`, { megaTaskId: mega.id }); }
    }
    if (row.checkpoint?.path && fs.existsSync(row.checkpoint.path)) {
      const archive = path.join(path.dirname(row.checkpoint.path), 'history', `${projectId}-${crypto.randomUUID()}.json`);
      fs.mkdirSync(path.dirname(archive), { recursive: true });
      fs.copyFileSync(row.checkpoint.path, archive, fs.constants.COPYFILE_EXCL);
    }
    if ((row.dispatch || []).some(part => part && (part.pid || part.startedAt || part.resultPath))) {
      store.workerHistory.push({ id: projectId, name: projectId, jobTitle: row.jobTitle, attemptId: row.attemptId, status: 'checkpointed', dispatch: clone(row.dispatch).map(part => ({ ...part, alive: false })), workerTail: row.workerTail || '', sessionId: row.authorizedSessionId || null });
    }
    const active = attempts.getActiveAttempt({ projectId });
    if (active && typeof attempts.closeAttempt === 'function') attempts.closeAttempt({ attemptId: active.id, reason: 'Superseded by a new chat request; existing execution evidence preserved.' });
    Object.assign(row, { approved: false, holdApproval: true, authorizedSessionId: sessionId, resumeRequested: false, checkpoint: null, dispatch: [], plan: [], tried: [], jobId: null, jobFingerprint: null, attemptId: null, modelId: null, workerPid: null, workerAlive: false, workerLog: null, resultPath: null, workerTail: '', status: 'needs_approval' });
    persist();
  }

  async function stopWorker(projectId, pid) {
    const plan = await opts.readPlan();
    const item = notebookProjects(plan).find(item => item.project.id === projectId);
    if (!item) return { ok: false, reason: 'project not found' };
    const row = entry(projectId);
    const job = item.tasks.find(task => task.status === 'running');
    if (job?.executionVersion === 2) {
      try { bridge.stopWorker(item, job, row.megaTaskId, pid); return { ok: true, snapshot: await tick(projectId) }; }
      catch (error) { return { ok: false, reason: error.message }; }
    }
    const part = (row.dispatch || []).find(part => part && part.pid === pid && !part.stoppedByUser);
    if (!part || row.status !== 'watching') return { ok: false, reason: 'Worker is no longer active on this project.' };
    if (typeof opts.killWorker !== 'function' || !opts.killWorker(pid)) return { ok: false, reason: 'Could not stop the worker process.' };
    part.stoppedByUser = true;
    part.alive = false;
    part.activity = 'Stopped by you. Resume the project to continue this slice.';
    note(projectId, `Stopped worker ${part.modelId}, process ${pid}. Other slices continue; automatic replacement is suspended.`);
    persist();
    return { ok: true, snapshot: await tick(projectId) };
  }

  async function stop(projectId, megaTaskId) {
    if (typeof projectId === 'string' && projectId && teamScope.getStore() !== projectId) return inTeam(projectId, () => stop(projectId, megaTaskId));
    if (typeof projectId !== 'string' || !projectId.trim()) return { ok: false, reason: 'invalid data' };
    const plan = await opts.readPlan();
    const item = notebookProjects(plan).find(row => row.project.id === projectId);
    if (!item) return { ok: false, reason: 'project not found' };
    const job = (item.tasks || []).find(task => task.status === 'running') || null;
    if (!job) return { ok: false, reason: 'no running job' };
    const row = entry(projectId);
    if (megaTaskId && job.executionVersion !== 2) return { ok: false, reason: 'The legacy job has no matching MegaTask stop target.' };
    if (job.executionVersion === 2) {
      try { bridge.stop(item, job, megaTaskId || row.megaTaskId); return { ok: true, snapshot: await tick(projectId) }; }
      catch (error) { return { ok: false, reason: error.message }; }
    }
    if (row.status !== 'watching') return { ok: false, reason: 'nothing to stop' };
    const facts = item.project.folder ? inspect(item.project.folder) : (row.facts || {});
    applyCheckpoint(projectId, item, job, facts && !facts.error ? facts : row.facts, 'stop');
    persist();
    return { ok: true, snapshot: await tick(projectId) };
  }

  // The user's way out of stuck work: stop its workers, cancel it and free the project for a new start.
  // Files changed in the project folder stay as they are.
  async function resetWork(projectId) {
    if (typeof projectId === 'string' && projectId && teamScope.getStore() !== projectId) return inTeam(projectId, () => resetWork(projectId));
    if (typeof projectId !== 'string' || !projectId.trim()) return { ok: false, reason: 'invalid data' };
    const plan = await opts.readPlan();
    const item = notebookProjects(plan).find(row => row.project.id === projectId);
    if (!item) return { ok: false, reason: 'project not found' };
    if (!(item.tasks || []).some(task => task.status === 'running')) return { ok: false, reason: 'Nothing to reset on this project.' };
    if (store.autonomy[projectId]?.enabled) store.autonomy[projectId] = { enabled: false };
    const row = entry(projectId);
    try {
      const mega = row.megaTaskId ? bridge.target(projectId, row.megaTaskId) : null;
      if (mega?.status === 'RUNNING') bridge.stop(item, item.tasks.find(task => task.id === mega.taskId), mega.id);
      else killDispatch(row);
      if (mega) bridge.dropWork(item, mega.id);
    }
    catch (error) { return { ok: false, reason: error.message }; }
    const facts = item.project.folder ? inspect(item.project.folder) : null;
    try { releaseRunningJob(projectId, item, facts && !facts.error ? facts : row.facts); }
    catch (error) { return { ok: false, reason: error.message }; }
    Object.assign(row, { checkpoint: null, pendingAutoStart: null, resumeRequested: false, holdApproval: false });
    note(projectId, 'Work reset by the user. Files in the project folder were left as they are.');
    persist();
    return { ok: true };
  }

  async function checkpointForUpdate() {
    const previous = shuttingDown;
    shuttingDown = true; askEpoch += 1; thinkingByKey = {};
    if (typeof opts.abortAsk === 'function') opts.abortAsk();
    try {
      const plan = await opts.readPlan();
      const failures = [];
      for (const item of notebookProjects(plan)) {
        for (const job of (item.tasks || []).filter(task => task.status === 'running')) {
          const row = entry(item.project.id);
          row.approved = false; row.holdApproval = true; row.resumeRequested = false;
          try {
            const mega = job.executionVersion === 2 ? bridge.find(item.project.id, job.id) : null;
            if (mega) bridge.checkpointForUpdate(item, job, mega.id);
            else {
              for (const pid of collectPids(row)) {
                const stopped = opts.killWorker?.(pid);
                if (opts.isProcessAlive?.(pid) || stopped !== true && typeof opts.isProcessAlive !== 'function') throw new Error('Worker process could not be stopped: ' + pid);
              }
              applyCheckpoint(item.project.id, item, job, row.facts, 'application update');
            }
          } catch (error) { failures.push(`${item.project.id}/${job.id}: ${error.message}`); }
        }
      }
      for (const record of store.researches.filter(row => ['watching', 'needs_approval'].includes(row.status))) {
        try {
          if (record.executionVersion === 2) {
            bridge.checkpointForUpdate({ project: { id: record.projectId, name: record.projectName, folder: record.sourceFolder } }, record.job, record.megaTaskId);
          } else {
            if (record.alive && (!opts.killWorker?.(record.pid) || opts.isProcessAlive?.(record.pid))) throw new Error('Research worker could not be stopped: ' + record.pid);
            record.alive = false; finishResearch(record, 'checkpointed', 'Application update; research evidence preserved.');
          }
        } catch (error) { failures.push(`${record.id}: ${error.message}`); }
      }
      persist();
      if (failures.length) throw new Error('Checkpoint failed: ' + failures.join('; '));
      return { ok: true };
    } finally { shuttingDown = previous; }
  }

  async function shutdown() {
    shuttingDown = true;
    askEpoch += 1;
    thinkingByKey = {};
    if (typeof opts.abortAsk === 'function') opts.abortAsk();
    if (typeof opts.abortSupervisor === 'function') opts.abortSupervisor();
    refreshResearch();
    for (const record of store.researches.filter(item => item.status === 'watching')) {
      if (record.executionVersion === 2) {
        const item = { project: { id: record.projectId, name: record.projectName, folder: record.sourceFolder } };
        bridge.stop(item, record.job, record.megaTaskId); continue;
      }
      const stopped = !record.alive || (typeof opts.killWorker === 'function' && opts.killWorker(record.pid));
      if (stopped) { record.alive = false; finishResearch(record, 'checkpointed', 'Notebook shutdown; research evidence preserved.'); }
      else record.reason = 'Notebook shutdown could not stop the research process; inspect its PID before resuming.';
    }
    const watching = Object.entries(store.projects).filter(([, row]) => row.status === 'watching');
    if (!watching.length) { persist(); return; }
    let plan;
    try { plan = await opts.readPlan(); }
    catch (_) {
      // Preserve the last known job even when the notebook becomes unreadable during shutdown.
      plan = { schema: 2, projects: watching.map(([id, row]) => ({
        project: { id, name: id },
        tasks: [{ id: row.jobId, title: row.jobTitle, detail: row.jobDetail, revision_id: row.jobRevisionId, status: 'running' }]
      })) };
    }
    for (const item of notebookProjects(plan)) {
      const row = entry(item.project.id);
      const job = (item.tasks || []).find(task => task.status === 'running');
      if (job && row.status === 'watching') {
        if (job.executionVersion === 2) bridge.stop(item, job, row.megaTaskId);
        else applyCheckpoint(item.project.id, item, job, row.facts, 'shutdown');
      }
    }
    persist();
  }

  function pidFor(attempt) {
    if (!attempt || typeof attempt !== 'object') return null;
    const attemptId = attempt.id;
    if (typeof attemptId !== 'string' || !attemptId) return null;
    for (const id of Object.keys(store.projects)) {
      const row = store.projects[id];
      if (row && row.attemptId === attemptId) return row.workerPid || null;
    }
    const research = store.researches.find(record => record.attemptId === attemptId);
    if (research) return research.pid || null;
    return null;
  }

  async function activitySessionPage(projectId, offset = 0, limit = SESSION_LIMIT) {
    const plan = await opts.readPlan();
    if (!notebookProjects(plan).some(item => item.project.id === projectId)) throw new Error('Select an existing project.');
    if (!Number.isSafeInteger(offset) || offset < 0 || !Number.isSafeInteger(limit) || limit < 1 || limit > SESSION_LIMIT) throw new Error('Invalid activity session page.');
    return { projectId, ...pagedProjectActivitySessions({ projectId, row: store.projects[projectId] || {}, history: store.workerHistory, execution: store.execution, offset, limit, readTail: file => readRecordedTail(file, dir) }) };
  }

  async function inspectRepository(projectId, options) {
    const plan = await opts.readPlan();
    const item = notebookProjects(plan).find(item => item.project.id === projectId);
    if (!item) return { ok: false, reason: 'project not found' };
    const repository = await readRepository(item.project, options);
    const row = entry(projectId);
    row.repository = repository;
    if (item.project.folder) row.facts = inspect(item.project.folder);
    persist();
    return { ok: true, repository, snapshot: snapshot(plan, projectId) };
  }

  async function setFocus(projectId) {
    const plan = await opts.readPlan();
    if (!notebookProjects(plan).some(item => item.project.id === projectId)) return { ok: false, reason: 'Selected project no longer exists.' };
    store.selectedProjectId = projectId; persist(); return { ok: true, selectedProjectId: projectId };
  }
  async function pauseAfterCurrent(projectId, megaTaskId) {
    const plan = await opts.readPlan(), item = notebookProjects(plan).find(item => item.project.id === projectId);
    const job = item?.tasks.find(task => task.status === 'running' && task.executionVersion === 2);
    if (!job) return { ok: false, reason: 'No running MegaTask on this project.' };
    try { bridge.stop(item, job, megaTaskId, true); return { ok: true, snapshot: await tick(projectId) }; }
    catch (error) { return { ok: false, reason: error.message }; }
  }
  function restoreImported(projectId, execution) {
    bridge.restore(projectId, execution);
    return { ok: true, execution: bridge.view(projectId) };
  }
  // "Fix them" on a pull request: fixed in the background, the way a reviewer would, with no work in the
  // chat. The engine merges the base branch in a copy of the folder on the pull request's branch; a Build
  // model under its limit resolves what is left (conflicts, failing checks); the engine checks the result
  // and pushes to the same branch, so the same pull request updates. The chat shows a line when it starts
  // and one when it ends.
  // What the fix model is told about red checks: the lines of each log that name the failure (Planwharf
  // reads them; a model run with no terminal cannot use `gh run view` without a job id), how to read a
  // whole log, and that a check on another operating system may not fail on this computer.
  function failingChecksWork(number, fix) {
    const here = { win32: 'Windows', darwin: 'macOS', linux: 'Linux' }[process.platform] || process.platform;
    const parts = [`These checks fail on the pull request: ${fix.failing.join(', ')}.`];
    for (const log of fix.logs || []) {
      if (log.excerpt) parts.push(`Planwharf read the log of ${log.name}. The lines that name the failure:\n\`\`\`\n${log.excerpt}\n\`\`\`\nThe whole log: \`gh run view --job ${log.jobId} --log-failed\`.`);
      else if (log.jobId) parts.push(`Planwharf could not read the log of ${log.name}: try \`gh run view --job ${log.jobId} --log-failed\`.`);
      else parts.push(`${log.name} is not a GitHub Actions job: read it with \`gh pr checks ${number}\`.`);
    }
    parts.push(`Reproduce each failure on this computer (${here}), fix the cause (not the test, unless the test is wrong), and commit. A check that runs on another operating system can fail for a reason that does not show here, for example a temporary path compared before it is resolved (on macOS /var is a link to /private/var): find the cause in the code and the log, fix it, and say in your answer which check you could not run here.`);
    return parts.join('\n\n');
  }
  async function fixPullRequest(projectId, number) {
    if (!dir || typeof opts.spawnWorker !== 'function') return { ok: false, reason: 'Background fixes need the engine data folder.' };
    if (!Number.isInteger(number) || number <= 0) return { ok: false, reason: 'Pull request number required.' };
    if (typeof projectId !== 'string' || !/^[A-Za-z0-9_-]{1,100}$/.test(projectId)) return { ok: false, reason: 'Unusual project id.' };
    const key = projectId + '#' + number;
    if (prFixes.has(key)) return { ok: true, started: false, reason: `#${number} is already being fixed.` };
    if ([...prFixes.keys()].some(other => other.startsWith(projectId + '#'))) return { ok: false, reason: 'A fix is already running.' };
    // Taken before the notebook is read, so two clicks cannot both pass the check.
    // The mode is the one in force at the click. A change while the copy is prepared waits for the next step.
    prFixes.set(key, { startedAt: now(), text: '', stage: 'Merging the base branch and reading the failing checks.' });
    const modeAtStart = savingModeOf(projectId);
    let item;
    try {
      item = notebookProjects(await opts.readPlan()).find(entry => entry.project.id === projectId);
    } catch (error) {
      prFixes.delete(key);
      throw error;
    }
    if (!item?.project?.folder) {
      prFixes.delete(key);
      return { ok: false, reason: 'Project folder required.' };
    }
    const pr = require('./pr-check.cjs');
    const fixId = 'fix-' + Date.now().toString(36);
    const megaTaskId = 'pr-' + number;
    const worktree = path.join(dir, 'worktrees', projectId, megaTaskId, fixId);
    const say = (type, text) => { bridge.event(projectId, type, text, { pullRequest: number }); persist(); };
    const stopped = () => Boolean(prFixes.get(key)?.stopRequested);
    const stoppedText = `Pull request #${number}: you stopped the fix. Nothing was pushed.`;
    const done = (type, text) => {
      markPullRequestFix(projectId, number, type === 'PR_FIX_COMPLETED' ? 'fixed' : 'failed', text);
      say(type, text);
    };
    inTeam(projectId, async () => {
      let fix;
      // A finished commit whose push was refused stays in its copy.
      let keepLocal = false;
      const noteKept = result => { if (result && result.kept) keepLocal = true; return result; };
      try {
        fix = await pr.prepareFix(item.project.folder, number, worktree, opts.runCommand);
        if (!fix.ok) return done('PR_FIX_FAILED', `Pull request #${number} was not fixed: ${fix.reason}`);
        if (stopped()) return done('PR_FIX_FAILED', stoppedText);
        // Checks GitHub cancelled or could not start did not fail on the code: they run again, no model.
        let rerunNote = '';
        if ((fix.notRun || []).length) {
          const again = await pr.rerunNotRun(item.project.folder, fix.notRun, opts.runCommand);
          const names = fix.notRun.map(check => check.name).join(', ');
          rerunNote = again.rerun ? `Ran again ${fix.notRun.length === 1 ? 'the check' : 'the checks'} GitHub had cancelled (no free machine, not a fault in the code): ${names}.`
            : `GitHub cancelled ${names} (not a fault in the code), and running ${fix.notRun.length === 1 ? 'it' : 'them'} again was refused: use Re-run failed jobs on GitHub.`;
          say('PR_FIX_STARTED', `Pull request #${number}: ${rerunNote}`);
        }
        if (!fix.conflicts.length && !fix.failing.length) {
          const result = noteKept(await pr.finishFix(item.project.folder, worktree, fix, number));
          if (result.ok && !result.changed && rerunNote) return done('PR_FIX_COMPLETED', `Pull request #${number}: ${rerunNote} Nothing in the code needed changing.`);
          return done(result.ok ? 'PR_FIX_COMPLETED' : 'PR_FIX_FAILED', result.ok ? `Pull request #${number}: ${result.changed ? 'merged ' + fix.base + ' and pushed to ' + fix.branch : 'nothing needed changing'}.` : `Pull request #${number} was not fixed: ${result.reason}`);
        }
        const mode = modeAtStart;
        const usable = model => model.enabled && model.available !== false && model.providerEnabled !== false && model.capabilities?.canCode !== false
          && !usagePolicy(model, plansLive).blocked && !planExhausted(plansLive, model.quotaPoolId || model.plan) && !isLow(model)
          && allowedBySavingMode(mode, model)
          && permitsAssignment(model, { type: 'IMPLEMENTATION', title: 'Implement', ...(mode === 'normal' ? {} : { savingMode: mode }) });
        // A model that refuses the work (usage credits, quota) did nothing: it is noted, like a refusal in the
        // crew, and the next model takes the same copy of the folder. Three tries at most.
        const tried = new Set();
        let model = null, info = null, launched = null;
        for (let attempt = 0; attempt < 3; attempt += 1) {
        model = leadQuality(roster().filter(candidate => usable(candidate) && !tried.has(candidate.id) && !refusals.activeRefusal(store, candidate.id, Date.parse(now()))))[0];
        if (!model) {
          // Say why each model with the Build role was left out, so the owner can act (raise a limit, No limit, a role).
          const leftOutWhy = () => roster().filter(item => item.enabled && !tried.has(item.id) && permitsAssignment(item, { type: 'IMPLEMENTATION', title: 'Implement' })).slice(0, 8).map(item => {
            const name = item.label || item.id, left = quotaLeft(item, plansLive);
            const why = refusals.activeRefusal(store, item.id, Date.parse(now())) ? 'refused earlier' : planExhausted(plansLive, item.quotaPoolId || item.plan) ? 'quota spent'
              : isLow(item) ? `under its limit${Number.isFinite(left) ? ` (${left}% left)` : ''}` : !allowedBySavingMode(mode, item) ? 'left out by the saving mode' : item.available === false ? 'not available' : 'not usable now';
            return `${name}: ${why}`;
          }).join('; ');
          if (tried.size) return done('PR_FIX_FAILED', `Pull request #${number} was not fixed: ${[...tried].map(id => roster().find(item => item.id === id)?.label || id).join(', ')} refused the work, and no other model with the Build role can take it${leftOutWhy() ? ` (${leftOutWhy()})` : ''}. Nothing was pushed.`);
          const leftOut = roster().filter(item => item.enabled && item.available !== false && !allowedBySavingMode(mode, item)).map(item => item.label || item.id);
          const underLimit = roster().filter(item => item.enabled && allowedBySavingMode(mode, item) && isLow(item)).map(item => item.label || item.id);
          const why = mode === 'normal' ? `Pull request #${number} was not fixed: no model with the Build role in this project is above its quota limit.`
            : `Pull request #${number} was not fixed: ${savingMode.blockedReason({ mode, title: 'pull request #' + number, role: 'Build', leftOut, underLimit })}`;
          return done('PR_FIX_FAILED', why);
        }
        tried.add(model.id);
        const started = `${model.label || model.id} is fixing pull request #${number} in the background, on ${fix.branch}.`;
        prFixes.set(key, { startedAt: (prFixes.get(key) || {}).startedAt || now(), text: started, model: model.label || model.id, stage: 'Working on the fix.' });
        markPullRequestFix(projectId, number, 'started', started);
        say('PR_FIX_STARTED', started);
        const work = [];
        if (fix.conflicts.length) work.push(`The merge of origin/${fix.base} into this branch stopped on conflicts in: ${fix.conflicts.join(', ')}. Resolve each conflict keeping what both sides meant (the branch's own work and what ${fix.base} added since), remove every conflict marker, and finish the merge with git add and git commit --no-edit.`);
        if (fix.failing.length) work.push(failingChecksWork(number, fix));
        work.push('Run the project\'s own checks before you finish. Commit on this branch; do not push, do not create branches, do not open pull requests: Planwharf pushes when you are done.');
        const results = path.join(dir, 'pr-fixes', projectId, fixId, String(attempt));
        fs.mkdirSync(results, { recursive: true });
        const attemptId = fixId + '-' + attempt, resultId = attemptId + '-result';
        info = { projectId, linkedFolder: item.project.folder, folder: worktree, megaTaskId, subTaskId: fixId, attemptId, resultId,
          // The worktree check reads the data folder from the result path: <data>/pr-fixes/<file>.
          resultPath: path.join(dir, 'pr-fixes', attemptId + '.result'),
          structuredResultPath: path.join(results, 'result.json'), exitPath: path.join(results, 'exit.json'), logPath: path.join(results, 'worker.log'),
          worker: model, job: { kind: 'build', title: `Fix pull request #${number}`, detail: work.join('\n\n') }, slice: `Fix pull request #${number}` };
        launched = opts.spawnWorker(info);
        if (prFixes.has(key)) Object.assign(prFixes.get(key), { logPath: info.logPath, pid: launched?.pid || null });
        // Stop pressed while the model was starting had no process to end yet: end it now.
        if (stopped() && launched?.pid && typeof opts.killWorker === 'function') { try { opts.killWorker(launched.pid); } catch { /* the wait notices the stop anyway */ } }
        if (!launched?.pid) return done('PR_FIX_FAILED', `Pull request #${number} was not fixed: ${model.label || model.id} did not start.`);
        const limit = Date.now() + 90 * 60 * 1000;
        while (Date.now() < limit && !fs.existsSync(info.exitPath) && !stopped()) {
          if (typeof opts.isProcessAlive === 'function' && !opts.isProcessAlive(launched.pid)) break;
          await new Promise(resolve => setTimeout(resolve, 3000));
        }
        // A refusal leaves the folder as it was: note it and let the next model try.
        let said = ''; try { said = fs.readFileSync(info.logPath, 'utf8').slice(-20000); } catch { /* no log */ }
        const refused = refusals.refusalReason(said);
        if (!refused || stopped()) break;
        noteCredits(model.id, refused);
        refusals.recordRefusal(store, model.id, refused, now());
        persist();
        say('PR_FIX_STARTED', `${model.label || model.id} refused the work (${String(refused).slice(0, 160)}); the next model takes over.`);
        }
        // The owner pressed Stop: nothing is checked or pushed, and the copy of the folder goes away.
        if (stopped()) return done('PR_FIX_FAILED', stoppedText);
        if (prFixes.has(key)) Object.assign(prFixes.get(key), { stage: 'Checking the result and pushing.', logPath: null });
        const result = noteKept(await pr.finishFix(item.project.folder, worktree, fix, number));
        // The worker was started because checks or conflicts were still wrong. If it
        // never wrote a result and changed nothing, that is not a finished fix.
        if (result.ok && !result.changed && !fs.existsSync(info.exitPath)) {
          const alive = typeof opts.isProcessAlive === 'function' && opts.isProcessAlive(launched.pid);
          const why = alive ? 'did not finish in time' : 'stopped before it finished';
          return done('PR_FIX_FAILED', `Pull request #${number} was not fixed: ${model.label || model.id} ${why}. Nothing was pushed.`);
        }
        // Red checks the model left as they were are not fixed, whatever it says.
        if (result.ok && !result.changed && fix.failing.length && !fix.conflicts.length)
          return done('PR_FIX_FAILED', `Pull request #${number} was not fixed: ${model.label || model.id} changed nothing, and ${fix.failing.join(', ')} still ${fix.failing.length === 1 ? 'fails' : 'fail'}.`);
        done(result.ok ? 'PR_FIX_COMPLETED' : 'PR_FIX_FAILED', result.ok
          ? `${model.label || model.id} fixed pull request #${number}: ${result.reason}`
          : `Pull request #${number} was not fixed by ${model.label || model.id}: ${result.reason} Nothing was pushed.`);
      } catch (error) {
        done('PR_FIX_FAILED', `Pull request #${number} was not fixed: ${error.message}`);
      } finally {
        // The lock waits until this attempt's copy is gone, so a retry gets a new folder.
        // A push that was refused keeps that copy: the finished commit is only there.
        try {
          if (!keepLocal) {
            await pr.removeWorktree(item.project.folder, worktree).catch(() => {});
            const copy = path.resolve(worktree);
            const copies = path.resolve(dir, 'worktrees') + path.sep;
            if (copy.toLowerCase().startsWith(copies.toLowerCase())) fs.rmSync(copy, { recursive: true, force: true });
          }
        } finally {
          prFixes.delete(key);
        }
      }
    });
    return { ok: true, started: true };
  }
  // Stop on a fix in the background: the running model is ended and nothing is pushed.
  function stopPullRequestFix(projectId, number) {
    const entry = prFixes.get(projectId + '#' + number);
    if (!entry) return { ok: false, reason: `No fix of #${number} is running.` };
    entry.stopRequested = true;
    entry.stage = 'Stopping.';
    if (entry.pid && typeof opts.killWorker === 'function') { try { opts.killWorker(entry.pid); } catch { /* the wait notices the stop anyway */ } }
    return { ok: true };
  }
  // The panel keeps one short line. A long remote refusal must not cut off the sentence that says the commit is still on this computer.
  function clipFixNote(text) {
    const value = String(text || '');
    if (value.length <= 300) return value;
    const mark = 'The commit is saved locally.';
    const at = value.indexOf(mark);
    if (at < 0) return value.slice(0, 300);
    const tail = value.slice(at);
    if (tail.length >= 300) return tail.slice(0, 300);
    const head = value.slice(0, at).slice(0, 300 - tail.length - 1).replace(/\s+\S*$/, '').trimEnd();
    return head ? head + '…' + tail : tail;
  }
  function markPullRequestFix(projectId, number, result, text) {
    store.pullRequestFixes ||= [];
    let row = store.pullRequestFixes.find(item => item && item.projectId === projectId && item.number === number);
    if (!row) { row = { projectId, number }; store.pullRequestFixes.push(row); }
    row.result = result;
    row.text = clipFixNote(text);
    row.at = now();
  }
  // The Push button keeps the pull request number on the work it opened.
  function rememberPullRequest(projectId, number, url) {
    if (typeof projectId !== 'string' || !Number.isInteger(number) || number <= 0) return { ok: false, reason: 'Pull request number required.' };
    const row = store.projects[projectId];
    const megas = (store.execution && store.execution.megaTasks || []).filter(mega => mega && mega.projectId === projectId);
    const mega = megas.find(item => item.id === (row && row.megaTaskId)) || megas.sort((a, b) => String(b.createdAt || '').localeCompare(String(a.createdAt || '')))[0];
    if (!mega) return { ok: false, reason: 'No work to attach.' };
    mega.pullRequest = number;
    if (url) mega.pullRequestUrl = String(url).slice(0, 300);
    persist();
    return { ok: true, megaTaskId: mega.id, number };
  }
  function pullRequestContext(projectId) {
    const labels = new Map(roster().map(model => [model.id, model.label || model.id]));
    const name = id => labels.get(id) || id || '';
    const works = (store.execution && store.execution.megaTasks || []).filter(mega => mega && mega.projectId === projectId && Number.isInteger(mega.pullRequest)).map(mega => ({
      number: mega.pullRequest,
      goal: String(mega.goal || mega.title || '').split(/\r?\n/)[0],
      startedAt: mega.approvedAt || mega.createdAt || null,
      completedAt: mega.completedAt || null,
      lead: name(mega.orchestratorModelId),
      steps: (store.execution.subTasks || []).filter(sub => sub && sub.megaTaskId === mega.id).map(sub => ({ title: sub.title || '', model: name(sub.assignedModelId) }))
    }));
    const fixes = (store.pullRequestFixes || []).filter(item => item && item.projectId === projectId).map(item => ({ number: item.number, result: item.result, text: item.text || '', at: item.at || null }));
    // A fix in progress says who works on it, at which stage, for how long, and what it did last (read from
    // the worker's own log, as the Crew at work card does).
    const fixing = [...prFixes.entries()].filter(([key]) => key.startsWith(projectId + '#')).map(([key, value]) => ({
      number: Number(key.slice(projectId.length + 1)), startedAt: value && value.startedAt || null, text: value && value.text || '',
      model: value && value.model || '', stage: value && value.stage || '',
      activity: value && value.logPath ? clipSummary(interpretActivity(tailLog(value.logPath, 8000), null, true) || '') : '' }));
    return { works, fixes, fixing };
  }
  function answerDecision(projectId, decisionId, answer) {
    if (decisionId && String(decisionId).startsWith('pipeline:')) {
      return decisionsInboxModule.answerDecision(store.execution, projectId, decisionId, answer, { pipelineJobs: store.pipelineJobs || [] });
    }
    const stalled = (store.execution?.decisions || []).find(item => item && item.id === decisionId && item.projectId === projectId && item.kind === 'no-progress' && !item.answer);
    const answered = bridge.answerDecision(projectId, decisionId, answer);
    if (stalled && answered?.ok) resumeAfterStall(projectId, stalled);
    return answered;
  }
  // The owner answered how to continue work that made no progress: the crew starts again from that answer.
  function resumeAfterStall(projectId, decision) {
    const previous = store.autonomy[projectId] || {};
    // Accepting work the lead kept sending back ends it: the goal is reached as the owner says.
    if (String(decision.id).startsWith('review-loop-') && decision.answer === decision.suggestion) {
      note(projectId, 'You accepted the work as it is.');
      store.autonomy[projectId] = { ...previous, enabled: true, stopReason: 'GOAL_REACHED' };
      persist();
      return;
    }
    // Until the new work is prepared the crew takes no other step: an alert about the stopped work must
    // not reach the lead meanwhile.
    const settings = store.autonomy[projectId] = { ...autonomy.createSettings(sessionId, now()), started: true, continued: previous.continued || [], approved: previous.approved || [], preparing: true };
    note(projectId, 'Owner answered how to continue: ' + decision.answer);
    persist();
    const ready = () => { delete settings.preparing; persist(); };
    if (typeof opts.prepareTask !== 'function') { ready(); return; }
    const goal = (store.execution?.megaTasks || []).find(mega => mega && mega.id === decision.megaTaskId)?.goal || '';
    Promise.resolve(opts.prepareTask(projectId, `Continue the stopped work${goal ? ' (' + String(goal).slice(0, 2000) + ')' : ''}. The owner said: ${decision.answer}`, () => autonomyActive(projectId)))
      .then(prepared => { if (!prepared?.ok) note(projectId, 'The work could not be prepared again: ' + (prepared?.reason || 'unknown reason')); ready(); })
      .catch(error => { note(projectId, 'The work could not be prepared again: ' + error.message); ready(); });
  }
  function delegateDecision(projectId, decisionId) {
    if (decisionId && String(decisionId).startsWith('pipeline:')) {
      return decisionsInboxModule.delegateDecision(store.execution, projectId, decisionId, { pipelineJobs: store.pipelineJobs || [], leadLabel: projectLeadLabel(projectId, leadModel()) });
    }
    return bridge.delegateDecision(projectId, decisionId, projectLeadLabel(projectId, leadModel()));
  }
  function setDecisionAuto(projectId, enabled) {
    store.autoDecide = store.autoDecide || {};
    store.autoDecide[projectId] = Boolean(enabled);
    persist();
    return { ok: true, autoDecide: store.autoDecide };
  }
  function setDefaultDecisionAuto(enabled) {
    store.defaultAutoDecide = Boolean(enabled);
    persist();
    return { ok: true, defaultAutoDecide: store.defaultAutoDecide };
  }
  async function decisionsInbox() {
    return decisionsInboxModule.collectDecisions({
      projects: notebookProjects(await opts.readPlan()),
      execution: store.execution,
      pipelineJobs: store.pipelineJobs || [],
      settings: { autoDecide: store.autoDecide, defaultAutoDecide: store.defaultAutoDecide }
    });
  }
  return { stopPullRequestFix, stepOutcomes: () => dir ? stepOutcomes.readStepOutcomes(dir) : [], setLeadAllowed, addToWork, clearCreditsNeeded, answerDecision, delegateDecision, setDecisionAuto, setDefaultDecisionAuto, decisionsInbox, fixPullRequest, rememberPullRequest, pullRequestContext, withTeam: (projectId, fn) => inTeam(projectId, fn), tick, archiveProject, setProjectTools, activitySessionPage, supervisorRequest, checkpointForUpdate, refreshRepositories: async () => refreshRepositoryMetadata(await opts.readPlan()), shutdown, bindAccount, invalidateAccountCache, approve, startAutoTask, resume, stop, resetWork, changeCrew, quotaWatchTick, autoSwitch, setAutoSwitch, setQuotaLimit, stopWorker, pauseAfterCurrent, setFocus, executionView: bridge.view, restoreImported, prepareForNewTask, setMode, setChatMode, setSavingMode, setModelWeight, setAutonomy, autonomyTick, setGrillPropose, skipGrill, docsFor, inspectRepository, setModelEnabled, setModelRoles, setRoleForAll, setRolesForMany, setGoldModel, setModelPolicy, setProviderPolicy, setCatalogSettings, setOrchestrator, ask, abortAsk, dispatchResearch, approveResearch, stopResearch, resumeResearch, researchReport, pidFor, snapshot: async projectId => { refreshResearch(); return snapshot(await opts.readPlan(), projectId); } };
}

module.exports = { clipSummary, openDecisionsOf, ableToVerify, refusalSentence, leadQuality, leadRanking, leadTier, jobFingerprint, createOrchestrator, pickWorker, pickWorkers, normalizeModels, jobKind, defaultInspect, jobFromFacts, planLines, dispatchPlan, listDocs, collectDocs, grillDone, tailLog, lastActivity, interpretActivity, progressKey, sliceCount, answerQuestion, parseOrder, looksLikeWork, looksLikeQuestion, packState, canOrchestrate, usageOf, planExhausted, ORCH_NAME, LABELS, stepOf, pipelineOf, crewOf, PIPELINE_STEPS, parseGrillQuestions, grillPrompt };
