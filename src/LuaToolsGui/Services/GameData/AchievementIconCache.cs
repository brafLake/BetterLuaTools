using System.IO;
using System.Net.Http;

namespace LuaToolsGui.Services.GameData;

/// <summary>
/// Achievement icons, downloaded once and kept on disk.
/// </summary>
/// <remarks>
/// Steam doesn't keep these anywhere usable: not in the install folder, not in
/// <c>appcache/librarycache/&lt;app&gt;/</c> (game art plus the game's own icon only), and not in the CEF cache
/// in <c>%LOCALAPPDATA%\Steam</c>. SAM downloads them too. They're content-addressed by hash, so a cached
/// file never goes stale. Fetched through <see cref="AppHttp"/>, so the Cloudflare DNS fallback applies.
/// </remarks>
public class AchievementIconCache
{
    private readonly string _root;
    private readonly HttpClient _http;

    public AchievementIconCache() : this(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LuaToolsGui", "achievement-icons"),
        AppHttp.Create(TimeSpan.FromSeconds(15))) { }

    /// <summary>For tests: its own folder and its own server.</summary>
    internal AchievementIconCache(string root, HttpClient http)
    {
        _root = root;
        _http = http;
    }

    // A game can have hundreds of achievements; don't open hundreds of connections at once.
    private readonly SemaphoreSlim _gate = new(6);

    /// <summary>Local path for an icon URL, downloading it if needed. Null if it can't be had.</summary>
    public async Task<string?> GetAsync(string? url, CancellationToken ct = default)
    {
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Segments.Length < 2) return null;

        // .../images/apps/<appid>/<hash>.jpg — keep both, so icons stay grouped by game on disk.
        string app = uri.Segments[^2].TrimEnd('/');
        string file = uri.Segments[^1];
        if (file.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || app.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return null;

        string path = Path.Combine(_root, app, file);
        if (File.Exists(path)) return path;

        await _gate.WaitAsync(ct);
        try
        {
            if (File.Exists(path)) return path; // another row fetched it while this one waited
            byte[] bytes = await _http.GetByteArrayAsync(uri, ct);
            // Several rows can share one icon and arrive here together: each needs its own temp file.
            AtomicFile.WriteAllBytes(path, bytes);
            return path;
        }
        catch (OperationCanceledException) { throw; }
        catch { return File.Exists(path) ? path : null; } // offline / 404: the row just shows no icon
        finally { _gate.Release(); }
    }
}
