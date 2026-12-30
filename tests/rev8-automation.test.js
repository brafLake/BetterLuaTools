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

// The shell script of the publish job, run against a local repository and a stand-in for gh.
function publish(t, change, { leftover = false, editFails = 0 } = {}) {
  const yml = read('.github/workflows/upstream-bot.yml');
  const script = yml.slice(yml.lastIndexOf('      - run: |\n') + '      - run: |\n'.length).replace(/^ {10}/gm, '');
  const dir = temp(t);
  const origin = path.join(dir, 'origin.git'), work = path.join(dir, 'work'), made = path.join(dir, 'made');
  for (const d of [origin, work, made]) fs.mkdirSync(d);
  git(origin, 'init', '-q', '--bare', '-b', 'betterluatools');
  git(work, 'init', '-q', '-b', 'betterluatools');
  const base = commit(work, { 'scripts/a.ps1': 'one\ntwo\nthree\n', 'src/b.cs': 'b\n' });
  git(work, 'remote', 'add', 'origin', origin);
  git(work, 'push', '-q', 'origin', 'betterluatools');
  if (leftover) {
    git(work, 'checkout', '-q', '-b', 'old');
    commit(work, { 'src/b.cs': 'an earlier run\n' });
    git(work, 'push', '-q', 'origin', 'old:refs/heads/bot/v1.0.1');
    git(work, 'checkout', '-q', 'betterluatools');
  }
  change(work);
  git(work, 'add', '-A');
  git(work, 'commit', '-q', '-m', 'update');
  git(work, 'bundle', 'create', path.join(dir, 'update.bundle'), 'HEAD', '^' + base);
  git(work, 'reset', '-q', '--hard', base);
  write(work, 'out/version', '1.0.1');
  fs.copyFileSync(path.join(dir, 'update.bundle'), path.join(work, 'out/update.bundle'));
  const calls = path.join(dir, 'calls').replace(/\\/g, '/');
  const stub = `gh() {
    echo "$*" >> '${calls}'
    case "$2" in
      view) ${leftover ? 'echo true' : 'return 1'} ;;
      edit) [ "$(grep -c '^release edit' '${calls}')" -gt ${editFails} ] ;;
    esac
  }
  sleep() { :; }
  GITHUB_REF_NAME=betterluatools
  `;
  const r = spawnSync(bash, ['-c', stub + script], { cwd: work, encoding: 'utf8' });
  return { code: r.status, out: r.stdout + r.stderr, calls: fs.existsSync(calls) ? fs.readFileSync(calls, 'utf8') : '',
    moved: git(origin, 'rev-parse', 'betterluatools') !== base };
}
const ordinary = work => write(work, 'src/b.cs', 'new\n');

test('an update is published', t => {
  const r = publish(t, ordinary);
  assert.equal(r.code, 0, r.out);
  assert.ok(r.moved);
  assert.match(r.calls, /release edit btl-v1\.0\.1 --draft=false --latest/);
  assert.doesNotMatch(r.calls, /release delete/);
});

test('a script moved somewhere else still counts as touching the automation', t => {
  const r = publish(t, work => fs.renameSync(path.join(work, 'scripts/a.ps1'), path.join(work, 'src/a.ps1')));
  assert.notEqual(r.code, 0, r.out);
  assert.ok(!r.moved);
  assert.equal(r.calls, '');
});

test('what a run that stopped halfway left behind does not stop the next one', t => {
  const r = publish(t, ordinary, { leftover: true });
  assert.equal(r.code, 0, r.out);
  assert.ok(r.moved);
  assert.match(r.calls, /release delete btl-v1\.0\.1 --yes\nrelease create/);
});

test('making the release visible is tried again, and a run that cannot fails', t => {
  assert.equal(publish(t, ordinary, { editFails: 2 }).code, 0);
  const r = publish(t, ordinary, { editFails: 99 });
  assert.notEqual(r.code, 0, r.out);
  assert.equal(r.calls.match(/release edit/g).length, 20);
});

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
