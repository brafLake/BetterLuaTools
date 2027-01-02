# Changelog

All notable changes to BetterLuaTools. Dates are in YYYY-MM-DD.

## Unreleased

## v1.2.1 - 2027-01-02

### Fixed

- The applied fix could only be removed by opening that very fix. **Revert fix** is now in the fix list itself, and inside the other fixes too, on the desktop and in Big Picture.

## v1.2.0 - 2027-01-02

### Added

- **BetterOnlineFix: an online fix made on your own PC, in one click.** It is the last option of the **Fix** button, and an alternative to online-fix for games that have none, or whose fix does not work.
  - It reads the game's files to find out how its online works instead of following a list of names, so compatible new games are covered too.
  - It works with games that keep their rooms on Steam, Epic (64-bit) or Photon (Unity, 64-bit).
  - To play together, everyone applies it and has the same version of the game. Then invite through Steam.
  - **Revert fix** puts the original files back at any time.
  - It is new and may not work in every game. When there is a doubt, its description says so. It is not offered for games with anti-cheat or with rooms on the studio's own servers.
- **Remove via BetterLuaTools** on the desktop too, at the right of **Fix** on the game page in the library.

### Changed

- Removing an installed game now uninstalls it as well, in Big Picture and on the desktop. Steam uninstalls first: if it cannot, nothing is removed and the app says so.
- The fix list shows every option before the game is installed. Applying one still needs the game installed.
- Fixes wait until the game has finished downloading.

### Fixed

- The fixes from online-fix.me were missing for games with an emoji in their name, and after a single bad answer from the site or a slow one from the Steam store.
- A few games stopped at "Invalid install path" in Steam because their lua came without an access code. The code is now taken from another copy when there is one. When there is none, the app says so instead of adding a game that cannot be installed.

## v1.1.9 - 2027-01-01

### Changed

- Windows is asked for permission only when the Steam folder really needs it. On most PCs the prompt no longer appears, on install or on updates.
- When the permission is declined, the app says what will be missing and has a button to try again.

### Fixed

- The fixes from online-fix.me could be missing from the list when the site took a moment to answer, or while the game was not installed yet.

## v1.1.8 - 2027-01-01

### Fixed

- On a PC that already had LuaTools or BetterLuaTools, the welcome screen was skipped even when the Steam plugin was missing, so no button appeared in Steam. It comes back in that case.
- The old LuaTools shortcuts opened the original program. They open BetterLuaTools while it is installed, and go back when it is uninstalled.
- The store button could say "Add via LuaTools" when its translation had not loaded.

## v1.1.7 - 2027-01-01

### Fixed

- Added games could fail to download with "Invalid content configuration" after Steam was reopened.

## v1.1.6 - 2027-01-01

### Fixed

- The Fix and DLC buttons were missing from the library, and the BetterLuaTools buttons from the game page in Big Picture, since 1.1.4.

## v1.1.5 - 2026-12-31

### Fixed

- When the program's own records were in use by something else at startup, download history or recent games cleared by the user could come back, and older history could be lost after the next downloads.
- Text being typed in the lua editor was thrown away when the page was refreshed or opened again.
- A game whose fixes were still loading kept the other games from opening, and one game's DLC update kept the others waiting.
- A search without results on Fixes and Depots says so, and a refresh that failed no longer says it worked.
- An archive with several luas that cannot be told apart was reported as added although no game was. A manifest held for a moment by an antivirus is tried again.
- Dropping an archive with several luas, one of them damaged, closed the program.
- Signing out while the session was being renewed could sign in again by itself, and signing in could be undone.
- A fix that lists the same file twice could not give the original back when reverted. A fix reverted while its language was being set no longer comes back.
- Trying again from Downloads a fix that failed in its first part now also installs its files, and a fix cancelled right after the click is really cancelled.
- A game removed from the store during a slow install could come back.
- A download of one very big file was stopped after 10 minutes without a message, although it was going well.
- Statistics changed for a game that uses CloudRedirect did not reach the game.
- Locking a depot again could bring back an older version than the one in use.
- Luas that are read-only or named with a leading zero can be replaced and removed.
- Restoring launch options uses the game's current version, and cannot run while another change is being applied.
- One slow answer from Ryuu hid its fixes for a minute.
- In the store, closing an old window no longer stops the progress of a new one, and the controller always acts on the window in front.

## v1.1.4 - 2026-12-30

