using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using LuaToolsGui.Services;
using LuaToolsGui.Services.Downloads;
using LuaToolsGui.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LuaToolsGui.Tests;

/// <summary>"New DLC" notice and update. Everything is a temp folder and a simulated server.</summary>
public sealed class DlcUpdateTests : IDisposable
{
    private const long AppId = 220;
    private const long Owned = 1001, Off = 1002, OwnLua = 1003, Soundtrack = 1004, Soon = 1005, Fresh = 1006;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    private const string OldLua =
        "addappid(220)\r\n" +
        "addappid(221, 1, \"aa\")\r\n" +
        "setManifestid(221, \"111\")\r\n" +
        "addappid(999, 1, \"bb\") -- only the old file has it\r\n" +
        "addappid(1001)\r\n" +
        "-- addappid(1002)";

    private const string NewLua =
        "addappid(220)\n" +
        "addappid(221, 1, \"cc\")\n" +
        "setManifestid(221, \"222\")\n" +
        "addappid(1001)\n" +
        "addappid(1002)\n" +
        "addappid(1006)\n" +
        "addappid(1007, 1, \"dd\")\n" +
        "setManifestid(1007, \"333\")\n" +
        "addtoken(1006, \"123\")\n" +
        "addappid(1008, 1, \"ee\")\n";

    private sealed class Server : HttpMessageHandler
    {
        public readonly Dictionary<long, (string Type, bool Soon)> Apps = new();
        public string DlcList = "";
        public string Depots = "{}";
        public bool Offline;
        public HttpStatusCode DownloadStatus = HttpStatusCode.OK;
        public byte[] Download = [];
        public TaskCompletionSource? HoldDownload;
        public int Lists, Details, Downloads, Running, MostAtOnce;
        /// <summary>DLCs the "generate DLC" endpoint can produce.</summary>
        public long[] DlcLuas = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string url = request.RequestUri!.AbsoluteUri;
            if (Offline) throw new HttpRequestException("offline");
            if (url.Contains("api.steamcmd.net"))
            {
                Interlocked.Increment(ref Lists);
                int now = Interlocked.Increment(ref Running);
                MostAtOnce = Math.Max(MostAtOnce, now);
                await Task.Delay(30, ct);
                Interlocked.Decrement(ref Running);
                string id = url[(url.LastIndexOf('/') + 1)..];
                return Text($"{{\"data\":{{\"{id}\":{{\"extended\":{{\"listofdlc\":\"{DlcList}\"}},\"depots\":{Depots}}}}}}}");
            }
            if (url.Contains("appdetails"))
            {
                Interlocked.Increment(ref Details);
                long id = long.Parse(url.Split("appids=")[1].Split('&')[0]);
                if (!Apps.TryGetValue(id, out var app)) return Text($"{{\"{id}\":{{\"success\":false}}}}");
                return Text(JsonSerializer.Serialize(new Dictionary<string, object>
                {
                    [id.ToString()] = new
                    {
                        success = true,
                        data = new { type = app.Type, name = $"DLC {id}", steam_appid = id, release_date = new { coming_soon = app.Soon, date = "" } },
                    },
                }));
            }
            if (url.Contains("/api/dlc/"))
            {
                long id = long.Parse(url.Split("appid=")[1].Split('&')[0]);
                if (url.Contains("/api/dlc/info")) return Text("{\"haveCount\":1,\"missingCount\":0}");
                Interlocked.Increment(ref Downloads);
                return DlcLuas.Contains(id) ? Text($"addappid({id})\n")
                    : new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("{}") };
            }
            if (url.Contains("check_apis")) return Text("{\"Standard\":\"available\"}");
            if (url.Contains("/api/manifest/download"))
            {
                Interlocked.Increment(ref Downloads);
                if (HoldDownload is { } hold) await hold.Task.WaitAsync(ct);
                return new HttpResponseMessage(DownloadStatus) { Content = new ByteArrayContent(Download) };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{}") };
        }

