'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const http = require('node:http');
const os = require('node:os');
const path = require('node:path');
const { execFile, spawnSync } = require('node:child_process');

// Git's bash on Windows: the bash.exe in System32 is WSL's.
const bash = ['C:/Program Files/Git/bin/bash.exe', '/bin/bash'].find(p => fs.existsSync(p));
const ours = 'a'.repeat(40), fresh = 'b'.repeat(40), dll = 'c'.repeat(40);

async function run({ app = ours, compare = [200, 'ahead'], dllCommit = dll, dispatch = 204, down = false, times = 1, signedIn = true, login = 200, command = 'check' } = {}) {
  const starts = [], leaked = [], uses = [];
  const server = http.createServer((req, res) => {
    let body = '';
    req.on('data', d => { body += d; });
    req.on('end', () => {
      const url = req.url.replace('/repos/', '');
      const send = (code, value) => { res.writeHead(code); res.end(JSON.stringify(value, null, 2)); };
      if (req.method === 'POST') { starts.push({ url, body, auth: req.headers.authorization }); return send(dispatch, {}); }
      if (req.url === '/user') { uses.push(req.headers.authorization); return send(login, {}); }
      if (req.headers.authorization) leaked.push(url);
      if (down) return send(502, {});
      if (url === 'madoiscool/LuaTools/releases/latest') return send(200, { tag_name: 'v1.4.0' });
      if (url === 'madoiscool/LuaTools/commits/v1.4.0') return send(200, { sha: app, commit: { tree: { sha: 'd'.repeat(40) } } });
      if (url === 'madoiscool/BetterSteamTools/releases/latest') return send(200, { tag_name: 'v1.1.1' });
      if (url === 'madoiscool/BetterSteamTools/commits/v1.1.1') return send(200, { sha: dllCommit, commit: { tree: { sha: 'd'.repeat(40) } }, parents: [{ sha: 'e'.repeat(40) }], files: [{ sha: 'f'.repeat(40) }] });
      if (url.startsWith('brafLake/BetterLuaTools/compare/' + app)) return send(compare[0], { status: compare[1] });
      if (url.startsWith('brafLake/BetterLuaTools/contents/bst/')) {
        const text = "param(\n    [string]$Commit = '" + dll + "'\n)";
        return send(200, { content: Buffer.from(text).toString('base64').replace(/(.{60})/g, '$1\n') });
      }
      send(500, {});
    });
  });
  await new Promise(r => server.listen(0, '127.0.0.1', r));
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'btl-watch-'));
  const gh = path.join(dir, 'gh').replace(/\\/g, '/');
  fs.writeFileSync(gh, signedIn ? '#!/bin/bash\n[ "$1 $2" = "auth token" ] && echo test-value\n' : '#!/bin/bash\nexit 1\n', { mode: 0o755 });
  let out = '';
  try {
    for (let i = 0; i < times; i++) {
      out += await new Promise(done => execFile(bash, [path.join(__dirname, '../scripts/watch-upstream.sh'), command],
        { env: { ...process.env, BTL_API: 'http://127.0.0.1:' + server.address().port, BTL_DIR: dir.replace(/\\/g, '/') } },
        (error, stdout, stderr) => done(stdout + stderr)));
    }
  } finally { server.close(); fs.rmSync(dir, { recursive: true, force: true }); }
  assert.deepEqual(leaked, [], 'the login goes only where it is needed');
  assert.ok(!out.includes('test-value'), 'the login is never printed');
  return { starts, out, uses };
}

test('nothing new starts nothing', async () => {
  const { starts, out, uses } = await run({ times: 2 });
  assert.equal(starts.length, 0);
  assert.deepEqual(uses, ['Bearer test-value', 'Bearer test-value'], 'an unused login would expire');
  assert.match(out, /nothing new/);
});

test('a new LuaTools starts the bot once a day', async () => {
  for (const compare of [[404, ''], [200, 'diverged']]) {
    const { starts, out } = await run({ app: fresh, compare, times: 2 });
    assert.equal(starts.length, 1);
    assert.equal(starts[0].url, 'brafLake/BetterLuaTools/actions/workflows/upstream-bot.yml/dispatches');
    assert.deepEqual(JSON.parse(starts[0].body), { ref: 'betterluatools' });
    assert.equal(starts[0].auth, 'Bearer test-value');
    assert.match(out, /bot started: LuaTools v1\.4\.0\n[^]*already started today/);
  }
});

test('a new BetterSteamTools starts the bot', async () => {
  const { starts, out } = await run({ dllCommit: fresh });
  assert.equal(starts.length, 1);
  assert.match(out, /bot started: BetterSteamTools v1\.1\.1/);
});

test('GitHub down is not a new version', async () => {
  assert.equal((await run({ down: true })).starts.length, 0);
  assert.equal((await run({ compare: [500, ''] })).starts.length, 0);
});

test('a refused login says so and is tried again the next hour', async () => {
  const { starts, out } = await run({ app: fresh, compare: [404, ''], dispatch: 403, times: 2 });
  assert.equal(starts.length, 2);
  assert.match(out, /refused the login/);
  assert.match((await run({ app: fresh, compare: [404, ''], signedIn: false })).out, /not signed in/);
});

test('a login that stopped working shows in the log before it is needed', async () => {
  const { out } = await run({ login: 401 });
  assert.match(out, /no longer valid/);
  assert.match(out, /nothing new/);
});

test('a rehearsal never publishes', async () => {
  const { starts } = await run({ command: 'rehearse' });
  assert.equal(starts.length, 1);
  assert.deepEqual(JSON.parse(starts[0].body),
    { ref: 'betterluatools', inputs: { publish: 'false', dll_commit: 'e'.repeat(40) } });
});

test('the script is valid and has Unix line endings', () => {
  const file = path.join(__dirname, '../scripts/watch-upstream.sh');
  assert.ok(!fs.readFileSync(file, 'utf8').includes('\r'));
  assert.equal(spawnSync(bash, ['-n', file]).status, 0);
});