### Fixed

- Steam closed at every start when a lua file had a name the system could not write, such as a Chinese one on a Western Windows. Lua files with accents are now also noticed while Steam is running.
- A lua named after a build (`440_123.lua`) left in Steam's folder kept a removed game there, and won over the version that was chosen. It is now kept in Builds instead.
- A game could leave the library until Steam was restarted when two lua files were read at the same moment.
- A game removed while it was still being added came back by itself.
- A fix or a damaged file with a crafted name could write outside the game's folder, and reverting it could delete the game. Names from outside are now kept in their place.
- An error page sent instead of a lua was installed as if it were one.
- Reverting a fix keeps the files a game update has changed since, and restores each backup whole. Two fixes that share a file can both be reverted after an update.
- DRM removal after a game update backs up the new executable, not the old one.
- Launch options with numbers stored by Steam could not be saved. Playtime and statistics are saved without touching anything else in Steam's files.
- Switching a depot or DLC on could turn a remark in the lua into code and break the whole file.
- Luas in older encodings keep their accents, and unsaved edits are no longer lost or written over another build.
- Choosing another build keeps an unsaved edit of the one in use, as a preset.
- A plugin update that cannot be unpacked leaves the working plugin alone.
- Every Steam restart from the program drops stale game information, which could make a game just added fail to install.
- In Big Picture, a store page left open notices when its game was added or removed elsewhere.
- A link for a DLC unlocks it, instead of only showing it.
- Buttons for downloads and fixes come back when their download ends.
- When another program holds the local port the Steam buttons use, a message says so, and they work again once the port is free.
- With a game open, a click to finish an update says why it has to wait. An update no longer restarts the program during an install.
- The introduction of Ryuu's Manifest is now a card on Home, instead of a window that covered the program until it was closed.
- The welcome screen says why it could not finish.
- Uninstalling takes the store plugin's files out of Steam, unless the original LuaTools still uses them, and removes the entry that started the program with Windows.
- Only Steam's own pages can talk to the program.
- Texts cut in longer languages are shown whole, dates on the Manage page follow the language, and icon buttons have names for screen readers.

## v1.1.3 - 2026-12-30

### Fixed

- Saving a launch option without a program hid the editor, and everything typed was lost.
- A download whose connection died without closing waited for ever. After a minute without receiving anything it now fails, or tries the next mirror when it comes from GitHub, and no half file stays on the disk.
- A dropped archive with files of more than one game could show the comparison of the wrong one.
- Leaving a page while a game's depots were loading could make another page say there were none.
- If replacing the plugin's files failed, Steam stayed closed. It is opened again.
- Updating the plugin forgot what has to be given back to Millennium when it is uninstalled.
- Fixes on a drive that was unplugged were forgotten, and no longer followed Steam's language.
- Cancelling the removal of Steam's protection left its tool running.
- A frozen Steam could stop the store page buttons until the program was opened again.
- A maximized window came back from the tray in its normal size.

## v1.1.2 - 2026-12-29

### Fixed

- Launch options work again. Steam now keeps that information in many small files, and only the old single one was known.
- Clearing the system, architecture, branch or DLC of a launch option was not saved, and a new option could take hidden details of the one whose place it got.
- Restoring or editing launch options a second time could mix up their hidden details, and restoring after a game update brought back the entries of its old version.
- With a brace or a quote in a Steam nickname, playtime and achievements could look at the wrong account.
- Choosing depots to download and then opening another game kept the choices of the first one.
- Files dropped while a question about earlier ones was open replaced them instead of joining them.
- Achievements, statistics and playtime: a rounded number nobody touched counted as a change and was saved over the real one, and a save that ended after another game was opened marked that game's changes as saved.
- A manifest archive with files of more than one game could install the wrong one.
- A quote in Steam's settings file could hide the depot keys after it.
- With the automatic DNS setting, a site was not reached if only the system's DNS knew its right address.

## v1.1.1 - 2026-12-29

### Added

- Games with an online fix open in Steam's language. Some fixes come with English written in their `OnlineFix.ini`; that line now follows Steam, for the games that have the language. It is checked when a fix is applied and whenever Steam opens. A language you wrote there yourself stays.

### Fixed

- Steam could ask for maintenance of its service right after the first installation. The welcome screen closed it by force seconds after the installer had restarted it, while it may still have been updating itself. Steam is now closed with its own command, once it has finished opening, and by force only if it does not answer.
- The first installation restarts Steam once instead of twice.
- A game with an online fix was not noticed as open, because it tells Steam it is Spacewar. An update could close Steam, and the game with it.