        private static HttpResponseMessage Text(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };
    }

    private sealed class Services(params object[] all) : IServiceProvider
    {
        public object? GetService(Type t) => all.FirstOrDefault(t.IsInstanceOfType);
    }

    private readonly TempDir _dir = new();
    private readonly Server _server = new() { DlcList = "1001,1002,1003,1004,1005,1006" };
    private readonly Dispatcher _ui;
    private readonly SettingsService _settings;
    private readonly SteamService _steam;
    private readonly CacheService _cache;
    private readonly LuaVault _vault;
    private readonly LuaInstaller _installer;
    private readonly SteamLibraryService _library;
    private readonly DownloadQueue _queue;
    private readonly PluginAddService _adds;
    private readonly ManifestJobFactory _jobs;
    private readonly string _plugin, _live, _state;
    private DateTime _now = new(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);
    private DlcUpdateService _dlc;
    private AuthService _auth = null!;
    private readonly HashSet<long> _subscribed = [];
    private readonly List<long> _askedSteam = [];

    public DlcUpdateTests()
    {
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => { ready.SetResult(Dispatcher.CurrentDispatcher); Dispatcher.Run(); })
            { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        _ui = ready.Task.WaitAsync(Limit).GetAwaiter().GetResult();

        _settings = new SettingsService(Path.Combine(_dir.Path, "settings")) { SteamPathOverride = _dir.Path };
        _steam = new SteamService(_settings);
        _cache = new CacheService(_dir.Path);
        _plugin = _steam.StPlugInDir!;
        Directory.CreateDirectory(_plugin);
        _live = Path.Combine(_plugin, $"{AppId}.lua");
        _state = Path.Combine(_dir.Path, "state");
        _vault = new LuaVault(() => _plugin, Path.Combine(_dir.Path, "vault"));
        _installer = new LuaInstaller(_steam, _settings, _cache, _vault);
        _library = new SteamLibraryService(_steam);
        _queue = _ui.Invoke(() => new DownloadQueue(_cache, NullLogger<DownloadQueue>.Instance));
        _ui.Invoke(() => _queue.StartAsync(default));

        // A signed-in session that exists only in memory: nothing is read from this machine.
        var auth = _auth = new AuthService(Path.Combine(_dir.Path, "auth.dat"), _server);
        Set(auth, "_accessToken", "synthetic");
        Set(auth, "_refreshToken", "synthetic");
        Set(auth, "_expiresAt", DateTimeOffset.UtcNow.AddHours(1));
        var api = new LuaToolsApiClient(auth, null!, null!);
        Set(api, "_http", new HttpClient(_server) { BaseAddress = new Uri("https://example.test") });

        var covers = new CoverCache(Path.Combine(_dir.Path, "covers"), new HttpClient(_server));
        _jobs = new ManifestJobFactory(api, null!, _settings, _installer, _library, covers,
            null!, null!, null!, null!, null!, _vault);
        _adds = _ui.Invoke(() => new PluginAddService(api, null!, _settings, auth, _queue, _jobs, _vault, _installer)
            { WriteLog = _ => { } });
        _dlc = NewService();

        _server.Apps[Owned] = ("dlc", false);
        _server.Apps[Off] = ("dlc", false);
        _server.Apps[OwnLua] = ("dlc", false);
        _server.Apps[Soundtrack] = ("music", false);
        _server.Apps[Soon] = ("dlc", true);
        _server.Apps[Fresh] = ("dlc", false);
        _server.Download = Encoding.UTF8.GetBytes(NewLua);

        File.WriteAllText(_live, OldLua);
        File.WriteAllText(Path.Combine(_plugin, $"{OwnLua}.lua"), $"addappid({OwnLua})\n");
        _vault.SyncDefaultFromLive(AppId);
    }

    private static void Set(object target, string field, object value) =>
        target.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);

    private DlcUpdateService NewService() => new(
        new SteamDepotInfo(_server),
        new SteamAppInfoCache(_cache, NullLogger<SteamAppInfoCache>.Instance, Path.Combine(_dir.Path, "details"),
            new HttpClient(_server)),
        _steam, _settings, _library, _vault, _installer, _queue, _adds, _auth,
        Path.Combine(_dir.Path, "newdlc.json"), _state)
    {
        UtcNow = () => _now,
        SubscribedInSteam = ids => Task.FromResult<IReadOnlySet<long>?>(ids.Where(_subscribed.Contains).ToHashSet()),
        AskSteamToDownload = (_, dlc) => { _askedSteam.AddRange(dlc); return Task.CompletedTask; },
    };

    private async Task<PluginAddService.AddState> Update()
    {
        Assert.Null(await _dlc.StartAsync(AppId, autoPick: true));
        await _dlc.WaitAsync(AppId).WaitAsync(Limit);
        return _adds.GetState(AppId)!;
    }

    private byte[] Live() => File.ReadAllBytes(_live);

    // ── Check ────────────────────────────────────────────────────────

    [Fact]
    public async Task OnlyAReleasedDlcTheLuaLacksCountsAsNew()
    {
        // Owned is in the lua, Off is a commented line, OwnLua has its own file, then a soundtrack and an unreleased one.
        var found = await _dlc.CheckAsync(AppId);
        Assert.Equal([new NewDlc(Fresh, "DLC 1006")], found);
    }

    [Fact]
    public async Task ADlcSwitchedOffAsAFileIsNotNew()
    {
        File.WriteAllText(Path.Combine(_plugin, $"{Fresh}.lua.disabled"), "");
        Assert.Empty(await _dlc.CheckAsync(AppId));
    }

    [Fact]
    public async Task SteamIsAskedOnceADayAndTheAnswerIsKeptInAFile()
    {
        await _dlc.CheckAsync(AppId);
        await _dlc.CheckAsync(AppId);
        _dlc = NewService(); // the app restarted
        Assert.Single(await _dlc.CheckAsync(AppId));
        Assert.Equal(1, _server.Lists);
        _now = _now.AddDays(1);
        await _dlc.CheckAsync(AppId);
        Assert.Equal(2, _server.Lists);
    }

    [Fact]
    public async Task AComingSoonDlcIsSeenOnceItIsOut()
    {
        await _dlc.CheckAsync(AppId);
        _server.Apps[Soon] = ("dlc", false);
        _now = _now.AddDays(1);
        Assert.Contains(await _dlc.CheckAsync(AppId), d => d.AppId == Soon);
    }

    [Fact]
    public async Task OfflineShowsNothing()
    {
        _server.Offline = true;
        Assert.Empty(await _dlc.CheckAsync(AppId));
        Assert.Empty(_dlc.Known(AppId));
    }

    [Fact]
    public async Task GamesAreCheckedOneAtATime()
    {
        foreach (long id in new long[] { 300, 301, 302 }) File.WriteAllText(Path.Combine(_plugin, $"{id}.lua"), $"addappid({id})\n");
        await Task.WhenAll(new long[] { 300, 301, 302 }.Select(id => _dlc.CheckAsync(id)));
        Assert.Equal(3, _server.Lists);
        Assert.Equal(1, _server.MostAtOnce);
    }

    [Fact]
    public async Task CheckingSpendsNoDownload()
    {
        await _dlc.CheckAsync(AppId);
        Assert.Equal(0, _server.Downloads);
    }

    // ── Update ───────────────────────────────────────────────────────

    [Fact]
    public async Task TheUpdateAddsTheDlcAndLosesNothing()
    {
        _server.Depots = "{\"1008\":{\"dlcappid\":\"1002\"}}"; // a depot of the DLC that is switched off
        byte[] before = Live();
        var state = await Update();

        Assert.False(state.InstallFailed, state.Error);
        Assert.Equal(1, state.DlcAdded);
        byte[] after = Live();
        Assert.Equal(before, after[..before.Length]); // old ids, pin and switched-off line untouched
        var lua = LuaFileParser.Parse(_live, AppId)!;
        Assert.Contains(lua.Entries, e => e.Id == Fresh);
        Assert.Contains(lua.Entries, e => e.Id == 1007 && e.Key == "dd");
        Assert.Contains(lua.DisabledEntries, e => e.Id == Off);
        Assert.DoesNotContain(lua.Entries, e => e.Id == Off);
        Assert.DoesNotContain(lua.Entries, e => e.Id == 1008);
        Assert.Equal("111", lua.ActivePins[221]);
        Assert.Equal("333", lua.ActivePins[1007]); // the game is pinned: the new depot is too
        Assert.Contains("addtoken(1006, \"123\")", File.ReadAllText(_live));
        Assert.Empty(_dlc.Known(AppId));

        var variants = _vault.GetVariants(AppId);
        var kept = Assert.Single(variants, v => v.Kind == LuaVariantKind.Preset);
        Assert.Equal(before, Encoding.UTF8.GetBytes(_vault.ReadText(AppId, kept.Hash)));
        Assert.Equal(_vault.GetActiveHash(AppId), Assert.Single(variants, v => v.Kind == LuaVariantKind.Default).Hash);
    }

    [Fact]
    public async Task AZipBringsItsManifestsAndAutoUpdateLeavesNewPinsOff()
    {
        File.WriteAllText(_live, "addappid(220)\n");
        _settings.AutoUpdateApps = true;
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var w = new StreamWriter(zip.CreateEntry("220.lua").Open())) w.Write(NewLua);
            using (var w = new StreamWriter(zip.CreateEntry("1007_333.manifest").Open())) w.Write("manifest");
        }
        _server.Download = bytes.ToArray();

        await Update();

        Assert.True(File.Exists(Path.Combine(_steam.DepotCacheDir!, "1007_333.manifest")));
        Assert.Empty(LuaFileParser.Parse(_live, AppId)!.ActivePins);
    }

    [Fact]
    public async Task ASourceWithoutTheDlcChangesNothing()
    {
        _server.Download = Encoding.UTF8.GetBytes("addappid(220)\naddappid(5555)\n");
        byte[] before = Live();
        var state = await Update();

        Assert.Equal(0, state.DlcAdded);
        Assert.False(state.InstallFailed);
        Assert.Equal(before, Live());
        Assert.Single(_vault.GetVariants(AppId));
        Assert.Single(_dlc.Known(AppId));
        Assert.Equal(Fresh, Assert.Single(state.Dlc!.LeftOut).AppId);
        Assert.Empty(_askedSteam);
    }

    [Fact]
    public async Task TheLocalCopyIsNotAnUpdate()
    {
        _server.DownloadStatus = HttpStatusCode.TooManyRequests; // the add would fall back to the luavault
        byte[] before = Live();
        var state = await Update();

        Assert.True(state.InstallFailed);
        Assert.Null(state.DlcAdded);
        Assert.Equal(before, Live());
    }

    [Fact]
    public async Task AFailedDownloadWithNoLocalCopyChangesNothing()
    {
        Directory.Delete(Path.Combine(_dir.Path, "vault"), recursive: true);
        _server.DownloadStatus = HttpStatusCode.InternalServerError;
        byte[] before = Live();
        var state = await Update();

        Assert.True(state.InstallFailed);
        Assert.Equal(before, Live());
    }

    [Fact]
    public async Task CancellingChangesNothing()
    {
        _server.HoldDownload = new TaskCompletionSource();
        byte[] before = Live();
        Assert.Null(await _dlc.StartAsync(AppId, autoPick: true));
        Assert.True(SpinWait.SpinUntil(() => _server.Downloads == 1, Limit));

        Assert.Equal("busy", await _dlc.StartAsync(AppId, autoPick: true));
        var item = _queue.FindActive($"manifest:{AppId}")!;
        _adds.Cancel(AppId);
        _server.HoldDownload.TrySetResult();
        await item.Completion.WaitAsync(Limit);

        Assert.Equal(before, Live());
    }

    [Fact]
    public async Task AGameThatWasNotAddedIsRefused()
    {
        Assert.Equal("notAdded", await _dlc.StartAsync(4040));
        Assert.Equal(0, _server.Downloads);
    }

    [Fact]
    public async Task AGameWithAFixThatPinsItsVersionIsRefused()
    {
        string marker = Path.Combine(_state, "fixstate", $"{AppId}", "f1.json");
        Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
        File.WriteAllText(marker, JsonSerializer.Serialize(new { AppId, FixId = "f1", LuaPath = _live, LuaHash = FileHash.Sha256(_live) }));
        Assert.True(ManifestJobFactory.FixPinsVersion(AppId, null, _live, _state), "the marker was not read");

        byte[] before = Live();
        Assert.Equal("fix", await _dlc.StartAsync(AppId));
        Assert.Equal(before, Live());
        Assert.Equal(0, _server.Downloads);
    }

    [Fact]
    public async Task NothingMissingSpendsNoDownload()
    {
        _server.DlcList = "1001";
        var state = await Update();
        Assert.Equal(0, state.DlcAdded);
        Assert.Equal(0, _server.Downloads);
    }

    // ── What the pages and the app call ──────────────────────────────

    private async Task<(int Status, string Body)> Call(HttpServerService server, string method, params object[] args) =>
        await (Task<(int, string)>)typeof(HttpServerService)
            .GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(server, args)!;

    [Fact]
    public async Task TheRoutesAnswerTheContract()
    {
        var server = new HttpServerService(_installer, _steam, _cache, new Services(_dlc, _adds, _queue),
            NullLogger<HttpServerService>.Instance);

        var (_, found) = await Call(server, "HandleGetNewDlc", AppId);
        Assert.StartsWith("{\"success\":true,\"dlc\":[{\"appid\":1006,\"name\":\"DLC 1006\"}],\"all\":[", found);
        Assert.Contains("\"state\":\"off\"", found);
        Assert.EndsWith("\"cost\":1,\"perDlc\":false,\"pending\":false}", found);

        var (_, refused) = await Call(server, "StartDlcUpdate", 4040L, "{}");
        Assert.Equal("{\"success\":false,\"code\":\"notAdded\"}", refused);

        // "Fast fetch" off: the page shows the same source picker as an add, and picks one.
        var (_, started) = await Call(server, "StartDlcUpdate", AppId, "{\"appid\":220,\"dlc\":[1006]}");
        Assert.Equal("{\"success\":true}", started);
        Assert.True(SpinWait.SpinUntil(() => _adds.GetState(AppId)!.SourcesLoaded, Limit));
        Assert.Equal(0, _server.Downloads);
        _adds.Pick(AppId, "Standard");
        await _dlc.WaitAsync(AppId).WaitAsync(Limit);

        var status = typeof(HttpServerService).GetMethod("HandleAddStatus", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var (_, body) = ((int, string))status.Invoke(server, [AppId])!;
        Assert.Contains("\"dlcAdded\":1", body);
        Assert.Contains("\"dlcMissing\":[]", body);
    }

    [Fact]
    public async Task TheManagePageConfirmsNamesTheDlcAndUpdates()
    {
        var view = new ManageViewModel(_steam, null!, null!, null!, new ToastService(), _settings, null!, _installer, _dlc);
        var tile = new LuaTileViewModel(AppId, _live, DateTime.Now, "Game", false)
        {
            NewDlc = await _dlc.CheckAsync(AppId),
        };
        Assert.True(tile.HasNewDlc);

        string? asked = null;
        await view.LoadDlcAsync(tile);
        Assert.Equal(["included", "off", "included", "missing"], tile.DlcChoices.Select(c => c.State));
        view.ConfirmDlcUpdate = (body, _) => { asked = body; return false; };
        await view.UpdateDlcCommand.ExecuteAsync(tile);
        Assert.Contains("DLC 1006", asked);
        Assert.Equal(0, _server.Downloads);

        view.ConfirmDlcUpdate = (_, _) => true;
        await view.UpdateDlcCommand.ExecuteAsync(tile).WaitAsync(Limit);
        Assert.Equal(1, _server.Downloads);
        Assert.False(tile.HasNewDlc);
    }

    // ── Choosing, switching back on, bought games ────────────────────

    [Fact]
    public async Task EveryReleasedDlcIsListedWithItsState()
    {
        var list = await _dlc.ListAsync(AppId, Limit);
        Assert.Equal([(Owned, "included"), (Off, "off"), (OwnLua, "included"), (Fresh, "missing")],
            list.All.Select(d => (d.AppId, d.State)));
        Assert.Equal(Fresh, Assert.Single(list.New).AppId);
        Assert.Equal(1, list.Cost);
        Assert.False(list.PerDlc);
    }

    [Fact]
    public async Task ASwitchedOffDlcChosenAloneComesBackWithoutADownload()
    {
        _library_Install();
        byte[] before = Live();
        Assert.Null(await _dlc.StartAsync(AppId, [Off], autoPick: true));
        var state = _adds.GetState(AppId)!;

        Assert.Equal(1, state.DlcAdded);
        Assert.Equal(0, _server.Downloads);
        Assert.Equal(Encoding.UTF8.GetString(before).Replace("-- addappid(1002)", "addappid(1002)"), File.ReadAllText(_live));
        Assert.Contains(_vault.GetVariants(AppId), v => v.Kind == LuaVariantKind.Preset);
        Assert.Equal([Off], _askedSteam);
    }

    [Fact]
    public async Task OnlyTheChosenDlcIsAdded()
    {
        _server.DlcList += ",1007";
        _server.Apps[1007] = ("dlc", false);
        Assert.Null(await _dlc.StartAsync(AppId, [Fresh], autoPick: true));
        await _dlc.WaitAsync(AppId).WaitAsync(Limit);

        var lua = LuaFileParser.Parse(_live, AppId)!;
        Assert.Contains(lua.Entries, e => e.Id == Fresh);
        Assert.DoesNotContain(lua.Entries, e => e.Id == 1007);
        Assert.DoesNotContain(lua.Entries, e => e.Id == Off);
    }

    /// <summary>The game is on disk, so Steam has something to download into.</summary>
    private void _library_Install(long appId = AppId)
    {
        string apps = Path.Combine(_dir.Path, "steamapps");
        Directory.CreateDirectory(Path.Combine(apps, "common", $"g{appId}"));
        File.WriteAllText(Path.Combine(apps, $"appmanifest_{appId}.acf"), $"\"AppState\"\n{{\n\"installdir\" \"g{appId}\"\n}}");
    }

    private const long Bought = 394360;

    [Fact]
    public async Task ABoughtGameGetsOneLuaPerDlcAndKeepsWhatItOwns()
    {
        _subscribed.UnionWith([Bought, Owned]);
        _server.DlcList = "1001,1002,1006";
        _server.DlcLuas = [Off, Fresh];

        var list = await _dlc.ListAsync(Bought, Limit);
        Assert.Equal(["included", "missing", "missing"], list.All.Select(d => d.State));
        Assert.Empty(list.New);
        Assert.Equal(2, list.Cost);
        Assert.True(list.PerDlc);

        Assert.Null(await _dlc.StartAsync(Bought));
        await _dlc.WaitAsync(Bought).WaitAsync(Limit);
        var state = _adds.GetState(Bought)!;

        Assert.Equal(2, state.DlcAdded);
        Assert.Empty(state.Dlc!.LeftOut);
        Assert.True(File.Exists(Path.Combine(_plugin, $"{Fresh}.lua")));
        Assert.False(File.Exists(Path.Combine(_plugin, $"{Owned}.lua")));
        Assert.False(File.Exists(Path.Combine(_plugin, $"{Bought}.lua"))); // the base game is not declared
    }

    [Fact]
    public async Task AFailureMidwayKeepsWhatGotInAndSaysWhatDidNot()
    {
        _subscribed.Add(Bought);
        _server.DlcList = "1001,1002,1006";
        _server.DlcLuas = [Owned]; // the next download fails

        Assert.Null(await _dlc.StartAsync(Bought));
        await _dlc.WaitAsync(Bought).WaitAsync(Limit);
        var state = _adds.GetState(Bought)!;

        Assert.Equal(1, state.DlcAdded);
        Assert.Equal([Off, Fresh], state.Dlc!.LeftOut.Select(d => d.AppId));
        Assert.True(File.Exists(Path.Combine(_plugin, $"{Owned}.lua")));
    }

    [Fact]
    public async Task ABoughtGameNeedsASignIn()
    {
        _subscribed.Add(Bought);
        _server.DlcList = "1006";
        Set(_auth, "_refreshToken", null!);
        Assert.Equal("login", await _dlc.StartAsync(Bought));
        Assert.Equal(0, _server.Downloads);
    }

    [Fact]
    public async Task AGameSteamDoesNotHaveListsNothing()
    {
        var list = await _dlc.ListAsync(Bought, Limit);
        Assert.Empty(list.All);
        Assert.Equal("notAdded", await _dlc.StartAsync(Bought));
        Assert.Equal(0, _server.Lists);
    }

    public void Dispose()
    {
        _ui.InvokeShutdown();
        _dir.Dispose();
    }
}
