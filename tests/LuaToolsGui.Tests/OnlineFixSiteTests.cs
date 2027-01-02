using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Reflection;
using LuaToolsGui.Models;
using LuaToolsGui.Services;
using LuaToolsGui.Services.Downloads;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LuaToolsGui.Tests;

public sealed class OnlineFixSiteTests : IDisposable
{
    private const string Uploads = "https://uploads.online-fix.me:2053/uploads/";
    private const string File1 = "TESTGAME_Fix_Repair_Steam_Generic.rar", Id1 = "onlinefix:Test Game/" + File1;

    // The layout of the site's own page.
    private const string Listing = """
        <html><head><title>Index of /uploads/Test Game/Fix Repair/</title></head><body><h1>Index of</h1><hr><pre><a href="../">../</a>
        <a href="TESTGAME_Fix_Repair_Steam_Generic.rar">TESTGAME_Fix_Repair_Steam_Generic.rar</a>              15-Dec-2026 23:40     21M
        <a href="TESTGAME_Fix_Repair_GDK.rar">TESTGAME_Fix_Repair_GDK.rar</a>                        16-Dec-2026 10:00     512K
        <a href="readme.txt">readme.txt</a>                                         16-Dec-2026 10:00     512
        </pre></body></html>
        """;

    // A solid 7z with the site's public password (test file of the MIT-licensed MRoiban/LuaTools).
    private const string Locked7z = "N3q8ryccAAQ3XqDNIAEAAAAAAAA+AAAAAAAAAFwOhDAbaWWTbIRepIhwI25n7FM66DFO2Wv6n00FCnqTgA+PYqSWqdb3qFXKy3saI0fPd5mx3V+yHJWXtqW2DKwXuuR898Npz6CLwohqWOFDGzA3KfdFGHClXHVNKGTdxg13yPMIcKH+1rZG2k5/eD0bpZOQpLKbiFx/gddhSY9Ddts23482aPWLgyC5B5+HYPh0E3MYsO/1IdSCtsbGzQQuzJkxFLsPjhmLjdt2N7tjr6P+m+2cjDL2pGYqAtQ/XpqpzMe/WoFuHLCPKG29g+m7QXPBIzpE2eg+G4VNlNUHfaONQRUTjD4PWJJK+tJIHWwBeU/ySmhecmxRTHsQqwUi5lBS8fZJKrVG4qx7QdPGeqAzDEioDISYWXTGXvK9vKQNtN0XBmABCYDAAAcLAQACJAbxBwESUw81fH8GWwcWQRILdDsZGPBlIwMBAQVdABAAAAEADICxgRYKAf0pnLEAAA==";

    private readonly string _dir = Directory.CreateTempSubdirectory("btl-onlinefix-").FullName;

