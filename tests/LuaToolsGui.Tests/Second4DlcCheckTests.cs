using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows.Threading;
using LuaToolsGui.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LuaToolsGui.Tests;

public sealed class Second4DlcCheckTests
{
    private sealed class Server : HttpMessageHandler
    {
        public bool Silent = true; // appdetails does not answer for 1002

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string url = request.RequestUri!.AbsoluteUri;
            if (url.Contains("api.steamcmd.net"))
                return Text("{\"data\":{\"220\":{\"extended\":{\"listofdlc\":\"1001,1002\"},\"depots\":{}}}}");
            string id = url.Split("appids=")[1].Split('&')[0];
            if (id == "1002" && Silent)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
            return Text($"{{\"{id}\":{{\"success\":true,\"data\":{{\"type\":\"dlc\",\"steam_appid\":{id},\"name\":\"DLC {id}\",\"release_date\":{{\"coming_soon\":false}}}}}}}}");
        }

        private static Task<HttpResponseMessage> Text(string body) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
    }

    [Fact]
    public async Task ADlcSteamDidNotAnswerForIsAskedAgainTheSameDay()
    {
        using var dir = new TempDir();
        var server = new Server();
        var settings = new SettingsService(Path.Combine(dir.Path, "settings")) { SteamPathOverride = dir.Path };
        var steam = new SteamService(settings);
        var cache = new CacheService(dir.Path);
        Directory.CreateDirectory(steam.StPlugInDir!);
        File.WriteAllText(Path.Combine(steam.StPlugInDir!, "220.lua"), "addappid(220)\n");
        var vault = new LuaVault(() => steam.StPlugInDir, Path.Combine(dir.Path, "vault"));
        var installer = new LuaInstaller(steam, settings, cache, vault);
        var adds = new PluginAddService(null!, null!, settings, null!, null!, null!, vault, installer);
        var now = new DateTime(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);
        var dlc = new DlcUpdateService(new SteamDepotInfo(server),
            new SteamAppInfoCache(cache, NullLogger<SteamAppInfoCache>.Instance, Path.Combine(dir.Path, "details"),
                new HttpClient(server)),
            steam, settings, new SteamLibraryService(steam), vault, installer, null!, adds, null!,
            Path.Combine(dir.Path, "newdlc.json"), Path.Combine(dir.Path, "state"))
        { UtcNow = () => now };

        Assert.Equal([1001L], (await dlc.CheckAsync(220)).Select(d => d.AppId));

        server.Silent = false;
        now = now.AddHours(1);
        Assert.Equal([1001L, 1002L], (await dlc.CheckAsync(220)).Select(d => d.AppId));
    }
}
