using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using LuaToolsGui.Models;
using LuaToolsGui.Services.Downloads;

namespace LuaToolsGui.Services;

public class ApiException(string message, HttpStatusCode? status = null) : Exception(message)
{
    public HttpStatusCode? Status { get; } = status;
}

public record DownloadedFile(string FilePath, string FileName)
{
    /// <summary>Optional label of the provider that actually served the bytes (e.g. "Ryuu's Manifest"
    /// when the lua.tools request failed and the Ryuu fallback answered). Null = use the caller's source name.</summary>
    public string? Provider { get; init; }
}

/// <summary>One fix listed in Ryuu's Manifest public database (generator.ryuu.lol/files/fixes.json).</summary>
public sealed class RyuuFixEntry
{
    public string GameName { get; set; } = "";
    public string Filename { get; set; } = "";
    public string Url { get; set; } = "";
    public string Size { get; set; } = "";
    public List<string> Badges { get; set; } = new();
}

/// <summary>Typed client for the lua.tools web API, authenticated with a Supabase bearer token.</summary>
public class LuaToolsApiClient(AuthService auth, SteamAppInfoCache appInfo, CoverCache covers)
{
    private readonly HttpClient _http = AppHttp.Create(
        TimeSpan.FromMinutes(5), // large manifest zips on slow connections
        new Uri(AppConfig.ApiBaseUrl));
    // Optional fallback provider (Ryuu's Manifest, generator.ryuu.lol). Separate client so the 5-minute
    // lua.tools timeout and auth headers never apply to it.
    private readonly HttpClient _ryuuHttp = AppHttp.Create(
        TimeSpan.FromSeconds(45),
        new Uri("https://generator.ryuu.lol/"));
    // Ryuu's Manifest fixes database (/files/fixes.json): public list, cached ~10 min.
    private readonly object _ryuuFixesGate = new();
    private Dictionary<long, List<RyuuFixEntry>>? _ryuuFixes;
    private long _ryuuFixesAtMs;
    private long? _ryuuFixesFailedAtMs;

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    // ── Endpoints ───────────────────────────────────────────────────

    public async Task<List<SteamSearchResult>> SearchAsync(string query, CancellationToken ct = default)
    {
        // Calls Steam's public store-search directly (no lua.tools, no auth). Guests can search.
        var url = $"{AppConfig.SteamStoreSearchUrl}?term={Uri.EscapeDataString(query)}&l=english&cc=US";
        var res = await _http.GetAsync(url, ct);
        if (!res.IsSuccessStatusCode) return [];

        var data = await ReadJsonAsync<SteamStoreSearchResponse>(res, ct);
        return (data?.Items ?? [])
            .Take(8)
            .Select(i => new SteamSearchResult
            {
                AppId = i.Id,
                Name = i.Name,
                Icon = i.TinyImage ?? $"https://cdn.cloudflare.steamstatic.com/steam/apps/{i.Id}/capsule_sm_120.jpg",
            })
            .ToList();
    }

    /// <summary>Steam's featured "top sellers" + "new releases" lists for the Add page strips. Public,
    /// no auth. Returns empty lists on any failure (the strips just don't show). Each list keeps only real
    /// games (type 0) that have a capsule image, capped to keep the strips light.</summary>
    public async Task<(List<SteamFeaturedItem> TopSellers, List<SteamFeaturedItem> NewReleases)> GetFeaturedAsync(
        CancellationToken ct = default)
    {
        try
        {
            var res = await _http.GetAsync($"{AppConfig.SteamFeaturedUrl}?cc=us&l=english", ct);
            if (!res.IsSuccessStatusCode) return ([], []);
            var data = await ReadJsonAsync<SteamFeaturedResponse>(res, ct);

            // Steam's featuredcategories genuinely repeats appids within a list (e.g. top_sellers returns
            // the same game 2–3×), so DistinctBy the appid. Keeps the first, preserving Steam's order.
            static List<SteamFeaturedItem> Clean(SteamFeaturedCategory? c) =>
                (c?.Items ?? [])
                    .Where(i => i.Type == 0 && i.Id > 0 && !string.IsNullOrEmpty(i.LargeCapsuleImage))
                    .DistinctBy(i => i.Id)
                    .Take(20)
                    .ToList();

            return (Clean(data?.TopSellers), Clean(data?.NewReleases));
        }
        catch { return ([], []); }
    }

