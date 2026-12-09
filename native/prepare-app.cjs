'use strict';
// Copies the app files the native program reads next to it: models.json, the starter notebook, the chat
// page served to the phone and the browser, and the licence and documents. Since job 56 the native app
// runs only the C# engine, so Node's own files (server.cjs, planwharf.cjs, engine/ and the other Node
// modules, the launch scripts) are not copied.
const fs = require('node:fs');
const path = require('node:path');
const { execFileSync } = require('node:child_process');
const root = path.resolve(__dirname, '..');
const target = path.resolve(process.argv[2] || path.join(__dirname, 'app'));
const { appFile } = require(path.join(root, 'engine', 'app-updates.cjs'));
const pageScripts = new Set(['chat-ui.js', 'work-summary.js']);
function nativeFile(name) {
  if (!appFile(name)) return false;
  if (name.startsWith('engine/') || /\.(?:cjs|cmd|sh)$/.test(name) || name === 'Planwharf.exe') return false;
  if (name.endsWith('.js')) return pageScripts.has(name);
  return true;
}
const names = execFileSync('git', ['ls-files', '-z'], { cwd: root, encoding: 'utf8' }).split('\0').filter(name => name && nativeFile(name));
if (!names.includes('models.json')) throw new Error('models.json is missing: the C# engine cannot start without it.');
fs.rmSync(target, { recursive: true, force: true });
for (const name of names) { const to = path.join(target, name); fs.mkdirSync(path.dirname(to), { recursive: true }); fs.copyFileSync(path.join(root, name), to); }
console.log(`Copied ${names.length} app files into ${target}.`);
module.exports = { nativeFile };
