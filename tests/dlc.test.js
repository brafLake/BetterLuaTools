const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const read = name => fs.readFileSync(path.join(__dirname, '../frontend/' + name), 'utf8').replace(/\r\n/g, '\n');
const bpm = read('luatools-bpm.js');
const store = read('luatools.js');
const settle = () => new Promise(resolve => setImmediate(resolve));
const DLC = [{ appid: 11, name: 'Expansion', state: 'missing' }, { appid: 12, name: 'Soundtrack', state: 'off' },
  { appid: 13, name: 'Artbook', state: 'included' }];
const REPLY = { success: true, dlc: [DLC[0]], all: DLC, cost: 1 };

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
  const timers = [];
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
      tickDesktop: tickDesktop, resetPage: resetPage, openFixPicker: openFixPicker };
    window.t.checkPresence = checkAdded;
    var api = {`), { window, document, navigator: { language: 'en' }, console,
    Date: { now: () => now }, setTimeout: (fn, ms) => { if (ms === 4000 || ms === 1000) timers.push(fn); return 1; }, clearTimeout() {}, setInterval: () => 1, clearInterval() {} });
  const t = window.t;
  const answer = async (method, value) => {
    const call = calls.find(c => c.method === method && !c.done);
    assert.ok(call, 'expected a call to ' + method + ', got ' + calls.map(c => c.method));
    call.done = true; call.resolve(value); await settle();
  };
  return { t, window, document, Element, calls, answer, runTimers: () => timers.splice(0).forEach(fn => fn()), press(el) { now += 1000; el.dispatch('vgp_onok'); },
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
  f.option = label => f.t.state.modal.btns.find(b => b.textContent.includes(label));
  return f;
}
async function withDlc(f) {
  f.t.setAdded(true);
  await f.answer('GetNewDlc', REPLY);
}
async function startUpdate(f, tickOff) {
  await withDlc(f);
  f.button('dlc').focus();
  f.press(f.button('dlc'));
  if (tickOff) f.press(f.option('Soundtrack'));
  f.press(f.option('Install'));
  await f.answer('UpdateGameDlc', { success: true });
}

test('the button shows for bought and added games with DLC, asked once per state', async () => {
  const f = gamePage();
  f.t.setAdded(false);
  assert.ok(f.button('add'), 'the other buttons do not wait for the DLC answer');
  assert.ok(!f.button('dlc'));
  await f.answer('GetNewDlc', REPLY);
  assert.equal(f.button('dlc').getAttribute('aria-label'), 'Install DLCs (1)');
  f.t.setAdded(false);
  assert.equal(f.count('GetNewDlc'), 1);
  f.t.setAdded(true);
  assert.equal(f.count('GetNewDlc'), 2);
  await f.answer('GetNewDlc', { success: true, dlc: [], all: [DLC[1], DLC[2]], cost: 0 });
  assert.equal(f.button('dlc').getAttribute('aria-label'), 'Install DLCs', 'one that is switched off can be put back');
});

for (const [name, reply] of [
  ['app 1.0.4', { success: true }], ['an empty list', { success: true, dlc: [], all: [] }],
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
  await f.answer('GetNewDlc', REPLY);
  assert.equal(f.t.state.dlcList.length, 0);
});

test('the dialog lists every DLC, ticks only what can be chosen, and B leaves it', async () => {
  const f = gamePage();
  await withDlc(f);
  f.button('dlc').focus();
  f.press(f.button('dlc'));
  assert.match(f.text(), /uses 1 of today's downloads/);
  assert.equal(f.t.state.modal.btns.map(b => b.textContent).join('|'),
    '☑ Expansion — Missing|☐ Soundtrack — Turned off|✓ Artbook — Unlocked|Install|Cancel');
  f.press(f.option('Artbook'));
  f.press(f.option('Soundtrack'));
  assert.equal(f.option('Soundtrack').textContent, '☑ Soundtrack — Turned off');
  assert.equal(f.option('Artbook').textContent, '✓ Artbook — Unlocked');
  f.back(f.t.state.modal.btns[0]);
  assert.equal(f.count('UpdateGameDlc'), 0);
  assert.equal(f.document.activeElement, f.button('dlc'));
});

test('only the ticked DLC are sent, and nothing ticked sends nothing', async () => {
  const f = gamePage();
  await withDlc(f);
  f.press(f.button('dlc'));
  f.press(f.option('Expansion'));
  f.press(f.option('Install'));
  assert.equal(f.count('UpdateGameDlc'), 0);
  f.press(f.option('Soundtrack'));
  f.press(f.option('Install'));
  await settle();
  assert.equal(f.calls.find(c => c.method === 'UpdateGameDlc').args.dlc.join(), '12');
});

test('with every DLC unlocked there is no button, and it goes away after the last install', async () => {
  const f = gamePage();
  f.t.setAdded(true);
  await f.answer('GetNewDlc', { success: true, dlc: [], all: [DLC[2]], cost: 0 });
  assert.ok(!f.button('dlc'));
  assert.ok(f.button('remove'));

  const g = gamePage();
  await startUpdate(g, true);
  await g.answer('GetLuaToolsAddStatus', { success: true, installed: true, dlcAdded: 2 });
  await g.answer('GetNewDlc', { success: true, dlc: [], all: DLC.map(d => ({ ...d, state: 'included' })), cost: 0 });
  assert.ok(!g.button('dlc'));
});

for (const [state, message] of [
  [{ dlcAdded: 1 }, 'DLCs added: 1\nSteam will download the content.'],
  [{ dlcAdded: 0, dlcMissing: [{ appid: 11, name: 'Expansion' }] }, 'The source does not have: Expansion'],
  [{ dlcAdded: 0 }, 'The source does not have this DLC yet.'],
  [{ dlcAdded: 1, dlcMissing: [{ appid: 12, name: 'Soundtrack' }] },
    'DLCs added: 1\nCould not update the DLCs. Soundtrack\nSteam will download the content.'],
]) {
  test('an install ending with ' + JSON.stringify(state) + ' says so and asks again', async () => {
    const f = gamePage();
    await startUpdate(f, !!state.dlcAdded && !!state.dlcMissing);
    await f.answer('GetLuaToolsAddStatus', { success: true, installed: true, ...state });
    assert.equal(f.text(), message);
    await f.answer('GetNewDlc', REPLY);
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
  ['login', 'Sign in to your account in the app first.'],
]) {
  test('a refusal with code ' + code + ' is explained', async () => {
    const f = gamePage();
    await withDlc(f);
    f.press(f.button('dlc'));
    f.press(f.option('Install'));
    await f.answer('UpdateGameDlc', { success: false, code });
    assert.equal(f.text().split('\n')[0], message);
    assert.equal(f.count('GetLuaToolsAddStatus'), 0);
  });
}

test('the desktop library adds the button beside the gear, also for a bought game', async () => {
  const f = load(true);
  const bar = new f.Element('div'); f.document.body.appendChild(bar);
  const group = new f.Element('div'); bar.appendChild(group);
  f.document.body.getBoundingClientRect = group.getBoundingClientRect = bar.getBoundingClientRect = () => ({ width: 1200, height: 32 });
  const gear = new f.Element('div'); group.appendChild(gear);
  f.window.slots = [{ gear, before: gear, group, overview: { appid: 10 } }];
  f.t.tickDesktop();
  await f.answer('GetNewDlc', REPLY);
  await f.answer('GetGameFixes', { success: true, fixes: [{ id: 'f' }] });
  f.t.tickDesktop();
  assert.equal(group.children.map(c => c.getAttribute('data-ltbpm-kind')).join(), 'dlc,fix,');
  f.press(group.children[0]);
  assert.match(f.t.state.modal.btns[0].textContent, /Expansion/);
});

// ── Remove, and uninstall with it ──
function desktopPage() {
  const f = load(true);
  const bar = new f.Element('div'); f.document.body.appendChild(bar);
  const group = new f.Element('div'); bar.appendChild(group);
  f.document.body.getBoundingClientRect = group.getBoundingClientRect = bar.getBoundingClientRect = () => ({ width: 1200, height: 32 });
  const gear = new f.Element('div'); group.appendChild(gear);
  f.window.slots = [{ gear, before: gear, group, overview: { appid: 10 } }];
  f.kinds = () => group.children.map(c => c.getAttribute('data-ltbpm-kind')).filter(Boolean).join();
  f.button = kind => group.querySelector('[data-ltbpm-kind="' + kind + '"]');
  f.text = () => f.t.state.modal.dialog.children[1].textContent;
  f.labels = () => f.t.state.modal.btns.map(b => b.textContent).join('|');
  f.option = label => f.t.state.modal.btns.find(b => b.textContent.includes(label));
  f.tick = async () => { f.runTimers(); await settle(); };
  return f;
}
// Steam's command, which is in the window that opened ours.
function steam(f) {
  const s = { asked: [], stopped: 0 };
  f.window.opener = { SteamClient: { Installs: {
    OpenUninstallWizard: (...args) => s.asked.push(JSON.stringify(args)),
    RegisterForShowFailedUninstall: cb => { s.refuse = cb; return { unregister: () => s.stopped++ }; },
  } } };
  return s;
}
const HAS = (exists, installed) => ({ success: true, exists, installed });
async function askRemoval(f, installed) {
  f.t.tickDesktop();
  await f.answer('HasLuaToolsForApp', HAS(true, installed));
  f.press(f.button('remove'));
  await f.answer('HasLuaToolsForApp', HAS(true, installed));
}

test('the desktop library has Remove at the right of Fix, only for an added game', async () => {
  const f = desktopPage();
  f.t.tickDesktop();
  await f.answer('GetGameFixes', { success: true, fixes: [{ id: 'f' }] });
  f.t.tickDesktop();
  assert.equal(f.kinds(), 'fix', 'not known yet');
  await f.answer('HasLuaToolsForApp', HAS(true, true));
  assert.equal(f.kinds(), 'fix,remove');
  const g = desktopPage();
  g.t.tickDesktop();
  await g.answer('HasLuaToolsForApp', HAS(false, true));
  g.t.tickDesktop();
  assert.equal(g.kinds(), '', 'bought');
});

test('an installed game is uninstalled by Steam first, and removed once it is gone', async () => {
  const f = desktopPage(), s = steam(f);
  await askRemoval(f, true);
  assert.equal(f.labels(), 'Cancel|Remove and uninstall');
  f.press(f.option('uninstall'));
  assert.deepEqual(s.asked, ['[[10],"0",true]']);
  assert.match(f.text(), /Uninstalling/);
  for (const installed of [true, false, true, false]) {
    await f.tick();
    await f.answer('HasLuaToolsForApp', HAS(true, installed));
    assert.equal(f.count('DeleteLuaToolsForApp'), 0, 'not before it is certain');
  }
  await f.tick();
  await f.answer('HasLuaToolsForApp', HAS(true, false));
  await f.answer('DeleteLuaToolsForApp', { success: true });
  assert.match(f.text(), /uninstalled and removed/);
  assert.equal(f.kinds(), '');
  assert.equal(s.stopped, 1);
  assert.equal(f.t.state.removeFlow, null);
});

test('nothing is removed when Steam does not uninstall', async () => {
  const f = desktopPage(), s = steam(f);
  await askRemoval(f, true);
  f.press(f.option('uninstall'));
  s.refuse(99); // another game's
  await f.tick();
  await f.answer('HasLuaToolsForApp', HAS(true, true));
  assert.match(f.text(), /Uninstalling/);
  s.refuse(10);
  await f.tick();
  await f.answer('HasLuaToolsForApp', HAS(true, true));
  assert.match(f.text(), /nothing was removed/);
  assert.equal(f.count('DeleteLuaToolsForApp'), 0);
  assert.equal(f.kinds(), 'remove');
});

test('cancel leaves everything, and asks Steam nothing', async () => {
  const f = desktopPage(), s = steam(f);
  await askRemoval(f, true);
  f.press(f.option('Cancel'));
  assert.equal(s.asked.length, 0);
  assert.equal(f.count('DeleteLuaToolsForApp'), 0);
  assert.equal(f.t.state.removeFlow, null);
});

for (const [name, installed, withSteam] of [['not installed', false, true], ['without the command of Steam', true, false]]) {
  test('a game ' + name + ' is only removed', async () => {
    const f = desktopPage();
    if (withSteam) steam(f);
    await askRemoval(f, installed);
    assert.equal(f.labels(), 'Cancel|Remove');
    f.press(f.option('Remove'));
    await f.answer('DeleteLuaToolsForApp', { success: true });
    assert.match(f.text(), /removed via BetterLuaTools/);
  });
}

test('the question does not open over another game', async () => {
  const f = desktopPage();
  steam(f);
  f.t.tickDesktop();
  await f.answer('HasLuaToolsForApp', HAS(true, true));
  f.press(f.button('remove'));
  f.window.slots[0].overview.appid = 20;
  f.t.tickDesktop();
  for (const c of f.calls.filter(c => c.method === 'HasLuaToolsForApp' && !c.done)) { c.done = true; c.resolve(HAS(true, true)); }
  await settle();
  assert.equal(f.t.state.modal, null);
});

test('Big Picture asks the same', async () => {
  const f = gamePage(), s = steam(f);
  f.t.setAdded(true);
  f.press(f.button('remove'));
  await f.answer('HasLuaToolsForApp', HAS(true, true));
  f.press(f.option('Remove and uninstall'));
  assert.equal(s.asked.length, 1);
});

for (const [name, page] of [['the desktop library', desktopPage], ['Big Picture', gamePage]]) {
  test('the applied fix can be removed from the list and from another fix, in ' + name, async () => {
    const f = page();
    const fixes = [{ id: 'a', title: 'A', hasFix: true, canApply: true },
      { id: 'onlinefix:B/b.rar', title: 'B', hasFix: true, applied: true, canRevert: true }];
    f.t.state.appid = 10;
    f.t.state.fixes = fixes;
    const labels = () => f.t.state.modal.btns.map(b => b.textContent);
    f.t.openFixPicker();
    assert.equal(labels().slice(-2).join('|'), 'Revert fix|Cancel');
    f.press(f.option('Revert fix'));
    assert.equal(labels().join('|'), 'Cancel|Revert fix', 'asks first');
    assert.equal(f.count('RevertGameFix'), 0);
    f.press(f.option('Cancel'));
    f.t.openFixPicker();
    f.press(f.t.state.modal.btns[0]);
    assert.equal(labels().join('|'), 'Apply fix|Revert fix|Cancel');
    assert.match(f.text(), /B.*applied/);
    f.press(f.option('Revert fix'));
    f.press(f.option('Revert fix'));
    assert.equal(f.calls.find(c => c.method === 'RevertGameFix').args.fix, 'onlinefix:B/b.rar');
    f.t.state.fixes = [fixes[0], { ...fixes[1], applied: false, canRevert: false }];
    f.t.openFixPicker();
    assert.ok(!labels().includes('Revert fix'), 'nothing applied');
  });
}

function storePage(bigPicture) {
  const { document, Element } = makeDom();
  const calls = [], confirms = [], added = [];
  let mounted = 0;
  const row = new Element('div');
  const context = {
    window: { __LUATOOLS_IS_BIG_PICTURE__: bigPicture, __LuaToolsGameAdded: true },
    ensureLuaToolsStyles() {}, closeSettingsOverlay() {}, getThemeColors: () => ({}), setTimeout() {},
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

test('the desktop store puts the button before Restart and installs what is ticked', async () => {
  const f = storePage(false);
  const stack = new f.Element('div'); f.document.body.appendChild(stack);
  const restart = new f.Element('button'); restart.className = 'btn luatools-restart-button';
  stack.appendChild(restart);
  f.api.ensureStoreDlc();
  f.api.ensureStoreDlc();
  assert.equal(f.calls.length, 1);
  f.calls[0].resolve(REPLY);
  await settle();
  const button = stack.children[0];
  assert.equal(button.className, 'btn luatools-dlc-button');
  assert.equal(button.firstChild.textContent, 'Install DLCs ({n})'.replace('{n}', 1));
  button.dispatch('click');
  const buttons = f.document.body.querySelector('.luatools-dlc-overlay').querySelectorAll('button');
  assert.equal(buttons.map(b => b.textContent).join('|'),
    '☑ Expansion — Not added|☐ Soundtrack — Turned off|✓ Artbook — Unlocked|Install|Cancel');
  buttons[1].dispatch('click');
  buttons[3].dispatch('click');
  assert.equal(f.added[0][2].map(d => d.appid).join(), '11,12');
  assert.ok(!f.document.body.querySelector('.luatools-dlc-overlay'));
});

test('the store shows no button when every DLC is unlocked', async () => {
  for (const [states, shown] of [[['included', 'included'], 0], [['included', 'off'], 1]]) {
    const all = states.map((state, i) => ({ appid: 11 + i, name: 'D' + i, state }));
    const f = storePage(false);
    const stack = new f.Element('div'); f.document.body.appendChild(stack);
    const restart = new f.Element('button'); restart.className = 'btn luatools-restart-button';
    stack.appendChild(restart);
    f.api.ensureStoreDlc();
    f.calls[0].resolve({ success: true, all, cost: 0 });
    await settle();
    assert.equal(stack.children.length, 1 + shown);

    const b = storePage(true); // Big Picture draws its row again only when there is something to show
    b.api.ensureStoreDlc();
    b.calls[0].resolve({ success: true, all, cost: 0 });
    await settle();
    assert.equal(b.mounted(), shown);
  }
});

test('the store ignores a late DLC answer and shows nothing for app 1.0.4', async () => {
  const f = storePage(true);
  f.api.ensureStoreDlc();
  f.context.appid = 20;
  f.calls[0].resolve(REPLY);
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
      addCancellationBarrier: () => null, askStoreDlcAgain: () => askedAgain++, storeDlcResult: (picked, st) => 'DLCs added: ' + st.dlcAdded,
      runState: { inProgress: false, operation: null, pollTimer: null },
    };
    vm.runInNewContext(section('  function ltRpc(', '  // Store-page button') +
      section('  function startLuaToolsAdd(', '  backendLog("LuaTools script loaded")') +
      'startLuaToolsAdd(10, null, [{ appid: 11 }]);', context);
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

test('the store result names what the source lacks and never claims an install', () => {
  const context = { lt: s => s };
  vm.runInNewContext(store.slice(store.indexOf('  function storeDlcResult('),
    store.indexOf('  function storeDlcMissing(')) + 'globalThis.api = storeDlcResult;', context);
  const picked = [{ appid: 11, state: 'missing' }, { appid: 12, state: 'off' }];
  assert.equal(context.api(picked, { dlcAdded: 0, dlcMissing: [{ appid: 11, name: 'Expansion' }] }),
    'The source does not have: Expansion\nSteam will download the content.');
  assert.equal(context.api(picked, { dlcAdded: 0, dlcMissing: [{ appid: 12, name: 'Soundtrack' }] }),
    'Could not update the DLCs. Soundtrack');
});

test('with a price per DLC the cost follows what is ticked', async () => {
  const f = gamePage();
  f.t.setAdded(true);
  const two = [DLC[0], { appid: 14, name: 'Levels', state: 'missing' }, DLC[1]];
  await f.answer('GetNewDlc', { success: true, dlc: [], all: two, cost: 2, perDlc: true });
  f.press(f.button('dlc'));
  assert.match(f.text(), /uses 2 of/);
  f.press(f.option('Levels'));
  assert.match(f.text(), /uses 1 of/);
  f.press(f.option('Expansion'));
  f.press(f.option('Soundtrack'));
  assert.doesNotMatch(f.text(), /downloads/);
});

test('a pending answer is asked again, a few times at most', async () => {
  const f = gamePage();
  f.t.setAdded(true);
  for (let i = 0; i < 6; i++) {
    await f.answer('GetNewDlc', { success: true, dlc: [], all: [], pending: true });
    f.runTimers();
  }
  assert.equal(f.count('GetNewDlc'), 6);
});

test('a store page left open asks again whether its game is added', () => {
  let now = 100000, page = 10;
  const asked = [];
  const context = {
    window: { __LUATOOLS_IS_BIG_PICTURE__: true, __ltBpmPresenceCheckedAppId: 10 }, document: { hidden: false },
    Date: { now: () => now }, getStoreAppId: () => page, ask: id => asked.push(id),
  };
  vm.runInNewContext(store.slice(store.indexOf('  var __ltBpmPresenceAt = 0;'),
    store.indexOf('  function checkBpmStorePresence(appid)'))
    + 'function checkBpmStorePresence(id) { ask(id); } __ltBpmPresenceAt = 100000; globalThis.recheck = recheckBpmStorePresence;', context);
  now += 14000; context.recheck();
  assert.deepEqual(asked, []);
  now += 2000; context.document.hidden = true; context.recheck();
  assert.deepEqual(asked, []);
  context.document.hidden = false; context.recheck(); context.recheck(); // the second while the first is unanswered
  assert.deepEqual(asked, [10]);
  context.window.__ltBpmPresenceCheckedAppId = 10; page = 20; context.recheck();
  assert.deepEqual(asked, [10]); // another page asks by itself
});
