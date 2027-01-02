using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LuaToolsGui.Services;

/// <summary>App-tracked bookkeeping (not user settings). Install fingerprints, cached digests, etc.</summary>
public class CacheData
{
    // ── OpenSteamTools install fingerprint (Mode page up-to-date check) ──
    public string? OpenSteamToolsInstalledVersion { get; set; }
    public string? OpenSteamToolsInstalledZipDigest { get; set; }

    // ── Steam appdetails rate-limit window (rolling ~200 req / ~200s per IP) ──
    // Unix-ms timestamps of recent requests, so the sliding window survives restarts and we don't
    // burst fresh into a still-counting window.
    public List<long> SteamApiRequestTimes { get; set; } = [];

    // ── Donate Keys dedup (permanent) ────────────────────────────────
    // Appids whose decryption keys have already been donated. The backend accepts each depot only
    // once per IP, so this is permanent. A donated appid is never re-sent.
    public List<string> DonatedAppIds { get; set; } = [];

    // ── Hardware appid blacklist (refreshed from GitHub, ~14-day TTL) ──
    // Steam "hardware" appids (Deck, Index, controllers, VR) to hide from featured/search.
    public List<long> HardwareAppIds { get; set; } = [];
    public long HardwareAppIdsFetchedAtMs { get; set; } // Unix-ms of last successful fetch; 0 = never

    // ── Loaded-apps notification list (dismissable) ──────────────────
    // Appids the plugin surfaces as "recently loaded" on the store page; cleared on dismiss.
    // Replaces the old Lua backend's loadedappids.txt.
    public List<long> LoadedAppIds { get; set; } = [];

    // ── First-run onboarding ─────────────────────────────────────────
    // True once the user has seen (and dismissed) the welcome overlay, or the app decided they're
    // already set up. Kept in cache (not settings). It's app bookkeeping, not a user preference.
    public bool OnboardingComplete { get; set; }

    // True from the moment a stored "Ost" mode is rewritten to Bst until BST's files are installed over
    // the OST ones. Survives restarts so an offline launch retries.
    public bool OstMigrationPending { get; set; }

    // ── Downloads tab history ────────────────────────────────────────
    // Finished downloads shown in the Downloads tab, newest first, capped. Records only: a queued job
    // holds delegates and can't be serialized, so nothing here is resumable.
    public List<Downloads.DownloadHistoryRecord> DownloadHistory { get; set; } = [];

    // ── Downloaded tool fingerprints (DepotDownloader, Steamless, SteamAutoCrack) ──
    // The release tag last installed, plus when we last asked GitHub. Without these the tools were
    // fetched once by a bare File.Exists check and then pinned forever, which matters now that the
    // DepotDownloader re-pack republishes on every upstream release. CheckedAtMs is Unix-ms; 0 = never.
    public string? DepotDownloaderVersion { get; set; }
    public long DepotDownloaderCheckedAtMs { get; set; }
    public string? SteamlessVersion { get; set; }
    public long SteamlessCheckedAtMs { get; set; }
    public string? SteamAutoCrackVersion { get; set; }
    public long SteamAutoCrackCheckedAtMs { get; set; }

    // The original LuaTools shares this file: what a newer version of it wrote stays when we save.
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>
/// Persists internal app state to %AppData%\LuaToolsGui\cache.json. Distinct from user-facing
/// settings (SettingsService). Use this for values the app records about itself (versions/hashes
/// of installed components, cached lookups), not for choices the user makes.
/// </summary>
public class CacheService
{
    private readonly string _filePath;

    /// <summary>
    /// Serializes every read-modify-write of the cache.
    /// </summary>
    /// <remarks>
    /// Writers now come from several threads at once: the download queue persists history from the
    /// dispatcher whenever an item finishes, while DepotDownloaderService and SteamlessService record
    /// tool versions from background threads mid-download. Two unsynchronized writers could interleave
    /// the file write or lose each other's field, and <see cref="Load"/> silently resets to an empty
    /// cache on a parse failure — which would quietly wipe DonatedAppIds, a list that is permanent by
    /// design because the backend accepts each depot only once per IP.
    /// </remarks>
    private readonly object _gate = new();

    private CacheData _cache = new();

