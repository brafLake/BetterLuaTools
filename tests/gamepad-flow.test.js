const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const source = fs.readFileSync(path.join(__dirname, '../frontend/luatools-bpm.js'), 'utf8');

// A small DOM and a simulated Steam navigation bridge. The plugin receives Steam's
// vgp events; the bridge maps standard Gamepad API buttons to those events.
function fixture() {
  let now = 10000;
  const calls = [], timers = [];
  const document = { readyState: 'loading', addEventListener() {}, removeEventListener() {} };
  class Element {
    constructor(tag) {
      this.tagName = tag.toUpperCase();
      this.children = []; this.parentElement = null; this.attrs = {}; this.listeners = {};
      const classes = new Set();
      this.classList = { add: (...xs) => xs.forEach(x => classes.add(x)),
        remove: (...xs) => xs.forEach(x => classes.delete(x)), contains: x => classes.has(x) };
    }
    setAttribute(k, v) { this.attrs[k] = String(v); }
    getAttribute(k) { return this.attrs[k] ?? null; }
    removeAttribute(k) { delete this.attrs[k]; }
    appendChild(el) {
      if (el.parentElement) el.remove();
      this.children.push(el); el.parentElement = this; return el;
    }
    contains(el) { return this === el || this.children.some(c => c.contains(el)); }
    get isConnected() { return document.body.contains(this); }
    remove() {
      if (!this.parentElement) return;
      const p = this.parentElement; p.children.splice(p.children.indexOf(this), 1); this.parentElement = null;
      if (this.contains(document.activeElement)) document.activeElement = document.body;
    }
    addEventListener(type, cb) { (this.listeners[type] ||= []).push(cb); }
    dispatch(type, props = {}) {
      const e = { type, target: this, defaultPrevented: false, stopped: false, ...props,
        preventDefault() { this.defaultPrevented = true; }, stopPropagation() { this.stopped = true; } };
      for (let el = this; el; el = el.parentElement) {
        for (const cb of el.listeners[type] || []) cb(e);
        if (e.stopped) break;
      }
      return e;
    }
    focus() {
      if (document.activeElement === this) return;
      if (document.activeElement) document.activeElement.dispatch('blur');
      document.activeElement = this; this.dispatch('focus');
    }
    matches(selector) {
      if (selector === '[role="button"], button') return this.tagName === 'BUTTON' || this.attrs.role === 'button';
      if (selector === '*') return true;
      const kind = selector.match(/\[data-ltbpm-kind="([^"]+)"\]/);
      if (kind) return this.attrs['data-ltbpm-kind'] === kind[1];
      return this.getAttribute('data-ltbpm-kind') !== null;
    }
    querySelectorAll(selector) {
      return this.children.flatMap(c => [...(c.matches(selector) ? [c] : []), ...c.querySelectorAll(selector)]);
    }
    querySelector(selector) { return this.querySelectorAll(selector)[0] || null; }
    cloneNode(deep) {
      const copy = new Element(this.tagName);
      copy.attrs = { ...this.attrs };
      if (deep) this.children.forEach(c => copy.appendChild(c.cloneNode(true)));
      return copy;
    }
  }
  document.body = new Element('body'); document.head = new Element('head');
  document.activeElement = document.body;
  document.createElement = tag => new Element(tag);
  document.getElementById = id => document.head.children.find(el => el.id === id) || null;
  document.querySelectorAll = () => [];
  document.querySelector = () => null;
  const root = new Element('div'); document.body.appendChild(root);
  const row = new Element('div'); root.appendChild(row);
  const opener = new Element('button'); opener.setAttribute('data-ltbpm-kind', 'restart'); row.appendChild(opener);
  const gamepad = { buttons: Array.from({ length: 16 }, () => ({ pressed: false })) };
  const navigator = { language: 'en', getGamepads: () => [gamepad] };
  const window = { Millennium: { callServerMethod(plugin, method, args) {
    calls.push({ method, args }); return Promise.resolve({ success: true });
  } } };
  const marker = '  var api = {';
  assert.equal(source.split(marker).length, 2);
  const instrumented = source.replace(marker, `
    findPlayTarget = function () { return window.testTarget; };
    window.testApi = { state: state, bindActivation: bindActivation, onRestartClick: onRestartClick,
      ensureModalFocus: ensureModalFocus, tick: tick, window: window,
      startFixApply: startFixApply, cancelFixFlow: cancelFixFlow,
      mountRow: mountRow, onAddClick: onAddClick, handleAddStatus: handleAddStatus, openAlert: openAlert };
    ${marker}`);
  vm.runInNewContext(instrumented, { window, document, navigator, console,
    Date: { now: () => now }, setTimeout: fn => { timers.push(fn); return timers.length; },
    clearTimeout() {}, setInterval() {}, clearInterval() {} });
  const api = window.testApi;
  api.state.appid = 10; api.state.lastRootEl = root;
  api.state.rowEl = row;
  api.bindActivation(opener, () => api.onRestartClick(10));
  opener.focus();
  let previous = Array(16).fill(false);
  function poll() {
    const buttons = navigator.getGamepads()[0].buttons;
    buttons.forEach((b, i) => {
      if (!b.pressed || previous[i]) return;
      const active = document.activeElement;
      if (i === 0) active.dispatch('vgp_onok');
      if (i === 1) active.dispatch('vgp_oncancel');
      if (i === 15 || i === 13 || i === 14 || i === 12) {
        const btns = api.state.modal?.btns;
        if (btns) {
          const step = i === 15 || i === 13 ? 1 : -1;
          const at = btns.indexOf(active);
          btns[(at + step + btns.length) % btns.length].focus();
        }
      }
    });
    previous = buttons.map(b => b.pressed);
  }
  function press(i) { gamepad.buttons[i].pressed = true; poll(); gamepad.buttons[i].pressed = false; poll(); }
  return { api, document, opener, calls, press, poll, advance: ms => { now += ms; }, timers, root, Element };
}

