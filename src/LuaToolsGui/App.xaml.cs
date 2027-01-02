using System.Windows;
using System.Windows.Threading;
using LuaToolsGui.Models;
using LuaToolsGui.Services;
using LuaToolsGui.ViewModels;
using LuaToolsGui.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace LuaToolsGui;

public partial class App : Application
{
    private readonly IHost _host;

    // True when the app was cold-started solely to run a silent install AND MinimizeToTray is off,
    // which means we auto-exit after the balloon so we don't leave a ghost tray icon behind.
    private bool _exitAfterSilentInstall;

    public App()
    {
        _host = Host.CreateDefaultBuilder()
            .ConfigureServices(services =>
            {
                services.AddSingleton<SettingsService>();
                services.AddSingleton<CacheService>();
                services.AddSingleton<SteamService>();
                services.AddSingleton<SteamAppListCache>();
                services.AddSingleton<SteamAppInfoCache>();
                services.AddSingleton<CoverCache>();
                services.AddSingleton<ToastService>();
                services.AddSingleton<SteamDepotInfo>();
                services.AddSingleton<LuaVault>();
                services.AddSingleton<LuaGameList>();
                services.AddSingleton<Services.AppInfo.LaunchModStore>();
                services.AddSingleton<Services.AppInfo.LaunchOptionsService>();
                services.AddSingleton<LuaInstaller>();
                services.AddSingleton<SteamLibraryService>();
                services.AddSingleton<DonateKeysService>();
                services.AddSingleton<AnalyticsService>();
                services.AddSingleton<GithubProxy>();
                services.AddSingleton<HardwareAppIdService>();
                services.AddSingleton<SteamlessService>();
                services.AddSingleton<SteamAutoCrackService>();
                services.AddSingleton<CloudRedirectService>();
                services.AddSingleton<DepotDownloaderService>();
                services.AddSingleton<DepotCacheMigrationService>();
                services.AddSingleton<AppliedFixIndexService>();
                services.AddSingleton<SteamCompatibilityService>();
                services.AddSingleton<Services.GameData.StatsHelperClient>();
                services.AddSingleton<Services.GameData.GameStatsService>();
                services.AddSingleton<Services.GameData.PlaytimeService>();
                services.AddSingleton<Services.GameData.AchievementIconCache>();
                services.AddSingleton<UnlockerService>();
                services.AddSingleton<PluginInstallerService>();
                services.AddTransient<DropInstallViewModel>(); // one per page (Home, Add)
                services.AddSingleton<AuthService>();
                services.AddSingleton<LuaToolsApiClient>();
                services.AddSingleton<OnlineFixSite>();
                services.AddSingleton<BetterOnlineFix>();
                services.AddSingleton<HubcapService>();
                services.AddSingleton<UpdateService>();
                services.AddSingleton<AppUpdateWatcher>();
                // Central download queue. Singleton + hosted service (same pattern as HttpServerService
                // below): the hosted lifetime runs the scheduler pump, and view models resolve the same
                // instance to enqueue and observe.
                services.AddSingleton<Services.Downloads.DownloadQueue>();
                services.AddHostedService(sp => sp.GetRequiredService<Services.Downloads.DownloadQueue>());
                services.AddSingleton<Services.Downloads.ManifestJobFactory>();
                // Hook loader infrastructure
                services.AddSingleton<PluginAddService>();
                services.AddSingleton<DlcUpdateService>();
                services.AddSingleton<HttpServerService>();
                services.AddHostedService(sp => sp.GetRequiredService<HttpServerService>());
                // Also resolvable as a plain singleton (not just IHostedService) so PluginInstallerService
                // can call ReloadPluginFilesAsync() after install/uninstall. Same pattern as HttpServerService.
                services.AddSingleton<CefInjectorService>();
                services.AddHostedService(sp => sp.GetRequiredService<CefInjectorService>());
                services.AddSingleton<DownloadViewModel>();
                services.AddSingleton<SettingsViewModel>();
                services.AddSingleton<ManageViewModel>();
                services.AddSingleton<BuildsViewModel>();
                services.AddTransient<LaunchOptionsViewModel>(); // one per dialog
                services.AddSingleton<HomeViewModel>();
                services.AddSingleton<ModeViewModel>();
                services.AddSingleton<FixesViewModel>();
                services.AddSingleton<GameToolsViewModel>();
                services.AddSingleton<DownloadsViewModel>();
                services.AddSingleton<PluginViewModel>();
                services.AddSingleton<OnboardingViewModel>();
                services.AddSingleton<MainViewModel>();
                // Pages resolved by NavigationView via the DI service provider.
                services.AddSingleton<HomeView>();
                services.AddSingleton<DownloadView>();
                services.AddSingleton<DownloadsView>();
                services.AddSingleton<ManageView>();
                services.AddSingleton<BuildsView>();
                services.AddSingleton<ModeView>();
                services.AddSingleton<FixesView>();
                services.AddSingleton<PluginView>();
                services.AddSingleton<SettingsView>();
                services.AddSingleton<MainWindow>();
            })
            .Build();
    }

    private UpdateService Updates => _host.Services.GetRequiredService<UpdateService>();

