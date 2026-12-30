# Audit: findings and fixes

Before the first public release, BetterLuaTools went through a full code audit split into four areas: frontend JavaScript (BPM and store), C# backend, BetterSteamTools C++ patch, and PowerShell scripts/UX. This document lists the confirmed findings and how each was addressed. Findings marked *(pre-existing)* were already present in the upstream code and were fixed here because the hot-add workflow exercises them routinely.

---

## 1. Security / backend HTTP (`HttpServerService.cs`)

| # | Finding | Fix |
| --- | --- | --- |
| C1 | `MatchPost` was an alias of `MatchGet`; every `{appid}` route accepted any HTTP method, so a random web page could fire `<img src="http://127.0.0.1:6767/remove/730">` / `/add/730` / `/fixes/.../apply`. CORS `*` allowed reading responses. No CSRF check. | Route matching now includes the HTTP method (`MatchRoute("GET"|"POST", ...)`); `IsTrustedCaller` rejects `Sec-Fetch-Site: cross-site` and foreign `Origin` (403); `Access-Control-Allow-Origin` removed; `OPTIONS` still answers 204. |
| B1 | `long.Parse(id)` → 500 with `ex.Message` leak; handler exceptions leaked internal messages. | `FormatException`/`OverflowException` → `400 invalid appid`; generic `500 Internal error`; details logged. |

## 2. Fixes pipeline (`HttpServerService.cs`, `ManifestJobFactory.cs`, `DownloadQueue.cs`, `FixesViewModel.cs`)

| # | Finding | Fix |
| --- | --- | --- |
| A1 | Apply enqueued manifest and fix as two independent jobs in a queue with no download cap ("queue order is apply order" was false): the fix could install before the manifest lua, or alone if the manifest was cancelled. | Chained apply: only the manifest is enqueued; on its `Completed` status the fix job is enqueued (unless cancelled/replaced). Status reports `running` during the hand-off, `error` on chain failure, `cancelled` if the manifest completed while the tracker was cancelled. |
| A2 | `hasFix` fixes were offered for a non-installed game when `hasManifest` was also true (manifest applied, fix fails pre-check → partial state). | `canApply` requires `installDir` when `HasFix`; `/apply` refuses `HasFix && installDir == null`; `/remove`/`/cancel` cancel in-flight add. |
| M1 | Revert was not serialized with apply and dropped the tracker even with an active job. | `DownloadQueue.RunInstallExclusiveAsync` (same `_installGate`); revert refused while the tracker is active; tracker removed only when inactive. Desktop `FixesViewModel` uses the same gate. |
| M3 | `ApplyDenuvoFix` wrote the record/index even with 0 files applied (game running/locked files → fake "applied"). | When `applied.Count == 0`: delete provisional record + backup folder, no index, return failure (`Cancelled` if interrupted, no toast). Partial applies still settle/revert as before. |
| M4 | Manifest-only fixes never became `applied` (records were only written by the fix slot). | `fixstate` marker (`%APPDATA%\LuaToolsGui\fixstate\<appid>\<key>.json`) written by `InstallDenuvoManifest`; `IsFixApplied` checks record (fix slot) or marker (manifest-only); `canRevert` only for fixes with files; revert deletes the marker. |
| M5 | Fixes API failures became "no fixes available"; empty lists cached 120 s; no request timeout (could hold a BPM request 5 min). | `GetDenuvoFixesCachedAsync` returns `(Ok, Data, Error)` with a 12 s token; API failure → `{success:false,error}`; TTL 120 s/15 s and pruning >200 entries; frontend keeps cache on invalid payloads and retries in ~3 s. |
| M6 | `InstallDenuvoManifest` trusted the file extension (`.lua` zip corrupted the lua; bare lua named `.zip` failed). | `IsZip(file.FilePath)` byte sniff. |
| M11 | `DedupeKey` and fixcache path lacked the appid (two games sharing a `fixId` shared job/cache). | `denuvo:{appid}:{fixId}:{slot}`; `fixcache\<appid>\<SafeFixKey(fixId)>\<slot><ext>`. |
| M14 | Cancel during `Installing` didn't stop: files applied after "cancelled". | `ct.ThrowIfCancellationRequested` before the gate and before install; `ApplyDenuvoFix` checks the token between entries, settles the record for partial work, and the queue reports `Cancelled` when the token is cancelled and the result failed. |
| B6 | Fix zip accepted entries under `.luatools-fix/` (can plant/forge revert records); no size limits. | Entries under `.luatools-fix/` skipped+counted; 8 GB per entry / 32 GB total planned caps. |
| B7 | `HandleCancelFix` held `tr.Gate` across `queue.Cancel` (Dispatcher.Invoke). | Cancel flag + item snapshot under lock; `queue.Cancel` called outside the lock. |
| B11 | Concurrent `/apply` both created trackers (second overwrote first). | Check+insert atomic under `_bpmFixJobsGate`. |
| M13 | Vault fallback installed `Build` variants (old pinned build) and skipped post-install bookkeeping. | Add fallback uses only the `Default` variant and calls `LuaInstaller.NotifyExternalLuaInstalled` (LoadedAppIds, shard invalidation, `Installed` event). |
| — | Vault fallback still installed after a cancel from the desktop Downloads page (`Completion == null`). | Queue-side `Cancelled` status is checked before any fallback and surfaced as an add error. |

