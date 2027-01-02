const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const source = fs.readFileSync(path.join(__dirname, '../frontend/luatools.js'), 'utf8').replace(/\r\n/g, '\n');
const gamepad = source.slice(0, source.indexOf('// LUATOOLS MAIN CODE'));

// The app injects the script again every second until the page says it is ready.
test('injecting again into a page still loading keeps one controller layer', () => {
  const added = [];
  const listen = (type) => added.push(type);
  const style = {};
  const context = vm.createContext({
    window: { location: { pathname: '/gamepad/app/1' }, addEventListener: listen },
    document: { readyState: 'loading', documentElement: { className: '' }, head: { appendChild: () => added.push('style') },
      createElement: () => style, addEventListener: listen },
    navigator: { userAgent: '', getGamepads: () => [] },
    console: { log() {} },
  });
  vm.runInContext(gamepad, context);
  vm.runInContext(gamepad, context);
  assert.deepEqual(added, ['style', 'DOMContentLoaded']);
});

test('a new add replaces the popup left by the one before', () => {
  const body = [];
  const element = () => {
    const el = { children: [], style: {}, className: '', setAttribute() {}, appendChild(c) { this.children.push(c); },
      remove() { const i = body.indexOf(this); if (i >= 0) body.splice(i, 1); } };
    return el;
  };
  const start = source.indexOf('  function showTestPopup()');
  const end = source.indexOf('  // Fixes Results popup', start);
  const context = vm.createContext({
    window: {},
    document: { createElement: element, body: { appendChild: (el) => body.push(el) },
      querySelector: (s) => body.find((el) => '.' + el.className === s) || null },
    runState: { operation: {} },
    ensureLuaToolsStyles() {}, ensureFontAwesome() {}, setTimeout() {},
    getThemeColors: () => ({}), lt: (s) => s,
  });
  vm.runInContext(source.slice(start, end) + 'globalThis.show = showTestPopup;', context);
  context.show();
  const first = body[0];
  context.show();
  assert.equal(body.length, 1);
  assert.notEqual(body[0], first);
});