    public CacheService() : this(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LuaToolsGui")) { }

    internal CacheService(string dir)
    {
        _filePath = Path.Combine(dir, "cache.json");
        Load();
    }

    /// <summary>OpenSteamTools: the release tag last installed (for the up-to-date check).</summary>
    public string? OpenSteamToolsInstalledVersion
    {
        get => _cache.OpenSteamToolsInstalledVersion;
        set { _cache.OpenSteamToolsInstalledVersion = string.IsNullOrWhiteSpace(value) ? null : value; Save(); }
    }

    /// <summary>OpenSteamTools: sha256 of the release zip last installed (inner DLL hashes aren't published).</summary>
    public string? OpenSteamToolsInstalledZipDigest
    {
        get => _cache.OpenSteamToolsInstalledZipDigest;
        set { _cache.OpenSteamToolsInstalledZipDigest = string.IsNullOrWhiteSpace(value) ? null : value; Save(); }
    }

    /// <summary>Unix-ms timestamps of recent Steam appdetails requests (rolling rate-limit window).</summary>
    public IReadOnlyList<long> GetSteamApiRequestTimes() => _cache.SteamApiRequestTimes;

    /// <summary>Persist the current rate-limit window (called periodically by the limiter, not per request).</summary>
    public void SaveSteamApiRequestTimes(IEnumerable<long> times)
    {
        _cache.SteamApiRequestTimes = times.ToList();
        Save();
    }

    // ── Donate Keys dedup (permanent) ────────────────────────────────

    /// <summary>Appids whose keys have already been donated (never re-sent).</summary>
    public IReadOnlyCollection<string> GetDonatedAppIds() => _cache.DonatedAppIds;

    public void SaveDonatedAppIds(IEnumerable<string> appIds)
    {
        _cache.DonatedAppIds = appIds.Distinct().ToList();
        Save();
    }

    // ── Hardware appid blacklist ─────────────────────────────────────

    /// <summary>Cached hardware appids to filter out of featured/search.</summary>
    public IReadOnlyList<long> GetHardwareAppIds() => _cache.HardwareAppIds;

    /// <summary>Unix-ms of the last successful blacklist fetch (0 = never), for the TTL check.</summary>
    public long GetHardwareAppIdsFetchedAt() => _cache.HardwareAppIdsFetchedAtMs;

    public void SaveHardwareAppIds(IEnumerable<long> ids, long fetchedAtMs)
    {
        _cache.HardwareAppIds = ids.Distinct().ToList();
        _cache.HardwareAppIdsFetchedAtMs = fetchedAtMs;
        Save(nameof(CacheData.HardwareAppIds)); // a whole new list: it replaces the one in the file
    }

    // ── Loaded-apps notification list ────────────────────────────────

    // All LoadedAppIds access goes through _gate: callers run on install threads (RecordLoaded), HTTP
    // threads (Dismiss/Remove) and the UI, and a save writes the live list out under that same lock.

    /// <summary>Appids surfaced as "recently loaded" on the store page (dismissable). Returns a copy.</summary>
    public IReadOnlyList<long> GetLoadedAppIds()
    {
        lock (_gate) return _cache.LoadedAppIds.ToArray();
    }

    public void SaveLoadedAppIds(IEnumerable<long> ids)
    {
        lock (_gate)
        {
            _cache.LoadedAppIds = ids.Distinct().ToList();
            _loadedCleared = true;
        }
        Save();
    }

    /// <summary>Add one appid atomically (read-modify-write under one lock; two concurrent installs used
    /// to overwrite each other's SaveLoadedAppIds).</summary>
    public void AddLoadedAppId(long id)
    {
        bool changed;
        lock (_gate)
        {
            changed = !_cache.LoadedAppIds.Contains(id);
            if (changed) _cache.LoadedAppIds.Add(id);
            _loadedRemoved.Remove(id);
        }
        if (changed) Save();
    }

    // ── Downloads tab history ────────────────────────────────────────

    /// <summary>Finished downloads, newest first.</summary>
    public IReadOnlyList<Downloads.DownloadHistoryRecord> GetDownloadHistory()
    {
        lock (_gate)
        {
            _lateHistory = []; // the caller has them all from here on
            return _cache.DownloadHistory.ToArray();
        }
    }

    /// <summary>Replace the history, keeping only the newest <paramref name="cap"/> entries. Records read
    /// too late for the caller to know about are kept; use <see cref="ClearDownloadHistory"/> to drop all.</summary>
    public void SaveDownloadHistory(IEnumerable<Downloads.DownloadHistoryRecord> records, int cap = 100)
    {
        lock (_gate)
        {
            _cache.DownloadHistory = records
                .Union(_lateHistory)
                .OrderByDescending(r => r.CompletedAtMs)
                .Take(cap)
                .ToList();
            SaveLocked();
        }
    }

    /// <summary>Forget every finished download, also those in a file that could not be read yet.</summary>
    public void ClearDownloadHistory()
    {
        lock (_gate)
        {
            _cache.DownloadHistory = [];
            _lateHistory = [];
            _historyCleared = true;
            SaveLocked();
        }
    }

    // ── Downloaded tool fingerprints ─────────────────────────────────

    /// <summary>Release tag of the installed DepotDownloader, or null if never recorded.</summary>
    public string? DepotDownloaderVersion
    {
        get => _cache.DepotDownloaderVersion;
        set { _cache.DepotDownloaderVersion = string.IsNullOrWhiteSpace(value) ? null : value; Save(); }
    }

    /// <summary>Unix-ms of the last successful DepotDownloader release check; 0 = never.</summary>
    public long DepotDownloaderCheckedAtMs
    {
        get => _cache.DepotDownloaderCheckedAtMs;
        set { _cache.DepotDownloaderCheckedAtMs = value; Save(); }
    }

    /// <summary>Release tag of the installed Steamless, or null if never recorded.</summary>
    public string? SteamlessVersion
    {
        get => _cache.SteamlessVersion;
        set { _cache.SteamlessVersion = string.IsNullOrWhiteSpace(value) ? null : value; Save(); }
    }

    /// <summary>Unix-ms of the last successful Steamless release check; 0 = never.</summary>
    public long SteamlessCheckedAtMs
    {
        get => _cache.SteamlessCheckedAtMs;
        set { _cache.SteamlessCheckedAtMs = value; Save(); }
    }

    /// <summary>Release tag of the installed SteamAutoCrack, or null if never recorded.</summary>
    public string? SteamAutoCrackVersion
    {
        get => _cache.SteamAutoCrackVersion;
        set { _cache.SteamAutoCrackVersion = string.IsNullOrWhiteSpace(value) ? null : value; Save(); }
    }

    /// <summary>Unix-ms of the last successful SteamAutoCrack release check; 0 = never.</summary>
    public long SteamAutoCrackCheckedAtMs
    {
        get => _cache.SteamAutoCrackCheckedAtMs;
        set { _cache.SteamAutoCrackCheckedAtMs = value; Save(); }
    }

    /// <summary>Clear the loaded-apps notification list (ReadLoadedApps → DismissLoadedApps).</summary>
    public void ClearLoadedAppIds()
    {
        lock (_gate)
        {
            _cache.LoadedAppIds = [];
            _loadedCleared = true;
        }
        Save();
    }

    /// <summary>Remove a single appid from the loaded-apps notification list (e.g. after its Lua is
    /// removed) so a removed game doesn't linger in the "recently added" popup.</summary>
    public void RemoveLoadedAppId(long id)
    {
        bool removed;
        lock (_gate)
        {
            removed = _cache.LoadedAppIds.Remove(id);
            if (!_adopted) removed = _loadedRemoved.Add(id) || removed; // it may be in the file
        }
        if (removed) Save();
    }

    /// <summary>True once the first-run onboarding overlay has been completed (or auto-skipped because the
    /// user is already set up). Persisted so it shows at most once.</summary>
    public bool OnboardingComplete
    {
        get => _cache.OnboardingComplete;
        set { _cache.OnboardingComplete = value; Save(); }
    }

    /// <summary>An ex-OST install still needs BST's files. See UnlockerService.MigrateLegacyOstAsync.</summary>
    public bool OstMigrationPending
    {
        get => _cache.OstMigrationPending;
        set { _cache.OstMigrationPending = value; Save(); }
    }

    private void Load()
    {
        for (int attempt = 0; attempt < 6; attempt++)
        {
            if (attempt > 0) Thread.Sleep(60); // locked for a moment (antivirus, backup)
            if (TryAdoptFile()) return;
        }
    }

    /// <summary>
    /// Take in what is on disk. False while the file is there but cannot be read or set aside: saving then
    /// would erase it, so until this works nothing is written (see <see cref="SaveLocked"/>, which retries).
    /// </summary>
    private bool TryAdoptFile()
    {
        try
        {
            var disk = Parse(File.ReadAllText(_filePath));
            if (_historyCleared) disk.DownloadHistory.Clear();
            if (_loadedCleared) disk.LoadedAppIds.Clear();
            disk.LoadedAppIds.RemoveAll(_loadedRemoved.Contains);
            _lateHistory = disk.DownloadHistory.ToList();
            _cache = Merge(disk, _cache, _assigned);
            return _adopted = true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return _adopted = true; // first run
        }
        catch (JsonException)
        {
            // Unreadable for good. Keep it aside instead of letting the next save erase it.
            try { File.Copy(_filePath, _filePath + ".bad", overwrite: true); }
            catch { return false; }
            return _adopted = true;
        }
        catch { return false; }
    }

    private bool _adopted;

    // What was cleared, removed or set before the file could be read. An empty list or a zero alone does
    // not tell "cleared" from "never loaded", and what the user cleared must not come back.
    private bool _historyCleared, _loadedCleared;
    private readonly HashSet<long> _loadedRemoved = [];
    private readonly HashSet<string> _assigned = [];

    /// <summary>History from the file that whoever keeps the list has not been given yet.</summary>
    private List<Downloads.DownloadHistoryRecord> _lateHistory = [];

    /// <summary>What the file says plus what this session recorded before it could be read. This session
    /// wins where it has a value or is in <paramref name="assigned"/>; lists keep the entries of both.</summary>
    private static CacheData Merge(CacheData disk, CacheData session, HashSet<string> assigned)
    {
        foreach (var p in typeof(CacheData).GetProperties())
        {
            object? mine = p.GetValue(session);
            if (mine is System.Collections.IList items && !assigned.Contains(p.Name))
            {
                var all = (System.Collections.IList)p.GetValue(disk)!;
                foreach (object? item in items)
                    if (!all.Contains(item)) all.Add(item);
            }
            else if (mine is not (null or false or 0L) || assigned.Contains(p.Name)) p.SetValue(disk, mine);
        }
        return disk;
    }

    /// <summary>Deserialize cache.json; a list written as null comes back empty and a null entry is
    /// dropped, instead of crashing whoever reads it later.</summary>
    internal static CacheData Parse(string json)
    {
        var data = JsonSerializer.Deserialize<CacheData>(json) ?? new CacheData();
        foreach (var p in typeof(CacheData).GetProperties())
            if (p.PropertyType.IsGenericType && p.GetValue(data) is null
                && p.PropertyType.GetConstructor(Type.EmptyTypes) is not null)
                p.SetValue(data, Activator.CreateInstance(p.PropertyType));
        data.DownloadHistory.RemoveAll(r => r is null);
        data.DonatedAppIds.RemoveAll(id => id is null);
        return data;
    }

    /// <param name="what">The property being set, filled in by the compiler.</param>
    private void Save([CallerMemberName] string what = "")
    {
        lock (_gate)
        {
            if (!_adopted) _assigned.Add(what);
            SaveLocked();
        }
    }

    private void SaveLocked()
    {
        if (!_adopted && !TryAdoptFile()) return;
        bool empty = _cache.OpenSteamToolsInstalledVersion is null
            && _cache.OpenSteamToolsInstalledZipDigest is null
            && _cache.SteamApiRequestTimes.Count == 0
            && _cache.DonatedAppIds.Count == 0
            && _cache.HardwareAppIds.Count == 0
            && _cache.HardwareAppIdsFetchedAtMs == 0
            && _cache.LoadedAppIds.Count == 0
            && !_cache.OnboardingComplete
            && !_cache.OstMigrationPending
            && _cache.DownloadHistory.Count == 0
            && _cache.DepotDownloaderVersion is null
            && _cache.DepotDownloaderCheckedAtMs == 0
            && _cache.SteamlessVersion is null
            && _cache.SteamlessCheckedAtMs == 0
            && _cache.SteamAutoCrackVersion is null
            && _cache.SteamAutoCrackCheckedAtMs == 0
            && _cache.Extra is not { Count: > 0 };
        if (empty)
        {
            // If it cannot be deleted, write it out empty: what was cleared must not come back next time.
            try { File.Delete(_filePath); return; }
            catch (DirectoryNotFoundException) { return; }
            catch { /* fall through */ }
        }

        // Write-then-move, the same shape SettingsService uses. A bare WriteAllText that is interrupted
        // (crash, power loss, or a second writer) leaves truncated JSON, and Load() answers that by
        // resetting to an empty cache — silently discarding everything, including the permanent
        // DonatedAppIds list. File.Move over an existing file is atomic on NTFS.
        string json = JsonSerializer.Serialize(_cache, new JsonSerializerOptions { WriteIndented = true });
        for (int attempt = 0; ; attempt++)
        {
            try { AtomicFile.WriteAllText(_filePath, json); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt >= 4)
                {
                    // Stays in memory for the next save. Throwing here closed the program.
                    PluginLog.Log($"Cache not saved: {ex.Message}");
                    return;
                }
                Thread.Sleep(40); // locked for a moment (antivirus, backup)
            }
        }
    }
}