## 3. Download queue / items (`DownloadQueue.cs`, `DownloadItem.cs`)

| # | Finding | Fix |
| --- | --- | --- |
| A6 | `HttpClient` timeout surfaced as `OperationCanceledException` and was treated as "cancelled by user", skipping luavault/fixcache fallbacks. | `catch (OperationCanceledException) when (ct.IsCancellationRequested)`; other OCEs fall into the failure path (`tempo esgotado`) and trigger fallbacks; fallback catches in `ManifestJobFactory` rethrow only when the caller token is cancelled. |
| M2 | `DownloadItem` properties read from HTTP threads while written on the WPF dispatcher (torn `TotalBytes`, `LegacyBytes` could throw 500, percent > 100). | Immutable `DownloadSnapshot` record published on every property change (`volatile` reference); HTTP handlers/status use `item.Snapshot`. |
| — | `AuthException` (guest/expired session) became a generic "download failed". | Included in the user-message exception list. |

## 4. Add pipeline and state (`PluginAddService.cs`, `HttpServerService.cs`, `CacheService.cs`, `LuaInstaller.cs`, `LuaToolsApiClient.cs`, `SteamAppInfoShardCache.cs`, `SteamService.cs`)

| # | Finding | Fix |
| --- | --- | --- |
| M7 | `PluginAddService` shared state unsynchronized; `Pick`/`Pick` could start two downloads; `Start`/`Start` ran two checks; Hubcap calls had a 5-minute timeout. | `_stateGate` lock around Start/Cancel/Pick, atomic `Busy` claim, DownloadAsync `busyClaimed`, `WithTimeoutAsync` for Hubcap status/stats (10 s/8 s). |
| M9 | `/add-status.installed` came from disk → re-add declared success before download started; missing state left the popup waiting forever. | `installed` = completed this add (`!Busy && !InstallFailed && InstallStatus != null`); added `busy`, `luaOnDisk`, `stateAvailable`. |
| B3 | `/remove` didn't cancel an in-flight add (download finished later and reinstalled the lua). | `/remove` calls `PluginAddService.Cancel` and cancels the active `manifest:{appid}` item. |
| M10 | Shard invalidation could fail silently while Steam held the file, was not retried on restart without an appid, had a false-negative strict scan start at offset 5 and a possible out-of-range check; dead `loose` variable. | `SteamAppInfoShardCache` remembers pending appids (`AddPending` always, cleared only on clean pass), `InvalidatePending` runs on every `RestartSteamBigPicture` after `StopSteam`; scan starts at 0 with safe prefix check; guard `uint.MaxValue`; dead code removed. |
| M12 | `CheckSourcesAsync` returned `[]` on any non-2xx (429/500 looked like "no sources"). | Non-2xx throws `HttpRequestException` (retried once by the add flow, then surfaced). |
| B9 | `LoadedAppIds` list exposed live; read-modify-write race. | `CacheService` `_loadedGate` lock, `GetLoadedAppIds` returns a copy, `AddLoadedAppId` atomic. |
| M2 | `Sensitive data in logs`: PICS access tokens were logged (see §5). | Covered in the BST section. |

## 5. BetterSteamTools C++ patch (`bst/btl-hotadd.patch`)

