using System.IO;
using System.Net;
using System.Net.Http;
using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

public class SteamAppListCacheTests
{
    [Fact]
    public async Task AnOldListStandsInButTheDownloadIsTriedAgain()
    {
        using var dir = new TempDir();
        string file = dir.File("list.json");
        File.WriteAllText(file, """{"220":"Old name"}""");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-30));

        bool online = false;
        var server = new FakeServer(_ => online
            ? FakeServer.Json("""[{"appid":220,"name":"Half-Life 2"},{"appid":440,"name":"TF2"}]""")
            : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var list = new SteamAppListCache(file, server.Client(), retryAfterMs: 0);

        await list.EnsureLoadedAsync();
        Assert.Equal("Old name", list.GetName(220));

        online = true;
        for (int i = 0; i < 100 && list.GetName(440) is null; i++) { await list.EnsureLoadedAsync(); await Task.Delay(10); }
        Assert.Equal("Half-Life 2", list.GetName(220));
        Assert.Equal("TF2", list.GetName(440));

        await list.EnsureLoadedAsync();
        int requests = server.Requests;
        await list.EnsureLoadedAsync();
        Assert.Equal(requests, server.Requests); // current now: no more downloads
    }
}