    /// <summary>Public endpoint, no auth required.</summary>
    /// <summary>Game metadata straight from Steam's appdetails (cached to details\&lt;appid&gt;.json via the
    /// throttle, interactive priority), no lua.tools proxy. ANY fetch path funnels through here (normal /
    /// DLC / fast / plugin add), so this is also where the header image gets warmed into covers\.</summary>
    public async Task<GameDetails?> GetDetailsAsync(string appid, CancellationToken ct = default)
    {
        if (!long.TryParse(appid, out long id)) return null;
        var details = await appInfo.ResolveGameDetailsAsync(id, ct);
        if (details is { HeaderImage: { Length: > 0 } img })
            _ = covers.EnsureAsync(id, img, CancellationToken.None); // warm the cover cache (best-effort)
        return details;
    }

    /// <summary>Source name → "available" | "unavailable" | other status.</summary>
    public async Task<Dictionary<string, string>> CheckSourcesAsync(string appid, CancellationToken ct = default)
    {
        // Calls the manifest backend directly (no lua.tools, no auth). The backend is gated
        // by a fixed User-Agent rather than a token, so guests can check availability.
        var req = new HttpRequestMessage(HttpMethod.Get, $"{AppConfig.ManifestBackendUrl}/check_apis?appid={appid}");
        req.Headers.TryAddWithoutValidation("User-Agent", AppConfig.ManifestBackendUserAgent);
        using var res = await _http.SendAsync(req, ct);
        // A non-2xx here is a backend error (429/500/401), not "this game has no sources". Returning []
        // made the add flow report "no source available" instead of retrying / surfacing the failure.
        if (!res.IsSuccessStatusCode)
            throw new HttpRequestException($"Check sources failed ({(int)res.StatusCode})", null, res.StatusCode);
        return await ReadJsonAsync<Dictionary<string, string>>(res, ct) ?? [];
    }