| # | Finding | Fix |
| --- | --- | --- |
| C1 *(pre-existing)* | `LuaConfig` global maps/sets/vectors mutated by watchers while read from steamclient/UI/network threads; `GetManifestOverrides()` returned a live reference. | `g_cfgMutex` (recursive) guards all state; `g_luaMutex` serializes `lua_State`; `GetManifestOverrides()` returns a snapshot; `GetEticketUrl()` by value; `GetStatSteamId` network call outside the lock; lua callbacks lock recursively. |
| C2 *(pre-existing)* | Package 0 `AppIdVec` + `g_pInjectedPackageInfo` mutated concurrently (duplicate/corrupt vector). | `g_injectMutex` (recursive) for init and all `AppIdVec` mutations; atomic pointer; dedupe on init/additions; lock released before `MarkLicenseAsChangedAndProcessUpdates`. |
| A1 | `CancelRemoval` queued restores for every added id; order `removals → restores → touches` could resurrect a removed app. | `QueueRemoval` erases pending restore/touch; `CancelRemoval` only queues a restore when flags were actually cleared; restore drain skips ids no longer in `LuaConfig`; touch drain skips ids no longer in `LuaConfig`. |
| A2 | Restore erased `g_clearedOwnership` before confirming `pApp`; a null `CSteamApp` lost the flags forever. | Keep entry + requeue restore when `GetAppByID(..., false)` is null; erase only after applying. |
| A3 | `ProcessPendingLicenseUpdates == false` had no fallback; non-root/DLC adds and BPM relied solely on `AppLicensesChanged_t`. | One-shot re-mark after ~2 s (serviced by `CheckAppOwnership`, cancelled if `LicenseCallbackCount` changed) — no retry loop. |
| M1 | Log read `m_unCount`/`m_unAppsAdded` without checking the callback size (OOB in Debug/`-Logging`). | Guard `cubCallbackData >= sizeof(AppLicensesChanged_t)` before reading; short-callback log instead. |
| M2 | `PicsDiag` hardcoded app 1547000 dump + logged access tokens in clear text. | Compiled out unless both `OPENSTEAMTOOL_LOGGING_ENABLED` and `OPENSTEAMTOOL_PICS_DIAG` are defined; tokens logged only as `tok=set`. |
| M3 | Updater would replace the patched DLL once upstream releases > v1.1.1. | Build uses `-DOST_ENABLE_UPDATER=OFF` and version `v1.1.1-btl`; install writes `[update] enabled = false`. |
| M4 *(pre-existing)* | `AppStateFlags == k_EAppStateUninstalled` equality instead of bit test. | Bit test `(AppStateFlags & k_EAppStateUninstalled) != 0`. |
| M5 | `BuildCompleteAppOverviewChange` called steamui's `RepeatedFieldUint32_Add` under `g_removalMutex`. | Snapshot removed ids under the lock, call the helper outside it. |
| B1 | `GetLibraryRootAppIds` `uint64` overflow on very long numeric names. | Checked before multiply (`value > (UINT32_MAX - digit) / 10`). |
| B2 | Restore overwrote newer flags. | `OwnershipFlags |= saved`. |
| B3 | `g_reevalAttempts[appId]` via `operator[]` left residual entries. | `find()`; erase capped-out counters. |
| B4 | Early return skipped `QueueRemoval` when nothing changed; grow failure lost additions. | Queue removals before early return; `RequeuePendingAdditions` on grow failure. |
| B5 | `CancelRemoval` O(N²) in `g_pendingRestores`. | Fixed by the A1 change (only ids with cleared flags are queued). |
| B7 *(pre-existing)* | `pOwn` dereferenced without null check in `CheckAppOwnership`. | Guarded. |
| B8 *(pre-existing)* | `BuildDepotDependency` guard ran before `setManifestid` overrides (lua-only gid blocked forever). | Guard/self-heal evaluated after overrides. |

## 6. CEF bridge (`CefInjectorService.cs`)

| # | Finding | Fix |
| --- | --- | --- |
| A4 | The single injection loop awaited every RPC serially: one slow call (fixes API, restart Steam, install dialog) froze all tabs' polls, re-injection and pending navigation. | Pending requests are claimed in one quick evaluate and executed/delivered in background tasks; per-call 20 s timeout; CDP exchanges serialized through `_cdpGate`. |
| A5 | At-least-once delivery: a failed JS delivery left the item in `_pending`, replaying non-idempotent POSTs on the next tick. | Atomic claim deletes keys in the same evaluate (object identity preserved for `ltCall`); results delivered via `__ltDeliver`; no replay. |
| M8 | Polyfill had no timeout: a dead app/bridge left Promises pending forever, freezing `flow.busy`. | Polyfill timeout 25 s + client-side `rpc()`/`ltRpc()` timeouts. |
| B8 | `_sockets` Dictionary mutated on shutdown vs loop; UTF-8 decoded per WS frame (corrupting split multi-byte chars). | `ConcurrentDictionary` + disposal-safe; raw bytes accumulated per message and decoded once. |

