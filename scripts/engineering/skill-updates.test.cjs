'use strict';
// A crew starts many sessions in an hour: together they must not use up GitHub's 60 anonymous requests.
const assert = require('node:assert/strict');
const fs = require('node:fs'); const os = require('node:os'); const path = require('node:path');
const { spawnSync } = require('node:child_process');
const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'pw-skill-updates-'));
const script = `
import sys; sys.dont_write_bytecode = True
import importlib.util, sys
spec = importlib.util.spec_from_file_location('check', sys.argv[1]); check = importlib.util.module_from_spec(spec); spec.loader.exec_module(check)
asked = []
check.fetch_json = lambda path: asked.append(path) or {'path': path}
for _ in range(3): assert check.remembered('a', 60) == {'path': 'a'}
assert asked == ['a']
check.remembered('b', 60); check.remembered('a', 0)
assert asked == ['a', 'b', 'a']
`;
try {
  const run = spawnSync(process.platform === 'win32' ? 'python' : 'python3', ['-I', '-c', script, path.join(__dirname, '..', '..', '.agents', 'check-updates.py')],
    { encoding: 'utf8', env: { ...process.env, XDG_CACHE_HOME: dir } });
  assert.equal(run.status, 0, run.stderr || String(run.error));
} finally { fs.rmSync(dir, { recursive: true, force: true }); }
console.log('PASS skill update check remembers answers');
