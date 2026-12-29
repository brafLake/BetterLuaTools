# Building from source

How to build the two binaries of BetterLuaTools from this repository, run the tests, and produce the
Velopack release (the same one-click setup + portable zip layout as the official LuaTools v1.3.4
release).

- [1. Requirements](#1-requirements)
- [2. Build LuaTools (C# / .NET 8)](#2-build-luatools-c--net-8)
- [3. Build BetterSteamTools (C++ / CMake)](#3-build-bettersteamtools-c--cmake)
- [4. Run your build](#4-run-your-build)
- [5. Tests](#5-tests)
- [6. Velopack release: Setup.exe + Portable.zip](#6-velopack-release-setupexe--portablezip)
- [7. Syncing with future upstream LuaTools releases](#7-syncing-with-future-upstream-luatools-releases)
- [8. What is in each patch](#8-what-is-in-each-patch)

---

## 1. Requirements

| Tool | Notes |
| --- | --- |
| Git | In `PATH`. |
| .NET 8 SDK | For LuaTools. Verify with `dotnet --list-sdks` (must list 8.x). If your `dotnet` only has runtimes, use the SDK's `dotnet.exe` directly or put it first in `PATH`. |
| Velopack CLI 1.2.0 (`vpk`) | For section 6. `dotnet tool install -g vpk --version 1.2.0`. If no NuGet source is configured, add `--add-source https://api.nuget.org/v3/index.json` (or `--configfile` with a nuget.org source). |
| Visual Studio 2022 Build Tools with **MSVC x64** + **Windows SDK** | Provides `vcvars64.bat`, MSVC, CMake and Ninja (under `Common7\IDE\CommonExtensions\Microsoft\CMake`). The standalone "Build Tools" workload "C++ build tools" is enough. |
| PowerShell 5.1+ | Scripts are written for Windows PowerShell 5.1 (work on PowerShell 7 as well). |
| Node.js (optional) | Only for `node --check frontend\*.js`. |

No Ninja on `PATH` is required: `bst\build-bst-release.ps1` uses the CMake/Ninja bundled with Visual
Studio and runs `cmake` directly with the environment captured from `vcvars64.bat` (so paths with
spaces or accents work, and `Steam\ext\bin`'s parentheses can't break batch parsing).

---

## 2. Build LuaTools (C# / .NET 8)

The C# source in `src/` already contains the BetterLuaTools changes (this fork's `betterluatools`
branch), including the Velopack glue (`Services\BetterLuaToolsBootstrap.cs`). Build the GUI project
into `build\`:

```powershell
# from the repository root
dotnet build src\LuaToolsGui\LuaToolsGui.csproj -c Release -o build
```

This produces `build\LuaTools.dll` plus the app host, runtimeconfig and dependencies.

- WPF project: `net8.0-windows`, `UseWPF=true`; it references the `Velopack` 1.2.0 package and calls
  `VelopackApp.Build()...Run()` in `Program.Main`.
- If the first build fails on NuGet restore, run once without `--no-restore` (needs internet).
- `-o build` writes into the repository's `build\` folder, which also hosts `build\bst\` after step 3;
  the two outputs don't conflict.

### C# tests

```powershell
dotnet test tests\LuaToolsGui.Tests\LuaToolsGui.Tests.csproj
```

Expected: **384 passing** (includes `BigPictureNavigationTests` added by this fork).

---

## 3. Build BetterSteamTools (C++ / CMake)

The BetterSteamTools patch lives in `bst\btl-hotadd.patch` (base: `madoiscool/BetterSteamTools` main,
commit `67e90424`, tag `v1.1.1`). The script fetches that pinned commit, applies the patch on a clean
checkout of it and builds Release with CMake + Ninja Multi-Config + MSVC x64, copying the two DLLs to
`build\bst\`.

```powershell
powershell -ExecutionPolicy Bypass -File .\bst\build-bst-release.ps1
```

Options:

| Option | Effect |
| --- | --- |
| `-KeepBuild` | Keep the work directory (`%TEMP%\betterluatools-bst`) and its `build\` folder for incremental builds. Without it, the script does a fresh checkout of the pinned commit, removes `build\` and deletes the work directory on success. |
| `-WorkDir <path>` | Work directory (default `%TEMP%\betterluatools-bst`). Spaces/accents are supported. |
| `-Commit <sha>` | Upstream commit to build (default: the pinned one above). Refresh the patch before moving it. |
| `-Logging` | Configure with `-DOST_RELEASE_LOGGING=ON`: logging is compiled into the Release DLL and written to `<Steam>\opensteamtool\*.log`. The hardcoded `PicsDiag` diagnostic still requires defining `OPENSTEAMTOOL_PICS_DIAG`. |

What the script does in detail:
1. `git init <workdir>` (unless reusing one) and
   `git fetch --depth 1 https://github.com/madoiscool/BetterSteamTools.git <commit>`. A failed fetch only
   warns and falls back to a local copy of the commit; init/checkout/clean/apply failures abort.
2. `git checkout -f -B btl-build <commit>`, `git clean -fd -e build -e build-log`,
   `git apply --whitespace=nowarn` with an LF copy of `bst\btl-hotadd.patch` (argument arrays, so spaces in paths work).
3. Captures the environment from `vcvars64.bat` (`cmd /c "chcp 65001 & call vcvars & set"` with a
   minimal child `PATH`, so Steam's `ext\bin` can't break it), prepends the VS CMake/Ninja dirs,
   removes `Steam\ext\bin` entries, and runs:
   ```
   cmake -S src -B build -G "Ninja Multi-Config" ^
         -DOPENSTEAMTOOL_VERSION=v1.1.1-btl ^
         -DOST_ENABLE_UPDATER=OFF ^
         -DOST_PROXY_DLL=<repo>/bst/dwmapi.dll ^
         -DOST_RELEASE_LOGGING=OFF|ON
   cmake --build build --config Release --target OpenSteamTool
   ```
   Output is appended to `<workdir>\build-btl.log`; failures print the tail and abort with the exit
   code.
4. Verifies that `build\Release\OpenSteamTool.dll` embeds `bst\dwmapi.dll`, copies both to `build\bst\` and prints
   size + SHA-256 prefix.

Why the special flags:
- `-DOST_ENABLE_UPDATER=OFF` removes the built-in self-updater (`AppUpdater`) so an official upstream
  release can never overwrite the patched DLL.
- `-DOST_PROXY_DLL` uses the loader of the official release, whose source we never changed. Our own build of the same
  source was flagged by an antivirus as a generic DLL hijack, and Steam then failed to load `steamui.dll`.
- `-DOPENSTEAMTOOL_VERSION=v1.1.1-btl` never collides with the upstream `latest.toml` version string.
- `-DOST_RELEASE_LOGGING=OFF` keeps the normal build quiet and small; `-Logging` is for troubleshooting.

---

## 4. Run your build

For a quick local run, start `build\LuaTools.exe` (it has no `btl\` payload next to it, so the
packaging bootstrap is a no-op and nothing in Steam is modified). For a real end-user install, build
the Velopack package in section 6 and run `dist\BetterLuaTools-win-Setup.exe` (or extract
`dist\BetterLuaTools-win-Portable.zip` and run `BetterLuaTools.exe`).

The package payload is assembled from `build\bst\OpenSteamTool.dll`, `build\bst\dwmapi.dll`,
`frontend\luatools.js`, `frontend\luatools-bpm.js` and the two helpers in `packaging\`; there is no
standalone `install.ps1`/`uninstall.ps1` anymore.

---

## 5. Tests

```powershell
# C# unit tests (384 tests)
dotnet test tests\LuaToolsGui.Tests\LuaToolsGui.Tests.csproj

# JavaScript syntax
node --check frontend\luatools.js
node --check frontend\luatools-bpm.js

# PowerShell syntax check for the packaging helpers and the release script
$errs = $null
foreach ($f in 'packaging\patch-steam.ps1','packaging\restore-steam.ps1','scripts\New-VelopackRelease.ps1') {
  [void][System.Management.Automation.Language.Parser]::ParseFile((Join-Path (Get-Location) $f), [ref]$null, [ref]$errs)
  if ($errs.Count) { throw "$f has $($errs.Count) syntax error(s)" }
}
```

The two Steam helpers can be exercised on a scratch copy of a Steam folder structure with `-SteamDir`
(they read/write only the explicit folder and `%APPDATA%\LuaToolsGui\betterluatools-backup`). Their
exit codes are `0` success/no-op, `3` deferred (a game is running), `4` Steam not found, `1` other
error.

---

## 6. Velopack release: Setup.exe + Portable.zip

After building both DLLs, one script publishes the app and builds the same five release assets as the
official LuaTools v1.3.4 release:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\New-VelopackRelease.ps1 -Version 1.0.0
```

(If the .NET 8 SDK is not the `dotnet` on `PATH`, the script uses `%LOCALAPPDATA%\dotnet8sdk\dotnet.exe`
when present; `vpk.exe` is looked up in `%USERPROFILE%\.dotnet\tools`.)

What the script does:

1. `dotnet publish src\LuaToolsGui\LuaToolsGui.csproj -c Release -o publish -p:Version=<version>` - the
   release version keeps the exe and all satellite resource assemblies aligned (same reason the
   official release workflow deletes `bin`/`obj` before publishing).
2. Stages `publish\` + the **`btl\` payload**:
   ```
   btl\frontend\luatools.js, luatools-bpm.js
   btl\bst\OpenSteamTool.dll, dwmapi.dll
   btl\patch-steam.ps1, restore-steam.ps1
   btl\LICENSE, btl\THIRD-PARTY-NOTICES.md, btl\licenses\GPL-3.0.txt
   ```
3. Runs Velopack 1.2.0 with the same flags as the official release workflow plus the fork identity:
   ```powershell
   vpk pack --packId BetterLuaTools --packVersion <version> --packDir packaging\stage ^
           --mainExe LuaTools.exe --packTitle BetterLuaTools --packAuthors brafLake ^
           --icon src\LuaToolsGui\icon.ico --framework net8-x64-desktop --channel win ^
           --outputDir dist
   ```
4. Checks and prints the five assets in `dist\`:
   - `BetterLuaTools-win-Setup.exe` - Velopack one-click, per-user setup (no wizard, installs to
     `%LOCALAPPDATA%\BetterLuaTools`, Desktop + Start Menu shortcuts, Apps & Features entry, launches
     `current\LuaTools.exe`). Same CLI as official `LuaTools-win-Setup.exe`: `--silent`, `--verbose`,
     `--log <file>`, `--installto <dir>`, `-- <args>`, `--help`. The setup bootstraps
     `net8-x64-desktop` when missing.
   - `BetterLuaTools-win-Portable.zip` - `.portable` zip with the `BetterLuaTools.exe` entry stub +
     `Update.exe` + `current\` (app and `btl\` payload).
   - `BetterLuaTools-<version>-full.nupkg`, `RELEASES`, `releases.win.json` - Velopack package/feed
     metadata. `dist\assets.win.json` is an extra local helper file that is not uploaded.

At runtime the app applies the payload itself (`Services\BetterLuaToolsBootstrap.cs`):

- **On startup** (installed and portable): deploys `bpm-mod` frontends into
  `%APPDATA%\LuaToolsGui\bpm-mod`; stops a LuaTools process running from another install path; if
  `<Steam>\OpenSteamTool.dll` / `dwmapi.dll` hashes differ from `btl\bst` or the TOML updater is not
  disabled, runs `btl\patch-steam.ps1` elevated (UAC once) to back up and patch Steam, preserving the
  Steam launch mode. If a game is running the helper exits `3` (retried next launch); a declined UAC
  is remembered for 12 h.
- **On uninstall** (`VelopackApp.Build().OnBeforeUninstallFastCallback` -> `--veloapp-uninstall`):
  removes the `bpm-mod` files, copies `btl\restore-steam.ps1` to
  `%LOCALAPPDATA%\BetterLuaTools-uninstall` and starts it elevated/detached (the helper outlives the
  install folder that Velopack deletes right after the hook). The helper restores/removes Steam's
  files from `%APPDATA%\LuaToolsGui\betterluatools-backup\steam-bst-original`, relaunches Steam in the
  same mode and deletes the backup folder.

GitHub release assets are exactly those five files (upload them with `gh release create`/`upload` or
`vpk upload github`). The app's manual update check (`UpdateService`) points at
`https://github.com/brafLake/BetterLuaTools`, so the same Velopack feed assets must be on the release.

---

## 7. Syncing with future upstream LuaTools releases

The fork keeps its changes as commits on top of upstream `madoiscool/LuaTools` tags (`origin` in
this repository is upstream). When upstream publishes a new version:

```powershell
# fetch upstream tags, back up the branch, rebase betterluatools onto the latest vX.Y.Z tag, run tests
powershell -ExecutionPolicy Bypass -File .\scripts\Sync-Upstream.ps1
# or pin a tag explicitly
powershell -ExecutionPolicy Bypass -File .\scripts\Sync-Upstream.ps1 -Tag v1.4.0
```

The script refuses to run on a dirty tree, creates a `betterluatools-before-<tag>-<timestamp>` backup
branch, stops on conflicts with instructions (`git rebase --continue`), and runs `dotnet test` +
`node --check` on the frontends afterwards. It never pushes. After a successful rebase:

1. Review the adapted commit(s) - areas most likely to need small adjustments when upstream moves:
   `SettingsService` (new fields - unknown fields are preserved through `[JsonExtensionData]`),
   `CefInjectorService` (injection/polyfill/RPC map), `LuaInstaller`, `ManifestJobFactory`,
   `HttpServerService`, `PluginAddService`, `Program.Main` (Velopack hooks + bootstrap call),
   `MainWindow`/`SettingsView`, `frontend/luatools-bpm.js` and `frontend/luatools.js`.
2. If upstream changed BetterSteamTools, run `.\bst\build-bst-release.ps1` (patch/version in
   `bst/btl-hotadd.patch`).
3. Build the release with a **higher version** than the last published release:
   `powershell -ExecutionPolicy Bypass -File .\scripts\New-VelopackRelease.ps1 -Version <new>`.
4. Update `CHANGELOG.md` and publish a GitHub Release with the five Velopack assets
   (`BetterLuaTools-win-Setup.exe`, `BetterLuaTools-win-Portable.zip`,
   `BetterLuaTools-<version>-full.nupkg`, `RELEASES`, `releases.win.json`). Installed BetterLuaTools
   apps pick the new version up through the fork's Velopack feed (automatic on Steam-open launches
   and via *Check for updates*) - the update replaces the app + `btl` payload, so all modifications
   prevail.

Why future official LuaTools updates cannot undo BetterLuaTools at runtime:

- The official app lives in `%LOCALAPPDATA%\LuaTools` and updates only its own package; the fork
  lives in `%LOCALAPPDATA%\BetterLuaTools` (`packId BetterLuaTools`).
- `bpm-mod` wins over `%APPDATA%\LuaToolsGui\plugin` files; `bootstrap` re-deploys it on every launch.
- Steam's `OpenSteamTool.dll` / `dwmapi.dll` / `opensteamtool.toml` are hash-checked on every launch;
  if the official app/BST/Steam replaces them, `patch-steam.ps1` backs up/patches again (UAC once).
- The app never offers the upstream BetterSteamTools manifest as an update (`UnlockerService` treats
  the patched `v1.1.1-btl` build as current) and `InstallAsync(Bst)` is a safe no-op when our patched
  DLLs are already in Steam.
- Unknown settings fields from newer official LuaTools builds survive in `settings.json`.

---

### When Steam or BetterSteamTools updates

Steam ships a new client every few days. Three different things can break, and each has its own answer:

| What changed | Sign | What to do |
| --- | --- | --- |
| Only the Steam build | Added games vanish right after a Steam update | Nothing to build. The DLL needs `pattern`/`ipc` files for the new build, which the upstream `steam-monitor` robot publishes, usually within hours. `SteamCompatibilityService` waits for them, stores them and tells the user to restart Steam. |
| Steam internals | Upstream publishes a new BetterSteamTools | The upstream bot (below) moves our patch to it and releases. |
| Steam's web UI | Our buttons are missing or misplaced | Fix the detection in `frontend/luatools.js` / `luatools-bpm.js` by hand. |

Letting the upstream DLL update itself is not an option: its updater replaces the whole file, and our
hot-add changes are compiled into it. That is why the updater is built out of our DLL.

### The upstream bot

`scripts/watch-upstream.sh` runs on a server of ours and looks every hour for a new release of LuaTools or
BetterSteamTools (GitHub's own schedule never fired). When there is one it starts
`.github/workflows/upstream-bot.yml`, which releases our version of it without anyone stepping in:

1. **prepare** (`scripts/Invoke-UpstreamBot.ps1`): merges the LuaTools tag and moves `bst/btl-hotadd.patch` to the
   BetterSteamTools tag. An AI (opencode + DeepSeek) resolves conflicts and adapts our code, with
   `doc/ARCHITECTURE.md`, our full diff and the upstream changes as context. Then the DLL build, C# tests, JS syntax
   and translations must pass; failures go back to the AI, up to four times. A second, read-only AI pass has to
   approve the result.
2. **try-it** (`scripts/Test-Release.ps1`): on another clean Windows, from zero: installs Steam and our `Setup.exe`,
   opens the app's screens, checks that our DLL went into Steam and that Steam stays open with it loaded, adds and
   removes a game file, reopens the app and uninstalls. It keeps the steps, logs and screenshots.
3. **confirm** (`scripts/Confirm-Release.ps1`): the AI reads those logs, looks at the screenshots and must approve.
4. **publish**: moves `betterluatools`, uploads the five assets and publishes the release. Installed copies pick it up.

Any failure stops everything before step 4. GitHub sends an e-mail, and the same version is tried again the next day.
What no step can see: a logged-in Steam account, so a game showing up in the library is not tested there.

- Needs the repository secret `OPENCODE_KEY` (OpenCode Go, a monthly subscription) or `KEY` (OpenRouter, paid by use).
  With both, the first one answers and the other takes over when it fails. Only the AI process gets them; the job that runs third-party code
  cannot write to the repository. The AI has no shell and no network.
- Run by hand: Actions > Upstream bot > Run workflow. Untick *publish* for a rehearsal, tick
  *release_now* to release our own changes (the Unreleased section of the changelog) without an upstream version.
- `release-test.yml` does steps 2 and 3 for the current code and publishes nothing: push a `test/...` branch.
- Stop it: Actions > Upstream bot > Disable workflow.
- The server: `bash watch-upstream.sh install` signs in to GitHub with a code in the browser and adds the hourly cron
  line. `~/.betterluatools-watch/log` has what it saw. To undo: `crontab -e`, delete that folder and revoke *GitHub CLI*
  in the account's authorized applications.
- What the AI is told is `scripts/ai-briefing.md`, plain text. Before any work it has to greet and say what it is about to do;
  without an answer (key, credit, model) the run stops in the first minutes.
- Rehearsal: `bash watch-upstream.sh rehearse` on the server does everything with a stand-in version and publishes nothing.
- Locally, `scripts\Invoke-UpstreamBot.ps1 -CheckOnly` says whether there is something new; without it, the update is
  prepared in `%TEMP%\betterluatools-bot` and nothing is sent.

## 8. What is in each patch

| Artifact | Base | Contents |
| --- | --- | --- |
| Fork commits (`git log v1.3.4..betterluatools`) | LuaTools `v1.3.4` (commit `5572a01`) | C# modifications: `App.xaml.cs`, `AppConfig.cs`, `Program.cs`, `BetterLuaToolsBootstrap.cs`, `BigPictureNavigation.cs`, `CacheService.cs`, `CefInjectorService.cs`, `DownloadItem/DownloadQueue.cs`, `ManifestJobFactory.cs`, `HttpServerService.cs`, `LuaInstaller.cs`, `LuaToolsApiClient.cs`, `PluginAddService.cs`, `SettingsService.cs`, `SettingsViewModel/SettingsView`, `SteamAppInfoShardCache.cs`, `SteamService.cs`, `FixesViewModel.cs`, `Resources/Strings*`, `BigPictureNavigationTests.cs`, plus the BetterLuaTools assets at the repository root. |
| `bst\btl-hotadd.patch` | `madoiscool/BetterSteamTools` main `67e90424` (v1.1.1) | C++ modifications: `LuaConfig.{h,cpp}`, `Hooks_Package.cpp`, `Hooks_CallBack.{h,cpp}`, `Hooks_SteamUI.cpp`, `Hooks_Manifest.cpp`, `Hooks_NetPacket.cpp` (see [ARCHITECTURE.md](ARCHITECTURE.md) §8). |

`scripts\New-VelopackRelease.ps1`, `packaging\*` and `src\...\BetterLuaToolsBootstrap.cs` require the
built DLLs (`build\bst\*.dll`) and `vpk`; `build\`, `publish\`, `packaging\stage\`, `dist\` and
`backup\` are ignored by git.