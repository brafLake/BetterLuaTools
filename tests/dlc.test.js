const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const read = name => fs.readFileSync(path.join(__dirname, '../frontend/' + name), 'utf8').replace(/\r\n/g, '\n');
const bpm = read('luatools-bpm.js');
const store = read('luatools.js');
const settle = () => new Promise(resolve => setImmediate(resolve));
const DLC = [{ appid: 11, name: 'Expansion' }, { appid: 12, name: 'Soundtrack' }];

// A DOM just large enough for our row, our dialogs and Steam's desktop icon bar.
function makeDom() {
  const document = { readyState: 'loading', addEventListener() {}, removeEventListener() {} };
  class Element {
    constructor(tag) {
      this.tagName = tag.toUpperCase(); this.children = []; this.parentElement = null;
      this.attrs = {}; this.style = {}; this.listeners = {}; this.className = ''; this.textContent = '';
      const has = c => this.className.split(' ').includes(c);
      this.classList = {
        add: (...xs) => xs.forEach(x => { if (!has(x)) this.className += ' ' + x; }),
        remove: (...xs) => { this.className = this.className.split(' ').filter(c => !xs.includes(c)).join(' '); },
        contains: has, toggle: (c, on) => (on ? this.classList.add(c) : this.classList.remove(c)),
      };
    }
    setAttribute(k, v) { this.attrs[k] = String(v); }
    getAttribute(k) { return this.attrs[k] ?? null; }
    removeAttribute(k) { delete this.attrs[k]; }
    appendChild(el) { return this.insertBefore(el, null); }
    insertBefore(el, ref) {
      if (el.parentElement) el.remove();
      this.children.splice(ref ? this.children.indexOf(ref) : this.children.length, 0, el);
      el.parentElement = this; return el;
    }
    get previousElementSibling() {
      const c = this.parentElement?.children; return c ? c[c.indexOf(this) - 1] || null : null;
    }
    get lastElementChild() { return this.children.at(-1) || null; }
    get firstChild() { return this.children[0] || null; }
    contains(el) { return this === el || this.children.some(c => c.contains(el)); }
    get isConnected() { return document.body.contains(this); }
    remove() {
      if (!this.parentElement) return;
      if (this.contains(document.activeElement)) document.activeElement = document.body;
      this.parentElement.children.splice(this.parentElement.children.indexOf(this), 1);
      this.parentElement = null;
    }
    addEventListener(type, cb) { (this.listeners[type] ||= []).push(cb); }
    dispatch(type, props = {}) {
      const e = { type, stopped: false, ...props, preventDefault() {}, stopPropagation() { this.stopped = true; } };
      for (let el = this; el && !e.stopped; el = el.parentElement)
        for (const cb of el.listeners[type] || []) cb(e);
    }
    focus() { document.activeElement = this; }
    matches(selector) {
      return selector.split(',').some(part => {
        const last = part.trim().split(' ').at(-1);
        const kind = last.match(/\[data-ltbpm-kind(?:="([^"]+)")?\]/);
        if (kind) return kind[1] ? this.attrs['data-ltbpm-kind'] === kind[1] : 'data-ltbpm-kind' in this.attrs;
        if (last.startsWith('.')) return this.classList.contains(last.slice(1));
        if (last === '*') return true;
        return this.tagName === 'BUTTON' || this.attrs.role === 'button';
      });
    }
    querySelectorAll(s) { return this.children.flatMap(c => [...(c.matches(s) ? [c] : []), ...c.querySelectorAll(s)]); }
    querySelector(s) { return this.querySelectorAll(s)[0] || null; }
    cloneNode(deep) {
      const copy = new Element(this.tagName); copy.attrs = { ...this.attrs };
      if (deep) this.children.forEach(c => copy.appendChild(c.cloneNode(true)));
      return copy;
    }
  }
  document.body = new Element('body'); document.head = new Element('head');
  document.activeElement = document.body;
  document.createElement = tag => new Element(tag);
  document.createElementNS = (ns, tag) => new Element(tag);
  document.getElementById = () => null;
  document.querySelectorAll = s => document.body.querySelectorAll(s);
  document.querySelector = s => document.body.querySelector(s);
  return { document, Element };
}

function load(desktop) {
  const { document, Element } = makeDom();
  let now = 10000;
  const calls = [];
  const window = {
    __LUATOOLS_DESKTOP_LIBRARY__: desktop,
    Millennium: { callServerMethod: (plugin, method, args) => new Promise((resolve, reject) => {
      calls.push({ method, args, resolve, reject });
    }) },
  };
  vm.runInNewContext(bpm.replace('  var api = {', `
    findDesktopSlots = function () { return window.slots; };
    window.t = { state: state, mountRow: mountRow, setAdded: setAdded, handleAddStatus: handleAddStatus,
      tickDesktop: tickDesktop, resetPage: resetPage };
    window.t.checkPresence = checkAdded;
    var api = {`), { window, document, navigator: { language: 'en' }, console,
    Date: { now: () => now }, setTimeout: () => 1, clearTimeout() {}, setInterval: () => 1, clearInterval() {} });
  const t = window.t;
  const answer = async (method, value) => {
    const call = calls.find(c => c.method === method && !c.done);
    assert.ok(call, 'expected a call to ' + method + ', got ' + calls.map(c => c.method));
    call.done = true; call.resolve(value); await settle();
  };
  return { t, window, document, Element, calls, answer, press(el) { now += 1000; el.dispatch('vgp_onok'); },
    back(el) { now += 1000; el.dispatch('vgp_oncancel'); },
    count: method => calls.filter(c => c.method === method).length };
}

function gamePage() {
  const f = load(false);
  class Nav {
    constructor(tree, parent) { this.m_Tree = tree; this.m_Parent = parent; }
    SetProperties() {} OnMount(el) { this.m_element = el; } OnUnmount() {}
  }
  const root = new f.Element('div'); f.document.body.appendChild(root);
  const tree = { m_Root: { m_element: root } };
  const column = new Nav(tree, null); column.m_element = root;
  const wrap = new f.Element('div'); root.appendChild(wrap);
  const play = new f.Element('button'); wrap.appendChild(play); play.appendChild(new f.Element('div'));
  const wrapper = new Nav(tree, column); wrapper.m_element = wrap;
  Object.assign(f.t.state, { appid: 10, playNode: new Nav(tree, wrapper), playBtn: play, nativeWrap: wrap });
  f.button = kind => f.t.state.rowEl?.querySelector('[data-ltbpm-kind="' + kind + '"]');
  f.text = () => f.t.state.modal.dialog.children[1].textContent;
  return f;
}
async function withDlc(f) {
  f.t.setAdded(true);
  await f.answer('GetNewDlc', { success: true, dlc: DLC });
}
async function startUpdate(f) {
  await withDlc(f);
  f.button('dlc').focus();
  f.press(f.button('dlc'));
  f.press(f.t.state.modal.btns[0]);
  await f.answer('UpdateGameDlc', { success: true });
}

test('the button shows only for an added game with new DLC, and is asked once per page', async () => {
  const f = gamePage();
  f.t.setAdded(false);
  assert.equal(f.count('GetNewDlc'), 0);
  f.t.setAdded(true);
  assert.ok(f.button('remove'), 'the other buttons do not wait for the DLC answer');
  assert.ok(!f.button('dlc'));
  await f.answer('GetNewDlc', { success: true, dlc: DLC });
  assert.equal(f.button('dlc').getAttribute('aria-label'), 'Update DLCs (2)');
  f.t.setAdded(true);
  assert.equal(f.count('GetNewDlc'), 1);
});

for (const [name, reply] of [
  ['app 1.0.4', { success: true }], ['an empty list', { success: true, dlc: [] }],
  ['a failure', { success: false, error: 'boom' }], ['bad JSON', '{'],
]) {
  test(name + ' shows no button and no error', async () => {
    const f = gamePage();
    f.t.setAdded(true);
    await f.answer('GetNewDlc', reply);
    assert.ok(!f.button('dlc'));
    assert.equal(f.t.state.modal, null);
  });
}

test('a late DLC answer of another game is ignored', async () => {
  const f = gamePage();
  f.t.setAdded(true);
  f.t.state.appid = 20;
  await f.answer('GetNewDlc', { success: true, dlc: DLC });
  assert.equal(f.t.state.newDlc.length, 0);
});

test('the dialog names the DLC and B leaves it without updating, focus back on the button', async () => {
  const f = gamePage();
  await withDlc(f);
  f.button('dlc').focus();
  f.press(f.button('dlc'));
  assert.match(f.text(), /Expansion\nSoundtrack[\s\S]*today's downloads/);
  assert.equal(f.t.state.modal.btns.map(b => b.textContent).join(), 'Update,Cancel');
  f.back(f.t.state.modal.btns[0]);
  assert.equal(f.count('UpdateGameDlc'), 0);
  assert.equal(f.document.activeElement, f.button('dlc'));
});

for (const [added, message, stays] of [
  [2, 'DLCs added: 2', false], [0, 'The source does not have this DLC yet.', true],
]) {
  test('an update ending with ' + added + ' says so and asks again', async () => {
    const f = gamePage();
    await startUpdate(f);
    await f.answer('GetLuaToolsAddStatus', { success: true, installed: true, dlcAdded: added });
    assert.equal(f.text(), message);
    await f.answer('GetNewDlc', { success: true, dlc: stays ? DLC : [] });
    assert.equal(!!f.button('dlc'), stays);
    f.press(f.t.state.modal.btns[0]);
    assert.ok(f.t.state.rowEl.contains(f.document.activeElement), 'focus stays in our row');
  });
}

test('cancelling an update uses the add cancel', async () => {
  const f = gamePage();
  await startUpdate(f);
  f.back(f.t.state.modal.btns[0]);
  await settle();
  assert.equal(f.count('CancelAddViaLuaTools'), 1);
  assert.equal(f.count('DeleteLuaToolsForApp'), 0);
});

for (const [code, message] of [
  ['fix', 'Revert the fix first, then update the DLCs.'],
  ['busy', 'Another operation is running for this game. Try again in a moment.'],
  ['notAdded', 'Could not update the DLCs.'],
]) {
  test('a refusal with code ' + code + ' is explained', async () => {
    const f = gamePage();
    await withDlc(f);
    f.press(f.button('dlc'));
    f.press(f.t.state.modal.btns[0]);
    await f.answer('UpdateGameDlc', { success: false, code });
    assert.equal(f.text().split('\n')[0], message);
    assert.equal(f.count('GetLuaToolsAddStatus'), 0);
  });
}

test('the desktop library adds the button beside the gear only for an added game', async () => {
  for (const exists of [true, false]) {
    const f = load(true);
    const bar = new f.Element('div'); f.document.body.appendChild(bar);
    const group = new f.Element('div'); bar.appendChild(group);
    f.document.body.getBoundingClientRect = group.getBoundingClientRect = bar.getBoundingClientRect = () => ({ width: 1200, height: 32 });
    const gear = new f.Element('div'); group.appendChild(gear);
    f.window.slots = [{ gear, before: gear, group, overview: { appid: 10 } }];
    f.t.tickDesktop();
    await f.answer('HasLuaToolsForApp', { success: true, exists });
    if (!exists) { assert.equal(f.count('GetNewDlc'), 0); continue; }
    await f.answer('GetNewDlc', { success: true, dlc: DLC });
    await f.answer('GetGameFixes', { success: true, fixes: [{ id: 'f' }] });
    f.t.tickDesktop();
    assert.deepEqual(group.children.map(c => c.getAttribute('data-ltbpm-kind')), ['dlc', 'fix', null]);
    f.press(group.children[0]);
    assert.match(f.t.state.modal.dialog.children[1].textContent, /Expansion/);
  }
});

function storePage(bigPicture) {
  const { document, Element } = makeDom();
  const calls = [], confirms = [], added = [];
  let mounted = 0;
  const row = new Element('div');
  const context = {
    window: { __LUATOOLS_IS_BIG_PICTURE__: bigPicture, __LuaToolsGameAdded: true },
    document: Object.assign(document, { getElementById: () => row }),
    appid: 10, getStoreAppId: () => context.appid,
    lt: s => s, ltRpc: (method, args) => new Promise((resolve, reject) => calls.push({ method, args, resolve, reject })),
    showBpmConfirm: (title, message, onConfirm, label) => confirms.push({ message, onConfirm, label }),
    showLuaToolsConfirm: (title, message, onConfirm, onCancel, label) => confirms.push({ message, onConfirm, label }),
    startLuaToolsAdd: (...args) => added.push(args),
    mountBigPictureStoreButtons: () => mounted++,
  };
  vm.runInNewContext(store.slice(store.indexOf('  var storeDlc ='),
    store.indexOf('  // ── Controller navigation for the BPM store row')) +
    'globalThis.api = { ensureStoreDlc, onStoreDlcClick, list: () => storeDlc.list };', context);
  return { context, calls, confirms, added, document, Element, api: context.api, mounted: () => mounted };
}

test('the desktop store puts the button before Restart and asks before updating', async () => {
  const f = storePage(false);
  const stack = new f.Element('div'); f.document.body.appendChild(stack);
  const restart = new f.Element('button'); restart.className = 'btn luatools-restart-button';
  stack.appendChild(restart);
  f.api.ensureStoreDlc();
  f.api.ensureStoreDlc();
  assert.equal(f.calls.length, 1);
  f.calls[0].resolve({ success: true, dlc: DLC });
  await settle();
  const button = stack.children[0];
  assert.equal(button.className, 'btn luatools-dlc-button');
  assert.equal(button.firstChild.textContent, 'Update DLCs (2)');
  button.dispatch('click');
  assert.match(f.confirms[0].message, /Expansion\nSoundtrack/);
  assert.equal(f.confirms[0].label, 'Update');
  assert.equal(f.added.length, 0);
  f.confirms[0].onConfirm();
  assert.deepEqual(f.added[0], [10, null, true]);
});

test('the store ignores a late DLC answer and shows nothing for app 1.0.4', async () => {
  const f = storePage(true);
  f.api.ensureStoreDlc();
  f.context.appid = 20;
  f.calls[0].resolve({ success: true, dlc: DLC });
  await settle();
  assert.equal(f.api.list().length, 0);
  f.api.ensureStoreDlc();
  f.calls[1].resolve({ success: true });
  await settle();
  assert.equal(f.api.list().length, 0);
});

test('the store update popup calls UpdateGameDlc and reports the result', async () => {
  const section = (a, b) => store.slice(store.indexOf(a), store.indexOf(b, store.indexOf(a)));
  for (const [reply, text] of [
    [{ success: false, code: 'fix' }, 'Revert the fix first, then update the DLCs.'],
    [{ success: true }, 'DLCs added: 1'],
  ]) {
    const calls = [], elements = {};
    let tick, askedAgain = 0;
    const node = () => ({ style: {}, set innerHTML(v) {} });
    const overlay = { querySelector: s => (elements[s] ||= node()) };
    const context = {
      window: { Millennium: { callServerMethod: (p, method) => new Promise(resolve => calls.push({ method, resolve })) } },
      document: { querySelector: s => (s === '.luatools-overlay' ? overlay : null) },
      setTimeout: () => 1, clearTimeout() {}, setInterval: fn => { tick = fn; return 1; }, clearInterval() {},
      showTestPopup() {}, getPageGameName: () => 'x', lt: s => s, ltErrorText: s => s,
      addCancellationBarrier: () => null, askStoreDlcAgain: () => askedAgain++,
      runState: { inProgress: false, operation: null, pollTimer: null },
    };
    vm.runInNewContext(section('  function ltRpc(', '  // Store-page button') +
      section('  function startLuaToolsAdd(', '  backendLog("LuaTools script loaded")') +
      'startLuaToolsAdd(10, null, true);', context);
    assert.equal(calls[0].method, 'UpdateGameDlc');
    calls[0].resolve(reply);
    await settle();
    if (reply.success) {
      tick();
      calls[1].resolve({ success: true, installed: true, dlcAdded: 1 });
      await settle();
      assert.equal(askedAgain, 1);
    }
    assert.equal(elements['.luatools-status'].textContent, text);
    assert.equal(context.runState.inProgress, false);
  }
});

const INCLUDED = { success: true, exists: false, includedIn: 5 };

test('a DLC of an added base game is shown as included, not as Add', async () => {
  const f = gamePage();
  f.t.state.added = null;
  f.t.checkPresence(10);
  await f.answer('HasLuaToolsForApp', INCLUDED);
  const button = f.button('add');
  assert.equal(button.getAttribute('aria-label'), 'Included in the base game');
  assert.equal(button.getAttribute('aria-disabled'), 'true');
  assert.ok(!f.button('remove'));
  button.focus();
  f.press(button);
  assert.equal(f.count('StartLuaToolsAdd'), 0);
  assert.equal(f.t.state.modal, null);
  assert.equal(f.document.activeElement, button);
});

test('without includedIn the DLC page offers Add as before', async () => {
  const f = gamePage();
  f.t.state.added = null;
  f.t.checkPresence(10);
  await f.answer('HasLuaToolsForApp', { success: true, exists: false });
  assert.equal(f.button('add').getAttribute('aria-label'), 'Add via BetterLuaTools');
});

test('the store remembers an included DLC per app id and marks its button', () => {
  const f = storePage(false);
  const context = { window: {}, lt: s => s };
  vm.runInNewContext(store.slice(store.indexOf('  function noteIncluded('),
    store.indexOf('  window.__ltBpmOnGameAdded = function')) + 'globalThis.api = { noteIncluded, markIncluded };', context);
  context.api.noteIncluded(10, INCLUDED);
  assert.equal(context.window.__LuaToolsIncludedApp, 10);
  context.api.noteIncluded(10, { success: true, exists: false });
  assert.equal(context.window.__LuaToolsIncludedApp, 0);
  const button = new f.Element('button');
  context.api.markIncluded(button);
  assert.equal(button.title, 'Included in the base game');
  assert.equal(button.getAttribute('aria-disabled'), 'true');
});
