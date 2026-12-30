using System.IO;
using System.IO.Compression;
using System.Text.Json;
using LuaToolsGui.Services.Downloads;

namespace LuaToolsGui.Services;

/// <summary>A released DLC Steam declares for a game that the game's lua does not have.</summary>
public record NewDlc(long AppId, string Name);

/// <summary>Where a released DLC stands: "included", "off" (switched off by the person) or "missing".</summary>
public record DlcItem(long AppId, string Name, string State)
{
    public const string Included = "included", Off = "off", Missing = "missing";
}

/// <summary>A game's DLCs. <paramref name="Cost"/> is the downloads it takes to get every missing one;
/// <paramref name="PerDlc"/>: each chosen DLC is its own download (a bought game).
/// <paramref name="Pending"/>: Steam has not answered yet, ask again.</summary>
public record DlcList(IReadOnlyList<DlcItem> All, IReadOnlyList<NewDlc> New, int Cost, bool PerDlc, bool Pending)
{
    public static readonly DlcList Empty = new([], [], 0, false, false);
}

/// <summary>One "update this game's DLCs" request, from the click to the installed lua.</summary>
public sealed class DlcUpdateRun
{
    public long AppId { get; init; }
    /// <summary>The DLCs to download.</summary>
    public IReadOnlyList<NewDlc> Missing { get; init; } = [];
    /// <summary>Switched-off DLCs that were chosen to be switched on again (no download).</summary>
    public IReadOnlyList<NewDlc> SwitchOn { get; init; } = [];
    /// <summary>One download per DLC, for a bought game.</summary>
    public bool PerDlc { get; init; }
    /// <summary>Chosen DLCs that did not get in.</summary>
    public IReadOnlyList<NewDlc> LeftOut { get; internal set; } = [];
    /// <summary>What the status says when there is nothing to download.</summary>
    public string NothingMessage { get; init; } = "";
    internal Func<DownloadedFile, CancellationToken, JobResult> Install { get; init; } =
        (_, _) => new JobResult(false, null);
    /// <summary>The install phase ran (and was not handed to some other queued download).</summary>
    public bool Ran { get; internal set; }
    /// <summary>How many of the missing DLCs the lua gained. 0: the source does not have them yet.</summary>
    public int Added { get; internal set; }
}

