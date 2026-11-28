'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { spawnSync } = require('node:child_process');
const { run } = require('./runner.cjs');

function immediateExit(dir, code) {
  if (process.platform === 'win32') {
    const compiler = path.join(process.env.WINDIR || 'C:/Windows', 'Microsoft.NET', 'Framework64', 'v4.0.30319', 'csc.exe');
    assert.ok(fs.existsSync(compiler), '.NET Framework compiler is needed for the stdin fixture');
    const source = path.join(dir, 'exit-' + code + '.cs');
    const exe = path.join(dir, 'exit-' + code + '.exe');
    fs.writeFileSync(source, 'class ExitNow { static int Main() { return ' + code + '; } }\n');
    const built = spawnSync(compiler, ['/nologo', '/out:' + exe, source], { encoding: 'utf8' });
    assert.equal(built.status, 0, built.stdout + built.stderr);
    return exe;
  }
  const file = path.join(dir, 'exit-' + code);
  fs.writeFileSync(file, '#!/bin/sh\nexit ' + code + '\n', { mode: 0o700 });
  return file;
}

function waitForStatus(file) {
  const started = Date.now();
  return new Promise((resolve, reject) => {
    const timer = setInterval(() => {
      if (fs.existsSync(file) && /STATUS:/.test(fs.readFileSync(file, 'utf8'))) {
        clearInterval(timer);
        resolve(fs.readFileSync(file, 'utf8'));
        return;
      }
      if (Date.now() - started > 15000) {
        clearInterval(timer);
        reject(new Error('worker result was not written'));
      }
    }, 20);
  });
}

async function launch(exe, code) {
  const saved = process.env.PLANWHARF_CODEX;
  const savedExit = process.exitCode;
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'pw-stdin-'));
  const folder = path.join(dir, 'work');
  fs.mkdirSync(folder);
  const result = path.join(folder, 'result.txt');
  const job = path.join(dir, 'job.json');
  fs.writeFileSync(job, JSON.stringify({
    linkedFolder: folder,
    folder,
    result,
    title: 'Stdin race',
    detail: 'prompt '.repeat(20000),
    worker: 'Fixture',
    attempt: 'stdin-' + code,
    model: { provider: 'codex', cli: 'gpt-fixture', alwaysApprove: true }
  }));
  process.env.PLANWHARF_CODEX = exe;
  try {
    run(['node', 'runner', '--job-file', job]);
    return await waitForStatus(result);
  } finally {
    if (saved === undefined) delete process.env.PLANWHARF_CODEX;
    else process.env.PLANWHARF_CODEX = saved;
    process.exitCode = savedExit;
    fs.rmSync(dir, { recursive: true, force: true });
  }
}

test('a CLI that exits 0 before reading stdin is still a completed worker', async () => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'pw-stdin-bin-'));
  try {
    const body = await launch(immediateExit(dir, 0), 0);
    assert.match(body, /STATUS: COMPLETE/);
    assert.equal(process.exitCode || 0, 0);
  } finally {
    fs.rmSync(dir, { recursive: true, force: true });
  }
});

test('a CLI that exits non-zero is still a failed worker', async () => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'pw-stdin-bin-'));
  try {
    const body = await launch(immediateExit(dir, 2), 2);
    assert.match(body, /STATUS: FAILED/);
    assert.match(body, /EXIT: 2/);
  } finally {
    fs.rmSync(dir, { recursive: true, force: true });
    process.exitCode = undefined;
  }
});
