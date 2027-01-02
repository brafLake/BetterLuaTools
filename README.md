# NO MORE STEAM RESETS

**BetterLuaTools** is a fork of LuaTools 1.3.4 for **Steam Big Picture (GamepadUI)** and desktop: **add, remove and fix games without restarting Steam.**

---

## The four things that matter

### 1. NO MORE STEAM RESETS
Add or remove a LuaTools game straight from the **Big Picture game page** (or the store popup). With our patched **BetterSteamTools** (`v1.1.1-btl` hot-add / hot-remove), the game appears in your library and installs immediately - **no Steam restart, no Big Picture reset**. Works in Big Picture and desktop, with a controller (D-pad / A / B).

### 2. NEW: BetterOnlineFix, an online fix made on your PC
No online fix for your game, or the one you found does not work? **BetterOnlineFix** puts one together on your own PC, in one click, as an alternative to online-fix.

- **It looks at the game, not at a list of names.** It reads the game's files to find out how its online works, so **new games are covered too** when they are compatible.
- **Works with** games that keep their rooms on **Steam**, **Epic** (64-bit) or **Photon** (Unity, 64-bit).
- **How to play together:** everyone applies it and has the same version of the game. Then invite your friends through Steam, as usual.
- **Undo at any time:** the original files are kept, and **Revert fix** puts them back.
- **Where:** the **Fix** button on the game page, last on the list.

It is new and may not work in every game; when there is a doubt, its description says so. It is not offered for games with anti-cheat or with rooms on the studio's own servers.

### 3. Full Big Picture support, with no resets
Add, install, remove and fix games with the controller, **without leaving Big Picture and without restarting Steam**. The **Fix** button on the game page has the fix picker, details, live progress, cancel with real-state confirmation, **apply and revert**. Online fixes also come from **Online-Fix.me** itself, with no account and no daily limit. Every entry is clearly labelled **BetterOnlineFix**, **Online-Fix.me**, **LuaTools Fix** or **Ryuu's Manifest Fix**. On the **desktop**, **Fix** and **Remove** sit beside the gear on the game page in the library. Removing an installed game also uninstalls it.

### 4. Ryuu's Manifest fallback: +50 free downloads/day
An optional second provider for `.lua` downloads, manifests and fixes - **+50 free downloads/day** on top of lua.tools' 25/day (separate provider, its own limits and terms; the lua.tools quota is never bypassed).

- **Settings > Ryuu's Manifest** (right below Account): connect with Discord, copy your `auth_key` from `generator.ryuu.lol/api`, paste it and choose **lua.tools first with Ryuu fallback** (default), **Ryuu first** or **never use**.
- When lua.tools hits its daily limit and there is no local copy, BetterLuaTools downloads Ryuu's full manifest ZIP (active manifest pins + `.manifest` files) and installs it through the normal pipeline.
- Ryuu's fixes work with the same apply/revert pipeline (`ryuu:<file>` entries).
- A **one-time popup on first launch** explains how to set it up.
- All balloons in Big Picture follow **the language Steam is actually using** (30 languages).

---

## Download & install

| File | What it is |
| --- | --- |
| **`BetterLuaTools-win-Setup.exe`** | One-click per-user installer (same style as the official LuaTools Setup): no wizard, installs to `%LOCALAPPDATA%\BetterLuaTools`, creates Desktop + Start Menu shortcuts and opens the app |
| **`BetterLuaTools-win-Portable.zip`** | Portable option: extract anywhere and run `BetterLuaTools.exe` |
| `BetterLuaTools-<version>-full.nupkg`, `RELEASES`, `releases.win.json` | Velopack feed used by the app's own updater |

1. Download **`BetterLuaTools-win-Setup.exe`** from the latest Release and double-click it.
2. On first launch the app applies the patched BetterSteamTools to Steam (original files are backed up and restored on uninstall). If a game is running, the patch waits for the next launch.
3. Play: open a game page in Big Picture and use **Add / Remove / Fix** - **no Steam restart needed**.

**Requirements:** Windows 10/11 x64 and Steam. The Setup installs the .NET 8 Desktop Runtime automatically when missing. No admin needed for the app itself (UAC only when the Steam folder is not writable).

**Uninstall:** Windows *Settings > Apps > BetterLuaTools* (the uninstaller restores Steam's original files).

---

## Updates, compatibility & safety

- **Updates come from this GitHub repo**: the app checks the Releases feed of `brafLake/BetterLuaTools` (automatic on Steam-open launches and via *Check for updates* in Settings). Every release ships the patched app + payload, so **our modifications always prevail** and future releases keep compatibility with newer LuaTools versions.
- **Local fallbacks**: `luavault`, `fixcache` and `fixstate` reuse what is already on your machine. Ryuu's Manifest is optional and separate; its free tier allows 50 downloads/day under Ryuu's own terms (not affiliated).
- **Trusted Steam files**: patched `OpenSteamTool.dll`, `dwmapi.dll` and `opensteamtool.toml` are backed up before install and restored on uninstall; the official LuaTools plugin folder is untouched (`bpm-mod` wins).

---

## Docs & languages

- [doc/INSTALL.md](doc/INSTALL.md) - install, portable, uninstall, Ryuu setup, troubleshooting
- [doc/ARCHITECTURE.md](doc/ARCHITECTURE.md) - internals
- [doc/BUILD.md](doc/BUILD.md) - build, Velopack release, syncing with future LuaTools releases
- [README.pt-BR.md](README.pt-BR.md) - Português
- [README.es.md](README.es.md) - Español
- [README.zh-CN.md](README.zh-CN.md) - 简体中文
- [README.ru.md](README.ru.md) - Русский
- [CHANGELOG.md](CHANGELOG.md) · [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)

**License:** MIT for the LuaTools base and BetterLuaTools changes. The BetterSteamTools patch and built DLLs are GPL-3.0. Ryuu's Manifest is an unaffiliated third-party service.

> Modifies local Steam/LuaTools behaviour. Use only with games and licenses you are entitled to use, respecting Steam's terms and local laws. No game content is hosted or distributed.