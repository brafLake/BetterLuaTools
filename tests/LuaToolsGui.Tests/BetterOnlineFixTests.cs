using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using LuaToolsGui.Models;
using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

public sealed class BetterOnlineFixTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("betteronline-").FullName;
    private string Game => Path.Combine(_root, "steamapps", "common", "Game");

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
    private const string Online = """{"categories":[{"id":2},{"id":38}]}""";

    private void Put(string path, string text = "x")
    {
        string full = Path.Combine(Game, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    private sealed class Server(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct) => Task.FromResult(answer(req));
    }

    private BetterOnlineFix Fix(string? page = Online, Func<HttpRequestMessage, HttpResponseMessage>? server = null) =>
        new(new HttpClient(new Server(server ?? (_ => new HttpResponseMessage(HttpStatusCode.NotFound)))),
            Path.Combine(_root, "parts"), (_, _) => Task.FromResult(page));

    private void UnityGame(string code = "SteamMatchmaking")
    {
        Put("Game.exe");
        Put("UnityCrashHandler64.exe", new string('x', 500));
        Put("Game_Data/Managed/Assembly-CSharp.dll", code);
        Put("Game_Data/Plugins/x86_64/steam_api64.dll", "original");
    }

    [Fact]
    public void UnityGameIsConfiguredBesideItsProgram()
    {
        UnityGame();
        var scan = BetterOnlineFix.Scan(Game);
        Assert.Equal(OnlineKind.Steam, scan.Kind);
        Assert.Equal([""], scan.ConfigDirs);
        Assert.Equal(["Game_Data/Plugins/x86_64/steam_api64.dll"], scan.SteamDlls);
    }

    [Fact]
    public void GameKeptFoldersDownIsConfiguredWhereItRuns()
    {
        Put("Launcher.exe", new string('x', 900));
        Put("Inner/Proj/Binaries/Win64/Proj-Win64-Shipping.exe", "SteamMatchMaking009");
        Put("Inner/Engine/Binaries/ThirdParty/Steamworks/Steamv164/Win64/steam_api64.dll");
        Put("Inner/Proj/Binaries/Win64/steam_api64.dll");
        Put("Inner/Proj/Binaries/Win64/EOSSDK-Win64-Shipping.dll");
        var scan = BetterOnlineFix.Scan(Game);
        Assert.Equal(OnlineKind.SteamEpic, scan.Kind);
        Assert.Equal(["Inner/Proj/Binaries/Win64"], scan.ConfigDirs);
        Assert.Equal(2, scan.SteamDlls.Count);
    }

    [Theory]
    [InlineData("EasyAntiCheat/EasyAntiCheat_EOS_Setup.exe", "x")]
    [InlineData("BattlEye/BEClient_x64.dll", "x")]
    [InlineData("Game_Data/Managed/Fusion.Runtime.dll", "x")]
    [InlineData("Game_Data/il2cpp_data/Metadata/global-metadata.dat", "LoadBalancingClient Fusion.Runtime.dll")]
    [InlineData("AntiCheatExpert/AntiCheatExpert.exe", "x")]
    [InlineData("Game_Data/il2cpp_data/Metadata/global-metadata.dat", "LoadBalancingClient QuantumRunner")]
    public void ProtectedGamesAndOtherServicesAreRefused(string file, string text)
    {
        UnityGame();
        Put(file, text);
        Assert.Equal(OnlineKind.Unsupported, BetterOnlineFix.Scan(Game).Kind);
    }

    [Fact]
    public async Task SlowLookAtAGameDoesNotHoldTheListBack()
    {
        UnityGame();
        using var go = new ManualResetEventSlim();
        int looks = 0;
        var fix = new BetterOnlineFix(new HttpClient(new Server(_ => new HttpResponseMessage(HttpStatusCode.NotFound))), Path.Combine(_root, "parts"), (_, _) => Task.FromResult<string?>(Online))
            { Look = dir => { Interlocked.Increment(ref looks); go.Wait(); return BetterOnlineFix.Scan(dir); } };
        var list = new List<DenuvoFix> { new() { Id = "other" } };
        for (int i = 0; i < 2; i++) Assert.False(await fix.AppendAsync(list, 42, Game, [], TimeSpan.FromMilliseconds(50)));
        Assert.Equal("other", Assert.Single(list).Id);
        go.Set();
        Assert.True(await fix.AppendAsync(list, 42, Game, [], Wait));
        Assert.Equal(["other", BetterOnlineFix.IdOf(42)], list.Select(f => f.Id));
        Assert.Equal(1, looks);
    }

    [Theory]
    [InlineData("PhotonRealtime.dll", OnlineKind.SteamPhoton)]
    [InlineData("Fusion.Runtime.dll", OnlineKind.Unsupported)]
    [InlineData("FishNet.Runtime.dll", OnlineKind.Steam)]
    public void UnitysListOfAssembliesTellsWhenTheCodeDoesNot(string assembly, object kind)
    {
        // No readable name in the code, and no Assembly-CSharp.dll to know the folder by.
        Put("Game.exe");
        Put("GameAssembly.dll");
        Put("Game_Data/globalgamemanagers");
        Put("Game_Data/il2cpp_data/Metadata/global-metadata.dat", "scrambled SteamMatchmaking");
        Put("Game_Data/Plugins/x86_64/steam_api64.dll", "original");
        Put("Game_Data/ScriptingAssemblies.json", "{\"names\":[\"UnityEngine.dll\",\"" + assembly + "\"],\"types\":[2,16]}");
        var scan = BetterOnlineFix.Scan(Game);
        Assert.Equal((OnlineKind)kind, scan.Kind);
        Assert.True(scan.Unity);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PartsThatOnlyExistFor64BitLeaveTheSteamRooms(bool lobbies)
    {
        Put("Game.exe");
        Put("Game_Data/Managed/Assembly-CSharp.dll", "Photon.Realtime" + (lobbies ? " SteamMatchmaking" : ""));
        Put("Game_Data/Plugins/steam_api.dll", "original");
        Put("Game_Data/Plugins/EOSSDK-Win32-Shipping.dll");
        var scan = BetterOnlineFix.Scan(Game);
        Assert.Equal(lobbies ? OnlineKind.Steam : OnlineKind.Unsupported, scan.Kind);
        Assert.True(scan.Doubt);
    }

    [Theory]
    [InlineData("SteamMatchmaking steam_appid.txt", true)]
    [InlineData("SteamMatchmaking s\0t\0e\0a\0m\0_\0a\0p\0p\0i\0d\0.\0t\0x\0t\0", true)]
    [InlineData("SteamMatchmaking", false)]
    public void GameThatChecksItsNumberGetsIt(string code, bool own)
    {
        UnityGame(code);
        var scan = BetterOnlineFix.Scan(Game);
        Assert.Equal(own, scan.OwnNumber);
        Assert.Equal(own, BetterOnlineFix.Config(42, scan).Contains("RealAppIdEnv=true"));
        Assert.Single(BetterOnlineFix.Config(892970, scan).Split("RealAppIdEnv").Skip(1)); // known, and never twice
    }

    [Theory]
    [InlineData("SteamMatchmaking", "PlayFabSettings", OnlineKind.Steam, true)]
    [InlineData("SteamMatchmaking", "Unity.Services.Relay", OnlineKind.Steam, true)]
    [InlineData("SteamNetworking", "PlayFabClientAPI", OnlineKind.Unsupported, true)] // Raft: PlayFab has the rooms
    [InlineData("SteamNetworking", "", OnlineKind.Steam, false)]
    [InlineData("Photon.Realtime", "PlayFabClientAPI", OnlineKind.SteamPhoton, true)]
    [InlineData("Photon.Realtime", "Unity.Services.Authentication", OnlineKind.SteamPhoton, false)]
    // The first Photon speaks what the local server does not understand.
    [InlineData("PhotonNetwork", "", OnlineKind.Unsupported, true)]
    [InlineData("PhotonNetwork", "SteamMatchmaking", OnlineKind.Steam, true)]
    [InlineData("PhotonNetwork", "Photon.Pun", OnlineKind.SteamPhoton, false)]
    [InlineData("x", "PlayFabSettings", OnlineKind.Unsupported, true)]
    [InlineData("x", "Unity.Services.Lobbies", OnlineKind.Unsupported, true)]
    public void GameWithAnotherServiceIsRefusedOnlyWhenNothingElseCanHoldItsRooms(string rooms, string service, object kind, bool doubt)
    {
        UnityGame(rooms + " " + service);
        var scan = BetterOnlineFix.Scan(Game);
        Assert.Equal((OnlineKind)kind, scan.Kind);
        Assert.Equal(doubt, scan.Doubt);
        if (scan.Kind != OnlineKind.Steam) return;
        Assert.False(BetterOnlineFix.Tuned(892970, scan).Doubt);
        Assert.Equal(OnlineKind.Unsupported, BetterOnlineFix.Tuned(275850, scan).Kind);
        Assert.Equal(OnlineKind.Unsupported, BetterOnlineFix.Tuned(648800, scan).Kind);
    }

    [Theory]
    [InlineData("Game_Data/Managed/PhotonRealtime.dll", "x")]
    [InlineData("Game_Data/il2cpp_data/Metadata/global-metadata.dat", "LoadBalancingClient Photon.Realtime")]
    public void PhotonGameRunsItsOwnServer(string file, string text)
    {
        UnityGame();
        Put(file, text);
        var scan = BetterOnlineFix.Scan(Game);
        Assert.Equal(OnlineKind.SteamPhoton, scan.Kind);
        Assert.Contains("PluginsFolder=plugins\r\n\r\n[Realtime]\r\nLocalMode=1", BetterOnlineFix.Config(42, scan));
        Put("EOSSDK-Win64-Shipping.dll");
        scan = BetterOnlineFix.Scan(Game);
        Assert.Equal(OnlineKind.SteamEpicPhoton, scan.Kind);
        string both = BetterOnlineFix.Config(42, scan);
        Assert.Contains("PassthroughTicket=true\r\nPluginsFolder=plugins\r\n\r\n[EOS]\r\n", both);
        Assert.EndsWith("\r\n\r\n[Realtime]\r\nLocalMode=1\r\n", both);
    }

    [Fact]
    public void GameWithoutManagedCodeIsConfiguredBesideItsProgram()
    {
        Put("sub/Game.exe");
        Put("sub/UnityCrashHandler64.exe", new string('x', 500));
        Put("sub/Game_Data/il2cpp_data/Metadata/global-metadata.dat", "LoadBalancingClient Photon.Realtime SteamMatchmaking");
        Put("sub/Game_Data/Plugins/x86_64/steam_api64.dll");
        var scan = BetterOnlineFix.Scan(Game);
        Assert.Equal(OnlineKind.SteamPhoton, scan.Kind);
        Assert.Equal(["sub"], scan.ConfigDirs);
    }

    [Fact]
    public void ProgramAboveTheDllGetsTheConfigurationToo()
    {
        Put("portal.exe", "SteamMatchMaking009");
        Put("bin/tool.exe", new string('x', 900));
        Put("bin/steam_api.dll");
        Put("other/readme.exe");
        var scan = BetterOnlineFix.Scan(Game);
        Assert.Equal(OnlineKind.Steam, scan.Kind);
        Assert.Equal(["", "bin"], scan.ConfigDirs.Order());
    }

    [Fact]
    public async Task NothingIsOfferedBeforeTheStoreAnswers()
    {
        UnityGame();
        var page = new TaskCompletionSource<string?>();
        var fix = new BetterOnlineFix(new HttpClient(), _root, (_, _) => page.Task);
        List<DenuvoFix> list = [];
        Assert.False(await fix.AppendAsync(list, 42, Game, [], TimeSpan.FromMilliseconds(50)));
        Assert.Empty(list);
        page.SetResult(Online);
        Assert.True(await fix.AppendAsync(list, 42, Game, [], Wait));
        Assert.Single(list);
    }

    [Fact]
    public void GameWithoutSteamIsNotOffered()
    {
        Put("Game.exe", "SteamMatchmaking");
        Assert.Equal(OnlineKind.None, BetterOnlineFix.Scan(Game).Kind);
    }

    [Fact]
    public void NameAcrossTwoReadsIsFound()
    {
        UnityGame(new string('x', (4 << 20) + 64 - 5) + "SteamMatchmaking");
        Assert.Equal(OnlineKind.Steam, BetterOnlineFix.Scan(Game).Kind);
    }

    [Theory]
    [InlineData("""{"categories":[{"id":2},{"id":38}]}""", true)]
    [InlineData("""{"categories":[{"id":2}]}""", false)]
    [InlineData("""{"categories":[{"id":1},{"id":24}]}""", false)]
    [InlineData("""{"categories":[{"id":1}]}""", true)]
    [InlineData("""{"categories":[{"id":36},{"id":8}]}""", false)]
    [InlineData("""{"drm_notice":"Denuvo Anti-Tamper","categories":[{"id":38}]}""", false)]
    [InlineData("""{"name":"x"}""", null)]
    [InlineData(null, null)]
    public void StorePageTellsWhoPlaysOnline(string? page, bool? expected) => Assert.Equal(expected, BetterOnlineFix.SaysOnline(page));

    [Fact]
    public async Task OfferedLastWhereItCanWork()
    {
        UnityGame();
        var bypass = new DenuvoFix { Id = "other", Tags = [new DenuvoTag { Id = "b", Slug = "bypass" }] };
        List<DenuvoFix> list = [bypass];
        await Fix().AppendAsync(list, 42, Game, [], Wait);
        Assert.Equal("betteronline:42", list.Last().Id);
        Assert.Equal(2, list.Count);

        foreach (var online in new[] { new DenuvoFix { Id = "onlinefix:Game/a.rar" }, new DenuvoFix { Id = "z", Tags = [new DenuvoTag { Slug = "online-fix" }] } })
        {
            list = [online];
            await Fix().AppendAsync(list, 42, Game, [], Wait);
            Assert.Equal("betteronline:42", list[1].Id);
        }

        list = [];
        await Fix("""{"categories":[{"id":2}]}""").AppendAsync(list, 42, Game, [], Wait); // plays alone
        Put("union-crax.ini");                                                      // put there by hand
        await Fix().AppendAsync(list, 42, Game, [], Wait);
        Assert.Empty(list);

        // Put there by another fix of the list: it is offered, and applying it says what to revert.
        var other = new DenuvoFixRecord { AppId = 42, FixId = "ryuu:Game", Files = [new DenuvoFixRecordEntry { Action = "added", RelativePath = "OnlineFix64.dll" }] };
        await Fix().AppendAsync(list, 42, Game, [other], Wait);
        Assert.Single(list);
    }

    [Fact]
    public async Task OfferedAgainOnceTheHandMadeOneIsGone()
    {
        UnityGame();
        Put("union-crax.ini");
        var fix = Fix();
        Assert.Null((await fix.OfferAsync(42, Game, applied: false, Wait)).Fix);
        File.Delete(Path.Combine(Game, "union-crax.ini"));
        Assert.NotNull((await fix.OfferAsync(42, Game, applied: false, Wait)).Fix);
    }

    [Fact]
    public async Task ListedBeforeTheGameIsInstalledWhenTheStoreSaysItPlaysOnline()
    {
        List<DenuvoFix> list = [];
        var fix = Fix("""{"name":"Big Game","categories":[{"id":38}]}""");
        Assert.True(await fix.AppendAsync(list, 42, null, [], Wait));
        Assert.Equal("betteronline:42", Assert.Single(list).Id);
        Assert.Equal("Big Game", fix.StoreName(42));
        list = [];
        await fix.AppendAsync(list, 2300320, null, [], Wait);                                   // known not to work
        await Fix("""{"categories":[{"id":2}]}""").AppendAsync(list, 42, null, [], Wait);      // plays alone
        await Fix(null).AppendAsync(list, 42, null, [], Wait);                                  // no page
        Assert.Empty(list);
    }

    [Theory]
    [InlineData("\"StateFlags\"\t\t\"4\"", true)]
    [InlineData("\"StateFlags\"\t\t\"1030\"", true)]  // installed, updating
    [InlineData("\"StateFlags\"\t\t\"1026\"", false)] // first download
    [InlineData("\"installdir\" \"x\"", true)]
    public void GameStillDownloadingIsNotReady(string manifest, bool ready) => Assert.Equal(ready, SteamLibraryService.IsReady(manifest));

    [Fact]
    public async Task OfferedAsSoonAsTheDownloadEnds()
    {
        Directory.CreateDirectory(Game); // Steam makes the folder first
        var fix = Fix();
        Assert.Null((await fix.OfferAsync(42, Game, applied: false, Wait)).Fix);
        UnityGame();
        Assert.NotNull((await fix.OfferAsync(42, Game, applied: false, Wait)).Fix);
    }

    [Fact]
    public async Task UnclearGameNeedsTheStoreToSayItPlaysOnline()
    {
        UnityGame("nothing");
        Assert.Null((await Fix(null).OfferAsync(42, Game, applied: false, Wait)).Fix);
        var offer = (await Fix().OfferAsync(42, Game, applied: false, Wait)).Fix;
        Assert.Contains(LuaToolsGui.Resources.Strings.BetterOnline_Unsure, offer!.Description);
    }

    [Fact]
    public async Task AppliedFixStaysListedAndSaysWhenAnUpdateRemovedIt()
    {
        UnityGame();
        string dll = "Game_Data/Plugins/x86_64/steam_api64.dll";
        var record = new DenuvoFixRecord { AppId = 42, FixId = "betteronline:42", Files = [new DenuvoFixRecordEntry
            { Action = "modified", RelativePath = dll, HashAfter = FileHash.Sha256(Path.Combine(Game, dll)) }] };
        Assert.True(BetterOnlineFix.InPlace(Game, record));
        Put(dll, "updated");
        Assert.False(BetterOnlineFix.InPlace(Game, record));
        List<DenuvoFix> list = [new DenuvoFix { Id = "onlinefix:Game/new.rar" }];
        await Fix(null).AppendAsync(list, 42, Game, [record], Wait);
        Assert.Equal(2, list.Count);
    }

    [Fact]
    public void SettingsFollowTheKindOfGame()
    {
        string steam = BetterOnlineFix.Config(42, new(OnlineKind.Steam, [], [""], SteamStub: true, false));
        Assert.Contains("AppId=480\r\nogAppId=42\r\nGetStubbedLol=true\r\nEmulateTicket=true", steam);
        Assert.DoesNotContain("[EOS]", steam);
        string epic = BetterOnlineFix.Config(632360, new(OnlineKind.SteamEpic, [], [""], false, false));
        Assert.Contains("PassthroughTicket=true\r\nPluginsFolder=plugins\r\n\r\n[EOS]\r\n", epic);
        Assert.DoesNotContain("EmulateTicket", epic);
        Assert.EndsWith("AnonAuth=1\r\n", epic);
        Assert.Contains("RealAppIdEnv=true", BetterOnlineFix.Config(892970, new(OnlineKind.Steam, [], [""], false, false)));
    }

    [Fact]
    public void KnownGamesGoByWhatWasConfirmedButNeverPastAProtection()
    {
        static OnlineKind Kind(long appId, OnlineKind found) => BetterOnlineFix.Tuned(appId, new(found, [], [], false, false)).Kind;
        Assert.Equal(OnlineKind.Steam, Kind(1435790, OnlineKind.SteamPhoton));
        Assert.Equal(OnlineKind.SteamPhoton, Kind(2186680, OnlineKind.SteamEpicPhoton));
        Assert.Equal(OnlineKind.Unsupported, Kind(2186680, OnlineKind.Unsupported));
        Assert.Equal(OnlineKind.Unsupported, Kind(2300320, OnlineKind.Steam));
        Assert.Equal(OnlineKind.SteamEpic, Kind(42, OnlineKind.SteamEpic));
    }

    [Fact]
    public void CodeInOtherAssembliesIsReadButNotSteamsWrapper()
    {
        UnityGame("nothing");
        Put("Game_Data/Managed/com.rlabrecque.steamworks.net.dll", "SteamMatchmaking");
        Put("Game_Data/Managed/CodeStage.AntiCheat.Runtime.dll");
        Assert.Equal(OnlineKind.Unsure, BetterOnlineFix.Scan(Game).Kind);
        Put("Game_Data/Managed/FizzySteamworks.dll", "SteamMatchmaking");
        Assert.Equal(OnlineKind.Steam, BetterOnlineFix.Scan(Game).Kind);
    }

    [Fact]
    public void LoaderGoesOnlyWhereItIsNeededAndOverNothing()
    {
        UnityGame();
        string loader = Path.Combine(_root, "version.dll");
        var fix = new BetterOnlineFix(new HttpClient(), _root, (_, _) => Task.FromResult<string?>(null)) { LoaderPath = loader };
        Put("EOSSDK-Win64-Shipping.dll");
        var scan = BetterOnlineFix.Scan(Game);
        Assert.Equal(OnlineKind.SteamEpic, scan.Kind);
        Assert.False(fix.WantsLoader(42, scan, Game)); // not in this build
        File.WriteAllText(loader, "x");
        Assert.True(fix.WantsLoader(42, scan, Game));
        Assert.False(fix.WantsLoader(739630, scan, Game));
        Assert.False(fix.WantsLoader(42, scan with { Kind = OnlineKind.Steam }, Game));
        Assert.False(fix.WantsLoader(42, scan with { Unity = false }, Game));
        Put("version.dll", "a mod");
        Assert.False(fix.WantsLoader(42, scan, Game));
    }

    [Fact]
    public void LogTellsWhetherThisGameOpenedAsSpacewar()
    {
        string log = Path.Combine(_root, "log.txt"), start = $"[t] DLL Path: {Game}{Path.DirectorySeparatorChar}a\\steam_api64.dll\n";
        File.WriteAllText(log, start + "[t] AppID forced to 480\n[t] SteamUser OK - SID=1\n");
        Assert.True(BetterOnlineFix.OpenedWithIt(Game, log));
        Assert.False(BetterOnlineFix.OpenedWithIt(Game + "2", log));
        // Another game ran after it, in the same log.
        File.AppendAllText(log, "[t] DLL Path: C:\\other\\steam_api64.dll\n[t] AppID forced to 480\n");
        Assert.True(BetterOnlineFix.OpenedWithIt(Game, log));
        File.AppendAllText(log, start + "[t] AppID forced to 480\n"); // its last run got no further
        Assert.False(BetterOnlineFix.OpenedWithIt(Game, log));
    }

    [Fact]
    public void AHugeLogKeepsOnlyItsEnd()
    {
        string log = Path.Combine(_root, "log.txt");
        File.WriteAllText(log, "small\n");
        BetterOnlineFix.TrimLog(log);
        Assert.Equal("small\n", File.ReadAllText(log));
        string line = new string('x', 1023) + "\n";
        using (var w = new StreamWriter(log)) { for (int i = 0; i < 40 * 1024; i++) w.Write(line); w.Write("the end\n"); }
        BetterOnlineFix.TrimLog(log);
        Assert.InRange(new FileInfo(log).Length, 7 << 20, 8 << 20);
        string[] kept = File.ReadAllLines(log);
        Assert.Equal(1023, kept[0].Length);
        Assert.Equal("the end", kept[^1]);
    }

    [Theory]
    [InlineData(true)]  // the release holds other files under the same names
    [InlineData(false)] // a server that would send all of it
    public async Task OnlyTheCheckedPartsAreUsed(bool ranges)
    {
        UnityGame();
        string path = Path.Combine(_root, "r.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        using (var w = new StreamWriter(zip.CreateEntry("uc-online2-release/x64/steam_api64.dll").Open())) w.Write("something else");
        byte[] all = File.ReadAllBytes(path);
        var fix = Fix(server: req =>
        {
            if (!ranges) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(all) };
            var r = req.Headers.Range!.Ranges.Single();
            long from = r.From!.Value, to = Math.Min(r.To!.Value, all.Length - 1);
            var res = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(all[(int)from..(int)(to + 1)]) };
            res.Content.Headers.ContentRange = new(from, to, all.Length);
            return res;
        });
        await Assert.ThrowsAsync<ApiException>(() => fix.BuildAsync(42, Game, null, default));
        Assert.False(File.Exists(Path.Combine(_root, "parts", "steam_api64.dll")));
        Assert.Equal("original", File.ReadAllText(Path.Combine(Game, "Game_Data/Plugins/x86_64/steam_api64.dll")));
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }
}
