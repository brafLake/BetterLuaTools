# Install, portable and uninstall - BetterLuaTools

BetterLuaTools is distributed **exactly like the official LuaTools v1.3.4 release**: a Velopack 1.2.0
one-click setup and a portable zip. A release carries the same five assets as upstream:

| Asset | Purpose |
| --- | --- |
| `BetterLuaTools-win-Setup.exe` | one-click, per-user installer (no wizard) |
| `BetterLuaTools-win-Portable.zip` | portable build - extract and run, no installation |
| `BetterLuaTools-<version>-full.nupkg` | Velopack package (used by Setup and updates) |
| `RELEASES` / `releases.win.json` | Velopack feed metadata |

The app itself contains our modified `LuaTools.dll` (fork of LuaTools 1.3.4), the `bpm-mod`
frontends and a small `btl\` payload folder (patched BetterSteamTools DLLs + Steam helper scripts).
No official LuaTools or BetterSteamTools archive is downloaded or bundled.

---

## 1. Requirements

- Windows 10/11 x64 and Steam.
- .NET 8 **Desktop** Runtime x64. `BetterLuaTools-win-Setup.exe` bootstraps it automatically when
  missing (`--framework net8-x64-desktop`, same as the official LuaTools setup), as long as the
  machine can download the runtime from Microsoft. The portable zip needs the runtime already
  installed (or run the Setup once).
- No administrator rights are needed to install or to run BetterLuaTools. Steam
  normally lets every user write in its folder. Only when it does not, Windows asks for administrator
  approval (UAC) to patch Steam's BetterSteamTools files, and again when uninstalling to restore them.
- No game may be running on Steam while the Steam patch or its restore is applied.

---

## 2. Install with `BetterLuaTools-win-Setup.exe` (recommended)

1. Download **`BetterLuaTools-win-Setup.exe`** from the latest release and double-click it.
2. The setup is the Velopack one-click installer: it shows no questions or wizard, installs the app
   for the current user into **`%LOCALAPPDATA%\BetterLuaTools`**, creates the **Desktop** and
   **Start Menu** shortcuts (`BetterLuaTools`), registers **BetterLuaTools** in Windows *Settings >
   Apps* (uninstall entry), and launches the app.
   - Same options as the official LuaTools setup: `--silent` (no dialogs/no app launch),
     `--verbose`, `--log <FILE>`, `--installto <DIR>`, `-- <app args>`, `--help`.
3. **First launch** of the app applies the BetterLuaTools payload (normal desktop user):
   - deploys `luatools.js` and `luatools-bpm.js` into `%APPDATA%\LuaToolsGui\bpm-mod` (the patched
     app prefers these over the official plugin files; `%APPDATA%\LuaToolsGui\plugin` is never
     modified by BetterLuaTools);
   - stops another LuaTools installation still running from a different folder (for example the
     official LuaTools or an older BetterLuaTools install) so this fork can take over the shared
     settings folder, backend port `127.0.0.1:6767` and single-instance mutex;
   - checks Steam's `OpenSteamTool.dll`, `dwmapi.dll` and `opensteamtool.toml`. If they are not our
     patched DLLs (or `[update] enabled = false` is missing), it runs
     `btl\patch-steam.ps1` (**elevated**, with one UAC prompt, only if the Steam folder is not writable):
     - backups the original files to
       `%APPDATA%\LuaToolsGui\betterluatools-backup\steam-bst-original` (if a file did not exist in
       Steam, an `.absent` marker is written so uninstall removes our copy);
     - if Steam is running: closes it, copies the patched DLLs and edits `opensteamtool.toml`, then
       relaunches Steam in the **same mode** it was running (Big Picture stays Big Picture, desktop
       stays desktop);
     - if another unlocker's `xinput1_4.dll` is there (SteamTools), moves it to the backup;
     - if a game is running, the patch is deferred to the next launch;
     - if the UAC prompt is declined, the app still starts (without hot-add), says what is missing with a
       button to try again, and retries by itself after 12 h.
   - All bootstrapping messages go to `%APPDATA%\LuaToolsGui\betterluatools.log` and the script's
     own lines use the `[patch-steam]` prefix in the same file.
4. Later launches just compare hashes: if Steam still has our DLLs and the TOML updater is off,
   nothing is touched (no UAC). If a Steam/BetterSteamTools update replaced the DLLs, the next launch
   re-applies the patch automatically.

### What is installed where

| Path | Content |
| --- | --- |
| `%LOCALAPPDATA%\BetterLuaTools` | Velopack install root: `current\` (app + `btl\` payload), `Update.exe`, `sq.version`, `packages\` |
| `%APPDATA%\LuaToolsGui\bpm-mod` | `luatools.js`, `luatools-bpm.js` deployed from the payload |
| `%APPDATA%\LuaToolsGui` | shared LuaTools data (settings, auth, luavault, fixcache, logs) - kept on uninstall |
| `%APPDATA%\LuaToolsGui\betterluatools-backup\steam-bst-original` | backups of the original Steam files/markers |
| `<Steam>` | `OpenSteamTool.dll`, `dwmapi.dll`, `opensteamtool.toml` (patched) |
| `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\BetterLuaTools` | Apps & Features entry |

### If you already have the original LuaTools

Install on top; there is nothing to move. Both programs share `%APPDATA%\LuaToolsGui` and the games in
`<Steam>\config\stplug-in` and `<Steam>\depotcache`, and no install, update or uninstall step deletes or
rewrites them. In an existing `opensteamtool.toml` only `[update] enabled` changes and `config/stplug-in`
is added to `[lua] paths`; your own folders and comments stay.

The original (`%LOCALAPPDATA%\LuaTools`) stays installed and is not modified. Only one of the two can run
at a time, and BetterLuaTools is the default from then on: it opens with Steam, takes the `luatools://`
links and closes the original if both start. The original opens only if you start it yourself while
BetterLuaTools is closed. Uninstalling BetterLuaTools gives everything back to it.