## v1.1.0 - 2026-12-29

### Added

- Online fixes straight from online-fix.me, listed after those of LuaTools and Ryuu: no account and no daily limit. They are looked up by the game's name when the game is installed, and applied and reverted like the others.

### Fixed

- An online fix could no longer be reverted once the game had been played, because the fix itself changes `OnlineFix.ini`.
- A second online fix is refused while one is applied, before the download is spent. Undoing two on top of each other left files behind.

## v1.0.9 - 2026-12-29

### Fixed

- Some games (seen with Portal and Half-Life) appeared in the library only after Steam was reopened: Steam already kept a record of them as not owned. They appear at once now, like the others.

## v1.0.8 - 2026-12-29

### Fixed

- A `bst://refreshachievements` link on a web page could delete a `.bin` file outside Steam's achievement cache. Only a game's AppID, or `all`, is accepted now.
- You are no longer signed out when the original LuaTools renewed the same session first.
- A `cloud_redirect.dll` is no longer replaced at startup while CloudRedirect is turned off, or when it is another developer's version. Retired versions that are turned on are still updated.

## v1.0.7 - 2026-12-29

### Fixed

- The Steam part of 1.0.6 was refused on a PC that had the original LuaTools before, because the original `dwmapi.dll` was mistaken for a damaged backup.
- "Check for updates" with Steam open no longer closes it: the new Steam DLL waits for your click or for the next time you open Steam.

## v1.0.6 - 2026-12-29

### Added

- `scripts/watch-upstream.sh`: a server of your own can look for new LuaTools and BetterSteamTools versions every hour and start the update bot.

### Fixed

- Steam no longer fails to open with an error about `steamui.dll` when Kaspersky removes our `dwmapi.dll`: the file of the original release, which it accepts, is used instead.
- "Check for updates" in the store says what it found, instead of staying at "Checking…".

## v1.0.5 - 2026-12-26

### Added

- Games with DLC, added or bought, have an "Install DLCs" button in Big Picture, the desktop library, the store and, for added games, the app's Manage page. It appears when a DLC is missing or switched off, and you tick the ones you want.
- DLCs released after you added a game are now noticed, and one button adds them without removing the game.

### Fixed

