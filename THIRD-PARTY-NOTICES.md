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

## Official installers downloaded by the optional bootstrap (`install.ps1 -Bootstrap` / `Instalar.cmd`)

To make a fresh machine usable with one double-click, the bootstrap downloads and runs unmodified official artifacts from their GitHub Releases:

- LuaTools v1.3.4 portable zip: https://github.com/madoiscool/LuaTools/releases/download/v1.3.4/LuaTools-win-Portable.zip (MIT) — only when LuaTools 1.3.4 is not installed.
- BetterSteamTools v1.1.1 Release zip: https://github.com/madoiscool/BetterSteamTools/releases/download/v1.1.1/OpenSteamTool-v1.1.1-Release.zip (GPL-3.0) — only when the official `OpenSteamTool.dll` / `dwmapi.dll` are missing from the Steam folder.

Those downloads are not part of this repository; they are fetched directly from the upstream projects' releases and remain subject to their licenses and terms.

## Trademarks

Steam is a trademark of Valve Corporation. LuaTools, BetterSteamTools and OpenSteamTool are projects of their respective authors. This project is not affiliated with Valve, LuaTools or the BetterSteamTools/OpenSteamTool authors.