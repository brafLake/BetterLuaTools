using System.IO;
using System.IO.Compression;
using System.Text.Json;
using LuaToolsGui.Services.Downloads;

namespace LuaToolsGui.Services;

/// <summary>A released DLC Steam declares for a game that the game's lua does not have.</summary>
public record NewDlc(long AppId, string Name);

/// <summary>One "update this game's DLCs" request, from the click to the installed lua.</summary>
public sealed class DlcUpdateRun
{
    public long AppId { get; init; }
    public IReadOnlyList<NewDlc> Missing { get; init; } = [];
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
    private readonly string _cacheFile;
    private readonly string _stateRoot;

    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private readonly object _cacheGate = new();
    private Dictionary<long, Checked>? _cache;

    internal Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;

    public DlcUpdateService(SteamDepotInfo depots, SteamAppInfoCache appInfo, SteamService steam,
        SettingsService settings, SteamLibraryService library, LuaVault vault, LuaInstaller installer,
        AppliedFixIndexService fixIndex, DownloadQueue queue, PluginAddService adds)
        : this(depots, appInfo, steam, settings, library, vault, installer, queue, adds,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "LuaToolsGui", "newdlc.json"),
            fixIndex.Dir)
    { }

    /// <summary>For tests: its own cache file and fix-marker folder.</summary>
    internal DlcUpdateService(SteamDepotInfo depots, SteamAppInfoCache appInfo, SteamService steam,
        SettingsService settings, SteamLibraryService library, LuaVault vault, LuaInstaller installer,
        DownloadQueue queue, PluginAddService adds, string cacheFile, string stateRoot)
    {
        (_depots, _appInfo, _steam, _settings, _library) = (depots, appInfo, steam, settings, library);
        (_vault, _installer, _queue, _adds) = (vault, installer, queue, adds);
        (_cacheFile, _stateRoot) = (cacheFile, stateRoot);
    }

    // ── Check ────────────────────────────────────────────────────────

    /// <summary>What the last check found, minus whatever the lua has by now. No network.</summary>
    public IReadOnlyList<NewDlc> Known(long appId)
    {
        List<NewDlc> found;
        lock (_cacheGate)
        {
            if (!Cache().TryGetValue(appId, out var entry)) return [];
            found = entry.Dlc;
        }
        if (found.Count == 0 || ReadLua(appId) is not { } lua) return [];
        return found.Where(d => !Present(lua, d.AppId)).ToList();
    }

    /// <summary>True when this game has not been asked about for a day.</summary>
    public bool IsDue(long appId)
    {
        lock (_cacheGate)
            return !Cache().TryGetValue(appId, out var entry) || UtcNow() - entry.At >= CheckEvery
                || entry.At > UtcNow().AddHours(1); // the clock went back
    }

    /// <summary>Ask Steam, at most once a day per game and one game at a time. Offline or on any error the
    /// answer is "nothing new".</summary>
    public async Task<IReadOnlyList<NewDlc>> CheckAsync(long appId, CancellationToken ct = default)
    {
        if (!IsDue(appId)) return Known(appId);
        await _oneAtATime.WaitAsync(ct);
        try
        {
            if (!IsDue(appId) || ReadLua(appId) is not { } lua) return Known(appId);
            var found = new List<NewDlc>();
            try
            {
                _depots.Invalidate(appId); // its cache lasts the whole session
                if (await _depots.GetAsync(appId, ct) is { } info)
                    foreach (long id in info.DlcIds.Distinct())
                    {
                        if (id == appId || Present(lua, id)) continue;
                        if (await ReleasedDlcAsync(id, ct) is { } dlc) found.Add(dlc);
                        ct.ThrowIfCancellationRequested();
                    }
                ct.ThrowIfCancellationRequested();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                PluginLog.Log($"NewDlc appid={appId}: check failed ({ex.Message})");
                found.Clear();
            }
            Remember(appId, found);
            return Known(appId);
        }
        finally { _oneAtATime.Release(); }
    }

    /// <summary>Like <see cref="CheckAsync"/>, but answers within <paramref name="patience"/>; the check
    /// goes on in the background.</summary>
    public async Task<IReadOnlyList<NewDlc>> GetAsync(long appId, TimeSpan patience)
    {
        var check = Task.Run(() => CheckAsync(appId));
        await Task.WhenAny(check, Task.Delay(patience));
        return check.IsCompletedSuccessfully ? check.Result : Known(appId);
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

    /// <summary>In the game's lua (a switched-off line counts) or with a lua of its own.</summary>
    private bool Present(LuaContents lua, long id) =>
        lua.Entries.Any(e => e.Id == id) || lua.DisabledEntries.Any(e => e.Id == id)
        || (_steam.StPlugInDir is { } dir && (File.Exists(Path.Combine(dir, $"{id}.lua"))
            || File.Exists(Path.Combine(dir, $"{id}.lua.disabled"))));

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

    private void Remember(long appId, List<NewDlc> found)
    {
        lock (_cacheGate)
        {
            Cache()[appId] = new Checked { At = UtcNow(), Dlc = found };
            try { AtomicFile.WriteAllText(_cacheFile, JsonSerializer.Serialize(_cache, JsonOpts)); }
            catch (Exception ex) { PluginLog.Log($"NewDlc: cache not saved ({ex.Message})"); }
        }
    }

    // ── Update ───────────────────────────────────────────────────────

    /// <summary>
    /// Start adding the missing DLCs. Progress and cancel are those of an add
    /// (<see cref="PluginAddService.GetState"/>). Returns null once started, else why not:
    /// "notAdded", "fix" or "busy".
    /// </summary>
    /// <param name="autoPick">Choose the source without asking, whatever "fast fetch" says.</param>
    public async Task<string?> StartAsync(long appId, bool autoPick = false)
    {
        if (Refusal(appId) is { } refused) return refused;
        // What the page or the app just showed; Steam is only asked when there is nothing on record.
        var missing = Known(appId) is { Count: > 0 } known ? known : await CheckAsync(appId);
        if (Refusal(appId) is { } late) return late;

        string name = _appInfo.GetCached(appId)?.Name ?? appId.ToString();
        var switchedOff = ReadLua(appId)?.DisabledEntries.Select(e => e.Id).ToHashSet() ?? [];
        var skip = new HashSet<long>();
        if (switchedOff.Count > 0 && await _depots.GetAsync(appId) is { } info)
            skip = info.Depots.Where(d => d.DlcAppId is { } dlc && switchedOff.Contains(dlc))
                .Select(d => d.Id).ToHashSet();

        DlcUpdateRun run = null!;
        run = new DlcUpdateRun
        {
            AppId = appId,
            Missing = missing,
            NothingMessage = string.Format(Resources.Strings.Dlc_Status_SourceLacks, name),
            Install = (file, ct) => Apply(run, skip, name, file, ct),
        };
        return _adds.StartDlcUpdate(appId, _appInfo.GetCached(appId)?.Name, run, autoPick) ? null : "busy";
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

    private string? Refusal(long appId)
    {
        if (_installer.ReadInstalledLua(appId) is not { } path) return "notAdded";
        if (PinnedByFix(appId, path)) return "fix";
        var state = _adds.GetState(appId);
        if (state is { Busy: true } or { Checking: true } || _queue.HasActiveWriter(appId)) return "busy";
        return null;
    }

    private bool PinnedByFix(long appId, string luaPath) =>
        ManifestJobFactory.FixPinsVersion(appId, _library.GetInstallDir(appId), luaPath, _stateRoot);

    /// <summary>The install phase of an update. The lua is rewritten only if the download brings at least
    /// one of the missing DLCs; in every other case it stays byte for byte.</summary>
    internal JobResult Apply(DlcUpdateRun run, IReadOnlySet<long> skip, string name, DownloadedFile file,
        CancellationToken ct)
    {
        run.Ran = true;
        long appId = run.AppId;
        // The local copy is what was installed before: it is no update.
        if (file.Provider == Resources.Strings.Provider_LocalCache) return Fail(Resources.Strings.Dlc_Err_Download);
        if (_installer.ReadInstalledLua(appId) is not { } live) return Fail(Resources.Strings.Manage_Toast_NotFound_Body);
        if (PinnedByFix(appId, live)) return Fail(Resources.Strings.Dlc_Err_Fix);

        string staging = Path.Combine(Path.GetTempPath(), "LuaToolsGui", "dlc_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(staging);
            var (luaPath, manifests) = Unpack(file.FilePath, appId, staging);
            if (luaPath is null || LuaFileParser.Parse(luaPath, appId) is not { } newLua)
                return Fail(Resources.Strings.Dlc_Err_Download);

            byte[] old = File.ReadAllBytes(live);
            if (LuaFileParser.Parse(live, appId) is not { } oldLua) return Fail(Resources.Strings.Dlc_Err_Download);
            var (merged, added) = DlcLuaMerge.Merge(old, oldLua, File.ReadAllText(luaPath), newLua,
                run.Missing.Select(d => d.AppId).ToHashSet(), skip,
                commentPins: _settings.AutoUpdateApps && !oldLua.HasActivePins
                    && LuaInstaller.BuildIdFromFileName(luaPath) is null);
            if (merged is null) return new JobResult(true, run.NothingMessage) { Provider = file.Provider };

            ct.ThrowIfCancellationRequested();
            foreach (string manifest in manifests)
                if (_installer.InstallManifestFile(manifest) is { AnyFailed: true } failed)
                    return Fail(failed.Error ?? Resources.Strings.Dlc_Err_Download);
            if (!_vault.KeepAsPreset(appId,
                    string.Format(Resources.Strings.Dlc_Vault_Label, DateTime.Now.ToString("d"))))
                return Fail(Resources.Strings.Dlc_Err_Download);
            ct.ThrowIfCancellationRequested();

            AtomicFile.WriteAllBytes(live, merged);
            run.Added = added;
            try { File.SetLastWriteTime(live, DateTime.Now); } catch { /* cosmetic */ }
            try { _vault.SyncDefaultFromLive(appId); } catch { /* the lua is in place */ }
            _installer.NotifyLuaRestored(appId); // shard invalidation and library refresh

            var now = LuaFileParser.Parse(live, appId)?.Entries.Select(e => e.Id).ToHashSet() ?? [];
            var names = run.Missing.Where(d => now.Contains(d.AppId)).Select(d => d.Name);
            PluginLog.Log($"NewDlc appid={appId}: added {added} DLC(s)");
            return new JobResult(true,
                string.Format(Resources.Strings.Dlc_Status_Added, name, string.Join(", ", names)), live)
            { Provider = file.Provider };
        }
        catch (OperationCanceledException) { return Fail(Resources.Strings.Err_CancelledByUser); }
        catch (Exception ex)
        {
            PluginLog.Log($"NewDlc appid={appId}: update failed ({ex.Message})");
            return Fail(ex.Message);
        }
        finally
        {
            try { Directory.Delete(staging, recursive: true); } catch { /* temp */ }
        }

        static JobResult Fail(string message) => new(false, message);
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