- An update of the app no longer restarts a Steam that is already open; a new Steam DLL waits for your click or for the next time you open Steam.
- Home shows how many games you have right away, instead of 0 until the list of names is downloaded.
- With a game open, the first-run welcome waits for it to close instead of skipping your choices.
- A DLC the base game already unlocks is reported as included, so it is not added a second time.
- Adding a DLC from its Steam store page now unlocks it instead of ending in "No source available".
- The app no longer closes Steam behind your back while a game is running: it asks you to close the game.
- A download cut off halfway is no longer taken as an installed tool.
- A failed write no longer destroys the game's lua: the old one stays.
- A failed Remove DRM no longer deletes the game's .exe, and it now says it failed.
- A read-only Steam DLL no longer stops the install, and an older or newer version of our DLL is never taken for the official one.
- A launch option you restored no longer comes back when the app is opened again.
- The app's Fixes page lists an applied fix that no source offers any more, so it can still be reverted.
- A game removed before this update no longer shows its manifest-only fix as still applied.
- If the file that stores your original launch options is damaged, they are now recovered from its backup.
- In Steam, an applied fix can still be reverted when its provider is turned off, offline or no longer lists it.
- A fix that only changes the game's lua no longer stays marked as applied after you remove or re-add the game.
- Removing a game while a fix or DLC is still downloading now cancels it, so the game does not come back.
- The daily download counter now shows the right number in Thai, Finnish and Indonesian.
- A damaged or interrupted manifest download is repaired when you add the game again, instead of reporting success and leaving it broken.
- If one Steam DLL is locked during installation, neither is replaced, so Steam is not left with a mixed pair.
- Uninstalling after an update no longer leaves our DLLs behind in Steam.
- If restoring the original launch options fails, the saved originals are kept so you can try again.
- A damaged build index is now recovered from its backup, so your saved builds and presets are no longer lost.
- Opening the app without internet, or while the login server is failing, no longer signs you out.
- The page of a DLC that the base game already unlocks now says "Included in the base game" instead of offering to add it again.
- Store (Big Picture): an added game keeps its Remove button when the page address changes, such as after following a link to the reviews.
- Big Picture: cancelling an add that had just finished shows Remove right away instead of Add.
- When the app does not answer, our windows in Steam say so and what to do, in your language, instead of showing an internal error.
- Store: a failed Steam restart is now reported instead of doing nothing.
- Big Picture: long button names are no longer cut off (Russian, Ukrainian, Bulgarian, Greek, Polish, Finnish).
- Arabic and Hebrew: punctuation in our windows is on the correct side.
- Big Picture: cancelling right after pressing Add no longer lets the game be added anyway.
- Store: when the source search finds nothing to download, the window says so instead of showing "Checking availability" forever.
- Store: "Failed to start download" now appears in your Steam language.
- Store (Big Picture): the Remove and Restart buttons of an added game come back if Steam redraws that part of the page.
- Store (Big Picture): a failed removal says what failed in your language instead of in English.
- Big Picture: if another message covers the add window (source list or download progress), the add window comes back after you close that message.
- Big Picture: when the highlighted button disappears from the game page, the controller stays on our other buttons.
- Migrating from SteamTools now preserves a newer xinput1_4.dll even if an older backup exists. Uninstall restores the newer file and retains the older copy separately.
- In the store, a failed source selection can be retried. Late removal replies no longer change the controls for a different game.
- Cancelling an add before it reaches the queue or the local cache now prevents that pending operation from installing files later.
- Ryuu stays selectable during temporary source lookup failures in Steam and on desktop when configured. Desktop also respects its primary priority.
- After a cancelled fix, reverting now uses only confirmed changes even if the final record was locked. Files created later are left alone.
- Big Picture keeps focus on the same action when Steam rebuilds the Play button area.
- Manage now closes outdated game details and clears bulk selection when the Steam or plugin folder disappears.
- Closing the store popup during startup now cancels that add in order, and a quick retry waits for the previous cancellation.
- If preferences are locked at startup, a later save now preserves existing choices and unknown fields. Each damaged file is retained separately for recovery.
- Automatic updates now recheck open windows, games and active work immediately before restarting the app.
- A damaged fix download or cancellation during extraction no longer leaves an existing game file empty or partially written.
- Restarting BetterLuaTools with the Big Picture script removed now clears its old controls from open Steam windows.
- Invalid numeric or combined mode names now prompt for a new choice instead of silently selecting a mode during migration.
- Changing games in the desktop library while fixes load no longer opens the previous game's menu.
- Startup now reads the right update setting when TOML section headers have trailing comments, avoiding unnecessary administrator prompts.
- In Steam, a late revert response no longer makes a new fix disappear from progress and cancellation controls.
- If BetterLuaTools is closed in the middle of applying a fix, Revert now restores the files it had already changed.
- Retrying a half-applied fix from Downloads no longer loses the backups of the original game files, and Revert still removes every file the fix added.
- In Big Picture, cancelling a fix that is still starting now works even if you start a fix for another game right after.

## v1.0.4 - 2026-12-26

Bug-fix audit of the fork.

### Coming from the original LuaTools

Installing over it keeps everything: games, disabled games, manifests, pinned versions, applied fixes, settings and your own lua folders. The original stays installed and untouched.

- **BetterLuaTools is now the one that opens with Steam.** Steam's loader only knew the original, so with both installed the original opened, and with only ours nothing did. If both start, ours takes over.
- **`luatools://` links stay with BetterLuaTools.** The original took them back every time Steam opened. A link it receives by mistake is passed on.
- **Your files in `Downloads\LuaTools` are no longer deleted** at every start. Very old versions kept downloads there.
- **Coming from SteamTools**, its loader is moved to the backup. It used to stay in Steam next to ours.
- **Your own lua folders in `opensteamtool.toml` are safe in more cases**: a comma or a `]` in a comment could break the file, and then Steam ignored those folders.
- **The Home page no longer says "No mode selected"** when our DLL is already working in Steam.
- **Uninstalling goes back to the original**: links return to it, a newer official Steam DLL is the one restored, changes you made to `opensteamtool.toml` stay, and with a game open it waits instead of giving up.

### Fixed