---

## 3. Portable option: `BetterLuaTools-win-Portable.zip`

1. Download **`BetterLuaTools-win-Portable.zip`** and extract it anywhere you can write to (for
   example `D:\BetterLuaTools-portable`), so it can update itself. Do not run it from inside the zip.
2. Run **`BetterLuaTools.exe`** in the extracted folder (the portable entry stub; the real app is in
   `current\LuaTools.exe`).
3. It is a true portable layout (`.portable` marker): no installer, no registry entry, no Desktop /
   Start Menu shortcuts. It updates itself from the same feed as the installed copy: the `Update.exe`
   next to `BetterLuaTools.exe` replaces `current\` in the folder you extracted. Settings and caches live in
   `%APPDATA%\LuaToolsGui`, and the **same first-launch bootstrap** runs: `bpm-mod` frontends are
   deployed and the Steam BetterSteamTools patch is applied exactly as in section 2.
   `luatools://` links open the installed copy when there is one; the portable copy takes them only
   when no other copy that still exists has them.
4. To remove a portable copy, **first** uninstall the store plugin in the program (nothing else removes
   it from Steam) and restore Steam's original files. The helper lives inside the extracted folder, so
   run it (as administrator) before deleting anything:
   ```powershell
   powershell -ExecutionPolicy Bypass -File "<extracted>\current\btl\restore-steam.ps1"
   ```
   Then delete the extracted folder. (If you also installed via Setup, its uninstaller restores the
   files too.)

---

## 4. Uninstall

1. Open Windows **Settings > Apps > Installed apps**, find **BetterLuaTools** and choose
   **Uninstall** (or run `"%LOCALAPPDATA%\BetterLuaTools\Update.exe" --uninstall`).