test('controller cancel restores the opener and never restarts Steam', () => {
  const f = fixture();
  f.press(0);
  assert.ok(f.api.state.modal);
  assert.equal(f.document.activeElement, f.api.state.modal.btns[0]);
  f.advance(500); f.press(1);
  assert.equal(f.api.state.modal, null);
  assert.equal(f.document.activeElement, f.opener);
  assert.equal(f.calls.length, 0);
});

test('controller navigation and confirm invoke restart once despite synthetic click', () => {
  const f = fixture();
  f.press(0);
  const modal = f.api.state.modal;
  f.advance(500); f.press(15);
  assert.equal(f.document.activeElement, modal.btns[1]);
  f.press(0);
  modal.btns[1].dispatch('click');
  assert.equal(f.api.state.modal, null);
  assert.deepEqual(f.calls.map(c => c.method), ['RestartSteamBigPicture']);
  assert.equal(f.document.activeElement, f.opener);
});

test('opening guard ignores early input without swallowing the next valid confirmation', () => {
  const f = fixture();
  f.press(0);
  const modal = f.api.state.modal;
  f.advance(340); f.press(15); f.press(0);
  assert.equal(f.api.state.modal, modal);
  f.advance(160); f.press(0);
  assert.equal(f.api.state.modal, null);
  assert.equal(f.calls.length, 1);
});

test('a controller press followed by a synthetic click opens only one dialog', () => {
  const f = fixture();
  f.press(0);
  const modal = f.api.state.modal;
  f.opener.dispatch('click');
  assert.equal(f.api.state.modal, modal);
  f.advance(500); f.press(1);
  assert.equal(f.api.state.modal, null);
});

test('keyboard activation and its synthetic click execute once', () => {
  const f = fixture();
  f.opener.dispatch('keydown', { key: 'Enter' });
  const modal = f.api.state.modal;
  f.opener.dispatch('click');
  assert.equal(f.api.state.modal, modal);
  f.advance(500);
  modal.btns[0].dispatch('keydown', { key: 'Escape' });
  assert.equal(f.api.state.modal, null);
  assert.equal(f.document.activeElement, f.opener);
  assert.equal(f.calls.length, 0);
});

