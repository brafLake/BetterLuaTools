using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using LuaToolsGui.Models;
using LuaToolsGui.Services.Downloads;

namespace LuaToolsGui.Services;

/// <summary>
/// Headless add pipeline for the Steam store plugin. Mirrors the logic of
/// <c>DownloadViewModel.FetchAsync</c>/<c>DownloadFromSourceAsync</c>. Dynamic sources, synthesized
/// Hubcap/Sadie source, key-gating, usage badges, FastFetch auto-download, but uses only the underlying
/// SERVICES (never the UI view model), so the app window stays silent. The plugin polls state via the
/// HTTP server; when FastFetch is off it picks a source with <see cref="Pick"/>.
/// </summary>
public class PluginAddService(
    LuaToolsApiClient api,
    HubcapService hubcap,
    SettingsService settings,
    AuthService auth,
    DownloadQueue queue,
    ManifestJobFactory jobs,
    LuaVault vault,
    LuaInstaller installer)
{
    private const string HubcapSourceName = "Sadie (Morrenus)";

    public class SourceRow
    {
        public string Name { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public string Status { get; set; } = "";
        public bool NeedsKey { get; set; }
        public bool Locked { get; set; }
        public string? Stats { get; set; }
        public bool Downloading { get; set; }
        public double Progress { get; set; }
        public bool Indeterminate { get; set; }
        public bool Available => Status == "available";
        public bool CanDownload => Available && !Locked;
    }

    public class AddState
    {
        public long AppId;
        public string? GameName;
        public bool Checking;
        public bool FastFetch;
        public bool SourcesLoaded;
        public List<SourceRow> Sources = [];
        public string? InstallStatus;
        public string? InstallProvider; // who actually served the add; null for a local copy
        public bool InstallFailed;
        public string? Error;
        public bool Busy; // a download+install is running
        /// <summary>Set when this is a DLC update of an added game rather than an add.</summary>
        public DlcUpdateRun? Dlc;
        public int? DlcAdded; // once a DLC update ended: 0 = the source does not have them yet
        internal string? DlcBaseAppId; // set for a DLC, which is unlocked from its base game, not downloaded
        // Set when the user cancels this add or starts a newer one for the same appid. In-flight
        // source checks must stop (no publish, no auto-download) once this is set; otherwise a slow
        // check that finishes after Cancel would silently start a download anyway.
        public volatile bool Cancelled;
        internal DownloadItem? QueueItem;
        // Vault.Apply can synchronously notify UI subscribers. Never wait for this gate on the UI thread.
        internal readonly object VaultGate = new();
    }

    private readonly ConcurrentDictionary<long, AddState> _states = new();
    // Serializes Start/Cancel/Pick state transitions (check-then-act on Busy/_states used to race).
    private readonly object _stateGate = new();
    private readonly Dispatcher _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
    internal Action<string> WriteLog { get; init; } = PluginLog.Log;
    /// <summary>Set by <see cref="DlcUpdateService"/>: asks Steam for the content of the DLCs just added.</summary>
    internal Func<DlcUpdateRun, Task> DlcInstalled { get; set; } = _ => Task.CompletedTask;

    internal Task<DownloadItem?> EnqueueIfActiveAsync(long appId, AddState state, DownloadJob job) =>
        _dispatcher.InvokeAsync<DownloadItem?>(() =>
        {
            DownloadItem? item;
            lock (_stateGate)
            {
                if (!IsActive(appId, state)) return null;
                // This callback is on the queue's dispatcher, so Enqueue cannot wait on the UI
                // while holding _stateGate. Register before Cancel can observe the state.
                item = queue.Enqueue(job);
                state.QueueItem = item;
                if (IsActive(appId, state)) return item;
            }
            // A synchronous queue notification can re-enter Cancel during Enqueue.
            queue.Cancel(item);
            return null;
        }).Task;

    internal Task<bool> ApplyVaultIfActiveAsync(long appId, AddState state) => Task.Run(() =>
    {
        lock (state.VaultGate)
            return IsActive(appId, state) && TryApplyVaultLua(appId, state);
    });

    public AddState? GetState(long appId) => _states.TryGetValue(appId, out var s) ? s : null;

    /// <summary>Begin a headless add: check sources (+ Hubcap synth + gating + usage) and, if FastFetch
    /// is on, auto-download the best source. FastFetch off leaves the sources for the plugin to pick.</summary>
    public void Start(long appId, string? gameName = null) => Start(appId, gameName, null, false);

    /// <summary>The same pipeline for a DLC update (<see cref="DlcUpdateService"/>). False when an add for
    /// the game is already under way.</summary>
    internal bool StartDlcUpdate(long appId, string? gameName, DlcUpdateRun run, bool autoPick) =>
        Start(appId, gameName, run, autoPick);

    /// <summary>A DLC update that needed no download: publish how it ended.</summary>
    internal bool FinishDlcUpdate(long appId, string? gameName, DlcUpdateRun run, JobResult result)
    {
        lock (_stateGate)
        {
            if (_states.TryGetValue(appId, out var previous))
            {
                if (previous.Busy || previous.Checking) return false;
                previous.Cancelled = true;
            }
            var state = new AddState { AppId = appId, GameName = gameName, Dlc = run };
            if (result.Ok) (state.InstallStatus, state.DlcAdded) = (result.Message, run.Added);
            else (state.Error, state.InstallFailed) = (result.Message, true);
            _states[appId] = state;
            return true;
        }
    }

    /// <summary>A bought game: one "generate DLC" download for each DLC, one after the other, shown as a
    /// single add of the game. What got in before a failure or a cancel stays.</summary>
    internal bool StartDlcDownloads(long appId, string name, DlcUpdateRun run, Func<Task<JobResult>> finish)
    {
        var row = new SourceRow { Name = Resources.Strings.Downloads_Kind_Dlc, DisplayName = Resources.Strings.Downloads_Kind_Dlc, Status = "available" };
        AddState state;
        lock (_stateGate)
        {
            if (_states.TryGetValue(appId, out var previous))
            {
                if (previous.Busy || previous.Checking) return false;
                previous.Cancelled = true;
            }
            state = new AddState
            {
                AppId = appId, GameName = name, Dlc = run, FastFetch = true, Busy = true,
                SourcesLoaded = true, Sources = [row],
            };
            _states[appId] = state;
        }
        _ = Task.Run(() => DownloadDlcsAsync(appId, state, row, finish));
        return true;
    }

    private async Task DownloadDlcsAsync(long appId, AddState state, SourceRow row, Func<Task<JobResult>> finish)
    {
        var run = state.Dlc!;
        string? failure = null;
        try
        {
            row.Downloading = true;
            for (int i = 0; i < run.Missing.Count && IsActive(appId, state); i++)
            {
                var dlc = run.Missing[i];
                string dlcId = dlc.AppId.ToString();
                // The Add page's rule: no download is spent on a DLC the source has nothing for.
                var info = await api.GetDlcInfoAsync(dlcId, appId.ToString());
                if (info is null || (info.HaveCount == 0 && info.MissingCount > 0)) continue;

                var item = await EnqueueIfActiveAsync(appId, state, jobs.CreateDlcJob(dlc.AppId, appId.ToString(), dlc.Name));
                if (item is null) return;
                row.Progress = i * 100.0 / run.Missing.Count;
                var result = await item.Completion;
                if (result is null || !result.Ok)
                {
                    // A daily limit or an outage: the next ones would fail the same way.
                    failure = result?.Message ?? item.Message;
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            failure = ex.Message;
            PluginLog.Log($"PluginAdd.Dlc appid={appId} EXCEPTION: {ex}");
        }
        try
        {
            if (!IsActive(appId, state)) return;
            var done = await finish();
            if (run.Added == 0 && failure is not null) (state.Error, state.InstallFailed) = (failure, true);
            else
            {
                state.DlcAdded = run.Added;
                state.InstallStatus = failure is null ? done.Message : done.Message + " " + failure;
            }
        }
        catch (Exception ex) { (state.Error, state.InstallFailed) = (ex.Message, true); }
        finally
        {
            row.Downloading = false;
            lock (_stateGate) state.Busy = false;
        }
    }

    private bool Start(long appId, string? gameName, DlcUpdateRun? dlc, bool autoPick)
    {
        // A newer add replaces any older one for the same app: mark the old state cancelled so a
        // still-running source check cannot publish or auto-download later. If a download+install is
        // already running for this app, keep it (a stray second Start must not restart it).
        AddState state;
        lock (_stateGate)
        {
            if (_states.TryGetValue(appId, out var previous))
            {
                if (previous.Busy || (dlc is not null && previous.Checking))
                {
                    PluginLog.Log($"PluginAdd.Start appid={appId} ignored: download already running");
                    return false;
                }
                previous.Cancelled = true;
            }
            state = new AddState
            {
                AppId = appId,
                Checking = true,
                FastFetch = autoPick || settings.FastFetch,
                Dlc = dlc,
                // The store page usually passes the name it already shows, letting CheckAsync skip a
                // lua.tools /details round-trip. Null/blank → CheckAsync fetches it as a fallback.
                GameName = string.IsNullOrWhiteSpace(gameName) ? null : gameName.Trim(),
            };
            _states[appId] = state;
        }
        PluginLog.Log($"PluginAdd.Start appid={appId} fastFetch={state.FastFetch} guest={auth?.IsGuest}");
        _ = Task.Run(() => CheckAsync(appId, state));
        return true;
    }

    private bool IsActive(long appId, AddState state) =>
        !state.Cancelled && _states.TryGetValue(appId, out var current) && ReferenceEquals(current, state);

    /// <summary>Abort this add and cancel its registered queue item. The HTTP handler also cancels
    /// matching legacy queue work that did not originate from this service.</summary>
    public void Cancel(long appId)
    {
        AddState? cancelled = null;
        lock (_stateGate)
        {
            if (_states.TryRemove(appId, out var state))
            {
                state.Cancelled = true;
                state.Checking = false;
                cancelled = state;
                WriteLog($"PluginAdd.Cancel appid={appId} source check aborted");
            }
        }
        if (cancelled is null) return;
        // The HTTP caller can wait for a vault write already in progress. UI callers must remain
        // responsive because VaultChanged can synchronously marshal back to the dispatcher.
        if (!_dispatcher.CheckAccess()) lock (cancelled.VaultGate) { }
        if (cancelled.QueueItem is { } item) queue.Cancel(item);
    }

    /// <summary>Offline fallback for a failed lua download (e.g. lua.tools "Daily limit reached (25/day)"):
    /// apply the copy already captured in the local luavault. Writes the live stplug-in lua verbatim,
    /// which BetterSteamTools hot-reloads like a freshly downloaded one; no network request is made.</summary>
    private bool TryApplyVaultLua(long appId, AddState state)
    {
        try
        {
            var variants = vault.GetVariants(appId);
            if (variants.Count == 0) return false;
            // Only the plain "default" variant is safe to apply for an add. A "build" variant is a
            // version-pinned lua from a Denuvo fix; installing it here would silently pin an old build.
            var pick = variants.FirstOrDefault(v => v.Kind == LuaVariantKind.Default);
            if (pick is null) return false;
            if (!vault.Apply(appId, pick)) return false;
            // Go through the same post-install bookkeeping as a normal lua install: "recently added"
            // list, appinfo shard invalidation (so a restarted Steam refetches fresh appinfo) and the
            // Installed event the UI listens to.
            try { installer.NotifyExternalLuaInstalled(appId); } catch { }
            var name = string.IsNullOrWhiteSpace(state.GameName) ? appId.ToString() : state.GameName;
            state.InstallStatus = string.Format(Resources.Strings.Add_Status_AddedFetch, name);
            state.Error = null;
            state.InstallFailed = false;
            WriteLog($"PluginAdd.Vault appid={appId} applied cached lua variant kind={pick.Kind} hash={pick.Hash}");
            return true;
        }
        catch (Exception ex)
        {
            WriteLog($"PluginAdd.Vault appid={appId} fallback failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>Plugin picked a source (FastFetch-off path) → download+install it.</summary>
    public void Pick(long appId, string sourceName)
    {
        AddState? state;
        SourceRow? row;
        lock (_stateGate)
        {
            if (!_states.TryGetValue(appId, out state))
            {
                PluginLog.Log($"PluginAdd.Pick appid={appId} source='{sourceName}' -> NO STATE (Start not called?)");
                return;
            }
            if (state.Cancelled || !ReferenceEquals(state, _states.GetValueOrDefault(appId)))
            {
                PluginLog.Log($"PluginAdd.Pick appid={appId} source='{sourceName}' -> CANCELLED, ignored");
                return;
            }
            if (state.Busy)
            {
                PluginLog.Log($"PluginAdd.Pick appid={appId} source='{sourceName}' -> BUSY, ignored");
                return;
            }
            row = state.Sources.FirstOrDefault(r =>
                string.Equals(r.Name, sourceName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(r.DisplayName, sourceName, StringComparison.OrdinalIgnoreCase));
            if (row is null)
            {
                PluginLog.Log($"PluginAdd.Pick appid={appId} source='{sourceName}' -> ROW NOT FOUND. have=[{string.Join(", ", state.Sources.Select(s => s.Name))}]");
                return;
            }
            state.Busy = true; // claimed atomically: a second Pick can no longer start a parallel download
        }
        PluginLog.Log($"PluginAdd.Pick appid={appId} source='{row.Name}' canDownload={row.CanDownload} needsKey={row.NeedsKey} -> downloading");
        _ = Task.Run(() => DownloadAsync(appId, state, row, busyClaimed: true));
    }

    private async Task CheckAsync(long appId, AddState state)
    {
        try
        {
            // A DLC has no sources of its own, so what this appid is comes first, as on the Add page. A
            // lookup that fails or takes too long leaves it on the game path.
            var details = await WithTimeoutAsync(SafeGetDetailsAsync(appId), 8);
            if (!IsActive(appId, state)) return;
            if (string.IsNullOrEmpty(state.GameName)) state.GameName = details?.Name;
            if (details?.IsDlc == true && state.Dlc is null) // an update is always of the game's own lua
            {
                await CheckDlcAsync(appId, state, details.BaseAppId);
                return;
            }
            string? key = settings.HubcapApiKey;

            // Hubcap/Sadie is the priority source. When a key is set, check ITS availability first, and in
            // FastFetch, if Hubcap can serve this game, download straight from it and skip the lua.tools
            // CheckSources call entirely (a lua.tools source would never be picked over Hubcap anyway).
            bool hubcapAvailable = false;
            if (!string.IsNullOrEmpty(key))
            {
                var hs = await WithTimeoutAsync(hubcap.CheckStatusAsync(key, appId.ToString()), 10);
                hubcapAvailable = hs?.ManifestFileExists == true;
            }
            // The add may have been cancelled (or restarted) while we waited for the network.
            if (!IsActive(appId, state)) return;

            if (state.FastFetch && hubcapAvailable)
            {
                var stats = await WithTimeoutAsync(hubcap.GetStatsAsync(key!), 10);
                if (stats?.CanMakeRequests == true)
                {
                    var hubMeta = SourceMeta.Get(HubcapSourceName);
                    var hubRow = new SourceRow
                    {
                        Name = HubcapSourceName,
                        DisplayName = hubMeta.DisplayName ?? HubcapSourceName,
                        Status = "available",
                        NeedsKey = true,
                        Stats = $"{stats.DailyUsage}/{stats.DailyLimit}",
                    };
                    PublishSources(state, new List<SourceRow> { hubRow }, appId);
                    await DownloadAsync(appId, state, hubRow);
                    return;
                }
                // Hubcap is out of daily quota → fall through and let a lua.tools source take over.
            }

            var statuses = await RyuuSourceProbe.CheckAsync(() => CheckSourcesWithTimeoutAsync(appId), settings);
            // The add may have been cancelled (or restarted) while the check was in flight: stop here
            // so a stale check can neither publish its sources nor auto-download anything.
            if (!IsActive(appId, state)) return;

            // In primary mode, move the configured Ryuu row ahead of the standard sources so
            // FastFetch picks it first. RyuuSourceProbe handles the legacy probe's incorrect status.
            string ryuuMode = settings.RyuuMode;
            bool ryuuConfigured = !string.IsNullOrWhiteSpace(settings.RyuuAuthKey) &&
                !string.Equals(ryuuMode, "off", StringComparison.OrdinalIgnoreCase);

            // Synthesize the Hubcap/Sadie row from the availability already checked above (or "unknown"
            // when no key is set, so it shows locked with the "needs a key" hint).
            statuses[HubcapSourceName] = string.IsNullOrEmpty(key)
                ? "unknown"
                : (hubcapAvailable ? "available" : "unavailable");

            // Premium (key-gated) sources first, mirroring the website/app ordering.
            var rows = statuses
                .OrderByDescending(kv => SourceMeta.Get(kv.Key).RequiresUserKey ? 1 : 0)
                .Select(kv =>
                {
                    var meta = SourceMeta.Get(kv.Key);
                    return new SourceRow
                    {
                        Name = kv.Key,
                        DisplayName = meta.DisplayName ?? kv.Key,
                        Status = kv.Value,
                        NeedsKey = meta.RequiresUserKey,
                    };
                }).ToList();
            if (ryuuConfigured && string.Equals(ryuuMode, "primary", StringComparison.OrdinalIgnoreCase))
            {
                var ryuuRow = rows.FirstOrDefault(r => string.Equals(r.Name, "Ryuu", StringComparison.OrdinalIgnoreCase));
                if (ryuuRow is not null)
                {
                    rows.Remove(ryuuRow);
                    int at = rows.FindIndex(r => !r.NeedsKey);
                    if (at < 0) rows.Add(ryuuRow); else rows.Insert(at, ryuuRow);
                }
            }

            // No-key premium rows lock immediately (they show the "needs a key" hint). Keyed rows get their
            // real lock state from the Hubcap stats call in FillBadgesAsync.
            var keyRows = rows.Where(r => r.NeedsKey).ToList();
            if (keyRows.Count > 0 && string.IsNullOrEmpty(key))
                foreach (var r in keyRows) r.Locked = true;

            if (state.FastFetch)
            {
                // Reached only when Hubcap couldn't serve it (no key / not on Hubcap / out of quota). No
                // picker, so resolve just the Hubcap lock that CanDownload needs (skip the cosmetic X/25
                // badges), then pick the best remaining source.
                if (keyRows.Count > 0 && !string.IsNullOrEmpty(key))
                    await FillHubcapBadgeAsync(keyRows, key);
                if (!IsActive(appId, state)) return;
                PublishSources(state, rows, appId);

                var best = rows.FirstOrDefault(r => r.CanDownload);
                if (best is null) { state.Error = Resources.Strings.Err_NoSourceAvailable; PluginLog.Log($"PluginAdd.Check appid={appId} FastFetch: no downloadable source"); return; }
                if (!IsActive(appId, state)) return;
                await DownloadAsync(appId, state, best);
                return;
            }

            // FastFetch off: publish the picker as soon as availability is known, then lazy-fill the usage
            // badges. The plugin polls state (~350ms), so the "12/25" / "X/Unlimited" counters and the real
            // Hubcap lock pop in on the next tick instead of blocking the whole list.
            if (!IsActive(appId, state)) return;
            PublishSources(state, rows, appId);
            await FillBadgesAsync(rows, keyRows, key);
        }
        catch (Exception ex)
        {
            if (!IsActive(appId, state)) return;
            state.Error = ex.Message;
            state.Checking = false;
            PluginLog.Log($"PluginAdd.Check appid={appId} EXCEPTION: {ex}");
        }
    }

    private void PublishSources(AddState state, List<SourceRow> rows, long appId)
    {
        state.Sources = rows;
        state.SourcesLoaded = true;
        state.Checking = false;
        PluginLog.Log($"PluginAdd.Check appid={appId} sources=[{string.Join(", ", rows.Select(r => $"{r.Name}({r.Status},lock={r.Locked})"))}] fastFetch={state.FastFetch}");
    }

    private async Task<GameDetails?> SafeGetDetailsAsync(long appId)
    {
        try { return await api.GetDetailsAsync(appId.ToString()); } catch { return null; }
    }

    /// <summary>The DLC side of <see cref="CheckAsync"/>: the unlock is the one "source".</summary>
    private async Task CheckDlcAsync(long appId, AddState state, string? baseAppId)
    {
        string? error = auth.IsGuest ? Resources.Strings.Add_SignIn_Dlc
            : baseAppId is null ? Resources.Strings.Add_Err_BaseGame : null;
        if (error is null)
        {
            var dlc = await api.GetDlcInfoAsync(appId.ToString(), baseAppId!);
            // Same rule as the Add page's Generate button.
            if (dlc is null || (dlc.HaveCount == 0 && dlc.MissingCount > 0)) error = Resources.Strings.Err_NoSourceAvailable;
        }
        if (!IsActive(appId, state)) return;
        if (error is not null)
        {
            state.Error = error;
            state.Checking = false;
            return;
        }
        state.DlcBaseAppId = baseAppId;
        var row = new SourceRow { Name = Resources.Strings.Downloads_Kind_Dlc, DisplayName = Resources.Strings.Downloads_Kind_Dlc, Status = "available" };
        PublishSources(state, [row], appId);
        if (state.FastFetch) await DownloadAsync(appId, state, row);
    }

    // The source-availability endpoint occasionally takes 10-30 s to answer (observed live: the add
    // wizard stayed on "checking availability" for ~25 s and only finished after the user had already
    // cancelled/restarted). Bound each attempt and retry once so a slow reply cannot leave the flow
    // hanging; a timed-out attempt's HTTP task is left to finish on its own and its result is ignored.
    /// <summary>Await a best-effort Hubcap call with a hard deadline; the underlying HTTP task is left to
    /// finish on its own (its HttpClient timeout is 5 minutes) and its late result is simply ignored.</summary>
    private static async Task<T?> WithTimeoutAsync<T>(Task<T?> task, int seconds) where T : class
    {
        try
        {
            var done = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(seconds)));
            return done == task ? await task : null;
        }
        catch { return null; }
    }

    private async Task<Dictionary<string, string>> CheckSourcesWithTimeoutAsync(long appId)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var task = api.CheckSourcesAsync(appId.ToString());
                var done = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(10)));
                if (done == task) return await task;
                if (attempt >= 1) throw new TimeoutException(Resources.Strings.Add_Err_Generic);
            }
            catch (TimeoutException) { throw; }
            catch when (attempt == 0) { /* first attempt failed (network hiccup): retry once */ }
        }
    }

    /// <summary>Fill the usage-counter badges on the (already-published) rows, best-effort and
    /// concurrently: the Hubcap "12/25" badge + real lock state, and the standard "X/25" badge. A failure
    /// leaves the affected rows without a badge. The picker stays fully usable. Row fields are mutated in
    /// place; the status poll re-serializes them, so the badges appear on the next tick.</summary>
    private async Task FillBadgesAsync(List<SourceRow> rows, List<SourceRow> keyRows, string? key)
    {
        var hubcapTask = keyRows.Count > 0 && !string.IsNullOrEmpty(key)
            ? FillHubcapBadgeAsync(keyRows, key!)
            : Task.CompletedTask;
        var standardTask = !auth.IsGuest ? FillStandardBadgeAsync(rows) : Task.CompletedTask;
        await Task.WhenAll(hubcapTask, standardTask);
    }

    /// <summary>Hubcap "12/25" usage badge + lock state on the key-gated rows.</summary>
    private async Task FillHubcapBadgeAsync(List<SourceRow> keyRows, string key)
    {
        try
        {
            var stats = await WithTimeoutAsync(hubcap.GetStatsAsync(key), 8);
            foreach (var r in keyRows)
            {
                r.Locked = stats?.CanMakeRequests != true;
                if (stats is not null) r.Stats = $"{stats.DailyUsage}/{stats.DailyLimit}";
            }
        }
        catch { }
    }

    /// <summary>Standard "X/25" (or "X/Unlimited" for supporters) usage badge on the non-key rows.</summary>
    private async Task FillStandardBadgeAsync(List<SourceRow> rows)
    {
        try
        {
            var usageTask = api.GetStandardUsageAsync();
            var supporterTask = api.GetSupporterStatusAsync();
            await Task.WhenAll(usageTask, supporterTask);
            var usage = usageTask.Result;
            bool isSupporter = supporterTask.Result?.IsSupporter == true;
            foreach (var r in rows.Where(r => !r.NeedsKey))
                if (usage is not null)
                    r.Stats = isSupporter ? $"{usage.Used} / Unlimited" : $"{usage.Used}/{usage.Limit}";
        }
        catch { }
    }

    /// <summary>
    /// Queue the pick through the shared <see cref="DownloadQueue"/> and mirror its progress into this
    /// service's plain-POCO state, which the store-page popup polls over HTTP.
    /// </summary>
    /// <remarks>
    /// The download and install themselves live in <c>ManifestJobFactory</c>, the same code path the Add
    /// page uses. Mirroring (rather than data binding) is correct here: <see cref="SourceRow"/> is
    /// serialized to JSON on each poll, so it only needs to hold the latest values.
    ///
    /// Routing through the queue also makes the popup's Cancel button work for the first time: it posts
    /// to /cancel/{appid}, which cancels the item registered with this add.
    /// </remarks>
    private async Task DownloadAsync(long appId, AddState state, SourceRow row, bool busyClaimed = false)
    {
        if (state.Cancelled || !IsActive(appId, state))
        {
            PluginLog.Log($"PluginAdd.Download appid={appId} skipped: add was cancelled");
            if (busyClaimed) lock (_stateGate) state.Busy = false;
            return;
        }
        if (!busyClaimed)
        {
            lock (_stateGate)
            {
                if (state.Busy) return;
                state.Busy = true;
            }
        }
        state.Error = null;
        state.InstallStatus = null;
        state.InstallProvider = null;
        state.InstallFailed = false;
        state.DlcAdded = null;
        if (state.Dlc is { } before) (before.Ran, before.Added) = (false, 0);
        row.Downloading = true;
        row.Indeterminate = true;
        row.Progress = 0;

        try
        {
            var job = state.DlcBaseAppId is { } baseAppId
                ? jobs.CreateDlcJob(appId, baseAppId, state.GameName)
                : jobs.CreateManifestJob(appId, state.GameName, row.Name, row.NeedsKey,
                    install: state.Dlc?.Install);
            var item = await EnqueueIfActiveAsync(appId, state, job);
            if (item is null) return;

            void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
            {
                row.Indeterminate = item.IsIndeterminate;
                row.Progress = item.Percent;
                row.Downloading = item.IsActive;
            }
            item.PropertyChanged += OnChanged;

            try
            {
                var result = await item.Completion;
                // A cancel can come from here (/cancel, /remove) or from the desktop Downloads page
                // (queue.Cancel sets item.Status=Cancelled with Completion=null). In both cases the
                // add was cancelled: do NOT treat it as a failure to fall back to the vault, and do
                // not report success — the lua must not appear after the user cancelled.
                bool addAborted = state.Cancelled || !IsActive(appId, state);
                if (addAborted)
                {
                    PluginLog.Log($"PluginAdd.Download appid={appId} source='{row.Name}' cancelled (status={item.Status})");
                }
                else if (item.Status == DownloadStatus.Cancelled)
                {
                    // Cancelled from the desktop Downloads page: surface it in the popup (the old code
                    // saw Completion==null and silently installed the luavault copy instead).
                    state.Error = string.IsNullOrWhiteSpace(item.Message) ? Resources.Strings.Err_CancelledByUser : item.Message;
                    state.InstallFailed = true;
                    PluginLog.Log($"PluginAdd.Download appid={appId} source='{row.Name}' cancelled from queue");
                }
                else if (result is null || !result.Ok)
                {
                    var failure = result?.Message ?? item.Message ?? "";
                    // lua.tools daily quota exhausted (25/day) or the source is unreachable: if a
                    // previously downloaded copy of this app's lua is in the local luavault, apply it
                    // instead of failing the add. This makes no server request.
                    // A copy without the access code Steam asks for would only fail later.
                    if (!row.NeedsKey && state.Dlc is null && failure != Resources.Strings.Add_Err_AccessCode && await ApplyVaultIfActiveAsync(appId, state))
                    {
                        PluginLog.Log($"PluginAdd.Download appid={appId} source='{row.Name}' failed ({failure}) -> used local luavault copy");
                    }
                    else
                    {
                        state.Error = failure;
                        state.InstallFailed = true;
                        PluginLog.Log($"PluginAdd.Download appid={appId} source='{row.Name}' FAILED: {state.Error}");
                    }
                }
                else if (state.Dlc is { Ran: false })
                {
                    // The queue handed back another download of this game: nothing was updated.
                    state.Error = Resources.Strings.Dlc_Err_Busy;
                    state.InstallFailed = true;
                }
                else
                {
                    if (state.Dlc is { Added: > 0 } updated) await DlcInstalled(updated);
                    state.DlcAdded = state.Dlc?.Added;
                    // "· via {source}" mirrors the GUI's FastFetch suffix, naming the source this add used.
                    // "via {source}" mirrors the GUI's FastFetch suffix, naming the source/provider that
                    // actually served this add (e.g. "Ryuu's Manifest" when lua.tools failed over to it).
                    string provider = string.IsNullOrWhiteSpace(result.Provider)
                        ? row.Name
                        : result.Provider!;
                    state.InstallProvider = provider == Resources.Strings.Provider_LocalCache ? null : provider;
                    state.InstallStatus = result.Message
                        + " " + string.Format(Resources.Strings.Add_FastFetch_Via, provider);
                    PluginLog.Log($"PluginAdd.Download appid={appId} source='{row.Name}' OK: {state.InstallStatus}");
                }
            }
            finally { item.PropertyChanged -= OnChanged; }
        }
        catch (Exception ex)
        {
            state.Error = ex.Message;
            state.InstallFailed = true;
            PluginLog.Log($"PluginAdd.Download appid={appId} source='{row.Name}' EXCEPTION: {ex}");
        }
        finally
        {
            row.Downloading = false;
            row.Indeterminate = false;
            lock (_stateGate) state.Busy = false;
        }
    }
}
