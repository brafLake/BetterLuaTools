const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const source = fs.readFileSync(path.join(__dirname, '../frontend/luatools.js'), 'utf8').replace(/\r\n/g, '\n');
function section(start, end) {
  const a = source.indexOf(start);
  const b = source.indexOf(end, a);
  assert.ok(a >= 0 && b > a, 'missing source section: ' + start);
  return source.slice(a, b);
}
const settle = () => new Promise(resolve => setImmediate(resolve));
function bridge() {
  const calls = [];
  const Millennium = { callServerMethod(plugin, method, args) {
    let resolve, reject;
    const promise = new Promise((yes, no) => { resolve = yes; reject = no; });
    calls.push({ plugin, method, args, resolve, reject });
    return promise;
  } };
  return { calls, Millennium };
}
function node() {
  return {
    children: [], style: {},
    setAttribute() {},
    appendChild(child) { this.children.push(child); },
    set innerHTML(value) { this.children = []; },
  };
}
function addFixture() {
  const { calls, Millennium } = bridge();
  const timeouts = new Map();
  const elements = new Map();
  let interval, nextId = 0;
  const overlay = { querySelector(selector) {
    if (!elements.has(selector)) elements.set(selector, node());
    return elements.get(selector);
  } };
  const context = {
    window: { Millennium },
    document: { querySelector: () => overlay, createElement: node },
    setTimeout(fn, ms) { const id = ++nextId; timeouts.set(id, { fn, ms }); return id; },
    clearTimeout(id) { timeouts.delete(id); },
    setInterval(fn) { interval = fn; return ++nextId; },
    clearInterval() {},
    showTestPopup() {},
    getPageGameName: () => 'Example',
    getThemeColors: () => ({ rgbString: '1,2,3', borderRgba: '', textSecondary: '' }),
    lt: s => s,
    ltErrorText: s => s,
    addCancellationBarrier: () => null,
    runState: { inProgress: false, operation: null, pollTimer: null },
  };
  vm.runInNewContext(
    section('  function ltRpc(', '  // Store-page button') +
    section('  function startLuaToolsAdd(', '  backendLog("LuaTools script loaded")') +
    'globalThis.api = { startLuaToolsAdd, runState };', context);
  return { calls, timeouts, elements, api: context.api, tick: () => interval() };
}
async function openPicker(f) {
  f.api.startLuaToolsAdd(10);
  f.calls[0].resolve({ success: true });
  await settle();
  f.tick();
  f.calls[1].resolve({ stateAvailable: true, sourcesLoaded: true, sources: [
    { name: 'test', available: true, canDownload: true },
  ] });
  await settle();
  return f.elements.get('.luatools-api-list').children[0];
}
for (const failure of ['rejection', 'timeout', 'failed response']) {
  test('a pick can be retried after ' + failure, async () => {
    const f = addFixture();
    const item = await openPicker(f);
    item.onclick();
    assert.equal(f.calls[2].method, 'PickLuaToolsAddSource');
    if (failure === 'rejection') f.calls[2].reject(new Error('offline'));
    if (failure === 'timeout') {
      const timer = [...f.timeouts.values()].find(t => t.ms === 10000);
      assert.ok(timer);
      timer.fn();
    }
    if (failure === 'failed response') f.calls[2].resolve('{"success":false,"error":"unavailable"}');
    await settle();
    item.onclick();
    assert.equal(f.calls.filter(c => c.method === 'PickLuaToolsAddSource').length, 2);
  });
}
test('a status reply started before the pick acknowledgment cannot unlock the picker', async () => {
  const f = addFixture();
  const item = await openPicker(f);
  item.onclick();
  f.tick();
  assert.equal(f.calls[3].method, 'GetLuaToolsAddStatus');
  f.calls[2].resolve({ success: true });
  await settle();
  f.calls[3].resolve({ stateAvailable: true, sourcesLoaded: true, busy: false, sources: [
    { name: 'test', available: true, canDownload: true },
  ] });
  await settle();
  f.elements.get('.luatools-api-list').children[0].onclick();
  assert.equal(f.calls.filter(c => c.method === 'PickLuaToolsAddSource').length, 1);
  f.tick();
  f.calls[4].resolve({ stateAvailable: true, sourcesLoaded: true, busy: true, sources: [
    { name: 'test', available: true, canDownload: true, downloading: true },
  ] });
  await settle();
  assert.equal(f.elements.get('.luatools-api-list').children[0].onclick, undefined);
});
test('an acknowledged pick with no started download can be retried', async () => {
  const f = addFixture();
  const item = await openPicker(f);
  item.onclick();
  f.calls[2].resolve({ success: true });
  await settle();
  f.tick();
  f.calls[3].resolve({ stateAvailable: true, sourcesLoaded: true, busy: false, sources: [
    { name: 'test', available: true, canDownload: true },
  ] });
  await settle();
  f.elements.get('.luatools-api-list').children[0].onclick();
  assert.equal(f.calls.filter(c => c.method === 'PickLuaToolsAddSource').length, 2);
});
test('a timed out pick ignores its eventual reply', async () => {
  const f = addFixture();
  const item = await openPicker(f);
  item.onclick();
  [...f.timeouts.values()].find(t => t.ms === 10000).fn();
  await settle();
  item.onclick();
  f.calls[2].resolve({ success: true });
  await settle();
  f.calls[3].reject(new Error('second attempt failed'));
  await settle();
  item.onclick();
  assert.equal(f.calls.filter(c => c.method === 'PickLuaToolsAddSource').length, 3);
});