## 7. Frontend — BPM (`frontend/luatools-bpm.js`)

| # | Finding | Fix |
| --- | --- | --- |
| C1 | `rpc()` without timeout froze add/fix flows when the backend died. | `rpc(method, args, timeoutMs)` rejects after the timeout; polls use 5 s, actions 10–15 s. |
| A1 | A fix flow of another appid was reused on the new page (wrong progress modal, cancel killed the old job). | Flows are per appid+fix; another appid's flow is retired; `tick` refreshes fixes when the flow belongs to another appid. |
| A2 | `applyFixesPayload` wiped the cached fixes on an invalid/failed response; `fixLoadedAt` marked before the response. | Invalid payloads keep the cache; failures retry in ~3 s. |
| A3 | Cancel always claimed "Fix cancelled" even if the job finished/failed or the RPC failed. | Cancel queries `GetGameFixStatus` and reports done/error/cancelled/failure accordingly; no `setTimeout` reload. |
| M1 | `parse()` without try/catch in add poll/pick/start; errors counter reset before parse (infinite silent polling). | Safe parse everywhere; parse failures count as errors (12 → fail); add lost-state detection (`stateAvailable:false`). |
| M2 | Progress timer created only after `ApplyGameFix` resolved; progress modal's only/default button was Cancel (A cancelled). | Polling starts immediately (`starting` flag gates status reads); default button is **Hide**, **Cancel** is second/danger; Cancel during `starting` is deferred until Apply resolves. |
| M3 | `pollFixFlow` had no error counter (stuck on "Applying fix…" forever). | `flow.errors` → 12 → aborts with alert + reload. |
| M4/M5 | Store controller issues (see §8); BPM row remounted 2–3 times on page open and lost controller focus; `clearFocusMarks` cleared modal focus marks. | Row waits for presence (`added = null`), remounts only on signature change, preserves focus by `data-ltbpm-kind`; `clearFocusMarks` limited to the row. |
| M6 | Store popup state stuck if the overlay disappeared; settings popup removed `.luatools-overlay` directly. | Overlay-removal branch resets state/cancels backend add; settings closes via the popup's own close button. |
| M7 | Revert alerts could appear on another game; concurrent reverts. | `revertFlow` guard (one at a time) and alerts only on the originating appid. |
| B1 | "Open game page" failures showed the add-fail message or were silent. | `openPageFail` alert, response validated, popup stays open in store. |
| B2 | `makeRowButton` kept native label when it was not a `div`. | Children cleared before adding the label. |
| B3 | `fixPlainText` handled little markdown. | Links/images/headings/bold/italic/code/bullets/numbered lists/HTML stripped. |
| B4/B5 | Misleading `fixNone` text in details; `ApplyGameFix` sent empty title. | `fixUnavailable`/`fixPartsNone`; sends `fixDisplayTitle(f)`. |
| B6 | `Tfmt` string replacement expanded `$&` etc. | Function replacement. |
| B7 | `state.gameName` not cleared on page change. | Cleared on navigation/reset. |
| B8 | Untracked timers (`cancelFixFlow` 900 ms) and uncleaned state in `destroy`. | Removed timer; destroy marks stops flow, clears scheduled/timers/revertFlow. |
| E3/E4 | No busy guard in `onFixClick`; `closeModal` didn't mark `closed`. | `fixBusy` guard; `closeModal` sets `closed = true`. |

## 8. Frontend — store (`frontend/luatools.js`)

