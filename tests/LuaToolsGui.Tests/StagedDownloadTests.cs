using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using LuaToolsGui.Services;
using LuaToolsGui.Services.Downloads;
using Xunit;

namespace LuaToolsGui.Tests;

public class StagedDownloadTests
{
    private static HttpResponseMessage Response(string body, string serverName)
    {
        var res = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
        res.Content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileName = serverName };
        return res;
    }

    [Fact]
    public async Task TwoDownloadsWithTheSameNameDoNotTouchEachOther()
    {
        using var a = Response("game A", "fix.zip");
        using var b = Response("game B", "fix.zip");
        var first = await HttpFileDownloader.SaveResponseAsync(a, "x.zip", null, CancellationToken.None);
        var second = await HttpFileDownloader.SaveResponseAsync(b, "x.zip", null, CancellationToken.None);
        try
        {
            Assert.NotEqual(first.FilePath, second.FilePath);
            Assert.Equal("game A", File.ReadAllText(first.FilePath));
            Assert.Equal("game B", File.ReadAllText(second.FilePath));
        }
        finally
        {
            HttpFileDownloader.DeleteStaged(first.FilePath);
            HttpFileDownloader.DeleteStaged(second.FilePath);
        }
        Assert.False(Directory.Exists(Path.GetDirectoryName(first.FilePath)));
        Assert.True(Directory.Exists(HttpFileDownloader.StagingFolder));
    }

    [Fact]
    public async Task KeepsTheServerNameBecauseItCarriesTheBuildId()
    {
        using var res = Response("lua", "386940_18234567.lua");
        var file = await HttpFileDownloader.SaveResponseAsync(res, "386940.lua", null, CancellationToken.None);
        try { Assert.Equal("18234567", LuaInstaller.BuildIdFromFileName(file.FilePath)); }
        finally { HttpFileDownloader.DeleteStaged(file.FilePath); }
    }

    [Fact]
    public void ReportsBothProvidersWhenBothFail()
    {
        var limit = new ApiException("Daily limit reached", HttpStatusCode.TooManyRequests);
        var both = ManifestJobFactory.BothProvidersFailed(limit, "Ryuu's Manifest: HTTP 401");
        Assert.Equal("Daily limit reached\nRyuu's Manifest: HTTP 401", both.Message);
        Assert.Equal(HttpStatusCode.TooManyRequests, both.Status);
        Assert.EndsWith("\nRyuu's Manifest: offline", ManifestJobFactory.BothProvidersFailed(limit, "offline").Message);
    }
}