    // Guards RunUpdateFlowAsync so overlapping triggers (startup + the re-poke a DLL/Steam restart causes)
    // never run it concurrently. A second caller drops out immediately.
    private readonly System.Threading.SemaphoreSlim _updateFlowGate = new(1, 1);
    private bool _dllUpdateOffered;

    /// <summary>What a restart nobody asked for would interrupt right now. Dispatcher thread only.</summary>
    private AppUpdateWatcher.Situation LookAround()
    {
        var window = _host.Services.GetRequiredService<MainWindow>();
        return new(
            WindowOpen: window.IsVisible && window.WindowState != WindowState.Minimized,
            Busy: _host.Services.GetRequiredService<Services.Downloads.DownloadQueue>().HasWork
                || _host.Services.GetRequiredService<PluginInstallerService>().IsWorking
                || _host.Services.GetRequiredService<UnlockerService>().IsWorking,
            GameRunning: AppUpdateWatcher.GameRunning());
    }

    /// <summary>Close properly (see OnExit) and come back as the new version. Dispatcher thread only.</summary>
    private void RestartIntoUpdate(params string[] args)
    {
        if (Updates.PrepareRestart(args)) Quit();
    }

    /// <summary>Automatic restarts recheck state on the dispatcher immediately before closing.</summary>
    private bool RestartIntoUpdateIfIdle(bool includeUpdateFlow, params string[] args) =>
        AppUpdateWatcher.TryRestartIfIdle(
            () =>
            {
                var now = LookAround();
                return now with { Busy = now.Busy || (includeUpdateFlow && _updateFlowGate.CurrentCount == 0) };
            },
            work => Dispatcher.Invoke(work),
            () => RestartIntoUpdate(args));

    private void Quit()
    {
        _host.Services.GetRequiredService<MainWindow>().PrepareToExit();
        Shutdown();
    }

    /// <summary>An install that had already started runs to its end and writes the lua of the game just removed.
    /// Take it out again, unless the game was added anew meanwhile.</summary>
    internal static async Task RemoveAgainAsync(LuaInstaller installer, Services.Downloads.DownloadQueue queue,
        long appId, IReadOnlyList<Services.Downloads.DownloadItem> stopped)
    {
        try
        {
            await Task.WhenAll(stopped.Select(i => i.Completion));
            if (stopped.Any(i => i.Status == Services.Downloads.DownloadStatus.Completed) && !queue.HasActiveWriter(appId))
                installer.Remove(appId);
        }
        catch { /* the file is in use: it is on the Manage page, to be removed again */ }
    }

    /// <summary>Move an upstream CloudRedirect install onto the fork and an OST install onto BST (see
    /// <see cref="UnlockerService.MigrateLegacyCloudRedirectAsync"/> and
    /// <see cref="UnlockerService.MigrateLegacyOstAsync"/>). Silent, off the UI thread, and must never
    /// block startup; a failure is retried next launch.</summary>
    private async Task MigrateLegacyInstallsAsync()
    {
        try
        {
            var unlocker = _host.Services.GetRequiredService<UnlockerService>();
            await Task.Run(() => unlocker.MigrateLegacyOstAsync());
            await Task.Run(() => unlocker.MigrateLegacyCloudRedirectAsync());
        }
        catch
        {
            // Offline / GitHub unreachable / Steam path missing: nothing to do until next startup.
        }
    }

    /// <summary>
    /// Warn when Steam has overwritten launch options we'd applied, and offer to put them back.
    ///
    /// <para>
    /// Steam rebuilds appinfo.vdf from PICS on login, app updates and store browsing. It did so twice
    /// while this feature was being written, so an applied edit is not permanent. Re-applying is offered
    /// but never automatic: it closes Steam, which is not something to do behind the user's back at
    /// startup. Costs nothing when no launch options have been edited (the store short-circuits on empty).
    /// </para>
    /// </summary>
    private async Task CheckLaunchOptionDriftAsync()
    {
        try
        {
            var launch = _host.Services.GetRequiredService<Services.AppInfo.LaunchOptionsService>();
            if (launch.Store.IsEmpty) return;

            // Indexing the ~373 MB cache takes a couple of seconds, never on the UI thread.
            var drifted = await Task.Run(launch.FindDrifted);
            if (drifted.Count == 0) return;

            var toast = _host.Services.GetRequiredService<ToastService>();
            Dispatcher.Invoke(() => toast.ShowAction(
                LuaToolsGui.Resources.Strings.Launch_Drift_Title,
                string.Format(LuaToolsGui.Resources.Strings.Launch_Drift_Body, drifted.Count),
                LuaToolsGui.Resources.Strings.Launch_Drift_Action,
                () => _ = ReapplyDriftedAsync(launch, drifted, toast)));
        }
        catch
        {
            // Cache locked/unreadable: nothing actionable, and this must never block startup.
        }
    }