    private sealed class Site(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public readonly List<string> Asked = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            lock (Asked) Asked.Add(req.RequestUri!.AbsoluteUri);
            var res = answer(req);
            res.RequestMessage ??= req;
            return Task.FromResult(res);
        }
    }

    private static HttpResponseMessage Page(string html) => new(HttpStatusCode.OK) { Content = new StringContent(html) };
    private static HttpResponseMessage None => new(HttpStatusCode.Unauthorized);
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(20);

    [Theory]
    [InlineData("SONIC PICO PARK", "SONIC PICO PARK")]
    [InlineData("Hollow Knight: Silksong", "Hollow Knight: Silksong|Hollow Knight Silksong")]
    [InlineData("DRAGON BALL\u2122: Sparking! ZERO", "DRAGON BALL: Sparking! ZERO|DRAGON BALL Sparking! ZERO")]
    [InlineData("Baldur's Gate 3", "Baldur's Gate 3|Baldurs Gate 3")]
    [InlineData("Pizza House Simulator\U0001F355", "Pizza House Simulator")]
    [InlineData("\u2764\uFE0F Game \u2605 2", "Game 2")]
    [InlineData("\u6771\u65B9 Pok\u00E9", "\u6771\u65B9 Pok\u00E9")]
    [InlineData("..", "")]
    [InlineData("a/b", "")]
    [InlineData(null, "")]
    public void TheFolderIsAskedForByTheGamesName(string? game, string folders) =>
        Assert.Equal(folders, string.Join('|', OnlineFixSite.FolderNames(game)));

    [Theory]
    [InlineData("SONICPICOPARK_Fix_Repair_Steam_Generic.rar", true)]
    [InlineData("Game_Fix_Repair_Steam.zip", true)]
    [InlineData("Game_Fix_Repair.7z", true)]
    [InlineData("PEAK_Fix_Repair_GDK.rar", false)]
    [InlineData("Game_Fix_Repair_Epic.rar", false)]
    [InlineData("SONIC.PICO.PARK.v1.0.2-OFME.rar", false)] // the whole game
    [InlineData("Game_Fix_Repair_Steam.part2.rar", false)]
    [InlineData("Game_Fix_Repair_Steam.exe", false)]
    [InlineData("../Game_Fix_Repair_Steam.rar", false)]
    public void OnlyFixesForTheSteamVersionAreOffered(string file, bool offered) =>
        Assert.Equal(offered, OnlineFixSite.IsSteamFix(file));

    [Fact]
    public async Task TheListShowsTheFixWithItsSizeAndDate()
    {
        var site = new Site(_ => Page(Listing));

        var fix = Assert.Single((await new OnlineFixSite(new HttpClient(site)).FindAsync("Test Game", Long))!);

        Assert.Equal(Id1, fix.Id);
        Assert.Equal("TESTGAME_Fix_Repair_Steam_Generic", fix.Title);
        Assert.Equal("21 MB \u00b7 2026-12-15", fix.Description);
        Assert.True(fix.HasFix);
        Assert.False(fix.HasManifest);
        Assert.Equal("online-fix", Assert.Single(fix.Tags).Slug);
        Assert.Equal([Uploads + "Test%20Game/Fix%20Repair/"], site.Asked);
    }

    [Fact]
    public async Task AFolderWithAnotherNameIsFoundByTheSearchButOnlyForTheSameGame()
    {
        const string results = """
            <a href="https://online-fix.me/games/a/1-test-game-two.html"><h2 class="title">Test Game Two ..</h2></a>
            <a class="x" href="https://online-fix.me/games/a/2-test-game.html"> <h2 class="title">Test Game (Demo) ..</h2></a>
            """;
        var site = new Site(req => req.RequestUri!.AbsoluteUri switch
        {
            var u when u.Contains("do=search") => Page(results),
            "https://online-fix.me/games/a/2-test-game.html" => Page($"<a href=\"{Uploads}TG%20Other/\">x</a>"),
            Uploads + "TG%20Other/Fix%20Repair/" => Page(Listing),
            _ => None,
        });
        var source = new OnlineFixSite(new HttpClient(site));

        Assert.Equal("onlinefix:TG Other/" + File1, Assert.Single((await source.FindAsync("Test Game", Long))!).Id);
        Assert.Empty((await source.FindAsync("Test", Long))!);
        Assert.DoesNotContain(site.Asked, u => u.Contains("test-game-two"));
    }

    [Fact]
    public async Task ASlowSiteHoldsNobodyAndItsAnswerIsUsedLater()
    {
        using var gate = new ManualResetEventSlim();
        var site = new Site(_ => { gate.Wait(TimeSpan.FromSeconds(20)); return Page(Listing); });
        var source = new OnlineFixSite(new HttpClient(site));

        Assert.Null(await source.FindAsync("Test Game", TimeSpan.FromMilliseconds(50)));
        gate.Set();
        Assert.Single((await source.FindAsync("Test Game", Long))!);
        Assert.Single((await source.FindAsync("Test Game", Long))!);
        Assert.Single(site.Asked); // one lookup for all of them
    }

    [Fact]
    public async Task ASiteThatFailsIsEmptyAndNotAskedAgainAtOnce()
    {
        var site = new Site(_ => new HttpResponseMessage(HttpStatusCode.BadGateway));
        var source = new OnlineFixSite(new HttpClient(site)) { Pause = TimeSpan.Zero };

        Assert.Empty((await source.FindAsync("Test Game", Long))!);
        Assert.Empty((await source.FindAsync("Test Game", Long))!);
        Assert.Equal(2, site.Asked.Count); // tried twice, then left alone
    }

    [Fact]
    public async Task OneBadAnswerDoesNotHideTheFixes()
    {
        int asked = 0;
        var site = new Site(_ => ++asked == 1 ? new HttpResponseMessage(HttpStatusCode.BadGateway)
            : Page("<a href=\"Test_Fix_Repair_Steam.rar\">x</a> 01-Jan-2026 10:00 5M"));
        var source = new OnlineFixSite(new HttpClient(site)) { Pause = TimeSpan.Zero };
        Assert.Single((await source.FindAsync("Test Game", Long))!);
    }

    [Fact]
    public async Task ADownloadOpensTheFolderFirstAndBecomesAZip()
    {
        string? referer = null;
        var site = new Site(req =>
        {
            if (!req.RequestUri!.AbsoluteUri.EndsWith(".rar")) return Page(Listing);
            referer = req.Headers.Referrer?.AbsoluteUri;
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(Convert.FromBase64String(Locked7z)) };
        });

        var file = await new OnlineFixSite(new HttpClient(site)).DownloadAsync(Id1, null, CancellationToken.None);

        string folder = Uploads + "Test%20Game/Fix%20Repair/";
        Assert.Equal([folder, folder + File1], site.Asked);
        Assert.Equal(folder, referer);
        Assert.Equal("TESTGAME_Fix_Repair_Steam_Generic.zip", file.FileName);
        using (var zip = ZipFile.OpenRead(file.FilePath)) Assert.Contains(zip.Entries, e => e.Length > 0);
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(file.FilePath)!)); // the archive itself is gone
        Directory.Delete(Path.GetDirectoryName(file.FilePath)!, recursive: true);
    }

    [Theory]
    [InlineData("onlinefix:Test Game/Other_Fix_Repair_Steam.rar")] // not in the folder
    [InlineData("onlinefix:Test Game/TESTGAME_Fix_Repair_GDK.rar")]
    [InlineData("onlinefix:../x/TESTGAME_Fix_Repair_Steam_Generic.rar")]
    [InlineData("onlinefix:")]
    public async Task OnlyAListedFixIsDownloaded(string id)
    {
        var site = new Site(_ => Page(Listing));

        await Assert.ThrowsAsync<ApiException>(() =>
            new OnlineFixSite(new HttpClient(site)).DownloadAsync(id, null, CancellationToken.None));

        Assert.DoesNotContain(site.Asked, u => u.EndsWith(".rar"));
    }

    [Fact]
    public async Task ADamagedArchiveIsRefused()
    {
        byte[] bytes = Convert.FromBase64String(Locked7z);
        var site = new Site(req => req.RequestUri!.AbsoluteUri.EndsWith(".rar")
            ? new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes[..(bytes.Length / 2)]) } : Page(Listing));

        await Assert.ThrowsAsync<ApiException>(() =>
            new OnlineFixSite(new HttpClient(site)).DownloadAsync(Id1, null, CancellationToken.None));
    }

    [Fact]
    public async Task TheSiteComesLastInTheListAndLuaToolsStaysWhenItIsSlow()
    {
        var settings = new SettingsService(Path.Combine(_dir, "settings")) { SteamPathOverride = _dir, RyuuMode = "off" };
        var steam = new SteamService(settings);
        string apps = Path.Combine(_dir, "steamapps");
        Directory.CreateDirectory(Path.Combine(apps, "common", "TestGame"));
        File.WriteAllText(Path.Combine(apps, "appmanifest_220.acf"), "\"appid\" \"220\" \"name\" \"Test Game\" \"installdir\" \"TestGame\"");
        using var gate = new ManualResetEventSlim();
        var site = new OnlineFixSite(new HttpClient(new Site(_ => { gate.Wait(TimeSpan.FromSeconds(20)); return Page(Listing); })));
        var api = (LuaToolsApiClient)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(LuaToolsApiClient));
        var server = new HttpServerService(null!, steam, new CacheService(_dir),
            new Services(api, new SteamLibraryService(steam), settings, site), NullLogger<HttpServerService>.Instance);
        typeof(HttpServerService).GetField("_fixLookup", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(server, new DenuvoFixLookup((_, _) => Task.FromResult<DenuvoFixesResponse?>(
                new() { Fixes = [new DenuvoFix { Id = "lua-1", Title = "1", HasFix = true }] })));

        string slow = await List();
        gate.Set();
        string body = await List();

        Assert.Contains("lua-1", slow);
        Assert.Contains("\"partial\":true", slow);
        Assert.Contains("\"partial\":false", body);
        Assert.Contains("\"provider\":\"onlinefix\"", body);
        Assert.InRange(body.IndexOf("lua-1", StringComparison.Ordinal), 0, body.IndexOf(Id1, StringComparison.Ordinal));

        async Task<string> List() => (await (Task<(int, string)>)typeof(HttpServerService)
            .GetMethod("HandleGetFixes", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(server, [220L])!).Item2;
    }

    [Fact]
    public void AnOnlineFixCanBeUndoneAfterPlayingAndASecondOneIsRefused()
    {
        var settings = new SettingsService(Path.Combine(_dir, "settings")) { SteamPathOverride = _dir };
        string game = Path.Combine(_dir, "steamapps", "common", "TestGame"), api = Path.Combine(game, "steam_api64.dll");
        Directory.CreateDirectory(game);
        File.WriteAllText(Path.Combine(_dir, "steamapps", "appmanifest_220.acf"), "\"appid\" \"220\" \"name\" \"Test Game\" \"installdir\" \"TestGame\"");
        File.WriteAllText(api, "original");
        var library = new SteamLibraryService(new SteamService(settings));
        var jobs = new ManifestJobFactory(null!, null!, settings, null!, library, null!, new ToastService(), null!, null!, null!,
            new AppliedFixIndexService(library, NullLogger<AppliedFixIndexService>.Instance, _dir), null!);
        JobResult Apply(string id)
        {
            string archive = Path.Combine(_dir, "fix.zip"); // consumed each time
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
                foreach (string name in new[] { "steam_api64.dll", "OnlineFix.ini", "OnlineFix64.dll" })
                    using (var w = new StreamWriter(zip.CreateEntry(name).Open())) w.Write("fixed");
            return (JobResult)typeof(ManifestJobFactory).GetMethod("ApplyDenuvoFix", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(jobs, [new DownloadedFile(archive, "fix.zip"), 220L, id, "Test Game", CancellationToken.None])!;
        }

        Assert.True(Apply("online-fix:lua").Ok);
        Assert.Equal(Resources.Strings.Fixes_Applied_Hint, Apply(Id1).Message);
        Assert.False(File.Exists(ManifestJobFactory.GetFixRecordPath(game, Id1)));
        File.AppendAllText(Path.Combine(game, "OnlineFix.ini"), "\n1337=written by the fix when the game started");

        Assert.True(jobs.RevertDenuvoFix(220, "online-fix:lua", "Test Game").Ok);
        Assert.Equal("original", File.ReadAllText(api));
        Assert.Equal([api], Directory.GetFiles(game, "*", SearchOption.AllDirectories));
        Assert.True(Apply(Id1).Ok);
        Assert.True(jobs.RevertDenuvoFix(220, Id1, "Test Game").Ok);
        Assert.Equal("original", File.ReadAllText(api));
    }

    [Theory]
    [InlineData("Game_Data/steam_api64.dll", "")]
    [InlineData("Test Game/Game_Data/steam_api64.dll", "Test Game/")]
    [InlineData("a/b/Game_Data/steam_api64.dll", "a/b/")]
    [InlineData("other.dll", "")]
    [InlineData("a/Game_Data/steam_api64.dll|b/Game_Data/steam_api64.dll", "")] // not clear which
    public void AGameInASubfolderGetsTheFixThere(string gameFiles, string root)
    {
        string game = Path.Combine(_dir, "game");
        foreach (string file in gameFiles.Split('|'))
        {
            string path = Path.Combine(game, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "");
        }
        using var zip = new ZipArchive(new MemoryStream(), ZipArchiveMode.Update);
        zip.CreateEntry("winmm.dll");
        zip.CreateEntry("Game_Data/steam_api64.dll");

        Assert.Equal(root, ManifestJobFactory.GameRoot(game, zip));
    }

    private sealed class Services(params object[] all) : IServiceProvider
    {
        public object? GetService(Type t) => all.FirstOrDefault(t.IsInstanceOfType);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);
}
