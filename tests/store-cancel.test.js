const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const source = fs.readFileSync(path.join(__dirname, '../frontend/luatools.js'), 'utf8');
function section(start, end) {
  const a = source.indexOf(start);
  const b = source.indexOf(end, a);
  assert.ok(a >= 0 && b > a, 'missing source section: ' + start);
  return source.slice(a, b);
}
function fixture() {
  const calls = [], timers = new Map();
  let timerId = 0;
  const window = { Millennium: { callServerMethod(plugin, method, args) {
    let resolve, reject;
    const promise = new Promise((yes, no) => { resolve = yes; reject = no; });
    calls.push({ plugin, method, args, resolve, reject });
    return promise;
  } } };
  const context = {
    window, document: { querySelector() { return null; } },
    setTimeout(fn) { const id = ++timerId; timers.set(id, fn); return id; },
    clearTimeout(id) { timers.delete(id); },
    setInterval() { return ++timerId; }, clearInterval() {},
    showTestPopup() {}, getPageGameName() { return 'Example'; },
  };
  const code = section('  function ltRpc(', '  // Store-page button') +
    section('  function startLuaToolsAdd(', '  backendLog("LuaTools script loaded")') +
    section('  const addCancellations =', '  // Games Database') +
    'globalThis.api = { startLuaToolsAdd, cancelOperation, runState };';
  vm.runInNewContext(code, context);
  return { calls, api: context.api, timers };
}
const settle = () => new Promise(resolve => setImmediate(resolve));

test('cancel during Start waits for its acknowledgment before sending Cancel', async () => {
  const f = fixture();
  f.api.startLuaToolsAdd(10);
  const operation = f.api.runState.operation;
  f.api.cancelOperation(operation);
  assert.equal(f.api.runState.inProgress, false);
  assert.deepEqual(f.calls.map(c => c.method), ['StartLuaToolsAdd']);
  f.calls[0].resolve({ success: true });
  await settle();
  assert.deepEqual(f.calls.map(c => c.method), ['StartLuaToolsAdd', 'CancelAddViaLuaTools']);
  f.calls[1].resolve({ success: true });
  await settle();
});

test('a new add for the same app waits for Cancel, and an old close cannot cancel it', async () => {
  const f = fixture();
  f.api.startLuaToolsAdd(10);
  const old = f.api.runState.operation;
  f.api.cancelOperation(old);
  f.api.startLuaToolsAdd(10);
  const current = f.api.runState.operation;
  f.api.cancelOperation(old);
  assert.equal(f.api.runState.operation, current);
  f.calls[0].resolve({ success: true });
  await settle();
  assert.deepEqual(f.calls.map(c => c.method), ['StartLuaToolsAdd', 'CancelAddViaLuaTools']);
  f.calls[1].resolve({ success: true });
  await settle();
  assert.deepEqual(f.calls.map(c => c.method), ['StartLuaToolsAdd', 'CancelAddViaLuaTools', 'StartLuaToolsAdd']);
  f.calls[2].resolve({ success: true });
  await settle();
});

test('cancelling a queued retry prevents its Start without affecting another app', async () => {
  const f = fixture();
  f.api.startLuaToolsAdd(10);
  f.api.cancelOperation(f.api.runState.operation);
  f.api.startLuaToolsAdd(10);
  f.api.cancelOperation(f.api.runState.operation);
  f.api.startLuaToolsAdd(20);
  assert.deepEqual(f.calls.map(c => [c.method, c.args.appid]), [['StartLuaToolsAdd', 10], ['StartLuaToolsAdd', 20]]);
  f.calls[0].resolve({ success: true });
  f.calls[1].resolve({ success: true });
  await settle();
  f.calls[2].resolve({ success: true });
  await settle();
  assert.deepEqual(f.calls.map(c => [c.method, c.args.appid]), [
    ['StartLuaToolsAdd', 10], ['StartLuaToolsAdd', 20], ['CancelAddViaLuaTools', 10],
  ]);
});

test('an unconfirmed cancellation is retried before starting the same app', async () => {
  const f = fixture();
  f.api.startLuaToolsAdd(10);
  f.api.cancelOperation(f.api.runState.operation);
  f.calls[0].resolve({ success: true });
  await settle();
  f.calls[1].reject(new Error('offline'));
  await settle();
  f.api.startLuaToolsAdd(10);
  assert.deepEqual(f.calls.map(c => c.method), ['StartLuaToolsAdd', 'CancelAddViaLuaTools', 'CancelAddViaLuaTools']);
  f.calls[2].resolve({ success: true });
  await settle();
  assert.equal(f.calls[3].method, 'StartLuaToolsAdd');
  f.calls[3].resolve({ success: true });
  await settle();
});