2. Velopack invokes the app's uninstall hook (`--veloapp-uninstall`). The hook:
   - removes `luatools.js` / `luatools-bpm.js` from `%APPDATA%\LuaToolsGui\bpm-mod` (and the folder if
     empty);
   - copies `restore-steam.ps1` to `%LOCALAPPDATA%\BetterLuaTools-uninstall` and launches it
     detached (**elevated** only if the Steam folder is not writable), because Velopack removes `%LOCALAPPDATA%\BetterLuaTools` right
     after the hook returns. The helper:
     - closes Steam if it is running. With a game open it waits for the game to close, up to 4 hours;
     - restores the original `OpenSteamTool.dll` and `dwmapi.dll` from backup, or removes them if they
       did not exist before BetterLuaTools. If an official build was put over ours, it stays;
     - removes the store plugin's loader (`winmm.dll`, `winmm_real.dll`) and its debug-port marker from
       Steam, unless the original LuaTools is installed and still uses them;
     - undoes our change in `opensteamtool.toml` and keeps yours (the file goes if we created it and
       nothing else is in it);
     - relaunches Steam in the same mode if it was running, and removes the backup folder.
3. Velopack then removes the shortcuts, the Apps & Features entry and `%LOCALAPPDATA%\BetterLuaTools`.
   Settings, luavault and fixcache in `%APPDATA%\LuaToolsGui` are intentionally kept, and so are the games.
   `luatools://` links go back to the original LuaTools if it is installed.
4. If the uninstall UAC prompt was declined, the Steam files stay patched.
   Run the helper manually as administrator later:
   ```powershell
   powershell -ExecutionPolicy Bypass -File "$env:LOCALAPPDATA\BetterLuaTools-uninstall\restore-steam.ps1" -BackupDir "$env:APPDATA\LuaToolsGui\betterluatools-backup\steam-bst-original"
   ```

---

## 5. Optional provider: Ryuu's Manifest

Everything is configured in the app's **Settings > Ryuu's Manifest** (desktop window). No key is
required to use lua.tools, luavault and fixcache; Ryuu is an optional, separate third-party provider.

- **auth_key**: click *Connect with Discord and copy the auth_key* (opens
  `https://generator.ryuu.lol/login?next=/api`; Ryuu requires you to be in its Discord server), log
  in, copy the `auth_key` shown at `/api` and paste it into the field. The key is stored locally in
  `%APPDATA%\LuaToolsGui\settings.json`, encrypted for your Windows account, and sent only to `generator.ryuu.lol` in the `X-Auth-Key`
  header; it is never written to logs.
- **Provider mode**:
  - `lua.tools first with Ryuu fallback` (default): lua.tools, then local luavault, then Ryuu;
  - `Ryuu first`: Ryuu, then lua.tools, then luavault;
  - `never use Ryuu`: neither downloads nor fixes from Ryuu are used.
