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
- What is used: `bst/btl-hotadd.patch` is a patch against the BetterSteamTools source tree, and the compiled `OpenSteamTool.dll` / `dwmapi.dll` in release packages are built from the patched source.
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

## Official installers bundled by the Setup.exe (and used by `install.ps1 -Bootstrap`)

To make a fresh machine usable with one installer, `BetterLuaTools-win-Setup.exe` bundles the following **unmodified** official artifacts (and `install.ps1 -Bootstrap` installs them only when the machine lacks them):

- LuaTools v1.3.4 portable zip: https://github.com/madoiscool/LuaTools/releases/download/v1.3.4/LuaTools-win-Portable.zip (MIT) — installed only when LuaTools 1.3.4 is not installed.
- BetterSteamTools v1.1.1 Release zip: https://github.com/madoiscool/BetterSteamTools/releases/download/v1.1.1/OpenSteamTool-v1.1.1-Release.zip (GPL-3.0) — placed in the Steam folder only when the official `OpenSteamTool.dll` / `dwmapi.dll` are missing (they become the backups).

When `install.ps1 -Bootstrap` is run standalone without the bundled `prereq\` folder, it downloads the same files directly from the upstream GitHub Releases. They remain subject to their own licenses and terms; their license texts are included in this repository (`LICENSE`, `licenses/GPL-3.0.txt`).

## Ryuu's Manifest (optional third-party provider — not affiliated)

BetterLuaTools can optionally talk to **Ryuu's Manifest** (`https://generator.ryuu.lol`) using the user's own account `auth_key`:

- The user logs in at `generator.ryuu.lol` with Discord (membership of Ryuu's Discord server is required by Ryuu) and copies the `auth_key` shown at `/api`. The key is stored locally in LuaTools' settings and sent only to `generator.ryuu.lol` (`X-Auth-Key` header), never logged.
- Used as an alternative/fallback for `.lua` downloads (`/api/download/{appid}?file_type=lua`, `/request?appid=`) and to list/download the fixes published at `generator.ryuu.lol/fixes` (`/files/fixes.json`, `/fixes/<file>.zip`).
- Ryuu's free tier allows 50 downloads/day; its own limits, rules and terms of service apply. BetterLuaTools does not bypass them, does not bundle or redistribute Ryuu's content beyond the user's own downloads, and is not affiliated with Ryuu or allsteamtools.com.

## Trademarks

Steam is a trademark of Valve Corporation. LuaTools, BetterSteamTools and OpenSteamTool are projects of their respective authors. This project is not affiliated with Valve, LuaTools or the BetterSteamTools/OpenSteamTool authors.