/// <summary>
/// Notices DLCs released after a game was added, and adds them to the game's lua when asked. The download
/// goes through the add pipeline (<see cref="PluginAddService"/>): same sources, queue, progress and cancel.
/// Nothing here restarts Steam: BetterSteamTools reloads the lua by itself.
/// </summary>
public class DlcUpdateService
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromDays(1);
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    internal sealed class Checked
    {
        public DateTime At { get; set; }
        public List<NewDlc> Dlc { get; set; } = [];
    }

    private readonly SteamDepotInfo _depots;
    private readonly SteamAppInfoCache _appInfo;
    private readonly SteamService _steam;
    private readonly SettingsService _settings;
    private readonly SteamLibraryService _library;
    private readonly LuaVault _vault;
    private readonly LuaInstaller _installer;
    private readonly DownloadQueue _queue;
    private readonly PluginAddService _adds;
    private readonly AuthService _auth;
    private readonly string _cacheFile;
    private readonly string _stateRoot;

    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private readonly object _cacheGate = new();
    private Dictionary<long, Checked>? _cache;

    internal Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;
    /// <summary>Which of these apps the running Steam says the account has; null when it cannot be asked.</summary>
    internal Func<IReadOnlyList<long>, Task<IReadOnlySet<long>?>> SubscribedInSteam { get; init; } =
        _ => Task.FromResult<IReadOnlySet<long>?>(null);
    /// <summary>Have Steam fetch the content of DLCs just unlocked for an installed game.</summary>
    internal Func<long, IReadOnlyList<long>, Task> AskSteamToDownload { get; init; } = (_, _) => Task.CompletedTask;

    public DlcUpdateService(SteamDepotInfo depots, SteamAppInfoCache appInfo, SteamService steam,
        SettingsService settings, SteamLibraryService library, LuaVault vault, LuaInstaller installer,
        AppliedFixIndexService fixIndex, DownloadQueue queue, PluginAddService adds, AuthService auth,
        CefInjectorService cef)
        : this(depots, appInfo, steam, settings, library, vault, installer, queue, adds, auth,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "LuaToolsGui", "newdlc.json"),
            fixIndex.Dir)
    {
        SubscribedInSteam = cef.SubscribedAsync;
        AskSteamToDownload = cef.EnableDlcAsync;
    }

    /// <summary>For tests: its own cache file and fix-marker folder.</summary>
    internal DlcUpdateService(SteamDepotInfo depots, SteamAppInfoCache appInfo, SteamService steam,
        SettingsService settings, SteamLibraryService library, LuaVault vault, LuaInstaller installer,
        DownloadQueue queue, PluginAddService adds, AuthService auth, string cacheFile, string stateRoot)
    {
        (_depots, _appInfo, _steam, _settings, _library) = (depots, appInfo, steam, settings, library);
        (_vault, _installer, _queue, _adds) = (vault, installer, queue, adds);
        (_auth, _cacheFile, _stateRoot) = (auth, cacheFile, stateRoot);
        adds.DlcInstalled = run => RequestContentAsync(run.AppId,
            run.Missing.Concat(run.SwitchOn).Except(run.LeftOut).ToList());
    }

    // ── Check ────────────────────────────────────────────────────────

    /// <summary>The released DLCs the last check found. No network.</summary>
    private List<NewDlc> Released(long appId)
    {
        lock (_cacheGate) return Cache().TryGetValue(appId, out var entry) ? entry.Dlc : [];
    }

    /// <summary>The new DLCs of an added game: released, not in its lua and not switched off. No network.</summary>
    public IReadOnlyList<NewDlc> Known(long appId)
    {
        if (Released(appId) is not { Count: > 0 } released || ReadLua(appId) is not { } lua) return [];
        return released.Where(d => StateOf(lua, d.AppId) == DlcItem.Missing).ToList();
    }

    /// <summary>Every released DLC of an added game with its state, as last checked. No network.</summary>
    public IReadOnlyList<DlcItem> KnownAll(long appId) =>
        ReadLua(appId) is not { } lua ? []
        : Released(appId).Select(d => new DlcItem(d.AppId, d.Name, StateOf(lua, d.AppId))).ToList();

    /// <summary>True when this game has not been asked about for a day.</summary>
    public bool IsDue(long appId)
    {
        lock (_cacheGate)
            return !Cache().TryGetValue(appId, out var entry) || UtcNow() - entry.At >= CheckEvery
                || entry.At > UtcNow().AddHours(1); // the clock went back
    }

    /// <summary>Ask Steam, at most once a day per game and one game at a time. A lookup that gets no answer
    /// keeps what was known and may be tried again in an hour.</summary>
    public async Task<IReadOnlyList<NewDlc>> CheckAsync(long appId, CancellationToken ct = default)
    {
        if (!IsDue(appId)) return Known(appId);
        await _oneAtATime.WaitAsync(ct);
        try
        {
            if (!IsDue(appId)) return Known(appId);
            List<NewDlc>? found = null;
            var unanswered = new List<long>();
            try
            {
                _depots.Invalidate(appId); // its cache lasts the whole session
                if (await _depots.GetAsync(appId, ct) is { } info)
                {
                    var released = new List<NewDlc>();
                    foreach (long id in info.DlcIds.Distinct().Where(id => id != appId))
                    {
                        if (await ReleasedDlcAsync(id, ct) is { } dlc) released.Add(dlc);
                        else if (_appInfo.GetFullDetails(id) is null) unanswered.Add(id); // nothing came back
                        ct.ThrowIfCancellationRequested();
                    }
                    found = released;
                }
                ct.ThrowIfCancellationRequested();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                PluginLog.Log($"NewDlc appid={appId}: check failed ({ex.Message})");
            }
            var soon = UtcNow() - CheckEvery + TimeSpan.FromHours(1);
            if (found is null) Remember(appId, soon, Released(appId));
            else if (unanswered.Count == 0) Remember(appId, UtcNow(), found);
            else Remember(appId, soon, [.. found, .. Released(appId).Where(d => unanswered.Contains(d.AppId))]);
            return Known(appId);
        }
        finally { _oneAtATime.Release(); }
    }

    /// <summary>A game's DLCs for the page, answered within <paramref name="patience"/>. Nothing for a game
    /// Steam neither has nor was given by us.</summary>
    public async Task<DlcList> ListAsync(long appId, TimeSpan patience)
    {
        bool added = _installer.ReadInstalledLua(appId) is not null;
        if (!added && !await OwnedAsync(appId)) return DlcList.Empty;
        var check = Task.Run(() => CheckAsync(appId));
        await Task.WhenAny(check, Task.Delay(patience));
        var all = added ? KnownAll(appId) : await BoughtAsync(appId);
        int missing = all.Count(d => d.State == DlcItem.Missing);
        return new DlcList(all, Known(appId), added ? Math.Min(missing, 1) : missing, !added,
            !check.IsCompleted);
    }

    private async Task<bool> OwnedAsync(long appId) =>
        _library.GetInstallDir(appId) is not null || (await SubscribedInSteam([appId]))?.Contains(appId) == true;

    /// <summary>The DLCs of a bought game: those the account has, or unlocked by a lua of their own.</summary>
    private async Task<IReadOnlyList<DlcItem>> BoughtAsync(long appId)
    {
        var released = Released(appId);
        if (released.Count == 0) return [];
        // Without Steam's answer nobody can tell a bought DLC from a missing one: offer none.
        if (await SubscribedInSteam(released.Select(d => d.AppId).ToList()) is not { } subscribed) return [];
        return released.Select(d => new DlcItem(d.AppId, d.Name,
            OwnLua(d.AppId, ".lua") ? DlcItem.Included
            : OwnLua(d.AppId, ".lua.disabled") ? DlcItem.Off
            : subscribed.Contains(d.AppId) ? DlcItem.Included
            : DlcItem.Missing)).ToList();
    }

    /// <summary>The DLC, when Steam says it is one (not a soundtrack) and it is out.</summary>
    private async Task<NewDlc?> ReleasedDlcAsync(long id, CancellationToken ct)
    {
        // Details are kept on disk for good: "coming soon" and "nothing there" have to be asked again.
        if (_appInfo.GetFullDetails(id) is { } old && ReadReleasedDlc(id, old) is null && MayChange(old))
            _appInfo.Forget(id);
        if (!await _appInfo.EnsureFullDetailsAsync(id, ct, background: true)) return null;
        return _appInfo.GetFullDetails(id) is { } raw ? ReadReleasedDlc(id, raw) : null;
    }

    private static bool MayChange(string raw)
    {
        try
        {
            using var doc = JsonDocument.Parse(raw);
            return !doc.RootElement.TryGetProperty("type", out _) || ComingSoon(doc.RootElement) != false;
        }
        catch (JsonException) { return true; }
    }

    private static bool? ComingSoon(JsonElement d) =>
        d.TryGetProperty("release_date", out var rd) && rd.TryGetProperty("coming_soon", out var soon)
            && soon.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? soon.GetBoolean() : null;

    private static NewDlc? ReadReleasedDlc(long id, string raw)
    {
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var d = doc.RootElement;
            if (!d.TryGetProperty("type", out var type) || type.GetString() != "dlc") return null;
            if (ComingSoon(d) != false) return null;
            string? name = d.TryGetProperty("name", out var n) ? n.GetString() : null;
            return string.IsNullOrWhiteSpace(name) ? null : new NewDlc(id, name);
        }
        catch (JsonException) { return null; }
    }

    private LuaContents? ReadLua(long appId) =>
        _installer.ReadInstalledLua(appId) is { } path ? LuaFileParser.Parse(path, appId) : null;

    private bool OwnLua(long id, string extension) =>
        _steam.StPlugInDir is { } dir && File.Exists(Path.Combine(dir, $"{id}{extension}"));

    private string StateOf(LuaContents lua, long id) =>
        lua.Entries.Any(e => e.Id == id) || OwnLua(id, ".lua") ? DlcItem.Included
        : lua.DisabledEntries.Any(e => e.Id == id) || OwnLua(id, ".lua.disabled") ? DlcItem.Off
        : DlcItem.Missing;

    private Dictionary<long, Checked> Cache()
    {
        if (_cache is not null) return _cache;
        try
        {
            if (File.Exists(_cacheFile))
                _cache = JsonSerializer.Deserialize<Dictionary<long, Checked>>(File.ReadAllText(_cacheFile), JsonOpts);
        }
        catch (Exception ex) { PluginLog.Log($"NewDlc: cache unreadable ({ex.Message})"); }
        return _cache ??= [];
    }

    private void Remember(long appId, DateTime at, List<NewDlc> found)
    {
        lock (_cacheGate)
        {
            Cache()[appId] = new Checked { At = at, Dlc = found };
            try { AtomicFile.WriteAllText(_cacheFile, JsonSerializer.Serialize(_cache, JsonOpts)); }
            catch (Exception ex) { PluginLog.Log($"NewDlc: cache not saved ({ex.Message})"); }
        }
    }

    // ── Update ───────────────────────────────────────────────────────

    /// <summary>
    /// Start adding DLCs: the chosen ones, or every missing one. Progress and cancel are those of an add
    /// (<see cref="PluginAddService.GetState"/>). Returns null once started, else why not:
    /// "notAdded", "fix", "busy" or "login".
    /// </summary>
    /// <param name="autoPick">Choose the source without asking, whatever "fast fetch" says.</param>
    public async Task<string?> StartAsync(long appId, IReadOnlyCollection<long>? chosen = null, bool autoPick = false)
    {
        bool added = _installer.ReadInstalledLua(appId) is not null;
        if (!added && !await OwnedAsync(appId)) return "notAdded";
        if (Refusal(appId, added) is { } refused) return refused;
        // What the page or the app just showed; Steam is only asked when there is nothing on record.
        if (Released(appId).Count == 0) await CheckAsync(appId);
        var all = added ? KnownAll(appId) : await BoughtAsync(appId);
        if (Refusal(appId, added) is { } late) return late;

        var picked = all.Where(d => chosen is null ? d.State == DlcItem.Missing
            : d.State != DlcItem.Included && chosen.Contains(d.AppId)).ToList();
        var fetch = picked.Where(d => d.State == DlcItem.Missing).Select(d => new NewDlc(d.AppId, d.Name)).ToList();
        var switchOn = picked.Where(d => d.State == DlcItem.Off).Select(d => new NewDlc(d.AppId, d.Name)).ToList();
        if (!added && fetch.Count > 0 && _auth.IsGuest) return "login";

        string? knownName = _appInfo.GetCached(appId)?.Name;
        string name = knownName ?? appId.ToString();
        var skip = added ? await SkipAsync(appId, all, fetch, switchOn, chosen is not null) : [];
        var onIds = added ? await WithDepotsAsync(appId, switchOn) : [];

        DlcUpdateRun run = null!;
        run = new DlcUpdateRun
        {
            AppId = appId,
            Missing = fetch,
            SwitchOn = switchOn,
            PerDlc = !added,
            NothingMessage = string.Format(Resources.Strings.Dlc_Status_SourceLacks, name),
            Install = (file, ct) => Apply(run, skip, onIds, name, file, ct),
        };

        if (fetch.Count == 0) // nothing to download
        {
            var result = switchOn.Count == 0 ? new JobResult(true, run.NothingMessage)
                : await _queue.RunInstallExclusiveAsync(() => added
                    ? Apply(run, skip, onIds, name, null, default) : SwitchOnFiles(run, name));
            if (result.Ok && switchOn.Count > 0) await RequestContentAsync(appId, switchOn);
            return _adds.FinishDlcUpdate(appId, knownName, run, result) ? null : "busy";
        }
        bool started = added
            ? _adds.StartDlcUpdate(appId, knownName, run, autoPick)
            : _adds.StartDlcDownloads(appId, name, run, () => BoughtDoneAsync(run, name));
        return started ? null : "busy";
    }

    /// <summary>Wait for a started update to end. A null message: it was cancelled.</summary>
    internal async Task<(string? Message, bool Failed)> WaitAsync(long appId)
    {
        var state = _adds.GetState(appId);
        if (state?.Dlc is null) return (null, false);
        while (ReferenceEquals(_adds.GetState(appId), state))
        {
            if (!state.Busy && !state.Checking)
            {
                if (state.Error is { } error) return (error, true);
                if (state.InstallStatus is { } done) return (done, false);
            }
            await Task.Delay(300);
        }
        return (null, false);
    }

    /// <summary>Steam downloads a DLC of an installed game only when told to, or on its own next check.</summary>
    internal async Task RequestContentAsync(long appId, IReadOnlyList<NewDlc> dlc)
    {
        if (dlc.Count == 0 || _library.GetInstallDir(appId) is null) return;
        try { await AskSteamToDownload(appId, dlc.Select(d => d.AppId).ToList()); }
        catch (Exception ex) { PluginLog.Log($"NewDlc appid={appId}: Steam was not asked to download ({ex.Message})"); }
    }

    private string? Refusal(long appId, bool added)
    {
        if (added)
        {
            if (_installer.ReadInstalledLua(appId) is not { } path) return "notAdded";
            if (PinnedByFix(appId, path)) return "fix";
        }
        var state = _adds.GetState(appId);
        if (state is { Busy: true } or { Checking: true } || _queue.HasActiveWriter(appId)) return "busy";
        return null;
    }

    private bool PinnedByFix(long appId, string luaPath) =>
        ManifestJobFactory.FixPinsVersion(appId, _library.GetInstallDir(appId), luaPath, _stateRoot);

    /// <summary>The DLC ids and, from Steam's depot list, the depots that belong to them.</summary>
    private async Task<HashSet<long>> WithDepotsAsync(long appId, IReadOnlyList<NewDlc> dlc) =>
        await WithDepotsAsync(appId, dlc.Select(d => d.AppId).ToHashSet());

    private async Task<HashSet<long>> WithDepotsAsync(long appId, HashSet<long> ids)
    {
        if (ids.Count > 0 && await _depots.GetAsync(appId) is { } info)
            ids.UnionWith(info.Depots.Where(d => d.DlcAppId is { } dlc && ids.Contains(dlc)).Select(d => d.Id).ToList());
        return ids;
    }

    /// <summary>What the merge must not add: DLCs that stay switched off and, after a choice, the DLCs not
    /// chosen.</summary>
    private async Task<HashSet<long>> SkipAsync(long appId, IReadOnlyList<DlcItem> all,
        IReadOnlyList<NewDlc> fetch, IReadOnlyList<NewDlc> switchOn, bool chose)
    {
        var skip = ReadLua(appId)?.DisabledEntries.Select(e => e.Id).ToHashSet() ?? [];
        skip.UnionWith(all.Where(d => d.State == DlcItem.Off).Select(d => d.AppId));
        if (chose)
        {
            skip.UnionWith(all.Where(d => d.State == DlcItem.Missing).Select(d => d.AppId));
            if (await _depots.GetAsync(appId) is { } info) skip.UnionWith(info.DlcIds);
        }
        skip.ExceptWith(fetch.Concat(switchOn).Select(d => d.AppId));
        return await WithDepotsAsync(appId, skip);
    }

    /// <summary>The install phase of an update of an added game. Without a download the lua only gets its
    /// switched-off lines back; with one it is rewritten only if at least one chosen DLC gets in, else it
    /// stays byte for byte.</summary>
    internal JobResult Apply(DlcUpdateRun run, IReadOnlySet<long> skip, IReadOnlySet<long> onIds, string name,
        DownloadedFile? file, CancellationToken ct)
    {
        run.Ran = true;
        long appId = run.AppId;
        // The local copy is what was installed before: it is no update.
        if (file?.Provider == Resources.Strings.Provider_LocalCache) return Fail(Resources.Strings.Dlc_Err_Download);
        if (_installer.ReadInstalledLua(appId) is not { } live) return Fail(Resources.Strings.Manage_Toast_NotFound_Body);
        if (PinnedByFix(appId, live)) return Fail(Resources.Strings.Dlc_Err_Fix);

        string staging = Path.Combine(Path.GetTempPath(), "LuaToolsGui", "dlc_" + Guid.NewGuid().ToString("N"));
        try
        {
            byte[] old = File.ReadAllBytes(live);
            if (LuaFileParser.Parse(live, appId) is not { } oldLua) return Fail(Resources.Strings.Dlc_Err_Download);
            byte[] result = old;
            var manifests = new List<string>();
            if (file is not null)
            {
                Directory.CreateDirectory(staging);
                (string? luaPath, manifests) = Unpack(file.FilePath, appId, staging);
                if (luaPath is null || LuaFileParser.Parse(luaPath, appId) is not { } newLua)
                    return Fail(Resources.Strings.Dlc_Err_Download);
                var (merged, _) = DlcLuaMerge.Merge(old, oldLua, File.ReadAllText(luaPath), newLua,
                    run.Missing.Select(d => d.AppId).ToHashSet(), skip,
                    commentPins: _settings.AutoUpdateApps && !oldLua.HasActivePins
                        && LuaInstaller.BuildIdFromFileName(luaPath) is null);
                if (merged is null) manifests = [];
                else result = merged;
            }
            result = DlcLuaMerge.SwitchOn(result, onIds);
            bool filesOff = run.SwitchOn.Any(d => OwnLua(d.AppId, ".lua.disabled"));
            if (ReferenceEquals(result, old) && !filesOff)
            {
                run.LeftOut = run.Missing.Concat(run.SwitchOn).ToList();
                return new JobResult(true, run.NothingMessage) { Provider = file?.Provider };
            }

            ct.ThrowIfCancellationRequested();
            foreach (string manifest in manifests)
                if (_installer.InstallManifestFile(manifest) is { AnyFailed: true } failed)
                    return Fail(failed.Error ?? Resources.Strings.Dlc_Err_Download);
            if (!_vault.KeepAsPreset(appId,
                    string.Format(Resources.Strings.Dlc_Vault_Label, DateTime.Now.ToString("d"))))
                return Fail(Resources.Strings.Dlc_Err_Download);
            ct.ThrowIfCancellationRequested();

            foreach (var dlc in run.SwitchOn) SwitchFileOn(dlc.AppId);
            AtomicFile.WriteAllBytes(live, result);
            try { File.SetLastWriteTime(live, DateTime.Now); } catch { /* cosmetic */ }
            try { _vault.SyncDefaultFromLive(appId); } catch { /* the lua is in place */ }
            _installer.NotifyLuaRestored(appId); // shard invalidation and library refresh

            var lua = LuaFileParser.Parse(live, appId);
            var wanted = run.Missing.Concat(run.SwitchOn).ToList();
            var added = wanted.Where(d => lua is not null && StateOf(lua, d.AppId) == DlcItem.Included).ToList();
            return Report(run, name, added, wanted.Except(added).ToList(), live, file?.Provider);
        }
        catch (OperationCanceledException) { return Fail(Resources.Strings.Err_CancelledByUser); }
        catch (Exception ex)
        {
            PluginLog.Log($"NewDlc appid={appId}: update failed ({ex.Message})");
            return Fail(ex.Message);
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); } catch { /* temp */ }
        }

        static JobResult Fail(string message) => new(false, message);
    }

    /// <summary>Record what got in and say it, naming what was left out.</summary>
    private static JobResult Report(DlcUpdateRun run, string name, IReadOnlyList<NewDlc> added,
        IReadOnlyList<NewDlc> leftOut, string? path, string? provider)
    {
        run.Added = added.Count;
        run.LeftOut = leftOut;
        PluginLog.Log($"NewDlc appid={run.AppId}: added {added.Count} DLC(s), left out {leftOut.Count}");
        string message = added.Count == 0 ? run.NothingMessage
            : string.Format(Resources.Strings.Dlc_Status_Added, name, string.Join(", ", added.Select(d => d.Name)));
        if (added.Count > 0 && leftOut.Count > 0)
            message += " " + string.Format(Resources.Strings.Dlc_Status_Missing, string.Join(", ", leftOut.Select(d => d.Name)));
        return new JobResult(true, message, path) { Provider = provider };
    }

    private void SwitchFileOn(long dlc)
    {
        if (_steam.StPlugInDir is not { } dir) return;
        string off = Path.Combine(dir, $"{dlc}.lua.disabled"), on = Path.Combine(dir, $"{dlc}.lua");
        if (!File.Exists(off) || File.Exists(on)) return;
        File.Move(off, on);
        _installer.NotifyLuaRestored(dlc);
    }

    /// <summary>A bought game with only switched-off DLC files chosen: rename them back.</summary>
    private JobResult SwitchOnFiles(DlcUpdateRun run, string name)
    {
        try
        {
            foreach (var dlc in run.SwitchOn) SwitchFileOn(dlc.AppId);
            return Report(run, name, run.SwitchOn.Where(d => OwnLua(d.AppId, ".lua")).ToList(),
                run.SwitchOn.Where(d => !OwnLua(d.AppId, ".lua")).ToList(), null, null);
        }
        catch (Exception ex) { return new JobResult(false, ex.Message); }
    }

    /// <summary>After the per-DLC downloads of a bought game: what has a lua unlocking it got in.</summary>
    private async Task<JobResult> BoughtDoneAsync(DlcUpdateRun run, string name)
    {
        SwitchOnFiles(run, name);
        var wanted = run.Missing.Concat(run.SwitchOn).ToList();
        var added = wanted.Where(d => _installer.ReadInstalledLua(d.AppId) is { } path
            && LuaFileParser.Parse(path, d.AppId)?.Entries.Any(e => e.Id == d.AppId) == true).ToList();
        var result = Report(run, name, added, wanted.Except(added).ToList(), null, null);
        await RequestContentAsync(run.AppId, added);
        return result;
    }

    /// <summary>The lua and the manifests of a download, which is a zip or a bare lua.</summary>
    private static (string? Lua, List<string> Manifests) Unpack(string path, long appId, string dir)
    {
        var manifests = new List<string>();
        using (var stream = File.OpenRead(path))
            if (stream.ReadByte() != 'P' || stream.ReadByte() != 'K')
                return (path, manifests);

        using var zip = ZipFile.OpenRead(path);
        string? lua = null;
        foreach (var entry in zip.Entries)
        {
            string name = entry.Name; // no folders: nothing can be written outside `dir`
            bool isLua = name.EndsWith(".lua", StringComparison.OrdinalIgnoreCase);
            if (!isLua && !name.EndsWith(".manifest", StringComparison.OrdinalIgnoreCase)) continue;
            string dest = Path.Combine(dir, name);
            entry.ExtractToFile(dest, overwrite: true);
            if (!isLua) manifests.Add(dest);
            else if (lua is null || LuaInstaller.AppIdFromFileName(name) == appId) lua = dest;
        }
        return (lua, manifests);
    }
}
