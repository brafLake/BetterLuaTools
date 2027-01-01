using System.IO;
using System.Globalization;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LuaToolsGui.Services;

public class CefInjectorService : IHostedService
{
    // Big Picture mod: after a mod-triggered Steam restart we reopen the game's library page once the
    // new client is up. Set by /restart-steam-bigpicture when the body carries {"appid": N}, consumed by
    // InjectionLoop below (retries every couple of seconds until SharedJSContext's route is the app page).
    private static readonly BigPictureNavigation PendingNavigation = new();

    public static void RequestOpenAppAfterRestart(long appId) =>
        PendingNavigation.Request(appId, Environment.TickCount64);

    // Big Picture mod: open a hot-added game's page right away (no restart). The overview appears a
    // moment after the lua hot reload, so poll faster and give up sooner than the restart flow.
    public static void RequestOpenAppNow(long appId) =>
        PendingNavigation.Request(appId, Environment.TickCount64, checkIntervalMs: 600, retryIntervalMs: 1200, timeoutMs: 45_000);

    public static void ClearPendingOpenApp() => PendingNavigation.Clear();

    private async Task TryOpenPendingAppAsync(List<CefTabInfo> tabs, CancellationToken ct)
    {
        if (!PendingNavigation.TryBeginCheck(Environment.TickCount64, out var appId, out var version)) return;

        // SharedJSContext executes Steam URLs. The displayed library page belongs to GamepadUI.
        bool bigPicture = false, pageReady = false;
        foreach (var target in tabs.Where(IsBpmMainTarget))
        {
            bigPicture = true;
            if (string.IsNullOrEmpty(target.Id) || string.IsNullOrEmpty(target.WebSocketDebuggerUrl)) continue;
            var activeAppId = await EvaluateReturnAsync(target.Id, target.WebSocketDebuggerUrl,
                "String(window.__LuaToolsBpmReady === true && window.__LuaToolsBpm && window.__LuaToolsBpm.state && window.__LuaToolsBpm.state.appid || '')", ct);
            if (activeAppId == appId.ToString(CultureInfo.InvariantCulture))
            {
                pageReady = true;
                break;
            }
        }

        var shared = tabs.FirstOrDefault(t => string.Equals(t.Title, "SharedJSContext", StringComparison.OrdinalIgnoreCase));
        if (shared is null || string.IsNullOrEmpty(shared.Id) || string.IsNullOrEmpty(shared.WebSocketDebuggerUrl)) return;
        var step = PendingNavigation.Next(version, Environment.TickCount64, bigPicture,
            BigPictureNavigation.IsAppRoute(shared.Url, appId), pageReady);
        if (step == NavigationStep.Done) _log.LogInformation("Library page for app {AppId} opened", appId);
        if (step != NavigationStep.Send) return;

        var expr = "(function(id){try{var r=SteamClient.URL.ExecuteSteamURL('steam://open/games/details/'+id);" +
            "if(r&&typeof r.catch==='function')r.catch(function(){});return 'sent';}catch(e){return 'err:'+String(e);}})(" +
            appId.ToString(CultureInfo.InvariantCulture) + ")";
        var result = await EvaluateReturnAsync(shared.Id, shared.WebSocketDebuggerUrl, expr, ct);
        _log.LogDebug("Pending open app {AppId}: {Result}", appId, result);
    }

    private readonly SteamService _steam;
    private readonly ILogger<CefInjectorService> _log;
    private CancellationTokenSource? _cts;
    private string _luatoolsJs = "";
    private string _polyfillJs = "";
    // Big Picture mod: script injected into the GamepadUI shell window (library game pages).
    // Publish the text and build together during reload. Null means the file has not been read.
    private sealed record BpmScriptState(string Text, string Build);
    private volatile BpmScriptState? _bpm;
    private readonly HttpClient _http = AppHttp.Create(TimeSpan.FromSeconds(30));

    // Persistent CDP WebSocket per tab (keyed by tab id), reused across calls so the fast RPC-drain
    // loop doesn't pay a connect handshake every tick. Opened lazily, evicted (and reopened next call)
    // on any socket error. The loop, background RPC tasks and StopAsync may touch this concurrently, so
    // it is a ConcurrentDictionary. _cdpGate serializes request/response exchanges on the sockets
    // (CDP ids correlate responses, but two concurrent ReceiveAsync on one WebSocket are illegal).
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, ClientWebSocket> _sockets = new();
    private readonly SemaphoreSlim _cdpGate = new(1, 1);
    private int _cdpId;

    // CDP is opened by the `.cef-enable-remote-debugging` junction PluginInstallerService manages, not by
    // the loader DLL anymore, and Steam's own internal logic hardcodes this port. Confirmed this can't be
    // changed (file content has no effect on it), so unlike the old hook-based design (which deliberately
    // picked the uncommon 42067 to dodge collisions), this is stuck with 8080. A commonly-occupied port
    // (dev servers, Docker, etc.). PluginInstallerService.IsPort8080BusyAsync() surfaces a best-effort
    // warning for that case (probing /json to rule out Steam's own CDP server before warning. A bare bind
    // test can't tell "someone else has it" from "Steam has it and it's working correctly"); there is no
    // fallback port to switch to.
    private const string CefDebugUrl = "http://127.0.0.1:8080/json";
    private const string BaseUrl = "http://127.0.0.1:6767";

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    public CefInjectorService(SteamService steam, ILogger<CefInjectorService> logger)
    {
        _steam = steam;
        _log = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        await ReloadPluginFilesAsync();

        _ = Task.Run(() => InjectionLoop(_cts.Token), _cts.Token);
        _log.LogInformation("CEF injector started");
    }

