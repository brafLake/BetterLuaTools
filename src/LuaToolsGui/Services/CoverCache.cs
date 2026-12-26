using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;

namespace LuaToolsGui.Services;

/// <summary>
/// Caches Steam cover images on disk so each is downloaded once, then loaded locally/offline.
/// Dedups concurrent downloads and remembers appids with no cover (so they stop retrying).
/// </summary>
public class CoverCache
{
    private readonly string _coversDir;

    // Reject only truncated/empty bodies. We don't gate on a size threshold: some legit covers are
    // tiny (e.g. Undertale 391540's header.jpg is ~5 KB. Mostly black, highly compressible), and a
    // size gate wrongly rejected them. Validity is decided by JPEG magic bytes instead (see IsJpeg).
    private const int MinValidBytes = 512;

    // Steam's grey "Header Capsule" placeholder. The predictable CDN URL
    // (cdn.../steam/apps/<id>/header.jpg) serves this static image for apps that have no CDN header yet
    // (typically newer releases, e.g. Silent Hill f 2947440). It's a *valid* JPEG, so the magic-byte
    // check passes and it would otherwise be cached as the cover. We fingerprint it exactly (byte length
    // + SHA-256) and reject it so the caller falls back to the appdetails header_image (the real art).
    private const int PlaceholderLength = 9816;
    private const string PlaceholderSha256 =
        "732ec27f2af650fe079f1c83b0bb0c712a322dc175f383504176724675ad2700";

    /// <summary>True if these bytes are Steam's "Header Capsule" placeholder (not a real cover).</summary>
    private static bool IsHeaderCapsulePlaceholder(byte[] b)
    {
        if (b.Length != PlaceholderLength) return false;
        var hash = Convert.ToHexString(SHA256.HashData(b));
        return hash.Equals(PlaceholderSha256, StringComparison.OrdinalIgnoreCase);
    }

    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<(long AppId, string Url), Lazy<Task<string?>>> _inFlight = new();
    private readonly ConcurrentDictionary<long, byte> _noCover = new(); // appids with no usable cover (this session)
    private readonly ConcurrentDictionary<string, byte> _noImage = new(); // urls the server answered, without a cover

    public CoverCache() : this(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LuaToolsGui", "covers"),
        AppHttp.Create(TimeSpan.FromSeconds(20))) { }

    /// <summary>For tests: its own folder and its own server.</summary>
    internal CoverCache(string coversDir, HttpClient http)
    {
        _coversDir = coversDir;
        _http = http;
    }

    private string PathFor(long appid) => Path.Combine(_coversDir, $"{appid}.jpg");

    /// <summary>True if the bytes start with the JPEG magic number (FF D8 FF).</summary>
    private static bool IsJpeg(byte[] b) => b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF;

    /// <summary>Local cover path if already cached, else null. A cover cached as the grey "Header
    /// Capsule" placeholder by an older build is purged here so it re-resolves to the real art (cheap:
    /// only files whose length exactly matches the placeholder get hashed).</summary>
    public string? GetLocalPath(long appid)
    {
        string p = PathFor(appid);
        if (!File.Exists(p)) return null;

        try
        {
            if (new FileInfo(p).Length == PlaceholderLength &&
                IsHeaderCapsulePlaceholder(File.ReadAllBytes(p)))
            {
                File.Delete(p);
                return null; // stale placeholder removed → caller re-resolves via header_image
            }
        }
        catch { /* if we can't check/delete, just use what's there */ }

        return p;
    }

    /// <summary>True if we already determined this appid has no usable cover (don't keep retrying).</summary>
    public bool IsKnownMissing(long appid) => _noCover.ContainsKey(appid);

    /// <summary>Remember that an appid has no cover from any source, so we stop attempting it.</summary>
    public void MarkMissing(long appid) => _noCover[appid] = 0;

    /// <summary>True when the server did answer for this address and there is no cover there. False after a
    /// timeout, a server error or a failed write: those say nothing about the cover, so try again later.</summary>
    public bool HasNoImage(string url) => _noImage.ContainsKey(url);

    /// <summary>
    /// Return the cached cover path, downloading from <paramref name="remoteUrl"/> first if needed.
    /// Rejects too-small responses (placeholder / error pages). Concurrent calls share one download.
    /// </summary>
    public async Task<string?> EnsureAsync(long appid, string remoteUrl, CancellationToken ct = default)
    {
        string path = PathFor(appid);
        if (File.Exists(path)) return path;
        if (string.IsNullOrWhiteSpace(remoteUrl) || HasNoImage(remoteUrl)) return null;

        // One download per cover even if asked concurrently (prefetch + page view). It belongs to nobody in
        // particular, so a caller that gives up stops waiting without taking the others down with it.
        var key = (appid, remoteUrl);
        var mine = new Lazy<Task<string?>>(() => DownloadAsync(path, remoteUrl));
        var shared = _inFlight.GetOrAdd(key, mine);
        try { return await shared.Value.WaitAsync(ct); }
        catch (OperationCanceledException) { return null; }
        finally
        {
            if (shared.Value.IsCompleted)
                _inFlight.TryRemove(new KeyValuePair<(long, string), Lazy<Task<string?>>>(key, shared));
        }
    }

    /// <summary>Never throws. Null leaves the choice of a fallback to the caller; <see cref="HasNoImage"/>
    /// tells an absent cover from a failed download.</summary>
    private async Task<string?> DownloadAsync(string path, string remoteUrl)
    {
        try
        {
            byte[] bytes = await _http.GetByteArrayAsync(remoteUrl).ConfigureAwait(false);
            // A real cover is a JPEG. Reject error/HTML bodies that slip through with a 200 by checking the
            // magic bytes, not the size. The predictable CDN URL can also serve Steam's grey placeholder (a
            // valid JPEG): reject it so the caller falls back to the real appdetails header_image.
            if (bytes.Length < MinValidBytes || !IsJpeg(bytes) || IsHeaderCapsulePlaceholder(bytes))
            {
                _noImage[remoteUrl] = 0;
                return null;
            }

            AtomicFile.WriteAllBytes(path, bytes);
            return path;
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            _noImage[remoteUrl] = 0;
            return null;
        }
        catch
        {
            return null; // offline / server error / write error
        }
    }
}
