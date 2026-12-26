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

test('Big Picture store keeps Remove on an added game after the page address changes', async () => {
  const row = { attrs: {}, parentElement: null };
  const layout = { column: {} };
  const rendered = [];
  const window = {
    __LUATOOLS_IS_BIG_PICTURE__: true,
    location: { href: 'https://store.steampowered.com/app/220/' },
    Millennium: { callServerMethod: () => Promise.resolve({ success: true, exists: true }) },
  };
  const context = {
    window,
    document: { getElementById: () => (row.parentElement ? row : null) },
    setTimeout, clearTimeout,
    getStoreAppId: () => 220,
    clearBpmStrayButtons() {},
    findBigPictureInterestLayout: () => layout,
    renderBigPictureStoreButtons(appid, added) {
      rendered.push(added ? 'remove' : 'add');
      row.parentElement = layout.column;
      row.getAttribute = k => (k === 'data-appid' ? String(appid) : added ? '1' : '0');
    },
    ensureTranslationsLoaded: () => Promise.resolve(),
    updateButtonTranslations() {},
    addLuaToolsButton() { context.mountBigPictureStoreButtons(); },
  };
  vm.createContext(context);
  vm.runInContext(
    'var __ltBpmAppId = null, __ltBpmPresenceRequest = null, __ltBpmPresenceRetry = null, storeDlc = { appid: null, list: [] };\n' +
    'function storeDlcMark() { return "0"; }\n' +
    section('  function resetBpmStorePresence(', '  window.__ltBpmOnGameAdded') +
    section('  function checkBpmStorePresence(', '  // Overlay and keyboard helpers') +
    'let lastUrl = window.location.href;\n' +
    section('  function checkUrlChange(', '  // Check URL changes periodically'), context);

  context.mountBigPictureStoreButtons();
  await settle();
  assert.equal(rendered.at(-1), 'remove');

  window.location.href += '#app_reviews_hash'; // same game, another address
  context.checkUrlChange();
  await settle(); await settle();
  context.mountBigPictureStoreButtons();
  assert.equal(rendered.at(-1), 'remove', 'renders: ' + rendered.join(','));
});

for (const bigPicture of [true, false]) {
  test('a new address ' + (bigPicture ? 'keeps' : 'clears') + ' the added mark in the ' +
    (bigPicture ? 'Big Picture' : 'desktop') + ' store button pass', () => {
    const window = { __LUATOOLS_IS_BIG_PICTURE__: bigPicture, __LuaToolsGameAdded: true,
      __LuaToolsLastUrl: 'a', location: { href: 'b' } };
    vm.runInNewContext('let lastButtonCheckTime = 0; const BUTTON_CHECK_THROTTLE = 500;\n' +
      section('  function addLuaToolsButton(', '    ensureHeaderButton();') + '}\naddLuaToolsButton(true);', {
      window, ensureTranslationsLoaded: () => ({ then() {} }),
    });
    assert.equal(window.__LuaToolsGameAdded, bigPicture);
  });
}