| # | Finding | Fix |
| --- | --- | --- |
| C1 | `callServerMethod` without timeout froze popup `busy`/`started`. | `ltRpc` with timeout (5–15 s) used across the add flow. |
| M4 | Overlay controller: non-clickable source rows entered navigation; index went stale when items changed; the new "Open game page" button wasn't the default selection; two highlighted buttons (legacy `.active-focus`). | `ITEM_SEL` drops `.luatools-api-item`; `sync()` resyncs index, moves focus from `data-lt-close` buttons to the first actionable item, `preferredIndex` prefers the open-game-page button; `nav.select(el)`; controller strips stale `.active-focus`; legacy `GamepadNav` scanner/poller disabled in BPM while the vgp controller is active (still active on desktop); `openBtn` selected synchronously on creation. |
| A2 | `JSON.parse` inside `.then` / parse errors escaped to a catch that only cleared `busy`; infinite polling. | Safe parse; `pollErrors` → visible failure after 12; `stateAvailable:false` → failure after 15 polls. |
| M6 | Settings popup / close overlay removed the add overlay directly, leaking `runState.inProgress` and an orphan backend add. | Dismiss via `.luatools-hide-btn` click (cleanup + cancel), fallback remove; `!overlay` poll branch resets state and cancels. |
| B9 | "Open game page" only translated in pt-BR. | Translations for 12 languages + English fallback. |
| B1 | Open-page click always closed the popup and logged errors silently. | Validates `success`; on failure re-enables and shows `ShowLuaToolsAlert`; closes only on success. |
| — | Clickable rows: className was set twice; non-clickable rows got `tabIndex 0`. | Class/tabIndex decided once (`Focusable`/0 only when clickable). |

## 9. Scripts and UX (pre-Velopack installer prototype, `bst/build-bst-release.ps1`, tests)

> The original `install.ps1`/`uninstall.ps1`/Inno Setup files were later replaced by the Velopack package and its `packaging/patch-steam.ps1` / `packaging/restore-steam.ps1` helpers; the findings and safeguards below were carried over into those helpers (pre-flight validation, line-based TOML editor, backups, absent-original markers, launch-mode preservation, generated-TOML marker, reparse-point checks, game-running deferral).

