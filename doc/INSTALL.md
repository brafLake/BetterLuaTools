# Installation, uninstall and troubleshooting

- [1. Requirements](#1-requirements)
- [2. Quick install (setup .exe)](#2-quick-install-setup-exe)
- [3. Install from source](#3-install-from-source)
- [4. What install.ps1 does](#4-what-installps1-does)
- [5. Flags](#5-flags)
- [6. Uninstall](#6-uninstall)
- [7. Backups and snapshots](#7-backups-and-snapshots)
- [8. Auto-update behaviour](#8-auto-update-behaviour)
- [9. Troubleshooting](#9-troubleshooting)
- [10. FAQ](#10-faq)

---

## 1. Requirements

| Requirement | Why |
| --- | --- |
| Windows 10/11 x64, PowerShell 5.1+ | Scripts and WPF app. |
| **LuaTools 1.3.4** installed (`%LOCALAPPDATA%\LuaTools\current\LuaTools.exe`) and opened once | The patched `LuaTools.dll` replaces the installed DLL; `install.ps1` checks `sq.version` (use `-Force` for another version at your own risk). |
| **Steam** with the **official BetterSteamTools installed** (`OpenSteamTool.dll`, `dwmapi.dll`, `steam.exe` in the Steam root) | The installer replaces those two DLLs and keeps the originals as backups. Use `-SkipSteamTools` to install only the LuaTools part. |
| **Administrator PowerShell** (when touching Steam in Program Files) | Writing to the Steam folder. |
| Steam not running a game (`RunningAppID` must be 0) | The installer restarts Steam; `-Force` overrides the check. |
| Building from source only: .NET 8 SDK; Git; VS 2022 Build Tools (MSVC x64 + Windows SDK, with the bundled CMake/Ninja) | See [BUILD.md](BUILD.md). |

The Steam folder is resolved from `HKCU\Software\Valve\Steam\SteamPath` / `HKLM\SOFTWARE\WOW6432Node\Valve\Steam\InstallPath` / the default `C:\Program Files (x86)\Steam`, or from `-SteamDir`. An explicit `-SteamDir` must contain `steam.exe` (validated before anything is changed).

**Bootstrap (`-Bootstrap`)**: if LuaTools 1.3.4 or the official BetterSteamTools DLLs are missing, the installer installs the unmodified official builds for you: LuaTools v1.3.4 `LuaTools-win-Portable.zip` and BetterSteamTools v1.1.1 `OpenSteamTool-v1.1.1-Release.zip`. The `BetterLuaTools-win-Setup.exe` bundles both zips under `{app}\prereq`, so its installation works offline; when `install.ps1 -Bootstrap` is run standalone (source checkout), it uses `prereq\` next to the script if present or downloads the same GitHub Releases. Only missing pieces are installed; the originals are backed up as usual.

---

## 2. Quick install (setup .exe)

1. Download **`BetterLuaTools-win-Setup.exe`** from the latest Release and double-click it (accept the UAC prompt).
2. The Setup.exe is a single self-contained installer (Inno Setup 6, same idea as the official `LuaTools-win-Setup.exe`):
   - extracts the payload (installer scripts, patched `LuaTools.dll`, patched BetterSteamTools DLLs, frontends, docs) into `Program Files\BetterLuaTools`;
   - bundles the unmodified official prerequisites in `{app}\prereq` (LuaTools 1.3.4 portable zip + BetterSteamTools v1.1.1 Release zip) for an offline bootstrap;
   - runs `install.ps1 -Bootstrap` elevated: installs official LuaTools 1.3.4 / official BetterSteamTools DLLs only if missing, backs up the originals, installs the patched `LuaTools.dll` + `bpm-mod`, replaces `OpenSteamTool.dll`/`dwmapi.dll` in Steam, writes `[update] enabled = false`, and relaunches LuaTools + Steam (Big Picture) **as the normal desktop user** (launched through `explorer.exe`, so they start at the desktop user's integrity level and do not inherit administrator rights; Steam is brought into Big Picture with `steam://open/bigpicture`);
   - registers **BetterLuaTools** in Windows *Apps & Features* (with an *Uninstall BetterLuaTools* Start Menu shortcut).
3. Requirements: Windows 10/11 x64, Steam, administrator rights (UAC), no game running on Steam.
4. **Uninstall**: Windows *Settings > Apps* → *BetterLuaTools* → Uninstall (or the Start Menu shortcut). The uninstaller first runs `uninstall.ps1` (restores the original LuaTools DLL, the Steam DLLs and `opensteamtool.toml`, removes a TOML created from scratch, relaunches LuaTools/Steam in the original launch mode) and then removes `Program Files\BetterLuaTools` (including `backup\` and `install.log`).
5. Advanced/manual use from a source checkout (PowerShell as Administrator):

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Bootstrap
powershell -ExecutionPolicy Bypass -File .\install.ps1 -SkipSteamTools
powershell -ExecutionPolicy Bypass -File .\install.ps1 -SteamDir "D:\Steam" -Force
powershell -ExecutionPolicy Bypass -File .\uninstall.ps1
```

If Steam is open, the installer shuts it down, replaces the DLLs and relaunches it straight into Big Picture (`steam.exe -gamepadui`). If Steam is closed, it loads the patched DLLs on its next start. Expected final output:

```
Mod instalado. No Big Picture, abra a pagina de um jogo: os botoes do LuaTools aparecem na propria UI da Steam.
Hot-add ativo: jogos adicionados pelo LuaTools entram na biblioteca e instalam sem reiniciar a Steam.
```

## 3. Install from source

```powershell
# from the repository root (fork of LuaTools with the mod)
dotnet build src\LuaToolsGui\LuaToolsGui.csproj -c Release -o build
powershell -ExecutionPolicy Bypass -File .\bst\build-bst-release.ps1
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

Full build details: [BUILD.md](BUILD.md).

---

## 4. What install.ps1 does

1. **Pre-flight (nothing is modified yet)**:
   - Checks that `build\LuaTools.dll`, `frontend\luatools.js`, `frontend\luatools-bpm.js`, the installed `LuaTools.dll` and `LuaTools.exe` exist.
   - Reads `sq.version`: a missing/unreadable/other version stops with exit code 2 unless `-Force`.
   - Validates the LuaTools backup logic: if a `backup\LuaTools.dll.original` exists it must not equal the mod DLL; if there is no backup and the installed DLL is already the mod DLL, it aborts (restore the official LuaTools first).
   - Refuses linked/junction `bpm-mod` or `backup` folders (reparse-point check).
   - BetterSteamTools (unless `-SkipSteamTools`): checks `build\bst\OpenSteamTool.dll` + `dwmapi.dll`, resolves the Steam folder, requires `steam.exe` and both official DLLs in the Steam root, validates existing backups/hashes (a backup equal to the mod DLL aborts; an installed DLL equal to the mod DLL without backup aborts), and rejects a read-only `opensteamtool.toml`.
2. **LuaTools part**:
   - Backs up the original DLL once (`backup\LuaTools.dll.original`). If the installed DLL differs from both the mod and the backup (e.g. a manual update), a copy `backup\LuaTools.dll.preinstall-<sha256>` is preserved.
   - Stops only the LuaTools process whose path is `%LOCALAPPDATA%\LuaTools\current\LuaTools.exe`, waits for exit, copies `LuaTools.dll`, `luatools.js` and `luatools-bpm.js` to `bpm-mod\`, and starts `LuaTools.exe --minimized`.
   - Checks `http://127.0.0.1:6767/has/0`.
3. **BetterSteamTools part** (unless `-SkipSteamTools`):
   - Creates `backup\steam-bst-original\`, backs up `OpenSteamTool.dll`/`dwmapi.dll` once, and preserves `.preinstall-<hash>` copies when the installed DLL differs from both mod and backup.
   - Backs up the real `opensteamtool.toml` once (unless it was generated by a previous install — tracked by the `opensteamtool.toml.created` marker).
   - If Steam is running: checks `RunningAppID` (aborts if a game is open, unless `-Force`), closes Steam gracefully (`steam.exe -shutdown`, waits up to 20 s, then kills leftovers `steam`/`steamwebhelper`), copies the patched DLLs, edits the TOML, removes leftovers `*.old*`, and **always relaunches Steam `-gamepadui` in a `finally` block** (even if a copy/edit failed).
   - TOML edit (`Set-BstUpdateDisabled`): a line-based editor that only changes the real `enabled` key inside the `[update]` section (case-insensitive header, header may carry a trailing comment); commented keys, other sections, array/string values are untouched; CRLF/LF preserved; inserts `enabled = false` under `[update]` if missing, or appends a `[update]` section if absent; writes atomically via a temp file + replace. If the file did not exist, a minimal one is created (`[stats]`, `[lua]`, `[update] enabled = false`) and the `created` marker is written.
4. **Final messages** reflect what actually happened (`-SkipSteamTools`, Steam not found, BetterSteamTools not installed, etc.).

---

## 5. Flags

### install.ps1

| Flag | Meaning |
| --- | --- |
| `-SkipSteamTools` | Only install the LuaTools part; do not touch Steam. |
| `-SteamDir <path>` | Steam folder to use (must contain `steam.exe`); otherwise auto-detected. |
| `-Force` | Accept a LuaTools version other than 1.3.4 and restart Steam even with a game open. Does not bypass backup/identity safety checks (it never backs up the mod DLL as "original"). |
| `-Bootstrap` | Before the pre-flight, install the unmodified official prerequisites when missing: LuaTools 1.3.4 portable zip and BetterSteamTools v1.1.1 release DLLs (bundled under `prereq\` in the Setup.exe; downloaded from their GitHub Releases only when running the script standalone without them). |

### uninstall.ps1

| Flag | Meaning |
| --- | --- |
| `-SkipSteamTools` | Only restore the LuaTools part; do not touch Steam. |
| `-SteamDir <path>` | Steam folder to use. |
| `-Force` | Restore over independently changed DLLs, preserving a `.preuninstall-<hash>` copy of the independent file first. |

---

## 6. Uninstall

```powershell
powershell -ExecutionPolicy Bypass -File .\uninstall.ps1
# (Setup.exe users: use Settings > Apps or the Start Menu uninstall shortcut)
```

1. **Pre-flight before touching anything**: the Steam folder is resolved/validated (invalid `-SteamDir` aborts before restoring LuaTools or closing Steam), the BetterSteamTools DLLs are hash-checked against backup and the mod build (unless `-Force`), a running game is detected via `RunningAppID` (unless `-Force`), and LuaTools DLL identity is checked (unless `-Force`).
2. **LuaTools part**: stops the LuaTools process (if `LuaTools.exe` exists), restores `backup\LuaTools.dll.original` (or snapshots the independent DLL with `-Force` first), removes `luatools.js`/`luatools-bpm.js` from `bpm-mod\` (removing the folder if it becomes empty), restarts `LuaTools.exe`. If the original backup is missing, it warns and leaves the installed DLL alone — the frontend removal and Steam part still run.
3. **Steam part**: records whether Steam was running and its launch mode (`Win32_Process` command line contains `-gamepadui`/`-bigpicture`/`-tenfoot`), closes Steam, restores each backed-up DLL (snapshot with `-Force` if different), restores the original `opensteamtool.toml` from backup **or deletes** a TOML generated from scratch (`opensteamtool.toml.created` marker), removes `*.old*` leftovers, and relaunches Steam in a `finally` block — with `-gamepadui` if it was in Big Picture, otherwise plain.
4. The official LuaTools plugin folder (`%APPDATA%\LuaToolsGui\plugin\`) is never touched.

---

## 7. Backups and snapshots

- `backup\LuaTools.dll.original` — first original LuaTools DLL seen by the installer (never overwritten).
- `backup\steam-bst-original\{OpenSteamTool.dll, dwmapi.dll, opensteamtool.toml}` — first originals.
- `*.preinstall-<sha256>` — independent/unknown file found at install time while a backup already existed (kept before overwriting).
- `*.preuninstall-<sha256>` — independent file preserved by `uninstall.ps1 -Force` before restoring the backup.
- `opensteamtool.toml.created` — marker that `opensteamtool.toml` was generated from scratch by the installer (so uninstall deletes it instead of restoring a generated file).
- Backups live in `<project>\backup` (in a source checkout) or in `Program Files\BetterLuaTools\backup` (installed by Setup.exe; removed together with the folder on uninstall). They are never included in the installer itself, so another machine creates its own backups from its own originals.

---

## 8. Auto-update behaviour

- **LuaTools app**: the patched DLL disables the app's silent auto-update. A manual update replaces the DLL with the official one → run `install.ps1 -Force` to reapply the mod (backups remain).
- **Official LuaTools plugin**: can update freely; the mod's files live in `bpm-mod\` and the injector prefers them over the plugin folder.
- **BetterSteamTools**: the build in `build\bst` has `-DOST_ENABLE_UPDATER=OFF` and version `v1.1.1-btl`, and `install.ps1` writes `[update] enabled = false`. An official BetterSteamTools update over it replaces the two DLLs → run `install.ps1` again to reapply (the installer accepts DLLs that are neither mod nor backup by saving a `.preinstall-<hash>` snapshot and using the original backup).
- **Steam updates**: BetterSteamTools needs matching `steam-monitor` patterns (auto-downloaded to `<Steam>\opensteamtool\pattern|ipc`); if a hook disappears, hot-add may need a new upstream patch/release.

---

## 8.1 Optional: Ryuu's Manifest (fallback / alternative provider, 50 downloads/day free)

LuaTools can use **Ryuu's Manifest** ([generator.ryuu.lol](https://generator.ryuu.lol/)) as an alternative/fallback to lua.tools for downloading `.lua` files and for its game **fixes**. It is a separate third-party service: its free tier allows 50 downloads/day and requires a Discord account that has joined Ryuu's Discord server. This project does not bypass lua.tools' quota; it just offers another provider chosen by you, under Ryuu's limits and terms.

Setting it up (desktop LuaTools app):
1. **Settings > Ryuu's Manifest**: click **Connect with Discord and copy the auth_key** — the browser opens `https://generator.ryuu.lol/login?next=/api`; log in with Discord (join Ryuu's Discord server if you have not yet), then the `/api` page shows your permanent `auth_key` (there is also a reset button there).
2. Paste the `auth_key` into the field (stored locally in `%APPDATA%\LuaToolsGui\settings.json`; it is never written to logs).
3. Choose the **Provider**:
   - **lua.tools first, Ryuu's Manifest as fallback** (default): a lua download tries lua.tools, then the local luavault, then Ryuu (when a key is configured);
   - **Ryuu's Manifest first, lua.tools as fallback**: uses your Ryuu quota first, lua.tools and luavault as fallbacks;
   - **Never use Ryuu's Manifest**: disables Ryuu completely (including its fixes list).
4. **Ryuu's Manifest fixes**: with the key configured (and mode not "Never"), the Big Picture fixes list also shows Ryuu's fixes for that game (`generator.ryuu.lol/files/fixes.json`, entries titled with the zip name and badge tags such as *Tested* / *Online* / *Bypass*). Applying downloads the zip from `/fixes/<file>.zip` with your `auth_key` (counts toward your Ryuu 50/day), extracts it with the standard backup/revert record and caches the zip in `fixcache` so a later re-apply still works offline. Only installed games can apply file fixes.
5. Notes: the Ryuu download endpoints need a valid key (HTTP 401 without it); if Ryuu refuses (quota/offline), the local `fixcache` or `luavault` is tried before failing. The lua.tools 25/day quota remains untouched and server-side.
## 9. Troubleshooting

| Symptom | Cause / fix |
| --- | --- |
| Buttons on the Big Picture game page do nothing or never appear | The backend is down. Check `LuaTools.exe` is running (it must stay open with Steam) and `http://127.0.0.1:6767/has/0` responds. Restart LuaTools (`LuaTools.exe --minimized`). `%APPDATA%\LuaToolsGui\plugin-backend.log` logs every HTTP request. |
| Popup stuck on "Checking availability…" | Backend restarted/lost the add state. The popup fails after ~5 s (`stateAvailable:false`). Retry the add; check the log for `PluginAdd.*`. |
| "Daily limit reached (25/day)" | lua.tools quota (server-side, 25 downloads/day per account). Local copies are used automatically (luavault for luas/manifest, fixcache for fix zips). Optionally configure Ryuu's Manifest in Settings (50 downloads/day free with your own auth_key) as fallback/alternative for lua downloads and fixes; otherwise wait for the daily reset or a lua.tools Supporter subscription. |
| "Ryuu's Manifest: HTTP 401 / not configured" | Ryuu needs your own auth_key: Settings > Ryuu's Manifest > Connect with Discord (join Ryuu's Discord server), copy the auth_key shown at generator.ryuu.lol/api and paste it. Check that the Provider mode is not "Never use". |
| `Failed building depot dependency (Invalid content configuration)` in `content_log.txt` / first Install fails after hot-add | PICS appinfo not in the live cache yet. The BST guard fails the call and re-evaluates every 2 s up to ~90 s; when appinfo arrives the config rebuilds and the download can proceed (click Install/Resume again if needed). If it persists, use **Restart Steam** inside Big Picture. |
| Game added but page shows Buy / not in library | Click **Restart Steam** in the row; the injector invalidates the appinfo shard and reopens the game page after relaunch. Check the BetterSteamTools DLLs are the patched ones (hashes in `build\bst`). |
| Fix applied files not listed / "fix not found" in BPM status | The tracker in memory is gone after a LuaTools restart; the fix list still shows `applied` from the revert record. Re-open the fix details or revert from the desktop Fixes page. |
| "Could not open the game page." | The game isn't in the library yet or the navigation timed out (45 s). Try again from the row (Fix/… ) or use Restart Steam; check `/open-app/{appid}` returns `{"success":true}`. |
| `install.ps1` exits with code 2 | LuaTools version is not 1.3.4 (`sq.version` missing or different). Install 1.3.4 or pass `-Force`. |
| `install.ps1` says "Arquivo da Steam nao encontrado: … OpenSteamTool.dll" | Install the official BetterSteamTools in Steam first, or use `-SkipSteamTools` for LuaTools only. |
| `opensteamtool.toml esta marcado como somente leitura` | Clear the read-only attribute on `<Steam>\opensteamtool.toml` and run again. |
| "Ha um jogo aberto na Steam" | Close the game, or pass `-Force` (the installer will close Steam). |
| Steam didn't come back after install/uninstall | The scripts relaunch Steam in a `finally` block; if the relaunch itself failed, start `steam.exe -gamepadui` manually. |
| Desktop/Steam looks like vanilla Big Picture (no buttons) | The DLL injection only happens when `luatools-bpm.js` is found in `%APPDATA%\LuaToolsGui\bpm-mod\` and the CEF debug port 8080 is open (Steam started with `.cef-enable-remote-debugging`). Re-run `install.ps1`; restart Steam. |
| Popup freezes after closing LuaTools | RPCs now time out (25 s polyfill / 15 s client) and show an error instead of hanging forever. Start LuaTools again. |
| Controller navigation weird in store popups | The BPM overlay controller handles `vgp_*` events; desktop store pages use the legacy Gamepad API scanner. Make sure the page was reloaded after installing (the injector re-injects the new script on the next navigation). |

Logs to inspect:
- `%APPDATA%\LuaToolsGui\plugin-backend.log` — backend HTTP, add/fix/plugin state.
- `<Steam>\content_log.txt` — Steam content configuration messages.
- `<Steam>\opensteamtool\*.log` — only in `-Logging` BetterSteamTools builds.
- `<Steam>\logs\*` — Steam client logs.

---

## 10. FAQ

**Does it work with Steam in desktop mode too?**
Yes. The BetterSteamTools patch updates the desktop client live; the desktop LuaTools app keeps all its screens and uses the same pipelines and fallbacks. The in-game button row and overlays exist only in Big Picture.

**Does it bypass the lua.tools daily limit?**
No. 25 downloads/day is enforced by the lua.tools server. Fallbacks reuse files already downloaded on this machine (luavault, fixcache) and never contact the server.

**Will it survive LuaTools updates?**
Plugin updates: yes (`bpm-mod\` is preferred). App updates: the DLL is replaced; re-run `install.ps1 -Force`.

**Why does the row's "Remove" dialog not ask for a restart?**
Hot-remove works: deleting the lua makes BetterSteamTools drop the package-0 entry and re-evaluate the app on the next UI frame, removing it from the library while Steam stays open.

**What happens if LuaTools is closed while playing?**
The BPM buttons need the LuaTools backend (127.0.0.1:6767). Keep LuaTools running (it starts minimized in the tray). If using a "game mode" script that closes apps, add `LuaTools` to its keep list and start it before opening Big Picture.