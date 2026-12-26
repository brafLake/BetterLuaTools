# Building from source

How to build the two binaries of BetterLuaTools from this repository and run the tests.

- [1. Requirements](#1-requirements)
- [2. Build LuaTools (C# / .NET 8)](#2-build-luatools-c--net-8)
- [3. Build BetterSteamTools (C++ / CMake)](#3-build-bettersteamtools-c--cmake)
- [4. Install the build](#4-install-the-build)
- [5. Tests](#5-tests)
- [6. Setup installer (.exe)](#6-setup-installer-exe)
- [7. What is in each patch](#7-what-is-in-each-patch)

---

## 1. Requirements

| Tool | Notes |
| --- | --- |
| Git | In `PATH`. |
| .NET 8 SDK | For LuaTools. Verify with `dotnet --list-sdks` (must list 8.x). If your `dotnet` only has runtimes, pass the SDK path via `-Dotnet` to the helper scripts or build with the SDK's `dotnet.exe` directly. |
| Visual Studio 2022 Build Tools with **MSVC x64** + **Windows SDK** | Provides `vcvars64.bat`, MSVC, CMake and Ninja (under `Common7\IDE\CommonExtensions\Microsoft\CMake`). The standalone "Build Tools" workload "C++ build tools" is enough. |
| PowerShell 5.1+ | Scripts are written for Windows PowerShell 5.1 (work on PowerShell 7 as well). |
| Node.js (optional) | Only for `node --check frontend\*.js`. |

No Ninja on `PATH` is required: `bst\build-bst-release.ps1` uses the CMake/Ninja bundled with Visual Studio and runs `cmake` directly with the environment captured from `vcvars64.bat` (so paths with spaces or accents work, and `Steam\ext\bin`'s parentheses can't break batch parsing).

---

## 2. Build LuaTools (C# / .NET 8)

The C# source in `src/` already contains the BetterLuaTools changes (this fork's `betterluatools` branch). Build the GUI project into `build\`:

```powershell
# from the repository root
dotnet build src\LuaToolsGui\LuaToolsGui.csproj -c Release -o build
```

This produces `build\LuaTools.dll` (plus the app host, runtimeconfig and dependencies used for local runs). `install.ps1` only copies `build\LuaTools.dll` over the installed one.

- WPF project: `net8.0-windows`, `UseWPF=true`.
- If the first build fails on NuGet restore, run once without `--no-restore` (needs internet).
- `-o build` writes into the repository's `build\` folder, which also hosts `build\bst\` after step 3; the two outputs don't conflict.

### C# tests

```powershell
dotnet test tests\LuaToolsGui.Tests\LuaToolsGui.Tests.csproj
```

Expected: **343 passing** (includes `BigPictureNavigationTests` added by this fork).

---

## 3. Build BetterSteamTools (C++ / CMake)

The BetterSteamTools patch lives in `bst\btl-hotadd.patch` (base: `madoiscool/BetterSteamTools` main, commit `67e90424`, tag `v1.1.1`). The script clones/updates upstream, applies the patch on a clean `origin/main` and builds Release with CMake + Ninja Multi-Config + MSVC x64, copying the two DLLs to `build\bst\`.

```powershell
powershell -ExecutionPolicy Bypass -File .\bst\build-bst-release.ps1
```

Options:

| Option | Effect |
| --- | --- |
| `-KeepBuild` | Keep the work directory (`%TEMP%\betterluatools-bst`) and its `build\` folder for incremental builds. Without it, the script does a fresh `origin/main` checkout, removes `build\` and deletes the work directory on success. |
| `-WorkDir <path>` | Work directory (default `%TEMP%\betterluatools-bst`). Spaces/accents are supported. |
| `-Logging` | Configure with `-DOST_RELEASE_LOGGING=ON`: logging is compiled into the Release DLL and written to `<Steam>\opensteamtool\*.log`. The hardcoded `PicsDiag` diagnostic still requires defining `OPENSTEAMTOOL_PICS_DIAG`. |

What the script does in detail:
1. `git clone --depth 1 -b main https://github.com/madoiscool/BetterSteamTools.git <workdir>` (or `fetch --depth 1 origin main` when reusing). A failed fetch only warns and falls back to the local `origin/main`; clone/checkout/clean/apply failures abort.
2. `git checkout -f -B btl-build origin/main`, `git clean -fd -e build -e build-log`, `git apply --whitespace=nowarn bst\btl-hotadd.patch` (argument arrays, so spaces in paths work).
3. Captures the environment from `vcvars64.bat` (`cmd /c "chcp 65001 & call vcvars & set"` with a minimal child `PATH`, so Steam's `ext\bin` can't break it), prepends the VS CMake/Ninja dirs, removes `Steam\ext\bin` entries, and runs:
   ```
   cmake -S src -B build -G "Ninja Multi-Config" ^
         -DOPENSTEAMTOOL_VERSION=v1.1.1-btl ^
         -DOST_ENABLE_UPDATER=OFF ^
         -DOST_RELEASE_LOGGING=OFF|ON
   cmake --build build --config Release
   ```
   Output is appended to `<workdir>\build-btl.log`; failures print the tail and abort with the exit code.
4. Verifies `build\Release\OpenSteamTool.dll` and `dwmapi.dll`, copies them to `build\bst\` and prints size + SHA-256 prefix.

Why the special flags:
- `-DOST_ENABLE_UPDATER=OFF` removes the built-in self-updater (`AppUpdater`) so an official upstream release can never overwrite the patched DLL.
- `-DOPENSTEAMTOOL_VERSION=v1.1.1-btl` never collides with the upstream `latest.toml` version string.
- `-DOST_RELEASE_LOGGING=OFF` keeps the normal build quiet and small; `-Logging` is for troubleshooting.

---

## 4. Install the build

After both builds:

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

`install.ps1` uses `build\LuaTools.dll`, `build\bst\OpenSteamTool.dll`, `build\bst\dwmapi.dll` and the `frontend\` scripts (see [INSTALL.md](INSTALL.md)). `backup\` is created on first install and stays local (ignored by git).

---

## 5. Tests

```powershell
# installer/uninstaller integration tests (mocked processes/registry-independent)
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Test-InstallScripts.ps1

# JavaScript syntax
node --check frontend\luatools.js
node --check frontend\luatools-bpm.js

# C# unit tests (343 tests)
dotnet test tests\LuaToolsGui.Tests\LuaToolsGui.Tests.csproj
```

`Test-InstallScripts.ps1` runs entirely in a temp directory with mocked `Get-Process`, `Start-Process`, `Start-Sleep` and `Invoke-WebRequest`, covering: version guard, original backup protection, preinstall snapshots, BetterSteamTools install/uninstall, TOML editor edge cases (commented keys, mixed sections, LF/CRLF, `[Update]`, header comment, missing `enabled` key, generated-from-scratch removal), read-only TOML, invalid `-SteamDir` (no side effects), `.preuninstall` snapshots, missing LuaTools backup.

---

## 6. Setup installer (.exe)

After building the DLLs, `scripts\New-Installer.ps1` builds the end-user single-file installer with Inno Setup 6:

```powershell
# one-time: winget install --id JRSoftware.InnoSetup -e --silent
powershell -ExecutionPolicy Bypass -File .\scripts\New-Installer.ps1 -Version 1.0.0
```

It produces `dist\BetterLuaTools-win-Setup.exe` from `installer\BetterLuaTools.iss`. The script first ensures the unmodified official prerequisites are cached under `build\prereq\` (downloading them from GitHub Releases if missing):
- `LuaTools-win-Portable.zip` (official LuaTools 1.3.4 portable zip, MIT)
- `OpenSteamTool-v1.1.1-Release.zip` (official BetterSteamTools v1.1.1 release zip, GPL-3.0)

Inside the installer, `{app}` (`Program Files\BetterLuaTools`) receives:

```
install.ps1
uninstall.ps1
README*.md, THIRD-PARTY-NOTICES.md, CHANGELOG.md, LICENSE, licenses\GPL-3.0.txt
doc\* (ARCHITECTURE, INSTALL, BUILD, AUDIT, LuaTools-README.original)
build\LuaTools.dll
build\bst\OpenSteamTool.dll, build\bst\dwmapi.dll
frontend\luatools.js, frontend\luatools-bpm.js
bst\btl-hotadd.patch, bst\build-bst-release.ps1
scripts\Test-InstallScripts.ps1
prereq\LuaTools-win-Portable.zip, prereq\OpenSteamTool-v1.1.1-Release.zip
```

The installer runs `install.ps1 -Bootstrap` elevated after copying the files (output in `{app}\install.log`; a non-zero exit code shows an error dialog with the log path) and registers an uninstaller that first runs `uninstall.ps1` (restores the originals) and then removes `{app}`. The Setup.exe is the GitHub Release asset (there is no zip/cmd in the release).

## 7. What is in each patch

| Artifact | Base | Contents |
| --- | --- | --- |
| Fork commits (`git log v1.3.4..betterluatools`) | LuaTools `v1.3.4` (commit `5572a01`) | C# modifications: `App.xaml.cs`, `BigPictureNavigation.cs`, `CacheService.cs`, `CefInjectorService.cs`, `DownloadItem/DownloadQueue.cs`, `ManifestJobFactory.cs`, `HttpServerService.cs`, `LuaInstaller.cs`, `LuaToolsApiClient.cs`, `PluginAddService.cs`, `SteamAppInfoShardCache.cs`, `SteamService.cs`, `FixesViewModel.cs`, `BigPictureNavigationTests.cs` (~1.7k insertions), plus the BetterLuaTools assets at the repository root. |
| `bst\btl-hotadd.patch` | `madoiscool/BetterSteamTools` main `67e90424` (v1.1.1) | C++ modifications: `LuaConfig.{h,cpp}`, `Hooks_Package.cpp`, `Hooks_CallBack.{h,cpp}`, `Hooks_SteamUI.cpp`, `Hooks_Manifest.cpp`, `Hooks_NetPacket.cpp` (see [ARCHITECTURE.md](ARCHITECTURE.md) §8). |

`scripts\New-Installer.ps1` and the installer scripts require the built DLLs (`build\LuaTools.dll`, `build\bst\*.dll`) and Inno Setup 6 (ISCC.exe); `build\`, `build\prereq\`, `dist\` and `backup\` are ignored by git.