- **Installing our Steam DLL failed when the app was started from PowerShell 7**.
- **Saving settings or the download history failed** if an antivirus was holding the file at that moment. It tries again.
- **Doubled brand in the store**: 786 translated strings in `frontend/luatools.js` read "BetterBetterLuaTools". `scripts/check-i18n.py` now fails if it comes back.
- **Re-adding a game could silently pin an old build**: when lua.tools failed and the luavault had no `Default` lua, the first stored variant was used, even a version-pinned `Build` or a preset. Only `Default` is used now, as already documented.
- **Big Picture game page showed "Add" on games already added** until the backend answered. The row now waits for the answer.
- **Big Picture dialogs with a long fix description pushed their buttons off the screen**. The text now scrolls and the buttons stay visible.
- **App window popped up after an automatic update on Steam start**: the silent restart passes `--minimized` again, like upstream.
- **Portuguese text shown to every language**: backend errors for fixes, Ryuu, timeouts and cached adds, plus the "Remove"/"Restart Steam" labels and the controller hint in the Big Picture store, now follow the selected language.
- **"Open game page" navigated Steam again and again**: one click sent up to 4 navigations in Big Picture, and one every ~2 s for 45 s when Big Picture was not open, dragging the user back to the game. It now sends one command, retries only if the page did not open, and stops when the user leaves.
- **Fixes menu depended on both providers**: a slow Ryuu list could keep the whole menu from loading, and lua.tools being down also hid Ryuu's fixes. They load in parallel, Ryuu's part has a 6 s limit, and each one works without the other.
- **Slow reverts and applies were reported as failures** while they were still running. The page now waits for the real result.
- **"Fix" button gave no feedback** while the list was loading. It now shows "Checking availability" with Cancel.
- **Ryuu fix description was always in English**. It now follows Steam's language (30 languages).
- **Only the lua.tools error was shown when Ryuu also failed**, hiding an expired key or Ryuu's own limit. Both are shown.
- **The provider that served an add was only shown in 7 of the 30 languages** in the store popup, and never on the Big Picture game page.
- **LuaTools icon covered the wishlist link** in the Big Picture store. It now takes the first free spot in the header.
- **Two downloads with the same file name could overwrite each other** in the staging folder. Each one has its own folder now.
- **`bst/build-bst-release.ps1` failed on a default Git for Windows checkout** (patch checked out as CRLF), and always built the latest upstream `main`. It normalizes the patch and builds a pinned commit (`-Commit` overrides it).
- **`scripts/Sync-Upstream.ps1` rejected every tag** (invalid `git rev-parse -e`).

- **Removing a game from the store menu could remove another one**: the menu acted on the game it was opened for even after the page had changed. It now checks the page and shows the AppID. A failed removal is no longer reported as done.
- **Store "Add" button could disappear** when Steam redrew the page, or be hidden by a late answer about the previous game.
- **"Check for updates" said "No updates available" when the check had failed.**
- **Typing and Tab were blocked in text fields** of our store dialogs while a controller was connected.
- **Big Picture buttons vanished if the app could not tell whether a game was added**. Fix and Restart now stay available.
- **Closing a Big Picture dialog moved the focus to Play** instead of the button that opened it, and a press made too early swallowed the next one.
- **A fix that failed halfway left the game pinned to the fix's build** without the fix (for example at the daily limit). The previous lua is put back.
- **App state could be lost**: `cache.json` was overwritten after a failed read, and a half-downloaded app list replaced the good one.
- **Resuming a download right after pausing it** could mark it as failed.
- **The app window started partly outside small screens** (1024x768, or a high display scale), cutting off the menu.
- **Our icon never loaded in the store buttons and menu**: the app looked for it in a file that does not exist.
- **Dropping several links** picked by link type instead of the first valid one.
- **An update could restart the app in the middle of a download or install**, or while you were using it, when Steam was opened or "Check for updates" was pressed in Steam. It now waits, and asks if the window is open. An update that fails no longer restarts the app over and over.
- **A plugin update could close Steam by itself**. It now asks first.
- **A fix could be reported as applied before its files were in place**, and applied or reverted twice in that moment.
- **lua.tools fixes missing from the menu when their server was slow**: each retry started over and none could finish. Retries now share one request, and a list already on screen stays if the server stops answering.
- **A game removed while it was still being added could come back.**
- **Games removed inside Steam stayed in the app's lists** until the next refresh, and games removed in the app stayed in Steam's "recently added" list.
- **Steam's own icon bar could disappear from the desktop library** after an app update, and a new version of the Fix button only appeared after restarting Steam.
- **The store menu could act on the last game visited** instead of the one on screen, and a late answer could show another game's state.
- **Tab got stuck in store dialogs** in Big Picture.
- **The game library could stop loading names and covers until a restart** after a failed or limited lookup. A damaged file no longer blocks a game for good, and the name list is asked for again when it fails.
- **Add page showed the result of an earlier search** when two overlapped.
- **`luatools://` links could be lost** when several were opened together or while the app was starting. Links with an impossible AppID are ignored.
- **Closing the app left downloads running or without a record**. They now stop properly and appear as interrupted. A restart from Settings waits for the old copy to finish.
- **Download history could show a size smaller than the real one.**
- **The "restart Steam" message could vanish without an answer**, or be answered twice.
- **The page behind the welcome screen could be used with the keyboard.**
- **Big Picture game page buttons** had their text off center and touched the Play button.
- **Steam could come back in desktop mode instead of Big Picture** after our files were installed or removed.
- **Ryuu's name in the list of sources was in English in every language.**
- **With two Steam folders, or Steam moved, the Steam files could be patched or restored in the wrong one.**