| # | Finding | Fix |
| --- | --- | --- |
| A1 | `install.ps1`: if TOML was read-only or Program Files needed admin, Steam was killed and not reopened; failure half-way left state broken. | Pre-flight validates read-only TOML, admin/write errors surface before stopping Steam; Steam is always relaunched in `finally` (with `-gamepadui`). |
| A2 | Steam/BST validation happened after LuaTools was installed/restarted; invalid `-SteamDir` accepted blindly. | Full pre-flight before any change; `-SteamDir` requires `steam.exe`; official DLLs/backup checks up front. |
| A3 | `uninstall.ps1` with invalid `-SteamDir` killed real Steam, failed copy, didn't reopen. | Same validation order; invalid `-SteamDir` aborts before touching Steam or LuaTools; relaunch in `finally`. |
| A4 | Uninstall `-Force` overwrote independent DLLs without snapshot; README claimed it preserved. | `.preuninstall-<hash>` snapshot before restoring (LuaTools and BST DLLs). |
| A5 | `Set-BstUpdateDisabled` regex edited comments/strings, duplicated sections on LF/CRLF quirks, ignored `[Update]`, etc. | Line-based editor (real key inside `[update]`, case-insensitive, header comments, missing key/section insertion, atomic write, CRLF/LF preserved). Tested with 6 edge cases. |
| A6 | `dist` shipped machine-specific `backup\` (uninstall would restore another machine's originals); `xinput1_4.dll` backup inside. | Release zip built without `backup\`; backups are created on the target machine. |
| M1 | Uninstall required LuaTools backup and exe to exist; otherwise nothing was removed. | Missing LuaTools backup/exe only warns and skips that part; frontends removal and Steam restore still run. |
| M2 | Backup of Steam missing with backups present → misleading "removed" message; missing dst skipped restore. | Restores from backup even when the dst file is missing; warnings per missing piece; accurate final messages. |
| M3/M4 | Game open not detected; relaunch mode hardcoded (`-gamepadui` only on install, plain on uninstall). | `RunningAppID` check (unless `-Force`); uninstall detects the original launch mode via `Win32_Process` and preserves `-gamepadui`. |
| M5 | TOML created from scratch was never removed and later got backed up as "original". | `opensteamtool.toml.created` marker; uninstall removes the generated TOML. |
| B1/B6/B7 | Final message mentioned BST even when skipped; `.old` cleanup only two exact names; backups could live behind reparse points. | Dynamic final message; cleans `*.old*`; reparse checks on `bpm-mod`, `backup`, `steam-bst-original`. |
| M8/M9/M10/B2/B3/B4 | `build-bst-release.ps1`: patch clone not pinned/documented; `Split(' ')` broke paths with spaces; ASCII `.bat` broke accented paths; fetch/clean exit codes ignored; `-KeepBuild` was a no-op; empty PATH fallback. | Script rewritten: git argument arrays + exit checks, vcvars environment captured via `chcp 65001` + `set` and cmake run directly (no `.bat`), VS-bundled CMake/Ninja, `-KeepBuild` controls cleanup, `-WorkDir`, `-Logging`. |
| U1/U2/U3/U5 | Store popup focus stayed on Close; open-page errors silent; BPM remove dialog still asked to restart; `OpenSteamAppPage` had no failure feedback. | Open-page button selected; failure alerts; hot-remove messages (no restart prompt); timeouts and `openPageFail`. |

## 11. Post-audit additions

- **Velopack packaging (official LuaTools v1.3.4 release style)** (`scripts/New-VelopackRelease.ps1`, `packaging/`, `Services/BetterLuaToolsBootstrap.cs`): the earlier Inno Setup prototype was replaced by a real Velopack 1.2.0 release (`--packId BetterLuaTools --packVersion 1.0.0 --packTitle BetterLuaTools --packAuthors brafLake --framework net8-x64-desktop --channel win --icon src\LuaToolsGui\icon.ico`): one-click per-user `BetterLuaTools-win-Setup.exe` (no wizard, `%LOCALAPPDATA%\BetterLuaTools`, Desktop + Start Menu shortcuts, HKCU Apps & Features, .NET desktop runtime bootstrap), `BetterLuaTools-win-Portable.zip` (portable option), `.nupkg`, `RELEASES`, `releases.win.json`.
  - The package ships our compiled app plus `btl\` payload (frontends, patched BST DLLs, `patch-steam.ps1`, `restore-steam.ps1`, licenses). On startup `BetterLuaToolsBootstrap` deploys `bpm-mod`, stops LuaTools from other install paths, and runs `patch-steam.ps1` elevated once (UAC) when Steam's `OpenSteamTool.dll`/`dwmapi.dll` hashes differ or `[update] enabled = false` is missing; originals are backed up under `%APPDATA%\LuaToolsGui\betterluatools-backup\steam-bst-original` (or `.absent` markers if not present), the Steam launch mode is preserved, a running game defers the patch (exit 3), and a declined UAC is remembered for 12 h. Manual update checks point at the fork's Velopack feed; background auto-update stays off.
  - The uninstall hook (`VelopackApp.OnBeforeUninstallFastCallback` / `--veloapp-uninstall`) removes `bpm-mod` and starts `restore-steam.ps1` from `%LOCALAPPDATA%\BetterLuaTools-uninstall` elevated/detached; the helper restores/removes the Steam files, relaunches Steam in the same mode and removes the backup. Verified live and with `--silent --installto` (layout, hooks, shortcuts, HKCU key).
- **Ryuu's Manifest optional provider**: auth_key setting (never logged), Discord connect link, provider mode (`fallback` default / `primary` / `off`), manifest download fallback/primary via `generator.ryuu.lol` API (`GET /api/download/{appid}?file_type=manifest` with `X-Auth-Key`; one-shot `/request?appid=` retry on 404). The bare `?file_type=lua` response was found to have commented `setManifestid` pins and no manifests (GTA Vice City DE installed only the 283 MB shared redistributable depot and failed with missing executable); the manifest ZIP (active-pin lua + `.manifest` files) now installs through `LuaInstaller.InstallZip` (verified: GTA VC DE installed both depots, 9.3 GB, game launched). Add picker shows Ryuu as `available` when configured, moves it first in `primary` mode, and the add status reports `via Ryuu's Manifest` when it served the download. Ryuu fixes (`/files/fixes.json` public list; `/fixes/<file>.zip` download with key; `ryuu:<filename>` ids in `/fixes/{appid}`; fixcache replay; same apply/revert pipeline) were verified live with `GTA VICE DE.zip`. Endpoints and auth model were verified from the public Ryuu API docs (`/api`), `/files/fixes.json` and the RyuuManifestToolV2 network strings. Ryuu's requirements (Discord login + membership of Ryuu's Discord server, 50 downloads/day free) and terms apply; lua.tools quota is not bypassed.

## 12. Checked and considered intentional / correct

- `ResolveInside` zip-slip containment (apply and revert), hash checks on revert, backup retention on partial revert.
- `DownloadQueue` serialized installs and no download cap (the cap was never the problem — independent fix/manifest jobs were).
- `BigPictureNavigation` locking/versioning/throttles (covered by tests).
- `Cancel` of a queued/paused item settling via `Finish`; completion ordering in `Finish`.
- Steam restart sleeps and shard invalidation after `StopSteam`.
- The LuaTools plugin folder is never modified; `bpm-mod` always wins.