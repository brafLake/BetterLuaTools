const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const script = fs.readFileSync(path.join(__dirname, '../frontend/luatools-bpm.js'), 'utf8');

function fixture() {
  let resolve, reject;
  const calls = [], dialogs = [];
  const overview = { appid: 10 };
  const gear = {
    className: 'gear',
    getBoundingClientRect: () => ({ width: 32, height: 32 }),
    __reactFiber: { memoizedProps: { overview } },
  };
  const group = {
    getBoundingClientRect: () => ({ height: 32 }),
    querySelectorAll: () => [gear, {}],
  };
  gear.parentElement = group;
  const icon = { closest: () => gear };
  const document = {
    readyState: 'loading', body: {},
    addEventListener() {},
    querySelectorAll: (selector) => selector === 'svg.SVGIcon_Settings' ? [icon] : [],
    createElement() {
      const listeners = {}, attributes = {};
      return {
        setAttribute(name, value) { attributes[name] = value; },
        getAttribute(name) { return attributes[name]; }, appendChild() {},
        addEventListener(name, fn) { listeners[name] = fn; },
        click() { listeners.click({ preventDefault() {}, stopPropagation() {} }); },
      };
    },
    createElementNS() { return { setAttribute() {}, appendChild() {} }; },
  };
  const window = {
    __LUATOOLS_DESKTOP_LIBRARY__: true,
    Millennium: { callServerMethod(plugin, method, args) {
      calls.push({ plugin, method, args });
      return new Promise((res, rej) => { resolve = res; reject = rej; });
    } },
  };
  // Expose the real activation path and replace rendering with observable spies.
  const marker = '  var api = {';
  assert.equal(script.split(marker).length, 2);
  const instrumented = script.replace(marker, `
    openFixPicker = function () { window.dialogs.push('picker'); };
    openAlert = function () { window.dialogs.push('alert'); };
    mountDesktopButtons = function () {};
    window.testApi = { state: state, makeDesktopButton: makeDesktopButton };
    ${marker}`);
  window.dialogs = dialogs;
  vm.runInNewContext(instrumented, { window, document, navigator: { language: 'en' },
    setTimeout, clearTimeout, setInterval, clearInterval, console });
  window.testApi.state.appid = 10;
  const button = window.testApi.makeDesktopButton({ gear });
  gear.previousElementSibling = button;
  return { button, overview, calls, dialogs, state: window.testApi.state,
    resolve: (value) => resolve(value), reject: (error) => reject(error) };
}

const settle = () => new Promise((resolve) => setImmediate(resolve));

test('a reply for the previous desktop game cannot open its fix picker', async () => {
  const f = fixture();
  f.button.click();
  assert.equal(f.calls.length, 1);
  assert.equal(f.calls[0].args.appid, 10);
  // React has switched games, but the periodic tick has not updated state yet.
  f.overview.appid = 20;
  f.resolve({ success: true, fixes: [{ id: 'old' }] });
  await settle();
  assert.deepEqual(f.dialogs, []);
  assert.equal(f.state.fixBusy, null);
});

test('a failed reply for the previous desktop game cannot open the cached picker', async () => {
  const f = fixture();
  f.state.fixes = [{ id: 'old' }];
  f.button.click();
  f.overview.appid = 20;
  f.reject(new Error('offline'));
  await settle();
  assert.deepEqual(f.dialogs, []);
  assert.equal(f.state.fixBusy, null);
});

test('the picker waits for the provider that has not answered yet', async () => {
  const f = fixture();
  f.button.click();
  f.resolve({ success: true, partial: true, fixes: [{ id: 'lua' }] });
  await settle();
  assert.deepEqual(f.dialogs, []);
  await new Promise((resolve) => setTimeout(resolve, 350));
  assert.equal(f.calls.length, 2);
  f.resolve({ success: true, partial: false, fixes: [{ id: 'lua' }, { id: 'onlinefix:A/a.rar' }] });
  await settle();
  assert.deepEqual(f.dialogs, ['picker']);
  assert.equal(f.state.fixes.length, 2);
});

test('the picker opens with what there is when the second answer fails', async () => {
  const f = fixture();
  f.button.click();
  f.resolve({ success: true, partial: true, fixes: [{ id: 'lua' }] });
  await new Promise((resolve) => setTimeout(resolve, 350));
  f.reject(new Error('offline'));
  await settle();
  assert.deepEqual(f.dialogs, ['picker']);
});

test('a reply for the current desktop game still opens its picker', async () => {
  const f = fixture();
  f.button.click();
  f.resolve({ success: true, fixes: [{ id: 'current' }] });
  await settle();
  assert.deepEqual(f.dialogs, ['picker']);
});
