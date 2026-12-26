# BetterLuaTools

**A fork of [LuaTools](https://github.com/madoiscool/LuaTools) (based on v1.3.4) that brings LuaTools into Steam's Big Picture (GamepadUI) — fully controllable with a gamepad — and adds/removes games and applies/reverts game fixes without restarting Steam.**

**Language:** **English** · [Português (Brasil)](README.pt-BR.md) · [Español](README.es.md) · [简体中文](README.zh-CN.md) · [Русский](README.ru.md)

This repository **is a fork of LuaTools**: the C# code under `src/` is LuaTools 1.3.4 with the BetterLuaTools changes applied on the `betterluatools` branch, and the mod assets (installers, injected frontends, the BetterSteamTools patch, tests and documentation) live at the repository root. (GitHub has no native per-repository README translation, so each language is a separate README file linked above; the detailed docs are in English.)

---

## What it is

[LuaTools](https://github.com/madoiscool/LuaTools) is a Windows client (WPF/.NET 8) that manages `.lua` files in Steam's `stplug-in` and ships a store-page plugin. [BetterSteamTools](https://github.com/madoiscool/BetterSteamTools) (a fork of OpenSteamTool) is the DLL that makes Steam load those luas and applies manifest overrides.

**BetterLuaTools** integrates both and adds:

1. **LuaTools UI inside Big Picture (GamepadUI)** — a row of buttons on every library game page, right below Play/Install/Buy, navigable with a controller:
   - **Add via LuaTools** / **Remove via LuaTools**
   - **Fix via LuaTools** (LuaTools fixes: Denuvo, Online-Fix, Rockstar, generic…)
   - **Restart Steam** (back into Big Picture and reopens the game page)
2. **Hot-add / hot-remove** — `bst/btl-hotadd.patch` makes adding/removing a `.lua` while Steam is running update the library and the native installer **immediately**, in Big Picture **and** desktop mode, with no Steam restart.
3. **Fixes from Big Picture** — pick, apply (progress modal with cancel), revert and see applied state, using the same pipeline as the desktop app (`DownloadQueue` + `ManifestJobFactory`).
4. **Open the game page** — after adding, the game enters the library hot and the mod opens its native Big Picture page (`OpenSteamAppPage`).
5. **Local offline fallbacks + optional Ryuu's Manifest provider** — when lua.tools refuses a download (e.g. its 25/day quota), the add flow and a fix's `manifest` slot reuse what this machine already has (`luavault` and `fixcache`), with no network request. Optionally, the user's own **Ryuu's Manifest** `auth_key` (Settings, obtained by logging in with Discord at generator.ryuu.lol and joining Ryuu's Discord server) can be used as an alternative/fallback provider for `.lua` downloads (50 downloads/day on Ryuu's free tier, under Ryuu's own limits and terms) — selectable as lua.tools-first-with-Ryuu-fallback (default), Ryuu-first, or off — and also lists **Ryuu's fixes** (`generator.ryuu.lol/fixes`) as extra fix entries for installed games in Big Picture.
6. **Robustness and security** — loopback backend with HTTP method checks and CSRF blocking, concurrent CEF bridge with timeouts, serialized queues, C++ locks in BetterSteamTools, fixed cancellation/chaining of fixes and a full audit (see [doc/AUDIT.md](doc/AUDIT.md).

The official LuaTools plugin folder (`%APPDATA%\LuaToolsGui\plugin\`) is **never modified**: the patched DLL prefers files in `%APPDATA%\LuaToolsGui\bpm-mod\`, so plugin updates/reinstalls don't undo the mod UI.

---

## Features

### Big Picture game page
- Vertical button row built from clones of the native buttons and registered as real nodes in GamepadUI's navigation tree (`layout: 1`): D-pad up/down walks the column, A activates, B cancels dialogs.
- The row only appears after the backend confirms whether the game is already added (no more Add → Remove → Remove+Fix flicker) and keeps controller focus on the same button when it is remounted.
- Buttons and text localized in pt-BR and English.

### Fixes (corrections)
- The list is always fetched fresh from the backend when opened (`GetGameFixes` with timeout; invalid responses keep the cache, retried in ~3 s).
- Single fix: details directly; multiple: picker. Details show plain-text description, what will be applied (`.lua` manifest and/or files extracted into the game folder with backups) and Apply/Revert/Cancel buttons.
- **Apply is chained**: the manifest (versioned lua installed into `stplug-in`, hot reload) first; only after it succeeds the fix files are queued and extracted (revert record in `.luatools-fix/<hash>.json`). Status covers the hand-off.
- **Progress modal**: **Hide** is the default button (A only closes the modal; the row button reopens it); **Cancel** is on the right, styled as danger. Polling starts right away ("Starting fix…"), with an error counter and timeouts.
- **Cancel confirms the real state** with `GetGameFixStatus`: already done shows "applied", already failed shows the real error, only then "cancelled". Each flow belongs to one appid.
- **Revert** is serialized with installs (same queue gate) and refused while a job is active; result alerts only appear on the game that started the revert.
- Manifest-only fixes get an "applied" marker in `%APPDATA%\LuaToolsGui\fixstate` (no revert); fixes with files require the game installed; a fix that applied 0 files leaves no fake record/index.

### Hot add / remove
- **Add from the page button**: FastFetch downloads directly or opens the source picker; when done, the "Game added!" dialog offers **Open game page** (selected for the controller) and **Later**.
- **Remove** deletes the `.lua` from `stplug-in` and BetterSteamTools drops the license live; the dialog no longer asks for a restart.
- **Cancel** during source checking aborts the in-flight check; `/remove` also cancels an in-flight add; cancelling during install stops between files.
- The add poll tolerates invalid JSON (counts as an error; 12 errors = failure) and a restarted backend/lost state (`stateAvailable:false` → fails after a few polls instead of hanging on "Checking availability…").

### Store inside Big Picture
- **Add via LuaTools** button on store pages with its own popup, driven by controller `vgp_*` events (D-pad moves, A activates, B/X/Esc closes). On success the **Open game page** button is created and selected automatically; if the page cannot be opened the popup shows the error and stays open.
- The overlay controller resyncs selection when actionable rows appear/disappear, skips non-clickable rows and clears stale focus marks (single highlighted button). Desktop store pages keep the legacy Gamepad API scanner; in BPM it is disabled while the `vgp` controller is active.

### Desktop mode
- The BetterSteamTools patch updates the desktop client's library/home live (Big Picture and desktop share the overview stream).
- The desktop LuaTools app keeps all its screens (Fixes/Downloads use the same pipeline and fallbacks).

### Offline fallbacks and the optional Ryuu's Manifest fallback
- **luavault** (`%APPDATA%\LuaToolsGui\luavault\<appid>`): add uses the already downloaded `default` variant; a fix's `manifest` slot uses the `build` variant whose `BuildId` matches the file name **or** the fix title.
- **fixcache** (`%APPDATA%\LuaToolsGui\fixcache\<appid>\<fix-key>\<slot>.<ext>`): every successful fix download is copied there; if the server later fails (quota, network or timeout) the cache is used without a new request.
- **Ryuu's Manifest (optional fallback / alternative provider; fixes too)**: configure it in **Settings > Ryuu's Manifest**: click **Connect with Discord and copy the auth_key** (`generator.ryuu.lol/login?next=/api` - you must be in Ryuu's Discord server), copy the `auth_key` shown at `/api` and paste it; choose the provider mode (**lua.tools first, Ryuu as fallback** [default], **Ryuu first** or **never use Ryuu**). When lua.tools fails and there is no luavault copy, BetterLuaTools downloads Ryuu's manifest bundle (`GET /api/download/{appid}?file_type=manifest` with `X-Auth-Key`; on 404 it asks for generation once via `/request?appid=` and retries once), a ZIP with `<appid>.lua` (active `setManifestid` pins) and the depot `.manifest` files, installed through the normal `InstallZip` pipeline and captured into the luavault. The add picker shows **Ryuu** as available (in *Ryuu first* mode ahead of the other sources) and the add status says `via Ryuu's Manifest` when the fallback served it. With the `auth_key` configured, **Ryuu's fixes** for installed games are also listed in the Big Picture fixes list (`generator.ryuu.lol/files/fixes.json`, public; ids `ryuu:<filename>`): downloaded from `/fixes/<filename>` with the key, cached in `fixcache`, applied/reverted by the same `ApplyDenuvoFix`/`RevertDenuvoFix` pipeline. Ryuu's free tier allows 50 downloads/day under Ryuu's own limits and terms - it is a separate provider chosen by the user and does **not** bypass lua.tools' 25/day quota. A one-time popup on first launch explains how to connect; the BPM fix picker labels each entry as **LuaTools Fix** or **Ryuu's Manifest Fix**; all mod balloons follow the Steam UI language.
- Without any of these, the download depends on lua.tools (see Limitations).

---

## How it works (short version)

```
Steam (steam.exe)
  dwmapi.dll (proxy) -> OpenSteamTool.dll = BetterSteamTools + bst/btl-hotadd.patch
  license/package-0 hooks, SteamUI queue (QueueTouch/QueueRemoval/RunFrame),
  BuildDepotDependency (setManifestid + self-heal), AppLicensesChanged_t callback
        ^ hot reload of .lua files (FileWatchers)         | CDP 127.0.0.1:8080
LuaTools.exe (WPF) + LuaTools.dll (this fork)
  - HTTP 127.0.0.1:6767 (/has /add /remove /fixes /open-app ...)
  - CefInjectorService: injects scripts into GamepadUI and store, drains bridge RPCs
    (atomic claim, off-loop execution, timeouts)
  - DownloadQueue + ManifestJobFactory: add/fix/revert, fallbacks, fixcache
  - PluginAddService, BigPictureNavigation, SteamAppInfoShardCache
        ^ RPC (window.Millennium.callServerMethod)        | injected scripts
Steam CEF (Big Picture / GamepadUI and store)
  - frontend/luatools-bpm.js -> game-page button row + modals
  - frontend/luatools.js     -> store button/popup + overlay controller
```

1. **Injection**: every ~1 s the `CefInjectorService` polls `http://127.0.0.1:8080/json`, injects `luatools-bpm.js` into the GamepadUI window and `luatools.js` into `store.steampowered.com` pages whenever `__LuaToolsBpmReady` / `__LuaToolsReady` is missing (survives SPA navigation).
2. **RPC bridge**: scripts call `window.Millennium.callServerMethod("luatools", method, args)`. The polyfill stores the call in `_pending` with a 25 s timeout; the injector atomically claims pending entries, runs the matching method against a local HTTP route and delivers the response by calling `__ltDeliver(id, response)` in the page (no timers, which Big Picture's CEF throttles hard).
3. **`.lua` hot reload**: creating/deleting a file in `config/stplug-in` (or editing `opensteamtool.toml`) makes BetterSteamTools' file watchers reparse luas (`LuaConfig`), update package 0 (`NotifyLicenseChanged`), force a full library reload in the `AppLicensesChanged_t` callback, touch changed apps in SteamUI (`QueueTouch`), hide removed apps (`QueueRemoval` clears `OwnershipFlags`) and restore flags when an app is re-added (`CancelRemoval`).
4. **Fixes**: `/fixes/{appid}` queries the lua.tools API and returns `applied`, `canApply`, `canRevert`, `active`. Applying queues the manifest and chains the fix files; reverting uses the backup record.

Full details (route tables, flows, locks, state machines, security, design decisions) are in [doc/ARCHITECTURE.md](doc/ARCHITECTURE.md) (English).

---

## Installation

### End users (Setup.exe + Portable.zip - same style as the official LuaTools v1.3.4 release)

1. Download **`BetterLuaTools-win-Setup.exe`** from the latest Release and double-click it. Like the official `LuaTools-win-Setup.exe` (Velopack 1.2.0), it is a one-click per-user installer: no wizard, installs to `%LOCALAPPDATA%\BetterLuaTools`, creates Desktop and Start Menu shortcuts (`BetterLuaTools`), registers it in Windows *Settings > Apps* and launches the app.
2. On first launch the app deploys the `bpm-mod` frontends and, if Steam does not yet have the patched `OpenSteamTool.dll`/`dwmapi.dll` (or `[update] enabled = false` is missing in `opensteamtool.toml`), runs `patch-steam.ps1` elevated once (UAC) - backing up the originals under `%APPDATA%\LuaToolsGui\betterluatools-backup\steam-bst-original`, closing and relaunching Steam in the same mode if it is running, and deferring while a game is running. It also stops another LuaTools install running from a different folder. Log: `%APPDATA%\LuaToolsGui\betterluatools.log`.
3. **Portable option**: download **`BetterLuaTools-win-Portable.zip`**, extract it anywhere and run **`BetterLuaTools.exe`** - no installation, shortcuts or registry entry; the same first-launch bootstrap is applied (settings still live in `%APPDATA%\LuaToolsGui`).
4. Requirements: Windows 10/11 x64, Steam, .NET 8 Desktop Runtime x64 (the Setup bootstraps it when missing; the portable zip expects it installed), no game running on Steam while the Steam patch/restore is applied.
5. **Uninstall**: Windows *Settings > Apps > BetterLuaTools*. The Velopack uninstall hook removes `bpm-mod` and launches the elevated restore helper (UAC), which restores the original Steam files, relaunches Steam in the same mode if it was running and removes the backup; Velopack then removes `%LOCALAPPDATA%\BetterLuaTools`, the shortcuts and the Apps entry. User data in `%APPDATA%\LuaToolsGui` (settings, luavault, fixcache) is kept.

Release assets mirror the official LuaTools v1.3.4 release: `BetterLuaTools-win-Setup.exe`, `BetterLuaTools-win-Portable.zip`, `BetterLuaTools-<version>-full.nupkg`, `RELEASES`, `releases.win.json`.

Full guide (first-launch bootstrap, portable, uninstall, backups, Ryuu, troubleshooting): [doc/INSTALL.md](doc/INSTALL.md) (English).

### From source

```powershell
# 1) LuaTools (this fork): compiles the app into build\
dotnet build src\LuaToolsGui\LuaToolsGui.csproj -c Release -o build

# 2) Patched BetterSteamTools: clones upstream, applies bst\btl-hotadd.patch and builds
powershell -ExecutionPolicy Bypass -File .\bst\build-bst-release.ps1

# 3) Velopack release (Setup.exe + Portable.zip + feed assets in dist\; needs vpk 1.2.0)
powershell -ExecutionPolicy Bypass -File .\scripts\New-VelopackRelease.ps1 -Version 1.0.1
```

Requirements and details: [doc/BUILD.md](doc/BUILD.md) (English).


## Big Picture controls

| Context | Action | Control |
| --- | --- | --- |
| Game page | Move down from the main button into the LuaTools row | D-pad down / stick |
| LuaTools row (column) | Walk Add/Remove, Fix, Restart | D-pad up/down |
| LuaTools row / modals | Activate | A |
| Modals (buttons side by side) | Switch button | D-pad left/right |
| Fix progress modal | "Hide" is the default (A only hides; row button reopens); "Cancel" is on the right | D-pad right + A |
| Store add popup (success) | "Open game page" is already selected; "Close" is on the left | A / D-pad left |
| Modals | Cancel / back (hides the progress modal) | B or Esc |
| Source picker (FastFetch off) | Pick source (focus leaves Cancel when sources appear) | D-pad + A |
| Store overlays | Move / activate / close | D-pad / A / B or X |

---

## Security

- The HTTP backend listens on `127.0.0.1:6767` only and **checks the HTTP method of every route** (GET for reads/status, POST for actions) and **rejects cross-site calls** (`Sec-Fetch-Site`/`Origin` from external sites → 403). `Access-Control-Allow-Origin: *` was removed. A random web page can no longer trigger `/remove/{appid}`, `/add/{appid}`, `/fixes/.../apply`, etc. via `<img>`/`fetch`.
- There is no session token; local tools (CEF bridge, curl/PowerShell) keep working.
- The BetterSteamTools build compiles its self-updater **out** (`-DOST_ENABLE_UPDATER=OFF`) with version `v1.1.1-btl`; `patch-steam.ps1` also writes `[update] enabled = false` in `opensteamtool.toml`.
- The `PicsDiag` diagnostic (hardcoded app dump and token logging) is compiled out even in `-Logging` builds, and tokens are never logged.

---

## Limitations

- **lua.tools quota**: the 25 downloads/day limit is enforced by the lua.tools server (per account; applies to luas and fix zips from `/api/denuvo/download`). BetterLuaTools **does not bypass** it; fallbacks reuse files already on this machine. Optionally, with the user's own Ryuu's Manifest `auth_key` configured in Settings, a failed lua download without a luavault copy is retried against Ryuu's Manifest (a separate third-party service with its own limits and terms; not affiliated). A fix zip never downloaded before needs the daily reset or a lua.tools Supporter subscription.
- **Big Picture game page** relies on GamepadUI internals (`m_Tree`, `Ctor(tree, parent, ring)`, `layout` 0/1); the script finds the main button by structural hints (`autoFocus` node + `overview.appid`) with a multi-language word fallback. Big Valve changes may require tweaking `frontend/luatools-bpm.js`.
- **`Invalid content configuration` / 0 usable depots**: caused by appinfo missing/in flux in the live PICS cache right after a hot-add. The `BuildDepotDependency` guard fails the call and the self-heal re-evaluates the app every 2 s for up to ~90 s until appinfo arrives; the native download then proceeds. If it persists, use **Restart Steam**.
- **BetterSteamTools depends on `steam-monitor` patterns** for the running Steam build (downloaded automatically to `<Steam>\opensteamtool\pattern|ipc`). If Steam updates and a hook no longer matches, the hook is skipped without crashing, but hot-add may stop until upstream publishes new patterns.
- **`dwmapi.dll` must be the one matching `OpenSteamTool.dll`** (the built-in `ProxyHeal` rewrites it on next boot if different). Never use a Debug `dwmapi.dll` in the Steam root.
- **Updates & future LuaTools compatibility**: the app updates itself from THIS fork's Velopack releases (automatic on Steam-open launches and manual in Settings), so future BetterLuaTools releases bring upstream LuaTools compatibility while our modifications always prevail. The BetterSteamTools updater is compiled out, the TOML updater is disabled, the official BetterSteamTools "update" is never offered, and official plugin updates still cannot override bpm-mod. If an official LuaTools/BST/Steam update replaces our files anyway, the next BetterLuaTools launch detects it and re-applies the patch automatically (UAC).
- **Timer throttling in BPM's CEF store webview** (`visibilityState = "hidden"`): that's why the polyfill delivers responses via `__ltDeliver`, modal initial focus is synchronous, and the store popup selects "Open game page" synchronously.
- **Controller**: the virtual controller (ViGEm/XInput) is not visible to `navigator.getGamepads()` inside BPM's CEF; events arrive as `vgp_*` and native navigation uses GamepadUI's focus tree. Desktop store pages keep the legacy scanner/Gamepad API.
- **Manifest-only fixes** have no revert (no lua/manifest backups to restore).
- **Windows Steam only**; tested with Steam from December 2026 (build 1797911173).

---

## Repository layout

```
src/                      LuaTools 1.3.4 C# code + BetterLuaTools mods (branch betterluatools)
tests/                    LuaTools .NET tests (includes BigPictureNavigationTests)
packaging/
  patch-steam.ps1         elevated helper: backs up originals, installs patched BST DLLs, disables TOML updater
  restore-steam.ps1       elevated helper: restores/removes Steam files on uninstall (preserves launch mode)
frontend/
  luatools-bpm.js         injected into GamepadUI (button row, modals, fixes, add flow)
  luatools.js             injected into the store (button/popup + overlay controller)
bst/
  btl-hotadd.patch        BetterSteamTools patch (hot-add/hot-remove, locks, self-heal, updater off)
  build-bst-release.ps1   builds the patched BetterSteamTools (clone upstream, apply patch, CMake+Ninja)
scripts/
  New-VelopackRelease.ps1 builds the official-style release: setup, portable zip, nupkg, RELEASES, releases.win.json
  Sync-Upstream.ps1     rebases this fork onto a newer upstream LuaTools tag (maintainer helper)
doc/                      documentation (architecture, installation, build, audit)
THIRD-PARTY-NOTICES.md    third-party licenses and credits (read before redistributing)
CHANGELOG.md              version history
LICENSE                   LuaTools' MIT license (kept from upstream)
```

Generated locally and **not committed**: `build/`, `publish/`, `packaging/stage/`, `dist/`, `bin/`, `obj/`.

---

## Documentation (English)

- [doc/ARCHITECTURE.md](doc/ARCHITECTURE.md) — internals: components, HTTP routes, CEF bridge, download queue, fixes, BetterSteamTools patch, frontends, security.
- [doc/INSTALL.md](doc/INSTALL.md) — install, uninstall, backups, flags, auto-update, troubleshooting.
- [doc/BUILD.md](doc/BUILD.md) — requirements, building C# and C++, tests, release packaging.
- [doc/AUDIT.md](doc/AUDIT.md) — audit findings (frontend, backend, BST, scripts) and fixes.
- [doc/LuaTools-README.original.md](doc/LuaTools-README.original.md) — upstream LuaTools README.

---

## License and credits

- The LuaTools base is **MIT** (`LICENSE`, Copyright (c) 2026 LuaTools) and stays MIT in this fork.
- BetterLuaTools' own changes (installer scripts, `frontend/luatools-bpm.js`, changes to `frontend/luatools.js`, docs and the `src/` fixes) are released under **MIT**.
- `bst/btl-hotadd.patch` is a patch derived from **BetterSteamTools / OpenSteamTool**, which is **GPL-3.0**: the patch and generated DLLs (`OpenSteamTool.dll`/`dwmapi.dll`) fall under GPL-3.0. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) and [licenses/GPL-3.0.txt](licenses/GPL-3.0.txt).
- `frontend/luatools.js` derives from the public plugin [madoiscool/ltsteamplugin](https://github.com/madoiscool/ltsteamplugin) (no license file found upstream at publication time); credit to its author, included for interoperability — see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Credits: [madoiscool/LuaTools](https://github.com/madoiscool/LuaTools), [madoiscool/BetterSteamTools](https://github.com/madoiscool/BetterSteamTools), [OpenSteam001/OpenSteamTool](https://github.com/OpenSteam001/OpenSteamTool), [madoiscool/ltsteamplugin](https://github.com/madoiscool/ltsteamplugin), [madoiscool/steam-monitor](https://github.com/madoiscool/steam-monitor), [IlluminaeX/luatools-tools](https://github.com/IlluminaeX/luatools-tools) and [swwayps/luatools-moon](https://github.com/swwayps/luatools-moon).

---

**Notice**: this project modifies the local behavior of the Steam client and LuaTools. Use it only with games/licenses you are entitled to use, respecting Steam's terms of service and your local laws. It hosts or distributes no game content and does not bypass third-party server limits.