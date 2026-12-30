using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace LuaToolsGui.Services;

/// <summary>
/// Bulk appid → name lookup. Primary source is the Morrenus app list (a single static JSON,
/// ~341k entries incl. delisted apps, no rate limit); falls back to Steam's GetAppList.
/// Cached to disk and refreshed periodically. Used for game names; covers come from elsewhere.
/// </summary>
public class SteamAppListCache
{
    private const string MorrenusUrl = "https://applist.morrenus.xyz/";
    private const string SteamUrl = "https://api.steampowered.com/ISteamApps/GetAppList/v2/";

    private readonly string _cacheFile;
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(14);

    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<long, string> _names = new();
    private Task? _loadTask;
    private readonly object _loadGate = new();
    private long _loadStartedAtMs;
    private long _retryAfterMs = 60_000;
    private volatile bool _current; // false: nothing, or an old list standing in until a download works

    public SteamAppListCache() : this(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LuaToolsGui", "steam-applist.json"),
        AppHttp.Create(TimeSpan.FromSeconds(60))) { }

    /// <summary>For tests: its own file, its own server and no wait between attempts.</summary>
    internal SteamAppListCache(string cacheFile, HttpClient http, long retryAfterMs = 60_000)
    {
        _cacheFile = cacheFile;
        _http = http;
        _retryAfterMs = retryAfterMs;
    }

    public string? GetName(long appid) => _names.TryGetValue(appid, out var n) ? n : null;

    /// <summary>Ensure the name list is loaded (from disk, or downloaded once). Safe to call repeatedly.</summary>
    public Task EnsureLoadedAsync()
    {
        lock (_loadGate)
        {
            // Offline, or both sources down: a finished attempt is not final, try again later.
            if (_loadTask is null || (_loadTask.IsCompleted && !_current
                                      && Environment.TickCount64 - _loadStartedAtMs >= _retryAfterMs))
            {
                bool first = _loadTask is null;
                _loadStartedAtMs = Environment.TickCount64;
                _loadTask = LoadAsync();
                // An old list is good enough to show meanwhile; nobody has to wait for the new one.
                if (!first && !_names.IsEmpty) return Task.CompletedTask;
            }
            return _loadTask;
        }
    }

    private async Task LoadAsync()
    {
        // Fresh disk cache → use it.
        try
        {
            // A date in the future comes from a clock that was wrong, and would never get old.
            if (File.Exists(_cacheFile) && DateTime.UtcNow - File.GetLastWriteTimeUtc(_cacheFile) is var age
                && age > TimeSpan.FromDays(-1) && age < MaxAge)
            {
                var map = JsonSerializer.Deserialize<Dictionary<long, string>>(await File.ReadAllTextAsync(_cacheFile));
                if (map is { Count: > 0 })
                {
                    foreach (var (k, v) in map) _names[k] = v;
                    _current = true;
                    return;
                }
            }
        }
        catch { /* fall through to download */ }

        // Download fresh: Morrenus first (reliable, includes delisted), then Steam as a fallback.
        if (await TryDownloadAsync(MorrenusUrl, flatArray: true) ||
            await TryDownloadAsync(SteamUrl, flatArray: false))
        {
            _current = true;
            await SaveAsync();
            return;
        }

        // Both sources failed: fall back to a stale cache if we have one.
        try
        {
            if (_names.IsEmpty && File.Exists(_cacheFile))
            {
                var map = JsonSerializer.Deserialize<Dictionary<long, string>>(await File.ReadAllTextAsync(_cacheFile));
                if (map is not null) foreach (var (k, v) in map) _names[k] = v;
            }
        }
        catch { /* give up. Names fall back to lua-parsed / appid */ }
    }

    /// <summary>Download one source. Morrenus is a flat [{appid,name}]; Steam nests under applist.apps.</summary>
    private async Task<bool> TryDownloadAsync(string url, bool flatArray)
    {
        try
        {
            await using var stream = await _http.GetStreamAsync(url);
            using var doc = await JsonDocument.ParseAsync(stream);
            var apps = flatArray
                ? doc.RootElement
                : doc.RootElement.GetProperty("applist").GetProperty("apps");

            // Parsed apart: a source that breaks halfway must not leave its scraps behind to be saved as
            // the whole catalogue.
            var parsed = new Dictionary<long, string>();
            foreach (var app in apps.EnumerateArray())
            {
                long id = app.GetProperty("appid").GetInt64();
                string? name = app.GetProperty("name").GetString();
                if (!string.IsNullOrWhiteSpace(name)) parsed[id] = name;
            }
            foreach (var (k, v) in parsed) _names[k] = v;
            return parsed.Count > 0;
        }
        catch
        {
            return false;
        }
    }

    private async Task SaveAsync()
    {
        try
        {
            await Task.Run(() => AtomicFile.WriteAllText(_cacheFile, JsonSerializer.Serialize(_names)));
        }
        catch { /* best effort */ }
    }
}
