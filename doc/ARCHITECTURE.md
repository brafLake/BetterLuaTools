# Architecture

This document explains how BetterLuaTools works end to end: components, data flows, HTTP routes, the CEF RPC bridge, the download/fix pipelines, the BetterSteamTools patch and the injected frontends.

- [1. Components and data flow](#1-components-and-data-flow)
- [2. LuaTools.dll (C# backend)](#2-luatoolsdll-c-backend)
- [3. HTTP API (127.0.0.1:6767)](#3-http-api-1270016767)
- [4. CEF RPC bridge (CDP 127.0.0.1:8080)](#4-cef-rpc-bridge-cdp-1270018080)
- [5. Add pipeline (PluginAddService)](#5-add-pipeline-pluginaddservice)
- [6. Fixes pipeline (Denuvo/Online-Fix/generic)](#6-fixes-pipeline-denuvo-fixgeneric)
- [7. Offline fallbacks](#7-offline-fallbacks)
- [8. BetterSteamTools patch (bst/btl-hotadd.patch)](#8-bettersteamtools-patch-bstbtl-hotaddpatch)
- [9. Frontend: luatools-bpm.js (GamepadUI)](#9-frontend-luatools-bpmjs-gamepadui)
- [10. Frontend: luatools.js (store)](#10-frontend-luatoolsjs-store)
- [11. Security](#11-security)
- [12. Local data and files](#12-local-data-and-files)
- [13. Tests](#13-tests)

---

## 1. Components and data flow

```
┌──────────────────────────── Steam (steam.exe) ───────────────────────────────┐
│  dwmapi.dll (proxy DLL) → OpenSteamTool.dll = BetterSteamTools + bst patch    │
│   • LuaConfig: parsed .lua state (depots, keys, tokens, manifest overrides)   │
│   • Package 0 license injection + AppLicensesChanged_t full library reload    │
│   • SteamUI queue: QueueTouch (added apps), QueueRemoval/CancelRemoval        │
│   • BuildDepotDependency guard + self-heal (0 usable depots → re-eval)        │
│   • File watchers: config/stplug-in and opensteamtool.toml                    │
└───────▲──────────────────────────────────────────────────────────┬────────────┘
        │ .lua files in config/stplug-in (hot reload)               │ CDP :8080
┌───────┴──────────────────────────────────────────────────────────▼────────────┐
│ LuaTools.exe (WPF) + LuaTools.dll (this fork)                                 │
│   • Local HTTP server 127.0.0.1:6767 (this document §3)                       │
│   • CefInjectorService: script injection + RPC bridge (§4)                    │
│   • DownloadQueue + ManifestJobFactory: add/fix/revert, fallbacks (§5-§7)     │
│   • PluginAddService (store popup add), BigPictureNavigation, shard cache     │
└───────▲──────────────────────────────────────────────────────────┬────────────┘
        │ window.Millennium.callServerMethod(...)                   │ injected JS
┌───────┴──────────────────────────────────────────────────────────▼────────────┐
│ Steam CEF                                                                      │
│   • GamepadUI main window (Big Picture): frontend/luatools-bpm.js             │
│   • Store pages (store.steampowered.com): frontend/luatools.js                │
└────────────────────────────────────────────────────────────────────────────────┘
```

- **Steam** loads `dwmapi.dll` from its root, which proxies to `OpenSteamTool.dll` (the patched BetterSteamTools). This is what makes Steam watch `config/stplug-in` and reload licenses live.
- **LuaTools** is the existing desktop app; its DLL was rebuilt from this fork so it contains the mod endpoints, the CEF injector, the download queue, fallbacks, and the BPM helper services.
- **Frontends** are plain JS files loaded from `%APPDATA%\LuaToolsGui\bpm-mod\` (preferred over the official plugin folder). The injector re-reads them on startup and injects them into the CEF targets.

---

## 2. LuaTools.dll (C# backend)

Modified/added files (all in `src/LuaToolsGui/`, diff against upstream v1.3.4 is the fork's history):

| File | Role in BetterLuaTools |
| --- | --- |
| `Services/HttpServerService.cs` | Local HTTP API; route method checks + CSRF gate; add/cancel/remove; fixes endpoints (chained apply, status, cancel, revert); `/open-app`; `/restart-steam-bigpicture`; thread-safe `DownloadItem.Snapshot` reads; tracker serialization. |
| `Services/CefInjectorService.cs` | Loads `bpm-mod` scripts (fallback to plugin folder), injects into GamepadUI and store pages, polyfill (`__ltDeliver`, 25 s timeout), atomic `_pending` claim, off-loop RPC execution, 20 s HTTP timeout per call, `_cdpGate` + `ConcurrentDictionary` sockets, UTF-8 multi-frame fix, `TryOpenPendingAppAsync`, `InstallSteamAppViaSharedContext`. |
| `Services/PluginAddService.cs` | Headless add pipeline for the store popup/page button (`Start`, `Pick`, `Cancel`, `GetState`); locked state transitions; Hubcap timeouts; luavault fallback; state-based completion. |
| `Services/Downloads/ManifestJobFactory.cs` | Builds/manages jobs for manifests, DLC, Denuvo fix slots; chained-friendly fix jobs; `InstallDenuvoManifest` (sniff zip), `ApplyDenuvoFix` (plan/commit/apply/settle, cancellation, zip hardening), `RevertDenuvoFix`; fallbacks (`luavault`, `fixcache`), `fixstate` marker, `IsFixApplied`. |
| `Services/Downloads/DownloadQueue.cs` | Queue + serialized install gate; `RunInstallExclusiveAsync` for reverts; cancellation vs timeout handling; install-phase cancellation checks. |
| `Services/Downloads/DownloadItem.cs` | Observable item + immutable `DownloadSnapshot` published on every property change (atomic reads for HTTP threads). |
| `Services/LuaInstaller.cs` | Installs lua/zip into Steam, records loaded apps (`cache.AddLoadedAppId`), invalidates appinfo shard, raises `Installed`; `NotifyExternalLuaInstalled` for vault fallback. |
| `Services/SteamAppInfoShardCache.cs` | Deletes cached `appinfo_*.vdf` shards containing an appid; remembers pending appids (retried after Steam stops, even for restarts without an appid). |
| `Services/SteamService.cs` | `RestartSteamBigPicture` now also retries pending shard invalidations; startup override cleanup. |
| `Services/BigPictureNavigation.cs` | Deadline/versioned state machine used by `/open-app/{appid}` and post-restart navigation. |
| `Services/LuaToolsApiClient.cs` | `CheckSourcesAsync` throws on non-2xx (throttling/5xx are errors, not "no sources"). |
| `Services/CacheService.cs` | Locked `LoadedAppIds` (`GetLoadedAppIds` copy, `AddLoadedAppId`, etc.). |
| `Services/SteamAppInfoShardCache.cs`, `App.xaml.cs` | Shard cache as above; LuaTools app auto-update disabled. |
| `ViewModels/FixesViewModel.cs` | Desktop revert goes through `queue.RunInstallExclusiveAsync`. |
| `tests/LuaToolsGui.Tests/BigPictureNavigationTests.cs` | Unit tests for the navigation state machine. |

### `LuaToolsApiClient`

- Base URL: `AppConfig.ApiBaseUrl` (lua.tools). Auth: Supabase bearer token (guest mode allowed for source checks / search).
- Its `HttpClient` timeout is 5 minutes (large manifest zips). The fixes list lookup goes through `DenuvoFixLookup` (§ fixes), so a slow API never holds a BPM request.

---

## 3. HTTP API (127.0.0.1:6767)

`HttpServerService` listens only on loopback. Every request goes through `IsTrustedCaller` first (see §11), then the route table checks **both path and HTTP method**. Unknown path/method → `404 {"success":false,"error":"Not found"}`; an id `SteamAppId.TryParse` refuses → `400 invalid appid`; internal errors → `500 {"success":false,"error":"Internal error"}` (details only in `plugin-backend.log`).

| Method | Route | Handler / purpose |
| --- | --- | --- |
| GET | `/has/{appid}` | Whether `<appid>.lua` exists in `stplug-in`. |
| POST | `/add/{appid}` | Body `{name?}`. Starts `PluginAddService.Start` (store popup add). |
| GET | `/add-status/{appid}` | Serialized `AddState`: `checking`, `fastFetch`, `sourcesLoaded`, `sources[]`, `installStatus`, `installFailed`, `error`, `installed` (completed this add), `busy`, `luaOnDisk`, `stateAvailable`. |
| POST | `/add-source/{appid}` | Body `{source}`. `PluginAddService.Pick`. |
| POST | `/check-sources/{appid}` | Direct manifest-backend source check (legacy store path). |
| POST | `/download/{appid}` | Body `{source}`. Legacy queue add (`manifest:{appid}`), 409 if active. |
| GET | `/download-status/{appid}` | Legacy popup status contract (`state: {status, bytesRead, totalBytes, currentApi, error, ...}`). |
| POST | `/cancel/{appid}` | Cancels `PluginAddService` check AND active `manifest:{appid}` queue item. |
| POST | `/remove/{appid}` | Cancels in-flight add/check for the appid and waits up to 4 s for an install that is already writing, then `LuaInstaller.Remove` (also used by the Manage page): LoadedAppIds entry, `<appid>.lua` and `.disabled`. Its `Removed` event refreshes Manage, Builds and Home. |
| GET | `/new-dlc/{appid}` | `{success, dlc, all:[{appid,name,state}], cost, perDlc, pending}` (`DlcUpdateService`). `dlc`: released DLCs an added game lacks; `all`: every released one as `included`/`off`/`missing`, for added games and for bought ones (installed, or the running Steam has them). One Steam check per game per day (`newdlc.json`). |
| POST | `/update-dlc/{appid}` | Body `{dlc?:[appid]}` (none = every missing one). `{success, code?}` (`fix`, `busy`, `notAdded`, `login`). Progress and cancel as for an add; `/add-status` ends with `dlcAdded` and `dlcMissing`. Added game: one manifest download, and the lua only changes when a chosen DLC gets in; old lines are kept, switched-off ones come back only when chosen. Bought game: one DLC generate per DLC (`<dlc>.lua`, base game not declared). Then `SteamClient.Apps.SetDLCEnabled` asks Steam for the content of an installed game. |
| GET | `/fixes/{appid}` | Fixes list: `{success, appid, name, headerImage, installed, fixes:[{id,title,description,tags,hasManifest,hasFix,manifestFilename,fixFilename,applied,canApply,canRevert,active}]}`; `success:false,error` when the API lookup fails (distinct from "no fixes"). |
| POST | `/fixes/{appid}/apply` | Body `{fix,title?,gameName?}`. Validates (files require install dir; not already applied), creates tracker atomically, enqueues manifest (and chains the fix slot) or the fix slot directly. |
| | (apply, continued) | If the `fix` slot fails or is cancelled after the pinned lua was installed, `FixPinGuard` puts the previous lua back. |
| GET | `/fixes/{appid}/status?fix=` | `{success, found, status:{status, ok, step, stepStatus, percent, message, appid, fix, title}}`. |
| POST | `/fixes/{appid}/cancel` | Body `{fix}`. Marks tracker cancelled, cancels active items, returns aggregated status. |
| POST | `/fixes/{appid}/revert` | Body `{fix,gameName?,join?}`. Refused while tracker active; runs `RevertDenuvoFix` through `DownloadQueue.RunInstallExclusiveAsync`. Answers `code:"reverting"` after 8 s if it is still running; asking again with `join:true` waits for that same revert. |
| POST | `/open/fix/{appid}` | Brings up the desktop LuaTools window on the Fixes page for the app. |
| POST | `/open-app/{appid}` | Registers a pending BPM navigation: `CefInjectorService.RequestOpenAppNow(appId)` (injector sends `steam://open/games/details/<appid>` once, and again only if the page did not open; nothing is sent while Big Picture is closed; timeout 45 s). |
| POST | `/open/settings` | Brings up the desktop LuaTools Settings page. |
| POST | `/open-url` | Opens an `http(s)` URL in the default browser. |
| POST | `/restart-steam` | `SteamService.RestartSteam()` (plain restart). |
| POST | `/restart-steam-bigpicture` | Body `{appid?}`. Gate (`_bigPictureRestartGate`), stops Steam, clears stale startup override, drops shard (appid + pending), sleeps 4 s, launches `steam.exe -gamepadui`; with appid schedules post-restart navigation. |
| POST | `/check-updates` | Runs the update flow in the background. |
| GET / POST | `/loaded-apps` | Reads (`{apps:[{appid,name}]}`) / clears the "games added since last restart" list. |
| GET | `/api-list`, `/icon` | Source names list, app icon data URL. |

Notes:
- `BpmFixTracker` holds `ManifestItem`, `FixItem`, `ExpectsFix`, `Cancelled`, `ChainFailed/ChainMessage` under `Gate`. Trackers are created/checked under `_bpmFixJobsGate`. `IsActive` also covers the moments without a running item: accepted but not queued, and between the manifest and the fix files.
- **Chained apply**: when a fix has both slots, `/apply` enqueues only the manifest job and subscribes to its `Status` change; on `Completed` it enqueues the `fix` job (unless cancelled or the tracker was replaced). `QueueFragment` is not used — `DownloadQueue` runs downloads concurrently and installation is the only serialized step, so enqueueing both at once did not guarantee order.
- Status derivation: manifest slots first, then fix; while the fix job is pending in the chain the tracker reports `running` with `step:"fix", stepStatus:"Queued"`; a chaining failure reports `error`; a cancelled manifest reports `cancelled` even if it completed.
- All `DownloadItem` reads outside the WPF dispatcher go through `item.Snapshot` (an immutable `DownloadSnapshot` record), never the live properties.

---

## 4. CEF RPC bridge (CDP 127.0.0.1:8080)

### Injection
Every 150 ms tick drains the bridge; the slow cadence (every 7th tick, ~1 s) fetches `http://127.0.0.1:8080/json`, and for each page target:
- GamepadUI main window (`about:blank?createflags=…&useragent=Valve Steam Gamepad…`, no `browserviewpopup`): injects `_polyfillJs + luatools-bpm.js` when `AliveCheck` answers exactly `false`. `WithBuildMark` writes a hash of the script on the instance it created (`__LuaToolsBpm.build`), so after an app update the old script is destroyed and replaced while Steam stays open, but not while one of its dialogs or jobs is open. Script file gone = the running one is taken out.
- `store.steampowered.com` pages: injects `_polyfillJs + luatools.js` if `window.__LuaToolsReady !== true`.
- SharedJSContext is kept for restart navigation and `InstallSteamApp`.

Scripts are read at startup from `%APPDATA%\LuaToolsGui\bpm-mod\` with fallback to `%APPDATA%\LuaToolsGui\plugin\`.

### Polyfill (`BuildInlinePolyfill`)
- Wraps existing `window.Millennium.callServerMethod`: calls with plugin `"luatools"` go to `ltCall`, everything else passes through (coexists with Millennium plugins).
- `ltCall(method, args)`: stores `{method, args, ts}` in `_pending[id]`, returns a Promise with a **25 s timeout** (`Error("LuaTools did not respond")`), cleared when `__ltDeliver(id, {v})` or `__ltDeliver(id, {e})` arrives.
- `_readyResponses` is kept as a fallback for older polyfills.

### Draining (`ProcessSingleTab`)
1. One `Runtime.evaluate` **claims pending requests atomically**: iterates `window.Millennium._pending`, snapshots and `delete`s each key. Deleting keys (instead of replacing the object) preserves the object identity held by `ltCall`. If delivery later fails, the request is **not** re-executed (non-idempotent POSTs like `StartLuaToolsAdd` used to be replayed).
2. Each request runs in a background task (`Task.Run`): `CallBackendMethod(method, args)` maps the RPC name to an HTTP method + route (same table as §3), substitutes `{placeholders}` from the JSON args, and performs the HTTP request with a **20 s** timeout. `InstallSteamApp` is special (uses SharedJSContext).
3. Delivery: one evaluate calling `M.__ltDeliver(id, response)` per response.

### CDP sockets
- `ConcurrentDictionary<string, ClientWebSocket>` keyed by tab id; `EvaluateReturnAsync` serializes all sends/receives through `_cdpGate` (SemaphoreSlim(1,1)), increments `_cdpId` inside the gate, reads whole WS messages into a `MemoryStream` and decodes UTF-8 once per message, matches `id`, and evicts the socket on any error.

### RPC map (injector → backend)

| RPC name | HTTP |
| --- | --- |
| `HasLuaToolsForApp` | GET `/has/{appid}` |
| `CheckApisForApp` | POST `/check-sources/{appid}` |
| `StartAddViaLuaToolsFromUrl` | POST `/download/{appid}` |
| `GetAddViaLuaToolsStatus` | GET `/download-status/{appid}` |
| `CancelAddViaLuaTools` | POST `/cancel/{appid}` |
| `DeleteLuaToolsForApp` | POST `/remove/{appid}` |
| `StartLuaToolsAdd` | POST `/add/{appid}` |
| `GetLuaToolsAddStatus` | GET `/add-status/{appid}` |
| `PickLuaToolsAddSource` | POST `/add-source/{appid}` |
| `GetNewDlc` / `UpdateGameDlc` | GET `/new-dlc/{appid}` / POST `/update-dlc/{appid}` |
| `OpenSettings` / `OpenFix` | POST `/open/settings` / `/open/fix/{appid}` |
| `RestartSteam` / `RestartSteamBigPicture` | POST `/restart-steam` / `/restart-steam-bigpicture` |
| `OpenSteamAppPage` | POST `/open-app/{appid}` |
| `GetGameFixes` | GET `/fixes/{appid}` |
| `ApplyGameFix` / `GetGameFixStatus` / `CancelGameFix` / `RevertGameFix` | POST `/fixes/{appid}/apply` · GET `/fixes/{appid}/status?fix=` · POST `.../cancel` · POST `.../revert` |
| `OpenExternalUrl` / `CheckForUpdatesNow` | POST `/open-url` / `/check-updates` |
| `ReadLoadedApps` / `DismissLoadedApps` | GET/POST `/loaded-apps` |
| `GetApiList` / `GetIconDataUrl` | GET `/api-list` / `/icon` |

---

## 5. Add pipeline (PluginAddService)

State per appid (`AddState`): `GameName`, `Checking`, `FastFetch`, `SourcesLoaded`, `Sources[]` (`Name`, `DisplayName`, `Status`, `NeedsKey`, `Locked`, `Stats`, `Downloading`, `Progress`, `Indeterminate`), `InstallStatus`, `InstallFailed`, `Error`, `Busy`, `Cancelled`.

1. **`Start(appid, name)`** — under `_stateGate`: if an add for the appid is `Busy`, ignore; otherwise cancel the previous state, create a new one (`Checking=true`, `FastFetch=settings.FastFetch`), store it, and run `CheckAsync`.
2. **Source check** —
   - Hubcap status (if a Hubcap key is configured): `WithTimeoutAsync(..., 10s)`.
   - In FastFetch mode, if Hubcap can serve it and `GetStatsAsync` (10 s timeout) says the quota is available → publish just the Hubcap row and `DownloadAsync`.
   - Otherwise `CheckSourcesWithTimeoutAsync`: `api.CheckSourcesAsync` bounded to 10 s per attempt, one retry; `CheckSourcesAsync` now throws on non-2xx (so 429/5xx are retried/surfaced instead of becoming "no source").
   - Hubcap row is synthesized as available/unknown/unavailable; key-gated rows without a key are locked; rows ordered premium-first.
   - FastFetch on: resolve Hubcap lock (`FillHubcapBadgeAsync`, 8 s timeout), publish rows, pick the first `CanDownload` row (else `Err_NoSourceAvailable`), and `DownloadAsync`.
   - FastFetch off: publish rows immediately, then fill usage badges (`FillBadgesAsync`, best-effort, timeouts).
   - Every publish/auto-download step checks `IsActive(appId, state)` (not cancelled and still the current state).
3. **`Pick(appid, sourceName)`** — under `_stateGate`: validates state/active/busy/found row, then sets `state.Busy = true` atomically and runs `DownloadAsync(..., busyClaimed: true)`. A second Pick can no longer start a parallel download.
4. **`DownloadAsync`** — creates the `manifest:{appid}` job with `jobs.CreateManifestJob(appId, state.GameName, row.Name, row.NeedsKey)` and enqueues it. Mirrors `Downloading/Progress/Indeterminate` from the item's `PropertyChanged`. Awaits `item.Completion`:
   - **Cancelled** (state cancelled/removed, or `item.Status == Cancelled` from `queue.Cancel`, e.g. the desktop Downloads page): logs; for a queue-side cancel sets `Error = Err_CancelledByUser`/`InstallFailed = true`; **never** falls back to the luavault after a cancel.
   - **Failed** (`result == null || !result.Ok`): if not key-gated and `TryApplyVaultLua` succeeds → success; else `Error = failure`, `InstallFailed = true`.
   - **Success**: `InstallStatus = result.Message + " " + Add_FastFetch_Via(row.Name)`.
   - `finally`: clears row flags and `state.Busy = false` under `_stateGate`.
5. **`TryApplyVaultLua`** — only the `Default` variant (`variants.FirstOrDefault(v => v.Kind == Default)`); `vault.Apply(appId, pick)` writes the lua; then `installer.NotifyExternalLuaInstalled(appId)` (LoadedAppIds, shard invalidation, `Installed` event); sets `InstallStatus` to the localized `Add_Status_AddedFetch`.
6. **`Cancel(appid)`** — under `_stateGate`: removes state, sets `Cancelled=true`, `Checking=false`. The HTTP `/cancel` also cancels the queue item.

`HandleAddStatus` projects the state; `installed` is true only when `!Busy && !InstallFailed && InstallStatus != null`. With no state, `stateAvailable=false` is returned so the frontend can fail instead of waiting forever.

The manifest job itself (`CreateManifestJob`):
- Download (non-key-gated sources, `DownloadManifestWithFallbackAsync`):
  - **Provider mode** (`Settings.RyuuMode`): `fallback` (default: lua.tools first, Ryuu's Manifest only when lua.tools fails and there is no local copy), `primary` (Ryuu's Manifest first, lua.tools + luavault as fallbacks) or `off` (never use Ryuu). Ryuu is only used when `Settings.RyuuAuthKey` is configured.
  - lua.tools: `api.DownloadManifestAsync(appId, source, gameName)`.
  - Ryuu's Manifest (optional network provider, `LuaToolsApiClient.DownloadRyuuLuaAsync`): `GET https://generator.ryuu.lol/api/download/{appid}?file_type=manifest` with `X-Auth-Key: <auth_key>` (header never logged). This returns Ryuu's ZIP bundle: `<appid>.lua` with **active** `setManifestid` pins plus the depot `.manifest` files (same shape as the lua.tools manifest download). On 404 it calls `GET /request?appid=` once, waits 5 s and retries once. The ZIP is sniffed (`PK`) and installed through `InstallManifest` → `LuaInstaller.InstallZip` (lua to `config\stplug-in`, manifests to `depotcache`) and captured into the luavault (Default variant). The earlier implementation used the bare `?file_type=lua` endpoint, whose lua has commented manifest pins and no manifests - that made Steam install only depots already cached in `depotcache` (GTA Vice City DE installed only the 283 MB shared redistributable depot 1899671 and failed with a missing executable). Downloaded files carry `Provider = "Ryuu's Manifest"`, which `InstallManifest`/`JobResult` propagate so the add status and logs say `via Ryuu's Manifest`. The key is obtained by the user at generator.ryuu.lol after logging in with Discord (`/login?next=/api` shows the auth_key; joining Ryuu's Discord server is required by Ryuu). Its free tier allows 50 downloads/day and Ryuu's own limits/terms apply; it does not touch the lua.tools quota.
  - `PluginAddService.CheckAsync` overrides the upstream source probe for Ryuu (the legacy probe reports `error 403`): with a configured key and mode != `off` the row is published as `available`; in `primary` mode it is moved ahead of the other standard sources so FastFetch picks Ryuu first. Source rows for other providers are unchanged.
  - Local luavault: `TryGetVaultLua(appId)` (staged as `<appid>.lua`, `Default` variant only, `Provider = "local cache"`) - tried before the Ryuu fallback in `fallback` mode.
  - `OperationCanceledException` is rethrown only when the caller token was cancelled (an HTTP timeout falls back, not silently cancels).
- Install: `InstallManifest` - `IsZip(file)` sniffs `PK\x03\x04`; `installer.InstallZip` or `InstallLua`; deletes the staged file in `finally`; returns a message and `installer.ReadInstalledLua(appId)` as the installed path, plus `Provider = file.Provider`.

---

## 6. Fixes pipeline (Denuvo/Online-Fix/generic)

### List — `GET /fixes/{appid}`

- `DenuvoFixLookup.GetAsync(appId, patience)`: returns `(Ok, Data)`; one request per appid at a time (30 s limit), joined by whoever asks meanwhile. The list route waits 6.5 s (the page gives up at 8 s) and Apply 12 s (page: 15 s). Remembered for 120 s (list) or 15 s (nothing or failure); on failure a list younger than 10 min stays. Without lua.tools the route answers Ryuu's fixes with `partial:true` and the page asks again after 3 s. 404 → `Ok=true, Data=null` ("no fixes"); timeout/network → `Ok=false` → route returns `{success:false,error}`.
- **Ryuu's Manifest fixes (`GetRyuuFixesForAppAsync`)**: when `Settings.RyuuAuthKey` is set and `RyuuMode != "off"`, `api.GetRyuuFixesAsync(appId)` reads the public `https://generator.ryuu.lol/files/fixes.json` (cached ~10 min in memory; listing needs no auth) and maps each entry `{filename, href, size, badges}` to a `DenuvoFix` with `Id = "ryuu:" + filename`, `HasFix = true`, `HasManifest = false`, `FixFilename = filename`, `Title = filename without extension`, tags = badges, description "Ryuu's Manifest: …". These entries are appended **after** the lua.tools fixes in the response (the lua.tools list stays authoritative; any Ryuu listing failure returns none). Only Ryuu's https host is accepted for the download URL (`ResolveRyuuFixUrlAsync` validates scheme + host `generator.ryuu.lol`).
- **online-fix.me fixes (`OnlineFixSite`)**: only for an installed game, whose appmanifest name is the only thing the site gets. `GET https://uploads.online-fix.me:2053/uploads/<name>/Fix%20Repair/` is a public folder listing (401 = no such folder); when no spelling of the name exists, the site's own search is used and only a page with exactly the same title counts. Offered: single-volume `*fix*` archives, except those for other stores (GDK/Xbox, Epic, GOG). `Id = "onlinefix:<folder>/<file>"`, listed **after** the others, so second when Ryuu is not configured. The list waits 2.5 s, then answers with `partial:true`; the lookup goes on and is remembered for 10 min (1 min after a failure).
- For each fix: `applied = ManifestJobFactory.IsFixApplied(appId, installDir, fix)`:
  - record file `<installDir>\.luatools-fix\<SafeFixKey(fixId)>.json` exists (fix slot), or
  - for **manifest-only** fixes (`!HasFix && HasManifest`): marker `%APPDATA%\LuaToolsGui\fixstate\<appid>\<SafeFixKey(fixId)>.json` exists.
- `canApply = (HasFix ? installDir != null : HasManifest) && !applied`.
- `canRevert = applied && installDir != null && HasFix`.
- `active` = aggregated live status of the tracker for `(appid, fixId)`.

### Apply — `POST /fixes/{appid}/apply`

Validation: fix exists (fresh API lookup with cache; a `ryuu:` id is resolved from `GetRyuuFixesForAppAsync`, an `onlinefix:` one from `OnlineFixSite`), has at least one slot; **if `HasFix`, the game must be installed** (even when a manifest slot also exists); not already applied (`IsFixApplied`); if a tracker for `(appid, fixId)` is active → reuse its status. The check-and-insert of the tracker is atomic under `_bpmFixJobsGate`.

### online-fix.me fix download — `DownloadOnlineFixAsync`

- `OnlineFixSite.DownloadAsync` opens the folder again (the file must still be listed), then gets the file with that folder as `Referer` and the anonymous cookie the folder set (kept in memory by the shared HTTP handler, never logged). The RAR/7z/ZIP, protected by the site's public password, is repacked as a ZIP with SharpCompress and goes through the same `ApplyDenuvoFix`. A copy stays in `fixcache` for when the site fails.
- The site's archives start at the game itself, which some games keep in a subfolder of the install folder (How to Fish): `GameRoot` finds the one folder, at most two levels down, that has a file the fix replaces.
- All three sources hand out the same files for an online fix, so a second one is refused while one is applied (`OtherOnlineFixApplied`): before the download when the id tells it is an online fix, otherwise when its files are planned.

### Ryuu's Manifest fix download — `DownloadRyuuFixWithFallbackAsync`

- `ResolveRyuuFixUrlAsync(appId, filename)` → href from the cached fixes list (or canonical `https://generator.ryuu.lol/fixes/<filename>`), host validated.
- `DownloadRyuuFixAsync(appId, filename, url, authKey)`: `GET <url>` with `X-Auth-Key`; non-2xx → `ApiException` with status + short body; staged file keeps a sanitized `.zip` name.
- On success the file is copied to `FixCachePath(appId, fixId, "fix", filename)` (`fixcache\<appid>\ryuu_<safe filename>\fix.zip`; `SafeFixKey` maps `:` to `_`). On failure (not configured / 401 / 50-per-day limit / network) the cached file is replayed if present; otherwise the exception surfaces in the fix status. Installation is the ordinary `ApplyDenuvoFix` (Phase 1-4: plan, provisional record, backup + extract with `.luatools-fix/` and size guards, settle, index), and revert uses the same `RevertDenuvoFix` record/backup logic.

- Fix with manifest only: enqueue `jobs.CreateDenuvoJob(fixId, "manifest", …, appId, gameName, title)`.
- Fix with fix only: enqueue the `"fix"` job.
- Fix with both: enqueue `"manifest"`, set `ExpectsFix=true`, subscribe to the item's `PropertyChanged`; when `Status` becomes non-active and `Completed`, enqueue `"fix"` (unless tracker cancelled/replaced). If the enqueue throws, `ChainFailed=true, ChainMessage=ex.Message`. If a cancel raced with the chain, the freshly enqueued fix item is cancelled immediately.

### Job download — `DownloadDenuvoWithFallbackAsync` (DedupeKey `denuvo:{appid}:{fixId}:{slot}`)

1. `api.DownloadDenuvoAsync(fixId, slot, fallbackName, progress, ct)` (auth + daily quota at `/api/denuvo/download`, then R2 URL). On success the file is copied to the fix cache.
2. On failure (any exception except a real user cancel):
   - `fixcache\<appid>\<SafeFixKey(fixId)>\<slot><ext>` if it exists and is non-empty → staged copy returned.
   - For `slot == "manifest"`: match a build id (6+ digits) in `fallbackName` first and `fixTitle` second; try each against `luavault` build variants (`TryGetVaultLua(appId, buildId)`); if found, the text is staged as `fallbackName`.
   - Otherwise rethrow.
3. For the `"fix"` slot, the job's download delegate first checks `library.GetInstallDir(appId)` and aborts with `Fixes_Toast_GameNotFound_Body` (no quota spent) if the game is not installed.

### Install: manifest slot — `InstallDenuvoManifest`

- `isZip = IsZip(file.FilePath)` (bytes, not extension).
- `installer.InstallZip(file, appId, forceLocked: true)` or `InstallLuaFile(..., forceLocked: true)` — pins are kept so the build stays fixed.
- On success writes the `fixstate` marker (above) and shows `Fixes_Toast_FixInstalled`; returns `JobResult(true, message, installer.ReadInstalledLua(appId))`. Staged file deleted in `finally`.

### Install: fix slot — `ApplyDenuvoFix(file, appId, fixId, gameName, ct)`

1. **Plan**: `ZipFile.OpenRead`; for each file entry: normalize `/`; skip+count entries under `.luatools-fix/` (never let a fix plant a revert record); `ResolveInside(installDir, entry.FullName)` (zip-slip containment) must resolve inside the install dir; enforce limits (8 GB per entry, 32 GB planned total); plan `(relPath, dest, bakRel?, entry)` where `bakRel = <fixKey>/<relPath>.bak` when the destination already exists.
2. **Commit**: creates the journal (`<fixKey>\<pendingId>.journal`) and writes the provisional record (`<installDir>\.luatools-fix\<fixKey>.json`, with `pendingId`) listing planned entries; a failure here aborts untouched. Each file is staged beside its destination and journalled with its hashes before it replaces it, so revert can trust exactly those entries if the process dies. A retry over an existing record inherits its entries: files it added stay `added`, backed-up originals stay the originals.
3. **Apply**: for each planned entry: if token cancelled → stop before the entry (`interrupted = true`); back up existing files (`bakAbs` never overwritten) and hash the original (`HashBefore`); create directories, extract to a `.luatools-*.tmp` file, verify its length and move it over the destination; hash what landed (`HashAfter`); failures stay out of `applied` (`failed++`).
4. **Settle**:
   - `applied.Count == 0` and nothing inherited: delete the provisional record and the `<fixKey>` backup folder, do not index, return failure (or `Err_CancelledByUser` if interrupted; no toast when interrupted).
   - Otherwise rewrite record with settled entries, `fixIndex.Add(...)`.
   - Interrupted: returns `JobResult(false, PartiallyApplied(failed + notApplied), installDir)`; the queue then finishes the item as `Cancelled` because the token is cancelled and `result.Ok` is false.
   - `failed > 0`: `Fixes_Toast_PartiallyApplied`.
   - Success: `Fixes_Toast_FixApplied` + message.

### Revert — `RevertDenuvoFix(appId, fixId, gameName)`

- Record must exist (`Fixes_Revert_NoRecord` otherwise). For each entry:
  - `modified` with `BackupPath`: backup must exist (else error — original gone); restore only if the current file hash matches `HashAfter` or `HashBefore` (null = legacy, no check); otherwise conflict.
  - `added`: delete only if the file hash matches `HashAfter`; otherwise conflict. `OnlineFix.ini` is deleted even when changed: the fix writes to it when the game starts.
- Conflicts reported first (`Fixes_Revert_Conflict_Body` with file + count); then errors (`Fixes_Revert_Partial_Body`) keeping backups/record for retry; on full success deletes `<fixKey>` backups, the record, the `fixstate` marker, and `fixIndex.Remove`.
- Serialization: `HandleRevertFix` and `FixesViewModel.ConfirmRevert` call `DownloadQueue.RunInstallExclusiveAsync(() => jobs.RevertDenuvoFix(...))`, which waits on the same `_installGate` used by job installs.

---

## 7. Offline fallbacks

| Fallback | Location | Used by | Notes |
| --- | --- | --- | --- |
| luavault (add) | `%APPDATA%\LuaToolsGui\luavault\<appid>\<hash>.lua` + `index.json` | `PluginAddService.TryApplyVaultLua`, `TryGetVaultLua` in manifest downloads | Only the `Default` variant for add (build variants are version-pinned luas from fixes). `ManifestJobFactory.TryGetVaultLua()` for add uses `Default ?? variants[0]`. |
| luavault (fix manifest) | same | `DownloadDenuvoWithFallbackAsync` slot `manifest` | Picks a `Build` variant whose `BuildId` equals the 6+ digit number found in the manifest filename or fix title. Installed with `forceLocked`. |
| fixcache | `%APPDATA%\LuaToolsGui\fixcache\<appid>\<SafeFixKey(fixId)>\<slot><ext>` | `DownloadDenuvoWithFallbackAsync` | Every successful `DownloadDenuvoAsync` is copied there. Replayed offline when the API refuses (quota, network, timeout). |
| fixstate | `%APPDATA%\LuaToolsGui\fixstate\<appid>\<SafeFixKey(fixId)>.json` | `InstallDenuvoManifest`, `IsFixApplied`, revert | Marks manifest slot applied. Thin record `{AppId, FixId, AppliedAt}`. |
| Ryuu's Manifest (optional provider) | `https://generator.ryuu.lol` (API `X-Auth-Key`; manifest ZIP `/api/download/{appid}?file_type=manifest`; fixes list `/files/fixes.json` public, downloads `/fixes/<file>.zip` behind the key) | add/manifest download fallback (`fallback`/`primary` mode) and Ryuu fixes in `/fixes/{appid}` | Free tier: 50 downloads/day; requires Discord login at generator.ryuu.lol and membership of Ryuu's Discord server; stored locally as `Settings.RyuuAuthKey` (never logged). Manifest ZIP installs through `InstallZip` (active pins + manifests); Ryuu fix zips are cached in the same `fixcache` (`ryuu:` ids). |

Limits of fallbacks: the lua.tools 25/day quota is enforced server-side (`Daily limit reached (25/day). Become a Supporter for unlimited downloads.`). Local fallbacks never bypass it; a fix zip that was never downloaded on this machine cannot be applied offline until a download succeeds (which fills the fixcache). The optional Ryuu's Manifest provider is a separate third-party service with its own account/quota rules (50/day free), selected by the user in Settings; it is not affiliated with this project and does not alter the lua.tools quota.

---

## 8. BetterSteamTools patch (`bst/btl-hotadd.patch`)

Base: `madoiscool/BetterSteamTools` main (`67e90424`, v1.1.1). Built as `v1.1.1-btl` with `-DOST_ENABLE_UPDATER=OFF` and logging compiled out (`OST_RELEASE_LOGGING=OFF`).

### Modified areas

| File | What the patch changes |
| --- | --- |
| `Utils/Config/LuaConfig.{h,cpp}` | `g_cfgMutex` (recursive) protects every global map/set/vector and per-file tracking; `g_luaMutex` (recursive) serializes all `lua_State` use (`ParseFile`, `ParseDirectory`, `ReloadDirectories`, `CallManifestFetchCode*`); lock order is always lua → cfg. `GetManifestOverrides()` returns a snapshot copy; `GetEticketUrl()` returns by value; `GetStatSteamId` does network lookup outside the lock; `GetLibraryRootAppIds` overflow-safe; `RequeuePendingAdditions`. |
| `Hook/Hooks_Package.cpp` (+ `.h` if present) | `g_injectMutex` (recursive) serializes `TryInitFakeLicenseOnce`/`InitFakeLicenseOnce` and all package-0 `AppIdVec` mutations. `g_pInjectedPackageInfo` atomic. Dedupe on init and on additions. On grow failure additions are requeued. `NotifyLicenseChanged` releases the lock before marking license changed; queues UI removals before any early return; arms the one-shot license retry. `CheckAppOwnership` handles `pOwn == nullptr`, calls `MaybeRetryLicenseChange`. |
| `Hook/Hooks_CallBack.{h,cpp}` | Forces `m_bReloadAll = true` on `AppLicensesChanged_t` (guarded by callback size), increments `LicenseCallbackCount()`, and only logs `m_unCount`/`m_unAppsAdded` when the full struct is present. |
| `Hook/Hooks_SteamUI.cpp` | `FillInAppOverview` (PurchasedTime from lua mtime, active download tracking); `BuildCompleteAppOverviewChange` copies removed ids under lock then calls `RepeatedFieldUint32_Add` outside the lock; `RunFrame` drains removals (saves `OwnershipFlags` to `g_clearedOwnership`, clears flags, bit-test `Uninstalled` → `g_removedAppIds`), then restores (skip if lua gone, keep saved flags and requeue if `GetAppByID` returns null, OR flags into `OwnershipFlags`), then touches (skip if lua gone), then self-heal re-eval (45 × 2 s; counters cleaned for capped-out apps). `QueueRemoval` erases pending restore/touch for that id; `CancelRemoval` only queues a restore if flags were cleared for it. |
| `Hook/Hooks_Manifest.cpp` | `BuildDepotDependency`: applies `setManifestid` overrides from the snapshot, then evaluates the guard ("0 usable depots" for lua apps) and the self-heal, then clears the re-eval counter on success. `YldLoadDepotManifest` pre-seeds manifests for lua depots. |
| `Hook/Hooks_NetPacket.cpp` | PICS request/response access-token patching (patches app tokens for lua apps, logs tokens only as `tok=set`), `PicsDiag` compiled out unless both `OPENSTEAMTOOL_LOGGING_ENABLED` and `OPENSTEAMTOOL_PICS_DIAG` are defined. |
| `dllmain.cpp` | `StartBetterLuaTools`: opens our app with Steam. |
| `CMakeLists.txt` / build | `-DOST_ENABLE_UPDATER=OFF` disables `AppUpdater` entirely; `-DOPENSTEAMTOOL_VERSION=v1.1.1-btl`. |

### Hot-add sequence

1. User adds a game → LuaTools writes `<Steam>\config\stplug-in\<appid>.lua` (manifests are downloaded by Steam itself).
2. `LuaFileWatcher` / `ConfigFileWatcher` → `LuaConfig::ReloadDirectories` (or `ParseFile`/`UnloadFile`): Lua callbacks (`addappid`, `addtoken`, `setmanifestid`, `pinapp`, …) mutate the locked maps; pending additions/removals accumulate (`g_depotRefCount` 0→1 / 1→0).
3. `Hooks_Package::NotifyLicenseChanged()` (under `g_injectMutex` for the package-0 part): removes unloaded ids from package 0, appends new ids (deduped), releases the lock, calls `Hooks_SteamUI::CancelRemoval` for additions, `QueueRemoval` for removals not re-added in the same batch, then `MarkLicenseAsChanged(pCUser, 0, true)` + `ProcessPendingLicenseUpdates(pCUser)`. If the latter returns `false`, a single retry is armed (`g_retryPending`, +2 s, baseline = `LicenseCallbackCount()`).
4. Steam emits `AppLicensesChanged_t` → `SendCallbackToPipe` sets `m_bReloadAll = true` → the SteamUI reloads the library.
5. If the callback didn't arrive after ~2 s and a `CheckAppOwnership` call runs, `MaybeRetryLicenseChange` performs one extra mark/process (no loop).
6. `NotifyLicenseChanged` also queues `QueueTouch` for library-root apps (`<appid>.lua` whose own id is in the file's depots). On the UI thread, `CSteamUIAppControllerRunFrame` swaps the queue and calls `MarkAppChange(AppInfoOrConfig)` → overview rebuilt → the game appears in the library / BPM.
7. `BuildDepotDependency` runs for the app: if appinfo is already in the live PICS cache, depot rows have gids, overrides are applied, the config is stored and the native install works. If not, the guard fails the call and `QueueReeval` schedules up to 45 re-evaluations every 2 s; each `MarkAppChange` retries the build until it succeeds (`ResetReeval`) or the cap is reached.

### Hot-remove sequence

1. LuaTools deletes `<appid>.lua` (or the user edits it away). Watcher → `UnloadFile` → refcounts drop → pending removal. `NotifyLicenseChanged` removes ids from package 0, marks licenses changed, and calls `QueueRemoval(id)` (which also drops any pending restore/touch for that id).
2. `RunFrame` (UI thread): if the app is owned again (`LuaConfig::IsOwned`) skip; otherwise save current `OwnershipFlags` (if not None) into `g_clearedOwnership`, set `OwnershipFlags = None`, and if the app is in the uninstalled state (bit test) add it to `g_removedAppIds`; then `MarkAppChange`.
3. The app disappears from the library; `BuildCompleteAppOverviewChange` re-asserts `g_removedAppIds` in full snapshots.

### Hot re-add after removal

1. Watcher adds the lua again → `NotifyLicenseChanged` → `CancelRemoval(id)`: erase pending removal, erase from `g_removedAppIds`, and **only if `g_clearedOwnership` contains the id**, push it to `g_pendingRestores`. Then `QueueTouch(id)` (which also resets the self-heal counter).
2. On `RunFrame`: removals first, then restores: skip ids whose lua is gone (dropping saved flags); if `GetAppByID(appId, false)` returns null keep the saved flags and requeue; otherwise take the saved flags, erase the entry, and restore with `pApp->OwnershipFlags |= saved` (preserving new flags Steam may have set meanwhile), then process touches → `MarkAppChange` rebuilds the owned overview.
3. Without the restore, a removed-then-readded app stayed "licensed but invisible"; this patch fixes that path.

### Effective settings

- `opensteamtool.toml`: `[stats] enable_api = true`, `[lua] paths = ["config/stplug-in"]`, `[update] enabled = false`.
- The built-in updater is compiled out; if upstream releases newer versions, the DLL is not replaced.

---

## 9. Frontend: `luatools-bpm.js` (GamepadUI)

Injected into the GamepadUI main window. Main pieces:

- **State**: `appid`, `added` (`true`/`false`/`null` = unknown), `overview`, `gameName`, `fixes[]`, `fixInstalled`, `fixFlow`, `fixBusy`, `revertFlow`, `addFlow`, `rowSig`, `rowNodes`, `lastTree`, ….
- **Localization**: `T(key)` / `Tfmt(key, vars)` (safe replacement function, handles `$` in values) with pt-BR/en tables. Language chosen by `navigator.language` (`pt`).
- **`rpc(method, args, timeoutMs)`**: wraps `window.Millennium.callServerMethod` with its own timeout (15 s default; polls 5 s; apply/revert 15 s; open-app 10 s). Rejects with `timeout: <method>` if the backend dies. `parse(res)` is always wrapped in `try/catch` by callers.
- **Navigation nodes**: `fiberOf`/`navNodeOf`/`overviewOf` walk React fibers; `findPlayTarget` finds the primary action button (`autoFocus` node with `overview.appid`, fallback words in many languages); `getPlayParent` gives the column that hosts the primary button. `mountRow()` builds the vertical row inside `target.parent.m_element` and registers a column node (`layout: 1`) plus one focusable child node per button (`layout: 0`), all with `OnMount(element)`. Buttons are clones of the native button (`makeRowButton` strips SVGs/extra children, sets `data-ltbpm-kind`, label). `bindActivation` fires on `vgp_onok`, click, Enter/Space with a 300 ms guard.
- **Row state**: `rowSigForCurrent()` = added state (`?`/1/0) + per-fix `id` + applied flag + running flag. The row is **not** mounted while `added === null`; `tick()` on appid change sets `added = null`, `gameName = ""`, clears fixes, calls `checkAdded` (HasLuaToolsForApp with its own 8 s timeout + retry) and `loadFixes`. `setAdded`, `applyFixesPayload`, `completeAddFlow`, `onRemoveClick` remount only when the signature changes or the row is gone. `mountRow` remembers the focused button's `data-ltbpm-kind` and restores focus to the same button after remount.
- **Modals** (`openModal`/`closeModal`/`openAlert`): overlay appended to the GamepadUI root element (`lastTree.m_Root.m_element` or `lastRootEl`) so raw `vgp_*` events bubble through the nav handler; buttons are `div[role=button]` with nav nodes in a row; `guardUntil = now + 350` prevents the opening keypress from activating a button; initial focus is synchronous plus a 400 ms refresh; `onCancel` runs on B/cancel; `closeModal` marks `closed = true`; `clearFocusMarks` only touches the row.
- **Fix list** (`loadFixes`/`applyFixesPayload`): `applyFixesPayload` accepts only `p.success === true && Array.isArray(p.fixes)` and keeps the cached list otherwise; `loadFixes` sets `fixLoadedAt` and on failure/timeout retries in ~3 s.
- **Fix flows**:
  - `onFixClick`: busy-guarded; if a flow for this appid is active, reopen its progress modal; otherwise fresh `GetGameFixes` (8 s) → picker (`openFixPicker`) or details (`openFixDetails`) or error.
  - `openFixDetails`: shows title/tags, plain-text description (`fixPlainText` strips markdown/HTML), `fixPartsText` (manifest+fix / manifest / fix / none), applied hint or "install the game" / "unavailable"; buttons Apply (primary, default) + Cancel, or Revert (danger) + Cancel for revertible applied fixes, or OK.
  - `ensureFixFlow(f, status)`: reuses only a flow with same appid + fixId; creates a flow with `starting: false/true`, `errors: 0`, starts the 700 ms interval.
  - `startFixApply(f)`: if another appid's flow exists, retires it (job keeps running server-side); creates a flow with `starting: true`, opens the progress modal (**Hide** default, **Cancel** danger), starts polling (no-op while starting), sends `ApplyGameFix` with `title: fixDisplayTitle(f)`. On success sets `starting = false`; if the user pressed Cancel while starting (`cancelRequested`) runs the real cancel now; otherwise updates and polls. On failure closes modal + alert (only if the same appid).
  - `pollFixFlow`: skips while `starting`/`busy`/`done`; 5 s RPC timeout; invalid payload or rejection increments `flow.errors` → after 12 calls `abortFixFlow` (close modal, alert, reload fixes). `found:false` with `last.status === "done"` finishes as done; otherwise aborts. Terminal statuses (`done/error/cancelled`) → `finishFixFlow` (reload list, alert with description or error; only on the matching appid).
  - `cancelFixFlow(flow)`: while starting, sets `cancelRequested` and hides the modal; otherwise marks done, stops polling, sends `CancelGameFix` (8 s), then `GetGameFixStatus`: `done` → "applied" alert, `error` → real error, RPC success → "cancelled", else failure alert; reloads fixes. No `setTimeout` hacks.
  - `startFixRevert(f)`: one revert at a time (`state.revertFlow`); waiting modal with "Hide"; result alerts only on the originating appid; reloads fixes.
- **Add flow** (`onAddClick`, `pollAddStatus`, `handleAddStatus`, `pickAddSource`, `pickAddSource` → `PickLuaToolsAddSource` 10 s, `StartLuaToolsAdd` 10 s, status poll 5 s every 700 ms): safe parse on every response; `addPollError` counts errors (12 → fail); `handleAddStatus` checks `st.error/installFailed`, `stateAvailable === false` (3 polls → `addLost`), `st.installed || st.installStatus` → `completeAddFlow`, downloading row, sources loaded → FastFetch progress or picker (only re-opened when the source key changes), checking. `completeAddFlow` sets `added = true`, mounts the row, opens the success modal with **Open game page** (primary, default; `openSteamAppPage` 10 s, validates `success`, failure alert `openPageFail`) and **Later**.
- **Remove** (`onRemoveClick`): confirm modal (Cancelar default, Remover danger), `DeleteLuaToolsForApp`, sets `added = false`, re-mounts the row, single OK alert "Game removed via LuaTools." (no restart prompt).
- **Restart Steam** (`onRestartClick`/`restartSteamBigPicture`): confirm modal, RPC `RestartSteamBigPicture` with the appid.
- **`tick()`**: runs on a 450 ms throttle from a MutationObserver + 1 s interval; detects the page's overview via `findPlayTarget`, handles navigation, remounts the row if React replaced the play block, refreshes presence every 15 s and fixes every 15 s (not while an add or a same-appid fix flow is running), keeps modal focus trapped.
- **`destroy()`**: clears timers/observer, cancels add flow, marks/stops fix flow, clears revert flow, closes modal, cleans row/style, resets `__LuaToolsBpmReady`. Safe to call twice; it only ever removes our own elements (`#ltbpm-row`), never the Steam bar the buttons sit in.

---

## 10. Frontend: `luatools.js` (store)

File derived from `madoiscool/ltsteamplugin` with BetterLuaTools additions.

- **Injection**: runs on all `store.steampowered.com` pages; adds header/menu icon, store-page "Add via LuaTools" button (toggle by `HasLuaToolsForApp` / `__LuaToolsGameAdded`), "games added since last restart" popup, alerts/confirms, settings.
- **`ltRpc(method, args, timeoutMs)`**: Promise wrapper around `callServerMethod` with timeout (15 s default).
- **Add popup** (`startLuaToolsAdd`): `runState` (`inProgress`, `appid`, `operation`, `pollTimer`); `showTestPopup()` builds the overlay; `StartLuaToolsAdd` (10 s) sets `started`; a 350 ms poll calls `GetLuaToolsAddStatus` (5 s). Safe JSON parse: invalid payload counts toward `pollErrors` (12 → `showPollFailure`); `stateAvailable === false` after 15 polls → visible failure; `!overlay` (popup removed externally) clears the timer, cancels the backend add if unfinished, resets `runState`. Success sets title "Game Added!", status `installStatus`, flips the close button to "Close", removes the store button, notifies BPM (`__ltBpmOnGameAdded`), re-renders sources non-clickable. Failure shows "Failed: {error}" and sets the button to "Close". `cleanup()` clears `pollTimer` and removes the overlay; `cancelOperation()` sends `CancelAddViaLuaTools` and resets `runState`.
- **"Open game page" button** (BPM only): created next to Close on success; click does `ltRpc("OpenSteamAppPage", {appid}, 10000)`; on `success` clicks Close, otherwise re-enables the button and shows `ShowLuaToolsAlert("LuaTools", lt("Could not open the game page.") + error)`. After appending it calls the overlay controller's `nav.select(openBtn)` synchronously (plus a 150 ms fallback) so it becomes the selected button even with throttled timers.
- **Overlay controller** (`__LuaToolsOverlayNav`, IIFE): listens to `vgp_*` capture events and a MutationObserver + 500 ms `syncInterval`. `topOverlay()` picks the visible overlay; `collectItems` collects visible enabled focusable controls (`ITEM_SEL`, without bare `.luatools-api-item`); `preferredIndex` prefers the closer for alerts/loaded apps and `.luatools-open-game-page-btn` when present, else 0; `selectItem` sets `active-focus gpfocus` and DOM focus, `clearSelected` removes them from `nav.selected` and strips stale `.active-focus` inside the overlay; `sync()` handles overlay change, item changes (resync index; if the selection was a `data-lt-close` button and a non-close action appeared, select the first action), and native focus escaping; `nav.select(el)` for external selection; `onVgp` consumes events while an overlay is open: button 1 (A/onok) → activate selected (`.click()`), 2/3 (B/X) → close top, 9/10/11/12 (D-pad) → move, 5/6 → first/last; 180 ms de-dupe. `window.__LuaToolsVgpOverlayActive` is set while an overlay is tracked.
- **Legacy `GamepadNav`** (Gamepad API poller + `scanFocusableElements`): still active on desktop store pages. In Big Picture, while the vgp controller is active, `scanFocusableElements` and `pollGamepad` return early (so no double highlight and no double activation).
- **Overlay dismissal**: `showSettingsPopup` and `closeSettingsOverlay` dismiss `.luatools-overlay` by clicking `.luatools-hide-btn` (runs `cleanup()` + `cancelOperation()` when in flight) instead of removing the DOM node.
- **i18n**: `LT_LOCALES` table; `Open game page` / `Could not open the game page.` added for pt-BR, es, fr, de, it, ru, ja, ko, zh-CN, zh-TW, pl, tr (fallback English).

---

## 11. Security

- **Loopback only**: Kestrel-like `HttpListener` on `http://127.0.0.1:6767/`; no remote binding.
- **Method as part of the route**: `MatchGet(method, path, pattern)` / `MatchPost(...)` → `MatchRoute("GET"|"POST", ...)`. `OPTIONS` returns 204. This closes `<img src="http://127.0.0.1:6767/remove/730">` style attacks (GET on a POST route → 404).
- **CSRF gate** (`IsTrustedCaller`, before routing): rejects when `Sec-Fetch-Site` is present and not `none`/`same-origin`/`same-site`; when `Origin` is present it must be loopback or `steamloopback.host` / `*.steampowered.com` / `steamcommunity.com`. Requests without those headers (CEF bridge HTTP calls, curl, PowerShell) are allowed. Rejections are `403 {"success":false,"error":"Forbidden"}`.
- **CORS**: `Access-Control-Allow-Origin` is not sent anymore (only allowed methods/headers remain); the bridge talks from C# so no browser CORS is needed.
- **Error hygiene**: invalid appid → 400, unexpected handler exception → generic 500; `FormatException`/`OverflowException` handled separately.
- **Input hardening**: fix zip entries: `.luatools-fix/` entries rejected, resolved path must stay inside the install dir (`ResolveInside`), 8 GB/entry and 32 GB total limits; revert record paths validated the same way; revert hashes checked before restoring/deleting.
- **Secrets**: PICS access tokens are not logged (`tok=set`); `PicsDiag` is compiled out; no tokens in the repository.

---

## 12. Local data and files

| Path | Content |
| --- | --- |
| `%LOCALAPPDATA%\LuaTools\current\LuaTools.{exe,dll}` | Installed LuaTools app; `LuaTools.dll` replaced by this fork's build. |
| `%APPDATA%\LuaToolsGui\bpm-mod\luatools.js`, `luatools-bpm.js` | Mod frontends (preferred over the plugin folder). |
| `%APPDATA%\LuaToolsGui\luavault\<appid>\` | Captured luas (`index.json` with variants: kind `default`/`build`, buildId, manifest ids, timestamps). |
| `%APPDATA%\LuaToolsGui\fixcache\<appid>\<fix-key>\<slot>.<ext>` | Cached fix downloads. |
| `%APPDATA%\LuaToolsGui\fixstate\<appid>\<fix-key>.json` | Manifest-slot applied markers. |
| `%APPDATA%\LuaToolsGui\plugin-backend.log` | HTTP backend log (`PluginLog`). |
| `<Steam>\config\stplug-in\<appid>.lua` | Added game luas (read by BetterSteamTools). |
| `<Steam>\opensteamtool.toml` | BetterSteamTools config (`[lua] paths`, `[stats]`, `[update]`). |
| `<Steam>\opensteamtool\*.log` | Only present in `-Logging` BST builds. |
| `<installDir>\.luatools-fix\<fix-key>.json` + `<fix-key>\*.bak` | Fix revert record and backups. |
| `%APPDATA%\LuaToolsGui\betterluatools-backup\steam-bst-original` | Velopack bootstrap backups: original `OpenSteamTool.dll` / `dwmapi.dll` / `opensteamtool.toml`, plus `.absent` / `.preexisting-mod` / `.created` markers used by `restore-steam.ps1`. `steam-dir.txt` names the Steam folder they came from; the backup of another folder is set aside as `steam-bst-original-<date>`. |
| `%APPDATA%\LuaToolsGui\settings.json` → `RyuuAuthKeyProtected` | Ryuu key, DPAPI for the current Windows user. A plain `RyuuAuthKey` is converted at start (also in `.bak`). |
| `%APPDATA%\LuaToolsGui\betterluatools.log`, `betterluatools-state.json` | Startup bootstrap log (also `[patch-steam]` / `[restore-steam]` lines) and the 12 h declined-UAC timestamp. |
| `%LOCALAPPDATA%\BetterLuaTools` | Velopack install root (`current\` app + `btl\` payload, `Update.exe`, `sq.version`, `packages\`). Updates replace `current\` completely. |
| `%LOCALAPPDATA%\BetterLuaTools-uninstall\restore-steam.ps1` | Detached uninstall helper staged by the uninstall hook (outlives the install folder removal). |

### Next to the original LuaTools

- **Start with Steam**: the plugin's loader (`<Steam>\winmm.dll`, closed source) always runs `%LOCALAPPDATA%\LuaTools\current\LuaTools.exe --minimized --tray-locked`. Our `OpenSteamTool.dll` (`dllmain.cpp`, `StartBetterLuaTools`) does the same for `%LOCALAPPDATA%\BetterLuaTools\current\LuaTools.exe`, only in the main `steam.exe`.
- **Both start**: `StopOtherLuaToolsInstances` closes the original, and `Program.TakeSingleInstance` looks again if the mutex is taken, since the loader may start it in between.
- **Links**: the original registers `luatools://` at every start, even when it exits at once because we are running. It then sets one of the shared events, and we register again. A link it was started for comes through its `protocol_url.tmp` (`ProtocolService.TakeFromOriginal`).
- **Shared files**: `settings.json` and `cache.json` keep fields we do not know (`[JsonExtensionData]`).

### Packaging bootstrap (Velopack)

- The release is built with Velopack 1.2.0 (`scripts/New-VelopackRelease.ps1` + `packaging/`). `Setup.exe` installs per-user to `%LOCALAPPDATA%\BetterLuaTools`, creates Desktop + Start Menu shortcuts, registers the HKCU Apps & Features entry and runs the app; `Portable.zip` uses the `.portable` marker and the root `BetterLuaTools.exe` stub.
- The package includes a `btl\` folder (frontends, patched BST DLLs, `patch-steam.ps1`, `restore-steam.ps1`, license texts). `BetterLuaToolsBootstrap.RunOnStartup()` (called from `Program.Main` after `VelopackApp.Run()`, before the single-instance mutex) deploys `bpm-mod`, stops other LuaTools installs from a different path, and runs `patch-steam.ps1` elevated via UAC when the Steam hash check (both DLLs + `[update] enabled = false` in the TOML) fails. `patch-steam.ps1` backs up originals/records absent files, preserves the Steam launch mode, relaunches via `explorer.exe` so Steam stays non-elevated, defers while a game runs (exit 3), and refuses a missing/unsafe backup. `EnsureSteamPatch` remembers a declined UAC for 12 h and skips re-prompting while the hashes match.
- Uninstall uses Velopack's `OnBeforeUninstallFastCallback` (`--veloapp-uninstall`): removes `bpm-mod` files, copies `restore-steam.ps1` to `%LOCALAPPDATA%\BetterLuaTools-uninstall` and starts it elevated/detached (`Verb=runas`, or directly when already elevated). The helper restores/removes Steam files from the backup/markers, waits for a running game (up to 4 h; stops if the app was installed again meanwhile), stops/relaunches Steam in the same mode, and removes the backup directory. In the TOML only `[update] enabled` is undone.
- `UpdateService` uses `AppConfig.GithubReleasesRepos = ["https://github.com/brafLake/BetterLuaTools"]` (Velopack feed assets). Because the app is now its own Velopack package (`packId BetterLuaTools`), `RunUpdateFlowAsync` runs the app update from the fork feed first (automatic on `--tray-locked` Steam-open launches and manual via `/check-updates`; Velopack applies and restarts into the new version, then the plugin check runs). Official LuaTools updates only touch `%LOCALAPPDATA%\LuaTools`, never the BetterLuaTools package. `SettingsService.AppSettings` keeps unknown future fields via `[JsonExtensionData]`.
- `AppUpdateWatcher` covers the app that is left open: first check 10-30 min after start, then every 2 h. It restarts (`--minimized --background-update`) only with the window hidden, `DownloadQueue.HasWork` false and Steam's `RunningAppID` 0. A `--background-update` start never closes Steam nor shows UAC: `BetterLuaToolsBootstrap.SteamPatchPending` stays true until the balloon is clicked or Steam opens (`RunUpdateFlowAsync`).
- That flow restarts only when the watcher would (`LookAround`), otherwise it hands over (`Hurry`). Restarts go through `UpdateService.PrepareRestart` (Velopack waits for the process) and a normal shutdown, so `OnExit` stops the queue. `--tried-update <version>` tells the next process which version was tried: still the old one = no further restarts by itself. A plugin update that needs the loader DLL replaced sets `DllUpdatePending` while Steam is open and offers it in a balloon.
- `UnlockerService` recognizes the patched BetterSteamTools (`v1.1.1-btl`, hash against the bundled `btl\bst` payload or version marker): `GetStateAsync(Bst)` reports `UpToDate` (the upstream manifest is never offered as an update), `InstallAsync(Bst)` is a safe no-op that only persists the mode, and `DetectActiveModeAsync` accepts our patched DLLs as BST.
- Maintainer sync: `scripts/Sync-Upstream.ps1` (fetch upstream tags, backup branch, `git rebase <tag>`, run C# tests + JS syntax; never pushes); release steps and the runtime guarantees that keep modifications prevailing are documented in [BUILD.md](BUILD.md) §7.
- Tests: 384 C# tests (no coverage for the PowerShell helpers beyond parser checks), JS `node --check`, PowerShell parser checks; live verification notes in [AUDIT.md](AUDIT.md) / [CHANGELOG.md](../CHANGELOG.md).

---

## 13. Tests

- `LuaTools-src/tests/LuaToolsGui.Tests` (run with `dotnet test tests\LuaToolsGui.Tests\LuaToolsGui.Tests.csproj`): 469 tests covering vault, hashes, rate limiting, `BigPictureNavigation`, the download queue on a real dispatcher, etc. `BpmScriptBuildTests` needs `node`.
- `tests/frontend/bpm-pages.html` and `store-pages.html` run the two scripts against imitation Steam pages: open them in a Chromium browser (`msedge -headless -allow-file-access-from-files -virtual-time-budget=90000 -dump-dom file:///...`), `store-pages.html#big` for the Tab test. Every line must start with `ok` and the last one is `END`.
- `node --check frontend/luatools.js frontend/luatools-bpm.js` for syntax.
- PowerShell parser checks for `packaging/patch-steam.ps1`, `packaging/restore-steam.ps1`, `scripts/New-VelopackRelease.ps1`.
- Live verification notes are summarized in [AUDIT.md](AUDIT.md) and [CHANGELOG.md](../CHANGELOG.md).