test('focus repair preserves the selected modal button and restores focus if Steam takes it', () => {
  const f = fixture();
  f.press(0); f.advance(500); f.press(15);
  const modal = f.api.state.modal;
  f.api.ensureModalFocus();
  assert.equal(f.document.activeElement, modal.btns[1]);
  f.document.body.focus(); f.api.ensureModalFocus();
  assert.equal(f.document.activeElement, modal.btns[0]);
});

test('a replaced native play block retains focus on the matching rebuilt row button', () => {
  const f = fixture();
  class Nav {
    constructor(tree, parent) { this.m_Tree = tree; this.m_Parent = parent; }
    SetProperties() {}
    OnMount(el) { this.m_element = el; }
    OnUnmount() {}
  }
  const tree = { m_Root: { m_element: f.root } };
  const parent = new Nav(tree, null); parent.m_element = f.root;
  const wrap = new f.Element('div'); f.root.appendChild(wrap);
  const play = new f.Element('button'); wrap.appendChild(play);
  play.appendChild(new f.Element('div'));
  const wrapperNode = new Nav(tree, parent); wrapperNode.m_element = wrap;
  const playNode = new Nav(tree, wrapperNode);
  f.api.window.testTarget = { btn: play, node: playNode, overview: { appid: 10 } };
  f.api.state.playNode = new Nav(tree, wrapperNode); // React replaced the native node
  f.api.state.playBtn = new f.Element('button');
  f.api.state.playParent = parent;
  f.api.state.nativeWrap = wrap;
  f.api.state.lastPresenceAt = 10000;
  f.api.state.fixLoadedAt = 10000;
  f.api.tick();
  const restart = f.api.state.rowEl?.querySelector('[data-ltbpm-kind="restart"]');
  assert.ok(restart, 'the row was rebuilt');
  assert.ok(f.document.activeElement === restart, 'focus follows the same action');
  play.focus();
  f.api.window.testTarget.node = new Nav(tree, wrapperNode);
  f.api.tick();
  assert.ok(f.document.activeElement === play, 'rebuilding does not steal native focus');
});

test('cancelling a fix still cancels it after another game starts one', async () => {
  const f = fixture();
  const replies = [];
  f.api.window.Millennium.callServerMethod = (plugin, method, args) => {
    f.calls.push({ method, args });
    return new Promise(resolve => replies.push({ method, args, resolve }));
  };
  f.api.startFixApply({ id: 'first' });
  f.api.cancelFixFlow(f.api.state.fixFlow);
  f.api.state.appid = 20;
  f.api.startFixApply({ id: 'second' });
  replies.find(r => r.method === 'ApplyGameFix' && r.args.appid === 10).resolve({ success: true });
  await new Promise(resolve => setImmediate(resolve));
  const cancels = f.calls.filter(c => c.method === 'CancelGameFix');
  assert.deepEqual(cancels.map(c => [c.args.appid, c.args.fix]), [[10, 'first']]);
  assert.equal(f.api.state.fixFlow.fixId, 'second');
});

for (const [name, status] of [
  ['source picker', { success: true, sourcesLoaded: true, sources: [{ name: 'a', canDownload: true }] }],
  ['download progress', { success: true, sourcesLoaded: true, fastFetch: true,
    sources: [{ name: 'a', canDownload: true, downloading: true, progress: 40 }] }],
]) {
  test(`the add ${name} comes back after a late alert replaced it`, () => {
    const f = fixture();
    f.api.onAddClick(10);
    const flow = f.api.state.addFlow;
    f.api.handleAddStatus(flow, status);
    const shown = f.api.state.modal;
    f.api.openAlert('Game removed'); // answer of an earlier action
    f.api.handleAddStatus(flow, status);
    assert.notEqual(f.api.state.modal, shown);
    assert.equal(f.api.state.modal.btns[0].textContent, 'OK', 'the alert is not covered');
    f.advance(500); f.press(0); // dismiss the alert
    f.api.handleAddStatus(flow, status);
    assert.ok(f.api.state.modal, 'the add is visible again');
    assert.equal(f.api.state.modal, flow.modal);
    assert.ok(f.document.activeElement === f.api.state.modal.btns[0]);
  });
}