- **Lua downloads**: the fallback requests
  `GET https://generator.ryuu.lol/api/download/{appid}?file_type=manifest` with `X-Auth-Key`. That is
  Ryuu's ZIP bundle with `<appid>.lua` (active `setManifestid` pins) and the depot `.manifest`
  files - the same shape as lua.tools' manifest download, installed through
  `LuaInstaller.InstallZip` (lua to `config\stplug-in`, manifests to Steam's `depotcache`). If Ryuu
  answers 404, BetterLuaTools asks for generation once (`/request?appid=`) and retries once after
  5 seconds. *(The bare `?file_type=lua` endpoint returns a lua with commented manifest pins and no
  manifest files; using it made Steam install only depots already in `depotcache` - e.g. GTA Vice City
  DE installed only the shared 283 MB redistributable depot. BetterLuaTools no longer uses it.)*
  The installed lua is captured into the luavault like any other add. When lua.tools fails and the
  luavault already has a lua for the appid, that local copy is used first (no Ryuu quota spent).
- **Ryuu source row**: when a key is configured and the mode is not `never`, the add picker shows
  `Ryuu` as **available** (the upstream probe reports a misleading `error 403` because it checks a
  legacy endpoint) and, when the fallback answers, the add status says `via Ryuu's Manifest`. In
  *Ryuu first* mode the Ryuu row is moved ahead of the other standard sources for FastFetch.
- **Fixes from Ryuu**: with the key configured, the public list
  `https://generator.ryuu.lol/files/fixes.json` is read (cached 10 minutes) and each fix of an
  installed game appears in the Big Picture fixes list as `ryuu:<file>.zip`. Applying downloads
  `https://generator.ryuu.lol/fixes/<file>.zip` with `X-Auth-Key` (saving it in the local
  `fixcache`) and extracts it into the game folder through the same apply/revert pipeline as
  lua.tools fixes. If Ryuu refuses or fails, the local `fixcache` copy is replayed.
- **First-run teaching popup & fix labels**: the first time the app opens (after onboarding, if any)
  a one-time dialog (`Views/RyuuIntroDialog`, remembered by `Settings.RyuuIntroSeen`) explains the
  three steps, can open `generator.ryuu.lol/login?next=/api` and jump straight to *Settings >
  Ryuu's Manifest* (placed right below Account, titled `Ryuu's Manifest (+50 free downloads/day ·
  optional fallback)`). The BPM fix picker/details prefix each entry with **LuaTools Fix** or
  **Ryuu's Manifest Fix** (from `id` / the `provider` field returned by `/fixes/{appid}`).
- **Language**: the BPM balloons and the store popup's custom strings follow the **actual Steam UI
  language** (`HKCU\Software\Valve\Steam\Language`, mapped to the frontend locale tables and injected
  as `window.__LuaToolsSteamLang`), covering all Steam languages - not only Portuguese/English.
- **Limits and terms**: without a key Ryuu responds 401. Ryuu's free tier allows 50 downloads/day
  under Ryuu's own rules, limits and terms (the auth_key is personal). BetterLuaTools does not bypass
  Ryuu limits, does not bundle or redistribute Ryuu content, is not affiliated with Ryuu, and does
  **not** bypass lua.tools' 25 downloads/day server-side quota.

---

## 6. Updates and versioning

- **App update feed (and compatibility with future LuaTools releases)**: BetterLuaTools is its own
  Velopack package (`packId BetterLuaTools`, installed in `%LOCALAPPDATA%\BetterLuaTools`), separate
  from the official LuaTools install (`%LOCALAPPDATA%\LuaTools`). Its update feed is this fork's
  release repository (`https://github.com/brafLake/BetterLuaTools`, which publishes the same five
  Velopack assets as the official LuaTools release). On Steam-open launches (`--tray-locked`) the app
  checks, downloads and applies updates from this feed automatically, and *Check for updates* in
  Settings does the same manually. Because every release is built from this fork (patched app + `btl`
  payload), updating preserves all BetterLuaTools modifications while bringing upstream LuaTools
  compatibility; the startup bootstrap re-deploys `bpm-mod` and re-applies the Steam patch whenever
  its hashes/TOML differ. An update of the official LuaTools app cannot overwrite the BetterLuaTools
  app, and its plugin/BST updates cannot override our `bpm-mod` (injected with precedence) or patched
  BetterSteamTools DLLs (hash-checked and restored on the next BetterLuaTools launch).
- **Upstream LuaTools releases (maintainers)**: `scripts/Sync-Upstream.ps1` fetches upstream tags
  (origin = `madoiscool/LuaTools`), backs up the branch, rebases `betterluatools` onto the new tag
  and runs the tests; after resolving conflicts and building with `scripts/New-VelopackRelease.ps1`
  the new fork release reaches installed users through the same auto-updater.
- **Plugin update**: the official LuaTools plugin updater may still refresh
  `%APPDATA%\LuaToolsGui\plugin`; it cannot undo the mod because both injected frontends are loaded
  from `%APPDATA%\LuaToolsGui\bpm-mod`.
- **Settings forward compatibility**: unknown fields in `%APPDATA%\LuaToolsGui\settings.json` (for
  example keys added by a newer official LuaTools sharing that folder) are preserved via
  `[JsonExtensionData]` instead of being dropped when BetterLuaTools saves its settings.