    /// <summary>
    /// The standard lua.tools daily download usage (25/day), counted live from the user_downloads
    /// table via Supabase REST. The same source the website reads. RLS scopes it to the signed-in
    /// user, so no user id is needed. Null on failure / not signed in.
    /// </summary>
    // Invariant: under a Thai interface the year is Buddhist, under a Finnish one ':' becomes '.'.
    internal static string StartOfDayUtc(DateTime utcNow) =>
        utcNow.Date.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);

    public async Task<StandardUsage?> GetStandardUsageAsync(CancellationToken ct = default)
    {
        try
        {
            // Count today's rows without fetching them: HEAD + Prefer: count=exact → Content-Range header.
            var todayUtc = StartOfDayUtc(DateTime.UtcNow);
            string url = $"{AppConfig.SupabaseUrl}/rest/v1/user_downloads" +
                         $"?select=appid&downloaded_at=gte.{Uri.EscapeDataString(todayUtc)}";

            var req = new HttpRequestMessage(HttpMethod.Head, url);
            req.Headers.TryAddWithoutValidation("apikey", AppConfig.SupabaseAnonKey);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await auth.GetValidAccessTokenAsync());
            req.Headers.TryAddWithoutValidation("Prefer", "count=exact");

            using var res = await _http.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode) return null;

            // Content-Range: "0-24/25"  (or "*/0" when empty). The count is after the slash.
            string? range = res.Content.Headers.TryGetValues("Content-Range", out var v) ? v.FirstOrDefault()
                          : (res.Headers.TryGetValues("Content-Range", out var hv) ? hv.FirstOrDefault() : null);
            int used = 0;
            if (range is not null && range.Split('/') is [_, var countStr] && int.TryParse(countStr, out int c))
                used = c;
            return new StandardUsage(used, AppConfig.DailyDownloadLimit);
        }
        catch
        {
            return null; // decorative, never block on it
        }
    }

    public async Task<SupporterStatus?> GetSupporterStatusAsync(CancellationToken ct = default)
    {
        try
        {
            var res = await SendAsync(HttpMethod.Get, "/api/me/supporter-status", ct);
            return await ReadJsonAsync<SupporterStatus>(res, ct);
        }
        catch { return null; }
    }

    /// <summary>The signed-in user's LuaCloud paste key ("lc_..."). Creates one if they have none yet.
    /// Throws <see cref="ApiException"/> with the server's message (e.g. "LuaCloud is a Supporter perk.").</summary>
    public async Task<string> GetLuaCloudKeyAsync(CancellationToken ct = default)
    {
        HttpResponseMessage res;
        try { res = await SendAsync(HttpMethod.Post, "/api/luacloud", ct, content: JsonContent("show-key")); }
        catch (ApiException e) when (e.Status == HttpStatusCode.NotFound)
        {
            res = await SendAsync(HttpMethod.Post, "/api/luacloud", ct, content: JsonContent("create-key"));
        }
        var data = await ReadJsonAsync<LuaCloudKeyResponse>(res, ct);
        return data?.Token ?? throw new ApiException(string.Format(Resources.Strings.Api_Err_RequestFailed, (int)res.StatusCode));

        static StringContent JsonContent(string action) =>
            new(JsonSerializer.Serialize(new { action }), System.Text.Encoding.UTF8, "application/json");
    }

    private record LuaCloudKeyResponse(string? Token);

    public async Task<DlcInfo?> GetDlcInfoAsync(string appid, string baseAppId, CancellationToken ct = default)
    {
        var res = await SendAsync(HttpMethod.Get, $"/api/dlc/info?appid={appid}&base={baseAppId}", ct);
        return await ReadJsonAsync<DlcInfo>(res, ct);
    }

    public Task<DownloadedFile> DownloadManifestAsync(
        string appid, string source, string? gameName,
        IProgress<DownloadProgress>? progress, CancellationToken ct = default)
    {
        string url = $"/api/manifest/download?appid={appid}&source={Uri.EscapeDataString(source)}";
        if (!string.IsNullOrEmpty(gameName)) url += $"&game_name={Uri.EscapeDataString(gameName)}";
        return DownloadFileAsync(url, $"{appid}.zip", progress, ct);
    }

    /// <summary>
    /// Optional fallback for the lua.tools daily limit: Ryuu's Manifest public API (generator.ryuu.lol).
    /// Downloads the generated manifest bundle for an appid with the user's own auth_key (X-Auth-Key
    /// header, never logged): GET api/download/{appid}?file_type=manifest returns a ZIP with
    /// &lt;appid&gt;.lua (with ACTIVE setManifestid pins) plus the depot .manifest files, exactly what the
    /// LuaTools manifest pipeline installs through LuaInstaller.InstallZip. The bare ?file_type=lua
    /// endpoint returns a lua whose setManifestid lines are commented out and carries no manifests, which
    /// made Steam install only depots that happened to be cached in depotcache (e.g. GTA Vice City DE
    /// installed only the 283 MB shared redistributable depot and missed the game depot).
    /// No lua.tools quota is involved; Ryuu's account limits and terms apply to its service.
    /// When Ryuu has nothing generated yet (404), asks for generation once (/request?appid=) and retries
    /// once after a short wait.
    /// </summary>
    public async Task<DownloadedFile> DownloadRyuuLuaAsync(
        string appid, string authKey, IProgress<DownloadProgress>? progress, CancellationToken ct = default)
    {
        async Task<HttpResponseMessage> GetAsync(string relative)
        {
            var req = new HttpRequestMessage(HttpMethod.Get, relative);
            req.Headers.TryAddWithoutValidation("X-Auth-Key", authKey);
            req.Headers.TryAddWithoutValidation("User-Agent", "BetterLuaTools");
            return await _ryuuHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        }

        string url = $"api/download/{Uri.EscapeDataString(appid)}?file_type=manifest";
        var res = await GetAsync(url);
        if (res.StatusCode == HttpStatusCode.NotFound)
        {
            res.Dispose();
            // Best-effort generation request; a failure here is reported by the retry below.
            try
            {
                using var rreq = new HttpRequestMessage(HttpMethod.Get, $"request?appid={Uri.EscapeDataString(appid)}");
                rreq.Headers.TryAddWithoutValidation("X-Auth-Key", authKey);
                rreq.Headers.TryAddWithoutValidation("User-Agent", "BetterLuaTools");
                using var rres = await _ryuuHttp.SendAsync(rreq, ct);
                await Task.Delay(TimeSpan.FromSeconds(5), ct); // give the generator a moment before one retry
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { /* generation is best-effort */ }
            res = await GetAsync(url);
        }
        if (!res.IsSuccessStatusCode)
        {
            string message = $"Ryuu's Manifest: HTTP {(int)res.StatusCode}";
            try
            {
                string body = await res.Content.ReadAsStringAsync(ct);
                body = body.Trim();
                if (body.Length > 0) message += " - " + (body.Length > 200 ? body.Substring(0, 200) : body);
            }
            catch { /* non-text error body */ }
            var status = res.StatusCode;
            res.Dispose();
            throw new ApiException(message, status);
        }
        try
        {
            DownloadedFile file = await HttpFileDownloader.SaveResponseAsync(res, $"{appid}.zip", progress, ct);
            // Never hand a non-zip body (error page, JSON, bare lua) to InstallZip.
            bool isZip = false;
            try
            {
                using var fs = File.OpenRead(file.FilePath);
                int b0 = fs.ReadByte(), b1 = fs.ReadByte();
                isZip = b0 == 'P' && b1 == 'K';
            }
            catch { }
            if (!isZip)
            {
                HttpFileDownloader.DeleteStaged(file.FilePath);
                throw new ApiException("Ryuu's Manifest: " + Resources.Strings.Fixes_Toast_DownloadFailed_Body);
            }
            return file with { Provider = "Ryuu's Manifest" };
        }
        finally { res.Dispose(); }
    }

    // ── Ryuu's Manifest fixes (generator.ryuu.lol/fixes) ─────────────────────────

    private async Task<Dictionary<long, List<RyuuFixEntry>>> GetRyuuFixesDatabaseAsync(CancellationToken ct)
    {
        Task<Dictionary<long, List<RyuuFixEntry>>> loading;
        lock (_ryuuFixesGate)
        {
            if (_ryuuFixes is not null && Environment.TickCount64 - _ryuuFixesAtMs < 600_000) return _ryuuFixes;
            // Ryuu just failed: do not make every page visit wait for it again. Keep serving the last list.
            if (_ryuuFixesFailedAtMs is { } failed && Environment.TickCount64 - failed < 60_000)
                return _ryuuFixes ?? [];
            // The request belongs to nobody in particular: a page that gives up after a few seconds must not
            // stop it, nor make it count as a failure of Ryuu's.
            if (_ryuuFetch is null or { IsCompleted: true }) _ryuuFetch = Task.Run(LoadRyuuFixesAsync);
            loading = _ryuuFetch;
        }
        return await loading.WaitAsync(ct);
    }

    private Task<Dictionary<long, List<RyuuFixEntry>>>? _ryuuFetch;

    private async Task<Dictionary<long, List<RyuuFixEntry>>> LoadRyuuFixesAsync()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try { return await FetchRyuuFixesDatabaseAsync(limit.Token); }
        catch
        {
            lock (_ryuuFixesGate)
            {
                _ryuuFixesFailedAtMs = Environment.TickCount64;
                if (_ryuuFixes is not null) return _ryuuFixes;
            }
            throw;
        }
    }

    private async Task<Dictionary<long, List<RyuuFixEntry>>> FetchRyuuFixesDatabaseAsync(CancellationToken ct)
    {
        using var res = await _ryuuHttp.GetAsync("files/fixes.json", HttpCompletionOption.ResponseHeadersRead, ct);
        if (!res.IsSuccessStatusCode)
            throw new ApiException($"Ryuu's Manifest: fixes list HTTP {(int)res.StatusCode}", res.StatusCode);
        await using var stream = await res.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var map = new Dictionary<long, List<RyuuFixEntry>>();
        if (doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                if (el.ValueKind != JsonValueKind.Object) continue;
                if (!el.TryGetProperty("appid", out var aidEl)) continue;
                string aidText = aidEl.ValueKind == JsonValueKind.String ? (aidEl.GetString() ?? "") : aidEl.GetRawText();
                if (!long.TryParse(aidText, out long appId)) continue;
                if (!el.TryGetProperty("fixes", out var fixesEl) || fixesEl.ValueKind != JsonValueKind.Array) continue;
                string gameName = el.TryGetProperty("name", out var gn) && gn.ValueKind == JsonValueKind.String ? (gn.GetString() ?? "") : "";
                var list = new List<RyuuFixEntry>();
                foreach (var fx in fixesEl.EnumerateArray())
                {
                    if (fx.ValueKind != JsonValueKind.Object) continue;
                    string filename = fx.TryGetProperty("filename", out var fn) && fn.ValueKind == JsonValueKind.String ? (fn.GetString() ?? "") : "";
                    string href = fx.TryGetProperty("href", out var hr) && hr.ValueKind == JsonValueKind.String ? (hr.GetString() ?? "") : "";
                    if (string.IsNullOrWhiteSpace(filename)) continue;
                    if (string.IsNullOrWhiteSpace(href)) href = "https://generator.ryuu.lol/fixes/" + Uri.EscapeDataString(filename);
                    var entry = new RyuuFixEntry
                    {
                        GameName = gameName,
                        Filename = filename,
                        Url = href,
                        Size = fx.TryGetProperty("size", out var sz) && sz.ValueKind == JsonValueKind.String ? (sz.GetString() ?? "") : "",
                    };
                    if (fx.TryGetProperty("badges", out var bg) && bg.ValueKind == JsonValueKind.Array)
                        foreach (var b in bg.EnumerateArray())
                            if (b.ValueKind == JsonValueKind.String && b.GetString() is { Length: > 0 } bs) entry.Badges.Add(bs);
                    list.Add(entry);
                }
                if (list.Count > 0) map[appId] = list;
            }
        }
        lock (_ryuuFixesGate) { _ryuuFixes = map; _ryuuFixesAtMs = Environment.TickCount64; _ryuuFixesFailedAtMs = null; }
        return map;
    }

    /// <summary>The whole public Ryuu list by appid, for the Fixes page. Empty on any failure.</summary>
    public async Task<IReadOnlyDictionary<long, List<RyuuFixEntry>>> GetAllRyuuFixesAsync(CancellationToken ct = default)
    {
        try { return await GetRyuuFixesDatabaseAsync(ct); }
        catch (Exception ex)
        {
            PluginLog.Log($"Ryuu fixes list failed: {ex.Message}");
            return new Dictionary<long, List<RyuuFixEntry>>();
        }
    }

    /// <summary>Ryuu's Manifest fixes for an appid (public list from generator.ryuu.lol/files/fixes.json;
    /// listing needs no auth, downloading each fix uses the user's auth_key). Cached ~10 min.
    /// Empty on any failure (the lua.tools fixes list stays authoritative).</summary>
    public async Task<List<RyuuFixEntry>> GetRyuuFixesAsync(long appId, CancellationToken ct = default)
    {
        try
        {
            var map = await GetRyuuFixesDatabaseAsync(ct);
            return map.TryGetValue(appId, out var list) ? list : new List<RyuuFixEntry>();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            PluginLog.Log($"Ryuu fixes list failed: {ex.Message}");
            return new List<RyuuFixEntry>();
        }
    }

    /// <summary>Download URL for a Ryuu fix, from the cached fixes list (falls back to the canonical
    /// /fixes/<filename> path). Only Ryuu's own https host is accepted (the href comes from remote JSON).</summary>
    public async Task<string> ResolveRyuuFixUrlAsync(long appId, string filename, CancellationToken ct = default)
    {
        var list = await GetRyuuFixesAsync(appId, ct);
        var hit = list.FirstOrDefault(e => string.Equals(e.Filename, filename, StringComparison.OrdinalIgnoreCase));
        string href = hit?.Url ?? ("https://generator.ryuu.lol/fixes/" + Uri.EscapeDataString(filename));
        if (!Uri.TryCreate(href, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !string.Equals(uri.Host, "generator.ryuu.lol", StringComparison.OrdinalIgnoreCase))
            throw new ApiException("Ryuu's Manifest: " + Resources.Strings.Fixes_Toast_DownloadFailed_Body);
        return uri.AbsoluteUri;
    }

    /// <summary>Download a Ryuu's Manifest fix zip with the user's auth_key (X-Auth-Key). Counts toward
    /// the user's own Ryuu daily limit (50/day on the free tier). Throws ApiException on non-2xx.</summary>
    public async Task<DownloadedFile> DownloadRyuuFixAsync(
        long appId, string filename, string url, string authKey,
        IProgress<DownloadProgress>? progress, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("X-Auth-Key", authKey);
        req.Headers.TryAddWithoutValidation("User-Agent", "BetterLuaTools");
        using var res = await _ryuuHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!res.IsSuccessStatusCode)
        {
            string message = $"Ryuu's Manifest: HTTP {(int)res.StatusCode}";
            try
            {
                string body = (await res.Content.ReadAsStringAsync(ct)).Trim();
                if (body.Length > 0) message += " - " + (body.Length > 200 ? body.Substring(0, 200) : body);
            }
            catch { /* non-text body */ }
            throw new ApiException(message, res.StatusCode);
        }
        string safe = string.Concat(Path.GetFileName(filename).Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        if (string.IsNullOrWhiteSpace(safe)) safe = $"{appId}_fix.zip";
        if (!safe.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) safe += ".zip";
        return await HttpFileDownloader.SaveResponseAsync(res, safe, progress, ct);
    }

    /// <summary>
    /// One depot's raw <c>.manifest</c> by id, so a depot download no longer depends on Steam happening
    /// to have the file in its depotcache.
    /// </summary>
    /// <remarks>
    /// Unlike every other endpoint here the ids go in the PATH, not the query string. Auth is the same
    /// Bearer token as the rest, and the response is raw bytes on 200 / a JSON error otherwise, which
    /// <see cref="SendAsync"/> already turns into an <see cref="ApiException"/>.
    ///
    /// <para>This one writes no history row and does NOT consume the daily download cap. It is instead
    /// limited to 120 requests per 10 minutes per user, and only cache misses count. A large game is
    /// ~20 depots, comfortably inside that — which is why manifests are fetched lazily per depot at
    /// download time rather than eagerly when the picker opens.</para>
    /// </remarks>
    public Task<DownloadedFile> DownloadDepotManifestAsync(
        long depotId, string manifestId,
        IProgress<DownloadProgress>? progress, CancellationToken ct = default)
        => DownloadFileAsync($"/api/givemethemanifestpunk/{depotId}/{manifestId}",
                             $"{depotId}_{manifestId}.manifest", progress, ct);

    public Task<DownloadedFile> GenerateDlcAsync(
        string appid, string baseAppId, string? gameName,
        IProgress<DownloadProgress>? progress, CancellationToken ct = default)
    {
        string url = $"/api/dlc/generate?appid={appid}&base={baseAppId}";
        if (!string.IsNullOrEmpty(gameName)) url += $"&game_name={Uri.EscapeDataString(gameName)}";
        return DownloadFileAsync(url, $"{appid}.lua", progress, ct);
    }

    // ── Denuvo fixes ────────────────────────────────────────────────

    /// <summary>Public. Every game that has at least one Denuvo fix, plus the tag catalogue.</summary>
    public async Task<DenuvoListingsResponse?> GetDenuvoListingsAsync(CancellationToken ct = default)
    {
        var res = await _http.GetAsync("/api/denuvo/listings", ct);
        if (!res.IsSuccessStatusCode) return null;
        return await ReadJsonAsync<DenuvoListingsResponse>(res, ct);
    }

    /// <summary>Public. One game's fixes (id/title/desc/tags + which download slots exist).</summary>
    public async Task<DenuvoFixesResponse?> GetDenuvoFixesAsync(string appid, CancellationToken ct = default)
    {
        var res = await _http.GetAsync($"/api/denuvo/fixes?appid={Uri.EscapeDataString(appid)}", ct);
        if (!res.IsSuccessStatusCode) return null; // 404 = no fixes for this appid
        return await ReadJsonAsync<DenuvoFixesResponse>(res, ct);
    }

    /// <summary>
    /// Auth: download a fix's "manifest" or "fix" slot. The endpoint returns a short-lived signed
    /// R2 URL (counts toward 25/day); we then fetch the file from that URL. Caller must be signed in.
    /// </summary>
    public async Task<DownloadedFile> DownloadDenuvoAsync(
        string fixId, string slot, string fallbackName,
        IProgress<DownloadProgress>? progress, CancellationToken ct = default)
    {
        // 1. Ask the API for a signed URL (auth + daily-limit gate live here).
        var res = await SendAsync(HttpMethod.Get,
            $"/api/denuvo/download?fix={Uri.EscapeDataString(fixId)}&slot={Uri.EscapeDataString(slot)}", ct);
        var signed = await ReadJsonAsync<DenuvoDownloadResponse>(res, ct);
        if (string.IsNullOrWhiteSpace(signed?.Url))
            throw new ApiException(Resources.Strings.Api_Err_EmptyDownloadLink);

        // 2. Fetch the file from R2 (no auth header: the signed URL carries its own credentials).
        return await DownloadFromUrlAsync(signed.Url, fallbackName, progress, ct);
    }

    // ── Plumbing ────────────────────────────────────────────────────

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method, string url, CancellationToken ct,
        HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead, HttpContent? content = null)
    {
        // All callers of SendAsync are login-gated endpoints; the caller ensures the user is signed in.
        var req = new HttpRequestMessage(method, url) { Content = content };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await auth.GetValidAccessTokenAsync());

        var res = await _http.SendAsync(req, completion, ct);
        if (res.IsSuccessStatusCode) return res;

        string message = string.Format(Resources.Strings.Api_Err_RequestFailed, (int)res.StatusCode);
        try
        {
            var err = JsonSerializer.Deserialize<ApiError>(await res.Content.ReadAsStringAsync(ct), JsonOpts);
            // Deliberately NOT localized: this text comes from the lua.tools API, which serves English
            // only. There is no key to look up, and a server message is more specific than our generic
            // fallback, so it wins. The fallback above and the 401 case below are the localizable parts.
            if (!string.IsNullOrWhiteSpace(err?.Error)) message = err.Error;
        }
        catch { /* non-JSON error body */ }

        if (res.StatusCode == HttpStatusCode.Unauthorized) message = Resources.Strings.Api_Err_SessionExpired;
        throw new ApiException(message, res.StatusCode);
    }

    private static async Task<T?> ReadJsonAsync<T>(HttpResponseMessage res, CancellationToken ct) =>
        JsonSerializer.Deserialize<T>(await res.Content.ReadAsStringAsync(ct), JsonOpts);

    private async Task<DownloadedFile> DownloadFileAsync(
        string url, string fallbackName, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        var res = await SendAsync(HttpMethod.Get, url, ct, HttpCompletionOption.ResponseHeadersRead);
        return await HttpFileDownloader.SaveResponseAsync(res, fallbackName, progress, ct);
    }

    /// <summary>Download a file from an absolute URL with NO auth header (e.g. a signed R2 link).</summary>
    private async Task<DownloadedFile> DownloadFromUrlAsync(
        string url, string fallbackName, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        // New request (not via SendAsync) so no Bearer header and the absolute URL isn't prefixed.
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!res.IsSuccessStatusCode)
            throw new ApiException(string.Format(Resources.Strings.Api_Err_DownloadFailed, (int)res.StatusCode), res.StatusCode);
        return await HttpFileDownloader.SaveResponseAsync(res, fallbackName, progress, ct);
    }
}