### Security

- **The Ryuu key is stored encrypted**, readable only by your Windows user. An existing key is converted on the first start, in the backup copy too. After going back to an older version, the key has to be typed again.

### Added

- **Fix button in the desktop library**, beside the gear on the game page. Same menu as in Big Picture.
- **Ryuu's fixes in the app's Fixes page**. Ryuu's "Online" fixes appear under the Online Fix filter.
- The fix picker shows the kind of each fix (Online Fix, Bypass...), one per line, so long names are not cut off.
- **Steam update watch**: the app says when the installed Steam version is not supported yet, and when a restart will bring the added games back.
- **Updates reach an app that is left open**: it looks for a new version every two hours and restarts by itself when the window is hidden, nothing is downloading and no game is running. If the update brings a new Steam DLL, Steam is not closed: a message offers it, or it is done the next time Steam opens.
- **Upstream bot** (`.github/workflows/upstream-bot.yml`): when LuaTools or BetterSteamTools release a version, it is merged, tested on a clean Windows with Steam and released here automatically.

### Changed

- `scripts/New-VelopackRelease.ps1` requires `-Version` (the old default would have repacked 1.0.1).
- CI: the inherited `release.yml` was removed, because it would have published a package without the `btl` payload to the feed installed copies update from. `ci.yml` runs the tests, and the translation check now runs on pushes to `betterluatools`.

## v1.0.1 - 2026-12-26

Compatibility with future LuaTools updates (modifications always prevail).

### Added / Changed