- **BetterSteamTools**: the patched build is `v1.1.1-btl` with its updater compiled out, and
  `opensteamtool.toml` gets `[update] enabled = false`. `UnlockerService` recognizes this patched
  build and never offers the upstream "update" (which would overwrite it) or downloads the official
  BST over it. If a Steam/BetterSteamTools update replaces the DLLs anyway, the next BetterLuaTools
  launch detects the hash mismatch and re-applies the patch.

---

## 7. Troubleshooting

| Symptom | What to do |
| --- | --- |
| Add/Remove works but the game does not appear/install without restarting Steam | The hot-add patch is not active. Open `%APPDATA%\LuaToolsGui\betterluatools.log` (search `[patch-steam]`): usually the UAC prompt was declined, a game was running, or Steam's files changed. Restart BetterLuaTools with Steam closed (or no game running) and accept the UAC prompt, or run the helper by hand as in [section 8](#8-advanced-manual-helper-usage) (it needs `-PayloadDir`, the `btl\bst` folder next to the app). |
| `betterluatools.log` says UAC declined | Click the button of the app's notice to be asked again. Without it, the app remembers the refusal for 12 h: relaunch after that, or run the helper by hand as in [section 8](#8-advanced-manual-helper-usage). |
| Steam's window/mode changed after the patch | The helper relaunches Steam in the same mode; if it was closed, Steam is not started (it loads the DLLs next time you open it). If the mode does not match, start Steam with `steam://open/bigpicture` or from its desktop shortcut. |
| Game installed only a tiny size / `missing executable` (e.g. GTA Vice City DE) | This was caused by the old bare `?file_type=lua` Ryuu response (commented pins, no manifests) and is fixed: remove the broken install and add the game again; BetterLuaTools now installs Ryuu's manifest ZIP (`?file_type=manifest`). |
| `Invalid content configuration` / 0 usable depots after a hot-add | Wait up to ~90 s (self-heal) or use **Restart Steam** on the game page. |
| Uninstall left Steam files patched | Run the restore helper manually as administrator (section 4). The backup stays in `%APPDATA%\LuaToolsGui\betterluatools-backup\steam-bst-original`. |
| Portable copy does not update | It needs the whole extracted folder (`Update.exe`, `.portable` and `current\`) in a place you can write to. If only `current\` was copied, or it runs from inside the zip, extract the zip again. |
| Antivirus flags the unsigned Setup/DLLs | Neither this fork nor the official LuaTools release is code-signed; the Setup is built from the source in this repository (see `doc/BUILD.md`). Check the release SHA-256 shown in the release notes. |

---

## 8. Advanced: manual helper usage

Both helper scripts are ASCII-only Windows PowerShell 5.1 scripts inside `current\btl` (installed or
portable). Open PowerShell as administrator in the folder that holds `current` (for the installed app,
`cd "$env:LOCALAPPDATA\BetterLuaTools"`). `-PayloadDir` is required: it is the `bst` folder beside the
script, with the DLLs to install. The original files are backed up together with the Steam folder they
came from, and the restore script puts them back there. After patching a second Steam folder, the
backup of the first one is kept as `steam-bst-original-<date>`; pass it with `-BackupDir` to restore it.

```powershell
# Re-apply the BetterSteamTools patch (must run as Administrator; -SteamDir for custom Steam folders)
powershell -ExecutionPolicy Bypass -File .\current\btl\patch-steam.ps1 -PayloadDir .\current\btl\bst
powershell -ExecutionPolicy Bypass -File .\current\btl\patch-steam.ps1 -PayloadDir .\current\btl\bst -SteamDir "D:\Steam"

# Restore the original Steam files from the backup (also as Administrator)
powershell -ExecutionPolicy Bypass -File .\current\btl\restore-steam.ps1
```

`-Force` on either script lets it proceed even if a game is currently running on Steam (not
recommended). Exit codes: `0` success/no-op, `3` deferred because a game is running, `4` Steam not
found, `1` other error.