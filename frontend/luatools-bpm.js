(function () {
  "use strict";
  if (window.__LuaToolsBpmReady === true) return;

  var ROW_ID = "ltbpm-row";
  var STYLE_ID = "ltbpm-style";
  var TICK_MIN_MS = 450;
  var PRESENCE_REFRESH_MS = 15000;
  var ADD_POLL_MS = 700;

  var state = {
    appid: null,
    added: false,
    gameName: "",
    overview: null,
    checkingAppId: null,
    presenceRequest: null,
    lastPresenceAt: 0,
    playBtn: null,
    playNode: null,
    playParent: null,
    nativeWrap: null,
    rowEl: null,
    rowNodes: [],
    modal: null,
    addFlow: null,
    lastTick: 0,
    scheduled: null,
    observer: null,
    poll: null,
    // Kept after the Play section disappears (e.g. the app leaves the library right after a
    // LuaTools remove) so a modal opened at that moment can still mount its nav nodes.
    lastTree: null,
    lastRootEl: null,
    navCtor: null,
    lastPlayBtn: null,
    // Fixes ("Correções"): list loaded for the current game page, plus the active apply flow.
    fixes: [],
    fixInstalled: false,
    fixAppId: null,
    fixLoadedAt: 0,
    fixFlow: null,
    fixBusy: false,
    revertFlow: null,
    rowSig: "",
    noStatePolls: 0,
  };

  function log(msg) {
    try {
      console.log("[LuaTools/BPM] " + msg);
    } catch (_) {}
  }

  // ── Localization (tiny; Steam's BPM shell has no access to the store plugin's locale table) ──
  function isPortuguese() {
    try {
      return /^pt/i.test(navigator.language || "");
    } catch (_) {
      return false;
    }
  }
  function T(key) {
    var pt = {
      add: "Adicionar via LuaTools",
      remove: "Remover via LuaTools",
      restart: "Reiniciar Steam",
      addChecking: "Verificando disponibilidade…",
      addStarting: "Iniciando download…",
      addDownloading: "Baixando de {name}{pct}…",
      addPick: "Escolha a fonte de download:",
      addNoSource: "Nenhuma fonte de download disponível para este jogo.",
      addDone:
        "Jogo adicionado via LuaTools!\nReinicie o Steam para abrir a página do jogo e instalar.",
      addDoneHot:
        "Jogo adicionado via LuaTools!\nA página do jogo abre no Big Picture para você instalar.",
      openGamePage: "Abrir página do jogo",
      openPageFail: "Não foi possível abrir a página do jogo.",
      addFail: "Não foi possível adicionar o jogo.",
      addLost: "Não foi possível consultar o andamento do add. Tente de novo.",
      restartAndOpen: "Reiniciar e abrir",
      restartOpenMsg:
        "Reiniciar o Steam agora?\nO Big Picture volta e abre a página deste jogo para instalar.",
      restartMsg:
        "Reiniciar o Steam agora?\nO Big Picture abre de volta depois do reinício.",
      removeMsg: "Remover este jogo via LuaTools?\nEle sai da biblioteca.",
      removedMsg: "Jogo removido via LuaTools.",
      cancel: "Cancelar",
      ok: "OK",
      later: "Depois",
      hide: "Ocultar",
      restartBtn: "Reiniciar Steam",
      removeBtn: "Remover",
      restartFail: "Não foi possível reiniciar o Steam.",
      removeFail: "Não foi possível remover o jogo.",
      fix: "Corrigir via LuaTools",
      fixAppliedSuffix: "aplicada",
      fixPickerTitle: "LuaTools · Correções",
      fixPick: "Escolha a correção para {name}:",
      fixNone: "Nenhuma correção do LuaTools disponível para este jogo.",
      fixDetailsTitle: "LuaTools · Correção",
      fixPartsManifestFix:
        "Serão aplicados: manifesto (lua) + arquivos de correção (extraídos na pasta do jogo).",
      fixPartsManifest: "Será aplicado: manifesto (lua) com a build indicada.",
      fixPartsFix:
        "Serão aplicados: arquivos de correção (extraídos na pasta do jogo, com backup para reverter).",
      fixPartsNone: "Esta correção não tem arquivos para baixar.",
      fixUnavailable: "Esta correção não está disponível para este jogo agora.",
      fixNotInstalled:
        "Instale o jogo antes de aplicar os arquivos desta correção.",
      fixIsApplied: "Esta correção já está aplicada.",
      fixApply: "Aplicar correção",
      fixRevert: "Reverter correção",
      fixStarting: "Iniciando correção…",
      fixApplying: "Aplicando correção…",
      fixRunning: "Correção em andamento…",
      fixManifestDownload: "Baixando o manifesto da correção…{pct}",
      fixManifestInstall: "Aplicando o manifesto (lua)…",
      fixFilesDownload: "Baixando os arquivos da correção…{pct}",
      fixFilesApply: "Extraindo os arquivos da correção na pasta do jogo…",
      fixDone: "Correção aplicada com sucesso!",
      fixFail: "Não foi possível aplicar a correção.",
      fixCancelled: "Correção cancelada.",
      fixReverting: "Revertendo a correção…",
      fixReverted: "Correção revertida com sucesso.",
      fixRevertFail: "Não foi possível reverter a correção.",
    };
    var en = {
      add: "Add via LuaTools",
      remove: "Remove via LuaTools",
      restart: "Restart Steam",
      addChecking: "Checking availability…",
      addStarting: "Starting download…",
      addDownloading: "Downloading from {name}{pct}…",
      addPick: "Choose the download source:",
      addNoSource: "No download source is available for this game.",
      addDone:
        "Game added via LuaTools!\nRestart Steam to open the game page and install.",
      addDoneHot:
        "Game added via LuaTools!\nThe game page opens in Big Picture so you can install it.",
      openGamePage: "Open game page",
      openPageFail: "Could not open the game page.",
      addFail: "Could not add the game.",
      addLost: "Could not read the add progress. Try again.",
      restartAndOpen: "Restart and open",
      restartOpenMsg:
        "Restart Steam now?\nBig Picture comes back and opens this game's page to install.",
      restartMsg:
        "Restart Steam now?\nBig Picture comes back after the restart.",
      removeMsg: "Remove this game via LuaTools?\nIt leaves your library.",
      removedMsg: "Game removed via LuaTools.",
      cancel: "Cancel",
      ok: "OK",
      later: "Later",
      hide: "Hide",
      restartBtn: "Restart Steam",
      removeBtn: "Remove",
      restartFail: "Could not restart Steam.",
      removeFail: "Could not remove the game.",
      fix: "Fix via LuaTools",
      fixAppliedSuffix: "applied",
      fixPickerTitle: "LuaTools · Fixes",
      fixPick: "Choose the fix for {name}:",
      fixNone: "No LuaTools fixes available for this game.",
      fixDetailsTitle: "LuaTools · Fix",
      fixPartsManifestFix:
        "Will apply: manifest (lua) + fix files (extracted into the game folder).",
      fixPartsManifest: "Will apply: manifest (lua) pinning the build.",
      fixPartsFix:
        "Will apply: fix files (extracted into the game folder, backed up for revert).",
      fixPartsNone: "This fix has no files to download.",
      fixUnavailable: "This fix is not available for this game right now.",
      fixNotInstalled: "Install the game before applying this fix's files.",
      fixIsApplied: "This fix is already applied.",
      fixApply: "Apply fix",
      fixRevert: "Revert fix",
      fixStarting: "Starting fix…",
      fixApplying: "Applying fix…",
      fixRunning: "Fix in progress…",
      fixManifestDownload: "Downloading the fix manifest…{pct}",
      fixManifestInstall: "Applying the manifest (lua)…",
      fixFilesDownload: "Downloading fix files…{pct}",
      fixFilesApply: "Extracting fix files into the game folder…",
      fixDone: "Fix applied successfully!",
      fixFail: "Could not apply the fix.",
      fixCancelled: "Fix cancelled.",
      fixReverting: "Reverting the fix…",
      fixReverted: "Fix reverted successfully.",
      fixRevertFail: "Could not revert the fix.",
    };
    var table = isPortuguese() ? pt : en;
    return table[key] || en[key] || key;
  }
  function Tfmt(key, vars) {
    var s = T(key);
    if (vars) {
      for (var k in vars) {
        if (Object.prototype.hasOwnProperty.call(vars, k)) {
          s = s.replace(new RegExp("\\{" + k + "\\}", "g"), function () {
            return String(vars[k]);
          });
        }
      }
    }
    return s;
  }

  // ── LuaTools app bridge (CDP-injected polyfill -> CefInjectorService -> HTTP 6767) ──
  function parse(res) {
    return typeof res === "string" ? JSON.parse(res) : res;
  }
  // rpc() has its own timeout: the polyfill also times out, but this is the defense that guarantees
  // flow.busy / flow.starting / modals can never stay stuck if the backend dies (rejection after
  // timeoutMs, default 15 s; polls pass a shorter one).
  function rpc(method, args, timeoutMs) {
    return new Promise(function (resolve, reject) {
      var settled = false;
      var timer = setTimeout(function () {
        if (settled) return;
        settled = true;
        reject(new Error("timeout: " + method));
      }, timeoutMs || 15000);
      function wrap(fn) {
        return function (v) {
          if (settled) return;
          settled = true;
          clearTimeout(timer);
          fn(v);
        };
      }
      try {
        if (
          !window.Millennium ||
          typeof window.Millennium.callServerMethod !== "function"
        ) {
          wrap(reject)(new Error("LuaTools bridge unavailable"));
          return;
        }
        Promise.resolve(
          window.Millennium.callServerMethod("luatools", method, args || {}),
        ).then(wrap(resolve), wrap(reject));
      } catch (err) {
        wrap(reject)(err);
      }
    });
  }

  // ── Styles (button look comes from cloned Steam controls; modals + focus fallback here) ──
  function ensureStyle() {
    if (document.getElementById(STYLE_ID)) return;
    var style = document.createElement("style");
    style.id = STYLE_ID;
    style.textContent = [
      "/* LuaTools BPM mod: library game page row + modals */",
      "#" + ROW_ID + " { display: flex; flex-direction: column; gap: 8px; width: 100%; }",
      "#" + ROW_ID + " .ltbpm-wrap { width: 100%; }",
      "#" + ROW_ID + " .ltbpm-btn { width: 100% !important; min-height: 38px !important; height: 38px !important; padding: 0 10px !important; box-sizing: border-box; cursor: pointer; }",
      "#" + ROW_ID + " .ltbpm-label { font-size: 13px !important; line-height: 1.15; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }",
      "#" + ROW_ID + " .ltbpm-btn.gpfocus, #" + ROW_ID + " .ltbpm-btn:focus { outline: 3px solid #fff !important; outline-offset: 2px; box-shadow: 0 0 18px rgba(255,255,255,.35); }",
      ".ltbpm-modal-overlay { position: fixed; inset: 0; z-index: 200000; display: flex; align-items: center; justify-content: center; background: rgba(0,0,0,.72); font-family: 'Motiva Sans', Arial, sans-serif; }",
      ".ltbpm-modal { width: 480px; max-width: calc(100vw - 64px); box-sizing: border-box; background: #1b2838; color: #fff; border: 1px solid #34495e; border-radius: 14px; padding: 28px 30px; box-shadow: 0 24px 80px rgba(0,0,0,.75); text-align: center; }",
      ".ltbpm-modal-title { font-size: 22px; font-weight: 700; margin-bottom: 12px; }",
      ".ltbpm-modal-msg { font-size: 16px; line-height: 1.55; color: #c6d4df; margin-bottom: 24px; white-space: pre-line; }",
      ".ltbpm-modal-row { display: flex; flex-direction: row; flex-wrap: wrap; gap: 12px; justify-content: center; }",
      ".ltbpm-modal-btn { flex: 1 1 130px; max-width: 220px; min-width: 120px; height: 46px; display: flex; align-items: center; justify-content: center; padding: 0 10px; box-sizing: border-box; border-radius: 6px; background: linear-gradient(90deg, #3d4450 0%, #4a5361 100%); color: #fff; font-size: 15px; font-weight: 700; cursor: pointer; user-select: none; outline: none; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }",
      ".ltbpm-modal-btn.ltbpm-primary { background: linear-gradient(90deg, #1a6fb5 0%, #2a8ad8 100%); }",
      ".ltbpm-modal-btn.ltbpm-danger { background: linear-gradient(90deg, #8a3434 0%, #b04545 100%); }",
      ".ltbpm-modal-btn:focus, .ltbpm-modal-btn.gpfocus { box-shadow: 0 0 0 3px #fff, 0 0 18px rgba(255,255,255,.45); }",
    ].join("\n");
    (document.head || document.documentElement).appendChild(style);
  }

  // ── React fiber / Steam GamepadUI navigation helpers ──
  function fiberOf(el) {
    if (!el) return null;
    var keys = Object.keys(el);
    for (var i = 0; i < keys.length; i++) {
      if (keys[i].indexOf("__reactFiber") === 0) return el[keys[i]];
    }
    return null;
  }

  function navNodeOf(el) {
    for (var f = fiberOf(el); f; f = f.return) {
      var p = f.memoizedProps;
      if (
        f.tag === 10 &&
        p &&
        p.value &&
        p.value.m_Parent !== undefined &&
        Array.isArray(p.value.m_rgChildren) &&
        p.value.m_Tree
      ) {
        return p.value;
      }
    }
    return null;
  }

  function overviewOf(el) {
    for (var f = fiberOf(el); f; f = f.return) {
      var p = f.memoizedProps;
      if (p && p.overview && typeof p.overview.appid === "number") {
        return p.overview;
      }
    }
    return null;
  }

  function dummyRing() {
    return {
      OnFocus: function () {},
      OnBlur: function () {},
      OnFocusChange: function () {},
      OnForceMeasureFocusRing: function () {},
    };
  }

  function addFocusClasses(el) {
    el.addEventListener("focus", function () {
      el.classList.add("gpfocus");
    });
    el.addEventListener("blur", function () {
      el.classList.remove("gpfocus");
    });
  }

  // Controller A / Enter arrives as a "vgp_onok" CustomEvent on the focused element in Steam's
  // GamepadUI (the native Focusable component wires onActivate to that event + onClick). We
  // wire the same event on our hand-built nav nodes; mouse click and Enter/Space are fallbacks.
  function bindActivation(el, handler) {
    var last = 0;
    function fire(ev) {
      if (ev) {
        try {
          ev.preventDefault();
        } catch (_) {}
        try {
          ev.stopPropagation();
        } catch (_) {}
      }
      var now = Date.now();
      if (now - last < 300) return;
      last = now;
      try {
        handler(ev);
      } catch (err) {
        log("action error: " + err);
      }
    }
    el.addEventListener("vgp_onok", fire);
    el.addEventListener("click", fire);
    el.addEventListener("keydown", function (ev) {
      if (ev.key === "Enter" || ev.key === " " || ev.key === "Spacebar") fire(ev);
    });
  }

  // Find the game page's primary action button ("Jogar"/"Play"/"Instalar"/"Comprar"/...).
  // Language-independent signals: the nav node has autoFocus:true and a React ancestor carries
  // overview.appid; a small word list is only the fallback.
  var PRIMARY_WORDS = [
    "jogar",
    "play",
    "instalar",
    "install",
    "comprar",
    "buy",
    "adicionar ao carrinho",
    "add to cart",
    "играть",
    "установить",
    "купить",
    "spielen",
    "kaufen",
    "jouer",
    "acheter",
    "jugar",
    "comprar",
    "gioca",
    "acquista",
    "graj",
    "kup",
    "zagraj",
    "kup",
    "oyna",
    "satın al",
    "开始游戏",
    "安装",
    "购买",
    "プレイ",
    "インストール",
    "購入",
    "플레이",
    "설치",
    "구매",
    "chơi",
    "cài đặt",
    "mua",
    "spela",
    "köp",
    "starta",
    "pelaa",
    "osta",
    "spustit",
    "koupit",
    "nainstalovat",
    "spil",
    "køb",
    "kjøp",
    "istal",
  ];
  function findPlayTarget() {
    var els = document.querySelectorAll('[role="button"], button');
    var fallback = null;
    for (var i = 0; i < els.length; i++) {
      var el = els[i];
      if (!el.children || !el.children.length) continue;
      var r = el.getBoundingClientRect();
      if (r.width < 60 || r.height < 24) continue;
      var node = navNodeOf(el);
      if (!node) continue;
      var ov = overviewOf(el);
      if (!ov) continue;
      var txt = (el.innerText || "").replace(/\s+/g, " ").trim().toLowerCase();
      var props = node.m_Properties || {};
      if (props.autoFocus) return { btn: el, node: node, overview: ov };
      if (!fallback && PRIMARY_WORDS.indexOf(txt) >= 0) {
        fallback = { btn: el, node: node, overview: ov };
      }
    }
    if (fallback) return fallback;
    // Last resort: any focusable button carrying overview (first in DOM order).
    for (var j = 0; j < els.length; j++) {
      var el2 = els[j];
      if (!el2.children || !el2.children.length) continue;
      var node2 = navNodeOf(el2);
      if (!node2) continue;
      var ov2 = overviewOf(el2);
      if (ov2) return { btn: el2, node: node2, overview: ov2 };
    }
    return fallback;
  }

  // The nav node of the primary button is a leaf; its parent is the button wrapper and the
  // grandparent is the column that holds the Play/Install/Buy button. We mount our buttons as
  // extra nav children of that column (so d-pad Down/Up reaches them) and append our DOM row
  // right after the native button block.
  function getPlayParent(node) {
    if (!node) return null;
    var p1 = node.m_Parent;
    var p2 = p1 && p1.m_Parent;
    if (p2 && p2.m_element) return { parent: p2, wrapEl: p1.m_element };
    if (p1 && p1.m_element) return { parent: p1, wrapEl: p1.m_element };
    return null;
  }

  function rememberPlayTarget(target) {
    state.lastTree = target.node.m_Tree;
    state.lastRootEl = target.node.m_Tree.m_Root
      ? target.node.m_Tree.m_Root.m_element
      : null;
    state.navCtor = Object.getPrototypeOf(target.node).constructor;
    state.lastPlayBtn = target.btn;
    state.overview = target.overview;
  }

  function unmountNodes(nodes) {
    if (!nodes) return;
    for (var i = nodes.length - 1; i >= 0; i--) {
      try {
        nodes[i].OnUnmount();
      } catch (_) {}
    }
  }

  function clearFocusMarks() {
    // Only our row: clearing `.gpfocus` on modal buttons here dropped the keyboard/controller focus
    // ring of the dialog when a background row remount happened.
    try {
      var els = document.querySelectorAll("#" + ROW_ID + " .gpfocus");
      for (var i = 0; i < els.length; i++) els[i].classList.remove("gpfocus");
    } catch (_) {}
  }

  function cleanupRow() {
    unmountNodes(state.rowNodes);
    state.rowNodes = [];
    clearFocusMarks();
    if (state.rowEl && state.rowEl.parentElement) {
      try {
        state.rowEl.remove();
      } catch (_) {}
    }
    state.rowEl = null;
  }

  function makeRowButton(kind, label) {
    if (!state.nativeWrap || !state.playBtn) return null;
    var wrap = state.nativeWrap.cloneNode(true);
    wrap.classList.add("ltbpm-wrap");
    wrap.removeAttribute("id");
    // Native focus classes are copied by cloneNode when the primary button happens to be focused;
    // remove them from the clone (wrap + descendants) so our own focus class is the only indicator.
    var focusEls = [wrap].concat(
      Array.prototype.slice.call(wrap.querySelectorAll("*")),
    );
    focusEls.forEach(function (node) {
      if (node.classList) {
        node.classList.remove("gpfocus", "gpfocuswithin", "active-focus");
      }
    });
    // Some primary buttons (e.g. Buy with price badges) have extra elements; keep only the
    // first clickable button + our label so the clone is a clean one-line button.
    var btns = wrap.querySelectorAll('[role="button"], button');
    var btn = btns[0] || null;
    if (!btn) return null;
    // Remove any sibling blocks inside the wrapper that are not the button (price labels etc.).
    var wrapperChildren = wrap.children;
    for (var w = wrapperChildren.length - 1; w >= 0; w--) {
      if (wrapperChildren[w] !== btn && !wrapperChildren[w].contains(btn)) {
        wrapperChildren[w].remove();
      }
    }
    // If the button is nested deeper than the cloned wrapper, hoist it so the wrapper has a
    // single child and the width overrides apply predictably.
    if (btn.parentElement !== wrap) {
      // Removing an ancestor does not detach the button from that ancestor.
      // Move the button first so nested native wrappers cannot loop forever.
      var buttonBranch = btn;
      while (buttonBranch.parentElement && buttonBranch.parentElement !== wrap) {
        buttonBranch = buttonBranch.parentElement;
      }
      wrap.appendChild(btn);
      if (buttonBranch !== btn && buttonBranch.parentElement === wrap) {
        buttonBranch.remove();
      }
    }
    var svgs = btn.querySelectorAll("svg");
    for (var i = 0; i < svgs.length; i++) svgs[i].remove();
    btn.removeAttribute("id");
    btn.classList.add("ltbpm-btn", "ltbpm-" + kind);
    btn.setAttribute("tabindex", "0");
    btn.setAttribute("aria-label", label);
    btn.title = label;
    btn.setAttribute("data-ltbpm-kind", kind);
    var labelEl = null;
    for (var j = 0; j < btn.children.length; j++) {
      if (btn.children[j].tagName === "DIV") {
        labelEl = btn.children[j];
        break;
      }
    }
    // Drop any extra non-label children so only the text remains.
    for (var c = btn.children.length - 1; c >= 0; c--) {
      if (labelEl && btn.children[c] !== labelEl) btn.children[c].remove();
    }
    if (!labelEl) {
      // No DIV label in the native button (e.g. a <span>): drop the other children so the native
      // text does not stay duplicated next to our label.
      while (btn.firstChild) btn.removeChild(btn.firstChild);
      labelEl = document.createElement("div");
      btn.appendChild(labelEl);
    }
    labelEl.className = labelEl.className || "";
    labelEl.classList.add("ltbpm-label");
    labelEl.textContent = label;
    return { wrap: wrap, btn: btn };
  }

  function mountRow() {
    // The row is remounted whenever presence or the fixes list changes; remember which of our
    // buttons held controller focus so the focus can be put back on the same button kind.
    var focusedKind = null;
    try {
      var ae = document.activeElement;
      if (ae && state.rowEl && state.rowEl.contains(ae)) {
        focusedKind = ae.getAttribute("data-ltbpm-kind");
      }
    } catch (_) {}
    cleanupRow();
    if (!state.appid || !state.playNode) return;
    ensureStyle();
    var target = getPlayParent(state.playNode);
    if (!target || !target.parent.m_element || !state.playBtn || !state.playBtn.isConnected) return;
    state.playParent = target.parent;
    state.nativeWrap = target.wrapEl;

    var specs = [];
    if (state.added) {
      specs.push({
        kind: "remove",
        label: T("remove"),
        handler: function () {
          onRemoveClick(state.appid);
        },
      });
    } else {
      specs.push({
        kind: "add",
        label: T("add"),
        handler: function () {
          onAddClick(state.appid);
        },
      });
    }
    // LuaTools fixes ("Correções": Denuvo / Online-Fix / Rockstar / generic) for this appid.
    if (state.fixes && state.fixes.length > 0) {
      specs.push({
        kind: "fix",
        label: fixButtonLabel(),
        handler: function () {
          onFixClick();
        },
      });
    }
    specs.push({
      kind: "restart",
      label: T("restart"),
      handler: function () {
        onRestartClick(state.appid);
      },
    });

    var rowEl = document.createElement("div");
    rowEl.id = ROW_ID;
    var items = [];
    for (var i = 0; i < specs.length; i++) {
      var parts = makeRowButton(specs[i].kind, specs[i].label);
      if (!parts) continue;
      rowEl.appendChild(parts.wrap);
      items.push({
        kind: specs[i].kind,
        btn: parts.btn,
        wrap: parts.wrap,
        handler: specs[i].handler,
      });
    }
    if (!items.length) return;
    target.parent.m_element.appendChild(rowEl);

    var tree = state.playNode.m_Tree;
    var Ctor = Object.getPrototypeOf(state.playNode).constructor;
    // The native parent may use a horizontal layout. Give the vertical DOM row its own
    // navigation container so Up/Down can move between its child buttons.
    var rowNode;
    try {
      rowNode = new Ctor(tree, target.parent, dummyRing());
      rowNode.SetProperties({ layout: 1, actionDescriptionMap: {} });
      rowNode.OnMount(rowEl);
      state.rowNodes.push(rowNode);
    } catch (err) {
      log("row nav mount failed: " + err);
      rowEl.remove();
      return;
    }
    for (var j = 0; j < items.length; j++) {
      (function (item) {
        addFocusClasses(item.btn);
        bindActivation(item.btn, function () {
          item.handler();
        });
        try {
          var node = new Ctor(tree, rowNode, dummyRing());
          node.SetProperties({
            layout: 0,
            focusable: true,
            noFocusRing: true,
            actionDescriptionMap: {},
          });
          node.OnMount(item.btn);
          state.rowNodes.push(node);
        } catch (err) {
          log("nav node mount failed: " + err);
        }
      })(items[j]);
    }
    state.rowEl = rowEl;
    state.rowSig = rowSigForCurrent();
    if (focusedKind) {
      try {
        var again = rowEl.querySelector('[data-ltbpm-kind="' + focusedKind + '"]');
        if (again && again.focus) again.focus();
      } catch (_) {}
    }
    log(
      "row mounted (" +
        (state.added ? "manage" : "add") +
        ") for appid " +
        state.appid,
    );
  }

  // ── Modal dialogs (controller-navigable through the same Steam nav tree) ──
  function makeModalButton(label, kind) {
    var btn = document.createElement("div");
    btn.setAttribute("role", "button");
    btn.setAttribute("tabindex", "0");
    btn.className = "ltbpm-modal-btn" + (kind ? " ltbpm-" + kind : "");
    btn.textContent = label;
    return btn;
  }

  function restorePlayFocus() {
    var b =
      state.playBtn && state.playBtn.isConnected
        ? state.playBtn
        : state.lastPlayBtn && state.lastPlayBtn.isConnected
          ? state.lastPlayBtn
          : null;
    if (b) {
      try {
        b.focus();
      } catch (_) {}
    }
  }

  function closeModal(restoreFocus) {
    var m = state.modal;
    if (!m) return;
    m.closed = true;
    state.modal = null;
    clearFocusMarks();
    unmountNodes(m.nodes);
    unmountNodes([m.rowNode]);
    if (m.overlay && m.overlay.parentElement) {
      try {
        m.overlay.remove();
      } catch (_) {}
    }
    if (restoreFocus) restorePlayFocus();
  }

  function openModal(opts) {
    if (!document.body) return null;
    closeModal(false);
    ensureStyle();
    opts = opts || {};

    var overlay = document.createElement("div");
    overlay.className = "ltbpm-modal-overlay";
    var dialog = document.createElement("div");
    dialog.className = "ltbpm-modal";
    var titleEl = document.createElement("div");
    titleEl.className = "ltbpm-modal-title";
    titleEl.textContent = opts.title || "LuaTools";
    var msgEl = document.createElement("div");
    msgEl.className = "ltbpm-modal-msg";
    msgEl.textContent = opts.message || "";
    var rowEl = document.createElement("div");
    rowEl.className = "ltbpm-modal-row";

    var tree = (state.playNode && state.playNode.m_Tree) || state.lastTree;
    var Ctor =
      state.navCtor ||
      (state.playNode ? Object.getPrototypeOf(state.playNode).constructor : null);
    var host = (tree && tree.m_Root && tree.m_Root.m_element) || state.lastRootEl;

    dialog.appendChild(titleEl);
    dialog.appendChild(msgEl);
    dialog.appendChild(rowEl);
    overlay.appendChild(dialog);
    // Mount inside the GamepadUI root element, not <body>: raw vgp_onbuttondown events must bubble
    // through #GamepadUI_Full_Root's nav handler so Steam maps A/B/d-pad into vgp_onok /
    // vgp_oncancel / vgp_ondirection for our modal buttons.
    (host || document.body).appendChild(overlay);

    var modalState = {
      overlay: overlay,
      dialog: dialog,
      titleEl: titleEl,
      msgEl: msgEl,
      rowEl: rowEl,
      rowNode: null,
      nodes: [],
      btns: [],
      closed: false,
      openedAt: Date.now(),
      guardUntil: Date.now() + 350,
      defaultBtn: null,
      tree: tree,
      Ctor: Ctor,
      onCancel: typeof opts.onCancel === "function" ? opts.onCancel : null,
    };

    // Navigation container node for the button row.
    try {
      if (tree && tree.m_Root && Ctor) {
        var rowNode = new Ctor(tree, tree.m_Root, dummyRing());
        rowNode.SetProperties({ layout: 0, actionDescriptionMap: {} });
        rowNode.OnMount(rowEl);
        modalState.rowNode = rowNode;
      }
    } catch (err) {
      log("modal nav mount failed: " + err);
    }

    modalState.setMessage = function (text) {
      msgEl.textContent = String(text == null ? "" : text);
    };

    modalState.focusDefault = function () {
      if (state.modal !== modalState || modalState.closed) return;
      if (overlay.contains(document.activeElement)) return;
      var b = modalState.defaultBtn || modalState.btns[0];
      if (b && b.isConnected) {
        try {
          b.focus();
        } catch (_) {}
      }
    };

    modalState.close = function (restore) {
      if (modalState.closed) return;
      modalState.closed = true;
      closeModal(restore);
    };

    modalState.cancel = function () {
      if (modalState.closed) return;
      if (Date.now() < modalState.guardUntil) return;
      modalState.closed = true;
      var cb = modalState.onCancel;
      closeModal(true);
      if (cb) {
        try {
          cb();
        } catch (err) {
          log("modal cancel error: " + err);
        }
      }
    };

    (opts.buttons || []).forEach(function (spec) {
      var b = makeModalButton(spec.label, spec.kind);
      addFocusClasses(b);
      bindActivation(b, function () {
        // Guard against the Enter/A key-up (or a follow-up synthetic click) that opened this
        // modal landing on the freshly focused default button and instantly dismissing it.
        if (modalState.closed || Date.now() < modalState.guardUntil) return;
        modalState.closed = true;
        var hasAction = typeof spec.action === "function";
        closeModal(!hasAction);
        if (hasAction) {
          try {
            spec.action();
          } catch (err) {
            log("modal action error: " + err);
          }
        }
      });
      b.addEventListener("vgp_oncancel", function (ev) {
        try {
          ev.preventDefault();
          ev.stopPropagation();
        } catch (_) {}
        modalState.cancel();
      });
      rowEl.appendChild(b);
      modalState.btns.push(b);
      if (modalState.rowNode && Ctor) {
        try {
          var n = new Ctor(tree, rowNode, dummyRing());
          n.SetProperties({
            layout: 0,
            focusable: true,
            noFocusRing: true,
            actionDescriptionMap: {},
          });
          n.OnMount(b);
          modalState.nodes.push(n);
        } catch (err) {
          log("modal button nav mount failed: " + err);
        }
      }
    });

    var idx = typeof opts.defaultIndex === "number" ? opts.defaultIndex : 0;
    modalState.defaultBtn = modalState.btns[idx] || modalState.btns[0] || null;
    state.modal = modalState;
    // Focus synchronously: CEF throttles timers in this hidden-by-CEF view (setTimeout(80) can
    // take a full second), but DOM focus works immediately.
    modalState.focusDefault();
    setTimeout(function () {
      modalState.focusDefault();
    }, 400);
    overlay.addEventListener("keydown", function (ev) {
      if (ev.key === "Escape") {
        ev.preventDefault();
        ev.stopPropagation();
        modalState.cancel();
      }
    });
    return modalState;
  }

  function openAlert(message) {
    openModal({
      title: "LuaTools",
      message: message,
      defaultIndex: 0,
      buttons: [{ label: T("ok"), kind: "primary" }],
    });
  }

  function ensureModalFocus() {
    var m = state.modal;
    if (!m || m.closed) return;
    if (m.overlay && m.overlay.contains(document.activeElement)) return;
    if (typeof m.focusDefault === "function") m.focusDefault();
  }

  // ── Restart / remove actions ──
  // Adding a lua while Steam is running hot-reloads the license but Steam's library overview and
  // installer state only settle after a client restart (fresh appinfo + overview). So instead of
  // trying to install right after the add, we restart Steam back into Big Picture and the injector
  // opens the game's page automatically, with the native Install/Play button focused.
  function restartSteamBigPicture(appid) {
    rpc("RestartSteamBigPicture", { appid: appid || 0 }).then(
      function (res) {
        var p = parse(res);
        if (!p || p.success !== true) {
          throw new Error((p && p.error) || "request failed");
        }
      },
      function (err) {
        openAlert(
          T("restartFail") +
            (err && err.message ? "\n(" + err.message + ")" : ""),
        );
      },
    ).catch(function (err) {
      openAlert(
        T("restartFail") + (err && err.message ? "\n(" + err.message + ")" : ""),
      );
    });
  }

  function onRestartClick(appid) {
    openModal({
      title: "LuaTools",
      message: appid ? T("restartOpenMsg") : T("restartMsg"),
      defaultIndex: 0,
      buttons: [
        { label: T("cancel") },
        {
          label: T("restartBtn"),
          kind: "primary",
          action: function () {
            restartSteamBigPicture(appid);
          },
        },
      ],
    });
  }

  function onRemoveClick(appid) {
    openModal({
      title: "LuaTools",
      message: T("removeMsg"),
      defaultIndex: 0,
      buttons: [
        { label: T("cancel") },
        {
          label: T("removeBtn"),
          kind: "danger",
          action: function () {
            rpc("DeleteLuaToolsForApp", { appid: appid }).then(
              function (res) {
                var p = parse(res);
                if (!p || p.success !== true) {
                  throw new Error((p && p.error) || "request failed");
                }
                if (state.appid === appid) {
                  cancelPresenceCheck();
                  state.added = false;
                  state.lastPresenceAt = Date.now();
                  if (state.playNode && state.playBtn && state.playBtn.isConnected) {
                    mountRow();
                  } else {
                    cleanupRow();
                  }
                }
                // Hot-remove: the lua is deleted and BetterSteamTools drops the license live, so no restart is
            // needed (the old dialog told the user to restart to apply).
                openAlert(T("removedMsg"));
              },
              function (err) {
                openAlert(
                  T("removeFail") +
                    (err && err.message ? "\n(" + err.message + ")" : ""),
                );
              },
            ).catch(function (err) {
              openAlert(
                T("removeFail") +
                  (err && err.message ? "\n(" + err.message + ")" : ""),
              );
            });
          },
        },
      ],
    });
  }

  // ── Fixes (LuaTools "Correções": Denuvo / Online-Fix / Rockstar / generic) ──
  // The desktop app's Fixes tab data comes from GET /api/denuvo/fixes?appid=. The patched backend
  // exposes the same list per appid (/fixes/{appid}) plus apply/status/cancel/revert through the
  // shared DownloadQueue + ManifestJobFactory, and the button below lets the whole flow run from the
  // game's main page in Big Picture with the controller.
  var FIXES_REFRESH_MS = 15000;
  var FIX_POLL_MS = 700;

  function rowSigForCurrent() {
    var fx = state.fixes || [];
    // "?" = presence not known yet: mountRow is held back until HasLuaToolsForApp answers, instead
    // of mounting an optimistic Add row that is remounted 2-3 times within a second.
    var sig = state.added === null || state.added === undefined ? "?" : state.added ? "1" : "0";
    for (var i = 0; i < fx.length; i++) {
      var f = fx[i];
      sig += "|" + f.id + (f.applied ? "A" : "N") + (f.active && f.active.status === "running" ? "R" : "");
    }
    return sig;
  }

  function applyFixesPayload(appid, p) {
    if (state.appid !== appid) return false;
    // Only accept a well-formed successful payload: a transient backend error / bad JSON must keep
    // the cached list (clearing it made the "Corrigir via LuaTools" button vanish for 15 s).
    if (!p || p.success !== true || !Array.isArray(p.fixes)) return false;
    state.fixes = p.fixes;
    state.fixInstalled = !!p.installed;
    state.fixAppId = appid;
    state.fixLoadedAt = Date.now();
    if (p.name && !(state.overview && state.overview.display_name)) state.gameName = p.name;
    // Re-mount the row only when the button set/state actually changed (avoids stealing focus) and
    // the presence is known (otherwise the row waits for HasLuaToolsForApp).
    if (
      state.playNode &&
      state.playBtn &&
      state.playBtn.isConnected &&
      state.added !== null &&
      state.added !== undefined &&
      !(state.addFlow && state.addFlow.appid === appid) &&
      state.rowSig !== rowSigForCurrent()
    ) {
      mountRow();
    }
    return true;
  }

  function loadFixes(appid, force) {
    var now = Date.now();
    if (!force && state.fixAppId === appid && now - state.fixLoadedAt < FIXES_REFRESH_MS) return;
    state.fixAppId = appid;
    state.fixLoadedAt = now;
    function retrySoon() {
      // Failed / timed out: retry in ~3 s instead of waiting the full refresh interval.
      if (state.fixAppId === appid) state.fixLoadedAt = Date.now() - FIXES_REFRESH_MS + 3000;
    }
    rpc("GetGameFixes", { appid: appid }, 8000).then(
      function (res) {
        var p = null;
        try {
          p = parse(res);
        } catch (_) {}
        if (state.appid === appid && !(p && p.success === true)) retrySoon();
        applyFixesPayload(appid, p); // ignores invalid payloads, keeping the cache
      },
      retrySoon,
    );
  }

  function fixTagNames(f) {
    var names = [];
    var tags = (f && f.tags) || [];
    for (var i = 0; i < tags.length; i++) {
      if (tags[i] && tags[i].name) names.push(String(tags[i].name));
    }
    return names.join(" + ");
  }

  function fixDisplayTitle(f) {
    var t = f && f.title ? String(f.title).trim() : "";
    if (t) return t;
    var tags = fixTagNames(f);
    return tags || "LuaTools fix";
  }

  function fixPlainText(s) {
    return String(s || "")
      .replace(/\r\n/g, "\n")
      .replace(/!\[([^\]]*)\]\([^)]*\)/g, "$1")
      .replace(/\[([^\]]+)\]\([^)]*\)/g, "$1")
      .replace(/^\s*#{1,6}\s+/gm, "")
      .replace(/\*\*([^*]+)\*\*/g, "$1")
      .replace(/__([^_]+)__/g, "$1")
      .replace(/(^|[^*])\*([^*\n]+)\*/g, "$1$2")
      .replace(/(^|[^\w])_([^_\n]+)_(?=[^\w]|$)/g, "$1$2")
      .replace(/`([^`]+)`/g, "$1")
      .replace(/^\s*[-*+]\s+/gm, "• ")
      .replace(/^\s*\d+[.)]\s+/gm, "• ")
      .replace(/<\/?[a-z][^>]*>/gi, "")
      .replace(/\n{3,}/g, "\n\n")
      .trim();
  }

  function fixPartsText(f) {
    if (f.hasManifest && f.hasFix) return T("fixPartsManifestFix");
    if (f.hasManifest) return T("fixPartsManifest");
    if (f.hasFix) return T("fixPartsFix");
    return T("fixPartsNone");
  }

  function fixButtonLabel() {
    var fx = state.fixes || [];
    var applied = 0;
    for (var i = 0; i < fx.length; i++) if (fx[i].applied) applied++;
    if (applied > 0) return T("fix") + " (" + applied + " " + T("fixAppliedSuffix") + ")";
    return T("fix");
  }

  function gameNameForFix() {
    var n = state.overview && state.overview.display_name ? String(state.overview.display_name) : "";
    if (!n && state.gameName) n = String(state.gameName);
    return n || String(state.appid || "");
  }

  function onFixClick() {
    if (state.fixBusy) return;
    if (state.fixFlow && state.fixFlow.appid === state.appid && !state.fixFlow.done) {
      // A fix is still running (its progress modal may have been closed with B): show it again.
      openFixProgressModal(state.fixFlow);
      return;
    }
    // Always re-read the fixes list from the backend before showing a dialog: the cached copy can be
    // up to 15 s old, so right after installing the game it still says "install the game first".
    var appid = state.appid;
    state.fixBusy = true;
    function done() {
      state.fixBusy = false;
    }
    function fallback() {
      done();
      if (state.appid !== appid) return;
      if (state.fixes && state.fixes.length) openFixPicker();
      else openAlert(T("fixNone"));
    }
    rpc("GetGameFixes", { appid: appid }, 8000).then(
      function (res) {
        done();
        if (state.appid !== appid) return;
        var p = null;
        try {
          p = parse(res);
        } catch (_) {}
        if (p && p.success === true) {
          if (!applyFixesPayload(appid, p)) return;
          if (state.fixes.length) openFixPicker();
          else openAlert(T("fixNone"));
        } else {
          fallback();
        }
      },
      fallback,
    );
  }

  function openFixPicker() {
    var fx = state.fixes || [];
    if (!fx.length) {
      openAlert(T("fixNone"));
      return;
    }
    if (fx.length === 1) {
      openFixDetails(fx[0]);
      return;
    }
    var buttons = [];
    for (var i = 0; i < fx.length; i++) {
      (function (f) {
        var label = fixDisplayTitle(f);
        if (f.applied) label += " (" + T("fixAppliedSuffix") + ")";
        buttons.push({
          label: label,
          kind: f.applied ? undefined : "primary",
          action: function () {
            openFixDetails(f);
          },
        });
      })(fx[i]);
    }
    buttons.push({ label: T("cancel") });
    openModal({
      title: T("fixPickerTitle"),
      message: Tfmt("fixPick", { name: gameNameForFix() }),
      defaultIndex: 0,
      buttons: buttons,
    });
  }

  function openFixDetails(f) {
    // A job already running for this fix: jump straight to its progress modal.
    if (f.active && f.active.status === "running") {
      openFixProgressModal(ensureFixFlow(f, f.active));
      return;
    }
    var lines = [];
    var title = fixDisplayTitle(f);
    var tags = fixTagNames(f);
    lines.push(tags && tags !== title ? title + "\n" + tags : title);
    var desc = fixPlainText(f.description);
    if (desc) lines.push(desc);
    lines.push(fixPartsText(f));
    if (f.applied) lines.push(T("fixIsApplied"));
    else if (!f.canApply) lines.push(f.hasFix && !state.fixInstalled ? T("fixNotInstalled") : T("fixUnavailable"));

    var buttons = [];
    if (f.applied && f.canRevert) {
      // Safe default: Cancelar first so A does not revert by accident; D-pad moves to Reverter.
      buttons.push({ label: T("cancel") });
      buttons.push({
        label: T("fixRevert"),
        kind: "danger",
        action: function () {
          startFixRevert(f);
        },
      });
    } else if (f.canApply) {
      buttons.push({
        label: T("fixApply"),
        kind: "primary",
        action: function () {
          startFixApply(f);
        },
      });
      buttons.push({ label: T("cancel") });
    } else {
      buttons.push({ label: T("ok"), kind: "primary" });
    }
    openModal({
      title: T("fixDetailsTitle"),
      message: lines.join("\n\n"),
      defaultIndex: 0,
      buttons: buttons,
    });
  }

  function fixProgressText(st) {
    if (!st) return T("fixApplying");
    if (st.status === "done") return T("fixDone");
    if (st.status === "error") return T("fixFail") + (st.message ? "\n" + st.message : "");
    if (st.status === "cancelled") return T("fixCancelled");
    var pct = st.percent && st.percent > 0 ? " " + Math.floor(st.percent) + "%" : "";
    if (st.step === "manifest") {
      return st.stepStatus === "Installing" ? T("fixManifestInstall") : Tfmt("fixManifestDownload", { pct: pct });
    }
    if (st.step === "fix") {
      return st.stepStatus === "Installing" ? T("fixFilesApply") : Tfmt("fixFilesDownload", { pct: pct });
    }
    return T("fixRunning");
  }

  function stopFixFlow(flow, clear) {
    if (!flow) return;
    if (flow.timer) {
      try {
        clearInterval(flow.timer);
      } catch (_) {}
      flow.timer = null;
    }
    if (clear && state.fixFlow === flow) state.fixFlow = null;
  }

  function ensureFixFlow(f, status) {
    if (state.fixFlow && state.fixFlow.appid === state.appid && state.fixFlow.fixId === f.id) return state.fixFlow;
    // Never reuse another appid's flow (it showed that game's progress and Cancel cancelled its job).
    // Retire the old flow if it belongs to a different appid (its job keeps running server-side);
    // same appid, different fix: stop its timer as before.
    if (state.fixFlow) {
      var old = state.fixFlow;
      if (old.appid !== state.appid) old.done = true;
      stopFixFlow(old, true);
    }
    var flow = {
      appid: state.appid,
      fix: f,
      fixId: f.id,
      modal: null,
      timer: null,
      busy: false,
      starting: false,
      cancelRequested: false,
      cancelTimer: null,
      errors: 0,
      last: status || null,
      done: false,
      startedAt: Date.now(),
    };
    state.fixFlow = flow;
    flow.timer = setInterval(function () {
      pollFixFlow(flow);
    }, FIX_POLL_MS);
    pollFixFlow(flow);
    return flow;
  }

  function updateFixProgressText(flow) {
    var m = flow.modal;
    if (!m || m.closed || state.modal !== m) return;
    m.setMessage(fixDisplayTitle(flow.fix) + "\n\n" + fixProgressText(flow.last));
  }

  function openFixProgressModal(flow) {
    // Safe default: "Hide" is focused first. The destructive Cancel is the second button (D-pad right)
    // and is styled as danger, so pressing A by reflex cannot cancel the fix.
    var m = openModal({
      title: "LuaTools",
      message: fixDisplayTitle(flow.fix) + "\n\n" + fixProgressText(flow.last),
      defaultIndex: 0,
      buttons: [
        { label: T("hide") },
        {
          label: T("cancel"),
          kind: "danger",
          action: function () {
            cancelFixFlow(flow);
          },
        },
      ],
    });
    flow.modal = m;
    return m;
  }

  function startFixApply(f) {
    var appid = state.appid;
    if (state.fixFlow) {
      var old = state.fixFlow;
      if (old.appid === appid && !old.done) {
        if (old.fixId !== f.id) {
          openAlert(T("fixRunning"));
          return;
        }
        openFixProgressModal(old);
        return;
      }
      // Flow of another appid (its job keeps running in the backend): stop observing it and create a
      // fresh flow for THIS appid/fix instead of reusing the other game's modal and cancel button.
      old.done = true;
      stopFixFlow(old, true);
    }
    var flow = {
      appid: appid,
      fix: f,
      fixId: f.id,
      modal: null,
      timer: null,
      busy: false,
      starting: true,
      cancelRequested: false,
      cancelTimer: null,
      errors: 0,
      last: null,
      done: false,
      startedAt: Date.now(),
    };
    state.fixFlow = flow;
    openFixProgressModal(flow);
    if (flow.modal && flow.modal.setMessage) flow.modal.setMessage(fixDisplayTitle(f) + "\n\n" + T("fixStarting"));
    // Start polling right away (pollFixFlow is a no-op while flow.starting): the progress modal used
    // to stay frozen on "Iniciando correção…" until ApplyGameFix answered.
    flow.timer = setInterval(function () {
      pollFixFlow(flow);
    }, FIX_POLL_MS);
    function fail(errMsg) {
      if (flow.done) return;
      flow.done = true;
      flow.starting = false;
      stopFixFlow(flow, true);
      if (flow.modal && !flow.modal.closed && state.modal === flow.modal) flow.modal.close(false);
      if (state.appid === appid) openAlert(T("fixFail") + (errMsg ? "\n" + errMsg : ""));
    }
    rpc(
      "ApplyGameFix",
      {
        appid: appid,
        fix: f.id,
        title: fixDisplayTitle(f),
        gameName: gameNameForFix(),
      },
      15000,
    ).then(
      function (res) {
        if (flow.done) return;
        flow.starting = false;
        var p = null;
        try {
          p = parse(res);
        } catch (_) {}
        if (!p || p.success !== true) {
          fail(p && p.error ? p.error : "");
          return;
        }
        if (p.status) flow.last = p.status;
        if (flow.cancelRequested) {
          // The user pressed Cancel while ApplyGameFix was still in flight: now that the job exists,
          // run the real cancel (and confirm what actually happened on the backend).
          flow.cancelRequested = false;
          cancelFixFlow(flow);
          return;
        }
        updateFixProgressText(flow);
        pollFixFlow(flow);
      },
      function (err) {
        fail(err && err.message ? err.message : "");
      },
    );
  }

  function abortFixFlow(flow, msg) {
    if (!flow || flow.done) return;
    flow.done = true;
    stopFixFlow(flow, true);
    if (flow.cancelTimer) {
      try {
        clearTimeout(flow.cancelTimer);
      } catch (_) {}
      flow.cancelTimer = null;
    }
    if (flow.modal && !flow.modal.closed && state.modal === flow.modal) flow.modal.close(false);
    if (state.appid === flow.appid) {
      openAlert(T("fixFail") + (msg ? "\n" + msg : ""));
      loadFixes(flow.appid, true);
    }
  }

  function pollFixFlow(flow) {
    if (!flow || flow.done || flow.busy) return;
    if (flow.starting) return; // ApplyGameFix has not answered yet
    flow.busy = true;
    rpc("GetGameFixStatus", { appid: flow.appid, fix: flow.fixId }, 5000).then(
      function (res) {
        flow.busy = false;
        if (flow.done) return;
        var p = null;
        try {
          p = parse(res);
        } catch (_) {}
        if (!p || p.success !== true) {
          flow.errors = (flow.errors || 0) + 1;
          if (flow.errors >= 12) abortFixFlow(flow, "status unavailable");
          return;
        }
        flow.errors = 0;
        if (!p.found) {
          if (flow.last && flow.last.status === "done") {
            finishFixFlow(flow, flow.last);
            return;
          }
          abortFixFlow(flow, "");
          return;
        }
        var st = p.status || null;
        flow.last = st;
        updateFixProgressText(flow);
        if (st && (st.status === "done" || st.status === "error" || st.status === "cancelled")) {
          finishFixFlow(flow, st);
        }
      },
      function () {
        flow.busy = false;
        if (flow.done) return;
        flow.errors = (flow.errors || 0) + 1;
        if (flow.errors >= 12) abortFixFlow(flow, "status timeout");
      },
    );
  }

  function finishFixFlow(flow, st) {
    if (flow.done) return;
    flow.done = true;
    stopFixFlow(flow, true);
    var m = flow.modal;
    if (m && !m.closed && state.modal === m) m.close(false);
    var appid = flow.appid;
    if (state.appid !== appid) return;
    loadFixes(appid, true);
    // Another dialog (e.g. the add flow) took over meanwhile: do not stack our result modal on it.
    if (state.modal && !state.modal.closed) return;
    if (st.status === "done") {
      var lines = [T("fixDone"), fixDisplayTitle(flow.fix)];
      var desc = fixPlainText(flow.fix.description);
      if (desc) lines.push(desc);
      openModal({
        title: "LuaTools",
        message: lines.join("\n\n"),
        defaultIndex: 0,
        buttons: [{ label: T("ok"), kind: "primary" }],
      });
    } else if (st.status === "cancelled") {
      openAlert(T("fixCancelled"));
    } else {
      openAlert(T("fixFail") + (st && st.message ? "\n" + st.message : ""));
    }
  }

  function cancelFixFlow(flow) {
    if (!flow || flow.done) return;
    if (flow.starting) {
      // ApplyGameFix is still in flight (tracker may not exist yet on the backend). Remember the
      // request and execute the real cancel as soon as ApplyGameFix answers.
      flow.cancelRequested = true;
      var m0 = flow.modal;
      if (m0 && !m0.closed && state.modal === m0) m0.close(false);
      return;
    }
    flow.done = true;
    stopFixFlow(flow, true);
    if (flow.cancelTimer) {
      try {
        clearTimeout(flow.cancelTimer);
      } catch (_) {}
      flow.cancelTimer = null;
    }
    var appid = flow.appid;
    var fixId = flow.fixId;
    var fix = flow.fix;
    function statusAfter() {
      return rpc("GetGameFixStatus", { appid: appid, fix: fixId }, 5000).then(
        function (r) {
          var p2 = null;
          try {
            p2 = parse(r);
          } catch (_) {}
          return p2 && p2.success === true && p2.found ? p2.status : null;
        },
        function () {
          return null;
        },
      );
    }
    function report(st, p, err) {
      if (state.appid !== appid) return;
      if (st && st.status === "done") {
        // The job had already finished (or finished while cancelling): do not claim it was cancelled.
        openAlert(T("fixDone") + "\n\n" + fixDisplayTitle(fix));
      } else if (st && st.status === "error") {
        // It had already failed before the cancel reached it: report the real failure.
        openAlert(T("fixFail") + (st.message ? "\n" + st.message : ""));
      } else if (!err && p && p.success === true) {
        openAlert(T("fixCancelled"));
      } else {
        openAlert(
          T("fixFail") +
            "\n" +
            ((p && (p.error || p.message)) || (err && err.message ? err.message : "cancel failed")),
        );
      }
      loadFixes(appid, true);
    }
    rpc("CancelGameFix", { appid: appid, fix: fixId }, 8000).then(
      function (res) {
        var p = null;
        try {
          p = parse(res);
        } catch (_) {}
        return statusAfter().then(function (st) {
          report(st, p, null);
        });
      },
      function (err) {
        return statusAfter().then(function (st) {
          report(st, null, err || {});
        });
      },
    ).catch(function () {});
  }

  function startFixRevert(f) {
    var appid = state.appid;
    if (state.revertFlow) {
      // Only one revert at a time; another game's revert is still running in the backend.
      openAlert(state.revertFlow.appid === appid && state.revertFlow.fixId === f.id ? T("fixReverting") : T("fixRunning"));
      return;
    }
    var waiting = openModal({
      title: "LuaTools",
      message: fixDisplayTitle(f) + "\n\n" + T("fixReverting"),
      defaultIndex: 0,
      buttons: [{ label: T("hide") }],
    });
    var rf = { appid: appid, fixId: f.id, modal: waiting };
    state.revertFlow = rf;
    function isWaitingOpen() {
      return waiting && !waiting.closed && state.modal === waiting;
    }
    function finish() {
      if (state.revertFlow === rf) state.revertFlow = null;
    }
    function report(ok, msg) {
      // Result alerts only on the game page that started the revert; after navigating away the result
      // is silently applied to the fixes list when that page is revisited.
      if (state.appid !== appid) return;
      loadFixes(appid, true);
      if (ok) openAlert(T("fixReverted"));
      else openAlert(T("fixRevertFail") + (msg ? "\n" + msg : ""));
    }
    rpc("RevertGameFix", { appid: appid, fix: f.id, gameName: gameNameForFix() }, 15000).then(
      function (res) {
        var p = null;
        try {
          p = parse(res);
        } catch (_) {}
        if (isWaitingOpen()) waiting.close(false);
        finish();
        if (p && p.success === true && p.ok === true) report(true, "");
        else report(false, p && (p.message || p.error) ? p.message || p.error : "");
      },
      function (err) {
        if (isWaitingOpen()) waiting.close(false);
        finish();
        report(false, err && err.message ? err.message : "");
      },
    );
  }

  // ── Add flow (works directly from the game's main page in Big Picture) ──
  function finishAddFlow(flow) {
    if (!flow) return;
    flow.finished = true;
    if (flow.timer) {
      clearInterval(flow.timer);
      flow.timer = null;
    }
    if (flow.modal) flow.modal.closed = true;
    if (state.addFlow === flow) state.addFlow = null;
    // The row waits for a fresh presence check; a finished/cancelled add must not leave the row
    // unmounted until the next 15 s refresh.
    if (state.appid === flow.appid && (state.added === null || state.added === undefined)) {
      state.lastPresenceAt = 0;
    }
  }

  function cancelAddFlow(flow) {
    if (!flow) {
      flow = state.addFlow;
      if (!flow) return;
    }
    var appid = flow.appid;
    finishAddFlow(flow);
    if (appid) {
      try {
        rpc("CancelAddViaLuaTools", { appid: appid }).catch(function () {});
      } catch (_) {}
    }
  }

  function addCancelButton(flow) {
    return {
      label: T("cancel"),
      action: function () {
        cancelAddFlow(flow);
        restorePlayFocus();
      },
    };
  }

  function openProgressModal(flow, message) {
    flow.modal = openModal({
      title: "LuaTools",
      message: message || T("addStarting"),
      defaultIndex: 0,
      onCancel: function () {
        cancelAddFlow(flow);
      },
      buttons: [addCancelButton(flow)],
    });
    flow.modalKind = "progress";
  }

  function pickAddSource(flow, sourceName, displayName) {
    if (!flow || flow.finished || state.addFlow !== flow) return;
    flow.picked = sourceName;
    openProgressModal(flow, Tfmt("addDownloading", { name: displayName, pct: "" }));
    rpc(
      "PickLuaToolsAddSource",
      {
        appid: flow.appid,
        source: sourceName,
      },
      10000,
    ).then(
      function (res) {
        if (!flow || flow.finished || state.addFlow !== flow) return;
        var p = null;
        try {
          p = parse(res);
        } catch (_) {}
        if (!p || p.success !== true) {
          failAddFlow(
            flow,
            T("addFail") + "\n" + ((p && p.error) || "request failed"),
          );
        }
      },
      function (err) {
        if (flow && !flow.finished && state.addFlow === flow) {
          failAddFlow(
            flow,
            T("addFail") + (err && err.message ? "\n(" + err.message + ")" : ""),
          );
        }
      },
    );
  }

  function openPickerModal(flow, sources) {
    var dl = sources.filter(function (s) {
      return s && s.canDownload;
    });
    if (!dl.length) {
      failAddFlow(flow, T("addNoSource"));
      return;
    }
    var btns = dl.map(function (s) {
      var nm = s.displayName || s.name || "?";
      var label = nm + (s.stats ? "  " + s.stats : "");
      return {
        label: label,
        kind: "primary",
        action: function () {
          pickAddSource(flow, s.name, nm);
        },
      };
    });
    btns.push(addCancelButton(flow));
    flow.pickerKey = sources
      .map(function (s) {
        return (s.name || "") + ":" + (s.canDownload ? 1 : 0);
      })
      .join("|");
    flow.modal = openModal({
      title: "LuaTools",
      message: T("addPick"),
      defaultIndex: 0,
      onCancel: function () {
        cancelAddFlow(flow);
      },
      buttons: btns,
    });
    flow.modalKind = "picker";
  }

  function failAddFlow(flow, message) {
    if (!flow || flow.finished) return;
    finishAddFlow(flow);
    closeModal(false);
    openAlert(message);
  }

  function completeAddFlow(flow) {
    if (!flow || flow.finished) return;
    finishAddFlow(flow);
    closeModal(false);
    if (state.appid === flow.appid) {
      cancelPresenceCheck();
      state.added = true;
      state.lastPresenceAt = Date.now();
      if (state.playNode && state.playBtn && state.playBtn.isConnected) {
        mountRow();
      }
    }
    openModal({
      title: "LuaTools",
      message: T("addDoneHot"),
      defaultIndex: 0,
      buttons: [
        {
          label: T("openGamePage"),
          kind: "primary",
          action: function () {
            openSteamAppPage(flow.appid, function (err) {
              openAlert(
                T("openPageFail") +
                  (err && err.message ? "\n" + err.message : ""),
              );
            });
          },
        },
        { label: T("later") },
      ],
    });
  }

  function openSteamAppPage(appid, onFail) {
    rpc("OpenSteamAppPage", { appid: appid }, 10000).then(
      function (res) {
        var p = null;
        try {
          p = parse(res);
        } catch (_) {}
        if (!p || p.success !== true) {
          onFail(new Error((p && p.error) || "request failed"));
        }
      },
      function (err) {
        onFail(err);
      },
    );
  }

  function handleAddStatus(flow, st) {
    if (!flow || flow.finished || state.addFlow !== flow) return;
    if (!st || st.success === false) {
      if (st && st.error) failAddFlow(flow, T("addFail") + "\n" + st.error);
      return;
    }
    if (st.error || st.installFailed) {
      failAddFlow(flow, T("addFail") + (st.error ? "\n" + st.error : ""));
      return;
    }
    // Backend restarted / forgot this add (stateAvailable:false): without this the modal stayed on
    // "Verificando disponibilidade…" forever. Give it a few polls, then report.
    if (st.stateAvailable === false) {
      flow.noState = (flow.noState || 0) + 1;
      if (flow.noState >= 3) failAddFlow(flow, T("addLost"));
      return;
    }
    flow.noState = 0;
    if (st.installed || st.installStatus) {
      completeAddFlow(flow);
      return;
    }
    var sources = st.sources || [];
    var dl = null;
    for (var i = 0; i < sources.length; i++) {
      if (sources[i] && sources[i].downloading) {
        dl = sources[i];
        break;
      }
    }
    if (dl) {
      var pct = dl.indeterminate
        ? ""
        : " " + Math.max(0, Math.min(100, Math.floor(dl.progress))) + "%";
      var text = Tfmt("addDownloading", {
        name: dl.displayName || dl.name || "?",
        pct: pct,
      });
      if (flow.modalKind !== "progress") openProgressModal(flow, text);
      else if (flow.modal && flow.modal.setMessage) flow.modal.setMessage(text);
      return;
    }
    if (st.sourcesLoaded && !sources.length) {
      failAddFlow(flow, T("addNoSource"));
      return;
    }
    if (st.sourcesLoaded && sources.length) {
      if (st.fastFetch) {
        if (flow.modalKind !== "progress") openProgressModal(flow, T("addStarting"));
        else if (flow.modal && flow.modal.setMessage)
          flow.modal.setMessage(T("addStarting"));
      } else if (!flow.picked) {
        var key = sources
          .map(function (s) {
            return (s.name || "") + ":" + (s.canDownload ? 1 : 0);
          })
          .join("|");
        if (flow.pickerKey !== key || flow.modalKind !== "picker") {
          openPickerModal(flow, sources);
        }
      } else if (flow.modal && flow.modal.setMessage) {
        flow.modal.setMessage(T("addStarting"));
      }
      return;
    }
    if (st.checking) {
      if (flow.modal && flow.modal.setMessage)
        flow.modal.setMessage(T("addChecking"));
      return;
    }
  }

  function addPollError(flow, msg) {
    if (!flow || flow.finished || state.addFlow !== flow) return;
    flow.errors = (flow.errors || 0) + 1;
    if (flow.errors >= 12) {
      failAddFlow(flow, T("addFail") + (msg ? "\n(" + msg + ")" : ""));
    }
  }

  function pollAddStatus(flow) {
    if (!flow || flow.finished || state.addFlow !== flow || flow.busy) return;
    flow.busy = true;
    rpc("GetLuaToolsAddStatus", { appid: flow.appid }, 5000).then(
      function (res) {
        flow.busy = false;
        if (!flow || flow.finished || state.addFlow !== flow) return;
        var p = null;
        try {
          p = parse(res);
        } catch (_) {}
        if (!p || typeof p !== "object") {
          addPollError(flow, "invalid status");
          return;
        }
        flow.errors = 0;
        handleAddStatus(flow, p);
      },
      function (err) {
        flow.busy = false;
        addPollError(flow, err && err.message ? err.message : "request failed");
      },
    );
  }

  function onAddClick(appid) {
    if (!appid) return;
    if (state.addFlow) cancelAddFlow(state.addFlow);
    if (state.appid === appid) cancelPresenceCheck();
    var name = "";
    try {
      if (state.overview) {
        name = state.overview.display_name || state.overview.name || "";
      }
    } catch (_) {}
    var flow = {
      appid: appid,
      timer: null,
      modal: null,
      modalKind: "checking",
      pickerKey: "",
      picked: null,
      finished: false,
      busy: false,
      errors: 0,
      noState: 0,
    };
    state.addFlow = flow;
    flow.modal = openModal({
      title: "LuaTools",
      message: T("addChecking"),
      defaultIndex: 0,
      onCancel: function () {
        cancelAddFlow(flow);
      },
      buttons: [addCancelButton(flow)],
    });
    rpc("StartLuaToolsAdd", { appid: appid, name: name }, 10000).then(
      function (res) {
        if (!flow || flow.finished || state.addFlow !== flow) return;
        var p = null;
        try {
          p = parse(res);
        } catch (_) {}
        if (!p || p.success !== true) {
          failAddFlow(
            flow,
            T("addFail") + "\n" + ((p && p.error) || "request failed"),
          );
          return;
        }
        // A status response from an earlier attempt may still exist until Start succeeds.
        flow.timer = setInterval(function () {
          pollAddStatus(flow);
        }, ADD_POLL_MS);
        pollAddStatus(flow);
      },
      function (err) {
        if (!flow || flow.finished || state.addFlow !== flow) return;
        failAddFlow(
          flow,
          T("addFail") + (err && err.message ? "\n(" + err.message + ")" : ""),
        );
      },
    );
  }

  // ── Page state / polling ──
  function cancelPresenceCheck() {
    if (state.presenceRequest) {
      clearTimeout(state.presenceRequest.timeout);
      state.presenceRequest = null;
    }
    state.checkingAppId = null;
  }

  function checkAdded(appid) {
    if (state.checkingAppId === appid) return;
    cancelPresenceCheck();
    state.checkingAppId = appid;
    state.lastPresenceAt = Date.now();
    var request = {};
    state.presenceRequest = request;
    function retry() {
      if (state.presenceRequest !== request) return;
      cancelPresenceCheck();
      // Retry failures shortly without polling the backend on every tick.
      state.lastPresenceAt = Date.now() - PRESENCE_REFRESH_MS + 3000;
    }
    request.timeout = setTimeout(retry, 8000);
    rpc("HasLuaToolsForApp", { appid: appid }).then(
      function (res) {
        if (state.presenceRequest !== request) return;
        var p;
        try {
          p = parse(res);
        } catch (_) {
          retry();
          return;
        }
        if (!p || p.success !== true || typeof p.exists !== "boolean") {
          retry();
          return;
        }
        cancelPresenceCheck();
        if (state.appid !== appid) return;
        // Don't flip the row mid-add; the add flow owns the state until it completes.
        if (state.addFlow && state.addFlow.appid === appid) return;
        setAdded(p.exists);
      },
      retry,
    );
  }

  function setAdded(exists) {
    var changed = state.added !== exists;
    state.added = exists;
    if (!state.appid || !state.playNode) return;
    // Row is mounted in both states (Add when absent, Remove+Restart when managed); remount only when
    // the button set really changed or our row is gone (mountRow keeps controller focus by button kind).
    if (changed || !state.rowEl || !state.rowEl.isConnected || state.rowSig !== rowSigForCurrent()) {
      mountRow();
    }
  }

  function resetPage() {
    // Do NOT close an open modal here: LuaTools removing the game can make the game page vanish
    // right as the "removed, restart to apply" dialog opens. The dialog owns its own lifetime.
    if (state.playBtn && state.playBtn.isConnected) state.lastPlayBtn = state.playBtn;
    cancelPresenceCheck();
    cleanupRow();
    state.appid = null;
    state.added = false;
    state.overview = null;
    state.gameName = "";
    state.checkingAppId = null;
    state.lastPresenceAt = 0;
    state.fixes = [];
    state.fixInstalled = false;
    state.fixAppId = null;
    state.fixLoadedAt = 0;
    state.rowSig = "";
    state.playBtn = null;
    state.playNode = null;
    state.playParent = null;
    state.nativeWrap = null;
  }

  function tick() {
    state.lastTick = Date.now();
    if (!document.body) return;
    // If Steam tore down the game page right after a modal opened (e.g. the library entry
    // vanished on remove) DOM focus falls back to <body>; pull it back onto the dialog.
    ensureModalFocus();
    var target = findPlayTarget();
    if (!target) {
      if (state.appid !== null) resetPage();
      return;
    }
    var appid = target.overview.appid;
    if (state.appid !== appid) {
      // A real navigation dismisses any leftover confirm; an add flow owns its own modal.
      if (state.modal && !(state.addFlow && state.addFlow.modal === state.modal)) {
        closeModal(false);
      }
      cleanupRow();
      cancelPresenceCheck();
      state.appid = appid;
      // null = presence unknown: the row waits for HasLuaToolsForApp instead of mounting a guess
      // (Add -> Remove -> Remove+Fix remounted 2-3 times in under a second and lost focus).
      state.added = null;
      state.gameName = "";
      state.checkingAppId = null;
      state.lastPresenceAt = 0;
      state.fixes = [];
      state.fixInstalled = false;
      state.fixAppId = null;
      state.fixLoadedAt = 0;
      state.rowSig = "";
      state.playBtn = target.btn;
      state.playNode = target.node;
      rememberPlayTarget(target);
      var p = getPlayParent(target.node);
      state.playParent = p ? p.parent : null;
      state.nativeWrap = p ? p.wrapEl : null;
      checkAdded(appid);
      loadFixes(appid, false);
      return;
    }

    // Same game page. React can re-render or replace the play block; detect that and remount.
    var p2 = getPlayParent(target.node);
    var oldParentEl = state.playParent ? state.playParent.m_element : null;
    var newParentEl = p2 ? p2.parent.m_element : null;
    var replaced =
      state.playNode !== target.node ||
      !state.playBtn ||
      !state.playBtn.isConnected ||
      oldParentEl !== newParentEl ||
      !state.nativeWrap ||
      !state.nativeWrap.isConnected;

    var prevBtn = state.playBtn;
    var prevNode = state.playNode;
    state.playBtn = target.btn;
    state.playNode = target.node;
    state.playParent = p2 ? p2.parent : null;
    state.nativeWrap = p2 ? p2.wrapEl : null;
    rememberPlayTarget(target);

    if (replaced && prevBtn !== target.btn) {
      // Only treat as replaced when the actual button DOM changed; rememberPlayTarget above
      // updates the stored tree/root for the modal machinery.
    }
    if (replaced) {
      var sameDom =
        prevBtn === target.btn &&
        prevNode === target.node &&
        oldParentEl === newParentEl &&
        state.rowEl &&
        state.rowEl.isConnected;
      if (!sameDom) {
        cleanupRow();
        mountRow();
      }
    } else if (
      !state.rowEl ||
      !state.rowEl.isConnected ||
      (newParentEl && !newParentEl.contains(state.rowEl))
    ) {
      cleanupRow();
      mountRow();
    }

    // Keep in sync if the game was added/removed elsewhere while this page stayed open.
    if (
      state.checkingAppId !== appid &&
      !(state.addFlow && state.addFlow.appid === appid) &&
      Date.now() - state.lastPresenceAt > PRESENCE_REFRESH_MS
    ) {
      checkAdded(appid);
    }
    // Same for the LuaTools fixes list (e.g. a fix applied from the desktop app, or the "applied"
    // flag after our own apply/revert flow finished).
    if (
      !(state.addFlow && state.addFlow.appid === appid) &&
      !(state.fixFlow && state.fixFlow.appid === appid && !state.fixFlow.done) &&
      Date.now() - state.fixLoadedAt > FIXES_REFRESH_MS
    ) {
      loadFixes(appid, false);
    }
  }

  function runTick() {
    state.scheduled = null;
    try {
      tick();
    } catch (err) {
      log("tick error: " + err);
    }
  }

  function scheduleTick(delay) {
    if (state.scheduled) return;
    var wait = Math.max(delay || 0, TICK_MIN_MS - (Date.now() - state.lastTick));
    state.scheduled = setTimeout(runTick, wait);
  }

  function boot() {
    ensureStyle();
    try {
      tick();
    } catch (err) {
      log("initial tick error: " + err);
    }
    try {
      if (typeof MutationObserver !== "undefined" && document.body) {
        state.observer = new MutationObserver(function () {
          scheduleTick(200);
        });
        state.observer.observe(document.body, { childList: true, subtree: true });
      }
    } catch (_) {}
    // Polling fallback: React route changes and Steam's CEF timer throttling.
    state.poll = setInterval(function () {
      scheduleTick(0);
    }, 1000);
  }

  window.__LuaToolsBpm = {
    state: state,
    refresh: function () {
      scheduleTick(0);
    },
    closeModal: function () {
      closeModal(true);
    },
    destroy: function () {
      try {
        if (state.scheduled) clearTimeout(state.scheduled);
        state.scheduled = null;
        if (state.poll) clearInterval(state.poll);
        if (state.observer) state.observer.disconnect();
      } catch (_) {}
      if (state.addFlow) cancelAddFlow(state.addFlow);
      if (state.fixFlow) {
        state.fixFlow.done = true;
        stopFixFlow(state.fixFlow, true);
      }
      state.revertFlow = null;
      cancelPresenceCheck();
      closeModal(false);
      cleanupRow();
      var st = document.getElementById(STYLE_ID);
      if (st && st.parentElement) st.remove();
      if (window.__LuaToolsBpmReady === true) window.__LuaToolsBpmReady = false;
    },
  };
  window.__LuaToolsBpmReady = true;

  if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", boot);
  } else {
    boot();
  }
})();