    /// <summary>
    /// The drift notice's "Re-apply" button: confirm, then write the staged edits back into appinfo.
    ///
    /// <para>
    /// The write runs OFF the UI thread. Unlike the launch-options dialog (which is modal, so its own
    /// synchronous apply merely blocks a window that's already blocking), this fires with the main window
    /// live, and <c>Apply</c> indexes a ~373 MB file, copies a backup and rewrites it. On the UI thread
    /// that's a multi-second freeze of the whole app.
    /// </para>
    /// </summary>
    private static async Task ReapplyDriftedAsync(
        Services.AppInfo.LaunchOptionsService launch, IReadOnlyList<int> drifted, ToastService toast)
    {
        // Same wording as the dialog's own prompt: closing Steam should never read as a different
        // decision depending on where it was triggered from.
        if (MessageBox.Show(
                LuaToolsGui.Resources.Strings.Launch_ApplyNow_Body,
                LuaToolsGui.Resources.Strings.Launch_ApplyNow_Title,
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            return;

        var result = await Task.Run(() => launch.Reapply(drifted));

        if (result.Ok)
            toast.Show(LuaToolsGui.Resources.Strings.Launch_Title,
                result.SteamWasRunning
                    ? LuaToolsGui.Resources.Strings.Launch_Applied_Restarted
                    : LuaToolsGui.Resources.Strings.Launch_Applied);
        else
            toast.Show(LuaToolsGui.Resources.Strings.Launch_Title,
                string.Format(LuaToolsGui.Resources.Strings.Launch_ApplyFailed, result.Error), error: true);
    }

    /// <summary>Set by OnStartup to <see cref="RunUpdateFlowAsync"/> so non-UI callers (e.g. the
    /// /check-updates HTTP handler) can run the exact same update flow instead of a divergent one.</summary>
    internal static Func<Task>? RunUpdateFlow;

    /// <summary>The Steam-open update flow (fully silent): update the APP first, unconditionally, before
    /// ever touching the plugin. Then, once the running app is guaranteed current, check/apply a plugin
    /// update against it. Called on a loader (--tray-locked) launch and on the Steam-open re-check poke;
    /// safe to call repeatedly.
    /// <para>
    /// App-before-plugin is load-bearing, not just tidy ordering: the app and plugin are NOT independently
    /// safe to update out of order whenever a plugin release changes something the app's own compiled code
    /// depends on (e.g. <see cref="Services.CefInjectorService"/>'s CDP port is a compile-time constant.
    /// An old app build talking to a freshly-updated plugin that moved the port simply can't connect, and
    /// won't self-heal until the app itself happens to update, which is not guaranteed to land in the same
    /// pass: the app and plugin ship from separate repos on separate cadences, so one can succeed while the
    /// other fails/lags). Restarting into the latest app FIRST, before it goes anywhere near a plugin
    /// update, means whatever the plugin changes is always applied by a process that already understands
    /// it.
    /// </para></summary>
    private async Task RunUpdateFlowAsync()
    {
        if (!_updateFlowGate.Wait(0)) return; // another run already in progress
        try
        {
            // 1) App update from THIS fork's Velopack feed (AppConfig.GithubReleasesRepos). Packaged releases
            //    ship BetterLuaTools itself (patched LuaTools + btl payload), so updating keeps our
            //    modifications; app-before-plugin ordering still applies. The portable zip updates the
            //    same way; dev builds report NotInstalled and simply continue to the plugin check below.
            try
            {
                var appUpdate = await Updates.CheckAndStageAsync();
                if (appUpdate == UpdateCheckResult.Ready && !Updates.StagedVersionFailed)
                {
                    // Nobody asked for this restart. Come back hidden in the tray instead of popping the
                    // window over the Steam that is just opening, and never cut off a download, an install
                    // or somebody using the window: the watcher takes over and waits or asks.
                    if (!RestartIntoUpdateIfIdle(false, "--minimized", "--tray-locked"))
                        _host.Services.GetRequiredService<AppUpdateWatcher>().Hurry();
                    return; // the plugin waits for the new version, see above
                }
            }
            catch { /* offline / feed error: keep running the current app */ }

            // The DLL of an update that arrived in the background waits for Steam to be opened again. This
            // flow also runs with a Steam that never closed, and that one must not be restarted.
            if (BetterLuaToolsBootstrap.SteamPatchPending && BetterLuaToolsBootstrap.SteamJustOpened())
                await Task.Run(() => BetterLuaToolsBootstrap.ApplyPendingSteamPatch(askedByUser: false));

            // 2) No app update pending: safe to check/apply a plugin update against this (already-current) app.
            try
            {
                var installer = _host.Services.GetRequiredService<PluginInstallerService>();
                await installer.AutoUpdateAsync();
                if (installer.DllUpdatePending && !_dllUpdateOffered)
                {
                    _dllUpdateOffered = true;
                    var window = _host.Services.GetRequiredService<MainWindow>();
                    Dispatcher.Invoke(() => OfferSteamRestart(window, async () =>
                    {
                        var (ok, error) = await installer.InstallAsync(progress: null);
                        if (!ok) Dispatcher.Invoke(() => window.ShowInstallNotification(error ?? "", error: true));
                    }));
                }
            }
            catch { /* offline / install error. Retry next Steam-open */ }
        }
        finally { _updateFlowGate.Release(); }
    }

    /// <summary>The balloon that finishes an update by restarting Steam. With a game open a click says so and
    /// keeps the offer, instead of doing nothing.</summary>
    private void OfferSteamRestart(MainWindow window, Func<Task> finish)
    {
        void Click()
        {
            if (SteamService.IsSteamRunning() && AppUpdateWatcher.GameRunning())
                window.ShowInstallNotification(LuaToolsGui.Resources.Strings.Steam_GameRunning, error: true, Click);
            else _ = Task.Run(finish);
        }
        window.ShowInstallNotification(LuaToolsGui.Resources.Strings.Update_SteamPending, error: false, Click);
    }

    /// <summary>Windows asked for permission and the answer was no: say what is missing because of it, with a
    /// button to be asked again.</summary>
    private void OfferPermission(MainWindow window)
    {
        void Retry()
        {
            if (SteamService.IsSteamRunning() && AppUpdateWatcher.GameRunning()) Show(LuaToolsGui.Resources.Strings.Steam_GameRunning);
            else _ = Task.Run(() => BetterLuaToolsBootstrap.ApplyPendingSteamPatch(askedByUser: true));
        }
        void Show(string text)
        {
            if (window.IsVisible)
                _host.Services.GetRequiredService<ToastService>().ShowAction(
                    "BetterLuaTools", text, LuaToolsGui.Resources.Strings.Downloads_Action_Retry, Retry, error: true);
            else window.ShowInstallNotification(text, error: true, Retry);
        }
        Show(LuaToolsGui.Resources.Strings.Steam_PermissionDeclined);
    }

    /// <summary>Set once startup is far enough to open links. Returns false when none was waiting.</summary>
    private Func<bool>? OpenPendingLinks;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Point the shared HTTP handler at the DNS setting before anything makes a request. It calls
        // this per connection rather than reading it now, so the order is not load-bearing — but doing
        // it first means the very first call of the session already honours the user's choice.
        var dnsSettings = _host.Services.GetRequiredService<SettingsService>();
        AppHttp.ModeProvider = () => dnsSettings.DnsMode;

        // Sweep the %TEMP% staging folder: a crash mid-download, or an overwrite confirm the user never
        // answered, leaves a staged zip nobody will ever delete. The Downloads\LuaTools folder that very old
        // versions used is left alone: it is the person's folder, and their luas and manifests may be in it.
        _ = System.Threading.Tasks.Task.Run(Services.Downloads.HttpFileDownloader.SweepStale);

        await _host.StartAsync();

        // Rewrite any pre-3-mode SelectedMode BEFORE anything reads it. UnlockerService.SelectedMode
        // would otherwise parse a legacy value to null and quietly present an unconfigured app. Users
        // whose mode was retired outright (SteamTools, the CloudRedirect fix) have no mode now, so
        // onboarding is forced back open: OnboardingComplete is a permanent flag that every existing
        // user already has set, and clearing SelectedMode alone would leave them with no mode AND no
        // overlay explaining why.
        var startupSettings = _host.Services.GetRequiredService<SettingsService>();
        var startupCache = _host.Services.GetRequiredService<CacheService>();
        bool wasOst = startupSettings.SelectedMode == "Ost";
        if (ModeMigration.Apply(startupSettings))
            startupCache.OnboardingComplete = false;
        // The mode now says Bst but OST's files are still in the Steam root; MigrateLegacyOstAsync swaps them.
        if (wasOst) startupCache.OstMigrationPending = true;

        // Point BST at config/stplug-in so lua writes hot-reload. Must run AFTER the migration
        // above, which is what makes SelectedMode parse. The app no longer tells anyone to restart
        // Steam for a lua change, so this registration is what makes that promise true — and it
        // previously only ever ran during a mode install through this app.
        _host.Services.GetRequiredService<UnlockerService>().EnsureLuaPathRegistered();

        var main = _host.Services.GetRequiredService<MainViewModel>();
        var settingsVm = _host.Services.GetRequiredService<SettingsViewModel>();

        // Changing the language needs a relaunch (x:Static resources resolve at parse time).
        settingsVm.RequestRestart = RelaunchApp;

        var window = _host.Services.GetRequiredService<MainWindow>();

        // Turning off "Minimize to tray" while hidden in the tray → bring the window back.
        settingsVm.RequestShowWindow = () => Dispatcher.Invoke(window.RestoreFromTray);

        // Relaunching the app (single-instance) signals this event → surface the existing window.
        // AutoReset + executeOnlyOnce:false so it keeps firing for every relaunch.
        if (Program.ShowWindowSignal is not null)
            System.Threading.ThreadPool.RegisterWaitForSingleObject(
                Program.ShowWindowSignal,
                (_, _) =>
                {
                    ProtocolService.Register();
                    // The original LuaTools, started for a link, asks for the window this way.
                    Dispatcher.Invoke(() =>
                    {
                        if (OpenPendingLinks is not { } open || !open()) window.RestoreFromTray();
                    });
                },
                null, System.Threading.Timeout.Infinite, executeOnlyOnce: false);


        // A --tray-locked relaunch (the loader) signals this → enable close-to-tray for the session even if
        // this instance was started without the flag. Idempotent; keeps firing for every relaunch.
        if (Program.EnableTrayLockSignal is not null)
            System.Threading.ThreadPool.RegisterWaitForSingleObject(
                Program.EnableTrayLockSignal,
                (_, _) =>
                {
                    Program.SessionTrayLock = true;
                    ProtocolService.Register(); // it may have been the original that Steam started
                },
                null, System.Threading.Timeout.Infinite, executeOnlyOnce: false);

        // A --tray-locked relaunch (the loader on Steam-open) signals this → re-run the update flow so an
        // already-running app still updates when the user opens Steam. Guarded internally against overlap.
        if (Program.RecheckUpdatesSignal is not null)
            System.Threading.ThreadPool.RegisterWaitForSingleObject(
                Program.RecheckUpdatesSignal,
                (_, _) =>
                {
                    _ = RunUpdateFlowAsync();
                    _ = Task.Run(() => _host.Services.GetRequiredService<Services.Downloads.ManifestJobFactory>().SyncFixLanguagesAsync());
                },
                null, System.Threading.Timeout.Infinite, executeOnlyOnce: false);

        // Expose the same flow to non-UI callers (the /check-updates HTTP handler).
        RunUpdateFlow = RunUpdateFlowAsync;

        // Settings' own "Sign in with Discord" button → browser OAuth (unchanged).
        settingsVm.RequestSignIn = () => main.SignInCommand.ExecuteAsync(null);

        // Guests hitting a protected action on other pages → navigate to Settings with context banner.
        Func<Task> navigateToSignIn = () =>
        {
            Dispatcher.Invoke(() =>
            {
                settingsVm.LoginRequiredMessage = LuaToolsGui.Resources.Strings.Settings_LoginRequired;
                window.NavigateToSettings();
            });
            return Task.CompletedTask;
        };
        _host.Services.GetRequiredService<DownloadViewModel>().RequestSignIn = navigateToSignIn;
        _host.Services.GetRequiredService<FixesViewModel>().RequestSignIn = navigateToSignIn;
        var toast = _host.Services.GetRequiredService<ToastService>();
        toast.Attach(window.RootSnackbar); // wire the presenter before anything can raise a toast

        // Language changed → persistent toast offering an immediate relaunch.
        settingsVm.RequestRestartPrompt = () => Dispatcher.Invoke(() =>
            toast.ShowAction(
                LuaToolsGui.Resources.Strings.Lang_Changed_Title,
                LuaToolsGui.Resources.Strings.Lang_Changed_Body,
                LuaToolsGui.Resources.Strings.Lang_Changed_Restart,
                () => settingsVm.RequestRestart?.Invoke()));

        // Settings' "Check for updates" found one → offer to restart into it now. Ignoring it is fine:
        // OnExit applies a staged update anyway. Keep --tray-locked if this session was launched that way,
        // but drop --minimized: the user just pressed a button in the window and wants it back.
        settingsVm.RequestUpdateRestartPrompt = () => Dispatcher.Invoke(() =>
            toast.ShowAction(
                LuaToolsGui.Resources.Strings.Settings_Update_ReadyTitle,
                string.Format(LuaToolsGui.Resources.Strings.Settings_Update_Ready, Updates.StagedVersion),
                LuaToolsGui.Resources.Strings.Lang_Changed_Restart,
                () => RestartIntoUpdate(Program.SessionTrayLock ? ["--tray-locked"] : [])));

        // App updates now apply silently via RunUpdateFlowAsync (restart-on-Steam-open, unconditionally
        // and before any plugin update), so no "Restart" prompt toast.
        var download = _host.Services.GetRequiredService<DownloadViewModel>();

        var manage = _host.Services.GetRequiredService<ManageViewModel>();

        // Manage page "Update" → go to the Add page pre-seeded with that appid.
        manage.NavigateToAdd = appId =>
            Dispatcher.Invoke(() => { window.NavigateToAdd(); download.SeedSearch(appId); });

        // Manage flyout "Manage Build" → go to the Builds page with that game selected.
        var builds = _host.Services.GetRequiredService<BuildsViewModel>();
        manage.NavigateToBuilds = appId =>
            Dispatcher.Invoke(() => { window.NavigateToBuilds(); _ = builds.SelectAppAsync(appId); });

        // Manage flyout "Launch options…" and Game tools' Launch options tab → modal editor over Steam's
        // appinfo cache. Owned by whichever window is active, so it stacks over the All overrides list too.
        Action<long, string> openLaunch = (appId, name) => Dispatcher.Invoke(() =>
        {
            var dialog = new LaunchOptionsDialog(
                _host.Services.GetRequiredService<LaunchOptionsViewModel>(), appId, name)
            { Owner = Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? window };
            dialog.ShowDialog();
        });
        manage.OpenLaunchOptions = openLaunch;

        var tools = _host.Services.GetRequiredService<GameToolsViewModel>();
        tools.OpenLaunchOptions = openLaunch;
        tools.OpenAllLaunchOverrides = () => Dispatcher.Invoke(() =>
            new LaunchOverridesDialog(
                _host.Services.GetRequiredService<Services.AppInfo.LaunchOptionsService>(),
                _host.Services.GetRequiredService<SteamAppListCache>(),
                toast,
                openLaunch)
            { Owner = window }.ShowDialog());

        // Steam regenerates appinfo.vdf from PICS, wiping launch edits. Check once at startup and
        // OFFER to re-apply, never silently, since applying closes Steam.
        _ = CheckLaunchOptionDriftAsync();

        // OST is dead, and upstream CloudRedirect builds only update from upstream, which doesn't sync on
        // current Steam.
        _ = MigrateLegacyInstallsAsync();

        // Home "recently added" + Add install banner "Reveal" → go to Manage and open that game's detail.
        Action<long> openInManage = appId =>
            Dispatcher.Invoke(() => { window.NavigateToManage(); _ = manage.OpenDetailForAppIdAsync(appId); });
        var home = _host.Services.GetRequiredService<HomeViewModel>();
        home.NavigateToGame = openInManage;

        // Deliberately NO queue-wide completion toast here. Every entry point already reports its own
        // outcome: Fixes toasts from ManifestJobFactory, the Add page shows its InstallStatus banner, the
        // store plugin has its popup, and a silent install pops a tray balloon. A global toast on top of
        // those double-notified every one of them.

        // The Downloads tab's "Review" button on an item waiting for an overwrite confirmation: the
        // overlay lives on the Add page, so send the user there.
        _host.Services.GetRequiredService<DownloadsViewModel>().RevealItem = _ => window.NavigateToAdd();

        download.NavigateToGame = openInManage;
        builds.NavigateToManage = openInManage; // Builds "Manage" button: the reverse of "Manage Build"
        // Depot download queues one item covering the whole selection; show the user where it went.
        builds.RequestShowDownloads = () => Dispatcher.Invoke(window.NavigateToDownloads);

        // Dragging a SteamDB / Steam store link onto either drop box installs that appid. Routed through
        // HandleProtocolUrl rather than calling ProtocolInstall directly, so a dropped link and
        // luatools://install/<id> are literally the same path and can't drift apart later.
        // DropInstallViewModel is transient, so Home and Add each hold their own instance.
        Func<long, Task> installByAppId = appId =>
        {
            Dispatcher.Invoke(() => HandleProtocolUrl($"luatools://install/{appId}"));
            return Task.CompletedTask;
        };
        home.Drop.InstallByAppId = installByAppId;
        download.Drop.InstallByAppId = installByAppId;

        // Home dashboard cells → section navigation.
        home.NavigateToPlugin = () => Dispatcher.Invoke(window.NavigateToPlugin);
        home.NavigateToManage = () => Dispatcher.Invoke(window.NavigateToManage);
        home.NavigateToSettings = () => Dispatcher.Invoke(window.NavigateToSettings);
        home.NavigateToMode = () => Dispatcher.Invoke(window.NavigateToMode);

        // Onboarding finished applying its actions → refresh the Home dashboard tiles (mode + plugin status).
        main.Onboarding.RefreshHome = () => Dispatcher.Invoke(() => home.LoadAsync());

        // Any game added (plugin store-page button, drag-drop, Add page, Fixes) → refresh the library views
        // live. LuaInstaller.Installed can fire on a background thread (plugin install), so marshal to UI.
        var luaInstaller = _host.Services.GetRequiredService<LuaInstaller>();
        var appInfo = _host.Services.GetRequiredService<SteamAppInfoCache>();
        luaInstaller.Installed += appId => Dispatcher.InvokeAsync(async () =>
        {
            _ = manage.LoadAsync();            // re-scan so Manage updates too if it's the visible page
            _ = builds.LoadAsync();            // a newly installed lua is a new variant in the vault
            await home.RefreshLibraryAsync();  // game appears (its cover may lag for newer titles)

            // Newer titles have no guessable header URL: the classic CDN path 404s and the real header is
            // a content-hashed store_item_assets URL that only comes from appdetails. Warm that game's
            // details at interactive priority (retries past throttling), then refresh again so its cover
            // fills in instead of staying blank until an app restart.
            if (await appInfo.EnsureFullDetailsAsync(appId))
                await home.RefreshLibraryAsync();
        });
        // Removing from the Manage page must also stop the downloads that would bring the game back.
        var downloads = _host.Services.GetRequiredService<Services.Downloads.DownloadQueue>();
        luaInstaller.Removed += appId =>
        {
            var stopped = downloads.CancelLuaWriters(appId);
            if (stopped.Count > 0) _ = Task.Run(() => RemoveAgainAsync(luaInstaller, downloads, appId, stopped));
        };
        // A game removed inside Steam disappears here too. Later, so the Manage page has already dropped the
        // games it removed itself: reading it all again would clear what is selected there.
        bool removalPending = false;
        luaInstaller.Removed += appId => Dispatcher.InvokeAsync(async () =>
        {
            if (manage.Lists(appId)) _ = manage.LoadAsync();
            if (removalPending) return; // one refresh for many
            removalPending = true;
            await Task.Delay(200);
            removalPending = false;
            _ = builds.LoadAsync();
            await home.RefreshLibraryAsync();
        }, System.Windows.Threading.DispatcherPriority.Background);

        // Links to open: the one from the command line (first launch), then any left by instances that
        // exited while this one was still starting. The listener is wired only now, so a link that
        // arrives during startup is handled here, once everything it needs is ready.
        var links = new List<string>();
        if (Program.StartupUrl is { } startupUrl) links.Add(startupUrl);
        links.AddRange(ProtocolService.TakePending());

        // A silent install launch (luatools://install/silent/<id>) runs headless: stay in the tray and
        // never surface the window. The window's Loaded handler (which restores auth) won't fire when we
        // skip Show(), so restore the session explicitly before the install runs.
        bool silentStartup = links.Count > 0
            ? links.All(l => ProtocolService.Parse(l).Silent)
            : Program.StartMinimized;

        // Auto-exit after a silent install only when this was a COLD launch for it (StartupUrl came on the
        // command line, not from an already-running second instance) AND the user doesn't keep a tray app
        // around. Otherwise the app was already living somewhere and must stay.
        _exitAfterSilentInstall = silentStartup
            && Program.StartupUrl is not null
            && !settingsVm.MinimizeToTray;

        if (silentStartup)
        {
            window.StartSilent();
            try { await main.InitializeAsync(); } catch { /* offline → install proceeds as guest */ }
        }
        else
        {
            window.Show();

            // First-run onboarding: show the welcome overlay on a fresh install. Skip it (and mark done)
            // when the user is already set up (a managed mode selected AND the plugin installed), so
            // existing users / dev machines aren't nagged. Marking done here is permanent, so switching
            // mode later never re-triggers onboarding (only ModeMigration ever clears it again).
            var cache = _host.Services.GetRequiredService<CacheService>();
            if (!cache.OnboardingComplete)
            {
                var unlocker = _host.Services.GetRequiredService<UnlockerService>();
                var installer = _host.Services.GetRequiredService<PluginInstallerService>();
                // Custom deliberately doesn't count: a first-run user can't meaningfully choose "I'll
                // manage it myself" before they've been shown what the options are.
                bool configured =
                    unlocker.SelectedMode is UnlockerMode.Bst
                    && installer.IsInstalledLocally();
                if (configured) cache.OnboardingComplete = true;
                else main.Onboarding.IsOpen = true;
            }
        }

        OpenLinks(links);
        // Links left from now on. AutoReset, and set already if one arrived in between.
        if (Program.OpenLinkSignal is not null)
            System.Threading.ThreadPool.RegisterWaitForSingleObject(
                Program.OpenLinkSignal,
                (_, _) => Dispatcher.Invoke(() => OpenPending()),
                null, System.Threading.Timeout.Infinite, executeOnlyOnce: false);
        OpenPendingLinks = OpenPending;

        // False when no link was waiting.
        bool OpenPending()
        {
            var pending = ProtocolService.TakePending();
            // A silent install stays headless: don't surface the window for it.
            if (pending.Any(l => !ProtocolService.Parse(l).Silent))
                window.RestoreFromTray();
            OpenLinks(pending);
            return pending.Count > 0;
        }

        void OpenLinks(IEnumerable<string> urls)
        {
            foreach (string link in urls) HandleProtocolUrl(link);
        }

        // Background, non-blocking Steam-open update flow (app + plugin), but ONLY in the loader context
        // (--tray-locked). A manual / protocol / silent-install launch skips it, so the app never
        // auto-updates or restarts mid-manual-use. It only happens when Steam launches us. (Velopack only
        // updates to a STRICTLY HIGHER version, so every release must bump --packVersion.)
        if (Program.SessionTrayLock)
            _ = RunUpdateFlowAsync();

        // Background, non-blocking key donation (runs only when the setting is on; silent + deduped).
        _ = _host.Services.GetRequiredService<DonateKeysService>().SendPendingKeysIfEnabledAsync();

        // Anonymous app-launch ping (Umami). Fire-and-forget; never blocks.
        _ = _host.Services.GetRequiredService<AnalyticsService>().TrackAppLaunchAsync();

        // Warm the hardware-appid blacklist (refreshes from GitHub if the cache is stale). Fire-and-forget.
        _ = _host.Services.GetRequiredService<HardwareAppIdService>().EnsureFreshAsync();

        // Rescue manifests this app used to write into config\depotcache, which Steam never reads. Silent,
        // idempotent, and costs nothing once the folder is gone. See DepotCacheMigrationService.
        _ = _host.Services.GetRequiredService<DepotCacheMigrationService>().RunAsync();

        // Games with an online fix open in Steam's language. Again whenever Steam opens, see the recheck above.
        _ = Task.Run(() => _host.Services.GetRequiredService<Services.Downloads.ManifestJobFactory>().SyncFixLanguagesAsync());

        _ = Task.Run(BetterOnlineFix.WatchLogAsync);

        // Tell the user when a Steam update is not supported yet, and when it is. See the service.
        var compat = _host.Services.GetRequiredService<SteamCompatibilityService>();
        _ = Task.Run(() => compat.RunAsync(m => Dispatcher.Invoke(() => window.ShowInstallNotification(m, error: false))));

        // Every button in Steam goes through this port. The text is the one for Steam's own port 8080. Before the
        // offer below: only the balloon shown last can be clicked.
        if (_host.Services.GetRequiredService<HttpServerService>().PortTaken)
            window.ShowInstallNotification(
                LuaToolsGui.Resources.Strings.Plugin_Status_Port8080Busy.Replace("8080", "6767"), error: true);

        // This copy was updated in the background and brought a new Steam DLL. Replacing it closes Steam, so
        // that waits for a click here or for the next time Steam opens. The welcome screen does it by itself.
        BetterLuaToolsBootstrap.Declined += () => Dispatcher.Invoke(() => OfferPermission(window));
        if (BetterLuaToolsBootstrap.PermissionDeclined)
        {
            if (!main.Onboarding.IsOpen) OfferPermission(window); // that screen asks for it again
        }
        else if (BetterLuaToolsBootstrap.SteamPatchPending && !main.Onboarding.IsOpen)
            OfferSteamRestart(window, () => Task.Run(() => BetterLuaToolsBootstrap.ApplyPendingSteamPatch(askedByUser: true)));

        var watcher = _host.Services.GetRequiredService<AppUpdateWatcher>();
        _ = Task.Run(() => watcher.RunAsync(
            look: () =>
            {
                var now = Dispatcher.Invoke(LookAround);
                return now with { Busy = now.Busy || _updateFlowGate.CurrentCount == 0 };
            },
            offer: () => settingsVm.RequestUpdateRestartPrompt?.Invoke(),
            restart: () => RestartIntoUpdateIfIdle(true, Program.SessionTrayLock
                ? ["--minimized", "--tray-locked", AppUpdateWatcher.BackgroundArg]
                : ["--minimized", AppUpdateWatcher.BackgroundArg])));
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // If an update was downloaded but not yet applied, stage it for after exit.
        if (Updates.HasStagedUpdate)
            Updates.ApplyOnExit();

        // WPF tears the dispatcher down as soon as this returns, and stopping needs it (the download queue
        // lives on it). An "async void" here returned at its first await, so nothing after that ever ran.
        RunOnThisDispatcher(async () =>
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            await _host.StopAsync(limit.Token);
        });
        try { _host.Dispose(); } catch { /* the process is ending */ }
        base.OnExit(e);
    }