function removeFixture() {
  const { calls, Millennium } = bridge();
  let appid = 10, confirm, refreshes = 0;
  const alerts = [];
  let resets = 0;
  const removeBtn = { style: {} };
  const context = {
    Millennium, window: {}, removeBtn, overlay: { remove() {} },
    getStoreAppId: () => appid,
    t: (_key, fallback) => fallback,
    backendLog() {},
    addLuaToolsButton() { refreshes++; },
    resetBpmStorePresence() { resets++; },
    ShowLuaToolsAlert(...args) { alerts.push(args); },
    showLuaToolsConfirm(_title, _message, yes) { confirm = yes; },
    showSettingsPopup() {},
  };
  const block = section('        try {\n          // The game of this very page.', '\n      });');
  vm.runInNewContext('function openMenu() {\n' + block + '\n} openMenu();', context);
  return { calls, context, removeBtn, alerts, navigate(id) { appid = id; },
    confirm: () => confirm(), refreshes: () => refreshes, resets: () => resets };
}
async function startDelete(f) {
  f.calls[0].resolve({ success: true, exists: true });
  await settle();
  f.removeBtn.onclick({ preventDefault() {} });
  f.confirm();
  assert.equal(f.calls[1].method, 'DeleteLuaToolsForApp');
}
test('a late presence response does not expose removal on another game', async () => {
  const f = removeFixture();
  f.navigate(20);
  f.calls[0].resolve({ success: true, exists: true });
  await settle();
  assert.equal(f.removeBtn.style.display, undefined);
});
for (const result of ['success', 'failure']) {
  test('a late delete ' + result + ' leaves the current game alone', async () => {
    const f = removeFixture();
    await startDelete(f);
    f.navigate(20);
    f.context.window.__LuaToolsGameAdded = true;
    if (result === 'success') f.calls[1].resolve({ success: true });
    else f.calls[1].reject(new Error('offline'));
    await settle();
    assert.equal(f.context.window.__LuaToolsGameAdded, true);
    assert.equal(f.refreshes(), 0);
    assert.equal(f.alerts.length, 0);
  });
}
test('a delete for the current game still refreshes the interface', async () => {
  const f = removeFixture();
  await startDelete(f);
  f.calls[1].resolve({ success: true });
  await settle();
  assert.equal(f.context.window.__LuaToolsGameAdded, false);
  assert.equal(f.refreshes(), 1);
  assert.equal(f.resets(), 1); // Big Picture asks again whether the game is added
  assert.equal(f.alerts.length, 1);
});

for (const [name, sources, finished] of [
  ['an empty source list', [], true],
  ['a list where nothing can be downloaded', [{ name: 'a', available: false, canDownload: false }], false],
]) {
  test(name + ' explains itself instead of staying silent', async () => {
    const f = addFixture();
    f.api.startLuaToolsAdd(10);
    f.calls[0].resolve({ success: true });
    await settle();
    f.tick();
    f.calls[1].resolve({ stateAvailable: true, sourcesLoaded: true, checking: false, sources });
    await settle();
    assert.equal(f.elements.get('.luatools-status').textContent,
      'No download source is available for this game.');
    assert.equal(f.api.runState.inProgress, !finished);
    if (finished) assert.equal(f.elements.get('.luatools-hide-btn').textContent, 'Close');
  });
}