test('focus stays in the row when the focused action disappears', () => {
  const f = fixture();
  class Nav {
    constructor(tree, parent) { this.m_Tree = tree; this.m_Parent = parent; }
    SetProperties() {}
    OnMount(el) { this.m_element = el; }
    OnUnmount() {}
  }
  const tree = { m_Root: { m_element: f.root } };
  const column = new Nav(tree, null); column.m_element = f.root;
  const wrap = new f.Element('div'); f.root.appendChild(wrap);
  const play = new f.Element('button'); wrap.appendChild(play);
  play.appendChild(new f.Element('div'));
  const wrapper = new Nav(tree, column); wrapper.m_element = wrap;
  Object.assign(f.api.state, { playNode: new Nav(tree, wrapper), playBtn: play, added: false,
    fixes: [{ id: 'f' }], rowEl: null });
  f.api.mountRow();
  f.api.state.rowEl.querySelector('[data-ltbpm-kind="fix"]').focus();
  f.api.state.fixes = [];
  f.api.mountRow();
  assert.ok(f.api.state.rowEl.contains(f.document.activeElement));
});

test('B during Start sends Cancel only after Start, and a retry waits for that Cancel', async () => {
  const f = fixture();
  const pending = [];
  f.api.window.Millennium.callServerMethod = (plugin, method) => new Promise(resolve => {
    pending.push({ method, resolve });
  });
  const settle = () => new Promise(resolve => setImmediate(resolve));
  const sent = () => pending.map(p => p.method);
  f.api.onAddClick(10);
  f.advance(500); f.press(1);
  await settle();
  assert.deepEqual(sent(), ['StartLuaToolsAdd'], 'Cancel must not overtake Start');
  f.api.onAddClick(10); // try again at once
  await settle();
  assert.deepEqual(sent(), ['StartLuaToolsAdd']);
  pending[0].resolve({ success: true });
  await settle();
  assert.deepEqual(sent(), ['StartLuaToolsAdd', 'CancelAddViaLuaTools']);
  pending[1].resolve({ success: true });
  await settle();
  assert.deepEqual(sent(), ['StartLuaToolsAdd', 'CancelAddViaLuaTools', 'StartLuaToolsAdd']);
});

test('dialog labels wrap instead of being cut and follow their own text direction', () => {
  const css = source.slice(source.indexOf('function ensureStyle()'), source.indexOf('function fiberOf('));
  const button = css.split('\n').find(line => line.includes('".ltbpm-modal-btn { flex: 1 1'));
  assert.doesNotMatch(button, /ellipsis|nowrap|[^-]height: 46px/);
  assert.match(css, /ltbpm-modal-msg, \.ltbpm-modal-btn[^\n]*unicode-bidi: plaintext/);
});

test('alerts replace internal reasons with what to do', () => {
  const f = fixture();
  f.api.openAlert('Could not add the game.\n(timeout: StartLuaToolsAdd)');
  const text = f.api.state.modal.dialog.children[1].textContent;
  assert.equal(text, "Could not add the game.\nBetterLuaTools didn't answer. Check that the app is open and try again.");
  f.api.openAlert('Could not add the game.\nrequest failed');
  assert.equal(f.api.state.modal.dialog.children[1].textContent, 'Could not add the game.');
  f.api.openAlert('Could not add the game.\nDaily limit reached');
  assert.equal(f.api.state.modal.dialog.children[1].textContent, 'Could not add the game.\nDaily limit reached');
});

test('after a cancel is answered the game page asks again whether the game was added', async () => {
  const f = fixture();
  f.api.onAddClick(10);
  await new Promise(resolve => setImmediate(resolve));
  f.api.state.lastPresenceAt = 10000;
  f.advance(500); f.press(1);
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(f.api.state.lastPresenceAt, 0);
});
