'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { spawnSync } = require('node:child_process');

// Git's bash on Windows: the bash.exe in System32 is WSL's.
const bash = ['C:/Program Files/Git/bin/bash.exe', '/bin/bash'].find(p => fs.existsSync(p));
const root = path.join(__dirname, '..');
const read = file => fs.readFileSync(path.join(root, file), 'utf8').replace(/\r\n/g, '\n');
const windows = { skip: process.platform !== 'win32' && 'Windows PowerShell' };

function temp(t) {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'btl-bot-'));
  t.after(() => fs.rmSync(dir, { recursive: true, force: true }));
  return dir;
}
function git(dir, ...args) {
  const r = spawnSync('git', ['-C', dir, '-c', 'user.name=t', '-c', 'user.email=t@t', '-c', 'core.autocrlf=false', ...args], { encoding: 'utf8' });
  assert.equal(r.status, 0, r.stderr);
  return r.stdout.trim();
}
function write(dir, file, text) {
  fs.mkdirSync(path.dirname(path.join(dir, file)), { recursive: true });
  fs.writeFileSync(path.join(dir, file), text);
}
function commit(dir, files) {
  for (const [file, text] of Object.entries(files)) write(dir, file, text);
  git(dir, 'add', '-A');
  git(dir, 'commit', '-q', '-m', 'x');
  return git(dir, 'rev-parse', 'HEAD');
}

// Invoke-Editor of the bot, with an AI that edits nothing.
test('a configuration file upstream brought is not taken for an edit of the AI', windows, t => {
  const dir = temp(t);
  const repo = path.join(dir, 'repo');
  fs.mkdirSync(repo);
  git(repo, 'init', '-q');
  commit(repo, { 'src/b.cs': 'b\n', 'AGENTS.md': 'upstream\n' });
  write(dir, 'run.ps1', `
$ErrorActionPreference = 'Stop'
$ast = [System.Management.Automation.Language.Parser]::ParseFile($args[0], [ref]$null, [ref]$null)
$names = 'Invoke-Native', 'Invoke-Git', 'Remove-AgentConfig', 'Get-Tree', 'Invoke-Editor'
foreach ($f in $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $true)) {
    if ($names -contains $f.Name) { . ([scriptblock]::Create($f.Extent.Text)) }
}
function Write-Step($Text) { }
function Invoke-Ai($Dir) { Remove-AgentConfig $Dir; 'DONE' }
$AiSetup = @{ ignore = @('AGENTS.md') }
[void](Invoke-Editor $args[1] '^src/' 'task' @())
`);
  const r = spawnSync('powershell.exe', ['-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', path.join(dir, 'run.ps1'),
    path.join(root, 'scripts/Invoke-UpstreamBot.ps1'), repo], { encoding: 'utf8' });
  assert.equal(r.status, 0, r.stdout + r.stderr);
});
