# Third-party notices and licenses

BetterLuaTools is a fork of LuaTools and includes or derives from third-party open-source work. The licenses of those components apply to their respective parts, as summarized below.

## LuaTools (MIT)

- Upstream: https://github.com/madoiscool/LuaTools (base tag `v1.3.4`, commit `5572a01`)
- License: MIT (see `LICENSE`, Copyright (c) 2026 LuaTools)
- What is used: the C# source in `src/`, `tests/`, solution/build files and upstream scripts. BetterLuaTools' modifications to these files are distributed under the same MIT license.
- The original upstream README is preserved in `doc/LuaTools-README.original.md`.

## BetterSteamTools / OpenSteamTool (GPL-3.0)

- Upstream: https://github.com/madoiscool/BetterSteamTools (base `main` commit `67e90424`, tag `v1.1.1`), a fork of https://github.com/OpenSteam001/OpenSteamTool
- License: GNU General Public License v3.0 — full text in [`licenses/GPL-3.0.txt`](licenses/GPL-3.0.txt)
- What is used: `bst/btl-hotadd.patch` is a patch against the BetterSteamTools source tree, and the compiled `OpenSteamTool.dll` in release packages is built from the patched source. `bst/dwmapi.dll` is the unmodified file of the official v1.1.1 release (source: `src/dwmapi` in the repository above).
- Because BetterSteamTools is GPL-3.0, the patch and the binaries built with it are distributed under the terms of GPL-3.0. The corresponding source is available from the upstream repository above with the patch applied (see `doc/BUILD.md` for the exact build steps). The patch itself and the build script are included in this repository.
- No warranty is provided, as stated in the GPL.

## ltsteamplugin (credit)

- Upstream: https://github.com/madoiscool/ltsteamplugin
- License: no license file was found in the upstream repository at the time of publication (2026-12-26).
- What is used: `frontend/luatools.js` is derived from the plugin script distributed by that public project (store button, popups, legacy Gamepad navigation). BetterLuaTools' additions to that file (Big Picture store support, overlay controller, add-flow hardening, translations) are MIT; the upstream base remains the property of its author and is included for interoperability with the public plugin. If the upstream author requests changes or removal, we will comply.

## Other references (no code copied)

- IlluminaeX/luatools-tools — inspiration/reference for Big Picture button integration.
- swwayps/luatools-moon — reference for a Linux/Steam Deck feature implementation.
- madoiscool/steam-monitor — source of the pattern files BetterSteamTools downloads at runtime (not bundled here).
- LuaTools' hosted service (lua.tools) and Hubcap are third-party services with their own terms and limits; this project does not bypass them.

## Packaging and runtime (Velopack)

BetterLuaTools uses **Velopack 1.2.0** (MIT, https://velopack.io) to build its release assets the same way as the official LuaTools release: `BetterLuaTools-win-Setup.exe` (one-click, per-user setup under `%LOCALAPPDATA%\BetterLuaTools`), `BetterLuaTools-win-Portable.zip`, the `.nupkg` package and the `RELEASES` / `releases.win.json` feed. The setup bootstraps the Microsoft **.NET 8 Desktop Runtime** (`net8-x64-desktop`) when it is missing; the runtime is subject to Microsoft's own license.

Unlike the earlier prototype, the package does **not** bundle or download unmodified LuaTools or BetterSteamTools archives. It ships **our own compiled build**: the LuaTools-derived app (MIT, `src/`) plus the patched BetterSteamTools `OpenSteamTool.dll` / `dwmapi.dll` built from `bst/btl-hotadd.patch` (GPL-3.0, source available at the upstream repository with that patch - see `doc/BUILD.md`). On first launch the app deploys the `bpm-mod` frontends and runs `btl/patch-steam.ps1` elevated to back up and replace Steam's `OpenSteamTool.dll`, `dwmapi.dll` and `opensteamtool.toml`; uninstalling runs `btl/restore-steam.ps1` elevated to restore them. License texts are included in the repository and in the payload (`LICENSE`, `licenses/GPL-3.0.txt`).

## Ryuu's Manifest (optional third-party provider — not affiliated)

BetterLuaTools can optionally talk to **Ryuu's Manifest** (`https://generator.ryuu.lol`) using the user's own account `auth_key`:

- The user logs in at `generator.ryuu.lol` with Discord (membership of Ryuu's Discord server is required by Ryuu) and copies the `auth_key` shown at `/api`. The key is stored locally in LuaTools' settings and sent only to `generator.ryuu.lol` (`X-Auth-Key` header), never logged.
- Used as an alternative/fallback for `.lua` downloads (`/api/download/{appid}?file_type=manifest` - a ZIP with the generated lua and its depot `.manifest` files; `/request?appid=` on 404) and to list/download the fixes published at `generator.ryuu.lol/fixes` (`/files/fixes.json`, `/fixes/<file>.zip`).
- Ryuu's free tier allows 50 downloads/day; its own limits, rules and terms of service apply. BetterLuaTools does not bypass them, does not bundle or redistribute Ryuu's content beyond the user's own downloads, and is not affiliated with Ryuu or allsteamtools.com.

## Online-Fix.me (optional third-party source — not affiliated)

For an installed game, BetterLuaTools looks up the public "Fix Repair" folder of `https://uploads.online-fix.me:2053` (and, when needed, the search of `https://online-fix.me`) by the game's name, and downloads a fix from there only when the user applies it. Nothing of the site is bundled or redistributed, and no account is used.

- **SharpCompress 0.50.7** (MIT, https://github.com/adamhathcock/sharpcompress) opens the archives.
- **MRoiban/LuaTools** (MIT, https://github.com/MRoiban/LuaTools) was the reference for the site's folder layout and download steps; one of its test archives is used in our tests.

## uc-online2 (optional, used by BetterOnlineFix — not affiliated)

BetterOnlineFix puts together an online fix with parts of **uc-online2** by LukeWarmSodas and the UnionCrax team (https://github.com/LukeWarmSodas/uc-online2). One of them, `photon_universal.dll`, is in our package: we build it from that project's source with a small change of ours, which is in `loader/photon-connect.patch`. The others are not: the parts a game needs are read from that project's own release when the user applies the fix, and used only when they match the SHA-256 we checked. Its license allows free use, changes and distribution, and forbids selling it.

## Trademarks

Steam is a trademark of Valve Corporation. LuaTools, BetterSteamTools and OpenSteamTool are projects of their respective authors. This project is not affiliated with Valve, LuaTools or the BetterSteamTools/OpenSteamTool authors.