- **Self-update from the fork feed**: because BetterLuaTools is its own Velopack package (`packId BetterLuaTools`, separate from official `%LOCALAPPDATA%\LuaTools`), the Steam-open update flow (`RunUpdateFlowAsync`) again updates the app from `brafLake/BetterLuaTools` releases before the plugin check. Every release ships the patched app + `btl` payload, so updates preserve all modifications while bringing upstream compatibility. Portable/dev builds report `NotInstalled` and skip safely.
- **Forward-compatible settings**: `AppSettings` uses `[JsonExtensionData]` so unknown fields written by newer official LuaTools versions sharing `%APPDATA%\LuaToolsGui\settings.json` are kept when BetterLuaTools saves.
- **Official updates cannot override the mods at runtime**: official LuaTools updates touch only their own package; `bpm-mod` is re-deployed every launch and wins over `plugin` files; Steam's BST DLLs/TOML are hash-checked each launch and re-patched by `patch-steam.ps1` if an official LuaTools/BetterSteamTools/Steam update replaced them; `UnlockerService` treats the patched `v1.1.1-btl` build as current and never offers/downloads the official BetterSteamTools update (`InstallAsync(Bst)` is a safe no-op when our DLLs are installed).
- **Maintainer sync helper**: `scripts/Sync-Upstream.ps1` fetches upstream tags, backs up the branch, rebases onto the new LuaTools tag and runs C# tests + JS syntax checks; `doc/BUILD.md` section 7 documents the release steps and the guarantees above.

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
- **Packaging (same style as the official LuaTools v1.3.4 release)**: built with Velopack 1.2.0 (`scripts/New-VelopackRelease.ps1` + `packaging/`): `BetterLuaTools-win-Setup.exe` (one-click, no wizard, per-user install under `%LOCALAPPDATA%\BetterLuaTools`, Desktop + Start Menu shortcuts, Apps & Features entry, boots the .NET 8 Desktop Runtime when missing) and `BetterLuaTools-win-Portable.zip` (portable option, extract and run `BetterLuaTools.exe`), plus `BetterLuaTools-1.0.0-full.nupkg`, `RELEASES`, `releases.win.json`. The package carries our app plus a `btl\` payload (frontends, patched BST DLLs, helper scripts, licenses). On startup `BetterLuaToolsBootstrap` deploys the `bpm-mod` frontends, stops another LuaTools install running from a different folder, and runs `btl\patch-steam.ps1` elevated once (UAC) when Steam's `OpenSteamTool.dll`/`dwmapi.dll` or `opensteamtool.toml` are not patched - backing up originals (or recording absent ones), preserving the Steam launch mode, deferring while a game runs and remembering a declined UAC for 12 h. The Velopack uninstall hook (`OnBeforeUninstallFastCallback`) removes the frontends and launches `btl\restore-steam.ps1` elevated/detached to restore/remove the Steam files and relaunch Steam. Manual update checks point at the fork's Velopack release feed; background auto-update stays off.
- **Ryuu's Manifest optional provider (fallback / alternative server + fixes)**: Settings section with auth_key (never logged), "Connect with Discord" link (`generator.ryuu.lol/login?next=/api`), and provider mode (lua.tools first with Ryuu fallback [default], Ryuu first, or never use). Lua downloads fall back to (or prefer) `GET generator.ryuu.lol/api/download/{appid}?file_type=manifest` with `X-Auth-Key` (on 404 asks for generation once via `/request?appid=` and retries): the ZIP contains `<appid>.lua` with active `setManifestid` pins plus the `.manifest` files and installs through `LuaInstaller.InstallZip`. When lua.tools fails and the local luavault already has a copy, that copy is used first. The add picker shows Ryuu as available when configured, moves it first in "Ryuu first" mode, and the add status says `via Ryuu's Manifest` when the fallback served it. With the key configured, **Ryuu's fixes** (`generator.ryuu.lol/files/fixes.json`, public list) are appended to the Big Picture fixes list for installed games as `ryuu:<filename>` entries, downloaded from `/fixes/<file>.zip` with the key, cached in `fixcache`, applied/reverted by the existing `ApplyDenuvoFix`/`RevertDenuvoFix` pipeline. Ryuu's free tier (50 downloads/day) and terms apply; lua.tools quota is untouched.
- **Localization and UI polish**: every BPM balloon/modal string (`luatools-bpm.js`) and the store popup's custom strings (`luatools.js`) are localized for all 30 Steam languages from the **actual Steam language** (`HKCU\Software\Valve\Steam\Language`, injected into CEF as `window.__LuaToolsSteamLang`; no longer Portuguese/English only). The Ryuu's Manifest section in Settings sits right below Account with the title `Ryuu's Manifest (+50 free downloads/day · optional fallback)`; a one-time first-run popup (`RyuuIntroDialog`, remembered via `Settings.RyuuIntroSeen`) explains how to connect Discord, copy the auth_key and choose the provider mode; the BPM fix picker/details label entries as **LuaTools Fix** or **Ryuu's Manifest Fix** (`provider` field in `/fixes/{appid}`); the app brand in the title bar, tray, balloons and `Strings*.resx` values is **BetterLuaTools**. The official BetterSteamTools update prompt is suppressed (`UnlockerService` treats the patched v1.1.1-btl build as current and never downloads the official release over it).
- **Updates & future LuaTools compatibility**: the Velopack app auto-updates from this fork's release feed (`UpdateService` + `AppConfig.GithubReleasesRepos = brafLake/BetterLuaTools`; automatic on Steam-open `--tray-locked` launches, manual in Settings - safe because each release ships BetterLuaTools itself), startup bootstrap re-deploys `bpm-mod` and re-applies the Steam patch on any hash/TOML mismatch, official BetterSteamTools updates are never offered or downloaded over the patched `v1.1.1-btl` DLLs, and unknown `settings.json` fields from newer official LuaTools builds are preserved via `[JsonExtensionData]`. Maintainer helper `scripts/Sync-Upstream.ps1` fetches upstream tags, backs up the branch, rebases the fork onto the new LuaTools tag and runs tests; docs/BUILD.md describes the release steps.
- **Fixed during live testing**: the first Ryuu fallback used the bare `?file_type=lua` response (commented manifest pins, no manifests), so GTA Vice City DE installed only the 283 MB shared redistributable depot and failed to launch with a missing executable. The fallback now installs Ryuu's `?file_type=manifest` ZIP; GTA Vice City DE installed both depots (9.68 GB) and the Ryuu fix (`GTA VICE DE.zip`) applied and launched.
- **Build tooling**: `bst/build-bst-release.ps1` rewritten (git arg arrays + exit checks, vcvars environment captured directly, no `.bat`, VS-bundled CMake/Ninja, `-KeepBuild`, `-WorkDir`, `-Logging`); `scripts/New-VelopackRelease.ps1` (publish + stage `btl` payload + `vpk pack` to `dist\`); old Inno Setup / `install.ps1` / `uninstall.ps1` / `Test-InstallScripts.ps1` removed.
- **Documentation**: bilingual/multilingual READMEs (`README.md` English, `README.pt-BR.md`, `README.es.md`, `README.zh-CN.md`, `README.ru.md`) and English docs in `doc/` (architecture, install, build, audit).

### Fixed (audit summary)

- Chained fix apply (manifest before fix files); `hasFix` fixes require the installed game; revert serialized with installs and refused while active; no record/index when 0 files applied; manifest-only fixes report `applied`; fixes API errors distinct from "no fixes"; zip sniffing instead of extension; zip hardening (`.luatools-fix/` entries, size caps); dedupe key and fixcache include the appid; cancel during install interrupts.
- `DownloadItem` immutable snapshots; HTTP timeouts no longer treated as user cancel (fallbacks run); `AuthException` user message.
- Add pipeline: locked state transitions, Hubcap timeouts, atomic Pick, vault fallback only `Default` with post-install bookkeeping, state-based `installed`, cancelled adds never fall back, `/remove` cancels adds, `CheckSourcesAsync` errors on non-2xx, `LoadedAppIds` locking, shard invalidation pending retries.
- Frontends: RPC timeouts, per-appid fix flows, cache kept on invalid fix responses, cancel confirms real state, progress modal safe defaults, polling error counters, add lost-state detection, row mounted after presence + focus preservation, store popup state cleanup, open-page feedback/translations, markdown stripping, `Tfmt` `$` safety, single overlay highlight.
- BetterSteamTools: LuaConfig and package-0 locking, snapshot overrides, removal/restore/touch ordering, restore keeps flags and requeues, one-shot license refresh fallback (no loop), callback size guard, `PicsDiag` off, token never logged, bit test for uninstalled, snapshot before `RepeatedFieldUint32_Add`, overflow-safe root ids, `|=` flag restore, residual reeval counters, requeue additions, `pOwn` null check, guard after manifest overrides.
- Installer scripts (pre-Velopack, kept as regression notes for the helper scripts): TOML editor edge cases (commented keys, mixed sections, LF/CRLF, `[Update]`, header comment, missing `enabled` key, generated-from-scratch removal), `-SteamDir` validation before side effects, read-only TOML, missing-original handling (absent markers), Steam launch-mode preservation, backups outside the Velopack install dir.

### Verified live (Steam Big Picture, December 2026 build 1797911173)

- Hot remove (Hollow Knight) with the new dialog, hot re-add through the BPM store popup with luavault fallback, ownership flags restored, game page opened automatically.
- Ryuu fallback: GTA Vice City DE (1546990) installed both depots from Ryuu's `file_type=manifest` ZIP (9.3 GB, `PlayGTAViceCity.exe` present), Ryuu fix `GTA VICE DE.zip` downloaded with the user's auth_key, applied and the game launched.
- Velopack release: Setup.exe installed to a temp folder with `--silent --installto` (no wizard, per-user layout, `--veloapp-install` hook, Desktop/Start Menu shortcuts, HKCU Apps & Features entry), Setup.exe/Portable.zip served with the same CLI and layout as official LuaTools; portable zip carries the `BetterLuaTools.exe` entry stub and `.portable` marker.
- Fix flow (How to Fish): fresh list, details modal, progress modal defaults (Hide / Cancel), real quota error alert, no fake applied state.
- HTTP method/CSRF checks (404 on GET `/remove`, 403 on cross-site), `/add-status` completion semantics.
- Test suites: 343 C# tests, JS syntax checks, PowerShell parser checks for the packaging helpers.