test('every store language has every text the script asks for', () => {
  const context = {};
  vm.runInNewContext(section('  const LT_LOCALES', '  function ltGetLocaleStrings') +
    'globalThis.locales = LT_LOCALES;', context);
  const asked = [...source.matchAll(/\blt\(\s*"((?:[^"\\]|\\.)*)"\s*\)/g)]
    .map(m => JSON.parse('"' + m[1] + '"'));
  for (const [code, raw] of Object.entries(context.locales)) {
    const strings = typeof raw === 'string' ? JSON.parse(raw) : raw;
    assert.deepEqual(asked.filter(k => !strings[k]), [], code);
  }
});

for (const bigPicture of [true, false]) {
  test((bigPicture ? 'Big Picture restores the row' : 'the desktop store leaves an added game') +
    ' after Steam redraws the store block', () => {
    let changed, scheduled, rebuilt = 0;
    vm.runInNewContext(
      section('  if (typeof MutationObserver !== "undefined") {\n    let mutationTimeout;',
        '  function showLoadedAppsPopup'), {
        window: { __LUATOOLS_IS_BIG_PICTURE__: bigPicture, __LuaToolsGameAdded: true },
        MutationObserver: class { constructor(fn) { changed = fn; } observe() {} },
        document: {
          documentElement: {},
          querySelector: s => (s.includes('#FeatureTarget_interest-buttons') ? {} : null),
          getElementById: () => null,
        },
        setTimeout: fn => { scheduled = fn; }, clearTimeout() {},
        updateButtonTranslations() {}, addLuaToolsButton() { rebuilt++; },
      });
    changed();
    scheduled();
    assert.equal(rebuilt, bigPicture ? 1 : 0);
  });
}

test('a failed Big Picture removal is described with translated text', async () => {
  const { calls, Millennium } = bridge();
  const shown = [];
  let confirm;
  const context = {
    window: { Millennium }, lt: s => s, t: (key) => 'translated ' + key,
    getStoreAppId: () => 10, showBpmConfirm: (title, message, onConfirm) => { confirm = onConfirm; },
    ShowLuaToolsAlert: (title, message) => shown.push(message),
  };
  vm.runInNewContext(section('  function confirmRemoveViaLuaToolsBpm(', '  function renderBigPictureStoreButtons') +
    'globalThis.remove = confirmRemoveViaLuaToolsBpm;', context);
  context.remove(10);
  confirm();
  calls[0].resolve({ success: false });
  await settle();
  assert.deepEqual(shown, ['translated menu.remove.failure']);
});

function restartFixture() {
  const { calls, Millennium } = bridge();
  const shown = [];
  let confirm;
  const context = {
    window: { Millennium }, Millennium, lt: s => s, t: s => s,
    showLuaToolsConfirm: (title, message, onConfirm) => { confirm = onConfirm; },
    showBpmConfirm: (title, message, onConfirm) => { confirm = onConfirm; },
    ShowLuaToolsAlert: (title, message) => shown.push(message),
  };
  vm.runInNewContext(
    section('  function ltErrorText(', '  // Translations are loaded by') +
    section('  function askRestartConfirmation()', '  let settingsMenuPending') +
    section('  function askRestartBigPictureConfirmation(', '  function confirmRemoveViaLuaToolsBpm(') +
    'globalThis.api = { askRestartConfirmation, askRestartBigPictureConfirmation };', context);
  return { calls, shown, api: context.api, confirm: () => confirm() };
}
for (const ask of ['askRestartConfirmation', 'askRestartBigPictureConfirmation']) {
  test(ask + ' says when Steam could not be restarted', async () => {
    const f = restartFixture();
    f.api[ask](10);
    f.confirm();
    f.calls[0].reject(new Error('LuaTools did not respond'));
    await settle();
    await settle();
    assert.deepEqual(f.shown, ["Could not restart Steam.\nBetterLuaTools didn't answer. Check that the app is open and try again."]);
  });
}

test('a refused add without a reason does not show English text', async () => {
  const f = addFixture();
  f.api.startLuaToolsAdd(10);
  f.calls[0].resolve({ success: false });
  await settle();
  assert.equal(f.elements.get('.luatools-status').textContent, 'Failed: Unknown error');
  assert.doesNotMatch(source, /Error\([^)]*"(Request failed|request failed|Could not cancel)/);
});
