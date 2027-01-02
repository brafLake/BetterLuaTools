using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using LuaToolsGui.Models;
using LuaToolsGui.Services.Downloads;
using LuaToolsGui.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LuaToolsGui.Services;

public class HttpServerService : IHostedService
{
    private readonly LuaInstaller _installer;
    private readonly SteamService _steam;
    private readonly CacheService _cache;
    private readonly IServiceProvider _services;
    private readonly ILogger<HttpServerService> _log;
    private HttpListener? _listener;
    private CancellationTokenSource? _appCts;
    private readonly SemaphoreSlim _bigPictureRestartGate = new(1, 1);

    // appid -> the queue item for its manifest download. Retained after completion so a late poll from
    // the store-page popup still sees "done" (the previous DownloadState dictionary behaved the same way).
    private readonly ConcurrentDictionary<long, Services.Downloads.DownloadItem> _downloads = new();
    private List<ApiSource> _apiSources = new();
    private bool _apiSourcesLoaded = false;

    // Big Picture mod: LuaTools "fixes" (Denuvo / Online-Fix / Rockstar / generic...) applied straight
    // from the GamepadUI game page. One tracker per (appid, fixId); the actual work runs in the shared
    // DownloadQueue (so the desktop Downloads page shows it too) and status is derived from its items.
    private readonly ConcurrentDictionary<string, BpmFixTracker> _bpmFixJobs = new();
    // When a fix still being looked up was cancelled, by the same key.
    private readonly ConcurrentDictionary<string, long> _fixCancelledAt = new();
    private readonly object _bpmFixJobsGate = new();
    private readonly ConcurrentDictionary<string, Task<JobResult>> _bpmReverts = new();
    private static readonly TimeSpan RevertAnswerTimeout = TimeSpan.FromSeconds(8);
    private readonly DenuvoFixLookup _fixLookup;

    private static readonly string TempDir = Path.Combine(Path.GetTempPath(), "LuaTools", "downloads");
    private const string ManifestBackendUrl = "http://167.235.229.108/check_apis";

    public HttpServerService(LuaInstaller installer, SteamService steam, CacheService cache,
        IServiceProvider services, ILogger<HttpServerService> logger)
    {
        _installer = installer;
        _steam = steam;
        _cache = cache;
        _services = services;
        _log = logger;
        _fixLookup = new DenuvoFixLookup((appId, ct) => _services.GetRequiredService<LuaToolsApiClient>()
            .GetDenuvoFixesAsync(appId.ToString(CultureInfo.InvariantCulture), ct));
        Directory.CreateDirectory(TempDir);
    }