    /// <summary>Wait for async work without blocking the dispatcher it runs on.</summary>
    private static void RunOnThisDispatcher(Func<Task> work)
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        _ = Pump();
        System.Windows.Threading.Dispatcher.PushFrame(frame);

        async Task Pump()
        {
            await System.Windows.Threading.Dispatcher.Yield();
            try { await work(); }
            catch { /* the process is ending */ }
            finally { frame.Continue = false; }
        }
    }

    /// <summary>Relaunch the app (used after a language change). The single-instance mutex is released
    /// only when THIS process exits, which can take a few seconds when a download has to be stopped, so
    /// the new instance is told to wait for it instead of bowing out.</summary>
    private void RelaunchApp()
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (exe is not null)
            {
                var psi = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false };
                psi.ArgumentList.Add(Program.AfterExitArg);
                psi.ArgumentList.Add(Environment.ProcessId.ToString());
                if (Program.SessionTrayLock) psi.ArgumentList.Add("--tray-locked");
                System.Diagnostics.Process.Start(psi)?.Dispose();
            }
        }
        catch { /* if relaunch fails, the user can reopen manually */ }
        finally
        {
            Quit();
        }
    }

    /// <summary>Route a luatools:// protocol URL to the appropriate page and action.</summary>
    private void HandleProtocolUrl(string url)
    {
        var (action, appId, silent) = ProtocolService.Parse(url);
        if (action is null || appId is null) return;

        var window = _host.Services.GetRequiredService<MainWindow>();
        var download = _host.Services.GetRequiredService<DownloadViewModel>();
        var manage = _host.Services.GetRequiredService<ManageViewModel>();
        var fixes = _host.Services.GetRequiredService<FixesViewModel>();
        var settingsVm = _host.Services.GetRequiredService<SettingsViewModel>();

        switch (action)
        {
            case "game":
                window.NavigateToAdd();
                download.SeedSearch(appId.Value);
                break;
            case "install":
                if (silent)
                {
                    // Headless: don't navigate or surface; install in the background, then a tray balloon.
                    _ = download.ProtocolInstall(appId.Value,
                        (msg, error) => Dispatcher.Invoke(() =>
                        {
                            window.ShowInstallNotification(msg, error);
                            // Cold launch + no tray app wanted → exit once the balloon has had time to show.
                            // ProtocolInstall already awaited this item's completion, but the user (or the
                            // store plugin) may have queued more; exiting now would cancel them mid-flight.
                            var queue = _host.Services.GetRequiredService<Services.Downloads.DownloadQueue>();
                            if (_exitAfterSilentInstall && queue.ActiveCount == 0)
                                _ = Task.Delay(6000).ContinueWith(_ => Dispatcher.Invoke(() =>
                                {
                                    // Opened, asked to stay or given more work meanwhile: it is in use.
                                    if (!window.IsVisible && !Program.SessionTrayLock
                                        && !settingsVm.MinimizeToTray && !queue.HasWork) Shutdown();
                                }));
                        }));
                }
                else
                {
                    window.NavigateToAdd();
                    _ = download.ProtocolInstall(appId.Value);
                }
                break;
            case "manage":
                window.NavigateToManage();
                _ = manage.OpenDetailForAppIdAsync(appId.Value);
                break;
            case "fix":
                window.NavigateToFixes();
                _ = fixes.OpenForAppIdAsync(appId.Value);
                break;
        }
    }
}
