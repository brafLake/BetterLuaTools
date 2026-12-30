const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const source = fs.readFileSync(path.join(__dirname, '../frontend/luatools.js'), 'utf8').replace(/\r\n/g, '\n');
const code = source.slice(source.indexOf('  function checkForUpdates('), source.indexOf('  function checkRestartReply('));

async function check(reply) {
  const shown = [];
  let open = null;
  const context = {
    document: { querySelector: () => open },
    lt: s => s,
    ltErrorText: s => s,
    ltRpc: reply,
    // Like the real one: a second alert is ignored while one is open.
    ShowLuaToolsAlert(title, message) {
      if (open) return;
      shown.push(message);
      open = { remove() { open = null; } };
    },
  };
  vm.runInNewContext(code + 'globalThis.run = checkForUpdates;', context);
  await context.run();
  return shown;
}

test('the result takes the place of "Checking"', async () => {
  assert.deepEqual(await check(async () => '{"success":true}'), ['Checking\u2026', 'No updates available.']);
  assert.deepEqual(await check(async () => ({ success: true, message: 'Version 2 is ready' })), ['Checking\u2026', 'Version 2 is ready']);
});

test('a failure or no answer is said too', async () => {
  assert.deepEqual(await check(async () => ({ success: false, error: 'offline' })), ['Checking\u2026', 'Failed: offline']);
  assert.deepEqual(await check(async () => { throw new Error('timeout'); }), ['Checking\u2026', 'Failed: timeout']);
  assert.deepEqual(await check(async () => null), ['Checking\u2026', 'Failed: Unknown error']);
});