    private void LoadApiSources()
    {
        if (_apiSourcesLoaded) return;
        _apiSourcesLoaded = true;

        string[] candidates =
        {
            Path.Combine(AppContext.BaseDirectory, "public", "api.json"),
            Path.Combine(AppContext.BaseDirectory, "api.json"),
        };
        foreach (var path in candidates)
        {
            if (File.Exists(path))
            {
                try
                {
                    var json = File.ReadAllText(path);
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("api_list", out var list))
                    {
                        _apiSources = new();
                        foreach (var entry in list.EnumerateArray())
                        {
                            var name = entry.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                            var url = entry.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
                            var successCode = entry.TryGetProperty("success_code", out var sc) ? sc.GetInt32() : 200;
                            var enabled = !entry.TryGetProperty("enabled", out var en) || en.GetBoolean();
                            if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(url) && enabled)
                                _apiSources.Add(new ApiSource(name, url, successCode));
                        }
                    }
                    _log.LogInformation("Loaded {Count} API sources from api.json", _apiSources.Count);
                    return;
                }
                catch (Exception ex)
                {
                    _log.LogWarning("Failed to parse api.json: {Message}", ex.Message);
                }
            }
        }
        _log.LogWarning("api.json not found, using fallback sources");
        _apiSources = new()
        {
            new("Ryuu", "http://167.235.229.108/<appid>", 200),
            new("Sushi", "https://raw.githubusercontent.com/sushi-dev55-alt/sushitools-games-repo-alt/refs/heads/main/<appid>.zip", 200),
        };
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _appCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try { _listener = Listen(Prefix, ReserveAddress); }
        catch (Exception ex)
        {
            _log.LogError(ex, "Failed to start HTTP server on :6767");
            PluginLog.Log($"Port 6767 not available, the buttons in Steam will not work: {ex.Message}");
            PortTaken = true;
        }

        var token = _appCts.Token;
        _ = Task.Run(async () =>
        {
            _listener ??= await ListenWhenFreeAsync(Prefix, TimeSpan.FromSeconds(10), token);
            if (_listener is null) return;
            if (token.IsCancellationRequested) { _listener.Close(); return; }
            _log.LogInformation("HTTP server listening on http://127.0.0.1:6767");
            await ListenLoop(token);
        }, token);
        return Task.CompletedTask;
    }

    private const string Prefix = "http://127.0.0.1:6767/";

    /// <summary>True when the port could not be taken at startup, so the person has to be told.</summary>
    public bool PortTaken { get; private set; }

    /// <summary>Whoever holds the port may let it go (another copy closing, a second Windows user signing
    /// out). Never asks for administrator rights. Null when cancelled first.</summary>
    internal static async Task<HttpListener?> ListenWhenFreeAsync(string prefix, TimeSpan every, CancellationToken ct)
    {
        while (true)
        {
            try { await Task.Delay(every, ct); }
            catch (OperationCanceledException) { return null; }
            try { return Listen(prefix, _ => { }); }
            catch (HttpListenerException) { }
        }
    }

    private const int ErrorAccessDenied = 5;

    /// <summary>A reservation, which asks for administrator rights, only helps when Windows refused the
    /// address: not when another program already holds the port.</summary>
    internal static HttpListener Listen(string prefix, Action<string> reserve)
    {
        try { return Open(prefix); }
        catch (HttpListenerException ex) when (ex.ErrorCode == ErrorAccessDenied)
        {
            reserve(prefix);
            return Open(prefix);
        }

        // A listener that failed to start is closed for good, so each attempt takes a new one.
        static HttpListener Open(string prefix)
        {
            var listener = new HttpListener();
            listener.Prefixes.Add(prefix);
            listener.Start();
            return listener;
        }
    }

    private void ReserveAddress(string prefix)
    {
        _log.LogWarning("HttpListener could not start on 127.0.0.1:6767, attempting netsh reservation");
        // By SDDL: the name "Everyone" does not exist on a Windows in another language.
        var psi = new System.Diagnostics.ProcessStartInfo("netsh", $"http add urlacl url={prefix} sddl=D:(A;;GX;;;WD)")
        {
            Verb = "runas",
            UseShellExecute = true,
            CreateNoWindow = true,
        };
        System.Diagnostics.Process.Start(psi)?.WaitForExit(3000);
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _appCts?.Cancel();
        try { _listener?.Stop(); } catch { }
        return Task.CompletedTask;
    }

    private async Task ListenLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener?.IsListening == true)
        {
            try
            {
                var ctx = await _listener.GetContextAsync().WaitAsync(ct);
                _ = Task.Run(() => HandleRequest(ctx), ct);
            }
            catch (OperationCanceledException) { break; }
            catch (HttpListenerException) { break; }
            catch { }
        }
    }

    private async Task HandleRequest(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var resp = ctx.Response;

        SetCors(resp);
        resp.ContentType = "application/json; charset=utf-8";

        try
        {
            string? path = req.Url?.AbsolutePath.TrimEnd('/');
            // CSRF gate: a random web page must not be able to drive this local API via <img>/fetch.
            if (!IsTrustedCaller(req))
            {
                resp.StatusCode = 403;
                await resp.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(JsonErr("Forbidden")));
                return;
            }
            // Log everything except the noisy status polls.
            if (path is not null && !IsPoll(path))
                PluginLog.Log($"HTTP {req.HttpMethod} {path}");
            (int status, string body) = path switch
            {
                // Answer CORS preflight FIRST. Otherwise it matches a POST route (the
                // matchers ignore method) and returns non-2xx, so the browser blocks the
                // real request (this is why JSON POSTs like /add-source did nothing).
                _ when req.HttpMethod == "OPTIONS" => (204, ""),
                var p when MatchGet(req.HttpMethod, p, "/has/{appid}", out var id) => await HandleHas(AppIdOf(id)),
                // Steam-plugin headless add: reflects the app's real DownloadViewModel.
                var p when MatchPost(req.HttpMethod, p, "/add/{appid}", out var id) => await HandleAdd(AppIdOf(id), req),
                var p when MatchGet(req.HttpMethod, p, "/add-status/{appid}", out var id) => HandleAddStatus(AppIdOf(id)),
                var p when MatchPost(req.HttpMethod, p, "/add-source/{appid}", out var id) => await HandleAddSource(AppIdOf(id), req),
                var p when MatchPost(req.HttpMethod, p, "/check-sources/{appid}", out var id) => await HandleCheckSources(AppIdOf(id)),
                var p when MatchPost(req.HttpMethod, p, "/download/{appid}", out var id) => await HandleDownload(AppIdOf(id), req),
                var p when MatchGet(req.HttpMethod, p, "/download-status/{appid}", out var id) => HandleStatus(AppIdOf(id)),
                var p when MatchPost(req.HttpMethod, p, "/cancel/{appid}", out var id) => HandleCancel(AppIdOf(id)),
                var p when MatchPost(req.HttpMethod, p, "/remove/{appid}", out var id) => await HandleRemove(AppIdOf(id)),
                // DLCs released after the game was added.
                var p when MatchGet(req.HttpMethod, p, "/new-dlc/{appid}", out var id) => await HandleGetNewDlc(AppIdOf(id)),
                var p when MatchPost(req.HttpMethod, p, "/update-dlc/{appid}", out var id) => await HandleUpdateDlc(AppIdOf(id), req),
                // Big Picture mod: LuaTools fixes (Denuvo/OnlineFix/Rockstar/generic) for the game page.
                var p when MatchGet(req.HttpMethod, p, "/fixes/{appid}", out var id) => await HandleGetFixes(AppIdOf(id)),
                var p when MatchPost(req.HttpMethod, p, "/fixes/{appid}/apply", out var id) => await HandleApplyFix(AppIdOf(id), req),
                var p when MatchGet(req.HttpMethod, p, "/fixes/{appid}/status", out var id) => HandleFixStatus(AppIdOf(id), req),
                var p when MatchPost(req.HttpMethod, p, "/fixes/{appid}/cancel", out var id) => await HandleCancelFix(AppIdOf(id), req),
                var p when MatchPost(req.HttpMethod, p, "/fixes/{appid}/revert", out var id) => await HandleRevertFix(AppIdOf(id), req),
                var p when MatchPost(req.HttpMethod, p, "/open/fix/{appid}", out var id) => HandleOpenFix(AppIdOf(id)),
                // Big Picture mod: open a hot-added app's page in Big Picture without restarting Steam.
                var p when MatchPost(req.HttpMethod, p, "/open-app/{appid}", out var id) => HandleOpenAppPage(AppIdOf(id)),
                "/open/settings" when req.HttpMethod == "POST" => HandleOpenSettings(),
                "/open-url" when req.HttpMethod == "POST" => await HandleOpenUrl(req),
                "/restart-steam" when req.HttpMethod == "POST" => HandleRestartSteam(),
                "/restart-steam-bigpicture" when req.HttpMethod == "POST" => await HandleRestartSteamBigPicture(req),
                "/check-updates" when req.HttpMethod == "POST" => await HandleCheckUpdates(),
                "/loaded-apps" when req.HttpMethod == "GET" => await HandleReadLoadedApps(),
                "/loaded-apps" when req.HttpMethod == "POST" => HandleDismissLoadedApps(),
                "/api-list" when req.HttpMethod == "GET" => HandleApiList(),
                "/icon" when req.HttpMethod == "GET" => HandleIcon(),
                _ => (404, JsonErr("Not found")),
            };

            resp.StatusCode = status;
            var bytes = Encoding.UTF8.GetBytes(body);
            await resp.OutputStream.WriteAsync(bytes);
        }
        catch (FormatException) { resp.StatusCode = 400; await resp.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(JsonErr("invalid appid"))); }
        catch (Exception ex)
        {
            _log.LogWarning("HTTP handler failed: {Message}", ex.Message);
            resp.StatusCode = 500;
            var body = Encoding.UTF8.GetBytes(JsonErr("Internal error"));
            await resp.OutputStream.WriteAsync(body);
        }
        finally
        {
            resp.Close();
        }
    }

    /// <summary>Asked several times a second while something runs: logging them buries everything else.</summary>
    internal static bool IsPoll(string path) =>
        path.StartsWith("/add-status/", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("/download-status/", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("/has/", StringComparison.OrdinalIgnoreCase)
        || (path.StartsWith("/fixes/", StringComparison.OrdinalIgnoreCase) && path.EndsWith("/status", StringComparison.OrdinalIgnoreCase));

    /// <summary>An id from the address, or 400 for anything that is no Steam appid.</summary>
    private static long AppIdOf(string text) =>
        SteamAppId.TryParse(text, out long id) ? id : throw new FormatException("invalid appid");

    private static bool MatchGet(string? method, string? path, string pattern, out string id) =>
        MatchRoute("GET", method, path, pattern, out id);

    private static bool MatchPost(string? method, string? path, string pattern, out string id) =>
        MatchRoute("POST", method, path, pattern, out id);

    // The HTTP method is part of the route match: MatchPost used to be an alias of MatchGet, so a
    // cross-site <img src="http://127.0.0.1:6767/remove/730"> could trigger destructive handlers.
    private static bool MatchRoute(string expectedMethod, string? method, string? path, string pattern, out string id)
    {
        id = "";
        if (!string.Equals(method, expectedMethod, StringComparison.OrdinalIgnoreCase) || path is null) return false;
        var parts = pattern.TrimEnd('/').Split('/');
        var pathParts = path.Split('/');
        if (parts.Length != pathParts.Length) return false;
        string? captured = null;
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].StartsWith("{")) { captured = pathParts[i]; continue; }
            if (!string.Equals(parts[i], pathParts[i], StringComparison.OrdinalIgnoreCase)) return false;
        }
        if (string.IsNullOrEmpty(captured)) return false;
        id = captured;
        return true;
    }

    // Reject browser requests coming from other origins (CSRF): the loopback API can modify Steam
    // files. The LuaTools CEF bridge and local tools (curl/PowerShell) do not send a foreign Origin /
    // Sec-Fetch-Site, so they keep working; our own Steam/loopback pages are allowed too.
    private static bool IsTrustedCaller(HttpListenerRequest req)
    {
        string? site = req.Headers["Sec-Fetch-Site"];
        if (!string.IsNullOrEmpty(site) &&
            !site.Equals("none", StringComparison.OrdinalIgnoreCase) &&
            !site.Equals("same-origin", StringComparison.OrdinalIgnoreCase) &&
            !site.Equals("same-site", StringComparison.OrdinalIgnoreCase))
            return false;
        string? origin = req.Headers["Origin"];
        if (!string.IsNullOrEmpty(origin))
        {
            if (!Uri.TryCreate(origin, UriKind.Absolute, out var u)) return false;
            if (u.IsLoopback) return true;
            return u.Host.Equals("steamloopback.host", StringComparison.OrdinalIgnoreCase)
                || u.Host.Equals("store.steampowered.com", StringComparison.OrdinalIgnoreCase)
                || u.Host.EndsWith(".steampowered.com", StringComparison.OrdinalIgnoreCase)
                || u.Host.Equals("steamcommunity.com", StringComparison.OrdinalIgnoreCase)
                || u.Host.EndsWith(".steamcommunity.com", StringComparison.OrdinalIgnoreCase);
        }
        return true;
    }

    // ── Endpoint handlers ─────────────────────────────────────────────

    private Task<(int, string)> HandleHas(long appId)
    {
        var exists = _installer.ReadInstalledLua(appId) != null;
        // Steam has the game's manifest until its files are gone.
        bool installed = new SteamLibraryService(_steam).GetInstallDir(appId) is not null;
        // A DLC another game's lua already unlocks needs no lua of its own.
        return Task.FromResult((200, !exists && IncludedIn(appId) is { } includedIn
            ? Json(new { success = true, exists, installed, includedIn })
            : Json(new { success = true, exists, installed })));
    }

    private long? IncludedIn(long appId)
    {
        if (_steam.StPlugInDir is not { } dir || !Directory.Exists(dir)) return null;
        foreach (string path in Directory.GetFiles(dir, "*.lua"))
        {
            if (!path.EndsWith(".lua", StringComparison.OrdinalIgnoreCase)
                || !long.TryParse(Path.GetFileNameWithoutExtension(path), out long owner) || owner == appId) continue;
            if (LuaFileParser.Parse(path, owner)?.Entries.Any(e => e.Id == appId) == true) return owner;
        }
        return null;
    }

    // ── Steam-plugin add: drive + reflect the real DownloadViewModel ──

    /// <summary>Trigger the fully headless add (PluginAddService. Dynamic sources, Hubcap, key-gating,
    /// usage, FastFetch auto-download). Uses services only; the app window is never touched.</summary>
    private async Task<(int, string)> HandleAdd(long appId, HttpListenerRequest req)
    {
        // The store page passes the game name it already displays, so PluginAddService can skip a
        // lua.tools /details lookup. Best-effort: a missing/blank name just falls back to a fetch.
        string? name = null;
        try
        {
            using var reader = new StreamReader(req.InputStream, req.ContentEncoding);
            var json = JsonSerializer.Deserialize<JsonElement>(await reader.ReadToEndAsync());
            if (json.ValueKind == JsonValueKind.Object && json.TryGetProperty("name", out var n))
                name = n.GetString();
        }
        catch { }
        _services.GetRequiredService<PluginAddService>().Start(appId, name);
        return (200, Json(new { success = true }));
    }

    /// <summary>Serialize the headless add state so the plugin popup mirrors what the app would show.</summary>
    private (int, string) HandleAddStatus(long appId)
    {
        var svc = _services.GetRequiredService<PluginAddService>();
        var st = svc.GetState(appId);
        // installed = completed THIS add (from the service state), not merely "a lua exists on disk":
        // for a re-add the old lua is still there, and disk-based installed made the popup declare
        // success before the download had even started. luaOnDisk is informational only.
        bool onDisk = _installer.ReadInstalledLua(appId) != null;
        if (st is null)
            return (200, Json(new { success = true, checking = false, sourcesLoaded = false, sources = Array.Empty<object>(), installed = false, luaOnDisk = onDisk, stateAvailable = false }));
        bool completed = !st.Busy && !st.InstallFailed && st.InstallStatus != null;

        var sources = st.Sources.Select(s => (object)new
        {
            name = s.Name,
            displayName = s.DisplayName,
            status = s.Status,
            available = s.Available,
            canDownload = s.CanDownload,
            locked = s.Locked,
            needsKey = s.NeedsKey,
            stats = s.Stats,
            downloading = s.Downloading,
            progress = s.Progress,
            indeterminate = s.Indeterminate,
        }).ToList();

        return (200, Json(new
        {
            success = true,
            appid = st.AppId,
            checking = st.Checking,
            fastFetch = st.FastFetch,
            sourcesLoaded = st.SourcesLoaded,
            sources,
            installStatus = st.InstallStatus,
            // On its own because installStatus is a sentence in the app's language; the pages use Steam's.
            provider = st.InstallProvider,
            installFailed = st.InstallFailed,
            error = st.Error,
            installed = completed,
            // Only for a DLC update: how many were added; 0 = the source does not have them yet.
            dlcAdded = st.DlcAdded,
            // Chosen DLCs that did not get in.
            dlcMissing = st.DlcAdded is null || st.Dlc is null ? null
                : st.Dlc.LeftOut.Select(d => new { appid = d.AppId, name = d.Name }),
            busy = st.Busy,
            luaOnDisk = onDisk,
            stateAvailable = true,
        }));
    }

    // The page gives up after 20 s; a check still running then shows up on the next visit.
    private static readonly TimeSpan NewDlcPatience = TimeSpan.FromSeconds(8);

    private async Task<(int, string)> HandleGetNewDlc(long appId)
    {
        var list = await _services.GetRequiredService<DlcUpdateService>().ListAsync(appId, NewDlcPatience);
        return (200, Json(new
        {
            success = true,
            dlc = list.New.Select(d => new { appid = d.AppId, name = d.Name }),
            all = list.All.Select(d => new { appid = d.AppId, name = d.Name, state = d.State }),
            cost = list.Cost,
            perDlc = list.PerDlc,
            pending = list.Pending,
        }));
    }

    private async Task<(int, string)> HandleUpdateDlc(long appId, HttpListenerRequest req) =>
        await StartDlcUpdate(appId, await ReadRequestBodyAsync(req));

    /// <summary>Body: <c>{dlc?: [appid, …]}</c>; without the list every missing DLC is added.</summary>
    private async Task<(int, string)> StartDlcUpdate(long appId, string body)
    {
        HashSet<long>? chosen = null;
        try
        {
            using var json = JsonDocument.Parse(body);
            if (json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty("dlc", out var list) && list.ValueKind == JsonValueKind.Array)
                chosen = list.EnumerateArray()
                    .Select(e => long.TryParse(e.ToString(), out long id) ? id : 0).ToHashSet();
        }
        catch (JsonException) { /* no body: everything missing */ }
        string? code = await _services.GetRequiredService<DlcUpdateService>().StartAsync(appId, chosen);
        return (200, code is null ? Json(new { success = true }) : Json(new { success = false, code }));
    }

    /// <summary>Plugin picked a source by name (FastFetch-off path) → download+install it headlessly.</summary>
    private async Task<(int, string)> HandleAddSource(long appId, HttpListenerRequest req)
    {
        string body;
        using (var reader = new StreamReader(req.InputStream, req.ContentEncoding))
            body = await reader.ReadToEndAsync();
        string source = "";
        try
        {
            var json = JsonSerializer.Deserialize<JsonElement>(body);
            if (json.ValueKind == JsonValueKind.Object && json.TryGetProperty("source", out var s))
                source = s.GetString() ?? "";
        }
        catch { }
        PluginLog.Log($"/add-source/{appId} body='{body}' parsed source='{source}'");
        if (string.IsNullOrWhiteSpace(source)) return (400, JsonErr("source is required"));

        _services.GetRequiredService<PluginAddService>().Pick(appId, source);
        return (200, Json(new { success = true }));
    }

    private async Task<(int, string)> HandleCheckSources(long appId)
    {
        // Dynamic source list from the app's real manifest backend (same call the app's
        // DownloadViewModel uses). Sources have no per-source URL. Downloads go through
        // the app's authenticated proxy by source NAME (see HandleDownload).
        try
        {
            var api = _services.GetRequiredService<LuaToolsApiClient>();
            var statuses = await api.CheckSourcesAsync(appId.ToString());
            var results = statuses
                .Select(kv => (object)new { name = kv.Key, available = kv.Value == "available", url = (string?)null })
                .ToList();
            return (200, Json(new { success = true, results }));
        }
        catch (Exception ex)
        {
            return (200, Json(new { success = false, error = ex.Message, results = Array.Empty<object>() }));
        }
    }

    private async Task<(int, string)> HandleDownload(long appId, HttpListenerRequest req)
    {
        string body;
        using (var reader = new StreamReader(req.InputStream, req.ContentEncoding))
            body = await reader.ReadToEndAsync();

        var json = JsonSerializer.Deserialize<JsonElement>(body);
        // Download is by source NAME (the app's authenticated proxy resolves it). Accept
        // "source" or legacy "apiName".
        string source = json.TryGetProperty("source", out var s) ? s.GetString() ?? ""
            : json.TryGetProperty("apiName", out var a) ? a.GetString() ?? "" : "";

        if (string.IsNullOrWhiteSpace(source))
            return (400, JsonErr("source is required"));

        // The queue's DedupeKey is the real duplicate guard; this keeps the documented 409 contract.
        var queue = _services.GetRequiredService<Services.Downloads.DownloadQueue>();
        if (queue.FindActive($"manifest:{appId}") is not null)
            return (409, JsonErr("Download already in progress for this app"));

        var jobs = _services.GetRequiredService<Services.Downloads.ManifestJobFactory>();
        _downloads[appId] = queue.Enqueue(jobs.CreateManifestJob(appId, null, source, needsKey: false));

        return (200, Json(new { success = true }));
    }

    /// <summary>
    /// Project a queue item onto the EXACT JSON the store-page plugin already expects. The field names
    /// and the status vocabulary are a published contract consumed by luatools.js (via main.lua's
    /// GetAddViaLuaToolsStatus), so nothing here may drift.
    /// </summary>
    private (int, string) HandleStatus(long appId)
    {
        if (!_downloads.TryGetValue(appId, out var item))
            return (200, Json(new { success = true, state = (object?)null }));

        var snap = item.Snapshot;
        var status = snap.Status;
        bool done = status == Services.Downloads.DownloadStatus.Completed;
        var (bytesRead, totalBytes) = LegacyBytes(snap);

        var payload = new
        {
            status = StatusWireName(status),
            bytesRead,
            totalBytes,
            currentApi = item.SubTitle,
            apiErrors = (object?)null, // nothing ever populated this
            error = status is Services.Downloads.DownloadStatus.Failed
                                or Services.Downloads.DownloadStatus.Cancelled ? snap.Message : null,
            installedPath = (string?)null,
            success = done,
            api = done ? item.SubTitle : null,
        };
        return (200, Json(new { success = true, state = payload }));
    }

    /// <summary>
    /// The wire vocabulary. Note "failed", NOT "error": the plugin's startPolling shows its failure UI
    /// on "failed", and the old DownloadState comment claiming "error" was simply wrong.
    /// </summary>
    private static string StatusWireName(Services.Downloads.DownloadStatus s) => s switch
    {
        Services.Downloads.DownloadStatus.Queued => "queued",
        Services.Downloads.DownloadStatus.Downloading => "downloading",
        Services.Downloads.DownloadStatus.AwaitingConfirmation => "processing",
        Services.Downloads.DownloadStatus.Installing => "processing",
        Services.Downloads.DownloadStatus.Completed => "done",
        Services.Downloads.DownloadStatus.Cancelled => "cancelled",
        _ => "failed",
    };

    /// <summary>
    /// Real byte counts when the response had a Content-Length. When it did not, fall back to exactly
    /// what this endpoint used to synthesize (0 of 100) rather than 0/0, so an unknown-length download
    /// renders no worse in the popup than it did before.
    /// </summary>
    private static (long BytesRead, long TotalBytes) LegacyBytes(Services.Downloads.DownloadItem.DownloadSnapshot snap) =>
        snap.TotalBytes is > 0 ? (snap.BytesRead, snap.TotalBytes.Value) : (0L, 100L);

    /// <summary>
    /// Cancel this app's in-flight manifest download.
    /// </summary>
    /// <remarks>
    /// Resolved through the queue rather than this class's own dictionary, which means it now also
    /// cancels adds started by the store-page popup's own pipeline (PluginAddService, /add/{appid}).
    /// Those share the DedupeKey "manifest:{appid}" but never touched _downloads, so before the queue
    /// existed this endpoint silently did nothing for them and the download ran on after the popup closed.
    /// </remarks>
    private (int, string) HandleCancel(long appId)
    {
        // Abort an in-flight source check too: cancelling only the queue item let a slow check finish
        // later and auto-download the lua anyway (a cancelled add went on to install after ~25 s).
        try { _services.GetRequiredService<PluginAddService>().Cancel(appId); } catch { }
        var queue = _services.GetRequiredService<Services.Downloads.DownloadQueue>();
        var item = queue.FindActive($"manifest:{appId}");
        if (item is null) return (200, Json(new { success = true, message = "Nothing to cancel" }));

        queue.Cancel(item);
        return (200, Json(new { success = true }));
    }

    private static readonly TimeSpan RemoveWaitsForInstall = TimeSpan.FromSeconds(4);

    private async Task<(int, string)> HandleRemove(long appId)
    {
        try
        {
            // Stop any in-flight add first: otherwise the download finishes later and re-installs
            // the lua the user just removed.
            try { _services.GetRequiredService<PluginAddService>().Cancel(appId); } catch { }
            IReadOnlyList<Services.Downloads.DownloadItem> active = [];
            try
            {
                var q = _services.GetRequiredService<Services.Downloads.DownloadQueue>();
                active = q.CancelLuaWriters(appId);
                // An install that already started runs to its end and would write the lua again.
                if (active.Count > 0)
                    await Task.WhenAny(Task.WhenAll(active.Select(i => i.Completion)), Task.Delay(RemoveWaitsForInstall));
            }
            catch { }
            var deleted = _installer.Remove(appId);
            // One that takes longer than that would still bring the game back: taken out when it ends.
            if (active.Any(i => !i.Completion.IsCompleted))
                _ = Task.Run(() => App.RemoveAgainAsync(_installer, _services.GetRequiredService<Services.Downloads.DownloadQueue>(), appId, active));
            return (200, Json(new { success = true, deleted, count = deleted.Count }));
        }
        catch (Exception ex)
        {
            return (500, JsonErr(ex.Message));
        }
    }

    // Big Picture mod: open the Big Picture page of an app that was just hot-added (no Steam restart).
    // The CEF injector keeps re-sending steam://open/games/details/<appid> until the GamepadUI window
    // shows that app's page (or the timeout expires).
    private (int, string) HandleOpenAppPage(long appId)
    {
        if (appId <= 0 || appId > uint.MaxValue) return (400, JsonErr("invalid appid"));
        CefInjectorService.RequestOpenAppNow(appId);
        return (200, Json(new { success = true }));
    }

    // ── App-owned actions (surface the LuaTools GUI window; it does the real work) ──

    /// <summary>Open the Fixes page for a game (same as the fix:// protocol).</summary>
    private (int, string) HandleOpenFix(long appId)
    {
        return OnUiThread(() =>
        {
            var window = _services.GetRequiredService<MainWindow>();
            var fixes = _services.GetRequiredService<FixesViewModel>();
            window.RestoreFromTray();
            window.NavigateToFixes();
            _ = fixes.OpenForAppIdAsync(appId);
        });
    }

    /// <summary>Surface the app's own Settings page (replaces the plugin's settings panel).</summary>
    private (int, string) HandleOpenSettings()
    {
        return OnUiThread(() =>
        {
            var window = _services.GetRequiredService<MainWindow>();
            window.RestoreFromTray();
            window.NavigateToSettings();
        });
    }

    private (int, string) HandleRestartSteam()
    {
        CefInjectorService.ClearPendingOpenApp();
        var ok = _steam.RestartSteam();
        return (200, Json(ok
            ? new { success = true, error = (string?)null }
            : new { success = false, error = (string?)"Failed to restart Steam" }));
    }

    // Big Picture mod: relaunch steam.exe with -gamepadui so the client comes back in Big Picture.
    // Optional JSON body {"appid": N}: after the restart, the CEF injector reopens that game's library
    // page (steam://open/games/details/<appid>) as soon as CDP answers again, so the user lands on the
    // native Install/Play button in Big Picture instead of having to find the game in the library.
    private async Task<(int, string)> HandleRestartSteamBigPicture(HttpListenerRequest req)
    {
        using var reader = new StreamReader(req.InputStream, req.ContentEncoding);
        var body = await reader.ReadToEndAsync();
        if (!BigPictureRestartRequest.TryParseAppId(body, out var appId))
            return (400, Json(new { success = false, error = "Invalid appid" }));

        if (!await _bigPictureRestartGate.WaitAsync(0))
            return (409, Json(new { success = false, error = "Steam restart already in progress" }));

        try
        {
            // A restart without an app must also cancel any previous pending navigation.
            CefInjectorService.ClearPendingOpenApp();
            var ok = await Task.Run(() => _steam.RestartSteamBigPicture(appId));
            if (ok && appId > 0) CefInjectorService.RequestOpenAppAfterRestart(appId);
            return (200, Json(ok
                ? new { success = true, error = (string?)null }
                : new { success = false, error = (string?)"Failed to restart Steam in Big Picture" }));
        }
        finally { _bigPictureRestartGate.Release(); }
    }

    private async Task<(int, string)> HandleOpenUrl(HttpListenerRequest req)
    {
        string body;
        using (var reader = new StreamReader(req.InputStream, req.ContentEncoding))
            body = await reader.ReadToEndAsync();

        string url = "";
        try
        {
            var json = JsonSerializer.Deserialize<JsonElement>(body);
            if (json.ValueKind == JsonValueKind.Object && json.TryGetProperty("url", out var u))
                url = u.GetString() ?? "";
        }
        catch { /* fall through to validation */ }

        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return (400, JsonErr("Invalid URL"));

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
            return (200, Json(new { success = true }));
        }
        catch (Exception ex)
        {
            return (500, JsonErr(ex.Message));
        }
    }

    private async Task<(int, string)> HandleCheckUpdates()
    {
        var updates = _services.GetRequiredService<UpdateService>();
        var reply = await UpdateReply(updates.CheckAndStageAsync(), () => updates.StagedVersion, TimeSpan.FromSeconds(15));

        // Then the exact same update flow as Steam-open (app + plugin, with the sync app-restart), so the
        // button can't leave the backend out of sync with a freshly updated plugin. It may restart the app:
        // the answer has to be on its way first. Fall back to the plugin check if the flow isn't wired yet.
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(2));
            if (App.RunUpdateFlow is { } flow) await flow();
            else await _services.GetRequiredService<PluginInstallerService>().AutoUpdateAsync();
        });
        return reply;
    }

    /// <summary>What the page tells the user. Without a message there is nothing new, which the page says in
    /// Steam's language.</summary>
    internal static async Task<(int, string)> UpdateReply(Task<UpdateCheckResult> check, Func<string?> version, TimeSpan limit)
    {
        try
        {
            var result = await check.WaitAsync(limit);
            return (200, result switch
            {
                UpdateCheckResult.UpToDate => Json(new { success = true }),
                UpdateCheckResult.Ready => Json(new { success = true, message = string.Format(Resources.Strings.Settings_Update_Ready, version()) }),
                UpdateCheckResult.NotInstalled => Json(new { success = true, message = Resources.Strings.Settings_Update_DevBuild }),
                _ => Json(new { success = false, error = Resources.Strings.Err_UpdateServerUnreachable }),
            });
        }
        catch (Exception)
        {
            return (200, Json(new { success = false, error = Resources.Strings.Err_UpdateServerUnreachable }));
        }
    }

    private async Task<(int, string)> HandleReadLoadedApps()
    {
        var ids = _cache.GetLoadedAppIds();
        // Resolve appid → game name so the plugin's "Added Games" popup shows names, not just numbers
        // (it renders item.name || item.appid). Names are best-effort. A missing one falls back to the id.
        var names = _services.GetRequiredService<SteamAppListCache>();
        // The page stops waiting after 20 s, and the first download of the list can take longer.
        try { await names.EnsureLoadedAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
        catch { /* offline / not cached yet → ids only */ }
        var apps = ids.Select(id => new { appid = id, name = names.GetName(id) }).ToList();
        return (200, Json(new { success = true, apps }));
    }

    private (int, string) HandleDismissLoadedApps()
    {
        _cache.ClearLoadedAppIds();
        return (200, Json(new { success = true }));
    }

    /// <summary>Marshal a fire-and-forget UI action onto the WPF dispatcher and ack immediately.</summary>
    private (int, string) OnUiThread(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null) return (500, JsonErr("App not ready"));
        dispatcher.InvokeAsync(() =>
        {
            try { action(); }
            catch (Exception ex) { _log.LogWarning("UI action failed: {Message}", ex.Message); }
        });
        return (200, Json(new { success = true }));
    }

    private (int, string) HandleApiList()
    {
        LoadApiSources();
        var apis = _apiSources.Select((s, i) => new { name = s.Name, index = i }).ToList();
        return (200, Json(new { success = true, apis }));
    }

    private (int, string) HandleIcon()
    {
        try
        {
            // The icon is inside the exe, not beside it.
            using var icon = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/icon.ico")).Stream;
            using var bytes = new MemoryStream();
            icon.CopyTo(bytes);
            return (200, Json(new { success = true, dataUrl = "data:image/x-icon;base64," + Convert.ToBase64String(bytes.ToArray()) }));
        }
        catch
        {
            return (200, Json(new { success = false, dataUrl = "" }));
        }
    }

    // ── Download worker ───────────────────────────────────────────────

    // ── Big Picture mod: LuaTools fixes ───────────────────────────────

    // The page gives up on the fixes list after 8 s and on starting a fix after 15 s, so both providers
    // have to answer well before that.
    private static readonly TimeSpan RyuuFixListTimeout = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan FixListPatience = TimeSpan.FromSeconds(6.5);
    private static readonly TimeSpan ApplyPatience = TimeSpan.FromSeconds(12);

    private static string FixJobKey(long appId, string fixId) =>
        appId.ToString(CultureInfo.InvariantCulture) + ":" + fixId;

    private static async Task<string> ReadRequestBodyAsync(HttpListenerRequest req)
    {
        using var reader = new StreamReader(req.InputStream, req.ContentEncoding);
        return await reader.ReadToEndAsync();
    }

    /// <summary>Ryuu's Manifest fixes for this appid as DenuvoFix entries (ids "ryuu:&lt;filename&gt;"),
    /// offered only when the user configured a Ryuu auth_key and the provider mode is not "off".
    /// Listing comes from the public fixes.json; downloading a fix uses the key and the user's own
    /// Ryuu quota (50/day free). Any failure returns an empty list (the lua.tools list is authoritative).</summary>
    private async Task<List<DenuvoFix>> GetRyuuFixesForAppAsync(LuaToolsApiClient api, long appId)
    {
        var settings = _services.GetRequiredService<SettingsService>();
        if (!RyuuFixes.Enabled(settings)) return new List<DenuvoFix>();
        List<RyuuFixEntry> entries;
        try
        {
            using var cts = new CancellationTokenSource(RyuuFixListTimeout);
            entries = await api.GetRyuuFixesAsync(appId, cts.Token);
        }
        catch { return new List<DenuvoFix>(); }
        return entries.Select(e => RyuuFixes.ToFix(e)).ToList();
    }

    // The page is not kept waiting for a slow site: it asks again in 3 s, when the answer is known.
    private static readonly TimeSpan OnlineFixPatience = TimeSpan.FromSeconds(2.5);

    /// <summary>The fixes online-fix.me has for an installed game (only its name leads to them). Null while
    /// the site has not answered yet.</summary>
    private Task<List<DenuvoFix>?> GetOnlineFixesForAppAsync(long appId, TimeSpan patience) => Task.Run(async () =>
        _services.GetService<OnlineFixSite>() is { } site
        && _services.GetRequiredService<SteamLibraryService>().GetInstalledName(appId) is { } name
            ? await site.FindAsync(name, patience) : []);

    private async Task<(int, string)> HandleGetFixes(long appId)
    {
        var api = _services.GetRequiredService<LuaToolsApiClient>();
        var library = _services.GetRequiredService<SteamLibraryService>();
        long started = Environment.TickCount64;
        // All providers at once: no list must delay the others or disappear with them.
        var ryuuTask = GetRyuuFixesForAppAsync(api, appId);
        var onlineTask = GetOnlineFixesForAppAsync(appId, OnlineFixPatience);
        string? installDir = null;
        try { installDir = library.GetReadyDir(appId); } catch { }
        var betterOnline = _services.GetService<BetterOnlineFix>();
        var store = betterOnline?.AskStore(appId);
        var (apiOk, data) = await _fixLookup.GetAsync(appId, FixListPatience);
        var ryuuFixes = await ryuuTask;
        var onlineFixes = await onlineTask;
        // Not installed yet, so Steam has no name for it here: lua.tools' one leads to the fixes too, or the store's.
        string? otherName = data is { Fixes.Count: > 0, Name.Length: > 0 } ? data.Name : null;
        if (onlineFixes is { Count: 0 } && otherName is null && installDir is null && store is not null)
        {
            await Task.WhenAny(store, Task.Delay(1000));
            otherName = betterOnline!.StoreName(appId);
        }
        if (onlineFixes is { Count: 0 } && otherName is not null && _services.GetService<OnlineFixSite>() is { } site)
            onlineFixes = await site.FindAsync(otherName, TimeSpan.FromMilliseconds(
                Math.Clamp(7000 - (Environment.TickCount64 - started), 100, OnlineFixPatience.TotalMilliseconds)));
        var recorded = ManifestJobFactory.RecordedFixes(appId, installDir);

        // lua.tools fixes first, then Ryuu's Manifest fixes (when configured/enabled), then those of
        // online-fix.me, which are second without Ryuu. Ryuu fixes are
        // regular file fixes: downloaded from generator.ryuu.lol/fixes with the user's auth_key and
        // applied/reverted by the same ApplyDenuvoFix/RevertDenuvoFix pipeline.
        var allFixes = new List<DenuvoFix>();
        if (data?.Fixes is { Count: > 0 } list)
            foreach (var lf in list) if (lf is not null) allFixes.Add(lf);
        allFixes.AddRange(ryuuFixes);
        allFixes.AddRange(onlineFixes ?? []);
        // Last: the others were made for this very game.
        bool storeAnswered = true;
        if (betterOnline is not null)
            storeAnswered = await betterOnline.AppendAsync(allFixes, appId, installDir, recorded, TimeSpan.FromSeconds(1));
        ManifestJobFactory.AddUnlisted(allFixes, recorded);
        // The store told the name too late to ask online-fix.me with it: the next call does.
        if (otherName is null && installDir is null && onlineFixes is { Count: 0 } && betterOnline?.StoreName(appId) is not null)
            onlineFixes = null;

        if (!apiOk && storeAnswered && allFixes.Count == 0)
            return (200, Json(new { success = false, error = Resources.Strings.Fixes_Err_Load }));

        var fixes = new List<object>();
        if (allFixes.Count > 0)
        {
            foreach (var f in allFixes)
            {
                if (f is null || string.IsNullOrWhiteSpace(f.Id)) continue;
                bool applied = ManifestJobFactory.IsFixApplied(appId, installDir, f, luaDir: _steam.StPlugInDir);
                object? active = null;
                if (_bpmFixJobs.TryGetValue(FixJobKey(appId, f.Id), out var tr))
                    active = tr.Status();
                // Corrections with files ("fix" slot) require the game installed; manifest-only ones
                // (version-pinning lua) can be applied without it.
                bool canApply = (f.HasFix ? installDir is not null : f.HasManifest) && !applied;
                fixes.Add(new
                {
                    id = f.Id,
                    // The page names the source of each fix by this (or by the id's prefix).
                    provider = BetterOnlineFix.Is(f.Id) ? "betteronline" : OnlineFixSite.IsOnlineFix(f.Id) ? "onlinefix" : f.Id.StartsWith("ryuu:", StringComparison.OrdinalIgnoreCase) ? "ryuu" : "luatools",
                    title = f.Title ?? "",
                    description = f.Description ?? "",
                    tags = (f.Tags ?? new()).Where(t => t is not null).Select(t => new { id = t.Id, name = t.Name, slug = t.Slug, color = t.Color }).ToList(),
                    hasManifest = f.HasManifest,
                    hasFix = f.HasFix,
                    manifestFilename = f.ManifestFilename ?? "",
                    fixFilename = f.FixFilename ?? "",
                    applied,
                    canApply,
                    // A manifest-only fix has no revert record (only a marker); it cannot be reverted.
                    canRevert = applied && installDir is not null && f.HasFix,
                    active,
                });
            }
        }
        return (200, Json(new
        {
            success = true,
            appid = appId,
            name = data?.Name ?? "",
            headerImage = data?.HeaderImage ?? "",
            installed = installDir is not null,
            // lua.tools, online-fix.me or the store did not answer yet, so the page asks again soon.
            partial = !apiOk || onlineFixes is null || !storeAnswered,
            fixes,
        }));
    }

    private async Task<(int, string)> HandleApplyFix(long appId, HttpListenerRequest req)
    {
        string fixId = "", title = "", gameName = "";
        try
        {
            using var doc = JsonDocument.Parse(await ReadRequestBodyAsync(req));
            var root = doc.RootElement;
            if (root.TryGetProperty("fix", out var fv) && fv.ValueKind == JsonValueKind.String) fixId = fv.GetString() ?? "";
            if (root.TryGetProperty("title", out var tv) && tv.ValueKind == JsonValueKind.String) title = tv.GetString() ?? "";
            if (root.TryGetProperty("gameName", out var gv) && gv.ValueKind == JsonValueKind.String) gameName = gv.GetString() ?? "";
        }
        catch { }
        if (string.IsNullOrWhiteSpace(fixId)) return (400, JsonErr("fix required"));
        string askedKey = FixJobKey(appId, fixId);
        long askedAt = Environment.TickCount64;

        var api = _services.GetRequiredService<LuaToolsApiClient>();
        var library = _services.GetRequiredService<SteamLibraryService>();
        var queue = _services.GetRequiredService<DownloadQueue>();
        var jobs = _services.GetRequiredService<ManifestJobFactory>();

        // A fix from elsewhere does not depend on lua.tools being reachable, which only knows the game's name here.
        bool isRyuu = fixId.StartsWith("ryuu:", StringComparison.OrdinalIgnoreCase);
        bool isOnline = OnlineFixSite.IsOnlineFix(fixId);
        bool isBetterOnline = BetterOnlineFix.Is(fixId);
        var (apiOk, data) = await _fixLookup.GetAsync(appId, isRyuu || isOnline || isBetterOnline ? TimeSpan.FromSeconds(2) : ApplyPatience);
        if (!apiOk && !isRyuu && !isOnline && !isBetterOnline)
            return (200, JsonErr(Resources.Strings.Fixes_Err_Load));
        var fix = data?.Fixes?.FirstOrDefault(f => f is not null && string.Equals(f.Id, fixId, StringComparison.Ordinal));
        if (fix is null && isRyuu)
        {
            // Ryuu's Manifest fix (listed from generator.ryuu.lol/fixes.json): resolve it from that list.
            try { fix = (await GetRyuuFixesForAppAsync(api, appId)).FirstOrDefault(f => string.Equals(f.Id, fixId, StringComparison.OrdinalIgnoreCase)); }
            catch { }
        }
        if (isOnline) fix = (await GetOnlineFixesForAppAsync(appId, ApplyPatience))?.FirstOrDefault(f => f.Id == fixId);
        if (isBetterOnline && fixId == BetterOnlineFix.IdOf(appId) && library.GetReadyDir(appId) is { } gameDir
            && _services.GetService<BetterOnlineFix>() is { } betterOnline)
            fix = (await betterOnline.OfferAsync(appId, gameDir, applied: false, ApplyPatience)).Fix;
        if (fix is null && isBetterOnline && library.GetReadyDir(appId) is null) return (200, JsonErr(Resources.Strings.Fixes_NotInstalled_Hint));
        if (fix is null) return (200, JsonErr(Resources.Strings.Fixes_Empty_None));
        if (!fix.HasManifest && !fix.HasFix) return (200, JsonErr(Resources.Strings.Fixes_Empty_None));

        string? installDir = null;
        try { installDir = library.GetReadyDir(appId); } catch { }
        // A fix with a "fix" (files) slot writes into the game folder: it requires the game installed even
        // when the fix also has a manifest slot (the manifest is chained, never applied on its own).
        if (fix.HasFix && installDir is null)
            return (200, JsonErr(Resources.Strings.Fixes_NotInstalled_Hint));
        if (ManifestJobFactory.IsFixApplied(appId, installDir, fix, luaDir: _steam.StPlugInDir))
            return (200, JsonErr(Resources.Strings.Fixes_Applied_Hint));

        // Same (appid, fixId) already working? Hand back the running status instead of queueing again.
        // The check + insert is atomic under _bpmFixJobsGate (two concurrent POSTs used to both create
        // a tracker, the second overwriting the first).
        var key = FixJobKey(appId, fix.Id);
        var tracker = new BpmFixTracker
        {
            AppId = appId,
            FixId = fix.Id,
            Title = string.IsNullOrWhiteSpace(title) ? (string.IsNullOrWhiteSpace(fix.Title) ? "LuaTools Fix" : fix.Title) : title,
            ExpectsFix = fix.HasFix && fix.HasManifest,
        };
        lock (_bpmFixJobsGate)
        {
            if (_bpmFixJobs.TryGetValue(key, out var running) && running.IsActive)
                return (200, Json(new { success = true, fix = fix.Id, reused = true, status = running.Status() }));
            // Cancelled while the fix was being looked up, before there was anything to cancel.
            if (_fixCancelledAt.TryRemove(askedKey, out long cancelledAt) && cancelledAt > askedAt)
                return (200, JsonErr("cancelled"));
            _bpmFixJobs[key] = tracker;
        }
        string name = string.IsNullOrWhiteSpace(gameName) ? (string.IsNullOrWhiteSpace(data?.Name) ? appId.ToString(CultureInfo.InvariantCulture) : data!.Name) : gameName;
        try
        {
            // Apply order matters: the manifest lua (pins the build) must be installed BEFORE the fix
            // files are extracted. DownloadQueue runs downloads concurrently, so enqueueing both at once
            // did not guarantee that order. Chain instead: enqueue the manifest, and only when it
            // completes successfully enqueue the "fix" slot (see OnManifestChanged below).
            if (fix.HasManifest)
            {
                // Taken before the pinned lua lands, so a refused "fix" download can put it back.
                var pin = fix.HasFix ? jobs.GuardPin(appId) : null;
                var job = jobs.CreateDenuvoJob(fix.Id, "manifest", fix.ManifestFilename ?? $"{appId}.zip", appId, name, tracker.Title,
                    // Tried again from Downloads: another item, whose files have to follow it too.
                    onFinished: (item, result) =>
                    {
                        if (!fix.HasFix || result?.Ok != true) return;
                        lock (tracker.Gate)
                        {
                            if (tracker.ManifestItem is null || ReferenceEquals(tracker.ManifestItem, item)) return;
                        }
                        lock (_bpmFixJobsGate)
                        {
                            if (_bpmFixJobs.TryGetValue(key, out var other) && !ReferenceEquals(other, tracker) && other.IsActive) return;
                            _bpmFixJobs[key] = tracker;
                        }
                        lock (tracker.Gate) { tracker.ManifestItem = item; tracker.FixItem = null; tracker.Cancelled = tracker.ChainFailed = false; }
                        ChainFiles();
                    });
                var manifestItem = queue.Enqueue(job);
                if (fix.HasFix)
                {
                    int settled = 0;
                    void OnManifestChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
                    {
                        if (e.PropertyName == nameof(DownloadItem.Status)) ChainOnceFinished();
                    }
                    void ChainOnceFinished()
                    {
                        var snap = manifestItem.Snapshot;
                        if (snap.IsActive || Interlocked.Exchange(ref settled, 1) == 1) return;
                        manifestItem.PropertyChanged -= OnManifestChanged;
                        if (snap.Status == DownloadStatus.Completed) ChainFiles(); // failed/cancelled: do not chain
                    }
                    lock (tracker.Gate) tracker.ManifestItem = manifestItem;
                    manifestItem.PropertyChanged += OnManifestChanged;
                    // A small lua can be installed before anybody listens: its files would never follow.
                    ChainOnceFinished();
                }
                else lock (tracker.Gate) tracker.ManifestItem = manifestItem;
                if (tracker.Cancelled) queue.Cancel(manifestItem); // cancelled while it was being queued

                void ChainFiles()
                {
                    pin?.NoteInstalled();
                    bool cancelled;
                    lock (tracker.Gate) cancelled = tracker.Cancelled;
                    if (cancelled || !_bpmFixJobs.TryGetValue(key, out var cur) || !ReferenceEquals(cur, tracker))
                    {
                        jobs.UndoPin(pin, appId, fix.Id);
                        return;
                    }
                    try
                    {
                        var fixJob = jobs.CreateDenuvoJob(fix.Id, "fix", fix.FixFilename ?? $"{appId}_fix.zip", appId, name, tracker.Title,
                            // Also runs for a retry from the Downloads page, which reuses this job.
                            onFinished: (_, result) =>
                            {
                                if (result?.Ok == true) jobs.RedoPin(pin, appId);
                                else jobs.UndoPin(pin, appId, fix.Id);
                            });
                        var fixItem = queue.Enqueue(fixJob);
                        bool cancelNow;
                        lock (tracker.Gate) { tracker.FixItem = fixItem; cancelNow = tracker.Cancelled; }
                        if (cancelNow) queue.Cancel(fixItem);
                    }
                    catch (Exception ex)
                    {
                        jobs.UndoPin(pin, appId, fix.Id);
                        lock (tracker.Gate) { tracker.ChainFailed = true; tracker.ChainMessage = ex.Message; }
                    }
                }
            }
            if (fix.HasFix && !fix.HasManifest)
            {
                var job = jobs.CreateDenuvoJob(fix.Id, "fix", fix.FixFilename ?? $"{appId}_fix.zip", appId, name, tracker.Title);
                var fixItem = queue.Enqueue(job);
                lock (tracker.Gate) tracker.FixItem = fixItem;
                if (tracker.Cancelled) queue.Cancel(fixItem);
            }
        }
        catch (Exception ex)
        {
            _bpmFixJobs.TryRemove(new KeyValuePair<string, BpmFixTracker>(key, tracker));
            return (200, JsonErr(ex.Message));
        }
        return (200, Json(new { success = true, fix = fix.Id, status = tracker.Status() }));
    }

    private (int, string) HandleFixStatus(long appId, HttpListenerRequest req)
    {
        string fixId = req.QueryString["fix"] ?? "";
        if (string.IsNullOrWhiteSpace(fixId)) return (400, JsonErr("fix required"));
        if (_bpmFixJobs.TryGetValue(FixJobKey(appId, fixId), out var tr))
            return (200, Json(new { success = true, found = true, status = tr.Status() }));
        return (200, Json(new { success = true, found = false }));
    }

    private async Task<(int, string)> HandleCancelFix(long appId, HttpListenerRequest req)
    {
        string fixId = "";
        try
        {
            using var doc = JsonDocument.Parse(await ReadRequestBodyAsync(req));
            if (doc.RootElement.TryGetProperty("fix", out var fv) && fv.ValueKind == JsonValueKind.String) fixId = fv.GetString() ?? "";
        }
        catch { }
        if (string.IsNullOrWhiteSpace(fixId)) return (400, JsonErr("fix required"));
        BpmFixTracker? tr;
        lock (_bpmFixJobsGate)
        {
            if (!_bpmFixJobs.TryGetValue(FixJobKey(appId, fixId), out tr) || !tr.IsActive)
                _fixCancelledAt[FixJobKey(appId, fixId)] = Environment.TickCount64;
        }
        if (tr is null) return (200, Json(new { success = true, cancelled = false }));

        var queue = _services.GetRequiredService<DownloadQueue>();
        // Mark the tracker cancelled FIRST (so a manifest finishing now cannot chain the fix slot),
        // then cancel the items OUTSIDE the lock: queue.Cancel marshals to the WPF dispatcher, and
        // holding tr.Gate across a Dispatcher.Invoke blocked status polls on the UI thread.
        lock (tr.Gate) { tr.Cancelled = true; }
        DownloadItem? fi, mi;
        lock (tr.Gate) { fi = tr.FixItem; mi = tr.ManifestItem; }
        bool cancelled = false;
        try { if (fi is not null && fi.Snapshot.IsActive) { queue.Cancel(fi); cancelled = true; } } catch { }
        try { if (mi is not null && mi.Snapshot.IsActive) { queue.Cancel(mi); cancelled = true; } } catch { }
        return (200, Json(new { success = true, cancelled, status = tr.Status() }));
    }

    internal static void ForgetAfterRevert(ConcurrentDictionary<string, BpmFixTracker> jobs, string key, BpmFixTracker? active)
    {
        // A new apply can replace the entry while the revert response is pending.
        if (active is not null && !active.IsActive)
            jobs.TryRemove(new KeyValuePair<string, BpmFixTracker>(key, active));
    }

    private async Task<(int, string)> HandleRevertFix(long appId, HttpListenerRequest req)
    {
        string fixId = "", gameName = "";
        bool join = false;
        try
        {
            using var doc = JsonDocument.Parse(await ReadRequestBodyAsync(req));
            var root = doc.RootElement;
            if (root.TryGetProperty("fix", out var fv) && fv.ValueKind == JsonValueKind.String) fixId = fv.GetString() ?? "";
            if (root.TryGetProperty("gameName", out var gv) && gv.ValueKind == JsonValueKind.String) gameName = gv.GetString() ?? "";
            join = root.TryGetProperty("join", out var jv) && jv.ValueKind == JsonValueKind.True;
        }
        catch { }
        if (string.IsNullOrWhiteSpace(fixId)) return (400, JsonErr("fix required"));
        var jobs = _services.GetRequiredService<ManifestJobFactory>();
        var queue = _services.GetRequiredService<DownloadQueue>();
        var key = FixJobKey(appId, fixId);
        BpmFixTracker? active;
        if (string.IsNullOrWhiteSpace(gameName)) gameName = appId.ToString(CultureInfo.InvariantCulture);
        // A big revert (or one waiting for another install) outlives the page's request. Answer
        // "reverting" in that case and let the page ask again: it joins the same revert, so a slow
        // success is never reported as a failure. The finished result is kept for a page whose answer got
        // lost; the next revert that does not join replaces it.
        Task<JobResult> revert;
        lock (_bpmFixJobsGate)
        {
            // Never revert on top of an in-flight apply, and never drop the tracker the UI is polling.
            if (_bpmFixJobs.TryGetValue(key, out active) && active.IsActive)
                return (200, Json(new { success = true, ok = false, code = "running", message = "" }));
            if (!_bpmReverts.TryGetValue(key, out var pending) || (pending.IsCompleted && !join))
            {
                // Same install gate as job installs: a revert can no longer interleave with an apply that
                // is extracting files (or read its provisional record mid-write).
                pending = queue.RunInstallExclusiveAsync(() => jobs.RevertDenuvoFix(appId, fixId, gameName));
                _bpmReverts[key] = pending;
            }
            revert = pending;
        }
        if (await Task.WhenAny(revert, Task.Delay(RevertAnswerTimeout)) != revert)
            return (200, Json(new { success = true, ok = false, code = "reverting", message = "" }));
        JobResult result;
        try { result = await revert; }
        catch (Exception ex) { return (200, Json(new { success = true, ok = false, message = ex.Message })); }
        ForgetAfterRevert(_bpmFixJobs, key, active);
        return (200, Json(new { success = true, ok = result.Ok, message = result.Message ?? "" }));
    }

    // ── Helpers ───────────────────────────────────────────────────────

    private static void SetCors(HttpListenerResponse resp)
    {
        // No Access-Control-Allow-Origin: the CEF bridge talks to the backend from C# (no browser
        // CORS involved), and a wildcard here would let any open web page read responses/execute
        // actions against this loopback API.
        resp.AddHeader("Access-Control-Allow-Methods", "GET, POST, OPTIONS");
        resp.AddHeader("Access-Control-Allow-Headers", "Content-Type");
    }

    private static string Json(object obj) => JsonSerializer.Serialize(obj);
    private static string JsonErr(string msg) => JsonSerializer.Serialize(new { success = false, error = msg });
}

internal record ApiSource(string Name, string Url, int SuccessCode);