    /// <summary>A file held for a moment (antivirus, a plugin update) is tried again; one that cannot be read
    /// at all leaves what was loaded before. Throwing here closed the program while it started.</summary>
    internal static async Task<string> ReadPluginFileAsync(string path, string? loaded, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { return await File.ReadAllTextAsync(path, ct); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt < 4) { await Task.Delay(200, ct); continue; }
                PluginLog.Log($"{Path.GetFileName(path)} not read: {ex.Message}");
                return loaded ?? "";
            }
        }
    }

    /// <summary>(Re)reads luatools.js + the polyfill from disk into memory. Called once at startup, and
    /// again by PluginInstallerService right after install/uninstall. The file-finding paths get checked
    /// exactly once otherwise, so a plugin installed/updated/removed after launch would silently never take
    /// effect until the app was restarted (the app is commonly launched by the loader BEFORE anything is
    /// installed, so this isn't just a theoretical edge case). _luatoolsJs/_polyfillJs are plain strings.
    /// Reassignment is atomic, so this is safe to call while InjectionLoop is concurrently reading them; the
    /// next poll cycle (~1s) just picks up the new content, no page reload needed.</summary>
    public async Task ReloadPluginFilesAsync()
    {
        var ct = _cts?.Token ?? CancellationToken.None;

        var jsPath = FindLuaToolsJs();
        if (jsPath is not null && File.Exists(jsPath))
        {
            _luatoolsJs = await ReadPluginFileAsync(jsPath, _luatoolsJs, ct);
            _log.LogInformation("Loaded luatools.js ({Length} bytes)", _luatoolsJs.Length);
        }
        else
        {
            _luatoolsJs = "";
            _log.LogWarning("luatools.js not found");
        }

        var polyfillPath = FindPolyfillJs();
        if (polyfillPath is not null && File.Exists(polyfillPath))
        {
            _polyfillJs = await ReadPluginFileAsync(polyfillPath, _polyfillJs, ct);
        }
        else
        {
            _polyfillJs = BuildInlinePolyfill();
        }

        // Big Picture mod: optional library-page script (luatools-bpm.js). Missing = feature off.
        var bpmPath = FindBpmJs();
        if (bpmPath is not null && File.Exists(bpmPath))
        {
            var before = _bpm;
            var bpmJs = await ReadPluginFileAsync(bpmPath, before?.Text, ct);
            if (bpmJs.Length > 0)
            {
                var build = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(bpmJs)))[..12];
                _bpm = new(bpmJs, build);
                _log.LogInformation("Loaded luatools-bpm.js ({Length} bytes)", bpmJs.Length);
            }
            else _bpm = null; // cannot be read: leave the pages as they are
        }
        else
        {
            _bpm = new("", "");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _cts?.Cancel();
        foreach (var kv in _sockets)
            try { kv.Value.Dispose(); } catch { /* best effort on shutdown */ }
        _sockets.Clear();
        return Task.CompletedTask;
    }

    /// <summary>
    /// "true" when this exact build of luatools-bpm.js runs in the page. The library window lives as long as
    /// Steam does, so without the comparison an app update would leave the previous script there until Steam
    /// restarts. An older one is torn down first, but not while one of its dialogs or jobs is open.
    /// </summary>
    internal static string AliveCheck(string build) =>
        "(function(){var w=window,m=w.__LuaToolsBpm,s=m&&m.state;" +
        "if(w.__LuaToolsBpmReady!==true)return 'false';" +
        $"if(m&&m.build==='{build}')return 'true';" +
        "if(s&&(s.modal||s.revertFlow||(s.addFlow&&!s.addFlow.finished)||(s.fixFlow&&!s.fixFlow.done)))return 'true';" +
        // Versions up to 1.1 kept Steam's own icon bar here, and destroy() removes whatever this names.
        "try{if(s.rowEl&&s.rowEl.id!=='ltbpm-row')s.rowEl=null;m.destroy();}catch(e){}w.__LuaToolsBpmReady=false;return 'false';})()";

    /// <summary>The script plus the mark <see cref="AliveCheck"/> looks for. The mark goes on the instance
    /// this very run created: the script does nothing when another one is alive, and marking that one would
    /// pass an old build off as the new one until Steam restarts.</summary>
    internal static string WithBuildMark(string bpmJs, string build) =>
        "window.__LuaToolsBpmBefore = window.__LuaToolsBpm;\n" + bpmJs +
        "\n;if (window.__LuaToolsBpm && window.__LuaToolsBpm !== window.__LuaToolsBpmBefore) " +
        $"window.__LuaToolsBpm.build = '{build}';\ndelete window.__LuaToolsBpmBefore;";

    /// <summary>Make sure the window runs the current luatools-bpm.js, or none if it was removed.</summary>
    private Task KeepBpmScriptAsync(CefTabInfo tab, string script, string? build, CancellationToken ct) =>
        KeepBpmScriptAsync(build, script,
            expression => EvaluateReturnAsync(tab.Id!, tab.WebSocketDebuggerUrl!, expression, ct),
            expression => EvaluateAsync(tab.Id!, tab.WebSocketDebuggerUrl!, expression, ct));

    internal static async Task KeepBpmScriptAsync(string? build, string script, Func<string, Task<string>> evaluate,
        Func<string, Task> inject)
    {
        if (build is null) return;
        // Only a clear "false" is a reason to inject; no answer (a busy page, a lost socket) is not.
        if (await evaluate(AliveCheck(script.Length > 0 ? build : "none")) == "false" && script.Length > 0)
            await inject(script);
    }

    // Loop cadence: tick fast (drain queued RPCs every tick so the page's calls resolve in ~150ms rather
    // than the old ~1s), but only refresh the tab list + re-inject on every Nth tick (~1s). Injection
    // doesn't need to be fast, and the liveness/re-inject logic is unchanged, just decoupled from the drain.
    private const int TickMs = 150;
    private const int InjectEveryTicks = 7; // 7 * 150ms ≈ 1s

    private async Task InjectionLoop(CancellationToken ct)
    {
        // The store tabs to drain each fast tick (id + ws url), refreshed on the ~1s injection cadence.
        List<(string Id, string Ws)> storeTabs = new();
        int tick = 0;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                // ── Slow cadence (~1s): discover store tabs, ensure luatools.js is injected ──
                if (tick % InjectEveryTicks == 0)
                {
                    // Millennium may also be present and running its own plugin loader on this same page.
                    // That's fine now. The polyfill (BuildInlinePolyfill) only takes over "luatools" calls and
                    // passes everything else through to Millennium's real window.Millennium if one exists, so
                    // the two no longer need to be mutually exclusive.
                    var tabsJson = await _http.GetStringAsync(CefDebugUrl, ct);
                    if (!string.IsNullOrWhiteSpace(tabsJson))
                    {
                        var tabs = JsonSerializer.Deserialize<List<CefTabInfo>>(tabsJson, JsonOpts) ?? new();

                        // Inject luatools.js into every store-page tab whose JS context isn't already alive.
                        // Steam reuses the same CDP tab ID across SPA-style navigation (Home <-> store pages),
                        // but navigating to a different page wipes the JS context entirely, so "already
                        // injected by tab ID" is the wrong signal. Check liveness in the CURRENT context every
                        // cycle instead (window.__LuaToolsReady, set as the last statement of luatools.js's
                        // main IIFE) and re-inject whenever it's gone.
                        // Steam's current UI language (registry HKCU\Software\Valve\Steam\Language, mapped
                        // to the frontend locale keys); re-evaluated each injection cycle so changing the
                        // Steam language is picked up on the next page load/reinject.
                        var langJs = SteamUiLanguage.JsAssignment();
                        var script = langJs + "\n" + _polyfillJs + "\n" + _luatoolsJs;
                        var bpm = _bpm;
                        string? bpmBuild = bpm?.Build;
                        var bpmScript = bpm is not null && bpm.Text.Length > 0
                            ? langJs + "\n" + _polyfillJs + "\n" + WithBuildMark(bpm.Text, bpm.Build) : "";
                        var live = new List<(string, string)>();
                        var seen = new HashSet<string>();
                        foreach (var tab in tabs)
                        {
                            if (string.IsNullOrEmpty(tab.WebSocketDebuggerUrl) || string.IsNullOrEmpty(tab.Id)) continue;

                            // Retain the shared-context socket used for restart navigation and installation.
                            if (string.Equals(tab.Title, "SharedJSContext", StringComparison.OrdinalIgnoreCase))
                                seen.Add(tab.Id!);

                            // Big Picture mod: inject luatools-bpm.js (library game page UI) into the
                            // GamepadUI main window target. Desktop pages and the store webview never
                            // match IsBpmMainTarget, and the BPM shell is never store.steampowered.com.
                            if (IsBpmMainTarget(tab))
                            {
                                seen.Add(tab.Id!);
                                await KeepBpmScriptAsync(tab, bpmScript, bpmBuild, ct);
                                live.Add((tab.Id!, tab.WebSocketDebuggerUrl!));
                                continue;
                            }

                            // Same script in the desktop window: it adds the Fix button to the library's
                            // game page. The flag must be set before the script reads it.
                            if (IsDesktopLibraryTarget(tab.Url))
                            {
                                seen.Add(tab.Id!);
                                await KeepBpmScriptAsync(tab, bpmScript.Length == 0 ? "" :
                                    "window.__LUATOOLS_DESKTOP_LIBRARY__ = true;\n" + bpmScript, bpmBuild, ct);
                                live.Add((tab.Id!, tab.WebSocketDebuggerUrl!));
                                continue;
                            }

                            // Inject into ALL store pages, not just /app/ game pages: the store-wide header
                            // icon (and the "games added since last restart" popup, which only fires on the
                            // store home) need luatools.js present on the home page too. Steam boots straight
                            // to the home page, which has no "/app/" in its URL, so the old "/app/"-only filter
                            // meant the icon/popup never appeared there. luatools.js itself gates the per-game
                            // "Add via LuaTools" button to /app/ pages internally, so injecting store-wide is safe.
                            if (IsStoreTab(tab.Url)
                                && !string.IsNullOrEmpty(tab.WebSocketDebuggerUrl)
                                && !string.IsNullOrEmpty(tab.Id))
                            {
                                seen.Add(tab.Id!);
                                // EvaluateReturnAsync's value.GetString() throws (silently, falling through to
                                // the raw response text) for a JSON boolean, so stringify explicitly rather
                                // than returning a bare boolean expression.
                                var alive = await EvaluateReturnAsync(tab.Id!, tab.WebSocketDebuggerUrl!, "String(window.__LuaToolsReady === true)", ct);
                                if (alive == "false" && _luatoolsJs.Length > 0)
                                    await EvaluateAsync(tab.Id!, tab.WebSocketDebuggerUrl!, script, ct);

                                live.Add((tab.Id!, tab.WebSocketDebuggerUrl!));
                            }
                        }

                        storeTabs = live;
                        // Drop persistent sockets for tabs that have gone away.
                        foreach (var stale in _sockets.Keys.Where(k => !seen.Contains(k)).ToList())
                            EvictSocket(stale);

                        // Big Picture mod: if a mod restart asked to land on a game page, drive it from
                        // SharedJSContext once the relaunched client exposes CDP again (throttled ~2s).
                        await TryOpenPendingAppAsync(tabs, ct);
                    }
                }

                // ── Fast cadence (every tick): drain pending CDP bridge requests ──
                foreach (var (id, ws) in storeTabs)
                    await ProcessSingleTab(id, ws, ct);

                tick++;
                await Task.Delay(TickMs, ct);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _log.LogDebug("CEF cycle: {Message}", ex.Message);
                try { await Task.Delay(1000, ct); } catch { break; }
            }
        }
    }

    /// <summary>Takes the page's waiting requests. The tab may have left the store since it was listed, and
    /// another site can fill that queue itself: only the store and Steam's own windows are answered. Those windows
    /// are listed as about:blank but report steamloopback.host, the address they inherit from the client.</summary>
    internal const string TakePendingScript =
        "(function(){var l=window.location;if(l.protocol!=='about:'&&l.hostname!=='steamloopback.host'&&l.hostname!=='store.steampowered.com')return '[]';" +
        "var M=window.Millennium;if(!M||!M._pending)return '[]';var p=M._pending,out=[];" +
        "for(var k in p){if(Object.prototype.hasOwnProperty.call(p,k)){var r=p[k];delete p[k];if(r)out.push({k:k,m:r.method,a:JSON.stringify(r.args||{})});}}" +
        "return JSON.stringify(out);})()";

    private async Task ProcessSingleTab(string tabId, string wsUrl, CancellationToken ct)
    {
        try
        {
            // Claim atomically: take each pending entry out of _pending in the same JS evaluation that
            // snapshots it (deleting keys keeps the object identity used by ltCall). If the delivery of
            // a response then fails, the request is NOT re-executed on the next tick (non-idempotent
            // POSTs like StartLuaToolsAdd used to be replayed); the page's polyfill timeout surfaces it.
            var pendingJson = await EvaluateReturnAsync(tabId, wsUrl, TakePendingScript, ct);

            if (string.IsNullOrWhiteSpace(pendingJson) || pendingJson == "[]" || pendingJson == "null")
                return;

            var pending = JsonSerializer.Deserialize<List<PendingRequest>>(pendingJson, JsonOpts);
            if (pending is null or { Count: 0 }) return;

            // Execute and deliver OFF the injection loop: a slow backend call (fixes API, restart Steam,
            // install dialog...) must not stall status polls or re-injection for every tab. Requests of
            // one batch are still answered in order; CDP exchanges are serialized by _cdpGate.
            _ = Task.Run(async () =>
            {
                foreach (var req in pending)
                {
                    object resp;
                    try
                    {
                        var result = await CallBackendMethod(req.m ?? "", req.a ?? "{}");
                        resp = new { v = JsonSerializer.Deserialize<object>(result) ?? result };
                    }
                    catch (Exception ex)
                    {
                        resp = new { e = ex.Message };
                    }
                    try
                    {
                        var keyArray = JsonSerializer.Serialize(new[] { req.k ?? "" });
                        var respArray = JsonSerializer.Serialize(new[] { resp });
                        // Deliver straight into the page's pending promise resolvers. The old path wrote
                        // into _readyResponses and relied on a 50 ms page timer to pick it up; Chrome
                        // throttles timers hard in the hidden Big Picture store webview, so that timer
                        // could take minutes to settle. The fallback keeps older polyfills working when
                        // __ltDeliver is absent.
                        await EvaluateReturnAsync(tabId, wsUrl,
                            "(function(ks,rr){var M=window.Millennium;if(!M)return;for(var i=0;i<ks.length;i++){var id=ks[i];try{if(typeof M.__ltDeliver==='function'){M.__ltDeliver(id,rr[i]);}else{M._readyResponses[id]=rr[i];}}catch(e){}}})(" + keyArray + "," + respArray + ");", ct);
                    }
                    catch { }
                }
            }, ct);
        }
        catch { }
    }

    private async Task<string> CallBackendMethod(string method, string argsRaw)
    {
        // Big Picture mod: hot-reload install flow. After LuaTools writes <appid>.lua, BetterSteamTools
        // hot-reloads the license into the running Steam (no restart needed) but Steam's library
        // overview cache doesn't always show the new game yet. Steam's own install dialog works
        // anyway: wait until the running client reports the app as subscribed, then ask
        // SharedJSContext to execute steam://install/<appid>. The BPM page cannot call
        // SteamClient.URL directly (its SteamClient has no URL member).
        if (method == "InstallSteamApp")
            return await InstallSteamAppViaSharedContext(argsRaw ?? "{}");

        var methodMap = new Dictionary<string, (string HttpMethod, string Path)>
        {
            ["HasLuaToolsForApp"] = ("GET", "/has/{appid}"),
            ["CheckApisForApp"] = ("POST", "/check-sources/{appid}"),
            ["StartAddViaLuaToolsFromUrl"] = ("POST", "/download/{appid}"),
            ["GetAddViaLuaToolsStatus"] = ("GET", "/download-status/{appid}"),
            ["CancelAddViaLuaTools"] = ("POST", "/cancel/{appid}"),
            ["DeleteLuaToolsForApp"] = ("POST", "/remove/{appid}"),
            // Store-page popup's self-contained add pipeline (PluginAddService-backed).
            // Raw fetch() to these from the page context is blocked as mixed content
            // (HTTPS store page -> HTTP localhost); route through this CDP bridge instead.
            ["StartLuaToolsAdd"] = ("POST", "/add/{appid}"),
            ["GetLuaToolsAddStatus"] = ("GET", "/add-status/{appid}"),
            ["PickLuaToolsAddSource"] = ("POST", "/add-source/{appid}"),
            // DLCs released after the game was added: what is new, and add them (then poll add-status).
            ["GetNewDlc"] = ("GET", "/new-dlc/{appid}"),
            ["UpdateGameDlc"] = ("POST", "/update-dlc/{appid}"),
            // Menu actions (Settings, Fixes, Restart Steam). Same mixed-content problem, same fix.
            ["OpenSettings"] = ("POST", "/open/settings"),
            ["OpenFix"] = ("POST", "/open/fix/{appid}"),
            ["RestartSteam"] = ("POST", "/restart-steam"),
            // Big Picture mod: kill Steam and relaunch with -gamepadui so Big Picture comes back.
            ["RestartSteamBigPicture"] = ("POST", "/restart-steam-bigpicture"),
            // Big Picture mod: open a hot-added game's library page in Big Picture without restarting.
            ["OpenSteamAppPage"] = ("POST", "/open-app/{appid}"),
            // Big Picture mod: LuaTools fixes (Denuvo/OnlineFix/Rockstar/generic) on the game page.
            ["GetGameFixes"] = ("GET", "/fixes/{appid}"),
            ["ApplyGameFix"] = ("POST", "/fixes/{appid}/apply"),
            ["GetGameFixStatus"] = ("GET", "/fixes/{appid}/status?fix={fix}"),
            ["CancelGameFix"] = ("POST", "/fixes/{appid}/cancel"),
            ["RevertGameFix"] = ("POST", "/fixes/{appid}/revert"),
            // Open an external URL (Discord link, etc.), and check-for-updates. Also route
            // through the bridge (previously used a dead direct-fetch to a proxy port).
            ["OpenExternalUrl"] = ("POST", "/open-url"),
            ["CheckForUpdatesNow"] = ("POST", "/check-updates"),
            // "Games added since last Steam restart" popup: read the list, then dismiss it.
            ["ReadLoadedApps"] = ("GET", "/loaded-apps"),
            ["DismissLoadedApps"] = ("POST", "/loaded-apps"),
            ["GetApiList"] = ("GET", "/api-list"),
            ["GetIconDataUrl"] = ("GET", "/icon"),
            ["GetGamesDatabase"] = ("GET", "/games-database"),
            ["Logger"] = ("POST", "/log"),
        };

        if (!methodMap.TryGetValue(method, out var mapping))
            return """{"success":true}""";

        var path = mapping.Path;
        if (argsRaw is not null)
        {
            try
            {
                using var doc = JsonDocument.Parse(argsRaw);
                var root = doc.RootElement;
                foreach (var prop in root.EnumerateObject())
                {
                    path = path.Replace($"{{{prop.Name}}}", Uri.EscapeDataString(prop.Value.ToString()));
                }
            }
            catch { }
        }

        using var callCts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var url = BaseUrl + path;
        if (mapping.HttpMethod == "GET")
        {
            return await _http.GetStringAsync(url, callCts.Token);
        }
        else
        {
            var content = new StringContent(argsRaw ?? "{}", Encoding.UTF8, "application/json");
            using var resp = await _http.PostAsync(url, content, callCts.Token);
            return await resp.Content.ReadAsStringAsync(callCts.Token);
        }
    }

    /// <summary>Run a script in Steam's SharedJSContext, where SteamClient lives. Null when unreachable.</summary>
    private async Task<string?> EvaluateInSteamAsync(string expression)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var tabsJson = await _http.GetStringAsync(CefDebugUrl, cts.Token);
            var shared = (JsonSerializer.Deserialize<List<CefTabInfo>>(tabsJson, JsonOpts) ?? [])
                .FirstOrDefault(t => string.Equals(t.Title, "SharedJSContext", StringComparison.OrdinalIgnoreCase));
            if (shared is null || string.IsNullOrEmpty(shared.Id) || string.IsNullOrEmpty(shared.WebSocketDebuggerUrl))
                return null;
            return await EvaluateReturnAsync(shared.Id!, shared.WebSocketDebuggerUrl!, expression, cts.Token, awaitPromise: true);
        }
        catch { return null; }
    }

    /// <summary>Which of these apps the running Steam says the account has. Null when it cannot be asked.</summary>
    internal async Task<IReadOnlySet<long>?> SubscribedAsync(IReadOnlyList<long> appIds)
    {
        var result = await EvaluateInSteamAsync(
            "(async()=>{var has=[];for(const id of [" + string.Join(",", appIds) + "]){" +
            "if(await SteamClient.Apps.GetIsSubscribedApp(id))has.push(id);}return 'has:'+has.join(',');})()");
        if (result is null || !result.StartsWith("has:", StringComparison.Ordinal)) return null;
        return result[4..].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(long.Parse).ToHashSet();
    }

    /// <summary>Switch DLCs on for a game, as the DLC tab of its properties does, so Steam downloads their
    /// content. Each waits for the hot reload to make it the account's first.</summary>
    internal async Task EnableDlcAsync(long appId, IReadOnlyList<long> dlc) =>
        await EvaluateInSteamAsync(
            "(async()=>{for(const id of [" + string.Join(",", dlc) + "]){for(var i=0;i<15;i++){" +
            "if(await SteamClient.Apps.GetIsSubscribedApp(id)){SteamClient.Apps.SetDLCEnabled(" + appId +
            ",id,true);break;}await new Promise(r=>setTimeout(r,200));}}return 'ok';})()");

    private async Task<string> InstallSteamAppViaSharedContext(string argsRaw)
    {
        long appId = 0;
        try
        {
            using var doc = JsonDocument.Parse(argsRaw);
            if (doc.RootElement.TryGetProperty("appid", out var a))
            {
                if (a.ValueKind == JsonValueKind.Number) appId = a.GetInt64();
                else if (a.ValueKind == JsonValueKind.String) long.TryParse(a.GetString(), out appId);
            }
        }
        catch { }
        if (appId <= 0) return JsonSerializer.Serialize(new { success = false, error = "appid required" });

        try
        {
            var tabsJson = await _http.GetStringAsync(CefDebugUrl);
            var tabs = JsonSerializer.Deserialize<List<CefTabInfo>>(tabsJson, JsonOpts) ?? new();
            var shared = tabs.FirstOrDefault(t => string.Equals(t.Title, "SharedJSContext", StringComparison.OrdinalIgnoreCase));
            if (shared is null || string.IsNullOrEmpty(shared.Id) || string.IsNullOrEmpty(shared.WebSocketDebuggerUrl))
                return JsonSerializer.Serialize(new { success = false, error = "SharedJSContext target not found" });

            // Wait up to 6s for BetterSteamTools' hot reload to make the app subscribed, then open
            // Steam's native install dialog. This is the no-restart path: the user just presses
            // Install in the dialog that appears in Big Picture. ExecuteSteamURL is not awaited
            // (it can stay pending), the call itself is what opens the dialog.
            var expr =
                "(async()=>{try{for(var i=0;i<30;i++){var ok=false;try{ok=await SteamClient.Apps.GetIsSubscribedApp(" +
                appId +
                ");}catch(e){}if(ok){try{SteamClient.URL.ExecuteSteamURL('steam://install/" +
                appId +
                "');}catch(e){return 'urlfail:'+e;}return 'ok';}await new Promise(function(r){setTimeout(r,200);});}return 'not-owned';}catch(e){return 'err:'+e;}})()";
            var result = await EvaluateReturnAsync(shared.Id!, shared.WebSocketDebuggerUrl!, expr, CancellationToken.None, awaitPromise: true);
            if (result == "ok") return JsonSerializer.Serialize(new { success = true });
            return JsonSerializer.Serialize(new { success = false, error = string.IsNullOrWhiteSpace(result) ? "install dialog did not open" : result });
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { success = false, error = ex.Message });
        }
    }

    /// <summary>Return the reused (or freshly opened) CDP socket for a tab. Throws if the connect fails.
    /// The caller evicts on any exception.</summary>
    private async Task<ClientWebSocket> GetSocketAsync(string tabId, string wsUrl, CancellationToken ct)
    {
        if (_sockets.TryGetValue(tabId, out var existing))
        {
            if (existing.State == WebSocketState.Open) return existing;
            EvictSocket(tabId); // stale (closed/aborted). Drop and reopen below
        }

        var ws = new ClientWebSocket();
        try { await ws.ConnectAsync(new Uri(wsUrl), ct); }
        catch { ws.Dispose(); throw; }
        _sockets[tabId] = ws;
        return ws;
    }

    private void EvictSocket(string tabId)
    {
        if (_sockets.Remove(tabId, out var ws))
            try { ws.Dispose(); } catch { /* best effort */ }
    }

    /// <summary>Send a Runtime.evaluate over the tab's persistent socket and return the evaluated string
    /// value (or the raw response text if there's no plain value). Uses a unique CDP id per call and reads
    /// frames until that id comes back, skipping any interleaved event frames. On any socket error the
    /// connection is evicted so the next call transparently reopens a fresh one (same net behavior as the
    /// old open-per-call code, minus the handshake cost on the happy path).</summary>
    private async Task<string> EvaluateReturnAsync(string tabId, string wsUrl, string expression, CancellationToken ct, bool awaitPromise = false)
    {
        bool acquired = false;
        try
        {
            await _cdpGate.WaitAsync(ct);
            acquired = true;
            // Connecting and sending count too: a frozen Steam accepts the connection and never answers, and
            // everyone else waits for this gate.
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
            var ws = await GetSocketAsync(tabId, wsUrl, linked.Token);
            int id = ++_cdpId;
            var cmd = new { id, method = "Runtime.evaluate", @params = new { expression, returnByValue = true, awaitPromise } };
            var json = JsonSerializer.Serialize(cmd);
            await ws.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(json)), WebSocketMessageType.Text, true, linked.Token);

            var buffer = new byte[65536];

            // Each CDP message is one WS message (possibly multi-frame). Accumulate the raw bytes and
            // decode UTF-8 once at the end of the message: decoding each frame separately corrupts
            // multi-byte characters split across frame boundaries. Read whole messages until we get
            // the one carrying our id. We never enable any CDP domain, so in practice the only traffic
            // is our own responses. The id check is just defensive against any stray event frames.
            while (!linked.Token.IsCancellationRequested)
            {
                using var ms = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), linked.Token);
                    if (result.MessageType == WebSocketMessageType.Close) { EvictSocket(tabId); return ""; }
                    ms.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                var responseText = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
                JsonElement root;
                try { using var doc = JsonDocument.Parse(responseText); root = doc.RootElement.Clone(); }
                catch { continue; } // unparseable frame. Keep reading

                if (!(root.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out var rid) && rid == id))
                    continue; // an event or a different id, not our response yet

                if (root.TryGetProperty("result", out var cdpResult) &&
                    cdpResult.TryGetProperty("result", out var evalResult) &&
                    evalResult.TryGetProperty("value", out var value) &&
                    value.ValueKind == JsonValueKind.String)
                {
                    // Only a string value maps cleanly; GetString() throws on e.g. a JSON boolean, so
                    // callers that want a bool stringify it in JS (String(...)). Anything non-string
                    // falls through to the raw response text (same as the old code) rather than throwing.
                    return value.GetString() ?? responseText;
                }
                return responseText; // our response, but no plain string value (e.g. an injection eval)
            }
            return "";
        }
        catch (Exception ex)
        {
            if (ex is OperationCanceledException && ct.IsCancellationRequested) return ""; // shutting down
            _log.LogDebug("EvaluateReturnAsync: CDP call failed: {Message}", ex.Message);
            EvictSocket(tabId);
            return "";
        }
        finally
        {
            if (acquired) _cdpGate.Release();
        }
    }

    /// <summary>Fire-and-forget evaluate (used for injecting the polyfill + luatools.js). Shares the same
    /// persistent socket + id-correlated read path; the return value is ignored.</summary>
    private async Task EvaluateAsync(string tabId, string wsUrl, string script, CancellationToken ct)
    {
        await EvaluateReturnAsync(tabId, wsUrl, script, ct);
    }

    private string? FindLuaToolsJs()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        // The frontend is no longer bundled with the app. PluginInstallerService downloads it from
        // GitHub releases into %AppData%\LuaToolsGui\plugin. If it isn't installed yet, nothing injects.
        // Big Picture mod: %AppData%\LuaToolsGui\bpm-mod\luatools.js wins over the plugin copy, so plugin
        // auto-updates (which rewrite the plugin folder) don't undo the mod.
        string[] candidates =
        {
            Path.Combine(appData, "LuaToolsGui", "bpm-mod", "luatools.js"),
            Path.Combine(appData, "LuaToolsGui", "plugin", "public", "luatools.js"),
            Path.Combine(appData, "LuaToolsGui", "plugin", "luatools.js"),
        };
        foreach (var path in candidates)
            if (File.Exists(path)) return path;
        return null;
    }

    private string? FindBpmJs()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string[] candidates =
        {
            Path.Combine(appData, "LuaToolsGui", "bpm-mod", "luatools-bpm.js"),
            Path.Combine(appData, "LuaToolsGui", "plugin", "public", "luatools-bpm.js"),
        };
        foreach (var path in candidates)
            if (File.Exists(path)) return path;
        return null;
    }

    /// <summary>True for the main Big Picture / GamepadUI CEF window target. Its CDP URL keeps the
    /// creation flags: about:blank?createflags=...&amp;useragent=Valve%20Steam%20Gamepad. Popup targets
    /// (MainMenu, QuickAccess, notification toasts) use browserViewpopup=1 and no Gamepad user-agent.</summary>
    private static bool IsBpmMainTarget(CefTabInfo tab)
    {
        var url = tab.Url ?? "";
        return url.StartsWith("about:blank", StringComparison.OrdinalIgnoreCase)
            && url.Contains("useragent=Valve%20Steam%20Gamepad", StringComparison.OrdinalIgnoreCase)
            && !url.Contains("browserviewpopup", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>True for a page of the Steam store. By host: any site can put the store's name in its
    /// address, and Steam's overlay browser lists such a page beside its own.</summary>
    internal static bool IsStoreTab(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u)
        && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp)
        && u.Host.Equals("store.steampowered.com", StringComparison.OrdinalIgnoreCase);

    /// <summary>True for the desktop client's main window (library included). Its menus and popups are also
    /// about:blank but carry no user agent, and Big Picture carries the Gamepad one.</summary>
    internal static bool IsDesktopLibraryTarget(string? url) =>
        url is not null
        && url.StartsWith("about:blank", StringComparison.OrdinalIgnoreCase)
        && url.Contains("useragent=Valve%20Steam%20Client", StringComparison.OrdinalIgnoreCase)
        && System.Text.RegularExpressions.Regex.IsMatch(url, "[?&]browserType=4(?![0-9])",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase)
        && !url.Contains("browserviewpopup", StringComparison.OrdinalIgnoreCase);

    private string? FindPolyfillJs()
    {
        string[] candidates =
        {
            Path.Combine(AppContext.BaseDirectory, "public", "millennium-polyfill.js"),
            Path.Combine(AppContext.BaseDirectory, "millennium-polyfill.js"),
        };
        foreach (var path in candidates)
            if (File.Exists(path)) return path;
        return null;
    }

    /// <summary>Real Millennium (if present on this page) already defines window.Millennium.callServerMethod
    /// as one shared object used by every Millennium plugin, routed server-side by the pluginName argument.
    /// It is NOT per-plugin namespaced. Blindly overwriting it (the old behavior) broke every other
    /// Millennium plugin on the page whenever both injectors were active, not just LuaTools. This only takes
    /// over "luatools" calls and passes every other pluginName through to the real callServerMethod
    /// unchanged, so this app's CDP injection can coexist with Millennium instead of requiring it be absent.
    /// _pending/_readyResponses are attached directly onto whichever object ends up as window.Millennium
    /// (fake or real) under their original names. ProcessSingleTab's polling reads/writes those regardless
    /// of which case this is.</summary>
    private string BuildInlinePolyfill()
    {
        return @"
(function(){
var real=window.Millennium;
if(real && real.__ltBridgeInstalled) return;
var pending={},ready={},resolvers={},reqId=0;
// The next page of the same tab counts from 1 again, and may still be answered what this one asked.
var page=Math.random().toString(36).slice(2);
function ltCall(p,m,a){
  var i='_ltr_'+page+'_'+(++reqId);
  pending[i]={method:m,args:a,ts:Date.now()};
  return new Promise(function(rv,rj){
    var done=false;
    var timer=setTimeout(function(){if(done)return;done=true;delete resolvers[i];delete pending[i];rj(new Error('LuaTools did not respond'));},25000);
    resolvers[i]={
      rv:function(v){if(done)return;done=true;clearTimeout(timer);rv(v);},
      rj:function(e){if(done)return;done=true;clearTimeout(timer);rj(e);}
    };
  });
}
function ltDeliver(i,r){
  var x=resolvers[i];
  if(!x)return;
  delete resolvers[i];
  delete pending[i];
  if(r&&r.e){x.rj(new Error(r.e));}else{x.rv(r?r.v:undefined);}
}
if(real&&typeof real.callServerMethod==='function'){
  var realCall=real.callServerMethod.bind(real);
  real.callServerMethod=function(p,m,a){return p==='luatools'?ltCall(p,m,a):realCall(p,m,a)};
  real._pending=pending;
  real._readyResponses=ready;
  real.__ltDeliver=ltDeliver;
  real.__ltBridgeInstalled=true;
  window.Millennium=real;
}else{
  window.Millennium={_pending:pending,_readyResponses:ready,__ltDeliver:ltDeliver,__ltBridgeInstalled:true,callServerMethod:function(p,m,a){return ltCall(p,m,a)}};
}
})();
";
    }
}

internal class CefTabInfo
{
    [System.Text.Json.Serialization.JsonPropertyName("title")]
    public string? Title { get; set; }
    [System.Text.Json.Serialization.JsonPropertyName("url")]
    public string? Url { get; set; }
    [System.Text.Json.Serialization.JsonPropertyName("webSocketDebuggerUrl")]
    public string? WebSocketDebuggerUrl { get; set; }
    [System.Text.Json.Serialization.JsonPropertyName("id")]
    public string? Id { get; set; }
}

internal class PendingRequest
{
    public string? k { get; set; }
    public string? m { get; set; }
    public string? a { get; set; }
}
