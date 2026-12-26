# Changelog

All notable changes to BetterLuaTools. Dates are in YYYY-MM-DD.

## v1.0.0 — 2026-12-26

First public release: fork of LuaTools v1.3.4 with Steam Big Picture integration and the BetterSteamTools patch.

### Added

- **Big Picture game page row** (`frontend/luatools-bpm.js`): Add/Remove via LuaTools, Fix via LuaTools (shown when the fixes API returns fixes for the app), Restart Steam; GamepadUI navigation nodes, D-pad/A/B, pt-BR/en labels.
- **Fixes from Big Picture**: picker/detail modals, progress modal (Hide default, Cancel danger), live status polling, cancel with real-state confirmation, revert, manifest-only applied marker, chained apply (manifest then fix files).
- **Hot-add / hot-remove** (`bst/btl-hotadd.patch`): BetterSteamTools patch that forces a full library reload on `AppLicensesChanged_t`, updates package 0, touches added apps, hides removed apps by clearing `OwnershipFlags` (with restore on re-add), self-heals `0 usable depots` configs for up to ~90 s, and disables the built-in updater (`v1.1.1-btl`, `-DOST_ENABLE_UPDATER=OFF`).
- **Open game page** after adding (`POST /open-app/{appid}` + `BigPictureNavigation`), both in the BPM page modal and in the store popup, with failure feedback.
- **Store popup overlay controller**: `vgp_*` driven selection for overlays inside Big Picture's store webview; "Open game page" becomes the selected action on success; single highlighted button; desktop keeps the legacy Gamepad API scanner.
- **Local fallbacks**: luavault (add: `default` variant; fix manifest: `build` variant matching build id in filename or title), fixcache (`fixcache\<appid>\<fix-key>\<slot>.<ext>`), fixstate markers. No bypass of lua.tools quota.
- **Security**: HTTP method is part of route matching, CSRF gate (`Sec-Fetch-Site`/`Origin`), no wildcard CORS, generic 500 responses.
- **Robust bridge**: atomic `_pending` claim, off-loop RPC execution, 20 s HTTP timeout, 25 s polyfill timeout, client-side RPC timeouts, thread-safe CDP sockets, correct multi-frame UTF-8.
- **Installers**: `install.ps1` (full pre-flight before stopping LuaTools/Steam, original backups, line-based TOML editor, relaunch Steam in `finally`), `uninstall.ps1` (pre-flight, `.preuninstall-<hash>` snapshots with `-Force`, removes generated TOML, preserves Big Picture launch mode, relaunch in `finally`), one-click `Instalar.cmd` / `Desinstalar.cmd` (self-elevating) with `-Bootstrap` to fetch official LuaTools 1.3.4 and official BetterSteamTools when missing.
- **Build tooling**: `bst/build-bst-release.ps1` rewritten (git arg arrays + exit checks, vcvars environment captured directly, no `.bat`, VS-bundled CMake/Ninja, `-KeepBuild`, `-WorkDir`, `-Logging`); `scripts/New-ReleaseZip.ps1`; `scripts/Test-InstallScripts.ps1` expanded.
- **Documentation**: bilingual/multilingual READMEs (`README.md` English, `README.pt-BR.md`, `README.es.md`, `README.zh-CN.md`, `README.ru.md`) and English docs in `doc/` (architecture, install, build, audit).

### Fixed (audit summary)

- Chained fix apply (manifest before fix files); `hasFix` fixes require the installed game; revert serialized with installs and refused while active; no record/index when 0 files applied; manifest-only fixes report `applied`; fixes API errors distinct from "no fixes"; zip sniffing instead of extension; zip hardening (`.luatools-fix/` entries, size caps); dedupe key and fixcache include the appid; cancel during install interrupts.
- `DownloadItem` immutable snapshots; HTTP timeouts no longer treated as user cancel (fallbacks run); `AuthException` user message.
- Add pipeline: locked state transitions, Hubcap timeouts, atomic Pick, vault fallback only `Default` with post-install bookkeeping, state-based `installed`, cancelled adds never fall back, `/remove` cancels adds, `CheckSourcesAsync` errors on non-2xx, `LoadedAppIds` locking, shard invalidation pending retries.
- Frontends: RPC timeouts, per-appid fix flows, cache kept on invalid fix responses, cancel confirms real state, progress modal safe defaults, polling error counters, add lost-state detection, row mounted after presence + focus preservation, store popup state cleanup, open-page feedback/translations, markdown stripping, `Tfmt` `$` safety, single overlay highlight.
- BetterSteamTools: LuaConfig and package-0 locking, snapshot overrides, removal/restore/touch ordering, restore keeps flags and requeues, one-shot license refresh fallback (no loop), callback size guard, `PicsDiag` off, token never logged, bit test for uninstalled, snapshot before `RepeatedFieldUint32_Add`, overflow-safe root ids, `|=` flag restore, residual reeval counters, requeue additions, `pOwn` null check, guard after manifest overrides.
- Scripts: TOML editor edge cases, `-SteamDir` validation before side effects, read-only TOML, `.preuninstall` snapshots, missing-backup resilience, generated TOML removal, Steam launch-mode preservation, release package without machine-specific `backup\`.

### Verified live (Steam Big Picture, December 2026 build 1797911173)

- Hot remove (Hollow Knight) with the new dialog, hot re-add through the BPM store popup with luavault fallback, ownership flags restored, game page opened automatically.
- Fix flow (How to Fish): fresh list, details modal, progress modal defaults (Hide / Cancel), real quota error alert, no fake applied state.
- HTTP method/CSRF checks (404 on GET `/remove`, 403 on cross-site), `/add-status` completion semantics.
- Test suites: 343 C# tests, installer/uninstaller mocked tests (including new TOML/pre-flight/snapshot cases), JS syntax checks.